using Dalamud.Plugin.Services;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>
/// Everything that touches the game for posing: GPose state, the actor tracker, the edit store and its writer, the
/// skeleton hooks and the physics freeze, driven by one framework-tick handler so their order is fixed. Edits are
/// dropped when their actor stops being tracked, when GPose ends and on dispose. Built and disposed on the framework
/// thread.
/// </summary>
internal sealed class PoseSession : IDisposable
{
    private readonly IFramework framework;
    private readonly IPluginLog log;
    private readonly HookStatus tickErrors = new("Pose session tick", "framework tick");

    public PoseSession(IFramework framework, IClientState clientState, IObjectTable objects, ISigScanner scanner, IGameInteropProvider interop, IPluginLog log)
    {
        this.framework = framework;
        this.log = log;
        HookStatus.FrameworkThreadId = Environment.CurrentManagedThreadId;
        var hooks = new HookFactory(scanner, interop, log);
        // A failure part way must not leave hooks or patches behind: the user hot-reloads dev plugins.
        try
        {
            GPose = new GPoseService(clientState, hooks, log);
            Tracker = new ActorTracker(objects, hooks, log);
            Writer = new PoseWriter(Tracker, Edits);
            Skeletons = new SkeletonHooks(hooks, log, AfterBonePhysics);
            Physics = new PhysicsFreeze(scanner, log);
            Hooks = [GPose.EnterHook, GPose.ExitHook, Tracker.InitHook, Tracker.DtorHook, Tracker.TerminateHook, Skeletons.UpdateBonePhysics, Skeletons.FinalizeSkeletons];

            GPose.StateChanged += OnGPoseChanged;
            Tracker.ActorRemoved += OnActorRemoved;
            log.Information($"Pose session started; {(GPose.IsGPosing ? "in GPose" : "not in GPose")}.");
            if (GPose.IsGPosing)
                Tracker.Walk("walk at plugin start");
            framework.Update += OnUpdate;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public GPoseService GPose { get; } = null!;

    public ActorTracker Tracker { get; } = null!;

    public SkeletonHooks Skeletons { get; } = null!;

    /// <summary>The bone edits. Safe to change from any thread.</summary>
    public EditStore Edits { get; } = new();

    public PoseWriter Writer { get; } = null!;

    public PhysicsFreeze Physics { get; } = null!;

    /// <summary>Every hook, in the order the debug view lists them.</summary>
    public IReadOnlyList<HookStatus> Hooks { get; } = [];

    /// <summary>Framework ticks since the session started.</summary>
    public long Frame { get; private set; }

    /// <summary>Runs in the <c>UpdateBonePhysics</c> detour after the game's function, inside its try.</summary>
    private void AfterBonePhysics()
    {
        if (GPose.IsGPosing)
            Writer.Write();
    }

    private void OnUpdate(IFramework _)
    {
        try
        {
            HookStatus.FrameworkThreadId = Environment.CurrentManagedThreadId;
            Frame++;
            foreach (var hook in Hooks)
                hook.Roll();
            GPose.Tick();
            Physics.Tick(GPose.IsGPosing);
            Tracker.Tick(GPose.IsGPosing);
        }
        catch (Exception error)
        {
            tickErrors.Fail(error, log);
        }
    }

    private void OnGPoseChanged(bool gposing)
    {
        if (gposing)
        {
            Tracker.Walk("walk at GPose start");
            return;
        }
        Tracker.Clear("GPose ended");
        Edits.ClearAll();
        Writer.SetProbe(null);
        Physics.Disable("GPose ended");
    }

    private void OnActorRemoved(int objectIndex)
    {
        var dropped = Edits.ClearActor(objectIndex);
        if (dropped > 0)
            log.Information($"Dropped {dropped} edits of actor {objectIndex}.");
    }

    public void Dispose()
    {
        framework.Update -= OnUpdate;
        if (GPose != null)
            GPose.StateChanged -= OnGPoseChanged;
        if (Tracker != null)
            Tracker.ActorRemoved -= OnActorRemoved;
        Skeletons?.Dispose();
        Physics?.Dispose();
        Tracker?.Dispose();
        GPose?.Dispose();
        Edits.ClearAll();
    }
}
