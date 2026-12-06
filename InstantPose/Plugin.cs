using System.Numerics;
using Dalamud.Game.Command;
using Dalamud.Interface;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using InstantPose.Game;
using InstantPose.Testing;
using InstantPose.Windows;
using LinkUi;
using Newtonsoft.Json;

namespace InstantPose;

/// <summary>Instant Pose: the plugin entry, which sets up the LinkUi host, the posing window, its overlay and the posing core.</summary>
public sealed class Plugin : IDalamudPlugin
{
    private const string Command = "/ipose";

    /// <summary>Instant Pose's accent colour, violet #9B7BEA.</summary>
    private static readonly Vector4 Accent = new(0x9B / 255f, 0x7B / 255f, 0xEA / 255f, 1f);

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
    private readonly ISeStringEvaluator strings;
    private readonly ITextureProvider textures;
    private readonly LinkUiHost host;
    private readonly WindowSystem windowSystem = new("InstantPose");
    private readonly Configuration configuration;
    private readonly SettingsHold<Configuration> settings;
    private readonly ShortcutKeys keys;
    private readonly PosingWindow posingWindow;
    private readonly ExportDetailsWindow detailsWindow;
    private readonly PoseBrowserWindow browserWindow;
    private readonly SettingsWindow settingsWindow;
    private readonly Action togglePosing;
    private readonly Action toggleSettings;
    private readonly CancellationTokenSource stop = new();
    private PoseSession? session;
    private PoseEditor? editor;
    private ImportPreview? import;
    private PoseAutoSaver? autoSaver;
    private ActorRoster? roster;
    private FreeCameraKeys? freeKeys;
    private CutsceneKeys? cutsceneKeys;
    private ReferenceImageWindows? references;
    private SceneSaver? scene;
    private SceneLoading? sceneLoad;
    private SceneLoadPanel? sceneLoadPanel;
    private SceneWindow? sceneWindow;
    private BridgeTools? bridgeTools;
    private PoseIpc? ipc;
    private OtherPlugins? otherPlugins;
    private bool disposed;

    public Plugin(IDalamudPluginInterface pluginInterface, ICommandManager commands, IPluginLog log, IFramework framework, IClientState clientState,
        IObjectTable objects, ISigScanner scanner, IGameInteropProvider interop, IKeyState keyState, ITextureProvider textures, IGameGui gameGui,
        ITargetManager targets, IDataManager data, ISeStringEvaluator strings)
    {
        this.gameGui = gameGui;
        this.targets = targets;
        this.data = data;
        this.strings = strings;
        this.textures = textures;
        this.pluginInterface = pluginInterface;
        this.commands = commands;
        this.framework = framework;
        this.clientState = clientState;
        this.objects = objects;
        this.scanner = scanner;
        this.interop = interop;
        this.log = log;
        configuration = pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        // Every save goes through the hold, which a Bridge test takes so the user's file stays as it is (Dalamud's own JSON for the copy).
        settings = new SettingsHold<Configuration>(configuration, () => pluginInterface.SavePluginConfig(configuration),
            config => JsonConvert.DeserializeObject<Configuration>(JsonConvert.SerializeObject(config))!);
        keys = new ShortcutKeys(keyState, framework);
        // The host comes first: a ToolWindow throws without one.
        host = new LinkUiHost(pluginInterface, log, new LinkUiOptions(Accent, FontAwesomeIcon.Child));
        posingWindow = new PosingWindow(keys, textures) { SettingsHeld = () => settings.Held };
        windowSystem.AddWindow(posingWindow);
        // Dalamud's settings button and the posing window's cog open the settings.
        settingsWindow = new SettingsWindow(posingWindow);
        windowSystem.AddWindow(settingsWindow);
        posingWindow.HeaderActions.Add(new HeaderAction(FontAwesomeIcon.Cog, "Settings", settingsWindow.Toggle, () => settingsWindow.IsOpen));
        detailsWindow = new ExportDetailsWindow(textures);
        windowSystem.AddWindow(detailsWindow);
        posingWindow.Details = detailsWindow;
        var library = new PoseLibraryState(configuration.PoseLibraryFolders, configuration.PoseFavourites, settings.Save,
            Path.Combine(pluginInterface.GetPluginConfigDirectory(), "AutoSaves"));
        // The scene library (P8.5): the user's scene folders, the autosaves first and read-only; no favourites are kept for scenes.
        var sceneLibrary = new PoseLibraryState(configuration.SceneLibraryFolders, new HashSet<string>(StringComparer.Ordinal), settings.Save, library.AutoSaveRoot,
            SceneRecords.Extension);
        browserWindow = new PoseBrowserWindow(configuration, settings.Save, library, sceneLibrary, textures, posingWindow, detailsWindow);
        windowSystem.AddWindow(browserWindow);
        posingWindow.Library = browserWindow;
        host.Draw += DrawWindows;
        togglePosing = posingWindow.Toggle;
        pluginInterface.UiBuilder.OpenMainUi += togglePosing;
        toggleSettings = settingsWindow.Toggle;
        pluginInterface.UiBuilder.OpenConfigUi += toggleSettings;
        // Posing happens in GPose, where Dalamud hides plugin windows unless told not to.
        pluginInterface.UiBuilder.DisableGposeUiHide = true;
        commands.AddHandler(Command, new CommandInfo(OnCommand) { HelpMessage = "Open Instant Pose." });
        // Brio creates its hooks two ticks after load ("why do we need to wait several frames for some users?");
        // kept until the reason is known. It also puts every game access on the framework thread.
        framework.RunOnTick(Start, delayTicks: 2, cancellationToken: stop.Token);
    }

    public void Dispose()
    {
        disposed = true;
        stop.Cancel();
        // Our IPC's Disposed goes out first, while the posing core still runs.
        StopIpc();
        bridgeTools?.Dispose();
        StopOtherPlugins();
        StopActorRemoved();
        StopReferences();
        StopScene();
        if (cutsceneKeys != null)
            framework.Update -= cutsceneKeys.Tick;
        if (freeKeys != null)
            framework.Update -= freeKeys.Tick;
        if (roster != null)
            framework.Update -= roster.Tick;
        roster?.Dispose();
        if (autoSaver != null)
            framework.Update -= autoSaver.Tick;
        autoSaver?.Dispose();
        if (import != null)
            framework.Update -= import.Tick;
        import?.Dispose();
        editor?.Dispose();
        browserWindow.Dispose();
        session?.Dispose();
        keys.Dispose();
        commands.RemoveHandler(Command);
        pluginInterface.UiBuilder.OpenMainUi -= togglePosing;
        pluginInterface.UiBuilder.OpenConfigUi -= toggleSettings;
        host.Draw -= DrawWindows;
        windowSystem.RemoveAllWindows();
        host.Dispose();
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
            import = new ImportPreview(session, editor, configuration, settings.Save, () => gameGui.GameUiHidden, log);
            framework.Update += import.Tick;
            // After the session's own handler: an actor that went leaves no index-keyed state behind for the next one at its index.
            session.Tracker.ActorRemoved += editor.ActorRemoved;
            session.Tracker.ActorRemoved += import.ActorRemoved;
            autoSaver = new PoseAutoSaver(session, import, configuration, settings.Save, browserWindow.Library.AutoSaveRoot, log);
            framework.Update += autoSaver.Tick;
            session.Tracker.ActorRemoved += autoSaver.ActorRemoved;
            // After the session's handler, so the tracker has run this tick.
            roster = new ActorRoster(session, editor, configuration, settings.Save, targets, objects, () => posingWindow.IsOpen,
                new CompanionCatalog(data, strings, log), log);
            framework.Update += roster.Tick;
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
            browserWindow.Scenes = scene;
            browserWindow.SceneLoad = sceneLoadPanel;
            // The gizmo's ray snap: the world surface under the mouse, by the game's collision (Dalamud's, no signature).
            var overlay = new PosingOverlay(posingWindow, editor, keys, at => gameGui.ScreenToWorld(at, out var hit) ? hit : null);
            // Drawn with the other windows, so a cutscene's hide skips it too.
            var reopen = new ReopenButton(posingWindow, gpose, configuration, settings.Save);
            posingWindow.Reopen = reopen;
            if (pluginInterface.IsDev)
                bridgeTools = new BridgeTools(pluginInterface, framework, log, session, editor, posingWindow, overlay, import, browserWindow, autoSaver, roster, freeKeys, cutsceneKeys, settings,
                    references.Images) { OtherPlugins = otherPlugins, Reopen = reopen };
            windowSystem.AddWindow(overlay);
            windowSystem.AddWindow(reopen);
            // The scene's tree beside the posing window (U2), drawn while that is open.
            sceneWindow = new SceneWindow(posingWindow, session, roster, editor, treeActions, configuration, settings.Save, keys);
            windowSystem.AddWindow(sceneWindow);
            posingWindow.SceneWindow = sceneWindow;
            posingWindow.Import = import;
            detailsWindow.Import = import;
            browserWindow.Import = import;
            browserWindow.Editor = editor;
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
            posingWindow.AutoSaver = null;
            posingWindow.Roster = null;
            posingWindow.Props = null;
            posingWindow.Charas = null;
            posingWindow.Mcdf = null;
            posingWindow.References = null;
            posingWindow.Scene = null;
            posingWindow.SceneLoad = null;
            posingWindow.SceneLoadPanel = null;
            posingWindow.SceneWindow = null;
            if (sceneWindow != null)
                windowSystem.RemoveWindow(sceneWindow);
            sceneWindow = null;
            posingWindow.FreeKeys = null;
            posingWindow.Cutscene = null;
            posingWindow.Reopen = null;
            StopIpc();
            StopOtherPlugins();
            StopActorRemoved();
            StopReferences();
            StopScene();
            if (cutsceneKeys != null)
                framework.Update -= cutsceneKeys.Tick;
            cutsceneKeys = null;
            if (freeKeys != null)
                framework.Update -= freeKeys.Tick;
            freeKeys = null;
            if (roster != null)
                framework.Update -= roster.Tick;
            roster?.Dispose();
            roster = null;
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
        windowSystem.Draw();
        references?.Draw();
    }

    /// <summary>The TerritoryType sheet's place name for the territory, or null (the load window's map line, looked up once per territory).</summary>
    private string? PlaceName(uint territory) =>
        data.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>().GetRowOrDefault(territory) is { } row && row.PlaceName.ValueNullable is { } place ? place.Name.ExtractText().Trim() : null;

    /// <summary>The game's version as its data files give it (the support info's line), or null.</summary>
    private string? GameVersion() => data.GameData.Repositories.TryGetValue("ffxiv", out var repository) ? repository.Version : null;

    private void OnCommand(string command, string args) => posingWindow.Toggle();
}
