using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The water freeze and the house's brightness and SSAO (P6.4a) on a fake game: the freeze turns the water hook's plan on and the unfreeze
/// off, letting it go with nothing written; every restore lets a frozen water go; the house refused outside an interior, outside GPose, without
/// the SSAO function and for a brightness outside 0 to 1, touching nothing; the values found at each part's first touch (not the saved ones)
/// put back on a release, GPose's end and an unload, only for the parts changed; dropped unwritten on a zone change, on logout and in another
/// interior or zone; and no saved field ever written.
/// </summary>
internal static class WorldWaterHousingScenarios
{
    public static void Run()
    {
        Scenarios.Run(FreezePlansHook);
        Scenarios.Run(FreezeRefusals);
        Scenarios.Run(RestoreLetsWaterGo);
        Scenarios.Run(HouseRefusedOutside);
        Scenarios.Run(HouseRefusals);
        Scenarios.Run(FoundPerPart);
        Scenarios.Run(ReleasePutsFoundBack);
        Scenarios.Run(ExitPutsFoundBack);
        Scenarios.Run(PlaceGoneDrops);
        Scenarios.Run(NoSavedWrite);
        Scenarios.Run(BrightnessSpeed);
    }

    private const uint Mist = 339;
    private const nint House = 0x5000_0000;

    // Found values unlike the saved ones (and unlike Ktisis's reset target 1 - 4 * 0.2 = 0.2), so a restore from the saved values fails.
    private static readonly WorldHousing Inside = new(House, InvertedBrightness: 2, BrightnessCurrent: 0.6f, BrightnessTarget: 0.6f, BrightnessTransitionSpeed: 0,
        IsBrightnessTransitioning: false, SSAOEnable: false, SavedInvertedBrightness: 4, SavedSSAOEnable: true);

    /// <summary>A game with a house (or none) whose runtime brightness and SSAO the writes change; every write in order.</summary>
    private sealed class FakeGame(List<string> log) : IWorldGame
    {
        public WorldHousing? House = Inside;

        public uint Territory { get; set; } = Mist;

        public WorldTime? ReadTime() => new WorldTime(0, false);

        public void WriteTime(WorldTime time) => log.Add($"time {time.Override}");

        public long? ReadShownTime() => 0;

        public WorldWeather? ReadWeather() => new WorldWeather(2, 0.5f);

        public byte? ReadCurrentWeather() => 2;

        public void WriteActiveWeather(byte id) => log.Add($"weather {id}");

        public byte[] ReadZoneWeathers() => [2];

        public WorldWeatherPick? ReadWeatherPick() => null;

        public void WriteWeatherPick(WorldWeatherPick pick) => log.Add("pick");

        public EnvLayout? ReadSections() => default(EnvLayout);

        public void WriteSections(in EnvLayout values, WorldParts sections) => log.Add($"sections {sections}");

        public WorldHousing? ReadHousing() => House;

        public WorldFestival[]? ReadFestivals() => null;

        public uint? ReadFestivalStatus() => null;

        public void SetFestivals(WorldFestival[] slots) => log.Add("festivals");

        public void QueueFestivals(WorldFestival[] slots) => log.Add("festivals queued");

        public void WriteBrightness(float target)
        {
            log.Add(FormattableString.Invariant($"brightness {target}"));
            var house = House ?? throw new InvalidOperationException("not in a housing interior");
            House = house with { BrightnessTarget = target, BrightnessTransitionSpeed = WorldWaterHousing.Speed(house.BrightnessCurrent, target), IsBrightnessTransitioning = true };
        }

        public void WriteSsao(bool on)
        {
            log.Add($"ssao {on}");
            House = (House ?? throw new InvalidOperationException("not in a housing interior")) with { SSAOEnable = on };
        }
    }

    /// <summary>The game, the plan the hooks would follow, the baseline (its let go clears the plan, as WorldHooks.Apply(None) does) and the edits.</summary>
    private sealed class Fixture
    {
        public readonly List<string> Log = [];
        public readonly List<string> Warnings = [];
        public readonly FakeGame Game;
        public readonly WorldBaseline Baseline;
        public readonly WorldWaterHousing Edits;
        public WorldPlan Plan = WorldPlan.None;
        public bool GPosing = true;
        public string? WaterProblem;
        public string? SsaoProblem;

        public Fixture()
        {
            Game = new FakeGame(Log);
            Baseline = new WorldBaseline(Game, () => Apply(WorldPlan.None), () => GPosing, Warnings.Add);
            Edits = new WorldWaterHousing(Game, Baseline, () => Plan, Apply, () => GPosing, () => WaterProblem, () => SsaoProblem);
        }

        private void Apply(WorldPlan next)
        {
            Log.Add($"plan water={next.WaterFrozen}");
            Plan = next;
        }

        /// <summary>The game's writes only, without the plan's.</summary>
        public string[] Writes => [.. Log.Where(line => !line.StartsWith("plan ", StringComparison.Ordinal))];
    }

    static void FreezePlansHook()
    {
        var f = new Fixture();
        f.Plan = f.Plan with { Weather = 2 };
        Assertions.Check(f.Edits.Freeze() == null && f.Edits.WaterFrozen && f.Plan.WaterFrozen && f.Plan.NeedsWater && f.Baseline.Touched == WorldParts.Water,
            "freeze: frozen, the plan needs the water hook, the water touched");
        Assertions.Check(f.Writes.Length == 0 && f.Plan.Weather == 2, "freeze: nothing written, the rest of the plan kept");
        var plans = f.Log.Count;
        Assertions.Check(f.Edits.Freeze() == null && f.Log.Count == plans, "freeze: frozen already, nothing changes");
        var result = f.Edits.Unfreeze("test");
        Assertions.Check(!f.Edits.WaterFrozen && !f.Plan.WaterFrozen && !f.Plan.NeedsWater && f.Baseline.Touched == WorldParts.None,
            "unfreeze: out of the plan, the water hook no longer needed, untouched");
        Assertions.Check(result == new WorldRestore(WorldParts.None, WorldParts.Water, WorldParts.None) && f.Writes.Length == 0 && f.Plan.Weather == 2,
            "unfreeze: let go, nothing written, the rest of the plan kept");
        Assertions.Check(f.Edits.Unfreeze("again") == default, "unfreeze: not frozen, nothing to let go");
    }

    static void FreezeRefusals()
    {
        var f = new Fixture { GPosing = false };
        Assertions.Check(f.Edits.Freeze() == WorldWaterHousing.NotGPosing && f.Plan == WorldPlan.None && f.Baseline.Touched == WorldParts.None, "freeze: refused outside GPose");
        var g = new Fixture { WaterProblem = "The water update hook is unavailable." };
        Assertions.Check(g.Edits.Freeze() == g.WaterProblem && g.Plan == WorldPlan.None && g.Baseline.Touched == WorldParts.None, "freeze: refused without the water hook");
    }

    static void RestoreLetsWaterGo()
    {
        foreach (var exit in Enum.GetValues<WorldExit>())
        {
            var f = new Fixture();
            f.Edits.Freeze();
            var result = f.Baseline.Restore(exit, exit.ToString());
            Assertions.Check(!f.Plan.WaterFrozen && !f.Edits.WaterFrozen && result == new WorldRestore(WorldParts.None, WorldParts.Water, WorldParts.None) && f.Writes.Length == 0,
                $"restore on {exit}: the water let go, its hook's plan off, nothing written");
        }
    }

    static void HouseRefusedOutside()
    {
        var f = new Fixture();
        f.Game.House = null;
        Assertions.Check(f.Edits.HousingProblem() == WorldWaterHousing.NotInside && f.Edits.SetBrightness(0.5f) == WorldWaterHousing.NotInside
            && f.Edits.SetSsao(true) == WorldWaterHousing.NotInside, "outside: the brightness and SSAO refused with the reason");
        Assertions.Check(f.Log.Count == 0 && f.Baseline.Touched == WorldParts.None && f.Baseline.Housing == null, "outside: nothing touched or written");
        Assertions.Check(f.Edits.ReleaseHousing("test") == default && f.Log.Count == 0, "outside: nothing to release");
    }

    static void HouseRefusals()
    {
        var f = new Fixture { GPosing = false };
        Assertions.Check(f.Edits.SetBrightness(0.5f) == WorldWaterHousing.NotGPosing && f.Edits.SetSsao(true) == WorldWaterHousing.NotGPosing && f.Log.Count == 0,
            "refused: outside GPose");
        var g = new Fixture { SsaoProblem = "The game's housing SSAO function wasn't found." };
        Assertions.Check(g.Edits.SetSsao(true) == g.SsaoProblem && g.Log.Count == 0 && g.Baseline.Touched == WorldParts.None, "refused: the SSAO without its function, untouched");
        Assertions.Check(g.Edits.SetBrightness(0.5f) == null, "refused: the brightness still works without the SSAO function");
        var h = new Fixture();
        Assertions.Check(h.Edits.SetBrightness(-0.1f) != null && h.Edits.SetBrightness(1.5f) != null && h.Edits.SetBrightness(float.NaN) != null
            && h.Edits.SetBrightness(float.PositiveInfinity) != null, "refused: a brightness outside 0 to 1 or not finite");
        Assertions.Check(h.Log.Count == 0 && h.Baseline.Touched == WorldParts.None, "refused: nothing touched or written");
        Assertions.Check(h.Edits.SetBrightness(0) == null && h.Edits.SetBrightness(1) == null, "refused: 0 and 1 themselves taken");
    }

    static void FoundPerPart()
    {
        var f = new Fixture();
        Assertions.Check(f.Edits.SetBrightness(0.9f) == null && f.Baseline.Touched == WorldParts.Brightness && f.Edits.HousingTouched == WorldParts.Brightness,
            "found: the brightness touched");
        Assertions.Check(f.Baseline.Housing == new WorldHousingFound(House, Mist, 0.6f, false), "found: the target, interior and zone as found");
        Assertions.Check(f.Writes.SequenceEqual(["brightness 0.9"]) && f.Game.House!.Value.BrightnessTarget == 0.9f, "found: then written");
        f.Edits.SetBrightness(0.3f);
        // The game's SSAO changes by itself before the SSAO is first set: its own value at its touch is what's found.
        f.Game.House = f.Game.House!.Value with { SSAOEnable = true };
        Assertions.Check(f.Edits.SetSsao(false) == null && f.Baseline.Housing == new WorldHousingFound(House, Mist, 0.6f, true)
            && f.Baseline.Touched == WorldParts.Housing, "found: a later part read at its own touch, the first keeps its value");
    }

    static void ReleasePutsFoundBack()
    {
        var f = new Fixture();
        f.Edits.SetBrightness(0.9f);
        f.Edits.SetBrightness(0.3f);
        f.Edits.SetSsao(true);
        f.Edits.Freeze();
        f.Log.Clear();
        var result = f.Edits.ReleaseHousing("test");
        Assertions.Check(f.Writes.SequenceEqual(["brightness 0.6", "ssao False"]) && result == new WorldRestore(WorldParts.Housing, WorldParts.None, WorldParts.None),
            "release: the brightness and SSAO found written back, nothing else");
        Assertions.Check(f.Game.House!.Value.BrightnessTarget == 0.6f && !f.Game.House.Value.SSAOEnable, "release: the house as found, not as saved");
        Assertions.Check(f.Baseline.Touched == WorldParts.Water && f.Baseline.Housing == null && f.Edits.WaterFrozen, "release: the water stays frozen");
        Assertions.Check(f.Edits.ReleaseHousing("again") == default && f.Writes.Length == 2, "release: a second release writes nothing");
    }

    static void ExitPutsFoundBack()
    {
        foreach (var exit in new[] { WorldExit.GPoseEnded, WorldExit.Unload })
        {
            var f = new Fixture();
            f.Edits.SetBrightness(0.1f);
            f.Edits.SetSsao(true);
            f.GPosing = exit == WorldExit.Unload;
            f.Log.Clear();
            var result = f.Baseline.Restore(exit, exit.ToString());
            Assertions.Check(f.Writes.SequenceEqual(["brightness 0.6", "ssao False"]) && result.Written == WorldParts.Housing && result.Dropped == WorldParts.None,
                $"exit on {exit}: the found brightness and SSAO written back");
            Assertions.Check(f.Baseline.Touched == WorldParts.None && f.Baseline.Housing == null, $"exit on {exit}: the baseline empty");
        }
        var g = new Fixture();
        g.Edits.SetSsao(true);
        g.Log.Clear();
        Assertions.Check(g.Baseline.Restore(WorldExit.GPoseEnded, "GPose ended").Written == WorldParts.Ssao && g.Writes.SequenceEqual(["ssao False"]),
            "exit: only the part changed goes back");
    }

    static void PlaceGoneDrops()
    {
        foreach (var exit in new[] { WorldExit.ZoneChanged, WorldExit.Logout })
        {
            // The house still reads (the event before the interior is torn down): the exit alone drops it.
            var f = new Fixture();
            f.Edits.SetBrightness(0.2f);
            f.Edits.SetSsao(true);
            f.Log.Clear();
            var result = f.Baseline.Restore(exit, exit.ToString());
            Assertions.Check(f.Writes.Length == 0 && result.Dropped == WorldParts.Housing && result.Written == WorldParts.None && f.Baseline.Housing == null,
                $"place gone: on {exit} dropped unwritten");
        }
        // GPose's end seen before the zone change: the interior gone, another one, or another zone.
        WorldHousing?[] gone = [null, Inside with { Interior = House + 0x1000 }];
        foreach (var now in gone)
        {
            var g = new Fixture();
            g.Edits.SetSsao(true);
            g.Game.House = now;
            g.Log.Clear();
            Assertions.Check(g.Baseline.Restore(WorldExit.GPoseEnded, "GPose ended").Dropped == WorldParts.Ssao && g.Writes.Length == 0 && g.Warnings.Count == 1,
                $"place gone: GPose's end with {(now == null ? "no interior" : "another interior")} writes nothing, with a warning");
        }
        var z = new Fixture();
        z.Edits.SetBrightness(0.2f);
        z.Game.Territory = 340;
        z.Log.Clear();
        Assertions.Check(z.Edits.ReleaseHousing("test").Dropped == WorldParts.Brightness && z.Writes.Length == 0, "place gone: a release in another zone writes nothing");
    }

    static void NoSavedWrite()
    {
        var f = new Fixture();
        f.Edits.SetBrightness(1);
        f.Edits.SetSsao(true);
        f.Edits.ReleaseHousing("test");
        f.Edits.SetBrightness(0);
        f.Baseline.Restore(WorldExit.GPoseEnded, "GPose ended");
        var house = f.Game.House!.Value;
        Assertions.Check(house.SavedInvertedBrightness == Inside.SavedInvertedBrightness && house.SavedSSAOEnable == Inside.SavedSSAOEnable
            && house.InvertedBrightness == Inside.InvertedBrightness, "saved: the saved fields and the inverted brightness never change");
        Assertions.Check(f.Writes.All(line => line.StartsWith("brightness ", StringComparison.Ordinal) || line.StartsWith("ssao ", StringComparison.Ordinal)),
            "saved: only the runtime brightness and SSAO are written");
        var writers = typeof(IWorldGame).GetMethods().Select(method => method.Name).ToArray();
        Assertions.Check(!writers.Any(name => name.Contains("Saved", StringComparison.OrdinalIgnoreCase) || name.Contains("GroupPose", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Inverted", StringComparison.OrdinalIgnoreCase)), "saved: the game interface has no way to write a saved field or GroupPoseModule");
    }

    static void BrightnessSpeed()
    {
        Assertions.Check(WorldWaterHousing.Speed(0.2f, 0.8f) > 0 && WorldWaterHousing.Speed(0.8f, 0.2f) < 0 && WorldWaterHousing.Speed(0.5f, 0.5f) == 0
            && Math.Abs(WorldWaterHousing.Speed(0.2f, 0.8f) - 0.6f) < 1e-6f, "speed: both plugins' setter, the target less the current brightness (open check 7)");
    }
}
