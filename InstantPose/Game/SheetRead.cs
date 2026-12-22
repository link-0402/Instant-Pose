namespace InstantPose.Game;

/// <summary>
/// Game data read once on a task when first asked for (<see cref="NpcSheets"/>, <see cref="PropSheets"/>), so the game doesn't stand still for
/// it. The finished result is published as one; a read that throws gives <paramref name="failed"/>'s instead. Any thread may ask. The dispose
/// stops a read under way and waits for it, so none runs on in an unloaded plugin.
/// </summary>
/// <param name="read">The read, off the framework thread: sheets and files only, no game objects. It ends early once its token is cancelled.</param>
internal sealed class SheetRead<T>(Func<CancellationToken, T> read, Func<Exception, T> failed) : IDisposable where T : class
{
    private static readonly TimeSpan StopWithin = TimeSpan.FromSeconds(2);

    private readonly Lock gate = new();
    private readonly CancellationTokenSource stopping = new();
    private volatile Task<T>? task;

    /// <summary>The result, or null while nothing was asked for or the read still runs.</summary>
    public T? Done => task is { IsCompletedSuccessfully: true } done && !stopping.IsCancellationRequested ? done.Result : null;

    /// <summary>The result, or null while it is read; the first call starts the read.</summary>
    public T? Ask()
    {
        if (task == null)
            lock (gate)
                task ??= Task.Run(Read, stopping.Token);
        return Done;
    }

    private T Read()
    {
        try
        {
            return read(stopping.Token);
        }
        catch (Exception error)
        {
            return failed(error);
        }
    }

    public void Dispose()
    {
        lock (gate)
            stopping.Cancel();
        try
        {
            task?.Wait(StopWithin);
        }
        catch (AggregateException)
        {
            // The read hadn't started: it was cancelled.
        }
    }
}
