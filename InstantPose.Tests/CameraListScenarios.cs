using System.Numerics;
using InstantPose.Game;
using InstantPose.Tests.Support;
using static InstantPose.Tests.CameraScenarios;

namespace InstantPose.Tests;

/// <summary>
/// The camera list (<see cref="CameraList"/>) and the orbit hook's choice (<see cref="CameraOrbit"/>) on the fake game of
/// <see cref="CameraScenarios"/>: 20 switches between differently set cameras leave the game camera, the setup and the hooks' plan exactly as
/// the last camera alone would, and the restore gives the camera GPose found; a locked camera refuses edits and keeps its saved view; deleting
/// the current camera hands over to the default one; a switch in the middle of a drag; create, clone, cycle, rename and the ids; refusals; the
/// orbit only for our camera while active and only for an actor still there; an actor that goes takes the orbit off once.
/// </summary>
internal static class CameraListScenarios
{
    public static void Run()
    {
        Scenarios.Run(NoResidueOverSwitches);
        Scenarios.Run(EditOnDefaultMakesCamera);
        Scenarios.Run(LockRefusesEdits);
        Scenarios.Run(DeleteCurrentFallsBack);
        Scenarios.Run(DeleteAllKeepsDefault);
        Scenarios.Run(SwitchDuringEdit);
        Scenarios.Run(CreateCloneCycleRename);
        Scenarios.Run(ListRefusals);
        Scenarios.Run(OrbitChoice);
        Scenarios.Run(OrbitGoneOnce);
        Scenarios.Run(TakeRemoteWritesWhatDiffers);
        Scenarios.Run(FixUndoKeepsOffset);
    }

    /// <summary>Fixing takes the offset into the fixed position; undo gives the offset back and the camera unfixed, redo the fixed position alone.</summary>
    private static void FixUndoKeepsOffset()
    {
        var (game, _, _, control, list) = Fixture();
        var offset = new Vector3(0.5f, 0.25f, -1);
        list.Edit(camera => camera.SetOffset(offset));
        list.Commit();
        var shown = game.Scenes[GPoseCamera].Position + new Vector3(0, 0.1f, 0);
        Assertions.Check(list.Edit(camera => camera.FixHere(shown)) == null && control.Setup.Fixed == shown && control.Setup.Offset == Vector3.Zero,
            "fix: fixed where shown, the offset in it");
        list.Commit();
        Assertions.Check(list.Undo() == null && control.Setup.Fixed == null && control.Setup.Offset == offset, "fix: undo gives the offset back, unfixed");
        Assertions.Check(list.Redo() == null && control.Setup.Fixed == shown && control.Setup.Offset == Vector3.Zero, "fix: redo fixes it again, no offset");
    }

    /// <summary>
    /// Another member's values for the current camera (GPose Together): only the fields that differ written, the orbit kept this client's own,
    /// the values saved into the camera, no undo step; refused on the default camera and a locked one, with no write.
    /// </summary>
    private static void TakeRemoteWritesWhatDiffers()
    {
        var (game, _, _, control, list) = Fixture();
        Assertions.Check(list.TakeRemote(default, default, default) != null && game.Writes.Count == 0, "the default camera takes nothing");
        list.Edit(camera => camera.SetOrbit(Alice));
        list.Commit();
        var camera = list.Current;
        var undo = list.History.UndoCount(camera.Id);
        var (setup, view) = list.Saved(camera)!.Value;
        var writes = game.Writes.Count;
        Assertions.Check(list.TakeRemote(setup with { Orbit = null }, view with { Distance = view.Distance + 1 }, default) == null, "taken");
        Assertions.Check(game.Writes.Skip(writes).All(write => write.Fields == CameraFields.Distance) && game.Writes.Count - writes == 1,
            $"only the distance written ({string.Join(", ", game.Writes.Skip(writes).Select(write => write.Fields))})");
        Assertions.Check(Near(control.View!.Value.Distance, view.Distance + 1) && control.Setup.Orbit == Alice && camera.Setup.Orbit == Alice &&
                         Near(camera.View.Distance, view.Distance + 1),
            "the view follows, saved into the camera; the orbit stays this client's");
        Assertions.Check(list.History.UndoCount(camera.Id) == undo && !list.CanRedo, "no undo step");
        list.SetLocked(camera.Id, true);
        writes = game.Writes.Count;
        Assertions.Check(!list.TakesRemote && list.TakeRemote(setup, view, default) == CameraList.LockedRefused && game.Writes.Count == writes,
            "a locked camera refuses, with no write");
        control.Clear();
    }

    private const float Tolerance = 1e-5f;

    private static readonly ActorId Alice = new(201, 0xA000);
    private static readonly ActorId Bob = new(202, 0xB000);

    /// <summary>The hooks as the control drives them: each on while the last plan needs it.</summary>
    private sealed class FakeHooks : ICameraSwitches
    {
        public CameraPlan Plan = CameraPlan.None;
        public bool UpdateOn, CollisionOn, OrbitOn;

        public void Apply(CameraPlan plan)
        {
            Plan = plan;
            UpdateOn = plan.NeedsUpdate;
            CollisionOn = plan.NeedsCollision;
            OrbitOn = plan.NeedsOrbit;
        }
    }

    private static (FakeGame Game, CameraBaseline Baseline, FakeHooks Hooks, CameraControl Control, CameraList List) Fixture(bool take = true)
    {
        var game = new FakeGame();
        var baseline = new CameraBaseline(game);
        if (take)
            baseline.Take();
        var hooks = new FakeHooks();
        var control = new CameraControl(game, baseline, hooks);
        return (game, baseline, hooks, control, new CameraList(control));
    }

    private static CameraValues Now(FakeGame game) => game.Cameras[GPoseCamera];

    private static bool Near(float a, float b) => MathF.Abs(a - b) < Tolerance;

    private static bool Near(Vector2 a, Vector2 b) => Vector2.Distance(a, b) < Tolerance;

    private static bool Same(CameraValues a, CameraValues b) =>
        Near(a.Distance, b.Distance) && Near(a.InterpDistance, b.InterpDistance) && Near(a.MinDistance, b.MinDistance) && Near(a.MaxDistance, b.MaxDistance) &&
        Near(a.FoV, b.FoV) && Near(a.DirH, b.DirH) && Near(a.DirV, b.DirV) && Near(a.DirVMin, b.DirVMin) && Near(a.DirVMax, b.DirVMax) &&
        Near(a.Zoom, b.Zoom) && Near(a.Pan, b.Pan) && Near(a.Roll, b.Roll) && Near(a.Collide, b.Collide);

    /// <summary>A fresh camera set to <paramref name="setup"/> and <paramref name="view"/> through P5.2's setters alone: what the last camera of a switch run must equal.</summary>
    private static (FakeGame Game, FakeHooks Hooks, CameraControl Control) Oracle(CameraSetup setup, CameraView view)
    {
        var (game, _, hooks, control, _) = Fixture();
        control.SetDelimitDistance(setup.DelimitDistance);
        control.SetDelimitPitch(setup.DelimitPitch);
        control.SetPortrait(setup.Portrait);
        control.SetAngle(view.Angle);
        control.SetPan(view.Pan);
        control.SetDistance(view.Distance);
        control.SetZoom(view.Zoom);
        control.SetRoll(view.Roll);
        control.SetOffset(setup.Offset);
        control.SetFixed(setup.Fixed);
        control.SetCollision(!setup.NoCollision);
        control.SetOrbit(setup.Orbit);
        return (game, hooks, control);
    }

    static void NoResidueOverSwitches()
    {
        var (game, baseline, hooks, control, list) = Fixture();
        // A: an offset, the distance limits lifted and far out, collision off, an orbit, a roll.
        list.Create();
        var a = list.Current;
        list.Edit(camera => camera.SetDelimitDistance(true));
        list.Edit(camera => camera.SetDistance(300));
        list.Edit(camera => camera.SetOffset(new Vector3(0, 1, 0)));
        list.Edit(camera => camera.SetCollision(false));
        list.Edit(camera => camera.SetOrbit(Alice));
        list.Edit(camera => camera.SetRoll(0.3f));
        list.Edit(camera => camera.SetAngle(new Vector2(1, 0.2f)));
        // B: a fixed position, the pitch limits lifted and tilted past the game's, portrait, pan and FoV.
        list.Create();
        var b = list.Current;
        Assertions.Check(b.Setup.Orbit == null && b.Setup.Offset == Vector3.Zero && !b.Setup.NoCollision && !b.Setup.DelimitDistance,
            "switches: a new camera takes the view, none of the settings");
        list.Edit(camera => camera.SetFixed(new Vector3(1, 2, 3)));
        list.Edit(camera => camera.SetDelimitPitch(true));
        list.Edit(camera => camera.SetAngle(new Vector2(-2, 1.3f)));
        list.Edit(camera => camera.SetPortrait(true));
        list.Edit(camera => camera.SetPan(new Vector2(0.2f, -0.1f)));
        list.Edit(camera => camera.SetZoom(0.3f));
        list.Edit(camera => camera.SetOrbit(Bob));
        // C: only a distance.
        list.Create();
        var c = list.Current;
        list.Edit(camera => camera.SetDistance(4));
        Assertions.Check(list.Cameras.Count == 4 && a.Setup.NoCollision && a.Setup.Orbit == Alice && b.Setup.DelimitPitch && b.Setup.Portrait,
            "switches: leaving a camera saves its setup");

        VirtualCamera[] order = [a, b, list.Cameras[0], c, b, a, c, list.Cameras[0], a, b, c, a, list.Cameras[0], b, a, c, b, a, c, a];
        var matched = 0;
        foreach (var next in order)
        {
            // Frames on the camera before: the collision detour writes the collide distances; the game zooms and tilts within lifted limits.
            if (control.Setup.NoCollision)
                game.Change(GPoseCamera, values => values with { Collide = new Vector2(7.001f, 7.001f) });
            if (control.Setup.DelimitDistance)
                game.Change(GPoseCamera, values => values with { Distance = 250 });
            if (control.Setup.DelimitPitch)
                game.Change(GPoseCamera, values => values with { DirV = 1.45f });
            var taken = list.Select(next.Id) == null && list.Current == next;
            // After each switch, the camera alone: the default is the camera GPose found, a saved one what P5.2's setters give it on a fresh camera.
            var (expectGame, expectHooks, expectControl) = next.Kind == CameraKind.Default ? Oracle(default, default) : Oracle(next.Setup, next.View);
            var expected = next.Kind == CameraKind.Default ? Found : Now(expectGame);
            if (taken && Same(Now(game), expected) && control.Setup == expectControl.Setup && hooks.Plan == expectHooks.Plan &&
                hooks.UpdateOn == expectHooks.UpdateOn && hooks.CollisionOn == expectHooks.CollisionOn && hooks.OrbitOn == expectHooks.OrbitOn)
                matched++;
            else
                Assertions.Check(false, $"switches: switch {matched + 1}, to {next.Name}, leaves something of the camera before");
        }
        Assertions.Check(order.Length == 20 && matched == 20, "switches: after each of the twenty, the camera is the new one's alone");
        var last = order[^1];
        var (oracleGame, oracleHooks, oracleControl) = Oracle(last.Setup, last.View);
        Assertions.Check(Same(Now(game), Now(oracleGame)), "switches: the game camera is exactly the last camera's, nothing of the others left");
        Assertions.Check(control.Setup == oracleControl.Setup && control.Setup == last.Setup, "switches: the setup is the last camera's");
        Assertions.Check(hooks.Plan == oracleHooks.Plan && hooks.UpdateOn == oracleHooks.UpdateOn && hooks.CollisionOn == oracleHooks.CollisionOn &&
                         hooks.OrbitOn == oracleHooks.OrbitOn, "switches: the hooks' plan and hooks are the last camera's");
        Assertions.Check(hooks.Plan.Orbit == Alice && hooks.OrbitOn && hooks.CollisionOn && hooks.UpdateOn && Now(game).MaxDistance == 500 &&
                         Now(game).DirVMax == Found.DirVMax, "switches: A's orbit, collision off and offset on, B's pitch limits gone");

        // To the default: everything as GPose began.
        list.Select(0);
        Assertions.Check(Same(Now(game), Found) && control.Setup == default && !hooks.UpdateOn && !hooks.CollisionOn && !hooks.OrbitOn,
            "switches: the default camera is the camera GPose began with, nothing set, no hook");
        list.Select(b.Id);
        var (bGame, bHooks, bControl) = Oracle(b.Setup, b.View);
        Assertions.Check(Same(Now(game), Now(bGame)) && control.Setup == bControl.Setup && hooks.Plan == bHooks.Plan, "switches: B again is B alone");
        // Every write went through the baseline: GPose ends and the camera is as found.
        control.Clear();
        list.Clear();
        baseline.Restore("GPose ended");
        Assertions.Check(Now(game) == Found, "switches: the restore leaves the camera as GPose found it");
    }

    static void EditOnDefaultMakesCamera()
    {
        var (game, baseline, hooks, control, list) = Fixture();
        game.Change(GPoseCamera, values => values with { DirH = 1.1f, Distance = 8 });
        // A reset on the default camera: nothing to do, taken, no camera made.
        var writes = game.Writes.Count;
        Assertions.Check(list.Edit(camera => camera.ResetAll(), reset: true) == null && list.Edit(camera => camera.Reset(CameraProperty.Roll), reset: true) == null &&
                         list.Cameras.Count == 1 && list.Current.Kind == CameraKind.Default && game.Writes.Count == writes, "default: a reset does nothing and is taken");
        // The first edit makes one camera from the view and lands there.
        Assertions.Check(list.Edit(camera => camera.SetRoll(0.4f)) == null, "default: an edit is taken");
        var made = list.Current;
        Assertions.Check(list.Cameras.Count == 2 && made.Kind == CameraKind.Game && made.Id == 1, "default: it made exactly one camera, now current");
        Assertions.Check(Near(Now(game).Roll, 0.4f) && Near(Now(game).DirH, 1.1f) && Near(Now(game).Distance, 8), "default: the edit on the view it had");
        // The second edit lands on that same camera.
        Assertions.Check(list.Edit(camera => camera.SetOffset(Vector3.UnitY)) == null && list.Cameras.Count == 2 && list.Current == made &&
                         control.Setup.Offset == Vector3.UnitY && hooks.UpdateOn, "default: a second edit lands on the same camera");
        list.Select(0);
        Assertions.Check(control.Setup == default && Now(game).Roll == Found.Roll, "default: back on the default, nothing set");
        list.Select(made.Id);
        Assertions.Check(Near(Now(game).Roll, 0.4f) && control.Setup.Offset == Vector3.UnitY, "default: the new camera holds both edits");
        // From the default again, an edit makes another camera, not a change to the first.
        list.Select(0);
        Assertions.Check(list.Edit(camera => camera.SetDistance(5)) == null && list.Cameras.Count == 3 && list.Current.Id == 2 && Near(made.View.Distance, 8),
            "default: the next edit from the default makes a second camera");
        // An edit refused there takes its camera back, with no write.
        list.Select(0);
        writes = game.Writes.Count;
        Assertions.Check(list.Edit(camera => camera.SetDistance(float.NaN)) == CameraControl.NotFinite && list.Cameras.Count == 3 &&
                         list.Current.Kind == CameraKind.Default, "default: a refused edit leaves no camera");
        Assertions.Check(game.Writes.Count - writes == 1 && control.Setup == default, "default: and only the view it had written back, once");
        var (none, _, _, _, unset) = Fixture(take: false);
        Assertions.Check(unset.Edit(camera => camera.SetRoll(1)) == CameraControl.NoBaseline && unset.Cameras.Count == 1 && none.Writes.Count == 0,
            "default: without a baseline, refused, no camera");
        control.Clear();
        list.Clear();
        baseline.Restore("GPose ended");
        Assertions.Check(Now(game) == Found, "default: the restore leaves the camera as GPose found it");
    }

    static void LockRefusesEdits()
    {
        var (game, _, _, control, list) = Fixture();
        Assertions.Check(list.SetLocked(0, true) != null && !list.Cameras[0].Locked, "lock: the default camera can't be locked");
        list.Create();
        var a = list.Current;
        list.Edit(camera => camera.SetRoll(0.5f));
        list.Edit(camera => camera.SetAngle(new Vector2(0.7f, 0.1f)));
        Assertions.Check(list.SetLocked(a.Id, true) == null && a.Locked && Near(a.View.Roll, 0.5f) && Near(a.View.Angle.X, 0.7f), "lock: locking the current camera saves the view shown");
        var writes = game.Writes.Count;
        Assertions.Check(list.Edit(camera => camera.SetRoll(1)) == CameraList.LockedRefused && list.Edit(camera => camera.SetOffset(Vector3.One)) == CameraList.LockedRefused &&
                         list.Edit(camera => camera.ResetAll(), reset: true) == CameraList.LockedRefused, "lock: every edit refused, a reset too");
        Assertions.Check(game.Writes.Count == writes && Near(Now(game).Roll, 0.5f) && control.Setup.Offset == Vector3.Zero, "lock: and nothing written");
        // The user turns the game's camera while on the locked one: leaving keeps the locked view.
        game.Change(GPoseCamera, values => values with { DirH = 2 });
        list.Select(0);
        list.Select(a.Id);
        Assertions.Check(Near(Now(game).DirH, 0.7f) && Near(a.View.Angle.X, 0.7f), "lock: back on it, its saved view, not the turn made on it");
        Assertions.Check(list.SetLocked(a.Id, false) == null && list.Edit(camera => camera.SetRoll(1)) == null && Near(Now(game).Roll, 1), "lock: unlocked, edits are taken again");
        // Unlocked, a turn is saved on leaving.
        game.Change(GPoseCamera, values => values with { DirH = 2 });
        list.Select(0);
        Assertions.Check(Near(a.View.Angle.X, 2), "lock: unlocked, leaving saves the view shown");
    }

    static void DeleteCurrentFallsBack()
    {
        var (game, _, hooks, control, list) = Fixture();
        Assertions.Check(list.Delete(0) != null && list.Cameras.Count == 1, "delete: the default camera stays");
        list.Create();
        var a = list.Current;
        list.Edit(camera => camera.SetDelimitDistance(true));
        list.Edit(camera => camera.SetDistance(120));
        list.Edit(camera => camera.SetOffset(Vector3.One));
        list.Edit(camera => camera.SetOrbit(Alice));
        list.Create();
        var b = list.Current;
        list.Select(a.Id);
        Assertions.Check(list.Delete(a.Id) == null && list.Current == list.Cameras[0] && list.Cameras.Count == 2 && list.Find(a.Id) == null,
            "delete: the current camera goes and the default one takes over");
        Assertions.Check(Same(Now(game), Found) && control.Setup == default && !hooks.UpdateOn && !hooks.OrbitOn, "delete: with nothing of it left");
        Assertions.Check(list.Delete(b.Id) == null && list.Current == list.Cameras[0] && list.Cameras.Count == 1, "delete: one that isn't current just goes");
        Assertions.Check(list.Delete(b.Id) == CameraList.NoCamera, "delete: twice is refused");
    }

    /// <summary>A scene load's Replace (P8.3b, decision 2): every camera Instant Pose made goes, with its undo steps; the default camera stays and is current.</summary>
    static void DeleteAllKeepsDefault()
    {
        var (game, _, hooks, control, list) = Fixture();
        Assertions.Check(list.DeleteAll() == (0, null) && list.Cameras.Count == 1, "delete all: with only the default camera, nothing goes");
        list.Create();
        var a = list.Current;
        list.Edit(camera => camera.SetDistance(120));
        list.Edit(camera => camera.SetOrbit(Alice));
        list.Commit();
        list.CreateFree(5, true);
        list.Select(a.Id);
        Assertions.Check(list.DeleteAll() == (2, null) && list.Cameras.Count == 1 && list.Cameras[0].Kind == CameraKind.Default && list.Current == list.Cameras[0],
            "delete all: the cameras made go; the default camera stays, current");
        Assertions.Check(Same(Now(game), Found) && control.Setup == default && control.Flight == null && !hooks.UpdateOn && !hooks.OrbitOn,
            "delete all: nothing of the deleted cameras stays on the game camera");
        Assertions.Check(list.History.UndoCount(a.Id) == 0 && list.Find(a.Id) == null, "delete all: their undo steps go with them");
        list.Create();
        Assertions.Check(list.Current.Id > a.Id + 1, "delete all: ids are never used again");

        var (other, _, _, _, refused) = Fixture();
        refused.Create();
        other.ActiveCamera = OtherCamera;
        var (deleted, why) = refused.DeleteAll();
        Assertions.Check(deleted == 0 && why != null && refused.Cameras.Count == 2, $"delete all: refused while the camera can't be switched, nothing deleted ({why})");
    }

    static void SwitchDuringEdit()
    {
        var (game, _, _, control, list) = Fixture();
        list.Create();
        var a = list.Current;
        list.Create();
        var b = list.Current;
        list.Edit(camera => camera.SetDistance(3));
        list.Select(a.Id);
        // A drag on the angle: one frame on A, then a switch to B, then the drag's next frame.
        Assertions.Check(list.Edit(camera => camera.SetAngle(new Vector2(1, 0.1f))) == null, "edit: the drag's first frame is taken");
        Assertions.Check(list.Select(b.Id) == null && Near(a.View.Angle.X, 1) && Near(Now(game).Distance, 3), "edit: the switch saves A with the frame before it, B written");
        Assertions.Check(list.Edit(camera => camera.SetAngle(new Vector2(1.2f, 0.1f))) == null && Near(Now(game).DirH, 1.2f) && Near(a.View.Angle.X, 1),
            "edit: the frame after lands on B, A's saved view untouched");
        list.SetLocked(b.Id, true);
        list.Select(a.Id);
        list.Select(b.Id);
        Assertions.Check(list.Edit(camera => camera.SetAngle(new Vector2(2, 0.1f))) == CameraList.LockedRefused && Near(Now(game).DirH, 1.2f),
            "edit: onto a locked camera, the frame after is refused");
        Assertions.Check(control.Setup == b.Setup, "edit: the setup is B's");
    }

    static void CreateCloneCycleRename()
    {
        var (game, _, _, control, list) = Fixture();
        game.Change(GPoseCamera, values => values with { DirH = 1.1f, Distance = 9, Zoom = 0.1f });
        Assertions.Check(list.Create() == null && list.Current.Kind == CameraKind.Game && list.Current.Id == 1 && list.Current.Name == "Camera 1",
            "create: a game camera, id 1, named after it");
        Assertions.Check(Near(list.Current.View.Angle.X, 1.1f) && Near(list.Current.View.Distance, 9) && Near(list.Current.View.Zoom, 0.1f) &&
                         Near(Now(game).DirH, 1.1f) && Near(Now(game).Distance, 9), "create: from the view now, which stays");
        var a = list.Current;
        list.Edit(camera => camera.SetPortrait(true));
        list.Edit(camera => camera.SetOffset(new Vector3(0, 2, 0)));
        list.Edit(camera => camera.SetRoll(0.2f));
        list.Create();
        Assertions.Check(list.Current.Setup.Portrait && list.Current.Setup.Offset == Vector3.Zero && Near(list.Current.View.Roll, 0.2f) &&
                         Near(Now(game).Roll, CameraMaths.GameRoll(0.2f, true)), "create: portrait and the roll kept, the offset not");
        Assertions.Check(list.Clone(a.Id) == null && list.Current.Name == "Camera 1 copy" && list.Current.Setup == a.Setup && list.Current.View == a.View &&
                         !list.Current.Locked && control.Setup.Offset == new Vector3(0, 2, 0), "clone: a's values, made current");
        Assertions.Check(list.Clone(0) != null, "clone: the default camera holds nothing to copy");
        var ids = list.Cameras.Select(camera => camera.Id).ToArray();
        Assertions.Check(ids.SequenceEqual([0, 1, 2, 3]), "ids: in the order made");
        list.Select(0);
        list.Cycle(-1);
        Assertions.Check(list.Current.Id == 3, "cycle: before the default is the last");
        list.Cycle(1);
        Assertions.Check(list.Current.Id == 0, "cycle: after the last is the default");
        list.Cycle(1);
        Assertions.Check(list.Current.Id == 1, "cycle: then the first made");
        list.Delete(3);
        list.Create();
        Assertions.Check(list.Current.Id == 4, "ids: never used again");
        Assertions.Check(list.Rename(4, "  Close-up  ") == null && list.Current.Name == "Close-up", "rename: trimmed");
        Assertions.Check(list.Rename(4, new string('x', 40)) == null && list.Current.Name.Length == CameraList.MaxName, "rename: at most 32 characters");
        Assertions.Check(list.Rename(4, " ") == null && list.Current.Name == "Camera 4", "rename: empty gives Camera N back");
        Assertions.Check(list.Rename(0, "Mine") != null && list.Cameras[0].Name == CameraList.DefaultName, "rename: the default keeps its name");
        var writes = game.Writes.Count;
        list.Clear();
        Assertions.Check(list.Cameras.Count == 1 && list.Current == list.Cameras[0] && list.Note == null && game.Writes.Count == writes,
            "clear: only the default camera left, current, with no write");
    }

    static void ListRefusals()
    {
        var (game, _, _, _, list) = Fixture(take: false);
        Assertions.Check(list.Create() == CameraControl.NoBaseline && list.Cameras.Count == 1 && game.Writes.Count == 0, "refused: no camera made without a baseline");
        Assertions.Check(list.Select(7) == CameraList.NoCamera && list.Clone(7) == CameraList.NoCamera && list.Delete(7) == CameraList.NoCamera &&
                         list.Rename(7, "x") == CameraList.NoCamera && list.SetLocked(7, true) == CameraList.NoCamera, "refused: no such camera");

        var (other, _, _, control, list2) = Fixture();
        list2.Create();
        var a = list2.Current;
        list2.Edit(camera => camera.SetOffset(Vector3.One));
        other.ActiveCamera = OtherCamera;
        var writes = other.Writes.Count;
        Assertions.Check(list2.Select(0) == CameraControl.OtherCamera && list2.Current == a && list2.Create() == CameraControl.OtherCamera && list2.Cameras.Count == 2,
            "refused: another camera active, no switch and no new camera");
        Assertions.Check(other.Writes.Count == writes && control.Setup.Offset == Vector3.One, "refused: nothing written or dropped there");
    }

    static void OrbitChoice()
    {
        var plan = CameraPlan.None with { Camera = GPoseCamera, Orbit = Alice };
        var asked = 0;
        nint Resolve(ActorId actor)
        {
            asked++;
            return actor == Alice ? 0xA000 : 0;
        }
        Assertions.Check(plan.NeedsOrbit && !(plan with { Camera = 0 }).NeedsOrbit && !(plan with { Orbit = null }).NeedsOrbit, "orbit: the hook is needed for an orbit on a camera");
        Assertions.Check(CameraOrbit.Target(plan, GPoseCamera, GPoseCamera, Resolve) == (0xA000, false), "orbit: our camera, active, gets the actor");
        Assertions.Check(CameraOrbit.Target(plan, OtherCamera, GPoseCamera, Resolve) == (0, false), "orbit: another camera sharing the table gets the game's");
        Assertions.Check(CameraOrbit.Target(plan, GPoseCamera, OtherCamera, Resolve) == (0, false), "orbit: our camera while not the active one gets the game's");
        Assertions.Check(asked == 1, "orbit: the tracker is asked only for our camera");
        Assertions.Check(CameraOrbit.Target(plan with { Orbit = Bob }, GPoseCamera, GPoseCamera, Resolve) == (0, true), "orbit: an actor no longer there: the game's, and lost");
        Assertions.Check(CameraOrbit.Target(plan with { Orbit = null }, GPoseCamera, GPoseCamera, Resolve) == (0, false), "orbit: no orbit, the game's");
        Assertions.Check(CameraOrbit.Target(plan with { Camera = 0 }, 0, 0, Resolve) == (0, false), "orbit: no camera in the plan, the game's");
        Assertions.Check(asked == 2, "orbit: and not asked without an orbit");
    }

    static void OrbitGoneOnce()
    {
        var (_, _, hooks, control, list) = Fixture();
        list.Create();
        var a = list.Current;
        list.Edit(camera => camera.SetOrbit(Alice));
        list.Create();
        var b = list.Current;
        list.Edit(camera => camera.SetOrbit(Bob));
        list.Create();
        var c = list.Current;
        list.Edit(camera => camera.SetOrbit(Alice));
        Assertions.Check(hooks.OrbitOn && hooks.Plan.Orbit == Alice, "gone: the current camera orbits Alice");
        Assertions.Check(list.OrbitGone(Alice.ObjectIndex, 0xDEAD) == 0 && control.Setup.Orbit == Alice && list.Note == null, "gone: another actor at the index takes nothing off");
        Assertions.Check(list.OrbitGone(Alice.ObjectIndex) == 2, "gone: both cameras orbiting Alice lose her");
        Assertions.Check(control.Setup.Orbit == null && !hooks.OrbitOn && hooks.Plan.Orbit == null && a.Setup.Orbit == null && c.Setup.Orbit == null,
            "gone: the current one at once, the hook off, the saved one too");
        Assertions.Check(b.Setup.Orbit == Bob, "gone: Bob's orbit stays");
        var note = list.Note;
        Assertions.Check(note != null && note.Contains(a.Name) && note.Contains(c.Name) && !note.Contains(b.Name), "gone: a note names them");
        Assertions.Check(list.OrbitGone(Alice.ObjectIndex) == 0 && ReferenceEquals(list.Note, note), "gone: the second time takes nothing off, no new note");
        list.Select(a.Id);
        Assertions.Check(control.Setup.Orbit == null && !hooks.OrbitOn, "gone: switching back doesn't bring it back");
        Assertions.Check(list.Note == null, "gone: the note goes with the switch");
        Assertions.Check(list.OrbitGone(Bob.ObjectIndex, Bob.Address) == 1 && b.Setup.Orbit == null, "gone: by index and address, a saved camera's");
        // A new orbit on the camera is taken again.
        list.Select(b.Id);
        Assertions.Check(control.SetOrbit(Bob) == null && hooks.OrbitOn, "gone: Bob again on B");
    }
}
