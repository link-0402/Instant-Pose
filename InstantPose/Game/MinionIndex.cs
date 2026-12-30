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

internal enum MinionCategory { Environment, Props, AllOnly }

/// <summary>Only explicit choices belong in the picker. The discovery index contains no membership information.</summary>
internal readonly record struct MinionLibrary(HashSet<string> Environments, HashSet<string> Props)
{
    public MinionCategory Category(string key) => Environments.Contains(key) ? MinionCategory.Environment
        : Props.Contains(key) ? MinionCategory.Props : MinionCategory.AllOnly;

    public bool Set(string key, MinionCategory category)
    {
        var changed = category == MinionCategory.Environment ? Environments.Add(key) : Environments.Remove(key);
        changed |= category == MinionCategory.Props ? Props.Add(key) : Props.Remove(key);
        return changed;
    }
}

/// <summary>Checked replacements and their proposed categories, independent of the current search and the scene.</summary>
internal sealed class MinionCategoryBatch
{
    private readonly Dictionary<string, MinionCategory> selected = [];

    public int Count => selected.Count;
    public bool TryGet(string key, out MinionCategory category) => selected.TryGetValue(key, out category);
    public void Set(string key, MinionCategory category) => selected[key] = category;
    public void Remove(string key) => selected.Remove(key);
    public void Clear() => selected.Clear();

    public void Select(string key, MinionLibrary library)
    {
        var current = library.Category(key);
        selected.TryAdd(key, current == MinionCategory.AllOnly ? MinionCategory.Props : current);
    }

    public void SelectMatches(IEnumerable<MinionEntry> matches, MinionLibrary library)
    {
        foreach (var entry in matches)
            Select(entry.Choice.Source.CategoryKey(), library);
    }

    public void SetAll(MinionCategory category)
    {
        foreach (var key in selected.Keys)
            selected[key] = category;
    }

    public void Apply(MinionLibrary library, Action save)
    {
        var changed = false;
        foreach (var (key, category) in selected)
            changed |= library.Set(key, category);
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
