using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The time and weather locks (P6.2) on a fake game: the Eorzea clock's parts and both conversions round trip, keeping the month and year;
/// the shown time through both override pairs; the zone's weather list from a byte array (zeros, repeats, order); the time lock by the game's
/// own override, whose release gives back exactly the override and flag found, however many changes came between; the weather held in the
/// plan and let go on release with the plan cleared first; the individual weather route's pick put back; refusals outside GPose, for weather
/// 0 and for a row the sheet lacks; and every restore turning both locks off.
/// </summary>
internal static class WorldLockScenarios
{
    public static void Run()
    {
        Scenarios.Run(ClockLengths);
        Scenarios.Run(ClockParts);
        Scenarios.Run(MinuteRoundTrip);
        Scenarios.Run(DayRoundTrip);
        Scenarios.Run(ClockClamps);
        Scenarios.Run(ShownThroughPairs);
        Scenarios.Run(WeatherListParse);
        Scenarios.Run(TimeLockTakesShown);
        Scenarios.Run(TimeReleaseGivesFound);
        Scenarios.Run(TimeChangesKeepFound);
        Scenarios.Run(TimeSetUnlocked);
        Scenarios.Run(WeatherLockRelease);
        Scenarios.Run(ReleasePlanFirst);
        Scenarios.Run(IndividualRoute);
        Scenarios.Run(Refusals);
        Scenarios.Run(RestoreEndsLocks);
        Scenarios.Run(ReleaseWritesZoneWeather);
        Scenarios.Run(OutsideZoneRefused);
    }

    /// <summary>
    /// P6.2 fix (measured in game 2026-12-04, Empyreum): the game keeps a held weather in <c>ActiveWeather</c> after the hook goes off, until GPose
    /// is entered again, so the release, GPose's end and an unload write the zone's current weather back; a zone change and logout don't.
    /// </summary>
    static void ReleaseWritesZoneWeather()
    {
        foreach (var exit in new[] { WorldExit.GPoseEnded, WorldExit.Unload })
        {
            var f = new Fixture();
            f.Locks.SetWeather(4);
            f.Game.Weather = f.Game.Weather!.Value with { Active = 4 };
            var result = f.Baseline.Restore(exit, exit.ToString());
            Assertions.Check(f.Writes.SequenceEqual(["weather 3"]) && f.Game.Weather!.Value.Active == 3 && result.Written == WorldParts.Weather && result.LetGo == WorldParts.None,
                $"zone weather: on {exit} the zone's current weather (3) goes back into the weather shown, not the held 4");
        }
        var g = new Fixture();
        g.Locks.SetWeather(4);
        g.Game.Current = 0;
        g.Locks.ReleaseWeather("test");
        Assertions.Check(g.Writes.SequenceEqual(["weather 2"]), "zone weather: with no current weather, the weather shown at the lock goes back");
        var h = new Fixture();
        h.Game.Weather = h.Game.Weather!.Value with { Active = 4 };
        h.Locks.LockWeather();
        h.Game.Current = null;
        h.Locks.ReleaseWeather("test");
        Assertions.Check(h.Writes.SequenceEqual(["weather 4"]), "zone weather: without a weather manager, the weather found");
        foreach (var exit in new[] { WorldExit.ZoneChanged, WorldExit.Logout })
        {
            var z = new Fixture();
            z.Locks.SetWeather(4);
            var result = z.Baseline.Restore(exit, exit.ToString());
            Assertions.Check(z.Writes.Length == 0 && result.LetGo == WorldParts.Weather && result.Written == WorldParts.None,
                $"zone weather: on {exit} nothing written, the new zone picks its own");
        }
    }

    /// <summary>P6.2 fix: weather 8, in the sheet but not in the zone's list, went to 0 and turned the screen black in game; it is refused.</summary>
    static void OutsideZoneRefused()
    {
        var f = new Fixture();
        Assertions.Check(f.Locks.SetWeather(8) is { } why && why.Contains("isn't one of this zone's weathers") && why.Contains("2, 3, 4, 7, 50"),
            "zone list: a weather of the sheet outside the zone's list refused, the list named");
        Assertions.Check(!f.Locks.WeatherLocked && f.Plan == WorldPlan.None && f.Log.Count == 0, "zone list: nothing touched, planned or written");
        f.Game.Weather = f.Game.Weather!.Value with { Active = 8 };
        Assertions.Check(f.Locks.LockWeather() != null && !f.Locks.WeatherLocked, "zone list: locking a shown weather outside the list is refused too");
        f.Game.Zone = [];
        Assertions.Check(f.Locks.SetWeather(2) is { } none && none.Contains("lists no weathers") && !f.Locks.WeatherLocked, "zone list: a zone with no list takes none");
        f.Game.Zone = [2, 8];
        Assertions.Check(f.Locks.SetWeather(8) == null && f.Plan.Weather == 8, "zone list: in the list, held");
    }

    private const long Clock = 1234 * EorzeaClock.Year + 4 * EorzeaClock.Month + 9 * EorzeaClock.Day + 613 * EorzeaClock.Minute + 17;
    // 8 is in the sheet but not in the zone's list (the in-game black screen of 2026-12-04).
    private static readonly HashSet<byte> Sheet = [2, 3, 4, 7, 8, 50];

    /// <summary>A game with a running clock, the override pair, a weather and the weather manager's pick; every write in order.</summary>
    private sealed class FakeGame : IWorldGame
    {
        public readonly List<string> Log;
        public long? Clock = WorldLockScenarios.Clock;
        public WorldTime? Time = new(0, false);
        public WorldWeather? Weather = new(2, 0.5f);
        public WorldWeatherPick? Pick = new(0, 0, 0);

        public FakeGame(List<string> log) => Log = log;

        public uint Territory => 132;

        public WorldTime? ReadTime() => Time;

        public void WriteTime(WorldTime time)
        {
            Log.Add($"time {time.Override} {time.Overridden}");
            Time = time;
        }

        public long? ReadShownTime() => Clock is { } clock && Time is { } time ? EorzeaClock.Shown(clock, 0, false, time) : null;

        public WorldWeather? ReadWeather() => Weather;

        /// <summary>The zone's weather now (<c>GetCurrentWeather()</c>), unlike the one shown at the lock.</summary>
        public byte? Current = 3;

        public byte[] Zone = [2, 3, 4, 7, 50];

        public byte? ReadCurrentWeather() => Current;

        public void WriteActiveWeather(byte id)
        {
            Log.Add($"weather {id}");
            Weather = Weather is { } shown ? shown with { Active = id } : null;
        }

        public byte[] ReadZoneWeathers() => Zone;

        public WorldHousing? ReadHousing() => null;

        public void WriteBrightness(float target) => Log.Add($"brightness {target}");

        public void WriteSsao(bool on) => Log.Add($"ssao {on}");

        public WorldFestival[]? ReadFestivals() => null;

        public uint? ReadFestivalStatus() => null;

        public void SetFestivals(WorldFestival[] slots) => Log.Add("festivals");

        public void QueueFestivals(WorldFestival[] slots) => Log.Add("festivals queued");

        public WorldWeatherPick? ReadWeatherPick() => Pick;

        public void WriteWeatherPick(WorldWeatherPick pick)
        {
            Log.Add($"pick {pick.WeatherOverride} {pick.IndividualWeatherId} {pick.IndividualFlag}");
            Pick = pick;
        }

        public EnvLayout? ReadSections() => default(EnvLayout);

        public void WriteSections(in EnvLayout values, WorldParts sections) => Log.Add($"sections {sections}");
    }

    /// <summary>The game, the plan the hooks would follow, the baseline (its let go clears the plan, as WorldHooks.Apply(None) does) and the locks.</summary>
    private sealed class Fixture
    {
        public readonly List<string> Log = [];
        public readonly FakeGame Game;
        public readonly WorldBaseline Baseline;
        public readonly WorldLocks Locks;
        public WorldPlan Plan = WorldPlan.None;
        public bool GPosing = true;

        public Fixture(WeatherRoute? route = null)
        {
            Game = new FakeGame(Log);
            Baseline = new WorldBaseline(Game, () => Apply(WorldPlan.None), () => GPosing, null, route);
            Locks = new WorldLocks(Game, Baseline, () => Plan, Apply, () => GPosing, Sheet.Contains);
        }

        private void Apply(WorldPlan next)
        {
            Log.Add($"plan weather={next.Weather?.ToString() ?? "none"} time={next.Time?.ToString() ?? "none"}");
            Plan = next;
        }

        /// <summary>The game's writes only (time and pick), without the plan's.</summary>
        public string[] Writes => [.. Log.Where(line => !line.StartsWith("plan ", StringComparison.Ordinal))];
    }

    private static readonly long[] Times =
    [
        0, 1, 59, 60, EorzeaClock.Day - 1, EorzeaClock.Day, EorzeaClock.Month - 1, EorzeaClock.Month, EorzeaClock.Year - 1, EorzeaClock.Year,
        Clock, 31 * EorzeaClock.Day + 1439 * EorzeaClock.Minute + 59, 1_700_000_000L * 144 / 7, -1, -EorzeaClock.Year - 5,
    ];

    static void ClockLengths()
    {
        Assertions.Check(EorzeaClock.Day == 86_400 && EorzeaClock.Month == 2_764_800 && EorzeaClock.Year == 33_177_600,
            "clock: a day of 86400 Eorzea seconds, a month of 32 days (Brio's 2764800), a year of 12 months");
    }

    static void ClockParts()
    {
        var last = 1000 * EorzeaClock.Year + 6 * EorzeaClock.Month + 31 * EorzeaClock.Day + 1439 * EorzeaClock.Minute + 37;
        Assertions.Check(EorzeaClock.MinuteOfDay(last) == 1439 && EorzeaClock.DayOfMonth(last) == 32 && EorzeaClock.MonthOfYear(last) == 7 && EorzeaClock.YearOf(last) == 1000,
            "parts: minute 1439 of day 32 of month 7 of year 1000");
        Assertions.Check(EorzeaClock.MinuteOfDay(last + 23) == 0 && EorzeaClock.DayOfMonth(last + 23) == 1 && EorzeaClock.MonthOfYear(last + 23) == 8,
            "parts: a second past day 32's last minute is day 1 of the next month");
        var first = 5 * EorzeaClock.Year;
        Assertions.Check(EorzeaClock.MinuteOfDay(first) == 0 && EorzeaClock.DayOfMonth(first) == 1 && EorzeaClock.MonthOfYear(first) == 1 && EorzeaClock.YearOf(first) == 5,
            "parts: the year's first second");
        Assertions.Check(EorzeaClock.MinuteOfDay(-1) == 1439 && EorzeaClock.DayOfMonth(-1) == 32 && EorzeaClock.MonthOfYear(-1) == 12 && EorzeaClock.YearOf(-1) == -1,
            "parts: a time before 0 rounds down");
        Assertions.Check(EorzeaClock.Text(0) == "00:00" && EorzeaClock.Text(425) == "07:05" && EorzeaClock.Text(1439) == "23:59", "parts: the clock's text");
    }

    static void MinuteRoundTrip()
    {
        var ok = true;
        foreach (var time in Times)
        {
            for (var minute = 0; minute < EorzeaClock.MinutesPerDay; minute++)
            {
                var set = EorzeaClock.WithMinute(time, minute);
                ok &= EorzeaClock.MinuteOfDay(set) == minute && EorzeaClock.DayOfMonth(set) == EorzeaClock.DayOfMonth(time)
                      && EorzeaClock.MonthOfYear(set) == EorzeaClock.MonthOfYear(time) && EorzeaClock.YearOf(set) == EorzeaClock.YearOf(time)
                      && ((set % 60) + 60) % 60 == 0;
            }
            var back = EorzeaClock.WithMinute(time, EorzeaClock.MinuteOfDay(time));
            ok &= back <= time && time - back < EorzeaClock.Minute;
        }
        Assertions.Check(ok, "minute: every minute of the day set and read back, the day, month and year kept, the seconds dropped; a time's own minute gives it back");
    }

    static void DayRoundTrip()
    {
        var ok = true;
        foreach (var time in Times)
        {
            for (var day = 1; day <= EorzeaClock.DaysPerMonth; day++)
            {
                var set = EorzeaClock.WithDay(time, day);
                ok &= EorzeaClock.DayOfMonth(set) == day && EorzeaClock.MinuteOfDay(set) == EorzeaClock.MinuteOfDay(time)
                      && set - EorzeaClock.WithDay(set, 1) == (day - 1) * EorzeaClock.Day
                      && EorzeaClock.MonthOfYear(set) == EorzeaClock.MonthOfYear(time) && EorzeaClock.YearOf(set) == EorzeaClock.YearOf(time)
                      && ((set - time) % EorzeaClock.Day) == 0;
            }
            ok &= EorzeaClock.WithDay(time, EorzeaClock.DayOfMonth(time)) == time;
        }
        Assertions.Check(ok, "day: every day of the month set and read back, the time of day to the second, the month and year kept; a time's own day gives it back");
    }

    static void ClockClamps()
    {
        Assertions.Check(EorzeaClock.MinuteOfDay(EorzeaClock.WithMinute(Clock, -5)) == 0 && EorzeaClock.MinuteOfDay(EorzeaClock.WithMinute(Clock, 5000)) == 1439
            && EorzeaClock.DayOfMonth(EorzeaClock.WithDay(Clock, 0)) == 1 && EorzeaClock.DayOfMonth(EorzeaClock.WithDay(Clock, 40)) == 32
            && EorzeaClock.DayOfMonth(EorzeaClock.WithMinute(Clock, 5000)) == EorzeaClock.DayOfMonth(Clock), "clamps: a minute or day out of range stays in its day or month");
    }

    static void ShownThroughPairs()
    {
        Assertions.Check(EorzeaClock.Shown(1000, 0, false, new WorldTime(0, false)) == 1000, "shown: no override, the clock");
        Assertions.Check(EorzeaClock.Shown(1000, 0, false, new WorldTime(50, false)) == 1050, "shown: an override with its flag clear is added to the clock");
        Assertions.Check(EorzeaClock.Shown(1000, 0, false, new WorldTime(50, true)) == 50, "shown: an override with its flag set replaces the clock");
        Assertions.Check(EorzeaClock.Shown(1000, 300, false, new WorldTime(0, false)) == 1300 && EorzeaClock.Shown(1000, 300, true, new WorldTime(0, false)) == 300,
            "shown: the unnamed pair works the same way");
        Assertions.Check(EorzeaClock.Shown(1000, 300, true, new WorldTime(5, false)) == 305 && EorzeaClock.Shown(1000, 300, true, new WorldTime(77, true)) == 77,
            "shown: the unnamed pair first, then the named one on top");
    }

    static void WeatherListParse()
    {
        Assertions.Check(ZoneWeathers.Parse([]).Length == 0 && ZoneWeathers.Parse(new byte[32]).Length == 0, "weathers: none, and 32 zeros, list nothing");
        Assertions.Check(ZoneWeathers.Parse([3, 0, 4, 3, 0, 7, 4]).SequenceEqual(new byte[] { 3, 4, 7 }), "weathers: zeros left out, each id once, first place kept");
        Assertions.Check(ZoneWeathers.Parse([0, 0, 2, 0]).SequenceEqual(new byte[] { 2 }), "weathers: zeros before an id left out too (Ktisis trims only the end)");
        Assertions.Check(ZoneWeathers.Parse([9, 1, 255]).SequenceEqual(new byte[] { 9, 1, 255 }), "weathers: the scene's order, not sorted");
        Assertions.Check(ZoneWeathers.Parse(Enumerable.Repeat((byte)255, 32).ToArray()).SequenceEqual(new byte[] { 255 }), "weathers: 32 repeats, one id");
    }

    static void TimeLockTakesShown()
    {
        var f = new Fixture();
        Assertions.Check(f.Locks.LockTime() == null && f.Locks.TimeLocked && f.Locks.HeldTime == Clock && f.Plan.Time == Clock,
            "time lock: locked at the clock shown, held in the plan");
        Assertions.Check(f.Writes.SequenceEqual([$"time {Clock} True"]) && f.Baseline.Time == new WorldTime(0, false),
            "time lock: the override written with its flag, once; the pair as found kept");
        f.Game.Clock += 500;
        Assertions.Check(f.Locks.LockTime() == null && f.Writes.Length == 1 && f.Locks.HeldTime == Clock, "time lock: locked already, nothing written again");
        Assertions.Check(!f.Plan.NeedsTime, "time lock: the time hook stays off (TimeByHook)");
    }

    static void TimeReleaseGivesFound()
    {
        // The game has an offset (a non-zero override with the flag clear): the shown time includes it, and it goes back as found.
        var f = new Fixture();
        f.Game.Time = new WorldTime(500, false);
        f.Locks.LockTime();
        Assertions.Check(f.Game.Time == new WorldTime(Clock + 500, true), "release: locked at the shown time, the offset in it");
        var result = f.Locks.ReleaseTime("test");
        Assertions.Check(f.Writes.SequenceEqual([$"time {Clock + 500} True", "time 500 False"]) && f.Game.Time == new WorldTime(500, false),
            "release: exactly the override and the flag found, the value as well as the flag");
        Assertions.Check(result == new WorldRestore(WorldParts.Time, WorldParts.None, WorldParts.None), "release: the time written");
        Assertions.Check(!f.Locks.TimeLocked && f.Locks.HeldTime == null && f.Plan.Time == null && f.Baseline.Touched == WorldParts.None,
            "release: unlocked, nothing held");
        Assertions.Check(f.Locks.ReleaseTime("again") == default && f.Writes.Length == 2, "release: a second release writes nothing");

        // The game was overriding already (flag set): it goes back to its own override.
        var g = new Fixture();
        g.Game.Time = new WorldTime(777, true);
        g.Locks.LockTime();
        g.Locks.SetMinute(100);
        g.Locks.ReleaseTime("test");
        Assertions.Check(g.Game.Time == new WorldTime(777, true) && g.Writes.Last() == "time 777 True", "release: a set flag goes back set, with its value");
    }

    static void TimeChangesKeepFound()
    {
        var f = new Fixture();
        f.Game.Time = new WorldTime(42, false);
        f.Locks.LockTime();
        Assertions.Check(f.Locks.SetMinute(600) == null && f.Locks.SetDay(5) == null, "changes: minute and day taken");
        var held = f.Locks.HeldTime!.Value;
        var start = Clock + 42;
        Assertions.Check(EorzeaClock.MinuteOfDay(held) == 600 && EorzeaClock.DayOfMonth(held) == 5 && EorzeaClock.MonthOfYear(held) == EorzeaClock.MonthOfYear(start)
            && EorzeaClock.YearOf(held) == EorzeaClock.YearOf(start), "changes: the minute, then the day of the held time, the month and year kept");
        Assertions.Check(f.Game.Time == new WorldTime(held, true) && f.Plan.Time == held, "changes: each written as the override with its flag");
        Assertions.Check(f.Locks.SetTime(99) == null && f.Locks.SetMinute(1) == null, "changes: more");
        Assertions.Check(f.Baseline.Time == new WorldTime(42, false), "changes: the found pair kept through every change");
        f.Locks.ReleaseTime("test");
        Assertions.Check(f.Game.Time == new WorldTime(42, false), "changes: the release gives back what was found before the first");
    }

    static void TimeSetUnlocked()
    {
        var f = new Fixture();
        f.Game.Time = new WorldTime(7, false);
        Assertions.Check(f.Locks.SetDay(20) == null && f.Locks.TimeLocked && f.Baseline.Time == new WorldTime(7, false),
            "set unlocked: a change locks, the pair read before the write");
        var held = f.Locks.HeldTime!.Value;
        Assertions.Check(EorzeaClock.DayOfMonth(held) == 20 && EorzeaClock.WithDay(held, EorzeaClock.DayOfMonth(Clock + 7)) == Clock + 7,
            "set unlocked: the day of the shown time changed, everything else as shown");
    }

    static void WeatherLockRelease()
    {
        var f = new Fixture();
        f.Plan = f.Plan with { WaterFrozen = true };
        Assertions.Check(f.Locks.LockWeather() == null && f.Plan.Weather == 2 && f.Locks.WeatherLocked && f.Locks.HeldWeather == 2 && f.Plan.NeedsUpdate,
            "weather: locked at the weather shown, held in the plan, the update hook needed");
        Assertions.Check(f.Baseline.Weather == new WorldWeather(2, 0.5f) && f.Baseline.WeatherPick == null, "weather: the weather shown kept for the report, no pick on this route");
        Assertions.Check(f.Locks.SetWeather(7) == null && f.Plan.Weather == 7 && f.Baseline.Weather == new WorldWeather(2, 0.5f), "weather: a pick holds it, the found weather kept");
        f.Locks.LockTime();
        var result = f.Locks.ReleaseWeather("test");
        Assertions.Check(f.Plan.Weather == null && !f.Locks.WeatherLocked && f.Locks.HeldWeather == null, "weather: released, out of the plan");
        Assertions.Check(result == new WorldRestore(WorldParts.Weather, WorldParts.None, WorldParts.None), "weather: the zone's weather written back");
        Assertions.Check(f.Writes.SequenceEqual([$"time {Clock} True", "weather 3"]) && f.Game.Weather!.Value.Active == 3,
            "weather: only the release writes a weather, the zone's current one, into the weather shown");
        Assertions.Check(f.Plan.WaterFrozen && f.Locks.TimeLocked && f.Plan.Time == Clock, "weather: the rest of the plan and the time lock stay");
    }

    static void ReleasePlanFirst()
    {
        var f = new Fixture();
        f.Locks.LockTime();
        f.Locks.SetWeather(3);
        f.Log.Clear();
        f.Locks.ReleaseTime("test");
        Assertions.Check(f.Log.SequenceEqual(["plan weather=3 time=none", "time 0 False"]), "order: the time out of the plan, then the found pair written");
        f.Log.Clear();
        f.Locks.ReleaseWeather("test");
        Assertions.Check(f.Log.SequenceEqual(["plan weather=none time=none", "weather 3"]), "order: the weather out of the plan, then the zone's written back");
    }

    static void IndividualRoute()
    {
        var f = new Fixture(WeatherRoute.IndividualWeather);
        f.Game.Pick = new WorldWeatherPick(4, 9, 0);
        Assertions.Check(f.Locks.SetWeather(50) == null && f.Baseline.WeatherPick == new WorldWeatherPick(4, 9, 0), "individual: the weather manager's pick kept as found");
        // The detour hands the manager the held weather each frame.
        f.Game.Pick = new WorldWeatherPick(50, 50, 1);
        var result = f.Locks.ReleaseWeather("test");
        Assertions.Check(f.Writes.SequenceEqual(["pick 4 9 0"]) && f.Game.Pick == new WorldWeatherPick(4, 9, 0), "individual: the pick written back exactly");
        Assertions.Check(result == new WorldRestore(WorldParts.Weather, WorldParts.None, WorldParts.None) && f.Baseline.WeatherPick == null, "individual: written, not let go");

        var g = new Fixture(WeatherRoute.IndividualWeather);
        g.Game.Pick = null;
        Assertions.Check(g.Locks.SetWeather(50) != null && !g.Locks.WeatherLocked && g.Plan.Weather == null, "individual: no pick to keep, no lock");

        var h = new Fixture(WeatherRoute.IndividualWeather);
        h.Game.Pick = new WorldWeatherPick(1, 2, 0);
        h.Locks.LockWeather();
        h.Game.Pick = new WorldWeatherPick(2, 2, 1);
        h.Baseline.Restore(WorldExit.ZoneChanged, "zone");
        Assertions.Check(h.Game.Pick == new WorldWeatherPick(1, 2, 0) && h.Plan.Weather == null, "individual: a zone change puts the pick back too");
    }

    static void Refusals()
    {
        var f = new Fixture { GPosing = false };
        Assertions.Check(f.Locks.LockTime() == WorldLocks.NotGPosing && f.Locks.SetTime(5) == WorldLocks.NotGPosing && f.Locks.SetMinute(5) == WorldLocks.NotGPosing
            && f.Locks.SetDay(5) == WorldLocks.NotGPosing && f.Locks.LockWeather() == WorldLocks.NotGPosing && f.Locks.SetWeather(3) == WorldLocks.NotGPosing,
            "refused: outside GPose");
        Assertions.Check(f.Log.Count == 0 && f.Baseline.Touched == WorldParts.None, "refused: nothing touched or written outside GPose");

        var g = new Fixture();
        Assertions.Check(g.Locks.SetWeather(0) != null && g.Locks.SetWeather(99) != null && !g.Locks.WeatherLocked && g.Log.Count == 0,
            "refused: weather 0 and a row the sheet lacks, nothing touched");
        g.Game.Weather = g.Game.Weather!.Value with { Active = 0 };
        Assertions.Check(g.Locks.LockWeather() != null && !g.Locks.WeatherLocked, "refused: no weather shown to hold");
        g.Game.Clock = null;
        Assertions.Check(g.Locks.LockTime() != null && g.Locks.SetMinute(3) != null && !g.Locks.TimeLocked && g.Log.Count == 0, "refused: no clock, no lock");
        g.Game.Clock = Clock;
        g.Game.Time = null;
        Assertions.Check(g.Locks.LockTime() != null && g.Locks.SetTime(5) != null && !g.Locks.TimeLocked && g.Log.Count == 0, "refused: no override pair, no lock");
        g.Game.Weather = null;
        Assertions.Check(g.Locks.LockWeather() != null && g.Locks.SetWeather(3) != null && !g.Locks.WeatherLocked, "refused: no weather, no lock");
        Assertions.Check(g.Locks.ReleaseTime("test") == default && g.Locks.ReleaseWeather("test") == default && g.Log.Count == 0, "refused: nothing to release, nothing written");
    }

    static void RestoreEndsLocks()
    {
        foreach (var exit in Enum.GetValues<WorldExit>())
        {
            // The game's own GPose override, found at the lock (measured 2026-12-04: set with its flag on entry, cleared when GPose ends).
            var f = new Fixture();
            f.Game.Time = new WorldTime(36_953_440_950, true);
            f.Locks.LockTime();
            f.Locks.SetMinute(100);
            f.Locks.SetWeather(4);
            // Every exit but an unload comes after GPose has ended, when the game has cleared its flag; an unload in GPose is still in it.
            var stillIn = exit == WorldExit.Unload;
            if (!stillIn)
            {
                f.GPosing = false;
                f.Game.Time = new WorldTime(36_953_440_950, false);
            }
            var result = f.Baseline.Restore(exit, exit.ToString());
            Assertions.Check(!f.Locks.TimeLocked && !f.Locks.WeatherLocked && f.Locks.HeldTime == null && f.Locks.HeldWeather == null && f.Plan == WorldPlan.None,
                $"restore on {exit}: both locks off, the plan let go");
            // A zone change and logout only let the weather go (the new zone picks its own); GPose's end and an unload write the zone's back.
            var placeGone = exit is WorldExit.ZoneChanged or WorldExit.Logout;
            Assertions.Check(f.Game.Time == new WorldTime(36_953_440_950, stillIn) && result.LetGo == (placeGone ? WorldParts.Weather : WorldParts.None)
                && result.Written == ((stillIn ? WorldParts.Time : WorldParts.None) | (placeGone ? WorldParts.None : WorldParts.Weather))
                && result.Dropped == (stillIn ? WorldParts.None : WorldParts.Time) && f.Writes.Contains("weather 3") != placeGone,
                stillIn ? $"restore on {exit} in GPose: the game's GPose override back with its flag, the zone's weather written back"
                    : $"restore on {exit} after GPose: the time left to the game (flag stays clear), the weather {(placeGone ? "let go" : "the zone's again")}");
        }
        var r = new Fixture();
        r.Game.Time = new WorldTime(36_953_440_950, true);
        r.Locks.LockTime();
        Assertions.Check(r.Locks.HeldTime == 36_953_440_950, "GPose override: the lock takes the game's GPose time, the override with its flag set");
        r.Locks.SetDay(3);
        r.Locks.ReleaseTime("test");
        Assertions.Check(r.Game.Time == new WorldTime(36_953_440_950, true), "GPose override: a release in GPose puts the game's value back with the flag set");
        var g = new Fixture();
        g.Locks.SetMinute(3);
        g.Locks.LockWeather();
        g.Locks.ReleaseAll("test");
        Assertions.Check(!g.Locks.TimeLocked && !g.Locks.WeatherLocked && g.Plan == WorldPlan.None && g.Game.Time == new WorldTime(0, false),
            "release all: everything back, both locks off");
    }
}
