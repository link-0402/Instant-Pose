using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.System.Resource.Handle;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using InteropGenerator.Runtime;
using CsLightFalloffType = FFXIVClientStructs.FFXIV.Client.Graphics.Render.LightFalloffType;
using CsLightFlags = FFXIVClientStructs.FFXIV.Client.Graphics.Render.LightFlags;
using CsLightShape = FFXIVClientStructs.FFXIV.Client.Graphics.Render.LightShape;
using CsTransform = FFXIVClientStructs.FFXIV.Client.Graphics.Transform;
using SceneLight = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.Light;
using SceneObject = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.Object;
using SceneObjectType = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.ObjectType;
using SceneWorld = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.World;

namespace InstantPose.Game;

/// <summary>
/// The game calls behind <see cref="LightList"/>: a light made with ClientStructs' <c>Scene.Light.Create(shape, null, null)</c> (the function
/// Brio's <c>Game/World/LightingService.cs</c> calls, GPL-3.0; no signature of ours), its render light pointed at the scene light's transform
/// and given its values (Brio's <c>SpawnGameLight</c>), edited by writing ClientStructs' <c>Render.Light</c> fields and then the light's own
/// <c>UpdateCulling</c> and <c>UpdateMaterials</c> (vtable slots 6 and 11, the two functions Ktisis's <c>Scene/Modules/Lights/LightModule.cs</c>
/// calls by signature), turned off and on by the draw object's <c>IsVisible</c> (Ktisis's <c>Scene/Entities/World/LightEntity.cs</c>), destroyed
/// by <c>CleanupRender</c> then <c>Dtor(1)</c> (Brio's <c>Interop/BrioLight.cs</c>). GPose's camera lights are
/// the three pointers at <c>EventGPoseController</c>+0xE0 (Brio's <c>Interop/BrioEventGPoseController.cs</c>, Ktisis's
/// <c>Structs/GPose/GPoseState.cs</c>; not in ClientStructs), read once a tick, never hooked; one is turned off by ClientStructs'
/// <c>DisableCameraLight</c> or the toggle Brio calls (its signature, scanned on first use and called, never hooked). ClientStructs has no
/// static virtual table for a light, so the light virtual table is learned from the first light this game makes (offline 0x2179808, for the
/// report only), or from the world walk when no light has been made yet; until then no camera light pointer is followed. Every address, ours
/// or a slot's or a world light's, is touched only while its first word is that
/// table, read through <c>ReadProcessMemory</c> so an address that no longer maps reads as nothing (the vault's Safe Memory Reads); one that
/// fails is stale. The world walk (P6.6a) is Ktisis's (<c>Services/Game/WorldService.cs</c> and <c>Structs/Objects/WorldObject.cs</c>,
/// GPL-3.0, after ffxiv-pathfinder): <c>World</c>'s child ring and each child's, recursively, keeping objects whose
/// <c>GetObjectType()</c> is a light; here it runs only on demand, never each frame, without <c>World</c>'s own siblings, bounded by count and
/// depth, each object's first word read safely before anything else of it, and a world light is shown or hidden only by its visibility
/// (<see cref="SetWorldVisible"/>), never edited in place. Ktisis's <c>ObjectFlags |= 2</c>
/// on a new light (<c>LightSpawner.cs</c>:78) is behind <see cref="SetKtisisObjectFlag"/>, off. Never writes <c>GroupPoseModule</c>, GPose's
/// own saved light settings; it only reads <c>HasChanges</c> and <c>IsSavePending</c> for the report. A light's texture (P9.7, Ktisis's
/// <c>Scene/Modules/Lights/LightModule.cs</c> <c>UpdateSceneLightTexture</c>, GPL-3.0) is set through the game's scene light texture setter
/// and the path's resource category, by Ktisis's two signatures (each scanned once, called only when it matches exactly once, never hooked);
/// the setter loads in the background and never lets an old texture go, so <see cref="SetTexture"/> refuses a light still holding one and
/// <see cref="ClearTexture"/> lets go of both handles (ClientStructs' <c>Scene.Light.ProjectedTexture</c> remark). Framework thread only.
/// </summary>
internal sealed unsafe partial class LightGame(Func<bool> gposing, Func<bool> unloading, Func<FreePose?> cameraPose, Func<Vector3?> subject,
    Func<string, bool> fileExists, HookFactory hooks, IPluginLog log) : ILightGame
{
    /// <summary>The camera light pointers' place in <c>EventGPoseController</c>: three, eight bytes apart.</summary>
    public const int CameraSlotsOffset = 0xE0;

    /// <summary>The light virtual table the offline disassembly of 2026-12-04 found (the constructor 0x422C40 writes it), as a module offset; report only.</summary>
    public const long OfflineVirtualTable = 0x2179808;

    /// <summary>The bit Ktisis ORs into a new light's <c>ObjectFlags</c>.</summary>
    public const ulong KtisisObjectFlag = 2;

    /// <summary>Whether a new light gets <see cref="KtisisObjectFlag"/>. Off until p6-map open check 9 says what it does.</summary>
    public static readonly bool SetKtisisObjectFlag = false;

    /// <summary>The world walk's bounds: objects looked at, and levels below <c>World</c> (its children are level 1).</summary>
    public const int MaxWalkObjects = 1 << 16;
    public const int MaxWalkDepth = 8;

    // Brio's toggle (LightingService.cs:89), Ktisis's hook signature with two more bytes (LightModule.cs:199). Offline: unique, +0xB0D180. It
    // tears a light down inline when the slot holds one, else tail-calls EnableCameraLight.
    private const string ToggleSignature = "48 83 EC 28 4C 8B C1 83 FA 03 ?? ?? 8B C2";

    // Ktisis's (LightModule.cs:162 and :166); Brio's reach the same functions. Offline (7.58.1.9524), each unique: the scene light's texture
    // setter, bool (Light*, ResourceCategory*, const char* path), which loads through ResourceHandle.GetExplicitAsync, keeps the handle at +0x98
    // and marks the state loading; and a path's resource category, uint* (uint* out, const char* path).
    private const string TextureSignature = "40 53 48 83 EC ?? 48 8B D9 C7 44 24 ?? ?? ?? ?? ?? 33 C9";
    private const string CategorySignature = "40 53 48 83 EC ?? ?? ?? ?? ?? 4C 8B CA 0F BE 42";

    /// <summary>The offline offsets the two texture signatures reach; report only.</summary>
    public const long OfflineTextureSetter = 0x422DC0, OfflineTextureCategory = 0x2FE880;

    // Each light this game made and hasn't destroyed.
    private readonly HashSet<nint> made = [];
    private readonly Lazy<SignatureScan> toggleScan = new(() => hooks.Scan(ToggleSignature));
    private readonly Lazy<SignatureScan> textureScan = new(() => hooks.Scan(TextureSignature));
    private readonly Lazy<SignatureScan> categoryScan = new(() => hooks.Scan(CategorySignature));

    /// <summary>
    /// Whether a texture set calls the light's <c>UpdateRender</c> (vtable slot 4, which hands a loaded texture to the render light) once,
    /// right after, while the texture is still loading (Brio's, after its setter); the light list then calls it each tick until the texture
    /// has loaded (<c>LightList.PollGobos</c>). Whether the game runs it on a light made here by itself is a P9.7 in-game check; the Bridge can
    /// switch both off for one light to find out.
    /// </summary>
    public bool UpdateRenderAfterTexture { get; set; } = true;

    /// <summary>The texture setter's scan; the first call scans, on whatever thread asks.</summary>
    public SignatureScan TextureScan => textureScan.Value;

    /// <summary>The path category's scan; the first call scans, on whatever thread asks.</summary>
    public SignatureScan CategoryScan => categoryScan.Value;

    public bool InGPose => gposing();

    public bool Unloading => unloading();

    public FreePose? CameraPose => cameraPose();

    public Vector3? Subject => subject();

    /// <summary>The light virtual table, learned from the first light this game made or a world walk; 0 until then.</summary>
    public nint VirtualTable { get; private set; }

    /// <summary>
    /// Whether <see cref="VirtualTable"/> came from a world walk rather than a light this game made. A light made later is the authority: if
    /// its table differs, it replaces the walk's.
    /// </summary>
    public bool VirtualTableFromWalk { get; private set; }

    /// <summary>The game module's base, for offsets in the report.</summary>
    public nint ModuleBase => hooks.ModuleBase;

    /// <summary>The toggle's scan; the first call scans (a pass over the game's code), on whatever thread asks.</summary>
    public SignatureScan ToggleScan => toggleScan.Value;

    /// <summary>Whether this game made the address and hasn't destroyed it.</summary>
    public bool Made(nint address) => made.Contains(address);

    /// <summary>Whether the address holds a scene light: its first word, read safely, is the learned light virtual table.</summary>
    public bool IsLight(nint address) => VirtualTable != 0 && address != 0 && FirstWord(address) == VirtualTable;

    public (nint Address, string? Problem) Create(LightValues values, LightFields fields)
    {
        if (!LightDefaults.Spawnable(values.LightShape))
            return (0, LightDefaults.ShapeRefused(values.LightShape));
        if (SceneLight.Addresses.Create.Value == 0)
            return (0, "Couldn't create the light: the game function for it wasn't found.");
        var light = SceneLight.Create((CsLightShape)values.LightShape, default(CStringPointer), null);
        if (light == null)
            return (0, "Couldn't create the light.");
        var address = (nint)light;
        // A light the game just handed over: its typed pointer is read directly.
        var table = *(nint*)light;
        if (VirtualTable == 0)
        {
            VirtualTable = table;
            log.Information($"Learned the light virtual table from the first light made: +0x{table - hooks.ModuleBase:X} (offline +0x{OfflineVirtualTable:X}).");
        }
        else if (table != VirtualTable && VirtualTableFromWalk)
        {
            log.Warning($"A light made has the virtual table +0x{table - hooks.ModuleBase:X}, not the world walk's +0x{VirtualTable - hooks.ModuleBase:X}: "
                + "the made light's is taken, so world lights with the walk's are no longer followed.");
            VirtualTable = table;
            VirtualTableFromWalk = false;
        }
        else if (table != VirtualTable)
        {
            log.Warning($"A new light's virtual table +0x{table - hooks.ModuleBase:X} isn't the one learned, +0x{VirtualTable - hooks.ModuleBase:X}; freed.");
            Free(light);
            return (0, "The game created an unexpected kind of light, so it was removed.");
        }
        made.Add(address);
        try
        {
            if (light->RenderLight == null)
                throw new InvalidOperationException("the light has no render light");
            // Brio's: the render light reads the scene light's position, rotation and scale (+0x50, laid out as a Transform).
            light->RenderLight->Transform = (CsTransform*)&light->Position;
            if (SetKtisisObjectFlag)
                light->ObjectFlags |= KtisisObjectFlag;
            if (!Write(address, values, fields))
                throw new InvalidOperationException("the new light couldn't be written");
            return (address, null);
        }
        catch (Exception e)
        {
            log.Warning(e, $"Light create failed: shape {values.LightShape}");
            made.Remove(address);
            Free(light);
            return (0, "Couldn't set up the new light.");
        }
    }

    public bool Alive(nint address) => made.Contains(address) && IsLight(address);

    public LightRead? Read(nint address)
    {
        if (!IsLight(address))
            return null;
        var light = (SceneLight*)address;
        var render = light->RenderLight;
        if (render == null)
            return null;
        return new LightRead(new LightValues((uint)render->LightFlags, (uint)render->LightShape, render->Color, render->Intensity,
            render->ShadowPlaneNear, render->ShadowPlaneFar, (uint)render->FalloffType, render->FlatLightSkewAngleDegrees, render->FalloffFactor,
            render->SpotLightAngleDegrees, render->AngularFalloffDegrees, render->Range, render->CharacterShadowRange, light->Position, light->Rotation)
            {
                Scale = new Vector2(light->Scale.X, light->Scale.Y),
            }, light->ObjectFlags, Drawn(light));
    }

    /// <summary>The draw object's flags byte; <c>IsVisible</c> is its bits 0x09 both set (ClientStructs).</summary>
    public const int DrawFlagsOffset = 0x88;

    /// <summary>
    /// Whether the light is drawn: the flags' bit 0, not <c>IsVisible</c>. Measured outdoors (Empyreum, 2026-12-15): after <c>IsVisible = false</c>
    /// (0x4F to 0x46) the game sets bit 0 again on the next frame (0x47), and the light shines again while <c>IsVisible</c> still reads false;
    /// clearing it again each frame keeps it dark. So reading bit 0 lets the tick see such a light as shown and hide it again.
    /// </summary>
    private static bool Drawn(SceneLight* light) => (*((byte*)light + DrawFlagsOffset) & 0x01) != 0;

    public bool Write(nint address, LightValues values, LightFields fields)
    {
        if (!IsLight(address))
            return false;
        var light = (SceneLight*)address;
        var render = light->RenderLight;
        if (render == null)
            return false;
        bool Has(LightFields field) => (fields & field) != 0;
        if (Has(LightFields.LightFlags))
            render->LightFlags = (CsLightFlags)values.LightFlags;
        if (Has(LightFields.LightShape))
            render->LightShape = (CsLightShape)values.LightShape;
        if (Has(LightFields.Color))
            render->Color = values.Color;
        if (Has(LightFields.Intensity))
            render->Intensity = values.Intensity;
        if (Has(LightFields.ShadowPlaneNear))
            render->ShadowPlaneNear = values.ShadowPlaneNear;
        if (Has(LightFields.ShadowPlaneFar))
            render->ShadowPlaneFar = values.ShadowPlaneFar;
        if (Has(LightFields.FalloffType))
            render->FalloffType = (CsLightFalloffType)values.FalloffType;
        if (Has(LightFields.FlatLightSkewAngleDegrees))
            render->FlatLightSkewAngleDegrees = values.FlatLightSkewAngleDegrees;
        if (Has(LightFields.FalloffFactor))
            render->FalloffFactor = values.FalloffFactor;
        if (Has(LightFields.SpotLightAngleDegrees))
            render->SpotLightAngleDegrees = values.SpotLightAngleDegrees;
        if (Has(LightFields.AngularFalloffDegrees))
            render->AngularFalloffDegrees = values.AngularFalloffDegrees;
        if (Has(LightFields.Range))
            render->Range = values.Range;
        if (Has(LightFields.CharacterShadowRange))
            render->CharacterShadowRange = values.CharacterShadowRange;
        if (Has(LightFields.Position))
            light->Position = values.Position;
        if (Has(LightFields.Rotation))
            light->Rotation = Quaternion.Normalize(values.Rotation);
        // The scene object's scale X and Y, which the render light reads through its transform; Z is left as the game holds it (a flat light
        // ignores it, S0 probe 4).
        if (Has(LightFields.Scale))
            light->Scale = new Vector3(values.Scale.X, values.Scale.Y, light->Scale.Z);
        Refresh(light);
        return true;
    }

    /// <summary>
    /// The one place the game is told about an edit, so p6-map open check 12 changes it here alone: the light's own <c>UpdateCulling</c> (vtable
    /// slot 6) and <c>UpdateMaterials</c> (slot 11), as Ktisis calls them after a change. No <c>UpdateRender</c>, which Brio calls on every
    /// spawned light every frame.
    /// </summary>
    private static void Refresh(SceneLight* light)
    {
        light->UpdateCulling();
        light->UpdateMaterials();
    }

    /// <summary>Ktisis's hide (<c>Scene/Entities/World/LightEntity.cs</c>, <c>IsHidden</c>): the scene light's <c>DrawObject.IsVisible</c>, written once; no update called.</summary>
    public bool SetVisible(nint address, bool visible)
    {
        if (!Alive(address))
            return false;
        ((SceneLight*)address)->IsVisible = visible;
        return true;
    }

    public void Destroy(nint address)
    {
        if (!made.Remove(address))
            return;
        // Gone already (its table changed or it no longer maps): only forgotten.
        if (!IsLight(address))
            return;
        Free((SceneLight*)address);
    }

    private void Free(SceneLight* light)
    {
        try
        {
            light->CleanupRender();
            light->Dtor(1);
        }
        catch (Exception e)
        {
            log.Warning(e, "Light destroy failed");
        }
    }

    public nint CameraSlot(int index)
    {
        if (VirtualTable == 0)
            return 0;
        var light = RawCameraSlot(index);
        return IsLight(light) ? light : 0;
    }

    /// <summary>The pointer the camera light slot (0 to 2) holds, not followed; 0 without the GPose controller.</summary>
    public static nint RawCameraSlot(int index)
    {
        var controller = Controller();
        if (controller == null || (uint)index >= LightList.CameraSlots)
            return 0;
        return ((nint*)((byte*)controller + CameraSlotsOffset))[index];
    }

    public string? CameraLightOff(int index, CameraLightMethod method)
    {
        var controller = Controller();
        if (controller == null)
            return "GPose isn't ready yet.";
        switch (method)
        {
            case CameraLightMethod.Disable:
                if (EventGPoseController.Addresses.DisableCameraLight.Value == 0)
                    return "Camera lights can't be turned off: the game function for it wasn't found.";
                controller->DisableCameraLight((uint)index);
                return null;
            case CameraLightMethod.Toggle:
                var scan = ToggleScan;
                if (scan.Offset is not { } offset)
                    return "Camera lights can't be turned off: the game function for it wasn't found.";
                ((delegate* unmanaged<EventGPoseController*, uint, byte>)(hooks.ModuleBase + offset))(controller, (uint)index);
                return null;
            default:
                return $"Unknown method {method}.";
        }
    }

    /// <summary>
    /// Ktisis's world walk (<c>WorldService.RecurseWorld</c>), on demand: an explicit stack over <c>World</c>'s child ring and each object's,
    /// at most <see cref="MaxWalkObjects"/> objects and <see cref="MaxWalkDepth"/> levels, each object entered only once its first word reads
    /// (a ring that comes round to an object already seen, or reaches one that doesn't read, ends there). An object whose first word is the
    /// light table is a light without asking; any other is asked <c>GetObjectType()</c> (a virtual call, as Ktisis's walk makes on every
    /// object). With no table yet, the walk teaches it: the lights by type that have a render light and whose first word lies in the game
    /// module must all agree on one table, or none is learned. Lights by type that aren't kept (another table, no render light) are counted.
    /// </summary>
    public WorldWalk WalkWorld()
    {
        var world = SceneWorld.Instance();
        if (world == null)
            return WorldWalk.Empty;
        var visited = new HashSet<nint>();
        var pending = new Stack<(nint Address, nint Word, int Depth)>();
        var candidates = new List<(nint Address, nint Word, bool Rendered)>();
        var truncated = PushChildren((SceneObject*)world, 1, visited, pending);
        while (pending.Count > 0)
        {
            var (address, word, depth) = pending.Pop();
            var node = (SceneObject*)address;
            if (VirtualTable != 0 && word == VirtualTable || node->GetObjectType() == SceneObjectType.Light)
                candidates.Add((address, word, ((SceneLight*)address)->RenderLight != null));
            truncated |= PushChildren(node, depth + 1, visited, pending);
        }
        if (VirtualTable == 0)
            LearnFromWalk(candidates.Where(candidate => candidate.Rendered).Select(candidate => candidate.Word));
        var found = new List<WorldLightSeen>();
        foreach (var (address, word, _) in candidates)
            if (VirtualTable != 0 && word == VirtualTable && Read(address) is { } read)
                found.Add(new WorldLightSeen(address, read));
        return new WorldWalk(found, visited.Count, candidates.Count - found.Count, truncated);
    }

    /// <summary>Pushes the parent's child ring at the depth; true when a bound stopped it.</summary>
    private static bool PushChildren(SceneObject* parent, int depth, HashSet<nint> visited, Stack<(nint Address, nint Word, int Depth)> pending)
    {
        var first = parent->ChildObject;
        if (first == null)
            return false;
        if (depth > MaxWalkDepth)
            return true;
        for (var cursor = first; cursor != null && cursor != parent;)
        {
            if (visited.Count >= MaxWalkObjects)
                return true;
            var word = FirstWord((nint)cursor);
            if (word == 0 || !visited.Add((nint)cursor))
                break;
            pending.Push(((nint)cursor, word, depth));
            cursor = cursor->NextSiblingObject;
            if (cursor == first)
                break;
        }
        return false;
    }

    /// <summary>Learns the light table from the walk's lights by type when they all agree on one inside the game module.</summary>
    private void LearnFromWalk(IEnumerable<nint> words)
    {
        var end = hooks.ModuleBase + hooks.ModuleSize;
        var tables = words.Distinct().ToArray();
        if (tables.Length == 0)
            return;
        if (tables.Length > 1 || tables[0] < hooks.ModuleBase || tables[0] >= end)
        {
            log.Warning($"The world walk's lights don't agree on one virtual table in the game ({string.Join(", ", tables.Select(table => $"0x{table:X}"))}): none learned.");
            return;
        }
        VirtualTable = tables[0];
        VirtualTableFromWalk = true;
        log.Information($"Learned the light virtual table from the world walk: +0x{VirtualTable - hooks.ModuleBase:X} (offline +0x{OfflineVirtualTable:X}).");
    }

    /// <summary>
    /// Ktisis's hide of a world light (<c>LightEntity.UpdateWorldLight</c> and <c>ResetWorldLight</c>): the draw object's <c>IsVisible</c>,
    /// set to the value asked (not flipped), no update called; only for a light this game didn't make and that no camera light slot holds.
    /// </summary>
    public bool SetWorldVisible(nint address, bool visible)
    {
        if (made.Contains(address) || !IsLight(address))
            return false;
        for (var index = 0; index < LightList.CameraSlots; index++)
            if (RawCameraSlot(index) == address)
                return false;
        ((SceneLight*)address)->IsVisible = visible;
        return true;
    }

    public bool FileExists(string path) => fileExists(path);

    public string? TextureUnavailable =>
        Unavailable(TextureScan, "the scene light's texture setter") ?? Unavailable(CategoryScan, "the texture path's category")
        ?? (ResourceHandle.Addresses.DecRef.Value == 0 ? "Light textures are unavailable: a game function they need wasn't found." : null);

    private static string? Unavailable(SignatureScan scan, string what) => scan.Matches == 1 && scan.Offset != null
        ? null
        : "Light textures are unavailable: a game function they need wasn't found.";

    /// <summary>
    /// Ktisis's <c>UpdateSceneLightTexture</c>: the path's resource category, then the setter with it and the path (ASCII, NUL ended). Only
    /// on a spot or flat light this game made that holds no texture (the setter would leak the old one). The setter leaves the state loading;
    /// while it still is, <see cref="UpdateRenderAfterTexture"/> calls the light's <c>UpdateRender</c> once here (the light list's tick goes on
    /// calling it while the state reads loading).
    /// </summary>
    public string? SetTexture(nint address, string path)
    {
        if (!Alive(address))
            return "That light wasn't added here, or it's gone.";
        if (GoboPaths.Problem(path) is { } bad)
            return bad;
        if (TextureUnavailable is { } unavailable)
            return unavailable;
        var light = (SceneLight*)address;
        var render = light->RenderLight;
        if (render == null)
            return "This light can't take a texture.";
        if (!GoboPaths.Takes((uint)render->LightShape))
            return GoboPaths.ShapeRefused;
        if (light->ProjectedTexture != null || render->ProjectedTexture != null)
            return "The light still has a texture. Remove it first.";
        var text = Encoding.ASCII.GetBytes(path + "\0");
        uint category = 0;
        byte returned;
        fixed (byte* pointer = text)
        {
            ((delegate* unmanaged<uint*, byte*, uint*>)(hooks.ModuleBase + CategoryScan.Offset!.Value))(&category, pointer);
            returned = ((delegate* unmanaged<SceneLight*, uint*, byte*, byte>)(hooks.ModuleBase + TextureScan.Offset!.Value))(light, &category, pointer);
        }
        // What the setter returns isn't measured (Ktisis ignores it): the handle it keeps says whether it took the path.
        if (light->ProjectedTexture == null)
            return $"The game didn't keep the texture (code {returned}).";
        if (UpdateRenderAfterTexture && light->LoadState == (byte)LightTextureState.Loading)
            light->UpdateRender();
        return null;
    }

    /// <summary>
    /// Lets go of the light's texture as ClientStructs' <c>ProjectedTexture</c> remark asks: both pointers cleared first (so nothing reads a
    /// texture being let go), the state marked as holding none, then the scene light's handle and the render light's texture each released
    /// once. Nothing to do when it holds neither. Each release balances a reference the game took (offline, 7.58.1.9524): the handle the
    /// setter's load returned, and the render light's texture, which <c>UpdateRender</c> IncRefs (<c>Texture</c> vf 2, 0x424030) before it
    /// stores it at +0x120. A delete after a clear releases neither again: <c>CleanupRender</c> (0x422D00) releases +0x98 only when it holds
    /// one, and the render light's own cleanup (0x26B0F0) +0x120 likewise.
    /// </summary>
    public bool ClearTexture(nint address)
    {
        if (!Alive(address))
            return false;
        var light = (SceneLight*)address;
        var handle = light->ProjectedTexture;
        var render = light->RenderLight;
        var texture = render == null ? null : render->ProjectedTexture;
        if (handle == null && texture == null)
            return true;
        if (handle != null && ResourceHandle.Addresses.DecRef.Value == 0)
            throw new InvalidOperationException("ClientStructs didn't find ResourceHandle.DecRef");
        light->ProjectedTexture = null;
        if (render != null)
            render->ProjectedTexture = null;
        light->LoadState = (byte)LightTextureState.None;
        if (handle != null)
            handle->DecRef();
        if (texture != null)
            texture->DecRef();
        return true;
    }

    /// <summary>
    /// The light's <c>UpdateRender</c> (vtable slot 4), for the light list's texture poll and the Bridge's in-game check; false when it isn't a
    /// light this game made.
    /// </summary>
    public bool UpdateRender(nint address)
    {
        if (!Alive(address))
            return false;
        ((SceneLight*)address)->UpdateRender();
        return true;
    }

    public LightTextureRead? ReadTexture(nint address)
    {
        if (!Alive(address))
            return null;
        var light = (SceneLight*)address;
        var render = light->RenderLight;
        return new LightTextureRead((nint)light->ProjectedTexture, light->LoadState, render == null ? 0 : (nint)render->ProjectedTexture);
    }

    /// <summary><c>GroupPoseModule</c>'s <c>HasChanges</c> and <c>IsSavePending</c>, read only; null without the module.</summary>
    public static (bool HasChanges, bool IsSavePending)? GroupPoseFlags()
    {
        var module = GroupPoseModule.Instance();
        return module == null ? null : (module->HasChanges, module->IsSavePending);
    }

    private static EventGPoseController* Controller()
    {
        var events = EventFramework.Instance();
        return events == null ? null : &events->EventSceneModule.EventGPoseController;
    }

    /// <summary>The first word at the address, or 0 when it can't be read: an address that no longer maps reads as nothing rather than crashing the game.</summary>
    internal static nint FirstWord(nint address)
    {
        nint word = 0;
        return ReadProcessMemory(GetCurrentProcess(), address, &word, (nuint)sizeof(nint), out var read) && read == (nuint)sizeof(nint) ? word : 0;
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ReadProcessMemory(nint process, nint address, void* buffer, nuint size, out nuint read);

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();
}
