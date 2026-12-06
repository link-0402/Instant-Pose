using System.Numerics;
using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// Light textures (P9.7, Ktisis's gobos): Ktisis's <c>gobos.csv</c> as shipped reads to its 88 textures, and the reader takes blank lines, CRLF
/// and LF, the header and odd lines without stopping; a path is printable ASCII ending in .tex; only spot and flat lights take one. On a fake
/// game (<see cref="LightList"/>): a texture the light holds is released before the next is set and a clear releases it; everything is checked
/// before the game is touched (point and world lights, a bad path, a file the game lacks, the texture functions missing), so a refused
/// replace keeps the old texture; a shape change to point or world releases it before the write; a load gives the saved texture. Records:
/// the texture round-trips, a record without it (an older file) reads as none, and one that can't be used is refused; presets keep it.
/// </summary>
internal static class GoboScenarios
{
    public static void Run()
    {
        Scenarios.Run(ShippedList);
        Scenarios.Run(ReaderTakesOddText);
        Scenarios.Run(PathChecks);
        Scenarios.Run(ReleaseBeforeReplace);
        Scenarios.Run(Clear);
        Scenarios.Run(RefusalsTouchNothing);
        Scenarios.Run(ShapeChangeReleases);
        Scenarios.Run(LoadGivesTexture);
        Scenarios.Run(CloneKeepsIt);
        Scenarios.Run(PollHandsItOver);
        Scenarios.Run(PollBounded);
        Scenarios.Run(PollStops);
        Scenarios.Run(RecordsCarryIt);
        Scenarios.Run(PresetsKeepIt);
    }

    private const string Arch = "bgcommon/hou/indoor/general/0954/texture/fun_b0_m0954_0d_i.tex";
    private const string Disco = "bg/ex3/01_nvt_n4/twn/n4t2/texture/n4t2_a0_lite1_d.tex";

    /// <summary>A game holding lights and their textures; every texture call in order, and any call the list should never make.</summary>
    private sealed class FakeGame : ILightGame
    {
        public readonly Dictionary<nint, LightValues> Live = [];
        public readonly Dictionary<nint, string> Textures = [];
        public readonly Dictionary<nint, byte> States = [];
        public readonly HashSet<string> Files = [Arch, Disco];
        public readonly List<string> Calls = [];
        public readonly List<string> Violations = [];
        public string? Unavailable;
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

        public LightRead? Read(nint address) => Live.TryGetValue(address, out var values) ? new LightRead(values, 0, true) : null;

        public bool Write(nint address, LightValues values, LightFields fields)
        {
            if (!Live.TryGetValue(address, out var now))
                return false;
            Calls.Add($"write {fields}");
            Live[address] = now.With(values, fields);
            return true;
        }

        public bool SetVisible(nint address, bool visible) => Live.ContainsKey(address);

        public void Destroy(nint address)
        {
            Live.Remove(address);
            Textures.Remove(address);
        }

        public nint CameraSlot(int index) => 0;

        public string? CameraLightOff(int index, CameraLightMethod method) => null;

        public WorldWalk WalkWorld() => WorldWalk.Empty;

        public bool SetWorldVisible(nint address, bool visible) => false;

        public bool FileExists(string path) => Files.Contains(path);

        public string? TextureUnavailable => Unavailable;

        public string? SetTexture(nint address, string path)
        {
            if (!Live.TryGetValue(address, out var values))
            {
                Violations.Add("set on a light that isn't there");
                return "gone";
            }
            if (!GoboPaths.Takes(values.LightShape))
                Violations.Add($"set on shape {values.LightShape}");
            if (Textures.ContainsKey(address))
            {
                // The game's setter would leak the texture held.
                Violations.Add("set over a texture still held");
                return "The light still holds a texture.";
            }
            Calls.Add($"texture-set {path}");
            Textures[address] = path;
            States[address] = (byte)LightTextureState.Loading;
            return null;
        }

        public bool ClearTexture(nint address)
        {
            if (!Live.ContainsKey(address))
                return false;
            Calls.Add("texture-clear");
            Textures.Remove(address);
            States[address] = (byte)LightTextureState.None;
            return true;
        }

        public LightTextureRead? ReadTexture(nint address) => Live.ContainsKey(address)
            ? new LightTextureRead(Textures.ContainsKey(address) ? 0x5000 : 0, States.GetValueOrDefault(address, (byte)LightTextureState.None), 0)
            : null;

        /// <summary>The <c>UpdateRender</c> calls per light; the texture reads <see cref="LoadedState"/> once a light has had <see cref="LoadsAfter"/>.</summary>
        public readonly Dictionary<nint, int> Updates = [];
        public int LoadsAfter = int.MaxValue;
        public byte LoadedState = (byte)LightTextureState.Loaded;
        public bool ThrowUpdate;

        public bool UpdateRender(nint address)
        {
            if (!Live.ContainsKey(address))
            {
                Violations.Add("UpdateRender on a light that isn't there");
                return false;
            }
            if (ThrowUpdate)
                throw new InvalidOperationException("update failed");
            if (States.GetValueOrDefault(address) != (byte)LightTextureState.Loading)
                Violations.Add("UpdateRender on a light whose texture isn't loading");
            Updates[address] = Updates.GetValueOrDefault(address) + 1;
            if (Updates[address] >= LoadsAfter)
                States[address] = LoadedState;
            return true;
        }
    }

    private static (FakeGame Game, LightList Lights, LightView Light) Spot(uint shape = (uint)LightShapeId.SpotLight)
    {
        var game = new FakeGame();
        var lights = new LightList(game);
        var light = lights.Add(shape).Light ?? throw new InvalidOperationException("no light");
        return (game, lights, light);
    }

    static void ShippedList()
    {
        var catalog = GoboCatalog.Load();
        Assertions.Check(catalog.Entries.Count == 88, $"list: Ktisis's gobos.csv holds 88 textures ({catalog.Entries.Count})");
        Assertions.Check(catalog.Entries[0] == new GoboEntry(Arch, "Cracked Arch Window") && catalog.Entries[^1].Name == "Two Panes",
            "list: in the file's order, the header skipped, names as written");
        Assertions.Check(catalog.Entries.All(entry => GoboPaths.Problem(entry.Path) == null && entry.Name.Length > 0 && !entry.Name.Contains('\r')),
            "list: every path a texture path, every name kept without its line ending");
        Assertions.Check(catalog.Entries.Select(entry => entry.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 88, "list: no path twice");
        Assertions.Check(catalog.Find(Disco)?.Name == "Disco Ball" && catalog.Name("bg/x/unlisted_one.tex") == "unlisted_one", "list: a name by path, else the file's name");
        Assertions.Check(catalog.Search("disco").Single().Path == Disco && catalog.Search("N4T2_A0").Count() == 2 && catalog.Search("  ").Count() == 88,
            "list: searched by name or path, case ignored; an empty search keeps all");
    }

    static void ReaderTakesOddText()
    {
        const string lines = "path,name\r\n\r\n" + Arch + ",Cracked Arch Window\r\n   \r\n" + Disco + ", Disco, Ball \r\n\r\nnot a path\r\nbg/a.dds,Wrong kind\r\n"
                             + "bg/b.tex\r\n" + Arch + ",Again\r\n\r\n";
        var crlf = GoboCatalog.Parse(lines);
        Assertions.Check(crlf.Count == 4, $"reader: blank lines, the header and lines that aren't texture paths skipped, the rest kept ({crlf.Count})");
        Assertions.Check(crlf[1] == new GoboEntry(Disco, "Disco, Ball") && crlf[2] == new GoboEntry("bg/b.tex", "b"),
            "reader: split at the first comma, trimmed; a line without a name named by its file");
        Assertions.Check(GoboCatalog.Parse(lines.Replace("\r\n", "\n")).SequenceEqual(crlf), "reader: LF reads as CRLF does");
        Assertions.Check(new GoboCatalog(crlf).Entries.Count == 3 && new GoboCatalog(crlf).Find(Arch)?.Name == "Cracked Arch Window",
            "reader: a path listed twice kept once, the first");
        Assertions.Check(GoboCatalog.Parse(string.Empty).Count == 0 && GoboCatalog.Parse("\n\n\r\n").Count == 0, "reader: nothing, or only blank lines, reads as no texture");
    }

    static void PathChecks()
    {
        Assertions.Check(GoboPaths.Problem(Arch) == null && GoboPaths.Problem("bg/A.TEX") == null, "path: a game texture path passes, .tex in any case");
        foreach (var bad in new[] { null, "", "bg/a.dds", "bg/a.tex\0", "bg/a\0.tex", "bg/ä.tex", "bg/a\n.tex", " bg/a.tex", "bg/a.tex ", "tex", new string('a', 252) + ".tex" })
            Assertions.Check(GoboPaths.Problem(bad) != null, $"path: '{bad?.Replace("\0", "\\0")}' refused");
        Assertions.Check(GoboPaths.Problem(new string('a', 251) + ".tex") == null, "path: 255 characters pass");
        Assertions.Check(GoboPaths.Takes((uint)LightShapeId.SpotLight) && GoboPaths.Takes((uint)LightShapeId.FlatLight), "shape: spot and flat take one");
        foreach (var shape in new uint[] { 0, 1, 2, 5, 6 })
            Assertions.Check(!GoboPaths.Takes(shape), $"shape {shape}: takes none");
    }

    static void ReleaseBeforeReplace()
    {
        var (game, lights, light) = Spot();
        Assertions.Check(lights.SetGobo(light.Id, Arch) == null && game.Calls.SequenceEqual([$"texture-set {Arch}"]), "set: a light holding nothing is set with no release");
        Assertions.Check(lights.Find(light.Id)?.Gobo == Arch && lights.ReadGobo(light.Id) is { State: (byte)LightTextureState.Loading, Handle: not 0 }, "set: kept, and loading");
        game.Calls.Clear();
        Assertions.Check(lights.SetGobo(light.Id, Disco) == null && game.Calls.SequenceEqual(["texture-clear", $"texture-set {Disco}"]),
            $"replace: the texture held released before the next is set ({string.Join(", ", game.Calls)})");
        Assertions.Check(lights.Find(light.Id)?.Gobo == Disco && game.Textures[light.Address] == Disco, "replace: the new one kept");
        Assertions.Check(game.Violations.Count == 0, $"replace: the setter never ran over a texture held ({string.Join(", ", game.Violations)})");
        var (flatGame, flatLights, flat) = Spot((uint)LightShapeId.FlatLight);
        Assertions.Check(flatLights.SetGobo(flat.Id, Arch) == null && flatGame.Textures[flat.Address] == Arch, "set: a flat light takes one");
    }

    static void Clear()
    {
        var (game, lights, light) = Spot();
        lights.SetGobo(light.Id, Arch);
        game.Calls.Clear();
        Assertions.Check(lights.ClearGobo(light.Id) == null && game.Calls.SequenceEqual(["texture-clear"]), "clear: released once");
        Assertions.Check(lights.Find(light.Id)?.Gobo == null && lights.ReadGobo(light.Id) is { Handle: 0, State: (byte)LightTextureState.None }, "clear: none held, the state none");
        game.Calls.Clear();
        Assertions.Check(lights.SetGobo(light.Id, Disco) == null && game.Calls.SequenceEqual([$"texture-set {Disco}"]), "clear: the next set has nothing to release");
        game.InGPose = false;
        Assertions.Check(lights.ClearGobo(light.Id) == LightList.NotInGPose && game.Textures.ContainsKey(light.Address), "clear: refused outside GPose");
        game.InGPose = true;
        Assertions.Check(lights.ClearGobo(99) != null, "clear: an unknown light refused");
    }

    static void RefusalsTouchNothing()
    {
        foreach (var shape in new[] { LightShapeId.PointLight, LightShapeId.WorldLight })
        {
            var (game, lights, light) = Spot((uint)shape);
            Assertions.Check(lights.SetGobo(light.Id, Arch) == GoboPaths.ShapeRefused && game.Calls.Count == 0 && game.Textures.Count == 0, $"{shape}: refused, the game untouched");
        }
        var (g, list, spot) = Spot();
        list.SetGobo(spot.Id, Arch);
        g.Calls.Clear();
        Assertions.Check(list.SetGobo(spot.Id, "bg/a.dds") != null, "a path that isn't a texture: refused");
        Assertions.Check(list.SetGobo(spot.Id, "bg/missing.tex") is { } missing && missing.Contains("Game file not found", StringComparison.Ordinal), "a file the game lacks: refused");
        g.Unavailable = "Textures are off.";
        Assertions.Check(list.SetGobo(spot.Id, Disco) == "Textures are off.", "the texture functions not found: refused");
        g.Unavailable = null;
        g.InGPose = false;
        Assertions.Check(list.SetGobo(spot.Id, Disco) == LightList.NotInGPose, "outside GPose: refused");
        g.InGPose = true;
        Assertions.Check(list.SetGobo(99, Disco) != null, "an unknown light: refused");
        Assertions.Check(g.Calls.Count == 0 && g.Textures[spot.Address] == Arch && list.Find(spot.Id)?.Gobo == Arch,
            $"a refused replace releases nothing: the old texture kept ({string.Join(", ", g.Calls)})");
        g.Live.Remove(spot.Address);
        Assertions.Check(list.SetGobo(spot.Id, Disco) != null && list.Count == 0 && g.Calls.Count == 0, "a light gone by itself: forgotten, nothing called");
    }

    static void ShapeChangeReleases()
    {
        var (game, lights, light) = Spot();
        lights.SetGobo(light.Id, Arch);
        game.Calls.Clear();
        var flat = lights.Read(light.Id)!.Value.Values with { LightShape = (uint)LightShapeId.FlatLight };
        Assertions.Check(lights.Set(light.Id, flat, LightFields.LightShape) == null && game.Calls.SequenceEqual([$"write {LightFields.LightShape}"]) &&
                         lights.Find(light.Id)?.Gobo == Arch,
            "spot to flat: the texture stays");
        game.Calls.Clear();
        var point = flat with { LightShape = (uint)LightShapeId.PointLight };
        Assertions.Check(lights.Set(light.Id, point, LightFields.LightShape) == null && game.Calls.SequenceEqual(["texture-clear", $"write {LightFields.LightShape}"]),
            $"flat to point: the texture released before the shape is written ({string.Join(", ", game.Calls)})");
        Assertions.Check(lights.Find(light.Id)?.Gobo == null && game.Textures.Count == 0, "flat to point: none held after");
        game.Calls.Clear();
        Assertions.Check(lights.Set(light.Id, point with { Intensity = 3 }, LightFields.Intensity) == null && game.Calls.SequenceEqual([$"write {LightFields.Intensity}"]),
            "another field: no texture call");
    }

    static void LoadGivesTexture()
    {
        var game = new FakeGame();
        var lights = new LightList(game);
        var spot = LightDefaults.For((uint)LightShapeId.SpotLight)!.Value;
        var (light, problem) = lights.Load(spot, false, "Key", Arch);
        Assertions.Check(problem == null && light is { Hidden: true, Label: "Key", Gobo: Arch } && game.Textures[light.Address] == Arch,
            "load: the light made, off as saved, with its texture");
        var (missing, why) = lights.Load(spot, true, null, "bg/missing.tex");
        Assertions.Check(missing is { Gobo: null } && why != null && lights.Count == 2, "load: a texture the game lacks: the light made without it, with why");
        var (point, refused) = lights.Load(LightDefaults.For((uint)LightShapeId.PointLight)!.Value, true, null, Arch);
        Assertions.Check(point != null && refused == GoboPaths.ShapeRefused && !game.Textures.ContainsKey(point.Address), "load: a point light given a texture is made without it");
        Assertions.Check(game.Violations.Count == 0, "load: no setter misuse");
    }

    static void CloneKeepsIt()
    {
        var (game, lights, light) = Spot();
        lights.SetGobo(light.Id, Disco);
        var (copy, problem) = lights.Clone(light.Id);
        Assertions.Check(problem == null && copy is { Gobo: Disco } && copy.Address != light.Address && game.Textures[copy.Address] == Disco && game.Textures[light.Address] == Disco,
            "clone: the copy gets the source's texture, the source keeps its own");
        var (plain, _) = lights.Clone(lights.Add((uint)LightShapeId.SpotLight).Light!.Id);
        Assertions.Check(plain is { Gobo: null } && !game.Textures.ContainsKey(plain.Address), "clone: a light without one makes a copy without one");
        game.Files.Remove(Disco);
        var (missing, why) = lights.Clone(light.Id);
        Assertions.Check(missing is { Gobo: null } && why != null && why.Contains("Game file not found", StringComparison.Ordinal),
            "clone: a texture that can't be set leaves the copy made without it, with why, as a load does");
        Assertions.Check(game.Violations.Count == 0, "clone: no setter misuse");
    }

    /// <summary>A spot light with a texture set at time 0, on a list whose clock the test moves.</summary>
    private static (FakeGame Game, LightList Lights, LightView Light, List<string> Warnings, Action<long> At) Polled(bool poll = true)
    {
        var game = new FakeGame();
        var warnings = new List<string>();
        long now = 0;
        var lights = new LightList(game, warnings.Add, () => now);
        var light = lights.Add((uint)LightShapeId.SpotLight).Light!;
        lights.SetGobo(light.Id, Arch, poll);
        return (game, lights, light, warnings, time => now = time);
    }

    static void PollHandsItOver()
    {
        var (game, lights, light, warnings, at) = Polled();
        game.LoadsAfter = 3;
        for (var tick = 1; tick <= 6; tick++)
        {
            at(tick * 16);
            lights.Step();
        }
        Assertions.Check(game.Updates.GetValueOrDefault(light.Address) == 3 && lights.ReadGobo(light.Id)?.State == (byte)LightTextureState.Loaded,
            $"poll: UpdateRender each tick while loading, none once loaded ({game.Updates.GetValueOrDefault(light.Address)})");
        Assertions.Check(warnings.Count == 0 && game.Violations.Count == 0, $"poll: no warning, never on a light not loading ({string.Join(", ", game.Violations)})");

        var (failing, failLights, failed, _, failAt) = Polled();
        failing.LoadsAfter = 1;
        failing.LoadedState = (byte)LightTextureState.Failed;
        for (var tick = 1; tick <= 4; tick++)
        {
            failAt(tick);
            failLights.Step();
        }
        Assertions.Check(failing.Updates.GetValueOrDefault(failed.Address) == 1, "poll: stops once the state reads failed");

        var (quiet, quietLights, unpolled, _, quietAt) = Polled(poll: false);
        quietAt(100);
        quietLights.Step();
        Assertions.Check(!quiet.Updates.ContainsKey(unpolled.Address) && quietLights.Find(unpolled.Id)?.Gobo == Arch, "poll off (the Bridge's check): the texture is set, no UpdateRender");
    }

    static void PollBounded()
    {
        var (game, lights, light, warnings, at) = Polled();
        at(LightList.GoboPollLimit);
        lights.Step();
        Assertions.Check(game.Updates.GetValueOrDefault(light.Address) == 1 && warnings.Count == 0, "bound: still asked at the limit");
        at(LightList.GoboPollLimit + 1);
        lights.Step();
        at(LightList.GoboPollLimit + 500);
        lights.Step();
        Assertions.Check(game.Updates.GetValueOrDefault(light.Address) == 1, "bound: past the limit no more calls");
        Assertions.Check(warnings.Count == 1 && warnings[0].Contains("still loads after 10 s", StringComparison.Ordinal) && warnings[0].Contains(Arch, StringComparison.Ordinal),
            $"bound: one warning naming the texture ({string.Join(" | ", warnings)})");
        Assertions.Check(lights.Find(light.Id)?.Gobo == Arch && game.Textures[light.Address] == Arch, "bound: the texture is kept as set");
        lights.SetGobo(light.Id, Disco);
        at(LightList.GoboPollLimit + 600);
        lights.Step();
        Assertions.Check(game.Updates.GetValueOrDefault(light.Address) == 2, "bound: a new texture starts its own poll");
    }

    static void PollStops()
    {
        var (game, lights, light, _, at) = Polled();
        lights.ClearGobo(light.Id);
        // The fake leaves a cleared light holding none; the call would mark it loaded.
        at(10);
        lights.Step();
        Assertions.Check(!game.Updates.ContainsKey(light.Address) && game.Violations.Count == 0, "stops: a clear ends it");

        var (thrown, thrownLights, broken, warnings, thrownAt) = Polled();
        thrown.ThrowUpdate = true;
        thrownAt(10);
        thrownLights.Step();
        thrown.ThrowUpdate = false;
        thrownAt(20);
        thrownLights.Step();
        Assertions.Check(!thrown.Updates.ContainsKey(broken.Address) && warnings.Count == 1 && warnings[0].Contains("update failed", StringComparison.Ordinal),
            "stops: a call that throws ends it with a warning");

        var (outside, outsideLights, left, _, outsideAt) = Polled();
        outside.InGPose = false;
        outsideAt(10);
        outsideLights.Step();
        Assertions.Check(!outside.Updates.ContainsKey(left.Address) && outsideLights.Count == 0, "stops: out of GPose the lights go, nothing asked");

        var (gone, goneLights, lost, _, goneAt) = Polled();
        gone.Live.Remove(lost.Address);
        goneAt(10);
        goneLights.Step();
        Assertions.Check(gone.Violations.Count == 0 && goneLights.Count == 0, "stops: a light gone by itself is never asked");
    }

    static void RecordsCarryIt()
    {
        var spot = LightDefaults.For((uint)LightShapeId.SpotLight)!.Value with { Position = new Vector3(1, 2, 3) };
        var record = LightRecords.From("Key", spot, true, CameraAnchor.None, Vector3.Zero, Arch);
        Assertions.Check(record.Gobo == Arch && LightRecords.Problem(record) == null, "record: made with the light's texture");
        var json = LightRecords.Write(record);
        Assertions.Check((string?)json[LightRecords.GoboKey] == Arch, "record: written as Gobo");
        Assertions.Check(LightRecords.Read(JsonNode.Parse(json.ToJsonString()), out var problem) is { } back && back == record, $"record: read back with it ({problem})");
        var plain = LightRecords.Write(record with { Gobo = null });
        Assertions.Check(plain.ContainsKey(LightRecords.GoboKey) && plain[LightRecords.GoboKey] == null, "record: none written as null");
        plain.Remove(LightRecords.GoboKey);
        Assertions.Check(LightRecords.Read(JsonNode.Parse(plain.ToJsonString()), out _) is { Gobo: null } older && older.Name == "Key",
            "record: an older file without the key reads as none, at the same version");

        string? Refused(JsonNode? gobo, LightShapeId shape = LightShapeId.SpotLight)
        {
            var spoilt = LightRecords.Write(record with { Values = record.Values with { LightShape = (uint)shape } });
            spoilt[LightRecords.GoboKey] = gobo;
            return LightRecords.Read(JsonNode.Parse(spoilt.ToJsonString()), out var why) == null ? why : null;
        }
        Assertions.Check(Refused("bg/a.dds") != null && Refused("") != null && Refused("bg/ä.tex") != null && Refused(5) != null && Refused(new JsonArray()) != null,
            "record: a texture that isn't a texture path, or isn't text, refused");
        Assertions.Check(Refused(Arch, LightShapeId.PointLight)?.Contains("Only spot and flat lights", StringComparison.Ordinal) == true && Refused(Arch, LightShapeId.WorldLight) != null,
            "record: a point or world light with a texture refused");
        Assertions.Check(Refused(Arch, LightShapeId.FlatLight) == null && Refused(null, LightShapeId.PointLight) == null, "record: a flat light with one, a point light without, read");
        Assertions.Check(LightRecords.Problem(record with { Values = spot with { LightShape = (uint)LightShapeId.PointLight } }) == GoboPaths.ShapeRefused,
            "record: the same refusal before a save");
    }

    static void PresetsKeepIt()
    {
        var game = new FakeGame();
        var lights = new LightList(game);
        var made = lights.Add((uint)LightShapeId.FlatLight).Light!;
        lights.SetGobo(made.Id, Disco);
        var view = lights.Find(made.Id)!;
        var record = LightRecords.From("Slide", lights.Read(made.Id)!.Value.Values, true, CameraAnchor.None, Vector3.Zero, view.Gobo);
        var store = new LightPresetStore(null);
        Assertions.Check(store.Save(record) == null && store.Find("slide")?.Gobo == Disco, "preset: saved with its texture");
        var saved = LightRecords.Read(JsonNode.Parse(LightRecords.Write(store.Find("slide")!).ToJsonString()), out _)!;
        var other = new FakeGame();
        var otherLights = new LightList(other);
        var (loaded, problem) = otherLights.Load(LightRecords.Place(saved, null)!.Value, saved.Visible, gobo: saved.Gobo);
        Assertions.Check(problem == null && loaded is { Gobo: Disco } && other.Textures[loaded.Address] == Disco, "preset: loaded in another session with its texture");
        Assertions.Check(store.Save(record with { Name = "Bad", Gobo = "bg/a.dds" }) != null && store.Find("bad") == null, "preset: a bad texture isn't kept");
    }
}
