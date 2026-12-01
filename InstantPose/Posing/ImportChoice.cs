using System.Collections.Immutable;

namespace InstantPose.Posing;

/// <summary>Which partials a pose import takes (Ktisis's <c>PoseMode</c>): the face is partials 1 and 2, the body the rest.</summary>
public enum ImportMode
{
    All,
    Body,
    Face,
}

/// <summary>
/// What a pose import takes from the file (p2-map section 4), one value per import, never shared and changed: a change makes a new
/// one. The last used are kept in the configuration, so this is public and plain.
/// </summary>
public sealed record ImportOptions
{
    public bool Rotation { get; init; } = true;

    /// <summary>Whether bones take the file's positions; null for the default, on unless the file was made on other proportions.</summary>
    public bool? Position { get; init; }

    public bool Scale { get; init; }

    public ImportMode Mode { get; init; } = ImportMode.All;

    /// <summary>Only the selected bones (Ktisis's <c>LoadSelectedBones</c>), with <see cref="Descendants"/> every bone below them too.</summary>
    public bool SelectedBones { get; init; }

    public bool Descendants { get; init; }

    /// <summary>With <see cref="SelectedBones"/>: the top bone of each selected run keeps its place and only turns (Ktisis's anchor groups).</summary>
    public bool Anchors { get; init; }

    /// <summary>Leaves the ears out (Ktisis's <c>PoseUtil.EarBones</c> and <c>BunnyEarBones</c>).</summary>
    public bool ExcludeEars { get; init; }

    /// <summary>
    /// When the file has face bones and its face and the character's differ in having <c>j_f_face</c> (a Dawntrail face), the face and the
    /// head stay out (Ktisis's rule, without firing on a file with no face bones at all).
    /// </summary>
    public bool FaceGuard { get; init; } = true;

    /// <summary>Brio's bone filters left out of the import; <c>ex</c> by default, as Brio's importer does.</summary>
    public string[] LeftOut { get; init; } = ["ex"];

    /// <summary>Picking a file applies it at once instead of opening the preview (Ktisis's <c>ImportPoseApplyOnSelect</c>).</summary>
    public bool ApplyOnSelect { get; init; }
}

/// <summary>A pose file and the options it is imported with, worked out once for one character's skeleton and selection.</summary>
internal sealed class ImportPlan
{
    /// <summary>Where the pose came from; a .livepose's targets are built by <see cref="LivePoses.Target"/>.</summary>
    public required ImportSource Source { get; init; }

    public PoseFile File => Source.File;

    /// <summary>The options the import runs with: those given, with what the source fixes (<see cref="ImportSource.Effective"/>).</summary>
    public required ImportOptions Options { get; init; }

    /// <summary>Whether chosen bones take the file's positions: the option, or by default unless <see cref="OtherProportions"/>.</summary>
    public required bool Positions { get; init; }

    /// <summary>Whether the file was made on a body of other proportions (Instant Edit's rule, judged on the body partial).</summary>
    public required bool OtherProportions { get; init; }

    /// <summary>Whether the face guard left the face and the head out.</summary>
    public required bool FaceGuarded { get; init; }

    /// <summary>The bones to import by name, null for every bone (no selection asked for).</summary>
    public required IReadOnlySet<string>? Chosen { get; init; }

    /// <summary>Whether a bone's categories keep it in the import.</summary>
    public required Func<string, bool> Keeps { get; init; }

    /// <summary>Bones of the file the character lacks, left out.</summary>
    public required int Missing { get; init; }

    /// <summary>What the user should know about this import, one line each.</summary>
    public required string[] Notes { get; init; }

    /// <summary>Whether the import takes partial <paramref name="index"/> at all: by the mode, and never the face once guarded.</summary>
    public bool Takes(int index)
    {
        var face = index is 1 or 2;
        if (face && FaceGuarded)
            return false;
        return Options.Mode switch
        {
            ImportMode.Face => face,
            ImportMode.Body => !face,
            _ => true,
        };
    }

    /// <summary>
    /// Whether <paramref name="bone"/> is imported, the file having it: not a partial root other than the skeleton's (the face and
    /// hair roots copy the body's head in the writer), kept by its categories, selected when a selection was asked for, not an ear
    /// left out, not the head once the face guard fired.
    /// </summary>
    public bool Chooses(Bone bone) =>
        !(bone.IsPartialRoot && !bone.IsSkeletonRoot) && Keeps(bone.Name) && (Chosen == null || Chosen.Contains(bone.Name)) &&
        !(Options.ExcludeEars && ImportChoice.EarBones.Contains(bone.Name)) && !(FaceGuarded && bone.Name == ImportChoice.Head);

    /// <summary>
    /// Whether a chosen bone keeps its own position under anchors: the top of a selected run, its parent (across partials) not
    /// selected. Ktisis restores the selected groups' positions after the import; here they are never taken.
    /// </summary>
    public bool Anchored(Bone bone) =>
        Options.Anchors && Chosen != null && (bone.Parent == null || !Chosen.Contains(bone.Parent.Name));
}

/// <summary>
/// Turns a pose file into one target pose per partial (p2-map section 1). The file's model-space bones are made local over the
/// whole partial (<see cref="PoseImports.FromModel"/>, the bones it lacks filled with the current pose), then chosen bone by bone
/// and component by component in local space: a bone not chosen keeps its current local transform; a chosen one takes the file's
/// rotation when Rotation is on and its position when positions are on and the file really moved it (Instant Edit's rule).
/// Composed parents first, a chosen bone under a parent that isn't imported lands at its file-local transform under the current
/// parent (Ktisis's selective rule). Scale is taken per bone in model space, only for chosen bones with Scale on, so a parent's
/// scale never spreads to bones left out. A chain with nothing chosen at or above it keeps the current pose bit for bit, so the
/// gesture keeps its offsets. Ktisis's ear list and face guard and Brio's categories decide what is chosen. Pure; the offline
/// tests compile this file.
/// </summary>
internal static class ImportChoice
{
    public const string Head = "j_kao";

    /// <summary>The Dawntrail face's bone: a file and a character differing in it have faces made differently (Ktisis's <c>HasDTFace</c>).</summary>
    public const string DawntrailFace = "j_f_face";

    /// <summary>The face bones' names start so; the face guard looks only at files that have one.</summary>
    public const string FacePrefix = "j_f_";

    /// <summary>Ktisis's <c>PoseUtil.EarBones</c> with its <c>BunnyEarBones</c> (Viera ears).</summary>
    public static readonly ImmutableHashSet<string> EarBones = ImmutableHashSet.Create(StringComparer.Ordinal,
        "j_mimi_l", "j_mimi_r", "n_ear_a_l", "n_ear_a_r", "n_ear_b_l", "n_ear_b_r",
        "j_zera_a_l", "j_zera_a_r", "j_zera_b_l", "j_zera_b_r", "j_zerb_a_l", "j_zerb_a_r", "j_zerb_b_l", "j_zerb_b_r",
        "j_zerc_a_l", "j_zerc_a_r", "j_zerc_b_l", "j_zerc_b_r", "j_zerd_a_l", "j_zerd_a_r", "j_zerd_b_l", "j_zerd_b_r");

    // How many of the missing bones the note names.
    private const int NamedMissing = 3;

    /// <summary>
    /// Works out <paramref name="options"/> for <paramref name="file"/> on <paramref name="skeleton"/> (the body slot, linked), with
    /// <paramref name="selection"/> the selected bones' names and <paramref name="categories"/> Brio's bone filters.
    /// </summary>
    public static ImportPlan Plan(PoseFile file, ImportOptions options, Skeleton skeleton, IEnumerable<string> selection,
        ImmutableArray<BoneCategory> categories) => Plan(ImportSource.Of(file), options, skeleton, selection, categories);

    /// <summary>
    /// <see cref="Plan(PoseFile, ImportOptions, Skeleton, IEnumerable{string}, ImmutableArray{BoneCategory})"/> for a pose from
    /// <paramref name="source"/>, with the options it fixes and its notes. A source of turns only, or of adjustments (a .livepose), says
    /// nothing of proportions; a .livepose's adjustments fit any face, so the face guard leaves them alone.
    /// </summary>
    public static ImportPlan Plan(ImportSource source, ImportOptions options, Skeleton skeleton, IEnumerable<string> selection,
        ImmutableArray<BoneCategory> categories)
    {
        var file = source.File;
        options = source.Effective(options);
        var filter = new BoneFilter(categories, showNsfw: true);
        filter.SetEnabled(categories.Where(category => !category.IsGroup).Select(category => category.Id).Except(options.LeftOut));

        var other = !source.RotationOnly && source.Live == null && skeleton.Partial(0)?.Description is { } body &&
                    PoseImports.FromModel(body, file.Bones, body.Bones.Select(bone => MotionTransform.From(bone.Reference)).ToArray()).OtherProportions;
        var positions = options.Position ?? !other;
        var partials = skeleton.Partials.Where(partial => partial != null).Select(partial => partial!).ToArray();
        // Only a file with face bones can bring a face made the other way: a body-only file keeps its head turn.
        var guarded = source.Live == null && options.FaceGuard && file.Bones.Keys.Any(name => name.StartsWith(FacePrefix, StringComparison.Ordinal)) &&
                      partials.Any(partial => partial.IndexOf(DawntrailFace) >= 0) != file.Bones.ContainsKey(DawntrailFace);

        HashSet<string>? chosen = null;
        if (options.SelectedBones)
        {
            chosen = new HashSet<string>(selection, StringComparer.Ordinal);
            if (options.Descendants)
                foreach (var partial in partials)
                    foreach (var bone in partial.Bones)
                        if (chosen.Contains(bone.Name))
                            AddBelow(bone, chosen);
        }

        var known = partials.SelectMany(partial => partial.Bones).Select(bone => bone.Name).ToHashSet(StringComparer.Ordinal);
        var missing = file.Bones.Keys.Where(name => !known.Contains(name)).Order(StringComparer.Ordinal).ToArray();

        var notes = new List<string>();
        if (source.Forced is { } forced)
            notes.Add(forced);
        notes.AddRange(source.Notes);
        if (missing.Length > 0)
            notes.Add($"{missing.Length} {(missing.Length == 1 ? "bone" : "bones")} of the file aren't on this character and are left out " +
                      $"({string.Join(", ", missing.Take(NamedMissing))}{(missing.Length > NamedMissing ? ", ..." : "")}).");
        if (other && options.Position == null)
            notes.Add("The pose is from a different body shape, so bones can only turn.");
        else if (!positions && !source.RotationOnly)
            notes.Add("Positions are off, so bones can only turn.");
        if (guarded)
            notes.Add("The file's face and this character's are made differently (one has a Dawntrail face), so the face and the head are left out.");
        if (chosen is { Count: 0 })
            notes.Add("No bones are selected, so nothing is imported.");
        var plain = partials.Count(partial => partial.Bones.Length > 0 && partial.Description == null);
        if (plain > 0)
            notes.Add($"{plain} {(plain == 1 ? "part" : "parts")} of the skeleton have no rest pose and are left out.");

        return new ImportPlan
        {
            Source = source,
            Options = options,
            Positions = positions,
            OtherProportions = other,
            FaceGuarded = guarded,
            Chosen = chosen,
            Keeps = filter.Shows,
            Missing = missing.Length,
            Notes = [.. notes],
        };
    }

    /// <summary>
    /// The model-space target for <paramref name="partial"/> whose current pose is <paramref name="pose"/> (model space, the pose a
    /// gesture builds on). A fresh array; <paramref name="pose"/> copied unchanged when the plan doesn't take the partial or it has
    /// no rest pose of its length, or the plan's source is a .livepose (<see cref="LivePoses.Target"/> builds those).
    /// </summary>
    public static MotionTransform[] Target(ImportPlan plan, PartialSkeleton partial, MotionTransform[] pose)
    {
        var target = (MotionTransform[])pose.Clone();
        if (plan.Source.Live != null || !plan.Takes(partial.Index) || partial.Description is not { } skeleton || pose.Length != skeleton.Bones.Length ||
            partial.Bones.Length != pose.Length)
            return target;
        var current = MotionMath.LocalSpace(skeleton, pose);
        var import = PoseImports.FromModel(skeleton, plan.File.Bones, current);
        var changed = new bool[pose.Length];
        for (var b = 0; b < pose.Length; b++)
        {
            var bone = partial.Bones[b];
            var parent = skeleton.Bones[b].Parent;
            var chosen = import.Local.TryGetValue(bone.Name, out var file) && plan.Chooses(bone);
            // Nothing chosen here or above: the bone stays exactly where it is.
            if (!chosen && (parent < 0 || !changed[parent]))
                continue;
            var local = current[b];
            if (chosen)
            {
                if (plan.Options.Rotation)
                    local = local with { Rotation = file.Rotation };
                if (plan.Positions && import.Moved.Contains(bone.Name) && !plan.Anchored(bone))
                    local = local with { Position = file.Position };
            }
            var model = parent < 0 ? local : MotionMath.Compose(target[parent], local);
            target[b] = model with { Scale = chosen && plan.Options.Scale ? plan.File.Bones[bone.Name].Scale : pose[b].Scale };
            changed[b] = true;
        }
        return target;
    }

    private static void AddBelow(Bone bone, HashSet<string> into)
    {
        foreach (var child in bone.Children)
        {
            into.Add(child.Name);
            AddBelow(child, into);
        }
    }
}
