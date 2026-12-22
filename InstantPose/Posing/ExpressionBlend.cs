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
/// <c>delta(from)</c>, with <c>from</c> the weight that bone holds in the actor's edits (<see cref="ExpressionWeights.At"/>), so an undo that puts
/// the weights back puts the last deltas back too. A gizmo edit made on the same bones in between stays: the slider only takes off its own
/// delta. Pure; the offline tests compile this file.
/// </summary>
internal static class ExpressionBlend
{
    /// <summary>The delta of <paramref name="target"/> at <paramref name="weight"/>, as Ktisis interpolates it.</summary>
    public static MotionTransform At(MotionTransform target, float weight) => new(
        Vector3.Lerp(Vector3.Zero, target.Position, weight),
        Quaternion.Slerp(Quaternion.Identity, target.Rotation, weight),
        Vector3.Lerp(Vector3.One, target.Scale, weight));

    /// <summary>
    /// <paramref name="pose"/> (the partial's model pose) with one expression's <paramref name="bones"/> moved each from the weight it holds
    /// (<paramref name="from"/>, by bone name) to <paramref name="to"/>. A bone the partial lacks, <paramref name="locked"/> holds or already at
    /// <paramref name="to"/> is left alone. When every bone is, <paramref name="pose"/> itself comes back; otherwise a new array, every bone the
    /// expression doesn't reach copied as it was.
    /// </summary>
    public static MotionTransform[] Apply(PartialSkeleton partial, MotionTransform[] pose, ImmutableArray<ExpressionBone> bones, Func<string, float> from,
        float to, Func<int, bool>? locked = null)
    {
        var order = new List<(int Index, MotionTransform Target, float From)>(bones.Length);
        foreach (var bone in bones)
            if (from(bone.Bone) is var weight && weight != to && partial.IndexOf(bone.Bone) is var index and >= 0 && locked?.Invoke(index) != true)
                order.Add((index, bone.Target, weight));
        if (order.Count == 0)
            return pose;
        var target = (MotionTransform[])pose.Clone();
        order.Sort((a, b) => a.Index.CompareTo(b.Index));
        foreach (var (b, delta, weight) in order)
        {
            var last = At(delta, weight);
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
    /// <paramref name="pose"/> with every slider <paramref name="to"/> gives a weight moved to it, each bone from the weight it holds
    /// (<paramref name="from"/>, by slider index and bone name), in <see cref="ExpressionData.Ids"/>' order, each on what the ones before left
    /// (Ktisis's reset to 0 goes the same way). Blink takes the bones of the actor's face byte <paramref name="face"/> (<see cref="ExpressionEntry.For"/>).
    /// </summary>
    public static MotionTransform[] Target(PartialSkeleton partial, MotionTransform[] pose, ExpressionSet set, byte face, Func<int, string, float> from,
        IReadOnlyList<float?> to, Func<int, bool>? locked = null)
    {
        var target = pose;
        for (var e = 0; e < set.Expressions.Length; e++)
            if (to[e] is { } weight)
            {
                var slider = e;
                target = Apply(partial, target, set.Expressions[e].For(face), bone => from(slider, bone), weight, locked);
            }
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
/// which face bones other changes replace, whose weights go to 0 in their own undo step (row 89). Pure; the offline tests compile this file.
/// </summary>
internal static class ExpressionSliders
{
    /// <summary>The Dawntrail face's bone: sliders work only on a face that has it (Ktisis's <c>HasDTFace</c>).</summary>
    public const string DawntrailFace = "j_f_face";

    /// <summary>
    /// The body partial holding the Dawntrail face (<c>j_f_face</c>, or the alternate Hrothgar rig's, <see cref="NamedFaces.Alternate"/>), or
    /// null; the face partial, 1 on every human seen.
    /// </summary>
    public static int? FacePartial(Skeleton body)
    {
        for (var p = 1; p < body.Partials.Count; p++)
            if (body.Partial(p) is { } partial && (partial.IndexOf(DawntrailFace) >= 0 || NamedFaces.Alternate(partial)))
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
            return "Expressions only work on human actors.";
        if (!data.ContainsKey(raceSexId))
            return "There are no expressions for this race and sex.";
        if (FacePartial(body) is not { } face)
            return "Expressions need a Dawntrail face; this actor has an older face.";
        if (body.Partial(face)!.IndexOf(DawntrailFace) < 0)
            return "The sliders don't support this face.";
        return body.Partial(face) is { Description: not null } partial && OffsetConverter.Fits(partial) ? null : "The face isn't loaded yet.";
    }

    /// <summary>
    /// The face partial's bones an import with <paramref name="plan"/> writes, whose weights go to 0 (row 89): when it takes the face (a face
    /// import, or a full one the face guard let through) and some component, each bone of the file it chooses (by its categories, the selection
    /// when one is asked for, the ears). Empty when it writes none. <see cref="ImportTarget"/> takes the sliders' share off them first.
    /// </summary>
    public static IReadOnlySet<string> ImportWrites(ImportPlan plan, Skeleton body)
    {
        var written = new HashSet<string>(StringComparer.Ordinal);
        if (FacePartial(body) is not { } face || !plan.Takes(face) || body.Partial(face) is not { Description: not null } partial ||
            !(plan.Options.Rotation || plan.Positions || plan.Options.Scale))
            return written;
        // A .livepose leaves the bones it only sets untaken components of as they are.
        if (plan.Source.Live != null)
            return LivePoses.Written(plan, partial).ToHashSet(StringComparer.Ordinal);
        foreach (var bone in partial.Bones)
            if (plan.File.Bones.ContainsKey(bone.Name) && plan.Chooses(bone))
                written.Add(bone.Name);
        return written;
    }

    /// <summary>
    /// An import's target (<see cref="ImportChoice.Target(ImportPlan, SkeletonSlot, PartialSkeleton, MotionTransform[])"/>) for a partial whose
    /// <paramref name="pose"/> holds the sliders at <paramref name="weights"/>: their share comes off the bones the import writes
    /// (<paramref name="written"/>, <see cref="ImportWrites"/>, face bones alone) first, as those bones' weights go to 0, so a component the
    /// import doesn't take, the positions the file doesn't move included, keeps nothing no slider could take off. <paramref name="weights"/> are
    /// those <paramref name="pose"/> was made with: a group's from its start (<see cref="GestureGroup.WeightsStart"/>), as each send builds on
    /// the pose it began on. <paramref name="set"/>: the actor's race and sex's data, null when there is none.
    /// </summary>
    public static MotionTransform[] ImportTarget(ImportPlan plan, SkeletonSlot slot, PartialSkeleton partial, MotionTransform[] pose, ExpressionSet? set, byte face,
        ExpressionWeights? weights, IReadOnlySet<string> written) =>
        ImportChoice.Target(plan, slot, partial, slot == SkeletonSlot.Body && written.Count > 0
            ? TakeOff(partial, pose, set, face, weights, b => written.Contains(partial.Bones[b].Name))
            : pose);

    /// <summary>
    /// <see cref="ImportTarget"/> for a .livepose (<see cref="LivePoses.Target"/>): its adjustments keep the components they don't set as the
    /// partial's edits (<paramref name="current"/>, on <paramref name="basePose"/>) have them, so with the sliders' share off the edits are those
    /// that make the pose left.
    /// </summary>
    public static MotionTransform[] LiveTarget(ImportPlan plan, PartialSkeleton partial, ReadOnlySpan<MotionTransform> basePose, BoneOffset[] current, MotionTransform[] pose,
        ExpressionSet? set, byte face, ExpressionWeights? weights, IReadOnlySet<string> written)
    {
        var bare = written.Count > 0 ? TakeOff(partial, pose, set, face, weights, b => written.Contains(partial.Bones[b].Name)) : pose;
        return LivePoses.Target(plan, partial, basePose, ReferenceEquals(bare, pose) ? current : OffsetConverter.ToOffsets(partial, basePose, bare), bare);
    }

    /// <summary>Whether a reset to the reference pose on <paramref name="key"/> replaces face bones (its bones' weights go to 0): it is on the body's face partial.</summary>
    public static bool ReferenceZeroes(PartialKey key, Skeleton body) => key.Slot == SkeletonSlot.Body && FacePartial(body) == key.Partial;

    /// <summary>
    /// <paramref name="pose"/> (the face partial's) with the weights <paramref name="weights"/> give each bone <paramref name="bones"/> picks taken
    /// off, those bones alone: what a reset to the reference pose and an import do first, so the parts they keep, the scale for one, hold no
    /// expression.
    /// No slider's for weights made on another face than <paramref name="set"/>'s and <paramref name="face"/>, or without a set. The named
    /// expression worn comes off after them, whatever face it was put on (<see cref="WornFaces.TakeOff"/>).
    /// </summary>
    public static MotionTransform[] TakeOff(PartialSkeleton partial, MotionTransform[] pose, ExpressionSet? set, byte face, ExpressionWeights? weights,
        Func<int, bool> bones)
    {
        if (set != null && weights != null && weights.RaceSexId == set.RaceSexId && weights.Face == face)
            pose = ExpressionBlend.Target(partial, pose, set, face, weights.At, Zero, b => !bones(b));
        return weights?.Worn is { } worn ? WornFaces.TakeOff(partial, pose, worn, bones) : pose;
    }

    // Every slider to 0.
    private static readonly float?[] Zero = [.. ExpressionData.Ids.Select(_ => (float?)0)];

    /// <summary>
    /// One update of a slider drag: the active gesture on the face partial gets the pose with each slider <paramref name="to"/> gives a weight
    /// moved to it, every bone from the weight it held when the drag began (the gesture's <see cref="PoseGesture.WeightsStart"/>; 0 for weights made
    /// on another face), and the actor's weights become those (<see cref="ExpressionWeights.Moved"/>): a locked bone keeps the weight it held. The
    /// named expression worn stays.
    /// False, changing nothing, when no gesture is on <paramref name="key"/> or it refuses the update.
    /// </summary>
    public static bool Send(PoseGestures gestures, ExpressionStore store, PartialKey key, ExpressionSet set, byte face, IReadOnlyList<float?> to,
        Func<int, bool>? locked = null)
    {
        if (gestures.Active is not { } active || active.Key != key)
            return false;
        var partial = active.Partial;
        var from = active.WeightsStart is { } start && start.RaceSexId == set.RaceSexId && start.Face == face ? start : null;
        if (!gestures.Update(key, pose => ExpressionBlend.Target(partial, pose, set, face, (e, bone) => from?.At(e, bone) ?? 0, to, locked)))
            return false;
        store.Restore(key.ObjectIndex, ExpressionWeights.With(
            ExpressionWeights.Moved(set, face, from, to, bone => partial.IndexOf(bone) is var index and >= 0 && locked?.Invoke(index) != true),
            active.WeightsStart?.Worn, set.RaceSexId, face));
        return true;
    }
}
