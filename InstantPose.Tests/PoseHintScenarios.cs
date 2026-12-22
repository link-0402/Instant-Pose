using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The pose hints (P1): each axis past its range on several bones, the Warn and Bad thresholds and the edge, backwards hinges, the neck and head
/// together, bones the table doesn't list, the order, the wording, Fix on one bone and Fix all through a gesture (one undo step each), the pose the
/// hints read, only edited bones flagged, and the hint book's ignores and its rules for when to check again; the rings' setting.
/// </summary>
internal static class PoseHintScenarios
{
    public static void Run()
    {
        Scenarios.Run(RestAndInRangeHaveNone);
        Scenarios.Run(EachAxisWarnsThenGoesBad);
        Scenarios.Run(EdgeAndThresholds);
        Scenarios.Run(HingesBackwards);
        Scenarios.Run(NeckAndHeadTogether);
        Scenarios.Run(UnlistedBonesNeverFlagged);
        Scenarios.Run(WorstFirst);
        Scenarios.Run(Wording);
        Scenarios.Run(FixedTouchesOnlyItsBone);
        Scenarios.Run(FixedHeadTiltAndLocks);
        Scenarios.Run(FixedKeepsAMargin);
        Scenarios.Run(SwingingBaseCountsForNothing);
        Scenarios.Run(SwingRoomPerAxis);
        Scenarios.Run(SwingReads);
        Scenarios.Run(SwingEdges);
        Scenarios.Run(CoupledSwing);
        Scenarios.Run(SwingFixHolds);
        Scenarios.Run(SwingReadsEveryFrame);
        Scenarios.Run(CheckInSteps);
        Scenarios.Run(FixAndFixAllOneUndoStepEach);
        Scenarios.Run(OnlyEditedBonesFlagged);
        Scenarios.Run(IgnorePerActorUntilCleared);
        Scenarios.Run(WhenToCheckAgain);
        Scenarios.Run(RingsSetting);
    }

    static readonly PartialKey Key = new(201, SkeletonSlot.Body, 0);

    // A wing of a custom skeleton on the upper back: not in the joint table.
    static readonly (string Name, string? Parent, Vector3 At)[] Wing =
    [
        ("j_wing_a_l", "j_sebo_c", new(0.08f, 1.4f, -0.1f)),
        ("j_wing_b_l", "j_wing_a_l", new(0.3f, 1.5f, -0.2f)),
    ];

    static (PartialSkeleton Partial, SkeletonDescription Skeleton, Func<string, int> At) Setup()
    {
        var partial = NaturalScenarios.Partial(Wing);
        return (partial, partial.Description!, name => partial.IndexOf(name));
    }

    static JointLimit Limit(SkeletonDescription skeleton, int bone) => JointLimits.For(skeleton, bone)!.Value;

    static List<PoseHint> Check(SkeletonDescription skeleton, params (int Bone, Vector3 Angles)[] bent) =>
        PoseHints.Check(skeleton, NaturalScenarios.Posed(skeleton, bent));

    static bool Is(PoseHint hint, string bone, HintAxis axis, float degrees, HintSeverity severity, float tolerance = .02f) =>
        hint.Bone == bone && hint.Axis == axis && MathF.Abs(hint.Degrees - degrees) < tolerance && hint.Severity == severity;

    static void RestAndInRangeHaveNone()
    {
        var (_, skeleton, at) = Setup();
        Assertions.Check(PoseHints.Check(skeleton, skeleton.RestModel()).Count == 0, "the rest pose has no hints");
        var bent = Check(skeleton, (at("j_ude_b_l"), new(10, 5, -60)), (at("j_asi_b_l"), new(0, 0, 30)), (at("j_kubi"), new(-20, 15, 10)),
            (at("j_ude_a_l"), new(40, -30, 20)), (at("j_te_l"), new(30, 20, -40)));
        Assertions.Check(bent.Count == 0, "a pose bent inside every range has none");
        Assertions.Check(PoseHints.Check(skeleton, []).Count == 0, "a pose that doesn't fit the skeleton has none");
    }

    /// <summary>For one axis of each of five bones: 5° past is Warn, past max(15°, 0.3 x the range) is Bad, with how far past and the side.</summary>
    static void EachAxisWarnsThenGoesBad()
    {
        var (_, skeleton, at) = Setup();
        var cases = new (string Bone, HintAxis Axis, bool High)[]
        {
            ("j_sako_r", HintAxis.Twist, true),
            ("j_kubi", HintAxis.Side, false),
            ("j_sebo_b", HintAxis.Bend, true),
            ("j_te_l", HintAxis.Twist, false),
            ("j_asi_a_l", HintAxis.Side, true),
        };
        foreach (var (name, axis, high) in cases)
        {
            var bone = at(name);
            var limit = Limit(skeleton, bone);
            var range = axis switch { HintAxis.Twist => limit.Twist, HintAxis.Side => limit.SwingY, _ => limit.SwingZ };
            var bad = PoseHints.BadPast(range.Hi - range.Lo);
            Vector3 Past(float degrees)
            {
                var value = high ? range.Hi + degrees : range.Lo - degrees;
                return axis switch { HintAxis.Twist => new(value, 0, 0), HintAxis.Side => new(0, value, 0), _ => new(0, 0, value) };
            }
            var warn = Check(skeleton, (bone, Past(5)));
            Assertions.Check(warn.Count == 1 && Is(warn[0], name, axis, 5, HintSeverity.Warn) && warn[0].Side == PoseHints.SideOf(name) && !warn[0].Backwards,
                $"{name} {axis} 5° past: one Warn hint of 5° ({(warn.Count > 0 ? warn[0].ToString() : "none")})");
            var worse = Check(skeleton, (bone, Past(bad + 5)));
            Assertions.Check(worse.Count == 1 && Is(worse[0], name, axis, bad + 5, HintSeverity.Bad),
                $"{name} {axis} {bad + 5:F1}° past (Bad from {bad:F1}): one Bad hint ({(worse.Count > 0 ? worse[0].ToString() : "none")})");
        }
        Assertions.Check(PoseHints.SideOf("j_te_l") == MotionSide.Left && PoseHints.SideOf("j_sako_r") == MotionSide.Right && PoseHints.SideOf("j_kubi") == null,
            "the side comes from the name's _l or _r");
    }

    /// <summary>The ranges are read as they are (no Taking: rest is inside every range): on the edge nothing, under half a degree past nothing, then Warn; Bad only past its threshold.</summary>
    static void EdgeAndThresholds()
    {
        var (_, skeleton, at) = Setup();
        var clavicle = at("j_sako_l");
        var twist = Limit(skeleton, clavicle).Twist;
        Assertions.Check(Check(skeleton, (clavicle, new(twist.Hi, 0, 0))).Count == 0, "a joint on its range's edge has no hint");
        Assertions.Check(Check(skeleton, (clavicle, new(twist.Hi + .4f, 0, 0))).Count == 0, "0.4° past is under the half degree a hint needs");
        var just = Check(skeleton, (clavicle, new(twist.Hi + 1, 0, 0)));
        Assertions.Check(just.Count == 1 && Is(just[0], "j_sako_l", HintAxis.Twist, 1, HintSeverity.Warn), "1° past is a Warn");
        var bad = PoseHints.BadPast(twist.Hi - twist.Lo);
        Assertions.Check(MathF.Abs(bad - PoseHints.BadMinimum) < 1e-3f, $"the clavicle's narrow twist ({twist.Hi - twist.Lo}°, 0.3 of it no more than 15°) is Bad past 15° ({bad})");
        var under = Check(skeleton, (clavicle, new(twist.Hi + bad - .2f, 0, 0)));
        var over = Check(skeleton, (clavicle, new(twist.Hi + bad + .2f, 0, 0)));
        Assertions.Check(under.Count == 1 && under[0].Severity == HintSeverity.Warn && over.Count == 1 && over[0].Severity == HintSeverity.Bad,
            "just under the Bad threshold is Warn, just over is Bad");
        var upper = at("j_ude_a_l");
        var wide = Limit(skeleton, upper).Twist;
        Assertions.Check(PoseHints.BadPast(wide.Hi - wide.Lo) > PoseHints.BadMinimum &&
                         MathF.Abs(PoseHints.BadPast(wide.Hi - wide.Lo) - PoseHints.BadShare * (wide.Hi - wide.Lo)) < 1e-3f,
            "a wide range's Bad threshold is 0.3 of its width");
        var bothAxes = Check(skeleton, (clavicle, new(twist.Hi + 3, Limit(skeleton, clavicle).SwingY.Hi + 4, 0)));
        Assertions.Check(bothAxes.Count == 2 && bothAxes.All(hint => hint.Bone == "j_sako_l") && bothAxes[0].Axis == HintAxis.Side,
            "two axes past on one bone are two hints, the further first");
    }

    /// <summary>JointLimits already catches a hinge bent backwards: the elbow's bend stops at its rest bend, the knee's at -5°; the hint says so.</summary>
    static void HingesBackwards()
    {
        var (_, skeleton, at) = Setup();
        var (elbow, knee) = (at("j_ude_b_l"), at("j_asi_b_r"));
        var (elbowBend, kneeBend) = (Limit(skeleton, elbow).SwingZ, Limit(skeleton, knee).SwingZ);
        var back = Check(skeleton, (elbow, new(0, 0, elbowBend.Hi + 18)), (knee, new(0, 0, kneeBend.Lo - 10)));
        Assertions.Check(back.Count == 2 && back.All(hint => hint.Axis == HintAxis.Bend && hint.Backwards), "an elbow and a knee bent past straight are backwards bends");
        Assertions.Check(back.Any(hint => Is(hint, "j_ude_b_l", HintAxis.Bend, 18, HintSeverity.Warn)) && back.Any(hint => Is(hint, "j_asi_b_r", HintAxis.Bend, 10, HintSeverity.Warn)),
            "with how far past each is");
        var deep = Check(skeleton, (elbow, new(0, 0, elbowBend.Lo - 10)), (knee, new(0, 0, kneeBend.Hi + 10)));
        Assertions.Check(deep.Count == 2 && deep.All(hint => hint.Axis == HintAxis.Bend && !hint.Backwards), "bent too far the right way isn't backwards");
        var spine = Check(skeleton, (at("j_sebo_b"), new(0, 0, Limit(skeleton, at("j_sebo_b")).SwingZ.Lo - 5)));
        Assertions.Check(spine.Count == 1 && !spine[0].Backwards, "a joint that isn't a hinge never bends backwards");
    }

    /// <summary>
    /// The neck's and head's bends add up: past 59° forward or 65° back together is a hint on j_kubi though each is inside its own range; the
    /// vanilla extremes (53.8° down, 60.1° up) are not; opposite bends cancel.
    /// </summary>
    static void NeckAndHeadTogether()
    {
        var (_, skeleton, at) = Setup();
        var (neck, head) = (at("j_kubi"), at("j_kao"));
        Assertions.Check(PoseHints.HeadTiltForward == 59 && PoseHints.HeadTiltBack == 65 && PoseHints.HeadTiltLimit(1) == 59 && PoseHints.HeadTiltLimit(-1) == 65,
            "the tilt limits: 59° forward, 65° back");
        Assertions.Check(Check(skeleton, (neck, new(0, 0, 25)), (head, new(0, 0, 25))).Count == 0 && Check(skeleton, (neck, new(0, 0, 28)), (head, new(0, 0, 25.8f))).Count == 0 &&
                         Check(skeleton, (neck, new(0, 0, -35)), (head, new(0, 0, -25.1f))).Count == 0,
            "50° forward (the old limit's Warn), the survey's 53.8° down and 60.1° up: no hint");
        var warn = Check(skeleton, (neck, new(0, 0, 35)), (head, new(0, 0, 34)));
        Assertions.Check(warn.Count == 1 && Is(warn[0], "j_kubi", HintAxis.HeadTilt, 10, HintSeverity.Warn) && warn[0].Side == null,
            "35° and 34°, inside their own ranges, is 10° past forward together: a Warn");
        var bad = Check(skeleton, (neck, new(0, 0, 45)), (head, new(0, 0, 38)));
        Assertions.Check(bad.Count == 1 && Is(bad[0], "j_kubi", HintAxis.HeadTilt, 24, HintSeverity.Bad), "45° and 38° is 24° past (Bad past 0.3 x 59): Bad");
        var up = Check(skeleton, (neck, new(0, 0, -40)), (head, new(0, 0, -35)));
        Assertions.Check(up.Count == 1 && Is(up[0], "j_kubi", HintAxis.HeadTilt, 10, HintSeverity.Warn), "the other way counts too, from 65°");
        Assertions.Check(Check(skeleton, (neck, new(0, 0, 30)), (head, new(0, 0, -30))).Count == 0, "opposite bends cancel out");
        Assertions.Check(Check(skeleton, (neck, new(0, 30, 0)), (head, new(0, 30, 0))).Count == 0, "only the bends add up, not the sideways swings");
        Assertions.Check(PoseHints.BonesOf(warn[0]).SequenceEqual(["j_kubi", "j_kao"]) && PoseHints.BonesOf(new PoseHint("j_te_l", MotionSide.Left, HintAxis.Twist, 3, HintSeverity.Warn)).SequenceEqual(["j_te_l"]),
            "the tilt is about both bones, any other hint about its own");
    }

    static void UnlistedBonesNeverFlagged()
    {
        var (_, skeleton, at) = Setup();
        var hints = Check(skeleton, (at("j_wing_a_l"), new(170, 80, -120)), (at("j_wing_b_l"), new(-150, 0, 160)), (at("n_hte_l"), new(120, 60, 60)),
            (at("j_kosi"), new(90, 90, 0)));
        Assertions.Check(hints.Count == 0, "a custom skeleton's wing, a helper and the hips turned far are never flagged");
    }

    static void WorstFirst()
    {
        var (_, skeleton, at) = Setup();
        var hints = Check(skeleton, (at("j_sako_l"), new(Limit(skeleton, at("j_sako_l")).Twist.Hi + 3, 0, 0)),
            (at("j_ude_b_l"), new(0, 0, Limit(skeleton, at("j_ude_b_l")).SwingZ.Hi + 60)),
            (at("j_sebo_b"), new(0, 0, Limit(skeleton, at("j_sebo_b")).SwingZ.Hi + 10)));
        Assertions.Check(hints.Count == 3 && hints[0].Bone == "j_ude_b_l" && hints[0].Severity == HintSeverity.Bad && hints[1].Bone == "j_sebo_b" && hints[2].Bone == "j_sako_l",
            $"Bad first, then the Warns by degrees ({string.Join(", ", hints.Select(hint => hint.Bone))})");
    }

    static void Wording()
    {
        Assertions.Check(PoseHints.Describe(new PoseHint("j_ude_b_l", MotionSide.Left, HintAxis.Bend, 18.3f, HintSeverity.Warn, true)) == "Left elbow bends backwards 18° past its range",
            "a backwards elbow in plain words");
        Assertions.Check(PoseHints.Describe(new PoseHint("j_ude_b_l", MotionSide.Left, HintAxis.Bend, 18.3f, HintSeverity.Warn)) == "Left elbow bends 18° past its range",
            "the brief's example");
        Assertions.Check(PoseHints.Describe(new PoseHint("j_sako_r", MotionSide.Right, HintAxis.Twist, 5, HintSeverity.Warn)) == "Right collarbone twists 5° past its range" &&
                         PoseHints.Describe(new PoseHint("j_kubi", null, HintAxis.Side, .6f, HintSeverity.Warn)) == "Neck turns sideways 1° past its range" &&
                         PoseHints.Describe(new PoseHint("j_kubi", null, HintAxis.HeadTilt, 12, HintSeverity.Bad)) == "Neck and head bend 12° too far together",
            "twist, side and the neck with the head");
        Assertions.Check(PoseHints.Name("j_hito_a_l") == "Left index finger base" && PoseHints.Name("j_naka_b_r") == "Right middle finger middle joint" &&
                         PoseHints.Name("iv_ko_c_r") == "Right little fingertip" && PoseHints.Name("j_oya_a_l") == "Left thumb base" && PoseHints.Name("j_sebo_a") == "Lower back",
            "fingers and the back by plain names");
        Assertions.Check(PoseHints.Name("j_wing_a_l") == BoneNames.Readable("j_wing_a_l"), "another bone falls back on its readable name");
    }

    static bool Same(MotionTransform[] a, MotionTransform[] b, IEnumerable<int> bones) => bones.All(bone => a[bone] == b[bone]);

    static void FixedTouchesOnlyItsBone()
    {
        var (_, skeleton, at) = Setup();
        var (elbow, knee, wrist) = (at("j_ude_b_l"), at("j_asi_b_l"), at("j_te_l"));
        var pose = NaturalScenarios.Posed(skeleton, (elbow, new(0, 0, Limit(skeleton, elbow).SwingZ.Hi + 30)), (knee, new(0, 0, Limit(skeleton, knee).SwingZ.Lo - 20)),
            (wrist, new(Limit(skeleton, wrist).Twist.Hi + 20, 0, 0)));
        var hints = PoseHints.Check(skeleton, pose);
        Assertions.Check(hints.Count == 3, "the elbow, the knee and the wrist are past");
        var fixedElbow = PoseHints.Fixed(skeleton, pose, hints.Where(hint => hint.Bone == "j_ude_b_l"));
        var after = PoseHints.Check(skeleton, fixedElbow);
        Assertions.Check(after.Count == 2 && after.All(hint => hint.Bone != "j_ude_b_l"), "Fix on the elbow clears its hint, the others stay");
        var forearm = new[] { "j_ude_b_l", "j_te_l", "j_hito_a_l", "j_hito_b_l", "n_hte_l" }.Select(at).ToHashSet();
        Assertions.Check(Same(fixedElbow, pose, Enumerable.Range(0, pose.Length).Where(b => !forearm.Contains(b))), "every bone outside the forearm comes back bit for bit");
        var local = (MotionMath.LocalSpace(skeleton, pose), MotionMath.LocalSpace(skeleton, fixedElbow));
        Assertions.Check(PoseFixture.Near(local.Item1[wrist], local.Item2[wrist]), "the wrist below keeps its own local turn, still past its range");
        var fixedWrist = PoseHints.Fixed(skeleton, pose, hints.Where(hint => hint.Bone == "j_te_l"));
        Assertions.Check(PoseHints.Check(skeleton, fixedWrist).All(hint => hint.Bone != "j_te_l"), "a wrist is fixed too, though Natural joints leaves hands alone unselected");
        Assertions.Check(PoseHints.Check(skeleton, PoseHints.Fixed(skeleton, pose, hints)).Count == 0, "fixing every hint clears them all");
        Assertions.Check(Same(PoseHints.Fixed(skeleton, pose, []), pose, Enumerable.Range(0, pose.Length)), "no hint changes nothing");
    }

    static void FixedHeadTiltAndLocks()
    {
        var (_, skeleton, at) = Setup();
        var (neck, head, elbow) = (at("j_kubi"), at("j_kao"), at("j_ude_b_l"));
        var pose = NaturalScenarios.Posed(skeleton, (neck, new(5, 3, 38)), (head, new(-4, 2, 38)));
        var hints = PoseHints.Check(skeleton, pose);
        var fixedTilt = PoseHints.Fixed(skeleton, pose, hints);
        var local = MotionMath.LocalSpace(skeleton, fixedTilt);
        var (neckAngles, headAngles) = (JointLimits.Angles(skeleton.Bones[neck].Reference.Rotation, local[neck].Rotation),
            JointLimits.Angles(skeleton.Bones[head].Reference.Rotation, local[head].Rotation));
        Assertions.Check(hints.Count == 1 && MathF.Abs(neckAngles.Z + headAngles.Z - (PoseHints.HeadTiltForward - PoseHints.FixMargin)) < .05f && MathF.Abs(neckAngles.Z - headAngles.Z) < .05f,
            $"the tilt fix shares the cut: {neckAngles.Z:F2} + {headAngles.Z:F2} is 57, the margin under 59");
        Assertions.Check(MathF.Abs(neckAngles.X - 5) < .05f && MathF.Abs(headAngles.Y - 2) < .05f, "their twists and sideways swings stay");
        Assertions.Check(PoseHints.Check(skeleton, fixedTilt).Count == 0, "and the tilt hint is gone");
        var headHeld = PoseHints.Fixed(skeleton, pose, hints, b => b == head);
        var heldLocal = MotionMath.LocalSpace(skeleton, headHeld);
        Assertions.Check(PoseFixture.Near(heldLocal[head], MotionMath.LocalSpace(skeleton, pose)[head]) &&
                         MathF.Abs(JointLimits.Angles(skeleton.Bones[neck].Reference.Rotation, heldLocal[neck].Rotation).Z - 19) < .05f,
            "with the head locked the neck takes the whole cut");
        var back = NaturalScenarios.Posed(skeleton, (neck, new(0, 0, -40)), (head, new(0, 0, -40)));
        var backLocal = MotionMath.LocalSpace(skeleton, PoseHints.Fixed(skeleton, back, PoseHints.Check(skeleton, back)));
        Assertions.Check(MathF.Abs(JointLimits.Angles(skeleton.Bones[neck].Reference.Rotation, backLocal[neck].Rotation).Z +
                                   JointLimits.Angles(skeleton.Bones[head].Reference.Rotation, backLocal[head].Rotation).Z + PoseHints.HeadTiltBack - PoseHints.FixMargin) < .05f,
            "bent back, the fix stops at 63° back, the margin under 65°");
        var bent = NaturalScenarios.Posed(skeleton, (elbow, new(0, 0, Limit(skeleton, elbow).SwingZ.Hi + 30)));
        var lockedElbow = PoseHints.Fixed(skeleton, bent, PoseHints.Check(skeleton, bent), b => b == elbow);
        Assertions.Check(Same(lockedElbow, bent, Enumerable.Range(0, bent.Length)), "a locked elbow keeps its pose");
    }

    /// <summary>
    /// Fix stops a margin inside the edge it was past (2°, a tenth of a narrow axis's width at most), so the base pose's idle motion under the
    /// edits doesn't take the joint past again: right on the edge, 1.5° of drift brings the hint back; after the Fix it doesn't.
    /// </summary>
    static void FixedKeepsAMargin()
    {
        var (_, skeleton, at) = Setup();
        var (elbow, wrist) = (at("j_ude_b_l"), at("j_te_l"));
        var (bend, twist) = (Limit(skeleton, elbow).SwingZ, Limit(skeleton, wrist).Twist);
        float Margin(JointRange range) => MathF.Min(PoseHints.FixMargin, .1f * (range.Hi - range.Lo));
        var pose = NaturalScenarios.Posed(skeleton, (elbow, new(0, 0, bend.Hi + 30)), (wrist, new(twist.Lo - 20, 0, 0)));
        var local = MotionMath.LocalSpace(skeleton, PoseHints.Fixed(skeleton, pose, PoseHints.Check(skeleton, pose)));
        var (elbowAngles, wristAngles) = (JointLimits.Angles(skeleton.Bones[elbow].Reference.Rotation, local[elbow].Rotation),
            JointLimits.Angles(skeleton.Bones[wrist].Reference.Rotation, local[wrist].Rotation));
        Assertions.Check(MathF.Abs(elbowAngles.Z - (bend.Hi - Margin(bend))) < .05f && MathF.Abs(wristAngles.X - (twist.Lo + Margin(twist))) < .05f,
            $"Fix stops inside the edge: the elbow bends {elbowAngles.Z:F2}° against {bend.Hi}°, the wrist twists {wristAngles.X:F2}° against {twist.Lo}°");
        Assertions.Check(MathF.Abs(elbowAngles.X) < .05f && MathF.Abs(elbowAngles.Y) < .05f, "the axes inside their ranges stay");
        var onEdge = NaturalScenarios.Posed(skeleton, (elbow, new(0, 0, bend.Hi + 1.5f)));
        Assertions.Check(PoseHints.Check(skeleton, onEdge).Any(hint => hint.Bone == "j_ude_b_l"), "a fix right on the edge would flash its hint again after 1.5° of idle motion");
        var drift = .75f * Margin(twist);
        var idled = NaturalScenarios.Posed(skeleton, (elbow, elbowAngles with { Z = elbowAngles.Z + 1.5f }), (wrist, wristAngles with { X = wristAngles.X - drift }));
        Assertions.Check(PoseHints.Check(skeleton, idled).Count == 0, $"after the Fix, 1.5° of drift on the elbow and {drift:F2}° on the wrist show no hint");
        // The neck past its own range and the head bent too: the neck's own fix brings the sum to 58.5°, within the hint's half degree, and the tilt fix still takes it the margin under.
        var (neck, head) = (at("j_kubi"), at("j_kao"));
        var nodded = NaturalScenarios.Posed(skeleton, (neck, new(0, 0, Limit(skeleton, neck).SwingZ.Hi + 5)), (head, new(0, 0, PoseHints.HeadTiltForward - .5f + PoseHints.FixMargin - Limit(skeleton, neck).SwingZ.Hi)));
        var nodHints = PoseHints.Check(skeleton, nodded);
        var nodLocal = MotionMath.LocalSpace(skeleton, PoseHints.Fixed(skeleton, nodded, nodHints));
        var nodSum = JointLimits.Angles(skeleton.Bones[neck].Reference.Rotation, nodLocal[neck].Rotation).Z + JointLimits.Angles(skeleton.Bones[head].Reference.Rotation, nodLocal[head].Rotation).Z;
        Assertions.Check(nodHints.Any(hint => hint.Axis == HintAxis.HeadTilt) && nodSum <= PoseHints.HeadTiltForward - PoseHints.FixMargin + .05f,
            $"with the neck's own fix first, the tilt still ends the margin under its limit ({nodSum:F2}°)");
        Assertions.Check(PoseHints.Describe(new PoseHint("j_te_l", MotionSide.Left, HintAxis.Inside, 10, HintSeverity.Bad)) == "Left hand is more than 10 cm inside the body" &&
                         PoseHints.Describe(new PoseHint("j_te_l", MotionSide.Left, HintAxis.Inside, 3.2f, HintSeverity.Warn)) == "Left hand is 3 cm inside the body",
            "a depth read as deep as the check reads says more than 10 cm");
    }

    /// <summary>
    /// The base pose under the edit swinging by itself (an idle with no motion freeze, the elbow -60 ± 9° on a 10 s cycle, read every quarter
    /// second): <see cref="BaseSwing"/> knows where in its cycle the base is, so an elbow edit 2..20°, 10..28° or 25..43° past over the cycle is
    /// flagged at every one of 40 phases, and Fix at the peak or at the trough gives the same band, with no hint at any phase after. With no room
    /// the hints and Fix are the plain ones bit for bit.
    /// </summary>
    static void SwingingBaseCountsForNothing()
    {
        var (partial, skeleton, at) = Setup();
        var elbow = at("j_ude_b_l");
        var bend = Limit(skeleton, elbow).SwingZ;
        static float Wave(double t) => MathF.Sin((float)(2 * Math.PI * t / 10));
        MotionTransform[] Base(double t) => NaturalScenarios.Posed(skeleton, (elbow, new(0, 0, -60 + 9 * Wave(t))));
        MotionTransform[] Posed(BoneOffset[] offsets, double t) => OffsetConverter.Placed(partial, Base(t), offsets);
        float Elbow(MotionTransform[] pose) => JointLimits.Angles(skeleton.Bones[elbow].Reference.Rotation, MotionMath.LocalSpace(skeleton, pose)[elbow].Rotation).Z;
        // The room at phase t: the last 10 s of reads up to it.
        BaseRoom RoomAt(double t)
        {
            var swing = new BaseSwing();
            for (var s = t - 10; s <= t + 1e-6; s += .25)
                swing.Add(201, skeleton, Base(s), s);
            return swing.For(201, skeleton)!;
        }
        var phases = Enumerable.Range(0, 40).Select(i => 20 + i * .25).ToArray();
        var rooms = phases.ToDictionary(t => t, RoomAt);
        var peak = rooms[22.5];
        Assertions.Require(MathF.Abs(peak.Of(elbow).Down.Z - 18) < .2f && peak.Of(elbow).Up.Z < .01f && rooms[27.5].Of(elbow).Up.Z is > 17.8f and < 18.2f,
            $"at the base's peak the elbow has 18° of room down and none up, at the trough 18° up ({peak.Of(elbow).Down.Z:F2}°, {rooms[27.5].Of(elbow).Up.Z:F2}°)");
        foreach (var least in new[] { 2f, 10f, 25f })
        {
            // Past by least at the trough, least + 18 at the peak.
            var edit = OffsetConverter.ToOffsets(partial, Base(27.5), NaturalScenarios.Posed(skeleton, (elbow, new(0, 0, bend.Hi + least))));
            var flagged = phases.Count(t => PoseHints.Check(skeleton, Posed(edit, t), null, rooms[t]).Any(hint => hint.Bone == "j_ude_b_l"));
            Assertions.Check(flagged == phases.Length, $"an edit {least}..{least + 18}° past over the cycle is flagged at every phase ({flagged} of {phases.Length})");
            var bands = new List<(float Lo, float Hi)>();
            foreach (var fixAt in new[] { 22.5, 27.5 })
            {
                var posed = Posed(edit, fixAt);
                var hints = PoseHints.Check(skeleton, posed, null, rooms[fixAt]);
                var fix = OffsetConverter.ToOffsets(partial, Base(fixAt), PoseHints.Fixed(skeleton, posed, hints, null, rooms[fixAt]));
                var clean = phases.Count(t => PoseHints.Check(skeleton, Posed(fix, t), null, rooms[t]).Count == 0 && PoseHints.Check(skeleton, Posed(fix, t)).Count == 0);
                var cycle = phases.Select(t => Elbow(Posed(fix, t))).ToArray();
                bands.Add((cycle.Min(), cycle.Max()));
                Assertions.Check(clean == phases.Length, $"{least}° past, fixed at {(fixAt == 22.5 ? "the peak" : "the trough")}: no hint at any phase ({clean} of {phases.Length}), " +
                                                         $"the elbow {cycle.Min():F2}..{cycle.Max():F2}° against {bend.Hi:F2}°");
            }
            Assertions.Check(MathF.Abs(bands[0].Lo - bands[1].Lo) < .2f && MathF.Abs(bands[0].Hi - bands[1].Hi) < .2f && MathF.Abs(bands[0].Hi - (bend.Hi - PoseHints.FixMargin)) < .2f,
                $"{least}° past: Fix at the peak and at the trough give the same band, its top the margin inside the edge");
        }
        // No room: bit for bit the plain hints and Fix.
        var still = BaseRoom.None;
        var over = NaturalScenarios.Posed(skeleton, (elbow, new(0, 0, bend.Hi + 30)), (at("j_kubi"), new(0, 0, 40)), (at("j_kao"), new(0, 0, 35)));
        var plain = PoseHints.Check(skeleton, over);
        Assertions.Check(PoseHints.Check(skeleton, over, null, still).SequenceEqual(plain) &&
                         Same(PoseHints.Fixed(skeleton, over, plain, null, still), PoseHints.Fixed(skeleton, over, plain), Enumerable.Range(0, over.Length)),
            "with no room the hints and Fix (the tilt's too) are the plain ones, bit for bit");
    }

    /// <summary>
    /// Only the hinted axes take the base's room: a knee hinted on its twist alone, its bend swinging 90°, keeps its bend. A twist
    /// swinging 165..185° (across ±180) has 20° of swing, not 340°. The neck and head moving against each other (±10°) leave their tilt still,
    /// so a tilt edited 16° past is flagged though each bone swings 20°.
    /// </summary>
    static void SwingRoomPerAxis()
    {
        var (_, skeleton, at) = Setup();
        static float Wave(double t) => MathF.Sin((float)(2 * Math.PI * t / 10));
        BaseRoom Read(Func<double, MotionTransform[]> basePose, double until)
        {
            var swing = new BaseSwing();
            for (var t = until - 10; t <= until + 1e-6; t += .25)
                swing.Add(201, skeleton, basePose(t), t);
            return swing.For(201, skeleton)!;
        }
        var knee = at("j_asi_b_l");
        var twist = Limit(skeleton, knee).Twist;
        // The bend 50 ± 45°: its cycle would leave the range at the top, were the bend hinted; the hint is on the twist alone.
        var room = Read(t => NaturalScenarios.Posed(skeleton, (knee, new(0, 0, 50 + 45 * Wave(t)))), 10);
        var posed = NaturalScenarios.Posed(skeleton, (knee, new(twist.Hi + 15, 0, 50)));
        var hints = PoseHints.Check(skeleton, posed, null, room).Where(hint => hint.Axis == HintAxis.Twist).ToList();
        var angles = JointLimits.Angles(skeleton.Bones[knee].Reference.Rotation, MotionMath.LocalSpace(skeleton, PoseHints.Fixed(skeleton, posed, hints, null, room))[knee].Rotation);
        Assertions.Check(hints.Count == 1 && hints[0].Axis == HintAxis.Twist && MathF.Abs(room.Of(knee).Up.Z - 45) < .5f && MathF.Abs(angles.Z - 50) < .05f &&
                         angles.X <= twist.Hi,
            $"a knee hinted on its twist alone, its bend with 45° of room each way: the bend stays ({angles.Z:F2}°), the twist comes in ({angles.X:F2}°)");
        var upper = at("j_ude_a_l");
        var wrapped = Read(t => NaturalScenarios.Posed(skeleton, (upper, new(175 + 10 * Wave(t), 0, 0))), 12.5);
        var (up, down) = wrapped.Of(upper);
        Assertions.Check(MathF.Abs(up.X + down.X - 20) < .5f, $"a twist swinging 165..185° has 20° of swing across ±180° ({up.X + down.X:F2}°)");
        var (neck, head) = (at("j_kubi"), at("j_kao"));
        MotionTransform[] Nodding(double t) => NaturalScenarios.Posed(skeleton, (neck, new(0, 0, 20 + 10 * Wave(t))), (head, new(0, 0, 15 - 10 * Wave(t))));
        var tilted = Read(Nodding, 12.5);
        Assertions.Check(MathF.Abs(tilted.TiltUp + tilted.TiltDown) < .5f && tilted.Of(neck).Down.Z + tilted.Of(neck).Up.Z > 19,
            $"neck and head moving against each other: the tilt doesn't swing ({tilted.TiltUp + tilted.TiltDown:F2}°), each bone does");
        // Edited to 40 and 35°: the tilt 16° past, the base's own inside its limits.
        var tilt = PoseHints.Check(skeleton, NaturalScenarios.Posed(skeleton, (neck, new(0, 0, 40)), (head, new(0, 0, 35))), null, tilted).FirstOrDefault(hint => hint.Axis == HintAxis.HeadTilt);
        Assertions.Check(tilt.Bone == "j_kubi" && MathF.Abs(tilt.Degrees - 16) < .2f, $"and their tilt 16° past is flagged ({tilt.Degrees:F2}°)");
    }

    /// <summary>
    /// The base's room at its edges: an edit only partly past over the cycle (-13..+5°) reports the same degrees at every phase; a base whose own
    /// swing is 1.1 times the range shows no hint unedited, an edit 3° on it shows 3°, and its Fix goes no further than the base's own band; a
    /// cycle too wide for the range is centred in it; the tilt's Fix with room splits the change between the neck and the head, also when the
    /// two bend against each other or not at all; and reads at 360 a second give the same room as at 4, and a freeze still drops it.
    /// </summary>
    static void SwingEdges()
    {
        var (partial, skeleton, at) = Setup();
        var elbow = at("j_ude_b_l");
        var bend = Limit(skeleton, elbow).SwingZ;
        static float Wave(double t) => MathF.Sin((float)(2 * Math.PI * t / 10));
        float Elbow(MotionTransform[] pose) => JointLimits.Angles(skeleton.Bones[elbow].Reference.Rotation, MotionMath.LocalSpace(skeleton, pose)[elbow].Rotation).Z;
        BaseRoom RoomAt(Func<double, MotionTransform[]> basePose, double t, double step = .25)
        {
            var swing = new BaseSwing();
            for (var s = t - 10; s <= t + 1e-6; s += step)
                swing.Add(201, skeleton, basePose(s), s);
            return swing.For(201, skeleton)!;
        }
        var phases = Enumerable.Range(0, 40).Select(i => 20 + i * .25).ToArray();

        // -60 ± 9°, the edit 13° inside at the trough and 5° past at the peak.
        MotionTransform[] Idle(double t) => NaturalScenarios.Posed(skeleton, (elbow, new(0, 0, -60 + 9 * Wave(t))));
        var idleRooms = phases.ToDictionary(t => t, t => RoomAt(Idle, t));
        var partly = OffsetConverter.ToOffsets(partial, Idle(27.5), NaturalScenarios.Posed(skeleton, (elbow, new(0, 0, bend.Hi - 13))));
        var said = phases.Select(t => PoseHints.Check(skeleton, OffsetConverter.Placed(partial, Idle(t), partly), null, idleRooms[t])
            .Where(hint => hint.Bone == "j_ude_b_l").Select(hint => hint.Degrees).DefaultIfEmpty(-1).Max()).ToArray();
        Assertions.Check(said.All(degrees => MathF.Abs(degrees - 5) < .2f),
            $"an edit -13..+5° past over the cycle says 5° at every phase ({said.Min():F2}..{said.Max():F2}°)");

        // The base alone swinging 1.1 times the elbow's range, centred on it.
        var (centre, width) = ((bend.Lo + bend.Hi) / 2, bend.Hi - bend.Lo);
        MotionTransform[] Wide(double t) => NaturalScenarios.Posed(skeleton, (elbow, new(0, 0, centre + .55f * width * Wave(t))));
        var wideRooms = phases.ToDictionary(t => t, t => RoomAt(Wide, t));
        var unedited = phases.Count(t => PoseHints.Check(skeleton, Wide(t), null, wideRooms[t]).Any(hint => hint.Bone == "j_ude_b_l"));
        Assertions.Check(unedited == 0, $"a base swinging 1.1 times the range, no edit on it: no hint ({unedited} of {phases.Length} phases)");
        var more = OffsetConverter.ToOffsets(partial, Wide(25), NaturalScenarios.Posed(skeleton, (elbow, new(0, 0, centre + 3))));
        var moreSaid = phases.Select(t => PoseHints.Check(skeleton, OffsetConverter.Placed(partial, Wide(t), more), null, wideRooms[t])
            .Where(hint => hint.Bone == "j_ude_b_l").Select(hint => hint.Degrees).DefaultIfEmpty(-1).Max()).ToArray();
        Assertions.Check(moreSaid.All(degrees => MathF.Abs(degrees - 3) < .3f), $"an edit 3° on it says 3° at every phase ({moreSaid.Min():F2}..{moreSaid.Max():F2}°)");
        var morePosed = OffsetConverter.Placed(partial, Wide(25), more);
        var moreFixed = Elbow(PoseHints.Fixed(skeleton, morePosed, PoseHints.Check(skeleton, morePosed, null, wideRooms[25]), null, wideRooms[25]));
        Assertions.Check(MathF.Abs(moreFixed - Elbow(Wide(25))) < .1f,
            $"its Fix goes no further than the base's own band: the elbow back to the base's {Elbow(Wide(25)):F2}° ({moreFixed:F2}°)");

        // Clamp's centring: the fixed cycle (the base's own, 1.1 times the width) sits centred in the range.
        var fixedWide = OffsetConverter.ToOffsets(partial, Wide(25), PoseHints.Fixed(skeleton, morePosed, PoseHints.Check(skeleton, morePosed, null, wideRooms[25]), null, wideRooms[25]));
        var wideCycle = phases.Select(t => Elbow(OffsetConverter.Placed(partial, Wide(t), fixedWide))).ToArray();
        var taken = bend.Taking(0);
        var centred = (wideCycle.Min() + wideCycle.Max()) / 2;
        Assertions.Check(MathF.Abs(centred - (taken.Lo + taken.Hi) / 2) < .1f, $"a cycle too wide for the range is centred in it ({centred:F2}° against {(taken.Lo + taken.Hi) / 2:F2}°)");

        // The tilt's Fix with room: the neck and head nodding by themselves (each by the same bend), edited on top, fixed at the cycle's trough.
        var (neck, head) = (at("j_kubi"), at("j_kao"));
        (float Neck, float Head) Tilted(Func<double, float> nod, float neckEdit, float headEdit)
        {
            MotionTransform[] Nodding(double t) => NaturalScenarios.Posed(skeleton, (neck, new(0, 0, nod(t))), (head, new(0, 0, nod(t))));
            var tiltRoom = RoomAt(Nodding, 27.5);
            var nodded = NaturalScenarios.Posed(skeleton, (neck, new(0, 0, nod(27.5) + neckEdit)), (head, new(0, 0, nod(27.5) + headEdit)));
            var local = MotionMath.LocalSpace(skeleton, PoseHints.Fixed(skeleton, nodded, PoseHints.Check(skeleton, nodded, null, tiltRoom), null, tiltRoom));
            return (JointLimits.Angles(skeleton.Bones[neck].Reference.Rotation, local[neck].Rotation).Z, JointLimits.Angles(skeleton.Bones[head].Reference.Rotation, local[head].Rotation).Z);
        }
        bool Within((float Neck, float Head) bends) =>
            Limit(skeleton, neck).SwingZ.Taking(0) is var n && bends.Neck >= n.Lo && bends.Neck <= n.Hi &&
            Limit(skeleton, head).SwingZ.Taking(0) is var h && bends.Head >= h.Lo && bends.Head <= h.Hi;
        var (forward, back) = (PoseHints.HeadTiltForward - PoseHints.FixMargin, -(PoseHints.HeadTiltBack - PoseHints.FixMargin));
        // The base's tilt -40..18° (58° up from its trough), edited to 20/-15°: the cycle 5..63°, its fix across zero.
        var against = Tilted(t => -20 + 14.5f * (1 + Wave(t)), 40, 5);
        Assertions.Check(MathF.Abs(against.Neck + against.Head - (forward - 58)) < .1f && MathF.Abs(against.Neck) < 21 && MathF.Abs(against.Head) < 22 && Within(against),
            $"neck and head 20/-15° with 58° of room up: the sum to {forward - 58}°, neither bend multiplied ({against.Neck:F2}/{against.Head:F2}°)");
        // The base's tilt -68..62° (130°, wider than the limits' 120°), centred between them, edited 10° forward.
        var wide = Tilted(t => -1.5f + 32.5f * Wave(t), 5, 5);
        var middle = (forward + back) / 2 - 65;
        Assertions.Check(MathF.Abs(wide.Neck + wide.Head - middle) < .1f && Within(wide),
            $"a tilt cycle too wide for its limits is centred between them (from {wide.Neck + wide.Head:F2}° against {middle:F2}°)");
        // The base's tilt -10..52°, edited to straight now: the cycle 0..62°.
        var straight = Tilted(t => -5 + 15.5f * (1 + Wave(t)), 5, 5);
        Assertions.Check(MathF.Abs(straight.Neck - (forward - 62) / 2) < .1f && MathF.Abs(straight.Head - (forward - 62) / 2) < .1f,
            $"neck and head straight: the change split evenly ({straight.Neck:F2}/{straight.Head:F2}°)");

        // Reads at 360 a second: the same room as at 4, in fixed memory, and a freeze still drops it.
        var (slow, fast) = (RoomAt(Idle, 22.5).Of(elbow), RoomAt(Idle, 22.5, 1d / 360).Of(elbow));
        Assertions.Check(MathF.Abs(slow.Up.Z - fast.Up.Z) < .2f && MathF.Abs(slow.Down.Z - fast.Down.Z) < .2f,
            $"360 reads a second give the room 4 do ({fast.Down.Z:F2}° against {slow.Down.Z:F2}° down)");
        var frozen = new BaseSwing();
        for (var t = 0d; t <= 10; t += 1d / 360)
            frozen.Add(201, skeleton, Idle(t), t);
        for (var t = 10d; t <= 10.5; t += 1d / 360)
            frozen.Add(201, skeleton, Idle(10), t);
        Assertions.Check(frozen.For(201, skeleton) is { } stopped && stopped.Of(elbow) == (Vector3.Zero, Vector3.Zero),
            "at 360 reads a second, a base that stopped for half a second has no swing left: its room is the base as it stands");
    }

    /// <summary>
    /// The in-game case offline (GPose idle, the left elbow edited -150° about the model's X): the elbow's base swings on its bend and its twist
    /// at once, a quarter cycle apart and a little sideways, over a 10 s cycle. The edit's turn mixes that swing across the axes, so the posed
    /// angles aren't the base's plus a constant; read through the base's turns (<see cref="BaseRoom"/>) the edit is flagged at all 40 phases with
    /// steady degrees, and after Fix all no hint comes back at any phase, wherever in the cycle it was fixed. A side axis 1° past under a
    /// bending base is flagged at every phase, and the edit with an extra 30° twist reads steady. The check's time on a 60 fps window is printed.
    /// </summary>
    static void CoupledSwing()
    {
        var (partial, skeleton, at) = Setup();
        var elbow = at("j_ude_b_l");
        static float Wave(double t, double shift = 0) => MathF.Sin((float)(2 * Math.PI * t / 10 + shift));
        MotionTransform[] Coupled(double t) => NaturalScenarios.Posed(skeleton, (elbow, new(10 + 20 * Wave(t, Math.PI / 2), 4 * Wave(t, 1), -70 + 25 * Wave(t))));
        MotionTransform[] Bending(double t) => NaturalScenarios.Posed(skeleton, (elbow, new(0, 0, -60 + 9 * Wave(t))));
        BaseRoom RoomAt(Func<double, MotionTransform[]> basePose, double t)
        {
            var swing = new BaseSwing();
            for (var s = t - 10; s <= t + 1e-6; s += .25)
                swing.Add(201, skeleton, basePose(s), s);
            return swing.For(201, skeleton)!;
        }
        var phases = Enumerable.Range(0, 40).Select(i => 20 + i * .25).ToArray();
        var rooms = phases.ToDictionary(t => t, t => RoomAt(Coupled, t));
        Vector3 Angles(MotionTransform[] pose) => JointLimits.Angles(skeleton.Bones[elbow].Reference.Rotation, MotionMath.LocalSpace(skeleton, pose)[elbow].Rotation);
        var baseCycle = phases.Select(t => Angles(Coupled(t))).ToArray();
        var moves = baseCycle.Aggregate(Vector3.Zero, (most, a) => Vector3.Max(most, a)) - baseCycle.Aggregate(new Vector3(float.MaxValue), (least, a) => Vector3.Min(least, a));
        // The elbow turned about the model's X at phase t by degrees, the forearm and hand following; then twisted along the bone by twist.
        BoneOffset[] ModelTurn(double t, float degrees, float twist = 0)
        {
            var pose = Coupled(t);
            var local = MotionMath.LocalSpace(skeleton, pose);
            var turned = Quaternion.CreateFromAxisAngle(Vector3.UnitX, degrees * MathF.PI / 180) * pose[elbow].Rotation;
            var turn = Quaternion.Inverse(pose[skeleton.Bones[elbow].Parent].Rotation) * turned * Quaternion.CreateFromAxisAngle(Vector3.UnitX, twist * MathF.PI / 180);
            local[elbow] = local[elbow] with { Rotation = Quaternion.Normalize(turn) };
            return OffsetConverter.ToOffsets(partial, pose, MotionMath.ModelSpace(skeleton, local));
        }
        List<PoseHint> Said(Func<double, MotionTransform[]> basePose, Dictionary<double, BaseRoom> byPhase, BoneOffset[] edit, double t) =>
            [.. PoseHints.Check(skeleton, OffsetConverter.Placed(partial, basePose(t), edit), null, byPhase[t]).Where(hint => hint.Bone == "j_ude_b_l")];
        // Flagged at every phase, on the same axes, each axis's degrees within 1°.
        (int Flagged, bool Same, float Spread, string First) Read(Func<double, MotionTransform[]> basePose, Dictionary<double, BaseRoom> byPhase, BoneOffset[] edit)
        {
            var said = phases.Select(t => Said(basePose, byPhase, edit, t)).ToArray();
            var axes = said.Select(hints => string.Join(",", hints.Select(hint => hint.Axis).Order())).ToArray();
            var spread = said.SelectMany(hints => hints).GroupBy(hint => hint.Axis).Select(axis => axis.Max(hint => hint.Degrees) - axis.Min(hint => hint.Degrees)).DefaultIfEmpty(0).Max();
            return (said.Count(hints => hints.Count > 0), axes.Distinct().Count() == 1, spread, string.Join(", ", said[0].Select(hint => $"{hint.Axis} {hint.Degrees:F2}°")));
        }
        var edit = ModelTurn(20, -150);
        var before = Read(Coupled, rooms, edit);
        Assertions.Check(moves.X + moves.Y + moves.Z > 60, $"the coupled base moves {moves.X:F1}° in twist, {moves.Y:F1}° sideways and {moves.Z:F1}° in bend over its cycle");
        Assertions.Check(before.Flagged == phases.Length && before.Same && before.Spread < 1,
            $"the elbow turned -150° about the model's X: flagged at {before.Flagged} of {phases.Length} phases, the same axes at each ({before.Same}), " +
            $"their degrees within {before.Spread:F2}° ({before.First})");
        foreach (var fixAt in new[] { 20, 22.5, 25.75, 27.5 })
        {
            var posed = OffsetConverter.Placed(partial, Coupled(fixAt), edit);
            var hints = PoseHints.Fixable(PoseHints.Check(skeleton, posed, null, rooms[fixAt]));
            var fix = OffsetConverter.ToOffsets(partial, Coupled(fixAt), PoseHints.Fixed(skeleton, posed, hints, null, rooms[fixAt]));
            var left = phases.Select(t => PoseHints.Check(skeleton, OffsetConverter.Placed(partial, Coupled(t), fix), null, rooms[t])).ToArray();
            var plain = phases.Count(t => PoseHints.Check(skeleton, OffsetConverter.Placed(partial, Coupled(t), fix)).Count == 0);
            var worst = left.SelectMany(found => found).Select(hint => $"{hint.Bone} {hint.Axis} {hint.Degrees:F2}°").FirstOrDefault() ?? "none";
            Assertions.Check(left.All(found => found.Count == 0) && plain == phases.Length,
                $"Fix all at {fixAt} s: no hint at any phase ({left.Count(found => found.Count == 0)} of {phases.Length}; worst {worst}), inside every range as it stands at {plain}");
        }

        // The side axis 1° past at the cycle's most sideways, under a base bending -60 ± 9°: the edit set at the trough (bend -69°) with the side s.
        var bendRooms = phases.ToDictionary(t => t, t => RoomAt(Bending, t));
        var side = Limit(skeleton, elbow).SwingY;
        float MostSideways(float s)
        {
            var target = JointLimits.FromAngles(Quaternion.Identity, new(0, s, -69));
            return Enumerable.Range(0, 400).Max(i => JointLimits.Angles(Quaternion.Identity,
                Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (9 + 9 * Wave(i * .025)) * MathF.PI / 180) * target).Y);
        }
        var (low, high) = (side.Hi - 30, side.Hi + 10);
        for (var i = 0; i < 40; i++)
            (low, high) = MostSideways((low + high) / 2) < side.Hi + 1 ? ((low + high) / 2, high) : (low, (low + high) / 2);
        var sideways = OffsetConverter.ToOffsets(partial, Bending(27.5), NaturalScenarios.Posed(skeleton, (elbow, new(0, low, -69))));
        var sideSaid = phases.Select(t => Said(Bending, bendRooms, sideways, t).Where(hint => hint.Axis == HintAxis.Side).Select(hint => hint.Degrees).DefaultIfEmpty(-1).Max()).ToArray();
        Assertions.Check(sideSaid.All(degrees => MathF.Abs(degrees - 1) < .3f),
            $"the side 1° past at the cycle's most sideways (set to {low:F2}° at the trough): flagged at {sideSaid.Count(degrees => degrees > 0)} of {phases.Length} phases ({sideSaid.Min():F2}..{sideSaid.Max():F2}°)");

        // The edit with an extra 30° twist along the bone.
        var twisted = Read(Coupled, rooms, ModelTurn(20, -150, 30));
        Assertions.Check(twisted.Flagged == phases.Length && twisted.Same && twisted.Spread < 1,
            $"with an extra 30° twist: flagged at {twisted.Flagged} of {phases.Length} phases, steady within {twisted.Spread:F2}° ({twisted.First})");

        // The check's time on a window read at 60 a second, the room new each time as after a frame's read.
        var live = new BaseSwing();
        var time = 0d;
        for (; time <= 10; time += 1d / 60)
            live.Add(201, skeleton, Coupled(time), time);
        var watch = new System.Diagnostics.Stopwatch();
        var (one, every) = (TimeSpan.Zero, TimeSpan.Zero);
        const int Runs = 20;
        for (var run = 0; run < Runs; run++)
        {
            live.Add(201, skeleton, Coupled(time), time);
            time += 1d / 60;
            var posed = OffsetConverter.Placed(partial, Coupled(time), edit);
            watch.Restart();
            PoseHints.Check(skeleton, posed, b => b == elbow, live.For(201, skeleton));
            one += watch.Elapsed;
            live.Add(201, skeleton, Coupled(time), time);
            time += 1d / 60;
            watch.Restart();
            PoseHints.Check(skeleton, posed, null, live.For(201, skeleton));
            every += watch.Elapsed;
        }
        var limited = Enumerable.Range(0, skeleton.Bones.Length).Count(b => skeleton.Bones[b].Parent >= 0 && JointLimits.For(skeleton, b) != null);
        // The recheck's worst frame, a few joints at a time.
        var step = TimeSpan.Zero;
        for (var run = 0; run < Runs; run++)
        {
            var check = new PoseHintCheck(skeleton, OffsetConverter.Placed(partial, Coupled(time), edit), null, live.For(201, skeleton));
            var worstStep = TimeSpan.Zero;
            for (var done = false; !done;)
            {
                watch.Restart();
                done = check.Step(PoseHintCheck.JointsAFrame);
                worstStep = watch.Elapsed > worstStep ? watch.Elapsed : worstStep;
            }
            step += worstStep;
        }
        Console.WriteLine($"  hint check on a 60 fps window: {one.TotalMilliseconds / Runs:F3} ms with one bone edited, {every.TotalMilliseconds / Runs:F3} ms with all {limited} limited bones, {step.TotalMilliseconds / Runs:F3} ms in a recheck's worst frame");
    }

    static Quaternion RandomTurn(Random random, float maxDegrees)
    {
        var axis = Vector3.Normalize(new Vector3((float)random.NextDouble() * 2 - 1, (float)random.NextDouble() * 2 - 1, (float)random.NextDouble() * 2 - 1));
        return Quaternion.CreateFromAxisAngle(axis, (float)random.NextDouble() * maxDegrees * MathF.PI / 180);
    }

    static BaseRoom SwingRoom(SkeletonDescription skeleton, Func<double, MotionTransform[]> basePose, double t, double step)
    {
        var swing = new BaseSwing();
        for (var i = 0; i <= (int)Math.Round(10 / step); i++)
            swing.Add(201, skeleton, basePose(t - 10 + i * step), t - 10 + i * step);
        return swing.For(201, skeleton)!;
    }

    /// <summary>
    /// Fix under a swinging base holds: on the coupled elbow, 100 seeded random edits up to 150° each leave no hint at any phase after one Fix
    /// (it once stuck on the base's own value, which a turned edit no longer makes the unedited one), and a second Fix moves nothing. Fixing
    /// the twist alone leaves a side axis 0.3° past (no hint) and an ignored 6° side hint where they were. The neck and head's tilt clears in
    /// one click with a bone at its own bend's edge. A frozen base and a playing one give the same verdict: the base's own excess counts in
    /// neither. A Fix that changes nothing is no undo step.
    /// </summary>
    static void SwingFixHolds()
    {
        var (partial, skeleton, at) = Setup();
        var elbow = at("j_ude_b_l");
        var limit = Limit(skeleton, elbow);
        static float Wave(double t, double shift = 0) => MathF.Sin((float)(2 * Math.PI * t / 10 + shift));
        MotionTransform[] Coupled(double t) => NaturalScenarios.Posed(skeleton, (elbow, new(10 + 20 * Wave(t, Math.PI / 2), 4 * Wave(t, 1), -70 + 25 * Wave(t))));
        Vector3 Angles(MotionTransform[] pose, int bone) => JointLimits.Angles(skeleton.Bones[bone].Reference.Rotation, MotionMath.LocalSpace(skeleton, pose)[bone].Rotation);
        var phases = Enumerable.Range(0, 40).Select(i => 20 + i * .25).ToArray();
        var rooms = phases.ToDictionary(t => t, t => SwingRoom(skeleton, Coupled, t, .25));
        bool Elbow(int b) => b == elbow;

        var random = new Random(11);
        var (fixes, stuck, moved) = (0, 0, 0);
        var worst = "none";
        for (var trial = 0; trial < 100; trial++)
        {
            var t0 = phases[random.Next(phases.Length)];
            var local = MotionMath.LocalSpace(skeleton, Coupled(t0));
            local[elbow] = local[elbow] with { Rotation = Quaternion.Normalize(local[elbow].Rotation * RandomTurn(random, 150)) };
            var edit = OffsetConverter.ToOffsets(partial, Coupled(t0), MotionMath.ModelSpace(skeleton, local));
            var posed = OffsetConverter.Placed(partial, Coupled(t0), edit);
            var hints = PoseHints.Fixable(PoseHints.Check(skeleton, posed, Elbow, rooms[t0]));
            if (hints.Length == 0)
                continue;
            fixes++;
            var fixedPose = PoseHints.Fixed(skeleton, posed, hints, null, rooms[t0]);
            var fix = OffsetConverter.ToOffsets(partial, Coupled(t0), fixedPose);
            var left = phases.SelectMany(t => PoseHints.Check(skeleton, OffsetConverter.Placed(partial, Coupled(t), fix), Elbow, rooms[t])).ToList();
            if (left.Count > 0)
                (stuck, worst) = (stuck + 1, $"{left.Max(hint => hint.Degrees):F2}° {left.MaxBy(hint => hint.Degrees).Axis}");
            var again = PoseHints.Fixed(skeleton, fixedPose, PoseHints.Fixable(PoseHints.Check(skeleton, fixedPose, Elbow, rooms[t0])), null, rooms[t0]);
            if (!Same(again, fixedPose, Enumerable.Range(0, again.Length)))
                moved++;
        }
        Assertions.Check(fixes > 50 && stuck == 0 && moved == 0,
            $"{fixes} random edits up to 150° on the coupled elbow, each fixed once: hints left at some phase after {stuck} (worst {worst}), a second Fix moved {moved}");

        // The twist alone fixed under a base swinging sideways 30 ± 6° at bend -60°.
        MotionTransform[] Sideways(double t) => NaturalScenarios.Posed(skeleton, (elbow, new(0, 30 + 6 * Wave(t), -60)));
        var sideRoom = SwingRoom(skeleton, Sideways, 27.5, 1d / 30);
        foreach (var (sideNow, what) in new[] { (limit.SwingY.Hi - 11.7f, "0.3° past, no hint"), (limit.SwingY.Hi - 6, "6° past, its hint ignored") })
        {
            var posed = NaturalScenarios.Posed(skeleton, (elbow, new(limit.Twist.Hi + 10, sideNow, -60)));
            var hints = PoseHints.Check(skeleton, posed, null, sideRoom).Where(hint => hint.Bone == "j_ude_b_l").ToList();
            var fixedPose = PoseHints.Fixed(skeleton, posed, hints.Where(hint => hint.Axis == HintAxis.Twist), null, sideRoom);
            var (before, after) = (Angles(posed, elbow), Angles(fixedPose, elbow));
            Assertions.Check(hints.Any(hint => hint.Axis == HintAxis.Twist) && MathF.Abs(after.Y - before.Y) < .01f &&
                             PoseHints.Check(skeleton, fixedPose, null, sideRoom).All(hint => hint.Axis != HintAxis.Twist),
                $"the twist alone fixed, the side {what}: it stays ({before.Y:F2}° then {after.Y:F2}°), the twist comes in ({after.X:F2}°)");
        }

        // The tilt in one click, a bone at its own bend's edge.
        var (neck, head) = (at("j_kubi"), at("j_kao"));
        var (neckBend, headBend) = (Limit(skeleton, neck).SwingZ, Limit(skeleton, head).SwingZ);
        foreach (var (amplitude, centre) in new[] { (0f, 0f), (5f, 0f), (25f, -7f) })
        {
            MotionTransform[] Nodding(double t) => NaturalScenarios.Posed(skeleton, (neck, new(0, 0, centre + amplitude * Wave(t))), (head, new(0, 0, centre + amplitude * Wave(t))));
            var room = amplitude == 0 ? null : SwingRoom(skeleton, Nodding, 25, 1d / 30);
            var starts = amplitude == 25 ? new[] { (-60f, headBend.Hi), (-60f, headBend.Hi - .5f), (-55f, headBend.Hi) }
                : new[] { (neckBend.Hi - .5f, 45f), (neckBend.Hi, 40f), (neckBend.Hi - 2.5f, 50f) };
            foreach (var (neckStart, headStart) in starts)
            {
                var posed = NaturalScenarios.Posed(skeleton, (neck, new(0, 0, neckStart)), (head, new(0, 0, headStart)));
                var tilt = PoseHints.Check(skeleton, posed, null, room).Where(hint => hint.Axis == HintAxis.HeadTilt).ToArray();
                var once = tilt.Length == 0 ? posed : PoseHints.Fixed(skeleton, posed, tilt, null, room);
                var left = PoseHints.Check(skeleton, once, null, room).Where(hint => hint.Axis == HintAxis.HeadTilt).ToArray();
                Assertions.Check(left.Length == 0,
                    $"{(room == null ? "no room" : $"nodding ±{amplitude}°")}, neck/head {neckStart:F1}/{headStart:F1}°: the tilt clears in one click " +
                    $"(to {Angles(once, neck).Z:F2}/{Angles(once, head).Z:F2}°{(left.Length > 0 ? $", {left[0].Degrees:F2}° left" : "")})");
            }
        }

        // The base past by itself (the elbow 10° past its bend's straight edge), the edit a 5° twist on it: frozen or playing, no hint.
        MotionTransform[] Past(double t) => NaturalScenarios.Posed(skeleton, (elbow, new(0, 0, limit.SwingZ.Hi + 10 + .3f * Wave(t))));
        var playing = SwingRoom(skeleton, Past, 25, 1d / 30);
        var frozen = new BaseSwing();
        for (var i = 0; i <= 300; i++)
            frozen.Add(201, skeleton, Past(25), 15 + i / 30d);
        var pastLocal = MotionMath.LocalSpace(skeleton, Past(25));
        pastLocal[elbow] = pastLocal[elbow] with { Rotation = Quaternion.Normalize(pastLocal[elbow].Rotation * Quaternion.CreateFromAxisAngle(Vector3.UnitX, 5 * MathF.PI / 180)) };
        var twisted = MotionMath.ModelSpace(skeleton, pastLocal);
        var (playingSaid, frozenSaid) = (PoseHints.Check(skeleton, twisted, Elbow, playing), PoseHints.Check(skeleton, twisted, Elbow, frozen.For(201, skeleton)));
        Assertions.Check(frozen.For(201, skeleton) != null && playingSaid.Count == 0 && frozenSaid.SequenceEqual(playingSaid),
            $"a base 10° past by itself with a 5° twist edited on: playing and frozen say the same ({playingSaid.Count} and {frozenSaid.Count} hints)");

        // A Fix that changes nothing (its hint stale) is no undo step, so the editor says nothing changed.
        var captures = new PoseCaptures();
        var store = new EditStore();
        var history = new PoseHistory();
        var gestures = new PoseGestures(store, history, captures);
        var basePose = Coupled(25);
        var bent = OffsetConverter.Placed(partial, basePose, OffsetConverter.ToOffsets(partial, basePose, NaturalScenarios.Posed(skeleton, (elbow, Angles(basePose, elbow) + new Vector3(20, 0, 0)))));
        var offsets = OffsetConverter.ToOffsets(partial, basePose, bent);
        for (var b = 0; b < offsets.Length; b++)
            if (!offsets[b].IsIdentity)
                store.Set(new BoneKey(Key.ObjectIndex, Key.Slot, Key.Partial, partial.Bones[b].Name), offsets[b]);
        PoseFixture.Frame(captures, store, partial, basePose, Key);
        var before2 = store.Snapshot;
        var stale = new PoseHint("j_ude_b_l", MotionSide.Left, HintAxis.Bend, 5, HintSeverity.Warn);
        var sent = gestures.Begin(Key) && gestures.Update(pose => PoseHints.Fixed(skeleton, pose, [stale], null, rooms[25]));
        gestures.End();
        Assertions.Check(sent && history.UndoCount(Key.ObjectIndex) == 0 && EditStore.SameActor(before2, store.Snapshot, Key.ObjectIndex),
            "a Fix with nothing to place leaves the edits as they were and no undo step");
    }

    /// <summary>
    /// The kept turns read the posed cycle exactly at 60 reads a second, also for a base swinging at 3 and 6 Hz, and within a hundredth of a
    /// degree on an idle at 360 (smooth edits: no twist or swing past 150°, where the angles jump); the room's own band is every read's.
    /// </summary>
    static void SwingReadsEveryFrame()
    {
        var (_, skeleton, at) = Setup();
        var elbow = at("j_ude_b_l");
        var rest = skeleton.Bones[elbow].Reference.Rotation;
        foreach (var (hz, fps, within) in new[] { (.1, 60, .01f), (3d, 60, .2f), (6d, 60, .2f), (.1, 360, .01f) })
        {
            Vector3 Swung(double t) => new((float)(10 + 20 * Math.Sin(2 * Math.PI * hz * t + 1.3)), (float)(4 * Math.Sin(2 * Math.PI * hz * t + .4)),
                (float)(-70 + 25 * Math.Sin(2 * Math.PI * hz * t)));
            var random = new Random(7);
            var worst = 0f;
            for (var trial = 0; trial < 4; trial++)
            {
                var end = 20 + random.NextDouble() * 10;
                var swing = new BaseSwing();
                var reads = new List<(double Seconds, Quaternion Turn)>();
                for (var i = 0; end - 10.5 + i / (double)fps <= end + 1e-9; i++)
                {
                    var s = end - 10.5 + i / (double)fps;
                    swing.Add(201, skeleton, NaturalScenarios.Posed(skeleton, (elbow, Swung(s))), s);
                    reads.Add((s, JointLimits.FromAngles(rest, Swung(s))));
                }
                var room = swing.For(201, skeleton)!;
                var oldest = (long)Math.Floor((reads[^1].Seconds - BaseSwing.Window) / BaseSwing.Bucket);
                var held = reads.Where(read => (long)Math.Floor(read.Seconds / BaseSwing.Bucket) >= oldest).Select(read => read.Turn).ToArray();
                for (var e = 0; e < 10; e++)
                {
                    var edit = RandomTurn(random, 150);
                    if (!held.All(turn => JointLimits.Angles(rest, turn * edit) is var a && MathF.Abs(a.X) < 150 && new Vector2(a.Y, a.Z).Length() < 150))
                        continue;
                    var posed = Quaternion.Normalize(reads[^1].Turn * edit);
                    var near = JointLimits.Angles(rest, posed);
                    var (least, most) = room.Band(elbow, room.Edit(elbow, posed), near);
                    var (exactLeast, exactMost) = (near, near);
                    foreach (var turn in held)
                    {
                        var a = JointLimits.Angles(rest, turn * edit);
                        // The twist read across ±180° as the room reads it.
                        a = a with { X = MathF.Abs(a.X) > 90 && MathF.Abs(near.X) > 90 && MathF.Abs(a.X - near.X) > 180 ? a.X + MathF.CopySign(360, near.X) : a.X };
                        (exactLeast, exactMost) = (Vector3.Min(exactLeast, a), Vector3.Max(exactMost, a));
                    }
                    var off = Vector3.Max(Vector3.Abs(least - exactLeast), Vector3.Abs(most - exactMost));
                    worst = MathF.Max(worst, MathF.Max(off.X, MathF.Max(off.Y, off.Z)));
                }
            }
            Assertions.Check(worst < within, $"a base swinging at {hz} Hz read {fps} times a second: the room's band within {worst:F3}° of every read's (under {within}°)");
        }
    }

    /// <summary>
    /// A check done a few joints a frame (<see cref="PoseHintCheck"/>): stepped to its end it finds exactly what one done at once does, with the
    /// base read on between the steps the same joints and axes, in a step for every few edited joints and one more at most; one with nothing
    /// edited, or a pose that doesn't fit, is done in the first step.
    /// </summary>
    static void CheckInSteps()
    {
        var (_, skeleton, at) = Setup();
        static float Wave(double t) => MathF.Sin((float)(2 * Math.PI * t / 10));
        MotionTransform[] Base(double t) => NaturalScenarios.Posed(skeleton, (at("j_ude_b_l"), new(0, 0, -60 + 10 * Wave(t))), (at("j_kubi"), new(0, 0, 4 * Wave(t))));
        var swing = new BaseSwing();
        var time = 0d;
        for (; time <= 10; time += 1d / 60)
            swing.Add(201, skeleton, Base(time), time);
        var limited = Enumerable.Range(0, skeleton.Bones.Length).Where(b => skeleton.Bones[b].Parent >= 0 && JointLimits.For(skeleton, b) != null).ToArray();
        var posed = NaturalScenarios.Posed(skeleton, [.. limited.Select(b => (b, new Vector3(70, 50, 80)))]);
        int Steps(PoseHintCheck check, Action? between = null)
        {
            var steps = 1;
            for (; !check.Step(PoseHintCheck.JointsAFrame); steps++)
                between?.Invoke();
            return steps;
        }
        foreach (var (what, room) in new[] { ("no room", null), ("a swinging base", swing.For(201, skeleton)) })
        {
            var whole = PoseHints.Check(skeleton, posed, null, room);
            var stepped = new PoseHintCheck(skeleton, posed, null, room);
            var steps = Steps(stepped);
            Assertions.Check(whole.Count > limited.Length && whole.Any(hint => hint.Axis == HintAxis.HeadTilt) && stepped.Hints.SequenceEqual(whole) &&
                             steps >= limited.Length / PoseHintCheck.JointsAFrame && steps <= limited.Length / PoseHintCheck.JointsAFrame + 2,
                $"{what}: {limited.Length} joints in {steps} steps find the {whole.Count} hints one check does, in the same order");
        }
        var before = PoseHints.Check(skeleton, posed, null, swing.For(201, skeleton));
        var going = new PoseHintCheck(skeleton, posed, null, swing.For(201, skeleton));
        Steps(going, () => swing.Add(201, skeleton, Base(time += 1d / 60), time));
        Assertions.Check(going.Hints.Select(hint => hint.Key).Order().SequenceEqual(before.Select(hint => hint.Key).Order()) &&
                         going.Hints.All(hint => MathF.Abs(hint.Degrees - before.First(other => other.Key == hint.Key).Degrees) < .5f),
            "the base read on between the steps: the same hints, within half a degree");
        var untouched = new PoseHintCheck(skeleton, posed, _ => false, swing.For(201, skeleton));
        Assertions.Check(untouched.Step(PoseHintCheck.JointsAFrame) && untouched.Hints.Count == 0 && new PoseHintCheck(skeleton, []).Step(1),
            "nothing edited, or a pose that doesn't fit: done in one step, no hints");
    }

    /// <summary>
    /// The reads themselves: a second read in the same moment isn't a freeze; a base that didn't move at all (motion frozen) has no room; a
    /// long gap only drops what is older than the window; another actor or forgetting it starts again; and the base pose a capture holds is
    /// the game's, so an edit, its reset and their undo and redo leave the swing as it was.
    /// </summary>
    static void SwingReads()
    {
        var (partial, skeleton, at) = Setup();
        var elbow = at("j_ude_b_l");
        var bend = Limit(skeleton, elbow).SwingZ;
        MotionTransform[] Base(double t) => NaturalScenarios.Posed(skeleton, (elbow, new(0, 0, -60 + 9 * MathF.Sin((float)(2 * Math.PI * t / 10)))));
        float Swing(BaseSwing swing, int actor = 201) => swing.For(actor, skeleton) is { } room ? room.Of(elbow).Up.Z + room.Of(elbow).Down.Z : -1;
        var swing = new BaseSwing();
        for (var t = 0d; t <= 10; t += .25)
            swing.Add(201, skeleton, Base(t), t);
        Assertions.Require(MathF.Abs(Swing(swing) - 18) < .2f, $"the elbow swings 18° ({Swing(swing):F2}°)");
        swing.Add(201, skeleton, Base(10), 10.05);
        Assertions.Check(MathF.Abs(Swing(swing) - 18) < .2f, "a second read in the same moment isn't taken for a freeze");
        swing.Add(201, skeleton, Base(10), 15);
        Assertions.Check(Swing(swing) > 8, $"after a 5 s gap the same pose only drops the reads older than the window: the last 5 s (half a cycle) are kept ({Swing(swing):F2}°)");
        swing.Add(201, skeleton, Base(10), 15.5);
        Assertions.Check(Swing(swing) == 0, "a base pose that didn't move at all for half a second (motion frozen) has no swing left");
        for (var t = 0d; t <= 2; t += .25)
            swing.Add(201, skeleton, Base(t), 20 + t);
        Assertions.Check(swing.For(201, skeleton) != null && swing.For(202, skeleton) == null, "the swing is the actor's own");
        swing.Add(202, skeleton, Base(0), 23);
        Assertions.Check(swing.For(201, skeleton) == null, "another actor starts the reads again");
        swing.Add(202, skeleton, Base(1), 23.25);
        swing.ForgetActor(202);
        Assertions.Check(swing.For(202, skeleton) == null, "and so does forgetting the actor (it went)");
        // Through the writer: the base pose a capture holds is the game's, so an edit, its reset and their undo leave the swing as it was.
        var captures = new PoseCaptures();
        var store = new EditStore();
        var history = new PoseHistory();
        var gestures = new PoseGestures(store, history, captures);
        var tracked = new BaseSwing();
        var time = 0d;
        void Read()
        {
            tracked.Add(Key.ObjectIndex, skeleton, PoseFixture.Frame(captures, store, partial, Base(time), Key).Base, time);
            time += .25;
        }
        for (var i = 0; i < 40; i++)
            Read();
        var before = Swing(tracked, Key.ObjectIndex);
        Assertions.Require(gestures.Begin(Key) && gestures.Update(_ => NaturalScenarios.Posed(skeleton, (elbow, new(0, 0, bend.Hi + 30)))) &&
                           gestures.End(), "an edit on the elbow");
        Read();
        Assertions.Check(gestures.ResetActor(Key.ObjectIndex), "the actor's pose is reset");
        Read();
        Assertions.Check(gestures.Undo(Key.ObjectIndex) && gestures.Undo(Key.ObjectIndex) && gestures.Redo(Key.ObjectIndex), "undone and redone");
        Read();
        var after = Swing(tracked, Key.ObjectIndex);
        Assertions.Check(MathF.Abs(after - before) < .5f && before > 17, $"an edit, a reset, an undo and a redo leave the tracked swing ({before:F2}° then {after:F2}°)");
    }

    /// <summary>The editor's path: the hints read the base pose with the stored offsets; Fix and Fix all each run one gesture, one undo step.</summary>
    static void FixAndFixAllOneUndoStepEach()
    {
        var (partial, skeleton, at) = Setup();
        var (elbow, knee) = (at("j_ude_b_l"), at("j_asi_b_l"));
        var captures = new PoseCaptures();
        var store = new EditStore();
        var history = new PoseHistory();
        var gestures = new PoseGestures(store, history, captures);
        var basePose = NaturalScenarios.Posed(skeleton, (at("j_ude_a_l"), new(10, 20, -30)));
        var bent = NaturalScenarios.Posed(skeleton, (at("j_ude_a_l"), new(10, 20, -30)), (elbow, new(0, 0, Limit(skeleton, elbow).SwingZ.Hi + 30)),
            (knee, new(0, 0, Limit(skeleton, knee).SwingZ.Lo - 40)));
        var offsets = OffsetConverter.ToOffsets(partial, basePose, bent);
        for (var b = 0; b < offsets.Length; b++)
            if (!offsets[b].IsIdentity)
                store.Set(new BoneKey(Key.ObjectIndex, Key.Slot, Key.Partial, partial.Bones[b].Name), offsets[b]);
        var capture = PoseFixture.Frame(captures, store, partial, basePose, Key);
        var source = PoseHints.Source(capture, store.Snapshot, Key);
        Assertions.Check(PoseFixture.FirstDifference(source, capture.Final) < 0, "the hints read the pose the writer shows");
        var hints = PoseHints.Check(skeleton, source);
        Assertions.Check(hints.Count == 2, "the elbow and the knee are flagged");

        var elbowHint = hints.First(hint => hint.Bone == "j_ude_b_l");
        Assertions.Check(gestures.Begin(Key) && gestures.Update(pose => PoseHints.Fixed(skeleton, pose, [elbowHint])) && gestures.End() &&
                         history.UndoCount(Key.ObjectIndex) == 1, "Fix is one gesture, one undo step");
        capture = PoseFixture.Frame(captures, store, partial, basePose, Key);
        var left = PoseHints.Check(skeleton, PoseHints.Source(capture, store.Snapshot, Key));
        Assertions.Check(left.Count == 1 && left[0].Bone == "j_asi_b_l", "only the knee is left");

        Assertions.Check(gestures.Begin(Key) && gestures.Update(pose => PoseHints.Fixed(skeleton, pose, left)) && gestures.End() &&
                         history.UndoCount(Key.ObjectIndex) == 2, "Fix all is one more undo step");
        capture = PoseFixture.Frame(captures, store, partial, basePose, Key);
        Assertions.Check(PoseHints.Check(skeleton, PoseHints.Source(capture, store.Snapshot, Key)).Count == 0, "nothing is left");

        Assertions.Check(gestures.Undo(Key.ObjectIndex), "undo takes Fix all back");
        capture = PoseFixture.Frame(captures, store, partial, basePose, Key);
        var undone = PoseHints.Check(skeleton, PoseHints.Source(capture, store.Snapshot, Key));
        Assertions.Check(undone.Count == 1 && undone[0].Bone == "j_asi_b_l", "and the knee's hint comes back, read straight from the edits");
    }

    /// <summary>
    /// Only bones that carry an edit are flagged: a base pose (the game's animation) past a range shows nothing until the bone is edited; the
    /// neck and head's tilt shows when either is edited.
    /// </summary>
    static void OnlyEditedBonesFlagged()
    {
        var (partial, skeleton, at) = Setup();
        var (elbow, wrist, neck, head) = (at("j_ude_b_l"), at("j_te_l"), at("j_kubi"), at("j_kao"));
        var posed = NaturalScenarios.Posed(skeleton, (elbow, new(0, 0, Limit(skeleton, elbow).SwingZ.Hi + 20)), (wrist, new(Limit(skeleton, wrist).Twist.Hi + 10, 0, 0)),
            (neck, new(0, 0, 40)), (head, new(0, 0, 35)));
        Assertions.Check(PoseHints.Check(skeleton, posed).Count == 3, "every bone counted as edited: the elbow, the wrist and the tilt");
        Assertions.Check(PoseHints.Check(skeleton, posed, _ => false).Count == 0, "no bone edited: no hint, however far past");
        var elbowOnly = PoseHints.Check(skeleton, posed, b => b == elbow);
        Assertions.Check(elbowOnly.Count == 1 && elbowOnly[0].Bone == "j_ude_b_l", "the edited elbow is flagged, the unedited wrist below it isn't");
        Assertions.Check(PoseHints.Check(skeleton, posed, b => b == head) is [{ Axis: HintAxis.HeadTilt }] && PoseHints.Check(skeleton, posed, b => b == neck) is [{ Axis: HintAxis.HeadTilt }],
            "the tilt shows with the head or the neck edited");

        // The editor's path: the base pose (as an animation) holds the elbow past its range; the edit store decides.
        var captures = new PoseCaptures();
        var store = new EditStore();
        var capture = PoseFixture.Frame(captures, store, partial, posed, Key);
        Assertions.Check(PoseHints.Check(skeleton, PoseHints.Source(capture, store.Snapshot, Key), PoseHints.Edited(partial, store.Snapshot, Key)).Count == 0,
            "an animation alone past its ranges: no hint");
        store.Set(new BoneKey(Key.ObjectIndex, Key.Slot, Key.Partial, "j_ude_b_l"), BoneOffset.Identity with { Position = new Vector3(0, 0, .001f) });
        capture = PoseFixture.Frame(captures, store, partial, posed, Key);
        var edited = PoseHints.Check(skeleton, PoseHints.Source(capture, store.Snapshot, Key), PoseHints.Edited(partial, store.Snapshot, Key));
        Assertions.Check(edited.Count == 1 && edited[0].Bone == "j_ude_b_l", "the same elbow given an edit: flagged");
        store.Set(new BoneKey(Key.ObjectIndex, Key.Slot, Key.Partial, "j_ude_b_l"), BoneOffset.Identity);
        Assertions.Check(!PoseHints.Edited(partial, store.Snapshot, Key)(elbow) && !PoseHints.Edited(partial, store.Snapshot, Key)(-1),
            "an identity offset is no edit; a bone outside the partial neither");
    }

    static void IgnorePerActorUntilCleared()
    {
        var book = new PoseHintBook();
        var elbow = new PoseHint("j_ude_b_l", MotionSide.Left, HintAxis.Bend, 20, HintSeverity.Bad, true);
        var elbowTwist = new PoseHint("j_ude_b_l", MotionSide.Left, HintAxis.Twist, 6, HintSeverity.Warn);
        var knee = new PoseHint("j_asi_b_r", MotionSide.Right, HintAxis.Bend, 8, HintSeverity.Warn, true);
        List<PoseHint> All() => [elbow, elbowTwist, knee];
        Assertions.Check(book.For(201).Count == 0, "no hints before the first check");
        book.Store(201, null, null, 0, All());
        book.Store(202, null, null, 0, All());
        var before = book.For(201);
        Assertions.Check(ReferenceEquals(before, book.For(201)), "the same list until the hints change");
        book.Ignore(201, elbow);
        Assertions.Check(book.For(201).Count == 2 && !book.For(201).Contains(elbow) && book.For(201).Contains(elbowTwist), "Ignore hides that bone's axis only");
        Assertions.Check(book.For(202).Count == 3, "on that actor only");
        book.Store(201, null, null, 15, All());
        Assertions.Check(book.For(201).Count == 2 && book.IgnoredOn(201).SequenceEqual(["j_ude_b_l:Bend"]), "the ignore outlasts the next check");
        book.ForgetActor(201);
        Assertions.Check(book.For(201).Count == 0 && book.IgnoredOn(201).Count == 0, "the actor untracked: its hints and ignores go");
        book.Store(201, null, null, 30, All());
        Assertions.Check(book.For(201).Count == 3, "a new actor at that index sees every hint");
        book.Ignore(202, knee);
        book.Clear();
        Assertions.Check(book.For(202).Count == 0 && book.IgnoredOn(202).Count == 0, "GPose ending clears every actor");
        book.Store(202, null, null, 0, All());
        Assertions.Check(book.For(202).Count == 3, "and the ignores with it");
    }

    static void WhenToCheckAgain()
    {
        var book = new PoseHintBook();
        object edits = new object(), partial = new object(), newer = new object();
        Assertions.Check(book.Due(201, edits, partial, 100, false, false), "the first check is due");
        Assertions.Check(!book.Due(201, edits, partial, 100, true, false), "never under a gesture");
        book.Store(201, edits, partial, 100, []);
        Assertions.Check(!book.Due(201, edits, partial, 101, false, false), "nothing changed: not due");
        Assertions.Check(book.Due(201, newer, partial, 101, false, false), "the edits changed (an edit, undo, reset, import): due at once");
        Assertions.Check(!book.Due(201, newer, partial, 101, true, false), "but not while a drag is under way");
        Assertions.Check(book.Due(201, edits, new object(), 101, false, false), "the body rebuilt: due");
        Assertions.Check(book.Due(202, edits, partial, 101, false, false), "another actor picked: due");
        Assertions.Check(!book.Due(201, edits, partial, 110, false, false) && book.Due(201, edits, partial, 100 + PoseHintBook.Interval, false, false),
            "nothing changed (the base pose may have: an animation played, paused or seeked, a freeze): every 15 frames");
        Assertions.Check(!book.Due(201, edits, partial, 100 + PoseHintBook.Interval, true, false), "but never under a gesture");
        Assertions.Check(!book.Due(201, newer, partial, 105, false, true) && book.Due(201, newer, partial, 115, false, true),
            "a preview's changes: at most every 15 frames");
        book.Invalidate();
        Assertions.Check(book.Due(201, edits, partial, 101, false, false), "invalidated: due");

        var elbow = new PoseHint("j_ude_b_l", MotionSide.Left, HintAxis.Bend, 20, HintSeverity.Bad, true);
        book.Store(201, edits, partial, 200, [elbow]);
        var shown = book.For(201);
        book.Store(201, edits, partial, 215, [elbow]);
        Assertions.Check(ReferenceEquals(shown, book.For(201)) && !book.Due(201, edits, partial, 216, false, false), "a recheck with the same hints keeps the list and counts as a check");
        book.Store(201, edits, partial, 230, [elbow with { Degrees = 21 }]);
        Assertions.Check(!ReferenceEquals(shown, book.For(201)) && book.For(201)[0].Degrees == 21, "changed hints: a new list");
    }

    static void RingsSetting()
    {
        Assertions.Check(new Configuration().ShowHintRings, "a new configuration rings hinted bones");
        var older = JsonNode.Parse(JsonSerializer.Serialize(new Configuration { AllowAxisFlip = false }))!.AsObject();
        older.Remove(nameof(Configuration.ShowHintRings));
        var loaded = JsonSerializer.Deserialize<Configuration>(older.ToJsonString())!;
        Assertions.Check(loaded.ShowHintRings && !loaded.AllowAxisFlip, "a file saved before it loads with the rings on, the rest unchanged");
        var read = JsonSerializer.Deserialize<Configuration>(JsonSerializer.Serialize(new Configuration { ShowHintRings = false }))!;
        Assertions.Check(!read.ShowHintRings, "switched off, it reads back off");
    }
}
