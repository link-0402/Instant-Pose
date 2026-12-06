using System.Numerics;
using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Tests.Support;
using static InstantPose.Tests.CameraScenarios;

namespace InstantPose.Tests;

/// <summary>
/// The camera's tracked bones (P9.6, row 106) on the fake game of <see cref="CameraScenarios"/>: the average of the bones that read (none read
/// gives nothing, never NaN), Aim and Follow after the game's update (Follow moving nothing at first and counting the actor's own move once),
/// nothing written for another camera, an unread frame, a point at the camera or an actor gone; the plan turning the update hook on only for
/// Aim and Follow and keeping the same tracking while it doesn't change; the free camera's refusal; an actor gone taking it off every camera
/// and every undo step; undo and redo; the records, old files without it, and its refusals. The P9 review's fixes: the update reads only the
/// sample taken after the writer; Aim writes nothing looking straight up or down; Follow keeps to the orbited actor's place (the tracked
/// actor's own when it is the one orbited); Follow's offset comes back with a camera switched back to.
/// </summary>
internal static class CameraTrackScenarios
{
    public static void Run()
    {
        Scenarios.Run(AverageSkipsUnread);
        Scenarios.Run(AimAndFollow);
        Scenarios.Run(NothingWritten);
        Scenarios.Run(SampledNotInUpdate);
        Scenarios.Run(AimStraightUp);
        Scenarios.Run(FollowOrbitTarget);
        Scenarios.Run(RestAcrossSwitches);
        Scenarios.Run(PlanAndRefusals);
        Scenarios.Run(GoneAndUndo);
        Scenarios.Run(ListRecordAndLoad);
        Scenarios.Run(Records);
    }

    private const float Tolerance = 1e-5f;

    private static readonly ActorId Alice = new(201, 0xA000);
    private static readonly ActorId Bob = new(202, 0xB000);

    private static bool Near(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < Tolerance;

    /// <summary>
    /// Bones by actor and name, each a world position and its skeleton's; a bone missing doesn't read. The camera orbits Alice, her game
    /// object standing at the origin, unless <see cref="Orbit"/> says otherwise. Every bone read is counted.
    /// </summary>
    private sealed class FakeBones : ICameraBones
    {
        public readonly Dictionary<string, (Vector3 Bone, Vector3 Root)> Bones = [];
        public bool Gone;
        public (ActorId Actor, Vector3 Root)? Orbit = (Alice, Vector3.Zero);
        public int Reads;

        public bool Tracked(ActorId actor) => !Gone && actor == Alice;

        public (Vector3 Bone, Vector3 Root)? Read(ActorId actor, string bone)
        {
            Reads++;
            return Tracked(actor) && Bones.TryGetValue(bone, out var read) ? read : null;
        }

        public (ActorId Actor, Vector3 Root)? Orbited(nint camera) => camera == GPoseCamera ? Orbit : null;
    }

    /// <summary>One frame: the bones sampled after the writer, then the camera's update.</summary>
    private static CameraTrackStep Frame(CameraTracking tracking, FakeGame game, nint caller, FakeBones bones)
    {
        tracking.Sample(bones);
        return tracking.After(game, caller, bones);
    }

    private sealed class FakeHooks : ICameraSwitches
    {
        public CameraPlan Plan = CameraPlan.None;
        public bool UpdateOn;

        public void Apply(CameraPlan plan)
        {
            Plan = plan;
            UpdateOn = plan.NeedsUpdate;
        }
    }

    private static (FakeGame Game, FakeHooks Hooks, CameraControl Control, CameraList List) Fixture()
    {
        var game = new FakeGame();
        var baseline = new CameraBaseline(game);
        baseline.Take();
        var hooks = new FakeHooks();
        var control = new CameraControl(game, baseline, hooks);
        return (game, hooks, control, new CameraList(control));
    }

    private static CameraTrack Track(CameraTrackMode mode, params string[] bones) => new(mode, Alice, bones);

    static void AverageSkipsUnread()
    {
        Assertions.Check(CameraTrackMaths.Average([new Vector3(1, 2, 3), null, new Vector3(3, 2, 1)]) is { } mid && Near(mid, new Vector3(2, 2, 2)),
            "average: a bone that doesn't read is skipped, not counted");
        Assertions.Check(CameraTrackMaths.Average([new Vector3(float.NaN, 0, 0), new Vector3(0, float.PositiveInfinity, 0), new Vector3(4, 0, 0)]) is { } one &&
                         Near(one, new Vector3(4, 0, 0)), "average: a point that isn't finite is skipped");
        Assertions.Check(CameraTrackMaths.Average([null, new Vector3(float.NaN, 0, 0)]) == null && CameraTrackMaths.Average([]) == null,
            "average: none readable gives nothing (Ktisis's divides by zero)");
        var bones = new FakeBones();
        bones.Bones["j_kao"] = (new Vector3(0, 2, 0), new Vector3(0, 0, 0));
        bones.Bones["j_te_l"] = (new Vector3(2, 1, 0), new Vector3(0, 0, 0));
        bones.Bones["j_te_r"] = (new Vector3(float.NaN, 1, 0), new Vector3(0, 0, 0));
        bones.Bones["j_ude_a_l"] = (new Vector3(9, 9, 9), new Vector3(float.NaN, 0, 0));
        Assertions.Check(CameraTrackMaths.Read(Track(CameraTrackMode.Aim, "j_kao", "j_te_l", "j_te_r", "j_ude_a_l", "j_missing"), bones) is { } read &&
                         Near(read.Point, new Vector3(1, 1.5f, 0)) && Near(read.Root, Vector3.Zero),
            "read: the point is the average of the bones read with a finite place; missing and non-finite ones are skipped");
        Assertions.Check(CameraTrackMaths.Read(Track(CameraTrackMode.Aim, "j_te_r", "j_missing"), bones) == null, "read: none readable reads nothing");
    }

    static void AimAndFollow()
    {
        var game = new FakeGame();
        var bones = new FakeBones();
        bones.Bones["j_kao"] = (new Vector3(1, 1.5f, 0), new Vector3(0, 0, 0));
        var before = game.Scenes[GPoseCamera];
        var aim = new CameraTracking(GPoseCamera, Track(CameraTrackMode.Aim, "j_kao"));
        Assertions.Check(Frame(aim, game, GPoseCamera, bones) == CameraTrackStep.Wrote && game.Scenes[GPoseCamera] is var aimed &&
                         Near(aimed.LookAt, new Vector3(1, 1.5f, 0)) && aimed.Position == before.Position && aimed.Up == before.Up,
            "aim: the look-at is the tracked point, the camera stays where the game put it");
        Assertions.Check(aim.Wrote && aim.Writes == 1 && aim.Point is { } point && Near(point, new Vector3(1, 1.5f, 0)), "aim: it says it wrote, and the point");

        game = new FakeGame();
        before = game.Scenes[GPoseCamera];
        var follow = new CameraTracking(GPoseCamera, Track(CameraTrackMode.Follow, "j_kao"));
        Frame(follow, game, GPoseCamera, bones);
        Assertions.Check(Near(game.Scenes[GPoseCamera].Position, before.Position) && Near(game.Scenes[GPoseCamera].LookAt, before.LookAt),
            "follow: turning it on moves nothing");
        // The game puts the camera back each frame from its angles and distance.
        game.Scenes[GPoseCamera] = before;
        bones.Bones["j_kao"] = (new Vector3(1.5f, 1.25f, 0.5f), new Vector3(0, 0, 0));
        Frame(follow, game, GPoseCamera, bones);
        var shift = new Vector3(0.5f, -0.25f, 0.5f);
        Assertions.Check(Near(game.Scenes[GPoseCamera].Position, before.Position + shift) && Near(game.Scenes[GPoseCamera].LookAt, before.LookAt + shift),
            "follow: the camera and its look-at move as far as the bones moved on the actor");
        // The actor walks as a whole (its game object too): the game's own orbit already follows it, so the tracking adds nothing.
        game.Scenes[GPoseCamera] = before;
        bones.Bones["j_kao"] = (new Vector3(3, 1.5f, 2), new Vector3(2, 0, 2));
        bones.Orbit = (Alice, new Vector3(2, 0, 2));
        Frame(follow, game, GPoseCamera, bones);
        Assertions.Check(Near(game.Scenes[GPoseCamera].Position, before.Position) && Near(game.Scenes[GPoseCamera].LookAt, before.LookAt),
            "follow: the actor's own move isn't counted twice");
        Assertions.Check(CameraTrackMaths.Follow(before, new Vector3(float.NaN, 0, 0)) == null, "follow: a shift that isn't finite gives nothing");
    }

    static void NothingWritten()
    {
        var game = new FakeGame();
        var bones = new FakeBones();
        bones.Bones["j_kao"] = (new Vector3(0, 1.6f, -2), new Vector3(0, 0, 0));
        var follow = new CameraTracking(GPoseCamera, Track(CameraTrackMode.Follow, "j_kao"));
        Frame(follow, game, GPoseCamera, bones);
        var before = game.Scenes[GPoseCamera];
        game.SceneWrites.Clear();

        Assertions.Check(Frame(follow, game, OtherCamera, bones) == CameraTrackStep.Other && game.SceneWrites.Count == 0, "other: another camera sharing the update isn't touched");
        game.ActiveCamera = OtherCamera;
        Assertions.Check(Frame(follow, game, GPoseCamera, bones) == CameraTrackStep.Other && game.SceneWrites.Count == 0, "other: the camera while it isn't the active one isn't touched");
        game.ActiveCamera = GPoseCamera;

        bones.Bones.Clear();
        Assertions.Check(Frame(follow, game, GPoseCamera, bones) == CameraTrackStep.Unread && game.SceneWrites.Count == 0 && !follow.Wrote && follow.Point == null,
            "unread: no bone reads (a redraw): nothing written, no shift, no point");
        bones.Bones["j_kao"] = (new Vector3(1, 1.6f, -2), new Vector3(0, 0, 0));
        Frame(follow, game, GPoseCamera, bones);
        Assertions.Check(Near(game.Scenes[GPoseCamera].Position, before.Position + Vector3.UnitX), "unread: once it reads again it follows from where tracking began");

        game.Scenes[GPoseCamera] = before;
        game.SceneWrites.Clear();
        bones.Bones["j_kao"] = (before.Position, Vector3.Zero);
        var aim = new CameraTracking(GPoseCamera, Track(CameraTrackMode.Aim, "j_kao"));
        Assertions.Check(Frame(aim, game, GPoseCamera, bones) == CameraTrackStep.Unread && game.SceneWrites.Count == 0,
            "aim: a point at the camera gives no direction: nothing written");
        bones.Bones["j_kao"] = (before.Position + new Vector3(0, 0, CameraTrackMaths.MinAim * 2), Vector3.Zero);
        Assertions.Check(Frame(aim, game, GPoseCamera, bones) == CameraTrackStep.Wrote, "aim: a point just past the limit is aimed at");

        game.SceneWrites.Clear();
        bones.Gone = true;
        Assertions.Check(Frame(aim, game, GPoseCamera, bones) == CameraTrackStep.Gone && game.SceneWrites.Count == 0 && !aim.Wrote,
            "gone: an actor no longer tracked writes nothing and is reported");
    }

    static void SampledNotInUpdate()
    {
        var game = new FakeGame();
        var bones = new FakeBones();
        bones.Bones["j_kao"] = (new Vector3(1, 1.5f, 0), Vector3.Zero);
        var aim = new CameraTracking(GPoseCamera, Track(CameraTrackMode.Aim, "j_kao"));
        Assertions.Check(aim.After(game, GPoseCamera, bones) == CameraTrackStep.Unread && game.SceneWrites.Count == 0, "sample: before any sample the update writes nothing");
        aim.Sample(bones);
        var reads = bones.Reads;
        Assertions.Check(aim.After(game, GPoseCamera, bones) == CameraTrackStep.Wrote && bones.Reads == reads && Near(game.Scenes[GPoseCamera].LookAt, new Vector3(1, 1.5f, 0)),
            "sample: the update aims at the point sampled after the writer, reading no bone itself");
        bones.Bones["j_kao"] = (new Vector3(2, 1.5f, 0), Vector3.Zero);
        aim.After(game, GPoseCamera, bones);
        Assertions.Check(Near(game.Scenes[GPoseCamera].LookAt, new Vector3(1, 1.5f, 0)) && bones.Reads == reads, "sample: a bone moved since shows at the next sample, not before");
        bones.Bones.Clear();
        aim.Sample(bones);
        game.SceneWrites.Clear();
        Assertions.Check(aim.After(game, GPoseCamera, bones) == CameraTrackStep.Unread && game.SceneWrites.Count == 0 && aim.Point == null,
            "sample: one that reads nothing leaves nothing for the update (no stale point)");
    }

    static void AimStraightUp()
    {
        var scene = new CameraScene(new Vector3(0, 1.6f, -6), new Vector3(0, 1.6f, 0), Vector3.UnitY);
        Assertions.Check(CameraTrackMaths.Aim(scene, scene.Position + new Vector3(0, 5, 0)) == null && CameraTrackMaths.Aim(scene, scene.Position - new Vector3(0, 3, 0)) == null,
            "aim: a point straight above or below the camera, along its up vector, writes nothing");
        Assertions.Check(CameraTrackMaths.Aim(scene, scene.Position + new Vector3(0.01f, 5, 0)) == null, "aim: one within the limit of straight up writes nothing");
        Assertions.Check(CameraTrackMaths.Aim(scene, scene.Position + new Vector3(0.1f, 5, 0)) is { } steep && steep.Up == Vector3.UnitY,
            "aim: a steep look short of the limit is aimed at, the game's up kept");
        Assertions.Check(CameraTrackMaths.Aim(scene with { Up = new Vector3(0, 2, 0) }, scene.Position + new Vector3(0.01f, 5, 0)) == null &&
                         CameraTrackMaths.Aim(scene with { Up = new Vector3(0, 2, 0) }, scene.Position + new Vector3(0.1f, 5, 0)) != null,
            "aim: the limit is the same for an up vector that isn't one long");
        Assertions.Check(CameraTrackMaths.Aim(scene with { Up = Vector3.Zero }, new Vector3(1, 1.5f, 0)) == null &&
                         CameraTrackMaths.Aim(scene with { Up = new Vector3(float.NaN, 1, 0) }, new Vector3(1, 1.5f, 0)) == null,
            "aim: an up vector that is no direction writes nothing");
    }

    static void FollowOrbitTarget()
    {
        var game = new FakeGame();
        var bones = new FakeBones { Orbit = (Bob, new Vector3(5, 0, 5)) };
        bones.Bones["j_kao"] = (new Vector3(1, 1.5f, 0), Vector3.Zero);
        var before = game.Scenes[GPoseCamera];
        var follow = new CameraTracking(GPoseCamera, Track(CameraTrackMode.Follow, "j_kao"));
        Frame(follow, game, GPoseCamera, bones);
        Assertions.Check(Near(game.Scenes[GPoseCamera].Position, before.Position), "orbit: turning it on moves nothing");
        game.Scenes[GPoseCamera] = before;
        // Alice, tracked, moved as a whole (the Actor tab); the camera orbits Bob, so the game's orbit doesn't follow her.
        bones.Bones["j_kao"] = (new Vector3(3, 1.5f, 2), new Vector3(2, 0, 2));
        Frame(follow, game, GPoseCamera, bones);
        Assertions.Check(Near(game.Scenes[GPoseCamera].Position, before.Position + new Vector3(2, 0, 2)) && Near(game.Scenes[GPoseCamera].LookAt, before.LookAt + new Vector3(2, 0, 2)),
            "orbit: the tracked actor moved as a whole, not the one orbited: the camera moves with her");
        game.Scenes[GPoseCamera] = before with { Position = before.Position + Vector3.UnitX, LookAt = before.LookAt + Vector3.UnitX };
        bones.Orbit = (Bob, new Vector3(6, 0, 5));
        Frame(follow, game, GPoseCamera, bones);
        Assertions.Check(Near(game.Scenes[GPoseCamera].Position, before.Position + new Vector3(2, 0, 2)),
            "orbit: the orbited actor's own move, which the game's orbit already applies, is taken off once");

        var same = new FakeGame();
        var mine = new FakeBones { Orbit = (Alice, Vector3.Zero) };
        mine.Bones["j_kao"] = (new Vector3(1, 1.5f, 0), Vector3.Zero);
        var sameBefore = same.Scenes[GPoseCamera];
        var own = new CameraTracking(GPoseCamera, Track(CameraTrackMode.Follow, "j_kao"));
        Frame(own, same, GPoseCamera, mine);
        same.Scenes[GPoseCamera] = sameBefore;
        // She walks: her game object moves with her, and the game's orbit follows it.
        mine.Bones["j_kao"] = (new Vector3(3, 1.5f, 2), new Vector3(2, 0, 2));
        mine.Orbit = (Alice, new Vector3(2, 0, 2));
        Frame(own, same, GPoseCamera, mine);
        Assertions.Check(same.Scenes[GPoseCamera] == sameBefore, "orbit: the tracked actor is the one orbited and walks: her move isn't counted twice");
        // The Actor tab moves only her drawn skeleton: the game's orbit stays, so the camera moves with her.
        mine.Bones["j_kao"] = (new Vector3(4, 1.5f, 2), new Vector3(3, 0, 2));
        Frame(own, same, GPoseCamera, mine);
        Assertions.Check(Near(same.Scenes[GPoseCamera].Position, sameBefore.Position + Vector3.UnitX),
            "orbit: the orbited actor moved by the Actor tab (her game object stays): the camera moves with her");

        game.Scenes[GPoseCamera] = before;
        game.SceneWrites.Clear();
        bones.Orbit = null;
        Assertions.Check(Frame(follow, game, GPoseCamera, bones) == CameraTrackStep.Unread && game.SceneWrites.Count == 0 && follow.Point != null,
            "orbit: no tracked actor orbited: Follow writes nothing that frame");
        bones.Orbit = (Bob, new Vector3(float.NaN, 0, 0));
        Assertions.Check(Frame(follow, game, GPoseCamera, bones) == CameraTrackStep.Unread && game.SceneWrites.Count == 0, "orbit: an orbited place that isn't finite: nothing written");
        var aim = new CameraTracking(GPoseCamera, Track(CameraTrackMode.Aim, "j_kao"));
        bones.Orbit = null;
        Assertions.Check(Frame(aim, game, GPoseCamera, bones) == CameraTrackStep.Wrote, "orbit: Aim needs no orbited actor");
    }

    static void RestAcrossSwitches()
    {
        var game = new FakeGame();
        var baseline = new CameraBaseline(game);
        baseline.Take();
        var hooks = new FakeHooks();
        var bones = new FakeBones();
        bones.Bones["j_kao"] = (new Vector3(1, 1.5f, 0), Vector3.Zero);
        var control = new CameraControl(game, baseline, hooks, bones);
        var list = new CameraList(control);
        var before = game.Scenes[GPoseCamera];

        // The game's update: its own view again, then the tracking.
        CameraScene Update(bool sample = true)
        {
            game.Scenes[GPoseCamera] = before;
            if (sample)
                hooks.Plan.Tracking!.Sample(bones);
            hooks.Plan.Tracking!.After(game, GPoseCamera, bones);
            return game.Scenes[GPoseCamera];
        }

        list.Edit(camera => camera.SetTracking(Track(CameraTrackMode.Follow, "j_kao")));
        var a = list.Current;
        Update();
        bones.Bones["j_kao"] = (new Vector3(1.5f, 1.5f, 0), Vector3.Zero);
        var shift = new Vector3(0.5f, 0, 0);
        Assertions.Check(Near(Update().Position, before.Position + shift), "rest: Follow shifts as the bone moved on camera A");
        list.Create();
        Assertions.Check(list.Current != a && hooks.Plan.Tracking == null && a.TrackRest is { } kept && Near(kept, new Vector3(1, 1.5f, 0)),
            "rest: a switch to another camera saves A's offset with it");
        list.Select(a.Id);
        Assertions.Check(Near(Update(sample: false).Position, before.Position + shift),
            "rest: switched back, A keeps its framing from the first update (sampled when made, its offset kept)");
        list.Select(0);
        list.Select(a.Id);
        Assertions.Check(Near(Update().Position, before.Position + shift), "rest: through the default camera too");
        list.Edit(camera => camera.SetTracking(null));
        list.Edit(camera => camera.SetTracking(Track(CameraTrackMode.Follow, "j_kao")));
        Assertions.Check(Near(Update().Position, before.Position), "rest: tracking turned off and on takes a new offset");
    }

    static void PlanAndRefusals()
    {
        var (_, hooks, control, _) = Fixture();
        Assertions.Check(control.SetTracking(Track(CameraTrackMode.None, "j_kao")) == null && control.Setup.Track != null && !hooks.UpdateOn && hooks.Plan.Tracking == null,
            "plan: bones kept with mode None turn nothing on");
        Assertions.Check(control.Changed(CameraProperty.Tracking), "plan: the tracking shows as changed");
        Assertions.Check(control.SetTracking(Track(CameraTrackMode.Aim, "j_kao")) == null && hooks.UpdateOn && hooks.Plan.Tracking is { Track.Mode: CameraTrackMode.Aim },
            "plan: Aim turns the update hook on");
        var running = hooks.Plan.Tracking;
        control.SetOffset(new Vector3(0, 0.1f, 0));
        Assertions.Check(ReferenceEquals(hooks.Plan.Tracking, running), "plan: another setting keeps the same tracking (Follow keeps where it began)");
        Assertions.Check(control.SetTracking(Track(CameraTrackMode.Aim, "j_kao")) == null && ReferenceEquals(hooks.Plan.Tracking, running),
            "plan: the same bones in a new list are the same tracking");
        control.SetTracking(Track(CameraTrackMode.Follow, "j_kao"));
        Assertions.Check(hooks.Plan.Tracking is { Track.Mode: CameraTrackMode.Follow } follow && !ReferenceEquals(follow, running), "plan: a new mode is a new tracking");
        control.SetOffset(Vector3.Zero);
        Assertions.Check(hooks.UpdateOn, "plan: the tracking alone holds the update hook on");
        Assertions.Check(control.Reset(CameraProperty.Tracking) == null && control.Setup.Track == null && !hooks.UpdateOn && hooks.Plan.Tracking == null,
            "plan: a reset drops it and lets the hook go");

        Assertions.Check(control.SetTracking(Track(CameraTrackMode.Aim)) is { } none && none.Contains("no bones") && control.Setup.Track == null, "refused: no bones");
        Assertions.Check(control.SetTracking(Track(CameraTrackMode.Aim, [.. Enumerable.Range(0, CameraTrack.MaxBones + 1).Select(i => $"j_{i}")])) != null,
            "refused: more bones than the limit");
        Assertions.Check(control.SetTracking(Track(CameraTrackMode.Aim, " ")) != null && control.SetTracking(Track((CameraTrackMode)7, "j_kao")) != null,
            "refused: an empty bone name, an unknown mode");

        control.SetTracking(Track(CameraTrackMode.Follow, "j_kao"));
        var view = new CameraView(new Vector2(0.5f, -0.2f), Vector2.Zero, 6, 0, 0);
        Assertions.Check(control.Fly(new CameraSetup { Track = Track(CameraTrackMode.Aim, "j_kao") }, view, new FreeState(new FreePose(Vector3.Zero, 0, 0), 2, false, true)) == null &&
                         control.Setup.Track == null && hooks.Plan.Tracking == null, "free: a free camera flies without tracking");
        Assertions.Check(control.SetTracking(Track(CameraTrackMode.Aim, "j_kao")) == CameraControl.NotForFree && control.Setup.Track == null,
            "free: tracking is refused while a free camera flies");
        Assertions.Check(control.SetTracking(null) == null, "free: dropping it is taken");
    }

    static void GoneAndUndo()
    {
        var (_, hooks, control, list) = Fixture();
        list.Edit(camera => camera.SetTracking(Track(CameraTrackMode.Aim, "j_kao", "j_kubi")));
        list.Commit();
        var a = list.Current;
        Assertions.Check(list.Undo() == null && control.Setup.Track == null && !hooks.UpdateOn, "undo: the tracking set is one step, undone");
        Assertions.Check(list.Redo() == null && control.Setup.Track == Track(CameraTrackMode.Aim, "j_kao", "j_kubi") && hooks.UpdateOn, "undo: and redone");
        list.Edit(camera => camera.SetTracking(Track(CameraTrackMode.Aim, "j_kao", "j_kubi")));
        list.Commit();
        Assertions.Check(list.History.UndoCount(a.Id) == 1, "undo: the same bones again make no step");
        list.Edit(camera => camera.SetTracking(Track(CameraTrackMode.Follow, "j_kao", "j_kubi")));
        list.Commit();
        list.Create();
        var b = list.Current;
        list.Edit(camera => camera.SetTracking(new CameraTrack(CameraTrackMode.Aim, Bob, ["j_kao"])));
        list.Edit(camera => camera.SetOrbit(Alice));
        list.Select(a.Id);

        Assertions.Check(list.OrbitGone(Alice.ObjectIndex, 0xDEAD) == 0 && control.Setup.Track != null, "gone: another actor at the index takes nothing off");
        Assertions.Check(list.OrbitGone(Alice.ObjectIndex) == 2, "gone: the camera tracking her and the one orbiting her");
        Assertions.Check(control.Setup.Track == null && a.Setup.Track == null && hooks.Plan.Tracking == null && !hooks.UpdateOn, "gone: the current one's tracking at once, the hook off");
        Assertions.Check(b.Setup.Orbit == null && b.Setup.Track?.Actor == Bob, "gone: Bob's tracking stays on the other camera");
        Assertions.Check(list.Note is { } note && note.Contains($"{a.Name} no longer tracks bones") && note.Contains($"{b.Name} orbits"), "gone: the note names both");
        Assertions.Check(list.Undo() == null && control.Setup.Track == null && list.Undo() == null && control.Setup.Track == null,
            "gone: no undo step brings the actor's tracking back");
    }

    static void ListRecordAndLoad()
    {
        var (_, hooks, control, list) = Fixture();
        list.Edit(camera => camera.SetTracking(Track(CameraTrackMode.Follow, "j_kao", "j_te_r")));
        var hero = new CameraOrbitLink(true, "Hero");
        var record = list.RecordCurrent("Close", actor => actor == Alice ? hero : null, CameraAnchor.None, Vector3.Zero);
        Assertions.Check(record?.Track == new CameraTrackLink(CameraTrackMode.Follow, hero, ["j_kao", "j_te_r"]) && record.Setup.Track == null,
            "list: the current camera's record names the tracked actor by link");
        Assertions.Check(list.RecordCurrent("Close", _ => null, CameraAnchor.None, Vector3.Zero)?.Track == null, "list: an actor it can't name leaves the tracking out");
        Assertions.Check(list.Load(record!, null, null, Bob) == null && control.Setup.Track == new CameraTrack(CameraTrackMode.Follow, Bob, ["j_kao", "j_te_r"]) &&
                         hooks.Plan.Tracking is { Track.Actor: var bob } && bob == Bob, "list: loaded onto the actor found, the hook tracking it");
        Assertions.Check(list.Load(record!, null, null) == null && control.Setup.Track == null && hooks.Plan.Tracking == null, "list: loaded with no actor, it tracks nothing");
    }

    static void Records()
    {
        var setup = new CameraSetup(new Vector3(0, 0.1f, 0), null, false, false, false, false, Alice, Track(CameraTrackMode.Follow, "j_kao", "j_te_r"));
        var view = new CameraView(new Vector2(0.5f, -0.2f), Vector2.Zero, 3, 0, 0);
        var link = new CameraTrackLink(CameraTrackMode.Follow, new CameraOrbitLink(true, "Hero"), ["j_kao", "j_te_r"]);
        var record = CameraRecords.From(CameraKind.Game, "Close", setup, view, default, null, CameraAnchor.None, Vector3.Zero, link);
        Assertions.Check(record.Setup.Track == null && record.Track == link, "record: the tracking by actor link, none left in the setup");
        var json = CameraRecords.Write(record);
        var back = CameraRecords.Read(JsonNode.Parse(json.ToJsonString()), out var problem);
        Assertions.Check(back is { } read && read.Track == link && problem == null, $"record: written and read back the same ({problem})");
        Assertions.Check(CameraRecords.Place(back!, null, null, Bob) is { Setup.Track: { } placed } && placed == new CameraTrack(CameraTrackMode.Follow, Bob, ["j_kao", "j_te_r"]),
            "record: placed onto the actor found");
        Assertions.Check(CameraRecords.Place(back!, null) is { Setup.Track: null }, "record: no actor found, no tracking");
        Assertions.Check(CameraRecords.From(CameraKind.Free, "Fly", setup, view, default, null, CameraAnchor.None, Vector3.Zero, link).Track == null,
            "record: a free camera keeps none");

        var old = CameraRecords.Write(record with { Track = null });
        old["Setup"]!.AsObject().Remove("Track");
        Assertions.Check(CameraRecords.Read(old, out var oldProblem) is { Track: null } && oldProblem == null, "record: an older file without Track reads");

        static JsonObject Tampered(JsonObject json, Action<JsonObject> change)
        {
            var copy = JsonNode.Parse(json.ToJsonString())!.AsObject();
            change(copy["Setup"]!["Track"]!.AsObject());
            return copy;
        }
        Assertions.Check(CameraRecords.Read(Tampered(json, track => track["Mode"] = "Orbit"), out var badMode) == null && badMode!.Contains("mode"), "record: an unknown mode is refused");
        Assertions.Check(CameraRecords.Read(Tampered(json, track => track["Bones"] = new JsonArray()), out var noBones) == null && noBones!.Contains("no bones"),
            "record: no bones is refused");
        Assertions.Check(CameraRecords.Read(Tampered(json, track => track["Bones"] = new JsonArray("j_kao", "")), out _) == null, "record: an empty bone name is refused");
        Assertions.Check(CameraRecords.Read(Tampered(json, track => track["Actor"] = new JsonObject { ["You"] = false, ["Name"] = " " }), out _) == null,
            "record: a tracked actor without a name is refused");
        var bad = JsonNode.Parse(json.ToJsonString())!.AsObject();
        bad["Setup"]!["Track"] = "j_kao";
        Assertions.Check(CameraRecords.Read(bad, out _) == null, "record: tracking that isn't an object is refused");
    }
}
