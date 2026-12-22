using System.Numerics;

namespace InstantPose.Posing;

/// <summary>
/// A pose part of the way to another (an import's strength): each bone's turn, place and scale relative to its parent go part of the way, so
/// limbs keep their length, where a blend of the bones' places would shorten them. Pure; the offline tests compile this file.
/// </summary>
internal static class PoseBlend
{
    /// <summary>
    /// <paramref name="from"/> moved <paramref name="strength"/> (0 to 1) of the way to <paramref name="to"/>, both in the partial's model space.
    /// A bone the two hold alike, under parents they hold alike, stays exactly as it is. Neither array is changed.
    /// </summary>
    public static MotionTransform[] At(PartialSkeleton partial, MotionTransform[] from, MotionTransform[] to, float strength)
    {
        if (strength >= 1)
            return to;
        if (!(strength > 0) || from.Length != to.Length)
            return from;
        var blended = (MotionTransform[])from.Clone();
        var changed = new bool[from.Length];
        for (var b = 0; b < from.Length; b++)
        {
            var parent = partial.Bones[b].ParentIndex;
            if (to[b] == from[b] && (parent < 0 || !changed[parent]))
                continue;
            var model = parent < 0
                ? MotionMath.Lerp(from[b], to[b], strength)
                : MotionMath.Compose(blended[parent],
                    MotionMath.Lerp(MotionMath.Relative(from[parent], from[b]), MotionMath.Relative(to[parent], to[b]), strength));
            blended[b] = model with { Scale = Vector3.Lerp(from[b].Scale, to[b].Scale, strength) };
            changed[b] = true;
        }
        return blended;
    }
}