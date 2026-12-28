using System.Numerics;

namespace InstantPose.Game;

/// <summary>The active camera as a run needs it: its addresses (only compared), the scene camera's view, its projection and the picture's size.</summary>
internal readonly record struct StillView(nint Camera, nint RenderCamera, Matrix4x4 View, Matrix4x4 Projection, bool IsOrtho, uint Width, uint Height);

/// <summary>What a run needs of the game (<see cref="StillGame"/>). Framework thread.</summary>
internal interface IStillGame
{
    bool InGPose { get; }

    /// <summary>A cutscene plays or is paused: it writes the camera's view itself.</summary>
    bool CutsceneOn { get; }

    /// <summary>Why the camera can't be shifted at all, or null.</summary>
    string? Problem { get; }

    /// <summary>The GPose actors whose motion isn't frozen.</summary>
    int Unfrozen { get; }

    /// <summary>The active camera now; null when it can't be read or the window is changing its size.</summary>
    StillView? Read();

    /// <summary>Lets the camera be shifted; false when it can't be.</summary>
    bool Hold();

    /// <summary>The shift each view load of the next frames gets. Called every tick of a run: without it the shift stops by itself.</summary>
    void Aim(StillShot shot);

    /// <summary>No more shifts, and the camera's matrices back as the game made them. Any number of times.</summary>
    void Release();
}

/// <summary>A still's settings: how many frames, how many to wait after each shift, whether the lens makes the blur, and where the file goes.</summary>
internal sealed record StillOptions(int Frames, int Settle, bool RealDof, string Folder);

/// <summary>A saved picture's path, or why it wasn't saved.</summary>
internal sealed record PictureSaved(string? Path, string? Problem);

internal enum StillState
{
    Idle,

    /// <summary>Waiting for the camera to stand still.</summary>
    Waiting,
    Taking,
    Saving,
}

/// <summary>
/// The high-quality still: many frames with the camera shifted a part of a pixel each time (and over a lens opening, for real depth of field),
/// averaged and saved. Each tick it checks that nothing changed, hands the camera hook the shift of the frame wanted, and goes on once the
/// render side took it (<see cref="StillCapture"/>). Whatever ends it, the camera goes back first, then the frames are dropped and the effects'
/// hooks let go (<see cref="End"/>). Framework thread. No game access of its own: the offline tests compile this file.
/// </summary>
/// <param name="dof">The depth of field effect's settings, which give the focus and the lens.</param>
/// <param name="eye">The focused actor's eyes in the world, by its index or as picked.</param>
/// <param name="capturing">Keeps the picture hooks on with no effect enabled, while true.</param>
/// <param name="save">Writes the picture into the folder, off this thread.</param>
internal sealed class StillRun(IStillGame game, StillCapture capture, Func<DofSettings> dof, Func<int?, Vector3?> eye, Action<bool> capturing,
    Func<StillPicture, string, Task<PictureSaved>> save, Action<Exception, string> warn)
{
    // The camera counts as still after this many ticks the same, and has this many to get there.
    private const int SteadyTicks = 3;
    private const int SteadyLimit = 180;

    // The ticks without a new frame (its wait not counted) before the run gives up.
    public const int Watchdog = 120;

    private StillOptions options = new(16, 2, false, string.Empty);
    private StillView start;
    private int steady;
    private int ticks;
    private Task<PictureSaved>? saving;

    /// <summary>Why the effects' drawing fails now, or null: no picture comes from it then.</summary>
    public Func<string?>? DrawProblem { get; init; }

    /// <summary>Optional companion capability. Each multi-frame run chooses its source once.</summary>
    public Func<IStillEffects?>? FindEffects { get; set; }

    public StillState State { get; private set; }

    /// <summary>Whether a run holds the picture: effects that move stand still meanwhile.</summary>
    public bool Running => State is StillState.Waiting or StillState.Taking;

    /// <summary>The frames taken so far, and how many the run takes.</summary>
    public int Taken { get; private set; }

    public int Total { get; private set; }

    /// <summary>How the last run ended, for the panel; null before one and while one runs.</summary>
    public string? Message { get; private set; }

    /// <summary>Whether <see cref="Message"/> says something went wrong.</summary>
    public bool Failed { get; private set; }

    /// <summary>The last file saved, or null.</summary>
    public string? LastPath { get; private set; }

    /// <summary>The focus distance the last run with real depth of field used, in metres.</summary>
    public float Focus { get; private set; }

    /// <summary>The actors not frozen, as of this tick: they would blur.</summary>
    public int Unfrozen { get; private set; }

    /// <summary>The Escape that stopped a run is still down: nothing else may act on it.</summary>
    public bool EscapeHeld { get; set; }

    /// <summary>Why a still can't be taken now, or null.</summary>
    public string? Refusal(bool realDof)
    {
        if (Running)
            return "A still is being taken.";
        if (State == StillState.Saving)
            return "The last still is being saved.";
        if (!game.InGPose)
            return "Enter GPose to take a still.";
        if (game.Problem is { } problem)
            return problem;
        if (game.CutsceneOn)
            return "Stop the cutscene first.";
        if (game.Read() is not { } view)
            return "Couldn't read the camera.";
        if (view.IsOrtho)
            return "Turn off the orthographic view first.";
        if (!StillOptics.IsPerspective(view.Projection))
            return "This camera's view can't be shifted.";
        if (realDof && dof().FocusMode == DofFocusMode.ScreenPoint)
            return "Real depth of field can't focus on a screen point. Pick another focus.";
        return null;
    }

    /// <summary>Starts a run; why not, or null. The first frame waits for the camera to stand still.</summary>
    public string? Start(StillOptions wanted)
    {
        if (Refusal(wanted.RealDof) is { } refused)
            return refused;
        options = wanted with
        {
            Frames = Math.Clamp(wanted.Frames, 1, StillOptics.Counts[^1]),
            Settle = Math.Clamp(wanted.Settle, StillOptics.MinSettle, StillOptics.MaxSettle),
        };
        (steady, ticks, Taken, Total) = (0, 0, 0, options.Frames);
        start = default;
        (Message, Failed) = (null, false);
        State = StillState.Waiting;
        return null;
    }

    /// <summary>The panel's Stop and Escape.</summary>
    public void Cancel() => Finish("Stopped.", false);

    /// <summary>Stops a run for <paramref name="reason"/>, such as GPose's end; nothing without one. A picture being saved still is.</summary>
    public void Stop(string reason) => Finish($"Stopped: {reason}.", true);

    /// <summary>Each framework tick, before the effects' own.</summary>
    public void Tick()
    {
        try
        {
            Step();
        }
        catch (Exception error)
        {
            warn(error, "The still failed.");
            Finish($"The still failed: {error.Message}", true);
        }
    }

    private void Step()
    {
        Unfrozen = game.InGPose ? game.Unfrozen : 0;
        if (State == StillState.Saving)
        {
            Saved();
            return;
        }
        if (!Running)
            return;
        if (!game.InGPose)
        {
            Stop("GPose ended");
            return;
        }
        if (game.CutsceneOn)
        {
            Stop("a cutscene started");
            return;
        }
        if (game.Read() is not { } view)
        {
            Stop("the camera or the window changed");
            return;
        }
        if (view.IsOrtho || !StillOptics.IsPerspective(view.Projection))
        {
            Stop("the camera's view changed");
            return;
        }
        if (State == StillState.Waiting)
            Wait(view);
        else
            Take(view);
    }

    private void Wait(StillView view)
    {
        steady = Same(view) ? steady + 1 : 0;
        start = view;
        if (steady >= SteadyTicks)
            Begin(view);
        else if (++ticks > SteadyLimit)
            Finish("The camera keeps moving. Hold it still and try again.", true);
    }

    private void Begin(StillView view)
    {
        var settings = dof();
        Focus = options.RealDof ? StillOptics.FocusDistance(settings, view.View, eye) : 1f;
        var lens = options.RealDof ? StillOptics.LensRadius(settings, view.Projection) : 0f;
        var plan = new StillPlan(view.Camera, view.RenderCamera, view.Width, view.Height, Focus, options.RealDof, options.Settle,
            StillOptics.Shifts(options.Frames, lens, settings), options.Frames > 1 ? FindEffects?.Invoke() : null);
        State = StillState.Taking;
        ticks = 0;
        capturing(true);
        if (!game.Hold())
        {
            Finish(game.Problem ?? "The camera can't be shifted.", true);
            return;
        }
        game.Aim(capture.Begin(plan));
    }

    private void Take(StillView view)
    {
        if (view.Width != start.Width || view.Height != start.Height)
        {
            Stop("the window's size changed");
            return;
        }
        if (!Same(view))
        {
            Stop("the camera moved");
            return;
        }
        if (capture.Problem is { } problem)
        {
            Finish($"Couldn't take the picture: {problem}", true);
            return;
        }
        if (capture.Shot is not { } shot)
        {
            Stop("the frames are gone");
            return;
        }
        if (shot.Taken)
        {
            ticks = 0;
            Taken = shot.Index + 1;
            if (capture.Picture is { } picture)
            {
                End();
                State = StillState.Saving;
                saving = save(picture, options.Folder);
                return;
            }
            shot = capture.Next()!;
        }
        else if (++ticks > options.Settle + Watchdog)
        {
            Finish(shot.Applied
                ? DrawProblem?.Invoke() is { } failed ? $"No picture came: {failed}" : "No picture came before the UI was drawn. Show the game's UI and try again."
                : "The game didn't take the camera's shift.", true);
            return;
        }
        game.Aim(shot);
    }

    private bool Same(StillView view) =>
        view.Camera == start.Camera && view.RenderCamera == start.RenderCamera && StillOptics.SameView(view.View, start.View) &&
        MathF.Abs(view.Projection.M11 - start.Projection.M11) < 1e-5f && MathF.Abs(view.Projection.M22 - start.Projection.M22) < 1e-5f;

    private void Saved()
    {
        if (saving is not { IsCompleted: true } done)
            return;
        saving = null;
        State = StillState.Idle;
        var result = done.IsCompletedSuccessfully ? done.Result : new PictureSaved(null, done.Exception?.InnerException?.Message ?? "the save was cancelled");
        if (result.Path is { } path)
            LastPath = path;
        (Message, Failed) = result.Path != null
            ? ($"Saved {System.IO.Path.GetFileName(result.Path)}.", false)
            : ($"Couldn't save the still: {result.Problem}", true);
    }

    private void Finish(string message, bool failed)
    {
        if (!Running)
            return;
        End();
        State = StillState.Idle;
        (Message, Failed) = (message, failed);
    }

    /// <summary>Everything a run holds let go, the camera first; one part failing doesn't keep the others.</summary>
    private void End()
    {
        Try(game.Release, "The camera couldn't be put back after a still.");
        Try(capture.End, "A still's frames couldn't be let go.");
        Try(() => capturing(false), "The picture hooks couldn't be let go after a still.");
    }

    private void Try(Action action, string message)
    {
        try
        {
            action();
        }
        catch (Exception error)
        {
            warn(error, message);
        }
    }

    /// <summary>The plugin unloads: a run stops, and a picture being written gets a few seconds to finish.</summary>
    public void Close()
    {
        Stop("the plugin unloads");
        try
        {
            saving?.Wait(TimeSpan.FromSeconds(5));
        }
        catch (Exception error)
        {
            warn(error, "The still being saved at unload failed.");
        }
        saving = null;
    }
}
