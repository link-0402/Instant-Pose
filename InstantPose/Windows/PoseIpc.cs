using System.Numerics;
using System.Text;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using InstantPose.Game;
using InstantPose.Posing;

namespace InstantPose.Windows;

/// <summary>
/// Instant Pose's own IPC gates (p8-map decision 8 b, rows 177 and 178) and the game side of <see cref="PoseApi"/>, whose handlers every gate
/// calls. Registered while the Settings window's "Allow other plugins to pose" is on (<see cref="Configuration.AllowPoseIpc"/>, on by default),
/// checked once a tick so a settings hold's release is followed too; <c>InstantPose.Initialized</c> is sent when they are registered, once the
/// posing core runs, and <c>InstantPose.Disposed</c> before they are unregistered (switched off, the plugin unloading), only after an
/// Initialized. <c>InstantPose.PosingChanged</c> sends whether the game is in GPose each time it enters or leaves it, while registered. The
/// event gates are never unregistered. A call on the framework thread runs there and then; from another thread it is handed to the
/// framework thread and waited for at most <see cref="WaitLimit"/>, after which it is dropped unrun (<see cref="PoseApiCode.Timeout"/>), never
/// blocking the framework thread. A pose call watches the actor's partials so the writer copies them (a frame later: the first call answers
/// <see cref="PoseApiCode.NotCopiedYet"/>); the watches it put on come off after <see cref="IdleFrames"/> frames without a call on the actor,
/// when switched off and on dispose, and are forgotten with an actor that went and when GPose ends.
/// </summary>
internal sealed class PoseIpc : IPoseApiGame, IDisposable
{
    public const string Prefix = "InstantPose.";

    /// <summary>How long a call from another thread waits for the framework thread.</summary>
    public static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(5);

    /// <summary>The frames without a pose call on an actor after which the watches the IPC put on it come off.</summary>
    public const int IdleFrames = 600;

    /// <summary>The gates, as another plugin types them; the events' are what they send.</summary>
    public static readonly (string Name, bool Event, string Signature)[] Gates =
    [
        ("ApiVersion", false, "() -> (int Major, int Minor)"),
        ("IsReady", false, "() -> bool"),
        ("InGPose", false, "() -> bool"),
        ("GetPoseJson", false, "(int objectIndex) -> (int Code, string Reason, string? Json)"),
        ("LoadPoseJson", false, "(int objectIndex, string json, int parts: 1 rotation | 2 position | 4 scale) -> (int Code, string Reason)"),
        ("ResetPose", false, "(int objectIndex) -> (int Code, string Reason)"),
        ("GetModelTransform", false, "(int objectIndex) -> (int Code, string Reason, Vector3 Position, Quaternion Rotation, Vector3 Scale)"),
        ("SetModelTransform", false, "(int objectIndex, Vector3 position, Quaternion rotation, Vector3 scale) -> (int Code, string Reason)"),
        ("Initialized", true, "()"),
        ("Disposed", true, "()"),
        ("PosingChanged", true, "(bool inGPose)"),
    ];

    private readonly IFramework framework;
    private readonly PoseSession session;
    private readonly PoseEditor editor;
    private readonly ImportPreview import;
    private readonly SceneLoading? sceneLoad;
    private readonly Configuration config;
    private readonly Action save;
    private readonly IPluginLog log;
    private readonly ICallGateProvider<(int, int)> apiVersion;
    private readonly ICallGateProvider<bool> isReady;
    private readonly ICallGateProvider<bool> inGPose;
    private readonly ICallGateProvider<int, (int, string, string?)> getPoseJson;
    private readonly ICallGateProvider<int, string, int, (int, string)> loadPoseJson;
    private readonly ICallGateProvider<int, (int, string)> resetPose;
    private readonly ICallGateProvider<int, (int, string, Vector3, Quaternion, Vector3)> getModelTransform;
    private readonly ICallGateProvider<int, Vector3, Quaternion, Vector3, (int, string)> setModelTransform;
    private readonly ICallGateProvider<object> initialized;
    private readonly ICallGateProvider<object> disposedEvent;
    private readonly ICallGateProvider<bool, object> posingChanged;
    // The watches the IPC put on, by actor, and the session frame of its last pose call.
    private readonly Dictionary<int, (HashSet<PartialKey> Keys, long Used)> watches = [];
    private bool initializedSent;
    private bool disposed;

    public PoseIpc(IDalamudPluginInterface pi, IFramework framework, PoseSession session, PoseEditor editor, ImportPreview import, SceneLoading? sceneLoad,
        Configuration config, Action save, IPluginLog log)
    {
        this.framework = framework;
        this.session = session;
        this.editor = editor;
        this.import = import;
        this.sceneLoad = sceneLoad;
        this.config = config;
        this.save = save;
        this.log = log;
        Api = new PoseApi(this, session.Gestures, session.History, session.Transforms, () => config.AllowPoseIpc && !disposed,
            error => log.Warning(error, "An IPC call of Instant Pose's failed."));
        apiVersion = pi.GetIpcProvider<(int, int)>(Prefix + "ApiVersion");
        isReady = pi.GetIpcProvider<bool>(Prefix + "IsReady");
        inGPose = pi.GetIpcProvider<bool>(Prefix + "InGPose");
        getPoseJson = pi.GetIpcProvider<int, (int, string, string?)>(Prefix + "GetPoseJson");
        loadPoseJson = pi.GetIpcProvider<int, string, int, (int, string)>(Prefix + "LoadPoseJson");
        resetPose = pi.GetIpcProvider<int, (int, string)>(Prefix + "ResetPose");
        getModelTransform = pi.GetIpcProvider<int, (int, string, Vector3, Quaternion, Vector3)>(Prefix + "GetModelTransform");
        setModelTransform = pi.GetIpcProvider<int, Vector3, Quaternion, Vector3, (int, string)>(Prefix + "SetModelTransform");
        initialized = pi.GetIpcProvider<object>(Prefix + "Initialized");
        disposedEvent = pi.GetIpcProvider<object>(Prefix + "Disposed");
        posingChanged = pi.GetIpcProvider<bool, object>(Prefix + "PosingChanged");
        session.GPose.StateChanged += OnGPoseChanged;
        Sync();
    }

    /// <summary>The handlers the gates call.</summary>
    public PoseApi Api { get; }

    /// <summary>Whether the call gates are registered now.</summary>
    public bool Registered { get; private set; }

    /// <summary>The Settings window's switch: saved at once, the gates following on this call.</summary>
    public bool Allowed
    {
        get => config.AllowPoseIpc;
        set
        {
            if (config.AllowPoseIpc == value)
                return;
            config.AllowPoseIpc = value;
            save();
            Sync();
        }
    }

    /// <summary>The actors whose partials the IPC watches now, for the Bridge.</summary>
    public IReadOnlyCollection<int> Watching => watches.Keys;

    /// <summary>Once a tick: the gates follow the setting (a settings hold's release sets it back unseen), and idle watches come off.</summary>
    public void Tick(IFramework _)
    {
        Sync();
        foreach (var (objectIndex, entry) in watches.ToArray())
            if (session.Frame - entry.Used > IdleFrames)
                Unwatch(objectIndex);
    }

    /// <summary>A tracked actor went: its watches are forgotten without unwatching, so the next actor at its index starts afresh.</summary>
    public void ActorRemoved(int objectIndex) => watches.Remove(objectIndex);

    private void OnGPoseChanged(bool gposing)
    {
        // The session dropped every capture and watch at GPose's end before this handler.
        if (!gposing)
            watches.Clear();
        if (Registered)
            Send(() => posingChanged.SendMessage(gposing), "PosingChanged");
    }

    private void Sync()
    {
        var wanted = config.AllowPoseIpc && !disposed;
        if (wanted == Registered)
            return;
        if (wanted)
            Register();
        else
            Unregister();
    }

    private void Register()
    {
        apiVersion.RegisterFunc(() => (PoseApi.Major, PoseApi.Minor));
        isReady.RegisterFunc(() => OnFramework(() => Api.IsReady, _ => false));
        inGPose.RegisterFunc(() => OnFramework(() => Api.InGPose, _ => false));
        getPoseJson.RegisterFunc(index => OnFramework(() =>
        {
            var (result, json) = Api.GetPoseJson(index);
            return ((int)result.Code, result.Reason, json);
        }, refused => ((int)refused.Code, refused.Reason, (string?)null)));
        loadPoseJson.RegisterFunc((index, json, parts) => OnFramework(() => Wire(Api.LoadPoseJson(index, json, parts)), Wire));
        resetPose.RegisterFunc(index => OnFramework(() => Wire(Api.ResetPose(index)), Wire));
        getModelTransform.RegisterFunc(index => OnFramework(() =>
        {
            var (result, transform) = Api.GetModelTransform(index);
            return transform is { } value
                ? ((int)result.Code, result.Reason, value.Position, value.Rotation, value.Scale)
                : ((int)result.Code, result.Reason, Vector3.Zero, Quaternion.Identity, Vector3.One);
        }, refused => ((int)refused.Code, refused.Reason, Vector3.Zero, Quaternion.Identity, Vector3.One)));
        setModelTransform.RegisterFunc((index, position, rotation, scale) => OnFramework(() => Wire(Api.SetModelTransform(index, position, rotation, scale)), Wire));
        Registered = true;
        log.Information("Instant Pose's IPC is registered.");
        Send(initialized.SendMessage, "Initialized");
        initializedSent = true;
    }

    private void Unregister()
    {
        // Disposed first, while the gates still answer; only after an Initialized.
        if (initializedSent)
            Send(disposedEvent.SendMessage, "Disposed");
        initializedSent = false;
        apiVersion.UnregisterFunc();
        isReady.UnregisterFunc();
        inGPose.UnregisterFunc();
        getPoseJson.UnregisterFunc();
        loadPoseJson.UnregisterFunc();
        resetPose.UnregisterFunc();
        getModelTransform.UnregisterFunc();
        setModelTransform.UnregisterFunc();
        Registered = false;
        foreach (var objectIndex in watches.Keys.ToArray())
            Unwatch(objectIndex);
        log.Information("Instant Pose's IPC is unregistered.");
    }

    /// <summary>An event sent; a subscriber's failure is logged, never ours.</summary>
    private void Send(Action send, string name)
    {
        try
        {
            send();
        }
        catch (Exception error)
        {
            log.Warning(error, $"Sending {Prefix}{name} failed.");
        }
    }

    private static (int, string) Wire(PoseApiResult result) => ((int)result.Code, result.Reason);

    /// <summary>
    /// Runs <paramref name="run"/> on the framework thread: there and then when called on it, else handed to it and waited for at most
    /// <see cref="WaitLimit"/>. Not begun by then, it is dropped and never runs (<paramref name="refused"/> with <see cref="PoseApiCode.Timeout"/>);
    /// begun, it is waited for to the end. After the plugin unloaded, <paramref name="refused"/> with <see cref="PoseApiCode.NotReady"/>.
    /// </summary>
    private T OnFramework<T>(Func<T> run, Func<PoseApiResult, T> refused)
    {
        var gone = new PoseApiResult(PoseApiCode.NotReady, "Instant Pose is unloading.");
        if (disposed)
            return refused(gone);
        if (framework.IsInFrameworkUpdateThread)
            return run();
        var gate = new Lock();
        var started = false;
        var dropped = false;
        Task<T> task;
        try
        {
            task = framework.RunOnFrameworkThread(() =>
            {
                lock (gate)
                {
                    if (dropped)
                        return refused(gone);
                    started = true;
                }
                return disposed ? refused(gone) : run();
            });
        }
        catch (Exception error)
        {
            log.Warning(error, "An IPC call couldn't be handed to the framework thread.");
            return refused(gone);
        }
        try
        {
            if (task.Wait(WaitLimit))
                return task.Result;
            lock (gate)
            {
                if (!started)
                {
                    dropped = true;
                    return refused(new PoseApiResult(PoseApiCode.Timeout, $"The framework thread didn't take the call within {WaitLimit.TotalSeconds:0} s; nothing was done."));
                }
            }
            return task.GetAwaiter().GetResult();
        }
        // The framework cancelled the task (shutting down) or it faulted: never the caller's exception.
        catch (Exception error)
        {
            log.Warning(error, "An IPC call on the framework thread didn't complete.");
            return refused(gone);
        }
    }

    // ---- IPoseApiGame ----

    public bool Ready => !disposed;

    public bool InGPose => session.GPose.IsGPosing;

    public bool Tracked(int objectIndex) => session.Tracker.Find(objectIndex) != null;

    public string? Busy => BusyState.Any;

    public string? BusyOn(int objectIndex) => BusyState.On(objectIndex);

    // An import waiting to preview begins on the editor's actor (ImportPreview.Begin).
    private PoseBusy BusyState => new(editor.ActorIndex, editor.ModelEditing, editor.FieldEditing, import.Pending, sceneLoad?.Loader.Running == true);

    public bool Copied(int objectIndex)
    {
        if (session.Tracker.Find(objectIndex) is not { } actor)
            return false;
        var keys = watches.TryGetValue(objectIndex, out var entry) ? entry.Keys : [];
        // Only the watches put on here are ours to take off.
        foreach (var key in ImportPreview.PoseKeys(actor))
            if (session.Captures.Watch(key))
                keys.Add(key);
        watches[objectIndex] = (keys, session.Frame);
        return ImportPreview.PoseKeys(actor).All(key =>
            session.Captures.Latest(key) is { } capture && capture.Partial == actor.Slots[(int)key.Slot].Model.Partial(key.Partial));
    }

    public string? PoseJson(int objectIndex, out string? problem)
    {
        problem = null;
        if (session.Tracker.Find(objectIndex) is not { } actor)
        {
            problem = "The actor isn't tracked any more.";
            return null;
        }
        return import.PoseOf(actor, out problem) is { } file ? Encoding.UTF8.GetString(PoseFiles.Write(file)) : null;
    }

    public PoseLoadPlan? PlanLoad(int objectIndex, PoseFile pose, ImportOptions options, out string? problem)
    {
        problem = null;
        if (session.Tracker.Find(objectIndex) is not { } actor)
        {
            problem = "The actor isn't tracked any more.";
            return null;
        }
        var keys = Keys(actor, SkeletonSlot.Body);
        if (keys.Count == 0)
        {
            problem = "The actor has no skeleton to pose.";
            return null;
        }
        var plan = ImportChoice.Plan(ImportSource.Of(pose, "IPC"), options, actor.Body.Model, [], editor.Filter.Categories, slot => LiveSlot(actor, slot),
            session.Models.SetPositionHook.State == HookState.Installed);
        keys.AddRange(plan.Slots.SelectMany(slot => Keys(actor, slot)));
        var written = ExpressionSliders.ImportWrites(plan, actor.Body.Model);
        var set = session.ExpressionData.Sets.GetValueOrDefault(actor.Body.RaceSexId);
        // The weights as a target is built: beginning the load's group may cancel a preview, which puts them back, and they go to 0 only after.
        return new PoseLoadPlan(keys, (key, partial, current) =>
            ExpressionSliders.ImportTarget(plan, key.Slot, partial, current, set, actor.Body.Face, session.Expressions.Get(objectIndex), written), written);
    }

    public ActorTransform? ModelNow(int objectIndex) =>
        session.Tracker.Find(objectIndex) is not { } actor ? null
        : session.Transforms.Get(objectIndex) is { } pose ? pose.Value
        : session.Transforms.Waiting(objectIndex) ?? session.Models.Read(actor);

    public bool SetModel(int objectIndex, ActorTransform value) => session.Tracker.Find(objectIndex) is { } actor && session.Models.Set(actor, value);

    /// <summary>The partials of the slot a pose goes on: every one with bones, a rest pose and parents before their children (the scene loader's).</summary>
    private static List<PartialKey> Keys(ActorPose actor, SkeletonSlot slot)
    {
        var keys = new List<PartialKey>();
        foreach (var partial in actor.Slots[(int)slot].Model.Partials)
            if (partial is { Bones.Length: > 0, Description: not null } && OffsetConverter.Fits(partial))
                keys.Add(new PartialKey(actor.ObjectIndex, slot, partial.Index));
        return keys;
    }

    /// <summary>The slot's skeleton when the actor has something out there with bones, else null (the import's).</summary>
    private static Skeleton? LiveSlot(ActorPose actor, SkeletonSlot slot) =>
        actor.Slots[(int)slot] is { DrawObject: not 0 } live && live.Model.Partials.Any(partial => partial is { Bones.Length: > 0 }) ? live.Model : null;

    private void Unwatch(int objectIndex)
    {
        if (!watches.Remove(objectIndex, out var entry))
            return;
        foreach (var key in entry.Keys)
            session.Captures.Unwatch(key);
    }

    public void Dispose()
    {
        session.GPose.StateChanged -= OnGPoseChanged;
        disposed = true;
        // Disposed is sent and the gates unregistered while the session still runs.
        Sync();
    }
}
