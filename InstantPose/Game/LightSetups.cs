using System.Text.Json;
using System.Text.Json.Nodes;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>
/// The lighting setups' file shape, shared by the built-in list and yours: <c>{ "Version": 1, "Setups": [setup records] }</c>. A setup is kept
/// when it reads (<see cref="LightSetupRecords.Read"/>), has a usable name (<see cref="LightSetupStore.NameProblem"/>) and doesn't repeat an
/// earlier one's (case ignored); the rest are counted as skipped. No game access: the offline tests compile this file.
/// </summary>
internal static class LightSetupFiles
{
    public const int Version = 1;

    /// <summary>The setups in <paramref name="root"/> and how many were skipped; throws <see cref="JsonException"/> when it has no Setups list.</summary>
    public static (List<LightSetupRecord> Setups, int Skipped) Parse(JsonNode? root)
    {
        if (root is not JsonObject file)
            throw new JsonException("the file isn't a JSON object");
        if (file["Setups"] is not JsonArray list)
            throw new JsonException("it has no Setups list");
        var setups = new List<LightSetupRecord>();
        var skipped = 0;
        foreach (var node in list)
        {
            if (LightSetupRecords.Read(node, out _) is { } setup && LightSetupStore.NameProblem(setup.Name) == null && LightSetupStore.FindIn(setups, setup.Name) == null)
                setups.Add(setup);
            else
                skipped++;
        }
        return (setups, skipped);
    }

    public static JsonObject Write(IEnumerable<LightSetupRecord> setups) =>
        new() { ["Version"] = Version, ["Setups"] = new JsonArray([.. setups.Select(setup => (JsonNode)LightSetupRecords.Write(setup))]) };
}

/// <summary>
/// The built-in lighting setups: <c>Resources/Data/LightSetups.json</c>, embedded and read once, read-only (lighting-setups-map L6: ten setups
/// written offline from section 5; contact-reach-hints-fixtures-map L3: twenty more, each with a category, many of their lights made as
/// fixtures; all written by <c>scripts/make-light-setups.ps1</c> and tuned by eye in game). Listed apart from yours, so a name may be in both. No
/// game access: the offline tests compile this file.
/// </summary>
internal sealed class LightSetupCatalog(IReadOnlyList<LightSetupRecord> setups, string? problem = null)
{
    /// <summary>The embedded list's resource name; the offline tests embed it under the same name.</summary>
    public const string Resource = "InstantPose.Data.LightSetups.json";

    public IReadOnlyList<LightSetupRecord> Setups { get; } = setups;

    /// <summary>Why some or all of the list couldn't be read, or null.</summary>
    public string? Problem { get; } = problem;

    /// <summary>The setup of this name, trimmed, case ignored, or null.</summary>
    public LightSetupRecord? Find(string name) => LightSetupStore.FindIn(Setups, name);

    /// <summary>The list embedded in the assembly that compiled this file; one that doesn't read whole keeps what did, with why.</summary>
    public static LightSetupCatalog Load()
    {
        using var stream = typeof(LightSetupCatalog).Assembly.GetManifestResourceStream(Resource)
                           ?? throw new InvalidOperationException($"The resource {Resource} is missing.");
        // The reader drops a byte order mark, which the JSON parser would refuse.
        using var reader = new StreamReader(stream);
        try
        {
            var (setups, skipped) = LightSetupFiles.Parse(JsonNode.Parse(reader.ReadToEnd()));
            return new LightSetupCatalog(setups, skipped > 0 ? $"Some built-in lighting setups couldn't be read and were skipped ({skipped})." : null);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException)
        {
            return new LightSetupCatalog([], $"The built-in lighting setups couldn't be read ({e.Message}).");
        }
    }
}

/// <summary>
/// The setup list's headings and search (contact-reach-hints-fixtures-map L3). A setup is listed under its category as
/// <see cref="LightSetupRecords.Shown"/> names it: Portrait, Cinematic and Scene first, in that order, then any other category by name (case
/// ignored, written as the first setup of it has it), Other (no category) last; each heading keeps the list's order. A search, trimmed and case
/// ignored, keeps the setups whose name, description or heading holds it; an empty one keeps them all, and a heading left with none isn't
/// listed. Your setups are listed apart, all under <see cref="Yours"/> whatever their category, so that is the heading their search and the
/// Bridge's filter see. No game access: the offline tests compile this file.
/// </summary>
internal static class LightSetupList
{
    /// <summary>The heading your setups are listed under.</summary>
    public const string Yours = "Yours";

    /// <summary>The heading the setup is listed under: <see cref="Yours"/> for one of yours, else its category shown (<see cref="LightSetupRecords.Shown"/>).</summary>
    public static string Heading(LightSetupRecord setup, bool yours = false) => yours ? Yours : LightSetupRecords.Shown(setup.Category);

    /// <summary>
    /// Whether the setup's name, description or heading (<see cref="Heading"/>) holds <paramref name="search"/> (trimmed, case ignored); an
    /// empty search holds every setup.
    /// </summary>
    public static bool Matches(LightSetupRecord setup, string? search, bool yours = false)
    {
        var text = search?.Trim() ?? string.Empty;
        return text.Length == 0 || setup.Name.Contains(text, StringComparison.OrdinalIgnoreCase) ||
               setup.Description.Contains(text, StringComparison.OrdinalIgnoreCase) ||
               Heading(setup, yours).Contains(text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether the setup is listed with <paramref name="category"/> (null or blank: any; else its heading, trimmed and case ignored: Other for a
    /// built-in one with none, Yours for one of yours) and <paramref name="search"/> (<see cref="Matches"/>): the Bridge tool's filter.
    /// </summary>
    public static bool Listed(LightSetupRecord setup, string? category, string? search, bool yours = false) =>
        (string.IsNullOrWhiteSpace(category) || string.Equals(Heading(setup, yours), category.Trim(), StringComparison.OrdinalIgnoreCase)) &&
        Matches(setup, search, yours);

    /// <summary>The setups that match <paramref name="search"/>, under their headings in the list's order.</summary>
    public static IReadOnlyList<(string Category, IReadOnlyList<LightSetupRecord> Setups)> Group(IEnumerable<LightSetupRecord> setups, string? search)
    {
        var groups = new List<(string Category, List<LightSetupRecord> Setups)>();
        foreach (var setup in setups.Where(setup => Matches(setup, search)))
        {
            var category = LightSetupRecords.Shown(setup.Category);
            var at = groups.FindIndex(group => string.Equals(group.Category, category, StringComparison.OrdinalIgnoreCase));
            if (at < 0)
                groups.Add((category, [setup]));
            else
                groups[at].Setups.Add(setup);
        }
        return [.. groups.OrderBy(group => Rank(group.Category)).ThenBy(group => group.Category, StringComparer.OrdinalIgnoreCase)
            .Select(group => (group.Category, (IReadOnlyList<LightSetupRecord>)group.Setups))];
    }

    /// <summary>A heading's place: the built-in categories by their order, then the others, then Other.</summary>
    private static int Rank(string category)
    {
        if (string.Equals(category, LightSetupRecords.Other, StringComparison.OrdinalIgnoreCase))
            return LightSetupRecords.Categories.Count + 1;
        for (var i = 0; i < LightSetupRecords.Categories.Count; i++)
            if (string.Equals(LightSetupRecords.Categories[i], category, StringComparison.OrdinalIgnoreCase))
                return i;
        return LightSetupRecords.Categories.Count;
    }
}

/// <summary>
/// Your lighting setups (lighting-setups-map section 3), in their own file in the plugin's config folder (<see cref="FileName"/>, the shape of
/// <see cref="LightSetupFiles"/>), kept as <see cref="LightPresetStore"/> keeps the light presets: written atomically on every saved change
/// (<see cref="PoseFiles.Save"/>), never in <c>Configuration</c>; a change made without <c>persist</c> (the Bridge tool's) goes to a copy that holds
/// until <see cref="DropUnsaved"/> or the next saved change, so a test never writes the file; a file that didn't read whole is copied to the first
/// free of <c>.bak</c>, <c>.1.bak</c>... before anything is written over it, and nothing is written until a copy succeeds. A setup is checked as a
/// read checks it before it is kept. Without a folder they are kept in memory only. Framework thread only. No game access: the offline tests
/// compile this file.
/// </summary>
internal sealed class LightSetupStore
{
    public const string FileName = "LightSetups.json";
    public const int MaxName = 32;
    public const string NoName = "Enter a name for the lighting setup.";
    public const string Taken = "Another lighting setup has this name.";
    public const string NoSetup = "That lighting setup doesn't exist.";
    public static readonly string TooLong = $"Lighting setup names can be up to {MaxName} characters.";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string? path;
    private readonly SharedFile? shared;
    private readonly Action<string>? warn;
    private List<LightSetupRecord> saved = [];
    private List<LightSetupRecord>? unsaved;
    // The file didn't read whole and isn't backed up yet: nothing is written over it until it is.
    private bool backupOwed;

    /// <param name="folder">The plugin's config folder; null keeps the setups in memory only.</param>
    /// <param name="warn">Gets a file that couldn't be read whole (kept as a backup) or written.</param>
    public LightSetupStore(string? folder, Action<string>? warn = null)
    {
        this.warn = warn;
        if (folder == null)
            return;
        path = Path.Combine(folder, FileName);
        shared = new SharedFile(path);
        Load();
    }

    /// <summary><see cref="Load"/> again, and what it had to say.</summary>
    private string? Reload()
    {
        Problem = null;
        Load();
        return Problem;
    }

    /// <summary>Reads the saved setups from the file; one that can't be read leaves them as they were.</summary>
    private void Load()
    {
        var before = saved;
        saved = [];
        try
        {
            shared!.Seen();
            if (!File.Exists(path))
                return;
            var (setups, skipped) = LightSetupFiles.Parse(JsonNode.Parse(File.ReadAllBytes(path)));
            saved = setups;
            if (skipped > 0)
                Unread($"Some lighting setups couldn't be read and were skipped ({skipped})");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException)
        {
            saved = before;
            Unread($"The lighting setups couldn't be read ({e.Message})");
        }
    }

    /// <summary>
    /// For the panel: the file that didn't read whole and where its copy is, until the next save writes it; or why the setups aren't being saved
    /// to the file. Null when all is well.
    /// </summary>
    public string? Problem { get; private set; }

    /// <summary>The setups in the order first saved: the saved ones, or the Bridge tool's changes to them until <see cref="DropUnsaved"/>.</summary>
    public IReadOnlyList<LightSetupRecord> Setups => unsaved ?? saved;

    /// <summary>Whether the setups shown are the Bridge tool's unsaved copy.</summary>
    public bool Unsaved => unsaved != null;

    /// <summary>The setup of this name, trimmed, case ignored, or null.</summary>
    public LightSetupRecord? Find(string name) => FindIn(Setups, name);

    /// <summary>Why <paramref name="name"/>, trimmed, can't name a setup (empty or too long), or null.</summary>
    public static string? NameProblem(string? name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        return trimmed.Length == 0 ? NoName : trimmed.Length > MaxName ? TooLong : null;
    }

    /// <summary>
    /// Keeps <paramref name="setup"/> under its name, trimmed: a setup of the same name (case ignored) is replaced where it stands, else it goes
    /// last. Refused for a name that can't name a setup or a setup a read would refuse. Saved to the file with <paramref name="persist"/> (the
    /// unsaved copy dropped), else to the unsaved copy. Why not, or null.
    /// </summary>
    public string? Save(LightSetupRecord setup, bool persist = true)
    {
        if (NameProblem(setup.Name) is { } why)
            return why;
        if (LightSetupRecords.Problem(setup) is { } refused)
            return refused;
        var list = Target(persist);
        var kept = setup with { Name = setup.Name.Trim(), Description = setup.Description.Trim(), Category = LightSetupRecords.Kept(setup.Category) };
        var at = list.FindIndex(item => Same(item.Name, kept.Name));
        if (at >= 0)
            list[at] = kept;
        else
            list.Add(kept);
        if (persist)
            Write();
        return null;
    }

    /// <summary>Renames a setup, refused for an empty, too long or taken name (another setup's, case ignored). Why not, or null.</summary>
    public string? Rename(string from, string to, bool persist = true)
    {
        if (NameProblem(to) is { } why)
            return why;
        var list = Target(persist);
        var at = list.FindIndex(item => Same(item.Name, from));
        if (at < 0)
            return NoSetup;
        var name = to.Trim();
        if (list.Where((item, index) => index != at).Any(item => Same(item.Name, name)))
            return Taken;
        list[at] = list[at] with { Name = name };
        if (persist)
            Write();
        return null;
    }

    /// <summary>Deletes a setup by name. Why not, or null.</summary>
    public string? Delete(string name, bool persist = true)
    {
        var list = Target(persist);
        if (list.RemoveAll(item => Same(item.Name, name)) == 0)
            return NoSetup;
        if (persist)
            Write();
        return null;
    }

    /// <summary>Back to the saved setups, dropping the changes made without saving.</summary>
    public void DropUnsaved() => unsaved = null;

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    internal static LightSetupRecord? FindIn(IEnumerable<LightSetupRecord> list, string name) => list.FirstOrDefault(setup => Same(setup.Name, name));

    /// <summary>The list a change goes to: the saved one with <paramref name="persist"/> (the unsaved copy dropped), else the unsaved copy.</summary>
    private List<LightSetupRecord> Target(bool persist)
    {
        if (!persist)
            return unsaved ??= [.. saved];
        unsaved = null;
        // Another game client saved some since: this change goes on top of them.
        shared?.Reread(Reload);
        return saved;
    }

    /// <summary>A file that didn't read whole: backed up now, or else nothing is written over it until a backup succeeds.</summary>
    private void Unread(string why)
    {
        backupOwed = true;
        if (Backup() is not { } copy)
            Problem = $"{why}, and the file couldn't be backed up, so changes won't be saved this session.";
        else
            Problem = copy == path ? $"{why}; the file has since been deleted." : $"{why}; it was backed up as {Path.GetFileName(copy)}.";
        warn?.Invoke(Problem);
    }

    /// <summary>Writes the saved setups, unless a file that didn't read whole still can't be backed up.</summary>
    private void Write()
    {
        if (path == null)
            return;
        if (shared!.Blocked)
        {
            Problem = "The lighting setups weren't saved: another program is using their file. Try again.";
            warn?.Invoke(Problem);
            return;
        }
        if (backupOwed && Backup() == null)
        {
            Problem = "The lighting setups file couldn't be read or backed up, so changes won't be saved this session.";
            warn?.Invoke(Problem);
            return;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            PoseFiles.Save(path, JsonSerializer.SerializeToUtf8Bytes(LightSetupFiles.Write(saved), JsonOptions));
            Problem = shared!.Written();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Problem = $"The lighting setups couldn't be saved: {e.Message}";
            warn?.Invoke(Problem);
        }
    }

    /// <summary>
    /// Copies a file that didn't read whole to the first free name of <c>LightSetups.json.bak</c>, <c>.1.bak</c>, <c>.2.bak</c>..., never over an
    /// older backup; a backup holding the same bytes already is used as it is. The copy's path, or null when it failed. A file gone since needs
    /// none: its own path. As <see cref="LightPresetStore"/>'s.
    /// </summary>
    private string? Backup()
    {
        try
        {
            if (!File.Exists(path))
            {
                backupOwed = false;
                return path;
            }
            var bytes = File.ReadAllBytes(path);
            for (var number = 0; ; number++)
            {
                var copy = number == 0 ? path + ".bak" : $"{path}.{number}.bak";
                if (File.Exists(copy) && !File.ReadAllBytes(copy).AsSpan().SequenceEqual(bytes))
                    continue;
                if (!File.Exists(copy))
                    File.Copy(path!, copy, false);
                backupOwed = false;
                return copy;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            warn?.Invoke($"The saved lighting setups couldn't be backed up: {e.Message}");
            return null;
        }
    }
}
