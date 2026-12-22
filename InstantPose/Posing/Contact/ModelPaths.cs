using System.Text.RegularExpressions;

namespace InstantPose.Posing.Contact;

/// <summary>
/// What a drawn model's file name says: the file itself (a mod's disk path or a game path, without the <c>|collection|</c> prefix Penumbra
/// may put in front), and, from its game path, the race it was made for and whether it is hair or a placeholder. The file name pattern is
/// Instant Edit's <c>ModelSkeletonPaths.Parse</c> (<c>Services/Skeletons/ModelSkeleton.cs</c>), human models only. No game access: the offline tests compile this file.
/// </summary>
internal static partial class ModelPaths
{
    [GeneratedRegex(@"^c(?<race>\d{4})(?<kind>[abefhtz])(?<id>\d{4})(?:_[a-z]{3})?\.mdl$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HumanModelName();

    /// <summary>The file a model resource names, without a leading <c>|...|</c> collection prefix and surrounding blanks.</summary>
    public static string Clean(string fileName)
    {
        var file = fileName.Trim();
        if (file.StartsWith('|') && file.IndexOf('|', 1) is var end and > 0)
            file = file[(end + 1)..];
        return file;
    }

    /// <summary>Whether the file is on disk (a mod's redirect) rather than in the game's files.</summary>
    public static bool IsDisk(string file) => Path.IsPathRooted(file);

    /// <summary>A path to compare with: forward slashes, lower case.</summary>
    public static string Normalize(string path) => path.Replace('\\', '/').ToLowerInvariant();

    /// <summary>The race and sex a human model's game path or file name names (801 for <c>c0801...</c>), or null for any other model.</summary>
    public static ushort? Race(string? path) => Match(path) is { } match ? ushort.Parse(match.Groups["race"].ValueSpan) : null;

    /// <summary>Whether a human model's game path or file name is a hair model (<c>c####h####_hir.mdl</c>).</summary>
    public static bool IsHair(string? path) => Match(path) is { } match && char.ToLowerInvariant(match.Groups["kind"].Value[0]) == 'h';

    /// <summary>
    /// Whether a human model's game path or file name is the low-poly body (<c>c####b0003_top.mdl</c>) the game loads and never draws. Only the
    /// name tells: the vanilla top and legs of Roegadyn and Hrothgar men (<c>c0901e0000</c>) are as coarse, and drawn.
    /// </summary>
    public static bool IsPlaceholder(string? path) =>
        Match(path) is { } match && char.ToLowerInvariant(match.Groups["kind"].Value[0]) == 'b' && match.Groups["id"].ValueSpan is "0003";

    /// <summary>
    /// The game path a character loaded a mod's disk file under, from Penumbra's list of the character's resources (disk file to game paths):
    /// a path of the character's own race first, then the first that names a human race, then any (Instant Edit's <c>LookTrace.ModelGamePath</c>).
    /// Null when the file isn't listed.
    /// </summary>
    public static string? GamePathOf(string diskFile, IReadOnlyDictionary<string, HashSet<string>> resources, ushort characterRace)
    {
        var drawn = Normalize(diskFile);
        var paths = resources.Where(entry => Normalize(entry.Key) == drawn)
            .SelectMany(entry => entry.Value)
            .Where(path => path.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal)
            .ToList();
        return paths.FirstOrDefault(path => Race(path) == characterRace) ?? paths.FirstOrDefault(path => Race(path) != null) ?? paths.FirstOrDefault();
    }

    private static readonly string[] GearSlots = ["Head", "Body", "Hands", "Legs", "Feet", "Ears", "Neck", "Wrists", "Right ring", "Left ring"];

    /// <summary>What a model slot is called: a person's gear slot, or otherwise its number (Instant Edit's <c>LookTrace.SlotName</c>).</summary>
    public static string SlotName(int slot, bool human) => human && slot >= 0 && slot < GearSlots.Length ? GearSlots[slot] : $"Model {slot + 1}";

    private static Match? Match(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 512)
            return null;
        var name = path.Replace('\\', '/');
        var match = HumanModelName().Match(name[(name.LastIndexOf('/') + 1)..]);
        return match.Success ? match : null;
    }
}
