using System.Numerics;
using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Tests.Support;
using static InstantPose.Tests.CameraScenarios;

namespace InstantPose.Tests;

/// <summary>
/// The camera record (<see cref="CameraRecords"/>) and the camera presets' store (<see cref="CameraPresetStore"/>): every field of a game and a
/// free camera round-trips through JSON to the same bits, awkward floats included; the anchor maths moves the fixed position and the free pose
/// by the anchor and nothing else; a record that isn't whole is refused with why; a camera saved from one list and loaded into another lands by
/// the new anchor with its orbit target found again; the store writes atomically, replaces and renames by name, backs a bad file up to the
/// first free .bak and never over an older one, and its unsaved copy (the Bridge's) never touches the file.
/// </summary>
internal static class CameraRecordScenarios
{
    public static void Run()
    {
        Scenarios.Run(RoundTripGame);
        Scenarios.Run(RoundTripFree);
        Scenarios.Run(AnchorMaths);
        Scenarios.Run(Refusals);
        Scenarios.Run(WorldOffsetVersion);
        Scenarios.Run(SaveAndLoadThroughList);
        Scenarios.Run(Store);
        Scenarios.Run(StoreOverlayNeverWrites);
        Scenarios.Run(StoreBadRead);
    }

    private const float Tolerance = 1e-4f;

    private static readonly ActorId Alice = new(201, 0xA000);
    private static readonly ActorId Bob = new(202, 0xB000);

    private sealed class FakeHooks : ICameraSwitches
    {
        public void Apply(CameraPlan plan)
        {
        }
    }

    private static (FakeGame Game, CameraControl Control, CameraList List) Fixture()
    {
        var game = new FakeGame();
        var baseline = new CameraBaseline(game);
        baseline.Take();
        var control = new CameraControl(game, baseline, new FakeHooks());
        return (game, control, new CameraList(control));
    }

    // Floats JSON must write to the last bit: a third, a tenth, the largest, the smallest subnormal, negative zero, a tiny negative.
    private const float Third = 1f / 3, Tenth = 0.1f, Large = float.MaxValue, Tiny = float.Epsilon, Small = -1.17549435E-38f;

    private static readonly CameraRecord GameRecord = new(CameraKind.Game, "Over the shoulder",
        new CameraSetup(new Vector3(Third, -Tenth, Tiny), new Vector3(Large, -0f, 12.345678f), true, true, true, true),
        new CameraView(new Vector2(Third, -1.4835f), new Vector2(Small, Tenth), 499.99997f, -0.7f, 3.1415925f), null,
        new CameraOrbitLink(false, "Pose One"), CameraAnchor.Target);

    private static readonly CameraRecord FreeRecord = new(CameraKind.Free, "Fly-by", new CameraSetup { Portrait = true },
        new CameraView(new Vector2(0.5f, -0.2f), Vector2.Zero, 9f, Third, -Tenth),
        new FreeState(new FreePose(new Vector3(-Third, 1.6f, Tiny), 2.9999998f, -1.5533431f), 0.1f, true, false), null, CameraAnchor.You);

    private static bool Bits(float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);

    private static bool Bits(Vector3 a, Vector3 b) => Bits(a.X, b.X) && Bits(a.Y, b.Y) && Bits(a.Z, b.Z);

    private static bool Bits(Vector2 a, Vector2 b) => Bits(a.X, b.X) && Bits(a.Y, b.Y);

    /// <summary>Every float of the two records equal to the bit (record equality takes 0 and -0 as one).</summary>
    private static bool SameBits(CameraRecord a, CameraRecord b) =>
        Bits(a.Setup.Offset, b.Setup.Offset) && (a.Setup.Fixed is { } fa ? b.Setup.Fixed is { } fb && Bits(fa, fb) : b.Setup.Fixed == null) &&
        Bits(a.View.Angle, b.View.Angle) && Bits(a.View.Pan, b.View.Pan) && Bits(a.View.Distance, b.View.Distance) && Bits(a.View.Zoom, b.View.Zoom) &&
        Bits(a.View.Roll, b.View.Roll) &&
        (a.Free is { } ga ? b.Free is { } gb && Bits(ga.Pose.Position, gb.Pose.Position) && Bits(ga.Pose.Yaw, gb.Pose.Yaw) && Bits(ga.Pose.Pitch, gb.Pose.Pitch) &&
                            Bits(ga.Speed, gb.Speed) : b.Free == null);

    /// <summary>Written to text and read back, as a file holds it.</summary>
    private static CameraRecord? Through(CameraRecord record, out string? problem) =>
        CameraRecords.Read(JsonNode.Parse(CameraRecords.Write(record).ToJsonString()), out problem);

    static void RoundTripGame()
    {
        var back = Through(GameRecord, out var problem);
        Assertions.Check(problem == null && back == GameRecord, $"record: a game camera with every field set reads back equal ({problem})");
        Assertions.Check(back != null && SameBits(GameRecord, back) && Bits(back.Setup.Fixed!.Value.Y, -0f),
            "record: every float to the bit: a third, a tenth, the largest, the smallest subnormal, negative zero");
        var none = GameRecord with { Setup = GameRecord.Setup with { Fixed = null }, Orbit = null, Anchor = CameraAnchor.None };
        Assertions.Check(Through(none, out _) == none, "record: no fixed position, no orbit, no anchor reads back as such");
        var you = GameRecord with { Orbit = new CameraOrbitLink(true, "Your Name") };
        Assertions.Check(Through(you, out _) == you, "record: an orbit of you keeps the flag and the name");
        var json = CameraRecords.Write(GameRecord);
        Assertions.Check(json["Setup"]!["Offset"] is JsonArray { Count: 3 } && json["View"]!["Angle"] is JsonArray { Count: 2 } && (int)json["Version"]! == CameraRecords.Version &&
                         (string?)json["Kind"] == "Game" && (string?)json["Anchor"] == "Target" && (bool)json["Setup"]!["Collision"]! == false,
            "record: vectors are arrays, the kind and anchor are words, collision is written as on or off");
        var repeated = json.ToJsonString().Replace("\"Kind\":", "\"Kind\":\"Game\",\"Kind\":");
        Assertions.Check(CameraRecords.Read(JsonNode.Parse(repeated), out var twice) == null && twice != null, "record: a key given twice is refused, said rather than thrown");
    }

    static void RoundTripFree()
    {
        var back = Through(FreeRecord, out var problem);
        Assertions.Check(problem == null && back == FreeRecord && back != null && SameBits(FreeRecord, back),
            $"record: a free camera's pose, speed, Move2D and movement switch read back to the bit ({problem})");
        Assertions.Check(back?.Orbit == null && back?.Setup == new CameraSetup { Portrait = true }, "record: a free camera keeps portrait alone of the setup");
    }

    static void AnchorMaths()
    {
        var from = new Vector3(100, 20, -300.25f);
        var to = new Vector3(-40.5f, 3, 77);
        var setup = new CameraSetup(new Vector3(0, 1, 0), new Vector3(102, 21.5f, -298), false, false, false, false, Alice);
        var view = new CameraView(new Vector2(1, 0.2f), Vector2.Zero, 5, 0, 0.1f);
        var record = CameraRecords.From(CameraKind.Game, "A", setup, view, default, new CameraOrbitLink(true, "You"), CameraAnchor.Target, from);
        Assertions.Check(record.Setup.Fixed is { } relative && Vector3.Distance(relative, new Vector3(2, 1.5f, 2.25f)) < Tolerance && record.Setup.Orbit == null &&
                         record.Setup.Offset == setup.Offset && record.View == view,
            "anchor: the fixed position is kept relative to the anchor, the offset and the view as they are, the orbit by link only");
        var placed = CameraRecords.Place(record, to, Bob);
        Assertions.Check(placed is { } p && p.Setup.Fixed is { } there && Vector3.Distance(there, setup.Fixed!.Value - from + to) < Tolerance &&
                         p.Setup.Offset == setup.Offset && p.View == view && p.Setup.Orbit == Bob,
            "anchor: placed by another anchor, the fixed position moves with it; the offset, the view and the orbit given");
        var same = CameraRecords.Place(record, from);
        Assertions.Check(same is { } q && Vector3.Distance(q.Setup.Fixed!.Value, setup.Fixed!.Value) < Tolerance, "anchor: placed by the same anchor, the fixed position comes back");
        Assertions.Check(CameraRecords.Place(record, null) == null, "anchor: a record with an anchor needs one to be placed");

        var pose = new FreePose(new Vector3(110, 22, -290), 1.2f, -0.3f);
        var free = CameraRecords.From(CameraKind.Free, "F", new CameraSetup { Portrait = true, Offset = Vector3.One }, view, new FreeState(pose, 3, true, true), null,
            CameraAnchor.You, from);
        Assertions.Check(free.Free is { } kept && Vector3.Distance(kept.Pose.Position, pose.Position - from) < Tolerance && kept.Pose.Yaw == 1.2f &&
                         kept.Pose.Pitch == -0.3f && free.Setup == new CameraSetup { Portrait = true },
            "anchor: a free camera's position is kept relative, its yaw and pitch the world's, portrait alone of the setup");
        Assertions.Check(CameraRecords.Place(free, to) is { } flown && Vector3.Distance(flown.Free.Pose.Position, pose.Position - from + to) < Tolerance,
            "anchor: a free camera placed by another anchor flies from the same place relative to it");

        var world = CameraRecords.From(CameraKind.Default, "W", setup, view, default, null, CameraAnchor.None, from);
        Assertions.Check(world.Kind == CameraKind.Game && world.Setup.Fixed == setup.Fixed && CameraRecords.Place(world, null) is { } w && w.Setup.Fixed == setup.Fixed &&
                         CameraRecords.Place(world, to)!.Value.Setup.Fixed == setup.Fixed,
            "anchor: with no anchor the positions are the world's, exact, whatever spot is given; the default camera is kept as a game camera");
    }

    static void Refusals()
    {
        string? Problem(Action<JsonObject> spoil, CameraRecord? record = null)
        {
            var json = CameraRecords.Write(record ?? GameRecord);
            spoil(json);
            return CameraRecords.Read(JsonNode.Parse(json.ToJsonString()), out var problem) == null ? problem : null;
        }
        Assertions.Check(Problem(json => json["Version"] = CameraRecords.Version + 1)?.Contains("newer") == true, "refused: a newer version");
        Assertions.Check(Problem(json => json["Version"] = 0) != null, "refused: version 0");
        Assertions.Check(Problem(json => json["Kind"] = "Default") != null && Problem(json => json["Kind"] = "game") != null, "refused: a kind other than Game or Free");
        Assertions.Check(Problem(json => json["Name"] = "   ") != null && Problem(json => json.Remove("Name")) != null, "refused: an empty or missing name");
        Assertions.Check(Problem(json => json["Anchor"] = "Moon") != null && Problem(json => json["Anchor"] = "7") != null, "refused: an unknown anchor");
        Assertions.Check(Problem(json => json["View"]!.AsObject().Remove("Distance")) != null, "refused: a missing number");
        Assertions.Check(Problem(json => json["View"]!["Zoom"] = "NaN") != null && Problem(json => json["View"]!["Roll"] = JsonNode.Parse("1e39")) != null,
            "refused: a number that isn't one, or isn't finite");
        Assertions.Check(Problem(json => json["Setup"]!["Fixed"] = new JsonArray(1, 2)) != null && Problem(json => json["View"]!["Angle"] = new JsonArray(1, null)) != null,
            "refused: a vector of the wrong length, or holding a null");
        Assertions.Check(Problem(json => json["Setup"]!["Orbit"] = new JsonObject { ["You"] = false, ["Name"] = "" }) != null &&
                         Problem(json => json["Setup"]!["Orbit"] = "Pose One") != null,
            "refused: an orbit target with no name, or that isn't an object");
        Assertions.Check(Problem(json => json["Free"] = null, FreeRecord)?.Contains("free part") == true, "refused: a free camera without its free part");
        Assertions.Check(CameraRecords.Read(new JsonArray(), out var array) == null && array != null && CameraRecords.Read(null, out _) == null,
            "refused: something that isn't an object");
        Assertions.Check(Problem(_ => { }) == null, "refused: nothing, when nothing is spoilt");
    }

    /// <summary>
    /// A version 1 record, whose offset is the world's, read with its offset in the camera's own axes by the record's view angles, so the camera
    /// shows where it did; a record written now is version 2 with the offset as it is.
    /// </summary>
    static void WorldOffsetVersion()
    {
        var world = new Vector3(1.5f, -0.25f, 2);
        var view = new CameraView(new Vector2(0.9f, -0.35f), new Vector2(0.05f, 0), 6, 0, 0);
        var record = new CameraRecord(CameraKind.Game, "Old", new CameraSetup { Offset = world, DelimitPitch = true }, view);
        var json = CameraRecords.Write(record);
        Assertions.Check((int)json["Version"]! == 2 && CameraRecords.Version == 2, "version: a record is written as version 2");
        json["Version"] = CameraRecords.WorldOffsetVersion;
        var old = CameraRecords.Read(JsonNode.Parse(json.ToJsonString()), out var problem);
        Assertions.Check(problem == null && old != null, $"version: a version 1 record reads ({problem})");
        var local = old!.Setup.Offset;
        Assertions.Check(Vector3.Distance(local, CameraMaths.ToLocal(world, view.Angle.X, view.Angle.Y)) < Tolerance &&
                         Vector3.Distance(CameraMaths.ToWorld(local, view.Angle.X, view.Angle.Y), world) < Tolerance,
            "version: its world offset in the camera's own axes, the same move at the view it was saved with");
        Assertions.Check(old.Setup.Fixed == null && old.Setup.DelimitPitch && old.View == view, "version: the rest as it was");

        // A fixed camera keeps no offset: version 1's world offset goes into the fixed position, anchored as it was.
        var fixedRecord = record with { Setup = record.Setup with { Fixed = new Vector3(4, 5, 6) }, Anchor = CameraAnchor.You };
        var fixedJson = CameraRecords.Write(fixedRecord);
        fixedJson["Version"] = CameraRecords.WorldOffsetVersion;
        var fixedOld = CameraRecords.Read(JsonNode.Parse(fixedJson.ToJsonString()), out _);
        Assertions.Check(fixedOld is { Setup: { Fixed: { } moved } } && fixedOld.Setup.Offset == Vector3.Zero && Vector3.Distance(moved, new Vector3(4, 5, 6) + world) < Tolerance,
            "version: a version 1 fixed camera's offset goes into its fixed position, the offset 0");
        var spot = new Vector3(-20, 1, 7);
        Assertions.Check(CameraRecords.Place(fixedOld!, spot) is { } placedFixed && Vector3.Distance(placedFixed.Setup.Fixed!.Value, new Vector3(4, 5, 6) + world + spot) < Tolerance,
            "version: and placed by its anchor, where the old one sat");
        Assertions.Check(Through(record, out _) is { } now && now.Setup.Offset == world, "version: a version 2 record's offset reads as it is");

        // Loaded into a list: the camera at the saved view, the offset moving it as far as the world's did.
        var (game, control, list) = Fixture();
        Assertions.Check(list.Load(old, null, null) == null && control.Setup.Offset == local && game.Cameras[GPoseCamera] is var values &&
                         Vector3.Distance(CameraMaths.ToWorld(control.Setup.Offset, values.DirH, values.DirV), world) < Tolerance,
            "version: loaded, the offset moves the camera as far as the old one did");
    }

    static void SaveAndLoadThroughList()
    {
        // One session: a camera fixed near the anchor (its offset moving the fixed position, as a fixed camera keeps none), an orbit, lifted
        // limits and a view.
        var (first, _, list) = Fixture();
        list.Create();
        list.Edit(camera => camera.SetDelimitDistance(true));
        list.Edit(camera => camera.SetDistance(40));
        list.Edit(camera => camera.SetFixed(new Vector3(12, 3, 4)));
        list.Edit(camera => camera.SetOffset(new Vector3(0, 0.5f, 0)));
        var lifted = CameraMaths.ToWorld(new Vector3(0, 0.5f, 0), first.Cameras[GPoseCamera].DirH, first.Cameras[GPoseCamera].DirV);
        list.Edit(camera => camera.SetOrbit(Bob));
        list.Edit(camera => camera.SetRoll(0.25f));
        var spot = new Vector3(10, 1, 4);
        var record = list.RecordCurrent("Saved", actor => actor == Bob ? new CameraOrbitLink(false, "Pose One") : null, CameraAnchor.Target, spot);
        Assertions.Check(record is { Kind: CameraKind.Game, Name: "Saved", Anchor: CameraAnchor.Target } && record.Orbit == new CameraOrbitLink(false, "Pose One") &&
                         record.Setup.DelimitDistance && record.View.Distance == 40 && Vector3.Distance(record.Setup.Fixed!.Value, new Vector3(2, 2, 0) + lifted) < Tolerance &&
                         record.Setup.Offset == Vector3.Zero,
            "list: the current camera's record holds its setup and view, the orbit by name, the fixed position relative to the anchor, no offset");

        // Another session: the record read back from text, placed by another actor, the orbit found under the same name there.
        var (game, control, other) = Fixture();
        var read = CameraRecords.Read(JsonNode.Parse(CameraRecords.Write(record!).ToJsonString()), out _)!;
        var elsewhere = new Vector3(-50, 0, 20);
        var refused = other.Load(read, null, null);
        Assertions.Check(refused == CameraList.NoAnchor && other.Cameras.Count == 1 && other.Current.Kind == CameraKind.Default,
            "list: a record with an anchor isn't loaded without one, and nothing is made");
        Assertions.Check(other.Load(read, elsewhere, Alice) == null && other.Cameras.Count == 2 && other.Current is { Kind: CameraKind.Game, Name: "Saved" },
            "list: the record loads as a new camera named after it, made current");
        Assertions.Check(control.Setup.Fixed is { } at && Vector3.Distance(at, new Vector3(-48, 2, 20) + lifted) < Tolerance && control.Setup.Orbit == Alice &&
                         control.Setup.Offset == Vector3.Zero && control.Setup.DelimitDistance && game.Cameras[GPoseCamera].Distance == 40 &&
                         MathF.Abs(control.View!.Value.Roll - 0.25f) < Tolerance,
            "list: it lands by the new anchor with the orbit found there, lifted limits and view written");

        // A setup that brings both (a hand-written record): the offset goes into the fixed position on the load.
        var (_, bothControl, bothList) = Fixture();
        var both = read with { Setup = read.Setup with { Offset = new Vector3(1, 0, 0) } };
        Assertions.Check(bothList.Load(both, elsewhere, Alice) == null && bothControl.Setup.Offset == Vector3.Zero &&
                         Vector3.Distance(bothControl.Setup.Fixed!.Value, new Vector3(-48, 2, 20) + lifted + CameraMaths.ToWorld(Vector3.UnitX, both.View.Angle.X, both.View.Angle.Y)) < Tolerance,
            "list: a fixed camera loaded with an offset takes it into the fixed position");
        Assertions.Check(other.History.UndoCount(other.Current.Id) == 0 && !other.CanUndo, "list: a load isn't an undo step");

        // A free camera's record flies from the same place relative to the new anchor.
        var (_, freeControl, freeList) = Fixture();
        Assertions.Check(freeList.Load(FreeRecord, elsewhere, Alice) == null && freeList.Current.Kind == CameraKind.Free && freeControl.Flight is { } flight &&
                         Vector3.Distance(flight.Pose.Position, FreeRecord.Free!.Value.Pose.Position + elsewhere) < Tolerance && flight.Portrait &&
                         freeControl.Setup.Orbit == null && MathF.Abs(flight.Roll - FreeRecord.View.Roll) < Tolerance,
            "list: a free record flies from its place by the anchor, with its portrait and roll and no orbit");
    }

    private static string TempFolder()
    {
        var temp = Path.Combine(Path.GetTempPath(), "ip-camera-presets-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        return temp;
    }

    static void Store()
    {
        var temp = TempFolder();
        try
        {
            var warnings = new List<string>();
            var file = Path.Combine(temp, CameraPresetStore.FileName);
            var store = new CameraPresetStore(temp, warnings.Add);
            Assertions.Check(store.Presets.Count == 0 && store.Problem == null && !File.Exists(file), "store: a new store is empty and writes nothing");

            Assertions.Check(store.Save(GameRecord with { Name = "  Wide  " }) == null && store.Save(FreeRecord) == null, "store: two presets saved");
            var wide = GameRecord with { Name = "Wide" };
            var reread = new CameraPresetStore(temp, warnings.Add);
            Assertions.Check(reread.Presets.Count == 2 && reread.Presets[0] == wide && SameBits(reread.Presets[0], wide) && reread.Presets[1] == FreeRecord &&
                             warnings.Count == 0,
                "store: read back by a new store equal to the bit, names trimmed, in the order saved");
            Assertions.Check(Directory.GetFiles(temp).SequenceEqual([file]), "store: written atomically, no temporary file left");

            var closer = wide with { View = wide.View with { Distance = 2 } };
            Assertions.Check(store.Save(closer with { Name = "WIDE" }) == null && store.Presets.Count == 2 && store.Presets[0].View.Distance == 2 &&
                             store.Presets[0].Name == "WIDE" && new CameraPresetStore(temp).Presets[0].View.Distance == 2,
                "store: saving a name again (case ignored) replaces that preset where it stands");
            Assertions.Check(store.Save(wide with { Name = " " }) == CameraPresetStore.NoName && store.Save(wide with { Name = new string('x', CameraList.MaxName + 1) }) == CameraPresetStore.TooLong &&
                             store.Presets.Count == 2,
                "store: an empty or too long name is refused");
            Assertions.Check(store.Rename("wide", "fly-by") == CameraPresetStore.Taken && store.Rename("nope", "x") == CameraPresetStore.NoPreset &&
                             store.Rename("wide", "") == CameraPresetStore.NoName,
                "store: rename refuses a taken name, a missing preset and an empty name");
            Assertions.Check(store.Rename("wide", " Close ") == null && store.Find("close") is { Name: "Close" } && store.Find("wide") == null &&
                             new CameraPresetStore(temp).Find("Close") != null && store.Rename("close", "CLOSE") == null && store.Find("close")!.Name == "CLOSE",
                "store: rename keeps the preset under its new name, also a change of case of its own name");
            Assertions.Check(store.Delete("fly-by") == null && store.Delete("fly-by") == CameraPresetStore.NoPreset && store.Presets.Count == 1 &&
                             new CameraPresetStore(temp).Presets.Count == 1,
                "store: delete removes it from memory and the file, and again refuses");

            // Two game clients, each with the presets in memory.
            var other = new CameraPresetStore(temp);
            Assertions.Check(store.Save(wide with { Name = "Mine" }) == null && other.Save(wide with { Name = "Theirs" }) == null &&
                             other.Presets.Select(preset => preset.Name).SequenceEqual(["CLOSE", "Mine", "Theirs"]) && store.Delete("CLOSE") == null &&
                             new CameraPresetStore(temp).Presets.Select(preset => preset.Name).SequenceEqual(["Mine", "Theirs"]) && warnings.Count == 0,
                "store: a preset another game client saved meanwhile stays when this one saves or deletes its own");
            var presets = Path.Combine(temp, "CameraPresets.json");
            other.Save(wide with { Name = "Later" });
            using (File.Open(presets, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                store.Save(wide with { Name = "Tight" });
            Assertions.Check(store.Problem is { } busy && busy.Contains("Try again", StringComparison.Ordinal) && !File.Exists(presets + ".bak") &&
                             new CameraPresetStore(temp).Presets.Select(preset => preset.Name).SequenceEqual(["Mine", "Theirs", "Later"]),
                $"store: a changed file that can't be opened isn't written over, and that is said ({store.Problem})");
            Assertions.Check(store.Save(wide with { Name = "Tight" }) == null && store.Problem == null &&
                             new CameraPresetStore(temp).Presets.Select(preset => preset.Name).SequenceEqual(["Mine", "Theirs", "Later", "Tight"]),
                "store: tried again, both clients' presets are in it");
            warnings.Clear();
            foreach (var name in new[] { "Mine", "Theirs", "Later", "Tight" })
                store.Delete(name);

            var memory = new CameraPresetStore(null);
            Assertions.Check(memory.Save(wide) == null && memory.Presets.Count == 1, "store: without a folder presets are kept in memory");
        }
        finally { Directory.Delete(temp, true); }
    }

    static void StoreOverlayNeverWrites()
    {
        var temp = TempFolder();
        try
        {
            var file = Path.Combine(temp, CameraPresetStore.FileName);
            var empty = new CameraPresetStore(temp);
            Assertions.Check(empty.Save(GameRecord, persist: false) == null && empty.Unsaved && empty.Presets.Count == 1 && !File.Exists(file),
                "overlay: a test's save with no file yet writes none");

            var store = new CameraPresetStore(temp);
            store.Save(GameRecord with { Name = "Kept" });
            var bytes = File.ReadAllBytes(file);
            var written = File.GetLastWriteTimeUtc(file);
            Assertions.Check(store.Save(FreeRecord, persist: false) == null && store.Rename("Kept", "Renamed", persist: false) == null &&
                             store.Save(GameRecord with { Name = "Extra" }, persist: false) == null && store.Delete("Extra", persist: false) == null,
                "overlay: a test saves, renames and deletes");
            Assertions.Check(store.Unsaved && store.Presets.Select(preset => preset.Name).SequenceEqual(["Renamed", "Fly-by"]),
                "overlay: the store shows the test's copy");
            Assertions.Check(File.ReadAllBytes(file).AsSpan().SequenceEqual(bytes) && File.GetLastWriteTimeUtc(file) == written &&
                             Directory.GetFiles(temp).SequenceEqual([file]) && new CameraPresetStore(temp).Presets.Select(preset => preset.Name).SequenceEqual(["Kept"]),
                "overlay: the file is untouched, byte for byte, and a new store reads only what was saved");
            store.DropUnsaved();
            Assertions.Check(!store.Unsaved && store.Presets.Select(preset => preset.Name).SequenceEqual(["Kept"]), "overlay: dropped, the saved presets are back");
            store.Save(FreeRecord, persist: false);
            store.Save(GameRecord with { Name = "Second" });
            Assertions.Check(!store.Unsaved && new CameraPresetStore(temp).Presets.Select(preset => preset.Name).SequenceEqual(["Kept", "Second"]),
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
            var file = Path.Combine(temp, CameraPresetStore.FileName);
            var good = CameraRecords.Write(GameRecord with { Name = "Good" });
            var bad = CameraRecords.Write(GameRecord with { Name = "Bad" });
            bad["View"]!["Zoom"] = "x";
            var twin = CameraRecords.Write(GameRecord with { Name = "GOOD" });
            File.WriteAllText(file, new JsonObject { ["Version"] = 1, ["Presets"] = new JsonArray(good, bad, twin) }.ToJsonString());
            var original = File.ReadAllText(file);
            var partial = new CameraPresetStore(temp, warnings.Add);
            Assertions.Check(partial.Presets.Count == 1 && partial.Presets[0].Name == "Good" && warnings.Count == 1 && File.ReadAllText(file + ".bak") == original &&
                             partial.Problem?.EndsWith($"backed up as {CameraPresetStore.FileName}.bak.") == true,
                $"bad read: an unreadable preset and a repeated name are left out with one warning, the file kept as .bak ({partial.Problem})");

            File.WriteAllText(file, "not json");
            warnings.Clear();
            var broken = new CameraPresetStore(temp, warnings.Add);
            Assertions.Check(broken.Presets.Count == 0 && broken.Problem?.EndsWith(".1.bak.") == true && warnings.Count == 1 && File.ReadAllText(file + ".1.bak") == "not json" &&
                             File.ReadAllText(file + ".bak") == original,
                "bad read: a file that isn't JSON loads empty and is kept as .1.bak, the older .bak left as it was");
            Assertions.Check(new CameraPresetStore(temp).Problem?.EndsWith(".1.bak.") == true && !File.Exists(file + ".2.bak"),
                "bad read: the same file read again keeps its one backup");
            File.WriteAllText(file, """{ "Version": 1 }""");
            Assertions.Check(new CameraPresetStore(temp).Problem?.EndsWith(".2.bak.") == true, "bad read: a file with no presets list is backed up too");

            File.WriteAllText(file, "locked json");
            CameraPresetStore locked;
            string? savedWhileLocked;
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                locked = new CameraPresetStore(temp, warnings.Add);
                savedWhileLocked = locked.Save(GameRecord with { Name = "One" });
            }
            Assertions.Check(savedWhileLocked == null && locked.Presets.Count == 1 && locked.Problem?.Contains("backed up") == true && File.ReadAllText(file) == "locked json" &&
                             !File.Exists(file + ".3.bak"),
                $"bad read: a file that couldn't be read or backed up is left alone; the save stays in memory ({locked.Problem})");
            Assertions.Check(locked.Save(GameRecord with { Name = "Two" }) == null && locked.Problem == null && File.ReadAllText(file + ".3.bak") == "locked json" &&
                             new CameraPresetStore(temp).Presets.Count == 2,
                "bad read: once the file is free the next save backs it up as .3.bak, then writes both presets");
        }
        finally { Directory.Delete(temp, true); }
    }
}
