using System.Collections.Immutable;

namespace InstantPose.Posing.Contact;

/// <summary>
/// The Keep out of bodies box for one drag: each hand or foot of <see cref="Ends"/> keeps its place and turn, and its elbow or knee swings aside
/// when the solve sinks the limb into a body, the actor's own without that limb or another one near (<see cref="LimbClear"/>). The body follows
/// the bones the drag's solve turns (<see cref="PosedSurface"/>), so one held foot's leg keeps out of the other's too. Making it takes tens of
/// milliseconds on full bodies: off the framework thread. Pure; the offline tests compile this file.
/// </summary>
internal sealed class LimbGuard
{
    private readonly LimbClear[] limbs;

    /// <param name="bodies">The bodies as read where the drag began, seen from the posed actor's model space.</param>
    /// <param name="start">The model pose the drag began from.</param>
    /// <param name="twin">The mirror mode's own drag, null without one.</param>
    /// <param name="ends">What <see cref="Ends"/> gave for the two.</param>
    /// <param name="boneOf">A surface bone's name to its index in <paramref name="skeleton"/>, -1 for none; by name when null.</param>
    /// <param name="shape">How thick the actor's limbs are; null for a share of their length.</param>
    public LimbGuard(ContactSurface bodies, SkeletonDescription skeleton, MotionTransform[] start, IkDrag drag, IkDrag? twin, ImmutableArray<int> ends, int ownActor,
        Func<string, int>? boneOf = null, LinkIk.BodyShape? shape = null)
    {
        int[] carries = [.. drag.Carries.Concat(twin?.Carries ?? []).Distinct()];
        // Its triangles, not the stand-in: a stand-in's depth goes in steps, which a limb would jump by.
        limbs =
        [
            .. ends.Select(end => LimbClear.For(skeleton, skeleton.Bones[end].Name, start,
                new PosedSurface(bodies, skeleton, start, carries, ownActor, boneOf, triangles: true, LimbBones.Of(skeleton, end)), shape)).OfType<LimbClear>(),
        ];
    }

    /// <summary>
    /// The hands and feet a drag's limbs keep out for: <paramref name="drag"/>'s (<see cref="IkDrag.Guarded"/>) and, when it has any, its mirror
    /// <paramref name="twin"/>'s; none when nothing is to be kept out. A hand whose wrist helper is <paramref name="locked"/> is left out, as the swing
    /// rolls the helper.
    /// </summary>
    public static ImmutableArray<int> Ends(SkeletonDescription skeleton, IkDrag drag, IkDrag? twin, Func<int, bool>? locked)
    {
        var index = MotionMath.Index(skeleton);
        return drag.Guarded.IsEmpty ? [] : [.. drag.Guarded.Concat(twin?.Guarded ?? []).Where(end => !PoseIk.WristHelpers.Any(wrist =>
            wrist.Hand == skeleton.Bones[end].Name && index.TryGetValue(wrist.Helper, out var helper) && locked?.Invoke(helper) == true))];
    }

    /// <summary>
    /// <paramref name="solved"/>, the drag's solve from its start (never written to), with every limb brought out of the bodies as far as a swing
    /// can; itself when none sinks in deeper than where the drag began.
    /// </summary>
    public MotionTransform[] Apply(MotionTransform[] solved) => limbs.Aggregate(solved, (pose, limb) => limb.Apply(pose));

    /// <summary>How far each limb swung in the last <see cref="Apply"/>, degrees.</summary>
    public IEnumerable<float> Swings => limbs.Select(limb => limb.Last.Angle);
}
