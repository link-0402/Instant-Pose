using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Plugin.Services;
using InstantPose.Camera;
using InstantPose.Game;
using InstantPose.Posing;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>One bone's dot on the bone map as last drawn: the bone, its picture, its place on the screen, and whether it is a handle.</summary>
internal readonly record struct MapSpot(Bone Bone, string Section, Vector2 At, bool Handle);

/// <summary>
/// The posing window, laid out after Instant Edit's Bones window (<c>Ui/BonesWindow.cs</c>, <c>Ui/Timeline/BonesPanel.cs</c>
/// and <c>Ui/Timeline/BoneEditor.cs</c>): the GPose actor, undo and redo on top, then a wrapping row of the pose's actions (Reset, Mirror
/// pose, Natural joints, Hands, the freezes) and the overlay and selection row; the bone map (Brio's art, the body's pictures or the face's)
/// or the bone list with its search on the left; on the right the Gizmo and Pose file tabs: Gizmo shows the gizmo's choices, then the primary
/// bone's rotation ball and value fields, then folded sections for the actor's own place, turn and scale, its gaze (<see cref="ActorGazes"/>),
/// face expression, status effects (<see cref="ActorStatuses"/>) and spawn; Pose file the pose file panel. The last action's report sits under
/// both panes. A slot picker poses a weapon, the prop or the ornament instead of the body. The
/// Filter menu holds Brio's bone categories, the NSFW switch and the saved presets. Since U2 there are no tabs: the Scene window
/// (<see cref="SceneWindow"/>) lists the scene and the body shows the editor of what is picked there (<see cref="Pick"/>): the actor's pose and
/// sections (with its spawn's details and companion), a prop (<see cref="PropPanel"/>), a light or the world lights (<see cref="LightPanel"/>),
/// the camera (<see cref="CameraPanel"/>), the world (<see cref="WorldPanel"/>), the actor presets (<see cref="PresetPanel"/>) or the scene file
/// view (<see cref="SceneSaver"/>, <see cref="SceneLoadPanel"/>). The header opens the Scene window, the library, the reference images and the
/// settings (<see cref="SettingsWindow"/>). Every edit goes through <see cref="PoseEditor"/>, as the overlay's and the Bridge tool's do.
/// </summary>
internal sealed class PosingWindow : ToolWindow
{
    private const string ReferencesPopup = "reference-images";
    private static readonly string[] AxesNames = ["Bone axes", "Actor axes"];
    private static readonly string[] AxesTips = ["The gizmo moves along the bone's own axes.", "The gizmo moves along the actor's axes."];
    private static readonly string[] BallAxesTips = ["The ball turns around the bone's own axes.", "The ball turns around the actor's axes."];
    private static readonly string[] OverlayNames = ["Off", "Selected", "All"];
    private static readonly string[] OverlayTips = ["Hide the dots and the gizmo.", "Show the gizmo and the selected bones' dots.", "Show the gizmo and every bone's dot."];
    // The left pane's one strip: the map's body and face, then the bone list.
    private static readonly string[] BoneViewNames = ["Body", "Face", "Hair", "All bones"];
    private static readonly string[] MapPages = ["body", "face", "hair"];
    private static readonly string LockGlyph = FontAwesomeIcon.Lock.ToIconString();
    private static readonly string[] HandSideNames = ["Left", "Right", "Both"];
    private static readonly string[] HandShapeNames = [.. HandShapes.Order.Select(id => HandShapes.BuiltIn[id].Name)];
    // The right pane's tabs: the bone editor with the actor's sections, or the pose file panel (ImportShown).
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
    private static readonly string[] GazeModeNames = ["Off", "Camera", "Position", "Actor"];
    private static readonly string[] GazeModeTips = ["No gaze: the game's pose.", "Follow the camera.", "Look at a point in the world.", "Look at another actor."];

    private readonly ShortcutKeys keys;
    private readonly ITextureProvider textures;
    private readonly CameraPanel camera = new();
    private readonly ExpressionPanel expressions = new();
    private readonly ReachPanel reach = new();
    private readonly WorldPanel world;
    private readonly LightPanel lights;
    // The header's reference images button was clicked: its popup opens in the content's scope.
    private bool openReferences;
    private string search = string.Empty;
    private bool ballHovered;

    // The actor picker's entries, made again when the tracked actors or the list's names change.
    private int[] actorIndices = [];
    private nint[] actorAddresses = [];
    private string[] actorLabels = [];
    private int actorNamesVersion = -1;
    // The Hide player names setting and which actors were players when the picker's labels were made.
    private (bool Hide, long Players) actorNamesHidden;

    // The Spawn section: the last companion change's problem, and the companion picker's search and the entries it finds, found again when it changes.
    private string? spawnProblem;
    private string companionSearch = string.Empty;
    private string? companionFoundFor;
    private CompanionEntry[] companionFound = [];
    // The actor presets, shown when Presets is picked.
    private readonly PresetPanel presets;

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
    private Bone? mapMenuBone;
    // The Hair page's column order, by each chain's first bone, and the skeleton it was taken on.
    private readonly Dictionary<Bone, float?> hairOrder = [];
    private Skeleton? hairOrderModel;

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

    // The actor's model fields: where the game has it while none is taken, held while one is.
    private Vector3 actorPosition;
    private Vector3 actorEuler;
    private Vector3 actorScale = Vector3.One;
    // An actor field was taken this frame.
    private bool actorFieldTaken;

    // The Gaze section: the actor it was last drawn for and why its last change was refused.
    private ActorId gazeFor;
    private string? gazeProblem;

    // The Status effects section: the actor it was last drawn for, why its last change was refused, and the picker's search, its filter and
    // the rows they find, found again when either changes.
    private ActorId statusFor;
    private string? statusProblem;
    private string statusSearch = string.Empty;
    private bool statusVfxOnly = true;
    private (string Search, bool VfxOnly, int Rows)? statusFoundFor;
    private StatusEntry[] statusFound = [];

    // Why the last freeze button click was refused, or null.
    private string? freezeProblem;

    // Escape went down while it closed a popup or cleared the selection: the window ignores it until it is let go.
    private bool escapeHeld;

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

    public PosingWindow(ShortcutKeys keys, ITextureProvider textures)
        : base("Instant Pose###instantpose-main", ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)
    {
        this.keys = keys;
        this.textures = textures;
        presets = new PresetPanel(CloseOnEscape);
        world = new WorldPanel(textures, CloseOnEscape);
        lights = new LightPanel(textures, CloseOnEscape, keys);
        Size = new Vector2(640, 660);
        SizeCondition = ImGuiCond.FirstUseEver;
        // Plugin adds the settings' cog after these.
        HeaderActions.Add(new HeaderAction(FontAwesomeIcon.Sitemap, "Scene", () => SceneWindow?.Toggle(), () => SceneWindow?.IsOpen == true));
        HeaderActions.Add(new HeaderAction(FontAwesomeIcon.Images, "Library", ToggleLibrary, () => Library?.IsOpen == true));
        HeaderActions.Add(new HeaderAction(FontAwesomeIcon.Image, "Reference images", () => openReferences = true));
    }

    /// <summary>What the body shows: the kind of part picked in the Scene window (U2). The actor's pose by default.</summary>
    public ScenePick Pick
    {
        get => pick;
        set
        {
            // A place gizmo belongs to the editor shown: another pick hides it.
            if (value != pick)
                Places.Clear();
            pick = value;
        }
    }

    private ScenePick pick = ScenePick.Actor;

    /// <summary>The Scene window, once the posing core has started.</summary>
    public SceneWindow? SceneWindow { get; set; }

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

    /// <summary>The .chara file actions (Save scene and the Bridge), once the posing core has started.</summary>
    public CharaFileActions? Charas { get; set; }

    /// <summary>The MCDF file actions (the Bridge, and the folder the scene loader's Pick file... opens in); null until the posing core starts.</summary>
    public McdfFileActions? Mcdf { get; set; }

    /// <summary>The scene Save and Save as (the Scene window's top row, the scene file view); null until the posing core starts.</summary>
    public SceneSaver? Scene { get; set; }

    /// <summary>The scene loader (P8.3a; its window is P8.3b); null until the posing core starts.</summary>
    public SceneLoading? SceneLoad { get; set; }

    /// <summary>The scene Load (the Scene window's top row, the scene file view); null until the posing core starts.</summary>
    public SceneLoadPanel? SceneLoadPanel { get; set; }

    /// <summary>The reference images, which the header's button opens; null until the posing core starts.</summary>
    public ReferenceImageWindows? References { get; set; }

    /// <summary>Instant Pose's own IPC (P8.6), whose switch the Settings window shows; null until the posing core starts.</summary>
    public PoseIpc? Ipc { get; set; }

    /// <summary>The other plugins (P8.7a): the Allow switches and status lines on the Settings window, and the Brio and Ktisis banner; null until the posing core starts.</summary>
    public OtherPlugins? OtherPlugins { get; set; }

    /// <summary>The button that opens this window again in GPose (P9.2), whose switch the Settings window shows; null until the posing core starts.</summary>
    public ReopenButton? Reopen { get; set; }

    /// <summary>Whether a Bridge test holds the settings, so no change to them is saved (<see cref="SettingsHold{T}"/>).</summary>
    public Func<bool>? SettingsHeld { get; init; }

    /// <summary>Opens the window and the Scene window on the scene file view, where a scene opened from the library shows its load options.</summary>
    public void ShowScene()
    {
        IsOpen = true;
        if (SceneWindow != null)
            SceneWindow.IsOpen = true;
        Pick = ScenePick.SceneFile;
    }

    /// <summary>Opens the window on the actor's pose with the pose file panel's Import view shown, its Apply and Cancel with it (the library, the Bridge tool).</summary>
    public void ShowImport()
    {
        IsOpen = true;
        Pick = ScenePick.Actor;
        importShown = true;
        poseFileView = 0;
    }

    private void ToggleLibrary()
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
    public bool LightsShown => Pick is ScenePick.Light or ScenePick.WorldLights;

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

    public override void OnClose()
    {
        Editor?.FieldEnd();
        Editor?.ModelEnd();
        Editor?.ExpressionEnd();
        Editor?.BallEnd();
        // A gizmo drag the window's closing stops drawing ends too, as Instant Edit's EndGizmo ends one.
        Editor?.GizmoEnd();
        // An import's preview ends with the window, the pose kept as one undo step.
        Import?.Close();
        Editor?.Release();
    }

    protected override void DrawContent()
    {
        DrawWindow();
        dialogs.Draw();
        // A field let go with none taken since (a Tab takes the next box, this frame or the next) ends its gesture, whatever drew.
        if (fieldRelease.Ends(ImGui.GetFrameCount()))
            Editor?.FieldEnd();
        // A model change whose field stopped drawing while taken (the Actor header folded, another pick) ends too; the place gizmo's drag ends its own.
        if (!actorFieldTaken && !Places.Dragging && Editor?.ModelEditing == true)
            Editor.ModelEnd();
        actorFieldTaken = false;
        expressions.EndUntaken(Editor);
    }

    private void DrawWindow()
    {
        if (StartError != null)
        {
            Ui.Banner("start-error", Severity.Error, StartError);
            return;
        }
        var editor = Editor;
        if (editor == null)
        {
            Ui.EmptyState(FontAwesomeIcon.Child, "Loading…");
            return;
        }
        // Escape closes the open popup (with the window in front), and on the actor's pose runs the action bound to it (clearing the
        // selection) when that fires, with the window or the game in front (HotkeysListen): it mustn't close the window as well, nor reach
        // the game (GPose would end), on any frame it stays held after it did one of those. The game's Escape is taken on those frames
        // whatever has the keyboard; on every other frame it closes the window as usual.
        var escapeDown = ShortcutKeys.Down(VirtualKey.ESCAPE);
        var popupOpen = ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopupId | ImGuiPopupFlags.AnyPopupLevel);
        var guarded = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows) && popupOpen ||
                      Pick == ScenePick.Actor && HotkeysListen(editor).Listening && !popupOpen && !ImGui.IsAnyItemActive() &&
                      Hotkeys.EscapeFires(editor.HotkeyTable, editor.Selection.Count > 0);
        escapeHeld = escapeDown && (escapeHeld || guarded);
        RespectCloseHotkey = !(guarded || escapeHeld);
        if (!RespectCloseHotkey)
            keys.Withhold(VirtualKey.ESCAPE);
        // With the window in front and nothing taking text, a flying free camera's keys still move it, and the cutscene's keys still run.
        if (ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows) && !ImGui.GetIO().WantTextInput && !ImGui.IsAnyItemActive())
        {
            FreeKeys?.WindowHasKeyboard();
            Cutscene?.WindowHasKeyboard();
        }
        // While Brio or Ktisis is loaded (p8-map decision 10): they pose the same bones and camera; nothing switches either off.
        if (OtherPlugins?.Banner is { } banner)
            Ui.Banner("posing-plugins", banner.Warning ? Severity.Warning : Severity.Info, banner.Text);
        var session = editor.Session;
        Subtitle = PickedName(editor);
        DrawReferences();
        if (Pick == ScenePick.Actor)
        {
            DrawPose(editor);
            return;
        }
        // The posed actor still moves on when its own goes, whatever shows.
        editor.Refresh();
        if (ImGui.BeginChild("picked", Vector2.Zero))
        {
            switch (Pick)
            {
                case ScenePick.Prop:
                    Props?.Draw(session, editor, Places);
                    break;
                case ScenePick.Light:
                    lights.Draw(session, Roster, editor);
                    break;
                case ScenePick.WorldLights:
                    lights.DrawWorldLights(session);
                    break;
                case ScenePick.Camera:
                    camera.Draw(session, FreeKeys, editor.HotkeyTable, Roster, Cutscene, dialogs, editor, Places);
                    break;
                case ScenePick.World:
                    world.Draw(session);
                    break;
                case ScenePick.Presets:
                    // Presets are made and edited anywhere; they spawn only in GPose.
                    if (Roster != null)
                        presets.Draw(session, Roster);
                    break;
                case ScenePick.SceneFile:
                    DrawSceneFile(session);
                    break;
                case ScenePick.LightFolder:
                    SceneWindow?.LightFolders.Draw(session, Roster);
                    break;
                default:
                    Ui.EmptyState(FontAwesomeIcon.Sitemap, "Nothing picked", "Pick an item in the Scene window.");
                    break;
            }
        }
        ImGui.EndChild();
    }

    /// <summary>The header's name for what is picked; null for nothing.</summary>
    private string? PickedName(PoseEditor editor)
    {
        var session = editor.Session;
        return Pick switch
        {
            ScenePick.Actor => editor.Actor is { } actor ? Roster?.Row(actor.ObjectIndex)?.Shown : null,
            ScenePick.Prop => session.Props.Views.FirstOrDefault(view => view.Id == Props?.Picked)?.Label,
            ScenePick.Light => lights.Picked is { } pick
                ? pick.Id is { } id ? session.Lights.Views.FirstOrDefault(view => view.Id == id)?.Label : LightList.CameraLabel(pick.Camera!.Value)
                : null,
            ScenePick.Camera => session.Cameras.Current.Name,
            ScenePick.World => "World",
            ScenePick.WorldLights => "World lights",
            ScenePick.Presets => "Actor presets",
            ScenePick.SceneFile => "Scene file",
            _ => null,
        };
    }

    /// <summary>The scene file view: a Save as's capture and the load's options, progress and report; an empty state while there is none.</summary>
    private void DrawSceneFile(PoseSession session)
    {
        var capture = Scene?.HasCapture == true;
        var load = SceneLoadPanel?.HasContent == true;
        if (!capture && !load)
        {
            Ui.EmptyState(FontAwesomeIcon.FileImport, "No scene file", "Save or load a scene with the buttons at the top of the Scene window.");
            return;
        }
        if (!session.GPose.IsGPosing)
            Ui.Banner("scene-file-gpose", Severity.Info, "Scenes need GPose.");
        if (capture)
            Scene!.DrawCapture(dialogs);
        if (load)
        {
            if (capture)
                ImGui.Spacing();
            SceneLoadPanel!.Draw(dialogs);
        }
    }

    /// <summary>The header's reference images popup, opened in the content's scope.</summary>
    private void DrawReferences()
    {
        if (openReferences)
        {
            ImGui.OpenPopup(ReferencesPopup);
            openReferences = false;
        }
        var scale = Theme.Current.Metrics.Scale;
        ImGui.SetNextWindowSizeConstraints(new Vector2(320 * scale, 0), new Vector2(520 * scale, 600 * scale));
        if (!ImGui.BeginPopup(ReferencesPopup))
            return;
        CloseOnEscape();
        if (References is { } references)
            references.DrawSection(dialogs);
        else
            Ui.Hint("Loading…");
        ImGui.EndPopup();
    }

    private void DrawPose(PoseEditor editor)
    {
        editor.Refresh();
        HandleKeys(editor);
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
        var status = editor.LastGesture;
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
        // The right pane: the Gizmo and Pose file tabs, kept in view, over the bone editor and the actor's sections or the pose file panel.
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
                // The bone editor first, so the actor's folded sections never push it out of view.
                DrawEditor(editor);
                ImGui.Spacing();
                reach.Draw(editor);
                DrawActorSection(editor);
                DrawGazeSection(editor);
                expressions.Draw(editor);
                DrawStatusSection(editor);
                DrawSpawnSection(editor);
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
    /// Hands menu and the freezes), wrapping onto another row when the window is narrow.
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

        if (MenuButton("Reset##reset-open", editor.CanChange))
            ImGui.OpenPopup("reset-menu");
        DrawResetMenu(editor);
        SameLineIfFits(ButtonWidth("Mirror pose"));
        using (Ui.Disabled(!editor.CanChange))
            if (ImGui.Button("Mirror pose##mirror-pose"))
                editor.MirrorPose();
        Ui.Tooltip("Swap left and right. The face and hair keep their edits.");
        SameLineIfFits(ButtonWidth("Natural joints"));
        using (Ui.Disabled(!editor.CanChange))
            if (ImGui.Button("Natural joints##natural-joints"))
                editor.NaturalJoints();
        Ui.Tooltip("Straighten joints bent past a natural range. Uses the selected bones, or the body minus hands.");
        SameLineIfFits(MenuButtonWidth("Hands"));
        if (MenuButton("Hands##hands-open", editor.CanChange))
            ImGui.OpenPopup("hand-menu");
        DrawHandMenu(editor);
        DrawFreezes(editor);
    }

    /// <summary>
    /// The freeze buttons, on the actions row: Freeze actor is GPose's own Pause on the chosen actor (Shift+click: every actor), Freeze physics
    /// stops hair and cloth physics on everyone (<see cref="PhysicsFreeze"/>). A refusal shows under the row.
    /// </summary>
    private void DrawFreezes(PoseEditor editor)
    {
        SameLineIfFits(ButtonWidth("Freeze actor"));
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
        SameLineIfFits(ButtonWidth("Freeze physics"));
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
        for (var i = 0; i < actors.Count; i++)
            if (actors[i].IsPlayer)
                players |= 1L << (i & 63);
        var hidden = (session.HidePlayerNames, players);
        if (!SameActors(actors) || actorNamesVersion != names.Version || actorNamesHidden != hidden)
        {
            actorIndices = actors.Select(a => a.ObjectIndex).ToArray();
            actorAddresses = actors.Select(a => a.Address).ToArray();
            actorLabels = actors.Select(session.PickerLabel).ToArray();
            actorNamesVersion = names.Version;
            actorNamesHidden = hidden;
        }
        var index = Array.IndexOf(actorIndices, actor.ObjectIndex);
        ImGui.SetNextItemWidth(width);
        using (Ui.Disabled(editor.Editing))
            if (Ui.Combo("##actor", ref index, actorLabels) && (uint)index < (uint)actorIndices.Length)
                editor.PickActor(actorIndices[index]);
        if (editor.Editing)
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

    /// <summary>The overlay and selection row: the overlay mode, the Select and Filter menus, Only moved and the selection's count; it wraps when narrow.</summary>
    private void DrawTools(PoseEditor editor)
    {
        var overlay = (int)editor.OverlayMode;
        Ui.Hint("Overlay");
        Ui.Tooltip("The dots and gizmo drawn on the actor.");
        ImGui.SameLine();
        var overlayStart = ImGui.GetCursorScreenPos();
        if (Ui.TabStrip("overlay", OverlayNames, ref overlay))
            editor.OverlayMode = (BoneOverlayMode)overlay;
        SegmentTips(overlayStart, OverlayNames, OverlayTips);

        SameLineIfFits(MenuButtonWidth("Select"));
        if (MenuButton("Select##select-open"))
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
        SameLineIfFits(MenuButtonWidth("Filter"));
        if (MenuButton("Filter##filter-open"))
            ImGui.OpenPopup("filter-menu");
        Ui.Tooltip("Bone categories shown in the list and on the actor.");
        DrawFilterMenu(editor);
        var style = ImGui.GetStyle();
        SameLineIfFits(ImGui.GetFrameHeight() + style.ItemInnerSpacing.X + ImGui.CalcTextSize("Only moved").X);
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
        SameLineIfFits(ImGui.CalcTextSize(selectionText).X + style.ItemSpacing.X + ImGui.GetFontSize());
        Ui.Hint(selectionText);
        Ui.HelpTip("Click a bone to select it. Ctrl+click adds or removes it, Shift+click adds its child bones.");
    }

    // ---- Row helpers ----

    /// <summary>The next item on the same row when <paramref name="width"/> fits in what is left of it, else at the start of the next row.</summary>
    private static void SameLineIfFits(float width)
    {
        ImGui.SameLine();
        if (ImGui.GetContentRegionAvail().X < width)
            ImGui.NewLine();
    }

    /// <summary>The width of an <c>ImGui.Button</c> showing <paramref name="label"/>.</summary>
    private static float ButtonWidth(string label) => ImGui.CalcTextSize(label).X + ImGui.GetStyle().FramePadding.X * 2;

    /// <summary>The width of a <see cref="MenuButton"/> showing <paramref name="label"/>.</summary>
    private static float MenuButtonWidth(string label)
    {
        float caret;
        using (Fonts.Icons())
            caret = ImGui.CalcTextSize(FontAwesomeIcon.CaretDown.ToIconString()).X;
        return ButtonWidth(label) + ImGui.GetStyle().ItemInnerSpacing.X + caret;
    }

    /// <summary>A button that opens a menu: its label, then a caret on the right. True on the frame it was clicked.</summary>
    private static bool MenuButton(string label, bool enabled = true)
    {
        var hash = label.IndexOf("##", StringComparison.Ordinal);
        var text = hash >= 0 ? label[..hash] : label;
        bool clicked;
        using (Style.Override().Var(ImGuiStyleVar.ButtonTextAlign, new Vector2(0, .5f)))
        using (Ui.Disabled(!enabled))
            clicked = ImGui.Button(label, new Vector2(MenuButtonWidth(text), 0));
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var p = Theme.Current.Palette;
        var caret = FontAwesomeIcon.CaretDown.ToIconString();
        using (Fonts.Icons())
        {
            var size = ImGui.CalcTextSize(caret);
            ImGui.GetWindowDrawList().AddText(new Vector2(max.X - ImGui.GetStyle().FramePadding.X - size.X, (min.Y + max.Y - size.Y) / 2),
                ImGui.GetColorU32(enabled ? p.Text : p.Disabled), caret);
        }
        return clicked;
    }

    /// <summary>
    /// Tooltips for each segment of the <see cref="Ui.TabStrip"/> just drawn from <paramref name="start"/>, sized as it sizes them: a tooltip
    /// after the strip reaches only its last segment.
    /// </summary>
    private static void SegmentTips(Vector2 start, string[] items, string[] tips)
    {
        if (!ImGui.IsWindowHovered())
            return;
        var mouse = ImGui.GetMousePos();
        if (mouse.Y < start.Y || mouse.Y >= start.Y + ImGui.GetFrameHeight())
            return;
        var padding = ImGui.GetStyle().FramePadding.X * 2;
        var x = start.X;
        for (var i = 0; i < items.Length; i++)
        {
            var width = ImGui.CalcTextSize(items[i]).X + padding;
            if (mouse.X >= x && mouse.X < x + width)
            {
                ShowTip(tips[i]);
                return;
            }
            x += width;
        }
    }

    /// <summary>A tooltip in <see cref="Ui.Tooltip"/>'s look, shown now.</summary>
    private static void ShowTip(string text)
    {
        var p = Theme.Current.Palette;
        using var _ = Style.Override()
            .Colour(ImGuiCol.PopupBg, p.Tooltip)
            .Colour(ImGuiCol.Border, p.TooltipBorder)
            .Colour(ImGuiCol.Text, p.Text)
            .Var(ImGuiStyleVar.WindowPadding, Theme.Current.Metrics.WindowPadding);
        ImGui.BeginTooltip();
        ImGui.TextUnformatted(text);
        ImGui.EndTooltip();
    }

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
        if (Ui.IconButton("preset-save", FontAwesomeIcon.Save, "Save the shown categories as a preset. Replaces one with the same name.",
                CategoryPresets.Problem(presetName) == null))
        {
            var saved = editor.SavePreset(presetName);
            presetIndex = Array.IndexOf(CategoryPresets.Names(editor.Presets), saved);
            presetName = string.Empty;
        }
        ImGui.EndPopup();
    }

    // ---- Bone map ----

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
        Bone? Spotted(string name) => model.FirstVisible(name) is { } bone && !editor.Filter.Gated(name) ? bone : null;

        var origin = ImGui.GetCursorScreenPos();
        var size = Vector2.Max(ImGui.GetContentRegionAvail(), Vector2.One);
        ImGui.InvisibleButton("##bone-map", size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight);
        var hovered = ImGui.IsItemHovered();
        var clicked = ImGui.IsItemClicked(ImGuiMouseButton.Left);
        var rightClicked = ImGui.IsItemClicked(ImGuiMouseButton.Right);
        var drawList = ImGui.GetWindowDrawList();

        List<PosePlacement> placements;
        if (mapPage == 1)
            placements = PoseMap.FaceLayout(PoseMap.FaceSection(PoseMap.Race(actor.Body.RaceCode, model.Partial(0)?.FileName), name => model.FirstVisible(name) != null), size);
        else
        {
            var (armor, toes, groin, tail) = PoseMap.Extras(name => Spotted(name) != null);
            placements = PoseMap.Layout(size, 8 * scale, armor, toes, groin, tail);
        }
        foreach (var placement in placements)
        {
            var min = origin + placement.Origin;
            var image = textures.GetFromManifestResource(typeof(PosingWindow).Assembly, PoseMap.Resource(placement.Section)).GetWrapOrEmpty();
            drawList.AddImage(image.Handle, min, min + placement.Section.Size * placement.Scale);
            mapSections.Add(placement.Section.Key);
            foreach (var spot in PoseMap.Place(placement.Section, false))
                if (Spotted(spot.Bone) is { } bone)
                    mapSpots.Add(new MapSpot(bone, placement.Section.Key, min + spot.Position * placement.Scale, spot.Handle));
        }
        var hover = hovered ? MapHit(mapSpots, ImGui.GetMousePos(), MapReach) : -1;

        // Lines first, from each dot to the nearest dot above it on the same picture.
        var placed = new Dictionary<(string, Bone), Vector2>();
        foreach (var spot in mapSpots)
            if (!spot.Handle)
                placed[(spot.Section, spot.Bone)] = spot.At;
        var primary = editor.PrimaryBone;
        var radius = 6 * scale;
        var lineColour = ImGui.GetColorU32(p.Muted with { W = .35f });
        var litColour = ImGui.GetColorU32(p.Accent with { W = .85f });
        foreach (var spot in mapSpots)
        {
            if (spot.Handle)
                continue;
            for (var parent = spot.Bone.Parent; parent != null; parent = parent.Parent)
            {
                if (!placed.TryGetValue((spot.Section, parent), out var above))
                    continue;
                var along = above - spot.At;
                if (along.LengthSquared() > radius * radius * 4)
                {
                    var step = Vector2.Normalize(along) * radius;
                    // A lit line: the bone moves with the primary bone.
                    var lit = BoneTree.IsBelow(spot.Bone, primary);
                    drawList.AddLine(spot.At + step, above - step, lit ? litColour : lineColour, (lit ? 2 : 1) * scale);
                }
                break;
            }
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
    /// The map's Hair page: the hair's bones (<see cref="HairChains"/>: any skeleton's, custom bones included) as chains of dots, one column
    /// each from the top down. The columns run across the head as the strands hung when the page first showed them, in a mirror as the body
    /// map shows the body (the actor's left on the left); a branch sits right of its chain and starts a row under the bone it forks from, with
    /// a line from it. Lines are lit below the primary bone. The
    /// dots look and answer as on the map; the page scrolls when the hair has more chains or bones than fit.
    /// </summary>
    private void DrawHair(PoseEditor editor, ActorPose actor)
    {
        var model = actor.Body.Model;
        var scale = Theme.Current.Metrics.Scale;
        var p = Theme.Current.Palette;
        MapDrawnFrame = ImGui.GetFrameCount();
        mapSpots.Clear();
        mapSections.Clear();
        var chains = HairChains.Build(model, bone => !editor.Filter.Gated(bone.Name));
        if (chains.Count == 0)
        {
            Ui.HintWrapped(model.Partial(0) is { Bones.Length: > 0 } ? "This skeleton has no hair bones." : "Loading the skeleton…");
            return;
        }
        mapSections.Add("hair");

        // Rows first, in build order (a chain before the chains forking from it); then the columns by where each chain starts across the head.
        var tops = new Dictionary<HairChain, int>(ReferenceEqualityComparer.Instance);
        var rowOf = new Dictionary<Bone, int>();
        var rows = 0;
        foreach (var chain in chains)
        {
            var top = chain.From != null && rowOf.TryGetValue(chain.From, out var above) ? above + 1 : 0;
            tops[chain] = top;
            for (var i = 0; i < chain.Bones.Count; i++)
                rowOf[chain.Bones[i]] = top + i;
            rows = Math.Max(rows, top + chain.Bones.Count);
        }
        // Where each chain starts across the head is taken once per hair (again when a chain is new), so posing a strand never moves the
        // columns under the mouse. The actor's left side is where its left upper arm is; on the left of the page, as in a mirror.
        if (hairOrderModel != model || chains.Any(chain => !hairOrder.ContainsKey(chain.Bones[0])))
        {
            hairOrder.Clear();
            hairOrderModel = null;
            if (editor.Live() is { } live)
            {
                float? Across(Bone bone) => live.TryGet(bone, out var transform) ? transform.Position.X : null;
                var leftward = model.FirstVisible("j_ude_a_l") is { } arm && Across(arm) is < 0f ? 1 : -1;
                foreach (var chain in chains)
                    hairOrder[chain.Bones[0]] = Across(chain.Bones[0]) * leftward;
                hairOrderModel = model;
            }
        }
        var columns = HairChains.Ordered(chains, bone => hairOrder.GetValueOrDefault(bone));

        if (!ImGui.BeginChild("hair-chains", Vector2.Zero, false, ImGuiWindowFlags.HorizontalScrollbar))
        {
            ImGui.EndChild();
            return;
        }
        var available = Vector2.Max(ImGui.GetContentRegionAvail(), Vector2.One);
        var pad = 10 * scale;
        var pitch = new Vector2(
            Math.Clamp((available.X - pad * 2) / columns.Count, 20 * scale, 44 * scale),
            Math.Clamp((available.Y - pad * 2) / rows, 20 * scale, 40 * scale));
        var radius = MathF.Min(6 * scale, MathF.Min(pitch.X, pitch.Y) * .3f);
        var origin = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##hair-map", Vector2.Max(available, new Vector2(columns.Count, rows) * pitch + new Vector2(pad * 2)),
            ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight);
        var hovered = ImGui.IsItemHovered();
        var clicked = ImGui.IsItemClicked(ImGuiMouseButton.Left);
        var rightClicked = ImGui.IsItemClicked(ImGuiMouseButton.Right);
        var drawList = ImGui.GetWindowDrawList();

        var at = new Dictionary<Bone, Vector2>();
        for (var column = 0; column < columns.Count; column++)
        {
            var chain = columns[column];
            for (var i = 0; i < chain.Bones.Count; i++)
            {
                var spot = origin + new Vector2(pad + pitch.X * (column + .5f), pad + pitch.Y * (tops[chain] + i + .5f));
                at[chain.Bones[i]] = spot;
                mapSpots.Add(new MapSpot(chain.Bones[i], "hair", spot, false));
            }
        }
        var hover = hovered ? MapHit(mapSpots, ImGui.GetMousePos(), MapReach) : -1;

        // Lines first: down each chain, and from a fork's bone to its branch's first dot.
        var primary = editor.PrimaryBone;
        var lineColour = ImGui.GetColorU32(p.Muted with { W = .5f });
        var litColour = ImGui.GetColorU32(p.Accent with { W = .85f });
        void Join(Vector2 from, Bone bone)
        {
            var to = at[bone];
            var along = to - from;
            if (along.LengthSquared() <= radius * radius * 4)
                return;
            var step = Vector2.Normalize(along) * radius;
            var lit = BoneTree.IsBelow(bone, primary);
            drawList.AddLine(from + step, to - step, lit ? litColour : lineColour, (lit ? 2 : 1) * scale);
        }
        foreach (var chain in columns)
        {
            if (chain.From != null && at.TryGetValue(chain.From, out var fork))
                Join(fork, chain.Bones[0]);
            for (var i = 1; i < chain.Bones.Count; i++)
                Join(at[chain.Bones[i - 1]], chain.Bones[i]);
        }
        for (var i = 0; i < mapSpots.Count; i++)
            MapDot(editor, drawList, mapSpots[i], radius, i == hover);
        MapAnswer(editor, hover, clicked, rightClicked);
        ImGui.EndChild();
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
        var same = model == treeModel && treeParts.Length == model.Partials.Count && treeFilter == shown;
        for (var p = 0; same && p < treeParts.Length; p++)
            same = treeParts[p] == model.Partials[p];
        if (same)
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
    /// The bone editor, split as Instant Edit's: the on-actor gizmo moves (its axes, IK and Pivot always shown), the rotation ball here turns.
    /// With a bone selected, its name, lock and mirror mode, then the ball with its own axes (sized so the fields under it stay in view) and
    /// the value fields, where scale is set.
    /// </summary>
    private void DrawEditor(PoseEditor editor)
    {
        ballHovered = false;
        Ui.SectionHeader("Move gizmo");
        Ui.Tooltip("The gizmo on the actor moves the bone. With IK, a hand, foot, hips or head pulls the body along. Rotate with the ball below.");
        var axesStart = ImGui.GetCursorScreenPos();
        var axes = (int)editor.Axes;
        if (Ui.TabStrip("axes", AxesNames, ref axes))
            editor.Axes = (GizmoAxes)axes;
        SegmentTips(axesStart, AxesNames, AxesTips);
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
        SegmentTips(ballAxesStart, AxesNames, BallAxesTips);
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
    /// Pivot box, the Hold boxes while a drag moves the hips, the head or a back bone, and the Bend slider while it drags a hand or a foot.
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
        if (choice.Ik && !editor.MotionFrozen)
            Ui.HintWrapped("Motion is running, so IK works from the pose at the drag's start. Use Freeze actor for a still pose.");
        if (editor.PrimarySkeleton is not { } skeleton || editor.PrimaryBone is not { } bone)
            return;
        if (choice.Holds != DragHold.None)
            DrawHolds(editor, skeleton, choice.Holds == DragHold.Head, choice.Holds == DragHold.Head ? bone.Name : PinChains.Head);
        if (!choice.Bends)
            return;
        Ui.Label("Bend");
        var bend = editor.DragBend;
        ImGui.SetNextItemWidth(MathF.Max(120 * Theme.Current.Metrics.Scale, ImGui.GetContentRegionAvail().X));
        if (ImGui.SliderFloat("##drag-bend", ref bend, -180, 180, "%.0f°", ImGuiSliderFlags.AlwaysClamp))
            editor.DragBend = Math.Clamp(bend, -180, 180);
        Ui.Tooltip("Rotates the knee or elbow around the limb while you drag. Ctrl+click to type a value.");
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
        if (result.Started)
            editor.BallBegin();
        if (result.Turn is { } step)
        {
            if (editor.BallDragging)
                editor.BallStep(step);
            else if (!RotationBall.Dragging)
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
            // A click elsewhere ends it now, so the gizmo or the ball that click takes can begin its own.
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                editor.FieldEnd();
            else
                fieldRelease.LetGo(ImGui.GetFrameCount());
        }
        if (ImGui.IsItemActive())
        {
            fieldRelease.Taken();
            if (ImGui.IsItemActivated() && !editor.FieldEditing)
                editor.FieldBegin();
        }
        if (changed && editor.FieldEditing)
            editor.FieldSet(fieldPosition, fieldEuler, fieldScale);
    }

    // ---- Keys ----

    /// <summary>
    /// The hotkeys (<see cref="Hotkeys"/>, Brio's action table polled as its <c>InputManagerService</c> does), while the window has focus, or
    /// the game has the keyboard in GPose (<see cref="Hotkeys.Listening"/>, so a bone clicked in the scene keeps them), and no field takes
    /// text: each bound key is asked about once a frame, and only when a binding on it matches the modifiers held, so a plain Z or Y stays
    /// the game's (as Instant Edit's Bones panel). With the game in front, a flying free camera's keys stay the camera's
    /// (<see cref="Hotkeys.YieldsToCamera"/>). The action runs through <see cref="PoseEditor.Run"/>.
    /// </summary>
    private void HandleKeys(PoseEditor editor)
    {
        // Clear selection's key, asked about while bones were selected, is the game's again once none is.
        if (Hotkeys.Unasked(editor.HotkeyTable, editor.Selection.Count > 0) is { } unasked)
            keys.Unask(unasked);
        var (listening, focused) = HotkeysListen(editor);
        if (!listening)
            return;
        keys.Claim();
        if (ImGui.IsAnyItemActive() || ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopupId | ImGuiPopupFlags.AnyPopupLevel))
            return;
        var table = editor.HotkeyTable;
        var flying = FreeKeys?.Flying == true;
        var leftOnEscape = FreeKeys?.EscapeHeld == true;
        foreach (var key in Hotkeys.Keys(table))
        {
            if (Hotkeys.YieldsToCamera(table, key, focused, flying, leftOnEscape))
                continue;
            // Clear selection with nothing selected isn't asked about: asked, its key would be taken, and an Escape couldn't close the window.
            if (Hotkeys.Match(table, key, keys.Ctrl, keys.Shift, keys.Alt) is { } action && (action != HotkeyAction.ClearSelection || editor.Selection.Count > 0) &&
                keys.Pressed(editor.HotkeyOf(action)))
                editor.Run(action);
        }
    }

    /// <summary>Whether the hotkeys run now (<see cref="Hotkeys.Listening"/>), and whether through the window's focus rather than the game's keyboard.</summary>
    private static (bool Listening, bool Focused) HotkeysListen(PoseEditor editor)
    {
        var io = ImGui.GetIO();
        var focused = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
        return (Hotkeys.Listening(focused, io.WantTextInput, editor.Session.GPose.IsGPosing, FreeCameraKeys.GameInFront(), io.WantCaptureKeyboard,
            ShortcutKeys.GameTyping()), focused);
    }

    /// <summary>A hotkey was bound again: the keys taken from the game start over.</summary>
    public void HotkeysChanged() => keys.Forget();

    /// <summary>Escape closes the popup being drawn (ImGui leaves it open without keyboard navigation).</summary>
    internal void CloseOnEscape()
    {
        if (keys.Pressed(ImGuiKey.Escape, VirtualKey.ESCAPE, Hotkeys.Modifiers(false, false, false)))
            ImGui.CloseCurrentPopup();
    }

    private static string KeyText(PoseEditor editor, HotkeyAction action) => Hotkeys.Describe(editor.HotkeyOf(action), KeyName);

    internal static string KeyName(int key) => ((VirtualKey)key).GetFancyName();

    // ---- Actor ----

    /// <summary>
    /// The actor's model transform (Brio's <c>ModelPosingCapability</c>): its place, turn (degrees) and scale in the world, a field taken
    /// begins a change and letting go ends it as one undo step; Reset puts it back where the game had it.
    /// </summary>
    private void DrawActorSection(PoseEditor editor)
    {
        if (!ImGui.CollapsingHeader("Actor transform##actor-section"))
            return;
        // The fields follow the place gizmo's drag too.
        if (!editor.ModelEditing || Places.Dragging)
        {
            if (editor.ModelNow() is not { } now)
            {
                Ui.Hint("Can't read the actor's position right now.");
                return;
            }
            actorPosition = now.Position;
            actorEuler = BoneOffset.ToEuler(now.Rotation);
            actorScale = now.Scale;
        }
        Ui.Label("Position", "The whole actor's position in the world.");
        ModelField(editor, ImGui.DragFloat3("##actor-position", ref actorPosition, .01f, 0, 0, "%.3f"));
        Ui.Label("Rotation", "Degrees around X, Y and Z, in world axes.");
        ModelField(editor, ImGui.DragFloat3("##actor-rotation", ref actorEuler, .5f, 0, 0, "%.1f°"));
        Ui.Label("Scale");
        ModelField(editor, ImGui.DragFloat3("##actor-scale", ref actorScale, .005f, ActorTransform.MinScale, 100, "%.3f"));
        if (Ui.IconButton("actor-reset", FontAwesomeIcon.UndoAlt, "Reset to where the game placed the actor.", editor.CanChange && editor.ModelSet))
            editor.ModelReset();
        ImGui.SameLine();
        Places.Toggle($"actor:{editor.ActorIndex}", () => ActorPlace(editor), turns: true, editor.CanChange);
        ImGui.SameLine();
        Ui.Hint(editor.ModelSet ? "Moved" : "Not moved");
        if (Places.Shows($"actor:{editor.ActorIndex}") && Places.Problem is { } placeProblem)
            Ui.HintWrapped(placeProblem);
        ImGui.Separator();
    }

    /// <summary>
    /// The actor's place for the place gizmo: its model transform in the world, moved and turned through the same change its fields make (one
    /// undo step a drag), its scale kept. It goes when another actor is picked or the actor's pose stops showing.
    /// </summary>
    private PlaceTarget ActorPlace(PoseEditor editor)
    {
        var index = editor.ActorIndex;
        var address = editor.Actor?.Address ?? 0;
        return new PlaceTarget
        {
            Id = $"actor:{index}",
            Turns = true,
            Read = () => editor.ModelNow() is { } now ? (now.Position, now.Rotation) : null,
            Begin = editor.ModelBegin,
            Write = (position, rotation) => editor.ModelNow() is { } now && editor.ModelChange(now with { Position = position, Rotation = rotation })
                ? null
                : "The actor can't move right now.",
            End = editor.ModelEnd,
            Live = () => Pick == ScenePick.Actor && editor.ActorIndex == index && editor.Actor?.Address == address,
        };
    }

    /// <summary>One actor field's frame: a box let go ends its change (one undo step per box), a box held begins one, even the frame a Tab moves on.</summary>
    private void ModelField(PoseEditor editor, bool changed)
    {
        if (ImGui.IsItemDeactivated())
            editor.ModelEnd();
        if (ImGui.IsItemActive())
        {
            actorFieldTaken = true;
            if (!editor.ModelEditing)
                editor.ModelBegin();
        }
        if (changed && editor.ModelEditing)
            editor.ModelChange(new ActorTransform(actorPosition, BoneOffset.FromEuler(actorEuler), actorScale));
    }

    // ---- Gaze ----

    /// <summary>
    /// The posed actor's gaze, Brio's Face Control (<c>UI/Widgets/Actor/ActorDynamicPoseWidget.cs</c>, GPL-3.0): which of the eyes, head and
    /// body follow it, and what at: nothing (the game's pose), the camera, a spot in the world (typed, or taken from the camera or ahead of the
    /// actor), or another tracked actor, Ktisis's pick (<c>Interface/Editor/Popup/ActorGazeTargetPopup.cs</c>, GPL-3.0). Instant Pose's writer
    /// turns the bones each frame (<see cref="GazeRig"/>); Clear stops it. Off, with why, outside GPose or on an actor whose skeleton lacks
    /// the bones. Not an edit: no undo step.
    /// </summary>
    private void DrawGazeSection(PoseEditor editor)
    {
        if (!ImGui.CollapsingHeader("Gaze##gaze-section"))
            return;
        if (editor.Actor is not { } actor)
            return;
        var session = editor.Session;
        var gazes = session.Gazes;
        var id = new ActorId(actor.ObjectIndex, actor.Address);
        if (gazeFor != id)
        {
            gazeFor = id;
            gazeProblem = null;
        }
        if (gazes.Refusal(id) is { } refused)
        {
            Ui.HintWrapped(refused);
            ImGui.Separator();
            return;
        }
        var gaze = gazes.Get(id) ?? new ActorGaze(GazeParts.None, GazeMode.None);

        Ui.Label("Follow", "The parts that turn toward the target.");
        // The boxes wrap under each other at the label's gutter when the pane is too narrow for the row.
        var gutter = ImGui.GetCursorPosX();
        GazePart(gazes, id, gaze, GazeParts.Eyes, "Eyes", "Turn up to 30° from where the head faces.");
        GazeNextBox(gutter, "Head");
        GazePart(gazes, id, gaze, GazeParts.Head, "Head", "Turn the neck and head, within a natural range.");
        GazeNextBox(gutter, "Body");
        GazePart(gazes, id, gaze, GazeParts.Body, "Body", "Turn the upper back a little sideways. The shoulders and arms follow.");

        var mode = (int)gaze.Mode;
        var modeStart = ImGui.GetCursorScreenPos();
        if (Ui.TabStrip("gaze-mode", GazeModeNames, ref mode))
        {
            SetGaze(gazes, id, WithMode(session, id, gaze, (GazeMode)mode));
            // Picking Position shows the spot's gizmo at once.
            if ((GazeMode)mode == GazeMode.Position && gazeProblem == null)
                Places.Show(GazePlace(editor, gazes, id));
        }
        SegmentTips(modeStart, GazeModeNames, GazeModeTips);

        switch (gaze.Mode)
        {
            case GazeMode.Camera:
                Ui.HintWrapped("Follows the camera as it moves.");
                break;
            case GazeMode.Position:
            {
                var position = gaze.Position;
                ImGui.SetNextItemWidth(MathF.Max(120 * Theme.Current.Metrics.Scale, ImGui.GetContentRegionAvail().X));
                if (ImGui.DragFloat3("##gaze-position", ref position, .01f, 0, 0, "%.2f"))
                    SetGaze(gazes, id, gaze with { Position = position });
                Ui.Tooltip("The world position to look at.");
                if (Ui.IconButton("gaze-at-camera", FontAwesomeIcon.Video, "Look at where the camera is now.", session.Gaze.CameraPosition != null))
                    SetGaze(gazes, id, gaze with { Position = session.Gaze.CameraPosition ?? gaze.Position });
                ImGui.SameLine();
                if (Ui.IconButton("gaze-ahead", FontAwesomeIcon.LocationArrow, "Look at a point 1 m ahead of the actor."))
                {
                    if (session.Gaze.Ahead(id) is { } ahead)
                        SetGaze(gazes, id, gaze with { Position = ahead });
                    else
                        gazeProblem = "Can't read the actor's eyes right now.";
                }
                ImGui.SameLine();
                Places.Toggle($"gaze:{id.ObjectIndex}", () => GazePlace(editor, gazes, id), turns: false);
                if (Places.Shows($"gaze:{id.ObjectIndex}") && Places.Problem is { } placeProblem)
                    gazeProblem = placeProblem;
                break;
            }
            case GazeMode.Actor:
                DrawGazeTarget(session, gazes, id, gaze);
                break;
        }

        if (gaze.Active && gazes.AimOf(id) == null)
            Ui.HintWrapped(gaze.Mode switch
            {
                GazeMode.Camera => "Can't read the camera right now, so the gaze waits.",
                GazeMode.Actor => "Can't read the target actor right now, so the gaze waits.",
                _ => "Waiting…",
            });
        if (gaze.Active && GazeRules.Overlap(gaze.Parts, session.Edits.Snapshot, actor.ObjectIndex) is { Length: > 0 } overlap)
            Ui.HintWrapped($"The gaze also turns these edited bones: {string.Join(", ", overlap.Select(BoneNames.Readable))}. Your edits add on top.");

        if (Ui.IconButton("gaze-clear", FontAwesomeIcon.Eraser, "Stop the gaze. The eyes, head and body return to their pose.", gazes.Get(id) != null))
        {
            gazes.Clear(id);
            gazeProblem = null;
        }
        ImGui.SameLine();
        Ui.Hint(gaze.Active ? $"Following: {GazeRules.Describe(gaze.Parts)}" : "No gaze");
        if (gazeProblem != null)
            Ui.Banner("gaze-problem", Severity.Warning, gazeProblem);
        ImGui.Separator();
    }

    /// <summary>The next part box on the same row when it fits in the pane, else on the next row at <paramref name="gutter"/>.</summary>
    private static void GazeNextBox(float gutter, string label)
    {
        var style = ImGui.GetStyle();
        var width = ImGui.GetFrameHeight() + style.ItemInnerSpacing.X + ImGui.CalcTextSize(label).X;
        var right = ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + style.ItemSpacing.X + width;
        if (right <= ImGui.GetContentRegionMax().X)
            ImGui.SameLine();
        else
            ImGui.SetCursorPosX(gutter);
    }

    /// <summary>One part's box: ticking it adds the part to the gaze, unticking takes it off.</summary>
    private void GazePart(ActorGazes gazes, ActorId id, ActorGaze gaze, GazeParts part, string label, string tip)
    {
        var on = (gaze.Parts & part) != 0;
        if (Ui.Checkbox($"{label}##gaze-{label}", ref on))
            SetGaze(gazes, id, gaze with { Parts = on ? gaze.Parts | part : gaze.Parts & ~part });
        Ui.Tooltip(tip);
    }

    /// <summary>
    /// The gaze in another mode: with no part ticked yet, the eyes and head (a body turn moves the arms too, so it is left to a tick); a spot
    /// starts ahead of the actor, then at the camera; an actor starts as your character, else the first other one.
    /// </summary>
    private static ActorGaze WithMode(PoseSession session, ActorId id, ActorGaze gaze, GazeMode mode)
    {
        var parts = gaze.Parts == GazeParts.None && mode != GazeMode.None ? GazeParts.Eyes | GazeParts.Head : gaze.Parts;
        var position = mode == GazeMode.Position && gaze.Mode != GazeMode.Position
            ? session.Gaze.Ahead(id) ?? session.Gaze.CameraPosition ?? gaze.Position
            : gaze.Position;
        var target = gaze.Target;
        if (mode == GazeMode.Actor && target == null)
        {
            var others = session.Tracker.Actors.Where(other => other.ObjectIndex != id.ObjectIndex).ToList();
            var first = others.FirstOrDefault(other => other.ObjectIndex == GPoseIndices.First) ?? others.FirstOrDefault();
            target = first != null ? new ActorId(first.ObjectIndex, first.Address) : null;
        }
        return gaze with { Parts = parts, Mode = mode, Position = position, Target = target };
    }

    /// <summary>The actor looked at: a pick from every other tracked actor, by the name the list shows.</summary>
    private void DrawGazeTarget(PoseSession session, ActorGazes gazes, ActorId id, ActorGaze gaze)
    {
        var others = session.Tracker.Actors.Where(other => other.ObjectIndex != id.ObjectIndex).ToList();
        var labels = others.Select(session.PickerLabel).ToArray();
        var index = gaze.Target is { } target ? others.FindIndex(other => other.ObjectIndex == target.ObjectIndex && other.Address == target.Address) : -1;
        ImGui.SetNextItemWidth(MathF.Max(120 * Theme.Current.Metrics.Scale, ImGui.GetContentRegionAvail().X));
        using (Ui.Disabled(others.Count == 0))
            if (Ui.Combo("##gaze-target", ref index, labels) && (uint)index < (uint)others.Count)
                SetGaze(gazes, id, gaze with { Target = new ActorId(others[index].ObjectIndex, others[index].Address) });
        Ui.Tooltip(others.Count == 0 ? "No other actors." : "The actor to look at, between its eyes.");
    }

    private void SetGaze(ActorGazes gazes, ActorId id, ActorGaze gaze) => gazeProblem = gazes.Set(id, gaze);

    /// <summary>The gaze's spot for the place gizmo: moved as the field moves it. It goes when the gaze leaves Position or another actor is picked.</summary>
    private PlaceTarget GazePlace(PoseEditor editor, ActorGazes gazes, ActorId id) => new()
    {
        Id = $"gaze:{id.ObjectIndex}",
        Read = () => gazes.Get(id) is { Mode: GazeMode.Position } gaze ? (gaze.Position, Quaternion.Identity) : null,
        Write = (position, _) => gazes.Get(id) is { } gaze ? gazes.Set(id, gaze with { Position = position }) : "The gaze is off.",
        Live = () => Pick == ScenePick.Actor && editor.Actor is { } actor && actor.ObjectIndex == id.ObjectIndex && actor.Address == id.Address &&
                     gazes.Get(id)?.Mode == GazeMode.Position,
    };

    // ---- Status effects ----

    /// <summary>
    /// The posed actor's status effects, Brio's Status Effects widget (<c>UI/Widgets/Actor/StatusEffectsWidget.cs</c>, GPL-3.0): the statuses
    /// it has now, the ones Instant Pose added marked, each with a remove button (any status, as Brio's; one of the game's isn't put back). Add
    /// opens the Status sheet picker; Clear takes off the ones added here, which also come off when GPose ends and on unload. Off, with why,
    /// outside GPose or on an actor that isn't a player character or battle NPC (Brio's rule). Local only, and not an edit: no undo step.
    /// </summary>
    private void DrawStatusSection(PoseEditor editor)
    {
        if (!ImGui.CollapsingHeader("Status effects##status-section"))
            return;
        if (editor.Actor is not { } actor)
            return;
        var session = editor.Session;
        var statuses = session.Statuses;
        var id = new ActorId(actor.ObjectIndex, actor.Address);
        if (statusFor != id)
        {
            statusFor = id;
            statusProblem = null;
        }
        if (statuses.Refusal(id) is { } refused)
        {
            if (session.StatusGame.Problem != null)
                Ui.Banner("status-off", Severity.Warning, refused);
            else
                Ui.HintWrapped(refused);
            ImGui.Separator();
            return;
        }

        var list = statuses.List(id);
        if (list == null)
            Ui.Hint("Can't read the actor's status effects right now.");
        else if (list.Count == 0)
            Ui.Hint("No status effects.");
        else
            foreach (var (status, added) in list)
            {
                var name = statuses.Name(status.Id);
                if (Ui.IconButton($"status-remove-{status.Slot}", FontAwesomeIcon.Times,
                        added ? $"Remove {name}." : $"Remove {name}. It wasn't added here, so it won't be restored."))
                    statusProblem = statuses.Remove(id, status.Id, status.Slot);
                ImGui.SameLine();
                ImGui.TextUnformatted($"{name} ({status.Id})");
                Ui.Tooltip(added ? "Added here. Removed when you clear it, leave GPose or unload the plugin."
                    : "From the game or another tool. Never removed automatically.");
                if (added)
                {
                    ImGui.SameLine();
                    Ui.Hint("added");
                }
            }

        if (Ui.IconTextButton(FontAwesomeIcon.Plus, "Add##status-add", "Only you see added status effects."))
        {
            statusSearch = string.Empty;
            statusFoundFor = null;
            ImGui.OpenPopup("status-picker");
        }
        ImGui.SameLine();
        var ours = statuses.Ours(id).Count;
        if (Ui.IconButton("status-clear", FontAwesomeIcon.Eraser, "Remove the status effects added here.", ours > 0))
        {
            statuses.RemoveOurs(id);
            statusProblem = null;
        }
        ImGui.SameLine();
        Ui.Hint(ours > 0 ? $"{ours} added here" : "None added here");
        DrawStatusPicker(session, id);
        if (statusProblem != null)
            Ui.Banner("status-problem", Severity.Warning, statusProblem);
        ImGui.Separator();
    }

    /// <summary>
    /// The status picker (Brio's <c>UI/Controls/Selectors/StatusEffectSelector.cs</c>, GPL-3.0): the Status sheet's rows with a status category,
    /// by name and id, searched by either, with Brio's "a visual effect only" filter on at first. The sheet is read on first use.
    /// </summary>
    private void DrawStatusPicker(PoseSession session, ActorId id)
    {
        if (!ImGui.BeginPopup("status-picker"))
            return;
        CloseOnEscape();
        var scale = Theme.Current.Metrics.Scale;
        if (session.StatusSheet.Load() is not { } rows)
        {
            Ui.Hint("Loading…");
            ImGui.EndPopup();
            return;
        }
        if (ImGui.IsWindowAppearing())
            ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(260 * scale);
        Ui.SearchBox("##status-search", ref statusSearch, "Search by name or ID");
        Ui.Checkbox("Visible effects only##status-vfx", ref statusVfxOnly);
        Ui.Tooltip("Only effects that show something on the actor.");
        if (statusFoundFor != (statusSearch, statusVfxOnly, rows.Count))
        {
            statusFoundFor = (statusSearch, statusVfxOnly, rows.Count);
            statusFound = [.. StatusCatalog.Search(rows, statusSearch, statusVfxOnly)];
        }
        if (session.StatusSheet.Problem is { } problem)
            Ui.HintWrapped($"Couldn't read the status list: {problem}");
        if (ImGui.BeginChild("##status-list", new Vector2(260 * scale, 300 * scale)))
        {
            // The sheet has thousands of rows: only the ones in view are drawn.
            var clipper = ImGui.ImGuiListClipper();
            try
            {
                clipper.Begin(statusFound.Length, -1);
                while (clipper.Step())
                    for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                    {
                        var entry = statusFound[i];
                        if (ImGui.Selectable($"{entry.Name} ({entry.Id})##status-{entry.Id}"))
                        {
                            statusProblem = session.Statuses.Add(id, entry.Id);
                            ImGui.CloseCurrentPopup();
                        }
                    }
                clipper.End();
            }
            finally
            {
                clipper.Destroy();
            }
        }
        ImGui.EndChild();
        ImGui.EndPopup();
    }

    // ---- Spawn ----

    /// <summary>
    /// The posed actor's spawn, when Instant Pose spawned it: where it came from (a preset, a copy from the world, its collection, its notes),
    /// and its minion, mount or ornament (Brio's <c>CompanionWidget</c> and <c>CompanionSelector</c>, GPL-3.0): a button saying what it has out,
    /// opening a picker with a search, None and every minion, mount and ornament by name; disabled, with why, where the rules don't allow it.
    /// </summary>
    private void DrawSpawnSection(PoseEditor editor)
    {
        if (Roster is not { } roster || roster.Row(editor.ActorIndex) is not { Spawn: { } spawn } row)
            return;
        if (!ImGui.CollapsingHeader("Spawned actor##spawn-section"))
            return;
        var session = editor.Session;
        if (spawn.Preset != null)
            Ui.Hint(session.Presets.Find(spawn.Preset.Value) is { } preset ? $"From the preset {preset.Name}" : "From a deleted preset");
        if (spawn.World is { } world)
            Ui.HintWrapped($"Copied from {ShownNames.World(world.Name, world.Kind, world.ObjectIndex, roster.HidePlayerNames)} ({WorldSources.Label(world.Kind)})");
        if (spawn.Collection != null)
            Ui.HintWrapped($"Penumbra collection: {spawn.Collection}");
        foreach (var note in spawn.Notes)
            Ui.HintWrapped(note);

        var refused = roster.Refusal(row, ActorAction.Companion);
        Ui.Label("Companion", "A minion, mount or ornament. Needs Reserve companion on when the actor is spawned.");
        var shown = spawn.CompanionPending is { } pending ? $"Setting up {roster.Companions.Describe(pending)}" : roster.Companions.Describe(spawn.Companions);
        using (Ui.Disabled(refused != null))
            if (ImGui.Button($"{shown}##companion-open"))
            {
                companionSearch = string.Empty;
                companionFoundFor = null;
                ImGui.OpenPopup("companion");
            }
        if (refused != null)
            Ui.Tooltip(refused);
        if (spawnProblem != null)
            Ui.Banner("spawn-problem", Severity.Warning, spawnProblem);
        DrawCompanionPicker(roster, row);
        ImGui.Separator();
    }

    private void DrawCompanionPicker(ActorRoster roster, ActorRow row)
    {
        if (!ImGui.BeginPopup("companion"))
            return;
        CloseOnEscape();
        if (ImGui.IsWindowAppearing())
            ImGui.SetKeyboardFocusHere();
        var scale = Theme.Current.Metrics.Scale;
        ImGui.SetNextItemWidth(260 * scale);
        Ui.SearchBox("##companion-search", ref companionSearch, "Search minions, mounts and ornaments");
        if (companionFoundFor != companionSearch)
        {
            companionFoundFor = companionSearch;
            var search = companionSearch.Trim();
            companionFound = [.. roster.Companions.Entries.Where(entry => search.Length == 0 ||
                entry.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                CompanionCatalog.KindName(entry.Kind).Contains(search, StringComparison.OrdinalIgnoreCase))];
        }
        var now = row.Spawn?.Companions ?? default;
        if (ImGui.BeginChild("##companion-list", new Vector2(260 * scale, 300 * scale)))
        {
            if (ImGui.Selectable("None##companion-none", !now.Any))
            {
                spawnProblem = roster.SetCompanion(row.Index, CompanionKind.None, 0);
                ImGui.CloseCurrentPopup();
            }
            foreach (var entry in companionFound)
            {
                if (ImGui.Selectable($"{entry.Name} ({CompanionCatalog.KindName(entry.Kind)})##{entry.Kind}{entry.Id}", now.Id(entry.Kind) == entry.Id))
                {
                    spawnProblem = roster.SetCompanion(row.Index, entry.Kind, entry.Id);
                    ImGui.CloseCurrentPopup();
                }
            }
        }
        ImGui.EndChild();
        ImGui.EndPopup();
    }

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
        var reserve = footer ? ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.Y * 2 + 1 : 0;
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
        if (Ui.PrimaryButton("Open", FontAwesomeIcon.FolderOpen, !import.Loading))
            dialogs.OpenFileDialog("Open pose", "Poses{.pose,.cmp,.livepose},Pose files{.pose},CMTool poses{.cmp},LivePose files{.livepose}", (ok, paths) =>
            {
                if (ok && paths.Count > 0)
                    import.Load(paths[0]);
            }, 1, import.Folder, false);
        Ui.Tooltip("Open a .pose (Brio, Ktisis or Anamnesis), .cmp or .livepose file. It shows on the actor at once; Cancel takes it back.");
        ImGui.SameLine(0, ImGui.GetStyle().ItemInnerSpacing.X);
        if (Ui.IconButton("import-sources", FontAwesomeIcon.ChevronDown, "Other sources: the clipboard, another actor, the last import, the A-pose and the T-pose.",
                !import.Loading))
            ImGui.OpenPopup("import-sources-menu");
        DrawImportSources(editor, import);
        SameLineIfFits(IconTextWidth(FontAwesomeIcon.Images, "Library"));
        if (Ui.IconTextButton(FontAwesomeIcon.Images, "Library##import-library", "Pick a pose from the pose library.", enabled: Library != null))
            Library!.ShowPoses();

        ImGui.Spacing();
        if (import.Loading)
            Ui.Hint("Loading…");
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
        return ButtonWidth(label) + ImGui.GetStyle().ItemInnerSpacing.X + glyph;
    }

    /// <summary>
    /// The import's footer, pinned under the options: the actor's name, then Cancel and Apply while the preview is open or starting (Apply
    /// once it shows), else Preview again for the source shown. The name is cut short so the buttons stay on its row.
    /// </summary>
    private void DrawImportFooter(PoseEditor editor, ImportPreview import)
    {
        ImGui.Separator();
        var open = import.Previewing || import.Pending;
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var buttons = open
            ? ButtonWidth("Cancel") + spacing + IconTextWidth(FontAwesomeIcon.Check, "Apply")
            : ButtonWidth("Preview again");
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
        if (Ui.PrimaryButton("Save", FontAwesomeIcon.Save))
            dialogs.SaveFileDialog("Save pose", "Pose files{.pose}", "Pose", PoseFiles.Extension, (ok, file) =>
            {
                if (ok)
                    exportProblem = import.Export(file);
            }, import.Folder, false);
        Ui.Tooltip("Save the pose as a .pose file.");
        SameLineIfFits(ButtonWidth("With details…"));
        using (Ui.Disabled(Details == null))
            if (ImGui.Button("With details…"))
            {
                exportProblem = null;
                Details!.ShowExport();
            }
        Ui.Tooltip("Save with an author, version, tags, description and thumbnail.");
        SameLineIfFits(ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.X);
        if (Ui.IconButton("export-copy", FontAwesomeIcon.Copy, "Copy the pose to the clipboard."))
        {
            if (import.ClipboardText(out var problem) is { } text)
                ImGui.SetClipboardText(text);
            exportProblem = problem;
        }

        ImGui.Spacing();
        Ui.SectionHeader("Stash", "Kept until GPose ends");
        if (ImGui.Button("Stash edits"))
        {
            exportProblem = null;
            import.StashEdits();
        }
        Ui.Tooltip("Keep the actor's current edits for later.");
        SameLineIfFits(ButtonWidth("Restore"));
        using (Ui.Disabled(!import.HasStash))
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
        if (Ui.IconButton("import-preset-save", FontAwesomeIcon.Save, "Save the options as a preset. Replaces one with the same name.", nameProblem == null))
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
            SameLineIfFits(BoxWidth("Position"));
            if (Ui.Checkbox("Position", ref position))
                next = next with { Position = position };
            Ui.Tooltip(forced ?? (options.Position == null
                ? "Automatic (on unless the pose is from a different body type)."
                : "Set by hand. Click the wand to go back to automatic."));
            if (options.Position != null && forced == null)
            {
                ImGui.SameLine();
                if (Ui.IconButton("import-position-auto", FontAwesomeIcon.Magic, "Reset to automatic (on unless the pose is from a different body type)."))
                    next = next with { Position = null };
            }
            SameLineIfFits(BoxWidth("Scale"));
            if (Ui.Checkbox("Scale", ref scale))
                next = next with { Scale = scale };
        }
        if (forced != null)
            Ui.HintWrapped(forced);
        else if (options.Position == null && import.Plan is { OtherProportions: true })
            Ui.HintWrapped("Position is off automatically for another body type.");

        // One strip of Whole, Body, Face and Selected. A built-in pose fixes the body: it shows, unchangeable, and a click on the modes only
        // leaves Selected. Options of selected bones with another mode show as Selected until a segment is clicked.
        ImGui.Spacing();
        Ui.SectionHeader("Bones");
        var builtIn = import.Source?.Kind == SourceKind.Builtin;
        var part = options.SelectedBones ? -1 : (int)shown.Mode;
        var selected = options.SelectedBones ? 0 : -1;
        var bonesStart = ImGui.GetCursorScreenPos();
        using (Ui.Disabled(builtIn && !options.SelectedBones))
            if (Ui.TabStrip("import-parts", ImportPartNames, ref part))
                next = builtIn ? next with { SelectedBones = false } : next with { Mode = (ImportMode)part, SelectedBones = false };
        ImGui.SameLine(0, 0);
        if (Ui.TabStrip("import-selected", ImportSelectedName, ref selected))
            next = next with { Mode = ImportMode.All, SelectedBones = true };
        SegmentTips(bonesStart, ImportBoneNames, ImportBoneTips);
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
            SameLineIfFits(BoxWidth("Prop"));
            if (Ui.Checkbox("Prop", ref prop))
                next = next with { Prop = prop };
            SameLineIfFits(BoxWidth("Ornament"));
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
