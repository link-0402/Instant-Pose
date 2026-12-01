namespace InstantPose.Posing;

/// <summary>Which bone an edit belongs to: the actor's object index, the skeleton slot, the partial and the bone's name.</summary>
internal readonly record struct BoneKey(int ObjectIndex, SkeletonSlot Slot, int Partial, string Bone)
{
    public PartialKey PartialKey => new(ObjectIndex, Slot, Partial);
}

/// <summary>One partial skeleton of one actor: the object index, the skeleton slot and the partial's index.</summary>
internal readonly record struct PartialKey(int ObjectIndex, SkeletonSlot Slot, int Partial);

/// <summary>One stored edit.</summary>
internal readonly record struct BoneEdit(BoneKey Key, BoneOffset Offset);

/// <summary>
/// The bone edits, keyed by name so they survive a partial being rebuilt (Brio keys its store the same way,
/// <c>PoseInfo.BonePoseInfoId</c>). Writes may come from any thread and take a lock; the writer reads
/// <see cref="Snapshot"/>, an array that is replaced, never changed, so reading it needs no lock. One offset per
/// bone: a new edit replaces the old one rather than stacking. No game access: the offline tests compile this file.
/// </summary>
internal sealed class EditStore
{
    private static readonly Comparison<BoneEdit> Order = (a, b) =>
    {
        var c = a.Key.ObjectIndex.CompareTo(b.Key.ObjectIndex);
        if (c == 0)
            c = a.Key.Slot.CompareTo(b.Key.Slot);
        if (c == 0)
            c = a.Key.Partial.CompareTo(b.Key.Partial);
        return c != 0 ? c : string.CompareOrdinal(a.Key.Bone, b.Key.Bone);
    };

    private readonly Lock gate = new();
    private readonly Dictionary<BoneKey, BoneOffset> edits = [];
    private volatile BoneEdit[] snapshot = [];

    /// <summary>Every edit, ordered by actor, slot, partial, then bone name. Never changed after it is published.</summary>
    public BoneEdit[] Snapshot => snapshot;

    public int Count => snapshot.Length;

    /// <summary>
    /// Stores <paramref name="offset"/> for the bone; an identity offset removes the edit. False for an invalid offset
    /// or a key the writer couldn't use (no name, a slot that doesn't exist, a negative index or partial).
    /// </summary>
    public bool Set(BoneKey key, BoneOffset offset)
    {
        if (!offset.IsValid || !IsUsable(key))
            return false;
        lock (gate)
        {
            if (offset.IsIdentity)
                edits.Remove(key);
            else
                edits[key] = offset;
            Publish();
        }
        return true;
    }

    /// <summary>The bone's edit, identity when there is none.</summary>
    public BoneOffset Get(BoneKey key)
    {
        lock (gate)
            return edits.TryGetValue(key, out var offset) ? offset : BoneOffset.Identity;
    }

    public bool Clear(BoneKey key)
    {
        lock (gate)
        {
            if (!edits.Remove(key))
                return false;
            Publish();
            return true;
        }
    }

    /// <summary>Drops every edit of the actor at <paramref name="objectIndex"/>; the number dropped.</summary>
    public int ClearActor(int objectIndex) => ClearActor(objectIndex, _ => true);

    /// <summary>Drops the edits of the actor at <paramref name="objectIndex"/> that <paramref name="which"/> picks; the number dropped.</summary>
    public int ClearActor(int objectIndex, Func<BoneKey, bool> which)
    {
        lock (gate)
        {
            var removed = 0;
            foreach (var key in edits.Keys.Where(key => key.ObjectIndex == objectIndex && which(key)).ToArray())
                removed += edits.Remove(key) ? 1 : 0;
            if (removed > 0)
                Publish();
            return removed;
        }
    }

    /// <summary>
    /// Replaces every edit of <paramref name="partial"/> with <paramref name="offsets"/> (bone name and offset; identity
    /// offsets are left out) in one step, so the writer never sees half of it. False, changing nothing, when an offset is
    /// invalid or a key unusable.
    /// </summary>
    public bool ReplacePartial(PartialKey partial, IReadOnlyList<(string Bone, BoneOffset Offset)> offsets)
    {
        if (!IsUsable(partial))
            return false;
        foreach (var (bone, offset) in offsets)
            if (!offset.IsValid || string.IsNullOrEmpty(bone))
                return false;
        lock (gate)
        {
            foreach (var key in edits.Keys.Where(key => key.PartialKey == partial).ToArray())
                edits.Remove(key);
            foreach (var (bone, offset) in offsets)
                if (!offset.IsIdentity)
                    edits[new BoneKey(partial.ObjectIndex, partial.Slot, partial.Partial, bone)] = offset;
            Publish();
        }
        return true;
    }

    /// <summary>Puts the actor's edits back as they were in <paramref name="snapshot"/>, an earlier <see cref="Snapshot"/>; other actors keep theirs.</summary>
    public void RestoreActor(int objectIndex, BoneEdit[] snapshot)
    {
        lock (gate)
        {
            foreach (var key in edits.Keys.Where(key => key.ObjectIndex == objectIndex).ToArray())
                edits.Remove(key);
            foreach (var edit in ActorEdits(snapshot, objectIndex))
                edits[edit.Key] = edit.Offset;
            Publish();
        }
    }

    /// <summary>The actor's edits in <paramref name="snapshot"/>, which is ordered by actor first.</summary>
    public static ReadOnlySpan<BoneEdit> ActorEdits(BoneEdit[] snapshot, int objectIndex)
    {
        var start = 0;
        while (start < snapshot.Length && snapshot[start].Key.ObjectIndex < objectIndex)
            start++;
        var end = start;
        while (end < snapshot.Length && snapshot[end].Key.ObjectIndex == objectIndex)
            end++;
        return snapshot.AsSpan(start, end - start);
    }

    /// <summary>Whether two snapshots hold the same edits for the actor.</summary>
    public static bool SameActor(BoneEdit[] a, BoneEdit[] b, int objectIndex) =>
        ActorEdits(a, objectIndex).SequenceEqual(ActorEdits(b, objectIndex));

    public int ClearAll()
    {
        lock (gate)
        {
            var removed = edits.Count;
            edits.Clear();
            Publish();
            return removed;
        }
    }

    public static bool IsUsable(BoneKey key) => !string.IsNullOrEmpty(key.Bone) && IsUsable(key.PartialKey);

    public static bool IsUsable(PartialKey key) => Enum.IsDefined(key.Slot) && key.Partial >= 0 && key.ObjectIndex >= 0;

    private void Publish()
    {
        var next = new BoneEdit[edits.Count];
        var i = 0;
        foreach (var (key, offset) in edits)
            next[i++] = new BoneEdit(key, offset);
        Array.Sort(next, Order);
        snapshot = next;
    }
}
