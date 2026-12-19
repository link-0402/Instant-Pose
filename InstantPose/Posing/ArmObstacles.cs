using System.Numerics;

namespace InstantPose.Posing;

/// <summary>
/// What a whole-arm reach keeps its arm out of (<see cref="ArmReachSolver"/>): a body made of parts, each asked how deep a ball on the arm
/// sinks into it in the pose the solve has now, so a part carried by the bones the solve turns moves with them. The capsules here stand in
/// for the body until its mesh surface is read (<see cref="Contact.PosedSurface"/>). Pure; the offline tests compile this file.
/// </summary>
internal interface IArmObstacle
{
    /// <summary>How many parts the body has: each is a residual of its own, so the solve follows each part's surface smoothly.</summary>
    int Parts { get; }

    /// <summary>
    /// How deep a ball at <paramref name="point"/> (model space) <paramref name="radius"/> metres thick sinks into part <paramref name="part"/>
    /// of the body as <paramref name="model"/> (every bone's model transform, by skeleton index) poses it: positive inside, 0 or less outside.
    /// </summary>
    float Depth(int part, Vector3 point, float radius, ReadOnlySpan<MotionTransform> model);
}

/// <summary>
/// The actor's own torso, neck and head as three capsules on its bones: the torso from the hips up the back to the chest bone, the neck from
/// its bone to the head's, and the head a short capsule above the head bone along the neck's line. Their thickness comes from the skeleton's
/// rest shoulder width, so a small race gets a small body; the arm is a ball <see cref="Arm"/> thick. Pure; the offline tests compile this file.
/// </summary>
internal sealed class CapsuleBody : IArmObstacle
{
    /// <summary>The torso's radius as a share of half the rest distance between the two shoulder joints.</summary>
    public const float TorsoShare = .6f;
    /// <summary>The neck's, the head's and the arm's radius as shares of the torso's.</summary>
    public const float NeckShare = .45f, HeadShare = .9f, ArmShare = .3f;

    private readonly int hips, chest, neck, head;

    private CapsuleBody(int hips, int chest, int neck, int head, float torso)
    {
        (this.hips, this.chest, this.neck, this.head) = (hips, chest, neck, head);
        Torso = torso;
    }

    /// <summary>The torso's radius, in metres.</summary>
    public float Torso { get; }

    /// <summary>The arm's radius, in metres: how thick the balls along the arm are.</summary>
    public float Arm => ArmShare * Torso;

    /// <summary>The neck's and the head's parts are there only when the skeleton has both bones.</summary>
    public int Parts => neck >= 0 && head >= 0 ? 3 : 1;

    /// <summary>
    /// The body of <paramref name="skeleton"/>, whose back ends at <paramref name="chest"/> (the bone the clavicles hang from) and starts at
    /// <paramref name="spineBase"/>; <paramref name="neck"/> and <paramref name="head"/> are -1 when it lacks them. Null without a width to
    /// size it by.
    /// </summary>
    public static CapsuleBody? For(SkeletonDescription skeleton, int spineBase, int chest, int neck, int head)
    {
        var index = MotionMath.Index(skeleton);
        var rest = skeleton.RestModel();
        float half;
        if (index.TryGetValue("j_ude_a_l", out var left) && index.TryGetValue("j_ude_a_r", out var right))
            half = Vector3.Distance(rest[left].Position, rest[right].Position) / 2;
        else if (index.TryGetValue("j_ude_a_l", out var one) || index.TryGetValue("j_ude_a_r", out one))
            half = Vector3.Distance(rest[one].Position, rest[chest].Position);
        else
            return null;
        if (!(half > 1e-3f) || !float.IsFinite(half))
            return null;
        var hips = index.TryGetValue(PinChains.Hips, out var found) ? found : spineBase;
        return new CapsuleBody(hips, chest, neck, head, TorsoShare * half);
    }

    public float Depth(int part, Vector3 point, float radius, ReadOnlySpan<MotionTransform> model)
    {
        switch (part)
        {
            case 0:
                return Torso + radius - Distance(point, model[hips].Position, model[chest].Position);
            case 1:
                return NeckShare * Torso + radius - Distance(point, model[neck].Position, model[head].Position);
            default:
                var top = model[head].Position;
                var up = top - model[neck].Position;
                var size = HeadShare * Torso;
                var end = up.Length() > 1e-6f ? top + Vector3.Normalize(up) * size : top;
                return size + radius - Distance(point, top, end);
        }
    }

    /// <summary>How far <paramref name="point"/> is from the segment from <paramref name="a"/> to <paramref name="b"/>.</summary>
    public static float Distance(Vector3 point, Vector3 a, Vector3 b)
    {
        var along = b - a;
        var length = along.LengthSquared();
        var t = length < 1e-12f ? 0 : Math.Clamp(Vector3.Dot(point - a, along) / length, 0, 1);
        return Vector3.Distance(point, a + along * t);
    }
}
