using System.Numerics;
using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The festivals (P6.4b) on a fake game: Brio's list as embedded (its counts, phases, unsafe entries and areas); the unsafe and unlisted ones
/// hidden and refused but kept when the game has them on; Brio's even-odd area test on a square and on the concave Moonfire Faire polygon, and
/// the rule on every festival a change touches, never on the put back; the slots handed to the game in order (not Brio's 0, 4, 1, 5...), kept
/// in place by a change; the queue that waits for the layout (status 0 or 5), keeps only the latest set, builds a second change on the first,
/// skips a set already on, drops one from another zone and hands what still waits to the game's own queue on unload; the set found at the
/// first change (the one still waiting, if any) put back on a release, GPose's end and unload, and dropped on a zone change, on logout and in
/// another zone.
/// </summary>
internal static class WorldFestivalScenarios
{
    public static void Run()
    {
        Scenarios.Run(EmbeddedList);
        Scenarios.Run(UnsafeHidden);
        Scenarios.Run(AreaPolygon);
        Scenarios.Run(AreaRule);
        Scenarios.Run(SlotOrder);
        Scenarios.Run(SlotsKeptInPlace);
        Scenarios.Run(QueueWaitsForLayout);
        Scenarios.Run(QueueLatestWins);
        Scenarios.Run(QueueOtherZone);
        Scenarios.Run(Refusals);
        Scenarios.Run(FoundSetGoesBack);
        Scenarios.Run(UnloadUsesGameQueue);
        Scenarios.Run(PlaceGoneDrops);
        Scenarios.Run(FoundWhilePutBackWaits);
    }

    private const uint Limsa = 129;
    private const uint CostaDelSol = 137;
    private const ushort Moonfire2022 = 126;
    private const ushort Heavensturn2024 = 149;
    private const ushort StarlightUnsafe = 258;
    private static readonly Vector2 InsideFaire = new(750, 500);
    private static readonly Vector2 OutsideFaire = new(400, 500);

    /// <summary>The set the game had on in a housing interior, round 1 in game (2026-12-04): 257 (unsafe in the list), 147 and 256 (not in it), 120.</summary>
    private static readonly WorldFestival[] RoundOne = [new(257, 0), new(147, 0), new(256, 2), new(120, 0), default, default, default, default];

    private static string Text(IEnumerable<WorldFestival> slots) => string.Join(",", slots.Select(slot => $"{slot.Id}/{slot.Phase}"));

    /// <summary>A game with festivals and a layout status; a set sent makes the layout busy (status 1), as LayoutManager.SetActiveFestivals does.</summary>
    private sealed class FakeGame : IWorldGame
    {
        public readonly List<string> Log = [];
        public WorldFestival[]? Active = [.. RoundOne];
        public uint? Status = 5;
        public bool ThrowSet;

        public uint Territory { get; set; } = Limsa;

        public WorldFestival[]? ReadFestivals() => Active is { } active ? [.. active] : null;

        public uint? ReadFestivalStatus() => Status;

        public void SetFestivals(WorldFestival[] slots)
        {
            Log.Add($"set {Text(slots)}");
            if (ThrowSet)
                throw new InvalidOperationException("no GameMain");
            Active = [.. slots];
            Status = 1;
        }

        public void QueueFestivals(WorldFestival[] slots) => Log.Add($"queue {Text(slots)}");

        public WorldTime? ReadTime() => new WorldTime(0, false);

        public void WriteTime(WorldTime time) => Log.Add("time");

        public long? ReadShownTime() => 0;

        public WorldWeather? ReadWeather() => new WorldWeather(2, 0.5f);

        public byte? ReadCurrentWeather() => 2;

        public void WriteActiveWeather(byte id) => Log.Add("weather");

        public byte[] ReadZoneWeathers() => [2];

        public WorldWeatherPick? ReadWeatherPick() => null;

        public void WriteWeatherPick(WorldWeatherPick pick) => Log.Add("pick");

        public EnvLayout? ReadSections() => default(EnvLayout);

        public void WriteSections(in EnvLayout values, WorldParts sections) => Log.Add("sections");

        public WorldHousing? ReadHousing() => null;

        public void WriteBrightness(float target) => Log.Add("brightness");

        public void WriteSsao(bool on) => Log.Add("ssao");
    }

    private static readonly FestivalCatalog Catalog = FestivalCatalog.Load();

    private sealed class Fixture
    {
        public readonly FakeGame Game = new();
        public readonly List<string> Warnings = [];
        public readonly WorldBaseline Baseline;
        public readonly WorldFestivalEdits Edits;
        public bool GPosing = true;
        public Vector2? Spot = OutsideFaire;

        public Fixture()
        {
            Baseline = new WorldBaseline(Game, () => { }, () => GPosing, Warnings.Add);
            Edits = new WorldFestivalEdits(Game, Baseline, Catalog, () => GPosing, () => Spot);
        }

        /// <summary>The layout settles and a tick runs.</summary>
        public bool Settle()
        {
            Game.Status = 5;
            return Baseline.FestivalQueue.Step();
        }
    }

    static void EmbeddedList()
    {
        Assertions.Check(Catalog.Entries.Count == 133 && Catalog.Entries.Count(entry => entry.Unsafe) == 18, "list: Brio's 133 entries, 18 unsafe");
        Assertions.Check(Catalog.Offered.Count == 133 - 18 - 1 && Catalog.Offered.All(entry => !entry.Unsafe && entry.Id != 0), "list: offered without the unsafe ones and None (0)");
        var areas = Catalog.Entries.Where(entry => entry.Area != null).ToArray();
        Assertions.Check(areas.Select(entry => entry.Id).SequenceEqual(new ushort[] { 126, 140, 150, 159, 174 })
            && areas.All(entry => entry.Area!.Territory == CostaDelSol && entry.Area.Polygon.Length == 9 && entry.Area.Reason == "Interactive Area"),
            "list: the five Moonfire Faire areas, in territory 137, nine points each");
        Assertions.Check(Catalog.Find(17)?.Phases.Length == 5 && Catalog.Find(18)?.Phases.Length == 9 && Catalog.Find(74)?.Phases is [{ Id: 1, Name: "Natural" }, { Id: 2, Name: "Romantic" }],
            "list: phases read under their own key (ID)");
        Assertions.Check(Catalog.Find(Moonfire2022)?.Name == "Moonfire Faire (2022)" && Catalog.Find(147) == null, "list: names by id, an unlisted id not found");
        Assertions.Check(Catalog.Search("moonfire").Count() == 10 && Catalog.Search("14").All(entry => entry.Id.ToString().StartsWith("14", StringComparison.Ordinal) || entry.Name.Contains("14"))
            && Catalog.Search("  ").Count() == Catalog.Offered.Count, "list: search by name or id start; blank lists all offered");
    }

    static void UnsafeHidden()
    {
        Assertions.Check(!Catalog.IsOffered(StarlightUnsafe) && !Catalog.IsOffered(257) && !Catalog.IsOffered(0) && !Catalog.IsOffered(147) && Catalog.IsOffered(Heavensturn2024),
            "unsafe: unsafe, None and unlisted ids aren't offered");
        Assertions.Check(Catalog.Search("Starlight").All(entry => entry.Id != StarlightUnsafe) && Catalog.Search("Unknown").Count() == 0, "unsafe: hidden from the search");
        Assertions.Check(Catalog.Name(257).EndsWith("(unsafe)", StringComparison.Ordinal) && Catalog.Name(147) == "Festival 147", "unsafe: named as such, an unlisted one by its id");
        var f = new Fixture();
        Assertions.Check(f.Edits.Add(StarlightUnsafe) is { } why && why.Contains("unsafe") && f.Edits.Add(999) is { } unlisted && unlisted.Contains("doesn't exist"),
            "unsafe: putting on an unsafe or unlisted festival is refused");
        Assertions.Check(f.Game.Log.Count == 0 && !f.Edits.Changed, "unsafe: nothing touched or sent");
        Assertions.Check(f.Edits.Add(256, 3) != null, "unsafe: an unlisted festival the game has on can't be given a phase either");
        // The game's own unsafe and unlisted festivals stay on, in their slots, through a change, and can be taken off.
        Assertions.Check(f.Edits.Add(Heavensturn2024) == null && f.Game.Active![0] == RoundOne[0] && f.Game.Active[1] == RoundOne[1] && f.Game.Active[2] == RoundOne[2],
            "unsafe: the game's own kept as they are");
        f.Settle();
        Assertions.Check(f.Edits.Remove(257) == null && f.Game.Active![0].Id == 0, "unsafe: one the game had on can be taken off");
    }

    static void AreaPolygon()
    {
        Vector2[] square = [new(0, 0), new(10, 0), new(10, 10), new(0, 10)];
        Assertions.Check(FestivalCatalog.Inside(new(5, 5), square) && !FestivalCatalog.Inside(new(15, 5), square) && !FestivalCatalog.Inside(new(5, -1), square)
            && !FestivalCatalog.Inside(new(-0.1f, 5), square), "area: a square holds its middle, not points beside it");
        Assertions.Check(!FestivalCatalog.Inside(new(1, 1), [new(0, 0), new(5, 5)]) && !FestivalCatalog.Inside(new(0, 0), []), "area: fewer than three points hold nothing");
        var faire = Catalog.Find(Moonfire2022)!.Area!.Polygon;
        Assertions.Check(FestivalCatalog.Inside(InsideFaire, faire) && !FestivalCatalog.Inside(OutsideFaire, faire) && !FestivalCatalog.Inside(new(750, 700), faire)
            && !FestivalCatalog.Inside(new(1000, 500), faire), "area: the faire holds its middle; west, south and east of it are out");
        // The west side bends: at Z 400 its edge runs at X 575.5, so 574 is out and 577 in; at Z 600 the edge is near 571.
        Assertions.Check(!FestivalCatalog.Inside(new(574, 400), faire) && FestivalCatalog.Inside(new(577, 400), faire) && FestivalCatalog.Inside(new(573, 600), faire)
            && !FestivalCatalog.Inside(new(565, 600), faire), "area: the concave west side, point by point");
        // The order of the points doesn't matter.
        Assertions.Check(FestivalCatalog.Inside(InsideFaire, [.. faire.Reverse()]) && !FestivalCatalog.Inside(new(574, 400), [.. faire.Reverse()]), "area: the same reversed");
    }

    static void AreaRule()
    {
        var f = new Fixture { Spot = InsideFaire };
        f.Game.Territory = CostaDelSol;
        Assertions.Check(f.Edits.Add(Moonfire2022) is { } why && why.Contains("Interactive Area") && f.Game.Log.Count == 0 && !f.Edits.Changed,
            "area rule: inside the faire in its zone, putting it on is refused, nothing touched");
        Assertions.Check(f.Edits.Add(Heavensturn2024) == null, "area rule: a festival without an area goes on there");
        f.Settle();
        f.Spot = null;
        Assertions.Check(f.Edits.Add(Moonfire2022) is { } unread && unread.Contains("position"), "area rule: refused when the position can't be read in the zone");
        f.Spot = OutsideFaire;
        Assertions.Check(f.Edits.Add(Moonfire2022) == null, "area rule: outside the faire it goes on");
        f.Settle();
        f.Spot = InsideFaire;
        Assertions.Check(f.Edits.Remove(Moonfire2022) != null && f.Edits.Add(Moonfire2022, 2) != null, "area rule: inside, taking it off or re-phasing it is refused too");
        Assertions.Check(f.Edits.Remove(Heavensturn2024) == null, "area rule: a change to another festival only is let through");
        f.Settle();
        // The put back is never refused: it gives the game its own set back.
        f.GPosing = false;
        f.Game.Log.Clear();
        Assertions.Check(f.Baseline.Restore(WorldExit.GPoseEnded, "GPose ended").Written == WorldParts.Festivals && f.Game.Log.SequenceEqual([$"set {Text(RoundOne)}"]),
            "area rule: GPose's end puts the found set back, standing inside");
        var g = new Fixture { Spot = InsideFaire };
        Assertions.Check(g.Edits.Add(Moonfire2022) == null, "area rule: in another zone the area doesn't apply");
    }

    static void SlotOrder()
    {
        WorldFestival[] slots = [new(11, 1), new(12, 2), new(13, 3), new(14, 4), new(15, 5), new(16, 6), new(17, 7), new(18, 8)];
        var arguments = FestivalSlots.Arguments(slots);
        Assertions.Check(arguments.SequenceEqual(slots), "order: the game's n-th argument is slot n - 1");
        int[] brio = [0, 4, 1, 5, 2, 6, 3, 7];
        Assertions.Check(!arguments.SequenceEqual(brio.Select(i => slots[i])) && arguments[1] == slots[1] && arguments[4] == slots[4], "order: not Brio's 0, 4, 1, 5, 2, 6, 3, 7");
        Assertions.Check(Throws(() => FestivalSlots.Arguments(slots[..7])) && Throws(() => FestivalSlots.Arguments([.. slots, default])), "order: a set has exactly eight slots");
        Assertions.Check(FestivalSlots.Count == 8, "order: eight slots, as ClientStructs' arrays");
        // What the game is sent is the slots as laid out, slot for slot.
        var f = new Fixture();
        f.Game.Active = new WorldFestival[8];
        f.Edits.Set([new(Heavensturn2024, 1), new(Moonfire2022, 2), new(17, 3)]);
        Assertions.Check(f.Game.Log.SequenceEqual([$"set {Heavensturn2024}/1,{Moonfire2022}/2,17/3,0/0,0/0,0/0,0/0,0/0"]), "order: sent in the order laid out");
    }

    static void SlotsKeptInPlace()
    {
        WorldFestival[] current = [new(5, 1), default, new(7, 1), new(8, 1), default, default, default, default];
        Assertions.Check(Text(FestivalSlots.Arrange(current, [new(8, 1), new(5, 1)])) == "5/1,0/0,0/0,8/1,0/0,0/0,0/0,0/0", "arrange: one taken off leaves its slot empty, the rest stay");
        Assertions.Check(Text(FestivalSlots.Arrange(current, [new(9, 1), new(5, 1), new(7, 1), new(8, 1), new(10, 2)])) == "5/1,9/1,7/1,8/1,10/2,0/0,0/0,0/0",
            "arrange: new ones fill the first empty slots, in order");
        Assertions.Check(Text(FestivalSlots.Arrange(current, [new(5, 1), new(7, 3), new(8, 1)])) == "5/1,0/0,7/3,8/1,0/0,0/0,0/0,0/0", "arrange: a phase changes in place");
        var (added, removed, rephased) = FestivalSlots.Changes(current, FestivalSlots.Arrange(current, [new(5, 1), new(7, 3), new(9, 1)]));
        Assertions.Check(added.SequenceEqual(new ushort[] { 9 }) && removed.SequenceEqual(new ushort[] { 8 }) && rephased.SequenceEqual(new ushort[] { 7 }),
            "arrange: the change's added, removed and re-phased ids");
    }

    static void QueueWaitsForLayout()
    {
        var f = new Fixture();
        f.Game.Status = 1;
        Assertions.Check(f.Edits.Add(Heavensturn2024) == null && f.Game.Log.Count == 0 && f.Edits.Waiting && f.Edits.Changed, "queue: the layout busy, the set waits");
        Assertions.Check(f.Edits.Slots!.Any(slot => slot.Id == Heavensturn2024) && f.Game.Active!.All(slot => slot.Id != Heavensturn2024), "queue: shown as it will be, the game's untouched");
        foreach (uint? busy in new uint?[] { 1, 2, 3, 4, 6, null })
        {
            f.Game.Status = busy;
            Assertions.Check(!f.Baseline.FestivalQueue.Step() && f.Game.Log.Count == 0, $"queue: status {busy?.ToString() ?? "none"} waits");
        }
        f.Game.Status = 0;
        Assertions.Check(f.Baseline.FestivalQueue.Step() && f.Game.Log.Count == 1 && !f.Edits.Waiting && f.Game.Active![4].Id == Heavensturn2024, "queue: status 0 sends it");
        Assertions.Check(!f.Settle() && f.Game.Log.Count == 1, "queue: sent once");
        Assertions.Check(f.Edits.Add(Moonfire2022) == null && f.Game.Log.Count == 2 && !f.Edits.Waiting, "queue: status 5 (settled) sends at once");
        // A set the game has on already isn't sent again.
        f.Settle();
        f.Baseline.FestivalQueue.Request(f.Game.Active!);
        Assertions.Check(f.Game.Log.Count == 2 && !f.Edits.Waiting, "queue: the set already on isn't sent");
        Assertions.Check(FestivalQueue.Idle(0) && FestivalQueue.Idle(5) && !FestivalQueue.Idle(1) && !FestivalQueue.Idle(null), "queue: idle is 0 or 5");
    }

    static void QueueLatestWins()
    {
        var f = new Fixture();
        f.Game.Status = 1;
        f.Edits.Add(Heavensturn2024);
        f.Edits.Add(Moonfire2022, 2);
        Assertions.Check(f.Game.Log.Count == 0 && f.Edits.Slots!.Count(slot => slot.Id is Heavensturn2024 or Moonfire2022) == 2,
            "latest wins: a second change builds on the first, still waiting (Brio's would lose it)");
        f.Settle();
        Assertions.Check(f.Game.Log.Count == 1 && f.Game.Active![4] == new WorldFestival(Heavensturn2024, 1) && f.Game.Active[5] == new WorldFestival(Moonfire2022, 2),
            "latest wins: one set sent, with both");
    }

    static void QueueOtherZone()
    {
        var f = new Fixture();
        f.Game.Status = 1;
        f.Edits.Add(Heavensturn2024);
        f.Game.Territory = 130;
        Assertions.Check(f.Edits.Slots!.SequenceEqual(f.Game.Active!) && !f.Edits.Waiting, "other zone: a set from another zone isn't shown as waiting");
        Assertions.Check(!f.Settle() && f.Game.Log.Count == 0 && f.Baseline.FestivalQueue.Pending == null && f.Warnings.Count == 1, "other zone: dropped at the next tick, with a warning");
        var g = new Fixture();
        g.Game.Status = 1;
        g.Edits.Add(Heavensturn2024);
        g.Game.Territory = 130;
        Assertions.Check(!g.Baseline.FestivalQueue.Flush() && g.Game.Log.Count == 0, "other zone: never handed to the game's queue either");
    }

    static void Refusals()
    {
        var f = new Fixture { GPosing = false };
        Assertions.Check(f.Edits.Add(Heavensturn2024) == WorldFestivalEdits.NotGPosing && f.Edits.Remove(257) == WorldFestivalEdits.NotGPosing
            && f.Edits.Set([]) == WorldFestivalEdits.NotGPosing, "refused: outside GPose");
        var g = new Fixture();
        WorldFestival[] nine = [.. Catalog.Offered.Take(9).Select(entry => new WorldFestival(entry.Id, 1))];
        Assertions.Check(g.Edits.Set(nine) != null && g.Edits.Set([new(0, 1)]) != null && g.Edits.Set([new(Heavensturn2024, 1), new(Heavensturn2024, 2)]) != null,
            "refused: more than eight, id 0, an id twice");
        Assertions.Check(g.Edits.Remove(Moonfire2022) != null, "refused: taking off one that isn't on");
        Assertions.Check(g.Edits.Set(RoundOne.Where(slot => slot.Id != 0).ToArray()) == null && g.Edits.Add(257) == null, "refused: nothing to change is no change");
        Assertions.Check(g.Game.Log.Count == 0 && !g.Edits.Changed, "refused: nothing touched or sent");
        g.Edits.Set([.. Catalog.Offered.Take(4).Select(entry => new WorldFestival(entry.Id, 1)), .. RoundOne.Take(4)]);
        Assertions.Check(g.Game.Active!.All(slot => slot.Id != 0) && g.Edits.Add(Heavensturn2024) is { } full && full.Contains("slot"), "refused: every slot taken");
        var h = new Fixture();
        h.Game.Active = null;
        Assertions.Check(h.Edits.Add(Heavensturn2024) == WorldFestivalEdits.Unreadable && !h.Edits.Changed, "refused: the festivals unreadable");
    }

    static void FoundSetGoesBack()
    {
        var f = new Fixture();
        f.Edits.Add(Heavensturn2024);
        f.Settle();
        f.Edits.Remove(257);
        f.Settle();
        Assertions.Check(f.Baseline.Festivals is { } found && found.SequenceEqual(RoundOne) && f.Baseline.FestivalTerritory == Limsa,
            "found: the set at the first change, unsafe and unlisted ones included, and its zone");
        f.Game.Log.Clear();
        var result = f.Edits.Release("test");
        Assertions.Check(result == new WorldRestore(WorldParts.Festivals, WorldParts.None, WorldParts.None) && f.Game.Log.SequenceEqual([$"set {Text(RoundOne)}"])
            && f.Game.Active!.SequenceEqual(RoundOne), "found: a release sends it back slot for slot");
        Assertions.Check(!f.Edits.Changed && f.Baseline.Festivals == null && f.Edits.Release("again") == default, "found: given back once");
        // GPose's end with the layout busy: the put back waits for it, after GPose too.
        var g = new Fixture();
        g.Edits.Add(Heavensturn2024);
        g.GPosing = false;
        g.Game.Log.Clear();
        Assertions.Check(g.Baseline.Restore(WorldExit.GPoseEnded, "GPose ended").Written == WorldParts.Festivals && g.Game.Log.Count == 0 && g.Baseline.FestivalQueue.Pending != null,
            "found: GPose's end hands the found set to the queue while the layout is busy");
        g.Settle();
        Assertions.Check(g.Game.Log.SequenceEqual([$"set {Text(RoundOne)}"]) && g.Game.Active!.SequenceEqual(RoundOne), "found: sent once the layout is idle");
        // A failed send is reported, not thrown.
        var h = new Fixture();
        h.Edits.Add(Heavensturn2024);
        h.Settle();
        h.Game.ThrowSet = true;
        Assertions.Check(h.Baseline.Restore(WorldExit.GPoseEnded, "GPose ended").Dropped == WorldParts.Festivals && h.Warnings.Any(warning => warning.Contains("no GameMain"))
            && h.Baseline.FestivalQueue.Pending == null, "found: a send that throws is reported and not tried again");
    }

    static void UnloadUsesGameQueue()
    {
        var f = new Fixture();
        f.Edits.Add(Heavensturn2024);
        f.Settle();
        f.Game.Log.Clear();
        Assertions.Check(f.Baseline.Restore(WorldExit.Unload, "the plugin unloads").Written == WorldParts.Festivals && f.Game.Log.SequenceEqual([$"set {Text(RoundOne)}"]),
            "unload: the layout idle, the found set sent at once");
        var g = new Fixture();
        g.Edits.Add(Heavensturn2024);
        g.Game.Log.Clear();
        g.Baseline.Restore(WorldExit.Unload, "the plugin unloads");
        Assertions.Check(g.Game.Log.SequenceEqual([$"queue {Text(RoundOne)}"]) && g.Baseline.FestivalQueue.Pending == null, "unload: the layout busy, the game's own queue takes it");
        // A put back still waiting from GPose's end, untouched now, goes to the game's queue on unload.
        var h = new Fixture();
        h.Edits.Add(Heavensturn2024);
        h.Game.Log.Clear();
        h.Baseline.Restore(WorldExit.GPoseEnded, "GPose ended");
        Assertions.Check(h.Baseline.Restore(WorldExit.Unload, "the plugin unloads") == default && h.Game.Log.SequenceEqual([$"queue {Text(RoundOne)}"]),
            "unload: a put back still waiting, untouched, is handed over too");
    }

    static void PlaceGoneDrops()
    {
        foreach (var exit in new[] { WorldExit.ZoneChanged, WorldExit.Logout })
        {
            var f = new Fixture();
            f.Edits.Add(Heavensturn2024);
            f.Game.Log.Clear();
            var result = f.Baseline.Restore(exit, exit.ToString());
            Assertions.Check(result.Dropped == WorldParts.Festivals && result.Written == WorldParts.None && f.Baseline.FestivalQueue.Pending == null,
                $"place gone: on {exit} the found set dropped and the waiting one forgotten");
            f.Settle();
            Assertions.Check(f.Game.Log.Count == 0, $"place gone: on {exit} nothing sent, then or later");
            // A put back waiting from GPose's end is forgotten too.
            var g = new Fixture();
            g.Edits.Add(Heavensturn2024);
            g.Baseline.Restore(WorldExit.GPoseEnded, "GPose ended");
            g.Game.Log.Clear();
            g.Baseline.Restore(exit, exit.ToString());
            g.Settle();
            Assertions.Check(g.Game.Log.Count == 0 && g.Baseline.FestivalQueue.Pending == null, $"place gone: on {exit} a waiting put back is forgotten");
        }
        // GPose's end seen in another zone before the zone change's event.
        var z = new Fixture();
        z.Edits.Add(Heavensturn2024);
        z.Settle();
        z.Game.Territory = 130;
        z.Game.Log.Clear();
        Assertions.Check(z.Baseline.Restore(WorldExit.GPoseEnded, "GPose ended").Dropped == WorldParts.Festivals && z.Game.Log.Count == 0 && z.Warnings.Count == 1,
            "place gone: GPose's end in another zone sends nothing, with a warning");
    }

    static void FoundWhilePutBackWaits()
    {
        var f = new Fixture();
        // Sent at once; the layout is then busy, so the release's put back waits while our set is still on screen.
        f.Edits.Add(Heavensturn2024);
        f.Edits.Release("test");
        Assertions.Check(f.Baseline.FestivalQueue.Pending is { } waiting && waiting.SequenceEqual(RoundOne) && f.Game.Active!.Any(slot => slot.Id == Heavensturn2024),
            "found: the put back waits, ours still on");
        Assertions.Check(f.Edits.Add(Moonfire2022) == null && f.Baseline.Festivals!.SequenceEqual(RoundOne), "found: a new change finds the put back still waiting, not our set");
        f.Settle();
        Assertions.Check(f.Game.Active!.All(slot => slot.Id != Heavensturn2024) && f.Game.Active![4] == new WorldFestival(Moonfire2022, 1)
            && f.Game.Active[..4].SequenceEqual(RoundOne[..4]), "found: the change built on the put back, not on the game's stale set");
    }

    private static bool Throws(Action action)
    {
        try
        {
            action();
            return false;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }
}
