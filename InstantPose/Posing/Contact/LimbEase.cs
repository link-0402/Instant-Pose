using System.Numerics;

namespace InstantPose.Posing.Contact;

/// <summary>
/// Shows a dragged limb's elbow or knee on its way to where the solve has it: about the line from the limb's root to its end it goes as far as the
/// drag moves that end, and by <see cref="Speed"/> besides, so one that changes sides round a body, or is kept out of a body only from the middle of
/// the drag on, follows the mouse there instead of jumping. Only that turn is eased, measured from the pose last shown, so the hand or foot is
/// always drawn where the solve has it (with Customize+ the line that keeps the drawn one, <see cref="LinkIk.Posing.DrawnPose.Line"/>). One object
/// per drag; a solve is never made from an eased pose. Pure; the offline tests compile this file.
/// </summary>
internal sealed class LimbEase
{
    /// <summary>How fast an elbow or a knee may go round its limb's line with the mouse still, metres a second.</summary>
    public const float Speed = .5f;

    /// <summary>The longest time a frame counts for, seconds: after a hitch the joint goes on from where it was seen.</summary>
    public const float LongestFrame = 1 / 40f;

    // How far off its line a joint counts as at least, as a share of the limb's length: a straight limb only twists.
    private const float Straight = .1f;

    // Float noise in radians.
    private const float Noise = 1e-4f;

    private readonly SkeletonDescription skeleton;
    private readonly MotionTransform[] start;
    private readonly LinkIk.Posing.DrawnPose? drawn;
    private readonly (PinChain Chain, int Helper)[] limbs;
    // Each limb's line, a unit vector, how far along it from its root and how far off it its end lies, and its upper bone's turn, in the pose last
    // shown and in the one last eased. The bone's turn tells which way the middle joint lies, for a straight limb too. A turn about the line
    // changes none of the others, though it moves the end's built bone where Customize+ draws it off the line.
    private readonly (Vector3 Line, Vector2 End, Quaternion Upper)[] shown, next;
    private bool behind;

    /// <param name="start">The model pose the drag began from, which is the one shown.</param>
    /// <param name="ends">The hands and feet whose limbs are eased.</param>
    /// <param name="drawn">Where the game draws the bones, measured on <paramref name="start"/>; null when that is where they are built.</param>
    public LimbEase(SkeletonDescription skeleton, MotionTransform[] start, IEnumerable<int> ends, LinkIk.Posing.DrawnPose? drawn = null)
    {
        (this.skeleton, this.drawn) = (skeleton, drawn);
        this.start = MotionMath.LocalSpace(skeleton, start);
        limbs = [.. ends.Select(end => (PinSolver.Limb(skeleton, skeleton.Bones[end].Name).Chain, PalmRig.For(skeleton, skeleton.Bones[end].Name)?.Helper ?? -1))];
        shown = [.. limbs.Select(limb => Along(limb.Chain, start))];
        next = [.. shown];
    }

    /// <summary>Whether the pose last shown isn't the solve's yet.</summary>
    public bool Behind { get; private set; }

    /// <summary>
    /// <paramref name="solved"/> (never written to) as it is shown <paramref name="seconds"/> after the last pose: itself when no elbow or knee
    /// has to wait, and with <paramref name="seconds"/> null, for a pose that isn't eased.
    /// </summary>
    public MotionTransform[] Apply(MotionTransform[] solved, float? seconds)
    {
        behind = false;
        var pose = solved;
        for (var i = 0; i < limbs.Length; i++)
        {
            next[i] = Along(limbs[i].Chain, solved);
            if (seconds is not { } passed)
                continue;
            // The last pose's limb swung to the new line, and how far about that it is from there to the solve's.
            var (was, to) = (shown[i], next[i]);
            var change = to.Upper * Quaternion.Inverse(PinSolver.Between(was.Line, to.Line) * was.Upper);
            var turn = MathF.IEEERemainder(2 * MathF.Atan2(Vector3.Dot(new Vector3(change.X, change.Y, change.Z), to.Line), change.W), MathF.Tau);
            var (upper, lower) = (solved[limbs[i].Chain.Mid].Position - solved[limbs[i].Chain.Root].Position, solved[limbs[i].Chain.End].Position - solved[limbs[i].Chain.Mid].Position);
            var off = MathF.Max(Vector3.Cross(upper, to.Line).Length(), Straight * (upper.Length() + lower.Length()));
            var moved = new Vector3(to.End - was.End, Vector3.Distance(was.Line, to.Line) * to.End.Length()).Length();
            var most = (Speed * MathF.Min(passed, LongestFrame) + moved) / off;
            if (!(MathF.Abs(turn) > most + Noise))
                continue;
            behind = true;
            var back = Quaternion.CreateFromAxisAngle(to.Line, MathF.CopySign(most, turn) - turn);
            pose = Turned(limbs[i].Chain, limbs[i].Helper, pose, back);
            next[i] = to with { Upper = back * to.Upper };
        }
        return pose;
    }

    /// <summary>The last <see cref="Apply"/> is the pose shown.</summary>
    public void Keep()
    {
        next.CopyTo(shown, 0);
        Behind = behind;
    }

    private (Vector3 Line, Vector2 End, Quaternion Upper) Along(PinChain limb, MotionTransform[] pose)
    {
        var way = pose[limb.End].Position - pose[limb.Root].Position;
        var line = Vector3.Normalize(drawn?.Line(pose, limb.Root, limb.End) ?? way);
        return (line, new(Vector3.Dot(way, line), Vector3.Cross(way, line).Length()), Quaternion.Normalize(pose[limb.Root].Rotation));
    }

    /// <summary>The limb turned whole about its line, its end keeping its place and turn, as <see cref="LimbClear"/> swings it.</summary>
    private MotionTransform[] Turned(PinChain limb, int helper, MotionTransform[] pose, Quaternion turn)
    {
        var (local, model) = (MotionMath.LocalSpace(skeleton, pose), (MotionTransform[])pose.Clone());
        PinSolver.HoldTurn(skeleton, local, model, limb.Root, Quaternion.Normalize(turn * Quaternion.Normalize(pose[limb.Root].Rotation)));
        var holds = Quaternion.Normalize(pose[limb.End].Rotation);
        PinSolver.HoldTurn(skeleton, local, model, limb.End, drawn != null
            ? Quaternion.Normalize(Quaternion.Inverse(drawn.Given(model, limb.End)) * drawn.Given(pose, limb.End) * holds) : holds);
        if (helper >= 0)
        {
            local[helper] = local[helper] with
            {
                Rotation = MotionMath.HelperTurn(skeleton, limb.End, start[limb.End].Rotation, local[limb.End].Rotation, start[helper].Rotation),
            };
            PinSolver.Refresh(skeleton, local, model, helper);
        }
        // The turning worked without the bones' scales.
        for (var b = 0; b < model.Length; b++)
            model[b] = model[b] with { Scale = pose[b].Scale };
        return model;
    }
}
