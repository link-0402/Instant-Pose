using System.Numerics;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The whole-pose mirror, the mirror modes' twins, the hand shapes and the pivot turn, on a synthetic skeleton whose rest pose is
/// symmetric across the character's middle (the right side's locals are the left's mirrored), each landed through the gesture and
/// the converter as the writer would play it.
/// </summary>
internal static class MirrorScenarios
{
    const int Root = 0, Hips = 1, Spine = 2, ShoulderL = 3, ArmL = 4, HandL = 5, IndexAL = 6, IndexBL = 7, MiddleAL = 8, MiddleBL = 9,
        ShoulderR = 10, ArmR = 11, HandR = 12, IndexAR = 13, Head = 17;

    static readonly string[] Names = ["n_root", "j_kosi", "j_sebo_a", "j_sako_l", "j_ude_a_l", "j_te_l", "j_hito_a_l", "j_hito_b_l", "j_naka_a_l",
        "j_naka_b_l", "j_sako_r", "j_ude_a_r", "j_te_r", "j_hito_a_r", "j_hito_b_r", "j_naka_a_r", "j_naka_b_r", "j_kao"];

    static readonly short[] Parents = [-1, 0, 1, 2, 3, 4, 5, 6, 5, 8, 2, 10, 11, 12, 13, 12, 15, 2];

    static readonly PartialKey Key = PoseFixture.Key;

    public static void Run()
    {
        Scenarios.Run(TwinPairing);
        Scenarios.Run(FlipSwapsSides);
        Scenarios.Run(FlipTwiceIsIdentity);
        Scenarios.Run(FlipKeepsLocked);
        Scenarios.Run(MirrorVersusCopy);
        Scenarios.Run(MirrorFollowsBodyTurn);
        Scenarios.Run(TwinSkipped);
        Scenarios.Run(HandShapeLands);
        Scenarios.Run(PivotOrbits);
    }

    /// <summary>The rest locals: the middle turned about X only, each right bone the mirror of its left twin.</summary>
    static MotionTransform[] Rest()
    {
        var locals = new MotionTransform[Names.Length];
        static MotionTransform T(float x, float y, float z, Quaternion? r = null) => new(new Vector3(x, y, z), r ?? Quaternion.Identity, Vector3.One);
        locals[Root] = MotionTransform.Identity;
        locals[Hips] = T(0, 1, 0, Quaternion.CreateFromAxisAngle(Vector3.UnitX, .1f));
        locals[Spine] = T(0, .2f, 0, Quaternion.CreateFromAxisAngle(Vector3.UnitX, .05f));
        locals[ShoulderL] = T(.05f, .25f, 0, Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(.3f, .5f, .2f)), .6f));
        locals[ArmL] = T(.15f, .02f, .01f, Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(-.2f, .4f, .7f)), .4f));
        locals[HandL] = T(.25f, 0, 0);
        locals[IndexAL] = T(.08f, 0, .02f);
        locals[IndexBL] = T(.03f, 0, 0);
        locals[MiddleAL] = T(.08f, 0, -.01f);
        locals[MiddleBL] = T(.03f, 0, 0);
        locals[Head] = T(0, .3f, 0);
        for (var b = ShoulderL; b <= MiddleBL; b++)
            locals[b + ShoulderR - ShoulderL] = new MotionTransform(MotionMirror.Position(locals[b].Position), MotionMirror.Rotation(locals[b].Rotation), Vector3.One);
        return locals;
    }

    static PartialSkeleton Partial() =>
        PartialSkeleton.Build(0, new PartialIdentity(1, 0x100, Names.Length), "body.sklb", Names, Parents, -1, -1, Rest());

    static MotionTransform[] Model(MotionTransform[] local) => MotionMath.ModelSpace(Partial().Description!, local);

    /// <summary>An uneven pose: every bone turned and moved a little from rest, differently on each side.</summary>
    static MotionTransform[] Posed(int seed = 3)
    {
        var random = new Random(seed);
        var locals = Rest();
        for (var b = 1; b < locals.Length; b++)
            locals[b] = locals[b] with
            {
                Position = locals[b].Position + PoseFixture.RandomVector(random, .02f),
                Rotation = Quaternion.Normalize(locals[b].Rotation * PoseFixture.RandomTurn(random, .5f)),
            };
        return Model(locals);
    }

    /// <summary>One gesture with <paramref name="change"/> on <paramref name="basePose"/>, ended, and the pose the writer then plays.</summary>
    static MotionTransform[] Landed(PartialSkeleton partial, MotionTransform[] basePose, Func<MotionTransform[], MotionTransform[]?> change, out int edits)
    {
        var captures = new PoseCaptures();
        var store = new EditStore();
        var gestures = new PoseGestures(store, new PoseHistory(), captures);
        captures.Watch(Key);
        PoseFixture.Frame(captures, store, partial, basePose, Key);
        Assertions.Check(gestures.Begin(Key) && gestures.Update(change) && gestures.End(), "the gesture runs and leaves an undo step");
        edits = store.Count;
        return [.. PoseFixture.Frame(captures, store, partial, basePose, Key).Final];
    }

    static bool Near(MotionTransform[] a, MotionTransform[] b) => PoseFixture.FirstDifference(a, b) < 0;

    static void TwinPairing()
    {
        var partial = Partial();
        Assertions.Check(MotionMirror.Twin("j_te_l") == "j_te_r" && MotionMirror.Twin("j_te_r") == "j_te_l" && MotionMirror.Twin("j_kao") == null,
            "twins pair by the _l and _r endings");
        Assertions.Check(PoseMirror.TwinIndex(partial, ArmL) == ArmR && PoseMirror.TwinIndex(partial, ArmR) == ArmL && PoseMirror.TwinIndex(partial, Head) == -1,
            "a twin is found by name in the same partial; a middle bone has none");
        var lonely = PartialSkeleton.Build(0, default, "", ["n_root", "j_te_l"], [-1, 0], -1, -1);
        Assertions.Check(PoseMirror.TwinIndex(lonely, 1) == -1, "a twin the partial lacks is none");
        Assertions.Check(MirrorModes.Next(MirrorMode.None) == MirrorMode.Copy && MirrorModes.Next(MirrorMode.Copy) == MirrorMode.Mirror &&
                         MirrorModes.Next(MirrorMode.Mirror) == MirrorMode.None, "the button cycles None, Copy, Mirror, as Brio's");
    }

    static void FlipSwapsSides()
    {
        var partial = Partial();
        var pose = Posed();
        var flipped = PoseMirror.Flipped(partial, pose)!;
        Assertions.Check(PoseFixture.Near(flipped[HandR].Position, MotionMirror.Position(pose[HandL].Position)) &&
                         PoseFixture.Near(flipped[HandR].Rotation, MotionMirror.Rotation(pose[HandL].Rotation), 1e-5f),
            "the right hand takes the left's place and turn, mirrored across the middle");
        Assertions.Check(PoseFixture.Near(flipped[Head].Position, MotionMirror.Position(pose[Head].Position)) &&
                         PoseFixture.Near(flipped[Head].Rotation, MotionMirror.Rotation(pose[Head].Rotation), 1e-5f), "a middle bone mirrors onto itself");
        var landed = Landed(partial, pose, built => PoseMirror.Flipped(partial, built), out _);
        Assertions.Check(Near(landed, flipped), "the flip lands through the converter");
        Assertions.Check(PoseMirror.Flipped(PartialSkeleton.Build(0, default, "", Names, Parents, -1, -1), pose) == null, "no reference pose: no flip");
    }

    static void FlipTwiceIsIdentity()
    {
        var partial = Partial();
        var pose = Posed(5);
        Assertions.Check(Near(PoseMirror.Flipped(partial, PoseMirror.Flipped(partial, pose)!)!, pose), "mirroring twice gives the pose back");
        // The whole character turned and moved: it mirrors about its own middle.
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, .7f);
        var moved = pose.Select(t => new MotionTransform(Vector3.Transform(t.Position, turn) + new Vector3(.3f, 0, -.2f), Quaternion.Normalize(turn * t.Rotation), t.Scale)).ToArray();
        var once = PoseMirror.Flipped(partial, moved)!;
        Assertions.Check(Near(PoseMirror.Flipped(partial, once)!, moved), "a turned root mirrors back too");
        Assertions.Check(once[Root] == moved[Root] || PoseFixture.Near(once[Root], moved[Root]), "the root stays where it stands");
        var local = MotionMath.Relative(once[Root], once[HandR]).Position;
        Assertions.Check(PoseFixture.Near(local, MotionMirror.Position(MotionMath.Relative(moved[Root], moved[HandL]).Position)),
            "seen from the turned root, the right hand is the left's mirror");
    }

    static void FlipKeepsLocked()
    {
        var partial = Partial();
        var pose = Posed();
        var flipped = PoseMirror.Flipped(partial, pose, b => b == ArmR)!;
        Assertions.Check(PoseFixture.Near(MotionMath.Relative(flipped[ShoulderR], flipped[ArmR]), MotionMath.Relative(pose[ShoulderR], pose[ArmR])),
            "a locked bone keeps its local transform");
        Assertions.Check(PoseFixture.Near(flipped[ArmL].Rotation, MotionMirror.Rotation(pose[ArmR].Rotation), 1e-5f), "its twin still takes its mirror");
    }

    static void MirrorVersusCopy()
    {
        var partial = Partial();
        var pose = Model(Rest());
        var turn = Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(.2f, .9f, .3f)), .5f);
        var target = PoseTargets.Turned(partial, pose, ArmL, turn);

        var mirrored = PoseMirror.Twinned(partial, pose, target, b => b == ArmL ? MirrorMode.Mirror : MirrorMode.None);
        Assertions.Check(PoseFixture.Near(mirrored[ArmR].Rotation, Quaternion.Normalize(MotionMirror.Rotation(turn) * pose[ArmR].Rotation), 1e-5f),
            "Mirror turns the twin by the mirrored turn");
        Assertions.Check(PoseFixture.Near(mirrored[HandR].Position, MotionMirror.Position(mirrored[HandL].Position)) &&
                         PoseFixture.Near(mirrored[IndexAR].Position, MotionMirror.Position(mirrored[IndexAL].Position)),
            "on a symmetric body the twin's arm ends where the edited one's mirror is");
        Assertions.Check(mirrored[ArmL] == target[ArmL] && mirrored[Head] == target[Head], "the edited bone and the rest keep the target exactly");

        var copied = PoseMirror.Twinned(partial, pose, target, b => b == ArmL ? MirrorMode.Copy : MirrorMode.None);
        var own = Quaternion.Inverse(pose[ArmL].Rotation) * turn * pose[ArmL].Rotation;
        Assertions.Check(PoseFixture.Near(copied[ArmR].Rotation, Quaternion.Normalize(pose[ArmR].Rotation * own), 1e-5f),
            "Copy turns the twin by the same turn in its own axes");
        Assertions.Check(!PoseFixture.Near(copied[ArmR].Rotation, mirrored[ArmR].Rotation, 1e-4f), "Copy and Mirror differ");

        var moveTarget = PoseTargets.Moved(partial, pose, HandL, new Vector3(.02f, .03f, -.01f));
        var movedCopy = PoseMirror.Twinned(partial, pose, moveTarget, b => b == HandL ? MirrorMode.Copy : MirrorMode.None);
        var movedMirror = PoseMirror.Twinned(partial, pose, moveTarget, b => b == HandL ? MirrorMode.Mirror : MirrorMode.None);
        Assertions.Check(PoseFixture.Near(movedCopy[HandR].Position - pose[HandR].Position, new Vector3(.02f, .03f, -.01f)) &&
                         PoseFixture.Near(movedMirror[HandR].Position - pose[HandR].Position, new Vector3(-.02f, .03f, -.01f)),
            "a move: Copy the same in model space, Mirror reflected");

        var landed = Landed(partial, pose, built => PoseMirror.Twinned(partial, built, PoseTargets.Turned(partial, built, ArmL, turn),
            b => b == ArmL ? MirrorMode.Mirror : MirrorMode.None), out var edits);
        Assertions.Check(Near(landed, mirrored) && edits == 2, "the twin's change lands through the converter, two offsets");

        // An IK solve's chain: every bone it turned gives its own change to its twin.
        var chain = PoseTargets.Turned(partial, target, HandL, Quaternion.CreateFromAxisAngle(Vector3.UnitY, .7f));
        var chainMirrored = PoseMirror.Twinned(partial, pose, chain, _ => MirrorMode.Mirror);
        Assertions.Check(PoseFixture.Near(chainMirrored[IndexAR].Position, MotionMirror.Position(chainMirrored[IndexAL].Position)) &&
                         PoseFixture.Near(chainMirrored[IndexAR].Rotation, MotionMirror.Rotation(chainMirrored[IndexAL].Rotation), 1e-5f) &&
                         chainMirrored[ShoulderR] == pose[ShoulderR], "a turned chain mirrors bone by bone; the bones above it stay");
    }

    static void MirrorFollowsBodyTurn()
    {
        var partial = Partial();
        // The body turned at the hips: its middle turns with it.
        var pose = PoseTargets.Turned(partial, Model(Rest()), Hips, Quaternion.CreateFromAxisAngle(Vector3.UnitY, .6f));
        var turn = Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(.5f, .1f, .8f)), .4f);
        var mirrored = PoseMirror.Twinned(partial, pose, PoseTargets.Turned(partial, pose, ArmL, turn), b => b == ArmL ? MirrorMode.Mirror : MirrorMode.None);
        Assertions.Check(PoseFixture.Near(MotionMath.Relative(mirrored[Spine], mirrored[HandR]).Position,
                MotionMirror.Position(MotionMath.Relative(mirrored[Spine], mirrored[HandL]).Position)),
            "the twin mirrors across the turned body's middle, not the character's");
    }

    static void TwinSkipped()
    {
        var partial = Partial();
        var pose = Model(Rest());
        var target = PoseTargets.Turned(partial, pose, ArmL, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .3f));
        Assertions.Check(ReferenceEquals(PoseMirror.Twinned(partial, pose, target, _ => MirrorMode.Mirror, b => b == ArmR), target), "a locked twin is left alone");
        var both = PoseTargets.Turned(partial, target, ArmR, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -.3f));
        Assertions.Check(ReferenceEquals(PoseMirror.Twinned(partial, pose, both, _ => MirrorMode.Copy), both), "a twin the edit changed itself is left alone");
        Assertions.Check(ReferenceEquals(PoseMirror.Twinned(partial, pose, target, _ => MirrorMode.None), target), "no mode: nothing");
    }

    static void HandShapeLands()
    {
        var partial = Partial();
        var skeleton = partial.Description!;
        var rig = HandRig.For(skeleton, MotionSide.Left);
        Assertions.Check(rig != null && rig.Chains.Length == 2 && !rig.HasTips, "the left hand's rig: two fingers, no tips");
        var turns = HandShapes.Targets(skeleton, rig!, new HandShape("fist", .2f), rig!.HasTips);
        Assertions.Check(turns.Keys.Order().SequenceEqual([IndexAL, IndexBL, MiddleAL, MiddleBL]), "a shape turns every finger bone of the hand");
        Assertions.Check(HandShapes.Targets(skeleton, rig, new HandShape("nope"), false).Count == 0, "an unknown shape turns nothing");
        var pose = Posed(9);
        var landed = Landed(partial, pose, built => PoseTargets.WithLocalTurns(partial, built, turns), out var edits);
        var reached = turns.All(pair => PoseFixture.Near(MotionMath.Relative(landed[Parents[pair.Key]], landed[pair.Key]).Rotation, pair.Value, 1e-5f));
        Assertions.Check(reached, "each finger bone lands on its local turn, parents first");
        Assertions.Check(edits == turns.Count, $"only the finger bones get offsets ({edits})");
        Assertions.Check(PoseFixture.FirstDifference(landed[..IndexAL], pose[..IndexAL]) < 0 && PoseFixture.FirstDifference(landed[ShoulderR..], pose[ShoulderR..]) < 0,
            "the other hand and the body stay as they were");
    }

    static void PivotOrbits()
    {
        var partial = Partial();
        var pose = Model(Rest());
        var turn = Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(.3f, 1, .2f)), .8f);
        int[] bones = [ArmL, HandL, ArmR];
        var target = PoseChange.AboutPivot(partial, pose, ArmL, bones, PoseChange.None with { Turn = turn });
        var pivot = pose[ArmL].Position;
        bool Orbits(int b) => PoseFixture.Near(target[b].Position, pivot + Vector3.Transform(pose[b].Position - pivot, turn)) &&
                              PoseFixture.Near(target[b].Rotation, Quaternion.Normalize(turn * pose[b].Rotation), 1e-5f);
        Assertions.Check(Orbits(ArmL) && Orbits(ArmR) && Orbits(HandR), "every selected bone and the bones below orbit the primary bone, turned as one");
        Assertions.Check(Orbits(HandL), "a selected bone below another selected one isn't turned twice");
        var perBone = PoseChange.Apply(partial, pose, ArmL, bones, PoseChange.None with { Turn = turn });
        Assertions.Check(!PoseFixture.Near(perBone[ArmR].Position, target[ArmR].Position), "without the pivot each bone turns about itself");
        Assertions.Check(Near(Landed(partial, pose, built => PoseChange.AboutPivot(partial, built, ArmL, bones, PoseChange.None with { Turn = turn }), out _), target),
            "the pivot turn lands through the converter");
    }
}
