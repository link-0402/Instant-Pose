using InstantPose.Game;
using InstantPose.Tests.Support;
using static InstantPose.Tests.Support.Assertions;

namespace InstantPose.Tests;

/// <summary>
/// The customize editor's pure parts (P7.3): <c>human.cmp</c> read from a made-up file whose every colour is its own position (each list's
/// start and length, the tribe and sex blocks, the Hrothgar hair, the light half, a short file refused); the menus from sheet-like rows (each
/// byte's kind, the CharaMakeCustomize runs back and on, face paint's "none", the Iris Size and voice rows left out, the toggle names, the
/// facial feature icons per face); the face and hair lists against the files; the fit after a body change; the 0x80 switches and feature
/// toggles; heterochromia; the numbered fields' steps; and the revert on the fake game (in place, by redraw with the override dropped and
/// <c>DrawData</c> as first read, the refusals).
/// </summary>
internal static class CustomizeScenarios
{
    public static void Run()
    {
        Scenarios.Run(CmpCommonLists);
        Scenarios.Run(CmpTribeLists);
        Scenarios.Run(CmpDrawnColours);
        Scenarios.Run(CmpRefusesShortFile);
        Scenarios.Run(MenusFromRows);
        Scenarios.Run(RunsBackAndOn);
        Scenarios.Run(MenusAgainstFiles);
        Scenarios.Run(FitAfterBodyChange);
        Scenarios.Run(FlagBits);
        Scenarios.Run(Heterochromia);
        Scenarios.Run(NumberedSteps);
        Scenarios.Run(RevertInPlace);
        Scenarios.Run(RevertByRedraw);
        Scenarios.Run(RevertDataAsFound);
        Scenarios.Run(RevertRefuses);
    }

    private const int You = 201;
    private const nint YourAddress = 0x10000;

    /// <summary>A human.cmp of <paramref name="colours"/> colours, each its own position.</summary>
    private static byte[] Cmp(int colours)
    {
        var bytes = new byte[colours * 4];
        for (var i = 0; i < colours; i++)
            BitConverter.TryWriteBytes(bytes.AsSpan(i * 4), (uint)i);
        return bytes;
    }

    private static readonly HumanCmp Fixture = HumanCmp.Parse(Cmp(HumanCmp.Needed + 1120));

    private static bool Starts(CmpPalette palette, int start, int length, bool light) =>
        palette.Colours.Length == length && palette.Colours[0] == start && palette.Colours[^1] == start + length - 1 && palette.Light == light;

    private static void CmpCommonLists()
    {
        Check(Starts(Fixture.Palette(CustomizePalette.Eyes, 1, 0), 5 * 256, 192, false), "Eyes: block 5, 192 colours");
        Check(Starts(Fixture.Palette(CustomizePalette.Highlights, 1, 0), 6 * 256, 192, false), "Highlights: block 6, 192 colours (the file's white from 192 left out)");
        Check(Starts(Fixture.Palette(CustomizePalette.Lips, 1, 0), 11 * 256, 224, true), "Lips: block 11, 128 dark then 96 light");
        Check(Starts(Fixture.Palette(CustomizePalette.Feature, 1, 0), 12 * 256, 208, false), "Tattoos and the like: block 12, 208 with the NPC colours");
        Check(Starts(Fixture.Palette(CustomizePalette.FacePaint, 1, 0), 13 * 256, 224, true), "Face paint: block 13, as lips");
        var lips = Fixture.Palette(CustomizePalette.Lips, 1, 0);
        Check(lips.Shown == 96 && Fixture.Palette(CustomizePalette.Eyes, 1, 0).Shown == 192, "A light list offers its first 96; the others all");
        Check(lips.Colour(5) == 11 * 256 + 5 && lips.Colour(0x85) == 11 * 256 + 0x85, "A light value (0x80 on) shows the colour 128 on");
        Check(lips.Colour(224) == null && lips.Colour(223) != null, "Past the list: no colour");
        Check(Fixture.Palette(CustomizePalette.Eyes, 0, 9).Colours.Length == 192, "The common lists don't depend on the tribe or sex");
    }

    private static void CmpTribeLists()
    {
        Check(HumanCmp.TribeOffset(1, 0) == 4608 && HumanCmp.TribeOffset(1, 1) == 4608 + 1280 && HumanCmp.TribeOffset(16, 1) == 4608 + 31 * 1280,
            "Tribe and sex blocks: from 4608, 1280 each, (tribe - 1) * 2 + sex");
        Check(Starts(Fixture.Palette(CustomizePalette.Skin, 1, 0), 4608 + 768, 192, false), "Midlander men's skin: their fourth block, 192");
        Check(Starts(Fixture.Palette(CustomizePalette.Hair, 1, 0), 4608 + 1024, 208, false), "Midlander men's hair: their fifth block, 208");
        Check(Starts(Fixture.Palette(CustomizePalette.Skin, 16, 1), 4608 + 31 * 1280 + 768, 192, false), "Veena women's skin: the last block set");
        Check(Starts(Fixture.Palette(CustomizePalette.Hair, 16, 1), 4608 + 31 * 1280 + 1024, 208, false), "Veena women's hair");
        Check(Starts(Fixture.Palette(CustomizePalette.Hair, 13, 0), 4608 + 24 * 1280 + 1024, 192, false)
            && Fixture.Palette(CustomizePalette.Hair, 14, 1).Colours.Length == 192, "Hrothgar fur: 192 (no NPC colours)");
        Check(Fixture.Palette(CustomizePalette.Hair, 12, 1).Colours.Length == 208, "Xaela hair: 208");
        Check(Fixture.Palette(CustomizePalette.Skin, 0, 0).Colours.Length == 0 && Fixture.Palette(CustomizePalette.Hair, 17, 0).Colours.Length == 0
            && Fixture.Palette(CustomizePalette.Skin, 1, 2).Colours.Length == 0, "Tribe 0, tribe 17 or sex 2: no skin or hair list");
    }

    /// <summary>The colours the game draws, in their own blocks (read in game 2026-12-22): not the UI lists' positions.</summary>
    private static void CmpDrawnColours()
    {
        Check(Fixture.Drawn(CustomizePalette.Eyes, 0, 9, 34) == 34 && Fixture.Drawn(CustomizePalette.Highlights, 0, 9, 34) == 256 + 34
            && Fixture.Drawn(CustomizePalette.Lips, 0, 9, 172) == 512 + 172 && Fixture.Drawn(CustomizePalette.Feature, 0, 9, 3) == 768 + 3
            && Fixture.Drawn(CustomizePalette.FacePaint, 0, 9, 165) == 1024 + 165, "Drawn: eyes, highlights, lips, tattoos and face paint in blocks 0 to 4, whatever the tribe");
        Check(Fixture.Drawn(CustomizePalette.Skin, 7, 1, 17) == 21265 && Fixture.Drawn(CustomizePalette.Hair, 7, 1, 60) == 21624
            && Fixture.Drawn(CustomizePalette.Hair, 16, 1, 255) == 4608 + 31 * 1280 + 256 + 510, "Drawn: skin in a tribe's first block, hair two a value from its second");
        Check(Fixture.Drawn(CustomizePalette.Skin, 0, 0, 1) == null && Fixture.Drawn(CustomizePalette.Hair, 17, 0, 1) == null && Fixture.Drawn(CustomizePalette.Skin, 1, 2, 1) == null,
            "Drawn: no skin or hair for tribe 0, tribe 17 or sex 2");
    }

    private static void CmpRefusesShortFile()
    {
        Reject(() => HumanCmp.Parse(Cmp(HumanCmp.Needed - 1)), "A human.cmp one colour short is refused");
        Reject(() => HumanCmp.Parse([]), "An empty human.cmp is refused");
        var exact = HumanCmp.Parse(Cmp(HumanCmp.Needed));
        Check(exact.Palette(CustomizePalette.Hair, 16, 1).Colours[^1] == 4608 + 31 * 1280 + 1024 + 207, "A file of exactly the colours needed is read to its last list");
        Check(HumanCmp.Needed == 4608 + 32 * 1280, "Needed: every tribe and sex");
    }

    /// <summary>CharaMakeCustomize rows: 1 to 5 (hairs 1 to 5), 131 to 140 (hairs 1 to 10), 2452 to 2455 (paints 1 to 4), each icon 1000 + its row.</summary>
    private static (byte, uint)? CustomizeRow(uint id) => id switch
    {
        >= 1 and <= 5 => ((byte)id, 1000 + id),
        >= 131 and <= 140 => ((byte)(id - 130), 1000 + id),
        >= 2452 and <= 2455 => ((byte)(id - 2451), 1000 + id),
        // Present but empty.
        6 or 130 or 141 or 2450 or 2451 => (0, 0),
        _ => null,
    };

    private static MakeMenu Menu(int customize, MenuKind kind, int count, string name, uint[]? parameters = null, byte[]? graphics = null) =>
        new(customize, (byte)kind, (byte)count, name, parameters ?? new uint[count], graphics ?? new byte[count]);

    /// <summary>A Midlander woman's row as the sheet lays it out (read 2026-12-04), cut down.</summary>
    private static MakeRow Row(uint hairParam = 133) => new(1, 1,
    [
        Menu(CustomizeIndex.Height, MenuKind.Slider, 100, "Height"),
        Menu(ActorLook.Face, MenuKind.Icons, 4, "Face", [11, 12, 13, 14], [1, 2, 3, 4]),
        Menu(CustomizeIndex.SkinColor, MenuKind.Colours, 192, "Skin Color"),
        Menu(CustomizeIndex.Hairstyle, MenuKind.Icons, 54, "Hairstyle", [hairParam, hairParam + 1]),
        Menu(CustomizeIndex.Jaw, MenuKind.List, 4, "Jaw", [1050, 1051, 1052, 1053], [0, 1, 2, 3]),
        Menu(CustomizeIndex.EyeColorLeft, MenuKind.List, 2, "Iris Size", [1075, 1076], [0, 1]),
        Menu(CustomizeIndex.EyeColorRight, MenuKind.EyeColours, 192, "Eye Color"),
        Menu(CustomizeIndex.LipColor, MenuKind.Colours, 96, "Lip Color"),
        Menu(CustomizeIndex.FacialFeatures, MenuKind.Toggles, 5, "Facial Features"),
        Menu(CustomizeIndex.FacialFeatures, MenuKind.Toggles, 2, "Tattoos"),
        Menu(CustomizeIndex.FacePaint, MenuKind.Icons, 27, "Face Paint", [2401, 2452]),
        Menu(0, MenuKind.List, 12, "Voice"),
        Menu(CustomizeIndex.Nose, MenuKind.List, 0, "Empty"),
    ],
    [[101, 102, 103, 104, 105, 106, 107], [201, 202, 203, 204, 205, 206, 207], [301, 302, 303, 304, 305, 306, 307], [401, 402, 403, 404, 405, 406, 407],
        [0, 0, 0, 0, 0, 0, 0]]);

    private static byte[] Values(MakeFeature? feature) => feature?.Options.Select(option => option.Value).ToArray() ?? [];

    private static void MenusFromRows()
    {
        var menus = CustomizeMenus.Build(Row(), CustomizeRow);
        Check(menus.Tribe == 1 && menus.Sex == 1, "The row's tribe and sex");
        Check(menus.Find(CustomizeIndex.Height) is { Kind: MenuKind.Slider, Name: "Height", Options.Length: 0 }, "Height: a slider");
        Check(menus.Find(ActorLook.Face) is { Kind: MenuKind.Icons } face && face.Options.SequenceEqual([new MakeOption(1, 11), new MakeOption(2, 12), new MakeOption(3, 13), new MakeOption(4, 14)]),
            "Faces of ten or fewer: values from the graphics, icons from the params");
        Check(Values(menus.Find(CustomizeIndex.Hairstyle)).SequenceEqual(Enumerable.Range(1, 10).Select(i => (byte)i))
            && menus.Find(CustomizeIndex.Hairstyle)!.Options[0].Icon == 1131, "Hairstyles: the run from row 131 (two before the first param) to the empty row 141");
        Check(Values(menus.Find(CustomizeIndex.FacePaint)).SequenceEqual(new byte[] { 0, 1, 2, 3, 4 }) && menus.Find(CustomizeIndex.FacePaint)!.Options[0].Icon == 0,
            "Face paint: \"none\" then the run from its second param");
        Check(menus.Find(CustomizeIndex.Jaw) is { Kind: MenuKind.List } jaw && Values(jaw).SequenceEqual(new byte[] { 0, 1, 2, 3 }) && jaw.Options.All(option => option.Icon == 0),
            "A numbered list: values, no icons (its params are names)");
        Check(menus.Find(CustomizeIndex.EyeColorLeft) == null, "The Iris Size row isn't byte 15 (the left eye's colour)");
        Check(menus.Find(CustomizeIndex.EyeColorRight) is { Kind: MenuKind.EyeColours } && menus.Find(CustomizeIndex.LipColor) is { Kind: MenuKind.Colours, Options.Length: 0 },
            "Colours: their kinds, no options");
        Check(menus.Find(0) == null && menus.Find(CustomizeIndex.Nose) == null, "The voice (byte 0) and an empty menu: none");
        Check(menus.Find(CustomizeIndex.FacialFeatures) is { Kind: MenuKind.Toggles, Name: "Facial Features" } && menus.ToggleNames.SequenceEqual(["Facial Features", "Tattoos"]),
            "Two toggle menus on byte 12: the first kept, both names listed");
        Check(menus.IconsFor(3).SequenceEqual(new uint[] { 301, 302, 303, 304, 305, 306, 307 }), "Facial feature icons by the face's place in its menu");
        Check(menus.IconsFor(9).SequenceEqual(new uint[] { 101, 102, 103, 104, 105, 106, 107 }), "A face the menu lacks: the first face's icons");
        Check(menus.FeatureIcons.Count == 4, "Only the menu's faces get icons (the row's fifth set is left)");
        var hrothgar = new MakeRow(13, 0, [Menu(ActorLook.Face, MenuKind.Icons, 2, "Face", [1, 2], [5, 6])], [[7, 7, 7, 7, 7, 7, 7], [8, 8, 8, 8, 8, 8, 8]]);
        Check(CustomizeMenus.Build(hrothgar, CustomizeRow).IconsFor(6)[0] == 8, "Hrothgar faces 5 and 6: icons by place, not by value");
        var none = CustomizeMenus.Build(new MakeRow(1, 0, [], []), CustomizeRow);
        Check(none.IconsFor(1).Length == 0 && none.ToggleNames.Length == 0, "No faces: no icons");
    }

    private static void RunsBackAndOn()
    {
        Check(Values(CustomizeMenus.Build(Row(1), CustomizeRow).Find(CustomizeIndex.Hairstyle)).SequenceEqual(new byte[] { 1, 2, 3, 4, 5 }),
            "A run whose first param is 1 (Midlander men's): from row 1, no row 0 (Ktisis's start wraps)");
        Check(CustomizeMenus.Run(6, CustomizeRow).Length == 0 && CustomizeMenus.Run(7, CustomizeRow).Length == 0, "Starting on an empty or missing row: nothing");
        Check(Values(new MakeFeature(0, MenuKind.Icons, "", CustomizeMenus.Run(140, CustomizeRow))).SequenceEqual(Enumerable.Range(1, 10).Select(i => (byte)i)),
            "From the run's last row: back to its first");
        (byte, uint)? Long(uint id) => id is >= 1000 and < 1400 ? ((byte)(id % 256), id) : null;
        var run = CustomizeMenus.Run(1200, Long);
        Check(run.Length == CustomizeMenus.MaxRun && run[0].Icon == 1000, "A long run: from its first row, at most 256");
        var back = CustomizeMenus.Run(1399, Long);
        Check(back[0].Icon == 1399 - CustomizeMenus.MaxRun, "Back at most 256 rows");
        Check(CustomizeMenus.Build(new MakeRow(1, 0, [Menu(CustomizeIndex.Hairstyle, MenuKind.Icons, 11, "Hair", [131])], []), CustomizeRow)
            .Find(CustomizeIndex.Hairstyle)!.Options.Length == 10, "Eleven: a run");
        Check(CustomizeMenus.Build(new MakeRow(1, 0, [Menu(CustomizeIndex.Hairstyle, MenuKind.Icons, 10, "Hair", [131, 132, 133, 134, 135, 136, 137, 138, 139, 140],
                [1, 2, 3, 4, 5, 6, 7, 8, 9, 10])], []), CustomizeRow).Find(CustomizeIndex.Hairstyle)!.Options[9] == new MakeOption(10, 140), "Ten: inline");
        Check(CustomizeMenus.Build(new MakeRow(1, 0, [Menu(CustomizeIndex.FacePaint, MenuKind.Icons, 27, "Paint", [2452])], []), CustomizeRow)
            .Find(CustomizeIndex.FacePaint)!.Options.Length == 1, "Face paint without a second param: \"none\" alone");
    }

    private static void MenusAgainstFiles()
    {
        // Highlander men: c0301. Faces 1 to 4 listed, their models at 101 to 104, and an NPC face 105; hairs 1 to 8 of the ten listed, and 200.
        var files = new HashSet<string>();
        foreach (var face in new[] { 101, 102, 103, 104, 105 })
            files.Add(LookFiles.FacePath(301, face));
        foreach (var hair in new[] { 1, 2, 3, 4, 5, 6, 7, 8, 200 })
            files.Add(LookFiles.HairPath(301, hair));
        var row = Row() with { Tribe = 2, Sex = 0 };
        var menus = CustomizeMenus.WithFiles(CustomizeMenus.Build(row, CustomizeRow), files.Contains);
        Check(Values(menus.Find(ActorLook.Face)).SequenceEqual(new byte[] { 1, 2, 3, 4, 105 }),
            "Faces: the four listed (models 100 above), 101 to 104 not again, the NPC face 105 found");
        Check(menus.Find(ActorLook.Face)!.Options[^1].Icon == 0 && menus.Find(ActorLook.Face)!.Options[0].Icon == 11, "A found face has no icon; a listed one keeps its own");
        Check(Values(menus.Find(CustomizeIndex.Hairstyle)).SequenceEqual(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 200 }), "Hairs: 9 and 10 without a model dropped, 200 found");
        Check(menus.Find(CustomizeIndex.Jaw) != null && menus.FeatureIcons.Count == 4, "The other menus kept");
        Check(LookFiles.FaceExists(301, 1, files.Contains) && !LookFiles.FaceExists(301, 6, files.Contains) && LookFiles.FaceExists(301, 105, files.Contains)
            && !LookFiles.FaceExists(301, 5, path => path == LookFiles.FacePath(301, 205)) && !LookFiles.FaceExists(301, 105, path => path == LookFiles.FacePath(301, 205)),
            "A face: its model, or below 100 the one 100 above (not 200, and not for a face of 100 or more)");
        Check(LookFiles.HairExists(301, 200, files.Contains) && !LookFiles.HairExists(301, 9, files.Contains), "A hair: its model");
        var noFaces = CustomizeMenus.WithFiles(new MakeMenus(1, 0, new Dictionary<int, MakeFeature>(), [], new Dictionary<byte, uint[]>()), _ => true);
        Check(noFaces.Features.Count == 0, "No face or hair menu: none made up");
    }

    /// <summary>A Hrothgar man's menus: faces 5 to 8, hairs 9 to 12, fur pattern (byte 20) 1 to 5, tails (22) 1 to 4, eye shape 0 to 4.</summary>
    private static MakeMenus Hrothgar() => new(13, 0, new Dictionary<int, MakeFeature>
    {
        [ActorLook.Face] = new(ActorLook.Face, MenuKind.Icons, "Face", [new(5, 0), new(6, 0), new(7, 0), new(8, 0)]),
        [CustomizeIndex.Hairstyle] = new(CustomizeIndex.Hairstyle, MenuKind.Icons, "Hairstyle", [new(9, 0), new(10, 0), new(11, 0), new(12, 0)]),
        [CustomizeIndex.LipColor] = new(CustomizeIndex.LipColor, MenuKind.Icons, "Fur Pattern", [new(1, 0), new(2, 0), new(3, 0), new(4, 0), new(5, 0)]),
        [ActorLook.TailShape] = new(ActorLook.TailShape, MenuKind.Icons, "Tail Shape", [new(1, 0), new(2, 0), new(3, 0), new(4, 0)]),
        [CustomizeIndex.EyeShape] = new(CustomizeIndex.EyeShape, MenuKind.List, "Eye Shape", [new(0, 0), new(1, 0), new(2, 0), new(3, 0), new(4, 0)]),
        [CustomizeIndex.Height] = new(CustomizeIndex.Height, MenuKind.Slider, "Height", []),
    }, [], new Dictionary<byte, uint[]>());

    private static void FitAfterBodyChange()
    {
        var look = AppearanceScenarios.Look();
        var now = (byte[])look.Customize.Clone();
        now[CustomizeIndex.Hairstyle] = 150;
        now[CustomizeIndex.LipColor] = 44;
        now[ActorLook.TailShape] = 2;
        now[CustomizeIndex.EyeShape] = 0x83;
        now[CustomizeIndex.Height] = 77;
        var (customize, asked) = CustomizeMenus.Body(now, 13, 0, Hrothgar());
        Check(customize[ActorLook.Race] == LookSanitizer.Hrothgar && customize[ActorLook.Tribe] == 13 && customize[ActorLook.Sex] == 0, "The tribe, its race and the sex");
        Check(customize[ActorLook.Face] == 5 && customize[CustomizeIndex.Hairstyle] == 9 && customize[CustomizeIndex.LipColor] == 1,
            "A face, hair and fur pattern the new tribe lacks: its first");
        Check(customize[ActorLook.TailShape] == 2 && customize[CustomizeIndex.EyeShape] == 0x83 && customize[CustomizeIndex.Height] == 77,
            "Bytes it lists, and sliders, kept (the eye shape's switch counted out)");
        Check(asked == (LookBits.CustomizeByte(ActorLook.Race) | LookBits.CustomizeByte(ActorLook.Sex) | LookBits.CustomizeByte(ActorLook.Tribe)
            | LookBits.CustomizeByte(ActorLook.Face) | LookBits.CustomizeByte(CustomizeIndex.Hairstyle) | LookBits.CustomizeByte(CustomizeIndex.LipColor)),
            "Asked: exactly the bytes that changed");
        Check(now[CustomizeIndex.Hairstyle] == 150 && now[ActorLook.Tribe] == 1, "The look it came from unchanged");
        var odd = (byte[])now.Clone();
        odd[CustomizeIndex.EyeShape] = 0x87;
        CustomizeMenus.Fit(odd, Hrothgar());
        Check(odd[CustomizeIndex.EyeShape] == 0x80, "A switched byte the tribe lacks: the first value, the switch kept");
        var plain = (byte[])now.Clone();
        plain[CustomizeIndex.EyeShape] = 7;
        Check(CustomizeMenus.Fit(plain, Hrothgar()) is var fitted && plain[CustomizeIndex.EyeShape] == 0 && (fitted & LookBits.CustomizeByte(CustomizeIndex.EyeShape)) != 0,
            "Without the switch: the first value, and counted");
        var (unread, unreadAsked) = CustomizeMenus.Body(now, 2, 1, null);
        Check(unread[ActorLook.Tribe] == 2 && unread[ActorLook.Race] == 1 && unread[CustomizeIndex.Hairstyle] == 150 && unreadAsked == LookBits.CustomizeByte(ActorLook.Tribe),
            "Menus not read yet: only the tribe, race and sex (a Highlander: the race unchanged, not asked)");
        var (sexOnly, sexAsked) = CustomizeMenus.Body(now, 1, 0, null);
        Check(sexOnly[ActorLook.Sex] == 0 && sexAsked == LookBits.CustomizeByte(ActorLook.Sex), "A sex change asks for the sex alone");
        var (same, sameAsked) = CustomizeMenus.With(now, (CustomizeIndex.Height, (byte)77));
        Check(sameAsked == LookFields.None && same.SequenceEqual(now) && !ReferenceEquals(same, now), "A value as it is: nothing asked, a copy");
        var (two, twoAsked) = CustomizeMenus.With(now, (CustomizeIndex.Height, (byte)10), (CustomizeIndex.BustSize, (byte)90));
        Check(two[CustomizeIndex.Height] == 10 && two[CustomizeIndex.BustSize] == 90 && now[CustomizeIndex.Height] == 77
            && twoAsked == (LookBits.CustomizeByte(CustomizeIndex.Height) | LookBits.CustomizeByte(CustomizeIndex.BustSize)), "Two bytes: both set, both asked, the source kept");
    }

    private static void FlagBits()
    {
        Check(CustomizeFlags.Flagged(CustomizeIndex.Highlights) && CustomizeFlags.Flagged(CustomizeIndex.EyeShape) && CustomizeFlags.Flagged(CustomizeIndex.Mouth)
            && CustomizeFlags.Flagged(CustomizeIndex.FacePaint), "Switched bytes: highlights, eye shape, mouth, face paint");
        Check(Enumerable.Range(0, ActorLook.CustomizeSize).Count(CustomizeFlags.Flagged) == 4, "No other byte is switched");
        Check(CustomizeFlags.Has(0x83) && !CustomizeFlags.Has(0x7F) && CustomizeFlags.ValueOf(0x83) == 3 && CustomizeFlags.ValueOf(0x05) == 5, "The switch and the value read apart");
        Check(CustomizeFlags.WithValue(0x83, 5) == 0x85 && CustomizeFlags.WithValue(0x03, 0x85) == 0x05, "A new value keeps the switch as it was, never its own");
        Check(CustomizeFlags.WithFlag(0x03, true) == 0x83 && CustomizeFlags.WithFlag(0x83, false) == 0x03 && CustomizeFlags.WithFlag(0x83, true) == 0x83
            && CustomizeFlags.WithFlag(0x03, false) == 0x03, "The switch set or cleared, the value kept");
        byte features = 0;
        for (var bit = 0; bit < CustomizeFlags.Toggles; bit++)
            features = CustomizeFlags.ToggleFeature(features, bit);
        Check(features == 0xFF && CustomizeFlags.Toggles == 8 && CustomizeFlags.LegacyTattoo == 7, "Eight toggles, the legacy tattoo the top bit");
        Check(CustomizeFlags.ToggleFeature(0b0000_0101, 2) == 0b0000_0001 && CustomizeFlags.ToggleFeature(0, CustomizeFlags.LegacyTattoo) == 0x80,
            "A toggle flips only its bit");
        Check(CustomizeFlags.Feature(0b0100_0010, 1) && CustomizeFlags.Feature(0b0100_0010, 6) && !CustomizeFlags.Feature(0b0100_0010, 0)
            && !CustomizeFlags.Feature(0b0100_0010, 7), "A toggle read by its bit");
    }

    private static void Heterochromia()
    {
        var customize = new byte[ActorLook.CustomizeSize];
        customize[CustomizeIndex.EyeColorRight] = 7;
        customize[CustomizeIndex.EyeColorLeft] = 7;
        Check(!CustomizeEyes.Odd(customize), "Same colours: linked");
        customize[CustomizeIndex.EyeColorLeft] = 9;
        Check(CustomizeEyes.Odd(customize), "Different: heterochromia");
        Check(CustomizeEyes.Pick(true, 3, linked: true).SequenceEqual([(CustomizeIndex.EyeColorRight, (byte)3), (CustomizeIndex.EyeColorLeft, (byte)3)]),
            "Linked: both eyes take the pick");
        Check(CustomizeEyes.Pick(true, 3, linked: false).SequenceEqual([(CustomizeIndex.EyeColorLeft, (byte)3)]), "Unlinked left: byte 15 alone");
        Check(CustomizeEyes.Pick(false, 3, linked: false).SequenceEqual([(CustomizeIndex.EyeColorRight, (byte)3)]), "Unlinked right: byte 9 alone");
        Check(CustomizeEyes.Link(customize).SequenceEqual([(CustomizeIndex.EyeColorRight, (byte)9)]), "Linking: the right eye takes the left's");
        var (linked, asked) = CustomizeMenus.With(customize, CustomizeEyes.Link(customize));
        Check(!CustomizeEyes.Odd(linked) && asked == LookBits.CustomizeByte(CustomizeIndex.EyeColorRight), "Linked after: one byte asked");
    }

    private static void NumberedSteps()
    {
        MakeOption[] options = [new(0, 0), new(4, 0), new(1, 0), new(2, 0)];
        Check(CustomizeMenus.Step(options, 2, 3) == 4, "Up past a gap: the next listed value");
        Check(CustomizeMenus.Step(options, 4, 3) == 2, "Down past a gap: the previous listed value");
        Check(CustomizeMenus.Step(options, 2, 1) == 1 && CustomizeMenus.Step(options, 0, 4) == 4, "A listed value typed: taken");
        Check(CustomizeMenus.Step(options, 4, 5) == null && CustomizeMenus.Step(options, 0, -1) == null, "Past the ends: nothing");
        Check(CustomizeMenus.Step(options, 2, 2) == null, "No move: nothing");
        Check(CustomizeMenus.Step(options, 9, 8) == 4 && CustomizeMenus.Step(options, 9, 10) == null, "From a value the menu lacks: the nearest listed on that side");
        Check(CustomizeMenus.Step([], 1, 2) == null, "No options: nothing");
    }

    private static (AppearanceScenarios.FakeGame Game, ActorAppearances Looks) Make()
    {
        var game = new AppearanceScenarios.FakeGame();
        game.Add(You, YourAddress);
        return (game, new ActorAppearances(game));
    }

    private static ActorLook With(ActorLook look, int index, byte value)
    {
        var bytes = (byte[])look.Customize.Clone();
        bytes[index] = value;
        return look with { Customize = bytes };
    }

    private static void Settle(ActorAppearances looks)
    {
        for (var frame = 0; frame < 5 && looks.Redraws.Count > 0; frame++)
            looks.Step();
    }

    private static void RevertInPlace()
    {
        var (game, looks) = Make();
        var first = game.Actors[You].Drawn;
        looks.Set(You, With(first, CustomizeIndex.Hairstyle, 9) with { Alpha = 0.5f }, LookBits.CustomizeByte(CustomizeIndex.Hairstyle) | LookFields.Alpha);
        Check(game.Actors[You].Drawn.Customize[CustomizeIndex.Hairstyle] == 9, "Set: the hair changed in place");
        game.Calls.Clear();
        var (outcome, problem) = looks.Revert(You);
        Check(problem == null && outcome is { Redrawing: false } && outcome.Path == "revert in place", "Revert: in place");
        Check(game.Calls.SequenceEqual(["UpdateCustomize 201", "SetAlpha 201"]), "Revert's calls: the customize and the alpha, nothing else");
        Check(game.Actors[You].Drawn.Equals(first), "The look as first touched");
        Check(looks.Baseline.Find(You) == null, "The baseline forgotten");
        Check(looks.Revert(You).Problem is { } again && again.Contains("no look changes to revert"), "A second revert: nothing to revert");
        var (_, looks2) = Make();
        looks2.Set(You, With(first, CustomizeIndex.Hairstyle, 9), LookBits.CustomizeByte(CustomizeIndex.Hairstyle));
        looks2.Set(You, first, LookBits.CustomizeByte(CustomizeIndex.Hairstyle));
        Check(looks2.Revert(You) is ({ Path: "nothing to revert", Changed: LookFields.None }, null) && looks2.Baseline.Count == 0,
            "Changed and changed back: nothing to write, the baseline forgotten");
        var (game4, looks4) = Make();
        looks4.Set(You, With(first, CustomizeIndex.Hairstyle, 9), LookBits.CustomizeByte(CustomizeIndex.Hairstyle));
        // Another plugin draws another skin after our change.
        game4.Actors[You].DrawnCustomize = With(game4.Actors[You].Drawn, CustomizeIndex.SkinColor, 6).Customize;
        looks4.Revert(You);
        Check(game4.Actors[You].Drawn.Customize[CustomizeIndex.Hairstyle] == 5 && game4.Actors[You].Drawn.Customize[CustomizeIndex.SkinColor] == 6,
            "Only the parts we touched go back; a skin drawn since by someone else stays");
        var (game3, looks3) = Make();
        looks3.Set(You, With(first, CustomizeIndex.Hairstyle, 9), LookBits.CustomizeByte(CustomizeIndex.Hairstyle));
        game3.UpdateAnswer = false;
        var (refused, _) = looks3.Revert(You);
        Check(refused is { Redrawing: true } && refused.Path.Contains("refused") && game3.Count("DisableDraw 201") == 1, "UpdateDrawData refused: the revert redraws");
    }

    private static void RevertByRedraw()
    {
        var (game, looks) = Make();
        var actor = game.Actors[You];
        var first = actor.Drawn;
        looks.Set(You, With(first, ActorLook.Face, 3) with { HatHidden = true }, LookBits.CustomizeByte(ActorLook.Face) | LookFields.HatHidden);
        Settle(looks);
        Check(looks.Overrides.Find(You) != null && actor.Drawn.Customize[ActorLook.Face] == 3 && actor.Data.HatHidden, "Set: the face redrawn, the override held, the hat hidden");
        game.Calls.Clear();
        var (outcome, problem) = looks.Revert(You);
        Check(problem == null && outcome is { Redrawing: true } && outcome.RedrawCause == LookBits.CustomizeByte(ActorLook.Face), "Revert: a redraw for the face");
        Check(looks.Overrides.Find(You) == null && looks.Overrides.Count == 0, "The override dropped first, so the redraw replays none of ours");
        Check(game.Calls.SequenceEqual(["WriteData 201", "DisableDraw 201"]), "DrawData written, then disabled; the hat waits");
        Check(looks.Set(You, first, LookBits.CustomizeByte(CustomizeIndex.Hairstyle)).Problem is { } busy && busy.Contains("redrawing"), "A set waits for the revert's redraw");
        Settle(looks);
        Check(looks.Redrawing(You) == null && actor.Drawn.Customize[ActorLook.Face] == 1 && !actor.Data.HatHidden && game.Count("SetHatHidden 201 False") == 1,
            "Drawn again as first touched, the hat shown after the redraw");
        Check(actor.Data.Customize.SequenceEqual(first.Customize) && looks.Baseline.Count == 0, "DrawData as first read; the baseline gone");
        looks.Set(You, With(actor.Drawn, CustomizeIndex.Hairstyle, 7), LookBits.CustomizeByte(CustomizeIndex.Hairstyle));
        Check(looks.Baseline.Find(You)!.First.Drawn.Customize[CustomizeIndex.Hairstyle] == first.Customize[CustomizeIndex.Hairstyle] && looks.Baseline.Find(You)!.Touched == LookBits.CustomizeByte(CustomizeIndex.Hairstyle),
            "The next change takes a new first touch");
    }

    private static void RevertDataAsFound()
    {
        var (game, looks) = Make();
        var actor = game.Actors[You];
        // Glamourer drew another hair colour: DrawData keeps the game's 20.
        actor.DrawnCustomize = With(actor.Data, CustomizeIndex.HairColor, 33).Customize;
        var foundData = actor.Data;
        looks.Set(You, With(actor.Drawn, ActorLook.Face, 3), LookBits.CustomizeByte(ActorLook.Face));
        Settle(looks);
        Check(actor.Data.Customize[CustomizeIndex.HairColor] == 33, "The redraw wrote the drawn hair colour into DrawData");
        looks.Revert(You);
        Check(actor.Data.Equals(foundData), "Revert: DrawData exactly as first read (the game's hair colour too)");
        Settle(looks);
        Check(actor.Drawn.Customize[ActorLook.Face] == 1 && !actor.Disabled && looks.Redraws.Count == 0, "Drawn again from it, not left disabled");

        // The face changed and changed back: drawn as first touched, but DrawData still holds the drawn hair colour the redraws wrote.
        var (game2, looks2) = Make();
        var other = game2.Actors[You];
        other.DrawnCustomize = With(other.Data, CustomizeIndex.HairColor, 33).Customize;
        var otherData = other.Data;
        looks2.Set(You, With(other.Drawn, ActorLook.Face, 3), LookBits.CustomizeByte(ActorLook.Face));
        Settle(looks2);
        looks2.Set(You, With(other.Drawn, ActorLook.Face, 1), LookBits.CustomizeByte(ActorLook.Face));
        Settle(looks2);
        game2.Calls.Clear();
        var (dataOnly, _) = looks2.Revert(You);
        Check(dataOnly is { Path: "revert in place", Changed: LookFields.None, Redrawing: false } && game2.Calls.SequenceEqual(["WriteData 201"]),
            "Nothing drawn to change: DrawData alone written back, no redraw");
        Check(other.Data.Equals(otherData) && other.DrawnCustomize[CustomizeIndex.HairColor] == 33, "DrawData as first read, the drawn look left");
    }

    private static void RevertRefuses()
    {
        var (game, looks) = Make();
        var first = game.Actors[You].Drawn;
        Check(looks.Revert(You).Problem is { } none && none.Contains("no look changes to revert"), "No change made: nothing to revert");
        looks.Set(You, With(first, CustomizeIndex.Hairstyle, 9), LookBits.CustomizeByte(CustomizeIndex.Hairstyle));
        game.Calls.Clear();
        foreach (var index in new[] { 0, 199, 440 })
            Check(looks.Revert(index).Problem is { } outside && outside.Contains("Only GPose actors"), $"Object {index}: refused");
        Check(looks.Revert(200).Problem != null, "Object 200 untracked (the usual EventNpc): refused");
        game.InGPose = false;
        Check(looks.Revert(You).Problem == ActorAppearances.NotGPosing, "Out of GPose: refused");
        game.InGPose = true;
        game.Add(You, YourAddress + 0x8000);
        Check(looks.Revert(You).Problem is { } other && other.Contains("no look changes to revert"), "Another actor at the index: not the baseline's, refused");
        Check(game.Calls.Count == 0, "No game call for any refusal");
        var (game2, looks2) = Make();
        looks2.Set(You, With(first, ActorLook.Face, 3), LookBits.CustomizeByte(ActorLook.Face));
        game2.Calls.Clear();
        Check(looks2.Revert(You).Problem is { } busy && busy.Contains("redrawing") && game2.Calls.Count == 0 && looks2.Baseline.Count == 1,
            "A redraw under way: refused, the baseline kept");
        Settle(looks2);
        game2.Untracked.Add(You);
        Check(looks2.Revert(You).Problem is { } untracked && untracked.Contains("The actor is gone"), "No longer tracked: refused");
    }
}
