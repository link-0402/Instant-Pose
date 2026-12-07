namespace InstantPose.Posing;

/// <summary>
/// The bone data of one partial skeleton (body, face, hair, gear) as last read from the game, with the identity it
/// was read under. It holds names and indices only, never a pointer: the pose is read again each frame.
/// Adapted from Brio's <c>PartialSkeleton</c>. No game access: the offline tests compile this file.
/// </summary>
internal sealed class PartialSkeleton
{
    private Dictionary<string, int>? byName;

    private PartialSkeleton(int index, PartialIdentity identity, string fileName, Bone[] bones, short connectedParentBoneIndex, short connectedBoneIndex,
        SkeletonDescription? description)
    {
        Index = index;
        Identity = identity;
        FileName = fileName;
        Bones = bones;
        ConnectedParentBoneIndex = connectedParentBoneIndex;
        ConnectedBoneIndex = connectedBoneIndex;
        Description = description;
        IdText = $"0x{identity.ResourceId:X8}";
        BoneCountText = bones.Length.ToString(System.Globalization.CultureInfo.InvariantCulture);
        foreach (var bone in bones)
            if (bone.IsPartialRoot)
                RootBones.Add(bone);
    }

    /// <summary>The partial's index in the game's render skeleton.</summary>
    public int Index { get; }

    public PartialIdentity Identity { get; }

    /// <summary>The resource id in hex, made once for the debug view.</summary>
    public string IdText { get; }

    public string BoneCountText { get; }

    /// <summary>The skeleton resource's game path, empty when it has none.</summary>
    public string FileName { get; }

    /// <summary>The bones by index, empty while the partial has no readable pose.</summary>
    public Bone[] Bones { get; }

    public List<Bone> RootBones { get; } = [];

    /// <summary>The body bone this partial hangs from, as the game links them (Brio's single-root case).</summary>
    public short ConnectedParentBoneIndex { get; }

    /// <summary>This partial's bone that hangs from <see cref="ConnectedParentBoneIndex"/>.</summary>
    public short ConnectedBoneIndex { get; }

    /// <summary>Whether the draw object is a human's (body, face, hair, met, top by index).</summary>
    public bool Human { get; private init; }

    /// <summary>Whether the last frame had a readable pose for this partial.</summary>
    public bool PosePresent { get; set; }

    /// <summary>
    /// The partial for the solvers, with the skeleton's reference pose read when the partial was built; null when the
    /// skeleton had none of the right length (see <see cref="SkeletonDescription.Describe"/>).
    /// </summary>
    public SkeletonDescription? Description { get; }

    /// <summary>
    /// Builds the tree from the Havok skeleton's names and parent indices. A parent index outside the skeleton
    /// or pointing at the bone itself makes that bone a root rather than following it. <paramref name="reference"/>
    /// is the skeleton's reference pose in local space, kept in <see cref="Description"/>. <paramref name="human"/> says the draw object is a
    /// human's (<see cref="HiddenJaw"/>). <paramref name="attached"/> says the skeleton hangs on another (<see cref="SlotChoice.Attached"/>): the
    /// body partial's root then shows.
    /// </summary>
    public static PartialSkeleton Build(int index, PartialIdentity identity, string fileName, IReadOnlyList<string> names,
        IReadOnlyList<short> parents, short connectedParentBoneIndex, short connectedBoneIndex, IReadOnlyList<MotionTransform>? reference = null, bool human = false,
        bool attached = false)
    {
        var count = Math.Min(names.Count, parents.Count);
        var bones = new Bone[count];
        for (var i = 0; i < count; i++)
        {
            int parent = parents[i];
            if (parent >= count || parent == i)
                parent = -1;
            bones[i] = new Bone(i, names[i], index, parent < 0 ? -1 : parent, HiddenJaw(index, human, names[i]), attached && index == 0 && parent < 0);
        }
        foreach (var bone in bones)
        {
            if (bone.IsPartialRoot)
                continue;
            bone.Parent = bones[bone.ParentIndex];
            bone.Parent.Children.Add(bone);
        }
        var description = SkeletonDescription.Describe(fileName, names, parents, reference);
        return new PartialSkeleton(index, identity, fileName, bones, connectedParentBoneIndex, connectedBoneIndex, description) { PosePresent = count > 0, Human = human };
    }

    /// <summary>
    /// Whether <paramref name="bone"/> is the old jaw Brio hides: <c>j_ago</c> in partial 0 of a human (Brio checks the draw object's
    /// model type too, not the skeleton's file, which a mod's redirect puts anywhere).
    /// </summary>
    public static bool HiddenJaw(int partial, bool human, string bone) => partial == 0 && human && bone == "j_ago";

    /// <summary>A partial under <paramref name="identity"/> whose pose can't be read yet: no bones.</summary>
    public static PartialSkeleton Empty(int index, PartialIdentity identity, string fileName) =>
        new(index, identity, fileName, [], -1, -1, null);

    public Bone? Find(string name)
    {
        foreach (var bone in Bones)
            if (bone.Name == name)
                return bone;
        return null;
    }

    /// <summary>The index of the first bone with this name, or -1. The lookup is built on first use.</summary>
    public int IndexOf(string name)
    {
        if (byName == null)
        {
            byName = new Dictionary<string, int>(Bones.Length, StringComparer.Ordinal);
            foreach (var bone in Bones)
                byName.TryAdd(bone.Name, bone.Index);
        }
        return byName.TryGetValue(name, out var index) ? index : -1;
    }
}
