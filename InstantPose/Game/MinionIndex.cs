using System.Text.Json;
using System.Text.Json.Serialization;
using InstantPose.Posing;

namespace InstantPose.Game;

internal sealed record MinionEntry(MinionChoice Choice, string Name)
{
    [JsonIgnore]
    public string Label => $"{Choice.Source.Name} · {Name}";

    public bool Matches(string search) => search.Length == 0 || Label.Contains(search, StringComparison.OrdinalIgnoreCase) ||
        Choice.Source.Author.Contains(search, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Checked replacements and their proposed categories, independent of the current search and the scene.</summary>
internal sealed class MinionCategoryBatch
{
    private readonly Dictionary<string, bool> selected = [];

    public int Count => selected.Count;
    public bool TryGet(string key, out bool environment) => selected.TryGetValue(key, out environment);
    public void Set(string key, bool environment) => selected[key] = environment;
    public void Remove(string key) => selected.Remove(key);
    public void Clear() => selected.Clear();

    public void SelectMatches(IEnumerable<MinionEntry> matches, HashSet<string> environments)
    {
        foreach (var entry in matches)
        {
            var key = entry.Choice.Source.CategoryKey();
            selected.TryAdd(key, environments.Contains(key));
        }
    }

    public void SetAll(bool environment)
    {
        foreach (var key in selected.Keys)
            selected[key] = environment;
    }

    public void Apply(HashSet<string> environments, Action save)
    {
        var changed = false;
        foreach (var (key, environment) in selected)
            changed |= environment ? environments.Add(key) : environments.Remove(key);
        if (changed)
            save();
        Clear();
    }
}

/// <summary>
/// The two category tabs can only read the last completed list. Even on a cold start, a missing or damaged file
/// leaves them empty until the user chooses All. Placement always checks the installed mod again.
/// </summary>
internal sealed class MinionIndex(string folder, Action<string> warn) : IDisposable
{
    private readonly string path = Path.Combine(folder, "MinionIndex.json");
    private SheetRead<MinionEntry[]>? saved;
    private volatile MinionEntry[]? latest;

    public IReadOnlyList<MinionEntry>? Saved => latest ?? (saved ??= new SheetRead<MinionEntry[]>(Read, error =>
    {
        warn($"Couldn't read the minion list. Open All to rebuild it. {error.Message}");
        return [];
    })).Ask();

    private MinionEntry[] Read(CancellationToken stop)
    {
        if (stop.IsCancellationRequested || !File.Exists(path))
            return [];
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var entries = JsonSerializer.Deserialize<MinionEntry[]>(stream);
        return entries?.Where(entry => entry is { Name.Length: > 0, Choice: not null } && entry.Choice.Valid()).ToArray() ?? [];
    }

    /// <summary>Called on the discovery worker. A cancelled traversal must never replace a complete list.</summary>
    public void Publish(MinionEntry[] entries, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        latest = entries;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            PoseFiles.Save(path, JsonSerializer.SerializeToUtf8Bytes(entries));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            warn($"Couldn't save the minion list for next time. {error.Message}");
        }
    }

    public void Dispose() => saved?.Dispose();
}
