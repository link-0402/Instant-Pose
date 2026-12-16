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

    // Live frame diagnostics (zero render-thread allocation unless trace captured)
    public volatile bool ForcePresent;
    private volatile int traceRequested; // 0=idle, 1=armed (starts after next Present), 2=recording, 3=done
    private nint tracePrePresentBb;
    private nint tracePostPresentBb;
    private nint traceTargetDepth;
    private int traceOmCount;
    private int traceRanAtOmIndex = -1;
    private bool traceRanAtPresent;
    private readonly OmTraceEntry[] traceBuffer = new OmTraceEntry[512];
    private FrameTraceSnapshot? lastTrace;

    public readonly record struct OmTraceEntry(
        int Index,
        uint NumViews,
        nint Rtv0Tex,
        nint DsvTex,
        bool IsBackbufferRtv0,
        bool IsDepthDsv,
        bool TriggeredHere);

    public sealed record FrameTraceSnapshot(
        nint PrePresentBb,
        nint PostPresentBb,
        nint TargetDepthTex,
        int TotalOmCalls,
        int RanAtOmIndex,
        bool RanAtPresent,
        uint BbFormat,
        uint BbBindFlags,
        uint BbSamples,
        uint DepthFormat,
        uint DepthWidth,
        uint DepthHeight,
        uint DepthBindFlags,
        OmTraceEntry[] Entries);

    public void RequestFrameTrace()
    {
        lock (renderLock)
        {
            lastTrace = null;
            traceOmCount = 0;
            traceRanAtOmIndex = -1;
            traceRanAtPresent = false;
            traceRequested = 1;
        }
    }

    public FrameTraceSnapshot? ReadFrameTrace()
    {
        lock (renderLock)
            return lastTrace;
    }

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

        nint rtv0Tex = 0;
        nint dsvTex = 0;
        try
        {
            if (pDepthStencilView != 0)
                D3D11Interop.ViewGetResource(pDepthStencilView, out dsvTex);
            var needRtv0 = traceRequested == 2 || (seen3dThisFrame && !renderedThisFrame && dsvTex == 0 && cachedBackbufferTex != 0);
            if (needRtv0 && ppRenderTargetViews != null && numViews > 0 && ppRenderTargetViews[0] != 0)
                D3D11Interop.ViewGetResource(ppRenderTargetViews[0], out rtv0Tex);

            var isBbPassWithoutDsv = cachedBackbufferTex != 0 && numViews == 1 && dsvTex == 0 && rtv0Tex == cachedBackbufferTex;

            if (traceRequested == 2 && traceOmCount < traceBuffer.Length)
            {
                traceBuffer[traceOmCount++] = new OmTraceEntry(
                    traceOmCount,
                    numViews,
                    rtv0Tex,
                    dsvTex,
                    rtv0Tex != 0 && rtv0Tex == cachedBackbufferTex,
                    dsvTex != 0 && depthTex != 0 && dsvTex == depthTex,
                    false);
            }

            // FFXIV finished drawing the 3D scene blit onto the SwapChain backbuffer and is switching away to UI/nameplates.
            if (!ForcePresent && inBackbufferBlit && !renderedThisFrame && !isBbPassWithoutDsv && cachedBackbufferTex != 0)
            {
                inBackbufferBlit = false;
                renderedThisFrame = true;
                if (traceRequested == 2 && traceOmCount > 0)
                {
                    var idx = traceOmCount - 1;
                    traceBuffer[idx] = traceBuffer[idx] with { TriggeredHere = true };
                    traceRanAtOmIndex = idx;
                }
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
            if (dsvTex != 0)
            {
                if ((depthTex != 0 && dsvTex == depthTex) || (depthTex == 0 && numViews >= 3))
                    seen3dThisFrame = true;
            }
            else if (seen3dThisFrame && !renderedThisFrame && numViews == 1 && cachedBackbufferTex != 0 && rtv0Tex == cachedBackbufferTex)
            {
                inBackbufferBlit = true;
            }
        }
        catch (Exception ex)
        {
            OMSetRenderTargetsHook.Fail(ex, log);
            lastProblem = ex.Message;
        }
        finally
        {
            D3D11Interop.SafeRelease(ref rtv0Tex);
            D3D11Interop.SafeRelease(ref dsvTex);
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

                if (isActive && !renderedThisFrame && (ForcePresent || inBackbufferBlit || seen3dThisFrame) && cachedBackbufferTex != 0)
                {
                    renderedThisFrame = true;
                    if (traceRequested == 2)
                        traceRanAtPresent = true;
                    RunGodRayPass(targetContext, isPreUi: false);
                }

                if (traceRequested == 2)
                {
                    tracePrePresentBb = cachedBackbufferTex;
                    traceTargetDepth = currentDepthTex;
                }

                seen3dThisFrame = false;
                inBackbufferBlit = false;
                renderedThisFrame = false;
                RefreshBackbufferPointer();

                if (traceRequested == 2)
                {
                    tracePostPresentBb = cachedBackbufferTex;
                    var count = Math.Min(traceOmCount, traceBuffer.Length);
                    var copy = new OmTraceEntry[count];
                    Array.Copy(traceBuffer, copy, count);
                    var r = renderer;
                    lock (renderLock)
                    {
                        lastTrace = new FrameTraceSnapshot(
                            tracePrePresentBb,
                            tracePostPresentBb,
                            traceTargetDepth,
                            traceOmCount,
                            traceRanAtOmIndex,
                            traceRanAtPresent,
                            r?.LastBackbufferFormat ?? 0,
                            r?.LastBackbufferBindFlags ?? 0,
                            r?.LastBackbufferSamples ?? 0,
                            r?.LastDepthFormat ?? 0,
                            r?.LastDepthWidth ?? 0,
                            r?.LastDepthHeight ?? 0,
                            r?.LastDepthBindFlags ?? 0,
                            copy);
                        traceRequested = 3;
                    }
                }
                else if (traceRequested == 1)
                {
                    traceOmCount = 0;
                    traceRanAtOmIndex = -1;
                    traceRanAtPresent = false;
                    traceRequested = 2;
                }
            }
            catch (Exception ex)
            {
                PresentHook.Fail(ex, log);
                lastProblem = ex.Message;
            }
        }

        var hr = orig(swapChain, syncInterval, flags);
        if (!disposed && !inOurRender && swapChain == targetSwapChain && traceRequested == 2)
            tracePostPresentBb = cachedBackbufferTex;
        return hr;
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
