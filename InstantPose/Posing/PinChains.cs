using System.Collections.Immutable;

namespace InstantPose.Posing;

/// <summary>How a pin bends the bones above it: as a two-bone limb, as a chain, or not at all.</summary>
internal enum PinChainShape : byte
{
    /// <summary>The pinned bone sits right under the body: nothing below the body can bend to hold it.</summary>
    None,
    /// <summary>A hand or a foot: the upper and lower limb bend the way the limb naturally does for the line to the aim, near the motion's own spot as the motion has them.</summary>
    Limb,
    /// <summary>Any other bone: the bend spreads over the chain.</summary>
    Chain,
}

/// <summary>
/// The bones a pin turns to hold <paramref name="End"/>, top first. For a limb, <paramref name="Root"/>
/// and <paramref name="Mid"/> are its upper and lower bones, the last two of <paramref name="Bones"/>,
/// and the bones before them sit above the limb; for a chain both are -1. Bones between the lower limb
/// bone and the end (the leg's calf link) keep their own motion and are not in the chain.
/// </summary>
internal sealed record PinChain(int End, PinChainShape Shape, ImmutableArray<int> Bones, int Root, int Mid);

/// <summary>
/// The bone a solve holds or drags and the top it bends up to (null: the default top), in place of Instant Edit's
/// <c>MotionPin</c>, which also carries a pin layer's keys, partner and riding bone.
/// </summary>
internal sealed record PinSpec(string Bone, string? Top = null);

/// <summary>
/// Which bones a pin bends to hold its bone, from the skeleton; resolved when the solve runs,
/// never stored. Nothing at or above the body (<see cref="Body"/>) ever turns: that would move the
/// whole character. Copied from Instant Edit's <c>Services/Animations/Motion/PinChains.cs</c> without its pin
/// layer checks. Pure; the offline tests compile this file.
/// </summary>
internal static class PinChains
{
    public const string FootL = "j_asi_d_l", FootR = "j_asi_d_r", HandL = "j_te_l", HandR = "j_te_r", Body = "n_hara", Hips = "j_kosi", Head = "j_kao";

    /// <summary>The upper and lower bones of the limb a hand or a foot ends, by the end's name; null for other bones.</summary>
    private static (string Upper, string Lower)? LimbOf(string bone) => bone switch
    {
        "j_te_l" => ("j_ude_a_l", "j_ude_b_l"),
        "j_te_r" => ("j_ude_a_r", "j_ude_b_r"),
        FootL => ("j_asi_a_l", "j_asi_b_l"),
        FootR => ("j_asi_a_r", "j_asi_b_r"),
        _ => null,
    };

    /// <summary>
    /// The chain <paramref name="pin"/> bends. Throws <see cref="MotionMath.Missing"/> for a pinned
    /// or top bone <paramref name="skeleton"/> lacks, and for a top that is not above the bone below the body.
    /// </summary>
    public static PinChain Chain(SkeletonDescription skeleton, PinSpec pin) => Chain(skeleton, MotionMath.Index(skeleton), pin, "A drag");

    /// <summary><see cref="Chain(SkeletonDescription, PinSpec)"/> with the skeleton's bone index already made (<see cref="MotionMath.Index"/>).</summary>
    public static PinChain Chain(SkeletonDescription skeleton, Dictionary<string, int> index, PinSpec pin) => Chain(skeleton, index, pin, "A drag");

    /// <summary>The bones <paramref name="bone"/> may bend up to, nearest first, stopping below the body (or the root).</summary>
    public static ImmutableArray<string> TopChoices(SkeletonDescription skeleton, string bone)
    {
        var index = MotionMath.Index(skeleton);
        return [.. Ancestors(skeleton, Find(index, bone)).Select(b => skeleton.Bones[b].Name)];
    }

    private static PinChain Chain(SkeletonDescription skeleton, Dictionary<string, int> index, PinSpec pin, string name)
    {
        var end = Find(index, pin.Bone);
        var ancestors = Ancestors(skeleton, end);
        int top;
        if (pin.Top == null)
            top = DefaultTop(skeleton, index, end);
        else
        {
            top = Find(index, pin.Top);
            if (!ancestors.Contains(top))
                throw new InvalidDataException(
                    $"{name} lets {BoneNames.Readable(pin.Bone)} bend up to {BoneNames.Readable(pin.Top)}, which isn't above it below the body.");
        }
        if (top < 0)
            return new PinChain(end, PinChainShape.None, [], -1, -1);
        // The path from the top down to the pinned bone's parent, top first.
        var path = ancestors.TakeWhile(b => b != top).Append(top).Reverse().ToList();
        if (Limb(skeleton, index, end) is var (root, mid) && path.Contains(root))
        {
            // The calf link between the knee and the ankle keeps its own motion.
            path = path.TakeWhile(b => b != mid).Append(mid).ToList();
            return new PinChain(end, PinChainShape.Limb, [.. path], root, mid);
        }
        return new PinChain(end, PinChainShape.Chain, [.. path], -1, -1);
    }

    /// <summary>The bone a face hangs from on a face skeleton: a drag never turns it, as that turns the whole face.</summary>
    public const string Face = "j_f_face";

    /// <summary>The jaw a face's tongue hangs from: a tongue's drag never turns it.</summary>
    public const string Jaw = "j_f_ago";

    /// <summary>Whether <paramref name="bone"/> is a face's tongue bone: its drag bends the tongue only, and its base slides (<see cref="PinSolver.ReachSliding"/>).</summary>
    public static bool Tongue(string bone) => bone.StartsWith("j_f_bero", StringComparison.Ordinal);

    /// <summary>
    /// The chain a gizmo drag on <paramref name="bone"/> bends, which may be longer than a pin's (<see cref="Chain(SkeletonDescription, Dictionary{string, int}, PinSpec)"/>):
    /// a hand or a foot bends its limb as a pin does; any other bone bends its strand up to the head or the bone where the skeleton
    /// forks (a hand, the chest, the hips), at least as far as a pin's default. Never the body, the root, a face's <see cref="Face"/> or, for the
    /// tongue, the <see cref="Jaw"/>: a bone right under those has nothing to bend. Throws <see cref="MotionMath.Missing"/> for a bone <paramref name="skeleton"/> lacks.
    /// </summary>
    public static PinChain DragChain(SkeletonDescription skeleton, Dictionary<string, int> index, string bone)
    {
        var end = Find(index, bone);
        if (Limb(skeleton, index, end) is not null)
            return Chain(skeleton, index, new PinSpec(bone), "A drag");
        var ancestors = Ancestors(skeleton, end);
        var tongue = Tongue(bone);
        var face = ancestors.FindIndex(b => skeleton.Bones[b].Name is var name && (name == Face || tongue && name == Jaw));
        if (face >= 0)
            ancestors.RemoveRange(face, ancestors.Count - face);
        if (ancestors.Count == 0)
            return new PinChain(end, PinChainShape.None, [], -1, -1);
        var branches = new int[skeleton.Bones.Length];
        var hasChildren = new bool[skeleton.Bones.Length];
        foreach (var b in skeleton.Bones)
            if (b.Parent >= 0)
                hasChildren[b.Parent] = true;
        for (var b = 0; b < skeleton.Bones.Length; b++)
            if (skeleton.Bones[b].Parent is var parent and >= 0 && hasChildren[b])
                branches[parent]++;
        // The head carries the face, and a limb bends only as a limb: a strand hanging from either (hair, an ear, toes) stops below it like one from a fork.
        var strand = ancestors.TakeWhile(b => branches[b] < 2 && skeleton.Bones[b].Name is var name && name != Head && !LimbBone(name)).Count();
        var length = Math.Min(ancestors.Count, Math.Max(strand, 2));
        return Chain(skeleton, index, new PinSpec(bone, skeleton.Bones[ancestors[length - 1]].Name), "A drag");
    }

    /// <summary>Whether <paramref name="bone"/> is a hand, a foot, or an upper or lower limb bone of one.</summary>
    private static bool LimbBone(string bone) =>
        LimbOf(bone) is not null || bone is "j_ude_a_l" or "j_ude_b_l" or "j_ude_a_r" or "j_ude_b_r" or "j_asi_a_l" or "j_asi_b_l" or "j_asi_a_r" or "j_asi_b_r";

    /// <summary>The default top: a limb's upper bone, else two bones up but never the body or above; -1 when nothing can bend.</summary>
    private static int DefaultTop(SkeletonDescription skeleton, Dictionary<string, int> index, int end)
    {
        if (Limb(skeleton, index, end) is var (root, _))
            return root;
        var ancestors = Ancestors(skeleton, end);
        return ancestors.Count == 0 ? -1 : ancestors[Math.Min(1, ancestors.Count - 1)];
    }

    /// <summary>A hand's or a foot's upper and lower limb bones, when both are above it, the lower one nearer.</summary>
    private static (int Root, int Mid)? Limb(SkeletonDescription skeleton, Dictionary<string, int> index, int end)
    {
        if (LimbOf(skeleton.Bones[end].Name) is not var (upper, lower) ||
            !index.TryGetValue(upper, out var root) || !index.TryGetValue(lower, out var mid))
            return null;
        var ancestors = Ancestors(skeleton, end);
        var at = ancestors.IndexOf(mid);
        return at >= 0 && ancestors.IndexOf(root) > at ? (root, mid) : null;
    }

    /// <summary><paramref name="bone"/>'s ancestors, nearest first, stopping before the body or the root.</summary>
    private static List<int> Ancestors(SkeletonDescription skeleton, int bone)
    {
        var ancestors = new List<int>();
        for (var b = (int)skeleton.Bones[bone].Parent; b >= 0 && skeleton.Bones[b].Parent >= 0 && skeleton.Bones[b].Name != Body; b = skeleton.Bones[b].Parent)
            ancestors.Add(b);
        return ancestors;
    }

    /// <summary>Whether <paramref name="bone"/> hangs below <paramref name="above"/>.</summary>
    public static bool IsBelow(SkeletonDescription skeleton, int bone, int above)
    {
        for (var b = (int)skeleton.Bones[bone].Parent; b >= 0; b = skeleton.Bones[b].Parent)
            if (b == above)
                return true;
        return false;
    }

    private static int Find(Dictionary<string, int> index, string bone) => index.TryGetValue(bone, out var b) ? b : throw MotionMath.Missing(bone);
}
