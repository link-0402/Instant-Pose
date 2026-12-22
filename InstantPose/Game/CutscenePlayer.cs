namespace InstantPose.Game;

/// <summary>Whether a cutscene plays, holds still at a time (paused; it still drives the camera), or is stopped.</summary>
internal enum CutsceneState
{
    Stopped,
    Playing,
    Paused,
}

/// <summary>
/// The cutscene camera's player (rows 111 and 112 of the adoption plan; Brio's <c>Game/Cutscene/CutsceneManager.cs</c>, GPL-3.0): an .xcp's
/// keyframes played on the current camera, which a playback overlays rather than being a camera of the list (the P5 map's row 99). Play
/// captures the base actor's place once, as Brio does, and starts the camera control's cutscene (<see cref="CameraControl.StartCutscene"/>: the
/// scene view hook on, the camera list and properties refused meanwhile); each framework tick (<see cref="Tick"/>) moves the time on by the
/// frame's seconds, samples the keyframes (<see cref="CutsceneMaths"/>), and hands the control the frame's view and FoV. Without loop, the tick
/// that reaches the end shows the last keyframe itself, and the next one stops; with loop the time wraps on the same frame, so no frame shows
/// the game's camera between two rounds (Brio's restart drops that frame). Pause holds the time and keeps the view; seek moves it (from stopped
/// it starts paused there). Stop puts the camera's FoV offset back as playback found it and lets the hook go, so the game's own view shows from
/// the next frame; GPose end and unload (<see cref="Abort"/>) let the hook go and leave the FoV to the baseline's restore. Brio's animation
/// options (start all actors' animations, the animation delay) are not adopted. No game access: the offline tests compile this file. Framework
/// thread only.
/// </summary>
internal sealed class CutscenePlayer(CameraControl control)
{
    public const string NoFile = "Load an .xcp file first.";
    public const string NotPlaying = "No cutscene is playing.";
    public const string NoBase = "Pick an actor to play the cutscene on, or target one in GPose.";
    public const string Ended = "Played to the end.";
    public const string InvalidView = "Stopped: the camera's position is invalid here. Check the file, Scale and Offset.";

    private CutsceneView? view;
    // The end was shown this tick; the next one stops.
    private bool ending;

    /// <summary>The file's keyframes, or null before one is loaded.</summary>
    public CutscenePath? Path { get; private set; }

    /// <summary>The loaded file's name, for the camera editor and the Bridge.</summary>
    public string? FileName { get; private set; }

    /// <summary>Scale, offset, loop and the FoV from the file; a change takes effect on the next tick.</summary>
    public CutsceneSettings Settings { get; private set; } = CutsceneSettings.Default;

    public CutsceneState State { get; private set; }

    /// <summary>Seconds into the path; 0 while stopped.</summary>
    public double Time { get; private set; }

    /// <summary>The base actor's place captured when playback began; null while stopped.</summary>
    public CutsceneBase? Base { get; private set; }

    /// <summary>Why the last playback ended (stopped, played to the end, GPose ended, the camera changed), or null.</summary>
    public string? Note { get; private set; }

    /// <summary>The frame handed to the scene view hook last, and how many it wrote; null while stopped.</summary>
    public CutsceneView? View => view;

    /// <summary>The keyframe shown now and how far toward the next; null while stopped.</summary>
    public (int Index, float Blend)? Frame => State != CutsceneState.Stopped && Path is { } path ? CutsceneMaths.Frame(path, Time) : null;

    /// <summary>Loads a file's keyframes; a playback under way stops first.</summary>
    public void Load(CutscenePath path, string name)
    {
        Stop();
        Path = path;
        FileName = name;
        Note = null;
    }

    /// <summary>The settings for the next ticks. Why not (a value that isn't finite), or null.</summary>
    public string? SetSettings(CutsceneSettings settings)
    {
        if (!settings.Finite)
            return CameraControl.NotFinite;
        Settings = settings;
        if (settings.Loop)
            ending = false;
        return null;
    }

    /// <summary>Plays from the start on <paramref name="origin"/>, or goes on from where it was paused (the base kept). Why not, or null.</summary>
    public string? Play(CutsceneBase? origin)
    {
        if (Path == null)
            return NoFile;
        switch (State)
        {
            case CutsceneState.Playing:
                return null;
            case CutsceneState.Paused:
                State = CutsceneState.Playing;
                return null;
            default:
                return origin is { } placed ? Start(placed, 0, CutsceneState.Playing) : NoBase;
        }
    }

    /// <summary>Holds the time where it is, the view kept. Why not, or null.</summary>
    public string? Pause()
    {
        if (State == CutsceneState.Stopped)
            return NotPlaying;
        State = CutsceneState.Paused;
        ending = false;
        return null;
    }

    /// <summary>
    /// Moves the time to <paramref name="time"/> seconds, held inside the path, and shows it at once; stopped, it starts paused there on
    /// <paramref name="origin"/>. Why not, or null.
    /// </summary>
    public string? Seek(double time, CutsceneBase? origin)
    {
        if (Path is not { } path)
            return NoFile;
        if (!double.IsFinite(time))
            return CameraControl.NotFinite;
        var at = Math.Clamp(time, 0, path.Duration);
        if (State == CutsceneState.Stopped)
            return origin is { } placed ? Start(placed, at, CutsceneState.Paused) : NoBase;
        Time = at;
        ending = false;
        return Publish();
    }

    /// <summary>Stops: the hook let go and the camera's FoV offset back as playback found it. Nothing while stopped.</summary>
    public void Stop() => End(true, "Stopped.");

    /// <summary>GPose ends or the plugin unloads: the hook let go with no write (the baseline's restore that follows puts the FoV back).</summary>
    public void Abort(string reason) => End(false, $"Stopped: {reason}.");

    /// <summary>One framework tick of <paramref name="seconds"/>: the time moved on while playing, the end or the wrap, the frame handed over.</summary>
    public void Tick(double seconds)
    {
        if (State == CutsceneState.Stopped || Path is not { } path)
            return;
        if (ending)
        {
            End(true, Ended);
            return;
        }
        if (State == CutsceneState.Playing && double.IsFinite(seconds) && seconds > 0)
            Time += seconds;
        if (Settings.Loop)
            Time = CutsceneMaths.Wrap(Time, path.Duration, true);
        else if (State == CutsceneState.Playing && Time >= path.Duration)
        {
            Time = path.Duration;
            ending = true;
        }
        Publish();
    }

    private string? Start(CutsceneBase origin, double time, CutsceneState state)
    {
        if (!origin.Finite)
            return CameraControl.NotFinite;
        var next = new CutsceneView();
        if (control.StartCutscene(next) is { } why)
            return why;
        view = next;
        Base = origin;
        Time = time;
        State = state;
        ending = false;
        Note = null;
        return Publish();
    }

    /// <summary>
    /// The frame at the time now handed to the control; a refusal (the camera changed) ends playback without a write, a view that isn't finite
    /// ends it as a stop does, never handed over. The refusal, or null.
    /// </summary>
    private string? Publish()
    {
        if (Path is not { } path || Base is not { } origin || view == null)
            return null;
        var time = CutsceneMaths.Wrap(Time, path.Duration, Settings.Loop);
        var key = CutsceneMaths.Sample(path, time);
        var shown = CutsceneMaths.View(key, Settings, origin);
        if (!CutsceneMaths.Finite(shown))
        {
            End(true, InvalidView);
            return InvalidView;
        }
        if (control.CutsceneFrame(new CutsceneFrame(shown, time), Settings.FoV ? key.FoV : null) is not { } why)
            return null;
        End(false, why);
        return why;
    }

    private void End(bool restore, string note)
    {
        if (State == CutsceneState.Stopped)
            return;
        State = CutsceneState.Stopped;
        Time = 0;
        Base = null;
        ending = false;
        view = null;
        Note = note;
        control.EndCutscene(restore);
    }
}
