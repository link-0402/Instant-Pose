using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Graphics.Environment;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using CsFramework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework;

namespace InstantPose.Game;

/// <summary>
/// The Eorzea clock as the game holds it (<c>ClientTime</c> at <c>Framework</c>+0x1770): the clock, the override pair, the unnamed pair at
/// +0x20 and +0x28 that the time function reads the same way just before it (p6-map section 3), <c>EnvManager.DayTimeSeconds</c>, and the time
/// the game shows from them (<see cref="EorzeaClock.Shown"/>).
/// </summary>
internal readonly record struct WorldClock(long EorzeaTime, float Milliseconds, WorldTime Override, long UnnamedOverride, byte UnnamedFlag, float? DayTimeSeconds,
    long Shown);

/// <summary>
/// The weather as the environment manager and the weather manager hold it: the weather shown with its transition, the weather manager's
/// fields (with the unnamed individual weather flag at +0x68) and <c>GetCurrentWeather()</c>, and the zone's weathers (<c>EnvScene.WeatherIds</c>,
/// +0x30; Brio reads +0x2C) as <see cref="ZoneWeathers.Parse"/> gives them.
/// </summary>
internal readonly record struct WorldWeatherState(WorldWeather Shown, float ActiveTransitionTime, float CurrentTransitionTime, float TransitionProgress,
    byte ManagerWeatherId, byte WeatherOverride, byte IndividualWeatherId, byte IndividualFlag, byte Current, byte[] Zone);

/// <summary>The festivals: <c>GameMain</c>'s active and queued sets and the active layout's <c>FestivalStatus</c> (null without a layout).</summary>
internal readonly record struct WorldFestivals(WorldFestival[] Active, WorldFestival[] Queued, uint? LayoutStatus);

/// <summary>
/// Reads and writes the world's state through ClientStructs' <c>EnvManager</c>, <c>ClientTime</c>, <c>WeatherManager</c>,
/// <c>HousingManager</c>/<c>IndoorTerritory</c>, <c>GameMain</c> and <c>LayoutWorld</c>, and the environment sections through
/// <see cref="EnvLayout"/>. Nothing here reaches the server: every field is the client's rendering or layout input. It writes only what the
/// baseline puts back (the time override pair, the weather shown, the weather manager's pick, the sections, the house's runtime brightness
/// and SSAO, the festivals through the game's own calls) and, on the individual weather route, the held weather; never a saved housing field
/// or <c>GroupPoseModule</c>. Framework thread only.
/// </summary>
internal sealed unsafe class WorldState : IWorldGame
{
    // WeatherManager: the byte after IndividualWeatherId (+0x67) that makes its update copy that id into WeatherOverride (+0x65) when 1; unnamed
    // in ClientStructs (p6-map section 3, the update 0xE15470).
    private const int IndividualFlagOffset = 0x68;

    public uint Territory => GameMain.Instance()->CurrentTerritoryTypeId;

    /// <summary>
    /// The housing SSAO function (Ktisis's signature, offline 0xE20E50; <c>WorldHooks.SsaoAddress</c>), 0 when the scan found none or several.
    /// It takes the housing manager and the flag, reads the indoor territory at +0x10, stores the flag at +0x65 of a global object and writes
    /// <c>IndoorTerritory.SSAOEnable</c>; no saved field (p6-map section 3).
    /// </summary>
    public nint SsaoFunction { get; set; }

    /// <summary>The environment manager's address, or 0 without one.</summary>
    public static nint EnvManagerAddress() => (nint)EnvManager.Instance();

    /// <summary><c>&amp;EnvManager.Instance()-&gt;EnvState</c>, the state copy's one destination the plan means; 0 without a manager.</summary>
    public static nint EnvStateAddress()
    {
        var env = EnvManager.Instance();
        return env == null ? 0 : (nint)(&env->EnvState);
    }

    /// <summary>The environment scene's address, or 0.</summary>
    public static nint EnvSceneAddress()
    {
        var env = EnvManager.Instance();
        return env == null ? 0 : (nint)env->EnvScene;
    }

    public WorldTime? ReadTime()
    {
        var framework = CsFramework.Instance();
        if (framework == null)
            return null;
        ref var time = ref framework->ClientTime;
        return new WorldTime(time.EorzeaTimeOverride, time.IsEorzeaTimeOverridden);
    }

    public void WriteTime(WorldTime value)
    {
        var framework = CsFramework.Instance();
        if (framework == null)
            return;
        ref var time = ref framework->ClientTime;
        time.EorzeaTimeOverride = value.Override;
        time.IsEorzeaTimeOverridden = value.Overridden;
    }

    public long? ReadShownTime() => Clock()?.Shown;

    public WorldWeather? ReadWeather()
    {
        var env = EnvManager.Instance();
        return env == null ? null : new WorldWeather(env->ActiveWeather, env->TransitionTime);
    }

    public byte? ReadCurrentWeather()
    {
        var manager = WeatherManager.Instance();
        return manager == null ? null : manager->GetCurrentWeather();
    }

    public void WriteActiveWeather(byte id)
    {
        var env = EnvManager.Instance();
        if (env != null)
            env->ActiveWeather = id;
    }

    public byte[] ReadZoneWeathers()
    {
        var env = EnvManager.Instance();
        return env != null && env->EnvScene != null ? ZoneWeathers.Parse(env->EnvScene->WeatherIds) : [];
    }

    public WorldWeatherPick? ReadWeatherPick()
    {
        var manager = WeatherManager.Instance();
        return manager == null ? null : new WorldWeatherPick(manager->WeatherOverride, manager->IndividualWeatherId, *((byte*)manager + IndividualFlagOffset));
    }

    public void WriteWeatherPick(WorldWeatherPick pick)
    {
        var manager = WeatherManager.Instance();
        if (manager == null)
            return;
        manager->WeatherOverride = pick.WeatherOverride;
        manager->IndividualWeatherId = pick.IndividualWeatherId;
        *((byte*)manager + IndividualFlagOffset) = pick.IndividualFlag;
    }

    /// <summary>The individual weather route's hold (<see cref="WeatherRoute.IndividualWeather"/>): the weather manager's individual weather and its flag.</summary>
    public static void HoldIndividualWeather(byte weather)
    {
        var manager = WeatherManager.Instance();
        if (manager == null)
            return;
        manager->IndividualWeatherId = weather;
        *((byte*)manager + IndividualFlagOffset) = 1;
    }

    public EnvLayout? ReadSections()
    {
        var env = EnvManager.Instance();
        return env == null ? null : *(EnvLayout*)&env->EnvState;
    }

    public void WriteSections(in EnvLayout values, WorldParts sections)
    {
        var env = EnvManager.Instance();
        if (env == null)
            return;
        EnvSections.Copy(ref *(EnvLayout*)&env->EnvState, values, sections);
    }

    /// <summary>The clock; null without <c>Framework</c>.</summary>
    public WorldClock? Clock()
    {
        var framework = CsFramework.Instance();
        if (framework == null)
            return null;
        var time = &framework->ClientTime;
        var env = EnvManager.Instance();
        var named = new WorldTime(time->EorzeaTimeOverride, time->IsEorzeaTimeOverridden);
        var unnamed = *(long*)((byte*)time + 0x20);
        var unnamedFlag = *((byte*)time + 0x28);
        return new WorldClock(time->EorzeaTime, time->EorzeaTimeMilliseconds, named, unnamed, unnamedFlag, env == null ? null : env->DayTimeSeconds,
            EorzeaClock.Shown(time->EorzeaTime, unnamed, unnamedFlag != 0, named));
    }

    /// <summary>The weather; null without an environment manager.</summary>
    public WorldWeatherState? Weather()
    {
        var env = EnvManager.Instance();
        if (env == null)
            return null;
        var manager = WeatherManager.Instance();
        byte[] zone = env->EnvScene != null ? ZoneWeathers.Parse(env->EnvScene->WeatherIds) : [];
        return new WorldWeatherState(new WorldWeather(env->ActiveWeather, env->TransitionTime), env->ActiveTransitionTime, env->CurrentTransitionTime,
            env->TransitionProgress, manager->WeatherId, manager->WeatherOverride, manager->IndividualWeatherId, *((byte*)manager + IndividualFlagOffset),
            manager->GetCurrentWeather(), zone);
    }

    /// <summary>The house's brightness and SSAO; null outside a house (no housing manager, not inside, or no indoor territory).</summary>
    public WorldHousing? ReadHousing()
    {
        var house = Interior(out _);
        return house == null ? null : new WorldHousing((nint)house, house->InvertedBrightness, house->BrightnessCurrent, house->BrightnessTarget,
            house->BrightnessTransitionSpeed, house->IsBrightnessTransitioning, house->SSAOEnable, house->SavedInvertedBrightness, house->SavedSSAOEnable);
    }

    /// <summary>Both plugins' setter: the runtime target, the speed from the current brightness and the transition flag; nothing saved.</summary>
    public void WriteBrightness(float target)
    {
        var house = Interior(out _);
        if (house == null)
            throw new InvalidOperationException("not in a housing interior");
        house->BrightnessTransitionSpeed = WorldWaterHousing.Speed(house->BrightnessCurrent, target);
        house->BrightnessTarget = target;
        house->IsBrightnessTransitioning = true;
    }

    /// <summary>Ktisis's call: the game's function with the housing manager and the flag.</summary>
    public void WriteSsao(bool on)
    {
        if (SsaoFunction == 0)
            throw new InvalidOperationException("the housing SSAO function wasn't found");
        if (Interior(out var manager) == null)
            throw new InvalidOperationException("not in a housing interior");
        ((delegate* unmanaged<HousingManager*, byte, nint>)SsaoFunction)(manager, on ? (byte)1 : (byte)0);
    }

    /// <summary>The indoor territory while inside one, with its housing manager; null otherwise.</summary>
    private static IndoorTerritory* Interior(out HousingManager* manager)
    {
        manager = HousingManager.Instance();
        if (manager == null || !manager->IsInside())
            return null;
        return manager->IndoorTerritory;
    }

    public WorldFestivals Festivals()
    {
        var main = GameMain.Instance();
        return new WorldFestivals(Slots(main->ActiveFestivals), Slots(main->QueuedFestivals), ReadFestivalStatus());
    }

    public WorldFestival[]? ReadFestivals()
    {
        var main = GameMain.Instance();
        return main == null ? null : Slots(main->ActiveFestivals);
    }

    public uint? ReadFestivalStatus()
    {
        var layout = LayoutWorld.Instance();
        var active = layout != null ? layout->ActiveLayout : null;
        return active != null ? active->FestivalStatus : null;
    }

    /// <summary>ClientStructs' call, the slots in order (offline, the game's n-th argument is slot n - 1; Brio's interleaved order is wrong).</summary>
    public void SetFestivals(WorldFestival[] slots)
    {
        var main = Main();
        var f = Arguments(slots);
        main->SetActiveFestivals(f[0], f[1], f[2], f[3], f[4], f[5], f[6], f[7]);
    }

    public void QueueFestivals(WorldFestival[] slots)
    {
        var main = Main();
        var f = Arguments(slots);
        main->QueueActiveFestivals(f[0], f[1], f[2], f[3], f[4], f[5], f[6], f[7]);
    }

    private static GameMain* Main()
    {
        var main = GameMain.Instance();
        if (main == null)
            throw new InvalidOperationException("GameMain isn't there");
        if (main->ActiveFestivals.Length != FestivalSlots.Count)
            throw new InvalidOperationException($"GameMain has {main->ActiveFestivals.Length} festival slots, not {FestivalSlots.Count}");
        return main;
    }

    private static GameMain.Festival[] Arguments(WorldFestival[] slots) =>
        [.. FestivalSlots.Arguments(slots).Select(slot => new GameMain.Festival { Id = slot.Id, Phase = slot.Phase })];

    private static WorldFestival[] Slots(Span<GameMain.Festival> festivals)
    {
        var slots = new WorldFestival[festivals.Length];
        for (var i = 0; i < festivals.Length; i++)
            slots[i] = new WorldFestival(festivals[i].Id, festivals[i].Phase);
        return slots;
    }
}
