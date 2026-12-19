using System.Numerics;

namespace InstantPose.Posing.Contact;

/// <summary>
/// The "hand inside body" pose hint (step A2 of the contact map, <see cref="HintAxis.Inside"/>): the palm centre (<see cref="PalmRig"/>) or a
/// fingertip more than <see cref="Warn"/> under the outer layer of a body, the actor's own without that arm or another one near, Bad past
/// <see cref="Bad"/>. Measured on the pose as drawn against the bodies as drawn, so Customize+ scale and a gaze need no mapping. Only a hand whose
/// arm or fingers carry an edit is checked (<see cref="Edited"/>), as the other hints flag only edited bones. Its Fix puts the palm on the outer
/// spot nearest its centre within <see cref="FixReach"/>, through Place on body's solve. Pure; the offline tests compile this file.
/// </summary>
internal static class HandInside
{
    /// <summary>How deep under the surface a palm centre or fingertip must lie for a hint, and for a Bad one, world metres.</summary>
    public const float Warn = .015f, Bad = .04f;

    /// <summary>How far down a point's depth is read, world metres; a point deeper reads as this deep.</summary>
    public const float Reach = .1f;

    /// <summary>How far from the palm centre the spot its Fix places the palm on may lie, world metres.</summary>
    public const float FixReach = .1f;

    /// <summary>
    /// Whether a bone of <paramref name="palm"/>'s hand carries an edit (<paramref name="edited"/>, by skeleton index): its clavicle, upper arm,
    /// forearm, the hand, its wrist helper or a finger.
    /// </summary>
    public static bool Edited(SkeletonDescription skeleton, PalmRig palm, Func<int, bool> edited)
    {
        var clavicle = skeleton.Bones[palm.Upper].Parent;
        if (edited(palm.Hand) || edited(palm.Forearm) || edited(palm.Upper) || clavicle >= 0 && edited(clavicle) || palm.Helper >= 0 && edited(palm.Helper))
            return true;
        foreach (var chain in palm.Fingers.Chains)
            foreach (var bone in chain.Bones)
                if (edited(bone))
                    return true;
        return false;
    }

    /// <summary>
    /// The hint for <paramref name="palm"/>'s hand in <paramref name="pose"/> (model space, as drawn) against <paramref name="surface"/> (the bodies
    /// as drawn, seen from that model space), or null when neither the palm centre nor a fingertip is past <see cref="Warn"/>; the deepest one
    /// counts, and <paramref name="owner"/> names whose body it is in (null for the actor's own). Also the palm centre in the world, for the Fix.
    /// </summary>
    public static (PoseHint? Hint, Vector3 Palm) Check(PalmRig palm, ReadOnlySpan<MotionTransform> pose, ContactSurface surface, Func<int, string?>? owner = null)
    {
        var centre = palm.CentreOf(pose[palm.Hand]);
        var world = Vector3.Transform(centre, surface.World);
        var max = surface.Model(Reach);
        // Hair is left out: it is soft and often sits off the skin, so a hand in it (behind the head, through a ponytail) isn't in a body.
        var (deepest, actor) = (-surface.Signed(centre, max, out var at, noHair: true), at);
        foreach (var chain in palm.Fingers.Chains)
            if (-surface.Signed(PalmRig.Points(chain, pose)[^1], max, out var tipActor, noHair: true) is var depth && depth > deepest)
                (deepest, actor) = (depth, tipActor);
        var metres = deepest * surface.Scale;
        if (!(metres > Warn))
            return (null, world);
        var hand = palm.Side == MotionSide.Left ? PinChains.HandL : PinChains.HandR;
        return (new PoseHint(hand, palm.Side, HintAxis.Inside, metres * 100, metres > Bad ? HintSeverity.Bad : HintSeverity.Warn, Owner: actor >= 0 ? owner?.Invoke(actor) : null), world);
    }
}
