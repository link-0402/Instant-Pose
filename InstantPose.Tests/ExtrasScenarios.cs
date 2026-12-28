using System.Numerics;
using InstantPose.Camera;
using InstantPose.Posing;
using InstantPose.Tests.Support;
using InstantPose.Windows;

namespace InstantPose.Tests;

/// <summary>P1.5b's pure parts: hotkey matching, dot offsets, the model transform's record and undo, the slot picker and the mirror's physics rule.</summary>
internal static class ExtrasScenarios
{
    public static void Run()
    {
        Scenarios.Run(HotkeyModifiersMatchExactly);
        Scenarios.Run(BoneGizmoSwitch);
        Scenarios.Run(HotkeyConflictsFound);
        Scenarios.Run(RetiredGizmoKeysLeaveTheList);
        Scenarios.Run(PhotoKey);
        Scenarios.Run(PlaceInAFrame);
        Scenarios.Run(HairChainsFollowTheHair);
        Scenarios.Run(HairScalpQuadrants);
        Scenarios.Run(HairScalpSeparatesCrowds);
        Scenarios.Run(HairScalpBranchesAndUnknowns);
        Scenarios.Run(HairScalpFrameFollowsTheHead);
        Scenarios.Run(DotOffsetMovesDotAndGizmo);
        Scenarios.Run(DotOffsetDragSubtracts);
        Scenarios.Run(ModelTransformKeepsFirstOriginal);
        Scenarios.Run(ModelTransformUndoInOrder);
        Scenarios.Run(ModelTransformRefusesBadValues);
        Scenarios.Run(SlotPickerRules);
        Scenarios.Run(AttachedRootShows);
        Scenarios.Run(PhysicsBonesLeftOut);
        Scenarios.Run(HotkeyTakesExactModifiers);
        Scenarios.Run(HotkeysListenWithGameInFront);
        Scenarios.Run(TwinIkAims);
        Scenarios.Run(TwinIkSharedBonesFallBack);
        Scenarios.Run(TwinIkBendMirrors);
    }

    static void HotkeyTakesExactModifiers()
    {
        var none = Hotkeys.Modifiers(false, false, false);
        var ctrl = Hotkeys.Modifiers(true, false, false);
        var shift = Hotkeys.Modifiers(false, true, false);
        var ctrlShift = Hotkeys.Modifiers(true, true, false);
        Assertions.Check(!Hotkeys.Takes(Hotkeys.Z, new HashSet<int> { shift }, none), "a Z bound only with Shift leaves a plain Z to the game");
        Assertions.Check(Hotkeys.Takes(Hotkeys.Z, new HashSet<int> { shift }, shift) && !Hotkeys.Takes(Hotkeys.Z, new HashSet<int> { shift }, ctrlShift),
            "Shift+Z is taken, Ctrl+Shift+Z isn't");
        Assertions.Check(!Hotkeys.Takes(Hotkeys.Z, new HashSet<int> { none }, Hotkeys.Modifiers(false, false, true)), "Alt+Z isn't taken for a plain Z binding");
        Assertions.Check(Hotkeys.Takes(Hotkeys.Z, new HashSet<int> { ctrl, ctrlShift }, ctrl) && Hotkeys.Takes(Hotkeys.Z, new HashSet<int> { ctrl, ctrlShift }, ctrlShift),
            "two bindings on one key: each taken with its own modifiers");
        Assertions.Check(!Hotkeys.Takes(Hotkeys.Escape, new HashSet<int> { none }, none), "a plain Escape is never taken for a binding, so it still closes the window");
        Assertions.Check(Hotkeys.Takes(Hotkeys.Escape, new HashSet<int> { ctrl }, ctrl), "a Ctrl+Escape binding is taken");
        Assertions.Check(!Hotkeys.EscapeFires(Hotkeys.Defaults, false) && Hotkeys.EscapeFires(Hotkeys.Defaults, true), "Escape clears only a selection there is");
        var rebound = new Dictionary<HotkeyAction, HotkeyBinding>(Hotkeys.Defaults) { [HotkeyAction.ClearSelection] = new(Hotkeys.Escape, Ctrl: true) };
        Assertions.Check(!Hotkeys.EscapeFires(rebound, true), "Clear selection on Ctrl+Escape: a plain Escape runs nothing");
        rebound[HotkeyAction.Undo] = new(Hotkeys.Escape);
        Assertions.Check(Hotkeys.EscapeFires(rebound, false), "another action on a plain Escape fires with nothing selected");

        // Clear selection on a plain Q: asked about while bones were selected, its key goes back to the game once none is.
        var onQ = new Dictionary<HotkeyAction, HotkeyBinding>(Hotkeys.Defaults) { [HotkeyAction.ClearSelection] = new(0x51) };
        var asked = new HashSet<int> { none };
        Assertions.Check(Hotkeys.Unasked(onQ, true) == null && Hotkeys.Takes(0x51, asked, none), "with bones selected, Clear selection's plain Q is taken");
        if (Hotkeys.Unasked(onQ, false) is { } unasked)
            asked.Remove(Hotkeys.Modifiers(unasked.Ctrl, unasked.Shift, unasked.Alt));
        Assertions.Check(!Hotkeys.Takes(0x51, asked, none), "with nothing selected, Clear selection's plain Q is the game's again");
        var shared = new Dictionary<HotkeyAction, HotkeyBinding>(onQ) { [HotkeyAction.Undo] = new(0x51) };
        Assertions.Check(Hotkeys.Unasked(shared, false) == null, "a key an earlier action runs (Undo on Q) stays taken");
    }

    static void HotkeysListenWithGameInFront()
    {
        // Listening(windowFocused, wantText, gposing, gameInFront, wantKeyboard, gameTyping)
        Assertions.Check(Hotkeys.Listening(true, false, false, false, true, false), "the window in front listens, even with ImGui wanting the keyboard");
        Assertions.Check(Hotkeys.Listening(false, false, true, true, false, false), "the game in front in GPose, no ImGui keyboard: the window listens");
        Assertions.Check(!Hotkeys.Listening(false, false, false, true, false, false), "outside GPose the game keeps its keys");
        Assertions.Check(!Hotkeys.Listening(false, false, true, false, false, false), "another program in front: nothing");
        Assertions.Check(!Hotkeys.Listening(false, false, true, true, false, true), "typing into the game's chat: nothing");
        Assertions.Check(!Hotkeys.Listening(false, false, true, true, true, false), "another ImGui window wanting the keyboard: nothing");
        Assertions.Check(!Hotkeys.Listening(true, true, true, true, false, false) && !Hotkeys.Listening(false, true, true, true, false, false),
            "a field taking text: never");

        // BonesListening(windowFocused, actorPicked, ...): the Posing window in front listens whatever the main window has picked; the game in
        // front (the main window, a small window or the game itself focused) only while an actor is picked (R1b).
        Assertions.Check(Hotkeys.BonesListening(true, false, false, true, true, false, false), "the Posing window in front, a prop picked: the bone keys listen");
        Assertions.Check(Hotkeys.BonesListening(true, true, false, true, true, false, false), "the Posing window in front, an actor picked: they listen");
        Assertions.Check(Hotkeys.BonesListening(false, true, false, true, true, false, false), "the game in front, an actor picked: they listen");
        Assertions.Check(!Hotkeys.BonesListening(false, false, false, true, true, false, false), "the game in front, a prop picked: they don't");
        Assertions.Check(!Hotkeys.BonesListening(true, false, true, true, true, false, false), "the Posing window in front with a field taking text: they don't");
        Assertions.Check(!Hotkeys.BonesListening(false, true, false, true, true, true, false), "the game in front, an actor picked, another window wanting the keyboard: they don't");

        // Route(action, cameraHovered): over the camera's section the pose's undo keys run the camera's own; elsewhere everything runs as bound.
        Assertions.Check(Hotkeys.Route(HotkeyAction.Undo, true) == HotkeyAction.CameraUndo && Hotkeys.Route(HotkeyAction.Redo, true) == HotkeyAction.CameraRedo &&
                         Hotkeys.Route(HotkeyAction.RedoAlternate, true) == HotkeyAction.CameraRedo, "over the camera, undo and both redo keys act on the camera");
        Assertions.Check(Hotkeys.Route(HotkeyAction.Undo, false) == HotkeyAction.Undo && Hotkeys.Route(HotkeyAction.RedoAlternate, false) == HotkeyAction.RedoAlternate,
            "elsewhere, undo and redo stay the pose's");
        Assertions.Check(Hotkeys.Route(HotkeyAction.CycleMirrorMode, true) == HotkeyAction.CycleMirrorMode && Hotkeys.Route(HotkeyAction.CameraUndo, true) == HotkeyAction.CameraUndo,
            "other keys, and the camera's own, run as bound over the camera");

        // Route(action, cameraHovered, scene): with a light, a prop, the world or the effects picked, the scene's own; the camera's section first.
        Assertions.Check(Hotkeys.Route(HotkeyAction.Undo, false, true) == HotkeyAction.SceneUndo && Hotkeys.Route(HotkeyAction.Redo, false, true) == HotkeyAction.SceneRedo &&
                         Hotkeys.Route(HotkeyAction.RedoAlternate, false, true) == HotkeyAction.SceneRedo && Hotkeys.Route(HotkeyAction.Undo, true, true) == HotkeyAction.CameraUndo &&
                         Hotkeys.Route(HotkeyAction.CycleMirrorMode, false, true) == HotkeyAction.CycleMirrorMode, "with the scene picked, undo and both redo keys act on the scene");
        Assertions.Check(Enum.GetValues<ScenePick>().Where(pick => !ScenePicks.SceneUndo(pick)).Order().SequenceEqual(new[] { ScenePick.None, ScenePick.Camera, ScenePick.Actor }.Order()),
            "every pick but an actor and a camera undoes the scene");

        // Runs(action, posingFocused, mainFocused, actorPicked, wantText, gposing, gameInFront, wantKeyboard, gameTyping)
        Assertions.Check(Hotkeys.Runs(HotkeyAction.Undo, false, true, false, false, true, false, true, false), "the main window in front, the camera picked: undo runs");
        Assertions.Check(Hotkeys.Runs(HotkeyAction.Undo, false, false, false, false, true, true, false, false), "the game in front, the camera picked: undo runs");
        Assertions.Check(!Hotkeys.Runs(HotkeyAction.Undo, false, true, false, true, true, false, true, false), "a field taking text: undo doesn't run");
        Assertions.Check(!Hotkeys.Runs(HotkeyAction.CycleMirrorMode, false, true, false, false, true, false, true, false),
            "the main window in front, the camera picked: a bone key doesn't run");
        Assertions.Check(Hotkeys.Runs(HotkeyAction.CycleMirrorMode, false, false, true, false, true, true, false, false), "the game in front, an actor picked: a bone key runs");

        var table = new Dictionary<HotkeyAction, HotkeyBinding>(Hotkeys.Defaults) { [HotkeyAction.SelectParent] = new(Hotkeys.E) };
        Assertions.Check(Hotkeys.YieldsToCamera(table, Hotkeys.E, false, true, false), "with the game in front, a flying camera keeps its E");
        Assertions.Check(!Hotkeys.YieldsToCamera(table, Hotkeys.E, true, true, false), "with the window in front, the action on E runs too");
        Assertions.Check(!Hotkeys.YieldsToCamera(table, Hotkeys.E, false, false, false), "no camera flying: the action on E runs");
        Assertions.Check(!Hotkeys.YieldsToCamera(table, Hotkeys.Z, false, true, false) && !Hotkeys.YieldsToCamera(table, Hotkeys.CloseBracket, false, true, false),
            "keys the camera doesn't fly on run while it flies");
        Assertions.Check(Hotkeys.YieldsToCamera(table, Hotkeys.Escape, false, false, true) && !Hotkeys.YieldsToCamera(table, Hotkeys.Escape, false, false, false),
            "the Escape that left the free camera doesn't clear the selection too");
        Assertions.Check(!Hotkeys.YieldsToCamera(table, Hotkeys.Escape, true, false, true), "with the window in front, Escape is the window's");
    }

    static void TwinIkAims()
    {
        var (skeleton, pose, at) = IkScenarios.Setup();
        var (hand, twin) = (at("j_te_l"), at("j_te_r"));
        var move = new Vector3(.05f, .1f, .12f);
        Assertions.Check(PoseMirror.TwinAim(skeleton, pose, hand, twin, move, MirrorMode.Copy) == pose[twin].Position + move, "Copy: the twin aims at its place plus the same move");
        Assertions.Check(PoseFixture.Near(PoseMirror.TwinAim(skeleton, pose, hand, twin, move, MirrorMode.Mirror), pose[twin].Position + new Vector3(-.05f, .1f, .12f)),
            "Mirror: the move mirrored left for right");
        // The whole body turned 90 degrees about Y: its left is world -Z, so the mirror flips Z.
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        var turned = pose.Select(bone => bone with { Position = Vector3.Transform(bone.Position, turn), Rotation = Quaternion.Normalize(turn * bone.Rotation) }).ToArray();
        Assertions.Check(PoseFixture.Near(PoseMirror.TwinAim(skeleton, turned, hand, twin, move, MirrorMode.Mirror), turned[twin].Position + new Vector3(.05f, .1f, -.12f)),
            "a turned body mirrors across its own middle");
    }

    static void TwinIkSharedBonesFallBack()
    {
        var (skeleton, _, at) = IkScenarios.Setup();
        IkDrag Drag(string bone) => new(skeleton, at(bone), [at(bone)], [bone], new DragHolds(), true, false);
        bool Apart(string bone, string twin) => PoseMirror.TwinSolvesApart(at(bone), Drag(bone).Touches, at(twin), Drag(twin).Touches);
        Assertions.Check(Drag("j_te_l").Moves == IkMove.Reach && Drag("j_te_l").Touches.Length > 0, "a hand's drag names the bones it bends");
        Assertions.Check(Apart("j_te_l", "j_te_r"), "the two arms share no bone: the twin solves its own");
        Assertions.Check(Drag("j_sako_l").Moves != IkMove.None && !Apart("j_sako_l", "j_sako_r"), "both shoulders bend the back: bone by bone instead");
        Assertions.Check(Drag("j_ude_a_l").Moves != IkMove.None && !Apart("j_ude_a_l", "j_ude_a_r"), "both upper arms bend the upper back: bone by bone instead");
        Assertions.Check(Drag("j_asi_d_l").Moves == IkMove.Reach && Apart("j_asi_d_l", "j_asi_d_r"),
            $"the two legs share no bone: the twin solves its own ({string.Join(", ", Drag("j_asi_d_l").Touches.Select(b => skeleton.Bones[b].Name))})");
        Assertions.Check(!PoseMirror.TwinSolvesApart(1, [2, 3], 4, [5, 1]) && !PoseMirror.TwinSolvesApart(1, [2], 4, [3, 2]) && PoseMirror.TwinSolvesApart(1, [2], 4, [5]),
            "a bone either solve may change, or the other's end, is shared");
    }

    static void TwinIkBendMirrors()
    {
        var (skeleton, pose, at) = IkScenarios.Setup();
        var (hand, twin) = (at("j_te_l"), at("j_te_r"));
        var (elbow, twinElbow) = (at("j_ude_b_l"), at("j_ude_b_r"));
        var move = new Vector3(-.05f, .08f, .15f);
        const float bend = 40;
        MotionTransform[] Solve(MirrorMode mode, float twinBend, Vector3 move)
        {
            var primary = new IkDrag(skeleton, hand, [hand], ["j_te_l"], new DragHolds(), true, false);
            var other = new IkDrag(skeleton, twin, [twin], ["j_te_l"], new DragHolds(), true, false);
            var target = primary.Move(pose, move, bend);
            return other.MoveTo(target, PoseMirror.TwinAim(skeleton, pose, hand, twin, move, mode), twinBend);
        }
        Assertions.Check(PoseMirror.TwinBend(bend, MirrorMode.Mirror) == -bend && PoseMirror.TwinBend(bend, MirrorMode.Copy) == bend, "Mirror flips the Bend, Copy keeps it");
        var mirrored = Solve(MirrorMode.Mirror, PoseMirror.TwinBend(bend, MirrorMode.Mirror), move);
        Assertions.Check(PoseFixture.Near(mirrored[twin].Position, MotionMirror.Position(mirrored[hand].Position), 1e-3f), "the twin hand lands on the mirrored place");
        Assertions.Check(PoseFixture.Near(mirrored[twinElbow].Position, MotionMirror.Position(mirrored[elbow].Position), 1e-3f),
            $"with the Bend flipped the twin elbow is the mirror of the primary's (off by {Vector3.Distance(mirrored[twinElbow].Position, MotionMirror.Position(mirrored[elbow].Position)):F4})");
        var unflipped = Solve(MirrorMode.Mirror, bend, move);
        Assertions.Check(Vector3.Distance(unflipped[twinElbow].Position, MotionMirror.Position(unflipped[elbow].Position)) > .01f, "with the same Bend it wouldn't be");
        // Copy moves the right hand the same way: a move that keeps both hands within reach.
        var across = new Vector3(.03f, .08f, .15f);
        var copied = Solve(MirrorMode.Copy, PoseMirror.TwinBend(bend, MirrorMode.Copy), across);
        Assertions.Check(PoseFixture.Near(copied[twin].Position, pose[twin].Position + across, 1e-3f), "Copy: the twin hand moves by the same move");
    }

    static void HotkeyModifiersMatchExactly()
    {
        var table = new Dictionary<HotkeyAction, HotkeyBinding>(Hotkeys.Defaults);
        Assertions.Check(Hotkeys.Match(table, Hotkeys.Z, true, false, false) == HotkeyAction.Undo, "Ctrl+Z undoes");
        Assertions.Check(Hotkeys.Match(table, Hotkeys.Z, true, true, false) == HotkeyAction.Redo, "Ctrl+Shift+Z redoes, not undoes");
        Assertions.Check(Hotkeys.Match(table, Hotkeys.Y, true, false, false) == HotkeyAction.RedoAlternate, "Ctrl+Y redoes");
        Assertions.Check(Hotkeys.Match(table, Hotkeys.Z, false, false, false) == HotkeyAction.ToggleGizmoMode, "plain Z switches the bone gizmo");
        Assertions.Check(Hotkeys.Match(table, Hotkeys.Z, true, false, true) == null, "Ctrl+Alt+Z is no binding");
        Assertions.Check(Hotkeys.Match(table, Hotkeys.Escape, false, false, false) == HotkeyAction.ClearSelection, "Escape clears the selection");
        Assertions.Check(Hotkeys.Match(table, Hotkeys.Escape, true, false, false) == null, "Ctrl+Escape doesn't");
        Assertions.Check(!Hotkeys.Matches(HotkeyBinding.None, false, false, false), "an unbound action never matches");
        Assertions.Check(Hotkeys.Of(new Dictionary<HotkeyAction, HotkeyBinding>(), HotkeyAction.Undo) == Hotkeys.Defaults[HotkeyAction.Undo],
            "an action missing from the saved table takes its default");
        Assertions.Check(Hotkeys.Of(table, HotkeyAction.GizmoTranslate) == HotkeyBinding.None, "the old direct gizmo keys stay unbound");
        table[HotkeyAction.Undo] = HotkeyBinding.None;
        Assertions.Check(Hotkeys.Match(table, Hotkeys.Z, true, false, false) == null && !Hotkeys.Keys(table).Contains(-1),
            "an unbound action is no longer matched");
        Assertions.Check(Hotkeys.Keys(Hotkeys.Defaults).Length == Hotkeys.Keys(Hotkeys.Defaults).Distinct().Count() &&
                         Hotkeys.Keys(Hotkeys.Defaults).Contains(Hotkeys.Z), "every bound key is polled once");
        Assertions.Check(Hotkeys.Describe(new HotkeyBinding(Hotkeys.Z, true, true), key => ((char)key).ToString()) == "Ctrl+Shift+Z", "a binding reads Ctrl+Shift+Z");
    }

    static void BoneGizmoSwitch()
    {
        const HotkeyAction toggle = HotkeyAction.ToggleGizmoMode;
        // A dot click leaves World picked in the main window even though the bone gizmo is on screen.
        Assertions.Check(Hotkeys.Runs(toggle, false, true, false, false, true, true, false, false, boneGizmoShown: true) &&
                         Hotkeys.Runs(toggle, false, true, false, false, true, true, true, false, boneGizmoShown: true),
            "World picked with the main window focused: the visible bone gizmo takes its key with or without keyboard capture");
        Assertions.Check(Hotkeys.Runs(toggle, false, false, false, false, true, true, false, false, boneGizmoShown: true) &&
                         !Hotkeys.Runs(toggle, false, false, false, false, true, true, true, false, boneGizmoShown: true),
            "the visible gizmo listens in the game view but leaves another window's keyboard alone");
        Assertions.Check(!Hotkeys.Runs(toggle, false, true, false, true, true, true, true, false, boneGizmoShown: true) &&
                         !Hotkeys.Runs(toggle, false, true, false, false, true, true, false, true, boneGizmoShown: true),
            "typing in a field or game chat leaves the gizmo alone");
        Assertions.Check(!Hotkeys.Runs(toggle, false, true, false, false, true, true, false, false, boneGizmoShown: false) &&
                         !Hotkeys.Runs(HotkeyAction.ClearSelection, false, true, false, false, true, true, false, false, boneGizmoShown: true),
            "World keeps its keys when the bone gizmo is hidden and other bone actions stay inactive");
        var rotate = BoneOverlayModes.NextGizmo(GizmoOperation.Translate);
        Assertions.Check(rotate == GizmoOperation.Rotate && BoneOverlayModes.NextGizmo(rotate) == GizmoOperation.Translate,
            "the bone gizmo switches between Move and Rotate only");
        var index = Array.IndexOf(Hotkeys.Order, toggle);
        Assertions.Check(index >= 0 && Hotkeys.Order[index + 1] == HotkeyAction.ToggleAxes && Hotkeys.Pressing.Contains(toggle),
            "the mode switch is a posing shortcut beside the gizmo axes");
        var table = new Dictionary<HotkeyAction, HotkeyBinding>(Hotkeys.Defaults) { [toggle] = new(Hotkeys.Y, Shift: true) };
        Assertions.Check(Hotkeys.Match(table, Hotkeys.Z, false, false, false) == null && Hotkeys.Match(table, Hotkeys.Y, false, true, false) == toggle &&
                         Hotkeys.Match(table, Hotkeys.Y, false, false, false) == null, "rebinding the switch frees Z and takes only the new combination");
        table[toggle] = HotkeyBinding.None;
        Assertions.Check(Hotkeys.Match(table, Hotkeys.Y, false, true, false) == null && Hotkeys.Match(table, Hotkeys.Z, false, false, false) == null,
            "clearing the switch leaves both keys free");
    }

    static void PlaceInAFrame()
    {
        // A base actor at (10, 0, 5) facing +X (turned 90 degrees about Y): an offset 1 m along its Z lands 1 m along the world's X.
        var origin = new Vector3(10, 0, 5);
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        var world = PoseGizmo.FromFrame(origin, turn, new Vector3(0, 0, 1));
        Assertions.Check(Vector3.Distance(world, new Vector3(11, 0, 5)) < 1e-5f, "an offset along the base's axes lands turned with it");
        var back = PoseGizmo.ToFrame(origin, turn, world + new Vector3(0, 2, 0));
        Assertions.Check(Vector3.Distance(back, new Vector3(0, 2, 1)) < 1e-5f, "a dragged point comes back as the offset in the base's axes");
    }

    static void RetiredGizmoKeysLeaveTheList()
    {
        Assertions.Check(Hotkeys.Retired.All(action => !Hotkeys.Order.Contains(action) && !Hotkeys.Pressing.Contains(action)),
            "the retired direct gizmo keys are neither listed nor polled");
        var table = new Dictionary<HotkeyAction, HotkeyBinding>(Hotkeys.Defaults) { [HotkeyAction.GizmoRotate] = new(Hotkeys.Z, Ctrl: true, Alt: true) };
        Assertions.Check(Hotkeys.Match(table, Hotkeys.Z, true, false, true) == null && Hotkeys.Conflicts(table).Count == 0,
            "a saved binding on a retired key never fires");
        var gizmo = Array.IndexOf(Hotkeys.Order, HotkeyAction.ToggleAxes);
        Assertions.Check(gizmo >= 0 && Hotkeys.Order[gizmo + 1] == HotkeyAction.ToggleBallAxes && Hotkeys.Order.Count(a => a == HotkeyAction.ToggleBallAxes) == 1,
            "the ball's axes key is listed once, right after the gizmo's");
        var redo = Array.IndexOf(Hotkeys.Order, HotkeyAction.RedoAlternate);
        Assertions.Check(redo >= 0 && Hotkeys.Order[redo + 1] == HotkeyAction.SceneUndo && Hotkeys.Order[redo + 2] == HotkeyAction.SceneRedo,
            "the scene's undo keys are listed right after the pose's");
        Assertions.Check(Hotkeys.Order.Length == Enum.GetValues<HotkeyAction>().Length - Hotkeys.Retired.Length, "every other action is listed");
    }

    static void PhotoKey()
    {
        const HotkeyAction photo = HotkeyAction.TakePhoto;
        Assertions.Check(photo > HotkeyAction.SceneRedo,
            "the photo's action is after the ones saved tables already name");
        Assertions.Check(!Hotkeys.Defaults.ContainsKey(photo) && !Hotkeys.Of(new Dictionary<HotkeyAction, HotkeyBinding>(), photo).IsBound, "the photo's key is unbound by default");
        Assertions.Check(Hotkeys.Order.Count(action => action == photo) == 1 && Hotkeys.Order[Array.IndexOf(Hotkeys.Order, HotkeyAction.ToggleGuides) + 1] == photo && Hotkeys.Name(photo) == "Take a photo",
            "it is listed once, after the guides', and named");
        Assertions.Check(Hotkeys.IsPhoto(photo) && !Hotkeys.IsPhoto(HotkeyAction.ToggleGuides) && !Hotkeys.Pressing.Contains(photo) && !Hotkeys.Flight.Contains(photo) &&
                         !Hotkeys.Cutscene.Contains(photo) && !Hotkeys.IsGuides(photo), "it is read on the tick alone, not with the window's, the free camera's or the cutscene's keys");
        var table = new Dictionary<HotkeyAction, HotkeyBinding>(Hotkeys.Defaults) { [photo] = new(Hotkeys.Y) };
        Assertions.Check(Hotkeys.Match(table, Hotkeys.Y, false, false, false) == null && !Hotkeys.UsesPlainEscape(new Dictionary<HotkeyAction, HotkeyBinding>
            { [HotkeyAction.ClearSelection] = HotkeyBinding.None, [photo] = new(Hotkeys.Escape) }), "the window's own key handling never runs it");
        Assertions.Check(Hotkeys.Route(photo, true) == photo && Hotkeys.Route(photo, false, true) == photo, "over the camera or with the scene picked it stays the photo's");

        // PhotoListens(table, wantText, gposing, gameInFront, gameTyping, cutscenePlaying, flying)
        Assertions.Check(Hotkeys.PhotoListens(table, false, true, true, false, false, false), "in GPose with the game or any window in front it runs");
        Assertions.Check(!Hotkeys.PhotoListens(table, true, true, true, false, false, false) && !Hotkeys.PhotoListens(table, false, true, true, true, false, false),
            "a field or the game's chat taking text: it doesn't");
        Assertions.Check(!Hotkeys.PhotoListens(table, false, false, true, false, false, false), "outside GPose the key is the game's");
        Assertions.Check(!Hotkeys.PhotoListens(table, false, true, false, false, false, false), "another program in front: nothing");
        Assertions.Check(!Hotkeys.PhotoListens(table, false, true, true, false, true, false), "while a cutscene plays: nothing");
        Assertions.Check(Hotkeys.PhotoListens(table, false, true, true, false, false, true), "a key the free camera doesn't fly on runs while it flies");
        table[photo] = new(Hotkeys.W);
        Assertions.Check(!Hotkeys.PhotoListens(table, false, true, true, false, false, true) && Hotkeys.PhotoListens(table, false, true, true, false, false, false),
            "one it flies on stays the camera's while it flies");

        // As StillKeys reads it: the key down this tick, and whether it was on the tick before.
        table[photo] = new(Hotkeys.Y, Ctrl: true);
        var (taken, wasDown) = (0, false);
        foreach (var keys in new int[][] { [Hotkeys.Y, Hotkeys.ControlKey], [Hotkeys.Y, Hotkeys.ControlKey], [Hotkeys.Y], [Hotkeys.Y, Hotkeys.ControlKey] })
        {
            if (Hotkeys.Pressed(table[photo], wasDown, key => keys.Contains(key)))
                taken++;
            wasDown = keys.Contains(Hotkeys.Y);
        }
        Assertions.Check(taken == 1, "held, its modifier let go and pressed again, it takes one photo");
        table[photo] = new(Hotkeys.Z, Ctrl: true);
        Assertions.Check(Hotkeys.Conflicts(table).SequenceEqual([(HotkeyAction.Undo, photo)]), "on undo's key it is listed as shared");
    }

    static void HotkeyConflictsFound()
    {
        Assertions.Check(Hotkeys.Conflicts(Hotkeys.Defaults).Count == 0, "the defaults share no key");
        var table = new Dictionary<HotkeyAction, HotkeyBinding>(Hotkeys.Defaults) { [HotkeyAction.ToggleIk] = new(Hotkeys.Z, Ctrl: true) };
        var conflicts = Hotkeys.Conflicts(table);
        Assertions.Check(conflicts.Count == 1 && conflicts[0] == (HotkeyAction.Undo, HotkeyAction.ToggleIk), "Ctrl+Z on two actions is one conflict");
        Assertions.Check(Hotkeys.Match(table, Hotkeys.Z, true, false, false) == HotkeyAction.Undo, "the first action in order wins a shared key");
        table[HotkeyAction.ToggleIk] = new(Hotkeys.Z, Ctrl: true, Alt: true);
        Assertions.Check(Hotkeys.Conflicts(table).Count == 0, "other modifiers on the same key are no conflict");
        table[HotkeyAction.GizmoScale] = HotkeyBinding.None;
        table[HotkeyAction.GizmoRotate] = HotkeyBinding.None;
        Assertions.Check(Hotkeys.Conflicts(table).Count == 0, "two unbound actions don't conflict");
        Assertions.Check(Hotkeys.UsesPlainEscape(Hotkeys.Defaults), "the defaults put a plain Escape on an action");
    }

    static void DotOffsetMovesDotAndGizmo()
    {
        var offsets = new Dictionary<string, Vector3> { ["j_kubi"] = new(0, .1f, 0) };
        Assertions.Check(DotOffsets.For(offsets, true, "j_kubi") == new Vector3(0, .1f, 0) && DotOffsets.For(offsets, false, "j_kubi") == Vector3.Zero &&
                         DotOffsets.For(offsets, true, "j_kao") == Vector3.Zero, "an offset applies only with offsets on and to its own bone");
        // A bone turned 90 degrees about Z: its own Y points along -X in model space.
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
        var bone = new MotionTransform(new Vector3(1, 2, 3), turn, Vector3.One);
        var dot = DotOffsets.Dot(bone, new Vector3(0, .1f, 0));
        Assertions.Check(Vector3.Distance(dot, new Vector3(.9f, 2, 3)) < 1e-5f, "the dot moves along the bone's own axis");
        var gizmo = PoseGizmoBone(bone);
        var shift = DotOffsets.GizmoShift(gizmo, new Vector3(0, .1f, 0));
        var shown = DotOffsets.Shown(gizmo, shift);
        Assertions.Check(Vector3.Distance(shown.Translation, dot) < 1e-5f, "the gizmo's centre sits on the dot");
        Assertions.Check(DotOffsets.GizmoShift(gizmo, Vector3.Zero) == Vector3.Zero && DotOffsets.Shown(gizmo, Vector3.Zero) == gizmo, "no offset, no change");
    }

    static void DotOffsetDragSubtracts()
    {
        var bone = new MotionTransform(new Vector3(1, 2, 3), Quaternion.CreateFromAxisAngle(Vector3.UnitY, .7f), Vector3.One);
        var gizmo = PoseGizmoBone(bone);
        var shift = DotOffsets.GizmoShift(gizmo, new Vector3(.05f, .1f, 0));
        var shown = DotOffsets.Shown(gizmo, shift);
        // A move of the shown gizmo moves the bone by as much.
        var moved = shown;
        moved.Translation += new Vector3(0, 0, .2f);
        var back = DotOffsets.Unshown(moved, shift);
        Assertions.Check(Vector3.Distance(back.Translation, bone.Position + new Vector3(0, 0, .2f)) < 1e-5f, "a drag of the shown gizmo moves the bone by the drag");
        // ImGuizmo turns about the shown centre and leaves the translation: the bone turns in place.
        var turned = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitX, .5f) * bone.Rotation)) *
                     Matrix4x4.CreateTranslation(shown.Translation);
        var turnedBack = DotOffsets.Unshown(turned, shift);
        Assertions.Check(Vector3.Distance(turnedBack.Translation, bone.Position) < 1e-5f, "a turn of the shown gizmo doesn't move the bone");
        var change = PoseChange.Between(gizmo, turnedBack);
        Assertions.Check(!change.Moves && change.Turns, "the change sent is a turn, no move");
    }

    static void ModelTransformKeepsFirstOriginal()
    {
        var store = new ActorTransforms();
        var original = Place(0, 0, 0);
        Assertions.Check(store.Set(201, original, Place(1, 0, 0)), "the first set is taken");
        Assertions.Check(store.Set(201, Place(1, 0, 0), Place(2, 0, 0)), "the second set is taken");
        Assertions.Check(store.Get(201) is { } pose && pose.Original == original && pose.Value.Position == new Vector3(2, 0, 0),
            "the original is where the game had it before the first set");
        Assertions.Check(store.Reset(201) && store.Get(201) == null, "a reset takes the override away");
        var restores = store.TakeRestores();
        Assertions.Check(restores.Count == 1 && restores[0] == (201, original) && store.TakeRestores().Count == 0, "the original is queued to be written back, once");
        Assertions.Check(!store.Reset(201), "nothing to reset twice");
        store.Set(202, original, Place(1, 1, 1));
        store.Forget(202);
        Assertions.Check(store.Get(202) == null && store.TakeRestores().Count == 0, "an actor that went is forgotten, nothing written back");
        // A reset, then a set in the same frame: the original waiting to be written back stays the original.
        store.Set(203, original, Place(3, 0, 0));
        store.Reset(203);
        store.Set(203, Place(3, 0, 0), Place(4, 0, 0));
        Assertions.Check(store.Get(203)?.Original == original && store.TakeRestores().Count == 0, "a set after a reset keeps the true original");
        store.Set(204, original, Place(5, 0, 0));
        store.Reoriginate(204, Place(0, 0, 1));
        Assertions.Check(store.Get(204)?.Original.Position == new Vector3(0, 0, 1), "a redraw's new place becomes the original");
    }

    static void ModelTransformUndoInOrder()
    {
        var models = new ActorTransforms();
        var history = new PoseHistory(models);
        var store = new EditStore();
        var key = new BoneKey(201, SkeletonSlot.Body, 0, "j_kubi");

        // A bone edit, then a move of the actor, then another bone edit.
        var before = store.Snapshot;
        store.Set(key, new BoneOffset(new Vector3(.1f, 0, 0), Quaternion.Identity, Vector3.Zero));
        history.Push(201, before, store.Snapshot);
        var noModel = models.Get(201);
        models.Set(201, Place(0, 0, 0), Place(1, 0, 0));
        history.PushModel(201, noModel, models.Get(201));
        var moved = models.Get(201);
        models.Set(201, Place(0, 0, 0), Place(2, 0, 0));
        history.PushModel(201, moved, models.Get(201));
        before = store.Snapshot;
        store.Set(key, new BoneOffset(new Vector3(.2f, 0, 0), Quaternion.Identity, Vector3.Zero));
        history.Push(201, before, store.Snapshot);
        Assertions.Check(history.UndoCount(201) == 4, "bone edits and moves share one stack");

        history.Undo(201, store);
        Assertions.Check(store.Get(key).Position.X == .1f && models.Get(201)?.Value.Position.X == 2, "undo takes the last bone edit back, not the move");
        history.Undo(201, store);
        Assertions.Check(models.Get(201)?.Value.Position.X == 1 && store.Get(key).Position.X == .1f, "then the last move, the bones kept");
        history.Undo(201, store);
        Assertions.Check(models.Get(201) == null && models.TakeRestores() is [(201, var original)] && original.Position == Vector3.Zero,
            "then the first move: no override, the original written back");
        history.Redo(201, store);
        Assertions.Check(models.Get(201)?.Value.Position.X == 1 && models.Get(201)?.Original.Position == Vector3.Zero, "redo puts the move back with its original");
        var counts = (history.UndoCount(201), history.RedoCount(201));
        history.PushModel(201, models.Get(201), models.Get(201));
        Assertions.Check((history.UndoCount(201), history.RedoCount(201)) == counts && counts.Item2 == 2, "a model step that changes nothing isn't recorded");
    }

    static void ModelTransformRefusesBadValues()
    {
        var store = new ActorTransforms();
        Assertions.Check(!store.Set(201, Place(0, 0, 0), new ActorTransform(new Vector3(float.NaN, 0, 0), Quaternion.Identity, Vector3.One)), "a NaN place is refused");
        Assertions.Check(!store.Set(201, Place(0, 0, 0), new ActorTransform(Vector3.Zero, Quaternion.Identity, new Vector3(1, 0, 1))), "a zero scale is refused");
        Assertions.Check(!store.Set(201, Place(0, 0, 0), new ActorTransform(Vector3.Zero, default, Vector3.One)), "a zero rotation is refused");
        Assertions.Check(store.Count == 0, "nothing was stored");
        store.Set(201, Place(0, 0, 0), new ActorTransform(Vector3.Zero, new Quaternion(0, 0, 0, 2), Vector3.One));
        Assertions.Check(store.Get(201)?.Value.Rotation == Quaternion.Identity, "the rotation is normalised");
    }

    static void SlotPickerRules()
    {
        var present = new HashSet<SkeletonSlot> { SkeletonSlot.MainHand };
        bool Present(SkeletonSlot slot) => present.Contains(slot);
        Assertions.Check(SlotChoice.Offered(Present).SequenceEqual([SkeletonSlot.Body, SkeletonSlot.MainHand]), "the body and the slots with something in them");
        Assertions.Check(SlotChoice.Offered(_ => false).SequenceEqual([SkeletonSlot.Body]), "the body is always offered");
        Assertions.Check(SlotChoice.Keep(SkeletonSlot.MainHand, Present) == SkeletonSlot.MainHand, "a drawn weapon stays chosen");
        present.Clear();
        Assertions.Check(SlotChoice.Keep(SkeletonSlot.MainHand, Present) == SkeletonSlot.Body, "a weapon put away falls back to the body");
        Assertions.Check(SlotChoice.Keep(SkeletonSlot.Body, Present) == SkeletonSlot.Body, "the body stays");
        Assertions.Check(SlotChoice.Filtered(SkeletonSlot.Body) && !SlotChoice.Filtered(SkeletonSlot.MainHand), "the category filter decides the body's bones only");
        Assertions.Check(SlotChoice.Label(SkeletonSlot.OffHand) == "Off hand", "slots read as words");
    }

    static void AttachedRootShows()
    {
        var identity = new PartialIdentity(1, 1, 3);
        string[] names = ["n_root", "n_buki", "n_buki_a"];
        short[] parents = [-1, 0, 1];
        var body = PartialSkeleton.Build(0, identity, "body.sklb", names, parents, -1, -1);
        var weapon = PartialSkeleton.Build(0, identity, "weapon.sklb", names, parents, -1, -1, attached: true);
        var weaponPart = PartialSkeleton.Build(1, identity, "weapon.sklb", names, parents, -1, -1, attached: true);
        Assertions.Check(body.Bones[0].IsHidden && !weapon.Bones[0].IsHidden, "an attached skeleton's root shows, the body's doesn't");
        Assertions.Check(weaponPart.Bones[0].IsHidden, "only the attached skeleton's own root, not another partial's");
        var skeleton = new Skeleton();
        skeleton.Set(weapon);
        skeleton.Link();
        Assertions.Check(BoneTree.VisibleRoots(skeleton) is [{ Name: "n_root" }] && skeleton.FirstVisible("n_root") != null, "the weapon's root heads its list and can be picked");
    }

    static void HairChainsFollowTheHair()
    {
        // The body: root, hips, neck, head, and a fringe bone of the game's under the head. The hair partial (a hair skeleton file) hangs from the
        // head by its hidden root: the game's j_kami_a with a custom strand under it that forks, and a custom bone with no hair name at all.
        var body = PartialSkeleton.Build(0, new PartialIdentity(1, 0x100, 6), "chara/human/c1401/skeleton/base/b0001/skl_c1401b0001.sklb",
            ["n_root", "j_kosi", "j_kubi", "j_kao", "j_kami_f_l", "j_ude_a_l"], [-1, 0, 1, 2, 3, 2], -1, -1);
        var hair = PartialSkeleton.Build(2, new PartialIdentity(2, 0x200, 6), "chara/human/c1401/skeleton/hair/h0101/skl_c1401h0101.sklb",
            ["j_kao", "j_kami_a", "strand_1", "strand_2", "strand_2b", "bun"], [-1, 0, 1, 2, 2, 0], 3, 0);
        var skeleton = new Skeleton();
        skeleton.Set(body);
        skeleton.Set(hair);
        skeleton.Link();
        string Names(HairChain chain) => string.Join(">", chain.Bones.Select(bone => bone.Name));
        var chains = HairChains.Build(skeleton);
        Assertions.Check(chains.Any(chain => Names(chain) == "j_kami_f_l" && chain.From == null), "a body bone with a hair name is a chain");
        Assertions.Check(chains.Any(chain => chain.Bones[0].Name == "j_kami_a" && chain.Bones.Count == 3 && chain.From == null),
            "the hair partial's chain runs down its custom bones");
        Assertions.Check(chains.Any(chain => Names(chain) is "strand_2" or "strand_2b" && chain.From?.Name == "strand_1"), "a fork starts a chain from where it forks");
        Assertions.Check(chains.Any(chain => Names(chain) == "bun"), "a custom bone of the hair partial with no hair name is hair");
        Assertions.Check(!chains.Any(chain => chain.Bones.Any(bone => bone.Name is "j_kao" or "j_ude_a_l" or "j_kubi")), "the head, the hidden root and the body aren't");
        Assertions.Check(chains.Sum(chain => chain.Bones.Count) == 6, "each hair bone shows once");
        var hidden = HairChains.Build(skeleton, bone => bone.Name != "strand_1");
        Assertions.Check(hidden.Any(chain => Names(chain) == "j_kami_a>strand_2" || Names(chain) == "j_kami_a>strand_2b") &&
                         hidden.Any(chain => chain.From?.Name == "j_kami_a" && chain.Bones.Count == 1), "a left-out bone is skipped, its fork hangs from the last shown");

        // A modded hair skeleton: Penumbra's handle names the mod's file on disk, so a human's partial 2 is hair by its slot.
        var humanBody = PartialSkeleton.Build(0, new PartialIdentity(1, 0x100, 4), "chara/human/c1401/skeleton/base/b0001/skl_c1401b0001.sklb",
            ["n_root", "j_kosi", "j_kubi", "j_kao"], [-1, 0, 1, 2], -1, -1, human: true);
        var modded = PartialSkeleton.Build(2, new PartialIdentity(3, 0x300, 3), "|1_2_3|G:/Penumbra/Some Hair/files/skl_custom.sklb",
            ["j_kao", "tail_1", "tail_2"], [-1, 0, 1], 3, 0, human: true);
        var moddedSkeleton = new Skeleton();
        moddedSkeleton.Set(humanBody);
        moddedSkeleton.Set(modded);
        moddedSkeleton.Link();
        Assertions.Check(HairChains.Build(moddedSkeleton) is [{ From: null } only] && Names(only) == "tail_1>tail_2", "a human's partial 2 is hair whatever its file is called");
        var notHuman = PartialSkeleton.Build(2, new PartialIdentity(3, 0x300, 3), "|1_2_3|G:/Penumbra/Some Hair/files/skl_custom.sklb",
            ["j_kao", "tail_1", "tail_2"], [-1, 0, 1], 3, 0);
        Assertions.Check(!HairChains.HairPartial(notHuman), "a monster's partial 2 isn't hair by its slot");
    }

    private const float ScalpSep = 15.6f;
    private const float ScalpStep = 20f;
    private const float ScalpHead = 30f;

    /// <summary><paramref name="count"/> bones of a throwaway skeleton, to make hair chains of.</summary>
    private static Bone[] ScalpBones(int count)
    {
        var names = Enumerable.Range(0, count).Select(i => $"strand_{i}").ToArray();
        var parents = Enumerable.Range(0, count).Select(i => (short)(i - 1)).ToArray();
        return PartialSkeleton.Build(0, new PartialIdentity(1, 0x100, count), "hair.sklb", names, parents, -1, -1).Bones;
    }

    /// <summary>Whether any two dots of different chains are at least the separation apart, and each chain's dots a step apart.</summary>
    private static bool ScalpSpaced(List<HairChain> chains, HairScalpLayout layout)
    {
        for (var a = 0; a < chains.Count; a++)
        {
            for (var i = 1; i < chains[a].Bones.Count; i++)
                if (MathF.Abs(Vector2.Distance(layout.At[chains[a].Bones[i]], layout.At[chains[a].Bones[i - 1]]) - ScalpStep) > .01f)
                    return false;
            for (var b = a + 1; b < chains.Count; b++)
                foreach (var one in chains[a].Bones)
                    foreach (var other in chains[b].Bones)
                        if (Vector2.Distance(layout.At[one], layout.At[other]) < ScalpSep * .99f)
                            return false;
        }
        return true;
    }

    static void HairScalpQuadrants()
    {
        var bones = ScalpBones(8);
        List<HairChain> chains = [new(null, [bones[0], bones[1]]), new(null, [bones[2], bones[3]]), new(null, [bones[4], bones[5]]), new(null, [bones[6], bones[7]])];
        var layout = HairScalp.Place(chains, [0f, -MathF.PI / 2, MathF.PI / 2, MathF.PI], ScalpSep, ScalpStep, ScalpHead);
        bool Near(Vector2 at, float x, float y) => Vector2.Distance(at, new Vector2(x, y)) < .01f;
        var r = layout.HeadRadius;
        Assertions.Check(r == ScalpHead, "four spokes fit the smallest head");
        Assertions.Check(Near(layout.At[bones[0]], 0, -r) && Near(layout.At[bones[1]], 0, -r - ScalpStep), "a front chain runs up from the circle");
        Assertions.Check(Near(layout.At[bones[2]], -r, 0) && Near(layout.At[bones[3]], -r - ScalpStep, 0), "a chain on the actor's left runs left");
        Assertions.Check(Near(layout.At[bones[4]], r, 0) && Near(layout.At[bones[5]], r + ScalpStep, 0), "a chain on the actor's right runs right");
        Assertions.Check(Near(layout.At[bones[6]], 0, r) && Near(layout.At[bones[7]], 0, r + ScalpStep), "a back chain runs down");
        Assertions.Check(MathF.Abs(layout.Reach - (r + ScalpStep)) < .01f, "the reach is the farthest dot's radius");

        var single = HairScalp.Place([new(null, [bones[0]])], [2f], ScalpSep, ScalpStep, ScalpHead);
        Assertions.Check(single.HeadRadius == ScalpHead && Near(single.At[bones[0]], MathF.Sin(2) * ScalpHead, -MathF.Cos(2) * ScalpHead), "one chain sits where it hangs");
    }

    static void HairScalpSeparatesCrowds()
    {
        var bones = ScalpBones(6);
        List<HairChain> chains = [new(null, [bones[0], bones[1]]), new(null, [bones[2], bones[3]]), new(null, [bones[4], bones[5]])];
        var layout = HairScalp.Place(chains, [1f, 1f, 1f], ScalpSep, ScalpStep, ScalpHead);
        Assertions.Check(ScalpSpaced(chains, layout), "chains hanging at one angle are pushed apart");
        var angles = chains.Select(chain => MathF.Atan2(layout.At[chain.Bones[0]].X, -layout.At[chain.Bones[0]].Y)).ToArray();
        Assertions.Check(MathF.Abs(angles[1] - 1f) < .001f && angles[0] < 1f && angles[2] > 1f, "the crowd stays centred where it hung, in build order");

        // Forty chains crowded in front, one of them a branch: the head grows and every dot keeps its distance.
        var many = ScalpBones(120);
        var crowd = new List<HairChain>();
        for (var i = 0; i < 39; i++)
            crowd.Add(new HairChain(null, [many[i * 3], many[i * 3 + 1], many[i * 3 + 2]]));
        crowd.Add(new HairChain(many[1], [many[117], many[118]]));
        var wanted = Enumerable.Range(0, 40).Select(i => (float?)((i * 37 % 40) / 40f - .5f)).ToList();
        var big = HairScalp.Place(crowd, wanted, ScalpSep, ScalpStep, ScalpHead);
        Assertions.Check(big.HeadRadius > ScalpHead, "forty spokes grow the head");
        Assertions.Check(ScalpSpaced(crowd, big), "forty crowded spokes keep their dots apart");
        var same = HairScalp.Place(crowd, [.. Enumerable.Repeat((float?)0f, 40)], ScalpSep, ScalpStep, ScalpHead);
        Assertions.Check(ScalpSpaced(crowd, same), "forty spokes at one angle keep their dots apart");
        var across = HairScalp.Place(crowd, [.. Enumerable.Range(0, 40).Select(i => (float?)(i % 2 == 0 ? 3.1f : -3.1f))], ScalpSep, ScalpStep, ScalpHead);
        Assertions.Check(ScalpSpaced(crowd, across), "a crowd straddling the back keeps its dots apart");
        // Crowds pushed into each other across the cut: no room left at the cut, so the spokes spread evenly in their order.
        var full = HairScalp.Place(crowd, [.. Enumerable.Range(0, 40).Select(i => (float?)(i < 19 ? 0f : i < 21 ? 1.99f : -2.3f))], ScalpSep, ScalpStep, ScalpHead);
        var turned = MathF.Acos(Math.Clamp(Vector2.Dot(Vector2.Normalize(full.At[crowd[0].Bones[0]]), Vector2.Normalize(full.At[crowd[1].Bones[0]])), -1f, 1f));
        Assertions.Check(ScalpSpaced(crowd, full) && MathF.Abs(turned - 2 * MathF.PI / 40) < .001f, "crowds that can't share the circle spread evenly");

        var again = HairScalp.Place(crowd, wanted, ScalpSep, ScalpStep, ScalpHead);
        Assertions.Check(again.HeadRadius == big.HeadRadius && crowd.SelectMany(chain => chain.Bones).All(bone => again.At[bone] == big.At[bone]),
            "the same hair lays out the same");
    }

    static void HairScalpFrameFollowsTheHead()
    {
        // A head at the origin facing +Z, its left on +X (eyes, nose and left arm there), and hair at its front, left, right and back.
        var kao = new Vector3(0, 1.5f, 0);
        var eyeL = new Vector3(.03f, 1.55f, .08f);
        var eyeR = new Vector3(-.03f, 1.55f, .08f);
        var nose = new Vector3(0, 1.52f, .1f);
        var arm = new Vector3(.2f, 1.3f, 0);
        Vector3[] hair = [new(0, 1.6f, .1f), new(.1f, 1.6f, 0), new(-.1f, 1.6f, 0), new(0, 1.6f, -.1f)];
        float[] Angles(HairFrame frame, Vector3 centre, Vector3[] points) => [.. points.Select(point => HairScalp.Angle(point - centre, frame))];
        bool Same(float[] angles, float[] expected) => angles.Zip(expected).All(pair => MathF.Abs(MathF.IEEERemainder(pair.First - pair.Second, 2 * MathF.PI)) < 1e-4f);
        float[] quadrants = [0, -MathF.PI / 2, MathF.PI / 2, MathF.PI];
        Assertions.Check(Same(Angles(HairScalp.Frame(kao, eyeL, eyeR, nose, arm), kao, hair), quadrants), "a head facing +Z: front up, left left, right right, back down");

        foreach (var degrees in new[] { 45f, 135f, -100f })
        {
            var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, degrees * MathF.PI / 180);
            Vector3 Turned(Vector3 point) => Vector3.Transform(point, turn);
            var frame = HairScalp.Frame(Turned(kao), Turned(eyeL), Turned(eyeR), Turned(nose), arm);
            Assertions.Check(Same(Angles(frame, Turned(kao), [.. hair.Select(Turned)]), quadrants), $"a head turned {degrees} degrees keeps its hair where it was, unmirrored");
        }

        var body = HairScalp.Frame(kao, null, null, nose, arm);
        Assertions.Check(body == new HairFrame(Vector2.UnitX, Vector2.UnitY) && Same(Angles(body, kao, hair), quadrants), "without eyes, the body's frame: left toward the left arm, front +Z");
        var otherSide = HairScalp.Frame(kao, null, null, nose, -arm);
        Assertions.Check(otherSide == new HairFrame(-Vector2.UnitX, Vector2.UnitY), "a left arm on -X puts the left there, the front still +Z");
        var rolled = HairScalp.Frame(kao, new Vector3(0, 1.58f, .08f), new Vector3(0, 1.52f, .08f), nose, arm);
        Assertions.Check(rolled == body, "eyes one above the other (a rolled head) fall back to the body's frame");
        var noFront = HairScalp.Frame(kao, eyeL, eyeR, new Vector3(.05f, 1.5f, 0), arm);
        Assertions.Check(noFront == body, "a nose level with the eyes' line can't tell the front: the body's frame");
        Assertions.Check(HairScalp.Angle(new Vector3(0, -.2f, 0), body) == MathF.PI, "hair straight below the head goes at the back");
    }

    static void HairScalpBranchesAndUnknowns()
    {
        var bones = ScalpBones(7);
        var root = new HairChain(null, [bones[0], bones[1], bones[2]]);
        var branch = new HairChain(bones[1], [bones[3], bones[4]]);
        var orphan = new HairChain(bones[6], [bones[5]]);
        var layout = HairScalp.Place([root, branch, orphan], [0f, .3f, 2f], ScalpSep, ScalpStep, ScalpHead);
        var fork = layout.At[bones[1]].Length();
        Assertions.Check(MathF.Abs(layout.At[bones[3]].Length() - (fork + ScalpStep)) < .01f && MathF.Abs(layout.At[bones[4]].Length() - (fork + 2 * ScalpStep)) < .01f,
            "a branch starts one step beyond the dot it forks from");
        Assertions.Check(MathF.Abs(layout.At[bones[5]].Length() - layout.HeadRadius) < .01f, "a branch whose fork isn't shown starts on the circle");

        var unknown = HairScalp.Place([root, branch, orphan], [null, .3f, 2f], ScalpSep, ScalpStep, ScalpHead);
        float Angle(Bone bone) => MathF.Atan2(unknown.At[bone].X, -unknown.At[bone].Y);
        Assertions.Check(MathF.Abs(Angle(bones[0])) < .001f && MathF.Abs(Angle(bones[3]) - 2 * MathF.PI / 3) < .001f && MathF.Abs(Angle(bones[5]) + 2 * MathF.PI / 3) < .001f,
            "unknown angles spread every chain evenly from the front, in order");
        var none = HairScalp.Place([root, branch, orphan], [null, null, null], ScalpSep, ScalpStep, ScalpHead);
        Assertions.Check(none.At.Keys.All(bone => none.At[bone] == unknown.At[bone]), "no angles at all spread the same way");
    }

    static void PhysicsBonesLeftOut()
    {
        var physics = PoseMirror.PhysicsDriven(BoneCategories.Load());
        Assertions.Check(physics("j_kami_a") && physics("j_sk_f_a_l") && physics("j_mimi_l") && physics("iv_kyokin_phys_l") && physics("j_ex_met_va"),
            "hair, clothes, ears and _phys bones are the physics'");
        Assertions.Check(!physics("j_ude_a_l") && !physics("j_kosi") && !physics("n_sippo_a") && !physics("j_te_r"), "limbs, hips and tail aren't");
        Assertions.Check(!physics("n_hijisoubi_l") && !physics("n_hizasoubi_r") && !physics("n_kataarmor_l"), "the elbow, knee and shoulder armour nodes are animated: they mirror");
        Assertions.Check(physics("nf_skrt_j_sk_b_a_l") && physics("j_sk_b_a_l"), "a modded skeleton's prefixed skirt bone is the physics', as the game's is");
        Assertions.Check(!physics("nf_x_n_hijisoubi_l") && !physics("j_ude_a_l"), "a prefixed armour node and a limb aren't");
        Assertions.Check(physics("ya_shiri_phys"), "a _phys bone still is");
        Assertions.Check(physics("iv_funyachin_phy_a"), "a _phy_ bone is the physics' too");
    }

    private static ActorTransform Place(float x, float y, float z) => new(new Vector3(x, y, z), Quaternion.Identity, Vector3.One);

    private static Matrix4x4 PoseGizmoBone(MotionTransform bone) => Camera.PoseGizmo.Bone(bone.Position, bone.Rotation);
}
