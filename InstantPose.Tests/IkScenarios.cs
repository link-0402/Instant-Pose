using System.Numerics;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>P1.3's IK: limb reach, joint limits, the hip and head drags, turn overflow, untouched bones, the IK-choice rules and the aim.</summary>
internal static class IkScenarios
{
    public static void Run()
    {
        Scenarios.Run(LimbReach);
        Scenarios.Run(LimbReachKeepsOtherBones);
        Scenarios.Run(ABackwardKneeGoesOnFromWhereItIs);
        Scenarios.Run(ANearlyStraightLegBendsWithTheMouse);
        Scenarios.Run(HeadTwistClamps);
        Scenarios.Run(HipDragHoldsFeet);
        Scenarios.Run(HeadDragLeansBack);
        Scenarios.Run(HandTwistRollsForearm);
        Scenarios.Run(KeptThroughStartGesture);
        Scenarios.Run(ChoiceRules);
        Scenarios.Run(AimAccumulates);
        Scenarios.Run(LockedBonesKeepTheirPose);
        Scenarios.Run(AForearmDragSwingsTheElbow);
    }

    // A body after the game's: x left, y up, z forward; each bone's X along it (to its first child, else its parent's).
    static readonly (string Name, string? Parent, Vector3 At)[] Body =
    [
        ("n_root", null, Vector3.Zero),
        ("n_hara", "n_root", new(0, 1.0f, 0)),
        ("j_kosi", "n_hara", new(0, 1.0f, 0)),
        ("j_asi_a_l", "j_kosi", new(0.1f, 0.95f, 0)),
        ("j_asi_b_l", "j_asi_a_l", new(0.1f, 0.52f, 0.03f)),
        ("j_asi_c_l", "j_asi_b_l", new(0.1f, 0.3f, 0.01f)),
        ("j_asi_d_l", "j_asi_c_l", new(0.1f, 0.08f, 0)),
        ("j_asi_a_r", "j_kosi", new(-0.1f, 0.95f, 0)),
        ("j_asi_b_r", "j_asi_a_r", new(-0.1f, 0.52f, 0.03f)),
        ("j_asi_c_r", "j_asi_b_r", new(-0.1f, 0.3f, 0.01f)),
        ("j_asi_d_r", "j_asi_c_r", new(-0.1f, 0.08f, 0)),
        ("j_sebo_a", "n_hara", new(0, 1.05f, 0)),
        ("j_sebo_b", "j_sebo_a", new(0, 1.2f, 0)),
        ("j_sebo_c", "j_sebo_b", new(0, 1.35f, 0)),
        ("j_kubi", "j_sebo_c", new(0, 1.5f, 0)),
        ("j_kao", "j_kubi", new(0, 1.58f, 0)),
        ("j_sako_l", "j_sebo_c", new(0.05f, 1.45f, 0)),
        ("j_ude_a_l", "j_sako_l", new(0.18f, 1.45f, 0)),
        ("j_ude_b_l", "j_ude_a_l", new(0.35f, 1.25f, -0.03f)),
        ("j_te_l", "j_ude_b_l", new(0.5f, 1.08f, 0.02f)),
        ("n_hte_l", "j_ude_b_l", new(0.48f, 1.1f, 0.02f)),
        ("j_sako_r", "j_sebo_c", new(-0.05f, 1.45f, 0)),
        ("j_ude_a_r", "j_sako_r", new(-0.18f, 1.45f, 0)),
        ("j_ude_b_r", "j_ude_a_r", new(-0.35f, 1.25f, -0.03f)),
        ("j_te_r", "j_ude_b_r", new(-0.5f, 1.08f, 0.02f)),
        ("n_hte_r", "j_ude_b_r", new(-0.48f, 1.1f, 0.02f)),
    ];

    static readonly PartialKey Key = new(201, SkeletonSlot.Body, 0);

    /// <summary>
    /// The synthetic body as a partial and its rest model. With <paramref name="gameLeft"/> the left side's bones (<c>_l</c>) have their frames
    /// turned half round about their length, Y and Z flipped, as the game's left side mirrors its right.
    /// </summary>
    internal static PartialSkeleton Partial(out MotionTransform[] rest, bool gameLeft = false)
    {
        var names = Body.Select(bone => bone.Name).ToArray();
        var parents = Body.Select(bone => (short)(bone.Parent == null ? -1 : Array.IndexOf(names, bone.Parent))).ToArray();
        rest = new MotionTransform[names.Length];
        for (var b = 0; b < names.Length; b++)
        {
            var child = Array.FindIndex(parents, p => p == b);
            rest[b] = new MotionTransform(Body[b].At,
                child >= 0 && Body[child].At != Body[b].At ? Along(Body[child].At - Body[b].At) : parents[b] >= 0 ? rest[parents[b]].Rotation : Quaternion.Identity,
                Vector3.One);
        }
        if (gameLeft)
            for (var b = 0; b < names.Length; b++)
                if (names[b].EndsWith("_l", StringComparison.Ordinal))
                    rest[b] = rest[b] with { Rotation = Quaternion.Normalize(rest[b].Rotation * Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI)) };
        var reference = new MotionTransform[names.Length];
        for (var b = 0; b < names.Length; b++)
            reference[b] = parents[b] < 0 ? rest[b] : MotionMath.Relative(rest[parents[b]], rest[b]);
        return PartialSkeleton.Build(0, new PartialIdentity(1, 0x100, names.Length), "body.sklb", names, parents, -1, -1, reference);
    }

    static Quaternion Along(Vector3 direction)
    {
        var d = Vector3.Normalize(direction);
        var dot = Vector3.Dot(Vector3.UnitX, d);
        return dot < -0.9999f ? Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI) : Quaternion.Normalize(new Quaternion(Vector3.Cross(Vector3.UnitX, d), 1 + dot));
    }

    internal static (SkeletonDescription Skeleton, MotionTransform[] Pose, Func<string, int> At) Setup(bool gameLeft = false)
    {
        var partial = Partial(out var rest, gameLeft);
        var skeleton = partial.Description!;
        // The solver pose is the rest model, worked out as the solvers do it.
        var pose = skeleton.RestModel();
        Assertions.Check(Enumerable.Range(0, rest.Length).All(b => Vector3.Distance(pose[b].Position, rest[b].Position) < 1e-4f), "the synthetic body's rest model is as built");
        return (skeleton, pose, name => partial.IndexOf(name));
    }

    static IkDrag Drag(SkeletonDescription skeleton, Func<string, int> at, string bone, bool move, bool turn, DragHolds? holds = null) =>
        new(skeleton, at(bone), [at(bone)], [bone], holds ?? new DragHolds(), move, turn);

    static void LimbReach()
    {
        var (skeleton, pose, at) = Setup();
        var ik = Drag(skeleton, at, "j_te_l", true, false);
        Assertions.Check(ik.Moves == IkMove.Reach, "a hand drags with the limb solve");
        var hand = at("j_te_l");
        var move = new Vector3(0.45f, 1.15f, 0.2f) - pose[hand].Position;
        var target = ik.Move(pose, move, 0);
        Assertions.Check(ik.Last is { Solver: "limb" } last && last.Miss < 1e-3f && ik.Reached, $"the hand reaches its aim (miss {ik.Last?.Miss})");
        var (shoulder, elbow) = (target[at("j_ude_a_l")].Position, target[at("j_ude_b_l")].Position);
        Assertions.Check(MathF.Abs(Vector3.Distance(shoulder, elbow) - Vector3.Distance(pose[at("j_ude_a_l")].Position, pose[at("j_ude_b_l")].Position)) < 1e-4f
            && MathF.Abs(Vector3.Distance(elbow, target[hand].Position) - Vector3.Distance(pose[at("j_ude_b_l")].Position, pose[hand].Position)) < 1e-4f,
            "the upper arm and the forearm keep their lengths");
        var middle = (shoulder + target[hand].Position) / 2;
        Assertions.Check(elbow.Y < middle.Y && elbow.X > middle.X - 0.01f, "the elbow bends down and out, as an arm does");
    }

    static void LimbReachKeepsOtherBones()
    {
        var (skeleton, pose, at) = Setup();
        var ik = Drag(skeleton, at, "j_te_l", true, false);
        var target = ik.Move(pose, new Vector3(-0.05f, 0.04f, 0.12f), 0);
        var arm = new[] { "j_ude_a_l", "j_ude_b_l", "j_te_l", "n_hte_l" }.Select(at).ToHashSet();
        var untouched = Enumerable.Range(0, pose.Length).Where(b => !arm.Contains(b)).ToArray();
        Assertions.Check(untouched.All(b => target[b] == pose[b]), "every bone outside the arm comes back bit for bit");
        Assertions.Check(arm.All(b => target[b].Scale == pose[b].Scale), "the solved bones keep their scale");
    }

    /// <summary>
    /// Both knees and the left elbow bent a little backward, as standing emotes have them: a drag of the foot, the hand, the hips or the head
    /// that hasn't moved gives the pose back, and the first tenth of a millimetre moves no knee or elbow by more than four.
    /// </summary>
    static void ABackwardKneeGoesOnFromWhereItIs()
    {
        var (skeleton, rest, at) = Setup();
        var local = MotionMath.LocalSpace(skeleton, rest);
        foreach (var (bone, end) in new[] { ("j_asi_b_l", "j_asi_d_l"), ("j_asi_b_r", "j_asi_d_r"), ("j_ude_b_l", "j_te_l") })
        {
            var (limb, limbRest) = PoseIk.Limb(skeleton, end);
            var (upper, lower) = (rest[limb.Mid].Position - rest[limb.Root].Position, rest[limb.End].Position - rest[limb.Mid].Position);
            var hinge = Vector3.Normalize(Vector3.Transform(limbRest.Normal, rest[limb.Root].Rotation));
            var turned = Quaternion.CreateFromAxisAngle(hinge, -4 * MathF.PI / 180) * PinSolver.Between(lower, upper) * rest[limb.Mid].Rotation;
            local[at(bone)] = local[at(bone)] with { Rotation = Quaternion.Normalize(Quaternion.Inverse(rest[limb.Root].Rotation) * turned) };
        }
        var pose = MotionMath.ModelSpace(skeleton, local);
        foreach (var dragged in new[] { "j_asi_d_l", "j_te_l", "j_kosi", "j_kao" })
        {
            var ik = Drag(skeleton, at, dragged, true, false);
            float Moved(Vector3 move) => ik.Move(pose, move, 0) is var target
                ? new[] { "j_asi_b_l", "j_asi_b_r", "j_ude_b_l" }.Max(bone => Vector3.Distance(target[at(bone)].Position, pose[at(bone)].Position)) : 0;
            var still = Moved(Vector3.Zero);
            Assertions.Check(still < 1e-5f, $"{dragged} dragged nowhere leaves the knees and the elbow ({still * 1000:F2} mm)");
            var first = new[] { Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ }.Max(way => Moved(way * 1e-4f));
            Assertions.Check(first < 4e-3f, $"and {dragged}'s first tenth of a millimetre moves them by {first * 1000:F2} mm");
        }
    }

    /// <summary>
    /// A leg as the game's idle has it, bent 1.4 degrees with its hinge 128 round: the knee goes a few millimetres for each of the mouse's, the foot
    /// at most half a centimetre behind it, and on it again once it is a few centimetres nearer. A palm that settles on a body is not held back.
    /// </summary>
    static void ANearlyStraightLegBendsWithTheMouse()
    {
        var (skeleton, rest, at) = Setup();
        foreach (var end in new[] { "j_asi_d_l", "j_asi_d_r", "j_te_l", "j_te_r" })
        {
            var (limb, limbRest) = PoseIk.Limb(skeleton, end);
            var (upper, lower) = (rest[limb.Mid].Position - rest[limb.Root].Position, rest[limb.End].Position - rest[limb.Mid].Position);
            var hinge = Vector3.Transform(Vector3.Normalize(Vector3.Transform(limbRest.Normal, rest[limb.Root].Rotation)),
                Quaternion.CreateFromAxisAngle(Vector3.Normalize(upper), (limbRest.Right ? -128 : 128) * MathF.PI / 180));
            var local = MotionMath.LocalSpace(skeleton, rest);
            var turned = Quaternion.CreateFromAxisAngle(hinge, 1.4f * MathF.PI / 180) * PinSolver.Between(lower, upper) * rest[limb.Mid].Rotation;
            local[limb.Mid] = local[limb.Mid] with { Rotation = Quaternion.Normalize(Quaternion.Inverse(rest[limb.Root].Rotation) * turned) };
            var pose = MotionMath.ModelSpace(skeleton, local);
            var ik = Drag(skeleton, at, end, true, false);
            var way = Vector3.Normalize(pose[limb.Root].Position - pose[limb.End].Position + new Vector3(0, 0, .3f));
            var (last, most, behind) = (pose[limb.Mid].Position, 0f, 0f);
            for (var i = 1; i <= 100; i++)
            {
                var mid = ik.Move(pose, way * i * .002f, 0)[limb.Mid].Position;
                (most, last, behind) = (MathF.Max(most, Vector3.Distance(mid, last)), mid, MathF.Max(behind, ik.Last!.Miss));
            }
            Assertions.Check(most < .018f, $"{end}: 2 mm of the mouse move the joint {most * 1000:F1} mm at most");
            Assertions.Check(behind < .005f && ik.Last!.Miss < 1e-4f, $"{end} is {behind * 1000:F1} mm behind at most, {ik.Last!.Miss * 1000:F2} at the end");
            var spot = pose[limb.End].Position + way * .01f;
            var laid = ((IContactArm)ik).MoveTo(pose, spot, 0)[limb.End].Position;
            Assertions.Check(Vector3.Distance(laid, spot) < 1e-4f, $"{end}: a contact's aim is met ({Vector3.Distance(laid, spot) * 1000:F2} mm off)");
        }
    }

    static void HeadTwistClamps()
    {
        var (skeleton, pose, at) = Setup();
        var head = at("j_kao");
        var ik = Drag(skeleton, at, "j_kao", false, true);
        // The head's own X runs up the neck: a 60 degree twist about it, more than its 30.
        var axis = Vector3.Transform(Vector3.UnitX, pose[head].Rotation);
        var target = ik.Turn(pose, Quaternion.CreateFromAxisAngle(axis, 60 * MathF.PI / 180));
        var local = MotionMath.LocalSpace(skeleton, target);
        var twist = JointLimits.Angles(skeleton.Bones[head].Reference.Rotation, local[head].Rotation).X;
        Assertions.Check(MathF.Abs(twist) <= 30.5f, $"the head twists no more than its limit ({twist:F1} degrees)");
        Assertions.Check(ik.Last is { Solver: "turn" } last && last.Chain.Contains("j_kubi") && target[at("j_kubi")] != pose[at("j_kubi")],
            "the neck takes the rest");
        Assertions.Check(ik.Last!.AngleShort < 5, $"the head ends close to the turn asked for ({ik.Last.AngleShort:F1} short)");
    }

    static void HipDragHoldsFeet()
    {
        var (skeleton, pose, at) = Setup();
        var ik = Drag(skeleton, at, "j_kosi", true, false);
        Assertions.Check(ik.Moves == IkMove.Hips, "the hips drag with the hip solve");
        var target = ik.Move(pose, new Vector3(0, -0.15f, 0), 0);
        Assertions.Check(Vector3.Distance(target[at("j_kosi")].Position, pose[at("j_kosi")].Position + new Vector3(0, -0.15f, 0)) < 1e-3f, "the hips go down");
        foreach (var held in new[] { "j_asi_d_l", "j_asi_d_r", "j_te_l", "j_te_r" })
            Assertions.Check(Vector3.Distance(target[at(held)].Position, pose[at(held)].Position) < 1e-3f, $"{held} holds where it was");
        Assertions.Check(ik.Last!.Anchors.Length == 4 && ik.Last.AnchorMiss < 1e-3f, "the report names the four held bones");
        Assertions.Check(target[at("j_asi_b_l")].Position.Z > pose[at("j_asi_b_l")].Position.Z && target[at("j_asi_b_r")].Position.Z > pose[at("j_asi_b_r")].Position.Z,
            "the knees bend forward");
    }

    static void HeadDragLeansBack()
    {
        var (skeleton, pose, at) = Setup();
        var ik = Drag(skeleton, at, "j_kao", true, false);
        Assertions.Check(ik.Moves == IkMove.Head, "the head drags with the head solve");
        var target = ik.Move(pose, new Vector3(0, -0.02f, 0.12f), 0);
        Assertions.Check(ik.Last!.Miss < 1e-2f, $"the head reaches its aim (miss {ik.Last.Miss})");
        Assertions.Check(target[at("j_sebo_b")] != pose[at("j_sebo_b")], "the back leans");
        foreach (var held in new[] { "j_asi_d_l", "j_asi_d_r" })
            Assertions.Check(Vector3.Distance(target[at(held)].Position, pose[at(held)].Position) < 1e-3f, $"{held} holds where it was");
    }

    static void HandTwistRollsForearm()
    {
        var (skeleton, pose, at) = Setup();
        var hand = at("j_te_l");
        var forearm = at("j_ude_b_l");
        var ik = Drag(skeleton, at, "j_te_l", false, true);
        var axis = Vector3.Transform(Vector3.UnitX, pose[hand].Rotation);
        var target = ik.Turn(pose, Quaternion.CreateFromAxisAngle(axis, 150 * MathF.PI / 180));
        var local = MotionMath.LocalSpace(skeleton, target);
        var handTwist = JointLimits.Angles(skeleton.Bones[hand].Reference.Rotation, local[hand].Rotation).X;
        var roll = JointLimits.Angles(skeleton.Bones[forearm].Reference.Rotation, local[forearm].Rotation).X;
        Assertions.Check(MathF.Abs(handTwist) <= 95.5f, $"the wrist twists no more than its limit ({handTwist:F1})");
        Assertions.Check(MathF.Abs(MathF.Abs(roll) - 55) < 15, $"the forearm rolls the rest, about 55 degrees ({roll:F1})");
        Assertions.Check(target[at("n_hte_l")] != pose[at("n_hte_l")] && ik.Last!.Chain.Contains("n_hte_l"), "the wrist helper rolls with it");
    }

    /// <summary>An IK drag through a Start-mode gesture: a bone it doesn't touch keeps its stored offset exactly.</summary>
    static void KeptThroughStartGesture()
    {
        var partial = Partial(out _);
        var skeleton = partial.Description!;
        var captures = new PoseCaptures();
        var store = new EditStore();
        var gestures = new PoseGestures(store, new PoseHistory(), captures);
        var foot = new BoneKey(Key.ObjectIndex, Key.Slot, Key.Partial, "j_asi_d_r");
        var footTurn = BoneOffset.Identity with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.3f) };
        store.Set(foot, footTurn);
        var basePose = skeleton.RestModel();
        PoseFixture.Frame(captures, store, partial, basePose, Key);
        Assertions.Check(gestures.Begin(Key, GestureMode.Start), "a Start-mode gesture begins");
        var hand = partial.IndexOf("j_te_l");
        var ik = new IkDrag(skeleton, hand, [hand], ["j_te_l"], new DragHolds(), true, false);
        Assertions.Check(gestures.Update(pose => ik.Move(pose, new Vector3(0, 0.1f, 0.1f), 0)), "the drag updates");
        Assertions.Check(store.Get(foot) == footTurn, "the foot keeps its offset bit for bit");
        var final = PoseFixture.Frame(captures, store, partial, basePose, Key).Final;
        Assertions.Check(Vector3.Distance(final[hand].Position, ik.Last!.Aim!.Value) < 1e-3f, "the writer puts the hand on the aim");
        gestures.End();
    }

    /// <summary>
    /// A locked bone's local pose never changes: a move whose solve would bend it runs without IK, and a turn whose joints would carry
    /// into it turns the bone alone. Checked after a limb reach, a hip drag, a head drag, a single turn and the wrist helper's roll.
    /// </summary>
    static void LockedBonesKeepTheirPose()
    {
        var (skeleton, pose, at) = Setup();
        var start = MotionMath.LocalSpace(skeleton, pose);
        bool Kept(MotionTransform[] target, string bone) =>
            MotionMath.LocalSpace(skeleton, target)[at(bone)] is var local && PoseFixture.Near(local.Rotation, start[at(bone)].Rotation, 1e-5f) &&
            PoseFixture.Near(local.Position, start[at(bone)].Position);
        IkDrag Locked(string bone, bool move, bool turn, params string[] locked) =>
            new(skeleton, at(bone), [at(bone)], [bone], new DragHolds(), move, turn, b => locked.Contains(skeleton.Bones[b].Name));

        var reach = Locked("j_te_l", true, false, "j_ude_b_l");
        Assertions.Check(reach.Moves == IkMove.None && reach.LockedBy == "j_ude_b_l", "a hand's drag with its forearm locked runs without IK, naming the bone");
        Assertions.Check(IkDrag.LockedIn(skeleton, "j_te_l", new DragHolds(), ["j_te_l"], b => skeleton.Bones[b].Name == "j_ude_b_l") == "j_ude_b_l" &&
                         IkDrag.LockedIn(skeleton, "j_te_l", new DragHolds(), ["j_te_l"], _ => false) == null, "the IK row can tell before the drag");
        Assertions.Check(Locked("j_te_l", true, false, "j_te_r").Moves == IkMove.Reach, "a lock elsewhere leaves the drag its IK");
        var hips = Locked("j_kosi", true, false, "j_asi_d_l");
        Assertions.Check(hips.Moves == IkMove.None && hips.LockedBy == "j_asi_d_l", "a hip drag holding a locked foot runs without IK");
        var head = Locked("j_kao", true, false, "j_sebo_b");
        Assertions.Check(head.Moves == IkMove.None && head.LockedBy == "j_sebo_b", "a head drag that would lean a locked back bone runs without IK");

        // Every bone locked in turn: a move either runs without IK or leaves that bone's own pose as it was.
        foreach (var (dragged, move) in new[] { ("j_kosi", new Vector3(0, -0.15f, 0.05f)), ("j_kao", new Vector3(0, -0.02f, 0.12f)), ("j_te_l", new Vector3(-0.05f, 0.04f, 0.12f)) })
            for (var b = 0; b < pose.Length; b++)
            {
                var name = skeleton.Bones[b].Name;
                if (name == dragged)
                    continue;
                var drag = Locked(dragged, true, false, name);
                Assertions.Require(drag.Moves == IkMove.None || Kept(drag.Move(pose, move, 0), name), $"dragging {dragged} with {name} locked leaves {name}'s own pose alone");
            }

        var twist = Locked("j_kao", false, true, "j_kubi");
        var axis = Vector3.Transform(Vector3.UnitX, pose[at("j_kao")].Rotation);
        var asked = Quaternion.CreateFromAxisAngle(axis, 60 * MathF.PI / 180);
        var turned = twist.Turn(pose, asked);
        Assertions.Check(Kept(turned, "j_kubi") && twist.Last!.Solver.Contains("alone", StringComparison.Ordinal) && twist.Last.AngleShort < 0.1f,
            "a head twist past its range with the neck locked turns the head alone, all the way");
        var free = Locked("j_kao", false, true).Turn(pose, asked);
        Assertions.Check(!Kept(free, "j_kubi"), "unlocked, the neck takes part of it");

        var hand = Locked("j_te_l", false, true, "j_ude_b_l", "n_hte_l");
        var handAxis = Vector3.Transform(Vector3.UnitX, pose[at("j_te_l")].Rotation);
        var rolled = hand.Turn(pose, Quaternion.CreateFromAxisAngle(handAxis, 150 * MathF.PI / 180));
        Assertions.Check(Kept(rolled, "j_ude_b_l") && Kept(rolled, "n_hte_l"), "a hand twist leaves a locked forearm and a locked wrist helper as they were");
        var helperOnly = Locked("j_te_l", false, true, "n_hte_l").Turn(pose, Quaternion.CreateFromAxisAngle(handAxis, 40 * MathF.PI / 180));
        Assertions.Check(Kept(helperOnly, "n_hte_l"), "a locked wrist helper doesn't roll with the hand");
    }

    /// <summary>
    /// A forearm dragged round in a wide circle: the hand keeps its place and turn, the shoulder and wrist stay in their ranges, nothing outside the
    /// arm changes, and back at the start the pose is the start's. Its mirror twin swings as its mirror.
    /// </summary>
    static void AForearmDragSwingsTheElbow()
    {
        var (skeleton, pose, at) = Setup(gameLeft: true);
        var (fore, hand, twin) = (at("j_ude_b_l"), at("j_te_l"), at("j_ude_b_r"));
        var arm = ArmBones.AtForearm(skeleton, "j_ude_b_l")!;
        var ik = Drag(skeleton, at, "j_ude_b_l", true, false);
        Assertions.Check(ik.Moves == IkMove.Elbow && ik.Touches.SequenceEqual(new[] { at("j_ude_a_l"), hand, at("n_hte_l") }.Order()) && ik.Guarded.IsEmpty,
            "a forearm drags with the elbow's solve, which turns the upper arm, the hand and the wrist helper");
        var most = Strain(pose);
        var inArm = new[] { "j_ude_a_l", "j_ude_b_l", "j_te_l", "n_hte_l" }.Select(at).ToHashSet();
        var (far, handOff, handTurned, past, others) = (0f, 0f, 0f, 0f, true);
        MotionTransform[] target = pose;
        for (var step = 1; step <= 120; step++)
        {
            var angle = step * 3 * MathF.PI / 180;
            target = ik.Move(pose, new Vector3(0, .2f * MathF.Sin(angle), .2f * (1 - MathF.Cos(angle))), 0);
            far = MathF.Max(far, Vector3.Distance(target[fore].Position, pose[fore].Position));
            handOff = MathF.Max(handOff, Vector3.Distance(target[hand].Position, pose[hand].Position));
            handTurned = MathF.Max(handTurned, 1 - MathF.Abs(Quaternion.Dot(Quaternion.Normalize(target[hand].Rotation), Quaternion.Normalize(pose[hand].Rotation))));
            past = MathF.Max(past, Strain(target) - MathF.Max(1, most));
            others &= Enumerable.Range(0, pose.Length).All(b => inArm.Contains(b) || target[b] == pose[b]);
        }
        Assertions.Check(far > .02f && handOff < 1e-4f && handTurned < 1e-6f, $"the elbow swings ({far * 100:F1} cm) and the hand stays ({handOff * 1000:F3} mm)");
        Assertions.Check(past < .01f, $"the shoulder and wrist stay in their ranges ({past:F3} past)");
        Assertions.Check(others, "every bone outside the arm comes back bit for bit");
        Assertions.Check(Vector3.Distance(target[fore].Position, pose[fore].Position) < .001f, "back at the start the elbow is where it was");
        Assertions.Check(ik.Move(pose, Vector3.Zero, 0).SequenceEqual(pose), "a drag that hasn't moved is its start pose");
        Assertions.Check(ik.Last is { Solver: "elbow" } && !ik.Reached && PoseChange.Carried(IkMove.Elbow), "it isn't a limb's reach: the Bend slider is none of it");

        var move = new Vector3(0, .03f, -.04f);
        var other = Drag(skeleton, at, "j_ude_b_r", true, false);
        Assertions.Check(PoseMirror.TwinMoves(ik.Moves, other.Moves) && PoseMirror.TwinSolvesApart(fore, ik.Touches, twin, other.Touches), "the two elbows swing apart from each other");
        var both = other.MoveTo(Drag(skeleton, at, "j_ude_b_l", true, false).Move(pose, move, 0), PoseMirror.TwinAim(skeleton, pose, fore, twin, move, MirrorMode.Mirror), 0);
        Assertions.Check(PoseFixture.Near(both[twin].Position, MotionMirror.Position(both[fore].Position), 1e-3f) && Vector3.Distance(both[fore].Position, pose[fore].Position) > .005f,
            "with Mirror the twin elbow is the mirror of the dragged one");

        var locked = new IkDrag(skeleton, fore, [fore], ["j_ude_b_l"], new DragHolds(), true, false, b => b == hand);
        Assertions.Check(locked.Moves == IkMove.None && locked.LockedBy == "j_te_l", "with the hand locked it runs without IK, naming the bone");
        Assertions.Check(PoseIk.Choose(skeleton, "j_ude_b_l", true) is { Drags: true, Bends: false, Arms: false, Contacts: false, Holds: DragHold.None }, "the row offers a hand's boxes for no forearm");

        float Strain(MotionTransform[] posed) => Ape.ArmLimits.Keep(arm.Angles(Ape.Posing.ArmTurns.Of(arm, posed))) is var strain ? MathF.Max(strain.Shoulder, strain.Wrist) : 0;
    }

    static void ChoiceRules()
    {
        var (skeleton, _, _) = Setup();
        var hara = PoseIk.Choose(skeleton, "n_hara", true);
        Assertions.Check(hara.Ik && hara.IkEnabled && !hara.Drags && hara.Tip.Contains("whole actor"), "the body turns with IK but doesn't drag");
        Assertions.Check(!PoseIk.Choose(skeleton, "n_root", true).Drags, "the root doesn't drag");
        Assertions.Check(PoseIk.Choose(skeleton, "j_kosi", true) is { Drags: true, Holds: DragHold.Hips, Bends: false }, "the hips drag and hold");
        Assertions.Check(PoseIk.Choose(skeleton, "j_kao", true) is { Drags: true, Holds: DragHold.Head }, "the head drags and holds");
        Assertions.Check(PoseIk.Choose(skeleton, "j_sebo_b", true) is { Drags: true, Holds: DragHold.Head }, "a back bone drags as the head does");
        Assertions.Check(PoseIk.Choose(skeleton, "j_te_l", true) is { Drags: true, Holds: DragHold.None, Bends: true }, "a hand drags and bends");
        Assertions.Check(PoseIk.Choose(skeleton, "j_te_l", false) is { Ik: false, Drags: false, IkEnabled: true, Tip: PoseIk.OffTip }, "the box off: no IK, and the tip says so");
        Assertions.Check(PoseIk.Choose(null, "j_te_l", true) is { Ik: false, IkEnabled: false, Tip: PoseIk.NoReference }, "no reference pose: no IK");

        string[] names = ["j_kao", "j_f_face", "j_f_ago", "j_f_bero_01", "j_f_bero_02", "j_f_bero_03"];
        short[] parents = [-1, 0, 1, 2, 3, 4];
        var reference = names.Select((_, i) => new MotionTransform(i == 0 ? Vector3.Zero : new Vector3(0.02f, 0, 0), Quaternion.Identity, Vector3.One)).ToArray();
        var face = PartialSkeleton.Build(1, new PartialIdentity(2, 0x200, names.Length), "face.sklb", names, parents, 15, 0, reference).Description!;
        Assertions.Check(PoseIk.Choose(face, "j_f_face", true) is { IkEnabled: false, Drags: false }, "a face bone with nothing above it has no IK");
        Assertions.Check(PoseIk.Choose(face, "j_f_bero_03", true) is { Drags: true, Bends: false }, "the tongue drags");
        var tongue = new IkDrag(face, 5, [5], ["j_f_bero_03"], new DragHolds(), true, false);
        Assertions.Check(tongue.Moves == IkMove.Tongue, "with the tongue's sliding solve");
    }

    /// <summary>A drag's aim is the bone's place in the pose handed over plus the whole move since the drag began; steps add up, solves don't drift.</summary>
    static void AimAccumulates()
    {
        var start = Matrix4x4.CreateFromQuaternion(Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.4f)) * Matrix4x4.CreateTranslation(0.5f, 1.1f, 0);
        var now = start;
        foreach (var step in new[] { new Vector3(0.01f, 0, 0), new Vector3(0, 0.02f, 0), new Vector3(0, 0, -0.03f) })
            now *= Matrix4x4.CreateTranslation(step);
        var total = PoseChange.Between(start, now);
        Assertions.Check(Vector3.Distance(total.Move, new Vector3(0.01f, 0.02f, -0.03f)) < 1e-5f && !total.Turns, "the change since the start is the steps' sum");

        var (skeleton, pose, at) = Setup();
        var ik = Drag(skeleton, at, "j_te_l", true, false);
        ik.Move(pose, new Vector3(0.05f, 0, 0), 0);
        var again = ik.Move(pose, total.Move, 0);
        var fresh = Drag(skeleton, at, "j_te_l", true, false).Move(pose, total.Move, 0);
        Assertions.Check(ik.Last!.Aim == pose[at("j_te_l")].Position + total.Move, "the aim is the pose's hand plus the move");
        Assertions.Check(Enumerable.Range(0, pose.Length).All(b => again[b] == fresh[b]), "a solve after another is the same as a first one: no drift");
    }
}
