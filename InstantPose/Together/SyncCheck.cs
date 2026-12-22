using System.Numerics;

namespace InstantPose.Together;

/// <summary>
/// <c>check</c>: what the sender's members should hold now. <paramref name="Actors"/> has a number for each actor of the sender's
/// (<see cref="ActorSums"/>), worked out from the frames sent for it; <paramref name="Scene"/> one for the scene's objects and states, from the
/// controller only. A receiver whose own number differs missed something and asks for it (<see cref="AgainPayload"/>, or a snapshot).
/// <paramref name="Ended"/> are the actors that aren't the sender's any more (GPose ended): no clip, statuses or look of theirs is left.
/// </summary>
internal sealed record CheckPayload(IReadOnlyDictionary<Guid, ulong> Actors, SceneSum? Scene, IReadOnlyList<Guid> Ended) : TogetherPayload
{
    public override string Kind => "check";
}

/// <summary><c>again</c>: a member asks the owner of <paramref name="Actors"/> (sent to them alone) to send all of each once more; its own number differed.</summary>
internal sealed record AgainPayload(IReadOnlyList<Guid> Actors) : TogetherPayload
{
    public override string Kind => "again";
}

/// <summary>
/// The scene in one number: how many live objects and states there are, a sum over each one's id and relay seq, and the newest relay seq the
/// controller had heard when it was worked out (a value past that one had not reached it yet, so nothing can be told from it).
/// </summary>
internal readonly record struct SceneSum(int Count, ulong Sum, long To);

/// <summary>
/// What one member sent for each of its actors, as a number that is the same on every client that got it all: the owner notes each frame as it
/// sends it, a receiver as it takes it, both by the hash of the same decrypted bytes, and the relay keeps the frames in order. A whole pose
/// starts the pose's number afresh and every changed bone after it goes on top, as they do on the actor; the edits of a playing actor take the
/// pose's place, and a pose theirs. The playback, the model transform, the status effects and the look count as last sent; a stop, no status and
/// a look withdrawn count as nothing, so a member who came after them agrees with one who heard them. A frame lost anywhere (refused by the
/// relay, dropped before a hello or in a conflict of two characters) leaves two numbers that differ. No game access: the offline tests compile
/// this file.
/// </summary>
internal sealed class ActorSums
{
    private const ulong Offset = 14695981039346656037, Prime = 1099511628211;

    private sealed class Parts
    {
        public ulong Pose, Offsets, Anim, Model, Status, Look;

        /// <summary>A split's part came whose last hasn't: the next part goes on top of it, whole pose or not.</summary>
        public bool PoseOpen, OffsetsOpen;

        /// <summary>A clip, statuses or a look was there at some time: what an actor no longer its owner's has none of.</summary>
        public bool Worn;
    }

    private readonly Dictionary<Guid, Parts> actors = [];

    /// <summary>The hash of a payload's bytes (FNV-1a, 64 bits): the same on every client.</summary>
    public static ulong Hash(ReadOnlySpan<byte> bytes)
    {
        var hash = Offset;
        foreach (var value in bytes)
            hash = (hash ^ value) * Prime;
        return hash;
    }

    /// <summary>Two numbers as one, their order counted; nothing with nothing is still nothing (0).</summary>
    public static ulong Mix(ulong first, ulong second) => (BitOperations.RotateLeft(first, 23) ^ second) * Prime;

    /// <summary>Whether the payload is one that counts: a change of one actor.</summary>
    public static bool Counts(TogetherPayload payload) =>
        payload is PosePayload or OffsetsPayload or AnimPayload or ModelPayload or StatusPayload or LookPayload;

    /// <summary>A payload sent or taken, by its bytes' <see cref="Hash"/>; one that isn't an actor's is left out.</summary>
    public void Note(TogetherPayload payload, ulong hash)
    {
        switch (payload)
        {
            case PosePayload pose:
            {
                var parts = For(pose.Actor);
                if (pose.Full && !parts.PoseOpen)
                    parts.Pose = 0;
                parts.Pose = Mix(parts.Pose, hash);
                parts.PoseOpen = pose.More;
                // Absolute poses go out only while it plays nothing (RemoteAnims.Posed takes one for a lost stop).
                parts.Offsets = parts.Anim = 0;
                parts.OffsetsOpen = false;
                break;
            }
            case OffsetsPayload offsets:
            {
                var parts = For(offsets.Actor);
                if (!parts.OffsetsOpen)
                    parts.Offsets = 0;
                parts.Offsets = Mix(parts.Offsets, hash);
                parts.OffsetsOpen = !offsets.End;
                parts.Pose = 0;
                parts.PoseOpen = false;
                break;
            }
            case AnimPayload anim:
                For(anim.Actor).Anim = anim.Playing ? hash : 0;
                For(anim.Actor).Worn |= anim.Playing;
                break;
            case ModelPayload model:
                For(model.Actor).Model = hash;
                break;
            case StatusPayload status:
                For(status.Actor).Status = status.Ids.Count > 0 ? hash : 0;
                For(status.Actor).Worn |= status.Ids.Count > 0;
                break;
            case LookPayload look:
                For(look.Actor).Look = look.Look != null ? hash : 0;
                For(look.Actor).Worn |= look.Look != null;
                break;
        }
    }

    /// <summary>The actor's number, 0 when nothing of it is held.</summary>
    public ulong Of(Guid id) => actors.TryGetValue(id, out var parts)
        ? Mix(Mix(Mix(Mix(Mix(Mix(0, parts.Pose), parts.Offsets), parts.Anim), parts.Model), parts.Status), parts.Look)
        : 0;

    /// <summary>Whether anything was ever noted for the actor.</summary>
    public bool Has(Guid id) => actors.ContainsKey(id);

    /// <summary>The actors that had a clip, statuses or a look and have none of it now.</summary>
    public IEnumerable<Guid> Ended => actors.Where(actor => actor.Value is { Worn: true, Anim: 0, Status: 0, Look: 0 }).Select(actor => actor.Key);

    /// <summary>The actor has no clip, statuses or look any more; whether it had one still, and whether that was a look.</summary>
    public bool End(Guid id, out bool look)
    {
        look = false;
        if (!actors.TryGetValue(id, out var parts) || (parts.Anim | parts.Status | parts.Look) == 0)
            return false;
        look = parts.Look != 0;
        parts.Anim = parts.Status = parts.Look = 0;
        return true;
    }

    /// <summary>All of the actor was asked for: its next pose and edits start afresh, the rest of a split that was coming not awaited.</summary>
    public void Restart(Guid id)
    {
        if (actors.TryGetValue(id, out var parts))
            parts.PoseOpen = parts.OffsetsOpen = false;
    }

    /// <summary>What was noted for the actor is forgotten (what was applied for it was dropped).</summary>
    public void Forget(Guid id) => actors.Remove(id);

    public void Clear() => actors.Clear();

    private Parts For(Guid id)
    {
        if (!actors.TryGetValue(id, out var parts))
            actors[id] = parts = new Parts();
        return parts;
    }
}
