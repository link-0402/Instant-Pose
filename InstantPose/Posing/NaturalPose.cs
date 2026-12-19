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
    /// was past, at most <see cref="MarginShare"/> of the axis's width, rather than on it; the axes inside stay as they are. With
    /// <paramref name="room"/> (per bone, how far the base pose under the edits still swings up and down from where it is now on each axis, in
    /// degrees; the hints' Fix) an axis counts as past when its worst phase is, and is placed so that phase lands the margin inside the edge;
    /// the swing centred in the range when it and the margins don't fit. An axis with no room keeps the plain rule. With the base's own angles
    /// (the room's third part; null when not known) what the base alone is past an edge doesn't count, and no axis is brought further than the
    /// base's own angle: what the animation itself is past isn't the user's to fix.
    /// </summary>
    public static (MotionTransform[] Pose, List<(int Bone, float Excess)> Pulled) Clamp(SkeletonDescription skeleton, MotionTransform[] model,
        IReadOnlySet<int>? scope, Func<int, bool>? locked = null, float margin = 0, Func<int, (Vector3 Up, Vector3 Down, Vector3? Own)>? room = null)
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
            var (up, down, own) = room?.Invoke(b) ?? (Vector3.Zero, Vector3.Zero, null);
            var still = up == Vector3.Zero && down == Vector3.Zero && own == null;
            var excess = still ? JointLimits.Excess(limit, angles, Vector3.Zero)
                : Worst(limit.Twist, angles.X, up.X, down.X, own?.X) + Worst(limit.SwingY, angles.Y, up.Y, down.Y, own?.Y) +
                  Worst(limit.SwingZ, angles.Z, up.Z, down.Z, own?.Z);
            if (excess <= Inside)
                continue;
            var inside = margin > 0 || !still
                ? new Vector3(Inward(limit.Twist, angles.X, margin, up.X, down.X, own?.X), Inward(limit.SwingY, angles.Y, margin, up.Y, down.Y, own?.Y),
                    Inward(limit.SwingZ, angles.Z, margin, up.Z, down.Z, own?.Z))
                : JointLimits.Clamp(limit, angles, Vector3.Zero);
            local[b] = local[b] with { Rotation = JointLimits.FromAngles(rest, inside) };
            PinSolver.Refresh(skeleton, local, target, b);
            pulled.Add((b, excess));
        }
        return (target, pulled);
    }

    /// <summary>
    /// How many degrees <paramref name="value"/> lies past <paramref name="range"/> (taking in rest) at its worst phase, carried <paramref name="up"/>
    /// or <paramref name="down"/>, less on each edge what the base's own value <paramref name="own"/> (null when not known) is past it the same way.
    /// </summary>
    private static float Worst(JointRange range, float value, float up, float down, float? own)
    {
        range = range.Taking(0);
        var (high, low) = (value + up - range.Hi, range.Lo - (value - down));
        if (own is { } o)
            (high, low) = (high - MathF.Max(0, o + up - range.Hi), low - MathF.Max(0, range.Lo - (o - down)));
        return MathF.Max(0, MathF.Max(high, low));
    }

    /// <summary>
    /// <paramref name="value"/> past <paramref name="range"/> at its worst phase (carried <paramref name="up"/> or <paramref name="down"/>; both
    /// 0 for a still base) placed so that phase is <paramref name="margin"/> degrees (at most <see cref="MarginShare"/> of the width) inside the
    /// edge it passed; the cycle centred in the range when it and the margins don't fit. A value whose cycle stays inside stays, and none is
    /// brought past the base's own value <paramref name="own"/> (null when not known) on its way in.
    /// </summary>
    private static float Inward(JointRange range, float value, float margin, float up, float down, float? own)
    {
        if (own is not { } o)
            return Inward(range, value, margin, up, down);
        range = range.Taking(0);
        var inward = Math.Min(margin, MarginShare * (range.Hi - range.Lo));
        // The base's own band widens each edge it passes: that far out is the animation's, not the user's.
        if (value + up <= MathF.Max(range.Hi, o + up) && value - down >= MathF.Min(range.Lo, o - down))
            return value;
        if (up + down + 2 * inward > range.Hi - range.Lo)
        {
            var centred = (range.Lo + range.Hi) / 2 - (up - down) / 2;
            return Math.Clamp(value, MathF.Min(centred, o), MathF.Max(centred, o));
        }
        return Math.Clamp(value, MathF.Min(range.Lo + inward + down, o), MathF.Max(range.Hi - inward - up, o));
    }

    private static float Inward(JointRange range, float value, float margin, float up, float down)
    {
        range = range.Taking(0);
        var inward = Math.Min(margin, MarginShare * (range.Hi - range.Lo));
        if (up == 0 && down == 0)
            return value < range.Lo ? range.Lo + inward : value > range.Hi ? range.Hi - inward : value;
        if (value + up <= range.Hi && value - down >= range.Lo)
            return value;
        if (up + down + 2 * inward > range.Hi - range.Lo)
            return (range.Lo + range.Hi) / 2 - (up - down) / 2;
        return value + up > range.Hi ? range.Hi - inward - up : range.Lo + inward + down;
    }
}
