namespace InstantPose.Game;

/// <summary>One status an actor has now, as the game holds it: the slot (0 to 59), its row in the Status sheet, its param, the seconds left and the object that gave it.</summary>
internal readonly record struct StatusSlot(int Slot, ushort Id, ushort Param = 0, float Remaining = 0, ulong Source = 0);

/// <summary>A status listed for an actor, and whether Instant Pose added it.</summary>
internal readonly record struct ActorStatus(StatusSlot Status, bool Ours);

/// <summary>
/// A status Instant Pose added: its id, the slot it was last seen in, and whether the game has shown it yet (<see cref="Seen"/>; until then it
/// is waiting, counted in <see cref="Waited"/> ticks), and the add that made it ours (<see cref="Added"/>, never the same for two adds).
/// </summary>
internal readonly record struct OwnedStatus(ushort Id, int Slot, bool Seen, int Waited = 0, long Added = 0);

/// <summary>What the statuses need from the game (<c>StatusGame</c>). Framework thread only.</summary>
internal interface IStatusGame
{
    bool InGPose { get; }

    /// <summary>Why status effects are off, or null: the game's add or remove function wasn't found.</summary>
    string? Problem { get; }

    /// <summary>Whether a tracked actor sits at the index with this address.</summary>
    bool Tracked(ActorId actor);

    /// <summary>Why the actor's statuses can't be changed or read, or null (Brio offers them on player characters and battle NPCs only).</summary>
    string? Refusal(ActorId actor);

    /// <summary>The status's name in the Status sheet, or null when the sheet has no such row.</summary>
    string? Name(ushort id);

    /// <summary>The statuses the actor has now, slot by slot, the empty ones left out; null when they can't be read.</summary>
    IReadOnlyList<StatusSlot>? Read(ActorId actor);

    /// <summary>The game's add, local only.</summary>
    void Add(ActorId actor, ushort id);

    /// <summary>The game's remove of the status in one slot, local only.</summary>
    void Remove(ActorId actor, int slot);
}

/// <summary>
/// The status effects Instant Pose added to GPose actors, by object index and address, for one GPose session. Brio's design
/// (<c>Capabilities/Actor/StatusEffectCapability.cs</c> and <c>UI/Widgets/Actor/StatusEffectsWidget.cs</c>, GPL-3.0): any status from the
/// Status sheet added to a battle character, and any status it has removed, local only. Brio keeps no record of what it added and never
/// removes anything by itself; here what was added is kept, so that it goes again (<see cref="RemoveOurs()"/>) when GPose ends, on unload and
/// on Clear. A status counts as ours only when it wasn't on the actor before the add and the game showed it after: one the actor had already is
/// refused, one the game takes off by itself stops being ours (<see cref="Step"/>), and one that never shows is let go. Any status may still be
/// removed by the user's own explicit <see cref="Remove"/>, as in Brio. An actor that went is forgotten with no game call
/// (<see cref="ForgetActor"/>). A game call that throws is caught: the change is refused with why, and a cleanup carries on with the rest.
/// Each game call is local; in a GPose Together lobby the ones ours on an actor you own are sent to the members (<c>ChangeFeed</c>), and
/// theirs are added here through this same list (<c>StatusSync</c>). No game access: the offline tests compile this file.
/// </summary>
internal sealed class ActorStatuses(IStatusGame game, Action<string>? warn = null)
{
    /// <summary>How many ticks an added status may take to show before it is let go as not added.</summary>
    public const int PendingTicks = 30;

    private readonly SortedDictionary<int, (nint Address, List<OwnedStatus> Ours)> owned = [];
    private long adds;

    /// <summary>Goes up on every change to what is ours.</summary>
    public int Version { get; private set; }

    /// <summary>Whether GPose runs, where statuses can be changed (ours come off as it ends).</summary>
    public bool InGPose => game.InGPose;

    /// <summary>The statuses ours on every actor, shown or waiting.</summary>
    public int Count => owned.Values.Sum(kept => kept.Ours.Count);

    /// <summary>Every actor with a status of ours, by object index.</summary>
    public IEnumerable<(ActorId Actor, IReadOnlyList<OwnedStatus> Ours)> All =>
        owned.Select(pair => (new ActorId(pair.Key, pair.Value.Address), (IReadOnlyList<OwnedStatus>)pair.Value.Ours));

    /// <summary>The actor's statuses that are ours, shown or waiting.</summary>
    public IReadOnlyList<OwnedStatus> Ours(ActorId actor) => OursOf(actor) ?? (IReadOnlyList<OwnedStatus>)[];

    /// <summary>The status's name in the Status sheet, or "Status 12" when the sheet has no such row.</summary>
    public string Name(ushort id) => game.Name(id) is { Length: > 0 } name ? name : $"Status {id}";

    /// <summary>Why the actor's statuses can't be changed now, or null.</summary>
    public string? Refusal(ActorId actor)
    {
        if (game.Problem != null)
            return "Status effects are unavailable.";
        if (!game.InGPose)
            return "Status effects only work in GPose.";
        if (!game.Tracked(actor))
            return "The actor is gone.";
        return game.Refusal(actor);
    }

    /// <summary>The statuses the actor has now, each marked when it is ours; null when they can't be read.</summary>
    public IReadOnlyList<ActorStatus>? List(ActorId actor)
    {
        if (!game.Tracked(actor) || game.Refusal(actor) != null || TryRead(actor) is not { } now)
            return null;
        var ours = OursOf(actor);
        return [.. now.Select(status => new ActorStatus(status, ours != null && Claimed(ours, now, status)))];
    }

    /// <summary>Adds the status to the actor; why not, or null. One the actor has already is refused and never becomes ours.</summary>
    public string? Add(ActorId actor, ushort id)
    {
        if (Refusal(actor) is { } refused)
            return refused;
        if (id == 0)
            return "Pick a status.";
        if (game.Name(id) == null)
            return $"Status {id} doesn't exist.";
        if (TryRead(actor) is not { } before)
            return "Couldn't read the actor's statuses.";
        if (before.Any(status => status.Id == id))
            return $"The actor already has {Name(id)} ({id}).";
        if (OursOf(actor)?.Any(own => own.Id == id) == true)
            return $"{Name(id)} ({id}) is being added.";
        try
        {
            game.Add(actor, id);
        }
        catch (Exception error)
        {
            return $"Couldn't add the status: {error.Message}";
        }
        // Read back: shown now, it is ours at its slot; not shown yet, it waits a few ticks for the game (Step).
        var mark = TryRead(actor) is { } after && Find(after, id, -1) is { } shown ? new OwnedStatus(id, shown.Slot, true, 0, ++adds) : new OwnedStatus(id, -1, false, 0, ++adds);
        if (!owned.TryGetValue(actor.ObjectIndex, out var kept) || kept.Address != actor.Address)
            owned[actor.ObjectIndex] = kept = (actor.Address, []);
        kept.Ours.Add(mark);
        Version++;
        return null;
    }

    /// <summary>
    /// The user's own removal of a status the actor has, ours or not, as Brio's remove button; why not, or null. With <paramref name="slot"/>,
    /// the status in that slot; else ours first, then the first slot holding it. One of the game's isn't put back.
    /// </summary>
    public string? Remove(ActorId actor, ushort id, int? slot = null)
    {
        if (Refusal(actor) is { } refused)
            return refused;
        if (TryRead(actor) is not { } now)
            return "Couldn't read the actor's statuses.";
        var ours = OursOf(actor);
        var mark = ours?.FindIndex(own => own.Id == id) ?? -1;
        StatusSlot? target = slot is { } wanted
            ? now.FirstOrDefault(status => status.Slot == wanted && status.Id == id) is { Id: not 0 } atSlot ? atSlot : null
            : (mark >= 0 ? Find(now, id, ours![mark].Slot) : null) ?? Find(now, id, -1);
        if (target is not { } found)
            return slot is { } s ? $"Slot {s} doesn't hold {Name(id)} ({id})." : $"The actor doesn't have {Name(id)} ({id}).";
        try
        {
            game.Remove(actor, found.Slot);
        }
        catch (Exception error)
        {
            return $"Couldn't remove the status: {error.Message}";
        }
        // Read back first: ours stops being ours only once the slot it sits in no longer holds it. Still there (or not read), the mark stays
        // and Step lets it go when the game takes it off later.
        var after = TryRead(actor);
        var gone = after != null && !after.Any(status => status.Slot == found.Slot && status.Id == id);
        if (gone && mark >= 0 && Find(now, id, ours![mark].Slot)?.Slot == found.Slot)
        {
            ours.RemoveAt(mark);
            Drop(actor.ObjectIndex);
            Version++;
        }
        return after != null && !gone ? $"The game hasn't removed {Name(id)} ({id}) yet." : null;
    }

    /// <summary>Removes the statuses ours on one actor (Clear); how many came off. One still on it after the game's remove stays ours. Never throws.</summary>
    public int RemoveOurs(ActorId actor)
    {
        if (OursOf(actor) == null)
            return 0;
        var (removed, left) = RemoveFrom(actor);
        if (left.Count > 0)
            owned[actor.ObjectIndex] = (actor.Address, left);
        else
            owned.Remove(actor.ObjectIndex);
        Version++;
        return removed;
    }

    /// <summary>
    /// Removes every status ours from every actor still there, as when GPose ends (still on its first frame without it) and on unload, then
    /// keeps none; how many came off. Only a status still shown is removed, and only on a tracked actor the game side allows. Never throws.
    /// </summary>
    public int RemoveOurs()
    {
        if (owned.Count == 0)
            return 0;
        var removed = 0;
        foreach (var (index, kept) in owned.ToList())
            removed += RemoveFrom(new ActorId(index, kept.Address)).Removed;
        owned.Clear();
        Version++;
        return removed;
    }

    /// <summary>
    /// The tracker dropped the actor at the index: what was ours on it is forgotten, with no game call. The game hands the slot out again at the
    /// same address, so only this keeps the next actor there from having its statuses taken for ours.
    /// </summary>
    public void ForgetActor(int objectIndex)
    {
        if (owned.Remove(objectIndex))
            Version++;
    }

    /// <summary>Forgets everything ours with no game call (the session's last drop, after the actors are let go).</summary>
    public void Forget()
    {
        if (owned.Count == 0)
            return;
        owned.Clear();
        Version++;
    }

    /// <summary>
    /// Once a tick: each status ours is looked for. Shown, its slot is noted; gone after it was shown, the game or someone else took it off and it
    /// stops being ours (a later one of the same id is the game's); never shown within <see cref="PendingTicks"/>, it is let go as not added.
    /// Nothing outside GPose (the session removes ours as GPose ends).
    /// </summary>
    public void Step()
    {
        if (owned.Count == 0 || !game.InGPose)
            return;
        var changed = false;
        foreach (var (index, kept) in owned.ToList())
        {
            var actor = new ActorId(index, kept.Address);
            if (!game.Tracked(actor) || TryRead(actor) is not { } now)
                continue;
            for (var i = kept.Ours.Count - 1; i >= 0; i--)
            {
                var own = kept.Ours[i];
                if (Find(now, own.Id, own.Slot) is { } shown)
                {
                    if (!own.Seen)
                    {
                        kept.Ours[i] = own with { Slot = shown.Slot, Seen = true, Waited = 0 };
                        changed = true;
                    }
                }
                else if (own.Seen || own.Waited + 1 >= PendingTicks)
                {
                    if (!own.Seen)
                        warn?.Invoke($"Status {own.Id} never showed on actor {index}; it isn't counted as added.");
                    kept.Ours.RemoveAt(i);
                    changed = true;
                }
                else
                    kept.Ours[i] = own with { Waited = own.Waited + 1 };
            }
            Drop(index);
        }
        if (changed)
            Version++;
    }

    private List<OwnedStatus>? OursOf(ActorId actor) =>
        owned.TryGetValue(actor.ObjectIndex, out var kept) && kept.Address == actor.Address ? kept.Ours : null;

    private void Drop(int index)
    {
        if (owned.TryGetValue(index, out var kept) && kept.Ours.Count == 0)
            owned.Remove(index);
    }

    /// <summary>
    /// Ours on one actor taken off, each call in its own try, then read again: how many the game took off, and the ones of ours still on it
    /// (a call that threw or didn't take). Nothing is called on an actor no longer tracked or allowed. The store's entry is left for the caller.
    /// </summary>
    private (int Removed, List<OwnedStatus> Left) RemoveFrom(ActorId actor)
    {
        var left = new List<OwnedStatus>();
        if (OursOf(actor) is not { Count: > 0 } ours)
            return (0, left);
        try
        {
            if (!game.Tracked(actor) || game.Refusal(actor) != null || TryRead(actor) is not { } now)
                return (0, left);
            var called = new List<OwnedStatus>();
            foreach (var own in ours)
            {
                if (Find(now, own.Id, own.Slot) is not { } shown)
                    continue;
                try
                {
                    game.Remove(actor, shown.Slot);
                    called.Add(own with { Slot = shown.Slot });
                }
                catch (Exception error)
                {
                    warn?.Invoke($"Could not remove status {own.Id} from actor {actor.ObjectIndex}: {error.Message}");
                    left.Add(own with { Slot = shown.Slot });
                }
            }
            // A read that fails counts the calls that returned.
            var after = called.Count > 0 ? TryRead(actor) : null;
            var removed = 0;
            foreach (var own in called)
            {
                if (after?.Any(status => status.Slot == own.Slot && status.Id == own.Id) == true)
                {
                    warn?.Invoke($"Status {own.Id} is still on actor {actor.ObjectIndex} after the game's remove.");
                    left.Add(own);
                }
                else
                    removed++;
            }
            return (removed, left);
        }
        catch (Exception error)
        {
            warn?.Invoke($"Could not remove the statuses added to actor {actor.ObjectIndex}: {error.Message}");
            return (0, left);
        }
    }

    private IReadOnlyList<StatusSlot>? TryRead(ActorId actor)
    {
        try
        {
            return game.Read(actor);
        }
        catch (Exception error)
        {
            warn?.Invoke($"Could not read actor {actor.ObjectIndex}'s statuses: {error.Message}");
            return null;
        }
    }

    /// <summary>
    /// The status with the id in the slot noted, else null; with no slot noted (-1: an add the game hasn't shown yet), the first slot holding
    /// it. The game's remove clears its slot in place and its add takes the first empty one (read from the game's code), so a slot never
    /// moves: one of ours gone from its slot is gone, and another of the same id elsewhere isn't ours.
    /// </summary>
    private static StatusSlot? Find(IReadOnlyList<StatusSlot> now, ushort id, int slot)
    {
        foreach (var status in now)
            if (status.Id == id && (slot < 0 || status.Slot == slot))
                return status;
        return null;
    }

    /// <summary>Whether a listed status is the one of ours: its id ours, in the slot noted.</summary>
    private static bool Claimed(List<OwnedStatus> ours, IReadOnlyList<StatusSlot> now, StatusSlot status) =>
        ours.Any(own => own.Id == status.Id && Find(now, own.Id, own.Slot)?.Slot == status.Slot);
}
