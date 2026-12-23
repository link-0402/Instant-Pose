using System.Text.Json;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>A Penumbra collection, Glamourer design or Customize+ profile a preset uses: its id and the name it had when picked.</summary>
internal sealed record PartnerLink(Guid Id, string Name);

/// <summary>A partner to spawn (Instant Edit's <c>PartnerPreset</c>): its name and the collection, design and profile put on it, each optional.</summary>
internal sealed record PartnerPreset(Guid Id, string Name, PartnerLink? Collection, PartnerLink? Design, PartnerLink? Profile);

/// <summary>The rule a preset's name follows and the messages for a name that breaks it (Instant Edit's <c>PartnerNames</c>). No game access.</summary>
internal static class PartnerNames
{
    public const string Taken = "Name is taken";
    public const string Yours = "Use a name other than your character's";
    public const string FirstLast = "Use a first and last name";
    public const string Reserved = "\"Pose One\" to \"Pose Ninetynine\" are reserved for spawned actors";

    /// <summary>
    /// Whether <paramref name="name"/> is shaped like a player's name, which Penumbra needs to tell actors apart: two parts split by one
    /// space, each 2-15 characters, A-Z then a-z, ' or -, without --, -' or '-, 21 characters at most.
    /// </summary>
    public static bool IsPlayerName(string name)
    {
        if (name.Length > 21)
            return false;
        var parts = name.Split(' ');
        return parts.Length == 2 && parts.All(IsPart);
    }

    private static bool IsPart(string part)
    {
        if (part.Length is < 2 or > 15 || part[0] is < 'A' or > 'Z')
            return false;
        for (var i = 1; i < part.Length; i++)
        {
            var c = part[i];
            if (c is not (>= 'a' and <= 'z' or '\'' or '-'))
                return false;
            if ((part[i - 1], c) is ('-', '-') or ('-', '\'') or ('\'', '-'))
                return false;
        }
        return true;
    }

    /// <summary>Whether the name is one a new actor or clone takes ("Pose One" to "Pose Ninetynine"), case ignored.</summary>
    public static bool IsPoseName(string name) =>
        Enumerable.Range(1, 99).Any(number => string.Equals(ActorSpawns.Name(number), name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Why <paramref name="name"/>, trimmed, can't name the preset <paramref name="self"/>, or null: your character's name or another
    /// preset's, case ignored, then not a player name, then a name kept for new actors and clones.
    /// </summary>
    public static string? Problem(string name, IEnumerable<PartnerPreset> presets, Guid self, string? playerName)
    {
        var trimmed = name.Trim();
        if (playerName != null && string.Equals(trimmed, playerName.Trim(), StringComparison.OrdinalIgnoreCase))
            return Yours;
        if (presets.Any(preset => preset.Id != self && string.Equals(preset.Name, trimmed, StringComparison.OrdinalIgnoreCase)))
            return Taken;
        if (!IsPlayerName(trimmed))
            return FirstLast;
        return IsPoseName(trimmed) ? Reserved : null;
    }
}

/// <summary>
/// The partner presets, after Instant Edit's <c>PartnerPresetStore</c>: their own file, kept as <see cref="PresetFile{T}"/> says. The presets are
/// written in Instant Edit's shape (<c>Id</c>, <c>Name</c>, <c>Collection</c>, <c>Design</c>, <c>Profile</c>, each link <c>Id</c> and
/// <c>Name</c>); the assignments a spawn made are kept in <see cref="SpawnAssignments"/>, not here. A saved change never takes a preset only a
/// test's unsaved copy has. Instant Edit's own presets file can be imported (<see cref="Import"/>), read only.
/// </summary>
/// <param name="folder">The plugin's config folder; null keeps the presets in memory only.</param>
/// <param name="warn">Gets a file that couldn't be read whole (kept as a backup) or written.</param>
internal sealed class PartnerPresetStore(string? folder, Action<string>? warn = null) : PresetFile<PartnerPreset>(folder, FileName, "presets", warn)
{
    public const string FileName = "PartnerPresets.json";

    /// <summary>Instant Edit's presets file, in its own config folder beside Instant Pose's.</summary>
    public const string InstantEditFolder = "InstantEdit", InstantEditFile = "partner-presets.json";

    public const string TestPreset = "This preset is a test's and isn't saved; it can't be edited until the test ends.";

    private sealed record SavedFile(int Version, List<JsonElement>? Presets);

    private sealed record WrittenFile(int Version, List<PartnerPreset> Presets);

    protected override (List<PartnerPreset> Read, int Skipped) Parse(byte[] file)
    {
        var (all, skipped) = ReadFile(file);
        var read = new List<PartnerPreset>();
        foreach (var preset in all)
        {
            if (read.All(item => item.Id != preset.Id) && PartnerNames.Problem(preset.Name, read, preset.Id, null) == null)
                read.Add(preset);
            else
                skipped++;
        }
        return (read, skipped);
    }

    protected override byte[] Bytes(List<PartnerPreset> presets) => JsonSerializer.SerializeToUtf8Bytes(new WrittenFile(1, presets), Indented);

    /// <summary>Instant Edit's presets file, beside this plugin's config folder; null without a folder.</summary>
    public string? InstantEditPath =>
        FilePath == null ? null : Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(FilePath)!)!, InstantEditFolder, InstantEditFile);

    /// <summary>The presets in the order they were first saved: the saved ones, or the Bridge tool's changes to them until <see cref="DropUnsaved"/>.</summary>
    public IReadOnlyList<PartnerPreset> Presets => Shown;

    public PartnerPreset? Find(Guid id) => Presets.FirstOrDefault(preset => preset.Id == id);

    /// <summary>The preset of this name, case ignored, or null.</summary>
    public PartnerPreset? Find(string name) => Presets.FirstOrDefault(preset => string.Equals(preset.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The saved preset with this Id, whatever a test's unsaved copy holds; null when only that copy has it.</summary>
    public PartnerPreset? SavedPreset(Guid id) => Saved.FirstOrDefault(preset => preset.Id == id);

    /// <summary>Whether a saved preset or one of a test's unsaved copy has this name, case ignored.</summary>
    public bool Uses(string name) =>
        Saved.Concat(Presets).Any(preset => string.Equals(preset.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Keeps <paramref name="preset"/> with its name trimmed, replacing the preset of the same Id. False, with a message for the user, when
    /// the name can't be used (<see cref="PartnerNames.Problem"/>), or for a saved change to a preset only a test's unsaved copy has. Saved to
    /// the file with <paramref name="persist"/> (checked against the saved presets, the unsaved copy dropped), else to the unsaved copy.
    /// </summary>
    public bool Save(PartnerPreset preset, string? playerName, out string? error, bool persist = true)
    {
        if (persist && Unsaved && SavedPreset(preset.Id) == null && Presets.Any(item => item.Id == preset.Id))
        {
            error = TestPreset;
            return false;
        }
        var list = Target(persist);
        error = PartnerNames.Problem(preset.Name, list, preset.Id, playerName);
        if (error != null)
            return false;
        var kept = preset with { Name = preset.Name.Trim() };
        var at = list.FindIndex(item => item.Id == preset.Id);
        if (at >= 0)
            list[at] = kept;
        else
            list.Add(kept);
        if (persist)
            Write();
        return true;
    }

    /// <summary>Removes the preset with this Id; false when there was none.</summary>
    public bool Delete(Guid id, bool persist = true)
    {
        var list = Target(persist);
        if (list.RemoveAll(preset => preset.Id == id) == 0)
            return false;
        if (persist)
            Write();
        return true;
    }

    /// <summary>
    /// Adds the presets of Instant Edit's file <paramref name="file"/> (read, never written) and saves them: each whose Id isn't saved yet
    /// and whose name passes the rules (<see cref="PartnerNames.Problem"/>: a player's name, not yours, not another preset's, not a new
    /// actor's or clone's), checked against the saved presets only, so a test's unsaved copy never reaches the file (an import drops it, as
    /// every saved change does). How many came in and why each other one didn't; or why the file couldn't be read.
    /// </summary>
    public (int Imported, IReadOnlyList<string> Skipped, string? Problem) Import(string file, string? playerName)
    {
        List<PartnerPreset> read;
        int unreadable;
        try
        {
            if (!File.Exists(file))
                return (0, [], "No Instant Edit presets file found.");
            (read, unreadable) = ReadFile(File.ReadAllBytes(file));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return (0, [], $"Couldn't read the Instant Edit presets: {e.Message}");
        }
        var skipped = Enumerable.Repeat("A preset couldn't be read", unreadable).ToList();
        var added = new List<PartnerPreset>();
        Reread();
        foreach (var preset in read)
        {
            if (Saved.Concat(added).Any(item => item.Id == preset.Id))
                skipped.Add($"{preset.Name}: already exists");
            else if (PartnerNames.Problem(preset.Name, Saved.Concat(added), preset.Id, playerName) is { } why)
                skipped.Add($"{preset.Name}: {why}");
            else
                added.Add(preset);
        }
        if (added.Count > 0)
        {
            Target(true).AddRange(added);
            Write();
        }
        return (added.Count, skipped, null);
    }

    /// <summary>
    /// A presets file in Instant Edit's shape (Instant Pose's own, or Instant Edit's <c>partner-presets.json</c>, whose owned assignments are
    /// ignored): the presets that read whole, names trimmed, and how many didn't. Throws when it isn't JSON or has no list of presets.
    /// </summary>
    private static (List<PartnerPreset> Read, int Unreadable) ReadFile(byte[] file)
    {
        var read = new List<PartnerPreset>();
        var unreadable = 0;
        foreach (var value in JsonSerializer.Deserialize<SavedFile>(file)?.Presets ?? throw new JsonException("it has no Presets list"))
        {
            if (Read(value) is { } preset)
                read.Add(preset with { Name = preset.Name.Trim() });
            else
                unreadable++;
        }
        return (read, unreadable);
    }

    /// <summary>A saved preset, or null when it has no Id or name, or a link without an Id or name.</summary>
    private static PartnerPreset? Read(JsonElement value)
    {
        try
        {
            return value.Deserialize<PartnerPreset>() is { Name: not null } preset && preset.Id != Guid.Empty &&
                   Linked(preset.Collection) && Linked(preset.Design) && Linked(preset.Profile)
                ? preset
                : null;
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException)
        {
            return null;
        }

        static bool Linked(PartnerLink? link) => link == null || link.Id != Guid.Empty && link.Name != null;
    }
}
