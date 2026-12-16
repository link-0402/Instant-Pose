using InstantPose.Game;

namespace InstantPose.Together;

/// <summary>
/// An actor by its object index and address (an identity key only, never followed): a stand-in, a mapped actor or a stand-in's source. A clone
/// also carries <paramref name="Instance"/>, the spawn's own record (<see cref="ActorSpawns.Instance"/>), compared by reference: a new spawn of
/// ours in its slot at the same address is another actor.
/// </summary>
internal readonly record struct StandInActor(int ObjectIndex, nint Address, object? Instance = null);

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

    /// <summary>Whether our spawn is still there: that spawn (its <see cref="StandInActor.Instance"/>), not a new one in its slot.</summary>
    bool Alive(StandInActor spawn);

    /// <summary>Whether our spawn is Ready and Settled: drawn, its look applied, its height offset cleared.</summary>
    bool Ready(StandInActor spawn);

    /// <summary>Deletes our spawn, only while it is still there.</summary>
    void Delete(StandInActor spawn);

    /// <summary>
    /// Puts GPose's motion freeze on the actor when it is off (other code may have freed it), as <see cref="StandInFreeze"/> decides: tried again
    /// a second after a toggle that didn't take, given up on 20 s after the first try made on its drawn body or 60 s after the first try, then
    /// tried again from 2 s apart up to 30 s. An adopted copy is never toggled before its own freeze is read (<see cref="Adopt"/>).
    /// </summary>
    void KeepFrozen(StandInActor actor);

    /// <summary>Whether the actor's motion freeze is on, or was given up on (it wouldn't hold): a stand-in resolves only then.</summary>
    bool FreezeSettled(StandInActor actor);

    /// <summary>Whether the actor's motion freeze reads on now, given up on or not.</summary>
    bool Frozen(StandInActor actor);

    /// <summary>
    /// Whether the actor's body is final: its draw object has a skeleton whose first partial's animated skeleton has its animation attached
    /// (<see cref="StandInFreeze.BodyWait"/>). False on anything that can't be read now; never throws.
    /// </summary>
    bool BodyFinal(StandInActor actor);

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

    /// <summary>
    /// The member's GPose copies the game (or another plugin) made at a crowded spot, lowest index first: tracked GPose actors (not your copy, never
    /// a spawn of ours, whose clones follow their source too) whose Penumbra cutscene parent is an overworld index 1 to 199 holding the character
    /// <paramref name="name"/> of home world <paramref name="world"/>, drawn or not (the copy takes the character's draw object), with that index.
    /// None without Penumbra, and never by the copy's name alone.
    /// </summary>
    IEnumerable<(StandInActor Copy, int Source)> Copies(string name, uint world);

    /// <summary>
    /// A copy starts standing in: what it has now (its model transform, whether its motion is frozen) is kept to be put back (<see cref="Restore"/>);
    /// a freeze that can't be read yet is read before the first toggle.
    /// </summary>
    void Adopt(StandInActor copy);

    /// <summary>
    /// Whether the adopted copy is still the actor the tracker had at its index at adoption: the same tracked actor, not only the same index
    /// and address (a slot handed to another actor at the same address is the copy gone).
    /// </summary>
    bool StillThere(StandInActor copy);

    /// <summary>
    /// The adopted copy stops standing in, still there (<see cref="StillThere"/>): put back, meaning the remote pose is dropped (the Instant Pose
    /// edits on it forgotten with no undo step, those made on it while adopted too, its stash kept; the copy returns to its own animation frame),
    /// its model transform put back as at adoption and its motion freeze taken off only when it read off before any toggle of ours. What was
    /// kept for it goes either way.
    /// </summary>
    void Restore(StandInActor copy);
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

    /// <summary>The member's GPose copy the game made at a crowded spot stands in (<see cref="StandInStatus.Settled"/> once its freeze settled).</summary>
    Adopted,
}

/// <summary>One member's stand-in as the status shows it: the object index for Cloning, Ready, Mapped and Adopted.</summary>
internal sealed record StandInStatus(int Member, string Name, uint World, StandInState State, int? ObjectIndex, string? Problem)
{
    /// <summary>What the member's last update threw (a delete that failed, say), until one succeeds; tried again a second later.</summary>
    public string? Error { get; init; }

    /// <summary>Adopted: whether the copy's freeze settled, so it resolves.</summary>
    public bool Settled { get; init; }

    /// <summary>Ready or Adopted: resolved on a freeze given up on, still not frozen (a pose on it rides its animation).</summary>
    public bool NotFrozen { get; init; }

    /// <summary>Its member left (or isn't back after a lost connection): kept as it is for <see cref="StandIns.HoldMilliseconds"/>, for them to come back.</summary>
    public bool Held { get; init; }

    public string Text => (State switch
    {
        StandInState.WaitingForGPose => "waiting for GPose",
        StandInState.NotInView => "not in view",
        StandInState.Cloning => "cloning",
        StandInState.Ready => $"ready ({ObjectIndex})" + (NotFrozen ? ", not frozen" : ""),
        StandInState.Mapped => $"mapped ({ObjectIndex})",
        StandInState.Adopted => $"copy ({ObjectIndex})" + (!Settled ? ", freezing" : NotFrozen ? ", not frozen" : ""),
        StandInState.Conflict => "conflict",
        _ => $"couldn't clone: {Problem}",
    } + (Error != null ? $" (failed: {Error})" : "")) + (Held ? ", held for their return" : "");
}

/// <summary>
/// GPose Together's stand-ins for the other members' characters (gpose-together-map section 3.11): every tick (<see cref="Tick"/>, before the
/// session's) the members wanted (a hello, no conflict, not you, while you are in GPose) are compared with the stand-ins there. A member with
/// none gets an <c>AddWorld</c> clone of their overworld character (found by name and home world among indices 1 to 199, drawn), tried again a
/// second after a try that found nothing, was refused or landed outside the tracked actors (deleted at once); one that goes by itself (GPose's
/// end, a scene's Replace) is made again the same way; one whose member left, isn't wanted or is mapped by hand is deleted. While a clone stands, its source is hidden here (looked for again each
/// second once it unloaded, and hidden again when back; the clone's Penumbra link to it cut meanwhile and made again to where it is found) and shown again as soon as the clone goes, whatever made it go. Each clone counts as a stand-in from the moment it is made (<see cref="IsStandIn"/>, so it is never
/// sent as yours) and resolves (<see cref="Resolve"/>) only once Ready and Settled and its motion frozen (or the freeze given up on), as a pose
/// applied before the freeze takes is dragged by the animation until the freeze locks it in, and its body final for a tick after that
/// (<see cref="StandInFreeze.BodyWait"/>, an adopted copy's too), as one applied as the animation attaches lands off; once resolved, a thaw (a status add) never un-resolves
/// it. Its motion freeze is kept on every tick from Ready. One resolved on a freeze given up on that freezes later, or on a body given up on
/// whose body holds final later, raises <see cref="FrozeLate"/>, so the member's kept pose and model transform are applied to it again (what
/// landed meanwhile rode the animation, or landed off). A member mapped by hand
/// (<see cref="Map"/>) resolves to that actor instead, kept frozen too, never deleted here. At a crowded spot the game copies nearby players
/// into GPose itself, and the overworld character copied loses its draw object, so no clone can be made of it: a member's copy found there
/// (<see cref="IStandInGame.Copies"/>, looked for before every clone try and each second while a clone stands) is adopted as an automatic
/// mapping, their clone deleted first. It resolves, like a clone, only once its freeze settled (a copy made at GPose entry misses the first
/// toggle, and a pose applied before drifts); it goes back to the clone once gone, and when it stops standing in while still there (the member
/// leaves or isn't wanted, Together stops, a hand map replaces it) it is put back as it was (<see cref="IStandInGame.Restore"/>). In a lobby
/// (G5a, section 3.13), a member who leaves keeps their stand-in as it is for <see cref="HoldMilliseconds"/>, and while the session's connection is
/// being made again every stand-in is kept so; a hello naming the same character under another member id meanwhile takes the stand-in over as
/// it is (no clone again, no freeze again). Framework thread only. No game access: the offline tests compile this file.
/// </summary>
internal sealed class StandIns(IStandInGame game, Func<long>? clockMilliseconds = null, Action<string>? log = null) : IActorResolver
{
    /// <summary>How long after a try that found no source or was refused the next comes.</summary>
    public const long RetryMilliseconds = 1000;

    /// <summary>How long a stand-in is kept after its member left, for them to come back under another member id.</summary>
    public const long HoldMilliseconds = 30_000;

    private readonly Func<long> clock = clockMilliseconds ?? (() => Environment.TickCount64);
    private readonly Dictionary<int, Entry> entries = [];
    private bool gposing;

    private sealed class Entry(int member, string name, uint world)
    {
        // The member it stands in for: another id once the character comes back under one.
        public int Member = member;
        public readonly string Name = name;
        public readonly uint World = world;
        public bool Conflict;
        // Our clone, whether it was Ready and Settled with its freeze settled at the last tick (it resolves), whether its freeze ever settled
        // with its body final since (kept for that clone, or adopted copy) and the wait for that body, and the overworld character hidden for it.
        public StandInActor? Spawn;
        public bool Ready;
        public bool Frozen;
        public StandInFreeze.BodyWait Body;
        // The clone or adopted copy resolved, its freeze given up on and not on at the last tick (the status says so); and whether it was so
        // at any tick since it resolved, so a later freeze applies the member's pose again (FrozeLate).
        public bool NotFrozen;
        public bool RodeAnimation;
        public StandInActor? Source;
        // The actor mapped by hand, which stands in instead; or, Adopted, the member's GPose copy, mapped automatically (resolved once Frozen).
        public StandInActor? Mapped;
        public bool Adopted;
        // The clock's time from which the next try may come; why the last was refused, or whether it found no source.
        public long Due;
        // The clock's time from which the clone's link to its source is checked again, and the member's GPose copy looked for again.
        public long LinkDue;
        public long CopyDue;
        public string? Problem;
        public bool Missing;
        // What the last update threw, logged once, until one succeeds; the next try waits for Due.
        public string? Error;
        // The clock's time its member was last missing from: held as it is until HoldMilliseconds after; null while they are there.
        public long? LeftAt;
    }

    /// <summary>
    /// A member's stand-in (by their character's name and home world) resolved on a freeze given up on has frozen since, or resolved on a body
    /// given up on (<see cref="StandInFreeze.BodyWait"/>) has its body final since: what was applied to it rode its animation or landed on a body
    /// not final, so their kept pose and model transform go on it again. Raised in <see cref="Reconcile"/>.
    /// </summary>
    public event Action<string, uint>? FrozeLate;

    /// <summary>The members with a hello, by member id, as the last tick found them.</summary>
    public IReadOnlyList<StandInStatus> Statuses => [.. entries.Values.OrderBy(entry => entry.Member).Select(Status)];

    public StandInStatus? StatusOf(int member) => entries.TryGetValue(member, out var entry) ? Status(entry) : null;

    /// <summary>
    /// The stand-in of the character, once it is Ready and Settled and frozen (or its freeze given up on), its adopted GPose copy once frozen (or its freeze given up on), or
    /// the actor it is mapped to; null otherwise.
    /// </summary>
    public int? Resolve(string name, uint world)
    {
        foreach (var entry in entries.Values)
            if (!entry.Conflict && entry.Name == name && entry.World == world)
                return entry.Adopted ? entry.Ready ? entry.Mapped?.ObjectIndex : null
                    : entry.Mapped?.ObjectIndex ?? (entry.Ready ? entry.Spawn?.ObjectIndex : null);
        return null;
    }

    /// <summary>
    /// Whether the actor at the index stands in for a member (a clone from the moment it is made, an adopted GPose copy, or an actor mapped by
    /// hand): never yours to send.
    /// </summary>
    public bool IsStandIn(int objectIndex) => MemberOf(objectIndex) != null;

    /// <summary>
    /// The member's character (name and home world) the actor at the index stands in for, as <see cref="IsStandIn"/> tells a stand-in: the actor
    /// list shows it under that name and a scene saves it so. Only while the index still holds that actor: the clone itself
    /// (<see cref="IStandInGame.Alive"/>, by its spawn's identity), the adopted copy still there, the actor mapped by hand at its address; a new
    /// actor in a stand-in's slot before the next tick stands in for no one. Null for any other actor.
    /// </summary>
    public (string Name, uint World)? MemberOf(int objectIndex)
    {
        foreach (var entry in entries.Values)
            if (entry.Spawn is { } spawn && spawn.ObjectIndex == objectIndex && game.Alive(spawn) ||
                entry.Mapped is { } mapped && mapped.ObjectIndex == objectIndex && Holds(entry, mapped))
                return (entry.Name, entry.World);
        return null;
    }

    /// <summary>
    /// Once a tick on the framework thread, before the session's: joined, the stand-ins made to match its members, one whose member left held
    /// for <see cref="HoldMilliseconds"/>; reconnecting, every one held as it is; out of a lobby, none.
    /// </summary>
    public void Tick(TogetherSession session)
    {
        switch (session.State)
        {
            case TogetherState.Joined:
                Reconcile([.. session.Members.Where(member => member.Id != session.You)], hold: true);
                break;
            case TogetherState.Reconnecting:
                Hold();
                break;
            default:
                Reconcile([]);
                break;
        }
    }

    /// <summary>
    /// The stand-ins made to match <paramref name="members"/> (the others in the lobby). A stand-in whose member is gone goes over to a member
    /// whose hello names the same character, as it is; with <paramref name="hold"/>, one with no such member is kept for
    /// <see cref="HoldMilliseconds"/>, else it goes at once.
    /// </summary>
    public void Reconcile(IReadOnlyList<TogetherMember> members, bool hold = false)
    {
        gposing = game.InGPose;
        var now = clock();
        foreach (var entry in entries.Values.ToArray())
        {
            if (members.Any(member => member.Id == entry.Member && Names(member, entry)))
            {
                entry.LeftAt = null;
                continue;
            }
            // The character back under another member id (a lost connection, a reload): the stand-in carries over, nothing made again.
            if (members.FirstOrDefault(member => member.Id != entry.Member && !member.Refused && Names(member, entry) && !entries.ContainsKey(member.Id)) is { } heir)
            {
                entries.Remove(entry.Member);
                log?.Invoke($"GPose Together: member {entry.Member}'s stand-in goes over to member {heir.Id} (the same character).");
                entry.Member = heir.Id;
                entry.LeftAt = null;
                entries[heir.Id] = entry;
                continue;
            }
            if (hold && now - (entry.LeftAt ??= now) < HoldMilliseconds)
            {
                Guarded(entry, () => Step(entry, gposing && !entry.Conflict));
                continue;
            }
            if (Guarded(entry, () =>
                {
                    Remove(entry);
                    Unmap(entry);
                }))
                entries.Remove(entry.Member);
        }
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

    /// <summary>
    /// While the session's connection is being made again: every stand-in kept as it is (still frozen, its source still hidden, made again if
    /// GPose's end took it), none deleted, not even one whose member left before the drop (its 30 s run on, and it goes once back if they are up).
    /// </summary>
    public void Hold()
    {
        gposing = game.InGPose;
        foreach (var entry in entries.Values.ToArray())
            Guarded(entry, () => Step(entry, gposing && !entry.Conflict));
    }

    private static bool Names(TogetherMember member, Entry entry) => member.Hello is { } hello && hello.Name == entry.Name && hello.World == entry.World;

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
            entry.CopyDue = 0;
            game.Release(spawn);
            ShowSource(entry);
        }
        entry.Ready = false;
        entry.NotFrozen = false;
        // The actor mapped by hand or the adopted copy gone (or GPose ended, or the copy's slot handed to another actor): the member is back on
        // the automatic clone, nothing put back.
        if (entry.Mapped is { } mapped && !Holds(entry, mapped))
        {
            log?.Invoke(!entry.Adopted ? $"GPose Together: the actor {entry.Name} was mapped to at {mapped.ObjectIndex} went; back to automatic."
                : gposing ? $"GPose Together: {entry.Name}'s GPose copy at {mapped.ObjectIndex} went; back to the clone."
                : $"GPose Together: GPose ended; {entry.Name}'s GPose copy at {mapped.ObjectIndex} no longer stands in.");
            Unmap(entry);
        }
        // The adopted copy no longer wanted while still there (a conflict, GPose ending): put back as it was.
        if (!wanted && entry.Adopted)
            Unmap(entry);
        if (!wanted || entry.Mapped != null)
        {
            Remove(entry);
            if (wanted && entry.Mapped is { } hand)
            {
                // An adopted copy resolves once its freeze settles too, as a clone does (one made at GPose entry takes no toggle until its
                // body loads).
                // An actor mapped by hand (dev and Bridge only) resolves at once, frozen or not, and is never re-applied on a late freeze.
                if (entry.Adopted)
                    Settle(entry, hand);
                else
                    game.KeepFrozen(hand);
            }
            return;
        }
        if (entry.Spawn is { } live)
        {
            // Left by a delete that threw: tried again, its source not hidden behind it.
            if (Stray(entry, live))
                return;
            // The game copied the member into GPose after the clone was made: the copy stands in instead, looked for each second.
            var at = clock();
            if (at >= entry.CopyDue && Adopt(entry, at))
                return;
            // The source unloaded or its index was taken: forgotten, the clone's link to it cut, and the character looked for again each second
            // (back in view, it is linked and hidden again).
            if (entry.Source is { } source && !game.Hide(source, entry.Name, entry.World))
            {
                entry.Source = null;
                game.Unfollow(live);
            }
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
            // rides the animation.
            if (game.Ready(live))
                Settle(entry, live);
            return;
        }
        var now = clock();
        // No stand-in: the member's GPose copy is looked for before every clone try, so none is cloned beside it, and at once once a stand-in
        // went; each second otherwise (a scene load or GPose's own actors not there yet hold the clone up, not the copy).
        var cloneDue = !died && !game.Busy && now >= entry.Due;
        if ((cloneDue || now >= entry.CopyDue) && Adopt(entry, now))
            return;
        if (!cloneDue)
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
        entry.Body = default;
        entry.RodeAnimation = false;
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

    // The clone or adopted copy's freeze kept on, read after this tick's toggle: resolved once it settled and its body read final at a tick
    // since and this one (or that wait ran out), kept so a later thaw (a status add) or redraw never un-resolves it. Resolved on a freeze given
    // up on and frozen since, or resolved on a body given up on whose body held final since: the member's pose goes on it again (once for both
    // in one tick), on a frozen frame and a final body.
    private void Settle(Entry entry, StandInActor actor)
    {
        game.KeepFrozen(actor);
        var settled = game.FreezeSettled(actor);
        var frozen = game.Frozen(actor);
        var again = false;
        if (!entry.Frozen)
        {
            if (entry.Body.Passed(settled, game.BodyFinal(actor), clock(), out var gaveUp))
            {
                entry.Frozen = true;
                if (gaveUp)
                    log?.Invoke($"GPose Together: {entry.Name}'s stand-in at {actor.ObjectIndex} has no final body {StandInFreeze.BodyWait.GiveUpMilliseconds / 1000} s after its freeze settled; it resolves anyway (a pose on it may land off).");
            }
        }
        // Not in the tick it resolved: its body must hold final from a later one.
        else if (entry.Body.CameLate(game.BodyFinal(actor)))
        {
            log?.Invoke($"GPose Together: {entry.Name}'s stand-in at {actor.ObjectIndex} has its body final after all; their pose goes on it again.");
            again = true;
        }
        entry.Ready = entry.Frozen;
        entry.NotFrozen = entry.Ready && settled && !frozen;
        if (entry.NotFrozen)
            entry.RodeAnimation = true;
        else if (entry.RodeAnimation && frozen)
        {
            entry.RodeAnimation = false;
            log?.Invoke($"GPose Together: {entry.Name}'s stand-in at {actor.ObjectIndex} froze; their pose goes on it again.");
            again = true;
        }
        if (again)
            FrozeLate?.Invoke(entry.Name, entry.World);
    }

    // The member's GPose copy, the first that stands in for no one yet (never our clone, nor an actor mapped to another member), adopted: their
    // clone deleted first (its source shown, its link going with it; a delete that throws leaves the clone standing in), what the copy has now
    // kept to be put back, its freeze kept on from the next tick. Looked for again a second later when there is none. Whether it was.
    private bool Adopt(Entry entry, long now)
    {
        entry.CopyDue = now + RetryMilliseconds;
        (StandInActor Copy, int Source)? found = null;
        foreach (var candidate in game.Copies(entry.Name, entry.World))
            if (!IsStandIn(candidate.Copy.ObjectIndex))
            {
                found = candidate;
                break;
            }
        if (found is not { } pick)
            return false;
        Remove(entry);
        entry.Mapped = pick.Copy;
        entry.Adopted = true;
        entry.Frozen = false;
        entry.Body = default;
        entry.RodeAnimation = false;
        entry.Problem = null;
        entry.Missing = false;
        game.Adopt(pick.Copy);
        log?.Invoke($"GPose Together: {entry.Name}'s GPose copy at {pick.Copy.ObjectIndex} stands in (from overworld {pick.Source}).");
        return true;
    }

    /// <summary>
    /// Maps the member to the tracked GPose actor at the index (200 to 439, not your copy) in place of the automatic clone, which goes at the
    /// next tick, or of their adopted GPose copy, put back as it was at once. Why not, or null.
    /// </summary>
    public string? Map(int member, int objectIndex)
    {
        if (!entries.TryGetValue(member, out var entry))
            return $"No other member {member} with a hello is in the lobby.";
        if (objectIndex is < GPoseIndices.Special or > GPoseIndices.Last || game.Tracked(objectIndex) is not { } actor)
            return $"No tracked GPose actor is at {objectIndex}: give one at {GPoseIndices.Special} to {GPoseIndices.Last}, not your copy.";
        if (entry.Spawn?.ObjectIndex == objectIndex)
            return $"That is {entry.Name}'s own stand-in already.";
        if (entry.Adopted && entry.Mapped?.ObjectIndex == objectIndex)
            return $"That is {entry.Name}'s own GPose copy, standing in already.";
        if (entries.Values.FirstOrDefault(other => other != entry && (other.Spawn?.ObjectIndex == objectIndex || other.Mapped?.ObjectIndex == objectIndex)) is { } taken)
            return $"That actor stands in for {taken.Name}.";
        if (entry.Mapped != actor)
            Unmap(entry);
        entry.Mapped = actor;
        return null;
    }

    /// <summary>
    /// The member back on the automatic clone; the actor they were mapped to stays. An adopted GPose copy is automatic already and stays
    /// (released, it would be adopted again with its pose wiped). Why not, or null.
    /// </summary>
    public string? Auto(int member)
    {
        if (!entries.TryGetValue(member, out var entry))
            return $"No other member {member} with a hello is in the lobby.";
        if (!entry.Adopted)
            Unmap(entry);
        return null;
    }

    /// <summary>Every clone deleted, every source shown and every adopted copy put back as it was (Together stops); the actors mapped by hand stay.</summary>
    public void Clear()
    {
        foreach (var entry in entries.Values)
        {
            Remove(entry);
            Unmap(entry);
        }
        entries.Clear();
    }

    // The member went, isn't wanted or is mapped (by hand, or to their adopted copy): their clone goes, and its source is shown even when the delete throws. The clone stays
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

    // The mapping ends: one by hand leaves the actor as it is (yours); an adopted copy still there at its address is put back as it was, one gone
    // is just released. The clone (or a copy) may come again at once.
    private void Unmap(Entry entry)
    {
        if (entry.Mapped is not { } mapped)
            return;
        var adopted = entry.Adopted;
        entry.Mapped = null;
        entry.Adopted = false;
        entry.Due = 0;
        entry.CopyDue = 0;
        if (adopted)
        {
            entry.Ready = false;
            entry.Frozen = false;
            entry.Body = default;
            entry.NotFrozen = false;
            entry.RodeAnimation = false;
        }
        try
        {
            if (adopted && game.StillThere(mapped))
            {
                game.Restore(mapped);
                log?.Invoke($"GPose Together: {entry.Name}'s GPose copy at {mapped.ObjectIndex} no longer stands in; put back as it was.");
            }
        }
        finally
        {
            game.Release(mapped);
        }
    }

    // Whether the mapped actor is still there: an actor mapped by hand at its index and address, an adopted copy the same tracked actor too.
    private bool Holds(Entry entry, StandInActor mapped) =>
        entry.Adopted ? game.StillThere(mapped) : game.Tracked(mapped.ObjectIndex) == mapped;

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
            : entry.Mapped != null ? entry.Adopted ? StandInState.Adopted : StandInState.Mapped
            : !gposing ? StandInState.WaitingForGPose
            : entry.Spawn != null ? entry.Ready ? StandInState.Ready : StandInState.Cloning
            : entry.Problem != null ? StandInState.Failed
            : StandInState.NotInView;
        return new StandInStatus(entry.Member, entry.Name, entry.World, state, entry.Mapped?.ObjectIndex ?? entry.Spawn?.ObjectIndex, entry.Problem)
        {
            Error = entry.Error,
            Settled = entry.Adopted && entry.Ready,
            NotFrozen = entry.NotFrozen,
            Held = entry.LeftAt != null,
        };
    }
}
