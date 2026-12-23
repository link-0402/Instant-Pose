namespace InstantPose.Posing.Contact;

/// <summary>What Instant Pose adds to the library's hand contact (<see cref="HandContactDrag"/>): a gesture's own, its status line and a mirror mode's copy. Pure; the offline tests compile this file.</summary>
internal static class ContactDrags
{
    /// <summary>
    /// How far the mouse counts as having gone at least, metres a second, for a hand on its way to a body or off it (<see cref="HandContactDrag.LeastWay"/>):
    /// it then goes as fast as an elbow to a new side.
    /// </summary>
    public const float RestSpeed = LimbEase.Speed / HandContactDrag.Pace;

    /// <summary>The status line after a release that couldn't settle.</summary>
    public const string OutOfReach = "Out of reach. The hand stays as near as it can to where you let go.";

    /// <summary>
    /// Contact for the drag <paramref name="drag"/> of <paramref name="primary"/> on <paramref name="skeleton"/>: null unless it is a hand whose limb
    /// or whole arm drags with IK and whose palm the bones give. <paramref name="locked"/> is the drag's own lock test.
    /// </summary>
    public static HandContactDrag? For(SkeletonDescription skeleton, int primary, IkDrag drag, Func<int, bool>? locked)
    {
        var name = skeleton.Bones[primary].Name;
        if (drag.Moves is not (IkMove.Reach or IkMove.ArmReach))
            return null;
        // A whole arm's placements are ranked by the limb alone, which costs a fraction of a whole-arm solve.
        var plain = drag.Moves == IkMove.ArmReach ? new IkDrag(skeleton, primary, [primary], [name], new DragHolds(), true, false, locked, limbOnly: true) : null;
        var contact = HandContactDrag.For(skeleton, name, drag, plain is { Moves: IkMove.Reach } ? plain : null, locked);
#if DEBUG
        // A Debug build is taken as about twice as slow.
        if (contact != null)
            (contact.FullBudget, contact.LiftBudget, contact.OtherBudget) = (16, 8, 12);
#endif
        return contact;
    }

    /// <summary>
    /// A mirror mode's copy of a drag hand contact settled: <paramref name="twinned"/>, the twins given the plain drag's change
    /// (<paramref name="plain"/>, <c>PoseMirror.Twinned</c>), with every bone the contact changed (<paramref name="settled"/> against the plain
    /// drag, each under its own parent: a bone that only follows a changed back didn't change) taking the contact's local turn on top, and the
    /// bones below them placed again. The twins never get the contact's hand turn or curl.
    /// </summary>
    public static MotionTransform[] Overlay(SkeletonDescription skeleton, MotionTransform[] plain, MotionTransform[] settled, MotionTransform[] twinned)
    {
        if (ReferenceEquals(plain, settled) || settled.Length != twinned.Length || plain.Length != twinned.Length)
            return twinned;
        var local = MotionMath.LocalSpace(skeleton, twinned);
        var settledLocal = MotionMath.LocalSpace(skeleton, settled);
        var model = (MotionTransform[])twinned.Clone();
        var placed = new bool[model.Length];
        var bones = skeleton.Bones;
        for (var b = 0; b < model.Length; b++)
        {
            var parent = bones[b].Parent;
            var changed = PoseMirror.LocallyChanged(parent, plain, settled, b);
            if (changed)
                local[b] = settledLocal[b];
            if (!changed && !(parent >= 0 && placed[parent]))
                continue;
            placed[b] = true;
            model[b] = parent < 0 ? local[b] : MotionMath.Compose(model[parent], local[b]);
        }
        return model;
    }
}
