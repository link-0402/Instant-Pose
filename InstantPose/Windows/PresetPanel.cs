using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using InstantPose.Game;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The actor presets view of the main window, after Instant Edit's actor list (<c>Ui/Timeline/ActorList.cs</c>: the + popup's presets, its editor and
/// pickers): New preset; a row per preset with its links in the tooltip (one gone from its loaded plugin's list marked missing), Spawn (in
/// GPose, with the New actor's options) or Despawn while it is spawned, Edit, and Delete, confirmed in a popup. The editor is a popup with the
/// name and the collection, design and profile pickers, each with a search and None, disabled while its plugin isn't loaded. The plugins'
/// lists are read when the editor opens and every two seconds while presets show (Instant Edit's <c>ReadLists</c>), never every frame.
/// Editing works outside GPose too; only spawning needs it. While a Bridge test's unsaved copy shows, the editor opens on the saved preset,
/// and a preset only the test has can't be edited, so a save never writes the test's data. Import from Instant Edit adds the presets of
/// Instant Edit's file whose Id and name are free here; the file is only read.
/// </summary>
internal sealed class PresetPanel(Action closeOnEscape)
{
    private const string EditPopup = "preset-edit";
    private const string DeletePopup = "preset-delete";
    private const double ListsEvery = 2;
    // A player name has 21 characters at most (PartnerNames.IsPlayerName).
    private const int MaxName = 21;

    private double listsRead = double.MinValue;
    private bool penumbra, glamourer, customizePlus;
    private IReadOnlyList<PartnerLink> collections = [], designs = [], profiles = [];

    // The preset whose Delete waits for its confirmation (opened on the next draw), and the last action's problem.
    private Guid? confirming;
    private bool openConfirm;
    private string? problem;

    // The last import's outcome and why each preset it left out was.
    private string? imported;
    private string skippedWhy = string.Empty;

    // The editor: open on the next draw, the preset's id (a new one for a new preset), the fields and the save's refusal.
    private bool openEditor;
    private bool editNew;
    private Guid editId;
    private string editName = string.Empty;
    private PartnerLink? editCollection, editDesign, editProfile;
    private string collectionSearch = string.Empty, designSearch = string.Empty, profileSearch = string.Empty;
    private string? editError;
    // A picker's list was open in the last frame: the Escape that closed it doesn't close the editor too.
    private bool pickerOpen;

    public void Draw(PoseSession session, ActorRoster roster)
    {
        var inGPose = session.GPose.IsGPosing;
        var presets = session.Presets.Presets;
        Ui.SectionHeader("Actor presets", "Actors with their own collection, design and profile");
        if (Ui.IconTextButton(FontAwesomeIcon.Plus, "New preset"))
            Edit(session.Presets, null);
        ImGui.SameLine();
        if (Ui.IconTextButton(FontAwesomeIcon.FileImport, "Import from Instant Edit", "Adds Instant Edit's presets whose names aren't used here. Its file isn't changed."))
            Import(roster);
        if (session.Presets.Unsaved)
            Ui.Hint("Test changes, not saved.");
        if (imported != null)
        {
            Ui.Hint(imported);
            if (skippedWhy.Length > 0)
                Ui.Tooltip(skippedWhy);
        }
        if (session.Presets.Problem is { } stored)
            Ui.Banner("preset-store", Severity.Warning, stored);
        if (problem != null)
            Ui.Banner("preset-problem", Severity.Warning, problem);
        if (presets.Count > 0 && ImGui.GetTime() - listsRead >= ListsEvery)
            ReadLists(session);

        if (presets.Count == 0)
            Ui.EmptyState(FontAwesomeIcon.Users, "No actor presets", "Make one with New preset. Presets spawn in GPose.");
        else if (ImGui.BeginTable("preset-list", 2, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit))
        {
            ImGui.TableSetupColumn("Preset", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Actions", ImGuiTableColumnFlags.WidthFixed);
            foreach (var preset in presets.OrderBy(preset => preset.Name, StringComparer.OrdinalIgnoreCase).ToArray())
            {
                ImGui.PushID(preset.Id.ToString("N"));
                var spawned = session.Spawns.PresetSpawn(preset.Id);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(preset.Name);
                Ui.Tooltip(Describe(preset, spawned));
                if (spawned != null)
                {
                    ImGui.SameLine();
                    Ui.Hint(spawned.Settled ? "Spawned" : "Spawning…");
                }
                ImGui.TableNextColumn();
                DrawButtons(session, roster, preset, spawned, inGPose);
                ImGui.PopID();
            }
            ImGui.EndTable();
        }
        DrawDelete(session, roster);
        DrawEditor(session, roster);
    }

    /// <summary>A preset's buttons: Spawn, or Despawn while it is spawned; Edit; Delete, which asks first.</summary>
    private void DrawButtons(PoseSession session, ActorRoster roster, PartnerPreset preset, SpawnView? spawned, bool inGPose)
    {
        if (spawned != null)
        {
            // Straight to the spawns: one still being drawn may not be in the actor list yet. One mapped to a GPose Together member stays.
            if (Ui.IconButton("despawn", FontAwesomeIcon.UserMinus, "Delete the actor. The preset stays."))
                problem = roster.StandInRefusal(spawned.Actor.ObjectIndex) ?? session.Spawns.Delete(spawned.Actor.ObjectIndex);
        }
        else if (Ui.IconButton("spawn", FontAwesomeIcon.UserPlus, inGPose ? "Spawn, with the New actor options. It isn't picked or targeted." : ActorSpawns.NotInGPose,
                     inGPose))
            problem = roster.SpawnPreset(preset.Id).Problem;
        ImGui.SameLine();
        if (Ui.IconButton("edit", FontAwesomeIcon.Pen, spawned != null ? "Edit. The spawned actor keeps its look until it's spawned again." : "Edit"))
            Edit(session.Presets, preset);
        ImGui.SameLine();
        if (Ui.IconButton("delete", FontAwesomeIcon.Trash, spawned != null ? "Delete the preset and its actor" : "Delete the preset", danger: true))
        {
            confirming = preset.Id;
            openConfirm = true;
        }
    }

    /// <summary>The Delete confirmation, opened at the panel's level (not in a row's ID scope); a preset gone meanwhile is dropped.</summary>
    private void DrawDelete(PoseSession session, ActorRoster roster)
    {
        if (openConfirm)
        {
            openConfirm = false;
            ImGui.OpenPopup(DeletePopup);
        }
        if (confirming is not { } id || session.Presets.Find(id) is not { } doomed)
        {
            confirming = null;
            return;
        }
        var question = session.Spawns.PresetSpawn(id) != null ? $"Delete the preset {doomed.Name} and its actor?" : $"Delete the preset {doomed.Name}?";
        if (UiHelpers.ConfirmPopup(DeletePopup, question, "Delete", closeOnEscape))
        {
            roster.DeletePreset(id);
            confirming = null;
            problem = null;
        }
    }

    /// <summary>The tooltip: the preset's links, each marked when its plugin isn't loaded or it is gone from the plugin's list, then its actor's notes.</summary>
    private string Describe(PartnerPreset preset, SpawnView? spawned)
    {
        var lines = new List<string>
        {
            Link("Collection", preset.Collection, penumbra, collections, "Penumbra"),
            Link("Design", preset.Design, glamourer, designs, "Glamourer"),
            Link("Profile", preset.Profile, customizePlus, profiles, "Customize+"),
        };
        if (spawned != null)
        {
            if (spawned.Collection != null)
                lines.Add($"Current collection: {spawned.Collection}");
            lines.AddRange(spawned.Notes);
        }
        return string.Join("\n", lines);
    }

    private static string Link(string kind, PartnerLink? link, bool available, IReadOnlyList<PartnerLink> list, string plugin)
    {
        if (link == null)
            return $"{kind}: none";
        // Without the plugin nothing can be called missing.
        if (!available)
            return $"{kind}: {link.Name} ({plugin} isn't loaded)";
        return Listed(list, link.Id) is { } now ? $"{kind}: {now.Name}" : $"{kind}: {link.Name} (missing)";
    }

    private static PartnerLink? Listed(IReadOnlyList<PartnerLink> list, Guid id) => list.FirstOrDefault(item => item.Id == id);

    private void ReadLists(PoseSession session)
    {
        listsRead = ImGui.GetTime();
        penumbra = session.Collections.Available;
        glamourer = session.Looks.Available;
        customizePlus = session.Profiles.Available;
        collections = penumbra ? session.Collections.List() : [];
        designs = glamourer ? session.Looks.Designs() : [];
        profiles = customizePlus ? session.Profiles.List() : [];
    }

    /// <summary>Shows how many presets came from Instant Edit's file and, in the tooltip, why the others didn't; or why none could.</summary>
    private void Import(ActorRoster roster)
    {
        var (count, skipped, why) = roster.ImportFromInstantEdit();
        problem = why;
        imported = why == null ? skipped.Count > 0 ? $"Imported {count}, skipped {skipped.Count}." : $"Imported {count}." : null;
        skippedWhy = string.Join("\n", skipped);
    }

    /// <summary>
    /// Fills the editor from <paramref name="preset"/>, or empty for a new one, and opens it on the next draw. While a test's unsaved copy
    /// shows, from the saved preset, and not at all for a preset only the test has.
    /// </summary>
    private void Edit(PartnerPresetStore store, PartnerPreset? preset)
    {
        if (preset != null && store.Unsaved && (preset = store.SavedPreset(preset.Id)) == null)
        {
            problem = PartnerPresetStore.TestPreset;
            return;
        }
        editNew = preset == null;
        editId = preset?.Id ?? Guid.NewGuid();
        editName = preset?.Name ?? string.Empty;
        editCollection = preset?.Collection;
        editDesign = preset?.Design;
        editProfile = preset?.Profile;
        editError = null;
        openEditor = true;
    }

    private void DrawEditor(PoseSession session, ActorRoster roster)
    {
        if (openEditor)
        {
            openEditor = false;
            ReadLists(session);
            ImGui.OpenPopup(EditPopup);
        }
        if (!ImGui.BeginPopup(EditPopup))
            return;
        // Escape in a picker's list closes only the list (Picker).
        var pickerWasOpen = pickerOpen;
        pickerOpen = false;
        if (!pickerWasOpen && ImGui.IsWindowFocused())
            closeOnEscape();
        if (ImGui.GetTime() - listsRead >= ListsEvery)
            ReadLists(session);
        var scale = Theme.Current.Metrics.Scale;
        var labels = Math.Max(ImGui.CalcTextSize("Collection").X, Math.Max(ImGui.CalcTextSize("Design").X, ImGui.CalcTextSize("Profile").X)) + 8 * scale;
        var field = 220 * scale;
        Ui.SectionHeader(editNew ? "New preset" : "Edit preset");
        var left = ImGui.GetCursorPosX();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Theme.Current.Palette.Muted, "Name");
        ImGui.SameLine(left + labels);
        if (ImGui.IsWindowAppearing())
            ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(field);
        ImGui.InputTextWithHint("##preset-name", "First Last", ref editName, MaxName);
        Ui.Tooltip("A player-style name: two words, each capitalised. Not your own character's name.");
        Picker("Collection", "##preset-collection", "Search collections", "Penumbra", penumbra, collections, ref editCollection, ref collectionSearch, labels, field);
        Picker("Design", "##preset-design", "Search designs", "Glamourer", glamourer, designs, ref editDesign, ref designSearch, labels, field);
        Picker("Profile", "##preset-profile", "Search profiles", "Customize+", customizePlus, profiles, ref editProfile, ref profileSearch, labels, field);
        ImGui.Spacing();
        if (Ui.PrimaryButton("Save##preset-save", FontAwesomeIcon.Save))
        {
            editError = roster.SavePreset(new PartnerPreset(editId, editName, editCollection, editDesign, editProfile));
            if (editError == null)
                ImGui.CloseCurrentPopup();
        }
        ImGui.SameLine();
        if (ImGui.Button("Cancel##preset-cancel"))
            ImGui.CloseCurrentPopup();
        if (editError != null)
        {
            // Wrapped to the fields' width: the popup sizes itself to its widest line.
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + labels + field);
            ImGui.TextColored(Theme.Current.Palette.Warning, editError);
            ImGui.PopTextWrapPos();
        }
        ImGui.EndPopup();
    }

    /// <summary>
    /// A link's dropdown (Instant Edit's <c>Picker</c>): a search box, None, then the plugin's list; disabled while the plugin isn't loaded.
    /// Escape closes the open list only.
    /// </summary>
    private void Picker(string label, string id, string hint, string plugin, bool available, IReadOnlyList<PartnerLink> list, ref PartnerLink? link,
        ref string search, float labels, float field)
    {
        var left = ImGui.GetCursorPosX();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Theme.Current.Palette.Muted, label);
        ImGui.SameLine(left + labels);
        ImGui.SetNextItemWidth(field);
        var preview = link == null ? "None" : available && Listed(list, link.Id) == null ? link.Name + " (missing)" : link.Name;
        ImGui.BeginDisabled(!available);
        if (ImGui.BeginCombo(id, preview, ImGuiComboFlags.HeightLarge))
        {
            pickerOpen = true;
            closeOnEscape();
            if (ImGui.IsWindowAppearing())
            {
                search = string.Empty;
                ImGui.SetKeyboardFocusHere();
            }
            Ui.SearchBox(id + "-search", ref search, hint);
            if (ImGui.Selectable("None##none", link == null))
                link = null;
            foreach (var item in list)
            {
                if (search.Length > 0 && !item.Name.Contains(search, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (ImGui.Selectable($"{item.Name}##{item.Id:N}", link?.Id == item.Id))
                    link = item;
            }
            ImGui.EndCombo();
        }
        ImGui.EndDisabled();
        if (!available)
            Ui.Tooltip($"{plugin} isn't loaded, or this version isn't supported.");
    }
}
