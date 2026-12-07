using System.Numerics;
using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// Darken surroundings (lighting-setups-map L4) on the real section switches and baseline over a fake game: the base taken as the section holds
/// it when the slider leaves 0, every value scaled from it; back at 0 a section the slider switched on released, one the user had on given the
/// base back and left on; a World editor edit or switch winning (the slider shows 0, the next move takes a new base); GPose's end, a zone
/// change and Release all world resetting it; and the slider's limits and refusals.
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
    }

    private const uint Gridania = 132;

    private static readonly Vector3 Sun = new(1.2f, 1.1f, 0.9f), Moon = new(0.3f, 0.35f, 0.5f), Ambient = new(0.6f, 0.62f, 0.7f);

    /// <summary>The game's environment state, read and written whole; every write in order.</summary>
    private sealed class FakeGame(List<string> log) : IWorldGame
    {
        public EnvLayout State = Found();
        public uint Territory { get; set; } = Gridania;
        public WorldTime? ReadTime() => new WorldTime(0, false);
        public void WriteTime(WorldTime time) => log.Add("time");
        public long? ReadShownTime() => 0;
        public WorldWeather? ReadWeather() => new WorldWeather(2, 0.5f);
        public byte? ReadCurrentWeather() => 2;
        public void WriteActiveWeather(byte id) => log.Add($"weather {id}");
        public byte[] ReadZoneWeathers() => [2, 3];
        public WorldHousing? ReadHousing() => null;
        public void WriteBrightness(float target) => log.Add("brightness");
        public void WriteSsao(bool on) => log.Add("ssao");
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

    /// <summary>The game, the plan, the baseline, the locks, the section switches and the slider on them.</summary>
    private sealed class Fixture
    {
        public readonly List<string> Log = [];
        public readonly FakeGame Game;
        public readonly WorldBaseline Baseline;
        public readonly WorldLocks Locks;
        public readonly WorldSectionEdits Edits;
        public readonly DarkenSurroundings Darken;
        public WorldPlan Plan = WorldPlan.None;
        public bool GPosing = true;

        public Fixture()
        {
            Game = new FakeGame(Log);
            Baseline = new WorldBaseline(Game, () => Apply(WorldPlan.None), () => GPosing, _ => { });
            Locks = new WorldLocks(Game, Baseline, () => Plan, Apply, () => GPosing, _ => true);
            Edits = new WorldSectionEdits(Baseline, () => Plan, Apply, () => GPosing);
            Darken = new DarkenSurroundings(Edits);
        }

        private void Apply(WorldPlan next) => Plan = next;

        /// <summary>The sun, moon and ambient colours the plan holds.</summary>
        public Vector3[] Held => [Plan.Values.Lighting.SunLightColor, Plan.Values.Lighting.MoonLightColor, Plan.Values.Lighting.Ambient];
    }

    private static EnvLayout Found()
    {
        var state = new EnvLayout();
        state.Lighting.SunLightColor = Sun;
        state.Lighting.MoonLightColor = Moon;
        state.Lighting.Ambient = Ambient;
        state.Lighting.Temperature = 0.4f;
        return state;
    }

    private static bool Same(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < 1e-5f;

    private static bool Scaled(Vector3[] held, Vector3[] from, float scale) => held.Length == from.Length && held.Zip(from).All(pair => Same(pair.First, pair.Second * scale));

    static void BaseTakenAndReleased()
    {
        var f = new Fixture();
        Assertions.Check(f.Darken.Percent == 0 && f.Darken.Base == null && !f.Edits.IsOn(WorldParts.Lighting), "darken: starts at 0, the Lighting section off");
        Assertions.Check(f.Darken.Set(40) == null && f.Edits.IsOn(WorldParts.Lighting) && f.Darken.SwitchedOn && f.Darken.Percent == 40,
            "darken: leaving 0 switches the Lighting section on for it");
        Assertions.Check(f.Darken.Base is { } found && found.SequenceEqual([Sun, Moon, Ambient]), "darken: the base is the sun, moon and ambient as found");
        Assertions.Check(Scaled(f.Held, [Sun, Moon, Ambient], 0.6f) && f.Plan.Values.Lighting.Temperature == 0.4f, "darken: 40 % holds them at 0.6 of the base, the rest of the section as found");
        Assertions.Check(f.Log.Count == 0, "darken: nothing written to the game, the section's hold does it");
        f.Darken.Set(80);
        f.Darken.Set(20);
        Assertions.Check(Scaled(f.Held, [Sun, Moon, Ambient], 0.8f) && f.Darken.Base!.SequenceEqual([Sun, Moon, Ambient]),
            "darken: each move scales from the base, never from the last move");
        Assertions.Check(f.Darken.Set(0) == null && !f.Edits.IsOn(WorldParts.Lighting) && f.Plan.Sections == WorldParts.None && !f.Plan.NeedsCopy &&
                         f.Log.SequenceEqual([$"sections {WorldParts.Lighting}"]) && f.Game.State.Lighting.SunLightColor == Sun,
            $"darken: back at 0 the section it switched on is released, written back as found ({string.Join(", ", f.Log)})");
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
        Assertions.Check(f.Darken.Set(50) == null && !f.Darken.SwitchedOn && f.Darken.Base!.SequenceEqual([mine, Moon, Ambient]),
            "darken: with the section on by the user, the base is the user's values");
        Assertions.Check(Scaled(f.Held, [mine, Moon, Ambient], 0.5f) && f.Plan.Values.Lighting.Temperature == -1, "darken: those scaled, the user's other edit kept");
        Assertions.Check(f.Darken.Set(0) == null && f.Edits.IsOn(WorldParts.Lighting) && f.Held.SequenceEqual([mine, Moon, Ambient]) && f.Plan.Values.Lighting.Temperature == -1,
            "darken: back at 0 the base is written back and the section stays on");
        Assertions.Check(f.Log.Count == 0 && f.Darken.Base == null, "darken: nothing written to the game, nothing held");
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
            Assertions.Check(f.Darken.Set(30) == null && f.Darken.SwitchedOn && f.Darken.Base!.SequenceEqual([Sun, Moon, Ambient]), $"reset: after {exit}, the next move starts again");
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
}
