namespace InstantPose.Game;

/// <summary>
/// The game calls behind <see cref="StageSky"/> (<see cref="StageEnvGame"/>): a duty's environment file (<c>.envb</c>) loaded privately and
/// released, its sections' weathers read, a weather's section found, and a section evaluated at the time now with its state written over the
/// environment state. A handle is the resource's address, used only while this game holds the reference it loaded.
/// </summary>
internal interface IStageEnv
{
    /// <summary>Starts the scans in the background the first time; never waits.</summary>
    void Prepare();

    /// <summary>Whether every scan has finished and matched once.</summary>
    bool Ready { get; }

    /// <summary>Why the duty sky can't be shown, once the scans have finished; null while they run or when all matched.</summary>
    string? Problem { get; }

    /// <summary>Starts loading the file, holding a reference; 0 when the game made no handle.</summary>
    nint Load(string path);

    /// <summary>Whether the file has loaded and its environment set instance is there.</summary>
    bool Loaded(nint handle);

    /// <summary>The weathers the file has a section for, in its order; empty until loaded.</summary>
    byte[] Weathers(nint handle);

    /// <summary>The section for the weather, checked to lie in the file's section array; 0 when there is none.</summary>
    nint Section(nint handle, byte weather);

    /// <summary>Evaluates the section at the time now and writes its state over the environment state at <paramref name="dest"/>.</summary>
    void Apply(nint section, nint dest);

    /// <summary>Gives the reference back; the handle and its sections are never touched again.</summary>
    void Release(nint handle);
}

/// <summary>Where the duty sky is: off, waiting for the scans, loading its file, shown, or failed (its problem says why).</summary>
internal enum StageSkyState
{
    Off,
    Waiting,
    Loading,
    Shown,
    Failed,
}

/// <summary>
/// A stage's duty sky (design decision 8, route B': the vault's Duty Scene Rebuild, "Another zone's environment" and live spike 4): the duty's
/// environment file loaded privately, the section of a weather found in it and, every frame, evaluated and written over the environment state
/// inside the state copy detour, before the plan's sections (<see cref="EnvSections.Frame"/>), so the user's environment overrides sit on top.
/// <list type="bullet">
/// <item>Started by the stage; it waits for the scans, then for the file (given up after <see cref="WorldStage.LoadSeconds"/>), then shows the
/// weather's section: <see cref="Active"/> set and the plan's <see cref="WorldPlan.DutySky"/> on, which turns the state copy hook on.</item>
/// <item>Stopped on every removal of the stage: the active flag cleared and the plan's sky taken out first, then the file's reference given
/// back. A failed scan, a file that didn't load, a weather the file lacks or a throw in the detour fail the sky alone, with a problem.</item>
/// </list>
/// No game access: the offline tests compile this file. Framework thread only, the detour's <see cref="Apply"/> included.
/// </summary>
internal sealed class StageSky(IStageEnv game, Func<WorldPlan> plan, Action<WorldPlan> apply, Action<string>? warn = null)
{
    public const string Unavailable = "The duty sky isn't available in this game version.";

    private double waited;
    // Whether a weather was asked for (SetWeather) before the file loaded, so the generated scene's pick doesn't replace it.
    private bool weatherAsked;
    // A throw in the detour, handled on the next tick (the detour never turns hooks off).
    private string? faulted;

    /// <summary>The file and default weather shown or about to be; null while off.</summary>
    public StageEnv? Env { get; private set; }

    /// <summary>The weather whose section is shown or about to be.</summary>
    public byte Weather { get; private set; }

    public StageSkyState State { get; private set; }

    /// <summary>The file's handle while held; 0 otherwise.</summary>
    public nint Handle { get; private set; }

    /// <summary>The section written each frame; 0 while none is found.</summary>
    public nint Section { get; private set; }

    /// <summary>The weathers the file has a section for, read once it has loaded.</summary>
    public byte[] Weathers { get; private set; } = [];

    /// <summary>Whether the detour writes the section's state (the flag it reads); cleared before the file is released.</summary>
    public bool Active { get; private set; }

    /// <summary>The frames the section's state was written since the sky was started.</summary>
    public long FramesApplied { get; private set; }

    /// <summary>Why the sky isn't shown, or the last weather refused; null when nothing went wrong.</summary>
    public string? Problem { get; private set; }

    /// <summary>Starts the scans in the background (the World editor's draw), so a show doesn't wait for them.</summary>
    public void Prepare() => game.Prepare();

    /// <summary>Shows <paramref name="env"/>'s default weather (another sky shown is stopped first): loaded now when the scans are done, else on a tick.</summary>
    public void Start(StageEnv env)
    {
        Stop("another sky");
        Env = env;
        Weather = env.Weather;
        weatherAsked = false;
        Problem = null;
        FramesApplied = 0;
        waited = 0;
        State = StageSkyState.Waiting;
        Advance(0);
    }

    /// <summary>The stage's tick: a fault in the detour fails the sky; the scans, then the file waited for.</summary>
    public void Tick(double seconds)
    {
        if (faulted is { } why)
        {
            faulted = null;
            Fail(why);
            return;
        }
        Advance(seconds);
    }

    /// <summary>Shows another weather's section: kept for the file while it loads, refused when the file has no section for it. Null, or why not.</summary>
    public string? SetWeather(byte weather)
    {
        switch (State)
        {
            case StageSkyState.Waiting or StageSkyState.Loading:
                Weather = weather;
                weatherAsked = true;
                return null;
            case StageSkyState.Shown:
                if (game.Section(Handle, weather) is not (var section and not 0))
                    return $"The duty sky has no weather {weather}.";
                Weather = weather;
                Section = section;
                return null;
            default:
                return "The duty sky isn't on.";
        }
    }

    /// <summary>
    /// The state copy detour's write, framework thread: while active, the section evaluated and written over <paramref name="dest"/>. A throw
    /// deactivates the sky at once and fails it on the next tick. Whether it wrote.
    /// </summary>
    public bool Apply(nint dest)
    {
        if (!Active || Section == 0)
            return false;
        try
        {
            game.Apply(Section, dest);
            FramesApplied++;
            return true;
        }
        catch (Exception e)
        {
            Active = false;
            faulted = $"The duty sky failed and was turned off: {e.GetType().Name}: {e.Message}";
            return false;
        }
    }

    /// <summary>Stops the sky: the active flag cleared and the plan's sky taken out, then the file's reference given back; nothing when off.</summary>
    public void Stop(string reason)
    {
        Release(reason);
        Env = null;
        Weathers = [];
        Problem = null;
        faulted = null;
        State = StageSkyState.Off;
    }

    private void Advance(double seconds)
    {
        if (State == StageSkyState.Waiting)
        {
            if (game.Problem is { } scans)
            {
                Fail($"{Unavailable} {scans}");
                return;
            }
            if (!game.Ready)
                return;
            nint handle = 0;
            try
            {
                handle = game.Load(Env!.Path);
            }
            catch (Exception e)
            {
                warn?.Invoke($"Loading the duty sky failed: {e.GetType().Name}: {e.Message}");
            }
            if (handle == 0)
            {
                Fail("The game didn't load the duty sky's file.");
                return;
            }
            Handle = handle;
            waited = 0;
            State = StageSkyState.Loading;
        }
        if (State != StageSkyState.Loading)
            return;
        if (!game.Loaded(Handle))
        {
            waited += seconds;
            if (waited >= WorldStage.LoadSeconds)
                Fail("The duty sky's file didn't load.");
            return;
        }
        Weathers = game.Weathers(Handle);
        // A generated scene's: the zone's most likely weather the file has, else the file's first; unless one was asked for meanwhile.
        if (!weatherAsked && Env!.Likely is { } likely)
            Weather = likely.FirstOrDefault(Weathers.Contains) is var pick and not 0 ? pick : Weathers.FirstOrDefault();
        if (game.Section(Handle, Weather) is not (var section and not 0))
        {
            Fail($"The duty sky's file has no weather {Weather}.");
            return;
        }
        Section = section;
        Active = true;
        State = StageSkyState.Shown;
        if (!plan().DutySky)
            apply(plan() with { DutySky = true });
    }

    /// <summary>Fails the sky with <paramref name="problem"/>: released as a stop releases it, the file and weather kept for the report.</summary>
    private void Fail(string problem)
    {
        Release("it failed");
        State = StageSkyState.Failed;
        Problem = problem;
        warn?.Invoke(problem);
    }

    /// <summary>The active flag and the section cleared and the plan's sky taken out, then the reference given back (a throw only warned).</summary>
    private void Release(string reason)
    {
        Active = false;
        Section = 0;
        if (plan().DutySky)
            apply(plan() with { DutySky = false });
        if (Handle == 0)
            return;
        var handle = Handle;
        Handle = 0;
        try
        {
            game.Release(handle);
        }
        catch (Exception e)
        {
            warn?.Invoke($"Releasing the duty sky's file failed ({reason}): {e.GetType().Name}: {e.Message}");
        }
    }
}
