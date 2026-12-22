using System.Text.Json;
using System.Text.Json.Nodes;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>A named <see cref="EnvironmentRecord"/>, with the height fog on when it was saved (null: none): one environment preset.</summary>
internal sealed record EnvironmentPreset(string Name, EnvironmentRecord Record, HeightFogSettings? Fog = null);

/// <summary>
/// The environment presets: named <see cref="EnvironmentRecord"/>s in their own file in the plugin's config folder
/// (<c>{ "Version": 1, "Presets": [{ "Name", "Environment": record, "Fog": fog }] }</c>, Fog only for a preset with the fog on, as
/// <see cref="PostFxRecords.WriteHeightFog"/> writes it; older files have none), kept exactly as <see cref="LightPresetStore"/> keeps the light
/// presets: written atomically on every saved change (<see cref="PoseFiles.Save"/>); a change made without <c>persist</c> (the Bridge tool's)
/// goes to a copy that holds until <see cref="DropUnsaved"/> or the next saved change, so a test never writes the file; a file that didn't read
/// whole is copied to the first free of <c>.bak</c>, <c>.1.bak</c>... before anything is written over it (<see cref="Problem"/>). A preset that
/// holds nothing (no part of the environment, no fog), or that a read would refuse (<see cref="EnvironmentRecords.Problem"/>), is never kept. Beside them, read-only and apart (a
/// name may be in both), the built-in list embedded as <c>Resources/Data/EnvironmentPresets.json</c> in the same format. Applying one replaces
/// the environment (<see cref="Apply"/>). Without a folder they are kept in memory only. Framework thread only. No game access: the offline
/// tests compile this file.
/// </summary>
internal sealed class EnvironmentPresetStore
{
    public const string FileName = "EnvironmentPresets.json";
    public const string BuiltInResource = "InstantPose.Data.EnvironmentPresets.json";
    public const int Version = 1;
    public const int MaxName = 32;
    public const string NoName = "Enter a preset name.";
    public const string Taken = "Another preset has this name.";
    public const string NoPreset = "That preset doesn't exist.";
    public const string Empty = "Lock the time or weather, freeze the water, override a section or turn on the fog first.";
    public static readonly string TooLong = $"Preset names can be up to {MaxName} characters.";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string? path;
    private readonly SharedFile? shared;
    private readonly Action<string>? warn;
    private List<EnvironmentPreset> saved = [];
    private List<EnvironmentPreset>? unsaved;
    // The file didn't read whole and isn't backed up yet: nothing is written over it until it is.
    private bool backupOwed;

    /// <param name="folder">The plugin's config folder; null keeps the presets in memory only.</param>
    /// <param name="builtIn">The built-in presets (<see cref="LoadBuiltIn"/>), shown before the user's and never changed.</param>
    /// <param name="warn">Gets a file that couldn't be read whole (kept as a backup) or written.</param>
    public EnvironmentPresetStore(string? folder, IReadOnlyList<EnvironmentPreset> builtIn, Action<string>? warn = null)
    {
        BuiltIn = builtIn;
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
            saved = ReadList(JsonNode.Parse(File.ReadAllBytes(path)), out var skipped);
            if (skipped > 0)
                Unread($"Some environment presets couldn't be read and were skipped ({skipped})");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException)
        {
            saved = before;
            Unread($"The environment presets couldn't be read ({e.Message})");
        }
    }

    /// <summary>
    /// For the panel: the file that didn't read whole and where its copy is, until the next save writes it; or why the presets aren't being
    /// saved to the file. Null when all is well.
    /// </summary>
    public string? Problem { get; private set; }

    /// <summary>The built-in presets, read-only.</summary>
    public IReadOnlyList<EnvironmentPreset> BuiltIn { get; }

    /// <summary>The user's presets in the order first saved: the saved ones, or the Bridge tool's changes to them until <see cref="DropUnsaved"/>.</summary>
    public IReadOnlyList<EnvironmentPreset> Presets => unsaved ?? saved;

    /// <summary>Whether the presets shown are the Bridge tool's unsaved copy.</summary>
    public bool Unsaved => unsaved != null;

    /// <summary>The user's preset of this name, trimmed, case ignored, or null.</summary>
    public EnvironmentPreset? Find(string name) => FindIn(Presets, name);

    /// <summary>The built-in preset of this name, trimmed, case ignored, or null.</summary>
    public EnvironmentPreset? FindBuiltIn(string name) => FindIn(BuiltIn, name);

    /// <summary>Why <paramref name="name"/>, trimmed, can't name a preset (empty or too long), or null.</summary>
    public static string? NameProblem(string? name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        return trimmed.Length == 0 ? NoName : trimmed.Length > MaxName ? TooLong : null;
    }

    /// <summary>
    /// Keeps <paramref name="record"/>, and <paramref name="fog"/> when it is on (sanitized, its debug view not kept), under <paramref name="name"/>,
    /// trimmed: a preset of the same name (case ignored) is replaced where it stands, else it goes last. Refused for a name that can't name a
    /// preset, a preset that holds nothing or one a read would refuse. Saved to the file with <paramref name="persist"/> (the unsaved copy
    /// dropped), else to the unsaved copy. Why not, or null.
    /// </summary>
    public string? Save(string name, EnvironmentRecord record, bool persist = true, HeightFogSettings? fog = null)
    {
        if (NameProblem(name) is { } why)
            return why;
        var keptFog = fog is { Enabled: true } on ? on.Sanitize() with { DebugView = HeightFogDebugView.Final } : null;
        if (!record.HoldsAnything && keptFog == null)
            return Empty;
        if (EnvironmentRecords.Problem(record) is { } refused)
            return $"Couldn't save the environment: {refused}";
        var list = Target(persist);
        var kept = new EnvironmentPreset(name.Trim(), record, keptFog);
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

    /// <summary>
    /// Applies <paramref name="record"/> as a preset: it replaces the environment. First every part the record lacks is released (each section
    /// switched on that it doesn't list, the time and weather locks when it holds no time or weather, the water freeze when its water isn't
    /// frozen; the house and the festivals are left alone), then the record is applied (<see cref="EnvironmentRecords.Apply"/>). A part the
    /// record holds but the zone refuses keeps its note, and whatever held that part before stays; a release that couldn't write back adds a
    /// note. A record that isn't sound, holds nothing, or outside GPose: nothing is released or set, as the record's own apply refuses.
    /// </summary>
    public static EnvironmentApplied Apply(EnvironmentRecord record, bool gposing, WorldLocks locks, WorldSectionEdits sections, WorldWaterHousing water, string reason)
    {
        if (EnvironmentRecords.Problem(record) != null || !record.HoldsAnything || !gposing)
            return EnvironmentRecords.Apply(record, gposing, locks, sections, water);
        var held = record.Sections.Aggregate(WorldParts.None, (parts, section) => parts | section.Section);
        var dropped = WorldParts.None;
        var off = sections.On & ~held;
        if (off != WorldParts.None)
            dropped |= sections.Release(off, reason).Dropped;
        if (record.Time == null && locks.TimeLocked)
            dropped |= locks.ReleaseTime(reason).Dropped;
        if (record.Weather == null && locks.WeatherLocked)
            dropped |= locks.ReleaseWeather(reason).Dropped;
        if (!record.WaterFrozen && water.WaterFrozen)
            dropped |= water.Unfreeze(reason).Dropped;
        var applied = EnvironmentRecords.Apply(record, gposing, locks, sections, water);
        return dropped == WorldParts.None ? applied : applied with { Notes = [$"Couldn't restore {EnvFields.Titles(dropped)}.", .. applied.Notes] };
    }

    /// <summary>
    /// The fog a preset leaves: its own (<paramref name="preset"/>) with the debug view held here, or, for a preset without fog (the built-in
    /// ones, older ones), the fog held now, untouched.
    /// </summary>
    public static HeightFogSettings FogAfter(HeightFogSettings? preset, HeightFogSettings current) =>
        preset is { Enabled: true } fog ? fog.Sanitize() with { DebugView = current.DebugView } : current;

    /// <summary>
    /// A whole preset applied: its environment as <see cref="Apply(EnvironmentRecord, bool, WorldLocks, WorldSectionEdits, WorldWaterHousing, string)"/>
    /// does, then in GPose its fog through <paramref name="setFog"/> (<see cref="FogAfter"/> over <paramref name="fogNow"/>) when it has one. A
    /// preset of the fog alone leaves the environment as it is: nothing released, nothing set, no note.
    /// </summary>
    public static EnvironmentApplied Apply(EnvironmentPreset preset, bool gposing, WorldLocks locks, WorldSectionEdits sections, WorldWaterHousing water, string reason,
        HeightFogSettings fogNow, Action<HeightFogSettings> setFog)
    {
        var applied = preset.Record.HoldsAnything || preset.Fog == null
            ? Apply(preset.Record, gposing, locks, sections, water, reason)
            : new EnvironmentApplied(WorldParts.None, gposing ? [] : [EnvironmentRecords.NotGPosing]);
        if (gposing && preset.Fog != null)
            setFog(FogAfter(preset.Fog, fogNow));
        return applied;
    }

    /// <summary>The built-in presets embedded in the assembly that compiled this file; none, with a warning, when they can't be read.</summary>
    public static IReadOnlyList<EnvironmentPreset> LoadBuiltIn(Action<string>? warn = null)
    {
        try
        {
            using var stream = typeof(EnvironmentPresetStore).Assembly.GetManifestResourceStream(BuiltInResource)
                               ?? throw new InvalidOperationException($"the resource {BuiltInResource} is missing");
            // The reader drops a byte order mark.
            using var reader = new StreamReader(stream);
            var list = ParseBuiltIn(reader.ReadToEnd(), out var skipped);
            if (skipped > 0)
                warn?.Invoke($"Some built-in environment presets couldn't be read and were skipped ({skipped}).");
            return list;
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidOperationException or ArgumentException)
        {
            warn?.Invoke($"The built-in environment presets couldn't be read: {e.Message}");
            return [];
        }
    }

    /// <summary>The presets in a built-in list's text (the file's format), and how many were skipped; throws when it isn't such a list.</summary>
    public static List<EnvironmentPreset> ParseBuiltIn(string json, out int skipped) => ReadList(JsonNode.Parse(json), out skipped);

    /// <summary>
    /// The presets of a file's root; one that can't be read (its fog included), holds nothing, has no usable name or repeats one (case ignored)
    /// is skipped and counted. Throws a <see cref="JsonException"/> when the root isn't an object with a Presets list.
    /// </summary>
    private static List<EnvironmentPreset> ReadList(JsonNode? node, out int skipped)
    {
        var root = node as JsonObject ?? throw new JsonException("the file isn't a JSON object");
        if (root["Presets"] is not JsonArray presets)
            throw new JsonException("it has no Presets list");
        var list = new List<EnvironmentPreset>();
        skipped = 0;
        foreach (var item in presets)
        {
            if (item is JsonObject entry && entry["Name"] is JsonValue value && value.TryGetValue<string>(out var name) && NameProblem(name) == null &&
                FindIn(list, name) == null && EnvironmentRecords.Read(entry["Environment"], out _) is { } record && FogOf(entry, out var fog) &&
                (record.HoldsAnything || fog != null))
                list.Add(new EnvironmentPreset(name.Trim(), record, fog));
            else
                skipped++;
        }
        return list;
    }

    /// <summary>An entry's fog: none (no Fog, or null), the one it holds when on, or false when it can't be read.</summary>
    private static bool FogOf(JsonObject entry, out HeightFogSettings? fog)
    {
        fog = null;
        if (entry["Fog"] is not { } node)
            return true;
        if (node is not JsonObject block || PostFxRecords.ReadHeightFog(block, out _) is not { } read)
            return false;
        fog = read.Enabled ? read with { DebugView = HeightFogDebugView.Final } : null;
        return true;
    }

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private static EnvironmentPreset? FindIn(IEnumerable<EnvironmentPreset> list, string name) => list.FirstOrDefault(preset => Same(preset.Name, name));

    /// <summary>The list a change goes to: the saved one with <paramref name="persist"/> (the unsaved copy dropped), else the unsaved copy.</summary>
    private List<EnvironmentPreset> Target(bool persist)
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
            Problem = "The environment presets weren't saved: another program is using their file. Try again.";
            warn?.Invoke(Problem);
            return;
        }
        if (backupOwed && Backup() == null)
        {
            Problem = "The environment presets file couldn't be read or backed up, so changes won't be saved this session.";
            warn?.Invoke(Problem);
            return;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var file = new JsonObject
            {
                ["Version"] = Version,
                ["Presets"] = new JsonArray([.. saved.Select(preset => (JsonNode)Entry(preset))]),
            };
            PoseFiles.Save(path, JsonSerializer.SerializeToUtf8Bytes(file, JsonOptions));
            Problem = shared!.Written();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Problem = $"The environment presets couldn't be saved: {e.Message}";
            warn?.Invoke(Problem);
        }
    }

    /// <summary>A preset's entry in the file: its name, its environment and, only when it has one, its fog.</summary>
    private static JsonObject Entry(EnvironmentPreset preset)
    {
        var entry = new JsonObject { ["Name"] = preset.Name, ["Environment"] = EnvironmentRecords.Write(preset.Record) };
        if (preset.Fog is { } fog)
            entry["Fog"] = PostFxRecords.WriteHeightFog(fog);
        return entry;
    }

    /// <summary>
    /// Copies a file that didn't read whole to the first free name of <c>EnvironmentPresets.json.bak</c>, <c>.1.bak</c>, <c>.2.bak</c>..., never
    /// over an older backup; a backup holding the same bytes already is used as it is. The copy's path, or null when it failed. A file gone
    /// since needs none: its own path. As <see cref="LightPresetStore"/>'s.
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
            warn?.Invoke($"The saved environment presets couldn't be backed up: {e.Message}");
            return null;
        }
    }
}
