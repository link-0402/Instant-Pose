using System.Numerics;
using InstantPose.Game;
using InstantPose.Tests.Support;
using static InstantPose.Tests.CameraScenarios;

namespace InstantPose.Tests;

/// <summary>
/// A locked game camera holding its view (<see cref="CameraHold"/>, <see cref="CameraControl.Hold"/>, <see cref="CameraList.SetLocked"/>) on the
/// fake game of <see cref="CameraScenarios"/>, with a game update that takes input (the mouse's turn, the wheel's zoom, a pan) and orbits as the
/// vault measured it. Each frame runs as the update hook does (the hold before, the game's update, the hold after, the offset). The held angles,
/// pan and distance survive input frames, the scene shown is the held one with no turned frame, an offset on it turns nothing; the hold comes
/// with the lock and a switch to a locked camera, and goes with the unlock, a switch away, a free camera, a cutscene and GPose's end; the
/// restore gives the camera GPose found; with no update hook to run it the lock still refuses edits and the list's note says the view isn't held.
/// </summary>
internal static class CameraHoldScenarios
{
    public static void Run()
    {
        Scenarios.Run(HeldAgainstInput);
        Scenarios.Run(HeldWithOffset);
        Scenarios.Run(HoldFollowsLockAndSwitch);
        Scenarios.Run(OthersOwnTheCamera);
        Scenarios.Run(NoUpdateHook);
    }

    /// <summary>The update hook can't run (what keeps a free camera from flying): the lock is taken, edits refused, nothing held, and the note says so.</summary>
    static void NoUpdateHook()
    {
        var (_, _, hooks, control, list) = Fixture();
        hooks.Problem = "The free camera is unavailable.";
        list.Create();
        var camera = list.Current;
        Assertions.Check(list.SetLocked(camera.Id, true) == null && camera.Locked && control.Held == null && hooks.Plan.Hold == null &&
                         list.Note == CameraControl.HoldUnavailable, "no hook: locked, nothing held, the note says the mouse and keys still move it");
        Assertions.Check(list.Edit(edit => edit.SetRoll(1)) == CameraList.LockedRefused, "no hook: edits still refused");
        list.Select(0);
        Assertions.Check(list.Note == null, "no hook: the default camera, no note");
        list.Select(camera.Id);
        Assertions.Check(control.Held == null && list.Note == CameraControl.HoldUnavailable, "no hook: back on it, the note again");
        hooks.Problem = null;
        list.Select(0);
        list.Select(camera.Id);
        Assertions.Check(control.Held != null && list.Note == null, "no hook: once the hook runs, a switch to it holds it");
    }

    private const float Tolerance = 1e-4f;

    private static readonly Vector3 Centre = new(0, 1.6f, 0);

    private sealed class FakeHooks : ICameraSwitches
    {
        public CameraPlan Plan = CameraPlan.None;
        public bool UpdateOn;
        public string? Problem;

        public void Apply(CameraPlan plan)
        {
            Plan = plan;
            UpdateOn = plan.NeedsUpdate;
        }

        public string? FlightProblem => Problem;
    }

    private static (FakeGame Game, CameraBaseline Baseline, FakeHooks Hooks, CameraControl Control, CameraList List) Fixture()
    {
        var game = new FakeGame();
        var baseline = new CameraBaseline(game);
        baseline.Take();
        var hooks = new FakeHooks();
        var control = new CameraControl(game, baseline, hooks);
        var list = new CameraList(control);
        Frame(game, hooks);
        return (game, baseline, hooks, control, list);
    }

    /// <summary>The game's own view for its angles, pan and distance: round <see cref="Centre"/>, looking along yaw DirH - pi and pitch DirV.</summary>
    private static CameraScene Orbit(CameraValues values)
    {
        var look = CameraMaths.Axes(values.DirH, values.DirV).Forward;
        var position = Centre - look * values.Distance;
        return new CameraScene(position, position + CameraMaths.Axes(values.DirH + values.Pan.X, values.DirV + values.Pan.Y).Forward, Vector3.UnitY);
    }

    /// <summary>
    /// One frame as the update hook runs it: the hold's <c>Before</c>, the game's update (the input turns, zooms and pans, the eased distance goes
    /// to the distance, the view worked out by <see cref="Orbit"/>), the hold's <c>After</c>, then the offset turned by the angles.
    /// </summary>
    private static void Frame(FakeGame game, FakeHooks hooks, float turnH = 0, float turnV = 0, float zoom = 0, float pan = 0)
    {
        var plan = hooks.Plan;
        var ours = hooks.UpdateOn && plan.Camera == GPoseCamera && game.ActiveCamera == GPoseCamera;
        if (ours)
            plan.Hold?.Before(game, GPoseCamera);
        game.Change(GPoseCamera, values => values with
        {
            DirH = CameraMaths.Wrap(values.DirH + turnH),
            DirV = CameraMaths.Clamp(values.DirV + turnV, values.DirVMin, values.DirVMax),
            Distance = CameraMaths.Clamp(values.Distance + zoom, values.MinDistance, values.MaxDistance),
            InterpDistance = CameraMaths.Clamp(values.Distance + zoom, values.MinDistance, values.MaxDistance),
            Pan = values.Pan + new Vector2(pan, 0),
        });
        game.Scenes[GPoseCamera] = Orbit(game.Cameras[GPoseCamera]);
        if (ours)
            plan.Hold?.After(game, GPoseCamera);
        if (ours && plan.Moves)
        {
            var scene = game.Scenes[GPoseCamera];
            var turned = game.Cameras[GPoseCamera];
            var (position, lookAt) = CameraMaths.Place(scene.Position, scene.LookAt, plan.Offset, plan.Fixed, turned.DirH, turned.DirV);
            game.Scenes[GPoseCamera] = scene with { Position = position, LookAt = lookAt };
        }
    }

    private static bool Near(float a, float b) => MathF.Abs(a - b) < Tolerance;

    private static bool Near(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < Tolerance;

    private static bool Same(CameraScene a, CameraScene b) => Near(a.Position, b.Position) && Near(a.LookAt, b.LookAt);

    /// <summary>The game camera's angles, pan and distance are the view's.</summary>
    private static bool Holds(FakeGame game, CameraView view)
    {
        var now = game.Cameras[GPoseCamera];
        return Near(now.DirH, view.Angle.X) && Near(now.DirV, view.Angle.Y) && Near(now.Pan.X, view.Pan.X) && Near(now.Pan.Y, view.Pan.Y) &&
               Near(now.Distance, view.Distance) && Near(now.InterpDistance, view.Distance);
    }

    /// <summary>A game camera set to a view, framed, and locked: its view held.</summary>
    private static VirtualCamera Locked(FakeGame game, FakeHooks hooks, CameraList list)
    {
        list.Create();
        list.Edit(edit => edit.SetAngle(new Vector2(0.6f, -0.3f)));
        list.Edit(edit => edit.SetDistance(5));
        list.Commit();
        Frame(game, hooks);
        var camera = list.Current;
        list.SetLocked(camera.Id, true);
        return camera;
    }

    static void HeldAgainstInput()
    {
        var (game, baseline, hooks, control, list) = Fixture();
        var camera = Locked(game, hooks, list);
        Assertions.Check(control.Held is { } held && hooks.Plan.Hold == held && hooks.UpdateOn && held.View == camera.View,
            "held: the lock hands the update hook the camera's saved view");
        Frame(game, hooks);
        var shown = game.Scenes[GPoseCamera];

        Frame(game, hooks, turnH: 0.4f, turnV: 0.1f);
        Assertions.Check(Holds(game, camera.View) && Same(game.Scenes[GPoseCamera], shown), "held: a mouse turn is undone, the scene shown the held one");
        Frame(game, hooks, zoom: 3);
        Assertions.Check(Holds(game, camera.View) && Same(game.Scenes[GPoseCamera], shown), "held: a zoom is undone");
        Frame(game, hooks, pan: 0.2f);
        Assertions.Check(Holds(game, camera.View) && Same(game.Scenes[GPoseCamera], shown), "held: a pan is undone");
        for (var i = 0; i < 10; i++)
            Frame(game, hooks, turnH: 0.05f, turnV: -0.03f, zoom: 0.5f);
        Assertions.Check(Holds(game, camera.View) && Same(game.Scenes[GPoseCamera], shown) && hooks.Plan.Hold!.Undone == 13,
            "held: input held for many frames never shows a turned frame");
        Frame(game, hooks);
        Assertions.Check(Holds(game, camera.View) && Same(game.Scenes[GPoseCamera], shown) && hooks.Plan.Hold!.Undone == 13, "held: a still frame is the game's own, the same view");
        Assertions.Check(list.Saved(camera) == (camera.Setup, camera.View), "held: the camera's saved values stay");
        Assertions.Check((baseline.Touched & CameraHold.Fields) == CameraHold.Fields, "held: the fields it writes are touched");

        // Unlocked, the mouse turns it again.
        Assertions.Check(list.SetLocked(camera.Id, false) == null && control.Held == null && hooks.Plan.Hold == null && !hooks.UpdateOn, "unlocked: the hold goes");
        Frame(game, hooks, turnH: 0.4f);
        Assertions.Check(Near(game.Cameras[GPoseCamera].DirH, CameraMaths.Wrap(camera.View.Angle.X + 0.4f)) && !Same(game.Scenes[GPoseCamera], shown),
            "unlocked: a turn turns it");

        control.Clear();
        list.Clear();
        baseline.Restore("GPose ended");
        Assertions.Check(game.Cameras[GPoseCamera] == Found, "held: the restore gives the camera GPose found");
    }

    static void HeldWithOffset()
    {
        var (game, _, hooks, control, list) = Fixture();
        list.Create();
        list.Edit(edit => edit.SetAngle(new Vector2(-1.2f, -0.4f)));
        list.Edit(edit => edit.SetOffset(new Vector3(0.6f, 0.3f, -1)));
        list.Commit();
        Frame(game, hooks);
        var camera = list.Current;
        list.SetLocked(camera.Id, true);
        Frame(game, hooks);
        var shown = game.Scenes[GPoseCamera];
        var now = game.Cameras[GPoseCamera];
        Assertions.Check(Near(shown.Position, Orbit(now).Position + CameraMaths.ToWorld(camera.Setup.Offset, now.DirH, now.DirV)), "offset: on the held view as usual");
        Frame(game, hooks, turnH: 0.8f, turnV: 0.2f);
        Assertions.Check(Holds(game, camera.View) && Same(game.Scenes[GPoseCamera], shown) && control.Setup.Offset == camera.Setup.Offset,
            "offset: a turn of a locked camera with an offset moves nothing");
    }

    static void HoldFollowsLockAndSwitch()
    {
        var (game, _, hooks, control, list) = Fixture();
        var a = Locked(game, hooks, list);
        list.Create();
        var b = list.Current;
        Assertions.Check(control.Held == null && hooks.Plan.Hold == null, "switch: an unlocked camera holds nothing");
        Frame(game, hooks, turnH: 0.3f);
        Assertions.Check(Near(game.Cameras[GPoseCamera].DirH, CameraMaths.Wrap(a.View.Angle.X + 0.3f)), "switch: and the mouse turns it");
        Assertions.Check(list.Select(a.Id) == null && control.Held is { } back && back.View == a.View && hooks.Plan.Hold == back, "switch: back on the locked one, held again");
        Frame(game, hooks, turnH: 0.3f);
        Assertions.Check(Holds(game, a.View), "switch: its saved view, the turn undone");
        Assertions.Check(list.Select(0) == null && control.Held == null && hooks.Plan.Hold == null, "switch: the default camera holds nothing");
        list.Select(a.Id);
        Assertions.Check(list.CreateFree(1.5f, true) == null && control.Held == null && hooks.Plan.Hold == null && control.Flight != null,
            "switch: a free camera holds nothing");
        list.Select(a.Id);
        Assertions.Check(list.Delete(a.Id) == null && control.Held == null && hooks.Plan.Hold == null, "switch: the locked camera deleted, nothing held");
        Assertions.Check(list.Select(b.Id) == null && list.SetLocked(b.Id, true) == null && control.Held != null, "lock: locking the current one holds it");
        list.Select(0);
        Assertions.Check(list.SetLocked(b.Id, false) == null && control.Held == null, "lock: unlocking one that isn't current holds nothing");
        list.SetLocked(b.Id, true);
        Assertions.Check(control.Held == null, "lock: locking one that isn't current holds nothing yet");
        list.Select(b.Id);
        control.Clear();
        list.Clear();
        Assertions.Check(control.Held == null && hooks.Plan.Hold == null && !hooks.UpdateOn, "GPose end: the hold goes");
    }

    static void OthersOwnTheCamera()
    {
        var (game, _, hooks, control, list) = Fixture();
        var camera = Locked(game, hooks, list);
        var held = control.Held;
        Assertions.Check(control.StartCutscene(new CutsceneView()) == null && hooks.Plan.Hold == null && control.Held == held,
            "cutscene: it owns the camera, the hold out of the plan meanwhile");
        Frame(game, hooks, turnH: 0.5f);
        control.EndCutscene(true);
        Assertions.Check(hooks.Plan.Hold == held, "cutscene: ended, the hold back");
        Frame(game, hooks);
        Assertions.Check(Holds(game, camera.View), "cutscene: the saved view back");
        Assertions.Check(list.Fly(1.5f, true) == CameraList.LockedRefused && control.Flight == null && hooks.Plan.Hold == held, "fly: a locked camera doesn't fly, still held");
    }
}
