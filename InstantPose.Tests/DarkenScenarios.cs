using System.Numerics;
using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// Darken surroundings (lighting-setups-map L4) on the real section switches and baseline over a fake game: the base taken as the section holds
/// it when the slider leaves 0, every value scaled from it; back at 0 a section the slider switched on released, one the user had on given the
/// base back and left on; a World editor edit or switch winning (the slider shows 0, the next move takes a new base); GPose's end, a zone
/// change and Release all world resetting it; and the slider's limits and refusals. Indoors, the house's brightness on the real housing edits:
/// its target taken as a second base and scaled from it; back at 0 housing the slider touched first released, else the base written back; the
/// World editor's Brightness, Restore house, leaving the house and GPose's end resetting it, the target's easing not; a refused brightness
/// keeping the Lighting half. Outdoors no housing call.
/// </summary>
internal static class DarkenScenarios
{
    public static void Run()
    {
        Scenarios.Run(BaseTakenAndReleased);
        Scenarios.Run(UserSectionGetsBaseBack);
        Scenarios.Run(WorldEditorWins);
        Scenarios.Run(ResetOnRestore);
        Scenarios.Run(LimitsAndRefusals);
        Scenarios.Run(FogAndClouds);
        Scenarios.Run(OutdoorsNoHousing);
        Scenarios.Run(IndoorBaseTakenAndReleased);
        Scenarios.Run(IndoorUserHousingGetsBaseBack);
        Scenarios.Run(IndoorEditElsewhereWins);
        Scenarios.Run(IndoorRefusedKeepsLighting);
    }

    private const uint Gridania = 132;
    private const nint Interior = 0x5000_0000;

    private static readonly Vector3 Sun = new(1.2f, 1.1f, 0.9f), Moon = new(0.3f, 0.35f, 0.5f), Ambient = new(0.6f, 0.62f, 0.7f);
    private static readonly Vector3 Fog = new(0.5f, 0.55f, 0.6f), Cloud = new(0.9f, 0.9f, 1), Shade = new(0.4f, 0.4f, 0.5f);
    private const float FogAlpha = 0.9f;

    /// <summary>The six colours as found, in the slider's order, with another sun or fog.</summary>
    private static Vector3[] All(Vector3? sun = null, Vector3? fog = null) => [sun ?? Sun, Moon, Ambient, fog ?? Fog, Cloud, Shade];

    private static Vector3 Rgb(Vector4 colour) => new(colour.X, colour.Y, colour.Z);

    private static readonly WorldHousing Inside = new(Interior, InvertedBrightness: 2, BrightnessCurrent: 0.6f, BrightnessTarget: 0.6f, BrightnessTransitionSpeed: 0,
        IsBrightnessTransitioning: false, SSAOEnable: false, SavedInvertedBrightness: 2, SavedSSAOEnable: false);

    /// <summary>The game's environment state, read and written whole, and a house (none by default) whose brightness target the writes change; every write in order.</summary>
    private sealed class FakeGame(List<string> log) : IWorldGame
    {
        public EnvLayout State = Found();
        public WorldHousing? House;
        public uint Territory { get; set; } = Gridania;
        public WorldTime? ReadTime() => new WorldTime(0, false);
        public void WriteTime(WorldTime time) => log.Add("time");
        public long? ReadShownTime() => 0;
        public WorldWeather? ReadWeather() => new WorldWeather(2, 0.5f);
        public byte? ReadCurrentWeather() => 2;
        public void WriteActiveWeather(byte id) => log.Add($"weather {id}");
        public byte[] ReadZoneWeathers() => [2, 3];
        public WorldHousing? ReadHousing() => House;

        public void WriteBrightness(float target)
        {
            log.Add("brightness");
            var house = House ?? throw new InvalidOperationException("not in a housing interior");
            House = house with { BrightnessTarget = target, BrightnessTransitionSpeed = WorldWaterHousing.Speed(house.BrightnessCurrent, target), IsBrightnessTransitioning = true };
        }

        public void WriteSsao(bool on)
        {
            log.Add("ssao");
            House = (House ?? throw new InvalidOperationException("not in a housing interior")) with { SSAOEnable = on };
        }

        public WorldFestival[]? ReadFestivals() => null;
        public uint? ReadFestivalStatus() => null;
        public void SetFestivals(WorldFestival[] slots) => log.Add("festivals");
        public void QueueFestivals(WorldFestival[] slots) => log.Add("festivals queued");
        public WorldWeatherPick? ReadWeatherPick() => null;
        public void WriteWeatherPick(WorldWeatherPick pick) => log.Add("pick");
        public EnvLayout? ReadSections() => State;

        public void WriteSections(in EnvLayout values, WorldParts sections)
        {
            log.Add($"sections {sections}");
            EnvSections.Copy(ref State, values, sections);
        }
    }

    /// <summary>The game, the plan, the baseline, the locks, the section switches, the housing edits and the slider on them.</summary>
    private sealed class Fixture
    {
        public readonly List<string> Log = [];
        public readonly FakeGame Game;
        public readonly WorldBaseline Baseline;
        public readonly WorldLocks Locks;
        public readonly WorldSectionEdits Edits;
        public readonly WorldWaterHousing Housing;
        public readonly DarkenSurroundings Darken;
        public WorldPlan Plan = WorldPlan.None;
        public bool GPosing = true;

        public Fixture(WorldHousing? house = null)
        {
            Game = new FakeGame(Log) { House = house };
            Baseline = new WorldBaseline(Game, () => Apply(WorldPlan.None), () => GPosing, _ => { });
            Locks = new WorldLocks(Game, Baseline, () => Plan, Apply, () => GPosing, _ => true);
            Edits = new WorldSectionEdits(Baseline, () => Plan, Apply, () => GPosing);
            Housing = new WorldWaterHousing(Game, Baseline, () => Plan, Apply, () => GPosing, () => null, () => null);
            Darken = new DarkenSurroundings(Edits, Housing);
        }

        private void Apply(WorldPlan next) => Plan = next;

        /// <summary>The sun, moon and ambient colours the plan holds.</summary>
        public Vector3[] Held => [Plan.Values.Lighting.SunLightColor, Plan.Values.Lighting.MoonLightColor, Plan.Values.Lighting.Ambient];

        /// <summary>The house's brightness target in the game.</summary>
        public float Target => Game.House!.Value.BrightnessTarget;
    }

    private static EnvLayout Found()
    {
        var state = new EnvLayout();
        state.Lighting.SunLightColor = Sun;
        state.Lighting.MoonLightColor = Moon;
        state.Lighting.Ambient = Ambient;
        state.Lighting.Temperature = 0.4f;
        state.Fog.Color = new Vector4(Fog, FogAlpha);
        state.Fog.Distance = 50;
        state.Clouds.CloudColor = Cloud;
        state.Clouds.Color2 = Shade;
        return state;
    }

    private static bool Same(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < 1e-5f;

    private static bool Same(float? a, float b) => a is { } value && Math.Abs(value - b) < 1e-5f;

    private static bool Scaled(Vector3[] held, Vector3[] from, float scale) => held.Length == from.Length && held.Zip(from).All(pair => Same(pair.First, pair.Second * scale));

    static void BaseTakenAndReleased()
    {
        var f = new Fixture();
        Assertions.Check(f.Darken.Percent == 0 && f.Darken.Base == null && !f.Edits.IsOn(WorldParts.Lighting), "darken: starts at 0, the Lighting section off");
        Assertions.Check(f.Darken.Set(40) == null && f.Edits.IsOn(WorldParts.Lighting) && f.Darken.SwitchedOn && f.Darken.Percent == 40,
            "darken: leaving 0 switches the Lighting section on for it");
        Assertions.Check(f.Darken.Base is { } found && found.SequenceEqual(All()), "darken: the base is the sun, moon, ambient, fog and cloud colours as found");
        Assertions.Check(Scaled(f.Held, [Sun, Moon, Ambient], 0.6f) && f.Plan.Values.Lighting.Temperature == 0.4f, "darken: 40 % holds them at 0.6 of the base, the rest of the section as found");
        Assertions.Check(f.Log.Count == 0, "darken: nothing written to the game, the section's hold does it");
        f.Darken.Set(80);
        f.Darken.Set(20);
        Assertions.Check(Scaled(f.Held, [Sun, Moon, Ambient], 0.8f) && f.Darken.Base!.SequenceEqual(All()),
            "darken: each move scales from the base, never from the last move");
        Assertions.Check(f.Darken.Set(0) == null && !f.Edits.IsOn(WorldParts.Lighting) && f.Plan.Sections == WorldParts.None && !f.Plan.NeedsCopy &&
                         f.Log.SequenceEqual([$"sections {DarkenSurroundings.Sections}"]) && f.Game.State.Lighting.SunLightColor == Sun,
            $"darken: back at 0 the sections it switched on are released, written back as found ({string.Join(", ", f.Log)})");
        Assertions.Check(f.Darken.Percent == 0 && f.Darken.Base == null && !f.Darken.SwitchedOn, "darken: back at 0 it holds nothing");
        Assertions.Check(f.Darken.Set(0) == null && f.Log.Count == 1, "darken: 0 again does nothing");
    }

    static void UserSectionGetsBaseBack()
    {
        var f = new Fixture();
        f.Edits.SwitchOn(WorldParts.Lighting);
        f.Edits.Set(WorldParts.Lighting, "sunLightColor", [2, 1.5f, 1]);
        f.Edits.Set(WorldParts.Lighting, "temperature", [-1]);
        var mine = new Vector3(2, 1.5f, 1);
        Assertions.Check(f.Darken.Set(50) == null && !f.Darken.SwitchedOn && f.Darken.Base!.SequenceEqual(All(mine)),
            "darken: with the section on by the user, the base is the user's values");
        Assertions.Check(Scaled(f.Held, [mine, Moon, Ambient], 0.5f) && f.Plan.Values.Lighting.Temperature == -1, "darken: those scaled, the user's other edit kept");
        Assertions.Check(f.Darken.Set(0) == null && f.Edits.IsOn(WorldParts.Lighting) && f.Held.SequenceEqual([mine, Moon, Ambient]) && f.Plan.Values.Lighting.Temperature == -1,
            "darken: back at 0 the base is written back and the section stays on");
        Assertions.Check(f.Log.SequenceEqual([$"sections {WorldParts.Fog | WorldParts.Clouds}"]) && f.Darken.Base == null,
            "darken: only the sections the slider switched on are released, nothing held");
    }

    static void WorldEditorWins()
    {
        var f = new Fixture();
        f.Darken.Set(60);
        f.Edits.Set(WorldParts.Lighting, "ambient", [0.1f, 0.2f, 0.3f]);
        Assertions.Check(f.Darken.Percent == 0 && f.Darken.Base == null, "darken: a World editor edit of a colour wins; the slider drops its base and shows 0");
        Assertions.Check(f.Edits.IsOn(WorldParts.Lighting) && Same(f.Held[2], new Vector3(0.1f, 0.2f, 0.3f)) && Same(f.Held[0], Sun * 0.4f),
            "darken: the section stays on with the edit, the slider leaves it");
        Assertions.Check(f.Darken.Set(0) == null && f.Edits.IsOn(WorldParts.Lighting) && Same(f.Held[0], Sun * 0.4f), "darken: 0 then touches nothing");
        Assertions.Check(f.Darken.Set(50) == null && !f.Darken.SwitchedOn && Same(f.Darken.Base![2], new Vector3(0.1f, 0.2f, 0.3f)) && Same(f.Held[2], new Vector3(0.05f, 0.1f, 0.15f)),
            "darken: the next move takes a new base from the section as it is");

        var g = new Fixture();
        g.Darken.Set(60);
        g.Edits.Set(WorldParts.Lighting, "temperature", [2]);
        Assertions.Check(g.Darken.Percent == 60, "darken: an edit of another Lighting field leaves the slider");
        g.Edits.Release(WorldParts.Lighting, "World editor");
        Assertions.Check(g.Darken.Percent == 0 && g.Darken.Base == null && !g.Darken.SwitchedOn, "darken: the World editor switching the section off resets the slider");
        g.Log.Clear();
        Assertions.Check(g.Darken.Set(0) == null && g.Log.Count == 0 && !g.Edits.IsOn(WorldParts.Lighting), "darken: 0 then releases nothing again");
    }

    static void ResetOnRestore()
    {
        foreach (var exit in new[] { WorldExit.GPoseEnded, WorldExit.ZoneChanged, WorldExit.Unload })
        {
            var f = new Fixture();
            f.Darken.Set(70);
            f.GPosing = false;
            f.Baseline.Restore(exit, exit.ToString());
            Assertions.Check(f.Darken.Percent == 0 && f.Darken.Base == null && !f.Edits.IsOn(WorldParts.Lighting), $"reset: on {exit} the slider shows 0, the section off");
            f.Log.Clear();
            f.GPosing = true;
            Assertions.Check(f.Darken.Set(0) == null && f.Log.Count == 0, $"reset: after {exit}, 0 writes and releases nothing");
            Assertions.Check(f.Darken.Set(30) == null && f.Darken.SwitchedOn && f.Darken.Base!.SequenceEqual(All()), $"reset: after {exit}, the next move starts again");
        }

        var g = new Fixture();
        g.Darken.Set(70);
        g.Locks.ReleaseAll("test");
        Assertions.Check(g.Darken.Percent == 0 && g.Darken.Base == null && !g.Edits.IsOn(WorldParts.Lighting), "reset: Release all world resets the slider");

        // Switched off and on again between two looks: the colours are the found ones again, not the slider's.
        var h = new Fixture();
        h.Darken.Set(70);
        h.Edits.Release(WorldParts.Lighting, "test");
        h.Edits.SwitchOn(WorldParts.Lighting);
        Assertions.Check(h.Darken.Percent == 0 && h.Darken.Base == null, "reset: a section switched off and on again between two looks is seen");
        Assertions.Check(h.Darken.Set(0) == null && h.Edits.IsOn(WorldParts.Lighting), "reset: and 0 then leaves the user's section on");
    }

    static void LimitsAndRefusals()
    {
        var f = new Fixture();
        Assertions.Check(f.Darken.Set(150) == null && f.Darken.Percent == DarkenSurroundings.Max && f.Held.All(colour => colour == Vector3.Zero),
            "limits: past 100 is held to 100, every colour black");
        Assertions.Check(f.Darken.Set(float.NaN) == null && f.Darken.Percent == 0 && !f.Edits.IsOn(WorldParts.Lighting), "limits: a value that isn't a number is 0");
        Assertions.Check(f.Darken.Set(-5) == null && f.Darken.Percent == 0 && !f.Edits.IsOn(WorldParts.Lighting), "limits: below 0 is 0");

        var g = new Fixture { GPosing = false };
        Assertions.Check(g.Darken.Set(50) == WorldSectionEdits.NotGPosing && g.Darken.Percent == 0 && g.Darken.Base == null && g.Plan == WorldPlan.None,
            "refused: outside GPose nothing is switched on or held");
    }

    static void FogAndClouds()
    {
        var f = new Fixture();
        f.Darken.Set(40);
        Assertions.Check(f.Edits.IsOn(DarkenSurroundings.Sections) && f.Darken.Switched == DarkenSurroundings.Sections,
            "fog and clouds: leaving 0 switches Lighting, Fog and Clouds on");
        Assertions.Check(Same(Rgb(f.Plan.Values.Fog.Color), Fog * 0.6f) && f.Plan.Values.Fog.Color.W == FogAlpha && f.Plan.Values.Fog.Distance == 50,
            "fog and clouds: the fog colour scaled, its alpha and the rest of the section as found");
        Assertions.Check(Same(f.Plan.Values.Clouds.CloudColor, Cloud * 0.6f) && Same(f.Plan.Values.Clouds.Color2, Shade * 0.6f), "fog and clouds: both cloud colours scaled");

        // The user's Fog section: its colour is the base and it stays on at 0; Lighting and Clouds are the slider's.
        var g = new Fixture();
        g.Edits.SwitchOn(WorldParts.Fog);
        g.Edits.Set(WorldParts.Fog, "color", [0.2f, 0.4f, 0.6f, 0.5f]);
        var mine = new Vector3(0.2f, 0.4f, 0.6f);
        Assertions.Check(g.Darken.Set(50) == null && g.Darken.Switched == (WorldParts.Lighting | WorldParts.Clouds) && g.Darken.Base!.SequenceEqual(All(fog: mine)),
            "fog and clouds: the user's fog colour is the base, only the other two sections switched on");
        g.Edits.Set(WorldParts.Fog, "color", [0.1f, 0.2f, 0.3f, 0.8f]);
        Assertions.Check(g.Darken.Percent == 50, "fog and clouds: an edit of the fog's alpha alone leaves the slider");
        g.Darken.Set(80);
        Assertions.Check(Same(Rgb(g.Plan.Values.Fog.Color), mine * 0.2f) && g.Plan.Values.Fog.Color.W == 0.8f, "fog and clouds: the next move keeps the new alpha");
        Assertions.Check(g.Darken.Set(0) == null && g.Edits.On == WorldParts.Fog && Same(Rgb(g.Plan.Values.Fog.Color), mine) && g.Plan.Values.Fog.Color.W == 0.8f
                         && g.Log.SequenceEqual([$"sections {WorldParts.Lighting | WorldParts.Clouds}"]),
            $"fog and clouds: back at 0 the user's fog gets its base back and stays on, the other two are released ({string.Join(", ", g.Log)})");

        var h = new Fixture();
        h.Darken.Set(60);
        h.Edits.Set(WorldParts.Clouds, "cloudColor", [1, 1, 1]);
        Assertions.Check(h.Darken.Percent == 0 && h.Darken.Base == null && h.Edits.IsOn(DarkenSurroundings.Sections) && Same(h.Held[0], Sun * 0.4f),
            "fog and clouds: a World editor edit of a cloud colour wins; the sections stay as they are");

        var i = new Fixture();
        i.Darken.Set(60);
        i.Edits.Release(WorldParts.Fog, "World editor");
        Assertions.Check(i.Darken.Percent == 0 && i.Darken.Base == null && i.Edits.On == (WorldParts.Lighting | WorldParts.Clouds) && Same(i.Held[0], Sun * 0.4f),
            "fog and clouds: the World editor switching the fog off resets the slider; the other two stay as they are");
    }

    static void OutdoorsNoHousing()
    {
        var f = new Fixture();
        Assertions.Check(f.Darken.Set(40) == null && f.Darken.BrightnessBase == null && f.Darken.BrightnessWritten == null && f.Darken.Percent == 40,
            "outdoors: no brightness base, the Lighting half as today");
        f.Darken.Set(70);
        f.Darken.Set(0);
        Assertions.Check(!f.Log.Contains("brightness") && (f.Baseline.Touched & WorldParts.Housing) == 0, "outdoors: no housing call, housing untouched");
    }

    static void IndoorBaseTakenAndReleased()
    {
        var f = new Fixture(Inside);
        Assertions.Check(f.Darken.Set(40) == null && f.Darken.Percent == 40 && f.Darken.SwitchedOn && Scaled(f.Held, [Sun, Moon, Ambient], 0.6f),
            "indoor: the Lighting half as outdoors");
        Assertions.Check(f.Darken.BrightnessBase == 0.6f && Same(f.Target, 0.36f) && f.Darken.BrightnessWritten == f.Target && f.Housing.HousingTouched == WorldParts.Brightness,
            "indoor: leaving 0 takes the brightness target as a base and sets base x (1 - d)");
        f.Darken.Set(80);
        f.Darken.Set(20);
        Assertions.Check(Same(f.Target, 0.48f) && f.Darken.BrightnessBase == 0.6f && f.Darken.Percent == 20, "indoor: each move scales the brightness from the base, not the last value");
        f.Game.House = f.Game.House!.Value with { BrightnessCurrent = 0.55f };
        Assertions.Check(f.Darken.Percent == 20 && f.Darken.BrightnessBase == 0.6f, "indoor: the game easing toward the target doesn't reset the slider");
        Assertions.Check(f.Darken.Set(0) == null && f.Housing.HousingTouched == WorldParts.None && f.Baseline.Housing == null && f.Target == 0.6f
                         && !f.Edits.IsOn(WorldParts.Lighting), "indoor: back at 0 housing the slider touched first is released, the brightness as found");
        Assertions.Check(f.Darken.Percent == 0 && f.Darken.BrightnessBase == null && f.Darken.BrightnessWritten == null, "indoor: back at 0 it holds nothing");
    }

    static void IndoorUserHousingGetsBaseBack()
    {
        var f = new Fixture(Inside);
        f.Housing.SetBrightness(0.8f);
        Assertions.Check(f.Darken.Set(50) == null && f.Darken.BrightnessBase == 0.8f && Same(f.Target, 0.4f), "indoor: the user's brightness is the base");
        Assertions.Check(f.Darken.Set(0) == null && f.Target == 0.8f && f.Housing.HousingTouched == WorldParts.Brightness && f.Baseline.Housing!.Value.BrightnessTarget == 0.6f,
            "indoor: back at 0 the brightness base is written back, housing left touched with what was found");

        // Only the SSAO touched by the user: the brightness base goes back, nothing is released.
        var g = new Fixture(Inside);
        g.Housing.SetSsao(true);
        g.Darken.Set(50);
        Assertions.Check(g.Darken.Set(0) == null && g.Target == 0.6f && g.Housing.HousingTouched == WorldParts.Housing && g.Game.House!.Value.SSAOEnable,
            "indoor: with the SSAO touched first, back at 0 writes the base back and leaves the SSAO as the user set it");
    }

    static void IndoorEditElsewhereWins()
    {
        var f = new Fixture(Inside);
        f.Darken.Set(60);
        f.Housing.SetBrightness(0.9f);
        Assertions.Check(f.Darken.Percent == 0 && f.Darken.Base == null && f.Darken.BrightnessBase == null, "indoor: a World editor brightness change resets the slider");
        Assertions.Check(f.Target == 0.9f && f.Edits.IsOn(WorldParts.Lighting) && Same(f.Held[0], Sun * 0.4f), "indoor: the edit stays, the darkened lighting too");
        var writes = f.Log.Count;
        Assertions.Check(f.Darken.Set(0) == null && f.Log.Count == writes && f.Target == 0.9f && f.Edits.IsOn(WorldParts.Lighting), "indoor: 0 then touches nothing");

        var g = new Fixture(Inside);
        g.Darken.Set(60);
        g.Housing.ReleaseHousing("Restore house");
        Assertions.Check(g.Darken.Percent == 0 && g.Darken.BrightnessBase == null && g.Target == 0.6f, "indoor: Restore house resets the slider");

        // A base of 0 writes 0, so a release puts back the same target: the brightness no longer touched is what shows it.
        var h = new Fixture(Inside with { BrightnessCurrent = 0, BrightnessTarget = 0 });
        h.Darken.Set(60);
        Assertions.Check(h.Darken.BrightnessBase == 0 && h.Target == 0, "indoor: a base of 0 held at 0");
        h.Housing.ReleaseHousing("Restore house");
        Assertions.Check(h.Darken.Percent == 0 && h.Darken.BrightnessBase == null, "indoor: a release with the target unchanged still resets the slider");

        var i = new Fixture(Inside);
        i.Darken.Set(60);
        i.GPosing = false;
        i.Baseline.Restore(WorldExit.GPoseEnded, "GPose ended");
        Assertions.Check(i.Darken.Percent == 0 && i.Darken.BrightnessBase == null && i.Target == 0.6f && i.Housing.HousingTouched == WorldParts.None,
            "indoor: GPose end resets the slider, the brightness as found");
        i.Log.Clear();
        i.GPosing = true;
        Assertions.Check(i.Darken.Set(0) == null && i.Log.Count == 0, "indoor: after GPose end, 0 writes and releases nothing");

        var j = new Fixture(Inside);
        j.Darken.Set(60);
        j.Game.House = null;
        Assertions.Check(j.Darken.Percent == 0 && j.Darken.BrightnessBase == null, "indoor: leaving the house resets the slider");
        Assertions.Check(j.Darken.Set(30) == null && j.Darken.Percent == 30 && j.Darken.BrightnessBase == null, "indoor: outside again, the next move is the Lighting half alone");
    }

    static void IndoorRefusedKeepsLighting()
    {
        // A target past the brightness range: setting it scaled is refused, the Lighting half works on.
        var f = new Fixture(Inside with { BrightnessTarget = 2 });
        Assertions.Check(f.Darken.Set(10) == null && f.Darken.Percent == 10 && Scaled(f.Held, [Sun, Moon, Ambient], 0.9f), "refused brightness: no error, the Lighting half set");
        Assertions.Check(f.Darken.BrightnessBase == null && f.Housing.HousingTouched == WorldParts.None && !f.Log.Contains("brightness"),
            "refused brightness: no indoor half, housing untouched");
        Assertions.Check(f.Darken.Set(0) == null && !f.Edits.IsOn(WorldParts.Lighting) && f.Housing.HousingTouched == WorldParts.None, "refused brightness: 0 releases the Lighting half only");
    }
}
