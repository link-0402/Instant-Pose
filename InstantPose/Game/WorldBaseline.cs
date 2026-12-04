namespace InstantPose.Game;

/// <summary>
/// The time override as the game holds it (<c>ClientTime.EorzeaTimeOverride</c> and <c>IsEorzeaTimeOverridden</c>). With the flag clear, a
/// non-zero value is an offset the game adds to the clock (p6-map section 3), so both are put back together.
/// </summary>
internal readonly record struct WorldTime(long Override, bool Overridden);

/// <summary>The weather the environment manager shows (<c>EnvManager.ActiveWeather</c>) and its transition time.</summary>
internal readonly record struct WorldWeather(byte Active, float TransitionTime);

/// <summary>
/// The weather manager's own pick (<c>WeatherManager.WeatherOverride</c> +0x65, <c>IndividualWeatherId</c> +0x67 and the unnamed byte at
/// +0x68): its update copies the individual weather into the override while the byte is 1 (p6-map section 3). Read and put back only on the
/// individual weather route (<see cref="WeatherRoute"/>).
/// </summary>
internal readonly record struct WorldWeatherPick(byte WeatherOverride, byte IndividualWeatherId, byte IndividualFlag);

/// <summary>
/// How a held weather is held (p6-map section 4 and open check 3): written into <c>EnvManager.ActiveWeather</c> before each environment update
/// (Ktisis's way, the map's recommendation), or handed to the weather manager as its individual weather, which its update turns into the
/// override. The route in use is <see cref="WorldLocks.Route"/>.
/// </summary>
internal enum WeatherRoute
{
    ActiveWeather,
    IndividualWeather,
}

/// <summary>Why the world is put back: each decides what a place-bound part (the sections) gets.</summary>
internal enum WorldExit
{
    GPoseEnded,
    Unload,
    /// <summary>The zone loads its own environment: the sections are dropped, not written.</summary>
    ZoneChanged,
    Logout,
}

/// <summary>What a restore did: the parts written back, those only let go (their hook off, nothing written) and those dropped unwritten.</summary>
internal readonly record struct WorldRestore(WorldParts Written, WorldParts LetGo, WorldParts Dropped);

/// <summary>The game's world as the baseline needs it (<c>WorldState</c>). Framework thread only.</summary>
internal interface IWorldGame
{
    /// <summary>The zone now (<c>GameMain.CurrentTerritoryTypeId</c>), 0 without one.</summary>
    uint Territory { get; }

    /// <summary>The time override, or null without <c>Framework</c>.</summary>
    WorldTime? ReadTime();

    void WriteTime(WorldTime time);

    /// <summary>The Eorzea time the game shows now (<see cref="EorzeaClock.Shown"/> of the clock and both override pairs), or null without <c>Framework</c>.</summary>
    long? ReadShownTime();

    /// <summary>The weather shown, or null without an environment manager.</summary>
    WorldWeather? ReadWeather();

    /// <summary>The weather manager's pick, or null without one.</summary>
    WorldWeatherPick? ReadWeatherPick();

    void WriteWeatherPick(WorldWeatherPick pick);

    /// <summary>The environment state's sections, or null without an environment manager.</summary>
    EnvLayout? ReadSections();

    /// <summary>Writes only the <paramref name="sections"/> of <paramref name="values"/> into the environment state.</summary>
    void WriteSections(in EnvLayout values, WorldParts sections);
}

/// <summary>
/// The world as P6's features found it, put back when GPose ends, on unload, on a zone change and on logout, always, with no setting (p6-map
/// decision 4). A feature marks a part with <see cref="Touch"/> before its first write; that reads the part's values then, so what goes back is
/// what was there just before Instant Pose changed it. Nothing touched, nothing written. The restore table (p6-map section 5), in its order:
/// <list type="bullet">
/// <item>The hooks are let go first (<c>WorldHooks.Apply(WorldPlan.None)</c>), so no detour writes after the values are back.</item>
/// <item>Time: the override value and its flag written back as found, but only while still in GPose (a release, a restore_check, an unload
/// in GPose). In GPose the game owns the pair: it sets the flag with its own value on entry and clears it when GPose ends (measured in game
/// 2026-12-04, 7.58), so after GPose has ended (its end, a zone change, logout, whatever GPose's state says then) the time is left to the
/// game: writing the found pair back then would set the flag again and stop the clock outside GPose.</item>
/// <item>Weather: hook off, nothing written; the game picks the zone's weather again (written into <c>ActiveWeather</c> only if open check 3
/// shows it doesn't). On the individual weather route, the weather manager's pick goes back as found.</item>
/// <item>Sections: the game's fresh values, which the state copy detour hands over every frame (<see cref="Fresh"/>; read at the touch in case
/// it doesn't run), written back on GPose end and unload while the zone is the touch's; dropped on a zone change, on logout and in another
/// zone, which bring their own.</item>
/// <item>Water: hook off, nothing written.</item>
/// </list>
/// P6.4a adds housing after the water, P6.4b festivals, P6.5a and P6.6 the lights (their own game layer). A restore runs once, then the
/// baseline is empty until the next touch. <see cref="Release"/> puts back some parts the same way while the rest stay held (a lock's
/// release). No game access: the offline tests compile this file. Framework thread only.
/// </summary>
/// <param name="gposing">Whether the game is in GPose at the restore: the time is written back only then.</param>
internal sealed class WorldBaseline(IWorldGame game, Action letGo, Func<bool> gposing, Action<string>? warn = null, WeatherRoute? weatherRoute = null)
{
    private readonly WeatherRoute route = weatherRoute ?? WorldLocks.Route;
    private EnvLayout sections;

    /// <summary>The parts a feature changed since the last restore.</summary>
    public WorldParts Touched { get; private set; }

    /// <summary>The time override at its touch; null while untouched.</summary>
    public WorldTime? Time { get; private set; }

    /// <summary>The weather shown at its touch, for the report; null while untouched.</summary>
    public WorldWeather? Weather { get; private set; }

    /// <summary>The weather manager's pick at the weather's touch, on the individual weather route only; null otherwise.</summary>
    public WorldWeatherPick? WeatherPick { get; private set; }

    /// <summary>The zone the sections were touched in; 0 while none is touched.</summary>
    public uint SectionTerritory { get; private set; }

    /// <summary>The touched sections' values as they go back: read at the touch, then the game's fresh copy each frame.</summary>
    public EnvLayout Sections => sections;

    /// <summary>
    /// Marks <paramref name="parts"/> as changed by a feature, before it writes them, reading each part not touched yet. False, marking
    /// nothing, when one of them can't be read: the feature must not write then. A part touched already keeps the values of its first touch.
    /// </summary>
    public bool Touch(WorldParts parts)
    {
        var fresh = parts & WorldParts.All & ~Touched;
        WorldTime? time = null;
        WorldWeather? weather = null;
        WorldWeatherPick? pick = null;
        EnvLayout? read = null;
        if ((fresh & WorldParts.Time) != 0 && (time = game.ReadTime()) == null)
            return false;
        if ((fresh & WorldParts.Weather) != 0 && (weather = game.ReadWeather()) == null)
            return false;
        if ((fresh & WorldParts.Weather) != 0 && route == WeatherRoute.IndividualWeather && (pick = game.ReadWeatherPick()) == null)
            return false;
        if ((fresh & WorldParts.Sections) != 0 && (read = game.ReadSections()) == null)
            return false;
        if (time != null)
            Time = time;
        if (weather != null)
            Weather = weather;
        if (pick != null)
            WeatherPick = pick;
        if (read is { } values)
        {
            if ((Touched & WorldParts.Sections) == 0)
                SectionTerritory = game.Territory;
            EnvSections.Copy(ref sections, values, fresh);
        }
        Touched |= fresh;
        return true;
    }

    /// <summary>The game's fresh values of <paramref name="mask"/>, copied in by the state copy detour; only touched sections are kept.</summary>
    public void Fresh(in EnvLayout state, WorldParts mask) => EnvSections.Copy(ref sections, state, mask & Touched & WorldParts.Sections);

    /// <summary>
    /// Lets the hooks go, then puts back the touched parts as the table says for <paramref name="exit"/>, then forgets them. A write that fails
    /// is reported and the rest still go back.
    /// </summary>
    public WorldRestore Restore(WorldExit exit, string reason)
    {
        var touched = Touched;
        var time = Time;
        var pick = WeatherPick;
        var kept = sections;
        var territory = SectionTerritory;
        Touched = WorldParts.None;
        Time = null;
        Weather = null;
        WeatherPick = null;
        SectionTerritory = 0;
        sections = default;
        letGo();
        return PutBack(touched, time, pick, kept, territory, exit, reason);
    }

    /// <summary>
    /// Puts back the touched parts among <paramref name="parts"/> by the restore table (the sections as on GPose end, the time only in GPose),
    /// then forgets them; the other parts stay held. The
    /// hooks aren't let go here: the caller takes the parts out of the plan first, so no detour writes them after they are back.
    /// </summary>
    public WorldRestore Release(WorldParts parts, string reason)
    {
        var released = parts & Touched;
        if (released == WorldParts.None)
            return default;
        var time = (released & WorldParts.Time) != 0 ? Time : null;
        var pick = (released & WorldParts.Weather) != 0 ? WeatherPick : null;
        var kept = sections;
        var territory = SectionTerritory;
        Touched &= ~released;
        if ((released & WorldParts.Time) != 0)
            Time = null;
        if ((released & WorldParts.Weather) != 0)
        {
            Weather = null;
            WeatherPick = null;
        }
        if ((Touched & WorldParts.Sections) == 0)
            SectionTerritory = 0;
        return PutBack(released, time, pick, kept, territory, WorldExit.GPoseEnded, reason);
    }

    private WorldRestore PutBack(WorldParts touched, WorldTime? time, WorldWeatherPick? pick, in EnvLayout kept, uint territory, WorldExit exit, string reason)
    {
        if (touched == WorldParts.None)
            return default;
        var written = WorldParts.None;
        var dropped = WorldParts.None;
        var letGoParts = touched & (WorldParts.Weather | WorldParts.Water);
        if ((touched & WorldParts.Time) != 0 && time is { } found)
        {
            // Out of GPose the game has cleared its own GPose override already: the time is the game's. A zone change and logout leave GPose
            // too, even when GPoseService hasn't seen it end yet.
            if (exit is WorldExit.ZoneChanged or WorldExit.Logout || !gposing())
                dropped |= WorldParts.Time;
            else if (Try(() => game.WriteTime(found), "the time", reason))
                written |= WorldParts.Time;
            else
                dropped |= WorldParts.Time;
        }
        if ((touched & WorldParts.Weather) != 0 && pick is { } foundPick)
        {
            letGoParts &= ~WorldParts.Weather;
            if (Try(() => game.WriteWeatherPick(foundPick), "the weather manager's pick", reason))
                written |= WorldParts.Weather;
            else
                dropped |= WorldParts.Weather;
        }
        var values = kept;
        var touchedSections = touched & WorldParts.Sections;
        if (touchedSections != WorldParts.None)
        {
            if (exit is WorldExit.ZoneChanged or WorldExit.Logout)
                dropped |= touchedSections;
            else if (game.Territory != territory)
            {
                warn?.Invoke($"The zone changed ({reason}): the environment sections {touchedSections} were left to the zone.");
                dropped |= touchedSections;
            }
            else if (Try(() => game.WriteSections(values, touchedSections), "the environment sections", reason))
                written |= touchedSections;
            else
                dropped |= touchedSections;
        }
        return new WorldRestore(written, letGoParts, dropped);
    }

    private bool Try(Action write, string what, string reason)
    {
        try
        {
            write();
            return true;
        }
        catch (Exception e)
        {
            warn?.Invoke($"Putting back {what} failed ({reason}): {e.GetType().Name}: {e.Message}");
            return false;
        }
    }
}
