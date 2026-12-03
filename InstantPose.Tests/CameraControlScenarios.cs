using System.Numerics;
using InstantPose.Game;
using InstantPose.Tests.Support;
using static InstantPose.Tests.CameraScenarios;

namespace InstantPose.Tests;

/// <summary>
/// The game camera's properties (<see cref="CameraControl"/>) on the fake game of <see cref="CameraScenarios"/>: each property touches its
/// fields before writing them and the restore puts them back; values held inside the camera's limits, non-finite ones refused; a reset per
/// property and Reset all; portrait's quarter turn and the roll under it; the hooks on only while an offset, a fixed position, lifted pitch
/// limits or collision off needs them; lifting the limits twice and putting them back gives the baseline's (Brio's leak), a value left outside
/// brought in; the GPose end path (hooks off, nothing written, the restore covering what was left outside); refusals without a baseline and on
/// another camera; the position maths.
/// </summary>
internal static class CameraControlScenarios
{
    public static void Run()
    {
        Scenarios.Run(PropertiesTouchThenRestore);
        Scenarios.Run(ValuesHeldInside);
        Scenarios.Run(ResetOne);
        Scenarios.Run(PortraitAndRoll);
        Scenarios.Run(HooksOnlyWhileNeeded);
        Scenarios.Run(DelimitGivesBaselineBack);
        Scenarios.Run(CollisionTouches);
        Scenarios.Run(PositionMaths);
        Scenarios.Run(GPoseEnds);
        Scenarios.Run(ResetAll);
        Scenarios.Run(Refusals);
    }

    private const float Tolerance = 1e-5f;

    /// <summary>The hooks as the control drives them: each on while the last plan needs it.</summary>
    private sealed class FakeHooks : ICameraSwitches
    {
        public CameraPlan Plan = CameraPlan.None;
        public bool UpdateOn, CollisionOn;
        public int Applied;

        public void Apply(CameraPlan plan)
        {
            Plan = plan;
            UpdateOn = plan.NeedsUpdate;
            CollisionOn = plan.NeedsCollision;
            Applied++;
        }
    }

    private static (FakeGame Game, CameraBaseline Baseline, FakeHooks Hooks, CameraControl Control) Fixture(bool take = true)
    {
        var game = new FakeGame();
        var baseline = new CameraBaseline(game);
        if (take)
            baseline.Take();
        var hooks = new FakeHooks();
        return (game, baseline, hooks, new CameraControl(game, baseline, hooks));
    }

    private static bool Near(float a, float b) => MathF.Abs(a - b) < Tolerance;

    private static bool Near(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < Tolerance;

    private static CameraValues Now(FakeGame game) => game.Cameras[GPoseCamera];

    static void PropertiesTouchThenRestore()
    {
        var (game, baseline, _, control) = Fixture();
        Assertions.Check(control.SetAngle(new Vector2(1, 0.3f)) == null && control.SetPan(new Vector2(0.1f, -0.2f)) == null && control.SetDistance(9) == null &&
                         control.SetZoom(0.2f) == null && control.SetRoll(0.4f) == null, "properties: each set is taken");
        Assertions.Check(Now(game) is { DirH: 1, DirV: 0.3f, Distance: 9, Zoom: 0.2f, Roll: 0.4f } now && now.Pan == new Vector2(0.1f, -0.2f),
            "properties: the values are written");
        Assertions.Check(baseline.Touched == (CameraFields.DirH | CameraFields.DirV | CameraFields.Pan | CameraFields.Distance | CameraFields.Zoom | CameraFields.Roll),
            "properties: exactly their fields are touched");
        Assertions.Check(game.Writes.All(write => write.Camera == GPoseCamera) && game.Writes.Select(write => write.Fields).SequenceEqual(
                [CameraFields.DirH | CameraFields.DirV, CameraFields.Pan, CameraFields.Distance, CameraFields.Zoom, CameraFields.Roll]),
            "properties: one write each, of its own fields only");
        Assertions.Check(Now(game) with { DirH = Found.DirH, DirV = Found.DirV, Pan = Found.Pan, Distance = Found.Distance, Zoom = Found.Zoom, Roll = Found.Roll } == Found,
            "properties: nothing else changed");
        game.Change(GPoseCamera, values => values with { FoV = 0.7f });
        baseline.Restore("GPose ended");
        Assertions.Check(Now(game) == Found with { FoV = 0.7f }, "properties: the restore puts every one back, the game's own FoV kept");
    }

    static void ValuesHeldInside()
    {
        var (game, baseline, _, control) = Fixture();
        control.SetDistance(80);
        Assertions.Check(Now(game).Distance == Found.MaxDistance, "inside: the distance held at the maximum");
        control.SetDistance(-3);
        Assertions.Check(Now(game).Distance == Found.MinDistance, "inside: and at the minimum");
        control.SetAngle(new Vector2(4, 1.4f));
        Assertions.Check(Near(Now(game).DirH, 4 - MathF.Tau) && Now(game).DirV == Found.DirVMax, "inside: DirH wrapped, DirV held at the pitch limit");
        control.SetPan(new Vector2(-4, 7));
        Assertions.Check(Near(Now(game).Pan.X, -4 + MathF.Tau) && Near(Now(game).Pan.Y, 7 - MathF.Tau), "inside: pan wrapped");
        var (min, max) = CameraMaths.ZoomRange(Found.FoV);
        Assertions.Check(Near(min + Found.FoV, MathF.PI / 180) && Near(max + Found.FoV, 165 * MathF.PI / 180), "inside: the FoV offset's range keeps the sum 1 to 165 degrees");
        control.SetZoom(-2);
        Assertions.Check(Near(Now(game).Zoom, min), "inside: the FoV offset held so the sum stays above 0");
        control.SetZoom(5);
        Assertions.Check(Near(Now(game).Zoom, max), "inside: and below 165 degrees");
        var writes = game.Writes.Count;
        var touched = baseline.Touched;
        Assertions.Check(control.SetDistance(float.NaN) == CameraControl.NotFinite && control.SetAngle(new Vector2(float.PositiveInfinity, 0)) == CameraControl.NotFinite &&
                         control.SetOffset(new Vector3(0, float.NaN, 0)) == CameraControl.NotFinite && control.SetFixed(new Vector3(float.NaN)) == CameraControl.NotFinite,
            "inside: a value that isn't finite is refused");
        Assertions.Check(game.Writes.Count == writes && baseline.Touched == touched && control.Setup == default, "inside: and nothing is written or set");
    }

    static void ResetOne()
    {
        var (game, baseline, _, control) = Fixture();
        control.SetRoll(0.5f);
        control.SetPan(new Vector2(0.3f, 0));
        Assertions.Check(control.Changed(CameraProperty.Roll) && control.Changed(CameraProperty.Pan) && !control.Changed(CameraProperty.Distance),
            "reset: the changed properties are the touched ones");
        Assertions.Check(control.Reset(CameraProperty.Roll) == null && Now(game).Roll == Found.Roll, "reset: the roll goes back to the baseline's");
        Assertions.Check(baseline.Touched == CameraFields.Pan && !control.Changed(CameraProperty.Roll), "reset: the roll is untouched again, the pan still touched");
        Assertions.Check(Now(game).Pan == new Vector2(0.3f, 0), "reset: the pan stays");
        // The game's own zoom after a reset is the game's: not put back at the end.
        control.SetDistance(10);
        control.Reset(CameraProperty.Distance);
        game.Change(GPoseCamera, values => values with { Distance = 14 });
        baseline.Restore("GPose ended");
        Assertions.Check(Now(game).Distance == 14 && Now(game).Pan == Found.Pan, "reset: the game's zoom after a reset is kept, the pan put back");
    }

    static void PortraitAndRoll()
    {
        Assertions.Check(Near(CameraMaths.GameRoll(0.2f, true), 0.2f + MathF.PI / 2) && Near(CameraMaths.GameRoll(0.2f, false), 0.2f),
            "portrait: the game's roll is the user's plus a quarter turn");
        Assertions.Check(Near(CameraMaths.UserRoll(CameraMaths.GameRoll(2.9f, true), true), 2.9f), "portrait: the user's roll comes back out, across the wrap");
        Assertions.Check(Near(CameraMaths.GameRoll(3, true), 3 + MathF.PI / 2 - MathF.Tau), "portrait: the game's roll is wrapped into -pi..pi");
        Assertions.Check(Near(CameraMaths.Wrap(MathF.PI + 0.1f), -MathF.PI + 0.1f) && Near(CameraMaths.Wrap(-0.3f), -0.3f), "portrait: the wrap");

        var (game, baseline, _, control) = Fixture();
        Assertions.Check(control.SetPortrait(true) == null && control.Setup.Portrait && Near(Now(game).Roll, MathF.PI / 2), "portrait: on turns the roll a quarter");
        Assertions.Check(baseline.Touched == CameraFields.Roll, "portrait: the roll is touched");
        control.SetRoll(0.2f);
        Assertions.Check(Near(Now(game).Roll, 0.2f + MathF.PI / 2) && Near(CameraMaths.UserRoll(Now(game).Roll, true), 0.2f), "portrait: a roll goes under the quarter turn");
        control.SetPortrait(true);
        Assertions.Check(Near(Now(game).Roll, 0.2f + MathF.PI / 2), "portrait: on twice turns once");
        control.Reset(CameraProperty.Roll);
        Assertions.Check(Near(Now(game).Roll, MathF.PI / 2) && control.Setup.Portrait, "portrait: resetting the roll keeps the quarter turn");
        control.SetPortrait(false);
        Assertions.Check(Near(Now(game).Roll, 0) && !control.Setup.Portrait, "portrait: off takes it off");
        baseline.Restore("GPose ended");
        Assertions.Check(Now(game).Roll == Found.Roll, "portrait: the restore puts the roll back");
    }

    static void HooksOnlyWhileNeeded()
    {
        var (_, _, hooks, control) = Fixture();
        Assertions.Check(!hooks.UpdateOn && !hooks.CollisionOn, "hooks: off at first");
        control.SetOffset(new Vector3(0, 1, 0));
        Assertions.Check(hooks.UpdateOn && !hooks.CollisionOn && hooks.Plan.Camera == GPoseCamera && hooks.Plan.Offset == new Vector3(0, 1, 0),
            "hooks: an offset turns the update hook on, for the baseline's camera");
        control.SetOffset(Vector3.Zero);
        Assertions.Check(!hooks.UpdateOn, "hooks: a zero offset turns it off");
        control.SetFixed(new Vector3(1, 2, 3));
        Assertions.Check(hooks.UpdateOn && hooks.Plan.Fixed == new Vector3(1, 2, 3), "hooks: a fixed position turns it on");
        control.Reset(CameraProperty.Fixed);
        Assertions.Check(!hooks.UpdateOn && hooks.Plan.Fixed == null, "hooks: clearing it turns it off");
        control.SetDelimitPitch(true);
        Assertions.Check(hooks.UpdateOn && hooks.Plan.Pitch == CameraMaths.WidePitch, "hooks: lifted pitch limits turn it on, to be held");
        control.SetOffset(new Vector3(1, 0, 0));
        control.SetOffset(Vector3.Zero);
        Assertions.Check(hooks.UpdateOn, "hooks: still on for the pitch once the offset goes");
        control.SetDelimitPitch(false);
        Assertions.Check(!hooks.UpdateOn && hooks.Plan.Pitch == null, "hooks: off with the pitch limits back");
        control.SetDelimitDistance(true);
        Assertions.Check(!hooks.UpdateOn, "hooks: lifted distance limits need no hook");
        control.SetCollision(false);
        Assertions.Check(hooks.CollisionOn && !hooks.UpdateOn && hooks.Plan.NoCollision, "hooks: collision off turns the collision hook on, not the update hook");
        control.SetCollision(true);
        Assertions.Check(!hooks.CollisionOn && !hooks.Plan.NoCollision, "hooks: collision on turns it off");
        control.SetAngle(new Vector2(1, 0));
        control.SetRoll(0.3f);
        Assertions.Check(!hooks.UpdateOn && !hooks.CollisionOn, "hooks: the camera's own fields need none");
        Assertions.Check(CameraPlan.None is { NeedsUpdate: false, NeedsCollision: false } &&
                         !(CameraPlan.None with { Offset = Vector3.One }).NeedsUpdate && !(CameraPlan.None with { NoCollision = true }).NeedsCollision,
            "hooks: a plan with no camera needs none");
    }

    static void DelimitGivesBaselineBack()
    {
        var (game, baseline, _, control) = Fixture();
        control.SetDelimitDistance(true);
        Assertions.Check(Now(game) is { MinDistance: 0, MaxDistance: 500 } && control.Setup.DelimitDistance, "delimit: distance limits lifted to 0..500");
        control.SetDelimitDistance(true);
        // The user zooms out with the wheel; the game sets its own distance.
        game.Change(GPoseCamera, values => values with { Distance = 300 });
        control.SetDelimitDistance(false);
        Assertions.Check(Now(game) is { MinDistance: 1.5f, MaxDistance: 20 }, "delimit: on twice then off gives the baseline's limits, not the lifted ones");
        Assertions.Check(Now(game).Distance == 20 && !control.Setup.DelimitDistance, "delimit: the distance brought inside them");
        Assertions.Check((baseline.Touched & (CameraFields.MinDistance | CameraFields.MaxDistance)) == 0 && (baseline.Touched & CameraFields.Distance) != 0,
            "delimit: the limits untouched again, the distance touched as it was written");

        control.SetDelimitPitch(true);
        Assertions.Check(Now(game).DirVMin == CameraMaths.WidePitch.X && Now(game).DirVMax == CameraMaths.WidePitch.Y, "delimit: pitch limits lifted");
        control.SetDelimitPitch(true);
        game.Change(GPoseCamera, values => values with { DirV = 1.3f, DirVMin = -1.4f, DirVMax = 1.4f });
        control.SetDelimitPitch(false);
        Assertions.Check(Now(game).DirVMin == Found.DirVMin && Now(game).DirVMax == Found.DirVMax, "delimit: off gives the baseline's pitch limits (the measured GPose ones), not what was there");
        Assertions.Check(Now(game).DirV == Found.DirVMax, "delimit: DirV brought inside them");
        game.Change(GPoseCamera, values => values with { DirV = 0.1f });
        var writes = game.Writes.Count;
        control.SetDelimitPitch(true);
        control.SetDelimitPitch(false);
        Assertions.Check(game.Writes.Count == writes + 2 && Now(game).DirV == 0.1f, "delimit: a DirV inside isn't written");
    }

    static void CollisionTouches()
    {
        var (game, baseline, hooks, control) = Fixture();
        Assertions.Check(control.SetCollision(false) == null && (baseline.Touched & CameraFields.Collide) != 0 && hooks.CollisionOn, "collision: off touches the collide distances");
        // The detour writes them each frame.
        game.Change(GPoseCamera, values => values with { Collide = new Vector2(6.001f, 6.001f) });
        Assertions.Check(control.Changed(CameraProperty.Collision), "collision: a change");
        control.SetCollision(true);
        Assertions.Check(!hooks.CollisionOn && !control.Changed(CameraProperty.Collision), "collision: on again");
        baseline.Restore("GPose ended");
        Assertions.Check(Now(game).Collide == Found.Collide, "collision: the restore puts them back");
    }

    static void PositionMaths()
    {
        var position = new Vector3(1, 2, 3);
        var lookAt = new Vector3(1, 1.5f, 6);
        var offset = new Vector3(0.5f, 1, -2);
        var (moved, movedLook) = CameraMaths.Place(position, lookAt, offset, null);
        Assertions.Check(Near(moved, position + offset) && Near(movedLook, lookAt + offset), "position: the offset moves the camera and its look-at alike");
        var at = new Vector3(10, 4, -5);
        var (placed, placedLook) = CameraMaths.Place(position, lookAt, offset, at);
        Assertions.Check(Near(placed, at + offset), "position: a fixed position with the offset on it");
        Assertions.Check(Near(placedLook - placed, lookAt - position), "position: the camera looks the same way");
        Assertions.Check(CameraMaths.Place(position, lookAt, Vector3.Zero, null) == (position, lookAt), "position: nothing set leaves it");
        // Fixing where it is shown, the offset on it, doesn't move it.
        var fixedAt = CameraMaths.FixedFrom(moved, offset);
        Assertions.Check(Near(CameraMaths.Place(new Vector3(7, 7, 7), Vector3.Zero, offset, fixedAt).Position, moved), "position: fixed where shown keeps it there");

        var (_, _, hooks, control) = Fixture();
        control.SetOffset(offset);
        Assertions.Check(control.FixHere(moved) == null && control.Setup.Fixed is { } held && Near(held, position), "position: the lock takes the offset off");
        Assertions.Check(hooks.Plan.Fixed == control.Setup.Fixed && hooks.Plan.Offset == offset, "position: the plan carries both");
    }

    static void GPoseEnds()
    {
        var (game, baseline, hooks, control) = Fixture();
        control.SetOffset(new Vector3(0, 1, 0));
        control.SetCollision(false);
        control.SetDelimitDistance(true);
        control.SetDelimitPitch(true);
        control.SetZoom(0.3f);
        // The game, with the limits lifted: zoomed far out and tilted up.
        game.Change(GPoseCamera, values => values with { Distance = 300, DirV = 1.4f });
        var writes = game.Writes.Count;
        control.Clear();
        Assertions.Check(!hooks.UpdateOn && !hooks.CollisionOn && control.Setup == default, "end: the hooks let go and the settings dropped");
        Assertions.Check(game.Writes.Count == writes, "end: nothing written by the clear");
        Assertions.Check((baseline.Touched & (CameraFields.Distance | CameraFields.DirV)) == (CameraFields.Distance | CameraFields.DirV),
            "end: the distance and DirV left outside the GPose limits are touched");
        baseline.Restore("GPose ended");
        Assertions.Check(Now(game) == Found, "end: the restore leaves the camera as GPose found it");

        // Left inside: the game's own distance is kept.
        (game, baseline, hooks, control) = Fixture();
        control.SetDelimitDistance(true);
        game.Change(GPoseCamera, values => values with { Distance = 12 });
        control.Clear();
        baseline.Restore("GPose ended");
        Assertions.Check(Now(game).Distance == 12 && Now(game).MaxDistance == Found.MaxDistance, "end: a distance inside the limits stays the game's");
    }

    static void ResetAll()
    {
        var (game, baseline, hooks, control) = Fixture();
        control.SetPortrait(true);
        control.SetAngle(new Vector2(2, 0.5f));
        control.SetOffset(Vector3.One);
        control.SetFixed(Vector3.UnitX);
        control.SetCollision(false);
        control.SetDelimitDistance(true);
        control.SetDelimitPitch(true);
        game.Change(GPoseCamera, values => values with { Distance = 200 });
        Assertions.Check(control.ResetAll() == null, "reset all: taken");
        Assertions.Check(control.Setup == default && !hooks.UpdateOn && !hooks.CollisionOn, "reset all: every setting off, the hooks let go");
        Assertions.Check(Now(game) with { Collide = Found.Collide } == Found with { Distance = 20 }, "reset all: the fields as GPose began, the distance brought inside");
        Assertions.Check(Enum.GetValues<CameraProperty>().All(property => !control.Changed(property) || property == CameraProperty.Distance), "reset all: nothing left changed but the clamp");
        Assertions.Check(baseline.Taken, "reset all: the baseline stays");
    }

    static void Refusals()
    {
        var (game, baseline, hooks, control) = Fixture(take: false);
        string?[] tries =
        [
            control.SetAngle(Vector2.Zero), control.SetDistance(3), control.SetZoom(0.1f), control.SetRoll(1), control.SetPortrait(true), control.SetOffset(Vector3.One),
            control.SetFixed(Vector3.One), control.SetDelimitDistance(true), control.SetDelimitPitch(true), control.SetCollision(false), control.Reset(CameraProperty.Pan), control.ResetAll(),
        ];
        Assertions.Check(tries.All(why => why == CameraControl.NoBaseline) && control.Problem == CameraControl.NoBaseline, "refused: every change without a baseline");
        Assertions.Check(game.Writes.Count == 0 && !hooks.UpdateOn && !hooks.CollisionOn && control.Setup == default && control.Live == null, "refused: nothing written, set or hooked");

        (game, baseline, hooks, control) = Fixture();
        game.ActiveCamera = OtherCamera;
        Assertions.Check(control.SetRoll(1) == CameraControl.OtherCamera && control.SetOffset(Vector3.One) == CameraControl.OtherCamera &&
                         control.SetCollision(false) == CameraControl.OtherCamera && control.SetDelimitDistance(true) == CameraControl.OtherCamera,
            "refused: on another camera");
        Assertions.Check(game.Writes.Count == 0 && baseline.Touched == CameraFields.None && !hooks.UpdateOn && !hooks.CollisionOn, "refused: nothing written, touched or hooked there");
        game.ActiveCamera = GPoseCamera;
        Assertions.Check(control.SetRoll(1) == null && Now(game).Roll == 1, "refused: the GPose camera back, changes are taken again");
        Assertions.Check(game.Cameras[OtherCamera].Roll == Found.Roll, "refused: the other camera never written");
    }
}
