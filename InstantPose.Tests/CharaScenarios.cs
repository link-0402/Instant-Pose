using System.Numerics;
using System.Text;
using InstantPose.Game;
using InstantPose.Tests.Support;
using static InstantPose.Tests.Support.Assertions;

namespace InstantPose.Tests;

/// <summary>
/// .chara files (P7.7) without the game: a file as Brio writes it and one as Ktisis writes it read field by field; the variants both write
/// (enum names and numbers, Ktisis's spellings, flags as names, a bare-number glasses, a byte order mark, trailing commas and comments,
/// vectors without spaces, null as absent); every refusal; the export written and read back (Brio's order, Ktisis's header, nothing null);
/// the parts each import mode asks for and the colours it takes; the glasses rule (a file without glasses leaves the actor's); the Bridge
/// export path rule; and the applies on the fake game: in place with the colours at once, a redraw with the colours after it, a refusal, and a
/// spawn's queued apply with its forced redraw putting exactly the parts taken into the override table and dropping its copied Glamourer state
/// before the enable.
/// </summary>
internal static class CharaScenarios
{
    public static void Run()
    {
        Scenarios.Run(BrioShape);
        Scenarios.Run(KtisisShape);
        Scenarios.Run(EnumVariants);
        Scenarios.Run(SyntaxVariants);
        Scenarios.Run(Refusals);
        Scenarios.Run(RaceZero);
        Scenarios.Run(MuscleToneNeedsAColour);
        Scenarios.Run(ExportRoundTrip);
        Scenarios.Run(BrioRoundTrip);
        Scenarios.Run(WrittenShape);
        Scenarios.Run(FeatureNames);
        Scenarios.Run(ModeFields);
        Scenarios.Run(ModeColours);
        Scenarios.Run(MasksFollowTheFile);
        Scenarios.Run(GlassesRule);
        Scenarios.Run(ExportPaths);
        Scenarios.Run(ApplyInPlace);
        Scenarios.Run(ApplyRedrawThenColours);
        Scenarios.Run(ApplyColoursOnly);
        Scenarios.Run(ApplyNothingToTake);
        Scenarios.Run(ApplyColourRefused);
        Scenarios.Run(ApplySceneLook);
        Scenarios.Run(ApplySceneHeld);
        Scenarios.Run(ApplyGuard);
        Scenarios.Run(ApplyGlasses);
        Scenarios.Run(ColoursDroppedWhenActorChanges);
        Scenarios.Run(SpawnApplied);
        Scenarios.Run(SpawnDropsCopiedLook);
        Scenarios.Run(SpawnWaitsForRedraw);
        Scenarios.Run(SpawnGone);
        Scenarios.Run(SpawnTimesOut);
        Scenarios.Run(QueueRules);
        Scenarios.Run(SpawnFromNpc);
        Scenarios.Run(ModelIdRoundTrip);
    }

    private const int You = 201, Spawned = 240;
    private const nint YourAddress = 0x10000, SpawnAddress = 0x50000;

    // As Brio writes a file (System.Text.Json, enums as names, structs never null, its shader colours as strings).
    private const string Brio = """
        {
          "FileExtension": ".chara",
          "TypeName": "Brio Character File",
          "ModelType": 0,
          "Race": "Lalafel",
          "Gender": "Feminine",
          "Age": "Normal",
          "Height": 50,
          "Tribe": "Dunesfolk",
          "Head": 2,
          "Hair": 104,
          "EnableHighlights": true,
          "Skintone": 3,
          "REyeColor": 7,
          "HairTone": 20,
          "Highlights": 21,
          "FacialFeatures": "First, Third, LegacyTattoo",
          "LimbalEyes": 5,
          "Eyebrows": 1,
          "LEyeColor": 8,
          "Eyes": 2,
          "Nose": 3,
          "Jaw": 1,
          "Mouth": 129,
          "LipsToneFurPattern": 4,
          "EarMuscleTailSize": 60,
          "TailEarsType": 0,
          "Bust": 30,
          "FacePaint": 0,
          "FacePaintColor": 0,
          "MainHand": { "Color": "1, 1, 1", "Scale": "1, 1, 1", "ModelSet": 2001, "ModelBase": 5, "ModelVariant": 1, "DyeId": 3, "DyeId2": 4 },
          "OffHand": { "Color": "1, 1, 1", "Scale": "1, 1, 1", "ModelSet": 0, "ModelBase": 0, "ModelVariant": 0, "DyeId": 0, "DyeId2": 0 },
          "HeadGear": { "ModelBase": 6121, "ModelVariant": 12, "DyeId": 1, "DyeId2": 2 },
          "Body": { "ModelBase": 200, "ModelVariant": 3, "DyeId": 0, "DyeId2": 0 },
          "Hands": { "ModelBase": 201, "ModelVariant": 1, "DyeId": 0, "DyeId2": 0 },
          "Legs": { "ModelBase": 202, "ModelVariant": 1, "DyeId": 0, "DyeId2": 0 },
          "Feet": { "ModelBase": 203, "ModelVariant": 1, "DyeId": 0, "DyeId2": 0 },
          "Ears": { "ModelBase": 53, "ModelVariant": 1, "DyeId": 0, "DyeId2": 0 },
          "Neck": { "ModelBase": 54, "ModelVariant": 1, "DyeId": 0, "DyeId2": 0 },
          "Wrists": { "ModelBase": 55, "ModelVariant": 1, "DyeId": 0, "DyeId2": 0 },
          "LeftRing": { "ModelBase": 56, "ModelVariant": 1, "DyeId": 0, "DyeId2": 0 },
          "RightRing": { "ModelBase": 57, "ModelVariant": 1, "DyeId": 0, "DyeId2": 0 },
          "Glasses": { "GlassesId": 5 },
          "Transparency": 0.75,
          "MuscleTone": 1,
          "HeightMultiplier": 1,
          "SkinColor": "0.5, 0.4, 0.3",
          "MouthColor": "0.6, 0.2, 0.2, 1",
          "HairColor": "0.1, 0.1, 0.1",
          "HairHighlight": "0.9, 0.8, 0.7",
          "RightEyeColor": "0.2, 0.3, 0.4",
          "LeftEyeColor": "0.5, 0.6, 0.7",
          "LimbalRingColor": "0.3, 0.3, 0.3"
        }
        """;

    // As Ktisis writes a file (every field nullable, its header and nickname, no glasses key, a weapon's dyes as numbers).
    private const string Ktisis = """
        {
          "FileExtension": ".chara",
          "TypeName": "Anamnesis Character File",
          "FileVersion": 1,
          "Nickname": "Tester",
          "ModelType": 0,
          "Race": "Miqote",
          "Gender": "Masculine",
          "Age": "Normal",
          "Height": 40,
          "Tribe": "KeeperOfTheMoon",
          "Head": 1,
          "Hair": null,
          "EnableHighlights": false,
          "Skintone": 5,
          "FacialFeatures": "None",
          "MainHand": { "Color": "1, 1, 1", "Scale": "1, 1, 1", "ModelSet": 301, "ModelBase": 31, "ModelVariant": 1, "DyeId": 255, "DyeId2": 0 },
          "OffHand": null,
          "HeadGear": { "ModelBase": 0, "ModelVariant": 0, "DyeId": 0, "DyeId2": 0 },
          "Body": { "ModelBase": 9903, "ModelVariant": 1, "DyeId": 0, "DyeId2": 0 },
          "Transparency": 1,
          "MuscleTone": 1
        }
        """;

    private static CharaFile Parse(string json)
    {
        var file = CharaFiles.Read(Encoding.UTF8.GetBytes(json), out var problem);
        Require(file != null && problem == null, $"read: {problem}");
        return file!;
    }

    /// <summary>Why the file is refused, or null when it reads.</summary>
    private static string? Refused(string json) => Refused(Encoding.UTF8.GetBytes(json));

    private static string? Refused(byte[] bytes) => CharaFiles.Read(bytes, out var problem) == null ? problem ?? "refused, no reason" : null;

    // A file that reads: a Midlander, then the fields given.
    private static string With(string fields) => "{ \"Race\": 1, \"Tribe\": 1" + (fields.Length > 0 ? ", " + fields : string.Empty) + " }";

    private static bool Near(Vector4 a, Vector4 b) => Vector4.Distance(a, b) < 1e-6f;

    private static LookFields Bytes(params int[] indices) => indices.Aggregate(LookFields.None, (all, index) => all | LookBits.CustomizeByte(index));

    private static LookFields Slots(int from, int to) => Enumerable.Range(from, to - from + 1).Aggregate(LookFields.None, (all, slot) => all | LookBits.GearSlot(slot));

    private static void BrioShape()
    {
        var file = Parse(Brio);
        byte[] expected = [3, 1, 1, 50, 6, 2, 104, 0x80, 3, 7, 20, 21, 133, 5, 1, 8, 2, 3, 1, 129, 4, 60, 0, 30, 0, 0];
        Check(file.Look.Customize.SequenceEqual(expected), "every customize byte by Anamnesis's name, in order");
        Check(file.Look.Gear[0] == new LookGear(6121, 12, 1, 2) && file.Look.Gear[1] == new LookGear(200, 3, 0, 0) && file.Look.Gear[4] == new LookGear(203, 1, 0, 0),
            "HeadGear, Body and Feet: ModelBase is the id, then variant and dyes");
        Check(file.Look.Gear[5].Id == 53 && file.Look.Gear[7].Id == 55, "Ears to Wrists");
        Check(file.Look.Gear[8].Id == 57 && file.Look.Gear[9].Id == 56, "RightRing is slot 8 (RFinger), LeftRing slot 9");
        Check(file.Look.Weapons[0] == new LookWeapon(2001, 5, 1, 3, 4), "MainHand: ModelSet the id, ModelBase the type");
        Check(file.Look.Weapons[1] == new LookWeapon(0, 0, 0, 0, 0), "OffHand: empty, but there");
        Check(file.Look.Glasses[0] == 5 && file.Look.Glasses[1] == 0, "Glasses: the first slot");
        Check(file.Look.ModelId == 0 && file.Look.Alpha == .75f, "model 0, transparency .75");
        Check(file.Present == CharaFiles.Exported, "every part an export writes is present");
        Check(file.Held.Count == 8, "seven colours and the muscle tone");
        Check(Near(file.Held[HeldField.SkinColor], new Vector4(.5f, .4f, .3f, 0)) && Near(file.Held[HeldField.LipColor], new Vector4(.6f, .2f, .2f, 1)),
            "skin and mouth colours (the mouth's four parts)");
        Check(Near(file.Held[HeldField.HairColor], new Vector4(.1f, .1f, .1f, 0)) && Near(file.Held[HeldField.HighlightsColor], new Vector4(.9f, .8f, .7f, 0)),
            "hair and HairHighlight to the highlights colour");
        Check(Near(file.Held[HeldField.LeftEyeColor], new Vector4(.2f, .3f, .4f, 0)) && Near(file.Held[HeldField.RightEyeColor], new Vector4(.5f, .6f, .7f, 0)),
            "Brio's RightEyeColor is the +0x40 slot (LeftEyeColor), its LeftEyeColor +0x50");
        Check(Near(file.Held[HeldField.FeatureColor], new Vector4(.3f, .3f, .3f, 0)) && file.Held[HeldField.MuscleTone].X == 1, "limbal ring to the feature colour; muscle tone");
        Check(file.Nickname == null, "no nickname");
    }

    private static void KtisisShape()
    {
        var file = Parse(Ktisis);
        var c = file.Look.Customize;
        Check(c[ActorLook.Race] == 4 && c[ActorLook.Sex] == 0 && c[ActorLook.BodyType] == 1 && c[3] == 40 && c[ActorLook.Tribe] == 8 && c[ActorLook.Face] == 1,
            "race, gender, age, height, tribe and head");
        Check(c[7] == 0 && c[8] == 5 && c[12] == 0, "highlights off, skin tone, no facial features");
        Check(file.Present == (LookFields.ModelId | Bytes(0, 1, 2, 3, 4, 5, 7, 8, 12) | LookBits.WeaponSlot(0) | LookBits.GearSlot(0) | LookBits.GearSlot(1) | LookFields.Alpha),
            "present: the keys given, null ones (Hair, OffHand) and missing ones (Glasses, the other gear) not");
        Check(file.Look.Weapons[0] == new LookWeapon(301, 31, 1, 255, 0), "a weapon dye written as a number");
        Check(file.Look.Gear[1] == new LookGear(9903, 1, 0, 0) && file.Look.Gear[0] == default, "gear as given");
        Check(file.Held.Count == 0, "MuscleTone without a colour: no colours");
        Check(file.Nickname == "Tester", "Ktisis's nickname");
    }

    private static void EnumVariants()
    {
        Check(Parse(With("\"Race\": \"Lalafell\"").Replace("\"Race\": 1, ", string.Empty)).Look.Customize[ActorLook.Race] == 3, "Ktisis's Lalafell");
        Check(Parse("{ \"Race\": \"lalafel\" }").Look.Customize[ActorLook.Race] == 3, "a name with another case");
        Check(Parse("{ \"Race\": 3 }").Look.Customize[ActorLook.Race] == 3 && Parse("{ \"Race\": \"3\" }").Look.Customize[ActorLook.Race] == 3,
            "a number, or a number in a string");
        Check(Parse("{ \"Race\": \"AuRa\", \"Tribe\": \"Xaela\", \"Gender\": \"Feminine\", \"Age\": \"Young\" }").Look.Customize.Take(5).SequenceEqual(new byte[] { 6, 1, 4, 0, 12 }),
            "Au Ra, Xaela, feminine, young");
        Check(Parse("{ \"Race\": 1, \"Age\": \"Old\" }").Look.Customize[ActorLook.BodyType] == 3 && Parse("{ \"Race\": 1, \"Age\": 2 }").Look.Customize[ActorLook.BodyType] == 2,
            "Old is 3; an undefined age as a number");
        (string Name, byte Tribe)[] tribes =
        [
            ("SeekerOfTheSun", 7), ("SunSeeker", 7), ("KeeperOfTheMoon", 8), ("MoonKeeper", 8), ("Helions", 13), ("Helion", 13), ("TheLost", 14), ("Lost", 14),
            ("Midlander", 1), ("Veena", 16),
        ];
        foreach (var (name, tribe) in tribes)
            Check(Parse($"{{ \"Race\": 1, \"Tribe\": \"{name}\" }}").Look.Customize[ActorLook.Tribe] == tribe, $"tribe {name} is {tribe}");
        Check(Parse(With("\"FacialFeatures\": \"Second, Legacy\"")).Look.Customize[12] == 0x82, "Ktisis's Legacy");
        Check(Parse(With("\"FacialFeatures\": 133")).Look.Customize[12] == 133 && Parse(With("\"FacialFeatures\": \"7\"")).Look.Customize[12] == 7,
            "facial features as a number, or a number in a string");
        Check(Parse(With("\"FacialFeatures\": \"seventh,first\"")).Look.Customize[12] == 0x41, "flag names in any order and case, no space");
    }

    private static void SyntaxVariants()
    {
        var bom = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes(With("\"Height\": 9"))).ToArray();
        Check(CharaFiles.Read(bom, out _)?.Look.Customize[3] == 9, "a byte order mark is skipped");
        Check(Parse("{ \"Race\": 1, /* a comment */ \"Height\": 8, }").Look.Customize[3] == 8, "trailing commas and comments");
        Check(Parse(With("\"Glasses\": 7")).Look.Glasses[0] == 7, "Brio's older glasses: a bare number");
        Check(Parse(With("\"Glasses\": {}")).Present.HasFlag(LookBits.GlassesSlot(0)) && Parse(With("\"Glasses\": {}")).Look.Glasses[0] == 0,
            "a glasses object without an id: present, 0");
        var colours = Parse(With("\"SkinColor\": \"0.5,0.25,1\", \"HairColor\": \" 1 , 2 , 3 \""));
        Check(Near(colours.Held[HeldField.SkinColor], new Vector4(.5f, .25f, 1, 0)) && Near(colours.Held[HeldField.HairColor], new Vector4(1, 2, 3, 0)),
            "vectors without spaces, or with more");
        Check(Parse(With("\"Body\": { \"ModelBase\": 5 }")).Look.Gear[1] == new LookGear(5, 0, 0, 0), "a gear piece's missing members read 0");
        Check(Parse(With("\"Body\": { \"ModelBase\": 5, \"DyeId\": null }")).Look.Gear[1] == new LookGear(5, 0, 0, 0), "a null member reads 0");
        Check(!Parse(With("\"SkinColor\": null, \"Transparency\": null")).Present.HasFlag(LookFields.Alpha) && Parse(With("\"SkinColor\": null")).Held.Count == 0,
            "null is absent");
        Check(Parse(With("\"Unknown\": [1, 2], \"HeightMultiplier\": 1.2")).Present == (LookFields.ModelId | Bytes(0, 4)), "unknown keys ignored");
        Check(Parse(With("\"MainHand\": { \"ModelSet\": 1, \"Color\": \"bad\", \"Scale\": 3 }")).Look.Weapons[0].Id == 1, "a weapon's tint and scale aren't read");
        Check(Parse("{ \"ModelType\": 900 }").Look.ModelId == 900, "a model alone reads");
    }

    private static void Refusals()
    {
        Check(Refused(new byte[CharaFiles.MaximumBytes + 1])?.Contains("larger than 16 MB") == true, "a file over 16 MB");
        Check(Refused(new byte[CharaFiles.MaximumBytes]) is { } notJson && !notJson.Contains("larger"), "16 MB itself isn't too large (it fails as JSON)");
        Check(Refused("not json")?.Contains("isn't JSON") == true, "text that isn't JSON");
        Check(Refused("[1, 2]")?.Contains("isn't a JSON object") == true, "an array");
        Check(Refused("{ \"Race\": 1, \"Race\": 2 }")?.Contains("repeated") == true, "a repeated key");
        Check(Refused(With("\"Body\": { \"ModelBase\": 1, \"ModelBase\": 2 }"))?.Contains("repeated in Body") == true, "a key repeated in a gear piece");
        Check(Refused("{}")?.Contains("has no race or model") == true, "an empty object: race and model missing");
        Check(Refused("{ \"Race\": 0, \"ModelType\": 0, \"Height\": 50 }")?.Contains("has no race or model") == true, "race and model 0");
        Check(Refused("{ \"Race\": 9 }") != null && Refused("{ \"Race\": 8 }") == null, "race 9 refused, 8 (Viera) read");
        Check(Refused("{ \"Race\": 1, \"Tribe\": 17 }") != null && Refused("{ \"Race\": 1, \"Tribe\": 16 }") == null, "tribe 17 refused, 16 read");
        Check(Refused(With("\"Gender\": 2")) != null && Refused(With("\"Gender\": 1")) == null, "gender 2 refused, 1 read");
        Check(Refused(With("\"Height\": 256")) != null && Refused(With("\"Height\": -1")) != null && Refused(With("\"Height\": 1.5")) != null && Refused(With("\"Height\": 255")) == null,
            "a byte outside 0 to 255, or not whole");
        Check(Refused(With("\"Height\": \"50\"")) != null, "a plain byte as a string");
        Check(Refused("{ \"Race\": \"Elf\" }")?.Contains("Race 'Elf'") == true && Refused("{ \"Race\": \"12\" }") != null, "an unknown race name, or a number string out of range");
        Check(Refused(With("\"FacialFeatures\": \"Eighth\"")) != null && Refused(With("\"FacialFeatures\": 256")) != null && Refused(With("\"FacialFeatures\": \"300\"")) != null,
            "an unknown facial feature or a number out of range");
        Check(Refused(With("\"EnableHighlights\": 1")) != null, "EnableHighlights as a number");
        Check(Refused(With("\"Transparency\": 1.5")) != null && Refused(With("\"Transparency\": -0.1")) != null && Refused(With("\"Transparency\": \"1\"")) != null,
            "a transparency outside 0 to 1, or a string");
        Check(Refused(With("\"Transparency\": 0")) == null && Refused(With("\"Transparency\": 1")) == null, "transparency 0 and 1 read");
        Check(Refused(With("\"SkinColor\": \"NaN, 1, 1\"")) != null && Refused(With("\"SkinColor\": \"Infinity, 1, 1\"")) != null, "a colour that isn't finite");
        Check(Refused(With("\"SkinColor\": \"1, 1\"")) != null && Refused(With("\"MouthColor\": \"1, 1, 1\"")) != null && Refused(With("\"SkinColor\": [1, 1, 1]")) != null,
            "a colour with the wrong count of parts, or not a string");
        Check(Refused(With("\"SkinColor\": \"1, x, 1\"")) != null, "a colour part that isn't a number");
        Check(Refused(With("\"SkinColor\": \"1, 1, 1, 1\"")) != null, "a colour with more parts than its field has");
        Check(Refused(With("\"SkinColor\": \"1, 1, 1\", \"MuscleTone\": \"1\"")) != null, "a muscle tone that isn't a number");
        Check(Refused(With("\"Body\": { \"DyeId\": 256 }")) != null && Refused(With("\"Body\": { \"ModelBase\": 65536 }")) != null && Refused(With("\"Body\": 5")) != null,
            "a gear dye over 255, an id over 65535, a gear piece that isn't an object");
        Check(Refused(With("\"MainHand\": { \"DyeId\": 256 }")) != null && Refused(With("\"MainHand\": { \"ModelVariant\": 65535 }")) == null, "a weapon's dye over 255; its variant a ushort");
        Check(Refused(With("\"Glasses\": \"5\"")) != null && Refused(With("\"Glasses\": 70000")) != null, "glasses as a string, or over 65535");
        Check(Refused(With("\"ModelType\": -1")) != null, "a negative model id");
    }

    private static void RaceZero()
    {
        var file = Parse("{ \"ModelType\": 900, \"Race\": 0, \"Height\": 50, \"SkinColor\": \"1, 1, 1\", \"Body\": { \"ModelBase\": 3 } }");
        Check((file.Present & LookFields.Customize) == LookFields.None && file.Held.Count == 0, "race 0: no customize, no colours");
        Check(file.Look.ModelId == 900 && file.Present == (LookFields.ModelId | LookBits.GearSlot(1)), "its model and gear still present");
        var (target, asked) = CharaApply.Target(AppearanceScenarios.Look(), file, NpcParts.All);
        Check(asked == (LookFields.ModelId | LookBits.GearSlot(1)) && target.ModelId == 900 && target.Customize.SequenceEqual(AppearanceScenarios.Look().Customize),
            "applied: the model and gear, the actor's customize kept");
    }

    private static void MuscleToneNeedsAColour()
    {
        Check(Parse(With("\"MuscleTone\": 0.5")).Held.Count == 0, "a muscle tone alone isn't held (Brio's check)");
        var file = Parse(With("\"MuscleTone\": 0.5, \"HairColor\": \"1, 1, 1\""));
        Check(file.Held.Count == 2 && file.Held[HeldField.MuscleTone].X == .5f, "with a colour it is");
    }

    private static ActorLook Full()
    {
        var look = AppearanceScenarios.Look();
        var bytes = (byte[])look.Customize.Clone();
        bytes[7] = 0x80;
        bytes[12] = 0x85;
        bytes[ActorLook.TailShape] = 3;
        return look with
        {
            Customize = bytes,
            Gear = [.. Enumerable.Range(0, ActorLook.GearSlots).Select(slot => new LookGear((ushort)(300 + slot), (byte)(slot + 1), (byte)slot, (byte)(9 - slot)))],
            Weapons = [new LookWeapon(2001, 5, 3, 7, 8), new LookWeapon(2101, 6, 2, 1, 0)],
            Glasses = [12, 34],
            HatHidden = true,
            ModelId = 0,
            Alpha = .3f,
        };
    }

    private static Dictionary<HeldField, Vector4> AllColours() => new()
    {
        [HeldField.SkinColor] = new(.1f, .2f, .3f, 0),
        [HeldField.MuscleTone] = new(.75f, 0, 0, 0),
        [HeldField.LipColor] = new(.4f, .5f, .6f, .7f),
        [HeldField.HairColor] = new(1.5f, .25f, -.125f, 0),
        [HeldField.HighlightsColor] = new(.9f, .8f, .7f, 0),
        [HeldField.LeftEyeColor] = new(.11f, .22f, .33f, 0),
        [HeldField.RightEyeColor] = new(.44f, .55f, .66f, 0),
        [HeldField.FeatureColor] = new(1f / 3, 2f / 3, 1, 0),
    };

    private static void ExportRoundTrip()
    {
        var look = Full();
        var written = CharaFiles.From(look, AllColours(), "  Mira  ");
        Check(written.Nickname == "Mira" && written.Present == CharaFiles.Exported, "the export: the parts it writes, the name trimmed");
        var file = Parse(CharaFiles.Write(written));
        Check(file.Present == CharaFiles.Exported, "read back: the same parts present");
        Check((file.Look.Diff(look) & CharaFiles.Exported) == LookFields.None, "read back: the same look on every part written");
        Check(file.Look.Glasses[1] == 0 && !file.Look.HatHidden, "the second glasses and the toggles aren't in a file");
        Check(file.Held.Count == 8 && AllColours().All(pair => file.Held[pair.Key] == pair.Value), "read back: the same colours, exactly");
        Check(file.Nickname == "Mira", "read back: the nickname");
        Check(CharaFiles.From(look, new Dictionary<HeldField, Vector4>(), " ").Nickname == null, "a blank name is no nickname");
        var none = Parse(CharaFiles.Write(CharaFiles.From(look, new Dictionary<HeldField, Vector4>(), null)));
        Check(none.Held.Count == 0, "no colours held: none written, none read");
    }

    private static void BrioRoundTrip()
    {
        var brio = Parse(Brio);
        var again = Parse(CharaFiles.Write(brio));
        Check(again.Present == brio.Present && (again.Look.Diff(brio.Look) & brio.Present) == LookFields.None, "Brio's file written by us reads the same");
        Check(again.Held.Count == brio.Held.Count && brio.Held.All(pair => again.Held[pair.Key] == pair.Value), "with the same colours");
        var ktisis = Parse(Ktisis);
        var back = Parse(CharaFiles.Write(ktisis));
        Check(back.Present == ktisis.Present && (back.Look.Diff(ktisis.Look) & ktisis.Present) == LookFields.None && back.Nickname == "Tester",
            "Ktisis's file written by us: only its parts, the same");
    }

    private static void WrittenShape()
    {
        var text = CharaFiles.Write(CharaFiles.From(Full(), AllColours(), null));
        Check(text.Contains("\"FileExtension\": \".chara\"") && text.Contains("\"FileVersion\": 1") && text.Contains($"\"TypeName\": \"{CharaFiles.TypeName}\""), "Ktisis's header");
        Check(!text.Contains("Nickname") && !text.Contains("null"), "nothing null, no nickname when none");
        Check(text.Contains("\"Race\": \"Hyur\"") && text.Contains("\"Gender\": \"Feminine\"") && text.Contains("\"Age\": \"Normal\"") && text.Contains("\"Tribe\": \"Midlander\""),
            "enums by name");
        Check(text.Contains("\"EnableHighlights\": true") && text.Contains("\"FacialFeatures\": \"First, Third, LegacyTattoo\""), "the highlights switch and the features as flags");
        Check(text.IndexOf("\"LeftRing\"", StringComparison.Ordinal) < text.IndexOf("\"RightRing\"", StringComparison.Ordinal), "Brio's order: the left ring first");
        Check(text.Contains("\"Glasses\": {") && text.Contains("\"GlassesId\": 12"), "glasses as an object");
        Check(text.Contains("\"RightEyeColor\": \"0.11, 0.22, 0.33\"") && text.Contains("\"LeftEyeColor\": \"0.44, 0.55, 0.66\""), "the eyes in Brio's names");
        Check(text.Contains("\"MouthColor\": \"0.4, 0.5, 0.6, 0.7\"") && text.Contains("\"MuscleTone\": 0.75"), "the mouth's four parts, the muscle tone a number");
        Check(text.Contains("\"ModelSet\": 2001") && text.Contains("\"ModelBase\": 5") && text.Contains("\"Color\": \"1, 1, 1\""), "a weapon: set, base, the neutral tint");
        var odd = Full();
        var bytes = (byte[])odd.Customize.Clone();
        bytes[ActorLook.BodyType] = 2;
        bytes[ActorLook.Race] = 0;
        var oddText = CharaFiles.Write(CharaFiles.From(odd with { Customize = bytes, ModelId = 7 }, new Dictionary<HeldField, Vector4>(), null));
        Check(oddText.Contains("\"Age\": 2") && oddText.Contains("\"Race\": 0"), "an undefined value as a number, as .NET writes it");
        var noHighlights = (byte[])Full().Customize.Clone();
        noHighlights[7] = 0;
        Check(CharaFiles.Write(CharaFiles.From(Full() with { Customize = noHighlights }, new Dictionary<HeldField, Vector4>(), null)).Contains("\"EnableHighlights\": false"),
            "highlights off");
        var partial = new CharaFile(Full(), LookFields.ModelId | LookBits.GearSlot(3), new Dictionary<HeldField, Vector4>());
        var partialText = CharaFiles.Write(partial);
        Check(partialText.Contains("\"Legs\"") && !partialText.Contains("\"Race\"") && !partialText.Contains("\"Feet\"") && !partialText.Contains("Glasses")
              && !partialText.Contains("Transparency") && !partialText.Contains("MainHand"), "only the parts the file has are written");
    }

    private static void FeatureNames()
    {
        Check(CharaFiles.FeatureNames(0) == "None" && CharaFiles.FeatureNames(1) == "First" && CharaFiles.FeatureNames(0x80) == "LegacyTattoo", "None, one, the tattoo");
        Check(CharaFiles.FeatureNames(0x41) == "First, Seventh", "lowest first, joined by a comma and space");
        var bad = Enumerable.Range(0, 256).Where(value => Parse(With($"\"FacialFeatures\": \"{CharaFiles.FeatureNames((byte)value)}\"")).Look.Customize[12] != value).ToList();
        Check(bad.Count == 0, $"every value reads back from its names ({bad.Count} didn't)");
    }

    private static void ModeFields()
    {
        Check(CharaApply.Fields(NpcParts.Hair) == Bytes(NpcApply.HairBytes), "hair: hairstyle, highlights and their colours");
        Check(CharaApply.Fields(NpcParts.Face) == (Bytes(NpcApply.FaceBytes) | Bytes(NpcApply.FrameBytes)), "face: its bytes with race, sex, body type and tribe");
        Check(CharaApply.Fields(NpcParts.Body) == (Bytes(NpcApply.BodyBytes) | Bytes(NpcApply.FrameBytes) | LookFields.ModelId | LookFields.Alpha),
            "body: its bytes, the frame, the model id and the transparency");
        Check(CharaApply.Fields(NpcParts.Gear) == Slots(0, 4), "gear: head to feet");
        Check(CharaApply.Fields(NpcParts.Accessories) == (Slots(5, 9) | LookBits.GlassesSlot(0)), "accessories: ears to the rings and the first glasses");
        Check(CharaApply.Fields(NpcParts.Weapons) == LookFields.Weapons, "weapons: both");
        Check(CharaApply.Fields(NpcParts.All) == CharaFiles.Exported, "all: exactly what an export writes");
        Check(CharaApply.Fields(NpcParts.None) == LookFields.None, "none: nothing");
        Check((CharaApply.Fields(NpcParts.Equipment) & LookFields.Customize) == LookFields.None && (CharaApply.Fields(NpcParts.Customize) & (LookFields.Gear | LookFields.Weapons)) == LookFields.None,
            "equipment and customize don't overlap");
    }

    private static void ModeColours()
    {
        Check(CharaApply.Colours(NpcParts.Hair) == (HeldFields.HairColor | HeldFields.HighlightsColor), "hair colours");
        Check(CharaApply.Colours(NpcParts.Face) == (HeldFields.LipColor | HeldFields.LeftEyeColor | HeldFields.RightEyeColor | HeldFields.FeatureColor), "face colours");
        Check(CharaApply.Colours(NpcParts.Body) == (HeldFields.SkinColor | HeldFields.MuscleTone), "body: skin and muscle tone");
        Check(CharaApply.Colours(NpcParts.Equipment) == HeldFields.None && CharaApply.Colours(NpcParts.All) == HeldFields.Shader, "equipment none; all of them");
        var file = Parse(Brio);
        var hair = CharaApply.Held(NpcParts.Hair, file);
        Check(hair.Count == 2 && hair.ContainsKey(HeldField.HairColor) && hair.ContainsKey(HeldField.HighlightsColor), "a hair import takes the two hair colours");
        Check(CharaApply.Held(NpcParts.Face | NpcParts.Body, file).Count == 6 && CharaApply.Held(NpcParts.Gear, file).Count == 0, "face and body six, gear none");
    }

    private static void MasksFollowTheFile()
    {
        var ktisis = Parse(Ktisis);
        Check(CharaApply.Mask(NpcParts.All, ktisis) == ktisis.Present, "all: exactly the file's parts");
        Check(CharaApply.Mask(NpcParts.Hair, ktisis) == Bytes(7), "hair: only the hair bytes it has (EnableHighlights)");
        Check(CharaApply.Mask(NpcParts.Weapons, ktisis) == LookBits.WeaponSlot(0), "weapons: only the main hand it has");
        Check(CharaApply.Mask(NpcParts.Accessories, ktisis) == LookFields.None, "accessories: none in the file");
        Check(CharaApply.Mask(NpcParts.Gear, Parse(Brio)) == Slots(0, 4), "Brio's file: all of the gear");
        var now = AppearanceScenarios.Look();
        var (target, asked) = CharaApply.Target(now, ktisis, NpcParts.Gear | NpcParts.Hair);
        Check(asked == (LookBits.GearSlot(0) | LookBits.GearSlot(1) | Bytes(7)), "asked: the parts taken that the file has");
        Check(target.Gear[1] == new LookGear(9903, 1, 0, 0) && target.Gear[2] == now.Gear[2] && target.Customize[6] == now.Customize[6] && target.Customize[3] == now.Customize[3],
            "the target: the file's parts, the actor's elsewhere");
        Check(now.Gear[1] == AppearanceScenarios.Look().Gear[1], "the look applied to is unchanged");
    }

    private static void GlassesRule()
    {
        var now = AppearanceScenarios.Look() with { Glasses = [7, 4] };
        var without = Parse(Ktisis);
        var (kept, keptAsked) = CharaApply.Target(now, without, NpcParts.All);
        Check((keptAsked & (LookBits.GlassesSlot(0) | LookBits.GlassesSlot(1))) == LookFields.None && kept.Glasses.SequenceEqual(new ushort[] { 7, 4 }),
            "a file without glasses: the actor's glasses stay (not Ktisis's removal)");
        var nulled = Parse(With("\"Glasses\": null"));
        Check(CharaApply.Mask(NpcParts.All, nulled) == (LookFields.ModelId | Bytes(0, 4)), "glasses null: the same");
        var off = Parse(With("\"Glasses\": { \"GlassesId\": 0 }"));
        var (taken, takenAsked) = CharaApply.Target(now, off, NpcParts.All);
        Check((takenAsked & LookBits.GlassesSlot(0)) != 0 && taken.Glasses.SequenceEqual(new ushort[] { 0, 4 }), "a file with glasses 0 takes the first off, the second kept");
        Check((CharaApply.Mask(NpcParts.Equipment & ~NpcParts.Accessories, off) & LookBits.GlassesSlot(0)) == LookFields.None, "without accessories the glasses aren't taken");
    }

    private static void ExportPaths()
    {
        const string root = @"C:\Scratch\Temp\";
        Check(CharaFiles.ExportPathProblem(@"C:\Scratch\Temp\a.chara", root) == null, "a file in the temp folder");
        Check(CharaFiles.ExportPathProblem(@"C:\Scratch\Temp\deep\b.chara", @"C:\Scratch\Temp") == null, "deeper, the root given without a separator");
        Check(CharaFiles.ExportPathProblem(@"c:\scratch\TEMP\c.chara", root) == null, "case ignored");
        Check(CharaFiles.ExportPathProblem(@"C:\Users\me\Documents\d.chara", root) != null, "elsewhere refused");
        Check(CharaFiles.ExportPathProblem(@"C:\Scratch\Temp2\e.chara", root) != null, "a sibling sharing the prefix refused");
        Check(CharaFiles.ExportPathProblem(@"C:\Scratch\Temp\..\f.chara", root) != null, "a way out with .. refused");
        Check(CharaFiles.ExportPathProblem(@"C:\Scratch\Temp\", root) != null && CharaFiles.ExportPathProblem(@"C:\Scratch\Temp", root) != null, "the folder itself refused");
        Check(CharaFiles.ExportPathProblem("", root) != null && CharaFiles.ExportPathProblem("  ", root) != null, "no path refused");
    }

    // ---- The applies on the fake game ----

    /// <summary>The held fields on the appearance fake's actors: the shader colours readable on a human with a draw object.</summary>
    private sealed class FakeHeld(AppearanceScenarios.FakeGame game) : IHeldGame
    {
        public readonly Dictionary<(int Index, HeldField Field), Vector4> Written = [];
        public bool ShaderReadable = true;

        /// <summary>The tints and wetness that read, beside the shader colours: a weapon's only while the actor has one.</summary>
        public HeldFields Worn;

        public bool InGPose => game.InGPose;

        public LookActor? Tracked(int objectIndex) => game.Tracked(objectIndex);

        public bool Exists(LookActor actor) => game.Exists(actor);

        public HeldRead? ReadHeld(LookActor actor)
        {
            if (!game.Exists(actor))
                return null;
            var held = game.Actors[actor.ObjectIndex];
            var readable = held.DrawObject != 0 && held.Human && ShaderReadable ? HeldFields.Shader | Worn : HeldFields.None;
            var values = new Vector4[HeldLayout.Count];
            foreach (var ((index, field), value) in Written)
                if (index == actor.ObjectIndex && (readable & HeldLayout.Bit(field)) != 0)
                    values[(int)field] = value;
            return new HeldRead(values, readable, held.DrawObject, 0, 0);
        }

        public void WriteHeld(LookActor actor, HeldField field, Vector4 value)
        {
            if (!game.Exists(actor))
                throw new InvalidOperationException($"write on a stale actor {actor.ObjectIndex}");
            Written[(actor.ObjectIndex, field)] = value;
        }
    }

    private sealed class Rig
    {
        public readonly AppearanceScenarios.FakeGame Game = new();
        public readonly FakeHeld Held;
        public readonly ActorAppearances Looks;
        public readonly LookHolds Holds;
        public readonly CharaApplies Charas;
        public readonly List<string> Warnings = [];
        // The notes put on a spawn for its queued apply (ActorSpawns.AddNote), each "index: note".
        public readonly List<string> Notes = [];
        public bool? Settled = true;
        // What dropping the spawn's Glamourer state answers; the drop is written into the game's calls, so its order shows.
        public string? DropAnswer;
        // Whether the spawn still carries its copied Glamourer state (ActorSpawns.CarriesLook); a drop that goes clears it.
        public bool Looked;
        // The hat the plugins route had Glamourer hide on you (ActorLinks.HiddenHat).
        public LookGear? Hidden;

        public Rig(ActorLook? look = null)
        {
            Game.Add(You, YourAddress, look);
            Held = new FakeHeld(Game);
            Looks = new ActorAppearances(Game, Warnings.Add, null, (actor, _) =>
            {
                Game.Calls.Add($"DropLook {actor.ObjectIndex} {actor.Address:X}");
                if (DropAnswer == null && actor == new LookActor(Spawned, SpawnAddress))
                    Looked = false;
                return DropAnswer;
            }, actor => Looked && actor == new LookActor(Spawned, SpawnAddress), hiddenHat: index => index == You ? Hidden : null, hatUnder: (_, hat) => Hidden = hat);
            Holds = new LookHolds(Held);
            Charas = new CharaApplies(Looks, Holds, _ => Settled, Warnings.Add, (actor, note) => Notes.Add($"{actor.ObjectIndex}: {note}"));
        }

        /// <summary>One framework tick as the session runs them: the redraws, then the .chara applies.</summary>
        public void Frame()
        {
            Looks.Step();
            Charas.Step();
        }

        public void Frames(int count = 10)
        {
            for (var frame = 0; frame < count; frame++)
                Frame();
        }
    }

    /// <summary>The standard look with face 3, gear 700 and up dyed, another main hand and glasses 9.</summary>
    private static ActorLook Other()
    {
        var look = AppearanceScenarios.Look();
        var bytes = (byte[])look.Customize.Clone();
        bytes[ActorLook.Face] = 3;
        return look with
        {
            Customize = bytes,
            Gear = [.. Enumerable.Range(0, ActorLook.GearSlots).Select(slot => new LookGear((ushort)(700 + slot), 1, 2, 0))],
            Weapons = [new LookWeapon(3001, 1, 1, 4, 0), new LookWeapon(0, 0, 0, 0, 0)],
            Glasses = [9, 0],
        };
    }

    private static CharaFile FileOf(LookFields present, Dictionary<HeldField, Vector4>? held = null) => new(Other(), present | LookFields.ModelId, held ?? []);

    private static readonly Vector4 Lips = new(.4f, .1f, .1f, 1), Hair = new(.2f, .2f, .9f, 0);

    private static void ApplyInPlace()
    {
        var rig = new Rig();
        var file = FileOf(LookFields.Gear | LookFields.Customize, new() { [HeldField.HairColor] = Hair });
        var (outcome, problem) = rig.Charas.Apply(You, file, NpcParts.Gear | NpcParts.Hair);
        Check(problem == null && outcome is { Redrawing: false } && outcome.Changed == Slots(0, 4), "gear head to feet in place; the hair bytes the same, nothing else");
        Check(rig.Game.Actors[You].Drawn.Gear.Take(5).SequenceEqual(Other().Gear.Take(5)) && rig.Game.Actors[You].Drawn.Gear[5] == AppearanceScenarios.Look().Gear[5],
            "the actor wears the file's gear, its accessories kept");
        Check(rig.Held.Written.Count == 1 && rig.Held.Written[(You, HeldField.HairColor)] == Hair && rig.Holds.HeldOn(You, YourAddress) == HeldFields.HairColor,
            "the hair colour held at once");
        Check(rig.Looks.Overrides.Find(You)?.Fields == Slots(0, 4) && rig.Charas.Pending.Count == 0, "in place: the gear held for a later redraw, nothing waiting");
        Check(rig.Charas.Last is { Problem: null, Outcome: not null } last && last.Actor == new LookActor(You, YourAddress), "the last apply: this actor, no problem");
    }

    private static void ApplyRedrawThenColours()
    {
        var rig = new Rig();
        var file = FileOf(LookFields.Customize, new() { [HeldField.LipColor] = Lips, [HeldField.HairColor] = Hair });
        var (outcome, problem) = rig.Charas.Apply(You, file, NpcParts.Face);
        Check(problem == null && outcome is { Redrawing: true } && outcome.Changed == Bytes(ActorLook.Face), "another face: a redraw");
        Check(rig.Held.Written.Count == 0 && rig.Charas.Pending.Single().Wait == CharaWait.Colours && rig.Charas.Waiting(You), "the colours wait for the redraw");
        rig.Charas.Step();
        Check(rig.Held.Written.Count == 0, "a step while the redraw is under way writes nothing");
        rig.Frames();
        Check(rig.Looks.Redrawing(You) == null && rig.Charas.Pending.Count == 0, "the redraw ended, nothing waits");
        Check(rig.Held.Written.Count == 1 && rig.Held.Written[(You, HeldField.LipColor)] == Lips, "then the face's colour went on, not the hair's");
        Check(rig.Game.Actors[You].Drawn.Customize[ActorLook.Face] == 3 && rig.Charas.Last?.Problem == null, "the actor has the file's face");

        var late = new Rig();
        late.Charas.Apply(You, FileOf(LookFields.Customize, new() { [HeldField.LipColor] = Lips }), NpcParts.Face);
        late.Held.ShaderReadable = false;
        late.Frames();
        Check(late.Looks.Redrawing(You) == null && late.Charas.Pending.Count == 1 && late.Held.Written.Count == 0 && late.Charas.Last?.Problem == null,
            "redrawn but the colour buffer not readable yet: still waiting, not refused");
        late.Held.ShaderReadable = true;
        late.Frame();
        Check(late.Charas.Pending.Count == 0 && late.Held.Written[(You, HeldField.LipColor)] == Lips, "once readable, the colour goes on");
    }

    private static void ApplyColoursOnly()
    {
        var rig = new Rig();
        var (outcome, problem) = rig.Charas.Apply(You, FileOf(LookFields.None, new() { [HeldField.HairColor] = Hair }), NpcParts.Hair);
        Check(outcome == null && problem == null && rig.Game.Calls.Count == 0, "only colours: no set");
        Check(rig.Held.Written[(You, HeldField.HairColor)] == Hair && rig.Charas.Last is { Problem: null }, "the colour held");
    }

    private static void ApplyNothingToTake()
    {
        var rig = new Rig();
        var (outcome, problem) = rig.Charas.Apply(You, FileOf(LookFields.Gear, new() { [HeldField.HairColor] = Hair }), NpcParts.Weapons);
        Check(outcome == null && problem == "The file has none of weapons." && rig.Game.Calls.Count == 0 && rig.Held.Written.Count == 0, "weapons from a file without: refused, no call");
        Check(rig.Charas.Last?.Problem == problem, "the refusal is the last result");
    }

    private static void ApplyColourRefused()
    {
        var rig = new Rig();
        rig.Held.ShaderReadable = false;
        var (outcome, problem) = rig.Charas.Apply(You, FileOf(LookFields.Gear, new() { [HeldField.HairColor] = Hair }), NpcParts.Gear | NpcParts.Hair);
        Check(outcome != null && problem?.StartsWith("The look was applied, but not its colours", StringComparison.Ordinal) == true, "the gear went on, the colour refused");
        Check(rig.Game.Actors[You].Drawn.Gear[0] == Other().Gear[0] && rig.Held.Written.Count == 0, "gear changed, no colour written");
    }

    /// <summary>A scene's look (<see cref="SceneLooks"/>): its toggles go on with the gear, its tints and wetness with the body; a tint for a weapon the actor hasn't is left out alone.</summary>
    private static void ApplySceneLook()
    {
        var tint = new Vector4(.5f, .25f, 1, 1);
        var worn = new Dictionary<HeldField, Vector4> { [HeldField.CharacterTint] = tint, [HeldField.SwimmingWetness] = new(.6f, 0, 0, 0) };
        var file = SceneLooks.With(FileOf(LookFields.Gear) with { Look = Other() with { HatHidden = true } }, worn);
        Check((CharaApply.Mask(NpcParts.Gear, file) & LookFields.Toggles) == LookFields.Toggles && (CharaApply.Mask(NpcParts.All & ~NpcParts.Gear, file) & LookFields.Toggles) == LookFields.None &&
              CharaApply.Held(NpcParts.Body, file).Count == 2 && CharaApply.Held(NpcParts.Equipment, file).Count == 0,
            "a scene's look: toggles with the gear, tints and wetness with the body");
        var rig = new Rig();
        rig.Held.Worn = HeldFields.CharacterTint | HeldFields.Wetness;
        var (_, problem) = rig.Charas.Apply(You, file, NpcParts.All);
        rig.Frames();
        Check(problem == null && rig.Game.Actors[You].Data.HatHidden && rig.Held.Written.Count == 2 && rig.Held.Written[(You, HeldField.CharacterTint)] == tint, "applied: the hat hidden, the tint and wetness held");
        Check(rig.Game.Actors[You].Drawn.Gear[GearSlot.Head] == default && rig.Looks.Read(You)!.Drawn.Gear[GearSlot.Head] == Other().Gear[GearSlot.Head], "its head bare, with the scene's hat under it");
        rig.Charas.Apply(You, SceneLooks.With(FileOf(LookFields.Gear), []), NpcParts.All);
        rig.Frames();
        Check(!rig.Game.Actors[You].Data.HatHidden && rig.Game.Actors[You].Drawn.Gear[GearSlot.Head] == Other().Gear[GearSlot.Head], "one saved with the hat shown shows its own hat again");

        var armed = SceneLooks.With(FileOf(LookFields.Customize), new Dictionary<HeldField, Vector4>(worn) { [HeldField.OffHandTint] = tint });
        var bare = new Rig();
        bare.Held.Worn = HeldFields.CharacterTint | HeldFields.Wetness;
        bare.Charas.Apply(You, armed, NpcParts.All, true);
        bare.Frames();
        Check(bare.Held.Written.Count == 0 && bare.Charas.Pending.Count == 1, "a weapon's tint waits a moment for the weapon after a redraw");
        bare.Frames(CharaApplies.WeaponFrames);
        Check(bare.Held.Written.Count == 2 && bare.Charas.Pending.Count == 0 && bare.Charas.Last?.Problem?.Contains("tint of a weapon that isn't there", StringComparison.Ordinal) == true,
            $"no weapon: the rest goes on without it, said ({bare.Charas.Last?.Problem})");
        var late = new Rig();
        late.Held.Worn = HeldFields.CharacterTint | HeldFields.Wetness;
        late.Charas.Apply(You, armed, NpcParts.All, true);
        late.Frames(20);
        late.Held.Worn |= HeldFields.OffHandTint;
        late.Frame();
        Check(late.Held.Written.Count == 3 && late.Charas.Last?.Problem == null, "a weapon that comes in time gets its tint");
        var drawn = new Rig();
        drawn.Held.Worn = HeldFields.CharacterTint | HeldFields.Wetness;
        drawn.Charas.Apply(You, FileOf(LookFields.Weapons, new Dictionary<HeldField, Vector4> { [HeldField.MainHandTint] = tint }), NpcParts.All);
        Check(drawn.Game.Count($"DisableDraw {You}") == 0 && drawn.Held.Written.Count == 0 && drawn.Charas.Pending.Count == 1, "a weapon put on in place: its tint waits for it too");
        drawn.Held.Worn |= HeldFields.MainHandTint;
        drawn.Frame();
        Check(drawn.Held.Written.Count == 1 && drawn.Charas.Last?.Problem == null, "and goes on with it");
    }

    /// <summary>A scene's look on your character (<see cref="CharaApplies.ApplyScene"/>): what is held and not in it is let go, unless the look is refused; toggles Glamourer took are left to it.</summary>
    private static void ApplySceneHeld()
    {
        var look = SceneLooks.With(FileOf(LookFields.Customize | LookFields.Gear) with { Look = Other() with { HatHidden = true } }, []);
        var rig = new Rig();
        rig.Holds.Set(You, new Dictionary<HeldField, Vector4> { [HeldField.LipColor] = Lips });
        rig.Game.Files = [];
        Check(rig.Charas.ApplyScene(You, look, LookFields.None, false) != null && rig.Holds.HeldOn(You, YourAddress) == HeldFields.LipColor && rig.Held.Written[(You, HeldField.LipColor)] == Lips,
            "a look refused: the colour held stays held");
        rig.Game.Files = null;
        var problem = rig.Charas.ApplyScene(You, look, LookFields.None, false);
        rig.Frames();
        Check(problem == null && rig.Holds.HeldOn(You, YourAddress) == HeldFields.None && rig.Game.Actors[You].Data.HatHidden,
            "one that goes on: the colour let go, the hat hidden");
        foreach (var redraw in new[] { false, true })
        {
            // Glamourer hides the hat, but the old one may still be drawn in this frame.
            var routed = new Rig { Hidden = AppearanceScenarios.Look().Gear[GearSlot.Head] };
            problem = routed.Charas.ApplyScene(You, look, LookFields.Toggles, redraw);
            routed.Frames();
            Check(problem == null && !routed.Game.Calls.Any(call => call.StartsWith("SetHatHidden", StringComparison.Ordinal)) &&
                  routed.Game.Count($"SetGear {You} {GearSlot.Head}") == 0 && routed.Hidden == Other().Gear[GearSlot.Head],
                $"toggles Glamourer took: not set again, the scene's hat kept under the empty head, not drawn (redraw {redraw})");
        }
        var refused = new Rig();
        refused.Charas.ApplyScene(You, look, LookFields.Toggles, false, AppearanceScenarios.Look().Gear[GearSlot.Head]);
        refused.Frames();
        Check(refused.Game.Actors[You].Drawn.Gear[GearSlot.Head] == default, "a hat Glamourer refused to hide: left out, not drawn");
        var bare = new Rig();
        bare.Game.Actors[You].DrawHead(default);
        bare.Charas.ApplyScene(You, SceneLooks.With(FileOf(LookFields.Gear) with { Look = Other().WithHead(default) }, []), LookFields.Toggles, false, AppearanceScenarios.Look().Gear[GearSlot.Head]);
        Check(bare.Game.Count($"SetGear {You} {GearSlot.Head}") == 1, "no hat in a scene, over one shown just now: taken off");
    }

    private static void ApplyGuard()
    {
        var rig = new Rig();
        foreach (var index in new[] { 0, 199, 200, 440 })
            Check(rig.Charas.Apply(index, FileOf(LookFields.Gear), NpcParts.All).Problem != null, $"object {index} refused");
        Check(rig.Charas.Apply(202, FileOf(LookFields.Gear), NpcParts.All).Problem != null, "an untracked index refused");
        rig.Game.InGPose = false;
        Check(rig.Charas.Apply(You, FileOf(LookFields.Gear), NpcParts.All).Problem != null, "out of GPose refused");
        Check(rig.Game.Calls.Count == 0 && rig.Held.Written.Count == 0, "no call");
    }

    private static void ApplyGlasses()
    {
        var rig = new Rig(AppearanceScenarios.Look() with { Glasses = [7, 4] });
        rig.Charas.Apply(You, FileOf(LookFields.Gear), NpcParts.All);
        Check(rig.Game.Count($"SetGlasses {You} 0") == 0 && rig.Game.Actors[You].Data.Glasses.SequenceEqual(new ushort[] { 7, 4 }), "a file without glasses: none set");
        var off = new CharaFile(Other() with { Glasses = [0, 0] }, LookFields.ModelId | LookBits.GlassesSlot(0), new Dictionary<HeldField, Vector4>());
        rig.Charas.Apply(You, off, NpcParts.All);
        Check(rig.Game.Count($"SetGlasses {You} 0") == 1 && rig.Game.Count($"SetGlasses {You} 1") == 0 && rig.Game.Actors[You].Data.Glasses.SequenceEqual(new ushort[] { 0, 4 }),
            "glasses 0: the first taken off, the second kept");
    }

    private static void ColoursDroppedWhenActorChanges()
    {
        var rig = new Rig();
        rig.Charas.Apply(You, FileOf(LookFields.Customize, new() { [HeldField.LipColor] = Lips }), NpcParts.Face);
        rig.Game.Add(You, 0x30000);
        rig.Charas.Step();
        Check(rig.Charas.Pending.Count == 0 && rig.Held.Written.Count == 0, "another actor at the index: the colours dropped, unwritten");
        Check(rig.Charas.Last?.Problem?.Contains("changed or was gone") == true && rig.Warnings.Count == 1, "said why, once");
    }

    private static void SpawnApplied()
    {
        var rig = new Rig();
        rig.Game.Add(Spawned, SpawnAddress);
        rig.Settled = false;
        var file = FileOf(LookFields.Gear | LookFields.Customize, new() { [HeldField.LipColor] = Lips });
        Check(rig.Charas.Queue(new LookActor(Spawned, SpawnAddress), file, NpcParts.Gear) == null && rig.Charas.Waiting(Spawned), "queued for the spawn");
        rig.Frames(3);
        Check(rig.Game.Calls.Count == 0 && rig.Charas.Pending.Single().Wait == CharaWait.Spawn, "not settled: it waits, no call");
        rig.Settled = true;
        rig.Frame();
        Check(rig.Charas.Last is { Problem: null, Outcome.Redrawing: true } last && last.Outcome!.Changed == Slots(0, 4), "settled: the gear goes on by a redraw");
        Check(rig.Looks.Overrides.Find(Spawned) is { } entry && entry.Fields == Slots(0, 4), "the override table holds exactly the gear taken, for a later redraw");
        Check(rig.Charas.Pending.Count == 0 && rig.Held.Written.Count == 0, "gear only: no colours taken");
        rig.Frames();
        var drawn = rig.Game.Actors[Spawned].Drawn;
        Check(drawn.Gear.Take(5).SequenceEqual(Other().Gear.Take(5)) && drawn.Gear[5] == AppearanceScenarios.Look().Gear[5] && drawn.Customize[ActorLook.Face] == 1,
            "drawn: the file's gear, its own accessories and face");
        Check(rig.Notes.Count == 0, "a file spawn whose look went on: no note");

        // The forced redraw sends the colours to a Colours wait: a refusal there, or a wait that runs out, is a note on the spawn too.
        var refusedColour = new Rig();
        refusedColour.Game.Add(Spawned, SpawnAddress);
        refusedColour.Charas.Queue(new LookActor(Spawned, SpawnAddress), FileOf(LookFields.Customize, new() { [HeldField.LipColor] = new Vector4(float.NaN) }), NpcParts.Face);
        refusedColour.Frame();
        Check(refusedColour.Charas.Pending.SingleOrDefault()?.Wait == CharaWait.Colours, "a file spawn with colours: they wait for the redraw");
        refusedColour.Frames();
        Check(refusedColour.Charas.Pending.Count == 0 && refusedColour.Notes.Count == 1 &&
              refusedColour.Notes[0].StartsWith($"{Spawned}: The look was applied, but not its colours: ", StringComparison.Ordinal),
            $"a file spawn whose colours are refused: the spawn's note says so ({string.Join(" / ", refusedColour.Notes)})");
        var unreadColour = new Rig();
        unreadColour.Game.Add(Spawned, SpawnAddress);
        unreadColour.Held.ShaderReadable = false;
        unreadColour.Charas.Queue(new LookActor(Spawned, SpawnAddress), FileOf(LookFields.Customize, new() { [HeldField.LipColor] = Lips }), NpcParts.Face);
        unreadColour.Frames(CharaApplies.MaxWaitFrames + 10);
        Check(unreadColour.Charas.Pending.Count == 0 && unreadColour.Notes.Count == 1 && unreadColour.Notes[0].Contains("colours weren't applied", StringComparison.Ordinal),
            $"a file spawn whose colours never read: the spawn's note says so ({string.Join(" / ", unreadColour.Notes)})");

        var inPlace = new Rig();
        inPlace.Charas.Apply(You, file, NpcParts.Gear);
        Check(inPlace.Looks.Overrides.Find(You)?.Fields == Slots(0, 4) && inPlace.Game.Count("DisableDraw 201") == 0,
            "the same apply without the forced redraw goes in place and holds the same parts");
    }

    /// <summary>
    /// The 2026-12-05 round's failure 2: a spawn from a file drew the Glamourer state copied onto it at the next redraw. Once the file's redraw
    /// is under way (DrawData written, the spawn disabled) the setter asks for the copied state's drop, before the enable; a plain apply that
    /// redraws asks too (whether the actor is our spawn with a look of ours is <c>ActorSpawns.DropLook</c>'s), a refused file doesn't, and a drop
    /// that fails is said. An apply that would go in place redraws a spawn still carrying the copied state, so it is dropped once, before the
    /// enable, with the whole drawn look in DrawData (the recheck of ba99eae, check 3); once dropped, or on another actor, it goes in place again
    /// and asks for no drop.
    /// </summary>
    private static void SpawnDropsCopiedLook()
    {
        var rig = new Rig();
        rig.Game.Add(Spawned, SpawnAddress);
        rig.Charas.Queue(new LookActor(Spawned, SpawnAddress), FileOf(LookFields.Customize), NpcParts.Face);
        rig.Frame();
        var calls = rig.Game.Calls;
        var drop = calls.IndexOf($"DropLook {Spawned} {SpawnAddress:X}");
        Check(drop >= 0 && calls.Count(call => call.StartsWith("DropLook")) == 1 && calls.IndexOf($"WriteData {Spawned}") < drop
            && calls.IndexOf($"DisableDraw {Spawned}") < drop && !calls.Contains($"EnableDraw {Spawned}"),
            $"the file's redraw under way: the copied state dropped, before the enable ({string.Join(", ", calls)})");
        rig.Frames();
        Check(calls.IndexOf($"EnableDraw {Spawned}") > drop && rig.Game.Actors[Spawned].Drawn.Customize[ActorLook.Face] == 3 && rig.Warnings.Count == 0,
            "then enabled with the file's face, nothing to warn of");

        var refused = new Rig();
        refused.Game.Add(Spawned, SpawnAddress);
        refused.Game.Files = [];
        refused.Charas.Queue(new LookActor(Spawned, SpawnAddress), FileOf(LookFields.Customize), NpcParts.Face);
        refused.Frame();
        Check(refused.Charas.Last?.Problem is { } why && !refused.Game.Calls.Any(call => call.StartsWith("DropLook")) &&
              refused.Notes.SequenceEqual([$"{Spawned}: Its .chara file wasn't applied: {why}"]),
            $"a refused file: the spawn keeps its copied state, and its note says the file wasn't applied ({string.Join(" / ", refused.Notes)})");
        Check(rig.Notes.Count == 0, "a file that went on leaves no note");

        var npc = new Rig();
        npc.Game.Add(Spawned, SpawnAddress);
        npc.Game.Files = [];
        npc.Charas.Queue(new LookActor(Spawned, SpawnAddress), FileOf(LookFields.Customize), NpcParts.Face, CharaApplies.NpcWhat);
        npc.Frame();
        Check(npc.Notes.Count == 1 && npc.Notes[0].StartsWith($"{Spawned}: The NPC's look wasn't applied: ", StringComparison.Ordinal),
            $"a refused NPC look: its note names the NPC's look, not a .chara file ({string.Join(" / ", npc.Notes)})");

        var plain = new Rig { Looked = true };
        plain.Game.Add(Spawned, SpawnAddress);
        plain.Charas.Apply(Spawned, FileOf(LookFields.Customize), NpcParts.Face);
        plain.Frames();
        var plainCalls = plain.Game.Calls;
        Check(plainCalls.Count(call => call.StartsWith("DropLook")) == 1 && plainCalls.IndexOf($"DisableDraw {Spawned}") < plainCalls.IndexOf($"DropLook {Spawned} {SpawnAddress:X}")
            && plainCalls.IndexOf($"DropLook {Spawned} {SpawnAddress:X}") < plainCalls.IndexOf($"EnableDraw {Spawned}"),
            "chara_apply by a redraw: the drop asked for once, between the disable and the enable");
        plain.Charas.Apply(Spawned, FileOf(LookFields.Gear), NpcParts.Gear);
        Check(plain.Game.Count($"SetGear {Spawned} 0") == 1 && plainCalls.Count(call => call.StartsWith("DropLook")) == 1,
            "chara_apply in place after the drop: in place, no drop");

        var looked = new Rig { Looked = true };
        looked.Game.Add(Spawned, SpawnAddress);
        // The copied look as Glamourer draws it: gear 900 on the draw object over DrawData's own.
        looked.Game.Actors[Spawned].DrawnGear = [.. Enumerable.Range(0, ActorLook.GearSlots).Select(slot => new LookGear((ushort)(900 + slot), 1, 0, 0))];
        var (unchanged, _) = looked.Charas.Apply(Spawned, new CharaFile(looked.Game.Actors[Spawned].Drawn, LookFields.Gear | LookFields.ModelId, new Dictionary<HeldField, Vector4>()), NpcParts.Gear);
        Check(unchanged?.Path == "nothing changed" && looked.Game.Calls.Count == 0 && looked.Looked, "chara_apply that changes nothing on the spawn: no drop");
        var (redrawn, _) = looked.Charas.Apply(Spawned, FileOf(LookFields.Gear), NpcParts.Gear);
        var lookedCalls = looked.Game.Calls;
        var lookedDrop = lookedCalls.IndexOf($"DropLook {Spawned} {SpawnAddress:X}");
        Check(redrawn is { Redrawing: true, Path: "redraw (drops the copied Glamourer look)" } && lookedCalls.Count(call => call.StartsWith("DropLook")) == 1
            && lookedCalls.IndexOf($"WriteData {Spawned}") < lookedDrop && lookedCalls.IndexOf($"DisableDraw {Spawned}") < lookedDrop
            && !lookedCalls.Contains($"EnableDraw {Spawned}") && looked.Game.Count($"SetGear {Spawned} 0") == 0,
            $"chara_apply in place on a spawn with its copied look: a redraw, the look dropped before the enable ({string.Join(", ", lookedCalls)})");
        looked.Frames();
        var data = looked.Game.Actors[Spawned].Data;
        Check(lookedCalls.IndexOf($"EnableDraw {Spawned}") > lookedDrop && data.Gear.Take(5).SequenceEqual(Other().Gear.Take(5)) && data.Gear[5].Id == 905
            && looked.Game.Actors[Spawned].Drawn.Gear.SequenceEqual(data.Gear),
            "then drawn from DrawData: the file's gear and the copied accessories, for a later redraw too");
        looked.Charas.Apply(Spawned, new CharaFile(AppearanceScenarios.Look(), LookFields.Gear | LookFields.ModelId, new Dictionary<HeldField, Vector4>()), NpcParts.Gear);
        looked.Charas.Apply(You, FileOf(LookFields.Gear), NpcParts.Gear);
        Check(lookedCalls.Count(call => call.StartsWith("DropLook")) == 1 && looked.Game.Count($"DisableDraw {Spawned}") == 1 && looked.Game.Count($"SetGear {Spawned} 0") == 1
            && looked.Game.Count($"SetGear {You} 0") == 1 && looked.Game.Count($"DisableDraw {You}") == 0,
            "a second apply on the spawn and one on 201: in place, no drop");

        var stuck = new Rig { DropAnswer = "Glamourer couldn't drop it." };
        stuck.Game.Add(Spawned, SpawnAddress);
        stuck.Charas.Queue(new LookActor(Spawned, SpawnAddress), FileOf(LookFields.Customize), NpcParts.Face);
        stuck.Frame();
        Check(stuck.Warnings.SequenceEqual([$"Actor {Spawned}: Glamourer couldn't drop it."]) && stuck.Charas.Last?.Problem == null,
            "a drop that fails is warned of; the file still went on");
    }

    private static void SpawnWaitsForRedraw()
    {
        var rig = new Rig();
        rig.Game.Add(Spawned, SpawnAddress);
        rig.Looks.Set(Spawned, rig.Game.Actors[Spawned].Drawn, LookFields.None, true);
        rig.Charas.Queue(new LookActor(Spawned, SpawnAddress), FileOf(LookFields.Gear), NpcParts.Gear);
        rig.Charas.Step();
        Check(rig.Charas.Pending.Count == 1 && rig.Charas.Last == null, "a redraw under way: it waits");
        rig.Frames();
        Check(rig.Charas.Pending.Count == 0 && rig.Charas.Last is { Problem: null, Outcome: not null }, "then it goes on");
        var moved = new Rig();
        moved.Game.Add(Spawned, SpawnAddress);
        moved.Charas.Queue(new LookActor(Spawned, 0x70000), FileOf(LookFields.Gear), NpcParts.Gear);
        moved.Frames(3);
        Check(moved.Charas.Pending.Count == 1 && moved.Game.Calls.Count == 0, "another actor at the spawn's index: not applied to it");
    }

    private static void SpawnGone()
    {
        var rig = new Rig();
        rig.Game.Add(Spawned, SpawnAddress);
        rig.Charas.Queue(new LookActor(Spawned, SpawnAddress), FileOf(LookFields.Gear), NpcParts.Gear);
        rig.Settled = null;
        rig.Charas.Step();
        Check(rig.Charas.Pending.Count == 0 && rig.Game.Calls.Count == 0, "no longer our spawn: dropped, no call");
        Check(rig.Charas.Last?.Problem == "The actor was gone before its .chara file was applied." && rig.Warnings.Count == 1, "said why");

        var npc = new Rig();
        npc.Game.Add(Spawned, SpawnAddress);
        npc.Charas.Queue(new LookActor(Spawned, SpawnAddress), FileOf(LookFields.Gear), NpcParts.Gear, CharaApplies.NpcWhat);
        npc.Settled = null;
        npc.Charas.Step();
        Check(npc.Charas.Last?.Problem == "The actor was gone before the NPC's look was applied.", "an NPC spawn gone: said as the NPC's look");
    }

    private static void SpawnTimesOut()
    {
        var rig = new Rig();
        rig.Game.Add(Spawned, SpawnAddress);
        rig.Settled = false;
        rig.Charas.Queue(new LookActor(Spawned, SpawnAddress), FileOf(LookFields.Gear), NpcParts.Gear);
        for (var frame = 0; frame < CharaApplies.MaxWaitFrames; frame++)
            rig.Charas.Step();
        Check(rig.Charas.Pending.Count == 1 && rig.Warnings.Count == 0, $"{CharaApplies.MaxWaitFrames} frames: still waiting");
        rig.Charas.Step();
        Check(rig.Charas.Pending.Count == 0 && rig.Charas.Last?.Problem?.Contains("wasn't ready within") == true && rig.Warnings.Count == 1 && rig.Game.Calls.Count == 0,
            "one more: dropped, said why, no call");
        Check(rig.Notes.SequenceEqual([$"{Spawned}: The actor wasn't ready within {CharaApplies.MaxWaitFrames} frames, so its .chara file wasn't applied."]),
            $"the spawn's note says its file wasn't applied ({string.Join(" / ", rig.Notes)})");

        var npc = new Rig();
        npc.Game.Add(Spawned, SpawnAddress);
        npc.Settled = false;
        npc.Charas.Queue(new LookActor(Spawned, SpawnAddress), FileOf(LookFields.Gear), NpcParts.Gear, CharaApplies.NpcWhat);
        for (var frame = 0; frame <= CharaApplies.MaxWaitFrames; frame++)
            npc.Charas.Step();
        Check(npc.Notes.SequenceEqual([$"{Spawned}: The actor wasn't ready within {CharaApplies.MaxWaitFrames} frames, so the NPC's look wasn't applied."]),
            $"an NPC spawn's note names the NPC's look ({string.Join(" / ", npc.Notes)})");
    }

    private static void QueueRules()
    {
        var rig = new Rig();
        Check(rig.Charas.Queue(new LookActor(199, SpawnAddress), FileOf(LookFields.Gear), NpcParts.Gear) != null && rig.Charas.Pending.Count == 0, "object 199 refused");
        var first = FileOf(LookFields.Gear);
        var second = FileOf(LookFields.Weapons);
        rig.Charas.Queue(new LookActor(Spawned, SpawnAddress), first, NpcParts.Gear);
        rig.Charas.Queue(new LookActor(Spawned, SpawnAddress), second, NpcParts.Weapons);
        Check(rig.Charas.Pending.Count == 1 && rig.Charas.Pending[0].File == second && rig.Charas.Pending[0].Parts == NpcParts.Weapons, "a second file for the index replaces the first");
        rig.Charas.Queue(new LookActor(Spawned + 1, SpawnAddress + 0x1000), first, NpcParts.Gear);
        rig.Charas.ActorGone(Spawned);
        Check(rig.Charas.Pending.Count == 1 && !rig.Charas.Waiting(Spawned) && rig.Charas.Waiting(Spawned + 1), "an actor going forgets only its own");
        Check(rig.Charas.Clear() == 1 && rig.Charas.Pending.Count == 0, "an exit forgets the rest");
    }

    /// <summary>
    /// An NPC spawned as its own actor (the Actors + menu's NPC pickers, npc_spawn): its look queued as a file of every part
    /// (<see cref="NpcApply.File"/>) goes on once the spawn has settled, by the forced redraw a file spawn takes. A monster gives its model id
    /// alone, held in the override table for a later redraw, the spawn's own customize kept; a human NPC its customize, gear and weapons; a
    /// mount its model and its gear, every other slot emptied.
    /// </summary>
    private static void SpawnFromNpc()
    {
        var rig = new Rig();
        rig.Game.Add(Spawned, SpawnAddress);
        var before = rig.Game.Actors[Spawned].Drawn;
        rig.Settled = false;
        Check(rig.Charas.Queue(new LookActor(Spawned, SpawnAddress), NpcApply.File(new NpcLook(900, null, null, null)), NpcParts.All) == null, "a monster queued for the spawn");
        rig.Frames(3);
        Check(rig.Game.Calls.Count == 0, "not settled: no call");
        rig.Settled = true;
        rig.Frame();
        Check(rig.Charas.Last is { Problem: null, Outcome: { Redrawing: true, Changed: LookFields.ModelId } }, "settled: the model id alone, by a redraw");
        Check(rig.Looks.Overrides.Find(Spawned) is { Fields: LookFields.ModelId } entry && entry.Values.ModelId == 900, "the override replays model 900");
        rig.Frames();
        Check(rig.Game.Actors[Spawned].Drawn.ModelId == 900 && rig.Game.Actors[Spawned].Drawn.Customize.SequenceEqual(before.Customize) && rig.Warnings.Count == 0,
            "drawn as the monster, the spawn's customize kept, nothing to warn of");

        var human = new Rig();
        human.Game.Add(Spawned, SpawnAddress);
        var other = Other();
        human.Charas.Queue(new LookActor(Spawned, SpawnAddress), NpcApply.File(new NpcLook(0, other.Customize, other.Gear, other.Weapons)), NpcParts.All);
        human.Frames();
        var drawn = human.Game.Actors[Spawned].Drawn;
        Check(human.Charas.Last is { Problem: null, Outcome: not null } && drawn.Customize.SequenceEqual(other.Customize) && drawn.Gear.SequenceEqual(other.Gear)
              && drawn.Weapons.SequenceEqual(other.Weapons), "a human NPC: its customize, gear and weapons");
        Check(drawn.Glasses.SequenceEqual(before.Glasses) && drawn.Alpha == before.Alpha, "the spawn's glasses and transparency kept");

        var mount = new Rig();
        mount.Game.Add(Spawned, SpawnAddress);
        var mounted = mount.Game.Actors[Spawned].Drawn;
        var chocobo = NpcCatalog.Model(new ModelNpcRow(NpcKind.Mount, 1, 1, "company chocobo", 0, 0, 65536, 65536, 65537))!.Look;
        mount.Charas.Queue(new LookActor(Spawned, SpawnAddress), NpcApply.File(chocobo), NpcParts.All);
        mount.Frames();
        var ridden = mount.Game.Actors[Spawned].Drawn;
        Check(mount.Charas.Last is { Problem: null, Outcome.Redrawing: true } && ridden.ModelId == 1 && ridden.Gear.SequenceEqual(chocobo.Gear!),
            "a mount: its model and its gear, by a redraw");
        Check(ridden.Gear[GearSlot.Hands] == default && ridden.Gear.Skip(GearSlot.Ears).All(gear => gear == default) && mounted.Gear[GearSlot.Hands] != default,
            "the spawn's hands and accessories emptied, not kept on the mount");
        Check(ridden.Customize.SequenceEqual(mounted.Customize) && ridden.Weapons.SequenceEqual(mounted.Weapons), "the spawn's customize and weapons kept");
        Check(mount.Looks.Overrides.Find(Spawned) is { } held && (held.Fields & LookFields.ModelId) != 0 && held.Values.Gear.SequenceEqual(chocobo.Gear!),
            "the override replays the model with the mount's gear");
    }

    /// <summary>
    /// A model-id spawn kept in a scene: its drawn look exported (a non-human draws DrawData, the model id with the customize it was cloned
    /// with) reads back with the model id, which a scene load's apply of every part asks for and puts on a fresh clone.
    /// </summary>
    private static void ModelIdRoundTrip()
    {
        var drawn = AppearanceScenarios.Look() with { ModelId = 900 };
        var text = CharaFiles.Write(CharaFiles.From(drawn, new Dictionary<HeldField, Vector4>(), "Ifrit"));
        var read = CharaFiles.Read(Encoding.UTF8.GetBytes(text), out var problem);
        Check(problem == null && read is { Nickname: "Ifrit" } && read.Look.ModelId == 900 && (CharaApply.Mask(NpcParts.All, read) & LookFields.ModelId) != 0,
            "the file keeps model 900, and an apply of every part asks for it");
        var rig = new Rig();
        rig.Game.Add(Spawned, SpawnAddress);
        var (outcome, why) = rig.Charas.Apply(Spawned, read!, NpcParts.All, true);
        rig.Frames();
        Check(why == null && outcome is { Redrawing: true } && rig.Game.Actors[Spawned].Drawn.ModelId == 900, "a scene load's apply on a fresh clone draws model 900");
    }
}
