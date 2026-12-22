using System.Collections.Immutable;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;

namespace InstantPose.Posing;

/// <summary>A bone's transform as a skeleton description stores it.</summary>
internal sealed record BoneTransform(Vector3 Position, Quaternion Rotation, Vector3 Scale);

/// <summary>One bone of a <see cref="SkeletonDescription"/>: its name, its parent's index (-1 for a root) and its reference local transform.</summary>
internal sealed record SkeletonBone(string Name, short Parent, BoneTransform Reference);

/// <summary>A bone's transform between a description's form and the solvers'.</summary>
internal static class BoneTransforms
{
    extension(MotionTransform)
    {
        public static MotionTransform From(BoneTransform value) => new(value.Position, value.Rotation, value.Scale);
    }

    public static BoneTransform ToBone(this MotionTransform value) => new(value.Position, value.Rotation, value.Scale);
}

/// <summary>
/// One partial skeleton as the solvers see it: bone names, parents before their children, and the reference pose (the
/// skeleton's bind pose in local space, not the character's Customize+-scaled one). A slim copy of Instant Edit's
/// <c>SkeletonDescription</c> (<c>Models/AnimationEdit.cs</c>) without its float slots and partitions,
/// with <see cref="RestModel"/> from its <c>MotionSymmetry</c>. No game access: the offline tests compile this file.
/// </summary>
internal sealed record SkeletonDescription(string Name, ImmutableArray<SkeletonBone> Bones)
{
    private static readonly ConditionalWeakTable<SkeletonDescription, PoseRig> Rigs = new();

    /// <summary>The skeleton as the solvers take it: made once, as it keeps what they work out from it.</summary>
    public static implicit operator PoseRig(SkeletonDescription skeleton) => Rigs.GetValue(skeleton, static description =>
        new PoseRig(description.Name, [.. description.Bones.Select(bone => new RigBone(bone.Name, bone.Parent, MotionTransform.From(bone.Reference)))]));

    /// <summary>Every bone's model-space transform in the skeleton's rest pose.</summary>
    public MotionTransform[] RestModel() =>
        MotionMath.ModelSpace(this, Bones.Select(bone => MotionTransform.From(bone.Reference)).ToArray());

    /// <summary>
    /// A fingerprint of the rest pose, 16 hex digits: the bones' names, parents and reference transforms in order, to the bit. The same one means
    /// the same bones resting in the same places, whatever file or mod they come from.
    /// </summary>
    public string RestHash()
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes, Encoding.UTF8);
        foreach (var (name, parent, (position, rotation, scale)) in Bones)
        {
            writer.Write(name);
            writer.Write(parent);
            foreach (var value in (ReadOnlySpan<float>)[position.X, position.Y, position.Z, rotation.X, rotation.Y, rotation.Z, rotation.W, scale.X, scale.Y, scale.Z])
                writer.Write(value);
        }
        writer.Flush();
        return Convert.ToHexString(SHA256.HashData(bytes.ToArray()), 0, 8);
    }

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
