using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Ipc.Exceptions;
using Dalamud.Plugin.Services;

namespace InstantPose.Game;

/// <summary>
/// Slappy &amp; Grabby's IPC (InternalName GrabbySlappy), copied from Instant Edit's <c>Services/SlappyIpc.cs</c>. Nothing throws: without
/// Slappy the pairs are empty and every call does nothing, and any other error is logged once until that call works again. The plugin list and
/// the IPC version are read at most every 2 s, or again after <see cref="Recheck"/>. Framework thread only, but for <see cref="Recheck"/>.
/// </summary>
internal sealed class SlappyIpc : ISlappy
{
    private const string InternalName = "GrabbySlappy";
    // The first IPC version with the pair calls.
    private const int ApiVersion = 1;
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
        return Call(() => apiVersion.HasFunction && apiVersion.InvokeFunc() >= ApiVersion, false, "read Slappy & Grabby's IPC version")
            ? SlappyAvailability.Ready
            : SlappyAvailability.NoIpc;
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
