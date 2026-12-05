using InstantPose.Game;
using InstantPose.Tests.Support;
using static InstantPose.Tests.Support.Assertions;

namespace InstantPose.Tests;

/// <summary>
/// The gear editor and quick states (P7.4) without the game: model ids packed and unpacked as the Item sheet packs them (a gear piece's set and
/// variant, a weapon's set, type and variant; stains apart, what lies above dropped), ids typed by hand; the slots an EquipSlotCategory row gives
/// (a column of 1 only, the rings on either hand, no waist), the entries an Item row makes (a main hand's sub model for the off hand), the list
/// per slot with Brio's "None" and "Smallclothes", the search and the index; each edit's look and exact part; Brio's quick state tables and their
/// masks; the quick states through the setter on the fake game (in place on a human, a redraw with its override otherwise), Revert and the
/// unload putting the gear back; and the Viera ears toggle.
/// </summary>
internal static class GearScenarios
{
    public static void Run()
    {
        Scenarios.Run(GearPacking);
        Scenarios.Run(WeaponPacking);
        Scenarios.Run(TypedIds);
        Scenarios.Run(SlotsFromCategory);
        Scenarios.Run(EntriesFromItems);
        Scenarios.Run(ListPerSlot);
        Scenarios.Run(SearchAndIndex);
        Scenarios.Run(Edits);
        Scenarios.Run(QuickStateTables);
        Scenarios.Run(QuickStatesThroughSetter);
        Scenarios.Run(QuickStateOnOtherRedraws);
        Scenarios.Run(RevertCoversGear);
        Scenarios.Run(VieraEars);
        Scenarios.Run(GlassesSearch);
    }

    private const int You = 201;
    private const nint YourAddress = 0x10000;

    // The Item sheet's ModelMain for 6121 variant 12 (the invisible head), and a weapon's 201, 1, 1.
    private const ulong InvisibleHead = 6121 | 12UL << 16;
    private const ulong Sword = 201 | 1UL << 16 | 1UL << 32;

    private static EquipCategory Category(sbyte mainHand = 0, sbyte offHand = 0, sbyte head = 0, sbyte body = 0, sbyte gloves = 0, sbyte waist = 0,
        sbyte legs = 0, sbyte feet = 0, sbyte ears = 0, sbyte neck = 0, sbyte wrists = 0, sbyte fingerL = 0, sbyte fingerR = 0) =>
        new(mainHand, offHand, head, body, gloves, waist, legs, feet, ears, neck, wrists, fingerL, fingerR);

    private static void GearPacking()
    {
        Check(GearModel.Gear(InvisibleHead) == new LookGear(6121, 12, 0, 0), "gear: set and variant from the packed id");
        Check(GearModel.Gear(InvisibleHead, 3, 4) == new LookGear(6121, 12, 3, 4), "gear: the stains handed in");
        Check(GearModel.Pack(new LookGear(6121, 12, 3, 4)) == InvisibleHead, "gear: packed back, the stains left out");
        Check(GearModel.Canonical(InvisibleHead | 0xFFUL << 24 | 7UL << 40, false) == InvisibleHead, "gear: what lies above the variant dropped");
        Check(GearModel.Text(InvisibleHead, false) == "6121, 12", "gear: shown as set, variant");
        Check(GearModel.IsEmpty(12UL << 16) && !GearModel.IsEmpty(InvisibleHead), "set 0 is no model, whatever the variant");
    }

    private static void WeaponPacking()
    {
        Check(GearModel.Weapon(Sword) == new LookWeapon(201, 1, 1, 0, 0), "weapon: set, type and variant from the packed id");
        Check(GearModel.Weapon(Sword, 5, 6) == new LookWeapon(201, 1, 1, 5, 6), "weapon: the stains handed in");
        Check(GearModel.Pack(new LookWeapon(201, 1, 1, 5, 6)) == Sword && Sword == new PropModel(201, 1, 1).Value,
            "weapon: packed back without stains, as the prop catalog packs it");
        Check(GearModel.Canonical(Sword | 0x0505UL << 48, true) == Sword, "weapon: the bits above the variant dropped");
        var big = new LookWeapon(9001, 269, 300, 0, 0);
        Check(GearModel.Weapon(GearModel.Pack(big)) == big, "weapon: a variant above 255 kept (the weapon's is 16 bits)");
        Check(GearModel.Text(Sword, true) == "201, 1, 1", "weapon: shown as set, type, variant");
        Check(GearModel.Text(Sword, false) == "201, 1", "the same model shown as gear: set, variant");
    }

    private static void TypedIds()
    {
        Check(GearModel.Typed(6121, 12) == InvisibleHead && GearModel.Typed(0, 0) == 0, "typed gear ids packed");
        Check(GearModel.Typed(65535, 255) != null, "typed gear: 65535 and 255 accepted");
        Check(GearModel.Typed(70000, 1) == null && GearModel.Typed(1, 256) == null && GearModel.Typed(-1, 0) == null && GearModel.Typed(1, -1) == null,
            "typed gear: a set past 65535, a variant past 255 or a negative refused");
        Check(GearModel.Typed(201, 1, 1) == Sword && GearModel.Typed(1, 1, 65535) != null, "typed weapon ids packed, a variant up to 65535");
        Check(GearModel.Typed(65536, 1, 1) == null && GearModel.Typed(1, 65536, 1) == null && GearModel.Typed(1, 1, 65536) == null && GearModel.Typed(1, -1, 1) == null,
            "typed weapon: each id past 65535 or negative refused");
    }

    private static void SlotsFromCategory()
    {
        var single = new (EquipCategory Category, int Slots, string Name)[]
        {
            (Category(mainHand: 1), GearSlot.Bit(GearSlot.MainHand), "main hand"),
            (Category(offHand: 1), GearSlot.Bit(GearSlot.OffHand), "off hand"),
            (Category(head: 1), GearSlot.Bit(GearSlot.Head), "head"),
            (Category(body: 1), GearSlot.Bit(GearSlot.Body), "body"),
            (Category(gloves: 1), GearSlot.Bit(GearSlot.Hands), "gloves: hands"),
            (Category(legs: 1), GearSlot.Bit(GearSlot.Legs), "legs"),
            (Category(feet: 1), GearSlot.Bit(GearSlot.Feet), "feet"),
            (Category(ears: 1), GearSlot.Bit(GearSlot.Ears), "ears"),
            (Category(neck: 1), GearSlot.Bit(GearSlot.Neck), "neck"),
            (Category(wrists: 1), GearSlot.Bit(GearSlot.Wrists), "wrists"),
        };
        foreach (var (category, slots, name) in single)
            Check(category.Slots == slots, $"category: {name}");
        var rings = GearSlot.Bit(GearSlot.RFinger) | GearSlot.Bit(GearSlot.LFinger);
        Check(Category(fingerL: 1, fingerR: 1).Slots == rings && Category(fingerL: 1).Slots == rings && Category(fingerR: 1).Slots == rings,
            "category: a ring goes on either hand, whichever finger column says so");
        Check(Category(body: 1, gloves: -1, legs: -1).Slots == GearSlot.Bit(GearSlot.Body), "category: a robe blocking hands and legs goes on the body only");
        Check(Category(mainHand: 1, offHand: -1).Slots == GearSlot.Bit(GearSlot.MainHand), "category: a two-handed weapon blocking the off hand: main hand only");
        Check(Category(waist: 1).Slots == 0, "category: the waist goes nowhere");
        Check(Category(-1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1).Slots == 0, "category: every column blocked: no slot");
        Check(Category(1, 1, 1, 1, 1, 0, 1, 1, 1, 1, 1, 1, 1).Slots == GearSlot.All, "category: every column: every slot");
    }

    private static readonly GearEntry[] Rows =
    [
        .. GearCatalog.FromItem(10, "Linen Robe", 40, 291 | 1UL << 16, 0, Category(body: 1, gloves: -1, legs: -1)),
        .. GearCatalog.FromItem(11, "Invisible Hat", 41, InvisibleHead, 0, Category(head: 1)),
        .. GearCatalog.FromItem(12, "Weathered Shortsword", 42, Sword, 0, Category(mainHand: 1, offHand: -1)),
        .. GearCatalog.FromItem(13, "Bronze Knuckles", 43, 301 | 10UL << 16 | 1UL << 32, 351 | 10UL << 16 | 1UL << 32, Category(mainHand: 1, offHand: -1)),
        .. GearCatalog.FromItem(14, "Round Shield", 44, 2001 | 5UL << 16 | 1UL << 32, 0, Category(offHand: 1)),
        .. GearCatalog.FromItem(15, "Copper Ring", 45, 53 | 2UL << 16, 0, Category(fingerL: 1, fingerR: 1)),
        .. GearCatalog.FromItem(16, "Copper Earrings", 46, 53 | 3UL << 16, 0, Category(ears: 1)),
        .. GearCatalog.FromItem(17, "A Belt", 47, 77 | 1UL << 16, 0, Category(waist: 1)),
        .. GearCatalog.FromItem(18, "Dummy", 48, 0, 0, Category(head: 1)),
    ];

    private static GearEntry[] List() =>
    [
        .. GearCatalog.Specials,
        .. Rows,
        .. GearCatalog.FromProps(
        [
            new PropEntry(new PropModel(9001, 269, 1), "Gigantic Meol", PropSource.Prop),
            new PropEntry(new PropModel(201, 1, 1), "Weathered Shortsword", PropSource.Item, 12),
            new PropEntry(new PropModel(0, 1, 1), "Nothing", PropSource.Prop),
        ]),
    ];

    private static void EntriesFromItems()
    {
        var robe = Rows.Single(entry => entry.ItemId == 10);
        Check(robe == new GearEntry(291 | 1UL << 16, "Linen Robe", GearSlot.Bit(GearSlot.Body), GearSource.Item, 10, 40), "a robe: one entry, its model, name, slot, row and icon");
        Check(Rows.Single(entry => entry.ItemId == 12).Slots == GearSlot.Bit(GearSlot.MainHand) && Rows.Single(entry => entry.ItemId == 12).Model == Sword,
            "a sword: the main hand, its weapon model");
        var knuckles = Rows.Where(entry => entry.ItemId == 13).ToArray();
        Check(knuckles.Length == 2 && knuckles[0].Slots == GearSlot.Bit(GearSlot.MainHand) && knuckles[0].Model == (301 | 10UL << 16 | 1UL << 32)
              && knuckles[1].Slots == GearSlot.Bit(GearSlot.OffHand) && knuckles[1].Model == (351 | 10UL << 16 | 1UL << 32),
            "a main hand with a sub model: its main model in the main hand, its sub model in the off hand");
        Check(Rows.Single(entry => entry.ItemId == 14).Slots == GearSlot.Bit(GearSlot.OffHand), "a shield: the off hand");
        Check(Rows.Single(entry => entry.ItemId == 15).Slots == (GearSlot.Bit(GearSlot.RFinger) | GearSlot.Bit(GearSlot.LFinger)), "a ring: one entry for both ring slots");
        Check(Rows.All(entry => entry.ItemId is not (17 or 18)), "no entry for a waist-only item or a model set 0");
        Check(GearCatalog.FromItem(19, "Odd", 0, 291 | 1UL << 16 | 0x55UL << 24, 0, Category(head: 1)).Single().Model == (291 | 1UL << 16),
            "a gear model's bits above the variant dropped");
        Check(GearCatalog.FromItem(21, "Shield with a sub model", 0, 2001 | 5UL << 16 | 1UL << 32, 2002 | 5UL << 16 | 1UL << 32, Category(offHand: 1)).Single().Model == (2001 | 5UL << 16 | 1UL << 32)
              && GearCatalog.FromItem(22, "Coat with a sub model", 0, 291 | 1UL << 16, 292 | 1UL << 16, Category(body: 1)).Single().Slots == GearSlot.Bit(GearSlot.Body),
            "a sub model counts only for a main hand item");
        Check(GearCatalog.FromItem(20, "Sub only", 0, 0, 351 | 1UL << 16 | 1UL << 32, Category(mainHand: 1)).Single().Slots == GearSlot.Bit(GearSlot.OffHand),
            "a main hand with no main model still gives its sub model to the off hand, and nothing to the main hand");
        var props = GearCatalog.FromProps([new PropEntry(new PropModel(9001, 269, 1), "Gigantic Meol", PropSource.Prop), new PropEntry(new PropModel(201, 1, 1), "Sword", PropSource.Item, 12)]).ToArray();
        Check(props.Length == 1 && props[0] == new GearEntry(new PropModel(9001, 269, 1).Value, "Gigantic Meol", GearSlot.Weapons, GearSource.Prop),
            "the prop list's own entries for both hands, its Item entries left to the sheet");
    }

    private static void ListPerSlot()
    {
        var list = List();
        string[] Names(int slot) => [.. GearCatalog.ForSlot(list, slot).Select(entry => entry.Name)];
        Check(Names(GearSlot.Head).SequenceEqual(["None", "Smallclothes", "Invisible Hat"]), "head: None, Smallclothes, then the head items");
        Check(Names(GearSlot.Body).SequenceEqual(["None", "Smallclothes", "Linen Robe"]), "body: the robe");
        Check(Names(GearSlot.Legs).SequenceEqual(["None", "Smallclothes"]) && Names(GearSlot.Hands).SequenceEqual(["None", "Smallclothes"]),
            "legs and hands: not the robe that blocks them");
        Check(Names(GearSlot.Ears).SequenceEqual(["None", "Copper Earrings"]), "ears: None but no smallclothes (none drawn on an accessory)");
        Check(Names(GearSlot.RFinger).SequenceEqual(["None", "Copper Ring"]) && Names(GearSlot.LFinger).SequenceEqual(["None", "Copper Ring"]), "both rings: the ring");
        Check(Names(GearSlot.Neck).SequenceEqual(["None"]) && Names(GearSlot.Feet).SequenceEqual(["None", "Smallclothes"]), "an empty slot: only the specials it takes");
        Check(Names(GearSlot.MainHand).SequenceEqual(["None", "Weathered Shortsword", "Bronze Knuckles", "Gigantic Meol"]),
            "main hand: None, the main hand items, the prop list; no smallclothes, no shield");
        Check(Names(GearSlot.OffHand).SequenceEqual(["None", "Bronze Knuckles", "Round Shield", "Gigantic Meol"]),
            "off hand: None, the knuckles' sub model, the shield, the prop list; not the two-handed sword");
        Check(GearCatalog.ForSlot(list, GearSlot.OffHand).Single(entry => entry.Name == "Bronze Knuckles").Model == (351 | 10UL << 16 | 1UL << 32),
            "the off hand's knuckles are the sub model");
        Check(GearCatalog.Specials[0].Model == 0 && GearCatalog.Specials[1].Model == GearModel.Pack(new LookGear(9903, 1, 0, 0)), "None is model 0, Smallclothes 9903 variant 1");
    }

    private static void SearchAndIndex()
    {
        var list = List();
        var head = GearCatalog.ForSlot(list, GearSlot.Head);
        Check(GearCatalog.Search(head, "  ", false).Count() == head.Length, "search: blank keeps every entry");
        Check(GearCatalog.Search(head, "SMALL", false).Single().Name == "Smallclothes", "search: the name, case ignored");
        Check(GearCatalog.Search(head, "9903", false).Single().Name == "Smallclothes" && GearCatalog.Search(head, "9903, 1", false).Single().Name == "Smallclothes"
              && GearCatalog.Search(head, "9903-1", false).Single().Name == "Smallclothes", "search: the ids it starts with, however typed");
        Check(!GearCatalog.Search(head, "12", false).Any(), "search: not an id in the middle");
        Check(!GearCatalog.Search(head, "9903, 1, 0", false).Any(), "search: a gear slot's ids are two; a third finds nothing");
        var main = GearCatalog.ForSlot(list, GearSlot.MainHand);
        Check(GearCatalog.Search(main, "201, 1", true).Single().Name == "Weathered Shortsword" && GearCatalog.Search(main, "9001 269 1", true).Single().Name == "Gigantic Meol",
            "search: a weapon's three ids");
        Check(!GearCatalog.Search(main, "201, 1, 1, 1", true).Any(), "search: more ids than a weapon has find nothing");
        var index = GearCatalog.Index(list);
        Check(index[(GearSlot.Head, 0)].Name == "None" && index[(GearSlot.MainHand, 0)].Name == "None", "index: model 0 is None in every slot");
        Check(index[(GearSlot.Head, GearCatalog.SmallclothesModel)].Name == "Smallclothes" && !index.ContainsKey((GearSlot.Ears, GearCatalog.SmallclothesModel)),
            "index: smallclothes on the armour slots only");
        Check(index[(GearSlot.Body, 291 | 1UL << 16)].Name == "Linen Robe" && !index.ContainsKey((GearSlot.Legs, 291 | 1UL << 16)), "index: by slot and model");
        Check(index[(GearSlot.LFinger, 53 | 2UL << 16)].Name == "Copper Ring" && index[(GearSlot.RFinger, 53 | 2UL << 16)].Name == "Copper Ring", "index: a ring on both hands");
        Check(index[(GearSlot.OffHand, 351 | 10UL << 16 | 1UL << 32)].Name == "Bronze Knuckles" && !index.ContainsKey((GearSlot.MainHand, 351 | 10UL << 16 | 1UL << 32)),
            "index: a sub model in the off hand only");
        var twice = GearCatalog.Index([new GearEntry(InvisibleHead, "First", GearSlot.Bit(GearSlot.Head), GearSource.Item, 1),
            new GearEntry(InvisibleHead, "Second", GearSlot.Bit(GearSlot.Head), GearSource.Item, 2)]);
        Check(twice[(GearSlot.Head, InvisibleHead)].Name == "First", "index: of two items with one model, the first");
        Check(index[(GearSlot.MainHand, Sword)].Source == GearSource.Item, "index: the sheet's item before the prop list");
    }

    private static ActorLook Dyed()
    {
        var look = AppearanceScenarios.Look();
        var gear = (LookGear[])look.Gear.Clone();
        gear[GearSlot.Legs] = new LookGear(103, 1, 5, 6);
        var weapons = (LookWeapon[])look.Weapons.Clone();
        weapons[0] = new LookWeapon(2001, 5, 1, 7, 8);
        return look with { Gear = gear, Weapons = weapons, Glasses = [5, 0] };
    }

    private static void Edits()
    {
        var look = Dyed();
        Check(GearEdit.Model(look, GearSlot.Legs) == (103 | 1UL << 16) && GearEdit.Model(look, GearSlot.MainHand) == (2001 | 5UL << 16 | 1UL << 32)
              && GearEdit.Model(look, GearSlot.OffHand) == 0, "the model a slot holds");
        Check(GearEdit.Stains(look, GearSlot.Legs) == (5, 6) && GearEdit.Stains(look, GearSlot.MainHand) == (7, 8), "the stains a slot holds");
        var (legs, legsAsked) = GearEdit.WithModel(look, GearSlot.Legs, InvisibleHead);
        Check(legs.Gear[GearSlot.Legs] == new LookGear(6121, 12, 5, 6) && legsAsked == LookBits.GearSlot(GearSlot.Legs) && look.Diff(legs) == legsAsked,
            "a gear item: the slot's model, its dyes kept, exactly that slot asked");
        var (main, mainAsked) = GearEdit.WithModel(look, GearSlot.MainHand, Sword);
        Check(main.Weapons[0] == new LookWeapon(201, 1, 1, 7, 8) && mainAsked == LookBits.WeaponSlot(0) && look.Diff(main) == mainAsked,
            "a weapon: the main hand's model, its dyes kept, exactly that hand asked");
        var (bare, bareAsked) = GearEdit.Unequip(look, GearSlot.Legs);
        Check(bare.Gear[GearSlot.Legs] == new LookGear(0, 0, 0, 0) && bareAsked == LookBits.GearSlot(GearSlot.Legs), "unequip: model, variant and dyes 0");
        var (empty, emptyAsked) = GearEdit.Unequip(look, GearSlot.MainHand);
        Check(empty.Weapons[0] == new LookWeapon(0, 0, 0, 0, 0) && emptyAsked == LookBits.WeaponSlot(0) && empty.Weapons[1] == look.Weapons[1], "unequip a hand: only it");
        var (off, offAsked) = GearEdit.WithModel(look, GearSlot.OffHand, Sword);
        Check(off.Weapons[1] == new LookWeapon(201, 1, 1, 0, 0) && off.Weapons[0] == look.Weapons[0] && offAsked == LookBits.WeaponSlot(1), "the off hand: only it");
        Check(GearEdit.WithModel(look, GearSlot.Legs, 0).Look.Gear[GearSlot.Legs] == new LookGear(0, 0, 0, 0), "None from the list: no dyes on no model");
        Check(GearEdit.WithModel(look, GearSlot.Legs, 7UL << 16).Look.Gear[GearSlot.Legs] == new LookGear(0, 7, 0, 0), "set 0 with a variant: still no dyes");
        var (dyed1, dyedAsked) = GearEdit.WithStain(look, GearSlot.Legs, 1, 9);
        Check(dyed1.Gear[GearSlot.Legs] == new LookGear(103, 1, 5, 9) && dyedAsked == LookBits.GearSlot(GearSlot.Legs), "the second dye: only it changes");
        Check(GearEdit.WithStain(look, GearSlot.Legs, 0, 9).Look.Gear[GearSlot.Legs] == new LookGear(103, 1, 9, 6), "the first dye: only it changes");
        var (dyedHand, handAsked) = GearEdit.WithStain(look, GearSlot.MainHand, 1, 2);
        Check(dyedHand.Weapons[0] == new LookWeapon(2001, 5, 1, 7, 2) && handAsked == LookBits.WeaponSlot(0), "a weapon's dye");
        var (glasses, glassesAsked) = GearEdit.WithGlasses(look, 1, 7);
        Check(glasses.Glasses.SequenceEqual(new ushort[] { 5, 7 }) && glassesAsked == LookBits.GlassesSlot(1) && look.Diff(glasses) == glassesAsked, "glasses: the slot asked");
        Check(look.Gear[GearSlot.Legs] == new LookGear(103, 1, 5, 6) && look.Weapons[0].Stain1 == 8 && look.Glasses[1] == 0, "the look edited from is unchanged");
        Check(GearSlot.Field(GearSlot.MainHand) == LookBits.WeaponSlot(0) && GearSlot.Field(GearSlot.OffHand) == LookBits.WeaponSlot(1)
              && GearSlot.Field(GearSlot.LFinger) == LookBits.GearSlot(9) && GearSlot.Field(GearSlot.Head) == LookBits.GearSlot(0), "each slot's part of the look");
        Check(GearSlot.Name(GearSlot.OffHand) == "OffHand" && GearSlot.Name(GearSlot.RFinger) == "RFinger" && GearSlot.Name(GearSlot.Head) == "Head", "each slot's name");
        Check(GearSlot.FallbackIcons.Length == GearSlot.Count && GearSlot.IsWeapon(GearSlot.MainHand) && !GearSlot.IsWeapon(GearSlot.LFinger), "a fallback icon per slot");
        Check(GearSlot.All == (1 << GearSlot.Count) - 1 && (GearSlot.Armour & GearSlot.Accessories) == 0 && (GearSlot.Accessories & GearSlot.Weapons) == 0,
            "the masks cover every slot once");
    }

    private static void QuickStateTables()
    {
        var none = new LookGear(0, 0, 0, 0);
        var small = new LookGear(9903, 1, 0, 0);
        var invisible = new LookGear(6121, 12, 0, 0);
        var armour = new LookGear(279, 1, 0, 0);
        var accessory = new LookGear(53, 1, 0, 0);
        Check(GearStates.Gear(GearState.NoGear).SequenceEqual(Enumerable.Repeat(none, 10)), "no gear: every slot empty");
        Check(GearStates.Gear(GearState.Smallclothes).SequenceEqual([small, small, small, small, small, none, none, none, none, none]),
            "smallclothes: 9903 v1 head to feet, the accessories empty");
        Check(GearStates.Gear(GearState.Invisible).SequenceEqual([invisible, invisible, armour, armour, armour, accessory, accessory, accessory, accessory, accessory]),
            "invisible: 6121 v12 head and body, the Emperor's 279 hands to feet, 53 on the accessories");
        Check(GearStates.Gear(GearState.Emperors).SequenceEqual([armour, armour, armour, armour, armour, accessory, accessory, accessory, accessory, accessory]),
            "Emperor's: 279 head to feet, 53 on the accessories");
        Check(GearStates.EmperorsMainHand == new LookWeapon(301, 31, 1, 0, 0) && GearStates.EmperorsOffHand == new LookWeapon(351, 31, 1, 0, 0),
            "the Emperor's weapons: 301 and 351, type 31, variant 1");
        Check(GearStates.Mask(GearState.Invisible) == (LookFields.Gear | LookFields.Glasses), "invisible's mask: gear and glasses, not the weapons");
        foreach (var state in new[] { GearState.NoGear, GearState.Smallclothes, GearState.Emperors })
            Check(GearStates.Mask(state) == (LookFields.Gear | LookFields.Glasses | LookFields.Weapons), $"{GearStates.Name(state)}'s mask: gear, glasses and weapons");
        Check(GearStates.All.Distinct().Count() == 4 && GearStates.All.Select(GearStates.Name).Distinct().Count() == 4, "four states, four names");
        var look = Dyed() with { HatHidden = true, VieraEarsHidden = true, Alpha = 0.5f };
        foreach (var state in GearStates.All)
        {
            var applied = GearStates.Apply(look, state);
            Check((look.Diff(applied) & ~GearStates.Mask(state)) == LookFields.None, $"{GearStates.Name(state)}: nothing outside its mask changes");
            Check(applied.Gear.SequenceEqual(GearStates.Gear(state)) && applied.Glasses.All(id => id == 0), $"{GearStates.Name(state)}: its gear, the glasses off");
            Check(state == GearState.Invisible
                    ? applied.Weapons.SequenceEqual(look.Weapons)
                    : applied.Weapons.SequenceEqual([GearStates.EmperorsMainHand, GearStates.EmperorsOffHand]),
                $"{GearStates.Name(state)}: {(state == GearState.Invisible ? "the weapons kept" : "the Emperor's weapons")}");
        }
        Check(look.Gear[GearSlot.Legs].Stain0 == 5 && look.Glasses[0] == 5, "the look a state is applied to is unchanged");
    }

    private static (AppearanceScenarios.FakeGame Game, ActorAppearances Looks) Make(bool human = true)
    {
        var game = new AppearanceScenarios.FakeGame();
        game.Add(You, YourAddress, Dyed(), human);
        return (game, new ActorAppearances(game));
    }

    private static void QuickStatesThroughSetter()
    {
        foreach (var state in GearStates.All)
        {
            var (game, looks) = Make();
            var now = game.Actors[You].Drawn;
            var target = GearStates.Apply(now, state);
            var (outcome, problem) = looks.Set(You, target, GearStates.Mask(state));
            var name = GearStates.Name(state);
            Check(problem == null && outcome!.Path == "in place" && !outcome.Redrawing, $"{name}: in place on a human");
            Check((outcome!.Changed & ~GearStates.Mask(state)) == LookFields.None && outcome.Fitted == LookFields.None, $"{name}: changed only inside its mask");
            Check(game.Count($"DisableDraw {You}") == 0 && game.Count($"WriteData {You}") == 0
                && (looks.Overrides.Find(You)?.Fields ?? LookFields.None) == (outcome.Changed & LookOverrides.Kept),
                $"{name}: no redraw, no DrawData write; the parts changed held for a later redraw");
            Check(Enumerable.Range(0, 10).All(slot => game.Count($"SetGear {You} {slot}") == (now.Gear[slot] != target.Gear[slot] ? 1 : 0)),
                $"{name}: SetEquipmentSlotModel once per slot that changes");
            var weapons = state == GearState.Invisible ? 0 : 1;
            Check(game.Count($"SetWeapon {You} 0") == weapons && game.Count($"SetWeapon {You} 1") == weapons, $"{name}: LoadWeapon on both hands {(weapons == 1 ? "once" : "never")}");
            Check(game.Count($"SetGlasses {You} 0") == 1 && game.Count($"SetGlasses {You} 1") == 0, $"{name}: the worn glasses taken off, the empty slot left");
            Check(game.Actors[You].Drawn.Diff(target) == LookFields.None, $"{name}: the actor reads as the state");
            Check(looks.Baseline.Find(You)!.Touched == outcome.Changed, $"{name}: the baseline touched exactly what changed");
        }
    }

    private static void QuickStateOnOtherRedraws()
    {
        var (game, looks) = Make(human: false);
        var now = game.Actors[You].Drawn;
        var (outcome, problem) = looks.Set(You, GearStates.Apply(now, GearState.Emperors), GearStates.Mask(GearState.Emperors));
        Check(problem == null && outcome!.Redrawing && outcome.RedrawCause == LookFields.Gear, "not a human: the gear redraws");
        Check(game.Calls.SequenceEqual([$"WriteData {You}", $"DisableDraw {You}"]), "DrawData written, then the redraw");
        var entry = looks.Overrides.Find(You);
        Check(entry != null && entry.Fields == ((LookFields.Gear | LookFields.Weapons | LookFields.Glasses) & LookOverrides.Kept) && entry.Values.Gear.SequenceEqual(GearStates.Gear(GearState.Emperors)),
            "the override holds the gear and weapons the state changed");
        Check(game.Actors[You].Data.Gear.SequenceEqual(GearStates.Gear(GearState.Emperors)) && game.Actors[You].Data.Glasses.All(id => id == 0), "DrawData holds the state");
    }

    private static void RevertCoversGear()
    {
        var (game, looks) = Make();
        var first = game.Actors[You].Drawn;
        looks.Set(You, GearStates.Apply(first, GearState.Emperors), GearStates.Mask(GearState.Emperors));
        var now = game.Actors[You].Drawn;
        looks.Set(You, now with { HatHidden = true, VieraEarsHidden = true }, LookFields.HatHidden | LookFields.VieraEarsHidden);
        var dyed = GearEdit.WithStain(game.Actors[You].Drawn, GearSlot.Body, 0, 12);
        looks.Set(You, dyed.Look, dyed.Asked);
        Check(game.Actors[You].Drawn.Diff(first) != LookFields.None, "changed: the Emperor's, a dye, the hat and the ears");
        var (outcome, problem) = looks.Revert(You);
        Check(problem == null && outcome!.Path == "revert in place", "Revert: in place");
        Check(game.Actors[You].Drawn.Diff(first) == LookFields.None, "Revert: gear, dyes, weapons, glasses, hat and ears all as first read");
        Check(looks.Baseline.Count == 0, "Revert: the baseline forgotten");

        var (again, looks2) = Make();
        var before = again.Actors[You].Drawn;
        looks2.Set(You, GearStates.Apply(before, GearState.Smallclothes), GearStates.Mask(GearState.Smallclothes));
        var results = looks2.Exit(LookExit.Unload);
        Check(results.Single().Path == "in place" && again.Actors[You].Drawn.Diff(before) == LookFields.None, "an unload puts a quick state's gear back in place");
    }

    private static void VieraEars()
    {
        var look = AppearanceScenarios.Look();
        var hidden = look with { VieraEarsHidden = true };
        Check((LookFields.Toggles & LookFields.VieraEarsHidden) != 0, "the Viera ears are a toggle");
        Check(look.Diff(hidden) == LookFields.VieraEarsHidden && !look.Equals(hidden), "Diff: the ears alone");
        Check(look.Merge(hidden, LookFields.VieraEarsHidden).VieraEarsHidden && !look.Merge(hidden, LookFields.HatHidden).VieraEarsHidden, "Merge: the ears only when asked");
        Check(ActorLook.Describe(LookFields.WeaponHidden | LookFields.VieraEarsHidden | LookFields.ModelId) == "WeaponHidden, VieraEarsHidden, ModelId", "named in order");
        Check(LookBits.Alpha < 64 && LookBits.ModelId == LookBits.VieraEarsHidden + 1, "every part still inside 64 bits");

        var (game, looks) = Make();
        var (outcome, problem) = looks.Set(You, game.Actors[You].Drawn with { VieraEarsHidden = true }, LookFields.VieraEarsHidden);
        Check(problem == null && outcome!.Path == "in place" && game.Calls.SequenceEqual([$"SetVieraEarsHidden {You} True"]), "set: HideVieraEars alone, in place");

        // A redraw (a face change) sets the ears again once drawn, where the new draw object reads otherwise.
        var face = (byte[])game.Actors[You].Drawn.Customize.Clone();
        face[ActorLook.Face] = 3;
        looks.Set(You, game.Actors[You].Drawn with { Customize = face }, LookBits.CustomizeByte(ActorLook.Face));
        game.Actors[You].Data = game.Actors[You].Data with { VieraEarsHidden = false };
        for (var frame = 0; frame < 5 && looks.Redrawing(You) != null; frame++)
            looks.Step();
        Check(looks.Redrawing(You) == null && game.Count($"SetVieraEarsHidden {You} True") == 2 && game.Actors[You].Drawn.VieraEarsHidden,
            "after the redraw the ears are hidden again");

        looks.Exit(LookExit.Unload);
        Check(game.Count($"SetVieraEarsHidden {You} False") == 1 && !game.Actors[You].Drawn.VieraEarsHidden, "an unload shows them again");
    }

    private static void GlassesSearch()
    {
        GlassesEntry[] glasses = [new(0, "None", 0), new(3, "Monocle", 61), new(13, "Round Glasses", 62)];
        Check(GearCatalog.SearchGlasses(glasses, "").Count() == 3, "glasses: blank keeps every row");
        Check(GearCatalog.SearchGlasses(glasses, "MONO").Single().Id == 3, "glasses: by name, case ignored");
        Check(GearCatalog.SearchGlasses(glasses, "3").Single().Id == 3 && GearCatalog.SearchGlasses(glasses, " 13 ").Single().Id == 13, "glasses: by the exact id");
        Check(!GearCatalog.SearchGlasses(glasses, "1").Any(), "glasses: not by an id's start");
    }
}
