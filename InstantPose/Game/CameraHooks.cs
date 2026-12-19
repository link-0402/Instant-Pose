using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using ClientCamera = FFXIVClientStructs.FFXIV.Client.Game.Camera;
using SceneCamera = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.Camera;

namespace InstantPose.Game;

/// <summary>A signature scanned only for the report: whose it is, where in their code, and the function the offline disassembly found it at.</summary>
internal sealed record CameraScan(string Name, string Source, nint Expected, SignatureScan Scan);

/// <summary>
/// The camera hooks, all made through <see cref="HookFactory"/> and each on only while the camera control's <see cref="CameraPlan"/> needs it
/// (<see cref="Apply"/>):
/// <list type="bullet">
/// <item>The camera's update, from the active camera's <c>CameraBase</c> virtual table, slot 3 (<c>Update</c>), with no signature, as Instant
/// Edit's free camera hooks it (<c>Ui/Timeline/FreeCamera.cs</c>). It is made the first time a camera is there in GPose and kept for that
/// address; its detour counts the calls for the active camera apart from the other cameras sharing the table (the vault: index 0 and 3). For
/// the plan's camera while it is the active one, it holds the lifted pitch limits before the game's update (as Instant Edit's free camera sets
/// its limits) and puts the camera at the offset or fixed position after it (Ktisis's <c>EditorCamera.WritePosition</c>, Brio's
/// <c>CameraService.CameraUpdateDetour</c>, which never checks the camera it is given), the offset turned from the camera's own axes by the
/// angles the game has after its update. With a held view in the plan (a locked game camera), <see cref="CameraHold.Before"/> writes it
/// before the game's update and <see cref="CameraHold.After"/> undoes an update the game's input moved, before the offset. With a free
/// camera in the plan, its <see cref="FreeFlight.Before"/> and <see cref="FreeFlight.After"/> run around the game's update instead (Instant Edit's
/// <c>FreeCamera.Detour</c>), each checking the camera again. With tracked bones in the plan, <see cref="CameraTracking.After"/> aims the camera
/// at them or moves it with them after the game's update (and after the offset), only on the framework thread, from the bones as sampled after
/// the pose writer (<see cref="CameraTracking.Sample"/>): no bone or skeleton is read inside the update (Ktisis hooks the look-position
/// function for this instead, on for every camera; row 106, the user's ruling of 2026-12-05). A tracked actor found gone is handed to the tick
/// once (<see cref="TakeLostTrack"/>). With an orthographic height in the plan, <see cref="CameraOrtho.After"/> holds the render camera's
/// ortho switch and height after the game's update (row 104, no hook of its own). With a placement in the plan (a flown game camera
/// settling back), <see cref="CameraPlacement.After"/> takes the offset's place after the game's update: it measures the game's view, moves
/// the camera to the pose it flew to and turns the angles for the next update.</item>
/// <item>The scene view calculation and the camera collision, by Ktisis's signatures (<c>Editor/Camera/CameraModule.cs</c>, GPL-3.0), the
/// functions Brio hooks too (<c>Game/Camera/CameraService.cs</c>, GPL-3.0). A signature that reaches more than one function makes no hook.
/// With collision off, the collision detour holds the plan's camera at the distance the game wants plus 0.001 and skips the game's check
/// (Ktisis's <c>CameraCollideDetour</c>; Brio holds it at the maximum distance instead). While a cutscene plays, the scene view detour, after
/// the game's calculation, writes the cutscene's view matrix into the plan's camera's own scene camera (only while that camera is the active
/// one; Brio's <c>CameraSceneUpdateDetour</c> and Ktisis's <c>CalcViewMatrixDetour</c> write whichever scene camera they are handed) and loads
/// it into its render camera with the game's matrix load (Ktisis's signature, the function Brio's reaches too; called, not hooked). A
/// signature that reaches no function or several leaves the cutscene refused (<see cref="CutsceneProblem"/>).</item>
/// <item>The camera's target, from the active camera's <c>Camera</c> virtual table, slot 18 (<c>GetCameraTargetObject</c>,
/// <see cref="CameraState.ActiveTargetObject"/>), with no signature, made the first time a camera is there in GPose as the update hook is. It
/// hands the game the plan's orbit target in place of its own, so the game orbits that actor (Ktisis's <c>CameraModule.CameraTargetDetour</c>,
/// which answers every camera and follows the object index alone): only for the plan's camera while it is the active one (the table is
/// shared), only on the framework thread, and only while the tracker still has the actor at its index and address, checked on every call
/// (<see cref="CameraOrbit"/>); otherwise the game's own. A target found gone is handed to the tick once (<see cref="TakeLostOrbit"/>).</item>
/// </list>
/// Brio's and Ktisis's update signatures, Brio's scene view, collision and matrix load, both input functions and Brio's projection are
/// scanned only, never hooked, for the Bridge's report (p5-map open checks 1 and 14); those scans run on the first report and are kept.
/// Brio's projection hook, which sets a cutscene's FoV, is never made: its signature has wildcards inside instruction operands.
/// </summary>
internal sealed unsafe class CameraHooks : ICameraSwitches, IDisposable
{
    // Ktisis's CalcViewMatrix signature (CameraModule.cs:158). Offline disassembly of the current ffxiv_dx11.exe (2026-12-03): one match, at
    // +0x421130. Brio's (BrioSceneViewSignature) matches twice, at +0x421130 and +0x4215B0, and TryScanText would take the first.
    private const string SceneViewSignature = "48 89 5C 24 ?? 57 48 81 EC ?? ?? ?? ?? F6 81 ?? ?? ?? ?? ?? 48 8B D9 48 89 B4 24 ?? ?? ?? ??";

    // Ktisis's CameraCollide signature (CameraModule.cs:196). Offline: +0x18A59E0, the function Brio's call signature reaches too.
    private const string CollisionSignature =
        "48 8B C4 48 89 58 ?? 48 89 70 ?? 48 89 78 ?? 55 41 56 41 57 48 8D 68 ?? 48 81 EC ?? ?? ?? ?? F3 0F 58 1D";

    // Brio's camera update prologue (CameraService.cs:55). Offline: +0x18ADF40, a function two virtual tables in .rdata point to (at +0x22F1990
    // and +0x22F1C20). Ktisis's camera control call (CameraModule.cs:126) reaches +0x18B9AC0, a different function that no table points to.
    // Which of them, if either, is the GPose camera's vf 3 needs the game (open check 1).
    private const string BrioUpdateSignature = "40 55 53 57 48 8D 6C 24 A0 48 81 EC ?? ?? ?? ?? 48 8B 1D";
    private const string KtisisUpdateSignature = "E8 ?? ?? ?? ?? 48 83 3D ?? ?? ?? ?? ?? 74 0C";

    private const string BrioSceneViewSignature = "48 ?? ?? ?? ?? ?? 48 81 EC ?? ?? ?? ?? F6 81 F0 ?? ?? ?? ?? 48 8B ??";
    private const string BrioCollisionSignature = "E8 ?? ?? ?? ?? 4C 8D 44 24 40 89 83 14 ?? ?? ??";

    // The matrix load (Brio CameraService.cs:63, Ktisis CameraModule.cs:120): offline both reach +0x2612B0.
    private const string BrioMatrixLoadSignature = "E8 ?? ?? ?? ?? 48 8B 93 90 02 ?? ?? 48 8D 4C 24 40";
    private const string KtisisMatrixLoadSignature = "E8 ?? ?? ?? ?? 48 8B 17 48 8D 4D E0";

    // The input update (Brio Game/Input/GameInputService.cs:47, Ktisis CameraModule.cs:179): offline both reach +0x1FDDB0; Brio's matches three
    // call sites, all to it.
    private const string BrioInputSignature = "E8 ?? ?? ?? ?? ?? 8B ?? ?? ?? ?? 8B 87 ?? ?? ?? ?? 89 45";
    private const string KtisisInputSignature = "E8 ?? ?? ?? ?? 83 7B 58 00";

    // Brio's projection (CameraService.cs:47): offline unique, +0x33D200.
    private const string BrioProjectionSignature = "E8 ?? ?? ?? ?? EB ?? F3 0F ?? ?? ?? ?? ?? ?? F3 0F ?? ?? ?? ?? E8 ?? ?? ?? ?? 0F ?? ?? ?? 48 ?? ?? ??";

    private delegate void UpdateDelegate(CameraBase* camera);
    private delegate nint SceneViewDelegate(SceneCamera* camera);
    private delegate nint CollisionDelegate(ClientCamera* camera, Vector3* a2, Vector3* a3, float distance, nint a5, float a6);
    // Ktisis's LoadMatrixDelegate: Matrix4x4*(RenderCamera*, Matrix4x4*); Brio's has the same arguments and no result.
    private delegate nint MatrixLoadDelegate(nint renderCamera, nint matrix);

    private readonly HookFactory hooks;
    private readonly ICameraGame game;
    private readonly Func<ActorId, nint> resolve;
    private readonly ICameraBones bones;
    private readonly IPluginLog log;
    private readonly SignatureScan sceneViewScan;
    private readonly SignatureScan collisionScan;
    private readonly SignatureScan matrixLoadScan;
    private readonly MatrixLoadDelegate? matrixLoad;
    private readonly Hook<SceneViewDelegate>? sceneViewHook;
    private readonly Hook<CollisionDelegate>? collisionHook;
    private readonly Lazy<IReadOnlyList<CameraScan>> scans;
    private Hook<UpdateDelegate>? updateHook;
    private Hook<ClientCamera.Delegates.GetCameraTargetObject>? orbitHook;
    private long activeUpdates;
    private long otherUpdates;
    private long orbitRedirects;
    private long orbitOffThread;
    private long orthoWrites;
    private long holdUndos;
    // Set by the orbit and update detours on the framework thread, taken by the tick there.
    private ActorId? lostOrbit;
    private ActorId? lostTrack;
    // Swapped whole by Apply; the detours read it once per call.
    private volatile CameraPlan plan = CameraPlan.None;

    /// <param name="game">The game camera's fields and scene view, which a free camera reads and writes in the update detour.</param>
    /// <param name="resolve">The tracked actor's address while it is still at its index and address, else 0 (<c>ActorTracker.Resolve</c>). Framework thread.</param>
    /// <param name="bones">Whether the tracked actor is still there, asked in the update detour (its bones are sampled after the pose writer). Framework thread.</param>
    public CameraHooks(HookFactory hooks, ICameraGame game, Func<ActorId, nint> resolve, ICameraBones bones, IPluginLog log)
    {
        this.hooks = hooks;
        this.game = game;
        this.resolve = resolve;
        this.bones = bones;
        this.log = log;
        sceneViewScan = hooks.Scan(SceneViewSignature);
        sceneViewHook = hooks.FromScan<SceneViewDelegate>(SceneViewHook, sceneViewScan, SceneViewDetour);
        collisionScan = hooks.Scan(CollisionSignature);
        collisionHook = hooks.FromScan<CollisionDelegate>(CollisionHook, collisionScan, CollisionDetour);
        matrixLoadScan = hooks.Scan(KtisisMatrixLoadSignature);
        if (matrixLoadScan.Offset is { } load)
            matrixLoad = Marshal.GetDelegateForFunctionPointer<MatrixLoadDelegate>(hooks.ModuleBase + load);
        else
            log.Warning($"Camera matrix load: {MatrixLoadReason}; a cutscene can't play.");
        scans = new Lazy<IReadOnlyList<CameraScan>>(ScanAll);
    }

    public HookStatus UpdateHook { get; } = new("Camera update", "ClientStructs CameraBase vtable (vf 3) of the active camera");

    public HookStatus SceneViewHook { get; } = new("Camera scene view", "Ktisis signature");

    public HookStatus CollisionHook { get; } = new("Camera collision", "Ktisis signature");

    public HookStatus OrbitHook { get; } = new("Camera orbit target", "ClientStructs Camera vtable (vf 18, GetCameraTargetObject) of the active camera");

    /// <summary>The address the update hook is made at: the active camera's vf 3 when it was made; 0 before.</summary>
    public nint HookedUpdate { get; private set; }

    /// <summary>The address the orbit hook is made at: the active camera's vf 18 when it was made; 0 before.</summary>
    public nint HookedOrbit { get; private set; }

    /// <summary>The update hook's calls for the active camera and for any other camera sharing its table, while it is on.</summary>
    public (long Active, long Other) UpdateCalls => (Interlocked.Read(ref activeUpdates), Interlocked.Read(ref otherUpdates));

    /// <summary>The orbit hook's calls answered with the orbit target, and its calls off the framework thread (left to the game), while it is on.</summary>
    public (long Redirected, long OffThread) OrbitCalls => (Interlocked.Read(ref orbitRedirects), Interlocked.Read(ref orbitOffThread));

    /// <summary>The update hook's writes of the orthographic view: each time it found the game's switch or height not the plan's.</summary>
    public long OrthoWrites => Interlocked.Read(ref orthoWrites);

    /// <summary>The update hook's undone updates of a locked game camera: each one an update the game's input moved its held view in.</summary>
    public long HoldUndos => Interlocked.Read(ref holdUndos);

    /// <summary>The scans of the two hooked signatures, made at load.</summary>
    public SignatureScan SceneViewScan => sceneViewScan;

    public SignatureScan CollisionScan => collisionScan;

    /// <summary>The matrix load's scan (Ktisis's signature), made at load: the cutscene calls the one function it reaches.</summary>
    public SignatureScan MatrixLoadScan => matrixLoadScan;

    /// <summary>Why the matrix load isn't there, or null when it is.</summary>
    public string? MatrixLoadProblem => matrixLoad == null ? MatrixLoadReason : null;

    private string MatrixLoadReason => matrixLoadScan.Problem ??
                                       (matrixLoadScan.Matches == 0 ? "signature not found" : $"signature matches {matrixLoadScan.Matches} places reaching {matrixLoadScan.Targets.Length} functions");

    public bool SceneViewOn => sceneViewHook?.IsEnabled == true;

    /// <summary>Why a cutscene can't play: the scene view hook unavailable or the matrix load not found.</summary>
    public string? CutsceneProblem =>
        SceneViewHook.State == HookState.Unavailable ? "Cutscene playback is unavailable."
        : sceneViewHook == null || sceneViewHook.IsDisposed ? "Cutscene playback isn't ready yet."
        : MatrixLoadProblem != null ? "Cutscene playback is unavailable."
        : null;

    /// <summary>The report-only scans; the first call scans (a pass over the game's code each), on whatever thread asks.</summary>
    public IReadOnlyList<CameraScan> Scans => scans.Value;

    /// <summary>The address relative to the game module, or 0 for 0.</summary>
    public nint Rva(nint address) => address == 0 ? 0 : address - hooks.ModuleBase;

    /// <summary>The plan the detours follow now.</summary>
    public CameraPlan Plan => plan;

    /// <summary>Whether each hook is on now.</summary>
    public bool UpdateOn => updateHook?.IsEnabled == true;

    public bool CollisionOn => collisionHook?.IsEnabled == true;

    public bool OrbitOn => orbitHook?.IsEnabled == true;

    /// <summary>Why a free camera can't fly: the update hook unavailable, not made yet, or made at another update than the active camera's.</summary>
    public string? FlightProblem =>
        UpdateHook.State == HookState.Unavailable ? "The free camera is unavailable."
        : updateHook == null || updateHook.IsDisposed ? "The free camera isn't ready yet."
        : CameraState.ActiveUpdate() != HookedUpdate ? "Another camera is active, so the free camera can't fly."
        : null;

    /// <summary>
    /// Makes the update hook from the active camera's vf 3 and the orbit hook from its vf 18 the first time there is one, each on at once if
    /// the plan already needs it. Called every tick in GPose; one address each: a later camera whose slot differs is reported, not hooked.
    /// Framework thread.
    /// </summary>
    public void Prepare()
    {
        var made = false;
        if (HookedUpdate == 0 && CameraState.ActiveUpdate() is var update and not 0)
        {
            HookedUpdate = update;
            updateHook = hooks.FromAddress<UpdateDelegate>(UpdateHook, update, UpdateDetour);
            made = true;
        }
        if (HookedOrbit == 0 && CameraState.ActiveTargetObject() is var orbit and not 0)
        {
            HookedOrbit = orbit;
            orbitHook = hooks.FromAddress<ClientCamera.Delegates.GetCameraTargetObject>(OrbitHook, orbit, OrbitDetour);
            made = true;
        }
        if (made)
            Switch();
    }

    /// <summary>The orbit target the orbit detour found gone since the last call, once, or null. Framework thread.</summary>
    public ActorId? TakeLostOrbit()
    {
        var lost = lostOrbit;
        lostOrbit = null;
        return lost;
    }

    /// <summary>The tracked actor the update detour found gone since the last call, once, or null. Framework thread.</summary>
    public ActorId? TakeLostTrack()
    {
        var lost = lostTrack;
        lostTrack = null;
        return lost;
    }

    private static bool OnFramework() => HookStatus.FrameworkThreadId != 0 && Environment.CurrentManagedThreadId == HookStatus.FrameworkThreadId;

    /// <summary>Hands the detours <paramref name="next"/> and turns each hook on while it needs it, off otherwise. Framework thread.</summary>
    public void Apply(CameraPlan next)
    {
        plan = next;
        Switch();
    }

    private void Switch()
    {
        var current = plan;
        Set(UpdateHook, updateHook, current.NeedsUpdate);
        Set(CollisionHook, collisionHook, current.NeedsCollision);
        Set(OrbitHook, orbitHook, current.NeedsOrbit);
        Set(SceneViewHook, sceneViewHook, current.NeedsSceneView);
    }

    private void Set<T>(HookStatus status, Hook<T>? hook, bool on) where T : Delegate
    {
        if (hook == null || hook.IsDisposed || hook.IsEnabled == on)
            return;
        if (on)
            hooks.Enable(status, hook);
        else
            hooks.Disable(status, hook);
    }

    /// <summary>Whether the plan's camera is <paramref name="camera"/> and is the active one: the only camera the detours change.</summary>
    private static bool Ours(CameraPlan current, nint camera) => current.Camera != 0 && camera == current.Camera && camera == CameraState.ActiveAddress();

    private IReadOnlyList<CameraScan> ScanAll() =>
    [
        new("update", "Brio CameraService.cs:55", 0x18ADF40, hooks.Scan(BrioUpdateSignature)),
        new("update", "Ktisis CameraModule.cs:126 (camera control)", 0x18B9AC0, hooks.Scan(KtisisUpdateSignature)),
        new("scene view", "Ktisis CameraModule.cs:158 (hooked)", 0x421130, sceneViewScan),
        new("scene view", "Brio CameraService.cs:59", 0x421130, hooks.Scan(BrioSceneViewSignature)),
        new("collision", "Ktisis CameraModule.cs:196 (hooked)", 0x18A59E0, collisionScan),
        new("collision", "Brio CameraService.cs:51", 0x18A59E0, hooks.Scan(BrioCollisionSignature)),
        new("matrix load", "Brio CameraService.cs:63", 0x2612B0, hooks.Scan(BrioMatrixLoadSignature)),
        new("matrix load", "Ktisis CameraModule.cs:120 (called)", 0x2612B0, matrixLoadScan),
        new("input", "Brio GameInputService.cs:47", 0x1FDDB0, hooks.Scan(BrioInputSignature)),
        new("input", "Ktisis CameraModule.cs:179", 0x1FDDB0, hooks.Scan(KtisisInputSignature)),
        new("projection", "Brio CameraService.cs:47", 0x33D200, hooks.Scan(BrioProjectionSignature)),
    ];

    private void UpdateDetour(CameraBase* camera)
    {
        var current = plan;
        var ours = false;
        try
        {
            // Only the active camera is ours to change; the table is shared with other cameras.
            ours = Ours(current, (nint)camera);
            // Before the game's update, which keeps DirV inside them.
            if (ours && current.Pitch is { } pitch)
            {
                ((ClientCamera*)camera)->DirVMin = pitch.X;
                ((ClientCamera*)camera)->DirVMax = pitch.Y;
            }
            if (ours)
            {
                current.Hold?.Before(game, (nint)camera);
                current.Flight?.Before(game, (nint)camera);
            }
        }
        catch (Exception error)
        {
            ours = false;
            UpdateHook.Fail(error, log);
        }
        updateHook!.OriginalDisposeSafe(camera);
        try
        {
            UpdateHook.Record();
            if ((nint)camera == CameraState.ActiveAddress())
                Interlocked.Increment(ref activeUpdates);
            else
                Interlocked.Increment(ref otherUpdates);
            // A locked game camera: an update the game's input moved is undone, its scene view the last unmoved one's.
            if (ours && current.Hold is { } hold && hold.After(game, (nint)camera))
                Interlocked.Increment(ref holdUndos);
            // A flown game camera settling back: its placement measures the game's view and moves the camera by its own offset instead.
            if (ours && current.Placement is { } placement)
                placement.After(game, (nint)camera, current.Fixed);
            else if (ours && current.Moves && game.Read((nint)camera) is { } turned)
            {
                // The offset is in the camera's own axes: turned by the angles the game has after its update.
                ref var scene = ref camera->SceneCamera;
                var (position, lookAt) = CameraMaths.Place(scene.Object.Position, scene.LookAtVector, current.Offset, current.Fixed, turned.DirH, turned.DirV);
                scene.Object.Position = position;
                scene.LookAtVector = lookAt;
            }
            if (ours)
                current.Flight?.After(game, (nint)camera);
            // The orthographic view held after the game's update; never written off here.
            if (ours && CameraOrtho.After(current, game, (nint)camera))
                Interlocked.Increment(ref orthoWrites);
            // The sample and the tracker are the framework thread's.
            if (ours && current.Tracking is { } tracking && OnFramework() &&
                tracking.After(game, (nint)camera, bones) == CameraTrackStep.Gone)
                lostTrack = tracking.Track.Actor;
        }
        catch (Exception error)
        {
            UpdateHook.Fail(error, log);
        }
    }

    private nint SceneViewDetour(SceneCamera* camera)
    {
        var result = sceneViewHook!.OriginalDisposeSafe(camera);
        var current = plan;
        try
        {
            SceneViewHook.Record();
            // After the game's calculation, only into the plan's camera's own scene camera while it is the active one.
            if (current.Cutscene is { Frame: { } frame } cutscene && matrixLoad != null && current.Camera != 0 && current.Camera == CameraState.ActiveAddress() &&
                camera == &((ClientCamera*)current.Camera)->CameraBase.SceneCamera && camera->RenderCamera != null)
            {
                camera->ViewMatrix = frame.View;
                matrixLoad((nint)camera->RenderCamera, (nint)(&camera->ViewMatrix));
                cutscene.Wrote();
            }
        }
        catch (Exception error)
        {
            SceneViewHook.Fail(error, log);
        }
        return result;
    }

    private nint CollisionDetour(ClientCamera* camera, Vector3* a2, Vector3* a3, float distance, nint a5, float a6)
    {
        var current = plan;
        try
        {
            CollisionHook.Record();
            if (current.NoCollision && Ours(current, (nint)camera))
            {
                // Ktisis: the distance the game wants, and a little more, so nothing pulls the camera in.
                var held = distance + 0.001f;
                ((CameraLayout*)camera)->Collide = new Vector2(held, held);
                return 0;
            }
        }
        catch (Exception error)
        {
            CollisionHook.Fail(error, log);
        }
        return collisionHook!.OriginalDisposeSafe(camera, a2, a3, distance, a5, a6);
    }

    private GameObject* OrbitDetour(ClientCamera* camera)
    {
        var current = plan;
        try
        {
            OrbitHook.Record();
            // The tracker is the framework thread's; on any other thread the game answers alone.
            if (HookStatus.FrameworkThreadId == 0 || Environment.CurrentManagedThreadId != HookStatus.FrameworkThreadId)
                Interlocked.Increment(ref orbitOffThread);
            else
            {
                var (target, lost) = CameraOrbit.Target(current, (nint)camera, CameraState.ActiveAddress(), resolve);
                if (target != 0)
                {
                    Interlocked.Increment(ref orbitRedirects);
                    return (GameObject*)target;
                }
                if (lost)
                    lostOrbit = current.Orbit;
            }
        }
        catch (Exception error)
        {
            OrbitHook.Fail(error, log);
        }
        return orbitHook!.OriginalDisposeSafe(camera);
    }

    public void Dispose()
    {
        updateHook?.Dispose();
        sceneViewHook?.Dispose();
        collisionHook?.Dispose();
        orbitHook?.Dispose();
        UpdateHook.MarkDisposed();
        SceneViewHook.MarkDisposed();
        CollisionHook.MarkDisposed();
        OrbitHook.MarkDisposed();
    }
}
