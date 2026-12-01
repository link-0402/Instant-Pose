using System.Collections.Immutable;
using System.Numerics;

namespace InstantPose.Posing;

/// <summary>Which solve an IK gesture's move runs.</summary>
internal enum IkMove : byte
{
    /// <summary>The move doesn't drag with IK: it moves the bone as a plain edit does.</summary>
    None,
    /// <summary>A hand's or a foot's limb, or another bone's strand up to the fork (<see cref="PinSolver.Reach"/>).</summary>
    Reach,
    /// <summary>A tongue: it bends and its base slides (<see cref="PinSolver.ReachSliding"/>).</summary>
    Tongue,
    /// <summary>The hips move and the body bends around them to hold the ticked bones (<see cref="HipSolver"/>).</summary>
    Hips,
    /// <summary>The head or a back bone: the back leans to it and the hips take the rest (<see cref="HeadSolver"/>).</summary>
    Head,
}

/// <summary>
/// One gesture's IK, after Instant Edit's gizmo drag (<c>Ui/Timeline/TimelineWorkspace.Overlay.cs</c>, <c>DrawGizmo</c>) and the
/// solves its <c>Ui/Pose/PoseEdits.cs</c> keys (<c>Reach</c>, <c>ReachSliding</c>, <c>DragHips</c>, <c>DragHead</c>, <c>TurnIk</c>).
/// What a move bends and what it holds are found when the gesture begins; every update then solves the whole change since from the
/// pose the gesture hands it (<see cref="GestureMode.Start"/>), so the result depends only on the aim and doesn't drift. A move's aim
/// is the bone's place in that pose plus the move, never a place the game shows (Customize+ moves bones after the writer). The pose
/// comes back with only the bones the solve turned or moved, and the bones below them, replaced, so every other bone keeps its offset
/// bit for bit (<see cref="PoseGestures.Update"/>). Pure; the offline tests compile this file.
/// </summary>
internal sealed class IkDrag
{
    private readonly SkeletonDescription skeleton;
    private readonly int primary;
    private readonly int hips = -1;
    private readonly int[] turned = [];
    private readonly PinChain? chain;
    private readonly LimbRest rest = LimbRest.None;
    private readonly ImmutableArray<HipAnchor> anchors = [];
    private readonly ImmutableArray<int> bent = [];
    private readonly TurnIkState state = new();

    /// <summary>
    /// The IK of a gesture on bone <paramref name="primary"/> of <paramref name="skeleton"/> (its part's), with <paramref name="selected"/>
    /// (indices in the part) and <paramref name="selectedNames"/> (every selected bone's name) as the selection stands. A move drags with IK
    /// when <paramref name="move"/> is set and <see cref="PoseIk.Why"/> finds nothing against it; a turn solves the joints when
    /// <paramref name="turn"/> is set. A hip or head drag holds the bones <paramref name="holds"/> has ticked now.
    /// </summary>
    public IkDrag(SkeletonDescription skeleton, int primary, IReadOnlyList<int> selected, IReadOnlyList<string> selectedNames, DragHolds holds, bool move,
        bool turn)
    {
        this.skeleton = skeleton;
        this.primary = primary;
        Turns = turn;
        if (turn)
            turned = PoseIk.Turned(skeleton, primary, selected);
        var name = skeleton.Bones[primary].Name;
        if (!move || PoseIk.Why(skeleton, name) != null)
            return;
        var index = MotionMath.Index(skeleton);
        if (name == PinChains.Hips)
        {
            Moves = IkMove.Hips;
            hips = primary;
            anchors = holds.Anchors(skeleton, false, selectedNames);
            bent = HipSolver.Turned(anchors.AsSpan());
        }
        else if (HeadSolver.Back(skeleton, name) is { } back)
        {
            Moves = IkMove.Head;
            hips = index[PinChains.Hips];
            chain = back;
            anchors = holds.Anchors(skeleton, true, selectedNames, name);
            bent = HeadSolver.Turned(back, anchors.AsSpan());
        }
        else
        {
            (chain, rest) = PoseIk.Limb(skeleton, name);
            Moves = PinChains.Tongue(name) && chain.Shape == PinChainShape.Chain ? IkMove.Tongue : IkMove.Reach;
            bent = chain.Bones;
        }
    }

    /// <summary>What a move does: <see cref="IkMove.None"/> leaves it to the plain edit.</summary>
    public IkMove Moves { get; }

    /// <summary>Whether a turn solves the joints (<see cref="TurnSolver"/>).</summary>
    public bool Turns { get; }

    /// <summary>The last solve's report, null before the first.</summary>
    public IkReport? Last { get; private set; }

    /// <summary>Whether a limb's, a strand's or a tongue's drag ran: its Bend shaped the pose, so the slider goes back to none after it (as in Instant Edit).</summary>
    public bool Reached { get; private set; }

    /// <summary>
    /// <paramref name="pose"/> (model space, the gesture's start) with the move's solve: the primary bone aimed at its place there plus
    /// <paramref name="move"/> (model space), a limb turned about the line to the aim by <paramref name="bend"/> degrees.
    /// </summary>
    public MotionTransform[] Move(MotionTransform[] pose, Vector3 move, float bend)
    {
        if (Moves == IkMove.None)
            return pose;
        var (start, local, model) = Solving(pose);
        var aim = pose[primary].Position + move;
        switch (Moves)
        {
            case IkMove.Reach:
                PinSolver.Reach(skeleton, local, model, chain!, aim, rest, 1, bend);
                Reached = true;
                break;
            case IkMove.Tongue:
                PinSolver.ReachSliding(skeleton, local, model, chain!, aim);
                Reached = true;
                break;
            case IkMove.Hips:
                HipSolver.Solve(skeleton, local, model, hips, aim, anchors.AsSpan(), pose);
                break;
            case IkMove.Head:
                HeadSolver.Solve(skeleton, local, model, hips, chain!, aim, anchors.AsSpan(), pose);
                break;
        }
        var anchorMiss = 0f;
        foreach (var anchor in anchors)
            anchorMiss = MathF.Max(anchorMiss, Vector3.Distance(model[anchor.Bone].Position, pose[anchor.Bone].Position));
        var solver = Moves switch
        {
            IkMove.Reach => chain!.Shape == PinChainShape.Limb ? "limb" : "strand",
            IkMove.Tongue => "tongue",
            IkMove.Hips => "hips",
            _ => "head",
        };
        Last = new IkReport(solver, primary, skeleton.Bones[primary].Name, Names(bent), Names(anchors.Select(anchor => anchor.Bone)), aim,
            Vector3.Distance(model[primary].Position, aim), anchorMiss, 0);
        return Target(pose, start, local, model);
    }

    /// <summary>
    /// <paramref name="pose"/> (model space, the gesture's start) with <paramref name="turn"/> (model space, the whole turn since the
    /// gesture began, made on the left) solved: one bone turns as far as its joints allow, its limb or its back taking the rest
    /// (<see cref="TurnSolver"/>); several each turn as asked about their own joints. A turned hand's wrist helper rolls by half its roll.
    /// </summary>
    public MotionTransform[] Turn(MotionTransform[] pose, Quaternion turn)
    {
        if (!Turns || turned.Length == 0)
            return pose;
        var (start, local, model) = Solving(pose);
        turn = Quaternion.Normalize(turn);
        var changed = new SortedSet<int>();
        if (turned.Length == 1)
            changed.UnionWith(TurnSolver.Solve(skeleton, local, model, turned[0], Quaternion.Normalize(turn * pose[turned[0]].Rotation), start, state));
        else
        {
            foreach (var b in turned)
                PinSolver.HoldTurn(skeleton, local, model, b, Quaternion.Normalize(turn * pose[b].Rotation));
            changed.UnionWith(turned);
        }
        var index = MotionMath.Index(skeleton);
        foreach (var (handName, helperName) in PoseIk.WristHelpers)
            if (index.TryGetValue(handName, out var hand) && changed.Contains(hand) && index.TryGetValue(helperName, out var helper) &&
                !turned.Contains(helper) && skeleton.Bones[helper].Parent == skeleton.Bones[hand].Parent)
            {
                local[helper] = local[helper] with { Rotation = PoseIk.HelperTurn(skeleton, hand, start[hand].Rotation, local[hand].Rotation, start[helper].Rotation) };
                PinSolver.Refresh(skeleton, local, model, helper);
                changed.Add(helper);
            }
        var end = turned[0];
        Last = new IkReport(turned.Length == 1 ? "turn" : "hold turn", end, skeleton.Bones[end].Name, Names(changed), [], null, 0, 0,
            Angle(model[end].Rotation, Quaternion.Normalize(turn * pose[end].Rotation)));
        return Target(pose, start, local, model);
    }

    /// <summary>The pose's local transforms, a copy to solve on, and a copy of the pose itself as the model space kept in step.</summary>
    private (MotionTransform[] Start, MotionTransform[] Local, MotionTransform[] Model) Solving(MotionTransform[] pose)
    {
        var start = MotionMath.LocalSpace(skeleton, pose);
        return (start, (MotionTransform[])start.Clone(), (MotionTransform[])pose.Clone());
    }

    /// <summary>
    /// <paramref name="pose"/> with every bone the solve turned (by more than float noise, as Instant Edit's <c>KeyTurns</c> reads it) or
    /// moved, and every bone below one, taken from <paramref name="model"/>; the solvers never scale, so each keeps its scale. Every other
    /// bone is the pose's own value.
    /// </summary>
    private MotionTransform[] Target(MotionTransform[] pose, MotionTransform[] start, MotionTransform[] local, MotionTransform[] model)
    {
        var target = (MotionTransform[])pose.Clone();
        var replaced = new bool[pose.Length];
        for (var b = 0; b < pose.Length; b++)
        {
            var parent = skeleton.Bones[b].Parent;
            var moved = Quaternion.Inverse(Quaternion.Normalize(start[b].Rotation)) * Quaternion.Normalize(local[b].Rotation);
            if (parent >= 0 && replaced[parent] || new Vector3(moved.X, moved.Y, moved.Z).LengthSquared() >= OffsetConverter.TurnNoise ||
                start[b].Position != local[b].Position)
            {
                replaced[b] = true;
                target[b] = model[b] with { Scale = pose[b].Scale };
            }
        }
        return target;
    }

    private string[] Names(IEnumerable<int> bones) => [.. bones.Select(b => skeleton.Bones[b].Name)];

    /// <summary>The angle between two rotations in degrees, q and -q being the same.</summary>
    private static float Angle(Quaternion a, Quaternion b)
    {
        var dot = MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b)));
        return 2 * MathF.Acos(Math.Clamp(dot, 0f, 1f)) * 180f / MathF.PI;
    }
}
