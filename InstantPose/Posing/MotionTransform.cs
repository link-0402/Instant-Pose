using System.Numerics;

namespace InstantPose.Posing;

/// <summary>
/// A bone's transform as a value, local or model space as the context says: what the pose maths works with, so its
/// loops never allocate. Copied from Instant Edit's <c>MotionClip.cs</c> (the record only). No game access: the
/// offline tests compile this file.
/// </summary>
internal readonly record struct MotionTransform(Vector3 Position, Quaternion Rotation, Vector3 Scale)
{
    public static readonly MotionTransform Identity = new(Vector3.Zero, Quaternion.Identity, Vector3.One);

    public static MotionTransform From(BoneTransform value) => new(value.Position, value.Rotation, value.Scale);

    public BoneTransform ToBone() => new(Position, Rotation, Scale);
}
