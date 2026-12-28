using System.Numerics;

namespace InstantPose.Game;

/// <summary>A finished picture: its size and its RGBA pixels, sixteen bits a channel, as they show on screen (gamma encoded).</summary>
internal sealed record StillPicture(int Width, int Height, ushort[] Rgba);

/// <summary>What a run takes: the camera it is for (its addresses are only compared), the picture's size, the focus distance, how many frames to wait after each shift, and the shifts.</summary>
internal sealed record StillPlan(nint Camera, nint RenderCamera, uint Width, uint Height, float Focus, bool RealDof, int Settle, StillShift[] Shifts,
    IStillEffects? Effects = null);

/// <summary>One synchronous Present. Begin restores the scene without the HUD. End reports whether the add-on filled that same texture with the result.</summary>
internal interface IStillEffects
{
    bool Begin(nint context, nint backbuffer, nint scene);
    bool End();
}

/// <summary>
/// One shift of a run and how far it got. The camera hook marks it applied; from then on the render side counts the frames drawn, waits
/// <see cref="StillPlan.Settle"/> of them and takes the next. The wait also covers a frame already on its way when the shift was written.
/// </summary>
internal sealed class StillShot(StillPlan plan, int index)
{
    private volatile bool applied;
    private volatile bool taken;

    public StillPlan Plan => plan;
    public int Index => index;
    public StillShift Shift => plan.Shifts[index];
    public bool Last => index == plan.Shifts.Length - 1;

    /// <summary>The frames drawn since the shift was written. Render side, under the capture's lock.</summary>
    public int Frames { get; set; }

    public bool Applied => applied;
    public bool Taken => taken;

    public void MarkApplied() => applied = true;
    public void MarkTaken() => taken = true;
}

/// <summary>Where the frames are added up: on the GPU in the game (<c>Graphics.StillAccumulator</c>), a list in the tests.</summary>
internal interface IStillPile : IDisposable
{
    /// <summary>Copies the clean scene to the pile's input texture. Returns a problem or null.</summary>
    string? Stage(nint context, nint backbuffer, uint width, uint height, bool forEffects, out nint scene);

    void AddStaged(nint context);

    /// <summary>The frames' average; null with why when it can't be read.</summary>
    StillPicture? Read(nint context, out string? problem);
}

/// <summary>
/// Starts from the clean picture after our effects and before the UI. With the companion, each sample waits for that frame's ReShade
/// effects before it joins the average. A plan of one unshifted frame takes a plain photo. The run steps it from the
/// framework thread; the pictures come on whatever thread draws. No game access: the offline tests compile this file.
/// </summary>
internal sealed class StillCapture(Func<nint, IStillPile> makePile)
{
    private readonly Lock gate = new();
    private volatile StillShot? shot;
    private volatile StillPicture? picture;
    private volatile string? problem;
    private IStillPile? pile;
    private nint stagedBuffer, stagedScene;

    /// <summary>The shift wanted now; null outside a run.</summary>
    public StillShot? Shot => shot;

    /// <summary>The finished average, once the last frame was taken, until <see cref="End"/>.</summary>
    public StillPicture? Picture => picture;

    /// <summary>Why the pictures can't be taken, or null.</summary>
    public string? Problem => problem;

    /// <summary>Whether the lens makes this run's blur, so the depth of field effect sits it out.</summary>
    public bool RealDof => shot?.Plan.RealDof == true;

    public StillShot Begin(StillPlan plan)
    {
        lock (gate)
        {
            Drop();
            picture = null;
            problem = null;
            return shot = new StillShot(plan, 0);
        }
    }

    /// <summary>The next shift of the run, or the one there is when it is the last.</summary>
    public StillShot? Next()
    {
        lock (gate)
            return shot is { Last: false } current ? shot = new StillShot(current.Plan, current.Index + 1) : shot;
    }

    /// <summary>Forgets the run and lets go of everything it made, on every way out.</summary>
    public void End()
    {
        lock (gate)
        {
            shot = null;
            picture = null;
            problem = null;
            Drop();
        }
    }

    /// <summary>The camera the effects draw with: shifted as this frame's is, or as it was read outside a run.</summary>
    public (Matrix4x4 View, Matrix4x4 Projection)? Camera((Matrix4x4 View, Matrix4x4 Projection)? camera) =>
        camera is { } read && shot is { } current && StillOptics.IsPerspective(read.Projection)
            ? StillOptics.Shifted(read, current.Shift, current.Plan.Focus, current.Plan.Width, current.Plan.Height)
            : camera;

    /// <summary>A frame was drawn, the UI not on it yet. Never throws: a failure is kept for the run, which stops on it.</summary>
    public void OnPicture(nint device, nint context, nint backbuffer)
    {
        if (shot == null)
            return;
        lock (gate)
        {
            if (shot is not { Applied: true, Taken: false } current || problem != null)
                return;
            // Temporal effects need the clean scene on settling frames too.
            if (current.Plan.Effects == null && ++current.Frames <= current.Plan.Settle)
                return;
            try
            {
                pile ??= makePile(device);
                problem = pile.Stage(context, backbuffer, current.Plan.Width, current.Plan.Height, current.Plan.Effects != null, out var scene);
                if (problem != null)
                    Drop();
                else if (current.Plan.Effects != null)
                    (stagedBuffer, stagedScene) = (backbuffer, scene);
                else
                    Take(current, context);
            }
            catch (Exception error)
            {
                problem = error.Message;
                Drop();
            }
        }
    }

    /// <summary>Consume only the scene staged for this Present. Never hold the capture lock across the game's call.</summary>
    public StillShot? BeforePresent(nint context, nint backbuffer)
    {
        lock (gate)
        {
            if (stagedScene == 0 || shot is not { Plan.Effects: { } effects } current)
                return null;
            var scene = stagedScene;
            stagedScene = 0;
            if (backbuffer != stagedBuffer)
                problem = "the backbuffer changed.";
            else if (effects.Begin(context, backbuffer, scene))
                return current;
            else
                problem = "the ReShade add-on couldn't start the frame.";
            Drop();
            return null;
        }
    }

    public void AfterPresent(StillShot presented, nint context, bool succeeded)
    {
        // Always release the companion's reference, including on cancellation or unload.
        var copied = presented.Plan.Effects!.End();
        lock (gate)
        {
            if (shot != presented || problem != null || presented.Taken)
                return;
            if (!succeeded || !copied)
            {
                problem = "ReShade didn't return the finished frame. Wait for effects to load and try again.";
                Drop();
                return;
            }
            if (++presented.Frames > presented.Plan.Settle)
                Take(presented, context);
        }
    }

    private void Take(StillShot current, nint context)
    {
        try
        {
            pile!.AddStaged(context);
            if (current.Last)
            {
                picture = pile.Read(context, out var unread);
                problem = unread;
                Drop();
            }
            if (problem == null)
                current.MarkTaken();
        }
        catch (Exception error)
        {
            problem = error.Message;
            Drop();
        }
    }

    private void Drop()
    {
        stagedBuffer = stagedScene = 0;
        var made = pile;
        pile = null;
        made?.Dispose();
    }
}
