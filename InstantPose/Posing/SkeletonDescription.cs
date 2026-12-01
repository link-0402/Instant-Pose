using System.Collections.Immutable;
using System.Numerics;

namespace InstantPose.Posing;

/// <summary>A bone's transform as a skeleton description stores it.</summary>
internal sealed record BoneTransform(Vector3 Position, Quaternion Rotation, Vector3 Scale);

/// <summary>One bone of a <see cref="SkeletonDescription"/>: its name, its parent's index (-1 for a root) and its reference local transform.</summary>
internal sealed record SkeletonBone(string Name, short Parent, BoneTransform Reference);

/// <summary>
/// One partial skeleton as the solvers see it: bone names, parents before their children, and the reference pose (the
/// skeleton's bind pose in local space, not the character's Customize+-scaled one). A slim copy of Instant Edit's
/// <c>SkeletonDescription</c> (<c>Models/AnimationEdit.cs</c>) without its fingerprint, float slots and partitions,
/// with <see cref="RestModel"/> from its <c>MotionSymmetry</c>. No game access: the offline tests compile this file.
/// </summary>
internal sealed record SkeletonDescription(string Name, ImmutableArray<SkeletonBone> Bones)
{
    /// <summary>Every bone's model-space transform in the skeleton's rest pose.</summary>
    public MotionTransform[] RestModel() =>
        MotionMath.ModelSpace(this, Bones.Select(bone => MotionTransform.From(bone.Reference)).ToArray());

    /// <summary>
    /// A skeleton from its bone names, parent indices and reference pose, as Instant Edit's
    /// <c>AnimationSkeleton.Describe</c> reads a Havok skeleton. Null when there is no reference pose, when its length
    /// isn't the bone count, or when a bone's parent doesn't come before it (the pose maths walks bones in index order).
    /// </summary>
    public static SkeletonDescription? Describe(string name, IReadOnlyList<string> names, IReadOnlyList<short> parents,
        IReadOnlyList<MotionTransform>? reference)
    {
        if (reference == null || names.Count == 0 || parents.Count != names.Count || reference.Count != names.Count)
            return null;
        var bones = ImmutableArray.CreateBuilder<SkeletonBone>(names.Count);
        for (var i = 0; i < names.Count; i++)
        {
            var parent = parents[i];
            if (parent >= i)
                return null;
            bones.Add(new SkeletonBone(names[i], parent < 0 ? (short)-1 : parent, reference[i].ToBone()));
        }
        return new SkeletonDescription(name, bones.MoveToImmutable());
    }
}
