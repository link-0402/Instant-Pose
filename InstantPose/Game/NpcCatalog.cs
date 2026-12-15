using System.Numerics;

namespace InstantPose.Game;

/// <summary>The kinds of the NPC library: battle NPCs (BNpcBase), event NPCs (ENpcBase), and Brio's mounts, minions and ornaments.</summary>
internal enum NpcKind
{
    Battle,
    Event,
    Mount,
    Minion,
    Ornament,
}

/// <summary>The kinds a search keeps, one bit each (<see cref="NpcCatalog.Bit"/>).</summary>
[Flags]
internal enum NpcKinds
{
    None = 0,
    Battle = 1 << (int)NpcKind.Battle,
    Event = 1 << (int)NpcKind.Event,
    Mount = 1 << (int)NpcKind.Mount,
    Minion = 1 << (int)NpcKind.Minion,
    Ornament = 1 << (int)NpcKind.Ornament,
    All = Battle | Event | Mount | Minion | Ornament,
}

/// <summary>
/// What an NPC apply takes from the NPC (Ktisis's <c>SaveModes</c> for NPCs and <c>.chara</c> files, <c>Editor/Characters/EntityCharaConverter.cs</c>,
/// GPL-3.0): the gear (head to feet), the accessories, the weapons, the hair, the face and the body (with the model id). Race, sex, body type and
/// tribe come with the face or the body.
/// </summary>
[Flags]
internal enum NpcParts
{
    None = 0,
    Gear = 1,
    Accessories = 2,
    Weapons = 4,
    Hair = 8,
    Face = 16,
    Body = 32,
    Equipment = Gear | Accessories | Weapons,
    Customize = Hair | Face | Body,
    All = Equipment | Customize,
}

/// <summary>The equipment of an NpcEquip row, or an ENpcBase row's own columns: the ten gear slots in <see cref="ActorLook.GearNames"/>'s order and the main and off hand, dyes included.</summary>
internal sealed record NpcEquipRow(LookGear[] Gear, LookWeapon[] Weapons);

/// <summary>
/// The look an NPC gives: its model id (ModelChara row; 0 for a player race), and its customize bytes, gear and weapons where it has them (null
/// where not). Equal when every part is, by content.
/// </summary>
internal sealed record NpcLook(int ModelId, byte[]? Customize, LookGear[]? Gear, LookWeapon[]? Weapons)
{
    public bool Equals(NpcLook? other) => other is not null && ModelId == other.ModelId && Same(Customize, other.Customize) && Same(Gear, other.Gear)
                                          && Same(Weapons, other.Weapons);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(ModelId);
        foreach (var value in Customize ?? [])
            hash.Add(value);
        foreach (var value in Gear ?? [])
            hash.Add(value);
        foreach (var value in Weapons ?? [])
            hash.Add(value);
        return hash.ToHashCode();
    }

    private static bool Same<T>(T[]? a, T[]? b) => a == null ? b == null : b != null && a.SequenceEqual(b);
}

/// <summary>One NPC of the library: its kind, row id, name as the sheets give it (empty when none), look and icon (0 when none).</summary>
internal sealed record NpcEntry(NpcKind Kind, uint Id, string Name, NpcLook Look, uint Icon = 0)
{
    /// <summary>The name shown: the sheets' name, or <see cref="NpcCatalog.Unnamed"/>.</summary>
    public string Label => Name.Length > 0 ? Name : NpcCatalog.Unnamed(Kind, Id);
}

/// <summary>A BNpcBase row as the catalog takes it: its model, its BNpcCustomize bytes and NpcEquip row (null when it has none), and its BNpcName (LuminaSupplemental's link).</summary>
internal readonly record struct BattleNpcRow(uint Id, uint ModelId, byte[]? Customize, NpcEquipRow? Equip, string Name = "", sbyte Article = 0);

/// <summary>
/// An ENpcBase row as the catalog takes it: its model, its customize columns, its NpcEquip row (null when it has none), its own equipment
/// columns, and its ENpcResident row's map, name and article.
/// </summary>
internal readonly record struct EventNpcRow(uint Id, uint ModelId, byte[] Customize, NpcEquipRow? Equip, NpcEquipRow Own, byte Map, string Name = "",
    sbyte Article = 0);

/// <summary>
/// A Mount, Companion or Ornament row as the catalog takes it: its model (ModelChara row), name, article and icon, and a Mount row's
/// EquipHead, EquipBody, EquipLeg and EquipFoot as the sheet packs them (0 for the others).
/// </summary>
internal readonly record struct ModelNpcRow(NpcKind Kind, uint Id, uint ModelId, string Name = "", sbyte Article = 0, uint Icon = 0, int EquipHead = 0,
    int EquipBody = 0, int EquipLeg = 0, int EquipFoot = 0);

/// <summary>
/// The NPC library free of the game (p7-map row P7.6, section 4). The looks after Brio's <c>Game/Actor/Appearance/ActorAppearance.cs</c>
/// (<c>FromBNpc</c>, <c>FromENpc</c>, <c>FromNpcEquip</c>, lines 79 to 336, GPL-3.0): a battle NPC's BNpcCustomize bytes and NpcEquip row; an
/// event NPC's own customize columns, its NpcEquip row and then its own equipment columns over it (a non-zero model replaces the slot's, dyes
/// 0; non-zero dyes replace the slot's dyes); a minion's or ornament's model alone (Brio's <c>ActorAppearanceTypes.cs</c>); a mount's model
/// with its Mount row's gear (<see cref="MountGear"/>; Brio takes the model alone, and a spawn given only the model drew a chocobo's barding
/// without its body). After Ktisis (<c>Services/Data/NpcService.cs</c>, <c>GameData/Excel/BattleNpc.cs</c>, <c>ResidentNpc.cs</c> and
/// <c>EntityCharaConverter.cs</c>, GPL-3.0): customize bytes all 0 and gear all 0 (but a mount's) count as none; only event NPCs with a resident
/// map; one entry per name and look within a kind (Ktisis's is across battle and event NPCs; Brio's selector has none); names by its
/// <c>FormatName</c>. Brio's filters (<c>Resources/GameDataProvider.cs</c>): a battle NPC, mount or minion with a model, an ornament with one.
/// Brio's search (<c>UI/Controls/Selectors/NpcSelector.cs</c>): the name, row id and model id. No game access: the offline tests compile this file.
/// </summary>
internal static class NpcCatalog
{
    public static readonly NpcKind[] Kinds = [NpcKind.Battle, NpcKind.Event, NpcKind.Mount, NpcKind.Minion, NpcKind.Ornament];

    public static NpcKinds Bit(NpcKind kind) => (NpcKinds)(1 << (int)kind);

    public static string KindName(NpcKind kind) => kind switch
    {
        NpcKind.Battle => "Battle NPC",
        NpcKind.Event => "Event NPC",
        NpcKind.Mount => "Mount",
        NpcKind.Minion => "Minion",
        _ => "Ornament",
    };

    /// <summary>The label of an entry without a name: Ktisis's "B:0001234" and "E:0001234", "Mount 12" for the others.</summary>
    public static string Unnamed(NpcKind kind, uint id) => kind switch
    {
        NpcKind.Battle => $"B:{id:D7}",
        NpcKind.Event => $"E:{id:D7}",
        _ => $"{KindName(kind)} {id}",
    };

    /// <summary>Ktisis's <c>FormatName</c>: a name whose article is 1 as it is; else each word capitalised, but for "of", "the" and "and" after the first and one-letter words.</summary>
    public static string FormatName(string name, sbyte article)
    {
        name = name.Trim();
        if (name.Length == 0 || article == 1)
            return name;
        return string.Join(' ', name.Split(' ').Select((word, index) =>
            word.Length <= 1 || index > 0 && word is "of" or "the" or "and" ? word : char.ToUpperInvariant(word[0]) + word[1..]));
    }

    /// <summary>The customize bytes, or null when there are none: not 26 of them, or all 0 (Ktisis's invalid customize).</summary>
    public static byte[]? Customize(byte[]? bytes) => bytes is { Length: ActorLook.CustomizeSize } && bytes.Any(value => value != 0) ? bytes : null;

    /// <summary>
    /// The gear and weapons of an NpcEquip row with an ENpcBase row's own columns over it (Brio's order): a slot whose own model is set takes it
    /// with dyes 0, a slot whose own first dye is set takes both own dyes. Null for both without either row; the gear null when every slot is
    /// empty (Ktisis's invalid equipment).
    /// </summary>
    public static (LookGear[]? Gear, LookWeapon[]? Weapons) Equipment(NpcEquipRow? equip, NpcEquipRow? own)
    {
        if (equip == null && own == null)
            return (null, null);
        var gear = equip?.Gear is { Length: ActorLook.GearSlots } fromEquip ? (LookGear[])fromEquip.Clone() : new LookGear[ActorLook.GearSlots];
        var weapons = equip?.Weapons is { Length: ActorLook.WeaponSlots } armed ? (LookWeapon[])armed.Clone() : new LookWeapon[ActorLook.WeaponSlots];
        if (own != null)
        {
            for (var slot = 0; slot < Math.Min(ActorLook.GearSlots, own.Gear.Length); slot++)
            {
                var mine = own.Gear[slot];
                if (mine.Id != 0 || mine.Variant != 0)
                    gear[slot] = new LookGear(mine.Id, mine.Variant, 0, 0);
                if (mine.Stain0 != 0)
                    gear[slot] = gear[slot] with { Stain0 = mine.Stain0, Stain1 = mine.Stain1 };
            }
            for (var slot = 0; slot < Math.Min(ActorLook.WeaponSlots, own.Weapons.Length); slot++)
            {
                var mine = own.Weapons[slot];
                if (mine.Id != 0 || mine.Type != 0 || mine.Variant != 0)
                    weapons[slot] = new LookWeapon(mine.Id, mine.Type, mine.Variant, 0, 0);
                if (mine.Stain0 != 0)
                    weapons[slot] = weapons[slot] with { Stain0 = mine.Stain0, Stain1 = mine.Stain1 };
            }
        }
        return (gear.All(slot => slot == default) ? null : gear, weapons);
    }

    /// <summary>A battle NPC's entry, or null for row 0 or a row without a model (Brio's filter).</summary>
    public static NpcEntry? Battle(BattleNpcRow row)
    {
        if (row.Id == 0 || row.ModelId == 0)
            return null;
        var (gear, weapons) = Equipment(row.Equip, null);
        return new NpcEntry(NpcKind.Battle, row.Id, FormatName(row.Name, row.Article), new NpcLook((int)row.ModelId, Customize(row.Customize), gear, weapons));
    }

    /// <summary>An event NPC's entry, or null for row 0 or a row without a resident map (Ktisis's resident filter).</summary>
    public static NpcEntry? Event(EventNpcRow row)
    {
        if (row.Id == 0 || row.Map == 0)
            return null;
        var (gear, weapons) = Equipment(row.Equip, row.Own);
        return new NpcEntry(NpcKind.Event, row.Id, FormatName(row.Name, row.Article), new NpcLook((int)row.ModelId, Customize(row.Customize), gear, weapons));
    }

    /// <summary>
    /// A mount's, minion's or ornament's entry, or null for row 0 or a row without a model: a minion or ornament its model alone, a mount its
    /// model and <see cref="MountGear"/>.
    /// </summary>
    public static NpcEntry? Model(ModelNpcRow row)
    {
        if (row.Id == 0 || row.ModelId == 0 || row.Kind is NpcKind.Battle or NpcKind.Event)
            return null;
        var gear = row.Kind == NpcKind.Mount ? MountGear(row.EquipHead, row.EquipBody, row.EquipLeg, row.EquipFoot) : null;
        return new NpcEntry(row.Kind, row.Id, FormatName(row.Name, row.Article), new NpcLook((int)row.ModelId, null, gear, null), row.Icon);
    }

    /// <summary>
    /// The gear slots a Mount row sets (<see cref="MountGear"/>): head, body, legs and feet. An apply onto an actor asks only for these
    /// (<see cref="NpcApply.SetsSlot"/>); a spawn's file takes every slot.
    /// </summary>
    public static readonly int[] MountSlots = [GearSlot.Head, GearSlot.Body, GearSlot.Legs, GearSlot.Feet];

    /// <summary>
    /// A mount's gear from its Mount row's EquipHead, EquipBody, EquipLeg and EquipFoot, each the model id in the low 16 bits and the variant
    /// above (row 1, the Company Chocobo: 65536, 65536, 65537 and 0, so 0 v1, 0 v1, 1 v1 and none), dyes 0. Every other slot is empty, and the
    /// gear is there even when all four are 0, so a spawn cloned from your character doesn't keep your gear on the mount.
    /// </summary>
    public static LookGear[] MountGear(int head, int body, int legs, int feet)
    {
        var gear = new LookGear[ActorLook.GearSlots];
        gear[GearSlot.Head] = GearModel.Gear((uint)head);
        gear[GearSlot.Body] = GearModel.Gear((uint)body);
        gear[GearSlot.Legs] = GearModel.Gear((uint)legs);
        gear[GearSlot.Feet] = GearModel.Gear((uint)feet);
        return gear;
    }

    /// <summary>
    /// The library: every row's entry, by (kind, id) for a lookup, and the list shown, one entry per kind, name and look (Ktisis's
    /// de-duplication within each kind, so a minion whose battle NPC has its name and model is still a minion; the first row of a kind kept; an
    /// unnamed entry merges only with unnamed ones), named first by name, then by kind and id.
    /// </summary>
    public static (List<NpcEntry> List, Dictionary<(NpcKind Kind, uint Id), NpcEntry> ById) Build(IEnumerable<BattleNpcRow> battle, IEnumerable<EventNpcRow> events,
        IEnumerable<ModelNpcRow> models)
    {
        var all = new List<NpcEntry>();
        all.AddRange(battle.Select(Battle).OfType<NpcEntry>());
        all.AddRange(events.Select(Event).OfType<NpcEntry>());
        all.AddRange(models.Select(Model).OfType<NpcEntry>());
        var byId = new Dictionary<(NpcKind, uint), NpcEntry>();
        foreach (var entry in all)
            byId.TryAdd((entry.Kind, entry.Id), entry);
        var list = all.DistinctBy(entry => (entry.Kind, entry.Name, entry.Look)).ToList();
        list.Sort((a, b) => (a.Name.Length == 0).CompareTo(b.Name.Length == 0) is var blank and not 0 ? blank
            : string.Compare(a.Name, b.Name, StringComparison.InvariantCultureIgnoreCase) is var byName and not 0 ? byName
            : a.Kind.CompareTo(b.Kind) is var byKind and not 0 ? byKind
            : a.Id.CompareTo(b.Id));
        return (list, byId);
    }

    /// <summary>The entries of the kinds whose label, row id or model id holds the search (case ignored), Brio's search.</summary>
    public static IEnumerable<NpcEntry> Search(IEnumerable<NpcEntry> entries, string search, NpcKinds kinds)
    {
        search = search.Trim();
        return entries.Where(entry => (kinds & Bit(entry.Kind)) != 0 &&
                                      (search.Length == 0 || $"{entry.Label} {entry.Id} {entry.Look.ModelId}".Contains(search, StringComparison.InvariantCultureIgnoreCase)));
    }

    /// <summary>
    /// The list name for a spawn of an NPC: its label, else the label with " 2", " 3" and on, the first that no name in <paramref name="taken"/>
    /// has (case ignored), cut to <see cref="ActorNames.MaxLength"/> with the number kept; null for a blank label, which leaves the spawn its own
    /// name. The game object keeps its own name, which Penumbra, Glamourer and Customize+ know it by.
    /// </summary>
    public static string? SpawnName(string label, IEnumerable<string> taken)
    {
        var name = label.Trim();
        if (name.Length == 0)
            return null;
        var used = taken.Select(other => other.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var number = 1; ; number++)
        {
            var suffix = number == 1 ? string.Empty : $" {number}";
            var head = name.Length + suffix.Length > ActorNames.MaxLength ? name[..(ActorNames.MaxLength - suffix.Length)].TrimEnd() : name;
            if (!used.Contains(head + suffix))
                return head + suffix;
        }
    }
}

/// <summary>
/// An NPC's look applied through <see cref="ActorAppearances.Set"/> with the parts asked for (Ktisis's modes, <c>EntityCharaConverter.cs</c>
/// lines 115 to 194, GPL-3.0, its <c>.chara</c> table for the customize bytes): the hair is the hairstyle, highlights and their colours; the face
/// is the face, both eye colours, eye shape, eyebrows, nose, jaw, mouth, lip colour, facial features with their colour, and face paint with its
/// colour; the body is the height, skin colour, muscle mass, tail shape and bust size, and the model id; race, sex, body type and tribe come with
/// the face or the body. Gear is head to feet, the accessories ears to the rings. A part the NPC doesn't have (a monster's customize, a gear set
/// all 0) is never asked for, so the actor keeps its own. Glasses and toggles are left as they are. No game access: the offline tests compile
/// this file.
/// </summary>
internal static class NpcApply
{
    public static readonly int[] HairBytes = [6, 7, 10, 11];

    public static readonly int[] FaceBytes = [ActorLook.Face, 9, 12, 13, 14, 15, 16, 17, 18, 19, 20, 24, 25];

    public static readonly int[] BodyBytes = [3, 8, 21, ActorLook.TailShape, 23];

    /// <summary>Race, sex, body type and tribe: with the face or the body.</summary>
    public static readonly int[] FrameBytes = [ActorLook.Race, ActorLook.Sex, ActorLook.BodyType, ActorLook.Tribe];

    public static readonly NpcParts[] Each = [NpcParts.Gear, NpcParts.Accessories, NpcParts.Weapons, NpcParts.Hair, NpcParts.Face, NpcParts.Body];

    public static string Name(NpcParts part) => part switch
    {
        NpcParts.Gear => "gear",
        NpcParts.Accessories => "accessories",
        NpcParts.Weapons => "weapons",
        NpcParts.Hair => "hair",
        NpcParts.Face => "face",
        NpcParts.Body => "body",
        _ => part.ToString().ToLowerInvariant(),
    };

    /// <summary>The parts named: "all", "customize" (hair, face and body), "gear" or "equipment" (gear, accessories and weapons), or part names joined by commas or spaces; null for an unknown name or none.</summary>
    public static NpcParts? Parse(string? text)
    {
        var parts = NpcParts.None;
        foreach (var word in (text ?? string.Empty).Split([',', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            var found = word.ToLowerInvariant() switch
            {
                "all" => NpcParts.All,
                "customize" or "appearance" => NpcParts.Customize,
                "equipment" => NpcParts.Equipment,
                var name => Each.FirstOrDefault(part => Name(part) == name),
            };
            if (found == NpcParts.None)
                return null;
            parts |= found;
        }
        return parts == NpcParts.None ? null : parts;
    }

    /// <summary>The parts joined, or "nothing".</summary>
    public static string Describe(NpcParts parts) =>
        parts == NpcParts.None ? "nothing" : string.Join(", ", Each.Where(part => (parts & part) != 0).Select(Name));

    /// <summary>
    /// The look's parts that <paramref name="parts"/> asks for, as the setter's fields: only those the NPC has, the model id with the body. With
    /// <paramref name="kind"/> (an apply onto an actor: the Appearance window, the Bridge's npc_apply), a mount asks only for the gear slots its
    /// Mount row sets (<see cref="SetsSlot"/>), so the actor keeps its hands and accessories; without it (a spawn's file) every gear slot.
    /// </summary>
    public static LookFields Mask(NpcParts parts, NpcLook look, NpcKind? kind = null)
    {
        var fields = LookFields.None;
        if (look.Customize != null)
        {
            void Bytes(int[] indices)
            {
                foreach (var index in indices)
                    fields |= LookBits.CustomizeByte(index);
            }
            if ((parts & NpcParts.Hair) != 0)
                Bytes(HairBytes);
            if ((parts & NpcParts.Face) != 0)
                Bytes(FaceBytes);
            if ((parts & NpcParts.Body) != 0)
                Bytes(BodyBytes);
            if ((parts & (NpcParts.Face | NpcParts.Body)) != 0)
                Bytes(FrameBytes);
        }
        if (look.Gear != null)
            for (var slot = 0; slot < ActorLook.GearSlots; slot++)
                if ((parts & (slot < GearSlot.Ears ? NpcParts.Gear : NpcParts.Accessories)) != 0 && (kind is not { } of || SetsSlot(of, slot)))
                    fields |= LookBits.GearSlot(slot);
        if (look.Weapons != null && (parts & NpcParts.Weapons) != 0)
            fields |= LookFields.Weapons;
        if ((parts & NpcParts.Body) != 0)
            fields |= LookFields.ModelId;
        return fields;
    }

    /// <summary>Whether an NPC of the kind sets the gear slot: a mount only head, body, legs and feet (<see cref="NpcCatalog.MountSlots"/>), the others every slot.</summary>
    public static bool SetsSlot(NpcKind kind, int slot) => kind != NpcKind.Mount || NpcCatalog.MountSlots.Contains(slot);

    /// <summary>
    /// The look <paramref name="now"/> with the NPC's parts that <paramref name="parts"/> asks for, and those parts (for the setter's asked);
    /// <paramref name="kind"/> as for <see cref="Mask"/>.
    /// </summary>
    public static (ActorLook Target, LookFields Asked) Target(ActorLook now, NpcLook look, NpcParts parts, NpcKind? kind = null)
    {
        var asked = Mask(parts, look, kind);
        var from = now with
        {
            Customize = look.Customize ?? now.Customize,
            Gear = look.Gear ?? now.Gear,
            Weapons = look.Weapons ?? now.Weapons,
            ModelId = look.ModelId,
        };
        return (now.Merge(from, asked), asked);
    }

    /// <summary>
    /// The NPC's look as a <c>.chara</c> file, for a spawn's queued apply (<see cref="CharaApplies.Queue"/>): the model id, and the customize
    /// bytes, gear and weapons where the NPC has them; never the glasses, the transparency or a shader colour. Applied with any parts, it asks
    /// the setter for what <see cref="Mask"/> asks and gives what <see cref="Target"/> gives.
    /// </summary>
    public static CharaFile File(NpcLook look)
    {
        var present = LookFields.ModelId;
        if (look.Customize != null)
            present |= LookFields.Customize;
        if (look.Gear != null)
            present |= LookFields.Gear;
        if (look.Weapons != null)
            present |= LookFields.Weapons;
        var file = new ActorLook
        {
            Customize = look.Customize is { } bytes ? (byte[])bytes.Clone() : new byte[ActorLook.CustomizeSize],
            Gear = look.Gear is { } gear ? (LookGear[])gear.Clone() : new LookGear[ActorLook.GearSlots],
            Weapons = look.Weapons is { } weapons ? (LookWeapon[])weapons.Clone() : new LookWeapon[ActorLook.WeaponSlots],
            Glasses = new ushort[ActorLook.GlassesSlots],
            ModelId = look.ModelId,
            Alpha = 1,
        };
        return new CharaFile(file, present, new Dictionary<HeldField, Vector4>());
    }
}
