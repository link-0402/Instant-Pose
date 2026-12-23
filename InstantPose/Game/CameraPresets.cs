using System.Text.Json;
using System.Text.Json.Nodes;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>
/// The camera presets (row 109 of the adoption plan): named <see cref="CameraRecord"/>s, the record's name being the preset's, in their own file
/// (<c>{ "Version": 1, "Presets": [records] }</c>), kept as <see cref="PresetFile{T}"/> says. A preset that can't be read, has no usable name or
/// repeats one is skipped. No game access: the offline tests compile this file.
/// </summary>
/// <param name="folder">The plugin's config folder; null keeps the presets in memory only.</param>
/// <param name="warn">Gets a file that couldn't be read whole (kept as a backup) or written.</param>
internal sealed class CameraPresetStore(string? folder, Action<string>? warn = null) : PresetFile<CameraRecord>(folder, FileName, "camera presets", warn)
{
    public const string FileName = "CameraPresets.json";
    public const int Version = 1;
    public const string NoName = "Enter a preset name.";
    public const string Taken = "Another preset has this name.";
    public const string NoPreset = "That preset doesn't exist.";
    public static readonly string TooLong = $"Preset names can be up to {CameraList.MaxName} characters.";

    protected override (List<CameraRecord> Read, int Skipped) Parse(byte[] file)
    {
        var root = JsonNode.Parse(file) as JsonObject ?? throw new JsonException("the file isn't a JSON object");
        if (root["Presets"] is not JsonArray presets)
            throw new JsonException("it has no Presets list");
        var read = new List<CameraRecord>();
        var skipped = 0;
        foreach (var node in presets)
        {
            if (CameraRecords.Read(node, out _) is { } record && NameProblem(record.Name) == null && FindIn(read, record.Name) == null)
                read.Add(record);
            else
                skipped++;
        }
        return (read, skipped);
    }

    protected override byte[] Bytes(List<CameraRecord> presets) => JsonSerializer.SerializeToUtf8Bytes(
        new JsonObject { ["Version"] = Version, ["Presets"] = new JsonArray([.. presets.Select(record => (JsonNode)CameraRecords.Write(record))]) }, Indented);

    /// <summary>The presets in the order first saved: the saved ones, or the Bridge tool's changes to them until <see cref="DropUnsaved"/>.</summary>
    public IReadOnlyList<CameraRecord> Presets => Shown;

    /// <summary>The preset of this name, trimmed, case ignored, or null.</summary>
    public CameraRecord? Find(string name) => FindIn(Presets, name);

    /// <summary>Why <paramref name="name"/>, trimmed, can't name a preset (empty or too long), or null.</summary>
    public static string? NameProblem(string? name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        return trimmed.Length == 0 ? NoName : trimmed.Length > CameraList.MaxName ? TooLong : null;
    }

    /// <summary>
    /// Keeps <paramref name="record"/> under its name, trimmed: a preset of the same name (case ignored) is replaced where it stands, else it goes
    /// last. Saved to the file with <paramref name="persist"/> (the unsaved copy dropped), else to the unsaved copy. Why not, or null.
    /// </summary>
    public string? Save(CameraRecord record, bool persist = true)
    {
        if (NameProblem(record.Name) is { } why)
            return why;
        var list = Target(persist);
        var kept = record with { Name = record.Name.Trim() };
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

    private static CameraRecord? FindIn(IEnumerable<CameraRecord> list, string name) => list.FirstOrDefault(preset => Same(preset.Name, name));
}
