using System.Collections.Immutable;
using InstantPose.Posing.Contact;

namespace InstantPose.Posing;

/// <summary>
/// What a Drag on the hips or the head holds where it is, as the posing window's Hold boxes tick it: both feet and both hands
/// the skeleton has, then the other selected bones that can hold. Each is ticked unless the user unticked it; a head drag's hands
/// start unticked. Also a hand drag's Whole arm box and its Hold head box (<see cref="ArmReachSolver"/>), and its Hand contact box with its Fit
/// (<see cref="HandContactDrag"/>). Kept for each drag while the plugin
/// runs; not saved. Copied from Instant Edit's <c>Ui/Timeline/DragHolds.cs</c>. Pure; the offline tests compile this file.
/// </summary>
internal sealed class DragHolds
{
    /// <summary>The Whole arm box: whether a hand's drag lets the clavicle and the back help it reach (<see cref="IkMove.ArmReach"/>). Off at first.</summary>
    public bool WholeArm { get; set; }

    /// <summary>The Hold head box beside it: whether the head keeps its facing when the back helps. On at first.</summary>
    public bool ArmHoldsHead { get; set; } = true;

    /// <summary>The Hand contact box: whether a hand's drag settles its palm on a body near it (<see cref="HandContactDrag"/>). Off at first.</summary>
    public bool HandContact { get; set; }

    /// <summary>The Fit beside it: how close a settled palm rests.</summary>
    public ContactFit Fit { get; set; } = ContactFit.Natural;

    /// <summary>Whether a hand's drag settles its palm: the box as ticked, switched for the drag while its modifier (Alt) is <paramref name="held"/>.</summary>
    public bool ContactFor(bool held) => HandContact != held;

    /// <summary>The bones the Hold boxes always offer, when the skeleton has them and they can hold, with their labels.</summary>
    public static readonly ImmutableArray<(string Bone, string Label)> Ends =
        [(PinChains.FootL, "Left foot"), (PinChains.FootR, "Right foot"), ("j_te_l", "Left hand"), ("j_te_r", "Right hand")];

    // The bones unticked, for the hip drag and the head drag: at first the ends the drag's defaults leave out.
    private readonly HashSet<string> hipsOff = Unticked(HipSolver.Defaults), headOff = Unticked(HeadSolver.Defaults);
    // The last boxes found, for the skeleton, drag and selection they were found for: asked every frame.
    private (SkeletonDescription Skeleton, bool Head, string End, string[] Selected, ImmutableArray<string> Bones)? boxes;

    /// <summary>
    /// The bones the Hold boxes offer for a drag on the head or a bone of its back (<paramref name="head"/>, dragging <paramref name="end"/>)
    /// or the hips: the ends, then the other bones of <paramref name="selected"/>, each only when it holds on its own (a thigh, with nothing
    /// to bend, never shows). The head and its back share their ticks.
    /// </summary>
    public static ImmutableArray<string> Offered(SkeletonDescription skeleton, bool head, IEnumerable<string> selected, string end = PinChains.Head)
    {
        var offered = ImmutableArray.CreateBuilder<string>();
        foreach (var bone in Ends.Select(e => e.Bone).Concat(selected))
            if (!offered.Contains(bone) && Anchors(skeleton, head, [bone], end).Length == 1)
                offered.Add(bone);
        return offered.ToImmutable();
    }

    /// <summary>The boxes now, as <see cref="Offered"/> finds them.</summary>
    public ImmutableArray<string> Bones(SkeletonDescription skeleton, bool head, IReadOnlyList<string> selected, string end = PinChains.Head)
    {
        if (boxes is { } kept && ReferenceEquals(kept.Skeleton, skeleton) && kept.Head == head && kept.End == end && kept.Selected.SequenceEqual(selected))
            return kept.Bones;
        var bones = Offered(skeleton, head, selected, end);
        boxes = (skeleton, head, end, [.. selected], bones);
        return bones;
    }

    /// <summary>Whether <paramref name="bone"/>'s box is ticked.</summary>
    public bool Holds(bool head, string bone) => !(head ? headOff : hipsOff).Contains(bone);

    public void Hold(bool head, string bone, bool held)
    {
        var off = head ? headOff : hipsOff;
        if (held)
            off.Remove(bone);
        else
            off.Add(bone);
    }

    /// <summary>What the drag holds: the ticked boxes' bones as anchors.</summary>
    public ImmutableArray<HipAnchor> Anchors(SkeletonDescription skeleton, bool head, IReadOnlyList<string> selected, string end = PinChains.Head) =>
        Anchors(skeleton, head, Bones(skeleton, head, selected, end).Where(bone => Holds(head, bone)), end);

    /// <summary>A box's label: the end's short name, else the bone's.</summary>
    public static string Label(string bone) =>
        Ends.FirstOrDefault(end => end.Bone == bone) is { Label: { } label } ? label : BoneNames.Readable(bone);

    private static HashSet<string> Unticked(ImmutableArray<string> defaults) =>
        new(Ends.Select(end => end.Bone).Except(defaults), StringComparer.Ordinal);

    private static ImmutableArray<HipAnchor> Anchors(SkeletonDescription skeleton, bool head, IEnumerable<string> held, string end) =>
        head ? HeadSolver.Anchors(skeleton, held, end) : HipSolver.Anchors(skeleton, held);
}
