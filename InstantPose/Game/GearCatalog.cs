namespace InstantPose.Game;

/// <summary>
/// The slots the gear editor fills, one bit each in a slot mask: the ten gear slots by ClientStructs' <c>EquipmentSlot</c> index
/// (<see cref="ActorLook.GearNames"/>), then the main and off hand (<see cref="ActorLook.WeaponNames"/>).
/// </summary>
internal static class GearSlot
{
    public const int Head = 0, Body = 1, Hands = 2, Legs = 3, Feet = 4, Ears = 5, Neck = 6, Wrists = 7, RFinger = 8, LFinger = 9;
    public const int MainHand = ActorLook.GearSlots, OffHand = MainHand + 1, Count = OffHand + 1;

    /// <summary>The masks: head to feet, ears to the rings, both hands, every slot.</summary>
    public const int Armour = 0b11111, Accessories = 0b11111 << Ears, Weapons = 0b11 << MainHand, All = Armour | Accessories | Weapons;

    /// <summary>Each slot's icon when it holds no item the sheet names (Ktisis's <c>GetFallbackIcon</c>), and the glasses'.</summary>
    public static readonly uint[] FallbackIcons = [60124, 60125, 60129, 60127, 60130, 60133, 60132, 60134, 60135, 60135, 60102, 60110];

    public const uint GlassesIcon = 60189;

    public static bool IsWeapon(int slot) => slot >= MainHand;

    public static int Bit(int slot) => 1 << slot;

    public static string Name(int slot) => IsWeapon(slot) ? ActorLook.WeaponNames[slot - MainHand] : ActorLook.GearNames[slot];

    /// <summary>The part of the look the slot is.</summary>
    public static LookFields Field(int slot) => IsWeapon(slot) ? LookBits.WeaponSlot(slot - MainHand) : LookBits.GearSlot(slot);
}

/// <summary>
/// An EquipSlotCategory row's columns, in the sheet's order: 1 where the item goes, −1 where it blocks the slot (a robe's legs), 0 neither.
/// </summary>
internal readonly record struct EquipCategory(sbyte MainHand, sbyte OffHand, sbyte Head, sbyte Body, sbyte Gloves, sbyte Waist, sbyte Legs, sbyte Feet,
    sbyte Ears, sbyte Neck, sbyte Wrists, sbyte FingerL, sbyte FingerR)
{
    /// <summary>
    /// The slots the item goes in (Brio's <c>GetEquipSlots</c>: a column of 1, never a blocked −1): the waist goes nowhere (the game has no
    /// waist slot any more), and a ring goes on either hand whichever finger column says so.
    /// </summary>
    public int Slots
    {
        get
        {
            var slots = 0;
            void Add(sbyte column, int mask)
            {
                if (column == 1)
                    slots |= mask;
            }
            Add(MainHand, GearSlot.Bit(GearSlot.MainHand));
            Add(OffHand, GearSlot.Bit(GearSlot.OffHand));
            Add(Head, GearSlot.Bit(GearSlot.Head));
            Add(Body, GearSlot.Bit(GearSlot.Body));
            Add(Gloves, GearSlot.Bit(GearSlot.Hands));
            Add(Legs, GearSlot.Bit(GearSlot.Legs));
            Add(Feet, GearSlot.Bit(GearSlot.Feet));
            Add(Ears, GearSlot.Bit(GearSlot.Ears));
            Add(Neck, GearSlot.Bit(GearSlot.Neck));
            Add(Wrists, GearSlot.Bit(GearSlot.Wrists));
            Add(FingerL, GearSlot.Bit(GearSlot.RFinger) | GearSlot.Bit(GearSlot.LFinger));
            Add(FingerR, GearSlot.Bit(GearSlot.RFinger) | GearSlot.Bit(GearSlot.LFinger));
            return slots;
        }
    }
}

/// <summary>Where a gear entry comes from: the Item sheet, Anamnesis's prop list (weapon ids), or Brio's "None" and "Smallclothes".</summary>
internal enum GearSource
{
    Item,
    Prop,
    Special,
}

/// <summary>
/// An entry of the gear editor's list: its model packed as <see cref="GearModel"/> packs it (a gear slot's set and variant, a weapon's set, type
/// and variant; no stains), its name, the slots it goes in (a <see cref="GearSlot"/> mask), where it comes from, its item row and icon.
/// </summary>
internal sealed record GearEntry(ulong Model, string Name, int Slots, GearSource Source, uint ItemId = 0, uint Icon = 0);

/// <summary>A row of the Glasses sheet: its id (0 is none), name and icon.</summary>
internal readonly record struct GlassesEntry(ushort Id, string Name, uint Icon);

/// <summary>
/// Model ids packed as the Item sheet's <c>ModelMain</c> and <c>ModelSub</c> pack them (Ktisis's <c>ItemModel</c>): a gear piece's set in bits 0
/// to 15 and its variant in 16 to 23 (ClientStructs' <c>EquipmentModelId</c> keeps a byte); a weapon's set in 0 to 15, its type (secondary id)
/// in 16 to 31 and its variant in 32 to 47 (<see cref="PropModel"/>). Whatever lies above is dropped; the stains are kept apart.
/// </summary>
internal static class GearModel
{
    public static ulong Pack(LookGear gear) => gear.Id | (ulong)gear.Variant << 16;

    public static ulong Pack(LookWeapon weapon) => weapon.Id | (ulong)weapon.Type << 16 | (ulong)weapon.Variant << 32;

    public static LookGear Gear(ulong model, byte stain0 = 0, byte stain1 = 0) => new((ushort)model, (byte)(model >> 16), stain0, stain1);

    public static LookWeapon Weapon(ulong model, byte stain0 = 0, byte stain1 = 0) => new((ushort)model, (ushort)(model >> 16), (ushort)(model >> 32), stain0, stain1);

    /// <summary>The model as the slot keeps it: the bits a gear slot or a weapon has, the rest dropped.</summary>
    public static ulong Canonical(ulong model, bool weapon) => weapon ? Pack(Weapon(model)) : Pack(Gear(model));

    /// <summary>Model set 0 is no model.</summary>
    public static bool IsEmpty(ulong model) => (ushort)model == 0;

    /// <summary>The ids as a modding tool shows them: "6121, 12" for gear, "201, 1, 1" for a weapon.</summary>
    public static string Text(ulong model, bool weapon) =>
        weapon ? $"{(ushort)model}, {(ushort)(model >> 16)}, {(ushort)(model >> 32)}" : $"{(ushort)model}, {(byte)(model >> 16)}";

    /// <summary>Ids typed by hand for a gear slot (set 0 to 65535, variant 0 to 255), or null.</summary>
    public static ulong? Typed(int set, int variant) =>
        set is >= 0 and <= ushort.MaxValue && variant is >= 0 and <= byte.MaxValue ? Pack(new LookGear((ushort)set, (byte)variant, 0, 0)) : null;

    /// <summary>Ids typed by hand for a weapon (each 0 to 65535), or null.</summary>
    public static ulong? Typed(int set, int type, int variant) =>
        set is >= 0 and <= ushort.MaxValue && type is >= 0 and <= ushort.MaxValue && variant is >= 0 and <= ushort.MaxValue
            ? Pack(new LookWeapon((ushort)set, (ushort)type, (ushort)variant, 0, 0))
            : null;
}

/// <summary>
/// The gear editor's item list, free of the game, after Brio's model database (<c>Resources/Extra/ModelDatabase.cs</c>, GPL-3.0) and Ktisis's
/// item sheet (<c>GameData/Excel/ItemSheet.cs</c>, GPL-3.0): every equippable item of the Item sheet by the slots its EquipSlotCategory gives it,
/// a main hand item's <c>ModelSub</c> for the off hand, Anamnesis's prop list's weapon ids for both hands (<see cref="PropCatalog.ParseProps"/>),
/// and Brio's "None" (every slot) and "Smallclothes" (here the armour slots only: Brio's own smallclothes state leaves the accessories empty).
/// The list for a slot, a search by name or ids, and an index by slot and model for the names and icons of what an actor wears. No game access:
/// the offline tests compile this file.
/// </summary>
internal static class GearCatalog
{
    /// <summary>Brio's smallclothes (<c>SpecialAppearances.Smallclothes</c>), model 9903 variant 1.</summary>
    public static readonly ulong SmallclothesModel = GearModel.Pack(new LookGear(9903, 1, 0, 0));

    /// <summary>Brio's specials, first in every list that takes them.</summary>
    public static readonly GearEntry[] Specials =
    [
        new(0, "None", GearSlot.All, GearSource.Special),
        new(SmallclothesModel, "Smallclothes", GearSlot.Armour, GearSource.Special),
    ];

    /// <summary>
    /// The entries an Item sheet row makes: its <c>ModelMain</c> for the gear slots and hands its category gives it, and, for a main hand item,
    /// its <c>ModelSub</c> for the off hand (a pugilist's other fist, a shield-less off hand). A model set 0 makes nothing.
    /// </summary>
    public static IEnumerable<GearEntry> FromItem(uint itemId, string name, uint icon, ulong modelMain, ulong modelSub, EquipCategory category)
    {
        var slots = category.Slots;
        var gear = slots & (GearSlot.Armour | GearSlot.Accessories);
        if (gear != 0 && !GearModel.IsEmpty(modelMain))
            yield return new GearEntry(GearModel.Canonical(modelMain, false), name, gear, GearSource.Item, itemId, icon);
        var hands = slots & GearSlot.Weapons;
        if (hands != 0 && !GearModel.IsEmpty(modelMain))
            yield return new GearEntry(GearModel.Canonical(modelMain, true), name, hands, GearSource.Item, itemId, icon);
        if ((slots & GearSlot.Bit(GearSlot.MainHand)) != 0 && !GearModel.IsEmpty(modelSub))
            yield return new GearEntry(GearModel.Canonical(modelSub, true), name, GearSlot.Bit(GearSlot.OffHand), GearSource.Item, itemId, icon);
    }

    /// <summary>The prop list's entries (weapon ids only) as entries for both hands; the catalog's Item entries are left out (the sheet's own give them).</summary>
    public static IEnumerable<GearEntry> FromProps(IEnumerable<PropEntry> props) =>
        props.Where(prop => prop.Source == PropSource.Prop && !prop.Model.IsEmpty)
            .Select(prop => new GearEntry(prop.Model.Value, prop.Name, GearSlot.Weapons, GearSource.Prop));

    /// <summary>The entries that go in the slot, in the list's order.</summary>
    public static GearEntry[] ForSlot(IEnumerable<GearEntry> entries, int slot) => [.. entries.Where(entry => (entry.Slots & GearSlot.Bit(slot)) != 0)];

    /// <summary>
    /// The entries whose name holds the search (case ignored), or whose ids start with it ("6121", "6121, 12" or "6121-12"), the ids as a gear slot
    /// or a weapon shows them.
    /// </summary>
    public static IEnumerable<GearEntry> Search(IEnumerable<GearEntry> entries, string search, bool weapon)
    {
        search = search.Trim();
        if (search.Length == 0)
            return entries;
        var ids = string.Join(", ", search.Split([',', ' ', '-'], StringSplitOptions.RemoveEmptyEntries));
        var numeric = ids.Length > 0 && ids.All(c => char.IsDigit(c) || c is ',' or ' ');
        return entries.Where(entry => entry.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                                      numeric && GearModel.Text(entry.Model, weapon).StartsWith(ids, StringComparison.Ordinal));
    }

    /// <summary>The glasses whose name holds the search (case ignored), or whose id is it.</summary>
    public static IEnumerable<GlassesEntry> SearchGlasses(IEnumerable<GlassesEntry> glasses, string search)
    {
        search = search.Trim();
        return glasses.Where(entry => search.Length == 0 || entry.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                                      entry.Id.ToString().Equals(search, StringComparison.Ordinal));
    }

    /// <summary>The first entry for each slot and model, so an actor's gear finds its name and icon; the list's order decides between repeats.</summary>
    public static Dictionary<(int Slot, ulong Model), GearEntry> Index(IEnumerable<GearEntry> entries)
    {
        var index = new Dictionary<(int, ulong), GearEntry>();
        foreach (var entry in entries)
            for (var slot = 0; slot < GearSlot.Count; slot++)
                if ((entry.Slots & GearSlot.Bit(slot)) != 0)
                    index.TryAdd((slot, entry.Model), entry);
        return index;
    }
}

/// <summary>
/// One gear editor change as a whole look and the exact part it asks for (a slot, a glasses id), for <see cref="ActorAppearances.Set"/>. No
/// game access: the offline tests compile this file.
/// </summary>
internal static class GearEdit
{
    /// <summary>The model the slot holds, packed (<see cref="GearModel"/>).</summary>
    public static ulong Model(ActorLook look, int slot) =>
        GearSlot.IsWeapon(slot) ? GearModel.Pack(look.Weapons[slot - GearSlot.MainHand]) : GearModel.Pack(look.Gear[slot]);

    /// <summary>The slot's two stains.</summary>
    public static (byte Stain0, byte Stain1) Stains(ActorLook look, int slot)
    {
        if (GearSlot.IsWeapon(slot))
        {
            var weapon = look.Weapons[slot - GearSlot.MainHand];
            return (weapon.Stain0, weapon.Stain1);
        }
        return (look.Gear[slot].Stain0, look.Gear[slot].Stain1);
    }

    /// <summary>The look with the slot holding the model, its stains kept (Brio and Ktisis keep them), but none for no model (set 0).</summary>
    public static (ActorLook Look, LookFields Asked) WithModel(ActorLook look, int slot, ulong model)
    {
        var (stain0, stain1) = GearModel.IsEmpty(model) ? ((byte)0, (byte)0) : Stains(look, slot);
        return With(look, slot, model, stain0, stain1);
    }

    /// <summary>The look with the slot emptied (Ktisis's right click: model, variant and stains 0).</summary>
    public static (ActorLook Look, LookFields Asked) Unequip(ActorLook look, int slot) => WithModel(look, slot, 0);

    /// <summary>The look with the slot's stain channel (0 or 1) set.</summary>
    public static (ActorLook Look, LookFields Asked) WithStain(ActorLook look, int slot, int channel, byte stain)
    {
        var (stain0, stain1) = Stains(look, slot);
        return With(look, slot, Model(look, slot), channel == 0 ? stain : stain0, channel == 0 ? stain1 : stain);
    }

    /// <summary>The look with the glasses slot (0 or 1) holding the Glasses row.</summary>
    public static (ActorLook Look, LookFields Asked) WithGlasses(ActorLook look, int index, ushort id)
    {
        var glasses = (ushort[])look.Glasses.Clone();
        glasses[index] = id;
        return (look with { Glasses = glasses }, LookBits.GlassesSlot(index));
    }

    private static (ActorLook Look, LookFields Asked) With(ActorLook look, int slot, ulong model, byte stain0, byte stain1)
    {
        if (GearSlot.IsWeapon(slot))
        {
            var weapons = (LookWeapon[])look.Weapons.Clone();
            weapons[slot - GearSlot.MainHand] = GearModel.Weapon(model, stain0, stain1);
            return (look with { Weapons = weapons }, GearSlot.Field(slot));
        }
        var gear = (LookGear[])look.Gear.Clone();
        gear[slot] = GearModel.Gear(model, stain0, stain1);
        return (look with { Gear = gear }, GearSlot.Field(slot));
    }
}

/// <summary>Brio's four quick gear states (row 162).</summary>
internal enum GearState
{
    NoGear,
    Smallclothes,
    Invisible,
    Emperors,
}

/// <summary>
/// Brio's quick gear states (<c>Game/Actor/Appearance/SpecialAppearances.cs</c>, <c>ActorEquipment.cs</c> and
/// <c>Capabilities/Actor/ActorAppearanceCapability.cs</c> lines 382 to 450, GPL-3.0), as tables: no gear (every slot empty), smallclothes
/// (model 9903 on head to feet, the accessories empty), invisible (model 6121 variant 12 on head and body, the Emperor's elsewhere) and the
/// Emperor's new clothes (279 on head to feet, 53 on the accessories). Every state but invisible also puts the Emperor's weapons in both hands
/// (301 and 351, type 31, variant 1); every state takes the glasses off (both slots here; Brio has one). Stains 0, as Brio's new equipment has.
/// Each is one set of exactly its parts (<see cref="Mask"/>): this actor, this GPose; nothing reaches the server (no gearset, glamour plate or
/// inventory). No game access: the offline tests compile this file.
/// </summary>
internal static class GearStates
{
    public static readonly LookGear None = new(0, 0, 0, 0);
    public static readonly LookGear Smallclothes = new(9903, 1, 0, 0);
    public static readonly LookGear Invisible = new(6121, 12, 0, 0);
    public static readonly LookGear EmperorsArmour = new(279, 1, 0, 0);
    public static readonly LookGear EmperorsAccessory = new(53, 1, 0, 0);
    public static readonly LookWeapon EmperorsMainHand = new(301, 31, 1, 0, 0);
    public static readonly LookWeapon EmperorsOffHand = new(351, 31, 1, 0, 0);

    public static readonly GearState[] All = [GearState.NoGear, GearState.Smallclothes, GearState.Invisible, GearState.Emperors];

    public static string Name(GearState state) => state switch
    {
        GearState.NoGear => "No gear",
        GearState.Smallclothes => "Smallclothes",
        GearState.Invisible => "Invisible",
        _ => "Emperor's",
    };

    /// <summary>The ten gear slots of the state.</summary>
    public static LookGear[] Gear(GearState state) => state switch
    {
        GearState.NoGear => [None, None, None, None, None, None, None, None, None, None],
        GearState.Smallclothes => [Smallclothes, Smallclothes, Smallclothes, Smallclothes, Smallclothes, None, None, None, None, None],
        GearState.Invisible =>
        [
            Invisible, Invisible, EmperorsArmour, EmperorsArmour, EmperorsArmour,
            EmperorsAccessory, EmperorsAccessory, EmperorsAccessory, EmperorsAccessory, EmperorsAccessory,
        ],
        _ =>
        [
            EmperorsArmour, EmperorsArmour, EmperorsArmour, EmperorsArmour, EmperorsArmour,
            EmperorsAccessory, EmperorsAccessory, EmperorsAccessory, EmperorsAccessory, EmperorsAccessory,
        ],
    };

    /// <summary>The parts the state sets: the gear and glasses, and the weapons but for invisible.</summary>
    public static LookFields Mask(GearState state) =>
        LookFields.Gear | LookFields.Glasses | (state == GearState.Invisible ? LookFields.None : LookFields.Weapons);

    /// <summary>The look <paramref name="now"/> with the state's parts, the rest kept.</summary>
    public static ActorLook Apply(ActorLook now, GearState state) =>
        now.Merge(now with { Gear = Gear(state), Weapons = [EmperorsMainHand, EmperorsOffHand], Glasses = new ushort[ActorLook.GlassesSlots] }, Mask(state));
}
