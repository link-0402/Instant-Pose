using System.Numerics;
using InstantPose.Posing;
using InstantPose.Tests.Support;
using InstantPose.Together;

namespace InstantPose.Tests;

/// <summary>
/// GPose Together with a face partial (the stand-in's face turned against its head, measured 2026-12-19): a face gesture builds on the face's
/// base pose, its root on the animation's head, and the writer then sets the root on the head as posed; so the face's bones go out where the
/// writer shows them, with the head they hang from. A receiver given face bones alone after a whole pose loads them under the head it kept for
/// the sender, never under its stand-in's own.
/// </summary>
internal static partial class TogetherScenarios
{
    static void RunFace()
    {
        Scenarios.Run(FaceGestureSendsUnderPosedHead);
        Scenarios.Run(FaceOnlyLoadsUnderKeptHead);
        Scenarios.Run(SplitPoseLoadsTogether);
        Scenarios.Run(RemoteLoadTakesEveryPosition);
    }

    /// <summary>
    /// A whole pose split in parts that come on different ticks (the sender's rate limit spreads them, measured 2026-12-19: faces and limbs broke
    /// and snapped back while a pose loaded): nothing of it loads until its last part is in, then all of it in one load.
    /// </summary>
    static void SplitPoseLoadsTogether()
    {
        var resolver = new Resolver();
        resolver.Map[("Ada", 40)] = Other;
        var ids = new SyncIds(resolver);
        ids.AddMember(4, "Ada", 40);
        var ada = SyncIds.CharacterId("Ada", 40);
        var recorder = new Recorder();
        var apply = new RemoteApply(recorder, ids);
        var body = PoseFixture.Model(PoseFixture.Locals(1));
        Dictionary<string, MotionTransform> Part(int from, int to) =>
            Enumerable.Range(from, to - from).ToDictionary(b => TogetherCodec.BoneKey(SkeletonSlot.Body, 0, PoseFixture.Names[b]), b => body[b], StringComparer.Ordinal);
        var half = PoseFixture.Names.Length / 2;
        apply.Enqueue(new PosePayload(ada, true, Part(0, half), false, true));
        apply.Tick();
        Assertions.Check(recorder.Poses.Count == 0, "a part marked more waits for the rest");
        apply.Enqueue(new PosePayload(ada, true, new Dictionary<string, MotionTransform>(StringComparer.Ordinal)
        {
            [TogetherCodec.BoneKey(SkeletonSlot.Body, 1, "j_f_face")] = FaceOn(body[PoseFixture.Head])[1],
        }, false, true));
        apply.Tick();
        Assertions.Check(recorder.Poses.Count == 0, "so does the next, face bones too");
        apply.Enqueue(new PosePayload(ada, true, Part(half, PoseFixture.Names.Length), true));
        apply.Tick();
        Assertions.Check(recorder.Poses.Count == 1 && recorder.Poses[0].Pose.Bones.Count == PoseFixture.Names.Length + 1,
            "the last part loads the whole split at once, every body bone and the face");

        apply.Enqueue(new PosePayload(ada, true, Part(0, half), false, true));
        apply.Drop([ada]);
        apply.Enqueue(new PosePayload(ada, false, Part(half, half + 1), false));
        apply.Tick();
        Assertions.Check(recorder.Poses[^1].Pose.Bones.Count == 1, "a dropped member's held parts go with them");
    }

    const int FaceBone = 1;

    static readonly MotionTransform[] FaceLocals =
    [
        MotionTransform.Identity,
        new(new Vector3(0.02f, 0.06f, 0.03f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.2f), Vector3.One),
        new(new Vector3(-0.03f, 0.02f, 0.05f), Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.3f), Vector3.One),
    ];

    /// <summary>The face partial: its root <c>j_kao</c> hangs from the body's head, as the game links them.</summary>
    static PartialSkeleton FacePartial() =>
        PartialSkeleton.Build(1, new PartialIdentity(2, 0x200, 3), "face.sklb", ["j_kao", "j_f_face", "j_f_mayu_l"], [-1, 0, 1], PoseFixture.Head, 0, FaceLocals);

    static Skeleton FaceSkeleton(PartialSkeleton body, PartialSkeleton face)
    {
        var skeleton = new Skeleton();
        skeleton.Set(body);
        skeleton.Set(face);
        skeleton.Link();
        return skeleton;
    }

    /// <summary>The face in model space, its root on <paramref name="head"/>, j_f_face at <paramref name="local"/> under it (its own local by default).</summary>
    static MotionTransform[] FaceOn(MotionTransform head, MotionTransform? local = null)
    {
        var face = MotionMath.Compose(head, local ?? FaceLocals[FaceBone]);
        return [head, face, MotionMath.Compose(face, FaceLocals[2])];
    }

    /// <summary>One writer frame of the body and the face, with the writer's reparenting: the face root takes the body's final head.</summary>
    static void WriteFace(PoseCaptures captures, EditStore store, PartialSkeleton body, MotionTransform[] bodyBase, PartialSkeleton face, MotionTransform[] faceBase)
    {
        captures.Frame++;
        var bodyCapture = captures.For(Key(You), body);
        bodyBase.CopyTo(bodyCapture.Base, 0);
        var bodyFinal = OffsetConverter.Apply(body, bodyBase, PoseFixture.Stored(store, Key(You), body));
        bodyFinal.CopyTo(bodyCapture.Final, 0);
        bodyCapture.Frame = captures.Frame;
        var faceKey = Key(You) with { Partial = 1 };
        var faceCapture = captures.For(faceKey, face);
        faceBase.CopyTo(faceCapture.Base, 0);
        var applied = OffsetConverter.Apply(face, faceBase, PoseFixture.Stored(store, faceKey, face));
        var root = bodyFinal[PoseFixture.Head];
        for (var b = 0; b < applied.Length; b++)
            faceCapture.Final[b] = b == 0 ? root : MotionMath.Compose(root, MotionMath.Relative(applied[0], applied[b]));
        faceCapture.Frame = captures.Frame;
    }

    sealed class FaceGame : ITogetherGame
    {
        public bool Owned(int objectIndex) => objectIndex == You;

        public IEnumerable<int> OwnedActors => [You];

        public IReadOnlyDictionary<string, MotionTransform>? FullPose(int objectIndex) => null;

        public ActorTransform? ModelNow(int objectIndex) => null;

        public bool ModelSet(int objectIndex) => false;
    }

    static void FaceGestureSendsUnderPosedHead()
    {
        var captures = new PoseCaptures();
        var store = new EditStore();
        var gestures = new PoseGestures(store, new PoseHistory(), captures);
        var (body, face) = (PoseFixture.Partial(), FacePartial());
        FaceSkeleton(body, face);
        var bodyBase = PoseFixture.Model(PoseFixture.Locals(1));
        var faceBase = FaceOn(bodyBase[PoseFixture.Head]);
        // The head turned by an edit: the face's root, where the animation has it, is no longer where the writer shows the face.
        store.Set(new BoneKey(You, SkeletonSlot.Body, 0, "j_kao"), new BoneOffset(Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.7f), Vector3.Zero));
        using var feed = new ChangeFeed(gestures, new ActorTransforms(), captures, new FaceGame(), new SyncIds(new NoActorResolver()), () => 1000) { Active = true };
        WriteFace(captures, store, body, bodyBase, face, faceBase);
        var faceKey = Key(You) with { Partial = 1 };
        Assertions.Require(gestures.Begin(faceKey) && gestures.Update(pose =>
        {
            var target = (MotionTransform[])pose.Clone();
            target[FaceBone] = target[FaceBone] with { Rotation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.4f) * target[FaceBone].Rotation) };
            return target;
        }), "a drag turns j_f_face under a turned head");
        var bones = feed.Take().OfType<PosePayload>().SelectMany(payload => payload.Bones).ToDictionary(StringComparer.Ordinal);
        WriteFace(captures, store, body, bodyBase, face, faceBase);
        var shown = captures.Latest(faceKey)!.Final;
        Assertions.Check(bones.TryGetValue(TogetherCodec.BoneKey(SkeletonSlot.Body, 0, "j_kao"), out var head) && PoseFixture.Near(head, shown[0]),
            "the body's head the face hangs from goes out with it, as posed");
        Assertions.Check(bones.TryGetValue(TogetherCodec.BoneKey(SkeletonSlot.Body, 1, "j_f_face"), out var turned) && PoseFixture.Near(turned, shown[FaceBone]),
            "j_f_face goes out where the writer shows it, under the posed head, not where the gesture built it on the animation's head");
        Assertions.Check(PoseFixture.Near(MotionMath.Relative(head, turned), MotionMath.Relative(shown[0], shown[FaceBone])),
            "so its local to the head sent is the one on screen");
        Assertions.Check(!bones.ContainsKey(TogetherCodec.BoneKey(SkeletonSlot.Body, 1, "j_kao")), "the face's own root still isn't sent");
    }

    static void FaceOnlyLoadsUnderKeptHead()
    {
        var resolver = new Resolver();
        resolver.Map[("Ada", 40)] = Other;
        var ids = new SyncIds(resolver);
        ids.AddMember(4, "Ada", 40);
        var ada = SyncIds.CharacterId("Ada", 40);
        var recorder = new Recorder();
        var apply = new RemoteApply(recorder, ids);
        // Ada's pose: her head turned away from where her stand-in's animation has it.
        var locals = PoseFixture.Locals(1);
        locals[PoseFixture.Head] = locals[PoseFixture.Head] with
        {
            Rotation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.7f) * locals[PoseFixture.Head].Rotation),
        };
        var adaBody = PoseFixture.Model(locals);
        var full = new Dictionary<string, MotionTransform>(StringComparer.Ordinal);
        for (var b = 0; b < PoseFixture.Names.Length; b++)
            full[TogetherCodec.BoneKey(SkeletonSlot.Body, 0, PoseFixture.Names[b])] = adaBody[b];
        var adaFace = FaceOn(adaBody[PoseFixture.Head]);
        full[TogetherCodec.BoneKey(SkeletonSlot.Body, 1, "j_f_face")] = adaFace[1];
        full[TogetherCodec.BoneKey(SkeletonSlot.Body, 1, "j_f_mayu_l")] = adaFace[2];
        apply.Enqueue(new PosePayload(ada, true, full, true));
        apply.Tick();
        Assertions.Require(recorder.Poses.Count == 1, "Ada's whole pose lands on her stand-in");

        var local = FaceLocals[FaceBone] with { Rotation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.4f) * FaceLocals[FaceBone].Rotation) };
        var moved = FaceOn(adaBody[PoseFixture.Head], local);
        apply.Enqueue(new PosePayload(ada, false, new Dictionary<string, MotionTransform>(StringComparer.Ordinal)
        {
            [TogetherCodec.BoneKey(SkeletonSlot.Body, 1, "j_f_face")] = moved[1],
            [TogetherCodec.BoneKey(SkeletonSlot.Body, 1, "j_f_mayu_l")] = moved[2],
        }, false));
        apply.Tick();
        var pose = recorder.Poses[^1].Pose;
        Assertions.Check(recorder.Poses.Count == 2 && pose.Bones.TryGetValue("j_kao", out var head) && PoseFixture.Near(head, adaBody[PoseFixture.Head]) &&
                         pose.Bones.Count == PoseFixture.Names.Length + 2 && PoseFixture.Near(pose.Bones["j_f_face"], moved[1]),
            "face bones alone load with the body Ada's last pose had under them, the face bones as sent");

        // Through the real load planning on the stand-in, whose face root sits on its own animation's head.
        var (body, face) = (PoseFixture.Partial(), FacePartial());
        var plan = ImportChoice.Plan(ImportSource.Of(pose, "Together"), PoseApiRemoteTarget.Options, FaceSkeleton(body, face), [], Categories, _ => null, true);
        var target = ImportChoice.Target(plan, SkeletonSlot.Body, face, FaceOn(PoseFixture.Model(PoseFixture.Locals(102))[PoseFixture.Head]));
        Assertions.Check(PoseFixture.Near(MotionMath.Relative(target[0], target[FaceBone]).Rotation, local.Rotation),
            "the stand-in's j_f_face turns against its head as Ada's does against hers, the head turn not counted twice");

        apply.Enqueue(new PosePayload(ada, false, new Dictionary<string, MotionTransform>(StringComparer.Ordinal)
        {
            [TogetherCodec.BoneKey(SkeletonSlot.Body, 0, "j_te_l")] = adaBody[PoseFixture.Hand],
        }, false));
        apply.Tick();
        var hand = recorder.Poses[^1].Pose;
        Assertions.Check(hand.Bones.Count == PoseFixture.Names.Length && PoseFixture.Near(hand.Bones["j_te_l"], adaBody[PoseFixture.Hand]) &&
                         PoseFixture.Near(hand.Bones["j_ude_a_l"], adaBody[3]),
            "a hand sent without its arm loads over Ada's kept body, so it is placed against her arm, not the stand-in's");
        Assertions.Check(!hand.Bones.ContainsKey("j_f_face"),
            "but without her kept face: her body moving carries the face along unsent, and a kept one would pin it while the head moves on");

        // Her body moved again without face bones: the kept face is stale now, so a stand-in made again gets her body and its own face offsets.
        resolver.Map[("Ada", 40)] = Other + 1;
        apply.Tick();
        Assertions.Check(recorder.Poses[^1].Index == Other + 1 && !recorder.Poses[^1].Pose.Bones.ContainsKey("j_f_face") &&
                         recorder.Poses[^1].Pose.Bones.ContainsKey("j_te_l"),
            "a stand-in made again gets Ada's kept body, not the face kept from before her body moved");
    }

    /// <summary>
    /// A stand-in's bone put somewhere wrong (its hand's local moved off, as a load placed against the stand-in's own parent left it, measured
    /// 2026-12-19): the next pose that has it at rest puts it back, where a plain import keeps the bone where it is.
    /// </summary>
    static void RemoteLoadTakesEveryPosition()
    {
        var body = PoseFixture.Partial();
        var skeleton = new Skeleton();
        skeleton.Set(body);
        skeleton.Link();
        var rest = PoseFixture.Model(PoseFixture.Locals());
        var bones = new Dictionary<string, MotionTransform>(StringComparer.Ordinal);
        for (var b = 0; b < PoseFixture.Names.Length; b++)
            bones[TogetherCodec.BoneKey(SkeletonSlot.Body, 0, PoseFixture.Names[b])] = rest[b];
        var file = TogetherCodec.ToPoseFile(bones);
        var off = PoseFixture.Locals();
        off[PoseFixture.Hand] = off[PoseFixture.Hand] with { Position = off[PoseFixture.Hand].Position + new Vector3(0.3f, 0, 0.5f) };
        var current = PoseFixture.Model(off);
        MotionTransform[] Loaded(ImportOptions options) =>
            ImportChoice.Target(ImportChoice.Plan(ImportSource.Of(file, "Together"), options, skeleton, [], Categories, _ => null, true), SkeletonSlot.Body, body,
                (MotionTransform[])current.Clone());
        Assertions.Check(PoseFixture.Near(Loaded(PoseApiRemoteTarget.Options)[PoseFixture.Hand].Position, rest[PoseFixture.Hand].Position),
            "a Together load puts the hand back where the sender has it");
        Assertions.Check(!PoseFixture.Near(Loaded(PoseApiRemoteTarget.Options with { EveryPosition = false })[PoseFixture.Hand].Position, rest[PoseFixture.Hand].Position),
            "a plain import leaves a bone the file has at rest where it is");
    }
}
