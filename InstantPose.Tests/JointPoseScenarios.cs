using System.Collections.Immutable;
using System.Numerics;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// Joints to pose (<see cref="JointPose"/>) on Brio's T-pose: the rest poses' hinge signs, the reference given back, heading, known
/// limb turns, straight and unseen limbs, mirroring, and seeded random poses rebuilt through <see cref="JointRig"/>.
/// </summary>
internal static class JointPoseScenarios
{
    public static void Run()
    {
        Scenarios.Run(HingeSigns);
        Scenarios.Run(ReferenceGivesReference);
        Scenarios.Run(HeadingIsIgnored);
        Scenarios.Run(LyingStaysLying);
        Scenarios.Run(KnownArmAndLeg);
        Scenarios.Run(StraightLimbKeepsTwist);
        Scenarios.Run(UnseenJointsLeaveBonesOut);
        Scenarios.Run(MissingReferenceBones);
        Scenarios.Run(MirroredJointsMirrorThePose);
        Scenarios.Run(RandomPosesRoundTrip);
        Scenarios.Run(ChestPitchTipsTheChest);
        Scenarios.Run(ZeroChestPitchChangesNothing);
        Scenarios.Run(BentElbowHelperHalfway);
        Scenarios.Run(HandRollHalvesOnWristHelper);
        Scenarios.Run(UpperArmTwistHalvesBackOnShoulderHelper);
        Scenarios.Run(ArmCarriedWithChestLeavesShoulderHelperAtRest);
        Scenarios.Run(RestArmLeavesHelpersAtReference);
        Scenarios.Run(UnseenDriversLeaveHelpersOut);
    }

    // The trunk and head bones, and each side's limbs and arm helpers, a full set of joints writes.
    static readonly string[] Written =
    [
        "j_kosi", "j_sebo_a", "j_sebo_b", "j_sebo_c", "j_kubi", "j_kao",
        .. new[] { "_l", "_r" }.SelectMany(s => new[] { "j_ude_a" + s, "j_ude_b" + s, "j_te" + s, "j_asi_a" + s, "j_asi_b" + s, "j_asi_c" + s, "j_asi_d" + s }),
        .. new[] { "_l", "_r" }.SelectMany(s => new[] { "n_hkata" + s, "n_hhiji" + s, "n_hte" + s }),
    ];

    static PoseFile TPose() => BuiltInPoses.Load(BuiltInPoses.TPose).File;

    static Vector3 At(PoseFile pose, string bone) => pose.Bones[bone].Position;

    static Quaternion Rot(PoseFile pose, string bone) => Quaternion.Normalize(pose.Bones[bone].Rotation);

    /// <summary>The model-space turn a built pose gives <paramref name="bone"/> from the reference.</summary>
    static Quaternion Delta(PoseFile pose, PoseFile reference, string bone) => Quaternion.Normalize(Rot(pose, bone) * Quaternion.Inverse(Rot(reference, bone)));

    /// <summary>The angle between two turns, in degrees, read with atan2 so tiny ones keep their precision.</summary>
    static double Degrees(Quaternion a, Quaternion b)
    {
        var d = Quaternion.Normalize(a) * Quaternion.Inverse(Quaternion.Normalize(b));
        return 2 * Math.Atan2(new Vector3(d.X, d.Y, d.Z).Length(), Math.Abs(d.W)) * 180 / Math.PI;
    }

    static double Degrees(Vector3 a, Vector3 b) => Math.Atan2(Vector3.Cross(a, b).Length(), Vector3.Dot(a, b)) * 180 / Math.PI;

    static Dictionary<BodyJoint, JointSample> Turned(IReadOnlyDictionary<BodyJoint, JointSample> joints, Quaternion turn) =>
        joints.ToDictionary(pair => pair.Key, pair => pair.Value with { Position = Vector3.Transform(pair.Value.Position, turn) });

    static void Set(Dictionary<BodyJoint, JointSample> joints, BodyJoint joint, Vector3 at) => joints[joint] = new JointSample(at, 1);

    static Quaternion About(Vector3 axis, float degrees) => Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), degrees * MathF.PI / 180);

    /// <summary>The largest angle between the same bones' rotations in two poses, and whether both have the same bones.</summary>
    static (double Worst, bool SameBones) Compare(PoseFile a, PoseFile b) =>
        (a.Bones.Keys.Where(b.Bones.ContainsKey).Select(bone => Degrees(Rot(a, bone), Rot(b, bone))).DefaultIfEmpty(0).Max(),
         a.Bones.Keys.ToHashSet().SetEquals(b.Bones.Keys));

    static void HingeSigns()
    {
        var pose = BuiltInPoses.Load(BuiltInPoses.APose).File;
        foreach (var s in new[] { "_l", "_r" })
        {
            var u = At(pose, "j_ude_b" + s) - At(pose, "j_ude_a" + s);
            var f = At(pose, "j_te" + s) - At(pose, "j_ude_b" + s);
            var t = At(pose, "j_asi_b" + s) - At(pose, "j_asi_a" + s);
            var shin = At(pose, "j_asi_d" + s) - At(pose, "j_asi_c" + s);
            var (elbow, knee) = (Degrees(u, f), Degrees(t, shin));
            if (elbow > 3)
                Assertions.Check(Degrees(Vector3.Cross(u, f), Vector3.Transform(-Vector3.UnitZ, Rot(pose, "j_ude_b" + s))) < 1,
                    $"A-pose {s}: the elbow (bent {elbow:F2} degrees) bends about j_ude_b's -Z");
            else
                Console.WriteLine($"[SKIP] A-pose {s}: the elbow is bent only {elbow:F2} degrees");
            if (knee > 3)
                Assertions.Check(Degrees(Vector3.Cross(t, shin), Vector3.Transform(Vector3.UnitZ, Rot(pose, "j_asi_c" + s))) < 1,
                    $"A-pose {s}: the knee (bent {knee:F2} degrees) bends about j_asi_c's +Z");
            else
                Console.WriteLine($"[SKIP] A-pose {s}: the knee is bent only {knee:F2} degrees");
        }
        Assertions.Check(At(pose, "j_asi_a_l").X > 0 && At(pose, "j_asi_a_r").X < 0, "the left hip is on +X");
    }

    static void ReferenceGivesReference()
    {
        var reference = TPose();
        var pose = JointPose.Build(JointRig.Rest(reference), reference);
        Assertions.Check(pose.Bones.Keys.ToHashSet().SetEquals(Written), $"every trunk, head and limb bone is written ({pose.Bones.Count})");
        var worst = pose.Bones.Keys.Max(bone => Degrees(Rot(pose, bone), Rot(reference, bone)));
        Assertions.Check(worst < 0.01, $"the reference's own joints give its rotations back (worst {worst:F5} degrees)");
        Assertions.Check(pose.Bones.All(pair => pair.Value.Position == At(reference, pair.Key) && pair.Value.Scale == Vector3.One),
            "bones carry the reference's positions and a scale of one");
        Assertions.Check(pose.TypeName == "Instant Pose" && PoseFiles.Parse(PoseFiles.Write(pose)).Bones.Count == pose.Bones.Count, "the pose writes and reads back");
    }

    static void HeadingIsIgnored()
    {
        var reference = TPose();
        var joints = RandomPose(new Random(3), reference, false);
        var pose = JointPose.Build(joints, reference);
        foreach (var degrees in new[] { 70f, 180f })
        {
            var (worst, same) = Compare(JointPose.Build(Turned(joints, About(Vector3.UnitY, degrees)), reference), pose);
            Assertions.Check(same && worst < 0.01, $"the joints turned {degrees} degrees about +Y give the same pose (worst {worst:F5} degrees)");
        }
    }

    static void LyingStaysLying()
    {
        var reference = TPose();
        // Pitched forward a quarter turn: up becomes toward the camera, the face points down.
        var forward = About(Vector3.UnitX, 90);
        var pose = JointPose.Build(Turned(JointRig.Rest(reference), forward), reference);
        var miss = Degrees(Delta(pose, reference, "j_kosi"), forward);
        Assertions.Check(miss < 0.1, $"a pose lying face down keeps j_kosi pitched 90 degrees (off by {miss:F4})");
        var head = Degrees(Delta(pose, reference, "j_kao"), forward);
        Assertions.Check(head < 0.1, $"and the head with it (off by {head:F4})");
    }

    static void KnownArmAndLeg()
    {
        var reference = TPose();
        var joints = JointRig.Rest(reference);
        var q = About(new Vector3(0.4f, 1, -0.3f), 63);
        foreach (var (s, left) in new[] { ("_l", true), ("_r", false) })
        {
            var elbowHinge = About(Vector3.Transform(-Vector3.UnitZ, Rot(reference, "j_ude_b" + s)), 90);
            var shoulder = joints[left ? BodyJoint.LeftShoulder : BodyJoint.RightShoulder].Position;
            var elbow = shoulder + Vector3.Transform(At(reference, "j_ude_b" + s) - At(reference, "j_ude_a" + s), q);
            var forearm = q * elbowHinge;
            var wrist = elbow + Vector3.Transform(At(reference, "j_te" + s) - At(reference, "j_ude_b" + s), forearm);
            Set(joints, left ? BodyJoint.LeftElbow : BodyJoint.RightElbow, elbow);
            Set(joints, left ? BodyJoint.LeftWrist : BodyJoint.RightWrist, wrist);
            Set(joints, left ? BodyJoint.LeftIndex : BodyJoint.RightIndex, wrist + Vector3.Transform(At(reference, "j_hito_a" + s) - At(reference, "j_te" + s), forearm));
            Set(joints, left ? BodyJoint.LeftPinky : BodyJoint.RightPinky, wrist + Vector3.Transform(At(reference, "j_ko_a" + s) - At(reference, "j_te" + s), forearm));

            var kneeHinge = About(Vector3.Transform(Vector3.UnitZ, Rot(reference, "j_asi_c" + s)), 90);
            var hip = joints[left ? BodyJoint.LeftHip : BodyJoint.RightHip].Position;
            var knee = hip + Vector3.Transform(At(reference, "j_asi_b" + s) - At(reference, "j_asi_a" + s), q);
            var shin = q * kneeHinge;
            var ankle = knee + Vector3.Transform(At(reference, "j_asi_d" + s) - At(reference, "j_asi_c" + s), shin);
            Set(joints, left ? BodyJoint.LeftKnee : BodyJoint.RightKnee, knee);
            Set(joints, left ? BodyJoint.LeftAnkle : BodyJoint.RightAnkle, ankle);
            Set(joints, left ? BodyJoint.LeftToe : BodyJoint.RightToe, ankle + Vector3.Transform(At(reference, "j_asi_e" + s) - At(reference, "j_asi_d" + s), shin));
            Set(joints, left ? BodyJoint.LeftHeel : BodyJoint.RightHeel, ankle + Vector3.Transform(-Vector3.UnitY * JointRig.HeelDrop, shin));

            var pose = JointPose.Build(joints, reference);
            double Off(string bone, Quaternion want) => Degrees(Delta(pose, reference, bone), want);
            var arm = new[] { Off("j_ude_a" + s, q), Off("j_ude_b" + s, forearm), Off("j_te" + s, forearm) }.Max();
            Assertions.Check(arm < 0.01, $"{s}: an arm turned by Q and bent 90 degrees on its hinge gives j_ude_a = Q, j_ude_b and j_te = Q * hinge (worst {arm:F5})");
            var leg = new[] { Off("j_asi_a" + s, q), Off("j_asi_c" + s, shin), Off("j_asi_b" + s, MotionMath.Slerp(q, shin, 0.34f)), Off("j_asi_d" + s, shin) }.Max();
            Assertions.Check(leg < 0.01, $"{s}: a leg turned by Q and bent 90 degrees gives j_asi_a = Q, j_asi_c and j_asi_d = Q * hinge, j_asi_b between (worst {leg:F5})");
        }
    }

    static void StraightLimbKeepsTwist()
    {
        var reference = TPose();
        var joints = JointRig.Rest(reference);
        var reach = Vector3.Normalize(new Vector3(0.3f, -0.5f, 0.8f));
        var shoulder = joints[BodyJoint.LeftShoulder].Position;
        Set(joints, BodyJoint.LeftElbow, shoulder + reach * 0.3f);
        Set(joints, BodyJoint.LeftWrist, shoulder + reach * 0.55f);
        var down = Vector3.Normalize(new Vector3(0.2f, -1, 0.5f));
        var hip = joints[BodyJoint.LeftHip].Position;
        Set(joints, BodyJoint.LeftKnee, hip + down * 0.4f);
        Set(joints, BodyJoint.LeftAnkle, hip + down * 0.8f);
        var pose = JointPose.Build(joints, reference);

        var upperRest = At(reference, "j_ude_b_l") - At(reference, "j_ude_a_l");
        var upper = PinSolver.Between(upperRest, reach);
        var lower = PinSolver.Between(Vector3.Transform(At(reference, "j_te_l") - At(reference, "j_ude_b_l"), upper), reach) * upper;
        var arm = Math.Max(Degrees(Delta(pose, reference, "j_ude_a_l"), upper), Degrees(Delta(pose, reference, "j_ude_b_l"), lower));
        Assertions.Check(arm < 0.01, $"a straight arm takes the smallest turns onto its line (worst {arm:F5})");
        var shortest = Math.Abs(Degrees(Delta(pose, reference, "j_ude_a_l"), Quaternion.Identity) - Degrees(upperRest, reach));
        Assertions.Check(shortest < 0.01, $"the upper arm turns no further than the angle between the lines (off by {shortest:F5})");

        var thigh = PinSolver.Between(At(reference, "j_asi_b_l") - At(reference, "j_asi_a_l"), down);
        var shin = PinSolver.Between(Vector3.Transform(At(reference, "j_asi_d_l") - At(reference, "j_asi_c_l"), thigh), down) * thigh;
        var leg = new[]
        {
            Degrees(Delta(pose, reference, "j_asi_a_l"), thigh), Degrees(Delta(pose, reference, "j_asi_c_l"), shin),
            Degrees(Delta(pose, reference, "j_asi_b_l"), MotionMath.Slerp(thigh, shin, 0.34f)),
        }.Max();
        Assertions.Check(leg < 0.01, $"a straight leg too (worst {leg:F5})");
    }

    static void UnseenJointsLeaveBonesOut()
    {
        var reference = TPose();
        var joints = JointRig.Rest(reference);
        joints[BodyJoint.LeftWrist] = joints[BodyJoint.LeftWrist] with { Visibility = 0.2f };
        joints[BodyJoint.RightAnkle] = joints[BodyJoint.RightAnkle] with { Visibility = 0.1f };
        joints[BodyJoint.RightWrist] = joints[BodyJoint.RightWrist] with { Visibility = 0.5f };
        var pose = JointPose.Build(joints, reference);
        Assertions.Check(pose.Bones.ContainsKey("j_ude_a_l") && !pose.Bones.ContainsKey("j_ude_b_l") && !pose.Bones.ContainsKey("j_te_l"),
            "an unseen wrist writes only the upper arm (not the forearm or the hand)");
        Assertions.Check(pose.Bones.ContainsKey("j_asi_a_r") && !pose.Bones.ContainsKey("j_asi_b_r") && !pose.Bones.ContainsKey("j_asi_c_r") &&
                         !pose.Bones.ContainsKey("j_asi_d_r"), "an unseen ankle writes only the thigh (not the knee, the shin or the foot)");
        Assertions.Check(pose.Bones.ContainsKey("j_ude_b_r"), "a joint exactly as sure as the minimum counts as seen");

        joints = JointRig.Rest(reference);
        joints[BodyJoint.LeftElbow] = joints[BodyJoint.LeftElbow] with { Visibility = 0 };
        pose = JointPose.Build(joints, reference);
        Assertions.Check(!pose.Bones.ContainsKey("j_ude_a_l") && !pose.Bones.ContainsKey("j_ude_b_l") && pose.Bones.ContainsKey("j_te_l"),
            "an unseen elbow writes neither arm bone (the hand still has its wrist, index and pinky)");

        joints = JointRig.Rest(reference);
        joints[BodyJoint.LeftHip] = joints[BodyJoint.LeftHip] with { Visibility = 0 };
        joints[BodyJoint.Nose] = joints[BodyJoint.Nose] with { Visibility = 0 };
        pose = JointPose.Build(joints, reference);
        Assertions.Check(!pose.Bones.ContainsKey("j_kosi") && !pose.Bones.ContainsKey("j_sebo_a") && pose.Bones.ContainsKey("j_sebo_c") &&
                         !pose.Bones.ContainsKey("j_kao") && !pose.Bones.ContainsKey("j_kubi"),
            "an unseen hip leaves the pelvis and the lower spine out; an unseen nose the head and neck");
        Assertions.Check(Degrees(Rot(pose, "j_sebo_c"), Rot(reference, "j_sebo_c")) < 0.01, "the chest, held upright by +Y on both sides, stays the reference's");
    }

    static void MissingReferenceBones()
    {
        var full = TPose();
        var reference = full with { Bones = full.Bones.Remove("j_asi_c_l").Remove("j_ude_a_r") };
        var pose = JointPose.Build(JointRig.Rest(full), reference);
        Assertions.Check(pose.Bones.ContainsKey("j_asi_a_l") && !pose.Bones.ContainsKey("j_asi_b_l") && !pose.Bones.ContainsKey("j_asi_c_l"),
            "a reference without the shin bone gets the thigh alone");
        Assertions.Check(!pose.Bones.ContainsKey("j_ude_b_r") && !pose.Bones.ContainsKey("j_sebo_c") && pose.Bones.ContainsKey("j_kosi"),
            "a reference without a shoulder bone gets no chest or arm on that side; the pelvis stays");
    }

    static BodyJoint Swap(BodyJoint joint)
    {
        var name = joint.ToString();
        return name.StartsWith("Left", StringComparison.Ordinal) ? Enum.Parse<BodyJoint>("Right" + name[4..])
            : name.StartsWith("Right", StringComparison.Ordinal) ? Enum.Parse<BodyJoint>("Left" + name[5..])
            : joint;
    }

    static string Swap(string bone) => bone.EndsWith("_l", StringComparison.Ordinal) ? bone[..^2] + "_r"
        : bone.EndsWith("_r", StringComparison.Ordinal) ? bone[..^2] + "_l"
        : bone;

    // A turn seen in a mirror across the YZ plane (x negated).
    static Quaternion Mirror(Quaternion q) => new(q.X, -q.Y, -q.Z, q.W);

    static void MirroredJointsMirrorThePose()
    {
        var reference = TPose();
        var worst = 0.0;
        var same = true;
        for (var seed = 0; seed < 10; seed++)
        {
            var joints = RandomPose(new Random(200 + seed), reference, false);
            var mirrored = joints.ToDictionary(pair => Swap(pair.Key), pair => pair.Value with { Position = pair.Value.Position * new Vector3(-1, 1, 1) });
            var pose = JointPose.Build(joints, reference);
            var other = JointPose.Build(mirrored, reference);
            same &= pose.Bones.Keys.Select(Swap).ToHashSet().SetEquals(other.Bones.Keys);
            foreach (var bone in pose.Bones.Keys)
                worst = Math.Max(worst, Degrees(Delta(other, reference, Swap(bone)), Mirror(Delta(pose, reference, bone))));
        }
        Assertions.Check(same && worst < 0.5, $"mirrored joints give the mirrored pose (worst {worst:F4} degrees over 10 poses)");
    }

    static void RandomPosesRoundTrip()
    {
        var reference = TPose();
        double bent = 0, straight = 0;
        var whole = true;
        for (var seed = 0; seed < 50; seed++)
        {
            var isStraight = seed % 5 == 4;
            var joints = RandomPose(new Random(seed), reference, isStraight);
            var pose = JointPose.Build(joints, reference);
            whole &= pose.Bones.Keys.ToHashSet().SetEquals(Written);
            var aligned = JointPose.Align(joints, reference);
            var rebuilt = JointRig.Joints(JointRig.Posed(pose, reference), reference);
            var worst = Segments(aligned).Zip(Segments(rebuilt), Degrees).Max();
            if (isStraight)
                straight = Math.Max(straight, worst);
            else
                bent = Math.Max(bent, worst);
        }
        Assertions.Check(whole, "every random pose writes every bone");
        Assertions.Check(bent < 0.1, $"40 bent random poses rebuild their limb, hand and foot directions (worst {bent:F4} degrees)");
        Assertions.Check(straight < 0.1, $"10 near-straight ones too (worst {straight:F4} degrees)");
    }

    static void ChestPitchTipsTheChest()
    {
        var reference = TPose();
        var back = new JointPoseOptions { ChestPitchDegrees = -10 };
        // Upright: the chest's turn is none, so the tipped one is -10 degrees about X and the bones between follow by their shares.
        var pose = JointPose.Build(JointRig.Rest(reference), reference, back);
        var chest = Delta(pose, reference, "j_sebo_c");
        var off = new[]
        {
            Degrees(chest, About(Vector3.UnitX, -10)), Degrees(Delta(pose, reference, "j_sebo_a"), About(Vector3.UnitX, -10f / 3)),
            Degrees(Delta(pose, reference, "j_sebo_b"), About(Vector3.UnitX, -20f / 3)), Degrees(Delta(pose, reference, "j_kubi"), About(Vector3.UnitX, -5)),
            Degrees(Delta(pose, reference, "j_kosi"), Quaternion.Identity), Degrees(Delta(pose, reference, "j_kao"), Quaternion.Identity),
        }.Max();
        Assertions.Check(off < 0.01, $"an upright pose with the chest pitched -10: j_sebo_c -10 about X, j_sebo_a -10/3, j_sebo_b -20/3, j_kubi -5; pelvis and head stay (worst {off:F5})");
        var up = Vector3.Transform(Vector3.UnitY, chest);
        Assertions.Check(up.Z < -0.17f, $"negative tips the chest back: its up leans to -Z ({up.Z:F4})");

        // Rolled and turned: the tip is about the chest's own left-right axis, so its shoulder line stays where it was measured.
        var turn = About(Vector3.UnitY, 40) * About(Vector3.UnitZ, 30);
        var joints = Turned(JointRig.Rest(reference), turn);
        var plain = JointPose.Build(joints, reference);
        pose = JointPose.Build(joints, reference, back);
        var measured = Delta(plain, reference, "j_sebo_c");
        var tipped = Delta(pose, reference, "j_sebo_c");
        var own = Degrees(tipped, measured * About(Vector3.UnitX, -10));
        var line = Degrees(Vector3.Transform(Vector3.UnitX, tipped), Vector3.Transform(Vector3.UnitX, measured));
        Assertions.Check(own < 0.01 && line < 0.01, $"a rolled chest tips about its own X: measured * -10 about X (off {own:F5}), its X unmoved (off {line:F5})");
        var pelvis = Delta(plain, reference, "j_kosi");
        var head = Delta(plain, reference, "j_kao");
        var follow = new[]
        {
            Degrees(Delta(pose, reference, "j_sebo_a"), MotionMath.Slerp(pelvis, tipped, 1f / 3)), Degrees(Delta(pose, reference, "j_sebo_b"), MotionMath.Slerp(pelvis, tipped, 2f / 3)),
            Degrees(Delta(pose, reference, "j_kubi"), MotionMath.Slerp(tipped, head, 0.5f)),
            Degrees(Delta(pose, reference, "j_kosi"), pelvis), Degrees(Delta(pose, reference, "j_kao"), head),
        }.Max();
        Assertions.Check(follow < 0.01, $"and j_sebo_a, j_sebo_b and j_kubi follow the tipped chest; pelvis and head stay (worst {follow:F5})");
        // The shoulder helpers twist against the upper arm's twist under the chest, so they follow it too.
        string[] spine = ["j_sebo_a", "j_sebo_b", "j_sebo_c", "j_kubi", "n_hkata_l", "n_hkata_r"];
        Assertions.Check(pose.Bones.Keys.ToHashSet().SetEquals(plain.Bones.Keys) && plain.Bones.Keys.Except(spine).All(bone => Same(pose.Bones[bone], plain.Bones[bone])),
            "no other bone moves");
    }

    /// <summary>Whether two bones are the same bit for bit.</summary>
    static bool Same(MotionTransform a, MotionTransform b)
    {
        static IEnumerable<int> Bits(MotionTransform t) =>
            new[] { t.Position.X, t.Position.Y, t.Position.Z, t.Rotation.X, t.Rotation.Y, t.Rotation.Z, t.Rotation.W, t.Scale.X, t.Scale.Y, t.Scale.Z }
                .Select(BitConverter.SingleToInt32Bits);
        return Bits(a).SequenceEqual(Bits(b));
    }

    static void ZeroChestPitchChangesNothing()
    {
        var reference = TPose();
        var same = true;
        for (var seed = 0; seed < 10; seed++)
        {
            var joints = RandomPose(new Random(400 + seed), reference, false);
            var plain = JointPose.Build(joints, reference);
            var zero = JointPose.Build(joints, reference, new JointPoseOptions { ChestPitchDegrees = 0 });
            same &= plain.Bones.Count == zero.Bones.Count && plain.Bones.All(pair => zero.Bones.TryGetValue(pair.Key, out var other) && Same(other, pair.Value));
        }
        Assertions.Check(same, "a chest pitch of 0 gives every bone bit for bit as no options do (10 random poses)");
    }

    /// <summary>
    /// The reference's joints with one arm turned: the upper arm by <paramref name="upper"/>, the forearm by <paramref name="forearm"/>
    /// and the hand by <paramref name="hand"/>, each a model-space turn from the reference.
    /// </summary>
    static Dictionary<BodyJoint, JointSample> ArmTurned(PoseFile reference, string s, bool left, Quaternion upper, Quaternion forearm, Quaternion hand)
    {
        var joints = JointRig.Rest(reference);
        var shoulder = joints[left ? BodyJoint.LeftShoulder : BodyJoint.RightShoulder].Position;
        var elbow = shoulder + Vector3.Transform(At(reference, "j_ude_b" + s) - At(reference, "j_ude_a" + s), upper);
        var wrist = elbow + Vector3.Transform(At(reference, "j_te" + s) - At(reference, "j_ude_b" + s), forearm);
        Set(joints, left ? BodyJoint.LeftElbow : BodyJoint.RightElbow, elbow);
        Set(joints, left ? BodyJoint.LeftWrist : BodyJoint.RightWrist, wrist);
        Set(joints, left ? BodyJoint.LeftIndex : BodyJoint.RightIndex, wrist + Vector3.Transform(At(reference, "j_hito_a" + s) - At(reference, "j_te" + s), hand));
        Set(joints, left ? BodyJoint.LeftPinky : BodyJoint.RightPinky, wrist + Vector3.Transform(At(reference, "j_ko_a" + s) - At(reference, "j_te" + s), hand));
        return joints;
    }

    /// <summary>A helper's local turn under its parent, from a pose's model-space rotations.</summary>
    static Quaternion Local(PoseFile pose, string parent, string bone) => Quaternion.Normalize(Quaternion.Inverse(Rot(pose, parent)) * Rot(pose, bone));

    /// <summary>The signed angle, in degrees, of <paramref name="turn"/>'s twist about <paramref name="axis"/>, and its swing off that axis.</summary>
    static (double Twist, double Swing) Split(Quaternion turn, Vector3 axis)
    {
        axis = Vector3.Normalize(axis);
        turn = Quaternion.Normalize(turn.W < 0 ? -turn : turn);
        var along = Vector3.Dot(new Vector3(turn.X, turn.Y, turn.Z), axis);
        var twist = Quaternion.Normalize(new Quaternion(axis * along, turn.W));
        return (2 * Math.Atan2(along, turn.W) * 180 / Math.PI, Degrees(turn * Quaternion.Inverse(twist), Quaternion.Identity));
    }

    static void BentElbowHelperHalfway()
    {
        var reference = TPose();
        var q = About(new Vector3(0.4f, 1, -0.3f), 63);
        foreach (var (s, left) in new[] { ("_l", true), ("_r", false) })
        {
            var forearm = q * About(Vector3.Transform(-Vector3.UnitZ, Rot(reference, "j_ude_b" + s)), 90);
            var pose = JointPose.Build(ArmTurned(reference, s, left, q, forearm, forearm), reference);
            var halfway = Degrees(Delta(pose, reference, "n_hhiji" + s), MotionMath.Slerp(Delta(pose, reference, "j_ude_a" + s), Delta(pose, reference, "j_ude_b" + s), 0.5f));
            Assertions.Check(halfway < 0.01, $"{s}: an elbow bent 90 more puts n_hhiji halfway between the upper arm and the forearm (off by {halfway:F5})");
            // In its own frame against rest the helper only bends on Z, back half the forearm's bend.
            var bend = Split(Quaternion.Inverse(Local(reference, "j_ude_a" + s, "j_ude_b" + s)) * Local(pose, "j_ude_a" + s, "j_ude_b" + s), Vector3.UnitZ);
            var helper = Split(Quaternion.Inverse(Local(reference, "j_ude_b" + s, "n_hhiji" + s)) * Local(pose, "j_ude_b" + s, "n_hhiji" + s), Vector3.UnitZ);
            Assertions.Check(Math.Abs(helper.Twist + 0.5 * bend.Twist) < 0.01 && helper.Swing < 1e-3 && Math.Abs(bend.Twist + 90) < 0.01,
                $"{s}: n_hhiji bends {helper.Twist:F4} on Z for the forearm's {bend.Twist:F4}, -0.5 of it, off Z by {helper.Swing:F5}");
        }
    }

    static void HandRollHalvesOnWristHelper()
    {
        var reference = TPose();
        foreach (var (s, left) in new[] { ("_l", true), ("_r", false) })
            foreach (var theta in new[] { 50f, -70f })
            {
                var line = At(reference, "j_te" + s) - At(reference, "j_ude_b" + s);
                var pose = JointPose.Build(ArmTurned(reference, s, left, Quaternion.Identity, Quaternion.Identity, About(line, theta)), reference);
                var half = Degrees(Delta(pose, reference, "n_hte" + s), About(line, theta / 2));
                Assertions.Check(half < 0.01, $"{s}: a hand rolled {theta} about the forearm rolls n_hte {theta / 2} (off by {half:F5})");
                // Its local turn from rest is all roll about the forearm's line: the hand's rest offset in the forearm's frame.
                var axis = Vector3.Transform(line, Quaternion.Inverse(Rot(reference, "j_ude_b" + s)));
                var change = Local(pose, "j_ude_b" + s, "n_hte" + s) * Quaternion.Inverse(Local(reference, "j_ude_b" + s, "n_hte" + s));
                var (roll, swing) = Split(change, axis);
                Assertions.Check(Math.Abs(roll - theta / 2) < 0.01 && swing < 1e-3, $"{s}: n_hte rolls {roll:F4} with {swing:F5} degrees of swing");
            }
    }

    static void UpperArmTwistHalvesBackOnShoulderHelper()
    {
        var reference = TPose();
        foreach (var (s, left) in new[] { ("_l", true), ("_r", false) })
        {
            // Bent 90 more, so the hinge shows the twist.
            var hinge = About(Vector3.Transform(-Vector3.UnitZ, Rot(reference, "j_ude_b" + s)), 90);
            var line = At(reference, "j_ude_b" + s) - At(reference, "j_ude_a" + s);
            var twist = About(line, 40);
            var pose = JointPose.Build(ArmTurned(reference, s, left, twist, twist * hinge, twist * hinge), reference);
            var arm = Split(Quaternion.Inverse(Rot(reference, "j_ude_a" + s)) * Rot(pose, "j_ude_a" + s), Vector3.UnitX);
            var helper = Split(Quaternion.Inverse(Local(reference, "j_ude_a" + s, "n_hkata" + s)) * Local(pose, "j_ude_a" + s, "n_hkata" + s), Vector3.UnitX);
            Assertions.Check(Math.Abs(arm.Twist - 40) < 0.01 && Math.Abs(helper.Twist + 0.5 * arm.Twist) < 0.01 && helper.Swing < 1e-3,
                $"{s}: an upper arm twisted {arm.Twist:F4} twists n_hkata {helper.Twist:F4}, -0.5 of it, with {helper.Swing:F5} degrees of swing");
            var model = Degrees(Delta(pose, reference, "n_hkata" + s), About(line, 20));
            Assertions.Check(model < 0.01, $"{s}: so n_hkata turns half as far as the arm about its line (off by {model:F5})");
        }
    }

    static void ArmCarriedWithChestLeavesShoulderHelperAtRest()
    {
        var reference = TPose();
        // Pitched 30: the upright chest's turn is 30 about X, the arm carried with it, so the arm hasn't twisted against its clavicle.
        var chest = About(Vector3.UnitX, 30);
        foreach (var (s, left) in new[] { ("_l", true), ("_r", false) })
        {
            var pose = JointPose.Build(ArmTurned(reference, s, left, chest, chest, chest), reference, new JointPoseOptions { ChestPitchDegrees = 30 });
            var carried = Math.Max(Degrees(Delta(pose, reference, "j_sebo_c"), chest), Degrees(Delta(pose, reference, "j_ude_a" + s), chest));
            var off = Degrees(Local(pose, "j_ude_a" + s, "n_hkata" + s), Local(reference, "j_ude_a" + s, "n_hkata" + s));
            Assertions.Check(carried < 0.01 && off < 0.01,
                $"{s}: an arm carried with a chest pitched 30 (off by {carried:F5}) leaves n_hkata at its rest under the arm (off by {off:F5})");
        }
    }

    static void RestArmLeavesHelpersAtReference()
    {
        var reference = TPose();
        var pose = JointPose.Build(JointRig.Rest(reference), reference);
        string[] helpers = [.. new[] { "_l", "_r" }.SelectMany(s => new[] { "n_hkata" + s, "n_hhiji" + s, "n_hte" + s })];
        var worst = helpers.Max(bone => pose.Bones.ContainsKey(bone) ? Degrees(Rot(pose, bone), Rot(reference, bone)) : double.PositiveInfinity);
        Assertions.Check(worst < 1e-3, $"the T-pose's own arms leave every arm helper at the reference (worst {worst:F6} degrees)");
    }

    static void UnseenDriversLeaveHelpersOut()
    {
        var reference = TPose();
        bool Has(PoseFile pose, string bone) => pose.Bones.ContainsKey(bone);

        var joints = JointRig.Rest(reference);
        joints[BodyJoint.LeftWrist] = joints[BodyJoint.LeftWrist] with { Visibility = 0 };
        var pose = JointPose.Build(joints, reference);
        Assertions.Check(Has(pose, "n_hkata_l") && !Has(pose, "n_hhiji_l") && !Has(pose, "n_hte_l"),
            "an unseen wrist leaves the elbow and wrist helpers out; the shoulder's follows the upper arm");

        joints = JointRig.Rest(reference);
        joints[BodyJoint.LeftIndex] = joints[BodyJoint.LeftIndex] with { Visibility = 0 };
        pose = JointPose.Build(joints, reference);
        Assertions.Check(!Has(pose, "j_te_l") && !Has(pose, "n_hte_l") && Has(pose, "n_hhiji_l") && Has(pose, "n_hkata_l"),
            "an unseen hand leaves the wrist helper out; the elbow's and the shoulder's stay");

        joints = JointRig.Rest(reference);
        joints[BodyJoint.LeftElbow] = joints[BodyJoint.LeftElbow] with { Visibility = 0 };
        pose = JointPose.Build(joints, reference);
        Assertions.Check(Has(pose, "j_te_l") && !Has(pose, "n_hkata_l") && !Has(pose, "n_hhiji_l") && !Has(pose, "n_hte_l"),
            "an unseen elbow leaves every helper of that arm out, though the hand is written");

        var lacking = reference with { Bones = reference.Bones.Remove("n_hte_r").Remove("n_hkata_r") };
        pose = JointPose.Build(JointRig.Rest(reference), lacking);
        Assertions.Check(Has(pose, "j_te_r") && Has(pose, "n_hhiji_r") && !Has(pose, "n_hte_r") && !Has(pose, "n_hkata_r"),
            "a reference without a helper gets none there; the others stay");
    }

    /// <summary>Each side's upper arm, forearm, hand direction, palm normal, thigh, shin and foot.</summary>
    static IEnumerable<Vector3> Segments(IReadOnlyDictionary<BodyJoint, Vector3> j)
    {
        foreach (var left in new[] { true, false })
        {
            Vector3 P(BodyJoint l, BodyJoint r) => j[left ? l : r];
            var (shoulder, elbow, wrist) = (P(BodyJoint.LeftShoulder, BodyJoint.RightShoulder), P(BodyJoint.LeftElbow, BodyJoint.RightElbow), P(BodyJoint.LeftWrist, BodyJoint.RightWrist));
            var (index, pinky) = (P(BodyJoint.LeftIndex, BodyJoint.RightIndex), P(BodyJoint.LeftPinky, BodyJoint.RightPinky));
            var (hip, knee, ankle, toe) = (P(BodyJoint.LeftHip, BodyJoint.RightHip), P(BodyJoint.LeftKnee, BodyJoint.RightKnee),
                P(BodyJoint.LeftAnkle, BodyJoint.RightAnkle), P(BodyJoint.LeftToe, BodyJoint.RightToe));
            yield return elbow - shoulder;
            yield return wrist - elbow;
            yield return (index + pinky) / 2 - wrist;
            yield return Vector3.Cross(index - wrist, pinky - wrist);
            yield return knee - hip;
            yield return ankle - knee;
            yield return toe - ankle;
        }
    }

    /// <summary>
    /// A random pose's joints, every one seen: the pelvis, chest and head turned, each limb aimed anywhere and bent 20 to 150 degrees
    /// about a random hinge (0 to 6 when <paramref name="straight"/>), the hands and feet turned, lengths changed, the whole body
    /// pitched up to 30 degrees and turned to any heading.
    /// </summary>
    static Dictionary<BodyJoint, JointSample> RandomPose(Random random, PoseFile reference, bool straight)
    {
        var rest = JointRig.Rest(reference).ToDictionary(pair => pair.Key, pair => pair.Value.Position);
        var j = new Dictionary<BodyJoint, Vector3>(rest);
        Vector3 R(BodyJoint joint) => rest[joint];
        Vector3 Direction() => Vector3.Normalize(PoseFixture.RandomVector(random, 1) + new Vector3(0.01f, 0.02f, 0.03f));

        var pelvis = PoseFixture.RandomTurn(random, 0.6f);
        var chest = PoseFixture.RandomTurn(random, 0.5f) * pelvis;
        var headTurn = PoseFixture.RandomTurn(random, 0.6f) * chest;
        var hips = (R(BodyJoint.LeftHip) + R(BodyJoint.RightHip)) / 2;
        var shoulders = (R(BodyJoint.LeftShoulder) + R(BodyJoint.RightShoulder)) / 2;
        var neck = hips + Vector3.Transform(shoulders - hips, pelvis);
        foreach (var hip in new[] { BodyJoint.LeftHip, BodyJoint.RightHip })
            j[hip] = hips + Vector3.Transform(R(hip) - hips, pelvis);
        foreach (var shoulder in new[] { BodyJoint.LeftShoulder, BodyJoint.RightShoulder })
            j[shoulder] = neck + Vector3.Transform(R(shoulder) - shoulders, chest);
        var head = neck + Vector3.Transform(R(BodyJoint.Nose) - Vector3.UnitZ * JointRig.NoseReach - shoulders, chest);
        foreach (var face in new[] { BodyJoint.Nose, BodyJoint.LeftEar, BodyJoint.RightEar })
            j[face] = head + Vector3.Transform(R(face) - (R(BodyJoint.Nose) - Vector3.UnitZ * JointRig.NoseReach), headTurn);

        void Limb(BodyJoint top, BodyJoint middle, BodyJoint end, BodyJoint[] hand)
        {
            var u = Direction();
            var across = Vector3.Normalize(Vector3.Cross(u, Direction()));
            var bend = straight ? PoseFixture.Between(random, 0, 6) : PoseFixture.Between(random, 20, 150);
            var f = Vector3.Transform(u, About(across, bend));
            j[middle] = j[top] + u * PoseFixture.Between(random, 0.2f, 0.5f);
            j[end] = j[middle] + f * PoseFixture.Between(random, 0.2f, 0.5f);
            var turn = PoseFixture.RandomTurn(random, MathF.PI);
            foreach (var point in hand)
                j[point] = j[end] + Vector3.Transform(R(point) - R(end), turn);
        }
        Limb(BodyJoint.LeftShoulder, BodyJoint.LeftElbow, BodyJoint.LeftWrist, [BodyJoint.LeftIndex, BodyJoint.LeftPinky]);
        Limb(BodyJoint.RightShoulder, BodyJoint.RightElbow, BodyJoint.RightWrist, [BodyJoint.RightIndex, BodyJoint.RightPinky]);
        Limb(BodyJoint.LeftHip, BodyJoint.LeftKnee, BodyJoint.LeftAnkle, [BodyJoint.LeftToe, BodyJoint.LeftHeel]);
        Limb(BodyJoint.RightHip, BodyJoint.RightKnee, BodyJoint.RightAnkle, [BodyJoint.RightToe, BodyJoint.RightHeel]);

        var whole = About(Vector3.UnitY, PoseFixture.Between(random, -180, 180)) * About(Vector3.UnitX, PoseFixture.Between(random, -30, 30));
        return j.ToDictionary(pair => pair.Key, pair => new JointSample(Vector3.Transform(pair.Value, whole), 1));
    }
}
