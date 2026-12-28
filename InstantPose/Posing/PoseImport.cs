using System.Collections.Immutable;
using System.Numerics;

namespace InstantPose.Posing;

/// <summary>
/// A pose file on one partial: each bone's local transform, the bones the pose moves away from where the body it was made
/// on puts them, and whether that body had other proportions, so that its positions would reshape this one.
/// </summary>
/// <param name="BodyMismatch">The result for the main joints alone, null when the file supplies too few pairs to tell.</param>
/// <param name="Stretched">The starting pose already has the wrong spacing on most of those same joints.</param>
/// <param name="Missing">Bones of the pose the partial lacks, left out.</param>
internal sealed record PoseImport(ImmutableDictionary<string, MotionTransform> Local, ImmutableHashSet<string> Moved, bool OtherProportions,
    bool? BodyMismatch, bool Stretched, int Missing);

/// <summary>
/// Makes poses from posing tools into poses on a partial's skeleton. Rotations carry over by bone name. A bone counts as moved
/// when its offset from its parent is away from the body's own; when most bones are, the pose was made on another body, whose
/// positions are best left out (Pose2Idle judges the same way). Copied from Instant Edit's <c>Motion/PoseImport.cs</c>
/// (f0de8cf7, <c>FromModel</c> only), pointed at <see cref="MotionMath"/>, with its <c>MotionFixes.Twist</c> and
/// <c>MotionHold.Body</c> inlined. No game access: the offline tests compile this file.
/// </summary>
internal static class PoseImports
{
    // A bone sits elsewhere when its offset from its parent is this far from the body's own, in metres,
    // or this share of the offset's length.
    private const float Tolerance = .002f, Share = .03f;
    // A body has other proportions when more than this share of its measured bones sit elsewhere.
    private const float OtherShare = .5f;
    // Bones this near their parent say nothing about proportions.
    private const float ShortBone = .01f;
    // The body bone, which the hips hang from.
    public const string Body = "n_hara";

    // At least three displaced links to call it another body. A single translated joint can disturb the links on both sides.
    private const int MinimumLinks = 4;

    private static bool BodyLink(string name) => name is
        "j_sebo_b" or "j_sebo_c" or "j_kubi" or "j_kao" or "j_sako_l" or "j_sako_r" or
        "j_ude_a_l" or "j_ude_a_r" or "j_ude_b_l" or "j_ude_b_r" or "j_te_l" or "j_te_r" or
        "j_asi_a_l" or "j_asi_a_r" or "j_asi_b_l" or "j_asi_b_r" or "j_asi_c_l" or "j_asi_c_r" or
        "j_asi_d_l" or "j_asi_d_r" or "j_asi_e_l" or "j_asi_e_r";

    /// <summary>
    /// A .pose file's model-space bones on <paramref name="skeleton"/>, made local through its hierarchy.
    /// A bone the file lacks takes the partial's own local transform (<paramref name="fill"/>), so the bones
    /// below it still find their parent. Moved bones and proportions are judged against the skeleton's
    /// rest pose, since the file doesn't say which body it was made on. Only the body's own bones count
    /// as moved (see <see cref="Positional"/>): the others sit elsewhere on other skeleton versions and
    /// with other gear even when nobody moved them. The body's place (n_hara) counts as moved whenever
    /// the file has it.
    /// </summary>
    public static PoseImport FromModel(SkeletonDescription skeleton, IReadOnlyDictionary<string, MotionTransform> model,
        ReadOnlySpan<MotionTransform> fill)
    {
        var count = skeleton.Bones.Length;
        if (fill.Length != count)
            throw new InvalidDataException("The pose does not match the skeleton.");
        var models = new MotionTransform[count];
        var given = new bool[count];
        for (var b = 0; b < count; b++)
        {
            var parent = skeleton.Bones[b].Parent;
            if (model.TryGetValue(skeleton.Bones[b].Name, out var value))
            {
                models[b] = value;
                given[b] = true;
            }
            else
                models[b] = parent < 0 ? fill[b] : MotionMath.Compose(models[parent], fill[b]);
        }
        if (FaceWithHips(skeleton, models, given))
            for (var b = 0; b < count; b++)
                if (!given[b] && skeleton.Bones[b].Parent is >= 0 and var parent)
                    models[b] = MotionMath.Compose(models[parent], fill[b]);
        var local = ImmutableDictionary.CreateBuilder<string, MotionTransform>(StringComparer.Ordinal);
        var moved = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        int measured = 0, elsewhere = 0, links = 0, different = 0, stretched = 0;
        for (var b = 0; b < count; b++)
        {
            if (!given[b])
                continue;
            var bone = skeleton.Bones[b];
            var value = bone.Parent < 0 ? models[b] : MotionMath.Relative(models[bone.Parent], models[b]);
            local[bone.Name] = value;
            var away = Away(value.Position, bone.Reference.Position);
            // The body's place (n_hara) is where the pose stands the body, near its rest or not: the animation under the pose may have
            // moved it anywhere, and the share of its 1 m offset would hide 3 cm.
            if ((away || bone.Name == Body) && Positional(bone.Name))
                moved.Add(bone.Name);
            if (Measures(bone))
            {
                measured++;
                if (away)
                    elsewhere++;
                // A missing parent was filled from the actor. That distance says nothing about the body in the file.
                if (given[bone.Parent] && BodyLink(bone.Name))
                {
                    links++;
                    if (away)
                        different++;
                    if (Away(fill[b].Position, bone.Reference.Position))
                        stretched++;
                }
            }
        }
        var names = MotionMath.Index(skeleton);
        return new PoseImport(local.ToImmutable(), moved.ToImmutable(), Other(measured, elsewhere),
            links < MinimumLinks ? null : Other(links, different), links >= MinimumLinks && Other(links, stretched),
            model.Keys.Count(name => !names.ContainsKey(name)));
    }

    /// <summary>
    /// The file places the body horizontally. Estimate its height on this actor from the two skeletons' leg lengths, so a seated pose
    /// stays low and a standing one stands up. The height of n_hara itself in the file is posed and can't tell us the source's stature.
    /// Without a complete leg keep the actor's current height.
    /// </summary>
    public static Vector3 FittedPlacement(PartialSkeleton partial, PoseImport import, Vector3 current)
    {
        var place = import.Local[Body].Position;
        var bones = partial.Description!.Bones;
        float source = 0, target = 0;
        MeasureLeg(partial.IndexOf("j_asi_e_l"));
        MeasureLeg(partial.IndexOf("j_asi_e_r"));
        return place with { Y = source > 0 ? place.Y * (target / source) : current.Y };

        void MeasureLeg(int toe)
        {
            float from = 0, to = 0;
            for (var b = toe; b >= 0; b = bones[b].Parent)
            {
                var bone = bones[b];
                if (!import.Local.TryGetValue(bone.Name, out var file))
                    return;
                if (bone.Name == "j_kosi")
                {
                    source += from;
                    target += to;
                    return;
                }
                var rest = bone.Reference.Position;
                if (file.Position.Length() < ShortBone || rest.Length() < ShortBone)
                    return;
                // The thigh's local X is the drop from the pelvis. Its sideways separation varies with hip width.
                var thigh = bone.Name is "j_asi_a_l" or "j_asi_a_r";
                from += thigh ? MathF.Abs(file.Position.X) : file.Position.Length();
                to += thigh ? MathF.Abs(rest.X) : rest.Length();
            }
        }
    }

    /// <summary>
    /// Turns the body bone (n_hara) about the up axis to face where the hips face, when a pose file has it facing more
    /// than a quarter turn away from them (some poses keep the body half round with the hips turned back under it).
    /// The given bones keep their places in model space, so the pose looks the same, but its locals then blend with
    /// a clip's without a turn: kept, the body's half turn swings the whole character round in every cross-fade.
    /// </summary>
    private static bool FaceWithHips(SkeletonDescription skeleton, MotionTransform[] models, bool[] given)
    {
        var index = MotionMath.Index(skeleton);
        if (!index.TryGetValue(Body, out var body) || !given[body])
            return false;
        int[] hips = [.. HipBones.Where(index.ContainsKey).Select(name => index[name]).Where(b => given[b] && skeleton.Bones[b].Parent == body)];
        if (hips.Length == 0)
            return false;
        var rest = skeleton.RestModel();
        Quaternion Facing(int b) =>
            Twist(Quaternion.Normalize(models[b].Rotation * Quaternion.Inverse(rest[b].Rotation)), Vector3.UnitY);
        var hipsFacing = Facing(hips[0]);
        var turn = Quaternion.Normalize(hipsFacing * Quaternion.Inverse(Facing(body)));
        if (MathF.Abs(turn.W) >= MathF.Cos(MathF.PI / 4))
            return false;
        models[body] = models[body] with { Rotation = Quaternion.Normalize(turn * models[body].Rotation) };
        return true;
    }

    // The bones whose turn about the up axis, in character space, is where the body faces.
    private static readonly string[] HipBones = ["j_kosi", "j_sebo_a"];

    /// <summary>The part of <paramref name="q"/> that turns about <paramref name="axis"/> (a unit vector). From Instant Edit's <c>MotionFixes</c>.</summary>
    private static Quaternion Twist(Quaternion q, Vector3 axis)
    {
        var along = Vector3.Dot(new Vector3(q.X, q.Y, q.Z), axis) * axis;
        var twist = new Quaternion(along, q.W);
        return twist.LengthSquared() < 1e-12f ? Quaternion.Identity : Quaternion.Normalize(twist);
    }

    /// <summary>
    /// Whether a pose file's position for a bone can be trusted as a move: the body's place (n_hara) and
    /// the body's j_ bones, but not weapon holsters, skirts, hair, extras, the face and the ears. A survey
    /// of 8,897 poses (2026-10-06) found those, the IVCS bones and the other nodes sitting elsewhere in
    /// nearly every file made on another skeleton version or with other gear.
    /// </summary>
    public static bool Positional(string bone) => bone == Body || bone.StartsWith("j_", StringComparison.Ordinal) &&
        !(bone.StartsWith("j_buki", StringComparison.Ordinal) || bone.StartsWith("j_sk_", StringComparison.Ordinal) ||
          bone.StartsWith("j_kami", StringComparison.Ordinal) || bone.StartsWith("j_ex_", StringComparison.Ordinal) ||
          bone.StartsWith("j_f_", StringComparison.Ordinal) || bone.StartsWith("j_mimi", StringComparison.Ordinal) ||
          bone.StartsWith("j_zera", StringComparison.Ordinal));

    private static bool Away(Vector3 position, Vector3 rest) => Vector3.Distance(position, rest) > MathF.Max(Tolerance, Share * rest.Length());

    /// <summary>
    /// Whether a bone's offset tells the body's proportions: a long enough one, but not the body's own
    /// place (n_hara), which poses move freely, nor the skeleton's other root nodes.
    /// </summary>
    private static bool Measures(SkeletonBone bone) => bone.Parent >= 0 && bone.Reference.Position.Length() >= ShortBone &&
                                                        bone.Name is not (Body or "n_throw" or "n_hara_noanim_trans");

    private static bool Other(int measured, int elsewhere) => measured > 0 && elsewhere > measured * OtherShare;
}
