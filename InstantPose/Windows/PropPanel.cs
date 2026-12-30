using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using InstantPose.Game;
using InstantPose.Posing;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The props' editor and catalog: weapon and tool models placed freely in the GPose scene (<see cref="PropSpawns"/>), after Brio's object
/// catalog and world object widget (<c>UI/Windows/CatalogWindow.cs</c>, <c>UI/Widgets/WorldObjects/WorldObjectWidget.cs</c>, GPL-3.0). The
/// Scene window's Props group (U2) lists them (hide, duplicate, delete, Delete all) and its + opens the catalog: a search over the weapons and
/// tools of the Item sheet and Anamnesis's prop list (a list clipper; the list is large), the favourites and the props placed last (kept in the
/// configuration, each a folded section), and model ids typed by hand (folded too). The main window draws the picked prop's position, rotation
/// (degrees) and scale as value fields (no undo step: not a pose edit, as in Brio), the scale's uniform toggle at its row's end, Move to you and
/// Move to camera, the bone link, then its two dyes from the Stain sheet. Props go when GPose ends.
/// A prop can be attached to the posed actor's selected bone (P9.5, <see cref="BoneLinkRow"/>) and follows it, its own scale kept.
/// </summary>
internal sealed class PropPanel(Configuration config, Action save, Action closeOnEscape)
{
    private const string CatalogPopup = "prop-catalog";
    private const string StainPopup = "prop-stain";
    private static readonly string[] CatalogTabs = ["Items", "Studio sets", "Custom props"];
    private const string AsInTheSet = "As in the set";
    private string? studioLayout;
    private string? studioProblem;
    private readonly MinionPanel minions = new(config, save, closeOnEscape);
    private int catalogTab;

    // The picked prop, the last action's problem, whether the catalog placed a prop in this draw, and why it refused one in this draw.
    private int picked = -1;
    // The posing window's place gizmo, as of the last draw.
    private PlaceGizmos? places;
    private string? problem;
    private ScenePick placedNow;
    private string? catalogRefused;

    // The catalog: its search and the entries it finds, found again when the search or the list changes; the ids typed by hand.
    private string search = string.Empty;
    private (string Search, int Count)? foundFor;
    private PropEntry[] found = [];
    private int typedSet = 9001, typedSecondary = 1, typedVariant = 1;

    // The stain picker: which channel (0 or 1) it is open for, and its search.
    private int stainChannel;
    private string stainSearch = string.Empty;

    // The fields: the prop's values while none is taken, held while one is; scale as one value or three.
    private int fieldsFor = -1;
    private bool fieldsHeld;
    private Vector3 position, euler, scale = Vector3.One;
    private bool uniform = true;

    /// <summary>The picked prop's id (the Scene window's click sets it, and a prop placed or duplicated there); -1 for none.</summary>
    public int Picked
    {
        get => picked;
        set => picked = value;
    }

    /// <summary>The catalog's favourites and the props placed last, newest first, as packed model ids.</summary>
    public IReadOnlyList<ulong> Favourites => config.PropFavourites;

    public IReadOnlyList<ulong> Recents => config.PropRecents;

    /// <summary>Places the model at your GPose character with the stains and puts it first in the recents. The prop, or null with why not.</summary>
    public (PropView? Prop, string? Problem) Place(PoseSession session, PropModel model, byte stain0 = 0, byte stain1 = 0, string? label = null)
    {
        var (made, why) = session.Props.Add(model, stain0, stain1, label ?? session.PropSheets.Find(model)?.Name);
        if (made == null)
            return (null, why);
        PropCatalog.PushRecent(config.PropRecents, model);
        save();
        return (made, null);
    }

    /// <summary>Makes the model a favourite or not, saved. Why not, or null.</summary>
    public string? SetFavourite(PropModel model, bool favourite)
    {
        if (PropCatalog.SetFavourite(config.PropFavourites, model, favourite) is { } refused)
            return refused;
        save();
        return null;
    }

    /// <summary>
    /// The picked prop's editor, which the main window draws while a prop is picked in the Scene window (U2); the list, Add and Delete all are
    /// the Scene window's Props group. An empty state while no prop is picked, or it is gone.
    /// </summary>
    /// <param name="editor">The posed actor's editor, whose actor and primary bone a prop attaches to (<see cref="BoneLinkRow"/>).</param>
    /// <param name="places">The place gizmo, whose toggle beside Move to camera shows the prop's on the game screen.</param>
    public void Draw(PoseSession session, PoseEditor? editor = null, PlaceGizmos? places = null)
    {
        this.places = places;
        if (!session.GPose.IsGPosing)
        {
            problem = null;
            Ui.EmptyState(FontAwesomeIcon.Cube, "Not in GPose", "Enter GPose to place props. They're removed when you leave.");
            return;
        }
        if (session.PropSheets.Problem is { } sheets)
            Ui.Banner("prop-sheets", Severity.Warning, $"Part of the catalogue couldn't be read: {sheets}");
        if (problem != null)
            Ui.Banner("props-problem", Severity.Warning, problem);
        if (session.Props.Views.FirstOrDefault(view => view.Id == picked) is { } prop)
            DrawEditor(session, prop, editor);
        else
            Ui.EmptyState(FontAwesomeIcon.Cube, "No prop picked", "Pick a prop in the list, or add one with the + next to Props.");
    }

    /// <summary>Opens the catalog popup (Add prop), drawn by <see cref="DrawCatalog"/> in the same window and ID scope.</summary>
    public void OpenCatalog()
    {
        search = string.Empty;
        foundFor = null;
        ImGui.OpenPopup(CatalogPopup);
    }

    /// <summary>The picked prop's transform with Move to you and Move to camera, its bone link, then its two dyes.</summary>
    private void DrawEditor(PoseSession session, PropView prop, PoseEditor? editor)
    {
        Ui.HintWrapped(prop.Minion?.Source.Name ?? $"Model {prop.Model}");
        // Another GPose Together member editing it: said, and greyed until they let go.
        var held = session.HeldBy(Together.SceneKind.Prop, prop.Id);
        if (held != null)
            Ui.HintWrapped(held);
        var transform = UiHelpers.Section("prop-transform", "Transform", defaultOpen: true);
        using (Ui.Disabled(held != null))
        {
            if (transform)
                DrawTransform(session, prop);
            else
                fieldsHeld = false;
            ImGui.Spacing();
            if (BoneLinkRow.Draw(session, editor, BoneLinkTarget.Prop(prop.Id)) is { } linkProblem)
                problem = linkProblem;
        }

        if (prop.Minion != null)
            minions.Options(session, prop, held != null);
        else if (UiHelpers.Section("prop-dyes", "Dyes"))
        {
            using var disabled = Ui.Disabled(held != null);
            DrawDyes(session, prop);
        }
    }

    private void DrawTransform(PoseSession session, PropView prop)
    {
        if (!fieldsHeld || fieldsFor != prop.Id)
        {
            fieldsFor = prop.Id;
            position = prop.Transform.Position;
            euler = BoneOffset.ToEuler(prop.Transform.Rotation);
            scale = prop.Transform.Scale;
        }
        var taken = false;
        var changed = false;
        Ui.Label("Position");
        changed |= ImGui.DragFloat3("##prop-position", ref position, .01f, 0, 0, "%.3f");
        taken |= ImGui.IsItemActive();
        Ui.Label("Rotation");
        changed |= ImGui.DragFloat3("##prop-rotation", ref euler, .5f, 0, 0, "%.1f°");
        taken |= ImGui.IsItemActive();
        // The scale field leaves room for the uniform toggle at the row's end.
        Ui.Label("Scale");
        ImGui.SetNextItemWidth(Math.Max(60 * Theme.Current.Metrics.Scale, ImGui.GetContentRegionAvail().X - ImGui.GetFrameHeight() - ImGui.GetStyle().ItemSpacing.X));
        if (uniform)
        {
            var size = scale.X;
            if (ImGui.DragFloat("##prop-size", ref size, .005f, ActorTransform.MinScale, 100, "%.3f"))
            {
                scale = new Vector3(size);
                changed = true;
            }
        }
        else
            changed |= ImGui.DragFloat3("##prop-scale", ref scale, .005f, ActorTransform.MinScale, 100, "%.3f");
        taken |= ImGui.IsItemActive();
        ImGui.SameLine();
        if (UiHelpers.IconToggle("##prop-uniform", FontAwesomeIcon.Link, ref uniform, uniform ? "Same scale on all axes. Click to scale each axis." : "Each axis scales on its own. Click to link them.")
            && uniform && scale != new Vector3(scale.X))
        {
            scale = new Vector3(scale.X);
            changed = true;
        }
        fieldsHeld = taken;
        if (changed)
            problem = session.HeldBy(Together.SceneKind.Prop, prop.Id) ?? session.Props.SetTransform(prop.Id, new ActorTransform(position, BoneOffset.FromEuler(euler), scale));

        // The row wraps in the main window's 340 px.
        if (Ui.IconTextButton(FontAwesomeIcon.Magnet, "Move to you", "Rotation and scale stay as they are."))
            problem = session.HeldBy(Together.SceneKind.Prop, prop.Id) ?? session.Props.MoveToYou(prop.Id);
        UiHelpers.SameLineIfFits(UiHelpers.IconTextButtonWidth(FontAwesomeIcon.Video, "Move to camera"));
        if (Ui.IconTextButton(FontAwesomeIcon.Video, "Move to camera", "Moves it under the camera at its own height. Rotation and scale stay."))
            problem = session.HeldBy(Together.SceneKind.Prop, prop.Id) ?? session.Props.MoveToCamera(prop.Id);
        if (places != null)
        {
            UiHelpers.SameLineIfFits(ImGui.GetFrameHeight());
            var id = prop.Id;
            places.Toggle($"prop:{id}", () => new PlaceTarget
            {
                Id = $"prop:{id}",
                Turns = true,
                Read = () => session.Props.Views.FirstOrDefault(view => view.Id == id) is { } now ? (now.Transform.Position, now.Transform.Rotation) : null,
                Write = (position, rotation) => session.HeldBy(Together.SceneKind.Prop, id) ?? (session.Props.Views.FirstOrDefault(view => view.Id == id) is { } now
                    ? session.Props.SetTransform(id, now.Transform with { Position = position, Rotation = rotation })
                    : "The prop is gone."),
                // Another GPose Together member editing it: no drag begins.
                Begin = () => session.HeldBy(Together.SceneKind.Prop, id) == null,
                Live = () => picked == id && session.Props.Views.Any(view => view.Id == id),
            }, turns: true);
            if (places.Shows($"prop:{id}") && places.Problem is { } placeProblem)
                problem = placeProblem;
        }
    }

    private void DrawDyes(PoseSession session, PropView prop)
    {
        for (var channel = 0; channel < 2; channel++)
        {
            var id = channel == 0 ? prop.Stain0 : prop.Stain1;
            var stain = session.PropSheets.Stain(id);
            Ui.Label(channel == 0 ? "Dye 1" : "Dye 2");
            ImGui.ColorButton($"##prop-stain-swatch-{channel}", Colour(stain?.Color ?? 0, id != 0), ImGuiColorEditFlags.NoTooltip);
            ImGui.SameLine();
            if (ImGui.Button($"{StainName(session, id)}##prop-stain-{channel}"))
            {
                stainChannel = channel;
                stainSearch = string.Empty;
                ImGui.OpenPopup(StainPopup);
            }
        }
        DrawStainPicker(session, prop);
    }

    /// <summary>The Stain sheet's named rows with their colours, None first, searched by name or id; a click restains the channel.</summary>
    private void DrawStainPicker(PoseSession session, PropView prop)
    {
        if (!ImGui.BeginPopup(StainPopup))
            return;
        closeOnEscape();
        if (ImGui.IsWindowAppearing())
            ImGui.SetKeyboardFocusHere();
        var scale = Theme.Current.Metrics.Scale;
        ImGui.SetNextItemWidth(240 * scale);
        Ui.SearchBox("##prop-stain-search", ref stainSearch, "Search dyes");
        if (session.PropSheets.Load() == null)
            Ui.Hint("Loading…");
        if (ImGui.BeginChild("##prop-stain-list", new Vector2(240 * scale, 280 * scale)))
        {
            var now = stainChannel == 0 ? prop.Stain0 : prop.Stain1;
            foreach (var stain in PropCatalog.SearchStains(session.PropSheets.Stains, stainSearch))
            {
                ImGui.ColorButton($"##stain-{stain.Id}", Colour(stain.Color, stain.Id != 0), ImGuiColorEditFlags.NoTooltip);
                ImGui.SameLine();
                if (ImGui.Selectable($"{stain.Name}##stain-pick-{stain.Id}", stain.Id == now))
                {
                    problem = session.HeldBy(Together.SceneKind.Prop, prop.Id) ??
                          (stainChannel == 0 ? session.Props.Restain(prop.Id, stain.Id, prop.Stain1) : session.Props.Restain(prop.Id, prop.Stain0, stain.Id));
                    ImGui.CloseCurrentPopup();
                }
            }
        }
        ImGui.EndChild();
        ImGui.EndPopup();
    }

    /// <summary>
    /// The catalog popup: a search, the favourites and the props placed last in folded sections, the whole list under a clipper (only the rows
    /// in view are drawn) with each row's favourite star, and model ids typed by hand in a folded section. The list gives up the height an open
    /// section takes (each shows three rows), so the popup stays under about 480 px with every section open. Favourites start open when there
    /// are any. Returns the kind to select after a successful placement. A refusal or partial success goes to the main window's banner.
    /// </summary>
    public ScenePick DrawCatalog(PoseSession session, out string? refused)
    {
        placedNow = ScenePick.None;
        catalogRefused = null;
        refused = null;
        if (!ImGui.BeginPopup(CatalogPopup))
            return ScenePick.None;
        closeOnEscape();
        var scale = Theme.Current.Metrics.Scale;
        ImGui.Dummy(new Vector2(360 * scale, 0));
        Ui.TabStrip("prop-catalog-kind", CatalogTabs, ref catalogTab);
        switch (catalogTab)
        {
            case 1:
                DrawStudioPicker(session);
                break;
            case 2:
                if (minions.Picker(session) is { } result)
                {
                    Placed(result);
                    ImGui.CloseCurrentPopup();
                }
                break;
            default:
                if (session.Props.Count >= PropSpawns.MaxProps)
                    Ui.HintWrapped(PropSpawns.Full);
                else
                    DrawItems(session, scale);
                break;
        }
        ImGui.EndPopup();
        refused = catalogRefused;
        return placedNow;
    }

    /// <summary>A built-in layout is placed as a unit. It doesn't consume an individual prop slot.</summary>
    private void DrawStudioPicker(PoseSession session)
    {
        var studio = session.StudioSets;
        var catalog = studio.Catalog;
        if (catalog.Layouts.Count == 0)
        {
            Ui.Hint(StudioSets.NoSets);
            return;
        }
        var held = WorldPanel.DrawHeld(session, "studio-control");
        var picked = (studioLayout == null ? null : catalog.Find(studioLayout)) ?? studio.Layout ?? catalog.Layouts[0];
        studioLayout = picked.Name;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##studio-layout", picked.Name))
        {
            closeOnEscape();
            foreach (var layout in catalog.Layouts)
            {
                if (ImGui.Selectable($"{layout.Name}##studio-{layout.Name}", layout == picked))
                {
                    picked = layout;
                    studioLayout = layout.Name;
                }
                if (layout.Description.Length > 0)
                    Ui.Tooltip(layout.Description);
            }
            ImGui.EndCombo();
        }
        if (picked.Description.Length > 0)
            Ui.HintWrapped(picked.Description);
        if (picked.HasRoom)
            Ui.HintWrapped("Use Hide the zone in World under Scenery to clear the room.");
        var refusal = studio.Refusal();
        if (refusal != null)
            Ui.HintWrapped(refusal);
        var label = studio.Layout == null ? "Place set" : "Replace set";
        if (!Ui.IconTextButton(FontAwesomeIcon.Cube, label, held ?? refusal ?? "Place the set around your character, facing the way it faces.",
                enabled: held == null && refusal == null))
            return;

        var result = studio.Place(picked.Name);
        catalogRefused = result.Problem;
        if (result.Placed)
        {
            studioProblem = null;
            placedNow = ScenePick.StudioSet;
        }
        ImGui.CloseCurrentPopup();
    }

    /// <summary>The active set's controls. The scene's shared control applies to the whole set.</summary>
    public void DrawStudio(PoseSession session)
    {
        var studio = session.StudioSets;
        var held = WorldPanel.Held(session);
        if (studioProblem != null)
            Ui.Banner("studio-problem", Severity.Warning, studioProblem);
        if (Ui.IconTextButton(FontAwesomeIcon.Trash, "Remove set", held, enabled: held == null))
        {
            studio.Clear("removed in Props");
            studioProblem = null;
            return;
        }
        UiHelpers.SameLineIfFits(UiHelpers.CheckboxWidth("Matching lights"));
        using (Ui.Disabled(held != null))
        {
            var lit = studio.MatchingLights;
            if (Ui.Checkbox("Matching lights##studio-lights", ref lit))
                studioProblem = studio.SetMatchingLights(lit);
        }
        Ui.Tooltip(held ?? "Add a spot light at each lit softbox and lamp in the set. They belong to the set and aren't saved with the scene.");
        if (!UiHelpers.Section("studio-variants", "Variants"))
            return;
        using (Ui.Disabled(held != null))
            foreach (var group in studio.Catalog.Groups)
                DrawStudioGroup(studio, group, held);
    }

    /// <summary>A variant group's combo: "As in the set" (each piece's own variant) or one of its options for every piece it holds; <paramref name="held"/> its tooltip while greyed.</summary>
    private void DrawStudioGroup(StudioSets studio, StudioGroup group, string? held)
    {
        var chosen = studio.Choice(group.Name);
        Ui.Label(group.Name);
        ImGui.SetNextItemWidth(-1);
        var open = ImGui.BeginCombo($"##studio-group-{group.Name}", chosen == null ? AsInTheSet : StudioMath.Label(chosen));
        if (held != null)
            Ui.Tooltip(held);
        if (!open)
            return;
        closeOnEscape();
        if (ImGui.Selectable($"{AsInTheSet}##studio-{group.Name}-own", chosen == null))
            studioProblem = studio.SetChoice(group.Name, null);
        foreach (var option in group.Options)
            if (ImGui.Selectable($"{StudioMath.Label(option)}##studio-{group.Name}-{option}", option == chosen))
                studioProblem = studio.SetChoice(group.Name, option);
        ImGui.EndCombo();
    }

    private void DrawItems(PoseSession session, float scale)
    {
        if (session.PropSheets.Load() is not { } entries)
        {
            Ui.Hint("Loading the catalogue…");
            // The list's room, so the popup opens where the read list fits.
            ImGui.Dummy(new Vector2(360 * scale, 300 * scale));
            return;
        }
        if (ImGui.IsWindowAppearing())
            ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(360 * scale);
        Ui.SearchBox("##prop-search", ref search, "Search by name or model ID (9001, 269)");
        if (foundFor != (search, entries.Count))
        {
            foundFor = (search, entries.Count);
            found = [.. PropCatalog.Search(entries, search)];
        }
        var listHeight = 300 * scale;
        listHeight -= QuickList(session, $"Favourites ({config.PropFavourites.Count})###prop-favourites", config.PropFavourites,
            "No favourites yet. Click a star to add one.", openFirst: true);
        listHeight -= QuickList(session, $"Recent ({config.PropRecents.Count})###prop-recents", config.PropRecents, "Nothing placed yet.");
        Ui.Hint($"{found.Length} of {entries.Count}");
        if (ImGui.BeginChild("##prop-catalog-list", new Vector2(360 * scale, Math.Max(120 * scale, listHeight))))
        {
            foreach (var i in UiHelpers.RowsInView(found.Length))
                CatalogRow(session, found[i], i);
        }
        ImGui.EndChild();

        if (ImGui.CollapsingHeader("Model IDs###prop-typed-ids"))
        {
            var width = 70 * scale;
            ImGui.SetNextItemWidth(width);
            ImGui.InputInt("##prop-set", ref typedSet, 0, 0);
            Ui.Tooltip("Set");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(width);
            ImGui.InputInt("##prop-secondary", ref typedSecondary, 0, 0);
            Ui.Tooltip("Secondary ID");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(width);
            ImGui.InputInt("##prop-variant", ref typedVariant, 0, 0);
            Ui.Tooltip("Variant");
            ImGui.SameLine();
            var typed = (uint)typedSet <= ushort.MaxValue && (uint)typedSecondary <= ushort.MaxValue && (uint)typedVariant <= ushort.MaxValue && typedSet > 0;
            if (Ui.IconTextButton(FontAwesomeIcon.Plus, "Place##prop-typed", typed ? null : "Each ID is 0 to 65535, and the set can't be 0.", enabled: typed))
            {
                Placed(Place(session, new PropModel((ushort)typedSet, (ushort)typedSecondary, (ushort)typedVariant)));
                ImGui.CloseCurrentPopup();
            }
            Ui.Hint("A weapon model's set, secondary ID and variant.");
        }
    }

    /// <summary>A prop the catalog placed: picked, or the problem handed to the catalog's caller.</summary>
    private void Placed((PropView? Prop, string? Problem) result)
    {
        catalogRefused = result.Problem;
        if (result.Prop == null)
            return;
        problem = null;
        picked = result.Prop.Id;
        placedNow = ScenePick.Prop;
    }

    /// <summary>
    /// The favourites or the recents as a folded section: when open, a short scrolling box of them by the catalog's name (the ids when it has
    /// none), each placed with a click. The height the open section takes from the catalog list (0 while folded).
    /// </summary>
    private float QuickList(PoseSession session, string title, List<ulong> models, string empty, bool openFirst = false)
    {
        var top = ImGui.GetCursorPosY();
        if (!ImGui.CollapsingHeader(title, openFirst && models.Count > 0 ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None))
            return 0;
        var scale = Theme.Current.Metrics.Scale;
        if (models.Count == 0)
            Ui.Hint(empty);
        else
        {
            // Three rows show, the rest scroll.
            var rows = Math.Min(models.Count, 3);
            if (ImGui.BeginChild($"{title}-list", new Vector2(360 * scale, rows * ImGui.GetFrameHeightWithSpacing())))
                foreach (var value in models.ToArray())
                {
                    var model = PropModel.FromValue(value);
                    var name = session.PropSheets.Find(model)?.Name ?? $"Model {model}";
                    ImGui.PushID($"{title}{value}");
                    Star(model);
                    ImGui.SameLine();
                    if (ImGui.Selectable($"{name}##quick"))
                    {
                        Placed(Place(session, model));
                        ImGui.CloseCurrentPopup();
                    }
                    Ui.Tooltip($"Model {model}");
                    ImGui.PopID();
                }
            ImGui.EndChild();
        }
        // What the open section adds beyond its folded header.
        return ImGui.GetCursorPosY() - top - ImGui.GetFrameHeightWithSpacing();
    }

    private void CatalogRow(PoseSession session, PropEntry entry, int row)
    {
        ImGui.PushID(row);
        Star(entry.Model);
        ImGui.SameLine();
        if (ImGui.Selectable($"{entry.Name} ({entry.Model})##catalog"))
        {
            Placed(Place(session, entry.Model, label: entry.Name));
            ImGui.CloseCurrentPopup();
        }
        var from = entry.Source == PropSource.Item ? $"Item {entry.ItemId}" : "From the prop list";
        Ui.Tooltip(entry.Description is { } description ? $"{from}\n{description}" : from);
        ImGui.PopID();
    }

    /// <summary>The favourite star: pressed for a favourite (<see cref="UiHelpers.IconToggle"/>), bare otherwise; a click adds or removes it.</summary>
    private void Star(PropModel model)
    {
        var favourite = config.PropFavourites.Contains(model.Value);
        if (UiHelpers.IconToggle("star", FontAwesomeIcon.Star, ref favourite, favourite ? "Remove from favourites" : "Add to favourites", ghost: true))
            catalogRefused = SetFavourite(model, favourite);
    }

    private static string StainName(PoseSession session, byte id) =>
        id == 0 ? "None" : session.PropSheets.Stain(id) is { } stain ? stain.Name : $"Dye {id}";

    /// <summary>A stain's colour (0xRRGGBB) as ImGui takes it; none is clear.</summary>
    private static Vector4 Colour(uint rgb, bool any) =>
        any ? new Vector4((rgb >> 16 & 0xFF) / 255f, (rgb >> 8 & 0xFF) / 255f, (rgb & 0xFF) / 255f, 1f) : Vector4.Zero;
}
