namespace InstantPose.Posing;

/// <summary>
/// What tells one partial skeleton from the next in the same partial slot: the skeleton resource's id (as
/// Ktisis compares it, <c>EntityPose.UpdatePartial</c>), the Havok skeleton's address and its bone count.
/// The address is a value to compare, never followed. No game access: the offline tests compile this file.
/// </summary>
internal readonly record struct PartialIdentity(uint ResourceId, nint HavokSkeleton, int BoneCount)
{
    /// <summary>
    /// What to do with a partial's bone data given what the game shows this frame. A missing pose under the same
    /// resource keeps the bones (a redraw leaves a frame or two without a pose); a new resource without a pose
    /// clears them; a readable pose that differs in any part from the last one rebuilds them.
    /// </summary>
    public static PartialChange Compare(PartialIdentity? previous, uint resourceId, bool posePresent, nint havokSkeleton, int boneCount)
    {
        if (!posePresent)
        {
            if (previous is { } last && last.ResourceId == resourceId)
                return PartialChange.Keep;
            return PartialChange.Clear;
        }
        return previous == new PartialIdentity(resourceId, havokSkeleton, boneCount) ? PartialChange.Keep : PartialChange.Rebuild;
    }
}

internal enum PartialChange
{
    /// <summary>The bone data still fits.</summary>
    Keep,

    /// <summary>Read the bones again from the current pose.</summary>
    Rebuild,

    /// <summary>A different resource with no readable pose yet: drop the bones.</summary>
    Clear,
}
