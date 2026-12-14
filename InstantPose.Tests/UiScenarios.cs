using System.Numerics;
using InstantPose.Camera;
using InstantPose.Posing;
using InstantPose.Tests.Support;
using InstantPose.Windows;
using static InstantPose.Tests.Support.PoseFixture;

namespace InstantPose.Tests;

/// <summary>The posing UI's math and rules: gizmo changes, the rotation ball, the value fields, several bones, selection and dots.</summary>
internal static class UiScenarios
{
    public static void Run()
    {
        Scenarios.Run(GizmoTurns);
        Scenarios.Run(GizmoMovesAndScales);
        Scenarios.Run(ChangeIntoFaceFrames);
        Scenarios.Run(BallTurns_);
        Scenarios.Run(FieldChanges);
        Scenarios.Run(SeveralBones);
        Scenarios.Run(ParentAndChildSelected);
        Scenarios.Run(SelectionRules);
        Scenarios.Run(DotRules);
        Scenarios.Run(OverlayAreaRules);
        Scenarios.Run(GestureThroughTheUi);
    }

    static readonly Vector3 At = new(0.1f, 1.2f, -0.3f);
    static readonly Quaternion Bent = Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(0.7f, -0.4f, 1.1f));

    static void GizmoTurns()
    {
        var start = PoseGizmo.Bone(At, Bent);
        var turn = Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(1, 2, -1)), 0.6f);
        // World mode: ImGuizmo turns the matrix about the character's axes, on the left.
        var world = PoseChange.Between(start, PoseGizmo.Bone(At, turn * Bent));
        Assertions.Check(Near(world.Turn, turn) && !world.Moves && !world.Scales, "a world-axes gizmo turn is that turn in model space, with no move or scale");
        // Local mode: about the bone's own axes, on the right; as a model-space turn it is that turn seen from the bone.
        var local = PoseChange.Between(start, PoseGizmo.Bone(At, Bent * turn));
        Assertions.Check(Near(local.Turn, Bent * turn * Quaternion.Inverse(Bent)), "a bone-axes gizmo turn is the bone's own turn carried into model space");
        Assertions.Check(Near(local.Turn * Bent, Bent * turn), "made on the left, the model-space turn lands the bone where the gizmo put it");
        Assertions.Check(PoseChange.Between(start, start).IsNone, "an unmoved gizmo is no change");
    }

    static void GizmoMovesAndScales()
    {
        var start = PoseGizmo.Bone(At, Bent);
        var move = new Vector3(0.05f, -0.02f, 0.1f);
        var moved = PoseChange.Between(start, PoseGizmo.Bone(At + move, Bent));
        Assertions.Check(Near(moved.Move, move) && !moved.Turns && !moved.Scales, "a gizmo move is the same move in model space");
        // ImGuizmo scales along the bone's own axes, before its turn.
        var factor = new Vector3(1.5f, 0.8f, 1.1f);
        var scaled = PoseChange.Between(start, Matrix4x4.CreateScale(factor) * start);
        Assertions.Check(Near(scaled.Scale, factor) && !scaled.Turns && !scaled.Moves, "a gizmo scale is the factor along the bone's axes, with no turn or move");
        // A second step from the scaled matrix still measures from where the drag began.
        var further = PoseChange.Between(start, Matrix4x4.CreateScale(factor * 2) * start);
        Assertions.Check(Near(further.Scale, factor * 2), "the factor is the whole change since the drag began");
        var kept = new PoseChange(Bent, move, factor).Keep(true, false, false);
        Assertions.Check(Near(kept.Turn, Bent) && kept.Move == Vector3.Zero && kept.Scale == Vector3.One, "Keep leaves only the parts the operation makes");
    }

    static void ChangeIntoFaceFrames()
    {
        var change = new PoseChange(Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.4f), new Vector3(0, 0.1f, 0), new Vector3(1.2f, 1, 1));
        var same = change.Into(Quaternion.Identity);
        Assertions.Check(same == change, "no root turn leaves the change as it is");
        var root = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        var framed = change.Into(root);
        // Turned back into the character's frames, the change is the one the gizmo made.
        Assertions.Check(Near(root * framed.Turn * Quaternion.Inverse(root), change.Turn) && Near(Vector3.Transform(framed.Move, root), change.Move),
            "the change in a face's frames is the gizmo's change seen through the root turn");
        Assertions.Check(framed.Scale == change.Scale, "the scale factor is along the bone's axes either way");
    }

    static void BallTurns_()
    {
        var angle = 0.3f;
        var step = BallTurns.AxisTurn(0, angle);
        // Bone axes: the turn is about the bone's own X, which stays where it is.
        var model = BallTurns.ToModel(step, Bent, false);
        var boneX = Vector3.Transform(Vector3.UnitX, Bent);
        Assertions.Check(Near(Vector3.Transform(boneX, model), boneX), "a bone-axes ring turns about the bone's own axis");
        Assertions.Check(Near(model * Bent, Bent * step), "made on the left, it turns the bone as the ring's own turn on the right");
        // Character axes: about the character's X.
        var character = BallTurns.ToModel(step, Bent, true);
        Assertions.Check(Near(Vector3.Transform(Vector3.UnitX, character), Vector3.UnitX), "a character-axes ring turns about the character's axis");
        Assertions.Check(Near(BallTurns.AxisTurn(1, angle), Quaternion.CreateFromAxisAngle(Vector3.UnitY, -angle)), "the Y ring turns the way Brio's does");
        // A drag's steps: about the turned bone's axes they follow the turn so far, about the character's they come after it.
        var x = BallTurns.AxisTurn(0, 0.2f);
        var y = BallTurns.AxisTurn(1, 0.5f);
        var bone = BallTurns.Accumulate(BallTurns.Accumulate(Quaternion.Identity, x, false), y, false);
        var fixedAxes = BallTurns.Accumulate(BallTurns.Accumulate(Quaternion.Identity, x, true), y, true);
        Assertions.Check(Near(bone, x * y) && Near(fixedAxes, y * x), "bone-axes steps follow the turn so far; character-axes steps come after it");
        Assertions.Check(Near(BallTurns.WheelTurn(2, 1, false), BallTurns.AxisTurn(2, 0.01f)) && Near(BallTurns.WheelTurn(2, -3, true), BallTurns.AxisTurn(2, -0.003f)),
            "a wheel notch turns a hundredth of a radian, a thousandth with Shift");
    }

    static void FieldChanges()
    {
        var start = new MotionTransform(At, Bent, new Vector3(1.1f, 0.9f, 1));
        var euler = BoneOffset.ToEuler(Bent);
        Assertions.Check(Near(BoneOffset.FromEuler(euler), Bent), "the angles shown turn back into the rotation read");
        Assertions.Check(PoseChange.FromFields(start, euler, start.Position, euler, start.Scale).IsNone, "fields left as they were are no change");
        var typed = euler + new Vector3(10, 0, 0);
        var turned = PoseChange.FromFields(start, euler, start.Position, typed, start.Scale);
        Assertions.Check(Near(turned.Turn * Bent, BoneOffset.FromEuler(typed)) && !turned.Moves && !turned.Scales,
            "typed angles turn the bone to exactly those angles");
        var moved = PoseChange.FromFields(start, euler, start.Position + new Vector3(0, 0.25f, 0), euler, start.Scale);
        Assertions.Check(Near(moved.Move, new Vector3(0, 0.25f, 0)) && !moved.Turns, "a typed position moves the bone there");
        var scaled = PoseChange.FromFields(start, euler, start.Position, euler, new Vector3(2.2f, 0.9f, 1));
        Assertions.Check(Near(scaled.Scale, new Vector3(2, 1, 1)), "a typed scale is the factor from the scale shown");
        for (var seed = 0; seed < 10; seed++)
        {
            var random = new Random(seed);
            var rotation = RandomTurn(random, 3);
            Assertions.Check(Near(BoneOffset.FromEuler(BoneOffset.ToEuler(rotation)), rotation, 1e-5f), $"seed {seed}: angles round trip");
        }
    }

    static void SeveralBones()
    {
        var partial = Partial();
        var pose = Model(Locals());
        Assertions.Check(ReferenceEquals(PoseChange.Apply(partial, pose, Arm, [Arm, Leg], PoseChange.None), pose), "no change hands the pose back as it was");
        var turn = Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(0.3f, 1, 0.2f)), 0.5f);
        var move = new Vector3(0.02f, 0.05f, -0.01f);
        var target = PoseChange.Apply(partial, pose, Arm, [Leg, Arm], new PoseChange(turn, move, Vector3.One));
        var own = Quaternion.Inverse(pose[Arm].Rotation) * turn * pose[Arm].Rotation;
        Assertions.Check(Near(target[Arm].Rotation, turn * pose[Arm].Rotation) && Near(target[Arm].Position, pose[Arm].Position + move),
            "the primary bone takes the change as it was made");
        Assertions.Check(Near(target[Leg].Rotation, pose[Leg].Rotation * own) && Near(target[Leg].Position, pose[Leg].Position + move),
            "another selected bone turns in its own frame as the primary turned in its own, and moves the same");
        Assertions.Check(Near(MotionMath.Relative(target[Arm], target[Hand]), MotionMath.Relative(pose[Arm], pose[Hand])), "a bone below follows its selected parent");
        Assertions.Check(Near(target[Spine], pose[Spine]) && Near(target[Head], pose[Head]), "bones not selected and not below stay put");
        var factor = new Vector3(1.3f, 1, 0.8f);
        var scaled = PoseChange.Apply(partial, pose, Arm, [Arm, Leg], PoseChange.None with { Scale = factor });
        Assertions.Check(Near(scaled[Arm].Scale, pose[Arm].Scale * factor) && Near(scaled[Leg].Scale, pose[Leg].Scale * factor) && Near(scaled[Hand], pose[Hand]),
            "a scale factor scales each selected bone alone along its own axes");
    }

    static void ParentAndChildSelected()
    {
        var partial = Partial();
        var pose = Model(Locals());
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.4f);
        var target = PoseChange.Apply(partial, pose, Spine, [Spine, Arm], PoseChange.None with { Turn = turn });
        var own = Quaternion.Inverse(pose[Spine].Rotation) * turn * pose[Spine].Rotation;
        var afterParent = PoseTargets.Turned(partial, pose, Spine, turn);
        Assertions.Check(Near(target[Arm].Rotation, afterParent[Arm].Rotation * own), "a selected child takes its own turn on top of its parent's");
    }

    /// <summary>The fixture's body with a face partial hung on its j_kao.</summary>
    static Skeleton WithFace()
    {
        var skeleton = new Skeleton();
        skeleton.Set(Partial());
        skeleton.Set(PartialSkeleton.Build(1, new PartialIdentity(2, 0x200, 3), "face.sklb", ["j_kao", "j_f_a", "j_f_b"], [-1, 0, 0], Head, 0));
        skeleton.Link();
        return skeleton;
    }

    static void SelectionRules()
    {
        var skeleton = WithFace();
        var body = skeleton.Partial(0)!;
        var face = skeleton.Partial(1)!;
        var roots = BoneTree.VisibleRoots(skeleton);
        Assertions.Check(roots.Count == 1 && roots[0].Name == "j_kosi", "the hidden root's children stand in its place at the top");
        Assertions.Check(BoneTree.Subtree(body.Bones[Head]).SequenceEqual(["j_kao", "j_f_a", "j_f_b"]), "the head's subtree reaches the face, its hidden root left out");
        Assertions.Check(BoneTree.Siblings(skeleton, body.Bones[Arm]).SequenceEqual(["j_ude_a_l", "j_kao"]), "siblings are the bones under the same parent");
        Assertions.Check(BoneTree.Siblings(skeleton, face.Bones[1]).SequenceEqual(["j_f_a", "j_f_b"]), "a face bone's siblings are found through its hidden root");
        Assertions.Check(BoneTree.Descendants(body.Bones[Spine]).SequenceEqual(["j_ude_a_l", "j_te_l", "j_kao", "j_f_a", "j_f_b"]),
            "descendants are every shown bone below, parents first");
        Assertions.Check(BoneTree.VisibleParent(face.Bones[1]) == body.Bones[Head] && BoneTree.IsBelow(face.Bones[2], body.Bones[Spine]) &&
                         !BoneTree.IsBelow(body.Bones[Hips], body.Bones[Head]), "a face bone sits under the body's head");

        var selection = new PoseSelection();
        BoneTree.Click(selection, body.Bones[Arm], false, false);
        BoneTree.Click(selection, body.Bones[Leg], true, false);
        Assertions.Check(selection.Bones.SequenceEqual(["j_ude_a_l", "j_asi_a_l"]) && selection.Primary == "j_asi_a_l", "Ctrl+click adds a bone as the primary");
        BoneTree.Click(selection, body.Bones[Leg], true, false);
        Assertions.Check(selection.Bones.SequenceEqual(["j_ude_a_l"]) && selection.Primary == "j_ude_a_l", "Ctrl+click on a selected bone takes it out");
        BoneTree.Click(selection, body.Bones[Head], false, true);
        Assertions.Check(selection.Bones.SequenceEqual(["j_kao", "j_f_a", "j_f_b"]) && selection.Primary == "j_kao", "Shift+click picks the bone with everything below it");
        BoneTree.Click(selection, body.Bones[Arm], true, true);
        Assertions.Check(selection.Count == 5 && selection.Primary == "j_ude_a_l", "Ctrl+Shift+click adds the subtree");
        BoneTree.Click(selection, body.Bones[Hips], false, false);
        Assertions.Check(selection.Bones.SequenceEqual(["j_kosi"]), "a plain click picks only that bone");
    }

    static void DotRules()
    {
        Assertions.Check(!BoneOverlayModes.Dot(BoneOverlayMode.Off, true) && BoneOverlayModes.Dot(BoneOverlayMode.Selected, true) &&
                         !BoneOverlayModes.Dot(BoneOverlayMode.Selected, false) && BoneOverlayModes.Dot(BoneOverlayMode.All, false),
            "off shows none, selected the selected bones, all every bone");
        Assertions.Check(BoneOverlayModes.Next(BoneOverlayMode.Off) == BoneOverlayMode.Selected && BoneOverlayModes.Next(BoneOverlayMode.All) == BoneOverlayMode.Off,
            "the switch steps off, selected, all and round");
        Vector2[] at = [new(100, 100), new(104, 100), new(200, 200), new(101, 101)];
        bool[] shown = [true, true, true, false];
        Assertions.Check(BoneOverlayModes.Nearest(at, shown, new Vector2(103, 100), 10) == 1, "the nearest shown dot takes the mouse");
        Assertions.Check(BoneOverlayModes.Nearest(at, shown, new Vector2(101, 101), 10) == 0, "a hidden dot never does");
        Assertions.Check(BoneOverlayModes.Nearest(at, shown, new Vector2(150, 150), 10) == -1, "nothing beyond the reach");
    }

    static void OverlayAreaRules()
    {
        // A human: the body with the head, an ear and a fringe bone under it; the face partial and a hair partial hang on the head by
        // their hidden roots, the hair's with a strand under its j_kami_a.
        var body = PartialSkeleton.Build(0, new PartialIdentity(1, 0x100, 7), "chara/human/c1401/skeleton/base/b0001/skl_c1401b0001.sklb",
            ["n_root", "j_kosi", "j_kubi", "j_kao", "j_mimi_l", "j_kami_f_l", "j_ude_a_l"], [-1, 0, 1, 2, 3, 3, 2], -1, -1, human: true);
        var face = PartialSkeleton.Build(1, new PartialIdentity(2, 0x200, 3), "chara/human/c1401/skeleton/face/f0001/skl_c1401f0001.sklb",
            ["j_kao", "j_f_face", "j_f_eye_l"], [-1, 0, 1], 3, 0, human: true);
        var hair = PartialSkeleton.Build(2, new PartialIdentity(3, 0x300, 3), "chara/human/c1401/skeleton/hair/h0101/skl_c1401h0101.sklb",
            ["j_kao", "j_kami_a", "strand_1"], [-1, 0, 1], 3, 0, human: true);
        var skeleton = new Skeleton();
        skeleton.Set(body);
        skeleton.Set(face);
        skeleton.Set(hair);
        skeleton.Link();
        OverlayAreas Area(PartialSkeleton partial, string name) => BoneOverlayModes.Area(skeleton, partial.Find(name)!);
        Assertions.Check(Area(body, "j_kosi") == OverlayAreas.Body && Area(body, "j_ude_a_l") == OverlayAreas.Body, "the hips and the arm are body");
        Assertions.Check(Area(body, "j_kao") == OverlayAreas.Body, "the head itself is body, as the map's body page shows it");
        Assertions.Check(Area(face, "j_f_face") == OverlayAreas.Face && Area(face, "j_f_eye_l") == OverlayAreas.Face, "the face partial's bones are face");
        Assertions.Check(Area(body, "j_mimi_l") == OverlayAreas.Face, "an ear under the body's head is face, as on the map's face page");
        Assertions.Check(Area(body, "j_kami_f_l") == OverlayAreas.Hair && Area(hair, "j_kami_a") == OverlayAreas.Hair, "a hair-named bone is hair, under the head or not");
        Assertions.Check(Area(hair, "strand_1") == OverlayAreas.Hair, "a bone under a hair bone is hair whatever its name");

        Assertions.Check(!BoneOverlayModes.Dot(BoneOverlayMode.All, false, OverlayAreas.Face, OverlayAreas.Body | OverlayAreas.Hair) &&
                         BoneOverlayModes.Dot(BoneOverlayMode.All, false, OverlayAreas.Hair, OverlayAreas.Body | OverlayAreas.Hair), "All shows the dots of the areas on only");
        Assertions.Check(BoneOverlayModes.Dot(BoneOverlayMode.All, true, OverlayAreas.Face, OverlayAreas.None), "a selected bone keeps its dot with its area off");
        Assertions.Check(BoneOverlayModes.Dot(BoneOverlayMode.Selected, true, OverlayAreas.Face, OverlayAreas.Body) &&
                         !BoneOverlayModes.Dot(BoneOverlayMode.Selected, false, OverlayAreas.Body, OverlayAreas.All), "Selected shows the selection, whatever the areas");
        Assertions.Check(!BoneOverlayModes.Dot(BoneOverlayMode.Off, true, OverlayAreas.Body, OverlayAreas.All), "Off shows none");
        Assertions.Check(new Configuration().OverlayAreas == OverlayAreas.All, "a new configuration shows every area");
    }

    static void GestureThroughTheUi()
    {
        var partial = Partial();
        var basePose = Model(Locals());
        var captures = new PoseCaptures();
        var store = new EditStore();
        var history = new PoseHistory();
        var gestures = new PoseGestures(store, history, captures);
        captures.Watch(Key);
        Frame(captures, store, partial, basePose);

        // A drag that ends where it began leaves nothing behind.
        Assertions.Check(gestures.Begin(Key), "the gizmo's gesture begins");
        gestures.Update(pose => PoseChange.Apply(partial, pose, Arm, [Arm], PoseChange.Between(Matrix4x4.Identity, Matrix4x4.Identity)));
        Assertions.Check(!gestures.End() && store.Count == 0 && history.UndoCount(Key.ObjectIndex) == 0, "an unmoved drag leaves no edit and no undo step");

        // A scale drag on two bones: one undo step, and the writer lands each bone on its factor.
        var factor = new Vector3(1.5f, 1, 1);
        Frame(captures, store, partial, basePose);
        Assertions.Check(gestures.Begin(Key), "the scale gesture begins");
        Assertions.Check(gestures.Update(pose => PoseChange.Apply(partial, pose, Arm, [Arm, Leg], PoseChange.None with { Scale = factor })), "the scale is sent");
        Assertions.Check(gestures.End() && history.UndoCount(Key.ObjectIndex) == 1, "the drag is one undo step");
        var final = Frame(captures, store, partial, basePose).Final;
        Assertions.Check(Near(final[Arm].Scale, basePose[Arm].Scale * factor) && Near(final[Leg].Scale, basePose[Leg].Scale * factor) &&
                         Near(final[Hand], basePose[Hand]), "the writer scales each selected bone by the factor and leaves the hand alone");
    }
}
