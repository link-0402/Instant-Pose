using System.Collections.Immutable;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace InstantPose.Posing;

/// <summary>Which parts of a LivePose adjustment reach the bones below (LivePose's <c>Propogate</c> flags).</summary>
[Flags]
internal enum PoseComponents
{
    None = 0,
    Position = 1,
    Rotation = 2,
    Scale = 4,
    All = 7,
}

/// <summary>A LivePose bone: its name, partial and skeleton slot (LivePose's <c>BonePoseInfoId</c>).</summary>
internal sealed record PoseBoneId(string Name, int Partial, int Slot = 0);

/// <summary>One LivePose adjustment: a move in character space, a turn in the bone's own axes, a scale added, what reaches the bones below, and whether it is an IK setting.</summary>
internal sealed record PoseStack(Vector3 Position, Quaternion Rotation, Vector3 Scale, PoseComponents Propagate, bool Ik);

/// <summary>A LivePose bone and its adjustments, applied in order.</summary>
internal sealed record PoseBone(PoseBoneId Id, ImmutableArray<PoseStack> Stacks);

/// <summary>
/// LivePose files (.livepose, TypeName "Live Pose") as an import source (p2-map section 5, IE-35). A .livepose holds adjustments on top of
/// the game's pose, as Instant Pose's own edits are, so each bone's stacks are played on the base pose the way the writer plays an edit:
/// a move added in character space, a turn multiplied on the right of the bone's turn, a scale added to the bone alone, the move and the
/// turn carried to the bones below unless the stack keeps them (<see cref="Target"/>). An adjusted bone that is imported takes the file's
/// adjustment in place of its edit (rather than on top of it, so a preview sent again or a reapply never doubles it); every other bone
/// keeps its edit. <see cref="ReadFile"/> is copied from Instant Edit's <c>Motion/LivePoseLayer.cs</c> (f0de8cf7) with the types it
/// reads (<c>Models/AnimationEdit.cs</c>); the reading of the stacks follows its <c>Offsets</c> (stacks in order, turns one after another
/// in the bone's own axes, moves summed in character space, scale added, IK stacks left out). No game access: the offline tests compile
/// this file.
/// </summary>
internal static class LivePoses
{
    public const string Extension = ".livepose";

    /// <summary>The bones of <paramref name="bytes"/> (UTF-8, a byte order mark allowed); <see cref="InvalidDataException"/> for anything that isn't a LivePose file.</summary>
    public static ImmutableArray<PoseBone> Parse(byte[] bytes)
    {
        if (bytes.Length > PoseFiles.MaximumBytes)
            throw new InvalidDataException("The file is too large for a pose.");
        string json;
        try
        {
            json = new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (ArgumentException)
        {
            throw new InvalidDataException("This is not a LivePose file.");
        }
        try
        {
            return ReadFile(json.TrimStart('﻿'));
        }
        // JSON of a shape ReadFile doesn't check for (an element read by name that isn't an object).
        catch (InvalidOperationException)
        {
            throw new InvalidDataException("This is not a LivePose file.");
        }
    }

    /// <summary>
    /// Reads a LivePose file (.livepose, TypeName "Live Pose"): its bones' stacks. IK settings are kept
    /// only as on or off, and IK stacks are left out of the layer. Throws <see cref="InvalidDataException"/> for anything else.
    /// </summary>
    public static ImmutableArray<PoseBone> ReadFile(string json)
    {
        JsonDocument document;
        try { document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }); }
        catch (JsonException e) { throw new InvalidDataException("This is not a LivePose file: " + e.Message); }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Data", out var data) || data.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("This is not a LivePose file.");
            var bones = new List<PoseBone>();
            foreach (var entry in data.EnumerateArray())
            {
                // TryGetProperty throws InvalidOperationException on an element that is not an object, GetString on one
                // that is not text: valid JSON of the wrong shape is "not a LivePose file" like any other.
                if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("BonePoseInfoId", out var id) ||
                    id.ValueKind != JsonValueKind.Object || !id.TryGetProperty("BoneName", out var nameValue) ||
                    nameValue.ValueKind != JsonValueKind.String || nameValue.GetString() is not { Length: > 0 } name)
                    throw new InvalidDataException("A bone in the LivePose file has no name.");
                var partial = id.TryGetProperty("Partial", out var p) && Int(p) is { } pi ? pi : 0;
                var slot = id.TryGetProperty("Slot", out var s) && Int(s) is { } si ? si : 0;
                var stacks = new List<PoseStack>();
                if (entry.TryGetProperty("Stacks", out var list) && list.ValueKind == JsonValueKind.Array)
                    foreach (var stack in list.EnumerateArray())
                        stacks.Add(ReadStack(stack, name));
                if (stacks.Count > 0)
                    bones.Add(new PoseBone(new PoseBoneId(name, partial, slot), [.. stacks]));
            }
            return [.. bones];
        }
    }

    // TryGetProperty throws InvalidOperationException on an element that isn't an object: every element read by name is checked first.
    private static PoseStack ReadStack(JsonElement stack, string bone)
    {
        if (stack.ValueKind != JsonValueKind.Object || !stack.TryGetProperty("Transform", out var transform) || transform.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"This is not a LivePose file: {bone} has an adjustment without a transform.");
        var position = Vector(transform, "Position", Vector3.Zero, bone);
        var scale = Vector(transform, "Scale", Vector3.Zero, bone);
        var rotation = Quaternion.Identity;
        if (transform.TryGetProperty("Rotation", out var r))
            rotation = new Quaternion(Number(r, "X", bone), Number(r, "Y", bone), Number(r, "Z", bone), Number(r, "W", bone));
        if (rotation.LengthSquared() < 1e-8f)
            rotation = Quaternion.Identity;
        // LivePose spells it "Propogate"; position and rotation reach the children by default.
        var propagate = stack.TryGetProperty("Propogate", out var flags) && Int(flags) is { } value
            ? (PoseComponents)value & PoseComponents.All
            : PoseComponents.Position | PoseComponents.Rotation;
        var ik = stack.TryGetProperty("IK_Enabled", out var enabled) && enabled.ValueKind == JsonValueKind.True;
        return new PoseStack(position, Quaternion.Normalize(rotation), scale, propagate, ik);
    }

    private static Vector3 Vector(JsonElement parent, string name, Vector3 fallback, string bone) =>
        parent.TryGetProperty(name, out var value)
            ? new Vector3(Number(value, "X", bone), Number(value, "Y", bone), Number(value, "Z", bone))
            : fallback;

    private static float Number(JsonElement parent, string name, string bone)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number ||
            !value.TryGetSingle(out var number) || !float.IsFinite(number))
            throw new InvalidDataException($"This is not a LivePose file: {bone} has an adjustment that can't be read.");
        return number;
    }

    /// <summary>A whole number, or null for anything else (TryGetInt32 throws on a string).</summary>
    private static int? Int(JsonElement value) => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;

    /// <summary>The bones of <paramref name="partial"/> that <see cref="Target"/> changes: those with a stack that sets a component the plan takes.</summary>
    public static IEnumerable<string> Written(ImportPlan plan, PartialSkeleton partial)
    {
        if (plan.Source.Live is not { } live || !plan.Takes(partial.Index) || !OffsetConverter.Fits(partial))
            return [];
        var stacks = Stacks(live, partial.Index);
        return partial.Bones.Where((bone, b) => stacks.TryGetValue(bone.Name, out var list) && OffsetConverter.Keyable(partial, b) && plan.Chooses(bone) &&
                                                Parts(plan, bone, list) != (false, false, false)).Select(bone => bone.Name);
    }

    /// <summary>The body's stacks that change something on the partial at the index, IK aside, by bone.</summary>
    private static Dictionary<string, List<PoseStack>> Stacks(IEnumerable<PoseBone> live, int partial)
    {
        var stacks = new Dictionary<string, List<PoseStack>>(StringComparer.Ordinal);
        foreach (var bone in live)
            if (bone.Id.Slot == 0 && bone.Id.Partial == partial)
                foreach (var stack in bone.Stacks)
                    if (!stack.Ik && Changes(stack))
                        (stacks.TryGetValue(bone.Id.Name, out var list) ? list : stacks[bone.Id.Name] = []).Add(stack);
        return stacks;
    }

    /// <summary>Which components of the bone its stacks set and the plan takes. An anchored bone (the top of a selected run) keeps its position and only turns, as <see cref="ImportChoice"/> keeps it.</summary>
    private static (bool Move, bool Turn, bool Scale) Parts(ImportPlan plan, Bone bone, List<PoseStack> list) =>
        (plan.Positions && !plan.Anchored(bone) && list.Any(stack => stack.Position != Vector3.Zero),
            plan.Options.Rotation && list.Any(stack => !IsIdentity(stack.Rotation)),
            plan.Options.Scale && list.Any(stack => stack.Scale != Vector3.Zero));

    // ── As an import source ──────────────────────────────────────────────────

    /// <summary>
    /// <paramref name="bones"/> as an import source named <paramref name="label"/>: its file names the body's adjusted bones (so the import's
    /// choices, its missing bones and its selection work on them), its notes say what is left out: IK stacks (Instant Pose solves no IK on a
    /// pose), adjustments of the weapons and the prop (body only for now), a scale LivePose passes to the bones below (a scale stays on its
    /// bone, as Instant Pose's edits do). <see cref="InvalidDataException"/> when no adjustment is left.
    /// </summary>
    public static ImportSource Source(string label, ImmutableArray<PoseBone> bones)
    {
        var names = ImmutableDictionary.CreateBuilder<string, MotionTransform>(StringComparer.Ordinal);
        var ik = new SortedSet<string>(StringComparer.Ordinal);
        int slots = 0, scales = 0;
        foreach (var bone in bones)
        {
            if (bone.Id.Slot != 0)
            {
                slots++;
                continue;
            }
            foreach (var stack in bone.Stacks)
            {
                if (stack.Ik)
                {
                    ik.Add(bone.Id.Name);
                    continue;
                }
                if (!Changes(stack))
                    continue;
                names[bone.Id.Name] = MotionTransform.Identity;
                if (stack.Scale != Vector3.Zero && stack.Propagate.HasFlag(PoseComponents.Scale))
                    scales++;
            }
        }
        if (names.Count == 0)
            throw new InvalidDataException(bones.IsEmpty ? "The LivePose file has no adjustments." : "The LivePose file has no body adjustments that can be used.");
        var notes = new List<string>();
        if (ik.Count > 0)
            notes.Add($"IK settings on {string.Join(", ", ik.Take(3))}{(ik.Count > 3 ? ", ..." : "")} were skipped: poses here don't store IK.");
        if (slots > 0)
            notes.Add($"{slots} weapon or prop {(slots == 1 ? "bone was" : "bones were")} skipped: only the body is imported.");
        if (scales > 0)
            notes.Add("Scales that LivePose passes on to child bones only apply to their own bone here.");
        return new ImportSource(SourceKind.LivePose, label, new PoseFile("LivePose", names.ToImmutable()) { TypeName = "Live Pose" })
        {
            Live = bones,
            Notes = [.. notes],
        };
    }

    /// <summary>
    /// The model-space target for <paramref name="partial"/> under the .livepose of <paramref name="plan"/>: <paramref name="pose"/> (the pose a
    /// gesture builds on, the base with the partial's edits <paramref name="current"/>) with each imported bone's edit swapped for its stacks,
    /// played on <paramref name="basePose"/> as the writer plays an edit. An imported bone starts where the writer has it before its edit, its
    /// parent's new place carrying its base local transform; then come the move, the turn and the scale. The components the plan doesn't take,
    /// or that no stack of the bone sets, stay as its edit had them. The bones below follow the parts that reach them and keep their place
    /// for the parts kept from them; their own scales stay. A chain with nothing imported keeps <paramref name="pose"/> bit for bit. A fresh
    /// array; <paramref name="pose"/> copied unchanged when the plan doesn't take the partial or the lengths don't match.
    /// </summary>
    public static MotionTransform[] Target(ImportPlan plan, PartialSkeleton partial, ReadOnlySpan<MotionTransform> basePose, ReadOnlySpan<BoneOffset> current,
        MotionTransform[] pose)
    {
        var target = (MotionTransform[])pose.Clone();
        var bones = partial.Bones;
        if (plan.Source.Live is not { } live || !plan.Takes(partial.Index) || bones.Length != pose.Length || basePose.Length != pose.Length ||
            current.Length != pose.Length || !OffsetConverter.Fits(partial))
            return target;
        var stacks = Stacks(live, partial.Index);
        var below = new bool[bones.Length];
        // The frame an imported bone's children see: its place and turn with only the parts its stacks pass on. A bone not imported shows
        // its children its own place (target), so an imported child under it starts from that.
        var frames = new MotionTransform?[bones.Length];
        for (var b = 0; b < bones.Length; b++)
        {
            var bone = bones[b];
            if (!stacks.TryGetValue(bone.Name, out var list) || !OffsetConverter.Keyable(partial, b) || !plan.Chooses(bone))
                continue;
            var (move, turn, scale) = Parts(plan, bone, list);
            if (!move && !turn && !scale)
                continue;
            var parent = bone.ParentIndex;
            var edit = current[b];
            var at = parent < 0
                ? basePose[b]
                : MotionMath.Compose(frames[parent] ?? target[parent], MotionMath.Relative(basePose[parent], basePose[b])) with { Scale = basePose[b].Scale };
            // What the bones below follow, and where the bone itself ends.
            Vector3 carried = at.Position, own = at.Position;
            if (move)
                foreach (var stack in list)
                {
                    own += stack.Position;
                    if (stack.Propagate.HasFlag(PoseComponents.Position))
                        carried += stack.Position;
                }
            else
                carried = own = edit.ApplyPosition(at.Position);
            Quaternion carriedTurn = at.Rotation, ownTurn = at.Rotation;
            if (turn)
                foreach (var stack in list)
                {
                    ownTurn = Quaternion.Normalize(ownTurn * stack.Rotation);
                    if (stack.Propagate.HasFlag(PoseComponents.Rotation))
                        carriedTurn = Quaternion.Normalize(carriedTurn * stack.Rotation);
                }
            else
                carriedTurn = ownTurn = edit.ApplyRotation(at.Rotation);
            var ownScale = scale ? list.Aggregate(at.Scale, (sum, stack) => sum + stack.Scale) : edit.ApplyScale(at.Scale);
            // The bones below keep their place relative to the bone as it was, carried to where it now takes them; scales aside, as the
            // writer scales a bone alone.
            var from = target[b] with { Scale = Vector3.One };
            var to = new MotionTransform(carried, carriedTurn, Vector3.One);
            Array.Clear(below);
            below[b] = true;
            for (var c = b + 1; c < bones.Length; c++)
            {
                var up = bones[c].ParentIndex;
                if (up < 0 || !below[up])
                    continue;
                below[c] = true;
                target[c] = MotionMath.Compose(to, MotionMath.Relative(from, target[c]));
            }
            target[b] = new MotionTransform(own, ownTurn, ownScale);
            // Scale aside: the child's start takes its scale from the base pose.
            frames[b] = to;
        }
        return target;
    }

    private static bool Changes(PoseStack stack) => stack.Position != Vector3.Zero || stack.Scale != Vector3.Zero || !IsIdentity(stack.Rotation);

    private static bool IsIdentity(Quaternion rotation) => 1 - MathF.Abs(Quaternion.Dot(Quaternion.Normalize(rotation), Quaternion.Identity)) < 1e-7f;
}
