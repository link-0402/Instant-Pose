using System.Text.Json;
using System.Text.Json.Nodes;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>
/// The light presets (row 121 of the adoption plan): named <see cref="LightRecord"/>s, the record's name being the preset's, in their own file
/// (<c>{ "Version": 1, "Presets": [records] }</c>), kept as <see cref="PresetFile{T}"/> says. A preset that can't be read, has no usable name or
/// repeats one is skipped. A record is checked as a read checks it (<see cref="LightRecords.Problem"/>) before it is kept, so the file never
/// holds one it can't read back. No game access: the offline tests compile this file.
/// </summary>
/// <param name="folder">The plugin's config folder; null keeps the presets in memory only.</param>
/// <param name="warn">Gets a file that couldn't be read whole (kept as a backup) or written.</param>
internal sealed class LightPresetStore(string? folder, Action<string>? warn = null) : PresetFile<LightRecord>(folder, FileName, "light presets", warn)
{
    public const string FileName = "LightPresets.json";
    public const int Version = 1;
    public const int MaxName = 32;
    public const string NoName = "Enter a preset name.";
    public const string Taken = "Another preset has this name.";
    public const string NoPreset = "That preset doesn't exist.";
    public static readonly string TooLong = $"Preset names can be up to {MaxName} characters.";

    protected override (List<LightRecord> Read, int Skipped) Parse(byte[] file)
    {
        var root = JsonNode.Parse(file) as JsonObject ?? throw new JsonException("the file isn't a JSON object");
        if (root["Presets"] is not JsonArray presets)
            throw new JsonException("it has no Presets list");
        var read = new List<LightRecord>();
        var skipped = 0;
        foreach (var node in presets)
        {
            // A preset keeps no bone link (it keeps its anchor): one in the file is let go.
            if (LightRecords.Read(node, out _) is { } record && NameProblem(record.Name) == null && FindIn(read, record.Name) == null)
                read.Add(record with { Link = null });
            else
                skipped++;
        }
        return (read, skipped);
    }

    protected override byte[] Bytes(List<LightRecord> presets) => JsonSerializer.SerializeToUtf8Bytes(
        new JsonObject { ["Version"] = Version, ["Presets"] = new JsonArray([.. presets.Select(record => (JsonNode)LightRecords.Write(record))]) }, Indented);

    /// <summary>The presets in the order first saved: the saved ones, or the Bridge tool's changes to them until <see cref="DropUnsaved"/>.</summary>
    public IReadOnlyList<LightRecord> Presets => Shown;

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

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private static LightRecord? FindIn(IEnumerable<LightRecord> list, string name) => list.FirstOrDefault(preset => Same(preset.Name, name));
}
