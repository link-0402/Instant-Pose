namespace InstantPose.Game;

/// <summary>A light texture (gobo) of Ktisis's list: its game path and the housing item's name it comes from.</summary>
internal sealed record GoboEntry(string Path, string Name);

/// <summary>
/// The light texture paths (p9-map row 119): what a scene light's texture may be. A path is a game file of 1 to <see cref="MaxLength"/>
/// printable ASCII characters (no NUL, no space at either end) ending in <c>.tex</c>; whether the game has it is asked separately (the game's
/// <c>FileExists</c>). Only a spot or a flat light takes one: ClientStructs' <c>Scene.Light.ProjectedTexture</c> says a point light needs a
/// cube texture and a world light none, and Ktisis offers its list for spot and flat lights only. No game access: the offline tests compile this
/// file.
/// </summary>
internal static class GoboPaths
{
    /// <summary>The longest path kept (the game's paths stay well under it).</summary>
    public const int MaxLength = 255;

    /// <summary>Whether a light of the shape takes a texture: spot and flat only.</summary>
    public static bool Takes(uint shape) => shape is (uint)LightShapeId.SpotLight or (uint)LightShapeId.FlatLight;

    public const string ShapeRefused = "Only a spot or a flat light takes a texture.";

    /// <summary>Why the path can't be a light's texture, or null.</summary>
    public static string? Problem(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return "The texture path is empty.";
        if (path.Length > MaxLength)
            return $"The texture path is longer than {MaxLength} characters.";
        if (path.Any(c => c is < ' ' or > '~'))
            return "The texture path isn't plain ASCII (or holds a NUL or a control character).";
        if (path.Trim().Length != path.Length)
            return "The texture path starts or ends with a space.";
        if (!path.EndsWith(".tex", StringComparison.OrdinalIgnoreCase))
            return "The texture path doesn't end in .tex.";
        return null;
    }
}

/// <summary>
/// The light texture list (p9-map row 119, decision 4): Ktisis's <c>Data/Library/gobos.csv</c> (GPL-3.0), shipped unmodified as
/// <c>Resources/Data/gobos.csv</c>, a header <c>path,name</c> then a game path and a housing item's name per line. Read here by its own reader
/// (Ktisis's <c>GoboReader</c> never reads past a blank line): CRLF or LF, each line split at its first comma, a line whose path
/// <see cref="GoboPaths.Problem"/> refuses (blank lines and the header among them) left out, a path listed twice kept once. No game access: the offline tests
/// compile this file.
/// </summary>
internal sealed class GoboCatalog
{
    /// <summary>The embedded list's resource name; the offline tests embed it under the same name.</summary>
    public const string Resource = "InstantPose.Data.gobos.csv";

    private readonly Dictionary<string, GoboEntry> byPath;

    public GoboCatalog(IEnumerable<GoboEntry> entries)
    {
        byPath = new Dictionary<string, GoboEntry>(StringComparer.OrdinalIgnoreCase);
        var kept = new List<GoboEntry>();
        foreach (var entry in entries)
            if (byPath.TryAdd(entry.Path, entry))
                kept.Add(entry);
        Entries = kept;
    }

    /// <summary>The list's textures in its order.</summary>
    public IReadOnlyList<GoboEntry> Entries { get; }

    public GoboEntry? Find(string path) => byPath.GetValueOrDefault(path);

    /// <summary>The name the Lights tab shows for a path: the list's, else the path's file name.</summary>
    public string Name(string path) => Find(path)?.Name ?? System.IO.Path.GetFileNameWithoutExtension(path);

    /// <summary>The entries whose name or path holds the search (case ignored).</summary>
    public IEnumerable<GoboEntry> Search(string search) => Entries.Where(entry => Matches(entry, search));

    /// <summary>Whether the entry's name or path holds the search (trimmed, case ignored); an empty search holds every entry.</summary>
    public static bool Matches(GoboEntry entry, string search)
    {
        search = search.Trim();
        return search.Length == 0 || entry.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || entry.Path.Contains(search, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The list embedded in the assembly that compiled this file.</summary>
    public static GoboCatalog Load()
    {
        using var stream = typeof(GoboCatalog).Assembly.GetManifestResourceStream(Resource)
                           ?? throw new InvalidOperationException($"The resource {Resource} is missing.");
        using var reader = new StreamReader(stream);
        return new GoboCatalog(Parse(reader.ReadToEnd()));
    }

    /// <summary>
    /// The list's entries: each line split at its first comma, both sides trimmed (a CR too); a line whose path isn't a texture path (a blank
    /// line, the header's <c>path</c>) is skipped, and a name left empty becomes the file name.
    /// </summary>
    public static List<GoboEntry> Parse(string text)
    {
        var list = new List<GoboEntry>();
        foreach (var line in text.Split('\n'))
        {
            var comma = line.IndexOf(',');
            var path = (comma < 0 ? line : line[..comma]).Trim();
            if (GoboPaths.Problem(path) != null)
                continue;
            var name = comma < 0 ? string.Empty : line[(comma + 1)..].Trim();
            list.Add(new GoboEntry(path, name.Length > 0 ? name : System.IO.Path.GetFileNameWithoutExtension(path)));
        }
        return list;
    }
}
