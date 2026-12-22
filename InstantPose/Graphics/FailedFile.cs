namespace InstantPose.Graphics;

/// <summary>
/// The file a GPU cache last failed to load, by path, write time and length, so a selected file that can't be used isn't read again every frame.
/// Content that can't be used is refused until the file changes; a failure that can pass by itself (a file locked or still being copied) is
/// tried again every <see cref="RetryEvery"/>.
/// </summary>
internal sealed class FailedFile(Func<long>? clock)
{
    /// <summary>Milliseconds between two tries of a file that failed for a reason that can pass.</summary>
    public const long RetryEvery = 1000;

    private readonly Func<long> clock = clock ?? (() => Environment.TickCount64);
    private string? path;
    private long mtimeTicks;
    private long length;
    private long? retryAt;

    public void Set(string file, long mtime, long bytes, bool retry)
    {
        path = file;
        mtimeTicks = mtime;
        length = bytes;
        retryAt = retry ? clock() + RetryEvery : null;
    }

    /// <summary>Whether the file failed as it is now and isn't due for another try.</summary>
    public bool Refuses(string file, long mtime, long bytes) =>
        string.Equals(path, file, StringComparison.OrdinalIgnoreCase) && mtimeTicks == mtime && length == bytes && !(clock() >= retryAt);

    public void Clear() => path = null;
}
