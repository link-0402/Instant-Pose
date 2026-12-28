using System.Numerics;
using System.Runtime.CompilerServices;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Plugin.Services;
using InstantPose.Camera;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Posing.Contact;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>One bone's dot on the bone map as last drawn: the bone, its picture, its place on the screen, and whether it is a handle.</summary>
internal readonly record struct MapSpot(Bone Bone, string Section, Vector2 At, bool Handle);

/// <summary>
/// The posing window, laid out after Instant Edit's Bones window (<c>Ui/BonesWindow.cs</c>, <c>Ui/Timeline/BonesPanel.cs</c>
/// and <c>Ui/Timeline/BoneEditor.cs</c>): the GPose actor, undo and redo on top, then a wrapping row of the pose's actions (Reset, Mirror
/// pose, Natural joints, Hands, the freezes) and the overlay and selection row; the bone map (Brio's art, the body's pictures or the face's)
/// or the bone list with its search on the left; on the right the Gizmo and Pose file tabs: Gizmo shows the gizmo's choices, then the primary
/// bone's rotation ball and value fields, then Reach to; Pose file the pose file panel. The last action's report sits under both panes. A slot
/// picker poses a weapon, the prop or the ornament instead of the body. The Filter menu holds Brio's bone categories, the NSFW switch and the
/// saved presets. Since R1a the window shows bones and nothing else, and draws only while the main window (<see cref="MainWindow"/>, the list
/// and the picked row's details) is open; its open state is saved. It still owns the pick (<see cref="Pick"/>) and the panels and actions the
/// main window, the overlay, the Settings window and the Bridge read (the actor's sections are <see cref="ActorPanel"/>). It never changes
/// the pick, and its hotkeys run with it in front whatever is picked. Every edit goes through <see cref="PoseEditor"/>, as the overlay's and the Bridge tool's do.
/// </summary>
internal sealed class PosingWindow : ToolWindow
{
    private static readonly string[] GizmoNames = ["Move", "Rotate"];
    private static readonly string[] GizmoTips = ["Drag the arrows to move the bone. With IK, the chain follows.", "Drag a ring to rotate the bone."];
    private static readonly string[] AxesNames = ["Bone axes", "Actor axes"];
    private static readonly string[] AxesTips = ["Use the bone's own axes for the gizmo.", "Use the actor's axes for the gizmo."];
    private static readonly string[] BallAxesTips = ["The ball turns around the bone's own axes.", "The ball turns around the actor's axes."];
    private static readonly string[] OverlayNames = ["Off", "Selected", "All"];
    private static readonly string[] OverlayTips = ["Hide the dots and the gizmo.", "Show the gizmo and the selected bones' dots.", "Show the gizmo and every bone's dot."];
    private static readonly (string Label, OverlayAreas Area)[] OverlayAreaButtons =
        [("Body##overlay-body", OverlayAreas.Body), ("Face##overlay-face", OverlayAreas.Face), ("Hair##overlay-hair", OverlayAreas.Hair)];
    // The left pane's one strip: the map's body and face, then the bone list.
    private static readonly string[] BoneViewNames = ["Body", "Face", "Hair", "All bones"];
    private static readonly string[] MapPages = ["body", "face", "hair"];
    private static readonly string LockGlyph = FontAwesomeIcon.Lock.ToIconString();
    private static readonly string[] HandSideNames = ["Left", "Right", "Both"];
    private static readonly string[] HandShapeNames = [.. HandShapes.Order.Select(id => HandShapes.BuiltIn[id].Name)];
    // The right pane's tabs: the bone editor with Reach to, or the pose file panel (ImportShown).
    private static readonly string[] EditorViewNames = ["Gizmo", "Pose file"];
    private static readonly string[] PoseFileViewNames = ["Import", "Save"];
    // The pose file panel's Bones strip: the import's modes, then Selected, drawn as two strips side by side so the modes can be disabled alone.
    private static readonly string[] ImportPartNames = ["Whole", "Body", "Face"];
    private static readonly string[] ImportSelectedName = ["Selected"];
    private static readonly string[] ImportBoneNames = [.. ImportPartNames, .. ImportSelectedName];
    private static readonly string[] ImportBoneTips =
    [
        "Import every bone.", "Import the body: everything but the face and hair.", "Import the face, with the hair.",
        "Import only the selected bones. Each keeps its pose relative to an unselected parent.",
    ];
    private static readonly ImportOptions DefaultImport = new();

    private readonly ShortcutKeys keys;
    private readonly ITextureProvider textures;
    private readonly Configuration config;
    private readonly Action save;
    private readonly ReachPanel reach = new();
    private readonly LightPanel lights;
    // Escape that closed a popup or cleared the selection mustn't close the window too.
    private readonly EscapeGuard escape;
    // The ImGui frames this window and the main window last drew on, for the end of the frame (FrameEnd).
    private int drawnFrame = -1;
    private int mainDrawnFrame = -1;
    // The ImGui frames the main window last had the keyboard and the mouse was last over its camera section, for the undo keys (HandleKeys):
    // the windows draw in no fixed order, so this frame's or the last one's count.
    private int mainFocusedFrame = -2;
    private int cameraHoveredFrame = -2;
    // The ImGui frame a hotkey on Escape last ran its action, so no window closes on the same press (EscapeRanThisFrame).
    private int escapeRanFrame = -1;
    // A popup was open when this frame began (FrameStart).
    private bool popupAtStart;
    private string search = string.Empty;
    private bool ballHovered;

    // The ball or a field was taken and its gesture hasn't begun: it waits for a hand still on its way (PoseEditor.Landing).
    private bool ballTaken, fieldTaken;

    // The actor picker's entries, made again when the tracked actors or the list's names change.
    private int[] actorIndices = [];
    private nint[] actorAddresses = [];
    private string[] actorLabels = [];
    // The picker's own entries: the actors above less GPose Together members' (never posed here).
    private int[] pickIndices = [];
    private string[] pickLabels = [];
    private int actorNamesVersion = -1;
    // The Hide player names setting, which actors were players and which were GPose Together members' when the picker's labels were made.
    private (bool Hide, long Players, long Theirs) actorNamesHidden;

    // The shown tree, made again when the body's partials change.
    private Skeleton? treeModel;
    private PartialSkeleton?[] treeParts = [];
    private List<Bone> roots = [];
    private readonly Dictionary<Bone, List<Bone>> children = [];
    private readonly Dictionary<Bone, string> labels = [];
    private readonly List<Bone> hits = [];
    private string hitsFor = string.Empty;
    private (int Filter, bool OnlyMoved, int Moved, int Selection) treeFilter = (-1, false, 0, 0);

    // The left pane's page (Map or All bones), the map's (body, face or hair), and the map as last drawn, for the Bridge tool.
    private int page;
    private int mapPage;
    private readonly List<MapSpot> mapSpots = [];
    private readonly List<string> mapSections = [];
    // The body or face page as laid out, from the pane's corner: its pictures, and its dots with the dot each one's line goes to (-1 for none).
    // Kept until something it is made from changes.
    private readonly List<(string Key, string Resource, Vector2 At, Vector2 Size)> mapPictures = [];
    private readonly List<(MapSpot Spot, int Above)> mapLaid = [];
    private (Skeleton? Model, int Filter, int Page, string? Race, bool Front, Vector2 Size, float Scale) mapFor;
    private PartialSkeleton?[] mapParts = [];
    private Bone? mapMenuBone;
    // The Hair page's spoke angles, by each chain's first bone, kept per skeleton; and the skeleton and overflow the page was last centred for.
    private readonly ConditionalWeakTable<Skeleton, Dictionary<Bone, float?>> hairAngles = new();
    private (Skeleton? Model, bool X, bool Y) hairCentred;
    // The Hair page's chains, kept until the body's partials or the filter change, and their layout, until the pane or an angle does too (null: to lay out).
    private List<HairChain> hairChains = [];
    private (Skeleton? Model, int Filter) hairFor;
    private PartialSkeleton?[] hairParts = [];
    private HairScalpLayout? hairLayout;
    private (Vector2 Pane, float Scale) hairLaidFor;

    // The hand menu's choices: the hand (left, right, both), the shape, and Curl and Spread in percent.
    private int handSide = 2;
    private int handShape;
    private int handCurl;
    private int handSpread;

    // The Filter menu's preset name being typed and the preset picked.
    private string presetName = string.Empty;
    private int presetIndex;

    // The fields' values: the bone's while no field is taken, held while one is.
    private Vector3 fieldPosition;
    private Vector3 fieldEuler;
    private Vector3 fieldScale = Vector3.One;
    private readonly FieldRelease fieldRelease = new();

    // Why the last freeze button click was refused, or null.
    private string? freezeProblem;

    // The pose file panel: shown in the right pane (its Pose file tab), Import or Save shown, its dialogs, the file it last described and why the
    // last save, copy or stash was refused.
    private bool importShown;
    private int poseFileView;
    private readonly FileDialogManager dialogs = new();
    private PoseFile? fileShown;
    private string fileText = string.Empty;
    private string? exportProblem;
    // The importer presets' picked entry, the name being typed and why the last change was refused.
    private int importPresetIndex;
    private string importPresetName = string.Empty;
    private string? importPresetProblem;

    private string selectionText = string.Empty;
    private int selectionShown = -1;

    public PosingWindow(ShortcutKeys keys, ITextureProvider textures, IDataManager data, Configuration config, Action save)
        : base("Posing###instantpose-main", ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)
    {
        this.keys = keys;
        this.textures = textures;
        this.config = config;
        this.save = save;
        escape = new EscapeGuard(keys, () => EscapeRanThisFrame);
        ActorPresets = new PresetPanel(CloseOnEscape);
        World = new WorldPanel(textures, data, CloseOnEscape);
        Effects = new EffectsPanel(CloseOnEscape);
        Still = new StillPanel(config, save, CloseOnEscape);
        ShaderLights = new ShaderLightsPanel(CloseOnEscape);
        lights = new LightPanel(textures, CloseOnEscape, keys);
        ActorPanel = new ActorPanel(this);
        Size = new Vector2(640, 660);
        SizeCondition = ImGuiCond.FirstUseEver;
        IsOpen = config.ShowPosingWindow;
    }

    /// <summary>What the main window's details show: the kind of part picked in its list (R1a). The actor by default.</summary>
    public ScenePick Pick
    {
        get => pick;
        set
        {
            // A place gizmo belongs to the editor shown: another pick hides it.
            if (value != pick)
                Places.Clear();
            pick = value;
            bonesAt = null;
        }
    }

    private ScenePick pick = ScenePick.Actor;

    // The scene history's count of changes when a bone was last clicked or dragged in the game view; null once something is picked.
    private int? bonesAt;

    /// <summary>Whether what is picked has the scene's undo: a studio set's and a stage's lights don't, as their changes are no steps.</summary>
    public bool SceneUndoPicked => ScenePicks.SceneUndo(Pick) &&
                                   !(Pick == ScenePick.Light && Lights.Picked?.Id is { } id && Editor?.Session.Lights.Find(id) is { Unsaved: true });

    /// <summary>The main window (the list and the details), set with the plugin: while it is open the plugin is on.</summary>
    public SceneWindow? MainWindow { get; set; }

    /// <summary>The scene file window (a Save as's capture, a load's options and report), set with the plugin.</summary>
    public SceneFileWindow? SceneFileWindow { get; set; }

    /// <summary>The actor presets window, set with the plugin.</summary>
    public PresetsWindow? PresetsWindow { get; set; }

    /// <summary>The Animation window, set with the plugin.</summary>
    public AnimationWindow? AnimationWindow { get; set; }

    /// <summary>The Appearance window, set with the plugin.</summary>
    public AppearanceWindow? AppearanceWindow { get; set; }

    /// <summary>The Slappy window, set with the plugin.</summary>
    public SlappyWindow? SlappyWindow { get; set; }

    /// <summary>The GPose Together window, set with the plugin.</summary>
    public TogetherWindow? TogetherWindow { get; set; }

    /// <summary>Whether the main window is open: "the plugin is on" for the overlay, the reopen button, the roster, the library and the Bridge.</summary>
    public bool MainOpen => MainWindow?.IsOpen == true;

    /// <summary>The camera's editor, which the main window's details draw.</summary>
    internal CameraPanel Camera { get; } = new();

    /// <summary>The world's editor, which the main window's details draw.</summary>
    internal WorldPanel World { get; }

    /// <summary>The native Pre-UI post-processing effects editor, separate from the World panel.</summary>
    internal EffectsPanel Effects { get; }

    /// <summary>The high-quality still's controls, above the effects, and its Settings block.</summary>
    internal StillPanel Still { get; }

    /// <summary>The shader PBR lights' editor, which the main window's details draw while the Lights group's Shader lights row is picked.</summary>
    internal ShaderLightsPanel ShaderLights { get; }

    /// <summary>The actor presets, which the actor presets window draws.</summary>
    internal PresetPanel ActorPresets { get; }

    /// <summary>The posed actor's sections, which the main window's details draw while an actor is picked.</summary>
    internal ActorPanel ActorPanel { get; }

    /// <summary>The posing core's editor, once it has started.</summary>
    public PoseEditor? Editor { get; set; }

    /// <summary>The pose file panel's import and export, once the posing core has started.</summary>
    public ImportPreview? Import { get; set; }

    /// <summary>The export details window (Brio's metadata), which the pose file panel opens.</summary>
    public ExportDetailsWindow? Details { get; set; }

    /// <summary>The pose library, which the pose file panel opens.</summary>
    public PoseBrowserWindow? Library { get; set; }

    /// <summary>The pose autosave, set in the Settings window, once the posing core has started.</summary>
    public PoseAutoSaver? AutoSaver { get; set; }

    /// <summary>The prop editor and catalog, once the posing core has started.</summary>
    public PropPanel? Props { get; set; }

    /// <summary>The actor list's actions and the GPose target sync, once the posing core has started.</summary>
    public ActorRoster? Roster { get; set; }

    /// <summary>The free camera's keys and settings, once the posing core has started.</summary>
    public FreeCameraKeys? FreeKeys { get; set; }

    /// <summary>The cutscene camera's file, base, play and stop, and its keys, once the posing core has started.</summary>
    public CutsceneKeys? Cutscene { get; set; }

    /// <summary>The .chara file actions (the Appearance window's File tab, Save scene and the Bridge), once the posing core has started.</summary>
    public CharaFileActions? Charas { get; set; }

    /// <summary>
    /// The MCDF file actions (the Appearance window's File tab, the Bridge, and the folder the scene loader's Pick file... opens in); null until
    /// the posing core starts.
    /// </summary>
    public McdfFileActions? Mcdf { get; set; }

    /// <summary>The scene Save and Save as (the main window's Scene menu, the scene file window); null until the posing core starts.</summary>
    public SceneSaver? Scene { get; set; }

    /// <summary>The scene loader (P8.3a; its window is P8.3b); null until the posing core starts.</summary>
    public SceneLoading? SceneLoad { get; set; }

    /// <summary>The scene Load (the main window's Scene menu, the scene file window); null until the posing core starts.</summary>
    public SceneLoadPanel? SceneLoadPanel { get; set; }

    /// <summary>The reference images, which the main window's header button opens; null until the posing core starts.</summary>
    public ReferenceImageWindows? References { get; set; }

    /// <summary>Pose from picture (the "From picture" sources and the Settings block); null until the posing core starts.</summary>
    public ImagePose.ImagePoseService? ImagePose { get; set; }

    /// <summary>Instant Pose's own IPC (P8.6), whose switch the Settings window shows; null until the posing core starts.</summary>
    public PoseIpc? Ipc { get; set; }

    /// <summary>The other plugins (P8.7a): the Allow switches and status lines on the Settings window, and the Brio and Ktisis banner; null until the posing core starts.</summary>
    public OtherPlugins? OtherPlugins { get; set; }

    /// <summary>The button that opens the main window again in GPose (P9.2), whose switch the Settings window shows; null until the posing core starts.</summary>
    public ReopenButton? Reopen { get; set; }

    /// <summary>Whether a Bridge test holds the settings, so no change to them is saved (<see cref="SettingsHold{T}"/>).</summary>
    public Func<bool>? SettingsHeld { get; init; }

    /// <summary>Opens the main window and the scene file window, where a scene opened from the library shows its load options.</summary>
    public void ShowScene()
    {
        if (MainWindow != null)
            MainWindow.IsOpen = true;
        SceneFileWindow?.Show();
    }

    /// <summary>
    /// Opens the main window and this one with the pose file panel's Import view shown, its Apply and Cancel with it (the library, the
    /// Bridge tool). The pick stays, so a pose tried from the library leaves the main window's details as they are.
    /// </summary>
    public void ShowImport()
    {
        if (MainWindow != null)
            MainWindow.IsOpen = true;
        IsOpen = true;
        importShown = true;
        poseFileView = 0;
    }

    /// <summary>Shows the pose library, or hides it while it shows (the main window's Library).</summary>
    internal void ToggleLibrary()
    {
        if (Library is { IsOpen: true })
            Library.IsOpen = false;
        else
            Library?.ShowPoses();
    }

    /// <summary>Whether the right pane shows the pose file panel (its Pose file tab). Going back to Gizmo keeps an open preview as one undo step.</summary>
    public bool ImportShown
    {
        get => importShown;
        set
        {
            if (!value && importShown)
                Import?.Close();
            importShown = value;
        }
    }

    /// <summary>Why the posing core didn't start, if it didn't.</summary>
    public string? StartError { get; set; }

    /// <summary>Whether a light or the world lights are picked, so the overlay draws the lights rather than the bones.</summary>
    public bool LightsShown => ScenePicks.LightsShown(Pick);

    /// <summary>The lights' editor, whose pick the overlay's lights follow and set.</summary>
    public LightPanel Lights => lights;

    /// <summary>The place gizmo every editor's fields share: which field's place the overlay shows to move (and turn) on the game screen.</summary>
    public PlaceGizmos Places { get; } = new();

    /// <summary>Whether the left pane shows the bone map rather than the bone list.</summary>
    public bool MapView { get => page == 0; set => page = value ? 0 : 1; }

    /// <summary>The map's page: <c>body</c>, <c>face</c> or <c>hair</c> (the hair's chains).</summary>
    public string MapPage
    {
        get => MapPages[mapPage];
        set => mapPage = Array.IndexOf(MapPages, value) is >= 0 and var index ? index : throw new ArgumentException($"Unknown map page '{value}'.");
    }

    /// <summary>The map's dots as last drawn.</summary>
    public IReadOnlyList<MapSpot> MapSpots => mapSpots;

    /// <summary>The pictures the map placed when last drawn, by key.</summary>
    public IReadOnlyList<string> MapSections => mapSections;

    /// <summary>The ImGui frame the map was last drawn in, -1 before the first.</summary>
    public int MapDrawnFrame { get; private set; } = -1;

    /// <summary>How near a map dot the mouse must be to take it, in pixels.</summary>
    public static float MapReach => 14 * Theme.Current.Metrics.Scale;

    /// <summary>Drawn only while the main window is open and the posing core runs; the main window shows Loading… and the start error.</summary>
    public override bool DrawConditions() => MainOpen && Editor != null;

    public override void OnOpen() => Remember(true);

    /// <summary>
    /// Closing this window alone ends its bone gestures (a field, the ball) and an import's preview, the pose kept as one undo step; the editor
    /// goes on watching while the main window is open. Dalamud doesn't call this when only the main window closes (<see cref="MainClosed"/>).
    /// </summary>
    public override void OnClose()
    {
        Editor?.FieldEnd();
        Editor?.BallEnd();
        Import?.Close();
        Remember(false);
    }

    private void Remember(bool open)
    {
        if (config.ShowPosingWindow == open)
            return;
        config.ShowPosingWindow = open;
        save();
    }

    /// <summary>
    /// The main window closed, which turns the plugin off: every gesture ends (a field, the actor's model, a face slider, the ball, and a gizmo
    /// drag the overlay stops drawing, as Instant Edit's EndGizmo ends one), so does Place on body's pick, an import's preview ends with the
    /// pose kept as one undo step, and the editor stops watching.
    /// </summary>
    public void MainClosed()
    {
        Editor?.FieldEnd();
        Editor?.ModelEnd();
        Editor?.ExpressionEnd();
        Editor?.BallEnd();
        Editor?.GizmoEnd();
        Editor?.CancelPlace();
        Import?.Close();
        Editor?.Release();
    }

    /// <summary>
    /// After a bone's click in the game view (a dot, the gizmo): this window takes the keyboard back while it is open, else the main window
    /// does. The pick stays: only a row in the list, or a light in the game view, changes it.
    /// </summary>
    internal void BringBonesToFront()
    {
        bonesAt = Editor?.Session.SceneHistory.Edits;
        if (IsOpen)
            BringToFront();
        else
            MainWindow?.BringToFront();
    }

    /// <summary>
    /// Before any window draws: whether a popup is open as the frame begins. A press that closes it later in the frame, in any window and
    /// however it closes, then runs no hotkey too (<see cref="PopupBlocks"/>).
    /// </summary>
    public void FrameStart() => popupAtStart = ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopupId | ImGuiPopupFlags.AnyPopupLevel);

    /// <summary>Whether a popup keeps the hotkeys from running this frame (<see cref="EscapeRule.PopupBlocks"/>).</summary>
    private bool PopupBlocks() =>
        EscapeRule.PopupBlocks(popupAtStart, ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopupId | ImGuiPopupFlags.AnyPopupLevel));

    /// <summary>
    /// Whether Escape's action is still to run this frame from <see cref="FrameEnd"/> (<see cref="EscapeRule.StillToRun"/>): the scene file
    /// and actor presets windows, drawn before it, mustn't close on that press. False with the main window closed, so they close on Escape then.
    /// </summary>
    internal bool EscapeStillToRun()
    {
        var frame = ImGui.GetFrameCount();
        return Editor is { } editor && EscapeRule.StillToRun(mainDrawnFrame == frame, drawnFrame == frame, EscapeRunsHotkey(editor, false));
    }

    /// <summary>The main window drew this frame: the end of the frame runs (<see cref="FrameEnd"/>).</summary>
    internal void MainDrawn() => mainDrawnFrame = ImGui.GetFrameCount();

    /// <summary>The main window has the keyboard this frame: the undo keys listen (<see cref="Hotkeys.Runs"/>).</summary>
    internal void MainFocused() => mainFocusedFrame = ImGui.GetFrameCount();

    /// <summary>The mouse is over the camera's section this frame: the pose's undo keys undo the camera (<see cref="Hotkeys.Route"/>).</summary>
    internal void CameraHovered() => cameraHoveredFrame = ImGui.GetFrameCount();

    /// <summary>Whether something may be dragged or typed into now (the game view's handles hold the mouse button), so the scene's change isn't done.</summary>
    internal static bool SceneBusy => ImGui.IsAnyItemActive() || ImGui.IsMouseDown(ImGuiMouseButton.Left) || ImGui.IsMouseDown(ImGuiMouseButton.Right) ||
                                      ImGui.IsMouseDown(ImGuiMouseButton.Middle);

    /// <summary>
    /// Once a frame after every window drew, on frames the main window drew: a field let go with none taken since (a Tab takes the next box,
    /// this frame or the next) ends its gesture, whichever window drew it, and the actor's sections end theirs (<see cref="ActorPanel.EndUntaken"/>).
    /// While this window didn't draw (it is closed), the hotkeys run here: the undo keys with the main window or the game in front, the
    /// others with the game in front only while an actor is picked (<see cref="Hotkeys.Runs"/>).
    /// </summary>
    public void FrameEnd()
    {
        var frame = ImGui.GetFrameCount();
        // Either window drew: a field let go in this one still ends while the main window is collapsed.
        if (mainDrawnFrame != frame && drawnFrame != frame)
            return;
        if (fieldRelease.Ends(frame))
            Editor?.FieldEnd();
        ActorPanel.EndUntaken(Editor);
        if (drawnFrame != frame && Editor is { } editor)
            HandleKeys(editor, false);
    }

    /// <summary>
    /// Whether Escape runs the action bound to it now (clearing the selection), by the hotkeys' own rule (<see cref="HotkeysListen"/>): with
    /// this window in front (<paramref name="focused"/>; another window's focus doesn't count) whatever is picked, or with the game in front
    /// while an actor is picked. Then it mustn't close the window being drawn too.
    /// </summary>
    internal bool EscapeRunsHotkey(PoseEditor editor, bool focused) =>
        Lights.Placing && !ShortcutKeys.GameTyping() ||
        HotkeysListen(editor, focused) && !PopupBlocks() &&
        !ImGui.IsAnyItemActive() && Hotkeys.EscapeFires(editor.HotkeyTable, editor.Selection.Count > 0);

    /// <summary>
    /// Whether a hotkey on Escape ran its action this frame (<see cref="HandleKeys"/>, from this window's draw or <see cref="FrameEnd"/>): every
    /// window's Escape guard counts it, so one press never both runs the action and closes a window, whatever the draw order. So does the Escape
    /// that stopped a still, until it is let go.
    /// </summary>
    internal bool EscapeRanThisFrame => escapeRanFrame == ImGui.GetFrameCount() || Editor?.Session.Still.EscapeHeld == true;

    /// <summary>With the window being drawn in front and nothing taking text, a flying free camera's keys still move it, and the cutscene's keys still run.</summary>
    internal void ShareKeyboard()
    {
        if (!ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows) || ImGui.GetIO().WantTextInput || ImGui.IsAnyItemActive())
            return;
        FreeKeys?.WindowHasKeyboard();
        Cutscene?.WindowHasKeyboard();
    }

    protected override void DrawContent()
    {
        DrawWindow();
        dialogs.Draw();
    }

    private void DrawWindow()
    {
        if (Editor is not { } editor)
            return;
        drawnFrame = ImGui.GetFrameCount();
        // Escape closes the open popup (with the window in front), and on the actor's pose runs the action bound to it (clearing the
        // selection) when that fires, with the window or the game in front (HotkeysListen): it mustn't close the window as well, nor reach
        // the game (GPose would end), on any frame it stays held after it did one of those. Place on body's pick takes Escape too, to cancel it.
        var focused = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
        RespectCloseHotkey = escape.Respect(focused && ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopupId | ImGuiPopupFlags.AnyPopupLevel) ||
                                            EscapeRunsHotkey(editor, focused) || editor.Placing && !ShortcutKeys.GameTyping());
        ShareKeyboard();
        Subtitle = editor.Actor is { } actor ? Roster?.Row(actor.ObjectIndex)?.Shown : null;
        DrawPose(editor);
    }

    private void DrawPose(PoseEditor editor)
    {
        editor.Refresh();
        // With this window in front the hotkeys run whatever is picked; with the game in front the bone keys only while an actor is (Hotkeys.Runs).
        HandleKeys(editor, ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows));
        if (!editor.Session.GPose.IsGPosing)
        {
            Ui.EmptyState(FontAwesomeIcon.Camera, "Not in GPose", "Enter GPose to pose an actor.");
            return;
        }
        if (editor.Actor is not { } actor)
        {
            Ui.EmptyState(FontAwesomeIcon.User, "No actors", "No GPose actors found yet.");
            return;
        }
        DrawTop(editor, actor);
        DrawTools(editor);
        ImGui.Spacing();

        // The editor takes a bit over a third, never narrower than the gizmo's row; the map or the list the rest. The last action's report sits
        // under both, on one line.
        var scale = Theme.Current.Metrics.Scale;
        var available = ImGui.GetContentRegionAvail();
        var style = ImGui.GetStyle();
        var gizmoRow = style.ScrollbarSize;
        foreach (var name in AxesNames)
            gizmoRow += ImGui.CalcTextSize(name).X + style.FramePadding.X * 2;
        var panelWidth = MathF.Max(Math.Clamp(available.X * .42f, 280 * scale, 360 * scale), gizmoRow);
        var listWidth = MathF.Max(160 * scale, available.X - panelWidth - style.ItemSpacing.X);
        var status = editor.Status;
        var reserve = status != null ? ImGui.GetTextLineHeightWithSpacing() : 0;
        if (ImGui.BeginChild("bones", new Vector2(listWidth, -reserve), true, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            // The map is the body's: another slot shows its bone list.
            if (editor.Slot != SkeletonSlot.Body)
                DrawList(editor);
            else
            {
                var view = page == 1 ? MapPages.Length : mapPage;
                if (Ui.TabStrip("bone-view", BoneViewNames, ref view))
                {
                    page = view == MapPages.Length ? 1 : 0;
                    if (view < MapPages.Length)
                        mapPage = view;
                }
                if (page == 0 && mapPage != 2)
                    DrawFrontView();
                if (page == 0 && mapPage == 2)
                    DrawHair(editor, actor);
                else if (page == 0)
                    DrawMap(editor, actor);
                else
                    DrawList(editor);
            }
        }
        ImGui.EndChild();
        ImGui.SameLine();
        // The right pane: the Gizmo and Pose file tabs, kept in view, over the bone editor and Reach to or the pose file panel.
        ImGui.BeginGroup();
        var editorView = importShown ? 1 : 0;
        using (Ui.Disabled(Import == null))
            if (Ui.TabStrip("editor-view", EditorViewNames, ref editorView))
                ImportShown = editorView == 1;
        // The wheel turns the ball; it mustn't scroll the panel too.
        if (ImGui.BeginChild("editor", new Vector2(0, -reserve), false, ballHovered || RotationBall.Dragging ? ImGuiWindowFlags.NoScrollWithMouse : ImGuiWindowFlags.None))
        {
            if (importShown && Import is { } import)
            {
                ballHovered = false;
                DrawImport(editor, import);
            }
            else
            {
                DrawEditor(editor);
                ImGui.Spacing();
                reach.Draw(editor);
            }
        }
        ImGui.EndChild();
        ImGui.EndGroup();
        if (status != null)
            StatusLine(status);
    }

    // ---- Top rows ----

    /// <summary>
    /// The top rows: the actor and slot pickers with undo and redo, then the pose's actions (the Reset menu, Mirror pose, Natural joints, the
    /// Hands and Ground menus and the freezes), wrapping onto another row when the window is narrow.
    /// </summary>
    private void DrawTop(PoseEditor editor, ActorPose actor)
    {
        var scale = Theme.Current.Metrics.Scale;
        var style = ImGui.GetStyle();
        var slotWidth = 110 * scale;
        var undoRedo = 2 * (ImGui.GetFrameHeight() + style.ItemSpacing.X);
        DrawActorPicker(editor, actor, Math.Clamp(ImGui.GetContentRegionAvail().X - slotWidth - undoRedo - style.ItemSpacing.X, 120 * scale, 220 * scale));

        ImGui.SameLine();
        var slots = editor.OfferedSlots;
        var slotIndex = Array.IndexOf(slots, editor.Slot);
        ImGui.SetNextItemWidth(slotWidth);
        using (Ui.Disabled(editor.Session.Gestures.Active != null || slots.Length < 2))
            if (Ui.Combo("##slot", ref slotIndex, [.. slots.Select(SlotChoice.Label)]) && (uint)slotIndex < (uint)slots.Length)
                editor.SelectSlot(slots[slotIndex]);
        Ui.Tooltip("Pose the body, or a weapon, prop or ornament the actor has out.");

        ImGui.SameLine();
        if (Ui.IconButton("undo", FontAwesomeIcon.Undo, $"Undo ({KeyText(editor, HotkeyAction.Undo)})", editor.CanChange && editor.UndoCount > 0))
            editor.Undo();
        ImGui.SameLine();
        if (Ui.IconButton("redo", FontAwesomeIcon.Redo, $"Redo ({KeyText(editor, HotkeyAction.Redo)} or {KeyText(editor, HotkeyAction.RedoAlternate)})",
                editor.CanChange && editor.RedoCount > 0))
            editor.Redo();

        if (UiHelpers.MenuButton("Reset##reset-open", editor.CanChange))
            ImGui.OpenPopup("reset-menu");
        DrawResetMenu(editor);
        UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth("Mirror pose"));
        using (Ui.Disabled(!editor.CanChange))
            if (ImGui.Button("Mirror pose##mirror-pose"))
                editor.MirrorPose();
        Ui.Tooltip("Swap left and right. The face and hair keep their edits.");
        UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth("Natural joints"));
        using (Ui.Disabled(!editor.CanChange))
            if (ImGui.Button("Natural joints##natural-joints"))
                editor.NaturalJoints();
        Ui.Tooltip("Straighten joints bent past a natural range. Uses the selected bones, or the body minus hands.");
        DrawHints(editor);
        UiHelpers.SameLineIfFits(UiHelpers.MenuButtonWidth("Hands"));
        if (UiHelpers.MenuButton("Hands##hands-open", editor.CanChange))
            ImGui.OpenPopup("hand-menu");
        DrawHandMenu(editor);
        GroundMenu.Draw(editor, CloseOnEscape);
        DrawFreezes(editor);
    }

    /// <summary>
    /// The freeze buttons, on the actions row: Freeze actor is GPose's own Pause on the chosen actor (Shift+click: every actor), Freeze physics
    /// stops hair and cloth physics on everyone (<see cref="PhysicsFreeze"/>). A refusal shows under the row.
    /// </summary>
    private void DrawFreezes(PoseEditor editor)
    {
        UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth("Freeze actor"));
        var frozen = editor.MotionFrozen;
        if (Ui.ToggleButton("Freeze actor##freeze-motion", ref frozen))
        {
            var message = editor.FreezeMotion(keys.Shift);
            freezeProblem = editor.MotionFrozen == frozen || keys.Shift ? null : message;
        }
        Ui.Tooltip(editor.MotionFrozen
            ? "The actor's animation is paused, as with GPose's own Pause. Click to play it. Shift+click for every actor."
            : "Pause the actor's animation, as with GPose's own Pause, for a still pose. Shift+click for every actor.");
        var physics = editor.Session.Physics;
        UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth("Freeze physics"));
        var still = physics.State is FreezeState.On or FreezeState.FrozenByOther;
        if (Ui.ToggleButton("Freeze physics##freeze-physics", ref still, physics.State is FreezeState.On or FreezeState.Off))
        {
            var message = still ? physics.Enable(editor.Session.GPose.IsGPosing) : physics.Disable("turned off in the window");
            freezeProblem = (physics.State == FreezeState.On) == still ? null : message;
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(physics.State switch
            {
                FreezeState.On => "Hair and cloth physics are stopped for every actor. Click to let them move again.",
                FreezeState.FrozenByOther => "Another plugin stopped hair and cloth physics. Turn it off there.",
                FreezeState.Unavailable => $"Physics can't be frozen: {physics.Detail}.",
                _ => "Stop hair and cloth physics for every actor, so they hold their pose.",
            });
        if (freezeProblem != null)
            Ui.Banner("freeze-problem", Severity.Warning, freezeProblem);
    }

    /// <summary>
    /// The Hints button on the actions row (<see cref="PoseHints"/>): plain with nothing past a range, else amber (red when any hint is Bad) with the
    /// count, its tooltip naming the worst. A click opens the list.
    /// </summary>
    private void DrawHints(PoseEditor editor)
    {
        var hints = editor.Hints;
        var label = hints.Count > 0 ? $"Hints {hints.Count}##hints-open" : "Hints##hints-open";
        UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth(label));
        bool clicked;
        if (hints.Count > 0)
        {
            var colour = HintColour(hints[0].Severity);
            using (Style.Override().Colour(ImGuiCol.Button, colour with { W = .45f }).Colour(ImGuiCol.ButtonHovered, colour with { W = .65f })
                       .Colour(ImGuiCol.ButtonActive, colour with { W = .85f }))
                clicked = ImGui.Button(label);
        }
        else
            clicked = ImGui.Button(label);
        Ui.Tooltip(hints.Count > 0 ? $"{PoseHints.Describe(hints[0])}." : "No bone is past a natural range.");
        if (clicked)
            ImGui.OpenPopup("hints-menu");
        DrawHintsMenu(editor);
    }

    /// <summary>A hint's colour: the theme's warning colour, or its error colour for a Bad one.</summary>
    internal static Vector4 HintColour(HintSeverity severity) => severity == HintSeverity.Bad ? Theme.Current.Palette.Error : Theme.Current.Palette.Warning;

    /// <summary>The Hints list, worst first: per hint what is past and by how much, with Select, Fix and Ignore; then Fix all.</summary>
    private void DrawHintsMenu(PoseEditor editor)
    {
        if (!ImGui.BeginPopup("hints-menu"))
            return;
        CloseOnEscape();
        var hints = editor.Hints;
        if (hints.Count == 0)
            Ui.Hint("Every bone is inside a natural range.");
        PoseHint? select = null, fix = null, ignore = null;
        if (hints.Count > 0 && ImGui.BeginTable("hints", 4, ImGuiTableFlags.SizingFixedFit))
        {
            for (var i = 0; i < hints.Count; i++)
            {
                var hint = hints[i];
                ImGui.PushID(i);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                using (Style.Override().Colour(ImGuiCol.Text, HintColour(hint.Severity)))
                    ImGui.TextUnformatted(PoseHints.Describe(hint));
                ImGui.TableNextColumn();
                if (ImGui.Button("Select"))
                    select = hint;
                Ui.Tooltip(hint.Axis switch { HintAxis.HeadTilt => "Select the neck and head.", HintAxis.Inside => "Select this hand.", _ => "Select this bone." });
                ImGui.TableNextColumn();
                var refused = editor.FixRefusal(hint);
                using (Ui.Disabled(!editor.CanChange || refused != null))
                    if (ImGui.Button("Fix"))
                        fix = hint;
                Ui.Tooltip(refused ?? (hint.Axis == HintAxis.Inside ? "Put the palm on the nearest body surface, as Place on body does." : "Bring this bone back inside its range."));
                ImGui.TableNextColumn();
                if (ImGui.Button("Ignore"))
                    ignore = hint;
                Ui.Tooltip("Stop flagging this on this actor until you leave GPose.");
                ImGui.PopID();
            }
            ImGui.EndTable();
        }
        if (hints.Count > 0)
        {
            ImGui.Separator();
            using (Ui.Disabled(!editor.CanChange))
                if (ImGui.Button("Fix all##hints-fix-all"))
                    editor.FixAllHints();
            Ui.Tooltip("Bring every listed bone back inside its range. Locked bones keep their pose. A hand inside a body is left as it is: use its own Fix.");
        }
        if (select is { } picked)
            editor.SelectHint(picked);
        if (fix is { } fixing)
            editor.FixHint(fixing);
        if (ignore is { } ignoring)
            editor.IgnoreHint(ignoring);
        ImGui.EndPopup();
    }

    /// <summary>The Reset menu: the selected bones (to the game's pose or the rest pose), the face, the body or everything.</summary>
    private void DrawResetMenu(PoseEditor editor)
    {
        if (!ImGui.BeginPopup("reset-menu"))
            return;
        CloseOnEscape();
        var selected = editor.Selection.Count > 0;
        if (ImGui.MenuItem("Selected bones", false, selected))
            editor.ResetBones();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(selected ? "Remove your edits from the selected bones." : "Select bones first.");
        if (ImGui.MenuItem("Selected bones to rest pose", false, selected && editor.CanResetToReference))
            editor.ResetToReference();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(selected ? "Set the selected bones to the skeleton's rest pose." : "Select bones first.");
        ImGui.Separator();
        if (ImGui.MenuItem("Face"))
            editor.ResetFace();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Resets the head and hair too.");
        if (ImGui.MenuItem("Body"))
            editor.ResetBody();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("The face and hair keep their edits.");
        if (ImGui.MenuItem("Everything"))
            editor.ResetAll();
        ImGui.EndPopup();
    }

    /// <summary>The actor picker: the tracked GPose actors by name and index.</summary>
    private void DrawActorPicker(PoseEditor editor, ActorPose actor, float width)
    {
        var session = editor.Session;
        var actors = session.Tracker.Actors;
        var names = session.Names;
        var players = 0L;
        var theirs = 0L;
        for (var i = 0; i < actors.Count; i++)
        {
            if (actors[i].IsPlayer)
                players |= 1L << (i & 63);
            if (editor.Theirs(actors[i].ObjectIndex))
                theirs |= 1L << (i & 63);
        }
        var hidden = (session.HidePlayerNames, players, theirs);
        if (!SameActors(actors) || actorNamesVersion != names.Version || actorNamesHidden != hidden)
        {
            actorIndices = actors.Select(a => a.ObjectIndex).ToArray();
            actorAddresses = actors.Select(a => a.Address).ToArray();
            actorLabels = actors.Select(session.PickerLabel).ToArray();
            var ours = Enumerable.Range(0, actorIndices.Length).Where(i => !editor.Theirs(actorIndices[i])).ToArray();
            pickIndices = ours.Select(i => actorIndices[i]).ToArray();
            pickLabels = ours.Select(i => actorLabels[i]).ToArray();
            actorNamesVersion = names.Version;
            actorNamesHidden = hidden;
        }
        var index = Array.IndexOf(pickIndices, actor.ObjectIndex);
        ImGui.SetNextItemWidth(width);
        var busy = editor.Editing && !editor.Settling;
        using (Ui.Disabled(busy))
            if (Ui.Combo("##actor", ref index, pickLabels) && (uint)index < (uint)pickIndices.Length)
                editor.PickActor(pickIndices[index]);
        if (busy)
            Ui.Tooltip("Finish the current edit first.");
    }

    /// <summary>
    /// Instant Edit's hand shape panel (<c>Ui/Timeline/HandShapePanel.cs</c>), cut to what a still pose needs: the hand, the shape, Curl
    /// and Spread, and Apply, which sets the fingers as one undo step.
    /// </summary>
    private void DrawHandMenu(PoseEditor editor)
    {
        if (!ImGui.BeginPopup("hand-menu"))
            return;
        CloseOnEscape();
        var scale = Theme.Current.Metrics.Scale;
        Ui.Label("Hand");
        Ui.TabStrip("hand-side", HandSideNames, ref handSide);
        Ui.Label("Shape");
        ImGui.SetNextItemWidth(180 * scale);
        Ui.Combo("##hand-shape", ref handShape, HandShapeNames);
        Ui.Label("Curl", "Bend the fingers in or out. Ctrl+click to type a value.");
        ImGui.SetNextItemWidth(180 * scale);
        ImGui.SliderInt("##hand-curl", ref handCurl, -100, 100, "%d%%");
        Ui.Label("Spread", "Spread the fingers apart or together. Ctrl+click to type a value.");
        ImGui.SetNextItemWidth(180 * scale);
        ImGui.SliderInt("##hand-spread", ref handSpread, (int)(HandShapes.MinSpread * 100), 100, "%d%%");
        if (ImGui.Button("Apply##hand-apply"))
            editor.ApplyHandShape(handSide switch { 0 => MotionSide.Left, 1 => MotionSide.Right, _ => null },
                new HandShape(HandShapes.Order[handShape], Math.Clamp(handCurl, -100, 100) / 100f, Math.Clamp(handSpread, -100, 100) / 100f));
        Ui.Tooltip("Locked finger bones keep their pose.");
        ImGui.EndPopup();
    }

    /// <summary>
    /// The overlay and selection row: the overlay mode and its Body, Face and Hair areas, the Select and Filter menus, Only moved and the
    /// selection's count; it wraps when narrow.
    /// </summary>
    private void DrawTools(PoseEditor editor)
    {
        var overlay = (int)editor.OverlayMode;
        Ui.Hint("Overlay");
        Ui.Tooltip("The dots and gizmo drawn on the actor.");
        ImGui.SameLine();
        var overlayStart = ImGui.GetCursorScreenPos();
        if (Ui.TabStrip("overlay", OverlayNames, ref overlay))
            editor.OverlayMode = (BoneOverlayMode)overlay;
        UiHelpers.SegmentTips(overlayStart, OverlayNames, OverlayTips);
        foreach (var (label, area) in OverlayAreaButtons)
        {
            UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth(label));
            var on = (editor.OverlayAreas & area) != 0;
            if (Ui.ToggleButton(label, ref on, editor.OverlayMode != BoneOverlayMode.Off))
                editor.OverlayAreas = on ? editor.OverlayAreas | area : editor.OverlayAreas & ~area;
            Ui.Tooltip("Areas whose bones get a dot on the actor. Selected bones always keep theirs.");
        }

        UiHelpers.SameLineIfFits(UiHelpers.MenuButtonWidth("Select"));
        if (UiHelpers.MenuButton("Select##select-open"))
            ImGui.OpenPopup("select-menu");
        if (ImGui.BeginPopup("select-menu"))
        {
            CloseOnEscape();
            var add = keys.Ctrl;
            var primary = editor.PrimaryBone;
            if (ImGui.MenuItem(add ? "Add siblings" : "Siblings", false, primary != null))
                editor.SelectSiblings(primary!, add);
            if (ImGui.MenuItem(add ? "Add child bones" : "Child bones", false, primary != null))
                editor.SelectDescendants(primary!, add);
            // Instant Edit's groups, each only when the body has a shown bone of it.
            var groups = editor.Groups();
            if (groups.Count > 0)
                ImGui.Separator();
            foreach (var (group, members) in groups)
                if (ImGui.MenuItem(group.Name))
                    editor.SelectGroup(members, add);
            ImGui.Separator();
            if (ImGui.MenuItem("Clear selection", false, editor.Selection.Count > 0))
                editor.ClearSelection();
            Ui.Hint("Hold Ctrl to add to the selection.");
            ImGui.EndPopup();
        }
        UiHelpers.SameLineIfFits(UiHelpers.MenuButtonWidth("Filter"));
        if (UiHelpers.MenuButton("Filter##filter-open"))
            ImGui.OpenPopup("filter-menu");
        Ui.Tooltip("Bone categories shown in the list and on the actor.");
        DrawFilterMenu(editor);
        var style = ImGui.GetStyle();
        UiHelpers.SameLineIfFits(ImGui.GetFrameHeight() + style.ItemInnerSpacing.X + ImGui.CalcTextSize("Only moved").X);
        var onlyMoved = editor.OnlyMoved;
        if (Ui.Checkbox("Only moved##only-moved", ref onlyMoved))
            editor.OnlyMoved = onlyMoved;
        Ui.Tooltip("Show only the bones you moved, and the selected ones.");
        if (editor.Selection.Count != selectionShown)
        {
            selectionShown = editor.Selection.Count;
            selectionText = selectionShown switch
            {
                0 => "No bone selected",
                1 => "1 bone selected",
                _ => $"{selectionShown} bones selected",
            };
        }
        UiHelpers.SameLineIfFits(ImGui.CalcTextSize(selectionText).X + style.ItemSpacing.X + ImGui.GetFontSize());
        Ui.Hint(selectionText);
        Ui.HelpTip("Click a bone to select it. Ctrl+click adds or removes it, Shift+click adds its child bones.");
    }

    // ---- Row helpers ----

    /// <summary>The last action's report on one line, cut with an ellipsis when it doesn't fit (the whole of it on hover).</summary>
    private static void StatusLine(string text)
    {
        var available = ImGui.GetContentRegionAvail().X;
        if (ImGui.CalcTextSize(text).X <= available)
        {
            Ui.Hint(text);
            return;
        }
        var cut = text.Length;
        while (cut > 0 && ImGui.CalcTextSize(text[..cut] + "…").X > available)
            cut--;
        Ui.Hint(text[..cut] + "…");
        Ui.Tooltip(text);
    }

    // ---- Bone list ----

    /// <summary>
    /// Brio's category filter, as its <c>PosingEditorCommon.DrawBoneFilterEditor</c> draws it: all, none, each group with a box for its
    /// filters (a right click shows only that one); then Ktisis's NSFW switch and its named presets (save, apply, delete).
    /// </summary>
    private void DrawFilterMenu(PoseEditor editor)
    {
        if (!ImGui.BeginPopup("filter-menu"))
            return;
        CloseOnEscape();
        var filter = editor.Filter;
        if (Ui.IconButton("filter-all", FontAwesomeIcon.Check, "Show all"))
            filter.All(true);
        ImGui.SameLine();
        if (Ui.IconButton("filter-none", FontAwesomeIcon.Minus, "Hide all"))
            filter.All(false);
        ImGui.SameLine();
        if (Ui.IconButton("filter-reset", FontAwesomeIcon.UndoAlt, "Reset to the default categories"))
            filter.Reset();
        Ui.HelpTip("Right-click a category to show only that one.");
        foreach (var category in filter.Categories)
        {
            if (!filter.Offered(category))
                continue;
            if (category.IsGroup)
            {
                ImGui.Separator();
                var state = filter.GroupState(category);
                var on = state == true;
                ImGuiP.PushItemFlag(ImGuiItemFlags.MixedValue, state == null);
                // Mixed or off, a click turns the group on (Brio's tri-state box).
                if (Ui.Checkbox($"{category.Name}##category-{category.Id}", ref on))
                    filter.Set(category.Id, on);
                ImGuiP.PopItemFlag();
            }
            else
            {
                ImGui.Indent();
                var on = filter.IsEnabled(category.Id);
                if (Ui.Checkbox($"{category.Name}##category-{category.Id}", ref on))
                    filter.Set(category.Id, on);
                ImGui.Unindent();
            }
            if (ImGui.IsItemHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
                filter.Only(category.Id);
        }
        ImGui.Separator();
        var nsfw = editor.ShowNsfw;
        if (Ui.Checkbox("Show NSFW bones", ref nsfw))
            editor.ShowNsfw = nsfw;
        Ui.Tooltip("Adds the IVCS genital and butt categories. Needs an IVCS skeleton.");

        ImGui.Separator();
        Ui.Label("Filter presets");
        var names = CategoryPresets.Names(editor.Presets);
        presetIndex = Math.Clamp(presetIndex, 0, Math.Max(0, names.Length - 1));
        ImGui.SetNextItemWidth(160 * Theme.Current.Metrics.Scale);
        using (Ui.Disabled(names.Length == 0))
            Ui.Combo("##preset", ref presetIndex, names.Length == 0 ? ["No presets"] : names);
        ImGui.SameLine();
        if (Ui.IconButton("preset-apply", FontAwesomeIcon.Check, "Apply preset", names.Length > 0))
            editor.ApplyPreset(names[presetIndex]);
        ImGui.SameLine();
        if (Ui.IconButton("preset-delete", FontAwesomeIcon.Trash, "Delete preset", names.Length > 0, danger: true))
            ImGui.OpenPopup("filter-preset-delete");
        if (names.Length > 0 && UiHelpers.ConfirmPopup("filter-preset-delete", $"Delete the filter preset {names[presetIndex]}?", "Delete", CloseOnEscape))
            editor.DeletePreset(names[presetIndex]);
        ImGui.SetNextItemWidth(160 * Theme.Current.Metrics.Scale);
        ImGui.InputTextWithHint("##preset-name", "Preset name", ref presetName, 64);
        ImGui.SameLine();
        var replaces = editor.Presets.ContainsKey(presetName.Trim());
        var saves = Ui.IconButton("preset-save", FontAwesomeIcon.Save, replaces ? "Replace the preset with this name." : "Save the shown categories as a preset.",
            CategoryPresets.Problem(presetName) == null);
        if (saves && replaces)
            ImGui.OpenPopup("filter-preset-replace");
        if (UiHelpers.ConfirmPopup("filter-preset-replace", $"Replace the filter preset {presetName.Trim()}?", "Replace", CloseOnEscape) || saves && !replaces)
        {
            var saved = editor.SavePreset(presetName);
            presetIndex = Array.IndexOf(CategoryPresets.Names(editor.Presets), saved);
            presetName = string.Empty;
        }
        ImGui.EndPopup();
    }

    // ---- Bone map ----

    /// <summary>The Front view toggle, at the right of the map's tab row: which side of the map the character's left bones sit on, saved.</summary>
    private void DrawFrontView()
    {
        const string label = "Front view##map-front";
        var width = UiHelpers.ButtonWidth("Front view");
        ImGui.SameLine(MathF.Max(ImGui.GetCursorPosX(), ImGui.GetContentRegionMax().X - width));
        var front = config.MapFrontView;
        if (Ui.ToggleButton(label, ref front))
        {
            config.MapFrontView = front;
            save();
        }
        Ui.Tooltip(front
            ? "The map faces you: the character's left side is on the map's right, as when you look at them from the front. Click for a mirror view."
            : "The map is a mirror view: the character's left side is on the map's left, as when you look at them from behind. Click to face them.");
    }

    /// <summary>
    /// Instant Edit's bone map (<c>Ui/Timeline/BonesPanel.cs</c>, <c>DrawBoneMap</c>), on the live actor: the body's pictures (the armor,
    /// toes, groin and tail ones when the body has their bones) or the face's picture for the race in the body skeleton's path, a dot for
    /// each bone the skeleton has, joined to the nearest dot above it on the same picture (lit below the primary bone). Dots are filled when
    /// selected, ringed in the info colour when edited, ringed again on the primary bone, greyed with a lock when locked. The NSFW switch
    /// hides its bones here too; the category filter doesn't, so a picture always shows its bones. A click selects as in the list (Ctrl
    /// adds, Shift takes the bones below), a right click opens the bone's menu, and a click on empty space clears the selection.
    /// </summary>
    private void DrawMap(PoseEditor editor, ActorPose actor)
    {
        var model = actor.Body.Model;
        var scale = Theme.Current.Metrics.Scale;
        var p = Theme.Current.Palette;
        MapDrawnFrame = ImGui.GetFrameCount();
        mapSpots.Clear();
        mapSections.Clear();

        var origin = ImGui.GetCursorScreenPos();
        var size = Vector2.Max(ImGui.GetContentRegionAvail(), Vector2.One);
        ImGui.InvisibleButton("##bone-map", size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight);
        var hovered = ImGui.IsItemHovered();
        var clicked = ImGui.IsItemClicked(ImGuiMouseButton.Left);
        var rightClicked = ImGui.IsItemClicked(ImGuiMouseButton.Right);
        var drawList = ImGui.GetWindowDrawList();

        LayOutMap(editor, actor, size, scale);
        foreach (var picture in mapPictures)
        {
            var min = origin + picture.At;
            var image = textures.GetFromManifestResource(typeof(PosingWindow).Assembly, picture.Resource).GetWrapOrEmpty();
            drawList.AddImage(image.Handle, min, min + picture.Size);
            mapSections.Add(picture.Key);
        }
        foreach (var (spot, _) in mapLaid)
            mapSpots.Add(spot with { At = origin + spot.At });
        var hover = hovered ? MapHit(mapSpots, ImGui.GetMousePos(), MapReach) : -1;

        // Lines first, from each dot to the nearest dot above it on the same picture.
        var primary = editor.PrimaryBone;
        var radius = 6 * scale;
        var lineColour = ImGui.GetColorU32(p.Muted with { W = .35f });
        var litColour = ImGui.GetColorU32(p.Accent with { W = .85f });
        for (var i = 0; i < mapSpots.Count; i++)
        {
            if (mapLaid[i].Above < 0)
                continue;
            var (at, above) = (mapSpots[i].At, mapSpots[mapLaid[i].Above].At);
            var along = above - at;
            if (along.LengthSquared() <= radius * radius * 4)
                continue;
            var step = Vector2.Normalize(along) * radius;
            // A lit line: the bone moves with the primary bone.
            var lit = BoneTree.IsBelow(mapSpots[i].Bone, primary);
            drawList.AddLine(at + step, above - step, lit ? litColour : lineColour, (lit ? 2 : 1) * scale);
        }
        if (mapSpots.Count == 0)
        {
            ImGui.SetCursorScreenPos(origin + new Vector2(8 * scale));
            Ui.HintWrapped(model.Partial(0) is { Bones.Length: > 0 } ? "This skeleton has no map bones. Use All bones instead." : "Loading the skeleton…");
        }

        for (var i = 0; i < mapSpots.Count; i++)
            MapDot(editor, drawList, mapSpots[i], radius, i == hover);
        MapAnswer(editor, hover, clicked, rightClicked);
    }

    /// <summary>
    /// The body or face page laid out in a pane of <paramref name="size"/> (<see cref="mapPictures"/>, <see cref="mapLaid"/>), when the body's
    /// partials, the filter, the page, the race, the side it faces, the pane or the scale changed since the last time.
    /// </summary>
    private void LayOutMap(PoseEditor editor, ActorPose actor, Vector2 size, float scale)
    {
        var model = actor.Body.Model;
        var now = (model, editor.Filter.Version, mapPage, actor.Body.RaceCode, config.MapFrontView, size, scale);
        if (mapFor == now && SameParts(mapParts, model))
            return;
        (mapFor, mapParts) = (now, [.. model.Partials]);
        mapPictures.Clear();
        mapLaid.Clear();
        Bone? Spotted(string name) => model.FirstVisible(name) is { } bone && !editor.Filter.Gated(name) ? bone : null;
        List<PosePlacement> placements;
        if (mapPage == 1)
            placements = PoseMap.FaceLayout(PoseMap.FaceSection(PoseMap.Race(actor.Body.RaceCode, model.Partial(0)?.FileName), name => model.FirstVisible(name) != null), size);
        else
        {
            var (armor, toes, groin, tail) = PoseMap.Extras(name => Spotted(name) != null);
            placements = PoseMap.Layout(size, 8 * scale, armor, toes, groin, tail);
        }
        var dots = new Dictionary<Bone, int>();
        foreach (var (section, at, zoom) in placements)
        {
            mapPictures.Add((section.Key, PoseMap.Resource(section), at, section.Size * zoom));
            dots.Clear();
            var first = mapLaid.Count;
            foreach (var spot in PoseMap.Place(section, config.MapFrontView))
                if (Spotted(spot.Bone) is { } bone)
                {
                    if (!spot.Handle)
                        dots[bone] = mapLaid.Count;
                    mapLaid.Add((new MapSpot(bone, section.Key, at + spot.Position * zoom, spot.Handle), -1));
                }
            for (var i = first; i < mapLaid.Count; i++)
                if (!mapLaid[i].Spot.Handle)
                    for (var parent = mapLaid[i].Spot.Bone.Parent; parent != null; parent = parent.Parent)
                        if (dots.TryGetValue(parent, out var above))
                        {
                            mapLaid[i] = (mapLaid[i].Spot, above);
                            break;
                        }
        }
    }

    /// <summary>Whether <paramref name="parts"/> are the partials <paramref name="model"/> has now: one built again is a new one, and its links with it.</summary>
    private static bool SameParts(PartialSkeleton?[] parts, Skeleton model)
    {
        if (parts.Length != model.Partials.Count)
            return false;
        for (var p = 0; p < parts.Length; p++)
            if (parts[p] != model.Partials[p])
                return false;
        return true;
    }

    /// <summary>
    /// A map dot: filled when selected, ringed in the info colour when edited, ringed again on the primary bone, greyed with a lock when
    /// locked, ringed in the text colour under the mouse.
    /// </summary>
    private static void MapDot(PoseEditor editor, ImDrawListPtr drawList, MapSpot spot, float radius, bool hovered)
    {
        var scale = Theme.Current.Metrics.Scale;
        var p = Theme.Current.Palette;
        var bone = spot.Bone;
        var selected = editor.Selection.Contains(bone.Name);
        var locked = editor.IsLocked(bone);
        var edited = editor.IsEdited(bone);
        drawList.AddCircleFilled(spot.At, radius + 1.5f * scale, 0xC0000000);
        drawList.AddCircleFilled(spot.At, radius, ImGui.GetColorU32(p.Panel));
        if (selected)
            drawList.AddCircleFilled(spot.At, radius - 1.5f * scale, ImGui.GetColorU32(p.Accent with { W = locked ? .4f : .85f }));
        drawList.AddCircle(spot.At, radius, ImGui.GetColorU32(locked ? p.Disabled : edited ? p.Info : p.Text with { W = .8f }), 0, (edited ? 2.5f : 1.5f) * scale);
        if (bone == editor.PrimaryBone)
            drawList.AddCircle(spot.At, radius + 3 * scale, ImGui.GetColorU32(p.Accent), 0, 1.5f * scale);
        if (hovered)
            drawList.AddCircle(spot.At, radius + 1 * scale, ImGui.GetColorU32(p.Text), 0, 1.5f * scale);
        if (locked)
            using (Fonts.Icons())
                drawList.AddText(spot.At + new Vector2(radius, -radius * 2.2f), ImGui.GetColorU32(p.Muted), LockGlyph);
    }

    /// <summary>The map's answer to the mouse: the hovered dot's tooltip, its click (as in the list) and its menu; a click on empty space clears the selection.</summary>
    private void MapAnswer(PoseEditor editor, int hover, bool clicked, bool rightClicked)
    {
        if (hover >= 0)
        {
            var bone = mapSpots[hover].Bone;
            ImGui.SetTooltip($"{BoneNames.Readable(bone.Name)}\n{bone.Name}" + (editor.IsLocked(bone) ? "\nLocked" : string.Empty));
            if (clicked)
                editor.Click(bone, keys.Ctrl, keys.Shift);
            if (rightClicked)
            {
                mapMenuBone = bone;
                ImGui.OpenPopup("map-bone-menu");
            }
        }
        else if (clicked && !keys.Ctrl && !keys.Shift)
            editor.ClearSelection();
        if (mapMenuBone != null && ImGui.BeginPopup("map-bone-menu"))
        {
            CloseOnEscape();
            BoneMenu(editor, mapMenuBone);
            ImGui.EndPopup();
        }
    }

    /// <summary>The map dot nearest <paramref name="mouse"/> within <paramref name="reach"/>, or -1: the mouse's test, and the Bridge tool's.</summary>
    public static int MapHit(IReadOnlyList<MapSpot> spots, Vector2 mouse, float reach)
    {
        var at = new Vector2[spots.Count];
        var shown = new bool[spots.Count];
        for (var i = 0; i < spots.Count; i++)
        {
            at[i] = spots[i].At;
            shown[i] = true;
        }
        return BoneOverlayModes.Nearest(at, shown, mouse, reach);
    }

    /// <summary>
    /// The map's Hair page: the hair's bones (<see cref="HairChains"/>: any skeleton's, custom bones included) seen from above (<see
    /// cref="HairScalp"/>). A dashed head circle has the front up and the actor's left on the left, as the body map shows the body; each chain
    /// is a spoke of dots running out from the circle at the angle its strand hung around the head when the page first showed it, and a branch
    /// leaves the dot it forks from on a spoke of its own, with a line from it. Lines are lit below the primary bone. The dots look and answer
    /// as on the map; the page scrolls when the hair has more chains or bones than fit.
    /// </summary>
    private void DrawHair(PoseEditor editor, ActorPose actor)
    {
        var model = actor.Body.Model;
        var scale = Theme.Current.Metrics.Scale;
        var p = Theme.Current.Palette;
        MapDrawnFrame = ImGui.GetFrameCount();
        mapSpots.Clear();
        mapSections.Clear();
        if (hairFor != (model, editor.Filter.Version) || !SameParts(hairParts, model))
        {
            hairFor = (model, editor.Filter.Version);
            hairParts = [.. model.Partials];
            hairChains = HairChains.Build(model, bone => !editor.Filter.Gated(bone.Name));
            hairLayout = null;
        }
        var chains = hairChains;
        if (chains.Count == 0)
        {
            Ui.HintWrapped(model.Partial(0) is { Bones.Length: > 0 } ? "This skeleton has no hair bones." : "Loading the skeleton…");
            return;
        }
        mapSections.Add("hair");

        // Where each chain hangs around the head is taken once per hair (again when a chain is new), so posing a strand never moves the
        // spokes under the mouse. Each skeleton keeps its own, so going back to an actor finds its hair as it was; a pose not read yet is
        // tried again on the next frame.
        var angles = hairAngles.GetOrCreateValue(model);
        if (chains.Any(chain => !angles.ContainsKey(chain.Bones[0])))
        {
            angles.Clear();
            hairLayout = null;
            if (editor.Live() is { } live && TakeHairAngles(model, live, chains) is { } taken)
                foreach (var (bone, angle) in taken)
                    angles[bone] = angle;
        }

        if (!ImGui.BeginChild("hair-chains", Vector2.Zero, false, ImGuiWindowFlags.HorizontalScrollbar))
        {
            ImGui.EndChild();
            return;
        }
        var available = Vector2.Max(ImGui.GetContentRegionAvail(), Vector2.One);
        var pad = 10 * scale;
        var labelHeight = ImGui.GetTextLineHeight();
        var radius = 6 * scale;
        if (hairLayout == null || hairLaidFor != (available, scale))
        {
            hairLaidFor = (available, scale);
            var minSep = 2.6f * radius;
            var minHead = 30 * scale;
            // The step between a spoke's dots fits the deepest dot in the page's shorter side when it can, between a tight and a loose spacing.
            var head = HairScalp.HeadRadius(chains.Count, minSep, minHead);
            var deepest = HairScalp.Steps(chains).Values.Max();
            var room = MathF.Min(available.X, available.Y) / 2 - pad - labelHeight - head;
            var step = deepest > 0 ? Math.Clamp(room / deepest, 18 * scale, 30 * scale) : 30 * scale;
            hairLayout = HairScalp.Place(chains, [.. chains.Select(chain => angles.GetValueOrDefault(chain.Bones[0]))], minSep, step, minHead);
        }
        var layout = hairLayout;
        var origin = ImGui.GetCursorScreenPos();
        var size = Vector2.Max(available, new Vector2(2 * (layout.Reach + pad + labelHeight)));
        ImGui.InvisibleButton("##hair-map", size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight);
        var hovered = ImGui.IsItemHovered();
        var clicked = ImGui.IsItemClicked(ImGuiMouseButton.Left);
        var rightClicked = ImGui.IsItemClicked(ImGuiMouseButton.Right);
        var drawList = ImGui.GetWindowDrawList();
        var centre = origin + size / 2;
        // A page larger than the pane opens scrolled to the head, once per skeleton and overflow, so the user's own scrolling stays.
        var overflow = (model, size.X > available.X, size.Y > available.Y);
        if (overflow != hairCentred)
        {
            hairCentred = overflow;
            if (overflow.Item2)
                ImGui.SetScrollX((size.X - available.X) / 2);
            if (overflow.Item3)
                ImGui.SetScrollY((size.Y - available.Y) / 2);
        }

        foreach (var chain in chains)
            foreach (var bone in chain.Bones)
                mapSpots.Add(new MapSpot(bone, "hair", centre + layout.At[bone], false));
        var hover = hovered ? MapHit(mapSpots, ImGui.GetMousePos(), MapReach) : -1;

        // The head first: a dashed circle, the front named above the spokes and the back below.
        var headColour = ImGui.GetColorU32(p.Muted with { W = .6f });
        var dashes = Math.Max(16, (int)(layout.HeadRadius * MathF.PI / (4 * scale)));
        for (var i = 0; i < dashes; i++)
        {
            var from = i * 2 * MathF.PI / dashes;
            var to = (i + .5f) * 2 * MathF.PI / dashes;
            drawList.AddLine(centre + new Vector2(MathF.Sin(from), -MathF.Cos(from)) * layout.HeadRadius,
                centre + new Vector2(MathF.Sin(to), -MathF.Cos(to)) * layout.HeadRadius, headColour, scale);
        }
        var labelColour = ImGui.GetColorU32(p.Disabled);
        drawList.AddText(new Vector2(centre.X - ImGui.CalcTextSize("front").X / 2, centre.Y - layout.Reach - pad - labelHeight), labelColour, "front");
        drawList.AddText(new Vector2(centre.X - ImGui.CalcTextSize("back").X / 2, centre.Y + layout.Reach + pad), labelColour, "back");

        // Lines next: out along each spoke, and from a fork's bone to its branch's first dot.
        var primary = editor.PrimaryBone;
        var lineColour = ImGui.GetColorU32(p.Muted with { W = .5f });
        var litColour = ImGui.GetColorU32(p.Accent with { W = .85f });
        void Join(Vector2 from, Bone bone)
        {
            var to = centre + layout.At[bone];
            var along = to - from;
            if (along.LengthSquared() <= radius * radius * 4)
                return;
            var inset = Vector2.Normalize(along) * radius;
            var lit = BoneTree.IsBelow(bone, primary);
            drawList.AddLine(from + inset, to - inset, lit ? litColour : lineColour, (lit ? 2 : 1) * scale);
        }
        foreach (var chain in chains)
        {
            if (chain.From != null && layout.At.TryGetValue(chain.From, out var fork))
                Join(centre + fork, chain.Bones[0]);
            for (var i = 1; i < chain.Bones.Count; i++)
                Join(centre + layout.At[chain.Bones[i - 1]], chain.Bones[i]);
        }
        for (var i = 0; i < mapSpots.Count; i++)
            MapDot(editor, drawList, mapSpots[i], radius, i == hover);
        MapAnswer(editor, hover, clicked, rightClicked);
        ImGui.EndChild();
    }

    /// <summary>
    /// Each chain's angle around the head seen from above, by its first bone, from the live pose in model space: the way from the head
    /// (<c>j_kao</c>, else the middle of the chains' first bones) to the middle of the chain's bones, in the head's own frame
    /// (<see cref="HairScalp.Frame"/>: the eyes and nose, else the body's), 0 at the front and positive toward the actor's right. A chain
    /// straight above or below the head, or one not read, goes at the back. Null when no chain's bones could be read.
    /// </summary>
    private static Dictionary<Bone, float?>? TakeHairAngles(Skeleton model, LiveSlot live, List<HairChain> chains)
    {
        Vector3? At(Bone? bone) => bone != null && live.TryGet(bone, out var transform) ? transform.Position : null;
        Vector3? Named(string name) => At(model.FirstVisible(name));
        static Vector3? Middle(IEnumerable<Vector3?> points)
        {
            var read = points.Where(point => point != null).Select(point => point!.Value).ToList();
            return read.Count > 0 ? read.Aggregate(Vector3.Zero, (sum, point) => sum + point) / read.Count : null;
        }
        var kao = Named("j_kao");
        var frame = HairScalp.Frame(kao, Named("j_f_eye_l"), Named("j_f_eye_r"), Named("j_f_hana") ?? Named("j_f_uhana"), Named("j_ude_a_l"));
        var centre = kao ?? Middle(chains.Select(chain => At(chain.Bones[0])));
        var angles = new Dictionary<Bone, float?>();
        var anyRead = false;
        foreach (var chain in chains)
        {
            var angle = MathF.PI;
            if (Middle(chain.Bones.Select(At)) is { } middle)
            {
                anyRead = true;
                if (centre is { } c)
                    angle = HairScalp.Angle(middle - c, frame);
            }
            angles[chain.Bones[0]] = angle;
        }
        return anyRead ? angles : null;
    }

    // ---- Bone list ----

    private void DrawList(PoseEditor editor)
    {
        var model = editor.SlotModel!;
        BuildTree(editor, model);
        Ui.SearchBox("##search", ref search, "Search bones");
        if (!ImGui.BeginChild("tree", Vector2.Zero))
        {
            ImGui.EndChild();
            return;
        }
        if (roots.Count == 0)
            Ui.HintWrapped(editor.OnlyMoved && model.Partial(0) is { Bones.Length: > 0 } ? "No moved bones. Untick Only moved to see the rest." : "Loading the skeleton…");
        else if (search.Length > 0)
        {
            if (!string.Equals(search, hitsFor, StringComparison.Ordinal))
                FindHits(editor, model);
            foreach (var bone in hits)
            {
                Row(editor, bone, ImGui.Selectable(Label(bone), editor.Selection.Contains(bone.Name)));
            }
            if (hits.Count == 0)
                Ui.Hint("No matching bones.");
        }
        else
        {
            foreach (var root in roots)
                DrawBone(editor, root, 0);
        }
        ImGui.EndChild();
    }

    private void DrawBone(PoseEditor editor, Bone bone, int depth)
    {
        var below = Children(editor, bone);
        var flags = ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.OpenOnDoubleClick | ImGuiTreeNodeFlags.SpanAvailWidth;
        if (below.Count == 0)
            flags |= ImGuiTreeNodeFlags.Leaf | ImGuiTreeNodeFlags.NoTreePushOnOpen;
        if (depth < 3)
            flags |= ImGuiTreeNodeFlags.DefaultOpen;
        if (editor.Selection.Contains(bone.Name))
            flags |= ImGuiTreeNodeFlags.Selected;
        bool open;
        // A bone with an edit shows in the info colour, a locked one greyed.
        var p = Theme.Current.Palette;
        using (Style.Override().Colour(ImGuiCol.Text, editor.IsLocked(bone) ? p.Disabled : editor.IsEdited(bone) ? p.Info : p.Text))
            open = ImGui.TreeNodeEx(Label(bone), flags);
        Row(editor, bone, ImGui.IsItemClicked() && !ImGui.IsItemToggledOpen());
        if (!open || below.Count == 0)
            return;
        foreach (var child in below)
            DrawBone(editor, child, depth + 1);
        ImGui.TreePop();
    }

    /// <summary>A row's click, tooltip and menu, and a lock after a locked bone's name.</summary>
    private void Row(PoseEditor editor, Bone bone, bool clicked)
    {
        if (clicked)
            editor.Click(bone, keys.Ctrl, keys.Shift);
        var locked = editor.IsLocked(bone);
        Ui.Tooltip(locked ? bone.Name + "\nLocked" : bone.Name);
        // The row's label is unique to the bone, so it names the bone's menu too.
        if (ImGui.BeginPopupContextItem(Label(bone)))
        {
            CloseOnEscape();
            BoneMenu(editor, bone);
            ImGui.EndPopup();
        }
        if (locked)
        {
            ImGui.SameLine();
            Ui.Icon(FontAwesomeIcon.Lock, Theme.Current.Palette.Muted);
        }
    }

    /// <summary>A bone's menu, in the list and on the map: its siblings and descendants, and its lock.</summary>
    private static void BoneMenu(PoseEditor editor, Bone bone)
    {
        if (ImGui.MenuItem("Select siblings"))
            editor.SelectSiblings(bone, false);
        if (ImGui.MenuItem("Add siblings"))
            editor.SelectSiblings(bone, true);
        if (ImGui.MenuItem("Select child bones"))
            editor.SelectDescendants(bone, false);
        if (ImGui.MenuItem("Add child bones"))
            editor.SelectDescendants(bone, true);
        ImGui.Separator();
        var locked = editor.IsLocked(bone);
        if (ImGui.MenuItem(locked ? "Unlock" : "Lock"))
            editor.SetLock(bone, !locked);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Locked bones ignore the gizmo, resets and IK, but still follow their parent.");
    }

    /// <summary>
    /// The shown tree, made again when the body's partials or the category filter change, and with Only moved bones on when the moved bones
    /// (an edit, an undo) or the selection change.
    /// </summary>
    private void BuildTree(PoseEditor editor, Skeleton model)
    {
        var shown = editor.ShownVersion;
        if (model == treeModel && treeFilter == shown && SameParts(treeParts, model))
            return;
        treeModel = model;
        treeParts = [.. model.Partials];
        treeFilter = shown;
        roots = Shown(editor, BoneTree.VisibleRoots(model));
        children.Clear();
        labels.Clear();
        hitsFor = string.Empty;
        hits.Clear();
    }

    private List<Bone> Children(PoseEditor editor, Bone bone)
    {
        if (!children.TryGetValue(bone, out var list))
        {
            var below = new List<Bone>();
            BoneTree.VisibleChildren(bone, below);
            children[bone] = list = Shown(editor, below);
        }
        return list;
    }

    /// <summary><paramref name="bones"/> as the filter shows them: a bone it hides is replaced by the shown bones below it, as a hidden bone is.</summary>
    private static List<Bone> Shown(PoseEditor editor, List<Bone> bones)
    {
        var shown = new List<Bone>();
        foreach (var bone in bones)
        {
            if (editor.Shows(bone))
            {
                shown.Add(bone);
                continue;
            }
            var below = new List<Bone>();
            BoneTree.VisibleChildren(bone, below);
            shown.AddRange(Shown(editor, below));
        }
        return shown;
    }

    private string Label(Bone bone)
    {
        if (!labels.TryGetValue(bone, out var label))
            labels[bone] = label = $"{BoneNames.Readable(bone.Name)}##{bone.PartialIndex}:{bone.Name}";
        return label;
    }

    private void FindHits(PoseEditor editor, Skeleton model)
    {
        hitsFor = search;
        hits.Clear();
        foreach (var partial in model.Partials)
        {
            if (partial == null)
                continue;
            foreach (var bone in partial.Bones)
                if (!bone.IsHidden && editor.Shows(bone) && (bone.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                                       BoneNames.Readable(bone.Name).Contains(search, StringComparison.OrdinalIgnoreCase)))
                    hits.Add(bone);
        }
    }

    private bool SameActors(IReadOnlyList<ActorPose> actors)
    {
        if (actors.Count != actorIndices.Length)
            return false;
        for (var i = 0; i < actors.Count; i++)
            if (actors[i].ObjectIndex != actorIndices[i] || actors[i].Address != actorAddresses[i])
                return false;
        return true;
    }

    // ---- Bone editor ----

    /// <summary>
    /// The bone editor always shows the on-actor gizmo's mode and axes, IK and Pivot.
    /// With a bone selected, its name, lock and mirror mode, then the ball with its own axes (sized so the fields under it stay in view) and
    /// the value fields, where scale is set.
    /// </summary>
    private void DrawEditor(PoseEditor editor)
    {
        ballHovered = false;
        const HotkeyAction toggle = HotkeyAction.ToggleGizmoMode;
        Ui.SectionHeader("On-screen gizmo", editor.HotkeyOf(toggle).IsBound ? KeyText(editor, toggle) : null);
        var modeStart = ImGui.GetCursorScreenPos();
        var mode = (int)editor.GizmoMode;
        using (Ui.Disabled(!editor.CanSwitchGizmo))
            if (Ui.TabStrip("gizmo-mode", GizmoNames, ref mode))
                editor.Run(toggle);
        UiHelpers.SegmentTips(modeStart, GizmoNames, GizmoTips);
        var axesStart = ImGui.GetCursorScreenPos();
        var axes = (int)editor.Axes;
        if (Ui.TabStrip("axes", AxesNames, ref axes))
            editor.Axes = (GizmoAxes)axes;
        UiHelpers.SegmentTips(axesStart, AxesNames, AxesTips);
        DrawIk(editor);

        ImGui.Spacing();
        if (editor.PrimaryBone is not { } bone)
        {
            Ui.HintWrapped("Select a bone in the list, on the map or on the actor.");
            return;
        }
        Ui.SectionHeader(BoneNames.Readable(bone.Name), bone.Name);
        var locked = editor.PrimaryLocked;
        if (UiHelpers.IconToggle("lock", FontAwesomeIcon.Lock, ref locked,
                "Lock this bone. Locked bones ignore the gizmo, resets and IK, but still follow their parent."))
            editor.SetLock(bone, locked);
        ImGui.SameLine();
        DrawMirrorMode(editor, bone);
        if (editor.FaceCameraTurnsHead)
            Ui.Banner("face-camera", Severity.Warning, "Face Camera is on in GPose, so head and neck edits don't show.");
        if (editor.SpansPartials)
            Ui.HintWrapped("The selection mixes body, face and hair bones. Only bones of the active bone's kind change.");
        if (editor.PrimaryTransform() is not { } transform)
        {
            Ui.Hint("Can't read this bone right now.");
            return;
        }
        Ui.Label("Rotate", "Drag a ring of the ball to rotate the bone.");
        var ballAxesStart = ImGui.GetCursorScreenPos();
        var ballAxes = (int)editor.BallAxes;
        if (Ui.TabStrip("ball-axes", AxesNames, ref ballAxes))
            editor.BallAxes = (GizmoAxes)ballAxes;
        UiHelpers.SegmentTips(ballAxesStart, AxesNames, BallAxesTips);
        using (Ui.Disabled(locked))
            DrawBall(editor, transform);
        ImGui.Spacing();
        using (Ui.Disabled(locked))
            DrawFields(editor, transform);
    }

    /// <summary>
    /// Brio's mirror mode button (<c>UI/Controls/Editors/PosingEditorCommon.cs</c>, <c>DrawMirrorModeSelect</c>): it names the primary
    /// bone's mode and a click (or its hotkey, Ctrl+M by default) moves it on, None, Copy, Mirror; greyed for a bone without a twin.
    /// </summary>
    private static void DrawMirrorMode(PoseEditor editor, Bone bone)
    {
        var mode = editor.MirrorModeOf(bone);
        var twin = editor.HasTwin(bone);
        var word = mode switch { MirrorMode.Copy => "Copy", MirrorMode.Mirror => "Mirrored", _ => "Off" };
        var key = KeyText(editor, HotkeyAction.CycleMirrorMode);
        var tip = !twin ? "This bone has no matching bone on the other side." : mode switch
        {
            MirrorMode.Copy => $"Edits copy to the matching bone on the other side, in its own axes. Click or {key} to mirror them instead.",
            MirrorMode.Mirror => $"Edits mirror to the matching bone across the body. Click or {key} to turn this off.",
            _ => $"Edits stay on this bone. Click or {key} to copy them to the matching bone on the other side.",
        };
        using (Ui.Disabled(!twin))
            if (ImGui.Button($"Mirror: {word}##mirror-mode"))
                editor.CycleMirrorMode();
        Ui.Tooltip(tip);
    }

    /// <summary>
    /// The IK row, after Instant Edit's gizmo row (<c>Ui/Timeline/BoneEditor.cs</c>, <c>DrawGizmoChoice</c>): the IK box with its tip and the
    /// Pivot and Keep out of bodies boxes, the Hold boxes while a drag moves the hips, the head or a back bone, and the Bend slider while it drags a hand or a foot,
    /// with a hand's Whole arm and Hand contact boxes above it.
    /// With no bone selected the IK box shows and sets the IK setting itself.
    /// </summary>
    private void DrawIk(PoseEditor editor)
    {
        var choice = editor.Choice;
        var none = editor.PrimaryBone == null;
        using (Ui.Disabled(!none && !choice.IkEnabled))
        {
            var ik = none ? editor.Ik : choice.Ik;
            if (Ui.Checkbox("IK##gizmo-ik", ref ik))
                editor.Ik = ik;
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(none ? "Bend the limb or body to follow the gizmo." : choice.Tip);
        ImGui.SameLine();
        var pivot = editor.Pivot;
        if (Ui.Checkbox("Pivot##gizmo-pivot", ref pivot))
            editor.Pivot = pivot;
        Ui.Tooltip("Rotate several selected bones as one piece around the active bone, without IK. Off, each rotates in place.");
        UiHelpers.SameLineIfFits(ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X + ImGui.CalcTextSize("Keep out of bodies").X);
        using (Ui.Disabled(!editor.Ik))
        {
            var keepOut = editor.KeepOut;
            if (Ui.Checkbox("Keep out of bodies##gizmo-keep-out", ref keepOut))
                editor.KeepOut = keepOut;
        }
        Ui.Tooltip("Knees and elbows swing aside instead of sinking into a body while you drag. Reach to doesn't use it.");
        if (editor.Ik && editor.KeepOutProblem is { } problem)
            Ui.HintWrapped(problem);
        if (choice.Ik && !editor.MotionFrozen)
            Ui.HintWrapped("Motion is running, so IK works from the pose at the drag's start. Use Freeze actor for a still pose.");
        if (editor.PrimarySkeleton is not { } skeleton || editor.PrimaryBone is not { } bone)
            return;
        if (choice.Holds != DragHold.None)
            DrawHolds(editor, skeleton, choice.Holds == DragHold.Head, choice.Holds == DragHold.Head ? bone.Name : PinChains.Head);
        if (!choice.Bends)
            return;
        if (choice.Arms)
            DrawWholeArm(editor.Holds, choice.ArmTip);
        if (choice.Contacts)
            DrawContact(editor.Holds);
        Ui.Label("Bend");
        var bend = editor.DragBend;
        ImGui.SetNextItemWidth(MathF.Max(120 * Theme.Current.Metrics.Scale, ImGui.GetContentRegionAvail().X));
        if (ImGui.SliderFloat("##drag-bend", ref bend, -180, 180, "%.0f°", ImGuiSliderFlags.AlwaysClamp))
            editor.DragBend = Math.Clamp(bend, -180, 180);
        Ui.Tooltip("Rotates the knee or elbow around the limb while you drag. Ctrl+click to type a value.");
    }

    /// <summary>
    /// A hand drag's Whole arm box (<see cref="IkMove.ArmReach"/>) and, while it is ticked, its Hold head box, with <paramref name="lockTip"/>
    /// under them when a lock cuts either (<see cref="IkChoice.ArmTip"/>).
    /// </summary>
    private static void DrawWholeArm(DragHolds holds, string? lockTip)
    {
        var whole = holds.WholeArm;
        if (Ui.Checkbox("Whole arm##drag-whole-arm", ref whole))
            holds.WholeArm = whole;
        Ui.Tooltip("The shoulder and back help the hand reach; the arm stays out of the body.");
        if (!whole)
            return;
        ImGui.SameLine();
        var head = holds.ArmHoldsHead;
        if (Ui.Checkbox("Hold head##drag-arm-head", ref head))
            holds.ArmHoldsHead = head;
        Ui.Tooltip("The head keeps facing the same way while the back leans.");
        if (lockTip != null)
            Ui.HintWrapped(lockTip);
    }

    /// <summary>A hand drag's Hand contact box (<see cref="HandContactDrag"/>) and its Fit; both kept while the plugin runs, as Whole arm is.</summary>
    private static void DrawContact(DragHolds holds)
    {
        var on = holds.HandContact;
        if (Ui.Checkbox("Hand contact##drag-contact", ref on))
            holds.HandContact = on;
        Ui.Tooltip("The palm settles on a body near it and the fingers curl to touch. Hold Alt to switch this for one drag.");
        ImGui.SameLine();
        var fit = (int)holds.Fit;
        ImGui.SetNextItemWidth(90 * Theme.Current.Metrics.Scale);
        if (Ui.Combo("##drag-contact-fit", ref fit, ContactFits.Names))
            holds.Fit = (ContactFit)Math.Clamp(fit, 0, ContactFits.Names.Length - 1);
        Ui.Tooltip("How close the palm rests: Loose leaves a gap, Pressed presses in.");
    }

    /// <summary>
    /// The Hold boxes while a drag moves the hips or the <paramref name="head"/> or a bone of its back (<paramref name="end"/>): a box for
    /// each bone that can hold where it is (<see cref="DragHolds"/>), wrapping under the first. Instant Edit's <c>BoneEditor.DrawHolds</c>.
    /// </summary>
    private static void DrawHolds(PoseEditor editor, SkeletonDescription skeleton, bool head, string end)
    {
        var holds = editor.Holds;
        var bones = holds.Bones(skeleton, head, editor.Selection.Bones, end);
        var any = false;
        if (bones.Length > 0)
        {
            Ui.Label("Hold", !head
                ? "Ticked bones stay in place while you drag the hips. Select a bone, then Ctrl+click the hips to add it."
                : end == PinChains.Head
                    ? "Ticked bones stay in place while you drag the head. Select a bone, then Ctrl+click the head to add it."
                    : "Ticked bones stay in place while you drag the back. Select a bone, then Ctrl+click the back bone to add it.");
            var start = ImGui.GetCursorPosX();
            for (var i = 0; i < bones.Length; i++)
            {
                var bone = bones[i];
                var label = DragHolds.Label(bone);
                if (i > 0)
                {
                    ImGui.SameLine();
                    if (ImGui.GetContentRegionAvail().X < ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X + ImGui.CalcTextSize(label).X)
                    {
                        ImGui.NewLine();
                        ImGui.SetCursorPosX(start);
                    }
                }
                var held = holds.Holds(head, bone);
                if (Ui.Checkbox($"{label}##hold-{bone}", ref held))
                    holds.Hold(head, bone, held);
                any |= held;
                Ui.Tooltip(BoneNames.Readable(bone));
            }
        }
        if (!any)
            Ui.HintWrapped(!head ? "Nothing is held, so the hips move alone." : end == PinChains.Head ? "Nothing is held, so the whole body follows the head." : "Nothing is held, so the whole body follows the back.");
    }

    private void DrawBall(PoseEditor editor, MotionTransform transform)
    {
        ballHovered = false;
        if (editor.Live() is not { } live || GameCamera.Read() is not { } camera || GameCamera.ViewRotation(camera.View) is not { } view)
            return;
        // At most 200 px, and short enough that the three fields under it stay in the pane's view (but never under 120 px).
        var scale = Theme.Current.Metrics.Scale;
        var available = ImGui.GetContentRegionAvail();
        var fields = 3 * ImGui.GetFrameHeightWithSpacing() + 2 * ImGui.GetStyle().ItemSpacing.Y;
        var size = MathF.Min(MathF.Min(available.X, 200 * scale), MathF.Max(120 * scale, available.Y - fields));
        // The rings stand in the world as the bone (or the character) does.
        var frame = Quaternion.Normalize(live.Rotation * editor.BallFrame(transform));
        var result = RotationBall.Draw("##ball", size, frame, view);
        // The ball's button is the last item: next frame the panel leaves the wheel to it.
        ballHovered = ImGui.IsItemHovered();
        ballTaken = result.Started || ballTaken && RotationBall.Dragging;
        if (ballTaken && !editor.Landing())
        {
            ballTaken = false;
            editor.BallBegin();
        }
        if (result.Turn is { } step)
        {
            if (editor.BallDragging)
                editor.BallStep(step);
            else if (!RotationBall.Dragging && !editor.Landing())
                editor.BallWheel(step);
        }
        if (result.Ended)
            editor.BallEnd();
        Ui.Tooltip("Drag a ring or scroll over it to rotate the bone. Shift for finer steps, right-click to lock a ring.");
    }

    /// <summary>
    /// The primary bone's place, angles and scale in model space as the game shows them, Brio's transform editor: a field
    /// taken begins a gesture, each change sends the whole change since, and letting go ends it as one undo step.
    /// </summary>
    private void DrawFields(PoseEditor editor, MotionTransform transform)
    {
        if (!editor.FieldEditing)
        {
            fieldPosition = transform.Position;
            fieldEuler = BoneOffset.ToEuler(transform.Rotation);
            fieldScale = transform.Scale;
        }
        Ui.Label("Position");
        Field(editor, ImGui.DragFloat3("##position", ref fieldPosition, .001f, 0, 0, "%.4f"));
        Ui.Label("Rotation", "Degrees around X, Y and Z, in the actor's axes.");
        Field(editor, ImGui.DragFloat3("##rotation", ref fieldEuler, .1f, 0, 0, "%.2f°"));
        Ui.Label("Scale");
        Field(editor, ImGui.DragFloat3("##scale", ref fieldScale, .001f, 0, 0, "%.4f"));
    }

    /// <summary>One field's frame. Letting go ends the gesture only after a frame with no box taken (<see cref="FieldRelease"/>), so a Tab goes on with it.</summary>
    private void Field(PoseEditor editor, bool changed)
    {
        if (ImGui.IsItemDeactivated())
        {
            fieldTaken = false;
            // A click elsewhere ends it now, so the gizmo or the ball that click takes can begin its own.
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                editor.FieldEnd();
                fieldRelease.Clicked();
            }
            else
                fieldRelease.LetGo(ImGui.GetFrameCount());
        }
        if (ImGui.IsItemActive())
        {
            var begins = fieldRelease.Begins(ImGui.IsItemActivated());
            fieldRelease.Taken();
            fieldTaken |= begins && !editor.FieldEditing;
            if (fieldTaken && !editor.Landing())
            {
                fieldTaken = false;
                if (editor.FieldBegin())
                    fieldRelease.Began();
            }
        }
        if (changed && editor.FieldEditing)
            editor.FieldSet(fieldPosition, fieldEuler, fieldScale);
    }

    // ---- Keys ----

    /// <summary>
    /// The hotkeys (<see cref="Hotkeys"/>, Brio's action table polled as its <c>InputManagerService</c> does), by <see cref="Hotkeys.Runs"/>:
    /// the undo keys with this window or the main window in front, or with the game in front in GPose, whatever is picked; the others with
    /// this window in front whatever is picked, or with the game in front in GPose while an actor is picked; never while a field takes
    /// text, nor on a frame a popup was open at its start or is open now (<see cref="EscapeRule.PopupBlocks"/>): each bound key is asked about once a frame, and only when a binding on it matches the modifiers held, so a plain Z or Y stays
    /// the game's (as Instant Edit's Bones panel). With the game in front, a flying free camera's keys stay the camera's
    /// (<see cref="Hotkeys.YieldsToCamera"/>). The action runs through <see cref="PoseEditor.Run"/>, the pose's undo keys on the camera while
    /// the mouse is over its section, and on the scene while a light, a prop, the world or the effects are picked and this window isn't in front
    /// (<see cref="Hotkeys.Route"/>), unless a bone was the last thing clicked or dragged. <paramref name="focused"/>: this window has the keyboard (false from
    /// <see cref="FrameEnd"/>, where only the main window's and the game's keyboard count).
    /// </summary>
    private void HandleKeys(PoseEditor editor, bool focused)
    {
        if (CancelLightOnEscape() || Lights.Placement?.Dragging == true)
            return;
        // Escape cancels Place on body's pick and does nothing else that press, whichever window or the game has the keyboard (this window's
        // Escape guard keeps it from the game and the windows); not while a field or the game's chat takes text, or a popup is open.
        if (editor.Placing && !ImGui.GetIO().WantTextInput && !PopupBlocks() && !ShortcutKeys.GameTyping() &&
            keys.Pressed(ImGuiKey.Escape, VirtualKey.ESCAPE, Hotkeys.Modifiers(false, false, false)))
        {
            editor.CancelPlace(BodyPlace.Cancelled);
            escapeRanFrame = ImGui.GetFrameCount();
            return;
        }
        var table = editor.HotkeyTable;
        // Clear selection's key, asked about while bones were selected, is the game's again once none is.
        if (Hotkeys.Unasked(table, editor.Selection.Count > 0) is { } unasked)
            keys.Unask(unasked);
        var frame = ImGui.GetFrameCount();
        var mainFocused = frame - mainFocusedFrame <= 1;
        var cameraHovered = Pick == ScenePick.Camera && frame - cameraHoveredFrame <= 1;
        // The pose's after a bone's click or drag in the game view, until the scene is changed or something is picked.
        var scene = !focused && SceneUndoPicked && bonesAt != editor.Session.SceneHistory.Edits;
        var io = ImGui.GetIO();
        var (gposing, gameInFront, gameTyping) = (editor.Session.GPose.IsGPosing, FreeCameraKeys.GameInFront(), ShortcutKeys.GameTyping());
        bool Runs(HotkeyAction action) => Hotkeys.Runs(action, focused, mainFocused, Pick == ScenePick.Actor, io.WantTextInput, gposing, gameInFront,
            io.WantCaptureKeyboard, gameTyping);
        // The undo keys listen whenever the bone keys do, and more (Hotkeys.Runs).
        if (!Runs(HotkeyAction.Undo))
            return;
        // Only the undo keys listen: the bone keys asked about before are the game's until they listen again, else Claim would take them.
        if (!Runs(HotkeyAction.ClearSelection))
            foreach (var action in Hotkeys.Pressing)
                if (!Hotkeys.IsUndoKey(action) && Hotkeys.Of(table, action) is { IsBound: true } binding &&
                    Hotkeys.Match(table, binding.Key, binding.Ctrl, binding.Shift, binding.Alt) == action)
                    keys.Unask(binding);
        keys.Claim();
        if (ImGui.IsAnyItemActive() || PopupBlocks())
            return;
        var flying = FreeKeys?.Flying == true;
        var leftOnEscape = FreeKeys?.EscapeHeld == true || editor.Session.Still.EscapeHeld;
        foreach (var key in Hotkeys.Keys(table))
        {
            if (Hotkeys.YieldsToCamera(table, key, focused, flying, leftOnEscape) || key == Hotkeys.Escape && editor.Session.Still.EscapeHeld)
                continue;
            // Clear selection with nothing selected isn't asked about: asked, its key would be taken, and an Escape couldn't close the window.
            // Nor is an action that doesn't run now (Hotkeys.Runs): asking takes its key from the game.
            if (Hotkeys.Match(table, key, keys.Ctrl, keys.Shift, keys.Alt) is { } action && (action != HotkeyAction.ClearSelection || editor.Selection.Count > 0) &&
                Runs(action) && keys.Pressed(editor.HotkeyOf(action)))
            {
                var routed = Hotkeys.Route(action, cameraHovered, scene);
                // Not in the middle of a drag, which would go on from what was undone.
                if (routed is not (HotkeyAction.SceneUndo or HotkeyAction.SceneRedo) || !SceneBusy)
                    editor.Run(routed);
                if (key == Hotkeys.Escape)
                    escapeRanFrame = ImGui.GetFrameCount();
            }
        }
    }

    /// <summary>
    /// Whether the bone keys run now (<see cref="Hotkeys.BonesListening"/>; Escape's rule, <see cref="EscapeRunsHotkey"/>): through this window's focus (<paramref name="focused"/>) whatever
    /// is picked, or through the game's keyboard while an actor is picked.
    /// </summary>
    private bool HotkeysListen(PoseEditor editor, bool focused)
    {
        var io = ImGui.GetIO();
        return Hotkeys.BonesListening(focused, Pick == ScenePick.Actor, io.WantTextInput, editor.Session.GPose.IsGPosing, FreeCameraKeys.GameInFront(), io.WantCaptureKeyboard,
            ShortcutKeys.GameTyping());
    }

    /// <summary>A hotkey was bound again: the keys taken from the game start over.</summary>
    public void HotkeysChanged() => keys.Forget();

    // Checked before the overlay handles a release too, when the Posing window isn't open and HandleKeys runs after the overlay.
    internal bool CancelLightOnEscape()
    {
        if (!Lights.Placing || ImGui.GetIO().WantTextInput || PopupBlocks() || ShortcutKeys.GameTyping() ||
            !keys.Pressed(ImGuiKey.Escape, VirtualKey.ESCAPE, Hotkeys.Modifiers(false, false, false)))
            return false;
        Lights.PlacementProblem(Lights.Placement!.Cancel());
        escapeRanFrame = ImGui.GetFrameCount();
        return true;
    }

    /// <summary>Escape closes the popup being drawn (ImGui leaves it open without keyboard navigation).</summary>
    internal void CloseOnEscape()
    {
        if (keys.Pressed(ImGuiKey.Escape, VirtualKey.ESCAPE, Hotkeys.Modifiers(false, false, false)))
            ImGui.CloseCurrentPopup();
    }

    private static string KeyText(PoseEditor editor, HotkeyAction action) => Hotkeys.Describe(editor.HotkeyOf(action), KeyName);

    internal static string KeyName(int key) => ((VirtualKey)key).GetFancyName();

    // ---- Pose files ----

    /// <summary>
    /// The pose file panel, the right pane's Pose file tab, with Import and Save on a strip. Import picks a source (Open for a .pose file of
    /// Brio's, Ktisis's or Anamnesis's, a .cmp or a .livepose; the menu beside it for the clipboard, another actor, the last import again and
    /// Brio's A-pose and T-pose; the library), shows what was read on a card (its name and status, the tool that saved it and its bones, what
    /// to know about the import, the bones the actor lacks folded), then the import's options (p2-map section 4) in Apply, Bones, Extras and a
    /// folded Advanced with the categories and the presets, which the live preview takes at once; Apply and Cancel, or Preview again, stay
    /// pinned under them. Save writes the actor's pose to a file in Brio's shape, with details, or to the clipboard, and keeps or restores the
    /// actor's stash. Apply on open is a setting (<see cref="SettingsWindow"/>). Options as Ktisis's import dialog
    /// (<c>Interface/Windows/Import/PoseImportDialog.cs</c>) and Brio's importer buttons offer them; the sources as Brio's pose menu
    /// (<c>UI/Controls/Stateless/FileUIHelpers.cs</c>).
    /// </summary>
    private void DrawImport(PoseEditor editor, ImportPreview import)
    {
        import.Seen();
        Ui.TabStrip("pose-file-view", PoseFileViewNames, ref poseFileView);
        ImGui.Spacing();
        var save = poseFileView == 1;
        // The footer's buttons stay in view under the options; nothing is kept for it while it has none.
        var footer = !save && (import.Previewing || import.Pending || import.File != null);
        var strength = footer && (import.Previewing || import.Pending);
        var reserve = footer ? (ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.Y) * (strength ? 2 : 1) + ImGui.GetStyle().ItemSpacing.Y + 1 : 0;
        if (ImGui.BeginChild("pose-file-body", new Vector2(0, -reserve)))
        {
            if (save)
                DrawPoseSave(import);
            else
            {
                DrawImportSource(editor, import);
                ImGui.Spacing();
                DrawImportOptions(editor, import);
            }
        }
        ImGui.EndChild();
        if (footer)
            DrawImportFooter(editor, import);
    }

    /// <summary>The source row (Open, the other sources' menu, the library), then what was read: loading, why it couldn't be, or its card.</summary>
    private void DrawImportSource(PoseEditor editor, ImportPreview import)
    {
        // A Make thumbnails run holds the panel: no other source until it ends.
        var making = import.MakingThumbnails;
        if (Ui.PrimaryButton("Open", FontAwesomeIcon.FolderOpen, !import.Loading && !making))
            dialogs.OpenFileDialog("Open pose", "Poses{.pose,.cmp,.livepose},Pose files{.pose},CMTool poses{.cmp},LivePose files{.livepose}", (ok, paths) =>
            {
                if (ok && paths.Count > 0)
                    import.Load(paths[0]);
            }, 1, import.Folder, false);
        Ui.Tooltip(making ? PoseThumbnailPlan.Running : "Open a .pose (Brio, Ktisis or Anamnesis), .cmp or .livepose file. It shows on the actor at once; Cancel takes it back.");
        ImGui.SameLine(0, ImGui.GetStyle().ItemInnerSpacing.X);
        if (Ui.IconButton("import-sources", FontAwesomeIcon.ChevronDown, making ? PoseThumbnailPlan.Running : "More pose sources",
                !import.Loading && !making))
            ImGui.OpenPopup("import-sources-menu");
        DrawImportSources(editor, import);
        UiHelpers.SameLineIfFits(IconTextWidth(FontAwesomeIcon.Images, "Library"));
        if (Ui.IconTextButton(FontAwesomeIcon.Images, "Library##import-library", "Pick a pose from the pose library.", enabled: Library != null))
            Library!.ShowPoses();

        ImGui.Spacing();
        if (import.Loading)
            Ui.Hint(import.Working ?? "Loading…");
        else if (import.Error is { } error)
            Ui.Banner("import-error", Severity.Error, error);
        else if (import.File is { } file)
            DrawFileCard(import, file);
        else if (import.Message is { } message)
            Ui.HintWrapped(message);
    }

    /// <summary>The other sources' menu: the clipboard, another actor's current pose, the actor's last import again, Brio's A-pose and T-pose.</summary>
    private void DrawImportSources(PoseEditor editor, ImportPreview import)
    {
        if (!ImGui.BeginPopup("import-sources-menu"))
            return;
        CloseOnEscape();
        if (ImGui.MenuItem("From clipboard"))
            import.Paste(ImGui.GetClipboardText() ?? string.Empty);
        Ui.Tooltip("Paste .pose text from the clipboard.");
        if (ImGui.BeginMenu("From actor"))
        {
            var any = false;
            for (var i = 0; i < actorIndices.Length; i++)
            {
                if (actorIndices[i] == editor.ActorIndex)
                    continue;
                any = true;
                if (ImGui.MenuItem(actorLabels[i]))
                    import.LoadActor(actorIndices[i]);
            }
            if (!any)
                Ui.Hint("No other actors.");
            ImGui.EndMenu();
        }
        ImagePoseUi.DrawMenu(ImagePose, References, dialogs);
        if (ImGui.MenuItem("Last import again", false, import.CanReapply))
            import.Reapply();
        Ui.Tooltip(import.CanReapply
            ? "Import this actor's last pose again, with the same options. The actor isn't moved again."
            : "This actor has no applied import yet.");
        ImGui.Separator();
        if (ImGui.MenuItem("A-pose"))
            import.LoadBuiltIn(BuiltInPoses.APose);
        Ui.Tooltip("A built-in A-pose: rotations only, body only.");
        if (ImGui.MenuItem("T-pose"))
            import.LoadBuiltIn(BuiltInPoses.TPose);
        Ui.Tooltip("A built-in T-pose: rotations only, body only.");
        ImGui.EndPopup();
    }

    /// <summary>
    /// The source read, on a card: its name with a chip for the open preview or the last thing that happened (all of it on hover), the tool that
    /// saved it and its bones, what to know about the import in the warning colour, and the bones the actor lacks, folded under their count.
    /// </summary>
    private void DrawFileCard(ImportPreview import, PoseFile file)
    {
        if (file != fileShown)
        {
            fileShown = file;
            var slots = ImportChoice.OtherSlots.Where(slot => file.SlotBones(slot).Count > 0).Select(slot => SlotChoice.Label(slot).ToLowerInvariant()).ToArray();
            fileText = $"{(file.Tool.Length > 0 ? $"{file.Tool} · " : "")}{file.Bones.Count} bones" +
                       $"{(slots.Length > 0 ? $", with the {string.Join(", ", slots)}" : "")}";
        }
        var p = Theme.Current.Palette;
        var scale = Theme.Current.Metrics.Scale;
        var pad = new Vector2(8, 6) * scale;
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var drawList = ImGui.GetWindowDrawList();
        // The card's fill goes under its content, drawn once the content's height is known.
        drawList.ChannelsSplit(2);
        drawList.ChannelsSetCurrent(1);
        ImGui.SetCursorScreenPos(start + pad);
        ImGui.BeginGroup();
        var wrap = ImGui.GetCursorPosX() + width - pad.X * 2;
        ImGui.AlignTextToFramePadding();
        using (Fonts.Heading())
            ImGui.TextUnformatted(import.Label ?? file.Tool);
        var chip = import.Previewing ? "Previewing" : import.Message is { } message ? Condensed(message) : null;
        if (chip != null)
        {
            ImGui.SameLine();
            ImGui.SetCursorPosX(MathF.Max(ImGui.GetCursorPosX(), wrap - ImGui.CalcTextSize(chip).X - 12 * scale));
            Ui.Badge(chip, import.Previewing ? p.Accent : p.Muted);
            if (!import.Previewing && import.Message != chip)
                Ui.Tooltip(import.Message!);
        }
        CardText(fileText, p.Muted, wrap);
        // The chip says Previewing then: what happened meanwhile (an Apply refused, a preset applied) shows in full.
        if (import.Previewing && import.Message is { } previewMessage)
            CardText(previewMessage, p.Text, wrap);
        if (import.Plan is { } plan)
            foreach (var note in plan.Notes)
                if (note != plan.MissingNote)
                    CardText(note, p.Warning, wrap);
        if (import.LeftOut is { } leftOut)
            CardText(leftOut, p.Warning, wrap);
        if (import.ModelProblem is { } modelProblem)
            CardText(modelProblem, p.Warning, wrap);
        if (import.Plan is { MissingBones.Count: > 0 } missing)
        {
            var count = missing.MissingBones.Count;
            bool open;
            using (Style.Override().Colour(ImGuiCol.Text, p.Warning))
                open = ImGui.TreeNode($"{count} {(count == 1 ? "bone" : "bones")} not on this actor###import-missing");
            if (open)
            {
                CardText(string.Join(", ", missing.MissingBones), p.Muted, wrap);
                ImGui.TreePop();
            }
        }
        ImGui.EndGroup();
        var end = new Vector2(start.X + width, ImGui.GetItemRectMax().Y + pad.Y);
        var rounding = Theme.Current.Metrics.FrameRounding;
        drawList.ChannelsSetCurrent(0);
        drawList.AddRectFilled(start, end, ImGui.GetColorU32(p.Panel), rounding);
        drawList.AddRect(start, end, ImGui.GetColorU32(p.Border), rounding, ImDrawFlags.None, 1f);
        drawList.ChannelsMerge();
        ImGui.SetCursorScreenPos(start with { Y = end.Y });
        ImGui.Dummy(new Vector2(width, 0));
    }

    /// <summary>A line of the file card in <paramref name="colour"/>, wrapped at the card's inner edge (<paramref name="wrap"/>, window-local).</summary>
    private static void CardText(string text, Vector4 colour, float wrap)
    {
        using var _ = Style.Override().Colour(ImGuiCol.Text, colour);
        ImGui.PushTextWrapPos(wrap);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
    }

    /// <summary>A message cut to its first sentence or clause, for the file card's chip: "Applied. Nothing changed." is "Applied".</summary>
    private static string Condensed(string message)
    {
        var sentence = message.IndexOf(". ", StringComparison.Ordinal);
        var clause = message.IndexOf(": ", StringComparison.Ordinal);
        var cut = new[] { sentence, clause, message.Length }.Where(at => at > 0).Min();
        return message[..cut].TrimEnd('.');
    }

    /// <summary>The width of a <see cref="Ui.PrimaryButton"/> or <see cref="Ui.IconTextButton"/> showing <paramref name="icon"/> and <paramref name="label"/>.</summary>
    private static float IconTextWidth(FontAwesomeIcon icon, string label)
    {
        float glyph;
        using (Fonts.Icons())
            glyph = ImGui.CalcTextSize(icon.ToIconString()).X;
        return UiHelpers.ButtonWidth(label) + ImGui.GetStyle().ItemInnerSpacing.X + glyph;
    }

    /// <summary>
    /// The import's footer, pinned under the options: the actor's name, then Cancel and Apply while the preview is open or starting (Apply
    /// once it shows), else Preview again for the source shown. The name is cut short so the buttons stay on its row.
    /// </summary>
    private void DrawImportFooter(PoseEditor editor, ImportPreview import)
    {
        ImGui.Separator();
        var open = import.Previewing || import.Pending;
        if (open)
        {
            using var run = Ui.Disabled(import.MakingThumbnails);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("Strength");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(-1);
            var percent = import.Strength * 100;
            if (ImGui.SliderFloat("##import-strength", ref percent, 0, 100, "%.0f%%", ImGuiSliderFlags.AlwaysClamp))
                import.SetStrength(percent / 100);
            Ui.Tooltip("How much of the pose to take. At 50% the actor ends up halfway between its own pose and the file's.");
        }
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var buttons = open
            ? UiHelpers.ButtonWidth("Cancel") + spacing + IconTextWidth(FontAwesomeIcon.Check, "Apply")
            : UiHelpers.ButtonWidth("Preview again");
        ImGui.AlignTextToFramePadding();
        var name = editor.Actor is { } actor ? Roster?.Row(actor.ObjectIndex)?.Shown ?? string.Empty : string.Empty;
        var room = ImGui.GetContentRegionAvail().X - buttons - spacing;
        if (ImGui.CalcTextSize(name).X > room)
        {
            while (name.Length > 0 && ImGui.CalcTextSize(name + "…").X > room)
                name = name[..^1];
            name = name.Length > 0 ? name + "…" : string.Empty;
        }
        Ui.Muted(name);
        Ui.AlignRight(buttons);
        // The run's preview is its own: the browser's Stop ends it.
        using var making = Ui.Disabled(import.MakingThumbnails);
        if (open)
        {
            if (ImGui.Button("Cancel##import-cancel"))
                import.Cancel();
            Ui.Tooltip("Return to the pose from before the preview.");
            ImGui.SameLine();
            if (Ui.PrimaryButton("Apply", FontAwesomeIcon.Check, import.Previewing))
                import.Apply();
            Ui.Tooltip("Keep the imported pose.");
        }
        else
        {
            if (ImGui.Button("Preview again"))
                import.Restart();
            Ui.Tooltip("Show the file's pose on the actor again.");
        }
    }

    /// <summary>
    /// The Save view: the actor's pose to a .pose file in Brio's shape, with details, or to the clipboard; then the actor's stash, and what
    /// happened last. An open preview is the pose applied: it is saved as it shows, and a stash keeps it first.
    /// </summary>
    private void DrawPoseSave(ImportPreview import)
    {
        Ui.SectionHeader("Save the actor's pose");
        // During a Make thumbnails run the pose shown is a library pose passing through: nothing is saved or stashed.
        var making = import.MakingThumbnails;
        if (Ui.PrimaryButton("Save", FontAwesomeIcon.Save, !making))
            dialogs.SaveFileDialog("Save pose", "Pose files{.pose}", "Pose", PoseFiles.Extension, (ok, file) =>
            {
                if (ok)
                    exportProblem = import.Export(file);
            }, import.Folder, false);
        Ui.Tooltip(making ? PoseThumbnailPlan.Running : "Save the pose as a .pose file.");
        UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth("With details…"));
        using (Ui.Disabled(Details == null || making))
            if (ImGui.Button("With details…"))
            {
                exportProblem = null;
                Details!.ShowExport();
            }
        Ui.Tooltip(making ? PoseThumbnailPlan.Running : "Save with an author, version, tags, description and thumbnail.");
        UiHelpers.SameLineIfFits(ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.X);
        if (Ui.IconButton("export-copy", FontAwesomeIcon.Copy, making ? PoseThumbnailPlan.Running : "Copy the pose to the clipboard.", !making))
        {
            if (import.ClipboardText(out var problem) is { } text)
                ImGui.SetClipboardText(text);
            exportProblem = problem;
        }

        ImGui.Spacing();
        Ui.SectionHeader("Stash", "Kept until GPose ends");
        using (Ui.Disabled(making))
            if (ImGui.Button("Stash edits"))
            {
                exportProblem = null;
                import.StashEdits();
            }
        Ui.Tooltip("Keep the actor's current edits for later.");
        UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth("Restore"));
        using (Ui.Disabled(!import.HasStash || making))
            if (ImGui.Button("Restore##restore-stash"))
            {
                exportProblem = null;
                import.LoadStash();
            }
        Ui.Tooltip("Replace the actor's edits with the stashed ones.");
        if (import.Message is { } message)
        {
            ImGui.Spacing();
            Ui.HintWrapped(message);
        }
        if (exportProblem != null)
            Ui.Banner("export-error", Severity.Error, exportProblem);
    }

    /// <summary>The importer presets: the built-in ones and the saved, to apply, save the options as, rename and delete (asked first).</summary>
    private void DrawImportPresets(ImportPreview import)
    {
        Ui.SectionHeader("Presets");
        var names = ImportPresets.Names(import.Presets);
        importPresetIndex = Math.Clamp(importPresetIndex, 0, names.Length - 1);
        var picked = names[importPresetIndex];
        var builtIn = ImportPresets.IsBuiltIn(picked);
        ImGui.SetNextItemWidth(160 * Theme.Current.Metrics.Scale);
        Ui.Combo("##import-preset", ref importPresetIndex, names);
        ImGui.SameLine();
        if (Ui.IconButton("import-preset-apply", FontAwesomeIcon.Check, "Apply preset"))
            import.ApplyPreset(picked);
        ImGui.SameLine();
        if (Ui.IconButton("import-preset-delete", FontAwesomeIcon.Trash, builtIn ? "Built-in presets can't be deleted." : "Delete preset", !builtIn, danger: true))
            ImGui.OpenPopup("import-preset-delete-confirm");
        if (!builtIn && UiHelpers.ConfirmPopup("import-preset-delete-confirm", $"Delete the import preset {picked}?", "Delete", CloseOnEscape))
            import.DeletePreset(picked);
        ImGui.SetNextItemWidth(160 * Theme.Current.Metrics.Scale);
        ImGui.InputTextWithHint("##import-preset-name", "Preset name", ref importPresetName, 64);
        var nameProblem = ImportPresets.Problem(importPresetName);
        ImGui.SameLine();
        var replaces = import.Presets.ContainsKey(importPresetName.Trim());
        var saves = Ui.IconButton("import-preset-save", FontAwesomeIcon.Save, replaces ? "Replace the preset with this name." : "Save the options as a preset.",
            nameProblem == null);
        if (saves && replaces)
            ImGui.OpenPopup("import-preset-replace");
        if (UiHelpers.ConfirmPopup("import-preset-replace", $"Replace the import preset {importPresetName.Trim()}?", "Replace", CloseOnEscape) || saves && !replaces)
        {
            var saved = import.SavePreset(importPresetName);
            importPresetIndex = Array.IndexOf(ImportPresets.Names(import.Presets), saved);
            importPresetName = string.Empty;
            importPresetProblem = null;
        }
        ImGui.SameLine();
        if (Ui.IconButton("import-preset-rename", FontAwesomeIcon.Edit, builtIn ? "Built-in presets can't be renamed." : "Rename the chosen preset to this name.",
                !builtIn && nameProblem == null))
        {
            importPresetProblem = import.RenamePreset(picked, importPresetName);
            if (importPresetProblem == null)
            {
                importPresetIndex = Array.IndexOf(ImportPresets.Names(import.Presets), importPresetName.Trim());
                importPresetName = string.Empty;
            }
        }
        if (importPresetProblem != null)
            Ui.HintWrapped(importPresetProblem);
    }

    /// <summary>
    /// The import's options in sections: Apply (the components), Bones (the whole pose, the body, the face or the selected bones), Extras (the
    /// weapons, prop and ornament, and the actor transform), and a folded Advanced (the ears, the face guard, the categories and the presets)
    /// that names what differs from the defaults while folded. A change makes new options, which the preview takes at once.
    /// </summary>
    private void DrawImportOptions(PoseEditor editor, ImportPreview import)
    {
        if (import.Reapplied)
            Ui.HintWrapped("Using the last import's options. Changes here aren't saved.");
        var options = import.Options;
        var next = options;
        var style = ImGui.GetStyle();
        float BoxWidth(string label) => ImGui.GetFrameHeight() + style.ItemInnerSpacing.X + ImGui.CalcTextSize(label).X;
        // A source that fixes some options (a .cmp, the A-pose and the T-pose) shows the ones it runs with, unchangeable, and says why.
        var forced = import.Source?.Forced;
        var shown = import.Source?.Effective(options) ?? options;
        bool rotation = shown.Rotation, position = import.Plan?.Positions ?? shown.Position ?? true, scale = shown.Scale;
        Ui.SectionHeader("Apply");
        using (Ui.Disabled(forced != null))
        {
            if (Ui.Checkbox("Rotation", ref rotation))
                next = next with { Rotation = rotation };
            UiHelpers.SameLineIfFits(BoxWidth("Position"));
            if (Ui.Checkbox("Position", ref position))
                next = next with { Position = position };
            Ui.Tooltip(forced ?? (options.Position == null
                ? "Automatic. Skip positions if the body proportions differ and the pose can't be fitted."
                : "Set by hand. Click the wand to go back to automatic."));
            if (options.Position != null && forced == null)
            {
                ImGui.SameLine();
                if (Ui.IconButton("import-position-auto", FontAwesomeIcon.Magic, "Reset Position to automatic."))
                    next = next with { Position = null };
            }
            UiHelpers.SameLineIfFits(BoxWidth("Scale"));
            if (Ui.Checkbox("Scale", ref scale))
                next = next with { Scale = scale };
        }
        if (forced != null)
            Ui.HintWrapped(forced);
        else if (import.Source?.Live == null && shown.Mode != ImportMode.Face)
        {
            var fit = shown.FitToBody;
            if (Ui.Checkbox("Fit to body", ref fit))
                next = next with { FitToBody = fit };
            Ui.Tooltip("When proportions differ, keep this actor's joint spacing and body scales. Turn this off and enable Position to load the original positions.");
        }

        // One strip of Whole, Body, Face and Selected. A built-in pose fixes the body: it shows, unchangeable, and a click on the modes only
        // leaves Selected. Options of selected bones with another mode show as Selected until a segment is clicked.
        ImGui.Spacing();
        Ui.SectionHeader("Bones");
        var builtIn = import.Source?.BodyOnly == true;
        var part = options.SelectedBones ? -1 : (int)shown.Mode;
        var selected = options.SelectedBones ? 0 : -1;
        var bonesStart = ImGui.GetCursorScreenPos();
        using (Ui.Disabled(builtIn && !options.SelectedBones))
            if (Ui.TabStrip("import-parts", ImportPartNames, ref part))
                next = builtIn ? next with { SelectedBones = false } : next with { Mode = (ImportMode)part, SelectedBones = false };
        ImGui.SameLine(0, 0);
        if (Ui.TabStrip("import-selected", ImportSelectedName, ref selected))
            next = next with { Mode = ImportMode.All, SelectedBones = true };
        UiHelpers.SegmentTips(bonesStart, ImportBoneNames, ImportBoneTips);
        if (options.SelectedBones)
        {
            bool descendants = options.Descendants, anchors = options.Anchors;
            if (Ui.Checkbox("Include child bones", ref descendants))
                next = next with { Descendants = descendants };
            if (Ui.Checkbox("Anchor groups", ref anchors))
                next = next with { Anchors = anchors };
            Ui.Tooltip("The top bone of each selected group keeps its position and only rotates.");
        }

        // Brio's weapon, prop and ornament switches and its import transform button; a source that fixes the options shows them off.
        ImGui.Spacing();
        Ui.SectionHeader("Extras");
        Ui.Tooltip("The weapons, prop and ornament apply to the actor's own when it has them out.");
        bool weapons = shown.Weapons, prop = shown.Prop, ornament = shown.Ornament, transform = shown.ModelTransform;
        using (Ui.Disabled(forced != null))
        {
            if (Ui.Checkbox("Weapons", ref weapons))
                next = next with { Weapons = weapons };
            Ui.Tooltip("Main hand and off hand together.");
            UiHelpers.SameLineIfFits(BoxWidth("Prop"));
            if (Ui.Checkbox("Prop", ref prop))
                next = next with { Prop = prop };
            UiHelpers.SameLineIfFits(BoxWidth("Ornament"));
            if (Ui.Checkbox("Ornament", ref ornament))
                next = next with { Ornament = ornament };
            if (Ui.Checkbox("Move actor like the file", ref transform))
                next = next with { ModelTransform = transform };
            Ui.Tooltip("Move, rotate and scale the actor by as much as the file's actor was moved.");
        }

        ImGui.Spacing();
        var advanced = ImGui.CollapsingHeader("Advanced###import-advanced");
        if (!advanced && AdvancedSummary(options) is { } summary)
        {
            // After the folded header's label, where ImGui puts it: past the arrow and the frame padding.
            var min = ImGui.GetItemRectMin();
            var max = ImGui.GetItemRectMax();
            var x = min.X + ImGui.GetFontSize() + style.FramePadding.X * 3 + ImGui.CalcTextSize("Advanced").X + style.ItemInnerSpacing.X * 2;
            ImGui.GetWindowDrawList().AddText(new Vector2(x, (min.Y + max.Y - ImGui.GetTextLineHeight()) / 2), ImGui.GetColorU32(Theme.Current.Palette.Muted), summary);
        }
        if (advanced)
        {
            bool ears = options.ExcludeEars, guard = options.FaceGuard;
            if (Ui.Checkbox("Exclude ears", ref ears))
                next = next with { ExcludeEars = ears };
            if (Ui.Checkbox("Face guard", ref guard))
                next = next with { FaceGuard = guard };
            Ui.Tooltip("Exclude the face and head when only one of the file and the actor has a Dawntrail face.");
            if (ImGui.TreeNode("Categories##import-categories"))
            {
                Ui.Hint("Unticked categories are excluded.");
                foreach (var category in editor.Filter.Categories)
                {
                    if (category.IsGroup || !editor.Filter.Offered(category))
                        continue;
                    var on = !options.LeftOut.Contains(category.Id);
                    ImGui.PushID(category.Id);
                    if (Ui.Checkbox(category.Name, ref on))
                        next = next with { LeftOut = on ? [.. next.LeftOut.Where(id => id != category.Id)] : [.. next.LeftOut, category.Id] };
                    ImGui.PopID();
                }
                ImGui.TreePop();
            }
            ImGui.Spacing();
            DrawImportPresets(import);
        }
        if (next != options)
            import.SetOptions(next);
    }

    /// <summary>The Advanced options that differ from the defaults, for its folded header ("face guard off"); null when none does.</summary>
    private static string? AdvancedSummary(ImportOptions options)
    {
        var changed = new List<string>();
        if (options.ExcludeEars != DefaultImport.ExcludeEars)
            changed.Add("ears excluded");
        if (options.FaceGuard != DefaultImport.FaceGuard)
            changed.Add(options.FaceGuard ? "face guard on" : "face guard off");
        if (!options.LeftOut.ToHashSet().SetEquals(DefaultImport.LeftOut))
            changed.Add("categories changed");
        return changed.Count > 0 ? string.Join(", ", changed) : null;
    }
}
