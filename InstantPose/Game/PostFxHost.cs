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
    private DropShadowPass? dropShadowPass;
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
    private bool wantGBufCapture;
    private bool depthFellBack;
    private readonly SceneSizeGate sceneSizeGate = new();

    // Render-thread per-frame Pre-UI state
    private nint cachedBackbufferTex;
    private bool seen3dThisFrame;
    private bool inBackbufferBlit;
    private bool renderedThisFrame;
    private readonly GBufferCaptureTracker gbufTracker = new();
    private readonly GBufferCaptureTracker hairGBufTracker = new(captureLast: true);
    private GBufferCaptureResources? gbufCapture;
    private GBufferCaptureResources? hairGBufCapture;
    private nint gbufTrackedRtv0, gbufTrackedRtv1, gbufTrackedRtv2;
    private nint hairGBufTrackedRtv0, hairGBufTrackedRtv1, hairGBufTrackedRtv2;
    // Bumped by Disable() under renderLock; an OM detour that read an older value tracks nothing.
    private int captureGeneration;

    // Mid-frame AO (debug prototype): render-thread state, touched under renderLock like the G-Buffer pointers. The game's AO
    // texture is found one frame late (at the bind after the composite) and held with our RTV on it across frames.
    private readonly CompositeBindTracker compositeTracker = new();
    private nint gameAoTex;
    private nint gameAoRtv;
    private uint gameAoWidth, gameAoHeight, gameAoFormat;
    // Our AO is in the game's AO texture this frame and the bind after the composite found that texture there: the
    // end-of-frame Render then draws no AO of its own.
    private bool midFrameThisFrame;
    private readonly GameAoValidator gameAoValidator = new();
    private string? midFrameProblem;
    private long midFrameFrames, midFrameFellBack;
    // Framework thread: the setting the counters and the latch belong to.
    private AoMidFrameMode midFrameSetting;

    // Telemetry
    private long framesRendered;
    private long preUiFrames;
    private long fallbackFrames;
    private bool lastWasPreUi;
    private string? lastProblem;
    private bool lastGBufActive;
    private bool lastGBufWaiting;
    private uint lastGBufWidth, lastGBufHeight;
    private float smoothedFocusDist = 3.0f;
    private float lastFocusDistanceMeters = 3.0f;
    private float lastFocalLengthMm = 50.0f;
    private bool lastEyeTargetResolved;
    private bool lastBackdropImageLoaded;
    private string? lastBackdropProblem;
    private string? lastDropShadowProblem;
    private int lastDropShadowBoxCount;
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
    private int tracePrevOmIndex = -1;
    private uint tracePrevNumViews;
    private bool tracePrevHadSceneDepth;
    private uint tracePrevWidth;
    private uint tracePrevHeight;
    private nint tracePrevRtv0, tracePrevRtv1, tracePrevRtv2, tracePrevRtv3, tracePrevRtv4, tracePrevDsvTex;
    private uint tracePrevFmt0, tracePrevFmt1, tracePrevFmt2, tracePrevFmt3, tracePrevFmt4;
    private readonly OmTraceEntry[] traceBuffer = new OmTraceEntry[512];
    private readonly List<string> traceGBufSamples = new();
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
        NormalProbeResult? NormalProbe = null);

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
    public string? LastDropShadowProblem => lastDropShadowProblem;

    /// <summary>The subject boxes the last tick gave the Drop Shadow (0 while it is off or nothing resolved).</summary>
    public int LastDropShadowBoxCount => lastDropShadowBoxCount;

    /// <summary>
    /// The Drop Shadow's subject boxes, read from the game on the framework thread; called by <see cref="Tick"/> only while the effect is on.
    /// Set once by the session, so every Tick caller shares it.
    /// </summary>
    public Func<DropShadowSubjects>? ResolveDropShadowSubjects { get; set; }

    /// <summary>Takes the high-quality still's pictures: handed each one after the effects and before the UI; null before the session sets it.</summary>
    public StillCapture? Still { get; set; }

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
            var ao = p?.Passes.OfType<AmbientOcclusionPass>().FirstOrDefault();
            AoMidFrameMode midMode;
            lock (stateLock)
                midMode = active ? currentFrame.AoMidFrame : AoMidFrameMode.Off;
            var mid = new AoMidFrameStatus(
                midMode,
                Interlocked.Read(ref midFrameFrames),
                gameAoValidator.Validated,
                gameAoValidator.Mismatches,
                Interlocked.Read(ref midFrameFellBack),
                gameAoWidth,
                gameAoHeight,
                gameAoFormat,
                gameAoValidator.Latched,
                midFrameProblem);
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
                lastGBufActive,
                lastGBufWidth,
                lastGBufHeight,
                lastGBufWaiting,
                ao?.AccumulatedFrames ?? 0,
                ao?.LastHistoryReset ?? false,
                mid);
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
            sceneSizeGate.Reset();
            currentDepthTex = 0;
            currentSolidDepthTex = 0;
            wantGBufCapture = false;
        }
        if (hooksEnabled)
            DisableHooks();

        lock (renderLock)
        {
            Interlocked.Increment(ref captureGeneration);
            seen3dThisFrame = false;
            inBackbufferBlit = false;
            renderedThisFrame = false;
            lastWasPreUi = false;
            lastGBufActive = false;
            lastGBufWaiting = false;
            lastGBufWidth = 0;
            lastGBufHeight = 0;
            ReleaseTrackedCapturePointers();
            gbufTracker.BeginFrame();
            hairGBufTracker.BeginFrame();
            compositeTracker.BeginFrame();
            midFrameThisFrame = false;
            ReleaseGameAo();
            gameAoValidator.Forget();
            gbufCapture?.ReleaseTargets();
            hairGBufCapture?.ReleaseTargets();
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

        if (!controller.NeedsHost || !inGPose())
        {
            lastDropShadowBoxCount = 0;
            Disable();
            return;
        }

        EnsureHooks();
        if (hooksCreated && !hooksEnabled)
            EnableHooks();

        var kernelDev = KernelDevice.Instance();
        if (kernelDev == null || kernelDev->RequestResolutionChange != 0)
        {
            sceneSizeGate.Reset();
            lock (stateLock)
                active = false;
            return;
        }

        var width = kernelDev->Width;
        var height = kernelDev->Height;
        if (width < 16 || height < 16)
            return;

        var camera = GameCamera.Read();
        if (Still is { } still)
            camera = still.Camera(camera);
        var (nearPlane, farPlane) = ReadPlanes();
        var depthSel = depthTarget.Read(DepthMode.WithHairStrands);
        var depthTex = depthSel is { Resource: not 0 } sel ? (nint)sel.Resource : 0;
        var solidSel = depthTarget.Read(DepthMode.Solid);
        var solidDepthTex = solidSel is { Resource: not 0 } ssel ? (nint)ssel.Resource : 0;
        var sceneW = depthSel is { SceneWidth: > 0 } dsW ? dsW.SceneWidth : width;
        var sceneH = depthSel is { SceneHeight: > 0 } dsH ? dsH.SceneHeight : height;
        var eh = controller.EngineHooks;
        var depthScale = depthSel is { Width: > 0, Height: > 0, SceneWidth: > 0, SceneHeight: > 0 } ds
            ? new Vector2((float)ds.SceneWidth / ds.Width, (float)ds.SceneHeight / ds.Height)
            : Vector2.One;
        var sizeSettled = sceneSizeGate.Settled(sceneW, sceneH);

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

        // A still whose blur the lens makes has none from the effect.
        var dof = Still?.RealDof == true ? controller.BokehDof with { Enabled = false } : controller.BokehDof;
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

        if (Still?.RealDof != true)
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
        var wantGBuf = eh.CaptureGBuffer || dl.Enabled || sl.Enabled || ssgi.Enabled;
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
        var builtAo = DepthLightingMath.BuildAo(
            dl, width, height, nearPlane, farPlane, depthScale, hasDepth: depthTex != 0, reversedZ: reversedZ, isOrtho: isOrtho,
            camera: camera);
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
        var dsh = controller.DropShadow;
        var subjects = dsh.Enabled && ResolveDropShadowSubjects is { } resolveSubjects ? resolveSubjects() : default;
        var builtDropShadow = DropShadowMath.Build(
            dsh, subjects, width, height, nearPlane, farPlane, depthScale, hasDepth: depthTex != 0, reversedZ: reversedZ, isOrtho: isOrtho,
            camera: camera);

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
            Averaged = Still?.Shot != null,
            View = camera?.View ?? Matrix4x4.Identity,
            Projection = camera?.Projection ?? Matrix4x4.Identity,
            InvViewProj = invViewProj,
            CameraPos = camPos,
            AmbientOcclusionActive = dl.Enabled && depthTex != 0 && (dl.AoEnabled || DepthLightingSettings.IsAoView(dl.DebugView)),
            AmbientOcclusion = builtAo,
            AoMidFrame = dl.EffectiveMidFrame(eh.GBufferDebugView, controller.Bypass, depthTex != 0 && solidDepthTex != 0, ForcePresent),
            DepthLightingActive = dl.Enabled && depthTex != 0 && (dl.RimEnabled || DepthLightingSettings.IsRimView(dl.DebugView)),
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
            CaptureGBuffer = wantGBuf,
            GBufferDebugView = eh.GBufferDebugView,
            ShaderLightsActive = sl.Enabled && depthTex != 0 && builtShaderLights.LightCount > 0,
            ShaderLights = builtShaderLights,
            SsgiActive = ssgi.Enabled && depthTex != 0,
            Ssgi = builtSsgi,
            DropShadowActive = dsh.Enabled && depthTex != 0,
            DropShadow = builtDropShadow,
        };

        lastBackdropImageLoaded = backdropPass?.HasLoadedImage ?? false;
        lastBackdropProblem = backdropPass?.Problem;
        lastDropShadowProblem = dropShadowPass?.Problem;
        lastDropShadowBoxCount = (int)builtDropShadow.BoxCount;
        lastParticleProblem = particlePass?.Problem;
        lastLutLoaded = colorGradePass?.HasLoadedLut ?? false;
        lastLutSize = colorGradePass?.LoadedLutSize ?? 0;
        lastGradeProblem = colorGradePass?.Problem;

        // A new mid-frame mode starts its counters over and lifts a latch.
        if (dl.AoMidFrame != midFrameSetting)
        {
            midFrameSetting = dl.AoMidFrame;
            lock (renderLock)
                ResetMidFrameAo();
        }

        lock (stateLock)
        {
            currentFrame = frame;
            bypassSnapshot = controller.Bypass;
            currentDepthTex = depthTex;
            currentSolidDepthTex = solidDepthTex;
            currentSceneWidth = sceneW;
            currentSceneHeight = sceneH;
            wantGBufCapture = wantGBuf;
            depthFellBack = depthSel?.FellBack ?? false;
            // false on the first tick after a size flip: see SceneSizeGate.
            active = sizeSettled;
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
            ReleaseGameAo();
            gbufCapture?.Dispose();
            gbufCapture = null;
            hairGBufCapture?.Dispose();
            hairGBufCapture = null;
            pipeline?.Dispose();
            pipeline = null;
            backdropPass = null;
            dropShadowPass = null;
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
            dropShadowPass = new DropShadowPass();
            particlePass = new ParticlePass();
            colorGradePass = new ColorGradePass();
            pipeline.Register(new AmbientOcclusionPass());
            pipeline.Register(new ShaderLightsPass());
            pipeline.Register(new SsgiPass());
            pipeline.Register(new DepthLightingPass());
            pipeline.Register(backdropPass);
            pipeline.Register(dropShadowPass);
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

        // Read before `active`: a Disable() that lands after this read either turns `active` off first or bumps the generation.
        var generation = Volatile.Read(ref captureGeneration);
        bool isActive;
        nint depthTex;
        nint solidDepthTex;
        uint sceneW;
        uint sceneH;
        bool needGBuf;
        AoMidFrameMode midMode;
        lock (stateLock)
        {
            isActive = active;
            depthTex = currentDepthTex;
            solidDepthTex = currentSolidDepthTex;
            sceneW = currentSceneWidth;
            sceneH = currentSceneHeight;
            needGBuf = wantGBufCapture;
            midMode = currentFrame.AoMidFrame;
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
            var gbufInspect = needGBuf && !gbufTracker.CapturedThisFrame && !renderedThisFrame && solidDepthTex != 0 &&
                              (gbufTracker.Tracking || (dsvTex == solidDepthTex && numViews >= 4));
            var hairGBufInspect = needGBuf && !hairGBufTracker.CapturedThisFrame && !renderedThisFrame &&
                                  depthTex != 0 && depthTex != solidDepthTex &&
                                  (hairGBufTracker.Tracking || (dsvTex == depthTex && numViews >= 4));
            // Mid-frame AO (debug prototype; nothing here while it is Off): every bind until the composite's next one goes to
            // the composite tracker, which reads formats and sizes only before the G-Buffer and on 2-view binds after it.
            var compositeInspect = midMode != AoMidFrameMode.Off && !gameAoValidator.Latched && !renderedThisFrame && solidDepthTex != 0 &&
                                   !compositeTracker.Finished;
            var compositeDescs = compositeInspect && (!compositeTracker.GBufferSeen || numViews == 2);
            var needRtv0 = tracing || gbufInspect || hairGBufInspect || compositeInspect ||
                           (seen3dThisFrame && !renderedThisFrame && dsvTex == 0 && cachedBackbufferTex != 0);
            if (needRtv0 && ppRenderTargetViews != null && numViews > 0 && ppRenderTargetViews[0] != 0)
            {
                D3D11Interop.ViewGetResource(ppRenderTargetViews[0], out rtv0Tex);
                if ((tracing || gbufInspect || hairGBufInspect || compositeDescs) && TryGetTexture2DDesc(rtv0Tex, out var d0))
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

            if (compositeDescs && numViews == 2 && ppRenderTargetViews != null && ppRenderTargetViews[1] != 0)
            {
                if (rtv1Tex == 0)
                    D3D11Interop.ViewGetResource(ppRenderTargetViews[1], out rtv1Tex);
                if (fmt1 == 0 && TryGetTexture2DDesc(rtv1Tex, out var c1))
                    fmt1 = c1.Format;
            }

            if (tracing && tracePrevOmIndex >= 0 && (rtv0Tex != tracePrevRtv0 || dsvTex != tracePrevDsvTex || numViews != tracePrevNumViews))
                FlushPrevTraceSample(context);

            var minW = (uint)Math.Max(16, (int)(sceneW * 0.85f));
            var minH = (uint)Math.Max(16, (int)(sceneH * 0.85f));

            if (needGBuf)
            {
                // The tracker state and the tracked pointers (which hold references) change only under renderLock, and only
                // while no Disable() has run since this call read `active`: Disable bumps captureGeneration under the same
                // lock, so a detour racing it can't hold game textures with the hooks off or leave the tracker mid-capture.
                lock (renderLock)
                {
                    if (!disposed && captureGeneration == generation)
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
                        else if (gbufAct == GBufferBindAction.CopyTracked)
                        {
                            if (targetDevice != 0 && gbufTrackedRtv0 != 0 && gbufTrackedRtv1 != 0 && gbufTrackedRtv2 != 0)
                            {
                                gbufCapture ??= new GBufferCaptureResources(targetDevice);
                                gbufCapture.CopyFrom(context, gbufTrackedRtv0, gbufTrackedRtv1, gbufTrackedRtv2);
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
                            else if (hairAct == GBufferBindAction.CopyTracked)
                            {
                                if (targetDevice != 0 && hairGBufTrackedRtv0 != 0 && hairGBufTrackedRtv1 != 0 && hairGBufTrackedRtv2 != 0)
                                {
                                    hairGBufCapture ??= new GBufferCaptureResources(targetDevice);
                                    hairGBufCapture.CopyFrom(context, hairGBufTrackedRtv0, hairGBufTrackedRtv1, hairGBufTrackedRtv2);
                                }
                                ReleaseHairGBufTrackedPointers();
                            }
                        }
                    }
                }
            }

            // Mid-frame AO: the composite is written for before its bind goes through, so the game's AO texture holds our AO
            // by the time the composite reads it; the texture itself is read back at the bind after (its SRVs still bound).
            if (compositeInspect)
            {
                var compositeEvent = CompositeBindEvent.None;
                lock (renderLock)
                {
                    if (!disposed && captureGeneration == generation)
                        compositeEvent = compositeTracker.OnBind(numViews, rtv0Tex, fmt0, w0, h0, fmt1, dsvTex, solidDepthTex, minW, minH);
                }
                if (compositeEvent == CompositeBindEvent.Composite)
                    RunMidFrameAo(context, generation);
                else if (compositeEvent == CompositeBindEvent.FirstAfterComposite)
                    CheckGameAoTexture(context, generation);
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
                // The trace takes over the views' references; like the G-Buffer pointers, only under renderLock and only
                // while no Disable() has run since this call started.
                lock (renderLock)
                {
                    var current = captureGeneration == generation;
                    if (current && tracePrevOmIndex >= 0)
                    {
                        tracePrevOmIndex = traceOmCount;
                        if (gbufCand) tracePrevHadSceneDepth = true;
                    }
                    else if (current && gbufCand)
                    {
                        tracePrevOmIndex = traceOmCount;
                        tracePrevNumViews = numViews;
                        tracePrevHadSceneDepth = gbufCand;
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
                AoMidFrameMode midMode;
                lock (stateLock)
                {
                    isActive = active;
                    midMode = currentFrame.AoMidFrame;
                }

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
                    traceGBufSamples.Clear();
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
                            normalProbe);
                        traceRequested = 3;
                    }
                }
                else if (traceRequested == 1)
                {
                    ReleaseTraceTrackedTargets();
                    traceOmCount = 0;
                    traceRanAtOmIndex = -1;
                    traceRanAtPresent = false;
                    traceGBufSamples.Clear();
                    traceRequested = 2;
                }

                lock (renderLock)
                {
                    ReleaseTrackedCapturePointers();
                    gbufTracker.BeginFrame();
                    hairGBufTracker.BeginFrame();
                    gbufCapture?.BeginFrame();
                    hairGBufCapture?.BeginFrame();
                    // A frame with the mode on whose AO wasn't drawn mid-frame drew it at the end instead.
                    if (isActive && midMode != AoMidFrameMode.Off && !gameAoValidator.Latched && !midFrameThisFrame)
                        Interlocked.Increment(ref midFrameFellBack);
                    midFrameThisFrame = false;
                    compositeTracker.BeginFrame();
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
                    ReleaseTraceTrackedTargets();
                    ReleaseTrackedCapturePointers();
                    gbufTracker.BeginFrame();
                    hairGBufTracker.BeginFrame();
                    compositeTracker.BeginFrame();
                    midFrameThisFrame = false;
                    // The game makes its AO texture again at the new size: found anew, not counted as a mismatch.
                    ReleaseGameAo();
                    gameAoValidator.Forget();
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

    // The trace's held targets are released from the framework thread too (DisableHooks), so like the G-Buffer pointers they
    // are only touched under renderLock.
    private void ReleaseTraceTrackedTargets()
    {
        lock (renderLock)
        {
            tracePrevOmIndex = -1;
            tracePrevNumViews = 0;
            tracePrevHadSceneDepth = false;
            tracePrevDsvTex = 0;
            D3D11Interop.SafeRelease(ref tracePrevRtv0);
            D3D11Interop.SafeRelease(ref tracePrevRtv1);
            D3D11Interop.SafeRelease(ref tracePrevRtv2);
            D3D11Interop.SafeRelease(ref tracePrevRtv3);
            D3D11Interop.SafeRelease(ref tracePrevRtv4);
        }
    }

    private void FlushPrevTraceSample(nint ctx)
    {
        lock (renderLock)
            FlushPrevTraceSampleLocked(ctx);
    }

    private void FlushPrevTraceSampleLocked(nint ctx)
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

    // The tracked G-Buffer pointers are swapped on the render thread and released from the framework thread too
    // (Disable, DisableHooks), so every touch takes renderLock (re-entrant) and a game texture is released exactly once.
    private void ReleaseGBufTrackedPointers()
    {
        lock (renderLock)
        {
            D3D11Interop.SafeRelease(ref gbufTrackedRtv0);
            D3D11Interop.SafeRelease(ref gbufTrackedRtv1);
            D3D11Interop.SafeRelease(ref gbufTrackedRtv2);
        }
    }

    private void ReleaseHairGBufTrackedPointers()
    {
        lock (renderLock)
        {
            D3D11Interop.SafeRelease(ref hairGBufTrackedRtv0);
            D3D11Interop.SafeRelease(ref hairGBufTrackedRtv1);
            D3D11Interop.SafeRelease(ref hairGBufTrackedRtv2);
        }
    }

    private void ReleaseTrackedCapturePointers()
    {
        lock (renderLock)
        {
            ReleaseGBufTrackedPointers();
            ReleaseHairGBufTrackedPointers();
        }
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

    /// <summary>The G-Buffer captures this frame has, for the end-of-frame passes and the mid-frame AO. Under renderLock.</summary>
    private PostFxCaptureInputs BuildCaptureInputs(in PostFxFrameData frame, uint sceneW, uint sceneH)
    {
        var gbufReady = frame.CaptureGBuffer && gbufCapture is { HasCaptureThisFrame: true, NormalSrv: not 0 };
        var hairGBufReady = frame.CaptureGBuffer && hairGBufCapture is { HasCaptureThisFrame: true, NormalSrv: not 0 };
        var gbufScale = gbufReady && sceneW > 0 && sceneH > 0 && gbufCapture!.Width > 0 && gbufCapture.Height > 0
            ? new Vector2(Math.Clamp((float)sceneW / gbufCapture.Width, 0.05f, 1f), Math.Clamp((float)sceneH / gbufCapture.Height, 0.05f, 1f))
            : Vector2.One;
        var hairGBufScale = hairGBufReady && sceneW > 0 && sceneH > 0 && hairGBufCapture!.Width > 0 && hairGBufCapture.Height > 0
            ? new Vector2(Math.Clamp((float)sceneW / hairGBufCapture.Width, 0.05f, 1f), Math.Clamp((float)sceneH / hairGBufCapture.Height, 0.05f, 1f))
            : Vector2.One;
        return new PostFxCaptureInputs
        {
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

            var captures = BuildCaptureInputs(frame, sceneW, sceneH);

            inOurRender = true;
            try
            {
                var rendered = pipeline.Render(context, cachedBackbufferTex, depthTex, frame, captures, solidDepthTex, aoWrittenToGame: midFrameThisFrame);
                // G-Buffer status follows every frame, also one where a pass failed, so the panel never shows a stale line.
                lastGBufActive = pipeline.LastRenderHadGBuffer;
                lastGBufWaiting = pipeline.LastWaitingForGBuffer;
                lastGBufWidth = captures.GBufferWidth;
                lastGBufHeight = captures.GBufferHeight;
                if (rendered)
                {
                    Interlocked.Increment(ref framesRendered);
                    if (isPreUi)
                        Interlocked.Increment(ref preUiFrames);
                    else
                        Interlocked.Increment(ref fallbackFrames);
                    lastWasPreUi = isPreUi;
                    lastProblem = pipeline.Problem ?? gbufCapture?.Problem ?? hairGBufCapture?.Problem;
                    // At Present the UI and other plugins' windows are in the picture already.
                    if (isPreUi)
                        Still?.OnPicture(targetDevice, context, cachedBackbufferTex);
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

    /// <summary>
    /// Mid-frame AO, at the game's opaque composite bind (before it goes through): our AO into the game's AO texture found on
    /// an earlier frame. Nothing is drawn before that texture is known, so the first frame with the mode on ends the usual way.
    /// </summary>
    private void RunMidFrameAo(nint context, int generation)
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
        if (frame.AoMidFrame == AoMidFrameMode.Off)
            return;

        lock (renderLock)
        {
            if (disposed || captureGeneration != generation || pipeline == null || gameAoValidator.Latched || gameAoRtv == 0)
                return;

            var captures = BuildCaptureInputs(frame, sceneW, sceneH);
            inOurRender = true;
            try
            {
                if (pipeline.RenderAoToGame(context, depthTex, frame, captures, solidDepthTex, gameAoRtv, gameAoWidth, gameAoHeight,
                        frame.AoMidFrame == AoMidFrameMode.Multiply))
                {
                    midFrameThisFrame = true;
                    midFrameProblem = null;
                    Interlocked.Increment(ref midFrameFrames);
                }
                else if (pipeline.AoProblem is { } problem)
                {
                    midFrameProblem = problem;
                }
            }
            finally
            {
                inOurRender = false;
            }
        }
    }

    /// <summary>
    /// Mid-frame AO, at the bind after the composite: the composite's PS slot 1 is the game's AO texture, judged by
    /// <see cref="GameAoValidator"/> (first find, validated, mismatch, latched after three in a row) against the backbuffer's
    /// size; with no backbuffer known yet (just after a resize) a new texture waits a frame. Anything but the texture our AO
    /// went into withdraws this frame's mid-frame flag, so the end-of-frame Render draws the AO instead.
    /// </summary>
    private void CheckGameAoTexture(nint context, int generation)
    {
        nint srv = 0;
        D3D11Interop.ContextPSGetShaderResources(context, 1, 1, &srv);
        nint tex = 0;
        if (srv != 0)
        {
            D3D11Interop.ViewGetResource(srv, out tex);
            D3D11Interop.SafeRelease(ref srv);
        }
        try
        {
            bool? looksRight = null;
            var bb = cachedBackbufferTex;
            if (tex == 0 || !TryGetTexture2DDesc(tex, out var desc))
                looksRight = false;
            else if (bb != 0 && TryGetTexture2DDesc(bb, out var bbDesc))
                looksRight = GameAoTexture.LooksLikeGameAo(desc.Format, desc.BindFlags, desc.SampleDesc.Count, desc.Width, desc.Height,
                    bbDesc.Width, bbDesc.Height);

            lock (renderLock)
            {
                if (disposed || captureGeneration != generation || gameAoValidator.Latched)
                    return;
                var result = gameAoValidator.Check(tex, looksRight);
                if (result != GameAoCheck.Validated)
                    midFrameThisFrame = false;
                switch (result)
                {
                    case GameAoCheck.FirstFind:
                    case GameAoCheck.Mismatch:
                        ReleaseGameAo();
                        if (gameAoValidator.Texture != 0 && !CacheGameAo(gameAoValidator.Texture, out var problem))
                        {
                            gameAoValidator.Forget();
                            midFrameProblem = problem;
                        }
                        break;
                    case GameAoCheck.Latched:
                        ReleaseGameAo();
                        midFrameProblem = looksRight == true
                            ? "Mid-frame AO off: the game's AO texture changed three frames in a row."
                            : "Mid-frame AO off: the composite's slot 1 wasn't a half-size BGRA8 render target three frames in a row.";
                        break;
                }
            }
        }
        finally
        {
            D3D11Interop.SafeRelease(ref tex);
        }
    }
    /// <summary>Holds the game's AO texture (one reference) with an RTV on it (<see cref="GameAoTexture.RtvFormat"/>). Under renderLock.</summary>
    private bool CacheGameAo(nint tex, out string? problem)
    {
        problem = null;
        if (targetDevice == 0 || !TryGetTexture2DDesc(tex, out var desc))
            return false;
        var rtvDesc = new D3D11Interop.D3D11RenderTargetViewDesc
        {
            Format = GameAoTexture.RtvFormat(desc.Format),
            ViewDimension = D3D11Interop.D3D11RtvDimensionTexture2D,
        };
        var hr = D3D11Interop.DeviceCreateRenderTargetView(targetDevice, tex, &rtvDesc, out var rtv);
        if (hr < 0 || rtv == 0)
        {
            problem = $"CreateRenderTargetView (game AO texture) failed: 0x{hr:X8}";
            return false;
        }
        D3D11Interop.AddRef(tex);
        gameAoTex = tex;
        gameAoRtv = rtv;
        gameAoWidth = desc.Width;
        gameAoHeight = desc.Height;
        gameAoFormat = desc.Format;
        return true;
    }

    /// <summary>Lets go of the game's AO texture. Under renderLock.</summary>
    private void ReleaseGameAo()
    {
        D3D11Interop.SafeRelease(ref gameAoRtv);
        D3D11Interop.SafeRelease(ref gameAoTex);
        gameAoWidth = 0;
        gameAoHeight = 0;
        gameAoFormat = 0;
    }

    /// <summary>A new mid-frame mode: counters from zero, no latch, the texture looked for again. Under renderLock.</summary>
    private void ResetMidFrameAo()
    {
        Interlocked.Exchange(ref midFrameFrames, 0);
        Interlocked.Exchange(ref midFrameFellBack, 0);
        gameAoValidator.Reset();
        midFrameProblem = null;
        ReleaseGameAo();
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
