using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures;
using InstantPose.Game;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The Appearance window's NPC library (P7.6, row 157), after Brio's <c>UI/Controls/Selectors/NpcSelector.cs</c> (the kinds to show, the search by
/// name, row id and model id, the icons of mounts, minions and ornaments) and Ktisis's NPC import (<c>Interface/Components/Chara/CharaImportUI.cs</c>,
/// GPL-3.0: what to take, and no apply on a pick, its <c>ImportNpcApplyOnSelect</c> default): the list of <see cref="NpcSheets"/> under a list
/// clipper, the kinds and the parts to take as switches, and Apply, one <see cref="ActorAppearances.Set"/> asking for exactly the parts taken
/// that the NPC has (<see cref="NpcApply"/>). A refusal is the window's warning; Revert puts the actor back. Nothing is saved.
/// </summary>
internal sealed partial class AppearancePanel
{
    private string npcSearch = string.Empty;
    private NpcKinds npcKinds = NpcKinds.All;
    private NpcParts npcParts = NpcParts.All;
    private (string Search, NpcKinds Kinds, int Count)? npcFoundFor;
    private NpcEntry[] npcFound = [];
    private NpcEntry? npcPicked;

    private static readonly (NpcParts Parts, string Label, string Help)[] NpcPresets =
    [
        (NpcParts.All, "All", "Everything the NPC has."),
        (NpcParts.Customize, "Appearance", "Hair, face and body (with the model id); the gear left as it is."),
        (NpcParts.Equipment, "Equipment", "Gear, accessories and weapons; the appearance left as it is."),
    ];

    private void DrawNpc(PoseSession session, int index, bool redrawing)
    {
        LookRead? read = null;
        if (!redrawing)
        {
            if (GearRefused(session, index) is { } why)
            {
                Ui.Banner("appearance-npc-refused", Severity.Info, why);
                return;
            }
            read = session.Appearances.Read(index);
        }
        var sheets = session.NpcSheet;
        if (sheets.Load() is not { } all)
        {
            Ui.Hint("Reading the NPCs...");
            return;
        }
        if (sheets.Problem is { } broken)
            Ui.Banner("appearance-npc-sheets", Severity.Warning, $"Part of the NPC data couldn't be read: {broken}");
        Ui.HintWrapped("Pick an NPC, choose what to take, then Apply. Unnamed battle NPCs show as B: and their row.");

        foreach (var kind in NpcCatalog.Kinds)
        {
            if (kind != NpcKind.Battle)
                ImGui.SameLine();
            var on = (npcKinds & NpcCatalog.Bit(kind)) != 0;
            if (ImGui.Checkbox($"{NpcCatalog.KindName(kind)}s##appearance-npc-kind-{kind}", ref on))
                npcKinds = on ? npcKinds | NpcCatalog.Bit(kind) : npcKinds & ~NpcCatalog.Bit(kind);
        }
        Ui.Label("Take", "What the NPC gives this actor. A part the NPC doesn't have (a monster's hair, an empty gear set) is left as it is.");
        foreach (var part in NpcApply.Each)
        {
            if (part != NpcApply.Each[0])
                ImGui.SameLine();
            var on = (npcParts & part) != 0;
            if (ImGui.Checkbox($"{NpcApply.Name(part)}##appearance-npc-part-{part}", ref on))
                npcParts = on ? npcParts | part : npcParts & ~part;
        }
        foreach (var (parts, label, help) in NpcPresets)
        {
            if (parts != NpcPresets[0].Parts)
                ImGui.SameLine();
            if (ImGui.SmallButton($"{label}##appearance-npc-preset"))
                npcParts = parts;
            Ui.Tooltip(help);
        }

        var scale = Theme.Current.Metrics.Scale;
        ImGui.SetNextItemWidth(-1);
        Ui.SearchBox("##appearance-npc-search", ref npcSearch, "Search by name, row id or model id");
        if (npcFoundFor != (npcSearch, npcKinds, all.Count))
        {
            npcFoundFor = (npcSearch, npcKinds, all.Count);
            npcFound = [.. NpcCatalog.Search(all, npcSearch, npcKinds)];
        }
        Ui.Hint(npcFound.Length == 1 ? "1 NPC" : $"{npcFound.Length} NPCs");
        var size = new Vector2(ImGui.GetTextLineHeight());
        if (ImGui.BeginChild("##appearance-npc-list", new Vector2(0, MathF.Max(ImGui.GetContentRegionAvail().Y - ImGui.GetFrameHeightWithSpacing() * 2, 160 * scale)), true))
        {
            var clipper = ImGui.ImGuiListClipper();
            try
            {
                clipper.Begin(npcFound.Length, -1);
                while (clipper.Step())
                    for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                        if (NpcRow(npcFound[i], i, size))
                            npcPicked = npcFound[i];
                clipper.End();
            }
            finally
            {
                clipper.Destroy();
            }
        }
        ImGui.EndChild();

        // Null while a redraw is under way: Apply waits.
        var drawn = read?.Drawn;
        var asked = npcPicked != null ? NpcApply.Mask(npcParts, npcPicked.Look, npcPicked.Kind) : LookFields.None;
        var tooltip = npcPicked == null ? "Pick an NPC first."
            : asked == LookFields.None ? $"{npcPicked.Label} has none of {NpcApply.Describe(npcParts)}."
            : $"Gives this actor {npcPicked.Label}'s {NpcApply.Describe(npcParts)}: {ActorLook.Describe(asked)}. Only this actor in this GPose; Revert restores it.";
        if (Ui.IconTextButton(FontAwesomeIcon.Check, "Apply##appearance-npc-apply", tooltip, enabled: npcPicked != null && drawn != null && asked != LookFields.None)
            && npcPicked != null && drawn != null)
        {
            var (target, fields) = NpcApply.Target(drawn, npcPicked.Look, npcParts, npcPicked.Kind);
            problem = session.Appearances.Set(index, target, fields).Problem;
        }
        ImGui.SameLine();
        Ui.Hint(npcPicked == null ? "No NPC picked." : $"{npcPicked.Label} ({NpcCatalog.KindName(npcPicked.Kind)} {npcPicked.Id}, model {npcPicked.Look.ModelId})");
    }

    /// <summary>One row: the icon where the sheets give one, the label, and the kind, row and model in the tooltip.</summary>
    private bool NpcRow(NpcEntry entry, int row, Vector2 size)
    {
        ImGui.PushID(row);
        // A missing icon file would throw from GetFromGameIcon, every frame.
        if (entry.Icon != 0 && textures.TryGetFromGameIcon(new GameIconLookup(entry.Icon), out var icon))
            ImGui.Image(icon.GetWrapOrEmpty().Handle, size);
        else
            ImGui.Dummy(size);
        ImGui.SameLine();
        var clicked = ImGui.Selectable($"{entry.Label}##npc", npcPicked == entry);
        Ui.Tooltip($"{NpcCatalog.KindName(entry.Kind)} {entry.Id}, model {entry.Look.ModelId}. Has: {NpcHas(entry.Look)}. Click to pick it.");
        ImGui.PopID();
        return clicked;
    }

    /// <summary>The parts an NPC's look has, for the tooltips.</summary>
    private static string NpcHas(NpcLook look) => string.Join(", ", new[]
    {
        "model",
        look.Customize != null ? "customize" : null,
        look.Gear != null ? "gear" : null,
        look.Weapons != null ? "weapons" : null,
    }.OfType<string>());
}
