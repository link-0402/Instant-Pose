using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// Void mode (<see cref="WorldVoid"/>) over a fake layout and terrain: on keeps and switches off only the active instances and sinks every
/// plate; the sweep hides instances switched on again or streamed in and sinks new plates; off writes back only instances still there that
/// differ from what was kept and raises the plates still there; a zone change and logout forget it unwritten, an off in another zone too; GPose
/// end and the unload put it back, and so does the tick when GPose ended without that; the sweep forgets instances no longer in the maps; a plate
/// function missing still hides the instances and reports why; while the scans run the plates wait for a sweep; off GPose it is refused. An
/// instance that came back has only its layer's re-apply bit cleared and then stays off; the off gives the bit back only to layers still there
/// with their id, after the instances; a drop forgets the layers unwritten. The grass cells are sunk, sunk again after a reload with a new
/// handle, raised only with the handle sunk, forgotten on a drop, and missing grass leaves the rest hiding. The characters outside the actor
/// list are hidden every tick (tracked and undrawn ones never touched), a newly tracked one shown and forgotten, the off shows only the same
/// character (its body only on the same draw object), and a zone change forgets them.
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
        Scenarios.Run(CameBackClearsLayerBit);
        Scenarios.Run(RestoreGivesLayersBack);
        Scenarios.Run(DropForgetsLayers);
        Scenarios.Run(GrassSunkAndSunkAgain);
        Scenarios.Run(GrassRestoreAndDrop);
        Scenarios.Run(CharactersHiddenEveryTick);
        Scenarios.Run(KeepSceneProps);
        Scenarios.Run(CharactersTrackedAndReplaced);
        Scenarios.Run(CharactersRestoreSameOnly);
        Scenarios.Run(CharactersZoneChangeForgets);
    }

    private const uint Empyreum = 979, Gridania = 132;
    private const nint House = 0x1000, Lamp = 0x2000, Ruin = 0x3000, Puddle = 0x4000;
    private const nint ActiveLayout = 0xA000, GlobalLayout = 0xB000;
    private static readonly VoidPlate Ground = new(0x9000, 0x9100, VoidPlateKind.Terrain);
    private static readonly VoidPlate Pond = new(0x9200, 0x9300, VoidPlateKind.Water);

    /// <summary>
    /// The layout's instances and layers, the terrain's plates and the grass cells; every write in order. A write to an address not in the maps
    /// throws. <see cref="Reapply"/> is a frame: each stubborn instance whose layer has the re-apply bit is switched on again.
    /// </summary>
    private sealed class FakeGame : IVoidGame
    {
        public readonly List<string> Log = [];
        public readonly Dictionary<nint, (VoidKind Kind, ulong Key, bool Active, nint Layout)> Instances = [];
        public readonly Dictionary<nint, (nint Layout, uint Id, byte Flags, HashSet<uint> Lists)> Layers = [];
        public readonly HashSet<nint> Stubborn = [];
        public readonly List<VoidPlate> Plates = [Ground, Pond];
        public readonly List<VoidPlate> Grass = [];
        public readonly HashSet<nint> Odd = [];
        public uint Territory { get; set; } = Empyreum;
        public string? PlateProblem { get; set; }
        public bool PlatesReady { get; set; } = true;
        public string? GrassProblem { get; set; }
        public bool GrassReady { get; set; } = true;
        public int Prepared;

        public void Prepare() => Prepared++;

        public IReadOnlyList<VoidInstance> ReadInstances() =>
            [.. Instances.Select(pair => new VoidInstance(pair.Key, pair.Value.Kind, pair.Value.Key, pair.Value.Active, pair.Value.Layout))];

        /// <summary>An instance at the address, its map key the address and its layout the active one unless given.</summary>
        public void Put(nint address, VoidKind kind, bool active, ulong? key = null, nint? layout = null) =>
            Instances[address] = (kind, key ?? (ulong)address, active, layout ?? ActiveLayout);

        public void SetActive(nint address, bool active)
        {
            var instance = Instances.TryGetValue(address, out var found) ? found : throw new InvalidOperationException($"0x{address:X} isn't in the layout");
            Log.Add($"set 0x{address:X} {active}");
            Instances[address] = instance with { Active = active };
        }

        public VoidLayer? LayerOf(VoidInstance instance) =>
            Layers.Where(pair => pair.Value.Layout == instance.Layout && pair.Value.Lists.Contains((uint)(instance.Key >> 32)))
                .Select(pair => (VoidLayer?)new VoidLayer(pair.Key, pair.Value.Layout, pair.Value.Id, pair.Value.Flags)).FirstOrDefault();

        public IReadOnlyList<VoidLayer> ReadLayers() => [.. Layers.Select(pair => new VoidLayer(pair.Key, pair.Value.Layout, pair.Value.Id, pair.Value.Flags))];

        public void SetLayerFlags(nint address, byte flags)
        {
            var layer = Layers.TryGetValue(address, out var found) ? found : throw new InvalidOperationException($"layer 0x{address:X} isn't in the layout");
            Log.Add($"layer 0x{address:X} 0x{flags:X2}");
            Layers[address] = layer with { Flags = flags };
        }

        /// <summary>A layer with the instance ids it lists.</summary>
        public void PutLayer(nint address, nint layout, uint id, byte flags, params uint[] lists) => Layers[address] = (layout, id, flags, [.. lists]);

        public byte Flags(nint layer) => Layers[layer].Flags;

        /// <summary>A frame: the layers with the re-apply bit switch their stubborn instances on again (not logged: the game's own).</summary>
        public void Reapply()
        {
            foreach (var address in Stubborn)
                if (Instances.TryGetValue(address, out var instance)
                    && LayerOf(new VoidInstance(address, instance.Kind, instance.Key, instance.Active, instance.Layout)) is { } layer && (layer.Flags & VoidLayer.Reapply) != 0)
                    Instances[address] = instance with { Active = true };
        }

        public IReadOnlyList<VoidPlate> ReadPlates() => [.. Plates];

        public IReadOnlyList<VoidPlate> ReadGrass() => GrassReady ? [.. Grass] : [];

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

    /// <summary>A character in the fake object table: its draw object (0 mid-redraw), weapon slots hidden and ornament, as the game holds them.</summary>
    private sealed class Person
    {
        public nint Address;
        public nint Drawn;
        public bool Visible = true;
        public bool Tracked;
        public bool Prop;
        public byte Weapons;
        public nint Ornament;
        public bool OrnamentVisible = true;
    }

    /// <summary>The object table's characters by index; each hide and show in the shared log. A write on a character or draw object not read throws.</summary>
    private sealed class FakeCharacters(List<string> log) : IVoidCharacterGame
    {
        public readonly SortedDictionary<int, Person> People = [];

        public IReadOnlyList<VoidCharacter> ReadCharacters() =>
            [.. People.Select(pair => new VoidCharacter(pair.Key, pair.Value.Address, pair.Value.Drawn, pair.Value.Drawn != 0 && pair.Value.Visible,
                pair.Value.Tracked, pair.Value.Prop))];

        private (int Index, Person Person) At(nint address)
        {
            foreach (var (index, person) in People)
                if (person.Address == address)
                    return (index, person);
            throw new InvalidOperationException($"character 0x{address:X} isn't in the table");
        }

        public byte WeaponSlots(nint character) => At(character).Person.Weapons;

        public nint Hide(nint character, nint drawn, nint ornamentBefore)
        {
            var (index, person) = At(character);
            if (person.Drawn != drawn || drawn == 0)
                throw new InvalidOperationException($"draw object 0x{drawn:X} isn't character {index}'s");
            log.Add($"hide {index}");
            person.Visible = false;
            person.Weapons = 0x0F;
            if (person.Ornament != 0 && person.OrnamentVisible)
            {
                person.OrnamentVisible = false;
                return person.Ornament;
            }
            return person.Ornament == ornamentBefore ? ornamentBefore : 0;
        }

        public void Show(nint character, nint drawn, byte weapons, nint ornament)
        {
            var (index, person) = At(character);
            if (drawn != 0 && person.Drawn != drawn)
                throw new InvalidOperationException($"draw object 0x{drawn:X} isn't character {index}'s");
            log.Add($"show {index} {(drawn != 0 ? "body" : "rest")}");
            if (drawn != 0)
                person.Visible = true;
            person.Weapons = weapons;
            if (ornament != 0 && ornament == person.Ornament)
                person.OrnamentVisible = true;
        }
    }

    private sealed class Fixture
    {
        public readonly FakeGame Game = new();
        public readonly FakeCharacters Characters;
        public readonly List<string> Warnings = [];
        public readonly WorldVoid Void;
        public bool GPosing = true;

        public Fixture()
        {
            Game.Put(House, VoidKind.BgPart, true);
            Game.Put(Lamp, VoidKind.BgPart, false);
            Game.Put(Ruin, VoidKind.BgPart, true);
            Game.Put(Puddle, VoidKind.Vfx, true);
            Characters = new FakeCharacters(Game.Log);
            Void = new WorldVoid(Game, () => GPosing, Warnings.Add, Characters);
        }

        /// <summary>A character at the index, drawn visible unless told otherwise.</summary>
        public Person Add(int index, nint address, byte weapons = 0, nint ornament = 0, bool visible = true, bool tracked = false) =>
            Characters.People[index] = new Person { Address = address, Drawn = address + 0x100, Weapons = weapons, Ornament = ornament, Visible = visible, Tracked = tracked };

        /// <summary>The writes on the character at the index.</summary>
        public string[] On(int index) => [.. Game.Log.Where(write => write == $"hide {index}" || write.StartsWith($"show {index} ", StringComparison.Ordinal))];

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

    private const nint Torch = 0x6000, Banner = 0x6100, Glow = 0x6200, Layer = 0x7000, Plain = 0x7100, Other = 0x7200;

    static void CameBackClearsLayerBit()
    {
        var f = new Fixture();
        // Two stubborn instances listed by one layer (a shared group's children through their parent's id 5).
        f.Game.Put(Torch, VoidKind.Vfx, true, key: 5UL << 32 | 1);
        f.Game.Put(Banner, VoidKind.BgPart, true, key: 5UL << 32 | 2);
        f.Game.PutLayer(Layer, ActiveLayout, 42, 0x21, 5);
        f.Game.Stubborn.UnionWith([Torch, Banner]);
        f.Void.Enable();
        Assertions.Check(!f.Active(Torch) && f.Game.Flags(Layer) == 0x21 && f.Void.LayersHeld == 0, "on: the first switch-off leaves the layer alone");
        f.Game.Reapply();
        Assertions.Check(f.Active(Torch) && f.Active(Banner), "a frame: the layer switches them on again");
        f.Game.Log.Clear();
        f.Void.Tick(WorldVoid.SweepSeconds);
        var layerWrites = f.Game.Log.Where(write => write.StartsWith("layer", StringComparison.Ordinal)).ToList();
        Assertions.Check(layerWrites.SequenceEqual([$"layer 0x{Layer:X} 0x20"]) && f.Game.Flags(Layer) == 0x20 && f.Void.LayersHeld == 1,
            $"sweep: only the layer's re-apply bit cleared, once for both ({f.Writes})");
        Assertions.Check(f.Game.Log.IndexOf($"layer 0x{Layer:X} 0x20") < f.Game.Log.IndexOf($"set 0x{Torch:X} False") && !f.Active(Torch) && !f.Active(Banner),
            "sweep: the bit cleared before the instance is switched off again");
        f.Game.Reapply();
        Assertions.Check(!f.Active(Torch) && !f.Active(Banner), "a frame: they stay off");
        f.Game.Log.Clear();
        f.Void.Tick(WorldVoid.SweepSeconds);
        Assertions.Check(f.Game.Log.Count == 0, $"sweep: nothing more written ({f.Writes})");

        // The layer listing the id is in the other layout, and the instance's own layout's layer has no re-apply bit: no layer written.
        var g = new Fixture();
        g.Game.Put(Glow, VoidKind.Vfx, true, key: 5UL << 32, layout: GlobalLayout);
        g.Game.PutLayer(Layer, ActiveLayout, 42, 0x21, 5);
        g.Game.PutLayer(Plain, GlobalLayout, 43, 0x40, 5);
        g.Void.Enable();
        g.Game.Put(Glow, VoidKind.Vfx, true, key: 5UL << 32, layout: GlobalLayout);
        g.Game.Log.Clear();
        g.Void.Tick(WorldVoid.SweepSeconds);
        Assertions.Check(!g.Game.Log.Any(write => write.StartsWith("layer", StringComparison.Ordinal)) && g.Void.LayersHeld == 0 && !g.Active(Glow),
            $"sweep: no layer of its layout with the bit: none written, the instance still switched off ({g.Writes})");

        // A held layer gone from the maps is forgotten by the sweep.
        f.Game.Layers.Remove(Layer);
        f.Void.Tick(WorldVoid.SweepSeconds);
        Assertions.Check(f.Void.LayersHeld == 0, "sweep: a held layer no longer in the maps is forgotten");
    }

    static void RestoreGivesLayersBack()
    {
        var f = new Fixture();
        f.Game.Put(Torch, VoidKind.Vfx, true, key: 5UL << 32);
        f.Game.Put(Banner, VoidKind.BgPart, true, key: 6UL << 32);
        f.Game.Put(Glow, VoidKind.Vfx, true, key: 7UL << 32 | 1, layout: GlobalLayout);
        f.Game.PutLayer(Layer, ActiveLayout, 42, 0x21, 5);
        f.Game.PutLayer(Plain, ActiveLayout, 43, 0x01, 6);
        f.Game.PutLayer(Other, GlobalLayout, 44, 0x41, 7);
        f.Game.Stubborn.UnionWith([Torch, Banner, Glow]);
        f.Void.Enable();
        f.Game.Reapply();
        f.Void.Tick(WorldVoid.SweepSeconds);
        Assertions.Check(f.Void.LayersHeld == 3 && f.Game.Flags(Layer) == 0x20 && f.Game.Flags(Plain) == 0x00 && f.Game.Flags(Other) == 0x40, "sweep: three layers held");
        // The game set another bit on one, dropped one, and handed one's address to another layer.
        f.Game.Layers[Layer] = f.Game.Layers[Layer] with { Flags = 0x60 };
        f.Game.Layers.Remove(Plain);
        f.Game.PutLayer(Other, GlobalLayout, 99, 0x40, 7);
        f.Game.Log.Clear();
        var done = f.Void.Restore("test");
        var layerWrites = f.Game.Log.Where(write => write.StartsWith("layer", StringComparison.Ordinal)).ToList();
        Assertions.Check(layerWrites.SequenceEqual([$"layer 0x{Layer:X} 0x61"]) && done.Layers == 1 && f.Game.Flags(Other) == 0x40,
            $"off: only the layer still there with its id gets bit 0x01 back, its other bits as they are now ({f.Writes})");
        Assertions.Check(f.Game.Log.FindLastIndex(write => write.StartsWith("set", StringComparison.Ordinal)) < f.Game.Log.IndexOf($"layer 0x{Layer:X} 0x61")
                         && f.Active(Torch) && f.Active(House), "off: the layer written after the instances are back");
        Assertions.Check(f.Void.LayersHeld == 0 && !f.Void.On, "off: no layer kept");
    }

    static void DropForgetsLayers()
    {
        foreach (var exit in new[] { WorldExit.ZoneChanged, WorldExit.Logout })
        {
            var f = new Fixture();
            f.Game.Put(Torch, VoidKind.Vfx, true, key: 5UL << 32);
            f.Game.PutLayer(Layer, ActiveLayout, 42, 0x21, 5);
            f.Game.Stubborn.Add(Torch);
            f.Void.Enable();
            f.Game.Reapply();
            f.Void.Tick(WorldVoid.SweepSeconds);
            f.Game.Log.Clear();
            var done = f.Void.Exit(exit, exit.ToString());
            // Four instances, two plates and the layer.
            Assertions.Check(f.Game.Log.Count == 0 && f.Game.Flags(Layer) == 0x20 && done.Dropped == 7 && f.Void.LayersHeld == 0,
                $"{exit}: the layer forgotten unwritten ({f.Writes}, dropped {done.Dropped})");
        }
    }

    private static readonly VoidPlate Tuft = new(0xC000, 0xC100, VoidPlateKind.Grass);
    private static readonly VoidPlate Reed = new(0xC200, 0xC300, VoidPlateKind.Grass);
    private static readonly VoidPlate Moss = new(0xC600, 0xC700, VoidPlateKind.Grass);

    static void GrassSunkAndSunkAgain()
    {
        var f = new Fixture();
        f.Game.Grass.AddRange([Tuft, Reed]);
        f.Void.Enable();
        Assertions.Check(f.Game.Log.Contains($"sink 0x{Tuft.Handle:X}") && f.Game.Log.Contains($"sink 0x{Reed.Handle:X}") && f.Void.Sunk(VoidPlateKind.Grass) == 2,
            $"on: each loaded grass cell sunk ({f.Writes})");
        // The streaming focus moved: one cell reloaded with a new handle, one unloaded.
        var reloaded = Tuft with { Handle = 0xC400 };
        f.Game.Grass.Clear();
        f.Game.Grass.Add(reloaded);
        f.Game.Log.Clear();
        f.Void.Tick(WorldVoid.SweepSeconds);
        Assertions.Check(f.Game.Log.SequenceEqual([$"sink 0x{reloaded.Handle:X}"]) && f.Void.Sunk(VoidPlateKind.Grass) == 1,
            $"sweep: the reloaded cell sunk again, the old handle and the unloaded cell forgotten ({f.Writes})");
        f.Game.Log.Clear();
        f.Void.Tick(WorldVoid.SweepSeconds);
        Assertions.Check(f.Game.Log.Count == 0, "sweep: a cell sunk with its handle isn't sunk again");

        // Grass unavailable: the rest still hides, the problem reported.
        var g = new Fixture();
        g.Game.Grass.Add(Tuft);
        g.Game.GrassReady = false;
        g.Game.GrassProblem = "missing";
        g.Void.Enable();
        g.Void.Tick(WorldVoid.SweepSeconds);
        Assertions.Check(!g.Active(House) && g.Void.Sunk(VoidPlateKind.Terrain) == 1 && !g.Game.Log.Contains($"sink 0x{Tuft.Handle:X}") && g.Void.GrassProblem == "missing",
            "grass missing: instances and plates hide, no grass sunk, the problem reported");
    }

    static void GrassRestoreAndDrop()
    {
        var f = new Fixture();
        f.Game.Grass.AddRange([Tuft, Reed, Moss]);
        f.Void.Enable();
        // Before any sweep: one cell reloaded with a new handle, one unloaded, one as sunk.
        f.Game.Grass[0] = Tuft with { Handle = 0xC400 };
        f.Game.Grass.Remove(Reed);
        f.Game.Log.Clear();
        var done = f.Void.Restore("test");
        var raises = f.Game.Log.Where(write => write.StartsWith("raise", StringComparison.Ordinal)).ToList();
        Assertions.Check(raises.SequenceEqual([$"raise 0x{Ground.Handle:X}", $"raise 0x{Pond.Handle:X}", $"raise 0x{Moss.Handle:X}"]) && done.Raised == 3,
            $"off: only the cell still loaded with the handle sunk raised ({f.Writes})");

        var g = new Fixture();
        g.Game.Grass.Add(Tuft);
        g.Void.Enable();
        g.Game.Log.Clear();
        var dropped = g.Void.Exit(WorldExit.Logout, "logout");
        Assertions.Check(g.Game.Log.Count == 0 && dropped.Dropped == 6 && g.Void.Sunk(VoidPlateKind.Grass) == 0, $"logout: the grass forgotten unwritten ({g.Writes})");
    }

    private const nint Npc = 0x20000, Posed = 0x21000, StandIn = 0x22000, Minion = 0x23000, Stranger = 0x24000;

    static void CharactersHiddenEveryTick()
    {
        var f = new Fixture();
        var npc = f.Add(3, Npc, weapons: 0b0010, ornament: 0x20500);
        var posed = f.Add(201, Posed, tracked: true);
        var standIn = f.Add(489, StandIn, visible: false);
        f.Void.Enable();
        Assertions.Check(!npc.Visible && npc.Weapons == 0x0F && !npc.OrnamentVisible && f.Void.CharactersHidden == 1, "on: an untracked character hidden with its weapons and ornament");
        Assertions.Check(f.On(201).Length == 0 && f.On(489).Length == 0 && posed.Visible && !standIn.Visible, "on: a tracked actor and one not drawn aren't touched");
        // The game shows it again and draws a weapon, and a minion comes into view: hidden at the next tick, before any sweep.
        npc.Visible = true;
        npc.Weapons = 0x0E;
        var minion = f.Add(40, Minion);
        f.Void.Tick(0.01);
        Assertions.Check(!npc.Visible && npc.Weapons == 0x0F && !minion.Visible && f.Void.CharactersHidden == 2, "tick: shown again, a weapon drawn and one coming into view hidden at once");
        // Mid-redraw: nothing written, still kept; the redraw's new draw object is hidden too.
        npc.Drawn = 0;
        f.Game.Log.Clear();
        f.Void.Tick(0.01);
        Assertions.Check(f.On(3).Length == 0 && f.Void.CharactersHidden == 2, "tick: mid-redraw nothing written, the character kept");
        npc.Drawn = 0x20900;
        npc.Visible = true;
        f.Void.Tick(0.01);
        Assertions.Check(!npc.Visible, "tick: a redraw's new draw object hidden");
        Assertions.Check(f.On(201).Length == 0 && f.On(489).Length == 0, "ticks: the tracked actor and the undrawn one still untouched");
        // Off: its own weapon slots back, the body and ornament shown.
        var done = f.Void.Restore("test");
        Assertions.Check(npc.Visible && npc.Weapons == 0b0010 && npc.OrnamentVisible && minion.Visible && done.Characters == 2 && f.Void.CharactersHidden == 0,
            "off: the characters shown as found");
        f.Game.Log.Clear();
        f.Void.Tick(0.01);
        Assertions.Check(f.Game.Log.Count == 0, "after the off: nothing more written");
    }

    static void KeepSceneProps()
    {
        var f = new Fixture();
        var room = f.Add(215, Posed);
        room.Prop = true;
        var minion = f.Add(40, Minion);
        f.Void.Enable();
        Assertions.Check(room.Visible && f.On(215).Length == 0 && !minion.Visible && f.Void.CharactersHidden == 1,
            "Void keeps a placed minion prop visible while hiding ordinary minions");
        var copy = f.Add(216, StandIn);
        copy.Prop = true;
        room.Drawn += 1;
        f.Void.Tick(0.01);
        Assertions.Check(room.Visible && copy.Visible && f.On(215).Length + f.On(216).Length == 0,
            "Void leaves new copies and redrawn props untouched");
        var npc = f.Add(215, Npc);
        f.Void.Tick(0.01);
        Assertions.Check(!npc.Visible, "a normal character reusing a prop slot hides again");
        var replacement = f.Add(215, Npc, visible: false);
        replacement.Prop = true;
        f.Game.Log.Clear();
        f.Void.Restore("test");
        Assertions.Check(!replacement.Visible && f.On(215).Length == 0 && f.On(216).Length == 0 && minion.Visible,
            "Void restore never writes a previous occupant's visibility to a prop at the same address");
    }

    static void CharactersTrackedAndReplaced()
    {
        // Added to the scene while hidden: shown again and forgotten, never touched after.
        var f = new Fixture();
        var actor = f.Add(210, Npc, weapons: 0b0001);
        f.Void.Enable();
        actor.Tracked = true;
        f.Game.Log.Clear();
        f.Void.Tick(0.01);
        Assertions.Check(f.Game.Log.SequenceEqual(["show 210 body"]) && actor.Visible && actor.Weapons == 0b0001 && f.Void.CharactersHidden == 0,
            $"tick: a character newly tracked shown and forgotten ({f.Writes})");
        f.Void.Tick(0.01);
        Assertions.Check(f.Game.Log.Count == 1, "tick: the tracked one isn't touched again");

        // Another character at the index: the old one forgotten unwritten, the new one hidden as found.
        var g = new Fixture();
        g.Add(5, Npc, weapons: 0b0100);
        g.Void.Enable();
        var stranger = g.Add(5, Stranger, weapons: 0);
        g.Game.Log.Clear();
        g.Void.Tick(0.01);
        Assertions.Check(g.Game.Log.SequenceEqual(["hide 5"]) && !stranger.Visible && g.Void.CharactersHidden == 1, $"tick: another character at the index hidden as new ({g.Writes})");
        g.Void.Restore("test");
        Assertions.Check(stranger.Visible && stranger.Weapons == 0, "off: the new one gets its own weapon slots back, not the old one's");

        // Gone from the table: forgotten.
        var h = new Fixture();
        h.Add(7, Npc);
        h.Void.Enable();
        h.Characters.People.Remove(7);
        h.Void.Tick(0.01);
        Assertions.Check(h.Void.CharactersHidden == 0, "tick: a character gone from the table is forgotten");
    }

    static void CharactersRestoreSameOnly()
    {
        var f = new Fixture();
        var same = f.Add(3, Npc, weapons: 0b0010);
        var redrawn = f.Add(4, Minion, weapons: 0b0001);
        f.Add(5, Posed);
        f.Add(6, StandIn);
        f.Void.Enable();
        // Before the next tick: one redrawn (a new draw object, shown), another character at one index, one gone.
        redrawn.Drawn = 0x23900;
        redrawn.Visible = true;
        var other = f.Add(5, Stranger, visible: false);
        f.Characters.People.Remove(6);
        f.Game.Log.Clear();
        var done = f.Void.Restore("test");
        var shows = f.Game.Log.Where(write => write.StartsWith("show", StringComparison.Ordinal) || write.StartsWith("hide", StringComparison.Ordinal)).ToList();
        Assertions.Check(shows.SequenceEqual(["show 3 body", "show 4 rest"]) && done.Characters == 2, $"off: only the same characters written ({f.Writes})");
        Assertions.Check(same.Visible && same.Weapons == 0b0010 && redrawn.Weapons == 0b0001 && !other.Visible, "off: the body only on the draw object hidden, the weapon slots back either way");
    }

    static void CharactersZoneChangeForgets()
    {
        foreach (var exit in new[] { WorldExit.ZoneChanged, WorldExit.Logout })
        {
            var f = new Fixture();
            var npc = f.Add(3, Npc, weapons: 0b0010);
            f.Void.Enable();
            f.Game.Log.Clear();
            var done = f.Void.Exit(exit, exit.ToString());
            // Three instances, two plates and the character.
            Assertions.Check(f.Game.Log.Count == 0 && !npc.Visible && done.Dropped == 6 && f.Void.CharactersHidden == 0, $"{exit}: the characters forgotten unwritten ({f.Writes})");
        }

        // The tick in another zone writes no character either.
        var g = new Fixture();
        var hidden = g.Add(3, Npc);
        g.Void.Enable();
        g.Game.Territory = Gridania;
        hidden.Visible = true;
        g.Game.Log.Clear();
        g.Void.Tick(0.01);
        Assertions.Check(g.Game.Log.Count == 0 && !g.Void.On && g.Void.CharactersHidden == 0, "another zone: the tick forgets the characters unwritten");
    }
}
