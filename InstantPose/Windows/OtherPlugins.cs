using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Ipc.Exceptions;
using Dalamud.Plugin.Services;
using InstantPose.Game;
using PenumbraDisposed = Penumbra.Api.IpcSubscribers.Disposed;
using PenumbraInitialized = Penumbra.Api.IpcSubscribers.Initialized;

namespace InstantPose.Windows;

/// <summary>
/// The other plugins as the Settings tab, the posing window's banner and the Bridge see them (p8-map rows 180, 181 and 187, decision 10). The
/// Allow switches for Penumbra, Glamourer and Customize+ (<see cref="Configuration.AllowPenumbra"/> and the others, on by default; the spawns
/// and panels ask <see cref="PluginSwitches"/>), each saved at once. A status line per plugin: loaded and its version (Dalamud's
/// <c>InstalledPlugins</c> by internal name and <c>IsLoaded</c>, as Ktisis's <c>IpcManager</c> tests them), whether its IPC answers, whether
/// it is allowed, and its last refusal. The plugin list is kept a second and read again when Dalamud's list changes; each wrapper's version
/// gate is asked again on Penumbra's and Glamourer's Initialized and Disposed events (as Brio's <c>IPC/PenumbraService.cs</c> re-checks,
/// GPL-3.0) and on that change too, Customize+ having no such event. The banner while Brio or Ktisis is loaded, with Ktisis's
/// <c>IsPosing</c> read through one subscriber made here, at most once a second, only while Ktisis is loaded; nothing calls either plugin to
/// change anything. Framework thread only, but for the events, which only mark the reads stale.
/// </summary>
internal sealed class OtherPlugins : IDisposable
{
    public static readonly LinkPlugin[] Integrations = [LinkPlugin.Penumbra, LinkPlugin.Glamourer, LinkPlugin.CustomizePlus];

    private readonly IDalamudPluginInterface pi;
    private readonly PoseSession session;
    private readonly Configuration config;
    private readonly Action save;
    private readonly IPluginLog log;
    private readonly IDisposable penumbraInitialized;
    private readonly IDisposable penumbraDisposed;
    private readonly ICallGateSubscriber<object> glamourerInitialized;
    private readonly ICallGateSubscriber<object> glamourerDisposed;
    private readonly Action glamourerChanged;
    private readonly ICallGateSubscriber<bool> ktisisPosing;
    private readonly ShortCache<IReadOnlyList<InstalledPlugin>> installed;
    private readonly ShortCache<bool?> posing;

    public OtherPlugins(IDalamudPluginInterface pi, PoseSession session, Configuration config, Action save, IPluginLog log)
    {
        this.pi = pi;
        this.session = session;
        this.config = config;
        this.save = save;
        this.log = log;
        installed = new ShortCache<IReadOnlyList<InstalledPlugin>>(ReadInstalled, () => Environment.TickCount64, PosingPlugins.CacheMilliseconds);
        posing = new ShortCache<bool?>(ReadPosing, () => Environment.TickCount64, PosingPlugins.CacheMilliseconds);
        ktisisPosing = pi.GetIpcSubscriber<bool>(PosingPlugins.KtisisIsPosing);
        penumbraInitialized = PenumbraInitialized.Subscriber(pi, session.Collections.Recheck);
        penumbraDisposed = PenumbraDisposed.Subscriber(pi, session.Collections.Recheck);
        glamourerChanged = session.Looks.Recheck;
        glamourerInitialized = pi.GetIpcSubscriber<object>("Glamourer.Initialized");
        glamourerInitialized.Subscribe(glamourerChanged);
        glamourerDisposed = pi.GetIpcSubscriber<object>("Glamourer.Disposed");
        glamourerDisposed.Subscribe(glamourerChanged);
        pi.ActivePluginsChanged += OnPluginsChanged;
    }

    /// <summary>The switch's setting, read live (a Bridge test's settings release puts it back in place).</summary>
    public static bool Setting(Configuration config, LinkPlugin plugin) => plugin switch
    {
        LinkPlugin.Penumbra => config.AllowPenumbra,
        LinkPlugin.Glamourer => config.AllowGlamourer,
        _ => config.AllowCustomizePlus,
    };

    public bool Allowed(LinkPlugin plugin) => Setting(config, plugin);

    /// <summary>The Settings tab's switch: saved at once (skipped while a Bridge test holds the settings). Nothing is undone by switching off.</summary>
    public void SetAllowed(LinkPlugin plugin, bool value)
    {
        if (Allowed(plugin) == value)
            return;
        switch (plugin)
        {
            case LinkPlugin.Penumbra:
                config.AllowPenumbra = value;
                break;
            case LinkPlugin.Glamourer:
                config.AllowGlamourer = value;
                break;
            default:
                config.AllowCustomizePlus = value;
                break;
        }
        save();
    }

    /// <summary>A plugin by its internal name, from the list kept a second.</summary>
    public PluginPresence Presence(string internalName) => PluginPresence.Find(installed.Value, internalName);

    public PluginStatus Status(LinkPlugin plugin)
    {
        var presence = Presence(PluginStatus.InternalName(plugin));
        var answers = plugin switch
        {
            LinkPlugin.Penumbra => session.Collections.Available,
            LinkPlugin.Glamourer => session.Looks.Available,
            _ => session.Profiles.Available,
        };
        return new PluginStatus(plugin, presence.Loaded, presence.Version, answers, Allowed(plugin), session.Switches.LastRefusal(plugin));
    }

    /// <summary>Ktisis's <c>IsPosing</c> as last read (at most once a second); null while Ktisis isn't loaded or didn't answer.</summary>
    public bool? KtisisPosing => posing.Value;

    /// <summary>The posing window's banner, or null with neither Brio nor Ktisis loaded.</summary>
    public PosingBanner? Banner => PosingPlugins.Banner(Presence(PosingPlugins.Brio).Loaded, Presence(PosingPlugins.Ktisis).Loaded, KtisisPosing);

    public void Dispose()
    {
        pi.ActivePluginsChanged -= OnPluginsChanged;
        glamourerInitialized.Unsubscribe(glamourerChanged);
        glamourerDisposed.Unsubscribe(glamourerChanged);
        penumbraInitialized.Dispose();
        penumbraDisposed.Dispose();
    }

    // Any thread: only marks the reads stale.
    private void OnPluginsChanged(IActivePluginsChangedEventArgs args)
    {
        installed.Invalidate();
        posing.Invalidate();
        session.Recheck();
    }

    private IReadOnlyList<InstalledPlugin> ReadInstalled() =>
        [.. pi.InstalledPlugins.Select(plugin => new InstalledPlugin(plugin.InternalName, plugin.Name, plugin.IsLoaded, plugin.Version?.ToString()))];

    private bool? ReadPosing()
    {
        if (!Presence(PosingPlugins.Ktisis).Loaded)
            return null;
        try { return ktisisPosing.InvokeFunc(); }
        catch (IpcNotReadyError) { return null; }
        catch (Exception e)
        {
            log.Debug(e, "Could not read Ktisis's IsPosing.");
            return null;
        }
    }
}
