using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using InstantPose.Game;
using InstantPose.Posing;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The Props tab: weapon and tool models placed freely in the GPose scene (<see cref="PropSpawns"/>), after Brio's object catalog and world
/// object widget (<c>UI/Windows/CatalogWindow.cs</c>, <c>UI/Widgets/WorldObjects/WorldObjectWidget.cs</c>, GPL-3.0). Add prop opens the catalog:
/// a search over the weapons and tools of the Item sheet and Anamnesis's prop list (a list clipper; the list is large), the favourites and the
/// props placed last (kept in the configuration), and model ids typed by hand. Each prop's row hides or shows it, duplicates it (the copy sits on
/// it until moved) and deletes it; the picked prop's place, turn (degrees) and scale are value fields (no undo step: not a pose edit, as in
/// Brio), with Move to you, Move to camera and its two stains from the Stain sheet. Delete all after a Yes. Props go when GPose ends.
/// A prop can be attached to the Pose tab's actor's selected bone (P9.5, <see cref="BoneLinkRow"/>) and follows it, its own scale kept.
/// </summary>
internal sealed class PropPanel(Configuration config, Action save, Action closeOnEscape)
{
    private const string CatalogPopup = "prop-catalog";
    private const string StainPopup = "prop-stain";

    // The picked prop, Delete all waiting for its Yes, and the last action's problem.
    private int picked = -1;
    private bool confirmDeleteAll;
    private string? problem;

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

    /// <summary>The picked prop's id (the Scene tab's click sets it); the tab moves it to another prop when this one is gone.</summary>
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

    /// <param name="editor">The Pose tab, whose actor and primary bone a prop attaches to (<see cref="BoneLinkRow"/>).</param>
    public void Draw(PoseSession session, PoseEditor? editor = null)
    {
        if (!session.GPose.IsGPosing)
        {
            Ui.EmptyState(FontAwesomeIcon.Cube, "Not in GPose", "Enter GPose to place props. They go when GPose ends.");
            return;
        }
        var props = session.Props;
        var views = props.Views;
        if (Ui.PrimaryButton("Add prop", FontAwesomeIcon.Cube, views.Count < PropSpawns.MaxProps))
        {
            search = string.Empty;
            foundFor = null;
            ImGui.OpenPopup(CatalogPopup);
        }
        Ui.Tooltip(views.Count < PropSpawns.MaxProps ? "Pick a weapon or tool model to place at your character." : PropSpawns.Full);
        DrawCatalog(session);
        ImGui.SameLine();
        confirmDeleteAll &= views.Count > 0;
        if (confirmDeleteAll)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Theme.Current.Palette.Warning, views.Count == 1 ? "Delete the prop?" : $"Delete all {views.Count} props?");
            ImGui.SameLine();
            if (ImGui.Button("Yes##props-delete-all"))
            {
                props.DeleteAll();
                confirmDeleteAll = false;
                problem = null;
            }
            ImGui.SameLine();
            if (ImGui.Button("No##props-keep-all"))
                confirmDeleteAll = false;
        }
        else
        {
            if (Ui.DangerButton("Delete all props", views.Count > 0))
                confirmDeleteAll = true;
            Ui.Tooltip("Deletes every prop Instant Pose placed, after a Yes.");
        }
        Ui.HintWrapped($"{views.Count} of {PropSpawns.MaxProps} props. They go when GPose ends. Moving a prop isn't an undo step.");
        if (session.PropSheets.Problem is { } sheets)
            Ui.Banner("prop-sheets", Severity.Warning, $"Part of the catalog couldn't be read: {sheets}");
        if (problem != null)
            Ui.Banner("props-problem", Severity.Warning, problem);

        if (views.Count == 0)
        {
            Ui.Hint("No props yet.");
            return;
        }
        if (views.All(view => view.Id != picked))
            picked = views[^1].Id;
        DrawList(session, views);
        if (views.FirstOrDefault(view => view.Id == picked) is { } prop)
            DrawEditor(session, prop, editor);
    }

    /// <summary>A row per prop: hide or show, its name (a click picks it), duplicate, delete.</summary>
    private void DrawList(PoseSession session, IReadOnlyList<PropView> views)
    {
        if (!ImGui.BeginTable("prop-list", 2, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit))
            return;
        ImGui.TableSetupColumn("Prop", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Actions", ImGuiTableColumnFlags.WidthFixed);
        foreach (var view in views)
        {
            ImGui.PushID(view.Id);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            if (ImGui.Selectable($"{view.Label}##prop-row", view.Id == picked))
                picked = view.Id;
            Ui.Tooltip($"Model {view.Model}, stains {StainName(session, view.Stain0)} and {StainName(session, view.Stain1)}" +
                       (view.Hidden ? "\nHidden." : string.Empty) + "\nClick to edit it.");
            ImGui.TableNextColumn();
            if (Ui.IconButton("visible", view.Hidden ? FontAwesomeIcon.EyeSlash : FontAwesomeIcon.Eye, view.Hidden ? "Hidden. Click to show it." : "Shown. Click to hide it."))
                problem = session.Props.SetHidden(view.Id, !view.Hidden);
            ImGui.SameLine();
            if (Ui.IconButton("duplicate", FontAwesomeIcon.Clone, "Duplicate: the same model, stains and place. The copy sits on it until you move it.", session.Props.Count < PropSpawns.MaxProps))
            {
                var (copy, why) = session.Props.Duplicate(view.Id);
                problem = why;
                if (copy != null)
                    picked = copy.Id;
            }
            ImGui.SameLine();
            if (Ui.IconButton("delete", FontAwesomeIcon.Trash, "Delete it.", danger: true))
                problem = session.Props.Delete(view.Id);
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    /// <summary>The picked prop's fields, placement buttons, bone link and stains.</summary>
    private void DrawEditor(PoseSession session, PropView prop, PoseEditor? editor)
    {
        ImGui.Spacing();
        Ui.SectionHeader(prop.Label, $"Model {prop.Model}");
        if (!fieldsHeld || fieldsFor != prop.Id)
        {
            fieldsFor = prop.Id;
            position = prop.Transform.Position;
            euler = BoneOffset.ToEuler(prop.Transform.Rotation);
            scale = prop.Transform.Scale;
        }
        var taken = false;
        var changed = false;
        Ui.Label("Position", "Where the prop is in the world.");
        changed |= ImGui.DragFloat3("##prop-position", ref position, .01f, 0, 0, "%.3f");
        taken |= ImGui.IsItemActive();
        Ui.Label("Rotation", "Degrees about X, Y and Z in the world.");
        changed |= ImGui.DragFloat3("##prop-rotation", ref euler, .5f, 0, 0, "%.1f°");
        taken |= ImGui.IsItemActive();
        Ui.Label("Scale", "One size for all three axes, or each axis on its own.");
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
        if (ImGui.Checkbox("Same on all axes##prop-uniform", ref uniform) && uniform && scale != new Vector3(scale.X))
        {
            scale = new Vector3(scale.X);
            changed = true;
        }
        fieldsHeld = taken;
        if (changed)
            problem = session.Props.SetTransform(prop.Id, new ActorTransform(position, BoneOffset.FromEuler(euler), scale));

        if (Ui.IconTextButton(FontAwesomeIcon.Magnet, "Move to you", "Puts it where your character is drawn, its turn and scale kept."))
            problem = session.Props.MoveToYou(prop.Id);
        ImGui.SameLine();
        if (Ui.IconTextButton(FontAwesomeIcon.Video, "Move to camera", "Puts it under the camera, at its own height, its turn and scale kept."))
            problem = session.Props.MoveToCamera(prop.Id);
        if (BoneLinkRow.Draw(session, editor, BoneLinkTarget.Prop(prop.Id)) is { } linkProblem)
            problem = linkProblem;

        Ui.Label("Stains", "The model's two dye channels. A change builds the model again on the next frame.");
        for (var channel = 0; channel < 2; channel++)
        {
            if (channel == 1)
                ImGui.SameLine();
            var id = channel == 0 ? prop.Stain0 : prop.Stain1;
            var stain = session.PropSheets.Stain(id);
            ImGui.ColorButton($"##prop-stain-swatch-{channel}", Colour(stain?.Color ?? 0, id != 0), ImGuiColorEditFlags.NoTooltip);
            ImGui.SameLine();
            if (ImGui.Button($"{StainName(session, id)}##prop-stain-{channel}"))
            {
                stainChannel = channel;
                stainSearch = string.Empty;
                ImGui.OpenPopup(StainPopup);
            }
            Ui.Tooltip(channel == 0 ? "The first dye channel." : "The second dye channel.");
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
        Ui.SearchBox("##prop-stain-search", ref stainSearch, "Search stains");
        if (session.PropSheets.Load() == null)
            Ui.Hint("Reading the stains...");
        if (ImGui.BeginChild("##prop-stain-list", new Vector2(240 * scale, 280 * scale)))
        {
            var now = stainChannel == 0 ? prop.Stain0 : prop.Stain1;
            foreach (var stain in PropCatalog.SearchStains(session.PropSheets.Stains, stainSearch))
            {
                ImGui.ColorButton($"##stain-{stain.Id}", Colour(stain.Color, stain.Id != 0), ImGuiColorEditFlags.NoTooltip);
                ImGui.SameLine();
                if (ImGui.Selectable($"{stain.Name}##stain-pick-{stain.Id}", stain.Id == now))
                {
                    problem = stainChannel == 0 ? session.Props.Restain(prop.Id, stain.Id, prop.Stain1) : session.Props.Restain(prop.Id, prop.Stain0, stain.Id);
                    ImGui.CloseCurrentPopup();
                }
            }
        }
        ImGui.EndChild();
        ImGui.EndPopup();
    }

    /// <summary>
    /// The catalog popup: a search, the favourites and the props placed last, the whole list under a clipper (only the rows in view are drawn),
    /// each with its favourite star, and model ids typed by hand. A click places the prop at your character.
    /// </summary>
    private void DrawCatalog(PoseSession session)
    {
        if (!ImGui.BeginPopup(CatalogPopup))
            return;
        closeOnEscape();
        var scale = Theme.Current.Metrics.Scale;
        if (session.PropSheets.Load() is not { } entries)
        {
            Ui.Hint("Reading the catalog...");
            ImGui.EndPopup();
            return;
        }
        if (ImGui.IsWindowAppearing())
            ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(360 * scale);
        Ui.SearchBox("##prop-search", ref search, "Search by name or ids (9001, 269)");
        if (foundFor != (search, entries.Count))
        {
            foundFor = (search, entries.Count);
            found = [.. PropCatalog.Search(entries, search)];
        }
        if (config.PropFavourites.Count + config.PropRecents.Count > 0)
        {
            // Up to 52 rows: held to a short scrolling box so the catalog stays on the popup.
            if (ImGui.BeginChild("##prop-quick", new Vector2(360 * scale, 140 * scale)))
            {
                QuickList(session, "Favourites", config.PropFavourites);
                QuickList(session, "Placed last", config.PropRecents);
            }
            ImGui.EndChild();
        }
        Ui.Hint($"{found.Length} of {entries.Count}");
        if (ImGui.BeginChild("##prop-catalog-list", new Vector2(360 * scale, 300 * scale)))
        {
            var clipper = ImGui.ImGuiListClipper();
            try
            {
                clipper.Begin(found.Length, -1);
                while (clipper.Step())
                    for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                        CatalogRow(session, found[i], i);
                clipper.End();
            }
            finally
            {
                clipper.Destroy();
            }
        }
        ImGui.EndChild();

        Ui.Label("Model ids", "A weapon model's set, secondary id and variant, as a modding tool shows them.");
        var width = 70 * scale;
        ImGui.SetNextItemWidth(width);
        ImGui.InputInt("##prop-set", ref typedSet, 0, 0);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(width);
        ImGui.InputInt("##prop-secondary", ref typedSecondary, 0, 0);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(width);
        ImGui.InputInt("##prop-variant", ref typedVariant, 0, 0);
        ImGui.SameLine();
        var typed = (uint)typedSet <= ushort.MaxValue && (uint)typedSecondary <= ushort.MaxValue && (uint)typedVariant <= ushort.MaxValue && typedSet > 0;
        if (Ui.IconTextButton(FontAwesomeIcon.Plus, "Place##prop-typed", typed ? "Place this model." : "Each id is 0 to 65535, and the set isn't 0.", enabled: typed))
        {
            problem = Place(session, new PropModel((ushort)typedSet, (ushort)typedSecondary, (ushort)typedVariant)).Problem;
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }

    /// <summary>The favourites or the recents, by the catalog's name (the ids when it has none), each placed with a click.</summary>
    private void QuickList(PoseSession session, string title, List<ulong> models)
    {
        if (models.Count == 0)
            return;
        Ui.Muted(title);
        foreach (var value in models.ToArray())
        {
            var model = PropModel.FromValue(value);
            var name = session.PropSheets.Find(model)?.Name ?? $"Model {model}";
            ImGui.PushID($"{title}{value}");
            Star(model);
            ImGui.SameLine();
            if (ImGui.Selectable($"{name}##quick"))
            {
                problem = Place(session, model).Problem;
                ImGui.CloseCurrentPopup();
            }
            Ui.Tooltip($"Model {model}. Click to place it.");
            ImGui.PopID();
        }
        ImGui.Separator();
    }

    private void CatalogRow(PoseSession session, PropEntry entry, int row)
    {
        ImGui.PushID(row);
        Star(entry.Model);
        ImGui.SameLine();
        if (ImGui.Selectable($"{entry.Name} ({entry.Model})##catalog"))
        {
            problem = Place(session, entry.Model, label: entry.Name).Problem;
            ImGui.CloseCurrentPopup();
        }
        var from = entry.Source == PropSource.Item ? $"Item {entry.ItemId}" : "Anamnesis's prop list";
        Ui.Tooltip($"Model {entry.Model} ({from})" + (entry.Description is { } description ? $"\n{description}" : string.Empty) + "\nClick to place it.");
        ImGui.PopID();
    }

    /// <summary>
    /// The favourite star: on a filled button for a favourite, bare otherwise (the ghost button draws its glyph in its own colour, so a pushed
    /// text colour wouldn't show); a click adds or removes it.
    /// </summary>
    private void Star(PropModel model)
    {
        var favourite = config.PropFavourites.Contains(model.Value);
        var clicked = favourite
            ? Ui.IconButton("star", FontAwesomeIcon.Star, "Remove from the favourites.")
            : Ui.GhostIconButton("star", FontAwesomeIcon.Star, "Add to the favourites.");
        if (clicked)
            problem = SetFavourite(model, !favourite);
    }

    private static string StainName(PoseSession session, byte id) =>
        id == 0 ? "None" : session.PropSheets.Stain(id) is { } stain ? stain.Name : $"Stain {id}";

    /// <summary>A stain's colour (0xRRGGBB) as ImGui takes it; none is clear.</summary>
    private static Vector4 Colour(uint rgb, bool any) =>
        any ? new Vector4((rgb >> 16 & 0xFF) / 255f, (rgb >> 8 & 0xFF) / 255f, (rgb & 0xFF) / 255f, 1f) : Vector4.Zero;
}
