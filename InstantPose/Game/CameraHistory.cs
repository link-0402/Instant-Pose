namespace InstantPose.Game;

/// <summary>A camera's values as an undo step holds them: its setup, its view and, for a free camera, its pose, speed and switches.</summary>
internal readonly record struct CameraSaved(CameraSetup Setup, CameraView View, FreeState Free)
{
    /// <summary>
    /// Whether the two hold the same values a camera of <paramref name="kind"/> keeps: for a free camera its free state, FoV offset, roll and
    /// portrait (the game turns the angles, pan and distance under it every frame), for a game camera its setup and view.
    /// </summary>
    public static bool Same(CameraKind kind, CameraSaved a, CameraSaved b) => kind == CameraKind.Free
        ? a.Free == b.Free && a.View.Zoom == b.View.Zoom && a.View.Roll == b.View.Roll && a.Setup.Portrait == b.Setup.Portrait
        : a.Setup == b.Setup && a.View == b.View;

    /// <summary>
    /// A gesture's values (<paramref name="before"/>, <paramref name="after"/>) with one change folded in: each field the change moved (from
    /// <paramref name="callBefore"/> to <paramref name="callAfter"/>) takes the change's value after, and, when the gesture hadn't changed it yet,
    /// the change's value before as the gesture's before. Every other field stays as the gesture holds it, so what moved between the changes of
    /// one drag (the game's own turns, a free camera's flight) is no part of the step.
    /// </summary>
    public static (CameraSaved Before, CameraSaved After) Fold(CameraSaved before, CameraSaved after, CameraSaved callBefore, CameraSaved callAfter)
    {
        // A field the change moved: its after from the change; its before from the change unless the gesture moved it already.
        (T Before, T After) F<T>(T gestureBefore, T gestureAfter, T changeBefore, T changeAfter)
        {
            var same = EqualityComparer<T>.Default;
            return same.Equals(changeBefore, changeAfter)
                ? (gestureBefore, gestureAfter)
                : (same.Equals(gestureBefore, gestureAfter) ? changeBefore : gestureBefore, changeAfter);
        }
        var offset = F(before.Setup.Offset, after.Setup.Offset, callBefore.Setup.Offset, callAfter.Setup.Offset);
        var fixedAt = F(before.Setup.Fixed, after.Setup.Fixed, callBefore.Setup.Fixed, callAfter.Setup.Fixed);
        var delimitDistance = F(before.Setup.DelimitDistance, after.Setup.DelimitDistance, callBefore.Setup.DelimitDistance, callAfter.Setup.DelimitDistance);
        var delimitPitch = F(before.Setup.DelimitPitch, after.Setup.DelimitPitch, callBefore.Setup.DelimitPitch, callAfter.Setup.DelimitPitch);
        var noCollision = F(before.Setup.NoCollision, after.Setup.NoCollision, callBefore.Setup.NoCollision, callAfter.Setup.NoCollision);
        var portrait = F(before.Setup.Portrait, after.Setup.Portrait, callBefore.Setup.Portrait, callAfter.Setup.Portrait);
        var orbit = F(before.Setup.Orbit, after.Setup.Orbit, callBefore.Setup.Orbit, callAfter.Setup.Orbit);
        var track = F(before.Setup.Track, after.Setup.Track, callBefore.Setup.Track, callAfter.Setup.Track);
        var ortho = F(before.Setup.Ortho, after.Setup.Ortho, callBefore.Setup.Ortho, callAfter.Setup.Ortho);
        var orthoHeight = F(before.Setup.OrthoHeight, after.Setup.OrthoHeight, callBefore.Setup.OrthoHeight, callAfter.Setup.OrthoHeight);
        var angle = F(before.View.Angle, after.View.Angle, callBefore.View.Angle, callAfter.View.Angle);
        var pan = F(before.View.Pan, after.View.Pan, callBefore.View.Pan, callAfter.View.Pan);
        var distance = F(before.View.Distance, after.View.Distance, callBefore.View.Distance, callAfter.View.Distance);
        var zoom = F(before.View.Zoom, after.View.Zoom, callBefore.View.Zoom, callAfter.View.Zoom);
        var roll = F(before.View.Roll, after.View.Roll, callBefore.View.Roll, callAfter.View.Roll);
        var pose = F(before.Free.Pose, after.Free.Pose, callBefore.Free.Pose, callAfter.Free.Pose);
        var speed = F(before.Free.Speed, after.Free.Speed, callBefore.Free.Speed, callAfter.Free.Speed);
        var move2D = F(before.Free.Move2D, after.Free.Move2D, callBefore.Free.Move2D, callAfter.Free.Move2D);
        var moves = F(before.Free.Moves, after.Free.Moves, callBefore.Free.Moves, callAfter.Free.Moves);
        return (new CameraSaved(new CameraSetup(offset.Before, fixedAt.Before, delimitDistance.Before, delimitPitch.Before, noCollision.Before, portrait.Before, orbit.Before, track.Before,
                        ortho.Before, orthoHeight.Before),
                    new CameraView(angle.Before, pan.Before, distance.Before, zoom.Before, roll.Before), new FreeState(pose.Before, speed.Before, move2D.Before, moves.Before)),
                new CameraSaved(new CameraSetup(offset.After, fixedAt.After, delimitDistance.After, delimitPitch.After, noCollision.After, portrait.After, orbit.After, track.After,
                        ortho.After, orthoHeight.After),
                    new CameraView(angle.After, pan.After, distance.After, zoom.After, roll.After), new FreeState(pose.After, speed.After, move2D.After, moves.After)));
    }
}

/// <summary>One undo step: a camera's values before and after one gesture (a slider drag, a click, a Bridge set).</summary>
internal readonly record struct CameraStep(CameraSaved Before, CameraSaved After);

/// <summary>
/// Camera undo and redo (row 110 of the adoption plan), apart from the pose's history: per camera, one step per gesture, the oldest dropped past
/// the limit (a setting, Brio's <c>UndoStackSize</c>, 50 by default; 0 keeps none, as Brio's). After Brio's <c>BrioCameraCapability</c>
/// (<c>Capabilities/Camera/BrioCameraCapability.cs</c>, GPL-3.0), whose first step starts from default values rather than the camera's own
/// (<c>CaptureBaseline</c>): here every step holds the values it was taken from. The camera list (<see cref="CameraList"/>) takes the steps and
/// puts them back. Framework thread only. No game access: the offline tests compile this file.
/// </summary>
internal sealed class CameraHistory(Func<int> limit)
{
    public const int DefaultLimit = 50, MaxLimit = 200;

    private readonly Dictionary<int, (List<CameraStep> Undo, List<CameraStep> Redo)> cameras = [];

    /// <summary>The steps kept per camera now: the setting held to 0..<see cref="MaxLimit"/>.</summary>
    public int Limit => Math.Clamp(limit(), 0, MaxLimit);

    /// <summary>Records a step for the camera; its redo steps go, they followed values that are no longer there. Nothing kept with a limit of 0.</summary>
    public void Push(int camera, CameraStep step)
    {
        var stacks = Stacks(camera);
        stacks.Redo.Clear();
        stacks.Undo.Add(step);
        if (stacks.Undo.Count > Limit)
            stacks.Undo.RemoveRange(0, stacks.Undo.Count - Limit);
    }

    /// <summary>
    /// The camera's last step handed to <paramref name="put"/> and, when it puts it back (null), moved to redo. Why not: none to undo, or
    /// <paramref name="put"/>'s refusal, the step kept.
    /// </summary>
    public string? Undo(int camera, Func<CameraStep, string?> put) => Move(camera, put, true);

    /// <summary>The camera's last undone step handed to <paramref name="put"/> and, when it makes it again (null), moved back to undo.</summary>
    public string? Redo(int camera, Func<CameraStep, string?> put) => Move(camera, put, false);

    public int UndoCount(int camera) => cameras.TryGetValue(camera, out var stacks) ? stacks.Undo.Count : 0;

    public int RedoCount(int camera) => cameras.TryGetValue(camera, out var stacks) ? stacks.Redo.Count : 0;

    /// <summary>A camera deleted: its steps go.</summary>
    public void Forget(int camera) => cameras.Remove(camera);

    /// <summary>GPose ends: every step goes.</summary>
    public void Clear() => cameras.Clear();

    /// <summary>
    /// An orbit target or tracked actor went: every step that holds it (<paramref name="gone"/>) holds the game's target and no tracking in its
    /// place, so no undo brings it back.
    /// </summary>
    public void DropOrbit(Func<ActorId?, bool> gone)
    {
        foreach (var (undo, redo) in cameras.Values)
            foreach (var steps in new[] { undo, redo })
                for (var i = 0; i < steps.Count; i++)
                    steps[i] = new CameraStep(WithoutOrbit(steps[i].Before, gone), WithoutOrbit(steps[i].After, gone));
    }

    /// <summary>The values with the game's target in place of an orbit target that went, and no tracking of one (<paramref name="gone"/>).</summary>
    public static CameraSaved WithoutOrbit(CameraSaved saved, Func<ActorId?, bool> gone) => saved with
    {
        Setup = saved.Setup with
        {
            Orbit = gone(saved.Setup.Orbit) ? null : saved.Setup.Orbit,
            Track = gone(saved.Setup.Track?.Actor) ? null : saved.Setup.Track,
        },
    };

    private string? Move(int camera, Func<CameraStep, string?> put, bool undo)
    {
        if (!cameras.TryGetValue(camera, out var stacks))
            return undo ? NothingToUndo : NothingToRedo;
        var (from, to) = undo ? (stacks.Undo, stacks.Redo) : (stacks.Redo, stacks.Undo);
        if (from.Count == 0)
            return undo ? NothingToUndo : NothingToRedo;
        var step = from[^1];
        if (put(step) is { } refused)
            return refused;
        from.RemoveAt(from.Count - 1);
        to.Add(step);
        return null;
    }

    public const string NothingToUndo = "Nothing to undo on this camera.";
    public const string NothingToRedo = "Nothing to redo on this camera.";

    private (List<CameraStep> Undo, List<CameraStep> Redo) Stacks(int camera)
    {
        if (!cameras.TryGetValue(camera, out var stacks))
            cameras[camera] = stacks = ([], []);
        return stacks;
    }
}
