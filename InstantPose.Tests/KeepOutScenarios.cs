using System.Collections.Immutable;
using System.Numerics;
using InstantPose.Posing;
using InstantPose.Posing.Contact;
using InstantPose.Tests.Support;
using Rig = InstantPose.Tests.HandContactScenarios.Rig;

namespace InstantPose.Tests;

/// <summary>
/// The Keep out of bodies box (<see cref="LimbGuard"/>) on the hand contact tests' body: a dragged foot, a hip drag's held feet and a plain hand
/// drag swing the knee or elbow out of a partner, the dragged end and the held feet staying put; the actor's own leg never counts against itself,
/// nothing changes away from bodies, and which drags it applies to.
/// </summary>
internal static class KeepOutScenarios
{
    public static void Run()
    {
        Scenarios.Run(ADraggedFootsKneeSwingsOut);
        Scenarios.Run(AHipDragsKneesSwingOut);
        Scenarios.Run(ADraggedHandsElbowSwingsOut);
        Scenarios.Run(TheTwinsKneeSwingsOutToo);
        Scenarios.Run(NothingNearLeavesTheDrag);
        Scenarios.Run(TheDraggedLegIsNoObstacle);
        Scenarios.Run(TheOtherLegIsAnObstacle);
        Scenarios.Run(WhichEndsAreKeptOut);
    }

    static IkDrag Drag(Rig rig, string bone, DragHolds? holds = null, Func<int, bool>? locked = null) =>
        new(rig.Skeleton, rig.At(bone), [rig.At(bone)], [bone], holds ?? new DragHolds(), true, false, locked);

    static LimbGuard Guard(Rig rig, BodySurface surface, IkDrag drag, IkDrag? twin = null) =>
        new(new ContactSurface(surface, Matrix4x4.Identity), rig.Skeleton, rig.Pose, drag, twin, LimbGuard.Ends(rig.Skeleton, drag, twin, null), 200);

    /// <summary>How deep a joint lies inside the surface, metres; negative outside.</summary>
    static float Inside(BodySurface surface, Vector3 joint) => -new ContactSurface(surface, Matrix4x4.Identity).Signed(joint, 0.3f, out _);

    /// <summary>A partner's ball (object 201) the joint of <paramref name="solved"/> sinks 3 cm into, its middle a little toward the body's middle, so out is outward.</summary>
    static HandContactScenarios.Mesh BallAt(Vector3 joint)
    {
        const float radius = 0.1f;
        return HandContactScenarios.Sphere(joint + new Vector3(-MathF.Sign(joint.X) * (radius - 0.03f), 0, 0), radius);
    }

    /// <summary>The ends keep the place and turn the drag gave them, the joints come out, and nothing but the limbs changed.</summary>
    static void SwungOut(Rig rig, BodySurface surface, MotionTransform[] solved, MotionTransform[] kept, params (string Joint, string End)[] limbs)
    {
        Assertions.Require(!ReferenceEquals(solved, kept), "the limb is swung");
        foreach (var (joint, end) in limbs)
        {
            var (before, after) = (Inside(surface, solved[rig.At(joint)].Position), Inside(surface, kept[rig.At(joint)].Position));
            Assertions.Check(before > 0.02f && after < before - 0.02f, $"{joint} comes out of the partner ({before * 100:F1} cm deep, then {after * 100:F1})");
            Assertions.Check(Vector3.Distance(solved[rig.At(end)].Position, kept[rig.At(end)].Position) < 1e-4f &&
                             MathF.Abs(Quaternion.Dot(solved[rig.At(end)].Rotation, kept[rig.At(end)].Rotation)) > 1 - 1e-5f, $"{end} stays where the drag has it");
        }
        var changed = limbs.SelectMany(limb => LimbBones.Of(rig.Skeleton, limb.End)).ToHashSet();
        Assertions.Check(Enumerable.Range(0, solved.Length).All(b => changed.Contains(b) || solved[b] == kept[b]), "no other bone moves");
    }

    static void ADraggedFootsKneeSwingsOut()
    {
        var rig = HandContactScenarios.Build();
        var drag = Drag(rig, "j_asi_d_l");
        var solved = drag.Move(rig.Pose, new Vector3(0, 0.3f, 0.1f), 0);
        var surface = HandContactScenarios.Surface((BallAt(solved[rig.At("j_asi_b_l")].Position), 1));
        var guard = Guard(rig, surface, drag);
        var copy = solved.ToArray();
        var kept = guard.Apply(solved);
        SwungOut(rig, surface, solved, kept, ("j_asi_b_l", "j_asi_d_l"));
        Assertions.Check(solved.SequenceEqual(copy), "the drag's solve isn't written to");
        Assertions.Check(guard.Swings.Single() is var swing && MathF.Abs(swing) > 1, $"and the swing is told ({guard.Swings.Single():F1} degrees)");
    }

    static void AHipDragsKneesSwingOut()
    {
        var rig = HandContactScenarios.Build();
        var drag = Drag(rig, PinChains.Hips);
        var solved = drag.Move(rig.Pose, new Vector3(0, -0.25f, 0.05f), 0);
        var surface = HandContactScenarios.Surface((BallAt(solved[rig.At("j_asi_b_l")].Position), 1), (BallAt(solved[rig.At("j_asi_b_r")].Position), 1));
        SwungOut(rig, surface, solved, Guard(rig, surface, drag).Apply(solved), ("j_asi_b_l", "j_asi_d_l"), ("j_asi_b_r", "j_asi_d_r"));
        Assertions.Check(Vector3.Distance(solved[rig.At("j_asi_d_l")].Position, rig.Pose[rig.At("j_asi_d_l")].Position) < 1e-3f, "the feet are held");
    }

    static void ADraggedHandsElbowSwingsOut()
    {
        var rig = HandContactScenarios.Build();
        var drag = Drag(rig, PinChains.HandL);
        var solved = drag.Move(rig.Pose, new Vector3(-0.1f, 0.1f, 0.15f), 0);
        var surface = HandContactScenarios.Surface((BallAt(solved[rig.At("j_ude_b_l")].Position), 1));
        SwungOut(rig, surface, solved, Guard(rig, surface, drag).Apply(solved), ("j_ude_b_l", PinChains.HandL));
    }

    static void TheTwinsKneeSwingsOutToo()
    {
        var rig = HandContactScenarios.Build();
        var (drag, twin) = (Drag(rig, "j_asi_d_l"), Drag(rig, "j_asi_d_r"));
        var move = new Vector3(0, 0.3f, 0.1f);
        var solved = twin.MoveTo(drag.Move(rig.Pose, move, 0), rig.Pose[rig.At("j_asi_d_r")].Position + move, 0);
        var surface = HandContactScenarios.Surface((BallAt(solved[rig.At("j_asi_b_l")].Position), 1), (BallAt(solved[rig.At("j_asi_b_r")].Position), 1));
        SwungOut(rig, surface, solved, Guard(rig, surface, drag, twin).Apply(solved), ("j_asi_b_l", "j_asi_d_l"), ("j_asi_b_r", "j_asi_d_r"));
    }

    static void NothingNearLeavesTheDrag()
    {
        var rig = HandContactScenarios.Build();
        var drag = Drag(rig, "j_asi_d_l");
        var solved = drag.Move(rig.Pose, new Vector3(0, 0.3f, 0.1f), 0);
        var far = HandContactScenarios.Surface((HandContactScenarios.Sphere(new Vector3(0.1f, 0.6f, 2), 0.1f), 1));
        Assertions.Check(ReferenceEquals(Guard(rig, far, drag).Apply(solved), solved), "a leg that touches nobody is the plain drag's, to the bit");
    }

    /// <summary>A shell along the actor's own shin and thigh of <paramref name="side"/>, its skin on those bones.</summary>
    static BodySurface OwnLeg(Rig rig, string side)
    {
        var (hip, knee, foot) = (rig.Pose[rig.At("j_asi_a" + side)].Position, rig.Pose[rig.At("j_asi_b" + side)].Position, rig.Pose[rig.At("j_asi_d" + side)].Position);
        var parts = new[] { (HandContactScenarios.Capsule(hip, knee, 0.07f), 0), (HandContactScenarios.Capsule(knee, foot, 0.05f), 1) };
        var plain = HandContactScenarios.Surface(parts.Select(part => (part.Item1, 0)).ToArray());
        int[] bones = [.. parts.SelectMany(part => Enumerable.Repeat(part.Item2, part.Item1.Positions.Length))];
        Vector3[] positions = [.. parts.SelectMany(part => part.Item1.Positions)];
        int[] triangles = [.. parts[0].Item1.Triangles, .. parts[1].Item1.Triangles.Select(corner => corner + parts[0].Item1.Positions.Length)];
        Assertions.Require(plain.TriangleCount * 3 == triangles.Length, "the leg's shell is whole");
        return new BodySurface(positions, [.. parts.SelectMany(part => part.Item1.Normals)], triangles, new int[triangles.Length / 3], new bool[triangles.Length / 3],
            bones, ["j_asi_a" + side, "j_asi_b" + side], [200]);
    }

    static void TheDraggedLegIsNoObstacle()
    {
        var rig = HandContactScenarios.Build();
        var drag = Drag(rig, "j_asi_d_l");
        var solved = drag.Move(rig.Pose, new Vector3(0, 0.3f, 0.1f), 0);
        Assertions.Check(ReferenceEquals(Guard(rig, OwnLeg(rig, "_l"), drag).Apply(solved), solved), "a leg isn't kept out of its own skin");
    }

    static void TheOtherLegIsAnObstacle()
    {
        // The left foot crosses to where the right leg stands: the left knee goes through the right one without the box.
        var rig = HandContactScenarios.Build();
        var drag = Drag(rig, "j_asi_d_l");
        var leg = OwnLeg(rig, "_r");
        var solved = drag.Move(rig.Pose, new Vector3(-0.3f, 0.25f, 0), 0);
        var guard = Guard(rig, leg, drag);
        var kept = guard.Apply(solved);
        Assertions.Check(!ReferenceEquals(kept, solved) && MathF.Abs(guard.Swings.Single()) > 1, $"the other leg is kept out of ({guard.Swings.Single():F1} degrees)");
        Assertions.Check(Vector3.Distance(solved[rig.At("j_asi_d_l")].Position, kept[rig.At("j_asi_d_l")].Position) < 1e-4f, "the foot stays where the drag has it");
    }

    static void WhichEndsAreKeptOut()
    {
        var rig = HandContactScenarios.Build();
        string Ends(IkDrag drag, IkDrag? twin = null, Func<int, bool>? locked = null) =>
            string.Join(" ", LimbGuard.Ends(rig.Skeleton, drag, twin, locked).Select(end => rig.Skeleton.Bones[end].Name));
        void Are(string got, string expected, string what) => Assertions.Check(got == expected, $"{what}: '{expected}' ('{got}')");
        Are(Ends(Drag(rig, "j_asi_d_l")), "j_asi_d_l", "a foot's drag");
        Are(Ends(Drag(rig, PinChains.HandR)), PinChains.HandR, "a hand's plain drag");
        Are(Ends(Drag(rig, PinChains.HandR, new DragHolds { WholeArm = true })), "", "a whole arm keeps itself out");
        Are(Ends(Drag(rig, PinChains.Hips)), "j_asi_d_l j_asi_d_r", "a hip drag's feet, not its hands");
        var one = new DragHolds();
        one.Hold(false, "j_asi_d_l", false);
        Are(Ends(Drag(rig, PinChains.Hips, one)), "j_asi_d_r", "a hip drag's held foot only");
        Are(Ends(Drag(rig, PinChains.Head)), "", "a head's drag");
        Are(Ends(Drag(rig, "j_asi_b_l")), "", "a dragged knee is the end that stays");
        Are(Ends(Drag(rig, "j_asi_d_l"), Drag(rig, "j_asi_d_r")), "j_asi_d_l j_asi_d_r", "a mirrored foot's drag");
        Are(Ends(Drag(rig, PinChains.HandL), locked: bone => bone == rig.At("n_hte_l")), "", "a hand whose wrist helper is locked");
    }
}
