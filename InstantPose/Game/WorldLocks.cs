namespace InstantPose.Game;

/// <summary>
/// The zone's weathers from the environment scene's <c>WeatherIds</c> (ClientStructs' +0x30; Brio's <c>EnvironmentService.cs</c> reads +0x2C,
/// p6-map section 7): the ids in the scene's order, zeros left out wherever they are (Ktisis's <c>WeatherService.cs</c> trims only the ones at
/// the end) and each id once (as Brio's list keeps it). No game access: the offline tests compile this file.
/// </summary>
internal static class ZoneWeathers
{
    public static byte[] Parse(ReadOnlySpan<byte> ids)
    {
        var list = new List<byte>(ids.Length);
        foreach (var id in ids)
            if (id != 0 && !list.Contains(id))
                list.Add(id);
        return [.. list];
    }
}

/// <summary>
/// The time and weather locks (p6-map section 4, rows 126 and 127), Ktisis's design (<c>Interface/Windows/Editors/EnvWindow.cs</c>, GPL-3.0)
/// split in two: each lock takes the value the game shows when it is turned on, and a change of the value turns its lock on. GPose only.
/// <list type="bullet">
/// <item>Time: by the game's own override, <c>ClientTime.EorzeaTimeOverride</c> with <c>IsEorzeaTimeOverridden</c> set, written on the lock
/// and on each change only (no per-frame write, so open check 2 sees whether the game clears the flag itself), never the clock. The baseline
/// keeps the pair as found (<see cref="WorldBaseline.Touch"/>), and the release writes both back: with the flag clear, a non-zero value is an
/// offset the game adds to the clock (p6-map section 3). In GPose the game sets the flag itself with its own value (measured 2026-12-04), so the
/// pair found is normally the game's GPose clock, flag set; once GPose has ended the game has cleared it and the time is left to the game
/// (<see cref="WorldBaseline"/>'s table). The fallback, should check 2 show the flag isn't enough, is the time hook
/// (<see cref="TimeByHook"/>, off), which writes the same pair before the game's time function.</item>
/// <item>Weather: the held id in the world plan, which the environment update hook writes before each update (<see cref="Route"/>); an id of
/// the Weather sheet in the zone's list (one outside it turned the screen black in game, 2026-12-04). The release takes it out of the plan
/// (the hook goes off) before the baseline writes the zone's own weather back (<see cref="WorldBaseline"/>'s table).</item>
/// </list>
/// A lock is on while the baseline holds its part, and its value is the plan's, which every restore (GPose end, unload, zone change, logout)
/// lets go with the hooks, so a restore turns both locks off and leaves no second copy behind. Nothing here
/// reaches the server: both are the client's rendering inputs. No game access: the offline tests compile this file. Framework thread only.
/// </summary>
internal sealed class WorldLocks(IWorldGame game, WorldBaseline baseline, Func<WorldPlan> plan, Action<WorldPlan> apply, Func<bool> gposing,
    Func<byte, bool> knownWeather)
{
    /// <summary>The weather route (p6-map open check 3): <see cref="WeatherRoute.ActiveWeather"/>, the map's recommendation, until the check says otherwise.</summary>
    public static readonly WeatherRoute Route = WeatherRoute.ActiveWeather;

    /// <summary>Whether the time hook on 0xE15700 holds the time too (p6-map open check 2): off, the game's own flag holds it.</summary>
    public const bool TimeByHook = false;

    public const string NotGPosing = "Enter GPose first: the time and weather can be set only in GPose, and they go back when it ends.";

    /// <summary>Whether the time is locked.</summary>
    public bool TimeLocked => (baseline.Touched & WorldParts.Time) != 0;

    /// <summary>Whether the weather is locked.</summary>
    public bool WeatherLocked => (baseline.Touched & WorldParts.Weather) != 0;

    /// <summary>The Eorzea time the lock last wrote, or null while unlocked.</summary>
    public long? HeldTime => TimeLocked ? plan().Time : null;

    /// <summary>The weather the lock holds, or null while unlocked.</summary>
    public byte? HeldWeather => WeatherLocked ? plan().Weather : null;

    /// <summary>Locks the time at the time the game shows now; null, or why not. Locked already, nothing changes.</summary>
    public string? LockTime()
    {
        if (!gposing())
            return NotGPosing;
        if (TimeLocked)
            return null;
        return game.ReadShownTime() is { } shown ? SetTime(shown) : "The Eorzea clock can't be read.";
    }

    /// <summary>Locks the time at <paramref name="time"/> (Eorzea seconds); null, or why not.</summary>
    public string? SetTime(long time)
    {
        if (!gposing())
            return NotGPosing;
        if (!TimeLocked && !baseline.Touch(WorldParts.Time))
            return "The time override can't be read.";
        // In the plan for the report and the time hook, which holds it only with TimeByHook on.
        apply(plan() with { Time = time });
        game.WriteTime(new WorldTime(time, true));
        return null;
    }

    /// <summary>Locks the time at <paramref name="minute"/> of the day shown (or held), keeping the day, month and year; null, or why not.</summary>
    public string? SetMinute(int minute) => Base() is { } time ? SetTime(EorzeaClock.WithMinute(time, minute)) : BaseProblem();

    /// <summary>Locks the time on <paramref name="day"/> of the month shown (or held), keeping the time of day, month and year; null, or why not.</summary>
    public string? SetDay(int day) => Base() is { } time ? SetTime(EorzeaClock.WithDay(time, day)) : BaseProblem();

    /// <summary>Gives the time back: the override and its flag as found (in GPose, normally the game's own GPose override).</summary>
    public WorldRestore ReleaseTime(string reason)
    {
        if (plan().Time != null)
            apply(plan() with { Time = null });
        return baseline.Release(WorldParts.Time, reason);
    }

    /// <summary>Locks the weather shown now; null, or why not. Locked already, nothing changes.</summary>
    public string? LockWeather()
    {
        if (!gposing())
            return NotGPosing;
        if (WeatherLocked)
            return null;
        return game.ReadWeather() is { } weather ? SetWeather(weather.Active) : "The weather can't be read.";
    }

    /// <summary>Holds <paramref name="id"/>, a row of the Weather sheet in the zone's list; null, or why not.</summary>
    public string? SetWeather(byte id)
    {
        if (!gposing())
            return NotGPosing;
        if (id == 0)
            return "Weather 0 is no weather.";
        if (!knownWeather(id))
            return $"Weather {id} isn't in the Weather sheet.";
        // Measured in game 2026-12-04 (Empyreum): a weather outside the zone's list went to 0 after a few seconds and the screen went black.
        if (game.ReadZoneWeathers() is var zone && !zone.Contains(id))
            return zone.Length == 0
                ? $"This zone lists no weathers, so weather {id} can't be held: one outside a zone's list can turn the screen black."
                : $"Weather {id} isn't one of this zone's weathers ({string.Join(", ", zone)}): one outside the list can turn the screen black.";
        if (!WeatherLocked && !baseline.Touch(WorldParts.Weather))
            return "The weather can't be read.";
        apply(plan() with { Weather = id });
        return null;
    }

    /// <summary>Lets the weather go: out of the plan (its hook off), then the baseline writes the zone's weather back into the weather shown.</summary>
    public WorldRestore ReleaseWeather(string reason)
    {
        if (plan().Weather != null)
            apply(plan() with { Weather = null });
        return baseline.Release(WorldParts.Weather, reason);
    }

    /// <summary>Puts back everything a world feature changed, as GPose ending does (<see cref="WorldBaseline.Restore"/>).</summary>
    public WorldRestore ReleaseAll(string reason) => baseline.Restore(WorldExit.GPoseEnded, reason);

    private long? Base() => HeldTime ?? game.ReadShownTime();

    private string? BaseProblem() => gposing() ? "The Eorzea clock can't be read." : NotGPosing;
}
