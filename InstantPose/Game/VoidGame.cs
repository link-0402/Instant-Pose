using System.Runtime.InteropServices;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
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
/// void call), each used only when it matches exactly once, never hooked; until every scan is done no plate is read. Framework thread only,
/// but for the scans.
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

    /// <summary>The offline offsets the signatures reach (the table's: the load's match); report only.</summary>
    public const long OfflineTerrainBounds = 0x28F3E0, OfflineWaterBounds = 0x2972C0, OfflineHandleBounds = 0x17EF8A0, OfflineTerrainTableLoad = 0x45678D;

    /// <summary>The terrain virtual table the offline load reaches, as a module offset; report only.</summary>
    public const long OfflineTerrainTable = 0x217ABC0;

    /// <summary>The height a sunk plate's bounds take, about 10 km below any zone (the probe's values, X and Z kept).</summary>
    public const float SunkMinY = -10001f, SunkMaxY = -10000f;

    /// <summary>A plate's bounds farther out than this are odd: never submitted.</summary>
    public const float MaxCoordinate = 20000f;

    /// <summary>More plates than this in one terrain is a count that isn't one: none are read.</summary>
    public const int MaxPlates = 4096;

    public const string Unavailable = "Hiding the ground and water isn't available, so only buildings and props hide.";

    private readonly Lazy<SignatureScan> terrainScan = new(() => hooks.Scan(TerrainBoundsSignature));
    private readonly Lazy<SignatureScan> waterScan = new(() => hooks.Scan(WaterBoundsSignature));
    private readonly Lazy<SignatureScan> handleScan = new(() => hooks.Scan(HandleBoundsSignature));
    private readonly Lazy<SignatureScan> tableScan = new(() => hooks.Scan(TerrainTableSignature));
    private Task? scanning;

    /// <summary>The four scans with the offline offsets they should reach; the first call scans (on whatever thread asks) or waits for the running ones.</summary>
    public IReadOnlyList<WorldScan> Scans =>
    [
        new("Terrain plate bounds", "offline 2026-12-14", [(nint)OfflineTerrainBounds], terrainScan.Value),
        new("Water plate bounds", "offline 2026-12-14", [(nint)OfflineWaterBounds], waterScan.Value),
        new("Culling handle bounds update", "offline 2026-12-14, its call in terrain plate creation", [(nint)OfflineHandleBounds], handleScan.Value),
        new("Terrain virtual table load", "offline 2026-12-14, the terrain constructor", [(nint)OfflineTerrainTableLoad], tableScan.Value),
    ];

    public uint Territory => territory();

    /// <summary>The game module's base, for offsets in the report.</summary>
    public nint ModuleBase => hooks.ModuleBase;

    /// <summary>Starts the four scans on a worker thread the first time; never waits.</summary>
    public void Prepare() => scanning ??= Task.Run(() =>
    {
        _ = terrainScan.Value;
        _ = waterScan.Value;
        _ = handleScan.Value;
        _ = tableScan.Value;
    });

    /// <summary>Whether all four scans have finished (by <see cref="Prepare"/> or the Bridge).</summary>
    private bool Scanned => terrainScan.IsValueCreated && waterScan.IsValueCreated && handleScan.IsValueCreated && tableScan.IsValueCreated;

    public bool PlatesReady => Scanned && Usable(terrainScan.Value) && Usable(waterScan.Value) && Usable(handleScan.Value) && TerrainTable != 0;

    public string? PlateProblem => Scanned && !PlatesReady ? Unavailable : null;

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
                    list.Add(new VoidInstance((nint)instance, kind, entry.Item1, instance->IsActive));
            }
        }
    }

    public void SetActive(nint address, bool active) => ((ILayoutInstance*)address)->SetActive(active);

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

    public bool SinkPlate(VoidPlate plate) => Submit(plate, sink: true);

    public bool RaisePlate(VoidPlate plate) => Submit(plate, sink: false);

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
