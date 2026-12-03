using System.Numerics;
using InstantPose.Game;
using InstantPose.Tests.Support;
using InstantPose.Windows;
using static InstantPose.Tests.CameraScenarios;

namespace InstantPose.Tests;

/// <summary>
/// The camera's own undo and redo (<see cref="CameraList.Undo"/>, <see cref="CameraHistory"/>) on the fake game of <see cref="CameraScenarios"/>:
/// the first edit's undo gives the camera's real values before it (not Brio's defaults, not the baseline); a drag is one step; a new step clears
/// redo; the history keeps at most its limit; undo sets only the fields the step changed, so the game's own turns and a free camera's flight
/// stay; limits go back before the values they hold; a locked camera refuses; a switch ends a gesture; delete and GPose end drop the steps; an
/// orbit target that went never comes back by undo; and the keys leave Ctrl+Z to the pose.
/// </summary>
internal static class CameraUndoScenarios
{
    public static void Run()
    {
        Scenarios.Run(FirstUndoGivesRealPrior);
        Scenarios.Run(DragIsOneStep);
        Scenarios.Run(NewEditClearsRedo);
        Scenarios.Run(LimitCaps);
        Scenarios.Run(OnlyChangedFields);
        Scenarios.Run(FreeFlightStays);
        Scenarios.Run(MotionInDragStays);
        Scenarios.Run(LimitsFirst);
        Scenarios.Run(Lifecycle);
        Scenarios.Run(OrbitGoneNeverComesBack);
        Scenarios.Run(KeysLeaveCtrlZ);
    }

    private const float Tolerance = 1e-5f;

    private static readonly ActorId Alice = new(201, 0xA000);
    private static readonly ActorId Bob = new(202, 0xB000);

    private sealed class FakeHooks : ICameraSwitches
    {
        public void Apply(CameraPlan plan)
        {
        }
    }

    private static (FakeGame Game, CameraControl Control, CameraList List) Fixture(Func<int>? limit = null)
    {
        var game = new FakeGame();
        var baseline = new CameraBaseline(game);
        baseline.Take();
        var control = new CameraControl(game, baseline, new FakeHooks());
        return (game, control, new CameraList(control, limit));
    }

    private static CameraValues Now(FakeGame game) => game.Cameras[GPoseCamera];

    private static bool Near(float a, float b) => MathF.Abs(a - b) < Tolerance;

    /// <summary>One gesture: an edit, then ended, as one Bridge set or one click of the tab.</summary>
    private static string? Edit(CameraList list, Func<CameraControl, string?> change)
    {
        var why = list.Edit(change);
        list.Commit();
        return why;
    }

    static void FirstUndoGivesRealPrior()
    {
        var (game, _, list) = Fixture();
        list.Create();
        // The user zooms the game's own camera to 9 before the first edit: neither the baseline's 6 nor Brio's default 2.5.
        game.Change(GPoseCamera, values => values with { Distance = 9, Zoom = 0.1f });
        Assertions.Check(Edit(list, camera => camera.SetDistance(15)) == null && Now(game).Distance == 15 && list.History.UndoCount(list.Current.Id) == 1,
            "first undo: the edit is one step");
        Assertions.Check(list.Undo() == null && Now(game).Distance == 9 && Near(Now(game).Zoom, 0.1f),
            "first undo: the distance goes back to the camera's real 9, not the baseline's 6 nor a default, and nothing else moves");
        Assertions.Check(list.Redo() == null && Now(game).Distance == 15, "first undo: redo makes it again");
    }

    static void DragIsOneStep()
    {
        var (game, control, list) = Fixture();
        list.Create();
        foreach (var roll in new[] { 0.1f, 0.2f, 0.3f, 0.4f, 0.5f })
            list.Edit(camera => camera.SetRoll(roll));
        Assertions.Check(list.CanUndo && list.History.UndoCount(list.Current.Id) == 0, "drag: while held it is open, not yet a step, and undo is offered");
        list.Commit();
        Assertions.Check(list.History.UndoCount(list.Current.Id) == 1, "drag: five frames of a drag are one step once let go");
        list.Commit();
        Assertions.Check(list.History.UndoCount(list.Current.Id) == 1, "drag: ending it again adds nothing");
        Assertions.Check(list.Undo() == null && Near(control.View!.Value.Roll, 0) && Near(Now(game).Roll, 0), "drag: undo takes the whole drag back to before it");
        Assertions.Check(list.Redo() == null && Near(control.View!.Value.Roll, 0.5f), "drag: redo gives its end");
        Assertions.Check(Edit(list, camera => camera.SetDistance(1000)) == null && Edit(list, camera => camera.SetDistance(Now(game).Distance)) == null &&
                         list.History.UndoCount(list.Current.Id) == 2,
            "drag: a gesture that changed nothing (the distance set to what it is) isn't a step");
    }

    static void NewEditClearsRedo()
    {
        var (game, _, list) = Fixture();
        list.Create();
        Edit(list, camera => camera.SetDistance(10));
        Edit(list, camera => camera.SetDistance(12));
        list.Undo();
        Assertions.Check(list.History.RedoCount(list.Current.Id) == 1 && list.CanRedo && Now(game).Distance == 10, "redo: an undo leaves one to redo");
        Edit(list, camera => camera.SetZoom(0.2f));
        Assertions.Check(list.History.RedoCount(list.Current.Id) == 0 && !list.CanRedo && list.Redo() == CameraHistory.NothingToRedo && Now(game).Distance == 10,
            "redo: a new edit clears it, and redo then refuses");
        Assertions.Check(list.Undo() == null && list.Undo() == null && Now(game).Distance == Found.Distance && list.Undo() == CameraHistory.NothingToUndo,
            "redo: the steps left undo in order, then nothing");
    }

    static void LimitCaps()
    {
        var limit = 3;
        var (game, _, list) = Fixture(() => limit);
        list.Create();
        for (var i = 1; i <= 5; i++)
            Edit(list, camera => camera.SetDistance(i + 1));
        Assertions.Check(list.History.UndoCount(list.Current.Id) == 3 && list.History.Limit == 3, "limit: five steps with a limit of three keep three");
        list.Undo();
        list.Undo();
        list.Undo();
        Assertions.Check(Now(game).Distance == 3 && list.Undo() == CameraHistory.NothingToUndo, "limit: the oldest went; three undos reach the second edit's value");
        limit = 0;
        Edit(list, camera => camera.SetDistance(8));
        Assertions.Check(list.History.UndoCount(list.Current.Id) == 0 && list.History.RedoCount(list.Current.Id) == 0 && !list.CanUndo,
            "limit: 0 keeps none (Brio's)");
        limit = 1000;
        Assertions.Check(list.History.Limit == CameraHistory.MaxLimit, "limit: held to the most");
        var (_, _, plain) = Fixture();
        Assertions.Check(plain.History.Limit == CameraHistory.DefaultLimit && CameraHistory.DefaultLimit == 50, "limit: 50 by default (Brio's)");
    }

    static void OnlyChangedFields()
    {
        var (game, control, list) = Fixture();
        list.Create();
        Edit(list, camera => camera.SetZoom(0.3f));
        Edit(list, camera => camera.SetOffset(new Vector3(0, 1, 0)));
        // The user turns the game camera with the mouse after the edits.
        game.Change(GPoseCamera, values => values with { DirH = 2, DirV = 0.4f });
        list.Undo();
        Assertions.Check(control.Setup.Offset == Vector3.Zero && Now(game).DirH == 2 && Near(Now(game).DirV, 0.4f) && Near(Now(game).Zoom, 0.3f),
            "changed only: undo takes the offset off, the user's turn and the earlier FoV stay");
        list.Undo();
        Assertions.Check(Near(Now(game).Zoom, 0) && Now(game).DirH == 2, "changed only: the next undo puts the FoV back, the turn still stays");
        // A Reset all is one step, undone field by field.
        Edit(list, camera => camera.SetDelimitDistance(true));
        Edit(list, camera => camera.SetDistance(200));
        Edit(list, camera => camera.SetCollision(false));
        Edit(list, camera => camera.ResetAll());
        Assertions.Check(!control.Setup.DelimitDistance && !control.Setup.NoCollision && Now(game).Distance == Found.Distance, "reset all: everything back as GPose began");
        list.Undo();
        Assertions.Check(control.Setup.DelimitDistance && control.Setup.NoCollision && Now(game).Distance == 200 && Now(game).MaxDistance == CameraMaths.WideDistance.Y,
            "reset all: one undo gives the lifted limits, the distance past the game's and collision off back");
    }

    static void FreeFlightStays()
    {
        var (_, control, list) = Fixture();
        Assertions.Check(list.CreateFree(2, true) == null && control.Flight is not null, "free: a free camera flies");
        var flight = control.Flight!;
        Edit(list, camera => camera.SetRoll(0.4f));
        Edit(list, camera => camera.SetFreeSpeed(5));
        var before = flight.Pose;
        // The keys fly it two metres forward, and the game's turn turns it: the flight, not a step.
        flight.Step(new FreeInput(1, 0, 0), 2, 1);
        flight.Pose = flight.Pose with { Yaw = flight.Pose.Yaw + 0.5f };
        var flown = flight.Pose;
        Assertions.Check(Vector3.Distance(flown.Position, before.Position) > 1.9f && list.History.UndoCount(list.Current.Id) == 2, "free: flying adds no step");
        list.Undo();
        Assertions.Check(Near(flight.Speed, 2) && Near(flight.Roll, 0.4f) && flight.Pose == flown, "free: undo puts the speed back and leaves the flight where it flew");
        list.Undo();
        Assertions.Check(Near(flight.Roll, 0) && flight.Pose == flown, "free: the roll goes back, the pose stays");
        Edit(list, camera => camera.SetFreePose(flown with { Position = flown.Position + Vector3.UnitY }));
        list.Undo();
        Assertions.Check(Vector3.Distance(flight.Pose.Position, flown.Position) < Tolerance, "free: a position typed in is a step, and undo moves it back");
    }

    static void MotionInDragStays()
    {
        // The keys fly the free camera between two frames of one roll drag: the step holds the roll, not the flight.
        var (_, control, list) = Fixture();
        list.CreateFree(2, true);
        var flight = control.Flight!;
        list.Edit(camera => camera.SetRoll(0.1f));
        flight.Step(new FreeInput(1, 0, 0), 2, 1);
        var flown = flight.Pose;
        list.Edit(camera => camera.SetRoll(0.2f));
        list.Commit();
        Assertions.Check(list.History.UndoCount(list.Current.Id) == 1 && list.Undo() == null && Near(flight.Roll, 0) && flight.Pose == flown,
            "drag: flying during a roll drag stays; undo takes only the roll back");
        Assertions.Check(list.Redo() == null && Near(flight.Roll, 0.2f) && flight.Pose == flown, "drag: redo gives the roll again, the flight still stays");
        // The game camera turned (a gamepad) between two frames of one FoV drag.
        var (game, _, gameList) = Fixture();
        gameList.Create();
        gameList.Edit(camera => camera.SetZoom(0.1f));
        game.Change(GPoseCamera, values => values with { DirH = 2 });
        gameList.Edit(camera => camera.SetZoom(0.2f));
        gameList.Commit();
        Assertions.Check(gameList.Undo() == null && Near(Now(game).Zoom, 0) && Now(game).DirH == 2, "drag: the game's turn during a FoV drag stays; undo takes only the FoV back");
    }

    static void LimitsFirst()
    {
        var (game, control, list) = Fixture();
        list.Create();
        // One gesture lifts the pitch limits and tilts past the game's own (0.7854): redo must lift them before tilting.
        list.Edit(camera => camera.SetDelimitPitch(true));
        list.Edit(camera => camera.SetAngle(new Vector2(Found.DirH, 1.3f)));
        list.Commit();
        list.Undo();
        Assertions.Check(!control.Setup.DelimitPitch && Near(Now(game).DirV, Found.DirV) && Near(Now(game).DirVMax, Found.DirVMax), "order: undo puts the limits and the tilt back");
        list.Redo();
        Assertions.Check(control.Setup.DelimitPitch && Near(Now(game).DirV, 1.3f), "order: redo lifts the limits first, so the tilt past the game's own holds");
        // Portrait then roll: the user's roll kept through portrait's quarter turn.
        Edit(list, camera => camera.SetPortrait(true));
        Edit(list, camera => camera.SetRoll(0.2f));
        list.Undo();
        list.Undo();
        Assertions.Check(!control.Setup.Portrait && Near(Now(game).Roll, 0), "order: portrait and roll undo to the game's roll");
        list.Redo();
        list.Redo();
        Assertions.Check(control.Setup.Portrait && Near(control.View!.Value.Roll, 0.2f) && Near(Now(game).Roll, CameraMaths.GameRoll(0.2f, true)),
            "order: redo gives the user's roll on portrait's quarter turn");
    }

    static void Lifecycle()
    {
        var (game, control, list) = Fixture();
        Assertions.Check(list.Undo() == CameraHistory.NothingToUndo && !list.CanUndo, "lifecycle: the default camera has nothing to undo");
        // An edit on the default camera makes a camera from the view; its step undoes to that view.
        game.Change(GPoseCamera, values => values with { Distance = 7 });
        Edit(list, camera => camera.SetDistance(11));
        var made = list.Current;
        Assertions.Check(made.Kind == CameraKind.Game && list.History.UndoCount(made.Id) == 1 && list.History.UndoCount(0) == 0,
            "lifecycle: an edit on the default camera is a step of the camera it made");
        Assertions.Check(list.Undo() == null && Now(game).Distance == 7 && list.Current == made, "lifecycle: undone, the view it was made from is back and the camera stays");
        list.Redo();

        // A refused edit is no step.
        Assertions.Check(Edit(list, camera => camera.SetDistance(float.NaN)) == CameraControl.NotFinite && list.History.UndoCount(made.Id) == 1,
            "lifecycle: a refused edit is no step");

        // A switch in the middle of a gesture ends it.
        list.Edit(camera => camera.SetZoom(0.25f));
        list.Create();
        var second = list.Current;
        Assertions.Check(list.History.UndoCount(made.Id) == 2, "lifecycle: a switch mid-gesture ends it as a step of the camera left");
        Edit(list, camera => camera.SetZoom(-0.2f));
        list.Select(made.Id);
        Assertions.Check(list.Undo() == null && Near(Now(game).Zoom, 0) && list.History.UndoCount(second.Id) == 1,
            "lifecycle: each camera has its own steps; undo acts on the current one");

        // Undo isn't a step itself.
        Assertions.Check(list.History.UndoCount(made.Id) == 1 && list.History.RedoCount(made.Id) == 1, "lifecycle: undo moved a step to redo, adding none");

        // Locked, undo and redo are refused and nothing moves.
        list.SetLocked(made.Id, true);
        var zoom = Now(game).Zoom;
        Assertions.Check(list.Undo() == CameraList.LockedRefused && list.Redo() == CameraList.LockedRefused && !list.CanUndo && !list.CanRedo && Now(game).Zoom == zoom,
            "lifecycle: a locked camera refuses undo and redo");
        list.SetLocked(made.Id, false);

        // Delete drops a camera's steps; GPose end drops them all.
        list.Delete(second.Id);
        Assertions.Check(list.History.UndoCount(second.Id) == 0, "lifecycle: delete drops the camera's steps");
        list.Edit(camera => camera.SetZoom(0.1f));
        list.Clear();
        control.Clear();
        Assertions.Check(list.History.UndoCount(made.Id) == 0 && list.History.RedoCount(made.Id) == 0 && !list.CanUndo, "lifecycle: GPose end drops every step and the gesture open");
        list.Commit();
        Assertions.Check(list.History.UndoCount(made.Id) == 0, "lifecycle: nothing of the gesture open survives the end");
    }

    static void OrbitGoneNeverComesBack()
    {
        var (_, control, list) = Fixture();
        list.Create();
        Edit(list, camera => camera.SetOrbit(Alice));
        Edit(list, camera => camera.SetOrbit(Bob));
        list.Edit(camera => camera.SetZoom(0.1f));
        // Alice's slot goes (and may be handed to another actor at the same address).
        list.OrbitGone(Alice.ObjectIndex, Alice.Address);
        list.Commit();
        list.Undo();
        list.Undo();
        Assertions.Check(control.Setup.Orbit == null, "orbit gone: undoing past it gives the game's target, not the actor that went");
        list.Redo();
        Assertions.Check(control.Setup.Orbit == Bob, "orbit gone: an orbit still there comes back by redo");
    }

    static void KeysLeaveCtrlZ()
    {
        var defaults = Hotkeys.Defaults;
        Assertions.Check(!Hotkeys.Of(defaults, HotkeyAction.CameraUndo).IsBound && !Hotkeys.Of(defaults, HotkeyAction.CameraRedo).IsBound,
            "keys: camera undo and redo are unbound by default");
        Assertions.Check(Hotkeys.Pressing.Contains(HotkeyAction.CameraUndo) && !Hotkeys.IsFlight(HotkeyAction.CameraUndo) && !Hotkeys.IsFlight(HotkeyAction.CameraRedo),
            "keys: they are pressed keys, not the free camera's held ones");
        var shared = new Dictionary<HotkeyAction, HotkeyBinding>(defaults) { [HotkeyAction.CameraUndo] = new(Hotkeys.Z, Ctrl: true) };
        Assertions.Check(Hotkeys.Match(shared, Hotkeys.Z, true, false, false) == HotkeyAction.Undo && Hotkeys.Conflicts(shared).Contains((HotkeyAction.Undo, HotkeyAction.CameraUndo)),
            "keys: bound to Ctrl+Z too, the pose's undo still wins and the conflict shows");
        var own = new Dictionary<HotkeyAction, HotkeyBinding>(defaults) { [HotkeyAction.CameraUndo] = new(Hotkeys.Z, Ctrl: true, Alt: true) };
        Assertions.Check(Hotkeys.Match(own, Hotkeys.Z, true, false, true) == HotkeyAction.CameraUndo && Hotkeys.Match(own, Hotkeys.Z, true, false, false) == HotkeyAction.Undo,
            "keys: on a key of its own it runs, and Ctrl+Z stays the pose's");
        Assertions.Check(Hotkeys.Name(HotkeyAction.CameraUndo) == "Camera: undo" && Hotkeys.Name(HotkeyAction.CameraRedo) == "Camera: redo", "keys: named for Settings");
    }
}
