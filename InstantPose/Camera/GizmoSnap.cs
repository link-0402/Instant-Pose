using System.Numerics;
using InstantPose.Windows;

namespace InstantPose.Camera;

/// <summary>
/// Ktisis's hold snap (<c>Interface/Overlay/Gizmo.cs</c>, lines 104 to 120, GPL-3.0, see THIRD-PARTY-NOTICES.md): while Ctrl is held a gizmo
/// drag turns in 5 degree steps and moves or scales in 0.1 steps, a tenth of those with Shift as well. ImGuizmo takes one snap vector for the
/// whole drag and reads its first value as degrees for a turn, so a gizmo that moves and turns (<see cref="GizmoOperation.Universal"/>, the
/// light's) gets the move's steps: its turns step by 0.1 degree, too fine to notice. Pure; the offline tests compile this file.
/// </summary>
internal static class GizmoSnap
{
    /// <summary>A turn's step in degrees, and a move's or a scale's.</summary>
    public const float TurnStep = 5f, MoveStep = .1f;

    /// <summary>How much finer the steps are with Shift held as well.</summary>
    public const float Fine = .1f;

    /// <summary>The snap vector to hand ImGuizmo for <paramref name="operation"/>, or null for none: the setting off or Ctrl up.</summary>
    public static Vector3? Values(GizmoOperation operation, bool ctrl, bool shift, bool enabled)
    {
        if (!enabled || !ctrl)
            return null;
        var step = operation == GizmoOperation.Rotate ? TurnStep : MoveStep;
        return new Vector3(shift ? step * Fine : step);
    }

    /// <summary>
    /// Whether a move drag drops onto the world surface under the mouse (the ray snap, <paramref name="raySnap"/> its setting): Shift held,
    /// but not with Ctrl while the hold snap is on, where Shift makes the steps finer instead (<see cref="Values"/>).
    /// </summary>
    public static bool Drops(bool ctrl, bool shift, bool holdSnap, bool raySnap) => raySnap && shift && !(ctrl && holdSnap);
}
