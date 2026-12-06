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
/// and <c>Ui/Timeline/BoneEditor.cs</c>): the GPose actor, undo, redo and the resets on top; the bone map (Brio's art, the body's
/// pictures or the face's) or the bone list with its search on the left; the primary bone's rotation ball and value fields on the
/// right, under the actor's own place, turn and scale, its gaze (<see cref="ActorGazes"/>) and its status effects (<see cref="ActorStatuses"/>). A slot picker poses a weapon, the prop or the ornament instead of the body. The
/// Filter menu holds Brio's bone categories, the NSFW switch and the saved presets. The Actors tab is the actor list (<see cref="ActorRoster"/>), the Appearance tab the picked actor's customize and gear editors (<see cref="AppearancePanel"/>), the Props tab the props (<see cref="PropPanel"/>), the Lights tab the lights (<see cref="LightPanel"/>),
/// the Camera tab the GPose camera (<see cref="CameraPanel"/>), the World tab the time, the weather and the environment sections (<see cref="WorldPanel"/>), the Scene tab one tree of them all with folders (<see cref="ScenePanel"/>). The Settings tab holds the hotkeys, the dot offsets and the GPose target settings; the P0 debug view is its Debug tab. Every edit goes through <see cref="PoseEditor"/>, as the overlay's and the Bridge tool's do.
/// </summary>
internal sealed class PosingWindow : ToolWindow
{
    private static readonly string[] Tabs = ["Pose", "Actors", "Appearance", "Props", "Lights", "Camera", "World", "Scene", "Settings", "Debug"];
    private const int PoseTab = 0, ActorsTab = 1, AppearanceTab = 2, PropsTab = 3, LightsTab = 4, CameraTab = 5, WorldTab = 6, SceneTab = 7, SettingsTab = 8, DebugTab = 9;
    private static readonly string[] OperationNames = ["Move", "Turn", "Scale", "Move + turn"];
    private static readonly string[] AxesNames = ["Bone axes", "Character axes"];
    private static readonly string[] OverlayNames = ["Off", "Selected", "All"];
    private static readonly string[] PageNames = ["Map", "All bones"];
    private static readonly string[] MapPageNames = ["Body", "Face"];
    private static readonly string LockGlyph = FontAwesomeIcon.Lock.ToIconString();
    private static readonly string[] HandSideNames = ["Left", "Right", "Both"];
    private static readonly string[] HandShapeNames = [.. HandShapes.Order.Select(id => HandShapes.BuiltIn[id].Name)];
    private static readonly string[] ImportModeNames = ["All", "Body", "Face"];
    private static readonly string[] ImportBoneNames = ["Whole pose", "Selected bones"];
    private static readonly string[] GazeModeNames = ["Game's", "Camera", "Position", "Actor"];

    private readonly ShortcutKeys keys;
    private readonly ITextureProvider textures;
    private readonly DebugView debug = new();
    private readonly CameraPanel camera = new();
    private readonly ExpressionPanel expressions = new();
    private readonly WorldPanel world;
    private readonly LightPanel lights;
    private readonly AppearancePanel appearance;
    private int tab;
    private string search = string.Empty;
    private bool ballHovered;

    // The actor picker's entries, made again when the tracked actors or the list's names change.
    private int[] actorIndices = [];
    private nint[] actorAddresses = [];
    private string[] actorLabels = [];
    private int actorNamesVersion = -1;
    // The Hide player names setting and which actors were players when the picker's labels were made.
    private (bool Hide, long Players) actorNamesHidden;
    // Whether Copy support info was clicked, for its note.
    private bool supportCopied;

    // The Actors tab: the row whose name is being typed and the text, Delete all spawned waiting for its Yes, and the last action's problem.
    private int renaming = -1;
    private string renameText = string.Empty;
    private bool confirmDeleteAll;
    private string? actorsProblem;
    // The companion picker: the row it is open for, its search and the entries the search finds, found again when the search changes.
    private int companionRow = -1;
    private string companionSearch = string.Empty;
    private string? companionFoundFor;
    private CompanionEntry[] companionFound = [];
    private string worldSearch = string.Empty;
    // The Actors tab's presets under the list.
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

    // The left pane's page (Map or All bones), the map's (body or face), and the map as last drawn, for the Bridge tool.
    private int page;
    private int mapPage;
    private readonly List<MapSpot> mapSpots = [];
    private readonly List<string> mapSections = [];
    private Bone? mapMenuBone;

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

    // Escape went down while it closed a popup or cleared the selection: the window ignores it until it is let go.
    private bool escapeHeld;

    // The pose file panel: shown in the right pane, its dialogs, the file it last described and why the last save failed.
    private bool importShown;
    private readonly FileDialogManager dialogs = new();
    private PoseFile? fileShown;
    private string fileText = string.Empty;
    private string? exportProblem;
    // The importer presets' picked entry, the name being typed and why the last change was refused.
    private int importPresetIndex;
    private string importPresetName = string.Empty;
    private string? importPresetProblem;

    // The autosave sliders' values while dragged, set when let go.
    private int? heldSeconds;
    private int? heldKeep;
    // The camera undo size while dragged, set when let go.
    private int? heldUndoSize;

    // The settings: the dot offset's bone being typed.
    private string offsetBone = string.Empty;
    private string selectionText = string.Empty;
    private int selectionShown = -1;

    public PosingWindow(ShortcutKeys keys, ITextureProvider textures)
        : base("Instant Pose###instantpose-main", ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)
    {
        this.keys = keys;
        this.textures = textures;
        presets = new PresetPanel(CloseOnEscape);
        world = new WorldPanel(textures, CloseOnEscape);
        lights = new LightPanel(textures, CloseOnEscape);
        appearance = new AppearancePanel(textures, CloseOnEscape);
        Size = new Vector2(640, 660);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    /// <summary>The posing core's editor, once it has started.</summary>
    public PoseEditor? Editor { get; set; }

    /// <summary>The pose file panel's import and export, once the posing core has started.</summary>
    public ImportPreview? Import { get; set; }

    /// <summary>The export details window (Brio's metadata), which the pose file panel opens.</summary>
    public ExportDetailsWindow? Details { get; set; }

    /// <summary>The pose library, which the pose file panel opens.</summary>
    public PoseBrowserWindow? Library { get; set; }

    /// <summary>The pose autosave, set in the Settings tab, once the posing core has started.</summary>
    public PoseAutoSaver? AutoSaver { get; set; }

    /// <summary>The Props tab, once the posing core has started.</summary>
    public PropPanel? Props { get; set; }

    /// <summary>The actor list's actions and the GPose target sync, once the posing core has started.</summary>
    public ActorRoster? Roster { get; set; }

    /// <summary>The free camera's keys and settings, once the posing core has started.</summary>
    public FreeCameraKeys? FreeKeys { get; set; }

    /// <summary>The cutscene camera's file, base, play and stop, and its keys, once the posing core has started.</summary>
    public CutsceneKeys? Cutscene { get; set; }

    /// <summary>The Appearance tab's .chara file actions, once the posing core has started.</summary>
    public CharaFileActions? Charas { get; set; }

    /// <summary>The MCDF file actions of the Appearance tab's File section; null until the posing core starts.</summary>
    public McdfFileActions? Mcdf { get; set; }

    /// <summary>The World tab's Save scene; null until the posing core starts.</summary>
    public SceneSaver? Scene { get; set; }

    /// <summary>The scene loader (P8.3a; its window is P8.3b); null until the posing core starts.</summary>
    public SceneLoading? SceneLoad { get; set; }

    /// <summary>The World tab's Load scene (P8.3b); null until the posing core starts.</summary>
    public SceneLoadPanel? SceneLoadPanel { get; set; }

    /// <summary>The Scene tab's tree and folders (P8.4); null until the posing core starts.</summary>
    public ScenePanel? ScenePanel { get; set; }

    /// <summary>The reference images, which the World tab opens; null until the posing core starts.</summary>
    public ReferenceImageWindows? References { get; set; }

    /// <summary>Instant Pose's own IPC (P8.6), whose switch the Settings tab shows; null until the posing core starts.</summary>
    public PoseIpc? Ipc { get; set; }

    /// <summary>The other plugins (P8.7a): the Allow switches and status lines on the Settings tab, and the Brio and Ktisis banner; null until the posing core starts.</summary>
    public OtherPlugins? OtherPlugins { get; set; }

    /// <summary>The button that opens this window again in GPose (P9.2), whose switch the Settings tab shows; null until the posing core starts.</summary>
    public ReopenButton? Reopen { get; set; }

    /// <summary>Whether a Bridge test holds the settings, so no change to them is saved (<see cref="SettingsHold{T}"/>).</summary>
    public Func<bool>? SettingsHeld { get; init; }

    /// <summary>Opens the window on the Pose tab with the pose file panel shown (the Bridge tool).</summary>
    /// <summary>Opens the window on the Scene tab, where a scene opened from the library shows its load options.</summary>
    public void ShowScene()
    {
        IsOpen = true;
        tab = SceneTab;
    }

    public void ShowImport()
    {
        IsOpen = true;
        tab = PoseTab;
        importShown = true;
    }

    /// <summary>Whether the right pane shows the pose file panel.</summary>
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

    /// <summary>Whether the Lights tab is the one shown, so the overlay draws the lights rather than the bones.</summary>
    public bool LightsShown => tab == LightsTab;

    /// <summary>The Lights tab, whose pick the overlay's lights follow and set.</summary>
    public LightPanel Lights => lights;

    /// <summary>Whether the left pane shows the bone map rather than the bone list.</summary>
    public bool MapView { get => page == 0; set => page = value ? 0 : 1; }

    /// <summary>Whether the map shows the face's picture rather than the body's.</summary>
    public bool MapFace { get => mapPage == 1; set => mapPage = value ? 1 : 0; }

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
        // An import's preview ends with the window, the pose put back.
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
        // A model change whose field stopped drawing while taken (the Actor header folded, another tab) ends too.
        if (!actorFieldTaken && Editor?.ModelEditing == true)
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
            Ui.EmptyState(FontAwesomeIcon.Child, "Starting", "The posing core starts two frames after the plugin loads.");
            return;
        }
        // On the Pose, Actors, Appearance, Props, Lights, World and Scene tabs, Escape closes the open popup, and on the Pose tab runs the action bound to it (clearing the selection)
        // when that fires: it mustn't close the window as well, nor reach the game (GPose would end), on any frame it stays held after it did
        // one of those. The game's Escape is taken on those frames whatever has the keyboard; on every other frame it closes the window as usual.
        var escapeDown = ShortcutKeys.Down(VirtualKey.ESCAPE);
        var popupTab = tab is PoseTab or ActorsTab or AppearanceTab or PropsTab or LightsTab or WorldTab or SceneTab;
        var guarded = popupTab && ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows) &&
                      (ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopupId | ImGuiPopupFlags.AnyPopupLevel) ||
                       tab == PoseTab && !ImGui.GetIO().WantTextInput && !ImGui.IsAnyItemActive() && Hotkeys.EscapeFires(editor.HotkeyTable, editor.Selection.Count > 0));
        escapeHeld = popupTab && escapeDown && (escapeHeld || guarded);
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
        Ui.TabStrip("tabs", Tabs, ref tab);
        ImGui.Spacing();
        if (tab == ActorsTab)
        {
            if (ImGui.BeginChild("actors", Vector2.Zero))
                DrawActors(editor);
            ImGui.EndChild();
            return;
        }
        if (tab == AppearanceTab)
        {
            if (ImGui.BeginChild("appearance", Vector2.Zero))
                DrawAppearance(editor);
            ImGui.EndChild();
            return;
        }
        if (tab == PropsTab)
        {
            if (ImGui.BeginChild("props", Vector2.Zero))
                Props?.Draw(editor.Session, editor);
            ImGui.EndChild();
            return;
        }
        if (tab == LightsTab)
        {
            if (ImGui.BeginChild("lights", Vector2.Zero))
                lights.Draw(editor.Session, Roster, editor);
            ImGui.EndChild();
            return;
        }
        if (tab == CameraTab)
        {
            if (ImGui.BeginChild("camera", Vector2.Zero))
                camera.Draw(editor.Session, FreeKeys, editor.HotkeyTable, Roster, Cutscene, dialogs, editor);
            ImGui.EndChild();
            return;
        }
        if (tab == WorldTab)
        {
            if (ImGui.BeginChild("world", Vector2.Zero))
                world.Draw(editor.Session, References, Scene, SceneLoadPanel, dialogs);
            ImGui.EndChild();
            return;
        }
        if (tab == SceneTab)
        {
            if (ImGui.BeginChild("scene", Vector2.Zero))
            {
                Scene?.DrawLibrary(SceneLoadPanel, dialogs, () => Library?.ShowScenes());
                ScenePanel?.Draw(Props, lights, () => tab = CameraTab);
            }
            ImGui.EndChild();
            return;
        }
        if (tab == SettingsTab)
        {
            if (ImGui.BeginChild("settings", Vector2.Zero))
                DrawSettings(editor);
            ImGui.EndChild();
            return;
        }
        if (tab == DebugTab)
        {
            if (ImGui.BeginChild("debug", Vector2.Zero))
                debug.Draw(editor.Session);
            ImGui.EndChild();
            return;
        }
        DrawPose(editor);
    }

    private void DrawPose(PoseEditor editor)
    {
        editor.Refresh();
        HandleKeys(editor);
        if (!editor.Session.GPose.IsGPosing)
        {
            Ui.EmptyState(FontAwesomeIcon.Camera, "Not in GPose", "Enter GPose to pose a character.");
            return;
        }
        if (editor.Actor is not { } actor)
        {
            Ui.EmptyState(FontAwesomeIcon.User, "No actors", "No GPose actor is tracked yet.");
            return;
        }
        DrawTop(editor, actor);
        DrawTools(editor);
        ImGui.Spacing();

        // As Instant Edit's Bones panel: the editor takes about a third, the map or the list the rest.
        var scale = Theme.Current.Metrics.Scale;
        var available = ImGui.GetContentRegionAvail();
        var panelWidth = Math.Clamp(available.X * .34f, 250 * scale, 340 * scale);
        var listWidth = MathF.Max(160 * scale, available.X - panelWidth - ImGui.GetStyle().ItemSpacing.X);
        if (ImGui.BeginChild("bones", new Vector2(listWidth, 0), true, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            // The map is the body's: another slot shows its bone list.
            if (editor.Slot != SkeletonSlot.Body)
                DrawList(editor);
            else
            {
                Ui.TabStrip("page", PageNames, ref page);
                if (page == 0)
                    DrawMap(editor, actor);
                else
                    DrawList(editor);
            }
        }
        ImGui.EndChild();
        ImGui.SameLine();
        // The wheel turns the ball; it mustn't scroll the panel too.
        if (ImGui.BeginChild("editor", Vector2.Zero, false, ballHovered || RotationBall.Dragging ? ImGuiWindowFlags.NoScrollWithMouse : ImGuiWindowFlags.None))
        {
            if (importShown && Import is { } import)
                DrawImport(editor, import);
            else
            {
                DrawActorSection(editor);
                DrawGazeSection(editor);
                expressions.Draw(editor);
                DrawStatusSection(editor);
                DrawEditor(editor);
            }
        }
        ImGui.EndChild();
    }

    // ---- Top rows ----

    private void DrawTop(PoseEditor editor, ActorPose actor)
    {
        DrawActorPicker(editor, actor, "The GPose actor to pose.");

        ImGui.SameLine();
        var slots = editor.OfferedSlots;
        var slotIndex = Array.IndexOf(slots, editor.Slot);
        ImGui.SetNextItemWidth(110 * Theme.Current.Metrics.Scale);
        using (Ui.Disabled(editor.Session.Gestures.Active != null || slots.Length < 2))
            if (Ui.Combo("##slot", ref slotIndex, [.. slots.Select(SlotChoice.Label)]) && (uint)slotIndex < (uint)slots.Length)
                editor.SelectSlot(slots[slotIndex]);
        Ui.Tooltip("Which skeleton to pose: the body, or the weapon, prop or ornament the actor has out.");

        ImGui.SameLine();
        if (Ui.IconButton("undo", FontAwesomeIcon.Undo, $"Undo ({KeyText(editor, HotkeyAction.Undo)})", editor.CanChange && editor.UndoCount > 0))
            editor.Undo();
        ImGui.SameLine();
        if (Ui.IconButton("redo", FontAwesomeIcon.Redo, $"Redo ({KeyText(editor, HotkeyAction.Redo)} or {KeyText(editor, HotkeyAction.RedoAlternate)})",
                editor.CanChange && editor.RedoCount > 0))
            editor.Redo();
        ImGui.SameLine();
        if (Ui.IconButton("reset", FontAwesomeIcon.Eraser, "Reset", editor.CanChange))
            ImGui.OpenPopup("reset-menu");
        if (ImGui.BeginPopup("reset-menu"))
        {
            CloseOnEscape();
            var selected = editor.Selection.Count > 0;
            if (ImGui.MenuItem("Selected bones", false, selected))
                editor.ResetBones();
            if (ImGui.MenuItem("Selected bones to reference pose", false, selected && editor.CanResetToReference))
                editor.ResetToReference();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Puts the selected bones in the primary bone's part at the skeleton's reference pose, as one undo step.");
            ImGui.Separator();
            if (ImGui.MenuItem("Face"))
                editor.ResetFace();
            if (ImGui.MenuItem("Body"))
                editor.ResetBody();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("The body's bones; the face and hair keep their edits.");
            if (ImGui.MenuItem("Everything"))
                editor.ResetAll();
            ImGui.EndPopup();
        }
        ImGui.SameLine();
        if (Ui.IconButton("mirror-pose", FontAwesomeIcon.ArrowsAltH, "Mirror the pose: left and right swap, mirrored across the character's middle (the body; the face and hair keep theirs). One undo step.",
                editor.CanChange))
            editor.MirrorPose();
        ImGui.SameLine();
        if (Ui.IconButton("natural-joints", FontAwesomeIcon.Bone,
                "Natural joints: every joint turned past a human's range goes back to its edge, and the bones below it follow. The selected bones, or " +
                "with none selected the whole body but the wrists and fingers. Locked bones keep their pose. One undo step.",
                editor.CanChange))
            editor.NaturalJoints();
        ImGui.SameLine();
        if (Ui.IconButton("hands", FontAwesomeIcon.HandPaper, "Hand shapes", editor.CanChange))
            ImGui.OpenPopup("hand-menu");
        DrawHandMenu(editor);
        ImGui.SameLine();
        if (Ui.IconButton("pose-file", FontAwesomeIcon.FileImport, importShown ? "Close the pose file panel" : "Import a pose file, or save the pose to one",
                Import != null))
            ImportShown = !importShown;
        if (editor.LastGesture is { } last)
        {
            ImGui.SameLine();
            Ui.Hint(last);
        }
    }

    /// <summary>
    /// The actor picker the Pose and Appearance tabs share (one picked actor for both): the tracked GPose actors by name and index. With
    /// <paramref name="refused"/>, an actor it gives a reason for is listed greyed with the reason as its tooltip.
    /// </summary>
    private void DrawActorPicker(PoseEditor editor, ActorPose actor, string tooltip, Func<int, string?>? refused = null)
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
        ImGui.SetNextItemWidth(220 * Theme.Current.Metrics.Scale);
        using (Ui.Disabled(editor.Editing))
        {
            if (refused == null)
            {
                if (Ui.Combo("##actor", ref index, actorLabels) && (uint)index < (uint)actorIndices.Length)
                    editor.PickActor(actorIndices[index]);
            }
            else if (ImGui.BeginCombo("##actor", (uint)index < (uint)actorLabels.Length ? actorLabels[index] : string.Empty))
            {
                CloseOnEscape();
                for (var i = 0; i < actorIndices.Length; i++)
                {
                    var why = refused(actorIndices[i]);
                    using (Ui.Disabled(why != null))
                        if (ImGui.Selectable($"{actorLabels[i]}##actor-{i}", i == index) && i != index)
                            editor.PickActor(actorIndices[i]);
                    if (why != null)
                        Ui.Tooltip(why);
                }
                ImGui.EndCombo();
            }
        }
        Ui.Tooltip(tooltip);
    }

    /// <summary>The Appearance tab: the shared actor picker (an actor the section shown can't edit greyed, with why), then its editor.</summary>
    private void DrawAppearance(PoseEditor editor)
    {
        editor.Refresh();
        var session = editor.Session;
        if (!session.GPose.IsGPosing)
        {
            Ui.EmptyState(FontAwesomeIcon.UserEdit, "Not in GPose", "Enter GPose to change a GPose actor's look. Your real character is never changed.");
            return;
        }
        if (editor.Actor is not { } actor)
        {
            Ui.EmptyState(FontAwesomeIcon.User, "No actors", "No GPose actor is tracked yet.");
            return;
        }
        DrawActorPicker(editor, actor, "The GPose actor whose look to change (also the Pose tab's).", index => appearance.PickRefused(session, index));
        appearance.Draw(session, actor, Charas, Mcdf, dialogs);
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
        Ui.Label("Curl", "Close the fingers more, or open them. Ctrl+click to type.");
        ImGui.SetNextItemWidth(180 * scale);
        ImGui.SliderInt("##hand-curl", ref handCurl, -100, 100, "%d%%");
        Ui.Label("Spread", "Spread the fingers apart, or bring them together. Ctrl+click to type.");
        ImGui.SetNextItemWidth(180 * scale);
        ImGui.SliderInt("##hand-spread", ref handSpread, (int)(HandShapes.MinSpread * 100), 100, "%d%%");
        if (ImGui.Button("Apply##hand-apply"))
            editor.ApplyHandShape(handSide switch { 0 => MotionSide.Left, 1 => MotionSide.Right, _ => null },
                new HandShape(HandShapes.Order[handShape], Math.Clamp(handCurl, -100, 100) / 100f, Math.Clamp(handSpread, -100, 100) / 100f));
        Ui.Tooltip("Sets the fingers to the shape, as one undo step. Locked finger bones keep their pose.");
        ImGui.EndPopup();
    }

    private void DrawTools(PoseEditor editor)
    {
        var overlay = (int)editor.OverlayMode;
        Ui.Hint("Bones on the character");
        ImGui.SameLine();
        if (Ui.TabStrip("overlay", OverlayNames, ref overlay))
            editor.OverlayMode = (BoneOverlayMode)overlay;
        ImGui.SameLine();
        var flip = editor.AllowAxisFlip;
        if (ImGui.Checkbox("Flip gizmo axes", ref flip))
            editor.AllowAxisFlip = flip;
        Ui.Tooltip("Lets the gizmo turn an axis toward the camera, as Brio does.");
        ImGui.SameLine();
        var holdSnap = editor.AllowHoldSnap;
        if (ImGui.Checkbox("Ctrl snaps", ref holdSnap))
            editor.AllowHoldSnap = holdSnap;
        Ui.Tooltip("Hold Ctrl while dragging the gizmo to turn in 5° steps and move or scale in 0.1 steps; Ctrl+Shift for 0.5° and 0.01. The Move + turn gizmo and a light's snap only their move.");
        ImGui.SameLine();
        var raySnap = editor.AllowRaySnap;
        if (ImGui.Checkbox("Shift drops", ref raySnap))
            editor.AllowRaySnap = raySnap;
        Ui.Tooltip("Hold Shift while moving the gizmo to drop the bone or light onto the ground or wall under the mouse, as Ktisis does. A bone drops only with the Move gizmo; with IK on a hand or foot reaches for it. With Ctrl snaps on, Ctrl+Shift snaps finer instead of dropping.");

        if (ImGui.Button("Select"))
            ImGui.OpenPopup("select-menu");
        if (ImGui.BeginPopup("select-menu"))
        {
            CloseOnEscape();
            var add = keys.Ctrl;
            var primary = editor.PrimaryBone;
            if (ImGui.MenuItem(add ? "Add siblings" : "Siblings", false, primary != null))
                editor.SelectSiblings(primary!, add);
            if (ImGui.MenuItem(add ? "Add descendants" : "Descendants", false, primary != null))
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
            Ui.Hint("Ctrl adds them to the selection.");
            ImGui.EndPopup();
        }
        ImGui.SameLine();
        if (ImGui.Button("Filter"))
            ImGui.OpenPopup("filter-menu");
        Ui.Tooltip("Which bone categories the list and the dots on the character show, and saved sets of them.");
        DrawFilterMenu(editor);
        ImGui.SameLine();
        var onlyMoved = editor.OnlyMoved;
        if (ImGui.Checkbox("Only moved bones", ref onlyMoved))
            editor.OnlyMoved = onlyMoved;
        Ui.Tooltip("The list and the dots on the character show only the bones you moved (by more than 0.5°, 0.5 mm or 0.5 % scale, as Instant Edit counts them), and the selected ones.");
        ImGui.SameLine();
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
        Ui.Hint(selectionText);
        Ui.HelpTip("Click a bone to pick it, Ctrl+click to add or remove it, Shift+click to pick it with every bone below it.");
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
        if (Ui.IconButton("filter-all", FontAwesomeIcon.Check, "Show every category"))
            filter.All(true);
        ImGui.SameLine();
        if (Ui.IconButton("filter-none", FontAwesomeIcon.Minus, "Hide every category"))
            filter.All(false);
        ImGui.SameLine();
        if (Ui.IconButton("filter-reset", FontAwesomeIcon.Undo, "Back to the start: everything but Dawntrail other, weapons, clothes, legacy and other, as Brio's overlay"))
            filter.Reset();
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
                if (ImGui.Checkbox($"{category.Name}##category-{category.Id}", ref on))
                    filter.Set(category.Id, on);
                ImGuiP.PopItemFlag();
            }
            else
            {
                ImGui.Indent();
                var on = filter.IsEnabled(category.Id);
                if (ImGui.Checkbox($"{category.Name}##category-{category.Id}", ref on))
                    filter.Set(category.Id, on);
                ImGui.Unindent();
            }
            if (ImGui.IsItemHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
                filter.Only(category.Id);
        }
        ImGui.Separator();
        var nsfw = editor.ShowNsfw;
        if (ImGui.Checkbox("Show NSFW bones", ref nsfw))
            editor.ShowNsfw = nsfw;
        Ui.Tooltip("The IVCS penis, vagina and butt categories, as Ktisis's switch. Needs IVCS or a skeleton like it.");

        ImGui.Separator();
        Ui.Label("Presets", "Saved sets of shown categories. Applying one shows exactly its categories.");
        var names = CategoryPresets.Names(editor.Presets);
        presetIndex = Math.Clamp(presetIndex, 0, Math.Max(0, names.Length - 1));
        ImGui.SetNextItemWidth(160 * Theme.Current.Metrics.Scale);
        using (Ui.Disabled(names.Length == 0))
            Ui.Combo("##preset", ref presetIndex, names.Length == 0 ? ["No presets"] : names);
        ImGui.SameLine();
        if (Ui.IconButton("preset-apply", FontAwesomeIcon.Check, "Apply the preset", names.Length > 0))
            editor.ApplyPreset(names[presetIndex]);
        ImGui.SameLine();
        if (Ui.IconButton("preset-delete", FontAwesomeIcon.Trash, "Delete the preset", names.Length > 0, danger: true))
            editor.DeletePreset(names[presetIndex]);
        ImGui.SetNextItemWidth(160 * Theme.Current.Metrics.Scale);
        ImGui.InputTextWithHint("##preset-name", "New preset's name", ref presetName, 64);
        ImGui.SameLine();
        if (Ui.IconButton("preset-save", FontAwesomeIcon.Save, "Save the categories shown now as this preset (replacing one of that name)",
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
        Ui.TabStrip("map-page", MapPageNames, ref mapPage);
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
            Ui.HintWrapped(model.Partial(0) is { Bones.Length: > 0 } ? "This skeleton has none of the map's bones. Pick them under All bones." : "The skeleton is still being read.");
        }

        for (var i = 0; i < mapSpots.Count; i++)
        {
            var spot = mapSpots[i];
            var bone = spot.Bone;
            var selected = editor.Selection.Contains(bone.Name);
            var locked = editor.IsLocked(bone);
            var edited = editor.IsEdited(bone);
            drawList.AddCircleFilled(spot.At, radius + 1.5f * scale, 0xC0000000);
            drawList.AddCircleFilled(spot.At, radius, ImGui.GetColorU32(p.Panel));
            if (selected)
                drawList.AddCircleFilled(spot.At, radius - 1.5f * scale, ImGui.GetColorU32(p.Accent with { W = locked ? .4f : .85f }));
            drawList.AddCircle(spot.At, radius, ImGui.GetColorU32(locked ? p.Disabled : edited ? p.Info : p.Text with { W = .8f }), 0, (edited ? 2.5f : 1.5f) * scale);
            if (bone == primary)
                drawList.AddCircle(spot.At, radius + 3 * scale, ImGui.GetColorU32(p.Accent), 0, 1.5f * scale);
            if (i == hover)
                drawList.AddCircle(spot.At, radius + 1 * scale, ImGui.GetColorU32(p.Text), 0, 1.5f * scale);
            if (locked)
                using (Fonts.Icons())
                    drawList.AddText(spot.At + new Vector2(radius, -radius * 2.2f), ImGui.GetColorU32(p.Muted), LockGlyph);
        }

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
            Ui.Hint(editor.OnlyMoved && model.Partial(0) is { Bones.Length: > 0 } ? "No moved bone to show. Untick Only moved bones to see the others." : "The skeleton is still being read.");
        else if (search.Length > 0)
        {
            if (!string.Equals(search, hitsFor, StringComparison.Ordinal))
                FindHits(editor, model);
            foreach (var bone in hits)
            {
                Row(editor, bone, ImGui.Selectable(Label(bone), editor.Selection.Contains(bone.Name)));
            }
            if (hits.Count == 0)
                Ui.Hint("No bone matches.");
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
        if (ImGui.MenuItem("Select descendants"))
            editor.SelectDescendants(bone, false);
        if (ImGui.MenuItem("Add descendants"))
            editor.SelectDescendants(bone, true);
        ImGui.Separator();
        var locked = editor.IsLocked(bone);
        if (ImGui.MenuItem(locked ? "Unlock" : "Lock"))
            editor.SetLock(bone, !locked);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("A locked bone keeps its own pose: the gizmo, the ball and the fields leave it alone, edits of several bones and the resets skip it, and IK doesn't bend it. It still follows its parent.");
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

    private void DrawEditor(PoseEditor editor)
    {
        if (editor.PrimaryBone is not { } bone)
        {
            Ui.HintWrapped("Pick a bone in the list or on the character.");
            return;
        }
        Ui.SectionHeader(BoneNames.Readable(bone.Name), bone.Name);
        var locked = editor.PrimaryLocked;
        if (Ui.IconButton("lock", locked ? FontAwesomeIcon.Lock : FontAwesomeIcon.LockOpen,
                locked ? "Unlock the bone." : "Lock the bone: the gizmo, the ball and the fields leave it alone, edits of several bones and the resets skip it, and IK doesn't bend it."))
            editor.SetLock(bone, !locked);
        ImGui.SameLine();
        DrawMirrorMode(editor, bone);
        if (locked)
        {
            ImGui.SameLine();
            Ui.Hint("Locked");
        }
        if (editor.FaceCameraTurnsHead)
            Ui.Banner("face-camera", Severity.Warning, "GPose's Face Camera is on: the game turns the head and neck after Instant Pose, so their edits don't show.");
        if (editor.SpansPartials)
            Ui.HintWrapped("The selection spans the body and the face or hair: an edit changes only the selected bones in the primary bone's part.");
        if (editor.PrimaryTransform() is not { } transform)
        {
            Ui.Hint("The bone can't be read this frame.");
            return;
        }

        var axes = (int)editor.Axes;
        if (Ui.TabStrip("axes", AxesNames, ref axes))
            editor.Axes = (GizmoAxes)axes;
        Ui.Tooltip("Whose axes the ball's rings and the gizmo use: the bone's own, or the character's.");
        using (Ui.Disabled(locked))
            DrawBall(editor, transform);

        var operation = (int)editor.Operation;
        Ui.Label("Gizmo");
        if (Ui.TabStrip("operation", OperationNames, ref operation))
            editor.Operation = (GizmoOperation)operation;
        DrawIk(editor);
        var pivot = editor.Pivot;
        if (ImGui.Checkbox("Pivot##gizmo-pivot", ref pivot))
            editor.Pivot = pivot;
        Ui.Tooltip("With several bones selected, a turn turns them together about the primary bone, as one piece, without IK. Off, each turns about itself.");
        ImGui.Spacing();
        using (Ui.Disabled(locked))
            DrawFields(editor, transform);
    }

    /// <summary>
    /// Brio's mirror mode button (<c>UI/Controls/Editors/PosingEditorCommon.cs</c>, <c>DrawMirrorModeSelect</c>): it shows the primary
    /// bone's mode and a click (or its hotkey, Ctrl+M by default) moves it on, None, Copy, Mirror; greyed for a bone without a twin.
    /// </summary>
    private static void DrawMirrorMode(PoseEditor editor, Bone bone)
    {
        var mode = editor.MirrorModeOf(bone);
        var icon = mode switch { MirrorMode.Copy => FontAwesomeIcon.Link, MirrorMode.Mirror => FontAwesomeIcon.YinYang, _ => FontAwesomeIcon.Unlink };
        var key = KeyText(editor, HotkeyAction.CycleMirrorMode);
        var tip = mode switch
        {
            MirrorMode.Copy => $"Mirror mode: Copy. An edit to this bone gives its twin the same turn in its own axes (an IK drag: the same move, solved for the twin). Click or {key} for Mirror.",
            MirrorMode.Mirror => $"Mirror mode: Mirror. An edit to this bone gives its twin the change mirrored across the body (an IK drag: the mirrored move, solved for the twin). Click or {key} for none.",
            _ => $"Mirror mode: none. Click or {key} to give this bone's edits to its twin on the other side too.",
        };
        if (Ui.IconButton("mirror-mode", icon, editor.HasTwin(bone) ? tip : "This bone has no twin on the other side.", editor.HasTwin(bone)))
            editor.CycleMirrorMode();
    }

    /// <summary>
    /// The IK row, after Instant Edit's gizmo row (<c>Ui/Timeline/BoneEditor.cs</c>, <c>DrawGizmoChoice</c>): the IK box with its tip, the
    /// Hold boxes while a drag moves the hips, the head or a back bone, and the Bend slider while it drags a hand or a foot.
    /// </summary>
    private void DrawIk(PoseEditor editor)
    {
        var choice = editor.Choice;
        using (Ui.Disabled(!choice.IkEnabled))
        {
            var ik = choice.Ik;
            if (ImGui.Checkbox("IK##gizmo-ik", ref ik))
                editor.Ik = ik;
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(choice.Tip);
        if (choice.Ik && !editor.MotionFrozen)
            Ui.HintWrapped("The game's motion is running: IK solves and held hands and feet hold against the pose at the drag's start. " +
                           "Freeze motion in GPose for a still pose.");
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
        Ui.Tooltip("Turns the knee or elbow around the line to the aim as you drag. Ctrl+click to type.");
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
                ? "Ticked bones stay put while you drag the hips. Select a bone, then Ctrl+click the hips to add it."
                : end == PinChains.Head
                    ? "Ticked bones stay put while you drag the head. Select a bone, then Ctrl+click the head to add it."
                    : "Ticked bones stay put while you drag the back. Select a bone, then Ctrl+click the back bone to add it.");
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
                if (ImGui.Checkbox($"{label}##hold-{bone}", ref held))
                    holds.Hold(head, bone, held);
                any |= held;
                Ui.Tooltip(BoneNames.Readable(bone));
            }
        }
        if (!any)
            Ui.HintWrapped(!head ? "Nothing holds; the hips move alone." : end == PinChains.Head ? "Nothing holds; the whole body follows the head." : "Nothing holds; the whole body follows the back.");
    }

    private void DrawBall(PoseEditor editor, MotionTransform transform)
    {
        ballHovered = false;
        if (editor.Live() is not { } live || GameCamera.Read() is not { } camera || GameCamera.ViewRotation(camera.View) is not { } view)
            return;
        var size = MathF.Min(ImGui.GetContentRegionAvail().X, 220 * Theme.Current.Metrics.Scale);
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
        Ui.Tooltip("Drag a ring or turn the wheel over it to turn the bone; Shift turns finer, a right click locks the ring.");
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
        Ui.Label("Rotation", "Degrees about X, Y and Z in the character's model space.");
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
    /// The hotkeys (<see cref="Hotkeys"/>, Brio's action table polled as its <c>InputManagerService</c> does), while the window has focus and
    /// no field takes text: each bound key is asked about once a frame, and only when a binding on it matches the modifiers held, so a
    /// plain Z or Y stays the game's (as Instant Edit's Bones panel). The action runs through <see cref="PoseEditor.Run"/>.
    /// </summary>
    private void HandleKeys(PoseEditor editor)
    {
        // Clear selection's key, asked about while bones were selected, is the game's again once none is.
        if (Hotkeys.Unasked(editor.HotkeyTable, editor.Selection.Count > 0) is { } unasked)
            keys.Unask(unasked);
        if (!ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows) || ImGui.GetIO().WantTextInput)
            return;
        keys.Claim();
        if (ImGui.IsAnyItemActive() || ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopupId | ImGuiPopupFlags.AnyPopupLevel))
            return;
        var table = editor.HotkeyTable;
        foreach (var key in Hotkeys.Keys(table))
        {
            // Clear selection with nothing selected isn't asked about: asked, its key would be taken, and an Escape couldn't close the window.
            if (Hotkeys.Match(table, key, keys.Ctrl, keys.Shift, keys.Alt) is { } action && (action != HotkeyAction.ClearSelection || editor.Selection.Count > 0) &&
                keys.Pressed(editor.HotkeyOf(action)))
                editor.Run(action);
        }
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

    private static string KeyName(int key) => ((VirtualKey)key).GetFancyName();

    // ---- Actor ----

    /// <summary>
    /// The actor's model transform (Brio's <c>ModelPosingCapability</c>): its place, turn (degrees) and scale in the world, a field taken
    /// begins a change and letting go ends it as one undo step; Reset puts it back where the game had it.
    /// </summary>
    private void DrawActorSection(PoseEditor editor)
    {
        if (!ImGui.CollapsingHeader("Actor##actor-section"))
            return;
        if (!editor.ModelEditing)
        {
            if (editor.ModelNow() is not { } now)
            {
                Ui.Hint("The actor's place can't be read this frame.");
                return;
            }
            actorPosition = now.Position;
            actorEuler = BoneOffset.ToEuler(now.Rotation);
            actorScale = now.Scale;
        }
        Ui.Label("Position", "Where the whole actor stands in the world.");
        ModelField(editor, ImGui.DragFloat3("##actor-position", ref actorPosition, .01f, 0, 0, "%.3f"));
        Ui.Label("Rotation", "Degrees about X, Y and Z in the world.");
        ModelField(editor, ImGui.DragFloat3("##actor-rotation", ref actorEuler, .5f, 0, 0, "%.1f°"));
        Ui.Label("Scale");
        ModelField(editor, ImGui.DragFloat3("##actor-scale", ref actorScale, .005f, ActorTransform.MinScale, 100, "%.3f"));
        if (Ui.IconButton("actor-reset", FontAwesomeIcon.Undo, "Put the actor back where the game had it, as one undo step.", editor.CanChange && editor.ModelSet))
            editor.ModelReset();
        ImGui.SameLine();
        Ui.Hint(editor.ModelSet ? "Moved by Instant Pose" : "Where the game has it");
        ImGui.Separator();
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

        Ui.Label("Follow", "Which parts follow the gaze. The others keep the pose the game and your edits give them.");
        // The boxes wrap under each other at the label's gutter when the pane is too narrow for the row.
        var gutter = ImGui.GetCursorPosX();
        GazePart(gazes, id, gaze, GazeParts.Eyes, "Eyes", "The eyes turn toward the gaze, up to 30° from where the head faces.");
        GazeNextBox(gutter, "Head");
        GazePart(gazes, id, gaze, GazeParts.Head, "Head", "The neck and head turn toward the gaze, within a neck's natural range.");
        GazeNextBox(gutter, "Body");
        GazePart(gazes, id, gaze, GazeParts.Body, "Body", "The upper back turns toward the gaze, sideways only and a little, as the game's own look-at does; the shoulders and arms go with it.");

        var mode = (int)gaze.Mode;
        if (Ui.TabStrip("gaze-mode", GazeModeNames, ref mode))
            SetGaze(gazes, id, WithMode(session, id, gaze, (GazeMode)mode));
        Ui.Tooltip("Game's: no gaze, the pose as the game gives it. Camera: follows the camera. Position: a spot in the world. Actor: another actor's eyes.");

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
                Ui.Tooltip("The spot to look at, in the world.");
                if (Ui.IconButton("gaze-at-camera", FontAwesomeIcon.Video, "Put the spot where the camera is now.", session.Gaze.CameraPosition != null))
                    SetGaze(gazes, id, gaze with { Position = session.Gaze.CameraPosition ?? gaze.Position });
                ImGui.SameLine();
                if (Ui.IconButton("gaze-ahead", FontAwesomeIcon.LocationArrow, "Put the spot a metre ahead of the actor's eyes, where it faces."))
                {
                    if (session.Gaze.Ahead(id) is { } ahead)
                        SetGaze(gazes, id, gaze with { Position = ahead });
                    else
                        gazeProblem = "The actor's eyes can't be read this frame.";
                }
                break;
            }
            case GazeMode.Actor:
                DrawGazeTarget(session, gazes, id, gaze);
                break;
        }

        if (gaze.Active && gazes.AimOf(id) == null)
            Ui.HintWrapped(gaze.Mode switch
            {
                GazeMode.Camera => "The camera can't be read this frame; nothing is turned meanwhile.",
                GazeMode.Actor => "The actor it looks at can't be read this frame; nothing is turned meanwhile.",
                _ => "Waiting for the next frame.",
            });
        if (gaze.Active && GazeRules.Overlap(gaze.Parts, session.Edits.Snapshot, actor.ObjectIndex) is { Length: > 0 } overlap)
            Ui.HintWrapped($"Edited bones the gaze also turns: {string.Join(", ", overlap.Select(BoneNames.Readable))}. The gaze turns them first and the edits add on top.");

        if (Ui.IconButton("gaze-clear", FontAwesomeIcon.Eraser, "Clear: the eyes, head and body go back to the pose the game and your edits give them.", gazes.Get(id) != null))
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
        if (ImGui.Checkbox($"{label}##gaze-{label}", ref on))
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
        Ui.Tooltip(others.Count == 0 ? "No other actor is tracked." : "The actor to look at: between its eyes, or its head, or its eye height when neither can be read.");
    }

    private void SetGaze(ActorGazes gazes, ActorId id, ActorGaze gaze) => gazeProblem = gazes.Set(id, gaze);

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
            Ui.Hint("The actor's statuses can't be read this frame.");
        else if (list.Count == 0)
            Ui.Hint("No status effects.");
        else
            foreach (var (status, added) in list)
            {
                var name = statuses.Name(status.Id);
                if (Ui.IconButton($"status-remove-{status.Slot}", FontAwesomeIcon.Times,
                        added ? $"Remove {name}." : $"Remove {name}. Instant Pose didn't add it, so it isn't put back."))
                    statusProblem = statuses.Remove(id, status.Id, status.Slot);
                ImGui.SameLine();
                ImGui.TextUnformatted($"{name} ({status.Id})");
                Ui.Tooltip(added ? "Added here: it comes off with Clear, when GPose ends and when the plugin unloads."
                    : "The game's or another tool's: Instant Pose never takes it off by itself.");
                if (added)
                {
                    ImGui.SameLine();
                    Ui.Hint("added");
                }
            }

        if (Ui.IconTextButton(FontAwesomeIcon.Plus, "Add##status-add", "Pick a status effect to add. Local only: nobody else sees it."))
        {
            statusSearch = string.Empty;
            statusFoundFor = null;
            ImGui.OpenPopup("status-picker");
        }
        ImGui.SameLine();
        var ours = statuses.Ours(id).Count;
        if (Ui.IconButton("status-clear", FontAwesomeIcon.Eraser, "Clear: take off the status effects Instant Pose added to this actor.", ours > 0))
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
            Ui.Hint("Reading the status list...");
            ImGui.EndPopup();
            return;
        }
        if (ImGui.IsWindowAppearing())
            ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(260 * scale);
        Ui.SearchBox("##status-search", ref statusSearch, "Search by name or id");
        ImGui.Checkbox("A visual effect only##status-vfx", ref statusVfxOnly);
        Ui.Tooltip("Brio's filter: only the status effects that show something on the actor.");
        if (statusFoundFor != (statusSearch, statusVfxOnly, rows.Count))
        {
            statusFoundFor = (statusSearch, statusVfxOnly, rows.Count);
            statusFound = [.. StatusCatalog.Search(rows, statusSearch, statusVfxOnly)];
        }
        if (session.StatusSheet.Problem is { } problem)
            Ui.HintWrapped($"The Status sheet couldn't be read: {problem}");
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

    // ---- Actors tab ----

    /// <summary>
    /// The actor list (p3-map section 3), a tab of its own because the Pose tab's panes are full (the actor picker there still switches
    /// actors): New actor, a copy of your character, with its options; Add from the world, a copy of another player or an NPC
    /// (<see cref="DrawWorldPicker"/>); the picked rows cloned or deleted together; Delete all spawned after
    /// a Yes; then a row per tracked actor, you first, our spawns with their companions, every other actor marked not ours. A click poses the
    /// row's actor, Ctrl or Shift picks rows. Each row hides or shows, renames in this list, moves to you or under the camera, clones, and,
    /// ours only, deletes. The presets come under the list (<see cref="PresetPanel"/>), and outside GPose too.
    /// </summary>
    private void DrawActors(PoseEditor editor)
    {
        if (Roster is not { } roster)
            return;
        // The actor posed, moved on when its own went, as on the Pose tab.
        editor.Refresh();
        var session = editor.Session;
        if (!session.GPose.IsGPosing)
        {
            Ui.EmptyState(FontAwesomeIcon.Camera, "Not in GPose", "Enter GPose to spawn and manage actors.");
            // Presets can be made and edited anywhere; they spawn only in GPose.
            presets.Draw(session, roster);
            return;
        }
        var rows = roster.Rows();
        var you = rows.FirstOrDefault(row => row.Kind == ActorKind.Yours);
        var newRefused = you == null ? "Your GPose character isn't tracked yet." : roster.Refusal(you, ActorAction.Clone);
        if (Ui.PrimaryButton("New actor", FontAwesomeIcon.UserPlus, newRefused == null))
            actorsProblem = roster.Clone(you!.Index, roster.ReserveCompanion, roster.CopyPosition).Problem;
        Ui.Tooltip(newRefused ?? "Spawns a copy of your character. It isn't picked or targeted.");
        ImGui.SameLine();
        if (Ui.IconButton("spawn-options", FontAwesomeIcon.Cog, "Options for new actors and clones"))
            ImGui.OpenPopup("spawn-options");
        if (ImGui.BeginPopup("spawn-options"))
        {
            CloseOnEscape();
            var reserve = roster.ReserveCompanion;
            if (ImGui.Checkbox("Reserve a companion slot", ref reserve))
                roster.ReserveCompanion = reserve;
            Ui.Tooltip("Lets the copy take the source's companion, mount or ornament, and lets you give it one from its row.");
            var copyPosition = roster.CopyPosition;
            if (ImGui.Checkbox("Spawn where the source is drawn", ref copyPosition))
                roster.CopyPosition = copyPosition;
            Ui.Tooltip("Uses the drawn spot, which includes heels and seat offsets. Off: the source's own spot.");
            ImGui.EndPopup();
        }
        ImGui.SameLine();
        if (Ui.IconTextButton(FontAwesomeIcon.Globe, "Add from the world",
                "Spawns a copy of another player or an NPC drawn around you, where it stands, without a companion slot. The original is left as it is."))
        {
            worldSearch = string.Empty;
            ImGui.OpenPopup("world-actors");
        }
        DrawWorldPicker(roster);
        ImGui.SameLine();
        var picked = session.Picks.Count;
        if (Ui.IconTextButton(FontAwesomeIcon.Clone, $"Clone picked ({picked})", "Clones each picked actor, with the options beside New actor.", enabled: picked > 0))
            actorsProblem = roster.ClonePicked().Problem;
        ImGui.SameLine();
        var pickedOurs = roster.PickedOurs;
        if (Ui.IconTextButton(FontAwesomeIcon.Trash, $"Delete picked ({pickedOurs})", "Deletes the picked actors Instant Pose spawned. Other actors are left alone.",
                enabled: pickedOurs > 0))
        {
            roster.DeletePicked();
            actorsProblem = null;
        }

        var spawned = session.Spawns.Count;
        confirmDeleteAll &= spawned > 0;
        if (confirmDeleteAll)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Theme.Current.Palette.Warning, spawned == 1 ? "Delete the spawned actor?" : $"Delete all {spawned} spawned actors?");
            ImGui.SameLine();
            if (ImGui.Button("Yes##actors-delete-all"))
            {
                session.Spawns.DeleteAll();
                confirmDeleteAll = false;
            }
            ImGui.SameLine();
            if (ImGui.Button("No##actors-keep-all"))
                confirmDeleteAll = false;
        }
        else
        {
            if (Ui.DangerButton("Delete all spawned", spawned > 0))
                confirmDeleteAll = true;
            Ui.Tooltip("Deletes every actor Instant Pose spawned, after a Yes. Other actors are left alone.");
        }
        if (actorsProblem != null)
            Ui.Banner("actors-problem", Severity.Warning, actorsProblem);
        Ui.HintWrapped("Click an actor to pose it. Ctrl+click or Shift+click picks several to clone or delete.");

        DrawActorTable(editor, roster, rows);
        ImGui.Spacing();
        presets.Draw(session, roster);
    }

    /// <summary>
    /// The Add from the world picker: a search and the actors from the world a spawn can copy (another player, a battle NPC or an event NPC,
    /// drawn; <see cref="WorldSources"/>), nearest first, read again every frame it is open; a click spawns its copy. Ktisis's overworld list
    /// (<c>Services/Game/ActorService.cs</c>, GPL-3.0), without its hover highlight.
    /// </summary>
    private void DrawWorldPicker(ActorRoster roster)
    {
        if (!ImGui.BeginPopup("world-actors"))
            return;
        CloseOnEscape();
        if (ImGui.IsWindowAppearing())
            ImGui.SetKeyboardFocusHere();
        var scale = Theme.Current.Metrics.Scale;
        ImGui.SetNextItemWidth(320 * scale);
        Ui.SearchBox("##world-search", ref worldSearch, "Search by name or kind");
        // Each name as shown (a player's hidden with the setting on), so the search never finds a hidden name.
        var actors = roster.WorldActors(worldSearch, shownNames: true);
        if (ImGui.BeginChild("##world-list", new Vector2(320 * scale, 300 * scale)))
        {
            if (actors.Count == 0)
                Ui.Hint(worldSearch.Trim().Length == 0 ? "No other player or NPC is drawn around you." : "None matches the search.");
            foreach (var actor in actors)
            {
                var name = actor.Name;
                var distance = actor.Distance is { } metres ? $"{metres:0.0} m" : "distance unknown";
                if (ImGui.Selectable($"{name} ({WorldSources.Label(actor.Kind)}, {distance})##world-{actor.ObjectIndex}"))
                {
                    actorsProblem = roster.AddFromWorld(actor.ObjectIndex, actor.Address).Problem;
                    ImGui.CloseCurrentPopup();
                }
                Ui.Tooltip($"Object {actor.ObjectIndex}. Click to spawn a copy where it stands.");
            }
        }
        ImGui.EndChild();
        ImGui.EndPopup();
    }

    /// <summary>A row per tracked actor: its name, whose it is (and whether it is the GPose target), its buttons.</summary>
    private void DrawActorTable(PoseEditor editor, ActorRoster roster, List<ActorRow> rows)
    {
        if (!ImGui.BeginTable("actor-list", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit))
            return;
        ImGui.TableSetupColumn("Actor", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Whose", ImGuiTableColumnFlags.WidthFixed);
        ImGui.TableSetupColumn("Actions", ImGuiTableColumnFlags.WidthFixed);
        var target = roster.TargetIndex;
        foreach (var row in rows)
        {
            ImGui.PushID(row.Index);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            DrawActorName(editor, roster, row, rows);
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            Ui.Hint(row.Spawn is { Settled: false } ? "Being drawn" : ActorRules.Label(row.Kind));
            if (row.Index == target)
            {
                ImGui.SameLine();
                Ui.Icon(FontAwesomeIcon.Crosshairs, Theme.Current.Palette.Muted);
                Ui.Tooltip("The GPose target");
            }
            ImGui.TableNextColumn();
            DrawActorButtons(editor, roster, row);
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    /// <summary>A row's name: marked while it is the actor posed, a click poses it (Ctrl or Shift picks it), its tooltip the game's name and its spawn's notes.</summary>
    private void DrawActorName(PoseEditor editor, ActorRoster roster, ActorRow row, List<ActorRow> rows)
    {
        var p = Theme.Current.Palette;
        var posing = row.Index == editor.ActorIndex;
        ImGui.AlignTextToFramePadding();
        Ui.Icon(FontAwesomeIcon.Child, posing ? p.Accent : p.Disabled);
        if (posing)
            Ui.Tooltip("The actor you pose");
        ImGui.SameLine();
        if (ImGui.Selectable($"{row.Shown}##actor-row", editor.Session.Picks.Contains(row.Id)))
            actorsProblem = roster.Click(row, keys.Ctrl, keys.Shift, rows);
        var tip = $"{row.GameShown}, object {row.Index}";
        if (row.GameShown != row.GameName)
            tip += "\nA player's name, hidden (Settings, Hide player names).";
        if (row.Renamed)
            tip += "\nRenamed in this list only; the game keeps its own name.";
        if (row.Spawn is { } spawn)
        {
            if (spawn.Preset != null)
                tip += editor.Session.Presets.Find(spawn.Preset.Value) is { } preset ? $"\nFrom the preset {preset.Name}" : "\nFrom a preset since deleted";
            if (spawn.World is { } world)
                tip += $"\nCopied from {ShownNames.World(world.Name, world.Kind, world.ObjectIndex, roster.HidePlayerNames)} " +
                       $"({WorldSources.Label(world.Kind)}, object {world.ObjectIndex}) in the world";
            if (spawn.Collection != null)
                tip += $"\nPenumbra collection: {spawn.Collection}";
            if (spawn.CompanionSlot)
                tip += $"\nCompanion: {roster.Companions.Describe(spawn.Companions)}";
            foreach (var note in spawn.Notes)
                tip += "\n" + note;
        }
        Ui.Tooltip(tip + "\nClick to pose it. Ctrl+click or Shift+click picks it.");
    }

    /// <summary>A row's buttons: hide or show (the state the game draws now), rename, Move to you, Move to camera, clone, delete (ours only), companion (ours with a slot only).</summary>
    private void DrawActorButtons(PoseEditor editor, ActorRoster roster, ActorRow row)
    {
        var hidden = row.Visible == false;
        var refused = roster.Refusal(row, ActorAction.Hide);
        if (Ui.IconButton("visible", hidden ? FontAwesomeIcon.EyeSlash : FontAwesomeIcon.Eye,
                refused ?? (hidden ? "Hidden. Click to show it." : "Shown. Click to hide it; a redraw shows it again."), refused == null))
            actorsProblem = roster.SetVisible(row.Index, hidden);
        ImGui.SameLine();
        if (Ui.IconButton("rename", FontAwesomeIcon.Pen, "Rename it in this list. The game keeps its own name."))
        {
            renaming = row.Index;
            // A hidden player's name isn't put in the box: it starts empty, with the hidden label as its hint.
            renameText = row.Renamed || row.GameShown == row.GameName ? row.Name : string.Empty;
            ImGui.OpenPopup("rename");
        }
        if (renaming == row.Index && ImGui.BeginPopup("rename"))
        {
            CloseOnEscape();
            if (ImGui.IsWindowAppearing())
                ImGui.SetKeyboardFocusHere();
            ImGui.SetNextItemWidth(200 * Theme.Current.Metrics.Scale);
            var enter = ImGui.InputTextWithHint("##rename-text", row.GameShown, ref renameText, ActorNames.MaxLength, ImGuiInputTextFlags.EnterReturnsTrue);
            if (ImGui.Button("Rename##rename-apply") || enter)
            {
                actorsProblem = roster.Rename(row.Index, renameText);
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button("Game's name##rename-clear"))
            {
                actorsProblem = roster.Rename(row.Index, null);
                ImGui.CloseCurrentPopup();
            }
            Ui.Tooltip($"Shows \"{row.GameShown}\" again.");
            ImGui.EndPopup();
        }
        ImGui.SameLine();
        refused = roster.Refusal(row, ActorAction.MoveToYou);
        if (Ui.IconButton("move-to-you", FontAwesomeIcon.Magnet, refused ?? "Move to you: puts it where your character is drawn, facing your way.", refused == null))
            actorsProblem = roster.MoveToYou(row.Index);
        ImGui.SameLine();
        refused = roster.Refusal(row, ActorAction.MoveToCamera) ?? editor.ModelBlocked;
        if (Ui.IconButton("move-to-camera", FontAwesomeIcon.Video, refused ?? "Move to camera: puts it under the camera, at its own height. One undo step.", refused == null))
            actorsProblem = roster.MoveToCamera(row.Index);
        ImGui.SameLine();
        refused = roster.Refusal(row, ActorAction.Clone);
        if (Ui.IconButton("clone", FontAwesomeIcon.Clone, refused ?? "Clone: spawns a copy of it, with the options beside New actor.", refused == null))
            actorsProblem = roster.Clone(row.Index, roster.ReserveCompanion, roster.CopyPosition).Problem;
        ImGui.SameLine();
        refused = roster.Refusal(row, ActorAction.Delete);
        if (Ui.IconButton("delete", FontAwesomeIcon.Trash, refused ?? "Delete it.", refused == null, danger: true))
            actorsProblem = roster.Delete(row.Index);
        ImGui.SameLine();
        DrawCompanionButton(roster, row);
    }

    /// <summary>
    /// A row's minion, mount or ornament (Brio's <c>CompanionWidget</c> and <c>CompanionSelector</c>, GPL-3.0): a button whose tooltip says
    /// what the actor has out, opening a picker with a search, None and every minion, mount and ornament by name. Disabled, with why, on a row
    /// the rules don't allow (<see cref="ActorRules.CompanionRefusal"/>).
    /// </summary>
    private void DrawCompanionButton(ActorRoster roster, ActorRow row)
    {
        var refused = roster.Refusal(row, ActorAction.Companion);
        var spawn = row.Spawn;
        var tip = refused ?? (spawn?.CompanionPending is { } pending
            ? $"Setting up {roster.Companions.Describe(pending)}. Click to change."
            : $"Companion: {roster.Companions.Describe(spawn?.Companions ?? default)}. Click to change.");
        if (Ui.IconButton("companion", FontAwesomeIcon.Paw, tip, refused == null))
        {
            companionRow = row.Index;
            companionSearch = string.Empty;
            companionFoundFor = null;
            ImGui.OpenPopup("companion");
        }
        if (companionRow != row.Index || !ImGui.BeginPopup("companion"))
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
        var now = spawn?.Companions ?? default;
        if (ImGui.BeginChild("##companion-list", new Vector2(260 * scale, 300 * scale)))
        {
            if (ImGui.Selectable("None##companion-none", !now.Any))
            {
                actorsProblem = roster.SetCompanion(row.Index, CompanionKind.None, 0);
                ImGui.CloseCurrentPopup();
            }
            foreach (var entry in companionFound)
            {
                if (ImGui.Selectable($"{entry.Name} ({CompanionCatalog.KindName(entry.Kind)})##{entry.Kind}{entry.Id}", now.Id(entry.Kind) == entry.Id))
                {
                    actorsProblem = roster.SetCompanion(row.Index, entry.Kind, entry.Id);
                    ImGui.CloseCurrentPopup();
                }
            }
        }
        ImGui.EndChild();
        ImGui.EndPopup();
    }

    // ---- Pose files ----

    /// <summary>
    /// The pose file panel, in the right pane while it is open: a source picked and read (a .pose file of Brio's, Ktisis's or Anamnesis's,
    /// a .cmp, a .livepose, the clipboard, Brio's A-pose or T-pose, another actor, the last import again), what to know about it, the
    /// import's options (p2-map section 4) and presets with the live preview they change, Apply and Cancel; the actor's stash; then saving
    /// the actor's pose to a file in Brio's shape, with details, or to the clipboard. Options as Ktisis's import dialog
    /// (<c>Interface/Windows/Import/PoseImportDialog.cs</c>) and Brio's importer buttons offer them; the sources as Brio's pose menu
    /// (<c>UI/Controls/Stateless/FileUIHelpers.cs</c>).
    /// </summary>
    private void DrawImport(PoseEditor editor, ImportPreview import)
    {
        import.Seen();
        Ui.SectionHeader("Pose file", import.Label);
        if (Ui.PrimaryButton("Open", FontAwesomeIcon.FolderOpen, !import.Loading))
            dialogs.OpenFileDialog("Open a pose", "Poses{.pose,.cmp,.livepose},Pose files{.pose},CMTool poses{.cmp},LivePose files{.livepose}", (ok, paths) =>
            {
                if (ok && paths.Count > 0)
                    import.Load(paths[0]);
            }, 1, import.Folder, false);
        Ui.Tooltip("Pick a .pose file (Brio, Ktisis or Anamnesis), a .cmp (CMTool) or a .livepose (Instant Edit). Its pose shows on the actor until you apply or cancel it.");
        ImGui.SameLine();
        if (Ui.IconButton("import-library", FontAwesomeIcon.Images, "The pose library: your pose folders as pictures, the favourites and the autosaves", Library != null))
            Library!.ShowPoses();
        ImGui.SameLine();
        if (Ui.IconButton("import-paste", FontAwesomeIcon.Paste, "Import the pose on the clipboard (Brio's copy, or a .pose file's text)", !import.Loading))
            import.Paste(ImGui.GetClipboardText() ?? string.Empty);
        ImGui.SameLine();
        if (Ui.IconButton("import-reapply", FontAwesomeIcon.Redo, "Import the actor's last applied pose again, with the options it had (the actor isn't moved again)", !import.Loading && import.CanReapply))
            import.Reapply();
        ImGui.SameLine();
        if (ImGui.Button("A-pose") && !import.Loading)
            import.LoadBuiltIn(BuiltInPoses.APose);
        Ui.Tooltip("Brio's A-pose: rotations only, on the body.");
        ImGui.SameLine();
        if (ImGui.Button("T-pose") && !import.Loading)
            import.LoadBuiltIn(BuiltInPoses.TPose);
        Ui.Tooltip("Brio's T-pose: rotations only, on the body.");
        ImGui.SameLine();
        using (Ui.Disabled(import.Loading))
            if (ImGui.Button("From actor"))
                ImGui.OpenPopup("import-actor");
        Ui.Tooltip("Another GPose actor's pose as it shows now.");
        if (ImGui.BeginPopup("import-actor"))
        {
            var any = false;
            for (var i = 0; i < actorIndices.Length; i++)
            {
                if (actorIndices[i] == editor.ActorIndex)
                    continue;
                any = true;
                if (ImGui.Selectable(actorLabels[i]))
                    import.LoadActor(actorIndices[i]);
            }
            if (!any)
                Ui.Hint("No other actor.");
            ImGui.EndPopup();
        }

        if (import.Loading)
            Ui.Hint("Reading the pose...");
        else if (import.Error is { } error)
            Ui.Banner("import-error", Severity.Error, error);
        else if (import.File is { } file)
        {
            if (file != fileShown)
            {
                fileShown = file;
                var slots = ImportChoice.OtherSlots.Where(slot => file.SlotBones(slot).Count > 0).Select(slot => SlotChoice.Label(slot).ToLowerInvariant()).ToArray();
                fileText = $"{file.Bones.Count} bones{(slots.Length > 0 ? $", with the {string.Join(", ", slots)}" : "")}" +
                           $"{(file.Tool.Length > 0 ? $", saved by {file.Tool}" : "")}";
            }
            Ui.Hint(fileText);
        }
        if (import.Plan is { } plan)
            foreach (var note in plan.Notes)
                Ui.HintWrapped(note);
        if (import.LeftOut is { } leftOut)
            Ui.HintWrapped(leftOut);
        if (import.ModelProblem is { } modelProblem)
            Ui.HintWrapped(modelProblem);

        if (import.Previewing)
        {
            if (Ui.PrimaryButton("Apply", FontAwesomeIcon.Check))
                import.Apply();
            Ui.Tooltip("Keeps the imported pose, as one undo step.");
            ImGui.SameLine();
            if (ImGui.Button("Cancel##import-cancel"))
                import.Cancel();
            Ui.Tooltip("Puts the pose back as it was.");
        }
        else if (import.File != null && !import.Pending)
        {
            if (ImGui.Button("Preview again"))
                import.Restart();
            Ui.Tooltip("Shows the source's pose on the actor again, to apply or cancel.");
        }
        if (import.Message is { } message)
            Ui.Hint(message);

        ImGui.Spacing();
        DrawImportOptions(editor, import);
        ImGui.Spacing();
        DrawImportPresets(import);

        ImGui.Spacing();
        Ui.SectionHeader("Stash", "The actor's edits, kept until GPose ends");
        var previewing = import.Previewing || import.Pending;
        if (ImGui.Button("To stash") && !previewing)
            import.StashEdits();
        Ui.Tooltip(previewing ? "Apply or cancel the preview first." : "Keeps the actor's edits as they are now.");
        ImGui.SameLine();
        using (Ui.Disabled(!import.HasStash))
            if (ImGui.Button("Load from stash"))
                import.LoadStash();
        Ui.Tooltip("Gives the actor the stashed edits back, as one undo step.");

        ImGui.Spacing();
        Ui.SectionHeader("Save", "The actor's pose as it shows now");
        if (Ui.PrimaryButton("Save pose", FontAwesomeIcon.Save, !previewing))
            dialogs.SaveFileDialog("Save the pose", "Pose files{.pose}", "Pose", PoseFiles.Extension, (ok, file) =>
            {
                if (ok)
                    exportProblem = import.Export(file);
            }, import.Folder, false);
        Ui.Tooltip(previewing ? "Apply or cancel the preview first." : "Saves the body, face and hair as Brio saves a pose, so Brio, Ktisis and Anamnesis open it.");
        ImGui.SameLine();
        using (Ui.Disabled(previewing || Details == null))
            if (ImGui.Button("Save with details..."))
                Details!.ShowExport();
        Ui.Tooltip("Saves the pose with an author, a version, tags, a description and a picture, as Brio's export with metadata.");
        ImGui.SameLine();
        if (Ui.IconButton("export-copy", FontAwesomeIcon.Copy, "Copy the pose to the clipboard, for Brio or another Instant Pose", !previewing))
        {
            if (import.ClipboardText(out var problem) is { } text)
                ImGui.SetClipboardText(text);
            exportProblem = problem;
        }
        if (exportProblem != null)
            Ui.Banner("export-error", Severity.Error, exportProblem);
    }

    /// <summary>The importer presets: the built-in ones and the saved, to apply, save the options as, rename and delete.</summary>
    private void DrawImportPresets(ImportPreview import)
    {
        Ui.SectionHeader("Presets", "Named sets of import options");
        var names = ImportPresets.Names(import.Presets);
        importPresetIndex = Math.Clamp(importPresetIndex, 0, names.Length - 1);
        var picked = names[importPresetIndex];
        var builtIn = ImportPresets.IsBuiltIn(picked);
        ImGui.SetNextItemWidth(160 * Theme.Current.Metrics.Scale);
        Ui.Combo("##import-preset", ref importPresetIndex, names);
        ImGui.SameLine();
        if (Ui.IconButton("import-preset-apply", FontAwesomeIcon.Check, "Apply the preset's options"))
            import.ApplyPreset(picked);
        ImGui.SameLine();
        if (Ui.IconButton("import-preset-delete", FontAwesomeIcon.Trash, builtIn ? "A built-in preset can't be deleted" : "Delete the preset", !builtIn, danger: true))
            import.DeletePreset(picked);
        ImGui.SetNextItemWidth(160 * Theme.Current.Metrics.Scale);
        ImGui.InputTextWithHint("##import-preset-name", "Preset's name", ref importPresetName, 64);
        var nameProblem = ImportPresets.Problem(importPresetName);
        ImGui.SameLine();
        if (Ui.IconButton("import-preset-save", FontAwesomeIcon.Save, "Save the options as this preset (replacing one of that name)", nameProblem == null))
        {
            var saved = import.SavePreset(importPresetName);
            importPresetIndex = Array.IndexOf(ImportPresets.Names(import.Presets), saved);
            importPresetName = string.Empty;
            importPresetProblem = null;
        }
        ImGui.SameLine();
        if (Ui.IconButton("import-preset-rename", FontAwesomeIcon.Edit, builtIn ? "A built-in preset can't be renamed" : "Rename the picked preset to this name",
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
            Ui.Hint(importPresetProblem);
    }

    /// <summary>The import's options; a change makes new options, which the preview takes at once.</summary>
    private static void DrawImportOptions(PoseEditor editor, ImportPreview import)
    {
        Ui.SectionHeader("Import", "What the file gives the actor");
        if (import.Reapplied)
            Ui.HintWrapped("The last import's options, for this import only: changes here aren't saved.");
        var options = import.Options;
        var next = options;
        // A source that fixes some options (a .cmp, the A-pose and the T-pose) shows the ones it runs with, unchangeable, and says why.
        var forced = import.Source?.Forced;
        var shown = import.Source?.Effective(options) ?? options;
        bool rotation = shown.Rotation, position = import.Plan?.Positions ?? shown.Position ?? true, scale = shown.Scale;
        using (Ui.Disabled(forced != null))
        {
            if (ImGui.Checkbox("Rotation", ref rotation))
                next = next with { Rotation = rotation };
            ImGui.SameLine();
            if (ImGui.Checkbox("Position", ref position))
                next = next with { Position = position };
            Ui.Tooltip(forced ?? (options.Position == null
                ? "Automatic: on unless the pose is from a different body shape."
                : "Set by hand. The wand beside it goes back to automatic."));
            if (options.Position != null && forced == null)
            {
                ImGui.SameLine();
                if (Ui.IconButton("import-position-auto", FontAwesomeIcon.Magic, "Automatic: on unless the pose is from a different body shape"))
                    next = next with { Position = null };
            }
            ImGui.SameLine();
            if (ImGui.Checkbox("Scale", ref scale))
                next = next with { Scale = scale };
        }
        if (forced != null)
            Ui.HintWrapped(forced);

        var mode = (int)shown.Mode;
        Ui.Label("Parts", "The face is the face and the hair; the body is everything else.");
        using (Ui.Disabled(import.Source?.Kind == SourceKind.Builtin))
            if (Ui.TabStrip("import-mode", ImportModeNames, ref mode))
                next = next with { Mode = (ImportMode)mode };
        var bones = options.SelectedBones ? 1 : 0;
        Ui.Label("Bones", "The whole pose, or only the selected bones: a selected bone under one that isn't takes its pose relative to its parent.");
        if (Ui.TabStrip("import-bones", ImportBoneNames, ref bones))
            next = next with { SelectedBones = bones == 1 };
        if (options.SelectedBones)
        {
            bool descendants = options.Descendants, anchors = options.Anchors;
            if (ImGui.Checkbox("With the bones below them", ref descendants))
                next = next with { Descendants = descendants };
            if (ImGui.Checkbox("Anchor groups", ref anchors))
                next = next with { Anchors = anchors };
            Ui.Tooltip("The top bone of each selected group keeps its place and only turns.");
        }
        bool ears = options.ExcludeEars, guard = options.FaceGuard, onOpen = options.ApplyOnSelect;
        if (ImGui.Checkbox("Leave out the ears", ref ears))
            next = next with { ExcludeEars = ears };
        if (ImGui.Checkbox("Face guard", ref guard))
            next = next with { FaceGuard = guard };
        Ui.Tooltip("When the file's face and the actor's are made differently (one has a Dawntrail face), the face and the head are left out.");
        if (ImGui.CollapsingHeader("Categories##import-categories"))
        {
            Ui.Hint("Unticked categories are left out.");
            foreach (var category in editor.Filter.Categories)
            {
                if (category.IsGroup || !editor.Filter.Offered(category))
                    continue;
                var on = !options.LeftOut.Contains(category.Id);
                ImGui.PushID(category.Id);
                if (ImGui.Checkbox(category.Name, ref on))
                    next = next with { LeftOut = on ? [.. next.LeftOut.Where(id => id != category.Id)] : [.. next.LeftOut, category.Id] };
                ImGui.PopID();
            }
        }
        // Brio's weapon, prop and ornament switches and its import transform button; a source that fixes the options shows them off.
        bool weapons = shown.Weapons, prop = shown.Prop, ornament = shown.Ornament, transform = shown.ModelTransform;
        using (Ui.Disabled(forced != null))
        {
            Ui.Label("Weapons and props", "The file's weapons, prop and ornament go to the actor's, when it has them out.");
            if (ImGui.Checkbox("Weapons", ref weapons))
                next = next with { Weapons = weapons };
            Ui.Tooltip("The main hand's and the off hand's weapons, together.");
            ImGui.SameLine();
            if (ImGui.Checkbox("Prop", ref prop))
                next = next with { Prop = prop };
            ImGui.SameLine();
            if (ImGui.Checkbox("Ornament", ref ornament))
                next = next with { Ornament = ornament };
            if (ImGui.Checkbox("Apply the file's actor transform", ref transform))
                next = next with { ModelTransform = transform };
            Ui.Tooltip("Moves, turns and scales the actor by as much as the file's actor was moved, from where it stands now (Brio's import transform). Part of the same undo step.");
        }
        if (ImGui.Checkbox("Apply on open", ref onOpen))
            next = next with { ApplyOnSelect = onOpen };
        Ui.Tooltip("A file picked is applied at once, as one undo step, without the preview.");
        if (next != options)
            import.SetOptions(next);
    }

    // ---- Settings ----

    private static readonly VirtualKey[] BindableKeys = [.. Enum.GetValues<VirtualKey>().Distinct().Where(key => key is not (VirtualKey.NO_KEY or VirtualKey.LBUTTON
        or VirtualKey.RBUTTON or VirtualKey.CANCEL or VirtualKey.MBUTTON or VirtualKey.XBUTTON1 or VirtualKey.XBUTTON2 or VirtualKey.SHIFT or VirtualKey.CONTROL
        or VirtualKey.MENU or VirtualKey.LWIN or VirtualKey.RWIN or VirtualKey.LSHIFT or VirtualKey.RSHIFT or VirtualKey.LCONTROL or VirtualKey.RCONTROL
        or VirtualKey.LMENU or VirtualKey.RMENU) && Dalamud.Interface.Utility.ImGuiHelpers.VirtualKeyToImGuiKey(key) != ImGuiKey.None)];

    private static readonly string[] BindableNames = ["None", .. BindableKeys.Select(key => key.GetFancyName())];

    /// <summary>The free camera's keys may also be Shift, Ctrl or Alt alone (its faster and slower keys), being held rather than pressed.</summary>
    private static readonly VirtualKey[] FlightBindableKeys = [.. BindableKeys, VirtualKey.SHIFT, VirtualKey.CONTROL, VirtualKey.MENU];

    private static readonly string[] FlightBindableNames = ["None", .. FlightBindableKeys.Select(key => key.GetFancyName())];

    /// <summary>
    /// The free camera's settings (p5-map section 9a): a new free camera's speed in metres a second (Brio's default speed), whether its keys move
    /// it (Brio's movement default) and Brio's flip of the keys past 90 degrees of roll. Its keys are in the hotkey table above.
    /// </summary>
    private static void DrawFreeCamera(FreeCameraKeys freeKeys)
    {
        var speed = freeKeys.Speed;
        Ui.Label("Speed", "A new free camera's speed, metres a second. Shift goes faster, Ctrl slower, the wheel over the game changes it while flying.");
        ImGui.SetNextItemWidth(160 * Theme.Current.Metrics.Scale);
        // Saved once when let go.
        ImGui.SliderFloat("##free-speed", ref speed, FreeCameraMotion.MinSpeed, FreeCameraMotion.MaxSpeed, "%.2f m/s", ImGuiSliderFlags.Logarithmic | ImGuiSliderFlags.AlwaysClamp);
        if (ImGui.IsItemDeactivatedAfterEdit())
            freeKeys.Speed = speed;
        var moves = freeKeys.Moves;
        if (ImGui.Checkbox("A new free camera moves with its keys", ref moves))
            freeKeys.Moves = moves;
        Ui.Tooltip("Off, its keys stay the game's until you turn movement on in the Camera tab; the mouse still turns it.");
        var flip = freeKeys.Flip;
        if (ImGui.Checkbox("Flip the keys past 90 degrees of roll", ref flip))
            freeKeys.Flip = flip;
        Ui.Tooltip("With the picture rolled more than a quarter turn either way, left and right, up and down, and the mouse's turn swap, so they move the picture as it shows (Brio's setting).");
    }

    private void DrawSettings(PoseEditor editor)
    {
        if (SettingsHeld?.Invoke() == true)
            Ui.Banner("settings-held", Severity.Warning, "A Bridge test is running: settings changes aren't saved until it ends, and are then put back.");
        Ui.SectionHeader("Hotkeys", "While the posing window has the keyboard");
        DrawHotkeys(editor);
        ImGui.Spacing();
        if (FreeKeys is { } freeKeys)
        {
            Ui.SectionHeader("Free camera", "Its keys are held while it flies, with the game or this window in front");
            DrawFreeCamera(freeKeys);
            ImGui.Spacing();
        }
        // Brio's undo history size (UI/Windows/SettingsWindow.cs, lines 918 to 921), here the camera's own, apart from the pose's.
        Ui.SectionHeader("Camera undo", "Each camera's own changes, apart from the pose's undo");
        var undoSize = heldUndoSize ?? editor.CameraUndoSize;
        Ui.Label("Steps kept", "The undo steps kept per camera; the oldest go first. 0 keeps none. The keys are Camera: undo and redo above, unbound by default.");
        ImGui.SetNextItemWidth(160 * Theme.Current.Metrics.Scale);
        if (ImGui.SliderInt("##camera-undo-size", ref undoSize, 0, CameraHistory.MaxLimit))
            heldUndoSize = undoSize;
        if (ImGui.IsItemDeactivated())
        {
            if (heldUndoSize is { } let)
                editor.CameraUndoSize = let;
            heldUndoSize = null;
        }
        ImGui.Spacing();
        if (Reopen is { } reopen)
        {
            // Ktisis's OpenTrayOnWorkspaceClose (Interface/Windows/ToolbarWindow.cs, lines 229 to 230).
            Ui.SectionHeader("Reopen button", "A small button over the game while this window is closed in GPose");
            var shown = reopen.Enabled;
            if (ImGui.Checkbox("Show the reopen button", ref shown))
                reopen.Enabled = shown;
            Ui.Tooltip("While you're in GPose with this window closed, a small button over the game opens it again. Click it to open the window; drag it to move it, and it stays where you leave it.");
            ImGui.Spacing();
        }
        Ui.SectionHeader("Dot offsets", "Where a bone's dot and gizmo show; the bone doesn't move");
        DrawDotOffsets(editor);
        if (Roster is { } roster)
        {
            ImGui.Spacing();
            Ui.SectionHeader("GPose target", "The game's GPose target and the actor you pose");
            var pickSets = roster.PickSetsTarget;
            if (ImGui.Checkbox("Picking an actor sets the GPose target", ref pickSets))
                roster.PickSetsTarget = pickSets;
            Ui.Tooltip("Picking the actor to pose, in the actor picker or on the Actors tab, makes it the GPose target too. A new actor never becomes the target by itself.");
            var targetPicks = roster.TargetPicks;
            if (ImGui.Checkbox("The GPose target picks the actor", ref targetPicks))
                roster.TargetPicks = targetPicks;
            Ui.Tooltip("Targeting an actor in GPose makes it the actor you pose.");
            var hideNames = roster.HidePlayerNames;
            if (ImGui.Checkbox("Hide player names", ref hideNames))
                roster.HidePlayerNames = hideNames;
            Ui.Tooltip("Player characters show as Actor 1, Actor 2... (your own copy is Actor 1) in every list and actor picker here and in the game's GPose " +
                       "target window; players around you show as Player and their object number. NPCs keep their names. A name given on the Actors tab shows " +
                       "with this on or off.");
        }
        if (Ipc != null || OtherPlugins != null)
        {
            ImGui.Spacing();
            Ui.SectionHeader("Other plugins", "What other plugins may do through Instant Pose, and what Instant Pose may do in them");
            if (Ipc is { } ipc)
            {
                var allowed = ipc.Allowed;
                if (ImGui.Checkbox("Allow other plugins to pose (IPC)", ref allowed))
                    ipc.Allowed = allowed;
                Ui.Tooltip("Other plugins may read, load and reset the pose and the model transform of GPose actors (201 on), each change one undo step. Off, Instant Pose's IPC is unregistered.");
            }
            if (OtherPlugins is { } plugins)
            {
                DrawIntegrations(plugins);
                if (Ui.IconTextButton(FontAwesomeIcon.Clipboard, "Copy support info",
                        "Copies plain text for a bug report: the versions, the hooks, these plugins' status and switches, and the settings. " +
                        "No file paths, names or log lines."))
                {
                    ImGui.SetClipboardText(plugins.SupportText());
                    supportCopied = true;
                }
                if (supportCopied)
                    Ui.Hint("Copied to the clipboard.");
            }
        }
        if (AutoSaver is { } autoSaver)
        {
            ImGui.Spacing();
            Ui.SectionHeader("Autosave", "Each edited actor's pose, saved now and then in GPose");
            DrawAutoSave(autoSaver);
        }
    }

    /// <summary>
    /// The Allow switches for Penumbra, Glamourer and Customize+ (Brio's <c>Allow*Integration</c>, on by default), each with its status line:
    /// loaded and its version, whether its IPC answers, allowed, and the last refusal.
    /// </summary>
    private static void DrawIntegrations(OtherPlugins plugins)
    {
        foreach (var plugin in OtherPlugins.Integrations)
        {
            var allowed = plugins.Allowed(plugin);
            if (ImGui.Checkbox($"Allow {ActorLinks.Name(plugin)}##allow-{plugin}", ref allowed))
                plugins.SetAllowed(plugin, allowed);
            Ui.Tooltip(plugin switch
            {
                LinkPlugin.Penumbra => "Instant Pose may give its spawns a Penumbra collection and put an MCDF file's temporary collection on them. Off, those are refused; " +
                                       "what it set already is still put back when the spawn goes.",
                LinkPlugin.Glamourer => "Instant Pose may copy and apply Glamourer states and designs, and send the plugins route's toggles. Off, those are refused; " +
                                        "what it changed is still put back when the spawn goes or GPose ends.",
                _ => "Instant Pose may put Customize+ profiles on actors as temporary ones. Off, those are refused; what it put on is still removed when the spawn goes or GPose ends.",
            });
            Ui.HintWrapped(plugins.Status(plugin).Text);
        }
    }

    /// <summary>Brio's autosave settings (<c>UI/Windows/SettingsWindow.cs</c>, its autosave part): on or off, how often, how many kept; and a save now.</summary>
    private void DrawAutoSave(PoseAutoSaver autoSaver)
    {
        var enabled = autoSaver.Enabled;
        if (ImGui.Checkbox("Save the poses now and then", ref enabled))
            autoSaver.Enabled = enabled;
        Ui.Tooltip("Only actors whose pose changed since their last autosave are saved.");
        var scale = Theme.Current.Metrics.Scale;
        using (Ui.Disabled(!enabled))
        {
            // Held here while dragged, set (and saved) once when let go: an autosave meanwhile runs and prunes by the saved values.
            var seconds = heldSeconds ?? autoSaver.Seconds;
            Ui.Label("Every", "Seconds between autosaves.");
            ImGui.SetNextItemWidth(160 * scale);
            if (ImGui.SliderInt("##autosave-seconds", ref seconds, PoseAutoSaves.MinSeconds, 600, "%d s"))
                heldSeconds = seconds;
            if (ImGui.IsItemDeactivated())
            {
                if (heldSeconds is { } let)
                    autoSaver.SetSeconds(let);
                heldSeconds = null;
            }
        }
        var keep = heldKeep ?? autoSaver.Keep;
        Ui.Label("Keep", "The newest autosaves kept; older ones are deleted.");
        ImGui.SetNextItemWidth(160 * scale);
        if (ImGui.SliderInt("##autosave-keep", ref keep, PoseAutoSaves.MinKeep, 200))
            heldKeep = keep;
        if (ImGui.IsItemDeactivated())
        {
            if (heldKeep is { } kept)
                autoSaver.SetKeep(kept);
            heldKeep = null;
        }
        if (Ui.IconTextButton(FontAwesomeIcon.Save, "Save now", "Saves every edited actor's pose now, as an autosave, with the whole scene beside them.", enabled: !autoSaver.Busy))
            autoSaver.SaveNow();
        Ui.HintWrapped(autoSaver.Message ?? $"In {autoSaver.Root}, each with the whole scene (none while a scene loads); the pose and scene libraries show them.");
    }

    /// <summary>
    /// Brio's keybind editor (<c>Services/Input/KeybindEditor.cs</c>): per action, Ctrl, Shift and Alt boxes, the key, and back to the
    /// default; here also a button that unbinds it, and a warning for keys two actions share.
    /// </summary>
    private void DrawHotkeys(PoseEditor editor)
    {
        var conflicts = Hotkeys.Conflicts(editor.HotkeyTable);
        if (conflicts.Count > 0)
            Ui.Banner("hotkey-conflicts", Severity.Warning, "Shared keys, only the first runs: " +
                string.Join("; ", conflicts.Select(pair => $"{Hotkeys.Name(pair.First)} and {Hotkeys.Name(pair.Second)}")));
        if (Hotkeys.UsesPlainEscape(editor.HotkeyTable))
            Ui.HintWrapped("Escape also closes popups; with bones selected it clears them and the window stays open.");
        Ui.HintWrapped("The free camera's keys count while held with at least their boxes ticked, while it flies with the game or this window in front; Escape with the game in front leaves it.");
        Ui.HintWrapped("The cutscene's keys work with the game or this window in front, also while the windows are hidden for a cutscene.");
        if (!ImGui.BeginTable("hotkeys", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit))
            return;
        var scale = Theme.Current.Metrics.Scale;
        foreach (var action in Hotkeys.Order)
        {
            ImGui.PushID((int)action);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(Hotkeys.Name(action));
            var binding = editor.HotkeyOf(action);
            var next = binding;
            ImGui.TableNextColumn();
            bool ctrl = binding.Ctrl, shift = binding.Shift, alt = binding.Alt;
            if (ImGui.Checkbox("##ctrl", ref ctrl))
                next = next with { Ctrl = ctrl };
            Ui.Tooltip("Ctrl");
            ImGui.SameLine();
            if (ImGui.Checkbox("##shift", ref shift))
                next = next with { Shift = shift };
            Ui.Tooltip("Shift");
            ImGui.SameLine();
            if (ImGui.Checkbox("##alt", ref alt))
                next = next with { Alt = alt };
            Ui.Tooltip("Alt");
            ImGui.TableNextColumn();
            var (bindable, names) = Hotkeys.IsFlight(action) ? (FlightBindableKeys, FlightBindableNames) : (BindableKeys, BindableNames);
            var index = binding.IsBound ? Array.IndexOf(bindable, (VirtualKey)binding.Key) + 1 : 0;
            ImGui.SetNextItemWidth(110 * scale);
            if (Ui.Combo("##key", ref index, names))
                next = index <= 0 ? HotkeyBinding.None : next with { Key = (int)bindable[index - 1] };
            ImGui.TableNextColumn();
            if (Ui.IconButton("default", FontAwesomeIcon.Undo, $"Back to the default ({Hotkeys.Describe(Hotkeys.Defaults.GetValueOrDefault(action) ?? HotkeyBinding.None, KeyName)})"))
                next = Hotkeys.Defaults.GetValueOrDefault(action) ?? HotkeyBinding.None;
            ImGui.SameLine();
            if (Ui.IconButton("unbind", FontAwesomeIcon.Times, "No key", binding.IsBound))
                next = HotkeyBinding.None;
            if (next != binding)
            {
                editor.SetHotkey(action, next);
                HotkeysChanged();
            }
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    /// <summary>
    /// Brio's dot offsets editor (<c>UI/Windows/SettingsWindow.cs</c>, <c>DrawBoneOverlayOffsets</c>): the switch, a row per bone with its
    /// nudge in the bone's own axes and a delete button, and a row to add a bone by name or the primary bone.
    /// </summary>
    private void DrawDotOffsets(PoseEditor editor)
    {
        var use = editor.UseDotOffsets;
        if (ImGui.Checkbox("Use dot offsets", ref use))
            editor.UseDotOffsets = use;
        string? remove = null;
        using (Ui.Disabled(!use))
        {
            if (editor.DotOffsetTable.Count == 0)
                Ui.Hint("No offsets. Add one below.");
            foreach (var (bone, offset) in editor.DotOffsetTable.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray())
            {
                ImGui.PushID(bone);
                ImGui.SetNextItemWidth(MathF.Max(120, ImGui.GetContentRegionAvail().X - 220 * Theme.Current.Metrics.Scale));
                var value = offset;
                // Shown as it is dragged, saved once when let go.
                if (ImGui.DragFloat3("##offset", ref value, .0001f, -10f, 10f, "%.4f"))
                    editor.SetDotOffset(bone, value, persist: false);
                if (ImGui.IsItemDeactivatedAfterEdit())
                    editor.SetDotOffset(bone, value);
                ImGui.SameLine();
                ImGui.TextUnformatted(BoneNames.Readable(bone));
                Ui.Tooltip(bone);
                ImGui.SameLine();
                if (Ui.IconButton("remove", FontAwesomeIcon.Trash, $"Remove {bone}'s offset", danger: true))
                    remove = bone;
                ImGui.PopID();
            }
            if (remove != null)
                editor.SetDotOffset(remove, null);
            ImGui.SetNextItemWidth(160 * Theme.Current.Metrics.Scale);
            ImGui.InputTextWithHint("##offset-bone", "Bone name (j_kubi...)", ref offsetBone, 64);
            ImGui.SameLine();
            if (Ui.IconButton("offset-add", FontAwesomeIcon.Plus, "Add an offset for this bone",
                    offsetBone.Trim().Length > 0 && !editor.DotOffsetTable.ContainsKey(offsetBone.Trim())))
            {
                editor.SetDotOffset(offsetBone, Vector3.Zero);
                offsetBone = string.Empty;
            }
            ImGui.SameLine();
            var primary = editor.PrimaryBone;
            if (Ui.IconButton("offset-primary", FontAwesomeIcon.Crosshairs, primary != null ? $"Add an offset for {primary.Name}" : "Select a bone first",
                    primary != null && !editor.DotOffsetTable.ContainsKey(primary.Name)))
                editor.SetDotOffset(primary!.Name, Vector3.Zero);
        }
    }
}
