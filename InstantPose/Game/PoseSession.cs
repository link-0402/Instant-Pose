using Dalamud.Plugin.Services;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>
/// Everything that touches the game for posing: GPose state, the actor tracker, the edit store and its writer, the
/// skeleton hooks, the physics freeze and the actors' model transforms, driven by one framework-tick handler so their order is
/// fixed. Edits, with their gestures, undo steps and pose captures, are dropped when their actor stops being tracked, when GPose
/// ends and on dispose; model transforms are put back to their originals when GPose ends and on dispose (first, while the
/// actors are still tracked), and forgotten with an actor that went. Built and disposed on the framework thread.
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
        History = new PoseHistory(Transforms);
        Gestures = new PoseGestures(Edits, History, Captures, Transforms);
        var hooks = new HookFactory(scanner, interop, log);
        // A failure part way must not leave hooks or patches behind: the user hot-reloads dev plugins.
        try
        {
            GPose = new GPoseService(clientState, hooks, log);
            Tracker = new ActorTracker(objects, hooks, log);
            Writer = new PoseWriter(Tracker, Edits, Captures);
            Skeletons = new SkeletonHooks(hooks, log, AfterBonePhysics);
            Physics = new PhysicsFreeze(scanner, log);
            Models = new ModelTransformService(Tracker, objects, Transforms, () => GPose.IsGPosing, hooks, log);
            Hooks = [GPose.EnterHook, GPose.ExitHook, Tracker.InitHook, Tracker.DtorHook, Tracker.TerminateHook, Skeletons.UpdateBonePhysics, Skeletons.FinalizeSkeletons,
                Models.SetPositionHook];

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

    /// <summary>The partials whose base and final pose the writer copies out. Framework thread only.</summary>
    public PoseCaptures Captures { get; } = new();

    /// <summary>The actors' model transforms (position, rotation and scale of the whole actor). Framework thread only.</summary>
    public ActorTransforms Transforms { get; } = new();

    /// <summary>Puts the model transforms on the game's draw objects.</summary>
    public ModelTransformService Models { get; } = null!;

    /// <summary>Undo and redo per actor, bone edits and model transforms. Framework thread only.</summary>
    public PoseHistory History { get; }

    /// <summary>The gesture API every editing tool goes through. Framework thread only.</summary>
    public PoseGestures Gestures { get; }

    public PhysicsFreeze Physics { get; } = null!;

    /// <summary>
    /// Each actor's stash (Brio's pose stash, kept as edits): an <see cref="EditStore.Snapshot"/> whose part for the actor
    /// <see cref="PoseGestures.Replace"/> gives back. Dropped with the actor's edits. Framework thread only.
    /// </summary>
    public Dictionary<int, BoneEdit[]> Stash { get; } = [];

    /// <summary>Each actor's last applied import and the options it ran with, for Reapply. Dropped with the actor's edits. Framework thread only.</summary>
    public Dictionary<int, (ImportSource Source, ImportOptions Options)> LastImports { get; } = [];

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
            Models.Tick();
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
        Models.RestoreAll();
        Tracker.Clear("GPose ended");
        DropAll();
        Writer.SetProbe(null);
        Physics.Disable("GPose ended");
    }

    private void OnActorRemoved(int objectIndex)
    {
        Models.Forget(objectIndex);
        var dropped = Edits.ClearActor(objectIndex);
        Gestures.Drop(objectIndex);
        History.Clear(objectIndex);
        Captures.ClearActor(objectIndex);
        Stash.Remove(objectIndex);
        LastImports.Remove(objectIndex);
        if (dropped > 0)
            log.Information($"Dropped {dropped} edits of actor {objectIndex}.");
    }

    /// <summary>Drops every edit with the gestures, the undo steps, the captures, the stashes and the imports to reapply that go with them.</summary>
    private void DropAll()
    {
        Edits.ClearAll();
        Gestures.Reset();
        History.ClearAll();
        Captures.ClearAll();
        Transforms.ClearAll();
        Stash.Clear();
        LastImports.Clear();
    }

    public void Dispose()
    {
        framework.Update -= OnUpdate;
        // The actors are still tracked: their model transforms go back first.
        Models?.RestoreAll();
        Models?.Dispose();
        if (GPose != null)
            GPose.StateChanged -= OnGPoseChanged;
        if (Tracker != null)
            Tracker.ActorRemoved -= OnActorRemoved;
        Skeletons?.Dispose();
        Physics?.Dispose();
        Tracker?.Dispose();
        GPose?.Dispose();
        DropAll();
    }
}
