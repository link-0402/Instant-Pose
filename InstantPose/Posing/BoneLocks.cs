namespace InstantPose.Posing;

/// <summary>
/// The bones locked for this GPose session, by bone key. A locked bone keeps its own (local) pose: the gizmo, the ball and the
/// fields can't take it, an edit of several bones leaves it out, the resets keep its edit, and an IK solve that would turn it runs
/// without IK (<see cref="IkDrag"/>). It still follows its parent, as every bone below an edited one does. Brio has a lock flag on its
/// bones that nothing sets (<c>Game/Posing/Skeletons/Bone.cs</c>, <c>Freeze</c>); this is built new. Pure; the offline tests compile it.
/// </summary>
internal sealed class BoneLocks
{
    private readonly HashSet<BoneKey> locked = [];

    /// <summary>Goes up whenever a lock changes.</summary>
    public int Version { get; private set; }

    public int Count => locked.Count;

    public bool IsLocked(BoneKey key) => locked.Contains(key);

    /// <summary>Locks or unlocks a bone; true when that changed anything.</summary>
    public bool Set(BoneKey key, bool on)
    {
        var changed = on ? locked.Add(key) : locked.Remove(key);
        if (changed)
            Version++;
        return changed;
    }

    /// <summary>The actor's locked bones, sorted by partial and name.</summary>
    public BoneKey[] Actor(int objectIndex) =>
        [.. locked.Where(key => key.ObjectIndex == objectIndex).OrderBy(key => key.Partial).ThenBy(key => key.Bone, StringComparer.Ordinal)];

    /// <summary>Forgets an actor that went: the next one at its index starts with nothing locked.</summary>
    public void ForgetActor(int objectIndex)
    {
        if (locked.RemoveWhere(key => key.ObjectIndex == objectIndex) > 0)
            Version++;
    }

    public void Clear()
    {
        if (locked.Count == 0)
            return;
        locked.Clear();
        Version++;
    }

    /// <summary><paramref name="bones"/> without the ones <paramref name="isLocked"/> holds, in their order.</summary>
    public static int[] Free(IEnumerable<int> bones, Func<int, bool> isLocked) => [.. bones.Where(bone => !isLocked(bone))];

    /// <summary>The first of <paramref name="bones"/> that <paramref name="isLocked"/> holds, or -1.</summary>
    public static int FirstLocked(IEnumerable<int> bones, Func<int, bool> isLocked)
    {
        foreach (var bone in bones)
            if (isLocked(bone))
                return bone;
        return -1;
    }

    /// <summary>A reset's choice of edits <paramref name="which"/> without the locked bones' edits.</summary>
    public Func<BoneKey, bool> Except(Func<BoneKey, bool> which) => key => which(key) && !locked.Contains(key);
}
