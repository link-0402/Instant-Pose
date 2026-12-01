using System.Numerics;

namespace InstantPose.Camera;

/// <summary>
/// The math between the game's camera and the posed character, free of the game and ImGui: the character's place in
/// the world, where a point of the world lands on the screen, and the camera's projection made usable for ImGuizmo.
/// Copied from Instant Edit (<c>Ui/Pose/PoseGizmo.cs</c>, only what <see cref="GameCamera"/> and the debug view use),
/// adapted there from Brio's posing overlay (GPL-3.0). No game access: the offline tests compile this file.
/// </summary>
internal static class PoseGizmo
{
    /// <summary>The character's model space to the world, as the game places its skeleton: scaled, turned, then moved.</summary>
    public static Matrix4x4 World(Vector3 position, Quaternion rotation, Vector3 scale) =>
        Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rotation)) * Matrix4x4.CreateTranslation(position);

    /// <summary>
    /// The camera's projection with an ordinary depth range for ImGuizmo. The game's runs reversed toward
    /// an endless far plane; only the depth terms change (as in Brio).
    /// </summary>
    public static Matrix4x4 Projection(Matrix4x4 game, float near, float far)
    {
        game.M33 = -(far + near) / (far - near);
        game.M43 = -(2f * far * near) / (far - near);
        return game;
    }

    /// <summary>
    /// Where <paramref name="point"/> lands on a screen at <paramref name="origin"/> of <paramref name="size"/>
    /// pixels, seen through <paramref name="toClip"/> (model or world to clip space); false behind the camera.
    /// </summary>
    public static bool Project(Vector3 point, Matrix4x4 toClip, Vector2 origin, Vector2 size, out Vector2 screen)
    {
        var clip = Vector4.Transform(new Vector4(point, 1), toClip);
        if (clip.W < 1e-4f)
        {
            screen = default;
            return false;
        }
        screen = origin + new Vector2((clip.X / clip.W + 1) * .5f * size.X, (1 - clip.Y / clip.W) * .5f * size.Y);
        return true;
    }
}
