using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using InstantPose.Game;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The main window (R1a, docs/research/ui-redesign-map.md; the U2 Scene window grown into it): while it is open the plugin is on. A toolbar
/// (the Posing window, the pose library and the Scene menu), then the scene's tree of World, Cameras, Actors, Props and Lights, a splitter, and
/// under it the picked row's details: a header naming it, then its editor (<see cref="DrawDetails"/>). A click on a row picks it
/// (<see cref="ScenePick"/>) and changes only the details; an actor's click is the old actor list's (the actor to pose, Ctrl or Shift picks
/// several), and a double-click opens the Posing window. Each group folds (kept for the session), has a + to add one, and a right-click for New
/// folder and Delete all. Each row has its kind's glyph, its name, a state mark, the eye (a camera's lock) on the right, and a right-click
/// menu: Rename, Clone, Move to you, Move to camera and Delete (asked first), as the part allows. Folders (<see cref="SceneTree"/>) live in one
/// group each: parts and folders are dragged onto a folder to go in it, onto a part to go before it, or onto the group's header to come out. A
/// Lights folder's click picks it (<see cref="ScenePick.LightFolder"/>): the details show its lighting setup panel. The Lights + menu's
/// Lighting setup... lists the built-in setups, then yours (renamed and deleted there), and places the one clicked at the subject: the actor
/// picked here, else the GPose target, else you (lighting-setups-map L3). Created with the plugin, so it shows Loading… and the start error;
/// the posing core's parts arrive later (<see cref="Actions"/> and the <see cref="PosingWindow"/>'s). Every action is the owner's own
/// (<see cref="ActorRoster"/>, <see cref="PropSpawns"/>, <see cref="LightList"/>, <see cref="CameraList"/>, <see cref="SceneTreeActions"/>,
/// <see cref="LightSetupActions"/>). Framework thread only.
/// </summary>
internal sealed class SceneWindow : ToolWindow
{
    private const string Payload = "instantpose-scene-node";
    private const string RenamePopup = "scene-rename";
    private const string ConfirmPopup = "scene-confirm";
    private const string FolderDeletePopup = "scene-delete-folder";
    private const string WorldPopup = "scene-world-actors";
    private const string NpcPopup = "scene-npc-actors";
    private const string SetupsPopup = "scene-light-setups";
    private const string ReferencesPopup = "reference-images";
    private const string SceneMenu = "scene-menu";
    // The list's and the details' least heights, in pixels at 100 %.
    private const float MinList = 80;
    private const float MinDetails = 180;
    // The lighting setup list's tallest, in pixels at 100 %.
    private const float SetupsHeight = 560;

    // The + menu's NPC entries and the NPC picker's kind switch, in this order: Monster is the battle NPCs, NPC the event NPCs.
    private static readonly NpcKind[] NpcMenuKinds = [NpcKind.Minion, NpcKind.Battle, NpcKind.Event, NpcKind.Mount, NpcKind.Ornament];
    private static readonly string[] NpcMenuNames = ["Minion", "Monster", "NPC", "Mount", "Ornament"];
    private static readonly string[] NpcMenuTips =
    [
        "Spawn a minion as its own actor.", "Spawn a monster as its own actor.", "Spawn an NPC as its own actor.", "Spawn a mount as its own actor.",
        "Spawn an ornament as its own actor.",
    ];

    /// <summary>What the rename popup renames: the hint, the most characters, the rename, and for an actor the button back to the game's name.</summary>
    private sealed record Renaming(string Hint, int MaxLength, Func<string, string?> Apply, Func<string?>? Clear = null, string? ClearTip = null);

    private readonly PosingWindow posing;
    private readonly Configuration config;
    private readonly Action save;
    private readonly ShortcutKeys keys;
    private readonly ITextureProvider textures;
    private readonly FileDialogManager dialogs = new();
    private readonly EscapeGuard escape;

    // The posing core's parts, bound on the first draw after it started (Bind).
    private PoseSession session = null!;
    private ActorRoster roster = null!;
    private PoseEditor editor = null!;
    private SceneTreeActions actions = null!;
    private ActorArrangeActions arranging = null!;
    private LightSetupActions setups = null!;
    private LightFolderPanel lightFolders = null!;

    // Your lighting setup being renamed in the list, and its new name; the list's search.
    private string? setupRenaming;
    private string setupRenameText = string.Empty;
    private string setupSearch = string.Empty;

    // The groups folded, for this session.
    private readonly HashSet<SceneGroup> folded = [];

    // This frame's parts, read once.
    private List<ActorRow> actorRows = [];
    private IReadOnlyList<PropView> propViews = [];
    private IReadOnlyList<LightView> lightViews = [];

    // The node being dragged, a popup to open at the list's level, the last action's problem.
    private SceneNode? dragging;
    private string? opening;
    private string? problem;
    private Renaming? renaming;
    private string renameText = string.Empty;
    private (string Question, string Action, Func<string?> Run)? confirming;
    private Guid? folderDeleting;
    private string worldSearch = string.Empty;
    // The NPC picker's kind (an index into NpcMenuKinds), its search, and the entries found for them.
    private int npcKind;
    private string npcSearch = string.Empty;
    private (string Search, int Kind, int Count)? npcFoundFor;
    private NpcEntry[] npcFound = [];
    private bool openCatalog;
    private bool revealPlacement;
    // The header's reference images button was clicked: its popup opens in the content's scope.
    private bool openReferences;
    // The splitter moved the list's height during the drag under way: saved when it is let go.
    private bool splitMoved;

    public SceneWindow(PosingWindow posing, Configuration config, Action save, ShortcutKeys keys, ITextureProvider textures)
        : base("Instant Pose###instantpose-scene", ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)
    {
        this.posing = posing;
        this.config = config;
        this.save = save;
        this.keys = keys;
        this.textures = textures;
        escape = new EscapeGuard(keys, () => posing.EscapeRanThisFrame);
        Size = new Vector2(340, 720);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(320, 420), MaximumSize = new Vector2(float.MaxValue, float.MaxValue) };
        // Plugin adds Settings and Window size after this.
        HeaderActions.Add(new HeaderAction(FontAwesomeIcon.Image, "Reference images", () => openReferences = true));
    }

    /// <summary>The scene tree's actions, once the posing core has started; the rest of the core comes through the <see cref="PosingWindow"/>.</summary>
    public SceneTreeActions? Actions { get; set; }

    /// <summary>The details' tab of each kind with tabs (<see cref="DetailTabNames"/>), held between rows of one kind and across picks.</summary>
    internal DetailTabs Tabs { get; } = new();

    /// <summary>The main window closed, which turns the plugin off (<see cref="PosingWindow.MainClosed"/>).</summary>
    public override void OnClose() => posing.MainClosed();

    protected override void DrawContent()
    {
        DrawWindow();
        dialogs.Draw();
    }

    private void DrawWindow()
    {
        if (posing.StartError is { } error)
        {
            Ui.Banner("start-error", Severity.Error, error);
            return;
        }
        if (posing.Editor is not { } posed || posing.Roster is not { } actors || Actions is not { } tree)
        {
            Ui.EmptyState(FontAwesomeIcon.Child, "Loading…");
            return;
        }
        Bind(posed, actors, tree);
        posing.MainDrawn();
        // With this window in front the undo keys run (Hotkeys.Runs).
        if (ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows))
            posing.MainFocused();
        // The editor follows the session every frame the plugin is on: the posed actor moves on when its own goes, GPose's end clears the locks.
        editor.Refresh();
        // Escape closes the open popup with the window in front, and with an actor picked runs the action bound to it when that fires with the
        // game in front (the list's focus counts only for the undo keys): it mustn't close the window as well, nor reach the game.
        RespectCloseHotkey = escape.Respect(EscapeGuard.PopupFocused() || posing.EscapeRunsHotkey(editor, false));
        posing.ShareKeyboard();
        // While Brio or Ktisis is loaded (p8-map decision 10): they pose the same bones and camera; nothing switches either off.
        if (posing.OtherPlugins?.Banner is { } banner)
            Ui.Banner("posing-plugins", banner.Warning ? Severity.Warning : Severity.Info, banner.Text);
        DrawReferences();
        DrawToolbar();
        if (!session.GPose.IsGPosing)
        {
            problem = null;
            Ui.EmptyState(FontAwesomeIcon.Sitemap, "Not in GPose", "Enter GPose to see the scene.");
            ImGui.Spacing();
            if (Ui.IconTextButton(FontAwesomeIcon.Users, "Actor presets", "Make and edit actor presets. They spawn in GPose."))
                ShowPresets();
            return;
        }
        // Autosaving goes on trying, but nothing is kept meanwhile.
        if (posing.AutoSaver is { Enabled: true, Failure: { } unsaved })
            Ui.Banner("autosave-problem", Severity.Warning, unsaved);
        if (problem != null)
            Ui.Banner("scene-window-problem", Severity.Warning, problem);
        var next = ScenePicks.ResolveStudio(posing.Pick, session.StudioSets.Layout != null);
        if (next != posing.Pick)
            Show(next);
        DrawSplit();
    }

    /// <summary>Takes the posing core's parts once it has started.</summary>
    private void Bind(PoseEditor posed, ActorRoster actors, SceneTreeActions tree)
    {
        if (posed == editor && actors == roster && tree == actions)
            return;
        editor = posed;
        session = posed.Session;
        roster = actors;
        actions = tree;
        arranging = new ActorArrangeActions(session, editor, roster);
        setups = new LightSetupActions(session, roster);
        lightFolders = new LightFolderPanel(setups);
    }

    /// <summary>
    /// The toolbar: Posing (the bone window, pressed while it is open), Library (the pose library), Animation, Appearance (the look editor),
    /// Slappy (Slappy &amp; Grabby's links, only while it is installed), Together (the GPose Together window) and the Scene menu (Save, Save as, Load, the scene library), wrapping at the window's width; then, on a line of its own while there is something to show, a save under way or the scene's file, and what the last
    /// save did.
    /// </summary>
    private void DrawToolbar()
    {
        var bones = posing.IsOpen;
        if (Ui.ToggleButton("Posing##posing-window", ref bones))
            posing.IsOpen = bones;
        Ui.Tooltip("Show or hide the Posing window, where you pose bones.");
        ImGui.SameLine();
        var library = posing.Library?.IsOpen == true;
        if (Ui.ToggleButton("Library##pose-library", ref library))
            posing.ToggleLibrary();
        Ui.Tooltip("Show or hide the pose library.");
        ImGui.SameLine();
        var animation = posing.AnimationWindow?.IsOpen == true;
        if (Ui.ToggleButton("Animation##animation-window", ref animation) && posing.AnimationWindow is { } animationWindow)
            animationWindow.IsOpen = animation;
        Ui.Tooltip("Show or hide the Animation window, where actors play game animations.");
        UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth("Appearance"));
        var appearance = posing.AppearanceWindow?.IsOpen == true;
        if (Ui.ToggleButton("Appearance##appearance-window", ref appearance) && posing.AppearanceWindow is { } appearanceWindow)
            appearanceWindow.IsOpen = appearance;
        Ui.Tooltip("Show or hide the Appearance window, where you change an actor's look.");
        if (posing.SlappyWindow is { } slappyWindow && posing.Editor is { } posed && posed.Session.Slappy.Availability != SlappyAvailability.NotInstalled)
        {
            UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth("Slappy"));
            var slappy = slappyWindow.IsOpen;
            if (Ui.ToggleButton("Slappy##slappy-window", ref slappy))
                slappyWindow.IsOpen = slappy;
            Ui.Tooltip("Show or hide the Slappy window, where you link actors with Slappy & Grabby.");
        }
        if (posing.TogetherWindow is { } togetherWindow)
        {
            UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth("Together"));
            var together = togetherWindow.IsOpen;
            if (Ui.ToggleButton("Together##together-window", ref together))
                togetherWindow.IsOpen = together;
            Ui.Tooltip("Show or hide the GPose Together window, where you pose with other players in a shared lobby.");
        }
        UiHelpers.SameLineIfFits(UiHelpers.MenuButtonWidth("Scene"));
        if (UiHelpers.MenuButton("Scene##scene-menu-open", posing.Scene != null))
            ImGui.OpenPopup(SceneMenu);
        if (ImGui.BeginPopup(SceneMenu))
        {
            posing.CloseOnEscape();
            if (posing.Scene is { } scene && scene.DrawMenu(posing.SceneLoadPanel, dialogs, () => posing.Library?.ShowScenes()))
                posing.SceneFileWindow?.Show();
            ImGui.EndPopup();
        }
        if (posing.Scene is { HasStatus: true } saver)
            saver.DrawStatus();
        ImGui.Spacing();
    }

    /// <summary>
    /// The list over the details, each scrolling on its own, with a splitter between them. The list's height is the stored one
    /// (<see cref="Configuration.SceneListHeight"/>), which only a drag changes, drawn within what leaves the details their room
    /// (<see cref="ScenePicks.ListHeight"/>).
    /// </summary>
    private void DrawSplit()
    {
        var scale = Theme.Current.Metrics.Scale;
        var room = ImGui.GetContentRegionAvail().Y - Theme.Current.Metrics.SplitterHit - ImGui.GetStyle().ItemSpacing.Y * 2;
        var height = ScenePicks.ListHeight(config.SceneListHeight * scale, room, MinList * scale, MinDetails * scale);
        if (ImGui.BeginChild("scene-list", new Vector2(0, height)))
            DrawList();
        ImGui.EndChild();
        var dragged = height;
        var released = Ui.Splitter("scene-split", ref dragged, MathF.Min(MinList * scale, height), MathF.Max(height, room - MinDetails * scale),
            ImGui.GetContentRegionAvail().X, vertical: false);
        if (dragged != height)
        {
            config.SceneListHeight = dragged / scale;
            splitMoved = true;
        }
        if (released && splitMoved)
        {
            splitMoved = false;
            save();
        }
        DrawDetails();
    }

    /// <summary>The tree, then the popups its rows and menus open, at the list's level where they are drawn.</summary>
    private void DrawList()
    {
        actorRows = roster.Rows();
        propViews = session.Props.Views;
        lightViews = session.Lights.Views;
        var tree = session.Tree;
        tree.Prune(Live);
        if (ImGui.BeginTable("scene-tree", 2, ImGuiTableFlags.SizingFixedFit))
        {
            ImGui.TableSetupColumn("Part", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Switch", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFrameHeight());
            DrawWorld();
            DrawEffects();
            DrawCameras(tree);
            DrawActors(tree);
            DrawProps(tree);
            DrawLights(tree);
            ImGui.EndTable();
        }
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left) && ImGui.GetDragDropPayload().IsNull)
            dragging = null;

        // Popups asked for from menus and rows open here, at the list's level, where they are drawn.
        if (opening != null)
        {
            ImGui.OpenPopup(opening);
            opening = null;
        }
        if (openCatalog)
        {
            posing.Props?.OpenCatalog();
            openCatalog = false;
        }
        if (posing.Props is { } props)
        {
            var placed = props.DrawCatalog(session, out var issue);
            if (placed != ScenePick.None)
            {
                folded.Remove(SceneGroup.Props);
                revealPlacement = true;
                Show(placed);
            }
            if (placed != ScenePick.None || issue != null)
                problem = issue;
        }
        DrawRename();
        DrawConfirm();
        DrawFolderDelete(tree);
        DrawWorldPicker();
        DrawNpcPicker();
        DrawSetups();
    }

    // ---- Details ----

    /// <summary>
    /// The picked row's details: a header (its kind's glyph, its name, the kind on the right), then its editor, scrolling on its own; a hint
    /// while nothing is picked.
    /// </summary>
    private void DrawDetails()
    {
        if (posing.Pick == ScenePick.None)
        {
            Ui.Hint("Pick an item in the list to edit it.");
            return;
        }
        DrawDetailsHeader();
        if (ScenePicks.SceneUndo(posing.Pick) && session.SceneHistory.Problem is { } undoProblem)
            Ui.Banner("scene-undo-problem", Severity.Warning, undoProblem);
        // The kind's tabs, outside the scrolling child so they never scroll away; each kind keeps its own (Tabs), between rows and picks.
        var tab = 0;
        if (DetailTabNames() is { Length: > 0 } names)
        {
            tab = Tabs.Get(posing.Pick, names.Length);
            if (Ui.TabStrip("details-tabs", names, ref tab))
                Tabs.Set(posing.Pick, tab, names.Length);
        }
        // World and the studio set share the same control banner. Keep it above the scroll area.
        if (posing.Pick is ScenePick.World or ScenePick.StudioSet)
            WorldPanel.DrawHeldBanner(session);
        // Keep each World page's scroll and folding state independent of the other pages and editors.
        var details = posing.Pick switch
        {
            ScenePick.World => $"scene-world-{tab}",
            ScenePick.StudioSet => "scene-studio",
            ScenePick.Prop => "scene-prop",
            _ => "scene-details",
        };
        if (ImGui.BeginChild(details, Vector2.Zero))
        {
            switch (posing.Pick)
            {
                case ScenePick.Actor:
                    posing.ActorPanel.Draw(editor);
                    break;
                case ScenePick.Prop:
                    posing.Props?.Draw(session, editor, posing.Places);
                    break;
                case ScenePick.StudioSet:
                    posing.Props?.DrawStudio(session);
                    break;
                case ScenePick.Light:
                    posing.Lights.Draw(session, roster, editor, tab);
                    break;
                case ScenePick.WorldLights:
                    posing.Lights.DrawWorldLights(session);
                    break;
                case ScenePick.ShaderLights:
                    posing.ShaderLights.Draw(session, posing.Places);
                    break;
                case ScenePick.Camera:
                    posing.Camera.Draw(session, posing.FreeKeys, editor.HotkeyTable, roster, posing.Cutscene, dialogs, editor, posing.Places);
                    break;
                case ScenePick.World:
                    posing.World.Draw(session, tab);
                    break;
                case ScenePick.Effects:
                    posing.Still.Draw(session);
                    posing.Effects.Draw(session, posing.Places);
                    break;
                case ScenePick.LightFolder:
                    lightFolders.Draw(session, roster);
                    break;
            }
            // The pose's undo keys undo the camera while the mouse is over its section (Hotkeys.Route).
            if (posing.Pick == ScenePick.Camera && ImGui.IsWindowHovered(ImGuiHoveredFlags.ChildWindows | ImGuiHoveredFlags.AllowWhenBlockedByActiveItem))
                posing.CameraHovered();
        }
        ImGui.EndChild();
    }

    /// <summary>The selected editor's fixed tabs, or null for a single page.</summary>
    private string[]? DetailTabNames() => posing.Pick switch
    {
        ScenePick.Light => posing.Lights.Tabs(session),
        ScenePick.World => WorldPanel.Tabs,
        _ => null,
    };

    /// <summary>The details' header: the kind's glyph, the picked item's name (the kind's while none is), and the kind in the muted colour on the right.</summary>
    private void DrawDetailsHeader()
    {
        var (icon, kind) = posing.Pick switch
        {
            ScenePick.Actor => (FontAwesomeIcon.User, "Actor"),
            ScenePick.Prop => (FontAwesomeIcon.Cube, "Prop"),
            ScenePick.StudioSet => (FontAwesomeIcon.Cube, "Studio set"),
            ScenePick.Light => (FontAwesomeIcon.Lightbulb, "Light"),
            ScenePick.WorldLights => (FontAwesomeIcon.Globe, "Lights"),
            ScenePick.ShaderLights => (FontAwesomeIcon.Sun, "Lights"),
            ScenePick.LightFolder => (FontAwesomeIcon.FolderOpen, "Lights folder"),
            ScenePick.Camera => (session.Cameras.Current.Kind == CameraKind.Free || session.Cameras.Flying ? FontAwesomeIcon.Plane : FontAwesomeIcon.Video, "Camera"),
            ScenePick.Effects => (FontAwesomeIcon.Magic, "Effects"),
            _ => (FontAwesomeIcon.Globe, "World"),
        };
        var name = PickedName() ?? kind;
        var undoable = posing.SceneUndoPicked;
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var buttons = undoable ? 2 * ImGui.GetFrameHeight() + spacing : 0;
        ImGui.AlignTextToFramePadding();
        Ui.Icon(icon, Theme.Current.Palette.Accent);
        ImGui.SameLine();
        ImGui.PushTextWrapPos(0);
        ImGui.TextUnformatted(name);
        ImGui.PopTextWrapPos();
        if (name != kind)
        {
            Ui.AlignRight(ImGui.CalcTextSize(kind).X + (undoable ? buttons + spacing : 0));
            Ui.Muted(kind);
        }
        if (undoable)
        {
            Ui.AlignRight(buttons);
            DrawSceneUndo();
        }
        ImGui.Separator();
    }

    /// <summary>Undo and redo of the scene (<see cref="SceneHistory"/>), with the keys that run them now.</summary>
    private void DrawSceneUndo()
    {
        string Keys(params HotkeyAction[] actions) =>
            string.Join(" or ", actions.Select(editor.HotkeyOf).Where(binding => binding.IsBound).Select(binding => Hotkeys.Describe(binding, PosingWindow.KeyName)))
                is { Length: > 0 } keys ? $" ({keys})" : "";
        if (Ui.IconButton("scene-undo", FontAwesomeIcon.Undo, $"Undo scene change{Keys(HotkeyAction.Undo, HotkeyAction.SceneUndo)}", session.SceneHistory.CanUndo))
            editor.Run(HotkeyAction.SceneUndo);
        ImGui.SameLine();
        if (Ui.IconButton("scene-redo", FontAwesomeIcon.Redo,
                $"Redo scene change{Keys(HotkeyAction.Redo, HotkeyAction.RedoAlternate, HotkeyAction.SceneRedo)}", session.SceneHistory.CanRedo))
            editor.Run(HotkeyAction.SceneRedo);
    }

    /// <summary>The picked item's name for the details' header; null for none.</summary>
    private string? PickedName() => posing.Pick switch
    {
        ScenePick.Actor => editor.Actor is { } actor ? roster.Row(actor.ObjectIndex)?.Shown : null,
        ScenePick.StudioSet => session.StudioSets.Layout?.Name,
        ScenePick.Prop => session.Props.Views.FirstOrDefault(view => view.Id == posing.Props?.Picked)?.Label,
        ScenePick.Light => posing.Lights.Picked is { } pick
            ? pick.Id is { } id ? session.Lights.Views.FirstOrDefault(view => view.Id == id)?.Label : LightList.CameraLabel(pick.Camera!.Value)
            : null,
        ScenePick.Camera => session.Cameras.Current.Name,
        ScenePick.World => "World",
        ScenePick.Effects => "Effects",
        ScenePick.WorldLights => "World lights",
        ScenePick.ShaderLights => "Shader lights",
        ScenePick.LightFolder => lightFolders.Folder is { } folder ? session.Tree.Find(folder)?.Name : null,
        _ => null,
    };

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
        posing.CloseOnEscape();
        if (posing.References is { } references)
            references.DrawSection(dialogs);
        else
            Ui.Hint("Loading…");
        ImGui.EndPopup();
    }

    /// <summary>Picks what the details show.</summary>
    private void Show(ScenePick pick) => posing.Pick = pick;

    /// <summary>Opens the actor presets window, in front.</summary>
    private void ShowPresets()
    {
        if (posing.PresetsWindow is not { } window)
            return;
        window.IsOpen = true;
        window.BringToFront();
    }

    /// <summary>Whether a folder's item is still there: your GPose character, our spawns and GPose Together's stand-ins, the props, the lights and the cameras.</summary>
    private bool Live(SceneItem item) => item.Kind switch
    {
        SceneItemKind.Prop => propViews.Any(view => view.Id == item.Id),
        SceneItemKind.Light => lightViews.Any(view => view.Id == item.Id),
        SceneItemKind.Camera => session.Cameras.Find(item.Id) != null,
        _ => actorRows.Any(row => Item(row) == item),
    };

    /// <summary>The actor's part, which folders hold: your GPose character, one of our spawns or a stand-in (a scene saves it); null for any other actor.</summary>
    private static SceneItem? Item(ActorRow row) =>
        row.Kind is ActorKind.Yours or ActorKind.Ours or ActorKind.Together ? SceneItem.Actor(row.Id, row.Kind == ActorKind.Yours) : null;

    /// <summary>Whether the folder item is a GPose Together stand-in: a folder's delete keeps it, as it keeps your character.</summary>
    private bool StandInItem(SceneItem item) => actorRows.Any(row => row.Kind == ActorKind.Together && Item(row) == item);

    // ---- Groups ----

    private void DrawWorld()
    {
        ImGui.PushID("world");
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.Indent(ImGui.GetTreeNodeToLabelSpacing());
        if (Row(FontAwesomeIcon.Globe, "World", null, posing.Pick == ScenePick.World))
            Show(ScenePick.World);
        Ui.Tooltip("Time, weather, scenery, environment and presets.");
        ImGui.Unindent(ImGui.GetTreeNodeToLabelSpacing());
        ImGui.PopID();
    }

    private void DrawEffects()
    {
        ImGui.PushID("effects");
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.Indent(ImGui.GetTreeNodeToLabelSpacing());
        var fx = session.PostFx;
        // The shader lights are the Lights group's row: not counted here.
        var active = fx.ActiveCount - (fx.ShaderLights.Enabled ? 1 : 0);
        var note = fx.Bypass ? "bypassed" : active > 0 ? $"{active} on" : null;
        if (Row(FontAwesomeIcon.Magic, "Effects", note, posing.Pick == ScenePick.Effects))
            Show(ScenePick.Effects);
        Ui.Tooltip("God rays, depth of field, colour grading and other effects.");
        ImGui.Unindent(ImGui.GetTreeNodeToLabelSpacing());
        ImGui.PopID();
    }

    private void DrawCameras(SceneTree tree)
    {
        var list = session.Cameras;
        ImGui.PushID("cameras");
        var flying = session.CameraControl.Flight != null;
        var open = GroupHeader(SceneGroup.Cameras, "Cameras", list.Cameras.Count,
            flying ? CameraList.FlyingRefused : "Add a camera at the current view and switch to it.", out var add, !flying);
        if (add)
            Made(list.Create());
        if (open)
        {
            DrawFolders(tree, SceneGroup.Cameras);
            // A copy: a click may add or delete a camera.
            foreach (var camera in list.Cameras.ToList())
                if (tree.FolderOf(SceneItem.Camera(camera.Id)) == null)
                    DrawCamera(camera, null);
            ImGui.TreePop();
        }
        ImGui.PopID();
    }

    private void DrawActors(SceneTree tree)
    {
        ImGui.PushID("actors");
        var open = GroupHeader(SceneGroup.Actors, "Actors", actorRows.Count, "Add an actor", out var add);
        if (add)
            ImGui.OpenPopup("add");
        DrawActorAdd();
        if (open)
        {
            DrawFolders(tree, SceneGroup.Actors);
            foreach (var row in actorRows)
                if (Item(row) is not { } item || tree.FolderOf(item) == null)
                    DrawActor(row, null);
            ImGui.TreePop();
        }
        ImGui.PopID();
    }

    private void DrawProps(SceneTree tree)
    {
        ImGui.PushID("props");
        var open = GroupHeader(SceneGroup.Props, "Props", propViews.Count, "Add an item, studio set or custom prop.", out var add);
        if (add && posing.Props != null)
            openCatalog = true;
        if (open)
        {
            if (session.StudioSets.Layout is { } layout)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                var selected = posing.Pick == ScenePick.StudioSet;
                if (Row(FontAwesomeIcon.Cube, layout.Name, null, selected))
                    Show(ScenePick.StudioSet);
                if (revealPlacement && selected)
                    ImGui.SetScrollHereY();
                Ui.Tooltip($"Studio set: {layout.Name}");
                ImGui.TableNextColumn();
            }
            DrawFolders(tree, SceneGroup.Props);
            foreach (var prop in propViews)
                if (tree.FolderOf(SceneItem.Prop(prop.Id)) == null)
                    DrawProp(prop, null);
            ImGui.TreePop();
        }
        revealPlacement = false;
        ImGui.PopID();
    }

    private void DrawLights(SceneTree tree)
    {
        var lights = session.Lights;
        var cameraLights = lights.CameraViews.Where(view => view.Address != 0).ToArray();
        ImGui.PushID("lights");
        var open = GroupHeader(SceneGroup.Lights, "Lights", lightViews.Count + cameraLights.Length, "Add a light", out var add);
        if (add)
            ImGui.OpenPopup("add");
        if (ImGui.BeginPopup("add"))
        {
            posing.CloseOnEscape();
            foreach (var shape in LightPanel.Shapes)
            {
                var name = LightPanel.ShapeName(shape);
                if (UiHelpers.MenuItem(name, null, $"Add a {name.ToLowerInvariant()} light at the camera, facing where it faces."))
                {
                    var made = lights.Add(shape);
                    posing.Lights.Made(made);
                    problem = made.Problem;
                    if (made.Light != null)
                        Show(ScenePick.Light);
                }
            }
            ImGui.Separator();
            Ui.Hint("Fixtures");
            foreach (var fixture in LightFixtures.All)
            {
                if (UiHelpers.MenuItem($"{fixture.Name}##fixture", null, $"{fixture.Help}\nAdded at the camera, facing where it faces."))
                {
                    var made = lights.Add(fixture);
                    posing.Lights.Made(made);
                    problem = made.Problem;
                    if (made.Light != null)
                        Show(ScenePick.Light);
                }
            }
            ImGui.Separator();
            if (UiHelpers.MenuItem("Lighting setup...", null, "Place a set of lights around an actor's head, facing the camera."))
                opening = SetupsPopup;
            ImGui.EndPopup();
        }
        if (open)
        {
            DrawFolders(tree, SceneGroup.Lights);
            DrawDutyLights(tree.UnfiledLights(lightViews, stage: true).ToArray());
            foreach (var light in tree.UnfiledLights(lightViews, stage: false))
                DrawLight(light, null);
            foreach (var light in cameraLights)
                DrawCameraLight(light);
            DrawWorldLights();
            DrawShaderLights();
            if (session.LightGame.VirtualTable == 0)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                Ui.HintWrapped("Camera lights show once you add a light or find the world lights.");
            }
            ImGui.TreePop();
        }
        ImGui.PopID();
    }

    /// <summary>
    /// A group's header: folded or open (kept for the session); a drop on it takes a part or folder of the group out to its top level; a right-click
    /// offers New folder and Delete all; the + in the second column (<paramref name="add"/>), disabled with <paramref name="addTip"/> as the
    /// reason while <paramref name="canAdd"/> is false. Whether it is open (then a tree push to pop).
    /// </summary>
    private bool GroupHeader(SceneGroup group, string label, int count, string addTip, out bool add, bool canAdd = true)
    {
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.SetNextItemOpen(!folded.Contains(group), ImGuiCond.Always);
        var open = ImGui.TreeNodeEx($"{label} ({count})###group", ImGuiTreeNodeFlags.SpanAvailWidth | ImGuiTreeNodeFlags.FramePadding);
        if (open)
            folded.Remove(group);
        else
            folded.Add(group);
        Ui.Tooltip("Right-click to add a folder. Drag items onto a folder to move them in, or onto this header to move them out.");
        Drop(group, null, null);
        if (ImGui.BeginPopupContextItem("group-menu"))
        {
            posing.CloseOnEscape();
            if (UiHelpers.MenuItem("New folder"))
                NewFolder(group, null);
            DeleteAllItem(group);
            ImGui.EndPopup();
        }
        ImGui.TableNextColumn();
        add = Ui.GhostIconButton("add", FontAwesomeIcon.Plus, addTip, canAdd);
        return open;
    }

    /// <summary>
    /// The group menu's Delete all, asked first: what Instant Pose made in the group; your character, the other actors, GPose Together's
    /// stand-ins, the default camera and the camera lights stay.
    /// </summary>
    private void DeleteAllItem(SceneGroup group)
    {
        var (count, label, run) = group switch
        {
            SceneGroup.Cameras => (session.Cameras.Cameras.Count - 1, "cameras", (Func<string?>)(() => session.Cameras.DeleteAll().Problem)),
            SceneGroup.Actors => (roster.Deletable, "spawned actors", () =>
            {
                roster.DeleteAll();
                return null;
            }),
            SceneGroup.Props => (session.Props.Count, "props", () =>
            {
                session.Props.DeleteAll();
                return null;
            }),
            _ => (lightViews.Count, "lights", () =>
            {
                session.Lights.DeleteAll();
                return null;
            }),
        };
        if (!UiHelpers.MenuItem($"Delete all {label}...", count > 0 ? null : $"There are no {label} to delete."))
            return;
        var question = count == 1 ? $"Delete 1 {label.TrimEnd('s')}?" : $"Delete {count} {label}?";
        if (group == SceneGroup.Props && session.StudioSets.Layout != null)
            question += " The studio set stays.";
        Confirm(question, "Delete all", run);
    }

    // ---- Folders ----

    private void DrawFolders(SceneTree tree, SceneGroup group)
    {
        foreach (var id in tree.Roots)
            if (tree.Find(id) is { } folder && folder.Kind == group)
                DrawFolder(tree, folder);
    }

    private void DrawFolder(SceneTree tree, SceneTreeFolder folder)
    {
        ImGui.PushID(folder.Id.ToString("N"));
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        // A Lights folder is picked by a click on its name (the arrow folds it); its panel shows in the details.
        var pickable = LightSetupGroups.Pickable(folder);
        var picked = pickable && posing.Pick == ScenePick.LightFolder && lightFolders.Folder == folder.Id;
        var open = ImGui.TreeNodeEx($"{folder.Name} ({tree.ItemsIn(folder.Id).Count})###folder",
            ImGuiTreeNodeFlags.DefaultOpen | ImGuiTreeNodeFlags.SpanAvailWidth | ImGuiTreeNodeFlags.OpenOnArrow | (picked ? ImGuiTreeNodeFlags.Selected : ImGuiTreeNodeFlags.None));
        if (pickable && ImGui.IsItemClicked(ImGuiMouseButton.Left) && !ImGui.IsItemToggledOpen())
        {
            lightFolders.Folder = folder.Id;
            Show(ScenePick.LightFolder);
        }
        if (pickable)
            Ui.Tooltip(session.LightGroups.Find(folder.Id) != null ? "Click to edit its lighting setup." : "Click to give it a centre and use the lighting setup controls.");
        DragSource(SceneNode.Of(folder.Id), folder.Name);
        Drop(folder.Kind, folder.Id, null);
        if (ImGui.BeginPopupContextItem("folder-menu"))
        {
            posing.CloseOnEscape();
            if (UiHelpers.MenuItem("Rename"))
                RenameFolder(folder.Id);
            if (UiHelpers.MenuItem("New folder inside"))
                NewFolder(folder.Kind, folder.Id);
            ImGui.Separator();
            if (UiHelpers.MenuItem("Delete..."))
            {
                folderDeleting = folder.Id;
                opening = FolderDeletePopup;
            }
            ImGui.EndPopup();
        }
        ImGui.TableNextColumn();
        var hidden = folder.Hidden;
        // Cameras can't be hidden, so their folders have no eye.
        if (folder.Kind != SceneGroup.Cameras && UiHelpers.IconToggle("hide", hidden ? FontAwesomeIcon.EyeSlash : FontAwesomeIcon.Eye, ref hidden,
                hidden ? "Show this folder's contents." : "Hide this folder's contents, including items added later.", ghost: true))
            Apply(tree.SetHidden(folder.Id, hidden));
        if (open)
        {
            foreach (var child in folder.Children)
            {
                if (!child.IsFolder)
                    DrawItem(child.Item, folder.Id);
                else if (tree.Find(child.Folder) is { } inner)
                    DrawFolder(tree, inner);
            }
            ImGui.TreePop();
        }
        ImGui.PopID();
    }

    private void DrawItem(SceneItem item, Guid folder)
    {
        switch (item.Kind)
        {
            case SceneItemKind.Prop:
                if (propViews.FirstOrDefault(view => view.Id == item.Id) is { } prop)
                    DrawProp(prop, folder);
                break;
            case SceneItemKind.Light:
                if (lightViews.FirstOrDefault(view => view.Id == item.Id) is { } light)
                    DrawLight(light, folder);
                break;
            case SceneItemKind.Camera:
                if (session.Cameras.Find(item.Id) is { } camera)
                    DrawCamera(camera, folder);
                break;
            default:
                if (actorRows.FirstOrDefault(row => Item(row) == item) is { } actor)
                    DrawActor(actor, folder);
                break;
        }
    }

    private void NewFolder(SceneGroup group, Guid? parent)
    {
        var tree = session.Tree;
        var (made, why) = tree.Create(NextName(tree), group, parent);
        problem = why;
        if (made is { } id)
            RenameFolder(id);
    }

    private void RenameFolder(Guid id)
    {
        var name = session.Tree.Find(id)?.Name ?? string.Empty;
        renaming = new Renaming(name, SceneRecords.MaxText, text => session.Tree.Rename(id, text));
        renameText = name;
        opening = RenamePopup;
    }

    /// <summary>"Folder N" with the first N no folder has.</summary>
    private static string NextName(SceneTree tree)
    {
        var names = tree.Folders.Select(folder => folder.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var number = 1;
        while (names.Contains($"Folder {number}"))
            number++;
        return $"Folder {number}";
    }

    // ---- Rows ----

    private void DrawCamera(VirtualCamera camera, Guid? folder)
    {
        var list = session.Cameras;
        var saved = camera.Kind != CameraKind.Default;
        var current = camera == list.Current;
        ImGui.PushID($"camera-{camera.Id}");
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        string? mark = camera.Kind switch
        {
            CameraKind.Default => "game's",
            CameraKind.Free => camera.Locked ? "free, locked" : "free",
            _ => camera.Locked ? "locked" : null,
        };
        // Another GPose Together member editing it: said on the row, its edits refused.
        var held = session.HeldBy(Together.SceneKind.Camera, camera.Id);
        if (session.TogetherLocks?.Mark(Together.SceneKind.Camera, camera.Id) is { } editing)
            mark = mark == null ? editing : $"{mark}, {editing}";
        // A game camera flying (Fly) shows the plane too.
        var flies = camera.Kind == CameraKind.Free || current && list.Flying;
        if (Row(flies ? FontAwesomeIcon.Plane : FontAwesomeIcon.Video, camera.Name, mark, posing.Pick == ScenePick.Camera && current, current))
        {
            problem = list.Select(camera.Id);
            Show(ScenePick.Camera);
        }
        Ui.Tooltip(saved ? "Click to switch to this camera." : "The game's default camera. Click to switch to it.");
        var item = SceneItem.Camera(camera.Id);
        DragSource(SceneNode.Of(item), camera.Name);
        Drop(SceneGroup.Cameras, folder, SceneNode.Of(item));
        if (saved && ImGui.BeginPopupContextItem("menu"))
        {
            posing.CloseOnEscape();
            if (UiHelpers.MenuItem("Rename", held))
            {
                renaming = new Renaming($"Camera {camera.Id}", CameraList.MaxName, text => session.HeldBy(Together.SceneKind.Camera, camera.Id) ?? list.Rename(camera.Id, text));
                renameText = camera.Name;
                opening = RenamePopup;
            }
            if (UiHelpers.MenuItem("Clone", null, "Duplicate this camera and switch to it."))
                Made(list.Clone(camera.Id));
            ImGui.Separator();
            if (UiHelpers.MenuItem("Delete...", held, current ? "The default camera takes over." : null))
                Confirm($"Delete {camera.Name}?", "Delete", () => actions.Delete(item));
            ImGui.EndPopup();
        }
        ImGui.TableNextColumn();
        if (saved)
        {
            var locked = camera.Locked;
            if (UiHelpers.IconToggle("lock", locked ? FontAwesomeIcon.Lock : FontAwesomeIcon.LockOpen, ref locked,
                    held ?? (locked ? "Camera is locked and ignores edits. Unlock to edit." : "Lock the camera at its current view."), enabled: held == null, ghost: true))
                problem = list.SetLocked(camera.Id, locked);
        }
        ImGui.PopID();
    }

    /// <summary>A camera made or cloned: shown, or the problem.</summary>
    private void Made(string? why)
    {
        problem = why;
        if (why == null)
            Show(ScenePick.Camera);
    }

    private void DrawActor(ActorRow row, Guid? folder)
    {
        var item = Item(row);
        ImGui.PushID($"actor-{row.Index}");
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        var mark = row.Spawn is { Settled: false } ? "being drawn" : row.Kind switch
        {
            ActorKind.Yours => "you",
            ActorKind.Ours => "spawned",
            ActorKind.Together => "Together",
            _ => null,
        };
        var posed = row.Index == editor.ActorIndex;
        if (Row(FontAwesomeIcon.User, row.Shown, mark,
                posing.Pick == ScenePick.Actor && session.Picks.Contains(row.Id), posed, row.Dimmed))
        {
            problem = roster.Click(row, keys.Ctrl, keys.Shift, actorRows);
            Show(ScenePick.Actor);
        }
        // A double-click poses it: its first click picked it, the second opens the Posing window.
        if (ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
        {
            posing.IsOpen = true;
            posing.BringToFront();
        }
        Ui.Tooltip(ActorTip(row));
        if (item is { } part)
        {
            DragSource(SceneNode.Of(part), row.Shown);
            Drop(SceneGroup.Actors, folder, SceneNode.Of(part));
        }
        if (ImGui.BeginPopupContextItem("menu"))
        {
            posing.CloseOnEscape();
            DrawActorMenu(row);
            ImGui.EndPopup();
        }
        ImGui.TableNextColumn();
        var hidden = row.Hidden;
        var refused = roster.Refusal(row, ActorAction.Hide);
        if (UiHelpers.IconToggle("hide", hidden ? FontAwesomeIcon.EyeSlash : FontAwesomeIcon.Eye, ref hidden,
                refused ?? (hidden ? "Show the actor." : "Hide the actor until it redraws."), refused == null, ghost: true))
            problem = roster.SetVisible(row.Index, !hidden);
        ImGui.PopID();
    }

    private string ActorTip(ActorRow row)
    {
        // A stand-in: the member it stands in for, under the name the list shows; another member's spawn: who made it.
        var tip = row.Creator is { } creator ? $"{row.Shown}\n{ActorRules.RemoteSpawnTip(creator)}"
            : row.Kind == ActorKind.Together ? ActorRules.StandInTip(row.Shown)
            : row.GameShown != row.Shown ? $"{row.GameShown} in the game" : row.Shown;
        if (row.Kind == ActorKind.Together ? row.Shown != row.Name : row.GameShown != row.GameName)
            tip += "\nA player's name, hidden in Settings.";
        if (row.Index == roster.TargetIndex)
            tip += "\nThe GPose target.";
        if (row.Spawn is { } spawn)
        {
            if (spawn.Preset != null)
                tip += session.Presets.Find(spawn.Preset.Value) is { } preset ? $"\nFrom the preset {preset.Name}" : "\nFrom a preset since deleted";
            if (spawn.World is { } world)
                tip += $"\nCopied from {ShownNames.World(world.Name, world.Kind, world.ObjectIndex, roster.HidePlayerNames)} ({WorldSources.Label(world.Kind)})";
            foreach (var note in spawn.Notes)
                tip += "\n" + note;
        }
        if (row.Dimmed)
            tip += "\nNot drawn right now (off screen or out of draw range).";
        return tip + "\nCtrl+click or Shift+click to select several. Double-click to open the Posing window.";
    }

    /// <summary>
    /// Runs a popup's action on the actor while its slot still holds it (the index with the same address): a slot freed and used again while
    /// the popup was open holds another actor. Why not, or the action's own.
    /// </summary>
    private string? Still(ActorId id, Func<string?> run) => roster.Row(id.ObjectIndex)?.Id == id ? run() : "The actor is gone.";

    private void DrawActorMenu(ActorRow row)
    {
        var id = row.Id;
        if (UiHelpers.MenuItem("Rename", roster.Refusal(row, ActorAction.Rename), "Only these lists show the new name."))
        {
            renaming = new Renaming(row.GameShown, ActorNames.MaxLength, text => Still(id, () => roster.Rename(id.ObjectIndex, text)),
                () => Still(id, () => roster.Rename(id.ObjectIndex, null)), $"Show \"{row.GameShown}\" again.");
            // A hidden player's name isn't put in the box: it starts empty, with the hidden label as its hint. So does a GPose Together
            // member's name a scene load gave, shown as "Actor N" (confirming that would drop the name).
            var hiddenMember = session.HidePlayerNames && session.Names.Player(id);
            renameText = !hiddenMember && (row.Renamed || row.GameShown == row.GameName) ? row.Name : string.Empty;
            opening = RenamePopup;
        }
        if (UiHelpers.MenuItem("Clone", roster.Refusal(row, ActorAction.Clone), "Spawn a copy, with the + menu's options."))
            problem = roster.Clone(row.Index, roster.CopyPosition).Problem;
        if (UiHelpers.MenuItem("Move to you", roster.Refusal(row, ActorAction.MoveToYou), "Move it to your character, facing the same way."))
            problem = roster.MoveToYou(row.Index);
        if (UiHelpers.MenuItem("Move to camera", roster.Refusal(row, ActorAction.MoveToCamera) ?? editor.ModelBlocked, "Move it under the camera at its own height."))
            problem = roster.MoveToCamera(row.Index);
        if (UiHelpers.MenuItem("Redraw", roster.Refusal(row, ActorAction.Redraw), "Load the actor again, such as after a mod change. It stays in place and keeps its pose."))
            problem = roster.Redraw(row.Index);
        var picked = session.Picks.Count;
        if (picked > 1)
        {
            ImGui.Separator();
            DrawArrangeMenus();
            if (UiHelpers.MenuItem($"Redraw selected ({picked})"))
                problem = roster.RedrawPicked().Problem;
            if (UiHelpers.MenuItem($"Clone selected ({picked})"))
                problem = roster.ClonePicked().Problem;
            var ours = roster.PickedOurs;
            if (UiHelpers.MenuItem($"Delete selected ({ours})...", ours > 0 ? null : "None of the selected actors is a spawned actor."))
                Confirm(ours == 1 ? "Delete 1 selected spawned actor? The others stay." : $"Delete {ours} selected spawned actors? The others stay.", "Delete", () =>
                {
                    roster.DeletePicked();
                    return null;
                });
        }
        ImGui.Separator();
        if (UiHelpers.MenuItem("Delete...", roster.Refusal(row, ActorAction.Delete)))
            Confirm($"Delete {row.Shown}?", "Delete", () => Still(id, () => roster.Delete(id.ObjectIndex)));
    }

    /// <summary>The Arrange and Look at submenus, on every picked actor (<see cref="ActorArrangeActions"/>); the posed one leads when it is picked.</summary>
    private void DrawArrangeMenus()
    {
        if (ImGui.BeginMenu("Arrange"))
        {
            var group = arranging.Group(actorRows);
            void Item(string label, Arrangement arrangement, string? tip = null)
            {
                if (UiHelpers.MenuItem(label, arranging.Refusal(arrangement, group), tip))
                    problem = arranging.Arrange(arrangement, actorRows);
            }
            Item("Swap places", Arrangement.Swap);
            Item("Line up", Arrangement.LineUp, "Put them on a straight line between the two furthest apart.");
            Item("Space evenly", Arrangement.Space, "Line them up with equal gaps between the two furthest apart.");
            ImGui.Separator();
            Item("Face each other", Arrangement.FaceEachOther, group.Actors.Count > 2 ? "Turn them towards the middle of the group." : null);
            Item("Face the camera", Arrangement.FaceCamera);
            Item("Same facing", Arrangement.SameFacing, group.Actors.Count > 0 ? $"Turn the others the same way as {group.Actors[0].Row.Shown}." : null);
            ImGui.EndMenu();
        }
        if (ImGui.BeginMenu("Look at"))
        {
            if (UiHelpers.MenuItem("Camera", null, "Their gaze follows the camera."))
                problem = arranging.LookAt(GazeMode.Camera, actorRows);
            if (arranging.Picked(actorRows) is [var lead, ..] && UiHelpers.MenuItem($"{lead.Shown}##look-at-lead", null, $"The others look at {lead.Shown}."))
                problem = arranging.LookAt(GazeMode.Actor, actorRows);
            if (UiHelpers.MenuItem("Off", null, "No gaze: the game's pose."))
                problem = arranging.LookAt(GazeMode.None, actorRows);
            ImGui.EndMenu();
        }
    }

    /// <summary>
    /// The Actors group's + menu: New actor, Clone selected, From the world, a minion, monster, NPC, mount or ornament from the NPC library
    /// (<see cref="DrawNpcPicker"/>), From a preset, Presets, and the option a new actor takes.
    /// </summary>
    private void DrawActorAdd()
    {
        if (!ImGui.BeginPopup("add"))
            return;
        posing.CloseOnEscape();
        var you = actorRows.FirstOrDefault(row => row.Kind == ActorKind.Yours);
        var cloneRefused = you == null ? "Your character isn't loaded yet." : roster.Refusal(you, ActorAction.Clone);
        if (UiHelpers.MenuItem("New actor", cloneRefused, "Spawn a copy of your character."))
            problem = roster.Clone(you!.Index, roster.CopyPosition).Problem;
        var picked = session.Picks.Count;
        if (UiHelpers.MenuItem($"Clone selected ({picked})", picked > 0 ? null : "Ctrl+click or Shift+click rows to select actors first."))
            problem = roster.ClonePicked().Problem;
        if (UiHelpers.MenuItem("From the world...", null, "Spawn a copy of a nearby player or NPC."))
        {
            worldSearch = string.Empty;
            opening = WorldPopup;
        }
        for (var kind = 0; kind < NpcMenuKinds.Length; kind++)
        {
            if (!UiHelpers.MenuItem($"{NpcMenuNames[kind]}...", cloneRefused, NpcMenuTips[kind]))
                continue;
            npcKind = kind;
            npcSearch = string.Empty;
            opening = NpcPopup;
        }
        if (ImGui.BeginMenu("From a preset"))
        {
            var presets = session.Presets.Presets;
            if (presets.Count == 0)
                Ui.Hint("No presets yet.");
            foreach (var preset in presets)
                if (ImGui.MenuItem($"{preset.Name}##preset-{preset.Id}"))
                    problem = roster.SpawnPreset(preset.Id).Problem;
            ImGui.EndMenu();
        }
        if (UiHelpers.MenuItem("Presets...", null, "Make and edit actor presets."))
            ShowPresets();
        ImGui.Separator();
        var copyPosition = roster.CopyPosition;
        if (ImGui.MenuItem("Spawn at drawn position", copyPosition, true))
            roster.CopyPosition = !copyPosition;
        Ui.Tooltip("Includes heels and seat offsets. When off, uses the source's own position.");
        ImGui.EndPopup();
    }

    private void DrawProp(PropView prop, Guid? folder)
    {
        var props = session.Props;
        var item = SceneItem.Prop(prop.Id);
        ImGui.PushID($"prop-{prop.Id}");
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        var held = session.HeldBy(Together.SceneKind.Prop, prop.Id);
        var environment = prop.Minion != null && config.MinionEnvironments.Contains(prop.Minion.Source.CategoryKey());
        var mark = prop.Problem != null ? "unavailable" : prop.Reloading ? "loading" : session.TogetherLocks?.Mark(Together.SceneKind.Prop, prop.Id);
        if (Row(environment ? FontAwesomeIcon.Globe : FontAwesomeIcon.Cube, prop.Label, mark,
                posing.Pick == ScenePick.Prop && posing.Props?.Picked == prop.Id))
        {
            if (posing.Props != null)
                posing.Props.Picked = prop.Id;
            Show(ScenePick.Prop);
        }
        if (revealPlacement && posing.Pick == ScenePick.Prop && posing.Props?.Picked == prop.Id)
            ImGui.SetScrollHereY();
        Ui.Tooltip(prop.Problem ?? prop.Minion?.Source.Name ?? $"Model {prop.Model}");
        DragSource(SceneNode.Of(item), prop.Label);
        Drop(SceneGroup.Props, folder, SceneNode.Of(item));
        if (ImGui.BeginPopupContextItem("menu"))
        {
            posing.CloseOnEscape();
            if (UiHelpers.MenuItem("Clone", props.Count < PropSpawns.MaxProps ? null : $"At most {PropSpawns.MaxProps} props.", "Duplicate with the same appearance and position."))
            {
                var (copy, why) = props.Duplicate(prop.Id);
                problem = why;
                if (copy != null && posing.Props != null)
                {
                    posing.Props.Picked = copy.Id;
                    Show(ScenePick.Prop);
                }
            }
            if (UiHelpers.MenuItem("Move to you", held, "Move it to your character. Rotation and scale stay."))
                problem = props.MoveToYou(prop.Id);
            if (UiHelpers.MenuItem("Move to camera", held, "Move it under the camera at its own height. Rotation and scale stay."))
                problem = props.MoveToCamera(prop.Id);
            ImGui.Separator();
            if (UiHelpers.MenuItem("Delete...", held))
                Confirm($"Delete {prop.Label}?", "Delete", () => actions.Delete(item));
            ImGui.EndPopup();
        }
        ImGui.TableNextColumn();
        var hidden = prop.Hidden;
        if (UiHelpers.IconToggle("hide", hidden ? FontAwesomeIcon.EyeSlash : FontAwesomeIcon.Eye, ref hidden, held ?? (hidden ? "Show the prop." : "Hide the prop."),
                enabled: held == null, ghost: true))
            problem = props.SetHidden(prop.Id, hidden);
        ImGui.PopID();
    }

    private void DrawLight(LightView light, Guid? folder)
    {
        var lights = session.Lights;
        var item = SceneItem.Light(light.Id);
        var pick = new LightPanel.Pick(light.Id, null);
        ImGui.PushID($"light-{light.Id}");
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        var held = session.HeldBy(Together.SceneKind.Light, light.Id);
        if (Row(FontAwesomeIcon.Lightbulb, light.Label,
                session.TogetherLocks?.Mark(Together.SceneKind.Light, light.Id) ?? (light.Imported ? "world copy" : light.Studio ? "studio set" : light.Stage ? "stage" : null),
                posing.Pick == ScenePick.Light && posing.Lights.Picked == pick))
        {
            posing.Lights.Picked = pick;
            Show(ScenePick.Light);
        }
        if (light.Imported)
            Ui.Tooltip(light.Import != null ? "Copy of a world light. The original stays hidden until you delete this copy." : "Copy of a world light that moved or is gone.");
        DragSource(SceneNode.Of(item), light.Label);
        Drop(SceneGroup.Lights, folder, SceneNode.Of(item));
        if (ImGui.BeginPopupContextItem("menu"))
        {
            posing.CloseOnEscape();
            if (UiHelpers.MenuItem("Clone", null, "Duplicate this light, switched on."))
                Picked(lights.Clone(light.Id));
            if (UiHelpers.MenuItem("Clone to other side", null, "Duplicate this light on the actor's other side, left and right as the camera sees them."))
                Picked(setups.Mirror(light.Id, clone: true));
            if (UiHelpers.MenuItem("Move to other side", held, "Move it to the actor's other side, left and right as the camera sees them."))
                problem = setups.Mirror(light.Id, clone: false).Problem;
            if (UiHelpers.MenuItem("Move to camera", held, "Move it to the camera, facing where it faces."))
                problem = lights.MoveToCamera(light.Id);
            ImGui.Separator();
            if (UiHelpers.MenuItem("Delete...", held, light.Import != null ? "The original world light shows again." : null))
                Confirm($"Delete {light.Label}?", "Delete", () => actions.Delete(item));
            ImGui.EndPopup();
        }
        ImGui.TableNextColumn();
        var off = light.Hidden;
        if (UiHelpers.IconToggle("hide", off ? FontAwesomeIcon.EyeSlash : FontAwesomeIcon.Eye, ref off, held ?? (off ? "Turn the light on." : "Turn the light off. Its values stay."),
                enabled: held == null, ghost: true))
            problem = lights.SetVisible(light.Id, !off);
        ImGui.PopID();
    }

    private void DrawCameraLight(CameraLightView light)
    {
        var pick = new LightPanel.Pick(null, light.Index);
        ImGui.PushID($"camera-light-{light.Index}");
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        if (Row(FontAwesomeIcon.Lightbulb, light.Label, light.Touched != LightFields.None ? "changed" : null,
                posing.Pick == ScenePick.Light && posing.Lights.Picked == pick))
        {
            posing.Lights.Picked = pick;
            Show(ScenePick.Light);
        }
        Ui.Tooltip("GPose camera light. Changes reset when you leave GPose.");
        if (ImGui.BeginPopupContextItem("menu"))
        {
            posing.CloseOnEscape();
            if (UiHelpers.MenuItem("Clone", null, "Duplicate as a new light."))
                Picked(session.Lights.CloneCamera(light.Index));
            ImGui.EndPopup();
        }
        ImGui.TableNextColumn();
        ImGui.PopID();
    }

    private void DrawDutyLights(LightView[] lights)
    {
        if (lights.Length == 0)
            return;

        ImGui.PushID($"duty-lights-{session.Stage.Scene?.Id}");
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        var open = ImGui.TreeNodeEx($"Duty lights ({lights.Length})###folder", ImGuiTreeNodeFlags.SpanAvailWidth);
        ImGui.TableNextColumn();
        var hidden = lights.All(light => light.Hidden);
        if (UiHelpers.IconToggle("hide", hidden ? FontAwesomeIcon.EyeSlash : FontAwesomeIcon.Eye, ref hidden,
                hidden ? "Show these duty lights." : "Hide these duty lights.", ghost: true))
        {
            var items = lights.Select(light => SceneItem.Light(light.Id)).ToArray();
            Apply(hidden ? SceneTreeChange.None with { Hide = items } : SceneTreeChange.None with { Show = items });
        }
        if (open)
        {
            foreach (var light in lights)
                DrawLight(light, null);
            ImGui.TreePop();
        }
        ImGui.PopID();
    }

    private void DrawWorldLights()
    {
        ImGui.PushID("world-lights");
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        if (Row(FontAwesomeIcon.Globe, "World lights", null, posing.Pick == ScenePick.WorldLights))
            Show(ScenePick.WorldLights);
        Ui.Tooltip("The zone's lights. Turn them off, or copy them to edit.");
        ImGui.TableNextColumn();
        ImGui.PopID();
    }

    /// <summary>
    /// The shader PBR lights' row (<see cref="ShaderLightsPanel"/>): how many are on, and their switch, greyed while another GPose Together member
    /// has control of the scene.
    /// </summary>
    private void DrawShaderLights()
    {
        var fx = session.PostFx;
        var lights = fx.ShaderLights;
        ImGui.PushID("shader-lights");
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        if (Row(FontAwesomeIcon.Sun, "Shader lights", ShaderLightsPanel.Note(lights), posing.Pick == ScenePick.ShaderLights))
            Show(ScenePick.ShaderLights);
        Ui.Tooltip("Up to 24 extra lights with contact shadows.");
        ImGui.TableNextColumn();
        var held = session.SceneHeldBy();
        var off = !lights.Enabled;
        if (UiHelpers.IconToggle("hide", off ? FontAwesomeIcon.EyeSlash : FontAwesomeIcon.Eye, ref off,
                held ?? (off ? "Turn the shader lights on." : "Turn the shader lights off. Their values stay."), enabled: held == null, ghost: true))
            problem = fx.SetShaderLights(lights with { Enabled = !off });
        ImGui.PopID();
    }

    /// <summary>A light made by a clone: picked and shown, or the problem.</summary>
    private void Picked((LightView? Light, string? Problem) made)
    {
        posing.Lights.Made(made);
        problem = made.Problem;
        if (made.Light != null)
            Show(ScenePick.Light);
    }

    /// <summary>
    /// A part's row in the first column: its kind's glyph (in the accent while it is the one in use), its name (in the hint colour with
    /// <paramref name="dim"/>: an actor the game isn't drawing, still clickable), and its state mark in the hint colour after it. True when clicked.
    /// </summary>
    private static bool Row(FontAwesomeIcon icon, string name, string? mark, bool selected, bool active = false, bool dim = false)
    {
        var p = Theme.Current.Palette;
        ImGui.AlignTextToFramePadding();
        Ui.Icon(icon, active ? p.Accent : p.Muted);
        ImGui.SameLine();
        var text = ImGui.GetCursorScreenPos() + new Vector2(0, ImGui.GetStyle().FramePadding.Y);
        if (dim)
            ImGui.PushStyleColor(ImGuiCol.Text, p.Hint);
        var clicked = ImGui.Selectable($"{name}##row", selected);
        if (dim)
            ImGui.PopStyleColor();
        if (mark != null)
            ImGui.GetWindowDrawList().AddText(text + new Vector2(ImGui.CalcTextSize(name).X + ImGui.GetStyle().ItemSpacing.X, 0), ImGui.GetColorU32(p.Hint), mark);
        return clicked;
    }

    // ---- Drag and drop ----

    private void DragSource(SceneNode node, string label)
    {
        if (!ImGui.BeginDragDropSource())
            return;
        dragging = node;
        ImGui.SetDragDropPayload(Payload, ReadOnlySpan<byte>.Empty, ImGuiCond.None);
        ImGui.TextUnformatted(label);
        ImGui.EndDragDropSource();
    }

    /// <summary>
    /// A drop on the last item of a part or folder of the same group: it goes into <paramref name="into"/> (the group's top level when null),
    /// before <paramref name="before"/>.
    /// </summary>
    private void Drop(SceneGroup group, Guid? into, SceneNode? before)
    {
        if (dragging is not { } node || (node.IsFolder ? session.Tree.Find(node.Folder)?.Kind : node.Item.Group) != group || !ImGui.BeginDragDropTarget())
            return;
        if (!ImGui.AcceptDragDropPayload(Payload, ImGuiDragDropFlags.None).IsNull)
        {
            dragging = null;
            Apply(session.Tree.Move(node, into, before));
        }
        ImGui.EndDragDropTarget();
    }

    private void Apply(SceneTreeChange change)
    {
        var problems = actions.Apply(change);
        problem = problems.Count > 0 ? string.Join(" ", problems) : null;
    }

    // ---- Popups ----

    private void Confirm(string question, string action, Func<string?> run)
    {
        confirming = (question, action, run);
        opening = ConfirmPopup;
    }

    private void DrawConfirm()
    {
        if (confirming is { } ask && UiHelpers.ConfirmPopup(ConfirmPopup, ask.Question, ask.Action, posing.CloseOnEscape))
        {
            problem = ask.Run();
            confirming = null;
        }
    }

    private void DrawRename()
    {
        if (!ImGui.BeginPopup(RenamePopup))
            return;
        posing.CloseOnEscape();
        if (renaming is not { } target)
        {
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }
        if (ImGui.IsWindowAppearing())
            ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(200 * Theme.Current.Metrics.Scale);
        var enter = ImGui.InputTextWithHint("##scene-rename-text", target.Hint, ref renameText, target.MaxLength, ImGuiInputTextFlags.EnterReturnsTrue);
        if (ImGui.Button("Rename##scene-rename-apply") || enter)
        {
            problem = target.Apply(renameText);
            ImGui.CloseCurrentPopup();
        }
        if (target.Clear is { } clear)
        {
            ImGui.SameLine();
            if (ImGui.Button("Game's name##scene-rename-clear"))
            {
                problem = clear();
                ImGui.CloseCurrentPopup();
            }
            if (target.ClearTip != null)
                Ui.Tooltip(target.ClearTip);
        }
        ImGui.EndPopup();
    }

    private void DrawFolderDelete(SceneTree tree)
    {
        if (!ImGui.BeginPopup(FolderDeletePopup))
            return;
        posing.CloseOnEscape();
        if (folderDeleting is not { } id || tree.Find(id) is not { } folder)
        {
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }
        var ours = tree.Deletes(id, StandInItem);
        ImGui.TextUnformatted($"Delete folder {folder.Name}?");
        if (ImGui.Button("Keep its contents##scene-folder-keep"))
        {
            Apply(tree.Delete(id, false));
            ImGui.CloseCurrentPopup();
        }
        Ui.Tooltip("Move its contents to the top of the group, shown again if the folder hid them.");
        ImGui.SameLine();
        if (Ui.DangerButton(ours == 1 ? "Delete with 1 item##scene-folder-delete" : $"Delete with {ours} items##scene-folder-delete"))
        {
            Apply(tree.Delete(id, true, StandInItem));
            ImGui.CloseCurrentPopup();
        }
        Ui.Tooltip("Also delete its subfolders and their contents. Your character, GPose Together stand-ins and the default camera move to the top.");
        ImGui.SameLine();
        if (ImGui.Button("Cancel##scene-folder-cancel"))
            ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    /// <summary>
    /// The From the world picker: a search and the players and NPCs drawn around you a spawn can copy, nearest first, read every frame it is open;
    /// a click spawns the copy where it stands.
    /// </summary>
    private void DrawWorldPicker()
    {
        if (!ImGui.BeginPopup(WorldPopup))
            return;
        posing.CloseOnEscape();
        if (ImGui.IsWindowAppearing())
            ImGui.SetKeyboardFocusHere();
        var scale = Theme.Current.Metrics.Scale;
        ImGui.SetNextItemWidth(300 * scale);
        Ui.SearchBox("##world-search", ref worldSearch, "Search by name or kind");
        // Each name as shown (a player's hidden with the setting on), so the search never finds a hidden name.
        var found = roster.WorldActors(worldSearch, shownNames: true);
        if (ImGui.BeginChild("##world-list", new Vector2(300 * scale, 280 * scale)))
        {
            if (found.Count == 0)
                Ui.Hint(worldSearch.Trim().Length == 0 ? "No other player or NPC is near you." : "Nothing matches the search.");
            foreach (var actor in found)
            {
                var distance = actor.Distance is { } metres ? $"{metres:0.0} m" : "distance unknown";
                if (ImGui.Selectable($"{actor.Name} ({WorldSources.Label(actor.Kind)}, {distance})##world-{actor.ObjectIndex}"))
                {
                    problem = roster.AddFromWorld(actor.ObjectIndex, actor.Address).Problem;
                    ImGui.CloseCurrentPopup();
                }
                Ui.Tooltip("Spawn a copy at its position.");
            }
        }
        ImGui.EndChild();
        ImGui.EndPopup();
    }

    /// <summary>
    /// The NPC picker the + menu's Minion, Monster, NPC, Mount and Ornament entries open on their kind, after the old Appearance tab's NPC
    /// library: a switch to another kind, a search by name, row id or model id, and the library's entries of the kind (<see cref="NpcSheets"/>)
    /// under a list clipper, with their game icons; a hint while the sheets are read, and a warning when part of them couldn't be. A click spawns
    /// the NPC as its own actor (<see cref="CharaFileActions.SpawnNpc"/>), as the From the world picker spawns.
    /// </summary>
    private void DrawNpcPicker()
    {
        var scale = Theme.Current.Metrics.Scale;
        ImGui.SetNextWindowSizeConstraints(new Vector2(320 * scale, 0), new Vector2(420 * scale, 600 * scale));
        if (!ImGui.BeginPopup(NpcPopup))
            return;
        posing.CloseOnEscape();
        var sheets = session.NpcSheet;
        if (sheets.Load() is not { } all)
        {
            Ui.Hint("Reading the game's NPC lists…");
            // The list's room, so the popup opens where the read list fits.
            ImGui.Dummy(new Vector2(320 * scale, 300 * scale));
            ImGui.EndPopup();
            return;
        }
        if (sheets.Problem is { } broken)
            Ui.Banner("scene-npc-sheets", Severity.Warning, $"Part of the NPC data couldn't be read: {broken}");
        Ui.TabStrip("npc-kind", NpcMenuNames, ref npcKind);
        if (ImGui.IsWindowAppearing())
            ImGui.SetKeyboardFocusHere();
        Ui.SearchBox("##npc-search", ref npcSearch, "Search by name, row id or model id");
        if (npcFoundFor != (npcSearch, npcKind, all.Count))
        {
            npcFoundFor = (npcSearch, npcKind, all.Count);
            npcFound = [.. NpcCatalog.Search(all, npcSearch, NpcCatalog.Bit(NpcMenuKinds[npcKind]))];
        }
        NpcEntry? clicked = null;
        var size = new Vector2(ImGui.GetTextLineHeight());
        if (ImGui.BeginChild("##npc-list", new Vector2(320 * scale, 300 * scale)))
        {
            if (npcFound.Length == 0)
                Ui.Hint(npcSearch.Trim().Length == 0 ? "The game lists none of these." : "Nothing matches the search.");
            foreach (var i in UiHelpers.RowsInView(npcFound.Length))
                if (NpcRow(npcFound[i], i, size))
                    clicked = npcFound[i];
        }
        ImGui.EndChild();
        if (clicked != null)
        {
            problem = posing.Charas?.SpawnNpc(clicked).Problem;
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }

    /// <summary>One NPC's row: its game icon for a minion, mount or ornament, its label, and its kind, row, model and parts in the tooltip. True when clicked.</summary>
    private bool NpcRow(NpcEntry entry, int row, Vector2 size)
    {
        ImGui.PushID(row);
        if (entry.Kind is NpcKind.Minion or NpcKind.Mount or NpcKind.Ornament)
        {
            // A missing icon file would throw from GetFromGameIcon, every frame, inside the popup's scopes.
            if (entry.Icon != 0 && textures.TryGetFromGameIcon(new GameIconLookup(entry.Icon), out var icon))
                ImGui.Image(icon.GetWrapOrEmpty().Handle, size);
            else
                ImGui.Dummy(size);
            ImGui.SameLine();
        }
        var clicked = ImGui.Selectable($"{entry.Label}##npc");
        Ui.Tooltip($"{NpcCatalog.KindName(entry.Kind)} {entry.Id}, model {entry.Look.ModelId}. Has: {AppearancePanel.NpcHas(entry.Look)}. Click to spawn it.");
        ImGui.PopID();
        return clicked;
    }

    /// <summary>
    /// The Lights + menu's Lighting setup... list: a search by name, description or heading, empty at each opening; the built-in setups under
    /// their category headings (Portrait, Cinematic, Scene, then any others: <see cref="LightSetupList.Group"/>), then yours that match under
    /// Yours with Rename and Delete (asked first), each with its description as its tooltip. A click places the setup at the subject
    /// (<see cref="SetupSubject"/>), picks its new folder and closes the list; a refusal or a note shows in the window's banner.
    /// </summary>
    private void DrawSetups()
    {
        var scale = Theme.Current.Metrics.Scale;
        ImGui.SetNextWindowSizeConstraints(new Vector2(260 * scale, 0), new Vector2(420 * scale, SetupsHeight * scale));
        if (!ImGui.BeginPopup(SetupsPopup))
            return;
        posing.CloseOnEscape();
        var builtIn = session.BuiltInLightSetups;
        var store = session.LightSetups;
        if (builtIn.Problem is { } unread)
            Ui.Banner("light-setups-built-in", Severity.Warning, unread);
        if (store.Problem is { } stored)
            Ui.Banner("light-setups-store", Severity.Warning, stored);
        if (store.Unsaved)
            Ui.Hint("Test changes, not saved.");
        if (ImGui.IsWindowAppearing())
        {
            setupSearch = string.Empty;
            ImGui.SetKeyboardFocusHere();
        }
        Ui.SearchBox("##light-setup-search", ref setupSearch, "Search by name, description or category");
        var groups = LightSetupList.Group(builtIn.Setups, setupSearch);
        // A copy: a click may rename or delete one.
        var yours = store.Setups.Where(setup => LightSetupList.Matches(setup, setupSearch, yours: true)).ToArray();
        // A child, so the search stays in view while the list scrolls; as tall as the popup's cap leaves under the banners, 420 at most.
        var left = SetupsHeight * scale - ImGui.GetCursorPosY() - ImGui.GetStyle().WindowPadding.Y;
        if (ImGui.BeginChild("##light-setup-list", new Vector2(320 * scale, Math.Clamp(left, 120 * scale, 420 * scale))))
        {
            if (builtIn.Setups.Count == 0 && store.Setups.Count == 0)
                Ui.Hint("No lighting setups yet. Save a lights folder as one from its panel.");
            else if (groups.Count == 0 && yours.Length == 0)
                Ui.Hint("No setups match.");
            foreach (var (category, listed) in groups)
            {
                Ui.SectionHeader(category);
                foreach (var setup in listed)
                    SetupRow(setup, null);
            }
            if (yours.Length > 0)
            {
                Ui.SectionHeader(LightSetupList.Yours);
                foreach (var setup in yours)
                    SetupRow(setup, store);
            }
        }
        ImGui.EndChild();
        ImGui.EndPopup();
    }

    /// <summary>One setup's row: its name and light count, a click places it; yours (<paramref name="store"/>) with Rename and Delete.</summary>
    private void SetupRow(LightSetupRecord setup, LightSetupStore? store)
    {
        ImGui.PushID(store == null ? $"built-in-{setup.Name}" : $"yours-{setup.Name}");
        var actions = store == null ? 0 : 2 * (ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.X);
        if (ImGui.Selectable($"{setup.Name} ({setup.Lights.Count})##place", false, ImGuiSelectableFlags.None,
                new Vector2(MathF.Max(120 * Theme.Current.Metrics.Scale, ImGui.GetContentRegionAvail().X - actions), 0)))
        {
            PlaceSetup(setup);
            // Inside the list's child the Selectable doesn't close the popup itself, so a double click would place it twice.
            ImGui.CloseCurrentPopup();
        }
        if (setup.Description.Length > 0)
            Ui.Tooltip(setup.Description);
        if (store != null)
        {
            ImGui.SameLine();
            if (Ui.IconButton("rename", FontAwesomeIcon.Pen, "Rename"))
            {
                setupRenaming = setup.Name;
                setupRenameText = setup.Name;
                ImGui.OpenPopup("rename-light-setup");
            }
            if (setupRenaming == setup.Name && UiHelpers.RenamePopup("rename-light-setup", setup.Name, ref setupRenameText, LightSetupStore.MaxName, posing.CloseOnEscape))
                problem = store.Rename(setup.Name, setupRenameText);
            ImGui.SameLine();
            if (Ui.IconButton("delete", FontAwesomeIcon.Trash, "Delete", danger: true))
                ImGui.OpenPopup("delete-light-setup");
            if (UiHelpers.ConfirmPopup("delete-light-setup", $"Delete the lighting setup {setup.Name}?", "Delete", posing.CloseOnEscape))
                problem = store.Delete(setup.Name);
        }
        ImGui.PopID();
    }

    /// <summary>Places the setup at the subject: its folder picked and shown, or why not; a note (camera overhead, a light's texture) in the banner.</summary>
    private void PlaceSetup(LightSetupRecord setup)
    {
        var (folder, why, note) = setups.Place(setup, SetupSubject());
        problem = why ?? note;
        if (folder is not { } id)
            return;
        lightFolders.Folder = id;
        Show(ScenePick.LightFolder);
    }

    /// <summary>The actor picked here (the posed actor, while an actor is picked) when it is tracked; else null, for the GPose target or you.</summary>
    private int? SetupSubject() =>
        posing.Pick == ScenePick.Actor && editor.ActorIndex >= 0 && roster.Row(editor.ActorIndex) != null ? editor.ActorIndex : null;
}
