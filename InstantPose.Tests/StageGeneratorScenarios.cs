using System.Numerics;
using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The stage generator (step 3 of "stages for any duty"): the exclusions file read and checked; a duty layout saved as JSON reads back the same;
/// the reader's timelines by slot (from the fixtures, which the reader wrote: <c>tools/stage-layout</c> on the game's files, 2026-12-14);
/// lights converted as the game builds them; layers on by default or as asked, duplicates and exclusions left out after the layer filter;
/// the start from the player pop range, else the median; Beyond the Stars generated matches its curated file but for the named overrides;
/// The Final Day built; the generator reads a zone once, in the background. Set <c>INSTANTPOSE_STAGE_SUMMARY=1</c> to print each fixture's
/// generated stage in summary.
/// </summary>
internal static class StageGeneratorScenarios
{
    public static void Run()
    {
        Scenarios.Run(ExcludesRead);
        Scenarios.Run(LayoutJsonRoundTrips);
        Scenarios.Run(TimelinesBySlot);
        Scenarios.Run(LightsConverted);
        Scenarios.Run(LayersDuplicatesAndExclusions);
        Scenarios.Run(StartFallsBackToMedian);
        Scenarios.Run(BeyondTheStarsMatchesCurated);
        Scenarios.Run(FinalDayBuilt);
        Scenarios.Run(GeneratorReadsOnce);
        Scenarios.Run(GeneratorBuildsLayerSets);
        Scenarios.Run(KeysStableAcrossLayers);
        if (Environment.GetEnvironmentVariable("INSTANTPOSE_STAGE_SUMMARY") == "1")
            foreach (var name in new[] { "tt1013", "tt997" })
                Console.WriteLine(Describe(StageBuilder.Build(Layout(name), StageExcludes.Load())));
    }

    /// <summary>A fixture layout by name (<c>Data/Stages/&lt;name&gt;.json</c>).</summary>
    public static StageLayout Layout(string name) => StageLayoutJson.Read(Text(name));

    private static string Text(string name)
    {
        using var stream = typeof(StageGeneratorScenarios).Assembly.GetManifestResourceStream($"InstantPose.Tests.StageLayout.{name}.json")
            ?? throw new InvalidOperationException($"the fixture {name} isn't embedded");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static bool Near(Vector3 a, Vector3 b, float within = 1e-3f) => Vector3.Distance(a, b) < within;

    private static void Refused(Action action, string what)
    {
        try
        {
            action();
            Assertions.Fail(what);
        }
        catch (InvalidDataException)
        {
            Assertions.Check(true, what);
        }
    }

    private static StageLayoutInstance At(StageInstanceKind kind, string path, float x, float y = 0f) =>
        new(kind, 1, path, new Vector3(x, y, 0f), Quaternion.Identity, Vector3.One);

    static void ExcludesRead()
    {
        var excludes = StageExcludes.Load();
        Assertions.Check(excludes.Global.Count >= 1 && excludes.Zones.ContainsKey("bg/ex4/04_uvs_u5/evt/u5e1"), "excludes: the embedded file reads, with u5e1's patterns");
        Assertions.Check(excludes.Match("bg/ex4/04_uvs_u5/evt/u5e1/", "bg/ex4/04_uvs_u5/shared/for_vfx/SGVF_U5F1_B2460.sgb") is { Pattern: "sgvf_u5f1_b2460" }
                         && excludes.Match("bg/ex4/04_uvs_u5/fld/u5fb/", "bg/ex4/04_uvs_u5/shared/for_vfx/sgvf_u5f1_b2460.sgb") == null,
            "excludes: a zone's pattern holds in that zone only, case ignored");
        Assertions.Check(excludes.Match("bg/any/", "bgcommon/world/btl/shared/for_vfx/sgvf_w_btl_b1879.sgb") != null
                         && excludes.Match("bg/any/", "bgcommon/world/evt/shared/for_vfx/sgvf_w_evt_0150.sgb") != null,
            "excludes: the global battle and event markers in any zone");
        Assertions.Check(excludes.Match("bg/x/", "bg/ex4/04_uvs_u5/fld/u5fb/bgparts/u5fb_a0_col01.mdl") is { Expression: not null }
                         && excludes.Match("bg/x/", "bg/ex4/04_uvs_u5/fld/u5fb/bgparts/U5FB_A0_COL.MDL") != null
                         && excludes.Match("bg/x/", "bg/ffxiv/x/collision/a.mdl") != null
                         && excludes.Match("bg/x/", "bg/ex4/04_uvs_u5/fld/u5fb/bgparts/u5fb_a0_column01.mdl") == null
                         && excludes.Match("bg/x/", "bg/ex4/04_uvs_u5/fld/u5fb/bgparts/u5fb_a0_col01_b.mdl") == null,
            "excludes: collision meshes by folder or by a _col name (a regex), not a column");
        Refused(() => StageExcludes.Parse("""{ "version": 1, "global": [{ "regex": "_col(\\d.mdl", "why": "broken" }] }"""), "excludes: a regex that doesn't read refused");
        Assertions.Check(StageCatalog.Load().Scenes.All(scene => scene.Id != "exclude") && StageCatalog.Load().Problem == null, "excludes: the file isn't read as a stage");
        Refused(() => StageExcludes.Parse("""{ "version": 2 }"""), "excludes: another version refused");
        Refused(() => StageExcludes.Parse("""{ "version": 1.5 }"""), "excludes: a version that isn't an integer refused as bad data");
        Refused(() => StageExcludes.Parse("""{ "version": 1, "global": ["b2460"] }"""), "excludes: a pattern that isn't an object refused as bad data");
        Refused(() => StageExcludes.Parse("""{ "version": 1, "zones": [7] }"""), "excludes: a zone that isn't an object refused as bad data");
        Refused(() => StageExcludes.Parse("""{ "version": 1, """), "excludes: JSON that doesn't parse refused as bad data");
        Refused(() => StageExcludes.Parse("""{ "version": 1, "global": [{ "pattern": "b24", "why": "short" }] }"""), "excludes: a pattern under 4 characters refused");
        Refused(() => StageExcludes.Parse("""{ "version": 1, "global": [{ "pattern": "b2460" }] }"""), "excludes: a pattern without why refused");
        Refused(() => StageExcludes.Parse("""{ "version": 1, "zones": [{ "bg": "chara/x/", "patterns": [] }] }"""), "excludes: a zone outside bg/ refused");
        Refused(() => StageExcludes.Parse("""{ "version": 1, "zones": [{ "bg": "bg/x/", "patterns": [] }, { "bg": "bg/x", "patterns": [] }] }"""), "excludes: a zone listed twice refused");
    }

    static void LayoutJsonRoundTrips()
    {
        foreach (var name in new[] { "tt1013", "tt997" })
        {
            var text = Text(name).Replace("\r\n", "\n", StringComparison.Ordinal);
            Assertions.Check(StageLayoutJson.Write(StageLayoutJson.Read(text)) == text, $"layout: {name} written again reads the same");
        }
        Refused(() => StageLayoutJson.Read("""{ "version": 9 }"""), "layout: another version refused");
    }

    static void TimelinesBySlot()
    {
        // The slot block's ids, mapped to the table's names: the game's PlayTimeline order (the vault's u5e1 slots), not the file's string order.
        var groups = Layout("tt1013").Groups.ToDictionary(group => Path.GetFileNameWithoutExtension(group.Path), group => string.Join(", ", group.Timelines.Select(timeline => $"{timeline.Slot} {timeline.Name}")));
        Assertions.Check(groups.GetValueOrDefault("sgbg_u5e1_a0_gmc01") == "0 floor_on, 1 floor_on_a, 2 floor_off, 3 floor_off_a", $"timelines: gmc01 ({groups.GetValueOrDefault("sgbg_u5e1_a0_gmc01")})");
        Assertions.Check(groups.GetValueOrDefault("sgbg_u5e1_a1_flor1") == "0 on_event_floor1, 1 off_event_floor1", $"timelines: flor1 ({groups.GetValueOrDefault("sgbg_u5e1_a1_flor1")})");
        Assertions.Check(groups.GetValueOrDefault("sgvf_u5f1_b2460") == "0 frame_off, 1 frame_off_a, 2 frame_on", $"timelines: b2460 by slot, not string order ({groups.GetValueOrDefault("sgvf_u5f1_b2460")})");
        var scene = StageBuilder.Build(Layout("tt1013"), StageExcludes.Load());
        var gmc01 = scene.Groups.Single(group => group.Path.EndsWith("gmc01.sgb", StringComparison.Ordinal));
        Assertions.Check(gmc01.Timelines is { } states && string.Join(", ", states.Select(timeline => $"{timeline.Slot} {timeline.Name}")) == "0 floor_on, 2 floor_off",
            "timelines: a generated group lists its slots as animated states, the battle-burst _a ones left out (kept in the layout)");
    }

    static void LightsConverted()
    {
        var scene = StageBuilder.Build(Layout("tt1013"), StageExcludes.Load());
        var overhead = scene.Lights.Single(light => Near(light.Position, new Vector3(100f, 191.3802f, 59.32044f)) && light.Color.Z > 200f);
        Assertions.Check(overhead is { Shape: (uint)LightShapeId.SpotLight, FalloffType: 0, FalloffFactor: 1f, Intensity: 1f, SpotAngle: 50f, AngularFalloff: 20f, Specular: true }
                         && Near(overhead.Color, new Vector3(178.3f, 175.17f, 225f), 0.1f) && overhead.Range == StageBuilder.MaxRange,
            $"lights: the overhead spot, linear, its range the game's (51 x 225)^1 = 11475 held to 500 ({overhead.Color}, {overhead.Range})");
        var side = scene.Lights.Single(light => Near(light.Position, new Vector3(254.4274f, 7.6759f, 96.20413f)));
        Assertions.Check(side is { FalloffType: 1, FalloffFactor: 3f, SpotAngle: 40f, AngularFalloff: 20f, Specular: false }
                         && Near(side.Color, new Vector3(6400f, 1663f, 1957f), 1.5f) && Math.Abs(side.Range - 329.85f) < 0.1f,
            $"lights: the side spot, quadratic, factor 3, range (51 x 6400 / 3)^(1/2) ({side.Color}, {side.Range})");
        var point = scene.Lights.Single(light => light.Shape == (uint)LightShapeId.PointLight);
        Assertions.Check(point is { FalloffType: 1 } && Near(point.Color, new Vector3(2.25f), 1e-3f) && Math.Abs(point.Range - MathF.Sqrt(51f * 2.25f)) < 1e-3f
                         && Near(point.Position, new Vector3(100f, -49f, 100f)), "lights: env_location's point light");
        Assertions.Check(scene.Lights.All(light => light.Values(Vector3.Zero).Problem(LightFields.All) == null), "lights: every converted light writes");
        Assertions.Check(StageBuilder.Light(new StageLayoutLight("Plane", 255, 255, 255, 1f, 1f, 1f, 45f, 0.5f, true), default, "x", 0) == null
                         && StageBuilder.Light(new StageLayoutLight("Spot", 255, 255, 255, float.NaN, 1f, 1f, 45f, 0.5f, true), default, "x", 0) == null
                         && StageBuilder.Light(new StageLayoutLight("Spot", 255, 0, 0, 2f, 3f, 0.5f, 45f, 0.5f, true), default, "x", 0) is { FalloffType: 2, FalloffFactor: 1f },
            "lights: a plane light and one that isn't finite are left out; attenuation 3 is cubic, the factor at least 1");
    }

    static void LayersDuplicatesAndExclusions()
    {
        var sky = At(StageInstanceKind.VFX, "bg/test/sky.avfx", 2f) with { Fade = [1f, 2f, 3f, 4f] };
        var layout = new StageLayout(5, "Test", "bg/test/zone/", null, [], [
            new StageLayoutLayer("planmap", "LVD_gimmick_00", 1, 0, [At(StageInstanceKind.BG, "bg/test/a.mdl", 1f)]),
            new StageLayoutLayer("bg", "battle_floor", 2, 0, [At(StageInstanceKind.BG, "bg/test/a.mdl", 1f), At(StageInstanceKind.SG, "bg/test/g.sgb", 2f), At(StageInstanceKind.BG, "bg/test/a.mdl", 1.0004f)]),
            new StageLayoutLayer("bg", "spring", 3, 12, [At(StageInstanceKind.BG, "bg/test/f.mdl", 3f)]),
            new StageLayoutLayer("bg", "CULLING", 4, 0, [At(StageInstanceKind.BG, "bg/test/c.mdl", 4f)]),
            new StageLayoutLayer("vfx", "VFX_001", 5, 0, [At(StageInstanceKind.VFX, "bg/test/marker_b9999.avfx", 0f), sky, At(StageInstanceKind.VFX, "bg/test/still.avfx", 3f) with { Fade = [0f, 0f, 0f, 0f] }]),
            new StageLayoutLayer("bg", "event_stage", 6, 0, [At(StageInstanceKind.BG, "bg/test/a.mdl", 1f), At(StageInstanceKind.Other, "", 5f) with { Type = "EventNPC" }]),
            new StageLayoutLayer("bg", "Event_Floor", 7, 0, [At(StageInstanceKind.BG, "bg/test/e.mdl", 6f)]),
            new StageLayoutLayer("bg", "n4fb_Collision_for_event", 8, 0, [At(StageInstanceKind.BG, "bg/test/k.mdl", 7f)]),
        ], null, [], []);
        var excludes = StageExcludes.Parse("""{ "version": 1, "zones": [{ "bg": "bg/test/zone/", "patterns": [{ "pattern": "marker_b9999", "why": "a test marker" }] }] }""");
        var scene = StageBuilder.Build(layout, excludes);
        var layers = scene.Layers!;
        Assertions.Check(layers.Select(layer => layer.DefaultOn).SequenceEqual([false, true, false, false, true, true, false, false])
                         && layers.Select(layer => layer.On).SequenceEqual([false, true, false, false, true, true, false, false]),
            "layers: LVD_, festival, culling, collision and an event_ twin of a battle_ layer (case ignored) off by default, the rest on");
        Assertions.Check(StageBuilder.DefaultOn(layout.Layers[6], [layout.Layers[6]]), "layers: an event_ layer without its battle_ twin stays on");
        Assertions.Check(scene.Models.Select(piece => (piece.Key, piece.Layer)).SequenceEqual([("a", 1)]) && scene.Groups.Select(piece => piece.Key).SequenceEqual(["g"]),
            "layers: a piece an off layer holds first still comes from the on layer that repeats it");
        Assertions.Check(layers[1] is { Instances: 3, Pieces: 2, Duplicates: 1 } && layers[5] is { Pieces: 0, Duplicates: 1 },
            "duplicates: the same piece within a millimetre, in the same layer or another, comes once");
        Assertions.Check(layers[4] is { Pieces: 2, Excluded: 1 } && scene.Vfx.Select(piece => piece.Key).SequenceEqual(["sky", "still"]),
            "exclusions: the zone's pattern left out and counted");
        Assertions.Check(scene.Vfx[0].Fade.SequenceEqual([2f, 1f, 3f, 4f]) && scene.Vfx[1].Fade.Length == 0,
            "vfx: the fade in the stage's order (near end first); all zero keeps the game's own");
        Assertions.Check(scene is { Id: "tt5", Territory: 5, Minute: null, Floor: null, Env: null, Plates.Length: 0 }, "generated: its id, no minute, floor, sky or plates");

        // Nested group files: those an exclude pattern holds are listed on their group, nothing left out.
        var nested = layout with
        {
            Envb = "bgcommon/env/test.envb",
            Groups = [new StageLayoutGroup("bg/test/g.sgb", [], ["bg/test/inner.sgb", "bgcommon/world/btl/shared/for_vfx/sgvf_w_btl_b1879.sgb", "bg/test/marker_b9999_x.sgb"])],
        };
        var withNested = StageBuilder.Build(nested, excludes);
        Assertions.Check(withNested.Groups.Single().NestedExcluded is ["bg/test/marker_b9999_x.sgb"] && withNested.Groups.Length == 1,
            "nested: the zone's pattern names a nested file on its group, the group kept (the global btl/ one counts with the global file only)");
        Assertions.Check(StageBuilder.Build(nested, StageExcludes.Load()).Groups.Single().NestedExcluded is ["bgcommon/world/btl/shared/for_vfx/sgvf_w_btl_b1879.sgb"],
            "nested: a global pattern too");
        Assertions.Check(withNested.Env is { Weather: 0, Likely: [] }, "sky: an envb without a WeatherRate row still gives a sky, the file's first section");
        var weathers = StageBuilder.Build(nested with { Weathers = [new StageLayoutWeather(2, 10), new StageLayoutWeather(7, 60), new StageLayoutWeather(4, 30), new StageLayoutWeather(0, 99)] }, excludes);
        Assertions.Check(weathers.Env is { Weather: 7, Likely: [7, 4, 2] }, "sky: the zone's weathers most likely first, 0 left out");

        var asked = StageBuilder.Build(layout, excludes, new HashSet<int> { 0, 2 });
        Assertions.Check(asked.Layers!.Select(layer => layer.On).SequenceEqual([true, false, true, false, false, false, false, false]) && asked.Models.Select(piece => piece.Key).SequenceEqual(["a", "f"])
                         && asked.Groups.Length == 0, "layers: an enabled set overrides the defaults");
    }

    static void StartFallsBackToMedian()
    {
        var layers = new[]
        {
            new StageLayoutLayer("bg", "a", 1, 0, [At(StageInstanceKind.BG, "bg/t/a.mdl", 0f, 1f), At(StageInstanceKind.BG, "bg/t/b.mdl", 10f, 2f), At(StageInstanceKind.SG, "bg/t/c.sgb", 100f, 3f),
                At(StageInstanceKind.PopRange, "", 50f) with { Pop = "NPC" }]),
        };
        var layout = new StageLayout(6, "Test", "bg/t/", null, [], layers, null, [], []);
        Assertions.Check(Near(StageBuilder.Build(layout, StageExcludes.None).Start, new Vector3(10f, 2f, 0f)), "start: without a player pop range, the pieces' median");
        var withPop = layout with { Layers = [layers[0], new StageLayoutLayer("planmap", "LVD_x", 2, 0, [At(StageInstanceKind.PopRange, "", 7f, 4f) with { Pop = "PC" }])] };
        Assertions.Check(Near(StageBuilder.Build(withPop, StageExcludes.None).Start, new Vector3(7f, 4f, 0f)), "start: the player pop range, even in a layer that is off");
    }

    /// <summary>
    /// u5e1 generated from its layout against the curated file: every difference is one of the overrides named here, and every named one shows.
    /// </summary>
    static void BeyondTheStarsMatchesCurated()
    {
        var generated = StageBuilder.Build(Layout("tt1013"), StageExcludes.Load());
        var curated = StageCatalog.Load().Find("u5e1")!;
        // The lines are compared as text: numbers in the invariant culture, whatever the machine's.
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        try
        {
            CompareWithCurated(generated, curated);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = culture;
        }
    }

    private static void CompareWithCurated(StageScene generated, StageScene curated)
    {
        // To two places, with no "-0" for a value that rounds to zero.
        static string N(float value) => MathF.Round(value, 2) is var rounded && rounded == 0f ? "0" : rounded.ToString("0.##");
        static string P(Vector3 v) => $"({N(v.X)}, {N(v.Y)}, {N(v.Z)})";
        // The turn as q or -q, whichever has W ≥ 0 (the same turn), so the reader's transform maths are compared and not the sign.
        static string Q(Quaternion q) => q.W < 0f ? Q(-q) : $"({N(q.X)}, {N(q.Y)}, {N(q.Z)}, {N(q.W)})";
        static string T(StageTransform transform) => $"{P(transform.Position)} turn {Q(transform.Rotation)} scale {P(transform.Scale)}";
        static string Stem(string path) => Path.GetFileNameWithoutExtension(path);
        static IEnumerable<string> Describe(StageScene scene) =>
        [
            $"name {scene.Name}", $"id {scene.Id}", $"territory {scene.Territory}", $"start {P(scene.Start)}", $"minute {scene.Minute?.ToString() ?? "none"}",
            $"env {scene.Env?.Path} {scene.Env?.Weather}",
            $"floor {(scene.Floor is { } floor ? $"{floor.Group} {floor.On}/{floor.Off}" : "none")}",
            .. scene.Groups.Select(piece => $"group {Stem(piece.Path)} {T(piece.Transform)}"),
            .. scene.Groups.Where(piece => piece.Timelines is { Length: > 0 }).Select(piece => $"timelines {Stem(piece.Path)} {string.Join(", ", piece.Timelines!.Select(timeline => $"{timeline.Slot} {timeline.Name}"))}"),
            .. scene.Models.Select(piece => $"model {Stem(piece.Path)} {T(piece.Transform)}"),
            .. scene.Vfx.Select(piece => $"vfx {Stem(piece.Path)} {T(piece.Transform)} fade {string.Join(",", piece.Fade)}"),
            .. scene.Plates.Select(piece => $"plate {Stem(piece.Path)} {P(piece.Transform.Position)}"),
            .. scene.Lights.Select(light => $"light {(light.Shape == (uint)LightShapeId.PointLight ? "point" : "spot")} falloff {light.FalloffType} x{light.FalloffFactor:0.##} {P(light.Position)} "
                + $"colour {P(light.Color)} cone {light.SpotAngle:0.##}/{light.AngularFalloff:0.##} specular {light.Specular} range {light.Range:0}"
                + (light.Shape == (uint)LightShapeId.PointLight ? "" : $" aim {P(Vector3.Transform(Vector3.UnitZ, light.Rotation))}")),
        ];
        var mine = Describe(generated).ToHashSet();
        var theirs = Describe(curated).ToHashSet();
        var differences = mine.Except(theirs).Select(line => $"+ {line}").Concat(theirs.Except(mine).Select(line => $"- {line}")).Order(StringComparer.Ordinal).ToList();

        // Each override: why, and the lines it explains (+ generated only, - curated only).
        var overrides = new (string Why, string[] Lines)[]
        {
            ("the name: the generator takes the duty's (ContentFinderCondition 798), the curated file the place's",
                ["+ name Endwalker", "- name Beyond the Stars"]),
            ("the id: tt<territory> for a generated scene", ["+ id tt1013", "- id u5e1"]),
            ("the minute: a generated scene leaves the time alone; the curated file locks midnight", ["+ minute none", "- minute 0"]),
            ("the floor switch: the curated file names gmc01's slots 0 and 2; a generated scene has none",
                ["+ floor none", "- floor gmc01 0/2"]),
            ("lsa02 lowered 0.02 in the curated file against the floor flicker (z-fighting with gmc01's ice01)",
                ["+ group sgbg_u5e1_a1_lsa02 (100, 0, 100) turn (0, 0, 0, 1) scale (1, 1, 1)", "- group sgbg_u5e1_a1_lsa02 (100, -0.02, 100) turn (0, 0, 0, 1) scale (1, 1, 1)"]),
            ("gmc01's animated states: the generator lists its plain slots (the _a battle bursts left out); the curated file only the floor switch",
                ["+ timelines sgbg_u5e1_a0_gmc01 0 floor_on, 2 floor_off"]),
            ("the dummy terrain plates (-64..64, collapsed meshes): always listed when a terrain exists; the curated file left them out",
                ["+ plate 0000 (-64, 0, -64)", "+ plate 0001 (64, 0, -64)", "+ plate 0002 (-64, 0, 64)", "+ plate 0003 (64, 0, 64)"]),
            ("the overhead spot's range: the game's formula gives 11475 m for a linear light, held to 500; the curated file set 250 by hand",
                ["+ light spot falloff 0 x1 (100, 191.38, 59.32) colour (178.3, 175.17, 225) cone 50/20 specular True range 500 aim (0, -0.98, 0.17)",
                 "- light spot falloff 0 x1 (100, 191.38, 59.32) colour (178.3, 175.2, 225) cone 50/20 specular True range 250 aim (0, -0.98, 0.17)"]),
            ("the side spot's colour: computed (1663.36, 1956.76), the curated file rounded to (1663, 1957)",
                ["+ light spot falloff 1 x3 (254.43, 7.68, 96.2) colour (6400, 1663.36, 1956.76) cone 40/20 specular False range 330 aim (-0.99, -0.11, -0.09)",
                 "- light spot falloff 1 x3 (254.43, 7.68, 96.2) colour (6400, 1663, 1957) cone 40/20 specular False range 330 aim (-0.99, -0.11, -0.09)"]),
            ("env_location's point light under the floor: the curated file left it out",
                ["+ light point falloff 1 x1 (100, -49, 100) colour (2.25, 2.25, 2.25) cone 45/0.5 specular True range 11"]),
        };
        var explained = overrides.SelectMany(each => each.Lines).ToHashSet();
        foreach (var line in differences.Where(line => !explained.Contains(line)))
            Assertions.Fail($"u5e1: an unexplained difference: {line}");
        foreach (var (why, lines) in overrides)
            Assertions.Check(lines.All(differences.Contains), $"u5e1: {why} ({string.Join("; ", lines.Where(line => !differences.Contains(line)))})");

        // Left out with why: what the curated file left out too, so it isn't a difference.
        var layers = generated.Layers!;
        Assertions.Check(layers.Single(layer => layer.Name == "VFX_001") is { Excluded: 1, Duplicates: 1, Pieces: 1 }, "u5e1: the frame line b2460 excluded, the second starfield a duplicate");
        Assertions.Check(layers.Single(layer => layer.Name == "event_floor") is { DefaultOn: false, Pieces: 0 } && layers.Single(layer => layer.Name == "event_light") is { DefaultOn: false, Pieces: 0 },
            "u5e1: event_floor and event_light off by default, twins of battle_floor and battle_light (flor1 and the intensity-5 overhead copy with them)");
        Assertions.Check(generated.Groups.Concat(generated.Models).Select(piece => piece.Path).Concat(generated.Vfx.Select(piece => piece.Path))
                .All(path => !path.Contains("b2460", StringComparison.Ordinal) && !path.Contains("evt_0150", StringComparison.Ordinal) && !path.Contains("b0150", StringComparison.Ordinal)),
            "u5e1: no arena frame and no exit marker");
        Assertions.Check(generated.PlateSize == 128f && generated.Dropped == 0, "u5e1: plates 128 m wide, nothing dropped");
    }

    static void FinalDayBuilt()
    {
        var scene = StageBuilder.Build(Layout("tt997"), StageExcludes.Load());
        var layers = scene.Layers!;
        Assertions.Check(scene is { Id: "tt997", Name: "The Final Day", Territory: 997, Plates.Length: 0, PlateSize: 0f } && Near(scene.Start, new Vector3(100f, 0f, 100f)),
            "Final Day: its name, no terrain, the start from LVD_C_gimmick_01's player pop range (a layer off by default)");
        static bool Off(string name) => name.StartsWith("LVD_", StringComparison.Ordinal) || name is "EnvBox" or "Obstruction" || name.Contains("collision", StringComparison.Ordinal);
        Assertions.Check(layers.All(layer => layer.On == !Off(layer.Name)) && layers.Count(layer => layer.Name.Contains("collision", StringComparison.Ordinal)) == 2,
            "Final Day: LVD_, EnvBox, Obstruction and the two collision layers off, the rest on");
        Assertions.Check(scene.Env is { Path: "bgcommon/env/global/ex4_genv/genv_uvs_u5/genv_u5_fld/genv_u5fb.envb", Weather: 127, Likely: [127] }, "Final Day: its sky at weather 127");
        Assertions.Check(scene.Groups.All(group => group.NestedExcluded == null), "Final Day: no nested group an exclude pattern holds");
        var paths = scene.Groups.Concat(scene.Models).Select(piece => piece.Path).Concat(scene.Vfx.Select(piece => piece.Path)).ToList();
        Assertions.Check(paths.All(path => !path.StartsWith("bgcommon/world/btl/", StringComparison.Ordinal) && !path.StartsWith("bgcommon/world/lvd/", StringComparison.Ordinal)
                                          && !path.StartsWith("bgcommon/world/evt/", StringComparison.Ordinal)), "Final Day: no shared battle, level-design or event marker");
        Assertions.Check(scene.Lights.All(light => light.Shape is (uint)LightShapeId.SpotLight or (uint)LightShapeId.PointLight && light.Values(Vector3.Zero).Problem(LightFields.All) == null),
            "Final Day: only spot and point lights, each writes");
        Assertions.Check(scene.Dropped == 13, $"Final Day: its four plane and nine line lights left out ({scene.Dropped})");
        Assertions.Check(scene.Groups.Count(group => group.Timelines is { Length: > 0 }) >= 5
                         && scene.Groups.SelectMany(group => group.Timelines ?? []).All(timeline => !StageTimeline.Burst(timeline.Name)),
            "Final Day: groups with animated states, none a battle burst");
        Assertions.Check(scene.Lights.All(light => light.Range <= StageBuilder.MaxRange), "Final Day: every light's range held to 500 m");

        // The collision layers turned on: their meshes are still left out, by the global collision patterns.
        var collision = layers.Select((layer, index) => (layer, index)).Where(each => each.layer.Name.Contains("collision", StringComparison.Ordinal)).Select(each => each.index).ToList();
        var withCollision = StageBuilder.Build(Layout("tt997"), StageExcludes.Load(),
            layers.Select((layer, index) => (layer, index)).Where(each => each.layer.DefaultOn).Select(each => each.index).Concat(collision).ToHashSet());
        Assertions.Check(collision.All(index => withCollision.Layers![index] is { On: true, Excluded: 1, Pieces: 0 })
                         && withCollision.Models.All(piece => !piece.Path.Contains("_col0", StringComparison.Ordinal)), "Final Day: collision layers on, col01 and col02 still excluded");

        // A level-design layer turned on (step 4's route): its battle markers are still left out, by the global patterns.
        var gimmicks = layers.Select((layer, index) => (layer, index)).Single(each => each.layer.Name == "LVD_H_gimmick_01").index;
        var enabled = layers.Select((layer, index) => (layer, index)).Where(each => each.layer.DefaultOn).Select(each => each.index).Append(gimmicks).ToHashSet();
        var withGimmicks = StageBuilder.Build(Layout("tt997"), StageExcludes.Load(), enabled);
        Assertions.Check(withGimmicks.Layers![gimmicks] is { On: true, Excluded: > 0 } && withGimmicks.Groups.Concat(withGimmicks.Models).Select(piece => piece.Path).Concat(withGimmicks.Vfx.Select(piece => piece.Path))
                .All(path => !path.StartsWith("bgcommon/world/btl/", StringComparison.Ordinal)),
            $"Final Day: LVD_H_gimmick_01 on, its shared battle markers still excluded ({withGimmicks.Layers[gimmicks].Excluded} of {withGimmicks.Layers[gimmicks].Instances})");
    }

    static void GeneratorReadsOnce()
    {
        using var gate = new ManualResetEventSlim(false);
        var reads = 0;
        var generator = new StageGenerator(zone =>
        {
            Interlocked.Increment(ref reads);
            gate.Wait(TimeSpan.FromSeconds(10));
            return zone == 1013 ? Layout("tt1013") : throw new InvalidDataException($"There is no zone {zone}.");
        }, StageExcludes.Load());
        Assertions.Check(generator.Get(1013) == default && generator.Layout(1013) == null, "generator: not ready while the layout is read");
        gate.Set();
        generator.Reading(1013)!.Wait(TimeSpan.FromSeconds(10));
        var ready = generator.Get(1013);
        Assertions.Check(ready is { Scene.Id: "tt1013", Problem: null } && ReferenceEquals(ready.Scene, generator.Get(1013).Scene) && reads == 1 && generator.Layout(1013) != null,
            "generator: built once ready, kept, read once");
        generator.Get(5);
        try
        {
            generator.Reading(5)!.Wait(TimeSpan.FromSeconds(10));
        }
        catch (AggregateException)
        {
        }
        Assertions.Check(generator.Get(5).Problem is { } why && why.Contains("There is no zone 5.", StringComparison.Ordinal) && generator.Get(5).Scene == null && reads == 2,
            $"generator: a failed read says why, and isn't read again ({generator.Get(5).Problem})");

        // A build that throws (here a layout without layers) is kept as failed with its message, not thrown at each ask.
        var builds = new StageGenerator(zone => Layout("tt1013") with { Layers = null! }, StageExcludes.Load());
        builds.Get(1);
        builds.Reading(1)!.Wait(TimeSpan.FromSeconds(10));
        StageBuild first = default, second = default;
        var threw = false;
        try
        {
            first = builds.Get(1);
            second = builds.Get(1);
        }
        catch (Exception)
        {
            threw = true;
        }
        Assertions.Check(!threw && first.Problem is { } failed && failed.StartsWith("The duty's stage couldn't be built: ", StringComparison.Ordinal) && failed.Contains("Exception: ", StringComparison.Ordinal)
                         && second.Problem == failed && first.Scene == null, $"generator: a build that throws is a failed scene, kept ({first.Problem})");
    }

    static void KeysStableAcrossLayers()
    {
        // a.mdl in three layers: at 1 m (layer 0), at 2 m and repeated at 1 m (layer 1), at 5 m in an LVD layer off by default (layer 2).
        var layout = new StageLayout(5, "Test", "bg/test/zone/", null, [], [
            new StageLayoutLayer("bg", "first", 1, 0, [At(StageInstanceKind.BG, "bg/test/a.mdl", 1f)]),
            new StageLayoutLayer("bg", "second", 2, 0, [At(StageInstanceKind.BG, "bg/test/a.mdl", 2f), At(StageInstanceKind.BG, "bg/test/a.mdl", 1f)]),
            new StageLayoutLayer("planmap", "LVD_extra", 3, 0, [At(StageInstanceKind.BG, "bg/test/a.mdl", 5f)]),
        ], null, [], []);
        string Keys(IReadOnlySet<int>? enabled) =>
            string.Join(", ", StageBuilder.Build(layout, StageExcludes.None, enabled).Models.Select(piece => $"{piece.Key}@{piece.Transform.Position.X}"));
        Assertions.Check(Keys(null) == "a@1, a-2@2", $"keys: the default scene's as before ({Keys(null)})");
        Assertions.Check(Keys(new HashSet<int> { 1 }) == "a-2@2, a@1", $"keys: the first layer off, the second's pieces keep theirs, its repeat takes the shared key ({Keys(new HashSet<int> { 1 })})");
        Assertions.Check(Keys(new HashSet<int> { 0, 1, 2 }) == "a@1, a-2@2, a-3@5", $"keys: a layer off by default turned on adds its own, the rest unmoved ({Keys(new HashSet<int> { 0, 1, 2 })})");
        Assertions.Check(Keys(new HashSet<int> { 2 }) == "a-3@5", $"keys: alone it keeps its key ({Keys(new HashSet<int> { 2 })})");
    }

    static void GeneratorBuildsLayerSets()
    {
        var reads = 0;
        var generator = new StageGenerator(zone =>
        {
            Interlocked.Increment(ref reads);
            return Layout("tt997");
        }, StageExcludes.Load());
        generator.Get(997);
        generator.Reading(997)!.Wait(TimeSpan.FromSeconds(10));
        var defaults = generator.Get(997).Scene!;
        var layers = defaults.Layers!;
        // The first layer on by default that gives pieces, turned off; the first off by default with instances, turned on.
        var dropped = Array.FindIndex(layers, layer => layer.DefaultOn && layer.Pieces > 0);
        var added = Array.FindIndex(layers, layer => !layer.DefaultOn && layer.Instances > 0);
        var enabled = layers.Select((layer, index) => (layer, index)).Where(each => each.index == added || each.layer.DefaultOn && each.index != dropped).Select(each => each.index).ToHashSet();
        var chosen = generator.Get(997, enabled).Scene!;
        Assertions.Check(dropped >= 0 && added >= 0 && chosen.Layers![dropped] is { On: false, Pieces: 0 } && chosen.Layers[added].On && defaults.Layers![dropped].On,
            $"generator layers: the set asked for is built ({layers[dropped].Name} off, {layers[added].Name} on)");
        Assertions.Check(ReferenceEquals(chosen, generator.Get(997, enabled.ToHashSet()).Scene) && ReferenceEquals(defaults, generator.Get(997).Scene) && reads == 1,
            "generator layers: the set's build kept beside the defaults, the layout read once");
        var other = generator.Get(997, enabled.Where(index => index != added).ToHashSet()).Scene!;
        Assertions.Check(!ReferenceEquals(other, chosen) && !ReferenceEquals(generator.Get(997, enabled).Scene, chosen) && ReferenceEquals(defaults, generator.Get(997).Scene),
            "generator layers: one other set a zone kept, the defaults always");
        var none = generator.Get(997, new HashSet<int>());
        Assertions.Check(none is { Problem: null, Scene: { } empty } && empty.Groups.Length + empty.Models.Length + empty.Vfx.Length + empty.Lights.Length == 0
                         && empty.Plates.Length == defaults.Plates.Length && empty.Layers!.All(layer => !layer.On),
            $"generator layers: every layer off builds an empty stage, the plates aside ({none.Problem}; {none.Scene?.Groups.Length} groups, {none.Scene?.Models.Length} models, "
            + $"{none.Scene?.Vfx.Length} vfx, {none.Scene?.Lights.Length} lights, {none.Scene?.Plates.Length} plates of {defaults.Plates.Length}, {none.Scene?.Layers?.Count(layer => layer.On)} on)");
    }

    /// <summary>A generated scene in summary: its layers with counts and defaults, pieces, start, plates, sky and animated states.</summary>
    public static string Describe(StageScene scene)
    {
        var text = new System.Text.StringBuilder();
        text.AppendLine($"== {scene.Id} {scene.Name}: start {scene.Start}, plates {scene.Plates.Length} ({scene.PlateSize} m), env {scene.Env?.Path} weather {scene.Env?.Weather}, dropped {scene.Dropped}");
        text.AppendLine($"   pieces: {scene.Groups.Length} groups, {scene.Models.Length} models, {scene.Vfx.Length} vfx, {scene.Lights.Length} lights");
        foreach (var (layer, index) in (scene.Layers ?? []).Select((layer, index) => (layer, index)))
            text.AppendLine($"   layer {index} {layer.File}/{layer.Name} festival {layer.Festival}: {layer.Instances} instances, {layer.Pieces} pieces, {layer.Excluded} excluded, "
                + $"{layer.Duplicates} duplicates, default {(layer.DefaultOn ? "on" : "off")}");
        foreach (var group in scene.Groups.Where(group => group.Timelines is { Length: > 0 }))
            text.AppendLine($"   timelines {group.Key}: {string.Join(", ", group.Timelines!.Select(timeline => $"{timeline.Slot} {timeline.Name}"))}");
        return text.ToString();
    }
}
