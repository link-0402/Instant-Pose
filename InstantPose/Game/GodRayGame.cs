using System.Numerics;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using InstantPose.Camera;
using InstantPose.Graphics;
using InstantPose.Resize;
using KernelDevice = FFXIVClientStructs.FFXIV.Client.Graphics.Kernel.Device;

namespace InstantPose.Game;

/// <summary>
/// Hooks FFXIV's D3D11 immediate context (<c>OMSetRenderTargets</c>) and DXGI swapchain (<c>Present</c>, <c>ResizeBuffers</c>)
/// lazily when god rays are enabled, injecting a 4-pass native HLSL volumetric shader right before the 2D UI draws.
/// </summary>
internal sealed unsafe class GodRayGame : IGodRayGame, IDisposable
{
    [ThreadStatic]
    private static bool inOurRender;

    private delegate void OMSetRenderTargetsDelegate(nint context, uint numViews, nint* ppRenderTargetViews, nint pDepthStencilView);
    private delegate int PresentDelegate(nint swapChain, uint syncInterval, uint flags);
    private delegate int ResizeBuffersDelegate(nint swapChain, uint bufferCount, uint width, uint height, uint newFormat, uint swapChainFlags);

    private readonly Func<bool> inGPose;
    private readonly HookFactory hooks;
    private readonly IPluginLog log;
    private readonly DepthTarget depthTarget = new();
    private readonly Lock stateLock = new();
    private readonly Lock renderLock = new();

    private Hook<OMSetRenderTargetsDelegate>? omHook;
    private Hook<PresentDelegate>? presentHook;
    private Hook<ResizeBuffersDelegate>? resizeHook;

    private nint targetDevice;
    private nint targetContext;
    private nint targetSwapChain;
    private GodRayRenderer? renderer;
    private bool disposed;
    private bool hooksCreated;
    private bool hooksEnabled;

    // Framework -> Render thread snapshot
    private bool active;
    private GodRayFrameParams currentParams;
    private nint currentDepthTex;
    private bool depthFellBack;

    // Render-thread per-frame Pre-UI state
    private nint cachedBackbufferTex;
    private bool seen3dThisFrame;
    private bool inBackbufferBlit;
    private bool renderedThisFrame;

    // Telemetry
    private long framesRendered;
    private long preUiFrames;
    private long fallbackFrames;
    private bool lastWasPreUi;
    private string? lastProblem;

    public GodRayGame(Func<bool> inGPose, HookFactory hooks, IPluginLog log)
    {
        this.inGPose = inGPose;
        this.hooks = hooks;
        this.log = log;
    }

    public HookStatus OMSetRenderTargetsHook { get; } = new("D3D11 OMSetRenderTargets (GodRays)", "Kernel.Device.D3D11DeviceContext[33]");
    public HookStatus PresentHook { get; } = new("DXGI Present (GodRays)", "Kernel.Device.SwapChain[8]");
    public HookStatus ResizeBuffersHook { get; } = new("DXGI ResizeBuffers (GodRays)", "Kernel.Device.SwapChain[13]");

    public bool InGPose => inGPose();

    public GodRayStatus Status
    {
        get
        {
            var r = renderer;
            return new GodRayStatus(
                hooksEnabled,
                lastWasPreUi,
                Interlocked.Read(ref framesRendered),
                Interlocked.Read(ref preUiFrames),
                Interlocked.Read(ref fallbackFrames),
                r?.Width ?? 0,
                r?.Height ?? 0,
                r?.LastRenderHadDepth ?? false,
                depthFellBack,
                lastProblem ?? r?.Problem);
        }
    }

    public void Apply(GodRaySettings settings)
    {
        if (disposed || !settings.Enabled)
            return;
        EnsureHooks();
        if (hooksCreated && !hooksEnabled)
            EnableHooks();
    }

    public void Disable()
    {
        lock (stateLock)
        {
            active = false;
            currentDepthTex = 0;
        }
        if (hooksEnabled)
            DisableHooks();

        lock (renderLock)
        {
            seen3dThisFrame = false;
            inBackbufferBlit = false;
            renderedThisFrame = false;
            lastWasPreUi = false;
            renderer?.ReleaseTargets();
        }
    }

    /// <summary>
    /// Samples live FFXIV camera, depth target, and optional linked light on the framework thread and publishes GPU constants.
    /// </summary>
    public void Tick(GodRaySettings settings, LightList lights)
    {
        if (disposed)
            return;

        if (!settings.Enabled || !inGPose())
        {
            Disable();
            return;
        }

        EnsureHooks();
        if (hooksCreated && !hooksEnabled)
            EnableHooks();

        var kernelDev = KernelDevice.Instance();
        if (kernelDev == null || kernelDev->RequestResolutionChange != 0)
        {
            lock (stateLock)
                active = false;
            return;
        }

        var width = kernelDev->Width;
        var height = kernelDev->Height;
        if (width < 16 || height < 16)
            return;

        var camera = GameCamera.Read();
        var nearPlane = ReadNearPlane();
        var depthSel = depthTarget.Read(DepthMode.WithHairStrands);
        var depthTex = depthSel is { Resource: not 0 } sel ? (nint)sel.Resource : 0;
        var depthScale = depthSel is { Width: > 0, Height: > 0, SceneWidth: > 0, SceneHeight: > 0 } ds
            ? new Vector2((float)ds.SceneWidth / ds.Width, (float)ds.SceneHeight / ds.Height)
            : Vector2.One;

        Vector3? linkedLight = null;
        if (settings.SourceMode == GodRaySourceMode.Light && settings.LinkedLightId is { } lightId)
            linkedLight = lights.Read(lightId)?.Values.Position;

        var reversedZ = camera is not { Projection: var proj } || !PoseGizmo.IsOrtho(proj);
        var built = GodRayMath.Build(
            settings,
            width,
            height,
            nearPlane,
            depthScale,
            hasDepth: depthTex != 0,
            reversedZ: reversedZ,
            camera: camera,
            linkedLightWorld: linkedLight);

        lock (stateLock)
        {
            currentParams = built;
            currentDepthTex = depthTex;
            depthFellBack = depthSel?.FellBack ?? false;
            active = true;
        }
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;

        Disable();

        hooks.Disable(OMSetRenderTargetsHook, omHook);
        hooks.Disable(PresentHook, presentHook);
        hooks.Disable(ResizeBuffersHook, resizeHook);

        omHook?.Dispose();
        presentHook?.Dispose();
        resizeHook?.Dispose();
        omHook = null;
        presentHook = null;
        resizeHook = null;

        OMSetRenderTargetsHook.MarkDisposed();
        PresentHook.MarkDisposed();
        ResizeBuffersHook.MarkDisposed();

        lock (renderLock)
        {
            renderer?.Dispose();
            renderer = null;
            cachedBackbufferTex = 0;
        }
    }

    private void EnsureHooks()
    {
        if (hooksCreated || disposed)
            return;

        var kernelDev = KernelDevice.Instance();
        if (kernelDev == null || kernelDev->D3D11Forwarder == null || kernelDev->D3D11DeviceContext == null ||
            kernelDev->SwapChain == null || kernelDev->SwapChain->DXGISwapChain == null)
        {
            lastProblem = "D3D11 device or swapchain is not ready.";
            return;
        }

        targetDevice = (nint)kernelDev->D3D11Forwarder;
        targetContext = (nint)kernelDev->D3D11DeviceContext;
        targetSwapChain = (nint)kernelDev->SwapChain->DXGISwapChain;

        var omAddr = D3D11Interop.VtblSlot(targetContext, D3D11Interop.ContextOMSetRenderTargetsSlot);
        var presentAddr = D3D11Interop.VtblSlot(targetSwapChain, D3D11Interop.SwapChainPresentSlot);
        var resizeAddr = D3D11Interop.VtblSlot(targetSwapChain, D3D11Interop.SwapChainResizeBuffersSlot);

        omHook = hooks.FromAddress<OMSetRenderTargetsDelegate>(OMSetRenderTargetsHook, omAddr, OMSetRenderTargetsDetour);
        presentHook = hooks.FromAddress<PresentDelegate>(PresentHook, presentAddr, PresentDetour);
        resizeHook = hooks.FromAddress<ResizeBuffersDelegate>(ResizeBuffersHook, resizeAddr, ResizeBuffersDetour);

        if (omHook == null || presentHook == null || resizeHook == null)
        {
            lastProblem = "Could not install D3D11/DXGI hooks for god rays.";
            return;
        }

        renderer ??= new GodRayRenderer(targetDevice);
        RefreshBackbufferPointer();
        hooksCreated = true;
        lastProblem = null;
    }

    private void EnableHooks()
    {
        if (!hooksCreated || hooksEnabled || disposed)
            return;
        RefreshBackbufferPointer();
        hooks.Enable(ResizeBuffersHook, resizeHook);
        hooks.Enable(OMSetRenderTargetsHook, omHook);
        hooks.Enable(PresentHook, presentHook);
        hooksEnabled = OMSetRenderTargetsHook.State == HookState.Installed &&
                       PresentHook.State == HookState.Installed &&
                       ResizeBuffersHook.State == HookState.Installed;
    }

    private void DisableHooks()
    {
        if (!hooksEnabled)
            return;
        hooks.Disable(OMSetRenderTargetsHook, omHook);
        hooks.Disable(PresentHook, presentHook);
        hooks.Disable(ResizeBuffersHook, resizeHook);
        hooksEnabled = false;
    }

    private void RefreshBackbufferPointer()
    {
        if (targetSwapChain == 0)
            return;
        if (D3D11Interop.SwapChainGetBuffer(targetSwapChain, 0, D3D11Interop.IidID3D11Texture2D, out var bb) >= 0 && bb != 0)
        {
            cachedBackbufferTex = bb;
            D3D11Interop.SafeRelease(ref bb);
        }
    }

    private void OMSetRenderTargetsDetour(nint context, uint numViews, nint* ppRenderTargetViews, nint pDepthStencilView)
    {
        OMSetRenderTargetsHook.Record();
        var orig = omHook!.Original;

        if (disposed || inOurRender || context != targetContext)
        {
            orig(context, numViews, ppRenderTargetViews, pDepthStencilView);
            return;
        }

        bool isActive;
        nint depthTex;
        lock (stateLock)
        {
            isActive = active;
            depthTex = currentDepthTex;
        }

        if (!isActive)
        {
            orig(context, numViews, ppRenderTargetViews, pDepthStencilView);
            return;
        }

        try
        {
            // FFXIV finished drawing the 3D scene blit onto the SwapChain backbuffer and is switching to UI/nameplates.
            if (inBackbufferBlit && !renderedThisFrame && cachedBackbufferTex != 0)
            {
                inBackbufferBlit = false;
                renderedThisFrame = true;
                RunGodRayPass(context, isPreUi: true);
            }
        }
        catch (Exception ex)
        {
            OMSetRenderTargetsHook.Fail(ex, log);
            lastProblem = ex.Message;
        }

        orig(context, numViews, ppRenderTargetViews, pDepthStencilView);

        try
        {
            if (pDepthStencilView != 0)
            {
                D3D11Interop.ViewGetResource(pDepthStencilView, out var dsvRes);
                if (dsvRes != 0)
                {
                    if ((depthTex != 0 && dsvRes == depthTex) || numViews >= 3)
                        seen3dThisFrame = true;
                    D3D11Interop.SafeRelease(ref dsvRes);
                }
                return;
            }

            if (seen3dThisFrame && !renderedThisFrame && numViews == 1 && ppRenderTargetViews != null && ppRenderTargetViews[0] != 0)
            {
                D3D11Interop.ViewGetResource(ppRenderTargetViews[0], out var rtvRes);
                if (rtvRes != 0)
                {
                    if (rtvRes == cachedBackbufferTex)
                        inBackbufferBlit = true;
                    D3D11Interop.SafeRelease(ref rtvRes);
                }
            }
        }
        catch (Exception ex)
        {
            OMSetRenderTargetsHook.Fail(ex, log);
            lastProblem = ex.Message;
        }
    }

    private int PresentDetour(nint swapChain, uint syncInterval, uint flags)
    {
        PresentHook.Record();
        var orig = presentHook!.Original;

        if (!disposed && !inOurRender && swapChain == targetSwapChain)
        {
            try
            {
                bool isActive;
                lock (stateLock)
                    isActive = active;

                if (isActive && !renderedThisFrame && (inBackbufferBlit || seen3dThisFrame) && cachedBackbufferTex != 0)
                {
                    renderedThisFrame = true;
                    RunGodRayPass(targetContext, isPreUi: false);
                }

                seen3dThisFrame = false;
                inBackbufferBlit = false;
                renderedThisFrame = false;
                RefreshBackbufferPointer();
            }
            catch (Exception ex)
            {
                PresentHook.Fail(ex, log);
                lastProblem = ex.Message;
            }
        }

        return orig(swapChain, syncInterval, flags);
    }

    private int ResizeBuffersDetour(nint swapChain, uint bufferCount, uint width, uint height, uint newFormat, uint swapChainFlags)
    {
        ResizeBuffersHook.Record();
        var orig = resizeHook!.Original;

        if (swapChain == targetSwapChain)
        {
            try
            {
                lock (renderLock)
                {
                    cachedBackbufferTex = 0;
                    seen3dThisFrame = false;
                    inBackbufferBlit = false;
                    renderedThisFrame = false;
                    renderer?.ReleaseTargets();
                }
            }
            catch (Exception ex)
            {
                ResizeBuffersHook.Fail(ex, log);
                lastProblem = ex.Message;
            }
        }

        return orig(swapChain, bufferCount, width, height, newFormat, swapChainFlags);
    }

    private void RunGodRayPass(nint context, bool isPreUi)
    {
        GodRayFrameParams frame;
        nint depthTex;
        lock (stateLock)
        {
            if (!active)
                return;
            frame = currentParams;
            depthTex = currentDepthTex;
        }

        lock (renderLock)
        {
            if (disposed || renderer == null || cachedBackbufferTex == 0)
                return;

            inOurRender = true;
            try
            {
                if (renderer.Render(context, cachedBackbufferTex, depthTex, frame))
                {
                    Interlocked.Increment(ref framesRendered);
                    if (isPreUi)
                        Interlocked.Increment(ref preUiFrames);
                    else
                        Interlocked.Increment(ref fallbackFrames);
                    lastWasPreUi = isPreUi;
                    lastProblem = renderer.Problem;
                }
                else
                {
                    lastProblem = renderer.Problem;
                }
            }
            finally
            {
                inOurRender = false;
            }
        }
    }

    private static float ReadNearPlane()
    {
        var mgr = CameraManager.Instance();
        if (mgr == null)
            return 0.1f;
        var cam = mgr->GetActiveCamera();
        if (cam == null)
            return 0.1f;
        var render = cam->CameraBase.SceneCamera.RenderCamera;
        if (render == null)
            return 0.1f;
        var near = render->NearPlane;
        return float.IsFinite(near) && near > 1e-4f ? near : 0.1f;
    }
}
