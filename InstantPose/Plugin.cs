using System.Globalization;
using System.Numerics;
using Dalamud.Game.Command;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Ipc.Exceptions;
using Dalamud.Plugin.Services;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Resize;
using InstantPose.Testing;
using InstantPose.Windows;
using LinkUi;
using Newtonsoft.Json;

namespace InstantPose;

/// <summary>
/// Instant Pose: the plugin entry, which sets up the LinkUi host, the main window (open = the plugin on), the Posing window, its overlay, the
/// posing core, the window size feature and the first-time setup. It unloads asynchronously so the window size can put the game window back over the frames that takes.
/// </summary>
public sealed class Plugin : IAsyncDalamudPlugin
{
    private const string Command = "/ipose";

    /// <summary>Instant Pose's accent colour, light red #F07C7C; the plugin icon's gradient (icon.svg) ends in it.</summary>
    private static readonly Vector4 Accent = new(0xF0 / 255f, 0x7C / 255f, 0x7C / 255f, 1f);

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly ICommandManager commands;
    private readonly IFramework framework;
    private readonly IClientState clientState;
    private readonly IObjectTable objects;
    private readonly ISigScanner scanner;
    private readonly IGameInteropProvider interop;
    private readonly IPluginLog log;
    private readonly IGameGui gameGui;
    private readonly ITargetManager targets;
    private readonly IDataManager data;
    private readonly ITextureProvider textures;
    private readonly LinkUiHost host;
    private readonly WindowSystem windowSystem = new("InstantPose");
    private readonly Configuration configuration;
    private readonly SettingsHold<Configuration> settings;
    private readonly ShortcutKeys keys;
    private readonly PosingWindow posingWindow;
    private readonly SceneWindow sceneWindow;
    private readonly SceneFileWindow sceneFileWindow;
    private readonly PresetsWindow presetsWindow;
    private readonly AnimationWindow animationWindow;
    private readonly AppearanceWindow appearanceWindow;
    private readonly SlappyWindow slappyWindow;
    private readonly TogetherWindow togetherWindow;
    private readonly ExportDetailsWindow detailsWindow;
    private readonly PoseBrowserWindow browserWindow;
    private readonly GroupPoseWindow groupPoseWindow;
    private readonly SettingsWindow settingsWindow;
    private readonly Action toggleMain;
    private readonly Action toggleSettings;
    private readonly CancellationTokenSource stop = new();
    private PoseSession? session;
    private PoseEditor? editor;
    private ImportPreview? import;
    private PoseAutoSaver? autoSaver;
    private PoseThumbnailJob? thumbnailJob;
    private ActorRoster? roster;
    private FreeCameraKeys? freeKeys;
    private StillKeys? stillKeys;
    private CutsceneKeys? cutsceneKeys;
    private ReferenceImageWindows? references;
    private readonly ITextureReadbackProvider readback;
    private readonly ImagePoseConsentWindow imagePoseConsent;
    private ImagePose.ImagePoseService? imagePose;
    private SceneSaver? scene;
    private SceneLoading? sceneLoad;
    private SceneLoadPanel? sceneLoadPanel;
    private GroupPoseActions? groupPoses;
    private BridgeTools? bridgeTools;
    private PoseIpc? ipc;
    private Together.TogetherSession? together;
    private Together.StandIns? standIns;
    private Together.StandInGame? standInGame;
    private Together.RemoteActors? remoteActors;
    private Together.TogetherDev? togetherDev;
    private Together.TogetherDirectory? directory;
    private OtherPlugins? otherPlugins;
    private readonly IKeyState keyState;
    private readonly IAddonLifecycle addonLifecycle;
    private readonly IChatGui chat;
    private readonly IPartyList partyList;
    private readonly INotificationManager notifications;
    private readonly IPlayerState playerState;
    private readonly ReShadeAddonPanel reshadeAddon;
    private readonly SetupWindow setupWindow;
    private readonly ChangelogWindow changelogWindow;
    private readonly Action toggleWindowSize;
    private WindowSizer? windowSizer;
    private WindowSizeWindow? windowSizeWindow;
    private bool disposed;

    public Plugin(IDalamudPluginInterface pluginInterface, ICommandManager commands, IPluginLog log, IFramework framework, IClientState clientState,
        IObjectTable objects, ISigScanner scanner, IGameInteropProvider interop, IKeyState keyState, ITextureProvider textures, IGameGui gameGui,
        ITargetManager targets, IDataManager data, IAddonLifecycle addonLifecycle, IChatGui chat, ITextureReadbackProvider readback, IPartyList partyList,
        INotificationManager notifications, IPlayerState playerState)
    {
        this.playerState = playerState;
        this.partyList = partyList;
        this.notifications = notifications;
        this.readback = readback;
        this.keyState = keyState;
        this.addonLifecycle = addonLifecycle;
        this.chat = chat;
        this.gameGui = gameGui;
        this.targets = targets;
        this.data = data;
        this.textures = textures;
        this.pluginInterface = pluginInterface;
        this.commands = commands;
        this.framework = framework;
        this.clientState = clientState;
        this.objects = objects;
        this.scanner = scanner;
        this.interop = interop;
        this.log = log;
        configuration = LoadConfiguration();
        // Every save goes through the hold, which a Bridge test takes so the user's file stays as it is (Dalamud's own JSON for the copy).
        settings = new SettingsHold<Configuration>(configuration, () => pluginInterface.SavePluginConfig(configuration),
            config => JsonConvert.DeserializeObject<Configuration>(JsonConvert.SerializeObject(config))!);
        keys = new ShortcutKeys(keyState, framework);
        // The host comes first: a ToolWindow throws without one.
        host = new LinkUiHost(pluginInterface, log, new LinkUiOptions(Accent, FontAwesomeIcon.Child));
        posingWindow = new PosingWindow(keys, textures, data, configuration, settings.Save) { SettingsHeld = () => settings.Held };
        // The main window (R1a), made now so it shows Loading… and the start error; the posing core's parts reach it once it has started.
        // Registered (so drawn) before the Posing window: its Escape guard is worked out before the Posing window runs the hotkeys.
        sceneWindow = new SceneWindow(posingWindow, configuration, settings.Save, keys, textures);
        windowSystem.AddWindow(sceneWindow);
        windowSystem.AddWindow(posingWindow);
        posingWindow.MainWindow = sceneWindow;
        sceneFileWindow = new SceneFileWindow(posingWindow, keys);
        windowSystem.AddWindow(sceneFileWindow);
        posingWindow.SceneFileWindow = sceneFileWindow;
        presetsWindow = new PresetsWindow(posingWindow, keys);
        windowSystem.AddWindow(presetsWindow);
        posingWindow.PresetsWindow = presetsWindow;
        animationWindow = new AnimationWindow(posingWindow, configuration, settings.Save, data, keys);
        windowSystem.AddWindow(animationWindow);
        posingWindow.AnimationWindow = animationWindow;
        // The look editor on the main window's picked actor; its .chara and MCDF actions come with the posing core (posingWindow.Charas, .Mcdf).
        appearanceWindow = new AppearanceWindow(posingWindow, configuration, settings.Save, textures, keys);
        windowSystem.AddWindow(appearanceWindow);
        posingWindow.AppearanceWindow = appearanceWindow;
        slappyWindow = new SlappyWindow(posingWindow, configuration, settings.Save, keys);
        windowSystem.AddWindow(slappyWindow);
        posingWindow.SlappyWindow = slappyWindow;
        // GPose Together's lobby (G5b): reads the session once the posing core started it; its Create, Join and Leave end a dev ghost lobby.
        togetherWindow = new TogetherWindow(posingWindow, configuration, settings.Save, keys, () => together, () => session?.TogetherLocks, () => standIns,
            TogetherIdentity, () => togetherDev?.EndGhost(), () => directory);
        windowSystem.AddWindow(togetherWindow);
        posingWindow.TogetherWindow = togetherWindow;
        // Dalamud's settings button and the main window's cog open the settings.
        settingsWindow = new SettingsWindow(posingWindow);
        windowSystem.AddWindow(settingsWindow);
        // The still's path with one frame; its key and what it says come with the posing core (stillKeys).
        sceneWindow.HeaderActions.Add(new HeaderAction(FontAwesomeIcon.Camera, "Take a photo (no UI or ReShade effects)", () => stillKeys?.TakePhoto()));
        sceneWindow.HeaderActions.Add(new HeaderAction(FontAwesomeIcon.Cog, "Settings", settingsWindow.Toggle, () => settingsWindow.IsOpen));
        detailsWindow = new ExportDetailsWindow(textures);
        windowSystem.AddWindow(detailsWindow);
        posingWindow.Details = detailsWindow;
        var library = new PoseLibraryState(configuration.PoseLibraryFolders, configuration.PoseFavourites, configuration.PinnedPoseFolders, settings.Save,
            Path.Combine(pluginInterface.GetPluginConfigDirectory(), "AutoSaves"), also: GroupPoses.Extension);
        // The scene library (P8.5): the user's scene folders, the autosaves first and read-only; no favourites are kept for scenes.
        var sceneLibrary = new PoseLibraryState(configuration.SceneLibraryFolders, new HashSet<string>(StringComparer.Ordinal), configuration.PinnedSceneFolders,
            settings.Save, library.AutoSaveRoot, SceneRecords.Extension);
        browserWindow = new PoseBrowserWindow(configuration, settings.Save, library, sceneLibrary, textures, posingWindow, detailsWindow);
        windowSystem.AddWindow(browserWindow);
        posingWindow.Library = browserWindow;
        groupPoseWindow = new GroupPoseWindow(posingWindow, keys);
        windowSystem.AddWindow(groupPoseWindow);
        browserWindow.GroupWindow = groupPoseWindow;
        host.Draw += DrawWindows;
        toggleMain = sceneWindow.Toggle;
        pluginInterface.UiBuilder.OpenMainUi += toggleMain;
        toggleSettings = settingsWindow.Toggle;
        pluginInterface.UiBuilder.OpenConfigUi += toggleSettings;
        // Posing happens in GPose, where Dalamud hides plugin windows unless told not to.
        pluginInterface.UiBuilder.DisableGposeUiHide = true;
        commands.AddHandler(Command, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open Instant Pose. /ipose anim opens Animation, /ipose slappy Slappy, /ipose together GPose Together, /ipose size Window size, /ipose setup the first-time setup, " +
                          "/ipose changelog the changelog. " +
                          "/ipose fps shows the FPS limit, /ipose fps <5 to 360> sets and turns it on, /ipose fps on or off (or 0) switches it.",
        });
        // The window size feature (from WindowResize+) and its ReShade add-on, set up by the first-time setup and the Window size window.
        ImportWindowResizeSettings();
        reshadeAddon = new ReShadeAddonPanel(Path.Combine(pluginInterface.AssemblyLocation.DirectoryName!, "Resources", "ReShade"), log);
        toggleWindowSize = () => windowSizeWindow?.Toggle();
        sceneWindow.HeaderActions.Add(new HeaderAction(FontAwesomeIcon.Expand, "Window size", toggleWindowSize, () => windowSizeWindow?.IsOpen == true));
        // The changelog: opens at load for a new version once the setup is done; a fresh install's setup marks this version seen.
        var version = ChangelogCatalog.DisplayVersion(typeof(Plugin).Assembly.GetName().Version);
        changelogWindow = new ChangelogWindow(configuration, settings.Save, version);
        windowSystem.AddWindow(changelogWindow);
        sceneWindow.HeaderActions.Add(new HeaderAction(FontAwesomeIcon.BookBookmark, "View changelog", changelogWindow.Toggle, () => changelogWindow.IsOpen));
        setupWindow = new SetupWindow(reshadeAddon, () =>
        {
            if (configuration.SetupDone)
                return;
            configuration.SetupDone = true;
            configuration.LastSeenChangelogVersion = version;
            settings.Save();
        }, () => windowSizeWindow?.Toggle(), () => WindowSizer.KeyName(configuration.WindowSize.ToggleHotkey));
        windowSystem.AddWindow(setupWindow);
        settingsWindow.OpenSetup = () => setupWindow.IsOpen = true;
        // Pose from picture's consent; its service comes with the posing core.
        imagePoseConsent = new ImagePoseConsentWindow();
        windowSystem.AddWindow(imagePoseConsent);
        if (!configuration.SetupDone)
            setupWindow.IsOpen = true;
        // Apart from the posing core, so neither failing stops the other.
        framework.RunOnTick(StartWindowSize, cancellationToken: stop.Token);
        // Brio creates its hooks two ticks after load ("why do we need to wait several frames for some users?");
        // kept until the reason is known. It also puts every game access on the framework thread.
        framework.RunOnTick(Start, delayTicks: 2, cancellationToken: stop.Token);
    }

    public Task LoadAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>The window size puts the game window back first, over the frames that takes; then the rest goes on the framework thread.</summary>
    public async ValueTask DisposeAsync()
    {
        // On the framework thread, so a start already running finishes first and none starts after.
        var sizer = await framework.RunOnFrameworkThread(() =>
        {
            stop.Cancel();
            return windowSizer;
        }).ConfigureAwait(false);
        try
        {
            if (sizer != null)
                await sizer.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            // The rest is still put back: the world, the camera, the looks and the spawns.
            log.Error(error, "The window size feature didn't unload cleanly.");
        }
        await framework.RunOnFrameworkThread(Dispose).ConfigureAwait(false);
    }

    /// <summary>The saved settings; ones that can't be read are kept as a copy, and the plugin starts with the defaults rather than not at all.</summary>
    private Configuration LoadConfiguration()
    {
        try
        {
            return pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        }
        catch (Exception error)
        {
            log.Error(error, "The settings couldn't be read.");
            var file = pluginInterface.ConfigFile.FullName;
            var copy = $"{file}.{DateTime.Now:yyyy-MM-dd-HH-mm-ss}.bak";
            // Without a copy the defaults would be saved over them.
            File.Copy(file, copy, true);
            notifications.AddNotification(new Dalamud.Interface.ImGuiNotification.Notification
            {
                Title = "Instant Pose",
                Content = $"Your settings couldn't be read, so the defaults are in use. A copy was kept as {Path.GetFileName(copy)}.",
                Type = Dalamud.Interface.ImGuiNotification.NotificationType.Error,
                InitialDuration = TimeSpan.FromSeconds(30),
            });
            return new Configuration();
        }
    }

    /// <summary>The window size feature: made on the framework thread, where WindowResize+ made it; its window comes with it.</summary>
    private void StartWindowSize()
    {
        if (disposed)
            return;
        try
        {
            windowSizer = new WindowSizer(pluginInterface, framework, clientState, keyState, addonLifecycle, interop, chat, log, () => configuration.WindowSize,
                settings.Save);
            windowSizeWindow = new WindowSizeWindow(windowSizer, reshadeAddon, settings.Save);
            windowSizer.OpenWindow = () => windowSizeWindow.IsOpen = true;
            windowSystem.AddWindow(windowSizeWindow);
        }
        catch (Exception error)
        {
            log.Error(error, "The window size feature did not start.");
        }
    }

    /// <summary>WindowResize+'s settings (its pluginConfigs file beside ours) read once into the window size settings, when that file exists.</summary>
    private void ImportWindowResizeSettings()
    {
        if (configuration.WindowSize.Imported)
            return;
        try
        {
            var file = Path.Combine(pluginInterface.ConfigFile.DirectoryName!, WindowSizer.RetiredPlugin + ".json");
            if (File.Exists(file) && JsonConvert.DeserializeObject<WindowSizeSettings>(File.ReadAllText(file)) is { } imported)
            {
                configuration.WindowSize = imported;
                log.Information("Window size settings taken from WindowResize+.");
            }
        }
        catch (Exception error)
        {
            log.Warning(error, "Could not read WindowResize+'s settings.");
        }
        configuration.WindowSize.Imported = true;
        settings.Save();
    }

    private void Dispose()
    {
        disposed = true;
        stop.Cancel();
        // GPose Together leaves its lobby before the IPC's game side it applies through goes.
        Step(StopTogether);
        // Our IPC's Disposed goes out first, while the posing core still runs.
        Step(StopIpc);
        Step(() => bridgeTools?.Dispose());
        Step(StopOtherPlugins);
        Step(StopActorRemoved);
        Step(StopImagePose);
        Step(StopReferences);
        Step(StopScene);
        if (cutsceneKeys != null)
            framework.Update -= cutsceneKeys.Tick;
        if (stillKeys != null)
            framework.Update -= stillKeys.Tick;
        if (freeKeys != null)
            framework.Update -= freeKeys.Tick;
        if (roster != null)
            framework.Update -= roster.Tick;
        Step(() => roster?.Dispose());
        Step(StopThumbnails);
        if (autoSaver != null)
            framework.Update -= autoSaver.Tick;
        Step(() => autoSaver?.Dispose());
        if (import != null)
            framework.Update -= import.Tick;
        Step(() => import?.Dispose());
        Step(() => editor?.Dispose());
        Step(browserWindow.Dispose);
        Step(() => session?.Dispose());
        Step(keys.Dispose);
        commands.RemoveHandler(Command);
        pluginInterface.UiBuilder.OpenMainUi -= toggleMain;
        pluginInterface.UiBuilder.OpenConfigUi -= toggleSettings;
        host.Draw -= DrawWindows;
        windowSystem.RemoveAllWindows();
        // Once nothing draws: the World editor's sky pictures.
        Step(posingWindow.World.Dispose);
        Step(host.Dispose);

        // One that fails must not keep the later ones from putting the game back.
        void Step(Action end)
        {
            try
            {
                end();
            }
            catch (Exception error)
            {
                log.Error(error, "Part of Instant Pose didn't unload cleanly.");
            }
        }
    }

    /// <summary>XIV Bridge's answer; false when it isn't loaded, or is a version without this IPC.</summary>
    private static bool Driven(ICallGateSubscriber<bool> bridge)
    {
        try { return bridge.InvokeFunc(); }
        catch (IpcNotReadyError) { return false; }
    }

    private void Start()
    {
        if (disposed)
            return;
        try
        {
            // The live setting, read on each call: a Bridge test's release puts it back in this same object.
            session = new PoseSession(pluginInterface, framework, clientState, objects, scanner, interop, data, () => configuration.HidePlayerNames,
                () => configuration.CameraUndoSize, plugin => OtherPlugins.Setting(configuration, plugin), log);
            // The Allow switches' status, the version gates' re-checks and the Brio and Ktisis banner (P8.7a).
            otherPlugins = new OtherPlugins(pluginInterface, session, configuration, settings.Save, GameVersion, log);
            posingWindow.OtherPlugins = otherPlugins;
            editor = new PoseEditor(session, configuration, settings.Save);
            // The stage goes to the selected actor: the picks first, then the posed actor.
            session.PosedActor = () => editor.ActorIndex;
            // The generated stages' layers chosen per duty zone, kept in the settings (read on each call: a Bridge test's release puts them back).
            session.Stage.LayerChoices = new StageLayerChoices(() => configuration.StageLayerSets, settings.Save);
            import = new ImportPreview(session, editor, configuration, settings.Save, () => gameGui.GameUiHidden, log);
            framework.Update += import.Tick;
            // After the session's own handler: an actor that went leaves no index-keyed state behind for the next one at its index.
            session.Tracker.ActorRemoved += editor.ActorRemoved;
            session.Tracker.ActorRemoved += import.ActorRemoved;
            // A test that holds the settings, or any XIV Bridge client driving the game without holding them.
            var bridgeDriven = pluginInterface.GetIpcSubscriber<bool>("XivBridge.Driven");
            var testing = new AutoSaveTesting(() => settings.Held, () => Driven(bridgeDriven),
                error => log.Warning(error, "Could not ask XIV Bridge whether a test drives the game; the autosaves go to your own folder."));
            autoSaver = new PoseAutoSaver(session, import, configuration, settings.Save, browserWindow.Library.AutoSaveRoot, log) { Testing = testing };
            framework.Update += autoSaver.Tick;
            session.Tracker.ActorRemoved += autoSaver.ActorRemoved;
            // Make thumbnails, after the import's tick; it stops while a GPose Together lobby is joined (read on each call: the session starts later).
            thumbnailJob = new PoseThumbnailJob(session, editor, import, textures, readback, () => gameGui.GameUiHidden, () => together?.InLobby == true, log);
            framework.Update += thumbnailJob.Tick;
            // After the session's handler, so the tracker has run this tick.
            roster = new ActorRoster(session, editor, configuration, settings.Save, targets, objects, () => sceneWindow.IsOpen, log);
            framework.Update += roster.Tick;
            editor.RedrawActors = roster.RedrawPicked;
            // Before the free camera's, so an Escape that stops a still doesn't also leave it.
            stillKeys = new StillKeys(session, editor, keys, () => posingWindow.Still.Folder, PhotoToast);
            framework.Update += stillKeys.Tick;
            freeKeys = new FreeCameraKeys(session, editor, configuration, settings.Save, keys);
            framework.Update += freeKeys.Tick;
            posingWindow.FreeKeys = freeKeys;
            cutsceneKeys = new CutsceneKeys(session, editor, roster, configuration, settings.Save, keys);
            framework.Update += cutsceneKeys.Tick;
            posingWindow.Cutscene = cutsceneKeys;
            editor.Cutscene = cutsceneKeys;
            posingWindow.Props = new PropPanel(configuration, settings.Save, posingWindow.CloseOnEscape);
            posingWindow.Charas = new CharaFileActions(session, roster, configuration, settings.Save);
            posingWindow.Mcdf = new McdfFileActions(session, roster, framework, log);
            // Session only: closed when GPose ends and on unload, nothing saved.
            var gpose = session.GPose;
            references = new ReferenceImageWindows(new ReferenceImages(new DalamudReferenceTextures(textures, log), () => gpose.IsGPosing));
            gpose.StateChanged += references.Images.GPoseChanged;
            framework.Update += references.Tick;
            posingWindow.References = references;
            StartImagePose(gpose);
            // The scene Save writes over, never an autosave's.
            var sceneTarget = new SceneTarget(browserWindow.SceneLibrary.ReadOnly);
            scene = new SceneSaver(session, import, roster, posingWindow.Charas!, sceneTarget);
            framework.Update += scene.Tick;
            session.Tracker.ActorRemoved += scene.ActorRemoved;
            posingWindow.Scene = scene;
            var treeActions = new SceneTreeActions(session, roster);
            sceneLoad = new SceneLoading(session, editor, clientState, framework, treeActions);
            framework.Update += sceneLoad.Tick;
            session.Tracker.ActorRemoved += sceneLoad.ActorRemoved;
            posingWindow.SceneLoad = sceneLoad;
            sceneLoadPanel = new SceneLoadPanel(session, sceneLoad, configuration, settings.Save, PlaceName, sceneTarget, () => posingWindow.Mcdf?.Folder);
            framework.Update += sceneLoadPanel.Tick;
            posingWindow.SceneLoadPanel = sceneLoadPanel;
            // The autosave writes the scene beside its poses, never while a scene loads; the scene library saves and opens through the same.
            autoSaver.Scene = scene;
            autoSaver.SceneLoader = sceneLoad.Loader;
            var loader = sceneLoad.Loader;
            scene.Loading = () => !loader.Settled;
            browserWindow.Scenes = scene;
            browserWindow.SceneLoad = sceneLoadPanel;
            groupPoses = new GroupPoseActions(session, editor, import, sceneLoad);
            framework.Update += groupPoses.Tick;
            groupPoseWindow.Groups = groupPoses;
            // The gizmo's ray snap: the world surface under the mouse, by the game's collision (Dalamud's, no signature).
            var overlay = new PosingOverlay(posingWindow, editor, keys, at => gameGui.ScreenToWorld(at, out var hit) ? hit : null);
            // Drawn with the other windows, so a cutscene's hide skips it too.
            var reopen = new ReopenButton(sceneWindow, gpose, configuration, settings.Save);
            posingWindow.Reopen = reopen;
            if (pluginInterface.IsDev)
                bridgeTools = new BridgeTools(pluginInterface, framework, log, session, editor, posingWindow, overlay, import, browserWindow, autoSaver, roster, freeKeys, cutsceneKeys, settings,
                    references.Images) { OtherPlugins = otherPlugins, Reopen = reopen, ImagePose = imagePose, Groups = groupPoses };
            windowSystem.AddWindow(overlay);
            windowSystem.AddWindow(reopen);
            sceneWindow.Actions = treeActions;
            posingWindow.Import = import;
            detailsWindow.Import = import;
            browserWindow.Import = import;
            browserWindow.Editor = editor;
            browserWindow.Thumbnails = thumbnailJob;
            posingWindow.AutoSaver = autoSaver;
            posingWindow.Roster = roster;
            posingWindow.Editor = editor;
            // Last, once the posing core runs (and after the Bridge's tools, which count our events): our own IPC, whose Initialized this sends.
            ipc = new PoseIpc(pluginInterface, framework, session, editor, import, sceneLoad, configuration, settings.Save, log);
            framework.Update += ipc.Tick;
            session.Tracker.ActorRemoved += ipc.ActorRemoved;
            posingWindow.Ipc = ipc;
            if (bridgeTools != null)
                bridgeTools.Ipc = ipc;
            StartSlappyAlign(session, editor, ipc);
            StartTogether();
        }
        catch (Exception error)
        {
            log.Error(error, "The posing core did not start.");
            posingWindow.StartError = $"The posing core did not start: {error.Message}";
            posingWindow.Editor = null;
            posingWindow.Import = null;
            detailsWindow.Import = null;
            browserWindow.Import = null;
            browserWindow.Editor = null;
            browserWindow.Thumbnails = null;
            posingWindow.AutoSaver = null;
            posingWindow.Roster = null;
            posingWindow.Props = null;
            posingWindow.Charas = null;
            posingWindow.Mcdf = null;
            posingWindow.References = null;
            posingWindow.Scene = null;
            posingWindow.SceneLoad = null;
            posingWindow.SceneLoadPanel = null;
            sceneWindow.Actions = null;
            posingWindow.FreeKeys = null;
            posingWindow.Cutscene = null;
            posingWindow.Reopen = null;
            StopTogether();
            StopIpc();
            StopOtherPlugins();
            StopActorRemoved();
            StopImagePose();
            StopReferences();
            StopScene();
            if (cutsceneKeys != null)
                framework.Update -= cutsceneKeys.Tick;
            cutsceneKeys = null;
            if (stillKeys != null)
                framework.Update -= stillKeys.Tick;
            stillKeys = null;
            if (freeKeys != null)
                framework.Update -= freeKeys.Tick;
            freeKeys = null;
            if (roster != null)
                framework.Update -= roster.Tick;
            roster?.Dispose();
            roster = null;
            StopThumbnails();
            if (autoSaver != null)
                framework.Update -= autoSaver.Tick;
            autoSaver?.Dispose();
            autoSaver = null;
            if (import != null)
                framework.Update -= import.Tick;
            import?.Dispose();
            import = null;
            editor = null;
            session?.Dispose();
            session = null;
        }
    }

    /// <summary>
    /// GPose Together (G1a and G1b, gpose-together-map section 4): the session, its change feed on the posing core's gestures and model transforms,
    /// its applies through the IPC's game side, and its scene sync on the lights, props, cameras and bone links (waiting while a scene loads or
    /// your character isn't there) and the World editor's states, ticked after the session. The other members' characters resolve to their
    /// stand-ins (G3, section 3.11), reconciled before the session's tick and never sent as yours. Your spawns sync as scene actors, and the other
/// members' are made here (G4b, section 3.12), stepped before the session's tick, never sent as yours, their look, delete and rename refused.
/// No lobby connects until <c>/ipose together create</c>
    /// or <c>join</c> (or a ghost lobby, on a relay in process); the party and friends directory (G6, section 3.15) connects while you are
    /// logged in and listed, ticked after the session.
    /// </summary>
    private void StartTogether()
    {
        standInGame = new Together.StandInGame(session!, this.objects, () => sceneLoad?.Loader.Running == true, pluginInterface, log);
        standIns = new Together.StandIns(standInGame, log: message => log.Information("{Message}", message));
        var ids = new Together.SyncIds(standIns, () => session!.YourCopy.Index);
        var remote = remoteActors = new Together.RemoteActors(new Together.RemoteActorGame(session!, standInGame, posingWindow.Charas!, standIns.IsStandIn), ids.IdOf,
            log: message => log.Information("{Message}", message), me: () => ids.Character is { } me ? new Together.ActorMaker(me.Name, me.World) : null);
        ids.Remote = remote;
        // Stand-ins and the other members' spawns: never yours to send, left out of freeze-all.
        var stands = standIns;
        Func<int, bool> theirs = index => stands.IsStandIn(index) || remote.IsRemote(index);
        if (editor != null)
            editor.StandIn = theirs;
        // The actor list shows each stand-in under its member's name and each member's spawn as theirs, never deleted nor renamed; a scene saves them so.
        if (roster != null)
        {
            roster.StandIn = standIns.MemberOf;
            // Its maker as its record names them: still them after they left, or came back under another member id.
            roster.RemoteSpawn = index => remote.MakerAt(index) is { } made ? made.Name
                : remote.CreatorAt(index) is { } maker ? together?.Members.FirstOrDefault(member => member.Id == maker)?.Hello?.Name ?? $"Member {maker}"
                : null;
        }
        session!.Appearances.Refusal = remote.LookRefusal;
        var game = new Together.TogetherGame(session!, ipc!, theirs);
        var feed = new Together.ChangeFeed(session!.Gestures, session.Transforms, session.Captures, game, ids);
        // Other members' status effects go on their actors here through your own status list, so they come off with yours when GPose ends.
        var tracked = session.Tracker;
        var statuses = new Together.StatusSync(new Together.ActorStatusesTarget(session.Statuses,
            index => tracked.Find(index) is { } actor ? new ActorId(index, actor.Address) : null), ids, log: message => log.Warning("{Message}", message));
        var apply = new Together.RemoteApply(new Together.PoseApiRemoteTarget(ipc!, session.Gestures), ids, feed, message => log.Warning("{Message}", message), statuses);
        // A stand-in that froze, or whose body turned final after a give-up, only after the member's pose landed on it: applied again on the
        // frozen frame and final body. The same for a member's spawn whose body turned final after a give-up.
        standIns.FrozeLate += (name, world) => apply.Reapply(Together.SyncIds.CharacterId(name, world));
        // A copy put back (or an actor mapped by hand let go) loses the member's status effects first.
        standIns.GivingBack += statuses.Release;
        remote.BodyLate += apply.Reapply;
        // The members' Animation window clips on their stand-ins and spawns: no freeze kept and no absolute pose landed while one plays.
        var anims = new Together.RemoteAnims(new Together.RemoteAnimGame(session), ids, apply, log: message => log.Information("{Message}", message));
        apply.Hold = anims.Holds;
        standIns.Animating = anims.Animating;
        remote.Animating = anims.Animating;
        // The shared clock is timed to the millisecond: the tick count moves in steps of about 16 ms on Windows.
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var objects = new Together.SceneObjects(session.Lights, session.Props, session.Cameras, session.BoneLinks, () => session.GPose.IsGPosing,
            () => sceneLoad?.Loader.Running == true || session.Tracker.Find(session.YourCopy.Index) == null,
            actor => ids.LinkId(actor.ObjectIndex, game.Owned(actor.ObjectIndex)),
            id => ids.LinkActor(id) is { } index && session.Tracker.Find(index) is { } actor ? new ActorId(index, actor.Address) : null, remote, standIns.Keeps,
            session.SceneHistory.Changing);
        var scene = new Together.SceneSync(objects, new Together.TogetherStates(session), log: message => log.Warning("{Message}", message),
            changing: session.SceneHistory.Changing);
        var dev = togetherDev = new Together.TogetherDev(standIns, standInGame, this.objects, TogetherIdentity, posingWindow.Charas!) { Actors = remote };
        // Your GPose copy's look as an export reads it (the Appearance window's edits on it, Glamourer's and Penumbra's look), once a second;
        // a read is skipped while it isn't drawn whole as a human (a redraw), and the look withdrawn out of GPose or with no copy.
        var charas = posingWindow.Charas!;
        var looks = new Together.LookFeed(
            () => session.Appearances.Read(session.YourCopy.Index) is { Human: true, RenderFlags: 0, DrawObject: not 0 } ? charas.Build(session.YourCopy.Index, out _) : null,
            () => !session.GPose.IsGPosing || session.Tracker.Find(session.YourCopy.Index) == null,
            log: message => log.Information("{Message}", message));
        together = new Together.TogetherSession(lobbyId => dev.Connect(lobbyId) ?? (Together.WebSocketTransport.LobbyUri(Configuration.TogetherRelay, lobbyId) is { } uri
            ? new Together.WebSocketTransport(uri)
            : new Together.ClosedTransport($"The relay address isn't a wss:// address: {Configuration.TogetherRelay}")), ids, feed, apply,
            () => watch.ElapsedMilliseconds, scene: scene,
            worldName: world => data.GetExcelSheet<Lumina.Excel.Sheets.World>().TryGetRow(world, out var row) ? row.Name.ExtractText() : null, looks: looks,
            anims: anims);
        // Each member's own look goes on their stand-in here.
        together.LookReceived += standIns.Look;
        dev.Session = together;
        // The party and friends directory (G6, section 3.15): your party members and friends who run Instant Pose, with Join and Invite.
        var contacts = new Together.DirectoryGame(pluginInterface, clientState, playerState, this.objects, partyList, log);
        directory = new Together.TogetherDirectory(() => Together.WebSocketTransport.PresenceUri(Configuration.TogetherRelay) is { } presence
                ? new Together.WebSocketDirectoryLink(presence)
                : new Together.ClosedDirectoryLink($"The relay address isn't a wss:// address: {Configuration.TogetherRelay}"),
            together, contacts.Read, TogetherIdentity, () => configuration.TogetherListed, () => configuration.TogetherAskFirst,
            new Together.PresenceBook(pluginInterface.GetPluginConfigDirectory(), message => log.Warning("{Message}", message)),
            hideNames: () => configuration.HidePlayerNames,
            worldName: world => data.GetExcelSheet<Lumina.Excel.Sheets.World>().TryGetRow(world, out var row) ? row.Name.ExtractText() : null,
            zoneName: PlaceName,
            // Each prompt as a toast with its answer on it (Join / Dismiss, Let in / Decline), in and out of GPose.
            prompted: (kind, tag, text, lasts) => TogetherToasts.Show(notifications, () => directory, () => together, () => togetherDev?.EndGhost(), kind, tag, text, lasts));
        // The soft locks as the editors read them (G5b): another member's lock greys a light, prop or camera here and refuses its edits.
        var lobby = together;
        var posed = session;
        var locks = new Together.TogetherLocks(() => lobby, () => posed.HidePlayerNames, (kind, local) => kind switch
        {
            Together.SceneKind.Light => posed.Lights.Find(local)?.Label,
            Together.SceneKind.Prop => posed.Props.Find(local)?.Label,
            Together.SceneKind.Camera => posed.Cameras.Find(local)?.Name,
            _ => null,
        });
        session.TogetherLocks = locks;
        session.StatusesShared = index => lobby.InLobby ? game.Owned(index) : null;
        session.Cameras.HeldBy = id => locks.Refusal(Together.SceneKind.Camera, id);
        session.LightGroups.HeldBy = id => locks.Refusal(Together.SceneKind.Light, id);
        if (bridgeTools != null)
            bridgeTools.Together = dev;
        framework.Update += TogetherTick;
        session.Tracker.ActorRemoved += together.ActorRemoved;
    }

    /// <summary>Who you are in a lobby: Instant Pose's version and your character (its content id stays here); null before login.</summary>
    private Together.TogetherIdentity? TogetherIdentity() => objects.LocalPlayer is { } player
        ? new Together.TogetherIdentity(typeof(Plugin).Assembly.GetName().Version?.ToString() ?? "0", player.Name.TextValue, player.HomeWorld.RowId, playerState.ContentId)
        : null;

    private void TogetherTick(IFramework _)
    {
        if (together == null)
            return;
        // The stand-ins first, so this tick's applies resolve to the ones there now; a failure here doesn't hold the session up.
        try
        {
            standIns?.Tick(together);
        }
        catch (Exception error)
        {
            log.Warning(error, "GPose Together's stand-ins failed to update.");
        }
        // The members' spawns too: made, dressed and frozen before their poses land; deleted once you are out of the lobby (held while reconnecting).
        try
        {
            remoteActors?.Tick(together.InLobby);
        }
        catch (Exception error)
        {
            log.Warning(error, "GPose Together's members' spawns failed to update.");
        }
        try
        {
            // Another character logged in: out of the first one's lobby before anything of this one's is sent (a ghost lobby ends with it).
            if (together.LoggedInAs(objects.LocalPlayer != null ? playerState.ContentId : 0))
                togetherDev?.EndGhost();
            // The other members' changes make no undo steps of yours.
            if (together.State is not (Together.TogetherState.Idle or Together.TogetherState.Closed) && session is { } live)
                live.SceneHistory.Absorb(together.Tick);
            else
                together.Tick();
            togetherDev?.Tick();
        }
        catch (Exception error)
        {
            log.Warning(error, "GPose Together's tick failed.");
        }
        // After the session's tick, so the lobby flag and a code just joined are this tick's.
        try
        {
            directory?.Tick();
        }
        catch (Exception error)
        {
            log.Warning(error, "GPose Together's party and friends directory failed to update.");
        }
    }

    /// <summary>
    /// GPose Together's tick and actor handler let go, then its lobby left, the ghost gone, the stand-ins deleted, and every overworld character
    /// they hid shown again, that last whatever went wrong before it.
    /// </summary>
    private void StopTogether()
    {
        if (together == null)
        {
            // A start that threw before the session was made: Penumbra's redraw event let go all the same.
            standInGame?.Dispose();
            standInGame = null;
            return;
        }
        framework.Update -= TogetherTick;
        if (bridgeTools != null)
            bridgeTools.Together = null;
        if (editor != null)
            editor.StandIn = null;
        if (roster != null)
        {
            roster.StandIn = null;
            roster.RemoteSpawn = null;
        }
        if (session != null)
        {
            session.Appearances.Refusal = null;
            session.TogetherLocks = null;
            session.StatusesShared = null;
            session.Cameras.HeldBy = null;
            session.LightGroups.HeldBy = null;
        }
        try
        {
            if (session != null)
                session.Tracker.ActorRemoved -= together.ActorRemoved;
            // Off the directory first: it answers knocks from the session.
            directory?.Dispose();
            directory = null;
            together.Dispose();
            togetherDev?.Dispose();
            // Not while the game shuts down, like the show below: the session's dispose deletes the spawns, and no adopted copy is put back.
            if (!framework.IsFrameworkUnloading)
            {
                standIns?.Clear();
                remoteActors?.Clear();
            }
        }
        finally
        {
            // Not while the game shuts down: the characters' memory goes with it.
            if (!framework.IsFrameworkUnloading)
                standInGame?.ShowAll();
            // Penumbra's redraw event let go.
            standInGame?.Dispose();
            together = null;
            directory = null;
            togetherDev = null;
            standIns = null;
            remoteActors = null;
            standInGame = null;
        }
    }

    /// <summary>
    /// <c>/ipose together</c>'s sub-commands, a dev entry beside the GPose Together window (G5b): <c>create</c>, <c>join &lt;code&gt;</c>, <c>leave</c>, <c>request</c>
    /// (granted at once), <c>give &lt;member&gt;</c>, <c>follow on|off</c>, <c>map &lt;member&gt; &lt;index&gt;|auto</c>
    /// (a member's stand-in by hand), <c>ghost start &lt;index|name&gt;</c>, <c>ghost pose &lt;path|json&gt;</c>, <c>ghost model &lt;x y z yaw&gt;</c>
    /// and <c>ghost leave</c> (a made-up member in a lobby on a relay in process, <see cref="Together.TogetherDev"/>), for G5a
    /// <c>ghost lock &lt;actor id|env&gt; on|off [silent]</c>, <c>ghost drop [close] [rejoin]</c>, <c>ghost rejoin</c> and <c>drop [code] [linger]</c>
    /// (your own connection to a ghost lobby), and <c>status</c> (reconnecting with its try, the host, the scene's synced objects, locks, Follow,
    /// changes waiting, your own state changes put back and each member's stand-in too). With nothing the command opens the window instead (<see cref="OnCommand"/>). Returns the chat line.
    /// </summary>
    private string TogetherCommand(string[] words)
    {
        if (together == null || togetherDev == null)
            return "GPose Together isn't running: the posing core didn't start.";
        var dev = togetherDev;
        Together.TogetherIdentity? Identity() => TogetherIdentity();
        int? Member() => int.TryParse(words.ElementAtOrDefault(2), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : null;
        switch (words.ElementAtOrDefault(1)?.ToLowerInvariant())
        {
            case "create":
                if (Identity() is not { } creator)
                    return "Log in first.";
                dev.EndGhost();
                return $"Lobby created: {together.Create(creator)}. Others join with /ipose together join <code>.";
            case "join":
                if (Identity() is not { } joiner)
                    return "Log in first.";
                dev.EndGhost();
                return together.Join(string.Join(' ', words.Skip(2)), joiner) ? $"Joining {together.Code}…" : together.Problem!;
            case "leave":
                together.Leave();
                dev.EndGhost();
                return "Left the lobby.";
            case "map" when Member() is { } mapped && words.ElementAtOrDefault(3) is { } target:
                return dev.Map(mapped, target);
            case "ghost":
                switch (words.ElementAtOrDefault(2)?.ToLowerInvariant())
                {
                    case "start" when words.Length > 3:
                        var rest = string.Join(' ', words.Skip(3));
                        return int.TryParse(rest, NumberStyles.Integer, CultureInfo.InvariantCulture, out var claimed)
                            ? dev.StartGhost(claimed, null)
                            : dev.StartGhost(null, rest);
                    case "pose" when words.Length > 3:
                        return dev.GhostPose(string.Join(' ', words.Skip(3)));
                    case "model" when words.Length == 7 && words.Skip(3).Select(word =>
                                          float.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : (float?)null).ToArray() is
                                          [{ } x, { } y, { } z, { } yaw]:
                        return dev.GhostModel(new Vector3(x, y, z), yaw);
                    case "leave":
                        return dev.GhostLeave();
                    case "lock" when words.Length >= 5 && words[4].ToLowerInvariant() is "on" or "off":
                        return dev.GhostLock(words[3], words[4].Equals("on", StringComparison.OrdinalIgnoreCase), !words.Skip(5).Any(word => word.Equals("silent", StringComparison.OrdinalIgnoreCase)));
                    case "drop":
                        return dev.GhostDrop(!words.Skip(3).Any(word => word.Equals("close", StringComparison.OrdinalIgnoreCase)),
                            words.Skip(3).Any(word => word.Equals("rejoin", StringComparison.OrdinalIgnoreCase)));
                    case "rejoin":
                        return dev.GhostRejoin();
                    default:
                        return "Use /ipose together ghost start <object index or name>, ghost pose <path or JSON>, ghost model <x> <y> <z> <yaw degrees>, " +
                               "ghost lock <actor id|env> on|off [silent], ghost drop [close] [rejoin], ghost rejoin or ghost leave.";
                }
            case "drop":
                return dev.DropSelf(Member() ?? Together.LoopbackRelay.TimedOut, words.Skip(2).Any(word => word.Equals("linger", StringComparison.OrdinalIgnoreCase)));
            case "request":
                together.RequestControl();
                return "Asked for control: it comes at once.";
            case "give" when Member() is { } to:
                together.GiveControl(to);
                return $"Gave the controller role to member {to}.";
            case "follow" when together.Scene is { } followed && words.ElementAtOrDefault(2)?.ToLowerInvariant() is "on" or "off":
                followed.Follow = words[2].Equals("on", StringComparison.OrdinalIgnoreCase);
                return followed.Follow ? "Following the environment, fog, studio set, stage, void mode and shader lights of whoever has control." : "Keeping your own environment, fog, studio set, stage, void mode and shader lights.";
            case "status":
                var members = string.Join(", ", together.Members.Select(member =>
                    $"{member.Id}{(member.Id == together.You ? " (you)" : "")}{(member.Id == together.Host ? " (host)" : "")}{(member.Id == together.Controller ? " (controller)" : "")}: {member.Hello?.Name ?? "?"}{(member.Refused ? " refused" : "")}{(member.Conflict ? " (same character as another member)" : "")}{(Together.TogetherTexts.InStep(together.InStep(member.Id)) is { } inStep ? $" ({inStep})" : "")}"));
                var synced = together.Scene is { } sync
                    ? $" Scene: {sync.Count(Together.SceneKind.Light)} lights, {sync.Count(Together.SceneKind.Prop)} props, {sync.Count(Together.SceneKind.Camera)} cameras, {sync.Count(Together.SceneKind.Actor)} actors; " +
                      $"{together.Locks.Count} locks ({sync.Locked} yours); Follow {(sync.Follow ? "on" : "off")}; {sync.Pending} waiting to apply; " +
                      $"{sync.Reverted} of your own state changes put back to the lobby's; {(together.SceneInStep is { } matches ? matches ? "the same as the lobby's" : "catching up with the lobby's" : "not compared yet")}, " +
                      $"{together.Missed} asks for something missed." +
                      $"{(sync.Problem is { } sceneProblem ? $" {sceneProblem}" : "")}"
                    : "";
                return $"{together.StateText}{(together.Code is { } code ? $" {code}" : "")}{(together.Lost is { } lost ? $" ({lost})" : "")}. Members: {(members.Length > 0 ? members : "none")}." +
                       $"{(together.Asking ? " Asking for control." : "")}" +
                       $"{(together.Held > 0 ? $" {together.Held} frames held by the rate limit." : "")}{synced}{dev.StandInLine()}" +
                       $"{(together.Problem is { } problem ? $" Problem: {problem}" : "")}{(together.Apply.Problem is { } applyProblem ? $" {applyProblem}" : "")}" +
                       $"{(together.Note is { } note ? $" {note}" : "")}";
            default:
                return "Use /ipose together create, join <code>, leave, request, give <member>, follow on|off, " +
                       "map <member> <index>|auto, ghost start|pose|model|lock|drop|rejoin|leave, drop [code] [linger] (a ghost lobby only) or status. " +
                       "/ipose together alone opens the window.";
        }
    }

    /// <summary>Our IPC's tick and actor handler let go, then its gates unregistered (Disposed sent) and its watches taken off.</summary>
    private void StopIpc()
    {
        if (ipc == null)
            return;
        posingWindow.Ipc = null;
        if (bridgeTools != null)
            bridgeTools.Ipc = null;
        framework.Update -= ipc.Tick;
        if (session != null)
            session.Tracker.ActorRemoved -= ipc.ActorRemoved;
        ipc.Dispose();
        ipc = null;
    }

    /// <summary>The other plugins' events taken off, before the session's wrappers they re-check go.</summary>
    private void StopOtherPlugins()
    {
        posingWindow.OtherPlugins = null;
        if (bridgeTools != null)
            bridgeTools.OtherPlugins = null;
        otherPlugins?.Dispose();
        otherPlugins = null;
    }

    /// <summary>Make thumbnails' tick let go and its run stopped, its preview cancelled while the import panel is still there.</summary>
    private void StopThumbnails()
    {
        if (thumbnailJob == null)
            return;
        browserWindow.Thumbnails = null;
        framework.Update -= thumbnailJob.Tick;
        thumbnailJob.Dispose();
        thumbnailJob = null;
    }

    /// <summary>The editor, the import panel and the autosave stop hearing of actors that went.</summary>
    private void StopActorRemoved()
    {
        if (session == null)
            return;
        if (editor != null)
            session.Tracker.ActorRemoved -= editor.ActorRemoved;
        if (import != null)
            session.Tracker.ActorRemoved -= import.ActorRemoved;
        if (autoSaver != null)
            session.Tracker.ActorRemoved -= autoSaver.ActorRemoved;
    }

    /// <summary>
    /// Pose from picture (<see cref="ImagePose.ImagePoseService"/>): the reference pictures' button, the pose file panel's "From picture" and the
    /// Settings block, the consent; its runtime closed when GPose ends. Nothing is downloaded or loaded until the user asks.
    /// </summary>
    private void StartImagePose(GPoseService gpose)
    {
        imagePose = new ImagePose.ImagePoseService(configuration, settings.Save, framework, readback, references!.Images, () => editor, () => import,
            posingWindow.ShowImport, pluginInterface.GetPluginConfigDirectory(), pluginInterface.AssemblyLocation.DirectoryName!, log)
        {
            ShowConsent = imagePoseConsent.Open,
            ConsentOpen = () => imagePoseConsent.IsOpen,
        };
        gpose.StateChanged += imagePose.GPoseChanged;
        framework.Update += imagePose.Tick;
        posingWindow.ImagePose = imagePose;
        references.ImagePose = imagePose;
        imagePoseConsent.Service = imagePose;
    }

    /// <summary>Pose from picture let go: its tick and GPose handler, the windows' hold on it, its download and runtime.</summary>
    private void StopImagePose()
    {
        if (imagePose == null)
            return;
        posingWindow.ImagePose = null;
        if (bridgeTools != null)
            bridgeTools.ImagePose = null;
        imagePoseConsent.Service = null;
        imagePoseConsent.IsOpen = false;
        if (references != null)
            references.ImagePose = null;
        framework.Update -= imagePose.Tick;
        if (session != null)
            session.GPose.StateChanged -= imagePose.GPoseChanged;
        imagePose.Dispose();
        imagePose = null;
    }

    /// <summary>The reference images' tick and GPose handler let go, and every picture freed.</summary>
    private void StopReferences()
    {
        if (references == null)
            return;
        framework.Update -= references.Tick;
        if (session != null)
            session.GPose.StateChanged -= references.Images.GPoseChanged;
        references.Dispose();
        references = null;
    }

    /// <summary>A scene load stopped, then Save scene's, Load scene's and the loader's ticks and actor handlers let go, and their watches taken off.</summary>
    private void StopScene()
    {
        browserWindow.Scenes = null;
        browserWindow.SceneLoad = null;
        // Before the scene loader, whose watches it uses.
        groupPoseWindow.Groups = null;
        if (groupPoses != null)
        {
            framework.Update -= groupPoses.Tick;
            groupPoses.Dispose();
            groupPoses = null;
        }
        if (autoSaver != null)
        {
            autoSaver.Scene = null;
            autoSaver.SceneLoader = null;
        }
        if (sceneLoadPanel != null)
        {
            framework.Update -= sceneLoadPanel.Tick;
            sceneLoadPanel = null;
        }
        if (sceneLoad != null)
        {
            framework.Update -= sceneLoad.Tick;
            if (session != null)
                session.Tracker.ActorRemoved -= sceneLoad.ActorRemoved;
            sceneLoad.Dispose();
            sceneLoad = null;
        }
        if (scene == null)
            return;
        framework.Update -= scene.Tick;
        if (session != null)
            session.Tracker.ActorRemoved -= scene.ActorRemoved;
        scene.Dispose();
        scene = null;
    }

    /// <summary>The windows and the reference images, not drawn while a cutscene plays with its hide setting on, so every way it ends shows them again.</summary>
    private void DrawWindows()
    {
        if (cutsceneKeys?.Hiding == true)
            return;
        // Before any window draws: whether a popup is open as the frame begins, so its closing press runs no hotkey too.
        posingWindow.FrameStart();
        windowSystem.Draw();
        // Once every window drew: the ends of the frame's gestures, and the hotkeys while the Posing window is closed.
        posingWindow.FrameEnd();
        // Last, when this frame's changes are in: the scene's undo steps.
        session?.SceneHistory.Tick(PosingWindow.SceneBusy);
        references?.Draw();
    }

    /// <summary>How a photo ended, or why it was refused, as a toast: the main window may be closed or on another page.</summary>
    private void PhotoToast(string message, bool failed) => notifications.AddNotification(new Notification
    {
        Title = "Photo",
        Content = message,
        Type = failed ? NotificationType.Warning : NotificationType.Info,
    });

    /// <summary>The TerritoryType sheet's place name for the territory, or null (the load window's map line, looked up once per territory).</summary>
    private string? PlaceName(uint territory) =>
        data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(territory) is { } row && row.PlaceName.ValueNullable is { } place ? place.Name.ExtractText().Trim() : null;

    /// <summary>The game's version as its data files give it (the support info's line), or null.</summary>
    private string? GameVersion() => data.GameData.Repositories.TryGetValue("ffxiv", out var repository) ? repository.Version : null;

    /// <summary>
    /// The Slappy window's Align and Nudge: by Slappy's own points (IPC v2), never while another edit, an import or a scene load is under way,
    /// and never moving a GPose Together member's actor.
    /// </summary>
    private static void StartSlappyAlign(PoseSession session, PoseEditor editor, PoseIpc ipc)
    {
        var slappy = session.Slappy;
        session.SlappyAligner = new SlappyAlign(new SlappyAlignBody(session, () => ipc.Busy ?? editor.ModelBlocked, editor.Theirs),
            (doer, other, action) => slappy.Availability == SlappyAvailability.Setup && slappy.AlignPoints(doer, other, action) is { } points ? (true, points.From, points.To) : default,
            action => (slappy.Availability == SlappyAvailability.Setup ? session.SlappySetup.Actions : SlappyPairs.Spots).ElementAtOrDefault(action));
    }

    /// <summary>
    /// <c>/ipose</c> toggles the main window, <c>/ipose anim</c> the Animation window, <c>/ipose slappy</c> the Slappy window, <c>/ipose together</c> the GPose Together window (its
    /// sub-commands in dev builds, <see cref="TogetherCommand"/>), <c>/ipose size</c> the Window size window, <c>/ipose setup</c>
    /// opens the setup, <c>/ipose changelog</c> toggles the changelog, <c>/ipose fps [n|on|off]</c> shows or sets the general FPS limit (<see cref="FpsCommand"/>).
    /// </summary>
    private void OnCommand(string command, string args)
    {
        var words = args.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        switch (words.FirstOrDefault()?.ToLowerInvariant())
        {
            case null:
                sceneWindow.Toggle();
                break;
            case "size" when words.Length > 1 && windowSizer != null:
                // WindowResize+'s undocumented diagnostics, into the Dalamud log.
                chat.Print($"[Instant Pose] {windowSizer.Debug(words[1].ToLowerInvariant(), words.ElementAtOrDefault(2))}");
                break;
            case "size":
                toggleWindowSize();
                break;
            case "setup":
                setupWindow.IsOpen = true;
                break;
            case "changelog":
                changelogWindow.Toggle();
                break;
            case "fps":
                chat.Print($"[Instant Pose] {FpsCommand(words.ElementAtOrDefault(1))}");
                break;
            // GPose Together's window (G5b), drawn with the main window as the Animation window; its sub-commands are a dev entry, in dev builds only.
            case "together" when words.Length == 1:
                if (togetherWindow.IsOpen && !sceneWindow.IsOpen)
                    sceneWindow.IsOpen = true;
                else
                {
                    togetherWindow.Toggle();
                    if (togetherWindow.IsOpen)
                        sceneWindow.IsOpen = true;
                }
                break;
            case "together" when pluginInterface.IsDev:
                chat.Print($"[Instant Pose] {TogetherCommand(words)}");
                break;
            case "anim":
                // Drawn only with the main window: open but hidden behind a closed main window, it shows by opening that; opened, it opens that too.
                if (animationWindow.IsOpen && !sceneWindow.IsOpen)
                    sceneWindow.IsOpen = true;
                else
                {
                    animationWindow.Toggle();
                    if (animationWindow.IsOpen)
                        sceneWindow.IsOpen = true;
                }
                break;
            case "slappy":
                // Drawn with the main window, as the Animation window.
                if (slappyWindow.IsOpen && !sceneWindow.IsOpen)
                    sceneWindow.IsOpen = true;
                else
                {
                    slappyWindow.Toggle();
                    if (slappyWindow.IsOpen)
                        sceneWindow.IsOpen = true;
                }
                break;
            default:
                chat.Print($"[Instant Pose] Unknown command: {words[0]}. Use /ipose, /ipose anim, /ipose slappy, /ipose together, /ipose size, /ipose setup, /ipose changelog or /ipose fps.");
                break;
        }
    }

    /// <summary>
    /// <c>/ipose fps</c>: no argument reports the general FPS limit, a number sets it (5 to 360) and turns it on (0 or less turns it off), <c>on</c>
    /// and <c>off</c> switch it. Returns the chat line. The window size feature paces it, so without that feature the setting is kept but has no effect.
    /// </summary>
    private string FpsCommand(string? argument)
    {
        var config = configuration.WindowSize;
        switch (argument?.ToLowerInvariant())
        {
            case null:
                break;
            case "on":
                config.LimitFps = true;
                settings.Save();
                break;
            case "off":
                config.LimitFps = false;
                settings.Save();
                break;
            default:
                if (!int.TryParse(argument, NumberStyles.Integer, CultureInfo.InvariantCulture, out int fps))
                    return $"Unknown FPS setting: {argument}. Use /ipose fps, /ipose fps <5 to 360>, /ipose fps on or /ipose fps off (or 0).";
                // 0 or less is off, as on the pacer; the cap kept stays as it was.
                if (fps > 0)
                    config.FpsLimit = FrameRateLimit.Normalize(fps);
                config.LimitFps = fps > 0;
                settings.Save();
                break;
        }
        string state = FrameRateLimit.Describe(config.LimitFps, config.FpsLimit);
        return windowSizer is { Disposing: false } ? state : state + " The window size feature isn't running, so it doesn't apply.";
    }
}
