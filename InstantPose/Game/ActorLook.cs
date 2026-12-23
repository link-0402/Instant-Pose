namespace InstantPose.Game;

/// <summary>One gear slot as the game keeps it (ClientStructs' <c>EquipmentModelId</c>): the model set, its variant and two dyes.</summary>
internal readonly record struct LookGear(ushort Id, byte Variant, byte Stain0, byte Stain1);

/// <summary>One weapon as the game keeps it (ClientStructs' <c>WeaponModelId</c>): the model set, its type (secondary id), variant and two dyes.</summary>
internal readonly record struct LookWeapon(ushort Id, ushort Type, ushort Variant, byte Stain0, byte Stain1);

/// <summary>
/// The parts of an actor's look P7 writes, one bit each, for the changed and touched sets: the 26 customize bytes (by ClientStructs'
/// <c>CustomizeData</c> index), the ten gear slots, main and off hand, the two glasses, the hat, visor, weapon and Viera ears toggles, the model
/// id and the alpha.
/// </summary>
[Flags]
internal enum LookFields : ulong
{
    None = 0,
    Customize = (1UL << ActorLook.CustomizeSize) - 1,
    Gear = ((1UL << ActorLook.GearSlots) - 1) << LookBits.Gear,
    Weapons = ((1UL << ActorLook.WeaponSlots) - 1) << LookBits.Weapons,
    Glasses = ((1UL << ActorLook.GlassesSlots) - 1) << LookBits.Glasses,
    HatHidden = 1UL << LookBits.HatHidden,
    VisorToggled = 1UL << LookBits.VisorToggled,
    WeaponHidden = 1UL << LookBits.WeaponHidden,
    VieraEarsHidden = 1UL << LookBits.VieraEarsHidden,
    ModelId = 1UL << LookBits.ModelId,
    Alpha = 1UL << LookBits.Alpha,
    Toggles = HatHidden | VisorToggled | WeaponHidden | VieraEarsHidden,
    All = Customize | Gear | Weapons | Glasses | Toggles | ModelId | Alpha,
}

/// <summary>Where each part of <see cref="LookFields"/> starts, and the single bits by index.</summary>
internal static class LookBits
{
    public const int Gear = ActorLook.CustomizeSize;
    public const int Weapons = Gear + ActorLook.GearSlots;
    public const int Glasses = Weapons + ActorLook.WeaponSlots;
    public const int HatHidden = Glasses + ActorLook.GlassesSlots;
    public const int VisorToggled = HatHidden + 1;
    public const int WeaponHidden = VisorToggled + 1;
    public const int VieraEarsHidden = WeaponHidden + 1;
    public const int ModelId = VieraEarsHidden + 1;
    public const int Alpha = ModelId + 1;

    public static LookFields CustomizeByte(int index) => (LookFields)(1UL << index);

    public static LookFields GearSlot(int slot) => (LookFields)(1UL << (Gear + slot));

    public static LookFields WeaponSlot(int slot) => (LookFields)(1UL << (Weapons + slot));

    public static LookFields GlassesSlot(int slot) => (LookFields)(1UL << (Glasses + slot));
}

/// <summary>
/// An actor's look as P7 reads and writes it, from ClientStructs' fields (p7-map section 3): the 26 customize bytes, the ten gear slots, the main
/// and off hand weapons, the two glasses (Glasses sheet rows, as <c>DrawDataContainer.GlassesIds</c> keeps them), the hat, visor and weapon
/// toggles (<c>IsHatHidden</c>, <c>IsVisorToggled</c>, <c>IsWeaponHidden</c>), the Viera ears toggle (<c>VieraEarsHidden</c>), the model id
/// (<c>ModelContainer.ModelCharaId</c>) and the alpha
/// (<c>Character.Alpha</c>). The arrays are never changed once a look is made: every change makes a new look. Equal when every part is.
/// No game access: the offline tests compile this file.
/// </summary>
internal sealed record ActorLook
{
    public const int CustomizeSize = 26;
    public const int GearSlots = 10;
    public const int WeaponSlots = 2;
    public const int GlassesSlots = 2;

    /// <summary>The customize bytes by index, as <see cref="CustomizeNames"/> name them.</summary>
    public const int Race = 0, Sex = 1, BodyType = 2, Tribe = 4, Face = 5, TailShape = 22;

    /// <summary>ClientStructs' <c>CustomizeData</c> names by index; the bytes ClientStructs reads as bits or parts carry the byte's own name.</summary>
    public static readonly string[] CustomizeNames =
    [
        "Race", "Sex", "BodyType", "Height", "Tribe", "Face", "Hairstyle", "Highlights", "SkinColor", "EyeColorRight", "HairColor",
        "HighlightsColor", "FacialFeatures", "TattooColor", "Eyebrows", "EyeColorLeft", "EyeShape", "Nose", "Jaw", "Mouth", "LipColorFurPattern",
        "MuscleMass", "TailShape", "BustSize", "FacePaint", "FacePaintColor",
    ];

    /// <summary>ClientStructs' <c>EquipmentSlot</c> names by slot.</summary>
    public static readonly string[] GearNames = ["Head", "Body", "Hands", "Legs", "Feet", "Ears", "Neck", "Wrists", "RFinger", "LFinger"];

    /// <summary>ClientStructs' <c>WeaponSlot</c> names by slot (the third, the summon slot, isn't written).</summary>
    public static readonly string[] WeaponNames = ["MainHand", "OffHand"];

    public required byte[] Customize { get; init; }

    public required LookGear[] Gear { get; init; }

    public required LookWeapon[] Weapons { get; init; }

    public required ushort[] Glasses { get; init; }

    public bool HatHidden { get; init; }

    public bool VisorToggled { get; init; }

    public bool WeaponHidden { get; init; }

    public bool VieraEarsHidden { get; init; }

    public int ModelId { get; init; }

    public float Alpha { get; init; }

    /// <summary>Why the look's arrays don't have their sizes, or null.</summary>
    public string? Problem =>
        Customize.Length != CustomizeSize ? $"customize has {Customize.Length} bytes, not {CustomizeSize}"
        : Gear.Length != GearSlots ? $"gear has {Gear.Length} slots, not {GearSlots}"
        : Weapons.Length != WeaponSlots ? $"weapons has {Weapons.Length} slots, not {WeaponSlots}"
        : Glasses.Length != GlassesSlots ? $"glasses has {Glasses.Length} slots, not {GlassesSlots}"
        : null;

    /// <summary>The parts where <paramref name="other"/> differs from this look.</summary>
    public LookFields Diff(ActorLook other)
    {
        var fields = LookFields.None;
        for (var i = 0; i < CustomizeSize; i++)
            if (Customize[i] != other.Customize[i])
                fields |= LookBits.CustomizeByte(i);
        for (var i = 0; i < GearSlots; i++)
            if (Gear[i] != other.Gear[i])
                fields |= LookBits.GearSlot(i);
        for (var i = 0; i < WeaponSlots; i++)
            if (Weapons[i] != other.Weapons[i])
                fields |= LookBits.WeaponSlot(i);
        for (var i = 0; i < GlassesSlots; i++)
            if (Glasses[i] != other.Glasses[i])
                fields |= LookBits.GlassesSlot(i);
        if (HatHidden != other.HatHidden)
            fields |= LookFields.HatHidden;
        if (VisorToggled != other.VisorToggled)
            fields |= LookFields.VisorToggled;
        if (WeaponHidden != other.WeaponHidden)
            fields |= LookFields.WeaponHidden;
        if (VieraEarsHidden != other.VieraEarsHidden)
            fields |= LookFields.VieraEarsHidden;
        if (ModelId != other.ModelId)
            fields |= LookFields.ModelId;
        // The bits: a NaN read twice is the same alpha.
        if (BitConverter.SingleToInt32Bits(Alpha) != BitConverter.SingleToInt32Bits(other.Alpha))
            fields |= LookFields.Alpha;
        return fields;
    }

    /// <summary>This look with <paramref name="fields"/> taken from <paramref name="from"/>; the rest kept.</summary>
    public ActorLook Merge(ActorLook from, LookFields fields)
    {
        if (fields == LookFields.None)
            return this;
        var customize = (byte[])Customize.Clone();
        for (var i = 0; i < CustomizeSize; i++)
            if ((fields & LookBits.CustomizeByte(i)) != 0)
                customize[i] = from.Customize[i];
        var gear = (LookGear[])Gear.Clone();
        for (var i = 0; i < GearSlots; i++)
            if ((fields & LookBits.GearSlot(i)) != 0)
                gear[i] = from.Gear[i];
        var weapons = (LookWeapon[])Weapons.Clone();
        for (var i = 0; i < WeaponSlots; i++)
            if ((fields & LookBits.WeaponSlot(i)) != 0)
                weapons[i] = from.Weapons[i];
        var glasses = (ushort[])Glasses.Clone();
        for (var i = 0; i < GlassesSlots; i++)
            if ((fields & LookBits.GlassesSlot(i)) != 0)
                glasses[i] = from.Glasses[i];
        return new ActorLook
        {
            Customize = customize,
            Gear = gear,
            Weapons = weapons,
            Glasses = glasses,
            HatHidden = (fields & LookFields.HatHidden) != 0 ? from.HatHidden : HatHidden,
            VisorToggled = (fields & LookFields.VisorToggled) != 0 ? from.VisorToggled : VisorToggled,
            WeaponHidden = (fields & LookFields.WeaponHidden) != 0 ? from.WeaponHidden : WeaponHidden,
            VieraEarsHidden = (fields & LookFields.VieraEarsHidden) != 0 ? from.VieraEarsHidden : VieraEarsHidden,
            ModelId = (fields & LookFields.ModelId) != 0 ? from.ModelId : ModelId,
            Alpha = (fields & LookFields.Alpha) != 0 ? from.Alpha : Alpha,
        };
    }

    /// <summary>This look with <paramref name="head"/> in the head slot.</summary>
    public ActorLook WithHead(LookGear head) => this with { Gear = [head, .. Gear[1..]] };

    /// <summary>This look as it shows, for what keeps no toggles (a <c>.chara</c>, another GPose Together member): no head while the hat is hidden.</summary>
    public ActorLook AsShown() => HatHidden ? WithHead(default) : this;

    public bool Equals(ActorLook? other) => other is not null && Diff(other) == LookFields.None;

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var value in Customize)
            hash.Add(value);
        foreach (var value in Gear)
            hash.Add(value);
        foreach (var value in Weapons)
            hash.Add(value);
        foreach (var value in Glasses)
            hash.Add(value);
        hash.Add(HatHidden);
        hash.Add(VisorToggled);
        hash.Add(WeaponHidden);
        hash.Add(VieraEarsHidden);
        hash.Add(ModelId);
        hash.Add(BitConverter.SingleToInt32Bits(Alpha));
        return hash.ToHashCode();
    }

    /// <summary>The names of the parts in <paramref name="fields"/>, for replies and logs.</summary>
    public static IEnumerable<string> Names(LookFields fields)
    {
        for (var i = 0; i < CustomizeSize; i++)
            if ((fields & LookBits.CustomizeByte(i)) != 0)
                yield return CustomizeNames[i];
        for (var i = 0; i < GearSlots; i++)
            if ((fields & LookBits.GearSlot(i)) != 0)
                yield return GearNames[i];
        for (var i = 0; i < WeaponSlots; i++)
            if ((fields & LookBits.WeaponSlot(i)) != 0)
                yield return WeaponNames[i];
        for (var i = 0; i < GlassesSlots; i++)
            if ((fields & LookBits.GlassesSlot(i)) != 0)
                yield return $"Glasses{i}";
        if ((fields & LookFields.HatHidden) != 0)
            yield return "HatHidden";
        if ((fields & LookFields.VisorToggled) != 0)
            yield return "VisorToggled";
        if ((fields & LookFields.WeaponHidden) != 0)
            yield return "WeaponHidden";
        if ((fields & LookFields.VieraEarsHidden) != 0)
            yield return "VieraEarsHidden";
        if ((fields & LookFields.ModelId) != 0)
            yield return "ModelId";
        if ((fields & LookFields.Alpha) != 0)
            yield return "Alpha";
    }

    /// <summary>The names of <paramref name="fields"/> joined, or "nothing".</summary>
    public static string Describe(LookFields fields) => fields == LookFields.None ? "nothing" : string.Join(", ", Names(fields));
}

/// <summary>
/// An actor's look read twice: <see cref="Drawn"/> what its draw object shows (a human's <c>Human.Customize</c> and gear slots; under Glamourer
/// these hold its look while <c>DrawData</c> keeps the game's own, vault <c>Draw Slots and DrawObjectData.md</c>) and <see cref="Data"/> what
/// the actor's <c>DrawData</c> holds, which a redraw rebuilds from. For a non-human draw object, or none, both are the <c>DrawData</c> read; the
/// parts that live only on the character (weapons, glasses ids, toggles, model id, alpha) are the same in both. The draw object's address and
/// the game object's render flags are for the reports.
/// </summary>
internal sealed record LookRead(ActorLook Drawn, ActorLook Data, bool Human, nint DrawObject, int RenderFlags)
{
    /// <summary>Whether <see cref="Drawn"/>'s hat isn't drawn, though it reads as shown: Glamourer hides it for the plugins route, without the game's flag.</summary>
    public bool HatOff { get; init; }

    /// <summary>The look as it shows (<see cref="ActorLook.AsShown"/>), whoever hides the hat.</summary>
    public ActorLook Shown => HatOff ? Drawn.WithHead(default) : Drawn.AsShown();
}

/// <summary>An actor as the appearance code names it: its object index and its character's address (an identity, compared before use).</summary>
internal readonly record struct LookActor(int ObjectIndex, nint Address);

/// <summary>
/// How a change is drawn (p7-map decision 2 and open check 2): the parts a redraw rebuilds from <c>DrawData</c> and the parts that need one.
/// For a human, Brio's and Ktisis's redraw list (race, sex, body type, tribe, face; <c>ActorAppearanceService.cs</c> 148-156,
/// <c>CustomizeEditor.cs</c> 89-94) and the model id redraw; the other customize bytes go in place through <c>Human.UpdateDrawData</c>, the gear
/// through <c>SetEquipmentSlotModel</c> (Ktisis's <c>EquipmentEditor.cs</c>). A non-human draw object has no customize or gear to update in
/// place, so those redraw too. Weapons (<c>LoadWeapon</c>), glasses (<c>SetGlasses</c>), toggles and alpha are always set in place; a redraw
/// takes the weapons and glasses from <c>DrawData</c>, and the toggles are set again after it. Check 2 may move parts between the lists.
/// No game access: the offline tests compile this file.
/// </summary>
internal static class LookPlanner
{
    /// <summary>The customize bytes whose change redraws a human.</summary>
    public static readonly LookFields HumanRedrawCustomize = LookBits.CustomizeByte(ActorLook.Race) | LookBits.CustomizeByte(ActorLook.Sex)
        | LookBits.CustomizeByte(ActorLook.BodyType) | LookBits.CustomizeByte(ActorLook.Tribe) | LookBits.CustomizeByte(ActorLook.Face);

    /// <summary>Whether a human's gear goes in place through <c>SetEquipmentSlotModel</c> (Ktisis) rather than a redraw (Brio); check 2.</summary>
    public const bool GearInPlace = true;

    /// <summary>The parts a redraw rebuilds from <c>DrawData</c> (and the model container): written there before a redraw.</summary>
    public const LookFields Rebuilt = LookFields.Customize | LookFields.Gear | LookFields.Weapons | LookFields.Glasses | LookFields.ModelId;

    /// <summary>The parts kept twice for a human, on the draw object and in <c>DrawData</c>.</summary>
    public const LookFields Split = LookFields.Customize | LookFields.Gear;

    /// <summary>The parts of <paramref name="changed"/> that need a redraw on a human or other draw object.</summary>
    public static LookFields RedrawCause(LookFields changed, bool human)
    {
        var needs = LookFields.ModelId | (human ? HumanRedrawCustomize | (GearInPlace ? LookFields.None : LookFields.Gear) : LookFields.Customize | LookFields.Gear);
        return changed & needs;
    }

    /// <summary>The plan for <paramref name="changed"/>: what needs a redraw (forced: as if something did) and what is set in place.</summary>
    public static LookPlan Plan(LookFields changed, bool human, bool forceRedraw = false)
    {
        var cause = RedrawCause(changed, human);
        var redraw = cause != LookFields.None || forceRedraw;
        // A redraw takes the rebuilt parts from DrawData; the alpha lives on the character and the toggles are set again after it.
        var inPlace = redraw ? changed & LookFields.Alpha : changed;
        var after = redraw ? LookFields.Toggles : LookFields.None;
        return new LookPlan(changed, cause, redraw, inPlace, after);
    }
}

/// <summary>
/// A change's plan: the parts changed, those that need a redraw, whether it redraws, the parts set in place now, and the parts set again
/// once the redraw is drawn (where they read otherwise).
/// </summary>
internal readonly record struct LookPlan(LookFields Changed, LookFields RedrawCause, bool Redraw, LookFields InPlace, LookFields AfterRedraw);

/// <summary>
/// Brio's appearance sanitizer (<c>Game/Actor/Appearance/AppearanceSanitizer.cs</c> and <c>AppearanceExtensions.cs</c>, GPL-3.0) for the
/// customize bytes a change asks for: a tribe belongs to its race (race × 2 − 1 or race × 2), both sexes for every race (Viera men and Hrothgar
/// women are playable races since 6.0 and 7.0, and both plugins ship their data), the body types each tribe and sex allows (Normal 1 for all;
/// Old 3 and Young 4 for Midlanders, Elezen and Au Ra; Young for Miqo'te women), and Viera ears (the tail shape byte) 1 to 4, Brio's fallback
/// 1 and Ktisis's range (<c>Editor/Characters/Handlers/CustomizeEditor.cs</c> 57-60). It runs only when the change asks for race, sex, tribe,
/// body type or tail shape, so a gear change on an actor shaped otherwise (an NPC's customize) leaves its customize alone. A part the change
/// didn't ask for is made to fit (a race change takes the race's first tribe, a tribe change its race); a part it asked for that doesn't fit
/// is refused. The face and hair file checks are P7.2's (<see cref="LookFiles"/>). No game access: the offline tests compile this file.
/// </summary>
internal static class LookSanitizer
{
    public const byte Masculine = 0, Feminine = 1;
    public const byte Normal = 1, Old = 3, Young = 4;
    public const byte Hyur = 1, Elezen = 2, Miqote = 4, AuRa = 6, Hrothgar = 7, Viera = 8;
    public const byte Midlander = 1;

    /// <summary>The customize bytes that make the sanitizer run.</summary>
    public static readonly LookFields Asks = LookBits.CustomizeByte(ActorLook.Race) | LookBits.CustomizeByte(ActorLook.Sex)
        | LookBits.CustomizeByte(ActorLook.Tribe) | LookBits.CustomizeByte(ActorLook.BodyType) | LookBits.CustomizeByte(ActorLook.TailShape);

    /// <summary>The race a tribe belongs to (Brio's <c>GetRace</c>).</summary>
    public static byte RaceOf(byte tribe) => (byte)((tribe + 1) / 2);

    /// <summary>The body types a tribe and sex allow (Brio's <c>GetAllowedBodyTypes</c>).</summary>
    public static byte[] BodyTypes(byte tribe, byte sex) => RaceOf(tribe) switch
    {
        _ when tribe == Midlander => [Normal, Old, Young],
        Elezen or AuRa => [Normal, Old, Young],
        Miqote when sex == Feminine => [Normal, Young],
        _ => [Normal],
    };

    /// <summary>
    /// Makes <paramref name="customize"/> (changed in place) fit, for a change that asked for <paramref name="asked"/>; why it can't, or null.
    /// Nothing is checked when the change asked for none of <see cref="Asks"/>.
    /// </summary>
    public static string? Sanitize(byte[] customize, LookFields asked)
    {
        if ((asked & Asks) == LookFields.None)
            return null;
        bool Asked(int index) => (asked & LookBits.CustomizeByte(index)) != 0;
        ref var race = ref customize[ActorLook.Race];
        ref var tribe = ref customize[ActorLook.Tribe];
        ref var sex = ref customize[ActorLook.Sex];
        ref var bodyType = ref customize[ActorLook.BodyType];
        ref var tail = ref customize[ActorLook.TailShape];
        if (Asked(ActorLook.Race) && race is < Hyur or > Viera)
            return $"Race {race} isn't a race (1 to 8).";
        if (Asked(ActorLook.Tribe) && tribe is < 1 or > 16)
            return $"Tribe {tribe} isn't a tribe (1 to 16).";
        if (Asked(ActorLook.Sex) && sex > Feminine)
            return $"Sex {sex} isn't 0 (masculine) or 1 (feminine).";
        if (RaceOf(tribe) != race)
        {
            if (Asked(ActorLook.Race) && Asked(ActorLook.Tribe))
                return $"Tribe {tribe} isn't a tribe of race {race} (its tribes are {race * 2 - 1} and {race * 2}).";
            if (Asked(ActorLook.Tribe))
                race = RaceOf(tribe);
            else
                tribe = (byte)(race * 2 - 1);
        }
        if (race is < Hyur or > Viera || tribe is < 1 or > 16)
            return $"Race {race} and tribe {tribe} can't be made to fit.";
        if (sex > Feminine)
            sex = Masculine;
        var bodyTypes = BodyTypes(tribe, sex);
        if (!bodyTypes.Contains(bodyType))
        {
            if (Asked(ActorLook.BodyType))
                return $"Body type {bodyType} isn't allowed for tribe {tribe}, sex {sex} (allowed: {string.Join(", ", bodyTypes)}).";
            bodyType = bodyTypes[0];
        }
        if (race == Viera && tail is < 1 or > 4)
        {
            if (Asked(ActorLook.TailShape))
                return $"Viera ears {tail} aren't 1 to 4.";
            tail = 1;
        }
        return null;
    }
}
