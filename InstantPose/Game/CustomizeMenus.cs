namespace InstantPose.Game;

/// <summary>The customize bytes by ClientStructs' <c>CustomizeData</c> index (<see cref="ActorLook.CustomizeNames"/>) that <see cref="ActorLook"/> doesn't name.</summary>
internal static class CustomizeIndex
{
    public const int Height = 3, Hairstyle = 6, Highlights = 7, SkinColor = 8, EyeColorRight = 9, HairColor = 10, HighlightsColor = 11,
        FacialFeatures = 12, TattooColor = 13, Eyebrows = 14, EyeColorLeft = 15, EyeShape = 16, Nose = 17, Jaw = 18, Mouth = 19, LipColor = 20,
        MuscleMass = 21, BustSize = 23, FacePaint = 24, FacePaintColor = 25;
}

/// <summary>
/// The bits inside customize bytes (Ktisis's <c>Interface/Components/Chara/CustomizeEditorTab.cs</c> and Brio's
/// <c>Game/Actor/Appearance/ActorCustomize.cs</c>, GPL-3.0): the 0x80 switch of highlights (byte 7, on or off), the eye shape (16, small iris),
/// the mouth (19, lip colour on) and the face paint (24, flipped), whose value is the other seven bits; and the eight facial feature toggles
/// of byte 12, bits 0 to 6 the face's own (their icons from its CharaMakeType row) and bit 7 the legacy tattoo. No game access: the offline
/// tests compile this file.
/// </summary>
internal static class CustomizeFlags
{
    public const byte Bit = 0x80;

    /// <summary>The facial feature toggles, and the legacy tattoo's bit.</summary>
    public const int Toggles = 8, LegacyTattoo = 7;

    /// <summary>Whether the byte at the index keeps a switch in its 0x80 bit.</summary>
    public static bool Flagged(int index) => index is CustomizeIndex.Highlights or CustomizeIndex.EyeShape or CustomizeIndex.Mouth or CustomizeIndex.FacePaint;

    public static bool Has(byte value) => (value & Bit) != 0;

    /// <summary>The value without the switch.</summary>
    public static byte ValueOf(byte value) => (byte)(value & ~Bit);

    /// <summary>A new value (its own 0x80 bit dropped) with <paramref name="current"/>'s switch kept.</summary>
    public static byte WithValue(byte current, byte value) => (byte)(value & ~Bit | current & Bit);

    /// <summary><paramref name="current"/> with the switch on or off, the value kept.</summary>
    public static byte WithFlag(byte current, bool on) => (byte)(on ? current | Bit : current & ~Bit);

    /// <summary>Whether facial feature toggle <paramref name="bit"/> (0 to 7) is on.</summary>
    public static bool Feature(byte features, int bit) => (features >> bit & 1) != 0;

    /// <summary>The facial features with toggle <paramref name="bit"/> (0 to 7) flipped.</summary>
    public static byte ToggleFeature(byte features, int bit) => (byte)(features ^ 1 << bit);
}

/// <summary>
/// Heterochromia (Ktisis's <c>Editor/Characters/Handlers/CustomizeEditor.cs</c>, GPL-3.0): linked, a colour picked goes to both eyes; unlinked,
/// to the eye picked; linking gives the right eye (byte 9) the left eye's (byte 15) colour. No game access: the offline tests compile this file.
/// </summary>
internal static class CustomizeEyes
{
    /// <summary>Whether the eyes differ.</summary>
    public static bool Odd(byte[] customize) => customize[CustomizeIndex.EyeColorRight] != customize[CustomizeIndex.EyeColorLeft];

    /// <summary>The bytes an eye colour pick sets.</summary>
    public static (int Index, byte Value)[] Pick(bool left, byte value, bool linked) => linked
        ? [(CustomizeIndex.EyeColorRight, value), (CustomizeIndex.EyeColorLeft, value)]
        : [(left ? CustomizeIndex.EyeColorLeft : CustomizeIndex.EyeColorRight, value)];

    /// <summary>The byte linking sets: the right eye takes the left's colour.</summary>
    public static (int Index, byte Value)[] Link(byte[] customize) => [(CustomizeIndex.EyeColorRight, customize[CustomizeIndex.EyeColorLeft])];
}

/// <summary>A CharaMakeType menu's kind (its <c>SubMenuType</c>).</summary>
internal enum MenuKind : byte
{
    /// <summary>Numbered choices (eyebrows, nose, jaw, mouth, eye shape, some ears).</summary>
    List = 0,

    /// <summary>Choices with icons (face, hairstyle, face paint, tails and ears, fur pattern).</summary>
    Icons = 1,

    /// <summary>A <c>human.cmp</c> colour.</summary>
    Colours = 2,

    /// <summary>The eye colour.</summary>
    EyeColours = 3,

    /// <summary>Facial feature toggles.</summary>
    Toggles = 4,

    /// <summary>A 0 to 100 slider (height, bust, muscle, tail or ear size).</summary>
    Slider = 5,
}

/// <summary>One <c>CharaMakeStruct</c> of a CharaMakeType row as read: its customize byte, kind, count, name, params and graphics.</summary>
internal sealed record MakeMenu(int Customize, byte Type, byte Count, string Name, uint[] Params, byte[] Graphics);

/// <summary>One CharaMakeType row as read: the tribe, the sex, its menus and, per face in the face menu's order, its seven facial feature icons.</summary>
internal sealed record MakeRow(byte Tribe, byte Sex, MakeMenu[] Menus, uint[][] FeatureIcons);

/// <summary>One option of a menu: the customize value and its icon (0: none).</summary>
internal readonly record struct MakeOption(byte Value, uint Icon);

/// <summary>One customize byte's control: the byte, the kind, the game's name for it and its options (lists and icons only).</summary>
internal sealed record MakeFeature(int Index, MenuKind Kind, string Name, MakeOption[] Options);

/// <summary>
/// One tribe and sex's menus by customize byte, the names of its facial feature menus (Ktisis keeps the first; a row may name its toggles
/// "Ear Clasps" or "Limbal Ring" before "Facial Features") and the facial feature icons per face value.
/// </summary>
internal sealed record MakeMenus(byte Tribe, byte Sex, IReadOnlyDictionary<int, MakeFeature> Features, string[] ToggleNames,
    IReadOnlyDictionary<byte, uint[]> FeatureIcons)
{
    public MakeFeature? Find(int index) => Features.GetValueOrDefault(index);

    /// <summary>The facial feature icons of a face, else of the first face (Ktisis's fallback), else none.</summary>
    public uint[] IconsFor(byte face) =>
        FeatureIcons.TryGetValue(face, out var icons) ? icons
        : Find(ActorLook.Face) is { Options.Length: > 0 } faces && FeatureIcons.TryGetValue(faces.Options[0].Value, out var first) ? first
        : [];
}

/// <summary>
/// The Appearance window's menus from the CharaMakeType and CharaMakeCustomize sheets, after Ktisis's <c>Editor/Characters/Make/MakeTypeData.cs</c>
/// (GPL-3.0; its facial feature icons credit karou): each customize byte's kind from its menu's <c>SubMenuType</c>; list and icon menus of ten
/// or fewer take their values from <c>SubMenuGraphic</c> and icons from <c>SubMenuParam</c>; a larger icon menu (hairstyles, face paint) is a
/// run of CharaMakeCustomize rows (feature id and icon) around the row its first param names (face paint: the second, its first being "none").
/// Ktisis starts two rows before that row and counts 99 or 49, which loses Midlander men's (their first param is 1) and every tribe's newest
/// hairs; here the run goes back and on while rows aren't empty (read 2026-12-04: 96 to 105 hairs per tribe and sex, 29 face paints). Face paint
/// gets "none" (0) first. Two sheet rows aren't their byte: the Iris Size menu names byte 15 (the left eye's colour) but is the eye shape's
/// 0x80 bit, and the voice is byte 0's. The face and hair lists keep only what <see cref="LookFiles"/> finds a model for, then take the ids
/// probing finds that the sheet lacks (Ktisis's <c>Services/Data/CustomizeService.cs</c>), so the tab never offers what a set refuses. A race,
/// tribe or sex change fits the bytes the new menus list (<see cref="Fit"/>), so a hair or face the new tribe lacks doesn't refuse it (Ktisis's
/// tribe change keeps them). No game access: the offline tests compile this file.
/// </summary>
internal static class CustomizeMenus
{
    /// <summary>A menu with more icons than this is a run of CharaMakeCustomize rows (Ktisis's <c>IsCustomize</c>).</summary>
    public const int InlineMost = 10;

    /// <summary>The longest run read either way.</summary>
    public const int MaxRun = 256;

    /// <summary>One tribe and sex's menus from its row; <paramref name="customizeRow"/> gives a CharaMakeCustomize row's feature id and icon, or null.</summary>
    public static MakeMenus Build(MakeRow row, Func<uint, (byte FeatureId, uint Icon)?> customizeRow)
    {
        var features = new Dictionary<int, MakeFeature>();
        var toggles = new List<string>();
        foreach (var menu in row.Menus)
        {
            // Byte 0 is the voice's menu; the Iris Size menu names byte 15, the left eye's colour.
            if (menu.Count == 0 || menu.Customize is <= 0 or >= ActorLook.CustomizeSize || menu.Customize == CustomizeIndex.EyeColorLeft)
                continue;
            var kind = (MenuKind)menu.Type;
            if (kind == MenuKind.Toggles)
                toggles.Add(menu.Name);
            if (!features.ContainsKey(menu.Customize))
                features[menu.Customize] = new MakeFeature(menu.Customize, kind, menu.Name, Options(menu, customizeRow));
        }
        var icons = new Dictionary<byte, uint[]>();
        if (features.TryGetValue(ActorLook.Face, out var face))
            for (var i = 0; i < face.Options.Length && i < row.FeatureIcons.Length; i++)
                icons.TryAdd(face.Options[i].Value, row.FeatureIcons[i]);
        return new MakeMenus(row.Tribe, row.Sex, features, [.. toggles], icons);
    }

    private static MakeOption[] Options(MakeMenu menu, Func<uint, (byte FeatureId, uint Icon)?> customizeRow)
    {
        var kind = (MenuKind)menu.Type;
        if (kind is not (MenuKind.List or MenuKind.Icons))
            return [];
        if (kind == MenuKind.Icons && menu.Count > InlineMost)
        {
            var paint = menu.Customize == CustomizeIndex.FacePaint;
            var first = paint ? 1 : 0;
            var run = menu.Params.Length > first ? Run(menu.Params[first], customizeRow) : [];
            return paint ? [new MakeOption(0, 0), .. run] : run;
        }
        var count = Math.Min(menu.Count, Math.Min(menu.Params.Length, menu.Graphics.Length));
        var options = new MakeOption[count];
        for (var i = 0; i < count; i++)
            options[i] = new MakeOption(menu.Graphics[i], kind == MenuKind.Icons ? menu.Params[i] : 0);
        return options;
    }

    /// <summary>The run of CharaMakeCustomize rows holding <paramref name="row"/>: back and on while rows are there and not empty (feature id and icon both 0).</summary>
    public static MakeOption[] Run(uint row, Func<uint, (byte FeatureId, uint Icon)?> customizeRow)
    {
        bool Filled(uint id) => customizeRow(id) is { } found && (found.FeatureId != 0 || found.Icon != 0);
        if (!Filled(row))
            return [];
        var start = row;
        while (start > 0 && row - start < MaxRun && Filled(start - 1))
            start--;
        var options = new List<MakeOption>();
        for (var id = start; id - start < MaxRun && customizeRow(id) is { } found && (found.FeatureId != 0 || found.Icon != 0); id++)
            options.Add(new MakeOption(found.FeatureId, found.Icon));
        return [.. options];
    }

    /// <summary>
    /// <paramref name="menus"/> with the face and hair options <see cref="LookFiles"/> finds a model for, then the ids 0 to 255 whose own model
    /// <paramref name="exists"/> and the sheet lacks, without icons; a face 100 above a listed one is that one's model (the Highlanders').
    /// </summary>
    public static MakeMenus WithFiles(MakeMenus menus, Func<string, bool> exists)
    {
        var id = LookFiles.DataId(menus.Tribe, menus.Sex);
        var features = new Dictionary<int, MakeFeature>(menus.Features);
        if (menus.Find(ActorLook.Face) is { } face)
            features[ActorLook.Face] = Filed(face, value => LookFiles.FaceExists(id, value, exists), value => exists(LookFiles.FacePath(id, value)),
                (listed, value) => value >= 100 && listed.Contains((byte)(value - 100)));
        if (menus.Find(CustomizeIndex.Hairstyle) is { } hair)
            features[CustomizeIndex.Hairstyle] = Filed(hair, value => LookFiles.HairExists(id, value, exists), value => LookFiles.HairExists(id, value, exists),
                (_, _) => false);
        return menus with { Features = features };
    }

    private static MakeFeature Filed(MakeFeature feature, Func<int, bool> kept, Func<int, bool> found, Func<HashSet<byte>, int, bool> skipped)
    {
        var options = feature.Options.Where(option => kept(option.Value)).ToList();
        var listed = feature.Options.Select(option => option.Value).ToHashSet();
        for (var value = 0; value <= byte.MaxValue; value++)
            if (!listed.Contains((byte)value) && !skipped(listed, value) && found(value))
                options.Add(new MakeOption((byte)value, 0));
        return feature with { Options = [.. options] };
    }

    /// <summary>
    /// Fits <paramref name="customize"/> (changed in place) to a tribe and sex's <paramref name="menus"/>: each byte with a list or icons whose
    /// value (without its switch) isn't offered takes the first option, the switch kept. The bytes changed.
    /// </summary>
    public static LookFields Fit(byte[] customize, MakeMenus menus)
    {
        var changed = LookFields.None;
        foreach (var feature in menus.Features.Values)
        {
            if (feature.Options.Length == 0)
                continue;
            var index = feature.Index;
            var flagged = CustomizeFlags.Flagged(index);
            var value = flagged ? CustomizeFlags.ValueOf(customize[index]) : customize[index];
            if (feature.Options.Any(option => option.Value == value))
                continue;
            var first = feature.Options[0].Value;
            customize[index] = flagged ? CustomizeFlags.WithValue(customize[index], first) : first;
            changed |= LookBits.CustomizeByte(index);
        }
        return changed;
    }

    /// <summary>
    /// A body change (Ktisis's tribe and sex buttons): <paramref name="now"/> with the tribe, its race and the sex, fitted to the new tribe and
    /// sex's <paramref name="menus"/> when they are read. The customize and the bytes that changed, to ask for (the body type is the
    /// sanitizer's to fit).
    /// </summary>
    public static (byte[] Customize, LookFields Asked) Body(byte[] now, byte tribe, byte sex, MakeMenus? menus)
    {
        var (customize, _) = With(now, (ActorLook.Tribe, tribe), (ActorLook.Race, LookSanitizer.RaceOf(tribe)), (ActorLook.Sex, sex));
        if (menus != null)
            Fit(customize, menus);
        return (customize, Changed(now, customize));
    }

    /// <summary>
    /// A numbered field's next value: <paramref name="typed"/> when listed, else the nearest listed value past <paramref name="current"/> the way
    /// it moved (a step button goes to the next choice, whatever the gaps), or null (no change, or nothing that way).
    /// </summary>
    public static byte? Step(MakeOption[] options, byte current, int typed)
    {
        if (typed == current)
            return null;
        if (options.Any(option => option.Value == typed))
            return (byte)typed;
        var way = options.Where(option => typed > current ? option.Value > current : option.Value < current).Select(option => option.Value).ToArray();
        return way.Length == 0 ? null : typed > current ? way.Min() : way.Max();
    }

    /// <summary><paramref name="now"/> with the bytes set: the new customize and the bytes that changed (none: nothing to ask for).</summary>
    public static (byte[] Customize, LookFields Asked) With(byte[] now, params ReadOnlySpan<(int Index, byte Value)> bytes)
    {
        var customize = (byte[])now.Clone();
        foreach (var (index, value) in bytes)
            customize[index] = value;
        return (customize, Changed(now, customize));
    }

    private static LookFields Changed(byte[] before, byte[] after)
    {
        var changed = LookFields.None;
        for (var i = 0; i < ActorLook.CustomizeSize; i++)
            if (before[i] != after[i])
                changed |= LookBits.CustomizeByte(i);
        return changed;
    }
}
