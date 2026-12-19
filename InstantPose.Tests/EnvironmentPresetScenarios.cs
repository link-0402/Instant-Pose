using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Tests.Support;
using static InstantPose.Tests.EnvironmentRecordScenarios;

namespace InstantPose.Tests;

/// <summary>
/// The environment presets (<see cref="EnvironmentPresetStore"/>): the store keeps them as the light presets' store does (save, replace by name,
/// rename, delete, name refusals, a record holding nothing refused, the unsaved copy never written, an unreadable file backed up before anything
/// is written), the built-in list (shipped empty) stays apart from the user's; and an apply replaces the environment on the World tab's own
/// classes: what the preset lacks (a section, the time and weather locks, the water freeze) is released, what it holds is set, a part the zone
/// refuses keeps its note while the rest applies, and outside GPose nothing is released or set.
/// </summary>
internal static class EnvironmentPresetScenarios
{
    public static void Run()
    {
        Scenarios.Run(Store);
        Scenarios.Run(StoreUnsavedNeverWrites);
        Scenarios.Run(StoreBadRead);
        Scenarios.Run(BuiltInApart);
        Scenarios.Run(ApplyReplaces);
        Scenarios.Run(ApplyRefusedPart);
        Scenarios.Run(ApplyNotInGPose);
        Scenarios.Run(StoreKeepsFog);
        Scenarios.Run(FogAfterApply);
    }

    // The height fog a preset keeps (its own name: Fog above is the game's fog section).
    private static readonly HeightFogSettings Mist = HeightFogSettings.Default with { Enabled = true, FloorY = -2.5f, Density = 0.07f, DebugView = HeightFogDebugView.FogOnly };

    static void StoreKeepsFog()
    {
        var temp = TempFolder();
        try
        {
            var file = Path.Combine(temp, EnvironmentPresetStore.FileName);
            var store = new EnvironmentPresetStore(temp, []);
            Assertions.Check(store.Save("Misty noir", Noir, fog: Mist) == null && store.Save("Plain", Golden, fog: Mist with { Enabled = false }) == null,
                "env fog: a preset saved with the fog on, one with it off");
            var reread = new EnvironmentPresetStore(temp, []);
            Assertions.Check(reread.Find("Misty noir") is { Fog: { Enabled: true, FloorY: -2.5f, DebugView: HeightFogDebugView.Final } kept } && Text(reread.Find("Misty noir")!.Record) == Text(Noir) &&
                             MathF.Abs(kept.Density - 0.07f) < 1e-5f,
                "env fog: the fog reads back with the environment, its debug view not kept");
            Assertions.Check(reread.Find("Plain") is { Fog: null } && JsonNode.Parse(File.ReadAllText(file))!["Presets"]![1] is JsonObject plain && !plain.ContainsKey("Fog"),
                "env fog: a preset saved with the fog off keeps none, and writes no Fog key");

            var empty = new EnvironmentRecord(null, null, [], false);
            Assertions.Check(store.Save("Only fog", empty, fog: Mist) == null && new EnvironmentPresetStore(temp, []).Find("Only fog") is { Fog.Enabled: true },
                "env fog: a preset of the fog alone is saved and read back");
            Assertions.Check(store.Save("Nothing", empty, fog: Mist with { Enabled = false }) == EnvironmentPresetStore.Empty,
                "env fog: nothing held and the fog off is refused as empty");

            File.WriteAllText(file, new JsonObject
            {
                ["Version"] = EnvironmentPresetStore.Version,
                ["Presets"] = new JsonArray(
                    Entry("Older", Golden),
                    new JsonObject { ["Name"] = "Bad fog", ["Environment"] = EnvironmentRecords.Write(Golden), ["Fog"] = "thick" }),
            }.ToJsonString());
            var mixed = new EnvironmentPresetStore(temp, []);
            Assertions.Check(mixed.Find("Older") is { Fog: null } && mixed.Find("Bad fog") == null, "env fog: an older preset has no fog; one with an unreadable fog is skipped");
        }
        finally { Directory.Delete(temp, true); }
    }

    static void FogAfterApply()
    {
        var current = HeightFogSettings.Default with { Enabled = true, FloorY = 9, DebugView = HeightFogDebugView.FogOnly };
        var after = EnvironmentPresetStore.FogAfter(Mist with { DebugView = HeightFogDebugView.Final }, current);
        Assertions.Check(after.Enabled && after.FloorY == -2.5f && after.DebugView == HeightFogDebugView.FogOnly, "env fog: a preset's fog replaces yours, your debug view kept");
        Assertions.Check(EnvironmentPresetStore.FogAfter(null, current) == current, "env fog: a preset without fog (a built-in one) leaves yours as it is");

        // A preset of the fog alone: the time lock, the held weather, the switched-on fog section and the frozen water stay.
        var f = Busy();
        var before = (f.Log.Count, f.Locks.TimeLocked, f.Locks.HeldWeather, f.Sections.On, f.Water.WaterFrozen, Text(f.Now));
        HeightFogSettings? set = null;
        var applied = EnvironmentPresetStore.Apply(new EnvironmentPreset("Only fog", new EnvironmentRecord(null, null, [], false), Mist), f.GPosing, f.Locks, f.Sections,
            f.Water, "test", current, fog => set = fog);
        Assertions.Check(applied.Applied == WorldParts.None && applied.Notes.Count == 0 && set is { FloorY: -2.5f, DebugView: HeightFogDebugView.FogOnly } &&
                         (f.Log.Count, f.Locks.TimeLocked, f.Locks.HeldWeather, f.Sections.On, f.Water.WaterFrozen, Text(f.Now)) == before && before.TimeLocked,
            "env fog: a preset of the fog alone sets the fog and leaves the time and weather locks, the sections and the water as they were");
        set = null;
        applied = EnvironmentPresetStore.Apply(new EnvironmentPreset("Golden", Golden), f.GPosing, f.Locks, f.Sections, f.Water, "test", current, fog => set = fog);
        Assertions.Check(applied.Applied == (WorldParts.Weather | WorldParts.Sky) && set == null && f.Locks.HeldWeather == 4,
            "env fog: a preset without fog sets its environment and doesn't touch the fog");
    }

    private static readonly EnvironmentSection Fog = EnvironmentRecords.From(null, null, WorldParts.Fog, Filled(4), false).Sections[0];
    private static readonly EnvironmentSection Sky = new(WorldParts.Sky, [new EnvironmentField("skyId", [42])]);
    private static readonly EnvironmentRecord Noir = new(new EnvironmentTime(1200, 3), 3, [Fog], true);
    private static readonly EnvironmentRecord Golden = new(null, 4, [Sky], false);

    private static string Text(EnvironmentRecord record) => EnvironmentRecords.Write(record).ToJsonString();

    private static string[] Names(IEnumerable<EnvironmentPreset> presets) => [.. presets.Select(preset => preset.Name)];

    private static string TempFolder()
    {
        var temp = Path.Combine(Path.GetTempPath(), "ip-env-presets-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        return temp;
    }

    private static JsonObject Entry(string name, EnvironmentRecord record) => new() { ["Name"] = name, ["Environment"] = EnvironmentRecords.Write(record) };

    static void Store()
    {
        var temp = TempFolder();
        try
        {
            var warnings = new List<string>();
            var file = Path.Combine(temp, EnvironmentPresetStore.FileName);
            var store = new EnvironmentPresetStore(temp, [], warnings.Add);
            Assertions.Check(store.Presets.Count == 0 && store.Problem == null && !File.Exists(file), "env store: a new store is empty and writes nothing");

            Assertions.Check(store.Save("  Noir  ", Noir) == null && store.Save("Golden hour", Golden) == null, "env store: two presets saved");
            var reread = new EnvironmentPresetStore(temp, [], warnings.Add);
            Assertions.Check(Names(reread.Presets).SequenceEqual(["Noir", "Golden hour"]) && Text(reread.Presets[0].Record) == Text(Noir) &&
                             Text(reread.Presets[1].Record) == Text(Golden) && warnings.Count == 0,
                "env store: read back by a new store with the same records, names trimmed, in the order saved");
            Assertions.Check(Directory.GetFiles(temp).SequenceEqual([file]), "env store: written atomically, no temporary file left");

            Assertions.Check(store.Save("NOIR", Golden) == null && Names(store.Presets).SequenceEqual(["NOIR", "Golden hour"]) &&
                             Text(store.Presets[0].Record) == Text(Golden) && Text(new EnvironmentPresetStore(temp, []).Presets[0].Record) == Text(Golden),
                "env store: saving a name again (case ignored) replaces that preset where it stands");
            Assertions.Check(store.Save(" ", Noir) == EnvironmentPresetStore.NoName && store.Save(new string('x', EnvironmentPresetStore.MaxName + 1), Noir) == EnvironmentPresetStore.TooLong &&
                             store.Save(new string('x', EnvironmentPresetStore.MaxName), Noir) == null && store.Delete(new string('x', EnvironmentPresetStore.MaxName)) == null &&
                             store.Presets.Count == 2,
                "env store: an empty or too long name is refused, 32 characters taken");
            Assertions.Check(store.Save("Empty", new EnvironmentRecord(null, null, [], false)) == EnvironmentPresetStore.Empty && store.Find("Empty") == null,
                "env store: a record holding nothing is refused with a message");
            var nan = Filled(1);
            EnvFields.Find(WorldParts.Fog, "opacity")!.Write(ref nan, [float.NaN]);
            Assertions.Check(store.Save("Broken", EnvironmentRecords.From(null, null, WorldParts.Fog, nan, false))?.StartsWith("Couldn't save the environment:") == true &&
                             store.Presets.Count == 2,
                "env store: a record a read would refuse (NaN) is refused, never written");
            Assertions.Check(store.Rename("noir", "golden hour") == EnvironmentPresetStore.Taken && store.Rename("nope", "x") == EnvironmentPresetStore.NoPreset &&
                             store.Rename("noir", "") == EnvironmentPresetStore.NoName,
                "env store: rename refuses a taken name, a missing preset and an empty name");
            Assertions.Check(store.Rename("noir", " Night ") == null && store.Find("night") is { Name: "Night" } && store.Find("noir") == null &&
                             new EnvironmentPresetStore(temp, []).Find("Night") != null && store.Rename("night", "NIGHT") == null && store.Find("night")!.Name == "NIGHT",
                "env store: rename keeps the preset under its new name, also a change of case of its own name");
            Assertions.Check(store.Delete("golden hour") == null && store.Delete("golden hour") == EnvironmentPresetStore.NoPreset && store.Presets.Count == 1 &&
                             new EnvironmentPresetStore(temp, []).Presets.Count == 1,
                "env store: delete removes it from memory and the file, and again refuses");

            var memory = new EnvironmentPresetStore(null, []);
            Assertions.Check(memory.Save("Noir", Noir) == null && memory.Presets.Count == 1, "env store: without a folder presets are kept in memory");
        }
        finally { Directory.Delete(temp, true); }
    }

    static void StoreUnsavedNeverWrites()
    {
        var temp = TempFolder();
        try
        {
            var file = Path.Combine(temp, EnvironmentPresetStore.FileName);
            var empty = new EnvironmentPresetStore(temp, []);
            Assertions.Check(empty.Save("Noir", Noir, persist: false) == null && empty.Unsaved && empty.Presets.Count == 1 && !File.Exists(file),
                "env unsaved: a test's save with no file yet writes none");

            var store = new EnvironmentPresetStore(temp, []);
            store.Save("Kept", Noir);
            var bytes = File.ReadAllBytes(file);
            var written = File.GetLastWriteTimeUtc(file);
            Assertions.Check(store.Save("Test", Golden, persist: false) == null && store.Rename("Kept", "Renamed", persist: false) == null &&
                             store.Save("Extra", Golden, persist: false) == null && store.Delete("Extra", persist: false) == null,
                "env unsaved: a test saves, renames and deletes");
            Assertions.Check(store.Unsaved && Names(store.Presets).SequenceEqual(["Renamed", "Test"]), "env unsaved: the store shows the test's copy");
            Assertions.Check(File.ReadAllBytes(file).AsSpan().SequenceEqual(bytes) && File.GetLastWriteTimeUtc(file) == written &&
                             Directory.GetFiles(temp).SequenceEqual([file]) && Names(new EnvironmentPresetStore(temp, []).Presets).SequenceEqual(["Kept"]),
                "env unsaved: the file is untouched, byte for byte, and a new store reads only what was saved");
            store.DropUnsaved();
            Assertions.Check(!store.Unsaved && Names(store.Presets).SequenceEqual(["Kept"]), "env unsaved: dropped, the saved presets are back");
            store.Save("Test", Golden, persist: false);
            store.Save("Second", Golden);
            Assertions.Check(!store.Unsaved && Names(new EnvironmentPresetStore(temp, []).Presets).SequenceEqual(["Kept", "Second"]),
                "env unsaved: a saved change drops the test's copy and never writes what only that copy had");
        }
        finally { Directory.Delete(temp, true); }
    }

    static void StoreBadRead()
    {
        var temp = TempFolder();
        try
        {
            var warnings = new List<string>();
            var file = Path.Combine(temp, EnvironmentPresetStore.FileName);
            var spoilt = Entry("Bad", Noir);
            spoilt["Environment"]!["Weather"] = 0;
            File.WriteAllText(file, new JsonObject
            {
                ["Version"] = 1,
                ["Presets"] = new JsonArray(Entry("Good", Noir), spoilt, Entry("GOOD", Golden), Entry("Empty", new EnvironmentRecord(null, null, [], false)),
                    new JsonObject { ["Name"] = "No record" }),
            }.ToJsonString());
            var original = File.ReadAllText(file);
            var partial = new EnvironmentPresetStore(temp, [], warnings.Add);
            Assertions.Check(Names(partial.Presets).SequenceEqual(["Good"]) && warnings.Count == 1 && File.ReadAllText(file + ".bak") == original &&
                             partial.Problem?.EndsWith($"backed up as {EnvironmentPresetStore.FileName}.bak.") == true && partial.Problem?.Contains("(4)") == true,
                $"env bad read: an unreadable record, a repeated name, an empty record and a missing record are skipped with one warning, the file kept as .bak ({partial.Problem})");

            File.WriteAllText(file, "not json");
            warnings.Clear();
            var broken = new EnvironmentPresetStore(temp, [], warnings.Add);
            Assertions.Check(broken.Presets.Count == 0 && broken.Problem?.EndsWith(".1.bak.") == true && warnings.Count == 1 && File.ReadAllText(file + ".1.bak") == "not json" &&
                             File.ReadAllText(file + ".bak") == original,
                "env bad read: a file that isn't JSON loads empty and is backed up as .1.bak before anything is written, the older .bak left as it was");
            Assertions.Check(broken.Save("New", Noir) == null && broken.Problem == null && Names(new EnvironmentPresetStore(temp, []).Presets).SequenceEqual(["New"]) &&
                             File.ReadAllText(file + ".1.bak") == "not json",
                "env bad read: the next save writes the file, the backup kept");
            File.WriteAllText(file, """{ "Version": 1 }""");
            Assertions.Check(new EnvironmentPresetStore(temp, []).Problem?.EndsWith(".2.bak.") == true, "env bad read: a file with no presets list is backed up too");

            File.WriteAllText(file, "locked json");
            EnvironmentPresetStore locked;
            string? savedWhileLocked;
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                locked = new EnvironmentPresetStore(temp, [], warnings.Add);
                savedWhileLocked = locked.Save("One", Noir);
            }
            Assertions.Check(savedWhileLocked == null && locked.Presets.Count == 1 && locked.Problem?.Contains("backed up") == true && File.ReadAllText(file) == "locked json" &&
                             !File.Exists(file + ".3.bak"),
                $"env bad read: a file that couldn't be read or backed up is left alone; the save stays in memory ({locked.Problem})");
            Assertions.Check(locked.Save("Two", Golden) == null && locked.Problem == null && File.ReadAllText(file + ".3.bak") == "locked json" &&
                             new EnvironmentPresetStore(temp, []).Presets.Count == 2,
                "env bad read: once the file is free the next save backs it up as .3.bak, then writes both presets");
        }
        finally { Directory.Delete(temp, true); }
    }

    static void BuiltInApart()
    {
        var warnings = new List<string>();
        var shipped = EnvironmentPresetStore.LoadBuiltIn(warnings.Add);
        Assertions.Check(shipped.Count == 16 && warnings.Count == 0, "env built-in: the shipped list reads whole, 4 studio and 12 sky presets, with no warning");
        Assertions.Check(shipped.Take(4).All(preset => preset.Name.StartsWith("Studio ") && preset.Record.Time?.Minute == 720
                && preset.Record.Sections.Select(section => section.Section).Order().SequenceEqual(new[] { WorldParts.Sky, WorldParts.Clouds, WorldParts.Fog, WorldParts.Stars }.Order()))
            && shipped.Skip(4).All(preset => preset.Name.StartsWith("Sky: ") && preset.Record.Time != null && preset.Record.Sections.Single().Section == WorldParts.Sky),
            "env built-in: studio presets set sky, clouds, fog and stars at noon; sky presets set the sky and a time");
        var text = new JsonObject { ["Version"] = 1, ["Presets"] = new JsonArray(Entry("Noir", Noir), Entry("Golden hour", Golden), Entry("NOIR", Golden)) }.ToJsonString();
        var builtIn = EnvironmentPresetStore.ParseBuiltIn(text, out var skipped);
        Assertions.Check(Names(builtIn).SequenceEqual(["Noir", "Golden hour"]) && skipped == 1 && Text(builtIn[0].Record) == Text(Noir),
            "env built-in: a list in the file's format parses, a repeated name skipped");

        var temp = TempFolder();
        try
        {
            var file = Path.Combine(temp, EnvironmentPresetStore.FileName);
            var store = new EnvironmentPresetStore(temp, builtIn);
            Assertions.Check(store.BuiltIn.Count == 2 && store.Presets.Count == 0 && !File.Exists(file) && store.Find("Noir") == null && store.FindBuiltIn("noir") != null,
                "env built-in: shown apart from the user's, never written, not found among the user's");
            Assertions.Check(store.Save("Noir", Golden) == null && store.Find("Noir") != null && Text(store.FindBuiltIn("Noir")!.Record) == Text(Noir) &&
                             Text(store.Find("Noir")!.Record) == Text(Golden),
                "env built-in: the user may save a preset of a built-in one's name; both are kept");
            Assertions.Check(store.Rename("Noir", "Golden hour") == null && store.Delete("Golden hour") == null && store.Delete("Noir") == EnvironmentPresetStore.NoPreset &&
                             store.BuiltIn.Count == 2 && Names(new EnvironmentPresetStore(temp, []).Presets).Length == 0,
                "env built-in: rename and delete touch only the user's list; the file holds only the user's");
        }
        finally { Directory.Delete(temp, true); }
    }

    private static EnvironmentApplied Apply(Fixture f, EnvironmentRecord record) => EnvironmentPresetStore.Apply(record, f.GPosing, f.Locks, f.Sections, f.Water, "test");

    static void ApplyReplaces()
    {
        // Busy: the time locked, weather 2 held, fog on with distance 5, the water frozen; the wind on as well.
        var f = Busy();
        f.Sections.SwitchOn(WorldParts.Wind);
        var applied = Apply(f, Golden);
        Assertions.Check(applied.Applied == (WorldParts.Weather | WorldParts.Sky) && applied.Notes.Count == 0, "env apply: the preset's parts are set, with no note");
        Assertions.Check(f.Sections.On == WorldParts.Sky && !f.Locks.TimeLocked && f.Locks.HeldWeather == 4 && !f.Water.WaterFrozen && f.Sections.Values.SkyId == 42 &&
                         (f.Baseline.Touched & (WorldParts.Time | WorldParts.Fog | WorldParts.Wind | WorldParts.Water)) == WorldParts.None,
            "env apply: the fog and wind it doesn't list, the time lock and the water freeze are released; its weather and sky set");
        Assertions.Check(Text(f.Now) == Text(Golden), "env apply: the world then holds exactly the preset");

        applied = Apply(f, Noir);
        Assertions.Check(applied.Applied == (WorldParts.Time | WorldParts.Weather | WorldParts.Fog | WorldParts.Water) && applied.Notes.Count == 0 &&
                         f.Sections.On == WorldParts.Fog && f.Locks.HeldWeather == 3 && f.Water.WaterFrozen && f.Now.Time == Noir.Time && Text(f.Now) == Text(Noir),
            "env apply: switching to another preset leaves nothing of the first behind; the time, weather, fog and water it holds are set");

        var g = Busy();
        var skyOnly = new EnvironmentRecord(null, null, [Sky], false);
        applied = Apply(g, skyOnly);
        Assertions.Check(applied.Applied == WorldParts.Sky && !g.Locks.WeatherLocked && g.Plan.Weather == null && !g.Locks.TimeLocked && g.Sections.On == WorldParts.Sky &&
                         !g.Water.WaterFrozen && Text(g.Now) == Text(skyOnly),
            "env apply: a preset holding no weather releases the weather lock, with the time, the fog and the water");

        var weatherOnly = new EnvironmentRecord(null, 3, [], false);
        Apply(f, weatherOnly);
        Assertions.Check(f.Sections.On == WorldParts.None && !f.Locks.TimeLocked && f.Locks.HeldWeather == 3 && !f.Water.WaterFrozen,
            "env apply: a preset holding only a weather releases every section, the time and the water");
    }

    static void ApplyRefusedPart()
    {
        var f = Busy();
        // 8 is in the sheet but not in this zone's list.
        var applied = Apply(f, new EnvironmentRecord(null, 8, [Sky], false));
        Assertions.Check(applied.Applied == WorldParts.Sky && applied.Notes.Count == 1 && applied.Notes[0].StartsWith("Weather:", StringComparison.Ordinal) &&
                         applied.Notes[0].Contains("isn't available in this zone"),
            "env apply: a weather outside this zone's list is refused with a note; the sky is set");
        Assertions.Check(f.Locks.HeldWeather == 2 && !f.Locks.TimeLocked && f.Sections.On == WorldParts.Sky && !f.Water.WaterFrozen,
            "env apply: the weather held before stays (the preset holds a weather); the parts it lacks are still released");

        // The zone changed under a switched-on fog without the exit path: its release can't write back, which the apply notes.
        var g = Busy();
        g.Game.Territory = 401;
        applied = Apply(g, new EnvironmentRecord(null, 2, [], false));
        Assertions.Check(applied.Notes.Count >= 1 && applied.Notes[0].StartsWith("Couldn't restore", StringComparison.Ordinal) && applied.Notes[0].Contains("Fog") &&
                         g.Sections.On == WorldParts.None,
            $"env apply: a part the release couldn't write back is noted first ({string.Join(" | ", applied.Notes)})");
    }

    static void ApplyNotInGPose()
    {
        var f = Busy();
        var before = (f.Log.Count, f.Plan, f.Baseline.Touched, Text(f.Now));
        f.GPosing = false;
        var applied = Apply(f, Golden);
        Assertions.Check(applied.Applied == WorldParts.None && applied.Notes.SequenceEqual([EnvironmentRecords.NotGPosing]) &&
                         (f.Log.Count, f.Plan, f.Baseline.Touched, Text(f.Now)) == before,
            "env apply: outside GPose nothing is released or set, one note says why");
        f.GPosing = true;
        var unsound = Apply(f, new EnvironmentRecord(new EnvironmentTime(2000, 1), null, [], false));
        Assertions.Check(unsound.Applied == WorldParts.None && unsound.Notes.Count == 1 && (f.Log.Count, f.Plan, f.Baseline.Touched, Text(f.Now)) == before,
            "env apply: a record that isn't sound releases nothing");
        var empty = Apply(f, new EnvironmentRecord(null, null, [], false));
        Assertions.Check(empty.Applied == WorldParts.None && empty.Notes.Count == 0 && (f.Log.Count, f.Plan, f.Baseline.Touched, Text(f.Now)) == before,
            "env apply: a record holding nothing releases nothing");
    }
}
