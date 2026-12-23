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
/// nothing changes away from bodies, and which drags it applies to. Hips dragged sideways take the actor's own body with them, with the hands held
/// or not, and a joint that has to go to another side is shown on its way there (<see cref="LimbEase"/>). A limb that Customize+ or a body gaze
/// draws off its bones is kept out where it is drawn.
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
        Scenarios.Run(HipsSidewaysWithTheOwnBody);
        Scenarios.Run(TheBackGoesWithTheHipsHandsFree);
        Scenarios.Run(AKneeStaysAtTheEdgeOfItsRange);
        Scenarios.Run(OnlyASwingShownIsKept);
        Scenarios.Run(AGuardReadyInTheMiddleEasesIn);
        Scenarios.Run(AnElbowChangingSidesIsEased);
        Scenarios.Run(APlainDragIsNeverEased);
        Scenarios.Run(AKneeNeverStepsFar);
        Scenarios.Run(ALimbDrawnOffItsBonesSwingsOut);
    }

    static IkDrag Drag(Rig rig, string bone, DragHolds? holds = null, Func<int, bool>? locked = null) =>
        new(rig.Skeleton, rig.At(bone), [rig.At(bone)], [bone], holds ?? new DragHolds(), true, false, locked);

    static LimbGuard Guard(Rig rig, BodySurface surface, IkDrag drag, IkDrag? twin = null, MotionTransform[]? drawn = null) =>
        new(new ContactSurface(surface, Matrix4x4.Identity), rig.Skeleton, rig.Pose, drag, twin, LimbGuard.Ends(rig.Skeleton, drag, twin, null), 200,
            drawn: drawn != null ? LinkIk.Posing.DrawnPose.For(rig.Skeleton, rig.Pose, drawn) : null);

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

    /// <summary>
    /// <paramref name="pose"/> with <paramref name="bone"/> and all below it drawn elsewhere: scaled along the character's axes, shifted along the
    /// bone's and turned about it, as Customize+ hands a change on and as a body gaze turns the chest.
    /// </summary>
    static MotionTransform[] Drawn(Rig rig, MotionTransform[] pose, string bone, float scale, Vector3 shift, Vector3 axis, float degrees)
    {
        var (at, drawn) = (rig.At(bone), pose.ToArray());
        var from = Quaternion.Normalize(pose[at].Rotation);
        var rotation = Quaternion.Normalize(from * Quaternion.CreateFromAxisAngle(axis, degrees * MathF.PI / 180));
        var (by, place) = (Quaternion.Normalize(rotation * Quaternion.Inverse(from)), pose[at].Position + Vector3.Transform(shift, rotation));
        for (var b = at; b < pose.Length; b++)
            if (b == at || PinChains.IsBelow(rig.Skeleton, b, at))
                drawn[b] = new(place + (place - pose[at].Position) + Vector3.Transform(scale * (pose[b].Position - place), by), Quaternion.Normalize(by * pose[b].Rotation), pose[b].Scale * scale);
        return drawn;
    }

    static void ALimbDrawnOffItsBonesSwingsOut()
    {
        foreach (var (what, dragged, joint, move, from, scale, shift, degrees) in new[]
        {
            ("a thigh scaled by 1.3", "j_asi_d_l", "j_asi_b_l", new Vector3(0, 0.3f, 0.1f), "j_asi_a_l", 1.3f, default(Vector3), 0f),
            ("a thigh moved by 5 cm", "j_asi_d_l", "j_asi_b_l", new Vector3(0, 0.3f, 0.1f), "j_asi_a_l", 1, new Vector3(0, .03f, .04f), 0),
            ("an arm turned with the chest by 20 degrees", PinChains.HandL, "j_ude_b_l", new Vector3(-0.1f, 0.1f, 0.15f), "j_sebo_c", 1, default, 20),
        })
        {
            var rig = HandContactScenarios.Build();
            MotionTransform[] Shown(MotionTransform[] pose) => Drawn(rig, pose, from, scale, shift, Vector3.UnitY, degrees);
            var (drag, end, at) = (Drag(rig, dragged), rig.At(dragged), rig.At(joint));
            var solved = drag.Move(rig.Pose, move, 0);
            var ball = BallAt(Shown(solved)[at].Position);
            var surface = HandContactScenarios.Surface((ball, 1));
            float Deep(MotionTransform[] pose) => Inside(surface, Shown(pose)[at].Position);
            var (kept, built) = (Guard(rig, surface, drag, drawn: Shown(rig.Pose)).Apply(solved), Guard(rig, surface, drag).Apply(solved));
            Assertions.Check(Deep(solved) > .02f && Deep(kept) < -.01f,
                $"{what}: the joint as drawn comes out ({Deep(solved) * 100:F1} cm deep, then {Deep(kept) * 100:F1}; {Deep(built) * 100:F1} by the built bones)");
            Assertions.Check(Vector3.Distance(Shown(solved)[end].Position, Shown(kept)[end].Position) < 1e-4f && PoseFixture.Near(Shown(solved)[end].Rotation, Shown(kept)[end].Rotation, 1e-4f),
                $"{what}: the end stays where and as the drag has it drawn");
            // On its way there over a few frames too.
            var ease = new LimbEase(rig.Skeleton, rig.Pose, [end], LinkIk.Posing.DrawnPose.For(rig.Skeleton, rig.Pose, Shown(rig.Pose)));
            ease.Apply(solved, null);
            ease.Keep();
            var eased = ease.Apply(kept, 1 / 60f);
            Assertions.Check(!ReferenceEquals(eased, kept) && Vector3.Distance(eased[at].Position, solved[at].Position) < Vector3.Distance(kept[at].Position, solved[at].Position) &&
                Vector3.Distance(Shown(solved)[end].Position, Shown(eased)[end].Position) < 1e-4f && PoseFixture.Near(Shown(solved)[end].Rotation, Shown(eased)[end].Rotation, 1e-4f),
                $"{what}: a frame on its way out it does as well");
            Assertions.Check(Vector3.Distance(eased[at].Position, solved[at].Position) < .01f, $"{what}: and goes no further in it than one that isn't ({Vector3.Distance(eased[at].Position, solved[at].Position) * 1000:F1} mm)");
        }
        var plain = HandContactScenarios.Build();
        var foot = Drag(plain, "j_asi_d_l");
        var same = foot.Move(plain.Pose, new Vector3(0, 0.3f, 0.1f), 0);
        var near = HandContactScenarios.Surface((BallAt(same[plain.At("j_asi_b_l")].Position), 1));
        Assertions.Check(Guard(plain, near, foot).Apply(same).SequenceEqual(Guard(plain, near, foot, drawn: [.. plain.Pose]).Apply(same)), "a character drawn as it is built is kept out as before, to the bit");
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

    /// <summary>The actor's own body (object 200) of shells, each one's skin on its bone.</summary>
    static BodySurface Own(params (HandContactScenarios.Mesh Mesh, string Bone)[] parts)
    {
        var triangles = new List<int>();
        var before = 0;
        foreach (var (mesh, _) in parts)
        {
            triangles.AddRange(mesh.Triangles.Select(corner => corner + before));
            before += mesh.Positions.Length;
        }
        return new BodySurface([.. parts.SelectMany(part => part.Mesh.Positions)], [.. parts.SelectMany(part => part.Mesh.Normals)], [.. triangles],
            new int[triangles.Count / 3], new bool[triangles.Count / 3], [.. parts.SelectMany((part, p) => Enumerable.Repeat(p, part.Mesh.Positions.Length))],
            [.. parts.Select(part => part.Bone)], [200]);
    }

    /// <summary>A shell along the actor's own shin and thigh of <paramref name="side"/>, its skin on those bones.</summary>
    static (HandContactScenarios.Mesh Mesh, string Bone)[] Leg(Rig rig, MotionTransform[] pose, string side)
    {
        var (hip, knee, foot) = (pose[rig.At("j_asi_a" + side)].Position, pose[rig.At("j_asi_b" + side)].Position, pose[rig.At("j_asi_d" + side)].Position);
        return [(HandContactScenarios.Capsule(hip, knee, 0.07f), "j_asi_a" + side), (HandContactScenarios.Capsule(knee, foot, 0.05f), "j_asi_b" + side)];
    }

    static BodySurface OwnLeg(Rig rig, string side) => Own(Leg(rig, rig.Pose, side));

    /// <summary>The whole own body in <paramref name="pose"/>: the hips, the belly, the chest and both legs.</summary>
    static BodySurface OwnBody(Rig rig, MotionTransform[] pose)
    {
        Vector3 At(string bone) => pose[rig.At(bone)].Position;
        return Own([(HandContactScenarios.Capsule(At("j_kosi") - new Vector3(.05f, 0, 0), At("j_kosi") + new Vector3(.05f, 0, 0), .11f), "j_kosi"),
            (HandContactScenarios.Capsule(At("j_sebo_a"), At("j_sebo_b"), .15f), "j_sebo_a"), (HandContactScenarios.Capsule(At("j_sebo_b"), At("j_sebo_c"), .12f), "j_sebo_b"),
            .. Leg(rig, pose, "_l"), .. Leg(rig, pose, "_r")]);
    }

    /// <summary>The body with its feet up in front and the knees raised, as sat on the ground.</summary>
    static Rig KneesUp()
    {
        var rig = HandContactScenarios.Build();
        var pose = rig.Pose;
        foreach (var foot in new[] { "j_asi_d_l", "j_asi_d_r" })
            pose = Drag(rig, foot).MoveTo(pose, pose[rig.At(foot)].Position + new Vector3(0, .45f, .3f), 0);
        return rig with { Pose = pose };
    }

    static DragHolds HandsFree()
    {
        var holds = new DragHolds();
        holds.Hold(false, PinChains.HandL, false);
        holds.Hold(false, PinChains.HandR, false);
        return holds;
    }

    static readonly string[] Knees = ["j_asi_b_l", "j_asi_b_r"];

    static void HipsSidewaysWithTheOwnBody()
    {
        foreach (var (name, rig) in new[] { ("standing", HandContactScenarios.Build()), ("knees up", KneesUp()) })
            foreach (var (held, holds) in new[] { ("held", new DragHolds()), ("free", HandsFree()) })
                foreach (var side in new[] { 1, -1 })
                {
                    var drag = Drag(rig, PinChains.Hips, holds);
                    var guard = Guard(rig, OwnBody(rig, rig.Pose), drag);
                    var (worst, swing, foot) = (0f, 0f, 0f);
                    MotionTransform[] lastKept = rig.Pose, lastPlain = rig.Pose;
                    for (var i = 1; i <= 125; i++)
                    {
                        var plain = drag.Move(rig.Pose, new Vector3(side * .002f * i, 0, 0), 0);
                        var kept = guard.Apply(plain);
                        guard.Keep();
                        foreach (var knee in Knees.Select(rig.At))
                            worst = MathF.Max(worst, Vector3.Distance(kept[knee].Position, lastKept[knee].Position) - Vector3.Distance(plain[knee].Position, lastPlain[knee].Position));
                        foreach (var end in new[] { "j_asi_d_l", "j_asi_d_r" }.Select(rig.At))
                            foot = MathF.Max(foot, Vector3.Distance(kept[end].Position, plain[end].Position));
                        swing = MathF.Max(swing, guard.Swings.Max(MathF.Abs));
                        (lastKept, lastPlain) = (kept, plain);
                    }
                    var what = $"{name}, hands {held}, hips to the {(side > 0 ? "left" : "right")}";
                    Console.WriteLine($"  {what}: swung up to {swing:F1} degrees, a knee's step {worst * 1000:F1} mm past the plain drag's at most in 2 mm of hips");
                    Assertions.Check(swing < 1, $"{what}: the body comes along, so nothing is in the knees' way ({swing:F1} degrees)");
                    Assertions.Check(worst < .01f, $"{what}: no knee jumps ({worst * 1000:F1} mm past the plain drag's step)");
                    Assertions.Check(foot < 1e-4f, $"{what}: the feet stay where the drag has them");
                }
    }

    static void TheBackGoesWithTheHipsHandsFree()
    {
        // Something of the belly's beside the left knee: it goes along with hips dragged to the left, and the knee comes to where it was.
        var rig = KneesUp();
        var left = new Vector3(.2f, 0, 0);
        var there = Drag(rig, PinChains.Hips).Move(rig.Pose, left, 0)[rig.At("j_asi_b_l")].Position;
        var beside = Own((HandContactScenarios.Sphere(there + new Vector3(.05f, 0, 0), .06f), "j_sebo_a"));
        foreach (var (held, holds) in new[] { ("held", new DragHolds()), ("free", HandsFree()) })
        {
            var drag = Drag(rig, PinChains.Hips, holds);
            Assertions.Check(drag.Carries.Contains(rig.At("j_sebo_a")) && drag.Carries.Contains(rig.At(PinChains.Hips)), $"hands {held}: the hips take the back's base with them");
            var solved = drag.Move(rig.Pose, left, 0);
            Assertions.Require(Inside(beside, solved[rig.At("j_asi_b_l")].Position) > 0, $"hands {held}: the knee comes to where the belly was");
            var guard = Guard(rig, beside, drag);
            Assertions.Check(ReferenceEquals(guard.Apply(solved), solved), $"hands {held}: a knee isn't kept out of where the body was ({string.Join(", ", guard.Swings.Select(s => $"{s:F1}"))} degrees)");
        }
    }

    /// <summary>
    /// Hips dragged sideways with the knees up, two balls of a partner's by the left knee: there is more than one way out, and the best often lies right at
    /// the edge of the thigh's range, which slides along with the drag. The knee goes over once and never back and forth. The balls are six of the 33 pairs
    /// in 1,500 random ones where it did before the last swing was kept.
    /// </summary>
    static void AKneeStaysAtTheEdgeOfItsRange()
    {
        var rig = KneesUp();
        var knee = rig.At("j_asi_b_l");
        var drag = Drag(rig, PinChains.Hips);
        var middle = drag.Move(rig.Pose, new Vector3(.1f, 0, 0), 0)[knee].Position;
        var (swung, back, most, largest) = (0, 0, 0f, 0f);
        foreach (var (a, b) in new (Vector4 A, Vector4 B)[]
                 {
                     (new(-.105f, .085f, -.14f, .055f), new(.065f, .06f, -.06f, .1f)), (new(.085f, -.085f, -.015f, .07f), new(-.115f, .075f, -.07f, .05f)),
                     (new(-.09f, -.02f, -.145f, .04f), new(.08f, -.025f, -.145f, .08f)), (new(-.09f, .05f, -.125f, .045f), new(.04f, .1f, -.045f, .095f)),
                     (new(.025f, .04f, -.05f, .065f), new(-.06f, -.08f, -.06f, .085f)), (new(-.11f, .07f, -.075f, .085f), new(.095f, .01f, -.145f, .055f)),
                 })
        {
            // Each a ball's place from the knee in the middle of the drag, and its radius.
            var guard = Guard(rig, HandContactScenarios.Surface([.. new[] { a, b }.Select(ball => (HandContactScenarios.Sphere(middle + new Vector3(ball.X, ball.Y, ball.Z), ball.W), 1))]), drag);
            Vector3? last = null, before = null;
            for (var i = 1; i <= 200; i++)
            {
                var at = guard.Apply(drag.Move(rig.Pose, new Vector3(.001f * i, 0, 0), 0))[knee].Position;
                guard.Keep();
                var step = last is { } was ? Vector3.Distance(at, was) : 0;
                if (step > .005f && before is { } then && Vector3.Distance(at, then) < step / 3)
                    (back, most) = (back + 1, MathF.Max(most, step));
                swung += guard.Swings.Any(swing => MathF.Abs(swing) > 1) ? 1 : 0;
                largest = MathF.Max(largest, step);
                (before, last) = (last, at);
            }
        }
        Console.WriteLine($"  knees up, hips sideways past two balls, 6 drags of 200 mm: swung in {swung} frames, a knee there and back {back} times (up to {most * 1000:F0} mm), its largest step {largest * 1000:F0} mm");
        Assertions.Require(swung > 100, $"the knee is swung out ({swung})");
        Assertions.Check(back == 0, $"no knee goes there and back ({back} times, up to {most * 1000:F0} mm)");
    }

    /// <summary>A pose tried and not shown changes nothing for the next one; the one shown does.</summary>
    static void OnlyASwingShownIsKept()
    {
        var rig = KneesUp();
        var drag = Drag(rig, PinChains.Hips);
        var solves = Enumerable.Range(1, 200).Select(i => drag.Move(rig.Pose, new Vector3(.001f * i, 0, 0), 0)).ToArray();
        var middle = solves[99][rig.At("j_asi_b_l")].Position;
        var balls = HandContactScenarios.Surface((HandContactScenarios.Sphere(middle + new Vector3(-.105f, .085f, -.14f), .055f), 1),
            (HandContactScenarios.Sphere(middle + new Vector3(.065f, .06f, -.06f), .1f), 1));
        var (tried, plain) = (Guard(rig, balls, drag), Guard(rig, balls, drag));
        var (apart, alone) = (0, 0);
        for (var i = 0; i < solves.Length; i++)
        {
            // The far end of the drag tried before every pose, by one of the two.
            tried.Apply(solves[^1]);
            var shown = plain.Apply(solves[i]);
            apart += tried.Apply(solves[i]).SequenceEqual(shown) ? 0 : 1;
            alone += Guard(rig, balls, drag).Apply(solves[i]).SequenceEqual(shown) ? 0 : 1;
            tried.Keep();
            plain.Keep();
        }
        Assertions.Check(apart == 0, $"a swing that wasn't shown is forgotten ({apart} of 200 poses apart)");
        Assertions.Check(alone > 0, $"the one shown is gone on from ({alone} of 200 poses other than a guard's that saw none before)");
    }

    // ---- Eased ----

    const float Frame = 1 / 60f;

    /// <summary>The degrees a limb's middle joint turned about the line from its root to its end between two poses, the limb's own swing taken off.</summary>
    static float Turned(Rig rig, string end, MotionTransform[] from, MotionTransform[] to)
    {
        var limb = PinSolver.Limb(rig.Skeleton, end).Chain;
        (Vector3 Line, Vector3 Off) Read(MotionTransform[] pose)
        {
            var line = Vector3.Normalize(pose[limb.End].Position - pose[limb.Root].Position);
            var upper = pose[limb.Mid].Position - pose[limb.Root].Position;
            return (line, Vector3.Normalize(upper - Vector3.Dot(upper, line) * line));
        }
        var (a, b) = (Read(from), Read(to));
        return MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Transform(a.Off, PinSolver.Between(a.Line, b.Line)), b.Off), -1, 1)) * 180 / MathF.PI;
    }

    /// <summary>
    /// <paramref name="solves"/> shown a frame each, <paramref name="seconds"/> long, then the last one until nothing is behind: no joint goes further
    /// round than the end was moved and <see cref="LimbEase.Speed"/> takes it, the end is where the solve has it, and what is shown at last is the
    /// solve. How many frames it was behind.
    /// </summary>
    static int Shown(Rig rig, string end, IReadOnlyList<MotionTransform[]> solves, string what, float seconds = Frame)
    {
        var ease = new LimbEase(rig.Skeleton, rig.Pose, [rig.At(end)]);
        var limb = PinSolver.Limb(rig.Skeleton, end).Chain;
        var (last, shown, behind, turn, solvedTurn, off, over) = (rig.Pose, rig.Pose, 0, 0f, 0f, 0f, 0f);
        for (var i = 0; i < solves.Count || ease.Behind && i < solves.Count + 200; i++)
        {
            var solved = solves[Math.Min(i, solves.Count - 1)];
            var copy = solved.ToArray();
            shown = ease.Apply(solved, seconds);
            ease.Keep();
            Assertions.Require(solved.SequenceEqual(copy), $"{what}: the solve isn't written to");
            turn = MathF.Max(turn, Turned(rig, end, last, shown));
            var line = Vector3.Normalize(shown[limb.End].Position - shown[limb.Root].Position);
            over = MathF.Max(over, Turned(rig, end, last, shown) * MathF.PI / 180 * Vector3.Cross(shown[limb.Mid].Position - shown[limb.Root].Position, line).Length() -
                                   Vector3.Distance(last[limb.End].Position - last[limb.Root].Position, shown[limb.End].Position - shown[limb.Root].Position));
            if (i > 0)
                solvedTurn = MathF.Max(solvedTurn, Turned(rig, end, solves[Math.Min(i, solves.Count) - 1], solved));
            off = MathF.Max(off, Vector3.Distance(shown[rig.At(end)].Position, solved[rig.At(end)].Position) +
                                 1 - MathF.Abs(Quaternion.Dot(Quaternion.Normalize(shown[rig.At(end)].Rotation), Quaternion.Normalize(solved[rig.At(end)].Rotation))));
            behind += ease.Behind ? 1 : 0;
            last = shown;
        }
        Console.WriteLine($"  {what}: the solve turns {solvedTurn:F1} degrees in a frame, shown {turn:F1} at most over {behind} frames ({over * 1000:F1} mm past the end's own way), the end {off * 1000:F3} mm off");
        Assertions.Check(over <= LimbEase.Speed * MathF.Min(seconds, LimbEase.LongestFrame) + .0005f, $"{what}: shown without a jump ({over * 1000:F1} mm in a frame past the end's own way)");
        Assertions.Check(off < 1e-4f, $"{what}: the end is where the solve has it all the way");
        Assertions.Check(!ease.Behind && ReferenceEquals(shown, solves[^1]), $"{what}: it ends on the solve, to the bit");
        // A tool's step doesn't wait.
        var other = new LimbEase(rig.Skeleton, rig.Pose, [rig.At(end)]);
        Assertions.Check(ReferenceEquals(other.Apply(solves[^1], null), solves[^1]), $"{what}: without a frame's time it is the solve at once");
        return behind;
    }

    static void AGuardReadyInTheMiddleEasesIn()
    {
        var rig = HandContactScenarios.Build();
        var drag = Drag(rig, "j_asi_d_l");
        MotionTransform[] Solve(int i) => drag.Move(rig.Pose, new Vector3(0, 0.3f, 0.1f) * i / 40, 0);
        var guard = Guard(rig, HandContactScenarios.Surface((BallAt(Solve(40)[rig.At("j_asi_b_l")].Position), 1)), drag);
        // The bodies are ready only when the foot is there.
        var solves = Enumerable.Range(1, 40).Select(Solve).Append(guard.Apply(Solve(40))).ToArray();
        Assertions.Require(MathF.Abs(guard.Swings.Single()) > 10, $"the guard swings the knee ({guard.Swings.Single():F1} degrees)");
        var frames = Shown(rig, "j_asi_d_l", solves, "a guard ready in the middle of a drag");
        Assertions.Check(frames is > 5 and < 45, $"over a few frames ({frames})");
        // A frame that took a quarter of a second is no reason to jump.
        Shown(rig, "j_asi_d_l", solves, "a guard ready in a hitch", .25f);
    }

    static void AnElbowChangingSidesIsEased()
    {
        var rig = HandContactScenarios.Build();
        foreach (var holds in new[] { new DragHolds(), new DragHolds { WholeArm = true } })
        {
            var drag = Drag(rig, PinChains.HandL, holds);
            var aim = new Vector3(-.1f, .1f, .15f);
            var solves = Enumerable.Range(1, 20).Select(i => drag.Move(rig.Pose, aim * i / 20, 0)).Append(drag.Move(rig.Pose, aim, 31)).ToArray();
            var frames = Shown(rig, PinChains.HandL, solves, holds.WholeArm ? "a whole arm's elbow 31 degrees round" : "a limb's elbow 31 degrees round");
            Assertions.Check(frames is > 2 and < 12, $"over a few frames ({frames})");
        }
    }

    static void APlainDragIsNeverEased()
    {
        // 4 cm a frame, 2.4 m a second: nothing of it lags.
        var rig = HandContactScenarios.Build();
        foreach (var end in new[] { "j_asi_d_l", PinChains.HandL })
        {
            var (drag, ease, behind) = (Drag(rig, end), new LimbEase(rig.Skeleton, rig.Pose, [rig.At(end)]), 0);
            foreach (var way in new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ, Vector3.Normalize(new(-1, 1, 1)) })
                for (var i = 0; i <= 10; i++)
                {
                    var solved = drag.Move(rig.Pose, way * .04f * i, 0);
                    behind += ReferenceEquals(ease.Apply(solved, i == 0 ? null : Frame), solved) ? 0 : 1;
                    ease.Keep();
                }
            Assertions.Check(behind == 0, $"{end}: a fast plain drag is shown as solved ({behind} of 66 behind)");
        }
    }

    /// <summary>
    /// Hips dragged past two balls with the knees up, whose ways out jump from one side to the other: at any frame rate and size of step no knee is
    /// shown going more than 2 cm in a frame past what the plain drag does, nor after the release, which ends on the drag's own last pose. That one is
    /// no deeper than a move there in one step by more than the way to it is worth.
    /// </summary>
    static void AKneeNeverStepsFar()
    {
        var rig = KneesUp();
        var drag = Drag(rig, PinChains.Hips);
        var middle = drag.Move(rig.Pose, new Vector3(.1f, 0, 0), 0)[rig.At("j_asi_b_l")].Position;
        var balls = HandContactScenarios.Surface([.. new Vector4[] { new(-.09f, .05f, -.125f, .045f), new(.04f, .1f, -.045f, .095f) }
            .Select(ball => (HandContactScenarios.Sphere(middle + new Vector3(ball.X, ball.Y, ball.Z), ball.W), 1))]);
        var ends = LimbGuard.Ends(rig.Skeleton, drag, null, null);
        foreach (var (step, seconds) in new[] { (.001f, Frame), (.006f, Frame), (.006f, .05f) })
        {
            var (guard, ease) = (Guard(rig, balls, drag), new LimbEase(rig.Skeleton, rig.Pose, ends));
            var (solves, shows, settling, released, deeper) = (0f, 0f, 0, 0, 0f);
            float Step(MotionTransform[] from, MotionTransform[] to) => Knees.Max(knee => Vector3.Distance(from[rig.At(knee)].Position, to[rig.At(knee)].Position));
            MotionTransform[] plain = rig.Pose, target = rig.Pose, shown = rig.Pose;
            for (var i = 1; i * step <= .2f; i++)
            {
                var solved = drag.Move(rig.Pose, new Vector3(step * i, 0, 0), 0);
                var kept = guard.Apply(solved);
                guard.Keep();
                var next = ease.Apply(kept, seconds);
                ease.Keep();
                var without = Step(plain, solved);
                (solves, shows) = (MathF.Max(solves, Step(target, kept) - without), MathF.Max(shows, Step(shown, next) - without));
                (plain, target, shown) = (solved, kept, next);
                // Let go here, as the editor does: shown until it is there.
                if (i * step % .02f > step)
                    continue;
                deeper = MathF.Max(deeper, Knees.Max(knee => MathF.Max(0, Inside(balls, kept[rig.At(knee)].Position)) -
                                                             MathF.Max(0, Inside(balls, Guard(rig, balls, drag).Apply(solved, once: true)[rig.At(knee)].Position))));
                var last = shown;
                var settle = new LimbEase(rig.Skeleton, shown, ends);
                var frames = 0;
                do
                {
                    var then = settle.Apply(kept, seconds);
                    settle.Keep();
                    (shows, last) = (MathF.Max(shows, Step(last, then)), then);
                }
                while (settle.Behind && ++frames < 200);
                (settling, released) = (Math.Max(settling, frames), released + (ReferenceEquals(last, kept) ? 0 : 1));
            }
            var what = $"{step * 1000:F0} mm a frame of {seconds * 1000:F0} ms";
            Console.WriteLine($"  {what}: the guard's knee goes {solves * 1000:F0} mm in a frame past the plain drag's, shown {shows * 1000:F1}, {settling} frames after a release at most, {deeper * 1000:F1} mm deeper than one step");
            Assertions.Require(solves > .02f, $"{what}: the guard's knee jumps ({solves * 1000:F0} mm)");
            Assertions.Check(shows < .02f, $"{what}: shown it doesn't ({shows * 1000:F1} mm)");
            Assertions.Check(released == 0, $"{what}: a release ends on the drag's last pose ({released} don't)");
            Assertions.Check(deeper < .015f, $"{what}: which is about as clear as one step's ({deeper * 1000:F1} mm deeper at most)");
        }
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
