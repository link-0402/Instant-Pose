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

/// <summary>
/// The house's runtime brightness and SSAO and the saved values (<c>IndoorTerritory</c>; <see cref="Interior"/> is its address, an identity
/// key only). P6.4a writes the runtime brightness and, through the game's function, the runtime SSAO; never the saved fields (p6-map section 5).
/// </summary>
internal readonly record struct WorldHousing(nint Interior, byte InvertedBrightness, float BrightnessCurrent, float BrightnessTarget,
    float BrightnessTransitionSpeed, bool IsBrightnessTransitioning, bool SSAOEnable, byte SavedInvertedBrightness, bool SavedSSAOEnable);

/// <summary>
/// The house's brightness target and SSAO as found, each at its own first touch, with the interior and zone they belong to: they go back only
/// while the game's interior is still that one.
/// </summary>
internal readonly record struct WorldHousingFound(nint Interior, uint Territory, float BrightnessTarget, bool SSAOEnable);

/// <summary>Why the world is put back: each decides what a place-bound part (the sections, the house) gets.</summary>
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

    /// <summary>The zone's weather now (<c>WeatherManager.GetCurrentWeather()</c>), or null without a weather manager.</summary>
    byte? ReadCurrentWeather();

    /// <summary>Writes <c>EnvManager.ActiveWeather</c>, the weather shown.</summary>
    void WriteActiveWeather(byte id);

    /// <summary>The zone's weathers (<see cref="ZoneWeathers.Parse"/> of the environment scene's <c>WeatherIds</c>); empty without a scene.</summary>
    byte[] ReadZoneWeathers();

    /// <summary>The weather manager's pick, or null without one.</summary>
    WorldWeatherPick? ReadWeatherPick();

    void WriteWeatherPick(WorldWeatherPick pick);

    /// <summary>The environment state's sections, or null without an environment manager.</summary>
    EnvLayout? ReadSections();

    /// <summary>Writes only the <paramref name="sections"/> of <paramref name="values"/> into the environment state.</summary>
    void WriteSections(in EnvLayout values, WorldParts sections);

    /// <summary>The house's brightness and SSAO, or null outside a housing interior.</summary>
    WorldHousing? ReadHousing();

    /// <summary>
    /// Moves the house's runtime brightness to <paramref name="target"/>: <c>BrightnessTarget</c>, <c>BrightnessTransitionSpeed</c>
    /// (<see cref="WorldWaterHousing.Speed"/>) and <c>IsBrightnessTransitioning</c>, as both plugins' setters do. Throws outside an interior.
    /// </summary>
    void WriteBrightness(float target);

    /// <summary>Sets the house's runtime SSAO through the game's function (called, not hooked). Throws outside an interior or without the function.</summary>
    void WriteSsao(bool on);

    /// <summary>The active festivals (<c>GameMain.ActiveFestivals</c>, <see cref="FestivalSlots.Count"/> slots), or null without <c>GameMain</c>.</summary>
    WorldFestival[]? ReadFestivals();

    /// <summary>The active layout's <c>FestivalStatus</c>, or null without a layout.</summary>
    uint? ReadFestivalStatus();

    /// <summary>Sends the slots to <c>GameMain.SetActiveFestivals</c> in <see cref="FestivalSlots.Arguments"/>' order. Throws without <c>GameMain</c>.</summary>
    void SetFestivals(WorldFestival[] slots);

    /// <summary>Sends the slots to <c>GameMain.QueueActiveFestivals</c>, the game's own queue, in the same order. Throws without <c>GameMain</c>.</summary>
    void QueueFestivals(WorldFestival[] slots);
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
/// <item>Weather: hook off, then, on GPose end, unload and a release, the zone's weather now (<c>WeatherManager.GetCurrentWeather()</c>, or
/// the weather shown at the touch when that is 0) written into <c>ActiveWeather</c>: the game doesn't pick it again by itself until GPose is
/// entered again (measured in game 2026-12-04, Empyreum: a held weather stayed after the release and after GPose). A zone change and logout
/// only let it go: the new zone picks its own. On the individual weather route, the weather manager's pick goes back as found instead.</item>
/// <item>Sections: the game's fresh values, which the state copy detour hands over every frame (<see cref="Fresh"/>; read at the touch in case
/// it doesn't run), written back on GPose end and unload while the zone is the touch's; dropped on a zone change, on logout and in another
/// zone, which bring their own.</item>
/// <item>Water: hook off, nothing written.</item>
/// <item>House: the brightness target and the SSAO found at their touch (not the saved values, which normally agree: the found ones are what
/// Instant Pose changed), the brightness by a transition, the SSAO through the game's function, on GPose end, unload and a release while the
/// game's interior and zone are still the touch's; dropped unwritten on a zone change, on logout or in another interior (it is gone). Never a
/// saved field.</item>
/// <item>Festivals: the set found at the first change (the set still waiting for the layout then, else the game's), handed to the
/// <see cref="FestivalQueue"/> on GPose end, unload and a release while the zone is the touch's: sent once the layout is idle, on unload
/// through the game's own queue; dropped unwritten on a zone change, on logout and in another zone, which load their own (Brio's
/// <c>OnTerritoryChanged</c>). Whatever set still waits is dropped on a zone change and logout and sent to the game's queue on unload, touched
/// or not.</item>
/// </list>
/// P6.5a and P6.6 add the lights (their own game layer). A restore runs once, then the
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

    /// <summary>The house's brightness and SSAO as found, with its interior and zone; null while neither is touched.</summary>
    public WorldHousingFound? Housing { get; private set; }

    /// <summary>The festival set found at the first change, slot for slot; null while untouched.</summary>
    public WorldFestival[]? Festivals { get; private set; }

    /// <summary>The zone the festivals were found in; 0 while untouched.</summary>
    public uint FestivalTerritory { get; private set; }

    /// <summary>The festival set waiting for the layout: a change's, or a put back's after GPose ended. Ticked by the session.</summary>
    public FestivalQueue FestivalQueue { get; } = new(game, warn);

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
        WorldHousing? house = null;
        if ((fresh & WorldParts.Time) != 0 && (time = game.ReadTime()) == null)
            return false;
        if ((fresh & WorldParts.Weather) != 0 && (weather = game.ReadWeather()) == null)
            return false;
        if ((fresh & WorldParts.Weather) != 0 && route == WeatherRoute.IndividualWeather && (pick = game.ReadWeatherPick()) == null)
            return false;
        if ((fresh & WorldParts.Sections) != 0 && (read = game.ReadSections()) == null)
            return false;
        // Outside a housing interior there is no house to touch.
        if ((fresh & WorldParts.Housing) != 0 && (house = game.ReadHousing()) == null)
            return false;
        // A put back still waiting for the layout is what the game will show: the game's set is still ours.
        WorldFestival[]? festivals = null;
        if ((fresh & WorldParts.Festivals) != 0 && (festivals = FestivalQueue.PendingHere ?? game.ReadFestivals()) == null)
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
        if (house is { } h)
        {
            // The interior and zone of the first housing touch; each part's value read at its own touch.
            var found = Housing ?? new WorldHousingFound(h.Interior, game.Territory, h.BrightnessTarget, h.SSAOEnable);
            if ((fresh & WorldParts.Brightness) != 0)
                found = found with { BrightnessTarget = h.BrightnessTarget };
            if ((fresh & WorldParts.Ssao) != 0)
                found = found with { SSAOEnable = h.SSAOEnable };
            Housing = found;
        }
        if (festivals != null)
        {
            Festivals = [.. festivals];
            FestivalTerritory = game.Territory;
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
        var weather = Weather;
        var pick = WeatherPick;
        var kept = sections;
        var territory = SectionTerritory;
        var housing = Housing;
        var festivals = Festivals;
        var festivalTerritory = FestivalTerritory;
        Touched = WorldParts.None;
        Time = null;
        Weather = null;
        WeatherPick = null;
        SectionTerritory = 0;
        sections = default;
        Housing = null;
        Festivals = null;
        FestivalTerritory = 0;
        letGo();
        // The new zone loads its own festivals: nothing waiting goes on there, touched or not.
        if (exit is WorldExit.ZoneChanged or WorldExit.Logout)
            FestivalQueue.Drop();
        var result = PutBack(touched, time, weather, pick, kept, territory, housing, festivals, festivalTerritory, exit, reason);
        // No tick comes after an unload: a set still waiting goes to the game's own queue.
        if (exit == WorldExit.Unload)
            Try(() => FestivalQueue.Flush(), "the festivals waiting for the layout", reason);
        return result;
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
        var weather = (released & WorldParts.Weather) != 0 ? Weather : null;
        var pick = (released & WorldParts.Weather) != 0 ? WeatherPick : null;
        var kept = sections;
        var territory = SectionTerritory;
        var housing = Housing;
        var festivals = Festivals;
        var festivalTerritory = FestivalTerritory;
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
        if ((Touched & WorldParts.Housing) == 0)
            Housing = null;
        if ((released & WorldParts.Festivals) != 0)
        {
            Festivals = null;
            FestivalTerritory = 0;
        }
        return PutBack(released, time, weather, pick, kept, territory, housing, festivals, festivalTerritory, WorldExit.GPoseEnded, reason);
    }

    private WorldRestore PutBack(WorldParts touched, WorldTime? time, WorldWeather? weather, WorldWeatherPick? pick, in EnvLayout kept, uint territory,
        WorldHousingFound? housing, WorldFestival[]? festivals, uint festivalTerritory, WorldExit exit, string reason)
    {
        if (touched == WorldParts.None)
            return default;
        var written = WorldParts.None;
        var dropped = WorldParts.None;
        var letGoParts = touched & (WorldParts.Weather | WorldParts.Water);
        var placeGone = exit is WorldExit.ZoneChanged or WorldExit.Logout;
        if ((touched & WorldParts.Time) != 0 && time is { } found)
        {
            // Out of GPose the game has cleared its own GPose override already: the time is the game's. A zone change and logout leave GPose
            // too, even when GPoseService hasn't seen it end yet.
            if (placeGone || !gposing())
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
        else if ((touched & WorldParts.Weather) != 0 && route == WeatherRoute.ActiveWeather && !placeGone && ZoneWeather(weather) is var zone and not 0)
        {
            // The game keeps the held id until GPose is entered again (measured 2026-12-04): the zone's weather goes back in by hand.
            letGoParts &= ~WorldParts.Weather;
            if (Try(() => game.WriteActiveWeather(zone), "the zone's weather", reason))
                written |= WorldParts.Weather;
            else
                dropped |= WorldParts.Weather;
        }
        var values = kept;
        var touchedSections = touched & WorldParts.Sections;
        if (touchedSections != WorldParts.None)
        {
            if (placeGone)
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
        var touchedHousing = touched & WorldParts.Housing;
        if (touchedHousing != WorldParts.None && housing is { } foundHouse)
        {
            if (placeGone)
                dropped |= touchedHousing;
            // GPose's end can come before the zone change's event: an interior that isn't the touch's (or none) is gone too.
            else if (game.ReadHousing() is not { } now || now.Interior != foundHouse.Interior || game.Territory != foundHouse.Territory)
            {
                warn?.Invoke($"The house changed ({reason}): its {touchedHousing} were left to the game.");
                dropped |= touchedHousing;
            }
            else
            {
                if ((touchedHousing & WorldParts.Brightness) != 0)
                {
                    if (Try(() => game.WriteBrightness(foundHouse.BrightnessTarget), "the house's brightness", reason))
                        written |= WorldParts.Brightness;
                    else
                        dropped |= WorldParts.Brightness;
                }
                if ((touchedHousing & WorldParts.Ssao) != 0)
                {
                    if (Try(() => game.WriteSsao(foundHouse.SSAOEnable), "the house's SSAO", reason))
                        written |= WorldParts.Ssao;
                    else
                        dropped |= WorldParts.Ssao;
                }
            }
        }
        if ((touched & WorldParts.Festivals) != 0 && festivals is { } foundSet)
        {
            // Written here means handed to the queue: sent now when the layout is idle, else once it is (on unload, the game's own queue).
            if (placeGone)
                dropped |= WorldParts.Festivals;
            else if (game.Territory != festivalTerritory)
            {
                warn?.Invoke($"The zone changed ({reason}): the festivals were left to the zone.");
                dropped |= WorldParts.Festivals;
            }
            else if (Try(() => FestivalQueue.Request(foundSet), "the festivals", reason))
                written |= WorldParts.Festivals;
            else
                dropped |= WorldParts.Festivals;
        }
        return new WorldRestore(written, letGoParts, dropped);
    }

    /// <summary>The zone's weather to put back: the weather manager's current one, else the one shown at the touch; 0 for none.</summary>
    private byte ZoneWeather(WorldWeather? found)
    {
        try
        {
            return game.ReadCurrentWeather() is { } current and not 0 ? current : found?.Active ?? 0;
        }
        catch (Exception e)
        {
            warn?.Invoke($"Reading the zone's weather failed: {e.GetType().Name}: {e.Message}");
            return found?.Active ?? 0;
        }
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
