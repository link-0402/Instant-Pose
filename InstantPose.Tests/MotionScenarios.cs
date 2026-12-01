using System.Numerics;
using InstantPose.Posing;
using InstantPose.Tests.Support;
using static InstantPose.Tests.Support.PoseFixture;

namespace InstantPose.Tests;

/// <summary>Pose maths, the reference pose, readable bone names, target poses, pose captures and the selection.</summary>
internal static class MotionScenarios
{
    public static void Run()
    {
        Scenarios.Run(SpaceRoundTrip);
        Scenarios.Run(TurnMaths);
        Scenarios.Run(ReferencePose);
        Scenarios.Run(ReferenceMismatch);
        Scenarios.Run(ReadableNames);
        Scenarios.Run(TurnTarget);
        Scenarios.Run(MoveTarget);
        Scenarios.Run(RestTarget);
        Scenarios.Run(CaptureFreshness);
        Scenarios.Run(Selection);
    }

    static void SpaceRoundTrip()
    {
        var skeleton = Partial().Description!;
        var local = Locals();
        var model = MotionMath.ModelSpace(skeleton, local);
        Assertions.Check(FirstDifference(MotionMath.LocalSpace(skeleton, model), local) < 0, "local to model and back gives the locals");
        Assertions.Check(FirstDifference(MotionMath.ModelSpace(skeleton, MotionMath.LocalSpace(skeleton, model)), model) < 0, "model to local and back gives the model pose");
        Assertions.Check(Near(MotionMath.Compose(model[Spine], MotionMath.Relative(model[Spine], model[Head])), model[Head]), "Compose undoes Relative");
        Assertions.Check(Near(model[Hand].Scale, local[Root].Scale * local[Hips].Scale * local[Spine].Scale * local[Arm].Scale * local[Hand].Scale), "scales multiply down the chain");
        Assertions.Reject(() => MotionMath.ModelSpace(skeleton, local.AsSpan(1)), "a pose of another length is refused");
        var index = MotionMath.Index(skeleton);
        Assertions.Check(index["j_te_l"] == Hand && index.Count == Names.Length, "bone indices by name");
    }

    static void TurnMaths()
    {
        var q = Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(1, 2, 3)), 0.8f);
        Assertions.Check(Near(MotionMath.Pow(q, 0), Quaternion.Identity) && Near(MotionMath.Pow(q, 1), q) && Near(MotionMath.Pow(q, 2), q * q), "Pow: none, itself, twice");
        Assertions.Check(Near(MotionMath.Pow(-q, 0.5f) * MotionMath.Pow(-q, 0.5f), q), "Pow takes the short way for -q");
        var other = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -1.1f);
        Assertions.Check(Near(MotionMath.Slerp(q, other, 0), q) && Near(MotionMath.Slerp(q, -other, 1), other), "Slerp ends");
        Assertions.Check(Quaternion.Dot(MotionMath.Align(-q, q), q) > 0, "Align flips to the near sign");
        var lerp = MotionMath.Lerp(new MotionTransform(Vector3.Zero, Quaternion.Identity, Vector3.One), new MotionTransform(Vector3.One, Quaternion.Identity, new Vector3(3)), 0.5f);
        Assertions.Check(Near(lerp.Position, new Vector3(0.5f)) && Near(lerp.Scale, new Vector3(2)), "Lerp positions and scales on a line");
        Assertions.Check(MotionMath.Missing("j_ude_b_l").Message.Contains("Left Forearm (j_ude_b_l)", StringComparison.Ordinal), "a missing bone is named readably");
    }

    static void ReferencePose()
    {
        var locals = Locals(11);
        var partial = Partial(locals);
        var skeleton = partial.Description;
        Assertions.Check(skeleton != null && skeleton.Name == "body.sklb" && skeleton.Bones.Length == Names.Length
            && skeleton.Bones[Hand].Parent == Arm && skeleton.Bones[Root].Parent == -1, "a reference pose of the bone count makes a description");
        Assertions.Check(skeleton != null && MotionTransform.From(skeleton.Bones[Arm].Reference) == locals[Arm], "the reference is kept per bone");
        Assertions.Check(skeleton != null && FirstDifference(skeleton.RestModel(), Model(locals)) < 0, "the rest pose in model space");
    }

    static void ReferenceMismatch()
    {
        var locals = Locals();
        Assertions.Check(Partial(locals[..^1]).Description == null, "a reference pose shorter than the bones: none");
        Assertions.Check(Partial([.. locals, MotionTransform.Identity]).Description == null, "a longer one: none");
        Assertions.Check(PartialSkeleton.Build(0, default, "", Names, Parents, -1, -1).Description == null, "no reference pose: none");
        Assertions.Check(PartialSkeleton.Build(0, default, "", ["a", "b"], [1, -1], -1, -1, [MotionTransform.Identity, MotionTransform.Identity]).Description == null,
            "a bone before its parent: none");
        Assertions.Check(PartialSkeleton.Empty(0, default, "").Description == null, "an empty partial has none");
    }

    static void ReadableNames()
    {
        Assertions.Check(BoneNames.Readable("j_kao") == "Head (j_kao)", "a known bone");
        Assertions.Check(BoneNames.Readable("j_ude_b_l") == "Left Forearm (j_ude_b_l)" && BoneNames.Readable("j_asi_d_r") == "Right Foot (j_asi_d_r)", "a sided bone");
        Assertions.Check(BoneNames.Readable("j_foo_bar") == "Foo Bar (j_foo_bar)", "an unknown bone's words");
    }

    static void TurnTarget()
    {
        var partial = Partial();
        var pose = Model(Locals());
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.6f);
        var target = PoseTargets.Turned(partial, pose, Arm, turn);
        Assertions.Check(Near(target[Arm].Position, pose[Arm].Position) && Near(target[Arm].Rotation, turn * pose[Arm].Rotation), "the bone turns in model space about itself");
        Assertions.Check(Near(MotionMath.Relative(target[Arm], target[Hand]), MotionMath.Relative(pose[Arm], pose[Hand])), "its child keeps its local transform");
        Assertions.Check(Near(target[Head], pose[Head]) && Near(target[Spine], pose[Spine]), "other bones stay");
        Assertions.Check(!Near(target[Hand].Position, pose[Hand].Position), "the child moved with it");
    }

    static void MoveTarget()
    {
        var partial = Partial();
        var pose = Model(Locals());
        var delta = new Vector3(0.1f, -0.2f, 0.05f);
        var target = PoseTargets.Moved(partial, pose, Spine, delta);
        Assertions.Check(Near(target[Spine].Position, pose[Spine].Position + delta) && Near(target[Hand].Position, pose[Hand].Position + delta)
            && Near(target[Head].Position, pose[Head].Position + delta), "the bone and the bones below move together");
        Assertions.Check(Near(target[Leg], pose[Leg]) && Near(target[Hips], pose[Hips]), "bones outside it stay");
    }

    static void RestTarget()
    {
        var reference = Locals(3);
        var partial = Partial(reference);
        var pose = Model(Locals(5));
        var target = PoseTargets.AtRest(partial, pose, Arm)!;
        var local = MotionMath.Relative(target[Spine], target[Arm]);
        Assertions.Check(Near(local.Position, reference[Arm].Position) && Near(local.Rotation, reference[Arm].Rotation), "the bone takes its reference place and turn under its parent");
        Assertions.Check(Near(target[Arm].Scale, pose[Arm].Scale), "its scale stays");
        Assertions.Check(Near(MotionMath.Relative(target[Arm], target[Hand]), MotionMath.Relative(pose[Arm], pose[Hand])), "its child follows");
        Assertions.Check(PoseTargets.AtRest(PartialSkeleton.Build(0, default, "", Names, Parents, -1, -1), pose, Arm) == null, "no reference pose, no rest target");
    }

    static void CaptureFreshness()
    {
        var captures = new PoseCaptures();
        var store = new EditStore();
        var partial = Partial();
        Assertions.Check(captures.Latest(Key) == null, "nothing before the first frame");
        var capture = Frame(captures, store, partial, Model(Locals()));
        Assertions.Check(captures.Latest(Key) == capture && capture.Frame == captures.Frame, "the latest frame's capture");
        captures.Frame++;
        Assertions.Check(captures.Latest(Key) == null, "a capture from an older frame is stale");
        Assertions.Check(captures.For(Key, partial) == capture && captures.For(Key, Partial()) != capture, "a rebuilt partial gets a new capture");
        Assertions.Check(captures.Watch(Key) && captures.IsWatched(Key) && captures.IsWatched(Key.ObjectIndex, SkeletonSlot.Body)
            && !captures.IsWatched(Key.ObjectIndex, SkeletonSlot.MainHand), "watching a partial");
        captures.Watch(Key with { ObjectIndex = 202 });
        captures.ClearActor(Key.ObjectIndex);
        Assertions.Check(!captures.IsWatched(Key) && captures.IsWatched(Key with { ObjectIndex = 202 }) && captures.Watched.Count == 1, "clearing an actor drops its watches only");
        captures.ClearAll();
        Assertions.Check(captures.Watched.Count == 0, "clear all");
    }

    static void Selection()
    {
        var selection = new PoseSelection();
        selection.Click("j_kubi", add: false);
        selection.Click("j_kao", add: true);
        Assertions.Check(selection.Count == 2 && selection.Primary == "j_kao", "ctrl-click adds as primary");
        selection.Click("j_kao", add: true);
        Assertions.Check(selection.Count == 1 && selection.Primary == "j_kubi", "ctrl-click again removes it");
        selection.Set(["j_te_l", "j_te_r"], add: true, primary: "j_te_r");
        selection.Keep(bone => bone != "j_te_r");
        Assertions.Check(selection.Count == 2 && selection.Primary == "j_kubi", "keep drops missing bones and the primary falls back");
    }
}
