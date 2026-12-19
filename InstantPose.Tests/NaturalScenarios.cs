using System.Numerics;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>P9.3's natural joints button (IE-26): the clamp to the edge, poses in range untouched, children kept, hands, twists near a half turn, scope and locks, the writer's round trip and one undo step.</summary>
internal static class NaturalScenarios
{
    public static void Run()
    {
        Scenarios.Run(OutOfRangeLandsOnTheEdge);
        Scenarios.Run(InRangeComesBackBitForBit);
        Scenarios.Run(ChildrenKeepTheirLocals);
        Scenarios.Run(HandsSkippedUnlessSelected);
        Scenarios.Run(TwistNearAHalfTurn);
        Scenarios.Run(ScopeLocksAndRoots);
        Scenarios.Run(OffsetsRoundTrip);
        Scenarios.Run(OneUndoStep);
    }

    // IkScenarios' body with an index finger on the left hand: x left, y up, z forward; each bone's X along it (to its first child, else its parent's).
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
        ("j_hito_a_l", "j_te_l", new(0.56f, 1.02f, 0.03f)),
        ("j_hito_b_l", "j_hito_a_l", new(0.59f, 0.99f, 0.03f)),
        ("n_hte_l", "j_ude_b_l", new(0.48f, 1.1f, 0.02f)),
        ("j_sako_r", "j_sebo_c", new(-0.05f, 1.45f, 0)),
        ("j_ude_a_r", "j_sako_r", new(-0.18f, 1.45f, 0)),
        ("j_ude_b_r", "j_ude_a_r", new(-0.35f, 1.25f, -0.03f)),
        ("j_te_r", "j_ude_b_r", new(-0.5f, 1.08f, 0.02f)),
        ("n_hte_r", "j_ude_b_r", new(-0.48f, 1.1f, 0.02f)),
    ];

    static readonly PartialKey Key = new(201, SkeletonSlot.Body, 0);

    /// <summary>The body's partial, with <paramref name="extra"/> bones after it (the pose hints' custom bones).</summary>
    internal static PartialSkeleton Partial(params (string Name, string? Parent, Vector3 At)[] extra)
    {
        (string Name, string? Parent, Vector3 At)[] body = [.. Body, .. extra];
        var names = body.Select(bone => bone.Name).ToArray();
        var parents = body.Select(bone => (short)(bone.Parent == null ? -1 : Array.IndexOf(names, bone.Parent))).ToArray();
        var rest = new MotionTransform[names.Length];
        for (var b = 0; b < names.Length; b++)
        {
            var child = Array.FindIndex(parents, p => p == b);
            rest[b] = new MotionTransform(body[b].At,
                child >= 0 && body[child].At != body[b].At ? Along(body[child].At - body[b].At) : parents[b] >= 0 ? rest[parents[b]].Rotation : Quaternion.Identity,
                Vector3.One);
        }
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

    static (PartialSkeleton Partial, SkeletonDescription Skeleton, Func<string, int> At) Setup()
    {
        var partial = Partial();
        return (partial, partial.Description!, name => partial.IndexOf(name));
    }

    /// <summary>The rest pose with <paramref name="bent"/> bones at (twist, swing Y, swing Z) degrees from their rest turn, in model space.</summary>
    internal static MotionTransform[] Posed(SkeletonDescription skeleton, params (int Bone, Vector3 Angles)[] bent)
    {
        var local = skeleton.Bones.Select(bone => MotionTransform.From(bone.Reference)).ToArray();
        foreach (var (bone, angles) in bent)
            local[bone] = local[bone] with { Rotation = JointLimits.FromAngles(skeleton.Bones[bone].Reference.Rotation, angles) };
        return MotionMath.ModelSpace(skeleton, local);
    }

    static Vector3 AnglesOf(SkeletonDescription skeleton, MotionTransform[] model, int bone) =>
        JointLimits.Angles(skeleton.Bones[bone].Reference.Rotation, MotionMath.LocalSpace(skeleton, model)[bone].Rotation);

    static JointLimit Limit(SkeletonDescription skeleton, int bone) => JointLimits.For(skeleton, bone)!.Value;

    static bool Near(Vector3 a, Vector3 b, float degrees = 0.01f) => MathF.Abs(a.X - b.X) < degrees && MathF.Abs(a.Y - b.Y) < degrees && MathF.Abs(a.Z - b.Z) < degrees;

    static bool Same(MotionTransform[] a, MotionTransform[] b, IEnumerable<int> bones) => bones.All(bone => a[bone] == b[bone]);

    static float ExcessOf(SkeletonDescription skeleton, MotionTransform[] model, int bone) =>
        JointLimits.Excess(Limit(skeleton, bone), AnglesOf(skeleton, model, bone), Vector3.Zero);

    static void OutOfRangeLandsOnTheEdge()
    {
        var (_, skeleton, at) = Setup();
        var (elbow, knee) = (at("j_ude_b_l"), at("j_asi_b_l"));
        var (elbowLimit, kneeLimit) = (Limit(skeleton, elbow), Limit(skeleton, knee));
        Assertions.Check(elbowLimit.SwingZ.Hi > 1 && elbowLimit.SwingZ.Hi < 60, $"the elbow straightens only to its rest bend ({elbowLimit.SwingZ.Hi:F1} degrees)");
        // The elbow bent back 30 degrees past straight, the knee 40 past its own straight.
        var pose = Posed(skeleton, (elbow, new(0, 0, elbowLimit.SwingZ.Hi + 30)), (knee, new(0, 0, kneeLimit.SwingZ.Lo - 40)));
        var (target, pulled) = NaturalPose.Clamp(skeleton, pose, null);
        Assertions.Check(Near(AnglesOf(skeleton, target, elbow), new(0, 0, elbowLimit.SwingZ.Hi)), "the elbow lands on its range's edge, no margin");
        Assertions.Check(Near(AnglesOf(skeleton, target, knee), new(0, 0, kneeLimit.SwingZ.Lo)), "the knee lands on its range's edge, no margin");
        Assertions.Check(ExcessOf(skeleton, target, elbow) < 1e-2f && ExcessOf(skeleton, target, knee) < 1e-2f, "neither is past its range after");
        Assertions.Check(pulled.Count == 2 && pulled.Any(p => p.Bone == elbow && MathF.Abs(p.Excess - 30) < 0.05f) &&
                         pulled.Any(p => p.Bone == knee && MathF.Abs(p.Excess - 40) < 0.05f), "the report names both, with how far past each was");
        Assertions.Check(NaturalPose.Clamp(skeleton, target, null).Pulled.Count == 0, "a second press finds nothing");
    }

    static void InRangeComesBackBitForBit()
    {
        var (_, skeleton, at) = Setup();
        var all = Enumerable.Range(0, skeleton.Bones.Length).ToArray();
        var rest = skeleton.RestModel();
        var (fromRest, nothing) = NaturalPose.Clamp(skeleton, rest, null);
        Assertions.Check(nothing.Count == 0 && Same(fromRest, rest, all), "the rest pose comes back bit for bit");
        var pose = Posed(skeleton, (at("j_ude_b_l"), new(10, 5, -60)), (at("j_asi_b_l"), new(0, 0, 30)), (at("j_kubi"), new(-20, 15, 10)),
            (at("j_ude_a_l"), new(40, -30, 20)));
        var copy = (MotionTransform[])pose.Clone();
        var (target, pulled) = NaturalPose.Clamp(skeleton, pose, null);
        Assertions.Check(pulled.Count == 0 && Same(target, pose, all), "a bent pose inside every range comes back bit for bit, reporting nothing");
        Assertions.Check(!ReferenceEquals(target, pose) && Same(pose, copy, all), "the pose handed in isn't changed");
    }

    static void ChildrenKeepTheirLocals()
    {
        var (_, skeleton, at) = Setup();
        var elbow = at("j_ude_b_l");
        var pose = Posed(skeleton, (elbow, new(0, 0, Limit(skeleton, elbow).SwingZ.Hi + 25)), (at("j_te_l"), new(20, 10, -30)), (at("j_hito_a_l"), new(0, 0, -40)));
        var before = MotionMath.LocalSpace(skeleton, pose);
        var (target, _) = NaturalPose.Clamp(skeleton, pose, null);
        var after = MotionMath.LocalSpace(skeleton, target);
        string[] below = ["j_te_l", "j_hito_a_l", "j_hito_b_l", "n_hte_l"];
        Assertions.Check(below.All(name => PoseFixture.Near(after[at(name)], before[at(name)])), "the hand, the finger and the wrist helper keep their local transforms");
        Assertions.Check(PoseFixture.Near(target[elbow].Position, pose[elbow].Position) && !PoseFixture.Near(target[at("j_te_l")].Position, pose[at("j_te_l")].Position),
            "the elbow turns about itself and the hand goes with it");
        var arm = below.Append("j_ude_b_l").Select(at).ToHashSet();
        Assertions.Check(Same(target, pose, Enumerable.Range(0, pose.Length).Where(b => !arm.Contains(b))), "every bone outside the forearm comes back bit for bit");
    }

    static void HandsSkippedUnlessSelected()
    {
        var (_, skeleton, at) = Setup();
        var (wrist, finger) = (at("j_te_l"), at("j_hito_a_l"));
        var pose = Posed(skeleton, (wrist, new(130, 0, 0)), (finger, new(0, 0, Limit(skeleton, finger).SwingZ.Lo - 25)));
        Assertions.Check(NaturalPose.IsHand("j_te_l") && NaturalPose.IsHand("j_hito_a_l") && NaturalPose.IsHand("iv_ko_c_l") && !NaturalPose.IsHand("j_ude_b_l"),
            "wrists and fingers count as the hand, the forearm doesn't");
        var (whole, nothing) = NaturalPose.Clamp(skeleton, pose, null);
        Assertions.Check(nothing.Count == 0 && Same(whole, pose, Enumerable.Range(0, pose.Length)), "the whole body leaves a wrist and a finger past their ranges alone");
        var (selected, pulled) = NaturalPose.Clamp(skeleton, pose, new HashSet<int> { wrist, finger });
        Assertions.Check(pulled.Count == 2 && Near(AnglesOf(skeleton, selected, wrist), new(Limit(skeleton, wrist).Twist.Hi, 0, 0)) &&
                         Near(AnglesOf(skeleton, selected, finger), new(0, 0, Limit(skeleton, finger).SwingZ.Lo)), "selected, they go to their edges");
    }

    static void TwistNearAHalfTurn()
    {
        var (_, skeleton, at) = Setup();
        var elbow = at("j_ude_b_l");
        var twist = Limit(skeleton, elbow).Twist;
        // Read the short way round: 179 is past the top, -179 and 181 (the same turn as -179) past the bottom.
        foreach (var (asked, edge) in new[] { (179f, twist.Hi), (-179f, twist.Lo), (181f, twist.Lo) })
        {
            var (target, pulled) = NaturalPose.Clamp(skeleton, Posed(skeleton, (elbow, new(asked, 0, 0))), null);
            var angles = AnglesOf(skeleton, target, elbow);
            Assertions.Check(pulled.Count == 1 && float.IsFinite(angles.X) && Near(angles, new(edge, 0, 0)) && ExcessOf(skeleton, target, elbow) < 1e-2f,
                $"a forearm twisted {asked} degrees goes to {edge} ({angles.X:F2})");
        }
        var head = at("j_kao");
        var (turned, _) = NaturalPose.Clamp(skeleton, Posed(skeleton, (head, new(-179.5f, 0, 0))), null);
        Assertions.Check(Near(AnglesOf(skeleton, turned, head), new(Limit(skeleton, head).Twist.Lo, 0, 0)), "a head twisted almost a half turn goes to its edge");
    }

    static void ScopeLocksAndRoots()
    {
        var (_, skeleton, at) = Setup();
        var (elbow, knee) = (at("j_ude_b_l"), at("j_asi_b_l"));
        var pose = Posed(skeleton, (elbow, new(0, 0, Limit(skeleton, elbow).SwingZ.Hi + 30)), (knee, new(0, 0, Limit(skeleton, knee).SwingZ.Lo - 40)));
        var kneeSide = Enumerable.Range(knee, 3).ToArray();
        var elbowSide = new[] { "j_ude_b_l", "j_te_l", "j_hito_a_l", "j_hito_b_l", "n_hte_l" }.Select(at).ToArray();

        var (scoped, pulled) = NaturalPose.Clamp(skeleton, pose, new HashSet<int> { elbow });
        Assertions.Check(pulled.Count == 1 && pulled[0].Bone == elbow && ExcessOf(skeleton, scoped, elbow) < 1e-2f, "with the elbow selected, only it is pulled back");
        Assertions.Check(Same(scoped, pose, kneeSide), "the knee outside the selection keeps its pose bit for bit");

        var (locked, kept) = NaturalPose.Clamp(skeleton, pose, null, b => b == elbow);
        Assertions.Check(kept.Count == 1 && kept[0].Bone == knee && Same(locked, pose, elbowSide), "a locked elbow keeps its pose; the knee is pulled back");

        // A face partial's j_kao is its root: its model turn is no joint, and the clamp leaves it.
        string[] names = ["j_kao", "j_f_face"];
        var face = PartialSkeleton.Build(1, new PartialIdentity(2, 0x200, names.Length), "face.sklb", names, [-1, 0], 15, 0,
            [MotionTransform.Identity, new MotionTransform(new Vector3(0.02f, 0, 0), Quaternion.Identity, Vector3.One)]).Description!;
        MotionTransform[] facePose =
        [
            new(new Vector3(0, 1.6f, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitX, 2.5f), Vector3.One),
            new(new Vector3(0.02f, 1.6f, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitX, 2.5f), Vector3.One),
        ];
        var (faceTarget, facePulled) = NaturalPose.Clamp(face, facePose, new HashSet<int> { 0, 1 });
        Assertions.Check(facePulled.Count == 0 && Same(faceTarget, facePose, [0, 1]), "a partial's root j_kao is left alone, selected or not");
    }

    /// <summary>The clamped pose through the editor's path: offsets against a base pose, played as the writer plays them, land on it.</summary>
    static void OffsetsRoundTrip()
    {
        var (partial, skeleton, at) = Setup();
        var (elbow, knee) = (at("j_ude_b_l"), at("j_asi_b_l"));
        // The base pose a running animation might give: the arm and leg bent within their ranges.
        var basePose = Posed(skeleton, (at("j_ude_a_l"), new(10, 20, -30)), (at("j_asi_a_l"), new(0, 10, -20)));
        var pose = Posed(skeleton, (at("j_ude_a_l"), new(10, 20, -30)), (at("j_asi_a_l"), new(0, 10, -20)),
            (elbow, new(15, 0, Limit(skeleton, elbow).SwingZ.Hi + 30)), (knee, new(0, 0, Limit(skeleton, knee).SwingZ.Lo - 40)));
        var (target, _) = NaturalPose.Clamp(skeleton, pose, null);
        var applied = OffsetConverter.Apply(partial, basePose, OffsetConverter.ToOffsets(partial, basePose, target));
        Assertions.Check(PoseFixture.FirstDifference(applied, target) < 0, "the offsets put the writer's pose on the clamped one");
        Assertions.Check(ExcessOf(skeleton, applied, elbow) < 1e-2f && ExcessOf(skeleton, applied, knee) < 1e-2f, "the written elbow and knee are inside their ranges");
        Assertions.Check(NaturalPose.Clamp(skeleton, applied, null).Pulled.Count == 0, "a second press on the written pose finds nothing");
    }

    /// <summary>The editor's path through a gesture group: one undo step, which undo takes back and redo brings again.</summary>
    static void OneUndoStep()
    {
        var (partial, skeleton, at) = Setup();
        var elbow = at("j_ude_b_l");
        var captures = new PoseCaptures();
        var store = new EditStore();
        var history = new PoseHistory();
        var gestures = new PoseGestures(store, history, captures);
        var basePose = skeleton.RestModel();
        // An edit that bends the elbow back past straight.
        var bent = Posed(skeleton, (elbow, new(0, 0, Limit(skeleton, elbow).SwingZ.Hi + 30)));
        var offsets = OffsetConverter.ToOffsets(partial, basePose, bent);
        for (var b = 0; b < offsets.Length; b++)
            if (!offsets[b].IsIdentity)
                store.Set(new BoneKey(Key.ObjectIndex, Key.Slot, Key.Partial, partial.Bones[b].Name), offsets[b]);
        var before = store.Snapshot;
        PoseFixture.Frame(captures, store, partial, basePose, Key);

        var pulled = 0;
        Assertions.Check(gestures.BeginGroup([Key]) && gestures.Update(Key, pose =>
        {
            var (target, bones) = NaturalPose.Clamp(skeleton, pose, null);
            pulled = bones.Count;
            return target;
        }), "the group begins and updates");
        Assertions.Check(pulled == 1 && gestures.EndGroup() && history.UndoCount(Key.ObjectIndex) == 1, "one joint pulled back, one undo step");
        var after = store.Snapshot;
        var final = PoseFixture.Frame(captures, store, partial, basePose, Key).Final;
        Assertions.Check(ExcessOf(skeleton, final, elbow) < 1e-2f && Near(AnglesOf(skeleton, final, elbow), new(0, 0, Limit(skeleton, elbow).SwingZ.Hi)),
            "the writer shows the elbow on its edge");

        Assertions.Check(gestures.BeginGroup([Key]) && gestures.Update(Key, pose => NaturalPose.Clamp(skeleton, pose, null).Pose) && !gestures.EndGroup() &&
                         history.UndoCount(Key.ObjectIndex) == 1, "a second press changes nothing and adds no step");
        Assertions.Check(gestures.Undo(Key.ObjectIndex) && EditStore.SameActor(store.Snapshot, before, Key.ObjectIndex), "undo puts the bent elbow back");
        Assertions.Check(gestures.Redo(Key.ObjectIndex) && EditStore.SameActor(store.Snapshot, after, Key.ObjectIndex), "redo pulls it back again");
    }
}
