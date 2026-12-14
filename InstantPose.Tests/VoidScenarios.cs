using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// Void mode (<see cref="WorldVoid"/>) over a fake layout and terrain: on keeps and switches off only the active instances and sinks every
/// plate; the sweep hides instances switched on again or streamed in and sinks new plates; off writes back only instances still there that
/// differ from what was kept and raises the plates still there; a zone change and logout forget it unwritten, an off in another zone too; GPose
/// end and the unload put it back, and so does the tick when GPose ended without that; the sweep forgets instances no longer in the maps; a plate
/// function missing still hides the instances and reports why; while the scans run the plates wait for a sweep; off GPose it is refused.
/// </summary>
internal static class VoidScenarios
{
    public static void Run()
    {
        Scenarios.Run(EnableHidesOnlyActive);
        Scenarios.Run(SweepHidesNewAndStreamedIn);
        Scenarios.Run(RestoreWritesOnlyChangedStillThere);
        Scenarios.Run(ZoneChangeAndLogoutDrop);
        Scenarios.Run(UnloadAndGPoseEndRestore);
        Scenarios.Run(PlateScanMissing);
        Scenarios.Run(LateGPoseEnd);
        Scenarios.Run(ScansStillRunning);
        Scenarios.Run(RefusedOutsideGPose);
        Scenarios.Run(ExcludedPassedBy);
        Scenarios.Run(LeavingRunsFirst);
    }

    private const uint Empyreum = 979, Gridania = 132;
    private const nint House = 0x1000, Lamp = 0x2000, Ruin = 0x3000, Puddle = 0x4000;
    private static readonly VoidPlate Ground = new(0x9000, 0x9100, VoidPlateKind.Terrain);
    private static readonly VoidPlate Pond = new(0x9200, 0x9300, VoidPlateKind.Water);

    /// <summary>The layout's instances and the terrain's plates; every write in order. A write to an address not in the maps throws.</summary>
    private sealed class FakeGame : IVoidGame
    {
        public readonly List<string> Log = [];
        public readonly Dictionary<nint, (VoidKind Kind, ulong Key, bool Active)> Instances = [];
        public readonly List<VoidPlate> Plates = [Ground, Pond];
        public readonly HashSet<nint> Odd = [];
        public uint Territory { get; set; } = Empyreum;
        public string? PlateProblem { get; set; }
        public bool PlatesReady { get; set; } = true;
        public int Prepared;

        public void Prepare() => Prepared++;

        public IReadOnlyList<VoidInstance> ReadInstances() => [.. Instances.Select(pair => new VoidInstance(pair.Key, pair.Value.Kind, pair.Value.Key, pair.Value.Active))];

        /// <summary>An instance at the address, its map key the address unless given.</summary>
        public void Put(nint address, VoidKind kind, bool active, ulong? key = null) => Instances[address] = (kind, key ?? (ulong)address, active);

        public void SetActive(nint address, bool active)
        {
            var instance = Instances.TryGetValue(address, out var found) ? found : throw new InvalidOperationException($"0x{address:X} isn't in the layout");
            Log.Add($"set 0x{address:X} {active}");
            Instances[address] = instance with { Active = active };
        }

        public IReadOnlyList<VoidPlate> ReadPlates() => [.. Plates];

        public bool SinkPlate(VoidPlate plate)
        {
            if (Odd.Contains(plate.Handle))
                return false;
            Log.Add($"sink 0x{plate.Handle:X}");
            return true;
        }

        public bool RaisePlate(VoidPlate plate)
        {
            Log.Add($"raise 0x{plate.Handle:X}");
            return true;
        }
    }

    private sealed class Fixture
    {
        public readonly FakeGame Game = new();
        public readonly List<string> Warnings = [];
        public readonly WorldVoid Void;
        public bool GPosing = true;

        public Fixture()
        {
            Game.Put(House, VoidKind.BgPart, true);
            Game.Put(Lamp, VoidKind.BgPart, false);
            Game.Put(Ruin, VoidKind.BgPart, true);
            Game.Put(Puddle, VoidKind.Vfx, true);
            Void = new WorldVoid(Game, () => GPosing, Warnings.Add);
        }

        public bool Active(nint address) => Game.Instances[address].Active;

        public string Writes => string.Join(", ", Game.Log);
    }

    static void EnableHidesOnlyActive()
    {
        var f = new Fixture();
        Assertions.Check(f.Void.Enable() == null && f.Void.On && f.Void.Territory == Empyreum, "on: switched on in GPose, the zone kept");
        Assertions.Check(!f.Active(House) && !f.Active(Ruin) && !f.Active(Puddle), "on: every active BG part and VFX instance switched off");
        Assertions.Check(!f.Game.Log.Contains($"set 0x{Lamp:X} False") && f.Void.Found(Lamp) == null, $"on: an inactive instance isn't written or kept ({f.Writes})");
        Assertions.Check(f.Void.Found(House) == true && f.Void.Found(Puddle) == true && f.Void.Hidden(VoidKind.BgPart) == 2 && f.Void.Hidden(VoidKind.Vfx) == 1,
            "on: each instance switched off is kept with its IsActive before, by kind");
        Assertions.Check(f.Game.Log.Contains($"sink 0x{Ground.Handle:X}") && f.Game.Log.Contains($"sink 0x{Pond.Handle:X}")
                         && f.Void.Sunk(VoidPlateKind.Terrain) == 1 && f.Void.Sunk(VoidPlateKind.Water) == 1, "on: the ground and water plates sunk");
        Assertions.Check(f.Void.PlateProblem == null, "on: no plate problem with every function found");
        var writes = f.Game.Log.Count;
        Assertions.Check(f.Void.Enable() == null && f.Game.Log.Count == writes, "on again: nothing more written");

        // A plate whose bounds are odd isn't counted sunk, and is tried again by the next sweep.
        var g = new Fixture();
        g.Game.Odd.Add(Pond.Handle);
        g.Void.Enable();
        Assertions.Check(g.Void.Sunk(VoidPlateKind.Water) == 0 && g.Void.Sunk(VoidPlateKind.Terrain) == 1, "on: a plate with odd bounds isn't sunk");
        g.Game.Odd.Clear();
        g.Void.Tick(WorldVoid.SweepSeconds);
        Assertions.Check(g.Void.Sunk(VoidPlateKind.Water) == 1, "sweep: the plate is sunk once its bounds read");
    }

    static void ExcludedPassedBy()
    {
        // Another feature's instances (the stage's) are never switched off or kept, on, in the sweep or in the off.
        var f = new Fixture();
        var owned = new HashSet<nint> { Ruin };
        f.Void.Excluded = () => owned;
        f.Void.Enable();
        Assertions.Check(f.Active(Ruin) && f.Void.Found(Ruin) == null && !f.Game.Log.Contains($"set 0x{Ruin:X} False"),
            $"on: an excluded instance isn't switched off or kept ({f.Writes})");
        Assertions.Check(!f.Active(House) && !f.Active(Puddle) && f.Void.ExcludedCount == 1, "on: the rest hidden, the excluded count reported");

        // Switched off before it was owned: forgotten unwritten, the owner decides its state.
        owned.Add(House);
        f.Game.Log.Clear();
        f.Void.Tick(WorldVoid.SweepSeconds);
        Assertions.Check(!f.Active(House) && f.Void.Found(House) == null && !f.Game.Log.Contains($"set 0x{House:X} True"),
            $"sweep: an instance hidden before it was owned is forgotten unwritten ({f.Writes})");

        // Owned but at an address once kept for another instance (another key): not written, only forgotten.
        var g = new Fixture();
        var gOwned = new HashSet<nint>();
        g.Void.Excluded = () => gOwned;
        g.Void.Enable();
        g.Game.Put(House, VoidKind.BgPart, false, key: 0xBEEF);
        gOwned.Add(House);
        g.Game.Log.Clear();
        g.Void.Tick(WorldVoid.SweepSeconds);
        Assertions.Check(!g.Active(House) && g.Void.Found(House) == null && g.Game.Log.Count == 0, $"sweep: a reused address owned now is forgotten unwritten ({g.Writes})");

        // The owner switched its own instance off (its timeline): the off leaves it.
        f.Game.Put(Ruin, VoidKind.BgPart, false);
        f.Game.Log.Clear();
        f.Void.Restore("test");
        Assertions.Check(!f.Active(Ruin) && !f.Game.Log.Contains($"set 0x{Ruin:X} True"), $"off: an excluded instance isn't written ({f.Writes})");
        Assertions.Check(f.Active(Puddle), "off: the zone's hidden instances shown again");
    }

    static void LeavingRunsFirst()
    {
        // Every off while on runs Leaving first, before anything is written back: true when it is forgotten unwritten.
        var f = new Fixture();
        var calls = new List<string>();
        f.Void.Leaving = (dropped, reason) => calls.Add($"{dropped} {reason} {f.Void.On} {f.Active(House)}");
        f.Void.Restore("while off");
        Assertions.Check(calls.Count == 0, "an off while off doesn't run Leaving");
        f.Void.Enable();
        f.Void.Restore("checkbox");
        Assertions.Check(calls.Count == 1 && calls[0] == "False checkbox True False", $"off: Leaving runs first, while on and still hidden ({string.Join("; ", calls)})");
        f.Void.Enable();
        f.Void.Exit(WorldExit.ZoneChanged, "zone");
        Assertions.Check(calls.Count == 2 && calls[1].StartsWith("True zone True", StringComparison.Ordinal), "zone change: Leaving runs, dropped");
        f.Game.Put(House, VoidKind.BgPart, true);
        f.Void.Enable();
        f.Void.Exit(WorldExit.Logout, "logout");
        Assertions.Check(calls.Count == 3 && calls[2].StartsWith("True logout", StringComparison.Ordinal), "logout: Leaving runs, dropped");
        f.Void.Enable();
        f.Game.Territory = Gridania;
        f.Void.Restore("elsewhere");
        Assertions.Check(calls.Count == 4 && calls[3].StartsWith("True elsewhere", StringComparison.Ordinal), "an off in another zone: Leaving runs, dropped");
        f.Game.Territory = Empyreum;
        f.Void.Enable();
        f.GPosing = false;
        f.Void.Tick(0.01);
        Assertions.Check(calls.Count == 5 && calls[4].StartsWith("False GPose ended", StringComparison.Ordinal), "the late GPose end: Leaving runs");

        // A Leaving that throws is warned about; the off still runs.
        var g = new Fixture();
        g.Void.Leaving = (_, _) => throw new InvalidOperationException("boom");
        g.Void.Enable();
        g.Void.Restore("throws");
        Assertions.Check(!g.Void.On && g.Active(House) && g.Warnings.Any(warning => warning.Contains("boom", StringComparison.Ordinal)), "a failing Leaving: warned, the zone still shown");
    }

    static void SweepHidesNewAndStreamedIn()
    {
        var f = new Fixture();
        f.Void.Enable();
        const nint Streamed = 0x5000;
        var newPlate = new VoidPlate(0x9400, 0x9500, VoidPlateKind.Terrain);
        // The game switches one on again, streams one in and adds a plate.
        f.Game.Put(House, VoidKind.BgPart, true);
        f.Game.Put(Streamed, VoidKind.Vfx, true);
        f.Game.Plates.Add(newPlate);
        f.Game.Log.Clear();
        f.Void.Tick(0.2);
        Assertions.Check(f.Game.Log.Count == 0 && f.Active(House), "sweep: nothing before half a second");
        f.Void.Tick(0.3);
        Assertions.Check(!f.Active(House) && !f.Active(Streamed), "sweep: an instance switched on again and one streamed in are switched off");
        Assertions.Check(f.Void.Found(Streamed) == true && f.Void.Found(House) == true && f.Void.Hidden(VoidKind.Vfx) == 2, "sweep: the streamed-in one kept as active before");
        Assertions.Check(f.Game.Log.Contains($"sink 0x{newPlate.Handle:X}") && !f.Game.Log.Contains($"sink 0x{Ground.Handle:X}") && f.Void.Sunk(VoidPlateKind.Terrain) == 2,
            $"sweep: only the new plate sunk ({f.Writes})");

        // Streamed out: what was kept for it goes, so the counts don't grow.
        f.Game.Instances.Remove(Streamed);
        f.Void.Tick(WorldVoid.SweepSeconds);
        Assertions.Check(f.Void.Found(Streamed) == null && f.Void.Hidden(VoidKind.Vfx) == 1 && f.Void.Found(Puddle) == true,
            "sweep: an instance no longer in the maps is forgotten, the rest kept");
    }

    static void LateGPoseEnd()
    {
        // GPose ended without its restore: the next tick shows the scenery again at once, before any sweep is due.
        var f = new Fixture();
        f.Void.Enable();
        f.GPosing = false;
        f.Game.Log.Clear();
        f.Void.Tick(0.01);
        Assertions.Check(!f.Void.On && f.Active(House) && f.Active(Ruin) && f.Active(Puddle) && !f.Active(Lamp) && f.Game.Log.Contains($"raise 0x{Ground.Handle:X}"),
            $"late GPose end: the scenery shown and the plates raised ({f.Writes})");
        Assertions.Check(f.Warnings.Count == 1, "late GPose end: a warning says so");
        f.Game.Log.Clear();
        f.Void.Tick(1);
        Assertions.Check(f.Game.Log.Count == 0, "late GPose end: nothing more after");
    }

    static void ScansStillRunning()
    {
        var f = new Fixture();
        f.Game.PlatesReady = false;
        Assertions.Check(f.Void.Enable() == null && f.Game.Prepared == 1 && !f.Active(House) && !f.Active(Puddle), "scans running: on starts them and hides the instances at once");
        Assertions.Check(!f.Game.Log.Any(write => write.StartsWith("sink", StringComparison.Ordinal)) && f.Void.PlateProblem == null,
            "scans running: no plate sunk yet, and no problem shown");
        f.Void.Tick(WorldVoid.SweepSeconds);
        Assertions.Check(f.Void.Sunk(VoidPlateKind.Terrain) == 0, "scans running: the sweep waits for them");
        f.Game.PlatesReady = true;
        f.Void.Tick(WorldVoid.SweepSeconds);
        Assertions.Check(f.Void.Sunk(VoidPlateKind.Terrain) == 1 && f.Void.Sunk(VoidPlateKind.Water) == 1, "scans done: the next sweep sinks the plates");
    }

    static void RestoreWritesOnlyChangedStillThere()
    {
        var f = new Fixture();
        f.Void.Enable();
        // The game switched one on again by itself, streamed one out and dropped a plate.
        f.Game.Put(Ruin, VoidKind.BgPart, true);
        f.Game.Instances.Remove(Puddle);
        f.Game.Plates.Remove(Pond);
        f.Game.Log.Clear();
        var done = f.Void.Restore("test");
        Assertions.Check(f.Game.Log.SequenceEqual([$"set 0x{House:X} True", $"raise 0x{Ground.Handle:X}"]),
            $"off: only the instance still there and still off is written, then the plate still there raised ({f.Writes})");
        Assertions.Check(done == new VoidExit(1, 1, 0) && f.Active(House) && f.Active(Ruin) && !f.Active(Lamp), "off: the instances as found, the inactive one left off");
        Assertions.Check(!f.Void.On && f.Void.Hidden(VoidKind.BgPart) == 0 && f.Void.Sunk(VoidPlateKind.Terrain) == 0 && f.Void.Territory == 0, "off: nothing kept");
        f.Game.Log.Clear();
        Assertions.Check(f.Void.Restore("test") == default && f.Game.Log.Count == 0, "off again: nothing written");

        // A plate whose handle now holds another plate isn't raised.
        var g = new Fixture();
        g.Void.Enable();
        g.Game.Plates[0] = Ground with { Plate = 0x9900 };
        g.Game.Log.Clear();
        g.Void.Restore("test");
        Assertions.Check(!g.Game.Log.Contains($"raise 0x{Ground.Handle:X}"), "off: a handle holding another plate is left alone");

        // An address handed out again to another instance, off in the zone: never switched on, whether a sweep saw it or not.
        foreach (var swept in new[] { false, true })
        {
            var h = new Fixture();
            h.Void.Enable();
            h.Game.Put(Puddle, VoidKind.Vfx, false, key: 0x77);
            if (swept)
                h.Void.Tick(WorldVoid.SweepSeconds);
            h.Game.Log.Clear();
            h.Void.Restore("test");
            Assertions.Check(!h.Game.Log.Contains($"set 0x{Puddle:X} True") && !h.Active(Puddle) && h.Active(House),
                $"off: a new instance at a kept address is left off ({(swept ? "swept" : "not swept")}: {h.Writes})");
        }
        var i = new Fixture();
        i.Void.Enable();
        i.Game.Put(Puddle, VoidKind.Vfx, false, key: 0x77);
        i.Void.Tick(WorldVoid.SweepSeconds);
        Assertions.Check(i.Void.Found(Puddle) == null && i.Void.Hidden(VoidKind.Vfx) == 0, "sweep: what was kept for the old instance goes");
    }

    static void ZoneChangeAndLogoutDrop()
    {
        foreach (var exit in new[] { WorldExit.ZoneChanged, WorldExit.Logout })
        {
            var f = new Fixture();
            f.Void.Enable();
            f.Game.Log.Clear();
            var done = f.Void.Exit(exit, exit.ToString());
            Assertions.Check(f.Game.Log.Count == 0 && done.Dropped == 5 && done.Shown == 0 && !f.Void.On && f.Void.Hidden(VoidKind.BgPart) == 0,
                $"{exit}: forgotten unwritten ({f.Writes})");
        }

        // GPose's end can come before the zone change's event: another zone's layout is never written.
        var g = new Fixture();
        g.Void.Enable();
        g.Game.Territory = Gridania;
        g.Game.Log.Clear();
        var other = g.Void.Exit(WorldExit.GPoseEnded, "GPose ended");
        Assertions.Check(g.Game.Log.Count == 0 && other.Dropped > 0 && !g.Void.On && g.Warnings.Count == 1, "another zone: off forgets it unwritten, with a warning");

        var h = new Fixture();
        h.Void.Enable();
        h.Game.Territory = Gridania;
        h.Game.Log.Clear();
        h.Void.Tick(WorldVoid.SweepSeconds);
        Assertions.Check(h.Game.Log.Count == 0 && !h.Void.On, "another zone: the sweep forgets it unwritten");
    }

    static void UnloadAndGPoseEndRestore()
    {
        foreach (var exit in new[] { WorldExit.Unload, WorldExit.GPoseEnded })
        {
            var f = new Fixture();
            f.Void.Enable();
            f.GPosing = exit == WorldExit.Unload;
            f.Game.Log.Clear();
            var done = f.Void.Exit(exit, exit.ToString());
            Assertions.Check(f.Active(House) && f.Active(Ruin) && f.Active(Puddle) && !f.Active(Lamp) && done == new VoidExit(3, 2, 0) && !f.Void.On,
                $"{exit}: the scenery shown and the plates raised ({f.Writes})");
        }
    }

    static void PlateScanMissing()
    {
        var f = new Fixture();
        f.Game.PlateProblem = "missing";
        f.Game.PlatesReady = false;
        Assertions.Check(f.Void.Enable() == null && !f.Active(House) && !f.Active(Puddle), "plates missing: the instances still hide");
        Assertions.Check(f.Void.PlateProblem == "missing" && !f.Game.Log.Any(write => write.StartsWith("sink", StringComparison.Ordinal)) && f.Void.Sunk(VoidPlateKind.Terrain) == 0,
            "plates missing: no plate sunk, the problem reported");
        f.Void.Tick(WorldVoid.SweepSeconds);
        Assertions.Check(!f.Game.Log.Any(write => write.StartsWith("sink", StringComparison.Ordinal)), "plates missing: the sweep sinks none either");
        f.Void.Restore("test");
        Assertions.Check(f.Active(House) && !f.Game.Log.Any(write => write.StartsWith("raise", StringComparison.Ordinal)), "plates missing: off shows the instances, raises nothing");
    }

    static void RefusedOutsideGPose()
    {
        var f = new Fixture { GPosing = false };
        Assertions.Check(f.Void.Enable() == WorldVoid.NotGPosing && !f.Void.On && f.Game.Log.Count == 0 && f.Active(House), "refused: off GPose nothing is hidden");
        Assertions.Check(f.Game.Prepared == 0, "refused: no scan started");
    }
}
