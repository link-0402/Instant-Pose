using System.Numerics;
using InstantPose.Camera;
using InstantPose.Tests.Support;
using InstantPose.Windows;

namespace InstantPose.Tests;

/// <summary>
/// The gizmo's hold snap and ray snap (P9.1, rows 59 and 60): the snap vector per operation with Ctrl and Shift, none with Ctrl up or the
/// setting off, the move's steps for a gizmo that moves and turns; and a world point taken back into the actor's model space against
/// <see cref="PoseGizmo.World"/>, none where the actor's scale can't be undone.
/// </summary>
internal static class GizmoSnapScenarios
{
    public static void Run()
    {
        Scenarios.Run(SnapSteps);
        Scenarios.Run(SnapOff);
        Scenarios.Run(CombinedSnapsMove);
        Scenarios.Run(DropWithShiftOnly);
        Scenarios.Run(WorldToModelRoundTrip);
        Scenarios.Run(WorldToModelRefused);
    }

    static bool Near(Vector3 a, Vector3 b, float tolerance = 1e-4f) => Vector3.Distance(a, b) <= tolerance;

    static bool Is(Vector3? snap, float step) => snap is { } value && Near(value, new Vector3(step), 1e-6f);

    static void SnapSteps()
    {
        Assertions.Check(Is(GizmoSnap.Values(GizmoOperation.Rotate, true, false, true), 5f), "Ctrl turns in 5 degree steps");
        Assertions.Check(Is(GizmoSnap.Values(GizmoOperation.Rotate, true, true, true), .5f), "Ctrl+Shift turns in 0.5 degree steps");
        Assertions.Check(Is(GizmoSnap.Values(GizmoOperation.Translate, true, false, true), .1f), "Ctrl moves in 0.1 steps");
        Assertions.Check(Is(GizmoSnap.Values(GizmoOperation.Translate, true, true, true), .01f), "Ctrl+Shift moves in 0.01 steps");
        Assertions.Check(Is(GizmoSnap.Values(GizmoOperation.Scale, true, false, true), .1f), "Ctrl scales in 0.1 steps");
        Assertions.Check(Is(GizmoSnap.Values(GizmoOperation.Scale, true, true, true), .01f), "Ctrl+Shift scales in 0.01 steps");
    }

    static void SnapOff()
    {
        foreach (var operation in Enum.GetValues<GizmoOperation>())
        {
            Assertions.Check(GizmoSnap.Values(operation, false, false, true) == null && GizmoSnap.Values(operation, false, true, true) == null,
                $"{operation}: no snap with Ctrl up, Shift or not");
            Assertions.Check(GizmoSnap.Values(operation, true, false, false) == null && GizmoSnap.Values(operation, true, true, false) == null,
                $"{operation}: no snap with the setting off, Ctrl held or not");
        }
    }

    static void CombinedSnapsMove()
    {
        Assertions.Check(Is(GizmoSnap.Values(GizmoOperation.Universal, true, false, true), .1f), "move and turn together: the move's 0.1 steps");
        Assertions.Check(Is(GizmoSnap.Values(GizmoOperation.Universal, true, true, true), .01f), "and with Shift the move's 0.01");
    }

    static void DropWithShiftOnly()
    {
        Assertions.Check(GizmoSnap.Drops(ctrl: false, shift: true, holdSnap: true, raySnap: true), "Shift drops onto the world");
        Assertions.Check(!GizmoSnap.Drops(ctrl: true, shift: true, holdSnap: true, raySnap: true) && Is(GizmoSnap.Values(GizmoOperation.Translate, true, true, true), .01f),
            "Ctrl+Shift with the hold snap on snaps to 0.01 and doesn't drop");
        Assertions.Check(GizmoSnap.Drops(ctrl: true, shift: true, holdSnap: false, raySnap: true), "Ctrl+Shift with the hold snap off still drops (Ctrl snaps nothing then)");
        Assertions.Check(!GizmoSnap.Drops(false, false, true, true) && !GizmoSnap.Drops(true, false, true, true) && !GizmoSnap.Drops(false, true, true, false),
            "no drop without Shift, or with the ray snap off");
    }

    static void WorldToModelRoundTrip()
    {
        var position = new Vector3(12.5f, -3, 40);
        var rotation = Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(1.1f, .2f, -.3f));
        var scale = new Vector3(1.2f, .9f, 1.05f);
        var world = PoseGizmo.World(position, rotation, scale);
        foreach (var point in new[] { Vector3.Zero, new Vector3(.3f, 1.6f, -.2f), new Vector3(-2, .1f, 5) })
        {
            var hit = Vector3.Transform(point, world);
            Assertions.Check(PoseGizmo.ToModel(hit, world) is { } model && Near(model, point), $"a world hit at {hit} goes back to the model point {point}");
        }
        var ground = new Vector3(10, -3, 41);
        Assertions.Check(PoseGizmo.ToModel(ground, world) is { } back && Near(Vector3.Transform(back, world), ground),
            "and a model point placed by World lands on the hit");
        Assertions.Check(PoseGizmo.ToModel(new Vector3(1, 2, 3), Matrix4x4.Identity) == new Vector3(1, 2, 3), "an actor at the origin, unturned: the hit as it is");
    }

    static void WorldToModelRefused()
    {
        var flat = PoseGizmo.World(Vector3.One, Quaternion.Identity, new Vector3(1, 0, 1));
        Assertions.Check(PoseGizmo.ToModel(new Vector3(1, 2, 3), flat) == null, "no model point for an actor scaled to nothing");
        var world = PoseGizmo.World(Vector3.Zero, Quaternion.Identity, Vector3.One);
        Assertions.Check(PoseGizmo.ToModel(new Vector3(float.NaN, 0, 0), world) == null, "nor for a hit that isn't finite");
    }
}
