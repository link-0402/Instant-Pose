using System.Numerics;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The look-at editor's state (<see cref="ActorGazes"/>) on a fake game: nothing published while no gaze aims, the camera, a spot and another
/// actor worked out to a spot each tick, the writer's choice per actor, an actor that went taking its gaze and the gazes at it, no carry-over to
/// the next actor at its slot, GPose's end, the refusals with a skeleton missing the bones, and the pure rules: the bones a gaze also turns
/// among the edits, where another actor is looked at, and the spot ahead of an actor. Then the solver the writer runs each frame
/// (<see cref="GazeRig"/>, <see cref="GazeEyes"/>) on IK's synthetic body, through a stand-in for the writer's order (gaze, then the edits):
/// a turn to the side, the limits, a spot behind and the side it keeps, the back's yaw only, an edit adding on top, an edit above that the aim
/// holds under, the same frame every frame with motion frozen, and the eyes aimed for the face as it takes the body's head, under the face's
/// edits too. And the gestures through a stand-in for the writer (the base pose copied before the gaze): an import while the gaze aims leaves
/// nothing of it after Clear, a gizmo turn of a gazed head stores the drag alone, and an IK hip drag stores nothing on the gaze's bones.
/// </summary>
internal static class GazeScenarios
{
    public static void Run()
    {
        Scenarios.Run(NoneSetPublishesNothing);
        Scenarios.Run(CameraMode);
        Scenarios.Run(PositionMode);
        Scenarios.Run(ActorMode);
        Scenarios.Run(TargetGoneThenCleared);
        Scenarios.Run(WriterChoice);
        Scenarios.Run(ForgetActor);
        Scenarios.Run(GPoseEnd);
        Scenarios.Run(BonesMissing);
        Scenarios.Run(Refusals);
        Scenarios.Run(SetAndClear);
        Scenarios.Run(LayeringOverlap);
        Scenarios.Run(AimPointRules);
        Scenarios.Run(AheadRule);
        Scenarios.Run(Describe);
        Scenarios.Run(RigProblems);
        Scenarios.Run(HeadTurnsToTheSide);
        Scenarios.Run(HeadLimits);
        Scenarios.Run(PreTurnedHeadStaysInRange);
        Scenarios.Run(SpotBehind);
        Scenarios.Run(BehindKeepsItsSide);
        Scenarios.Run(BodyYawOnly);
        Scenarios.Run(EditAddsOnTop);
        Scenarios.Run(EditAboveKeepsTheAim);
        Scenarios.Run(ClearLeavesTheEdits);
        Scenarios.Run(GizmoTurnOnGazedHead);
        Scenarios.Run(IkMoveUnderGazedBack);
        Scenarios.Run(WholeArmUnderGazedBack);
        Scenarios.Run(HeadDragUnderGaze);
        Scenarios.Run(PivotTurnUnderGaze);
        Scenarios.Run(StartDragUnderGaze);
        Scenarios.Run(SameFrameEachFrame);
        Scenarios.Run(EyesFollowTheFace);
        Scenarios.Run(EyesUnderFaceEdits);
        Scenarios.Run(SpaceRules);
    }

    private static readonly ActorId You = new(201, 0x1000);
    private static readonly ActorId Spawn = new(202, 0x2000);
    private static readonly ActorId Brio = new(240, 0x3000);

    /// <summary>A game with you at 201, a spawn at 202 and another tool's actor at 240, each with eyes to look at, and a camera.</summary>
    private sealed class FakeGame : IGazeGame
    {
        public readonly HashSet<ActorId> Actors = [You, Spawn, Brio];
        public readonly Dictionary<ActorId, Vector3> Eyes = new() { [You] = new(0, 1.6f, 0), [Spawn] = new(1, 1.5f, 2), [Brio] = new(-1, 1.7f, 3) };
        public readonly HashSet<ActorId> NotDrawn = [];
        public readonly HashSet<ActorId> NoNeck = [];
        public readonly HashSet<ActorId> NoEyes = [];
        public readonly List<IReadOnlyDictionary<nint, GazeAim>> Published = [];
        public bool InGPose { get; set; } = true;
        public Vector3? CameraPosition { get; set; } = new(0, 2, -5);
        public int CameraReads;

        public bool Tracked(ActorId actor) => Actors.Contains(actor);

        public string? Refusal(ActorId actor, GazeParts parts) =>
            NotDrawn.Contains(actor) ? "Not a valid character now."
            : NoNeck.Contains(actor) ? "Gaze can't turn this actor: its skeleton has no j_kubi."
            : (parts & GazeParts.Eyes) != 0 && NoEyes.Contains(actor) ? "Gaze can't turn this actor's eyes: its skeleton has no j_f_eye_l and j_f_eye_r."
            : null;

        Vector3? IGazeGame.CameraPosition
        {
            get
            {
                CameraReads++;
                return CameraPosition;
            }
        }

        public Vector3? AimPoint(ActorId actor) => Eyes.TryGetValue(actor, out var point) ? point : null;

        public void Publish(IReadOnlyDictionary<nint, GazeAim> aims) => Published.Add(aims);

        public IReadOnlyDictionary<nint, GazeAim>? Last => Published.Count > 0 ? Published[^1] : null;
    }

    private static (FakeGame Game, ActorGazes Gazes) Fixture()
    {
        var game = new FakeGame();
        return (game, new ActorGazes(game));
    }

    private static bool Near(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < 1e-4f;

    static void NoneSetPublishesNothing()
    {
        var (game, gazes) = Fixture();
        gazes.Step();
        Assertions.Check(game.Published.Count == 0 && gazes.Aims.Count == 0, "no gaze: nothing is published, the writer keeps its empty set");
        Assertions.Check(ActorGazes.For(gazes.Aims, true, You.Address, You.ObjectIndex) == null, "no gaze: the writer turns no actor");
        Assertions.Check(game.CameraReads == 0, "no gaze: the camera isn't even read");

        Assertions.Check(gazes.Set(You, new ActorGaze(GazeParts.None, GazeMode.Camera)) == null, "a gaze with no part is kept");
        Assertions.Check(gazes.Set(Spawn, new ActorGaze(GazeParts.Head, GazeMode.None)) == null, "a gaze with no mode is kept");
        gazes.Step();
        Assertions.Check(gazes.Count == 2 && gazes.Aims.Count == 0 && game.Published.Count == 0, "inactive gazes aim nothing: still nothing published");
        Assertions.Check(gazes.AimOf(You) == null && gazes.AimOf(Spawn) == null, "neither aims this frame");
    }

    static void CameraMode()
    {
        var (game, gazes) = Fixture();
        Assertions.Check(gazes.Set(You, new ActorGaze(GazeParts.Head | GazeParts.Eyes, GazeMode.Camera)) == null, "a camera gaze is set");
        Assertions.Check(gazes.Set(Spawn, new ActorGaze(GazeParts.All, GazeMode.Camera)) == null, "a second camera gaze is set");
        gazes.Step();
        Assertions.Check(game.CameraReads == 1, "the camera is read once a tick, however many gazes follow it");
        Assertions.Check(gazes.AimOf(You) is { } aim && Near(aim.Point, new Vector3(0, 2, -5)) && aim.Parts == (GazeParts.Head | GazeParts.Eyes),
            "the head and eyes aim at the camera");
        Assertions.Check(game.Last is { Count: 2 } && ReferenceEquals(game.Last, gazes.Aims), "both aims are published to the writer as one set");

        game.CameraPosition = new Vector3(3, 2, -4);
        gazes.Step();
        Assertions.Check(gazes.AimOf(You) is { } moved && Near(moved.Point, new Vector3(3, 2, -4)), "the camera moving moves the aim on the next tick");

        game.CameraPosition = null;
        gazes.Step();
        Assertions.Check(gazes.AimOf(You) == null && gazes.Aims.Count == 0, "no camera: nothing aimed, nothing turned");
        Assertions.Check(gazes.Get(You)?.Mode == GazeMode.Camera, "the gaze itself is kept for when the camera is back");
    }

    static void PositionMode()
    {
        var (game, gazes) = Fixture();
        var spot = new Vector3(4, 1, 4);
        Assertions.Check(gazes.Set(You, new ActorGaze(GazeParts.Eyes, GazeMode.Position, spot)) == null, "a spot gaze is set");
        gazes.Step();
        Assertions.Check(gazes.AimOf(You) is { } aim && Near(aim.Point, spot) && aim.Parts == GazeParts.Eyes, "the eyes aim at the spot");
        Assertions.Check(game.CameraReads == 0, "a spot needs no camera");
        Assertions.Check(gazes.Set(You, new ActorGaze(GazeParts.Eyes, GazeMode.Position, new Vector3(float.NaN, 0, 0))) != null, "a spot that isn't a number is refused");
        Assertions.Check(gazes.Get(You)?.Position == spot, "the refused change leaves the gaze as it was");
    }

    static void ActorMode()
    {
        var (_, gazes) = Fixture();
        Assertions.Check(gazes.Set(You, new ActorGaze(GazeParts.Head, GazeMode.Actor, Target: Spawn)) == null, "a gaze at the spawn is set");
        gazes.Step();
        Assertions.Check(gazes.AimOf(You) is { } aim && Near(aim.Point, new Vector3(1, 1.5f, 2)), "the head aims at the spawn's eyes");
        Assertions.Check(gazes.Set(Spawn, new ActorGaze(GazeParts.Head, GazeMode.Actor, Target: Brio)) == null, "a spawn may look at another tool's actor");
        Assertions.Check(gazes.Set(Brio, new ActorGaze(GazeParts.Eyes, GazeMode.Actor, Target: You)) == null, "another tool's actor may look at you");
        gazes.Step();
        Assertions.Check(gazes.Aims.Count == 3, "every tracked actor can have a gaze: yours, ours and others'");
    }

    static void TargetGoneThenCleared()
    {
        var (game, gazes) = Fixture();
        gazes.Set(You, new ActorGaze(GazeParts.Head, GazeMode.Actor, Target: Spawn));
        gazes.Set(Brio, new ActorGaze(GazeParts.Eyes, GazeMode.Position, new Vector3(9, 1, 9)));
        gazes.Step();
        Assertions.Check(gazes.AimOf(You) != null, "the gaze aims while the spawn is there");

        // The spawn goes: the tick before the tracker's removal reaches the gazes aims nothing at it.
        game.Actors.Remove(Spawn);
        gazes.Step();
        Assertions.Check(gazes.AimOf(You) == null && gazes.Aims.Count == 1, "a target no longer tracked is aimed at no longer");
        Assertions.Check(gazes.Get(You) != null, "until the tracker says it went, the gaze is kept");

        gazes.ForgetActor(Spawn.ObjectIndex);

        // A new actor at the spawn's slot, at a new address, with eyes to look at: no gaze carries over to it or at it.
        var reused = new ActorId(Spawn.ObjectIndex, 0x2800);
        game.Actors.Add(reused);
        game.Eyes[reused] = new Vector3(5, 1.5f, 5);
        gazes.Step();
        Assertions.Check(gazes.Get(You) == null && gazes.Count == 1, "the target gone: the gaze at it is cleared, the other gaze stays");
        Assertions.Check(gazes.Aims.Count == 1 && gazes.Aims.ContainsKey(Brio.Address) && !gazes.Aims.Values.Any(aim => Near(aim.Point, game.Eyes[reused])),
            "the tick after the slot is reused publishes no aim at the new actor");
        Assertions.Check(gazes.AimOf(reused) == null && !gazes.All.Any(kept => kept.Actor.ObjectIndex == Spawn.ObjectIndex),
            "the new actor at the slot has no gaze of its own");

        // The target can't be one that is gone.
        game.Actors.Remove(Spawn);
        Assertions.Check(gazes.Set(You, new ActorGaze(GazeParts.Head, GazeMode.Actor, Target: Spawn)) is { } why && why.Contains("The actor to look at is gone"),
            "a gaze at an actor that isn't tracked is refused");
    }

    static void WriterChoice()
    {
        var (_, gazes) = Fixture();
        gazes.Set(You, new ActorGaze(GazeParts.All, GazeMode.Camera));
        gazes.Step();
        var aims = gazes.Aims;
        Assertions.Check(ActorGazes.For(aims, true, You.Address, You.ObjectIndex) is { Parts: GazeParts.All }, "the writer turns your actor");
        Assertions.Check(ActorGazes.For(aims, false, You.Address, You.ObjectIndex) == null, "outside GPose the writer turns nothing");
        Assertions.Check(ActorGazes.For(aims, true, Spawn.Address, Spawn.ObjectIndex) == null, "an actor without a gaze is let alone");
        Assertions.Check(ActorGazes.For(aims, true, You.Address, 230) == null, "an actor at another index (the address handed out again) is let alone");
        Assertions.Check(ActorGazes.For(aims, true, 0, You.ObjectIndex) == null, "no actor, nothing done");
    }

    static void ForgetActor()
    {
        var (game, gazes) = Fixture();
        gazes.Set(You, new ActorGaze(GazeParts.Head, GazeMode.Camera));
        gazes.Set(Spawn, new ActorGaze(GazeParts.Eyes, GazeMode.Position, new Vector3(1, 1, 1)));
        gazes.Set(Brio, new ActorGaze(GazeParts.Head, GazeMode.Actor, Target: Spawn));
        gazes.Step();
        Assertions.Check(gazes.Aims.Count == 3, "three actors aim");

        var published = game.Published.Count;
        gazes.ForgetActor(Spawn.ObjectIndex);
        Assertions.Check(gazes.Get(Spawn) == null, "the actor that went loses its gaze");
        Assertions.Check(gazes.Get(Brio) == null, "a gaze at the actor that went goes too");
        Assertions.Check(gazes.Get(You) != null, "the other gazes stay");
        Assertions.Check(game.Published.Count == published + 1 && gazes.Aims.Count == 1 && gazes.AimOf(You) != null,
            "the writer gets the aims without them at once, before the next tick");

        gazes.ForgetActor(Spawn.ObjectIndex);
        Assertions.Check(game.Published.Count == published + 1, "forgetting an actor with nothing kept publishes nothing");
    }

    static void GPoseEnd()
    {
        var (game, gazes) = Fixture();
        gazes.Set(You, new ActorGaze(GazeParts.All, GazeMode.Camera));
        gazes.Step();
        game.InGPose = false;
        gazes.Step();
        Assertions.Check(gazes.Aims.Count == 0 && game.Last is { Count: 0 }, "outside GPose the tick publishes nothing to aim");

        // The session clears every gaze when GPose ends.
        gazes.Clear();
        Assertions.Check(gazes.Count == 0, "GPose's end clears every gaze");
        Assertions.Check(gazes.Set(You, new ActorGaze(GazeParts.All, GazeMode.Camera)) is { } why && why.Contains("GPose"), "outside GPose a gaze is refused");

        game.InGPose = true;
        gazes.Step();
        Assertions.Check(gazes.Aims.Count == 0 && gazes.Get(You) == null, "the next GPose starts with no gaze");
    }

    static void BonesMissing()
    {
        var (game, gazes) = Fixture();
        game.NoNeck.Add(Brio);
        Assertions.Check(gazes.Refusal(Brio) is { } why && why.Contains("j_kubi"), "an actor whose skeleton lacks the bones is refused, naming them");
        Assertions.Check(gazes.Set(Brio, new ActorGaze(GazeParts.Body, GazeMode.Camera)) != null && gazes.Count == 0, "the set is refused and nothing is kept");
        Assertions.Check(gazes.Set(Spawn, new ActorGaze(GazeParts.Head, GazeMode.Actor, Target: Brio)) == null, "but such an actor can be looked at");

        game.NoEyes.Add(You);
        Assertions.Check(gazes.Refusal(You) == null, "a body without eyes still takes a gaze: the section shows");
        Assertions.Check(gazes.Set(You, new ActorGaze(GazeParts.Head | GazeParts.Body, GazeMode.Camera)) == null, "its head and body may follow");
        Assertions.Check(gazes.Set(You, new ActorGaze(GazeParts.All, GazeMode.Camera)) is { } eyes && eyes.Contains("j_f_eye_l"),
            "ticking the eyes it lacks is refused, saying why");
        Assertions.Check(gazes.Get(You)?.Parts == (GazeParts.Head | GazeParts.Body), "the refused change leaves the gaze as it was");
    }

    static void Refusals()
    {
        var (game, gazes) = Fixture();
        game.NotDrawn.Add(Brio);
        Assertions.Check(gazes.Set(Brio, new ActorGaze(GazeParts.Head, GazeMode.Camera)) == "Not a valid character now.", "the game's refusal comes back as is");
        Assertions.Check(gazes.Set(Spawn, new ActorGaze(GazeParts.Head, GazeMode.Actor, Target: Brio)) == null, "but such an actor can be looked at");
        Assertions.Check(gazes.Set(new ActorId(250, 0x5000), new ActorGaze(GazeParts.Head, GazeMode.Camera)) is { } untracked && untracked.Contains("The actor is gone"),
            "an actor that isn't tracked is refused");
        Assertions.Check(gazes.Set(You, new ActorGaze(GazeParts.Head, GazeMode.Actor)) == "Pick the actor to look at.", "an actor gaze needs its actor");
        Assertions.Check(gazes.Set(You, new ActorGaze(GazeParts.Head, GazeMode.Actor, Target: You)) == "An actor can't look at itself.", "an actor can't look at itself");
        Assertions.Check(gazes.Set(You, new ActorGaze((GazeParts)8, GazeMode.Camera)) != null, "an unknown part is refused");
        Assertions.Check(gazes.Set(You, new ActorGaze(GazeParts.Head, (GazeMode)9)) != null, "an unknown mode is refused");
        Assertions.Check(gazes.Count == 1, "only the allowed gaze was kept");
    }

    static void SetAndClear()
    {
        var (game, gazes) = Fixture();
        var gaze = new ActorGaze(GazeParts.Head, GazeMode.Camera);
        gazes.Set(You, gaze);
        var version = gazes.Version;
        gazes.Set(You, gaze with { });
        Assertions.Check(gazes.Version == version, "setting the same gaze again changes nothing");
        Assertions.Check(gazes.Get(You with { Address = 0x9999 }) == null, "a gaze is the actor's at its address only");
        Assertions.Check(!gazes.Clear(You with { Address = 0x9999 }), "a clear at another address clears nothing");
        gazes.Step();
        var published = game.Published.Count;
        Assertions.Check(gazes.Clear(You) && gazes.Get(You) == null, "clear takes the gaze away");
        Assertions.Check(game.Published.Count == published + 1 && game.Last is { Count: 0 } && gazes.Aims.Count == 0,
            "the writer stops turning at once: an empty set");
        Assertions.Check(!gazes.Clear(You), "a second clear finds nothing");
    }

    static void LayeringOverlap()
    {
        var store = new EditStore();
        var turn = new BoneOffset(Vector3.Zero, Quaternion.CreateFromYawPitchRoll(.2f, 0, 0), Vector3.Zero);
        store.Set(new BoneKey(201, SkeletonSlot.Body, 0, "j_kao"), turn);
        store.Set(new BoneKey(201, SkeletonSlot.Body, 1, "j_f_eye_l"), turn);
        store.Set(new BoneKey(201, SkeletonSlot.Body, 0, "j_te_l"), turn);
        store.Set(new BoneKey(201, SkeletonSlot.MainHand, 0, "j_kubi"), turn);
        store.Set(new BoneKey(202, SkeletonSlot.Body, 0, "j_sebo_c"), turn);
        var edits = store.Snapshot;
        Assertions.Check(GazeRules.Overlap(GazeParts.Head, edits, 201) is ["j_kao"], "a head gaze meets the head edit");
        Assertions.Check(GazeRules.Overlap(GazeParts.All, edits, 201) is ["j_kao", "j_f_eye_l"], "all parts meet the head and eye edits, in the parts' order");
        Assertions.Check(GazeRules.Overlap(GazeParts.Body, edits, 201).Length == 0, "a body gaze meets nothing: the back isn't edited on 201");
        Assertions.Check(GazeRules.Overlap(GazeParts.Body, edits, 202) is ["j_sebo_c"], "another actor's back edit is its own");
        Assertions.Check(GazeRules.Overlap(GazeParts.None, edits, 201).Length == 0, "no part, no overlap");
        Assertions.Check(!GazeRules.Overlap(GazeParts.All, edits, 201).Contains("j_kubi"), "a weapon's bone of the same name isn't the body's");
    }

    static void AimPointRules()
    {
        var feet = new Vector3(5, 0, 5);
        Assertions.Check(Near(GazeRules.AimPoint(new Vector3(0, 1.6f, 0), new Vector3(.1f, 1.6f, 0), new Vector3(0, 1.5f, 0), feet), new Vector3(.05f, 1.6f, 0)),
            "between the eyes when both are read");
        Assertions.Check(Near(GazeRules.AimPoint(new Vector3(0, 1.6f, 0), null, new Vector3(0, 1.5f, 0), feet), new Vector3(0, 1.5f, 0)), "the head when an eye is missing");
        Assertions.Check(Near(GazeRules.AimPoint(null, null, null, feet), feet + new Vector3(0, GazeRules.EyeHeight, 0)), "eye height above the feet when neither is read");
    }

    static void AheadRule()
    {
        var eyes = new Vector3(1, 1.6f, 1);
        Assertions.Check(Near(GazeRules.Ahead(eyes, Quaternion.Identity), new Vector3(1, 1.6f, 2)), "a metre ahead along +Z, unturned");
        Assertions.Check(Near(GazeRules.Ahead(eyes, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2)), new Vector3(2, 1.6f, 1)), "turned a quarter, along +X");
        Assertions.Check(Near(GazeRules.Ahead(eyes, Quaternion.CreateFromAxisAngle(Vector3.UnitX, -.5f)), new Vector3(1, 1.6f, 2)), "level with the eyes when the facing tilts");
        Assertions.Check(Near(GazeRules.Ahead(eyes, Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2), 2), new Vector3(1, 1.6f, 3)),
            "straight up or down falls back to +Z");
    }

    static void Describe()
    {
        Assertions.Check(GazeRules.Describe(GazeParts.All) == "eyes, head and body", "all three");
        Assertions.Check(GazeRules.Describe(GazeParts.Head | GazeParts.Eyes) == "eyes and head", "two");
        Assertions.Check(GazeRules.Describe(GazeParts.Body) == "body", "one");
        Assertions.Check(GazeRules.Describe(GazeParts.None) == "nothing", "none");
    }

    // ---- The solver ----

    private const float Degree = MathF.PI / 180;

    /// <summary>IK's synthetic body (x left, y up, z forward, each bone's X along it) with its gaze rig, and the head at rest.</summary>
    private static (SkeletonDescription Skeleton, MotionTransform[] Pose, Func<string, int> At, GazeRig Rig) Body()
    {
        var (skeleton, pose, at) = IkScenarios.Setup();
        var rig = GazeRig.Build(skeleton, out var problem);
        Assertions.Check(rig != null && problem == null, "the synthetic body has a gaze rig");
        return (skeleton, pose, at, rig!);
    }

    /// <summary>
    /// One writer frame on a pose the game gave: the gaze's turns set as model rotations carried to the children (Havok's propagate), then the
    /// edits played as the writer plays them, the move then the turn on the right, parents first. No aim: the edits alone.
    /// </summary>
    private static MotionTransform[] Frame(SkeletonDescription skeleton, MotionTransform[] pose, Func<string, int> at, GazeRig rig, Vector3? aim, GazeParts parts,
        (string Bone, BoneOffset Offset)[] edits, out GazeTurns turns, out int written)
    {
        var sides = default(GazeSides);
        return Frame(skeleton, pose, at, rig, aim, parts, edits, ref sides, out turns, out written);
    }

    /// <summary><see cref="Frame(SkeletonDescription, MotionTransform[], Func{string, int}, GazeRig, Vector3?, GazeParts, (string, BoneOffset)[], out GazeTurns, out int)"/> with the actor's side memory, kept from frame to frame.</summary>
    private static MotionTransform[] Frame(SkeletonDescription skeleton, MotionTransform[] pose, Func<string, int> at, GazeRig rig, Vector3? aim, GazeParts parts,
        (string Bone, BoneOffset Offset)[] edits, ref GazeSides sides, out GazeTurns turns, out int written)
    {
        var model = pose.ToArray();
        var local = MotionMath.LocalSpace(skeleton, model);
        turns = default;
        written = 0;
        if (aim is { } spot)
        {
            var live = rig.Bones.Select(bone => model[bone]).ToArray();
            var chain = edits.Select(edit => (At: rig.At(at(edit.Bone)), edit.Offset)).Where(edit => edit.At >= 0).OrderBy(edit => edit.At).ToArray();
            var writes = new (int Bone, Quaternion Rotation)[3];
            turns = rig.Solve(live, chain, spot, parts, ref sides, writes, out written);
            for (var w = 0; w < written; w++)
                PinSolver.HoldTurn(skeleton, local, model, writes[w].Bone, writes[w].Rotation);
        }
        foreach (var (bone, offset) in edits.OrderBy(edit => at(edit.Bone)))
        {
            var b = at(bone);
            if (offset.Position != Vector3.Zero)
            {
                var parent = skeleton.Bones[b].Parent;
                var moved = model[b] with { Position = model[b].Position + offset.Position };
                local[b] = local[b] with { Position = parent < 0 ? moved.Position : MotionMath.Relative(model[parent], moved).Position };
                PinSolver.Refresh(skeleton, local, model, b);
            }
            if (offset.Rotation != Quaternion.Identity)
                PinSolver.HoldTurn(skeleton, local, model, b, offset.ApplyRotation(model[b].Rotation));
        }
        return model;
    }

    private static MotionTransform[] Frame(SkeletonDescription skeleton, MotionTransform[] pose, Func<string, int> at, GazeRig rig, Vector3? aim, GazeParts parts,
        params (string Bone, BoneOffset Offset)[] edits) => Frame(skeleton, pose, at, rig, aim, parts, edits, out _, out _);

    /// <summary>IK's synthetic body as a partial, with its gaze rig, the edit store, the captures and the gestures on them.</summary>
    private sealed class Writer
    {
        public readonly PartialSkeleton Partial = IkScenarios.Partial(out _);
        public readonly PoseCaptures Captures = new();
        public readonly EditStore Store = new();
        public readonly PoseGestures Gestures;
        public readonly GazeRig Rig;
        public readonly MotionTransform[] Game;
        public GazeSides Sides;

        public Writer()
        {
            Gestures = new PoseGestures(Store, new PoseHistory(), Captures);
            Rig = GazeRig.Build(Partial.Description, out _)!;
            Game = Partial.Description!.RestModel();
        }

        public int At(string bone) => Partial.IndexOf(bone);

        public BoneKey Bone(string name) => new(PoseFixture.Key.ObjectIndex, PoseFixture.Key.Slot, PoseFixture.Key.Partial, name);

        /// <summary>
        /// One frame as <c>PoseWriter</c> runs it for the body: the base pose copied, then the gaze's turn written (its chain edits played first)
        /// and the turned base copied, then the stored edits written on it and the final pose copied. No aim: no gaze.
        /// </summary>
        public PoseCapture Frame(GazeAim? aim)
        {
            Captures.Frame++;
            var capture = Captures.For(PoseFixture.Key, Partial);
            Game.CopyTo(capture.Base, 0);
            var stored = PoseFixture.Stored(Store, PoseFixture.Key, Partial);
            var written = Game;
            capture.GazeTurned = false;
            if (aim is { } gaze)
            {
                var skeleton = Partial.Description!;
                var model = Game.ToArray();
                var local = MotionMath.LocalSpace(skeleton, model);
                var chain = Enumerable.Range(0, stored.Length).Where(b => Rig.At(b) >= 0 && !stored[b].IsIdentity).Select(b => (Rig.At(b), stored[b])).ToArray();
                var writes = new (int Bone, Quaternion Rotation)[3];
                Rig.Solve(Rig.Bones.Select(bone => model[bone]).ToArray(), chain, gaze.Point, gaze.Parts, ref Sides, writes, out var count);
                for (var w = 0; w < count; w++)
                    PinSolver.HoldTurn(skeleton, local, model, writes[w].Bone, writes[w].Rotation);
                if (count > 0)
                {
                    model.CopyTo(capture.GazeBase, 0);
                    capture.GazeTurned = true;
                    written = model;
                }
            }
            OffsetConverter.Apply(Partial, written, stored).CopyTo(capture.Final, 0);
            capture.Frame = Captures.Frame;
            return capture;
        }

        public GazeAim Aim(float yaw, float pitch, GazeParts parts) => new(You.ObjectIndex, parts, Spot(Game, At, yaw, pitch));
    }

    private static Vector3 Facing(MotionTransform[] model, Func<string, int> at, GazeRig rig) =>
        Vector3.Normalize(Vector3.Transform(rig.HeadForward, model[at("j_kao")].Rotation));

    private static float Degrees(Vector3 a, Vector3 b) => GazeRig.Angle(a, b) / Degree;

    /// <summary>A spot <paramref name="metres"/> from the head, <paramref name="yaw"/> degrees toward +X from +Z and <paramref name="pitch"/> up.</summary>
    private static Vector3 Spot(MotionTransform[] pose, Func<string, int> at, float yaw, float pitch = 0, float metres = 2) =>
        pose[at("j_kao")].Position + metres * new Vector3(MathF.Sin(yaw * Degree) * MathF.Cos(pitch * Degree), MathF.Sin(pitch * Degree),
            MathF.Cos(yaw * Degree) * MathF.Cos(pitch * Degree));

    /// <summary>The turn from one rotation to another, in degrees.</summary>
    private static float Turned(Quaternion from, Quaternion to)
    {
        var delta = Quaternion.Normalize(Quaternion.Inverse(Quaternion.Normalize(from)) * Quaternion.Normalize(to));
        return 2 * MathF.Acos(Math.Clamp(MathF.Abs(delta.W), 0, 1)) / Degree;
    }

    private static bool Same(MotionTransform[] a, MotionTransform[] b) => a.Length == b.Length && a.Zip(b).All(pair => pair.First == pair.Second);

    static void RigProblems()
    {
        Assertions.Check(GazeRig.Problem(null) is { } none && none.Contains("skeleton couldn't be read"), "no reference pose: refused, saying so");
        var (skeleton, _, _, rig) = Body();
        Assertions.Check(GazeRig.Problem(skeleton) == null, "the body has the back, neck and head");
        Assertions.Check(rig.Chain.Bones.Select(bone => bone.Name).ToArray() is ["n_root", "n_hara", "j_sebo_a", "j_sebo_b", "j_sebo_c", "j_kubi", "j_kao"],
            "the rig's chain runs from the root to the head");
        Assertions.Check(Vector3.Distance(Vector3.Transform(rig.HeadForward, skeleton.RestModel()[rig.Bones[rig.HeadAt]].Rotation), Vector3.UnitZ) < 1e-4f,
            "the head's forward is the character's forward at rest");
        var noNeck = skeleton with { Bones = [.. skeleton.Bones.Select(bone => bone.Name == "j_kubi" ? bone with { Name = "j_kubi_x" } : bone)] };
        Assertions.Check(GazeRig.Problem(noNeck) is { } why && why.Contains("j_kubi") && GazeRig.Build(noNeck, out _) == null,
            "a skeleton without the neck is refused, naming it, and builds no rig");
        Assertions.Check(GazeEyes.Problem(skeleton) is { } eyes && eyes.Contains("no eye bones"), "a skeleton without eyes can't turn them, saying why");
    }

    static void HeadTurnsToTheSide()
    {
        var (skeleton, pose, at, rig) = Body();
        var spot = Spot(pose, at, 45);
        var final = Frame(skeleton, pose, at, rig, spot, GazeParts.Head, [], out var turns, out var written);
        var toward = spot - final[at("j_kao")].Position;
        Assertions.Check(Degrees(Facing(final, at, rig), toward) < .5f, $"the head faces a spot 45° to the side (off by {Degrees(Facing(final, at, rig), toward):F2}°)");
        Assertions.Check(written == 2 && turns.Head is > 44 and < 46 && turns.Body == null, $"the neck and head turn, {turns.Head:F1}°; the back isn't asked");
        var neck = Turned(pose[at("j_kubi")].Rotation, final[at("j_kubi")].Rotation);
        Assertions.Check(neck > 10 && neck < 16, $"the neck takes its share as MotionLook splits it, a quarter of the head's and neck's ({neck:F1}°)");
        Assertions.Check(final[at("j_sebo_c")] == pose[at("j_sebo_c")] && final[at("j_te_l")] == pose[at("j_te_l")], "the back and the arms stay as they were");
        Assertions.Check(Vector3.Distance(final[at("j_kao")].Position, pose[at("j_kao")].Position) < .02f, "the head stays on the neck");
    }

    static void HeadLimits()
    {
        var (skeleton, pose, at, rig) = Body();
        var side = Frame(skeleton, pose, at, rig, Spot(pose, at, 90), GazeParts.Head);
        var sideYaw = Degrees(Facing(side, at, rig), Vector3.UnitZ);
        Assertions.Check(sideYaw < GazeRig.HeadYawLimit && sideYaw > 60, $"a spot 90° to the side turns the head eased short of {GazeRig.HeadYawLimit}° ({sideYaw:F1}°)");
        var up = Frame(skeleton, pose, at, rig, Spot(pose, at, 0, 85), GazeParts.Head);
        var upPitch = Degrees(Facing(up, at, rig), Vector3.UnitZ);
        Assertions.Check(upPitch < GazeRig.HeadUpLimit && upPitch > 30 && Facing(up, at, rig).Y > 0, $"a spot overhead tips the head up short of {GazeRig.HeadUpLimit}° ({upPitch:F1}°)");
        var down = Frame(skeleton, pose, at, rig, Spot(pose, at, 0, -85), GazeParts.Head);
        var downPitch = Degrees(Facing(down, at, rig), Vector3.UnitZ);
        Assertions.Check(downPitch < GazeRig.HeadDownLimit && downPitch > 40 && Facing(down, at, rig).Y < 0,
            $"a spot at the feet tips it down short of {GazeRig.HeadDownLimit}° ({downPitch:F1}°)");
        // A near spot: the head moves on its neck as it turns, and the limits still hold.
        var nearDown = Degrees(Facing(Frame(skeleton, pose, at, rig, Spot(pose, at, 0, -85, .3f), GazeParts.Head), at, rig), Vector3.UnitZ);
        var nearSide = Degrees(Facing(Frame(skeleton, pose, at, rig, Spot(pose, at, 90, 0, .3f), GazeParts.Head), at, rig), Vector3.UnitZ);
        Assertions.Check(nearDown < GazeRig.HeadDownLimit && nearSide < GazeRig.HeadYawLimit,
            $"a spot 30 cm away stays within the limits too ({nearDown:F1}° down, {nearSide:F1}° sideways)");
        Assertions.Check(Frame(skeleton, pose, at, rig, Spot(pose, at, 30), GazeParts.Head) is var within && Degrees(Facing(within, at, rig), Spot(pose, at, 30) - within[at("j_kao")].Position) < .5f,
            "a spot well within the range is reached");
    }

    static void PreTurnedHeadStaysInRange()
    {
        var (skeleton, rest, at, rig) = Body();
        // The game's pose has the head already turned 60° to the side (an emote, or the game's own look-at with motion running).
        var pose = rest.ToArray();
        var local = MotionMath.LocalSpace(skeleton, pose);
        var neck = at("j_kubi");
        PinSolver.HoldTurn(skeleton, local, pose, neck, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 60 * Degree) * pose[neck].Rotation);
        Assertions.Check(Degrees(Facing(pose, at, rig), Vector3.UnitZ) is > 59 and < 61, "the game's pose has the head turned 60°");
        var final = Frame(skeleton, pose, at, rig, Spot(rest, at, 110), GazeParts.Head);
        var yaw = Degrees(Facing(final, at, rig), Vector3.UnitZ);
        Assertions.Check(yaw <= GazeRig.HeadYawLimit + .5f, $"a spot 110° round turns the head no further than {GazeRig.HeadYawLimit}° from the body, wherever the game had it ({yaw:F1}°)");
        var back = Frame(skeleton, pose, at, rig, Spot(rest, at, -30), GazeParts.Head);
        var toward = Spot(rest, at, -30) - back[at("j_kao")].Position;
        Assertions.Check(Degrees(Facing(back, at, rig), toward) < 1, "from the turned head, a spot 30° to the other side is reached");
    }

    static void SpotBehind()
    {
        var (skeleton, pose, at, rig) = Body();
        var behind = Spot(pose, at, 180);
        var final = Frame(skeleton, pose, at, rig, behind, GazeParts.Head | GazeParts.Body, [], out var turns, out _);
        var yaw = Degrees(Facing(final, at, rig), Vector3.UnitZ);
        var back = Turned(pose[at("j_sebo_c")].Rotation, final[at("j_sebo_c")].Rotation);
        Assertions.Check(final.All(bone => GazeRig.Finite(bone.Position) && float.IsFinite(bone.Rotation.W)), "a spot straight behind gives a whole pose");
        Assertions.Check(yaw <= GazeRig.HeadYawLimit + GazeRig.BackLimit * GazeRig.BackGain + .5f && yaw > 45,
            $"the head turns to one side as far as the back and the neck allow, never round ({yaw:F1}°)");
        Assertions.Check(back <= GazeRig.BackLimit * GazeRig.BackGain + .1f && turns.Body is { } body && MathF.Abs(MathF.Abs(body) - back) < .1f,
            $"the back turns no more than the game's limit times its gain ({back:F1}°)");
    }

    /// <summary>The head's yaw toward +X, signed, in degrees.</summary>
    private static float Yaw(MotionTransform[] model, Func<string, int> at, GazeRig rig) =>
        MathF.Atan2(Facing(model, at, rig).X, Facing(model, at, rig).Z) / Degree;

    static void BehindKeepsItsSide()
    {
        var (skeleton, pose, at, rig) = Body();
        var parts = GazeParts.Head | GazeParts.Body;
        var sides = default(GazeSides);
        // The idle sway carries a spot behind across the line, a few degrees each way: the head and back stay on the side they took.
        var first = Frame(skeleton, pose, at, rig, Spot(pose, at, 175), parts, [], ref sides, out var firstTurns, out _);
        var side = MathF.Sign(Yaw(first, at, rig));
        Assertions.Check(side > 0 && sides.Head > 0 && sides.Back > 0, "a spot 5° short of behind on the left turns the head and back to the left, and that side is kept");
        foreach (var yaw in new[] { 185f, 178f, 186f, 182f })
        {
            var swayed = Frame(skeleton, pose, at, rig, Spot(pose, at, yaw), parts, [], ref sides, out var turns, out _);
            Assertions.Check(MathF.Sign(Yaw(swayed, at, rig)) == side && MathF.Sign(turns.Body ?? 0) == MathF.Sign(firstTurns.Body ?? 0),
                $"the spot at {yaw}°, across the line: the head and back stay on their side ({Yaw(swayed, at, rig):F1}°, back {turns.Body:F1}°)");
            Assertions.Check(Yaw(swayed, at, rig) <= GazeRig.HeadYawLimit + GazeRig.BackLimit * GazeRig.BackGain + .5f && (turns.Body ?? 0) <= GazeRig.BackLimit * GazeRig.BackGain,
                "going the long way round still eases into the limits");
        }
        // The head alone (no back turn to carry it off the line): its own memory holds it.
        var headSides = default(GazeSides);
        var headFirst = Frame(skeleton, pose, at, rig, Spot(pose, at, 175), GazeParts.Head, [], ref headSides, out _, out _);
        var headSide = MathF.Sign(Yaw(headFirst, at, rig));
        Assertions.Check(headSide > 0 && headSides.Head > 0 && headSides.Back == 0, "the head alone, a spot 5° short of behind: it turns left and keeps that side");
        foreach (var yaw in new[] { 185f, 178f, 186f })
        {
            var swayed = Frame(skeleton, pose, at, rig, Spot(pose, at, yaw), GazeParts.Head, [], ref headSides, out _, out _);
            Assertions.Check(MathF.Sign(Yaw(swayed, at, rig)) == headSide && Yaw(swayed, at, rig) <= GazeRig.HeadYawLimit + .5f,
                $"the head alone, the spot at {yaw}°: it stays on its side, within its limit ({Yaw(swayed, at, rig):F1}°)");
        }
        // Past the margin, the spot is plainly on the other side: they go over, and keep that side.
        var over = Frame(skeleton, pose, at, rig, Spot(pose, at, 180 + GazeRig.BehindMargin + 5), parts, [], ref sides, out _, out _);
        Assertions.Check(MathF.Sign(Yaw(over, at, rig)) == -side && sides.Head < 0, $"a spot {GazeRig.BehindMargin + 5}° past behind turns them over ({Yaw(over, at, rig):F1}°)");
        var back = Frame(skeleton, pose, at, rig, Spot(pose, at, 178), parts, [], ref sides, out _, out _);
        Assertions.Check(MathF.Sign(Yaw(back, at, rig)) == -side, "then a spot just short of behind on the first side keeps them on the new one");
        // A new gaze (Clear, or the actor gone) starts with no side kept.
        var fresh = default(GazeSides);
        var anew = Frame(skeleton, pose, at, rig, Spot(pose, at, 178), parts, [], ref fresh, out _, out _);
        var other = default(GazeSides);
        var otherWay = Frame(skeleton, pose, at, rig, Spot(pose, at, 182), parts, [], ref other, out _, out _);
        Assertions.Check(MathF.Sign(Yaw(anew, at, rig)) == side && fresh.Head == side && MathF.Sign(Yaw(otherWay, at, rig)) == -side && other.Head == -side,
            "a new gaze (after Clear, or the actor gone) takes the side the spot is on");
        var none = 0;
        Assertions.Check(GazeRig.Held(MathF.PI, ref none, -1) is var held && MathF.Abs(MathF.Abs(held) - MathF.PI) < 1e-5f && none == -1,
            "exactly behind with no side kept takes the side it is handed (the one the head faces)");
    }

    static void BodyYawOnly()
    {
        var (skeleton, pose, at, rig) = Body();
        var spot = Spot(pose, at, 40);
        var final = Frame(skeleton, pose, at, rig, spot, GazeParts.Body, [], out var turns, out var written);
        var c = at("j_sebo_c");
        var delta = Quaternion.Normalize(final[c].Rotation * Quaternion.Inverse(pose[c].Rotation));
        var axis = Vector3.Normalize(new Vector3(delta.X, delta.Y, delta.Z));
        Assertions.Check(written == 1 && MathF.Abs(MathF.Abs(axis.Y) - 1) < 1e-3f, "the back turns about the character's up only");
        var expected = 40 * GazeRig.BackGain;
        Assertions.Check(turns.Body is { } body && MathF.Abs(MathF.Abs(body) - expected) < .3f && turns.Head == null,
            $"by the game's gain of the angle to the spot ({turns.Body:F2}° for {expected:F2}°)");
        Assertions.Check(MathF.Abs(final[at("j_kao")].Position.Y - pose[at("j_kao")].Position.Y) < 1e-4f, "the head stays at its height");
        Assertions.Check(final[at("j_te_l")].Position != pose[at("j_te_l")].Position && final[at("j_sebo_b")] == pose[at("j_sebo_b")],
            "the arms go with the back; the spine below stays");
        Assertions.Check(Vector3.Dot(Facing(final, at, rig), spot - final[at("j_kao")].Position) > Vector3.Dot(Facing(pose, at, rig), spot - pose[at("j_kao")].Position),
            "the head, carried by the back, faces the spot a little more");
        var far = Frame(skeleton, pose, at, rig, Spot(pose, at, 120), GazeParts.Body, [], out var farTurns, out _);
        Assertions.Check(farTurns.Body is { } farBody && MathF.Abs(farBody) < GazeRig.BackLimit * GazeRig.BackGain && MathF.Abs(farBody) > 15,
            $"a spot far round turns the back eased into the limit ({farTurns.Body:F2}°)");
        var neckLocal = MotionMath.Relative(far[at("j_sebo_c")], far[at("j_kubi")]).Rotation;
        Assertions.Check(Turned(MotionMath.Relative(pose[at("j_sebo_c")], pose[at("j_kubi")]).Rotation, neckLocal) < .01f, "the neck and head keep their turns on the back");
    }

    static void EditAddsOnTop()
    {
        var (skeleton, pose, at, rig) = Body();
        var spot = Spot(pose, at, 40, 10);
        var edit = new BoneOffset(Vector3.Zero, BoneOffset.FromEuler(new Vector3(0, 30, 0)), Vector3.Zero);
        var gazed = Frame(skeleton, pose, at, rig, spot, GazeParts.Head);
        var both = Frame(skeleton, pose, at, rig, spot, GazeParts.Head, ("j_kao", edit));
        var kao = at("j_kao");
        Assertions.Check(Turned(edit.ApplyRotation(gazed[kao].Rotation), both[kao].Rotation) < .01f, "an edit on the head adds on top of the gaze's turn, on its right");
        Assertions.Check(Turned(gazed[kao].Rotation, both[kao].Rotation) is > 29.9f and < 30.1f, "the head shows the gaze and the edit's whole 30°");
        var neckEdit = new BoneOffset(Vector3.Zero, BoneOffset.FromEuler(new Vector3(0, 0, 15)), Vector3.Zero);
        var neckBoth = Frame(skeleton, pose, at, rig, spot, GazeParts.Head, ("j_kubi", neckEdit));
        Assertions.Check(Turned(neckEdit.ApplyRotation(gazed[at("j_kubi")].Rotation), neckBoth[at("j_kubi")].Rotation) < .01f,
            "an edit on the neck adds on top too: the turned bones' edits come after the gaze");
    }

    static void EditAboveKeepsTheAim()
    {
        var (skeleton, pose, at, rig) = Body();
        var spot = Spot(pose, at, 35, 5);
        var lean = new BoneOffset(new Vector3(0, 0, .02f), BoneOffset.FromEuler(new Vector3(0, 0, 20)), Vector3.Zero);
        var final = Frame(skeleton, pose, at, rig, spot, GazeParts.Head, ("j_sebo_b", lean));
        var toward = spot - final[at("j_kao")].Position;
        Assertions.Check(Degrees(Facing(final, at, rig), toward) < .5f,
            $"an edit on the spine below the turned bones is played first, so the head still faces the spot ({Degrees(Facing(final, at, rig), toward):F2}°)");
        var bodyFinal = Frame(skeleton, pose, at, rig, spot, GazeParts.Head | GazeParts.Body, ("j_sebo_b", lean));
        Assertions.Check(Degrees(Facing(bodyFinal, at, rig), spot - bodyFinal[at("j_kao")].Position) < .5f, "with the back turned as well");
    }

    /// <summary>
    /// The edits a pose import makes (an absolute target for the head, the neck and the back, built on the pose the gesture hands over) while
    /// the gaze aims, then Clear: the frame after is what the same import gives an actor that never had a gaze, bit for bit. This guards
    /// <see cref="PoseGestures"/> only: the stand-in copies the base before the gaze by construction, so the writer's own order in
    /// <c>PoseWriter.WriteSlot</c> (game memory, not compiled here) is checked in game (test plan, check 15).
    /// </summary>
    static void ClearLeavesTheEdits()
    {
        var (game, gazes) = Fixture();
        MotionTransform[] Import(Writer writer, Func<GazeAim?> aim)
        {
            writer.Frame(aim());
            writer.Frame(aim());
            Assertions.Require(writer.Gestures.Begin(PoseFixture.Key), "the import begins");
            var target = (Bone: writer.At("j_sebo_c"), Turn: Quaternion.CreateFromYawPitchRoll(.2f, .1f, -.05f));
            Assertions.Require(writer.Gestures.Update(pose =>
            {
                // As a pose file sets them: each bone at a model rotation of its own, the bones below carried.
                var built = pose;
                foreach (var (bone, turn) in new[] { target, (writer.At("j_kubi"), Quaternion.CreateFromAxisAngle(Vector3.UnitX, -.3f)), (writer.At("j_kao"), Quaternion.CreateFromAxisAngle(Vector3.UnitY, .5f)) })
                    built = PoseTargets.Turned(writer.Partial, built, bone, Quaternion.Normalize(turn * writer.Game[bone].Rotation * Quaternion.Inverse(built[bone].Rotation)));
                return built;
            }), "the import updates");
            writer.Gestures.End();
            writer.Frame(aim());
            return writer.Frame(aim()).Final.ToArray();
        }

        var gazed = new Writer();
        gazes.Set(You, new ActorGaze(GazeParts.Head | GazeParts.Body, GazeMode.Position, Spot(gazed.Game, gazed.At, 60, -10)));
        gazes.Step();
        var whileGazed = Import(gazed, () => gazes.AimOf(You));
        Assertions.Check(gazes.AimOf(You) != null && gazed.Captures.Latest(PoseFixture.Key)!.GazeTurned, "the import ran with the gaze turning the body");
        var never = new Writer();
        var plain = Import(never, () => null);
        Assertions.Check(!Same(whileGazed, plain), "while the gaze aims, it shows on top of the import");
        gazes.Clear(You);
        Assertions.Check(gazes.AimOf(You) == null && game.Last is { Count: 0 }, "Clear publishes no aim");
        var cleared = gazed.Frame(gazes.AimOf(You)).Final;
        var kao = gazed.At("j_kao");
        Assertions.Check(PoseFixture.FirstDifference(cleared, plain) < 0,
            $"the frame after Clear is the import as an actor without a gaze has it: nothing of the gaze stays in the edits (head off by {Turned(cleared[kao].Rotation, plain[kao].Rotation):F2}°)");
        Assertions.Check(PoseFixture.Near(cleared[kao].Rotation, Quaternion.CreateFromAxisAngle(Vector3.UnitY, .5f) * gazed.Game[kao].Rotation, 1e-5f),
            "the head stands as the import put it");

        var (skeleton, pose, at, rig) = Body();
        var none = Frame(skeleton, pose, at, rig, Spot(pose, at, 50), GazeParts.None, [], out _, out var written);
        Assertions.Check(written == 0 && Same(none, pose), "a gaze with no part writes nothing");
    }

    /// <summary>A gizmo turn of a head the gaze turned: the head as shown turns by the drag, and the edit holds the drag alone.</summary>
    static void GizmoTurnOnGazedHead()
    {
        var writer = new Writer();
        var aim = writer.Aim(45, 10, GazeParts.Head);
        writer.Frame(aim);
        var capture = writer.Frame(aim);
        var kao = writer.At("j_kao");
        var shown = capture.Final[kao].Rotation;
        Assertions.Check(capture.GazeTurned && Turned(writer.Game[kao].Rotation, shown) > 20, "the gaze turned the head");
        Assertions.Require(writer.Gestures.Begin(PoseFixture.Key), "the gizmo's gesture begins");
        var gesture = writer.Gestures.Active!;
        Assertions.Check(PoseFixture.Near(gesture.Start[kao].Rotation, writer.Game[kao].Rotation, 1e-5f), "the gesture starts from the pose without the gaze");
        // A pitch about the character's left-right axis, as the gizmo's ring gives it, framed as PoseEditor.Send frames it.
        var drag = Quaternion.CreateFromAxisAngle(Vector3.UnitX, .3f);
        PoseChange? sent = null;
        Assertions.Require(writer.Gestures.Update(pose =>
        {
            var framed = new PoseChange(drag, Vector3.Zero, Vector3.One).OutOfGaze(GazeView.Of(writer.Partial, writer.Captures.Latest(PoseFixture.Key)!, gesture.StartOffsets), kao, false);
            sent = framed;
            return PoseChange.Apply(writer.Partial, pose, kao, [kao], framed);
        }), "the drag updates");
        var stored = writer.Store.Get(writer.Bone("j_kao"));
        var expected = Quaternion.Normalize(Quaternion.Inverse(shown) * drag * shown);
        Assertions.Check(PoseFixture.Near(stored.Rotation, expected, 1e-5f) && stored.Position == Vector3.Zero,
            $"the edit is the drag alone, in the head's frame as shown ({Turned(Quaternion.Identity, stored.Rotation):F2}° stored for 17.19°)");
        Assertions.Check(writer.Store.Get(writer.Bone("j_kubi")).IsIdentity && writer.Store.Get(writer.Bone("j_sebo_c")).IsIdentity, "nothing on the bones the drag didn't touch");
        var next = writer.Frame(aim).Final;
        Assertions.Check(PoseFixture.Near(next[kao].Rotation, drag * shown, 1e-5f), "the next frame shows the head turned by the drag about the ring's axis, with no jump");
        Assertions.Check(sent is { } framed && Turned(framed.Turn, drag) > 1, "the framing mattered: unframed, the drag would turn about another axis");
        writer.Gestures.End();
        var cleared = writer.Frame(null).Final;
        Assertions.Check(Turned(writer.Game[kao].Rotation, cleared[kao].Rotation) is > 17.1f and < 17.3f, "after Clear the head keeps only the drag's 17.2°");
        // A move adds after the gaze in model space: the framing leaves it alone.
        var move = new PoseChange(Quaternion.Identity, new Vector3(.01f, .02f, 0), Vector3.One);
        Assertions.Check(move.OutOfGaze(GazeView.Of(writer.Partial, writer.Frame(aim), PoseFixture.Stored(writer.Store, PoseFixture.Key, writer.Partial)), kao, false).Move == move.Move,
            "a plain move is left as it is");
    }

    /// <summary>An IK drag of a hand with the back turned by the gaze: the move, taken into the arm's frame, puts the hand as shown where the drag goes.</summary>
    static void IkMoveUnderGazedBack()
    {
        var writer = new Writer();
        var aim = writer.Aim(70, 0, GazeParts.Body);
        writer.Frame(aim);
        var capture = writer.Frame(aim);
        var hand = writer.At("j_te_l");
        var shown = capture.Final[hand].Position;
        Assertions.Check(capture.GazeTurned && Vector3.Distance(shown, writer.Game[hand].Position) > .02f, "the back's turn carried the hand");
        Assertions.Require(writer.Gestures.Begin(PoseFixture.Key, GestureMode.Start), "the hand drag begins");
        var gesture = writer.Gestures.Active!;
        var ik = new IkDrag(writer.Partial.Description!, hand, [hand], ["j_te_l"], new DragHolds(), true, false);
        var move = new Vector3(-.05f, .08f, .1f);
        var framed = new PoseChange(Quaternion.Identity, move, Vector3.One).OutOfGaze(GazeView.Of(writer.Partial, writer.Captures.Latest(PoseFixture.Key)!, gesture.StartOffsets), hand, PoseChange.Carried(ik.Moves));
        Assertions.Check(Vector3.Distance(framed.Move, move) > .01f && MathF.Abs(framed.Move.Length() - move.Length()) < 1e-5f, "the move is turned into the arm's frame, not stretched");
        Assertions.Require(writer.Gestures.Update(pose => ik.Move(pose, framed.Move, 0)), "the drag updates");
        writer.Gestures.End();
        var final = writer.Frame(aim).Final;
        var miss = Vector3.Distance(final[hand].Position, shown + move);
        Assertions.Check(miss < 2e-3f && ik.Last!.Miss < 1e-3f, $"the hand as shown lands where the drag went ({miss * 1000:F2} mm off)");
    }

    /// <summary>
    /// A whole-arm reach past the arm's reach under a body gaze: the gaze aims the chest again from the back bones below it every frame, so a
    /// lean of those would move the chest's turn and the hand off where the solve put it. With <see cref="IkDrag.BackGazed"/> (as the editor
    /// sets it from <see cref="GazeView.TurnsBack"/>) the back's stage leans the chest alone and the hand as shown lands where the solve says.
    /// </summary>
    static void WholeArmUnderGazedBack()
    {
        (float Shown, float Solved, string Solver, bool Turns, float Told, float Built) Reach(bool backGazed)
        {
            var writer = new Writer();
            var aim = writer.Aim(70, 0, GazeParts.Body);
            writer.Frame(aim);
            var capture = writer.Frame(aim);
            var hand = writer.At("j_te_l");
            var shown = capture.Final[hand].Position;
            var turns = GazeView.TurnsBack(writer.Partial, capture);
            Assertions.Require(writer.Gestures.Begin(PoseFixture.Key, GestureMode.Start), "the hand drag begins");
            var ik = new IkDrag(writer.Partial.Description!, hand, [hand], ["j_te_l"], new DragHolds { WholeArm = true }, true, false) { BackGazed = backGazed };
            var move = new Vector3(-.15f, .2f, .6f);
            var framed = new PoseChange(Quaternion.Identity, move, Vector3.One)
                .OutOfGaze(GazeView.Of(writer.Partial, writer.Captures.Latest(PoseFixture.Key)!, writer.Gestures.Active!.StartOffsets), hand, PoseChange.Carried(ik.Moves));
            // Where the arm is drawn, told from the drag's start alone, as the bodies' surface is asked about it.
            var start = writer.Gestures.Active!;
            var drawn = LinkIk.Posing.DrawnPose.For(writer.Partial.Description!, start.Start, capture.Final, GazeView.Of(writer.Partial, capture, start.StartOffsets)!.Shown)!;
            MotionTransform[] solved = [];
            Assertions.Require(writer.Gestures.Update(pose => solved = ik.Move(pose, framed.Move, 0)), "the drag updates");
            writer.Gestures.End();
            var final = writer.Frame(aim).Final;
            var told = drawn.Of(solved);
            float Off(MotionTransform[] pose) => new[] { "j_sako_l", "j_ude_a_l", "j_ude_b_l", "j_te_l" }.Max(bone => Vector3.Distance(final[writer.At(bone)].Position, pose[writer.At(bone)].Position));
            return (Vector3.Distance(final[hand].Position, shown + move), ik.Last!.Miss, ik.Last.Solver, turns, Off(told), Off(solved));
        }

        var free = Reach(false);
        var held = Reach(true);
        Console.WriteLine($"  whole arm under a body gaze: shown {free.Shown * 1000:F1} mm off against the solve's {free.Solved * 1000:F1} mm ({free.Solver}) with the back free; " +
                          $"{held.Shown * 1000:F1} mm against {held.Solved * 1000:F1} mm ({held.Solver}) with the chest alone");
        Assertions.Check(free.Turns && held.Turns, "a body gaze turns the chest (GazeView.TurnsBack)");
        Assertions.Check(held.Solver == "whole arm: back", $"the aim needs the back ({held.Solver})");
        Assertions.Check(held.Told < 1e-3f && held.Built > .02f, $"the arm is drawn where it is told to be ({held.Told * 1000:F2} mm off, {held.Built * 1000:F0} mm from its bones as built)");
        Assertions.Check(MathF.Abs(held.Shown - held.Solved) < 2e-3f, $"leaning the chest alone, the hand as shown is where the solve put it ({held.Shown * 1000:F1} against {held.Solved * 1000:F1} mm)");
        var still = new Writer();
        var unturned = !GazeView.TurnsBack(still.Partial, still.Frame(null));
        var headOnly = still.Frame(still.Aim(70, 0, GazeParts.Head));
        Assertions.Check(unturned && headOnly.GazeTurned && !GazeView.TurnsBack(still.Partial, headOnly), "no gaze, or the head's alone, turns no chest");
    }

    /// <summary>
    /// An IK head drag with a gaze on: the head solve leans the spine below the gaze's bones and the gaze aims again from there, so the move
    /// is left as it is (<see cref="PoseChange.Carried"/>); taken into the neck's frame, it would miss by more.
    /// </summary>
    static void HeadDragUnderGaze()
    {
        float Miss(GazeParts parts, bool carried)
        {
            var writer = new Writer();
            var aim = writer.Aim(40, 5, parts);
            writer.Frame(aim);
            var shown = writer.Frame(aim).Final[writer.At("j_kao")].Position;
            Assertions.Require(writer.Gestures.Begin(PoseFixture.Key, GestureMode.Start), "the head drag begins");
            var kao = writer.At("j_kao");
            var ik = new IkDrag(writer.Partial.Description!, kao, [kao], ["j_kao"], new DragHolds(), true, false);
            Assertions.Require(ik.Moves == IkMove.Head, "the head drags with the head solve");
            var move = new Vector3(0, -.03f, .144f);
            var framed = new PoseChange(Quaternion.Identity, move, Vector3.One)
                .OutOfGaze(GazeView.Of(writer.Partial, writer.Captures.Latest(PoseFixture.Key)!, writer.Gestures.Active!.StartOffsets), kao, carried);
            Assertions.Require(writer.Gestures.Update(pose => ik.Move(pose, framed.Move, 0)), "the drag updates");
            writer.Gestures.End();
            return Vector3.Distance(writer.Frame(aim).Final[kao].Position, shown + move);
        }

        Assertions.Check(!PoseChange.Carried(IkMove.Head) && !PoseChange.Carried(IkMove.Hips) && PoseChange.Carried(IkMove.Reach) && PoseChange.Carried(IkMove.Tongue),
            "a head or hip drag's move stays as it is; a reach's or a tongue's is taken into the parent's frame");
        foreach (var parts in new[] { GazeParts.Head, GazeParts.Head | GazeParts.Body })
        {
            var left = Miss(parts, false);
            var turned = Miss(parts, true);
            Assertions.Check(left < .02f && left < turned / 2,
                $"{GazeRules.Describe(parts)} gaze: a 147 mm head drag lands {left * 1000:F1} mm off with its move as it is, {turned * 1000:F1} mm with it turned");
        }
    }

    /// <summary>A pivot turn of both hands and a foot with the back turned by the gaze: every bone lands where the turn, made as shown, puts it.</summary>
    static void PivotTurnUnderGaze()
    {
        foreach (var (axis, name) in new[] { (Vector3.UnitY, "Y"), (Vector3.UnitX, "X") })
        {
            var writer = new Writer();
            var aim = writer.Aim(70, 0, GazeParts.Body);
            writer.Frame(aim);
            var shown = writer.Frame(aim).Final.ToArray();
            var primary = writer.At("j_te_r");
            int[] bones = [primary, writer.At("j_te_l"), writer.At("j_asi_d_l")];
            var turn = Quaternion.CreateFromAxisAngle(axis, MathF.PI / 2);
            Assertions.Require(writer.Gestures.Begin(PoseFixture.Key), "the pivot turn begins");
            var view = GazeView.Of(writer.Partial, writer.Captures.Latest(PoseFixture.Key)!, writer.Gestures.Active!.StartOffsets);
            Assertions.Require(view != null && writer.Gestures.Update(pose => PoseChange.AboutPivot(writer.Partial, pose, primary, bones, new PoseChange(turn, Vector3.Zero, Vector3.One), view)),
                "the turn updates");
            writer.Gestures.End();
            var final = writer.Frame(aim).Final;
            foreach (var bone in bones)
            {
                var place = shown[primary].Position + Vector3.Transform(shown[bone].Position - shown[primary].Position, turn);
                var miss = Vector3.Distance(final[bone].Position, place);
                var off = Turned(turn * shown[bone].Rotation, final[bone].Rotation);
                Assertions.Check(miss < 1e-3f && off < .05f,
                    $"90° about {name} round j_te_r: {writer.Partial.Bones[bone].Name} lands where the shown turn puts it ({miss * 1000:F2} mm, {off:F2}° off)");
            }
        }
    }

    /// <summary>An IK drag of the hips (a Start-mode gesture) with the head gazing, a frame with no aim in the middle: no edit lands on the neck or head.</summary>
    static void StartDragUnderGaze()
    {
        var writer = new Writer();
        var aim = writer.Aim(-40, 5, GazeParts.Head | GazeParts.Body);
        writer.Frame(aim);
        writer.Frame(aim);
        Assertions.Require(writer.Gestures.Begin(PoseFixture.Key, GestureMode.Start), "the hip drag begins");
        var skeleton = writer.Partial.Description!;
        var hips = writer.At("j_kosi");
        var ik = new IkDrag(skeleton, hips, [hips], ["j_kosi"], new DragHolds(), true, false);
        Assertions.Check(ik.Moves != IkMove.None && !ik.Touches.Any(bone => skeleton.Bones[bone].Name is "j_kubi" or "j_kao"),
            "the hip drag solves with IK and leaves the neck and head to follow");
        foreach (var (move, gazing) in new[] { (new Vector3(0, -.05f, .02f), true), (new Vector3(0, -.08f, .04f), false), (new Vector3(.02f, -.1f, .05f), true) })
        {
            Assertions.Require(writer.Gestures.Update(pose => ik.Move(pose, move, 0)), "the drag updates");
            // The gaze re-aims under the moved hips; one frame it has no aim (Clear and set again, a target gone).
            writer.Frame(gazing ? aim : null);
        }
        writer.Gestures.End();
        string[] gazeBones = ["j_kubi", "j_kao"];
        var stray = gazeBones.Where(bone => !writer.Store.Get(writer.Bone(bone)).IsIdentity).ToArray();
        Assertions.Check(stray.Length == 0, $"no edit on the neck or head, which the gaze turns ({string.Join(", ", stray)})");
        Assertions.Check(!writer.Store.Get(writer.Bone("j_kosi")).IsIdentity, "the hips took the drag");
        var cleared = writer.Frame(null).Final;
        var game = MotionMath.LocalSpace(skeleton, writer.Game);
        var local = MotionMath.LocalSpace(skeleton, cleared);
        foreach (var bone in gazeBones)
            Assertions.Check(PoseFixture.Near(local[writer.At(bone)].Rotation, game[writer.At(bone)].Rotation, 1e-5f),
                $"after Clear, {bone} sits on its parent as the game has it");
    }

    static void SameFrameEachFrame()
    {
        var (skeleton, pose, at, rig) = Body();
        var spot = Spot(pose, at, -50, 15);
        (string, BoneOffset)[] edit = [("j_kubi", new BoneOffset(Vector3.Zero, BoneOffset.FromEuler(new Vector3(5, 0, 0)), Vector3.Zero))];
        // Motion frozen: the game gives the same pose every frame, and the writer turns it again from there, the actor's side memory carried
        // from frame to frame. A spot to the side and one near behind (the memory in play): no frame drifts from the first.
        foreach (var yaw in new[] { -50f, 176f })
        {
            var sides = default(GazeSides);
            var aim = Spot(pose, at, yaw, 15);
            var first = Frame(skeleton, pose, at, rig, aim, GazeParts.All, edit, ref sides, out _, out _);
            var kept = sides;
            var drift = 0;
            for (var frame = 1; frame < 60; frame++)
                if (!Same(first, Frame(skeleton, pose, at, rig, aim, GazeParts.All, edit, ref sides, out _, out _)))
                    drift++;
            Assertions.Check(drift == 0 && sides.Head == kept.Head && sides.Back == kept.Back,
                $"a spot at {yaw}°, 60 frames with motion frozen: every frame is the first, bit for bit, the sides as they were ({drift} drifted)");
        }
        // Motion running: the game's pose moves under the gaze, and the head still finds the spot.
        var moving = pose.ToArray();
        var local = MotionMath.LocalSpace(skeleton, moving);
        var spine = at("j_sebo_b");
        PinSolver.HoldTurn(skeleton, local, moving, spine, Quaternion.CreateFromAxisAngle(Vector3.UnitX, 12 * Degree) * moving[spine].Rotation);
        var next = Frame(skeleton, moving, at, rig, spot, GazeParts.Head);
        Assertions.Check(Degrees(Facing(next, at, rig), spot - next[at("j_kao")].Position) < .5f, "with the game's pose moving, the head still faces the spot");
    }

    /// <summary>
    /// A face partial as the game's: its own <c>j_kao</c> root (with a rest turn unlike the body's), the face under it, and the eyes with a rest
    /// turn of their own. The writer sets its <c>j_kao</c> to the body's after the edits.
    /// </summary>
    private static SkeletonDescription Face()
    {
        var root = new MotionTransform(Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitY, .7f), Vector3.One);
        var face = new MotionTransform(new Vector3(.02f, .03f, 0), Quaternion.Identity, Vector3.One);
        var eyeTurn = Quaternion.CreateFromYawPitchRoll(.4f, 1.1f, -.3f);
        MotionTransform[] reference =
        [
            root,
            face,
            new(new Vector3(.03f, .04f, .07f), eyeTurn, Vector3.One),
            new(new Vector3(-.03f, .04f, .07f), Quaternion.Conjugate(eyeTurn), Vector3.One),
        ];
        return SkeletonDescription.Describe("face.sklb", ["j_kao", "j_f_face", GazeEyes.Left, GazeEyes.Right], [-1, 0, 1, 1], reference)!;
    }

    static void EyesFollowTheFace()
    {
        var (skeleton, pose, at, rig) = Body();
        var face = Face();
        var eyes = GazeEyes.Build(face, rig.HeadForward, out var problem);
        Assertions.Check(eyes != null && problem == null && GazeEyes.Problem(face) == null, "the face's eyes take a rig");
        // The eye's forward, by definition: where it looks at rest is where the head looks.
        var faceRest = face.RestModel();
        Vector3 Forward(int eye) => Vector3.Transform(rig.HeadForward,
            Quaternion.Inverse(Quaternion.Inverse(faceRest[0].Rotation) * faceRest[eye].Rotation));

        foreach (var (yaw, pitch, reach) in new[] { (20f, 5f, true), (-15f, -10f, true), (70f, 0f, false) })
        {
            // The body's head turned a little by the gaze; the face as the game left it, its j_kao somewhere else.
            var bodyPose = Frame(skeleton, pose, at, rig, Spot(pose, at, 10), GazeParts.Head);
            var bodyHead = bodyPose[at("j_kao")];
            var faceLocal = MotionMath.LocalSpace(face, faceRest);
            faceLocal[0] = new MotionTransform(new Vector3(.1f, 1.5f, .05f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .3f), Vector3.One);
            var faceModel = MotionMath.ModelSpace(face, faceLocal);
            var spot = bodyHead.Position + 1.5f * Vector3.Normalize(new Vector3(MathF.Sin(yaw * Degree), MathF.Sin(pitch * Degree), MathF.Cos(yaw * Degree)));
            spot = Vector3.Transform(spot - bodyHead.Position, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 10 * Degree)) + bodyHead.Position;
            var turned = eyes!.Solve(faceModel, [], bodyHead, spot, rig.HeadForward, rig.HeadUp, out var left, out var right);
            PinSolver.HoldTurn(face, faceLocal, faceModel, 2, left);
            PinSolver.HoldTurn(face, faceLocal, faceModel, 3, right);
            // The writer's Reparent: the face's j_kao takes the body's, the eyes riding along.
            faceLocal[0] = bodyHead;
            PinSolver.Refresh(face, faceLocal, faceModel, 0);
            var headForward = Vector3.Transform(rig.HeadForward, bodyHead.Rotation);
            foreach (var eye in new[] { 2, 3 })
            {
                var looks = Vector3.Transform(Forward(eye), faceModel[eye].Rotation);
                var toward = spot - faceModel[eye].Position;
                if (reach)
                    Assertions.Check(Degrees(looks, toward) < .5f, $"eye {eye} looks at a spot {yaw}° and {pitch}° off once the face takes the head ({Degrees(looks, toward):F2}°)");
                else
                    Assertions.Check(Degrees(looks, headForward) is > 25 and < GazeEyes.Limit && Degrees(looks, toward) > 20,
                        $"eye {eye} turns toward a spot far off, eased short of {GazeEyes.Limit}° from the head ({Degrees(looks, headForward):F1}°)");
            }
            Assertions.Check(turned is > 0, "the eyes report their turn");
        }
    }

    /// <summary>An edit on the face above the eyes (<c>j_f_face</c>, a move and a turn), written after the gaze: the eyes still look at the spot.</summary>
    static void EyesUnderFaceEdits()
    {
        var (skeleton, pose, at, rig) = Body();
        var face = Face();
        var eyes = GazeEyes.Build(face, rig.HeadForward, out _)!;
        Assertions.Check(eyes.Chain.Bones.Length == 4 && eyes.At(1) == 1 && eyes.LeftAt == 2 && eyes.RightAt == 3, "the eyes' chain runs from the j_kao through j_f_face to both eyes");
        var faceRest = face.RestModel();
        Vector3 Forward(int eye) => Vector3.Transform(rig.HeadForward, Quaternion.Inverse(Quaternion.Inverse(faceRest[0].Rotation) * faceRest[eye].Rotation));
        var bodyHead = Frame(skeleton, pose, at, rig, Spot(pose, at, 10), GazeParts.Head)[at("j_kao")];
        var spot = bodyHead.Position + new Vector3(.4f, .15f, 1.2f);
        var edit = new BoneOffset(new Vector3(.01f, -.015f, .02f), Quaternion.CreateFromYawPitchRoll(.25f, -.15f, .1f), Vector3.Zero);

        float[] Misses(bool played)
        {
            var faceLocal = MotionMath.LocalSpace(face, faceRest);
            faceLocal[0] = new MotionTransform(new Vector3(.1f, 1.5f, .05f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .3f), Vector3.One);
            var faceModel = MotionMath.ModelSpace(face, faceLocal);
            (int, BoneOffset)[] chainEdits = played ? [(eyes.At(1), edit)] : [];
            eyes.Solve(faceModel, chainEdits, bodyHead, spot, rig.HeadForward, rig.HeadUp, out var left, out var right);
            // The writer: the eyes set, then the face's edit (move, then turn, carried to the eyes), then Reparent.
            PinSolver.HoldTurn(face, faceLocal, faceModel, 2, left);
            PinSolver.HoldTurn(face, faceLocal, faceModel, 3, right);
            GazeRig.Play(face, faceLocal, faceModel, 1, edit);
            faceLocal[0] = bodyHead;
            PinSolver.Refresh(face, faceLocal, faceModel, 0);
            return [.. new[] { 2, 3 }.Select(eye => Degrees(Vector3.Transform(Forward(eye), faceModel[eye].Rotation), spot - faceModel[eye].Position))];
        }

        var withPlay = Misses(true);
        Assertions.Check(withPlay.All(miss => miss < .5f), $"with the face's edit played first, both eyes look at the spot ({withPlay[0]:F2}°, {withPlay[1]:F2}°)");
        var without = Misses(false);
        Assertions.Check(without.All(miss => miss > 2), $"without it, the edit carries them off ({without[0]:F1}°, {without[1]:F1}°)");
    }

    static void SpaceRules()
    {
        var place = new Vector3(10, 2, -4);
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, .8f);
        var scale = new Vector3(1.2f, 1.2f, 1.2f);
        var model = new Vector3(.3f, 1.5f, .4f);
        var world = place + Vector3.Transform(model * scale, turn);
        Assertions.Check(Near(GazeRig.ToModel(world, place, turn, scale), model), "a spot in the world comes back to the body's model space: unmoved, unturned, unscaled");
        var head = new MotionTransform(new Vector3(0, 1.6f, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitX, .3f), Vector3.One);
        Assertions.Check(Near(GazeEyes.Into(new Vector3(1, 2, 3), head, head), new Vector3(1, 2, 3)), "a face already on the body's head sees the spot where it is");
        var face = head with { Position = new Vector3(.2f, 1.4f, .1f), Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .5f) };
        var seen = GazeEyes.Into(new Vector3(1, 2, 3), head, face);
        Assertions.Check(MathF.Abs(Vector3.Distance(seen, face.Position) - Vector3.Distance(new Vector3(1, 2, 3), head.Position)) < 1e-4f,
            "carried to the face's frame, the spot keeps its distance from the head");
    }
}
