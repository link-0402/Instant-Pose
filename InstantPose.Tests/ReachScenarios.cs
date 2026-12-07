using System.Numerics;
using InstantPose.Camera;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// Reach to (<see cref="BoneReach"/>): the aim with its gap, the step into a turned and scaled actor's model space, the miss and its words,
/// the offered bones, every refusal, and a reach run as the editor runs it (one Start-mode gesture, the hand's IK drag to the aim) on the
/// synthetic body: within arm's length it lands within 1 mm with the arm's lengths kept, out of reach it reports how far short it stopped,
/// and either way it is one undo step that an undo takes back exactly.
/// </summary>
internal static class ReachScenarios
{
    public static void Run()
    {
        Scenarios.Run(AimRules);
        Scenarios.Run(AimThroughTurnedScaledActors);
        Scenarios.Run(MissWords);
        Scenarios.Run(OfferedBones);
        Scenarios.Run(Refusals);
        Scenarios.Run(ReachWithinArmsLength);
        Scenarios.Run(ReachOutOfReach);
    }

    static readonly PartialKey Key = new(201, SkeletonSlot.Body, 0);

    // The posed actor stands turned and scaled in the world, as a GPose actor does.
    static readonly Matrix4x4 Posed = PoseGizmo.World(new Vector3(2, 0.1f, 3), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.7f), new Vector3(1.1f));

    static void AimRules()
    {
        var target = new Vector3(1, 1.2f, -0.5f);
        var current = target + new Vector3(0.3f, -0.4f, 0);
        Assertions.Check(BoneReach.Aim(target, current, 0) == target, "a gap of 0 aims at the target itself");
        var aim = BoneReach.Aim(target, current, 0.03f);
        var along = Vector3.Normalize(current - target);
        Assertions.Check(MathF.Abs(Vector3.Distance(aim, target) - 0.03f) < 1e-6f && Vector3.Dot(Vector3.Normalize(aim - target), along) > 0.99999f,
            "a gap stops that far short, on the line towards the bone");
        var close = target + new Vector3(0, 0.01f, 0);
        var outward = BoneReach.Aim(target, close, 0.03f);
        Assertions.Check(MathF.Abs(Vector3.Distance(outward, target) - 0.03f) < 1e-6f && outward.Y > target.Y,
            "a bone closer than the gap moves out to the gap on the same side, never through the target");
        var same = BoneReach.Aim(target, target, 0.03f);
        Assertions.Check(float.IsFinite(same.X) && float.IsFinite(same.Y) && float.IsFinite(same.Z) && same == target,
            "coincident points give the target, finite");
        Assertions.Check(BoneReach.Gap(0.5f) == BoneReach.MaxGap && BoneReach.Gap(-1) == 0 && BoneReach.Gap(float.NaN) == BoneReach.DefaultGap,
            "the gap is kept between 0 and 30 cm, the default for a value that isn't a number");
        Assertions.Check(MathF.Abs(Vector3.Distance(BoneReach.Aim(target, current, 2), target) - BoneReach.MaxGap) < 1e-6f, "a gap past 30 cm aims at 30 cm");
    }

    /// <summary>The aim is worked out in the world and taken into the posed actor's model space; the target's own actor only places the target.</summary>
    static void AimThroughTurnedScaledActors()
    {
        var other = PoseGizmo.World(new Vector3(2.6f, 0, 3.4f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, -2.2f), new Vector3(0.9f));
        var target = Vector3.Transform(new Vector3(-0.5f, 1.08f, 0.02f), other);
        var currentModel = new Vector3(0.5f, 1.08f, 0.02f);
        var aimModel = BoneReach.AimInModel(target, currentModel, Posed, 0.05f);
        Assertions.Require(aimModel != null, "a scaled actor's aim comes back in its model space");
        var aimWorld = Vector3.Transform(aimModel!.Value, Posed);
        var currentWorld = Vector3.Transform(currentModel, Posed);
        Assertions.Check(MathF.Abs(Vector3.Distance(aimWorld, target) - 0.05f) < 1e-5f &&
                         Vector3.Dot(Vector3.Normalize(aimWorld - target), Vector3.Normalize(currentWorld - target)) > 0.9999f,
            "the gap is in world metres, on the world line to the bone");
        Assertions.Check(BoneReach.AimInModel(target, currentModel, PoseGizmo.World(Vector3.Zero, Quaternion.Identity, Vector3.Zero), 0.05f) == null,
            "a scale of zero can't be undone: no aim");
        Assertions.Check(MathF.Abs(BoneReach.WorldMiss(0.1f, new Vector3(1.1f)) - 0.11f) < 1e-6f, "a model-space miss is scaled into the world");
    }

    static void MissWords()
    {
        Assertions.Check(BoneReach.Result(0) == "Reached the target." && BoneReach.Result(0.004f) == "Reached the target.", "under 5 mm counts as reached");
        Assertions.Check(BoneReach.Result(0.12f) == "Stopped 12 cm short: out of reach.", $"a miss says how far short ({BoneReach.Result(0.12f)})");
        Assertions.Check(BoneReach.Result(0.006f) == "Stopped 1 cm short: out of reach.", "a small miss still says at least 1 cm");
    }

    static void OfferedBones()
    {
        var (common, rest) = BoneReach.Choices(["n_root", "j_kosi", "j_te_l", "j_te_r", "j_kao", "j_te_l", "j_f_face", "j_asi_b_r"]);
        Assertions.Check(common.SequenceEqual(["j_te_l", "j_te_r", "j_kao", "j_kosi", "j_asi_b_r"]), $"the common targets the skeleton has, in their order ({string.Join(", ", common)})");
        Assertions.Check(rest.SequenceEqual(["n_root", "j_f_face"]), $"then every other bone once, in the skeleton's order ({string.Join(", ", rest)})");
        Assertions.Check(BoneReach.Common.All(bone => BoneNames.Readable(bone) != bone), "every common target has a readable name");
    }

    static void Refusals()
    {
        var ready = new ReachFacts(true, false, false, "j_te_l", false, true, false, true, true, "j_te_r", true);
        Assertions.Check(BoneReach.Refusal(ready) == null, "a ready reach runs");
        Assertions.Check(BoneReach.Refusal(ready with { InGPose = false }) == "Enter GPose first.", "outside GPose");
        Assertions.Check(BoneReach.Refusal(ready with { Previewing = true }) == "Apply or cancel the pose import first.", "an import's preview is open");
        Assertions.Check(BoneReach.Refusal(ready with { Busy = true }) == "Finish the current edit first.", "another gesture is open");
        Assertions.Check(BoneReach.Refusal(ready with { Active = null }) == "Select a bone to move first.", "no bone selected");
        Assertions.Check(BoneReach.Refusal(ready with { ActiveLocked = true }) == "Left Hand (j_te_l) is locked. Unlock it to pose it.", "a locked bone");
        Assertions.Check(BoneReach.Refusal(ready with { TargetTracked = false }) == "The target actor is gone.", "the target actor is gone");
        Assertions.Check(BoneReach.Refusal(ready with { TargetBone = "" }) == "Pick a target bone.", "no target bone");
        Assertions.Check(BoneReach.Refusal(ready with { SameActor = true, TargetBone = "j_te_l" }) == "That's the bone you're moving. Pick another target.",
            "the target is the selected bone itself");
        Assertions.Check(BoneReach.Refusal(ready with { SameActor = true }) == null, "another bone of the same actor is a target");
        Assertions.Check(BoneReach.Refusal(ready with { SameActor = true, BodySlot = false, TargetBone = "j_te_l" }) == null,
            "a weapon's bone of the same name isn't the body's");
        Assertions.Check(BoneReach.Refusal(ready with { TargetRead = false }) == "Can't read the target bone right now. The actor may be redrawing.",
            "the target bone doesn't read");
        Assertions.Check(BoneReach.Refusal(ready with { ActiveRead = false }) == "Can't read the active bone right now.", "the active bone doesn't read");
        Assertions.Check(BoneReach.Refusal(ready with { Busy = true, Active = null, TargetTracked = false }) == "Finish the current edit first.",
            "an edit under way is said first");
    }

    /// <summary>What the editor's reach does after its refusals: the aim in model space, one Start-mode gesture with the hand's IK drag, ended.</summary>
    static (float Miss, Vector3 AimWorld, MotionTransform[] Final, MotionTransform[] Start, Func<string, int> At, BoneEdit[] Before, PoseGestures Gestures, PoseHistory History, EditStore Store)
        Reach(Vector3 targetWorld, float gap)
    {
        var partial = IkScenarios.Partial(out _);
        var skeleton = partial.Description!;
        var captures = new PoseCaptures();
        var store = new EditStore();
        var history = new PoseHistory();
        var gestures = new PoseGestures(store, history, captures);
        // An edit from before, on a bone the reach doesn't touch: the undo must give it back bit for bit.
        store.Set(new BoneKey(Key.ObjectIndex, Key.Slot, Key.Partial, "j_asi_d_r"), BoneOffset.Identity with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.3f) });
        var before = store.Snapshot;
        var basePose = skeleton.RestModel();
        var start = PoseFixture.Frame(captures, store, partial, basePose, Key).Final;
        var hand = partial.IndexOf("j_te_l");
        var aim = BoneReach.AimInModel(targetWorld, start[hand].Position, Posed, gap)!.Value;
        Assertions.Require(gestures.Begin(Key, GestureMode.Start), "the reach's gesture begins");
        var ik = new IkDrag(skeleton, hand, [hand], ["j_te_l"], new DragHolds(), true, false);
        Assertions.Require(ik.Moves == IkMove.Reach, "the hand drags with the limb solve");
        // The gizmo's start is the hand as shown, so the move is the aim less that.
        Assertions.Require(gestures.Update(pose => ik.Move(pose, aim - start[hand].Position, 0)), "the reach's update goes through");
        Assertions.Check(gestures.End(), "the reach leaves an undo step");
        var final = PoseFixture.Frame(captures, store, partial, basePose, Key).Final;
        return (BoneReach.WorldMiss(ik.Last!.Miss, new Vector3(1.1f)), Vector3.Transform(aim, Posed), final, start, partial.IndexOf, before, gestures, history, store);
    }

    static void ReachWithinArmsLength()
    {
        var target = Vector3.Transform(new Vector3(0.45f, 1.15f, 0.25f), Posed);
        var (miss, aimWorld, final, start, at, before, gestures, history, store) = Reach(target, 0.03f);
        var handWorld = Vector3.Transform(final[at("j_te_l")].Position, Posed);
        Assertions.Check(Vector3.Distance(handWorld, aimWorld) < 1e-3f, $"the hand lands within 1 mm of the aim ({Vector3.Distance(handWorld, aimWorld) * 1000:F2} mm)");
        Assertions.Check(MathF.Abs(Vector3.Distance(handWorld, target) - 0.03f) < 1e-3f, "3 cm short of the target bone, in the world");
        Assertions.Check(miss < BoneReach.ReachedWithin && BoneReach.Result(miss) == "Reached the target.", $"it reports reached (miss {miss})");
        float Length(MotionTransform[] pose, string a, string b) => Vector3.Distance(pose[at(a)].Position, pose[at(b)].Position);
        Assertions.Check(MathF.Abs(Length(final, "j_ude_a_l", "j_ude_b_l") - Length(start, "j_ude_a_l", "j_ude_b_l")) < 1e-4f &&
                         MathF.Abs(Length(final, "j_ude_b_l", "j_te_l") - Length(start, "j_ude_b_l", "j_te_l")) < 1e-4f,
            "the upper arm and the forearm keep their lengths");
        Assertions.Check(history.UndoCount(Key.ObjectIndex) == 1, "one undo step");
        Assertions.Check(gestures.Undo(Key.ObjectIndex) && store.Snapshot.SequenceEqual(before), "an undo restores the edits exactly");
    }

    static void ReachOutOfReach()
    {
        var target = Vector3.Transform(new Vector3(1.4f, 1.6f, 0.6f), Posed);
        var (miss, aimWorld, final, _, at, before, gestures, history, store) = Reach(target, 0.03f);
        var handWorld = Vector3.Transform(final[at("j_te_l")].Position, Posed);
        Assertions.Check(miss > 0.3f, $"out of reach, the hand stops short ({miss:F3} m)");
        Assertions.Check(MathF.Abs(Vector3.Distance(handWorld, aimWorld) - miss) < 1e-3f, "the reported miss is how far the hand is from the aim, in the world");
        Assertions.Check(BoneReach.Result(miss) == $"Stopped {MathF.Round(miss * 100):0} cm short: out of reach.", BoneReach.Result(miss));
        Assertions.Check(history.UndoCount(Key.ObjectIndex) == 1 && gestures.Undo(Key.ObjectIndex) && store.Snapshot.SequenceEqual(before),
            "still one undo step, taken back exactly");
    }
}
