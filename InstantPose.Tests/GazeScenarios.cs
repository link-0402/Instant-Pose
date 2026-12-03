using System.Numerics;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The look-at editor's state (<see cref="ActorGazes"/>) on a fake game: nothing published while no gaze aims (the hook's pass-through), the
/// camera, a spot and another actor worked out to a spot each tick, the hook's choice per container, an actor that went taking its gaze and
/// the gazes at it, no carry-over to the next actor at its slot, GPose's end, the hook missing, the refusals, and the pure rules: the bones a
/// gaze also turns among the edits, where another actor is looked at, and the spot ahead of an actor.
/// </summary>
internal static class GazeScenarios
{
    public static void Run()
    {
        Scenarios.Run(NoneSetPassesThrough);
        Scenarios.Run(CameraMode);
        Scenarios.Run(PositionMode);
        Scenarios.Run(ActorMode);
        Scenarios.Run(TargetGoneThenCleared);
        Scenarios.Run(HookChoice);
        Scenarios.Run(ForgetActor);
        Scenarios.Run(GPoseEnd);
        Scenarios.Run(HookMissing);
        Scenarios.Run(Refusals);
        Scenarios.Run(SetAndClear);
        Scenarios.Run(LayeringOverlap);
        Scenarios.Run(AimPointRules);
        Scenarios.Run(AheadRule);
        Scenarios.Run(Describe);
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
        public readonly List<IReadOnlyDictionary<nint, GazeAim>> Published = [];
        public bool InGPose { get; set; } = true;
        public string? HookProblem { get; set; }
        public Vector3? CameraPosition { get; set; } = new(0, 2, -5);
        public int CameraReads;

        public bool Tracked(ActorId actor) => Actors.Contains(actor);

        public string? Refusal(ActorId actor) => NotDrawn.Contains(actor) ? "Not a valid character now." : null;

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

    static void NoneSetPassesThrough()
    {
        var (game, gazes) = Fixture();
        gazes.Step();
        Assertions.Check(game.Published.Count == 0 && gazes.Aims.Count == 0, "no gaze: nothing is published, the hook keeps its empty set");
        Assertions.Check(ActorGazes.For(gazes.Aims, true, You.Address, You.ObjectIndex) == null, "no gaze: the hook lets every container alone");
        Assertions.Check(game.CameraReads == 0, "no gaze: the camera isn't even read");

        Assertions.Check(gazes.Set(You, new ActorGaze(GazeParts.None, GazeMode.Camera)) == null, "a gaze with no part is kept");
        Assertions.Check(gazes.Set(Spawn, new ActorGaze(GazeParts.Head, GazeMode.None)) == null, "a gaze with the game's mode is kept");
        gazes.Step();
        Assertions.Check(gazes.Count == 2 && gazes.Aims.Count == 0 && game.Published.Count == 0, "inactive gazes aim nothing: still a pass-through");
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
        Assertions.Check(game.Last is { Count: 2 } && ReferenceEquals(game.Last, gazes.Aims), "both aims are published to the hook as one set");

        game.CameraPosition = new Vector3(3, 2, -4);
        gazes.Step();
        Assertions.Check(gazes.AimOf(You) is { } moved && Near(moved.Point, new Vector3(3, 2, -4)), "the camera moving moves the aim on the next tick");

        game.CameraPosition = null;
        gazes.Step();
        Assertions.Check(gazes.AimOf(You) == null && gazes.Aims.Count == 0, "no camera: nothing aimed, the game's look-at holds");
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
        Assertions.Check(gazes.Set(You, new ActorGaze(GazeParts.Head, GazeMode.Actor, Target: Spawn)) is { } why && why.Contains("202"),
            "a gaze at an actor that isn't tracked is refused");
    }

    static void HookChoice()
    {
        var (_, gazes) = Fixture();
        gazes.Set(You, new ActorGaze(GazeParts.All, GazeMode.Camera));
        gazes.Step();
        var aims = gazes.Aims;
        Assertions.Check(ActorGazes.For(aims, true, You.Address, You.ObjectIndex) is { Parts: GazeParts.All }, "the hook aims your container");
        Assertions.Check(ActorGazes.For(aims, false, You.Address, You.ObjectIndex) == null, "outside GPose the hook does nothing");
        Assertions.Check(ActorGazes.For(aims, true, Spawn.Address, Spawn.ObjectIndex) == null, "an actor without a gaze is let alone");
        Assertions.Check(ActorGazes.For(aims, true, You.Address, 230) == null, "an owner at another index (the address handed out again) is let alone");
        Assertions.Check(ActorGazes.For(aims, true, 0, You.ObjectIndex) == null, "no owner, nothing done");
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
            "the hook gets the aims without them at once, before the next tick");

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

    static void HookMissing()
    {
        var (game, gazes) = Fixture();
        game.HookProblem = "signature not found";
        Assertions.Check(gazes.Refusal(You) is { } why && why.Contains("signature not found"), "without the hook every actor's gaze is refused, saying why");
        Assertions.Check(gazes.Set(You, new ActorGaze(GazeParts.All, GazeMode.Camera)) != null && gazes.Count == 0, "the set is refused and nothing is kept");
        gazes.Step();
        Assertions.Check(game.Published.Count == 0 && gazes.Aims.Count == 0, "nothing is published without the hook");

        // A hook that goes after a gaze was set (disposed): nothing is aimed any more.
        game.HookProblem = null;
        gazes.Set(You, new ActorGaze(GazeParts.All, GazeMode.Camera));
        gazes.Step();
        Assertions.Check(gazes.Aims.Count == 1, "with the hook back the gaze aims");
        game.HookProblem = "disposed";
        gazes.Step();
        Assertions.Check(gazes.Aims.Count == 0 && game.Last is { Count: 0 }, "the hook gone: the aims are taken back");
    }

    static void Refusals()
    {
        var (game, gazes) = Fixture();
        game.NotDrawn.Add(Brio);
        Assertions.Check(gazes.Set(Brio, new ActorGaze(GazeParts.Head, GazeMode.Camera)) == "Not a valid character now.", "the game's refusal comes back as is");
        Assertions.Check(gazes.Set(Spawn, new ActorGaze(GazeParts.Head, GazeMode.Actor, Target: Brio)) == null, "but such an actor can be looked at");
        Assertions.Check(gazes.Set(new ActorId(250, 0x5000), new ActorGaze(GazeParts.Head, GazeMode.Camera)) is { } untracked && untracked.Contains("250"),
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
            "the hook stops aiming at once: an empty set, a pass-through");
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
}
