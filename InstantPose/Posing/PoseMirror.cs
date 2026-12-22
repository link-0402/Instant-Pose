using System.Collections.Immutable;
using System.Numerics;

namespace InstantPose.Posing;

/// <summary>What an edit to a bone does to its twin on the other side: Brio's <c>PoseMirrorMode</c> (None, Copy, Mirror).</summary>
internal enum MirrorMode : byte
{
    /// <summary>The twin is left alone.</summary>
    None,
    /// <summary>The twin takes the same change: the same turn in its own frame and the same move in model space.</summary>
    Copy,
    /// <summary>The twin takes the change mirrored across the body's middle (Instant Edit's <c>MirrorOffset</c>, not Brio's inverted delta).</summary>
    Mirror,
}

/// <summary>
/// The bones' mirror modes for this GPose session, by bone key, as Brio keeps one on each bone (<c>Game/Posing/PoseInfo.cs</c>,
/// <c>BonePoseInfo.MirrorMode</c>). Pure; the offline tests compile it.
/// </summary>
internal sealed class MirrorModes
{
    private readonly Dictionary<BoneKey, MirrorMode> modes = [];

    public MirrorMode Get(BoneKey key) => modes.GetValueOrDefault(key);

    public void Set(BoneKey key, MirrorMode mode)
    {
        if (mode == MirrorMode.None)
            modes.Remove(key);
        else
            modes[key] = mode;
    }

    /// <summary>The mode after <paramref name="mode"/>, as Brio's button cycles them: None, Copy, Mirror, None.</summary>
    public static MirrorMode Next(MirrorMode mode) => (MirrorMode)(((int)mode + 1) % 3);

    /// <summary>The actor's bones with a mode, sorted by partial and name.</summary>
    public (BoneKey Key, MirrorMode Mode)[] Actor(int objectIndex) =>
        [.. modes.Where(pair => pair.Key.ObjectIndex == objectIndex).OrderBy(pair => pair.Key.Partial).ThenBy(pair => pair.Key.Bone, StringComparer.Ordinal)
            .Select(pair => (pair.Key, pair.Value))];

    /// <summary>Forgets an actor that went: the next one at its index starts with no mirror modes.</summary>
    public void ForgetActor(int objectIndex)
    {
        foreach (var key in modes.Keys.Where(key => key.ObjectIndex == objectIndex).ToArray())
            modes.Remove(key);
    }

    public void Clear() => modes.Clear();
}

/// <summary>
/// Mirrored target poses: the whole pose flipped left for right (row 45), and an edit made to a bone's twin too (row 62). Each
/// builds a target pose for the gesture to convert, as every edit does. The maths is Instant Edit's: <see cref="MotionMirror"/>, and
/// <c>MirrorOffset</c> and <c>Body</c> from <c>Ui/Pose/PoseEdits.cs</c>. No game access: the offline tests compile this file.
/// </summary>
internal static class PoseMirror
{
    /// <summary>A change of a bone's local place within this on every axis is float noise (a bone that only follows its parent comes back a little off).</summary>
    private const float MoveNoise = 1e-5f;

    /// <summary>
    /// The categories of Brio's <c>BoneCategories.json</c> whose bones the game's physics drives: hair, ears and clothes (skirts, coats).
    /// The whole-pose mirror leaves them, and every <c>_phys</c> bone, out: an edit would pin them and stop their simulation.
    /// </summary>
    public static readonly ImmutableArray<string> PhysicsCategories = ["hair", "ears", "clothing"];

    /// <summary>The clothing entries the animation moves, not the physics: elbow, knee and shoulder armour nodes. The mirror flips them with the limbs.</summary>
    public static readonly ImmutableArray<string> AnimatedGear = ["n_hijisoubi_", "n_hizasoubi_", "n_kataarmor_"];

    /// <summary>
    /// Whether a bone is one the game's physics drives, by <see cref="PhysicsCategories"/>'s name prefixes in <paramref name="categories"/>
    /// (less <see cref="AnimatedGear"/>) or <c>_phy</c> in its name (<c>_phys</c>, and IVCS's <c>iv_funyachin_phy_a</c>). A prefix also counts after an underscore inside the name, as modded
    /// skeletons prefix the game's bones (<c>nf_skrt_j_sk_b_a_l</c> is a <c>j_sk_</c> skirt bone).
    /// </summary>
    public static Func<string, bool> PhysicsDriven(IEnumerable<BoneCategory> categories)
    {
        string[] prefixes = [.. categories.Where(category => !category.IsGroup && PhysicsCategories.Contains(category.Id)).SelectMany(category => category.Entries)
            .Where(entry => !AnimatedGear.Contains(entry))];
        return name => name.Contains("_phy", StringComparison.Ordinal) ||
                       prefixes.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal) || name.Contains("_" + prefix, StringComparison.Ordinal));
    }

    /// <summary>The index of the bone's twin in the partial ("_l" and "_r"), or -1 for a bone in the middle or a twin the partial lacks.</summary>
    public static int TwinIndex(PartialSkeleton partial, int bone) =>
        MotionMirror.Twin(partial.Bones[bone].Name) is { } twin ? partial.IndexOf(twin) : -1;

    /// <summary>
    /// <paramref name="pose"/> flipped left for right: each bone takes its twin's turn and place from rest, mirrored across the
    /// character's middle, and a bone in the middle its own, mirrored. The middle is the skeleton's at rest, carried by the partial's
    /// root as <paramref name="pose"/> has it, so a turned or moved root mirrors about its own middle and a body turned from it turns
    /// the other way. Each bone keeps its twin's scale. A bone <paramref name="locked"/> holds keeps its local transform. Flipping the
    /// flip gives the pose back. Null when the partial has no reference pose.
    /// </summary>
    public static MotionTransform[]? Flipped(PartialSkeleton partial, MotionTransform[] pose, Func<int, bool>? locked = null)
    {
        if (partial.Description is not { } skeleton || pose.Length == 0)
            return null;
        var rest = skeleton.RestModel();
        // From the pose's root to the root at rest, and back.
        var frame = Quaternion.Normalize(Quaternion.Normalize(rest[0].Rotation) * Quaternion.Inverse(Quaternion.Normalize(pose[0].Rotation)));
        var unframe = Quaternion.Inverse(frame);
        var target = new MotionTransform[pose.Length];
        for (var b = 0; b < pose.Length; b++)
        {
            var parent = partial.Bones[b].ParentIndex;
            if (parent >= 0 && locked?.Invoke(b) == true)
            {
                target[b] = MotionMath.Compose(target[parent], MotionMath.Relative(pose[parent], pose[b])) with { Scale = pose[b].Scale };
                continue;
            }
            var from = TwinIndex(partial, b) is var twin and >= 0 ? twin : b;
            var position = rest[0].Position + Vector3.Transform(pose[from].Position - pose[0].Position, frame);
            var rotation = Quaternion.Normalize(frame * Quaternion.Normalize(pose[from].Rotation));
            // The twin's change from rest, mirrored, made to this bone's rest.
            var turn = MotionMirror.Rotation(Quaternion.Normalize(rotation * Quaternion.Inverse(Quaternion.Normalize(rest[from].Rotation))));
            var mirroredPosition = rest[b].Position + MotionMirror.Position(position - rest[from].Position);
            var mirroredRotation = Quaternion.Normalize(turn * Quaternion.Normalize(rest[b].Rotation));
            target[b] = new MotionTransform(pose[0].Position + Vector3.Transform(mirroredPosition - rest[0].Position, unframe),
                Quaternion.Normalize(unframe * mirroredRotation), pose[from].Scale);
        }
        return target;
    }

    /// <summary>
    /// <paramref name="target"/> (built from <paramref name="pose"/>) with each bone's own change made to its twin as
    /// <paramref name="mode"/> gives the bone's mode: every bone whose local transform the target changed (the bones an edit or an
    /// IK solve turned or moved, not those that only follow them) and whose twin is in the partial, unchanged, and not
    /// <paramref name="locked"/>. Copy gives the twin the same turn in its own frame and the same move in model space; Mirror gives it
    /// the turn and move mirrored across the middle of the body as the bone above both twins turns it in <paramref name="pose"/>
    /// (Instant Edit's <c>MirrorOffset</c>; needs the reference pose, else the twin is left alone). The scale factor goes over as
    /// it is. The bones below a twin follow it; every other bone keeps its target exactly.
    /// </summary>
    public static MotionTransform[] Twinned(PartialSkeleton partial, MotionTransform[] pose, MotionTransform[] target, Func<int, MirrorMode> mode,
        Func<int, bool>? locked = null)
    {
        var bones = partial.Bones;
        var count = pose.Length;
        var changed = new bool[count];
        for (var b = 0; b < count; b++)
            changed[b] = LocallyChanged(bones[b].ParentIndex, pose, target, b);
        var locals = new MotionTransform?[count];
        var factors = new Vector3[count];
        MotionTransform[]? rest = null;
        var any = false;
        for (var b = 0; b < count; b++)
        {
            var how = changed[b] ? mode(b) : MirrorMode.None;
            if (how == MirrorMode.None)
                continue;
            var twin = TwinIndex(partial, b);
            if (twin < 0 || changed[twin] || locals[twin] != null || locked?.Invoke(twin) == true)
                continue;
            var parent = bones[b].ParentIndex;
            var twinParent = bones[twin].ParentIndex;
            var before = Local(pose, parent, b);
            var after = Local(target, parent, b);
            // The bone's own change: a turn on the right of its rotation, a move in model space and a scale factor.
            var turn = Quaternion.Normalize(Quaternion.Inverse(Quaternion.Normalize(before.Rotation)) * Quaternion.Normalize(after.Rotation));
            var move = Vector3.Transform(after.Position - before.Position, parent < 0 ? Quaternion.Identity : Quaternion.Normalize(pose[parent].Rotation));
            var factor = Divide(target[b].Scale, pose[b].Scale);
            if (how == MirrorMode.Mirror)
            {
                if (partial.Description is not { } skeleton)
                    continue;
                rest ??= skeleton.RestModel();
                var offset = MirrorOffset(new MotionTransform(move, turn, factor), pose[b].Rotation, pose[twin].Rotation, Body(skeleton, pose, rest, b, twin));
                (turn, move) = (offset.Rotation, offset.Position);
            }
            var own = Local(target, twinParent, twin);
            var twinParentTurn = twinParent < 0 ? Quaternion.Identity : Quaternion.Normalize(pose[twinParent].Rotation);
            locals[twin] = new MotionTransform(own.Position + Vector3.Transform(move, Quaternion.Inverse(twinParentTurn)),
                Quaternion.Normalize(Quaternion.Normalize(own.Rotation) * turn), own.Scale);
            factors[twin] = factor;
            any = true;
        }
        if (!any)
            return target;

        // The twins and the bones below them, parents first; the writer scales a bone alone, so each keeps its own model scale.
        var result = (MotionTransform[])target.Clone();
        var moved = new bool[count];
        for (var b = 0; b < count; b++)
        {
            var parent = bones[b].ParentIndex;
            if (locals[b] is { } local)
            {
                result[b] = (parent < 0 ? local : MotionMath.Compose(result[parent], local)) with { Scale = target[b].Scale * factors[b] };
                moved[b] = true;
            }
            else if (parent >= 0 && moved[parent])
            {
                result[b] = MotionMath.Compose(result[parent], MotionMath.Relative(target[parent], target[b])) with { Scale = target[b].Scale };
                moved[b] = true;
            }
        }
        return result;
    }

    /// <summary>
    /// Instant Edit's <c>PoseEdits.MirrorOffset</c>: an offset for the twin of a bone, the bone's turn as the character makes it (the
    /// bone's rotation before it is <paramref name="bone"/>), mirrored across the middle of the body (turned <paramref name="body"/>
    /// from rest), then in the twin's own axes (<paramref name="twin"/>). The move is in character space and mirrors the same way; the
    /// scale factor stays.
    /// </summary>
    public static MotionTransform MirrorOffset(MotionTransform value, Quaternion bone, Quaternion twin, Quaternion body)
    {
        bone = Quaternion.Normalize(bone);
        twin = Quaternion.Normalize(twin);
        var turn = bone * Quaternion.Normalize(value.Rotation) * Quaternion.Inverse(bone);
        var rotation = Quaternion.Inverse(twin) * MotionMirror.Rotation(turn, body) * twin;
        return new(MotionMirror.Position(value.Position, body), Quaternion.Normalize(rotation), value.Scale);
    }

    /// <summary>
    /// Where a mirror mode's twin aims when the primary bone's IK move <paramref name="move"/> (model space) gives it its own solve: its
    /// place in <paramref name="pose"/> plus the move, the same for Copy, mirrored across the body's middle as the bone above both turns it
    /// for Mirror (Instant Edit's <c>MirrorOffset</c>).
    /// </summary>
    public static Vector3 TwinAim(SkeletonDescription skeleton, MotionTransform[] pose, int primary, int twin, Vector3 move, MirrorMode mode) =>
        pose[twin].Position + (mode == MirrorMode.Mirror ? MotionMirror.Position(move, Body(skeleton, pose, skeleton.RestModel(), primary, twin)) : move);

    /// <summary>The twin's Bend: a mirror turns the other way about the mirrored line, so Mirror flips it; Copy keeps it.</summary>
    public static float TwinBend(float bend, MirrorMode mode) => mode == MirrorMode.Mirror ? -bend : bend;

    /// <summary>
    /// Whether the twin's IK solve can run after the primary's: only when neither bone nor any bone the two solves may change
    /// (<see cref="IkDrag.Touches"/>) is shared. Shared bones (both shoulders' strand down the back, both legs' hips) would be bent
    /// twice, the twin's undoing the primary's; the twin then takes the primary's change bone by bone (<see cref="Twinned"/>).
    /// </summary>
    public static bool TwinSolvesApart(int primary, IEnumerable<int> primaryTouches, int twin, IEnumerable<int> twinTouches)
    {
        var mine = primaryTouches.Append(primary).ToHashSet();
        return !twinTouches.Append(twin).Any(mine.Contains);
    }

    /// <summary>
    /// Whether the twin's IK move (built limb only, <see cref="IkDrag"/>'s <c>limbOnly</c>) answers the primary's: the same solve, or the limb's
    /// reach after a whole-arm reach, the twin's hand reaching its own aim from where the primary's lean left its shoulder.
    /// </summary>
    public static bool TwinMoves(IkMove primary, IkMove twin) => primary == twin || primary == IkMove.ArmReach && twin == IkMove.Reach;

    /// <summary>Instant Edit's <c>PoseEdits.Body</c>:how the bone above both sides is turned from rest in <paramref name="model"/>; the body's middle turns with it.</summary>
    public static Quaternion Body(SkeletonDescription skeleton, MotionTransform[] model, MotionTransform[] rest, int bone, int twin) =>
        MotionMirror.CommonAncestor(skeleton, bone, twin) is var middle and >= 0
            ? Quaternion.Normalize(model[middle].Rotation * Quaternion.Inverse(Quaternion.Normalize(rest[middle].Rotation)))
            : Quaternion.Identity;

    /// <summary>Whether the target changed the bone's own transform: its local turn or place under its parent, or its scale, beyond float noise.</summary>
    internal static bool LocallyChanged(int parent, MotionTransform[] pose, MotionTransform[] target, int b)
    {
        if (target[b] == pose[b])
            return false;
        var before = Local(pose, parent, b);
        var after = Local(target, parent, b);
        var turn = Quaternion.Inverse(Quaternion.Normalize(before.Rotation)) * Quaternion.Normalize(after.Rotation);
        var moved = after.Position - before.Position;
        var scaled = Divide(target[b].Scale, pose[b].Scale) - Vector3.One;
        return new Vector3(turn.X, turn.Y, turn.Z).LengthSquared() >= OffsetConverter.TurnNoise ||
               MathF.Abs(moved.X) > MoveNoise || MathF.Abs(moved.Y) > MoveNoise || MathF.Abs(moved.Z) > MoveNoise ||
               MathF.Abs(scaled.X) > PoseChange.ScaleNoise || MathF.Abs(scaled.Y) > PoseChange.ScaleNoise || MathF.Abs(scaled.Z) > PoseChange.ScaleNoise;
    }

    private static MotionTransform Local(MotionTransform[] model, int parent, int b) => parent < 0 ? model[b] : MotionMath.Relative(model[parent], model[b]);

    private static Vector3 Divide(Vector3 value, Vector3 by) => new(
        MathF.Abs(by.X) < 1e-6f ? 1 : value.X / by.X,
        MathF.Abs(by.Y) < 1e-6f ? 1 : value.Y / by.Y,
        MathF.Abs(by.Z) < 1e-6f ? 1 : value.Z / by.Z);
}
