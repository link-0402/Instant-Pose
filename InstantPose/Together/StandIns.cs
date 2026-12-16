using InstantPose.Game;

namespace InstantPose.Together;

/// <summary>An actor by its object index and address (an identity key only, never followed): a stand-in, a mapped actor or a stand-in's source.</summary>
internal readonly record struct StandInActor(int ObjectIndex, nint Address);

/// <summary>The game calls the stand-ins make (<c>StandInGame</c>, or a test's). Framework thread only.</summary>
internal interface IStandInGame
{
    bool InGPose { get; }

    /// <summary>
    /// Whether a scene load runs or GPose's own actors aren't there yet (your GPose copy): no clone is made meanwhile (a Replace waits for the
    /// spawns it deleted to leave their slots; a clone before GPose's actors would take 200).
    /// </summary>
    bool Busy { get; }

    /// <summary>A player character at the overworld indices 1 to 199 named <paramref name="name"/> of home world <paramref name="world"/> that a spawn can copy now (drawn), or null.</summary>
    StandInActor? FindSource(string name, uint world);

    /// <summary>Clones the source into GPose (<c>ActorSpawns.AddWorld</c>): the spawn, or null with why not.</summary>
    (StandInActor? Spawned, string? Problem) Clone(StandInActor source);

    /// <summary>Whether our spawn is still there.</summary>
    bool Alive(StandInActor spawn);

    /// <summary>Whether our spawn is Ready and Settled: drawn, its look applied, its height offset cleared.</summary>
    bool Ready(StandInActor spawn);

    /// <summary>Deletes our spawn, only while it is still there.</summary>
    void Delete(StandInActor spawn);

    /// <summary>Puts GPose's motion freeze on the actor when it is off (other code may have freed it).</summary>
    void KeepFrozen(StandInActor actor);

    /// <summary>Whether the actor's motion freeze is on, or was given up on (it wouldn't hold): a clone resolves only then.</summary>
    bool FreezeSettled(StandInActor actor);

    /// <summary>The actor no longer stands in (its clone or mapping went): what was kept for it goes, as its slot may hold another actor next.</summary>
    void Release(StandInActor actor);

    /// <summary>
    /// Hides the overworld source locally while it is still the character <paramref name="name"/> of <paramref name="world"/>; called every tick, as
    /// the game may show it again. False when the index no longer holds that character (it unloaded or another took the index): nothing is hidden
    /// and nothing is left to show.
    /// </summary>
    bool Hide(StandInActor source, string name, uint world);

    /// <summary>Shows the source again when it is still the character hidden and draws what was hidden; forgets it either way.</summary>
    void Show(StandInActor source);

    /// <summary>
    /// Keeps our spawn linked to its source there (<c>ActorSpawns.Follow</c>: Penumbra treats it as a GPose copy of the source), made again
    /// when Penumbra lost it. False when Penumbra refused the link (or the spawn is gone): the caller tries again a second later.
    /// </summary>
    bool Follow(StandInActor spawn, StandInActor source);

    /// <summary>
    /// Cuts our spawn's link to its source (<c>ActorSpawns.Unfollow</c>), whose index may be handed to another player: the clone would take that
    /// player's look at its next redraw.
    /// </summary>
    void Unfollow(StandInActor spawn);

    /// <summary>The tracked GPose actor at the index (200 to 439), but for your GPose copy, or null.</summary>
    StandInActor? Tracked(int objectIndex);
}

/// <summary>Where a member's stand-in stands, for the status.</summary>
internal enum StandInState
{
    WaitingForGPose,
    NotInView,
    Cloning,
    Ready,
    Mapped,
    Conflict,

    /// <summary>The last clone was refused (<see cref="StandInStatus.Problem"/> says why); tried again a second later.</summary>
    Failed,
}

/// <summary>One member's stand-in as the status shows it: the object index for Cloning, Ready and Mapped.</summary>
internal sealed record StandInStatus(int Member, string Name, uint World, StandInState State, int? ObjectIndex, string? Problem)
{
    /// <summary>What the member's last update threw (a delete that failed, say), until one succeeds; tried again a second later.</summary>
    public string? Error { get; init; }

    public string Text => State switch
    {
        StandInState.WaitingForGPose => "waiting for GPose",
        StandInState.NotInView => "not in view",
        StandInState.Cloning => "cloning",
        StandInState.Ready => $"ready ({ObjectIndex})",
        StandInState.Mapped => $"mapped ({ObjectIndex})",
        StandInState.Conflict => "conflict",
        _ => $"couldn't clone: {Problem}",
    } + (Error != null ? $" (failed: {Error})" : "");
}

/// <summary>
/// GPose Together's stand-ins for the other members' characters (gpose-together-map section 3.11): every tick (<see cref="Tick"/>, before the
/// session's) the members wanted (a hello, no conflict, not you, while you are in GPose) are compared with the stand-ins there. A member with
/// none gets an <c>AddWorld</c> clone of their overworld character (found by name and home world among indices 1 to 199, drawn), tried again a
/// second after a try that found nothing, was refused or landed outside the tracked actors (deleted at once); one that goes by itself (GPose's
/// end, a scene's Replace) is made again the same way; one whose member left, isn't wanted or is mapped by hand is deleted. While a clone stands, its source is hidden here (looked for again each
/// second once it unloaded, and hidden again when back; the clone's Penumbra link to it cut meanwhile and made again to where it is found) and shown again as soon as the clone goes, whatever made it go. Each clone counts as a stand-in from the moment it is made (<see cref="IsStandIn"/>, so it is never
/// sent as yours) and resolves (<see cref="Resolve"/>) only once Ready and Settled and its motion frozen (or the freeze given up on), as a pose
/// applied before the freeze takes is dragged by the animation until the freeze locks it in; once resolved, a thaw (a status add) never un-resolves
/// it. Its motion freeze is kept on every tick from Ready. A member mapped by hand
/// (<see cref="Map"/>) resolves to that actor instead, kept frozen too, never deleted here. Framework thread only. No game access: the offline
/// tests compile this file.
/// </summary>
internal sealed class StandIns(IStandInGame game, Func<long>? clockMilliseconds = null, Action<string>? log = null) : IActorResolver
{
    /// <summary>How long after a try that found no source or was refused the next comes.</summary>
    public const long RetryMilliseconds = 1000;

    private readonly Func<long> clock = clockMilliseconds ?? (() => Environment.TickCount64);
    private readonly Dictionary<int, Entry> entries = [];
    private bool gposing;

    private sealed class Entry(int member, string name, uint world)
    {
        public readonly int Member = member;
        public readonly string Name = name;
        public readonly uint World = world;
        public bool Conflict;
        // Our clone, whether it was Ready and Settled with its freeze settled at the last tick (it resolves), whether its freeze ever settled
        // (kept for that clone), and the overworld character hidden for it.
        public StandInActor? Spawn;
        public bool Ready;
        public bool Frozen;
        public StandInActor? Source;
        // The actor mapped by hand, which stands in instead.
        public StandInActor? Mapped;
        // The clock's time from which the next try may come; why the last was refused, or whether it found no source.
        public long Due;
        // The clock's time from which the clone's link to its source is checked again.
        public long LinkDue;
        public string? Problem;
        public bool Missing;
        // What the last update threw, logged once, until one succeeds; the next try waits for Due.
        public string? Error;
    }

    /// <summary>The members with a hello, by member id, as the last tick found them.</summary>
    public IReadOnlyList<StandInStatus> Statuses => [.. entries.Values.OrderBy(entry => entry.Member).Select(Status)];

    public StandInStatus? StatusOf(int member) => entries.TryGetValue(member, out var entry) ? Status(entry) : null;

    /// <summary>The stand-in of the character, once it is Ready and Settled and frozen (or its freeze given up on), or the actor it is mapped to; null otherwise.</summary>
    public int? Resolve(string name, uint world)
    {
        foreach (var entry in entries.Values)
            if (!entry.Conflict && entry.Name == name && entry.World == world)
                return entry.Mapped?.ObjectIndex ?? (entry.Ready ? entry.Spawn?.ObjectIndex : null);
        return null;
    }

    /// <summary>Whether the actor at the index stands in for a member (a clone from the moment it is made, or an actor mapped by hand): never yours to send.</summary>
    public bool IsStandIn(int objectIndex) =>
        entries.Values.Any(entry => entry.Spawn?.ObjectIndex == objectIndex || entry.Mapped?.ObjectIndex == objectIndex);

    /// <summary>Once a tick on the framework thread, before the session's: the stand-ins made to match its members (none while it isn't joined).</summary>
    public void Tick(TogetherSession session) =>
        Reconcile(session.State == TogetherState.Joined ? [.. session.Members.Where(member => member.Id != session.You)] : []);

    /// <summary>The stand-ins made to match <paramref name="members"/> (the others in the lobby).</summary>
    public void Reconcile(IReadOnlyList<TogetherMember> members)
    {
        gposing = game.InGPose;
        foreach (var entry in entries.Values.ToArray())
            if (!members.Any(member => member.Id == entry.Member && member.Hello is { } hello && hello.Name == entry.Name && hello.World == entry.World) &&
                Guarded(entry, () =>
                {
                    Remove(entry);
                    Unmap(entry);
                }))
                entries.Remove(entry.Member);
        foreach (var member in members)
        {
            if (member.Hello is not { } hello || member.Refused)
                continue;
            if (!entries.TryGetValue(member.Id, out var entry))
                entries[member.Id] = entry = new Entry(member.Id, hello.Name, hello.World);
            entry.Conflict = member.Conflict;
            Guarded(entry, () => Step(entry, gposing && !member.Conflict));
        }
    }

    // One member's update, whose failure (a delete that throws, say) never holds up the others': logged once until an update of theirs
    // succeeds, shown in their status, and tried again a second later rather than every tick. Whether it ran and succeeded.
    private bool Guarded(Entry entry, Action update)
    {
        if (entry.Error != null && clock() < entry.Due)
            return false;
        try
        {
            update();
        }
        catch (Exception error)
        {
            if (entry.Error == null)
                log?.Invoke($"GPose Together: {entry.Name}'s stand-in failed to update (tried again each second): {error.GetType().Name}: {error.Message}");
            entry.Error = error.Message;
            entry.Due = clock() + RetryMilliseconds;
            return false;
        }
        entry.Error = null;
        return true;
    }

    private void Step(Entry entry, bool wanted)
    {
        // Gone by itself (GPose's end, a scene's Replace, its slot reused): forgotten, its source shown before any search for it. Not made again
        // this tick: a Replace waits for the slots it emptied to leave the tracker.
        var died = false;
        if (entry.Spawn is { } spawn && !game.Alive(spawn))
        {
            log?.Invoke($"GPose Together: {entry.Name}'s stand-in at {spawn.ObjectIndex} went.");
            entry.Spawn = null;
            died = true;
            game.Release(spawn);
            ShowSource(entry);
        }
        entry.Ready = false;
        // The actor mapped by hand gone (or GPose ended): the member is back on the automatic clone.
        if (entry.Mapped is { } mapped && game.Tracked(mapped.ObjectIndex) != mapped)
        {
            Unmap(entry);
            log?.Invoke($"GPose Together: the actor {entry.Name} was mapped to at {mapped.ObjectIndex} went; back to automatic.");
        }
        if (!wanted || entry.Mapped != null)
        {
            Remove(entry);
            if (wanted && entry.Mapped is { } hand)
                game.KeepFrozen(hand);
            return;
        }
        if (entry.Spawn is { } live)
        {
            // Left by a delete that threw: tried again, its source not hidden behind it.
            if (Stray(entry, live))
                return;
            // The source unloaded or its index was taken: forgotten, the clone's link to it cut, and the character looked for again each second
            // (back in view, it is linked and hidden again).
            if (entry.Source is { } source && !game.Hide(source, entry.Name, entry.World))
            {
                entry.Source = null;
                game.Unfollow(live);
            }
            var at = clock();
            if (entry.Source == null && at >= entry.Due)
            {
                entry.Due = at + RetryMilliseconds;
                // Taken back only once the clone follows it there: a link Penumbra refused leaves it shown, looked for again a second later.
                if (game.FindSource(entry.Name, entry.World) is { } back && game.Follow(live, back))
                {
                    entry.Source = back;
                    entry.LinkDue = at + RetryMilliseconds;
                    game.Hide(back, entry.Name, entry.World);
                }
            }
            else if (entry.Source is { } kept && at >= entry.LinkDue)
            {
                // Penumbra may drop the link by itself (a reload in GPose resets our spawns' parents): checked each second, made again with no redraw.
                entry.LinkDue = at + RetryMilliseconds;
                game.Follow(live, kept);
            }
            // Resolved once its freeze settles too (a clone made in GPose's first moments takes it a second later, measured): what lands before
            // rides the animation. Read after this tick's toggle, and kept for the clone, so a later thaw (a status add) never un-resolves it.
            if (game.Ready(live))
            {
                game.KeepFrozen(live);
                entry.Frozen |= game.FreezeSettled(live);
                entry.Ready = entry.Frozen;
            }
            return;
        }
        var now = clock();
        if (died || game.Busy || now < entry.Due)
            return;
        entry.Due = now + RetryMilliseconds;
        if (game.FindSource(entry.Name, entry.World) is not { } found)
        {
            entry.Missing = true;
            entry.Problem = null;
            return;
        }
        entry.Missing = false;
        var (made, problem) = game.Clone(found);
        if (made is not { } clone)
        {
            if (problem != entry.Problem)
                log?.Invoke($"GPose Together: {entry.Name}'s stand-in couldn't be made: {problem}");
            entry.Problem = problem ?? "the spawn was refused.";
            return;
        }
        entry.Spawn = clone;
        entry.Frozen = false;
        if (Stray(entry, clone))
            return;
        entry.Problem = null;
        entry.Source = found;
        entry.LinkDue = now + RetryMilliseconds;
        game.Hide(found, entry.Name, entry.World);
        log?.Invoke($"GPose Together: {entry.Name}'s stand-in made at {clone.ObjectIndex}, from {found.ObjectIndex}.");
    }

    // A clone outside the tracked GPose actors (200 to 439; your copy's index is never handed out) is never frozen nor posed: deleted at once,
    // logged once, its source left shown, and made again a second later. Whether it was.
    private bool Stray(Entry entry, StandInActor spawn)
    {
        if (spawn.ObjectIndex is >= GPoseIndices.Special and <= GPoseIndices.Last)
            return false;
        var problem = $"the clone landed at {spawn.ObjectIndex}, outside the tracked GPose actors ({GPoseIndices.Special} to {GPoseIndices.Last}), so it was deleted.";
        if (problem != entry.Problem)
            log?.Invoke($"GPose Together: {entry.Name}'s stand-in couldn't be made: {problem}");
        entry.Problem = problem;
        entry.Due = clock() + RetryMilliseconds;
        Remove(entry);
        return true;
    }

    /// <summary>
    /// Maps the member to the tracked GPose actor at the index (200 to 439, not your copy) in place of the automatic clone, which goes at the
    /// next tick. Why not, or null.
    /// </summary>
    public string? Map(int member, int objectIndex)
    {
        if (!entries.TryGetValue(member, out var entry))
            return $"No other member {member} with a hello is in the lobby.";
        if (objectIndex is < GPoseIndices.Special or > GPoseIndices.Last || game.Tracked(objectIndex) is not { } actor)
            return $"No tracked GPose actor is at {objectIndex}: give one at {GPoseIndices.Special} to {GPoseIndices.Last}, not your copy.";
        if (entry.Spawn?.ObjectIndex == objectIndex)
            return $"That is {entry.Name}'s own stand-in already.";
        if (entries.Values.FirstOrDefault(other => other != entry && (other.Spawn?.ObjectIndex == objectIndex || other.Mapped?.ObjectIndex == objectIndex)) is { } taken)
            return $"That actor stands in for {taken.Name}.";
        if (entry.Mapped != actor)
            Unmap(entry);
        entry.Mapped = actor;
        return null;
    }

    /// <summary>The member back on the automatic clone; the actor they were mapped to stays. Why not, or null.</summary>
    public string? Auto(int member)
    {
        if (!entries.TryGetValue(member, out var entry))
            return $"No other member {member} with a hello is in the lobby.";
        Unmap(entry);
        return null;
    }

    /// <summary>Every clone deleted and every source shown (Together stops); the mapped actors stay.</summary>
    public void Clear()
    {
        foreach (var entry in entries.Values)
        {
            Remove(entry);
            Unmap(entry);
        }
        entries.Clear();
    }

    // The member went, isn't wanted or is mapped by hand: their clone goes, and its source is shown even when the delete throws. The clone stays
    // a stand-in until its delete returns, so one whose delete threw is never sent as yours nor cloned again.
    private void Remove(Entry entry)
    {
        entry.Ready = false;
        try
        {
            if (entry.Spawn is { } spawn)
            {
                game.Delete(spawn);
                entry.Spawn = null;
                game.Release(spawn);
            }
        }
        finally
        {
            ShowSource(entry);
        }
    }

    /// <summary>
    /// Freeze-all with stand-ins present, decided from the other actors alone (a stand-in is always frozen, so GPose's own "any frozen: free all"
    /// could never freeze yours): when any of them runs, the running ones are toggled to frozen, else every one is toggled free. The indices to
    /// toggle, stand-ins never among them.
    /// </summary>
    public static IReadOnlyList<int> FreezeAllToggles(IEnumerable<(int ObjectIndex, bool Frozen)> actors, Func<int, bool> standIn)
    {
        var others = actors.Where(actor => !standIn(actor.ObjectIndex)).ToArray();
        var freeze = others.Any(actor => !actor.Frozen);
        return [.. others.Where(actor => actor.Frozen != freeze).Select(actor => actor.ObjectIndex)];
    }

    // The mapping by hand ends (the actor stays, yours); the clone may come again at once.
    private void Unmap(Entry entry)
    {
        if (entry.Mapped is not { } mapped)
            return;
        entry.Mapped = null;
        entry.Due = 0;
        game.Release(mapped);
    }

    private void ShowSource(Entry entry)
    {
        if (entry.Source is not { } source)
            return;
        entry.Source = null;
        game.Show(source);
    }

    private StandInStatus Status(Entry entry)
    {
        var state = entry.Conflict ? StandInState.Conflict
            : entry.Mapped != null ? StandInState.Mapped
            : !gposing ? StandInState.WaitingForGPose
            : entry.Spawn != null ? entry.Ready ? StandInState.Ready : StandInState.Cloning
            : entry.Problem != null ? StandInState.Failed
            : StandInState.NotInView;
        return new StandInStatus(entry.Member, entry.Name, entry.World, state, entry.Mapped?.ObjectIndex ?? entry.Spawn?.ObjectIndex, entry.Problem) { Error = entry.Error };
    }
}
