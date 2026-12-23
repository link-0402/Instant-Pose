namespace InstantPose.Game;

/// <summary>The colour lists of <c>human.cmp</c> the Appearance window offers, one per customize colour.</summary>
internal enum CustomizePalette
{
    /// <summary>Skin (byte 8), per tribe and sex.</summary>
    Skin,

    /// <summary>Hair or fur (byte 10), per tribe and sex.</summary>
    Hair,

    /// <summary>Both eyes (bytes 9 and 15).</summary>
    Eyes,

    /// <summary>Hair highlights (byte 11).</summary>
    Highlights,

    /// <summary>Lips (byte 20), a dark and a light half.</summary>
    Lips,

    /// <summary>Tattoos, ear clasps and limbal rings (byte 13).</summary>
    Feature,

    /// <summary>Face paint (byte 25), a dark and a light half.</summary>
    FacePaint,
}

/// <summary>
/// One colour list: its colours as the file keeps them (0xAABBGGRR, ImGui's packed order) and whether the customize byte's 0x80 bit picks its
/// light half (<see cref="Light"/>: the colour at value + 128); then only the first <see cref="HumanCmp.LightShown"/> are offered.
/// </summary>
internal sealed record CmpPalette(uint[] Colours, bool Light)
{
    public static readonly CmpPalette Empty = new([], false);

    /// <summary>How many colours the picker offers: the dark half's first 96 for a light palette (Ktisis's <c>ParamColorSelectPopup</c>), else all.</summary>
    public int Shown => Light ? Math.Min(HumanCmp.LightShown, Colours.Length) : Colours.Length;

    /// <summary>The colour a customize value shows (a light palette's value with the 0x80 bit is its light half's, 128 on), or null past the list.</summary>
    public uint? Colour(byte value) => value < Colours.Length ? Colours[value] : null;
}

/// <summary>
/// The game's character-creation colours, <c>chara/xls/charamake/human.cmp</c>, read as Ktisis reads it (<c>GameData/Chara/CharaCmpReader.cs</c>,
/// GPL-3.0, whose tribe offsets credit ergo's Anamnesis commit <c>af766e2</c>): a run of 0xAABBGGRR colours in blocks of 256. The UI lists are
/// common blocks 5 (eyes, 192), 6 (highlights), 11 (lips: 128 dark, the first 96 offered, then their light colours, which the 0x80 bit picks), 12 (tattoos and the like, 208 with the Dawntrail NPC colours)
/// and 13 (face paint, as lips); then from colour 4608 five blocks per tribe and sex ((tribe - 1) × 2 + sex), skin in the fourth (192) and
/// hair in the fifth (208, the Hrothgar tribes 192). One change from Ktisis: highlights are 192, not 208, since the file's block 6 holds plain
/// white (0xFFFFFFFF) from 192 on (read 2026-12-04, 186,752 bytes). The colours the game draws are other blocks (<see cref="Drawn"/>). No game access: the offline tests compile this file.
/// </summary>
internal sealed class HumanCmp
{
    public const string GamePath = "chara/xls/charamake/human.cmp";

    /// <summary>Colours per block, the colours a light palette offers, and the first per-tribe colour.</summary>
    public const int Block = 256, LightShown = 0x60, TribeStart = 18 * Block, TribeBlocks = 5;

    /// <summary>A light palette's length: the dark half's 128, then the 96 light ones the 0x80 bit picks (Brio's <c>HumanData.GetLipColors</c> layout).</summary>
    public const int LightLength = 128 + LightShown;

    /// <summary>The colours the file must hold: every tribe and sex of the sixteen tribes.</summary>
    public const int Needed = TribeStart + 32 * TribeBlocks * Block;

    private const int Hrothgar = 7;

    private readonly uint[] colours;

    private HumanCmp(uint[] colours) => this.colours = colours;

    /// <summary>The file read; <see cref="InvalidDataException"/> when it is shorter than <see cref="Needed"/> colours.</summary>
    public static HumanCmp Parse(byte[] data)
    {
        if (data.Length / 4 < Needed)
            throw new InvalidDataException($"human.cmp holds {data.Length / 4} colours, not the {Needed} needed.");
        var colours = new uint[data.Length / 4];
        for (var i = 0; i < colours.Length; i++)
            colours[i] = BitConverter.ToUInt32(data, i * 4);
        return new HumanCmp(colours);
    }

    /// <summary>The palette for a tribe (1 to 16) and sex (0 or 1); empty for one out of range (skin and hair only depend on them).</summary>
    public CmpPalette Palette(CustomizePalette palette, byte tribe, byte sex) => palette switch
    {
        CustomizePalette.Eyes => Slice(5 * Block, 192, false),
        CustomizePalette.Highlights => Slice(6 * Block, 192, false),
        CustomizePalette.Lips => Slice(11 * Block, LightLength, true),
        CustomizePalette.Feature => Slice(12 * Block, 208, false),
        CustomizePalette.FacePaint => Slice(13 * Block, LightLength, true),
        _ when tribe is < 1 or > 16 || sex > 1 => CmpPalette.Empty,
        CustomizePalette.Skin => Slice(TribeOffset(tribe, sex) + 3 * Block, 192, false),
        CustomizePalette.Hair => Slice(TribeOffset(tribe, sex) + 4 * Block, LookSanitizer.RaceOf(tribe) == Hrothgar ? 192 : 208, false),
        _ => CmpPalette.Empty,
    };

    /// <summary>
    /// The colour the game draws for a customize value (a light palette's with its 0x80 bit), or null for a tribe or sex out of range. Of the UI
    /// lists only the eyes' has the same colours. Common blocks 0 (eyes), 1 (highlights), 2 (lips), 3 (tattoos and the like) and 4
    /// (face paint); of a tribe and sex's five the first is skin, the second and third hair, two colours a value of which the first is drawn.
    /// Checked 2026-12-22 against what Glamourer 1.7.1.3 reads off the game's own look: skin, hair and eyes on seven tribes and sexes, the
    /// others on one or two values.
    /// </summary>
    public uint? Drawn(CustomizePalette palette, byte tribe, byte sex, byte value) => palette switch
    {
        CustomizePalette.Eyes => colours[value],
        CustomizePalette.Highlights => colours[Block + value],
        CustomizePalette.Lips => colours[2 * Block + value],
        CustomizePalette.Feature => colours[3 * Block + value],
        CustomizePalette.FacePaint => colours[4 * Block + value],
        _ when tribe is < 1 or > 16 || sex > 1 => null,
        CustomizePalette.Skin => colours[TribeOffset(tribe, sex) + value],
        CustomizePalette.Hair => colours[TribeOffset(tribe, sex) + Block + value * 2],
        _ => null,
    };

    /// <summary>The first colour of a tribe and sex's five blocks.</summary>
    public static int TribeOffset(byte tribe, byte sex) => TribeStart + ((tribe - 1) * 2 + sex) * TribeBlocks * Block;

    private CmpPalette Slice(int start, int length, bool light) => new(colours[start..(start + length)], light);
}
