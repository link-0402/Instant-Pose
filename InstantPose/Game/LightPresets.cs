using System.Text.Json;
using System.Text.Json.Nodes;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>
/// The light presets (row 121 of the adoption plan): named <see cref="LightRecord"/>s, the record's name being the preset's, in their own file
/// in the plugin's config folder (<c>{ "Version": 1, "Presets": [records] }</c>), written atomically on every saved change
/// (<see cref="PoseFiles.Save"/>), never in <c>Configuration</c>. As <see cref="CameraPresetStore"/> keeps the camera presets: a change made
/// without <c>persist</c> (the Bridge tool's) goes to a copy that holds until <see cref="DropUnsaved"/> or the next saved change, so a test never
/// writes the file; a file that didn't read whole (not JSON, or a preset that can't be read, has no usable name or repeats one) is copied to the
/// first free of <c>.bak</c>, <c>.1.bak</c>... before anything is written over it, and nothing is written until a copy succeeds
/// (<see cref="Problem"/>). A record is checked as a read checks it (<see cref="LightRecords.Problem"/>) before it is kept, so the file never
/// holds one it can't read back. Without a folder they are kept in memory only. Framework thread only. No game access: the offline tests
/// compile this file.
/// </summary>
internal sealed class LightPresetStore
{
    public const string FileName = "LightPresets.json";
    public const int Version = 1;
    public const int MaxName = 32;
    public const string NoName = "Enter a preset name.";
    public const string Taken = "Another preset has this name.";
    public const string NoPreset = "That preset doesn't exist.";
    public static readonly string TooLong = $"Preset names can be up to {MaxName} characters.";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string? path;
    private readonly SharedFile? shared;
    private readonly Action<string>? warn;
    private List<LightRecord> saved = [];
    private List<LightRecord>? unsaved;
    // The file didn't read whole and isn't backed up yet: nothing is written over it until it is.
    private bool backupOwed;

    /// <param name="folder">The plugin's config folder; null keeps the presets in memory only.</param>
    /// <param name="warn">Gets a file that couldn't be read whole (kept as a backup) or written.</param>
    public LightPresetStore(string? folder, Action<string>? warn = null)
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
            var root = JsonNode.Parse(File.ReadAllBytes(path)) as JsonObject ?? throw new JsonException("the file isn't a JSON object");
            if (root["Presets"] is not JsonArray presets)
                throw new JsonException("it has no Presets list");
            var skipped = 0;
            foreach (var node in presets)
            {
                // A preset keeps no bone link (it keeps its anchor): one in the file is let go.
                if (LightRecords.Read(node, out _) is { } record && NameProblem(record.Name) == null && FindIn(saved, record.Name) == null)
                    saved.Add(record with { Link = null });
                else
                    skipped++;
            }
            if (skipped > 0)
                Unread($"Some light presets couldn't be read and were skipped ({skipped})");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException)
        {
            saved = before;
            Unread($"The light presets couldn't be read ({e.Message})");
        }
    }

    /// <summary>
    /// For the panel: the file that didn't read whole and where its copy is, until the next save writes it; or why the presets aren't being
    /// saved to the file. Null when all is well.
    /// </summary>
    public string? Problem { get; private set; }

    /// <summary>The presets in the order first saved: the saved ones, or the Bridge tool's changes to them until <see cref="DropUnsaved"/>.</summary>
    public IReadOnlyList<LightRecord> Presets => unsaved ?? saved;

    /// <summary>Whether the presets shown are the Bridge tool's unsaved copy.</summary>
    public bool Unsaved => unsaved != null;

    /// <summary>The preset of this name, trimmed, case ignored, or null.</summary>
    public LightRecord? Find(string name) => FindIn(Presets, name);

    /// <summary>Why <paramref name="name"/>, trimmed, can't name a preset (empty or too long), or null.</summary>
    public static string? NameProblem(string? name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        return trimmed.Length == 0 ? NoName : trimmed.Length > MaxName ? TooLong : null;
    }

    /// <summary>
    /// Keeps <paramref name="record"/> under its name, trimmed: a preset of the same name (case ignored) is replaced where it stands, else it goes
    /// last. Refused for a name that can't name a preset or values a read would refuse. Saved to the file with <paramref name="persist"/> (the
    /// unsaved copy dropped), else to the unsaved copy. Why not, or null.
    /// </summary>
    public string? Save(LightRecord record, bool persist = true)
    {
        if (NameProblem(record.Name) is { } why)
            return why;
        if (LightRecords.Problem(record) is { } refused)
            return refused;
        var list = Target(persist);
        var kept = record with { Name = record.Name.Trim(), Link = null };
        var at = list.FindIndex(item => Same(item.Name, kept.Name));
        if (at >= 0)
            list[at] = kept;
        else
            list.Add(kept);
        if (persist)
            Write();
        return null;
    }

    /// <summary>Renames a preset, refused for an empty, too long or taken name (another preset's, case ignored). Why not, or null.</summary>
    public string? Rename(string from, string to, bool persist = true)
    {
        if (NameProblem(to) is { } why)
            return why;
        var list = Target(persist);
        var at = list.FindIndex(item => Same(item.Name, from));
        if (at < 0)
            return NoPreset;
        var name = to.Trim();
        if (list.Where((item, index) => index != at).Any(item => Same(item.Name, name)))
            return Taken;
        list[at] = list[at] with { Name = name };
        if (persist)
            Write();
        return null;
    }

    /// <summary>Deletes a preset by name. Why not, or null.</summary>
    public string? Delete(string name, bool persist = true)
    {
        var list = Target(persist);
        if (list.RemoveAll(item => Same(item.Name, name)) == 0)
            return NoPreset;
        if (persist)
            Write();
        return null;
    }

    /// <summary>Back to the saved presets, dropping the changes made without saving.</summary>
    public void DropUnsaved() => unsaved = null;

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private static LightRecord? FindIn(IEnumerable<LightRecord> list, string name) => list.FirstOrDefault(preset => Same(preset.Name, name));

    /// <summary>The list a change goes to: the saved one with <paramref name="persist"/> (the unsaved copy dropped), else the unsaved copy.</summary>
    private List<LightRecord> Target(bool persist)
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

    /// <summary>Writes the saved presets, unless a file that didn't read whole still can't be backed up.</summary>
    private void Write()
    {
        if (path == null)
            return;
        if (shared!.Blocked)
        {
            Problem = "The light presets weren't saved: another program is using their file. Try again.";
            warn?.Invoke(Problem);
            return;
        }
        if (backupOwed && Backup() == null)
        {
            Problem = "The light presets file couldn't be read or backed up, so changes won't be saved this session.";
            warn?.Invoke(Problem);
            return;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var file = new JsonObject { ["Version"] = Version, ["Presets"] = new JsonArray([.. saved.Select(record => (JsonNode)LightRecords.Write(record))]) };
            PoseFiles.Save(path, JsonSerializer.SerializeToUtf8Bytes(file, JsonOptions));
            Problem = shared!.Written();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Problem = $"The light presets couldn't be saved: {e.Message}";
            warn?.Invoke(Problem);
        }
    }

    /// <summary>
    /// Copies a file that didn't read whole to the first free name of <c>LightPresets.json.bak</c>, <c>.1.bak</c>, <c>.2.bak</c>..., never over
    /// an older backup; a backup holding the same bytes already (the same file read again at the next load) is used as it is. The copy's path,
    /// or null when it failed. A file gone since needs none: its own path. As <see cref="CameraPresetStore"/>'s.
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
            warn?.Invoke($"The saved light presets couldn't be backed up: {e.Message}");
            return null;
        }
    }
}
