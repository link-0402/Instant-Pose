using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.Control;

namespace InstantPose.Camera;

/// <summary>
/// The game's active camera, for drawing on the world: its view and a projection ImGuizmo and projected points can use.
/// Copied from Instant Edit (<c>Ui/Pose/GameCamera.cs</c>), whose projection follows Brio's.
/// </summary>
internal static class GameCamera
{
    /// <summary>The active camera's view and projection; null without a camera.</summary>
    public static unsafe (Matrix4x4 View, Matrix4x4 Projection)? Read()
    {
        var manager = CameraManager.Instance();
        if (manager == null)
            return null;
        var camera = manager->GetActiveCamera();
        if (camera == null)
            return null;
        var render = camera->CameraBase.SceneCamera.RenderCamera;
        if (render == null)
            return null;
        Matrix4x4 view = camera->CameraBase.SceneCamera.ViewMatrix;
        // The game keeps something else in the last element.
        view.M44 = 1;
        var near = render->NearPlane;
        var far = render->FarPlane;
        if (!float.IsFinite(near) || near <= 0)
            return null;
        if (!float.IsFinite(far) || far <= near)
            far = near * 100000;
        Matrix4x4 projection = render->ProjectionMatrix;
        return (view, PoseGizmo.Projection(projection, near, far));
    }

    /// <summary>The camera's place in the world: the view's inverse moves the origin there.</summary>
    public static Vector3? Position(Matrix4x4 view) => Matrix4x4.Invert(view, out var inverse) ? inverse.Translation : null;

    /// <summary>The rotation of the camera's view, for the rotation ball (Instant Edit's <c>BoneEditor.CameraRotation</c>); null when it can't be taken apart.</summary>
    public static Quaternion? ViewRotation(Matrix4x4 view) =>
        Matrix4x4.Decompose(view, out _, out var rotation, out _) ? Quaternion.Normalize(rotation) : null;
}
