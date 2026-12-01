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
    private readonly Func<int, bool>? locked;

    /// <summary>
    /// The IK of a gesture on bone <paramref name="primary"/> of <paramref name="skeleton"/> (its part's), with <paramref name="selected"/>
    /// (indices in the part) and <paramref name="selectedNames"/> (every selected bone's name) as the selection stands. A move drags with IK
    /// when <paramref name="move"/> is set and <see cref="PoseIk.Why"/> finds nothing against it; a turn solves the joints when
    /// <paramref name="turn"/> is set. A hip or head drag holds the bones <paramref name="holds"/> has ticked now. A bone
    /// <paramref name="locked"/> holds (<see cref="BoneLocks"/>) is never turned: a move whose solve may turn one runs without IK
    /// (<see cref="LockedBy"/>), and a turn whose joints would carry into one turns the bone alone.
    /// </summary>
    public IkDrag(SkeletonDescription skeleton, int primary, IReadOnlyList<int> selected, IReadOnlyList<string> selectedNames, DragHolds holds, bool move,
        bool turn, Func<int, bool>? locked = null)
    {
        this.skeleton = skeleton;
        this.primary = primary;
        this.locked = locked;
        Turns = turn;
        if (turn)
            turned = PoseIk.Turned(skeleton, primary, selected);
        var name = skeleton.Bones[primary].Name;
        if (!move || PoseIk.Why(skeleton, name) != null)
            return;
        var solve = MoveSolve(skeleton, name, holds, selectedNames);
        if (locked != null && BoneLocks.FirstLocked(Touched(solve), locked) is var held and >= 0)
        {
            LockedBy = skeleton.Bones[held].Name;
            return;
        }
        (Moves, hips, chain, rest, anchors, bent) = solve;
        Touches = [.. Touched(solve)];
    }

    /// <summary>Every bone a move's solve may change (its chain, the bones it holds, the hips a head drag moves); empty when the move doesn't drag with IK.</summary>
    public ImmutableArray<int> Touches { get; } = [];

    /// <summary>
    /// What a move of <paramref name="name"/> solves: which solve, the hips, the chain it bends and its rest, the bones it holds and every
    /// bone it may turn. The bone must pass <see cref="PoseIk.Why"/>.
    /// </summary>
    private static (IkMove Moves, int Hips, PinChain? Chain, LimbRest LimbRest, ImmutableArray<HipAnchor> Anchors, ImmutableArray<int> Bent) MoveSolve(
        SkeletonDescription skeleton, string name, DragHolds holds, IReadOnlyList<string> selectedNames)
    {
        var index = MotionMath.Index(skeleton);
        if (name == PinChains.Hips)
        {
            var anchors = holds.Anchors(skeleton, false, selectedNames);
            return (IkMove.Hips, index[name], null, LimbRest.None, anchors, HipSolver.Turned(anchors.AsSpan()));
        }
        if (HeadSolver.Back(skeleton, name) is { } back)
        {
            var anchors = holds.Anchors(skeleton, true, selectedNames, name);
            return (IkMove.Head, index[PinChains.Hips], back, LimbRest.None, anchors, HeadSolver.Turned(back, anchors.AsSpan()));
        }
        var (chain, rest) = PoseIk.Limb(skeleton, name);
        return (PinChains.Tongue(name) && chain.Shape == PinChainShape.Chain ? IkMove.Tongue : IkMove.Reach, -1, chain, rest, [], chain.Bones);
    }

    /// <summary>
    /// The locked bone a move of <paramref name="name"/> with IK may turn (its chain, the bones it holds or their chains), or null; the
    /// IK row says so before a drag. Null for a bone <see cref="PoseIk.Why"/> doesn't drag.
    /// </summary>
    public static string? LockedIn(SkeletonDescription skeleton, string name, DragHolds holds, IReadOnlyList<string> selectedNames, Func<int, bool> locked)
    {
        if (PoseIk.Why(skeleton, name) != null)
            return null;
        var solve = MoveSolve(skeleton, name, holds, selectedNames);
        var held = BoneLocks.FirstLocked(Touched(solve), locked);
        return held >= 0 ? skeleton.Bones[held].Name : null;
    }

    /// <summary>Every bone a move's solve may change: the bones it turns, the bones it holds, and the hips a head drag moves.</summary>
    private static IEnumerable<int> Touched((IkMove Moves, int Hips, PinChain? Chain, LimbRest LimbRest, ImmutableArray<HipAnchor> Anchors, ImmutableArray<int> Bent) solve) =>
        solve.Bent.Concat(solve.Anchors.Select(anchor => anchor.Bone)).Concat(solve.Moves == IkMove.Head ? [solve.Hips] : []);

    /// <summary>What a move does: <see cref="IkMove.None"/> leaves it to the plain edit.</summary>
    public IkMove Moves { get; }

    /// <summary>The locked bone that kept a move from dragging with IK, or null.</summary>
    public string? LockedBy { get; }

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
    public MotionTransform[] Move(MotionTransform[] pose, Vector3 move, float bend) => MoveTo(pose, pose[primary].Position + move, bend);

    /// <summary>
    /// <paramref name="pose"/> with the move's solve aimed at <paramref name="aim"/> (model space): a mirror mode's twin solves its own limb
    /// to its own aim, its start place plus the primary's move mirrored, on the pose the primary's solve left.
    /// </summary>
    public MotionTransform[] MoveTo(MotionTransform[] pose, Vector3 aim, float bend)
    {
        if (Moves == IkMove.None)
            return pose;
        var (start, local, model) = Solving(pose);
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
        var alone = false;
        if (turned.Length == 1)
        {
            changed.UnionWith(TurnSolver.Solve(skeleton, local, model, turned[0], Quaternion.Normalize(turn * pose[turned[0]].Rotation), start, state));
            // The joints carried the turn into a locked bone: the bone turns alone instead, as with the IK box off.
            if (locked != null && BoneLocks.FirstLocked(changed, locked) >= 0)
            {
                (start, local, model) = Solving(pose);
                PinSolver.HoldTurn(skeleton, local, model, turned[0], Quaternion.Normalize(turn * pose[turned[0]].Rotation));
                changed = [turned[0]];
                alone = true;
            }
        }
        else
        {
            foreach (var b in turned)
                PinSolver.HoldTurn(skeleton, local, model, b, Quaternion.Normalize(turn * pose[b].Rotation));
            changed.UnionWith(turned);
        }
        var index = MotionMath.Index(skeleton);
        foreach (var (handName, helperName) in PoseIk.WristHelpers)
            if (index.TryGetValue(handName, out var hand) && changed.Contains(hand) && index.TryGetValue(helperName, out var helper) &&
                !turned.Contains(helper) && skeleton.Bones[helper].Parent == skeleton.Bones[hand].Parent && locked?.Invoke(helper) != true)
            {
                local[helper] = local[helper] with { Rotation = PoseIk.HelperTurn(skeleton, hand, start[hand].Rotation, local[hand].Rotation, start[helper].Rotation) };
                PinSolver.Refresh(skeleton, local, model, helper);
                changed.Add(helper);
            }
        var end = turned[0];
        Last = new IkReport(alone ? "turn alone (a locked bone)" : turned.Length == 1 ? "turn" : "hold turn", end, skeleton.Bones[end].Name, Names(changed), [], null, 0, 0,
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
