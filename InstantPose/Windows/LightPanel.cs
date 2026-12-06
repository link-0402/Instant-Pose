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
/// The Lights tab (P6.5b): the lights Instant Pose made and GPose's camera lights in one list, the picked one's editor below, as the Props tab
/// lays out its props. The list is Ktisis's named light list (<c>Scene/Modules/Lights/LightModule.cs</c>, GPL-3.0): "Light N" for each light
/// made, made by shape at the camera with Brio's values (<see cref="LightDefaults"/>), turned off and on by its visibility, cloned and deleted
/// from its row; "Camera light 1" to 3 for each slot that holds a light Instant Pose can follow, cloned from its row (it has no on and off
/// here). The editor is Ktisis's light window (<c>Interface/Windows/Editors/LightWindow.cs</c>, GPL-3.0) with Brio's light editor's fields and
/// ranges (<c>UI/Controls/Editors/LightEditor.cs</c>, GPL-3.0): every <c>Render.Light</c> field by ClientStructs' names, grouped Light and
/// Shadows, the flags as checkboxes by their names, the colour as plain HDR (Ktisis's, not Brio's <c>sqrt(colour / 6)</c>), only the fields
/// the shape uses (<see cref="LightDefaults.Shown"/>), then the place and turn (degrees) with Move to camera (Brio's
/// <c>LightLifetimeCapability.MoveToCamera</c>). Every value is the game's, read each frame; a change writes that one field through
/// <see cref="LightList"/>, once per frame it changes, as the World tab's sections do. Each row's reset puts the field back to a new light's
/// value for its shape, or for a camera light back as GPose had it. Lights made go when GPose ends; the camera lights go back as found.
/// Import world light (P6.6a, Ktisis's copy and hide, <c>Scene/Modules/Lights/LightModule.cs</c> <c>AddFromOverworld</c>, GPL-3.0, here from a
/// list rather than its overlay markers): the zone's lights as a walk found them, on the button only, nearest the camera first, at most
/// <see cref="LightList.WorldListCap"/>; an import makes "World light N", marked in the list, and hides the original until the copy goes; each
/// row's eye turns that world light off without a copy, and back on (<see cref="LightList.SetWorldOn"/>).
/// The overlay (P6.6b, <see cref="PosingOverlay"/>) shows the lights while this tab does: a click on a light's shape picks it here, a click on a
/// world light's marker imports it as the Import button does, and its gizmo writes the place and turn as the Place fields do.
/// Presets (P6.7, <see cref="LightPresetActions"/>): the picked light saved by name into <c>LightPresets.json</c>, its place relative to the
/// GPose target (else your GPose character), and loaded as a new light at the same place relative to the anchor now; rename and delete.
/// A light made can be attached to the Pose tab's actor's selected bone (P9.5, <see cref="BoneLinkRow"/>) and follows it. A spot or flat light
/// made takes a texture from Ktisis's list (P9.7, <see cref="GoboPicker"/>), shown loading or failed as the game reports it.
/// </summary>
internal sealed class LightPanel(ITextureProvider textures, Action closeOnEscape, ShortcutKeys keys)
{
    private readonly GoboPicker gobos = new(textures, closeOnEscape);

    // The world lights selected in the import list, by address.
    private readonly RowPicks<nint> worldPicks = new();

    private static readonly uint[] Shapes = [(uint)LightShapeId.PointLight, (uint)LightShapeId.SpotLight, (uint)LightShapeId.FlatLight, (uint)LightShapeId.WorldLight];
    private static readonly string[] FalloffNames = ["Linear", "Quadratic", "Cubic"];
    private static readonly CsLightFlags[] LightFlagsShown = [CsLightFlags.SpecularHighlights, CsLightFlags.TimeAdjusted];
    private static readonly CsLightFlags[] ShadowFlagsShown = [CsLightFlags.DynamicShadows, CsLightFlags.CharacterShadows, CsLightFlags.ObjectShadows, CsLightFlags.SSAO_Omnishadows];

    /// <summary>A light in the list: one made (its id) or a camera light (its slot, 0 to 2).</summary>
    internal readonly record struct Pick(int? Id, int? Camera);

    // The picked light, Delete all waiting for its Yes, and the last action's problem.
    private Pick? picked;
    private bool confirmDeleteAll;
    private string? problem;

    // The place fields: the light's values while none is taken, held while one is (a turn read back as degrees would fight the drag).
    private Pick? placeFor;
    private bool placeHeld;
    private Vector3 position, euler;

    // The light the editor draws this frame: what it is, its values as the game holds them, and its camera baseline's changed fields.
    private Pick editing;
    private LightValues live;
    private LightFields touched;

    // The presets: the name typed for Save, the one being renamed and its new name, the one asked about before a delete.
    private string presetName = string.Empty;
    private string? presetRenaming;
    private string presetRenameText = string.Empty;
    private string? presetDeleting;
    private LightPresetActions? presets;

    /// <summary>The picked light (the overlay's click sets it); the tab moves it to another light when this one is gone.</summary>
    public Pick? Picked
    {
        get => picked;
        set => picked = value;
    }

    /// <param name="editor">The Pose tab, whose actor and primary bone a light attaches to (<see cref="BoneLinkRow"/>).</param>
    public void Draw(PoseSession session, ActorRoster? roster, PoseEditor? editor = null)
    {
        if (!session.GPose.IsGPosing)
        {
            Ui.EmptyState(FontAwesomeIcon.Lightbulb, "Not in GPose", "Lights need GPose. The lights made here go when GPose ends; the camera lights go back as found.");
            return;
        }
        var lights = session.Lights;
        var views = lights.Views;
        var cameras = lights.CameraViews.Where(view => view.Address != 0).ToArray();

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Add");
        foreach (var shape in Shapes)
        {
            ImGui.SameLine();
            if (Ui.IconTextButton(FontAwesomeIcon.Plus, $"{ShapeName(shape)}##light-add-{shape}", $"Makes a {ShapeName(shape).ToLowerInvariant()} light at the camera, looking where it looks."))
            {
                var (made, why) = lights.Add(shape);
                problem = why;
                if (made != null)
                    picked = new Pick(made.Id, null);
            }
        }
        ImGui.SameLine();
        confirmDeleteAll &= views.Count > 0;
        if (confirmDeleteAll)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Theme.Current.Palette.Warning, views.Count == 1 ? "Delete the light?" : $"Delete all {views.Count} lights?");
            ImGui.SameLine();
            if (ImGui.Button("Yes##lights-delete-all"))
            {
                lights.DeleteAll();
                confirmDeleteAll = false;
                problem = null;
            }
            ImGui.SameLine();
            if (ImGui.Button("No##lights-keep-all"))
                confirmDeleteAll = false;
        }
        else
        {
            if (Ui.DangerButton("Delete all lights", views.Count > 0))
                confirmDeleteAll = true;
            Ui.Tooltip("Deletes every light Instant Pose made, after a Yes. The camera lights stay.");
        }
        Ui.HintWrapped("Lights made here go when GPose ends. The camera lights are GPose's own; what you change on them goes back as GPose had it.");
        if (problem != null)
            Ui.Banner("lights-problem", Severity.Warning, problem);
        if (session.LightGame.VirtualTable == 0)
            Ui.HintWrapped("The camera lights show here once a light has been made or the world lights found: Instant Pose learns what a light looks like from those.");
        // The pick before the import and presets headers, so Save offers the light picked now.
        if (views.Count == 0 && cameras.Length == 0)
            picked = null;
        else if (picked is not { } pick || !(pick.Id is { } id ? views.Any(view => view.Id == id) : cameras.Any(view => view.Index == pick.Camera)))
            picked = views.Count > 0 ? new Pick(views[^1].Id, null) : new Pick(null, cameras[0].Index);
        DrawImport(lights);
        if (roster != null)
            DrawPresets(session, presets ??= new LightPresetActions(session, new CameraPresetActions(session, roster)));

        if (picked == null)
        {
            Ui.Hint("No lights yet.");
            return;
        }
        DrawList(lights, views, cameras);
        if (picked is { } now)
            DrawEditor(session, now, editor);
    }

    /// <summary>A row per light: its name (a click picks it), on and off for one made, clone, delete for one made.</summary>
    private void DrawList(LightList lights, IReadOnlyList<LightView> views, CameraLightView[] cameras)
    {
        if (!ImGui.BeginTable("light-list", 2, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit))
            return;
        ImGui.TableSetupColumn("Light", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Actions", ImGuiTableColumnFlags.WidthFixed);
        foreach (var view in views)
        {
            ImGui.PushID(view.Id);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            var imported = view.Imported ? view.Import != null ? " (imported)" : " (imported, original let go)" : string.Empty;
            if (ImGui.Selectable($"{view.Label}{imported}{(view.Hidden ? " (off)" : string.Empty)}##light-row", picked == new Pick(view.Id, null)))
                picked = new Pick(view.Id, null);
            Ui.Tooltip(!view.Imported ? "Click to edit it."
                : view.Import != null ? "A copy of a world light, which stays hidden while this copy lives; deleting it shows the original again. Click to edit it."
                : "A copy of a world light Instant Pose no longer follows (that light went or moved), so nothing here shows it again. Click to edit it.");
            ImGui.TableNextColumn();
            if (Ui.IconButton("visible", view.Hidden ? FontAwesomeIcon.EyeSlash : FontAwesomeIcon.Eye, view.Hidden ? "Off. Click to turn it on." : "On. Click to turn it off; its values stay."))
                problem = lights.SetVisible(view.Id, view.Hidden);
            ImGui.SameLine();
            if (Ui.IconButton("clone", FontAwesomeIcon.Clone, "Clone: a new light with every value of this one, at its place and turn, turned on."))
                Made(lights.Clone(view.Id));
            ImGui.SameLine();
            if (Ui.IconButton("delete", FontAwesomeIcon.Trash, view.Import != null ? "Delete it; the world light it copies shows again." : "Delete it.", danger: true))
                problem = lights.Delete(view.Id);
            ImGui.PopID();
        }
        foreach (var view in cameras)
        {
            ImGui.PushID($"camera-{view.Index}");
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            if (ImGui.Selectable($"{view.Label}{(view.Touched != LightFields.None ? " (changed)" : string.Empty)}##light-row", picked == new Pick(null, view.Index)))
                picked = new Pick(null, view.Index);
            Ui.Tooltip("GPose's own camera light. Click to edit it; what you change goes back when GPose ends.");
            ImGui.TableNextColumn();
            if (Ui.IconButton("clone", FontAwesomeIcon.Clone, "Clone: a new light with every value of this camera light, at its place and turn."))
                Made(lights.CloneCamera(view.Index));
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    /// <summary>A light made here or by the overlay (cloned or imported): picked, or the problem shown.</summary>
    internal void Made((LightView? Light, string? Problem) result)
    {
        problem = result.Problem;
        if (result.Light != null)
            picked = new Pick(result.Light.Id, null);
    }

    /// <summary>
    /// The presets (P6.7), as the Camera tab's: a name and Save (the picked light, every value, its place relative to the GPose target, else your
    /// GPose character; replacing a preset of that name), then a row per preset with Load (a new light at the same place relative to the
    /// anchor now, picked), Rename and Delete (after a Yes). The file's problem, and a test's unsaved changes, show above.
    /// </summary>
    private void DrawPresets(PoseSession session, LightPresetActions actions)
    {
        var store = session.LightPresets;
        if (!ImGui.CollapsingHeader($"Presets ({store.Presets.Count})###light-presets"))
            return;
        if (store.Unsaved)
            Ui.Hint("A test's changes, not saved.");
        if (store.Problem is { } stored)
            Ui.Banner("light-preset-store", Severity.Warning, stored);
        var lights = session.Lights;
        var source = picked is { } pick ? pick.Id is { } id ? lights.Find(id)?.Label : LightList.CameraLabel(pick.Camera!.Value) : null;
        var buttonWidth = 90 * Theme.Current.Metrics.Scale;
        ImGui.SetNextItemWidth(MathF.Max(80 * Theme.Current.Metrics.Scale, ImGui.GetContentRegionAvail().X - buttonWidth - ImGui.GetStyle().ItemSpacing.X));
        var enter = ImGui.InputTextWithHint("##light-preset-name", "Preset name", ref presetName, LightPresetStore.MaxName, ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.SameLine();
        var refusal = source == null ? "Pick a light to save first." : LightPresetStore.NameProblem(presetName);
        var replaces = refusal == null && store.Find(presetName) != null;
        if (Ui.IconTextButton(FontAwesomeIcon.Save, replaces ? "Replace##light-preset-save" : "Save##light-preset-save",
                refusal ?? $"Saves {source} as {presetName.Trim()}{(replaces ? ", replacing the preset of that name" : "")}: every value, its place relative to the GPose target (else your GPose character), its turn as it is.",
                enabled: refusal == null) || enter && refusal == null)
            problem = picked is { } chosen ? actions.Save(presetName, chosen.Id, chosen.Camera).Problem : null;
        var records = store.Presets;
        if (records.Count == 0)
        {
            Ui.Hint("No light presets yet.");
            return;
        }
        if (presetDeleting is { } doomed && store.Find(doomed) != null)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Theme.Current.Palette.Warning, $"Delete the light preset {doomed}?");
            ImGui.SameLine();
            if (ImGui.Button("Yes##light-preset-delete"))
            {
                problem = store.Delete(doomed);
                presetDeleting = null;
            }
            ImGui.SameLine();
            if (ImGui.Button("No##light-preset-keep"))
                presetDeleting = null;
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
                CameraAnchor.You => "Placed relative to your GPose character.",
                _ => "Placed in the world as it was saved.",
            });
            ImGui.TableNextColumn();
            if (Ui.IconButton("load", FontAwesomeIcon.FolderOpen, "Load it as a new light, placed relative to the GPose target (else your GPose character) as it was to its own."))
            {
                var (made, why, _) = actions.Load(record.Name);
                Made((made, why));
            }
            ImGui.SameLine();
            if (Ui.IconButton("rename", FontAwesomeIcon.Pen, "Rename it."))
            {
                presetRenaming = record.Name;
                presetRenameText = record.Name;
                ImGui.OpenPopup("rename-light-preset");
            }
            if (presetRenaming == record.Name && ImGui.BeginPopup("rename-light-preset"))
            {
                if (ImGui.IsWindowAppearing())
                    ImGui.SetKeyboardFocusHere();
                ImGui.SetNextItemWidth(200 * Theme.Current.Metrics.Scale);
                var done = ImGui.InputTextWithHint("##rename-light-preset-text", record.Name, ref presetRenameText, LightPresetStore.MaxName, ImGuiInputTextFlags.EnterReturnsTrue);
                if (ImGui.Button("Rename##rename-light-preset-apply") || done)
                {
                    problem = store.Rename(record.Name, presetRenameText);
                    ImGui.CloseCurrentPopup();
                }
                ImGui.EndPopup();
            }
            ImGui.SameLine();
            if (Ui.IconButton("delete", FontAwesomeIcon.Trash, "Delete it, after a Yes.", danger: true))
                presetDeleting = record.Name;
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    /// <summary>The world lights the last walk found (the button walks), nearest first, each with its distance, state, an off and on switch and an Import button.</summary>
    private void DrawImport(LightList lights)
    {
        if (!ImGui.CollapsingHeader("Import world light##light-import"))
            return;
        // The last walk is the list's: the exit and a zone change drop it, so the list shows only after a walk in this GPose session.
        var walked = lights.LastWalk != null;
        if (Ui.IconTextButton(FontAwesomeIcon.Sync, walked ? "Refresh##light-walk" : "Find world lights##light-walk",
                "Looks through the zone's objects for its lights, nearest the camera first."))
        {
            problem = lights.WalkWorld().Problem;
            walked = lights.LastWalk != null;
        }
        Ui.HintWrapped("Import copies a light of the zone into a new light you can edit and hides the original while the copy lives. Deleting the copy or leaving GPose shows the original again. The eye turns a light of the zone off without a copy; leaving GPose turns it back on. Click a row to select it, Ctrl+click to add or remove one, Shift+click for a run. The lights found within 30 m of the camera show as triangles on the screen: click one to import it.");
        if (!walked)
            return;
        var found = lights.WorldLights;
        if (found.Count == 0)
        {
            Ui.Hint("No world lights found.");
            return;
        }
        Ui.Hint(found.Count > LightList.WorldListCap ? $"{found.Count} found; the nearest {LightList.WorldListCap} shown." : $"{found.Count} found.");
        var shown = found.Take(LightList.WorldListCap).Select(view => view.Address).ToArray();
        worldPicks.Prune(shown.Contains);
        DrawWorldSwitches(lights, found);
        if (!ImGui.BeginTable("world-light-list", 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.ScrollY,
                new Vector2(0, MathF.Min(found.Count, 8) * ImGui.GetFrameHeightWithSpacing() + ImGui.GetFrameHeight())))
            return;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Light", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Distance", ImGuiTableColumnFlags.WidthFixed);
        ImGui.TableSetupColumn("State", ImGuiTableColumnFlags.WidthFixed);
        ImGui.TableSetupColumn("##switch", ImGuiTableColumnFlags.WidthFixed);
        ImGui.TableSetupColumn("##import", ImGuiTableColumnFlags.WidthFixed);
        ImGui.TableHeadersRow();
        foreach (var view in found.Take(LightList.WorldListCap))
        {
            ImGui.PushID($"world-{view.Address:X}");
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            if (ImGui.Selectable($"{ShapeName(view.Values.LightShape)} light##world-row", worldPicks.Contains(view.Address),
                    ImGuiSelectableFlags.SpanAllColumns | ImGuiSelectableFlags.AllowItemOverlap, new Vector2(0, ImGui.GetFrameHeight())))
                worldPicks.Click(view.Address, keys.Ctrl, keys.Shift, shown);
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(view.Distance is { } distance ? $"{distance:0.0} m" : "?");
            ImGui.TableNextColumn();
            var copy = lights.ImportedBy(view.Address);
            var off = lights.WorldOff.ContainsKey(view.Address);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(copy != null ? $"hidden, as {copy.Label}" : off ? "off here" : view.Visible ? "on" : "off");
            ImGui.TableNextColumn();
            if (Ui.IconButton("switch", off || !view.Visible ? FontAwesomeIcon.EyeSlash : FontAwesomeIcon.Eye,
                    copy != null ? $"Hidden while its copy, {copy.Label}, lives."
                    : off ? "Off here. Click to turn it back on."
                    : view.Visible ? "On. Click to turn it off; leaving GPose turns it back on."
                    : "Off in the zone itself; Instant Pose leaves it.",
                    copy == null && (off || view.Visible)))
                problem = lights.SetWorldOn(view.Address, off);
            ImGui.TableNextColumn();
            if (Ui.IconButton("import", FontAwesomeIcon.FileImport, copy != null ? $"Imported already, as {copy.Label}." : "Import: a new light with every value of this one, which is hidden while the copy lives.",
                    copy == null))
                Made(lights.Import(view.Address));
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    /// <summary>The selected rows' off and on, then every world light's: one fresh walk each (<see cref="LightList.SetWorldOnMany"/>).</summary>
    private void DrawWorldSwitches(LightList lights, IReadOnlyList<WorldLightView> found)
    {
        var picks = worldPicks.Picked;
        var pickedOn = picks.Count(address => !lights.WorldOff.ContainsKey(address) && lights.ImportedBy(address) == null
            && found.Any(view => view.Address == address && view.Visible));
        var pickedOff = picks.Count(lights.WorldOff.ContainsKey);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(picks.Count == 0 ? "Selected: none" : $"Selected: {picks.Count}");
        ImGui.SameLine();
        if (Ui.IconTextButton(FontAwesomeIcon.EyeSlash, $"Off ({pickedOn})##world-picked-off", "Turns the selected lights off, those that are on.", enabled: pickedOn > 0))
            problem = lights.SetWorldOnMany(picks, false).Problem;
        ImGui.SameLine();
        if (Ui.IconTextButton(FontAwesomeIcon.Eye, $"On ({pickedOff})##world-picked-on", "Turns the selected lights back on, those turned off here.", enabled: pickedOff > 0))
            problem = lights.SetWorldOnMany(picks, true).Problem;
        ImGui.SameLine();
        ImGui.TextDisabled("|");
        ImGui.SameLine();
        var anyOn = found.Any(view => view.Visible && !lights.WorldOff.ContainsKey(view.Address) && lights.ImportedBy(view.Address) == null);
        if (Ui.IconTextButton(FontAwesomeIcon.EyeSlash, "All off##world-all-off", "Turns every light of the zone a fresh walk finds off, those that are on. Leaving GPose turns them back on.", enabled: anyOn))
            problem = lights.SetWorldOnMany(null, false).Problem;
        ImGui.SameLine();
        if (Ui.IconTextButton(FontAwesomeIcon.Eye, $"All on ({lights.WorldOff.Count})##world-all-on", "Turns every light turned off here back on.", enabled: lights.WorldOff.Count > 0))
            problem = lights.SetWorldOnMany(null, true).Problem;
    }

    /// <summary>The picked light's fields: Light, Shadows, then its place and turn, and for a light made its bone link.</summary>
    private void DrawEditor(PoseSession session, Pick pick, PoseEditor? editor)
    {
        var lights = session.Lights;
        var view = pick.Id is { } id ? lights.Find(id) : null;
        var camera = pick.Camera is { } index ? lights.CameraViews[index] : null;
        var read = pick.Id is { } light ? lights.Read(light) : lights.ReadCamera(pick.Camera!.Value);
        ImGui.Spacing();
        var label = view?.Label ?? camera?.Label ?? string.Empty;
        if (read is not { } now)
        {
            Ui.SectionHeader(label);
            Ui.Hint("The game no longer holds this light.");
            return;
        }
        editing = pick;
        live = now.Values;
        touched = camera?.Touched ?? LightFields.None;
        var shape = live.LightShape;
        Ui.SectionHeader(label, $"{ShapeName(shape)} light{(view?.Hidden == true ? ", off" : now.Visible ? string.Empty : ", not drawn")}");
        if (camera != null)
        {
            if (Ui.IconTextButton(FontAwesomeIcon.Undo, "Put it all back", "Puts every value changed here back as GPose had it.", enabled: touched != LightFields.None))
                problem = lights.RestoreCamera(camera.Index, LightFields.All);
            Ui.HintWrapped("GPose's own camera light: turn it off in GPose's menu. Changes here go back when GPose ends, or with the resets.");
        }
        ImGui.PushID(pick.Id is { } key ? $"light-{key}" : $"camera-light-{pick.Camera}");
        DrawLight(lights, shape);
        // A camera light is GPose's own: only a light made here takes a texture.
        if (pick.Id is { } own)
            DrawTexture(session, own, view?.Gobo, shape);
        DrawShadows(lights);
        DrawPlace(lights, pick);
        // A camera light is GPose's own: only a light made here goes on a bone.
        if (pick.Id is { } made && BoneLinkRow.Draw(session, editor, BoneLinkTarget.Light(made)) is { } linkProblem)
            problem = linkProblem;
        ImGui.PopID();
    }

    private void DrawLight(LightList lights, uint shape)
    {
        var shown = LightDefaults.Shown(shape);
        Ui.SectionHeader("Light");
        Flags(lights, LightFlagsShown);
        ImGui.SameLine();
        if (Ui.IconButton("reset-flags", FontAwesomeIcon.Undo, ResetHelp("flags, the shadow ones too"), CanReset(LightFields.LightFlags)))
            Reset(lights, LightFields.LightFlags);

        if (PickRow("Shape", "LightShape. The light's shape: point (all round), spot (a cone), flat (an area) or world (one direction, like the sun).", LightFields.LightShape,
                lights, () => Choice("##shape", ShapeName(shape) + (LightDefaults.Spawnable(shape) ? string.Empty : $" ({shape})"), Shapes.Select(ShapeName).ToArray(),
                    Array.IndexOf(Shapes, shape)) is { } index ? Shapes[index] : (uint?)null) is { } newShape)
            Write(lights, live with { LightShape = newShape }, LightFields.LightShape);

        var color = live.Color;
        if (Row("Colour", "Color. The light's colour, plain HDR: a channel can go above 1 (a new light's is 20). Ctrl+click a box to type it.", LightFields.Color, lights,
                () => ImGui.ColorEdit3("##color", ref color, ImGuiColorEditFlags.Float | ImGuiColorEditFlags.Hdr)))
            Write(lights, live with { Color = color }, LightFields.Color);
        var intensity = live.Intensity;
        if (Row("Intensity", "Intensity. How bright the light is.", LightFields.Intensity, lights, () => ImGui.DragFloat("##intensity", ref intensity, .01f, 0, 100, "%.3f")))
            Write(lights, live with { Intensity = intensity }, LightFields.Intensity);

        var falloffType = live.FalloffType;
        if (PickRow("Falloff type", "FalloffType. How the light fades with distance.", LightFields.FalloffType, lights,
                () => Choice("##falloff-type", falloffType < FalloffNames.Length ? FalloffNames[falloffType] : $"Type {falloffType}", FalloffNames, (int)Math.Min(falloffType, int.MaxValue)) is { } type ? (uint)type : (uint?)null) is { } newType)
            Write(lights, live with { FalloffType = newType }, LightFields.FalloffType);
        var falloff = live.FalloffFactor;
        if (Row("Falloff", "FalloffFactor. How strongly the light fades with distance.", LightFields.FalloffFactor, lights, () => ImGui.DragFloat("##falloff", ref falloff, .01f, 0, 1000, "%.3f")))
            Write(lights, live with { FalloffFactor = falloff }, LightFields.FalloffFactor);
        if ((shown & LightFields.Range) != 0)
        {
            var range = live.Range;
            if (Row("Range", "Range. How far the light reaches, in metres.", LightFields.Range, lights, () => ImGui.DragFloat("##range", ref range, .1f, 0, 999, "%.2f")))
                Write(lights, live with { Range = range }, LightFields.Range);
        }
        if ((shown & LightFields.SpotLightAngleDegrees) != 0)
        {
            var angle = live.SpotLightAngleDegrees;
            if (Row("Spot angle", "SpotLightAngleDegrees. The spot's cone, in degrees.", LightFields.SpotLightAngleDegrees, lights, () => ImGui.SliderFloat("##spot-angle", ref angle, 0, 180, "%.1f°")))
                Write(lights, live with { SpotLightAngleDegrees = angle }, LightFields.SpotLightAngleDegrees);
        }
        if ((shown & LightFields.AngularFalloffDegrees) != 0)
        {
            var angular = live.AngularFalloffDegrees;
            if (Row("Spot falloff", "AngularFalloffDegrees. How softly the spot's edge fades, in degrees.", LightFields.AngularFalloffDegrees, lights,
                    () => ImGui.SliderFloat("##angular-falloff", ref angular, 0, 180, "%.1f°")))
                Write(lights, live with { AngularFalloffDegrees = angular }, LightFields.AngularFalloffDegrees);
        }
        if ((shown & LightFields.FlatLightSkewAngleDegrees) != 0)
        {
            // Brio's and Ktisis's editors both take this field as radians (ImGui's angle slider), whatever its ClientStructs name says.
            var skew = live.FlatLightSkewAngleDegrees;
            if (Row("Skew", "FlatLightSkewAngleDegrees. Tilts the flat light's area about its two sides, shown in degrees (stored as Brio and Ktisis store it).",
                    LightFields.FlatLightSkewAngleDegrees, lights, () => SkewSliders(ref skew)))
                Write(lights, live with { FlatLightSkewAngleDegrees = skew }, LightFields.FlatLightSkewAngleDegrees);
        }
    }

    /// <summary>A light made's texture: the picker and Clear, enabled for a spot or flat light, then whether the game has loaded it.</summary>
    private void DrawTexture(PoseSession session, int id, string? gobo, uint shape)
    {
        var lights = session.Lights;
        var takes = GoboPaths.Takes(shape);
        Ui.Label("Texture", "A texture the light shines through, like a slide in a projector (Ktisis's gobos, from housing items). Spot and flat lights only.");
        var (picked, cleared) = gobos.Draw("gobo", gobo, takes, session.GoboSheet, session.GameFileExists);
        if (picked != null)
            problem = lights.SetGobo(id, picked);
        else if (cleared)
            problem = lights.ClearGobo(id);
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
                Ui.Hint($"{name}: loading.");
                break;
            case LightTextureState.Failed:
                ImGui.TextColored(Theme.Current.Palette.Warning, $"{name}: the game couldn't load it.");
                break;
            case LightTextureState.Loaded:
                Ui.Hint(name);
                break;
            default:
                Ui.Hint($"{name} (state {read.State}).");
                break;
        }
    }

    private void DrawShadows(LightList lights)
    {
        Ui.SectionHeader("Shadows");
        Flags(lights, ShadowFlagsShown);
        var characterRange = live.CharacterShadowRange;
        if (Row("Shadow range", "CharacterShadowRange. How far from the light characters cast shadows.", LightFields.CharacterShadowRange, lights,
                () => ImGui.DragFloat("##character-shadow-range", ref characterRange, .1f, .001f, 1000, "%.2f")))
            Write(lights, live with { CharacterShadowRange = characterRange }, LightFields.CharacterShadowRange);
        var near = live.ShadowPlaneNear;
        if (Row("Shadow near", "ShadowPlaneNear. Where the light's shadows begin.", LightFields.ShadowPlaneNear, lights, () => ImGui.DragFloat("##shadow-near", ref near, .01f, .001f, 1000, "%.3f")))
            Write(lights, live with { ShadowPlaneNear = near }, LightFields.ShadowPlaneNear);
        var far = live.ShadowPlaneFar;
        if (Row("Shadow far", "ShadowPlaneFar. Where the light's shadows end.", LightFields.ShadowPlaneFar, lights, () => ImGui.DragFloat("##shadow-far", ref far, .01f, .001f, 1000, "%.3f")))
            Write(lights, live with { ShadowPlaneFar = far }, LightFields.ShadowPlaneFar);
    }

    /// <summary>The place and turn (degrees in the world), held while a field is taken; Move to camera for a light made.</summary>
    private void DrawPlace(LightList lights, Pick pick)
    {
        Ui.SectionHeader("Place");
        if (!placeHeld || placeFor != pick)
        {
            placeFor = pick;
            position = live.Position;
            euler = BoneOffset.ToEuler(live.Rotation);
        }
        var taken = false;
        if (Row("Position", "Position (the scene light's). Where the light is in the world.", LightFields.Position, lights, () =>
            {
                var changed = ImGui.DragFloat3("##position", ref position, .01f, 0, 0, "%.3f");
                taken |= ImGui.IsItemActive();
                return changed;
            }))
            Write(lights, live with { Position = position }, LightFields.Position);
        if (Row("Rotation", "Rotation (the scene light's), shown as degrees about X, Y and Z in the world. A spot or flat light shines along its own +Z (Brio's axis; p6-map open check 9).", LightFields.Rotation, lights, () =>
            {
                var changed = ImGui.DragFloat3("##rotation", ref euler, .5f, 0, 0, "%.1f°");
                taken |= ImGui.IsItemActive();
                return changed;
            }))
            Write(lights, live with { Rotation = BoneOffset.FromEuler(euler) }, LightFields.Rotation);
        placeHeld = taken;
        if (pick.Id is { } id && Ui.IconTextButton(FontAwesomeIcon.Video, "Move to camera", "Puts it where the camera is, looking where the camera looks, as a new light is made."))
            problem = lights.MoveToCamera(id);
    }

    /// <summary>The flags as checkboxes by ClientStructs' names, two to a line; a click flips that bit alone.</summary>
    private void Flags(LightList lights, CsLightFlags[] flags)
    {
        for (var i = 0; i < flags.Length; i++)
        {
            if (i % 2 == 1)
                ImGui.SameLine();
            var bit = (uint)flags[i];
            var on = (live.LightFlags & bit) != 0;
            if (ImGui.Checkbox($"{flags[i]}##flag-{bit}", ref on))
                Write(lights, live with { LightFlags = on ? live.LightFlags | bit : live.LightFlags & ~bit }, LightFields.LightFlags);
            Ui.Tooltip(FlagHelp(flags[i]));
        }
    }

    /// <summary>A labelled row: the widget, then its reset button, enabled while the field differs from what the reset gives. The widget's new value, or null.</summary>
    private T? PickRow<T>(string label, string help, LightFields field, LightList lights, Func<T?> widget) where T : struct
    {
        Ui.Label(label, help);
        ImGui.SetNextItemWidth(MathF.Max(40 * Theme.Current.Metrics.Scale, ImGui.GetContentRegionAvail().X - ImGui.GetFrameHeight() - ImGui.GetStyle().ItemSpacing.X));
        var value = widget();
        ImGui.SameLine();
        if (Ui.IconButton($"reset-{field}", FontAwesomeIcon.Undo, ResetHelp(label), CanReset(field)))
            Reset(lights, field);
        return value;
    }

    private bool Row(string label, string help, LightFields field, LightList lights, Func<bool> widget) =>
        PickRow<bool>(label, help, field, lights, () => widget() ? true : null) == true;

    private string ResetHelp(string what) => editing.Camera != null
        ? $"Put the {what} back as GPose had it."
        : LightDefaults.Resettable(live.LightShape) == LightFields.None ? "Nothing to reset." : $"Put the {what} back to a new {ShapeName(live.LightShape).ToLowerInvariant()} light's.";

    /// <summary>A light made: the field has a new value for its shape and differs from it. A camera light: the field was changed here.</summary>
    private bool CanReset(LightFields field)
    {
        if (editing.Camera != null)
            return (touched & field) != 0;
        return (LightDefaults.Resettable(live.LightShape) & field) != 0 && LightDefaults.For(live.LightShape) is { } defaults && live.With(defaults, field) != live;
    }

    private void Reset(LightList lights, LightFields field) =>
        problem = editing.Id is { } id ? lights.Reset(id, field) : lights.RestoreCamera(editing.Camera!.Value, field);

    /// <summary>The overlay gizmo's place and turn written to the light, as the Place fields write them; a refusal shows as the tab's problem.</summary>
    internal void WritePlace(LightList lights, Pick pick, LightValues values, LightFields fields) =>
        problem = pick.Id is { } id ? lights.Set(id, values, fields) : lights.SetCamera(pick.Camera!.Value, values, fields);

    /// <summary>One field written: to a light made, or to the camera light (which keeps its values as found first).</summary>
    private void Write(LightList lights, LightValues values, LightFields field) =>
        problem = editing.Id is { } id ? lights.Set(id, values, field) : lights.SetCamera(editing.Camera!.Value, values, field);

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

    private static string FlagHelp(CsLightFlags flag) => flag switch
    {
        CsLightFlags.SpecularHighlights => "Shiny highlights on surfaces the light hits (Brio's Reflection).",
        CsLightFlags.DynamicShadows => "Shadows that follow what moves (Brio's Dynamic).",
        CsLightFlags.CharacterShadows => "Characters cast shadows from this light.",
        CsLightFlags.ObjectShadows => "Objects cast shadows from this light.",
        _ => "ClientStructs' name; neither Brio nor Ktisis shows it, so what it does isn't measured yet.",
    };
}
