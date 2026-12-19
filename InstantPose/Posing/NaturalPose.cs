using System.Numerics;

namespace InstantPose.Posing;

/// <summary>
/// The natural joints button: every joint turned past its human range (<see cref="JointLimits"/>, IP's copied table, the one IK
/// uses) goes back to the range's edge, with no margin, and the bones below it keep their local transforms. Clamp only: Instant
/// Edit's tighter neck, head and clavicle ranges, its spin and stretch handling and its hand and foot holds stay out. Copied from
/// Instant Edit's <c>Services/Animations/Motion/NaturalJoints.cs</c> (<c>IsHand</c>, the one-bone <c>Clamp</c> and its threshold).
/// Pure; the offline tests compile this file.
/// </summary>
internal static class NaturalPose
{
    // The wrists and fingers, which the whole-body clamp leaves alone; a selection naming them takes them (Instant Edit's rule for a
    // layer listing bones, user ruling 2026-11-15).
    private static readonly string[] Hands = ["j_te_", "j_hito_", "j_oya_", "j_naka_", "j_kusu_", "j_ko_", "iv_"];

    // Degrees past a range below this are float noise.
    private const float Inside = 1e-3f;

    // The most of an axis's width a margin (Clamp's) takes, so a narrow range keeps room between its edges.
    internal const float MarginShare = .1f;

    /// <summary>Whether <paramref name="name"/> is a wrist or a finger.</summary>
    public static bool IsHand(string name) => Hands.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal));

    /// <summary>
    /// Whether <see cref="Clamp"/> looks at bone <paramref name="b"/>: one with a parent and a range, in <paramref name="scope"/> (every bone
    /// but the wrists and fingers when null), not <paramref name="locked"/>.
    /// </summary>
    public static bool Takes(SkeletonDescription skeleton, int b, IReadOnlySet<int>? scope, Func<int, bool>? locked) =>
        skeleton.Bones[b].Parent >= 0 && (scope != null ? scope.Contains(b) : !IsHand(skeleton.Bones[b].Name)) && locked?.Invoke(b) != true &&
        JointLimits.For(skeleton, b) != null;

    /// <summary>
    /// <paramref name="model"/> (model space) with each limited bone of <paramref name="scope"/> (every bone but the wrists and fingers when
    /// null) brought inside its range, parents first, and the bones below following it; with the bones pulled back and how many degrees
    /// each was past its range. A root bone (a face's own <c>j_kao</c>) and a bone <paramref name="locked"/> holds are left alone. Rest is
    /// inside every range, so each range is read as it is, never widened to take in the pose. A pose with nothing past its range comes
    /// back bit for bit. With a <paramref name="margin"/> (degrees; the hints' Fix) each axis past its range stops that far inside the edge it
    /// was past, at most <see cref="MarginShare"/> of the axis's width, rather than on it; the axes inside stay as they are.
    /// </summary>
    public static (MotionTransform[] Pose, List<(int Bone, float Excess)> Pulled) Clamp(SkeletonDescription skeleton, MotionTransform[] model,
        IReadOnlySet<int>? scope, Func<int, bool>? locked = null, float margin = 0)
    {
        var target = (MotionTransform[])model.Clone();
        var pulled = new List<(int Bone, float Excess)>();
        MotionTransform[]? local = null;
        for (var b = 0; b < skeleton.Bones.Length; b++)
        {
            if (!Takes(skeleton, b, scope, locked) || JointLimits.For(skeleton, b) is not { } limit)
                continue;
            local ??= MotionMath.LocalSpace(skeleton, model);
            var rest = skeleton.Bones[b].Reference.Rotation;
            var angles = JointLimits.Angles(rest, local[b].Rotation);
            var excess = JointLimits.Excess(limit, angles, Vector3.Zero);
            if (excess <= Inside)
                continue;
            var inside = margin > 0
                ? new Vector3(Inward(limit.Twist, angles.X, margin), Inward(limit.SwingY, angles.Y, margin), Inward(limit.SwingZ, angles.Z, margin))
                : JointLimits.Clamp(limit, angles, Vector3.Zero);
            local[b] = local[b] with { Rotation = JointLimits.FromAngles(rest, inside) };
            PinSolver.Refresh(skeleton, local, target, b);
            pulled.Add((b, excess));
        }
        return (target, pulled);
    }

    /// <summary><paramref name="value"/> past <paramref name="range"/> brought <paramref name="margin"/> degrees inside the edge it was past (at most <see cref="MarginShare"/> of the width); a value inside stays.</summary>
    private static float Inward(JointRange range, float value, float margin)
    {
        range = range.Taking(0);
        var inward = Math.Min(margin, MarginShare * (range.Hi - range.Lo));
        return value < range.Lo ? range.Lo + inward : value > range.Hi ? range.Hi - inward : value;
    }
}
