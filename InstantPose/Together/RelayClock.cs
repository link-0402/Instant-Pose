namespace InstantPose.Together;

/// <summary>
/// GPose Together's shared clock (together-animation-sync-plan section 1): the relay stamps every forwarded data frame and every ack with
/// <c>seq = max(last + 1, Date.now() * 1000)</c>, its own time in microseconds, and this estimates <c>server = local + offset</c> from those stamps.
/// Each of your own data frames is timed from the moment it goes on the wire to its ack: <c>offset = seq / 1000 - (sent + rtt / 2)</c>, the median
/// of the last <see cref="AckSamples"/> kept (its error is half the round trip's asymmetry). Until one comes, every data frame from another
/// member gives a lower bound (<c>seq / 1000 - received</c>, short of the offset by the frame's way down): the largest of the last
/// <see cref="FrameSamples"/> is taken. Local times are the session's clock, in milliseconds. No game access: the offline tests compile this file.
/// </summary>
internal sealed class RelayClock
{
    public const int AckSamples = 9, FrameSamples = 32;

    /// <summary>How old the newest ack sample may be, in milliseconds, before a client showing another member's animation asks for one.</summary>
    public const long AskAfter = 5000;

    // Each data frame on the wire and not yet answered, by its ref, with when it went.
    private readonly Dictionary<long, long> sent = [];
    private readonly Queue<double> acks = new(), frames = new();

    /// <summary>When the newest ack sample came, on the local clock; null before any.</summary>
    public long? LastAck { get; private set; }

    /// <summary>The newest ack's round trip, in milliseconds; null before any.</summary>
    public long? RoundTrip { get; private set; }

    /// <summary>The ack samples and the frame samples kept.</summary>
    public int Acks => acks.Count;

    public int Frames => frames.Count;

    /// <summary><c>server - local</c> in milliseconds: the ack samples' median, else the frames' largest bound; null before any sample.</summary>
    public double? Offset => acks.Count > 0 ? Median(acks) : frames.Count > 0 ? frames.Max() : null;

    /// <summary>The relay's time now in milliseconds, for the local time <paramref name="local"/>; null before any sample.</summary>
    public double? ServerNow(long local) => Offset is { } offset ? local + offset : null;

    /// <summary>Whether the newest ack sample is older than <see cref="AskAfter"/>, or there is none.</summary>
    public bool Stale(long now) => LastAck is not { } at || now - at >= AskAfter;

    /// <summary>The data frame of <paramref name="reference"/> went on the wire at <paramref name="at"/>.</summary>
    public void Sent(long reference, long at) => sent[reference] = at;

    /// <summary>The relay answered the frame with an error instead: no sample.</summary>
    public void Forget(long reference) => sent.Remove(reference);

    /// <summary>The relay's ack of <paramref name="reference"/>, stamped <paramref name="seq"/>, heard at <paramref name="at"/>.</summary>
    public void Acked(long reference, long seq, long at)
    {
        if (!sent.Remove(reference, out var went) || seq <= 0 || at < went)
            return;
        var trip = at - went;
        Add(acks, seq / 1000.0 - (went + trip / 2.0), AckSamples);
        LastAck = at;
        RoundTrip = trip;
    }

    /// <summary>Another member's data frame, stamped <paramref name="seq"/>, heard at <paramref name="at"/>.</summary>
    public void Heard(long seq, long at)
    {
        if (seq > 0)
            Add(frames, seq / 1000.0 - at, FrameSamples);
    }

    /// <summary>A connection's frames in flight forgotten (a new one numbers its refs from 1 again); the samples stay, the relay's clock being the same.</summary>
    public void Reset() => sent.Clear();

    /// <summary>Everything forgotten: the lobby was left.</summary>
    public void Clear()
    {
        sent.Clear();
        acks.Clear();
        frames.Clear();
        LastAck = RoundTrip = null;
    }

    private static void Add(Queue<double> samples, double sample, int most)
    {
        samples.Enqueue(sample);
        while (samples.Count > most)
            samples.Dequeue();
    }

    private static double Median(IEnumerable<double> samples)
    {
        var sorted = samples.Order().ToArray();
        var middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }
}
