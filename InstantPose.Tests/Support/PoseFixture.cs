using System.Numerics;
using InstantPose.Posing;

namespace InstantPose.Tests.Support;

/// <summary>
/// A small synthetic partial with non-trivial base locals (turned, moved, scaled unevenly), the pose comparisons, and a
/// stand-in for the writer that fills a capture from the edit store the way <c>PoseWriter</c> would.
/// </summary>
internal static class PoseFixture
{
    public const int Root = 0, Hips = 1, Spine = 2, Arm = 3, Hand = 4, Leg = 5, Head = 6;

    public static readonly string[] Names = ["n_root", "j_kosi", "j_sebo_a", "j_ude_a_l", "j_te_l", "j_asi_a_l", "j_kao"];

    public static readonly short[] Parents = [-1, 0, 1, 2, 3, 1, 2];

    public static readonly PartialKey Key = new(201, SkeletonSlot.Body, 0);

    /// <summary>Base locals: every bone turned, moved and scaled differently on each axis.</summary>
    public static MotionTransform[] Locals(int seed = 7)
    {
        var random = new Random(seed);
        var locals = new MotionTransform[Names.Length];
        for (var b = 0; b < locals.Length; b++)
            locals[b] = new MotionTransform(RandomVector(random, 0.4f), RandomTurn(random, 1.4f), new Vector3(Between(random, 0.8f, 1.3f), Between(random, 0.8f, 1.3f), Between(random, 0.8f, 1.3f)));
        return locals;
    }

    /// <summary>The partial with <paramref name="reference"/> as its reference pose (by default the base locals).</summary>
    public static PartialSkeleton Partial(IReadOnlyList<MotionTransform>? reference = null, string[]? names = null) =>
        PartialSkeleton.Build(0, new PartialIdentity(1, 0x100, Names.Length), "body.sklb", names ?? Names, Parents, -1, -1, reference ?? Locals());

    /// <summary>Model space from local, parents first.</summary>
    public static MotionTransform[] Model(MotionTransform[] local)
    {
        var model = new MotionTransform[local.Length];
        for (var b = 0; b < local.Length; b++)
            model[b] = Parents[b] < 0 ? local[b] : MotionMath.Compose(model[Parents[b]], local[b]);
        return model;
    }

    public static Vector3 RandomVector(Random random, float size) =>
        new(Between(random, -size, size), Between(random, -size, size), Between(random, -size, size));

    public static Quaternion RandomTurn(Random random, float most)
    {
        var axis = Vector3.Normalize(RandomVector(random, 1) + new Vector3(0.01f, 0.02f, 0.03f));
        return Quaternion.CreateFromAxisAngle(axis, Between(random, -most, most));
    }

    public static float Between(Random random, float low, float high) => low + (float)random.NextDouble() * (high - low);

    public static bool Near(Vector3 a, Vector3 b, float tolerance = 1e-4f) => Vector3.Distance(a, b) < tolerance;

    // q and -q are the same turn.
    public static bool Near(Quaternion a, Quaternion b, float tolerance = 1e-6f) => MathF.Abs(MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))) - 1) < tolerance;

    public static bool Near(MotionTransform a, MotionTransform b) => Near(a.Position, b.Position) && Near(a.Rotation, b.Rotation) && Near(a.Scale, b.Scale);

    /// <summary>The index of the first bone where the poses differ, or -1 when they match.</summary>
    public static int FirstDifference(MotionTransform[] a, MotionTransform[] b, int skip = -1)
    {
        for (var i = 0; i < a.Length; i++)
            if (i != skip && !Near(a[i], b[i]))
                return i;
        return -1;
    }

    /// <summary>The partial's offsets in the store, by bone index, as the writer looks them up.</summary>
    public static BoneOffset[] Stored(EditStore store, PartialKey key, PartialSkeleton partial)
    {
        var offsets = new BoneOffset[partial.Bones.Length];
        Array.Fill(offsets, BoneOffset.Identity);
        foreach (var edit in store.Snapshot)
            if (edit.Key.PartialKey == key && partial.IndexOf(edit.Key.Bone) is var index and >= 0)
                offsets[index] = edit.Offset;
        return offsets;
    }

    /// <summary>One writer frame as the writer chooses: the partial is copied only while it has edits or is watched.</summary>
    public static PoseCapture? WriterFrame(PoseCaptures captures, EditStore store, PartialSkeleton partial, MotionTransform[] basePose)
    {
        if (captures.IsWatched(Key) || store.Snapshot.Any(edit => edit.Key.PartialKey == Key))
            return Frame(captures, store, partial, basePose);
        captures.Frame++;
        return null;
    }

    /// <summary>One writer frame: the base pose copied, the stored offsets played over it, the final pose copied.</summary>
    public static PoseCapture Frame(PoseCaptures captures, EditStore store, PartialSkeleton partial, MotionTransform[] basePose, PartialKey? key = null)
    {
        var partialKey = key ?? Key;
        captures.Frame++;
        var capture = captures.For(partialKey, partial);
        basePose.CopyTo(capture.Base, 0);
        OffsetConverter.Apply(partial, basePose, Stored(store, partialKey, partial)).CopyTo(capture.Final, 0);
        capture.Frame = captures.Frame;
        return capture;
    }
}
