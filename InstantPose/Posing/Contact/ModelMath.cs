using System.Numerics;

namespace InstantPose.Posing.Contact;

/// <summary>
/// The mouse's ray into the world, and the matrices a model is skinned by (<see cref="ModelSkin"/>). Copied from Instant Edit's
/// <c>Services/Materials/Looks/PickMath.cs</c>; the rest of the surface's maths is the library's (<see cref="SkinMath"/>). System.Numerics uses row
/// vectors throughout. No game access: the offline tests compile this file.
/// </summary>
internal static class ModelMath
{
    /// <summary>
    /// The world ray under <paramref name="mouse"/>, from the camera, one unit long: the inverse of <c>PoseGizmo.Project</c> through
    /// <paramref name="view"/> times <paramref name="projection"/>, screen Y down. For the game's perspective camera only.
    /// </summary>
    public static (Vector3 Origin, Vector3 Direction) Ray(Matrix4x4 view, Matrix4x4 projection, Vector2 mouse, Vector2 viewportOrigin, Vector2 viewportSize)
    {
        var at = (mouse - viewportOrigin) / viewportSize;
        var ndc = new Vector2(at.X * 2 - 1, 1 - at.Y * 2);
        Matrix4x4.Invert(view, out var camera);
        Matrix4x4.Invert(projection, out var toView);
        // Depth 0.5 is in front of the camera with either depth range (-1 to 1, or the game's reversed 0 to 1). Through the projection alone
        // the camera sits at the origin, so the point is the direction, which the camera's turn takes into the world: inverting the view and
        // projection together loses float precision far from the world's origin.
        var point = Vector4.Transform(new Vector4(ndc, 0.5f, 1), toView);
        var direction = Vector3.TransformNormal(new Vector3(point.X, point.Y, point.Z) / point.W, camera);
        return (camera.Translation, Vector3.Normalize(direction));
    }

    /// <summary>Each bone's place at rest in its skeleton's model space, from its reference transform (relative to its parent) and its parent's place.</summary>
    public static Matrix4x4[] Bind(IReadOnlyList<MotionTransform> reference, IReadOnlyList<short> parents)
    {
        var bind = new Matrix4x4[reference.Count];
        for (var i = 0; i < bind.Length; i++)
        {
            var local = SkinMath.Matrix(reference[i]);
            var parent = i < parents.Count ? parents[i] : -1;
            bind[i] = parent >= 0 && parent < i ? local * bind[parent] : local;
        }
        return bind;
    }

    /// <summary>A racial deformer matrix for row vectors: the deformer's rows act on column vectors, so this is their transpose.</summary>
    public static Matrix4x4 Matrix(RacialDeformer.Affine affine) => new(
        affine.X.X, affine.Y.X, affine.Z.X, 0,
        affine.X.Y, affine.Y.Y, affine.Z.Y, 0,
        affine.X.Z, affine.Y.Z, affine.Z.Z, 0,
        affine.X.W, affine.Y.W, affine.Z.W, 1);
}
