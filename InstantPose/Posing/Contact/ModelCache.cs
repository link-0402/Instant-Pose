using System.Diagnostics;

namespace InstantPose.Posing.Contact;

/// <summary>
/// What a model cache entry is kept by: the file (a mod's disk path or a game path), the attributes and shapes the game enables on it, and for a
/// disk file its length and write time, so an edited mod file is read again.
/// </summary>
internal readonly record struct ModelKey(string File, uint Attributes, uint Shapes, long Length = 0, long Written = 0);

/// <summary>A cached model: the decoded model (null when it couldn't be read, with <see cref="Problem"/> saying why) and what reading and decoding it took.</summary>
internal sealed record CachedModel(ContactModel? Model, double ReadMs, double DecodeMs, string? Problem);

/// <summary>
/// The body surface's decoded models, kept by <see cref="ModelKey"/>: a look's models are read and decoded once, not on every drag. Each entry
/// is read and decoded on the thread pool (so several models decode at once, and never on the caller's thread), and callers asking for an entry
/// that is still loading share its task. A model that can't be read, for whatever reason, is kept as such; the task never faults. Past
/// <paramref name="capacity"/> entries the one used longest ago goes, so gear changes don't pile up while several actors' looks stay kept. Any
/// thread. No game access: the offline tests compile this file.
/// </summary>
/// <param name="read">The file's bytes, null when there is none; called on the thread pool.</param>
internal sealed class ModelCache(Func<string, Task<byte[]?>> read, int capacity = 128)
{
    private readonly Dictionary<ModelKey, (Task<CachedModel> Task, long Used)> entries = [];
    private long clock;
    private int decodes;

    /// <summary>How many models were decoded since the cache was made.</summary>
    public int Decodes => Volatile.Read(ref decodes);

    public int Count
    {
        get { lock (entries) return entries.Count; }
    }

    /// <summary>The entry for <paramref name="key"/>, loading it when it isn't kept; <paramref name="kept"/> says whether it was.</summary>
    public Task<CachedModel> Get(ModelKey key, out bool kept)
    {
        lock (entries)
        {
            if (entries.TryGetValue(key, out var entry))
            {
                entries[key] = (entry.Task, ++clock);
                kept = true;
                return entry.Task;
            }
            while (entries.Count >= Math.Max(1, capacity))
                entries.Remove(entries.MinBy(pair => pair.Value.Used).Key);
            kept = false;
            var task = Task.Run(() => Load(key));
            entries[key] = (task, ++clock);
            return task;
        }
    }

    public void Clear()
    {
        lock (entries)
            entries.Clear();
    }

    private async Task<CachedModel> Load(ModelKey key)
    {
        var watch = Stopwatch.StartNew();
        byte[]? bytes;
        try
        {
            bytes = await read(key.File).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            return new CachedModel(null, watch.Elapsed.TotalMilliseconds, 0, e.Message);
        }
        var readMs = watch.Elapsed.TotalMilliseconds;
        if (bytes == null)
            return new CachedModel(null, readMs, 0, "The file isn't there.");
        watch.Restart();
        try
        {
            var model = ContactModel.From(MdlReader.Read(bytes), key.Attributes, key.Shapes);
            Interlocked.Increment(ref decodes);
            return new CachedModel(model, readMs, watch.Elapsed.TotalMilliseconds, null);
        }
        // Whatever a hostile or broken file throws is kept as a problem, never a faulted task.
        catch (Exception e)
        {
            return new CachedModel(null, readMs, watch.Elapsed.TotalMilliseconds, e.Message);
        }
    }
}
