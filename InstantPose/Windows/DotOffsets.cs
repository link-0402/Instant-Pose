using System.Numerics;
using InstantPose.Posing;

namespace InstantPose.Windows;

/// <summary>
/// Brio's dot offsets (<c>Config/PosingConfiguration.cs</c>, <c>UseOverlayOffset</c> and <c>BoneOverlayOffsets</c>; the overlay's use in
/// <c>UI/Windows/Specialized/PosingOverlayWindow.cs</c>): a nudge per bone name, in the bone's own axes, that moves only where its dot
/// and its gizmo show. The gizmo's drag takes the same nudge off again, so the bone itself never moves by it. Pure; the offline tests
/// compile this file.
/// </summary>
internal static class DotOffsets
{
    /// <summary>The bone's nudge in its own axes, zero when offsets are off or it has none.</summary>
    public static Vector3 For(IReadOnlyDictionary<string, Vector3> offsets, bool use, string bone) =>
        use && offsets.Count > 0 && offsets.TryGetValue(bone, out var offset) && IsFinite(offset) ? offset : Vector3.Zero;

    /// <summary>The nudge <paramref name="local"/> in model space, for a bone turned <paramref name="rotation"/>.</summary>
    public static Vector3 Shift(Vector3 local, Quaternion rotation) =>
        local == Vector3.Zero ? Vector3.Zero : Vector3.Transform(local, Quaternion.Normalize(rotation));

    /// <summary>Where the bone's dot shows in model space.</summary>
    public static Vector3 Dot(MotionTransform bone, Vector3 local) => bone.Position + Shift(local, bone.Rotation);

    /// <summary>The gizmo's nudge in model space for its matrix <paramref name="gizmo"/>, as Brio works it out from the matrix fed to ImGuizmo.</summary>
    public static Vector3 GizmoShift(Matrix4x4 gizmo, Vector3 local)
    {
        if (local == Vector3.Zero || !Matrix4x4.Decompose(gizmo, out _, out var rotation, out _))
            return Vector3.Zero;
        return Shift(local, rotation);
    }

    /// <summary>The gizmo's matrix as it shows: moved by <paramref name="shift"/>.</summary>
    public static Matrix4x4 Shown(Matrix4x4 gizmo, Vector3 shift)
    {
        gizmo.Translation += shift;
        return gizmo;
    }

    /// <summary>The bone's matrix from the gizmo's after a drag: the same <paramref name="shift"/> taken off (never worked out again from the new turn).</summary>
    public static Matrix4x4 Unshown(Matrix4x4 dragged, Vector3 shift)
    {
        dragged.Translation -= shift;
        return dragged;
    }

    private static bool IsFinite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}
