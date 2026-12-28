using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Plugin.Services;
using InstantPose.Game;
using InstantPose.Posing;
using LinkUi;
using CsLightFlags = FFXIVClientStructs.FFXIV.Client.Graphics.Render.LightFlags;

namespace InstantPose.Windows;

/// <summary>
/// The lights' editor (P6.5b; since U2 the list is the Scene window's Lights group, <see cref="SceneWindow"/>, and the main window draws the
/// picked light's editor or, for the World lights row, the import list): the lights Instant Pose made and GPose's camera lights. The list is Ktisis's named light list (<c>Scene/Modules/Lights/LightModule.cs</c>, GPL-3.0): "Light N" for each light
/// made, made by shape at the camera with Brio's values (<see cref="LightDefaults"/>), turned off and on by its visibility, cloned and deleted
/// from its row; "Camera light 1" to 3 for each slot that holds a light Instant Pose can follow, cloned from its row (it has no on and off
/// here). The editor is Ktisis's light window (<c>Interface/Windows/Editors/LightWindow.cs</c>, GPL-3.0) with Brio's light editor's fields and
/// ranges (<c>UI/Controls/Editors/LightEditor.cs</c>, GPL-3.0): every <c>Render.Light</c> field, the colour as plain HDR (Ktisis's, not Brio's
/// <c>sqrt(colour / 6)</c>), only the fields the shape uses (<see cref="LightDefaults.Shown"/>). Since R1b it is four tabs (<see cref="TabNames"/>): the light's
/// own fields and its texture, then the place and turn (degrees) with Move to camera (Brio's <c>LightLifetimeCapability.MoveToCamera</c>), the
/// place around an actor (<see cref="DrawAround"/>) and the bone link, then Shadows and Advanced (the flags no editor shows, effect unmeasured), then the presets. Every value is the game's, read each frame;
/// a change writes that one field through <see cref="LightList"/>, once per frame it changes, as the World editor's sections do. Each row's reset
/// puts the field back to a new light's value for its shape, or for a camera light back as GPose had it. Lights made go when GPose ends; the
/// camera lights go back as found.
/// Import world light (P6.6a, Ktisis's copy and hide, <c>Scene/Modules/Lights/LightModule.cs</c> <c>AddFromOverworld</c>, GPL-3.0, here from a
/// list rather than its overlay markers): the zone's lights as a walk found them (when the list opens and on Refresh), nearest the camera first, at most
/// <see cref="LightList.WorldListCap"/>; an import makes "World light N", marked in the list, and hides the original until the copy goes; each
/// row's eye turns that world light off without a copy, and back on (<see cref="LightList.SetWorldOn"/>).
/// The overlay (P6.6b, <see cref="PosingOverlay"/>) shows the lights while a light is picked: a click on a light's shape picks it here, a click on a
/// world light's marker imports it as the Import button does, and its gizmo writes the place and turn as the Place fields do.
/// Presets (P6.7, <see cref="LightPresetActions"/>): the picked light saved by name into <c>LightPresets.json</c>, its place relative to the
/// GPose target (else your GPose character), and loaded as a new light at the same place relative to the anchor now; rename and delete.
/// A light made can be attached to the posed actor's selected bone (P9.5, <see cref="BoneLinkRow"/>) and follows it. A spot or flat light
/// made takes a texture from Ktisis's list (P9.7, <see cref="GoboPicker"/>), shown loading or failed as the game reports it.
/// </summary>
internal sealed class LightPanel(ITextureProvider textures, Action closeOnEscape, ShortcutKeys keys)
{
    private readonly GoboPicker gobos = new(textures, closeOnEscape);

    // The world lights selected in the import list, by address.
    private readonly RowPicks<nint> worldPicks = new();

    internal static readonly uint[] Shapes = [(uint)LightShapeId.PointLight, (uint)LightShapeId.SpotLight, (uint)LightShapeId.FlatLight, (uint)LightShapeId.WorldLight];
    private static readonly string[] FalloffNames = ["Linear", "Quadratic", "Cubic"];
    private static readonly CsLightFlags[] LightFlagsShown = [CsLightFlags.SpecularHighlights];
    private static readonly CsLightFlags[] ShadowFlagsShown = [CsLightFlags.DynamicShadows, CsLightFlags.CharacterShadows, CsLightFlags.ObjectShadows];

    // The flags neither Brio nor Ktisis shows: what they do isn't measured, so they sit folded under Advanced.
    private static readonly CsLightFlags[] AdvancedFlagsShown = [CsLightFlags.TimeAdjusted, CsLightFlags.SSAO_Omnishadows];

    private const string WorldHelp = "Import copies a world light into a light you can edit.\nThe original stays hidden until you delete the copy.\n"
        + "The eye turns a world light off without a copy.\nLeaving GPose restores every world light.\n\n"
        + "Ctrl+click a row to add it to the selection, Shift+click to select a range.\n"
        + "Lights within 30 m of the camera show as triangles on screen: click one to import it.";

    /// <summary>A light in the list: one made (its id) or a camera light (its slot, 0 to 2).</summary>
    internal readonly record struct Pick(int? Id, int? Camera);

    // The picked light and the last action's problem.
    private Pick? picked;
    private string? problem;

    // The place fields: the light's values while none is taken, held while one is (a turn read back as degrees would fight the drag).
    private Pick? placeFor;
    private bool placeHeld;
    private Vector3 position, euler;

    // Around an actor: the actor picked by its index (null: the GPose target, else you), and whether a light moved stays pointed at its head.
    private int? aroundIndex;
    private bool keepPointed;
    private LightSetupActions? setups;
    private LightPlacementMode mode;
    private bool ignoreHair;
    private int placementFrame = -1;

    public LightPlacementTool? Placement { get; private set; }
    public LightPlacementTool GetPlacement(PoseSession session) => Placement ??= new LightPlacementTool(session);
    public bool Placing => Placement is { Active: true, Bridge: false };
    public bool PlacementShown => placementFrame == ImGui.GetFrameCount();
    public void PlacementProblem(string? why) => problem = why;

    // The light the editor draws this frame: what it is, its values as the game holds them, and its camera baseline's changed fields.
    private Pick editing;
    private LightValues live;
    private LightFields touched;

    // The presets: the name typed for Save, the one being renamed and its new name.
    private string presetName = string.Empty;
    private string? presetRenaming;
    private string presetRenameText = string.Empty;
    private LightPresetActions? presets;

    /// <summary>The picked light (the list's and the overlay's clicks set it); null for none.</summary>
    public Pick? Picked
    {
        get => picked;
        set => picked = value;
    }

    /// <summary>
    /// The editor's tabs (R1b), which the main window's details draw over it: the light's own fields and texture; its place, turn, Move to
    /// camera, place around an actor and bone link; its shadows and the advanced switches; the presets. A camera light has content on each (its place and turn, its
    /// shadows, and Save takes it as a preset), so every light shows all four.
    /// </summary>
    internal static readonly string[] TabNames = ["Light", "Transform", "Shadows", "Presets"];

    private const int TransformTab = 1;
    private const int ShadowsTab = 2;
    private const int PresetsTab = 3;

    /// <summary>The tabs the details show over the editor, or null while there is nothing to edit (outside GPose).</summary>
    public string[]? Tabs(PoseSession session) => session.GPose.IsGPosing ? TabNames : null;

    /// <summary>
    /// The picked light's editor on <paramref name="tab"/> (<see cref="TabNames"/>), which the main window draws while a light is picked in its
    /// list; the list, Add and Delete all are the list's Lights group. The Presets tab draws without a pick (Load needs none); a pick that is
    /// gone is dropped, and the other tabs show an empty state then.
    /// </summary>
    /// <param name="editor">The posed actor's editor, whose actor and primary bone a light attaches to (<see cref="BoneLinkRow"/>).</param>
    public void Draw(PoseSession session, ActorRoster? roster, PoseEditor? editor, int tab)
    {
        if (!session.GPose.IsGPosing)
        {
            problem = null;
            Ui.EmptyState(FontAwesomeIcon.Lightbulb, "Not in GPose", "Enter GPose to add and edit lights.");
            return;
        }
        var lights = session.Lights;
        heldBy = id => session.HeldBy(Together.SceneKind.Light, id);
        if (problem != null)
            Ui.Banner("lights-problem", Severity.Warning, problem);
        // The pick before the presets, so Save offers the light picked now.
        if (picked is { } pick && !Exists(lights, pick))
            picked = null;
        if (tab == PresetsTab)
        {
            if (roster != null)
                DrawPresets(session, presets ??= new LightPresetActions(session, new CameraPresetActions(session, roster)));
            return;
        }
        if (picked is { } now)
            DrawEditor(session, now, roster, editor, tab);
        else
            Ui.EmptyState(FontAwesomeIcon.Lightbulb, "No light picked", "Pick a light in the list, or add one with the + next to Lights.");
    }

    /// <summary>Whether the light is still in the list: one made by its id, a camera light while its slot holds a light.</summary>
    internal static bool Exists(LightList lights, Pick pick) =>
        pick.Id is { } id ? lights.Views.Any(view => view.Id == id) : lights.CameraViews.Any(view => view.Index == pick.Camera && view.Address != 0);

    /// <summary>The world lights' list (the list's World lights row, one page): the last walk's lights with their switches and imports.</summary>
    public void DrawWorldLights(PoseSession session)
    {
        if (!session.GPose.IsGPosing)
        {
            Ui.EmptyState(FontAwesomeIcon.Lightbulb, "Not in GPose", "Enter GPose to find the zone's lights.");
            return;
        }
        // Opened (not drawn last frame) or no walk yet this GPose session: walk now, so the list shows without a click.
        var frame = ImGui.GetFrameCount();
        if (frame != worldDrawnFrame + 1 || session.Lights.LastWalk == null)
            problem = session.Lights.WalkWorld().Problem;
        worldDrawnFrame = frame;
        if (problem != null)
            Ui.Banner("lights-problem", Severity.Warning, problem);
        DrawImport(session.Lights);
    }

    // The frame the world lights' list was last drawn, to walk again when it opens.
    private int worldDrawnFrame = -2;

    // Why a light made, by its id, is another GPose Together member's to edit now (PoseSession.HeldBy), set as the editor draws: every write
    // here checks it, not only the greyed controls.
    private Func<int, string?> heldBy = _ => null;

    /// <summary>A light made here or by the overlay (cloned or imported): picked, or the problem shown.</summary>
    internal void Made((LightView? Light, string? Problem) result)
    {
        problem = result.Problem;
        if (result.Light != null)
            picked = new Pick(result.Light.Id, null);
    }

    /// <summary>
    /// The presets (P6.7), as the camera editor's, the Presets tab: a name and Save (the picked light, every value, its place relative to the
    /// GPose target, else your GPose character; replacing a preset of that name), then a row per preset with Load (a new light at the same place
    /// relative to the anchor now, picked), Rename and Delete (confirmed). The file's problem, and a test's unsaved changes, show above.
    /// </summary>
    private void DrawPresets(PoseSession session, LightPresetActions actions)
    {
        var store = session.LightPresets;
        if (store.Unsaved)
            Ui.Hint("Test changes, not saved.");
        if (store.Problem is { } stored)
            Ui.Banner("light-preset-store", Severity.Warning, stored);
        var lights = session.Lights;
        var source = picked is { } pick ? pick.Id is { } id ? lights.Find(id)?.Label : LightList.CameraLabel(pick.Camera!.Value) : null;
        var refusal = source == null ? "Pick a light first." : LightPresetStore.NameProblem(presetName);
        var replaces = refusal == null && store.Find(presetName) != null;
        var saveLabel = replaces ? "Replace##light-preset-save" : "Save##light-preset-save";
        var buttonWidth = UiHelpers.IconTextButtonWidth(FontAwesomeIcon.Save, "Replace");
        ImGui.SetNextItemWidth(MathF.Max(80 * Theme.Current.Metrics.Scale, ImGui.GetContentRegionAvail().X - buttonWidth - ImGui.GetStyle().ItemSpacing.X));
        var enter = ImGui.InputTextWithHint("##light-preset-name", "Preset name", ref presetName, LightPresetStore.MaxName, ImGuiInputTextFlags.EnterReturnsTrue);
        UiHelpers.SameLineIfFits(buttonWidth);
        if (Ui.IconTextButton(FontAwesomeIcon.Save, saveLabel,
                refusal ?? $"{(replaces ? $"Replace the preset {presetName.Trim()} with {source}." : $"Save {source} as a preset.")}\nIts position is kept relative to the GPose target, or your character.",
                enabled: refusal == null) || enter && refusal == null)
            problem = picked is { } chosen ? actions.Save(presetName, chosen.Id, chosen.Camera).Problem : null;
        var records = store.Presets;
        if (records.Count == 0)
        {
            Ui.Hint("No light presets yet.");
            return;
        }
        if (!ImGui.BeginTable("light-presets", 2, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit))
            return;
        ImGui.TableSetupColumn("Preset", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Actions", ImGuiTableColumnFlags.WidthFixed);
        // A copy: a click may rename or delete one.
        foreach (var record in records.ToArray())
        {
            ImGui.PushID($"light-preset-{record.Name}");
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted($"{record.Name} ({ShapeName(record.Values.LightShape).ToLowerInvariant()}{(record.Visible ? string.Empty : ", off")})");
            Ui.Tooltip(record.Anchor switch
            {
                CameraAnchor.Target => "Placed relative to the GPose target.",
                CameraAnchor.You => "Placed relative to your character.",
                _ => "Placed where it was saved.",
            });
            ImGui.TableNextColumn();
            if (Ui.IconButton("load", FontAwesomeIcon.FolderOpen, "Load as a new light, placed relative to the GPose target or your character."))
            {
                var (made, why, _) = actions.Load(record.Name);
                Made((made, why));
            }
            ImGui.SameLine();
            if (Ui.IconButton("rename", FontAwesomeIcon.Pen, "Rename"))
            {
                presetRenaming = record.Name;
                presetRenameText = record.Name;
                ImGui.OpenPopup("rename-light-preset");
            }
            if (presetRenaming == record.Name && UiHelpers.RenamePopup("rename-light-preset", record.Name, ref presetRenameText, LightPresetStore.MaxName, closeOnEscape))
                problem = store.Rename(record.Name, presetRenameText);
            ImGui.SameLine();
            if (Ui.IconButton("delete", FontAwesomeIcon.Trash, "Delete", danger: true))
                ImGui.OpenPopup("delete-light-preset");
            if (UiHelpers.ConfirmPopup("delete-light-preset", $"Delete the light preset {record.Name}?", "Delete", closeOnEscape))
                problem = store.Delete(record.Name);
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    /// <summary>The world lights the last walk found (the button walks), nearest first, each with its distance, state, an off and on switch and an Import button.</summary>
    private void DrawImport(LightList lights)
    {
        // The last walk is the list's: the exit and a zone change drop it, so the list shows only after a walk in this GPose session.
        var walked = lights.LastWalk != null;
        if (Ui.IconTextButton(FontAwesomeIcon.Sync, "Refresh##light-walk", "Search the zone for lights, nearest the camera first."))
        {
            problem = lights.WalkWorld().Problem;
            walked = lights.LastWalk != null;
        }
        Ui.HelpTip(WorldHelp);
        if (!walked)
        {
            Ui.Hint("Find the zone's lights, then import one to edit a copy.");
            return;
        }
        var found = lights.WorldLights;
        if (found.Count == 0)
        {
            Ui.Hint("No world lights found.");
            return;
        }
        Ui.Hint(found.Count > LightList.WorldListCap ? $"{found.Count} found, showing the nearest {LightList.WorldListCap}." : $"{found.Count} found.");
        var shown = found.Take(LightList.WorldListCap).Select(view => view.Address).ToArray();
        worldPicks.Prune(shown.Contains);
        DrawWorldSwitches(lights, found);
        // Four columns, so the name keeps its room in the main window's 340 px: the state is the row's tooltip, and the switch shows it too.
        if (!ImGui.BeginTable("world-light-list", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.ScrollY,
                new Vector2(0, MathF.Min(found.Count, 8) * ImGui.GetFrameHeightWithSpacing() + ImGui.GetFrameHeight())))
            return;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Light", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Distance", ImGuiTableColumnFlags.WidthFixed);
        ImGui.TableSetupColumn("##switch", ImGuiTableColumnFlags.WidthFixed);
        ImGui.TableSetupColumn("##import", ImGuiTableColumnFlags.WidthFixed);
        ImGui.TableHeadersRow();
        foreach (var view in found.Take(LightList.WorldListCap))
        {
            ImGui.PushID($"world-{view.Address:X}");
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var copy = lights.ImportedBy(view.Address);
            var off = lights.WorldOff.ContainsKey(view.Address);
            if (ImGui.Selectable($"{ShapeName(view.Values.LightShape)} light##world-row", worldPicks.Contains(view.Address),
                    ImGuiSelectableFlags.SpanAllColumns | ImGuiSelectableFlags.AllowItemOverlap, new Vector2(0, ImGui.GetFrameHeight())))
                worldPicks.Click(view.Address, keys.Ctrl, keys.Shift, shown);
            Ui.Tooltip(copy != null ? $"Imported as {copy.Label}." : off ? "Turned off." : view.Visible ? "On." : "Off in the zone itself.");
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(view.Distance is { } distance ? $"{distance:0.0} m" : "?");
            ImGui.TableNextColumn();
            // Pressed while it shines; a click flips it (off here comes back on, on goes off), as the eye did.
            var shining = copy == null && !off && view.Visible;
            if (UiHelpers.IconToggle("switch", FontAwesomeIcon.Eye, ref shining,
                    copy != null ? $"Hidden until you delete {copy.Label}."
                    : off ? "Turned off. Click to turn it back on."
                    : view.Visible ? "On. Click to turn it off until you leave GPose."
                    : "Off in the zone itself.",
                    copy == null && (off || view.Visible), ghost: true))
                problem = lights.SetWorldOn(view.Address, off);
            ImGui.TableNextColumn();
            if (Ui.IconButton("import", FontAwesomeIcon.FileImport, copy != null ? $"Already imported as {copy.Label}." : "Import as a light you can edit. The original stays hidden until you delete the copy.",
                    copy == null))
                Made(lights.Import(view.Address));
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    /// <summary>The selected rows' off and on, then every world light's, a row each: one fresh walk each (<see cref="LightList.SetWorldOnMany"/>).</summary>
    private void DrawWorldSwitches(LightList lights, IReadOnlyList<WorldLightView> found)
    {
        var picks = worldPicks.Picked;
        var pickedOn = picks.Count(address => !lights.WorldOff.ContainsKey(address) && lights.ImportedBy(address) == null
            && found.Any(view => view.Address == address && view.Visible));
        var pickedOff = picks.Count(lights.WorldOff.ContainsKey);
        Ui.Label($"Selected ({picks.Count})");
        if (Ui.IconTextButton(FontAwesomeIcon.EyeSlash, $"Turn off ({pickedOn})##world-picked-off", "Turn off the selected lights that are on.", enabled: pickedOn > 0))
            problem = lights.SetWorldOnMany(picks, false).Problem;
        var pickedOnLabel = $"Turn on ({pickedOff})##world-picked-on";
        UiHelpers.SameLineIfFits(UiHelpers.IconTextButtonWidth(FontAwesomeIcon.Eye, pickedOnLabel));
        if (Ui.IconTextButton(FontAwesomeIcon.Eye, pickedOnLabel, "Turn the selected lights back on.", enabled: pickedOff > 0))
            problem = lights.SetWorldOnMany(picks, true).Problem;
        var anyOn = found.Any(view => view.Visible && !lights.WorldOff.ContainsKey(view.Address) && lights.ImportedBy(view.Address) == null);
        Ui.Label("All lights");
        if (Ui.IconTextButton(FontAwesomeIcon.EyeSlash, "Turn off##world-all-off", "Turn off every light in the zone. Leaving GPose turns them back on.", enabled: anyOn))
            problem = lights.SetWorldOnMany(null, false).Problem;
        var allOnLabel = $"Turn on ({lights.WorldOff.Count})##world-all-on";
        UiHelpers.SameLineIfFits(UiHelpers.IconTextButtonWidth(FontAwesomeIcon.Eye, allOnLabel));
        if (Ui.IconTextButton(FontAwesomeIcon.Eye, allOnLabel, "Turn every light you turned off back on.", enabled: lights.WorldOff.Count > 0))
            problem = lights.SetWorldOnMany(null, true).Problem;
    }

    /// <summary>
    /// The picked light's fields on one tab: Light (its own fields, then for a light made its texture), Transform (the place and turn with Move
    /// to camera, then for a light made its place around an actor and its bone link), or Shadows (the shadow fields, then the advanced switches), each under its section header.
    /// </summary>
    private void DrawEditor(PoseSession session, Pick pick, ActorRoster? roster, PoseEditor? editor, int tab)
    {
        var lights = session.Lights;
        var view = pick.Id is { } id ? lights.Find(id) : null;
        var camera = pick.Camera is { } index ? lights.CameraViews[index] : null;
        var read = pick.Id is { } light ? lights.Read(light) : lights.ReadCamera(pick.Camera!.Value);
        ImGui.Spacing();
        if (read is not { } now)
        {
            Ui.Hint("This light is gone.");
            return;
        }
        editing = pick;
        live = now.Values;
        touched = camera?.Touched ?? LightFields.None;
        var shape = live.LightShape;
        var scope = pick.Id is { } key ? $"light-{key}" : $"camera-light-{pick.Camera}";
        // Another GPose Together member editing it: said, and greyed until they let go (a camera light isn't shared).
        var held = pick.Id is { } shared ? session.HeldBy(Together.SceneKind.Light, shared) : null;
        if (held != null)
            Ui.HintWrapped(held);
        using var disabled = Ui.Disabled(held != null);
        ImGui.PushID(scope);
        switch (tab)
        {
            case TransformTab:
                using (Ui.Disabled(Placement?.Active == true))
                    DrawPlace(lights, pick);
                // A camera light's place is relative to the camera, so it has none around an actor.
                if (view != null && roster != null)
                    DrawAround(session, roster, view, now);
                else if (pick.Camera != null)
                    Ui.HintWrapped("To place a light on an actor, clone this camera light first.");
                // A camera light is GPose's own: only a light made here goes on a bone.
                if (Placement?.Active != true && pick.Id is { } made && BoneLinkRow.Draw(session, editor, BoneLinkTarget.Light(made)) is { } linkProblem)
                    problem = linkProblem;
                break;
            case ShadowsTab:
                Ui.SectionHeader("Shadows");
                DrawShadows(lights);
                Ui.SectionHeader("Advanced");
                Ui.HintWrapped("Effect unknown: these switches haven't been tested.");
                Flags(lights, AdvancedFlagsShown);
                break;
            default:
                Ui.SectionHeader("Light", $"{ShapeName(shape)}{(view?.Hidden == true ? ", off" : now.Visible ? string.Empty : ", not shown")}");
                if (camera != null)
                {
                    if (Ui.IconTextButton(FontAwesomeIcon.UndoAlt, "Reset all##camera-light-reset", "Reset every value changed here to GPose's.",
                            enabled: touched != LightFields.None))
                        problem = lights.RestoreCamera(camera.Index, LightFields.All);
                    Ui.HintWrapped("GPose's own camera light: turn it off in GPose's menu; changes reset when you leave GPose.");
                }
                DrawLight(session, editor, view, shape);
                // A camera light is GPose's own: only a light made here takes a texture.
                if (pick.Id is { } own)
                    DrawTexture(session, own, view?.Gobo, shape);
                break;
        }
        ImGui.PopID();
    }

    /// <summary>
    /// The Light tab's fields: for a light made its fixture (<see cref="LightFixtures"/>: picking one sets its fields; Custom once one of them is
    /// changed), then the shape, the colour with its temperature, the intensity, the falloff type (a change keeps the subject's head as bright,
    /// <see cref="LightFixtures.KeepLevel"/>), and the fields the shape shows.
    /// </summary>
    private void DrawLight(PoseSession session, PoseEditor? editor, LightView? view, uint shape)
    {
        var lights = session.Lights;
        var shown = LightDefaults.Shown(shape);
        // A camera light is GPose's own: only a light made here is given a fixture.
        if (view != null)
        {
            var current = LightFixtures.Shown(view.Fixture, live);
            var names = LightFixtures.All.Select(fixture => fixture.Name).ToArray();
            Ui.Label("Fixture", "Sets the light up as a studio or household light. Shows Custom once you change its shape, size, angles, falloff type or switches.");
            ImGui.SetNextItemWidth(RowWidth());
            if (Choice("##fixture", current, names, Array.IndexOf(names, current)) is { } chosen)
                problem = heldBy(view.Id) ?? lights.SetFixture(view.Id, LightFixtures.All[chosen]);
        }
        if (PickRow("Shape", "Point shines all round, spot in a cone, flat from an area, world in one direction like the sun.", LightFields.LightShape,
                lights, () => Choice("##shape", ShapeName(shape) + (LightDefaults.Spawnable(shape) ? string.Empty : $" ({shape})"), Shapes.Select(ShapeName).ToArray(),
                    Array.IndexOf(Shapes, shape)) is { } index ? Shapes[index] : (uint?)null) is { } newShape)
            Write(lights, live with { LightShape = newShape }, LightFields.LightShape);

        var color = live.Color;
        if (Row("Colour", "Channels can go above 1 for a brighter light (a new light starts at 20).\nCtrl+click a box to type a value.", LightFields.Color, lights,
                () => ImGui.ColorEdit3("##color", ref color, ImGuiColorEditFlags.Float | ImGuiColorEditFlags.Hdr)))
            Write(lights, live with { Color = color }, LightFields.Color);
        DrawKelvin(lights);
        var intensity = live.Intensity;
        if (Row("Intensity", null, LightFields.Intensity, lights, () => ImGui.DragFloat("##intensity", ref intensity, .01f, 0, 100, "%.3f")))
            Write(lights, live with { Intensity = intensity }, LightFields.Intensity);

        var falloffType = live.FalloffType;
        if (PickRow("Falloff type", "The curve the light fades along with distance. Changing it keeps the actor's face as bright.", LightFields.FalloffType, lights,
                () => Choice("##falloff-type", falloffType < FalloffNames.Length ? FalloffNames[falloffType] : $"Type {falloffType}", FalloffNames, (int)Math.Min(falloffType, int.MaxValue)) is { } type ? (uint)type : (uint?)null) is { } newType)
        {
            // The subject's level kept: the intensity rescaled for the distance to the head (none read: the intensity stays).
            var kept = SubjectHead(session, editor, live.Position) is { } head
                ? LightFixtures.KeepLevel(live.Intensity, live.FalloffType, newType, Vector3.Distance(live.Position, head))
                : live.Intensity;
            Write(lights, live with { FalloffType = newType, Intensity = kept }, LightFields.FalloffType | LightFields.Intensity);
        }
        var falloff = live.FalloffFactor;
        if (Row("Falloff", "How quickly the light fades with distance.", LightFields.FalloffFactor, lights, () => ImGui.DragFloat("##falloff", ref falloff, .01f, 0, 1000, "%.3f")))
            Write(lights, live with { FalloffFactor = falloff }, LightFields.FalloffFactor);
        if ((shown & LightFields.Range) != 0)
        {
            var range = live.Range;
            if (Row("Range", null, LightFields.Range, lights, () => ImGui.DragFloat("##range", ref range, .1f, 0, 999, "%.2f m")))
                Write(lights, live with { Range = range }, LightFields.Range);
        }
        if ((shown & LightFields.SpotLightAngleDegrees) != 0)
        {
            var angle = live.SpotLightAngleDegrees;
            if (Row("Spot angle", "How wide the cone is.", LightFields.SpotLightAngleDegrees, lights, () => ImGui.SliderFloat("##spot-angle", ref angle, 0, 180, "%.1f°")))
                Write(lights, live with { SpotLightAngleDegrees = angle }, LightFields.SpotLightAngleDegrees);
        }
        if ((shown & LightFields.AngularFalloffDegrees) != 0)
        {
            var angular = live.AngularFalloffDegrees;
            if (Row("Edge softness", "How gradually the light's edge fades.", LightFields.AngularFalloffDegrees, lights,
                    () => ImGui.SliderFloat("##angular-falloff", ref angular, 0, 180, "%.1f°")))
                Write(lights, live with { AngularFalloffDegrees = angular }, LightFields.AngularFalloffDegrees);
        }
        if ((shown & LightFields.Scale) != 0)
        {
            var scale = live.Scale;
            if (Row("Size", "Width and height of the lit area, about 1 m each at 1.", LightFields.Scale, lights,
                    () => ImGui.DragFloat2("##scale", ref scale, .01f, LightValues.MinScale, LightValues.MaxScale, "%.2f", ImGuiSliderFlags.AlwaysClamp)))
                Write(lights, live with { Scale = scale }, LightFields.Scale);
        }
        if ((shown & LightFields.FlatLightSkewAngleDegrees) != 0)
        {
            // Brio's and Ktisis's editors both take this field as radians (ImGui's angle slider), whatever its ClientStructs name says.
            var skew = live.FlatLightSkewAngleDegrees;
            if (Row("Skew", "Tilts the light's area along its two sides.",
                    LightFields.FlatLightSkewAngleDegrees, lights, () => SkewSliders(ref skew)))
                Write(lights, live with { FlatLightSkewAngleDegrees = skew }, LightFields.FlatLightSkewAngleDegrees);
        }

        // One reset for every flag: the shadow and advanced ones share the field.
        Flags(lights, LightFlagsShown);
        ImGui.SameLine();
        if (Ui.IconButton("reset-flags", FontAwesomeIcon.UndoAlt, ResetHelp("every switch, including Shadows and Advanced,"), CanReset(LightFields.LightFlags)))
            Reset(lights, LightFields.LightFlags);
    }

    /// <summary>A light made's texture: the picker and Clear, enabled for a spot or flat light, then whether the game has loaded it.</summary>
    private void DrawTexture(PoseSession session, int id, string? gobo, uint shape)
    {
        var lights = session.Lights;
        var takes = GoboPaths.Takes(shape);
        Ui.Label("Texture", "An image the light shines through, like a projector slide. Spot and flat lights only.");
        var (picked, cleared) = gobos.Draw("gobo", gobo, takes, session.GoboSheet, session.GameFileExists);
        if (picked != null)
            problem = heldBy(id) ?? lights.SetGobo(id, picked);
        else if (cleared)
            problem = heldBy(id) ?? lights.ClearGobo(id);
        if (!takes)
        {
            Ui.Hint(GoboPaths.ShapeRefused);
            return;
        }
        if (gobo == null || lights.ReadGobo(id) is not { } read)
            return;
        var name = session.GoboSheet.Name(gobo);
        switch ((LightTextureState)read.State)
        {
            case LightTextureState.Loading:
                Ui.Hint($"{name}: loading…");
                break;
            case LightTextureState.Failed:
                ImGui.TextColored(Theme.Current.Palette.Warning, $"Couldn't load {name}.");
                break;
            case LightTextureState.Loaded:
                Ui.Hint(name);
                break;
            default:
                Ui.Hint($"{name}: not loaded.");
                break;
        }
    }

    private void DrawShadows(LightList lights)
    {
        Flags(lights, ShadowFlagsShown);
        var characterRange = live.CharacterShadowRange;
        if (Row("Shadow range", "How far from the light characters still cast shadows.", LightFields.CharacterShadowRange, lights,
                () => ImGui.DragFloat("##character-shadow-range", ref characterRange, .1f, .001f, 1000, "%.2f")))
            Write(lights, live with { CharacterShadowRange = characterRange }, LightFields.CharacterShadowRange);
        var near = live.ShadowPlaneNear;
        if (Row("Shadow near", "Distance from the light where shadows start.", LightFields.ShadowPlaneNear, lights, () => ImGui.DragFloat("##shadow-near", ref near, .01f, .001f, 1000, "%.3f")))
            Write(lights, live with { ShadowPlaneNear = near }, LightFields.ShadowPlaneNear);
        var far = live.ShadowPlaneFar;
        if (Row("Shadow far", "Distance from the light where shadows stop.", LightFields.ShadowPlaneFar, lights, () => ImGui.DragFloat("##shadow-far", ref far, .01f, .001f, 1000, "%.3f")))
            Write(lights, live with { ShadowPlaneFar = far }, LightFields.ShadowPlaneFar);
    }

    /// <summary>The place and turn (degrees in the world), held while a field is taken; Move to camera for a light made.</summary>
    private void DrawPlace(LightList lights, Pick pick)
    {
        Ui.SectionHeader("Position");
        if (!placeHeld || placeFor != pick)
        {
            placeFor = pick;
            position = live.Position;
            euler = BoneOffset.ToEuler(live.Rotation);
        }
        var taken = false;
        if (Row("Position", null, LightFields.Position, lights, () =>
            {
                var changed = ImGui.DragFloat3("##position", ref position, .01f, 0, 0, "%.3f");
                taken |= ImGui.IsItemActive();
                return changed;
            }))
            WritePlace(lights, pick, live with { Position = position }, LightFields.Position);
        if (Row("Rotation", "Degrees about the world's X, Y and Z. Spot and flat lights shine along their own +Z.", LightFields.Rotation, lights, () =>
            {
                var changed = ImGui.DragFloat3("##rotation", ref euler, .5f, 0, 0, "%.1f°");
                taken |= ImGui.IsItemActive();
                return changed;
            }))
            Write(lights, live with { Rotation = BoneOffset.FromEuler(euler) }, LightFields.Rotation);
        placeHeld = taken;
        if (pick.Id is { } id && Ui.IconTextButton(FontAwesomeIcon.Video, "Move to camera", "Put the light at the camera, facing where the camera looks."))
            problem = heldBy(id) ?? lights.MoveToCamera(id);
    }

    /// <summary>
    /// A light made, by where it stands around an actor's head (<see cref="LightOrbit"/>): the actor (at first the GPose target, else you), then
    /// the angle, height and distance, each keeping the other two and pointing the light at the head; and Keep pointed at actor, which does the
    /// same for the gizmo and the Position fields (<see cref="WritePlace"/>). The head is read as it is now, never followed.
    /// </summary>
    private void DrawAround(PoseSession session, ActorRoster roster, LightView view, LightRead read)
    {
        setups ??= new LightSetupActions(session, roster);
        Ui.SectionHeader("Around an actor");
        var rows = roster.Rows();
        var actor = AroundActor();
        var at = rows.FindIndex(row => row.Id == actor);
        if (at < 0)
        {
            Ui.Hint("No actor to move it around yet.");
            return;
        }
        Ui.Label("Actor", "The actor whose head the light moves around.");
        var aim = Ui.Combo("##light-around-actor", ref at, [.. rows.Select(row => row.Shown)]);
        if (aim)
            aroundIndex = rows[at].Index;
        var tool = GetPlacement(session);
        if (Placing && (tool.LightId != view.Id || tool.ActorIndex != rows[at].Index))
            problem = tool.Cancel();
        DrawPlacement(tool, view, read, rows[at].Index);
        if (tool.Active)
            return;
        if (setups.Head(rows[at].Id, out var why) is not { } head)
        {
            Ui.HintWrapped(why ?? "The actor's head can't be read right now.");
            return;
        }
        var (angle, height, distance) = LightSetupMath.Around(live.Position, head.Head, head.Facing);
        Ui.Label("Angle", "Moves the light around the actor, pointed at their head. 0° is in front of them.");
        var changed = ImGui.SliderFloat("##light-around-angle", ref angle, -180, 180, "%.1f°", ImGuiSliderFlags.AlwaysClamp);
        Ui.Label("Height", "Moves the light over or under the actor, pointed at their head. 0° is level with it.");
        changed |= ImGui.SliderFloat("##light-around-height", ref height, -LightOrbit.MaxHeight, LightOrbit.MaxHeight, "%.1f°", ImGuiSliderFlags.AlwaysClamp);
        Ui.Label("Distance", "Moves the light nearer to the actor's head or farther away, pointed at it.");
        changed |= ImGui.DragFloat("##light-around-distance", ref distance, .01f, LightOrbit.MinDistance, 100, "%.2f m", ImGuiSliderFlags.AlwaysClamp);
        if (changed)
            Write(session.Lights, LightSetupMath.Orbit(live, head.Head, head.Facing, new LightOrbit(angle, height, distance)), LightFields.Position | LightFields.Rotation);
        // Switched on, or another actor picked while it is on: pointed at once.
        aim |= Ui.Checkbox("Keep pointed at actor##light-around-keep", ref keepPointed);
        if (aim && keepPointed)
            Write(session.Lights, LightSetupMath.PointAt(live, head.Head), LightFields.Rotation);
        Ui.Tooltip("Points the light at the actor's head whenever you drag its gizmo or change its position.");
    }

    private static readonly string[] PlacementModes = ["Key", "Highlight", "Rim"];

    private void DrawPlacement(LightPlacementTool tool, LightView view, LightRead read, int actor)
    {
        if (tool.Active)
        {
            if (tool.Bridge)
            {
                Ui.Hint("The test bridge is placing a light.");
                return;
            }
            placementFrame = ImGui.GetFrameCount();
            if (Ui.IconTextButton(FontAwesomeIcon.Times, "Cancel##place-light", "Cancel placement (Escape or right-click)."))
                problem = tool.Cancel();
            Ui.HintWrapped(tool.Build is { IsCompleted: false } ? "Reading the actor…" :
                $"{mode} — Click or drag on this actor. Release to keep. Escape cancels.");
            if (view.Id == tool.LightId && live.LightShape != (uint)LightShapeId.PointLight)
                Ui.HintWrapped($"Wheel while dragging for edge softness ({live.AngularFalloffDegrees:F0}°).");
            return;
        }
        var selected = (int)mode;
        if (Ui.LabeledCombo("Placement", "##place-mode", ref selected, PlacementModes,
                "Key lights the surface directly. Highlight aims a reflection at the camera. Rim lights the outline from behind."))
            mode = (LightPlacementMode)selected;
        Ui.Checkbox("Ignore hair##place-hair", ref ignoreHair);
        Ui.Tooltip("Pick through hair, including transparent parts that can cover the face.");
        var why = tool.Refusal(view, read);
        if (Ui.IconTextButton(FontAwesomeIcon.Lightbulb, "Place on actor##place-light",
                why ?? "Pick a spot on the paused actor. Only this actor counts, even behind props or other actors.", enabled: why == null))
        {
            placementFrame = ImGui.GetFrameCount();
            problem = tool.Begin(view.Id, actor, mode, ignoreHair: ignoreHair);
        }
        if (why != null)
            Ui.HintWrapped(why);
        else if (mode == LightPlacementMode.Highlight && (live.LightFlags & (uint)CsLightFlags.SpecularHighlights) == 0)
            Ui.HintWrapped("Specular highlights are off. Turn them on for reflections.");
        else if (mode == LightPlacementMode.Rim && (live.LightFlags & (uint)CsLightFlags.CharacterShadows) == 0)
            Ui.HintWrapped("Character shadows are off. The rim may shine through the actor.");
    }

    /// <summary>The actor lights are moved around: the one picked while it is there, else the GPose target, else you.</summary>
    private ActorId? AroundActor() => (aroundIndex is { } index ? setups?.Subject(index).Actor : null) ?? setups?.Subject(null).Actor;

    /// <summary>Whether a light moved by the gizmo is pointed at the actor, so the gizmo only moves it: a light made, with Keep pointed at actor on.</summary>
    internal bool KeepsPointed(Pick pick) => keepPointed && pick.Id != null;

    /// <summary>The flags as checkboxes by readable names, beside each other while they fit, else a line each; a click flips that bit alone.</summary>
    private void Flags(LightList lights, CsLightFlags[] flags)
    {
        for (var i = 0; i < flags.Length; i++)
        {
            if (i > 0)
                UiHelpers.SameLineIfFits(UiHelpers.CheckboxWidth(FlagName(flags[i])));
            var bit = (uint)flags[i];
            var on = (live.LightFlags & bit) != 0;
            if (Ui.Checkbox($"{FlagName(flags[i])}##flag-{bit}", ref on))
                Write(lights, live with { LightFlags = on ? live.LightFlags | bit : live.LightFlags & ~bit }, LightFields.LightFlags);
            if (FlagHelp(flags[i]) is { } help)
                Ui.Tooltip(help);
        }
    }

    /// <summary>A labelled row: the widget, then its reset button, enabled while the field differs from what the reset gives. The widget's new value, or null.</summary>
    private T? PickRow<T>(string label, string? help, LightFields field, LightList lights, Func<T?> widget) where T : struct
    {
        Ui.Label(label, help);
        ImGui.SetNextItemWidth(RowWidth());
        var value = widget();
        ImGui.SameLine();
        if (Ui.IconButton($"reset-{field}", FontAwesomeIcon.UndoAlt, ResetHelp(), CanReset(field)))
            Reset(lights, field);
        return value;
    }

    private bool Row(string label, string? help, LightFields field, LightList lights, Func<bool> widget) =>
        PickRow<bool>(label, help, field, lights, () => widget() ? true : null) == true;

    /// <summary>A row's widget width: what is left beside its reset button.</summary>
    private static float RowWidth() =>
        MathF.Max(40 * Theme.Current.Metrics.Scale, ImGui.GetContentRegionAvail().X - ImGui.GetFrameHeight() - ImGui.GetStyle().ItemSpacing.X);

    // The colour temperature while its slider is held: read back from the colour it would fight the drag.
    private Pick? kelvinFor;
    private float kelvinHeld;

    /// <summary>
    /// The colour temperature (<see cref="LightKelvin"/>, 1900 to 10000 K): the colour's hue set to the temperature, its luminance kept. It shows
    /// the temperature nearest the colour's hue; the Colour row's reset resets it too.
    /// </summary>
    private void DrawKelvin(LightList lights)
    {
        Ui.Label("Colour temperature", "Warm (low) to cool (high). Keeps the light as bright.");
        ImGui.SetNextItemWidth(RowWidth());
        var kelvin = kelvinFor == editing ? kelvinHeld : LightKelvin.Of(live.Color) ?? 6600f;
        if (ImGui.SliderFloat("##kelvin", ref kelvin, LightKelvin.Min, LightKelvin.Max, "%.0f K"))
            Write(lights, live with { Color = LightKelvin.Retint(live.Color, kelvin) }, LightFields.Color);
        kelvinFor = ImGui.IsItemActive() ? editing : null;
        kelvinHeld = kelvin;
    }

    /// <summary>
    /// The head whose level the Falloff type row keeps: the posed actor's, else the tracked actor's nearest the light; null when none reads.
    /// </summary>
    private static Vector3? SubjectHead(PoseSession session, PoseEditor? editor, Vector3 light)
    {
        if (session.Bones is not { } bones)
            return null;
        if (editor?.Actor is { } posed && bones.Bone(new ActorId(posed.ObjectIndex, posed.Address), LightSetupActions.HeadBone) is { } head
            && CameraMaths.Finite(head.Position))
            return head.Position;
        Vector3? nearest = null;
        foreach (var actor in session.Tracker.Actors)
            if (bones.Bone(new ActorId(actor.ObjectIndex, actor.Address), LightSetupActions.HeadBone) is { } other && CameraMaths.Finite(other.Position)
                && (nearest is not { } best || Vector3.Distance(light, other.Position) < Vector3.Distance(light, best)))
                nearest = other.Position;
        return nearest;
    }

    /// <summary>The reset button's tooltip: the field (or <paramref name="what"/>) back to GPose's value for a camera light, else a new light's of its shape.</summary>
    private string ResetHelp(string what = "") => editing.Camera != null
        ? $"Reset {what}{(what.Length == 0 ? string.Empty : " ")}to GPose's value."
        : LightDefaults.Resettable(live.LightShape) == LightFields.None ? "Nothing to reset."
        : $"Reset {what}{(what.Length == 0 ? string.Empty : " ")}to a new {ShapeName(live.LightShape).ToLowerInvariant()} light's value.";

    /// <summary>A light made: the field has a new value for its shape and differs from it. A camera light: the field was changed here.</summary>
    private bool CanReset(LightFields field)
    {
        if (editing.Camera != null)
            return (touched & field) != 0;
        return (LightDefaults.Resettable(live.LightShape) & field) != 0 && LightDefaults.For(live.LightShape) is { } defaults && live.With(defaults, field) != live;
    }

    private void Reset(LightList lights, LightFields field) =>
        problem = editing.Id is { } id ? heldBy(id) ?? lights.Reset(id, field) : lights.RestoreCamera(editing.Camera!.Value, field);

    /// <summary>
    /// The overlay gizmo's place and turn, or the Position fields', written to the light; a refusal shows as the editor's problem. A move alone
    /// also points the light at the actor's head with Keep pointed at actor on (<see cref="KeepsPointed"/>), while the head reads.
    /// </summary>
    internal void WritePlace(LightList lights, Pick pick, LightValues values, LightFields fields)
    {
        if (fields == LightFields.Position && KeepsPointed(pick) && AroundActor() is { } actor && setups!.Head(actor, out _) is { } head)
            (values, fields) = (LightSetupMath.PointAt(values, head.Head), LightFields.Position | LightFields.Rotation);
        problem = pick.Id is { } id ? heldBy(id) ?? lights.Set(id, values, fields) : lights.SetCamera(pick.Camera!.Value, values, fields);
    }

    /// <summary>One field written: to a light made, or to the camera light (which keeps its values as found first).</summary>
    private void Write(LightList lights, LightValues values, LightFields field) =>
        problem = editing.Id is { } id ? heldBy(id) ?? lights.Set(id, values, field) : lights.SetCamera(editing.Camera!.Value, values, field);

    /// <summary>A combo of the names; the index picked, or null.</summary>
    private int? Choice(string id, string preview, string[] names, int current)
    {
        if (!ImGui.BeginCombo(id, preview))
            return null;
        closeOnEscape();
        int? pick = null;
        for (var i = 0; i < names.Length; i++)
            if (ImGui.Selectable($"{names[i]}##{i}", i == current) && i != current)
                pick = i;
        ImGui.EndCombo();
        return pick;
    }

    /// <summary>The skew's two angles side by side, as Brio's and Ktisis's angle sliders (-90 to 90 degrees, kept in radians).</summary>
    private static bool SkewSliders(ref Vector2 skew)
    {
        var spacing = ImGui.GetStyle().ItemInnerSpacing.X;
        var width = (ImGui.CalcItemWidth() - spacing) / 2;
        ImGui.SetNextItemWidth(width);
        var changed = ImGui.SliderAngle("##skew-x", ref skew.X, -90, 90);
        ImGui.SameLine(0, spacing);
        ImGui.SetNextItemWidth(width);
        changed |= ImGui.SliderAngle("##skew-y", ref skew.Y, -90, 90);
        return changed;
    }

    internal static string ShapeName(uint shape) => shape switch
    {
        (uint)LightShapeId.WorldLight => "World",
        (uint)LightShapeId.PointLight => "Point",
        (uint)LightShapeId.SpotLight => "Spot",
        (uint)LightShapeId.FlatLight => "Flat",
        _ => Enum.IsDefined((LightShapeId)shape) ? ((LightShapeId)shape).ToString() : $"Shape {shape}",
    };

    /// <summary>A flag's checkbox text. Only the shown text: the enum and its bits are the game's.</summary>
    private static string FlagName(CsLightFlags flag) => flag switch
    {
        CsLightFlags.SpecularHighlights => "Reflections",
        CsLightFlags.DynamicShadows => "Dynamic shadows",
        CsLightFlags.CharacterShadows => "Character shadows",
        CsLightFlags.ObjectShadows => "Object shadows",
        CsLightFlags.TimeAdjusted => "Time adjusted",
        CsLightFlags.SSAO_Omnishadows => "SSAO omni-shadows",
        _ => flag.ToString(),
    };

    private static string? FlagHelp(CsLightFlags flag) => flag switch
    {
        CsLightFlags.SpecularHighlights => "Shiny highlights on surfaces the light hits.",
        CsLightFlags.DynamicShadows => "Shadows that follow moving things.",
        _ => null,
    };
}
