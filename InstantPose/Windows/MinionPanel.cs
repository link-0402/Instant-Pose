using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using InstantPose.Game;
using InstantPose.Posing;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>The same picker and variant controls beside Studio set and in the prop catalogue and inspector.</summary>
internal sealed class MinionPanel(Configuration config, Action save, Action closeOnEscape)
{
    private static readonly string[] Categories = ["Environment", "Props"];
    private static readonly string[] AllTab = ["All"];
    private int filter = 1;
    private bool all;
    private string search = string.Empty;
    private MinionEntry? picked;
    private string? problem;

    public void World(PoseSession session, string? held)
    {
        Ui.SectionHeader("Custom props");
        if (Picker(session, held) is { } placed)
            problem = placed.Problem;
        if (problem != null)
            Ui.HintWrapped(problem);
        foreach (var prop in session.Props.Views)
        {
            if (prop.Minion == null)
                continue;
            ImGui.PushID(prop.Id);
            if (ImGui.CollapsingHeader($"{prop.Label}###custom-prop", ImGuiTreeNodeFlags.DefaultOpen))
            {
                var locked = held ?? session.HeldBy(Together.SceneKind.Prop, prop.Id);
                using var disabled = Ui.Disabled(locked != null);
                if (Ui.IconTextButton(FontAwesomeIcon.Trash, "Remove prop", locked, enabled: locked == null))
                    problem = session.Props.Delete(prop.Id);
                else
                    Options(session, prop);
            }
            ImGui.PopID();
        }
    }

    public (PropView? Prop, string? Problem)? Picker(PoseSession session, string? held = null)
    {
        var catalog = session.Minions;
        var refusal = catalog.Refusal;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##minion-mod", picked?.Label ?? "Choose a minion mod", ImGuiComboFlags.HeightLarge))
        {
            closeOnEscape();
            if (ImGui.IsWindowAppearing())
            {
                all = false;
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
            Ui.Tooltip("Search installed Penumbra mods and update both categories.");
            if (ImGui.IsWindowAppearing())
                ImGui.SetKeyboardFocusHere();
            ImGui.SetNextItemWidth(-1);
            Ui.SearchBox("##minion-search", ref search, "Search mods, authors or minions");
            string? why = null;
            var entries = all ? catalog.BrowseAll(out why) : catalog.Saved;
            if (all && entries != null && Ui.IconTextButton(FontAwesomeIcon.SyncAlt, "Refresh mods"))
            {
                catalog.Refresh();
                picked = null;
            }
            if (why != null)
                Ui.HintWrapped(why);
            else if (entries == null)
                Ui.Hint(all ? "Reading installed mods" : "Loading saved list");
            else if (entries.Count == 0)
                Ui.HintWrapped(all ? "No supported minion replacements found in Penumbra." : "Choose All to find installed minion mods.");
            else
            {
                var matched = 0;
                foreach (var entry in entries)
                {
                    var source = entry.Choice.Source;
                    var category = Category(source);
                    if (!all && filter != category)
                        continue;
                    if (!entry.Label.Contains(search, StringComparison.OrdinalIgnoreCase) && !source.Author.Contains(search, StringComparison.OrdinalIgnoreCase))
                        continue;
                    ImGui.PushID(matched++);
                    if (ImGui.Selectable(entry.Label, source == picked?.Choice.Source))
                        picked = entry;
                    Ui.Tooltip($"{source.Name} · {source.Version}\n{source.Author}\n{Categories[category]} · Replaces {entry.Name}");
                    ImGui.PopID();
                }
                if (matched == 0)
                    Ui.HintWrapped(!all && filter == 0 ? "No matching environments. Pick a mod under All and set its category to Environment." : "No matches.");
            }
            ImGui.EndCombo();
        }
        if (picked != null)
            DrawCategory(picked.Choice.Source);
        var blocked = held ?? refusal ?? (session.Props.Count >= PropSpawns.MaxProps ? PropSpawns.Full : null);
        var place = Ui.IconTextButton(FontAwesomeIcon.Cube, "Place prop", blocked ?? "Place around your character, facing the same way.",
            enabled: blocked == null && picked != null);
        Ui.HelpTip("Each click adds a copy. Move or scale it under Props. Each GPose Together member needs the same mod version. Use Hide the zone under Void to clear scenery.");
        if (refusal != null)
            Ui.HintWrapped(refusal);
        if (!place || picked == null || blocked != null)
            return null;
        if (session.StudioOrigin() is not { } origin)
            return (null, StudioSets.NoSubject);
        return session.Props.PlaceMinion(picked.Choice, picked.Label, new ActorTransform(origin.Position, ScenePlacement.Turn(origin.Yaw), Vector3.One));
    }

    private int Category(MinionSource source) => config.MinionEnvironments.Contains(source.CategoryKey()) ? 0 : 1;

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

    public void Options(PoseSession session, PropView prop)
    {
        if (prop.Minion is not { } choice)
            return;
        DrawCategory(choice.Source);
        var props = session.Props;
        var loaded = props.Loaded(prop.Id);
        if (prop.Problem != null)
        {
            Ui.HintWrapped(prop.Problem);
            if (Ui.IconTextButton(FontAwesomeIcon.SyncAlt, "Refresh and retry"))
            {
                session.Minions.Refresh();
                props.Retry(prop.Id);
            }
        }
        else if (prop.Reloading)
            Ui.Hint("Loading minion prop");
        else if (prop.Hidden)
            Ui.Hint("Hidden in Props");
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
