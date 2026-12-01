namespace InstantPose.Posing;

/// <summary>
/// One bone of a partial skeleton: its name and its place in the tree. A partial's root is linked to the body
/// bone it hangs from (<see cref="Skeleton.Link"/>), so <see cref="Parent"/> can lie in another partial.
/// Adapted from Brio's <c>Bone</c>. No game access: the offline tests compile this file.
/// </summary>
internal sealed class Bone(int index, string name, int partialIndex, int parentIndex, bool hidden = false, bool shownRoot = false)
{
    /// <summary>The bone's index in its partial's Havok skeleton.</summary>
    public int Index { get; } = index;

    public string Name { get; } = name;

    /// <summary>The partial's index in the game's render skeleton (0 is the body).</summary>
    public int PartialIndex { get; } = partialIndex;

    /// <summary>The parent's index in the same partial, -1 for a root.</summary>
    public int ParentIndex { get; } = parentIndex;

    public Bone? Parent { get; internal set; }

    public List<Bone> Children { get; } = [];

    public bool IsPartialRoot => ParentIndex < 0;

    /// <summary>The body partial's root, the root of the whole skeleton.</summary>
    public bool IsSkeletonRoot => IsPartialRoot && PartialIndex == 0;

    /// <summary>
    /// Brio hides partial roots: each copies a body bone (the face partial's <c>j_kao</c>, for one), and the old jaw <c>j_ago</c> in a
    /// human's body partial (<c>Game/Posing/Skeletons/Bone.cs</c>, <c>IsHidden</c>; see <see cref="PartialSkeleton.HiddenJaw"/>). The root of a
    /// skeleton attached to another (a weapon's, a prop's, an ornament's: <c>shownRoot</c>) shows, as Brio shows it.
    /// </summary>
    public bool IsHidden => IsPartialRoot && !shownRoot || hidden;
}
