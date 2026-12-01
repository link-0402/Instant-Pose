using System.Numerics;

namespace InstantPose.Posing;

/// <summary>
/// Turns a target pose into a partial's whole set of bone offsets, and offsets back into a pose, in model space
/// (p1-map section 1: edits are total, not merged). <see cref="ToOffsets"/> follows the writer parent by parent: when a
/// bone's turn comes, its parent's final place and turn carry the bone's base local transform, and its scale is still
/// its base scale (the writer scales a bone alone); the bone then gets the move, turn and scale that put it on the
/// target. <see cref="Apply"/> plays offsets the way <c>PoseWriter</c> writes them through Havok, so the tests
/// can check one against the other. Both use <see cref="BoneOffset"/>'s apply methods, as the writer does. Bones must
/// come after their parents, as in every Havok skeleton (<see cref="Fits"/>). No game access: the offline tests
/// compile this file.
/// </summary>
internal static class OffsetConverter
{
    /// <summary>
    /// A turn whose sine squared (x² + y² + z² of the quaternion) is below this is float noise, about 0.016 degrees:
    /// Instant Edit's threshold (<c>PoseEdits.KeyTurns</c>).
    /// </summary>
    public const float TurnNoise = 2e-8f;

    /// <summary>A move or scale change within this on every axis is float noise.</summary>
    public const float Noise = 1e-6f;

    /// <summary>Whether every bone of <paramref name="partial"/> comes after its parent.</summary>
    public static bool Fits(PartialSkeleton partial)
    {
        foreach (var bone in partial.Bones)
            if (bone.ParentIndex >= bone.Index)
                return false;
        return true;
    }

    /// <summary>
    /// The offset for each bone (identity where none is needed) that puts the partial in <paramref name="target"/>
    /// when written on top of <paramref name="basePose"/>. A bone the edit store can't key (no name, or a name an earlier
    /// bone has) gets none, and its children are solved from where it then stays. A bone with a value in
    /// <paramref name="kept"/> takes that offset as it is, unconverted, and its children are solved from where it puts it. A bone
    /// that only follows its parent (<see cref="Follows"/>) gets none either.
    /// </summary>
    public static BoneOffset[] ToOffsets(PartialSkeleton partial, ReadOnlySpan<MotionTransform> basePose, ReadOnlySpan<MotionTransform> target,
        BoneOffset?[]? kept = null)
    {
        var bones = partial.Bones;
        Check(partial, basePose.Length, target.Length);
        if (kept != null && kept.Length != bones.Length)
            throw new ArgumentException("The kept offsets don't match the partial's bones.");
        var offsets = new BoneOffset[bones.Length];
        var placed = new MotionTransform[bones.Length];
        var follows = new bool[bones.Length];
        for (var b = 0; b < bones.Length; b++)
        {
            var parent = bones[b].ParentIndex;
            var start = Start(parent, basePose, placed, b);
            follows[b] = kept?[b] == null && Follows(parent, basePose, target, placed, follows, start, b);
            var offset = kept?[b] is { } keep ? keep : Keyable(partial, b) && !follows[b] ? Offset(start, target[b]) : BoneOffset.Identity;
            offsets[b] = offset;
            placed[b] = Place(start, offset);
        }
        return offsets;
    }

    /// <summary>
    /// Whether bone <paramref name="b"/> only follows its parent: the parent landed on its target or follows too, and the
    /// bone's target local transform is its base one, all within noise. It then needs no offset. Measured in model space, a
    /// parent turn below <see cref="TurnNoise"/> (snapped, so the parent stays put) carried out along a long bone would give
    /// it a move of a few micrometres, an offset that changes nothing visible.
    /// </summary>
    private static bool Follows(int parent, ReadOnlySpan<MotionTransform> basePose, ReadOnlySpan<MotionTransform> target, MotionTransform[] placed,
        bool[] follows, MotionTransform start, int b)
    {
        if (parent < 0 || !follows[parent] && !Offset(placed[parent], target[parent]).IsIdentity)
            return false;
        var local = Offset(MotionMath.Relative(basePose[parent], basePose[b]), MotionMath.Relative(target[parent], target[b]));
        // The writer scales a bone alone, so the scale is the bone's own in model space.
        return local.Position == Vector3.Zero && local.Rotation == Quaternion.Identity && Snap(target[b].Scale - start.Scale) == Vector3.Zero;
    }

    /// <summary>
    /// <paramref name="basePose"/> with <paramref name="offsets"/> written, worked out parent by parent as
    /// <see cref="ToOffsets"/> sees it (the same result as <see cref="Apply"/>, by another route): the pose a gesture in
    /// <see cref="GestureMode.Current"/> builds on, so the bones it keeps land on it bit for bit.
    /// </summary>
    public static MotionTransform[] Placed(PartialSkeleton partial, ReadOnlySpan<MotionTransform> basePose, ReadOnlySpan<BoneOffset> offsets)
    {
        var bones = partial.Bones;
        Check(partial, basePose.Length, offsets.Length);
        var placed = new MotionTransform[bones.Length];
        for (var b = 0; b < bones.Length; b++)
            placed[b] = Place(Start(bones[b].ParentIndex, basePose, placed, b), offsets[b]);
        return placed;
    }

    /// <summary>
    /// <paramref name="basePose"/> with <paramref name="offsets"/> written as <c>PoseWriter</c> writes them: bone
    /// by bone in index order, the move and then the turn carried to every bone below (Havok's propagate keeps their
    /// local transforms), then the scale on the bone alone (the bones below keep their model transforms).
    /// </summary>
    public static MotionTransform[] Apply(PartialSkeleton partial, ReadOnlySpan<MotionTransform> basePose, ReadOnlySpan<BoneOffset> offsets)
    {
        var bones = partial.Bones;
        Check(partial, basePose.Length, offsets.Length);
        var model = basePose.ToArray();
        var below = new bool[bones.Length];
        for (var b = 0; b < bones.Length; b++)
        {
            var offset = offsets[b];
            if (offset.Position != Vector3.Zero)
            {
                var before = model[b];
                model[b] = before with { Position = offset.ApplyPosition(before.Position) };
                Carry(bones, model, below, b, before);
            }
            if (offset.Rotation != Quaternion.Identity)
            {
                var before = model[b];
                model[b] = before with { Rotation = offset.ApplyRotation(before.Rotation) };
                Carry(bones, model, below, b, before);
            }
            if (offset.Scale != Vector3.Zero)
                model[b] = model[b] with { Scale = offset.ApplyScale(model[b].Scale) };
        }
        return model;
    }

    /// <summary>Whether the edit store can key bone <paramref name="index"/>: it has a name and is the first bone with it, as the writer looks bones up.</summary>
    public static bool Keyable(PartialSkeleton partial, int index)
    {
        var name = partial.Bones[index].Name;
        return !string.IsNullOrEmpty(name) && partial.IndexOf(name) == index;
    }

    /// <summary>
    /// Where the writer has bone <paramref name="b"/> when its turn comes: its parent's final place and turn carry its base
    /// local transform. The parent's scale is still its base scale while it carries its children, so the base local fits
    /// either way, and the bone's own scale is its base scale (the writer scales a bone alone).
    /// </summary>
    private static MotionTransform Start(int parent, ReadOnlySpan<MotionTransform> basePose, MotionTransform[] placed, int b) =>
        parent < 0 ? basePose[b]
            : MotionMath.Compose(placed[parent], MotionMath.Relative(basePose[parent], basePose[b])) with { Scale = basePose[b].Scale };

    /// <summary>The offset taking <paramref name="from"/> to <paramref name="to"/>, float noise left out so the writer skips untouched parts.</summary>
    private static BoneOffset Offset(MotionTransform from, MotionTransform to)
    {
        var turn = Quaternion.Normalize(Quaternion.Inverse(Quaternion.Normalize(from.Rotation)) * Quaternion.Normalize(to.Rotation));
        if (new Vector3(turn.X, turn.Y, turn.Z).LengthSquared() < TurnNoise)
            turn = Quaternion.Identity;
        return new BoneOffset(Snap(to.Position - from.Position), turn, Snap(to.Scale - from.Scale));
    }

    /// <summary>Where the writer leaves a bone that starts at <paramref name="start"/>; a zero part is skipped, as the writer skips it.</summary>
    private static MotionTransform Place(MotionTransform start, BoneOffset offset) => new(
        offset.Position != Vector3.Zero ? offset.ApplyPosition(start.Position) : start.Position,
        offset.Rotation != Quaternion.Identity ? offset.ApplyRotation(start.Rotation) : start.Rotation,
        offset.Scale != Vector3.Zero ? offset.ApplyScale(start.Scale) : start.Scale);

    private static Vector3 Snap(Vector3 value) =>
        MathF.Abs(value.X) <= Noise && MathF.Abs(value.Y) <= Noise && MathF.Abs(value.Z) <= Noise ? Vector3.Zero : value;

    /// <summary>Havok's propagate: every bone below <paramref name="bone"/> keeps its transform relative to it.</summary>
    private static void Carry(Bone[] bones, MotionTransform[] model, bool[] below, int bone, MotionTransform before)
    {
        Array.Clear(below);
        below[bone] = true;
        for (var b = bone + 1; b < bones.Length; b++)
        {
            var parent = bones[b].ParentIndex;
            if (parent < 0 || !below[parent])
                continue;
            below[b] = true;
            model[b] = MotionMath.Compose(model[bone], MotionMath.Relative(before, model[b]));
        }
    }

    private static void Check(PartialSkeleton partial, int first, int second)
    {
        if (first != partial.Bones.Length || second != partial.Bones.Length)
            throw new ArgumentException("The pose doesn't match the partial's bones.");
        if (!Fits(partial))
            throw new ArgumentException("A bone of the partial comes before its parent.");
    }
}
