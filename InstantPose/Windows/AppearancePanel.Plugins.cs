using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using InstantPose.Game;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The Appearance window's plugin panels and route (P7.8), Brio's layout (<c>UI/Controls/Editors/AppearanceEditorCommon.cs</c>, lines 48 to 273:
/// a searchable list per plugin with a way back) and Ktisis's (<c>Interface/Components/Chara/PluginDataEditorTab.cs</c>, lines 67 to 225: the
/// Customize+, Penumbra and Glamourer pickers on one tab), GPL-3.0. A Penumbra collection (on our spawns only), a Glamourer design and a
/// Customize+ profile, each put on at the pick through <see cref="ActorLinks"/>; "Back to before" takes Instant Pose's change off. On your
/// GPose character a warning says your real plugin state changes until GPose ends. Then the route switch (memory or plugins) with what each
/// edit goes to, and the changes recorded to put back. The plugins' lists are read when the section shows and every few seconds.
/// </summary>
internal sealed partial class AppearancePanel
{
    private const double PluginListsEvery = 5;

    private double pluginListsRead = double.MinValue;
    private bool penumbraOn, glamourerOn, customizePlusOn;
    private IReadOnlyList<PartnerLink> collectionList = [], designList = [], profileList = [];
    private string collectionSearch = string.Empty, designSearch = string.Empty, profileSearch = string.Empty;

    private void DrawPlugins(PoseSession session, int index)
    {
        var links = session.Links;
        var (resolved, refused) = links.Resolve(index);
        if (resolved is not { } actor)
        {
            Ui.Banner("appearance-plugins-refused", Severity.Info, refused ?? "This actor can't be changed.");
            return;
        }
        if (ImGui.GetTime() - pluginListsRead >= PluginListsEvery)
            ReadPluginLists(session);
        var spawn = session.Spawns.Views.FirstOrDefault(view => view.Actor.ObjectIndex == index && view.Actor.Address == actor.Address);
        var identity = session.LinkGame.Identity(actor);
        if (spawn != null)
            Ui.HintWrapped("A spawned actor: what you pick here is removed with it when it's deleted or GPose ends.");
        else if (identity is { You: true })
            Ui.Banner("appearance-plugins-you", Severity.Warning, ActorLinks.YouWarning);
        else if (identity is { } who)
            Ui.HintWrapped($"Glamourer and Customize+ keep this actor's state under {ShownNames.Identity(who.Name, session.HidePlayerNames)}: a change here changes it " +
                           "for that player too, until GPose ends.");
        else
            Ui.HintWrapped("Glamourer and Customize+ can't link this actor to a player, so their pickers are off for it.");
        var records = links.RecordsOf(index);
        var glamourer = records.FirstOrDefault(record => record.Plugin == LinkPlugin.Glamourer);
        var customizePlus = records.FirstOrDefault(record => record.Plugin == LinkPlugin.CustomizePlus);

        Ui.SectionHeader("Penumbra collection");
        if (spawn == null)
            Ui.HintWrapped(ActorLinks.PenumbraRefused);
        else if (PluginPicker("##appearance-collection", "Search collections", spawn.Collection, penumbraOn, "Penumbra", collectionList, ref collectionSearch,
                     out var collection))
            problem = links.SetCollection(index, collection);
        if (spawn is { Mcdf: not null })
            Ui.HintWrapped("The MCDF's files stay on until this actor is deleted, so another collection won't show.");

        var plugged = spawn != null || identity != null;
        Ui.SectionHeader("Glamourer design");
        using (Ui.Disabled(!plugged))
            if (PluginPicker("##appearance-design", "Search designs", spawn != null ? spawn.Design : glamourer?.Picked ?? (glamourer != null ? "(toggles only)" : null),
                    glamourerOn, "Glamourer", designList, ref designSearch, out var design))
                problem = links.SetDesign(index, design);

        Ui.SectionHeader("Customize+ profile");
        using (Ui.Disabled(!plugged))
            if (PluginPicker("##appearance-profile", "Search profiles", spawn != null ? spawn.Profile : customizePlus?.Picked, customizePlusOn, "Customize+",
                    profileList, ref profileSearch, out var profile))
                problem = links.SetProfile(index, profile);
        if (spawn == null && plugged)
            Ui.HintWrapped("Customize+ keeps one temporary profile per player: one another plugin put on this player is replaced, and isn't put back.");

        DrawRoute(session, index);

        if (records.Count == 0)
            return;
        Ui.SectionHeader("To restore", "Restored when GPose ends, on unload, zone change or logout, or when the actor is gone.");
        foreach (var record in records)
        {
            var parts = new List<string>();
            if (record.Picked != null)
                parts.Add(record.Picked);
            if (record.Toggles != LookFields.None)
                parts.Add(ActorLook.Describe(record.Toggles));
            // A spawn of ours with its own identity is kept under its own name ("Pose N" or its preset's), not a player's.
            var whose = record.Identity.You ? "you"
                : record.Identity.Name == spawn?.Name ? record.Identity.Name
                : ShownNames.Identity(record.Identity.Name, session.HidePlayerNames);
            ImGui.TextUnformatted($"{ActorLinks.Name(record.Plugin)}: {whose}{(parts.Count > 0 ? $" ({string.Join("; ", parts)})" : string.Empty)}");
        }
        if (Ui.IconTextButton(FontAwesomeIcon.Undo, "Restore all##appearance-plugins-revert", "Restore every Glamourer and Customize+ change made for this actor, newest first."))
            problem = links.Revert(index);
    }

    /// <summary>The route switch, with what each edit goes to on the plugins route.</summary>
    private void DrawRoute(PoseSession session, int index)
    {
        var links = session.Links;
        Ui.SectionHeader("Route", "Where this actor's look edits go.");
        var route = links.RouteOf(index);
        if (ImGui.RadioButton("Memory##appearance-route-memory", route == LookRoute.Memory) && route != LookRoute.Memory)
            problem = links.SetRoute(index, LookRoute.Memory);
        Ui.Tooltip("Write the look into game memory: only this GPose actor, only on your screen; no plugin state changes.");
        ImGui.SameLine();
        if (ImGui.RadioButton("Plugins##appearance-route-plugins", route == LookRoute.Plugins) && route != LookRoute.Plugins)
            problem = links.SetRoute(index, LookRoute.Plugins);
        Ui.Tooltip("Edits Glamourer can hold go through Glamourer and are restored when GPose ends; the rest stay on memory.");
        if (!ImGui.BeginTable("appearance-route", 3, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.RowBg))
            return;
        ImGui.TableSetupColumn("Edit");
        ImGui.TableSetupColumn("On plugins");
        ImGui.TableSetupColumn("Why");
        ImGui.TableHeadersRow();
        foreach (var (edit, where, why) in ActorLinks.Capabilities)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(edit);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(where);
            ImGui.TableNextColumn();
            ImGui.TextWrapped(why);
        }
        ImGui.EndTable();
        Ui.Hint("Customize+ scales bones: it takes none of these edits.");
    }

    private void ReadPluginLists(PoseSession session)
    {
        pluginListsRead = ImGui.GetTime();
        penumbraOn = session.Collections.Available;
        glamourerOn = session.Looks.Available;
        customizePlusOn = session.Profiles.Available;
        collectionList = penumbraOn ? session.Collections.List() : [];
        designList = glamourerOn ? session.Looks.Designs() : [];
        profileList = customizePlusOn ? session.Profiles.List() : [];
    }

    /// <summary>
    /// A plugin's list (the preset editor's picker): a search box, "Back to before" (a null pick), then the plugin's list; off while the plugin
    /// isn't there. Escape closes the open list only. Whether something was picked.
    /// </summary>
    private bool PluginPicker(string id, string hint, string? current, bool available, string plugin, IReadOnlyList<PartnerLink> list, ref string search,
        out PartnerLink? picked)
    {
        picked = null;
        var clicked = false;
        ImGui.SetNextItemWidth(280 * Theme.Current.Metrics.Scale);
        using (Ui.Disabled(!available))
        {
            if (ImGui.BeginCombo(id, available ? current ?? "As before" : $"{plugin} isn't loaded", ImGuiComboFlags.HeightLarge))
            {
                closeOnEscape();
                if (ImGui.IsWindowAppearing())
                {
                    search = string.Empty;
                    ImGui.SetKeyboardFocusHere();
                }
                Ui.SearchBox(id + "-search", ref search, hint);
                if (ImGui.Selectable("Back to before##before", current == null))
                    clicked = true;
                foreach (var item in list)
                {
                    if (search.Length > 0 && !item.Name.Contains(search, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (ImGui.Selectable($"{item.Name}##{item.Id:N}", item.Name == current))
                    {
                        picked = item;
                        clicked = true;
                    }
                }
                ImGui.EndCombo();
            }
        }
        return clicked;
    }
}
