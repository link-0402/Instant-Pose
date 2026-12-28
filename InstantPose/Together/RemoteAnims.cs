using InstantPose.Posing;

namespace InstantPose.Together;

/// <summary>A clip's time on a local actor: seconds into it, its length in seconds, and whether it loops.</summary>
internal readonly record struct AnimClip(float Time, float Duration, bool Loop);

/// <summary>Where another player's animation plays on a local actor (the game's Animation window player, or a test's). Framework thread only.</summary>
internal interface IRemoteAnimTarget
{
    /// <summary>Plays the timeline on the actor, unfreezing it: done, put off (the game's list not read yet), or refused with why.</summary>
    ApplyResult Play(int objectIndex, ushort timeline, out string? problem);

    /// <summary>Stops what the actor plays: its own animation again (a stand-in's freeze comes back by itself).</summary>
    void Stop(int objectIndex);

    void SetSpeed(int objectIndex, float speed);

    void SetPaused(int objectIndex, bool paused);

    /// <summary>The body clip's (or the overlay's) time now, or null while it can't be read.</summary>
    AnimClip? Time(int objectIndex, bool overlay);

    /// <summary>Moves the body clip (or the overlay) to <paramref name="seconds"/>; false when it isn't there.</summary>
    bool Seek(int objectIndex, float seconds, bool overlay);

    /// <summary>Whether the player still has a playback on the actor (none once GPose ended, or another actor took the index).</summary>
    bool Playing(int objectIndex);

    /// <summary>The address of the actor tracked at the index, 0 for none: tells the same actor from another one there later.</summary>
    nint Address(int objectIndex);

    /// <summary>Whether the actor's motion is frozen.</summary>
    bool Frozen(int objectIndex);

    /// <summary>Forgets the actor's edits, with no undo step.</summary>
    void ClearEdits(int objectIndex);

    /// <summary>The actor's edits replaced with <paramref name="offsets"/> (by <see cref="TogetherCodec.BoneKey"/>) in one step, with no undo step.</summary>
    bool ApplyOffsets(int objectIndex, IReadOnlyDictionary<string, BoneOffset> offsets);
}

/// <summary>
/// Where another player's clip should be now (together-animation-sync-plan section 3): its time at <c>At</c> moved on by the relay's time since,
/// at its speed (held while paused), wrapped for a loop and clamped for a one-shot clip; and how far a clip's time is from it, the short way
/// round a loop. No game access: the offline tests compile this file.
/// </summary>
internal static class AnimTiming
{
    /// <summary>How far a clip may drift before it is moved, in seconds: half a frame at 60 fps.</summary>
    public const double Tolerance = 1.0 / 120;

    /// <summary>The clip's time when the relay's clock reads <paramref name="nowMs"/>, told <paramref name="time"/> at <paramref name="atMicros"/>.</summary>
    public static double Expected(double time, long atMicros, double nowMs, double speed, bool paused, double duration, bool loop)
    {
        var elapsed = paused ? 0 : (nowMs - atMicros / 1000.0) / 1000.0 * speed;
        return Place(time + elapsed, duration, loop);
    }

    /// <summary>Whether a play-once clip told <paramref name="time"/> at <paramref name="atMicros"/> has reached its end when the relay's clock reads <paramref name="nowMs"/>.</summary>
    public static bool Ended(double time, long atMicros, double nowMs, double speed, double duration, bool loop) =>
        !loop && double.IsFinite(duration) && duration > 0 && time + (nowMs - atMicros / 1000.0) / 1000.0 * speed >= duration;

    /// <summary>A time inside the clip: wrapped for a loop, clamped for a one-shot; 0 for a clip with no length.</summary>
    public static double Place(double time, double duration, bool loop)
    {
        if (!double.IsFinite(time) || !double.IsFinite(duration) || duration <= 0)
            return 0;
        if (!loop)
            return Math.Clamp(time, 0, duration);
        var wrapped = time % duration;
        return wrapped < 0 ? wrapped + duration : wrapped;
    }

    /// <summary>The clip's time less the expected one, the short way round for a loop (within half its length either way).</summary>
    public static double Difference(double actual, double expected, double duration, bool loop)
    {
        var difference = actual - expected;
        if (!loop || !double.IsFinite(duration) || duration <= 0)
            return difference;
        difference %= duration;
        if (difference > duration / 2)
            difference -= duration;
        else if (difference < -duration / 2)
            difference += duration;
        return difference;
    }
}

/// <summary>One member's playback here, for the UI and the Bridge: the actor it plays on, what it plays, why it was refused, and the corrections.</summary>
internal sealed record RemoteAnimStatus(Guid Id, int? ObjectIndex, ushort Body, ushort Overlay, float Speed, bool Paused, string? Refusal, double? LastCorrection,
    int Corrections);

/// <summary>
/// Other players' Animation window clips on their actors here (together-animation-sync-plan section 3), on the framework thread from
/// <see cref="Tick"/>. The newest <c>anim</c> of each id is kept (an older version dropped) and played on the actor the id shows on: the body
/// clip, then the overlay on a later tick (playing a body clip ends an overlay), again when the id shows on another actor (a stand-in made again)
/// or the sender restarted it; its edits from the absolute poses are forgotten as it starts, the sender's offsets (<c>offsets</c>, complete at
/// their <c>end</c>) go on it while it plays, and absolute poses for it wait (<see cref="Holds"/>). Each tick each clip is moved to where the
/// sender's clock puts it (<see cref="AnimTiming"/>), when it is more than <see cref="AnimTiming.Tolerance"/> off, or every tick while paused;
/// a play-once clip past its end is left alone. A clip the actor refuses (its skeleton, not drawn) leaves it frozen on the absolute poses, the
/// reason kept for the member's row, and is tried again every <see cref="RetryMilliseconds"/>. A stop (told, or an absolute pose from the
/// sender, who sends none while it plays) stops it, forgets its offsets, and holds absolute poses until its motion is frozen again (or
/// <see cref="SettleMilliseconds"/> passed), then has the kept pose applied again (<see cref="RemoteApply.Reapply"/>); a body clip refused while
/// another of theirs plays settles the same way. When the id shows on another actor, or on none, the one it played on stops while it is still
/// the same actor. Framework thread only. No game access: the offline tests compile this file.
/// </summary>
internal sealed class RemoteAnims(IRemoteAnimTarget target, SyncIds ids, RemoteApply apply, Func<long>? clockMilliseconds = null, Action<string>? log = null)
{
    public const long RetryMilliseconds = 1000, SettleMilliseconds = 3000;

    private readonly Func<long> clock = clockMilliseconds ?? (() => Environment.TickCount64);
    private readonly Dictionary<Guid, Anim> anims = [];

    private sealed class Anim
    {
        // The newest state told, with its time stamp (the frame's own when the sender had none) and its frame's stamp.
        public AnimPayload? State;
        public long At, Seq;
        // Whether the id is a member's spawn here: its playback goes when the spawn does.
        public bool Spawn;
        // The actor it plays on (its index and address) and what was played there: the clips, the sender's play count, the speed and pause applied.
        public int? On;
        public nint OnAddress;
        public ushort Body, Overlay;
        public int Plays;
        public bool Restart;
        public float Speed = float.NaN;
        public bool? Paused;
        public string? Refusal;
        public long RetryAt;
        // The offsets coming in, and the last whole set with the actor it went on.
        public Dictionary<string, BoneOffset>? Incoming;
        public Dictionary<string, BoneOffset>? Offsets;
        public (Dictionary<string, BoneOffset> Set, int On)? OffsetsOn;
        // After a stop: the actor whose freeze is waited for, and since when.
        public int? Settling;
        public long SettleSince;
        public int SettleFrames;
        public double? LastCorrection;
        public int Corrections;
    }

    /// <summary>Payloads of an older version than the one kept, dropped.</summary>
    public int Stale { get; private set; }

    /// <summary>Whether any member's clip plays here (the shared clock is needed).</summary>
    public bool Showing => anims.Values.Any(anim => anim.On != null);

    public IReadOnlyList<RemoteAnimStatus> Statuses =>
    [
        .. anims.Select(pair => new RemoteAnimStatus(pair.Key, pair.Value.On, pair.Value.State?.Body ?? 0, pair.Value.State?.Overlay ?? 0, pair.Value.State?.Speed ?? 1,
            pair.Value.State?.Paused ?? false, pair.Value.Refusal, pair.Value.LastCorrection, pair.Value.Corrections)),
    ];

    /// <summary>Whether the actor plays another member's clip: its freeze isn't kept meanwhile.</summary>
    public bool Animating(int objectIndex) => anims.Values.Any(anim => anim.On == objectIndex);

    /// <summary>Whether absolute poses for the id wait: its clip plays, or it stopped and the actor isn't frozen again yet.</summary>
    public bool Holds(Guid id) => anims.TryGetValue(id, out var anim) && (anim.On != null || anim.Settling != null);

    /// <summary>Why the member's clip doesn't play here, or null.</summary>
    public string? RefusalOf(int member) =>
        anims.Where(pair => pair.Value.Refusal != null && ids.Owner(pair.Key) == member).Select(pair => pair.Value.Refusal).FirstOrDefault();

    /// <summary>A member's playback; <paramref name="seq"/> the relay's stamp of its frame, standing in for a time stamp it lacks.</summary>
    public void Enqueue(AnimPayload anim, long seq)
    {
        if (!anims.TryGetValue(anim.Actor, out var kept))
        {
            // A stop of nothing played here (a hello's, or after a spawn's delete): nothing to keep.
            if (!anim.Playing)
                return;
            anims[anim.Actor] = kept = new Anim();
        }
        if (kept.State is { } held && anim.Version < held.Version)
        {
            Stale++;
            return;
        }
        // A stop and a fresh play can arrive in one tick, even with identical clip ids and play counts.
        if (anim.Playing && kept.State is { Playing: false })
        {
            kept.Restart = kept.On != null;
            kept.RetryAt = 0;
        }
        kept.State = anim;
        kept.At = anim.At > 0 ? anim.At : seq;
        kept.Seq = seq;
        kept.Spawn |= ids.Remote?.Creator(anim.Actor) != null;
    }

    /// <summary>
    /// An absolute pose of the id came in the frame stamped <paramref name="seq"/>: a sender who plays a clip sends none, so a clip told playing
    /// in an earlier frame stopped there (its stop lost). Its version stays, so only a newer playback plays again.
    /// </summary>
    public void Posed(Guid id, long seq)
    {
        if (anims.TryGetValue(id, out var kept) && kept.State is { Playing: true } state && seq > kept.Seq)
            kept.State = state with { Body = 0, Overlay = 0 };
    }

    /// <summary>A part of a member's offsets: the whole set once its last part came.</summary>
    public void Enqueue(OffsetsPayload offsets)
    {
        if (!anims.TryGetValue(offsets.Actor, out var kept))
            anims[offsets.Actor] = kept = new Anim();
        kept.Incoming ??= new Dictionary<string, BoneOffset>(StringComparer.Ordinal);
        RemoteApply.Merge(kept.Incoming, offsets.Bones);
        if (!offsets.End)
            return;
        kept.Offsets = kept.Incoming;
        kept.Incoming = null;
    }

    /// <summary>Once a tick, after the poses' applies: each clip played, corrected against the relay's time <paramref name="serverNow"/> (ms, null when unknown) or stopped.</summary>
    public void Tick(double? serverNow)
    {
        var now = clock();
        foreach (var (id, anim) in anims.ToArray())
        {
            try
            {
                // A member's spawn deleted here: its playback goes with it.
                anim.Spawn |= ids.Remote?.Creator(id) != null;
                if (anim.Spawn && ids.Remote?.Creator(id) == null)
                {
                    anims.Remove(id);
                    Release(anim);
                    continue;
                }
                Step(id, anim, serverNow, now);
                Settle(id, anim, now);
            }
            catch (Exception error)
            {
                // Tried again next second; never holds up the others.
                anim.RetryAt = now + RetryMilliseconds;
                log?.Invoke($"GPose Together: a member's animation failed to update ({error.Message}).");
            }
        }
    }

    private void Step(Guid id, Anim anim, double? serverNow, long now)
    {
        if (anim.State is not { } state)
            return;
        if (!state.Playing)
        {
            Stop(anim, now);
            return;
        }
        var shown = ids.Resolve(id);
        // Shown on another actor now, or on none (a stand-in being made again): the one it played on stops while it is still that actor, and
        // the clip plays again where it shows next.
        if (anim.On is { } old && old != shown)
        {
            if (Same(anim, old))
                target.Stop(old);
            anim.On = null;
        }
        if (shown is not { } on)
            return;
        if (now < anim.RetryAt)
            return;
        // The player let it go (GPose ended and a new stand-in came at the same index): played again as on a new actor.
        if (anim.On == on && (!Same(anim, on) || !target.Playing(on)))
            anim.On = null;
        // Release both slots before attempting a replacement. Even a deferred or refused play must end the previous timeline's effects.
        // Keep the latest offsets for the new clip. A missing overlay may simply be waiting for its body's first tick.
        var replacing = anim.On == on && (anim.Restart || anim.Plays != state.Plays || anim.Body != state.Body || anim.Overlay != 0 && anim.Overlay != state.Overlay);
        if (replacing)
            EndPlayback(anim, now);
        if (anim.On != on)
        {
            // With no body, the overlay itself must start before we exempt this actor from the freeze.
            if (!Played(anim, on, state.Body != 0 ? state.Body : state.Overlay))
                return;
            if (!replacing)
                target.ClearEdits(on);
            anim.Restart = false;
            anim.OffsetsOn = null;
            anim.On = on;
            anim.OnAddress = target.Address(on);
            anim.Settling = null;
            anim.Body = state.Body;
            anim.Overlay = state.Body == 0 ? state.Overlay : (ushort)0;
            anim.Plays = state.Plays;
            anim.Speed = float.NaN;
            anim.Paused = null;
            anim.Refusal = null;
            if (state.Body != 0 && state.Overlay != 0)
                return;
        }
        if (state.Overlay != 0 && anim.Overlay != state.Overlay)
        {
            if (!Played(anim, on, state.Overlay))
                return;
            anim.Overlay = state.Overlay;
            anim.Refusal = null;
            anim.Speed = float.NaN;
            anim.Paused = null;
        }
        if (anim.Speed != state.Speed)
        {
            target.SetSpeed(on, state.Speed);
            anim.Speed = state.Speed;
        }
        if (anim.Paused != state.Paused)
        {
            target.SetPaused(on, state.Paused);
            anim.Paused = state.Paused;
        }
        if (anim.Offsets is { } set && (anim.OffsetsOn is not { } last || last.Set != set || last.On != on) && target.ApplyOffsets(on, set))
            anim.OffsetsOn = (set, on);
        if (serverNow is not { } server)
            return;
        Correct(anim, state, on, server, false);
        Correct(anim, state, on, server, true);
    }

    /// <summary>The timeline played on the actor; false when put off or refused (the actor stays on the absolute poses, tried again a second later).</summary>
    private bool Played(Anim anim, int on, ushort timeline)
    {
        var result = target.Play(on, timeline, out var problem);
        if (result == ApplyResult.Applied)
            return true;
        anim.RetryAt = clock() + RetryMilliseconds;
        if (result == ApplyResult.Failed)
        {
            if (anim.Refusal != problem)
                log?.Invoke($"GPose Together: a member's animation (timeline {timeline}) didn't play on the actor at {on}: {problem}");
            anim.Refusal = problem;
        }
        return false;
    }

    /// <summary>
    /// The clip moved to where the sender's clock puts it: when off by more than the tolerance, or every tick while paused. A play-once clip
    /// past its end is left alone (the game may start it again as the base), until the sender plays it again or tells a time before its end.
    /// </summary>
    private void Correct(Anim anim, AnimPayload state, int on, double server, bool overlay)
    {
        if ((overlay ? anim.Overlay : anim.Body) == 0 || target.Time(on, overlay) is not { } clip)
            return;
        var told = overlay ? state.OverlayTime : state.BodyTime;
        if (!state.Paused && AnimTiming.Ended(told, anim.At, server, state.Speed, clip.Duration, clip.Loop))
            return;
        var expected = AnimTiming.Expected(told, anim.At, server, state.Speed, state.Paused, clip.Duration, clip.Loop);
        var difference = AnimTiming.Difference(clip.Time, expected, clip.Duration, clip.Loop);
        if (!state.Paused && Math.Abs(difference) <= AnimTiming.Tolerance)
            return;
        if (!target.Seek(on, (float)expected, overlay) || state.Paused)
            return;
        anim.LastCorrection = difference;
        anim.Corrections++;
    }

    /// <summary>The clip stopped: the actor's playback and its offsets go, and absolute poses wait for its freeze (<see cref="Settle"/>).</summary>
    private void Stop(Anim anim, long now)
    {
        EndPlayback(anim, now);
        anim.Offsets = anim.Incoming = null;
        anim.Refusal = null;
        anim.RetryAt = 0;
    }

    private void EndPlayback(Anim anim, long now)
    {
        if (anim.On is not { } on)
            return;
        if (Same(anim, on))
        {
            target.Stop(on);
            target.ClearEdits(on);
            anim.Settling = on;
            anim.SettleSince = now;
            anim.SettleFrames = 0;
        }
        anim.On = null;
        anim.Body = anim.Overlay = 0;
        anim.OffsetsOn = null;
    }

    /// <summary>Each tick after a clip stopped (or a body clip was refused): once the actor's motion is frozen again, or the wait ran out, the kept pose goes on again.</summary>
    private void Settle(Guid id, Anim anim, long now)
    {
        if (anim.On != null || anim.Settling is not { } settling)
            return;
        // The restored base blends in over 3-4 game frames even under motion freeze. Building offsets against a blend moves the pose again.
        if (now - anim.SettleSince < SettleMilliseconds && (++anim.SettleFrames <= 4 || !target.Frozen(settling)))
            return;
        anim.Settling = null;
        apply.Reapply(id);
    }

    /// <summary>Whether the actor at the index is still the one the clip was played on.</summary>
    private bool Same(Anim anim, int objectIndex) => target.Address(objectIndex) is var address && address != 0 && address == anim.OnAddress;

    /// <summary>The ids' playbacks stop and go (their member left, or the id is someone else's now).</summary>
    public void Drop(IEnumerable<Guid> gone)
    {
        foreach (var id in gone)
            if (anims.Remove(id, out var anim))
                Release(anim);
    }

    /// <summary>
    /// A member left: the playback on their character stops and goes; one on a spawn of theirs, which stays here, stops as a told stop does
    /// (its kept pose goes on again once it is frozen) and goes with the spawn. Before the ids forget whose the character was.
    /// </summary>
    public void DropMember(int member)
    {
        foreach (var (id, anim) in anims.ToArray())
        {
            var creator = ids.Remote?.Creator(id);
            if (creator != member && ids.Owner(id) != member)
                continue;
            if (creator == null)
            {
                anims.Remove(id);
                Release(anim);
            }
            else if (anim.State is { Playing: true } state)
                anim.State = state with { Body = 0, Overlay = 0 };
        }
    }

    /// <summary>Every playback stopped and forgotten (the lobby was left).</summary>
    public void Clear()
    {
        foreach (var anim in anims.Values)
            Release(anim);
        anims.Clear();
        Stale = 0;
    }

    // Stopped on its actor while it is still that actor; never throws, so the others still go.
    private void Release(Anim anim)
    {
        if (anim.On is not { } on)
            return;
        try
        {
            if (Same(anim, on))
                target.Stop(on);
        }
        catch (Exception error)
        {
            log?.Invoke($"GPose Together: a member's animation on the actor at {on} couldn't be stopped ({error.Message}).");
        }
    }
}
