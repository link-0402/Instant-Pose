using System.Numerics;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using ClientCamera = FFXIVClientStructs.FFXIV.Client.Game.Camera;
using GameFramework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework;
using KernelDevice = FFXIVClientStructs.FFXIV.Client.Graphics.Kernel.Device;
using RenderCamera = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Camera;

namespace InstantPose.Game;

/// <summary>
/// The high-quality still's hands on the camera: a hook on the render camera's matrix load (<c>Render.Camera.SetMatrices</c>, the function
/// <see cref="CameraHooks"/> calls for the cutscene, by its scan), on only during a run.
///
/// The load copies the view it is given and makes both projections anew from the FoV each time, twice a frame for the active camera: from the
/// scene camera, then from the render camera's own view (offline disassembly, 2026-12-22). So the detour runs the game's load first and then
/// shifts what it left in the render camera alone; nothing adds up, and the next load without a shift is the game's own again. The scene camera
/// is never written, so the game's camera, the gizmos and the camera check read the view unmoved.
///
/// A shift is written only into the run's render camera, while its camera is still the active one, and only while the run renewed it within the
/// last few frames (<see cref="StaleFrames"/>): a tick that stops coming takes the shift off by itself.
/// </summary>
internal sealed unsafe class StillGame : IStillGame, IDisposable
{
    private const uint StaleFrames = 3;

    private delegate nint MatrixLoadDelegate(nint renderCamera, nint view);

    // What the last load of the run's render camera was given, to put back and to compare with what the game drew with.
    private readonly record struct Written(nint Camera, nint RenderCamera, Vector2 View, Vector2 PlainView, Vector2 Shear, Vector2 PlainShear);

    private readonly HookFactory hooks;
    private readonly Func<bool> inGPose;
    private readonly Func<bool> cutsceneOn;
    private readonly Func<int> unfrozen;
    private readonly IPluginLog log;
    private readonly Hook<MatrixLoadDelegate>? hook;
    // Held by the detour and the tick around the matrices and the fields below.
    private readonly Lock gate = new();
    private volatile StillShot? aimed;
    private volatile uint beat;
    private Written? written;
    private long loads, carried, stale, viewKept, viewLost, shearKept, shearLost;
    private Vector2 lastExtra;

    public StillGame(HookFactory hooks, SignatureScan matrixLoad, Func<bool> inGPose, Func<bool> cutsceneOn, Func<int> unfrozen, IPluginLog log)
    {
        this.hooks = hooks;
        this.inGPose = inGPose;
        this.cutsceneOn = cutsceneOn;
        this.unfrozen = unfrozen;
        this.log = log;
        hook = hooks.FromScan<MatrixLoadDelegate>(Hook, matrixLoad, Detour);
    }

    public HookStatus Hook { get; } = new("Camera matrix load (still)", "Ktisis signature");

    public bool HookOn => hook is { IsDisposed: false, IsEnabled: true };

    public bool InGPose => inGPose();

    public bool CutsceneOn => cutsceneOn();

    public int Unfrozen => unfrozen();

    public string? Problem => hook == null || hook.IsDisposed || Hook.State == HookState.Unavailable ? "High-quality stills are unavailable: the camera can't be shifted." : null;

    /// <summary>
    /// What the last run measured: the loads shifted and those that already carried the lens shift, the loads left alone because the tick had
    /// stopped, and, a tick after each, whether the render camera still held the written view and shear or the game's plain ones (counted only
    /// where the two are far enough apart to tell); last, what the game added to the shear, in projection units.
    /// </summary>
    public (long Loads, long Carried, long Stale, long ViewKept, long ViewLost, long ShearKept, long ShearLost, Vector2 Extra) Measured
    {
        get
        {
            lock (gate)
                return (loads, carried, stale, viewKept, viewLost, shearKept, shearLost, lastExtra);
        }
    }

    /// <summary>How far the active render camera's view lies from the scene camera's, and its shear, now: both next to nothing outside a run. Null without a camera.</summary>
    public (Vector2 View, Vector2 Shear)? Offset()
    {
        var camera = CameraState.ActiveAddress();
        if (camera == 0)
            return null;
        ref var scene = ref ((ClientCamera*)camera)->CameraBase.SceneCamera;
        if (scene.RenderCamera == null)
            return null;
        Matrix4x4 view = scene.RenderCamera->ViewMatrix;
        Matrix4x4 drawn = scene.RenderCamera->ProjectionMatrix2;
        Matrix4x4 plain = scene.ViewMatrix;
        return (new Vector2(view.M41 - plain.M41, view.M42 - plain.M42), new Vector2(drawn.M31, drawn.M32));
    }

    public StillView? Read()
    {
        var device = KernelDevice.Instance();
        var camera = CameraState.ActiveAddress();
        if (device == null || device->RequestResolutionChange != 0 || device->Width < 16 || device->Height < 16 || camera == 0)
            return null;
        ref var scene = ref ((ClientCamera*)camera)->CameraBase.SceneCamera;
        var render = scene.RenderCamera;
        if (render == null)
            return null;
        return new StillView(camera, (nint)render, scene.ViewMatrix, render->ProjectionMatrix2, render->IsOrtho, device->Width, device->Height);
    }

    public bool Hold()
    {
        if (Problem != null)
            return false;
        lock (gate)
        {
            aimed = null;
            written = null;
            (loads, carried, stale, viewKept, viewLost, shearKept, shearLost, lastExtra) = (0, 0, 0, 0, 0, 0, 0, Vector2.Zero);
        }
        hooks.Enable(Hook, hook);
        return Hook.State == HookState.Installed;
    }

    public void Aim(StillShot shot)
    {
        lock (gate)
        {
            Measure();
            beat = Frame();
            aimed = shot;
        }
    }

    public void Release()
    {
        aimed = null;
        try
        {
            lock (gate)
                PutBack();
        }
        finally
        {
            if (HookOn)
                hooks.Disable(Hook, hook);
        }
    }

    private nint Detour(nint renderCamera, nint view)
    {
        var result = hook!.OriginalDisposeSafe(renderCamera, view);
        try
        {
            Hook.Record();
            if (aimed is { } shot && renderCamera == shot.Plan.RenderCamera)
                Shift(shot);
        }
        catch (Exception error)
        {
            Hook.Fail(error, log);
        }
        return result;
    }

    /// <summary>The run's render camera when its camera is still the active one and still draws through it; null otherwise. Only then is it touched.</summary>
    private static RenderCamera* Ours(nint camera, nint renderCamera)
    {
        if (camera == 0 || camera != CameraState.ActiveAddress())
            return null;
        var render = ((ClientCamera*)camera)->CameraBase.SceneCamera.RenderCamera;
        return render != null && (nint)render == renderCamera ? render : null;
    }

    private void Shift(StillShot shot)
    {
        var plan = shot.Plan;
        var render = Ours(plan.Camera, plan.RenderCamera);
        if (render == null)
            return;
        lock (gate)
        {
            // Let go, or moved on, while this waited.
            if (aimed != shot)
                return;
            if (Frame() - beat > StaleFrames)
            {
                stale++;
                return;
            }
            var view = (Matrix4x4*)&render->ViewMatrix;
            var drawn = (Matrix4x4*)&render->ProjectionMatrix2;
            var second = (Matrix4x4*)&render->ProjectionMatrix;
            if (!StillOptics.IsPerspective(*drawn) || !StillOptics.IsPerspective(*second))
                return;

            var lens = shot.Shift.Lens;
            Matrix4x4 scene = ((ClientCamera*)plan.Camera)->CameraBase.SceneCamera.ViewMatrix;
            var (plainView, had) = StillOptics.Unshifted(new Vector2(view->M41, view->M42), new Vector2(scene.M41, scene.M42), lens);
            if (had)
                carried++;
            else
                MoveView(render, view, StillOptics.Moved(plainView, lens), lens);

            var plainShear = new Vector2(drawn->M31, drawn->M32);
            var shear = StillOptics.Shear(*drawn, shot.Shift, plan.Focus, plan.Width, plan.Height);
            var secondShear = StillOptics.Shear(*second, shot.Shift, plan.Focus, plan.Width, plan.Height);
            (drawn->M31, drawn->M32) = (shear.X, shear.Y);
            (second->M31, second->M32) = (secondShear.X, secondShear.Y);

            written = new Written(plan.Camera, plan.RenderCamera, new Vector2(view->M41, view->M42), plainView, shear, plainShear);
            loads++;
            shot.MarkApplied();
        }
    }

    /// <summary>Writes the view's translation, and moves the eye position the load worked out from it by <paramref name="by"/> along the camera's right and up.</summary>
    private static void MoveView(RenderCamera* render, Matrix4x4* view, Vector2 to, Vector2 by)
    {
        view->M41 = to.X;
        view->M42 = to.Y;
        Vector3 origin = render->Origin;
        render->Origin = origin + StillOptics.EyeMove(*view, by);
    }

    /// <summary>
    /// The matrices as the game made them, where they still are the ones written: a render camera loaded again since is the game's already, and
    /// one that is no longer the active camera's isn't touched.
    /// </summary>
    private void PutBack()
    {
        if (written is not { } last)
            return;
        written = null;
        var render = Ours(last.Camera, last.RenderCamera);
        if (render == null)
            return;
        var view = (Matrix4x4*)&render->ViewMatrix;
        if (new Vector2(view->M41, view->M42) == last.View && last.View != last.PlainView)
            MoveView(render, view, last.PlainView, last.View - last.PlainView);
        var drawn = (Matrix4x4*)&render->ProjectionMatrix2;
        var second = (Matrix4x4*)&render->ProjectionMatrix;
        if (new Vector2(drawn->M31, drawn->M32) == last.Shear)
            (drawn->M31, drawn->M32) = (last.PlainShear.X, last.PlainShear.Y);
        if (new Vector2(second->M31, second->M32) == last.Shear)
            (second->M31, second->M32) = (last.PlainShear.X, last.PlainShear.Y);
    }

    /// <summary>What the last frame was drawn with, before the next one's loads: whether the game kept the shift.</summary>
    private void Measure()
    {
        if (written is not { } last)
            return;
        var render = Ours(last.Camera, last.RenderCamera);
        if (render == null)
            return;
        Matrix4x4 view = render->ViewMatrix;
        Matrix4x4 drawn = render->ProjectionMatrix2;
        Count(new Vector2(view.M41, view.M42), last.View, last.PlainView, 1e-3f, ref viewKept, ref viewLost);
        // The game's own anti-aliasing shift is up to about a pixel, a thousandth here: only a shear well above it tells.
        var shear = new Vector2(drawn.M31, drawn.M32);
        Count(shear, last.Shear, last.PlainShear, 4e-3f, ref shearKept, ref shearLost);
        lastExtra = shear - last.Shear;
    }

    private static void Count(Vector2 found, Vector2 wrote, Vector2 plain, float apart, ref long kept, ref long lost)
    {
        if (Vector2.Distance(wrote, plain) < apart)
            return;
        if (Vector2.DistanceSquared(found, wrote) <= Vector2.DistanceSquared(found, plain))
            kept++;
        else
            lost++;
    }

    private static uint Frame()
    {
        var framework = GameFramework.Instance();
        return framework == null ? 0 : framework->FrameCounter;
    }

    public void Dispose()
    {
        try
        {
            Release();
        }
        finally
        {
            hook?.Dispose();
            Hook.MarkDisposed();
        }
    }
}
