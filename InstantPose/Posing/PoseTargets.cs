using System.Numerics;

namespace InstantPose.Posing;

/// <summary>
/// Target poses for the common edits, each built from a pose in model space (the one a gesture hands its change, see
/// <see cref="GestureMode"/>) with the whole change since the gesture began, so a drag never drifts, and the edit picks
/// <see cref="PoseGestures.Clear"/> takes. The bones below an edited one follow it: each keeps its local transform from
/// the pose it was built from. Every other bone is copied as it was. No game access: the offline tests compile this file.
/// </summary>
internal static class PoseTargets
{
    /// <summary><paramref name="pose"/> with <paramref name="bone"/> turned by <paramref name="turn"/> in model space (multiplied on the left), about its own position.</summary>
    public static MotionTransform[] Turned(PartialSkeleton partial, MotionTransform[] pose, int bone, Quaternion turn)
    {
        var target = (MotionTransform[])pose.Clone();
        target[bone] = pose[bone] with { Rotation = Quaternion.Normalize(turn * pose[bone].Rotation) };
        Follow(partial, pose, target, bone);
        return target;
    }

    /// <summary><paramref name="pose"/> with <paramref name="bone"/> moved by <paramref name="delta"/> in model space.</summary>
    public static MotionTransform[] Moved(PartialSkeleton partial, MotionTransform[] pose, int bone, Vector3 delta)
    {
        var target = (MotionTransform[])pose.Clone();
        target[bone] = pose[bone] with { Position = pose[bone].Position + delta };
        Follow(partial, pose, target, bone);
        return target;
    }

    /// <summary>
    /// <paramref name="pose"/> with <paramref name="bone"/>'s scale multiplied by <paramref name="factor"/> along its own
    /// axes. The bones below keep their model transforms, as the writer scales a bone alone.
    /// </summary>
    public static MotionTransform[] Scaled(MotionTransform[] pose, int bone, Vector3 factor)
    {
        var target = (MotionTransform[])pose.Clone();
        target[bone] = pose[bone] with { Scale = pose[bone].Scale * factor };
        return target;
    }

    /// <summary>
    /// <paramref name="pose"/> with <paramref name="bone"/> placed and turned as its reference local transform puts it
    /// under its parent (reset to rest). Its scale stays as it was. Null when the partial has no reference pose.
    /// </summary>
    public static MotionTransform[]? AtRest(PartialSkeleton partial, MotionTransform[] pose, int bone)
    {
        if (partial.Description is not { } skeleton)
            return null;
        var reference = MotionTransform.From(skeleton.Bones[bone].Reference);
        var parent = partial.Bones[bone].ParentIndex;
        var rest = parent < 0 ? reference : MotionMath.Compose(pose[parent], reference);
        var target = (MotionTransform[])pose.Clone();
        target[bone] = rest with { Scale = pose[bone].Scale };
        Follow(partial, pose, target, bone);
        return target;
    }

    /// <summary>
    /// <paramref name="pose"/> with each bone of <paramref name="turns"/> (bone index to its local rotation under its parent, as
    /// <see cref="HandShapes.Targets"/> gives them) turned to it about its own position, parents first, so a finger's b bone stands on
    /// its a bone's new turn. The bones below follow; every other bone is copied as it was.
    /// </summary>
    public static MotionTransform[] WithLocalTurns(PartialSkeleton partial, MotionTransform[] pose, IReadOnlyDictionary<int, Quaternion> turns)
    {
        var target = pose;
        foreach (var (bone, local) in turns.OrderBy(pair => pair.Key))
        {
            var parent = partial.Bones[bone].ParentIndex;
            var want = Quaternion.Normalize((parent < 0 ? Quaternion.Identity : Quaternion.Normalize(target[parent].Rotation)) * local);
            target = Turned(partial, target, bone, Quaternion.Normalize(want * Quaternion.Inverse(Quaternion.Normalize(target[bone].Rotation))));
        }
        return target;
    }

    /// <summary>Picks one bone's edit.</summary>
    public static Func<BoneKey, bool> OneBone(BoneKey bone) => key => key == bone;

    /// <summary>Picks every edit of one partial.</summary>
    public static Func<BoneKey, bool> OnePartial(PartialKey partial) => key => key.PartialKey == partial;

    /// <summary>Picks every edit of the actor.</summary>
    public static Func<BoneKey, bool> WholeActor { get; } = _ => true;

    /// <summary>
    /// Picks the face: the body's <c>j_kao</c> and every bone below it, in the body and in the partials hung on it (face,
    /// hair), as Brio's <c>Bone.IsFaceBone</c> tells them. <paramref name="body"/> is the actor's body slot skeleton.
    /// </summary>
    public static Func<BoneKey, bool> Face(Skeleton body)
    {
        var face = new HashSet<(int Partial, string Bone)>();
        if (body.Partial(0)?.Find("j_kao") is { } head)
        {
            var open = new Stack<Bone>();
            open.Push(head);
            while (open.Count > 0)
            {
                var bone = open.Pop();
                if (!face.Add((bone.PartialIndex, bone.Name)))
                    continue;
                foreach (var child in bone.Children)
                    open.Push(child);
            }
        }
        return key => key.Slot == SkeletonSlot.Body && face.Contains((key.Partial, key.Bone));
    }

    /// <summary>Recomputes every bone below <paramref name="bone"/> in <paramref name="target"/> from its local transform in <paramref name="from"/>, parents first.</summary>
    private static void Follow(PartialSkeleton partial, MotionTransform[] from, MotionTransform[] target, int bone)
    {
        var below = new bool[from.Length];
        below[bone] = true;
        for (var b = bone + 1; b < from.Length; b++)
        {
            var parent = partial.Bones[b].ParentIndex;
            if (parent < 0 || parent >= b || !below[parent])
                continue;
            below[b] = true;
            target[b] = MotionMath.Compose(target[parent], MotionMath.Relative(from[parent], from[b]));
        }
    }
}
