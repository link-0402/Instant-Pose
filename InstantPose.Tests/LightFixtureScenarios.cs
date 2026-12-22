using System.Numerics;
using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The light fixtures (L1, <see cref="LightFixtures"/>) and the flat light's scale: every fixture's values are ones a light of its shape takes,
/// with the starting values the map gives; a light made as a fixture shows it until one of its fixture fields changes, then Custom, and picking
/// one sets its fields and never its place; a clone, a load and a record keep the name while it matches; the falloff rescale keeps the subject's
/// level on the measured d^-(n+1) curves; the colour temperature's ends, its luminance kept and its read back; a light record with and without
/// the scale and the fixture, old files reading as 1 by 1.
/// </summary>
internal static class LightFixtureScenarios
{
    public static void Run()
    {
        Scenarios.Run(CatalogValid);
        Scenarios.Run(CatalogValues);
        Scenarios.Run(CustomOnEdit);
        Scenarios.Run(ListKeepsFixture);
        Scenarios.Run(StartsForSubjectDistance);
        Scenarios.Run(FalloffRescale);
        Scenarios.Run(KelvinEnds);
        Scenarios.Run(KelvinReadBack);
        Scenarios.Run(RecordScaleAndFixture);
        Scenarios.Run(ScaleField);
    }

    private static LightFixture Named(string name) => LightFixtures.Find(name) ?? throw new InvalidOperationException($"no fixture {name}");

    private static bool Near(float a, float b, float within = 1e-4f) => MathF.Abs(a - b) <= within;

    static void CatalogValid()
    {
        Assertions.Check(LightFixtures.All.Count == 10, $"ten fixtures ({LightFixtures.All.Count})");
        Assertions.Check(LightFixtures.All.Select(fixture => fixture.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == LightFixtures.All.Count, "names unique, case ignored");
        Assertions.Check(LightFixtures.All.All(fixture => !string.Equals(fixture.Name, LightFixtures.Custom, StringComparison.OrdinalIgnoreCase)), "none is called Custom");
        foreach (var fixture in LightFixtures.All)
        {
            var values = fixture.Values();
            Assertions.Check(LightDefaults.Spawnable(fixture.Shape) && fixture.Shape != (uint)LightShapeId.WorldLight, $"{fixture.Name}: a point, spot or flat light");
            Assertions.Check(values.Problem(LightFields.All) == null, $"{fixture.Name}: its values pass the checks ({values.Problem(LightFields.All)})");
            Assertions.Check(values.LightShape == fixture.Shape && values.FalloffType <= LightFixtures.Cubic, $"{fixture.Name}: its shape and a falloff type of 0 to 2");
            Assertions.Check(values.Intensity > 0 && float.IsFinite(values.Intensity) && values.Range > 0, $"{fixture.Name}: an intensity and a range above 0");
            Assertions.Check(fixture.Kelvin is null or >= LightKelvin.Min and <= LightKelvin.Max, $"{fixture.Name}: a temperature on the slider");
            Assertions.Check(values.Color.X >= 0 && values.Color.Y >= 0 && values.Color.Z >= 0 && Near(LightKelvin.Luminance(values.Color), 20, 1e-3f),
                $"{fixture.Name}: a colour as bright as a new light's white 20");
            Assertions.Check((values.LightFlags & (LightFixtures.Shadows | LightFixtures.NoShadows)) == values.LightFlags && (values.LightFlags & LightDefaults.SpecularHighlights) != 0,
                $"{fixture.Name}: reflections on, shadows by the setups' flags only");
            Assertions.Check(fixture.Matches(values), $"{fixture.Name}: its own values match it");
            Assertions.Check(LightFixtures.Find(fixture.Name.ToUpperInvariant()) == fixture && LightFixtures.Find($" {fixture.Name} ") == fixture, $"{fixture.Name}: found by name, case and spaces ignored");
            var flat = fixture.Shape == (uint)LightShapeId.FlatLight;
            Assertions.Check(flat ? values.Scale.X > 0 && values.Scale.Y > 0 : values.Scale == Vector2.One && values.FlatLightSkewAngleDegrees == Vector2.Zero,
                $"{fixture.Name}: {(flat ? "a size" : "no flat light's size or skew")}");
        }
        Assertions.Check(LightFixtures.Find("Moon") == null && LightFixtures.Find(null) == null, "an unknown name finds none");
    }

    static void CatalogValues()
    {
        bool Is(string name, uint shape, float soft, Vector2 scale, uint flags, uint falloff = LightFixtures.Quadratic)
        {
            var v = Named(name).Values();
            return v.LightShape == shape && Near(v.AngularFalloffDegrees, soft) && v.Scale == scale && v.LightFlags == flags && v.FalloffType == falloff;
        }
        const uint flat = (uint)LightShapeId.FlatLight, spot = (uint)LightShapeId.SpotLight, point = (uint)LightShapeId.PointLight;
        Assertions.Check(Is("Softbox", flat, 30, new Vector2(1.2f, 1.2f), LightFixtures.Shadows), "softbox: flat 1.2 x 1.2, edge 30, shadows");
        Assertions.Check(Is("Strip softbox", flat, 20, new Vector2(0.3f, 1.6f), LightFixtures.NoShadows), "strip: flat 0.3 x 1.6, edge 20");
        Assertions.Check(Is("Tube light", flat, 10, new Vector2(0.15f, 1.2f), LightFixtures.NoShadows) && Named("Tube light").Kelvin == 5600, "tube: flat 0.15 x 1.2, edge 10, 5600 K");
        Assertions.Check(Is("Beauty dish", spot, 18, Vector2.One, LightFixtures.Shadows) && Named("Beauty dish").Values().SpotLightAngleDegrees == 50, "beauty dish: spot 50 / 18, shadows");
        Assertions.Check(Is("Hard spot", spot, 2, Vector2.One, LightFixtures.Shadows) && Named("Hard spot").Values().SpotLightAngleDegrees == 25, "hard spot: spot 25 / 2");
        Assertions.Check(Is("Window", flat, 5, new Vector2(1f, 1.4f), LightFixtures.Shadows, LightFixtures.Linear) && Named("Window").Values().FlatLightSkewAngleDegrees != Vector2.Zero,
            "window: flat 1.0 x 1.4, edge 5, linear, skewed for the sun, shadows");
        Assertions.Check(Named("Window").Range == 5 && Named("Window").Values().Range == 5, "window: an explicit 5 m beam depth, not the flat light's 10");
        Assertions.Check(LightFixtures.All.Where(fixture => fixture.Shape == flat).All(fixture => fixture.Values().Range > LightFixtures.SpawnDistance),
            "every flat fixture's beam reaches past the spawn distance");
        Assertions.Check(LightFixtures.All.All(fixture => fixture.Values().FalloffFactor == LightDefaults.For(fixture.Shape)!.Value.FalloffFactor),
            "every fixture keeps its shape's falloff factor");
        Assertions.Check(Is("Practical lamp", point, 0.5f, Vector2.One, LightFixtures.NoShadows, LightFixtures.Cubic) && Named("Practical lamp").Kelvin == 2700 &&
                         Named("Practical lamp").Values().Range <= 1.5f, "practical lamp: point, cubic, 2700 K, a short range");
        Assertions.Check(Is("Bare bulb", point, 0.5f, Vector2.One, LightFixtures.NoShadows), "bare bulb: point, quadratic");
        Assertions.Check(Is("Candle", point, 0.5f, Vector2.One, LightFixtures.NoShadows, LightFixtures.Cubic) && Named("Candle").Kelvin == 1900 &&
                         Named("Candle").Values().Range < Named("Practical lamp").Values().Range, "candle: point, cubic, 1900 K, shorter than the lamp");
        Assertions.Check(Named("Ring light").Values() is { LightShape: spot, SpotLightAngleDegrees: >= 80, AngularFalloffDegrees: >= 20 }, "ring light: a wide, soft spot");
        Assertions.Check(Near(LightFixtures.KeyAt(LightFixtures.Quadratic, 2), 0.25f) && Near(LightFixtures.KeyAt(LightFixtures.Linear, 2), 0.125f) &&
                         Near(LightFixtures.KeyAt(LightFixtures.Cubic, 2), 0.5f),
            "starting intensity: a quarter key at 2 m on the quadratic curve, half on linear, twice on cubic");
        foreach (var type in new[] { LightFixtures.Linear, LightFixtures.Quadratic, LightFixtures.Cubic })
            foreach (var d in new[] { 0.5f, 1f, 3f })
                Assertions.Check(Near(LightFixtures.KeyAt(type, d) * MathF.Pow(d, -(type + 1f)), 0.25f * MathF.Pow(2, -2), 1e-5f),
                    $"starting intensity, type {type} at {d} m: the subject as bright as a quarter key at 2 m");
    }

    static void CustomOnEdit()
    {
        var softbox = Named("Softbox");
        var values = softbox.Values();
        Assertions.Check(LightFixtures.Shown("Softbox", values) == "Softbox" && LightFixtures.Shown("softbox", values) == "Softbox", "a softbox's values show Softbox");
        Assertions.Check(LightFixtures.Shown("Softbox", values with { AngularFalloffDegrees = 31 }) == LightFixtures.Custom, "its edge softness changed: Custom");
        Assertions.Check(LightFixtures.Shown("Softbox", values with { Scale = new Vector2(1.2f, 1.3f) }) == LightFixtures.Custom, "its size changed: Custom");
        Assertions.Check(LightFixtures.Shown("Softbox", values with { LightFlags = LightFixtures.NoShadows }) == LightFixtures.Custom, "its shadows off: Custom");
        Assertions.Check(LightFixtures.Shown("Softbox", values with { FalloffType = LightFixtures.Cubic }) == LightFixtures.Custom, "its falloff type changed: Custom");
        Assertions.Check(LightFixtures.Shown("Softbox", values with { FlatLightSkewAngleDegrees = new Vector2(0.1f, 0) }) == LightFixtures.Custom, "its skew changed: Custom");
        Assertions.Check(LightFixtures.Shown("Softbox", values with { LightShape = (uint)LightShapeId.SpotLight }) == LightFixtures.Custom, "its shape changed: Custom");
        Assertions.Check(LightFixtures.Shown("Softbox", values with { Intensity = 3, Color = new Vector3(1, 2, 3), Range = 2, Position = Vector3.One }) == "Softbox",
            "its intensity, colour, range and position tuned: still a softbox");
        Assertions.Check(LightFixtures.Shown("Softbox", values with { SpotLightAngleDegrees = 10 }) == "Softbox", "a spot angle a flat light hides changed: still a softbox");
        var dish = Named("Beauty dish").Values();
        Assertions.Check(LightFixtures.Shown("Beauty dish", dish with { SpotLightAngleDegrees = 49 }) == LightFixtures.Custom &&
                         LightFixtures.Shown("Beauty dish", dish with { Scale = new Vector2(3, 3) }) == "Beauty dish",
            "a spot's angle counts, a size it hides doesn't");
        Assertions.Check(LightFixtures.Shown(null, values) == LightFixtures.Custom && LightFixtures.Shown("Moon", values) == LightFixtures.Custom, "no fixture, or an unknown one: Custom");
        Assertions.Check(LightFixtures.Kept("softbox", values) == "Softbox" && LightFixtures.Kept("Softbox", values with { AngularFalloffDegrees = 1 }) == null &&
                         LightFixtures.Kept("Moon", values) == null, "kept in a record only while it matches, by its own spelling");
    }

    static void ListKeepsFixture()
    {
        var game = new LightScenarios.FakeGame();
        var lights = new LightList(game);
        var (made, problem) = lights.Add(Named("Strip softbox"));
        Assertions.Check(made is { Fixture: "Strip softbox", Label: "Light 1" } && problem == null, $"made as a fixture, named for it ({problem})");
        var live = game.Live[made!.Address];
        var pose = game.CameraPose!.Value;
        Assertions.Check(live with { Position = default, Rotation = Quaternion.Identity } == Named("Strip softbox").Values() && live.Position == pose.Position &&
                         live.Rotation == LightAim.From(pose), "with the fixture's values, at the camera, looking where it looks");
        Assertions.Check(game.CreatedFields == LightFields.All, "every field written, the scale too");

        Assertions.Check(lights.Set(made.Id, live with { AngularFalloffDegrees = 40 }, LightFields.AngularFalloffDegrees) == null &&
                         LightFixtures.Shown(lights.Find(made.Id)!.Fixture, lights.Read(made.Id)!.Value.Values) == LightFixtures.Custom, "an edit by hand: Custom");

        var placed = new Vector3(4, 5, 6);
        lights.Set(made.Id, live with { Position = placed, FalloffFactor = 3 }, LightFields.Position | LightFields.FalloffFactor);
        Assertions.Check(lights.SetFixture(made.Id, Named("Beauty dish")) == null && lights.Find(made.Id) is { Fixture: "Beauty dish" }, "a fixture picked: its name kept");
        var dish = lights.Read(made.Id)!.Value.Values;
        Assertions.Check(Named("Beauty dish").Matches(dish) && dish.Intensity == Named("Beauty dish").Intensity && dish.Position == placed && dish.Rotation == live.Rotation,
            "its fields written, the position and rotation left");
        Assertions.Check(dish.FalloffFactor == Named("Beauty dish").Values().FalloffFactor && (LightList.FixtureFields & LightFields.FalloffFactor) != 0,
            "the falloff factor the fixture's intensity assumes written over the light's 3 (an imported world light's own)");
        Assertions.Check(LightFixtures.Shown(lights.Find(made.Id)!.Fixture, dish) == "Beauty dish", "shown as the beauty dish again");

        var (clone, _) = lights.Clone(made.Id);
        Assertions.Check(clone is { Fixture: "Beauty dish" }, "a clone keeps the fixture");
        var (loaded, _) = lights.Load(dish, true, fixture: "beauty dish");
        var (plain, _) = lights.Load(dish, true, fixture: "Moon");
        Assertions.Check(loaded is { Fixture: "Beauty dish" } && plain is { Fixture: null }, "a load names the catalog's fixture; an unknown name none");
        Assertions.Check(lights.NameFixture(made.Id, null) && lights.Find(made.Id) is { Fixture: null } && !lights.NameFixture(99, "Softbox"), "named and unnamed without a write");
        Assertions.Check(lights.SetFixture(99, Named("Softbox")) == "Light 99 doesn't exist.", "an unknown light refused");
        game.InGPose = false;
        Assertions.Check(lights.Add(Named("Softbox")).Problem == LightList.NotInGPose, "outside GPose: refused");
        game.InGPose = true;
        game.CameraPose = null;
        Assertions.Check(lights.Add(Named("Softbox")).Problem == LightList.NoCamera, "no camera: refused");
        Assertions.Check(game.Violations.Count == 0, "nothing but a light touched");
    }

    static void StartsForSubjectDistance()
    {
        var softbox = Named("Softbox");
        Assertions.Check(Near(softbox.StartAt(LightFixtures.SpawnDistance), softbox.Intensity) && Near(softbox.StartAt(0.7f), LightFixtures.KeyAt(LightFixtures.Quadratic, 0.7f)),
            "a studio fixture: its intensity at 2 m, a normal key at 0.7 m");
        Assertions.Check(Near(softbox.StartAt(0.01f), LightFixtures.KeyAt(LightFixtures.Quadratic, LightFixtures.NearestSubject)) &&
                         Near(softbox.StartAt(500f), LightFixtures.KeyAt(LightFixtures.Quadratic, LightFixtures.FarthestSubject)) &&
                         Near(softbox.StartAt(float.NaN), softbox.Intensity), "held to 0.3 to 10 m; not finite: the spawn distance");
        var window = Named("Window");
        Assertions.Check(Near(window.StartAt(1f), LightFixtures.KeyAt(LightFixtures.Linear, 1f)), "a linear fixture moves along its own curve");
        Assertions.Check(Named("Candle").StartAt(0.5f) == Named("Candle").Intensity && Named("Practical lamp").StartAt(5f) == Named("Practical lamp").Intensity &&
                         !Named("Bare bulb").Practical, "a practical keeps its intensity; the bare bulb isn't one");

        var game = new LightScenarios.FakeGame();
        var lights = new LightList(game);
        var pose = game.CameraPose!.Value;
        var none = lights.Add((uint)LightShapeId.PointLight).Light!;
        Assertions.Check(Near(game.Live[none.Address].Intensity, LightFixtures.KeyAt(LightFixtures.Quadratic, LightFixtures.SpawnDistance)),
            "no subject: a shape starts at the 2 m key, not Brio's saturating 1");
        game.Subject = pose.Position + new Vector3(0.7f, 0, 0);
        var near = lights.Add((uint)LightShapeId.SpotLight).Light!;
        Assertions.Check(Near(game.Live[near.Address].Intensity, LightFixtures.KeyAt(LightFixtures.Quadratic, 0.7f)) && game.Live[near.Address].Intensity < 0.05f,
            $"a subject 0.7 m away: a shape starts near 0.03 ({game.Live[near.Address].Intensity})");
        var dish = lights.Add(Named("Beauty dish")).Light!;
        Assertions.Check(Near(game.Live[dish.Address].Intensity, Named("Beauty dish").StartAt(0.7f)), "a fixture made at the camera: for the subject's distance");
        var lamp = lights.Add(Named("Practical lamp")).Light!;
        Assertions.Check(game.Live[lamp.Address].Intensity == Named("Practical lamp").Intensity, "a practical made at the camera: as it is");

        var at = game.Live[near.Address];
        lights.Set(near.Id, at with { Position = game.Subject.Value + new Vector3(0, 3, 0), Intensity = 9 }, LightFields.Position | LightFields.Intensity);
        Assertions.Check(lights.Reset(near.Id, LightFields.Intensity) == null && Near(game.Live[near.Address].Intensity, LightFixtures.KeyAt(LightFixtures.Quadratic, 3f)),
            "a reset intensity: the key for the light's own distance");
        Assertions.Check(lights.SetFixture(near.Id, Named("Softbox")) == null && Near(game.Live[near.Address].Intensity, Named("Softbox").StartAt(3f)),
            "a fixture picked: its intensity for the light's own distance");
        Assertions.Check(game.Violations.Count == 0, "nothing but a light touched");
    }

    static void FalloffRescale()
    {
        Assertions.Check(Near(LightFixtures.KeepLevel(1, LightFixtures.Quadratic, LightFixtures.Linear, 2), 0.5f) &&
                         Near(LightFixtures.KeepLevel(1, LightFixtures.Quadratic, LightFixtures.Cubic, 2), 2f) &&
                         Near(LightFixtures.KeepLevel(1, LightFixtures.Linear, LightFixtures.Cubic, 3), 9f),
            "quadratic to linear at 2 m halves it, to cubic doubles it; linear to cubic at 3 m is nine times");
        foreach (var d in new[] { 0.5f, 1f, 2f, 4f })
            foreach (var from in new[] { 0u, 1u, 2u })
                foreach (var to in new[] { 0u, 1u, 2u })
                {
                    var kept = LightFixtures.KeepLevel(0.3f, from, to, d);
                    Assertions.Check(Near(kept * MathF.Pow(d, -(to + 1f)), 0.3f * MathF.Pow(d, -(from + 1f)), 1e-5f) &&
                                     Near(LightFixtures.KeepLevel(kept, to, from, d), 0.3f, 1e-5f),
                        $"{from} to {to} at {d} m: the subject's level kept on the d^-(n+1) curves, and back");
                }
        Assertions.Check(LightFixtures.KeepLevel(0.3f, 0, 2, 1) == 0.3f, "at 1 m the curves meet: unchanged");
        Assertions.Check(LightFixtures.KeepLevel(0.3f, 0, 2, 0) == 0.3f && LightFixtures.KeepLevel(0.3f, 0, 2, float.NaN) == 0.3f &&
                         LightFixtures.KeepLevel(0.3f, 0, 2, float.PositiveInfinity) == 0.3f && LightFixtures.KeepLevel(0.3f, 0, 3, 2) == 0.3f,
            "no distance, one that isn't finite, or a type past cubic: unchanged");
    }

    static void KelvinEnds()
    {
        var warm = LightKelvin.Color(LightKelvin.Min, 1);
        var cool = LightKelvin.Color(LightKelvin.Max, 1);
        var white = LightKelvin.Color(6600, 1);
        Assertions.Check(warm.Z == 0 && warm.X > warm.Y && warm.Y > 0, $"1900 K: red, some green, no blue ({warm})");
        Assertions.Check(cool.Z > cool.Y && cool.Y > cool.X && cool.X > 0, $"10000 K: blue over green over red ({cool})");
        Assertions.Check(Near(white.X, white.Y, 0.01f) && Near(white.Y, white.Z, 0.01f), $"6600 K: white ({white})");
        Assertions.Check(LightKelvin.Color(1000, 1) == warm && LightKelvin.Color(40000, 1) == cool, "held to the slider's range");
        foreach (var kelvin in new[] { 1900f, 2700f, 4000f, 5600f, 6600f, 8000f, 10000f })
            Assertions.Check(Near(LightKelvin.Luminance(LightKelvin.Color(kelvin, 20)), 20, 1e-3f), $"{kelvin} K: the luminance asked");
        var tinted = new Vector3(18, 9, 3);
        Assertions.Check(Near(LightKelvin.Luminance(LightKelvin.Retint(tinted, 9000)), LightKelvin.Luminance(tinted), 1e-3f), "retinted: as bright as before");
        Assertions.Check(LightKelvin.Retint(Vector3.Zero, 3000) == Vector3.Zero, "black stays black");
    }

    static void KelvinReadBack()
    {
        foreach (var kelvin in new[] { 2000f, 2700f, 3200f, 4500f, 5600f, 6600f, 7500f, 9000f, 10000f })
            Assertions.Check(LightKelvin.Of(LightKelvin.Color(kelvin, 7)) is { } back && Near(back, kelvin, 5f), $"{kelvin} K read back ({LightKelvin.Of(LightKelvin.Color(kelvin, 7))})");
        Assertions.Check(LightKelvin.Of(new Vector3(20)) is { } white && Near(white, 6600, 5f), "a new light's white 20 reads as 6600 K");
        Assertions.Check(LightKelvin.Of(new Vector3(1, 0.5f, 0)) == LightKelvin.Min && LightKelvin.Of(new Vector3(0, 0, 1)) == LightKelvin.Max &&
                         LightKelvin.Of(new Vector3(0.2f, 0.5f, 3)) == LightKelvin.Max, "past either end: held to it");
        Assertions.Check(LightKelvin.Of(Vector3.Zero) == null && LightKelvin.Of(new Vector3(0, 1, 0)) == null && LightKelvin.Of(new Vector3(float.NaN, 1, 1)) == null,
            "black, pure green or not finite: none");
    }

    static void RecordScaleAndFixture()
    {
        var strip = Named("Strip softbox").Values() with { Position = new Vector3(1, 2, 3) };
        var record = LightRecords.From("Rim", strip, true, CameraAnchor.None, Vector3.Zero, fixture: "strip softbox");
        Assertions.Check(record.Fixture == "Strip softbox", "a record keeps a matching fixture by its catalog name");
        var json = LightRecords.Write(record);
        Assertions.Check(json[LightRecords.ScaleKey] is JsonArray { Count: 2 } && (string?)json[LightRecords.FixtureKey] == "Strip softbox", "written: Scale [x, y] and Fixture");
        var back = LightRecords.Read(JsonNode.Parse(json.ToJsonString()), out var problem);
        Assertions.Check(back == record && back!.Values.Scale == new Vector2(0.3f, 1.6f) && back.Fixture == "Strip softbox", $"read back the same, the scale and the fixture kept ({problem})");

        var plain = new LightRecord("Fill", LightDefaults.For((uint)LightShapeId.PointLight)!.Value);
        var plainBack = LightRecords.Read(JsonNode.Parse(LightRecords.Write(plain).ToJsonString()), out _);
        Assertions.Check(plainBack == plain && plainBack!.Values.Scale == Vector2.One && plainBack.Fixture == null, "without a fixture: 1 by 1, no name");

        var old = LightRecords.Write(record);
        old.Remove(LightRecords.ScaleKey);
        old.Remove(LightRecords.FixtureKey);
        var oldBack = LightRecords.Read(JsonNode.Parse(old.ToJsonString()), out var oldProblem);
        Assertions.Check(oldBack != null && oldBack.Values.Scale == Vector2.One && oldBack.Fixture == null && oldBack.Values with { Scale = strip.Scale } == strip,
            $"a record from before the scale: read at the same version as 1 by 1, every other field kept ({oldProblem})");
        old[LightRecords.ScaleKey] = null;
        Assertions.Check(LightRecords.Read(JsonNode.Parse(old.ToJsonString()), out _)?.Values.Scale == Vector2.One, "a null scale reads as 1 by 1");

        string? Spoilt(JsonNode? scale)
        {
            var spoilt = LightRecords.Write(record);
            spoilt[LightRecords.ScaleKey] = scale;
            return LightRecords.Read(JsonNode.Parse(spoilt.ToJsonString()), out var why) == null ? why : null;
        }
        Assertions.Check(Spoilt(new JsonArray(1)) != null && Spoilt(new JsonArray(1, 2, 3)) != null && Spoilt(1.5f) != null && Spoilt(new JsonArray(1, JsonNode.Parse("1e39"))) != null,
            "refused: a scale of the wrong length, a lone number, or one that isn't finite");
        Assertions.Check(Spoilt(new JsonArray(0, 1)) is { } zero && zero.Contains("scale", StringComparison.Ordinal) && Spoilt(new JsonArray(1, -0.5f)) != null &&
                         Spoilt(new JsonArray(20.5f, 1)) != null && Spoilt(new JsonArray(1, 100)) != null,
            $"refused: a side at 0 or below, or past 20 ({Spoilt(new JsonArray(0, 1))})");
        Assertions.Check(Spoilt(new JsonArray(20, 0.005f)) == null && Spoilt(new JsonArray(0.01f, 20)) == null, "kept: just above 0, and 20");
        var clamped = LightRecords.From("Rim", strip with { Scale = new Vector2(0, 50) }, true, CameraAnchor.None, Vector3.Zero);
        Assertions.Check(clamped.Values.Scale == new Vector2(LightValues.MinScale, LightValues.MaxScale) && LightRecords.Problem(clamped) == null &&
                         LightRecords.From("Rim", strip with { Scale = new Vector2(-3, 7) }, true, CameraAnchor.None, Vector3.Zero).Values.Scale == new Vector2(0.01f, 7),
            "a record made from a light holds its scale to 0.01 to 20 (a world light's copy may hold any), so it can always be written");
        Assertions.Check((strip with { Scale = new Vector2(0, 50) }).Problem(LightFields.All) == null, "a light's own values take any finite scale (a world light's import)");
        Assertions.Check(LightRecords.Problem(new LightRecord("Odd", strip with { Scale = new Vector2(0, 1) })) != null, "a record built with a zero scale has a problem");
        var unknown = LightRecords.Write(record);
        unknown[LightRecords.FixtureKey] = "Moon";
        Assertions.Check(LightRecords.Read(JsonNode.Parse(unknown.ToJsonString()), out _) is { Fixture: "Moon" } moon && LightFixtures.Shown(moon.Fixture, moon.Values) == LightFixtures.Custom,
            "an unknown fixture's name isn't refused; it shows as Custom");
        Assertions.Check(LightRecords.From("Rim", strip with { AngularFalloffDegrees = 3 }, true, CameraAnchor.None, Vector3.Zero, fixture: "Strip softbox").Fixture == null,
            "a light edited away from its fixture is saved without the name");

        var store = new LightPresetStore(null);
        Assertions.Check(store.Save(record) == null && store.Find("Rim") is { Fixture: "Strip softbox" } saved && saved.Values.Scale == strip.Scale, "a preset keeps the scale and the fixture");
        Assertions.Check(store.Save(new LightRecord("Huge", strip with { Scale = new Vector2(1, 21) })) != null && store.Find("Huge") == null, "a preset with a scale past 20 is refused");
    }

    static void ScaleField()
    {
        var game = new LightScenarios.FakeGame();
        var lights = new LightList(game);
        var flat = lights.Add((uint)LightShapeId.FlatLight).Light!;
        Assertions.Check(game.Live[flat.Address].Scale == Vector2.One, "a new flat light: 1 by 1");
        var values = game.Live[flat.Address];
        Assertions.Check(lights.Set(flat.Id, values with { Scale = new Vector2(0.15f, 1.2f) }, LightFields.Scale) == null && game.Live[flat.Address].Scale == new Vector2(0.15f, 1.2f),
            "the scale written alone");
        Assertions.Check(lights.Set(flat.Id, values with { Scale = new Vector2(float.NaN, 1) }, LightFields.Scale) == "Enter valid numbers.", "a scale that isn't finite: refused");
        Assertions.Check(lights.Reset(flat.Id, LightFields.Scale) == null && game.Live[flat.Address].Scale == Vector2.One, "a reset puts a new light's 1 by 1 back");
        Assertions.Check((LightDefaults.Resettable((uint)LightShapeId.FlatLight) & LightFields.Scale) != 0, "the scale resets");
        Assertions.Check(default(LightValues).With(values with { Scale = new Vector2(2, 3) }, LightFields.Scale).Scale == new Vector2(2, 3) &&
                         values.With(default, LightFields.Position).Scale == values.Scale, "With takes the scale only when asked");
    }
}
