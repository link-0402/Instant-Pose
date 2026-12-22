namespace InstantPose.Posing;

/// <summary>
/// One render skeleton (an actor's body, a weapon, a prop or an ornament) as names and trees, partial by partial
/// in the game's order. Adapted from Brio's <c>Skeleton</c>, which builds the whole skeleton once and keeps its
/// <c>hkaPose</c> pointers; here each partial is rebuilt on its own when its identity changes, and no pointer is
/// kept. No game access: the offline tests compile this file.
/// </summary>
internal sealed class Skeleton
{
    private readonly List<PartialSkeleton?> partials = [];

    /// <summary>The partials by the game's index; null where none has been read.</summary>
    public IReadOnlyList<PartialSkeleton?> Partials => partials;

    public int BoneCount
    {
        get
        {
            var count = 0;
            foreach (var partial in partials)
                count += partial?.Bones.Length ?? 0;
            return count;
        }
    }

    public PartialSkeleton? Partial(int index) => (uint)index < (uint)partials.Count ? partials[index] : null;

    /// <summary>Each partial's rest pose by its index (<see cref="SkeletonDescription.RestHash"/>); one without a rest pose isn't there.</summary>
    public Dictionary<int, string> Rests() =>
        partials.Where(partial => partial?.Description != null).ToDictionary(partial => partial!.Index, partial => partial!.Description!.RestHash());

    /// <summary>Puts <paramref name="partial"/> at its index, growing the list as needed. Call <see cref="Link"/> after.</summary>
    public void Set(PartialSkeleton partial)
    {
        while (partials.Count <= partial.Index)
            partials.Add(null);
        partials[partial.Index] = partial;
    }

    /// <summary>Drops partials from <paramref name="count"/> on. True when any was dropped.</summary>
    public bool Truncate(int count)
    {
        count = Math.Max(0, count);
        if (partials.Count <= count)
            return false;
        partials.RemoveRange(count, partials.Count - count);
        return true;
    }

    /// <summary>
    /// Hangs each partial's roots on the body, as Brio does: a partial with one root by the game's connected bone
    /// indices, one with several by matching names in the body. Brio would also re-parent a connected bone that is
    /// not a root; that would cut it from its own tree, so it is skipped here. Old links are cleared first.
    /// </summary>
    public void Link()
    {
        var body = Partial(0);
        if (body != null)
            foreach (var bone in body.Bones)
                bone.Children.RemoveAll(child => child.PartialIndex != 0);
        for (var p = 1; p < partials.Count; p++)
        {
            var partial = partials[p];
            if (partial == null)
                continue;
            foreach (var root in partial.RootBones)
                root.Parent = null;
            if (body == null || body.Bones.Length == 0)
                continue;
            if (partial.RootBones.Count == 1)
            {
                if ((uint)partial.ConnectedBoneIndex >= (uint)partial.Bones.Length
                    || (uint)partial.ConnectedParentBoneIndex >= (uint)body.Bones.Length)
                    continue;
                var bone = partial.Bones[partial.ConnectedBoneIndex];
                if (!bone.IsPartialRoot)
                    continue;
                Attach(bone, body.Bones[partial.ConnectedParentBoneIndex]);
            }
            else
            {
                foreach (var root in partial.RootBones)
                    if (body.Find(root.Name) is { } parent)
                        Attach(root, parent);
            }
        }
    }

    /// <summary>The first bone with this name that isn't hidden, partial by partial (Brio's <c>GetFirstVisibleBone</c>).</summary>
    public Bone? FirstVisible(string name)
    {
        foreach (var partial in partials)
        {
            if (partial?.Find(name) is { IsHidden: false } bone)
                return bone;
        }
        return null;
    }

    /// <summary>The names of every bone that isn't hidden.</summary>
    public IEnumerable<string> VisibleBoneNames()
    {
        foreach (var partial in partials)
        {
            if (partial == null)
                continue;
            foreach (var bone in partial.Bones)
                if (!bone.IsHidden)
                    yield return bone.Name;
        }
    }

    private static void Attach(Bone bone, Bone parent)
    {
        bone.Parent = parent;
        parent.Children.Add(bone);
    }
}
