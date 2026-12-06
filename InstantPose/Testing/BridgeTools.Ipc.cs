using System.Numerics;
using System.Text.Json.Nodes;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Ipc.Exceptions;
using InstantPose.Game;
using InstantPose.Windows;

namespace InstantPose.Testing;

/// <summary>
/// The IPC tool (P8.6, p8-map section 9): list (read only, the default) reports our gates as another plugin sees them (each subscriber's
/// HasFunction), the switch, and the events this tool heard through its own subscriptions; call invokes one of our gates through
/// <c>GetIpcSubscriber</c>, as another plugin would, from the bridge's worker thread (the gate hops to the framework thread) or, with
/// on_framework, from the framework thread (the gate runs there and then), and replies with its code and reason and the actor's undo and edit
/// counts before and after; allow flips the switch under the settings hold, which puts it back at release. plugins (P8.7a, read only) reports
/// Penumbra's, Glamourer's and Customize+'s status lines and the Brio and Ktisis banner's state; allow_plugin flips one of their Allow
/// switches under the settings hold, as allow does.
/// </summary>
internal sealed partial class BridgeTools
{
    // How many times call sends GetPoseJson or LoadPoseJson while it answers NotCopiedYet.
    private const int IpcAttempts = 5;

    private readonly Dictionary<string, ICallGateSubscriber> ipcGates = new(StringComparer.Ordinal);
    private ICallGateSubscriber<object>? ipcInitialized;
    private ICallGateSubscriber<object>? ipcDisposed;
    private ICallGateSubscriber<bool, object>? ipcPosingChanged;
    private int heardInitialized;
    private int heardDisposed;
    private int heardPosingChanged;
    private bool? heardPosing;

    /// <summary>Instant Pose's own IPC, set once it runs; null before and after.</summary>
    public PoseIpc? Ipc { get; set; }

    /// <summary>The other plugins' switches, status and banner (P8.7a), set once they run; null before and after.</summary>
    public OtherPlugins? OtherPlugins { get; set; }

    /// <summary>Our gates' subscribers, made once, and the events heard from now on (made before the IPC, so its first Initialized is heard).</summary>
    private void WatchIpcEvents()
    {
        ipcGates["ApiVersion"] = pi.GetIpcSubscriber<(int, int)>(PoseIpc.Prefix + "ApiVersion");
        ipcGates["IsReady"] = pi.GetIpcSubscriber<bool>(PoseIpc.Prefix + "IsReady");
        ipcGates["InGPose"] = pi.GetIpcSubscriber<bool>(PoseIpc.Prefix + "InGPose");
        ipcGates["GetPoseJson"] = pi.GetIpcSubscriber<int, (int, string, string?)>(PoseIpc.Prefix + "GetPoseJson");
        ipcGates["LoadPoseJson"] = pi.GetIpcSubscriber<int, string, int, (int, string)>(PoseIpc.Prefix + "LoadPoseJson");
        ipcGates["ResetPose"] = pi.GetIpcSubscriber<int, (int, string)>(PoseIpc.Prefix + "ResetPose");
        ipcGates["GetModelTransform"] = pi.GetIpcSubscriber<int, (int, string, Vector3, Quaternion, Vector3)>(PoseIpc.Prefix + "GetModelTransform");
        ipcGates["SetModelTransform"] = pi.GetIpcSubscriber<int, Vector3, Quaternion, Vector3, (int, string)>(PoseIpc.Prefix + "SetModelTransform");
        ipcInitialized = pi.GetIpcSubscriber<object>(PoseIpc.Prefix + "Initialized");
        ipcInitialized.Subscribe(HeardInitialized);
        ipcDisposed = pi.GetIpcSubscriber<object>(PoseIpc.Prefix + "Disposed");
        ipcDisposed.Subscribe(HeardDisposed);
        ipcPosingChanged = pi.GetIpcSubscriber<bool, object>(PoseIpc.Prefix + "PosingChanged");
        ipcPosingChanged.Subscribe(HeardPosingChanged);
    }

    private void UnwatchIpcEvents()
    {
        ipcInitialized?.Unsubscribe(HeardInitialized);
        ipcDisposed?.Unsubscribe(HeardDisposed);
        ipcPosingChanged?.Unsubscribe(HeardPosingChanged);
    }

    private void HeardInitialized() => Interlocked.Increment(ref heardInitialized);

    private void HeardDisposed() => Interlocked.Increment(ref heardDisposed);

    private void HeardPosingChanged(bool gposing)
    {
        heardPosing = gposing;
        Interlocked.Increment(ref heardPosingChanged);
    }

    /// <summary>Runs on the bridge's worker thread: a call goes through the gate from there, as another plugin's would.</summary>
    private JsonNode IpcTool(JsonObject arguments)
    {
        var action = String(arguments, "action") ?? "list";
        switch (action)
        {
            case "list":
                return OnFramework(IpcList);
            case "allow":
            {
                if (arguments["enabled"] is not JsonValue value || !value.TryGetValue<bool>(out var enabled))
                    throw new ArgumentException("Give enabled (true or false).");
                OnFramework(() =>
                {
                    var ipc = Ipc ?? throw new ArgumentException("Instant Pose's IPC isn't running.");
                    ipc.Allowed = enabled;
                    return 0;
                });
                framework.DelayTicks(2).GetAwaiter().GetResult();
                return OnFramework(IpcList);
            }
            case "call":
                return IpcCall(arguments);
            case "plugins":
                return OnFramework(PluginsNode);
            case "allow_plugin":
            {
                var plugin = String(arguments, "plugin") switch
                {
                    "penumbra" => LinkPlugin.Penumbra,
                    "glamourer" => LinkPlugin.Glamourer,
                    "customizeplus" => LinkPlugin.CustomizePlus,
                    _ => throw new ArgumentException("Give plugin: penumbra, glamourer or customizeplus."),
                };
                if (arguments["enabled"] is not JsonValue value || !value.TryGetValue<bool>(out var enabled))
                    throw new ArgumentException("Give enabled (true or false).");
                return OnFramework(() =>
                {
                    var plugins = OtherPlugins ?? throw new ArgumentException("Instant Pose's plugin switches aren't running.");
                    plugins.SetAllowed(plugin, enabled);
                    return PluginsNode();
                });
            }
            default:
                throw new ArgumentException($"Unknown action '{action}': list, call, allow, plugins or allow_plugin.");
        }
    }

    /// <summary>The status lines and the banner's state, as the Settings window and the posing window show them.</summary>
    private JsonNode PluginsNode()
    {
        var plugins = OtherPlugins ?? throw new ArgumentException("Instant Pose's plugin switches aren't running.");
        var banner = plugins.Banner;
        var brio = plugins.Presence(PosingPlugins.Brio);
        var ktisis = plugins.Presence(PosingPlugins.Ktisis);
        return new JsonObject
        {
            ["settingsHeld"] = settings.Held,
            ["cacheMilliseconds"] = PosingPlugins.CacheMilliseconds,
            ["integrations"] = new JsonArray([.. OtherPlugins.Integrations.Select(plugin => plugins.Status(plugin)).Select(status => (JsonNode)new JsonObject
            {
                ["plugin"] = ActorLinks.Name(status.Plugin),
                ["internalName"] = PluginStatus.InternalName(status.Plugin),
                ["loaded"] = status.Loaded,
                ["version"] = status.Version,
                ["answers"] = status.Answers,
                ["allowed"] = status.Allowed,
                ["lastRefusal"] = status.LastRefusal?.Text,
                ["lastRefusalAt"] = status.LastRefusal?.At.ToString("O"),
                ["text"] = status.Text,
            })]),
            ["brio"] = new JsonObject { ["loaded"] = brio.Loaded, ["version"] = brio.Version },
            ["ktisis"] = new JsonObject { ["loaded"] = ktisis.Loaded, ["version"] = ktisis.Version, ["isPosing"] = plugins.KtisisPosing },
            ["banner"] = banner == null ? null : new JsonObject { ["text"] = banner.Text, ["warning"] = banner.Warning },
            // What Copy support info would put on the clipboard now (P8.7b).
            ["supportInfo"] = plugins.SupportText(),
        };
    }

    private JsonNode IpcList() => new JsonObject
    {
        ["running"] = Ipc != null,
        ["allowed"] = Ipc?.Allowed,
        ["registered"] = Ipc?.Registered,
        ["watching"] = new JsonArray([.. (Ipc?.Watching ?? []).Order().Select(index => (JsonNode)index)]),
        ["version"] = $"{PoseApi.Major}.{PoseApi.Minor}",
        ["gates"] = new JsonArray([.. PoseIpc.Gates.Select(gate => (JsonNode)new JsonObject
        {
            ["name"] = PoseIpc.Prefix + gate.Name,
            ["kind"] = gate.Event ? "event" : "function",
            ["signature"] = gate.Signature,
            // As another plugin sees it: whether a function is registered behind the name (events have none).
            ["hasFunction"] = ipcGates.TryGetValue(gate.Name, out var subscriber) ? subscriber.HasFunction : null,
        })]),
        ["codes"] = new JsonObject(Enum.GetValues<PoseApiCode>().Select(code => KeyValuePair.Create(((int)code).ToString(), (JsonNode?)code.ToString()))),
        ["heard"] = new JsonObject
        {
            ["initialized"] = Volatile.Read(ref heardInitialized),
            ["disposed"] = Volatile.Read(ref heardDisposed),
            ["posingChanged"] = Volatile.Read(ref heardPosingChanged),
            ["lastPosing"] = heardPosing,
        },
    };

    /// <summary>One of our gates invoked through its subscriber, with the actor's undo and edit counts around it.</summary>
    private JsonNode IpcCall(JsonObject arguments)
    {
        var name = String(arguments, "gate") ?? throw new ArgumentException("Give gate: one of " + string.Join(", ", PoseIpc.Gates.Where(gate => !gate.Event).Select(gate => gate.Name)) + ".");
        if (name.StartsWith(PoseIpc.Prefix, StringComparison.Ordinal))
            name = name[PoseIpc.Prefix.Length..];
        if (!ipcGates.TryGetValue(name, out var subscriber))
            throw new ArgumentException($"No function gate {PoseIpc.Prefix}{name}.");
        var index = Int(arguments, "index") ?? GPoseIndices.First;
        var onFramework = Bool(arguments, "on_framework");
        var node = new JsonObject { ["gate"] = PoseIpc.Prefix + name, ["index"] = index, ["thread"] = onFramework ? "framework" : "worker" };
        var before = OnFramework(() => (session.History.UndoCount(index), session.Edits.Snapshot.Count(edit => edit.Key.ObjectIndex == index), session.Transforms.Get(index) != null));
        try
        {
            // A pose call's first answer on an actor is NotCopiedYet (it watches the actor's partials a frame ahead): called again two frames later, a few times.
            var attempts = 0;
            JsonObject reply;
            while (true)
            {
                attempts++;
                reply = onFramework ? OnFramework(() => Invoke(name, subscriber, arguments)) : Invoke(name, subscriber, arguments);
                if (attempts >= IpcAttempts || name is not ("GetPoseJson" or "LoadPoseJson") || reply["code"]?.GetValue<int>() != (int)PoseApiCode.NotCopiedYet)
                    break;
                framework.DelayTicks(2).GetAwaiter().GetResult();
            }
            node["attempts"] = attempts;
            foreach (var (key, value) in reply.ToArray())
            {
                reply.Remove(key);
                node[key] = value;
            }
        }
        catch (IpcNotReadyError error)
        {
            node["notRegistered"] = true;
            node["error"] = error.Message;
        }
        var after = OnFramework(() => (session.History.UndoCount(index), session.Edits.Snapshot.Count(edit => edit.Key.ObjectIndex == index), session.Transforms.Get(index) != null));
        node["undo"] = new JsonObject { ["before"] = before.Item1, ["after"] = after.Item1 };
        node["edits"] = new JsonObject { ["before"] = before.Item2, ["after"] = after.Item2 };
        node["modelOverride"] = new JsonObject { ["before"] = before.Item3, ["after"] = after.Item3 };
        return node;
    }

    private static JsonObject Invoke(string name, ICallGateSubscriber subscriber, JsonObject arguments)
    {
        var index = Int(arguments, "index") ?? GPoseIndices.First;
        switch (name)
        {
            case "ApiVersion":
            {
                var (major, minor) = ((ICallGateSubscriber<(int, int)>)subscriber).InvokeFunc();
                return new JsonObject { ["major"] = major, ["minor"] = minor };
            }
            case "IsReady":
            case "InGPose":
                return new JsonObject { ["value"] = ((ICallGateSubscriber<bool>)subscriber).InvokeFunc() };
            case "GetPoseJson":
            {
                var (code, reason, json) = ((ICallGateSubscriber<int, (int, string, string?)>)subscriber).InvokeFunc(index);
                var reply = Coded(code, reason);
                reply["bytes"] = json?.Length;
                if (json != null)
                    reply["bones"] = (JsonNode.Parse(json)?["Bones"] as JsonObject)?.Count;
                if (Bool(arguments, "include_json"))
                    reply["json"] = json;
                return reply;
            }
            case "LoadPoseJson":
            {
                var json = String(arguments, "json") ?? (arguments["json"] is JsonObject pose ? pose.ToJsonString() : null);
                var (code, reason) = ((ICallGateSubscriber<int, string, int, (int, string)>)subscriber).InvokeFunc(index, json!, Parts(arguments));
                return Coded(code, reason);
            }
            case "ResetPose":
            {
                var (code, reason) = ((ICallGateSubscriber<int, (int, string)>)subscriber).InvokeFunc(index);
                return Coded(code, reason);
            }
            case "GetModelTransform":
            {
                var (code, reason, position, rotation, scale) = ((ICallGateSubscriber<int, (int, string, Vector3, Quaternion, Vector3)>)subscriber).InvokeFunc(index);
                var reply = Coded(code, reason);
                reply["position"] = new JsonArray(position.X, position.Y, position.Z);
                reply["rotation"] = new JsonArray(rotation.X, rotation.Y, rotation.Z, rotation.W);
                reply["scale"] = new JsonArray(scale.X, scale.Y, scale.Z);
                return reply;
            }
            case "SetModelTransform":
            {
                var rotation = arguments["rotation"] is JsonArray { Count: 4 } turn
                    ? new System.Numerics.Quaternion(turn[0]!.GetValue<float>(), turn[1]!.GetValue<float>(), turn[2]!.GetValue<float>(), turn[3]!.GetValue<float>())
                    : arguments["rotation"] is null ? System.Numerics.Quaternion.Identity : throw new ArgumentException("rotation needs four numbers [x, y, z, w].");
                var scale = arguments["scale"] is null ? Vector3.One : Vector3Of(arguments, "scale");
                var (code, reason) = ((ICallGateSubscriber<int, Vector3, Quaternion, Vector3, (int, string)>)subscriber)
                    .InvokeFunc(index, Vector3Of(arguments, "position"), rotation, scale);
                return Coded(code, reason);
            }
            default:
                throw new ArgumentException($"No function gate {PoseIpc.Prefix}{name}.");
        }
    }

    /// <summary>parts as a number (sent as given, unknown bits included, to test the refusal) or names (rotation, position, scale); default all three.</summary>
    private static int Parts(JsonObject arguments) => arguments["parts"] switch
    {
        null => (int)PoseLoadParts.All,
        JsonValue value when value.TryGetValue<int>(out var number) => number,
        JsonArray names => names.Aggregate(0, (sum, item) => sum | (int)Parse<PoseLoadParts>(item!.GetValue<string>())),
        _ => throw new ArgumentException("parts: a number, or an array of rotation, position and scale."),
    };

    private static JsonObject Coded(int code, string reason) => new()
    {
        ["code"] = code,
        ["codeName"] = Enum.IsDefined((PoseApiCode)code) ? ((PoseApiCode)code).ToString() : null,
        ["reason"] = reason,
    };
}
