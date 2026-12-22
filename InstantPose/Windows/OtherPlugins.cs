using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Ipc.Exceptions;
using Dalamud.Plugin.Services;
using InstantPose.Game;
using PenumbraDisposed = Penumbra.Api.IpcSubscribers.Disposed;
using PenumbraInitialized = Penumbra.Api.IpcSubscribers.Initialized;

namespace InstantPose.Windows;

/// <summary>
/// The other plugins as the Settings window, the posing window's banner and the Bridge see them (p8-map rows 180, 181 and 187, decision 10). The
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
    private readonly Func<string?> gameVersion;
    private readonly IPluginLog log;
    private readonly IDisposable penumbraInitialized;
    private readonly IDisposable penumbraDisposed;
    private readonly ICallGateSubscriber<object> glamourerInitialized;
    private readonly ICallGateSubscriber<object> glamourerDisposed;
    private readonly Action glamourerChanged;
    private readonly ICallGateSubscriber<bool> ktisisPosing;
    private readonly ShortCache<IReadOnlyList<InstalledPlugin>> installed;
    private readonly ShortCache<bool?> posing;

    public OtherPlugins(IDalamudPluginInterface pi, PoseSession session, Configuration config, Action save, Func<string?> gameVersion, IPluginLog log)
    {
        this.gameVersion = gameVersion;
        this.pi = pi;
        this.session = session;
        this.config = config;
        this.save = save;
        this.log = log;
        installed = new ShortCache<IReadOnlyList<InstalledPlugin>>(ReadInstalled, () => Environment.TickCount64, PosingPlugins.CacheMilliseconds);
        posing = new ShortCache<bool?>(ReadPosing, () => Environment.TickCount64, PosingPlugins.CacheMilliseconds);
        ktisisPosing = pi.GetIpcSubscriber<bool>(PosingPlugins.KtisisIsPosing);
        penumbraInitialized = PenumbraInitialized.Subscriber(pi, OnPenumbraChanged);
        penumbraDisposed = PenumbraDisposed.Subscriber(pi, OnPenumbraChanged);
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

    /// <summary>The Settings window's switch: saved at once (skipped while a Bridge test holds the settings). Nothing is undone by switching off.</summary>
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

    /// <summary>
    /// The Settings window's "Copy support info" (<see cref="SupportInfo"/>): typed reads only, so no path, name or log line can get in. The
    /// settings are listed one by one; the folders, favourites and presets <see cref="Configuration"/> also holds never are.
    /// </summary>
    public string SupportText()
    {
        var dalamud = pi.GetDalamudVersion();
        var hooks = session.Hooks.Select(hook => new SupportHook(hook.Name, hook.State.ToString(), hook.TotalCalls, hook.ErrorCount)).ToList();
        var integrations = Integrations.Select(plugin =>
        {
            var status = Status(plugin);
            return new SupportIntegration(ActorLinks.Name(plugin), status.Loaded, status.Version, status.Answers, status.Allowed, status.LastRefusal?.At);
        }).ToList();
        var posing = new[] { PosingPlugins.Brio, PosingPlugins.Ktisis }.Select(name =>
        {
            var found = Presence(name);
            return new SupportPresence(name, found.Loaded, found.Version);
        }).ToList();
        string? game;
        try { game = gameVersion(); }
        catch (Exception e)
        {
            log.Debug(e, "Could not read the game's version for the support info.");
            game = null;
        }
        var on = SupportInfo.On;
        var number = (double value) => value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        KeyValuePair<string, string>[] settings =
        [
            new("Hide player names", on(config.HidePlayerNames)),
            new("Picking an actor sets the GPose target", on(config.PickSetsGPoseTarget)),
            new("The GPose target picks the actor", on(config.GPoseTargetPicks)),
            new("Bone overlay", config.OverlayMode.ToString()),
            new("Bone overlay areas", config.OverlayAreas.ToString()),
            new("Gizmo", $"move, {(config.GizmoAxes == GizmoAxes.Character ? "actor" : "bone")} axes; ball {(config.BallAxes == GizmoAxes.Character ? "actor" : "bone")} axes"),
            new("Axis flip", on(config.AllowAxisFlip)),
            new("Ctrl snaps", on(config.AllowHoldSnap)),
            new("Shift drops", on(config.AllowRaySnap)),
            new("IK", on(config.Ik)),
            new("Keep out of bodies", on(config.KeepOutOfBodies)),
            new("Pivot turns", on(config.PivotTurns)),
            new("NSFW bones", on(config.ShowNsfwBones)),
            new("Only moved bones", on(config.OnlyMovedBones)),
            new("Reopen button", $"{on(config.ShowReopenButton)}, {(config.ReopenButtonPosition != null ? "moved" : "where it starts")}"),
            new("Dot offsets", $"{on(config.UseOverlayOffset)}, {config.BoneOverlayOffsets.Count} set"),
            new("Camera undo steps", config.CameraUndoSize.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new("Free camera", $"speed {number(config.FreeCameraSpeed)}, keys move {on(config.FreeCameraMoves)}, flip past 90 {on(config.FreeCameraFlipKeys)}"),
            new("Hide windows while a cutscene plays", on(config.CutsceneHideWindows)),
            new("Autosave", $"{on(config.AutoSave)}, every {config.AutoSaveSeconds} s, keep {config.AutoSaveKeep}"),
            new("Pose library folders", config.PoseLibraryFolders.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new("Scene library folders", config.SceneLibraryFolders.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new("Scene load", $"{(SceneParts)config.SceneLoadParts}, {(config.SceneLoadReplace ? "replace" : "keep")}, {(config.SceneLoadWhereSaved ? "where saved" : "here")}"),
        ];
        return SupportInfo.Text(new SupportInput(pi.Manifest.AssemblyVersion?.ToString() ?? string.Empty, dalamud.Version?.ToString(), pi.Manifest.DalamudApiLevel, game,
            session.GPose.IsGPosing, session.Tracker.Actors.Count, hooks, integrations, posing, KtisisPosing, config.AllowPoseIpc, settings));
    }

    public void Dispose()
    {
        pi.ActivePluginsChanged -= OnPluginsChanged;
        glamourerInitialized.Unsubscribe(glamourerChanged);
        glamourerDisposed.Unsubscribe(glamourerChanged);
        penumbraInitialized.Dispose();
        penumbraDisposed.Dispose();
    }

    // Any thread: only marks the reads stale. Your GPose copy is found through Penumbra's cutscene parents, so it is worked out again too.
    private void OnPenumbraChanged()
    {
        session.Collections.Recheck();
        session.YourCopy.Recheck();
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
