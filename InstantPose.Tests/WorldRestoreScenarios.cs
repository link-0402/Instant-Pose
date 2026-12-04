using System.Numerics;
using System.Runtime.InteropServices;
using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The world foundation (P6.1) on a fake game: the environment sections' layout against the offsets Brio and Ktisis agree on; the copy by
/// flag; the state copy detour's work with its destination check; the plan's hook needs; the baseline's touch (values read at the first touch,
/// all or nothing), the restore that lets the hooks go before any write, puts back only the touched parts in the table's order, writes nothing
/// when nothing was touched, drops the sections on a zone change, logout or in another zone, never runs twice, and carries on past a failed
/// write; the time goes back only while still in GPose, after GPose has ended it is left to the game.
/// </summary>
internal static class WorldRestoreScenarios
{
    public static void Run()
    {
        Scenarios.Run(LayoutOffsets);
        Scenarios.Run(CopyByFlag);
        Scenarios.Run(CopyDestination);
        Scenarios.Run(PlanNeeds);
        Scenarios.Run(TouchReadsFound);
        Scenarios.Run(TouchAllOrNothing);
        Scenarios.Run(UntouchedWritesNothing);
        Scenarios.Run(RestoreOrder);
        Scenarios.Run(FreshGoesBack);
        Scenarios.Run(PlaceGoneDropsSections);
        Scenarios.Run(NotTwice);
        Scenarios.Run(WriteThrows);
        Scenarios.Run(TimeLeftToGameAfterGPose);
    }

    private const uint Gridania = 132;
    private const nint EnvState = 0x7000_0058;
    private const nint OtherState = 0x7100_0028;

    private static readonly WorldParts[] EachSection =
        [WorldParts.Sky, WorldParts.Lighting, WorldParts.Stars, WorldParts.Fog, WorldParts.Clouds, WorldParts.Rain, WorldParts.Dust, WorldParts.Wind];

    /// <summary>A game with a time override, a weather, an environment state and a zone; every write in order, after the hooks' let go.</summary>
    private sealed class FakeWorld : IWorldGame
    {
        public readonly List<string> Log = [];
        public uint Territory { get; set; } = Gridania;
        public WorldTime? Time = new(0, false);
        public WorldWeather? Weather = new(2, 0.5f);
        public EnvLayout? State = Layout(1);
        public bool ThrowTime;
        /// <summary>Whether the game is in GPose at the restore (false once GPose has ended, as GPoseService says when its end runs).</summary>
        public bool GPosing = true;

        public WorldTime? ReadTime() => Time;

        public void WriteTime(WorldTime time)
        {
            Log.Add($"time {time.Override} {time.Overridden}");
            if (ThrowTime)
                throw new InvalidOperationException("no framework");
            Time = time;
        }

        public long? ReadShownTime() => Time is { } time ? EorzeaClock.Shown(0, 0, false, time) : null;

        public WorldWeather? ReadWeather() => Weather;

        /// <summary>The zone's weather now, which differs from the one shown at the touch.</summary>
        public byte? CurrentWeather = 3;

        public byte? ReadCurrentWeather() => CurrentWeather;

        public void WriteActiveWeather(byte id) => Log.Add($"weather {id}");

        public byte[] ReadZoneWeathers() => [2, 3];

        public WorldHousing? ReadHousing() => null;

        public void WriteBrightness(float target) => Log.Add($"brightness {target}");

        public void WriteSsao(bool on) => Log.Add($"ssao {on}");

        public WorldFestival[]? ReadFestivals() => null;

        public uint? ReadFestivalStatus() => null;

        public void SetFestivals(WorldFestival[] slots) => Log.Add("festivals");

        public void QueueFestivals(WorldFestival[] slots) => Log.Add("festivals queued");

        public WorldWeatherPick? ReadWeatherPick() => null;

        public void WriteWeatherPick(WorldWeatherPick pick) => Log.Add($"pick {pick}");

        public EnvLayout? ReadSections() => State;

        public void WriteSections(in EnvLayout values, WorldParts sections)
        {
            Log.Add($"sections {sections}");
            var state = State!.Value;
            EnvSections.Copy(ref state, values, sections);
            State = state;
        }
    }

    private static (FakeWorld Game, WorldBaseline Baseline, List<string> Warnings) Fixture()
    {
        var game = new FakeWorld();
        var warnings = new List<string>();
        return (game, new WorldBaseline(game, () => game.Log.Add("let go"), () => game.GPosing, warnings.Add), warnings);
    }

    /// <summary>An environment state whose every section's first and last field holds <paramref name="k"/> (plus a step per section).</summary>
    private static EnvLayout Layout(float k)
    {
        var state = new EnvLayout { SkyId = (uint)k, Rain = k + 0.5f };
        state.Lighting.SunLightColor = new Vector3(k + 1);
        state.Lighting.Unknown38 = k + 1;
        state.Stars.ConstellationIntensity = k + 2;
        state.Stars.MoonBrightness = k + 2;
        state.Fog.Color = new Vector4(k + 3);
        state.Fog.SkyVisibility = k + 3;
        state.Clouds.CloudColor = new Vector3(k + 4);
        state.Clouds.CloudSideTexture = (uint)(k + 4);
        state.Rainfall.Raindrops = k + 5;
        state.Rainfall.Unknown30 = (uint)(k + 5);
        state.Dust.Unknown00 = k + 6;
        state.Dust.TextureId = (uint)(k + 6);
        state.Wind.Direction = k + 7;
        state.Wind.Speed = k + 7;
        return state;
    }

    /// <summary>A section's first and last field, as numbers.</summary>
    private static (float First, float Last) Mark(in EnvLayout state, WorldParts part) => part switch
    {
        WorldParts.Sky => (state.SkyId, state.SkyId),
        WorldParts.Lighting => (state.Lighting.SunLightColor.X, state.Lighting.Unknown38),
        WorldParts.Stars => (state.Stars.ConstellationIntensity, state.Stars.MoonBrightness),
        WorldParts.Fog => (state.Fog.Color.X, state.Fog.SkyVisibility),
        WorldParts.Clouds => (state.Clouds.CloudColor.X, state.Clouds.CloudSideTexture),
        WorldParts.Rain => (state.Rainfall.Raindrops, state.Rainfall.Unknown30),
        WorldParts.Dust => (state.Dust.Unknown00, state.Dust.TextureId),
        WorldParts.Wind => (state.Wind.Direction, state.Wind.Speed),
        _ => throw new ArgumentException($"not a section: {part}"),
    };

    /// <summary>Whether every section of <paramref name="state"/> named in <paramref name="from"/> is <paramref name="a"/>'s and every other one <paramref name="b"/>'s.</summary>
    private static bool Sections(in EnvLayout state, WorldParts from, in EnvLayout a, in EnvLayout b)
    {
        foreach (var part in EachSection)
            if (Mark(state, part) != Mark((from & part) != 0 ? a : b, part))
                return false;
        return true;
    }

    static void LayoutOffsets()
    {
        int Offset(string field) => (int)Marshal.OffsetOf<EnvLayout>(field);
        Assertions.Check(Offset(nameof(EnvLayout.SkyId)) == 0x8 && Offset(nameof(EnvLayout.Lighting)) == 0x20 && Offset(nameof(EnvLayout.Stars)) == 0x98
            && Offset(nameof(EnvLayout.Fog)) == 0xC0 && Offset(nameof(EnvLayout.Rain)) == 0x12C && Offset(nameof(EnvLayout.Clouds)) == 0x148
            && Offset(nameof(EnvLayout.Rainfall)) == 0x170 && Offset(nameof(EnvLayout.Dust)) == 0x1A4 && Offset(nameof(EnvLayout.Wind)) == 0x1D8,
            "layout: the sections at Brio's and Ktisis's offsets, ClientStructs' Rain at +0x12C");
        Assertions.Check(Marshal.SizeOf<EnvLighting>() == 0x40 && Marshal.SizeOf<EnvStars>() == 0x28 && Marshal.SizeOf<EnvFog>() == 0x28
            && Marshal.SizeOf<EnvClouds>() == 0x28 && Marshal.SizeOf<EnvRainfall>() == 0x34 && Marshal.SizeOf<EnvDust>() == 0x34 && Marshal.SizeOf<EnvWind>() == 0xC,
            "layout: each section's size as both plugins give it");
        Assertions.Check(Offset(nameof(EnvLayout.Rainfall)) + Marshal.SizeOf<EnvRainfall>() == Offset(nameof(EnvLayout.Dust))
            && Offset(nameof(EnvLayout.Dust)) + Marshal.SizeOf<EnvDust>() == Offset(nameof(EnvLayout.Wind))
            && Marshal.SizeOf<EnvLayout>() == 0x1E4, "layout: rain, dust and wind packed tight, the layout ends with the wind at 0x1E4");
        Assertions.Check((int)Marshal.OffsetOf<EnvStars>(nameof(EnvStars.MoonBrightness)) == 0x24 && (int)Marshal.OffsetOf<EnvFog>(nameof(EnvFog.SkyVisibility)) == 0x24
            && (int)Marshal.OffsetOf<EnvClouds>(nameof(EnvClouds.CloudSideTexture)) == 0x24 && (int)Marshal.OffsetOf<EnvRainfall>(nameof(EnvRainfall.Color)) == 0x18
            && (int)Marshal.OffsetOf<EnvDust>(nameof(EnvDust.TextureId)) == 0x30 && (int)Marshal.OffsetOf<EnvWind>(nameof(EnvWind.Speed)) == 0x8
            && (int)Marshal.OffsetOf<EnvLighting>(nameof(EnvLighting.Temperature)) == 0x2C, "layout: the last fields inside each section");
    }

    static void CopyByFlag()
    {
        var game = Layout(10);
        var ours = Layout(50);
        var dest = game;
        EnvSections.Copy(ref dest, ours, WorldParts.None);
        Assertions.Check(Sections(dest, WorldParts.None, ours, game), "copy: no flag copies nothing");
        foreach (var part in EachSection)
        {
            dest = game;
            EnvSections.Copy(ref dest, ours, part);
            Assertions.Check(Sections(dest, part, ours, game), $"copy: {part} alone copies only its section");
        }
        dest = game;
        EnvSections.Copy(ref dest, ours, WorldParts.Fog | WorldParts.Wind | WorldParts.Time | WorldParts.Water);
        Assertions.Check(Sections(dest, WorldParts.Fog | WorldParts.Wind, ours, game), "copy: fog and wind; time and water name no section");
        dest = game;
        EnvSections.Copy(ref dest, ours, WorldParts.All);
        Assertions.Check(Sections(dest, WorldParts.Sections, ours, game) && dest.Rain == game.Rain, "copy: every section, ClientStructs' Rain in none");
    }

    static void CopyDestination()
    {
        var (game, baseline, _) = Fixture();
        var plan = WorldPlan.None with { Sections = WorldParts.Fog | WorldParts.Stars, Values = Layout(50) };
        baseline.Touch(WorldParts.Fog | WorldParts.Stars);
        Assertions.Check(EnvSections.Ours(EnvState, EnvState) && !EnvSections.Ours(OtherState, EnvState) && !EnvSections.Ours(0, 0) && !EnvSections.Ours(EnvState, 0),
            "destination: only the environment manager's state, never with no manager");

        // The game copies fresh values (20) into the other caller's destination: nothing of ours happens there.
        var copied = Layout(20);
        Assertions.Check(EnvSections.After(OtherState, EnvState, plan, ref copied, baseline) == WorldParts.None && Sections(copied, WorldParts.None, plan.Values, Layout(20)),
            "destination: a copy elsewhere is left as the game made it");
        Assertions.Check(Sections(baseline.Sections, WorldParts.Fog | WorldParts.Stars, Layout(1), default), "destination: and its values aren't kept");
        copied = Layout(20);
        Assertions.Check(EnvSections.After(EnvState, 0, plan, ref copied, baseline) == WorldParts.None && Sections(copied, WorldParts.None, plan.Values, Layout(20)),
            "destination: nothing without an environment manager");

        // Into ours: the game's fresh fog and stars are kept, then the plan's are written; the rest keep the game's copy.
        copied = Layout(20);
        Assertions.Check(EnvSections.After(EnvState, EnvState, plan, ref copied, baseline) == (WorldParts.Fog | WorldParts.Stars),
            "destination: ours, the plan's two sections written");
        Assertions.Check(Sections(copied, WorldParts.Fog | WorldParts.Stars, plan.Values, Layout(20)), "destination: fog and stars the plan's, the rest the game's");
        Assertions.Check(Sections(baseline.Sections, WorldParts.Fog | WorldParts.Stars, Layout(20), default), "destination: the game's fresh fog and stars kept for the restore");

        copied = Layout(30);
        Assertions.Check(EnvSections.After(EnvState, EnvState, WorldPlan.None with { Probe = true }, ref copied, baseline) == WorldParts.None
            && Sections(copied, WorldParts.None, plan.Values, Layout(30)), "destination: a plan with no section (the probe) changes nothing");
        Assertions.Check(game.Log.Count == 0, "destination: the detour never writes through the game");
    }

    static void PlanNeeds()
    {
        var none = WorldPlan.None;
        Assertions.Check(!none.NeedsCopy && !none.NeedsUpdate && !none.NeedsWater, "plan: none needs no hook");
        Assertions.Check((none with { Sections = WorldParts.Wind }) is { NeedsCopy: true, NeedsUpdate: false, NeedsWater: false }, "plan: a section needs the copy only");
        Assertions.Check((none with { Sections = WorldParts.Time | WorldParts.Water }) is { NeedsCopy: false }, "plan: time and water aren't sections");
        Assertions.Check((none with { Weather = 3 }) is { NeedsCopy: false, NeedsUpdate: true, NeedsWater: false }, "plan: a held weather needs the update only");
        Assertions.Check((none with { WaterFrozen = true }) is { NeedsCopy: false, NeedsUpdate: false, NeedsWater: true }, "plan: frozen water needs the water hook only");
        Assertions.Check((none with { Probe = true }) is { NeedsCopy: true, NeedsUpdate: true, NeedsWater: true }, "plan: the probe needs all three");
    }

    static void TouchReadsFound()
    {
        var (game, baseline, _) = Fixture();
        Assertions.Check(baseline.Touched == WorldParts.None && baseline.Time == null && baseline.Weather == null && baseline.SectionTerritory == 0,
            "touch: nothing before");
        game.Time = new WorldTime(3600, false);
        Assertions.Check(baseline.Touch(WorldParts.Time | WorldParts.Weather | WorldParts.Fog), "touch: taken");
        Assertions.Check(baseline.Time == new WorldTime(3600, false) && baseline.Weather == new WorldWeather(2, 0.5f) && baseline.SectionTerritory == Gridania
            && Sections(baseline.Sections, WorldParts.Fog, Layout(1), default), "touch: the values read then, and the zone");
        // A feature writes; a second touch keeps the first values.
        game.Time = new WorldTime(7200, true);
        game.State = Layout(9);
        Assertions.Check(baseline.Touch(WorldParts.Time | WorldParts.Fog) && baseline.Time == new WorldTime(3600, false)
            && Sections(baseline.Sections, WorldParts.Fog, Layout(1), default), "touch: a part touched again keeps its first values");
        // A new section reads then, the zone of the first section's touch stays.
        game.Territory = 133;
        Assertions.Check(baseline.Touch(WorldParts.Wind) && Mark(baseline.Sections, WorldParts.Fog) == Mark(Layout(1), WorldParts.Fog)
            && Mark(baseline.Sections, WorldParts.Wind) == Mark(Layout(9), WorldParts.Wind) && baseline.SectionTerritory == Gridania,
            "touch: a later section is read at its own touch");
        Assertions.Check(baseline.Touch((WorldParts)(1 << 20)) && baseline.Touched == (WorldParts.Time | WorldParts.Weather | WorldParts.Fog | WorldParts.Wind),
            "touch: an unknown bit is ignored");
        Assertions.Check(game.Log.Count == 0, "touch: nothing written");
    }

    static void TouchAllOrNothing()
    {
        var (game, baseline, _) = Fixture();
        game.State = null;
        Assertions.Check(!baseline.Touch(WorldParts.Time | WorldParts.Sky) && baseline.Touched == WorldParts.None && baseline.Time == null,
            "touch: an unreadable section refuses the whole touch, the time too");
        game.Time = null;
        Assertions.Check(!baseline.Touch(WorldParts.Time) && baseline.Touched == WorldParts.None, "touch: refused without a clock");
        game.Weather = null;
        Assertions.Check(!baseline.Touch(WorldParts.Weather) && baseline.Touched == WorldParts.None, "touch: refused without a weather");
        Assertions.Check(baseline.Touch(WorldParts.Water) && baseline.Touched == WorldParts.Water, "touch: the water reads nothing");
    }

    static void UntouchedWritesNothing()
    {
        var (game, baseline, _) = Fixture();
        var result = baseline.Restore(WorldExit.GPoseEnded, "GPose ended");
        Assertions.Check(result == default && game.Log.SequenceEqual(["let go"]), "untouched: GPose ends with the hooks let go and nothing written");
        game.Log.Clear();
        Assertions.Check(baseline.Restore(WorldExit.Unload, "the plugin unloads") == default && game.Log.SequenceEqual(["let go"]), "untouched: unload too");
    }

    static void RestoreOrder()
    {
        var (game, baseline, _) = Fixture();
        game.Time = new WorldTime(900, false);
        baseline.Touch(WorldParts.Time | WorldParts.Weather | WorldParts.Fog | WorldParts.Water);
        // A feature changes the time and the fog; the user's weather and the rest are the game's.
        game.Time = new WorldTime(43200, true);
        game.State = Layout(40);
        // Still in GPose, as the Bridge's restore_check runs the exit path.
        var result = baseline.Restore(WorldExit.GPoseEnded, "restore_check");
        Assertions.Check(game.Log.SequenceEqual(["let go", "time 900 False", "weather 3", $"sections {WorldParts.Fog}"]),
            "order: the hooks let go, then the time, then the zone's weather, then the sections, one write each");
        Assertions.Check(game.Time == new WorldTime(900, false), "order: the override and its flag back as found");
        Assertions.Check(Sections(game.State!.Value, WorldParts.Fog, Layout(1), Layout(40)), "order: the fog back, the untouched sections as they are");
        Assertions.Check(result == new WorldRestore(WorldParts.Time | WorldParts.Weather | WorldParts.Fog, WorldParts.Water, WorldParts.None),
            "order: written, let go and dropped named");
        Assertions.Check(baseline.Touched == WorldParts.None && baseline.Time == null && baseline.Weather == null && baseline.SectionTerritory == 0,
            "order: the baseline is empty after");
    }

    static void FreshGoesBack()
    {
        var (game, baseline, _) = Fixture();
        baseline.Touch(WorldParts.Clouds | WorldParts.Dust);
        var plan = WorldPlan.None with { Sections = WorldParts.Clouds | WorldParts.Dust | WorldParts.Lighting, Values = Layout(50) };
        // The game's copy runs with newer values (the time of day moved): those are what goes back.
        var copied = Layout(25);
        EnvSections.After(EnvState, EnvState, plan, ref copied, baseline);
        Assertions.Check(Sections(baseline.Sections, WorldParts.Clouds | WorldParts.Dust, Layout(25), default),
            "fresh: the touched sections keep the game's newest copy, the untouched lighting isn't kept");
        baseline.Fresh(Layout(26), WorldParts.All);
        Assertions.Check(Sections(baseline.Sections, WorldParts.Clouds | WorldParts.Dust, Layout(26), default), "fresh: only touched sections, whatever the mask");
        game.State = copied;
        baseline.Restore(WorldExit.Unload, "the plugin unloads");
        Assertions.Check(game.Log.SequenceEqual(["let go", $"sections {WorldParts.Clouds | WorldParts.Dust}"]), "fresh: unload writes the two touched sections");
        Assertions.Check(Sections(game.State!.Value, WorldParts.Clouds | WorldParts.Dust, Layout(26), copied), "fresh: back as the game last copied them");
    }

    static void PlaceGoneDropsSections()
    {
        foreach (var exit in new[] { WorldExit.ZoneChanged, WorldExit.Logout })
        {
            var (game, baseline, _) = Fixture();
            game.Time = new WorldTime(60, false);
            baseline.Touch(WorldParts.Time | WorldParts.Sky);
            game.Time = new WorldTime(0, true);
            game.GPosing = false;
            var result = baseline.Restore(exit, exit.ToString());
            Assertions.Check(game.Log.SequenceEqual(["let go"]) && result.Dropped == (WorldParts.Sky | WorldParts.Time) && result.Written == WorldParts.None,
                $"place gone: on {exit}, out of GPose, the time and the sections are left to the game and the zone");
        }
        var (other, otherBaseline, warnings) = Fixture();
        otherBaseline.Touch(WorldParts.Rain);
        other.Territory = 133;
        Assertions.Check(otherBaseline.Restore(WorldExit.GPoseEnded, "GPose ended").Dropped == WorldParts.Rain && other.Log.SequenceEqual(["let go"]),
            "place gone: GPose ending in another zone writes no section");
        Assertions.Check(warnings.Count == 1 && warnings[0].Contains("zone changed"), "place gone: with a warning");
    }

    static void NotTwice()
    {
        var (game, baseline, _) = Fixture();
        baseline.Touch(WorldParts.Time | WorldParts.Wind);
        baseline.Restore(WorldExit.GPoseEnded, "GPose ended");
        game.Log.Clear();
        game.Time = new WorldTime(5, true);
        Assertions.Check(baseline.Restore(WorldExit.Unload, "the plugin unloads") == default && game.Log.SequenceEqual(["let go"]) && game.Time == new WorldTime(5, true),
            "twice: the second restore writes nothing, what came after is left");
        baseline.Fresh(Layout(70), WorldParts.Wind);
        Assertions.Check(Mark(baseline.Sections, WorldParts.Wind) == default, "twice: a copy after the restore keeps nothing");
    }

    static void WriteThrows()
    {
        var (game, baseline, warnings) = Fixture();
        baseline.Touch(WorldParts.Time | WorldParts.Lighting);
        game.ThrowTime = true;
        var result = baseline.Restore(WorldExit.Unload, "the plugin unloads in GPose");
        Assertions.Check(warnings.Any(warning => warning.Contains("no framework")) && result.Dropped == WorldParts.Time, "throws: reported, not thrown");
        Assertions.Check(result.Written == WorldParts.Lighting && game.Log.Last() == $"sections {WorldParts.Lighting}", "throws: the sections still go back");
        Assertions.Check(baseline.Touched == WorldParts.None, "throws: the baseline is empty");
    }

    /// <summary>
    /// In GPose the game sets its own override with the flag and clears the flag when GPose ends (measured 2026-12-04): the pair found in GPose
    /// goes back only while still in GPose; after GPose has ended the time is the game's.
    /// </summary>
    static void TimeLeftToGameAfterGPose()
    {
        const long gposeClock = 36_953_440_950;
        foreach (var exit in Enum.GetValues<WorldExit>())
        {
            var (game, baseline, _) = Fixture();
            game.Time = new WorldTime(gposeClock, true);
            baseline.Touch(WorldParts.Time | WorldParts.Fog);
            game.Time = new WorldTime(1000, true);
            // GPose ends: the game clears its flag before the session's restore runs.
            game.GPosing = false;
            game.Time = new WorldTime(gposeClock, false);
            var result = baseline.Restore(exit, exit.ToString());
            Assertions.Check(!game.Log.Any(line => line.StartsWith("time ", StringComparison.Ordinal)) && game.Time == new WorldTime(gposeClock, false),
                $"after GPose ({exit}): the found pair isn't written back, the flag stays the game's (clear)");
            Assertions.Check((result.Dropped & WorldParts.Time) != 0 && (result.Written & WorldParts.Time) == 0 && baseline.Time == null,
                $"after GPose ({exit}): the time named as left, the baseline empty");
        }
        // A zone change or logout whose event comes before GPoseService has seen GPose end: still left to the game.
        foreach (var exit in new[] { WorldExit.ZoneChanged, WorldExit.Logout })
        {
            var (early, earlyBaseline, _) = Fixture();
            early.Time = new WorldTime(gposeClock, true);
            earlyBaseline.Touch(WorldParts.Time);
            early.Time = new WorldTime(gposeClock, false);
            var result = earlyBaseline.Restore(exit, exit.ToString());
            Assertions.Check(early.GPosing && early.Log.SequenceEqual(["let go"]) && early.Time == new WorldTime(gposeClock, false) && result.Dropped == WorldParts.Time,
                $"after GPose ({exit} before GPose's end is seen): the found pair isn't written back");
        }
        var (inGPose, inBaseline, _) = Fixture();
        inGPose.Time = new WorldTime(gposeClock, true);
        inBaseline.Touch(WorldParts.Time);
        inGPose.Time = new WorldTime(1000, true);
        Assertions.Check(inBaseline.Restore(WorldExit.Unload, "the plugin unloads in GPose").Written == WorldParts.Time && inGPose.Time == new WorldTime(gposeClock, true),
            "in GPose: an unload gives back the game's GPose override with its flag");
        var (released, releasedBaseline, _) = Fixture();
        released.Time = new WorldTime(gposeClock, true);
        releasedBaseline.Touch(WorldParts.Time);
        released.Time = new WorldTime(1000, true);
        Assertions.Check(releasedBaseline.Release(WorldParts.Time, "released") == new WorldRestore(WorldParts.Time, WorldParts.None, WorldParts.None)
            && released.Time == new WorldTime(gposeClock, true), "in GPose: a release gives it back too");
    }
}
