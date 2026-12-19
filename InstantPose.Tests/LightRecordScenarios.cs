using System.Numerics;
using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The light record (<see cref="LightRecords"/>) and the light presets' store (<see cref="LightPresetStore"/>): every field of a light, the flags,
/// falloff type, skew and turn included, round-trips through JSON to the same bits for each shape; the anchor maths moves the position by the
/// anchor and nothing else; a record that isn't whole, or holds what a light can't take (shapes 5 and 6, unnamed flag bits, a falloff type
/// past cubic, a non-finite number, a zero turn), is refused with why, and the store refuses to keep one; a preset saved at one actor and loaded
/// into another session's light list at another actor lands at the same place relative to it, with every other field as saved, off when saved
/// off; the store writes atomically, replaces and renames by name, backs a bad file up to the first free .bak, and its unsaved copy (the
/// Bridge's) never touches the file.
/// </summary>
internal static class LightRecordScenarios
{
    public static void Run()
    {
        Scenarios.Run(RoundTrip);
        Scenarios.Run(EachShape);
        Scenarios.Run(AnchorMaths);
        Scenarios.Run(Refusals);
        Scenarios.Run(SaveRefusesWhatReadRefuses);
        Scenarios.Run(PresetAtAnotherActor);
        Scenarios.Run(Store);
        Scenarios.Run(StoreOverlayNeverWrites);
        Scenarios.Run(StoreBadRead);
    }

    // Floats JSON must write to the last bit: a third, a tenth, the largest, the smallest subnormal, negative zero, a tiny negative.
    private const float Third = 1f / 3, Tenth = 0.1f, Large = float.MaxValue, Tiny = float.Epsilon, Small = -1.17549435E-38f;

    private static readonly Quaternion Turn = Quaternion.Normalize(new Quaternion(Third, -Tenth, 0.7f, 0.6f));

    private static readonly LightValues Awkward = new(LightValues.KnownFlags, (uint)LightShapeId.FlatLight, new Vector3(Third, Large, Tiny), Small, -0f, 17.000002f, 2,
        new Vector2(-Third, 1.5707963f), Tenth, 179.99998f, 0.5f, 999.99994f, 110f, new Vector3(-12345.678f, Third, -0f), Turn) { Scale = new Vector2(Third, 1.6f) };

    private static readonly LightRecord KeyLight = new("Key light", Awkward, false, CameraAnchor.Target);

    private static bool Bits(float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);

    private static bool Bits(Vector3 a, Vector3 b) => Bits(a.X, b.X) && Bits(a.Y, b.Y) && Bits(a.Z, b.Z);

    private static bool Bits(Vector2 a, Vector2 b) => Bits(a.X, b.X) && Bits(a.Y, b.Y);

    private static bool Bits(Quaternion a, Quaternion b) => Bits(a.X, b.X) && Bits(a.Y, b.Y) && Bits(a.Z, b.Z) && Bits(a.W, b.W);

    /// <summary>Every field of the two values equal, each float to the bit (record equality takes 0 and -0 as one).</summary>
    internal static bool SameBits(LightValues a, LightValues b) =>
        a.LightFlags == b.LightFlags && a.LightShape == b.LightShape && Bits(a.Color, b.Color) && Bits(a.Intensity, b.Intensity) &&
        Bits(a.ShadowPlaneNear, b.ShadowPlaneNear) && Bits(a.ShadowPlaneFar, b.ShadowPlaneFar) && a.FalloffType == b.FalloffType &&
        Bits(a.FlatLightSkewAngleDegrees, b.FlatLightSkewAngleDegrees) && Bits(a.FalloffFactor, b.FalloffFactor) && Bits(a.SpotLightAngleDegrees, b.SpotLightAngleDegrees) &&
        Bits(a.AngularFalloffDegrees, b.AngularFalloffDegrees) && Bits(a.Range, b.Range) && Bits(a.CharacterShadowRange, b.CharacterShadowRange) &&
        Bits(a.Position, b.Position) && Bits(a.Rotation, b.Rotation) && Bits(a.Scale, b.Scale);

    private static bool SameBits(LightRecord a, LightRecord b) =>
        a.Name == b.Name && a.Visible == b.Visible && a.Anchor == b.Anchor && a.Fixture == b.Fixture && SameBits(a.Values, b.Values);

    /// <summary>Written to text and read back, as a file holds it.</summary>
    private static LightRecord? Through(LightRecord record, out string? problem) =>
        LightRecords.Read(JsonNode.Parse(LightRecords.Write(record).ToJsonString()), out problem);

    static void RoundTrip()
    {
        var back = Through(KeyLight, out var problem);
        Assertions.Check(problem == null && back == KeyLight, $"record: a light with every field set reads back equal ({problem})");
        Assertions.Check(back != null && SameBits(KeyLight, back) && Bits(back.Values.ShadowPlaneNear, -0f) && Bits(back.Values.Position.Z, -0f),
            "record: every float to the bit: a third, a tenth, the largest, the smallest subnormal, negative zero; the flags, falloff type, skew and turn kept");
        Assertions.Check(back != null && LightRecords.Write(back).ToJsonString() == LightRecords.Write(KeyLight).ToJsonString(), "record: written again, the same text");
        foreach (var anchor in new[] { CameraAnchor.None, CameraAnchor.You })
            Assertions.Check(Through(KeyLight with { Anchor = anchor, Visible = true }, out _) is { } other && other.Anchor == anchor && other.Visible,
                $"record: anchor {anchor} and on read back as such");
        var json = LightRecords.Write(KeyLight);
        Assertions.Check((int)json["Version"]! == LightRecords.Version && (string?)json["LightShape"] == "FlatLight" && (uint)json["LightFlags"]! == LightValues.KnownFlags &&
                         (uint)json["FalloffType"]! == 2 && json["Rotation"] is JsonArray { Count: 4 } && json["Color"] is JsonArray { Count: 3 } &&
                         json["FlatLightSkewAngleDegrees"] is JsonArray { Count: 2 } && (string?)json["Anchor"] == "Target" && (bool)json["Visible"]! == false,
            "record: Render.Light's names, the shape a word, the flags and falloff type numbers, vectors and the turn arrays");
    }

    static void EachShape()
    {
        foreach (var shape in new[] { LightShapeId.WorldLight, LightShapeId.PointLight, LightShapeId.SpotLight, LightShapeId.FlatLight })
        {
            var record = new LightRecord($"{shape}", LightDefaults.For((uint)shape)!.Value with { Position = new Vector3(1, 2, 3), Rotation = Turn });
            Assertions.Check(Through(record, out var problem) is { } back && SameBits(record, back), $"record: a {shape} with its new values round-trips ({problem})");
        }
    }

    static void AnchorMaths()
    {
        var from = new Vector3(100, 20, -300.25f);
        var to = new Vector3(-40.5f, 3, 77);
        var values = Awkward with { Position = new Vector3(102, 21.5f, -298), Color = Vector3.One };
        var record = LightRecords.From("A", values, true, CameraAnchor.Target, from);
        Assertions.Check(Vector3.Distance(record.Values.Position, new Vector3(2, 1.5f, 2.25f)) < 1e-4f && record.Values with { Position = values.Position } == values,
            "anchor: the position is kept relative to the anchor, every other field (the turn too) as it is");
        var placed = LightRecords.Place(record, to);
        Assertions.Check(placed is { } there && Vector3.Distance(there.Position, values.Position - from + to) < 1e-4f && there.Rotation == values.Rotation &&
                         there with { Position = values.Position } == values,
            "anchor: placed by another anchor, the position moves with it; the turn stays the world's");
        Assertions.Check(LightRecords.Place(record, from) is { } same && Vector3.Distance(same.Position, values.Position) < 1e-4f, "anchor: placed by the same anchor, the position comes back");
        Assertions.Check(LightRecords.Place(record, null) == null, "anchor: a record with an anchor needs one to be placed");
        var world = LightRecords.From("W", values, true, CameraAnchor.None, from);
        Assertions.Check(world.Values == values && LightRecords.Place(world, null) == values && LightRecords.Place(world, to) == values,
            "anchor: with no anchor the position is the world's, exact, whatever spot is given");
    }

    static void Refusals()
    {
        string? Problem(Action<JsonObject> spoil)
        {
            var json = LightRecords.Write(KeyLight);
            spoil(json);
            return LightRecords.Read(JsonNode.Parse(json.ToJsonString()), out var problem) == null ? problem : null;
        }
        Assertions.Check(Problem(json => json["Version"] = 2)?.Contains("newer") == true && Problem(json => json["Version"] = 0) != null, "refused: a newer version, or version 0");
        Assertions.Check(Problem(json => json["Name"] = "  ") != null && Problem(json => json.Remove("Name")) != null, "refused: an empty or missing name");
        Assertions.Check(Problem(json => json["Anchor"] = "Moon") != null && Problem(json => json["Anchor"] = "7") != null, "refused: an unknown anchor");
        Assertions.Check(Problem(json => json["LightShape"] = "Line")?.Contains("aren't supported yet") == true && Problem(json => json["LightShape"] = "Specular")?.Contains("aren't supported yet") == true,
            "refused: Line and Specular, as the game layer refuses them (open check 12)");
        Assertions.Check(Problem(json => json["LightShape"] = "Moon") != null && Problem(json => json["LightShape"] = "3") != null && Problem(json => json["LightShape"] = 3) != null &&
                         Problem(json => json["LightShape"] = "pointlight") != null,
            "refused: a shape that isn't one of the four words, exact");
        Assertions.Check(Problem(json => json.Remove("Range")) != null && Problem(json => json.Remove("Rotation")) != null && Problem(json => json.Remove("Visible")) != null &&
                         Problem(json => json.Remove("LightFlags")) != null,
            "refused: a missing number, turn, switch or flags");
        Assertions.Check(Problem(json => json["Intensity"] = "NaN") != null && Problem(json => json["Range"] = JsonNode.Parse("1e39")) != null &&
                         Problem(json => json["Color"] = new JsonArray(1, JsonNode.Parse("-1e39"), 1)) != null,
            "refused: a number that isn't one, or isn't finite");
        Assertions.Check(Problem(json => json["Color"] = new JsonArray(1, 2)) != null && Problem(json => json["Rotation"] = new JsonArray(0, 0, 0, null)) != null &&
                         Problem(json => json["FlatLightSkewAngleDegrees"] = 0.5f) != null,
            "refused: a vector of the wrong length, holding a null, or a lone number");
        Assertions.Check(Problem(json => json["Rotation"] = new JsonArray(0, 0, 0, 0))?.Contains("rotation") == true, "refused: a zero turn");
        Assertions.Check(Problem(json => json["LightFlags"] = 64)?.Contains("light flags") == true && Problem(json => json["LightFlags"] = 65) != null &&
                         Problem(json => json["LightFlags"] = -1) != null && Problem(json => json["LightFlags"] = 1.5) != null,
            "refused: a flag bit ClientStructs doesn't name, a negative or a fraction");
        Assertions.Check(Problem(json => json["FalloffType"] = 3)?.Contains("Falloff type") == true, "refused: a falloff type past cubic");
        Assertions.Check(LightRecords.Read(new JsonArray(), out var array) == null && array != null && LightRecords.Read(null, out _) == null, "refused: something that isn't an object");
        Assertions.Check(Problem(_ => { }) == null, "refused: nothing, when nothing is spoilt");
        var repeated = LightRecords.Write(KeyLight).ToJsonString().Replace("\"Range\":", "\"Range\":1,\"Range\":");
        Assertions.Check(LightRecords.Read(JsonNode.Parse(repeated), out var twice) == null && twice != null, "refused: a key given twice, said rather than thrown");
    }

    static void SaveRefusesWhatReadRefuses()
    {
        var store = new LightPresetStore(null);
        Assertions.Check(store.Save(KeyLight with { Values = Awkward with { Intensity = float.NaN } }) == "Enter valid numbers." &&
                         store.Save(KeyLight with { Values = Awkward with { LightFlags = 128 } }) != null &&
                         store.Save(KeyLight with { Values = Awkward with { LightShape = (uint)LightShapeId.Line } }) != null &&
                         store.Save(KeyLight with { Values = Awkward with { Rotation = default } }) != null && store.Presets.Count == 0,
            "store: values from the game a read would refuse (NaN, an unnamed flag, shape 5, a zero turn) aren't kept, so the file never holds one it can't read");
        Assertions.Check(LightRecords.Problem(KeyLight) == null && LightRecords.Problem(KeyLight with { Name = " " }) != null, "store: a sound record passes, a nameless one doesn't");
    }

    /// <summary>A game that makes lights at addresses, keeping the values written, and turns them on and off.</summary>
    private sealed class FakeGame : ILightGame
    {
        public readonly Dictionary<nint, LightValues> Live = [];
        public readonly HashSet<nint> Hidden = [];
        private nint next = 0x1000;

        public bool InGPose { get; set; } = true;

        public bool Unloading => false;

        public FreePose? CameraPose => new FreePose(Vector3.Zero, 0, 0);

        public (nint Address, string? Problem) Create(LightValues values, LightFields fields)
        {
            next += 0x100;
            Live[next] = default(LightValues).With(values, fields);
            return (next, null);
        }

        public bool Alive(nint address) => Live.ContainsKey(address);

        public LightRead? Read(nint address) => Live.TryGetValue(address, out var values) ? new LightRead(values, 0, !Hidden.Contains(address)) : null;

        public bool Write(nint address, LightValues values, LightFields fields)
        {
            Live[address] = Live[address].With(values, fields);
            return true;
        }

        public bool SetVisible(nint address, bool visible)
        {
            if (visible)
                Hidden.Remove(address);
            else
                Hidden.Add(address);
            return true;
        }

        public void Destroy(nint address) => Live.Remove(address);

        public nint CameraSlot(int index) => 0;

        public string? CameraLightOff(int index, CameraLightMethod method) => null;

        public WorldWalk WalkWorld() => WorldWalk.Empty;

        public bool SetWorldVisible(nint address, bool visible) => false;

        public bool FileExists(string path) => false;

        public string? TextureUnavailable => null;

        public string? SetTexture(nint address, string path) => "No textures here.";

        public bool ClearTexture(nint address) => Alive(address);

        public LightTextureRead? ReadTexture(nint address) => null;
    }

    static void PresetAtAnotherActor()
    {
        // One session: a spot light made, set to awkward values, off, saved relative to Alice.
        var game = new FakeGame();
        var lights = new LightList(game);
        var made = lights.Add((uint)LightShapeId.SpotLight).Light!;
        var values = Awkward with { LightShape = (uint)LightShapeId.SpotLight, Position = new Vector3(103, 21.75f, -301) };
        lights.Set(made.Id, values, LightFields.All);
        lights.SetVisible(made.Id, false);
        var alice = new Vector3(100, 20, -300);
        var read = lights.Read(made.Id)!.Value;
        var record = LightRecords.From("Rim", read.Values, !lights.Find(made.Id)!.Hidden, CameraAnchor.You, alice);
        var store = new LightPresetStore(null);
        Assertions.Check(store.Save(record) == null, "preset: the light's record saved");

        // Another session: read back from text, loaded at Bob.
        var other = new FakeGame();
        var otherLights = new LightList(other);
        var saved = LightRecords.Read(JsonNode.Parse(LightRecords.Write(store.Find("rim")!).ToJsonString()), out _)!;
        var bob = new Vector3(-50.5f, 0, 20);
        Assertions.Check(LightRecords.Place(saved, null) == null, "preset: with no anchor now it isn't placed");
        var (loaded, problem) = otherLights.Load(LightRecords.Place(saved, bob)!.Value, saved.Visible);
        var now = loaded is { } light ? otherLights.Read(light.Id) : null;
        Assertions.Check(problem == null && now is { } placed && Vector3.Distance(placed.Values.Position - bob, values.Position - alice) < 1e-4f,
            "preset: loaded at another actor, the light is at the same place relative to it");
        Assertions.Check(now is { } kept && kept.Values with { Position = values.Position } == values && kept.Values.Rotation == values.Rotation,
            "preset: every other field (flags, falloff type, skew, the turn as the world's) as saved");
        Assertions.Check(loaded is { Hidden: true } && now is { Visible: false }, "preset: saved off, it loads off");
        Assertions.Check(loaded is { Label: "Light 1" }, "preset: without a label it is the next \"Light N\"");
        var (labelled, _) = otherLights.Load(LightRecords.Place(saved, bob)!.Value, true, "Key");
        var (blank, _) = otherLights.Load(LightRecords.Place(saved, bob)!.Value, true, "");
        Assertions.Check(labelled is { Label: "Key" } && blank is { Label: "Light 3" } && otherLights.Count == 3,
            "scene: a light loaded with its saved label keeps it; an empty one gives \"Light N\"");
        otherLights.Delete(labelled!.Id);
        otherLights.Delete(blank!.Id);
        other.InGPose = false;
        Assertions.Check(otherLights.Load(values, true) == (null, LightList.NotInGPose), "preset: outside GPose nothing is made");
        other.InGPose = true;
        Assertions.Check(otherLights.Load(values with { LightFlags = 64 }, true).Light == null && otherLights.Count == 1, "preset: values a light can't take make nothing");
    }

    private static string TempFolder()
    {
        var temp = Path.Combine(Path.GetTempPath(), "ip-light-presets-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        return temp;
    }

    static void Store()
    {
        var temp = TempFolder();
        try
        {
            var warnings = new List<string>();
            var file = Path.Combine(temp, LightPresetStore.FileName);
            var store = new LightPresetStore(temp, warnings.Add);
            Assertions.Check(store.Presets.Count == 0 && store.Problem == null && !File.Exists(file), "store: a new store is empty and writes nothing");

            var fill = new LightRecord("Fill", LightDefaults.For((uint)LightShapeId.PointLight)!.Value);
            Assertions.Check(store.Save(KeyLight with { Name = "  Key  " }) == null && store.Save(fill) == null, "store: two presets saved");
            var key = KeyLight with { Name = "Key" };
            var reread = new LightPresetStore(temp, warnings.Add);
            Assertions.Check(reread.Presets.Count == 2 && reread.Presets[0] == key && SameBits(reread.Presets[0], key) && reread.Presets[1] == fill && warnings.Count == 0,
                "store: read back by a new store equal to the bit, names trimmed, in the order saved");
            Assertions.Check(Directory.GetFiles(temp).SequenceEqual([file]), "store: written atomically, no temporary file left");

            var brighter = key with { Values = key.Values with { Intensity = 5 } };
            Assertions.Check(store.Save(brighter with { Name = "KEY" }) == null && store.Presets.Count == 2 && store.Presets[0].Values.Intensity == 5 &&
                             store.Presets[0].Name == "KEY" && new LightPresetStore(temp).Presets[0].Values.Intensity == 5,
                "store: saving a name again (case ignored) replaces that preset where it stands");
            Assertions.Check(store.Save(key with { Name = " " }) == LightPresetStore.NoName && store.Save(key with { Name = new string('x', LightPresetStore.MaxName + 1) }) == LightPresetStore.TooLong &&
                             store.Presets.Count == 2,
                "store: an empty or too long name is refused");
            Assertions.Check(store.Rename("key", "fill") == LightPresetStore.Taken && store.Rename("nope", "x") == LightPresetStore.NoPreset &&
                             store.Rename("key", "") == LightPresetStore.NoName,
                "store: rename refuses a taken name, a missing preset and an empty name");
            Assertions.Check(store.Rename("key", " Rim ") == null && store.Find("rim") is { Name: "Rim" } && store.Find("key") == null &&
                             new LightPresetStore(temp).Find("Rim") != null && store.Rename("rim", "RIM") == null && store.Find("rim")!.Name == "RIM",
                "store: rename keeps the preset under its new name, also a change of case of its own name");
            Assertions.Check(store.Delete("fill") == null && store.Delete("fill") == LightPresetStore.NoPreset && store.Presets.Count == 1 &&
                             new LightPresetStore(temp).Presets.Count == 1,
                "store: delete removes it from memory and the file, and again refuses");

            var memory = new LightPresetStore(null);
            Assertions.Check(memory.Save(key) == null && memory.Presets.Count == 1, "store: without a folder presets are kept in memory");
        }
        finally { Directory.Delete(temp, true); }
    }

    static void StoreOverlayNeverWrites()
    {
        var temp = TempFolder();
        try
        {
            var file = Path.Combine(temp, LightPresetStore.FileName);
            var empty = new LightPresetStore(temp);
            Assertions.Check(empty.Save(KeyLight, persist: false) == null && empty.Unsaved && empty.Presets.Count == 1 && !File.Exists(file),
                "overlay: a test's save with no file yet writes none");

            var store = new LightPresetStore(temp);
            store.Save(KeyLight with { Name = "Kept" });
            var bytes = File.ReadAllBytes(file);
            var written = File.GetLastWriteTimeUtc(file);
            Assertions.Check(store.Save(KeyLight with { Name = "Test" }, persist: false) == null && store.Rename("Kept", "Renamed", persist: false) == null &&
                             store.Save(KeyLight with { Name = "Extra" }, persist: false) == null && store.Delete("Extra", persist: false) == null,
                "overlay: a test saves, renames and deletes");
            Assertions.Check(store.Unsaved && store.Presets.Select(preset => preset.Name).SequenceEqual(["Renamed", "Test"]), "overlay: the store shows the test's copy");
            Assertions.Check(File.ReadAllBytes(file).AsSpan().SequenceEqual(bytes) && File.GetLastWriteTimeUtc(file) == written &&
                             Directory.GetFiles(temp).SequenceEqual([file]) && new LightPresetStore(temp).Presets.Select(preset => preset.Name).SequenceEqual(["Kept"]),
                "overlay: the file is untouched, byte for byte, and a new store reads only what was saved");
            store.DropUnsaved();
            Assertions.Check(!store.Unsaved && store.Presets.Select(preset => preset.Name).SequenceEqual(["Kept"]), "overlay: dropped, the saved presets are back");
            store.Save(KeyLight with { Name = "Test" }, persist: false);
            store.Save(KeyLight with { Name = "Second" });
            Assertions.Check(!store.Unsaved && new LightPresetStore(temp).Presets.Select(preset => preset.Name).SequenceEqual(["Kept", "Second"]),
                "overlay: a saved change drops the test's copy and never writes what only that copy had");
        }
        finally { Directory.Delete(temp, true); }
    }

    static void StoreBadRead()
    {
        var temp = TempFolder();
        try
        {
            var warnings = new List<string>();
            var file = Path.Combine(temp, LightPresetStore.FileName);
            var good = LightRecords.Write(KeyLight with { Name = "Good" });
            var bad = LightRecords.Write(KeyLight with { Name = "Bad" });
            bad["LightFlags"] = 64;
            var twin = LightRecords.Write(KeyLight with { Name = "GOOD" });
            File.WriteAllText(file, new JsonObject { ["Version"] = 1, ["Presets"] = new JsonArray(good, bad, twin) }.ToJsonString());
            var original = File.ReadAllText(file);
            var partial = new LightPresetStore(temp, warnings.Add);
            Assertions.Check(partial.Presets.Count == 1 && partial.Presets[0].Name == "Good" && warnings.Count == 1 && File.ReadAllText(file + ".bak") == original &&
                             partial.Problem?.EndsWith($"backed up as {LightPresetStore.FileName}.bak.") == true,
                $"bad read: a preset with an unnamed flag and a repeated name are left out with one warning, the file kept as .bak ({partial.Problem})");

            File.WriteAllText(file, "not json");
            warnings.Clear();
            var broken = new LightPresetStore(temp, warnings.Add);
            Assertions.Check(broken.Presets.Count == 0 && broken.Problem?.EndsWith(".1.bak.") == true && warnings.Count == 1 && File.ReadAllText(file + ".1.bak") == "not json" &&
                             File.ReadAllText(file + ".bak") == original,
                "bad read: a file that isn't JSON loads empty and is kept as .1.bak, the older .bak left as it was");
            Assertions.Check(new LightPresetStore(temp).Problem?.EndsWith(".1.bak.") == true && !File.Exists(file + ".2.bak"), "bad read: the same file read again keeps its one backup");
            File.WriteAllText(file, """{ "Version": 1 }""");
            Assertions.Check(new LightPresetStore(temp).Problem?.EndsWith(".2.bak.") == true, "bad read: a file with no presets list is backed up too");

            File.WriteAllText(file, "locked json");
            LightPresetStore locked;
            string? savedWhileLocked;
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                locked = new LightPresetStore(temp, warnings.Add);
                savedWhileLocked = locked.Save(KeyLight with { Name = "One" });
            }
            Assertions.Check(savedWhileLocked == null && locked.Presets.Count == 1 && locked.Problem?.Contains("backed up") == true && File.ReadAllText(file) == "locked json" &&
                             !File.Exists(file + ".3.bak"),
                $"bad read: a file that couldn't be read or backed up is left alone; the save stays in memory ({locked.Problem})");
            Assertions.Check(locked.Save(KeyLight with { Name = "Two" }) == null && locked.Problem == null && File.ReadAllText(file + ".3.bak") == "locked json" &&
                             new LightPresetStore(temp).Presets.Count == 2,
                "bad read: once the file is free the next save backs it up as .3.bak, then writes both presets");
            File.WriteAllText(file, """{ "Version": 1, "Presets": [], "Presets": [] }""");
            Assertions.Check(new LightPresetStore(temp) is { Presets.Count: 0 } twice && twice.Problem?.EndsWith(".4.bak.") == true,
                "bad read: a file with a key given twice loads empty and is backed up, never thrown");
        }
        finally { Directory.Delete(temp, true); }
    }
}
