using System.Numerics;

namespace InstantPose.Posing.Contact;

/// <summary>
/// Takes a hand let go on a body from the pose last shown to the one its full solve settled on, every joint by the same share of its way, at <see cref="Speed"/> on average for the bone that
/// goes farthest. The solve is done once, at the release; this only shows the way there. Pure; the offline tests compile this file.
/// </summary>
internal sealed class ReleaseEase
{
    /// <summary>How fast the bone that goes farthest moves on average, metres a second.</summary>
    public const float Speed = 1;

    /// <summary>The longest the way takes, seconds.</summary>
    public const float Longest = .4f;

    // The way is measured along this many pieces: joints turning together go round about.
    private const int Pieces = 8;

    private readonly SkeletonDescription skeleton;
    private readonly MotionTransform[] from, to, fromLocal, toLocal;
    private float shown, next;

    /// <param name="from">The model pose shown last.</param>
    /// <param name="to">The one to end on. Neither is written to.</param>
    public ReleaseEase(SkeletonDescription skeleton, MotionTransform[] from, MotionTransform[] to)
    {
        (this.skeleton, this.from, this.to) = (skeleton, from, to);
        (fromLocal, toLocal) = (MotionMath.LocalSpace(skeleton, from), MotionMath.LocalSpace(skeleton, to));
        var (ways, last) = (new float[from.Length], from);
        for (var piece = 1; piece <= Pieces; piece++)
        {
            var on = At((float)piece / Pieces);
            for (var b = 0; b < ways.Length; b++)
                ways[b] += Vector3.Distance(last[b].Position, on[b].Position);
            last = on;
        }
        Seconds = MathF.Min(Longest, ways.Max() / Speed);
    }

    /// <summary>How long the way takes, seconds.</summary>
    public float Seconds { get; }

    /// <summary>Whether the pose last shown isn't the end yet.</summary>
    public bool Behind { get; private set; } = true;

    /// <summary>The pose <paramref name="seconds"/> after the last one shown; the end itself once there, and with null, for a pose that isn't eased.</summary>
    public MotionTransform[] Apply(float? seconds)
    {
        next = seconds is { } passed && Seconds > 0 ? MathF.Min(1, shown + MathF.Min(passed, LimbEase.LongestFrame) / Seconds) : 1;
        return At(MotionMath.SmoothStep(next));
    }

    /// <summary>The last <see cref="Apply"/> is the pose shown.</summary>
    public void Keep() => (shown, Behind) = (next, next < 1);

    private MotionTransform[] At(float share)
    {
        if (share >= 1)
            return to;
        var (pose, moved) = ((MotionTransform[])from.Clone(), new bool[from.Length]);
        for (var b = 0; b < pose.Length; b++)
        {
            var parent = skeleton.Bones[b].Parent;
            if (!(moved[b] = fromLocal[b] != toLocal[b] || parent >= 0 && moved[parent]))
                continue;
            var local = MotionMath.Lerp(fromLocal[b], toLocal[b], share);
            // A bone scaled to 0 hides itself alone, not those below it.
            pose[b] = (parent < 0 ? local : MotionMath.Compose(pose[parent], local)) with { Scale = from[b].Scale };
        }
        return pose;
    }
}
