using System.Diagnostics;
using System.Numerics;
using InstantPose.Posing;
using InstantPose.Posing.Contact;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// A2: the whole arm against the body's mesh surface (<see cref="PosedSurface"/>) and the "hand inside body" hint (<see cref="HandInside"/>), on
/// hand contact's synthetic body (<see cref="HandContactScenarios.Build"/>) with a capsule torso whose vertices ride the hips and the three back
/// bones by height, a head on the head bone and a partner. The surface following a lean of the chest, the static part, a point deep inside, another
/// actor's triangles, the same depths as the static surface where the pose hasn't moved; the solve keeping a cross-body arm out of the mesh and a
/// reachable aim leaving the back still; the hint's thresholds, its edited-bones rule, the partner's name, Fix all leaving it out and a stale
/// result dropped; and the solve's time against the whole-arm budget on a dense torso.
/// </summary>
internal static class ArmSurfaceScenarios
{
    public static void Run()
    {
        Scenarios.Run(PartsRideTheirBones);
        Scenarios.Run(SurfaceFollowsALean);
        Scenarios.Run(UnmovedPoseReadsAsTheStaticSurface);
        Scenarios.Run(CrossBodyArmStaysOutOfTheMesh);
        Scenarios.Run(ReachableAimLeavesTheBackStill);
        Scenarios.Run(TheArmKeepsItsWayRound);
        Scenarios.Run(InsideHintThresholds);
        Scenarios.Run(InsideHintNeedsAnEditedHand);
        Scenarios.Run(InsideHintNamesThePartner);
        Scenarios.Run(FixAllLeavesInsideHints);
        Scenarios.Run(InsideHintsKeptAndStaleDropped);
        Scenarios.Run(ScheduleWaitsOutAPreview);
        Scenarios.Run(ScheduleWaitsOutPlayback);
        Scenarios.Run(ScheduleRerunsWhatItDropped);
        Scenarios.Run(ScheduleIgnoresOtherActorsEdits);
        Scenarios.Run(ScheduleSeesAnActorMove);
        Scenarios.Run(HairIsLeftOut);
        Scenarios.Run(ScaledTurnedFarWorld);
        Scenarios.Run(SolveTimeOnADenseTorso);
    }

    const int Own = 200, Partner = 201;

    /// <summary>The bone a torso vertex at <paramref name="at"/> rides by its height, as the rig's back bones stand (a 1.05, b 1.2, c 1.35).</summary>
    static string TorsoBone(Vector3 at) => at.Y < 1.05f ? "j_kosi" : at.Y < 1.2f ? "j_sebo_a" : at.Y < 1.35f ? "j_sebo_b" : "j_sebo_c";

    static readonly Vector3 HeadAt = new(0, 1.66f, 0.02f);
    static readonly Vector3 PartnerAt = new(0.6f, 1.3f, 0.6f);

    /// <summary>Meshes as one surface, each on its actor (index 0 the posed one, object 200; 1 the partner, 201), each vertex's bone named by a rule.</summary>
    static BodySurface Surface(params (HandContactScenarios.Mesh Mesh, int Actor, Func<Vector3, string> Bone)[] shells) =>
        Surface(Matrix4x4.Identity, [.. shells.Select(shell => (shell.Mesh, shell.Actor, shell.Bone, false))]);

    /// <summary>The same, the meshes (model space) put in the world by <paramref name="world"/>, the shells flagged as hair as asked.</summary>
    static BodySurface Surface(Matrix4x4 world, (HandContactScenarios.Mesh Mesh, int Actor, Func<Vector3, string> Bone, bool Hair)[] shells)
    {
        var (positions, normals, triangles, actors, bones) = (new List<Vector3>(), new List<Vector3>(), new List<int>(), new List<int>(), new List<int>());
        var (names, hair) = (new List<string>(), new List<bool>());
        foreach (var (mesh, actor, bone, isHair) in shells)
        {
            var offset = positions.Count;
            positions.AddRange(mesh.Positions.Select(at => Vector3.Transform(at, world)));
            normals.AddRange(mesh.Normals.Select(normal => Vector3.Normalize(Vector3.TransformNormal(normal, world))));
            triangles.AddRange(mesh.Triangles.Select(corner => corner + offset));
            actors.AddRange(Enumerable.Repeat(actor, mesh.Triangles.Length / 3));
            hair.AddRange(Enumerable.Repeat(isHair, mesh.Triangles.Length / 3));
            foreach (var at in mesh.Positions)
            {
                var name = bone(at);
                var index = names.IndexOf(name);
                if (index < 0)
                    names.Add(name);
                bones.Add(index < 0 ? names.Count - 1 : index);
            }
        }
        return new BodySurface([.. positions], [.. normals], [.. triangles], [.. actors], [.. hair], [.. bones], [.. names], [Own, Partner]);
    }

    /// <summary>The torso on the back bones, the head on the head bone, and a partner's ball (on a bone named as the posed actor's chest).</summary>
    static BodySurface Body(HandContactScenarios.Mesh? torso = null) => Surface((torso ?? HandContactScenarios.Torso, 0, TorsoBone),
        (HandContactScenarios.Sphere(HeadAt, 0.1f), 0, _ => "j_kao"), (HandContactScenarios.Sphere(PartnerAt, 0.15f), 1, _ => "j_sebo_c"));

    /// <summary>The deepest any part reads a ball at <paramref name="point"/>.</summary>
    static float Deepest(IArmObstacle body, Vector3 point, float radius, MotionTransform[] model) =>
        Enumerable.Range(0, body.Parts).Max(part => body.Depth(part, point, radius, model));

    /// <summary><paramref name="pose"/> with <paramref name="bone"/> (and the bones below) turned <paramref name="degrees"/> about the model's <paramref name="axis"/>.</summary>
    static MotionTransform[] Bent(SkeletonDescription skeleton, MotionTransform[] pose, int bone, Vector3 axis, float degrees)
    {
        var local = MotionMath.LocalSpace(skeleton, pose);
        var model = (MotionTransform[])pose.Clone();
        var parent = Quaternion.Normalize(pose[skeleton.Bones[bone].Parent].Rotation);
        var turn = Quaternion.CreateFromAxisAngle(axis, degrees * MathF.PI / 180);
        local[bone] = local[bone] with { Rotation = Quaternion.Normalize(Quaternion.Inverse(parent) * turn * parent * local[bone].Rotation) };
        PinSolver.Refresh(skeleton, local, model, bone);
        return model;
    }

    /// <summary>Where a point on the bone in <paramref name="from"/> lies with the bone as in <paramref name="to"/>.</summary>
    static Vector3 Carried(Vector3 point, MotionTransform from, MotionTransform to) =>
        to.Position + Vector3.Transform(point - from.Position, Quaternion.Normalize(to.Rotation * Quaternion.Inverse(from.Rotation)));

    static PosedSurface Posed(HandContactScenarios.Rig rig, BodySurface body, bool holdHead = true, Func<string, int>? boneOf = null, bool triangles = false) =>
        new(new ContactSurface(body, Matrix4x4.Identity), rig.Skeleton, rig.Pose, ArmReachSolver.Chain(rig.Skeleton, "j_te_l")!.Touched(holdHead), Own, boneOf, triangles);

    // ---- The surface ----

    static void PartsRideTheirBones()
    {
        var rig = HandContactScenarios.Build();
        var posed = Posed(rig, Body());
        var rides = Enumerable.Range(1, posed.Parts - 1).Select(part => rig.Skeleton.Bones[posed.Ride(part)].Name).Order().ToArray();
        Assertions.Check(posed.Ride(0) == -1 && rides.SequenceEqual(new[] { "j_kao", "j_sebo_a", "j_sebo_b", "j_sebo_c" }.Order()),
            $"the static part, then one part per back bone and the head ({string.Join(", ", rides)})");
        var headless = Posed(rig, Body(), holdHead: false);
        Assertions.Check(Enumerable.Range(1, headless.Parts - 1).All(part => rig.Skeleton.Bones[headless.Ride(part)].Name != "j_kao") && headless.Parts == 4,
            "without Hold head the head rides the chest");
        // A face's bone counts as the body bone its partial hangs from.
        var face = Surface((HandContactScenarios.Torso, 0, TorsoBone), (HandContactScenarios.Sphere(HeadAt, 0.1f), 0, _ => "j_f_face"));
        var unknown = Posed(rig, face);
        var resolved = Posed(rig, face, boneOf: name => name == "j_f_face" ? rig.At("j_kao") : rig.At(name));
        Assertions.Check(unknown.Parts == 4 && resolved.Parts == 5, $"a face bone rides the head through the bone its partial hangs from ({unknown.Parts} parts unresolved, {resolved.Parts} resolved)");
    }

    static void SurfaceFollowsALean()
    {
        var rig = HandContactScenarios.Build();
        var posed = Posed(rig, Body());
        var chest = rig.At("j_sebo_c");
        var leaned = Bent(rig.Skeleton, rig.Pose, rig.At("j_sebo_b"), Vector3.UnitX, 12);
        const float radius = 0.03f;
        // 1 cm inside the chest's front, 30° up its top, well away from the seam with the bone below.
        var onChest = new Vector3(0, 1.38f + 0.12f * 0.5f, 0.12f * 0.8660254f);
        var carried = Carried(onChest, rig.Pose[chest], leaned[chest]);
        var (before, after, left) = (Deepest(posed, onChest, radius, rig.Pose), Deepest(posed, carried, radius, leaned), Deepest(posed, onChest, radius, leaned));
        Console.WriteLine($"  chest point: {before * 100:F2} cm at the start, {after * 100:F2} cm carried with the lean, {left * 100:F2} cm left where it was ({Vector3.Distance(onChest, carried) * 100:F1} cm moved)");
        Assertions.Check(MathF.Abs(before - (radius + 0.01f)) < 0.003f, $"a ball 1 cm inside the chest sinks its radius and 1 cm ({before * 100:F2} cm)");
        Assertions.Check(MathF.Abs(after - before) < 1e-4f, $"carried with the lean, it sinks as deep: the chest's surface leans too ({after * 100:F3} against {before * 100:F3} cm)");
        Assertions.Check(MathF.Abs(left - before) > 0.005f, $"left where it was, its depth changes ({left * 100:F2} cm)");
        // The hips ride no bone the solve turns, and the partner is another actor's (on a bone named as the posed actor's chest): neither moves.
        foreach (var (point, what) in new[] { (new Vector3(0, 1.0f, 0.12f), "the hips"), (PartnerAt + new Vector3(0, 0, -0.14f), "the partner") })
        {
            var (still, now) = (Deepest(posed, point, radius, rig.Pose), Deepest(posed, point, radius, leaned));
            Assertions.Check(still > radius && still == now, $"{what} stays put under the lean ({still * 100:F2} cm, {now * 100:F2} cm)");
        }
        // The torso's middle lies farther than any query reaches from every surface: inside all the same, before and after the lean.
        var middle = new Vector3(0, 1.2f, 0);
        Assertions.Check(Deepest(posed, middle, radius, rig.Pose) > radius && Deepest(posed, Carried(middle, rig.Pose[chest], leaned[chest]), radius, leaned) > radius,
            "a point deep in the torso reads inside");
        Assertions.Check(Deepest(posed, new Vector3(0, 1.2f, 0.5f), radius, leaned) <= 0, "a point well in front reads outside");
    }

    static void UnmovedPoseReadsAsTheStaticSurface()
    {
        var rig = HandContactScenarios.Build();
        var body = Body();
        var flat = new ContactSurface(body, Matrix4x4.Identity);
        // The triangles searched read as the static surface to the last bit; the stand-in within its few millimetres.
        foreach (var (triangles, tolerance, what) in new[] { (true, 1e-4f, "triangles"), (false, 0.005f, "stand-in") })
        {
            var posed = Posed(rig, body, triangles: triangles);
            var random = new Random(11);
            var (touching, inside, deep, outside, worst, total) = (0, 0, 0, 0, 0f, 0f);
            const float radius = 0.03f;
            for (var i = 0; i < 600; i++)
            {
                var point = new Vector3(-0.25f + 0.5f * random.NextSingle(), 0.8f + 1f * random.NextSingle(), -0.25f + 0.5f * random.NextSingle());
                var (mine, theirs, truth) = (Deepest(posed, point, radius, rig.Pose), flat.Depth(0, point, radius, rig.Pose), Truth(point));
                if (theirs > radius && theirs < 2 * radius + PosedSurface.Margin - 1e-4f)
                {
                    // Under the surface a part's edge near a seam can read deeper than the closest spot: never shallower.
                    inside++;
                    Assertions.Require(mine >= theirs - tolerance, $"{what}: inside at {point}: {mine:F4} against {theirs:F4}");
                }
                else if (theirs > -PosedSurface.Margin + 1e-4f && theirs <= radius)
                {
                    touching++;
                    worst = MathF.Max(worst, MathF.Abs(mine - theirs));
                    total += MathF.Abs(mine - theirs);
                }
                // Past the searches' reach the shapes themselves tell (the mesh lies within them, a few millimetres at most).
                else if (truth < -(radius + PosedSurface.Margin) - 0.01f)
                {
                    deep++;
                    Assertions.Require(mine > radius, $"{what}: deep inside at {point}: {mine:F4}");
                }
                else if (truth > radius + PosedSurface.Margin + 0.002f)
                {
                    outside++;
                    Assertions.Require(mine <= 0, $"{what}: outside at {point}: {mine:F4}");
                }
            }
            Console.WriteLine($"  unmoved pose, {what}: {touching} touching ({total / Math.Max(1, touching) * 1000:F3} mm mean, {worst * 1000:F3} mm worst off the triangles), " +
                              $"{inside} sunk in, {deep} deep inside, {outside} outside");
            Assertions.Check(touching > 30 && worst < tolerance, $"{what}: where a ball touches the body, the depth is the triangles' within {tolerance * 1000:0.#} mm ({worst * 1000:F3} mm at worst)");
            Assertions.Check(deep > 10, $"{what}: deep points read inside ({deep})");
        }
    }
    /// <summary>How far a point lies outside the shapes <see cref="Body"/> meshes, metres: negative inside.</summary>
    static float Truth(Vector3 point)
    {
        var along = Math.Clamp(point.Y, 0.98f, 1.38f);
        var torso = Vector3.Distance(point, new Vector3(0, along, 0)) - 0.13f;
        return MathF.Min(torso, MathF.Min(Vector3.Distance(point, HeadAt) - 0.1f, Vector3.Distance(point, PartnerAt) - 0.15f));
    }

    // ---- The solve ----

    static DragHolds Whole() => new() { WholeArm = true };

    static IkDrag Drag(HandContactScenarios.Rig rig, IArmObstacle? obstacle, DragHolds? holds = null)
    {
        var hand = rig.At("j_te_l");
        return new IkDrag(rig.Skeleton, hand, [hand], ["j_te_l"], holds ?? Whole(), true, false) { Obstacle = obstacle };
    }

    /// <summary>How deep, at worst, the arm's balls sink into the mesh in <paramref name="pose"/>, metres, as the solve samples the arm.</summary>
    static float Sunk(HandContactScenarios.Rig rig, IArmObstacle mesh, MotionTransform[] pose)
    {
        var arm = ArmReachSolver.Chain(rig.Skeleton, "j_te_l")!;
        var worst = float.MinValue;
        foreach (var (from, to, t) in new[] { (arm.Upper, arm.Forearm, .5f), (arm.Upper, arm.Forearm, 1f), (arm.Forearm, arm.Hand, .25f), (arm.Forearm, arm.Hand, .5f) })
            worst = MathF.Max(worst, Deepest(mesh, Vector3.Lerp(pose[from].Position, pose[to].Position, t), arm.Body!.Arm, pose));
        return worst;
    }

    static void CrossBodyArmStaysOutOfTheMesh()
    {
        var rig = HandContactScenarios.Build();
        var mesh = Posed(rig, Body());
        var hand = rig.At("j_te_l");
        var start = Sunk(rig, mesh, rig.Pose);
        // Aims across the chest, a centimetre clear of it at least, that the plain drag reaches with its forearm through the mesh.
        var aims = new List<(Vector3 Aim, float Plain)>();
        for (var x = 0.05f; x >= -0.2f; x -= 0.05f)
            for (var z = 0.12f; z <= 0.24f; z += 0.03f)
                for (var y = 1.15f; y <= 1.4f; y += 0.05f)
                {
                    var plain = Drag(rig, null, new DragHolds());
                    var target = plain.MoveTo(rig.Pose, new Vector3(x, y, z), 0);
                    if (plain.Last!.Miss < 1e-3f && Sunk(rig, mesh, target) > 0.01f && Deepest(mesh, new Vector3(x, y, z), 0.01f, rig.Pose) <= 0)
                        aims.Add((new Vector3(x, y, z), Sunk(rig, mesh, target)));
                }
        Assertions.Require(aims.Count > 0, $"aims across the chest that the plain drag reaches through the mesh ({aims.Count})");
        var (worstCapsules, worstSurface, missed) = (float.MinValue, float.MinValue, 0f);
        foreach (var (aim, plainSunk) in aims.Take(8))
        {
            var capsules = Drag(rig, null);
            var withCapsules = capsules.MoveTo(rig.Pose, aim, 0);
            var surface = Drag(rig, mesh);
            var withSurface = surface.MoveTo(rig.Pose, aim, 0);
            var (c, s) = (Sunk(rig, mesh, withCapsules), Sunk(rig, mesh, withSurface));
            (worstCapsules, worstSurface, missed) = (MathF.Max(worstCapsules, c), MathF.Max(worstSurface, s), MathF.Max(missed, surface.Last!.Miss));
            Console.WriteLine($"  across the chest to {aim}: plain sinks {plainSunk * 1000:F1} mm into the mesh, capsules {c * 1000:F1} mm ({capsules.Last!.Solver}), " +
                              $"surface {s * 1000:F1} mm ({surface.Last.Solver}, miss {surface.Last.Miss * 1000:F2} mm)");
            Assertions.Check(capsules.Last.Obstacle == "capsules" && surface.Last.Obstacle == "surface", "the report names the obstacle each solve used");
        }
        Assertions.Check(worstSurface <= MathF.Max(start, 0) + 0.002f, $"against the surface the arm ends no deeper in the mesh than it began ({worstSurface * 1000:F1} mm, began {start * 1000:F1} mm)");
        Assertions.Check(worstSurface <= worstCapsules + 1e-3f, $"and no deeper than against the capsules ({worstSurface * 1000:F1} against {worstCapsules * 1000:F1} mm)");
        Assertions.Check(missed < 1e-3f, $"and the hand still reaches ({missed * 1000:F2} mm)");
    }

    static void ReachableAimLeavesTheBackStill()
    {
        var rig = HandContactScenarios.Build();
        var mesh = Posed(rig, Body());
        var back = new[] { "j_sebo_a", "j_sebo_b", "j_sebo_c", "j_sako_l" }.Select(rig.At).ToArray();
        foreach (var aim in new[] { new Vector3(0.45f, 1.15f, 0.2f), new Vector3(0.4f, 1.3f, 0.25f) })
        {
            var drag = Drag(rig, mesh);
            var target = drag.MoveTo(rig.Pose, aim, 0);
            var (start, now) = (MotionMath.LocalSpace(rig.Skeleton, rig.Pose), MotionMath.LocalSpace(rig.Skeleton, target));
            Assertions.Check(drag.Last is { Solver: "whole arm: limb", Obstacle: "surface" } && back.All(b => start[b] == now[b]),
                $"an aim {aim} the arm reaches is the limb's, the back and the clavicle bit for bit ({drag.Last?.Solver})");
        }
        // Past reach the back leans, and the surface leans with it: the arm stays out.
        var far = Drag(rig, mesh);
        var leaned = far.MoveTo(rig.Pose, new Vector3(0.05f, 1.35f, 0.62f), 0);
        Assertions.Check(far.Last!.Solver == "whole arm: back" && Sunk(rig, mesh, leaned) <= MathF.Max(0, Sunk(rig, mesh, rig.Pose)) + 0.002f,
            $"an aim past reach leans the back and keeps the arm out ({far.Last.Solver}, {Sunk(rig, mesh, leaned) * 1000:F1} mm)");
    }

    static void TheArmKeepsItsWayRound()
    {
        // A hand moved to and fro in front of the chest: where two ways round cost nearly the same, the arm goes on the one it was shown on.
        var rig = HandContactScenarios.Build();
        var mesh = Posed(rig, Body());
        var elbow = rig.At("j_ude_b_l");
        var (kept, untold, apart, tried) = (0, 0, 0f, 0);
        for (var y = 1.0f; y <= 1.4f; y += .05f)
            for (var z = .1f; z <= .22f; z += .03f)
            {
                var drag = Drag(rig, mesh);
                for (var i = 0; i <= 40; i++)
                {
                    var aim = new Vector3(.25f - .4f * (i <= 20 ? i : 40 - i) / 20, y, z);
                    var fresh = Drag(rig, mesh).MoveTo(rig.Pose, aim, 0);
                    var first = drag.MoveTo(rig.Pose, aim, 0);
                    untold += first.SequenceEqual(drag.MoveTo(rig.Pose, aim, 0)) ? 0 : 1;
                    drag.Keep();
                    var gone = Vector3.Distance(first[elbow].Position, fresh[elbow].Position);
                    (tried, kept, apart) = (tried + 1, kept + (gone > .01f ? 1 : 0), MathF.Max(apart, gone));
                }
            }
        Console.WriteLine($"  to and fro before the chest: {kept} of {tried} poses on the way the arm was on, not the one a new drag takes, up to {apart * 100:F1} cm of elbow apart");
        Assertions.Check(untold == 0, $"a solve that isn't shown changes nothing ({untold})");
        Assertions.Check(kept > 0, $"a drag told which pose is shown keeps the arm's way ({kept})");
    }

    // ---- The hand inside body hint ----

    /// <summary>The left palm's centre with the rig at rest, and a ball of <paramref name="depth"/> radius around it on <paramref name="actor"/>.</summary>
    static (PalmRig Palm, ContactSurface Surface) PalmIn(HandContactScenarios.Rig rig, float depth, int actor = 0)
    {
        var palm = PalmRig.For(rig.Skeleton, "j_te_l")!;
        var centre = palm.CentreOf(rig.Pose[palm.Hand]);
        return (palm, new ContactSurface(Surface((HandContactScenarios.Sphere(centre, depth), actor, _ => "j_sebo_c")), Matrix4x4.Identity));
    }

    static void InsideHintThresholds()
    {
        var rig = HandContactScenarios.Build();
        foreach (var (depth, severity) in new (float, HintSeverity?)[] { (0.01f, null), (0.018f, null), (0.03f, HintSeverity.Warn), (0.05f, HintSeverity.Bad) })
        {
            var (palm, surface) = PalmIn(rig, depth);
            var (hint, centre) = HandInside.Check(palm, rig.Pose, surface, actor => actor == Own ? null : "Partner");
            Assertions.Check(hint?.Severity == severity, $"a palm {depth * 100:0.#} cm in: {severity?.ToString() ?? "no hint"} ({hint?.Severity.ToString() ?? "none"}, {hint?.Degrees:F2} cm)");
            Assertions.Check(Vector3.Distance(centre, palm.CentreOf(rig.Pose[palm.Hand])) < 1e-5f, "the check gives the palm centre for the fix");
            if (hint is not { } found)
                continue;
            Assertions.Check(found is { Bone: "j_te_l", Side: MotionSide.Left, Axis: HintAxis.Inside, Owner: null } && MathF.Abs(found.Degrees - depth * 100) < 0.1f,
                $"the hint is the left hand's, {found.Degrees:F2} cm in its own body");
            Assertions.Check(PoseHints.Describe(found) == $"Left hand is {depth * 100:0} cm inside the body", $"worded \"{PoseHints.Describe(found)}\"");
            Assertions.Check(PoseHints.BonesOf(found).SequenceEqual(["j_te_l"]), "its ring goes on the hand's dot");
        }
        // A finger brought out just to hand contact's mark rests well, and the body's breath may take it a little past that.
        Assertions.Check(HandInside.Warn >= HandContactDrag.TipInside + .004f, "a hint starts clear of the depth hand contact leaves a finger at");
        // A fingertip past the mark counts as the palm would: a ball around the index tip alone.
        var palmRig = PalmRig.For(rig.Skeleton, "j_te_l")!;
        var tip = PalmRig.Points(palmRig.Fingers.Chains.First(chain => chain.Finger == HandFinger.Index), rig.Pose)[^1];
        var tipped = new ContactSurface(Surface((HandContactScenarios.Sphere(tip, 0.025f), 0, _ => "j_sebo_c")), Matrix4x4.Identity);
        Assertions.Check(HandInside.Check(palmRig, rig.Pose, tipped).Hint is { Severity: HintSeverity.Warn } atTip && atTip.Degrees > 2,
            "a fingertip 2.5 cm in is a hint too");
        var right = PalmRig.For(rig.Skeleton, "j_te_r")!;
        var rightIn = new ContactSurface(Surface((HandContactScenarios.Sphere(right.CentreOf(rig.Pose[right.Hand]), 0.03f), 0, _ => "j_sebo_c")), Matrix4x4.Identity);
        Assertions.Check(HandInside.Check(right, rig.Pose, rightIn).Hint is { Bone: "j_te_r", Side: MotionSide.Right } r && PoseHints.Describe(r).StartsWith("Right hand", StringComparison.Ordinal),
            "the right hand's is the right's");
    }

    static void InsideHintNeedsAnEditedHand()
    {
        var rig = HandContactScenarios.Build();
        var palm = PalmRig.For(rig.Skeleton, "j_te_l")!;
        Assertions.Check(!HandInside.Edited(rig.Skeleton, palm, _ => false), "an unedited hand isn't checked");
        foreach (var bone in new[] { "j_sako_l", "j_ude_a_l", "j_ude_b_l", "j_te_l", "n_hte_l", "j_naka_b_l", "j_oya_a_l" })
            Assertions.Check(HandInside.Edited(rig.Skeleton, palm, b => b == rig.At(bone)), $"an edit on {bone} checks the left hand");
        foreach (var bone in new[] { "j_sebo_c", "j_te_r", "j_naka_b_r", "j_kao" })
            Assertions.Check(!HandInside.Edited(rig.Skeleton, palm, b => b == rig.At(bone)), $"an edit on {bone} alone doesn't");
    }

    static void InsideHintNamesThePartner()
    {
        var rig = HandContactScenarios.Build();
        var (palm, surface) = PalmIn(rig, 0.03f, actor: 1);
        var (hint, _) = HandInside.Check(palm, rig.Pose, surface, actor => actor == Own ? null : actor == Partner ? "Partner" : "someone");
        Assertions.Check(hint is { Owner: "Partner" } found && PoseHints.Describe(found) == "Left hand is 3 cm inside Partner", $"worded \"{(hint is { } h ? PoseHints.Describe(h) : "no hint")}\"");
        // Deeper than a query reads, the ray names whose body it leaves through.
        var (_, deep) = PalmIn(rig, 0.14f, actor: 1);
        Assertions.Check(HandInside.Check(palm, rig.Pose, deep, actor => actor == Partner ? "Partner" : null).Hint is { Owner: "Partner", Severity: HintSeverity.Bad },
            "a palm deep in the partner names them");
    }

    static void FixAllLeavesInsideHints()
    {
        var rig = HandContactScenarios.Build();
        var (skeleton, at) = (rig.Skeleton, rig.At);
        var model = NaturalScenarios.Posed(skeleton, (at("j_ude_b_l"), new Vector3(80, 0, 0)));
        var joints = PoseHints.Check(skeleton, model);
        Assertions.Require(joints.Count > 0, "the bent-back elbow gives a hint");
        var inside = new PoseHint("j_te_l", MotionSide.Left, HintAxis.Inside, 3, HintSeverity.Warn);
        var fixable = PoseHints.Fixable([inside, .. joints]);
        Assertions.Check(fixable.Length == joints.Count && fixable.All(hint => hint.Axis != HintAxis.Inside), "Fix all takes every hint but the hand inside a body");
        var untouched = PoseHints.Fixed(skeleton, model, [inside]);
        Assertions.Check(untouched.SequenceEqual(model), "a range fix leaves a hand inside a body bit for bit");
    }

    static void InsideHintsKeptAndStaleDropped()
    {
        var book = new PoseHintBook();
        var (edits, partial, later) = (new object(), new object(), new object());
        var elbow = new PoseHint("j_ude_b_l", MotionSide.Left, HintAxis.Bend, 5, HintSeverity.Warn);
        var inside = new PoseHint("j_te_l", MotionSide.Left, HintAxis.Inside, 5, HintSeverity.Bad);
        book.Store(Own, edits, partial, 0, [elbow]);
        book.StoreInside(Own, [inside]);
        Assertions.Check(book.For(Own).SequenceEqual([inside, elbow]), "an inside check is merged into the list, worst first");
        book.Store(Own, edits, partial, 15, [elbow]);
        Assertions.Check(book.For(Own).Contains(inside), "the 15-frame recheck keeps it");
        book.Store(Own, later, partial, 16, [elbow]);
        Assertions.Check(book.For(Own).Contains(inside), "and a check of a changed pose: the list keeps it until the next inside check lands");
        book.StoreInside(Own, []);
        Assertions.Check(!book.For(Own).Contains(inside), "the next one's result replaces it");
        book.StoreInside(Own, [inside]);
        book.Ignore(Own, inside);
        Assertions.Check(!book.For(Own).Contains(inside) && book.IgnoredOn(Own).Contains("j_te_l:Inside"), "Ignore hides it by the hand and the axis");
        book.ForgetActor(Own);
        Assertions.Check(book.For(Own).Count == 0, "the actor gone, its hints go");
    }

    // ---- When the inside check runs (InsideSchedule; the editor's game reads aside) ----

    static BoneEdit[] Edits(params (int Actor, string Bone, float Degrees)[] edits) =>
        [.. edits.OrderBy(edit => edit.Actor).Select(edit => new BoneEdit(new BoneKey(edit.Actor, SkeletonSlot.Body, 0, edit.Bone),
            BoneOffset.Identity with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, edit.Degrees * MathF.PI / 180) }))];

    static readonly MotionTransform Here = new(new Vector3(1, 0, 2), Quaternion.Identity, Vector3.One);

    /// <summary>Steps the schedule as the editor does, a writer frame a tick: launches read <paramref name="partner"/> too; returns what it said.</summary>
    static InsideStep Tick(InsideSchedule schedule, InsideRead now, ref long frame, bool held = false, bool ready = true,
        Func<int, MotionTransform?>? placeOf = null, int partner = Partner)
    {
        placeOf ??= _ => Here;
        var step = schedule.Step(now, held, ++frame, ready, placeOf);
        if (step == InsideStep.Launch)
            schedule.Began(schedule.Due!.Value.Read with { Places = [(Own, placeOf(Own)!.Value), (partner, placeOf(partner)!.Value)] });
        if (step == InsideStep.Land)
            schedule.Landed(now with { Places = [(Own, placeOf(Own)!.Value), (partner, placeOf(partner)!.Value)] });
        return step;
    }

    /// <summary>Ticks until the schedule lands a check or gives up after <paramref name="ticks"/>; whether it landed.</summary>
    static bool Settle(InsideSchedule schedule, InsideRead now, ref long frame, int ticks = 10, Func<int, MotionTransform?>? placeOf = null)
    {
        for (var i = 0; i < ticks; i++)
            if (Tick(schedule, now, ref frame, placeOf: placeOf) == InsideStep.Land)
                return true;
        return false;
    }

    static void ScheduleWaitsOutAPreview()
    {
        var (schedule, partial, frame) = (new InsideSchedule(), new object(), 0L);
        var start = new InsideRead(Own, Edits((Own, "j_ude_b_l", 10)), partial);
        Assertions.Check(Settle(schedule, start, ref frame), "the first pose is checked");
        // An import's preview sends its pose again and again; held all along, nothing begins.
        var preview = new InsideRead(Own, Edits((Own, "j_ude_b_l", 40)), partial);
        var launched = false;
        for (var i = 0; i < 20; i++)
            launched |= Tick(schedule, preview, ref frame, held: true) is InsideStep.Launch or InsideStep.Land;
        Assertions.Check(!launched && schedule.Pending, "under a preview the check waits, due");
        // Kept: the group ends with the same snapshot (no new one is published), and the check runs.
        Assertions.Check(Settle(schedule, preview, ref frame) && schedule.Read!.Reads(preview) && !schedule.Pending, "once the preview is kept, the pose it left is checked");
    }

    static void ScheduleWaitsOutPlayback()
    {
        var (schedule, frame) = (new InsideSchedule(), 0L);
        var edits = Edits((Own, "j_te_l", 10));
        Assertions.Check(Settle(schedule, new InsideRead(Own, edits, new object()), ref frame), "the first pose is checked");
        // Edits made while the Animation window plays: held; the drawn body (its copy) changes each frame too.
        var during = Edits((Own, "j_te_l", 30));
        var partial = new object();
        var launched = false;
        for (var i = 0; i < 20; i++)
            launched |= Tick(schedule, new InsideRead(Own, during, i < 19 ? new object() : partial), ref frame, held: true) is InsideStep.Launch or InsideStep.Land;
        Assertions.Check(!launched && schedule.Pending, "during playback the check waits");
        Assertions.Check(Settle(schedule, new InsideRead(Own, during, partial), ref frame), "playback stopped, the edits made during it are checked");
    }

    static void ScheduleRerunsWhatItDropped()
    {
        var (schedule, partial, frame) = (new InsideSchedule(), new object(), 0L);
        var pose = new InsideRead(Own, Edits((Own, "j_te_l", 10)), partial);
        while (Tick(schedule, pose, ref frame, ready: false) != InsideStep.Launch)
        {
        }
        Assertions.Check(schedule.Running != null, "a check begins");
        // A gesture that changes nothing overlaps it: dropped, and the very same pose due again.
        Tick(schedule, pose, ref frame, held: true);
        Assertions.Check(schedule.Running == null && schedule.Due is { } due && due.Read.Reads(pose), "a gesture over it drops it, the pose due again");
        Assertions.Check(Settle(schedule, pose, ref frame), "and it runs once the gesture is over");
        // A pose changed while a check reads: dropped, the new pose read.
        var moved = new InsideRead(Own, Edits((Own, "j_te_l", 25)), partial);
        while (Tick(schedule, moved, ref frame, ready: false) != InsideStep.Launch)
        {
        }
        var after = new InsideRead(Own, Edits((Own, "j_te_l", 40)), partial);
        Assertions.Check(Tick(schedule, after, ref frame) != InsideStep.Land && schedule.Running == null, "a check of a pose changed since is dropped");
        Assertions.Check(Settle(schedule, after, ref frame) && schedule.Read!.Reads(after), "and the pose as it stands is read");
        Assertions.Check(!Settle(schedule, after, ref frame), "then nothing more runs");
    }

    static void ScheduleIgnoresOtherActorsEdits()
    {
        var (schedule, partial, frame) = (new InsideSchedule(), new object(), 0L);
        var pose = new InsideRead(Own, Edits((Own, "j_te_l", 10), (Partner, "j_kao", 5), (300, "j_kao", 5)), partial);
        Assertions.Check(Settle(schedule, pose, ref frame), "checked");
        // A Together apply on an actor the check didn't read: a new snapshot, the same pose here.
        var remote = pose with { Edits = Edits((Own, "j_te_l", 10), (Partner, "j_kao", 5), (300, "j_kao", 30)) };
        Assertions.Check(!Settle(schedule, remote, ref frame) && !schedule.Pending, "another actor's edit (one it didn't read) doesn't run it again");
        var partner = pose with { Edits = Edits((Own, "j_te_l", 10), (Partner, "j_kao", 30), (300, "j_kao", 30)) };
        Assertions.Check(Settle(schedule, partner, ref frame), "a read partner's edit does");
        Assertions.Check(!schedule.Read!.Reads(pose with { Actor = Partner }), "another posed actor is another pose");
    }

    static void ScheduleSeesAnActorMove()
    {
        var (schedule, frame) = (new InsideSchedule(), 0L);
        var pose = new InsideRead(Own, Edits((Own, "j_te_l", 10)), new object());
        var partnerAt = Here;
        MotionTransform? PlaceOf(int actor) => actor == Partner ? partnerAt : Here;
        Assertions.Check(Settle(schedule, pose, ref frame, placeOf: PlaceOf), "checked");
        Assertions.Check(schedule.Read!.Moved(PlaceOf) < 0 && !Settle(schedule, pose, ref frame, placeOf: PlaceOf), "nobody moved: nothing runs");
        partnerAt = partnerAt with { Position = partnerAt.Position + new Vector3(0.05f, 0, 0) };
        Assertions.Check(schedule.Read.Moved(PlaceOf) == Partner, "the partner moved: what the check read is stale (Fix refuses)");
        Assertions.Check(Settle(schedule, pose, ref frame, placeOf: PlaceOf) && schedule.Read.Moved(PlaceOf) < 0, "and it runs again where they stand now");
        Assertions.Check(schedule.Read.Moved(actor => actor == Own ? null : Here) == Own, "an actor gone counts as moved");
    }

    // ---- Hair, and a world that isn't the model's ----

    static void HairIsLeftOut()
    {
        var rig = HandContactScenarios.Build();
        // A hair shell 4 cm off the torso, over it all.
        var hair = HandContactScenarios.Capsule(new Vector3(0, 0.98f, 0), new Vector3(0, 1.38f, 0), 0.17f);
        var withHair = Surface(Matrix4x4.Identity, [(HandContactScenarios.Torso, 0, TorsoBone, false), (hair, 0, TorsoBone, true)]);
        var bare = Surface(Matrix4x4.Identity, [(HandContactScenarios.Torso, 0, TorsoBone, false)]);
        foreach (var triangles in new[] { false, true })
        {
            var (a, b) = (Posed(rig, withHair, triangles: triangles), Posed(rig, bare, triangles: triangles));
            var worst = 0f;
            foreach (var point in new[] { new Vector3(0, 1.2f, 0.15f), new Vector3(0, 1.2f, 0.16f), new Vector3(0.1f, 1.1f, 0.1f), new Vector3(0, 1.2f, 0.05f) })
                worst = MathF.Max(worst, MathF.Abs(Deepest(a, point, 0.03f, rig.Pose) - Deepest(b, point, 0.03f, rig.Pose)));
            Assertions.Check(a.Parts == b.Parts && worst < 1e-5f, $"{(triangles ? "triangles" : "stand-in")}: a whole arm passes through hair, the skin under it counts ({worst * 1000:F3} mm apart)");
        }
        // A palm in the hair, clear of the skin: no hint; sunk in the skin under it: the skin's.
        var palm = PalmRig.For(rig.Skeleton, "j_te_l")!;
        var centre = palm.CentreOf(rig.Pose[palm.Hand]);
        var shell = Surface(Matrix4x4.Identity, [(HandContactScenarios.Sphere(centre, 0.06f), 0, _ => "j_kao", true)]);
        Assertions.Check(HandInside.Check(palm, rig.Pose, new ContactSurface(shell, Matrix4x4.Identity)).Hint == null, "a palm 6 cm deep in hair isn't inside a body");
        var under = Surface(Matrix4x4.Identity, [(HandContactScenarios.Sphere(centre, 0.06f), 0, _ => "j_kao", true), (HandContactScenarios.Sphere(centre, 0.03f), 0, _ => "j_kao", false)]);
        Assertions.Check(HandInside.Check(palm, rig.Pose, new ContactSurface(under, Matrix4x4.Identity)).Hint is { } h && MathF.Abs(h.Degrees - 3) < 0.1f,
            "under hair, the skin's depth counts");
        // Hand contact and Place on body still see hair.
        Assertions.Check(shell.Closest(centre + new Vector3(0, 0, 0.06f), 0.01f) != null && shell.ClosestSkin(centre + new Vector3(0, 0, 0.06f), 0.01f) == null,
            "hair stays in the plain search, out of the skin's");
    }

    static void ScaledTurnedFarWorld()
    {
        var rig = HandContactScenarios.Build();
        const float scale = 0.85f;
        var world = Matrix4x4.CreateScale(scale) * Matrix4x4.CreateRotationY(0.7f) * Matrix4x4.CreateTranslation(310, 12, -295);
        (HandContactScenarios.Mesh, int, Func<Vector3, string>, bool)[] shells =
            [(HandContactScenarios.Torso, 0, TorsoBone, false), (HandContactScenarios.Sphere(HeadAt, 0.1f), 0, _ => "j_kao", false)];
        var (near, far) = (Surface(Matrix4x4.Identity, shells), Surface(world, shells));
        var chain = ArmReachSolver.Chain(rig.Skeleton, "j_te_l")!.Touched(true);
        var leaned = Bent(rig.Skeleton, rig.Pose, rig.At("j_sebo_b"), Vector3.UnitX, 12);
        var random = new Random(5);
        foreach (var (triangles, tolerance) in new[] { (true, 1e-3f), (false, 0.006f) })
        {
            var a = new PosedSurface(new ContactSurface(near, Matrix4x4.Identity), rig.Skeleton, rig.Pose, chain, Own, null, triangles);
            var b = new PosedSurface(new ContactSurface(far, world), rig.Skeleton, rig.Pose, chain, Own, null, triangles);
            var (count, worst, deepApart) = (0, 0f, 0);
            for (var i = 0; i < 400; i++)
            {
                var point = new Vector3(-0.2f + 0.4f * random.NextSingle(), 0.9f + 0.6f * random.NextSingle(), -0.2f + 0.4f * random.NextSingle());
                var (x, y) = (Deepest(a, point, 0.03f, leaned), Deepest(b, point, 0.03f, leaned));
                // Margin is world metres: the plateau outside differs, the depths where the ball touches don't.
                if (x <= 0 && y <= 0)
                    continue;
                // Deep inside (past every search, the ray's say): counted apart, see the report.
                if (x > 0.064f || y > 0.064f)
                {
                    deepApart += x > 0.064f != y > 0.064f ? 1 : 0;
                    continue;
                }
                count++;
                worst = MathF.Max(worst, MathF.Abs(x - y));
            }
            Assertions.Check(count > 40 && worst < tolerance, $"{(triangles ? "triangles" : "stand-in")}: at 0.85 scale, turned and 300 m out, the leaned body reads as at home ({count} points, {worst * 1000:F2} mm apart at worst)");
            Console.WriteLine($"  far world, {(triangles ? "triangles" : "stand-in")}: {deepApart} deep-inside points read differently at home and far out");
        }
        // The hint: 3 cm in the model is 2.55 cm in the world.
        var palm = PalmRig.For(rig.Skeleton, "j_te_l")!;
        var ball = Surface(world, [(HandContactScenarios.Sphere(palm.CentreOf(rig.Pose[palm.Hand]), 0.03f), 1, _ => "j_sebo_c", false)]);
        var (hint, centre) = HandInside.Check(palm, rig.Pose, new ContactSurface(ball, world), actor => actor == Partner ? "Partner" : null);
        Assertions.Check(hint is { Severity: HintSeverity.Warn, Owner: "Partner" } h && MathF.Abs(h.Degrees - 3 * scale) < 0.1f, $"the hint measures world centimetres ({hint?.Degrees:F2} cm)");
        Assertions.Check(Vector3.Distance(centre, Vector3.Transform(palm.CentreOf(rig.Pose[palm.Hand]), world)) < 1e-3f, "and gives the palm centre in the world");
    }
    // ---- Time ----
    /// <summary>A capsule torso as dense as a game body (about 5 mm edges, so the grid's cells are as small as a real body's).</summary>
    static HandContactScenarios.Mesh DenseTorso()
    {
        const int segments = 160, cap = 20, along = 80;
        const float radius = 0.13f;
        var (from, to) = (new Vector3(0, 0.98f, 0), new Vector3(0, 1.38f, 0));
        var rings = new List<(Vector3 Centre, float Up, float Out)>();
        for (var i = 0; i <= cap; i++)
        {
            var angle = MathF.PI / 2 * 0.98f * (i / (float)cap - 1);
            rings.Add((from, MathF.Sin(angle), MathF.Cos(angle)));
        }
        for (var i = 1; i < along; i++)
            rings.Add((Vector3.Lerp(from, to, i / (float)along), 0, 1));
        for (var i = 0; i <= cap; i++)
        {
            var angle = MathF.PI / 2 * 0.98f * i / cap;
            rings.Add((to, MathF.Sin(angle), MathF.Cos(angle)));
        }
        var (positions, normals, triangles) = (new List<Vector3>(), new List<Vector3>(), new List<int>());
        foreach (var (centre, up, outward) in rings)
            for (var s = 0; s < segments; s++)
            {
                var angle = 2 * MathF.PI * s / segments;
                var normal = new Vector3(MathF.Cos(angle) * outward, up, MathF.Sin(angle) * outward);
                positions.Add(centre + normal * radius);
                normals.Add(normal);
            }
        for (var r = 0; r + 1 < rings.Count; r++)
            for (var s = 0; s < segments; s++)
            {
                int a = r * segments + s, b = r * segments + (s + 1) % segments, c = a + segments, d = b + segments;
                triangles.AddRange([a, b, c, b, d, c]);
            }
        return new HandContactScenarios.Mesh([.. positions], [.. normals], [.. triangles]);
    }

    static void SolveTimeOnADenseTorso()
    {
        var rig = HandContactScenarios.Build();
        var body = Body(DenseTorso());
        // As the surface build does before any query.
        body.ComputeOuterLayer();
        Console.WriteLine($"  dense torso: {body.TriangleCount} triangles, {body.CellCount} cells of {body.Cell * 100:F1} cm");
        var mesh = Posed(rig, body);
        var random = new Random(7);
        Vector3[] far = [new(0.75f, 1.3f, 0.2f), new(0.4f, 1.25f, 0.65f), new(0.35f, 1.95f, 0.25f), new(0.3f, 0.75f, 0.5f), new(0.05f, 1.35f, 0.62f)];
        Vector3[] across = [new(-0.05f, 1.25f, 0.18f), new(-0.1f, 1.3f, 0.2f), new(0f, 1.2f, 0.17f)];
        (double Mean, double Worst) Time(IArmObstacle? obstacle, Vector3[] aims)
        {
            var drag = Drag(rig, obstacle);
            for (var i = 0; i < 10; i++)
                drag.MoveTo(rig.Pose, aims[i % aims.Length], 0);
            var (total, worst) = (0d, 0d);
            var clock = new Stopwatch();
            for (var i = 0; i < 100; i++)
            {
                var aim = aims[random.Next(aims.Length)] + PoseFixture.RandomVector(random, 0.03f);
                clock.Restart();
                drag.MoveTo(rig.Pose, aim, 0);
                var ms = clock.Elapsed.TotalMilliseconds;
                (total, worst) = (total + ms, Math.Max(worst, ms));
            }
            return (total / 100, worst);
        }
        // The median of three runs of a hundred, so a busy moment of the machine doesn't decide it.
        (double Mean, double Worst) Median(IArmObstacle? obstacle, Vector3[] aims)
        {
            var runs = Enumerable.Range(0, 3).Select(_ => Time(obstacle, aims)).ToArray();
            return (runs.Select(run => run.Mean).Order().ElementAt(1), runs.Select(run => run.Worst).Order().ElementAt(1));
        }
        var triangles = Posed(rig, body, triangles: true);
        var clock = Stopwatch.StartNew();
        var cut = Posed(rig, body);
        var cutMs = clock.Elapsed.TotalMilliseconds;
        foreach (var (aims, what) in new[] { (far, "past reach"), (across, "across the chest") })
        {
            var (proxy, exact, capsules) = (Median(mesh, aims), Median(triangles, aims), Median(null, aims));
            Console.WriteLine($"  whole-arm solve {what} (Debug build, IkDrag.MoveTo, median of 3 x 100): stand-in {proxy.Mean:F3} ms mean, {proxy.Worst:F3} ms worst; " +
                              $"triangles {exact.Mean:F3} / {exact.Worst:F3} ms; capsules {capsules.Mean:F3} / {capsules.Worst:F3} ms");
            // The mean is held to the capsules' own solve plus a millisecond (or 2 ms, if more), as past reach the solve itself takes most of it.
            // The worst frame likewise to the capsules' worst plus 4 ms (at least 6): a single slow frame of a hundred follows the machine's load
            // as much as the solve, and a fixed 6 ms failed under the full suite with the capsules' own worst near 3.5.
            var meanCap = Math.Max(2, capsules.Mean + 1);
            var worstCap = Math.Max(6, capsules.Worst + 4);
            Assertions.Check(proxy.Mean <= meanCap && proxy.Worst <= worstCap, $"{what}: a drag frame's solve against the stand-in takes at most {meanCap:F2} ms (the capsules' + 1, at least 2) on average and {worstCap:F2} ms (the capsules' + 4, at least 6) at worst (Debug build): {proxy.Mean:F2} and {proxy.Worst:F2} ms");
        }
        Console.WriteLine($"  cutting the dense torso into parts and stand-ins: {cutMs:F1} ms (Debug build, off the framework thread in the plugin)");    }
}
