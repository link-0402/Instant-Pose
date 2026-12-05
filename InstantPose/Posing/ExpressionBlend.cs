using System.Collections.Immutable;
using System.Numerics;

namespace InstantPose.Posing;

/// <summary>
/// The face expression sliders' maths (p9-map rows 47 and 89, user ruling 2: baked into bone edits), adapted from Ktisis's
/// <c>ExpressionController.ApplyBlend</c> and <c>ExpressionState</c> (GPL-3.0, rev 2c8015c6). An expression's delta at weight w goes from rest
/// toward its target: the move and scale on a line, the turn by <see cref="Quaternion.Slerp"/> from identity. Moving a slider from weight
/// <c>from</c> to <c>to</c> takes <c>delta(from)</c> off each of its bones and puts <c>delta(to)</c> on, on the face partial's model pose, bone by bone
/// in skeleton order: the move in the parent's frame as it stands then, the turn on the right of the bone's rotation, the scale on the bone
/// alone; the bones below follow the move and turn (Havok's propagate). Ktisis keeps each bone's last delta (<c>Blend</c>); here it is
/// <c>delta(from)</c>, the weight the actor's edits hold, so an undo that puts the weights back puts the last deltas back too. A gizmo edit
/// made on the same bones in between stays: the slider only takes off its own delta. Pure; the offline tests compile this file.
/// </summary>
internal static class ExpressionBlend
{
    /// <summary>The delta of <paramref name="target"/> at <paramref name="weight"/>, as Ktisis interpolates it.</summary>
    public static MotionTransform At(MotionTransform target, float weight) => new(
        Vector3.Lerp(Vector3.Zero, target.Position, weight),
        Quaternion.Slerp(Quaternion.Identity, target.Rotation, weight),
        Vector3.Lerp(Vector3.One, target.Scale, weight));

    /// <summary>
    /// <paramref name="pose"/> (the partial's model pose) with one expression's <paramref name="bones"/> moved from weight <paramref name="from"/>
    /// to <paramref name="to"/>. A bone the partial lacks or <paramref name="locked"/> holds is left alone. The same weights hand back
    /// <paramref name="pose"/> itself; otherwise a new array, every bone the expression doesn't reach copied as it was.
    /// </summary>
    public static MotionTransform[] Apply(PartialSkeleton partial, MotionTransform[] pose, ImmutableArray<ExpressionBone> bones, float from, float to,
        Func<int, bool>? locked = null)
    {
        if (from == to)
            return pose;
        var target = (MotionTransform[])pose.Clone();
        var order = new List<(int Index, MotionTransform Target)>(bones.Length);
        foreach (var bone in bones)
            if (partial.IndexOf(bone.Bone) is var index and >= 0 && locked?.Invoke(index) != true)
                order.Add((index, bone.Target));
        order.Sort((a, b) => a.Index.CompareTo(b.Index));
        foreach (var (b, delta) in order)
        {
            var last = At(delta, from);
            var next = At(delta, to);
            var parent = partial.Bones[b].ParentIndex;
            var frame = parent < 0 ? Quaternion.Identity : Quaternion.Normalize(target[parent].Rotation);
            var before = target[b];
            target[b] = before with
            {
                Position = before.Position + Vector3.Transform(next.Position - last.Position, frame),
                Rotation = Quaternion.Normalize(before.Rotation * Quaternion.Inverse(last.Rotation) * next.Rotation),
            };
            Carry(partial, target, b, before);
            target[b] = target[b] with { Scale = before.Scale / last.Scale * next.Scale };
        }
        return target;
    }

    /// <summary>
    /// <paramref name="pose"/> with every slider whose weight differs between <paramref name="from"/> and <paramref name="to"/> moved, in
    /// <see cref="ExpressionData.Ids"/>' order, each on what the ones before left (Ktisis's reset to 0 goes the same way). Blink takes the bones of
    /// the actor's face byte <paramref name="face"/> (<see cref="ExpressionEntry.For"/>).
    /// </summary>
    public static MotionTransform[] Target(PartialSkeleton partial, MotionTransform[] pose, ExpressionSet set, byte face, ReadOnlySpan<float> from,
        ReadOnlySpan<float> to, Func<int, bool>? locked = null)
    {
        var target = pose;
        for (var e = 0; e < set.Expressions.Length; e++)
            if (from[e] != to[e])
                target = Apply(partial, target, set.Expressions[e].For(face), from[e], to[e], locked);
        return target;
    }

    /// <summary>Every bone below <paramref name="bone"/> keeps its place and turn relative to it (not its scale), as Ktisis's <c>HavokPosing.Propagate</c> does.</summary>
    private static void Carry(PartialSkeleton partial, MotionTransform[] target, int bone, MotionTransform before)
    {
        var turn = Quaternion.Normalize(target[bone].Rotation * Quaternion.Inverse(Quaternion.Normalize(before.Rotation)));
        var below = new bool[target.Length];
        below[bone] = true;
        for (var c = bone + 1; c < target.Length; c++)
        {
            var parent = partial.Bones[c].ParentIndex;
            if (parent < 0 || !below[parent])
                continue;
            below[c] = true;
            target[c] = target[c] with
            {
                Position = target[bone].Position + Vector3.Transform(target[c].Position - before.Position, turn),
                Rotation = Quaternion.Normalize(turn * target[c].Rotation),
            };
        }
    }
}

/// <summary>
/// The sliders' rules around the blend: which partial they work on, when they are off and why, the gesture a slider drag sends through, and
/// which other changes set the weights to 0 in their own undo step (row 89). Pure; the offline tests compile this file.
/// </summary>
internal static class ExpressionSliders
{
    /// <summary>The Dawntrail face's bone: sliders work only on a face that has it (Ktisis's <c>HasDTFace</c>).</summary>
    public const string DawntrailFace = "j_f_face";

    /// <summary>The body partial holding the Dawntrail face (<c>j_f_face</c>), or null; the face partial, 1 on every human seen.</summary>
    public static int? FacePartial(Skeleton body)
    {
        for (var p = 1; p < body.Partials.Count; p++)
            if (body.Partial(p) is { } partial && partial.IndexOf(DawntrailFace) >= 0)
                return p;
        return null;
    }

    /// <summary>
    /// Why the sliders are off for an actor, or null: not a human, a race and sex the data has none for (children, for one), no Dawntrail face, a
    /// face partial without a reference pose or whose bones don't come after their parents.
    /// </summary>
    public static string? Refusal(bool human, ushort raceSexId, Skeleton body, IReadOnlyDictionary<ushort, ExpressionSet> data)
    {
        if (!human || raceSexId == 0)
            return "Expressions work on a human character only.";
        if (!data.ContainsKey(raceSexId))
            return $"There are no expressions for this race and sex (c{raceSexId:D4}).";
        if (FacePartial(body) is not { } face)
            return "Expressions need a Dawntrail face (one with j_f_face); this face is an older one.";
        return body.Partial(face) is { Description: not null } partial && OffsetConverter.Fits(partial) ? null : "The face's skeleton isn't read yet.";
    }

    /// <summary>Whether an import with <paramref name="plan"/> sets the weights to 0: it takes the face partial (a face import, or a full one the face guard let through).</summary>
    public static bool ImportZeroes(ImportPlan plan, Skeleton body) => FacePartial(body) is { } face && plan.Takes(face);

    /// <summary>Whether a reset to the reference pose on <paramref name="key"/> sets the weights to 0: it is on the body's face partial.</summary>
    public static bool ReferenceZeroes(PartialKey key, Skeleton body) => key.Slot == SkeletonSlot.Body && FacePartial(body) == key.Partial;

    /// <summary>
    /// One update of a slider drag: the active gesture on the face partial gets the pose with the sliders moved from <paramref name="from"/> (the
    /// weights when the drag began) to <paramref name="to"/>, and the actor's weights become <paramref name="to"/>. False, changing nothing, when no
    /// gesture is on <paramref name="key"/> or it refuses the update.
    /// </summary>
    public static bool Send(PoseGestures gestures, ExpressionStore store, PartialKey key, ExpressionSet set, byte face, float[] from, float[] to,
        Func<int, bool>? locked = null)
    {
        if (gestures.Active is not { } active || active.Key != key)
            return false;
        var partial = active.Partial;
        if (!gestures.Update(key, pose => ExpressionBlend.Target(partial, pose, set, face, from, to, locked)))
            return false;
        store.Restore(key.ObjectIndex, ExpressionWeights.Of(set.RaceSexId, face, to));
        return true;
    }
}
