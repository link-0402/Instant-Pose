using System.Numerics;

namespace InstantPose.Game;

/// <summary>One festival slot (<c>GameMain.Festival</c>): its id and phase; id 0 is an empty slot.</summary>
internal readonly record struct WorldFestival(ushort Id, ushort Phase);

/// <summary>The festival slots' rules: their count, the order the game's calls take them in, and how a change lays them out. No game access.</summary>
internal static class FestivalSlots
{
    /// <summary>
    /// The game's slot count: ClientStructs' <c>GameMain.ActiveFestivals</c>, <c>QueuedFestivals</c> and <c>LayoutManager.ActiveFestivals</c> are
    /// eight-slot arrays (7.58.1.9524), and <c>SetActiveFestivals</c> and <c>QueueActiveFestivals</c> take eight festivals.
    /// </summary>
    public const int Count = 8;

    /// <summary>
    /// The phase a festival is put on with when none is given: Brio's (<c>AddFestival(festival, phase = 1)</c>); the list's phases start at 1.
    /// </summary>
    public const ushort DefaultPhase = 1;

    /// <summary>
    /// The slots in the order <c>GameMain.SetActiveFestivals</c> and <c>QueueActiveFestivals</c> take them: slot 0 as their festival1, slot 7 as
    /// festival8. Offline (current exe, 2026-12-04) 0x607620 stores its n-th festival argument in <c>ActiveFestivals[n - 1]</c> (+4 each from
    /// <c>GameMain</c>+0) and 0x605090 in <c>QueuedFestivals[n - 1]</c> (+0x80). Brio passes slots 0, 4, 1, 5, 2, 6, 3, 7
    /// (<c>FestivalService.cs:172-176</c>), which puts its slot 4 in the game's slot 1 and so on (p6-map open check 8 reads them back).
    /// </summary>
    public static WorldFestival[] Arguments(IReadOnlyList<WorldFestival> slots) =>
        slots.Count == Count ? [.. slots] : throw new ArgumentException($"A festival set has {Count} slots, not {slots.Count}.");

    /// <summary>
    /// The slots after a change from <paramref name="current"/> to the festivals <paramref name="wanted"/>: a festival still wanted stays in its
    /// slot with the wanted phase, one no longer wanted leaves its slot empty (the rest don't move), and a new one takes the first empty slot, in
    /// the order wanted. <paramref name="wanted"/> holds at most <see cref="Count"/> festivals, none with id 0 and each id once.
    /// </summary>
    public static WorldFestival[] Arrange(IReadOnlyList<WorldFestival> current, IReadOnlyList<WorldFestival> wanted)
    {
        var next = new WorldFestival[Count];
        var placed = new HashSet<ushort>();
        for (var slot = 0; slot < Count && slot < current.Count; slot++)
        {
            var id = current[slot].Id;
            if (id == 0 || placed.Contains(id))
                continue;
            foreach (var want in wanted)
                if (want.Id == id)
                {
                    next[slot] = want;
                    placed.Add(id);
                    break;
                }
        }
        foreach (var want in wanted)
        {
            if (!placed.Add(want.Id))
                continue;
            var empty = Array.FindIndex(next, slot => slot.Id == 0);
            if (empty < 0)
                throw new ArgumentException($"More than {Count} festivals.");
            next[empty] = want;
        }
        return next;
    }

    /// <summary>The ids a change from <paramref name="current"/> to <paramref name="next"/> puts on, takes off and gives another phase.</summary>
    public static (ushort[] Added, ushort[] Removed, ushort[] Rephased) Changes(IReadOnlyList<WorldFestival> current, IReadOnlyList<WorldFestival> next)
    {
        var before = Phases(current);
        var after = Phases(next);
        return ([.. after.Keys.Where(id => !before.ContainsKey(id)).Order()], [.. before.Keys.Where(id => !after.ContainsKey(id)).Order()],
            [.. after.Keys.Where(id => before.TryGetValue(id, out var phase) && phase != after[id]).Order()]);
    }

    private static Dictionary<ushort, ushort> Phases(IReadOnlyList<WorldFestival> slots)
    {
        var phases = new Dictionary<ushort, ushort>();
        foreach (var slot in slots)
            if (slot.Id != 0)
                phases.TryAdd(slot.Id, slot.Phase);
        return phases;
    }
}

/// <summary>
/// The festival set waiting for the layout (p6-map row 128, Brio's queue in <c>FestivalService.cs</c>, <c>OnFrameworkUpdate</c>, GPL-3.0): one
/// set, the latest asked for, with the zone it was asked in. It goes to <c>GameMain.SetActiveFestivals</c> as soon as the active layout's
/// <c>FestivalStatus</c> is 0 or 5: offline (2026-12-04) <c>LayoutManager.SetActiveFestivals</c> (0x7176B0) takes a new set at once only then
/// (status 1 after) and otherwise parks it in its <c>NewFestivals</c>; a set equal to the layout's makes it 5. A set already active isn't sent
/// again. On unload, with no tick to wait for, what still waits goes to the game's own <c>QueueActiveFestivals</c> (0x605090), which applies it
/// at once unless a game state of its own defers it (Brio's dispose path). Another zone drops it: the zone loads its own festivals. Owned by
/// <see cref="WorldBaseline"/>, ticked by the session in and out of GPose (a restore after GPose ended waits here). No game access: the offline
/// tests compile this file. Framework thread only.
/// </summary>
internal sealed class FestivalQueue(IWorldGame game, Action<string>? warn = null)
{
    /// <summary>The set waiting for the layout, or null.</summary>
    public WorldFestival[]? Pending { get; private set; }

    /// <summary>The zone <see cref="Pending"/> was asked in.</summary>
    public uint PendingTerritory { get; private set; }

    /// <summary>The set waiting in this zone, or null (none, or one from another zone, which never goes on).</summary>
    public WorldFestival[]? PendingHere => Pending != null && PendingTerritory == game.Territory ? Pending : null;

    /// <summary>Whether the layout takes a set now: its <c>FestivalStatus</c> 0 (none yet) or 5 (settled); null (no layout) waits.</summary>
    public static bool Idle(uint? status) => status is 0 or 5;

    /// <summary>Asks for <paramref name="slots"/> (replacing one still waiting): sent now when the layout is idle, else at a later tick. True when sent.</summary>
    public bool Request(IReadOnlyList<WorldFestival> slots)
    {
        Pending = FestivalSlots.Arguments(slots);
        PendingTerritory = game.Territory;
        return Step();
    }

    /// <summary>Sends the waiting set once the layout is idle, in the zone it was asked in; dropped in another zone. True when it went (or was active already).</summary>
    public bool Step()
    {
        if (Pending is not { } slots)
            return false;
        if (game.Territory != PendingTerritory)
        {
            Pending = null;
            warn?.Invoke($"The zone changed: the festival set waiting for zone {PendingTerritory} was dropped.");
            return false;
        }
        if (!Idle(game.ReadFestivalStatus()))
            return false;
        // Taken off first: a call that throws isn't tried again every tick.
        Pending = null;
        if (game.ReadFestivals() is { } active && active.SequenceEqual(slots))
            return true;
        game.SetFestivals(slots);
        return true;
    }

    /// <summary>Forgets the waiting set (a zone change, logout).</summary>
    public void Drop() => Pending = null;

    /// <summary>On unload: the set still waiting in this zone goes to the game's own queue. True when one went.</summary>
    public bool Flush()
    {
        var slots = PendingHere;
        Pending = null;
        if (slots == null)
            return false;
        game.QueueFestivals(slots);
        return true;
    }
}

/// <summary>
/// The festivals (p6-map row 128, decision 2: in, Brio's list with unsafe entries hidden, Brio's interactive-area rule kept, GPose only, the set
/// found put back), Brio's design (<c>Game/World/FestivalService.cs</c> and <c>UI/Widgets/World/FestivalWidget.cs</c>, GPL-3.0): up to
/// <see cref="FestivalSlots.Count"/> festivals with a phase each, through the game's own calls (<see cref="FestivalQueue"/>), only on the
/// client's layout. A change builds on the set already waiting, else the game's (Brio builds on the game's, so a second change before the layout
/// takes the first loses it), and keeps every untouched slot as it is, unsafe or unlisted ones included (the game's own festivals stay on).
/// Refused, before the touch: outside GPose; a festival put on or given a phase that the list lacks or marks unsafe; any festival changed (put
/// on, taken off or re-phased) whose interactive area holds your character in this zone, or when your character's position can't be read there.
/// The first change touches <see cref="WorldParts.Festivals"/>, so the baseline keeps the set found and puts it back on a release, GPose end and
/// unload in the same zone, and drops it on a zone change and logout. No game access: the offline tests compile this file. Framework thread only.
/// </summary>
/// <param name="playerSpot">Your character's place on the ground (world X and Z), or null when it can't be read.</param>
internal sealed class WorldFestivalEdits(IWorldGame game, WorldBaseline baseline, FestivalCatalog catalog, Func<bool> gposing, Func<Vector2?> playerSpot)
{
    public const string NotGPosing = "Enter GPose first: festivals can be changed only in GPose, and they go back when it ends.";

    public const string Unreadable = "The festivals can't be read.";

    public FestivalCatalog Catalog => catalog;

    /// <summary>Whether the festivals were changed and not given back yet.</summary>
    public bool Changed => (baseline.Touched & WorldParts.Festivals) != 0;

    /// <summary>The slots as they are or are about to be: the set waiting for the layout, else the game's; null when they can't be read.</summary>
    public WorldFestival[]? Slots => baseline.FestivalQueue.PendingHere ?? game.ReadFestivals();

    /// <summary>Whether a set is waiting for the layout.</summary>
    public bool Waiting => baseline.FestivalQueue.PendingHere != null;

    /// <summary>Makes the festivals <paramref name="wanted"/> the ones on, each with its phase (<see cref="FestivalSlots.Arrange"/>); null, or why not.</summary>
    public string? Set(IReadOnlyList<WorldFestival> wanted)
    {
        if (!gposing())
            return NotGPosing;
        if (wanted.Count > FestivalSlots.Count)
            return $"At most {FestivalSlots.Count} festivals can be on at once, not {wanted.Count}.";
        if (wanted.Any(festival => festival.Id == 0))
            return "Festival 0 is no festival.";
        if (wanted.GroupBy(festival => festival.Id).FirstOrDefault(group => group.Count() > 1) is { } twice)
            return $"Festival {twice.Key} is listed twice.";
        if (Slots is not { } current)
            return Unreadable;
        var next = FestivalSlots.Arrange(current, wanted);
        var (added, removed, rephased) = FestivalSlots.Changes(current, next);
        foreach (var id in added.Concat(rephased))
            if (!catalog.IsOffered(id))
                return catalog.Find(id) is { Unsafe: true }
                    ? $"{catalog.Name(id)} ({id}) is marked unsafe in Brio's list, so it isn't put on."
                    : $"Festival {id} isn't in the festival list.";
        if (AreaProblem([.. added, .. removed, .. rephased]) is { } why)
            return why;
        if (added.Length + removed.Length + rephased.Length == 0)
            return null;
        if (!Changed && !baseline.Touch(WorldParts.Festivals))
            return Unreadable;
        baseline.FestivalQueue.Request(next);
        return null;
    }

    /// <summary>Puts <paramref name="id"/> on with <paramref name="phase"/> (default <see cref="FestivalSlots.DefaultPhase"/>), or gives it that phase when it is on already; null, or why not.</summary>
    public string? Add(ushort id, ushort? phase = null)
    {
        if (!gposing())
            return NotGPosing;
        if (Slots is not { } current)
            return Unreadable;
        var on = current.Where(slot => slot.Id != 0).ToList();
        var index = on.FindIndex(slot => slot.Id == id);
        if (index >= 0)
        {
            if (phase is not { } newPhase || on[index].Phase == newPhase)
                return null;
            on[index] = new WorldFestival(id, newPhase);
        }
        else if (on.Count >= FestivalSlots.Count)
            return $"Every festival slot is taken ({FestivalSlots.Count}); take one off first.";
        else
            on.Add(new WorldFestival(id, phase ?? FestivalSlots.DefaultPhase));
        return Set(on);
    }

    /// <summary>Takes <paramref name="id"/> off; null, or why not.</summary>
    public string? Remove(ushort id)
    {
        if (!gposing())
            return NotGPosing;
        if (Slots is not { } current)
            return Unreadable;
        if (!current.Any(slot => slot.Id == id && id != 0))
            return $"Festival {id} isn't on.";
        return Set([.. current.Where(slot => slot.Id != 0 && slot.Id != id)]);
    }

    /// <summary>Gives the festivals back: the set found at the first change, while the zone is still the one it was found in.</summary>
    public WorldRestore Release(string reason) => baseline.Release(WorldParts.Festivals, reason);

    /// <summary>Brio's rule: why a change to <paramref name="ids"/> is refused where your character stands, or null.</summary>
    private string? AreaProblem(ushort[] ids)
    {
        var territory = game.Territory;
        foreach (var id in ids)
        {
            if (catalog.Find(id)?.Area is not { } area || area.Territory != territory)
                continue;
            if (playerSpot() is not { } spot)
                return $"{catalog.Name(id)} has an interactive area in this zone, and your character's position can't be read.";
            if (FestivalCatalog.Inside(spot, area.Polygon))
                return $"{catalog.Name(id)} can't be changed here: {area.Reason}. Leave that area first.";
        }
        return null;
    }
}
