using System.Diagnostics;
using Dalamud.Plugin.Services;

namespace InstantPose.Game;

internal enum HookState
{
    /// <summary>Not created yet.</summary>
    Pending,

    /// <summary>Made at its address but not turned on: the game's function runs as ever.</summary>
    Off,

    Installed,

    /// <summary>The address wasn't found or the hook couldn't be made; the feature is off.</summary>
    Unavailable,

    Disposed,
}

/// <summary>
/// One hook's state and what its detour saw: calls per frame, the calling thread and the last call's time.
/// Detours call <see cref="Record"/> from whatever thread the game runs them on; the framework tick calls
/// <see cref="Roll"/> once per frame. Errors in a detour are logged at most once every few seconds.
/// </summary>
internal sealed class HookStatus(string name, string source)
{
    private static readonly long ErrorLogInterval = Stopwatch.Frequency * 10;

    private long callsSinceTick;
    private long totalCalls;
    private long offThreadCalls;
    private int lastThreadId;
    private long lastCallTimestamp;
    private long lastErrorLog;
    private int suppressedErrors;
    private readonly Lock errorGate = new();
    private (HookState, int, int, bool, bool) shown = (HookState.Pending, -1, 0, false, false);

    /// <summary>The framework thread's managed id, set by the tick; 0 until the first tick.</summary>
    public static volatile int FrameworkThreadId;

    public string Name { get; } = name;

    /// <summary>Where the address comes from: a signature or a FFXIVClientStructs member.</summary>
    public string Source { get; } = source;

    public HookState State { get; private set; }

    /// <summary>Why the hook is unavailable, or the last error its detour hit.</summary>
    public string? Reason { get; private set; }

    /// <summary>The hooked address relative to the game module, for comparing with a scan.</summary>
    public nint Offset { get; private set; }

    public long TotalCalls => Interlocked.Read(ref totalCalls);

    /// <summary>Calls between the last two framework ticks.</summary>
    public int CallsLastFrame { get; private set; }

    public int MaxCallsPerFrame { get; private set; }

    /// <summary>Calls made off the framework thread.</summary>
    public long OffThreadCalls => Interlocked.Read(ref offThreadCalls);

    public int LastThreadId => Volatile.Read(ref lastThreadId);

    public bool LastCallOnFrameworkThread => LastThreadId != 0 && LastThreadId == FrameworkThreadId;

    /// <summary>Seconds since the last call, or null before the first.</summary>
    public double? SecondsSinceLastCall
    {
        get
        {
            var last = Interlocked.Read(ref lastCallTimestamp);
            return last == 0 ? null : (double)(Stopwatch.GetTimestamp() - last) / Stopwatch.Frequency;
        }
    }

    public long ErrorCount { get; private set; }

    /// <summary>One line for the debug view, remade only when what it shows changes.</summary>
    public string Summary { get; private set; } = "pending";

    /// <summary>The hook is made at <paramref name="offset"/> and left off.</summary>
    public void MarkMade(nint offset)
    {
        State = HookState.Off;
        Offset = offset;
        Reason = null;
        UpdateSummary(true);
    }

    public void MarkInstalled(nint offset)
    {
        State = HookState.Installed;
        Offset = offset;
        Reason = null;
        UpdateSummary(true);
    }

    public void MarkUnavailable(string reason)
    {
        State = HookState.Unavailable;
        Reason = reason;
        UpdateSummary(true);
    }

    public void MarkDisposed()
    {
        if (State is HookState.Installed or HookState.Off)
            State = HookState.Disposed;
        UpdateSummary(true);
    }

    /// <summary>Called by the detour on every call. Lock-free; safe on any thread.</summary>
    public void Record()
    {
        Interlocked.Increment(ref callsSinceTick);
        Interlocked.Increment(ref totalCalls);
        var thread = Environment.CurrentManagedThreadId;
        Volatile.Write(ref lastThreadId, thread);
        var framework = FrameworkThreadId;
        if (framework != 0 && thread != framework)
            Interlocked.Increment(ref offThreadCalls);
        Interlocked.Exchange(ref lastCallTimestamp, Stopwatch.GetTimestamp());
    }

    /// <summary>Called once per framework tick: the calls since the last tick become this frame's count.</summary>
    public void Roll()
    {
        CallsLastFrame = (int)Math.Min(int.MaxValue, Interlocked.Exchange(ref callsSinceTick, 0));
        if (CallsLastFrame > MaxCallsPerFrame)
            MaxCallsPerFrame = CallsLastFrame;
        UpdateSummary(false);
    }

    /// <summary>Logs a detour's error, at most once every ten seconds with a count of the ones held back.</summary>
    public void Fail(Exception error, IPluginLog log)
    {
        int held;
        lock (errorGate)
        {
            ErrorCount++;
            Reason = error.Message;
            var now = Stopwatch.GetTimestamp();
            if (lastErrorLog != 0 && now - lastErrorLog < ErrorLogInterval)
            {
                suppressedErrors++;
                return;
            }
            held = suppressedErrors;
            lastErrorLog = now;
            suppressedErrors = 0;
        }
        log.Error(error, $"{Name} detour failed ({held} more errors held back since the last report).");
    }

    private void UpdateSummary(bool force)
    {
        var onFramework = LastCallOnFrameworkThread;
        var called = TotalCalls > 0;
        var key = (State, CallsLastFrame, MaxCallsPerFrame, called, onFramework);
        if (!force && key == shown)
            return;
        shown = key;
        Summary = State switch
        {
            HookState.Pending => "pending",
            HookState.Off => $"made at +0x{Offset:X}, off",
            HookState.Unavailable => $"unavailable: {Reason}",
            HookState.Disposed => "disposed",
            _ when !called => "installed, no calls yet",
            _ => $"{CallsLastFrame}/frame (max {MaxCallsPerFrame}), {(onFramework ? "framework thread" : $"thread {LastThreadId}")}",
        };
    }
}
