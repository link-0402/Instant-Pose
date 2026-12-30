using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace InstantPose.Game;

internal sealed record MinionOption(string Name, int Priority, Dictionary<string, string> Paths);

/// <summary>Single groups select an index, Multi groups a bit mask. Options stay in the author's order for the picker and scene records.</summary>
internal sealed record MinionGroup(string Name, bool Multi, int Priority, uint Default, MinionOption[] Entries)
{
    public IReadOnlyList<string> Options { get; } = [.. Entries.Select(option => option.Name)];

    public bool Accepts(uint value) => Multi ? Entries.Length == 32 || (value >> Entries.Length) == 0 : value < Entries.Length;

    public IEnumerable<MinionOption> Selected(uint value)
    {
        if (!Accepts(value))
            throw new InvalidDataException($"The option selection for {Name} is invalid.");
        // Multi breaks priority ties in favour of the earlier option.
        return Multi ? Entries.Where((_, i) => (value & (1u << i)) != 0).OrderByDescending(option => option.Priority) : [Entries[value]];
    }
}

/// <summary>
/// A local Penumbra v4 file mod. A model or effect supplies a target, never a texture alone. The catalogue joins those targets to
/// Companion rows. Only the group layout identifies the choices across installations, never a file name or a locally generated GUID.
/// </summary>
internal sealed class MinionMod
{
    private static readonly Regex Target = new(@"^chara/monster/m([0-9]{4})/obj/body/b([0-9]{4})/(?:model/m\1b\2\.mdl|vfx/eff/[^/]+\.avfx)$");
    private readonly Dictionary<string, string> common;
    private readonly string directory;

    public string Name { get; }
    public string Author { get; }
    public string Version { get; }
    public string Schema { get; }
    public IReadOnlyList<(ushort Monster, ushort Body)> Targets { get; }
    public IReadOnlyList<MinionGroup> Groups { get; }

    private MinionMod(string directory, JsonElement root)
    {
        this.directory = directory;
        Name = Text(root, "Name");
        Author = Text(root, "Author");
        Version = Text(root, "Version");
        common = root.TryGetProperty("DefaultData", out var data) ? Paths(data) : [];
        Groups = root.TryGetProperty("Groups", out var groups) ? [.. groups.EnumerateArray().Select(Group)] : [];
        var files = common.Keys.Concat(Groups.SelectMany(group => group.Entries).SelectMany(option => option.Paths.Keys));
        Targets = [.. files.Select(path => Target.Match(path)).Where(match => match.Success)
            .Select(match => (ushort.Parse(match.Groups[1].Value), ushort.Parse(match.Groups[2].Value))).Distinct()];
        var layout = Groups.Select(group => new
        {
            group.Name, group.Multi, group.Priority, Options = group.Entries.Select(option => new { option.Name, option.Priority }),
        });
        Schema = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(layout)));
    }

    /// <summary>Catalogue read, on a worker. Ignore old layouts and mods requiring metadata edits we couldn't reproduce with redirects.</summary>
    public static MinionMod? Read(string directory)
    {
        var file = new FileInfo(Path.Combine(directory, "meta.json"));
        if (!file.Exists || file.Length > McdfFiles.MaxHeaderBytes)
            return null;
        var json = File.ReadAllText(file.FullName);
        if (!json.Contains("monster", StringComparison.OrdinalIgnoreCase))
            return null;
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (Text(root, "FileVersion") != "4" || Text(root, "Name").Length == 0)
            return null;
        try
        {
            var mod = new MinionMod(Path.GetFullPath(directory), root);
            return mod.Targets.Count == 0 ? null : mod;
        }
        catch (NotSupportedException) { return null; }
    }

    /// <summary>Keep shared groups, including dependencies outside the body's folder. Hide a group's controls if all its files serve other bodies.</summary>
    public bool Relevant(int groupIndex, ushort monster, ushort body)
    {
        var prefix = Prefix(monster, body);
        return Groups[groupIndex].Entries.SelectMany(option => option.Paths.Keys).Any(path =>
            path.StartsWith(prefix, StringComparison.Ordinal) || !path.StartsWith("chara/monster/", StringComparison.Ordinal) ||
            !path.Contains("/obj/body/", StringComparison.Ordinal));
    }

    /// <summary>Keep the author's defaults unless this prop is off by default, e.g. a separate "No Install" choice per piece of a set.</summary>
    public uint[] Defaults(ushort monster, ushort body)
    {
        var choices = Groups.Select(group => group.Default).ToArray();
        var prefix = Prefix(monster, body);
        if (!Supplies(common, prefix) && !Groups.SelectMany(group => group.Selected(group.Default)).Any(option => Supplies(option.Paths, prefix)))
        {
            for (var i = 0; i < Groups.Count; i++)
            {
                var group = Groups[i];
                var index = Array.FindIndex(group.Entries, option => Supplies(option.Paths, prefix));
                if (index < 0)
                    continue;
                choices[i] = group.Multi ? choices[i] | (1u << index) : (uint)index;
                break;
            }
        }
        return WithAppearance(monster, body, choices);
    }

    /// <summary>
    /// Some packs put the mesh and its materials in separate groups, both off by default. Search from the winning
    /// mesh's next group so alternating model/colour pairs for the same minion stay together. Never edit a scene's array.
    /// </summary>
    public uint[] WithAppearance(ushort monster, ushort body, uint[] choices)
    {
        if (choices.Length != Groups.Count)
            throw new InvalidDataException("This mod has a different number of option groups.");
        var prefix = Prefix(monster, body);
        var model = $"{prefix}model/m{monster:D4}b{body:D4}.mdl";
        var owner = -1;
        var material = false;
        var texture = false;
        void Observe(Dictionary<string, string> paths)
        {
            foreach (var path in paths.Keys)
                if (path.StartsWith(prefix, StringComparison.Ordinal))
                {
                    material |= path.EndsWith(".mtrl", StringComparison.Ordinal);
                    texture |= path.EndsWith(".tex", StringComparison.Ordinal);
                }
        }

        Observe(common);
        for (var i = 0; i < Groups.Count; i++)
            foreach (var option in Groups[i].Selected(choices[i]))
            {
                Observe(option.Paths);
                if (option.Paths.ContainsKey(model) && (owner < 0 || Groups[i].Priority >= Groups[owner].Priority))
                    owner = i;
            }
        if (owner < 0 && !common.ContainsKey(model))
            return choices;

        var result = choices;
        for (var step = 1; step <= Groups.Count && (!material || !texture); step++)
        {
            var i = (owner + step) % Groups.Count;
            var group = Groups[i];
            if (group.Selected(choices[i]).Any(option => option.Paths.Count > 0))
                continue;
            var index = Array.FindIndex(group.Entries, option => !option.Paths.Keys.Any(path => Target.IsMatch(path)) &&
                option.Paths.Keys.Any(path => path.StartsWith(prefix, StringComparison.Ordinal) &&
                    (!material && path.EndsWith(".mtrl", StringComparison.Ordinal) || !texture && path.EndsWith(".tex", StringComparison.Ordinal))));
            if (index < 0)
                continue;
            if (result == choices)
                result = [.. choices];
            result[i] = group.Multi ? result[i] | (1u << index) : (uint)index;
            Observe(group.Entries[index].Paths);
        }
        return result;
    }

    /// <summary>First mapping wins. Higher priority groups first, later groups first on ties, default data last.</summary>
    public Dictionary<string, string> Resolve(ushort monster, ushort body, uint[] choices, CancellationToken stop = default)
    {
        if (choices.Length != Groups.Count)
            throw new InvalidDataException("This mod has a different number of option groups.");
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var i in Enumerable.Range(0, Groups.Count).Reverse().OrderByDescending(i => Groups[i].Priority))
            foreach (var option in Groups[i].Selected(choices[i]))
                foreach (var pair in option.Paths)
                    paths.TryAdd(pair.Key, pair.Value);
        foreach (var pair in common)
            paths.TryAdd(pair.Key, pair.Value);
        if (!Supplies(paths, Prefix(monster, body)))
            throw new InvalidDataException("These options turn off this minion replacement.");
        var checkedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths.Values)
        {
            stop.ThrowIfCancellationRequested();
            if (!Path.IsPathFullyQualified(path))
                continue; // File swap.
            if (!File.Exists(path))
                throw new InvalidDataException($"The mod is missing {Path.GetFileName(path)}.");
            // A junction or link below the mod could take even an ordinary relative path outside it.
            for (var item = path; item != directory && item != null && checkedPaths.Add(item); item = Path.GetDirectoryName(item))
                if ((File.GetAttributes(item) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("The mod uses a linked file or folder.");
        }
        return paths;
    }

    private static string Prefix(ushort monster, ushort body) => $"chara/monster/m{monster:D4}/obj/body/b{body:D4}/";

    private static bool Supplies(Dictionary<string, string> paths, string prefix) =>
        paths.Keys.Any(path => path.StartsWith(prefix, StringComparison.Ordinal) && Target.IsMatch(path));

    private MinionGroup Group(JsonElement group)
    {
        if (group.TryGetProperty("Condition", out var condition) && condition.ValueKind != JsonValueKind.Null)
            throw new NotSupportedException();
        var multi = Text(group, "Type") switch { "Single" => false, "Multi" => true, _ => throw new NotSupportedException() };
        var entries = group.GetProperty("Options").EnumerateArray().Select(option =>
            new MinionOption(Text(option, "Name"), Priority(option), Paths(option))).ToArray();
        if (entries.Length == 0 || multi && entries.Length > 32)
            throw new NotSupportedException();
        var setting = group.TryGetProperty("DefaultSettings", out var value) ? uint.Parse(value.ToString()) : 0;
        var parsed = new MinionGroup(Text(group, "Name"), multi, Priority(group), setting, entries);
        return parsed.Accepts(setting) ? parsed : throw new InvalidDataException("A default mod option is out of range.");
    }

    private Dictionary<string, string> Paths(JsonElement container)
    {
        if (container.TryGetProperty("Condition", out var condition) && condition.ValueKind != JsonValueKind.Null)
            throw new NotSupportedException();
        if (container.TryGetProperty("Manipulations", out var edits) && edits.GetArrayLength() > 0)
            throw new NotSupportedException();
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        if (container.TryGetProperty("Files", out var files))
            foreach (var pair in files.EnumerateObject())
            {
                var relative = pair.Value.GetString()?.Replace('\\', '/') ?? string.Empty;
                if (relative.Contains(':') || relative.Split('/').Any(part => part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ')))
                    throw new InvalidDataException("A file path in the mod is invalid.");
                var path = Path.GetFullPath(relative, directory);
                if (!McdfFolders.Inside(directory, path))
                    throw new InvalidDataException("A file path leaves the mod folder.");
                paths.TryAdd(GamePath(pair.Name), path);
            }
        if (container.TryGetProperty("FileSwaps", out var swaps))
            foreach (var pair in swaps.EnumerateObject())
                paths.TryAdd(GamePath(pair.Name), GamePath(pair.Value.GetString()));
        return paths;
    }

    private static string GamePath(string? raw) => McdfFiles.GamePathProblem(raw?.Replace('\\', '/'), out var path) == null
        ? path : throw new InvalidDataException("The mod contains an invalid game path.");

    private static int Priority(JsonElement item) => item.TryGetProperty("Priority", out var value) ? int.Parse(value.ToString()) : 0;

    private static string Text(JsonElement item, string key) => item.TryGetProperty(key, out var value) ? value.ToString().Trim() : string.Empty;
}
