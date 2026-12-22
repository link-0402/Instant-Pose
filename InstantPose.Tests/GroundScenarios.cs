using System.Numerics;
using InstantPose.Camera;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// Feet to ground and Sit on surface (<see cref="GroundSolver"/>) on a real game rig (<see cref="RigFixture"/>) over floors made here: flat, steps,
/// slopes, a ledge, a bench and none, with heels, a lifted foot, locks, and the actor scaled, turned and tilted. Where the soles end up is measured
/// here from the rest pose alone: a point under the ankle that goes with the foot and one under the ball that goes with the toes.
/// </summary>
internal static class GroundScenarios
{
    public static void Run()
    {
        Scenarios.Run(FlatFloor);
        Scenarios.Run(EveryEmoteFrame);
        Scenarios.Run(Steps);
        Scenarios.Run(StepUnderOneFoot);
        Scenarios.Run(Slopes);
        Scenarios.Run(HighHeels);
        Scenarios.Run(LiftedFoot);
        Scenarios.Run(TiptoesAndToes);
        Scenarios.Run(InstepKneel);
        Scenarios.Run(FloorsOverFloors);
        Scenarios.Run(OutOfReach);
        Scenarios.Run(NoFloor);
        Scenarios.Run(PlacedActors);
        Scenarios.Run(Locks);
        Scenarios.Run(DrawnElsewhere);
        Scenarios.Run(DrawnTurnedAndScaled);
        Scenarios.Run(Sitting);
        Scenarios.Run(SittingFromStanding);
        Scenarios.Run(CrossLeggedOnABed);
        Scenarios.Run(OneUndoStep);
    }

    static readonly RigFixture Rig = RigFixture.Miqote;
    static readonly string[] Sides = ["_l", "_r"];
    static readonly MotionTransform[] Rest = MotionMath.ModelSpace(Rig.Skeleton, Rig.Skeleton.Bones.Select(bone => MotionTransform.From(bone.Reference)).ToArray());

    /// <summary>A world of surfaces, each a height and a normal over a spot or nothing there; a ray meets the highest it starts over.</summary>
    sealed class World(params Func<float, float, (float Y, Vector3 Normal)?>[] surfaces) : IFloor
    {
        public FloorHit? Under(Vector3 from, float length) => surfaces.Select(surface => surface(from.X, from.Z))
            .Where(hit => hit is { } h && h.Y <= from.Y && h.Y >= from.Y - length).OrderByDescending(hit => hit!.Value.Y)
            .Select(hit => (FloorHit?)new FloorHit(new Vector3(from.X, hit!.Value.Y, from.Z), hit.Value.Normal)).FirstOrDefault();
    }

    static Func<float, float, (float, Vector3)?> Flat(float y, Func<float, float, bool>? where = null) =>
        (x, z) => where == null || where(x, z) ? (y, Vector3.UnitY) : null;

    /// <summary>The bottom of something, seen by a ray from inside it.</summary>
    static Func<float, float, (float, Vector3)?> Underside(float y, Func<float, float, bool>? where = null) =>
        (x, z) => where == null || where(x, z) ? (y, -Vector3.UnitY) : null;

    /// <summary>A slope through the origin, rising <paramref name="degrees"/> toward <paramref name="uphill"/> (level).</summary>
    static Func<float, float, (float, Vector3)?> Slope(float degrees, Vector3 uphill)
    {
        var rise = MathF.Tan(degrees * MathF.PI / 180);
        return (x, z) => ((x * uphill.X + z * uphill.Z) * rise, Vector3.Normalize(Vector3.UnitY - uphill * rise));
    }

    static MotionTransform[] Idle => MotionMath.ModelSpace(Rig.Skeleton, Rig.Start);

    static Matrix4x4 At(Vector3 position, Quaternion? turn = null, Vector3? scale = null) => PoseGizmo.World(position, turn ?? Quaternion.Identity, scale ?? Vector3.One);

    static Func<int, bool> Lock(params string[] bones) => b => bones.Contains(Rig.Skeleton.Bones[b].Name);

    /// <summary>The spots under one foot's ankle and ball in the world, going with the foot and the toes as the pose has them.</summary>
    static (Vector3 Heel, Vector3 Ball) Sole(MotionTransform[] pose, Matrix4x4 world, string side, float heels = 0)
    {
        Vector3 Spot(string bone)
        {
            var (at, b) = (Rest[Rig.At(bone + side)], Rig.At(bone + side));
            var own = Vector3.Transform(new Vector3(0, -heels - at.Position.Y, 0), Quaternion.Inverse(at.Rotation));
            return Vector3.Transform(pose[b].Position + Vector3.Transform(own * pose[b].Scale, pose[b].Rotation), world);
        }
        return (Spot("j_asi_d"), Spot("j_asi_e"));
    }

    /// <summary>How far each foot's two spots lie from the floor under them, the farthest, in metres.</summary>
    static float[] Off(MotionTransform[] pose, Matrix4x4 world, Func<float, float, float> floor, float heels = 0) => [.. Sides.Select(side =>
    {
        var (heel, ball) = Sole(pose, world, side, heels);
        return MathF.Max(MathF.Abs(heel.Y - floor(heel.X, heel.Z)), MathF.Abs(ball.Y - floor(ball.X, ball.Z)));
    })];

    static string Mm(IEnumerable<float> metres) => string.Join(" / ", metres.Select(m => $"{m * 1000:F2} mm"));

    static float Degrees(Quaternion a, Quaternion b) =>
        2 * MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))), 0, 1)) * 180 / MathF.PI;

    /// <summary>Both knees lie in front of the line from the hip to the ankle, as the hips face, or on it.</summary>
    static bool KneesForward(MotionTransform[] pose) => Sides.All(side =>
    {
        var (hip, knee, ankle) = (pose[Rig.At("j_asi_a" + side)].Position, pose[Rig.At("j_asi_b" + side)].Position, pose[Rig.At("j_asi_d" + side)].Position);
        var line = Vector3.Normalize(ankle - hip);
        var bend = knee - hip - Vector3.Dot(knee - hip, line) * line;
        var facing = Vector3.Transform(Vector3.Transform(Vector3.UnitZ, Quaternion.Inverse(Rest[Rig.At("j_kosi")].Rotation)), pose[Rig.At("j_kosi")].Rotation);
        return Vector3.Dot(bend, facing) > -.005f;
    });

    /// <summary>The upper body leans as before: the hips, back, head and hands turned as they were, moved together.</summary>
    static bool LeanKept(MotionTransform[] before, MotionTransform[] after)
    {
        var move = after[Rig.At("j_kosi")].Position - before[Rig.At("j_kosi")].Position;
        return new[] { "j_kosi", "j_sebo_a", "j_sebo_c", "j_kao", "j_te_l", "j_te_r" }.Select(Rig.At).All(b =>
            Degrees(before[b].Rotation, after[b].Rotation) < .1f && Vector3.Distance(before[b].Position + move, after[b].Position) < 1e-4f);
    }

    static GroundResult Solve(MotionTransform[] pose, Matrix4x4 world, IFloor floor, float heels = 0, Func<int, bool>? locked = null, bool both = false, bool sit = false) =>
        GroundSolver.Solve(Rig.Skeleton, pose, new GroundRequest(world, floor, heels, locked, both, sit));

    /// <summary>The idle with one foot's ankle moved by <paramref name="move"/> (model space), its turn kept.</summary>
    static MotionTransform[] Moved(MotionTransform[] pose, string foot, Vector3 move)
    {
        var (local, model) = (MotionMath.LocalSpace(Rig.Skeleton, pose), (MotionTransform[])pose.Clone());
        var (limb, rest) = PoseIk.Limb(Rig.Skeleton, foot);
        var b = Rig.At(foot);
        PinSolver.Reach(Rig.Skeleton, local, model, limb, pose[b].Position + move, rest);
        PinSolver.HoldTurn(Rig.Skeleton, local, model, b, pose[b].Rotation);
        return model;
    }

    /// <summary>The idle with the hips at <paramref name="height"/> and both feet <paramref name="ahead"/> of where they were, the soles on model Y 0.</summary>
    static MotionTransform[] Lowered(float height, float ahead)
    {
        var pose = Idle;
        var (local, model) = (MotionMath.LocalSpace(Rig.Skeleton, pose), (MotionTransform[])pose.Clone());
        var hips = Rig.At("j_kosi");
        HipSolver.Solve(Rig.Skeleton, local, model, hips, pose[hips].Position with { Y = height }, [], pose);
        foreach (var foot in new[] { "j_asi_d_l", "j_asi_d_r" })
        {
            var (limb, rest) = PoseIk.Limb(Rig.Skeleton, foot);
            var b = Rig.At(foot);
            PinSolver.Reach(Rig.Skeleton, local, model, limb, pose[b].Position + new Vector3(0, 0, ahead), rest);
            PinSolver.HoldTurn(Rig.Skeleton, local, model, b, pose[b].Rotation);
        }
        return model;
    }

    static void FlatFloor()
    {
        foreach (var (name, y) in new[] { ("10 cm over the floor", -.1f), ("7 cm in the floor", .07f), ("1.2 m over it", -1.2f) })
        {
            var (pose, world) = (Idle, At(Vector3.Zero));
            var result = Solve(pose, world, new World(Flat(y)));
            var off = Off(result.Pose!, world, (_, _) => y);
            Assertions.Check(off.Max() < 5e-4f && !result.Refused && result.Feet.All(foot => foot.State == GroundFootState.Placed),
                $"flat, {name}: both feet on it ({Mm(off)}); {result.Message}");
            Assertions.Check(MathF.Abs(result.Hips - y) < .03f && LeanKept(pose, result.Pose!) && KneesForward(result.Pose!),
                $"flat, {name}: the hips go along ({result.Hips * 100:F1} cm), the lean stays, the knees point forward");
            var ankles = Sides.Select(side => result.Pose![Rig.At("j_asi_d" + side)].Position.Y - y - Rest[Rig.At("j_asi_d" + side)].Position.Y).ToArray();
            Assertions.Check(ankles.All(a => MathF.Abs(a) < 5e-4f), $"flat, {name}: the ankles stand at their rest height ({Mm(ankles)})");
            var again = Solve(result.Pose!, world, new World(Flat(y)));
            Assertions.Check(again is { Pose: null, Refused: false }, $"flat, {name}: a second press changes nothing ({again.Message})");
        }
    }

    /// <summary>Every frame of an emote over a floor a little lower: whatever the legs do, the feet that stand are on the floor.</summary>
    static void EveryEmoteFrame()
    {
        var (worst, tipped, lifted, changedOthers, knees) = (0f, 0, 0, 0, 0);
        foreach (var frame in Rig.Idle)
        {
            var (pose, world) = (MotionMath.ModelSpace(Rig.Skeleton, frame), At(new Vector3(0, .05f, 0)));
            var result = Solve(pose, world, new World(Flat(0)));
            var after = result.Pose ?? pose;
            worst = MathF.Max(worst, Off(after, world, (_, _) => 0).Max());
            tipped += Sides.Count(side => Degrees(after[Rig.At("j_asi_d" + side)].Rotation, pose[Rig.At("j_asi_d" + side)].Rotation) > 30);
            lifted += result.Feet.Count(foot => foot.State == GroundFootState.Lifted);
            changedOthers += LeanKept(pose, after) ? 0 : 1;
            knees += KneesForward(after) || !KneesForward(pose) ? 0 : 1;
        }
        Assertions.Check(worst < 1e-3f && lifted == 0 && tipped == 0 && changedOthers == 0 && knees == 0,
            $"{Rig.Idle.Length} emote frames: both feet land within {worst * 1000:F2} mm, {lifted} lifted, {tipped} turned more than 30°, lean and knees kept");
    }

    /// <summary>Stairs with a foot on each of two steps: the hips share the difference as far as the lower leg reaches.</summary>
    static void Steps()
    {
        foreach (var step in new[] { .1f, .2f, .3f })
        {
            var (pose, world) = (Idle, At(Vector3.Zero));
            float Height(float x, float z) => x > 0 ? step : 0;
            var result = Solve(pose, world, new World(Flat(0, (x, _) => x <= 0), Flat(step, (x, _) => x > 0)));
            var off = Off(result.Pose!, world, Height);
            Assertions.Check(off.Max() < 5e-4f && result.Feet.All(foot => foot.State == GroundFootState.Placed) && KneesForward(result.Pose!) && LeanKept(pose, result.Pose!),
                $"steps {step * 100:F0} cm apart: both feet on theirs ({Mm(off)}), hips {result.Hips * 100:F1} cm, knees forward");
            var again = Solve(result.Pose!, world, new World(Flat(0, (x, _) => x <= 0), Flat(step, (x, _) => x > 0)));
            Assertions.Check(again.Feet.All(foot => foot.State == GroundFootState.Placed) && MathF.Abs(again.Hips) < .1f && again.Feet.All(foot => MathF.Abs(foot.After) < 5e-4f),
                $"steps {step * 100:F0} cm apart, pressed again: the foot up on its step isn't taken for a lifted one");
        }
    }

    /// <summary>A step's edge under a foot, between heel and ball: the foot stands level on the higher side, not tipped down over the edge.</summary>
    static void StepUnderOneFoot()
    {
        var (pose, world) = (Idle, At(Vector3.Zero));
        var (heel, ball) = Sole(pose, world, "_l");
        var edge = (heel.Z + ball.Z) / 2;
        var result = Solve(pose, world, new World(Flat(0), Flat(.12f, (x, z) => x > 0 && z > edge)));
        var after = Sole(result.Pose!, world, "_l");
        Assertions.Check(MathF.Abs(after.Heel.Y - .12f) < 1e-3f && MathF.Abs(after.Ball.Y - .12f) < 1e-3f,
            $"a step's edge under the foot: it stands level on the step (heel {after.Heel.Y * 100:F1} cm, ball {after.Ball.Y * 100:F1} cm)");
    }

    static void Slopes()
    {
        foreach (var (name, uphill) in new[] { ("uphill", Vector3.UnitZ), ("downhill", -Vector3.UnitZ), ("across", Vector3.UnitX) })
            foreach (var degrees in new[] { 10f, 25f, 35f })
            {
                var (pose, world) = (Idle, At(Vector3.Zero));
                var rise = MathF.Tan(degrees * MathF.PI / 180);
                var floor = new World(Slope(degrees, uphill));
                var result = Solve(pose, world, floor);
                var off = Off(result.Pose!, world, (x, z) => (x * uphill.X + z * uphill.Z) * rise);
                Assertions.Check(off.Max() < 1e-3f && KneesForward(result.Pose!), $"{degrees:F0}° {name}: both soles lie on the slope ({Mm(off)}), hips {result.Hips * 100:F1} cm");
                var again = Solve(result.Pose!, world, floor);
                var turned = again.Pose == null ? 0 : Sides.Max(side => Degrees(again.Pose[Rig.At("j_asi_d" + side)].Rotation, result.Pose![Rig.At("j_asi_d" + side)].Rotation));
                Assertions.Check(turned < .2f, $"{degrees:F0}° {name}, pressed again: the feet turn no further ({turned:F2}°)");
            }
        var steep = Solve(Idle, At(Vector3.Zero), new World(Slope(50, Vector3.UnitZ)));
        var (heel, ball) = Sole(steep.Pose!, At(Vector3.Zero), "_l");
        var tilt = MathF.Atan2(ball.Y - heel.Y, ball.Z - heel.Z) * 180 / MathF.PI;
        Assertions.Check(tilt is > 30 and < 36.5f && steep.Feet.All(foot => MathF.Abs(foot.After) < 1e-3f), $"50° uphill: the foot turns {tilt:F1}°, no further than 35, and touches the slope");
    }

    static void HighHeels()
    {
        const float heels = .1172f;
        Assertions.Check(GroundSolver.HeelHeight(new Vector3(0, heels, 0)) == heels && GroundSolver.HeelHeight(new Vector3(0, -.5f, .42f)) == 0 &&
                         GroundSolver.HeelHeight(new Vector3(0, .5f, .42f)) == 0 && GroundSolver.HeelHeight(new Vector3(0, 1.5f, 0)) == 0,
            "a draw offset straight up is the shoes', a seat's or a hover isn't");
        // Simple Heels draws the actor up by the heels: standing on the floor already.
        var pose = Idle;
        var stands = Solve(pose, At(new Vector3(0, heels, 0)), new World(Flat(0)), heels);
        Assertions.Check(MathF.Abs(stands.Hips) < .02f, $"high heels, standing: the hips stay ({stands.Hips * 1000:F1} mm)");
        foreach (var scale in new[] { 1f, 1.3f })
        {
            var world = At(new Vector3(0, .4f, 0), scale: new Vector3(scale));
            var result = Solve(pose, world, new World(Flat(0)), heels);
            var off = Off(result.Pose!, world, (_, _) => 0, heels / scale);
            var ankle = Vector3.Transform(result.Pose![Rig.At("j_asi_d_l")].Position, world).Y - Rest[Rig.At("j_asi_d_l")].Position.Y * scale;
            Assertions.Check(off.Max() < 5e-4f && MathF.Abs(ankle - heels) < 5e-4f, $"high heels, scale {scale}: the shoes' soles on the floor ({Mm(off)}), the ankle {ankle * 100:F1} cm higher than barefoot");
        }
    }

    static void LiftedFoot()
    {
        var world = At(new Vector3(0, .1f, 0));
        var floor = new World(Flat(0));
        var up = Moved(Idle, "j_asi_d_r", new Vector3(0, .4f, .1f));
        var result = Solve(up, world, floor);
        var off = Off(result.Pose!, world, (_, _) => 0);
        var (hip, foot) = (Rig.At("j_kosi"), Rig.At("j_asi_d_r"));
        Assertions.Check(off[0] < 5e-4f && result.Feet[1].State == GroundFootState.Lifted &&
                         Vector3.Distance(result.Pose![foot].Position - result.Pose[hip].Position, up[foot].Position - up[hip].Position) < 1e-4f,
            $"one foot lifted 40 cm: the other stands ({Mm(off[..1])}), the lifted leg keeps its pose; {result.Message}");
        var both = Solve(up, world, floor, both: true);
        off = Off(both.Pose!, world, (_, _) => 0);
        Assertions.Check(off.Max() < 5e-4f && KneesForward(both.Pose!), $"with Both feet it comes down too ({Mm(off)})");
        var little = Solve(Moved(Idle, "j_asi_d_r", new Vector3(0, .2f, .05f)), world, floor);
        off = Off(little.Pose!, world, (_, _) => 0);
        Assertions.Check(off.Max() < 5e-4f && MathF.Abs(little.Hips + .1f) < .03f, $"one foot 20 cm up comes down ({Mm(off)}) and the hips go with the standing one ({little.Hips * 100:F1} cm)");
    }

    /// <summary>A foot on its toes keeps its angle, the toes flat on the floor; toes bent up come down.</summary>
    static void TiptoesAndToes()
    {
        var (world, floor) = (At(new Vector3(0, .1f, 0)), new World(Flat(0)));
        MotionTransform[] Tipped(string bone, float degrees)
        {
            var (local, model) = (MotionMath.LocalSpace(Rig.Skeleton, Idle), Idle);
            var b = Rig.At(bone);
            PinSolver.HoldTurn(Rig.Skeleton, local, model, b, Quaternion.CreateFromAxisAngle(Vector3.UnitX, degrees * MathF.PI / 180) * model[b].Rotation);
            return model;
        }
        var tiptoe = Tipped("j_asi_d_l", 50);
        var result = Solve(tiptoe, world, floor);
        var (heel, ball) = Sole(result.Pose!, world, "_l");
        Assertions.Check(Degrees(result.Pose![Rig.At("j_asi_d_l")].Rotation, tiptoe[Rig.At("j_asi_d_l")].Rotation) < .1f && MathF.Abs(ball.Y) < 1e-3f && heel.Y > .05f,
            $"a foot tipped 50° onto its toes keeps its angle: the ball on the floor ({ball.Y * 1000:F2} mm), the heel {heel.Y * 100:F1} cm up");
        result = Solve(Tipped("j_asi_d_l", 20), world, floor);
        Assertions.Check(Off(result.Pose!, world, (_, _) => 0).Max() < 5e-4f, "one tipped 20° is levelled");
        result = Solve(Tipped("j_asi_e_l", -40), world, floor);
        Assertions.Check(Off(result.Pose!, world, (_, _) => 0).Max() < 5e-4f, "toes bent up 40° lie flat");
        var locked = Solve(Tipped("j_asi_e_l", -40), world, floor, locked: Lock("j_asi_e_l"));
        var toe = Rig.At("j_asi_e_l");
        var (was, now) = (MotionMath.LocalSpace(Rig.Skeleton, Tipped("j_asi_e_l", -40))[toe].Rotation, MotionMath.LocalSpace(Rig.Skeleton, locked.Pose!)[toe].Rotation);
        Assertions.Check(Degrees(was, now) < .1f, "locked toes keep their bend");
    }

    static void OutOfReach()
    {
        var world = At(Vector3.Zero);
        // A ledge: one foot on it, 1.5 m of nothing under the other.
        var result = Solve(Idle, world, new World(Flat(0, (x, _) => x > 0), Flat(-1.5f)));
        Assertions.Check(Off(result.Pose!, world, (_, _) => 0)[0] < 5e-4f && result.Feet[1].After > .5f && MathF.Abs(result.Hips) < .05f && result.Message.Contains("still"),
            $"a ledge: the foot on it stands, the hips stay ({result.Hips * 100:F1} cm), the other stretches down; {result.Message}");
        // The hips locked over a floor the legs can't reach.
        result = Solve(Idle, world, new World(Flat(-.4f)), locked: Lock("j_kosi"));
        var hips = Rig.At("j_kosi");
        Assertions.Check(result.Pose![hips] == Idle[hips] && result.Feet.All(foot => foot.After is > .3f and < .41f) && result.Pose.All(b => float.IsFinite(b.Position.LengthSquared())),
            $"hips locked 40 cm up: the legs stretch, the hips stay; {result.Message}");
    }

    static void NoFloor()
    {
        var none = Solve(Idle, At(Vector3.Zero), new World());
        Assertions.Check(none is { Pose: null, Refused: true } && none.Message.Contains("No floor"), $"no floor: nothing changes; {none.Message}");
        var deep = Solve(Idle, At(Vector3.Zero), new World(Flat(-8)));
        Assertions.Check(deep is { Pose: null, Refused: true }, "a floor 8 m down is none");
        var one = Solve(Idle, At(new Vector3(0, .1f, 0)), new World(Flat(0, (x, _) => x > 0)));
        var off = Off(one.Pose!, At(new Vector3(0, .1f, 0)), (_, _) => 0);
        Assertions.Check(off.Max() < 5e-4f, $"no floor under one foot: it takes the other's height ({Mm(off)})");
        var sunk = Solve(Idle, At(new Vector3(0, -1.2f, 0)), new World(Flat(0)));
        Assertions.Check(sunk.Pose != null && MathF.Abs(sunk.Hips - 1.2f) < .03f, $"an actor sunk 1.2 m comes up ({sunk.Hips * 100:F1} cm)");
        Assertions.Check(Solve(Idle, At(Vector3.Zero, scale: new Vector3(1, 0, 1)), new World(Flat(0))).Refused, "a scale of nothing is refused");
    }

    /// <summary>The actor scaled, turned, tilted and stretched, on a flat floor and a slope: the hits are the world's, the solve is the model's.</summary>
    static void PlacedActors()
    {
        var yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 2.1f);
        foreach (var (name, turn, scale) in new[]
                 {
                     ("scaled 0.6", Quaternion.Identity, new Vector3(.6f)),
                     ("scaled 1.8 and turned", yaw, new Vector3(1.8f)),
                     ("tilted 20° forward and turned", yaw * Quaternion.CreateFromAxisAngle(Vector3.UnitX, 20 * MathF.PI / 180), Vector3.One),
                     ("tilted 15° sideways, scaled 1.2", Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 15 * MathF.PI / 180), new Vector3(1.2f)),
                     ("stretched, tilted and turned", yaw * Quaternion.CreateFromAxisAngle(Vector3.UnitX, 12 * MathF.PI / 180), new Vector3(1.2f, .9f, 1.1f)),
                 })
        {
            var world = At(new Vector3(3, 5.1f, -2), turn, scale);
            var pose = Idle;
            var flat = Solve(pose, world, new World(Flat(5)));
            var off = Off(flat.Pose!, world, (_, _) => 5);
            Assertions.Check(off.Max() < 1e-3f && LeanKept(pose, flat.Pose!) && KneesForward(flat.Pose!), $"{name}, flat: both feet on the floor ({Mm(off)}), hips {flat.Hips * 100:F1} cm");
            var hips = Rig.At("j_kosi");
            var moved = Vector3.Transform(flat.Pose![hips].Position, world) - Vector3.Transform(pose[hips].Position, world);
            Assertions.Check(MathF.Abs(moved.X) + MathF.Abs(moved.Z) < 1e-3f && MathF.Abs(moved.Y - flat.Hips) < 1e-3f, $"{name}: the hips move straight up or down in the world");
            var rise = MathF.Tan(15 * MathF.PI / 180);
            var slope = Solve(pose, world, new World((_, z) => (5 + (z + 2) * rise, Vector3.Normalize(new Vector3(0, 1, -rise)))));
            off = Off(slope.Pose!, world, (_, z) => 5 + (z + 2) * rise);
            Assertions.Check(off.Max() < 1.5e-3f, $"{name}, 15° slope: both feet on it ({Mm(off)})");
        }
    }

    static void Locks()
    {
        var (pose, world, floor) = (Idle, At(new Vector3(0, .1f, 0)), new World(Flat(0)));
        var leg = Solve(pose, world, floor, locked: Lock("j_asi_b_l"));
        var (before, after) = (MotionMath.LocalSpace(Rig.Skeleton, pose), MotionMath.LocalSpace(Rig.Skeleton, leg.Pose!));
        var kept = new[] { "j_asi_a_l", "j_asi_b_l", "j_asi_c_l", "j_asi_d_l", "j_asi_e_l" }.Max(bone => Degrees(before[Rig.At(bone)].Rotation, after[Rig.At(bone)].Rotation));
        Assertions.Check(kept < .1f && leg.Feet[0].State == GroundFootState.Locked && leg.Feet.All(foot => MathF.Abs(foot.After) < 1e-3f),
            $"a locked knee keeps the whole leg's pose and the hips bring its foot down; {leg.Message}");
        var hips = Solve(pose, At(new Vector3(0, -.1f, 0)), floor, locked: Lock("j_sebo_a"));
        Assertions.Check(hips.Hips == 0 && hips.Pose![Rig.At("j_kosi")] == pose[Rig.At("j_kosi")] && hips.Feet.All(foot => MathF.Abs(foot.After) < 1e-3f), "a locked back keeps the hips where they are; the legs bend alone");
        Assertions.Check(Solve(pose, world, floor, locked: _ => true).Refused, "everything locked is refused");
        Assertions.Check(Solve(pose, world, floor, locked: Lock("j_kosi"), sit: true).Refused, "sitting with the hips locked is refused");
        var other = Rig.At("j_kao");
        Assertions.Check(hips.Pose![other] == pose[other], "the bones the solve doesn't touch stay bit for bit");
    }

    /// <summary>Customize+ draws the ankles off where the writer put them: the drawn soles are what lands.</summary>
    static void DrawnElsewhere()
    {
        var (pose, world) = (Idle, At(new Vector3(0, .1f, 0)));
        var drawn = pose.Select(bone => bone with { Position = bone.Position - new Vector3(0, .03f, 0) }).ToArray();
        var result = GroundSolver.Solve(Rig.Skeleton, pose, new GroundRequest(world, new World(Flat(0)), Drawn: drawn, Written: pose));
        var shown = result.Pose!.Select(bone => bone with { Position = bone.Position - new Vector3(0, .03f, 0) }).ToArray();
        var off = Off(shown, world, (_, _) => 0);
        Assertions.Check(off.Max() < 5e-4f, $"a body drawn 3 cm lower than written: the drawn feet land ({Mm(off)})");
    }

    /// <summary>
    /// Customize+ turning a foot and its toes and scaling the foot, the turn carried down to the toes or not: what it draws from the solved pose
    /// stands flat, where the written feet alone would stand askew. A foot turned without its toes is bent at the ball as drawn, so there the foot
    /// and the toes are each level and the lower one touches. Toes that go along with it and bend anew come within a degree of level.
    /// </summary>
    static void DrawnTurnedAndScaled()
    {
        var turn = Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(1, .3f, .5f)), 14 * MathF.PI / 180);
        var toeTurn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 8 * MathF.PI / 180);
        foreach (var (name, foot, toes, scale, carried) in new[]
                 {
                     ("the foot turned 14°, its toes left", turn, Quaternion.Identity, 1f, false),
                     ("the foot turned 14°, its toes along", turn, Quaternion.Identity, 1f, true),
                     ("the foot and the toes turned", turn, toeTurn, 1f, false),
                     ("the foot scaled 1.4", Quaternion.Identity, Quaternion.Identity, 1.4f, false),
                     ("the foot scaled 0.7 and turned, its toes along", turn, Quaternion.Identity, .7f, true),
                 })
        {
            // The scaled toes stand in for a profile that scales the foot and what hangs under it.
            MotionTransform[] Drawn(MotionTransform[] written)
            {
                var drawn = (MotionTransform[])written.Clone();
                foreach (var side in Sides)
                {
                    var (a, t) = (Rig.At("j_asi_d" + side), Rig.At("j_asi_e" + side));
                    drawn[a] = written[a] with { Rotation = Quaternion.Normalize(written[a].Rotation * foot), Scale = new Vector3(scale) };
                    var more = carried ? drawn[a].Rotation * Quaternion.Inverse(written[a].Rotation) : Quaternion.Identity;
                    drawn[t] = new MotionTransform(written[a].Position + Vector3.Transform(written[t].Position - written[a].Position, more) * scale,
                        Quaternion.Normalize(more * written[t].Rotation * toes), new Vector3(scale));
                }
                return drawn;
            }
            var (pose, world) = (Idle, At(new Vector3(0, .1f, 0)));
            var result = GroundSolver.Solve(Rig.Skeleton, pose, new GroundRequest(world, new World(Flat(0)), Drawn: Drawn(pose), Written: pose));
            var shown = Drawn(result.Pose!);
            var (off, before) = (Off(shown, world, (_, _) => 0), Off(result.Pose!, world, (_, _) => 0));
            var tilt = Sides.Max(side => new[] { "j_asi_d", "j_asi_e" }.Max(bone =>
            {
                var b = Rig.At(bone + side);
                var up = Vector3.Transform(Vector3.Transform(Vector3.UnitY, Quaternion.Inverse(Rest[b].Rotation)), shown[b].Rotation);
                return MathF.Acos(Math.Clamp(up.Y, -1, 1)) * 180 / MathF.PI;
            }));
            var low = Sides.Select(side => { var (heel, ball) = Sole(shown, world, side); return MathF.Min(heel.Y, ball.Y); }).ToArray();
            var bent = foot != Quaternion.Identity && !carried;
            Assertions.Check(tilt < 1 && low.All(l => MathF.Abs(l) < 5e-4f) && (bent || off.Max() < 5e-4f),
                $"{name}: the drawn foot and toes are level ({tilt:F2}°), the lower on the floor ({Mm(low)}), both within {Mm(off)} (as written {Mm(before)})");
        }
    }

    /// <summary>A kneel with the soles up and the insteps on the ground: the ankle and the toe joint come to lie just over it, neither in it.</summary>
    static void InstepKneel()
    {
        foreach (var (name, scale) in new[] { ("", 1f), (", scale 1.3", 1.3f) })
            foreach (var y in new[] { .15f, -.1f })
            {
                var pose = Lowered(.5f, -.3f);
                var local = MotionMath.LocalSpace(Rig.Skeleton, pose);
                foreach (var side in Sides)
                    PinSolver.HoldTurn(Rig.Skeleton, local, pose, Rig.At("j_asi_d" + side), Quaternion.CreateFromAxisAngle(Vector3.UnitX, 165 * MathF.PI / 180) * Rest[Rig.At("j_asi_d" + side)].Rotation);
                var world = At(new Vector3(0, y, 0), scale: new Vector3(scale));
                var result = Solve(pose, world, new World(Flat(0)));
                var low = Sides.Select(side => MathF.Min(Vector3.Transform(result.Pose![Rig.At("j_asi_d" + side)].Position, world).Y,
                    Vector3.Transform(result.Pose[Rig.At("j_asi_e" + side)].Position, world).Y)).ToArray();
                var turned = Sides.Max(side => Degrees(pose[Rig.At("j_asi_d" + side)].Rotation, result.Pose![Rig.At("j_asi_d" + side)].Rotation));
                Assertions.Check(low.All(l => MathF.Abs(l - .03f * scale) < 1e-3f) && turned < .1f,
                    $"kneeling on the insteps, {y * 100:F0} cm up{name}: the lower of ankle and toe joint {Mm(low)} over the ground, the feet's turn kept");
                Assertions.Check(Solve(result.Pose!, world, new World(Flat(0))).Pose == null, $"kneeling on the insteps, {y * 100:F0} cm up{name}, pressed again: nothing changes");
            }
    }

    /// <summary>More than one surface over or under the feet: the nearest one with room for a foot is theirs.</summary>
    static void FloorsOverFloors()
    {
        // Feet under a bench, a table over both, their undersides seen from inside.
        bool Over(float x, float z) => z > -.3f;
        var bench = new World(Flat(0), Flat(.45f, Over), Underside(.4f, Over), Flat(.75f), Underside(.7f));
        foreach (var y in new[] { .1f, -.06f })
        {
            var world = At(new Vector3(0, y, 0));
            var off = Off(Solve(Idle, world, bench).Pose!, world, (_, _) => 0);
            Assertions.Check(off.Max() < 5e-4f, $"feet under a bench, {y * 100:F0} cm off the floor: they stay on the floor ({Mm(off)})");
        }
        // A floor 30 cm thick over another storey.
        var storeys = new World(Flat(0), Underside(-.3f), Flat(-3));
        foreach (var y in new[] { .4f, .1f, -.1f, -.8f })
        {
            var world = At(new Vector3(0, y, 0));
            var off = Off(Solve(Idle, world, storeys).Pose!, world, (_, _) => 0);
            Assertions.Check(off.Max() < 5e-4f, $"a storey 3 m below, {y * 100:F0} cm off the floor: the feet stand on this one ({Mm(off)})");
        }
        // A stair the ground goes on under: a foot sunk in it comes up, both feet level.
        foreach (var (step, sunk) in new[] { (.15f, .15f), (.2f, .2f), (.3f, .14f) })
        {
            var world = At(new Vector3(0, step - sunk, 0));
            var off = Off(Solve(Idle, world, new World(Flat(0), Flat(step))).Pose!, world, (_, _) => step);
            Assertions.Check(off.Max() < 5e-4f, $"feet sunk {sunk * 100:F0} cm in a {step * 100:F0} cm step over the ground: they come up ({Mm(off)})");
        }
        // Two layers a hair apart, as a rug has.
        var rug = Off(Solve(Idle, At(Vector3.Zero), new World(Flat(0), Flat(.015f))).Pose!, At(Vector3.Zero), (_, _) => .015f);
        Assertions.Check(rug.Max() < 5e-4f, $"a rug 1.5 cm over the floor: the feet stand on the rug ({Mm(rug)})");
    }

    /// <summary>How high the flesh under the hip joints lies in the world, for an actor scaled evenly: a share of the thigh under the lower joint.</summary>
    static float Seated(MotionTransform[] pose, Matrix4x4 world) => Sides.Min(side => Vector3.Transform(pose[Rig.At("j_asi_a" + side)].Position, world).Y) -
                                                                    .356139f * .22f * Vector3.TransformNormal(Vector3.UnitY, world).Length();

    /// <summary>Sit on surface from the standing idle: the hips on the seat, the feet on whatever is under them, and Feet to ground then has nothing to do.</summary>
    static void SittingFromStanding()
    {
        bool Bench(float x, float z) => MathF.Abs(x) < .5f && z is > -.4f and < .1f;
        bool Step(float x, float z) => z < .15f;
        foreach (var (name, scale, y, seat, floor) in new[]
                 {
                     ("flat ground", 1f, 0f, 0f, new World(Flat(0))),
                     ("flat ground over another storey", 1f, 0f, 0f, new World(Flat(0), Underside(-.3f), Flat(-3))),
                     ("a deck 50 cm over the ground", 1f, 0f, 0f, new World(Flat(0), Underside(-.1f), Flat(-.5f))),
                     ("a deck 1 m over the ground", 1f, 0f, 0f, new World(Flat(0), Underside(-.1f), Flat(-1))),
                     ("a deck 1.5 m over the ground", 1f, 0f, 0f, new World(Flat(0), Underside(-.1f), Flat(-1.5f))),
                     ("a 30 cm plinth, the ground going on inside it", 1f, 0f, 0f, new World(Flat(0), Flat(-.3f))),
                     ("a 60 cm plinth, the ground going on inside it", 1f, 0f, 0f, new World(Flat(0), Flat(-.6f))),
                     ("a 20 cm step, standing on it", 1f, .2f, .2f, new World(Flat(0), Flat(.2f, Step))),
                     ("a 20 cm step, standing in it", 1f, 0f, .2f, new World(Flat(0), Flat(.2f, Step))),
                     ("a 45 cm bench", 1f, 0f, .45f, new World(Flat(0), Flat(.45f, Bench), Underside(.4f, Bench))),
                     ("a 45 cm bench, scale 1.3", 1.3f, 0f, .45f, new World(Flat(0), Flat(.45f, Bench), Underside(.4f, Bench))),
                 })
        {
            var world = At(new Vector3(0, y, 0), scale: new Vector3(scale));
            var result = Solve(Idle, world, floor, sit: true);
            var pose = result.Pose!;
            var off = Off(pose, world, (x, z) => name.Contains("step") && Step(x, z) ? .2f : 0);
            var gap = Seated(pose, world) - seat;
            var ahead = Vector3.Transform(pose[Rig.At("j_asi_d_l")].Position, world).Z - Vector3.Transform(pose[Rig.At("j_asi_a_l")].Position, world).Z;
            var knee = Sides.Min(side => pose[Rig.At("j_asi_b" + side)].Position.Y - MathF.Max(pose[Rig.At("j_asi_a" + side)].Position.Y, pose[Rig.At("j_asi_d" + side)].Position.Y));
            Assertions.Check(MathF.Abs(gap) < 1e-3f && off.Max() < 1e-3f && LeanKept(Idle, pose),
                $"standing, then Sit on {name}: the thighs on it ({gap * 1000:F2} mm), the feet on theirs ({Mm(off)}), {ahead * 100:F0} cm ahead of the hips, the knees {knee * 100:F0} cm over both; {result.Message}");
            var feet = Solve(pose, world, floor);
            Assertions.Check(feet is { Pose: null, Refused: false }, $"Sit on {name}, then Feet to ground: nothing changes ({feet.Message}, hips {feet.Hips * 100:F1} cm)");
        }
    }

    /// <summary>A cross-legged pose on a bed 50 cm high, its feet rolled onto their sides: they rest on the bed, not on the floor under it.</summary>
    static void CrossLeggedOnABed()
    {
        var pose = Lowered(.3f, 0);
        var local = MotionMath.LocalSpace(Rig.Skeleton, pose);
        foreach (var (side, sign) in new[] { ("_l", 1), ("_r", -1) })
        {
            var (limb, rest) = PoseIk.Limb(Rig.Skeleton, "j_asi_d" + side);
            var ankle = Rig.At("j_asi_d" + side);
            PinSolver.Reach(Rig.Skeleton, local, pose, limb, new Vector3(-.1f * sign, .12f, .28f + .04f * sign), rest, bend: 50 * sign);
            PinSolver.HoldTurn(Rig.Skeleton, local, pose, ankle, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 60 * sign * MathF.PI / 180) * Rest[ankle].Rotation);
        }
        var floor = new World(Flat(0), Flat(.5f, (x, z) => MathF.Abs(x) < 1 && MathF.Abs(z) < 1), Underside(.2f, (x, z) => MathF.Abs(x) < 1 && MathF.Abs(z) < 1));
        foreach (var y in new[] { .5f, .4f, .2f })
        {
            var world = At(new Vector3(0, y, 0));
            var result = Solve(pose, world, floor, sit: true);
            var low = Sides.Select(side => { var (heel, ball) = Sole(result.Pose!, world, side); return MathF.Min(heel.Y, ball.Y) - .5f; }).ToArray();
            var gap = Seated(result.Pose!, world) - .5f;
            Assertions.Check(MathF.Abs(gap) < 1e-3f && low.All(l => l is > -1e-3f and < .02f) && result.Feet.All(foot => foot.State == GroundFootState.Placed),
                $"cross-legged, the actor {y * 100:F0} cm up, Sit on a 50 cm bed: the thighs on it ({gap * 1000:F2} mm), the soles' lower spot {Mm(low)} over it; {result.Message}");
            var feet = Solve(result.Pose!, world, floor);
            Assertions.Check(feet is { Pose: null, Refused: false }, $"cross-legged on the bed, the actor {y * 100:F0} cm up, then Feet to ground: nothing changes ({feet.Message})");
        }
    }
    static void Sitting()
    {
        // A bench 45 cm high ending 10 cm in front of the hips.
        bool Bench(float x, float z) => MathF.Abs(x) < .5f && z is > -.4f and < .1f;
        var world = At(new Vector3(0, .08f, 0));
        var floor = new World(Flat(0), Flat(.45f, Bench));

        var sat = Lowered(.75f, .42f);
        var result = Solve(sat, world, floor, sit: true);
        var off = Off(result.Pose!, world, (_, _) => 0);
        Assertions.Check(MathF.Abs(Seated(result.Pose!, world) - .45f) < 1e-3f && off.Max() < 1e-3f && LeanKept(sat, result.Pose!) && KneesForward(result.Pose!),
            $"on a bench from a seated pose: the thighs on it, the feet on the floor ({Mm(off)}), hips {result.Hips * 100:F1} cm; {result.Message}");
        result = Solve(Idle, world, floor, sit: true);
        Assertions.Check(MathF.Abs(Seated(result.Pose!, world) - .45f) < 1e-3f && result.Feet.All(foot => foot.State != GroundFootState.Placed || foot.After > -.01f),
            $"from standing: the hips come down onto it and no foot goes through the floor; {result.Message}");
        // A wall 2 m high: the feet hang as posed.
        result = Solve(sat, At(new Vector3(0, 2, 0)), new World(Flat(0), Flat(2.1f, Bench)), sit: true);
        var (hip, foot) = (Rig.At("j_kosi"), Rig.At("j_asi_d_l"));
        Assertions.Check(result.Feet.All(f => f.State == GroundFootState.Hanging) &&
                         Vector3.Distance(result.Pose![foot].Position - result.Pose[hip].Position, sat[foot].Position - sat[hip].Position) < 1e-4f,
            $"on a high wall: the legs hang as posed; {result.Message}");
        var none = Solve(sat, world, new World(), sit: true);
        Assertions.Check(none is { Pose: null, Refused: true }, $"nothing to sit on: nothing changes; {none.Message}");
    }

    /// <summary>Through the gestures as the button sends it: on the captured pose with earlier edits, one undo step, the edits back bit for bit.</summary>
    static void OneUndoStep()
    {
        var skeleton = Rig.Skeleton;
        var partial = PartialSkeleton.Build(0, new PartialIdentity(1, 0x100, skeleton.Bones.Length), "body.sklb", [.. skeleton.Bones.Select(bone => bone.Name)],
            [.. skeleton.Bones.Select(bone => bone.Parent)], -1, -1, [.. skeleton.Bones.Select(bone => MotionTransform.From(bone.Reference))]);
        var (store, history, captures) = (new EditStore(), new PoseHistory(), new PoseCaptures());
        var gestures = new PoseGestures(store, history, captures);
        var (key, world, floor) = (PoseFixture.Key, At(new Vector3(0, .1f, 0)), new World(Flat(0)));
        store.Set(new BoneKey(key.ObjectIndex, key.Slot, key.Partial, "j_kosi"), new BoneOffset(new Vector3(0, -.05f, 0), Quaternion.Identity, Vector3.Zero));
        var before = store.Snapshot;
        captures.Watch(key);
        PoseFixture.Frame(captures, store, partial, Idle);
        GroundResult? result = null;
        var sent = gestures.Begin(key) && gestures.Update(pose => (result = Solve(pose, world, floor)).Pose) && gestures.End();
        var shown = PoseFixture.Frame(captures, store, partial, Idle).Final;
        var off = Off(shown, world, (_, _) => 0);
        Assertions.Check(sent && history.UndoCount(key.ObjectIndex) == 1 && off.Max() < 1e-3f, $"sent as a gesture over earlier edits: the written pose stands ({Mm(off)}), one undo step");
        Assertions.Check(gestures.Undo(key.ObjectIndex) && EditStore.SameActor(before, store.Snapshot, key.ObjectIndex), "undo gives the edits back");
    }
}
