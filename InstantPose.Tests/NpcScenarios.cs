using InstantPose.Game;
using InstantPose.Tests.Support;
using static InstantPose.Tests.Support.Assertions;

namespace InstantPose.Tests;

/// <summary>
/// The NPC library (P7.6) without the game: names (Ktisis's formatting, the unnamed labels); the looks built from sheet-like rows (a battle
/// NPC's customize and NpcEquip row, an event NPC's NpcEquip row with its own columns over it, models alone for minions and ornaments, a
/// mount's model with its Mount row's gear unpacked; customize or gear all 0 counting as none); the filters (a battle NPC without a model, an
/// event NPC without a resident map); de-duplication by kind, name and look; the order; the search; the parts each mode asks for, the target look, and the apply through the setter on
/// the fake game (in place, a redraw with its override, a monster's model and back, a refusal, Revert).
/// </summary>
internal static class NpcScenarios
{
    public static void Run()
    {
        Scenarios.Run(NamesFormatted);
        Scenarios.Run(CustomizeNone);
        Scenarios.Run(BattleLooks);
        Scenarios.Run(EventOverrides);
        Scenarios.Run(EventWithoutEquip);
        Scenarios.Run(ModelKinds);
        Scenarios.Run(MountGearUnpacked);
        Scenarios.Run(ResidentFilter);
        Scenarios.Run(DeDuplication);
        Scenarios.Run(MinionWithBattleTwin);
        Scenarios.Run(Order);
        Scenarios.Run(Search);
        Scenarios.Run(ModeMasks);
        Scenarios.Run(MasksFollowTheNpc);
        Scenarios.Run(ParseModes);
        Scenarios.Run(TargetMerge);
        Scenarios.Run(MountKeepsAccessories);
        Scenarios.Run(ApplyEquipmentInPlace);
        Scenarios.Run(ApplyAllRedraws);
        Scenarios.Run(MonsterAndBack);
        Scenarios.Run(HumanBattleModel);
        Scenarios.Run(ApplyRefused);
        Scenarios.Run(RevertAfterApply);
        Scenarios.Run(SpawnFileMatchesApply);
        Scenarios.Run(SpawnNames);
        Scenarios.Run(SheetsReadOffTheCaller);
        Scenarios.Run(SheetReadStopped);
    }

    private const int You = 201;
    private const nint YourAddress = 0x10000;

    /// <summary>A Midlander man (race 1, sex 0, body type 1, tribe 1) whose other bytes are their index plus 30, so the order shows.</summary>
    private static byte[] Midlander(byte face = 2, byte hair = 7)
    {
        var bytes = new byte[ActorLook.CustomizeSize];
        for (var i = 0; i < bytes.Length; i++)
            bytes[i] = (byte)(i + 30);
        bytes[ActorLook.Race] = 1;
        bytes[ActorLook.Sex] = 0;
        bytes[ActorLook.BodyType] = 1;
        bytes[ActorLook.Tribe] = 1;
        bytes[ActorLook.Face] = face;
        bytes[LookFiles.Hairstyle] = hair;
        bytes[ActorLook.TailShape] = 0;
        return bytes;
    }

    private static LookGear[] Gear(ushort first, byte stain = 0) =>
        [.. Enumerable.Range(0, ActorLook.GearSlots).Select(slot => new LookGear((ushort)(first + slot), 1, stain, stain))];

    private static NpcEquipRow Equip(ushort first = 500, byte stain = 9) =>
        new(Gear(first, stain), [new LookWeapon(2001, 5, 1, stain, stain), new LookWeapon(2101, 3, 1, 0, 0)]);

    private static NpcEquipRow Empty() => new(new LookGear[ActorLook.GearSlots], new LookWeapon[ActorLook.WeaponSlots]);

    private static void NamesFormatted()
    {
        Check(NpcCatalog.FormatName("ser aymeric de borel", 0) == "Ser Aymeric De Borel", "each word capitalised");
        Check(NpcCatalog.FormatName("warrior of the light and of darkness", 0) == "Warrior of the Light and of Darkness", "of, the and and kept after the first word");
        Check(NpcCatalog.FormatName("the lost", 0) == "The Lost", "the first word capitalised even when it is the");
        Check(NpcCatalog.FormatName("a b-c x", 0) == "a B-c x", "one-letter words kept");
        Check(NpcCatalog.FormatName("lyse hext", 1) == "lyse hext", "article 1: as the sheet has it");
        Check(NpcCatalog.FormatName("  ", 0) == "" && NpcCatalog.FormatName(" alphinaud ", 0) == "Alphinaud", "blank is empty; trimmed");
        Check(NpcCatalog.Unnamed(NpcKind.Battle, 1234) == "B:0001234" && NpcCatalog.Unnamed(NpcKind.Event, 1000001) == "E:1000001", "Ktisis's B: and E: labels");
        Check(NpcCatalog.Unnamed(NpcKind.Mount, 12) == "Mount 12" && NpcCatalog.Unnamed(NpcKind.Minion, 3) == "Minion 3" && NpcCatalog.Unnamed(NpcKind.Ornament, 4) == "Ornament 4",
            "the others by kind and row");
        var unnamed = NpcCatalog.Battle(new BattleNpcRow(77, 5, null, null))!;
        Check(unnamed.Name == "" && unnamed.Label == "B:0000077", "an unnamed entry: empty name, labelled by its row");
        Check(NpcCatalog.Battle(new BattleNpcRow(77, 5, null, null, "ifrit", 0))!.Label == "Ifrit", "a named entry: its formatted name");
        Check(NpcCatalog.Battle(new BattleNpcRow(78, 5, null, null, "q", 0))!.Label == "q", "a one-letter name is still a name");
    }

    private static void CustomizeNone()
    {
        Check(NpcCatalog.Customize(null) == null, "no customize row: none");
        Check(NpcCatalog.Customize(new byte[ActorLook.CustomizeSize]) == null, "all 0: none (Ktisis's invalid customize)");
        Check(NpcCatalog.Customize(new byte[25]) == null && NpcCatalog.Customize(Enumerable.Repeat((byte)1, 27).ToArray()) == null, "not 26 bytes: none");
        var bytes = Midlander();
        Check(NpcCatalog.Customize(bytes)!.SequenceEqual(bytes), "26 bytes with one set: kept as they are");
    }

    private static void BattleLooks()
    {
        var bytes = Midlander();
        var entry = NpcCatalog.Battle(new BattleNpcRow(10, 4, bytes, Equip(), "guard", 0))!;
        Check(entry.Kind == NpcKind.Battle && entry.Id == 10 && entry.Look.ModelId == 4, "kind, row and model");
        Check(entry.Look.Customize!.SequenceEqual(bytes), "the customize bytes in their order, as the row gives them");
        Check(entry.Look.Gear!.SequenceEqual(Equip().Gear), "the gear: the NpcEquip row's, dyes included");
        Check(entry.Look.Weapons!.SequenceEqual(Equip().Weapons), "the weapons: the NpcEquip row's, dyes included");
        var monster = NpcCatalog.Battle(new BattleNpcRow(11, 900, null, null))!.Look;
        Check(monster is { ModelId: 900, Customize: null, Gear: null, Weapons: null }, "a monster: its model alone");
        var bare = NpcCatalog.Battle(new BattleNpcRow(12, 4, bytes, Empty()))!.Look;
        Check(bare.Gear == null && bare.Weapons != null && bare.Weapons.All(weapon => weapon == default), "an NpcEquip row all 0: no gear (Ktisis's invalid), weapons as the row has them");
        Check(NpcCatalog.Battle(new BattleNpcRow(13, 0, bytes, Equip())) == null, "no model: left out (Brio's filter)");
        Check(NpcCatalog.Battle(new BattleNpcRow(0, 4, bytes, Equip())) == null, "row 0: left out");
    }

    private static void EventOverrides()
    {
        var equip = Equip(500, 9);
        var own = Empty();
        // Head: own model, no dye: the model replaces, the dyes go to 0 (Brio's).
        own.Gear[0] = new LookGear(7000, 2, 0, 0);
        // Body: own dye alone: the NpcEquip model with the own dyes.
        own.Gear[1] = new LookGear(0, 0, 11, 12);
        // Hands: own model and dyes.
        own.Gear[2] = new LookGear(7002, 3, 13, 14);
        // Legs: a variant alone counts as a model.
        own.Gear[3] = new LookGear(0, 4, 0, 0);
        // Main hand: own model; off hand: own dye.
        own.Weapons[0] = new LookWeapon(3001, 9, 2, 0, 0);
        own.Weapons[1] = new LookWeapon(0, 0, 0, 15, 16);
        var look = NpcCatalog.Event(new EventNpcRow(1000001, 0, Midlander(), equip, own, 3, "lyse", 0))!.Look;
        Check(look.Gear![0] == new LookGear(7000, 2, 0, 0), "own model: replaces the NpcEquip slot, dyes 0");
        Check(look.Gear[1] == new LookGear(501, 1, 11, 12), "own dye alone: the NpcEquip model, the own dyes");
        Check(look.Gear[2] == new LookGear(7002, 3, 13, 14), "own model and dyes: both own");
        Check(look.Gear[3] == new LookGear(0, 4, 0, 0), "an own variant alone counts as a model");
        Check(look.Gear.Skip(4).SequenceEqual(equip.Gear.Skip(4)), "own columns 0: the NpcEquip slots as they are, dyes kept");
        Check(look.Weapons![0] == new LookWeapon(3001, 9, 2, 0, 0), "main hand: own model, dyes 0");
        Check(look.Weapons[1] == new LookWeapon(2101, 3, 1, 15, 16), "off hand: the NpcEquip model, the own dyes");
        Check(look.ModelId == 0 && look.Customize!.SequenceEqual(Midlander()), "model 0 and the customize columns");
        Check(equip.Gear[0] == new LookGear(500, 1, 9, 9), "the NpcEquip row itself is unchanged");
    }

    private static void EventWithoutEquip()
    {
        var own = Empty();
        own.Gear[GearSlot.Neck] = new LookGear(60, 1, 5, 0);
        own.Gear[GearSlot.Wrists] = new LookGear(61, 1, 0, 7);
        own.Weapons[1] = new LookWeapon(0, 0, 4, 0, 0);
        var look = NpcCatalog.Event(new EventNpcRow(1000002, 0, Midlander(), null, own, 1))!.Look;
        Check(look.Weapons![1] == new LookWeapon(0, 0, 4, 0, 0) && look.Weapons[0] == default, "an own weapon variant alone counts as a model");
        Check(look.Gear![GearSlot.Neck] == new LookGear(60, 1, 5, 0), "no NpcEquip row: the own model with its own dyes");
        Check(look.Gear[GearSlot.Wrists] == new LookGear(61, 1, 0, 0), "a second dye without a first: not taken (Brio checks the first)");
        Check(look.Gear.Where((_, slot) => slot is not (GearSlot.Neck or GearSlot.Wrists)).All(gear => gear == default), "the other slots empty");
        var bare = NpcCatalog.Event(new EventNpcRow(1000004, 0, Midlander(), null, Empty(), 1))!.Look;
        Check(bare.Gear == null && bare.Weapons != null, "no NpcEquip row and own columns all 0: no gear, the (empty) weapons kept");
        Check(NpcCatalog.Equipment(null, null) == (null, null), "neither row: no gear, no weapons");
    }

    private static void ModelKinds()
    {
        var mount = NpcCatalog.Model(new ModelNpcRow(NpcKind.Mount, 1, 1234, "company chocobo", 0, 4001, 65536, 65536, 65537))!;
        Check(mount.Kind == NpcKind.Mount && mount.Look == new NpcLook(1234, null, NpcCatalog.MountGear(65536, 65536, 65537, 0), null) && mount.Icon == 4001
              && mount.Label == "Company Chocobo", "a mount: its model and its Mount row's gear, no customize or weapons, its icon, its name");
        var bare = NpcCatalog.Model(new ModelNpcRow(NpcKind.Mount, 9, 300, "x"))!.Look;
        Check(bare.Gear is { Length: ActorLook.GearSlots } && bare.Gear.All(gear => gear == default),
            "a mount without equipment columns: every slot empty, not none, so your gear doesn't stay on it");
        var minion = NpcCatalog.Model(new ModelNpcRow(NpcKind.Minion, 3, 427, "cherry bomb", 0, 4002, 65536, 65536, 65537, 65537))!.Look;
        var ornament = NpcCatalog.Model(new ModelNpcRow(NpcKind.Ornament, 4, 5, "parasol", 0, 0, 65536))!.Look;
        Check(minion == new NpcLook(427, null, null, null) && ornament == new NpcLook(5, null, null, null), "a minion or ornament: its model alone");
        Check(NpcCatalog.Model(new ModelNpcRow(NpcKind.Minion, 2, 0, "x")) == null, "no model: left out");
        Check(NpcCatalog.Model(new ModelNpcRow(NpcKind.Ornament, 0, 5)) == null, "row 0: left out");
        Check(NpcCatalog.Model(new ModelNpcRow(NpcKind.Battle, 3, 5)) == null && NpcCatalog.Model(new ModelNpcRow(NpcKind.Event, 3, 5)) == null,
            "a battle or event kind isn't a model row");
        Check(NpcCatalog.Model(new ModelNpcRow(NpcKind.Ornament, 7, 5))!.Label == "Ornament 7", "an unnamed ornament");
    }

    /// <summary>
    /// A Mount row's EquipHead, EquipBody, EquipLeg and EquipFoot: the id in the low 16 bits, the variant above (the sheet's values: row 1, the
    /// Company Chocobo, 65536, 65536, 65537, 0; row 12's body 131077; row 45, the black chocobo, head 65552, legs 131073 and feet 65537), into Head, Body,
    /// Legs and Feet with dyes 0, every other slot empty.
    /// </summary>
    private static void MountGearUnpacked()
    {
        var chocobo = NpcCatalog.MountGear(65536, 65536, 65537, 0);
        Check(chocobo[GearSlot.Head] == new LookGear(0, 1, 0, 0) && chocobo[GearSlot.Body] == new LookGear(0, 1, 0, 0) && chocobo[GearSlot.Legs] == new LookGear(1, 1, 0, 0),
            "the Company Chocobo: Head [0, 1], Body [0, 1], Legs [1, 1], the set that drew it whole in game");
        Check(chocobo[GearSlot.Feet] == default && chocobo.Where((_, slot) => slot is GearSlot.Hands or >= GearSlot.Ears).All(gear => gear == default)
              && chocobo.Length == ActorLook.GearSlots, "the hands, the feet without a value and the accessories empty");
        var black = NpcCatalog.MountGear(65552, 131077, 131073, 65537);
        Check(black[GearSlot.Head] == new LookGear(16, 1, 0, 0) && black[GearSlot.Body] == new LookGear(5, 2, 0, 0) && black[GearSlot.Legs] == new LookGear(1, 2, 0, 0)
              && black[GearSlot.Feet] == new LookGear(1, 1, 0, 0), "a variant above 1 from the high bits, EquipFoot into Feet");
        Check(NpcCatalog.MountGear(0, 0, 0, 0).All(gear => gear == default), "all 0: every slot empty");
    }

    private static void ResidentFilter()
    {
        var events = new[]
        {
            new EventNpcRow(1000010, 0, Midlander(), Equip(), Empty(), 0, "nowhere"),
            new EventNpcRow(1000011, 0, Midlander(), Equip(), Empty(), 5, "somewhere"),
            new EventNpcRow(0, 0, Midlander(), Equip(), Empty(), 5, "row zero"),
        };
        var (list, byId) = NpcCatalog.Build([], events, []);
        Check(list.Count == 1 && list[0].Id == 1000011, "only the event NPC with a resident map is listed (Ktisis's filter)");
        Check(!byId.ContainsKey((NpcKind.Event, 1000010)) && !byId.ContainsKey((NpcKind.Event, 0)), "nor can the others be looked up");
    }

    private static void DeDuplication()
    {
        // Two rows built separately: the same name and look merge (the arrays compared by content).
        var battle = new[]
        {
            new BattleNpcRow(1, 4, Midlander(), Equip(), "guard"),
            new BattleNpcRow(2, 4, Midlander(), Equip(), "Guard"),
            new BattleNpcRow(3, 4, Midlander(face: 3), Equip(), "guard"),
            new BattleNpcRow(4, 4, Midlander(), Equip(), "watchman"),
            new BattleNpcRow(5, 900, null, null),
            new BattleNpcRow(6, 900, null, null),
            new BattleNpcRow(7, 901, null, null),
            new BattleNpcRow(8, 900, null, null, "bomb"),
        };
        var events = new[] { new EventNpcRow(1000020, 4, Midlander(), Equip(), Empty(), 1, "guard") };
        var (list, byId) = NpcCatalog.Build(battle, events, []);
        Check(list.Count(entry => entry is { Kind: NpcKind.Battle, Name: "Guard" } && entry.Look.Customize![ActorLook.Face] == 2) == 1 && list.Any(entry => entry.Id == 1)
              && list.All(entry => entry.Id != 2), "the same name and look: one entry, the first row's");
        Check(list.Any(entry => entry.Id == 3), "the same name, another face: its own entry");
        Check(list.Any(entry => entry.Id == 4), "the same look, another name: its own entry");
        Check(list.Any(entry => entry.Id == 1000020), "an event NPC with a battle NPC's name and look: its own entry, under its own kind");
        Check(list.Count(entry => entry.Name == "" && entry.Look.ModelId == 900) == 1 && list.Any(entry => entry.Id == 7), "unnamed rows merge with unnamed rows of their look only");
        Check(list.Any(entry => entry.Id == 8), "a named row of an unnamed one's look: its own entry");
        Check(list.Count == 7, "seven entries left of nine rows");
        Check(byId.Count == 9 && byId[(NpcKind.Battle, 2)].Name == "Guard" && byId[(NpcKind.Event, 1000020)].Kind == NpcKind.Event,
            "every row can still be looked up by kind and id");
        Check(new NpcLook(4, Midlander(), Gear(1), null) == new NpcLook(4, Midlander(), Gear(1), null)
              && new NpcLook(4, Midlander(), Gear(1), null).GetHashCode() == new NpcLook(4, Midlander(), Gear(1), null).GetHashCode(),
            "looks equal by content, with equal hashes");
        Check(new NpcLook(4, Midlander(), Gear(1), null) != new NpcLook(4, Midlander(), null, null)
              && new NpcLook(4, null, null, null) != new NpcLook(5, null, null, null)
              && new NpcLook(4, null, null, [default, default]) != new NpcLook(4, null, null, null)
              && new NpcLook(4, Midlander(), null, null) != new NpcLook(4, Midlander(face: 9), null, null),
            "looks differ by any part, a missing part included");
    }

    /// <summary>
    /// The de-duplication stays within a kind: a minion whose battle NPC has its name and model (Companion 1, the cherry bomb, model 427, and its
    /// battle twin) is still listed as a minion, and so are an ornament's and a mount's; within a kind the same name and look still merge.
    /// </summary>
    private static void MinionWithBattleTwin()
    {
        var battle = new[] { new BattleNpcRow(15090, 427, null, null, "cherry bomb"), new BattleNpcRow(15091, 500, null, null, "parasol") };
        var models = new[]
        {
            new ModelNpcRow(NpcKind.Minion, 1, 427, "cherry bomb"),
            new ModelNpcRow(NpcKind.Minion, 2, 427, "cherry bomb"),
            new ModelNpcRow(NpcKind.Ornament, 3, 500, "parasol"),
            new ModelNpcRow(NpcKind.Mount, 4, 600, "chocobo", 0, 0, 65536),
            new ModelNpcRow(NpcKind.Mount, 5, 600, "chocobo", 0, 0, 65536),
            new ModelNpcRow(NpcKind.Mount, 6, 600, "chocobo", 0, 0, 65537),
        };
        var (list, byId) = NpcCatalog.Build(battle, [], models);
        Check(list.Any(entry => entry is { Kind: NpcKind.Minion, Id: 1 }) && list.Any(entry => entry is { Kind: NpcKind.Battle, Id: 15090 }),
            "a minion whose battle twin has the same name and model: listed as a minion, the battle one too");
        Check(NpcCatalog.Search(list, "", NpcKinds.Minion).Single().Id == 1, "the minion list shows it once, the first row of the two");
        Check(list.Any(entry => entry is { Kind: NpcKind.Ornament, Id: 3 }) && list.Any(entry => entry is { Kind: NpcKind.Battle, Id: 15091 }), "an ornament with a battle twin: both kept");
        Check(NpcCatalog.Search(list, "", NpcKinds.Mount).Select(entry => entry.Id).SequenceEqual([4u, 6u]), "mounts: the same gear merges, other gear is its own entry");
        Check(list.Count == 6 && byId.Count == 8, "six entries of eight rows, every row still looked up");
    }

    private static void Order()
    {
        var battle = new[] { new BattleNpcRow(9, 5, null, null), new BattleNpcRow(3, 6, null, null), new BattleNpcRow(4, 7, null, null, "zu") };
        var models = new[]
        {
            new ModelNpcRow(NpcKind.Mount, 2, 8, "Ahriman"),
            new ModelNpcRow(NpcKind.Minion, 1, 9, "ahriman"),
            new ModelNpcRow(NpcKind.Ornament, 5, 10),
            new ModelNpcRow(NpcKind.Ornament, 6, 11, "baby", 1),
        };
        var (list, _) = NpcCatalog.Build(battle, [], models);
        Check(list.Select(entry => (entry.Kind, entry.Id)).SequenceEqual([(NpcKind.Mount, 2u), (NpcKind.Minion, 1u), (NpcKind.Ornament, 6u), (NpcKind.Battle, 4u),
                (NpcKind.Battle, 3u), (NpcKind.Battle, 9u), (NpcKind.Ornament, 5u)]),
            "named first by name (case ignored: baby before Zu, then kind), the unnamed after by kind and row");
    }

    private static void Search()
    {
        var (list, _) = NpcCatalog.Build(
            [new BattleNpcRow(4321, 77, null, null, "Ifrit"), new BattleNpcRow(55, 9123, null, null)],
            [new EventNpcRow(1000030, 0, Midlander(), null, Empty(), 1, "ifrit's priest")],
            [new ModelNpcRow(NpcKind.Mount, 6, 400, "Ifrit Mount")]);
        Check(NpcCatalog.Search(list, "", NpcKinds.All).Count() == 4, "blank: every entry");
        Check(NpcCatalog.Search(list, "IFRIT", NpcKinds.All).Count() == 3, "by name, case ignored");
        Check(NpcCatalog.Search(list, "ifrit", NpcKinds.Battle | NpcKinds.Event).Count() == 2, "the kinds kept");
        Check(NpcCatalog.Search(list, "ifrit", NpcKinds.None).Any() == false, "no kind: nothing");
        Check(NpcCatalog.Search(list, " 4321 ", NpcKinds.All).Single().Id == 4321, "by row id");
        Check(NpcCatalog.Search(list, "  ifrit  ", NpcKinds.All).Count() == 3, "the search trimmed");
        Check(NpcCatalog.Search(list, "9123", NpcKinds.All).Single().Id == 55, "by model id");
        Check(NpcCatalog.Search(list, "B:00000", NpcKinds.All).Single().Id == 55, "by an unnamed entry's label");
        Check(NpcCatalog.Search(list, "", NpcKinds.Mount).Single().Kind == NpcKind.Mount, "a kind alone");
        Check(NpcCatalog.Bit(NpcKind.Ornament) == NpcKinds.Ornament && NpcCatalog.Kinds.Aggregate(NpcKinds.None, (all, kind) => all | NpcCatalog.Bit(kind)) == NpcKinds.All,
            "one bit per kind, all of them All");
    }

    private static LookFields Bytes(params int[] indices) => indices.Aggregate(LookFields.None, (all, index) => all | LookBits.CustomizeByte(index));

    private static readonly NpcLook Full = new(0, Midlander(), Gear(500), [new LookWeapon(1, 1, 1, 0, 0), default]);

    private static void ModeMasks()
    {
        var frame = Bytes(0, 1, 2, 4);
        Check(NpcApply.Mask(NpcParts.Hair, Full) == Bytes(6, 7, 10, 11), "hair: hairstyle, highlights and their colours, no race");
        Check(NpcApply.Mask(NpcParts.Face, Full) == (Bytes(5, 9, 12, 13, 14, 15, 16, 17, 18, 19, 20, 24, 25) | frame),
            "face: the face, both eye colours, the features, eyebrows, nose, jaw, mouth, lips, face paint, with race, sex, body type and tribe");
        Check(NpcApply.Mask(NpcParts.Body, Full) == (Bytes(3, 8, 21, 22, 23) | frame | LookFields.ModelId),
            "body: height, skin, muscle, tail, bust and the model id, with race, sex, body type and tribe");
        Check(NpcApply.Mask(NpcParts.Gear, Full) == (LookBits.GearSlot(0) | LookBits.GearSlot(1) | LookBits.GearSlot(2) | LookBits.GearSlot(3) | LookBits.GearSlot(4)),
            "gear: head to feet");
        Check(NpcApply.Mask(NpcParts.Accessories, Full) == (LookBits.GearSlot(5) | LookBits.GearSlot(6) | LookBits.GearSlot(7) | LookBits.GearSlot(8) | LookBits.GearSlot(9)),
            "accessories: ears to the left ring");
        Check(NpcApply.Mask(NpcParts.Weapons, Full) == LookFields.Weapons, "weapons: both hands");
        Check(NpcApply.Mask(NpcParts.Customize, Full) == (LookFields.Customize | LookFields.ModelId), "customize: every byte and the model id");
        Check(NpcApply.Mask(NpcParts.Equipment, Full) == (LookFields.Gear | LookFields.Weapons), "equipment: every gear slot and both weapons");
        Check(NpcApply.Mask(NpcParts.All, Full) == (LookFields.Customize | LookFields.Gear | LookFields.Weapons | LookFields.ModelId),
            "all: never the glasses, toggles or alpha");
        Check(NpcApply.Mask(NpcParts.None, Full) == LookFields.None, "none: nothing");
        Check((NpcApply.Mask(NpcParts.Hair, Full) & NpcApply.Mask(NpcParts.Face, Full)) == LookFields.None
              && (NpcApply.Mask(NpcParts.Hair, Full) & NpcApply.Mask(NpcParts.Body, Full)) == LookFields.None
              && (NpcApply.Mask(NpcParts.Face, Full) & NpcApply.Mask(NpcParts.Body, Full)) == frame, "hair, face and body share only race, sex, body type and tribe");
        Check(NpcApply.Mask(NpcParts.Face | NpcParts.Gear, Full) == (NpcApply.Mask(NpcParts.Face, Full) | NpcApply.Mask(NpcParts.Gear, Full)), "parts add up");
        Check(ActorLook.CustomizeNames[9] == "EyeColorRight" && ActorLook.CustomizeNames[15] == "EyeColorLeft" && ActorLook.CustomizeNames[21] == "MuscleMass",
            "the indices are the names the setter uses");
    }

    private static void MasksFollowTheNpc()
    {
        var monster = new NpcLook(900, null, null, null);
        Check(NpcApply.Mask(NpcParts.All, monster) == LookFields.ModelId, "a monster: the model id alone");
        Check(NpcApply.Mask(NpcParts.Equipment, monster) == LookFields.None && NpcApply.Mask(NpcParts.Hair | NpcParts.Face, monster) == LookFields.None,
            "a monster: nothing for equipment, hair or face");
        var unarmed = Full with { Weapons = null };
        Check(NpcApply.Mask(NpcParts.Weapons, unarmed) == LookFields.None, "no weapons: none asked");
        var bare = Full with { Gear = null };
        Check(NpcApply.Mask(NpcParts.Equipment, bare) == LookFields.Weapons, "no gear: only the weapons");
        Check(NpcApply.Mask(NpcParts.Body, Full with { Customize = null }) == LookFields.ModelId, "no customize: the body is the model id alone");
    }

    private static void ParseModes()
    {
        Check(NpcApply.Parse("all") == NpcParts.All && NpcApply.Parse("ALL") == NpcParts.All, "all, case ignored");
        Check(NpcApply.Parse("customize") == NpcParts.Customize && NpcApply.Parse("appearance") == NpcParts.Customize, "customize and appearance");
        Check(NpcApply.Parse("equipment") == NpcParts.Equipment, "equipment");
        Check(NpcApply.Parse("gear") == NpcParts.Gear, "gear alone is head to feet");
        Check(NpcApply.Parse("gear,hair") == (NpcParts.Gear | NpcParts.Hair) && NpcApply.Parse("Face Body") == (NpcParts.Face | NpcParts.Body)
              && NpcApply.Parse(" accessories , weapons ") == (NpcParts.Accessories | NpcParts.Weapons), "names joined by commas or spaces");
        Check(NpcApply.Parse("hat") == null && NpcApply.Parse("gear,hat") == null, "an unknown name: refused");
        Check(NpcApply.Parse("") == null && NpcApply.Parse(null) == null && NpcApply.Parse(" , ") == null, "none: refused");
        Check(NpcApply.Describe(NpcParts.All) == "gear, accessories, weapons, hair, face, body" && NpcApply.Describe(NpcParts.None) == "nothing"
              && NpcApply.Describe(NpcParts.Hair | NpcParts.Weapons) == "weapons, hair", "described in order");
        Check(NpcApply.Each.Select(NpcApply.Name).All(name => NpcApply.Parse(name) is { } part && NpcApply.Name(part) == name), "each part's name parses back");
    }

    private static void TargetMerge()
    {
        var now = AppearanceScenarios.Look() with { Glasses = [3, 4], HatHidden = true, Alpha = 0.5f, ModelId = 0 };
        var npc = new NpcLook(1234, Midlander(face: 3, hair: 9), Gear(700, 2), [new LookWeapon(3001, 1, 1, 0, 0), new LookWeapon(3101, 1, 1, 0, 0)]);
        foreach (var parts in new[] { NpcParts.All, NpcParts.Hair, NpcParts.Face, NpcParts.Body, NpcParts.Gear, NpcParts.Accessories, NpcParts.Weapons, NpcParts.Equipment })
        {
            var (target, asked) = NpcApply.Target(now, npc, parts);
            Check(asked == NpcApply.Mask(parts, npc), $"{NpcApply.Describe(parts)}: asked is the mask");
            Check((now.Diff(target) & ~asked) == LookFields.None, $"{NpcApply.Describe(parts)}: nothing outside the mask changes");
            Check(target.Diff(target.Merge(now with
            {
                Customize = npc.Customize!,
                Gear = npc.Gear!,
                Weapons = npc.Weapons!,
                ModelId = npc.ModelId,
            }, asked)) == LookFields.None, $"{NpcApply.Describe(parts)}: the masked parts are the NPC's");
            Check(target.Glasses.SequenceEqual([(ushort)3, (ushort)4]) && target.HatHidden && target.Alpha == 0.5f, $"{NpcApply.Describe(parts)}: glasses, hat and alpha kept");
        }
        var (bodied, _) = NpcApply.Target(now, npc, NpcParts.Body);
        Check(bodied.ModelId == 1234, "the body takes the model id");
        var (geared, _) = NpcApply.Target(now, npc, NpcParts.Gear);
        Check(geared.ModelId == 0 && geared.Gear[4] == npc.Gear![4] && geared.Gear[5] == now.Gear[5], "gear: head to feet only, the model id kept");
        var monster = new NpcLook(900, null, null, null);
        var (beast, beastAsked) = NpcApply.Target(now, monster, NpcParts.All);
        Check(beastAsked == LookFields.ModelId && beast.Diff(now) == LookFields.ModelId && beast.Customize.SequenceEqual(now.Customize),
            "a monster: the model id alone, the actor's customize kept");
        Check(now.ModelId == 0 && now.Gear[0] == AppearanceScenarios.Look().Gear[0], "the look applied to is unchanged");
    }

    /// <summary>
    /// A mount applied onto an actor (the Appearance window's NPC tab, npc_apply: its kind given) asks only for the head, body, legs and feet its
    /// Mount row sets: Equipment or All from the Company Chocobo leaves the actor's hands and accessories as they are. A spawn's file (no kind)
    /// still takes every slot.
    /// </summary>
    private static void MountKeepsAccessories()
    {
        var mount = NpcCatalog.Model(new ModelNpcRow(NpcKind.Mount, 1, 1, "company chocobo", 0, 0, 65536, 65536, 65537))!;
        var fourSlots = LookBits.GearSlot(GearSlot.Head) | LookBits.GearSlot(GearSlot.Body) | LookBits.GearSlot(GearSlot.Legs) | LookBits.GearSlot(GearSlot.Feet);
        Check(NpcApply.Mask(NpcParts.Equipment, mount.Look, mount.Kind) == fourSlots, "a mount's equipment: head, body, legs and feet only");
        Check(NpcApply.Mask(NpcParts.Accessories, mount.Look, mount.Kind) == LookFields.None, "a mount's accessories: none asked");
        Check(NpcApply.Mask(NpcParts.All, mount.Look, mount.Kind) == (fourSlots | LookFields.ModelId), "a mount's all: the four slots and the model id");
        Check(NpcApply.Mask(NpcParts.Equipment, mount.Look) == LookFields.Gear, "without a kind (a spawn's file): every gear slot, as before");
        Check(NpcApply.Mask(NpcParts.Equipment, Full, NpcKind.Event) == NpcApply.Mask(NpcParts.Equipment, Full), "another kind: every slot it has");

        var (game, looks) = Make();
        var worn = Gear(800, 3);
        game.Actors[You].Data = game.Actors[You].Data with { Gear = worn };
        game.Actors[You].DrawnGear = worn;
        var now = game.Actors[You].Drawn;
        var (target, asked) = NpcApply.Target(now, mount.Look, NpcParts.Equipment, mount.Kind);
        Check(NpcCatalog.MountSlots.All(slot => target.Gear[slot] == mount.Look.Gear![slot]), "the mount's four slots go on");
        Check(Enumerable.Range(0, ActorLook.GearSlots).Where(slot => !NpcCatalog.MountSlots.Contains(slot)).All(slot => target.Gear[slot] == now.Gear[slot]),
            "the hands, ears, neck, wrists and rings stay the actor's");
        var (_, problem) = looks.Set(You, target, asked);
        Check(problem == null && Enumerable.Range(GearSlot.Ears, ActorLook.GearSlots - GearSlot.Ears).All(slot => game.Count($"SetGear {You} {slot}") == 0)
              && game.Count($"SetGear {You} {GearSlot.Hands}") == 0, "set on the actor: no accessory or hands call");
        Check(Enumerable.Range(GearSlot.Ears, ActorLook.GearSlots - GearSlot.Ears).All(slot => game.Actors[You].Drawn.Gear[slot] == now.Gear[slot]),
            "the actor still wears its accessories");
    }

    private static (AppearanceScenarios.FakeGame Game, ActorAppearances Looks) Make()
    {
        var game = new AppearanceScenarios.FakeGame();
        game.Add(You, YourAddress);
        return (game, new ActorAppearances(game));
    }

    private static void Finish(ActorAppearances looks)
    {
        for (var frame = 0; frame < 10 && looks.Redrawing(You) != null; frame++)
            looks.Step();
    }

    private static void ApplyEquipmentInPlace()
    {
        var (game, looks) = Make();
        var npc = new NpcLook(0, Midlander(), Gear(700, 2), [new LookWeapon(3001, 1, 1, 4, 0), new LookWeapon(3101, 1, 1, 0, 0)]);
        var (target, asked) = NpcApply.Target(game.Actors[You].Drawn, npc, NpcParts.Equipment);
        var (outcome, problem) = looks.Set(You, target, asked);
        Check(problem == null && outcome!.Path == "in place" && !outcome.Redrawing, "equipment on a human: in place");
        Check(Enumerable.Range(0, 10).All(slot => game.Count($"SetGear {You} {slot}") == 1) && game.Count($"SetWeapon {You} 0") == 1 && game.Count($"SetWeapon {You} 1") == 1,
            "every gear slot and both weapons set once");
        Check(game.Count($"UpdateCustomize {You}") == 0 && looks.Overrides.Find(You)?.Fields == (outcome.Changed & LookOverrides.Kept),
            "no customize call; the gear and weapons changed held for a later redraw");
        Check(game.Actors[You].Drawn.Gear.SequenceEqual(npc.Gear!) && game.Actors[You].Drawn.Weapons.SequenceEqual(npc.Weapons!), "the actor wears the NPC's equipment");
    }

    private static void ApplyAllRedraws()
    {
        var (game, looks) = Make();
        var first = game.Actors[You].Drawn;
        var npc = NpcCatalog.Event(new EventNpcRow(1000060, 0, Midlander(), Equip(), Empty(), 1, "guard"))!.Look;
        var (target, asked) = NpcApply.Target(first, npc, NpcParts.All);
        var (outcome, problem) = looks.Set(You, target, asked);
        Check(problem == null && outcome!.Redrawing && (outcome.RedrawCause & LookBits.CustomizeByte(ActorLook.Sex)) != 0, "another sex and face: a redraw");
        var entry = looks.Overrides.Find(You);
        Check(entry != null && entry.Fields == (outcome!.Changed & LookOverrides.Kept), "the override holds exactly the parts that changed");
        Check((entry!.Fields & LookFields.ModelId) == 0, "the model id, unchanged at 0, isn't held");
        Finish(looks);
        Check(looks.Redrawing(You) == null && game.Actors[You].Drawn.Customize.SequenceEqual(Midlander()) && game.Actors[You].Drawn.Gear.SequenceEqual(Equip().Gear),
            "after the redraw the actor reads as the NPC");
    }

    private static void MonsterAndBack()
    {
        var (game, looks) = Make();
        var first = game.Actors[You].Drawn;
        var monster = NpcCatalog.Battle(new BattleNpcRow(20, 900, null, null))!.Look;
        var (beast, beastAsked) = NpcApply.Target(first, monster, NpcParts.All);
        var (outcome, problem) = looks.Set(You, beast, beastAsked);
        Check(problem == null && outcome!.Redrawing && outcome.Changed == LookFields.ModelId && outcome.RedrawCause == LookFields.ModelId,
            "a monster: the model id alone, by a redraw");
        Check(looks.Overrides.Find(You) is { Fields: LookFields.ModelId } entry && entry.Values.ModelId == 900, "the override replays model 900");
        Finish(looks);
        // The fake's draw object doesn't turn into a monster by itself.
        game.Actors[You].Human = false;
        Check(game.Actors[You].Drawn.ModelId == 900 && game.Actors[You].Drawn.Customize.SequenceEqual(first.Customize), "the monster's model, the actor's customize kept");

        var human = NpcCatalog.Event(new EventNpcRow(1000040, 0, Midlander(), null, Empty(), 1, "lyse"))!.Look;
        var (back, backAsked) = NpcApply.Target(game.Actors[You].Drawn, human, NpcParts.Customize);
        Check((backAsked & LookFields.ModelId) != 0 && back.ModelId == 0, "a human NPC's appearance asks for model 0");
        var (again, why) = looks.Set(You, back, backAsked);
        Check(why == null && again!.Redrawing && (again.Changed & LookFields.ModelId) != 0, "back to model 0 by a redraw");
        Check(looks.Overrides.Find(You)!.Values.ModelId == 0, "the override now replays model 0");
        Finish(looks);
        game.Actors[You].Human = true;
        Check(game.Actors[You].Drawn.ModelId == 0 && game.Actors[You].Drawn.Customize.SequenceEqual(Midlander()), "a human again, with the NPC's customize");
    }

    /// <summary>
    /// A battle NPC with customize always has a model id (Brio's filter drops model 0), so applying all of it asks for that model with the
    /// customize. The setter takes both as they are: the sanitizer still checks the bytes, but the file check is for model 0 only, and the
    /// override replays the model with the customize. Whether the game draws such a model id as a human is p7-map check 6, in game.
    /// </summary>
    private static void HumanBattleModel()
    {
        var (game, looks) = Make();
        var first = game.Actors[You].Drawn;
        var npc = NpcCatalog.Battle(new BattleNpcRow(30, 3, Midlander(face: 7), Equip(), "garlean"))!.Look;
        var (target, asked) = NpcApply.Target(first, npc, NpcParts.All);
        Check(target.ModelId == 3 && (asked & LookFields.ModelId) != 0 && (asked & LookBits.CustomizeByte(ActorLook.Face)) != 0, "model 3 asked for with the customize");
        game.Files = [];
        var (outcome, problem) = looks.Set(You, target, asked);
        Check(problem == null && outcome!.Redrawing && (outcome.Changed & LookFields.ModelId) != 0, "taken by a redraw; no face file asked for under a model id other than 0");
        Check(looks.Overrides.Find(You) is { } entry && entry.Values.ModelId == 3 && (entry.Fields & LookFields.ModelId) != 0
              && (entry.Fields & LookBits.CustomizeByte(ActorLook.Face)) != 0 && entry.Values.Customize[ActorLook.Face] == 7,
            "the override replays model 3 with the NPC's face");
        var child = Midlander();
        child[ActorLook.Race] = 5;
        child[ActorLook.Tribe] = 9;
        child[ActorLook.BodyType] = LookSanitizer.Young;
        var (young, youngAsked) = NpcApply.Target(first, new NpcLook(3, child, null, null), NpcParts.All);
        Check(Make().Looks.Set(You, young, youngAsked).Problem is { } refused && refused.Contains("Body type 4"), "the sanitizer still refuses a body type no player tribe allows");
    }

    private static void ApplyRefused()
    {
        var (game, looks) = Make();
        // A Roegadyn (race 5, tribe 9) child: the young body type no player Roegadyn has.
        var child = Midlander();
        child[ActorLook.Race] = 5;
        child[ActorLook.Tribe] = 9;
        child[ActorLook.BodyType] = LookSanitizer.Young;
        var npc = new NpcLook(0, child, null, null);
        var (target, asked) = NpcApply.Target(game.Actors[You].Drawn, npc, NpcParts.Customize);
        var (outcome, problem) = looks.Set(You, target, asked);
        Check(outcome == null && problem != null && problem.Contains("Body type 4"), "an NPC body type no player tribe allows: refused by the sanitizer");
        Check(game.Calls.Count == 0 && looks.Baseline.Count == 0 && looks.Overrides.Count == 0, "nothing written, no baseline, no override");
        var (hair, hairAsked) = NpcApply.Target(game.Actors[You].Drawn, npc, NpcParts.Hair);
        Check(looks.Set(You, hair, hairAsked).Problem == null, "its hair alone still goes on");

        game.Files = [];
        var (face, faceAsked) = NpcApply.Target(game.Actors[You].Drawn, new NpcLook(0, Midlander(face: 7), null, null), NpcParts.Face);
        Check(looks.Set(You, face, faceAsked).Problem is { } missing && missing.Contains("Face 7"), "a face without a model file: refused by the file check");
    }

    private static void RevertAfterApply()
    {
        var (game, looks) = Make();
        var first = game.Actors[You].Drawn;
        var npc = NpcCatalog.Event(new EventNpcRow(1000050, 0, Midlander(), Equip(), Empty(), 1, "guard"))!.Look;
        var (target, asked) = NpcApply.Target(first, npc, NpcParts.All);
        looks.Set(You, target, asked);
        Finish(looks);
        Check(game.Actors[You].Drawn.Diff(first) != LookFields.None, "the NPC is on");
        var (outcome, problem) = looks.Revert(You);
        Check(problem == null && outcome!.Redrawing && looks.Overrides.Count == 0, "Revert: a redraw, the override dropped first");
        Finish(looks);
        Check(game.Actors[You].Drawn.Diff(first) == LookFields.None, "Revert: the actor as first read");
    }

    /// <summary>
    /// A spawn of an NPC queues its look as a file (the Actors + menu's NPC pickers, npc_spawn): with any parts, the file asks for what the
    /// NPC apply asks and gives the same look, for a human NPC, a monster, a mount, and NPCs without gear or weapons; it carries the model id, never the
    /// glasses, transparency or a colour, and doesn't share the NPC's arrays.
    /// </summary>
    private static void SpawnFileMatchesApply()
    {
        var now = AppearanceScenarios.Look() with { Glasses = [3, 4], Alpha = 0.5f, ModelId = 0 };
        var looks = new (string Name, NpcLook Look)[]
        {
            ("a human NPC", Full),
            ("a battle NPC with a model id", new NpcLook(3, Midlander(face: 7), Gear(700, 2), [new LookWeapon(3001, 1, 1, 0, 0), default])),
            ("a monster", new NpcLook(900, null, null, null)),
            ("a mount", NpcCatalog.Model(new ModelNpcRow(NpcKind.Mount, 1, 1, "company chocobo", 0, 0, 65536, 65536, 65537))!.Look),
            ("no gear", Full with { Gear = null }),
            ("no weapons", Full with { Weapons = null }),
        };
        foreach (var (name, look) in looks)
        {
            var file = NpcApply.File(look);
            Check(file.Look.ModelId == look.ModelId && (file.Present & LookFields.ModelId) != 0, $"{name}: the model id");
            Check((file.Present & (LookFields.Glasses | LookFields.Alpha)) == LookFields.None && file.Held.Count == 0 && file.Nickname == null,
                $"{name}: no glasses, transparency, colour or nickname");
            Check(file.Look.Problem == null, $"{name}: a whole look");
            foreach (var parts in new[] { NpcParts.All, NpcParts.Customize, NpcParts.Equipment, NpcParts.Hair, NpcParts.Face, NpcParts.Body, NpcParts.Gear, NpcParts.Accessories, NpcParts.Weapons })
            {
                Check(CharaApply.Mask(parts, file) == NpcApply.Mask(parts, look), $"{name}, {NpcApply.Describe(parts)}: the file asks for what the NPC apply asks");
                var (fromFile, _) = CharaApply.Target(now, file, parts);
                var (fromNpc, _) = NpcApply.Target(now, look, parts);
                Check(fromFile.Diff(fromNpc) == LookFields.None && fromFile.Glasses.SequenceEqual(now.Glasses) && fromFile.Alpha == now.Alpha,
                    $"{name}, {NpcApply.Describe(parts)}: the same look, glasses and transparency kept");
            }
        }
        var bytes = Midlander();
        var npc = new NpcLook(0, bytes, Gear(500), [default, default]);
        var made = NpcApply.File(npc);
        made.Look.Customize[0] = 99;
        made.Look.Gear[0] = default;
        Check(bytes[0] == 1 && npc.Gear![0] == Gear(500)[0], "the file's arrays are its own");
    }

    private static void SpawnNames()
    {
        Check(NpcCatalog.SpawnName("Ifrit", []) == "Ifrit", "a free label as it is");
        Check(NpcCatalog.SpawnName(" Ifrit ", ["Pose One", "You"]) == "Ifrit", "trimmed; other names don't matter");
        Check(NpcCatalog.SpawnName("Ifrit", ["ifrit"]) == "Ifrit 2", "taken, case ignored: numbered from 2");
        Check(NpcCatalog.SpawnName("Ifrit", ["Ifrit", "Ifrit 2", "IFRIT 3"]) == "Ifrit 4", "the first number free");
        Check(NpcCatalog.SpawnName("Ifrit", ["Ifrit 2"]) == "Ifrit", "a numbered name alone doesn't take the label");
        Check(NpcCatalog.SpawnName("  ", ["Pose One"]) == null && NpcCatalog.SpawnName("", []) == null, "a blank label: no list name, the spawn keeps its own");
        var label = new string('a', ActorNames.MaxLength + 5);
        var first = NpcCatalog.SpawnName(label, [])!;
        Check(first.Length == ActorNames.MaxLength, "a long label cut to the list's most characters");
        var second = NpcCatalog.SpawnName(label, [first])!;
        Check(second.Length == ActorNames.MaxLength && second.EndsWith(" 2", StringComparison.Ordinal), "cut further for its number, the number kept");
        var unnamed = NpcCatalog.Battle(new BattleNpcRow(77, 5, null, null))!;
        Check(NpcCatalog.SpawnName(unnamed.Label, []) == "B:0000077", "an unnamed NPC: its row label");
    }

    private static T? Finished<T>(SheetRead<T> sheets) where T : class
    {
        for (var i = 0; i < 500 && sheets.Ask() == null; i++)
            Thread.Sleep(10);
        return sheets.Done;
    }

    /// <summary>The sheets' read (<see cref="SheetRead{T}"/>): started by the first ask, on another thread, once; a read that throws gives a result too.</summary>
    static void SheetsReadOffTheCaller()
    {
        using var gate = new ManualResetEventSlim();
        var reads = 0;
        var reader = 0;
        using var sheets = new SheetRead<string>(_ =>
        {
            Interlocked.Increment(ref reads);
            reader = Environment.CurrentManagedThreadId;
            gate.Wait(500);
            return "list";
        }, error => error.Message);
        Check(sheets.Done == null && reads == 0, "nothing is read before the first ask");
        Check(sheets.Ask() == null && sheets.Ask() == null, "null while the lists are read");
        gate.Set();
        Check(Finished(sheets) == "list" && sheets.Ask() == "list" && reads == 1 && reader != Environment.CurrentManagedThreadId, "then the lists, read once on another thread");

        using var failing = new SheetRead<string>(_ => throw new InvalidDataException("bad sheet"), error => error.Message);
        Check(Finished(failing) == "bad sheet", "a read that throws ends with what is made of its error");
    }

    static void SheetReadStopped()
    {
        using var started = new ManualResetEventSlim();
        var ended = false;
        var sheets = new SheetRead<string>(stop =>
        {
            started.Set();
            stop.WaitHandle.WaitOne(1000);
            Thread.Sleep(50);
            ended = stop.IsCancellationRequested;
            return "part of it";
        }, error => error.Message);
        sheets.Ask();
        started.Wait(5000);
        sheets.Dispose();
        Check(ended, "the dispose stops a read under way and waits for its end");
        Check(sheets.Done == null && sheets.Ask() == null, "a read cut short is never given");
        var unasked = new SheetRead<string>(_ => "list", error => error.Message);
        unasked.Dispose();
        Check(unasked.Ask() == null && unasked.Done == null, "nothing is read after the dispose");
    }
}
