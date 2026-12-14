using System.Numerics;
using System.Text;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Group;
using LayoutTransform = FFXIVClientStructs.FFXIV.Client.LayoutEngine.Transform;

namespace InstantPose.Game;

/// <summary>
/// The game calls behind <see cref="WorldStage"/>, as the Bridge stage spikes of 2026-12-14 made them (the vault's Duty Scene Rebuild):
/// <list type="bullet">
/// <item>A shared group is the game's own create from an <c>.sgb</c> path, Brio's (<c>SGLService.cs</c>, GPL-3.0), called
/// <c>(-1, 0, &amp;transform, path, null, 1, 0, 0xC, 0, 0)</c> and placed with <c>SetTransformImpl</c>; it is undone with <c>Deinit</c> then
/// the game's destroy <c>(&amp;group, 0)</c>, as Brio's furniture does. Its timeline is played by the game's <c>(group, slot, 0)</c> and stopped by
/// <c>(group, slot)</c>; its instances are its <c>ChildNodeContainer</c>'s, nested groups' walked too (four levels at most).</item>
/// <item>A model is <c>BgObject.Create(path, "", null)</c> with its transform written; once its resource has loaded the transform is written
/// again and the scene told (<c>NotifyTransformChanged</c>); it is undone with <c>CleanupRender</c> then <c>Dtor(1)</c>.</item>
/// <item>A VFX is the game's <c>VfxObject</c> create <c>(path, "Client.System.Scheduler.Instance.VfxObject")</c> (VFXEditor's and Brio's static
/// VFX pool), its transform and layout fade written (near end +0x280, near start +0x284, far start +0x288, far end +0x290), the scene told,
/// run by the game's <c>(vfx, 0, -1)</c> and told again; undone like a model.</item>
/// </list>
/// An address is touched only while this game made it and hasn't destroyed it, its first word (read through <c>ReadProcessMemory</c>) is still
/// the virtual table it had at the create and, for a group, its <c>Layout</c> is still <c>LayoutWorld.GlobalLayout</c> (a root group made
/// here is in no layout map, only its children are); for a model or a
/// VFX, the world's child ring still holds it (read into a set once per <see cref="RereadWorld"/>, not once per check), and a model still holds the resource handle it had (the spike's <c>BgOk</c>). The six functions are found by
/// signature, scanned once on a worker thread (<see cref="Prepare"/>, or the Bridge's first stage call), each used only when it matches exactly
/// once, never hooked. Framework thread only, but for the scans.
/// </summary>
internal sealed unsafe class StageGame(HookFactory hooks, IObjectTable objects) : IStageGame
{
    // Offline (game 2026.11.25.0000.0000, scanned 2026-12-14): each unique. The group create and the VFX create and run are reached through a
    // call (0x854B7A, 0x72A937, 0x8CEDCD), followed.
    private const string GroupCreateSignature = "E8 ?? ?? ?? ?? 48 89 04 ?? C6 44";
    private const string GroupDestroySignature = "48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 20 48 8B 19 48 8B F9 48 8B F2";
    private const string PlayTimelineSignature = "48 89 5C 24 10 48 89 6C 24 18 57 48 83 EC 20 8B FA 41 8B E8";
    private const string StopTimelineSignature = "48 83 EC 28 4C 8B C1 83 FA 10";
    private const string VfxCreateSignature = "E8 ?? ?? ?? ?? F3 0F 10 35 ?? ?? ?? ?? 48 89 43 08";
    private const string VfxRunSignature = "E8 ?? ?? ?? ?? B0 02 EB 02";

    /// <summary>The offline offsets the signatures reach; report only.</summary>
    public const long OfflineGroupCreate = 0x799BA0, OfflineGroupDestroy = 0x799DB0, OfflinePlayTimeline = 0x707920, OfflineStopTimeline = 0x707A20,
        OfflineVfxCreate = 0x79A150, OfflineVfxRun = 0x45DE30;

    /// <summary>The VFX pool name the static VFX are made in.</summary>
    private const string VfxPool = "Client.System.Scheduler.Instance.VfxObject";

    // A guard on the world's child ring walk, far past any scene's size; and on a group's nesting and instance count.
    private const int MaxWorldChildren = 1 << 16;
    private const int MaxDepth = 4;
    private const int MaxInstances = 1 << 14;

    private readonly Lazy<SignatureScan> groupCreateScan = new(() => hooks.Scan(GroupCreateSignature));
    private readonly Lazy<SignatureScan> groupDestroyScan = new(() => hooks.Scan(GroupDestroySignature));
    private readonly Lazy<SignatureScan> playScan = new(() => hooks.Scan(PlayTimelineSignature));
    private readonly Lazy<SignatureScan> stopScan = new(() => hooks.Scan(StopTimelineSignature));
    private readonly Lazy<SignatureScan> vfxCreateScan = new(() => hooks.Scan(VfxCreateSignature));
    private readonly Lazy<SignatureScan> vfxRunScan = new(() => hooks.Scan(VfxRunSignature));
    private Task? scanning;

    // Each object this game made, by address, with the virtual table it had at the create.
    private readonly Dictionary<nint, nint> groups = [];
    private readonly Dictionary<nint, nint> scene = [];
    // Each model's resource handle at the create.
    private readonly Dictionary<nint, nint> modelHandles = [];
    // The world's child ring as last read (null: read again at the next check).
    private HashSet<nint>? worldChildren;
    // Whether that read stopped at MaxWorldChildren before the ring closed.
    private bool worldCapped;

    /// <summary>The six scans with the offline offsets they should reach; the first call scans (on whatever thread asks) or waits for the running ones.</summary>
    public IReadOnlyList<WorldScan> Scans =>
    [
        new("Shared group create", "offline 2026-12-14, Brio's SGLService, its call followed", [(nint)OfflineGroupCreate], groupCreateScan.Value),
        new("Shared group destroy", "offline 2026-12-14, Brio's SGLService", [(nint)OfflineGroupDestroy], groupDestroyScan.Value),
        new("Shared group play timeline", "offline 2026-12-14", [(nint)OfflinePlayTimeline], playScan.Value),
        new("Shared group stop timeline", "offline 2026-12-14", [(nint)OfflineStopTimeline], stopScan.Value),
        new("VFX object create", "offline 2026-12-14, its call followed", [(nint)OfflineVfxCreate], vfxCreateScan.Value),
        new("VFX object run", "offline 2026-12-14, its call followed", [(nint)OfflineVfxRun], vfxRunScan.Value),
    ];

    /// <summary>The game module's base, for offsets in the report.</summary>
    public nint ModuleBase => hooks.ModuleBase;

    public void Prepare() => scanning ??= Task.Run(() =>
    {
        _ = groupCreateScan.Value;
        _ = groupDestroyScan.Value;
        _ = playScan.Value;
        _ = stopScan.Value;
        _ = vfxCreateScan.Value;
        _ = vfxRunScan.Value;
    });

    private bool Scanned => groupCreateScan.IsValueCreated && groupDestroyScan.IsValueCreated && playScan.IsValueCreated && stopScan.IsValueCreated
        && vfxCreateScan.IsValueCreated && vfxRunScan.IsValueCreated;

    public bool Ready => Scanned && Usable(groupCreateScan.Value) && Usable(groupDestroyScan.Value) && Usable(playScan.Value) && Usable(stopScan.Value)
        && Usable(vfxCreateScan.Value) && Usable(vfxRunScan.Value);

    public string? Problem => Scanned && !Ready
        ? $"A stage function wasn't found once: {string.Join(", ", Scans.Where(scan => !Usable(scan.Scan)).Select(scan => scan.Name))}."
        : null;

    private static bool Usable(SignatureScan scan) => scan.Matches == 1 && scan.Offset != null;

    private nint Function(Lazy<SignatureScan> scan) =>
        Ready ? hooks.ModuleBase + scan.Value.Offset!.Value : throw new InvalidOperationException("the stage's functions aren't ready");

    /// <summary>The GPose target's object index, or -1 without one.</summary>
    public int GPoseTargetIndex
    {
        get
        {
            var targets = TargetSystem.Instance();
            var actor = targets == null ? null : targets->GPoseTarget;
            return actor == null ? -1 : actor->ObjectIndex;
        }
    }

    /// <summary>
    /// The actor's position at the object index: its draw object's (where Instant Pose moves actors), its game object's without one. Null when
    /// the index holds no actor.
    /// </summary>
    public Vector3? Position(int objectIndex)
    {
        var actor = (GameObject*)objects.GetObjectAddress(objectIndex);
        if (actor == null)
            return null;
        return actor->DrawObject != null ? actor->DrawObject->Object.Position : actor->Position;
    }

    public nint CreateGroup(string path, StageTransform transform)
    {
        var create = (delegate* unmanaged<short, uint, LayoutTransform*, byte*, byte*, byte, uint, int, nint, nint, SharedGroupLayoutInstance*>)Function(groupCreateScan);
        var place = Layout(transform);
        var bytes = Encoding.UTF8.GetBytes(path + "\0");
        SharedGroupLayoutInstance* group;
        fixed (byte* file = bytes)
            group = create(-1, 0, &place, file, null, 1, 0, 0xC, 0, 0);
        if (group == null)
            return 0;
        groups[(nint)group] = *(nint*)group;
        group->SetTransformImpl(&place);
        return (nint)group;
    }

    /// <summary>
    /// Made here, its first word (read safely) still the virtual table it had, and its <c>Layout</c> still <c>LayoutWorld.GlobalLayout</c>.
    /// A natively created root group is never listed in the layouts' <c>InstancesByType</c> maps (live probe 2026-12-14: only its children
    /// are), so it is tracked by its layout, not by a map. The zone is the stage's to check.
    /// </summary>
    public bool GroupAlive(nint group) => groups.TryGetValue(group, out var table) && LightGame.FirstWord(group) == table && InGlobalLayout(group);

    /// <summary>Whether the group's <c>Layout</c> field is the non-null <c>GlobalLayout</c>; read only once its virtual table checked out.</summary>
    private static bool InGlobalLayout(nint group)
    {
        var world = LayoutWorld.Instance();
        var global = world == null ? null : world->GlobalLayout;
        return global != null && ((SharedGroupLayoutInstance*)group)->Layout == global;
    }

    /// <summary>Whether the group's virtual table is still its own and its <c>Layout</c> is <c>GlobalLayout</c> (the Bridge's report).</summary>
    public bool GroupInGlobalLayout(nint group) =>
        groups.TryGetValue(group, out var table) && LightGame.FirstWord(group) == table && InGlobalLayout(group);

    public bool GroupLoaded(nint group)
    {
        if (!GroupAlive(group))
            return false;
        var shared = (SharedGroupLayoutInstance*)group;
        return shared->IsPrimaryLoaded() && shared->TimeLineContainer.Instances.LongCount > 0;
    }

    /// <summary>The group's file loaded, and each nested group's in it (as deep as <see cref="AddInstances"/> walks), so its children are all there.</summary>
    public bool GroupFileLoaded(nint group)
    {
        var count = 0;
        return GroupAlive(group) && FileLoaded((SharedGroupLayoutInstance*)group, 0, ref count);
    }

    private static bool FileLoaded(SharedGroupLayoutInstance* group, int depth, ref int count)
    {
        if (!group->IsPrimaryLoaded())
            return false;
        if (depth + 1 >= MaxDepth)
            return true;
        foreach (var child in group->Instances.Instances)
        {
            if (count++ >= MaxInstances)
                return true;
            var node = child.Value;
            if (node == null || node->Instance == null)
                continue;
            var instance = node->Instance;
            if (instance->Id.Type == InstanceType.SharedGroup && !FileLoaded((SharedGroupLayoutInstance*)instance, depth + 1, ref count))
                return false;
        }
        return true;
    }

    public bool PlayTimeline(nint group, uint slot) =>
        GroupAlive(group) && ((delegate* unmanaged<nint, uint, uint, byte>)Function(playScan))(group, slot, 0) != 0;

    public void StopTimeline(nint group, uint slot)
    {
        if (GroupAlive(group))
            ((delegate* unmanaged<nint, uint, byte>)Function(stopScan))(group, slot);
    }

    public void AddInstances(nint group, ISet<nint> into)
    {
        var count = 0;
        if (GroupAlive(group))
            AddInstances((SharedGroupLayoutInstance*)group, into, 0, ref count);
    }

    /// <summary>The group's instances into the set, nested groups' too; the guard counts this group's, so a large stage's later groups still get theirs.</summary>
    private static void AddInstances(SharedGroupLayoutInstance* group, ISet<nint> into, int depth, ref int count)
    {
        foreach (var child in group->Instances.Instances)
        {
            if (count >= MaxInstances)
                return;
            var node = child.Value;
            if (node == null || node->Instance == null)
                continue;
            var instance = node->Instance;
            if (!into.Add((nint)instance))
                continue;
            count++;
            if (instance->Id.Type == InstanceType.SharedGroup && depth + 1 < MaxDepth)
                AddInstances((SharedGroupLayoutInstance*)instance, into, depth + 1, ref count);
        }
    }

    public void DestroyGroup(nint group)
    {
        if (!GroupAlive(group))
            return;
        var destroy = (delegate* unmanaged<SharedGroupLayoutInstance**, nint, void>)Function(groupDestroyScan);
        groups.Remove(group);
        var shared = (SharedGroupLayoutInstance*)group;
        shared->Deinit();
        destroy(&shared, 0);
    }

    public nint CreateModel(string path, StageTransform transform)
    {
        var model = BgObject.Create(path, "", null);
        if (model == null)
            return 0;
        scene[(nint)model] = *(nint*)model;
        worldChildren?.Add((nint)model);
        modelHandles[(nint)model] = (nint)model->ModelResourceHandle;
        Write((DrawObject*)model, transform);
        return (nint)model;
    }

    /// <summary>The spike's check (<c>BgOk</c>): alive as a scene object, and still holding the model resource it had at the create.</summary>
    public bool ModelAlive(nint model) =>
        modelHandles.TryGetValue(model, out var handle) && Alive(model) && (nint)((BgObject*)model)->ModelResourceHandle == handle;

    public int ModelLoadState(nint model)
    {
        if (!ModelAlive(model))
            return -1;
        var handle = ((BgObject*)model)->ModelResourceHandle;
        return handle == null ? -1 : handle->LoadState;
    }

    public void PlaceModel(nint model, StageTransform transform)
    {
        if (!ModelAlive(model))
            return;
        Write((DrawObject*)model, transform);
        ((DrawObject*)model)->NotifyTransformChanged();
    }

    public void DestroyModel(nint model)
    {
        if (!ModelAlive(model))
            return;
        modelHandles.Remove(model);
        Free(model);
    }

    public nint CreateVfx(string path, StageTransform transform, float[] fade)
    {
        var create = (delegate* unmanaged<byte*, byte*, nint>)Function(vfxCreateScan);
        var run = (delegate* unmanaged<nint, float, int, nint>)Function(vfxRunScan);
        var file = Encoding.UTF8.GetBytes(path + "\0");
        var pool = Encoding.UTF8.GetBytes(VfxPool + "\0");
        nint vfx;
        fixed (byte* filePointer = file)
        fixed (byte* poolPointer = pool)
            vfx = create(filePointer, poolPointer);
        if (vfx == 0)
            return 0;
        scene[vfx] = *(nint*)vfx;
        worldChildren?.Add(vfx);
        var drawObject = (DrawObject*)vfx;
        Write(drawObject, transform);
        if (fade.Length == 4)
        {
            var fades = (float*)((byte*)vfx + 0x280);
            fades[0] = fade[0];
            fades[1] = fade[1];
            fades[2] = fade[2];
            fades[4] = fade[3];
        }
        drawObject->NotifyTransformChanged();
        run(vfx, 0f, -1);
        drawObject->NotifyTransformChanged();
        return vfx;
    }

    public bool VfxAlive(nint vfx) => Alive(vfx);

    public void DestroyVfx(nint vfx) => Free(vfx);

    public void RereadWorld() => worldChildren = null;

    public bool WorldCapped
    {
        get
        {
            worldChildren ??= ReadWorld();
            return worldCapped;
        }
    }

    /// <summary>
    /// Whether this game made the scene object, the world's child ring still holds it (or the ring was read only up to its cap, so it may lie
    /// past it: unknown, not gone) and its virtual table is the one it had.
    /// </summary>
    private bool Alive(nint address) => scene.TryGetValue(address, out var table) && (InWorld(address) || worldCapped) && LightGame.FirstWord(address) == table;

    private void Free(nint address)
    {
        if (!Alive(address))
            return;
        scene.Remove(address);
        worldChildren?.Remove(address);
        var drawObject = (DrawObject*)address;
        drawObject->CleanupRender();
        drawObject->Dtor(1);
    }

    /// <summary>
    /// Whether the world's child ring holds the address, as read once since the last <see cref="RereadWorld"/> (what this game made since is
    /// added, what it freed taken out); the virtual table check after it still guards an object freed by the game meanwhile.
    /// </summary>
    private bool InWorld(nint address) => (worldChildren ??= ReadWorld()).Contains(address);

    /// <summary>The world's child ring into a set, up to <see cref="MaxWorldChildren"/>; <see cref="worldCapped"/> says whether it stopped there.</summary>
    private HashSet<nint> ReadWorld()
    {
        var children = new HashSet<nint>();
        worldCapped = false;
        var world = World.Instance();
        if (world == null)
            return children;
        var first = world->ChildObject;
        var cursor = first;
        while (cursor != null)
        {
            if (children.Count >= MaxWorldChildren)
            {
                worldCapped = true;
                break;
            }
            children.Add((nint)cursor);
            cursor = cursor->NextSiblingObject;
            if (cursor == first)
                break;
        }
        return children;
    }

    private static void Write(DrawObject* drawObject, StageTransform transform)
    {
        drawObject->Object.Position = transform.Position;
        drawObject->Object.Rotation = transform.Rotation;
        drawObject->Object.Scale = transform.Scale;
    }

    private static LayoutTransform Layout(StageTransform transform) =>
        new() { Translation = transform.Position, Rotation = transform.Rotation, Scale = transform.Scale };
}
