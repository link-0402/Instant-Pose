using System.Numerics;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Ipc.Exceptions;
using Dalamud.Plugin.Services;

namespace InstantPose.Game;

/// <summary>
/// Slappy &amp; Grabby's IPC (InternalName GrabbySlappy), copied from Instant Edit's <c>Services/SlappyIpc.cs</c>, with IPC v2's GPose setup
/// added. Nothing throws: without Slappy the pairs are empty and every call does nothing, and any other error is logged once until that call works again. The plugin list and
/// the IPC version are read at most every 2 s, or again after <see cref="Recheck"/>. Framework thread only, but for <see cref="Recheck"/>.
/// </summary>
internal sealed class SlappyIpc : ISlappy, IDisposable
{
    private const string InternalName = "GrabbySlappy";
    // The first IPC version with the pair calls, and the first with the whole GPose setup.
    private const int ApiVersion = 1, SetupVersion = 2;
    // The installed plugins are looked up at most this often: the window asks every frame.
    private const long CheckEveryMs = 2000;

    private readonly IDalamudPluginInterface pi;
    private readonly IPluginLog log;
    private readonly ICallGateSubscriber<int> apiVersion;
    private readonly ICallGateSubscriber<bool> isEnabled;
    private readonly ICallGateSubscriber<bool> isOn;
    private readonly ICallGateSubscriber<object> turnOn;
    private readonly ICallGateSubscriber<List<(int, int, int)>> pairs;
    private readonly ICallGateSubscriber<int, int, int, bool> add;
    private readonly ICallGateSubscriber<int, int, int, bool> remove;
    private readonly ICallGateSubscriber<object> clear;
    private readonly ICallGateSubscriber<object> changed;
    private readonly ICallGateSubscriber<List<string>> actions;
    private readonly ICallGateSubscriber<int, List<string>> kinds;
    private readonly ICallGateSubscriber<List<(int, int, int, int)>> links;
    private readonly ICallGateSubscriber<int, int, int, int, int> addLink;
    private readonly ICallGateSubscriber<int, int, int, bool> removeLink;
    private readonly ICallGateSubscriber<object> clearLinks;
    private readonly ICallGateSubscriber<int, string> linkSchema;
    private readonly ICallGateSubscriber<int, int, int, string> linkOptions;
    private readonly ICallGateSubscriber<int, int, int, string, bool> setLinkOptions;
    private readonly ICallGateSubscriber<int, int, int, (bool, float, float, float, float, float, float)> alignPoints;
    private readonly ICallGateSubscriber<string> actorSchema;
    private readonly ICallGateSubscriber<int, string> actorSettings;
    private readonly ICallGateSubscriber<int, string, bool> setActorSettings;
    private readonly ICallGateSubscriber<int, string> actorState;
    private readonly ICallGateSubscriber<int, float, bool> setCrouch;
    private readonly ICallGateSubscriber<int, bool> climax, pushOut, cleanUp;
    private readonly ICallGateSubscriber<bool> groupClimax;
    private readonly ICallGateSubscriber<List<string>> presets;
    private readonly ICallGateSubscriber<string, bool> loadPreset, savePreset, deletePreset;
    private readonly ICallGateSubscriber<bool, object> externalTiming;
    private int changes;
    private readonly ShortCache<SlappyAvailability> availability;
    // The calls whose last try threw, logged once until they work again.
    private readonly HashSet<string> failing = [];

    public SlappyIpc(IDalamudPluginInterface pi, IPluginLog log)
    {
        this.pi = pi;
        this.log = log;
        apiVersion = pi.GetIpcSubscriber<int>("GrabbySlappy.Api.Version");
        isEnabled = pi.GetIpcSubscriber<bool>("GrabbySlappy.IsEnabled");
        isOn = pi.GetIpcSubscriber<bool>("GrabbySlappy.Dps.IsOn");
        turnOn = pi.GetIpcSubscriber<object>("GrabbySlappy.Dps.TurnOn");
        pairs = pi.GetIpcSubscriber<List<(int, int, int)>>("GrabbySlappy.Dps.Pose.Pairs");
        add = pi.GetIpcSubscriber<int, int, int, bool>("GrabbySlappy.Dps.Pose.Add");
        remove = pi.GetIpcSubscriber<int, int, int, bool>("GrabbySlappy.Dps.Pose.Remove");
        clear = pi.GetIpcSubscriber<object>("GrabbySlappy.Dps.Pose.Clear");
        changed = pi.GetIpcSubscriber<object>("GrabbySlappy.Gpose.Changed");
        actions = pi.GetIpcSubscriber<List<string>>("GrabbySlappy.Gpose.Actions");
        kinds = pi.GetIpcSubscriber<int, List<string>>("GrabbySlappy.Gpose.Kinds");
        links = pi.GetIpcSubscriber<List<(int, int, int, int)>>("GrabbySlappy.Gpose.Links");
        addLink = pi.GetIpcSubscriber<int, int, int, int, int>("GrabbySlappy.Gpose.Link.Add");
        removeLink = pi.GetIpcSubscriber<int, int, int, bool>("GrabbySlappy.Gpose.Link.Remove");
        clearLinks = pi.GetIpcSubscriber<object>("GrabbySlappy.Gpose.Link.Clear");
        linkSchema = pi.GetIpcSubscriber<int, string>("GrabbySlappy.Gpose.Link.OptionsSchema");
        linkOptions = pi.GetIpcSubscriber<int, int, int, string>("GrabbySlappy.Gpose.Link.Options");
        setLinkOptions = pi.GetIpcSubscriber<int, int, int, string, bool>("GrabbySlappy.Gpose.Link.SetOptions");
        alignPoints = pi.GetIpcSubscriber<int, int, int, (bool, float, float, float, float, float, float)>("GrabbySlappy.Gpose.Link.AlignPoints");
        actorSchema = pi.GetIpcSubscriber<string>("GrabbySlappy.Gpose.Actor.SettingsSchema");
        actorSettings = pi.GetIpcSubscriber<int, string>("GrabbySlappy.Gpose.Actor.Settings");
        setActorSettings = pi.GetIpcSubscriber<int, string, bool>("GrabbySlappy.Gpose.Actor.SetSettings");
        actorState = pi.GetIpcSubscriber<int, string>("GrabbySlappy.Gpose.Actor.State");
        setCrouch = pi.GetIpcSubscriber<int, float, bool>("GrabbySlappy.Gpose.Actor.SetCrouch");
        climax = pi.GetIpcSubscriber<int, bool>("GrabbySlappy.Gpose.Actor.Climax");
        pushOut = pi.GetIpcSubscriber<int, bool>("GrabbySlappy.Gpose.Actor.PushOut");
        cleanUp = pi.GetIpcSubscriber<int, bool>("GrabbySlappy.Gpose.Actor.CleanUp");
        groupClimax = pi.GetIpcSubscriber<bool>("GrabbySlappy.Gpose.GroupClimax");
        presets = pi.GetIpcSubscriber<List<string>>("GrabbySlappy.Gpose.Presets");
        loadPreset = pi.GetIpcSubscriber<string, bool>("GrabbySlappy.Gpose.Preset.Load");
        savePreset = pi.GetIpcSubscriber<string, bool>("GrabbySlappy.Gpose.Preset.Save");
        deletePreset = pi.GetIpcSubscriber<string, bool>("GrabbySlappy.Gpose.Preset.Delete");
        externalTiming = pi.GetIpcSubscriber<bool, object>("GrabbySlappy.Gpose.ExternalTiming");
        changed.Subscribe(OnChanged);
        availability = new ShortCache<SlappyAvailability>(Read, () => Environment.TickCount64, CheckEveryMs);
    }

    public SlappyAvailability Availability => availability.Value;

    /// <summary>The next <see cref="Availability"/> asks again (Dalamud's plugin list changed); any thread.</summary>
    public void Recheck() => availability.Invalidate();

    /// <summary>
    /// Not installed unless Slappy is loaded, also when the plugin list can't be read (no telling it is there); loaded, ready once its IPC
    /// version has the pair calls.
    /// </summary>
    private SlappyAvailability Read()
    {
        if (!Call(() => pi.InstalledPlugins.Any(plugin => plugin.IsLoaded && plugin.InternalName == InternalName), false, "list the installed plugins"))
            return SlappyAvailability.NotInstalled;
        return Call(() => apiVersion.HasFunction ? apiVersion.InvokeFunc() : 0, 0, "read Slappy & Grabby's IPC version") switch
        {
            >= SetupVersion => SlappyAvailability.Setup,
            >= ApiVersion => SlappyAvailability.Ready,
            _ => SlappyAvailability.NoIpc,
        };
    }

    public bool Enabled => Call(() => !isEnabled.HasFunction || isEnabled.InvokeFunc(), true, "read whether Slappy is on");

    public bool DpsOn => Call(() => isOn.InvokeFunc(), false, "read whether Slappy's DPS is on");

    public void TurnOn() => Call(() =>
    {
        turnOn.InvokeAction();
        return true;
    }, false, "turn Slappy's DPS on");

    public IReadOnlyList<SlappyPair> Pairs() =>
        Call<IReadOnlyList<SlappyPair>>(() => pairs.InvokeFunc()?.Select(pair => new SlappyPair(pair.Item1, pair.Item2, pair.Item3)).ToArray() ?? [],
            [], "read Slappy's pairs");

    public bool Add(SlappyPair pair) => Call(() => add.InvokeFunc(pair.Giver, pair.Receiver, pair.Spot), false, "add a Slappy pair");

    public bool Remove(SlappyPair pair) => Call(() => remove.InvokeFunc(pair.Giver, pair.Receiver, pair.Spot), false, "remove a Slappy pair");

    public void Clear() => Call(() =>
    {
        clear.InvokeAction();
        return true;
    }, false, "clear Slappy's pairs");

    public int Changes => Volatile.Read(ref changes);

    // Any thread: only counted here.
    private void OnChanged() => Interlocked.Increment(ref changes);

    public IReadOnlyList<string> Actions() => Call<IReadOnlyList<string>>(() => actions.InvokeFunc() ?? [], [], "read Slappy's actions");

    public IReadOnlyList<string> Kinds(int action) => Call<IReadOnlyList<string>>(() => kinds.InvokeFunc(action) ?? [], [], "read an action's kinds from Slappy");

    public IReadOnlyList<SlappyLink> Links() =>
        Call<IReadOnlyList<SlappyLink>>(() => links.InvokeFunc()?.Select(link => new SlappyLink(link.Item1, link.Item2, link.Item3, link.Item4)).ToArray() ?? [],
            [], "read Slappy's links");

    public SlappyAdded AddLink(SlappyLink link) =>
        Call(() => (SlappyAdded)addLink.InvokeFunc(link.Doer, link.Other, link.Action, link.Kind), SlappyAdded.Failed, "add a Slappy link");

    public bool RemoveLink(SlappyLink link) => Call(() => removeLink.InvokeFunc(link.Doer, link.Other, link.Action), false, "remove a Slappy link");

    public void ClearLinks() => Call(() =>
    {
        clearLinks.InvokeAction();
        return true;
    }, false, "clear Slappy's links");

    public string LinkSchema(int action) => Call(() => linkSchema.InvokeFunc(action) ?? string.Empty, string.Empty, "read an action's options from Slappy");

    public string LinkOptions(SlappyLink link) =>
        Call(() => linkOptions.InvokeFunc(link.Doer, link.Other, link.Action) ?? string.Empty, string.Empty, "read a Slappy link's options");

    public bool SetLinkOptions(SlappyLink link, string json) =>
        Call(() => setLinkOptions.InvokeFunc(link.Doer, link.Other, link.Action, json), false, "set a Slappy link's options");

    public SlappyPoints? AlignPoints(int doer, int other, int action) => Call(() =>
    {
        var (ok, fx, fy, fz, tx, ty, tz) = alignPoints.InvokeFunc(doer, other, action);
        var (from, to) = (new Vector3(fx, fy, fz), new Vector3(tx, ty, tz));
        return ok && float.IsFinite(from.LengthSquared()) && float.IsFinite(to.LengthSquared()) ? new SlappyPoints(from, to) : (SlappyPoints?)null;
    }, null, "read where a Slappy link meets");

    public string ActorSchema() => Call(() => actorSchema.InvokeFunc() ?? string.Empty, string.Empty, "read Slappy's per-actor settings");

    public string ActorSettings(int actor) => Call(() => actorSettings.InvokeFunc(actor) ?? string.Empty, string.Empty, "read an actor's settings from Slappy");

    public bool SetActorSettings(int actor, string json) => Call(() => setActorSettings.InvokeFunc(actor, json), false, "set an actor's settings in Slappy");

    public string ActorState(int actor) => Call(() => actorState.InvokeFunc(actor) ?? string.Empty, string.Empty, "read an actor's state from Slappy");

    public bool SetCrouch(int actor, float level) => Call(() => setCrouch.InvokeFunc(actor, level), false, "set an actor's crouch in Slappy");

    public bool Climax(int actor) => Call(() => climax.InvokeFunc(actor), false, "ask Slappy for an actor's climax");

    public bool PushOut(int actor) => Call(() => pushOut.InvokeFunc(actor), false, "ask Slappy for an actor's push out");

    public bool CleanUp(int actor) => Call(() => cleanUp.InvokeFunc(actor), false, "ask Slappy to clean an actor up");

    public bool GroupClimax() => Call(() => groupClimax.InvokeFunc(), false, "ask Slappy for the group's climax");

    public IReadOnlyList<string> Presets() => Call<IReadOnlyList<string>>(() => presets.InvokeFunc() ?? [], [], "read Slappy's presets");

    public bool LoadPreset(string name) => Call(() => loadPreset.InvokeFunc(name), false, "load a Slappy preset");

    public bool SavePreset(string name) => Call(() => savePreset.InvokeFunc(name), false, "save a Slappy preset");

    public bool DeletePreset(string name) => Call(() => deletePreset.InvokeFunc(name), false, "delete a Slappy preset");

    public bool ExternalTiming(bool on) => Call(() =>
    {
        externalTiming.InvokeAction(on);
        return true;
    }, false, "tell Slappy who times the animations");

    public void Dispose() => changed.Unsubscribe(OnChanged);

    /// <summary>Runs an IPC call: <paramref name="fallback"/> when Slappy isn't ready or the call throws, a throw logged once until that call works again.</summary>
    private T Call<T>(Func<T> call, T fallback, string what)
    {
        try
        {
            var result = call();
            failing.Remove(what);
            return result;
        }
        catch (IpcNotReadyError)
        {
            return fallback;
        }
        catch (Exception e)
        {
            if (failing.Add(what))
                log.Warning(e, $"Could not {what}.");
            return fallback;
        }
    }
}
