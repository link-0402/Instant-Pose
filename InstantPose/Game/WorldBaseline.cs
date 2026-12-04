namespace InstantPose.Game;

/// <summary>
/// The time override as the game holds it (<c>ClientTime.EorzeaTimeOverride</c> and <c>IsEorzeaTimeOverridden</c>). With the flag clear, a
/// non-zero value is an offset the game adds to the clock (p6-map section 3), so both are put back together.
/// </summary>
internal readonly record struct WorldTime(long Override, bool Overridden);

/// <summary>The weather the environment manager shows (<c>EnvManager.ActiveWeather</c>) and its transition time.</summary>
internal readonly record struct WorldWeather(byte Active, float TransitionTime);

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

    /// <summary>The weather shown, or null without an environment manager.</summary>
    WorldWeather? ReadWeather();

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
/// <item>Time: the override value and its flag written back as found, on every exit (the clock is the client's, not the zone's).</item>
/// <item>Weather: hook off, nothing written; the game picks the zone's weather again (P6.2 writes it only if open check 3 shows it doesn't).</item>
/// <item>Sections: the game's fresh values, which the state copy detour hands over every frame (<see cref="Fresh"/>; read at the touch in case
/// it doesn't run), written back on GPose end and unload while the zone is the touch's; dropped on a zone change, on logout and in another
/// zone, which bring their own.</item>
/// <item>Water: hook off, nothing written.</item>
/// </list>
/// P6.4a adds housing after the water, P6.4b festivals, P6.5a and P6.6 the lights (their own game layer). A restore runs once, then the
/// baseline is empty until the next touch. No game access: the offline tests compile this file. Framework thread only.
/// </summary>
internal sealed class WorldBaseline(IWorldGame game, Action letGo, Action<string>? warn = null)
{
    private EnvLayout sections;

    /// <summary>The parts a feature changed since the last restore.</summary>
    public WorldParts Touched { get; private set; }

    /// <summary>The time override at its touch; null while untouched.</summary>
    public WorldTime? Time { get; private set; }

    /// <summary>The weather shown at its touch, for the report; null while untouched.</summary>
    public WorldWeather? Weather { get; private set; }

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
        EnvLayout? read = null;
        if ((fresh & WorldParts.Time) != 0 && (time = game.ReadTime()) == null)
            return false;
        if ((fresh & WorldParts.Weather) != 0 && (weather = game.ReadWeather()) == null)
            return false;
        if ((fresh & WorldParts.Sections) != 0 && (read = game.ReadSections()) == null)
            return false;
        if (time != null)
            Time = time;
        if (weather != null)
            Weather = weather;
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
        var kept = sections;
        var territory = SectionTerritory;
        Touched = WorldParts.None;
        Time = null;
        Weather = null;
        SectionTerritory = 0;
        sections = default;
        letGo();
        if (touched == WorldParts.None)
            return default;
        var written = WorldParts.None;
        var dropped = WorldParts.None;
        if ((touched & WorldParts.Time) != 0 && time is { } found)
        {
            if (Try(() => game.WriteTime(found), "the time", reason))
                written |= WorldParts.Time;
            else
                dropped |= WorldParts.Time;
        }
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
            else if (Try(() => game.WriteSections(kept, touchedSections), "the environment sections", reason))
                written |= touchedSections;
            else
                dropped |= touchedSections;
        }
        return new WorldRestore(written, touched & (WorldParts.Weather | WorldParts.Water), dropped);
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
