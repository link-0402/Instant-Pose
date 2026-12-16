using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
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
    private nint currentSolidDepthTex;
    private uint currentSceneWidth;
    private uint currentSceneHeight;
    private bool wantHdrCapture;
    private bool wantGBufCapture;
    private bool depthFellBack;

    // Render-thread per-frame Pre-UI state
    private nint cachedBackbufferTex;
    private bool seen3dThisFrame;
    private bool inBackbufferBlit;
    private bool renderedThisFrame;
    private readonly HdrCaptureTracker hdrTracker = new();
    private readonly GBufferCaptureTracker gbufTracker = new();
    private readonly GBufferCaptureTracker hairGBufTracker = new(captureLast: true);
    private HdrCaptureResources? hdrCapture;
    private GBufferCaptureResources? gbufCapture;
    private GBufferCaptureResources? hairGBufCapture;
    private nint hdrTrackedRtv0;
    private nint gbufTrackedRtv0, gbufTrackedRtv1, gbufTrackedRtv2;
    private nint hairGBufTrackedRtv0, hairGBufTrackedRtv1, hairGBufTrackedRtv2;

    // Telemetry
    private long framesRendered;
    private long preUiFrames;
    private long fallbackFrames;
    private bool lastWasPreUi;
    private string? lastProblem;
    private bool lastHdrActive;
    private uint lastHdrWidth, lastHdrHeight;
    private bool lastHdrFellBack;
    private bool lastSwapchainIsScRgb;
    private bool lastUsedNativeHdrOutput;
    private bool lastDlssActive;
    private bool lastDisplayHdrActive;
    private float lastDisplayMaxNits;
    private bool lastGBufActive;
    private uint lastGBufWidth, lastGBufHeight;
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

    // Native HDR screenshot capture queue
    private sealed record PendingHdrShot(HdrScreenshotFormat Format, string Path);
    private PendingHdrShot? pendingScreenshot;
    private int shotWaitFrames;
    private int hdrScreenshotSaving;
    private string? lastHdrScreenshotPath;
    private string? lastHdrScreenshotProblem;

    // Live frame diagnostics (zero render-thread allocation unless trace captured)
    public volatile bool ForcePresent;
    private volatile int traceRequested; // 0=idle, 1=armed, 2=recording, 3=done
    private nint tracePrePresentBb;
    private nint tracePostPresentBb;
    private nint traceTargetDepth;
    private int traceOmCount;
    private int traceRanAtOmIndex = -1;
    private bool traceRanAtPresent;
    private int tracePrevOmIndex = -1;
    private uint tracePrevNumViews;
    private bool tracePrevHadSceneDepth;
    private bool tracePrevHdrCandidate;
    private uint tracePrevWidth;
    private uint tracePrevHeight;
    private nint tracePrevRtv0, tracePrevRtv1, tracePrevRtv2, tracePrevRtv3, tracePrevRtv4, tracePrevDsvTex;
    private uint tracePrevFmt0, tracePrevFmt1, tracePrevFmt2, tracePrevFmt3, tracePrevFmt4;
    private nint traceLastHdrRtv0;
    private readonly OmTraceEntry[] traceBuffer = new OmTraceEntry[512];
    private readonly List<string> traceGBufSamples = new();
    private readonly List<string> traceHdrSamples = new();
    private FrameTraceSnapshot? lastTrace;

    [StructLayout(LayoutKind.Sequential)]
    private struct D3D11Box
    {
        public uint Left, Top, Front, Right, Bottom, Back;
    }

    public readonly record struct OmTraceEntry(
        int Index,
        uint NumViews,
        nint Rtv0Tex,
        nint DsvTex,
        bool IsBackbufferRtv0,
        bool IsDepthDsv,
        bool TriggeredHere,
        uint Rtv0Format = 0,
        uint Rtv0Width = 0,
        uint Rtv0Height = 0,
        uint Rtv0BindFlags = 0,
        uint Rtv1Format = 0,
        uint Rtv2Format = 0,
        uint Rtv3Format = 0);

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
        OmTraceEntry[] Entries,
        string[] GBufferSamples,
        string[] HdrSamples,
        NormalProbeResult? NormalProbe = null);

    public PostFxHost(Func<bool> inGPose, HookFactory hooks, IPluginLog log, string? configFolder = null)
    {
        this.inGPose = inGPose;
        this.hooks = hooks;
        this.log = log;
        BackdropsFolder = configFolder != null ? Path.Combine(configFolder, "Backdrops") : null;
        SpritesFolder = configFolder != null ? Path.Combine(configFolder, "Sprites") : null;
        LutsFolder = configFolder != null ? Path.Combine(configFolder, "LUTs") : null;
        var pics = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        DefaultHdrScreenshotsFolder = !string.IsNullOrWhiteSpace(pics)
            ? Path.Combine(pics, "InstantPose HDR")
            : (configFolder != null ? Path.Combine(configFolder, "HdrScreenshots") : Path.Combine(Path.GetTempPath(), "InstantPose HDR"));
        RefreshAssetLists();
    }

    public string? BackdropsFolder { get; }
    public string? SpritesFolder { get; }
    public string? LutsFolder { get; }
    public string DefaultHdrScreenshotsFolder { get; }
    public IReadOnlyList<string> BackdropFiles => backdropFiles;
    public IReadOnlyList<string> SpriteFiles => spriteFiles;
    public IReadOnlyList<string> LutFiles => lutFiles;
    public bool LastBackdropImageLoaded => lastBackdropImageLoaded;
    public string? LastBackdropProblem => lastBackdropProblem;
    public string? LastParticleProblem => lastParticleProblem;
    public bool LastLutLoaded => lastLutLoaded;
    public int LastLutSize => lastLutSize;
    public string? LastGradeProblem => lastGradeProblem;
    public bool HasPendingHdrScreenshot => Volatile.Read(ref pendingScreenshot) != null;
    public bool SwapchainIsScRgb => lastSwapchainIsScRgb;
    public bool LastUsedNativeHdrOutput => lastUsedNativeHdrOutput;
    public bool LastDlssActive => lastDlssActive;
    public bool LastDisplayHdrActive => lastDisplayHdrActive;
    public float LastDisplayMaxNits => lastDisplayMaxNits;
    public bool HdrScreenshotBusy => Volatile.Read(ref hdrScreenshotSaving) != 0;
    public string? LastHdrScreenshotPath => lastHdrScreenshotPath;
    public string? LastHdrScreenshotProblem => lastHdrScreenshotProblem;

    public string RequestHdrScreenshot(HdrScreenshotFormat format, string? customFolder = null, string? explicitPath = null)
    {
        var ext = format == HdrScreenshotFormat.OpenExr ? ".exr" : ".png";
        var folder = string.IsNullOrWhiteSpace(customFolder) ? DefaultHdrScreenshotsFolder : customFolder.Trim();
        var path = explicitPath ?? Path.Combine(folder, $"ffxiv_hdr_{DateTime.Now:yyyyMMdd_HHmmss_fff}{ext}");
        lastHdrScreenshotProblem = null;
        shotWaitFrames = 0;
        Interlocked.Exchange(ref pendingScreenshot, new PendingHdrShot(format, path));
        return path;
    }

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
                lastProblem ?? p?.Problem,
                lastHdrActive,
                lastHdrWidth,
                lastHdrHeight,
                lastHdrFellBack,
                lastGBufActive,
                lastGBufWidth,
                lastGBufHeight);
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
            currentSolidDepthTex = 0;
            wantHdrCapture = false;
            wantGBufCapture = false;
        }
        if (hooksEnabled)
            DisableHooks();

        lock (renderLock)
        {
            seen3dThisFrame = false;
            inBackbufferBlit = false;
            renderedThisFrame = false;
            lastWasPreUi = false;
            lastHdrActive = false;
            lastHdrWidth = 0;
            lastHdrHeight = 0;
            lastHdrFellBack = false;
            lastUsedNativeHdrOutput = false;
            lastGBufActive = false;
            lastGBufWidth = 0;
            lastGBufHeight = 0;
            ReleaseTrackedCapturePointers();
            hdrTracker.BeginFrame();
            gbufTracker.BeginFrame();
            hairGBufTracker.BeginFrame();
            hdrCapture?.ReleaseTargets();
            gbufCapture?.ReleaseTargets();
            hairGBufCapture?.ReleaseTargets();
            pipeline?.ReleaseTargets();
        }
    }

    /// <summary>
    /// Samples live FFXIV camera, depth target, and linked scene entities on the framework thread and publishes GPU constants.
    /// Runs in GPose for PostFX passes and outside GPose whenever Native HDR (or an HDR screenshot) is active.
    /// </summary>
    public void Tick(
        PostFxController controller,
        LightList lights,
        Func<int?, Vector3?>? resolveEyeWorld,
        float dt,
        float totalSeconds,
        NativeHdrSettings? nativeHdr = null,
        Resize.WrpHdrStatus? addonHdrStatus = null)
    {
        if (disposed)
            return;

        if (addonHdrStatus is { Size: > 0 } hs)
        {
            lastDisplayHdrActive = (hs.Flags & Resize.WrpHdrFlags.DisplayHdr) != 0;
            if (float.IsFinite(hs.DisplayMaxNits) && hs.DisplayMaxNits > 0f)
                lastDisplayMaxNits = hs.DisplayMaxNits;
            if ((hs.Flags & Resize.WrpHdrFlags.SwapchainScRgb) != 0)
                lastSwapchainIsScRgb = true;
        }

        var bbScRgb = DetectSwapchainIsScRgb() || (addonHdrStatus is { Size: > 0 } hs2 && (hs2.Flags & Resize.WrpHdrFlags.SwapchainScRgb) != 0);
        var nh = (nativeHdr ?? NativeHdrSettings.Default).Sanitize();
        var gposing = inGPose();
        var gposeFxActive = gposing && controller.AnyEnabled;
        var pendingShot = Volatile.Read(ref pendingScreenshot) != null;
        var nativeHdrWanted = (nh.Enabled && !nh.Bypass && bbScRgb) || pendingShot;

        if (!gposeFxActive && !nativeHdrWanted)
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

        var solidSel = depthTarget.Read(DepthMode.Solid);
        var solidDepthTex = solidSel is { Resource: not 0 } ssel ? (nint)ssel.Resource : 0;

        if (!gposeFxActive)
        {
            var sceneW0 = solidSel is { SceneWidth: > 0 } ssW ? ssW.SceneWidth : width;
            var sceneH0 = solidSel is { SceneHeight: > 0 } ssH ? ssH.SceneHeight : height;
            var dlss0 = sceneW0 > 0 && sceneH0 > 0 && (sceneW0 < width || sceneH0 < height);
            lastDlssActive = dlss0;
            var liveFrame = new PostFxFrameData
            {
                Width = width,
                Height = height,
                TimeSeconds = totalSeconds,
                DepthScale = Vector2.One,
                Bypass = false,
                UsePreTonemapHdr = true,
                HdrDebugView = nh.DebugView,
                NativeHdrActive = nh.Enabled && !nh.Bypass && bbScRgb,
                NativeHdr = NativeHdrMath.Build(nh, lastDisplayMaxNits),
                SwapchainIsScRgb = bbScRgb,
                DlssActive = dlss0,
            };

            lock (stateLock)
            {
                currentFrame = liveFrame;
                bypassSnapshot = nh.Bypass;
                currentDepthTex = solidDepthTex;
                currentSolidDepthTex = solidDepthTex;
                currentSceneWidth = sceneW0;
                currentSceneHeight = sceneH0;
                wantHdrCapture = true;
                wantGBufCapture = false;
                depthFellBack = false;
                active = true;
            }
            return;
        }

        var camera = GameCamera.Read();
        var (nearPlane, farPlane) = ReadPlanes();
        var depthSel = depthTarget.Read(DepthMode.WithHairStrands);
        var depthTex = depthSel is { Resource: not 0 } sel ? (nint)sel.Resource : 0;
        var sceneW = depthSel is { SceneWidth: > 0 } dsW ? dsW.SceneWidth : width;
        var sceneH = depthSel is { SceneHeight: > 0 } dsH ? dsH.SceneHeight : height;
        var eh = controller.EngineHooks;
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
        var sl = controller.ShaderLights;
        var ssgi = controller.Ssgi;
        var ssr = controller.Ssr;
        var wantGBuf = eh.CaptureGBuffer || dl.Enabled || sl.Enabled || ssgi.Enabled || ssr.Enabled;
        List<FogLightInput>? sceneLights = null;
        List<ShaderLightInput>? nativeShaderLights = null;
        if ((fog.Enabled && fog.LinkLights) || (bf.Enabled && bf.EnableFlares) || (dl.Enabled && dl.RimEnabled && dl.RimLinkBrightestLight) || (sl.Enabled && sl.IncludeNativeLights))
        {
            sceneLights = [];
            if (sl.Enabled && sl.IncludeNativeLights)
                nativeShaderLights = [];
            foreach (var view in lights.Views)
            {
                if (view.Hidden)
                    continue;
                if (lights.Read(view.Id) is { Values: var lv } && lv.Intensity > 1e-3f)
                {
                    sceneLights.Add(new FogLightInput(lv.Position, lv.Color, lv.Intensity, lv.Range));
                    if (nativeShaderLights != null)
                    {
                        var stype = (LightShapeId)lv.LightShape switch
                        {
                            LightShapeId.SpotLight => ShaderLightType.Spot,
                            LightShapeId.FlatLight => ShaderLightType.AreaSoftbox,
                            _ => ShaderLightType.Point,
                        };
                        var ldir = Vector3.Transform(-Vector3.UnitZ, lv.Rotation);
                        if (ldir.LengthSquared() < 1e-5f) ldir = -Vector3.UnitZ;
                        nativeShaderLights.Add(new ShaderLightInput(
                            stype, lv.Position, Vector3.Normalize(ldir), lv.Color, lv.Intensity, lv.Range,
                            Math.Clamp(lv.SpotLightAngleDegrees * 0.65f, 5f, 80f),
                            Math.Clamp(lv.SpotLightAngleDegrees, 10f, 88f)));
                    }
                }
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
        var builtShaderLights = ShaderLightsMath.Build(
            sl, width, height, nearPlane, farPlane, depthScale, Vector2.One, hasDepth: depthTex != 0, hasGBuffer: false,
            reversedZ: reversedZ, isOrtho: isOrtho, camera: camera, nativeLights: nativeShaderLights);
        var builtSsgi = SsgiMath.Build(
            ssgi, width, height, nearPlane, farPlane, depthScale, Vector2.One, hasDepth: depthTex != 0, hasGBuffer: false,
            reversedZ: reversedZ, isOrtho: isOrtho, camera: camera);
        var builtSsr = SsrMath.Build(
            ssr, width, height, nearPlane, farPlane, depthScale, Vector2.One, hasDepth: depthTex != 0, hasGBuffer: false,
            reversedZ: reversedZ, isOrtho: isOrtho, camera: camera);

        var dlss = sceneW > 0 && sceneH > 0 && (sceneW < width || sceneH < height);
        lastDlssActive = dlss;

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
            UsePreTonemapHdr = eh.UsePreTonemapHdr || nativeHdrWanted,
            HdrDebugView = eh.UsePreTonemapHdr && eh.HdrDebugView != HdrDebugView.Final ? eh.HdrDebugView : nh.DebugView,
            NativeHdrActive = nh.Enabled && !nh.Bypass && bbScRgb,
            NativeHdr = NativeHdrMath.Build(nh, lastDisplayMaxNits),
            SwapchainIsScRgb = bbScRgb,
            DlssActive = dlss,
            CaptureGBuffer = wantGBuf,
            GBufferDebugView = eh.GBufferDebugView,
            ShaderLightsActive = sl.Enabled && depthTex != 0 && builtShaderLights.LightCount > 0,
            ShaderLights = builtShaderLights,
            SsgiActive = ssgi.Enabled && depthTex != 0,
            Ssgi = builtSsgi,
            SsrActive = ssr.Enabled && depthTex != 0,
            Ssr = builtSsr,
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
            currentSolidDepthTex = solidDepthTex;
            currentSceneWidth = sceneW;
            currentSceneHeight = sceneH;
            wantHdrCapture = frame.UsePreTonemapHdr;
            wantGBufCapture = wantGBuf;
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
            ReleaseTrackedCapturePointers();
            hdrCapture?.Dispose();
            hdrCapture = null;
            gbufCapture?.Dispose();
            gbufCapture = null;
            hairGBufCapture?.Dispose();
            hairGBufCapture = null;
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
            pipeline.Register(new ShaderLightsPass());
            pipeline.Register(new SsgiPass());
            pipeline.Register(new SsrPass());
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
        ReleaseTraceTrackedTargets();
        ReleaseTrackedCapturePointers();
    }

    private bool DetectSwapchainIsScRgb()
    {
        var sc = targetSwapChain;
        if (sc == 0)
        {
            var kd = KernelDevice.Instance();
            if (kd != null && kd->SwapChain != null)
                sc = (nint)kd->SwapChain->DXGISwapChain;
        }
        if (sc != 0 && D3D11Interop.SwapChainGetBuffer(sc, 0, D3D11Interop.IidID3D11Texture2D, out var bb) >= 0 && bb != 0)
        {
            try
            {
                D3D11Interop.Texture2DGetDesc(bb, out var desc);
                lastSwapchainIsScRgb = desc.Format == D3D11Interop.DxgiFormatR16G16B16A16Float;
                return lastSwapchainIsScRgb;
            }
            finally
            {
                D3D11Interop.SafeRelease(ref bb);
            }
        }
        return lastSwapchainIsScRgb;
    }

    private void RefreshBackbufferPointer()
    {
        if (targetSwapChain == 0)
            return;
        if (D3D11Interop.SwapChainGetBuffer(targetSwapChain, 0, D3D11Interop.IidID3D11Texture2D, out var bb) >= 0 && bb != 0)
        {
            cachedBackbufferTex = bb;
            D3D11Interop.Texture2DGetDesc(bb, out var desc);
            lastSwapchainIsScRgb = desc.Format == D3D11Interop.DxgiFormatR16G16B16A16Float;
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
        nint solidDepthTex;
        uint sceneW;
        uint sceneH;
        bool needHdr;
        bool needGBuf;
        lock (stateLock)
        {
            isActive = active;
            depthTex = currentDepthTex;
            solidDepthTex = currentSolidDepthTex;
            sceneW = currentSceneWidth;
            sceneH = currentSceneHeight;
            needHdr = wantHdrCapture;
            needGBuf = wantGBufCapture;
        }

        if (!isActive)
        {
            orig(context, numViews, ppRenderTargetViews, pDepthStencilView);
            return;
        }

        nint rtv0Tex = 0, rtv1Tex = 0, rtv2Tex = 0, rtv3Tex = 0, rtv4Tex = 0;
        nint dsvTex = 0;
        uint fmt0 = 0, fmt1 = 0, fmt2 = 0, fmt3 = 0, fmt4 = 0, w0 = 0, h0 = 0, bind0 = 0;
        try
        {
            if (pDepthStencilView != 0)
                D3D11Interop.ViewGetResource(pDepthStencilView, out dsvTex);
            var tracing = traceRequested == 2;
            var hdrInspect = needHdr && !hdrTracker.CapturedThisFrame && !renderedThisFrame && seen3dThisFrame &&
                             (hdrTracker.TrackingRtv0 != 0 || (dsvTex == 0 && numViews == 1));
            var gbufInspect = needGBuf && !gbufTracker.CapturedThisFrame && !renderedThisFrame && solidDepthTex != 0 &&
                              (gbufTracker.Tracking || (dsvTex == solidDepthTex && numViews >= 4));
            var hairGBufInspect = needGBuf && !hairGBufTracker.CapturedThisFrame && !renderedThisFrame &&
                                  depthTex != 0 && depthTex != solidDepthTex &&
                                  (hairGBufTracker.Tracking || (dsvTex == depthTex && numViews >= 4));
            var needRtv0 = tracing || hdrInspect || gbufInspect || hairGBufInspect ||
                           (seen3dThisFrame && !renderedThisFrame && dsvTex == 0 && cachedBackbufferTex != 0);
            if (needRtv0 && ppRenderTargetViews != null && numViews > 0 && ppRenderTargetViews[0] != 0)
            {
                D3D11Interop.ViewGetResource(ppRenderTargetViews[0], out rtv0Tex);
                if ((tracing || hdrInspect || gbufInspect || hairGBufInspect) && TryGetTexture2DDesc(rtv0Tex, out var d0))
                {
                    fmt0 = d0.Format;
                    w0 = d0.Width;
                    h0 = d0.Height;
                    bind0 = d0.BindFlags;
                }
            }

            if ((tracing || gbufInspect || hairGBufInspect) && ppRenderTargetViews != null)
            {
                if (numViews > 1 && ppRenderTargetViews[1] != 0)
                {
                    D3D11Interop.ViewGetResource(ppRenderTargetViews[1], out rtv1Tex);
                    if (tracing && TryGetTexture2DDesc(rtv1Tex, out var d1)) fmt1 = d1.Format;
                }
                if (numViews > 2 && ppRenderTargetViews[2] != 0)
                {
                    D3D11Interop.ViewGetResource(ppRenderTargetViews[2], out rtv2Tex);
                    if (tracing && TryGetTexture2DDesc(rtv2Tex, out var d2)) fmt2 = d2.Format;
                }
                if (tracing && numViews > 3 && ppRenderTargetViews[3] != 0)
                {
                    D3D11Interop.ViewGetResource(ppRenderTargetViews[3], out rtv3Tex);
                    if (TryGetTexture2DDesc(rtv3Tex, out var d3)) fmt3 = d3.Format;
                }
                if (tracing && numViews > 4 && ppRenderTargetViews[4] != 0)
                {
                    D3D11Interop.ViewGetResource(ppRenderTargetViews[4], out rtv4Tex);
                    if (TryGetTexture2DDesc(rtv4Tex, out var d4)) fmt4 = d4.Format;
                }
            }

            if (tracing && tracePrevOmIndex >= 0 && (rtv0Tex != tracePrevRtv0 || dsvTex != tracePrevDsvTex || numViews != tracePrevNumViews))
                FlushPrevTraceSample(context);

            var minW = (uint)Math.Max(16, (int)(sceneW * 0.85f));
            var minH = (uint)Math.Max(16, (int)(sceneH * 0.85f));

            if (needHdr)
            {
                var hdrAct = hdrTracker.OnBind(
                    numViews, rtv0Tex, dsvTex, fmt0, w0, h0, cachedBackbufferTex, minW, minH,
                    seen3dThisFrame, renderedThisFrame, out _, out _, out _, out _);
                if (hdrAct == HdrBindAction.TrackCurrent && rtv0Tex != 0)
                {
                    D3D11Interop.SafeRelease(ref hdrTrackedRtv0);
                    D3D11Interop.AddRef(rtv0Tex);
                    hdrTrackedRtv0 = rtv0Tex;
                }
                else if (hdrAct == HdrBindAction.CopyTracked && hdrTrackedRtv0 != 0)
                {
                    lock (renderLock)
                    {
                        if (!disposed && targetDevice != 0)
                        {
                            hdrCapture ??= new HdrCaptureResources(targetDevice);
                            hdrCapture.CopyFrom(context, hdrTrackedRtv0);
                        }
                    }
                    D3D11Interop.SafeRelease(ref hdrTrackedRtv0);
                }
            }

            if (needGBuf)
            {
                var gbufAct = gbufTracker.OnBind(
                    numViews, rtv0Tex, rtv1Tex, rtv2Tex, dsvTex, w0, h0, solidDepthTex, minW, minH,
                    renderedThisFrame, out _, out _, out _);
                if (gbufAct == GBufferBindAction.TrackCurrent && rtv0Tex != 0 && rtv1Tex != 0 && rtv2Tex != 0)
                {
                    ReleaseGBufTrackedPointers();
                    D3D11Interop.AddRef(rtv0Tex);
                    D3D11Interop.AddRef(rtv1Tex);
                    D3D11Interop.AddRef(rtv2Tex);
                    gbufTrackedRtv0 = rtv0Tex;
                    gbufTrackedRtv1 = rtv1Tex;
                    gbufTrackedRtv2 = rtv2Tex;
                }
                else if (gbufAct == GBufferBindAction.CopyTracked && gbufTrackedRtv0 != 0 && gbufTrackedRtv1 != 0 && gbufTrackedRtv2 != 0)
                {
                    lock (renderLock)
                    {
                        if (!disposed && targetDevice != 0)
                        {
                            gbufCapture ??= new GBufferCaptureResources(targetDevice);
                            gbufCapture.CopyFrom(context, gbufTrackedRtv0, gbufTrackedRtv1, gbufTrackedRtv2);
                        }
                    }
                    ReleaseGBufTrackedPointers();
                }

                if (depthTex != 0 && depthTex != solidDepthTex)
                {
                    var hairAct = hairGBufTracker.OnBind(
                        numViews, rtv0Tex, rtv1Tex, rtv2Tex, dsvTex, w0, h0, depthTex, minW, minH,
                        renderedThisFrame, out _, out _, out _);
                    if (hairAct == GBufferBindAction.TrackCurrent && rtv0Tex != 0 && rtv1Tex != 0 && rtv2Tex != 0)
                    {
                        ReleaseHairGBufTrackedPointers();
                        D3D11Interop.AddRef(rtv0Tex);
                        D3D11Interop.AddRef(rtv1Tex);
                        D3D11Interop.AddRef(rtv2Tex);
                        hairGBufTrackedRtv0 = rtv0Tex;
                        hairGBufTrackedRtv1 = rtv1Tex;
                        hairGBufTrackedRtv2 = rtv2Tex;
                    }
                    else if (hairAct == GBufferBindAction.CopyTracked && hairGBufTrackedRtv0 != 0 && hairGBufTrackedRtv1 != 0 && hairGBufTrackedRtv2 != 0)
                    {
                        lock (renderLock)
                        {
                            if (!disposed && targetDevice != 0)
                            {
                                hairGBufCapture ??= new GBufferCaptureResources(targetDevice);
                                hairGBufCapture.CopyFrom(context, hairGBufTrackedRtv0, hairGBufTrackedRtv1, hairGBufTrackedRtv2);
                            }
                        }
                        ReleaseHairGBufTrackedPointers();
                    }
                }
            }

            var isBbPassWithoutDsv = cachedBackbufferTex != 0 && numViews == 1 && dsvTex == 0 && rtv0Tex == cachedBackbufferTex;

            if (tracing && traceOmCount < traceBuffer.Length)
            {
                traceBuffer[traceOmCount++] = new OmTraceEntry(
                    traceOmCount,
                    numViews,
                    rtv0Tex,
                    dsvTex,
                    rtv0Tex != 0 && rtv0Tex == cachedBackbufferTex,
                    dsvTex != 0 && depthTex != 0 && dsvTex == depthTex,
                    false,
                    fmt0,
                    w0,
                    h0,
                    bind0,
                    fmt1,
                    fmt2,
                    fmt3);
            }

            var isSceneDepth = dsvTex != 0 && ((depthTex != 0 && dsvTex == depthTex) || (depthTex == 0 && numViews >= 3));
            var isOffscreenSceneDepth = isSceneDepth && rtv0Tex != cachedBackbufferTex;

            // FFXIV sometimes clears/touches the backbuffer mid-scene before returning to offscreen scene depth (#39 -> #40),
            // whereas Character Select draws directly into [BB] with scene depth (#107) before final UI (#111).
            if (isOffscreenSceneDepth)
            {
                inBackbufferBlit = false;
            }
            else if (!ForcePresent && inBackbufferBlit && !renderedThisFrame && !isBbPassWithoutDsv && cachedBackbufferTex != 0)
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
            var isSceneDepth = dsvTex != 0 && ((depthTex != 0 && dsvTex == depthTex) || (depthTex == 0 && numViews >= 3));
            if (isSceneDepth)
                seen3dThisFrame = true;
            else if (dsvTex == 0 && seen3dThisFrame && !renderedThisFrame && numViews == 1 && cachedBackbufferTex != 0 && rtv0Tex == cachedBackbufferTex)
                inBackbufferBlit = true;

            if (traceRequested == 2 && traceOmCount > 0)
            {
                var bbW = pipeline is { Width: > 0 } ? (uint)pipeline.Width : 3440u;
                var gbufCand = dsvTex != 0 && numViews >= 3 && w0 >= bbW && traceGBufSamples.Count < 24;
                var hdrCand = !renderedThisFrame && numViews >= 1 && rtv0Tex != 0 && rtv0Tex != cachedBackbufferTex && (fmt0 == 10 || fmt0 == 26 || fmt0 == 24) && w0 >= bbW && traceHdrSamples.Count < 80;
                if (tracePrevOmIndex >= 0)
                {
                    tracePrevOmIndex = traceOmCount;
                    if (gbufCand) tracePrevHadSceneDepth = true;
                    if (hdrCand) tracePrevHdrCandidate = true;
                }
                else if (gbufCand || hdrCand)
                {
                    tracePrevOmIndex = traceOmCount;
                    tracePrevNumViews = numViews;
                    tracePrevHadSceneDepth = gbufCand;
                    tracePrevHdrCandidate = hdrCand;
                    tracePrevWidth = w0;
                    tracePrevHeight = h0;
                    tracePrevFmt0 = fmt0;
                    tracePrevFmt1 = fmt1;
                    tracePrevFmt2 = fmt2;
                    tracePrevFmt3 = fmt3;
                    tracePrevFmt4 = fmt4;
                    tracePrevDsvTex = dsvTex;
                    tracePrevRtv0 = rtv0Tex; rtv0Tex = 0;
                    tracePrevRtv1 = rtv1Tex; rtv1Tex = 0;
                    tracePrevRtv2 = rtv2Tex; rtv2Tex = 0;
                    tracePrevRtv3 = rtv3Tex; rtv3Tex = 0;
                    tracePrevRtv4 = rtv4Tex; rtv4Tex = 0;
                }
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
            D3D11Interop.SafeRelease(ref rtv1Tex);
            D3D11Interop.SafeRelease(ref rtv2Tex);
            D3D11Interop.SafeRelease(ref rtv3Tex);
            D3D11Interop.SafeRelease(ref rtv4Tex);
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

                NormalProbeResult? normalProbe = null;
                if (traceRequested == 2)
                {
                    if (tracePrevOmIndex >= 0)
                        FlushPrevTraceSample(targetContext);
                    normalProbe = SampleCenterNormalProbe(targetContext);
                    tracePostPresentBb = cachedBackbufferTex;
                    var count = Math.Min(traceOmCount, traceBuffer.Length);
                    var copy = new OmTraceEntry[count];
                    Array.Copy(traceBuffer, copy, count);
                    var gbufCopy = traceGBufSamples.ToArray();
                    var hdrCopy = traceHdrSamples.ToArray();
                    traceGBufSamples.Clear();
                    traceHdrSamples.Clear();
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
                            copy,
                            gbufCopy,
                            hdrCopy,
                            normalProbe);
                        traceRequested = 3;
                    }
                }
                else if (traceRequested == 1)
                {
                    ReleaseTraceTrackedTargets();
                    traceLastHdrRtv0 = 0;
                    traceOmCount = 0;
                    traceRanAtOmIndex = -1;
                    traceRanAtPresent = false;
                    traceGBufSamples.Clear();
                    traceHdrSamples.Clear();
                    traceRequested = 2;
                }

                ReleaseTrackedCapturePointers();
                hdrTracker.BeginFrame();
                gbufTracker.BeginFrame();
                hairGBufTracker.BeginFrame();
                hdrCapture?.BeginFrame();
                gbufCapture?.BeginFrame();
                hairGBufCapture?.BeginFrame();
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
                    ReleaseTraceTrackedTargets();
                    ReleaseTrackedCapturePointers();
                    hdrTracker.BeginFrame();
                    gbufTracker.BeginFrame();
                    hairGBufTracker.BeginFrame();
                    hdrCapture?.ReleaseTargets();
                    gbufCapture?.ReleaseTargets();
                    hairGBufCapture?.ReleaseTargets();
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

    private static bool TryGetTexture2DDesc(nint resource, out D3D11Interop.D3D11Texture2DDesc desc)
    {
        desc = default;
        if (resource == 0)
            return false;
        uint dim = 0;
        ((delegate* unmanaged[Stdcall]<nint, uint*, void>)D3D11Interop.VtblSlot(resource, 7))(resource, &dim);
        if (dim != 3) // D3D11_RESOURCE_DIMENSION_TEXTURE2D
            return false;
        D3D11Interop.Texture2DGetDesc(resource, out desc);
        return true;
    }

    private void ReleaseTraceTrackedTargets()
    {
        tracePrevOmIndex = -1;
        tracePrevNumViews = 0;
        tracePrevHadSceneDepth = false;
        tracePrevHdrCandidate = false;
        tracePrevDsvTex = 0;
        D3D11Interop.SafeRelease(ref tracePrevRtv0);
        D3D11Interop.SafeRelease(ref tracePrevRtv1);
        D3D11Interop.SafeRelease(ref tracePrevRtv2);
        D3D11Interop.SafeRelease(ref tracePrevRtv3);
        D3D11Interop.SafeRelease(ref tracePrevRtv4);
    }

    private void FlushPrevTraceSample(nint ctx)
    {
        try
        {
            if (tracePrevOmIndex < 0)
                return;

            if (tracePrevHadSceneDepth && tracePrevNumViews >= 3 && traceGBufSamples.Count < 24)
            {
                var sb = new System.Text.StringBuilder();
                sb.Append($"#{tracePrevOmIndex} ({tracePrevWidth}x{tracePrevHeight}, dsv=0x{tracePrevDsvTex:X}, views={tracePrevNumViews}):");
                nint[] texs = [tracePrevRtv0, tracePrevRtv1, tracePrevRtv2, tracePrevRtv3, tracePrevRtv4];
                uint[] fmts = [tracePrevFmt0, tracePrevFmt1, tracePrevFmt2, tracePrevFmt3, tracePrevFmt4];
                var count = (int)Math.Min(tracePrevNumViews, 5);
                for (var i = 0; i < count; i++)
                {
                    if (texs[i] != 0)
                        sb.Append($" RT{i}(0x{texs[i]:X},fmt={fmts[i]})={SampleTexCenterStats(ctx, texs[i])}");
                }
                traceGBufSamples.Add(sb.ToString());
            }

            if (tracePrevHdrCandidate && tracePrevRtv0 != 0 && traceHdrSamples.Count < 80
                && (tracePrevOmIndex >= 210 || tracePrevRtv0 != traceLastHdrRtv0))
            {
                traceLastHdrRtv0 = tracePrevRtv0;
                traceHdrSamples.Add(
                    $"#{tracePrevOmIndex} ({tracePrevWidth}x{tracePrevHeight}, rtv0=0x{tracePrevRtv0:X}, fmt={tracePrevFmt0}, dsv=0x{tracePrevDsvTex:X}, views={tracePrevNumViews}): {SampleTexCenterStats(ctx, tracePrevRtv0)}");
            }
        }
        finally
        {
            ReleaseTraceTrackedTargets();
        }
    }

    private string SampleTexCenterStats(nint ctx, nint srcTex)
    {
        if (targetDevice == 0 || ctx == 0 || srcTex == 0)
            return "unavail";
        if (!TryGetTexture2DDesc(srcTex, out var desc))
            return "not-tex2d";
        if (desc.SampleDesc.Count > 1)
            return $"msaa={desc.SampleDesc.Count}";
        if (desc.Width < 16 || desc.Height < 16)
            return $"tiny={desc.Width}x{desc.Height}";

        uint copyW = desc.Width;
        const uint copyH = 3;
        var stDesc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = copyW,
            Height = copyH,
            MipLevels = 1,
            ArraySize = 1,
            Format = desc.Format,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Interop.D3D11UsageStaging,
            BindFlags = 0,
            CpuAccessFlags = D3D11Interop.D3D11CpuAccessRead,
            MiscFlags = 0,
        };

        nint staging = 0;
        var mappedOk = false;
        try
        {
            var hr = D3D11Interop.DeviceCreateTexture2D(targetDevice, in stDesc, null, out staging);
            if (hr < 0 || staging == 0)
                return $"create-hr=0x{hr:X}";

            uint[] rows = [desc.Height / 4, desc.Height / 2, (desc.Height * 3) / 4];
            for (uint i = 0; i < copyH; i++)
            {
                var y = rows[i];
                var box = new D3D11Box { Left = 0, Top = y, Front = 0, Right = copyW, Bottom = y + 1, Back = 1 };
                D3D11Interop.ContextCopySubresourceRegion(ctx, staging, 0, 0, i, 0, srcTex, 0, (nint)(&box));
            }

            var mapHr = D3D11Interop.ContextMap(ctx, staging, 0, D3D11Interop.D3D11MapRead, 0, out var mapped);
            if (mapHr < 0 || mapped.Data == 0)
                return $"map-hr=0x{mapHr:X}";
            mappedOk = true;

            float cr = 0, cg = 0, cb = 0, ca = 0;
            float minR = float.MaxValue, minG = float.MaxValue, minB = float.MaxValue, minA = float.MaxValue;
            float maxR = float.MinValue, maxG = float.MinValue, maxB = float.MinValue, maxA = float.MinValue;
            int gt1 = 0, neg = 0;
            int cx = (int)(copyW / 2);
            for (var y = 0; y < copyH; y++)
            {
                var row = (byte*)mapped.Data + y * (int)mapped.RowPitch;
                for (var x = 0; x < (int)copyW; x++)
                {
                    if (!TryDecodePixel(desc.Format, row, x, out var r, out var g, out var b, out var a))
                        return $"fmt={desc.Format}";
                    if (y == 1 && x == cx) { cr = r; cg = g; cb = b; ca = a; }
                    if (r < minR) minR = r; if (g < minG) minG = g; if (b < minB) minB = b; if (a < minA) minA = a;
                    if (r > maxR) maxR = r; if (g > maxG) maxG = g; if (b > maxB) maxB = b; if (a > maxA) maxA = a;
                    if (MathF.Max(r, MathF.Max(g, b)) > 1.001f) gt1++;
                    if (MathF.Min(r, MathF.Min(g, b)) < -0.001f) neg++;
                }
            }
            return string.Format(
                CultureInfo.InvariantCulture,
                "ctr=({0:F3},{1:F3},{2:F3},{3:F3}) min=({4:F2},{5:F2},{6:F2},{7:F2}) max=({8:F2},{9:F2},{10:F2},{11:F2}) gt1={12} neg={13}",
                cr, cg, cb, ca, minR, minG, minB, minA, maxR, maxG, maxB, maxA, gt1, neg);
        }
        finally
        {
            if (mappedOk && staging != 0)
                D3D11Interop.ContextUnmap(ctx, staging, 0);
            D3D11Interop.SafeRelease(ref staging);
        }
    }

    private static bool TryDecodePixel(uint fmt, byte* row, int x, out float r, out float g, out float b, out float a)
    {
        r = g = b = a = 0f;
        switch (fmt)
        {
            case 2: // R32G32B32A32_FLOAT
            {
                var p = (float*)(row + x * 16);
                r = p[0]; g = p[1]; b = p[2]; a = p[3];
                return true;
            }
            case 10: // R16G16B16A16_FLOAT
            {
                var p = (ushort*)(row + x * 8);
                r = (float)BitConverter.UInt16BitsToHalf(p[0]);
                g = (float)BitConverter.UInt16BitsToHalf(p[1]);
                b = (float)BitConverter.UInt16BitsToHalf(p[2]);
                a = (float)BitConverter.UInt16BitsToHalf(p[3]);
                return true;
            }
            case 11: // R16G16B16A16_UNORM
            {
                var p = (ushort*)(row + x * 8);
                r = p[0] / 65535f; g = p[1] / 65535f; b = p[2] / 65535f; a = p[3] / 65535f;
                return true;
            }
            case 13: // R16G16B16A16_SNORM
            {
                var p = (short*)(row + x * 8);
                r = Math.Clamp(p[0] / 32767f, -1f, 1f);
                g = Math.Clamp(p[1] / 32767f, -1f, 1f);
                b = Math.Clamp(p[2] / 32767f, -1f, 1f);
                a = Math.Clamp(p[3] / 32767f, -1f, 1f);
                return true;
            }
            case 24: // R10G10B10A2_UNORM
            {
                var v = *(uint*)(row + x * 4);
                r = (v & 0x3FFu) / 1023f;
                g = ((v >> 10) & 0x3FFu) / 1023f;
                b = ((v >> 20) & 0x3FFu) / 1023f;
                a = ((v >> 30) & 0x3u) / 3f;
                return true;
            }
            case 26: // R11G11B10_FLOAT
            {
                var v = *(uint*)(row + x * 4);
                r = UnpackFloat11(v & 0x7FFu);
                g = UnpackFloat11((v >> 11) & 0x7FFu);
                b = UnpackFloat10((v >> 22) & 0x3FFu);
                a = 1f;
                return true;
            }
            case 28: // R8G8B8A8_UNORM
            case 29: // R8G8B8A8_UNORM_SRGB
            {
                var p = row + x * 4;
                r = p[0] / 255f; g = p[1] / 255f; b = p[2] / 255f; a = p[3] / 255f;
                return true;
            }
            case 31: // R8G8B8A8_SNORM
            {
                var p = (sbyte*)(row + x * 4);
                r = Math.Clamp(p[0] / 127f, -1f, 1f);
                g = Math.Clamp(p[1] / 127f, -1f, 1f);
                b = Math.Clamp(p[2] / 127f, -1f, 1f);
                a = Math.Clamp(p[3] / 127f, -1f, 1f);
                return true;
            }
            case 34: // R16G16_FLOAT
            {
                var p = (ushort*)(row + x * 4);
                r = (float)BitConverter.UInt16BitsToHalf(p[0]);
                g = (float)BitConverter.UInt16BitsToHalf(p[1]);
                return true;
            }
            case 41: // R32_FLOAT
                r = *(float*)(row + x * 4);
                return true;
            case 54: // R16_FLOAT
                r = (float)BitConverter.UInt16BitsToHalf(*(ushort*)(row + x * 2));
                return true;
            case 87: // B8G8R8A8_UNORM
            case 91: // B8G8R8A8_UNORM_SRGB
            {
                var p = row + x * 4;
                b = p[0] / 255f; g = p[1] / 255f; r = p[2] / 255f; a = p[3] / 255f;
                return true;
            }
            default:
                return false;
        }
    }

    private static float UnpackFloat11(uint bits)
    {
        var exp = (int)((bits >> 6) & 0x1Fu);
        var man = (int)(bits & 0x3Fu);
        if (exp == 0) return man == 0 ? 0f : man / 64f * MathF.Pow(2f, -14);
        if (exp == 31) return man == 0 ? float.PositiveInfinity : float.NaN;
        return (1f + man / 64f) * MathF.Pow(2f, exp - 15);
    }

    private static float UnpackFloat10(uint bits)
    {
        var exp = (int)((bits >> 5) & 0x1Fu);
        var man = (int)(bits & 0x1Fu);
        if (exp == 0) return man == 0 ? 0f : man / 32f * MathF.Pow(2f, -14);
        if (exp == 31) return man == 0 ? float.PositiveInfinity : float.NaN;
        return (1f + man / 32f) * MathF.Pow(2f, exp - 15);
    }

    private void ReleaseGBufTrackedPointers()
    {
        D3D11Interop.SafeRelease(ref gbufTrackedRtv0);
        D3D11Interop.SafeRelease(ref gbufTrackedRtv1);
        D3D11Interop.SafeRelease(ref gbufTrackedRtv2);
    }

    private void ReleaseHairGBufTrackedPointers()
    {
        D3D11Interop.SafeRelease(ref hairGBufTrackedRtv0);
        D3D11Interop.SafeRelease(ref hairGBufTrackedRtv1);
        D3D11Interop.SafeRelease(ref hairGBufTrackedRtv2);
    }

    private void ReleaseTrackedCapturePointers()
    {
        D3D11Interop.SafeRelease(ref hdrTrackedRtv0);
        ReleaseGBufTrackedPointers();
        ReleaseHairGBufTrackedPointers();
    }

    private NormalProbeResult? SampleCenterNormalProbe(nint ctx)
    {
        nint normTex = 0;
        uint normW = 0, normH = 0;
        nint depthTex;
        uint sceneW, sceneH;
        Matrix4x4 camView, camProj;
        float nearPlane, farPlane;
        lock (stateLock)
        {
            depthTex = currentSolidDepthTex != 0 ? currentSolidDepthTex : currentDepthTex;
            sceneW = currentSceneWidth;
            sceneH = currentSceneHeight;
            camView = currentFrame.View;
            camProj = currentFrame.Projection;
            nearPlane = currentFrame.NearPlane;
            farPlane = currentFrame.FarPlane;
        }
        lock (renderLock)
        {
            if (gbufCapture is { HasCaptureThisFrame: true, NormalTex: not 0 } g)
            {
                normTex = g.NormalTex;
                normW = g.Width;
                normH = g.Height;
            }
        }
        if (targetDevice == 0 || ctx == 0 || normTex == 0 || depthTex == 0 || normW < 16 || normH < 16)
            return null;

        if (!TrySampleSinglePixel(ctx, normTex, normW / 2, normH / 2, out var normRgb, out _))
            return new NormalProbeResult(Vector3.Zero, Vector3.Zero, Vector3.Zero, 0f, 0f, 0f, Vector3.Zero, "Ambiguous", false, "Failed reading GBuffer RT0 center pixel.");

        if (!TryGetTexture2DDesc(depthTex, out var dDesc) || dDesc.SampleDesc.Count > 1 || dDesc.Width < 16 || dDesc.Height < 16)
            return new NormalProbeResult(Vector3.Zero, Vector3.Zero, Vector3.Zero, 0f, 0f, 0f, Vector3.Zero, "Ambiguous", false, "Unsupported depth texture for normal probe.");

        var activeDw = sceneW > 0 ? Math.Min(sceneW, dDesc.Width) : dDesc.Width;
        var activeDh = sceneH > 0 ? Math.Min(sceneH, dDesc.Height) : dDesc.Height;
        var cx = (uint)Math.Clamp((int)activeDw / 2, 1, (int)dDesc.Width - 2);
        var cy = (uint)Math.Clamp((int)activeDh / 2, 1, (int)dDesc.Height - 2);
        if (!TrySampleDepthPatch3x3(ctx, depthTex, dDesc.Width, dDesc.Height, dDesc.Format, cx, cy, out var dPatch))
            return new NormalProbeResult(Vector3.Zero, Vector3.Zero, Vector3.Zero, 0f, 0f, 0f, Vector3.Zero, "Ambiguous", false, $"Unsupported depth fmt={dDesc.Format}.");

        var zCraw = dPatch[4];
        if (zCraw <= 1e-5f)
            return new NormalProbeResult(Vector3.Normalize(normRgb * 2f - Vector3.One), Vector3.Zero, Vector3.Zero, 0f, 0f, 0f, Vector3.Zero, "Ambiguous", false, "Center pixel is sky; aim camera center at geometry or actor.");

        var invProjX = MathF.Abs(camProj.M11) > 1e-5f ? 1f / camProj.M11 : 1f;
        var invProjY = MathF.Abs(camProj.M22) > 1e-5f ? 1f / camProj.M22 : 1f;
        float ToViewZ(float raw) => raw <= 1e-5f ? farPlane : Math.Clamp(nearPlane / raw, nearPlane, farPlane);
        Vector3 ViewPosAt(uint px, uint py, float raw)
        {
            var uvx = (px + 0.5f) / Math.Max(1u, activeDw);
            var uvy = (py + 0.5f) / Math.Max(1u, activeDh);
            var ndcx = uvx * 2f - 1f;
            var ndcy = 1f - uvy * 2f;
            var lz = ToViewZ(raw);
            return new Vector3(ndcx * invProjX * lz, ndcy * invProjY * lz, -lz);
        }

        var zC = ToViewZ(dPatch[4]);
        var zL = ToViewZ(dPatch[3]);
        var zR = ToViewZ(dPatch[5]);
        var zU = ToViewZ(dPatch[1]);
        var zD = ToViewZ(dPatch[7]);
        var pC = ViewPosAt(cx, cy, dPatch[4]);
        var pL = ViewPosAt(cx - 1, cy, dPatch[3]);
        var pR = ViewPosAt(cx + 1, cy, dPatch[5]);
        var pU = ViewPosAt(cx, cy - 1, dPatch[1]);
        var pD = ViewPosAt(cx, cy + 1, dPatch[7]);
        var dx = MathF.Abs(zR - zC) < MathF.Abs(zC - zL) ? (pR - pC) : (pC - pL);
        var dy = MathF.Abs(zU - zC) < MathF.Abs(zC - zD) ? (pU - pC) : (pC - pD);
        var depthN = Vector3.Cross(dx, dy);
        if (depthN.LengthSquared() < 1e-12f)
            return new NormalProbeResult(Vector3.Zero, Vector3.Zero, Vector3.Zero, 0f, 0f, 0f, Vector3.Zero, "Ambiguous", false, "Degenerate depth gradient at center pixel.");

        return GBufferNormalProbe.Analyze(normRgb, Vector3.Normalize(depthN), camView);
    }

    private bool TrySampleSinglePixel(nint ctx, nint srcTex, uint x, uint y, out Vector3 rgb, out float a)
    {
        rgb = Vector3.Zero;
        a = 0f;
        if (!TryGetTexture2DDesc(srcTex, out var desc))
            return false;
        var stDesc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = 1, Height = 1, MipLevels = 1, ArraySize = 1, Format = desc.Format,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Interop.D3D11UsageStaging, CpuAccessFlags = D3D11Interop.D3D11CpuAccessRead,
        };
        nint staging = 0;
        var mappedOk = false;
        try
        {
            if (D3D11Interop.DeviceCreateTexture2D(targetDevice, in stDesc, null, out staging) < 0 || staging == 0)
                return false;
            var box = new D3D11Box { Left = x, Top = y, Front = 0, Right = x + 1, Bottom = y + 1, Back = 1 };
            D3D11Interop.ContextCopySubresourceRegion(ctx, staging, 0, 0, 0, 0, srcTex, 0, (nint)(&box));
            if (D3D11Interop.ContextMap(ctx, staging, 0, D3D11Interop.D3D11MapRead, 0, out var mapped) < 0 || mapped.Data == 0)
                return false;
            mappedOk = true;
            if (!TryDecodePixel(desc.Format, (byte*)mapped.Data, 0, out var r, out var g, out var b, out a))
                return false;
            rgb = new Vector3(r, g, b);
            return true;
        }
        finally
        {
            if (mappedOk && staging != 0) D3D11Interop.ContextUnmap(ctx, staging, 0);
            D3D11Interop.SafeRelease(ref staging);
        }
    }

    private bool TrySampleDepthPatch3x3(nint ctx, nint depthTex, uint width, uint height, uint fmt, uint cx, uint cy, out float[] vals)
    {
        vals = new float[9];
        var stDesc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = width, Height = height, MipLevels = 1, ArraySize = 1, Format = fmt,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Interop.D3D11UsageStaging, CpuAccessFlags = D3D11Interop.D3D11CpuAccessRead,
        };
        nint staging = 0;
        var mappedOk = false;
        try
        {
            if (D3D11Interop.DeviceCreateTexture2D(targetDevice, in stDesc, null, out staging) < 0 || staging == 0)
                return false;
            // D3D11 requires full-subresource CopyResource for BindDepthStencil resources (sub-box CopySubresourceRegion is dropped).
            D3D11Interop.ContextCopyResource(ctx, staging, depthTex);
            if (D3D11Interop.ContextMap(ctx, staging, 0, D3D11Interop.D3D11MapRead, 0, out var mapped) < 0 || mapped.Data == 0)
                return false;
            mappedOk = true;
            for (var py = 0; py < 3; py++)
            {
                var row = (byte*)mapped.Data + ((int)cy - 1 + py) * (int)mapped.RowPitch;
                for (var px = 0; px < 3; px++)
                {
                    var x = (int)cx - 1 + px;
                    vals[py * 3 + px] = fmt switch
                    {
                        D3D11Interop.DxgiFormatR24G8Typeless or D3D11Interop.DxgiFormatD24UnormS8Uint or D3D11Interop.DxgiFormatR24UnormX8Typeless
                            => (*(uint*)(row + x * 4) & 0x00FFFFFFu) / 16777215f,
                        D3D11Interop.DxgiFormatR32Typeless or D3D11Interop.DxgiFormatD32Float or D3D11Interop.DxgiFormatR32Float
                            => *(float*)(row + x * 4),
                        D3D11Interop.DxgiFormatR32G8X24Typeless or D3D11Interop.DxgiFormatD32FloatS8X24Uint or D3D11Interop.DxgiFormatR32FloatX8X24Typeless
                            => *(float*)(row + x * 8),
                        D3D11Interop.DxgiFormatR16Typeless or D3D11Interop.DxgiFormatD16Unorm or D3D11Interop.DxgiFormatR16Unorm
                            => *(ushort*)(row + x * 2) / 65535f,
                        _ => -1f,
                    };
                    if (vals[py * 3 + px] < 0f)
                        return false;
                }
            }
            return true;
        }
        finally
        {
            if (mappedOk && staging != 0) D3D11Interop.ContextUnmap(ctx, staging, 0);
            D3D11Interop.SafeRelease(ref staging);
        }
    }

    private void RunPostFxPass(nint context, bool isPreUi)
    {
        PostFxFrameData frame;
        nint depthTex;
        nint solidDepthTex;
        uint sceneW, sceneH;
        lock (stateLock)
        {
            if (!active)
                return;
            frame = currentFrame;
            depthTex = currentDepthTex;
            solidDepthTex = currentSolidDepthTex;
            sceneW = currentSceneWidth;
            sceneH = currentSceneHeight;
        }

        lock (renderLock)
        {
            if (disposed || pipeline == null || cachedBackbufferTex == 0)
                return;

            var hdrReady = frame.UsePreTonemapHdr && hdrCapture is { HasCaptureThisFrame: true, Srv: not 0 };
            var gbufReady = frame.CaptureGBuffer && gbufCapture is { HasCaptureThisFrame: true, NormalSrv: not 0 };
            var hairGBufReady = frame.CaptureGBuffer && hairGBufCapture is { HasCaptureThisFrame: true, NormalSrv: not 0 };
            var hdrScale = hdrReady && sceneW > 0 && sceneH > 0 && hdrCapture!.Width > 0 && hdrCapture.Height > 0
                ? new Vector2(Math.Clamp((float)sceneW / hdrCapture.Width, 0.05f, 1f), Math.Clamp((float)sceneH / hdrCapture.Height, 0.05f, 1f))
                : Vector2.One;
            var gbufScale = gbufReady && sceneW > 0 && sceneH > 0 && gbufCapture!.Width > 0 && gbufCapture.Height > 0
                ? new Vector2(Math.Clamp((float)sceneW / gbufCapture.Width, 0.05f, 1f), Math.Clamp((float)sceneH / gbufCapture.Height, 0.05f, 1f))
                : Vector2.One;
            var hairGBufScale = hairGBufReady && sceneW > 0 && sceneH > 0 && hairGBufCapture!.Width > 0 && hairGBufCapture.Height > 0
                ? new Vector2(Math.Clamp((float)sceneW / hairGBufCapture.Width, 0.05f, 1f), Math.Clamp((float)sceneH / hairGBufCapture.Height, 0.05f, 1f))
                : Vector2.One;
            var captures = new PostFxCaptureInputs
            {
                HdrSrv = hdrReady ? hdrCapture!.Srv : 0,
                HdrWidth = hdrReady ? hdrCapture!.Width : 0,
                HdrHeight = hdrReady ? hdrCapture!.Height : 0,
                HdrScale = hdrScale,
                GBufferNormalSrv = gbufReady ? gbufCapture!.NormalSrv : 0,
                GBufferMaterialSrv = gbufReady ? gbufCapture!.MaterialSrv : 0,
                GBufferAlbedoSrv = gbufReady ? gbufCapture!.AlbedoSrv : 0,
                GBufferWidth = gbufReady ? gbufCapture!.Width : 0,
                GBufferHeight = gbufReady ? gbufCapture!.Height : 0,
                GBufferScale = gbufScale,
                HairGBufferNormalSrv = hairGBufReady ? hairGBufCapture!.NormalSrv : 0,
                HairGBufferMaterialSrv = hairGBufReady ? hairGBufCapture!.MaterialSrv : 0,
                HairGBufferAlbedoSrv = hairGBufReady ? hairGBufCapture!.AlbedoSrv : 0,
                HairGBufferWidth = hairGBufReady ? hairGBufCapture!.Width : 0,
                HairGBufferHeight = hairGBufReady ? hairGBufCapture!.Height : 0,
                HairGBufferScale = hairGBufScale,
            };

            var pendingShot = Volatile.Read(ref pendingScreenshot);
            var captureShot = pendingShot != null && hdrReady;

            inOurRender = true;
            try
            {
                if (pipeline.Render(context, cachedBackbufferTex, depthTex, frame, captures, solidDepthTex, captureShot, out var capturedNits))
                {
                    Interlocked.Increment(ref framesRendered);
                    if (isPreUi)
                        Interlocked.Increment(ref preUiFrames);
                    else
                        Interlocked.Increment(ref fallbackFrames);
                    lastWasPreUi = isPreUi;
                    lastHdrActive = pipeline.LastUsedHdrInput;
                    lastUsedNativeHdrOutput = pipeline.LastUsedNativeHdrOutput;
                    lastHdrWidth = captures.HdrWidth;
                    lastHdrHeight = captures.HdrHeight;
                    lastHdrFellBack = frame.UsePreTonemapHdr && !pipeline.LastUsedHdrInput;
                    lastSwapchainIsScRgb = pipeline.LastBackbufferFormat == D3D11Interop.DxgiFormatR16G16B16A16Float;
                    lastGBufActive = pipeline.LastRenderHadGBuffer;
                    lastGBufWidth = captures.GBufferWidth;
                    lastGBufHeight = captures.GBufferHeight;
                    lastProblem = pipeline.Problem ?? hdrCapture?.Problem ?? gbufCapture?.Problem ?? hairGBufCapture?.Problem;

                    if (captureShot && capturedNits != null && Interlocked.CompareExchange(ref pendingScreenshot, null, pendingShot) == pendingShot)
                    {
                        shotWaitFrames = 0;
                        var shotW = pipeline.Width;
                        var shotH = pipeline.Height;
                        StartSaveHdrScreenshot(pendingShot!, shotW, shotH, capturedNits);
                    }
                    else if (pendingShot != null && !hdrReady && ++shotWaitFrames > 45)
                    {
                        if (Interlocked.CompareExchange(ref pendingScreenshot, null, pendingShot) == pendingShot)
                            lastHdrScreenshotProblem = "No 3D HDR scene buffer captured (enter gameplay or GPose).";
                        shotWaitFrames = 0;
                    }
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

    private void StartSaveHdrScreenshot(PendingHdrShot shot, uint width, uint height, Half[] pixelsNits)
    {
        Interlocked.Increment(ref hdrScreenshotSaving);
        _ = Task.Run(() =>
        {
            try
            {
                var dir = Path.GetDirectoryName(shot.Path);
                if (!string.IsNullOrWhiteSpace(dir))
                    Directory.CreateDirectory(dir);
                using var fs = new FileStream(shot.Path, FileMode.Create, FileAccess.Write, FileShare.None);
                if (shot.Format == HdrScreenshotFormat.OpenExr)
                    HdrScreenshotWriter.WriteOpenExr(fs, width, height, pixelsNits);
                else
                    HdrScreenshotWriter.WriteHdr10Png(fs, width, height, pixelsNits);
                lastHdrScreenshotPath = shot.Path;
                lastHdrScreenshotProblem = null;
            }
            catch (Exception ex)
            {
                lastHdrScreenshotProblem = $"HDR screenshot save failed: {ex.Message}";
                log.Warning(ex, "HDR screenshot save failed.");
            }
            finally
            {
                Interlocked.Decrement(ref hdrScreenshotSaving);
            }
        });
    }
}
