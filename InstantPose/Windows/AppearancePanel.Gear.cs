using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures;
using InstantPose.Game;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The Appearance window's gear editor (P7.4, rows 154 and 162), Ktisis's layout (<c>Interface/Components/Chara/EquipmentEditorTab.cs</c> with
/// <c>Types/EquipInfo.cs</c> and <c>Types/WeaponInfo.cs</c>, GPL-3.0): two columns, the main hand and head to feet on the left, the off hand and
/// the accessories on the right, then the two glasses. Each slot shows its item's icon (a click opens the item list, a right click empties the
/// slot), its name, its ids typed by hand (set on Enter) and its two dyes (a click opens the Stain sheet's list, a right click takes the dye
/// off). The hat, visor and Viera ears toggles sit on the head's row and the weapons' on the main hand's, after Brio's
/// <c>UI/Controls/Editors/GearEditor.cs</c> (GPL-3.0), and above the slots Brio's four quick states (<see cref="GearStates"/>), labelled for
/// this actor in this GPose. The item list is <see cref="GearCatalog"/>'s for the slot, searched by name or ids, under a list clipper. Each
/// change is one <see cref="ActorAppearances.Set"/> asking for exactly its part, the toggles of an actor on the plugins route going to Glamourer
/// instead (<see cref="PoseSession.SetLook"/>, P7.8); a refusal is the window's warning. Nothing is saved and nothing
/// reaches the server: no gearset, glamour plate or inventory call of any kind.
/// </summary>
internal sealed partial class AppearancePanel
{
    private const string ItemPopup = "appearance-items", StainPopup = "appearance-stains", GlassesPopup = "appearance-glasses";

    // The rows: the left column's slot and the right column's.
    private static readonly int[] LeftSlots = [GearSlot.MainHand, GearSlot.Head, GearSlot.Body, GearSlot.Hands, GearSlot.Legs, GearSlot.Feet];
    private static readonly int[] RightSlots = [GearSlot.OffHand, GearSlot.Ears, GearSlot.Neck, GearSlot.Wrists, GearSlot.RFinger, GearSlot.LFinger];

    // The slots in drawing order: row by row across both columns, or the left column's then the right's in one.
    private static readonly int[] TwoColumnSlots = [.. LeftSlots.Zip(RightSlots).SelectMany(pair => new[] { pair.First, pair.Second })];
    private static readonly int[] OneColumnSlots = [.. LeftSlots, .. RightSlots];

    // The width two columns need, in pixels at 100 %: about 325 each for the widest row.
    private const float TwoColumnWidth = 660;

    private static readonly FontAwesomeIcon[] StateIcons = [FontAwesomeIcon.Eraser, FontAwesomeIcon.UserShield, FontAwesomeIcon.LowVision, FontAwesomeIcon.UserNinja];

    private static readonly string[] StateHelp =
    [
        "Every gear slot empty, the Emperor's weapons in both hands, no glasses.",
        "Smallclothes on head to feet, the accessories empty, the Emperor's weapons in both hands, no glasses.",
        "Invisible pieces on head and body, the Emperor's elsewhere, no glasses; the weapons left as they are.",
        "The Emperor's new clothes in every slot and both hands, no glasses.",
    ];

    // The whole look as last read, shown while a redraw is under way.
    private ActorLook? shownLook;

    // The popups' slot, stain channel and glasses slot, their searches, and the items found for the slot and search.
    private int listSlot, stainChannel, glassesSlot;
    private string itemSearch = string.Empty, stainSearch = string.Empty, glassesSearch = string.Empty;
    private (int Slot, string Search, int Count)? foundFor;
    private GearEntry[] found = [];

    /// <summary>Why an actor's gear can't be edited here, or null (a redraw under way isn't a reason: it waits).</summary>
    public static string? GearRefused(PoseSession session, int objectIndex)
    {
        var appearances = session.Appearances;
        if (appearances.Resolve(objectIndex).Problem is { } problem)
            return problem;
        if (appearances.Redrawing(objectIndex) != null)
            return null;
        return appearances.Read(objectIndex) == null ? LookUnread : null;
    }

    private void DrawGear(PoseSession session, int index, bool redrawing)
    {
        LookRead? read = null;
        if (!redrawing)
        {
            if (GearRefused(session, index) is { } why)
            {
                Ui.Banner("appearance-gear-refused", Severity.Info, why);
                return;
            }
            read = session.Appearances.Read(index);
            shownLook = read?.Drawn;
        }
        if (shownLook is not { } look)
        {
            Ui.Hint("Waiting for the actor to be drawn...");
            return;
        }
        var sheets = session.PropSheets;
        if (sheets.Load() == null)
            Ui.Hint("Reading the items...");
        else if (sheets.Problem is { } broken)
            Ui.Banner("appearance-gear-sheets", Severity.Warning, $"Part of the item data couldn't be read: {broken}");
        if (read is { Human: false })
            Ui.HintWrapped("This model isn't a playable race. Changing gear redraws it.");
        // Null while a redraw is under way: the controls wait.
        var drawn = read?.Drawn;
        using (Ui.Disabled(drawn == null))
        {
            DrawQuickStates(session, index, drawn);
            // Two columns where a slot row fits in each (the head's with its toggles and a weapon's three ids are the widest), else one.
            var columns = ImGui.GetContentRegionAvail().X >= TwoColumnWidth * Theme.Current.Metrics.Scale ? 2 : 1;
            if (ImGui.BeginTable("appearance-gear", columns, ImGuiTableFlags.SizingStretchSame))
            {
                // A cell past the last column starts the next row.
                foreach (var slot in columns == 2 ? TwoColumnSlots : OneColumnSlots)
                {
                    ImGui.TableNextColumn();
                    DrawSlot(session, index, look, drawn, slot);
                }
                for (var slot = 0; slot < ActorLook.GlassesSlots; slot++)
                {
                    ImGui.TableNextColumn();
                    DrawGlassesSlot(session, index, look, drawn, slot);
                }
                ImGui.EndTable();
            }
        }
        if (opening != null)
        {
            ImGui.OpenPopup(opening);
            opening = null;
        }
        DrawItems(session, index, look, drawn);
        DrawStains(session, index, look, drawn);
        DrawGlassesList(session, index, look, drawn);
    }

    /// <summary>
    /// Sets the change asking for exactly its part, through the actor's route (<see cref="PoseSession.SetLook"/>: its toggles to Glamourer when
    /// it is on the plugins route, the rest through the setter); a refusal becomes the warning.
    /// </summary>
    private void WriteGear(PoseSession session, int index, (ActorLook Look, LookFields Asked) change)
    {
        var (outcome, refused, _) = session.SetLook(index, change.Look, change.Asked);
        problem = refused ?? outcome?.RefusedNote;
    }

    /// <summary>Brio's four quick states, each one set of its parts, for this actor in this GPose.</summary>
    private void DrawQuickStates(PoseSession session, int index, ActorLook? drawn)
    {
        for (var i = 0; i < GearStates.All.Length; i++)
        {
            var state = GearStates.All[i];
            if (i > 0)
                ImGui.SameLine();
            if (Ui.IconTextButton(StateIcons[i], $"{GearStates.Name(state)}##appearance-state-{i}",
                    $"{StateHelp[i]}\nOnly this actor in this GPose; nothing is saved or sent to the server. Revert restores its gear.") && drawn != null)
                WriteGear(session, index, (GearStates.Apply(drawn, state), GearStates.Mask(state)));
        }
        ImGui.SameLine();
        Ui.Hint("This actor, this GPose.");
    }

    /// <summary>One slot: the item's icon, its name, its ids, its dyes, and on the head's and main hand's rows their toggles.</summary>
    private void DrawSlot(PoseSession session, int index, ActorLook look, ActorLook? drawn, int slot)
    {
        var scale = Theme.Current.Metrics.Scale;
        var weapon = GearSlot.IsWeapon(slot);
        var model = GearEdit.Model(look, slot);
        var entry = session.PropSheets.FindGear(slot, model);
        var name = Named(entry, model, weapon);
        ImGui.PushID($"appearance-slot-{slot}");
        var icon = entry is { Icon: > 0 } ? entry.Icon : GearSlot.FallbackIcons[slot];
        if (SlotButton(icon, new Vector2(40 * scale)))
            OpenItems(slot);
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right) && drawn != null)
            WriteGear(session, index, GearEdit.Unequip(drawn, slot));
        Ui.Tooltip($"{GearSlot.Name(slot)}: {name}. Click for the items; right-click to empty the slot.");
        ImGui.SameLine();
        ImGui.BeginGroup();
        ImGui.TextUnformatted($"{GearSlot.Name(slot)}: {name}");
        DrawIds(session, index, look, drawn, slot);
        var (stain0, stain1) = GearEdit.Stains(look, slot);
        ImGui.SameLine();
        DrawStainButton(session, index, drawn, slot, 0, stain0);
        ImGui.SameLine();
        DrawStainButton(session, index, drawn, slot, 1, stain1);
        // On the plugins route the toggles are Glamourer's: shown and flipped as last sent.
        if (slot == GearSlot.Head)
        {
            var worn = session.Links.AsSent(index, look);
            ImGui.SameLine();
            if (Toggle("hat", FontAwesomeIcon.HatCowboy, worn.HatHidden, worn.HatHidden ? "Hat hidden. Click to show it." : "Hat shown. Click to hide it.") && drawn != null)
                WriteGear(session, index, (drawn with { HatHidden = !worn.HatHidden }, LookFields.HatHidden));
            ImGui.SameLine();
            if (Toggle("visor", FontAwesomeIcon.Mask, worn.VisorToggled, worn.VisorToggled ? "Visor toggled. Click to put it back." : "Visor as worn. Click to toggle it.") && drawn != null)
                WriteGear(session, index, (drawn with { VisorToggled = !worn.VisorToggled }, LookFields.VisorToggled));
            ImGui.SameLine();
            if (Toggle("ears", FontAwesomeIcon.Deaf, worn.VieraEarsHidden,
                    (worn.VieraEarsHidden ? "Viera ears hidden. Click to show them." : "Viera ears shown. Click to hide them.") + "\nOnly a Viera has them.") && drawn != null)
                WriteGear(session, index, (drawn with { VieraEarsHidden = !worn.VieraEarsHidden }, LookFields.VieraEarsHidden));
        }
        else if (slot == GearSlot.MainHand)
        {
            var worn = session.Links.AsSent(index, look);
            ImGui.SameLine();
            if (Toggle("weapons", FontAwesomeIcon.EyeSlash, worn.WeaponHidden,
                    worn.WeaponHidden ? "Weapons hidden (both hands). Click to show them." : "Weapons shown. Click to hide both hands.") && drawn != null)
                WriteGear(session, index, (drawn with { WeaponHidden = !worn.WeaponHidden }, LookFields.WeaponHidden));
        }
        ImGui.EndGroup();
        ImGui.PopID();
    }

    /// <summary>The slot's ids typed by hand (a gear slot's set and variant, a weapon's set, type and variant), set on Enter.</summary>
    private void DrawIds(PoseSession session, int index, ActorLook look, ActorLook? drawn, int slot)
    {
        var width = 56 * Theme.Current.Metrics.Scale;
        ulong? typed;
        bool entered;
        if (GearSlot.IsWeapon(slot))
        {
            var held = look.Weapons[slot - GearSlot.MainHand];
            int set = held.Id, type = held.Type, variant = held.Variant;
            entered = IdBox("##set", ref set, width, "The weapon's model set.");
            ImGui.SameLine();
            entered |= IdBox("##type", ref type, width, "Its type (secondary id): the weapon's body.");
            ImGui.SameLine();
            entered |= IdBox("##variant", ref variant, width, "Its variant.");
            typed = GearModel.Typed(set, type, variant);
        }
        else
        {
            var held = look.Gear[slot];
            int set = held.Id, variant = held.Variant;
            entered = IdBox("##set", ref set, width, "The piece's model set.");
            ImGui.SameLine();
            entered |= IdBox("##variant", ref variant, width, "Its variant (0 to 255).");
            typed = GearModel.Typed(set, variant);
        }
        if (!entered || drawn == null)
            return;
        if (typed is { } model)
            WriteGear(session, index, GearEdit.WithModel(drawn, slot, model));
        else
            problem = GearSlot.IsWeapon(slot) ? "Each weapon id is 0 to 65535." : "The set is 0 to 65535 and the variant 0 to 255.";
    }

    private static bool IdBox(string id, ref int value, float width, string tooltip)
    {
        ImGui.SetNextItemWidth(width);
        var entered = ImGui.InputInt(id, ref value, 0, 0, flags: ImGuiInputTextFlags.EnterReturnsTrue);
        Ui.Tooltip($"{tooltip} Enter sets it.");
        return entered;
    }

    /// <summary>A dye's swatch: a click opens the stains, a right click takes the dye off (Ktisis's).</summary>
    private void DrawStainButton(PoseSession session, int index, ActorLook? drawn, int slot, int channel, byte id)
    {
        var stain = session.PropSheets.Stain(id);
        if (ImGui.ColorButton($"##stain-{channel}", StainColour(stain?.Color ?? 0, id != 0), ImGuiColorEditFlags.NoTooltip))
        {
            listSlot = slot;
            stainChannel = channel;
            stainSearch = string.Empty;
            opening = StainPopup;
        }
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right) && drawn != null && id != 0)
            WriteGear(session, index, GearEdit.WithStain(drawn, slot, channel, 0));
        var stainName = id == 0 ? "None" : stain?.Name ?? $"Stain {id}";
        Ui.Tooltip($"{(channel == 0 ? "First" : "Second")} dye: {stainName}. Click to pick one; right-click to take it off.");
    }

    /// <summary>A glasses slot: its icon (a click opens the list, a right click takes them off), its name and its Glasses row typed by hand.</summary>
    private void DrawGlassesSlot(PoseSession session, int index, ActorLook look, ActorLook? drawn, int slot)
    {
        var id = look.Glasses[slot];
        var entry = session.PropSheets.FindGlasses(id);
        var name = id == 0 ? "None" : entry?.Name ?? $"Glasses {id}";
        var title = slot == 0 ? "Glasses" : "Glasses (second slot)";
        ImGui.PushID($"appearance-glasses-{slot}");
        var icon = entry is { Icon: > 0 } ? entry.Value.Icon : GearSlot.GlassesIcon;
        if (SlotButton(icon, new Vector2(40 * Theme.Current.Metrics.Scale)))
        {
            glassesSlot = slot;
            glassesSearch = string.Empty;
            opening = GlassesPopup;
        }
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right) && drawn != null && id != 0)
            WriteGear(session, index, GearEdit.WithGlasses(drawn, slot, 0));
        Ui.Tooltip($"{title}: {name}. Click for the glasses; right-click to take them off.");
        ImGui.SameLine();
        ImGui.BeginGroup();
        ImGui.TextUnformatted($"{title}: {name}");
        int typed = id;
        if (IdBox("##glasses", ref typed, 56 * Theme.Current.Metrics.Scale, "The Glasses sheet's row (0 for none).") && drawn != null)
        {
            if (typed is >= 0 and <= ushort.MaxValue)
                WriteGear(session, index, GearEdit.WithGlasses(drawn, slot, (ushort)typed));
            else
                problem = "A Glasses row is 0 to 65535.";
        }
        ImGui.EndGroup();
        ImGui.PopID();
    }

    private void OpenItems(int slot)
    {
        listSlot = slot;
        itemSearch = string.Empty;
        foundFor = null;
        opening = ItemPopup;
    }

    /// <summary>The slot's items (Brio's "None" and "Smallclothes" first), searched by name or ids under a clipper; a click puts one on, its dyes kept.</summary>
    private void DrawItems(PoseSession session, int index, ActorLook look, ActorLook? drawn)
    {
        if (!ImGui.BeginPopup(ItemPopup))
            return;
        closeOnEscape();
        var scale = Theme.Current.Metrics.Scale;
        var weapon = GearSlot.IsWeapon(listSlot);
        ImGui.TextUnformatted(GearSlot.Name(listSlot));
        if (session.PropSheets.Load() == null)
        {
            Ui.Hint("Reading the items...");
            // The list's room, so the popup opens where the read list fits.
            ImGui.Dummy(new Vector2(360 * scale, 320 * scale));
            ImGui.EndPopup();
            return;
        }
        var all = session.PropSheets.Gear;
        if (ImGui.IsWindowAppearing())
            ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(360 * scale);
        Ui.SearchBox("##appearance-item-search", ref itemSearch, weapon ? "Search by name or ids (201, 1, 1)" : "Search by name or ids (6121, 12)");
        if (foundFor != (listSlot, itemSearch, all.Count))
        {
            foundFor = (listSlot, itemSearch, all.Count);
            found = [.. GearCatalog.Search(GearCatalog.ForSlot(all, listSlot), itemSearch, weapon)];
        }
        Ui.Hint(found.Length == 1 ? "1 item" : $"{found.Length} items");
        var now = GearEdit.Model(look, listSlot);
        var size = new Vector2(ImGui.GetTextLineHeight());
        using (Ui.Disabled(drawn == null))
        {
            if (ImGui.BeginChild("##appearance-item-list", new Vector2(360 * scale, 320 * scale)))
            {
                var clipper = ImGui.ImGuiListClipper();
                try
                {
                    clipper.Begin(found.Length, -1);
                    while (clipper.Step())
                        for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                            if (ItemRow(found[i], i, weapon, now, size) && drawn != null)
                            {
                                WriteGear(session, index, GearEdit.WithModel(drawn, listSlot, found[i].Model));
                                ImGui.CloseCurrentPopup();
                            }
                    clipper.End();
                }
                finally
                {
                    clipper.Destroy();
                }
            }
            ImGui.EndChild();
        }
        ImGui.EndPopup();
    }

    private bool ItemRow(GearEntry entry, int row, bool weapon, ulong now, Vector2 size)
    {
        ImGui.PushID(row);
        // A missing icon file would throw from GetFromGameIcon, every frame.
        if (entry.Icon != 0 && textures.TryGetFromGameIcon(new GameIconLookup(entry.Icon), out var icon))
            ImGui.Image(icon.GetWrapOrEmpty().Handle, size);
        else
            ImGui.Dummy(size);
        ImGui.SameLine();
        var clicked = ImGui.Selectable($"{entry.Name} ({GearModel.Text(entry.Model, weapon)})##item", entry.Model == now);
        var from = entry.Source switch
        {
            GearSource.Item => $"Item {entry.ItemId}",
            GearSource.Prop => "prop list",
            _ => "built-in",
        };
        Ui.Tooltip($"Model {GearModel.Text(entry.Model, weapon)} ({from}). Click to put it on.");
        ImGui.PopID();
        return clicked;
    }

    /// <summary>The Stain sheet's named rows with their colours, None first, searched by name or id; a click dyes the slot's channel.</summary>
    private void DrawStains(PoseSession session, int index, ActorLook look, ActorLook? drawn)
    {
        if (!ImGui.BeginPopup(StainPopup))
            return;
        closeOnEscape();
        if (ImGui.IsWindowAppearing())
            ImGui.SetKeyboardFocusHere();
        var scale = Theme.Current.Metrics.Scale;
        ImGui.SetNextItemWidth(240 * scale);
        Ui.SearchBox("##appearance-stain-search", ref stainSearch, "Search stains");
        if (session.PropSheets.Load() == null)
            Ui.Hint("Reading the stains...");
        var stains = GearEdit.Stains(look, listSlot);
        var now = stainChannel == 0 ? stains.Stain0 : stains.Stain1;
        using (Ui.Disabled(drawn == null))
        {
            if (ImGui.BeginChild("##appearance-stain-list", new Vector2(240 * scale, 280 * scale)))
            {
                foreach (var stain in PropCatalog.SearchStains(session.PropSheets.Stains, stainSearch))
                {
                    ImGui.ColorButton($"##stain-{stain.Id}", StainColour(stain.Color, stain.Id != 0), ImGuiColorEditFlags.NoTooltip);
                    ImGui.SameLine();
                    if (ImGui.Selectable($"{stain.Name}##stain-pick-{stain.Id}", stain.Id == now) && drawn != null)
                    {
                        WriteGear(session, index, GearEdit.WithStain(drawn, listSlot, stainChannel, stain.Id));
                        ImGui.CloseCurrentPopup();
                    }
                }
            }
            ImGui.EndChild();
        }
        ImGui.EndPopup();
    }

    /// <summary>The Glasses sheet's named rows with their icons, None first, searched by name or id; a click puts them in the slot.</summary>
    private void DrawGlassesList(PoseSession session, int index, ActorLook look, ActorLook? drawn)
    {
        if (!ImGui.BeginPopup(GlassesPopup))
            return;
        closeOnEscape();
        if (ImGui.IsWindowAppearing())
            ImGui.SetKeyboardFocusHere();
        var scale = Theme.Current.Metrics.Scale;
        ImGui.SetNextItemWidth(280 * scale);
        Ui.SearchBox("##appearance-glasses-search", ref glassesSearch, "Search glasses");
        if (session.PropSheets.Load() == null)
            Ui.Hint("Reading the glasses...");
        var now = look.Glasses[glassesSlot];
        var size = new Vector2(ImGui.GetTextLineHeight());
        using (Ui.Disabled(drawn == null))
        {
            if (ImGui.BeginChild("##appearance-glasses-list", new Vector2(280 * scale, 280 * scale)))
            {
                foreach (var entry in GearCatalog.SearchGlasses(session.PropSheets.Glasses, glassesSearch))
                {
                    // A missing icon file would throw from GetFromGameIcon, every frame.
                    if (entry.Icon != 0 && textures.TryGetFromGameIcon(new GameIconLookup(entry.Icon), out var glassesIcon))
                        ImGui.Image(glassesIcon.GetWrapOrEmpty().Handle, size);
                    else
                        ImGui.Dummy(size);
                    ImGui.SameLine();
                    if (ImGui.Selectable($"{entry.Name}##glasses-pick-{entry.Id}", entry.Id == now) && drawn != null)
                    {
                        WriteGear(session, index, GearEdit.WithGlasses(drawn, glassesSlot, entry.Id));
                        ImGui.CloseCurrentPopup();
                    }
                }
            }
            ImGui.EndChild();
        }
        ImGui.EndPopup();
    }

    /// <summary>A slot's icon as a button, or a plain button the same size when the icon has no file (GetFromGameIcon would throw every frame).</summary>
    private bool SlotButton(uint icon, Vector2 size) =>
        textures.TryGetFromGameIcon(new GameIconLookup(icon), out var texture)
            ? ImGui.ImageButton(texture.GetWrapOrEmpty().Handle, size)
            : ImGui.Button("?##slot-icon", size + ImGui.GetStyle().FramePadding * 2);

    /// <summary>A toggle as the Props tab's favourite star: a filled button while on, bare while off.</summary>
    private static bool Toggle(string id, FontAwesomeIcon icon, bool on, string tooltip) =>
        on ? Ui.IconButton(id, icon, tooltip) : Ui.GhostIconButton(id, icon, tooltip);

    /// <summary>The item's name, "None" for no model, or the ids of a model the list doesn't name.</summary>
    private static string Named(GearEntry? entry, ulong model, bool weapon) =>
        entry?.Name ?? (GearModel.IsEmpty(model) ? "None" : $"Unknown ({GearModel.Text(model, weapon)})");

    /// <summary>A stain's colour (0xRRGGBB) as ImGui takes it; none is clear.</summary>
    private static Vector4 StainColour(uint rgb, bool any) =>
        any ? new Vector4((rgb >> 16 & 0xFF) / 255f, (rgb >> 8 & 0xFF) / 255f, (rgb & 0xFF) / 255f, 1f) : Vector4.Zero;
}
