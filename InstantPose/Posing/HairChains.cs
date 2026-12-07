namespace InstantPose.Posing;

/// <summary>
/// One hair chain for the Hair view: its bones from the top down, and the hair bone it branches from (null for a chain that starts the hair).
/// </summary>
internal sealed record HairChain(Bone? From, IReadOnlyList<Bone> Bones);

/// <summary>
/// The hair bones of a skeleton as chains, for the posing window's Hair view. Not by name alone, so custom skeletons (Instant Edit's, Magic
/// Fit's, a hair mod's own bones) show: every shown bone of a hair partial (its skeleton file under <c>/hair/</c>), every shown bone named as
/// Brio's hair category names them (<c>j_kami_</c>, <c>j_ex_h</c>, <c>j_ex_met_va</c>, in any partial), and every shown bone under one of those.
/// A chain follows a bone's hair children down while there is one; at a fork the child with the longest run below carries the chain on and each
/// other starts a chain of its own. Pure; the offline tests compile this file.
/// </summary>
internal static class HairChains
{
    /// <summary>Brio's hair category's name prefixes (<c>BoneCategories.json</c>, "hair").</summary>
    public static readonly string[] Prefixes = ["j_kami_", "j_ex_h", "j_ex_met_va"];

    /// <summary>Whether a skeleton file is a hair skeleton (<c>chara/human/c1401/skeleton/hair/h0001/...</c>).</summary>
    public static bool HairFile(string? fileName) => fileName?.Contains("/hair/", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Whether <paramref name="bone"/> is a hair bone of <paramref name="model"/> by the rules above.</summary>
    public static bool IsHair(Skeleton model, Bone bone)
    {
        if (bone.IsHidden)
            return false;
        for (Bone? at = bone; at != null; at = BoneTree.VisibleParent(at))
            if (HairFile(model.Partial(at.PartialIndex)?.FileName) || Prefixes.Any(prefix => at.Name.StartsWith(prefix, StringComparison.Ordinal)))
                return true;
        return false;
    }

    /// <summary>
    /// The hair's chains, roots first in skeleton order, each followed by the chains branching from it. <paramref name="shows"/> leaves out
    /// bones the window hides (the NSFW switch, Only moved); a chain runs on through a bone it leaves out.
    /// </summary>
    public static List<HairChain> Build(Skeleton model, Func<Bone, bool>? shows = null)
    {
        var hair = new HashSet<Bone>();
        foreach (var partial in model.Partials)
            if (partial != null)
                foreach (var bone in partial.Bones)
                    if (IsHair(model, bone))
                        hair.Add(bone);
        var chains = new List<HairChain>();
        var below = new Dictionary<Bone, int>();
        foreach (var bone in hair)
            if (BoneTree.VisibleParent(bone) is not { } parent || !hair.Contains(parent))
                Walk(bone, null, hair, below, chains, shows);
        return chains;
    }

    /// <summary>The chains in <paramref name="chains"/> ordered by <paramref name="key"/> of each chain's first bone (left to right on the screen), unknown keys last.</summary>
    public static List<HairChain> Ordered(IEnumerable<HairChain> chains, Func<Bone, float?> key) =>
        [.. chains.OrderBy(chain => chain.Bones.Count > 0 && key(chain.Bones[0]) is { } value ? value : float.MaxValue)];

    private static void Walk(Bone start, Bone? from, HashSet<Bone> hair, Dictionary<Bone, int> below, List<HairChain> chains, Func<Bone, bool>? shows)
    {
        var bones = new List<Bone>();
        var forks = new List<(Bone? From, Bone Child)>();
        var children = new List<Bone>();
        for (Bone? at = start; at != null;)
        {
            if (shows?.Invoke(at) != false)
                bones.Add(at);
            children.Clear();
            BoneTree.VisibleChildren(at, children);
            children.RemoveAll(child => !hair.Contains(child));
            if (children.Count == 0)
                break;
            var next = children.MaxBy(child => Depth(child, hair, below))!;
            // A fork hangs from the last shown bone at or above it.
            foreach (var child in children)
                if (child != next)
                    forks.Add((bones.LastOrDefault() ?? from, child));
            at = next;
        }
        // A chain whose bones are all left out isn't listed; its forks still are.
        if (bones.Count > 0)
            chains.Add(new HairChain(from, bones));
        foreach (var (fork, child) in forks)
            Walk(child, fork, hair, below, chains, shows);
    }

    /// <summary>How many hair bones run below <paramref name="bone"/> on its longest way down, itself counted.</summary>
    private static int Depth(Bone bone, HashSet<Bone> hair, Dictionary<Bone, int> below)
    {
        if (below.TryGetValue(bone, out var known))
            return known;
        var children = new List<Bone>();
        BoneTree.VisibleChildren(bone, children);
        var deepest = 0;
        foreach (var child in children)
            if (hair.Contains(child))
                deepest = Math.Max(deepest, Depth(child, hair, below));
        return below[bone] = deepest + 1;
    }
}
