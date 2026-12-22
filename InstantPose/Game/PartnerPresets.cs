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
/// The partner presets, after Instant Edit's <c>PartnerPresetStore</c>: their own file in the plugin's config folder, written atomically on
/// every saved change (<see cref="PoseFiles.Save"/>), never in <c>Configuration</c>, whose saves a Bridge test holds back. The presets are
/// written in Instant Edit's shape (<c>Id</c>, <c>Name</c>, <c>Collection</c>, <c>Design</c>, <c>Profile</c>, each link <c>Id</c> and
/// <c>Name</c>); the assignments a spawn made are kept in <see cref="SpawnAssignments"/>, not here. A change made without
/// <c>persist</c> (the Bridge tool's) goes to a copy that holds until <see cref="DropUnsaved"/> or the next saved change, as the importer
/// presets do (<c>ImportPreview.ChangePresets</c>); a saved change never takes a preset only that copy has. A file that didn't read whole
/// is copied to the first free backup name before anything is written over it, and nothing is written until a copy succeeds
/// (<see cref="Problem"/>). Instant Edit's own presets file can be imported (<see cref="Import"/>), read only. Without a folder they are kept
/// in memory only. Framework thread only.
/// </summary>
internal sealed class PartnerPresetStore
{
    public const string FileName = "PartnerPresets.json";

    /// <summary>Instant Edit's presets file, in its own config folder beside Instant Pose's.</summary>
    public const string InstantEditFolder = "InstantEdit", InstantEditFile = "partner-presets.json";

    public const string TestPreset = "This preset is a test's and isn't saved; it can't be edited until the test ends.";

    private sealed record SavedFile(int Version, List<JsonElement>? Presets);

    private sealed record WrittenFile(int Version, List<PartnerPreset> Presets);

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string? path;
    private readonly SharedFile? shared;
    private readonly Action<string>? warn;
    private List<PartnerPreset> saved = [];
    private List<PartnerPreset>? unsaved;
    // The file didn't read whole and isn't backed up yet: nothing is written over it until it is.
    private bool backupOwed;

    /// <param name="folder">The plugin's config folder; null keeps the presets in memory only.</param>
    /// <param name="warn">Gets a file that couldn't be read whole (kept as a backup) or written.</param>
    public PartnerPresetStore(string? folder, Action<string>? warn = null)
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

    /// <summary>Reads the saved presets from the file; one that can't be read leaves them as they were.</summary>
    private void Load()
    {
        var before = saved;
        saved = [];
        try
        {
            shared!.Seen();
            if (!File.Exists(path))
                return;
            var (read, skipped) = ReadFile(path);
            foreach (var preset in read)
            {
                if (saved.All(item => item.Id != preset.Id) && PartnerNames.Problem(preset.Name, saved, preset.Id, null) == null)
                    saved.Add(preset);
                else
                    skipped++;
            }
            if (skipped > 0)
                Unread($"Some presets couldn't be read and were skipped ({skipped})");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            saved = before;
            Unread($"The presets couldn't be read ({e.Message})");
        }
    }

    /// <summary>
    /// For the panel: the file that didn't read whole and where its copy is, until the next save writes it; or why the presets aren't being
    /// saved to the file. Null when all is well.
    /// </summary>
    public string? Problem { get; private set; }

    /// <summary>Instant Edit's presets file, beside this plugin's config folder; null without a folder.</summary>
    public string? InstantEditPath =>
        path == null ? null : Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(path)!)!, InstantEditFolder, InstantEditFile);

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

    /// <summary>The presets in the order they were first saved: the saved ones, or the Bridge tool's changes to them until <see cref="DropUnsaved"/>.</summary>
    public IReadOnlyList<PartnerPreset> Presets => unsaved ?? saved;

    /// <summary>Whether the presets shown are the Bridge tool's unsaved copy.</summary>
    public bool Unsaved => unsaved != null;

    public PartnerPreset? Find(Guid id) => Presets.FirstOrDefault(preset => preset.Id == id);

    /// <summary>The preset of this name, case ignored, or null.</summary>
    public PartnerPreset? Find(string name) => Presets.FirstOrDefault(preset => string.Equals(preset.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The saved preset with this Id, whatever a test's unsaved copy holds; null when only that copy has it.</summary>
    public PartnerPreset? SavedPreset(Guid id) => saved.FirstOrDefault(preset => preset.Id == id);

    /// <summary>Whether a saved preset or one of a test's unsaved copy has this name, case ignored.</summary>
    public bool Uses(string name) =>
        saved.Concat(unsaved ?? []).Any(preset => string.Equals(preset.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Keeps <paramref name="preset"/> with its name trimmed, replacing the preset of the same Id. False, with a message for the user, when
    /// the name can't be used (<see cref="PartnerNames.Problem"/>), or for a saved change to a preset only a test's unsaved copy has. Saved to
    /// the file with <paramref name="persist"/> (checked against the saved presets, the unsaved copy dropped), else to the unsaved copy.
    /// </summary>
    public bool Save(PartnerPreset preset, string? playerName, out string? error, bool persist = true)
    {
        if (persist && unsaved != null && SavedPreset(preset.Id) == null && unsaved.Any(item => item.Id == preset.Id))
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
            (read, unreadable) = ReadFile(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return (0, [], $"Couldn't read the Instant Edit presets: {e.Message}");
        }
        var skipped = Enumerable.Repeat("A preset couldn't be read", unreadable).ToList();
        var added = new List<PartnerPreset>();
        shared?.Reread(Reload);
        foreach (var preset in read)
        {
            if (saved.Concat(added).Any(item => item.Id == preset.Id))
                skipped.Add($"{preset.Name}: already exists");
            else if (PartnerNames.Problem(preset.Name, saved.Concat(added), preset.Id, playerName) is { } why)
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

    /// <summary>Back to the saved presets, dropping the changes made without saving.</summary>
    public void DropUnsaved() => unsaved = null;

    /// <summary>The list a change goes to: the saved one with <paramref name="persist"/> (the unsaved copy dropped), else the unsaved copy.</summary>
    private List<PartnerPreset> Target(bool persist)
    {
        if (!persist)
            return unsaved ??= [.. saved];
        unsaved = null;
        // Another game client saved some since: this change goes on top of them.
        shared?.Reread(Reload);
        return saved;
    }

    /// <summary>Writes the saved presets, unless a file that didn't read whole still can't be backed up.</summary>
    private void Write()
    {
        if (path == null)
            return;
        if (shared!.Blocked)
        {
            Problem = "The presets weren't saved: another program is using their file. Try again.";
            warn?.Invoke(Problem);
            return;
        }
        if (backupOwed && Backup() == null)
        {
            Problem = "The presets file couldn't be read or backed up, so changes won't be saved this session.";
            warn?.Invoke(Problem);
            return;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            PoseFiles.Save(path, JsonSerializer.SerializeToUtf8Bytes(new WrittenFile(1, saved), JsonOptions));
            Problem = shared!.Written();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Problem = $"The presets couldn't be saved: {e.Message}";
            warn?.Invoke(Problem);
        }
    }

    /// <summary>
    /// Copies a file that didn't read whole to the first free name of <c>PartnerPresets.json.bak</c>, <c>.1.bak</c>, <c>.2.bak</c>...,
    /// never over an older backup, so the next save, which writes only what was read, loses nothing; a backup holding the same bytes
    /// already (the same file read again at the next load) is used as it is. The copy's path, or null when it failed. A file gone since needs
    /// none: its own path.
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
            warn?.Invoke($"The saved presets couldn't be backed up: {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// A presets file in Instant Edit's shape (Instant Pose's own, or Instant Edit's <c>partner-presets.json</c>, whose owned assignments are
    /// ignored): the presets that read whole, names trimmed, and how many didn't. Throws when the file can't be read or isn't JSON.
    /// </summary>
    private static (List<PartnerPreset> Read, int Unreadable) ReadFile(string file)
    {
        var read = new List<PartnerPreset>();
        var unreadable = 0;
        foreach (var value in JsonSerializer.Deserialize<SavedFile>(File.ReadAllBytes(file))?.Presets ?? [])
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
