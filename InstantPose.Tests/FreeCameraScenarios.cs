using System.Numerics;
using InstantPose.Game;
using InstantPose.Tests.Support;
using InstantPose.Windows;
using static InstantPose.Tests.CameraScenarios;

namespace InstantPose.Tests;

/// <summary>
/// The free camera (P5.4: <see cref="FreeCameraMotion"/>, <see cref="FreeFlight"/>, <see cref="CameraControl.Fly"/> and the free cameras of
/// <see cref="CameraList"/>) on the fake game of <see cref="CameraScenarios"/>, with a game update that turns, zooms and works its scene out
/// from its angles: the step by the frame's seconds, Move2D, the keys turned with portrait and Brio's flip, speed and wheel limits; the turn
/// that follows the game's, its pitch limits that reach the free camera's together with it, re-centred in portrait; the view written (up
/// vector, roll, portrait) and the game's own view back before each update; nothing done to another camera or an inactive one; the zoom
/// hold; entering and leaving exact, GPose ending while flying; Leave; refusals while flying and while the hook can't fly; a locked free
/// camera; the free state saved over switches; the free camera's held keys.
/// </summary>
internal static class FreeCameraScenarios
{
    public static void Run()
    {
        Scenarios.Run(MotionSteps);
        Scenarios.Run(KeysTurnWithPicture);
        Scenarios.Run(SpeedAndWheel);
        Scenarios.Run(TurnMaths);
        Scenarios.Run(LimitsFollowPitch);
        Scenarios.Run(PortraitTurnRecentres);
        Scenarios.Run(ViewWrite);
        Scenarios.Run(GameViewBeforeUpdate);
        Scenarios.Run(WritesOnlyOurs);
        Scenarios.Run(ZoomHold);
        Scenarios.Run(CreateFreeFromView);
        Scenarios.Run(EnterLeaveExact);
        Scenarios.Run(EndWhileFlying);
        Scenarios.Run(LeaveGoesBack);
        Scenarios.Run(FlyingRefusals);
        Scenarios.Run(FlightProblemRefused);
        Scenarios.Run(LockedHolds);
        Scenarios.Run(SavedOverSwitches);
        Scenarios.Run(FlightKeys);
    }

    private const float Tolerance = 1e-4f;

    private static readonly float MaxPitch = FreeCameraMotion.MaxPitch;

    /// <summary>The quarter turns for <paramref name="turns"/> of the picture with <see cref="FreeCameraMotion.RollSign"/> as it is (open check 7 may flip it).</summary>
    private static int Turns(int turns) => (FreeCameraMotion.RollSign < 0 ? 4 - turns : turns) & 3;

    /// <summary>The hooks as the control drives them, with the update hook's flight refusal settable.</summary>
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
        return (game, baseline, hooks, control, new CameraList(control));
    }

    /// <summary>The game's own scene for its angles and distance: round a point at head height, looking at it.</summary>
    private static CameraScene GameScene(CameraValues values)
    {
        var target = new Vector3(0, 1.6f, 0);
        var direction = new Vector3(MathF.Sin(values.DirH) * MathF.Cos(values.DirV), MathF.Sin(values.DirV), MathF.Cos(values.DirH) * MathF.Cos(values.DirV));
        return new CameraScene(target - direction * values.Distance, target, Vector3.UnitY);
    }

    /// <summary>
    /// One frame of <paramref name="camera"/> as the update hook runs it: the flight's <c>Before</c>, the game's update (the wheel zooms in down
    /// to the nearest distance, which is first person; the mouse turns inside the pitch limits; the scene worked out from the angles) and the
    /// flight's <c>After</c>. The scene the update began from, and the one it worked out.
    /// </summary>
    private static (CameraScene? Seen, CameraScene Own) Frame(FakeGame game, FakeHooks hooks, float turnH = 0, float turnV = 0, float wheel = 0, nint camera = GPoseCamera)
    {
        var ours = hooks.UpdateOn && camera == hooks.Plan.Camera && camera == game.ActiveCamera;
        if (ours)
            hooks.Plan.Flight?.Before(game, camera);
        var seen = game.ReadScene(camera);
        game.Change(camera, now =>
        {
            var distance = Math.Max(now.Distance - wheel, now.MinDistance);
            return now with
            {
                Distance = distance,
                InterpDistance = distance,
                DirH = CameraMaths.Wrap(now.DirH + turnH),
                DirV = Math.Clamp(now.DirV + turnV, now.DirVMin, now.DirVMax),
            };
        });
        var values = game.Cameras[camera];
        if (values.Distance <= values.MinDistance)
            game.ZoomModes[camera] = 1;
        var own = GameScene(values);
        game.Scenes[camera] = own;
        if (ours)
            hooks.Plan.Flight?.After(game, camera);
        return (seen, own);
    }

    private static CameraValues Now(FakeGame game) => game.Cameras[GPoseCamera];

    private static bool Near(float a, float b, float tolerance = Tolerance) => MathF.Abs(a - b) < tolerance;

    private static bool Near(Vector3 a, Vector3 b, float tolerance = Tolerance) => Vector3.Distance(a, b) < tolerance;

    private static bool Near(Vector2 a, Vector2 b) => Vector2.Distance(a, b) < Tolerance;

    private static bool Near(FreePose a, FreePose b) => Near(a.Position, b.Position) && Near(CameraMaths.Wrap(a.Yaw - b.Yaw), 0) && Near(a.Pitch, b.Pitch);

    private static bool Same(CameraValues a, CameraValues b) =>
        Near(a.Distance, b.Distance) && Near(a.InterpDistance, b.InterpDistance) && Near(a.MinDistance, b.MinDistance) && Near(a.MaxDistance, b.MaxDistance) &&
        Near(a.FoV, b.FoV) && Near(a.DirH, b.DirH) && Near(a.DirV, b.DirV) && Near(a.DirVMin, b.DirVMin) && Near(a.DirVMax, b.DirVMax) &&
        Near(a.Zoom, b.Zoom) && Near(a.Pan, b.Pan) && Near(a.Roll, b.Roll) && Near(a.Collide, b.Collide);

    private static bool Same(CameraScene a, CameraScene b) => Near(a.Position, b.Position) && Near(a.LookAt, b.LookAt) && Near(a.Up, b.Up);

    /// <summary>The direction a step went, one metre long; zero for none.</summary>
    private static Vector3 Went(FreePose from, FreePose to) =>
        to.Position == from.Position ? Vector3.Zero : Vector3.Normalize(to.Position - from.Position);

    static void MotionSteps()
    {
        var pose = new FreePose(new Vector3(1, 2, 3), 0, 0);
        Assertions.Check(Near(FreeCameraMotion.Step(pose, new FreeInput(1, 0, 0), 2, 1).Position, new Vector3(1, 2, 5)),
            "step: forward along +Z at yaw 0, speed times seconds");
        Assertions.Check(Near(FreeCameraMotion.Step(pose, new FreeInput(1, 0, 0), 2, 0.25f).Position, new Vector3(1, 2, 3.5f)),
            "step: a quarter second goes a quarter as far");
        Assertions.Check(Near(FreeCameraMotion.Step(pose, new FreeInput(0, 1, 0), 1, 1).Position, new Vector3(0, 2, 3)),
            "step: right at yaw 0 is -X, the screen's right (forward x up)");
        var tilted = new FreePose(Vector3.Zero, 0.7f, 0.5f);
        var free = FreeCameraMotion.Step(tilted, new FreeInput(1, 0, 0), 1, 1);
        Assertions.Check(Near(free.Position, FreeCameraMotion.Forward(tilted)) && free.Position.Y > 0.4f, "step: forward goes where it looks, climbing");
        var level = FreeCameraMotion.Step(tilted, new FreeInput(1, 0, 0), 1, 1, move2D: true);
        Assertions.Check(Near(level.Position, FreeCameraMotion.Level(tilted)) && level.Position.Y == 0 && Near(level.Position.Length(), 1),
            "step: Move2D keeps forward level, as far");
        Assertions.Check(Near(FreeCameraMotion.Step(tilted, new FreeInput(0, 0, 1), 1, 1).Position, Vector3.UnitY), "step: up is straight up whatever the look");
        Assertions.Check(Near(Vector3.Distance(FreeCameraMotion.Step(pose, new FreeInput(1, 1, 0), 3, 1).Position, pose.Position), 3), "step: a diagonal goes no faster");
        float Far(FreeInput input) => Vector3.Distance(FreeCameraMotion.Step(pose, input, 1, 1).Position, pose.Position);
        Assertions.Check(Near(Far(new FreeInput(1, 0, 0, Fast: true)), FreeCameraMotion.FastFactor) && Near(Far(new FreeInput(1, 0, 0, Slow: true)), FreeCameraMotion.SlowFactor) &&
                         Near(Far(new FreeInput(1, 0, 0, true, true)), FreeCameraMotion.FastFactor * FreeCameraMotion.SlowFactor), "step: faster and slower keys");
        Assertions.Check(FreeCameraMotion.Step(pose, new FreeInput(float.NaN, 0, 0), 1, 1) == pose && FreeCameraMotion.Step(pose, new FreeInput(1, 0, 0), 1, float.NaN) == pose &&
                         FreeCameraMotion.Step(pose, new FreeInput(1, 0, 0), 1, -1) == pose, "step: no move for a value that isn't finite or a negative time");
        var random = new Random(5);
        var square = true;
        for (var i = 0; i < 50; i++)
        {
            var any = new FreePose(Vector3.Zero, PoseFixture.Between(random, -4, 4), PoseFixture.Between(random, -1.5f, 1.5f));
            var up = FreeCameraMotion.Up(any);
            square &= Near(FreeCameraMotion.Right(any), Vector3.Cross(FreeCameraMotion.Forward(any), up)) && Near(up.Length(), 1) &&
                      Near(Vector3.Dot(up, FreeCameraMotion.Forward(any)), 0) && up.Y > 0;
            var back = FreeCameraMotion.From(any.Position, FreeCameraMotion.LookAt(any));
            square &= Near(back, FreeCameraMotion.Held(any));
        }
        Assertions.Check(square, "step: the screen's right is forward x up, up square to the look and upright; From gives the pose back");
        Assertions.Check(FreeCameraMotion.From(Vector3.One, Vector3.One) == new FreePose(Vector3.One, 0, 0), "step: From with no direction looks along +Z");
    }

    static void KeysTurnWithPicture()
    {
        var pose = new FreePose(Vector3.Zero, 0.4f, 0);
        Assertions.Check(FreeCameraMotion.Quarters(false, false, 0) == 0 && FreeCameraMotion.Quarters(true, false, 0) == Turns(1) &&
                         FreeCameraMotion.Quarters(false, true, MathF.PI) == 2 && FreeCameraMotion.Quarters(true, true, MathF.PI) == Turns(3) &&
                         FreeCameraMotion.Quarters(false, false, MathF.PI) == 0, "keys: portrait a quarter turn, the flip a half past 90 degrees, no flip without the setting");
        Assertions.Check(FreeCameraMotion.Quarters(false, true, 1.5f) == 0 && FreeCameraMotion.Quarters(false, true, 1.6f) == 2 && FreeCameraMotion.Quarters(false, true, -1.6f) == 2,
            "keys: the flip from just past 90 degrees either way");
        var follows = true;
        foreach (var (portrait, roll) in new[] { (false, 0f), (true, 0f), (false, MathF.PI), (true, MathF.PI), (true, 0.3f) })
        {
            var quarters = FreeCameraMotion.Quarters(portrait, true, roll);
            var picture = FreeCameraMotion.ViewRoll(roll, portrait);
            // The screen's axes in the world for the picture shown, to the nearest quarter turn the keys go by.
            var shown = quarters * CameraMaths.Quarter;
            var screenUp = FreeCameraMotion.Up(pose, shown);
            var screenRight = Vector3.Cross(FreeCameraMotion.Forward(pose), screenUp);
            follows &= Near(Went(pose, FreeCameraMotion.Step(pose, new FreeInput(0, 1, 0), 1, 1, quarters: quarters)), screenRight);
            follows &= Near(Went(pose, FreeCameraMotion.Step(pose, new FreeInput(0, 0, 1), 1, 1, quarters: quarters)), screenUp);
            follows &= MathF.Abs(CameraMaths.Wrap(picture - shown)) < CameraMaths.Quarter / 2 + 0.31f;
        }
        Assertions.Check(follows, "keys: right and up move the picture's right and up with portrait and the flip");
    }

    static void SpeedAndWheel()
    {
        Assertions.Check(FreeCameraMotion.ClampSpeed(1000) == FreeCameraMotion.MaxSpeed && FreeCameraMotion.ClampSpeed(0) == FreeCameraMotion.MinSpeed &&
                         FreeCameraMotion.ClampSpeed(float.NaN) == FreeCameraMotion.DefaultSpeed && FreeCameraMotion.ClampSpeed(3) == 3, "speed: held between the limits");
        Assertions.Check(Near(FreeCameraMotion.Speed(2, 1), 2 * FreeCameraMotion.WheelStep) && Near(FreeCameraMotion.Speed(2, -1), 2 / FreeCameraMotion.WheelStep) &&
                         FreeCameraMotion.Speed(2, 0) == 2, "speed: a wheel notch steps it up or down");
        Assertions.Check(FreeCameraMotion.Speed(FreeCameraMotion.MaxSpeed, 1) == FreeCameraMotion.MaxSpeed && FreeCameraMotion.Speed(FreeCameraMotion.MinSpeed, -1) == FreeCameraMotion.MinSpeed,
            "speed: the wheel stops at the limits");
        Assertions.Check(Near(Vector3.Distance(FreeCameraMotion.Step(default, new FreeInput(1, 0, 0), 500, 1).Position, Vector3.Zero), FreeCameraMotion.MaxSpeed),
            "speed: a step at a speed past the limit goes at the limit");
        Assertions.Check(FreeCameraMotion.HeldDistance(2, 1.5f, 20) == 4.5f && FreeCameraMotion.HeldDistance(10, 1.5f, 20) == 10 &&
                         FreeCameraMotion.HeldDistance(30, 1.5f, 20) == 20 && FreeCameraMotion.HeldDistance(1, 1.5f, 3) == 3, "speed: the held zoom distance");
    }

    static void TurnMaths()
    {
        var pose = new FreePose(Vector3.One, 0.5f, 0.2f);
        Assertions.Check(Near(FreeCameraMotion.Turn(pose, 0.3f, 0).Yaw, 0.8f) && Near(FreeCameraMotion.Turn(pose, 0, 0.1f).Pitch, 0.3f) &&
                         FreeCameraMotion.Turn(pose, 0.3f, 0.1f).Position == pose.Position, "turn: the game's dirH turns the yaw, its dirV the pitch");
        Assertions.Check(Near(FreeCameraMotion.Turn(pose, MathF.Tau - 0.1f, 0).Yaw, 0.4f), "turn: a dirH that wrapped round is a small turn");
        Assertions.Check(FreeCameraMotion.Turn(pose with { Pitch = 1.5f }, 0, 0.5f).Pitch == MaxPitch && FreeCameraMotion.Turn(pose, 0, -5).Pitch == -MaxPitch,
            "turn: the pitch stops short of straight up and down");
        Assertions.Check(Near(FreeCameraMotion.Turn(pose, 0.3f, 0, 1).Yaw, 0.5f) && Near(FreeCameraMotion.Turn(pose, 0.3f, 0, 1).Pitch, -0.1f) &&
                         Near(FreeCameraMotion.Turn(pose, 0, 0.1f, 1).Yaw, 0.6f), "turn: in portrait dirH pitches and dirV yaws");
        Assertions.Check(Near(FreeCameraMotion.Turn(pose, 0.3f, 0.1f, 2).Yaw, 0.2f) && Near(FreeCameraMotion.Turn(pose, 0.3f, 0.1f, 2).Pitch, 0.1f),
            "turn: upside down both go the other way");
        Assertions.Check(FreeCameraMotion.Turn(pose, float.NaN, 0) == pose, "turn: none for a value that isn't finite");
        var (min, max) = FreeCameraMotion.GameLimits(0.3f, 0.2f);
        Assertions.Check(Near(0.2f + (min - 0.3f), -MaxPitch) && Near(0.2f + (max - 0.3f), MaxPitch), "limits: the game's dirV reaches its limits as the pitch reaches its own");
        (min, max) = FreeCameraMotion.GameLimits(0.3f, 0.2f, 2);
        Assertions.Check(Near(0.2f - (max - 0.3f), -MaxPitch) && Near(0.2f - (min - 0.3f), MaxPitch), "limits: upside down they swap round");
        Assertions.Check(FreeCameraMotion.GameLimits(0, 0.2f, 1) == (-FreeCameraMotion.TurnRoom, FreeCameraMotion.TurnRoom) &&
                         FreeCameraMotion.GameLimits(0, 0.2f, 3) == (-FreeCameraMotion.TurnRoom, FreeCameraMotion.TurnRoom), "limits: in portrait room either side");
    }

    static void LimitsFollowPitch()
    {
        var (game, _, hooks, control, list) = Fixture();
        list.CreateFree(1.5f, true);
        var flight = control.Flight!;
        Frame(game, hooks);
        for (var i = 0; i < 40; i++)
            Frame(game, hooks, turnV: -0.1f);
        Assertions.Check(Near(flight.Pose.Pitch, -MaxPitch), "pitch: turning down stops at the free camera's limit");
        Assertions.Check(Now(game).DirV >= Now(game).DirVMin - Tolerance, "pitch: the game's dirV inside its limits");
        Frame(game, hooks, turnV: 0.1f);
        Assertions.Check(Near(flight.Pose.Pitch, -MaxPitch + 0.1f), "pitch: turning back moves at once, no dead zone at the limit");
        for (var i = 0; i < 40; i++)
            Frame(game, hooks, turnV: 0.1f);
        Assertions.Check(Near(flight.Pose.Pitch, MaxPitch), "pitch: turning up reaches the top limit, past the game's own 45 degrees");
        Frame(game, hooks, turnV: -0.05f);
        Assertions.Check(Near(flight.Pose.Pitch, MaxPitch - 0.05f), "pitch: and back from it at once");
        var yaw = flight.Pose.Yaw;
        Frame(game, hooks, turnH: 0.25f);
        Assertions.Check(Near(CameraMaths.Wrap(flight.Pose.Yaw - yaw), 0.25f), "pitch: dirH turns the yaw");
    }

    static void PortraitTurnRecentres()
    {
        var (game, _, hooks, control, list) = Fixture();
        list.CreateFree(1.5f, true);
        list.Edit(camera => camera.SetPortrait(true));
        var flight = control.Flight!;
        Assertions.Check(flight.Quarters == Turns(1), "portrait: a quarter turn");
        Frame(game, hooks);
        var yaw = flight.Pose.Yaw;
        for (var i = 0; i < 30; i++)
            Frame(game, hooks, turnV: 0.1f);
        Assertions.Check(Near(CameraMaths.Wrap(flight.Pose.Yaw - yaw), CameraMaths.Wrap(3 * FreeCameraMotion.RollSign)), "portrait: dirV turns the yaw on and on, re-centred each frame");
        Assertions.Check(MathF.Abs(Now(game).DirV) <= FreeCameraMotion.TurnRoom + Tolerance, "portrait: the game's dirV stays near its centre");
        var pitch = flight.Pose.Pitch;
        Frame(game, hooks, turnH: 0.2f);
        Assertions.Check(Near(flight.Pose.Pitch, pitch - 0.2f * FreeCameraMotion.RollSign), "portrait: dirH pitches");
    }

    static void ViewWrite()
    {
        var pose = new FreePose(new Vector3(1, 2, 3), 0, 0);
        Assertions.Check(Near(FreeCameraMotion.Up(pose, CameraMaths.Quarter), new Vector3(1, 0, 0)) &&
                         Near(Vector3.Cross(FreeCameraMotion.Forward(pose), FreeCameraMotion.Up(pose, CameraMaths.Quarter)), Vector3.UnitY),
            "view: a quarter roll puts the screen's up on the old left, its right straight up");
        var tilted = new FreePose(Vector3.Zero, 1.1f, -0.4f);
        var up = FreeCameraMotion.Up(tilted, 0.6f);
        Assertions.Check(Near(up.Length(), 1) && Near(Vector3.Dot(up, FreeCameraMotion.Forward(tilted)), 0) && Near(MathF.Acos(Vector3.Dot(up, FreeCameraMotion.Up(tilted))), 0.6f),
            "view: the rolled up is square to the look, turned by the roll");
        Assertions.Check(Near(FreeCameraMotion.ViewRoll(0.3f, true), FreeCameraMotion.RollSign * (0.3f + CameraMaths.Quarter)) && FreeCameraMotion.ViewRoll(0, false) == 0,
            "view: portrait's quarter turn on the user's roll");
        var (game, _, hooks, control, list) = Fixture();
        list.CreateFree(1.5f, true);
        list.Edit(camera => camera.SetRoll(0.4f));
        list.Edit(camera => camera.SetPortrait(true));
        var flight = control.Flight!;
        Frame(game, hooks);
        var written = game.SceneWrites[^1];
        var expected = new CameraScene(flight.Pose.Position, FreeCameraMotion.LookAt(flight.Pose), FreeCameraMotion.Up(flight.Pose, FreeCameraMotion.ViewRoll(0.4f, true)));
        Assertions.Check(written.Camera == GPoseCamera && Same(written.Scene, expected) && Same(game.Scenes[GPoseCamera], expected) && flight.Written == written.Scene,
            "view: position, look-at a metre ahead and the rolled up written after the update");
        Assertions.Check(Now(game).Roll == Found.Roll, "view: the game camera's roll field untouched");
    }

    static void GameViewBeforeUpdate()
    {
        var (game, _, hooks, control, list) = Fixture();
        list.CreateFree(1.5f, true);
        var first = Frame(game, hooks, turnH: 0.1f);
        control.Flight!.Step(new FreeInput(1, 0, 0), 2, 0.5f);
        var second = Frame(game, hooks, turnH: 0.1f);
        Assertions.Check(second.Seen is { } seen && Same(seen, first.Own), "before: the game's update starts from its own view, not the free camera's");
        Assertions.Check(!Same(game.Scenes[GPoseCamera], second.Own), "before: after it, the free camera's view is shown");
    }

    static void WritesOnlyOurs()
    {
        var (game, _, hooks, control, list) = Fixture();
        list.CreateFree(1.5f, true);
        var flight = control.Flight!;
        Frame(game, hooks);
        var writes = game.Writes.Count;
        var scenes = game.SceneWrites.Count;
        flight.Before(game, OtherCamera);
        flight.After(game, OtherCamera);
        Assertions.Check(game.Writes.Count == writes && game.SceneWrites.Count == scenes, "ours: another camera sharing the update is left alone");
        game.ActiveCamera = OtherCamera;
        flight.Before(game, GPoseCamera);
        flight.After(game, GPoseCamera);
        flight.Before(game, OtherCamera);
        flight.After(game, OtherCamera);
        Assertions.Check(game.Writes.Count == writes && game.SceneWrites.Count == scenes, "ours: nothing while another camera is active");
        game.ActiveCamera = GPoseCamera;
        flight.Before(game, 0);
        Assertions.Check(game.Writes.Count == writes, "ours: no camera, nothing");
        Frame(game, hooks);
        Assertions.Check(game.Writes.Count > writes && game.SceneWrites.Count == scenes + 2, "ours: back on it, it writes again (the game's view back, then its own)");
        game.ActiveCamera = OtherCamera;
        scenes = game.SceneWrites.Count;
        flight.Land(game);
        Assertions.Check(game.SceneWrites.Count == scenes, "ours: no landing on a camera that isn't active");
    }

    static void ZoomHold()
    {
        var (game, _, hooks, control, list) = Fixture();
        game.Change(GPoseCamera, values => values with { Distance = 2, InterpDistance = 2 });
        list.CreateFree(1.5f, true);
        Assertions.Check(control.Flight!.Held == 4.5f && Now(game).Distance == 4.5f, "zoom: held 3 above the nearest from the start");
        for (var i = 0; i < 20; i++)
            Frame(game, hooks, wheel: 1);
        Assertions.Check(game.ZoomMode(GPoseCamera) == 0 && Now(game).Distance == 4.5f && Now(game).InterpDistance == 4.5f,
            "zoom: the wheel never reaches first person");
        list.Select(0);
        Assertions.Check(Same(Now(game), Found), "zoom: the default camera has the distance back");
        // Without the hold the same wheel reaches first person: the fake can tell.
        for (var i = 0; i < 20; i++)
            Frame(game, hooks, wheel: 1);
        Assertions.Check(game.ZoomMode(GPoseCamera) == 1, "zoom: the fake's wheel reaches first person without it");
    }

    static void CreateFreeFromView()
    {
        var (game, baseline, hooks, control, list) = Fixture();
        game.Scenes[GPoseCamera] = new CameraScene(new Vector3(0, 0, 0), new Vector3(1, 1, 0), Vector3.UnitY);
        game.Eyes[GPoseCamera] = new Vector3(1, 2, -5);
        Assertions.Check(list.CreateFree(2, false) == null, "create free: made");
        var camera = list.Current;
        var flight = control.Flight;
        Assertions.Check(camera.Kind == CameraKind.Free && camera.Name == $"Free camera {camera.Id}" && flight != null, "create free: a free camera, current, flying");
        Assertions.Check(flight != null && Near(flight.Pose, new FreePose(new Vector3(1, 2, -5), MathF.PI / 2, MathF.PI / 4)),
            "create free: at the view matrix's eye, looking along the scene's look");
        Assertions.Check(flight is { Speed: 2, Moves: false, Move2D: false } && list.SavedFree(camera).Speed == 2, "create free: the speed and the keys switch given");
        Assertions.Check(hooks.Plan.Flight == flight && hooks.UpdateOn && hooks.Plan.Camera == GPoseCamera, "create free: the update hook flies it");
        const CameraFields flown = CameraFields.DirH | CameraFields.DirV | CameraFields.Distance | CameraFields.InterpDistance | CameraFields.DirVMin |
                                   CameraFields.DirVMax | CameraFields.Zoom;
        Assertions.Check((baseline.Touched & flown) == flown, "create free: every field it writes touched first");
    }

    static void EnterLeaveExact()
    {
        var (game, baseline, hooks, control, list) = Fixture();
        list.Create();
        var a = list.Current;
        list.Edit(camera => camera.SetDelimitPitch(true));
        list.Edit(camera => camera.SetDelimitDistance(true));
        list.Edit(camera => camera.SetAngle(new Vector2(1, 1.3f)));
        list.Edit(camera => camera.SetDistance(30));
        list.Edit(camera => camera.SetOffset(new Vector3(0, 1, 0)));
        list.Edit(camera => camera.SetZoom(0.2f));
        list.Edit(camera => camera.SetRoll(0.3f));
        list.Edit(camera => camera.SetCollision(false));
        var onA = Now(game);
        var planA = hooks.Plan;
        Assertions.Check(list.CreateFree(1.5f, true) == null && control.Flight != null, "exact: flying");
        Assertions.Check(Now(game).DirVMin == Found.DirVMin && Now(game).Roll == Found.Roll && hooks.Plan.Offset == Vector3.Zero && !hooks.Plan.NoCollision,
            "exact: nothing of A flies on");
        (CameraScene? Seen, CameraScene Own) last = default;
        for (var i = 0; i < 10; i++)
        {
            control.Flight!.Step(new FreeInput(1, 0.5f, 0.2f), 2, 0.1f);
            last = Frame(game, hooks, turnH: 0.05f, turnV: -0.03f, wheel: 0.5f);
        }
        Assertions.Check(list.Select(a.Id) == null && control.Flight == null && hooks.Plan.Flight == null, "exact: back on A");
        Assertions.Check(Same(Now(game), onA), "exact: A's fields as before flying");
        Assertions.Check(hooks.Plan == planA, "exact: A's plan as before flying");
        Assertions.Check(Same(game.Scenes[GPoseCamera], last.Own), "exact: the game's own view landed");
        list.Select(0);
        Assertions.Check(Same(Now(game), Found), "exact: the default camera is the camera GPose found");
        list.Select(list.Cameras[^1].Id);
        Frame(game, hooks, turnH: 0.2f);
        baseline.Restore("GPose ended");
        Assertions.Check(Same(Now(game), Found), "exact: GPose ending while flying restores the camera found");
    }

    static void EndWhileFlying()
    {
        var (game, baseline, hooks, control, list) = Fixture();
        list.CreateFree(1.5f, true);
        (CameraScene? Seen, CameraScene Own) last = default;
        for (var i = 0; i < 3; i++)
            last = Frame(game, hooks, turnH: 0.1f, wheel: 1);
        control.Clear();
        Assertions.Check(control.Flight == null && hooks.Plan.Flight == null && !hooks.UpdateOn, "end: the flight goes with the hook");
        Assertions.Check(Same(game.Scenes[GPoseCamera], last.Own), "end: the game's own view landed");
        baseline.Restore("the plugin unloads");
        Assertions.Check(Same(Now(game), Found), "end: the restore gives the camera found");

        (game, _, hooks, control, list) = Fixture();
        list.CreateFree(1.5f, true);
        Frame(game, hooks);
        game.ActiveCamera = OtherCamera;
        var scenes = game.SceneWrites.Count;
        control.Clear();
        Assertions.Check(game.SceneWrites.Count == scenes && control.Flight == null, "end: another camera active, no scene written");
    }

    static void LeaveGoesBack()
    {
        var (_, _, _, control, list) = Fixture();
        Assertions.Check(list.Leave() == null && list.Current.Kind == CameraKind.Default, "leave: nothing on a camera that isn't free");
        list.CreateFree(1.5f, true);
        Assertions.Check(list.Leave() == null && list.Current.Kind == CameraKind.Default && control.Flight == null, "leave: back to the default camera");
        list.Create();
        var a = list.Current;
        list.CreateFree(1.5f, true);
        var first = control.Flight!;
        first.Step(new FreeInput(1, 0, 0), 2, 1);
        list.CreateFree(1.5f, true);
        Assertions.Check(list.Current.Kind == CameraKind.Free && Near(control.Flight!.Pose, list.SavedFree(list.Cameras[^2]).Pose),
            "leave: a free camera made while flying starts where the other is");
        Assertions.Check(list.Leave() == null && list.Current == a && control.Flight == null, "leave: from free to free, back to the last that wasn't free");
        list.CreateFree(1.5f, true);
        list.Delete(a.Id);
        Assertions.Check(list.Leave() == null && list.Current.Kind == CameraKind.Default, "leave: the default when that one went");
    }

    static void FlyingRefusals()
    {
        var (game, _, _, control, list) = Fixture();
        Assertions.Check(control.SetFreeSpeed(2) == CameraControl.NotFlying && control.SetMove2D(true) == CameraControl.NotFlying, "refusals: free values only while flying");
        list.CreateFree(1.5f, true);
        var flight = control.Flight!;
        var refused = new[]
        {
            control.SetAngle(new Vector2(1, 0)), control.SetPan(new Vector2(0.1f, 0)), control.SetDistance(5), control.SetOffset(Vector3.One),
            control.SetFixed(Vector3.One), control.SetDelimitDistance(true), control.SetDelimitPitch(true), control.SetCollision(false),
            control.SetOrbit(new ActorId(201, 0xA000)), control.Reset(CameraProperty.Angle), control.Reset(CameraProperty.Offset),
        };
        Assertions.Check(refused.All(why => why == CameraControl.NotForFree), "refusals: the game camera's own properties refused while flying");
        Assertions.Check(list.Create() == CameraList.FlyingRefused && list.Cameras.Count == 2, "refusals: Add camera refused while flying");
        Assertions.Check(list.Edit(camera => camera.SetFreeSpeed(5)) == null && flight.Speed == 5 && list.Edit(camera => camera.SetFreeSpeed(float.NaN)) == CameraControl.NotFinite,
            "refusals: the speed set, a value that isn't finite refused");
        list.Edit(camera => camera.SetFreeSpeed(500));
        Assertions.Check(flight.Speed == FreeCameraMotion.MaxSpeed, "refusals: the speed held at the limit");
        list.Edit(camera => camera.SetFreePose(new FreePose(Vector3.One, 0.2f, 3)));
        Assertions.Check(flight.Pose == new FreePose(Vector3.One, 0.2f, MaxPitch), "refusals: a pose's pitch held short of straight up");
        list.Edit(camera => camera.SetZoom(0.3f));
        list.Edit(camera => camera.SetRoll(0.5f));
        list.Edit(camera => camera.SetPortrait(true));
        Assertions.Check(Near(Now(game).Zoom, 0.3f) && flight.Roll == 0.5f && flight.Portrait && control.Changed(CameraProperty.Roll) && !control.Changed(CameraProperty.Offset),
            "refusals: the FoV, roll and portrait apply");
        Assertions.Check(list.Edit(camera => camera.Reset(CameraProperty.Roll), reset: true) == null && flight.Roll == 0, "refusals: the roll resets");
        Assertions.Check(list.Edit(camera => camera.ResetAll(), reset: true) == null && control.Flight == flight && !flight.Portrait && Now(game).Zoom == Found.Zoom,
            "refusals: reset all keeps it flying, its FoV, roll and portrait back");
    }

    static void FlightProblemRefused()
    {
        var (game, baseline, hooks, control, list) = Fixture();
        hooks.Problem = "no update hook";
        Assertions.Check(list.CreateFree(1.5f, true) == "no update hook" && list.Cameras.Count == 1 && list.Current.Kind == CameraKind.Default && control.Flight == null,
            "problem: no free camera while the hook can't fly it");
        Assertions.Check(baseline.Touched == CameraFields.None && game.Writes.Count == 0, "problem: nothing written");
        hooks.Problem = null;
        list.Create();
        list.Edit(camera => camera.SetDistance(10));
        var onA = Now(game);
        list.CreateFree(1.5f, true);
        var free = list.Current;
        list.Select(1);
        hooks.Problem = "no update hook";
        Assertions.Check(list.Select(free.Id) == "no update hook" && list.Current.Id == 1 && Same(Now(game), onA), "problem: a switch to it refused leaves A as it was");
    }

    static void LockedHolds()
    {
        var (game, _, hooks, control, list) = Fixture();
        list.CreateFree(1.5f, true);
        var free = list.Current;
        var flight = control.Flight!;
        Frame(game, hooks);
        list.SetLocked(free.Id, true);
        var pose = flight.Pose;
        flight.Step(new FreeInput(1, 0, 0), 2, 1);
        var scenes = game.SceneWrites.Count;
        Frame(game, hooks, turnH: 0.3f, turnV: 0.1f);
        Assertions.Check(flight.Locked && flight.Pose == pose, "locked: it neither moves nor turns");
        Assertions.Check(game.SceneWrites.Count > scenes && Same(game.Scenes[GPoseCamera], flight.Written!.Value), "locked: its view still written");
        Assertions.Check(list.Edit(camera => camera.SetFreeSpeed(4)) == CameraList.LockedRefused, "locked: its values refused");
        list.Select(0);
        list.Select(free.Id);
        Assertions.Check(control.Flight is { Locked: true } again && again.Pose == pose, "locked: still locked when flown again");
        list.SetLocked(free.Id, false);
        control.Flight!.Step(new FreeInput(1, 0, 0), 2, 1);
        Assertions.Check(control.Flight.Pose != pose, "locked: unlocked it moves");
    }

    static void SavedOverSwitches()
    {
        var (game, _, hooks, control, list) = Fixture();
        list.CreateFree(1.5f, true);
        var free = list.Current;
        control.Flight!.Step(new FreeInput(1, 0, 0), 2, 1);
        Frame(game, hooks, turnH: 0.4f);
        list.Edit(camera => camera.SetFreeSpeed(3));
        list.Edit(camera => camera.SetMove2D(true));
        list.Edit(camera => camera.SetFreeMoves(false));
        list.Edit(camera => camera.SetRoll(0.5f));
        var pose = control.Flight.Pose;
        Assertions.Check(list.SavedFree(free) == control.Flight.State, "saved: the current one's as it flies");
        list.Select(0);
        Assertions.Check(free.Free == new FreeState(pose, 3, true, false) && free.View.Roll == 0.5f, "saved: a switch away saves its pose, speed, switches and roll");
        list.Select(free.Id);
        Assertions.Check(control.Flight is { } back && back.State == free.Free && back.Roll == 0.5f, "saved: flown again from them");
        list.Clone(free.Id);
        var copy = list.Current;
        Assertions.Check(copy.Kind == CameraKind.Free && copy.Name == $"{free.Name} copy" && control.Flight!.State == free.Free, "saved: a clone is a free camera from the same state");
        list.Rename(copy.Id, "");
        Assertions.Check(copy.Name == $"Free camera {copy.Id}", "saved: an empty name gives Free camera N");
    }

    static void FlightKeys()
    {
        var table = new Dictionary<HotkeyAction, HotkeyBinding>();
        Assertions.Check(Hotkeys.Match(table, Hotkeys.W, false, false, false) == null && !Hotkeys.Keys(table).Contains(Hotkeys.W) && !Hotkeys.Keys(table).Contains(Hotkeys.Space),
            "keys: the free camera's keys are never pressed actions");
        Assertions.Check(Hotkeys.Conflicts(table).Count == 0, "keys: no conflicts in the defaults");
        FreeInput Input(params int[] down) => Hotkeys.FlightInput(table, key => down.Contains(key));
        Assertions.Check(Input(Hotkeys.W, Hotkeys.D) == new FreeInput(1, 1, 0) && Input(Hotkeys.W, Hotkeys.S) == new FreeInput(0, 0, 0) && Input(Hotkeys.A) == new FreeInput(0, -1, 0),
            "keys: forward, right, left, and opposites cancel");
        Assertions.Check(Input(Hotkeys.Space) == new FreeInput(0, 0, 1) && Input(Hotkeys.E, Hotkeys.Space) == new FreeInput(0, 0, 1) && Input(Hotkeys.Q) == new FreeInput(0, 0, -1),
            "keys: up on either key, down");
        Assertions.Check(Input(Hotkeys.W, Hotkeys.ShiftKey) == new FreeInput(1, 0, 0, Fast: true) && Input(Hotkeys.W, Hotkeys.ControlKey) == new FreeInput(1, 0, 0, Slow: true),
            "keys: Shift faster, Ctrl slower");
        Assertions.Check(Input(Hotkeys.W, Hotkeys.AltKey) == default && Hotkeys.FlightBlocked(table, false, false, true) && !Hotkeys.FlightBlocked(table, true, true, false),
            "keys: Alt, which no key uses, leaves the keys to the game");
        var keys = Hotkeys.FlightKeys(table);
        Assertions.Check(keys.Length == 7 && keys.Contains(Hotkeys.W) && keys.Contains(Hotkeys.Space) && !keys.Contains(Hotkeys.ShiftKey) && !keys.Contains(Hotkeys.ControlKey),
            "keys: the keys taken from the game, not the modifiers");
        table[HotkeyAction.FreeUp] = new HotkeyBinding(Hotkeys.E, Alt: true);
        Assertions.Check(Input(Hotkeys.E) == default && Input(Hotkeys.E, Hotkeys.AltKey) == new FreeInput(0, 0, 1) && !Hotkeys.FlightBlocked(table, false, false, true),
            "keys: a key with a modifier counts only with it held, and that modifier is then the keys'");
        table[HotkeyAction.FreeUp] = new HotkeyBinding(Hotkeys.W);
        Assertions.Check(Hotkeys.Conflicts(table).Contains((HotkeyAction.FreeForward, HotkeyAction.FreeUp)), "keys: two free camera keys on one key conflict");
        table.Remove(HotkeyAction.FreeUp);
        table[HotkeyAction.ToggleIk] = new HotkeyBinding(Hotkeys.W);
        Assertions.Check(Hotkeys.Conflicts(table).Count == 0 && Hotkeys.Match(table, Hotkeys.W, false, false, false) == HotkeyAction.ToggleIk,
            "keys: a pressed action and a free camera key on one key don't conflict");
    }
}
