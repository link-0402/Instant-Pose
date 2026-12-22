using System.Numerics;
using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The lights (<see cref="LightList"/>, P6.5a) on a fake game: Brio's values per shape, the light's turn looking where the camera looks, a light
/// made at the camera, the refusals (outside GPose, shapes 5 and 6, no camera, a failed create) that make nothing, ids never used again, a set
/// checked before anything is written, a light gone by itself forgotten with no call, every light destroyed newest first over a copy of the
/// list, only forgotten while the game shuts down; GPose's camera lights: the baseline taken once per light, the changed fields put back only
/// while the slot holds the same light in GPose (never after GPose has ended) and skipped otherwise, dropped by the frame step when the slot changes and
/// before a turn off; the exit puts the camera lights back before it destroys; a zone change forgets everything with no game call. The Lights
/// tab's list logic (P6.5b): the fields each shape shows and resets, a clone with every field of a light or camera light at its place, move to
/// camera, on and off by visibility kept through a set and no bar to a delete, a reset to the shape's new values, and a camera light's fields
/// put back as found only in GPose and only to the same light. World lights (P6.6a): the walk leaves out our lights and the camera lights and
/// lists the rest nearest first; an import copies every field and hides the original, once per world light; the tick re-hides only the same
/// light (address, table and place) and lets any other go unwritten; the original comes back after a fresh walk only when found and visible at
/// import, on delete, a copy gone by itself and the exit (also after GPose, before the copies go); a shutdown and a zone change write nothing.
/// </summary>
internal static class LightScenarios
{
    public static void Run()
    {
        Scenarios.Run(DefaultsPerShape);
        Scenarios.Run(AimLooksForward);
        Scenarios.Run(AddAtCamera);
        Scenarios.Run(Refusals);
        Scenarios.Run(ValuesWith);
        Scenarios.Run(SetChecksFirst);
        Scenarios.Run(SetWriteThrows);
        Scenarios.Run(DeleteAndIds);
        Scenarios.Run(GoneByItself);
        Scenarios.Run(DeleteAllOverCopy);
        Scenarios.Run(DestroyThrows);
        Scenarios.Run(ShuttingDownForgets);
        Scenarios.Run(StepOutsideGPoseDestroys);
        Scenarios.Run(CameraBaselineOnce);
        Scenarios.Run(CameraRestoreSameLightOnly);
        Scenarios.Run(CameraRestoreAfterGPoseEnded);
        Scenarios.Run(CameraStepDropsBaseline);
        Scenarios.Run(CameraOff);
        Scenarios.Run(CameraRefusals);
        Scenarios.Run(ExitOrder);
        Scenarios.Run(ZoneChangeForgets);
        Scenarios.Run(ShownPerShape);
        Scenarios.Run(CloneCopiesEveryField);
        Scenarios.Run(CloneCamera);
        Scenarios.Run(CloneRefusals);
        Scenarios.Run(MoveToCamera);
        Scenarios.Run(OnAndOff);
        Scenarios.Run(ResetToShape);
        Scenarios.Run(CameraPutBackFields);
        Scenarios.Run(CameraPutBackRefusals);
        Scenarios.Run(WalkFiltersAndSorts);
        Scenarios.Run(NearestIsPure);
        Scenarios.Run(ImportCopiesAndHides);
        Scenarios.Run(ImportRefusals);
        Scenarios.Run(ImportHideFails);
        Scenarios.Run(AdoptsTheOriginal);
        Scenarios.Run(AdoptsAtOneSpot);
        Scenarios.Run(KeepHiddenSameLightOnly);
        Scenarios.Run(DeleteShowsBackAfterFreshWalk);
        Scenarios.Run(ShowBackOnlyWhenFoundAndVisible);
        Scenarios.Run(ExitShowsBackAfterGPose);
        Scenarios.Run(ShuttingDownLeavesOriginals);
        Scenarios.Run(ZoneChangeForgetsImports);
        Scenarios.Run(CopyGoneByItselfShowsBack);
        Scenarios.Run(WorldOffAndOn);
        Scenarios.Run(WorldOffRefusals);
        Scenarios.Run(WorldOffLetGo);
        Scenarios.Run(WorldOffExit);
        Scenarios.Run(ImportTakesOverWorldOff);
        Scenarios.Run(WorldOffMany);
        Scenarios.Run(WorldRowPicks);
    }

    private static readonly FreePose Pose = new(new Vector3(1, 2, 3), 0.7f, -0.3f);

    // A camera light as GPose makes it: values unlike Brio's defaults, so a put-back is told from a fresh light.
    private static readonly LightValues GPoseLight = new(4, 2, new Vector3(1, 0.9f, 0.8f), 2f, 0.1f, 15f, 0, new Vector2(1, 2), 1.1f, 30f, 2f, 50f, 100f,
        new Vector3(5, 6, 7), Quaternion.Identity);

    private static readonly LightValues Edit = new(1, 3, new Vector3(9, 9, 9), 7f, 0.5f, 5f, 2, new Vector2(3, 4), 2f, 60f, 4f, 99f, 10f,
        new Vector3(-1, -2, -3), Quaternion.CreateFromYawPitchRoll(1, 0, 0)) { Scale = new Vector2(2, 3) };

    /// <summary>
    /// A game holding lights by address, ours and GPose's camera lights in three slots; every call in order, and any touch of an address that
    /// isn't a light. The stage's tests use it too.
    /// </summary>
    /// <summary>A new light's intensity with no subject: a normal key 2 m away on the quadratic curve.</summary>
    private static readonly float NewKey = LightFixtures.KeyAt(LightFixtures.Quadratic, LightFixtures.SpawnDistance);

    internal sealed class FakeGame : ILightGame
    {
        public readonly Dictionary<nint, LightValues> Live = [];
        public readonly HashSet<nint> Ours = [];
        public readonly HashSet<nint> Hidden = [];
        public readonly nint[] Slots = new nint[LightList.CameraSlots];
        public readonly List<string> Calls = [];
        public readonly List<string> Violations = [];
        public bool InGPose { get; set; } = true;
        public bool Unloading { get; set; }
        public FreePose? CameraPose { get; set; } = Pose;
        public Vector3? Subject { get; set; }
        public bool FailCreate, ThrowCreate, ThrowDestroy, ThrowWrite, ThrowWalk, FailWorldVisible;
        public readonly List<nint> WorldTree = [];
        public int Walks;
        public LightFields CreatedFields;
        private nint next = 0x1000;

        public (nint Address, string? Problem) Create(LightValues values, LightFields fields)
        {
            Calls.Add($"create {values.LightShape}");
            if (ThrowCreate)
                throw new InvalidOperationException("no light");
            if (FailCreate)
                return (0, "The game couldn't make the light.");
            next += 0x100;
            Live[next] = default(LightValues).With(values, fields);
            Ours.Add(next);
            CreatedFields = fields;
            return (next, null);
        }

        public bool Alive(nint address) => Ours.Contains(address) && Live.ContainsKey(address);

        public LightRead? Read(nint address) => Live.TryGetValue(address, out var values) ? new LightRead(values, 0, !Hidden.Contains(address)) : null;

        public bool SetVisible(nint address, bool visible)
        {
            if (!Alive(address))
            {
                Violations.Add($"visible 0x{address:X}: not a light of ours");
                return false;
            }
            Calls.Add($"visible 0x{address:X} {visible}");
            if (!visible)
                Hidden.Add(address);
            else
                Hidden.Remove(address);
            return true;
        }

        public bool Write(nint address, LightValues values, LightFields fields)
        {
            if (!Live.TryGetValue(address, out var now))
            {
                Violations.Add($"write 0x{address:X}: not a light");
                return false;
            }
            Calls.Add($"write 0x{address:X} {fields}");
            if (ThrowWrite)
                throw new InvalidOperationException("write failed");
            Live[address] = now.With(values, fields);
            return true;
        }

        public void Destroy(nint address)
        {
            if (!Ours.Contains(address) || !Live.ContainsKey(address))
                Violations.Add($"destroy 0x{address:X}: not a light of ours");
            Calls.Add($"destroy 0x{address:X}");
            if (ThrowDestroy)
                throw new InvalidOperationException("destroy failed");
            Live.Remove(address);
            Ours.Remove(address);
        }

        public nint CameraSlot(int index) => Live.ContainsKey(Slots[index]) ? Slots[index] : 0;

        public string? CameraLightOff(int index, CameraLightMethod method)
        {
            Calls.Add($"off {index} {method}");
            Live.Remove(Slots[index]);
            Slots[index] = 0;
            return null;
        }

        /// <summary>GPose puts a camera light in the slot.</summary>
        public nint CameraOn(int index, LightValues values)
        {
            next += 0x100;
            Live[next] = values;
            Slots[index] = next;
            return next;
        }

        /// <summary>The game frees the light by itself (its first word no longer the light table).</summary>
        public void Vanish(nint address) => Live.Remove(address);

        public WorldWalk WalkWorld()
        {
            Walks++;
            Calls.Add("walk");
            if (ThrowWalk)
                throw new InvalidOperationException("walk failed");
            var found = WorldTree.Where(Live.ContainsKey).Select(address => new WorldLightSeen(address, Read(address)!.Value)).ToArray();
            return new WorldWalk(found, WorldTree.Count, 0, false);
        }

        public bool SetWorldVisible(nint address, bool visible)
        {
            if (Ours.Contains(address) || !Live.ContainsKey(address) || Slots.Contains(address))
            {
                Violations.Add($"world visible 0x{address:X}: not a world light");
                return false;
            }
            if (FailWorldVisible)
                return false;
            Calls.Add($"world-visible 0x{address:X} {visible}");
            if (!visible)
                Hidden.Add(address);
            else
                Hidden.Remove(address);
            return true;
        }

        /// <summary>A light of the zone the walk finds, drawn or not.</summary>
        public nint WorldOn(LightValues values, bool visible = true)
        {
            next += 0x100;
            Live[next] = values;
            WorldTree.Add(next);
            if (!visible)
                Hidden.Add(next);
            return next;
        }

        /// <summary>Whether any call named the address.</summary>
        public bool Touched(nint address) => Calls.Any(call => call.Contains($"0x{address:X}", StringComparison.Ordinal));

        public bool FileExists(string path) => false;

        public string? TextureUnavailable => null;

        public string? SetTexture(nint address, string path) => "No textures here.";

        public bool ClearTexture(nint address) => Alive(address);

        public LightTextureRead? ReadTexture(nint address) => null;
    }

    private sealed class Fixture
    {
        public readonly FakeGame Game = new();
        public readonly List<string> Warnings = [];
        public readonly LightList Lights;

        public Fixture() => Lights = new LightList(Game, Warnings.Add);

        public LightView Add(uint shape = (uint)LightShapeId.PointLight)
        {
            var (light, problem) = Lights.Add(shape);
            if (light == null)
                throw new InvalidOperationException(problem);
            return light;
        }
    }

    private static bool Near(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < 1e-5f;

    static void DefaultsPerShape()
    {
        foreach (var shape in new[] { LightShapeId.WorldLight, LightShapeId.PointLight, LightShapeId.SpotLight, LightShapeId.FlatLight })
        {
            var values = LightDefaults.For((uint)shape);
            Assertions.Check(values != null, $"{shape}: has defaults");
            if (values is not { } v)
                continue;
            Assertions.Check(v.LightShape == (uint)shape, $"{shape}: the shape");
            Assertions.Check(v.LightFlags == 1, $"{shape}: specular highlights only (Brio's Reflection)");
            Assertions.Check(v.Color == new Vector3(20f) && v.Intensity == 1f, $"{shape}: colour 20, intensity 1");
            Assertions.Check(v.FalloffType == 1 && v.FalloffFactor == 1f, $"{shape}: quadratic falloff 1");
            Assertions.Check(v.SpotLightAngleDegrees == 45f && v.AngularFalloffDegrees == 0.5f, $"{shape}: spot 45 degrees, angular falloff 0.5");
            Assertions.Check(v.FlatLightSkewAngleDegrees == Vector2.Zero, $"{shape}: no skew");
            Assertions.Check(v.CharacterShadowRange == 110f, $"{shape}: character shadow range 110");
            Assertions.Check(v.ShadowPlaneNear == 0.01f && v.ShadowPlaneFar == 17f, $"{shape}: shadow planes 0.01 to 17");
            Assertions.Check(v.Problem(LightDefaults.FieldsFor((uint)shape)) == null, $"{shape}: the defaults pass the checks");
        }
        Assertions.Check(LightDefaults.For(3)!.Value.Range == 15f, "spot range 15");
        Assertions.Check(LightDefaults.For(4)!.Value.Range == 10f, "flat range 10");
        Assertions.Check(LightDefaults.For(2)!.Value.Range == 8f, "point range 8");
        Assertions.Check(LightDefaults.FieldsFor(1) == (LightFields.All & ~LightFields.Range), "a world light's range is left as made");
        foreach (var shape in new uint[] { 2, 3, 4 })
            Assertions.Check(LightDefaults.FieldsFor(shape) == LightFields.All, $"shape {shape}: every field written");
        foreach (var shape in new uint[] { 0, 5, 6, 7 })
        {
            Assertions.Check(LightDefaults.For(shape) == null && !LightDefaults.Spawnable(shape), $"shape {shape}: not made");
            Assertions.Check(LightDefaults.ShapeRefused(shape).Contains(shape is 5 or 6 ? $"{(LightShapeId)shape} lights" : $"light shape {shape}", StringComparison.Ordinal), $"shape {shape}: the refusal names it");
        }
        Assertions.Check(LightDefaults.ShapeRefused(5).Contains("Line lights aren't supported yet", StringComparison.Ordinal), "Line waits for check 12");
        Assertions.Check(LightDefaults.ShapeRefused(6).Contains("Specular lights aren't supported yet", StringComparison.Ordinal), "Specular waits for check 12");
    }

    static void AimLooksForward()
    {
        foreach (var pose in new[] { new FreePose(Vector3.Zero, 0, 0), Pose, new FreePose(Vector3.One, -2.5f, 1.2f), new FreePose(Vector3.One, 3f, -1.4f) })
        {
            var turn = LightAim.From(pose);
            Assertions.Check(MathF.Abs(turn.Length() - 1) < 1e-5f, $"yaw {pose.Yaw}, pitch {pose.Pitch}: a unit turn");
            Assertions.Check(Near(Vector3.Transform(LightAim.Forward, turn), FreeCameraMotion.Forward(pose)), $"yaw {pose.Yaw}, pitch {pose.Pitch}: +Z looks where the camera looks");
            Assertions.Check(Near(Vector3.Transform(-Vector3.UnitZ, turn), -FreeCameraMotion.Forward(pose)), $"yaw {pose.Yaw}, pitch {pose.Pitch}: -Z behind");
        }
    }

    static void AddAtCamera()
    {
        var f = new Fixture();
        var (light, problem) = f.Lights.Add((uint)LightShapeId.SpotLight);
        Assertions.Check(light != null && problem == null, "a spot light is made");
        Assertions.Check(light?.Id == 1 && light.Label == "Light 1", "the first is Light 1");
        var made = f.Game.Live[light!.Address];
        Assertions.Check(made.Position == Pose.Position, "at the camera");
        Assertions.Check(made.Rotation == LightAim.From(Pose), "looking where the camera looks");
        Assertions.Check(made with { Position = default, Rotation = Quaternion.Identity } == LightDefaults.For(3)!.Value with { Intensity = NewKey },
            "with the spot light's defaults, the intensity a normal key for a subject 2 m away");
        Assertions.Check(f.Game.CreatedFields == LightFields.All, "every field written");
        var world = f.Add((uint)LightShapeId.WorldLight);
        Assertions.Check(world.Id == 2 && world.Label == "Light 2", "the second is Light 2");
        Assertions.Check(f.Game.CreatedFields == (LightFields.All & ~LightFields.Range), "the world light's range left as made");
        Assertions.Check(f.Lights.Count == 2 && f.Lights.Views.Select(view => view.Id).SequenceEqual([1, 2]), "both listed in order");
        Assertions.Check(f.Lights.Read(1)?.Values == made, "read back through the list");
    }

    static void Refusals()
    {
        var f = new Fixture();
        f.Game.InGPose = false;
        Assertions.Check(f.Lights.Add(2).Problem == LightList.NotInGPose, "outside GPose: refused");
        f.Game.InGPose = true;
        foreach (var shape in new uint[] { 0, 5, 6, 7 })
            Assertions.Check(f.Lights.Add(shape).Problem == LightDefaults.ShapeRefused(shape), $"shape {shape}: refused");
        f.Game.CameraPose = null;
        Assertions.Check(f.Lights.Add(2).Problem == LightList.NoCamera, "no camera: refused");
        f.Game.CameraPose = new FreePose(new Vector3(float.NaN, 0, 0), 0, 0);
        Assertions.Check(f.Lights.Add(2).Problem == LightList.NoCamera, "a camera pose that isn't finite: refused");
        f.Game.CameraPose = Pose;
        Assertions.Check(f.Game.Calls.Count == 0, "nothing was made by a refusal");
        f.Game.FailCreate = true;
        Assertions.Check(f.Lights.Add(2) is { Light: null, Problem: "The game couldn't make the light." }, "a failed create: its reason");
        f.Game.FailCreate = false;
        f.Game.ThrowCreate = true;
        Assertions.Check(f.Lights.Add(2) is { Light: null, Problem: { } thrown } && thrown.Contains("no light", StringComparison.Ordinal), "a create that throws: its reason");
        f.Game.ThrowCreate = false;
        Assertions.Check(f.Lights.Count == 0, "nothing listed after the refusals");
        Assertions.Check(f.Add().Id == 1, "the refusals used no id");
    }

    static void ValuesWith()
    {
        var mixed = GPoseLight.With(Edit, LightFields.Color | LightFields.Range | LightFields.Rotation);
        Assertions.Check(mixed.Color == Edit.Color && mixed.Range == Edit.Range && mixed.Rotation == Edit.Rotation, "the given fields taken");
        Assertions.Check(mixed with { Color = GPoseLight.Color, Range = GPoseLight.Range, Rotation = GPoseLight.Rotation } == GPoseLight, "every other field kept");
        Assertions.Check(GPoseLight.With(Edit, LightFields.All) == Edit, "all: the other's");
        Assertions.Check(GPoseLight.With(Edit, LightFields.None) == GPoseLight, "none: unchanged");
        foreach (var field in Enum.GetValues<LightFields>().Where(field => field is not LightFields.None and not LightFields.All))
            Assertions.Check(GPoseLight.With(Edit, field) != GPoseLight && GPoseLight.With(Edit, field).With(GPoseLight, field) == GPoseLight, $"{field}: taken alone");
    }

    static void SetChecksFirst()
    {
        var f = new Fixture();
        var light = f.Add();
        Assertions.Check(f.Lights.Set(light.Id, Edit, LightFields.Intensity | LightFields.Range) == null, "a set is taken");
        Assertions.Check(f.Game.Live[light.Address].Intensity == 7f && f.Game.Live[light.Address].Range == 99f, "the fields written");
        Assertions.Check(f.Game.Live[light.Address].Color == new Vector3(20f), "the rest kept");
        var calls = f.Game.Calls.Count;
        Assertions.Check(f.Lights.Set(light.Id, Edit with { Range = float.NaN }, LightFields.Range) == "Enter valid numbers.", "not finite: refused");
        Assertions.Check(f.Lights.Set(light.Id, Edit with { Range = float.NaN }, LightFields.Color) == null, "a field not given isn't checked");
        calls++;
        Assertions.Check(f.Lights.Set(light.Id, Edit with { LightShape = 5 }, LightFields.LightShape) == LightDefaults.ShapeRefused(5), "shape 5: refused");
        Assertions.Check(f.Lights.Set(light.Id, Edit with { LightShape = 6 }, LightFields.LightShape) == LightDefaults.ShapeRefused(6), "shape 6: refused");
        Assertions.Check(f.Lights.Set(light.Id, Edit with { LightFlags = 64 }, LightFields.LightFlags) is { } flag && flag.Contains("light flags", StringComparison.Ordinal), "an unnamed flag: refused");
        Assertions.Check(f.Lights.Set(light.Id, Edit with { FalloffType = 3 }, LightFields.FalloffType) is { } falloff && falloff.Contains("Falloff type", StringComparison.Ordinal), "falloff type 3: refused");
        Assertions.Check(f.Lights.Set(light.Id, Edit with { Rotation = default }, LightFields.Rotation) is { } turn && turn.Contains("rotation", StringComparison.Ordinal), "a zero turn: refused");
        Assertions.Check(f.Lights.Set(light.Id, Edit with { Position = new Vector3(float.PositiveInfinity) }, LightFields.Position) == "Enter valid numbers.", "an infinite position: refused");
        Assertions.Check(f.Lights.Set(light.Id, Edit with { FlatLightSkewAngleDegrees = new Vector2(0, float.NaN) }, LightFields.FlatLightSkewAngleDegrees) == "Enter valid numbers.", "a skew that isn't finite: refused");
        Assertions.Check(f.Lights.Set(light.Id, Edit with { Color = new Vector3(0, float.NaN, 0) }, LightFields.Color) == "Enter valid numbers.", "a colour that isn't finite: refused");
        Assertions.Check(f.Game.Calls.Count == calls, "no write for a refusal");
        Assertions.Check(f.Lights.Set(99, Edit, LightFields.Range) == "Light 99 doesn't exist.", "an unknown id");
        f.Game.InGPose = false;
        Assertions.Check(f.Lights.Set(light.Id, Edit, LightFields.Range) == LightList.NotInGPose, "outside GPose: refused");
        Assertions.Check(f.Game.Calls.Count == calls, "still no write");
        Assertions.Check(f.Game.Violations.Count == 0, "nothing but a light touched");
    }

    static void SetWriteThrows()
    {
        var f = new Fixture();
        var light = f.Add();
        f.Game.ThrowWrite = true;
        Assertions.Check(f.Lights.Set(light.Id, Edit, LightFields.Range) is { } why && why.Contains("write failed", StringComparison.Ordinal), "a write that throws: its reason");
        Assertions.Check(f.Lights.Find(light.Id) != null, "the light is still kept, so it is still destroyed later");
        f.Game.ThrowWrite = false;
        f.Lights.DeleteAll();
        Assertions.Check(f.Game.Calls.Contains($"destroy 0x{light.Address:X}"), "and destroyed");
    }

    static void DeleteAndIds()
    {
        var f = new Fixture();
        var first = f.Add();
        var second = f.Add();
        Assertions.Check(f.Lights.Delete(first.Id) == null, "delete is taken");
        Assertions.Check(f.Game.Calls.Count(call => call == $"destroy 0x{first.Address:X}") == 1, "destroyed once");
        Assertions.Check(f.Lights.Find(first.Id) == null && f.Lights.Find(second.Id) != null, "only that light gone");
        Assertions.Check(f.Lights.Delete(first.Id) == "Light 1 doesn't exist.", "a second delete: unknown");
        Assertions.Check(f.Game.Calls.Count(call => call.StartsWith("destroy", StringComparison.Ordinal)) == 1, "no second destroy");
        Assertions.Check(f.Add().Id == 3, "ids aren't used again");
        Assertions.Check(f.Game.Violations.Count == 0, "nothing but our lights destroyed");
    }

    static void GoneByItself()
    {
        var f = new Fixture();
        var gone = f.Add();
        var kept = f.Add();
        var other = f.Add();
        f.Game.Vanish(gone.Address);
        f.Lights.Step();
        Assertions.Check(f.Lights.Find(gone.Id) == null && f.Lights.Count == 2, "the step forgets a light gone by itself");
        Assertions.Check(f.Warnings.Any(warning => warning.Contains("Light 1", StringComparison.Ordinal)), "and says so");
        f.Game.Vanish(other.Address);
        Assertions.Check(f.Lights.Set(other.Id, Edit, LightFields.Range) == "Light 3 is gone.", "a set on one gone: refused");
        Assertions.Check(f.Lights.Find(other.Id) == null, "and it is forgotten");
        Assertions.Check(f.Lights.Read(other.Id) == null, "nothing read for it");
        f.Lights.DeleteAll();
        Assertions.Check(!f.Game.Touched(gone.Address) && !f.Game.Touched(other.Address), "the gone lights were never touched");
        Assertions.Check(f.Game.Touched(kept.Address), "the kept one was destroyed");
        Assertions.Check(f.Game.Violations.Count == 0, "no touch of an address that isn't a light");
    }

    static void DeleteAllOverCopy()
    {
        var f = new Fixture();
        var lights = new[] { f.Add(), f.Add(), f.Add() };
        Assertions.Check(f.Lights.DeleteAll() == 3, "three destroyed");
        Assertions.Check(f.Game.Calls.Where(call => call.StartsWith("destroy", StringComparison.Ordinal))
            .SequenceEqual(Enumerable.Reverse(lights).Select(light => $"destroy 0x{light.Address:X}")), "each once, newest first");
        Assertions.Check(f.Lights.Count == 0 && f.Game.Ours.Count == 0, "none left in the list or the game");
        Assertions.Check(f.Lights.DeleteAll() == 0, "a second delete all does nothing");
    }

    static void DestroyThrows()
    {
        var f = new Fixture();
        var lights = new[] { f.Add(), f.Add() };
        f.Game.ThrowDestroy = true;
        Assertions.Check(f.Lights.DeleteAll() == 2, "both counted");
        Assertions.Check(f.Game.Calls.Count(call => call.StartsWith("destroy", StringComparison.Ordinal)) == 2, "a throw doesn't stop the next destroy");
        Assertions.Check(f.Lights.Count == 0, "both forgotten");
        Assertions.Check(f.Warnings.Count(warning => warning.Contains("destroy failed", StringComparison.Ordinal)) == 2, "each failure said");
    }

    static void ShuttingDownForgets()
    {
        var f = new Fixture();
        f.Add();
        f.Add();
        f.Game.Unloading = true;
        Assertions.Check(f.Lights.DeleteAll() == 2, "two left to the game");
        Assertions.Check(f.Lights.Count == 0, "forgotten");
        Assertions.Check(!f.Game.Calls.Any(call => call.StartsWith("destroy", StringComparison.Ordinal)), "no destroy while the game shuts down");
    }

    static void StepOutsideGPoseDestroys()
    {
        var f = new Fixture();
        var light = f.Add();
        f.Game.InGPose = false;
        f.Lights.Step();
        Assertions.Check(f.Lights.Count == 0 && f.Game.Calls.Contains($"destroy 0x{light.Address:X}"), "the step outside GPose destroys what is left");
        var calls = f.Game.Calls.Count;
        f.Lights.Step();
        Assertions.Check(f.Game.Calls.Count == calls, "then does nothing");
    }

    static void CameraBaselineOnce()
    {
        var f = new Fixture();
        var camera = f.Game.CameraOn(0, GPoseLight);
        Assertions.Check(f.Lights.CameraViews[0] is { Address: var address, Label: "Camera light 1", BaselineAddress: 0 } && address == camera, "camera light 1 seen, no baseline yet");
        Assertions.Check(f.Lights.CameraViews[1].Address == 0 && f.Lights.CameraViews[2].Label == "Camera light 3", "the empty slots");
        Assertions.Check(f.Lights.SetCamera(0, Edit, LightFields.Intensity | LightFields.Range) == null, "a camera light set");
        Assertions.Check(f.Game.Live[camera].Intensity == Edit.Intensity && f.Game.Live[camera].Range == Edit.Range, "written");
        Assertions.Check(f.Lights.SetCamera(0, Edit with { Color = new Vector3(3) }, LightFields.Color | LightFields.Position) == null, "a second set");
        Assertions.Check(f.Lights.CameraViews[0] is { BaselineAddress: var kept, Touched: var touched } && kept == camera
            && touched == (LightFields.Intensity | LightFields.Range | LightFields.Color | LightFields.Position), "one baseline, every field changed");
        Assertions.Check(f.Lights.RestoreCameraLights() == 1, "one light put back");
        Assertions.Check(f.Game.Calls[^1] == $"write 0x{camera:X} {LightFields.Intensity | LightFields.Range | LightFields.Color | LightFields.Position}", "only the changed fields written");
        Assertions.Check(f.Game.Live[camera] == GPoseLight, "the light as found (the first set's values, not the second's)");
        Assertions.Check(f.Lights.CameraViews[0].BaselineAddress == 0, "the baseline dropped after");
        var calls = f.Game.Calls.Count;
        Assertions.Check(f.Lights.RestoreCameraLights() == 0 && f.Game.Calls.Count == calls, "a second put-back writes nothing");
    }

    static void CameraRestoreSameLightOnly()
    {
        // The game rebuilt the light in the slot (another address).
        var f = new Fixture();
        var old = f.Game.CameraOn(0, GPoseLight);
        f.Lights.SetCamera(0, Edit, LightFields.Range);
        f.Game.Vanish(old);
        var rebuilt = f.Game.CameraOn(0, GPoseLight);
        var calls = f.Game.Calls.Count;
        Assertions.Check(f.Lights.RestoreCameraLights() == 0, "another light in the slot: nothing put back");
        Assertions.Check(f.Game.Calls.Count == calls, "neither light written");
        Assertions.Check(f.Warnings.Any(warning => warning.Contains("Camera light 1", StringComparison.Ordinal)), "and said");
        Assertions.Check(f.Game.Live[rebuilt] == GPoseLight, "the new light untouched");

        // The slot emptied.
        var g = new Fixture();
        var light = g.Game.CameraOn(1, GPoseLight);
        g.Lights.SetCamera(1, Edit, LightFields.Range);
        g.Game.Slots[1] = 0;
        calls = g.Game.Calls.Count;
        Assertions.Check(g.Lights.RestoreCameraLights() == 0 && g.Game.Calls.Count == calls, "an empty slot: nothing written");

        // The slot still holds the address but it isn't a light any more (its table changed).
        var h = new Fixture();
        var freed = h.Game.CameraOn(2, GPoseLight);
        h.Lights.SetCamera(2, Edit, LightFields.Range);
        h.Game.Vanish(freed);
        calls = h.Game.Calls.Count;
        Assertions.Check(h.Lights.RestoreCameraLights() == 0 && h.Game.Calls.Count == calls, "the same address without the light table: nothing written");
        Assertions.Check(f.Game.Violations.Count + g.Game.Violations.Count + h.Game.Violations.Count == 0, "no write to an address that isn't a light");
        Assertions.Check(light != 0, "the second light was there");
    }

    static void CameraRestoreAfterGPoseEnded()
    {
        // The exit runs a tick after the game's own GPose exit, which takes its camera lights down: even a slot that still seems to hold
        // the same light (freed memory keeping the table) is not written, only its baseline dropped.
        var f = new Fixture();
        var camera = f.Game.CameraOn(0, GPoseLight);
        f.Lights.SetCamera(0, Edit, LightFields.Range);
        f.Game.InGPose = false;
        var calls = f.Game.Calls.Count;
        Assertions.Check(f.Lights.CameraViews[0].Address == 0, "outside GPose no camera light is shown");
        Assertions.Check(f.Lights.Exit() == (0, 0, 0), "the exit puts nothing back after GPose");
        Assertions.Check(f.Game.Calls.Count == calls && f.Game.Live[camera].Range == Edit.Range, "the light not written");
        Assertions.Check(f.Lights.CameraViews[0].BaselineAddress == 0, "the baseline dropped");
        Assertions.Check(f.Warnings.Any(warning => warning.Contains("GPose has ended", StringComparison.Ordinal)), "and said");
    }

    static void CameraStepDropsBaseline()
    {
        var f = new Fixture();
        var old = f.Game.CameraOn(0, GPoseLight);
        f.Lights.SetCamera(0, Edit, LightFields.Range);
        f.Lights.Step();
        Assertions.Check(f.Lights.CameraViews[0].BaselineAddress == old, "the step keeps the baseline while the slot holds its light");
        f.Game.Vanish(old);
        var rebuilt = f.Game.CameraOn(0, GPoseLight);
        f.Lights.Step();
        Assertions.Check(f.Lights.CameraViews[0].BaselineAddress == 0, "the step drops it once the slot holds another");
        Assertions.Check(f.Lights.SetCamera(0, Edit, LightFields.Color) == null && f.Lights.CameraViews[0].BaselineAddress == rebuilt, "a set on the new light takes a new baseline");
        Assertions.Check(f.Lights.CameraViews[0].Touched == LightFields.Color, "with only its own fields");
        f.Game.Live[rebuilt] = GPoseLight with { Color = new Vector3(5) };
        f.Lights.RestoreCameraLights();
        Assertions.Check(f.Game.Live[rebuilt].Color == GPoseLight.Color, "put back to the new light's values as found");
        Assertions.Check(f.Game.Calls.Count(call => call.Contains($"0x{old:X}", StringComparison.Ordinal)) == 1, "the old light written only by the first set");
    }

    static void CameraOff()
    {
        var f = new Fixture();
        var camera = f.Game.CameraOn(0, GPoseLight);
        f.Lights.SetCamera(0, Edit, LightFields.Range);
        Assertions.Check(f.Lights.CameraLightOff(0, CameraLightMethod.Disable) == null, "turned off");
        Assertions.Check(f.Game.Calls[^1] == "off 0 Disable", "by DisableCameraLight");
        Assertions.Check(f.Lights.CameraViews[0] is { Address: 0, BaselineAddress: 0 }, "the slot empty and the baseline dropped");
        var calls = f.Game.Calls.Count;
        Assertions.Check(f.Lights.RestoreCameraLights() == 0 && f.Game.Calls.Count == calls, "nothing to put back after");
        Assertions.Check(f.Lights.CameraLightOff(0, CameraLightMethod.Disable) is { } empty && empty.Contains("isn't on", StringComparison.Ordinal), "an empty slot: refused");
        Assertions.Check(f.Game.Calls.Count == calls, "with no call (the toggle would turn it on)");
        f.Game.CameraOn(1, GPoseLight);
        Assertions.Check(f.Lights.CameraLightOff(1, CameraLightMethod.Toggle) == null && f.Game.Calls[^1] == "off 1 Toggle", "the toggle when asked");
        f.Game.CameraOn(2, GPoseLight);
        f.Game.InGPose = false;
        Assertions.Check(f.Lights.CameraLightOff(2, CameraLightMethod.Disable) == LightList.NotInGPose, "outside GPose: refused");
        Assertions.Check(f.Lights.CameraLightOff(3, CameraLightMethod.Disable) is not null, "slot 4: refused");
        Assertions.Check(f.Game.Calls[^1] == "off 1 Toggle", "no call for a refusal");
        Assertions.Check(!f.Game.Live.ContainsKey(camera), "the first light freed by the game");
    }

    static void CameraRefusals()
    {
        var f = new Fixture();
        Assertions.Check(f.Lights.SetCamera(0, Edit, LightFields.Range) is { } empty && empty.Contains("isn't on", StringComparison.Ordinal), "an empty slot: refused");
        Assertions.Check(f.Lights.SetCamera(-1, Edit, LightFields.Range) is { } low && low.Contains("There are 3", StringComparison.Ordinal), "slot -1: refused");
        Assertions.Check(f.Lights.SetCamera(3, Edit, LightFields.Range) is { } high && high.Contains("There are 3", StringComparison.Ordinal), "slot 3: refused");
        f.Game.CameraOn(0, GPoseLight);
        Assertions.Check(f.Lights.SetCamera(0, Edit with { Range = float.NaN }, LightFields.Range) == "Enter valid numbers.", "not finite: refused");
        Assertions.Check(f.Lights.SetCamera(0, Edit with { LightShape = 6 }, LightFields.LightShape) == LightDefaults.ShapeRefused(6), "shape 6: refused");
        Assertions.Check(f.Lights.CameraViews[0].BaselineAddress == 0, "no baseline taken by a refusal");
        f.Game.InGPose = false;
        Assertions.Check(f.Lights.SetCamera(0, Edit, LightFields.Range) == LightList.NotInGPose, "outside GPose: refused");
        Assertions.Check(f.Game.Calls.Count == 0, "nothing written");
    }

    static void ExitOrder()
    {
        var f = new Fixture();
        var camera = f.Game.CameraOn(0, GPoseLight);
        var light = f.Add();
        f.Lights.SetCamera(0, Edit, LightFields.Range);
        var start = f.Game.Calls.Count;
        Assertions.Check(f.Lights.Exit() == (1, 0, 1), "one camera light put back, one light destroyed");
        Assertions.Check(f.Game.Calls.Skip(start).SequenceEqual([$"write 0x{camera:X} {LightFields.Range}", $"destroy 0x{light.Address:X}"]), "the put-back before the destroy");
        Assertions.Check(f.Lights.Count == 0 && f.Lights.CameraViews[0].BaselineAddress == 0, "nothing kept after");
    }

    static void ZoneChangeForgets()
    {
        var f = new Fixture();
        f.Game.CameraOn(0, GPoseLight);
        f.Add();
        f.Add();
        f.Lights.SetCamera(0, Edit, LightFields.Range);
        var calls = f.Game.Calls.Count;
        Assertions.Check(f.Lights.Forget() == 2, "two lights forgotten");
        Assertions.Check(f.Game.Calls.Count == calls, "with no game call");
        Assertions.Check(f.Lights.Count == 0 && f.Lights.CameraViews[0].BaselineAddress == 0, "the list and the baseline empty");
        f.Game.InGPose = false;
        f.Lights.Step();
        Assertions.Check(f.Game.Calls.Count == calls, "the step after touches nothing either");
    }

    // P6.5b, the Lights tab's list logic.

    // A spot light whose every field differs from a new light's (Edit's flags are a new light's, so they are changed too).
    private static readonly LightValues Source = Edit with { LightFlags = 6 };

    private static IEnumerable<LightFields> SingleFields => Enum.GetValues<LightFields>().Where(one => one is not LightFields.None and not LightFields.All);

    private static int Creates(FakeGame game) => game.Calls.Count(call => call.StartsWith("create", StringComparison.Ordinal));

    static void ShownPerShape()
    {
        const LightFields spot = LightFields.SpotLightAngleDegrees | LightFields.AngularFalloffDegrees;
        const LightFields skew = LightFields.FlatLightSkewAngleDegrees | LightFields.Scale;
        Assertions.Check(LightDefaults.Shown(1) == (LightFields.All & ~LightFields.Range & ~spot & ~skew), "world: no range, no spot fields, no skew or scale");
        Assertions.Check(LightDefaults.Shown(2) == (LightFields.All & ~spot & ~skew), "point: no spot fields, no skew or scale");
        Assertions.Check(LightDefaults.Shown(3) == (LightFields.All & ~skew), "spot: its angle and angular falloff, no skew or scale");
        Assertions.Check(LightDefaults.Shown(4) == (LightFields.All & ~LightFields.SpotLightAngleDegrees),
            "flat: its skew, scale and angular falloff (its edge softness), no spot angle (it does nothing on a flat light, S0)");
        const LightFields common = LightFields.LightFlags | LightFields.LightShape | LightFields.Color | LightFields.Intensity | LightFields.FalloffType
            | LightFields.FalloffFactor | LightFields.ShadowPlaneNear | LightFields.ShadowPlaneFar | LightFields.CharacterShadowRange
            | LightFields.Position | LightFields.Rotation;
        foreach (var shape in new uint[] { 1, 2, 3, 4 })
            Assertions.Check((LightDefaults.Shown(shape) & common) == common, $"shape {shape}: the fields every light has");
        const LightFields placed = LightFields.LightShape | LightFields.Position | LightFields.Rotation;
        foreach (var shape in new uint[] { 2, 3, 4 })
            Assertions.Check(LightDefaults.Resettable(shape) == (LightFields.All & ~placed), $"shape {shape}: every field resets but its shape, place and turn");
        Assertions.Check(LightDefaults.Resettable(1) == (LightFields.All & ~placed & ~LightFields.Range), "world: its range has no new value either");
    }

    static void CloneCopiesEveryField()
    {
        var f = new Fixture();
        var source = f.Add();
        Assertions.Check(f.Lights.Set(source.Id, Source, LightFields.All) == null, "the source set");
        foreach (var field in SingleFields)
            Assertions.Check(Source.With(default, field) != Source, $"{field}: the source's isn't zero (the fake's create starts from zeros)");
        var (clone, problem) = f.Lights.Clone(source.Id);
        Assertions.Check(clone != null && problem == null, "cloned");
        Assertions.Check(clone is { Id: 2, Label: "Light 2", Hidden: false }, "a new light, Light 2, on");
        Assertions.Check(f.Game.Live[clone!.Address] == Source, "every field the source's: flags, falloff type, skew, place and turn included");
        Assertions.Check(f.Game.CreatedFields == LightFields.All, "every field given to the create");
        Assertions.Check(f.Game.Live[source.Address] == Source && clone.Address != source.Address, "the source unchanged, a light of its own");
        Assertions.Check(f.Lights.Views.Select(view => view.Id).SequenceEqual([1, 2]), "both listed");

        Assertions.Check(f.Lights.SetVisible(source.Id, false) == null, "the source turned off");
        var (second, _) = f.Lights.Clone(source.Id);
        Assertions.Check(second is { Hidden: false } && !f.Game.Hidden.Contains(second.Address), "a clone of a light that is off is on");
        Assertions.Check(second != null && f.Game.Live[second.Address] == Source, "with the same values");
        Assertions.Check(f.Game.Violations.Count == 0, "nothing but a light touched");
    }

    static void CloneCamera()
    {
        var f = new Fixture();
        var world = GPoseLight with { LightShape = (uint)LightShapeId.WorldLight, Range = 50f };
        var camera = f.Game.CameraOn(0, world);
        Assertions.Check(f.Lights.ReadCamera(0)?.Values == world, "the camera light read through the list");
        var (clone, problem) = f.Lights.CloneCamera(0);
        Assertions.Check(clone != null && problem == null, "a camera light cloned");
        Assertions.Check(clone is { Id: 1, Label: "Light 1" }, "as Light 1");
        Assertions.Check(f.Game.Live[clone!.Address] == world, "every field, a world light's range too");
        Assertions.Check(f.Game.CreatedFields == LightFields.All, "every field given to the create");
        Assertions.Check(f.Lights.CameraViews[0].BaselineAddress == 0 && !f.Game.Touched(camera), "the camera light neither written nor given a baseline");
        Assertions.Check(f.Game.Live[camera] == world, "and unchanged");
    }

    static void CloneRefusals()
    {
        var f = new Fixture();
        Assertions.Check(f.Lights.Clone(1).Problem == "Light 1 doesn't exist.", "an unknown id");
        Assertions.Check(f.Lights.CloneCamera(0).Problem is { } empty && empty.Contains("isn't on", StringComparison.Ordinal), "an empty slot");
        Assertions.Check(f.Lights.CloneCamera(3).Problem is { } high && high.Contains("There are 3", StringComparison.Ordinal), "slot 4");
        Assertions.Check(f.Lights.CloneCamera(-1).Problem is { } low && low.Contains("There are 3", StringComparison.Ordinal), "slot 0");
        f.Game.CameraOn(1, GPoseLight with { LightShape = 6 });
        Assertions.Check(f.Lights.CloneCamera(1).Problem == LightDefaults.ShapeRefused(6), "a camera light of shape 6");
        f.Game.CameraOn(2, GPoseLight with { LightFlags = 64 });
        Assertions.Check(f.Lights.CloneCamera(2).Problem is { } flags && flags.Contains("light flags", StringComparison.Ordinal), "a camera light with an unnamed flag");
        Assertions.Check(Creates(f.Game) == 0, "nothing made by a refusal");
        var light = f.Add();
        f.Game.Vanish(light.Address);
        Assertions.Check(f.Lights.Clone(light.Id).Problem == "Light 1 is gone.", "a source gone by itself");
        Assertions.Check(f.Lights.Find(light.Id) == null, "is forgotten");
        f.Game.CameraOn(0, GPoseLight);
        f.Game.InGPose = false;
        Assertions.Check(f.Lights.CloneCamera(0).Problem == LightList.NotInGPose, "outside GPose: a camera light");
        Assertions.Check(f.Lights.Clone(1).Problem == LightList.NotInGPose, "outside GPose: a light");
        Assertions.Check(f.Lights.ReadCamera(0) == null, "outside GPose no camera light is read");
        f.Game.InGPose = true;
        f.Game.ThrowCreate = true;
        Assertions.Check(f.Lights.CloneCamera(0).Problem is { } thrown && thrown.Contains("no light", StringComparison.Ordinal), "a create that throws: its reason");
        Assertions.Check(Creates(f.Game) == 2 && f.Lights.Count == 0, "only the light added and the throw tried; nothing listed");
        Assertions.Check(f.Game.Violations.Count == 0, "nothing but a light touched");
    }

    static void MoveToCamera()
    {
        var f = new Fixture();
        var light = f.Add();
        f.Lights.Set(light.Id, Source, LightFields.All);
        var pose = new FreePose(new Vector3(7, 8, 9), -1.1f, 0.4f);
        f.Game.CameraPose = pose;
        Assertions.Check(f.Lights.MoveToCamera(light.Id) == null, "moved");
        Assertions.Check(f.Game.Calls[^1] == $"write 0x{light.Address:X} {LightFields.Position | LightFields.Rotation}", "only the place and turn written");
        var moved = f.Game.Live[light.Address];
        Assertions.Check(moved.Position == pose.Position && moved.Rotation == LightAim.From(pose), "at the camera, looking where it looks");
        Assertions.Check(moved with { Position = Source.Position, Rotation = Source.Rotation } == Source, "the rest kept");
        var calls = f.Game.Calls.Count;
        f.Game.CameraPose = null;
        Assertions.Check(f.Lights.MoveToCamera(light.Id) == LightList.NoCamera, "no camera: refused");
        f.Game.CameraPose = new FreePose(new Vector3(float.NaN), 0, 0);
        Assertions.Check(f.Lights.MoveToCamera(light.Id) == LightList.NoCamera, "a camera pose that isn't finite: refused");
        f.Game.CameraPose = pose;
        Assertions.Check(f.Lights.MoveToCamera(9) == "Light 9 doesn't exist.", "an unknown id");
        f.Game.InGPose = false;
        Assertions.Check(f.Lights.MoveToCamera(light.Id) == LightList.NotInGPose, "outside GPose: refused");
        Assertions.Check(f.Game.Calls.Count == calls, "no write for a refusal");
    }

    static void OnAndOff()
    {
        var f = new Fixture();
        var light = f.Add();
        var other = f.Add();
        Assertions.Check(f.Lights.Find(light.Id) is { Hidden: false } && f.Lights.Read(light.Id)?.Visible == true, "a new light is on");
        Assertions.Check(f.Lights.SetVisible(light.Id, false) == null, "turned off");
        Assertions.Check(f.Game.Calls[^1] == $"visible 0x{light.Address:X} False", "by its visibility");
        Assertions.Check(f.Lights.Find(light.Id) is { Hidden: true } && f.Lights.Read(light.Id)?.Visible == false, "remembered and not drawn");
        Assertions.Check(f.Lights.Find(other.Id) is { Hidden: false } && f.Lights.Read(other.Id)?.Visible == true, "only that light");
        Assertions.Check(f.Lights.Set(light.Id, Edit, LightFields.Intensity) == null, "a set while off");
        Assertions.Check(f.Lights.Find(light.Id) is { Hidden: true } && f.Lights.Read(light.Id)?.Visible == false, "kept off through a set");
        Assertions.Check(f.Lights.Read(light.Id)?.Values.Intensity == Edit.Intensity, "the set written");
        Assertions.Check(f.Lights.SetVisible(light.Id, true) == null, "turned on");
        Assertions.Check(f.Lights.Find(light.Id) is { Hidden: false } && f.Lights.Read(light.Id)?.Visible == true, "on again");
        Assertions.Check(f.Lights.Read(light.Id)?.Values.Intensity == Edit.Intensity, "the intensity left as set");
        f.Lights.SetVisible(light.Id, false);
        Assertions.Check(f.Lights.Delete(light.Id) == null && f.Game.Calls[^1] == $"destroy 0x{light.Address:X}", "a light that is off is deleted all the same");
        f.Lights.SetVisible(other.Id, false);
        Assertions.Check(f.Lights.Exit() == (0, 0, 1) && f.Game.Calls[^1] == $"destroy 0x{other.Address:X}", "and the exit destroys one that is off");

        var g = new Fixture();
        var gone = g.Add();
        g.Game.InGPose = false;
        Assertions.Check(g.Lights.SetVisible(gone.Id, false) == LightList.NotInGPose, "outside GPose: refused");
        g.Game.InGPose = true;
        Assertions.Check(g.Lights.SetVisible(9, false) == "Light 9 doesn't exist.", "an unknown id");
        g.Game.Vanish(gone.Address);
        Assertions.Check(g.Lights.SetVisible(gone.Id, false) == "Light 1 is gone.", "a light gone by itself");
        Assertions.Check(g.Lights.Count == 0, "is forgotten");
        Assertions.Check(!g.Game.Calls.Any(call => call.StartsWith("visible", StringComparison.Ordinal)), "no visibility written for a refusal");
        Assertions.Check(f.Game.Violations.Count + g.Game.Violations.Count == 0, "nothing but our lights touched");
    }

    static void ResetToShape()
    {
        var f = new Fixture();
        var spot = f.Add((uint)LightShapeId.SpotLight);
        f.Lights.Set(spot.Id, Source, LightFields.All);
        var fresh = LightDefaults.For(3)!.Value with { Intensity = NewKey };
        Assertions.Check(f.Lights.Reset(spot.Id, LightFields.Intensity) == null, "the intensity reset");
        Assertions.Check(f.Game.Calls[^1] == $"write 0x{spot.Address:X} {LightFields.Intensity}", "that field alone written");
        Assertions.Check(f.Game.Live[spot.Address] == Source with { Intensity = fresh.Intensity }, "to a new spot light's; the rest kept");
        Assertions.Check(f.Lights.Reset(spot.Id, LightFields.All) == null, "every field reset");
        Assertions.Check(f.Game.Live[spot.Address] == fresh with { Position = Source.Position, Rotation = Source.Rotation }, "all a new spot light's but its place and turn");

        var world = f.Add((uint)LightShapeId.WorldLight);
        f.Lights.Set(world.Id, Source with { LightShape = 1 }, LightFields.All);
        var calls = f.Game.Calls.Count;
        Assertions.Check(f.Lights.Reset(world.Id, LightFields.Range) is { } range && range.Contains("Nothing to reset", StringComparison.Ordinal), "a world light's range has no new value");
        Assertions.Check(f.Lights.Reset(world.Id, LightFields.LightShape | LightFields.Position | LightFields.Rotation) is { } placed
            && placed.Contains("Nothing to reset", StringComparison.Ordinal), "nor a shape, place or turn");
        Assertions.Check(f.Game.Calls.Count == calls, "nothing written for those");
        Assertions.Check(f.Lights.Reset(world.Id, LightFields.All) == null, "a world light reset");
        Assertions.Check(f.Game.Live[world.Address] is { LightShape: 1, Range: var kept } && kept == Source.Range, "its shape and range kept");

        var point = f.Add((uint)LightShapeId.PointLight);
        f.Lights.Set(point.Id, Source, LightFields.LightShape | LightFields.Range);
        Assertions.Check(f.Lights.Reset(point.Id, LightFields.Range) == null && f.Game.Live[point.Address].Range == 15f, "the range of the shape it has now (spot, 15)");

        Assertions.Check(f.Lights.Reset(9, LightFields.Range) == "Light 9 doesn't exist.", "an unknown id");
        f.Game.Vanish(point.Address);
        Assertions.Check(f.Lights.Reset(point.Id, LightFields.Range) == $"Light {point.Id} is gone.", "a light gone by itself");
        f.Game.InGPose = false;
        Assertions.Check(f.Lights.Reset(spot.Id, LightFields.Range) == LightList.NotInGPose, "outside GPose: refused");
        Assertions.Check(f.Game.Violations.Count == 0, "nothing but a light touched");
    }

    static void CameraPutBackFields()
    {
        var f = new Fixture();
        var camera = f.Game.CameraOn(0, GPoseLight);
        f.Lights.SetCamera(0, Edit, LightFields.Intensity | LightFields.Range | LightFields.Color);
        Assertions.Check(f.Lights.RestoreCamera(0, LightFields.Range) == null, "the range put back");
        Assertions.Check(f.Game.Calls[^1] == $"write 0x{camera:X} {LightFields.Range}", "that field alone written");
        Assertions.Check(f.Game.Live[camera] == Edit.With(GPoseLight, ~(LightFields.Intensity | LightFields.Color) & LightFields.All), "as found; the other changes stay");
        Assertions.Check(f.Lights.CameraViews[0] is { Touched: var left, BaselineAddress: var kept } && left == (LightFields.Intensity | LightFields.Color) && kept == camera,
            "the baseline keeps the rest");
        var calls = f.Game.Calls.Count;
        Assertions.Check(f.Lights.RestoreCamera(0, LightFields.Range) is { } again && again.Contains("has no changes to reset", StringComparison.Ordinal), "the range again: nothing to put back");
        Assertions.Check(f.Lights.RestoreCamera(0, LightFields.Position) is not null, "a field never changed: nothing to put back");
        Assertions.Check(f.Game.Calls.Count == calls, "nothing written for those");
        Assertions.Check(f.Lights.RestoreCamera(0, LightFields.All) == null, "the rest put back");
        Assertions.Check(f.Game.Calls[^1] == $"write 0x{camera:X} {LightFields.Intensity | LightFields.Color}", "only the fields still changed written");
        Assertions.Check(f.Game.Live[camera] == GPoseLight, "the light as GPose had it");
        Assertions.Check(f.Lights.CameraViews[0].BaselineAddress == 0, "the baseline dropped once nothing is left");
        calls = f.Game.Calls.Count;
        Assertions.Check(f.Lights.RestoreCameraLights() == 0 && f.Game.Calls.Count == calls, "nothing left for the exit");
        f.Game.Live[camera] = GPoseLight with { Intensity = 3 };
        f.Lights.SetCamera(0, Edit, LightFields.Range);
        Assertions.Check(f.Lights.RestoreCamera(0, LightFields.All) == null && f.Game.Live[camera] == GPoseLight with { Intensity = 3 }, "a later change takes a new baseline");
    }

    static void CameraPutBackRefusals()
    {
        var f = new Fixture();
        var old = f.Game.CameraOn(0, GPoseLight);
        f.Lights.SetCamera(0, Edit, LightFields.Range);
        var calls = f.Game.Calls.Count;
        f.Game.InGPose = false;
        Assertions.Check(f.Lights.RestoreCamera(0, LightFields.All) == LightList.NotInGPose, "outside GPose: refused");
        Assertions.Check(f.Game.Calls.Count == calls && f.Lights.CameraViews[0].BaselineAddress == old, "nothing written, the baseline left for the exit");
        f.Game.InGPose = true;
        Assertions.Check(f.Lights.RestoreCamera(3, LightFields.All) is { } high && high.Contains("There are 3", StringComparison.Ordinal), "slot 4");
        Assertions.Check(f.Lights.RestoreCamera(2, LightFields.All) is { } never && never.Contains("has no changes to reset", StringComparison.Ordinal), "a slot never changed");
        f.Game.Vanish(old);
        var rebuilt = f.Game.CameraOn(0, GPoseLight with { Range = 7 });
        Assertions.Check(f.Lights.RestoreCamera(0, LightFields.All) is { } other && other.Contains("is now a different light", StringComparison.Ordinal), "another light in the slot: refused");
        Assertions.Check(f.Game.Calls.Count == calls && f.Game.Live[rebuilt].Range == 7, "neither light written");
        Assertions.Check(f.Lights.CameraViews[0].BaselineAddress == 0, "the old light's baseline dropped");

        var g = new Fixture();
        var freed = g.Game.CameraOn(1, GPoseLight);
        g.Lights.SetCamera(1, Edit, LightFields.Range);
        g.Game.Vanish(freed);
        calls = g.Game.Calls.Count;
        Assertions.Check(g.Lights.RestoreCamera(1, LightFields.All) is not null && g.Game.Calls.Count == calls, "the same address without the light table: nothing written");
        Assertions.Check(f.Game.Violations.Count + g.Game.Violations.Count == 0, "no write to an address that isn't a light");
    }

    // P6.6a, world lights: copy and hide.

    // A world light whose every field differs from a fresh create's zeros, away from the camera (Pose is at 1, 2, 3).
    private static readonly LightValues WorldValues = new(6, 3, new Vector3(2, 3, 4), 5f, 0.2f, 20f, 2, new Vector2(0.1f, 0.2f), 1.5f, 40f, 3f, 25f, 90f,
        new Vector3(10, 2, 3), Quaternion.CreateFromYawPitchRoll(0.5f, 0.2f, 0));

    private static int Count(FakeGame game, string call) => game.Calls.Count(each => each == call);

    private static string Shown(nint address, bool visible) => $"world-visible 0x{address:X} {visible}";

    static void WalkFiltersAndSorts()
    {
        var f = new Fixture();
        var far = f.Game.WorldOn(WorldValues with { Position = new Vector3(1, 2, 53) });
        var near = f.Game.WorldOn(WorldValues with { Position = new Vector3(4, 2, 3) }, visible: false);
        var lost = f.Game.WorldOn(WorldValues with { Position = new Vector3(float.NaN, 0, 0) });
        var ours = f.Add();
        var camera = f.Game.CameraOn(0, GPoseLight);
        f.Game.WorldTree.AddRange([ours.Address, camera, near]);
        var (found, problem) = f.Lights.WalkWorld();
        Assertions.Check(problem == null && f.Game.Walks == 1, "one walk");
        Assertions.Check(found.Select(view => view.Address).SequenceEqual([near, far, lost]), "our light and the camera light left out, each once, nearest first, an unknown distance last");
        Assertions.Check(found[0] is { Distance: 3f, Visible: false } && found[1].Distance == 50f && found[2].Distance == null, "the distances from the camera, and the state as read");
        Assertions.Check(found[0].Values == WorldValues with { Position = new Vector3(4, 2, 3) }, "the values as read");
        Assertions.Check(f.Lights.WorldLights.SequenceEqual(found) && f.Lights.LastWalk?.Visited == f.Game.WorldTree.Count, "kept for the tab and the report");
        Assertions.Check(f.Game.Calls.Count(call => call.StartsWith("world-visible", StringComparison.Ordinal)) == 0, "a walk writes nothing");

        f.Game.CameraPose = null;
        Assertions.Check(f.Lights.WalkWorld().Lights.All(view => view.Distance == null), "no camera: no distances");
        Assertions.Check(f.Lights.WorldLights.Select(view => view.Address).SequenceEqual(new[] { near, far, lost }.Order()), "then by address");
        f.Game.CameraPose = Pose;

        f.Game.ThrowWalk = true;
        Assertions.Check(f.Lights.WalkWorld() is { Lights.Count: 0, Problem: null } && f.Lights.WorldLights.Count == 0, "a walk that throws finds nothing");
        Assertions.Check(f.Warnings.Any(warning => warning.Contains("walk failed", StringComparison.Ordinal)), "and says so");
        f.Game.ThrowWalk = false;
        f.Game.InGPose = false;
        var walks = f.Game.Walks;
        Assertions.Check(f.Lights.WalkWorld().Problem == LightList.NotInGPose && f.Game.Walks == walks, "outside GPose: refused, no walk");
        Assertions.Check(f.Game.Violations.Count == 0, "nothing but a light touched");
    }

    static void NearestIsPure()
    {
        LightRead At(Vector3 position) => new(WorldValues with { Position = position }, 0, true);
        var seen = new[]
        {
            new WorldLightSeen(0x30, At(new Vector3(0, 0, 2))),
            new WorldLightSeen(0x10, At(new Vector3(0, 0, 2))),
            new WorldLightSeen(0x20, At(new Vector3(0, 0, 1))),
            new WorldLightSeen(0x20, At(new Vector3(0, 0, 9))),
            new WorldLightSeen(0x40, At(new Vector3(0, 0, 0.5f))),
            new WorldLightSeen(0, At(Vector3.Zero)),
            new WorldLightSeen(0x50, At(new Vector3(float.PositiveInfinity, 0, 0))),
        };
        var views = LightList.Nearest(seen, new HashSet<nint> { 0x40 }, Vector3.Zero);
        Assertions.Check(views.Select(view => view.Address).SequenceEqual([0x20, 0x10, 0x30, 0x50]), "excluded and null left out, the first of a repeat kept, nearest then by address, unknown last");
        Assertions.Check(views[0].Distance == 1f && views[^1].Distance == null, "an infinite distance is unknown");
        Assertions.Check(LightList.Nearest(seen, new HashSet<nint>(), null).Select(view => view.Address).SequenceEqual([0x10, 0x20, 0x30, 0x40, 0x50]), "no camera: by address");
    }

    static void ImportCopiesAndHides()
    {
        var f = new Fixture();
        var original = f.Game.WorldOn(WorldValues);
        f.Add();
        foreach (var field in SingleFields)
            Assertions.Check(WorldValues.With(default, field) != WorldValues, $"{field}: the world light's isn't zero (the fake's create starts from zeros)");
        var walks = f.Game.Walks;
        var (copy, problem) = f.Lights.Import(original);
        Assertions.Check(copy != null && problem == null, "imported");
        Assertions.Check(f.Game.Walks == walks + 1, "after a fresh walk");
        Assertions.Check(copy is { Id: 2, Label: "World light 2", Imported: true, Hidden: false }, "a new light, World light 2, on");
        Assertions.Check(f.Game.Live[copy!.Address] == WorldValues && f.Game.CreatedFields == LightFields.All, "every field the world light's: flags, falloff type, skew, place and turn included");
        Assertions.Check(f.Game.Hidden.Contains(original) && f.Game.Calls[^1] == Shown(original, false), "the original hidden by its visibility");
        Assertions.Check(f.Game.Live[original] == WorldValues, "and not otherwise written");
        Assertions.Check(copy.Import == new LightImport(original, WorldValues.Position, true, 0, WorldValues.LightShape), "the import kept: the original, its place and that it was visible");
        Assertions.Check(f.Lights.ImportedBy(original)?.Id == copy.Id && f.Lights.ImportedBy(copy.Address) == null, "the original marked as imported by the copy");
        Assertions.Check(f.Lights.Views.Count(view => view.Imported) == 1, "only the copy is an import");
        var calls = f.Game.Calls.Count;
        f.Lights.Step();
        Assertions.Check(f.Game.Calls.Count == calls, "the next tick writes nothing while it stays hidden");

        var g = new Fixture();
        var dark = g.Game.WorldOn(WorldValues, visible: false);
        var (unlit, _) = g.Lights.Import(dark);
        Assertions.Check(unlit is { Import.WasVisible: false } && !g.Game.Calls.Any(call => call.StartsWith("world-visible", StringComparison.Ordinal)),
            "a world light already off is copied with no write, and remembered as off");
        Assertions.Check(f.Game.Violations.Count + g.Game.Violations.Count == 0, "nothing but a light touched");
    }

    static void ImportRefusals()
    {
        var f = new Fixture();
        var original = f.Game.WorldOn(WorldValues);
        var (copy, _) = f.Lights.Import(original);
        var creates = Creates(f.Game);
        Assertions.Check(f.Lights.Import(original).Problem is { } twice && twice.Contains(copy!.Label, StringComparison.Ordinal), "the same world light again: refused, naming the copy");
        var ours = f.Add();
        creates++;
        var camera = f.Game.CameraOn(1, GPoseLight);
        f.Game.WorldTree.AddRange([ours.Address, camera]);
        Assertions.Check(f.Lights.Import(ours.Address).Problem == LightList.NotFound, "one of our lights: not a world light");
        Assertions.Check(f.Lights.Import(copy!.Address).Problem == LightList.NotFound, "an import's copy: not a world light");
        Assertions.Check(f.Lights.Import(camera).Problem == LightList.NotFound, "a camera light: not a world light");
        var gone = f.Game.WorldOn(WorldValues);
        f.Game.WorldTree.Remove(gone);
        Assertions.Check(f.Lights.Import(gone).Problem == LightList.NotFound, "an address the walk doesn't find: refused");
        Assertions.Check(f.Lights.Import(0x7777).Problem == LightList.NotFound, "an address that isn't a light: refused");
        var line = f.Game.WorldOn(WorldValues with { LightShape = 6 });
        Assertions.Check(f.Lights.Import(line).Problem == LightDefaults.ShapeRefused(6), "a world light of shape 6: refused as a clone is");
        var flagged = f.Game.WorldOn(WorldValues with { LightFlags = 64 });
        Assertions.Check(f.Lights.Import(flagged).Problem is { } flags && flags.Contains("light flags", StringComparison.Ordinal), "an unnamed flag: refused");
        Assertions.Check(Creates(f.Game) == creates, "nothing made by a refusal");
        Assertions.Check(!f.Game.Hidden.Contains(line) && !f.Game.Hidden.Contains(flagged) && !f.Game.Touched(line) && !f.Game.Touched(flagged), "and nothing hidden");
        f.Game.InGPose = false;
        var walks = f.Game.Walks;
        Assertions.Check(f.Lights.Import(f.Game.WorldOn(WorldValues)).Problem == LightList.NotInGPose && f.Game.Walks == walks, "outside GPose: refused, no walk");
        Assertions.Check(f.Game.Violations.Count == 0, "nothing but a world light hidden");
    }

    private static WorldLightSpot Spot(Vector3? position = null, uint? shape = null) => new(position ?? WorldValues.Position, shape ?? WorldValues.LightShape);

    /// <summary>One light's <see cref="LightList.Adopt"/>: why not, or null.</summary>
    private static string? Adopt(Fixture f, int id, WorldLightSpot original) => f.Lights.Adopt([(id, original)]).GetValueOrDefault(id);

    /// <summary>A lamp's bulb and its cone stand at one spot: each copy takes the one it was made from, whatever its own shape is now.</summary>
    static void AdoptsAtOneSpot()
    {
        var f = new Fixture();
        const uint Cone = (uint)LightShapeId.SpotLight, Bulb = (uint)LightShapeId.PointLight;
        var cone = f.Game.WorldOn(WorldValues with { LightShape = Cone });
        var bulb = f.Game.WorldOn(WorldValues with { LightShape = Bulb });
        LightView first = f.Add(Cone), second = f.Add((uint)LightShapeId.FlatLight);
        var walks = f.Game.Walks;
        Assertions.Check(f.Lights.Adopt([(first.Id, Spot(shape: Bulb)), (second.Id, Spot(shape: Cone)), (99, Spot(shape: Cone))]) is { Count: 1 } left && left.ContainsKey(99) &&
                         f.Lights.Views[0].Import?.Original == bulb && f.Lights.Views[1].Import?.Original == cone && f.Game.Hidden.SetEquals([bulb, cone]) && f.Game.Walks == walks + 1,
            "each copy takes the light of the shape saved, in one walk; an id that is no light is said");
        var again = f.Add(Bulb);
        f.Lights.Delete(second.Id);
        Assertions.Check(Adopt(f, again.Id, Spot(shape: Bulb)) == null && !f.Game.Hidden.Contains(cone) && f.Lights.Views[^1].Import?.Original == bulb, "the bulb hidden for its copy already: shared, the cone beside it stays on");

        var twins = new Fixture();
        nint one = twins.Game.WorldOn(WorldValues), two = twins.Game.WorldOn(WorldValues);
        LightView a = twins.Add((uint)LightShapeId.FlatLight), b = twins.Add((uint)LightShapeId.FlatLight);
        Assertions.Check(twins.Lights.Adopt([(a.Id, Spot()), (b.Id, Spot())]).Count == 0 && twins.Game.Hidden.SetEquals([one, two]), "two alike: each copy takes one");
    }

    /// <summary>A scene's copy of a world light, made again: the light at the saved place is hidden as an import hides it, and shown again with the last copy's end.</summary>
    static void AdoptsTheOriginal()
    {
        var f = new Fixture();
        f.Game.WorldOn(WorldValues with { Position = WorldValues.Position + new Vector3(0.5f, 0, 0) });
        var original = f.Game.WorldOn(WorldValues);
        var copy = f.Add();
        Assertions.Check(Adopt(f, copy.Id, Spot(WorldValues.Position + new Vector3(0.001f, 0, 0))) == null && f.Game.Hidden.SetEquals([original]), "the light at the place is hidden, its neighbour isn't");
        Assertions.Check(f.Lights.Views[0] is { Imported: true, Import: { } import } && import == new LightImport(original, WorldValues.Position, true, 0, WorldValues.LightShape), "and kept as the copy's original");
        var again = f.Add();
        var calls = f.Game.Calls.Count;
        Assertions.Check(Adopt(f, again.Id, Spot()) == null && f.Game.Calls.Skip(calls).SequenceEqual(["walk"]) && f.Lights.Views[1].Import is { WasVisible: true, Original: var shared } && shared == original,
            "a second copy of it: hidden already, nothing written, and its original too");
        f.Lights.Delete(copy.Id);
        Assertions.Check(f.Game.Hidden.SetEquals([original]), "deleting one copy leaves it hidden for the other");
        f.Lights.Delete(again.Id);
        Assertions.Check(!f.Game.Hidden.Contains(original), "deleting the last shows it again");
        LightView both = f.Add(), pair = f.Add();
        f.Lights.Adopt([(both.Id, Spot()), (pair.Id, Spot())]);
        calls = f.Game.Calls.Count;
        f.Lights.DeleteAll();
        Assertions.Check(f.Game.Hidden.Count == 0 && f.Game.Calls.Skip(calls).Count(call => call == Shown(original, true)) == 1, "two deleted at once: shown again, once");
        again = f.Add();
        Assertions.Check(Adopt(f, again.Id, Spot(shape: (uint)LightShapeId.FlatLight)) != null, "one of another shape there: not the one");
        Assertions.Check(Adopt(f, again.Id, Spot(new Vector3(90, 0, 0))) is { } gone && gone.Contains("isn't in the zone", StringComparison.Ordinal) && f.Lights.Views[0] is { Import: null, Imported: false },
            "no light there: refused, the copy a light like any other");
        f.Game.FailWorldVisible = true;
        Assertions.Check(Adopt(f, again.Id, Spot()) != null && f.Lights.Views[0] is { Import: null }, "a hide the game refuses: refused, the copy kept");
        f.Game.FailWorldVisible = false;
        f.Lights.SetWorldOn(original, false);
        Assertions.Check(Adopt(f, again.Id, Spot()) == null && f.Lights.WorldOff.Count == 0 && f.Lights.Views[0].Import is { WasVisible: true },
            "one turned off here: taken over, as visible");
        Assertions.Check(Adopt(f, 99, Spot()) != null, "no such light: refused");
        f.Game.InGPose = false;
        Assertions.Check(Adopt(f, again.Id, Spot()) == LightList.NotInGPose && f.Game.Violations.Count == 0, "outside GPose: refused");
    }

    static void ImportHideFails()
    {
        var f = new Fixture();
        var original = f.Game.WorldOn(WorldValues);
        f.Game.FailWorldVisible = true;
        var (copy, problem) = f.Lights.Import(original);
        Assertions.Check(copy == null && problem is { } why && why.Contains("couldn't be hidden", StringComparison.Ordinal), "a hide the game refuses: refused");
        Assertions.Check(f.Lights.Count == 0 && f.Game.Ours.Count == 0 && f.Game.Calls[^1].StartsWith("destroy", StringComparison.Ordinal), "and the copy destroyed");
        Assertions.Check(f.Warnings.Count == 1, "said once");
    }

    static void KeepHiddenSameLightOnly()
    {
        // The game shows it again: hidden again on the tick, and counted.
        var f = new Fixture();
        var original = f.Game.WorldOn(WorldValues);
        var (copy, _) = f.Lights.Import(original);
        f.Game.Hidden.Remove(original);
        f.Lights.Step();
        Assertions.Check(f.Game.Hidden.Contains(original) && f.Game.Calls[^1] == Shown(original, false), "shown by the game: hidden again on the tick");
        Assertions.Check(f.Lights.Find(copy!.Id)?.Import?.Rehides == 1, "counted");
        var calls = f.Game.Calls.Count;
        f.Lights.Step();
        f.Lights.Step();
        Assertions.Check(f.Game.Calls.Count == calls, "no write while it stays hidden");

        // Another light at the address (its place differs): let go, never written.
        f.Game.Live[original] = WorldValues with { Position = new Vector3(0, 0, 0) };
        f.Game.Hidden.Remove(original);
        f.Lights.Step();
        Assertions.Check(f.Game.Calls.Count == calls && !f.Game.Hidden.Contains(original), "another light at the address: not hidden");
        Assertions.Check(f.Lights.Find(copy.Id) is { Imported: true, Import: null }, "the original let go; the copy stays, still marked as imported");
        Assertions.Check(f.Warnings.Any(warning => warning.Contains(copy.Label, StringComparison.Ordinal)), "and said");
        Assertions.Check(f.Lights.ImportedBy(original) == null, "the address can be imported again");
        f.Lights.Delete(copy.Id);
        Assertions.Check(f.Game.Walks == 1 && f.Game.Calls[^1] == $"destroy 0x{copy.Address:X}" && f.Game.Calls.Count == calls + 1, "deleting the copy walks for nothing and writes no original");

        // The address no longer holds a light (its table changed): let go, never written.
        var g = new Fixture();
        var freed = g.Game.WorldOn(WorldValues);
        g.Lights.Import(freed);
        g.Game.Vanish(freed);
        calls = g.Game.Calls.Count;
        g.Lights.Step();
        Assertions.Check(g.Game.Calls.Count == calls && g.Lights.Views[0].Import == null, "no light at the address: let go unwritten");
        g.Lights.Exit();
        Assertions.Check(!g.Game.Calls.Skip(calls).Any(call => call.Contains($"0x{freed:X}", StringComparison.Ordinal)), "and the exit never touches it");

        // The tick re-hides only in GPose; out of it the exit runs.
        var h = new Fixture();
        var other = h.Game.WorldOn(WorldValues);
        h.Lights.Import(other);
        h.Game.Hidden.Remove(other);
        h.Lights.KeepOriginalsHidden();
        Assertions.Check(h.Game.Calls[^1] == Shown(other, false), "the re-hide is its own method");
        h.Game.FailWorldVisible = true;
        h.Game.Hidden.Remove(other);
        h.Lights.KeepOriginalsHidden();
        Assertions.Check(h.Lights.Views[0] is { Imported: true, Import: null }, "a re-hide the game refuses: the original let go");
        Assertions.Check(f.Game.Violations.Count + g.Game.Violations.Count + h.Game.Violations.Count == 0, "nothing but a world light written");
    }

    static void DeleteShowsBackAfterFreshWalk()
    {
        var f = new Fixture();
        var original = f.Game.WorldOn(WorldValues);
        var (copy, _) = f.Lights.Import(original);
        var start = f.Game.Calls.Count;
        Assertions.Check(f.Lights.Delete(copy!.Id) == null, "the copy deleted");
        Assertions.Check(f.Game.Calls.Skip(start).SequenceEqual(["walk", Shown(original, true), $"destroy 0x{copy.Address:X}"]),
            "a fresh walk, the original shown again, then the copy destroyed");
        Assertions.Check(!f.Game.Hidden.Contains(original) && f.Lights.ImportedBy(original) == null, "the original on and free");
        var (again, problem) = f.Lights.Import(original);
        Assertions.Check(again != null && problem == null, "and it can be imported again");

        // Delete all: one walk for every import, the originals shown before any copy goes.
        var g = new Fixture();
        var first = g.Game.WorldOn(WorldValues);
        var second = g.Game.WorldOn(WorldValues with { Position = new Vector3(20, 2, 3) });
        var made = g.Add();
        var (one, _) = g.Lights.Import(first);
        var (two, _) = g.Lights.Import(second);
        start = g.Game.Calls.Count;
        Assertions.Check(g.Lights.DeleteAll() == 3, "three destroyed");
        Assertions.Check(g.Game.Calls.Skip(start).SequenceEqual(["walk", Shown(first, true), Shown(second, true),
            $"destroy 0x{two!.Address:X}", $"destroy 0x{one!.Address:X}", $"destroy 0x{made.Address:X}"]), "one walk, both shown, then every light destroyed newest first");
        Assertions.Check(f.Game.Violations.Count + g.Game.Violations.Count == 0, "nothing but a world light written");
    }

    static void ShowBackOnlyWhenFoundAndVisible()
    {
        // Off when copied: not shown.
        var f = new Fixture();
        var dark = f.Game.WorldOn(WorldValues, visible: false);
        var (copy, _) = f.Lights.Import(dark);
        f.Lights.Delete(copy!.Id);
        Assertions.Check(f.Game.Walks == 2 && f.Game.Hidden.Contains(dark) && !f.Game.Calls.Any(call => call.StartsWith("world-visible", StringComparison.Ordinal)), "off when copied: left off");

        // The walk no longer finds it (streamed out), though the address still reads as a light: not shown.
        var g = new Fixture();
        var streamed = g.Game.WorldOn(WorldValues);
        var (gone, _) = g.Lights.Import(streamed);
        g.Game.WorldTree.Remove(streamed);
        var start = g.Game.Calls.Count;
        g.Lights.Delete(gone!.Id);
        Assertions.Check(g.Game.Calls.Skip(start).SequenceEqual(["walk", $"destroy 0x{gone.Address:X}"]), "not found by the fresh walk: not written");
        Assertions.Check(g.Warnings.Any(warning => warning.Contains("fresh walk", StringComparison.Ordinal)), "and said");

        // Found at the address but at another place: another light, not shown.
        var h = new Fixture();
        var moved = h.Game.WorldOn(WorldValues);
        var (copied, _) = h.Lights.Import(moved);
        h.Game.Live[moved] = WorldValues with { Position = Vector3.Zero };
        start = h.Game.Calls.Count;
        h.Lights.Delete(copied!.Id);
        Assertions.Check(h.Game.Calls.Skip(start).SequenceEqual(["walk", $"destroy 0x{copied.Address:X}"]), "another light at the address: not written");
        Assertions.Check(f.Game.Violations.Count + g.Game.Violations.Count + h.Game.Violations.Count == 0, "nothing but a world light written");
    }

    static void ExitShowsBackAfterGPose()
    {
        // GPose has ended (the exit runs a tick later): the world light is the zone's, so it is shown again all the same.
        var f = new Fixture();
        var camera = f.Game.CameraOn(0, GPoseLight);
        var original = f.Game.WorldOn(WorldValues);
        var (copy, _) = f.Lights.Import(original);
        f.Lights.SetCamera(0, Edit, LightFields.Range);
        f.Game.InGPose = false;
        var start = f.Game.Calls.Count;
        Assertions.Check(f.Lights.Exit() == (0, 1, 1), "after GPose: the camera light left, the original shown, the copy destroyed");
        Assertions.Check(f.Game.Calls.Skip(start).SequenceEqual(["walk", Shown(original, true), $"destroy 0x{copy!.Address:X}"]), "the original shown before the copy goes");
        Assertions.Check(f.Game.Live[camera].Range == Edit.Range, "the camera light not written after GPose");
        Assertions.Check(f.Lights.WorldLights.Count == 0 && f.Lights.LastWalk == null, "the last walk dropped");

        // In GPose (unload): the camera light back first, then the original, then the copy.
        var g = new Fixture();
        var slot = g.Game.CameraOn(0, GPoseLight);
        var world = g.Game.WorldOn(WorldValues);
        var (imported, _) = g.Lights.Import(world);
        g.Lights.SetCamera(0, Edit, LightFields.Range);
        start = g.Game.Calls.Count;
        Assertions.Check(g.Lights.Exit() == (1, 1, 1), "one of each");
        Assertions.Check(g.Game.Calls.Skip(start).SequenceEqual([$"write 0x{slot:X} {LightFields.Range}", "walk", Shown(world, true), $"destroy 0x{imported!.Address:X}"]),
            "camera light, fresh walk, original, copy");

        // The frame step out of GPose runs the same exit.
        var h = new Fixture();
        var lamp = h.Game.WorldOn(WorldValues);
        h.Lights.Import(lamp);
        h.Game.InGPose = false;
        h.Lights.Step();
        Assertions.Check(!h.Game.Hidden.Contains(lamp) && h.Lights.Count == 0, "the step out of GPose shows it again and destroys the copy");
        Assertions.Check(f.Game.Violations.Count + g.Game.Violations.Count + h.Game.Violations.Count == 0, "nothing but a world light written");
    }

    static void ShuttingDownLeavesOriginals()
    {
        var f = new Fixture();
        var original = f.Game.WorldOn(WorldValues);
        f.Lights.Import(original);
        f.Game.Unloading = true;
        var start = f.Game.Calls.Count;
        Assertions.Check(f.Lights.Exit() == (0, 0, 1), "the copy left to the game");
        Assertions.Check(f.Game.Calls.Count == start, "no walk, no write, no destroy while the game shuts down");
        Assertions.Check(f.Lights.Count == 0, "forgotten");
    }

    static void ZoneChangeForgetsImports()
    {
        var f = new Fixture();
        var original = f.Game.WorldOn(WorldValues);
        f.Lights.Import(original);
        f.Lights.WalkWorld();
        var calls = f.Game.Calls.Count;
        Assertions.Check(f.Lights.Forget() == 1, "the copy forgotten");
        Assertions.Check(f.Game.Calls.Count == calls, "with no game call: no walk, no write");
        Assertions.Check(f.Lights.ImportedBy(original) == null && f.Lights.WorldLights.Count == 0 && f.Lights.LastWalk == null, "the import and the last walk gone");
        f.Lights.Step();
        f.Game.InGPose = false;
        f.Lights.Step();
        Assertions.Check(f.Game.Calls.Count == calls, "the steps after touch nothing either");
    }

    static void CopyGoneByItselfShowsBack()
    {
        var f = new Fixture();
        var original = f.Game.WorldOn(WorldValues);
        var (copy, _) = f.Lights.Import(original);
        f.Game.Vanish(copy!.Address);
        var start = f.Game.Calls.Count;
        f.Lights.Step();
        Assertions.Check(f.Lights.Count == 0, "the copy forgotten");
        Assertions.Check(f.Game.Calls.Skip(start).SequenceEqual(["walk", Shown(original, true)]), "the original shown again after a fresh walk, as a delete would");
        Assertions.Check(!f.Game.Calls.Skip(start).Any(call => call.Contains($"0x{copy.Address:X}", StringComparison.Ordinal)), "the copy itself not touched");
        Assertions.Check(f.Game.Violations.Count == 0, "nothing but a world light written");
    }

    static void WorldOffAndOn()
    {
        var f = new Fixture();
        var lamp = f.Game.WorldOn(WorldValues);
        f.Lights.WalkWorld();
        var start = f.Game.Calls.Count;
        Assertions.Check(f.Lights.SetWorldOn(lamp, false) == null, "turned off");
        Assertions.Check(f.Game.Calls.Skip(start).SequenceEqual(["walk", Shown(lamp, false)]), "after a fresh walk, hidden by its visibility");
        Assertions.Check(f.Game.Live[lamp] == WorldValues && f.Lights.Count == 0, "not otherwise written, and no light made");
        Assertions.Check(f.Lights.WorldOff.TryGetValue(lamp, out var off) && off == new WorldLightOff(WorldValues.Position, 0), "remembered with its place");
        Assertions.Check(f.Lights.WorldLights.Single(view => view.Address == lamp).Visible == false, "the list shows it off");
        var calls = f.Game.Calls.Count;
        Assertions.Check(f.Lights.SetWorldOn(lamp, false) == null && f.Game.Calls.Count == calls, "off again: nothing to do");
        f.Lights.Step();
        Assertions.Check(f.Game.Calls.Count == calls, "the tick writes nothing while it stays hidden");

        f.Game.Hidden.Remove(lamp);
        f.Lights.Step();
        Assertions.Check(f.Game.Hidden.Contains(lamp) && f.Game.Calls[^1] == Shown(lamp, false) && f.Lights.WorldOff[lamp].Rehides == 1, "shown by the game: hidden again on the tick, counted");

        start = f.Game.Calls.Count;
        Assertions.Check(f.Lights.SetWorldOn(lamp, true) == null, "turned back on");
        Assertions.Check(f.Game.Calls.Skip(start).SequenceEqual(["walk", Shown(lamp, true)]), "after a fresh walk, shown");
        Assertions.Check(!f.Game.Hidden.Contains(lamp) && f.Lights.WorldOff.Count == 0, "on, and forgotten");
        Assertions.Check(f.Lights.WorldLights.Single(view => view.Address == lamp).Visible, "the list shows it on");
        Assertions.Check(f.Lights.SetWorldOn(lamp, true) is { } twice && twice.Contains("wasn't turned off here", StringComparison.Ordinal), "on again: refused, it isn't ours to turn on");
        Assertions.Check(f.Game.Violations.Count == 0, "nothing but a world light written");
    }

    static void WorldOffRefusals()
    {
        var f = new Fixture();
        var dark = f.Game.WorldOn(WorldValues, visible: false);
        Assertions.Check(f.Lights.SetWorldOn(dark, false) is { } zone && zone.Contains("already off in this zone", StringComparison.Ordinal) && !f.Game.Touched(dark), "off in the zone: refused, not written");
        Assertions.Check(f.Lights.SetWorldOn(dark, true) is not null && !f.Game.Touched(dark), "and never turned on");
        var ours = f.Add();
        var camera = f.Game.CameraOn(0, GPoseLight);
        f.Game.WorldTree.AddRange([ours.Address, camera]);
        Assertions.Check(f.Lights.SetWorldOn(ours.Address, false) == LightList.NotFound, "one of our lights: not a world light");
        Assertions.Check(f.Lights.SetWorldOn(camera, false) == LightList.NotFound, "a camera light: not a world light");
        Assertions.Check(f.Lights.SetWorldOn(0x7777, false) == LightList.NotFound, "an address that isn't a light: refused");
        var original = f.Game.WorldOn(WorldValues);
        var (copy, _) = f.Lights.Import(original);
        var calls = f.Game.Calls.Count;
        Assertions.Check(f.Lights.SetWorldOn(original, true) is { } hidden && hidden.Contains(copy!.Label, StringComparison.Ordinal), "hidden by a copy: on refused, naming the copy");
        Assertions.Check(f.Lights.SetWorldOn(original, false) is not null && f.Game.Calls.Count == calls, "and off refused, no walk, no write");
        var stuck = f.Game.WorldOn(WorldValues with { Position = new Vector3(30, 0, 0) });
        f.Game.FailWorldVisible = true;
        Assertions.Check(f.Lights.SetWorldOn(stuck, false) is not null && !f.Lights.WorldOff.ContainsKey(stuck), "a hide the game refuses: refused, not remembered");
        f.Game.FailWorldVisible = false;
        f.Game.InGPose = false;
        var walks = f.Game.Walks;
        Assertions.Check(f.Lights.SetWorldOn(stuck, false) == LightList.NotInGPose && f.Game.Walks == walks, "outside GPose: refused, no walk");
        Assertions.Check(f.Game.Violations.Count == 0, "nothing but a world light written");
    }

    static void WorldOffLetGo()
    {
        // Another light at the address (its place differs): let go on the tick, never written again.
        var f = new Fixture();
        var lamp = f.Game.WorldOn(WorldValues);
        f.Lights.SetWorldOn(lamp, false);
        f.Game.Live[lamp] = WorldValues with { Position = Vector3.Zero };
        f.Game.Hidden.Remove(lamp);
        var calls = f.Game.Calls.Count;
        f.Lights.Step();
        Assertions.Check(f.Game.Calls.Count == calls && f.Lights.WorldOff.Count == 0, "another light at the address: let go unwritten");
        Assertions.Check(f.Warnings.Any(warning => warning.Contains($"0x{lamp:X}", StringComparison.Ordinal)), "and said");

        // The address no longer holds a light: let go, and the exit never touches it.
        var g = new Fixture();
        var freed = g.Game.WorldOn(WorldValues);
        g.Lights.SetWorldOn(freed, false);
        g.Game.Vanish(freed);
        calls = g.Game.Calls.Count;
        g.Lights.Step();
        g.Lights.Exit();
        Assertions.Check(g.Game.Calls.Count == calls && g.Lights.WorldOff.Count == 0, "gone: let go, the exit walks for nothing");

        // On, but a fresh walk no longer finds it (streamed out): refused, forgotten, not written.
        var h = new Fixture();
        var streamed = h.Game.WorldOn(WorldValues);
        h.Lights.SetWorldOn(streamed, false);
        h.Game.WorldTree.Remove(streamed);
        var start = h.Game.Calls.Count;
        Assertions.Check(h.Lights.SetWorldOn(streamed, true) is not null, "not found by the fresh walk: refused");
        Assertions.Check(h.Game.Calls.Skip(start).SequenceEqual(["walk"]) && h.Lights.WorldOff.Count == 0, "only the walk, and forgotten");
        Assertions.Check(f.Game.Violations.Count + g.Game.Violations.Count + h.Game.Violations.Count == 0, "nothing but a world light written");
    }

    static void WorldOffExit()
    {
        // GPose has ended: the step runs the exit for a world light turned off alone, and it comes back on.
        var f = new Fixture();
        var lamp = f.Game.WorldOn(WorldValues);
        f.Lights.SetWorldOn(lamp, false);
        f.Game.InGPose = false;
        var start = f.Game.Calls.Count;
        f.Lights.Step();
        Assertions.Check(f.Game.Calls.Skip(start).SequenceEqual(["walk", Shown(lamp, true)]) && !f.Game.Hidden.Contains(lamp), "the step out of GPose turns it back on");
        Assertions.Check(f.Lights.WorldOff.Count == 0 && f.Lights.WorldLights.Count == 0, "forgotten, and the walk dropped");
        start = f.Game.Calls.Count;
        f.Lights.Step();
        Assertions.Check(f.Game.Calls.Count == start, "the next step touches nothing");

        // The exit with an import and a light made: the original, the light turned off, then the copy.
        var g = new Fixture();
        var original = g.Game.WorldOn(WorldValues);
        var other = g.Game.WorldOn(WorldValues with { Position = new Vector3(8, 2, 3) });
        var (copy, _) = g.Lights.Import(original);
        g.Lights.SetWorldOn(other, false);
        start = g.Game.Calls.Count;
        Assertions.Check(g.Lights.Exit() == (0, 2, 1), "both world lights shown, the copy destroyed");
        Assertions.Check(g.Game.Calls.Skip(start).SequenceEqual(["walk", Shown(original, true), "walk", Shown(other, true), $"destroy 0x{copy!.Address:X}"]),
            "the original, the light turned off, then the copy");

        // Shutting down: nothing written. A zone change: forgotten with no call.
        var h = new Fixture();
        var shut = h.Game.WorldOn(WorldValues);
        h.Lights.SetWorldOn(shut, false);
        h.Game.Unloading = true;
        start = h.Game.Calls.Count;
        h.Lights.Exit();
        Assertions.Check(h.Game.Calls.Count == start && h.Lights.WorldOff.Count == 0 && h.Game.Hidden.Contains(shut), "shutting down: left to the game");
        var z = new Fixture();
        var zoned = z.Game.WorldOn(WorldValues);
        z.Lights.SetWorldOn(zoned, false);
        start = z.Game.Calls.Count;
        z.Lights.Forget();
        z.Game.InGPose = false;
        z.Lights.Step();
        Assertions.Check(z.Game.Calls.Count == start && z.Lights.WorldOff.Count == 0, "a zone change: forgotten, no call");
        Assertions.Check(f.Game.Violations.Count + g.Game.Violations.Count + h.Game.Violations.Count + z.Game.Violations.Count == 0, "nothing but a world light written");
    }

    static void ImportTakesOverWorldOff()
    {
        var f = new Fixture();
        var lamp = f.Game.WorldOn(WorldValues);
        f.Lights.SetWorldOn(lamp, false);
        var start = f.Game.Calls.Count;
        var (copy, problem) = f.Lights.Import(lamp);
        Assertions.Check(copy != null && problem == null, "a world light turned off here can be imported");
        Assertions.Check(!f.Game.Calls.Skip(start).Any(call => call.StartsWith("world-visible", StringComparison.Ordinal)), "hidden already: no write");
        Assertions.Check(copy!.Import == new LightImport(lamp, WorldValues.Position, true, 0, WorldValues.LightShape) && f.Lights.WorldOff.Count == 0, "the copy takes it over, as visible when copied");
        start = f.Game.Calls.Count;
        f.Lights.Delete(copy.Id);
        Assertions.Check(f.Game.Calls.Skip(start).SequenceEqual(["walk", Shown(lamp, true), $"destroy 0x{copy.Address:X}"]) && !f.Game.Hidden.Contains(lamp), "deleting the copy turns it back on");
        Assertions.Check(f.Game.Violations.Count == 0, "nothing but a world light written");
    }

    static void WorldOffMany()
    {
        var f = new Fixture();
        var a = f.Game.WorldOn(WorldValues with { Position = new Vector3(1, 2, 4) });
        var b = f.Game.WorldOn(WorldValues with { Position = new Vector3(1, 2, 5) });
        var c = f.Game.WorldOn(WorldValues with { Position = new Vector3(1, 2, 6) });
        var dark = f.Game.WorldOn(WorldValues with { Position = new Vector3(1, 2, 7) }, visible: false);
        var imported = f.Game.WorldOn(WorldValues with { Position = new Vector3(1, 2, 8) });
        f.Lights.Import(imported);

        // The selected: one walk, each hidden once, the zone's dark one and unknown addresses skipped.
        var start = f.Game.Calls.Count;
        Assertions.Check(f.Lights.SetWorldOnMany([a, b, b, dark, 0x7777], false) == (2, null), "two turned off");
        Assertions.Check(f.Game.Calls.Skip(start).SequenceEqual(["walk", Shown(a, false), Shown(b, false)]), "after one walk, nearest first, each once");
        Assertions.Check(f.Lights.WorldOff.Keys.Order().SequenceEqual(new[] { a, b }.Order()) && !f.Game.Touched(dark), "remembered; the zone's dark one untouched");
        Assertions.Check(f.Lights.SetWorldOnMany([a, dark], false) is (0, { } none) && none.Contains("Couldn't turn any of them off", StringComparison.Ordinal), "nothing left to do: a problem");

        // All off: every light the walk finds that is on, not those hidden by a copy.
        start = f.Game.Calls.Count;
        Assertions.Check(f.Lights.SetWorldOnMany(null, false) == (1, null), "all off: only c was left on");
        Assertions.Check(f.Game.Calls.Skip(start).SequenceEqual(["walk", Shown(c, false)]) && !f.Lights.WorldOff.ContainsKey(imported), "the copy's original left to its copy");

        // On: the selected that were turned off here, then all.
        start = f.Game.Calls.Count;
        Assertions.Check(f.Lights.SetWorldOnMany([a, dark, imported], true) == (1, null), "only a was ours to turn on");
        Assertions.Check(f.Game.Calls.Skip(start).SequenceEqual(["walk", Shown(a, true)]), "after one walk");
        start = f.Game.Calls.Count;
        Assertions.Check(f.Lights.SetWorldOnMany(null, true) == (2, null) && f.Lights.WorldOff.Count == 0, "all on: b and c");
        Assertions.Check(f.Game.Calls.Skip(start).Count(call => call == "walk") == 1 && f.Game.Hidden.SetEquals([dark, imported]), "one walk; only the zone's dark one and the imported original stay hidden");
        Assertions.Check(f.Lights.SetWorldOnMany(null, true) is (0, not null), "nothing turned off: a problem");

        f.Game.InGPose = false;
        var walks = f.Game.Walks;
        Assertions.Check(f.Lights.SetWorldOnMany(null, false) == (0, LightList.NotInGPose) && f.Game.Walks == walks, "outside GPose: refused, no walk");
        Assertions.Check(f.Game.Violations.Count == 0, "nothing but a world light written");
    }

    static void WorldRowPicks()
    {
        nint[] order = [0x10, 0x20, 0x30, 0x40];
        var picks = new RowPicks<nint>();
        picks.Click(0x20, false, false, order);
        Assertions.Check(picks.Picked.SequenceEqual([(nint)0x20]), "a click picks one");
        picks.Click(0x40, true, false, order);
        Assertions.Check(picks.Picked.SequenceEqual([(nint)0x20, 0x40]) && picks.Anchor == 0x40, "Ctrl+click adds, and anchors");
        picks.Click(0x20, true, false, order);
        Assertions.Check(picks.Picked.SequenceEqual([(nint)0x40]), "Ctrl+click on a picked row removes it");
        picks.Click(0x10, false, true, order);
        Assertions.Check(picks.Picked.SequenceEqual([(nint)0x10, 0x20]) && picks.Anchor == 0x20, "Shift+click picks only the run from the anchor, the anchor kept");
        picks.Click(0x30, false, false, order);
        picks.Click(0x40, true, true, order);
        Assertions.Check(picks.Picked.SequenceEqual([(nint)0x30, 0x40]), "Ctrl+Shift adds the run");
        Assertions.Check(picks.Prune(row => row != 0x30) == 1 && picks.Picked.SequenceEqual([(nint)0x40]) && picks.Anchor == 0, "a row gone is dropped, and the anchor with it");
        picks.Click(0x20, false, true, order);
        Assertions.Check(picks.Picked.SequenceEqual([(nint)0x20]), "Shift+click with no anchor picks one");
        picks.Clear();
        Assertions.Check(picks.Count == 0, "cleared");
    }
}
