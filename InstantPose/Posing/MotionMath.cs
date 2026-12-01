using System.Numerics;

namespace InstantPose.Posing;

/// <summary>
/// Pose maths on <see cref="MotionTransform"/>s: interpolation, turns, and moving a pose between local and model
/// space. Copied from Instant Edit's <c>MotionEvaluator</c> (its pure functions only). A child's model transform is
/// composed as Instant Edit composes it: its position turned by the parent's rotation and added, rotations multiplied,
/// scales multiplied. No game access: the offline tests compile this file.
/// </summary>
internal static class MotionMath
{
    /// <summary>Bone indices by name.</summary>
    public static Dictionary<string, int> Index(SkeletonDescription skeleton)
    {
        var index = new Dictionary<string, int>(skeleton.Bones.Length, StringComparer.Ordinal);
        for (var i = 0; i < skeleton.Bones.Length; i++)
            index[skeleton.Bones[i].Name] = i;
        return index;
    }

    /// <summary>Uniform interpolation: positions and scales on a line, rotations the short way round.</summary>
    public static MotionTransform Lerp(MotionTransform from, MotionTransform to, float t) =>
        new(Vector3.Lerp(from.Position, to.Position, t), Slerp(from.Rotation, to.Rotation, t), Vector3.Lerp(from.Scale, to.Scale, t));

    public static Quaternion Slerp(Quaternion from, Quaternion to, float t)
    {
        from = Quaternion.Normalize(from);
        return Quaternion.Normalize(Quaternion.Slerp(from, Align(Quaternion.Normalize(to), from), t));
    }

    /// <summary><paramref name="q"/>, or its negation when that is closer to <paramref name="reference"/>: the same orientation.</summary>
    public static Quaternion Align(Quaternion q, Quaternion reference) => Quaternion.Dot(q, reference) < 0 ? -q : q;

    /// <summary>The rotation turned <paramref name="k"/> times as far, the short way: 0 is none, 1 itself, 2 twice as far.</summary>
    public static Quaternion Pow(Quaternion q, float k)
    {
        q = Quaternion.Normalize(q);
        if (q.W < 0)
            q = -q;
        var sin = MathF.Sqrt(q.X * q.X + q.Y * q.Y + q.Z * q.Z);
        if (sin < 1e-6f)
            return Quaternion.Normalize(new Quaternion(q.X * k, q.Y * k, q.Z * k, 1));
        var angle = MathF.Atan2(sin, q.W) * k;
        var scale = MathF.Sin(angle) / sin;
        return new Quaternion(q.X * scale, q.Y * scale, q.Z * scale, MathF.Cos(angle));
    }

    /// <summary>Every bone's model-space transform from its local one.</summary>
    public static MotionTransform[] ModelSpace(SkeletonDescription skeleton, ReadOnlySpan<MotionTransform> local)
    {
        if (local.Length != skeleton.Bones.Length)
            throw new InvalidDataException("The pose does not match the skeleton.");
        var model = new MotionTransform[local.Length];
        for (var b = 0; b < local.Length; b++)
        {
            var parent = skeleton.Bones[b].Parent;
            model[b] = parent < 0 ? local[b] : Compose(model[parent], local[b]);
        }
        return model;
    }

    /// <summary>Every bone's local transform from its model-space one: the inverse of <see cref="ModelSpace"/>.</summary>
    public static MotionTransform[] LocalSpace(SkeletonDescription skeleton, ReadOnlySpan<MotionTransform> model)
    {
        if (model.Length != skeleton.Bones.Length)
            throw new InvalidDataException("The pose does not match the skeleton.");
        var local = new MotionTransform[model.Length];
        for (var b = 0; b < model.Length; b++)
        {
            var parent = skeleton.Bones[b].Parent;
            local[b] = parent < 0 ? model[b] : Relative(model[parent], model[b]);
        }
        return local;
    }

    /// <summary>A child's model transform from its parent's and its own local one.</summary>
    public static MotionTransform Compose(MotionTransform parent, MotionTransform local) =>
        new(parent.Position + Vector3.Transform(local.Position, parent.Rotation),
            Quaternion.Normalize(parent.Rotation * local.Rotation), parent.Scale * local.Scale);

    /// <summary>A child's local transform from its parent's and its own model one.</summary>
    public static MotionTransform Relative(MotionTransform parent, MotionTransform model)
    {
        var inverse = Quaternion.Inverse(Quaternion.Normalize(parent.Rotation));
        return new(Vector3.Transform(model.Position - parent.Position, inverse),
            Quaternion.Normalize(inverse * model.Rotation), Divide(model.Scale, parent.Scale));
    }

    /// <summary>The smooth ease from 0 to 1 over <paramref name="t"/> in [0, 1], Instant Edit's <c>AnimationPoseRules.SmoothStep</c>: the solvers' fades.</summary>
    public static float SmoothStep(float t) => t * t * (3 - 2 * t);

    internal static InvalidDataException Missing(string bone) =>
        new($"This skeleton has no bone {BoneNames.Readable(bone)}.");

    private static Vector3 Divide(Vector3 value, Vector3 by) => new(
        Math.Abs(by.X) < 1e-12f ? value.X : value.X / by.X,
        Math.Abs(by.Y) < 1e-12f ? value.Y : value.Y / by.Y,
        Math.Abs(by.Z) < 1e-12f ? value.Z : value.Z / by.Z);
}
