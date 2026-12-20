using System.Numerics;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// Whole-arm reach on a real game rig (<see cref="RigFixture"/>): the fixture reads back as the game posed it, and the right hand's drags from
/// the frozen GPose idle, in 2.95 cm steps (an in-game drag's) and 0.5 mm steps about the hand-overs, turn the clavicle and the back smoothly:
/// no step far past its neighbours', and the clavicle never running ahead and giving its turn back as the back joins (the in-game snap, two
/// 15° steps forward, which the IK tests' synthetic body didn't show).
/// </summary>
internal static class RigArmScenarios
{
    public static void Run()
    {
        Scenarios.Run(FixtureRoundTrips);
        Scenarios.Run(DragsInGameSteps);
        Scenarios.Run(FineAboutTheHandovers);
        Scenarios.Run(ReachableAimLeavesTheBack);
    }

    // The clavicle and the back, held to the rules; the arm's own joints, printed.
    static readonly string[] Held = ["j_sebo_a", "j_sebo_b", "j_sebo_c", "j_sako_r"];
    static readonly string[] Joints = [.. Held, "j_ude_a_r", "j_ude_b_r"];
    // The joints the 2.95 cm drags hold to the step rule: the back, the clavicle and the elbow. (The elbow once stopped dead where the limb
    // reached its soft reach and spent its last 15-20° where the back ran out of budget; ArmReachSolver.Lead keeps it straightening.)
    static readonly int[] Checked = [0, 1, 2, 3, 5];
    const int Elbow = 5;

    /// <summary>How far a bone's local turn moved between two poses (model space), in degrees.</summary>
    static float Turned(SkeletonDescription skeleton, MotionTransform[] from, MotionTransform[] to, int bone)
    {
        var (a, b) = (MotionMath.LocalSpace(skeleton, from)[bone].Rotation, MotionMath.LocalSpace(skeleton, to)[bone].Rotation);
        var dot = MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b)));
        return 2 * MathF.Acos(Math.Clamp(dot, 0f, 1f)) * 180 / MathF.PI;
    }

    static void FixtureRoundTrips()
    {
        var rig = RigFixture.Miqote;
        Assertions.Check(rig.Skeleton.Bones.Length == 172 && rig.Start.Length == 172 && rig.Idle.All(frame => frame.Length == 172) && rig.Idle.Length >= 170,
            $"the rig has 172 bones, a start and {rig.Idle.Length} idle frames at {rig.Hz} Hz");
        var model = MotionMath.ModelSpace(rig.Skeleton, rig.Idle[0]);
        var worst = Enumerable.Range(0, model.Length).Max(b => Vector3.Distance(model[b].Position, rig.FirstModel[b]));
        Assertions.Check(worst < 1e-4f, $"frame 0's locals give the game's model space ({worst * 1000:F3} mm at worst)");
        Assertions.Check(ArmReachSolver.Chain(rig.Skeleton, "j_te_r") is { Body: not null } && ArmReachSolver.Chain(rig.Skeleton, "j_te_l") != null,
            "both hands have a whole-arm chain and a body");
    }

    /// <summary>One drag of the right hand from the frozen idle along <paramref name="direction"/>, <paramref name="from"/> then <paramref name="count"/> steps on.</summary>
    sealed record Drag(string Name, float[][] Steps, float[][] Totals, string[] Stages, float[] Misses);

    static Drag Run(string name, Vector3 direction, float step, int count, float from = 0)
    {
        var rig = RigFixture.Miqote;
        var skeleton = rig.Skeleton;
        var pose = MotionMath.ModelSpace(skeleton, rig.Start);
        var hand = rig.At("j_te_r");
        var ik = new IkDrag(skeleton, hand, [hand], ["j_te_r"], new DragHolds { WholeArm = true, ArmHoldsHead = true }, true, false);
        var poses = new List<MotionTransform[]>();
        var (stages, misses) = (new List<string>(), new List<float>());
        for (var i = 0; i <= count; i++)
        {
            poses.Add(ik.Move(pose, direction * (from + step * i), 0));
            stages.Add(ik.Last!.Solver[11..]);
            misses.Add(ik.Last.Miss);
        }
        var steps = Joints.Select(joint => Enumerable.Range(1, count).Select(i => Turned(skeleton, poses[i - 1], poses[i], rig.At(joint))).ToArray()).ToArray();
        var totals = Joints.Select(joint => poses.Select(p => Turned(skeleton, pose, p, rig.At(joint))).ToArray()).ToArray();
        return new Drag(name, steps, totals, [.. stages], [.. misses]);
    }

    static void Print(Drag drag)
    {
        Console.WriteLine($"  rig {drag.Name}: stages {string.Join(" ", drag.Stages)}; worst miss {drag.Misses.Max() * 1000:F2} mm");
        for (var j = 0; j < Joints.Length; j++)
            Console.WriteLine($"    {Joints[j],-10} {string.Join(" ", drag.Steps[j].Select(s => s.ToString("F2")))}");
        for (var j = 0; j < Held.Length; j++)
            Console.WriteLine($"    {Joints[j],-10} from the start {string.Join(" ", drag.Totals[j].Select(s => s.ToString("F1")))}");
    }

    /// <summary>The steps of <paramref name="steps"/> past 2.5 times the mean of their neighbours' turns and half a degree (1-based).</summary>
    static int[] Spikes(float[] steps) => Enumerable.Range(0, steps.Length).Where(i =>
    {
        var (before, after) = (i > 0 ? steps[i - 1] : 0, i + 1 < steps.Length ? steps[i + 1] : 0);
        var neighbours = i > 0 && i + 1 < steps.Length ? (before + after) / 2 : MathF.Max(before, after);
        return steps[i] > 2.5f * neighbours + 0.5f;
    }).Select(i => i + 1).ToArray();

    /// <summary>The most a joint's turn from the start fell back below the most it had reached along the drag, in degrees.</summary>
    static float GaveBack(float[] totals)
    {
        var (most, back) = (0f, 0f);
        foreach (var total in totals)
            (most, back) = (MathF.Max(most, total), MathF.Max(back, most - total));
        return back;
    }

    /// <summary>
    /// Forward, sideways (outward) and up, 16 steps of 2.95 cm, as dragged in game: forward and sideways from the hand's own place, up from 20 cm
    /// above it so the hand-over falls mid-drag. The clavicle, the back and the elbow turn on smoothly (no step past 2.5 times its neighbours'
    /// mean and half a degree; a step that ends at the joint's budget aside, as up, where the back runs out of budget within four steps), and the
    /// clavicle never gives back more than a degree of its turn. The upper arm is printed.
    /// </summary>
    static void DragsInGameSteps()
    {
        foreach (var (name, direction, from) in new[] { ("forward", Vector3.UnitZ, 0f), ("sideways", -Vector3.UnitX, 0f), ("up", Vector3.UnitY, .2f) })
        {
            var drag = Run(name + " 16 x 2.95 cm" + (from > 0 ? $" from {from * 100:F0} cm" : ""), direction, .0295f, 16, from);
            Print(drag);
            foreach (var j in Checked)
            {
                // A step that ends at the joint's budget is the budget stopping it, not a snap: within a tenth of it, where the budget's squash
                // bites (up, j_sebo_c steps to 11.3° of its 12 and stops; where the steps fall on the drag decides whether that is 94% or 100%).
                var spikes = Spikes(drag.Steps[j]).Where(s => drag.Totals[j][s] < .9f * ArmReachSolver.Budget(Joints[j])).ToArray();
                Assertions.Check(spikes.Length == 0, $"rig {name}: {Joints[j]} turns smoothly step by step, steps that end at its budget aside (at most {drag.Steps[j].Max():F2}°" +
                                                     (spikes.Length > 0 ? $"; spikes at {string.Join(", ", spikes)}" : "") + ")");
            }
            Assertions.Check(GaveBack(drag.Totals[3]) < 1, $"rig {name}: the clavicle never gives its turn back as the back joins ({GaveBack(drag.Totals[3]):F2}°)");
        }
    }

    /// <summary>
    /// Forward and sideways in 0.5 mm steps from 9 to 19 cm, over the hand-overs from the limb to the clavicle to the back: the clavicle, the
    /// back and the elbow turn under a degree a step, the clavicle and the elbow give back under 1.5° of their turn, and the hand stays within
    /// 1 mm of its aim.
    /// </summary>
    static void FineAboutTheHandovers()
    {
        foreach (var (name, direction) in new[] { ("forward", Vector3.UnitZ), ("sideways", -Vector3.UnitX) })
        {
            var drag = Run(name + " 0.5 mm from 9 cm", direction, .0005f, 200, .09f);
            Console.WriteLine($"  rig {drag.Name}: stages {string.Join(", ", drag.Stages.Distinct())}; j_sako_r from the start every 5 mm " +
                              string.Join(" ", drag.Totals[3].Where((_, i) => i % 10 == 0).Select(s => s.ToString("F1"))));
            var worst = Enumerable.Range(0, Held.Length).Select(j => (Held[j], drag.Steps[j].Max())).MaxBy(w => w.Item2);
            Assertions.Check(worst.Item2 < 1, $"rig {name} in 0.5 mm steps: the clavicle and the back turn under 1° a step ({worst.Item1} {worst.Item2:F2}°)");
            Assertions.Check(GaveBack(drag.Totals[3]) < 1.5f, $"rig {name} in 0.5 mm steps: the clavicle gives back {GaveBack(drag.Totals[3]):F2}° of its turn at most");
            Assertions.Check(drag.Steps[Elbow].Max() < 1 && GaveBack(drag.Totals[Elbow]) < 1.5f,
                $"rig {name} in 0.5 mm steps: the elbow turns under 1° a step ({drag.Steps[Elbow].Max():F2}°) and gives back {GaveBack(drag.Totals[Elbow]):F2}° at most");
            Assertions.Check(drag.Misses.Max() <= .001f, $"rig {name} in 0.5 mm steps: the hand stays on its aim (worst miss {drag.Misses.Max() * 1000:F2} mm)");
            // In 0.05 mm steps from 9 to 13 cm, where the limb starts leading and the back joins: no joint jitters.
            var finer = Run(name + " 0.05 mm from 9 cm", direction, .00005f, 800, .09f);
            var jitter = Enumerable.Range(0, Joints.Length).Select(j => (Joints[j], finer.Steps[j].Max())).MaxBy(w => w.Item2);
            Assertions.Check(jitter.Item2 < .5f && finer.Misses.Max() <= .001f,
                $"rig {name} in 0.05 mm steps: every joint turns under 0.5° a step ({jitter.Item1} {jitter.Item2:F2}°), worst miss {finer.Misses.Max() * 1000:F2} mm");
        }
    }

    /// <summary>A reachable aim, 4 steps of 1 cm forward: the limb's, the clavicle and the back at noise (under 0.5° a step).</summary>
    static void ReachableAimLeavesTheBack()
    {
        var drag = Run("forward 4 x 1 cm", Vector3.UnitZ, .01f, 4);
        Print(drag);
        var worst = Enumerable.Range(0, Held.Length).Max(j => drag.Steps[j].Max());
        Assertions.Check(worst < .5f && drag.Misses.Max() <= ArmReachSolver.Reached, $"rig forward 1 cm steps within reach: the clavicle and the back at noise ({worst:F2}° a step at most, stages {string.Join(" ", drag.Stages)})");
    }
}
