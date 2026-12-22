using System.Numerics;
using InstantPose.Game;
using InstantPose.Tests.Support;
using static InstantPose.Tests.CameraScenarios;

namespace InstantPose.Tests;

/// <summary>
/// A game camera flown and returned as a game camera (<see cref="CameraList.Fly"/>, <see cref="CameraList.Leave"/>, <see cref="CameraPlacement"/>
/// and <see cref="CameraList.Tick"/>) on the fake game of <see cref="CameraScenarios"/>, with a game update that orbits: the camera put round a
/// centre along its angles at its distance, the pitch its view looks at off <c>DirV</c> by a gap that varies with <c>DirV</c> and the distance,
/// and pan turning the look. Each frame runs as the update hook does (the pitch limits held, the flight, the game's update, the placement or the
/// offset, the flight's view). The flown pose comes back within 1e-3 at a shallow pitch, a steep one (the pitch limits lifted on their own, and
/// held at the lifted ones past them with a note), with a fixed position, with pan, and in portrait with a roll; the default camera flies a new
/// camera; the whole flight is one undo step that puts the values from before back exactly; a camera left in flight or while settling settles
/// at the flown pose when it is current again; lock, undo and edits refused while it flies or settles; refusals.
/// </summary>
internal static class CameraFlyScenarios
{
    public static void Run()
    {
        Scenarios.Run(ShallowRoundTrip);
        Scenarios.Run(SteepPitchLiftsLimits);
        Scenarios.Run(FixedReturn);
        Scenarios.Run(PanReturn);
        Scenarios.Run(PortraitRollReturn);
        Scenarios.Run(DefaultFliesNewCamera);
        Scenarios.Run(UndoPutsBackExactly);
        Scenarios.Run(SwitchAwayAndBack);
        Scenarios.Run(RefusalsWhileFlown);
        Scenarios.Run(LimitsLiftedWhileSettling);
        Scenarios.Run(EasedDistanceSettles);
        Scenarios.Run(AimPlacesPositionOnly);
        Scenarios.Run(WaitsWhileCameraCantBeSet);
        Scenarios.Run(DeletedWhileFlown);
        Scenarios.Run(GPoseEndsWhileSettling);
        Scenarios.Run(CloneRefusedWhileFlown);
        Scenarios.Run(OrbitGoneWhileFlying);
    }

    private const float Tolerance = 1e-3f;

    /// <summary>The point the fake game orbits.</summary>
    private static readonly Vector3 Centre = new(0, 1.6f, 0);

    /// <summary>How the gap changes with <c>DirV</c>; a scenario may turn it round.</summary>
    private static float gapSlope = 0.05f;

    /// <summary>How far the game's eased distance goes toward the distance each update: 1 at once; a scenario may slow it.</summary>
    private static float ease = 1;

    /// <summary>The hooks as the control drives them, with the update hook's flight refusal settable.</summary>
    internal sealed class FakeHooks : ICameraSwitches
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

    internal static (FakeGame Game, FakeHooks Hooks, CameraControl Control, CameraList List) Fixture()
    {
        var (game, _, hooks, control, list) = WithBaseline();
        return (game, hooks, control, list);
    }

    private static (FakeGame Game, CameraBaseline Baseline, FakeHooks Hooks, CameraControl Control, CameraList List) WithBaseline()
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

    /// <summary>The gap between <c>DirV</c> and the pitch the game's view looks at, varying with <c>DirV</c> and the distance (the vault measured 0.046 to 0.21).</summary>
    private static float Gap(float dirV, float distance) => 0.1f + gapSlope * dirV + 0.004f * distance;

    private static Vector3 Forward(float yaw, float pitch) => new(MathF.Sin(yaw) * MathF.Cos(pitch), MathF.Sin(pitch), MathF.Cos(yaw) * MathF.Cos(pitch));

    /// <summary>The game's own view for its angles, pan and eased distance: round <see cref="Centre"/>, pan turning the look away from it.</summary>
    private static CameraScene Orbit(CameraValues values)
    {
        var pitch = values.DirV + Gap(values.DirV, values.InterpDistance);
        var position = Centre - Forward(values.DirH, pitch) * values.InterpDistance;
        return new CameraScene(position, position + Forward(values.DirH + values.Pan.X, pitch + values.Pan.Y), Vector3.UnitY);
    }

    /// <summary>
    /// One frame as the update hook runs it: the plan's pitch limits held and the flight's <c>Before</c>, the game's update (the mouse turns inside
    /// the limits, the eased distance goes toward the distance, the view worked out by <see cref="Orbit"/>), then the placement, or else the
    /// offset and fixed position, then the flight's <c>After</c>.
    /// </summary>
    internal static void Frame(FakeGame game, FakeHooks hooks, float turnH = 0, float turnV = 0)
    {
        var plan = hooks.Plan;
        var ours = hooks.UpdateOn && plan.Camera == GPoseCamera && game.ActiveCamera == GPoseCamera;
        if (ours && plan.Pitch is { } pitch)
            game.Change(GPoseCamera, values => values with { DirVMin = pitch.X, DirVMax = pitch.Y });
        if (ours)
            plan.Flight?.Before(game, GPoseCamera);
        game.Change(GPoseCamera, values => values with
        {
            DirH = CameraMaths.Wrap(values.DirH + turnH),
            DirV = CameraMaths.Clamp(values.DirV + turnV, values.DirVMin, values.DirVMax),
            InterpDistance = values.InterpDistance + (values.Distance - values.InterpDistance) * ease,
        });
        game.Scenes[GPoseCamera] = Orbit(game.Cameras[GPoseCamera]);
        if (ours && plan.Placement is { } placement)
            placement.After(game, GPoseCamera, plan.Fixed);
        else if (ours && plan.Moves)
        {
            var scene = game.Scenes[GPoseCamera];
            var turned = game.Cameras[GPoseCamera];
            var (position, lookAt) = CameraMaths.Place(scene.Position, scene.LookAt, plan.Offset, plan.Fixed, turned.DirH, turned.DirV);
            game.Scenes[GPoseCamera] = scene with { Position = position, LookAt = lookAt };
        }
        if (ours)
            plan.Flight?.After(game, GPoseCamera);
    }

    /// <summary>Framework ticks and frames until the current camera has settled back (or 60 frames), then two more. The frames it took.</summary>
    internal static int Settle(FakeGame game, FakeHooks hooks, CameraControl control, CameraList list)
    {
        var frames = 0;
        while (frames < 60 && (control.Placement != null || list.Current.FlownFrom != null))
        {
            list.Tick();
            Frame(game, hooks);
            frames++;
        }
        for (var i = 0; i < 2; i++)
        {
            list.Tick();
            Frame(game, hooks);
        }
        return frames;
    }

    /// <summary>A little flight: the keys and the mouse, a frame each.</summary>
    private static void Fly(FakeGame game, FakeHooks hooks, CameraControl control, int frames = 10)
    {
        for (var i = 0; i < frames; i++)
        {
            control.Flight!.Step(new FreeInput(1, 0.5f, 0.2f), 2, 0.1f);
            Frame(game, hooks, turnH: 0.03f, turnV: -0.02f);
        }
    }

    /// <summary>The view the game shows now, as a pose.</summary>
    private static FreePose Shown(FakeGame game)
    {
        var scene = game.Scenes[GPoseCamera];
        return FreeCameraMotion.From(scene.Position, scene.LookAt);
    }

    private static bool Near(float a, float b, float tolerance = Tolerance) => MathF.Abs(a - b) < tolerance;

    private static bool Near(Vector3 a, Vector3 b, float tolerance = Tolerance) => Vector3.Distance(a, b) < tolerance;

    /// <summary>The view shown is at the pose: its position, yaw and pitch within <see cref="Tolerance"/>.</summary>
    internal static bool At(FakeGame game, FreePose pose, float pitchTolerance = Tolerance)
    {
        var shown = Shown(game);
        return Near(shown.Position, pose.Position) && Near(CameraMaths.Wrap(shown.Yaw - pose.Yaw), 0) && Near(shown.Pitch, pose.Pitch, pitchTolerance);
    }

    static void ShallowRoundTrip()
    {
        var (game, hooks, control, list) = Fixture();
        list.Create();
        var camera = list.Current;
        list.Edit(edit => edit.SetAngle(new Vector2(0.4f, -0.2f)));
        list.Edit(edit => edit.SetDistance(5));
        list.Commit();
        Frame(game, hooks);
        var before = list.Saved(camera)!.Value;
        var steps = list.History.UndoCount(camera.Id);

        // A flight that goes nowhere comes back with no offset.
        Assertions.Check(list.Fly(1.5f, true) == null && list.Flying && control.Flight != null && camera.Kind == CameraKind.Game && list.Cameras.Count == 2,
            "round trip: the camera flies and stays a game camera");
        Frame(game, hooks);
        Assertions.Check(list.Leave() == null && !list.Flying && control.Flight == null && control.Placement != null, "round trip: Leave returns it");
        Settle(game, hooks, control, list);
        Assertions.Check(Near(control.Setup.Offset, Vector3.Zero) && list.History.UndoCount(camera.Id) == steps, "round trip: no flight, no offset and no step");

        Assertions.Check(list.Fly(1.5f, true) == null && list.Flying, "round trip: flying again");
        Fly(game, hooks, control);
        Assertions.Check(list.Saved(camera) == (before.Setup, before.View) && camera.Setup == before.Setup, "round trip: in flight the camera's values stay those from before");
        var target = control.Flight!.Pose;
        Assertions.Check(list.Leave() == null && control.Placement != null && list.EditRefusal == CameraList.SettlingRefused, "round trip: returning, it settles");
        var frames = Settle(game, hooks, control, list);
        Assertions.Check(frames <= CameraPlacement.MaxFrames + 1, $"round trip: settled in {frames} frames");
        Assertions.Check(control.Placement == null && camera.FlownFrom == null && camera.PlaceAt == null && list.EditRefusal == null && camera.Kind == CameraKind.Game,
            "round trip: settled, a game camera again");
        Assertions.Check(At(game, target), "round trip: the view is the flown pose, position and look");
        Assertions.Check(control.Setup.Offset != Vector3.Zero && control.Setup with { Offset = Vector3.Zero } == before.Setup,
            "round trip: the move is in the offset, nothing else of the setup changed");
        Assertions.Check(list.History.UndoCount(camera.Id) == steps + 1 && list.CanUndo, "round trip: the flight is one undo step");
        // The offset kept is the placement's in the camera's own axes: turned by the angles now, the move from the game's view to the pose.
        var now = game.Cameras[GPoseCamera];
        Assertions.Check(Near(CameraMaths.ToWorld(control.Setup.Offset, now.DirH, now.DirV), target.Position - Orbit(now).Position),
            "round trip: the offset is the move in the camera's own axes");
        // It still orbits the centre as the game turns it, the offset turning with it.
        var distance = Vector3.Distance(game.Scenes[GPoseCamera].Position, Centre);
        Frame(game, hooks, turnH: 0.3f);
        Assertions.Check(!At(game, target) && Near(Vector3.Distance(game.Scenes[GPoseCamera].Position, Centre), distance),
            "round trip: the game's turn orbits it round the centre itself");
        Frame(game, hooks, turnH: -1.1f);
        Assertions.Check(Near(Vector3.Distance(game.Scenes[GPoseCamera].Position, Centre), distance), "round trip: and further round");
    }

    static void SteepPitchLiftsLimits()
    {
        var (game, hooks, control, list) = Fixture();
        list.Create();
        var camera = list.Current;
        Frame(game, hooks);
        Assertions.Check(!control.Setup.DelimitPitch, "steep: the pitch limits are the game's before");
        list.Fly(1.5f, true);
        var up = control.Flight!.Pose with { Pitch = 1.2f };
        list.Edit(edit => edit.SetFreePose(up));
        Frame(game, hooks);
        list.Leave();
        Settle(game, hooks, control, list);
        Assertions.Check(control.Setup.DelimitPitch && hooks.Plan.Pitch != null, "steep: the pitch limits lifted on their own");
        Assertions.Check(At(game, up), "steep: the view is the flown pose");
        Assertions.Check(list.Note == null, "steep: no note when the lifted limits reach it");

        // Past even the lifted limits: held at them, the position still the pose's, with a note.
        list.Fly(1.5f, true);
        var down = control.Flight!.Pose with { Pitch = -1.55f };
        list.Edit(edit => edit.SetFreePose(down));
        Frame(game, hooks);
        list.Leave();
        Settle(game, hooks, control, list);
        var shown = Shown(game);
        Assertions.Check(camera.FlownFrom == null && control.Placement == null && Near(shown.Position, down.Position) && shown.Pitch > down.Pitch + 0.01f,
            "steep: past the lifted limits it settles as far as they go, at the pose's position");
        Assertions.Check(list.Note == CameraList.TooSteep, "steep: with a note");
    }

    static void FixedReturn()
    {
        var (game, hooks, control, list) = Fixture();
        list.Create();
        var fixedAt = new Vector3(1, 2, -4);
        list.Edit(edit => edit.SetFixed(fixedAt));
        list.Edit(edit => edit.SetAngle(new Vector2(-0.6f, 0.1f)));
        Frame(game, hooks);
        Assertions.Check(Near(game.Scenes[GPoseCamera].Position, fixedAt), "fixed: the camera at its fixed position before");
        list.Fly(1.5f, true);
        Fly(game, hooks, control);
        var target = control.Flight!.Pose;
        list.Leave();
        Settle(game, hooks, control, list);
        Assertions.Check(At(game, target), "fixed: the view is the flown pose");
        Assertions.Check(control.Setup.Fixed is { } settled && Near(settled, target.Position) && control.Setup.Offset == Vector3.Zero,
            "fixed: the fixed position is where it flew to, no offset kept");
        // It turns in place there, as a fixed camera does.
        Frame(game, hooks, turnH: 0.5f, turnV: 0.1f);
        Assertions.Check(Near(game.Scenes[GPoseCamera].Position, target.Position), "fixed: a turn keeps it at the flown position");
    }

    static void PanReturn()
    {
        var (game, hooks, control, list) = Fixture();
        list.Create();
        var pan = new Vector2(0.2f, -0.1f);
        list.Edit(edit => edit.SetPan(pan));
        list.Edit(edit => edit.SetAngle(new Vector2(2.5f, 0.3f)));
        Frame(game, hooks);
        list.Fly(1.5f, true);
        Fly(game, hooks, control);
        var target = control.Flight!.Pose;
        list.Leave();
        Settle(game, hooks, control, list);
        Assertions.Check(At(game, target), "pan: the view is the flown pose, the pan's turn of the look counted");
        Assertions.Check(list.Saved(list.Current) is { } saved && Vector2.Distance(saved.View.Pan, pan) < 1e-6f, "pan: the pan kept");
    }

    static void PortraitRollReturn()
    {
        var (game, hooks, control, list) = Fixture();
        list.Create();
        var camera = list.Current;
        Frame(game, hooks);
        list.Fly(1.5f, true);
        list.Edit(edit => edit.SetPortrait(true));
        list.Edit(edit => edit.SetRoll(0.3f));
        list.Edit(edit => edit.SetZoom(0.2f));
        Fly(game, hooks, control);
        var target = control.Flight!.Pose;
        Assertions.Check(!camera.Setup.Portrait && list.Saved(camera)!.Value.View.Roll == 0, "portrait: in flight the camera's values stay those from before");
        list.Leave();
        Settle(game, hooks, control, list);
        Assertions.Check(At(game, target), "portrait: the view is the flown pose");
        Assertions.Check(control.Setup.Portrait && list.Saved(camera) is { } saved && Near(saved.View.Roll, 0.3f, 1e-5f) && Near(saved.View.Zoom, 0.2f, 1e-5f) &&
                         Near(game.Cameras[GPoseCamera].Roll, CameraMaths.GameRoll(0.3f, true), 1e-5f), "portrait: portrait, roll and FoV offset from the flight");
    }

    static void DefaultFliesNewCamera()
    {
        var (game, hooks, control, list) = Fixture();
        hooks.Problem = "no update hook";
        Assertions.Check(list.Fly(1.5f, true) == "no update hook" && list.Cameras.Count == 1 && list.Current.Kind == CameraKind.Default && control.Flight == null,
            "default: a flight refused leaves no camera");
        hooks.Problem = null;
        game.Change(GPoseCamera, values => values with { DirH = 1.1f, Distance = 8 });
        Frame(game, hooks);
        Assertions.Check(list.Fly(1.5f, true) == null && list.Cameras.Count == 2 && list.Current.Kind == CameraKind.Game && list.Flying,
            "default: it flies a new game camera, current");
        var camera = list.Current;
        Assertions.Check(list.Saved(camera) is { } saved && Near(saved.View.Angle.X, 1.1f, 1e-5f) && Near(saved.View.Distance, 8, 1e-5f), "default: made from the view");
        Fly(game, hooks, control);
        var target = control.Flight!.Pose;
        list.Leave();
        Settle(game, hooks, control, list);
        Assertions.Check(list.Current == camera && At(game, target), "default: the new camera settles at the flown pose");
        Assertions.Check(list.Undo() == null && list.Saved(camera) is { } back && Near(back.View.Angle.X, 1.1f, 1e-5f) && back.Setup.Offset == Vector3.Zero,
            "default: undo puts the new camera back at the default's view");
    }

    static void UndoPutsBackExactly()
    {
        var (game, hooks, control, list) = Fixture();
        list.Create();
        var camera = list.Current;
        list.Edit(edit => edit.SetAngle(new Vector2(0.7f, 0.5f)));
        list.Edit(edit => edit.SetDistance(7));
        list.Edit(edit => edit.SetZoom(0.1f));
        list.Edit(edit => edit.SetRoll(0.2f));
        list.Edit(edit => edit.SetOffset(new Vector3(0.5f, 0, 0)));
        list.Commit();
        Frame(game, hooks);
        var before = list.Saved(camera)!.Value;
        var steps = list.History.UndoCount(camera.Id);
        list.Fly(1.5f, true);
        Assertions.Check(!list.CanUndo && !list.CanRedo && list.Undo() == CameraList.ReturnFirst, "undo: refused while it flies");
        // Flight edits are no steps.
        list.Edit(edit => edit.SetFreeSpeed(4));
        list.Commit();
        Fly(game, hooks, control);
        var up = control.Flight!.Pose with { Pitch = 1.1f };
        list.Edit(edit => edit.SetFreePose(up));
        list.Commit();
        Frame(game, hooks);
        list.Leave();
        Settle(game, hooks, control, list);
        var after = list.Saved(camera)!.Value;
        Assertions.Check(list.History.UndoCount(camera.Id) == steps + 1 && after.Setup.DelimitPitch, "undo: the flight is one step, the lifted limits in it");
        Assertions.Check(list.Undo() == null && list.Saved(camera) is { } undone && undone.Setup == before.Setup && undone.View == before.View,
            "undo: the values from before the flight back exactly");
        Assertions.Check(!control.Setup.DelimitPitch && game.Cameras[GPoseCamera].DirVMax == Found.DirVMax, "undo: the game's pitch limits back");
        Assertions.Check(list.Redo() == null && list.Saved(camera) is { } redone && redone.Setup == after.Setup && redone.View == after.View,
            "redo: the returned values again");
    }

    static void SwitchAwayAndBack()
    {
        var (game, hooks, control, list) = Fixture();
        list.Create();
        var a = list.Current;
        list.Edit(edit => edit.SetAngle(new Vector2(-1, 0.2f)));
        Frame(game, hooks);
        var before = list.Saved(a)!.Value;

        // Left in flight for the default camera: it keeps its values and the flown pose.
        list.Fly(1.5f, true);
        Fly(game, hooks, control);
        var target = control.Flight!.Pose;
        Assertions.Check(list.Select(0) == null && control.Flight == null && control.Placement == null, "switch: away in flight, nothing flies");
        Assertions.Check(a.Setup == before.Setup && a.View == before.View && list.Saved(a) == (before.Setup, before.View) && a.PlaceAt?.Pose == target,
            "switch: it keeps its values from before and where it flew to");
        Assertions.Check(list.SetLocked(a.Id, true) == CameraList.ReturnFirst, "switch: not locked while it waits to go back");
        for (var i = 0; i < 3; i++)
            Frame(game, hooks, turnH: 0.1f);
        Assertions.Check(list.Select(a.Id) == null && control.Placement != null, "switch: back on it, it settles");
        Settle(game, hooks, control, list);
        Assertions.Check(At(game, target) && a.FlownFrom == null && a.PlaceAt == null, "switch: at the flown pose");

        // Left while settling, for a new camera: it goes back there when current again.
        list.Fly(1.5f, true);
        Fly(game, hooks, control);
        target = control.Flight!.Pose;
        list.Leave();
        Frame(game, hooks);
        Assertions.Check(control.Placement is { Done: false }, "switch: settling");
        Assertions.Check(list.Create() == null && list.Current != a && a.PlaceAt?.Pose == target, "switch: a new camera while it settles");
        list.Select(a.Id);
        Settle(game, hooks, control, list);
        Assertions.Check(At(game, target), "switch: settled at the flown pose after all");

        // Left in flight for a free camera, which Leave leaves for it.
        list.Fly(1.5f, true);
        Fly(game, hooks, control);
        target = control.Flight!.Pose;
        Assertions.Check(list.CreateFree(1.5f, true) == null && list.Current.Kind == CameraKind.Free, "switch: a free camera made while it flies");
        Fly(game, hooks, control, 3);
        Assertions.Check(list.Leave() == null && list.Current == a && control.Placement != null, "switch: leaving the free camera goes back to it");
        Settle(game, hooks, control, list);
        Assertions.Check(At(game, target), "switch: it settles at its flown pose");
    }

    static void RefusalsWhileFlown()
    {
        var (game, hooks, control, list) = Fixture();
        list.Create();
        var a = list.Current;
        Frame(game, hooks);
        list.SetLocked(a.Id, true);
        Assertions.Check(list.Fly(1.5f, true) == CameraList.LockedRefused && control.Flight == null, "refused: a locked camera doesn't fly");
        list.SetLocked(a.Id, false);
        list.Fly(1.5f, true);
        Assertions.Check(list.SetLocked(a.Id, true) == CameraList.ReturnFirst && !a.Locked, "refused: no lock in flight");
        Assertions.Check(list.Fly(1.5f, true) == CameraList.AlreadyFlying, "refused: no second flight");
        Assertions.Check(list.Create() == CameraList.FlyingRefused, "refused: no camera from the view in flight");
        Assertions.Check(list.Edit(edit => edit.SetOffset(Vector3.One)) == CameraControl.NotForFree, "refused: the game camera's own properties in flight");
        list.Leave();
        Frame(game, hooks);
        Assertions.Check(list.EditRefusal == CameraList.SettlingRefused && list.Edit(edit => edit.SetDistance(3)) == CameraList.SettlingRefused &&
                         list.SetLocked(a.Id, true) == CameraList.ReturnFirst && list.Fly(1.5f, true) == CameraList.SettlingRefused && list.Leave() == null,
            "refused: edits, lock, flight while it settles; Leave does nothing");
        Settle(game, hooks, control, list);
        Assertions.Check(list.SetLocked(a.Id, true) == null && a.Locked, "refused: settled, it locks");

        // A free camera is as it was: Leave goes back to the last game camera, nothing placed.
        list.SetLocked(a.Id, false);
        list.CreateFree(1.5f, true);
        Assertions.Check(list.Fly(1.5f, true) == CameraList.AlreadyFlying && !list.Flying, "refused: a free camera doesn't fly as a game camera");
        Assertions.Check(list.Leave() == null && list.Current == a && control.Placement == null && control.Flight == null, "free: Leave goes back, nothing placed");
    }

    /// <summary>A gap that shrinks as <c>DirV</c> grows: the first guess is inside the limits, the turn that settles it isn't.</summary>
    static void LimitsLiftedWhileSettling()
    {
        gapSlope = -0.1f;
        try
        {
            var (game, hooks, control, list) = Fixture();
            list.Create();
            Frame(game, hooks);
            list.Fly(1.5f, true);
            var up = control.Flight!.Pose with { Pitch = 0.9f };
            list.Edit(edit => edit.SetFreePose(up));
            Frame(game, hooks);
            list.Leave();
            Assertions.Check(!control.Setup.DelimitPitch && control.Placement != null, "lifted while settling: the first guess needs no lift");
            Settle(game, hooks, control, list);
            Assertions.Check(control.Setup.DelimitPitch && At(game, up) && list.Note == null, "lifted while settling: the turn past the limits lifts them, and it settles");
        }
        finally
        {
            gapSlope = 0.05f;
        }
    }

    /// <summary>The game easing its distance: the zoom doesn't ease back from the put-back's, and a pull-in under way is waited out.</summary>
    static void EasedDistanceSettles()
    {
        ease = 0.5f;
        try
        {
            var (game, hooks, control, list) = Fixture();
            list.Create();
            list.Edit(edit => edit.SetDistance(4));
            for (var i = 0; i < 30; i++)
                Frame(game, hooks);
            list.Fly(1.5f, true);
            Fly(game, hooks, control);
            var target = control.Flight!.Pose;
            list.Leave();
            Assertions.Check(game.Cameras[GPoseCamera] is { Distance: 4, InterpDistance: 4 }, "eased: the eased distance is the distance from the start");
            // As collision's pull-in would: the game's position moves for a while.
            game.Change(GPoseCamera, values => values with { InterpDistance = values.InterpDistance + 0.5f });
            var frames = Settle(game, hooks, control, list);
            Assertions.Check(frames <= CameraPlacement.MaxFrames + 1 && At(game, target), $"eased: settled once the position was still ({frames} frames), at the flown pose");
        }
        finally
        {
            ease = 1;
        }
    }

    static void AimPlacesPositionOnly()
    {
        var (game, hooks, control, list) = Fixture();
        list.Create();
        list.Edit(edit => edit.SetTracking(new CameraTrack(CameraTrackMode.Aim, new ActorId(201, 0xA000), ["j_kao"])));
        Frame(game, hooks);
        Assertions.Check(hooks.Plan.Tracking != null, "aim: tracking");
        list.Fly(1.5f, true);
        Fly(game, hooks, control);
        var target = control.Flight!.Pose;
        list.Leave();
        Assertions.Check(control.Placement != null && hooks.Plan.Tracking == null, "aim: no tracking while it settles");
        var frames = Settle(game, hooks, control, list);
        Assertions.Check(frames <= 3 && control.Placement == null && hooks.Plan.Tracking is { Track.Mode: CameraTrackMode.Aim },
            $"aim: settled at once ({frames} frames), the aim back after");
        Assertions.Check(Near(game.Scenes[GPoseCamera].Position, target.Position), "aim: at the flown position, the look left to the aim");
    }

    /// <summary>A flown camera and a game camera ready to fly, with a step on it already.</summary>
    private static (FakeGame Game, FakeHooks Hooks, CameraControl Control, CameraList List, VirtualCamera Camera) Flown()
    {
        var (game, hooks, control, list) = Fixture();
        list.Create();
        list.Edit(edit => edit.SetAngle(new Vector2(0.4f, 0.1f)));
        list.Commit();
        Frame(game, hooks);
        var camera = list.Current;
        list.Fly(1.5f, true);
        Fly(game, hooks, control);
        return (game, hooks, control, list, camera);
    }

    /// <summary>Frames with no tick until the placement is done (or 30).</summary>
    private static void FramesUntilDone(FakeGame game, FakeHooks hooks, CameraControl control)
    {
        for (var i = 0; i < 30 && control.Placement is { Done: false }; i++)
            Frame(game, hooks);
    }

    static void WaitsWhileCameraCantBeSet()
    {
        var (game, hooks, control, list, camera) = Flown();
        var steps = list.History.UndoCount(camera.Id);
        var target = control.Flight!.Pose;
        list.Leave();
        Assertions.Check(control.StartCutscene(new CutsceneView()) == CameraControl.CutsceneSettling && control.Cutscene == null && control.Placement != null,
            "can't be set: no cutscene while it settles");

        // Done, then another camera active before the tick: nothing folded, however long it waits.
        FramesUntilDone(game, hooks, control);
        var placement = control.Placement;
        Assertions.Check(placement is { Done: true, GaveUp: false }, "can't be set: the placement done before the tick");
        // Done, not yet folded: an update still puts it at the flown pose.
        Frame(game, hooks);
        Assertions.Check(Near(game.Scenes[GPoseCamera].Position, target.Position), "can't be set: done, an update before the tick keeps the offset");
        game.ActiveCamera = OtherCamera;
        for (var i = 0; i <= CameraPlacement.MaxTicks + 5; i++)
            list.Tick();
        Assertions.Check(control.Placement == placement && camera.FlownFrom != null && list.History.UndoCount(camera.Id) == steps,
            "can't be set: not folded while another camera is active");
        game.ActiveCamera = GPoseCamera;
        list.Tick();
        Assertions.Check(control.Placement == null && camera.FlownFrom == null && list.History.UndoCount(camera.Id) == steps + 1 && list.Note == null,
            "can't be set: folded once it can, the flight one step");
        Frame(game, hooks);
        Assertions.Check(Near(game.Scenes[GPoseCamera].Position, target.Position), "can't be set: where the placement had it");

        // Not done when another camera comes: no give-up counted meanwhile.
        list.Fly(1.5f, true);
        Fly(game, hooks, control);
        target = control.Flight!.Pose;
        list.Leave();
        game.ActiveCamera = OtherCamera;
        for (var i = 0; i <= CameraPlacement.MaxTicks + 5; i++)
            list.Tick();
        Assertions.Check(control.Placement is { Done: false, GaveUp: false }, "can't be set: no give-up while another camera is active");
        game.ActiveCamera = GPoseCamera;
        Settle(game, hooks, control, list);
        Assertions.Check(At(game, target) && list.Note == null && list.History.UndoCount(camera.Id) == steps + 2, "can't be set: then it settles as usual");
    }

    static void DeletedWhileFlown()
    {
        // In flight, the current camera deleted.
        var (game, hooks, control, list, camera) = Flown();
        Assertions.Check(list.Delete(camera.Id) == null && list.Cameras.Count == 1 && list.Current.Kind == CameraKind.Default && control.Flight == null &&
                         control.Placement == null && hooks.Plan.Placement == null && hooks.Plan.Flight == null && list.History.UndoCount(camera.Id) == 0,
            "delete: in flight, gone, nothing flies or settles");
        Assertions.Check(game.Cameras[GPoseCamera] == Found, "delete: in flight, the camera as GPose found it");

        // While settling.
        (game, hooks, control, list, camera) = Flown();
        list.Leave();
        Frame(game, hooks);
        Assertions.Check(control.Placement is { Done: false } && list.Delete(camera.Id) == null && list.Cameras.Count == 1 && control.Placement == null &&
                         hooks.Plan.Placement == null && game.Cameras[GPoseCamera] == Found, "delete: settling, gone, nothing settles");
        list.Tick();
        Frame(game, hooks);
        Assertions.Check(list.Current.Kind == CameraKind.Default && game.Cameras[GPoseCamera] == Found, "delete: settling, no tick or update brings it back");

        // Waiting to go back, not current.
        (game, hooks, control, list, camera) = Flown();
        list.Select(0);
        Assertions.Check(camera.PlaceAt != null && list.Delete(camera.Id) == null && list.Cameras.Count == 1 && control.Placement == null,
            "delete: waiting to go back, gone");

        // DeleteAll with one flying and another waiting to go back.
        (game, hooks, control, list, camera) = Flown();
        list.Select(0);
        list.Create();
        var other = list.Current;
        Assertions.Check(camera.PlaceAt != null && other != camera, "delete all: the first waits to go back");
        list.Fly(1.5f, true);
        Fly(game, hooks, control, 3);
        Assertions.Check(list.Flying && list.DeleteAll() == (2, null) && list.Cameras.Count == 1 && control.Flight == null && control.Placement == null &&
                         list.History.UndoCount(other.Id) == 0 && game.Cameras[GPoseCamera] == Found, "delete all: flying and waiting, all gone");

        // DeleteAll while settling.
        (game, hooks, control, list, camera) = Flown();
        list.Leave();
        Frame(game, hooks);
        Assertions.Check(list.DeleteAll() == (1, null) && control.Placement == null && hooks.Plan.Placement == null && game.Cameras[GPoseCamera] == Found,
            "delete all: settling, gone");
    }

    static void GPoseEndsWhileSettling()
    {
        var (game, baseline, hooks, control, list) = WithBaseline();
        list.Create();
        list.Edit(edit => edit.SetAngle(new Vector2(0.4f, 0.1f)));
        Frame(game, hooks);
        list.Fly(1.5f, true);
        Fly(game, hooks, control);
        var up = control.Flight!.Pose with { Pitch = 1.2f };
        list.Edit(edit => edit.SetFreePose(up));
        Frame(game, hooks);
        list.Leave();
        list.Tick();
        Frame(game, hooks);
        list.Tick();
        Assertions.Check(control.Placement is { Done: false } && control.Setup.DelimitPitch && game.Cameras[GPoseCamera] != Found,
            "GPose end: settling, the limits lifted, the camera moved");
        // As the session's GPose end runs them.
        control.Clear();
        list.Clear();
        Assertions.Check(control.Placement == null && hooks.Plan.Placement == null && !hooks.UpdateOn && list.Cameras.Count == 1 && list.Current.Kind == CameraKind.Default,
            "GPose end: nothing settles, the cameras dropped");
        baseline.Restore("GPose ended");
        Assertions.Check(game.Cameras[GPoseCamera] == Found, "GPose end: every field the flight and the settle wrote back as GPose found it");
    }

    static void CloneRefusedWhileFlown()
    {
        var (game, hooks, control, list, camera) = Flown();
        Assertions.Check(list.Clone(camera.Id) == CameraList.ReturnFirst && list.Cameras.Count == 2 && list.Flying, "clone: refused in flight, still flying");
        list.Leave();
        Frame(game, hooks);
        Assertions.Check(list.Clone(camera.Id) == CameraList.ReturnFirst && list.Cameras.Count == 2 && control.Placement != null, "clone: refused while settling");
        list.Select(0);
        Assertions.Check(camera.PlaceAt != null && list.Clone(camera.Id) == CameraList.ReturnFirst && list.Cameras.Count == 2, "clone: refused while it waits to go back");
        list.Select(camera.Id);
        Settle(game, hooks, control, list);
        Assertions.Check(list.Clone(camera.Id) == null && list.Cameras.Count == 3 && list.Current.Setup.Offset == camera.Setup.Offset,
            "clone: settled, it copies with the offset");
    }

    static void OrbitGoneWhileFlying()
    {
        var actor = new ActorId(201, 0xA000);
        var (game, hooks, control, list) = Fixture();
        list.Create();
        var camera = list.Current;
        list.Edit(edit => edit.SetOrbit(actor));
        list.Edit(edit => edit.SetTracking(new CameraTrack(CameraTrackMode.Aim, actor, ["j_kao"])));
        list.Commit();
        Frame(game, hooks);
        list.Fly(1.5f, true);
        Fly(game, hooks, control);
        var target = control.Flight!.Pose;
        Assertions.Check(camera.Setup.Orbit == actor && list.OrbitGone(actor.ObjectIndex) == 1 && camera.Setup.Orbit == null && camera.Setup.Track == null &&
                         list.Note != null && list.Flying, "orbit gone: in flight, the values from before lose it, still flying");
        list.Leave();
        Settle(game, hooks, control, list);
        Assertions.Check(control.Setup.Orbit == null && control.Setup.Track == null && hooks.Plan.Orbit == null && hooks.Plan.Tracking == null && At(game, target),
            "orbit gone: returned with no orbit or tracking, at the flown pose");
    }
}
