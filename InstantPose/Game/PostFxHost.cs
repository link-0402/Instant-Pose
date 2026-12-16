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
/// Shared D3D11 Pre-UI hook host: lazily hooks <c>OMSetRenderTargets</c>, <c>Present</c>, and <c>ResizeBuffers</c> whenever at least one
/// native post-processing effect is enabled in GPose, and drives <see cref="PostFxPipeline"/> cleanly before the 2D HUD/ImGui draws.
/// </summary>
internal sealed unsafe class PostFxHost : IPostFxHost, IDisposable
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
    private DepthBackdropPass? backdropPass;
    private ParticlePass? particlePass;
    private ColorGradePass? colorGradePass;
    private string[] backdropFiles = [];
    private string[] spriteFiles = [];
    private string[] lutFiles = [];

    private Hook<OMSetRenderTargetsDelegate>? omHook;
    private Hook<PresentDelegate>? presentHook;
    private Hook<ResizeBuffersDelegate>? resizeHook;

    private nint targetDevice;
    private nint targetContext;
    private nint targetSwapChain;
    private PostFxPipeline? pipeline;
    private bool disposed;
    private bool hooksCreated;
    private bool hooksEnabled;

    // Framework -> Render thread snapshot
    private bool active;
    private bool bypassSnapshot;
    private PostFxFrameData currentFrame;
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
    private float smoothedFocusDist = 3.0f;
    private float lastFocusDistanceMeters = 3.0f;
    private float lastFocalLengthMm = 50.0f;
    private bool lastEyeTargetResolved;
    private bool lastBackdropImageLoaded;
    private string? lastBackdropProblem;
    private string? lastParticleProblem;
    private bool lastLutLoaded;
    private int lastLutSize;
    private string? lastGradeProblem;

    // Live frame diagnostics (zero render-thread allocation unless trace captured)
    public volatile bool ForcePresent;
    private volatile int traceRequested; // 0=idle, 1=armed, 2=recording, 3=done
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

    public PostFxHost(Func<bool> inGPose, HookFactory hooks, IPluginLog log, string? configFolder = null)
    {
        this.inGPose = inGPose;
        this.hooks = hooks;
        this.log = log;
        BackdropsFolder = configFolder != null ? Path.Combine(configFolder, "Backdrops") : null;
        SpritesFolder = configFolder != null ? Path.Combine(configFolder, "Sprites") : null;
        LutsFolder = configFolder != null ? Path.Combine(configFolder, "LUTs") : null;
        RefreshAssetLists();
    }

    public string? BackdropsFolder { get; }
    public string? SpritesFolder { get; }
    public string? LutsFolder { get; }
    public IReadOnlyList<string> BackdropFiles => backdropFiles;
    public IReadOnlyList<string> SpriteFiles => spriteFiles;
    public IReadOnlyList<string> LutFiles => lutFiles;
    public bool LastBackdropImageLoaded => lastBackdropImageLoaded;
    public string? LastBackdropProblem => lastBackdropProblem;
    public string? LastParticleProblem => lastParticleProblem;
    public bool LastLutLoaded => lastLutLoaded;
    public int LastLutSize => lastLutSize;
    public string? LastGradeProblem => lastGradeProblem;

    public void RefreshAssetLists()
    {
        backdropFiles = ScanFolder(BackdropsFolder, ".png", ".jpg", ".jpeg", ".bmp", ".webp", ".tif", ".tiff");
        spriteFiles = ScanFolder(SpritesFolder, ".png", ".jpg", ".jpeg", ".bmp", ".webp", ".tif", ".tiff");
        lutFiles = ScanFolder(LutsFolder, ".cube");
    }

    private static string[] ScanFolder(string? folder, params string[] extensions)
    {
        if (string.IsNullOrWhiteSpace(folder))
            return [];
        try
        {
            Directory.CreateDirectory(folder);
            return Directory.EnumerateFiles(folder)
                .Where(f => extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrEmpty(n))
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToArray()!;
        }
        catch (Exception)
        {
            return [];
        }
    }

    internal static string? ResolveAssetPath(string? file, string? folder)
    {
        if (string.IsNullOrWhiteSpace(file))
            return null;
        var trimmed = file.Trim();
        if (Path.IsPathRooted(trimmed))
            return trimmed;
        return folder != null ? Path.Combine(folder, Path.GetFileName(trimmed)) : null;
    }

    public HookStatus OMSetRenderTargetsHook { get; } = new("D3D11 OMSetRenderTargets (PostFX)", "Kernel.Device.D3D11DeviceContext[33]");
    public HookStatus PresentHook { get; } = new("DXGI Present (PostFX)", "Kernel.Device.SwapChain[8]");
    public HookStatus ResizeBuffersHook { get; } = new("DXGI ResizeBuffers (PostFX)", "Kernel.Device.SwapChain[13]");

    public bool InGPose => inGPose();
    public float LastFocusDistanceMeters => lastFocusDistanceMeters;
    public float LastFocalLengthMm => lastFocalLengthMm;
    public bool LastEyeTargetResolved => lastEyeTargetResolved;

    public PostFxStatus Status
    {
        get
        {
            var p = pipeline;
            return new PostFxStatus(
                hooksEnabled,
                lastWasPreUi,
                bypassSnapshot,
                p?.LastActivePassCount ?? 0,
                Interlocked.Read(ref framesRendered),
                Interlocked.Read(ref preUiFrames),
                Interlocked.Read(ref fallbackFrames),
                p?.Width ?? 0,
                p?.Height ?? 0,
                p?.LastRenderHadDepth ?? false,
                depthFellBack,
                lastProblem ?? p?.Problem);
        }
    }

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

    public void SyncHooks(bool anyActive)
    {
        if (disposed)
            return;
        if (!anyActive)
        {
            Disable();
            return;
        }
        EnsureHooks();
        if (hooksCreated && !hooksEnabled)
            EnableHooks();
    }

    public void Disable()
    {
        lock (stateLock)
        {
            active = false;
            bypassSnapshot = false;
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
            pipeline?.ReleaseTargets();
        }
    }

    /// <summary>
    /// Samples live FFXIV camera, depth target, and linked scene entities on the framework thread and publishes GPU constants.
    /// </summary>
    public void Tick(PostFxController controller, LightList lights, Func<int?, Vector3?>? resolveEyeWorld, float dt, float totalSeconds)
    {
        if (disposed)
            return;

        if (!controller.AnyEnabled || !inGPose())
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
        var (nearPlane, farPlane) = ReadPlanes();
        var depthSel = depthTarget.Read(DepthMode.WithHairStrands);
        var depthTex = depthSel is { Resource: not 0 } sel ? (nint)sel.Resource : 0;
        var depthScale = depthSel is { Width: > 0, Height: > 0, SceneWidth: > 0, SceneHeight: > 0 } ds
            ? new Vector2((float)ds.SceneWidth / ds.Width, (float)ds.SceneHeight / ds.Height)
            : Vector2.One;

        var isOrtho = camera is { Projection: var proj } && PoseGizmo.IsOrtho(proj);
        var reversedZ = !isOrtho;

        var invViewProj = Matrix4x4.Identity;
        var camPos = Vector3.Zero;
        if (camera is { View: var v, Projection: var p })
        {
            if (Matrix4x4.Invert(v * p, out var inv))
                invViewProj = inv;
            if (GameCamera.Position(v) is { } cp)
                camPos = cp;
        }

        var gr = controller.GodRays;
        Vector3? linkedLight = null;
        if (gr.Enabled && gr.SourceMode == GodRaySourceMode.Light && gr.LinkedLightId is { } lightId)
            linkedLight = lights.Read(lightId)?.Values.Position;

        var builtGodRays = GodRayMath.Build(
            gr,
            width,
            height,
            nearPlane,
            depthScale,
            hasDepth: depthTex != 0,
            reversedZ: reversedZ,
            camera: camera,
            linkedLightWorld: linkedLight);

        var dof = controller.BokehDof;
        var targetFocus = dof.ManualDistance;
        var eyeResolved = false;
        if (dof.Enabled && camera is { View: var camView })
        {
            switch (dof.FocusMode)
            {
                case DofFocusMode.TargetEyeAF:
                    if (resolveEyeWorld?.Invoke(dof.TargetActorIndex) is { } eyeWorld &&
                        DofMath.ViewDistance(eyeWorld, camView) is { } eyeDist)
                    {
                        targetFocus = Math.Clamp(eyeDist + dof.FocusOffset, 0.10f, 500f);
                        eyeResolved = true;
                    }
                    else
                    {
                        targetFocus = Math.Clamp(dof.ManualDistance + dof.FocusOffset, 0.10f, 500f);
                    }
                    break;
                case DofFocusMode.WorldSpot:
                    if (dof.HasWorldPos && DofMath.ViewDistance(dof.WorldPos, camView) is { } spotDist)
                        targetFocus = Math.Clamp(spotDist + dof.FocusOffset, 0.10f, 500f);
                    break;
                default:
                    targetFocus = Math.Clamp(dof.ManualDistance + dof.FocusOffset, 0.10f, 500f);
                    break;
            }
        }

        smoothedFocusDist = DofMath.SmoothDistance(smoothedFocusDist, targetFocus, dt, dof.FocusSmoothing);
        lastEyeTargetResolved = eyeResolved;

        var builtDof = DofMath.Build(
            dof,
            width,
            height,
            nearPlane,
            farPlane,
            depthScale,
            hasDepth: depthTex != 0,
            reversedZ: reversedZ,
            isOrtho: isOrtho,
            camera: camera,
            resolvedFocusMeters: smoothedFocusDist);

        lastFocusDistanceMeters = builtDof.FocusDistMeters;
        lastFocalLengthMm = builtDof.FocalLengthMm;

        var bd = controller.Backdrop;
        var bdPath = ResolveAssetPath(bd.ImageFile, BackdropsFolder);
        var builtBackdrop = BackdropMath.Build(
            bd,
            width,
            height,
            nearPlane,
            farPlane,
            depthScale,
            hasDepth: depthTex != 0,
            reversedZ: reversedZ,
            view: camera?.View ?? Matrix4x4.Identity);

        var cg = controller.ColorGrade;
        var lutPath = ResolveAssetPath(cg.LutFile, LutsFolder);
        var builtGrade = ColorGradeMath.Build(cg, width, height, totalSeconds);

        var dl = controller.DepthLighting;
        var fog = controller.HeightFog;
        var pt = controller.Particles;
        var bf = controller.BloomFlare;
        List<FogLightInput>? sceneLights = null;
        if ((fog.Enabled && fog.LinkLights) || (bf.Enabled && bf.EnableFlares) || (dl.Enabled && dl.RimEnabled && dl.RimLinkBrightestLight))
        {
            sceneLights = [];
            foreach (var view in lights.Views)
            {
                if (view.Hidden)
                    continue;
                if (lights.Read(view.Id) is { Values: var lv } && lv.Intensity > 1e-3f)
                    sceneLights.Add(new FogLightInput(lv.Position, lv.Color, lv.Intensity, lv.Range));
            }
        }

        FogLightInput? brightestLight = sceneLights is { Count: > 0 }
            ? sceneLights.OrderByDescending(l => l.Intensity).First()
            : null;
        var actorAnchor = pt.Enabled && pt.Anchor == ParticleAnchor.SelectedActor
            ? resolveEyeWorld?.Invoke(null)
            : null;

        var builtDl = DepthLightingMath.Build(
            dl, width, height, nearPlane, farPlane, depthScale, hasDepth: depthTex != 0, reversedZ: reversedZ, isOrtho: isOrtho,
            camera: camera, brightestLight: brightestLight);
        var builtFog = HeightFogMath.Build(
            fog, nearPlane, farPlane, depthScale, hasDepth: depthTex != 0, reversedZ: reversedZ, isOrtho: isOrtho,
            camera: camera, timeSeconds: totalSeconds, lights: sceneLights);
        var spritePath = ResolveAssetPath(pt.SpriteFile, SpritesFolder);
        var builtParticles = ParticleMath.Build(
            pt, width, height, nearPlane, farPlane, depthScale, hasDepth: depthTex != 0, reversedZ: reversedZ,
            camera: camera, actorAnchorWorld: actorAnchor, elapsedSeconds: totalSeconds);
        var builtBloom = BloomFlareMath.Build(
            bf, width, height, nearPlane, farPlane, depthScale, hasDepth: depthTex != 0, reversedZ: reversedZ,
            camera: camera, lights: sceneLights);

        var frame = new PostFxFrameData
        {
            Width = width,
            Height = height,
            NearPlane = nearPlane,
            FarPlane = farPlane,
            TimeSeconds = totalSeconds,
            DepthScale = depthScale,
            HasDepth = depthTex != 0,
            ReversedZ = reversedZ,
            IsOrtho = isOrtho,
            Bypass = controller.Bypass,
            View = camera?.View ?? Matrix4x4.Identity,
            Projection = camera?.Projection ?? Matrix4x4.Identity,
            InvViewProj = invViewProj,
            CameraPos = camPos,
            DepthLightingActive = dl.Enabled && depthTex != 0,
            DepthLighting = builtDl,
            BackdropActive = bd.Enabled && depthTex != 0,
            Backdrop = builtBackdrop,
            BackdropImagePath = bdPath,
            BackdropFit = bd.FitMode,
            BackdropImageScale = bd.ImageScale,
            HeightFogActive = fog.Enabled,
            HeightFog = builtFog,
            ParticlesActive = pt.Enabled,
            Particles = builtParticles,
            ParticleSpritePath = spritePath,
            GodRaysActive = gr.Enabled,
            GodRays = builtGodRays,
            BloomFlareActive = bf.Enabled,
            BloomFlare = builtBloom,
            DofActive = dof.Enabled && depthTex != 0 && !isOrtho,
            Dof = builtDof,
            ColorGradeActive = cg.Enabled,
            ColorGrade = builtGrade,
            LutFilePath = lutPath,
        };

        lastBackdropImageLoaded = backdropPass?.HasLoadedImage ?? false;
        lastBackdropProblem = backdropPass?.Problem;
        lastParticleProblem = particlePass?.Problem;
        lastLutLoaded = colorGradePass?.HasLoadedLut ?? false;
        lastLutSize = colorGradePass?.LoadedLutSize ?? 0;
        lastGradeProblem = colorGradePass?.Problem;

        lock (stateLock)
        {
            currentFrame = frame;
            bypassSnapshot = controller.Bypass;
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
            pipeline?.Dispose();
            pipeline = null;
            backdropPass = null;
            particlePass = null;
            colorGradePass = null;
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
            lastProblem = "Could not install D3D11/DXGI hooks for post-processing.";
            return;
        }

        if (pipeline == null)
        {
            pipeline = new PostFxPipeline(targetDevice);
            backdropPass = new DepthBackdropPass();
            particlePass = new ParticlePass();
            colorGradePass = new ColorGradePass();
            pipeline.Register(new DepthLightingPass());
            pipeline.Register(backdropPass);
            pipeline.Register(new HeightFogPass());
            pipeline.Register(particlePass);
            pipeline.Register(new GodRayPass());
            pipeline.Register(new BloomFlarePass());
            pipeline.Register(new BokehDofPass());
            pipeline.Register(colorGradePass);
        }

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
                RunPostFxPass(context, isPreUi: true);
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
                    RunPostFxPass(targetContext, isPreUi: false);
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
                    var p = pipeline;
                    lock (renderLock)
                    {
                        lastTrace = new FrameTraceSnapshot(
                            tracePrePresentBb,
                            tracePostPresentBb,
                            traceTargetDepth,
                            traceOmCount,
                            traceRanAtOmIndex,
                            traceRanAtPresent,
                            p?.LastBackbufferFormat ?? 0,
                            p?.LastBackbufferBindFlags ?? 0,
                            p?.LastBackbufferSamples ?? 0,
                            p?.LastDepthFormat ?? 0,
                            p?.LastDepthWidth ?? 0,
                            p?.LastDepthHeight ?? 0,
                            p?.LastDepthBindFlags ?? 0,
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
                    pipeline?.ReleaseTargets();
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

    private void RunPostFxPass(nint context, bool isPreUi)
    {
        PostFxFrameData frame;
        nint depthTex;
        lock (stateLock)
        {
            if (!active)
                return;
            frame = currentFrame;
            depthTex = currentDepthTex;
        }

        lock (renderLock)
        {
            if (disposed || pipeline == null || cachedBackbufferTex == 0)
                return;

            inOurRender = true;
            try
            {
                if (pipeline.Render(context, cachedBackbufferTex, depthTex, frame))
                {
                    Interlocked.Increment(ref framesRendered);
                    if (isPreUi)
                        Interlocked.Increment(ref preUiFrames);
                    else
                        Interlocked.Increment(ref fallbackFrames);
                    lastWasPreUi = isPreUi;
                    lastProblem = pipeline.Problem;
                }
                else
                {
                    lastProblem = pipeline.Problem;
                }
            }
            finally
            {
                inOurRender = false;
            }
        }
    }

    private static (float Near, float Far) ReadPlanes()
    {
        var mgr = CameraManager.Instance();
        if (mgr == null)
            return (0.1f, 1000f);
        var cam = mgr->GetActiveCamera();
        if (cam == null)
            return (0.1f, 1000f);
        var render = cam->CameraBase.SceneCamera.RenderCamera;
        if (render == null)
            return (0.1f, 1000f);
        var near = float.IsFinite(render->NearPlane) && render->NearPlane > 1e-4f ? render->NearPlane : 0.1f;
        var far = float.IsFinite(render->FarPlane) && render->FarPlane > near ? render->FarPlane : 1000f;
        return (near, far);
    }
}
