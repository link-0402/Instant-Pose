using System.Runtime.InteropServices;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using LayerManager = FFXIVClientStructs.FFXIV.Client.LayoutEngine.Layer.LayerManager;
using SceneTerrain = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.Terrain;

namespace InstantPose.Game;

/// <summary>
/// The game calls behind <see cref="WorldVoid"/>, as the Bridge probe of 2026-12-14 made them (the vault's Environment Time Weather and
/// Lights, "Hiding the zone"). The instances are ClientStructs' <c>LayoutManager.InstancesByType</c> of <c>LayoutWorld.ActiveLayout</c> and
/// <c>GlobalLayout</c>, BG parts and VFX only, switched with <c>ILayoutInstance.SetActive</c> (vf63, a flag setter) and read by
/// <c>IsActive</c>; an address is written only right after it was read from those maps. The plates are each <c>TerrainManager.GfxTerrain</c>'s
/// of the active layout whose virtual table is <c>Scene.Terrain</c>'s (learned from its load in the terrain constructor, by signature, as the
/// probe checked it), counted by ClientStructs' <c>TerrainPlateCount</c> and <c>WaterPlateCount</c>; the arrays by raw offsets, which
/// ClientStructs keeps private and which were only checked offline and in the probe (this build): terrain plates +0xB0 and their culling
/// handles +0xC8, water plates +0xB8 and +0xD0. The vertical fog's (+0xC0, +0xD8) are left alone. The terrain's <c>ModelLoadPhase</c> isn't
/// checked: its loaded value isn't pinned (a plate in the arrays already has its bounds). A handle is 16 bytes, its plate at +8: a plate is used only while its handle
/// still points at it. A plate's bounds come from the game's own pure bounds function (one for terrain, one for water: <c>(plate, AABB* out)</c>)
/// and go to the culling manager through the game's bounds update <c>(handle, AABB*)</c>, which plate creation calls with the bounds unchanged;
/// the AABB is min x, y, z, pad, max x, y, z, pad, 16-byte aligned. Bounds that aren't finite, ordered and inside the zone are never submitted.
/// The three functions and the table are found by signature, scanned once on a worker thread (<see cref="Prepare"/>, or the Bridge's first
/// void call), each used only when it matches exactly once, never hooked; until every scan is done no plate is read.
/// <para>The layers are ClientStructs' <c>LayoutManager.Layers</c> of the same two layouts (<c>Layer.LayerManager</c>: <c>Id</c>, <c>Flags</c>
/// +0x1E, <c>Instances</c> keyed by <c>InstanceId</c>, the <c>InstancesByType</c> key &gt;&gt; 32; a shared group's children are listed
/// through their parent's id), measured live in Shirogane 2026-12-19: an instance's layer is the first of its layout that lists its id.</para>
/// <para>The grass (offline disassembly of this build, the manager and cells read live in Shirogane 2026-12-19): the global grass manager's
/// pointer, found through its load (<c>mov rdi, [rip+disp]</c>), used only while the manager's virtual table is the one this build has
/// (<see cref="GrassManagerTable"/>, no signature for it: another build's table leaves the grass unread, with <see cref="GrassProblem"/>). Two
/// sets of 0x159B0 bytes at +0x10, each with three arrays of 0x50-byte cells (16 at +0x68, 64 at +0x568, 1024 at +0x1968). A cell is used while
/// its state (+0) is 2 (loaded), its flags (+8) bit 0 (in use) is set and its instance count (+0x40, u16) isn't 0, with its culling handle
/// (+0x30) of type 6 (byte +2) pointing back at it (+8). Its bounds come from the grass's own pure bounds function and go through the grass's
/// own bounds update <c>(handle, AABB*, centre*)</c>, never the terrain's; the centre is the true bounds' middle (w 0), which places the grid
/// slot, kept on a sink.</para>
/// Framework thread only, but for the scans.
/// </summary>
internal sealed unsafe class VoidGame(Func<uint> territory, HookFactory hooks) : IVoidGame
{
    // Offline (game 2026.11.25.0000.0000, scanned 2026-12-14, the build the probe ran on): each unique. The plates' prologues differ in the model's offsets
    // (+0x30 / +0x168 terrain, +0x28 / +0x170 water). The bounds update is a five-thunk family of the culling manager (0x17EF880 to 0x17EF903),
    // so it is reached through its call in terrain plate creation (0x44FCD3, the terrain handles +0xC8 read right after), followed.
    private const string TerrainBoundsSignature = "48 83 EC 38 48 8B 41 30 4C 8B D2 0F 29 74 24 20 4C 8B C9 0F 29 7C 24 10 44 0F 29 04 24 4C 8B 80 68 01 00 00";
    private const string WaterBoundsSignature = "48 83 EC 38 48 8B 41 28 4C 8B D2 0F 29 74 24 20 4C 8B C9 0F 29 7C 24 10 44 0F 29 04 24 4C 8B 80 70 01 00 00";
    private const string HandleBoundsSignature = "E8 ?? ?? ?? ?? 48 8B 8B C8 00 00 00 48 8B 0C 0F";
    // The terrain constructor's load of its virtual table (lea rax, [rip+disp]; offline unique at 0x45678D, reaching 0x217ABC0, data.yml's
    // Client::Graphics::Scene::Terrain), followed by its stores to +0x90, +0xE1 and the table to [rbx].
    private const string TerrainTableSignature = "48 8D 05 ?? ?? ?? ?? 48 89 B3 90 00 00 00 48 8D 8B E1 00 00 00 48 89 03";
    // Offline (the same build, 2026-12-19): the grass manager pointer's load (its displacement at +3), the cell bounds function and the grass
    // bounds update (its own five-instruction thunk into the culling manager), each unique.
    private const string GrassManagerSignature = "48 8B 3D ?? ?? ?? ?? 48 85 FF 75 ?? 45 33 C0 33 D2 B9 A0 B3 02 00";
    private const string GrassBoundsSignature = "40 53 48 81 EC C0 00 00 00 48 8B 49 28 48 8B DA 0F 29 B4 24 B0 00 00 00";
    private const string GrassUpdateSignature = "4D 8B C8 4C 8B C2 48 8B D1 48 8B 0D ?? ?? ?? ?? E9";

    /// <summary>The offline offsets the signatures reach (the table's: the load's match); report only.</summary>
    public const long OfflineTerrainBounds = 0x28F3E0, OfflineWaterBounds = 0x2972C0, OfflineHandleBounds = 0x17EF8A0, OfflineTerrainTableLoad = 0x45678D;

    /// <summary>The terrain virtual table the offline load reaches, as a module offset; report only.</summary>
    public const long OfflineTerrainTable = 0x217ABC0;

    /// <summary>The grass scans' offline offsets (the manager's: its pointer's load) and the manager pointer that load reaches; report only.</summary>
    public const long OfflineGrassManagerLoad = 0x451684, OfflineGrassBounds = 0x2A1950, OfflineGrassUpdate = 0x17EF900, OfflineGrassManager = 0x290D4A8;

    /// <summary>The grass manager's virtual table in this build (offline 2026-12-19), as a module offset: a manager with another isn't read.</summary>
    public const long GrassManagerTable = 0x217B618;

    // The grass manager's two cell sets and each set's three cell arrays (offset in the set, cells).
    private const int GrassSets = 2, GrassSetSize = 0x159B0, GrassCellSize = 0x50;
    private static readonly (int Offset, int Count)[] GrassArrays = [(0x68, 16), (0x568, 64), (0x1968, 1024)];

    /// <summary>The height a sunk plate's bounds take, about 10 km below any zone (the probe's values, X and Z kept).</summary>
    public const float SunkMinY = -10001f, SunkMaxY = -10000f;

    /// <summary>A plate's bounds farther out than this are odd: never submitted.</summary>
    public const float MaxCoordinate = 20000f;

    /// <summary>More plates than this in one terrain is a count that isn't one: none are read.</summary>
    public const int MaxPlates = 4096;

    public const string Unavailable = "Hiding the ground and water isn't available, so only buildings and props hide.";

    public const string GrassUnavailable = "Hiding the grass isn't available, so the grass stays.";

    public const string GrassOtherTable = "The grass isn't the kind this version knows (a game update?), so the grass stays.";

    private readonly Lazy<SignatureScan> terrainScan = new(() => hooks.Scan(TerrainBoundsSignature));
    private readonly Lazy<SignatureScan> waterScan = new(() => hooks.Scan(WaterBoundsSignature));
    private readonly Lazy<SignatureScan> handleScan = new(() => hooks.Scan(HandleBoundsSignature));
    private readonly Lazy<SignatureScan> tableScan = new(() => hooks.Scan(TerrainTableSignature));
    private readonly Lazy<SignatureScan> grassManagerScan = new(() => hooks.Scan(GrassManagerSignature));
    private readonly Lazy<SignatureScan> grassBoundsScan = new(() => hooks.Scan(GrassBoundsSignature));
    private readonly Lazy<SignatureScan> grassUpdateScan = new(() => hooks.Scan(GrassUpdateSignature));
    private Task? scanning;
    // The last grass read found a manager whose virtual table isn't this build's.
    private bool grassOtherTable;

    /// <summary>The seven scans with the offline offsets they should reach; the first call scans (on whatever thread asks) or waits for the running ones.</summary>
    public IReadOnlyList<WorldScan> Scans =>
    [
        new("Terrain plate bounds", "offline 2026-12-14", [(nint)OfflineTerrainBounds], terrainScan.Value),
        new("Water plate bounds", "offline 2026-12-14", [(nint)OfflineWaterBounds], waterScan.Value),
        new("Culling handle bounds update", "offline 2026-12-14, its call in terrain plate creation", [(nint)OfflineHandleBounds], handleScan.Value),
        new("Terrain virtual table load", "offline 2026-12-14, the terrain constructor", [(nint)OfflineTerrainTableLoad], tableScan.Value),
        new("Grass manager pointer load", "offline 2026-12-19", [(nint)OfflineGrassManagerLoad], grassManagerScan.Value),
        new("Grass cell bounds", "offline 2026-12-19", [(nint)OfflineGrassBounds], grassBoundsScan.Value),
        new("Grass bounds update", "offline 2026-12-19", [(nint)OfflineGrassUpdate], grassUpdateScan.Value),
    ];

    public uint Territory => territory();

    /// <summary>The game module's base, for offsets in the report.</summary>
    public nint ModuleBase => hooks.ModuleBase;

    /// <summary>Starts the seven scans on a worker thread the first time; never waits.</summary>
    public void Prepare() => scanning ??= Task.Run(() =>
    {
        _ = terrainScan.Value;
        _ = waterScan.Value;
        _ = handleScan.Value;
        _ = tableScan.Value;
        _ = grassManagerScan.Value;
        _ = grassBoundsScan.Value;
        _ = grassUpdateScan.Value;
    });

    /// <summary>Whether the four plate scans have finished (by <see cref="Prepare"/> or the Bridge).</summary>
    private bool Scanned => terrainScan.IsValueCreated && waterScan.IsValueCreated && handleScan.IsValueCreated && tableScan.IsValueCreated;

    /// <summary>Whether the three grass scans have finished.</summary>
    private bool GrassScanned => grassManagerScan.IsValueCreated && grassBoundsScan.IsValueCreated && grassUpdateScan.IsValueCreated;

    public bool PlatesReady => Scanned && Usable(terrainScan.Value) && Usable(waterScan.Value) && Usable(handleScan.Value) && TerrainTable != 0;

    public string? PlateProblem => Scanned && !PlatesReady ? Unavailable : null;

    public bool GrassReady => GrassScanned && Usable(grassBoundsScan.Value) && Usable(grassUpdateScan.Value) && GrassManagerSlot != 0;

    public string? GrassProblem => GrassScanned && !GrassReady ? GrassUnavailable : grassOtherTable ? GrassOtherTable : null;

    private static bool Usable(SignatureScan scan) => scan.Matches == 1 && scan.Offset != null;

    /// <summary>
    /// The terrain virtual table: the address the constructor's <c>lea rax, [rip+disp]</c> loads (its displacement read at the match + 3), 0
    /// until the scan is done, when it didn't match once, or when the address falls outside the game module.
    /// </summary>
    public nint TerrainTable
    {
        get
        {
            if (terrainTable is { } known)
                return known;
            if (!tableScan.IsValueCreated)
                return 0;
            nint table = 0;
            if (Usable(tableScan.Value))
            {
                var load = hooks.ModuleBase + tableScan.Value.Offset!.Value;
                var found = load + 7 + *(int*)(load + 3);
                if (found >= hooks.ModuleBase && found < hooks.ModuleBase + hooks.ModuleSize)
                    table = found;
            }
            terrainTable = table;
            return table;
        }
    }

    private nint? terrainTable;

    /// <summary>
    /// Where the grass manager's pointer lives: the address the load <c>mov rdi, [rip+disp]</c> reads (its displacement at the match + 3), 0
    /// until the scan is done, when it didn't match once, or when the address falls outside the game module.
    /// </summary>
    public nint GrassManagerSlot
    {
        get
        {
            if (grassManagerSlot is { } known)
                return known;
            if (!grassManagerScan.IsValueCreated)
                return 0;
            nint slot = 0;
            if (Usable(grassManagerScan.Value))
            {
                var load = hooks.ModuleBase + grassManagerScan.Value.Offset!.Value;
                var found = load + 7 + *(int*)(load + 3);
                if (found >= hooks.ModuleBase && found + sizeof(nint) <= hooks.ModuleBase + hooks.ModuleSize)
                    slot = found;
            }
            grassManagerSlot = slot;
            return slot;
        }
    }

    private nint? grassManagerSlot;

    public IReadOnlyList<VoidInstance> ReadInstances()
    {
        var list = new List<VoidInstance>();
        var world = LayoutWorld.Instance();
        if (world == null)
            return list;
        var active = world->ActiveLayout;
        var global = world->GlobalLayout;
        AddInstances(active, list);
        if (global != active)
            AddInstances(global, list);
        return list;
    }

    private static void AddInstances(LayoutManager* layout, List<VoidInstance> list)
    {
        if (layout == null)
            return;
        foreach (var byType in layout->InstancesByType)
        {
            VoidKind kind;
            if (byType.Item1 == InstanceType.BgPart)
                kind = VoidKind.BgPart;
            else if (byType.Item1 == InstanceType.Vfx)
                kind = VoidKind.Vfx;
            else
                continue;
            var map = byType.Item2.Value;
            if (map == null)
                continue;
            foreach (var entry in *map)
            {
                var instance = entry.Item2.Value;
                if (instance != null)
                    list.Add(new VoidInstance((nint)instance, kind, entry.Item1, instance->IsActive, (nint)layout));
            }
        }
    }

    public void SetActive(nint address, bool active)
    {
        var instance = (ILayoutInstance*)address;
        // Switching an instance off takes its collision too, and indoors the floor is one: your character fell and the game ended GPose.
        var collides = !active && instance->IsColliderActive();
        instance->SetActive(active);
        if (collides)
            instance->SetColliderActive(true);
    }

    public VoidLayer? LayerOf(VoidInstance instance)
    {
        var world = LayoutWorld.Instance();
        var layout = (LayoutManager*)instance.Layout;
        // Only a layout read now: the active or the global one.
        if (world == null || layout == null || (layout != world->ActiveLayout && layout != world->GlobalLayout))
            return null;
        var id = (uint)(instance.Key >> 32);
        foreach (var entry in layout->Layers)
        {
            var layer = entry.Item2.Value;
            if (layer != null && layer->Instances.ContainsKey(id))
                return new VoidLayer((nint)layer, (nint)layout, layer->Id, layer->Flags);
        }
        return null;
    }

    public IReadOnlyList<VoidLayer> ReadLayers()
    {
        var list = new List<VoidLayer>();
        var world = LayoutWorld.Instance();
        if (world == null)
            return list;
        var active = world->ActiveLayout;
        var global = world->GlobalLayout;
        AddLayers(active, list);
        if (global != active)
            AddLayers(global, list);
        return list;
    }

    private static void AddLayers(LayoutManager* layout, List<VoidLayer> list)
    {
        if (layout == null)
            return;
        foreach (var entry in layout->Layers)
        {
            var layer = entry.Item2.Value;
            if (layer != null)
                list.Add(new VoidLayer((nint)layer, (nint)layout, layer->Id, layer->Flags));
        }
    }

    public void SetLayerFlags(nint address, byte flags) => ((LayerManager*)address)->Flags = flags;

    public IReadOnlyList<VoidPlate> ReadPlates()
    {
        var list = new List<VoidPlate>();
        var world = LayoutWorld.Instance();
        var layout = world == null ? null : world->ActiveLayout;
        if (layout == null || !PlatesReady)
            return list;
        foreach (var entry in layout->Terrains)
        {
            var manager = entry.Item2.Value;
            // Only a terrain draw object, as the probe checked it.
            if (manager == null || manager->GfxTerrain == null || *(nint*)manager->GfxTerrain != TerrainTable)
                continue;
            AddPlates(manager->GfxTerrain, VoidPlateKind.Terrain, list);
            AddPlates(manager->GfxTerrain, VoidPlateKind.Water, list);
        }
        return list;
    }

    private static void AddPlates(SceneTerrain* terrain, VoidPlateKind kind, List<VoidPlate> list)
    {
        var water = kind == VoidPlateKind.Water;
        var count = (long)(water ? terrain->WaterPlateCount : terrain->TerrainPlateCount);
        var plates = *(nint**)((byte*)terrain + (water ? 0xB8 : 0xB0));
        var handles = *(nint**)((byte*)terrain + (water ? 0xD0 : 0xC8));
        if (plates == null || handles == null || count <= 0 || count > MaxPlates)
            return;
        for (var index = 0; index < count; index++)
        {
            var plate = plates[index];
            var handle = handles[index];
            if (plate != 0 && handle != 0 && *(nint*)((byte*)handle + 8) == plate)
                list.Add(new VoidPlate(handle, plate, kind));
        }
    }

    public IReadOnlyList<VoidPlate> ReadGrass()
    {
        var list = new List<VoidPlate>();
        if (!GrassReady)
            return list;
        var manager = *(nint*)GrassManagerSlot;
        // No grass in the zone.
        if (manager == 0)
        {
            grassOtherTable = false;
            return list;
        }
        grassOtherTable = *(nint*)manager != hooks.ModuleBase + (nint)GrassManagerTable;
        if (grassOtherTable)
            return list;
        for (var set = 0; set < GrassSets; set++)
            foreach (var (offset, count) in GrassArrays)
                for (var index = 0; index < count; index++)
                {
                    var cell = manager + 0x10 + set * GrassSetSize + offset + index * GrassCellSize;
                    var handle = *(nint*)(cell + 0x30);
                    // Loaded first: a cell still loading may hold a handle already freed.
                    if (*(int*)cell == 2 && (*(byte*)(cell + 8) & 1) != 0 && *(ushort*)(cell + 0x40) != 0 && handle != 0 && *(byte*)(handle + 2) == 6
                        && Holds(cell, handle))
                        list.Add(new VoidPlate(handle, cell, VoidPlateKind.Grass));
                }
        return list;
    }

    /// <summary>Whether the grass cell is loaded (state 2) with this culling handle, the handle pointing back at it.</summary>
    private static bool Holds(nint cell, nint handle) => *(int*)cell == 2 && *(nint*)(cell + 0x30) == handle && *(nint*)(handle + 8) == cell;

    public bool SinkPlate(VoidPlate plate) => plate.Kind == VoidPlateKind.Grass ? SubmitGrass(plate, sink: true) : Submit(plate, sink: true);

    public bool RaisePlate(VoidPlate plate) => plate.Kind == VoidPlateKind.Grass ? SubmitGrass(plate, sink: false) : Submit(plate, sink: false);

    /// <summary>
    /// The grass cell's own bounds, checked, then submitted with their true centre through the grass's bounds update, as they are or moved below
    /// the zone. False when they are odd, a function is missing, or the cell isn't loaded with that handle any more.
    /// </summary>
    private bool SubmitGrass(VoidPlate cell, bool sink)
    {
        if (!GrassReady || !Holds(cell.Plate, cell.Handle))
            return false;
        // The bounds (min, pad, max, pad) and then the centre, each 16-byte aligned.
        var bounds = (float*)NativeMemory.AlignedAlloc(48, 16);
        try
        {
            for (var index = 0; index < 12; index++)
                bounds[index] = 0;
            ((delegate* unmanaged<nint, float*, float*>)(hooks.ModuleBase + grassBoundsScan.Value.Offset!.Value))(cell.Plate, bounds);
            if (!Sane(bounds))
                return false;
            var centre = bounds + 8;
            for (var axis = 0; axis < 3; axis++)
                centre[axis] = (bounds[axis] + bounds[axis + 4]) * 0.5f;
            centre[3] = 0;
            if (sink)
            {
                bounds[1] = SunkMinY;
                bounds[5] = SunkMaxY;
            }
            bounds[3] = 0;
            bounds[7] = 0;
            ((delegate* unmanaged<nint, float*, float*, void>)(hooks.ModuleBase + grassUpdateScan.Value.Offset!.Value))(cell.Handle, bounds, centre);
            return true;
        }
        finally
        {
            NativeMemory.AlignedFree(bounds);
        }
    }

    /// <summary>The plate's own bounds, checked, then submitted as they are or moved below the zone. False when they are odd or a function is missing.</summary>
    private bool Submit(VoidPlate plate, bool sink)
    {
        if (!PlatesReady || *(nint*)((byte*)plate.Handle + 8) != plate.Plate)
            return false;
        var bounds = (float*)NativeMemory.AlignedAlloc(32, 16);
        try
        {
            for (var index = 0; index < 8; index++)
                bounds[index] = 0;
            var function = plate.Kind == VoidPlateKind.Water ? waterScan.Value.Offset!.Value : terrainScan.Value.Offset!.Value;
            ((delegate* unmanaged<nint, float*, float*>)(hooks.ModuleBase + function))(plate.Plate, bounds);
            if (!Sane(bounds))
                return false;
            if (sink)
            {
                bounds[1] = SunkMinY;
                bounds[5] = SunkMaxY;
            }
            bounds[3] = 0;
            bounds[7] = 0;
            ((delegate* unmanaged<nint, float*, void>)(hooks.ModuleBase + handleScan.Value.Offset!.Value))(plate.Handle, bounds);
            return true;
        }
        finally
        {
            NativeMemory.AlignedFree(bounds);
        }
    }

    /// <summary>Min x, y, z at 0 to 2 and max at 4 to 6: each finite and inside <see cref="MaxCoordinate"/>, min not above max.</summary>
    private static bool Sane(float* bounds)
    {
        for (var axis = 0; axis < 3; axis++)
        {
            float min = bounds[axis], max = bounds[axis + 4];
            if (!float.IsFinite(min) || !float.IsFinite(max) || Math.Abs(min) >= MaxCoordinate || Math.Abs(max) >= MaxCoordinate || min > max)
                return false;
        }
        return true;
    }
}
