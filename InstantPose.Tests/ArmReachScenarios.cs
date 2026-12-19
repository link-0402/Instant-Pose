using System.Diagnostics;
using System.Numerics;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// Whole-arm reach (<see cref="ArmReachSolver"/>, <see cref="IkMove.ArmReach"/>) on the IK tests' synthetic body: the box and its routing, aims the
/// arm reaches leaving the back and the clavicle bit for bit, aims past it gaining reach within the budgets and the ranges (a joint that began past
/// its range taken in), the wrist in range, the forearm kept out of the torso on a cross-body reach, Hold head, locks, a smooth drag, Reach to with
/// the box as one undo step, and the solve's time.
/// </summary>
internal static class ArmReachScenarios
{
    public static void Run()
    {
        Scenarios.Run(ChoiceAndRouting);
        Scenarios.Run(InsideReachLeavesBackAlone);
        Scenarios.Run(JustPastReachUsesTheClavicle);
        Scenarios.Run(BeyondReachGainsWithinCaps);
        Scenarios.Run(StartedPastRangeIsTaken);
        Scenarios.Run(CrossBodyStaysOutOfTorso);
        Scenarios.Run(HoldHeadKeepsFacing);
        Scenarios.Run(LocksFallBack);
        Scenarios.Run(TwinReachesItsAim);
        Scenarios.Run(NearAimKeepsPlain);
        Scenarios.Run(HeadShareSplits);
        Scenarios.Run(RightHand);
        Scenarios.Run(GameLeftFrames);
        Scenarios.Run(SmoothAlongADrag);
        Scenarios.Run(HandoverWithoutKinks);
        Scenarios.Run(ReachToWithWholeArm);
        Scenarios.Run(SolveTime);
    }

    static readonly PartialKey Key = new(201, SkeletonSlot.Body, 0);

    static readonly string[] Back = ["j_sebo_a", "j_sebo_b", "j_sebo_c", "j_sako_l"];

    // Aims (model space) past the left arm's reach: out to the side, ahead, high, low and ahead, across.
    static readonly Vector3[] Far =
    [
        new(0.75f, 1.3f, 0.2f), new(0.4f, 1.25f, 0.65f), new(0.35f, 1.95f, 0.25f), new(0.3f, 0.75f, 0.5f), new(0.05f, 1.35f, 0.62f),
    ];

    static DragHolds Whole(bool head = true) => new() { WholeArm = true, ArmHoldsHead = head };

    static IkDrag Drag(SkeletonDescription skeleton, Func<string, int> at, DragHolds holds, string bone = "j_te_l", Func<int, bool>? locked = null) =>
        new(skeleton, at(bone), [at(bone)], [bone], holds, true, false, locked);

    /// <summary>How far a bone's local turn moved between two poses (model space), in degrees.</summary>
    static float Turned(SkeletonDescription skeleton, MotionTransform[] from, MotionTransform[] to, int bone)
    {
        var (a, b) = (MotionMath.LocalSpace(skeleton, from)[bone].Rotation, MotionMath.LocalSpace(skeleton, to)[bone].Rotation);
        var dot = MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b)));
        return 2 * MathF.Acos(Math.Clamp(dot, 0f, 1f)) * 180 / MathF.PI;
    }

    /// <summary>How many degrees a bone is past its range in <paramref name="pose"/>, the range taking in where <paramref name="start"/> has it.</summary>
    static float Past(SkeletonDescription skeleton, MotionTransform[] start, MotionTransform[] pose, int bone)
    {
        var rest = skeleton.Bones[bone].Reference.Rotation;
        return JointLimits.Excess(JointLimits.For(skeleton, bone)!.Value, JointLimits.Angles(rest, MotionMath.LocalSpace(skeleton, pose)[bone].Rotation),
            JointLimits.Angles(rest, MotionMath.LocalSpace(skeleton, start)[bone].Rotation));
    }

    static bool SameLocals(SkeletonDescription skeleton, MotionTransform[] a, MotionTransform[] b, IEnumerable<int> bones)
    {
        var (la, lb) = (MotionMath.LocalSpace(skeleton, a), MotionMath.LocalSpace(skeleton, b));
        return bones.All(bone => la[bone] == lb[bone]);
    }

    /// <summary>How deep, at worst, the upper arm's middle, the elbow and the forearm's first half sink into the torso in <paramref name="pose"/>, in metres.</summary>
    static float Sunk(ArmChain arm, MotionTransform[] pose)
    {
        var worst = 0f;
        foreach (var (from, to, t) in new[] { (arm.Upper, arm.Forearm, .5f), (arm.Upper, arm.Forearm, 1f), (arm.Forearm, arm.Hand, .25f), (arm.Forearm, arm.Hand, .5f) })
            worst = MathF.Max(worst, arm.Body!.Depth(0, Vector3.Lerp(pose[from].Position, pose[to].Position, t), arm.Body.Arm, pose));
        return worst;
    }

    static void ChoiceAndRouting()
    {
        var (skeleton, _, at) = IkScenarios.Setup();
        Assertions.Check(PoseIk.Choose(skeleton, "j_te_l", true) is { Arms: true, Bends: true } && PoseIk.Choose(skeleton, "j_te_r", true).Arms,
            "a hand's drag shows the Whole arm box");
        Assertions.Check(!PoseIk.Choose(skeleton, "j_asi_d_l", true).Arms && !PoseIk.Choose(skeleton, "j_kosi", true).Arms && !PoseIk.Choose(skeleton, "j_te_l", false).Arms,
            "a foot, the hips and a hand with IK off don't");
        Assertions.Check(new DragHolds() is { WholeArm: false, ArmHoldsHead: true }, "the box starts off, Hold head ticked");
        Assertions.Check(Drag(skeleton, at, new DragHolds()).Moves == IkMove.Reach, "with the box off a hand drags with the limb solve");
        var whole = Drag(skeleton, at, Whole());
        Assertions.Check(whole.Moves == IkMove.ArmReach, "with it on, with the whole arm");
        string[] touched = ["j_sebo_a", "j_sebo_b", "j_sebo_c", "j_sako_l", "j_ude_a_l", "j_ude_b_l", "j_te_l", "n_hte_l", "j_kubi", "j_kao"];
        Assertions.Check(whole.Touches.Select(b => skeleton.Bones[b].Name).Order().SequenceEqual(touched.Order()),
            $"it may turn the back, the clavicle, the arm, the wrist helper, the neck and the head ({string.Join(", ", whole.Touches.Select(b => skeleton.Bones[b].Name))})");
        Assertions.Check(!Drag(skeleton, at, Whole(head: false)).Touches.Any(b => skeleton.Bones[b].Name is "j_kubi" or "j_kao"), "with Hold head off, not the neck or the head");
        Assertions.Check(Drag(skeleton, at, Whole(), "j_asi_d_l").Moves == IkMove.Reach && Drag(skeleton, at, Whole(), "j_kao").Moves == IkMove.Head,
            "the box leaves a foot's and the head's drags as they were");
        Assertions.Check(PoseChange.Carried(IkMove.ArmReach), "its move is taken into the parent's frame under a gaze, as a reach's is");
    }

    static void InsideReachLeavesBackAlone()
    {
        var (skeleton, pose, at) = IkScenarios.Setup();
        var others = Enumerable.Range(0, pose.Length).ToArray();
        foreach (var move in new[] { new Vector3(-0.05f, 0.04f, 0.12f), new Vector3(0.45f, 1.15f, 0.2f) - pose[at("j_te_l")].Position, new Vector3(0.1f, 0.2f, 0.15f), new Vector3(-0.1f, 0.05f, 0.1f) })
        {
            var plain = Drag(skeleton, at, new DragHolds()).Move(pose, move, 0);
            var ik = Drag(skeleton, at, Whole());
            var whole = ik.Move(pose, move, 0);
            Assertions.Check(ik.Last is { Solver: "whole arm: limb" } last && last.Miss <= ArmReachSolver.Reached, $"an aim {move} within reach is the limb's ({ik.Last?.Solver}, miss {ik.Last?.Miss * 1000:F2} mm)");
            Assertions.Check(others.All(b => whole[b] == plain[b]), "the pose is the plain drag's bit for bit");
            Assertions.Check(SameLocals(skeleton, pose, whole, Back.Select(at)), "the back and the clavicle keep their turns bit for bit");
        }
    }

    /// <summary>An aim a little past the arm's reach: the clavicle covers it, the back stays.</summary>
    static void JustPastReachUsesTheClavicle()
    {
        var (skeleton, pose, at) = IkScenarios.Setup();
        var shoulder = pose[at("j_ude_a_l")].Position;
        var reach = Vector3.Distance(shoulder, pose[at("j_ude_b_l")].Position) + Vector3.Distance(pose[at("j_ude_b_l")].Position, pose[at("j_te_l")].Position);
        var aim = shoulder + Vector3.Normalize(new Vector3(0.3f, -0.1f, 1)) * (reach + 0.015f);
        var plain = Drag(skeleton, at, new DragHolds());
        plain.Move(pose, aim - pose[at("j_te_l")].Position, 0);
        var ik = Drag(skeleton, at, Whole());
        var whole = ik.Move(pose, aim - pose[at("j_te_l")].Position, 0);
        Assertions.Check(plain.Last!.Miss > 0.01f && ik.Last!.Miss < 1e-3f,
            $"1.5 cm past the arm's reach, the plain drag stops short ({plain.Last.Miss * 100:F1} cm) and the whole arm reaches ({ik.Last!.Miss * 1000:F2} mm)");
        Assertions.Check(ik.Last.Solver == "whole arm: clavicle" && Turned(skeleton, pose, whole, at("j_sako_l")) > 0.5f, $"the clavicle helped ({ik.Last.Solver})");
        Assertions.Check(SameLocals(skeleton, pose, whole, Back.Take(3).Select(at)), "the back keeps its turns bit for bit");
    }

    static void BeyondReachGainsWithinCaps()
    {
        var (skeleton, pose, at) = IkScenarios.Setup();
        var hand = at("j_te_l");
        float Length(MotionTransform[] p, string a, string b) => Vector3.Distance(p[at(a)].Position, p[at(b)].Position);
        var gains = new List<float>();
        foreach (var aim in Far)
        {
            var plainIk = Drag(skeleton, at, new DragHolds());
            var plain = plainIk.Move(pose, aim - pose[hand].Position, 0);
            var ik = Drag(skeleton, at, Whole());
            var whole = ik.Move(pose, aim - pose[hand].Position, 0);
            var (before, after) = (plainIk.Last!.Miss, ik.Last!.Miss);
            gains.Add(before - after);
            Console.WriteLine($"  whole arm to {aim}: plain {before * 100:F1} cm short, whole arm {after * 100:F1} cm short, gain {(before - after) * 100:F1} cm ({ik.Last.Solver})");
            Assertions.Check(after <= before + 1e-4f, $"the whole arm never ends farther than the plain drag ({after:F3} against {before:F3} m)");
            Assertions.Check(MathF.Abs(after - Vector3.Distance(whole[hand].Position, aim)) < 1e-5f, "the report's miss is the hand's true distance from the aim");
            foreach (var (bone, budget) in new[] { ("j_sebo_a", 15f), ("j_sebo_b", 12f), ("j_sebo_c", 12f), ("j_sako_l", 20f) })
                Assertions.Check(Turned(skeleton, pose, whole, at(bone)) <= budget + 0.05f, $"{bone} turns within its {budget}° budget ({Turned(skeleton, pose, whole, at(bone)):F2}°)");
            foreach (var bone in new[] { "j_sebo_a", "j_sebo_b", "j_sebo_c", "j_sako_l", "j_te_l", "j_kubi", "j_kao" })
                Assertions.Check(Past(skeleton, pose, whole, at(bone)) < 0.05f, $"{bone} stays in its range ({Past(skeleton, pose, whole, at(bone)):F3}° past)");
            Assertions.Check(Past(skeleton, pose, whole, at("j_ude_a_l")) <= Past(skeleton, pose, plain, at("j_ude_a_l")) + 0.05f,
                "the upper arm goes no farther past its range than the plain drag puts it");
            Assertions.Check(MathF.Abs(Length(whole, "j_ude_a_l", "j_ude_b_l") - Length(pose, "j_ude_a_l", "j_ude_b_l")) < 1e-4f &&
                             MathF.Abs(Length(whole, "j_ude_b_l", "j_te_l") - Length(pose, "j_ude_b_l", "j_te_l")) < 1e-4f &&
                             MathF.Abs(Length(whole, "j_sako_l", "j_ude_a_l") - Length(pose, "j_sako_l", "j_ude_a_l")) < 1e-4f, "every bone keeps its length");
            var (before0, after0) = (MotionMath.LocalSpace(skeleton, pose), MotionMath.LocalSpace(skeleton, whole));
            Assertions.Check(new[] { "j_kosi", "j_asi_a_l", "j_asi_a_r", "j_sako_r", "j_ude_a_r", "j_ude_b_r", "j_te_r" }.Select(at)
                    .All(b => PoseFixture.Near(before0[b].Rotation, after0[b].Rotation, 1e-5f) && PoseFixture.Near(before0[b].Position, after0[b].Position)),
                "the hips, the legs and the other arm keep their turns");
        }
        var mean = gains.Average();
        Assertions.Check(gains.All(gain => gain > 0.02f) && mean > 0.06f, $"the whole arm gains reach past the plain drag on every aim (mean {mean * 100:F1} cm, least {gains.Min() * 100:F1} cm)");
    }

    /// <summary>A back bone and the clavicle that began past their ranges are never pushed farther out, nor pulled back in by force.</summary>
    static void StartedPastRangeIsTaken()
    {
        var (skeleton, rest, at) = IkScenarios.Setup();
        var pose = NaturalScenarios.Posed(skeleton, (at("j_sebo_b"), new(-35, 0, 10)), (at("j_sako_l"), new(36, 0, 5)));
        Assertions.Require(Past(skeleton, rest, pose, at("j_sebo_b")) > 5 && Past(skeleton, rest, pose, at("j_sako_l")) > 5, "the start pose has the back and the clavicle twisted past their ranges");
        var hand = at("j_te_l");
        foreach (var aim in Far)
        {
            var ik = Drag(skeleton, at, Whole());
            var whole = ik.Move(pose, aim - pose[hand].Position, 0);
            foreach (var bone in Back)
                Assertions.Check(Past(skeleton, pose, whole, at(bone)) < 0.05f, $"{bone} goes no farther past its range than it began ({Past(skeleton, pose, whole, at(bone)):F3}°, {ik.Last!.Solver})");
        }
    }

    static void CrossBodyStaysOutOfTorso()
    {
        var (skeleton, pose, at) = IkScenarios.Setup();
        var arm = ArmReachSolver.Chain(skeleton, "j_te_l")!;
        var hand = at("j_te_l");
        // The first cross-body aim in front of the chest that the plain drag reaches with its forearm through the torso.
        Vector3? found = null;
        MotionTransform[] plain = [];
        for (var x = 0.05f; x >= -0.2f && found == null; x -= 0.025f)
            for (var z = 0.1f; z <= 0.22f && found == null; z += 0.02f)
                for (var y = 1.15f; y <= 1.4f && found == null; y += 0.05f)
                {
                    var aim = new Vector3(x, y, z);
                    var ik = Drag(skeleton, at, new DragHolds());
                    var target = ik.Move(pose, aim - pose[hand].Position, 0);
                    if (ik.Last!.Miss < 1e-3f && Sunk(arm, target) > 0.01f)
                        (found, plain) = (aim, target);
                }
        Assertions.Require(found != null, "an aim across the chest that the plain drag reaches through the torso");
        if (found is not { } across)
            return;
        var whole = Drag(skeleton, at, Whole());
        var solved = whole.Move(pose, across - pose[hand].Position, 0);
        Console.WriteLine($"  cross-body aim {across}: plain sinks {Sunk(arm, plain) * 1000:F1} mm, whole arm {Sunk(arm, solved) * 1000:F1} mm ({whole.Last!.Solver})");
        Assertions.Check(Sunk(arm, solved) < 0.002f, $"the whole arm keeps the forearm out of the torso ({Sunk(arm, solved) * 1000:F1} mm in, plain {Sunk(arm, plain) * 1000:F1} mm)");
        Assertions.Check(whole.Last!.Miss < 1e-3f, $"and the hand still reaches ({whole.Last.Miss * 1000:F2} mm)");
        Assertions.Check(whole.Last.Solver == "whole arm: arm" && SameLocals(skeleton, pose, solved, Back.Select(at)), "the arm alone does it: the back and the clavicle stay");
        Assertions.Check(Past(skeleton, pose, solved, at("j_te_l")) < 0.05f, "the wrist stays in its range");
    }

    static void HoldHeadKeepsFacing()
    {
        var (skeleton, pose, at) = IkScenarios.Setup();
        var (hand, head) = (at("j_te_l"), at("j_kao"));
        static float Between(Quaternion a, Quaternion b) => 2 * MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))), 0, 1)) * 180 / MathF.PI;
        var aim = Far[1];
        var held = Drag(skeleton, at, Whole());
        var kept = held.Move(pose, aim - pose[hand].Position, 0);
        var free = Drag(skeleton, at, Whole(head: false)).Move(pose, aim - pose[hand].Position, 0);
        Assertions.Require(held.Last!.Solver == "whole arm: back", $"the aim needs the back ({held.Last.Solver})");
        Assertions.Check(Between(free[head].Rotation, pose[head].Rotation) > 2, $"with Hold head off the head turns with the back ({Between(free[head].Rotation, pose[head].Rotation):F1}°)");
        Assertions.Check(Between(kept[head].Rotation, pose[head].Rotation) < 0.1f, $"with it on the head keeps its facing ({Between(kept[head].Rotation, pose[head].Rotation):F2}° off)");
        Assertions.Check(Past(skeleton, pose, kept, head) < 0.05f && Past(skeleton, pose, kept, at("j_kubi")) < 0.05f, "the head and the neck stay in their ranges");
        Assertions.Check(Vector3.Distance(kept[hand].Position, free[hand].Position) < 1e-4f, "holding the head doesn't move the hand");
        var (neckTurn, headTurn) = (Turned(skeleton, pose, kept, at("j_kubi")), Turned(skeleton, pose, kept, head));
        Assertions.Check(headTurn > 0.05f && neckTurn > headTurn, $"the neck takes the most of the turn back, the head its share ({neckTurn:F2}° and {headTurn:F2}°)");
    }

    static void LocksFallBack()
    {
        var (skeleton, pose, at) = IkScenarios.Setup();
        Func<int, bool> Locks(params string[] names) => b => names.Contains(skeleton.Bones[b].Name);
        var spine = Drag(skeleton, at, Whole(), locked: Locks("j_sebo_b"));
        Assertions.Check(spine.Moves == IkMove.Reach && spine.LockedBy == null, "a locked back bone leaves the hand its plain limb drag");
        Assertions.Check(spine.ArmLock == new ArmLockRule("j_sebo_b", false) && IkDrag.ArmLockIn(skeleton, "j_te_l", Whole(), ["j_te_l"], Locks("j_sebo_b")) == spine.ArmLock,
            $"and names the lock that cut the whole arm, for the row's tip ({spine.ArmLock})");
        Assertions.Check(IkDrag.LockedIn(skeleton, "j_te_l", Whole(), ["j_te_l"], Locks("j_sebo_b")) == null, "the IK row names no lock against IK itself");
        var target = spine.Move(pose, Far[0] - pose[at("j_te_l")].Position, 0);
        Assertions.Check(SameLocals(skeleton, pose, target, [at("j_sebo_b")]), "the locked bone keeps its pose");
        var forearm = Drag(skeleton, at, Whole(), locked: Locks("j_ude_b_l"));
        Assertions.Check(forearm.Moves == IkMove.None && forearm.LockedBy == "j_ude_b_l", "a locked forearm still runs without IK, naming the bone");
        foreach (var held in new[] { "j_kao", "j_kubi" })
        {
            var headless = Drag(skeleton, at, Whole(), locked: Locks(held));
            Assertions.Check(headless.Moves == IkMove.ArmReach && !headless.Touches.Any(b => skeleton.Bones[b].Name is "j_kubi" or "j_kao") &&
                             headless.ArmLock == new ArmLockRule(held, true),
                $"a locked {held} drops only Hold head: the shoulder and back still help ({headless.Moves}, {headless.ArmLock})");
            var leaned = headless.Move(pose, Far[1] - pose[at("j_te_l")].Position, 0);
            var (before, after) = (MotionMath.LocalSpace(skeleton, pose)[at(held)], MotionMath.LocalSpace(skeleton, leaned)[at(held)]);
            Assertions.Check(headless.Last!.Solver == "whole arm: back" && PoseFixture.Near(before.Rotation, after.Rotation, 1e-5f),
                $"the back leans and the locked bone keeps its turn ({headless.Last.Solver})");
        }
        Assertions.Check(Drag(skeleton, at, Whole(head: false), locked: Locks("j_kao")) is { Moves: IkMove.ArmReach, ArmLock: null }, "with Hold head off a locked head cuts nothing");
        Assertions.Check(Drag(skeleton, at, Whole(), locked: Locks("j_kao", "j_sebo_a")) is { Moves: IkMove.Reach, ArmLock: { Bone: "j_sebo_a", HeadOnly: false } },
            "a locked head and a locked back bone: the limb alone, the back bone named");
        Assertions.Check(Drag(skeleton, at, Whole(), locked: Locks("j_te_r")) is { Moves: IkMove.ArmReach, ArmLock: null } &&
                         IkDrag.ArmLockIn(skeleton, "j_te_l", Whole(), ["j_te_l"], Locks("j_te_r")) == null, "a lock elsewhere leaves it, no tip");
        Assertions.Check(IkDrag.ArmLockIn(skeleton, "j_te_l", new DragHolds(), ["j_te_l"], Locks("j_sebo_b")) == null, "with the box off, no tip");
    }

    /// <summary>
    /// Mirror on with Whole arm, on a pose whose arms aren't alike: the twin reaches with its limb alone (two leans would share the back), on the
    /// pose the primary's lean left, and lands on its mirrored aim within 1 mm, the aim within its reach and past the primary's.
    /// </summary>
    static void TwinReachesItsAim()
    {
        var (skeleton, rest, at) = IkScenarios.Setup();
        var (hand, twin) = (at("j_te_l"), at("j_te_r"));
        // The right arm bent, its hand before the chest; the left as at rest.
        var pose = Drag(skeleton, at, new DragHolds(), "j_te_r").MoveTo(rest, new Vector3(-0.3f, 1.2f, 0.15f), 0);
        var shoulder = pose[at("j_ude_a_l")].Position;
        var reach = Vector3.Distance(shoulder, pose[at("j_ude_b_l")].Position) + Vector3.Distance(pose[at("j_ude_b_l")].Position, pose[hand].Position);
        var past = shoulder + Vector3.Normalize(pose[hand].Position - shoulder) * (reach + 0.04f) - pose[hand].Position;
        Assertions.Check(!PoseMirror.TwinSolvesApart(hand, Drag(skeleton, at, Whole()).Touches, twin, Drag(skeleton, at, Whole(), "j_te_r").Touches),
            "two whole-arm solves would share the back");
        foreach (var (move, name) in new[] { (new Vector3(-0.05f, 0.08f, 0.12f), "within reach"), (past, "4 cm past reach") })
        {
            var primary = Drag(skeleton, at, Whole());
            var other = new IkDrag(skeleton, twin, [twin], ["j_te_l"], Whole(), true, false, limbOnly: true);
            Assertions.Check(other.Moves == IkMove.Reach && PoseMirror.TwinMoves(primary.Moves, other.Moves) &&
                             PoseMirror.TwinSolvesApart(hand, primary.Touches, twin, other.Touches), "the twin, limb only, solves apart from the whole arm");
            var target = primary.Move(pose, move, 0);
            var aim = PoseMirror.TwinAim(skeleton, pose, hand, twin, move, MirrorMode.Mirror);
            var both = other.MoveTo(target, aim, 0);
            var twinShoulder = target[at("j_ude_a_r")].Position;
            Assertions.Require(Vector3.Distance(twinShoulder, aim) < reach - 0.02f, $"{name}: the twin's aim is within its reach from the leaned shoulder");
            Assertions.Check(Vector3.Distance(both[twin].Position, aim) < 1e-3f && other.Last!.Miss < 1e-3f,
                $"{name} ({primary.Last!.Solver}): the twin hand lands on its mirrored aim ({Vector3.Distance(both[twin].Position, aim) * 1000:F2} mm off)");
            Assertions.Check(Vector3.Distance(both[hand].Position, target[hand].Position) < 1e-5f && primary.Last.Miss < 1e-3f, $"{name}: the primary hand stays on its aim");
        }
    }

    /// <summary>An aim too near the shoulder for the elbow to fold to (a hand on its own collarbone): the plain limb's answer, the clavicle and back left alone.</summary>
    static void NearAimKeepsPlain()
    {
        var (skeleton, pose, at) = IkScenarios.Setup();
        var hand = at("j_te_l");
        var shoulder = pose[at("j_ude_a_l")].Position;
        // Spots on and before the shoulder and the collarbone, those the limb can't fold to.
        var tried = 0;
        foreach (var aim in new[] { new Vector3(-0.02f, 0, 0.08f), new Vector3(-0.08f, -0.02f, 0.06f), new Vector3(0, 0.03f, 0.05f), new Vector3(-0.12f, -0.03f, 0.08f) }.Select(off => shoulder + off))
        {
            var plain = Drag(skeleton, at, new DragHolds());
            var plainPose = plain.Move(pose, aim - pose[hand].Position, 0);
            if (plain.Last!.Miss < 0.01f)
                continue;
            tried++;
            var ik = Drag(skeleton, at, Whole());
            var whole = ik.Move(pose, aim - pose[hand].Position, 0);
            Assertions.Check(ik.Last!.Solver is "whole arm: limb" or "whole arm: arm" && SameLocals(skeleton, pose, whole, Back.Select(at)),
                $"the aim isn't past reach: no clavicle or back ({ik.Last.Solver})");
            Assertions.Check(ik.Last.Solver != "whole arm: limb" || Enumerable.Range(0, pose.Length).All(b => whole[b] == plainPose[b]), "as the limb's, it is the plain drag bit for bit");
        }
        Assertions.Check(tried >= 2, $"spots too near for the limb were tried ({tried})");
    }

    /// <summary>The head's share of a turn back (<see cref="ArmReachSolver.HeadShare"/>): half a turn, a third of a nod, an eighth of a tilt.</summary>
    static void HeadShareSplits()
    {
        static float Degrees(Quaternion q) => 2 * MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Normalize(q).W), 0, 1)) * 180 / MathF.PI;
        foreach (var (axis, share, name) in new[] { (Vector3.UnitY, 1f / 2, "turn"), (Vector3.UnitX, 1f / 3, "nod"), (Vector3.UnitZ, 1f / 8, "tilt") })
        {
            var turn = Quaternion.CreateFromAxisAngle(axis, 36 * MathF.PI / 180);
            var head = ArmReachSolver.HeadShare(turn);
            Assertions.Check(MathF.Abs(Degrees(head) - 36 * share) < 0.01f && Vector3.Cross(new Vector3(head.X, head.Y, head.Z), axis).Length() < 1e-5f,
                $"the head takes {share:F3} of a {name} ({Degrees(head):F2}° of 36°)");
        }
        var mixed = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.4f) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.3f) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.2f);
        var expected = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.2f) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.1f) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.025f);
        Assertions.Check(PoseFixture.Near(ArmReachSolver.HeadShare(mixed), expected, 1e-4f), "a turn, a nod and a tilt together are shared each by its own part");
    }

    /// <summary>The right hand: within reach the limb's, past reach the clavicle and the back help within the budgets and the ranges.</summary>
    static void RightHand()
    {
        var (skeleton, pose, at) = IkScenarios.Setup();
        CheckSide(skeleton, pose, at, "_r", "right hand");
    }

    /// <summary>The left side's frames turned as the game turns them (Y and Z flipped): the left hand's whole arm still keeps every rule.</summary>
    static void GameLeftFrames()
    {
        var (skeleton, pose, at) = IkScenarios.Setup(gameLeft: true);
        Assertions.Require(Vector3.Distance(Vector3.Transform(Vector3.UnitZ, pose[at("j_ude_a_l")].Rotation), Vector3.Transform(Vector3.UnitZ, pose[at("j_ude_a_r")].Rotation) * new Vector3(-1, 1, 1)) > 1,
            "the left upper arm's Z points the other way from the right's mirrored");
        CheckSide(skeleton, pose, at, "_l", "game-framed left hand");
    }

    /// <summary>The checks <see cref="RightHand"/> and <see cref="GameLeftFrames"/> share, on the <paramref name="side"/> hand.</summary>
    static void CheckSide(SkeletonDescription skeleton, MotionTransform[] pose, Func<string, int> at, string side, string name)
    {
        var hand = at("j_te" + side);
        var flip = side == "_r" ? new Vector3(-1, 1, 1) : Vector3.One;
        string[] back = ["j_sebo_a", "j_sebo_b", "j_sebo_c", "j_sako" + side];
        var near = Drag(skeleton, at, Whole(), "j_te" + side);
        var within = near.Move(pose, new Vector3(-0.05f, 0.04f, 0.12f) * flip, 0);
        Assertions.Check(near.Last is { Solver: "whole arm: limb" } && SameLocals(skeleton, pose, within, back.Select(at)), $"{name}: within reach the limb's, the back left alone ({near.Last?.Solver})");
        var gains = new List<float>();
        foreach (var aim in Far.Select(far => far * flip))
        {
            var plain = Drag(skeleton, at, new DragHolds(), "j_te" + side);
            plain.Move(pose, aim - pose[hand].Position, 0);
            var ik = Drag(skeleton, at, Whole(), "j_te" + side);
            var whole = ik.Move(pose, aim - pose[hand].Position, 0);
            gains.Add(plain.Last!.Miss - ik.Last!.Miss);
            foreach (var (bone, budget) in new[] { ("j_sebo_a", 15f), ("j_sebo_b", 12f), ("j_sebo_c", 12f), ("j_sako" + side, 20f) })
                Assertions.Check(Turned(skeleton, pose, whole, at(bone)) <= budget + 0.05f, $"{name}: {bone} within its {budget}° budget ({Turned(skeleton, pose, whole, at(bone)):F2}°)");
            foreach (var bone in new[] { "j_sebo_a", "j_sebo_b", "j_sebo_c", "j_sako" + side, "j_te" + side, "j_kubi", "j_kao" })
                Assertions.Check(Past(skeleton, pose, whole, at(bone)) < 0.05f, $"{name}: {bone} in its range ({Past(skeleton, pose, whole, at(bone)):F3}° past)");
        }
        Console.WriteLine($"  {name}: gains {string.Join(", ", gains.Select(gain => $"{gain * 100:F1}"))} cm");
        Assertions.Check(gains.All(gain => gain > 0.02f), $"{name}: the whole arm gains reach on every aim (least {gains.Min() * 100:F1} cm)");
    }

    /// <summary>A drag from the hand out past reach in 5 mm steps: the hand and every joint move on smoothly through the stages, and a solve repeats bit for bit.</summary>
    static void SmoothAlongADrag()
    {
        var (skeleton, pose, at) = IkScenarios.Setup();
        var hand = at("j_te_l");
        var from = pose[hand].Position;
        var to = new Vector3(0.45f, 1.3f, 0.75f);
        var steps = (int)MathF.Ceiling(Vector3.Distance(from, to) / 0.005f);
        var ik = Drag(skeleton, at, Whole());
        MotionTransform[]? last = null;
        var (jump, turn) = (0f, 0f);
        var stages = new HashSet<string>();
        for (var i = 0; i <= steps; i++)
        {
            var target = ik.Move(pose, Vector3.Lerp(from, to, (float)i / steps) - from, 0);
            stages.Add(ik.Last!.Solver);
            if (last != null)
            {
                jump = MathF.Max(jump, Vector3.Distance(target[hand].Position, last[hand].Position));
                foreach (var bone in Back.Append("j_ude_a_l").Append("j_ude_b_l").Append("j_te_l").Select(at))
                    turn = MathF.Max(turn, Turned(skeleton, last, target, bone));
            }
            last = target;
        }
        Assertions.Check(stages.Count >= 3, $"the drag passes through the stages ({string.Join(", ", stages)})");
        Assertions.Check(jump < 0.0075f, $"the hand never jumps between 5 mm steps ({jump * 1000:F1} mm at most)");
        Assertions.Check(turn < 3, $"no joint turns more than 3° between 5 mm steps ({turn:F2}° at most)");
        var again = Drag(skeleton, at, Whole()).Move(pose, to - from, 0);
        Assertions.Check(Enumerable.Range(0, pose.Length).All(b => again[b] == last![b]), "a fresh drag's solve of the same aim is the same, bit for bit: no drift");
    }

    /// <summary>Reach to as the editor runs it (one Start-mode gesture, one IK drag to the aim) with the box on: farther than the plain arm, one undo step.</summary>
    static void ReachToWithWholeArm()
    {
        var partial = IkScenarios.Partial(out _);
        var skeleton = partial.Description!;
        var aim = new Vector3(0.4f, 1.25f, 0.65f);
        float Run(DragHolds holds, out PoseGestures gestures, out PoseHistory history, out EditStore store, out BoneEdit[] before, out MotionTransform[] final)
        {
            var captures = new PoseCaptures();
            store = new EditStore();
            history = new PoseHistory();
            gestures = new PoseGestures(store, history, captures);
            store.Set(new BoneKey(Key.ObjectIndex, Key.Slot, Key.Partial, "j_asi_d_r"), BoneOffset.Identity with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.3f) });
            before = store.Snapshot;
            var basePose = skeleton.RestModel();
            var start = PoseFixture.Frame(captures, store, partial, basePose, Key).Final;
            var hand = partial.IndexOf("j_te_l");
            Assertions.Require(gestures.Begin(Key, GestureMode.Start), "the reach's gesture begins");
            var ik = new IkDrag(skeleton, hand, [hand], ["j_te_l"], holds, true, false);
            Assertions.Require(gestures.Update(pose => ik.Move(pose, aim - start[hand].Position, 0)), "the reach's update goes through");
            Assertions.Check(gestures.End(), "the reach leaves an undo step");
            final = PoseFixture.Frame(captures, store, partial, basePose, Key).Final;
            Assertions.Check(Vector3.Distance(final[hand].Position, aim) - ik.Last!.Miss is var off && MathF.Abs(off) < 1e-3f, "the writer's hand is where the solve left it");
            return ik.Last.Miss;
        }
        var plainMiss = Run(new DragHolds(), out _, out _, out _, out _, out _);
        var miss = Run(Whole(), out var gestures, out var history, out var store, out var before, out var final);
        Console.WriteLine($"  Reach to {aim}: plain {plainMiss * 100:F1} cm short, whole arm {miss * 100:F1} cm short");
        Assertions.Check(miss < plainMiss - 0.05f, $"with Whole arm the hand gets more than 5 cm nearer ({BoneReach.Result(plainMiss)} against {BoneReach.Result(miss)})");
        Assertions.Check(final[partial.IndexOf("j_sebo_b")] != skeleton.RestModel()[partial.IndexOf("j_sebo_b")], "the back leaned to get there");
        Assertions.Check(history.UndoCount(Key.ObjectIndex) == 1, "one undo step");
        Assertions.Check(gestures.Undo(Key.ObjectIndex) && store.Snapshot.SequenceEqual(before), "an undo restores the edits exactly");
    }

    /// <summary>What a drag frame's solve costs: aims past reach (every stage runs) and within it, timed after a warm-up.</summary>
    static void SolveTime()
    {
        var (skeleton, pose, at) = IkScenarios.Setup();
        var hand = at("j_te_l");
        var random = new Random(3);
        var ik = Drag(skeleton, at, Whole());
        (double Mean, double Worst) Time(Func<Vector3> aims, int count)
        {
            for (var i = 0; i < 20; i++)
                ik.Move(pose, aims() - pose[hand].Position, 0);
            var (total, worst) = (0d, 0d);
            var clock = new Stopwatch();
            for (var i = 0; i < count; i++)
            {
                var aim = aims();
                clock.Restart();
                ik.Move(pose, aim - pose[hand].Position, 0);
                var ms = clock.Elapsed.TotalMilliseconds;
                (total, worst) = (total + ms, Math.Max(worst, ms));
            }
            return (total / count, worst);
        }
        var far = Time(() => Far[random.Next(Far.Length)] + PoseFixture.RandomVector(random, 0.05f), 200);
        var near = Time(() => new Vector3(0.4f, 1.15f, 0.2f) + PoseFixture.RandomVector(random, 0.05f), 200);
        var plain = Drag(skeleton, at, new DragHolds());
        var clock = Stopwatch.StartNew();
        for (var i = 0; i < 200; i++)
            plain.Move(pose, Far[i % Far.Length] - pose[hand].Position, 0);
        var plainMean = clock.Elapsed.TotalMilliseconds / 200;
        Console.WriteLine($"  whole-arm solve (Debug build, whole IkDrag.Move): past reach {far.Mean:F3} ms mean, {far.Worst:F3} ms worst; within reach {near.Mean:F3} ms mean; plain limb {plainMean:F3} ms");
        Assertions.Check(far.Mean < 5, $"a solve past reach takes {far.Mean:F2} ms on average (Debug build)");
    }

    /// <summary>
    /// The aim swept outward past reach in steps of 2.95 cm (an in-game drag's) along several directions: the back's and the clavicle's turn per step
    /// never spikes past about twice its neighbouring steps' (2.5 times, half a degree aside), through the handovers from the limb to the clavicle to
    /// the back; the arm's joints are printed.
    /// </summary>
    static void HandoverWithoutKinks()
    {
        var (skeleton, pose, at) = IkScenarios.Setup();
        var hand = at("j_te_l");
        var shoulder = pose[at("j_ude_a_l")].Position;
        var reach = Vector3.Distance(shoulder, pose[at("j_ude_b_l")].Position) + Vector3.Distance(pose[at("j_ude_b_l")].Position, pose[hand].Position);
        string[] names = ["j_sebo_a", "j_sebo_b", "j_sebo_c", "j_sako_l", "j_ude_a_l", "j_ude_b_l"];
        foreach (var way in new[] { new Vector3(0.3f, -0.1f, 1), new Vector3(1, 0.1f, 0.2f), new Vector3(0.2f, 0.8f, 0.6f), new Vector3(-0.2f, 0, 1) })
        {
            var direction = Vector3.Normalize(way);
            var ik = Drag(skeleton, at, Whole());
            var poses = new List<MotionTransform[]>();
            var stages = new List<string>();
            for (var i = 0; i <= 16; i++)
            {
                poses.Add(ik.Move(pose, shoulder + direction * (reach - 0.06f + 0.0295f * i) - pose[hand].Position, 0));
                stages.Add(ik.Last!.Solver[11..]);
            }
            foreach (var name in names)
            {
                var steps = Enumerable.Range(1, poses.Count - 1).Select(i => Turned(skeleton, poses[i - 1], poses[i], at(name))).ToArray();
                var spikes = Enumerable.Range(0, steps.Length).Where(i =>
                    steps[i] > 2.5f * MathF.Max(i > 0 ? steps[i - 1] : 0, i + 1 < steps.Length ? steps[i + 1] : 0) + 0.5f).ToArray();
                var said = $"{way}: {name} turns smoothly step by step ({string.Join(" ", steps.Select(s => s.ToString("F1")))}°" +
                           (spikes.Length > 0 ? $"; spikes at {string.Join(", ", spikes.Select(s => s + 1))}" : "") + ")";
                // The arm's own joints are printed, not checked: an elbow near straight turns fast for little reach wherever it straightens.
                if (name.StartsWith("j_ude", StringComparison.Ordinal))
                    Console.WriteLine($"  {said}");
                else
                    Assertions.Check(spikes.Length == 0, said);
            }
            Console.WriteLine($"  {way}: stages {string.Join(" ", stages)}");
            // In 2 mm steps up to 6 cm past the arm's reach, which the clavicle and the back cover: the hand stays on the aim, never lagging
            // while the back's share grows and snapping on later.
            var fine = Drag(skeleton, at, Whole());
            var misses = Enumerable.Range(0, 41).Select(i =>
            {
                fine.Move(pose, shoulder + direction * (reach - 0.02f + 0.002f * i) - pose[hand].Position, 0);
                return fine.Last!.Miss;
            }).ToArray();
            Assertions.Check(misses.Max() <= 0.001f, $"{way}: the hand stays on its aim up to 6 cm past reach (worst miss {misses.Max() * 1000:F2} mm)");
        }
    }
}
