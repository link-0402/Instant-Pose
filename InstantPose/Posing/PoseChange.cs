using System.Numerics;
using InstantPose.Camera;

namespace InstantPose.Posing;

/// <summary>
/// What a drag, a ball turn or a typed value has done since its gesture began, in the character's model space: a turn
/// made on the left of the primary bone's rotation, a move added to its position, and a scale factor along its own axes.
/// Every tool sends the whole change since it began (<see cref="PoseGestures"/>), built from where its own values stood
/// then (the gizmo's matrix, the fields), never a place on screen as a target: Customize+ scales bones after the writer,
/// so the pose the game shows isn't the pose the edits are made on (p1-map section 5). No game access: the offline tests
/// compile this file.
/// </summary>
internal readonly record struct PoseChange(Quaternion Turn, Vector3 Move, Vector3 Scale)
{
    /// <summary>A scale factor within this of 1 on every axis is float noise.</summary>
    public const float ScaleNoise = 1e-5f;

    public static PoseChange None { get; } = new(Quaternion.Identity, Vector3.Zero, Vector3.One);

    public bool Turns => new Vector3(Turn.X, Turn.Y, Turn.Z).LengthSquared() >= OffsetConverter.TurnNoise;

    public bool Moves => MathF.Abs(Move.X) > OffsetConverter.Noise || MathF.Abs(Move.Y) > OffsetConverter.Noise || MathF.Abs(Move.Z) > OffsetConverter.Noise;

    public bool Scales => MathF.Abs(Scale.X - 1) > ScaleNoise || MathF.Abs(Scale.Y - 1) > ScaleNoise || MathF.Abs(Scale.Z - 1) > ScaleNoise;

    public bool IsNone => !Turns && !Moves && !Scales;

    /// <summary>The change from the gizmo's matrix when the drag began to its matrix now, both in model space.</summary>
    public static PoseChange Between(Matrix4x4 start, Matrix4x4 now)
    {
        var (turn, move) = PoseGizmo.Delta(start, now);
        return new PoseChange(turn, move, Divide(PoseGizmo.Scale(now), PoseGizmo.Scale(start)));
    }

    /// <summary>
    /// The change the value fields ask for: the bone stood at <paramref name="start"/> (its rotation shown as
    /// <paramref name="startEuler"/>, <see cref="BoneOffset.ToEuler"/>) when the field was taken, and the fields now read
    /// <paramref name="position"/>, <paramref name="euler"/> and <paramref name="scale"/>, all in model space.
    /// </summary>
    public static PoseChange FromFields(MotionTransform start, Vector3 startEuler, Vector3 position, Vector3 euler, Vector3 scale)
    {
        // From the angles shown, not the rotation read: unchanged angles then make no turn at all.
        var turn = Quaternion.Normalize(BoneOffset.FromEuler(euler) * Quaternion.Inverse(BoneOffset.FromEuler(startEuler)));
        return new PoseChange(turn, position - start.Position, Divide(scale, start.Scale));
    }

    /// <summary>Only the parts a gizmo operation makes: a turning gizmo's matrix can pick up scale noise, a scaling one turn noise.</summary>
    public PoseChange Keep(bool turn, bool move, bool scale) =>
        new(turn ? Turn : Quaternion.Identity, move ? Move : Vector3.Zero, scale ? Scale : Vector3.One);

    /// <summary>This change as the frames under <paramref name="rootTurn"/> see it (<see cref="PoseGizmo.Into"/>); the scale is along the bone's axes either way.</summary>
    public PoseChange Into(Quaternion rootTurn)
    {
        var (turn, move) = PoseGizmo.Into(rootTurn, Turn, Move);
        return this with { Turn = turn, Move = move };
    }

    /// <summary>
    /// This change, made on a partial as shown with the gaze's turn (<paramref name="view"/>), as the pose the gestures build on sees it: the
    /// base pose without the gaze. The turn is taken into the primary bone's frame there, so the bone as shown turns by it; the move stays as it
    /// is, since the writer adds a move after the gaze, unless <paramref name="carried"/> (an IK reach, which moves the bone by turning those
    /// above it, <see cref="Carried"/>): it is then taken into its parent's frame. Unchanged without a view (the gaze didn't turn the partial).
    /// </summary>
    public PoseChange OutOfGaze(GazeView? view, int primary, bool carried)
    {
        if (view == null || IsNone)
            return this;
        var (turn, _) = PoseGizmo.Into(view.Turn(primary), Turn, Vector3.Zero);
        var move = Move;
        if (carried && view.Partial.Bones[primary].ParentIndex is var parent and >= 0)
            (_, move) = PoseGizmo.Into(view.Turn(parent), Quaternion.Identity, Move);
        return this with { Turn = turn, Move = move };
    }

    /// <summary>
    /// Whether an IK move of this kind moves its bone by turning bones that hang below the gaze's turned ones, so its move is taken into the
    /// parent's frame (<see cref="OutOfGaze"/>): a reach (a limb, a strand, a whole arm), an elbow or a tongue. A head or hip drag leans the spine below the
    /// gaze's bones, which the gaze then aims again from, so its move stays as it is.
    /// </summary>
    public static bool Carried(IkMove moves) => moves is IkMove.Reach or IkMove.Tongue or IkMove.ArmReach or IkMove.Elbow;

    /// <summary>
    /// <paramref name="pose"/> with the change made to <paramref name="bones"/> (indices in the partial, the primary among
    /// them), Brio's rule for several bones (<c>PosingOverlayWindow.cs</c>, multi-select): each bone turns in its own frame
    /// as the primary bone turns in its own, takes the same move in model space and is scaled by the same factor along its
    /// own axes. Bones go parents first, each on the pose its parents' changes left, so a selected child takes its own
    /// change on top of its parent's, as Brio's propagation gives it. A part that doesn't change is left out, so a change
    /// of nothing hands back <paramref name="pose"/> as it was.
    /// </summary>
    public static MotionTransform[] Apply(PartialSkeleton partial, MotionTransform[] pose, int primary, IReadOnlyList<int> bones, PoseChange change)
    {
        var turns = change.Turns;
        var moves = change.Moves;
        var scales = change.Scales;
        var target = pose;
        if (!turns && !moves && !scales)
            return target;
        // The primary bone's turn in its own frame: made on the right of its rotation, it is the turn made on the left.
        var primaryRotation = Quaternion.Normalize(pose[primary].Rotation);
        var own = Quaternion.Normalize(Quaternion.Inverse(primaryRotation) * change.Turn * primaryRotation);
        IEnumerable<int> order = bones.Count > 0 ? bones.Order() : [primary];
        foreach (var bone in order)
        {
            if (turns)
            {
                var rotation = Quaternion.Normalize(target[bone].Rotation);
                target = PoseTargets.Turned(partial, target, bone, Quaternion.Normalize(rotation * own * Quaternion.Inverse(rotation)));
            }
            if (moves)
                target = PoseTargets.Moved(partial, target, bone, change.Move);
            if (scales)
                target = PoseTargets.Scaled(target, bone, change.Scale);
        }
        return target;
    }

    /// <summary>
    /// <paramref name="pose"/> with the change made to <paramref name="bones"/> as one rigid group about a pivot, the primary bone's
    /// place (the pivot toggle; Brio's <c>Core/TransformHelper.cs</c>, <c>RotateAroundPivot</c>, with the primary in place of the
    /// centroid): every selected bone turns by the same model-space turn and its place orbits the pivot by it, then takes the same move.
    /// A selected bone below another selected one is carried by it, as every bone below is, so nothing turns twice. Each bone is scaled
    /// by the same factor along its own axes. Without a turn, or with fewer than two bones, it is <see cref="Apply"/>. With
    /// <paramref name="view"/> (a partial the gaze turned), <paramref name="change"/> is made on the pose as shown: each bone's orbit is
    /// worked out there and its turn taken into its own frame without the gaze (<see cref="GazeView.Turn"/>), so every bone lands where the
    /// shown turn puts it, its move added after the gaze as the writer adds it.
    /// </summary>
    public static MotionTransform[] AboutPivot(PartialSkeleton partial, MotionTransform[] pose, int primary, IReadOnlyList<int> bones, PoseChange change,
        GazeView? view = null)
    {
        if (!change.Turns || bones.Count < 2)
            return Apply(partial, pose, primary, bones, change.OutOfGaze(view, primary, false));
        var selected = new bool[pose.Length];
        foreach (var bone in bones)
            selected[bone] = true;
        var pivot = view?.Shown[primary].Position ?? pose[primary].Position;
        var turn = Quaternion.Normalize(change.Turn);
        var moves = change.Moves;
        var target = pose;
        foreach (var bone in bones.Order())
        {
            var above = partial.Bones[bone].ParentIndex;
            while (above >= 0 && !selected[above])
                above = partial.Bones[above].ParentIndex;
            if (above >= 0)
                continue;
            var at = view?.Shown[bone].Position ?? target[bone].Position;
            var own = view == null ? turn : PoseGizmo.Into(view.Turn(bone), turn, Vector3.Zero).Turn;
            target = PoseTargets.Turned(partial, target, bone, own);
            target = PoseTargets.Moved(partial, target, bone, pivot + Vector3.Transform(at - pivot, turn) - at + (moves ? change.Move : Vector3.Zero));
        }
        if (change.Scales)
            foreach (var bone in bones)
                target = PoseTargets.Scaled(target, bone, change.Scale);
        return target;
    }

    private static Vector3 Divide(Vector3 value, Vector3 by) => new(
        MathF.Abs(by.X) < 1e-6f ? 1 : value.X / by.X,
        MathF.Abs(by.Y) < 1e-6f ? 1 : value.Y / by.Y,
        MathF.Abs(by.Z) < 1e-6f ? 1 : value.Z / by.Z);
}

/// <summary>
/// A partial the gaze turned (<see cref="PoseCapture.GazeTurned"/>), with one set of offsets (a gesture's start offsets), seen two ways: as
/// shown (<see cref="Shown"/>, the offsets on the base with the gaze) and as the gestures build on it (<see cref="Built"/>, the offsets on the
/// base without it). No game access: the offline tests compile this file.
/// </summary>
internal sealed class GazeView
{
    private GazeView(PartialSkeleton partial, MotionTransform[] shown, MotionTransform[] built)
    {
        Partial = partial;
        Shown = shown;
        Built = built;
    }

    public PartialSkeleton Partial { get; }

    public MotionTransform[] Shown { get; }

    public MotionTransform[] Built { get; }

    /// <summary>The view of <paramref name="capture"/> with <paramref name="offsets"/>, or null when the gaze didn't turn it or it isn't <paramref name="partial"/>'s.</summary>
    public static GazeView? Of(PartialSkeleton partial, PoseCapture capture, ReadOnlySpan<BoneOffset> offsets) =>
        capture.GazeTurned && capture.Partial == partial
            ? new GazeView(partial, OffsetConverter.Placed(partial, capture.Gazed, offsets), OffsetConverter.Placed(partial, capture.Base, offsets))
            : null;

    /// <summary>The gaze's turn at <paramref name="bone"/>: from the bone as built to the bone as shown, on the left.</summary>
    public Quaternion Turn(int bone) => PoseGizmo.RootTurn(Shown[bone].Rotation, Built[bone].Rotation);

    /// <summary>
    /// Whether the gaze in <paramref name="capture"/> turned <paramref name="partial"/>'s chest (<see cref="GazeRig.Back"/>, a body gaze), which it
    /// aims again every frame from the bones below: a whole-arm reach then leans the chest alone (<see cref="IkDrag.BackGazed"/>).
    /// </summary>
    public static bool TurnsBack(PartialSkeleton partial, PoseCapture capture) =>
        capture.GazeTurned && capture.Partial == partial && partial.IndexOf(GazeRig.Back) is var back and >= 0 &&
        1 - MathF.Abs(Quaternion.Dot(Quaternion.Normalize(capture.GazeBase[back].Rotation), Quaternion.Normalize(capture.Base[back].Rotation))) > 1e-6f;
}
