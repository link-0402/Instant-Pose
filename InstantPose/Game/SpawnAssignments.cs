using System.Text.Json;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>
/// The Penumbra assignments our spawns made, by spawn name, as Instant Edit's <c>PartnerPresetStore.OwnsAssignment</c> keeps them: the
/// collection we set and the one the name had before (null for none). Penumbra saves an individual assignment by name, so one left behind
/// (the actor deleted behind our back, Penumbra away at the delete, a crash) outlives the plugin; kept here, the next spawn of the name
/// knows it as ours rather than the user's. Its own file in the plugin's config folder, written atomically on every change, never in
/// <c>Configuration</c>, whose saves a Bridge test holds back. Without a folder it is kept in memory only. Framework thread only.
/// </summary>
internal sealed class SpawnAssignments
{
    public const string FileName = "SpawnAssignments.json";

    private sealed record Entry(string Name, Guid Set, Guid? Previous);

    private sealed record SavedFile(int Version, List<Entry>? Assignments);

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string? path;
    private readonly Action<string>? warn;
    private readonly Dictionary<string, Entry> owned = new(StringComparer.OrdinalIgnoreCase);
    // The names whose change isn't in the file yet: one that couldn't be written goes with the next.
    private readonly HashSet<string> owed = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="folder">The plugin's config folder; null keeps them in memory only.</param>
    /// <param name="warn">Gets a file that couldn't be read (kept as .bak) or written.</param>
    public SpawnAssignments(string? folder, Action<string>? warn = null)
    {
        this.warn = warn;
        if (folder == null)
            return;
        path = Path.Combine(folder, FileName);
        if (!File.Exists(path))
            return;
        try
        {
            foreach (var entry in Read(path))
                owned[entry.Name] = entry;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            owned.Clear();
            warn?.Invoke($"The spawns' Penumbra assignments couldn't be read ({e.Message}); the file is kept as {FileName}.bak.");
            try { File.Copy(path, path + ".bak", true); }
            catch (Exception copy) when (copy is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>The names whose assignment is ours, sorted.</summary>
    public IReadOnlyList<string> Names => [.. owned.Keys.Order(StringComparer.OrdinalIgnoreCase)];

    /// <summary>The assignment our spawn of this name made: the collection set and the name's one before; null when it isn't ours.</summary>
    public (Guid Set, Guid? Previous)? Owned(string name) => owned.TryGetValue(name, out var entry) ? (entry.Set, entry.Previous) : null;

    public void Own(string name, Guid set, Guid? previous)
    {
        owned[name] = new Entry(name, set, previous);
        Write(name);
    }

    public void Forget(string name)
    {
        if (owned.Remove(name))
            Write(name);
    }

    private static IEnumerable<Entry> Read(string path) =>
        (JsonSerializer.Deserialize<SavedFile>(File.ReadAllText(path))?.Assignments ?? []).Where(entry => entry is { Name.Length: > 0 });

    /// <summary>Writes the change to <paramref name="name"/> into what the file holds now: another game client keeps its spawns' in it too.</summary>
    private void Write(string name)
    {
        if (path == null)
            return;
        owed.Add(name);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var all = new Dictionary<string, Entry>(owned, StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(path))
                {
                    all.Clear();
                    foreach (var there in Read(path))
                        all[there.Name] = there;
                    foreach (var changed in owed)
                    {
                        all.Remove(changed);
                        if (owned.TryGetValue(changed, out var entry))
                            all[changed] = entry;
                    }
                }
            }
            catch (Exception e) when (e is JsonException or NotSupportedException)
            {
                all = new Dictionary<string, Entry>(owned, StringComparer.OrdinalIgnoreCase);
            }
            var file = new SavedFile(1, [.. all.Values.OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)]);
            PoseFiles.Save(path, JsonSerializer.SerializeToUtf8Bytes(file, JsonOptions));
            owed.Clear();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            warn?.Invoke($"The spawns' Penumbra assignments couldn't be saved: {e.Message}");
        }
    }
}
