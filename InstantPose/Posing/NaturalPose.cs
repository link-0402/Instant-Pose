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
    /// <paramref name="room"/> (per bone and its local turn as it now stands, the band the base pose's cycle under the edits takes it through,
    /// <see cref="SwingBand"/>; the hints' Fix) an axis counts as past when its worst phase is, and is placed so that phase lands the margin
    /// inside the edge; the swing centred in the range when it and the margins don't fit. What the base alone is past an edge doesn't count, and
    /// no axis is brought further than the base's own angle: what the animation itself is past isn't the user's to fix. The base's swing mixes
    /// across axes under an edit's turn, so placing one axis changes the others' bands: the band is read again for the new turn and the axes
    /// first moved placed again, up to <see cref="Passes"/> times or until they settle. A bone the room gives no band keeps the plain rule.
    /// </summary>
    public static (MotionTransform[] Pose, List<(int Bone, float Excess)> Pulled) Clamp(SkeletonDescription skeleton, MotionTransform[] model,
        IReadOnlySet<int>? scope, Func<int, bool>? locked = null, float margin = 0, Func<int, Quaternion, SwingBand?>? room = null)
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
            float excess;
            if (room?.Invoke(b, local[b].Rotation) is { } band)
            {
                JointRange[] ranges = [limit.Twist, limit.SwingY, limit.SwingZ];
                // Per axis: whether it takes its band (a hinted one, or one a later pass found pushed out), whether a pass moved it, and how
                // far its cycle was past before the fix.
                var (takes, moved, before) = (new[] { band.Hinted.X > 0, band.Hinted.Y > 0, band.Hinted.Z > 0 }, new bool[3], new float[3]);
                excess = 0;
                for (var i = 0; i < 3; i++)
                {
                    before[i] = Worst(ranges[i], Of(band.Least, i), Of(band.Most, i), Of(band.OwnLeast, i), Of(band.OwnMost, i));
                    excess += takes[i] ? before[i] : Worst(ranges[i], Of(angles, i), Of(angles, i), Of(band.Own, i), Of(band.Own, i));
                }
                if (excess <= Inside)
                    continue;
                var changed = false;
                for (var pass = 0; pass < Passes; pass++)
                {
                    var next = angles;
                    for (var i = 0; i < 3; i++)
                    {
                        var (value, own) = (Of(angles, i), Of(band.Own, i));
                        float placed;
                        if (pass == 0)
                            placed = takes[i]
                                ? Inward(ranges[i], value, margin, Of(band.Least, i), Of(band.Most, i), Of(band.OwnLeast, i), Of(band.OwnMost, i), own, false, band.Bounded)
                                : Inward(ranges[i], value, margin, value, value, own, own, own, false, band.Bounded);
                        else
                        {
                            // A later pass: an axis placed on its band is placed again on the new one, and one the new edit pushed further out
                            // than it was before the fix (and past a hint's half degree) is taken in; one already past, or ignored, is left.
                            var pushed = Worst(ranges[i], Of(band.Least, i), Of(band.Most, i), Of(band.OwnLeast, i), Of(band.OwnMost, i)) >
                                         MathF.Max(before[i], PoseHints.MinDegrees);
                            if (!(takes[i] && moved[i]) && !pushed)
                                continue;
                            takes[i] = true;
                            // One past by a hint's worth before and not hinted (the user ignored it, or left it out) goes back to as far
                            // past as it was, not inside.
                            var slack = Of(band.Hinted, i) > 0 || before[i] <= PoseHints.MinDegrees ? 0 : before[i];
                            var range = new JointRange(ranges[i].Lo - slack, ranges[i].Hi + slack);
                            placed = Inward(range, value, slack > 0 ? 0 : margin, Of(band.Least, i), Of(band.Most, i), Of(band.OwnLeast, i), Of(band.OwnMost, i),
                                own, true, band.Bounded);
                        }
                        moved[i] |= placed != value;
                        next = With(next, i, placed);
                    }
                    if (MathF.Abs(next.X - angles.X) + MathF.Abs(next.Y - angles.Y) + MathF.Abs(next.Z - angles.Z) < (pass == 0 ? float.Epsilon : Settled))
                        break;
                    changed = true;
                    angles = next;
                    local[b] = local[b] with { Rotation = JointLimits.FromAngles(rest, angles) };
                    if (pass + 1 < Passes && room(b, local[b].Rotation) is { } again)
                        band = again;
                    else
                        break;
                }
                // Nothing to place (held by the base's own band or value): the bone keeps its turn bit for bit.
                if (!changed)
                    continue;
            }
            else
            {
                excess = JointLimits.Excess(limit, angles, Vector3.Zero);
                if (excess <= Inside)
                    continue;
                var inside = margin > 0
                    ? new Vector3(Inward(limit.Twist, angles.X, margin), Inward(limit.SwingY, angles.Y, margin), Inward(limit.SwingZ, angles.Z, margin))
                    : JointLimits.Clamp(limit, angles, Vector3.Zero);
                local[b] = local[b] with { Rotation = JointLimits.FromAngles(rest, inside) };
            }
            PinSolver.Refresh(skeleton, local, target, b);
            pulled.Add((b, excess));
        }
        return (target, pulled);
    }

    /// <summary>How many times at most <see cref="Clamp"/> places a bone's axes against its band (the first pass and the ones that settle it).</summary>
    public const int Passes = 4;

    // Degrees all axes together may still move in a pass for the placing to count as settled.
    internal const float Settled = 1e-3f;

    /// <summary>
    /// How many degrees the band from <paramref name="least"/> to <paramref name="most"/> lies past <paramref name="range"/> (taking in rest) at
    /// its worst phase, less on each edge what the base's own band (<paramref name="ownLeast"/> to <paramref name="ownMost"/>) is past it.
    /// </summary>
    private static float Worst(JointRange range, float least, float most, float ownLeast, float ownMost)
    {
        range = range.Taking(0);
        var (high, low) = (most - range.Hi - MathF.Max(0, ownMost - range.Hi), range.Lo - least - MathF.Max(0, range.Lo - ownLeast));
        return MathF.Max(0, MathF.Max(high, low));
    }

    /// <summary>
    /// <paramref name="value"/>, whose cycle runs from <paramref name="least"/> to <paramref name="most"/>, placed so that the cycle's worst phase is
    /// <paramref name="margin"/> degrees (at most <see cref="MarginShare"/> of the width) inside the edge it passed; the cycle centred in the range
    /// when it and the margins don't fit. A value whose cycle stays inside the range, widened by the base's own band (<paramref name="ownLeast"/>
    /// to <paramref name="ownMost"/>: that far out is the animation's), stays, but not when <paramref name="settle"/> (a later pass, placing an
    /// axis the first moved: it goes the margin in). With <paramref name="bounded"/> (the edit on the base next to nothing, <see cref="Untouched"/>)
    /// none is brought past the base's own value <paramref name="own"/> on its way in: there, it is the edit undone. A bigger edit's turn mixes
    /// the base's swing across axes, so the base's own value on one axis is no longer the unedited one, and the axis goes all the way.
    /// </summary>
    private static float Inward(JointRange range, float value, float margin, float least, float most, float ownLeast, float ownMost, float own, bool settle,
        bool bounded)
    {
        range = range.Taking(0);
        var inward = Math.Min(margin, MarginShare * (range.Hi - range.Lo));
        var (up, down) = (most - value, value - least);
        if (!settle && most <= MathF.Max(range.Hi, ownMost) && least >= MathF.Min(range.Lo, ownLeast))
            return value;
        var target = up + down + 2 * inward > range.Hi - range.Lo ? (range.Lo + range.Hi) / 2 - (up - down) / 2
            : MathF.Max(range.Lo + inward + down, MathF.Min(value, range.Hi - inward - up));
        // Stopped at the base's own value only when it lies on the way.
        return bounded && (own - value) * (target - own) > 0 ? own : target;
    }

    /// <summary>The largest turn, in degrees, an edit can have and count as none (<see cref="Untouched"/>).</summary>
    public const float UntouchedDegrees = 1;

    /// <summary>Whether <paramref name="edit"/> (a bone's turn on top of its base) turns less than <see cref="UntouchedDegrees"/>.</summary>
    public static bool Untouched(Quaternion edit) =>
        2 * MathF.Acos(MathF.Min(1, MathF.Abs(Quaternion.Normalize(edit).W))) < UntouchedDegrees * MathF.PI / 180;

    private static float Of(Vector3 angles, int axis) => axis switch { 0 => angles.X, 1 => angles.Y, _ => angles.Z };

    private static Vector3 With(Vector3 angles, int axis, float value) =>
        axis switch { 0 => angles with { X = value }, 1 => angles with { Y = value }, _ => angles with { Z = value } };

    /// <summary><paramref name="value"/> past <paramref name="range"/> (taking in rest) brought <paramref name="margin"/> degrees (at most <see cref="MarginShare"/> of the width) inside the edge it passed; inside, it stays.</summary>
    private static float Inward(JointRange range, float value, float margin)
    {
        range = range.Taking(0);
        var inward = Math.Min(margin, MarginShare * (range.Hi - range.Lo));
        return value < range.Lo ? range.Lo + inward : value > range.Hi ? range.Hi - inward : value;
    }
}

/// <summary>
/// One bone's band for <see cref="NaturalPose.Clamp"/>'s room, per axis (twist, side, bend; degrees, as <see cref="JointLimits.Angles"/> gives
/// them): <paramref name="Least"/> and <paramref name="Most"/> the posed bone's over the base pose's cycle (taking in where it is now),
/// <paramref name="OwnLeast"/> and <paramref name="OwnMost"/> the base's own over the same cycle, <paramref name="Own"/> the base's own now;
/// <paramref name="Hinted"/> 1 on the axes that take the band. The others are read as they stand, unless placing the hinted ones pushes them out.
/// <paramref name="Bounded"/> when the bone's edit is next to nothing (<see cref="NaturalPose.Untouched"/>), so the base's own value bounds the fix.
/// </summary>
internal readonly record struct SwingBand(Vector3 Least, Vector3 Most, Vector3 OwnLeast, Vector3 OwnMost, Vector3 Own, Vector3 Hinted, bool Bounded);
