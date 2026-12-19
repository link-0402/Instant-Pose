using System.Numerics;

namespace InstantPose.Posing.Contact;

/// <summary>
/// The maths of the body surface: the mouse's ray into the world, a ray against a triangle, a triangle's closest point, and the joints that
/// move a model's vertices from its bind place to where the pose puts them. Copied from Instant Edit's
/// <c>Services/Materials/Looks/PickMath.cs</c> (<c>Ray</c>, <c>Hit</c>, <c>Bind</c>, <c>Joint</c>, <c>Matrix</c>), with the closest point
/// added (Ericson, Real-Time Collision Detection 5.1.5). System.Numerics uses row vectors throughout. No game access: the offline tests compile this file.
/// </summary>
internal static class SkinMath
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

    /// <summary>
    /// Whether the ray hits the triangle, from either side (Möller-Trumbore), and only ahead of <paramref name="origin"/>.
    /// <paramref name="barycentric"/> holds the weights of <paramref name="b"/> and <paramref name="c"/>.
    /// </summary>
    public static bool Hit(Vector3 origin, Vector3 direction, Vector3 a, Vector3 b, Vector3 c, out float distance, out Vector2 barycentric)
    {
        distance = 0;
        barycentric = default;
        var (ab, ac) = (b - a, c - a);
        var p = Vector3.Cross(direction, ac);
        var det = Vector3.Dot(ab, p);
        if (MathF.Abs(det) < 1e-12f)
            return false;
        var s = origin - a;
        var u = Vector3.Dot(s, p) / det;
        if (u is < 0 or > 1)
            return false;
        var q = Vector3.Cross(s, ab);
        var v = Vector3.Dot(direction, q) / det;
        if (v < 0 || u + v > 1)
            return false;
        var t = Vector3.Dot(ac, q) / det;
        // Also false for NaN: a corner or ray that isn't a number never hits.
        if (!(t > 0))
            return false;
        (distance, barycentric) = (t, new Vector2(u, v));
        return true;
    }

    /// <summary>
    /// The point of triangle abc closest to <paramref name="p"/>, with its barycentric weights of a, b and c (Ericson's
    /// <c>ClosestPtPointTriangle</c>, by Voronoi region).
    /// </summary>
    public static Vector3 Closest(Vector3 p, Vector3 a, Vector3 b, Vector3 c, out Vector3 weights)
    {
        var ab = b - a;
        var ac = c - a;
        var ap = p - a;
        var d1 = Vector3.Dot(ab, ap);
        var d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0)
        {
            weights = new Vector3(1, 0, 0);
            return a;
        }
        var bp = p - b;
        var d3 = Vector3.Dot(ab, bp);
        var d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3)
        {
            weights = new Vector3(0, 1, 0);
            return b;
        }
        var vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0)
        {
            var v = d1 / (d1 - d3);
            weights = new Vector3(1 - v, v, 0);
            return a + v * ab;
        }
        var cp = p - c;
        var d5 = Vector3.Dot(ab, cp);
        var d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6)
        {
            weights = new Vector3(0, 0, 1);
            return c;
        }
        var vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0)
        {
            var w = d2 / (d2 - d6);
            weights = new Vector3(1 - w, 0, w);
            return a + w * ac;
        }
        var va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0)
        {
            var w = (d4 - d3) / (d4 - d3 + (d5 - d6));
            weights = new Vector3(0, 1 - w, w);
            return b + w * (c - b);
        }
        var denominator = va + vb + vc;
        if (!(MathF.Abs(denominator) > 1e-30f))
        {
            // A triangle without area: its first corner.
            weights = new Vector3(1, 0, 0);
            return a;
        }
        var inverse = 1 / denominator;
        var vv = vb * inverse;
        var ww = vc * inverse;
        weights = new Vector3(1 - vv - ww, vv, ww);
        return a + ab * vv + ac * ww;
    }

    /// <summary>A transform as a matrix for row vectors: scale, then rotation, then translation.</summary>
    public static Matrix4x4 Matrix(MotionTransform transform)
        => Matrix4x4.CreateScale(transform.Scale) * Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(transform.Rotation)) *
           Matrix4x4.CreateTranslation(transform.Position);

    /// <summary>Each bone's place at rest in its skeleton's model space, from its reference transform (relative to its parent) and its parent's place.</summary>
    public static Matrix4x4[] Bind(IReadOnlyList<MotionTransform> reference, IReadOnlyList<short> parents)
    {
        var bind = new Matrix4x4[reference.Count];
        for (var i = 0; i < bind.Length; i++)
        {
            var local = Matrix(reference[i]);
            var parent = i < parents.Count ? parents[i] : -1;
            bind[i] = parent >= 0 && parent < i ? local * bind[parent] : local;
        }
        return bind;
    }

    /// <summary>
    /// What moves a vertex from where the model has it to where the bone's pose puts it: back from the bone's bind place, then through its
    /// pose. System.Numerics uses row vectors, so the inverse bind comes first.
    /// </summary>
    public static Matrix4x4 Joint(Matrix4x4 bind, Matrix4x4 pose)
        => Matrix4x4.Invert(bind, out var inverse) ? inverse * pose : pose;

    /// <summary>A racial deformer matrix for row vectors: the deformer's rows act on column vectors, so this is their transpose.</summary>
    public static Matrix4x4 Matrix(RacialDeformer.Affine affine) => new(
        affine.X.X, affine.Y.X, affine.Z.X, 0,
        affine.X.Y, affine.Y.Y, affine.Z.Y, 0,
        affine.X.Z, affine.Y.Z, affine.Z.Z, 0,
        affine.X.W, affine.Y.W, affine.Z.W, 1);
}
