using System.Numerics;

namespace InstantPose.Posing;

/// <summary>
/// The Hair page's scalp as laid out: the head circle's radius, each shown bone's dot from the head's centre (screen space: x right, y down,
/// the front up), and the farthest dot's radius (the head's when that is farther).
/// </summary>
internal sealed record HairScalpLayout(float HeadRadius, IReadOnlyDictionary<Bone, Vector2> At, float Reach);

/// <summary>The head's left and front seen from above: unit vectors in model space's horizontal plane (x the model's X, y its Z).</summary>
internal readonly record struct HairFrame(Vector2 Left, Vector2 Front);

/// <summary>
/// The hair seen from above for the posing window's Hair page. Every chain of <see cref="HairChains.Build"/> is a spoke: a chain that starts
/// the hair starts on the head circle, a branch at the dot it forks from, and each next bone sits one step further out on the spoke's angle
/// (0 the front, up; positive clockwise, to the screen's right). Spokes keep at least the dots' separation apart: the head grows until they
/// fill at most <see cref="Fill"/> of it, and crowded angles are pushed apart, each crowd centred on where it wanted to be. Pure; the
/// offline tests compile this file.
/// </summary>
internal static class HairScalp
{
    /// <summary>The share of the head's circle the spokes' gaps may fill.</summary>
    public const float Fill = .8f;

    /// <summary>
    /// The head's frame from above, from model-space positions: the left from the right eye to the left, the front square to it on the
    /// nose's side (<paramref name="nose"/>, else the eyes' middle, against <paramref name="kao"/>), so the map turns with the head's yaw.
    /// Without eyes, with eyes one above the other (the head rolled on its side) or no telling the front, the body's frame: the left along X
    /// toward the left arm (<paramref name="armL"/>, +X without one), the front +Z.
    /// </summary>
    public static HairFrame Frame(Vector3? kao, Vector3? eyeL, Vector3? eyeR, Vector3? nose, Vector3? armL)
    {
        static Vector2 Flat(Vector3 point) => new(point.X, point.Z);
        if (kao is { } head && eyeL is { } l && eyeR is { } r)
        {
            var across = Flat(l - r);
            var face = Flat((nose ?? (l + r) / 2) - head);
            if (across.Length() > .1f * (l - r).Length() && across.Length() > 1e-6f && face.Length() > 1e-6f)
            {
                var left = Vector2.Normalize(across);
                var front = new Vector2(-left.Y, left.X);
                var toward = Vector2.Dot(front, Vector2.Normalize(face));
                if (MathF.Abs(toward) > .1f)
                    return new HairFrame(left, toward > 0 ? front : -front);
            }
        }
        return new HairFrame(new Vector2(armL is { X: < 0f } ? -1 : 1, 0), Vector2.UnitY);
    }

    /// <summary>Where <paramref name="offset"/> (from the head's centre, model space) lies around the head: 0 at the front, positive toward its right; straight above or below it, the back.</summary>
    public static float Angle(Vector3 offset, HairFrame frame)
    {
        var flat = new Vector2(offset.X, offset.Z);
        var across = -Vector2.Dot(flat, frame.Left);
        var forward = Vector2.Dot(flat, frame.Front);
        return across * across + forward * forward > 1e-8f ? MathF.Atan2(across, forward) : MathF.PI;
    }

    /// <summary>The head circle's radius for <paramref name="spokes"/> spokes whose dots stay <paramref name="minSep"/> apart.</summary>
    public static float HeadRadius(int spokes, float minSep, float minHeadRadius)
    {
        // N gaps of 2·asin(minSep / 2R) fill Fill of the circle when R = minSep / (2·sin(Fill·π / N)); one or two spokes need no more than half a turn each.
        var half = MathF.Min(Fill * MathF.PI / Math.Max(spokes, 1), MathF.PI / 2);
        return MathF.Max(minHeadRadius, minSep / (2 * MathF.Sin(half)));
    }

    /// <summary>How many steps beyond the head circle each shown bone sits: a chain that starts the hair from 0, a branch from one past its fork.</summary>
    public static Dictionary<Bone, int> Steps(IReadOnlyList<HairChain> chains)
    {
        var steps = new Dictionary<Bone, int>();
        foreach (var chain in chains)
        {
            // A branch whose fork isn't shown (left out of the page) starts on the circle as a chain that starts the hair does.
            var first = chain.From != null && steps.TryGetValue(chain.From, out var fork) ? fork + 1 : 0;
            for (var i = 0; i < chain.Bones.Count; i++)
                steps[chain.Bones[i]] = first + i;
        }
        return steps;
    }

    /// <summary>
    /// Lays out <paramref name="chains"/> (in build order) with one angle each (radians, null when unknown: then all spread evenly in order
    /// from the front), dots <paramref name="minSep"/> apart and <paramref name="step"/> apart along a spoke.
    /// </summary>
    public static HairScalpLayout Place(IReadOnlyList<HairChain> chains, IReadOnlyList<float?> angles, float minSep, float step, float minHeadRadius)
    {
        var count = chains.Count;
        var head = HeadRadius(count, minSep, minHeadRadius);
        var final = new float[count];
        if (angles.Any(angle => angle == null))
            for (var i = 0; i < count; i++)
                final[i] = i * 2 * MathF.PI / count;
        else
            final = Spread([.. angles.Select(angle => angle!.Value)], 2 * MathF.Asin(MathF.Min(1, minSep / (2 * head))));

        var steps = Steps(chains);
        var at = new Dictionary<Bone, Vector2>();
        var reach = head;
        for (var c = 0; c < count; c++)
        {
            var direction = new Vector2(MathF.Sin(final[c]), -MathF.Cos(final[c]));
            foreach (var bone in chains[c].Bones)
            {
                var radius = head + steps[bone] * step;
                at[bone] = direction * radius;
                reach = MathF.Max(reach, radius);
            }
        }
        return new HairScalpLayout(head, at, reach);
    }

    /// <summary>
    /// The angles moved apart until every two neighbours are at least <paramref name="gap"/> apart, as little as can be: the circle is cut at
    /// its widest empty stretch, the angles in order along it are pooled with their crowded neighbours (each pool <paramref name="gap"/> apart
    /// and centred where its angles wanted to be), and when that leaves the cut too narrow they are spread evenly instead.
    /// </summary>
    private static float[] Spread(float[] wanted, float gap)
    {
        var count = wanted.Length;
        var final = new float[count];
        if (count < 2)
        {
            Array.Copy(wanted, final, count);
            return final;
        }
        var turn = 2 * MathF.PI;
        var norm = wanted.Select(angle => angle - turn * MathF.Floor((angle + MathF.PI) / turn)).ToArray();
        // Ties keep build order, so a layout never depends on the sort.
        var order = Enumerable.Range(0, count).OrderBy(i => norm[i]).ThenBy(i => i).ToArray();
        var start = 0;
        var widest = -1f;
        for (var k = 0; k < count; k++)
        {
            var next = k + 1 < count ? norm[order[k + 1]] : norm[order[0]] + turn;
            if (next - norm[order[k]] > widest)
            {
                widest = next - norm[order[k]];
                start = (k + 1) % count;
            }
        }
        var line = new float[count];
        for (var k = 0; k < count; k++)
        {
            var index = (start + k) % count;
            line[k] = norm[order[index]] + (index < start ? turn : 0);
        }
        // Pool adjacent violators on line[k] - k·gap: non-decreasing pools of their means, then k·gap added back.
        var sums = new List<double>();
        var sizes = new List<int>();
        for (var k = 0; k < count; k++)
        {
            sums.Add(line[k] - k * gap);
            sizes.Add(1);
            while (sums.Count > 1 && sums[^2] / sizes[^2] > sums[^1] / sizes[^1])
            {
                sums[^2] += sums[^1];
                sizes[^2] += sizes[^1];
                sums.RemoveAt(sums.Count - 1);
                sizes.RemoveAt(sizes.Count - 1);
            }
        }
        var placed = new float[count];
        var at = 0;
        for (var pool = 0; pool < sums.Count; pool++)
            for (var i = 0; i < sizes[pool]; i++, at++)
                placed[at] = (float)(sums[pool] / sizes[pool]) + at * gap;
        if (placed[0] + turn - placed[^1] < gap)
        {
            var mean = line.Average();
            for (var k = 0; k < count; k++)
                placed[k] = mean + (k - (count - 1) / 2f) * turn / count;
        }
        for (var k = 0; k < count; k++)
            final[order[(start + k) % count]] = placed[k];
        return final;
    }
}
