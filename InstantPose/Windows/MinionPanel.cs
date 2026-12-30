using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using InstantPose.Game;
using InstantPose.Posing;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>Custom props in the Props catalogue and the selected prop's mod options.</summary>
internal sealed class MinionPanel(Configuration config, Action save, Action closeOnEscape)
{
    private static readonly string[] Categories = ["Environment", "Props"];
    private static readonly string[] AllTab = ["All"];
    private readonly MinionCategoryBatch batch = new();
    private readonly List<MinionEntry> matches = [];
    private int filter = 1;
    private bool all;
    private string search = string.Empty;
    private MinionEntry? picked;

    public (PropView? Prop, string? Problem)? Picker(PoseSession session)
    {
        var catalog = session.Minions;
        var refusal = catalog.Refusal;
        var scale = Theme.Current.Metrics.Scale;
        ImGui.SetNextItemWidth(-1);
        ImGui.SetNextWindowSizeConstraints(new Vector2(520 * scale, 0), new Vector2(680 * scale, 520 * scale));
        if (ImGui.BeginCombo("##minion-mod", picked?.Label ?? "Choose a minion mod", ImGuiComboFlags.HeightLarge))
        {
            closeOnEscape();
            if (ImGui.IsWindowAppearing())
            {
                all = false;
                batch.Clear();
                search = string.Empty;
                if (picked != null)
                    filter = Category(picked.Choice.Source);
            }
            var tab = all ? -1 : filter;
            if (Ui.TabStrip("minion-filter", Categories, ref tab))
            {
                filter = tab;
                all = false;
            }
            ImGui.SameLine();
            ImGui.SetCursorPosX(MathF.Max(ImGui.GetCursorPosX(), ImGui.GetContentRegionMax().X - UiHelpers.ButtonWidth(AllTab[0])));
            var side = all ? 0 : -1;
            if (Ui.TabStrip("minion-all", AllTab, ref side))
                all = true;
            Ui.Tooltip("Find installed minion mods and organize several at once.");
            if (ImGui.IsWindowAppearing())
                ImGui.SetKeyboardFocusHere();
            ImGui.SetNextItemWidth(-1);
            Ui.SearchBox("##minion-search", ref search, "Search mods, authors or minions");
            string? why = null;
            var entries = all ? catalog.BrowseAll(out why) : catalog.Saved;
            if (all)
            {
                if (entries != null && Ui.IconTextButton(FontAwesomeIcon.SyncAlt, "Refresh mods",
                        batch.Count > 0 ? "Save or clear your selection before refreshing." : null, enabled: batch.Count == 0))
                {
                    catalog.Refresh();
                    picked = null;
                }
                else if (why != null)
                    Ui.HintWrapped(why);
                else if (entries == null)
                    Ui.Hint("Reading installed mods");
                else if (entries.Count == 0)
                    Ui.HintWrapped("No supported minion replacements found in Penumbra.");
                else
                    DrawBatch(entries);
                ImGui.EndCombo();
                return null;
            }
            if (entries == null)
                Ui.Hint("Loading saved list");
            else if (entries.Count == 0)
                Ui.HintWrapped("Choose All to find installed minion mods.");
            else
            {
                var matched = 0;
                foreach (var entry in entries)
                {
                    var source = entry.Choice.Source;
                    var category = Category(source);
                    if (filter != category || !entry.Matches(search))
                        continue;
                    ImGui.PushID(matched++);
                    if (ImGui.Selectable(entry.Label, source == picked?.Choice.Source))
                        picked = entry;
                    Ui.Tooltip($"{source.Name} · {source.Version}\n{source.Author}\n{Categories[category]} · Replaces {entry.Name}");
                    ImGui.PopID();
                }
                if (matched == 0)
                    Ui.HintWrapped(filter == 0 ? "No matching environments. Open All to categorize minion mods." : "No matches.");
            }
            ImGui.EndCombo();
        }
        if (picked != null)
            DrawCategory(picked.Choice.Source);
        var blocked = refusal ?? (session.Props.Count >= PropSpawns.MaxProps ? PropSpawns.Full : null);
        var place = Ui.IconTextButton(FontAwesomeIcon.Cube, "Place prop", blocked ?? "Place around your character, facing the same way.",
            enabled: blocked == null && picked != null);
        Ui.HelpTip("Each click adds a copy. Move or scale it under Props. Each GPose Together member needs the same mod version. Use Hide the zone in World under Scenery to clear the area.");
        if (refusal != null)
            Ui.HintWrapped(refusal);
        if (!place || picked == null || blocked != null)
            return null;
        if (session.StudioOrigin() is not { } origin)
            return (null, StudioSets.NoSubject);
        return session.Props.PlaceMinion(picked.Choice, picked.Label, new ActorTransform(origin.Position, ScenePlacement.Turn(origin.Yaw), Vector3.One));
    }

    private int Category(MinionSource source) => config.MinionEnvironments.Contains(source.CategoryKey()) ? 0 : 1;

    private void DrawBatch(IReadOnlyList<MinionEntry> entries)
    {
        matches.Clear();
        foreach (var entry in entries)
            if (entry.Matches(search))
                matches.Add(entry);

        ImGui.SameLine();
        if (Ui.IconTextButton(FontAwesomeIcon.CheckSquare, "Select matches", "Keep previous selections and add every match.", enabled: matches.Count > 0))
            batch.SelectMatches(matches, config.MinionEnvironments);
        ImGui.SameLine();
        if (Ui.IconTextButton(FontAwesomeIcon.Times, "Clear", "Uncheck all entries and discard pending changes.", enabled: batch.Count > 0))
            batch.Clear();

        Ui.HintWrapped("Changing a category checks that row. Selections carry across searches.");
        if (matches.Count == 0)
            Ui.Hint("No matches.");
        else if (ImGui.BeginTable("minion-batch", 2, ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingFixedFit,
                     new Vector2(0, 9 * ImGui.GetFrameHeightWithSpacing())))
        {
            ImGui.TableSetupColumn("Minion mod", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Category", ImGuiTableColumnFlags.WidthFixed, UiHelpers.ButtonWidth(Categories[0]) + UiHelpers.ButtonWidth(Categories[1]));
            foreach (var i in UiHelpers.RowsInView(matches.Count))
            {
                var entry = matches[i];
                var source = entry.Choice.Source;
                var key = source.CategoryKey();
                var selected = batch.TryGet(key, out var environment);
                var category = selected ? (environment ? 0 : 1) : Category(source);
                ImGui.PushID(i);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                if (Ui.Checkbox(entry.Label, ref selected))
                {
                    if (selected)
                        batch.Set(key, category == 0);
                    else
                        batch.Remove(key);
                }
                Ui.Tooltip($"{source.Name} · {source.Version}\n{source.Author} · Replaces {entry.Name}");
                ImGui.TableNextColumn();
                if (Ui.TabStrip("category", Categories, ref category))
                    batch.Set(key, category == 0);
                ImGui.PopID();
            }
            ImGui.EndTable();
        }

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted($"Set {batch.Count} selected to");
        using (Ui.Disabled(batch.Count == 0))
            for (var i = 0; i < Categories.Length; i++)
            {
                ImGui.SameLine();
                if (ImGui.Button(Categories[i]))
                    batch.SetAll(i == 0);
                Ui.Tooltip($"Set every checked entry, including hidden matches, to {Categories[i]}.");
            }
        if (Ui.PrimaryButton("Save categories", FontAwesomeIcon.Check, enabled: batch.Count > 0))
        {
            batch.Apply(config.MinionEnvironments, save);
            ImGui.CloseCurrentPopup();
        }
        Ui.Tooltip("Save the checked categories in your library. The scene stays unchanged.");
        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
        {
            batch.Clear();
            ImGui.CloseCurrentPopup();
        }
    }

    private void DrawCategory(MinionSource source)
    {
        Ui.Label("Category");
        ImGui.SetNextItemWidth(-1);
        var current = Category(source);
        if (ImGui.BeginCombo("##minion-category", Categories[current]))
        {
            closeOnEscape();
            for (var i = 0; i < Categories.Length; i++)
                if (ImGui.Selectable(Categories[i], current == i) && current != i)
                {
                    if (i == 0)
                        config.MinionEnvironments.Add(source.CategoryKey());
                    else
                        config.MinionEnvironments.Remove(source.CategoryKey());
                    save();
                }
            ImGui.EndCombo();
        }
        Ui.Tooltip("Saved in your library for this mod and minion, across all copies.");
    }

    public void Options(PoseSession session, PropView prop, bool locked)
    {
        if (prop.Minion is not { } choice)
            return;
        var props = session.Props;
        if (prop.Problem != null)
        {
            Ui.HintWrapped(prop.Problem);
            if (Ui.IconTextButton(FontAwesomeIcon.SyncAlt, "Refresh and retry", enabled: !locked))
            {
                session.Minions.Refresh();
                props.Retry(prop.Id);
            }
        }
        else if (prop.Reloading)
            Ui.Hint("Loading minion prop");
        else if (prop.Hidden)
            Ui.Hint("Hidden in Props");
        if (!UiHelpers.Section("prop-mod-options", "Mod options", defaultOpen: true))
            return;
        using var disabled = Ui.Disabled(locked);
        DrawCategory(choice.Source);
        var loaded = props.Loaded(prop.Id);
        if (loaded?.Mod is not { } mod)
            return;
        Ui.HintWrapped($"{mod.Author} · {loaded.Name}");
        var selections = choice.Options;
        if (selections.Length != mod.Groups.Count || mod.Groups.Where((group, i) => !group.Accepts(selections[i])).Any())
        {
            if (ImGui.Button("Restore default options"))
                props.SetOptions(prop.Id, choice with { Options = mod.Defaults(loaded.Monster, loaded.Body) });
            return;
        }
        for (var i = 0; i < mod.Groups.Count; i++)
        {
            var group = mod.Groups[i];
            if (!mod.Relevant(i, loaded.Monster, loaded.Body) || !group.Multi && group.Options.Count == 1)
                continue;
            ImGui.PushID(i);
            Ui.HintWrapped(group.Name);
            var value = selections[i];
            if (group.Multi)
            {
                for (var j = 0; j < group.Options.Count; j++)
                {
                    var bit = 1u << j;
                    var on = (value & bit) != 0;
                    if (Ui.Checkbox($"{group.Options[j]}##option-{j}", ref on))
                        value ^= bit;
                }
            }
            else
            {
                ImGui.SetNextItemWidth(-1);
                if (ImGui.BeginCombo("##option", group.Options[(int)value], ImGuiComboFlags.HeightLarge))
                {
                    closeOnEscape();
                    for (var j = 0; j < group.Options.Count; j++)
                        if (ImGui.Selectable($"{group.Options[j]}##option-{j}", value == j))
                            value = (uint)j;
                    ImGui.EndCombo();
                }
            }
            ImGui.PopID();
            if (value != selections[i] && session.HeldBy(Together.SceneKind.Prop, prop.Id) == null)
            {
                uint[] next = [.. selections];
                next[i] = value;
                props.SetOptions(prop.Id, choice with { Options = next });
            }
        }
    }
}
