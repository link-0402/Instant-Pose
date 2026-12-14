using System.Collections.Immutable;

namespace InstantPose.Posing;

/// <summary>Where a pose to import came from (p2-map section 5).</summary>
internal enum SourceKind
{
    File,
    Clipboard,

    /// <summary>Brio's A-pose or T-pose, shipped with the plugin.</summary>
    Builtin,

    /// <summary>Another actor's pose as it shows now.</summary>
    Character,

    /// <summary>A CMTool pose (.cmp): turns only.</summary>
    Cmp,

    /// <summary>A LivePose file (.livepose): adjustments on the game's pose, not a pose.</summary>
    LivePose,

    /// <summary>A pose estimated from a reference picture (pose from picture): body turns only, posed on the T-pose.</summary>
    Image,
}

/// <summary>
/// A pose to import and where it came from. Every source goes through the same import: its options, the live preview, Apply or Cancel
/// and one undo step. Some fix options the file can't fill (<see cref="Effective"/>), and say why (<see cref="Forced"/>). A .livepose
/// holds adjustments rather than a pose (<see cref="Live"/>): its <see cref="File"/> only names their bones, and its targets are built by
/// <see cref="LivePoses.Target"/>. A value: picking it again (Reapply) imports it the same way. No game access: the offline tests compile
/// this file.
/// </summary>
/// <param name="Label">What the panel calls it: the file's name, "Clipboard", "A-pose", the actor's name.</param>
internal sealed record ImportSource(SourceKind Kind, string Label, PoseFile File)
{
    /// <summary>A .livepose's bones and their stacks; null for every other source.</summary>
    public ImmutableArray<PoseBone>? Live { get; init; }

    /// <summary>What reading the source left out, one line each (a .livepose's IK settings and weapon adjustments).</summary>
    public ImmutableArray<string> Notes { get; init; } = [];

    public static ImportSource Of(PoseFile file, string label = "") => new(SourceKind.File, label, file);

    /// <summary>
    /// Whether the source gives turns only: a .cmp has no positions, Brio imports its A-pose and T-pose as turns, and a pose from a picture
    /// is turns on the T-pose's proportions.
    /// </summary>
    public bool RotationOnly => Kind is SourceKind.Cmp or SourceKind.Builtin or SourceKind.Image;

    /// <summary>Whether the source fixes the import to the body (the A-pose, the T-pose and a pose from a picture): its Bones mode can't change.</summary>
    public bool BodyOnly => Kind is SourceKind.Builtin or SourceKind.Image;

    /// <summary>
    /// The options an import of this source runs with: a .cmp takes rotations only (Brio's <c>DefaultCMPImporterOptions</c>, Ktisis turns
    /// Position and Scale off for one), the A-pose, the T-pose and a pose from a picture rotations only on the body (Brio's
    /// <c>LoadResourcesPose</c> as a body). None poses the weapons and props or moves the actor.
    /// </summary>
    public ImportOptions Effective(ImportOptions options) => Kind switch
    {
        SourceKind.Cmp => options with { Rotation = true, Position = false, Scale = false, Weapons = false, Prop = false, Ornament = false, ModelTransform = false },
        SourceKind.Builtin or SourceKind.Image => options with
        {
            Rotation = true, Position = false, Scale = false, Mode = ImportMode.Body, Weapons = false, Prop = false, Ornament = false, ModelTransform = false,
        },
        _ => options,
    };

    /// <summary>Why some options are fixed for this source, or null when none is.</summary>
    public string? Forced => Kind switch
    {
        SourceKind.Cmp => "A .cmp file has no positions, so only rotations are imported.",
        SourceKind.Builtin => "The A-pose and T-pose import body rotations only.",
        SourceKind.Image => "A pose from a picture has body rotations only.",
        _ => null,
    };
}

/// <summary>
/// Brio's A-pose and T-pose (<c>Resources/Embedded/Data/BrioAPose.pose</c> and <c>BrioTPose.pose</c>), embedded as
/// <c>InstantPose.Data.BrioAPose.pose</c> and <c>InstantPose.Data.BrioTPose.pose</c>, read from the compiling assembly as
/// <see cref="BoneCategories.Load"/> reads its categories. No game access: the offline tests compile this file and embed both.
/// </summary>
internal static class BuiltInPoses
{
    public const string APose = "BrioAPose", TPose = "BrioTPose";

    /// <summary>The pose as a source; <see cref="InvalidDataException"/> when it isn't embedded.</summary>
    public static ImportSource Load(string name)
    {
        var label = name switch
        {
            APose => "A-pose",
            TPose => "T-pose",
            _ => throw new ArgumentException($"There is no built-in pose '{name}'."),
        };
        using var stream = typeof(BuiltInPoses).Assembly.GetManifestResourceStream($"InstantPose.Data.{name}.pose")
                           ?? throw new InvalidDataException($"The {label} isn't embedded.");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return new ImportSource(SourceKind.Builtin, label, PoseFiles.Parse(memory.ToArray()));
    }
}

/// <summary>
/// Named sets of import options kept in the configuration, like the category presets (<see cref="CategoryPresets"/>), with three built in
/// after Brio's importer options (<c>Game/Posing/PosingService.cs</c>, lines 41 to 90): Default, rotations with the weapon and <c>ex</c>
/// bones left out; Body, rotations and positions without the head's categories (head, ears, hair, face, eyes, lips, jaw) and the legacy
/// and <c>ex</c> bones; Expression, every component of the head's categories only. None poses the weapons and props or moves the actor
/// (Brio's three keep <c>ApplyModelTransform</c> off; it has no built-in that takes everything but its IPC and scene options, which aren't
/// importer presets). Built-ins can't be saved over, renamed or deleted. Options go in and out as copies, so a preset never shares its
/// category array with the options in use. Pure.
/// </summary>
internal static class ImportPresets
{
    public const string Default = "Default", Body = "Body", Expression = "Expression";

    public static readonly ImmutableArray<string> BuiltInNames = [Default, Body, Expression];

    // Brio's head categories: Body leaves them out, Expression takes them alone.
    private static readonly string[] HeadIds = ["head", "ears", "hair", "face", "eyes", "lips", "jaw"];

    public static bool IsBuiltIn(string name) => BuiltInNames.Contains(name.Trim(), StringComparer.OrdinalIgnoreCase);

    /// <summary>A built-in preset's options worked out on <paramref name="categories"/> (its name in any case, as <see cref="IsBuiltIn"/>), or null for another name.</summary>
    public static ImportOptions? BuiltIn(string name, ImmutableArray<BoneCategory> categories) =>
        BuiltInNames.FirstOrDefault(builtIn => builtIn.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)) switch
    {
        Default => new ImportOptions { Rotation = true, Position = false, Scale = false, LeftOut = ["weapon", "ex"] },
        Body => new ImportOptions { Rotation = true, Position = true, Scale = false, LeftOut = [.. HeadIds, "weapon", "legacy", "ex"] },
        Expression => new ImportOptions
        {
            Rotation = true,
            Position = true,
            Scale = true,
            LeftOut = [.. categories.Where(category => !category.IsGroup && !HeadIds.Contains(category.Id)).Select(category => category.Id)],
        },
        _ => null,
    };

    /// <summary>Why <paramref name="name"/> can't name a saved preset, or null when it can.</summary>
    public static string? Problem(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "Enter a preset name.";
        return IsBuiltIn(name) ? "A built-in preset already has that name." : null;
    }

    /// <summary>Every preset's name: the built-ins first, then the saved ones sorted.</summary>
    public static string[] Names(IDictionary<string, ImportOptions> presets) =>
        [.. BuiltInNames, .. presets.Keys.Where(name => !IsBuiltIn(name)).Order(StringComparer.OrdinalIgnoreCase)];

    /// <summary>The preset's options (a copy), built in or saved; null when there is none of that name.</summary>
    public static ImportOptions? Find(IDictionary<string, ImportOptions> presets, string name, ImmutableArray<BoneCategory> categories) =>
        BuiltIn(name, categories) ?? (presets.TryGetValue(name, out var saved) ? Copy(saved) : null);

    /// <summary>Saves <paramref name="options"/> (a copy) as <paramref name="name"/> (trimmed), replacing a saved preset of that name.</summary>
    public static string Save(IDictionary<string, ImportOptions> presets, string name, ImportOptions options)
    {
        if (Problem(name) is { } problem)
            throw new ArgumentException(problem);
        name = name.Trim();
        presets[name] = Copy(options);
        return name;
    }

    /// <summary>Renames a saved preset. Null when renamed, else why not (a built-in, no such preset, a bad or taken name).</summary>
    public static string? Rename(IDictionary<string, ImportOptions> presets, string from, string to)
    {
        if (IsBuiltIn(from))
            return "A built-in preset can't be renamed.";
        if (!presets.TryGetValue(from, out var options))
            return "That preset doesn't exist.";
        if (Problem(to) is { } problem)
            return problem;
        to = to.Trim();
        if (to == from)
            return null;
        if (presets.ContainsKey(to))
            return "Another preset has this name.";
        presets.Remove(from);
        presets[to] = options;
        return null;
    }

    /// <summary>Deletes a saved preset; false for a built-in or a name not saved.</summary>
    public static bool Delete(IDictionary<string, ImportOptions> presets, string name) => !IsBuiltIn(name) && presets.Remove(name);

    /// <summary>The options a preset gives the import: the preset's, but the panel's apply-on-open switch stays as it is.</summary>
    public static ImportOptions Applied(ImportOptions preset, ImportOptions current) => Copy(preset) with { ApplyOnSelect = current.ApplyOnSelect };

    private static ImportOptions Copy(ImportOptions options) => options with { LeftOut = [.. options.LeftOut] };
}
