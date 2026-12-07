namespace InstantPose.Posing;

/// <summary>
/// One hair chain for the Hair view: its bones from the top down, and the hair bone it branches from (null for a chain that starts the hair).
/// </summary>
internal sealed record HairChain(Bone? From, IReadOnlyList<Bone> Bones);

/// <summary>
/// The hair bones of a skeleton as chains, for the posing window's Hair view. Not by name alone, so custom skeletons (Instant Edit's, Magic
/// Fit's, a hair mod's own bones) show: every shown bone of a hair partial (a human's partial 2, or a skeleton file under <c>/hair/</c>; a
/// modded file's name is its disk path, so the slot decides for humans), every shown bone named as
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

    /// <summary>Whether <paramref name="partial"/> is a hair skeleton: a human's partial 2 (body, face, hair, met, top), or a hair file.</summary>
    public static bool HairPartial(PartialSkeleton? partial) => partial != null && (partial.Human && partial.Index == 2 || HairFile(partial.FileName));

    /// <summary>Whether <paramref name="bone"/> is a hair bone of <paramref name="model"/> by the rules above.</summary>
    public static bool IsHair(Skeleton model, Bone bone)
    {
        if (bone.IsHidden)
            return false;
        for (Bone? at = bone; at != null; at = BoneTree.VisibleParent(at))
            if (HairPartial(model.Partial(at.PartialIndex)) || Prefixes.Any(prefix => at.Name.StartsWith(prefix, StringComparison.Ordinal)))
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

    /// <summary>
    /// The chains from <see cref="Build"/> as columns: each chain that starts the hair with the chains branching from it right after it (as
    /// built), these groups ordered by <paramref name="key"/> of their first bone (left to right on the screen), unknown keys last.
    /// </summary>
    public static List<HairChain> Ordered(IReadOnlyList<HairChain> chains, Func<Bone, float?> key)
    {
        var groups = new List<List<HairChain>>();
        foreach (var chain in chains)
            if (chain.From == null || groups.Count == 0)
                groups.Add([chain]);
            else
                groups[^1].Add(chain);
        return [.. groups.OrderBy(group => key(group[0].Bones[0]) ?? float.MaxValue).SelectMany(group => group)];
    }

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
