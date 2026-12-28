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

    /// <summary>Whether bones take positions. Automatic skips positions on a different body unless it can be fitted.</summary>
    public bool? Position { get; init; }

    public bool Scale { get; init; }

    /// <summary>Adapt a pose made for different human proportions to the actor's joints. Exact restores opt out.</summary>
    public bool FitToBody { get; init; } = true;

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

    /// <summary>
    /// With positions on, every chosen bone takes the file's position, not only those the file moved off the rest pose (a bone it left at rest
    /// otherwise keeps where it is now): GPose Together's loads, where the sender's pose is the whole truth, so a stand-in's bone that was put
    /// somewhere wrong goes back with the next pose.
    /// </summary>
    public bool EveryPosition { get; init; }

    /// <summary>
    /// As <see cref="EveryPosition"/>, for the body's partials with these indexes alone: a scene's pose going back on an actor whose face, hair or
    /// gear may be others than it was saved on (<c>SceneLoads.Positions</c>). Null for none.
    /// </summary>
    public IReadOnlySet<int>? EveryPositionOf { get; init; }

    /// <summary>
    /// As <see cref="Scale"/>, for the body's partials with these indexes alone: a group pose's face coming back with its expression weights,
    /// whose sliders scale bones too. Null for none.
    /// </summary>
    public IReadOnlySet<int>? ScaleOf { get; init; }

    /// <summary>Brio's bone filters left out of the import; <c>ex</c> by default, as Brio's importer does.</summary>
    public string[] LeftOut { get; init; } = ["ex"];

    /// <summary>
    /// The main and off hand's weapons take the file's <c>MainHand</c> and <c>OffHand</c>, together (Brio's <c>WeaponsAllowed</c>, one
    /// switch for both). Off by default.
    /// </summary>
    public bool Weapons { get; init; }

    /// <summary>The prop takes the file's <c>Prop</c> (Brio's <c>PropAllowed</c>). Off by default.</summary>
    public bool Prop { get; init; }

    /// <summary>The ornament takes the file's <c>Ornament</c> (Brio's <c>OrnamentsAllowed</c>). Off by default.</summary>
    public bool Ornament { get; init; }

    /// <summary>
    /// The file's actor transform (its <c>ModelDifference</c>) moves the actor on from where it stands, as Brio's import transform button
    /// (<c>doTransform</c>, <c>ImportModelPose</c>) does. Off by default, as Brio's.
    /// </summary>
    public bool ModelTransform { get; init; }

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

    /// <summary>Whether to apply positions, including any adapted by <see cref="FitBody"/>.</summary>
    public required bool Positions { get; init; }

    /// <summary>Whether the file was made on a body of other proportions, judged on the body partial.</summary>
    public required bool OtherProportions { get; init; }

    /// <summary>The pose has enough mismatched joints to fit to the actor instead of copying the file's body shape.</summary>
    public bool FitBody { get; init; }

    /// <summary>Whether the face guard left the face and the head out.</summary>
    public required bool FaceGuarded { get; init; }

    /// <summary>The bones to import by name, null for every bone (no selection asked for).</summary>
    public required IReadOnlySet<string>? Chosen { get; init; }

    /// <summary>Whether a bone's categories keep it in the import.</summary>
    public required Func<string, bool> Keeps { get; init; }

    /// <summary>Bones of the file the character lacks, left out.</summary>
    public required int Missing { get; init; }

    /// <summary>The names of the <see cref="Missing"/> bones, in order.</summary>
    public IReadOnlyList<string> MissingBones { get; init; } = [];

    /// <summary>The note in <see cref="Notes"/> that names the missing bones, null without any: the pose file panel lists them apart.</summary>
    public string? MissingNote { get; init; }

    /// <summary>What the user should know about this import, one line each.</summary>
    public required string[] Notes { get; init; }

    /// <summary>The weapon and prop slots the import poses: switched on, in the file, and on the character now; in slot order.</summary>
    public IReadOnlyList<SkeletonSlot> Slots { get; init; } = [];

    /// <summary>The file's actor transform to move the actor by (its <c>ModelDifference</c>), null when the import doesn't take it.</summary>
    public MotionTransform? ModelDifference { get; init; }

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
/// rotation when Rotation is on and its position when positions are on and the file really moved it (Instant Edit's rule; the body's
/// place, n_hara, whenever the file has it). When fitting a different body, use the actor's rest offsets, adjust the height of
/// n_hara and retain the actor's scales on its main skeleton.
/// Composed parents first, a chosen bone under a parent that isn't imported lands at its file-local transform under the current
/// parent (Ktisis's selective rule). Scale is taken per bone in model space, only for chosen bones with Scale on, so a parent's
/// scale never spreads to bones left out. A chain with nothing chosen at or above it keeps the current pose bit for bit, so the
/// gesture keeps its offsets. Ktisis's ear list and face guard and Brio's categories decide what is chosen. The weapon, prop and
/// ornament slots take the file's slots of the same name when switched on (Brio's <c>PoseImporter.ApplyBone</c> routing), with the
/// components alone deciding (<see cref="Target(ImportPlan, SkeletonSlot, PartialSkeleton, MotionTransform[])"/>). Pure; the offline
/// tests compile this file.
/// </summary>
internal static class ImportChoice
{
    /// <summary>The slots a pose file has besides the body, in Brio's order.</summary>
    public static readonly SkeletonSlot[] OtherSlots = [SkeletonSlot.MainHand, SkeletonSlot.OffHand, SkeletonSlot.Prop, SkeletonSlot.Ornament];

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
    /// <paramref name="selection"/> the selected bones' names and <paramref name="categories"/> Brio's bone filters. <paramref name="slots"/>
    /// gives the character's skeleton in a weapon or prop slot, null when it has nothing there; <paramref name="transformable"/> says
    /// whether the actor's transform can be set (the game's SetPosition hook is in).
    /// </summary>
    public static ImportPlan Plan(PoseFile file, ImportOptions options, Skeleton skeleton, IEnumerable<string> selection,
        ImmutableArray<BoneCategory> categories, Func<SkeletonSlot, Skeleton?>? slots = null, bool transformable = true) =>
        Plan(ImportSource.Of(file), options, skeleton, selection, categories, slots, transformable);

    /// <summary>
    /// <see cref="Plan(PoseFile, ImportOptions, Skeleton, IEnumerable{string}, ImmutableArray{BoneCategory}, Func{SkeletonSlot, Skeleton}, bool)"/>
    /// for a pose from <paramref name="source"/>, with the options it fixes and its notes. A source of turns only, or of adjustments (a
    /// .livepose), says nothing of proportions; a .livepose's adjustments fit any face, so the face guard leaves them alone.
    /// </summary>
    public static ImportPlan Plan(ImportSource source, ImportOptions options, Skeleton skeleton, IEnumerable<string> selection,
        ImmutableArray<BoneCategory> categories, Func<SkeletonSlot, Skeleton?>? slots = null, bool transformable = true)
    {
        var file = source.File;
        options = source.Effective(options);
        var filter = new BoneFilter(categories, showNsfw: true);
        filter.SetEnabled(categories.Where(category => !category.IsGroup).Select(category => category.Id).Except(options.LeftOut));

        var main = skeleton.Partial(0);
        var import = !source.RotationOnly && source.Live == null && main?.Description is { } body
            ? PoseImports.FromModel(body, file.Bones, body.Bones.Select(bone => MotionTransform.From(bone.Reference)).ToArray())
            : null;
        var canFit = main?.Human == true && options.FitToBody && options.Mode != ImportMode.Face &&
                     !options.EveryPosition && options.EveryPositionOf?.Contains(0) != true;
        var mismatch = canFit ? import?.BodyMismatch : null;
        var other = mismatch ?? import?.OtherProportions ?? false;
        var fit = mismatch == true && (options.Position != false || options.Scale);
        var positions = options.Position ?? (fit || !other);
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
        var missingNote = missing.Length > 0
            ? $"{missing.Length} {(missing.Length == 1 ? "bone" : "bones")} in the file aren't on this actor and were skipped " +
              $"({string.Join(", ", missing.Take(NamedMissing))}{(missing.Length > NamedMissing ? ", ..." : "")})."
            : null;
        if (missingNote != null)
            notes.Add(missingNote);
        if (fit)
            notes.Add(positions ? "Fitted the pose to this actor's proportions."
                : "This pose has different proportions. The actor keeps its body scales.");
        else if (other && options.Position == null)
            notes.Add("The pose is from a different body type, so only rotations are imported.");
        else if (!positions && !source.RotationOnly)
            notes.Add("Position is off, so only rotations are imported.");
        if (guarded)
            notes.Add("Only one of the file and this actor has a Dawntrail face, so the face and head are skipped.");
        if (chosen is { Count: 0 })
            notes.Add("No bones are selected, so nothing is imported.");
        var plain = partials.Count(partial => partial.Bones.Length > 0 && partial.Description == null);
        if (plain > 0)
            notes.Add("Bones without a rest pose were skipped.");

        var taken = TakenSlots(source, options, slots, notes);

        MotionTransform? difference = null;
        if (source.Live == null && options.ModelTransform)
        {
            if (file.ModelDifference is not { } moved)
                notes.Add("The file has no actor transform, so the actor stays where it is.");
            else if (!transformable)
                notes.Add("The actor's transform can't be set, so it stays where it is.");
            else
                difference = moved;
        }

        return new ImportPlan
        {
            Source = source,
            Options = options,
            Positions = positions,
            OtherProportions = other,
            FitBody = fit,
            FaceGuarded = guarded,
            Chosen = chosen,
            Keeps = filter.Shows,
            Missing = missing.Length,
            MissingBones = missing,
            MissingNote = missingNote,
            Notes = [.. notes],
            Slots = taken,
            ModelDifference = difference,
        };
    }

    /// <summary>
    /// The weapon and prop slots an import of <paramref name="source"/> poses, in slot order: each switched on that the file has goes to the
    /// character's slot of the same name (Brio's routing) when it has one out there that can be posed (<paramref name="slots"/>: a rest pose,
    /// bones after their parents); the rest are left out, said in <paramref name="notes"/> when given. A face import and an import of the
    /// selected bones take none (they are no part of the face, and no bone of theirs is selected here); a .livepose's adjustments are the
    /// body's. The preview checks it every tick to follow a weapon drawn or put away.
    /// </summary>
    public static List<SkeletonSlot> TakenSlots(ImportSource source, ImportOptions options, Func<SkeletonSlot, Skeleton?>? slots, List<string>? notes = null)
    {
        options = source.Effective(options);
        var taken = new List<SkeletonSlot>();
        if (source.Live != null)
            return taken;
        var asked = false;
        foreach (var slot in OtherSlots)
        {
            if (!Wants(options, slot) || source.File.SlotBones(slot).Count == 0)
                continue;
            if (options.Mode == ImportMode.Face || options.SelectedBones)
                asked = true;
            else if (slots?.Invoke(slot) is { } live && live.Partials.Any(partial => partial is { Bones.Length: > 0 }))
            {
                if (live.Partials.Any(partial => partial is { Bones.Length: > 0, Description: not null } && OffsetConverter.Fits(partial)))
                    taken.Add(slot);
                else
                    notes?.Add($"The {SlotName(slot)} has no rest pose, so it was skipped.");
            }
            else
                notes?.Add($"The file poses the {SlotName(slot)}, but this actor doesn't have one out, so it was skipped.");
        }
        if (asked)
            notes?.Add(options.Mode == ImportMode.Face
                ? "Face imports skip weapons and props."
                : "Only the selected bones are imported, so weapons and props are skipped.");
        return taken;
    }

    /// <summary>Whether <paramref name="options"/> switch <paramref name="slot"/> on: the main and off hand go together.</summary>
    public static bool Wants(ImportOptions options, SkeletonSlot slot) => slot switch
    {
        SkeletonSlot.MainHand or SkeletonSlot.OffHand => options.Weapons,
        SkeletonSlot.Prop => options.Prop,
        SkeletonSlot.Ornament => options.Ornament,
        _ => true,
    };

    private static string SlotName(SkeletonSlot slot) => slot switch
    {
        SkeletonSlot.MainHand => "main hand's weapon",
        SkeletonSlot.OffHand => "off hand's weapon",
        SkeletonSlot.Prop => "prop",
        _ => "ornament",
    };

    /// <summary>
    /// The model-space target for <paramref name="partial"/> whose current pose is <paramref name="pose"/> (model space, the pose a
    /// gesture builds on). A fresh array; <paramref name="pose"/> copied unchanged when the plan doesn't take the partial or it has
    /// no rest pose of its length, or the plan's source is a .livepose (<see cref="LivePoses.Target"/> builds those).
    /// </summary>
    public static MotionTransform[] Target(ImportPlan plan, PartialSkeleton partial, MotionTransform[] pose) =>
        Target(plan, SkeletonSlot.Body, partial, pose);

    /// <summary>
    /// <see cref="Target(ImportPlan, PartialSkeleton, MotionTransform[])"/> for a partial of <paramref name="slot"/>. A weapon, prop or
    /// ornament partial takes the file's slot of that name when the plan takes the slot (<see cref="ImportPlan.Slots"/>): every bone the
    /// file has, by the components alone (no categories, selection, ears or face guard: those are the body's), its positions whenever
    /// positions are on (Instant Edit's moved-bone test knows only the body's bones). The slot's root is taken too: it shows and is posed
    /// as any bone (P1.5b's attached root, Brio's), and Brio writes and reads it, so the file's root puts the weapon in the hand as it was.
    /// Other partials' roots copy a bone of the slot's first partial in the writer and are left out, as the body's are.
    /// </summary>
    public static MotionTransform[] Target(ImportPlan plan, SkeletonSlot slot, PartialSkeleton partial, MotionTransform[] pose)
    {
        var target = (MotionTransform[])pose.Clone();
        var body = slot == SkeletonSlot.Body;
        var takes = body ? plan.Takes(partial.Index) : plan.Slots.Contains(slot);
        if (plan.Source.Live != null || !takes || partial.Description is not { } skeleton || pose.Length != skeleton.Bones.Length ||
            partial.Bones.Length != pose.Length)
            return target;
        var bones = plan.File.SlotBones(slot);
        var current = MotionMath.LocalSpace(skeleton, pose);
        var import = PoseImports.FromModel(skeleton, bones, current);
        var every = !body || plan.Options.EveryPosition || plan.Options.EveryPositionOf?.Contains(partial.Index) == true;
        var fit = body && partial.Index == 0 && plan.FitBody;
        var scale = !fit && (plan.Options.Scale || body && plan.Options.ScaleOf?.Contains(partial.Index) == true);
        // A previous raw import may already have stretched the actor. A matching file would otherwise leave those edits in place
        // wherever it didn't move a joint. Restore those joints too, keeping any individual moves the new file actually made.
        var repair = !every && partial.Index == 0 && partial.Human && plan.Options.FitToBody && import is { BodyMismatch: false, Stretched: true };
        var changed = new bool[pose.Length];
        for (var b = 0; b < pose.Length; b++)
        {
            var bone = partial.Bones[b];
            var parent = skeleton.Bones[b].Parent;
            var chosen = import.Local.TryGetValue(bone.Name, out var file) &&
                         (body ? plan.Chooses(bone) : !bone.IsPartialRoot || bone.IsSkeletonRoot);
            // Nothing chosen here or above: the bone stays exactly where it is.
            if (!chosen && (parent < 0 || !changed[parent]))
                continue;
            var local = current[b];
            if (chosen)
            {
                if (plan.Options.Rotation)
                    local = local with { Rotation = file.Rotation };
                if (plan.Positions && (!body || !plan.Anchored(bone)))
                {
                    var moved = import.Moved.Contains(bone.Name);
                    if (fit && bone.Name == PoseImports.Body)
                        local = local with { Position = PoseImports.FittedPlacement(partial, import, local.Position) };
                    else if ((fit || repair && !moved) && PoseImports.Positional(bone.Name))
                        local = local with { Position = skeleton.Bones[b].Reference.Position };
                    else if (every || moved)
                        local = local with { Position = file.Position };
                }
            }
            var model = parent < 0 ? local : MotionMath.Compose(target[parent], local);
            target[b] = model with { Scale = chosen && scale ? bones[bone.Name].Scale : pose[b].Scale };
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
