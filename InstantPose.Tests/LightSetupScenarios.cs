using System.Numerics;
using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// Lighting setups, L1 and L2 (lighting-setups-map section 6): placing a setup's lights in a frame and capturing them back gives the setup; a light
/// at +X lands on the shot's right as the free camera's own right has it; the front falls back to the actor's facing with the camera overhead;
/// a setup round-trips through JSON and each refusal is said; your store keeps the light presets' unsaved copy and backup; the shipped built-in
/// list reads whole, every beam aimed at the centre, rims and backs casting only character shadows. The group: placing is all or nothing (a third light that fails, or a folder that can't be made, leaves no light, no folder
/// and no centre); the controls act on the lights as they are now, about the centre, so a light moved by hand keeps its offset; Size scales the
/// range by the ratio and the intensity by its square (a world light has no range and keeps its intensity); the lights are whichever the folder
/// holds; saving a changed group gives the setup placed, the intensities with the Strength in them, so place, resize, save and place again
/// gives the same lights.
/// </summary>
internal static class LightSetupScenarios
{
    public static void Run()
    {
        Scenarios.Run(PlaceThenCapture);
        Scenarios.Run(PlusXIsTheShotsRight);
        Scenarios.Run(MirroredAcrossTheShot);
        Scenarios.Run(AroundAnActor);
        Scenarios.Run(PointedKeepsItsRoll);
        Scenarios.Run(AimHoldsOnTheCentre);
        Scenarios.Run(YawFallback);
        Scenarios.Run(RoundTrip);
        Scenarios.Run(Refusals);
        Scenarios.Run(StoreKeepsSetups);
        Scenarios.Run(StoreOverlayNeverWrites);
        Scenarios.Run(StoreBadRead);
        Scenarios.Run(ShippedListReads);
        Scenarios.Run(CategoryRoundTrips);
        Scenarios.Run(ListGroupsAndSearches);
        Scenarios.Run(PlaceMakesAFolder);
        Scenarios.Run(FailedThirdLightLeavesNothing);
        Scenarios.Run(FolderRefusedLeavesNothing);
        Scenarios.Run(ControlsOnCurrentValues);
        Scenarios.Run(SizeScalesRangeAndIntensity);
        Scenarios.Run(SizeFollowsEachFalloff);
        Scenarios.Run(MembershipFollowsTheFolder);
        Scenarios.Run(SaveFromAChangedGroup);
        Scenarios.Run(PlaceResizeSaveRoundTrips);
        Scenarios.Run(CentreTurnToAndMoveTo);
        Scenarios.Run(PruneAndClear);
        Scenarios.Run(PickAndPanelState);
        Scenarios.Run(NestedCentresFollow);
        Scenarios.Run(RestoreGivesTheCentre);
        Scenarios.Run(HeldLightsSkipped);
    }

    private const float Near = 1e-4f;

    private static readonly Quaternion Tilt = Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(0.4f, -0.7f, 0.2f));

    private static LightValues Shape(LightShapeId shape) => LightDefaults.For((uint)shape)!.Value;

    /// <summary>Three lights: a key spot to the right and up, a point fill to the left, a world light behind; each with its own turn and range.</summary>
    private static readonly LightSetupRecord ThreePoint = new("Three-point", "Key, fill and back.",
    [
        new LightRecord("Key", Shape(LightShapeId.SpotLight) with { Position = new Vector3(1.2f, 0.9f, 1.4f), Rotation = Tilt, Range = 12, Intensity = 3 }),
        new LightRecord("Fill", Shape(LightShapeId.PointLight) with { Position = new Vector3(-1.5f, 0.3f, 1.8f), Range = 6, Intensity = 0.5f }, Visible: false),
        new LightRecord("Back", Shape(LightShapeId.WorldLight) with { Position = new Vector3(-0.8f, 1.4f, -1.6f), Rotation = Quaternion.Inverse(Tilt), Intensity = 2 }),
    ]);

    private static bool Same(Vector3 a, Vector3 b, float within = Near) => Vector3.Distance(a, b) < within;

    /// <summary>The same turn, q and -q being one.</summary>
    private static bool Same(Quaternion a, Quaternion b) => MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))) > 1 - 1e-5f;

    private static bool Same(float a, float b) => MathF.Abs(a - b) < Near * MathF.Max(1, MathF.Abs(a));

    /// <summary>The two values alike: position, turn, range and intensity within rounding, every other field exact.</summary>
    private static bool Alike(LightValues a, LightValues b, float intensity = 1) =>
        Same(a.Position, b.Position) && Same(a.Rotation, b.Rotation) && Same(a.Range, b.Range) && Same(a.Intensity * intensity, b.Intensity) &&
        a with { Position = default, Rotation = default, Range = 0, Intensity = 0 } == b with { Position = default, Rotation = default, Range = 0, Intensity = 0 };

    static void PlaceThenCapture()
    {
        var centre = new Vector3(102.5f, 21.7f, -300.25f);
        foreach (var (yaw, size) in new[] { (0f, 1f), (1.1f, 1f), (-2.7f, 2f), (3.0f, 0.25f) })
        {
            var back = ThreePoint.Lights.Select(light => LightSetupMath.Capture(LightSetupMath.Place(light.Values, centre, yaw, size), centre, yaw, size)).ToList();
            Assertions.Check(back.Zip(ThreePoint.Lights).All(pair => Alike(pair.Second.Values, pair.First)),
                $"frame: placed at yaw {yaw}, size {size} and captured back, every light is as in the setup");
        }
        var placed = LightSetupMath.Place(ThreePoint.Lights[0].Values, centre, 0.5f, 2);
        Assertions.Check(Same(Vector3.Distance(placed.Position, centre), 2 * ThreePoint.Lights[0].Values.Position.Length()) && Same(placed.Range, 24) &&
                         Same(placed.Intensity, 12),
            "frame: size 2 puts the light twice as far from the centre with twice the range and four times the intensity");
        var world = LightSetupMath.Place(ThreePoint.Lights[2].Values, centre, 0.5f, 2);
        Assertions.Check(world.Range == ThreePoint.Lights[2].Values.Range && world.Intensity == ThreePoint.Lights[2].Values.Intensity,
            "frame: a world light's range and intensity aren't scaled");
        Assertions.Check(Same(LightSetupMath.Place(ThreePoint.Lights[0].Values, centre, 0.5f, 1).Position.Y - centre.Y, 0.9f),
            "frame: the height above the centre stays, whatever the yaw");
    }

    static void PlusXIsTheShotsRight()
    {
        var centre = new Vector3(10, 1.6f, -4);
        var right = Shape(LightShapeId.SpotLight) with { Position = Vector3.UnitX };
        var front = Shape(LightShapeId.SpotLight) with { Position = Vector3.UnitZ };
        var up = Shape(LightShapeId.SpotLight) with { Position = Vector3.UnitY };
        foreach (var camera in new[] { new Vector3(10, 1.8f, -1), new Vector3(13, 2.5f, -4), new Vector3(7.2f, 0.4f, -6.9f), new Vector3(10.5f, 1.6f, -9) })
        {
            var (yaw, fellBack) = LightSetupMath.Front(centre, camera, 0);
            // The free camera's own right: what the keys move along, checked in game since P5.
            var pose = FreeCameraMotion.From(camera, centre);
            var screenRight = FreeCameraMotion.Right(pose);
            var towards = Vector3.Normalize((camera - centre) with { Y = 0 });
            Assertions.Check(!fellBack && Vector3.Dot(LightSetupMath.Place(right, centre, yaw, 1).Position - centre, screenRight) > 0.999f,
                $"frame: a light at +X is on the right of the shot (camera at {camera})");
            Assertions.Check(Vector3.Dot(LightSetupMath.Place(front, centre, yaw, 1).Position - centre, towards) > 0.999f,
                $"frame: a light at +Z is towards the camera (camera at {camera})");
            Assertions.Check(Same(LightSetupMath.Place(up, centre, yaw, 1).Position - centre, Vector3.UnitY), $"frame: +Y is up (camera at {camera})");
        }
    }

    static void MirroredAcrossTheShot()
    {
        var centre = new Vector3(10, 1.6f, -4);
        foreach (var yaw in new[] { 0f, 1.1f, -2.7f })
        {
            var local = Shape(LightShapeId.SpotLight) with { Position = new Vector3(1.5f, 0.6f, 0.8f), Rotation = AimAlong(new Vector3(-1.5f, -0.6f, -0.8f)) };
            var world = LightSetupMath.Place(local, centre, yaw, 1);
            var mirrored = LightSetupMath.Mirror(world, centre, yaw);
            Assertions.Check(Same(LightSetupMath.Capture(mirrored, centre, yaw, 1).Position, new Vector3(-1.5f, 0.6f, 0.8f)) && AimsAt(mirrored, centre),
                $"mirror: a light on the shot's right goes as far to its left, still aimed at the head (yaw {yaw})");
            Assertions.Check(Same(LightSetupMath.Mirror(mirrored, centre, yaw).Position, world.Position) && Same(LightSetupMath.Mirror(mirrored, centre, yaw).Rotation, world.Rotation) &&
                             mirrored with { Position = world.Position, Rotation = world.Rotation } == world,
                $"mirror: twice is where it was, and nothing but place and turn changes (yaw {yaw})");
        }
    }

    static void AroundAnActor()
    {
        var head = new Vector3(102.5f, 21.7f, -300.25f);
        var light = Shape(LightShapeId.SpotLight) with { Position = head + new Vector3(3, 1, 2), Rotation = Tilt, Range = 12, Intensity = 3 };
        foreach (var facing in new[] { 0f, 1.1f, -2.7f })
        {
            foreach (var to in new[] { new LightOrbit(0, 0, 2), new LightOrbit(135, 40, 3.5f), new LightOrbit(-179, -60, 0.5f), new LightOrbit(20, 89, 2) })
            {
                var put = LightSetupMath.Orbit(light, head, facing, to);
                var read = LightSetupMath.Around(put.Position, head, facing);
                // World positions this far out hold about 0.03 mm, a tenth of a degree at 89 degrees up.
                Assertions.Check(MathF.Abs(read.Angle - to.Angle) < 0.15f && MathF.Abs(read.Height - to.Height) < 0.02f && MathF.Abs(read.Distance - to.Distance) < 1e-3f,
                    $"around: put at {to} (facing {facing}), it reads back there ({read})");
                Assertions.Check(AimsAt(put, head) && put with { Position = light.Position, Rotation = light.Rotation } == light,
                    $"around: at {to} it points at the head, and nothing but place and turn changes (facing {facing})");
            }
            var front = LightSetupMath.Orbit(light, head, facing, new LightOrbit(0, 0, 2)).Position - head;
            Assertions.Check(Same(front, 2 * Vector3.Transform(Vector3.UnitZ, ScenePlacement.Turn(facing)), 1e-3f), $"around: angle 0 is in front of the actor (facing {facing})");
            // A camera in front of the actor, looking at it.
            var right = FreeCameraMotion.Right(FreeCameraMotion.From(head + front, head));
            Assertions.Check(Vector3.Dot(LightSetupMath.Orbit(light, head, facing, new LightOrbit(90, 0, 1)).Position - head, right) > 0.999f,
                $"around: a positive angle is to the right as seen from the front (facing {facing})");
        }
        Assertions.Check(LightSetupMath.Around(head, head, 1) == default && LightSetupMath.Around(head + 2 * Vector3.UnitY, head, 1) is { Angle: 0, Height: > 89.9f },
            "around: on the head and straight above it still read");
        var held = LightSetupMath.Around(LightSetupMath.Orbit(light, head, 0, new LightOrbit(30, 95, 0)).Position, head, 0);
        Assertions.Check(held.Height < 89.1f && MathF.Abs(held.Distance - LightOrbit.MinDistance) < 1e-3f, "around: held short of straight above and off the head");
    }

    static void PointedKeepsItsRoll()
    {
        var head = new Vector3(10, 1.6f, -4);
        var start = LightSetupMath.PointAt(Shape(LightShapeId.FlatLight) with { Position = head + new Vector3(1.5f, 0.6f, 0.8f), Rotation = Tilt }, head);
        Assertions.Check(AimsAt(start, head) && start.Position == head + new Vector3(1.5f, 0.6f, 0.8f), "point: turned where it is");
        Assertions.Check(Same(LightSetupMath.PointAt(start, head).Rotation, start.Rotation), "point: a light already pointed stays as it is");
        // Every way round, as a drag goes: over the head's front, up near the top, and back.
        var at = LightSetupMath.Around(start.Position, head, 0);
        var light = start;
        for (var step = 1; step <= 360; step++)
            light = LightSetupMath.Orbit(light, head, 0, at with { Angle = at.Angle + step, Height = at.Height + 50 * MathF.Sin(LightSetupMath.Radians(step)) });
        Assertions.Check(Same(light.Position, start.Position, 1e-3f) && Same(light.Rotation, start.Rotation) && AimsAt(light, head),
            "point: carried all the way round, it is turned as it was");
        var upright = LightSetupMath.PointAt(start with { Rotation = LightAim.From(new FreePose(default, 0.4f, -0.3f)) }, head);
        Assertions.Check(MathF.Abs(Vector3.Transform(Vector3.UnitX, upright.Rotation).Y) < 1e-4f, "point: a light held level stays level");
        var down = start with { Position = head + 2 * Vector3.UnitY, Rotation = AimAlong(-Vector3.UnitY) };
        var lowered = LightSetupMath.Orbit(down, head, 0, new LightOrbit(70, 30, 2));
        Assertions.Check(AimsAt(lowered, head) && MathF.Abs(Vector3.Transform(Vector3.UnitX, lowered.Rotation).Y) < 1e-4f, "point: a light that shone straight down leaves there level");
        Assertions.Check(LightSetupMath.PointAt(start with { Position = head }, head).Rotation == start.Rotation, "point: on the target it is left as it is");
        var away = start with { Rotation = LightAim.From(FreeCameraMotion.From(head, start.Position)) };
        Assertions.Check(AimsAt(LightSetupMath.PointAt(away, head), head), "point: one that shone the other way turns round");
    }

    /// <summary>The turn that sends the light's beam axis (<see cref="LightAim.Forward"/>) along <paramref name="direction"/>.</summary>
    private static Quaternion AimAlong(Vector3 direction)
    {
        direction = Vector3.Normalize(direction);
        var axis = Vector3.Cross(LightAim.Forward, direction);
        var angle = MathF.Acos(Math.Clamp(Vector3.Dot(LightAim.Forward, direction), -1, 1));
        return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), angle);
    }

    private static bool AimsAt(LightValues light, Vector3 target) =>
        Vector3.Dot(Vector3.Transform(LightAim.Forward, light.Rotation), Vector3.Normalize(target - light.Position)) > 0.9999f;

    static void AimHoldsOnTheCentre()
    {
        // In the frame, the light at (1.2, 0.9, 1.4) aims at the centre (the origin); the turn is checked through the beam, not the formula.
        var local = Shape(LightShapeId.SpotLight) with { Position = new Vector3(1.2f, 0.9f, 1.4f), Rotation = AimAlong(-new Vector3(1.2f, 0.9f, 1.4f)) };
        Assertions.Check(AimsAt(local, Vector3.Zero), "aim: in the frame the light aims at the centre");
        var centre = new Vector3(40, 2, -12);
        foreach (var (yaw, size) in new[] { (1.1f, 1f), (-2.6f, 2.5f) })
        {
            var placed = LightSetupMath.Place(local, centre, yaw, size);
            Assertions.Check(AimsAt(placed, centre), $"aim: placed at yaw {yaw}, size {size}, it still aims at the centre");
            Assertions.Check(AimsAt(LightSetupMath.Rotate(placed, centre, 0.7f), centre) && AimsAt(LightSetupMath.Scale(placed, centre, 0.4f), centre),
                "aim: after Turn and Size it still aims at the centre");
        }
    }

    static void YawFallback()
    {
        var centre = new Vector3(5, 1.5f, 5);
        var (overhead, fell) = LightSetupMath.Front(centre, centre + new Vector3(0.03f, 3, -0.03f), 1.25f);
        Assertions.Check(fell && Same(overhead, 1.25f), "front: the camera within 5 cm of straight above takes the actor's facing");
        var (below, fellBelow) = LightSetupMath.Front(centre, centre + new Vector3(0, -2, 0.049f), -0.5f);
        Assertions.Check(fellBelow && Same(below, -0.5f), "front: straight below too");
        var (side, fellSide) = LightSetupMath.Front(centre, centre + new Vector3(0, 3, 0.06f), 1.25f);
        Assertions.Check(!fellSide && Same(side, 0), "front: 6 cm off to +Z is the camera's direction, yaw 0");
        var (east, _) = LightSetupMath.Front(centre, centre + new Vector3(4, 0, 0), 0);
        Assertions.Check(Same(east, MathF.PI / 2), "front: a camera along +X gives yaw a quarter turn, as the game's yaw turns +Z to +X");
        Assertions.Check(LightSetupMath.Front(centre, new Vector3(float.NaN, 0, 0), 0.75f) is { FellBack: true } nan && Same(nan.Yaw, 0.75f),
            "front: a camera that isn't finite takes the facing");
    }

    private static LightSetupRecord? Through(LightSetupRecord record, out string? problem) =>
        LightSetupRecords.Read(JsonNode.Parse(LightSetupRecords.Write(record).ToJsonString()), out problem);

    private static bool SameSetup(LightSetupRecord a, LightSetupRecord b) =>
        a.Name == b.Name && a.Description == b.Description && a.Category == b.Category && a.Lights.Count == b.Lights.Count &&
        a.Lights.Zip(b.Lights).All(pair => pair.First == pair.Second && LightRecordScenarios.SameBits(pair.First.Values, pair.Second.Values));

    static void RoundTrip()
    {
        var gobo = ThreePoint with { Lights = [.. ThreePoint.Lights.Take(2), ThreePoint.Lights[0] with { Name = "Slash", Gobo = "bgcommon/texture/gobo.tex" }] };
        var back = Through(gobo, out var problem);
        Assertions.Check(problem == null && back != null && SameSetup(gobo, back), $"record: a setup reads back with every light to the bit, its texture kept ({problem})");
        var json = LightSetupRecords.Write(ThreePoint);
        json.Remove("Description");
        Assertions.Check(LightSetupRecords.Read(JsonNode.Parse(json.ToJsonString()), out _) is { Description: "" }, "record: a missing description reads as empty");
        json["Description"] = null;
        Assertions.Check(LightSetupRecords.Read(JsonNode.Parse(json.ToJsonString()), out _) is { Description: "" }, "record: a null description reads as empty");
        var written = LightSetupRecords.Write(ThreePoint);
        Assertions.Check((int)written["Version"]! == LightSetupRecords.Version && written["Lights"] is JsonArray { Count: 3 } lights && lights[0]!["Anchor"]!.GetValue<string>() == "None",
            "record: the light records as presets write them, anchor None");
    }

    static void Refusals()
    {
        string? Problem(Action<JsonObject> spoil)
        {
            var json = LightSetupRecords.Write(ThreePoint);
            spoil(json);
            return LightSetupRecords.Read(JsonNode.Parse(json.ToJsonString()), out var problem) == null ? problem : null;
        }
        Assertions.Check(Problem(json => json["Version"] = 2)?.Contains("newer") == true && Problem(json => json["Version"] = 0) != null && Problem(json => json.Remove("Version")) != null,
            "refused: a newer version, version 0 or none");
        Assertions.Check(Problem(json => json["Name"] = " ") != null && Problem(json => json.Remove("Name")) != null, "refused: an empty or missing name");
        Assertions.Check(Problem(json => json["Lights"] = new JsonArray())?.Contains("0 lights") == true, "refused: no lights");
        Assertions.Check(Problem(json => json["Lights"] = new JsonArray([.. Enumerable.Range(0, 9).Select(_ => (JsonNode)LightRecords.Write(ThreePoint.Lights[0]))]))?.Contains("9 lights") == true,
            "refused: nine lights");
        Assertions.Check(Problem(json => json["Lights"] = new JsonArray([.. Enumerable.Range(0, 8).Select(_ => (JsonNode)LightRecords.Write(ThreePoint.Lights[0]))])) == null,
            "refused: not eight lights");
        Assertions.Check(Problem(json => json["Lights"]![1]!["Anchor"] = "Target")?.Contains("Light 2 is placed relative to an actor") == true, "refused: a light with an anchor");
        var link = BoneLinkRecords.Write(new BoneLinkRecord(Guid.NewGuid(), "j_kao", Vector3.Zero, Quaternion.Identity));
        Assertions.Check(Problem(json => json["Lights"]![0]![BoneLinkRecords.Key] = link)?.Contains("attached to a bone") == true, "refused: a light with a bone link");
        Assertions.Check(Problem(json => json["Lights"]![2]!["LightFlags"] = 64) is { } bad && bad.Contains("light 3") && bad.Contains("light flags") && !bad.Contains("light record"),
            "refused: a light a light record read refuses, saying which and why");
        Assertions.Check(Problem(json => json["Lights"] = "three") != null && Problem(json => json.Remove("Lights")) != null, "refused: lights that aren't a list, or none");
        Assertions.Check(Problem(json => json["Description"] = new string('x', LightSetupRecords.MaxDescription + 1)) != null && Problem(json => json["Description"] = 5) != null,
            "refused: a description too long, or not text");
        Assertions.Check(LightSetupRecords.Read(new JsonArray(), out var array) == null && array != null && LightSetupRecords.Read(null, out _) == null, "refused: something that isn't an object");
        Assertions.Check(Problem(_ => { }) == null, "refused: nothing, when nothing is spoilt");
    }

    private static string TempFolder()
    {
        var temp = Path.Combine(Path.GetTempPath(), "ip-light-setups-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        return temp;
    }

    static void StoreKeepsSetups()
    {
        var temp = TempFolder();
        try
        {
            var file = Path.Combine(temp, LightSetupStore.FileName);
            var store = new LightSetupStore(temp);
            Assertions.Check(store.Setups.Count == 0 && store.Problem == null && !File.Exists(file), "store: a new store is empty and writes nothing");
            Assertions.Check(store.Save(ThreePoint with { Name = "  Mine  " }) == null && store.Save(ThreePoint with { Name = "Other" }) == null, "store: two setups saved");
            var reread = new LightSetupStore(temp);
            Assertions.Check(reread.Setups.Count == 2 && reread.Setups[0].Name == "Mine" && SameSetup(reread.Setups[0], ThreePoint with { Name = "Mine" }) &&
                             Directory.GetFiles(temp).SequenceEqual([file]),
                "store: read back by a new store, names trimmed, in order, written atomically");
            Assertions.Check(store.Save(ThreePoint with { Name = "MINE", Description = "Changed" }) == null && store.Setups.Count == 2 && store.Setups[0] is { Name: "MINE", Description: "Changed" },
                "store: saving a name again (case ignored) replaces it where it stands");
            Assertions.Check(store.Save(ThreePoint with { Name = "" }) == LightSetupStore.NoName && store.Save(ThreePoint with { Name = new string('x', LightSetupStore.MaxName + 1) }) == LightSetupStore.TooLong,
                "store: an empty or too long name is refused");
            var anchored = ThreePoint with { Name = "Anchored", Lights = [ThreePoint.Lights[0] with { Anchor = CameraAnchor.Target }] };
            Assertions.Check(store.Save(anchored) != null && store.Find("anchored") == null, "store: a setup a read would refuse isn't kept");
            Assertions.Check(store.Rename("mine", "other") == LightSetupStore.Taken && store.Rename("nope", "x") == LightSetupStore.NoSetup && store.Rename("mine", "Kept") == null &&
                             new LightSetupStore(temp).Find("kept") != null,
                "store: rename refuses a taken name or a missing setup, and keeps the new name in the file");
            Assertions.Check(store.Delete("other") == null && store.Delete("other") == LightSetupStore.NoSetup && new LightSetupStore(temp).Setups.Count == 1, "store: delete");
        }
        finally { Directory.Delete(temp, true); }
    }

    static void StoreOverlayNeverWrites()
    {
        var temp = TempFolder();
        try
        {
            var file = Path.Combine(temp, LightSetupStore.FileName);
            var store = new LightSetupStore(temp);
            store.Save(ThreePoint with { Name = "Kept" });
            var bytes = File.ReadAllBytes(file);
            Assertions.Check(store.Save(ThreePoint with { Name = "Test" }, persist: false) == null && store.Rename("Kept", "Renamed", persist: false) == null &&
                             store.Delete("Test", persist: false) == null && store.Save(ThreePoint with { Name = "Extra" }, persist: false) == null,
                "overlay: a test saves, renames and deletes");
            Assertions.Check(store.Unsaved && store.Setups.Select(setup => setup.Name).SequenceEqual(["Renamed", "Extra"]), "overlay: the store shows the test's copy");
            Assertions.Check(File.ReadAllBytes(file).AsSpan().SequenceEqual(bytes) && new LightSetupStore(temp).Setups.Select(setup => setup.Name).SequenceEqual(["Kept"]),
                "overlay: the file is untouched, byte for byte");
            store.DropUnsaved();
            Assertions.Check(!store.Unsaved && store.Setups.Select(setup => setup.Name).SequenceEqual(["Kept"]), "overlay: dropped, the saved setups are back");
        }
        finally { Directory.Delete(temp, true); }
    }

    static void StoreBadRead()
    {
        var temp = TempFolder();
        try
        {
            var warnings = new List<string>();
            var file = Path.Combine(temp, LightSetupStore.FileName);
            var good = LightSetupRecords.Write(ThreePoint with { Name = "Good" });
            var bad = LightSetupRecords.Write(ThreePoint with { Name = "Bad" });
            bad["Lights"] = new JsonArray();
            var twin = LightSetupRecords.Write(ThreePoint with { Name = "GOOD" });
            File.WriteAllText(file, new JsonObject { ["Version"] = 1, ["Setups"] = new JsonArray(good, bad, twin) }.ToJsonString());
            var original = File.ReadAllText(file);
            var partial = new LightSetupStore(temp, warnings.Add);
            Assertions.Check(partial.Setups.Count == 1 && partial.Setups[0].Name == "Good" && warnings.Count == 1 && File.ReadAllText(file + ".bak") == original &&
                             partial.Problem?.EndsWith($"backed up as {LightSetupStore.FileName}.bak.") == true,
                $"bad read: a setup with no lights and a repeated name are skipped with one warning, the file kept as .bak ({partial.Problem})");
            File.WriteAllText(file, "not json");
            var broken = new LightSetupStore(temp);
            Assertions.Check(broken.Setups.Count == 0 && broken.Problem?.EndsWith(".1.bak.") == true && File.ReadAllText(file + ".1.bak") == "not json",
                "bad read: a file that isn't JSON loads empty and is kept as .1.bak");
            Assertions.Check(broken.Save(ThreePoint with { Name = "New" }) == null && new LightSetupStore(temp).Setups.Count == 1, "bad read: once backed up, a save writes the file");
        }
        finally { Directory.Delete(temp, true); }
    }

    static void ShippedListReads()
    {
        var catalog = LightSetupCatalog.Load();
        string[] first = ["Three-point", "Rembrandt", "Loop", "Butterfly", "Clamshell", "Split", "Rim", "High-key", "Low-key", "Two-colour"];
        string[] added =
        [
            "Soft clamshell", "Hard split", "Broad", "Short", "Softbox high-key", "Spot low-key", "Strip rim", "Beauty ring",
            "Noir window", "Two-tone neon", "Moonlight", "Sunset", "Overhead interrogation", "Under-light",
            "Candlelit table", "Desk lamp", "Fireside", "TV glow", "Street lamp", "Stage spot",
        ];
        Assertions.Check(catalog.Problem == null && catalog.Setups.Select(setup => setup.Name).SequenceEqual([.. first, .. added]),
            $"built in: the shipped list reads whole, the ten setups of L6 then the twenty of L3, in order ({catalog.Problem}; {string.Join(", ", catalog.Setups.Select(setup => setup.Name))})");
        Assertions.Check(catalog.Setups.Select(setup => setup.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == catalog.Setups.Count &&
                         catalog.Setups.All(setup => LightSetupStore.NameProblem(setup.Name) == null),
            "built in: every name is unique (case ignored) and usable");
        Assertions.Check(catalog.Setups.Take(first.Length).All(setup => setup.Category == (setup.Name == "Two-colour" ? LightSetupRecords.Cinematic : LightSetupRecords.Portrait)),
            "built in: the ten setups of L6 are portraits, but Two-colour, which is cinematic");
        foreach (var setup in catalog.Setups)
        {
            Assertions.Check(setup.Description.Length > 0 && setup.Lights.Count > 0 && setup.Lights.All(light => light.Anchor == CameraAnchor.None && light.Link == null && light.Gobo == null),
                $"built in: {setup.Name} has a description and at least one plain light");
            Assertions.Check(setup.Category is { } category && LightSetupRecords.Categories.Contains(category), $"built in: {setup.Name} has a built-in category ({setup.Category})");
            Assertions.Check(setup.Lights.All(light => light.Values.LightShape == (uint)LightShapeId.PointLight || AimsAt(light.Values, Vector3.Zero)),
                $"built in: every beam of {setup.Name} aims at the centre");
            // The fields stay the truth: a light names a fixture only while its values are that fixture's.
            foreach (var light in setup.Lights.Where(light => light.Fixture != null))
                Assertions.Check(LightFixtures.Find(light.Fixture) is { } fixture && fixture.Name == light.Fixture && LightFixtures.Kept(light.Fixture, light.Values) == light.Fixture,
                    $"built in: {setup.Name}/{light.Name} is the fixture {light.Fixture} it names");
        }
        Assertions.Check(catalog.Setups.Skip(first.Length).Count(setup => setup.Lights.Any(light => light.Fixture != null)) >= 18 &&
                         catalog.Setups.Take(first.Length).All(setup => setup.Lights.All(light => light.Fixture == null)),
            "built in: the L3 setups use the fixtures, the L6 ones stay plain");
        // Flags: 1 reflections, 2 dynamic shadows, 4 character shadows. Rims and backs cast character shadows so they don't light through the head.
        var lights = catalog.Setups.SelectMany(setup => setup.Lights.Select(light => (Where: $"{setup.Name}/{light.Name}", light.Values))).ToList();
        string[] firstRims = ["Three-point/Back", "Rim/Rim left", "Rim/Rim right", "Two-colour/Teal"];
        var firstLights = lights.Where(light => first.Contains(light.Where[..light.Where.IndexOf('/')])).ToList();
        Assertions.Check(firstLights.Where(light => light.Values.LightFlags == 5).Select(light => light.Where).SequenceEqual(firstRims),
            $"built in: of L6's, the rims, the back and the teal light, and only they, reflect and cast character shadows ({string.Join(", ", firstLights.Where(light => light.Values.LightFlags == 5).Select(light => light.Where))})");
        var behind = lights.Where(light => light.Values.Position.Z < 0 && light.Values.LightShape != (uint)LightShapeId.PointLight).ToList();
        Assertions.Check(behind.Count > 10 && behind.All(light => (light.Values.LightFlags & 4) != 0),
            $"built in: every beam from behind the head casts character shadows ({string.Join(", ", behind.Where(light => (light.Values.LightFlags & 4) == 0).Select(light => light.Where))})");
        Assertions.Check(lights.Where(light => light.Where.EndsWith("/Key") || light.Where == "Two-colour/Orange").All(light => light.Values.LightFlags == 7) &&
                         lights.Where(light => light.Where.EndsWith("/Fill")).All(light => light.Values.LightFlags == 1),
            "built in: keys cast every shadow, front fills only reflect");
        var both = new LightSetupCatalog([ThreePoint]);
        var yours = new LightSetupStore(null);
        yours.Save(ThreePoint with { Description = "Mine" });
        Assertions.Check(both.Find("three-point") is { Description: "Key, fill and back." } && yours.Find("Three-point") is { Description: "Mine" },
            "built in: a name may be in both lists, each found in its own");
    }

    /// <summary>L3: the category is optional, so a record from before it reads and writes back as it was; one given is kept, trimmed.</summary>
    static void CategoryRoundTrips()
    {
        var old = LightSetupRecords.Write(ThreePoint);
        old.Remove(LightSetupRecords.CategoryKey);
        var read = LightSetupRecords.Read(JsonNode.Parse(old.ToJsonString()), out var problem);
        Assertions.Check(problem == null && read is { Category: null } && SameSetup(read, ThreePoint), $"category: a record from before it reads with none, the rest unchanged ({problem})");
        var again = Through(read!, out problem);
        Assertions.Check(problem == null && again != null && SameSetup(again, ThreePoint) && LightSetupRecords.Write(read!)[LightSetupRecords.CategoryKey] == null,
            "category: written and read again it is the same record, still with none");
        var scene = ThreePoint with { Category = LightSetupRecords.Scene };
        Assertions.Check(Through(scene, out problem) is { Category: LightSetupRecords.Scene } back && SameSetup(back, scene), $"category: one given round-trips ({problem})");
        string? Read(JsonNode? category)
        {
            var json = LightSetupRecords.Write(ThreePoint);
            json[LightSetupRecords.CategoryKey] = category;
            return LightSetupRecords.Read(JsonNode.Parse(json.ToJsonString()), out _)?.Category;
        }
        Assertions.Check(Read("  ") == null && Read(" Neon ") == "Neon" && Read(null) == null, "category: blank or null reads as none; text is trimmed");
        var tooLong = LightSetupRecords.Write(ThreePoint);
        tooLong[LightSetupRecords.CategoryKey] = new string('x', LightSetupRecords.MaxCategory + 1);
        var notText = LightSetupRecords.Write(ThreePoint);
        notText[LightSetupRecords.CategoryKey] = 3;
        Assertions.Check(LightSetupRecords.Read(JsonNode.Parse(tooLong.ToJsonString()), out var why) == null && why?.Contains("category") == true &&
                         LightSetupRecords.Read(JsonNode.Parse(notText.ToJsonString()), out _) == null,
            $"category: one too long or not text is refused ({why})");
        Assertions.Check(LightSetupRecords.Shown(null) == LightSetupRecords.Other && LightSetupRecords.Shown(" ") == LightSetupRecords.Other &&
                         LightSetupRecords.Shown("portrait") == LightSetupRecords.Portrait && LightSetupRecords.Shown("OTHER") == LightSetupRecords.Other &&
                         LightSetupRecords.Shown(" Neon ") == "Neon",
            "category: none is listed as Other, a known one in its own spelling, any other as written");
        var store = new LightSetupStore(null);
        Assertions.Check(store.Save(ThreePoint with { Category = "  Scene " }) == null && store.Find("Three-point") is { Category: "Scene" } &&
                         store.Save(ThreePoint with { Name = "Bare", Category = " " }) == null && store.Find("Bare") is { Category: null },
            "category: your store keeps it trimmed, a blank one as none");
    }

    /// <summary>L3: the setup list's headings come in a fixed order, keep the list's order under each, and a search matches the name, description or category.</summary>
    static void ListGroupsAndSearches()
    {
        LightSetupRecord Setup(string name, string? category, string description = "") => ThreePoint with { Name = name, Category = category, Description = description };
        LightSetupRecord[] list =
        [
            Setup("A", LightSetupRecords.Scene), Setup("B", LightSetupRecords.Portrait), Setup("C", null), Setup("D", "Neon"),
            Setup("E", LightSetupRecords.Cinematic, "Warm glow at dusk."), Setup("F", "portrait"), Setup("G", "neon"), Setup("Zed", "Aurora"),
        ];
        string Shape(IReadOnlyList<(string Category, IReadOnlyList<LightSetupRecord> Setups)> groups) =>
            string.Join(" | ", groups.Select(group => $"{group.Category}: {string.Join(",", group.Setups.Select(setup => setup.Name))}"));
        var all = Shape(LightSetupList.Group(list, ""));
        Assertions.Check(all == "Portrait: B,F | Cinematic: E | Scene: A | Aurora: Zed | Neon: D,G | Other: C",
            $"list: Portrait, Cinematic, Scene, then the others by name, Other last; each keeps the list's order, case ignored ({all})");
        Assertions.Check(Shape(LightSetupList.Group(list, "  ")) == all && Shape(LightSetupList.Group(list, null)) == all, "list: a blank search keeps every setup");
        Assertions.Check(Shape(LightSetupList.Group(list, "GLOW")) == "Cinematic: E", "list: a search matches the description, case ignored");
        Assertions.Check(Shape(LightSetupList.Group(list, "port")) == "Portrait: B,F" && Shape(LightSetupList.Group(list, "other")) == "Other: C",
            "list: a search matches the category shown, Other for none");
        Assertions.Check(Shape(LightSetupList.Group(list, " ZED ")) == "Aurora: Zed", "list: a search matches the name, trimmed");
        Assertions.Check(LightSetupList.Group(list, "zzz").Count == 0, "list: nothing matches, no heading is left");
        Assertions.Check(list.Where(setup => LightSetupList.Listed(setup, "NEON", null)).Select(setup => setup.Name).SequenceEqual(["D", "G"]) &&
                         list.Where(setup => LightSetupList.Listed(setup, "other", null)).Select(setup => setup.Name).SequenceEqual(["C"]) &&
                         list.Where(setup => LightSetupList.Listed(setup, "Portrait", "f")).Select(setup => setup.Name).SequenceEqual(["F"]) &&
                         list.Count(setup => LightSetupList.Listed(setup, null, null)) == list.Length,
            "list: the Bridge filter by heading (case ignored, Other for none) and search");
        Assertions.Check(list.Count(setup => LightSetupList.Listed(setup, "  ", null)) == list.Length && list.Count(setup => LightSetupList.Listed(setup, " neon ", null)) == 2,
            "list: a blank category is no filter; one is trimmed");

        // Yours are all listed under Yours: their search and the Bridge filter see that heading, never their own category or Other.
        LightSetupRecord[] mine = [Setup("Mine", null, "Dim glow."), Setup("Studio", LightSetupRecords.Portrait)];
        Assertions.Check(mine.All(setup => LightSetupList.Heading(setup, yours: true) == LightSetupList.Yours) && LightSetupList.Heading(mine[0]) == LightSetupRecords.Other,
            "yours: the heading is Yours, whatever the category");
        Assertions.Check(!LightSetupList.Matches(mine[0], "t", yours: true) && LightSetupList.Matches(mine[0], "t") &&
                         mine.Count(setup => LightSetupList.Matches(setup, "other", yours: true)) == 0 && mine.Count(setup => LightSetupList.Matches(setup, "portrait", yours: true)) == 0,
            "yours: the search doesn't see Other or the category (t no longer finds a setup through Other)");
        Assertions.Check(mine.All(setup => LightSetupList.Matches(setup, "YOURS", yours: true)) && LightSetupList.Matches(mine[0], "glow", yours: true) &&
                         LightSetupList.Matches(mine[1], "stud", yours: true) && !LightSetupList.Matches(mine[0], "stud", yours: true),
            "yours: the search matches the name, the description and the heading Yours");
        Assertions.Check(mine.All(setup => LightSetupList.Listed(setup, "yours", null, yours: true)) && !mine.Any(setup => LightSetupList.Listed(setup, "Other", null, yours: true)) &&
                         !mine.Any(setup => LightSetupList.Listed(setup, "Portrait", null, yours: true)) && !list.Any(setup => LightSetupList.Listed(setup, "Yours", null)),
            "yours: the Bridge's category Yours keeps only yours; Other and Portrait none of them");
        var shipped = LightSetupList.Group(LightSetupCatalog.Load().Setups, "");
        Assertions.Check(shipped.Select(group => group.Category).SequenceEqual(LightSetupRecords.Categories) && shipped.Sum(group => group.Setups.Count) == 30,
            $"list: the shipped setups fall under Portrait, Cinematic and Scene only ({Shape(shipped)})");
        Assertions.Check(LightSetupList.Group(LightSetupCatalog.Load().Setups, "candle") is [{ Category: LightSetupRecords.Scene } candles] && candles.Setups.Any(setup => setup.Name == "Candlelit table"),
            "list: a search for candle finds Candlelit table under Scene");
    }

    /// <summary>A game that makes lights at addresses, keeping the values written; the create numbered <see cref="FailCreate"/> (from 1) fails.</summary>
    private sealed class FakeGame : ILightGame
    {
        public readonly Dictionary<nint, LightValues> Live = [];
        public int Creates;
        public int FailCreate;
        private nint next = 0x1000;

        public bool InGPose { get; set; } = true;

        public bool Unloading => false;

        public FreePose? CameraPose => new FreePose(Vector3.Zero, 0, 0);

        public (nint Address, string? Problem) Create(LightValues values, LightFields fields)
        {
            if (++Creates == FailCreate)
                return (0, "The game refused the light.");
            next += 0x100;
            Live[next] = default(LightValues).With(values, fields);
            return (next, null);
        }

        public bool Alive(nint address) => Live.ContainsKey(address);

        public LightRead? Read(nint address) => Live.TryGetValue(address, out var values) ? new LightRead(values, 0, true) : null;

        public bool Write(nint address, LightValues values, LightFields fields)
        {
            Live[address] = Live[address].With(values, fields);
            return true;
        }

        public bool SetVisible(nint address, bool visible) => Alive(address);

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

    private sealed class Fixture
    {
        public readonly FakeGame Game = new();
        public readonly LightList Lights;
        public readonly SceneTree Tree = new();
        public readonly LightSetupGroups Groups;

        public Fixture()
        {
            Lights = new LightList(Game);
            Groups = new LightSetupGroups(Lights, Tree);
        }

        public LightValues Read(int id) => Lights.Read(id)!.Value.Values;
    }

    private static readonly Vector3 Centre = new(-20, 1.55f, 33);
    private static readonly ActorId Alice = new(201, 0x5000);

    static void PlaceMakesAFolder()
    {
        var f = new Fixture();
        var (folder, problem, note) = f.Groups.Place(ThreePoint, Centre, 0.8f, Alice);
        var tree = folder is { } id ? f.Tree.Find(id) : null;
        Assertions.Check(problem == null && note == null && tree is { Name: "Three-point", Kind: SceneGroup.Lights, Parent: null } && f.Lights.Count == 3,
            $"place: three lights and a Lights folder named for the setup ({problem})");
        var ids = f.Groups.Lights(folder!.Value);
        Assertions.Check(ids.Count == 3 && ids.Select(light => f.Lights.Find(light)!.Label).SequenceEqual(["Key", "Fill", "Back"]), "place: every light in the folder, labelled with its name");
        Assertions.Check(ids.Zip(ThreePoint.Lights).All(pair => Alike(LightSetupMath.Place(pair.Second.Values, Centre, 0.8f, 1), f.Read(pair.First))),
            "place: each light where the frame puts it");
        Assertions.Check(f.Lights.Find(ids[1]) is { Hidden: true } && f.Lights.Find(ids[0]) is { Hidden: false }, "place: a light saved off is made off");
        Assertions.Check(f.Groups.Find(folder.Value) == new LightSetupGroup(Centre, 0.8f, 1, 0, 1, Alice), "place: the folder gets the centre, Size 1, Turn 0, Strength 1");

        var textured = ThreePoint with { Lights = [ThreePoint.Lights[0] with { Gobo = "bgcommon/texture/gobo.tex" }] };
        var (kept, refused, why) = f.Groups.Place(textured, Centre, 0, Alice);
        Assertions.Check(kept != null && refused == null && why?.Contains("Game file not found") == true && f.Lights.Count == 4,
            $"place: a light whose texture failed stays, with the note ({why})");
    }

    static void FailedThirdLightLeavesNothing()
    {
        var f = new Fixture();
        f.Game.FailCreate = 3;
        var (folder, problem, _) = f.Groups.Place(ThreePoint, Centre, 0, Alice);
        Assertions.Check(folder == null && problem?.Contains("The game refused the light.") == true && problem.Contains("Three-point"),
            $"all or nothing: the third light's failure is said ({problem})");
        Assertions.Check(f.Lights.Count == 0 && f.Game.Live.Count == 0 && f.Tree.Count == 0 && f.Groups.Count == 0,
            "all or nothing: the two lights made are deleted from the game, and no folder or centre is left");
    }

    static void FolderRefusedLeavesNothing()
    {
        var f = new Fixture();
        var (folder, problem, _) = f.Groups.Place(ThreePoint with { Name = new string('x', SceneRecords.MaxText + 1) }, Centre, 0, Alice);
        Assertions.Check(folder == null && problem != null && f.Lights.Count == 0 && f.Game.Live.Count == 0 && f.Tree.Count == 0 && f.Groups.Count == 0,
            $"all or nothing: a folder that can't be made deletes the lights made ({problem})");
        f.Game.InGPose = false;
        Assertions.Check(f.Groups.Place(ThreePoint, Centre, 0, Alice) is { Folder: null, Problem: { } outside } && outside.Contains(LightList.NotInGPose) && f.Tree.Count == 0, "all or nothing: outside GPose nothing is made");
        f.Game.InGPose = true;
        Assertions.Check(f.Groups.Place(ThreePoint with { Lights = [] }, Centre, 0, Alice).Problem != null && f.Lights.Count == 0, "place: a setup with no lights is refused");
    }

    static void ControlsOnCurrentValues()
    {
        var f = new Fixture();
        var folder = f.Groups.Place(ThreePoint, Centre, 1.3f, Alice).Folder!.Value;
        var key = f.Groups.Lights(folder)[0];
        // Moved by hand: 30 cm along X and 10 cm up.
        var moved = f.Read(key).Position + new Vector3(0.3f, 0.1f, 0);
        f.Lights.Set(key, default(LightValues) with { Position = moved }, LightFields.Position);
        var before = f.Groups.Lights(folder).Select(f.Read).ToList();

        Assertions.Check(f.Groups.SetSize(folder, 2) == null && Same(f.Read(key).Position, Centre + 2 * (moved - Centre)),
            "controls: Size 2 doubles the hand-moved light's offset from the centre");
        Assertions.Check(f.Groups.SetTurn(folder, 90) == null && Same(f.Read(key).Position, Centre + Vector3.Transform(2 * (moved - Centre), ScenePlacement.Turn(MathF.PI / 2))) &&
                         Same(f.Read(key).Position.Y, Centre.Y + 2 * (moved.Y - Centre.Y)),
            "controls: Turn 90 turns it about the centre's vertical axis, its height kept");
        Assertions.Check(Same(f.Read(key).Rotation, ScenePlacement.Turn(MathF.PI / 2) * before[0].Rotation), "controls: and turns the light with it");
        Assertions.Check(f.Groups.SetStrength(folder, 3) == null && Same(f.Read(key).Intensity, 3 * 4 * before[0].Intensity),
            "controls: Strength 3 triples the intensity Size 2 quadrupled");
        Assertions.Check(f.Groups.Find(folder) is { Size: 2, Turn: 90, Strength: 3 }, "controls: the group shows the values");

        Assertions.Check(f.Groups.SetSize(folder, 1) == null && f.Groups.SetTurn(folder, 0) == null && f.Groups.SetStrength(folder, 1) == null &&
                         f.Groups.Lights(folder).Select(f.Read).Zip(before).All(pair => Alike(pair.Second, pair.First)),
            "controls: back to 1, 0 and 1, every light is where it was, the hand move kept");

        Assertions.Check(f.Groups.SetSize(folder, 100) == null && f.Groups.Find(folder)!.Size == LightSetupMath.MaxSize && f.Groups.SetSize(folder, 0) == null &&
                         f.Groups.Find(folder)!.Size == LightSetupMath.MinSize,
            "controls: Size is held to 0.25 to 4, never 0");
        Assertions.Check(f.Groups.SetStrength(folder, 0) == null && f.Groups.Find(folder)!.Strength == LightSetupMath.MinStrength && f.Groups.SetStrength(folder, float.NaN) == null &&
                         f.Groups.Find(folder)!.Strength == 1 && f.Groups.SetTurn(folder, 500) == null && f.Groups.Find(folder)!.Turn == LightSetupMath.MaxTurn,
            "controls: Strength is held to 0.05 to 10 and Turn to -180 to 180; a value that isn't a number goes back to the start");
        f.Groups.SetSize(folder, 1);
        f.Groups.SetTurn(folder, 0);
        Assertions.Check(f.Groups.Lights(folder).Select(f.Read).Zip(before).All(pair => Alike(pair.Second, pair.First)), "controls: from the limits back to the start, every light as it was");
    }

    /// <summary>GPose Together (gpose-together-map 3.14): a light another member is editing is skipped by the folder's controls and named; the folder says it is held.</summary>
    static void HeldLightsSkipped()
    {
        var f = new Fixture();
        var folder = f.Groups.Place(ThreePoint, Centre, 0, Alice).Folder!.Value;
        var ids = f.Groups.Lights(folder);
        Assertions.Check(f.Groups.Held(folder) == null, "held: without Together nothing is held");
        f.Groups.HeldBy = id => id == ids[1] ? "Ada is editing this light." : null;
        Assertions.Check(f.Groups.Held(folder) == "Ada is editing this light.", $"held: the folder says why its controls are off ({f.Groups.Held(folder)})");
        var before = ids.Select(f.Read).ToList();
        var why = f.Groups.SetStrength(folder, 2);
        var after = ids.Select(f.Read).ToList();
        Assertions.Check(why == "Fill was skipped: Ada is editing this light." && Same(after[0].Intensity, before[0].Intensity * 2) && after[1] == before[1],
            $"held: Strength changes the others and skips the held light, named ({why})");
        f.Groups.HeldBy = null;
        Assertions.Check(f.Groups.SetStrength(folder, 1) == null && f.Groups.Held(folder) == null, "held: let go, the controls reach every light again");
    }

    static void SizeScalesRangeAndIntensity()
    {
        var f = new Fixture();
        var folder = f.Groups.Place(ThreePoint, Centre, 0, Alice).Folder!.Value;
        var before = f.Groups.Lights(folder).Select(f.Read).ToList();
        f.Groups.SetSize(folder, 0.5f);
        var after = f.Groups.Lights(folder).Select(f.Read).ToList();
        Assertions.Check(Same(after[0].Range, before[0].Range * 0.5f) && Same(after[1].Range, before[1].Range * 0.5f),
            "size: Size 0.5 halves the spot's and point's ranges");
        Assertions.Check(Same(after[0].Intensity, before[0].Intensity * 0.25f) && Same(after[1].Intensity, before[1].Intensity * 0.25f),
            "size: Size 0.5 quarters the spot's and point's intensities");
        Assertions.Check(after[2].Range == before[2].Range && after[2].Intensity == before[2].Intensity && Same(after[2].Position, Centre + 0.5f * (before[2].Position - Centre)),
            "size: a world light moves in and keeps its range and intensity");
        f.Groups.SetSize(folder, 2);
        var doubled = f.Groups.Lights(folder).Select(f.Read).ToList();
        Assertions.Check(Same(doubled[0].Range, before[0].Range * 2) && Same(doubled[0].Intensity, before[0].Intensity * 4) && Same(doubled[1].Intensity, before[1].Intensity * 4),
            "size: then Size 2, against Size 1: twice the range, four times the intensity");
    }

    /// <summary>A light's intensity follows its own falloff curve (d^-(n+1), S0): by the size for a linear light, its square for quadratic, its cube for cubic.</summary>
    static void SizeFollowsEachFalloff()
    {
        var centre = new Vector3(3, 1.5f, -2);
        var spot = Shape(LightShapeId.SpotLight) with { Position = new Vector3(0.5f, 1, 2), Intensity = 0.8f };
        foreach (var (type, power) in new[] { (0u, 1f), (1u, 2f), (2u, 3f) })
        {
            var local = spot with { FalloffType = type };
            foreach (var size in new[] { 0.25f, 0.5f, 2f, 4f })
            {
                var placed = LightSetupMath.Place(local, centre, 0.4f, size);
                Assertions.Check(Same(placed.Intensity, 0.8f * MathF.Pow(size, power)) && Same(LightSetupMath.Capture(placed, centre, 0.4f, size).Intensity, 0.8f) &&
                                 Same(LightSetupMath.Scale(local, centre, size).Intensity, 0.8f * MathF.Pow(size, power)),
                    $"falloff type {type} at size {size}: place, capture and Size scale the intensity by size^{power}");
                // The subject at the centre: as bright at any size, on the light's own curve.
                var distance = local.Position.Length();
                Assertions.Check(Same(placed.Intensity * MathF.Pow(distance * size, -power), local.Intensity * MathF.Pow(distance, -power)),
                    $"falloff type {type} at size {size}: the centre as bright as at size 1");
            }
        }
        var f = new Fixture();
        var setup = new LightSetupRecord("Mixed", "", [new LightRecord("Linear", spot with { FalloffType = 0 }), new LightRecord("Cubic", spot with { FalloffType = 2 })]);
        var folder = f.Groups.Place(setup, Centre, 0, Alice).Folder!.Value;
        var before = f.Groups.Lights(folder).Select(f.Read).ToList();
        f.Groups.SetSize(folder, 2);
        var after = f.Groups.Lights(folder).Select(f.Read).ToList();
        Assertions.Check(Same(after[0].Intensity, before[0].Intensity * 2) && Same(after[1].Intensity, before[1].Intensity * 8),
            "the folder's Size 2: a linear light twice as bright, a cubic one eight times");
        var saved = f.Groups.Capture(folder, "Again", "").Setup!;
        Assertions.Check(Same(saved.Lights[0].Values.Intensity, 0.8f) && Same(saved.Lights[1].Values.Intensity, 0.8f), "saved at Size 2: back to the setup's own intensities");
    }

    static void MembershipFollowsTheFolder()
    {
        var f = new Fixture();
        var folder = f.Groups.Place(ThreePoint, Centre, 0, Alice).Folder!.Value;
        var outside = f.Lights.Load(Shape(LightShapeId.PointLight) with { Position = Centre + Vector3.UnitX, Intensity = 2 }, true).Light!.Id;
        var fill = f.Groups.Lights(folder)[1];
        f.Tree.Move(SceneNode.Of(SceneItem.Light(fill)), null);
        var (inner, _) = f.Tree.Create("Inner", SceneGroup.Lights, folder);
        f.Tree.Move(SceneNode.Of(SceneItem.Light(outside)), inner);
        var fillBefore = f.Read(fill).Intensity;
        f.Groups.SetStrength(folder, 2);
        Assertions.Check(Same(f.Read(outside).Intensity, 4) && f.Read(fill).Intensity == fillBefore,
            "members: a light dragged in (into a folder inside) joins; one dragged out leaves");
        Assertions.Check(f.Groups.Lights(folder).Count == 3 && f.Groups.Lights(folder).Contains(outside) && !f.Groups.Lights(folder).Contains(fill), "members: the folder's lights as it holds them now");
        f.Lights.Delete(outside);
        Assertions.Check(f.Groups.SetStrength(folder, 1) == null, "members: a light gone is skipped");
    }

    static void SaveFromAChangedGroup()
    {
        var f = new Fixture();
        var folder = f.Groups.Place(ThreePoint, Centre, -2.2f, Alice).Folder!.Value;
        f.Groups.SetSize(folder, 1.7f);
        f.Groups.SetTurn(folder, -65);
        f.Groups.SetStrength(folder, 2.5f);
        var (setup, problem) = f.Groups.Capture(folder, " Mine ", " Changed ");
        Assertions.Check(problem == null && setup is { Name: "Mine", Description: "Changed" } && setup.Lights.Select(light => light.Name).SequenceEqual(["Key", "Fill", "Back"]),
            $"save: the folder's lights as a setup, named and labelled ({problem})");
        Assertions.Check(setup != null && setup.Lights.Zip(ThreePoint.Lights).All(pair => Alike(pair.Second.Values, pair.First.Values, 2.5f)),
            "save: positions, turns and ranges as the setup placed (Size and Turn taken out), intensities with the Strength in them");
        Assertions.Check(setup != null && setup.Lights.All(light => light.Anchor == CameraAnchor.None && light.Link == null) && setup.Lights[1].Visible == false,
            "save: no anchor, no link, a light off saved off");

        // A light moved by hand is saved where it is, in the frame of the group as it stands.
        var key = f.Groups.Lights(folder)[0];
        var group = f.Groups.Find(folder)!;
        var spot = f.Read(key).Position + new Vector3(0, 0.5f, 0);
        f.Lights.Set(key, default(LightValues) with { Position = spot }, LightFields.Position);
        var again = f.Groups.Capture(folder, "Moved", "").Setup!;
        Assertions.Check(Same(LightSetupMath.Place(again.Lights[0].Values, group.Centre, group.Front, group.Size).Position, spot), "save: a hand-moved light is saved where it is");
        Assertions.Check(Same(again.Lights[0].Values.Position.Y, ThreePoint.Lights[0].Values.Position.Y + 0.5f / 1.7f), "save: its move divided by the Size");

        var empty = f.Tree.Create("Empty", SceneGroup.Lights).Folder!.Value;
        Assertions.Check(f.Groups.Capture(empty, "x", "").Problem == LightSetupGroups.NoCentre, "save: a folder with no centre is refused");
        f.Groups.SetCentre(empty, Centre, 0, null);
        Assertions.Check(f.Groups.Capture(empty, "x", "").Problem == LightSetupGroups.NoLights, "save: a folder with no lights is refused");
        foreach (var _ in Enumerable.Range(0, 9))
            f.Tree.Move(SceneNode.Of(SceneItem.Light(f.Lights.Load(Shape(LightShapeId.PointLight), true).Light!.Id)), empty);
        Assertions.Check(f.Groups.Capture(empty, "x", "").Problem?.Contains("up to 8") == true, "save: more than eight lights is refused");
    }

    static void PlaceResizeSaveRoundTrips()
    {
        var f = new Fixture();
        var first = f.Groups.Place(ThreePoint, Centre, 0.6f, Alice).Folder!.Value;
        f.Groups.SetSize(first, 2.5f);
        var resized = f.Groups.Lights(first).Select(f.Read).ToList();
        var (saved, problem) = f.Groups.Capture(first, "Resized", "");
        Assertions.Check(problem == null && saved != null && saved.Lights.Zip(ThreePoint.Lights).All(pair => Alike(pair.Second.Values, pair.First.Values)),
            $"round trip: a group saved at Size 2.5 is the setup as placed, intensities divided by 6.25 ({problem})");
        var second = f.Groups.Place(saved!, Centre, 0.6f, Alice).Folder!.Value;
        Assertions.Check(f.Groups.Lights(second).Select(f.Read).Zip(ThreePoint.Lights).All(pair => Alike(LightSetupMath.Place(pair.Second.Values, Centre, 0.6f, 1), pair.First)),
            "round trip: placed again, it lands as the setup did at Size 1");
        f.Groups.SetSize(second, 2.5f);
        Assertions.Check(f.Groups.Lights(second).Select(f.Read).Zip(resized).All(pair => Alike(pair.Second, pair.First)),
            "round trip: sized to 2.5 again, every light matches the first group's");
    }

    static void CentreTurnToAndMoveTo()
    {
        var f = new Fixture();
        var actors = f.Tree.Create("Actors", SceneGroup.Actors).Folder!.Value;
        Assertions.Check(f.Groups.SetCentre(actors, Centre, 0, Alice) == LightSetupGroups.NotLights && f.Groups.SetCentre(Guid.NewGuid(), Centre, 0, Alice) == SceneTree.NoFolder,
            "centre: refused on a folder of another group, or none");
        var folder = f.Tree.Create("Mine", SceneGroup.Lights).Folder!.Value;
        var light = f.Lights.Load(Shape(LightShapeId.SpotLight) with { Position = Centre + new Vector3(1, 0.5f, 0) }, true).Light!.Id;
        f.Tree.Move(SceneNode.Of(SceneItem.Light(light)), folder);
        Assertions.Check(f.Groups.SetSize(folder, 2) == LightSetupGroups.NoCentre, "centre: the controls need one");
        var placed = f.Read(light);
        Assertions.Check(f.Groups.SetCentre(folder, Centre, 0.5f, Alice) == null && f.Groups.Find(folder) == new LightSetupGroup(Centre, 0.5f, 1, 0, 1, Alice) && f.Read(light) == placed,
            "centre: any Lights folder gets one; its lights stay where they are");
        f.Groups.SetTurn(folder, 30);
        f.Groups.SetSize(folder, 2);
        f.Groups.SetCentre(folder, Centre, 0.5f, Alice);
        Assertions.Check(f.Groups.Find(folder) is { Size: 1, Turn: 0, Strength: 1 }, "centre: set again, the controls start again");

        var before = f.Read(light);
        Assertions.Check(f.Groups.TurnTo(folder, 0.5f + MathF.PI / 2) == null && Same(f.Read(light).Position, Centre + Vector3.Transform(before.Position - Centre, ScenePlacement.Turn(MathF.PI / 2))) &&
                         f.Groups.Find(folder) is { Turn: 0 } turned && Same(turned.Yaw, 0.5f + MathF.PI / 2),
            "turn to camera: the lights turn by the change of front; the Turn control keeps its value");
        var shifted = f.Read(light).Position + new Vector3(3, -0.2f, 1);
        var bob = new ActorId(202, 0x6000);
        Assertions.Check(f.Groups.MoveTo(folder, Centre + new Vector3(3, -0.2f, 1), bob) == null && Same(f.Read(light).Position, shifted) &&
                         f.Groups.Find(folder) is { Subject: { } moved } group && moved == bob && Same(group.Centre, Centre + new Vector3(3, -0.2f, 1)),
            "move to actor: the lights shift with the head; the centre and actor follow");
    }

    static void PruneAndClear()
    {
        var f = new Fixture();
        var folder = f.Groups.Place(ThreePoint, Centre, 0, Alice).Folder!.Value;
        var other = f.Groups.Place(ThreePoint with { Name = "Second" }, Centre, 0, Alice).Folder!.Value;
        Assertions.Check(f.Groups.Prune() == 0 && f.Groups.Count == 2, "prune: folders still there keep their centres");
        var change = f.Tree.Delete(folder, children: true);
        foreach (var item in change.Delete)
            f.Lights.Delete(item.Id);
        Assertions.Check(f.Groups.Prune() == 1 && f.Groups.Find(folder) == null && f.Groups.Find(other) != null && f.Lights.Count == 3,
            "prune: deleting the folder with its lights drops its centre");
        Assertions.Check(f.Groups.SetSize(folder, 2) == SceneTree.NoFolder, "prune: a control on a folder gone is refused");
        f.Tree.Delete(other, children: false);
        Assertions.Check(f.Groups.Prune() == 1 && f.Lights.Count == 3 && f.Tree.Placed == 0, "prune: deleting it keeping its lights leaves plain lights");
        f.Groups.Place(ThreePoint, Centre, 0, Alice);
        f.Groups.Clear();
        Assertions.Check(f.Groups.Count == 0, "clear: GPose end and unload drop every centre");
    }

    static void PickAndPanelState()
    {
        var f = new Fixture();
        var lamps = f.Tree.Create("Lamps", SceneGroup.Lights).Folder!.Value;
        var others = new[] { SceneGroup.Actors, SceneGroup.Props, SceneGroup.Cameras }.Select(kind => f.Tree.Create($"{kind}", kind).Folder!.Value).ToList();
        Assertions.Check(LightSetupGroups.Pickable(f.Tree.Find(lamps)!) && others.All(folder => !LightSetupGroups.Pickable(f.Tree.Find(folder)!)),
            "pick: a Lights folder is picked for the panel, a folder of any other group isn't");
        Assertions.Check(f.Groups.ControlsOff(lamps) == LightSetupGroups.NoCentre, "panel: without a centre the controls are off, saying so");
        Assertions.Check(f.Groups.ControlsOff(others[0]) == LightSetupGroups.NotLights && f.Groups.ControlsOff(Guid.NewGuid()) == SceneTree.NoFolder,
            "panel: off on a folder of another group, or one gone");
        f.Groups.SetCentre(lamps, Centre, 0, Alice);
        Assertions.Check(f.Groups.ControlsOff(lamps) == null, "panel: with a centre the controls work");
        var placed = f.Groups.Place(ThreePoint, Centre, 0, Alice).Folder!.Value;
        Assertions.Check(f.Groups.ControlsOff(placed) == null && LightSetupGroups.Pickable(f.Tree.Find(placed)!), "panel: a placed setup's folder is picked with its controls on");
    }

    static void NestedCentresFollow()
    {
        // The outer setup at the centre facing 0.8; an inner setup 1.5 m to its side facing -0.4, moved into it.
        var f = new Fixture();
        var outer = f.Groups.Place(ThreePoint, Centre, 0.8f, Alice).Folder!.Value;
        var inner = f.Groups.Place(ThreePoint with { Name = "Inner" }, Centre + new Vector3(1.5f, 0.2f, -0.5f), -0.4f, Alice).Folder!.Value;
        Assertions.Require(f.Tree.Move(SceneNode.Of(inner), outer).Problem == null, "nested: the inner folder moves into the outer");
        var saved = f.Groups.Capture(inner, "Inner", "").Setup!;
        void Kept(string control)
        {
            var now = f.Groups.Capture(inner, "Inner", "").Setup;
            Assertions.Check(now != null && now.Lights.Zip(saved.Lights).All(pair => Alike(pair.Second.Values, pair.First.Values)),
                $"nested: after the outer {control}, the inner setup saves as it did, its centre moved with its lights");
        }

        var start = f.Groups.Find(inner)!;
        f.Groups.SetSize(outer, 2);
        Assertions.Check(f.Groups.Find(inner) is { } sized && Same(sized.Centre, Centre + 2 * (start.Centre - Centre)) && Same(sized.Size, 2) && sized.Yaw == start.Yaw,
            "nested: the outer Size 2 doubles the inner centre's offset from the outer centre and its Size");
        Assertions.Check(Same(f.Read(f.Groups.Lights(inner)[0]).Intensity, 4 * ThreePoint.Lights[0].Values.Intensity) &&
                         f.Read(f.Groups.Lights(inner)[2]).Intensity == ThreePoint.Lights[2].Values.Intensity,
            "nested: the outer Size 2 quadruples the inner key's intensity, the inner world light's kept");
        Kept("Size");
        f.Groups.SetTurn(outer, 70);
        var turn = LightSetupMath.Radians(70);
        Assertions.Check(f.Groups.Find(inner) is { } turned && Same(turned.Centre, Centre + Vector3.Transform(2 * (start.Centre - Centre), ScenePlacement.Turn(turn))) &&
                         Same(turned.Yaw, start.Yaw + turn) && turned.Turn == 0,
            "nested: the outer Turn turns the inner centre about the outer one and its yaw by the same; its own Turn stays");
        Kept("Turn");
        f.Groups.TurnTo(outer, -2.5f);
        Kept("Turn to camera");
        var before = f.Groups.Find(inner)!.Centre;
        f.Groups.MoveTo(outer, Centre + new Vector3(4, 0.1f, -2), null);
        Assertions.Check(Same(f.Groups.Find(inner)!.Centre, before + new Vector3(4, 0.1f, -2)), "nested: Move to actor shifts the inner centre by the same");
        Kept("Move to actor");
        var strong = f.Groups.Find(inner)!;
        f.Groups.SetStrength(outer, 3);
        Assertions.Check(f.Groups.Find(inner) == strong, "nested: the outer Strength leaves the inner centre");

        // The inner controls still act about its own centre, the outer's untouched.
        var outerNow = f.Groups.Find(outer)!;
        Assertions.Check(f.Groups.SetSize(inner, 1) == null && f.Groups.Find(outer) == outerNow && f.Groups.Find(inner) is { Size: 1 },
            "nested: the inner Size moves only the inner centre's lights, the outer centre stays");
    }

    static void RestoreGivesTheCentre()
    {
        var f = new Fixture();
        var folder = f.Tree.Create("Loaded", SceneGroup.Lights).Folder!.Value;
        var light = f.Lights.Load(Shape(LightShapeId.PointLight) with { Position = Centre + Vector3.UnitX }, true).Light!.Id;
        f.Tree.Move(SceneNode.Of(SceneItem.Light(light)), folder);
        var group = new LightSetupGroup(Centre, 1.1f, 1.5f, -30, 2, Alice);
        var placed = f.Read(light);
        Assertions.Check(f.Groups.Restore(folder, group) == null && f.Groups.Find(folder) == group && f.Read(light) == placed,
            "restore: a loaded folder gets its centre and controls whole, its lights left where they are");
        var actors = f.Tree.Create("Cast", SceneGroup.Actors).Folder!.Value;
        Assertions.Check(f.Groups.Restore(actors, group) == LightSetupGroups.NotLights && f.Groups.Restore(Guid.NewGuid(), group) == SceneTree.NoFolder && f.Groups.Count == 1,
            "restore: refused on a folder of another group, or one gone");
    }
}
