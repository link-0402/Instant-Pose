using InstantPose.Game;

namespace InstantPose.Together;

/// <summary>Where another member's status effects land on a local actor (<see cref="ActorStatusesTarget"/> in game, or a test's).</summary>
internal interface IStatusSyncTarget
{
    /// <summary>Whether GPose runs: out of it, ours came off with it.</summary>
    bool InGPose { get; }

    /// <summary>The tracked actor at the index, or null.</summary>
    ActorId? Actor(int objectIndex);

    /// <summary>Why the actor's statuses can't be changed now (out of GPose, not a battle character), or null.</summary>
    string? Refusal(ActorId actor);

    /// <summary>The statuses ours on the actor (<see cref="ActorStatuses.Ours"/>), shown or waiting, each with the add that made it ours.</summary>
    IReadOnlyList<(ushort Id, long Added)> Ours(ActorId actor);

    /// <summary>Adds the status as the Status effects section does; why not, or null.</summary>
    string? Add(ActorId actor, ushort id);

    /// <summary>Removes the status of ours with this id; why not, or null.</summary>
    string? Remove(ActorId actor, ushort id);
}

/// <summary>
/// <see cref="IStatusSyncTarget"/> over the posing session's own <see cref="ActorStatuses"/>, so a synced status is ours like one the user
/// added (its add thaws a frozen actor, it comes off when GPose ends and on unload). No game access: the offline tests compile this file.
/// </summary>
internal sealed class ActorStatusesTarget(ActorStatuses statuses, Func<int, ActorId?> actorAt) : IStatusSyncTarget
{
    public bool InGPose => statuses.InGPose;

    public ActorId? Actor(int objectIndex) => actorAt(objectIndex);

    public string? Refusal(ActorId actor) => statuses.Refusal(actor);

    public IReadOnlyList<(ushort Id, long Added)> Ours(ActorId actor) => [.. statuses.Ours(actor).Select(own => (own.Id, own.Added))];

    public string? Add(ActorId actor, ushort id) => statuses.Add(actor, id);

    public string? Remove(ActorId actor, ushort id) => statuses.Remove(actor, id);
}

/// <summary>
/// The status effects other members keep on the actors they own (their character, their spawns), on this client's stand-ins and members'
/// spawns. Each <see cref="StatusPayload"/> is the owner's whole list for one actor by sync id; it is reconciled every <see cref="Interval"/>
/// on the actor the id resolves to (<see cref="SyncIds.Resolve"/>: only once a stand-in or spawn is ready), through the target's adds and
/// removes: an id wanted and not ours there is added, one this sync added and no longer wanted is removed.
///
/// What this sync added is kept by the local actor (index and address) with the add that made each ours, apart from what the user here
/// added, which is never removed; one wanted that the user already added is left as theirs. The record outlives an id that doesn't resolve
/// for a while (a spawn dressed again) and the id's list dropped (its member came back under a new member id): the next list for the id on
/// the same actor takes the record up again. It goes only when the actor goes (<see cref="ActorRemoved"/>), when GPose ends (ours came off
/// with it), or with the statuses taken off first: the actor given back (<see cref="Release"/>), another actor shown for the id, or the
/// lobby left (<see cref="Clear"/>). A status this sync added that went, or that the user removed or removed and added again since (another
/// add), is no longer the sync's: it isn't put back until the owner's list drops it and brings it again. An add or a remove refused
/// <see cref="RemoteApply.Attempts"/> times is said once and tried on, less and less often (<see cref="RemoteApply.RetryWait"/>). A target that
/// throws counts as a refusal. Framework thread only. No game access: the offline tests compile this file.
/// </summary>
internal sealed class StatusSync(IStatusSyncTarget target, SyncIds ids, Func<long>? clockMilliseconds = null, Action<string>? log = null)
{
    /// <summary>How often the wanted lists are reconciled, in milliseconds.</summary>
    public const long Interval = 250;

    // What this sync added on one local actor, for the id it last reconciled there.
    private sealed class OnActor
    {
        public Guid For;
        // By status, the add that made it ours.
        public readonly Dictionary<ushort, long> Applied = [];
        // Not put on again until a list without them comes: went or the user's since.
        public readonly HashSet<ushort> Skipped = [];
        // By status, its refusals in a row and the time of the last.
        public readonly Dictionary<ushort, (int Count, long At)> Refusals = [];
    }

    private readonly Func<long> clock = clockMilliseconds ?? (() => Environment.TickCount64);
    private readonly Dictionary<Guid, ushort[]> wanted = [];
    private readonly Dictionary<ActorId, OnActor> placed = [];
    private long tickedAt = long.MinValue / 2;

    /// <summary>The ids with a list kept.</summary>
    public int Count => wanted.Count;

    /// <summary>The actors holding statuses this sync added.</summary>
    public int Placed => placed.Values.Count(on => on.Applied.Count > 0);

    /// <summary>The owner's list last received for the id, or none.</summary>
    public IReadOnlyList<ushort> WantedOf(Guid id) => wanted.TryGetValue(id, out var list) ? list : [];

    /// <summary>The statuses this sync added and keeps for the id.</summary>
    public IReadOnlyCollection<ushort> AppliedOf(Guid id) => [.. placed.Values.Where(on => on.For == id).SelectMany(on => on.Applied.Keys).Order()];

    /// <summary>The owner's whole list for the actor; one gone is put on again only when a list without it came between.</summary>
    public void Enqueue(StatusPayload status)
    {
        ushort[] list = [.. status.Ids.Where(id => id != 0).Distinct().Order().Take(TogetherCodec.MaxStatuses)];
        wanted[status.Actor] = list;
        foreach (var on in placed.Values.Where(on => on.For == status.Actor))
        {
            on.Skipped.IntersectWith(list);
            foreach (var id in on.Refusals.Keys.Where(id => !list.Contains(id)).ToArray())
                on.Refusals.Remove(id);
        }
        // Due at once: a change seen within the interval.
        tickedAt = long.MinValue / 2;
    }

    /// <summary>Every <see cref="Interval"/>: each list reconciled on the actor its id resolves to now.</summary>
    public void Tick()
    {
        if (!Run(() => target.InGPose, false))
        {
            // GPose ended: ours came off with it.
            placed.Clear();
            return;
        }
        var now = clock();
        if (wanted.Count == 0 || now - tickedAt < Interval)
            return;
        tickedAt = now;
        foreach (var (id, list) in wanted.ToArray())
        {
            Reconcile(id, list);
            if (list.Length == 0 && !placed.Values.Any(on => on.For == id && on.Applied.Count > 0))
                wanted.Remove(id);
        }
    }

    private void Reconcile(Guid id, ushort[] list)
    {
        // Not shown now (a spawn dressed again, a stand-in on its way): what was added stays recorded for when it shows.
        if (ids.Resolve(id) is not { } index || Run(() => target.Actor(index), null) is not { } on)
            return;
        if (Run(() => target.Refusal(on), "refused") != null)
        {
            placed.Remove(on);
            return;
        }
        // Another actor held the id's statuses before (a stand-in swapped): taken off it while it is still there.
        foreach (var (other, before) in placed.Where(pair => pair.Value.For == id && pair.Key != on).ToArray())
            TakeOff(other, before);
        if (!placed.TryGetValue(on, out var kept))
            placed[on] = kept = new OnActor();
        kept.For = id;
        var ours = OursOn(on);
        foreach (var (status, added) in kept.Applied.ToArray())
        {
            if (ours.TryGetValue(status, out var now) && now == added)
                continue;
            kept.Applied.Remove(status);
            kept.Skipped.Add(status);
        }
        foreach (var unwanted in kept.Applied.Keys.Where(status => !list.Contains(status) && !Waits(kept, status)).ToArray())
            if (Run(() => target.Remove(on, unwanted), "threw") == null)
            {
                kept.Applied.Remove(unwanted);
                kept.Refusals.Remove(unwanted);
            }
            else
                Refused(kept, unwanted, "removed");
        foreach (var status in list)
        {
            if (ours.ContainsKey(status) || kept.Skipped.Contains(status) || Waits(kept, status))
                continue;
            if (Run(() => target.Add(on, status), "threw") == null)
            {
                kept.Refusals.Remove(status);
                if (OursOn(on).TryGetValue(status, out var added))
                    kept.Applied[status] = added;
            }
            else
                Refused(kept, status, "added");
        }
        if (kept.Applied.Count == 0 && kept.Skipped.Count == 0 && kept.Refusals.Count == 0)
            placed.Remove(on);
    }

    // A refusal counted, said once at the last of the first tries.
    private void Refused(OnActor kept, ushort status, string what)
    {
        var count = kept.Refusals.GetValueOrDefault(status).Count + 1;
        kept.Refusals[status] = (count, clock());
        if (count == RemoteApply.Attempts)
            log?.Invoke($"GPose Together: another player's status {status} couldn't be {what} {RemoteApply.Attempts} times; it is still tried, less often.");
    }

    // Refused for a while: not tried until its wait is over.
    private bool Waits(OnActor kept, ushort status) =>
        kept.Refusals.TryGetValue(status, out var refusal) && refusal.Count >= RemoteApply.Attempts && clock() - refusal.At < RemoteApply.RetryWait(refusal.Count);

    private Dictionary<ushort, long> OursOn(ActorId actor)
    {
        var ours = new Dictionary<ushort, long>();
        foreach (var (status, added) in Run<IReadOnlyList<(ushort Id, long Added)>?>(() => target.Ours(actor), null) ?? [])
            ours[status] = added;
        return ours;
    }

    // What this sync added on the actor taken off while it is still there and allowed (the user's own left), then forgotten.
    private void TakeOff(ActorId actor, OnActor kept)
    {
        placed.Remove(actor);
        if (kept.Applied.Count == 0 || Run(() => target.Actor(actor.ObjectIndex), null) != actor || Run(() => target.Refusal(actor), "refused") != null)
            return;
        var ours = OursOn(actor);
        foreach (var (status, added) in kept.Applied)
            if (ours.TryGetValue(status, out var now) && now == added)
                Run(() => target.Remove(actor, status), "threw");
    }

    /// <summary>The actor at the index went: what this sync added there is forgotten, with no game call, and put on again where its id shows next.</summary>
    public void ActorRemoved(int objectIndex)
    {
        foreach (var actor in placed.Keys.Where(actor => actor.ObjectIndex == objectIndex).ToArray())
            placed.Remove(actor);
    }

    /// <summary>The actor at the index is given back (an adopted copy put back as it was): what this sync added there comes off first.</summary>
    public void Release(int objectIndex)
    {
        foreach (var (actor, kept) in placed.Where(pair => pair.Key.ObjectIndex == objectIndex).ToArray())
            TakeOff(actor, kept);
    }

    /// <summary>
    /// The id's member left, or the id is someone else's now: its list is forgotten, with no game call. What it put on stays recorded, for the
    /// next list for the id on the same actor (the member back under a new member id) to take up.
    /// </summary>
    public void Drop(Guid id) => wanted.Remove(id);

    /// <summary>The lobby left: what this sync added is taken off the actors still there, then every list is forgotten. Never throws.</summary>
    public void Clear()
    {
        foreach (var (actor, kept) in placed.ToArray())
            TakeOff(actor, kept);
        placed.Clear();
        wanted.Clear();
    }

    private T Run<T>(Func<T> call, T failed)
    {
        try
        {
            return call();
        }
        catch (Exception error)
        {
            log?.Invoke($"GPose Together: a status effect call failed: {error.Message}");
            return failed;
        }
    }
}
