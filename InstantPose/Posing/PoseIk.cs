using System.Numerics;

namespace InstantPose.Posing;

/// <summary>Which Hold boxes a drag shows: none, the hip drag's or the head drag's (the head and the back bones under it share theirs).</summary>
internal enum DragHold : byte
{
    None,
    Hips,
    Head,
}

/// <summary>
/// The posing window's IK row for the primary bone, as Instant Edit works out its gizmo row (<c>Ui/Pose/GizmoChoice.cs</c>,
/// <c>Ui/TimelineWindowViews.cs</c> <c>Gizmo</c>): whether the IK box shows set and can be clicked, its tip, whether a gizmo move drags
/// the bone with IK rather than moving it, which Hold boxes the drag shows, whether it shows the Bend slider (a hand or a foot) and whether
/// it shows the Whole arm box (a hand whose clavicle and back can help, <see cref="ArmReachSolver.Chain"/>), with the line saying which lock
/// cuts it (<see cref="IkDrag.ArmLockIn"/>), null when none does, and whether it shows the Hand contact box (a hand whose bones give a palm,
/// <see cref="Contact.PalmRig.For"/>).
/// </summary>
internal readonly record struct IkChoice(bool Ik, bool IkEnabled, bool Drags, string Tip, DragHold Holds, bool Bends, bool Arms = false, string? ArmTip = null,
    bool Contacts = false);

/// <summary>
/// What one IK solve did, for the window and the Bridge tool: the solve, the bone it aimed or turned, the bones it may bend, the bones
/// it held, the aim (moves only), how far the end landed from the aim in metres, how far the held bones moved, how many degrees
/// a turn's end fell short of the turn asked for, and for a whole-arm reach what kept the arm out of the body ("capsules", "surface" or "none").
/// </summary>
internal sealed record IkReport(string Solver, int End, string EndName, string[] Chain, string[] Anchors, Vector3? Aim, float Miss, float AnchorMiss,
    float AngleShort, string? TwinEnd = null, Vector3? TwinAim = null, float? TwinMiss = null, string? Obstacle = null);

/// <summary>
/// When a drag uses IK, after Instant Edit's rules (<c>Ui/TimelineWindowViews.cs</c> <c>DragGizmo</c>, <c>Gizmo</c> and
/// <c>HeadDrag</c>, without its layers), and the parts of its <c>Ui/Pose/PoseEdits.cs</c> an IK gesture needs: the chain a drag bends
/// (<c>Limb</c>), the bones a turn turns (<c>Turned</c>) and the wrist helper's roll (<c>HelperTurn</c>). Pure; the offline tests
/// compile this file.
/// </summary>
internal static class PoseIk
{
    /// <summary>Why a part without a reference pose has no IK: every solver measures from it.</summary>
    public const string NoReference = "IK isn't available for this bone: it has no rest pose.";

    /// <summary>The tip while the IK box is off.</summary>
    public const string OffTip = "IK is off: the gizmo and ball move only the selected bones. Turn IK on to bend the limb or body with them.";

    /// <summary>The hands and the wrist helpers that follow their roll.</summary>
    public static readonly (string Hand, string Helper)[] WristHelpers = [("j_te_l", "n_hte_l"), ("j_te_r", "n_hte_r")];

    /// <summary>
    /// Why a gizmo move can't drag <paramref name="primary"/> with IK, bending the limb above it, or for the hips moving them and
    /// bending the body around them; null when it can. <paramref name="skeleton"/> is the primary bone's part's.
    /// </summary>
    public static string? Why(SkeletonDescription? skeleton, string? primary)
    {
        if (primary == null)
            return "Select a bone to drag.";
        if (skeleton == null)
            return NoReference;
        var index = MotionMath.Index(skeleton);
        if (!index.TryGetValue(primary, out var bone))
            return NoReference;
        if (primary == PinChains.Body)
            return "The body bone moves the whole actor. Select the hips to drag them.";
        if (skeleton.Bones[bone].Parent < 0)
            return FaceSkeleton(skeleton)
                ? $"Nothing above {BoneNames.Readable(primary)} can bend to drag it."
                : "The root moves the whole actor. Select the hips to drag them.";
        if (primary == PinChains.Hips || HeadDrag(skeleton, primary))
            return null;
        return PinChains.DragChain(skeleton, index, primary).Shape == PinChainShape.None
            ? $"Nothing above {BoneNames.Readable(primary)} can bend to drag it."
            : null;
    }

    /// <summary>
    /// The IK row for <paramref name="primary"/> with the IK box <paramref name="ik"/> as chosen. A face bone with nothing above it to
    /// bend has no IK, and neither has a part without a reference pose; any other bone turns with IK where the box is set, and a move
    /// drags it where <see cref="Why"/> finds nothing against it.
    /// </summary>
    public static IkChoice Choose(SkeletonDescription? skeleton, string? primary, bool ik)
    {
        var why = Why(skeleton, primary);
        var enabled = skeleton != null && why != NoReference && (why == null || !FaceSkeleton(skeleton));
        var withIk = ik && enabled;
        var head = why == null && primary != PinChains.Hips && HeadDrag(skeleton, primary);
        var tip = !enabled ? why ?? NoReference
            : !withIk ? OffTip
            : why == null ? primary == PinChains.Hips ? "The gizmo moves the hips. Ticked bones stay put."
                : head ? primary == PinChains.Head ? "The gizmo moves the head. Ticked bones stay put." : "The back leans to follow. Ticked bones stay put."
                : "The gizmo drags the bone; the limb above bends to follow."
            : why;
        var drags = withIk && why == null;
        var holds = !drags ? DragHold.None : primary == PinChains.Hips ? DragHold.Hips : head ? DragHold.Head : DragHold.None;
        var bends = drags && LimbEnd(skeleton!, primary!);
        return new IkChoice(withIk, enabled, drags, tip, holds, bends, bends && ArmReachSolver.Chain(skeleton!, primary!) != null,
            Contacts: bends && Contact.PalmRig.For(skeleton!, primary!) != null);
    }

    /// <summary>
    /// Whether a drag on <paramref name="primary"/> moves it with the body following: the head or a bone of the back below it, of a
    /// skeleton whose back the hips carry (<see cref="HeadSolver.Back(SkeletonDescription, string)"/>).
    /// </summary>
    public static bool HeadDrag(SkeletonDescription? skeleton, string? primary) =>
        primary != null && skeleton != null && HeadSolver.Back(skeleton, primary) != null;

    /// <summary>Whether <paramref name="skeleton"/> is a face's: face bones and no body.</summary>
    public static bool FaceSkeleton(SkeletonDescription skeleton) =>
        skeleton.Bones.All(bone => bone.Name != PinChains.Body) && skeleton.Bones.Any(bone => bone.Name.StartsWith("j_f_", StringComparison.Ordinal));

    /// <summary>Whether a drag on <paramref name="bone"/> bends a limb (a hand or a foot), so the Bend slider turns its elbow or knee.</summary>
    public static bool LimbEnd(SkeletonDescription skeleton, string bone) =>
        MotionMath.Index(skeleton) is var index && index.ContainsKey(bone) && PinChains.Chain(skeleton, index, new PinSpec(bone)).Shape == PinChainShape.Limb;

    /// <summary>The chain a drag bends to move <paramref name="bone"/> (<see cref="PinChains.DragChain"/>), and its limb's rest (<see cref="PinSolver.Rest(SkeletonDescription, PinChain)"/>).</summary>
    public static (PinChain Chain, LimbRest LimbRest) Limb(SkeletonDescription skeleton, string bone)
    {
        var chain = PinChains.DragChain(skeleton, MotionMath.Index(skeleton), bone);
        return (chain, PinSolver.Rest(skeleton, chain));
    }

    /// <summary>
    /// The selected bones a turn turns, ascending: the primary bone and every other selected bone with no selected bone above it. The
    /// bones above the primary one stay out, and a bone below a turned one follows it rather than turning twice.
    /// </summary>
    public static int[] Turned(SkeletonDescription skeleton, int primary, IReadOnlyList<int> selected)
    {
        var chosen = selected.ToHashSet();
        var abovePrimary = new HashSet<int>();
        for (int above = skeleton.Bones[primary].Parent; above >= 0; above = skeleton.Bones[above].Parent)
            abovePrimary.Add(above);
        var turned = new SortedSet<int> { primary };
        foreach (var bone in selected)
        {
            if (abovePrimary.Contains(bone) || bone == primary)
                continue;
            var follows = false;
            for (int above = skeleton.Bones[bone].Parent; above >= 0 && !follows; above = skeleton.Bones[above].Parent)
                follows = chosen.Contains(above);
            if (!follows)
                turned.Add(bone);
        }
        return [.. turned];
    }

    /// <summary>
    /// The wrist helper's local turn <paramref name="helper"/> rolled by half the hand's roll about the forearm as the hand
    /// <paramref name="hand"/> turns from <paramref name="from"/> to <paramref name="to"/> (both local, under the forearm). The forearm's
    /// axis is the hand's rest offset from it.
    /// </summary>
    public static Quaternion HelperTurn(SkeletonDescription skeleton, int hand, Quaternion from, Quaternion to, Quaternion helper) =>
        HelperTurn(skeleton.Bones[hand].Reference.Position, from, to, helper);

    /// <summary>
    /// <see cref="HelperTurn(SkeletonDescription, int, Quaternion, Quaternion, Quaternion)"/> with the forearm's axis given: the hand's
    /// rest offset from the forearm, in the forearm's frame (any length).
    /// </summary>
    public static Quaternion HelperTurn(Vector3 axis, Quaternion from, Quaternion to, Quaternion helper)
    {
        if (axis.Length() < 1e-6f)
            return helper;
        axis = Vector3.Normalize(axis);
        var change = Quaternion.Normalize(Quaternion.Normalize(to) * Quaternion.Inverse(Quaternion.Normalize(from)));
        if (change.W < 0)
            change = -change;
        // The change's twist about the forearm: its part along the axis.
        var along = Vector3.Dot(new Vector3(change.X, change.Y, change.Z), axis);
        var length = MathF.Sqrt(along * along + change.W * change.W);
        if (length < 1e-6f)
            return helper;
        var roll = new Quaternion(axis * (along / length), change.W / length);
        return Quaternion.Normalize(MotionMath.Pow(roll, .5f) * Quaternion.Normalize(helper));
    }
}
