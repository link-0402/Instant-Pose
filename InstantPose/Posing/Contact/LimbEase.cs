using System.Numerics;

namespace InstantPose.Posing.Contact;

/// <summary>
/// Shows a dragged limb's elbow or knee turning to where the solve has it at <see cref="Speed"/> at most: a limb that changes sides round a body, or
/// one kept out of a body only from the middle of the drag on, goes there over a few frames instead of in one. Only the turn about the line from
/// the limb's root to its end is eased, measured from the pose last shown, so the hand or foot is always drawn where the solve has it (with Customize+
/// the line that keeps the drawn one, <see cref="LinkIk.Posing.DrawnPose.Line"/>). One object per drag; a solve is never made from an eased pose. Pure;
/// the offline tests compile this file.
/// </summary>
internal sealed class LimbEase
{
    /// <summary>How fast an elbow or a knee may turn about its limb's line, degrees a second.</summary>
    public const float Speed = 360;

    // Float noise in radians.
    private const float Noise = 1e-4f;

    private readonly SkeletonDescription skeleton;
    private readonly MotionTransform[] start;
    private readonly LinkIk.Posing.DrawnPose? drawn;
    private readonly (PinChain Chain, int Helper)[] limbs;
    // Each limb's line, a unit vector, and its upper bone's turn, in the pose last shown and in the one last eased. The bone's turn tells which way
    // the middle joint lies, for a straight limb too.
    private readonly (Vector3 Line, Quaternion Upper)[] shown, next;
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
            var most = Speed * MathF.PI / 180 * passed;
            if (!(MathF.Abs(turn) > most + Noise))
                continue;
            behind = true;
            var back = Quaternion.CreateFromAxisAngle(to.Line, MathF.CopySign(most, turn) - turn);
            pose = Turned(limbs[i].Chain, limbs[i].Helper, pose, back);
            next[i] = (to.Line, back * to.Upper);
        }
        return pose;
    }

    /// <summary>The last <see cref="Apply"/> is the pose shown.</summary>
    public void Keep()
    {
        next.CopyTo(shown, 0);
        Behind = behind;
    }

    private (Vector3 Line, Quaternion Upper) Along(PinChain limb, MotionTransform[] pose) =>
        (Vector3.Normalize(drawn?.Line(pose, limb.Root, limb.End) ?? pose[limb.End].Position - pose[limb.Root].Position), Quaternion.Normalize(pose[limb.Root].Rotation));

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
