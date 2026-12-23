using System.Numerics;
using InstantPose.Game;
using InstantPose.Graphics;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// Real D3D11 WARP GPU verification of <see cref="PostFxPipeline"/> (linear <c>RGBA16F</c> ping-pong), <see cref="GodRayPass"/>,
/// and Phase 0 <see cref="D3D11Interop"/> extensions (<c>CreateTexture3D</c>).
/// </summary>
internal static unsafe class PostFxGpuScenarios
{
    public static void Run()
    {
        Scenarios.Run(PipelineAndGodRayPassWarp);
        Scenarios.Run(RenderKeepsBoundTexturesWarp);
        Scenarios.Run(NothingLeftOnTheDeviceWarp);
        Scenarios.Run(FailedCompileStaysReportedWarp);
        Scenarios.Run(FailedDeviceCallTriedAgainWarp);
        Scenarios.Run(CreateTexture3DWarp);
    }

    static void PipelineAndGodRayPassWarp()
    {
        var hr = D3D11Interop.D3D11CreateDevice(
            0, D3D11Interop.D3DDriverTypeWarp, 0, 0, null, 0, D3D11Interop.D3D11SdkVersion,
            out var device, out _, out var context);
        Assertions.Check(hr >= 0 && device != 0 && context != 0, $"PostFx WARP device created (hr=0x{hr:X8})");
        if (hr < 0 || device == 0 || context == 0)
            return;

        using var pipeline = new PostFxPipeline(device);
        pipeline.Register(new GodRayPass());
        try
        {
            Assertions.Check(pipeline.EnsureInitialized() && pipeline.Problem == null,
                $"PostFxPipeline initialized cleanly{(pipeline.Problem != null ? $": {pipeline.Problem}" : string.Empty)}");

            const int W = 128;
            const int H = 128;
            var inputColor = MakeColorPattern(W, H);
            var depthFull = MakeDepthPattern(W, H, 1f, 1f);

            var colorTex = CreateColorTexture(device, W, H, inputColor);
            var depthTex = CreateDepthTexture(device, W, H, depthFull);
            var staging = CreateStagingTexture(device, W, H);
            try
            {
                // 1. Bypass / disabled skips GPU work and leaves pixels identical.
                var offFrame = new PostFxFrameData
                {
                    Width = W, Height = H, NearPlane = 0.1f, FarPlane = 1000f, DepthScale = Vector2.One,
                    HasDepth = true, ReversedZ = true, GodRaysActive = false,
                };
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, offFrame) && pipeline.LastActivePassCount == 0,
                    "PostFx WARP disabled render succeeds with 0 active passes");
                Assertions.Check(MaxChannelDiff(inputColor, ReadBack(context, colorTex, staging, W, H), W, H) == 0,
                    "PostFx WARP disabled leaves backbuffer unchanged");

                var activeSettings = GodRaySettings.Default with
                {
                    Enabled = true,
                    SourceMode = GodRaySourceMode.Screen,
                    ScreenPos = new Vector2(0.50f, 0.18f),
                    SourceRadius = 0.85f,
                    Density = 0.95f,
                    Decay = 0.97f,
                    Weight = 0.30f,
                    Intensity = 2.0f,
                    Threshold = 0.50f,
                    Softness = 0.15f,
                    UseDepth = true,
                    SkyDepth = 0.90f,
                    ForegroundOcclusion = 0.70f,
                    OcclusionRange = 0.10f,
                    UseJitter = false,
                };

                var grParams = GodRayMath.Build(
                    activeSettings, W, H, 0.1f, Vector2.One, hasDepth: true, reversedZ: true, camera: null, linkedLightWorld: null);
                var bypassFrame = new PostFxFrameData
                {
                    Width = W, Height = H, NearPlane = 0.1f, FarPlane = 1000f, DepthScale = Vector2.One,
                    HasDepth = true, ReversedZ = true, Bypass = true, GodRaysActive = true, GodRays = grParams,
                };
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, bypassFrame) &&
                                 MaxChannelDiff(inputColor, ReadBack(context, colorTex, staging, W, H), W, H) == 0,
                    "PostFx WARP Compare Original bypass leaves backbuffer unchanged");

                // God rays that are on but at no intensity: only the trip through the linear target, at most one step of rounding.
                var zeroGr = GodRayMath.Build(
                    activeSettings with { Enabled = false }, W, H, 0.1f, Vector2.One, hasDepth: true, reversedZ: true, camera: null, linkedLightWorld: null);
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, bypassFrame with { Bypass = false, GodRays = zeroGr }) &&
                                 pipeline.LastActivePassCount == 1 && MaxChannelDiff(inputColor, ReadBack(context, colorTex, staging, W, H), W, H) <= 1,
                    "PostFx WARP god rays at zero intensity leave the picture unchanged");
                D3D11Interop.SafeRelease(ref colorTex);
                colorTex = CreateColorTexture(device, W, H, inputColor);

                // 2. Active GodRayPass inside linear RGBA16F ping-pong brightens floor & casts pillar shadow streak.
                var activeFrame = bypassFrame with { Bypass = false };
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, activeFrame) &&
                                 pipeline.LastActivePassCount == 1 && pipeline.LastRenderHadDepth && pipeline.Problem == null,
                    "PostFx WARP active GodRayPass executes via RGBA16F ping-pong");
                var activeOut = ReadBack(context, colorTex, staging, W, H);
                var unoccLuma = Luma(activeOut, W, 20, 90);
                var occLuma = Luma(activeOut, W, 64, 90);
                var rightLuma = Luma(activeOut, W, 108, 90);
                Assertions.Check(unoccLuma > Luma(inputColor, W, 20, 90) + 5f && occLuma + 2f < MathF.Min(unoccLuma, rightLuma),
                    $"PostFx WARP god rays brighten floor and cast pillar shadow (unocc={unoccLuma:F1} / {rightLuma:F1}, occ={occLuma:F1})");

                // 3. DLSS 0.67x sub-rect depth stays aligned.
                D3D11Interop.SafeRelease(ref colorTex);
                D3D11Interop.SafeRelease(ref depthTex);
                colorTex = CreateColorTexture(device, W, H, inputColor);
                depthTex = CreateDepthTexture(device, W, H, MakeDepthPattern(W, H, 0.67f, 0.67f));
                var dlssGr = GodRayMath.Build(
                    activeSettings, W, H, 0.1f, new Vector2(0.67f, 0.67f), hasDepth: true, reversedZ: true, camera: null, linkedLightWorld: null);
                var dlssFrame = activeFrame with { DepthScale = new Vector2(0.67f, 0.67f), GodRays = dlssGr };
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, dlssFrame), "PostFx WARP DLSS sub-rect render succeeds");
                var dlssOut = ReadBack(context, colorTex, staging, W, H);
                Assertions.Check(Luma(dlssOut, W, 64, 90) + 2f < Luma(dlssOut, W, 20, 90),
                    "PostFx WARP DLSS sub-rect keeps pillar shadow aligned");

                // The BrightMask debug view keeps the open sky and leaves the pillar out.
                D3D11Interop.SafeRelease(ref colorTex);
                colorTex = CreateColorTexture(device, W, H, inputColor);
                var maskGr = GodRayMath.Build(
                    activeSettings with { DebugView = GodRayDebugView.BrightMask },
                    W, H, 0.1f, new Vector2(0.67f, 0.67f), hasDepth: true, reversedZ: true, camera: null, linkedLightWorld: null);
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, dlssFrame with { GodRays = maskGr }), "PostFx WARP BrightMask debug view renders");
                var maskOut = ReadBack(context, colorTex, staging, W, H);
                Assertions.Check(Luma(maskOut, W, 20, 20) > 100f && Luma(maskOut, W, 64, 20) < 10f,
                    $"PostFx WARP BrightMask isolates open sky vs depth pillar (sky={Luma(maskOut, W, 20, 20):F1}, pillar={Luma(maskOut, W, 64, 20):F1})");

                // 4. Resize recreation (160x90)
                pipeline.ReleaseTargets();
                D3D11Interop.SafeRelease(ref colorTex);
                D3D11Interop.SafeRelease(ref depthTex);
                D3D11Interop.SafeRelease(ref staging);

                const int W2 = 160;
                const int H2 = 90;
                colorTex = CreateColorTexture(device, W2, H2, MakeColorPattern(W2, H2));
                depthTex = CreateDepthTexture(device, W2, H2, MakeDepthPattern(W2, H2, 1f, 1f));
                staging = CreateStagingTexture(device, W2, H2);
                var resizeGr = GodRayMath.Build(
                    activeSettings, W2, H2, 0.1f, Vector2.One, hasDepth: true, reversedZ: true, camera: null, linkedLightWorld: null);
                var resizeFrame = activeFrame with { Width = W2, Height = H2, DepthScale = Vector2.One, GodRays = resizeGr };
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, resizeFrame) && pipeline.Width == W2 && pipeline.Height == H2,
                    "PostFx WARP resize recreates 160x90 shared ping-pong targets");
            }
            finally
            {
                D3D11Interop.SafeRelease(ref staging);
                D3D11Interop.SafeRelease(ref depthTex);
                D3D11Interop.SafeRelease(ref colorTex);
            }
        }
        finally
        {
            pipeline.Dispose();
            D3D11Interop.SafeRelease(ref context);
            D3D11Interop.SafeRelease(ref device);
        }
    }

    // The ambient occlusion binds ten pixel shader textures and leaves their slots empty: whatever the game had there has to be back.
    static void RenderKeepsBoundTexturesWarp()
    {
        var hr = D3D11Interop.D3D11CreateDevice(
            0, D3D11Interop.D3DDriverTypeWarp, 0, 0, null, 0, D3D11Interop.D3D11SdkVersion,
            out var device, out _, out var context);
        if (hr < 0 || device == 0)
            return;

        const int Slots = 16;
        const int W = 64;
        const int H = 64;
        using var pipeline = new PostFxPipeline(device);
        pipeline.Register(new AmbientOcclusionPass());
        var colorTex = CreateColorTexture(device, W, H, MakeColorPattern(W, H));
        var depthTex = CreateDepthTexture(device, W, H, MakeDepthPattern(W, H, 1f, 1f));
        var gameTex = CreateColorTexture(device, W, H, MakeColorPattern(W, H));
        nint gameSrv = 0;
        try
        {
            hr = D3D11Interop.DeviceCreateShaderResourceView(device, gameTex, null, out gameSrv);
            var bound = stackalloc nint[Slots];
            for (var i = 0; i < Slots; i++) bound[i] = gameSrv;
            D3D11Interop.ContextPSSetShaderResources(context, 0, Slots, bound);

            var proj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3f, 1f, 0.1f, 1000f);
            var frame = new PostFxFrameData
            {
                Width = W, Height = H, NearPlane = 0.1f, FarPlane = 1000f, DepthScale = Vector2.One, HasDepth = true, ReversedZ = true,
                View = Matrix4x4.Identity, Projection = proj, AmbientOcclusionActive = true,
                AmbientOcclusion = DepthLightingMath.BuildAo(
                    DepthLightingSettings.Default with { Enabled = true }, new EffectView(W, H, 0.1f, 1000f, Vector2.One, true, true, false, (Matrix4x4.Identity, proj))),
            };
            var rendered = pipeline.Render(context, colorTex, depthTex, frame) && pipeline.LastActivePassCount == 1;

            var found = stackalloc nint[Slots];
            D3D11Interop.ContextPSGetShaderResources(context, 0, Slots, found);
            var kept = 0;
            for (var i = 0; i < Slots; i++)
            {
                if (found[i] == gameSrv)
                    kept++;
                D3D11Interop.SafeRelease(ref found[i]);
                bound[i] = 0;
            }
            D3D11Interop.ContextPSSetShaderResources(context, 0, Slots, bound);
            Assertions.Check(hr >= 0 && rendered && kept == Slots, $"PostFx WARP the textures bound before a render are bound after it ({kept} of {Slots})");
        }
        finally
        {
            D3D11Interop.SafeRelease(ref gameSrv);
            D3D11Interop.SafeRelease(ref gameTex);
            D3D11Interop.SafeRelease(ref depthTex);
            D3D11Interop.SafeRelease(ref colorTex);
            pipeline.Dispose();
            D3D11Interop.SafeRelease(ref context);
            D3D11Interop.SafeRelease(ref device);
        }
    }

    // Everything made on a device holds a reference to it: after a dispose its count is back where it was.
    static uint References(nint device)
    {
        D3D11Interop.AddRef(device);
        var held = device;
        return D3D11Interop.SafeRelease(ref held);
    }

    // Every pass drawn at two sizes, after a ReleaseTargets, and the AO into a target of the game's.
    static void NothingLeftOnTheDeviceWarp()
    {
        var hr = D3D11Interop.D3D11CreateDevice(
            0, D3D11Interop.D3DDriverTypeWarp, 0, 0, null, 0, D3D11Interop.D3D11SdkVersion,
            out var device, out _, out var context);
        if (hr < 0 || device == 0)
            return;

        var before = References(device);
        var pipeline = new PostFxPipeline(device);
        IPostFxPass[] passes =
        [
            new AmbientOcclusionPass(), new ShaderLightsPass(), new SsgiPass(), new DepthLightingPass(), new DepthBackdropPass(), new DropShadowPass(),
            new HeightFogPass(), new ParticlePass(), new GodRayPass(), new BloomFlarePass(), new BokehDofPass(), new ColorGradePass(),
        ];
        foreach (var pass in passes)
            pipeline.Register(pass);
        var most = 0u;
        try
        {
            foreach (var (w, h) in new[] { (64, 48), (96, 64), (96, 64) })
            {
                var colorTex = CreateColorTexture(device, w, h, MakeColorPattern(w, h));
                var gameTex = CreateColorTexture(device, w, h, MakeColorPattern(w, h));
                var depthTex = CreateDepthTexture(device, w, h, MakeDepthPattern(w, h, 1f, 1f));
                D3D11Interop.DeviceCreateShaderResourceView(device, gameTex, null, out var gameSrv);
                D3D11Interop.DeviceCreateRenderTargetView(device, gameTex, null, out var gameRtv);
                var frame = new PostFxFrameData
                {
                    Width = (uint)w, Height = (uint)h, NearPlane = 0.1f, FarPlane = 1000f, DepthScale = Vector2.One, HasDepth = true, ReversedZ = true,
                    CaptureGBuffer = true, View = Matrix4x4.Identity, Projection = Matrix4x4.CreatePerspectiveFieldOfView(1f, 1.5f, 0.1f, 1000f),
                    AmbientOcclusionActive = true, DepthLightingActive = true, GodRaysActive = true, ColorGradeActive = true, SsgiActive = true,
                    ShaderLightsActive = true, ShaderLights = new ShaderLightsFrameParams { LightCount = 1 },
                    BackdropActive = true, Backdrop = new BackdropFrameParams { Opacity = 1f },
                    DropShadowActive = true, DropShadow = new DropShadowFrameParams { Opacity = 1f, BoxCount = 1 },
                    HeightFogActive = true, HeightFog = new HeightFogFrameParams { MaxOpacity = 1f },
                    ParticlesActive = true, Particles = new ParticleFrameParams { Opacity = 1f, Count = 1 },
                    BloomFlareActive = true, BloomFlare = new BloomFlareFrameParams { Intensity = 1f },
                    DofActive = true, Dof = new DofFrameParams { MaxBlurPx = 1f },
                };
                var captures = new PostFxCaptureInputs { GBufferNormalSrv = gameSrv, GBufferMaterialSrv = gameSrv, GBufferAlbedoSrv = gameSrv };
                var toGame = pipeline.RenderAoToGame(context, depthTex, frame, captures, 0, gameRtv, (uint)w, (uint)h, multiply: true);
                var rendered = pipeline.Render(context, colorTex, depthTex, frame, captures);
                Assertions.Check(toGame && rendered && pipeline.LastActivePassCount == passes.Length && pipeline.Problem == null,
                    $"PostFx WARP all {passes.Length} passes draw at {w}x{h}{(pipeline.Problem != null ? $": {pipeline.Problem}" : string.Empty)}");
                most = Math.Max(most, References(device));
                if (w == 96)
                    pipeline.ReleaseTargets();
                D3D11Interop.SafeRelease(ref gameRtv);
                D3D11Interop.SafeRelease(ref gameSrv);
                D3D11Interop.SafeRelease(ref depthTex);
                D3D11Interop.SafeRelease(ref gameTex);
                D3D11Interop.SafeRelease(ref colorTex);
            }
        }
        finally
        {
            pipeline.Dispose();
            var after = References(device);
            Assertions.Check(most > before + 50 && after == before, $"PostFx WARP a disposed pipeline leaves nothing on the device (references {before}, at most {most}, then {after})");
            D3D11Interop.SafeRelease(ref context);
            D3D11Interop.SafeRelease(ref device);
        }
    }

    static void FailedCompileStaysReportedWarp()
    {
        var hr = D3D11Interop.D3D11CreateDevice(
            0, D3D11Interop.D3DDriverTypeWarp, 0, 0, null, 0, D3D11Interop.D3D11SdkVersion,
            out var device, out _, out var context);
        if (hr < 0 || device == 0)
            return;

        var before = References(device);
        var objects = new PassObjects("float4 PS_Good() : SV_Target { return 1; }", "Broken.hlsl");
        try
        {
            var started = objects.Start(device);
            var good = objects.PixelShader("PS_Good");
            var held = References(device);
            var bad = objects.PixelShader("PS_Bad");
            var skipped = objects.PixelShader("PS_Good");
            objects.ConstantBuffer<Vector4>("Test cb");
            var problem = objects.Finish();
            Assertions.Check(started && good != 0 && bad == 0 && skipped == 0 && !objects.Ready &&
                             problem?.StartsWith("D3DCompile (PS_Bad/ps_5_0) failed: ", StringComparison.Ordinal) == true && problem.Contains("entrypoint not found"),
                $"PostFx WARP a shader that doesn't compile is reported ({problem})");
            Assertions.Check(held > before + 1 && References(device) == before + 1, "PostFx WARP what was made before the failure is released");
            var again = false;
            for (var frame = 0; frame < 2 * PassObjects.RetryFrames; frame++)
                again |= objects.Start(device);
            Assertions.Check(!again && !objects.Ready, "PostFx WARP a failed compile isn't tried again");
        }
        finally
        {
            objects.Dispose();
            Assertions.Check(References(device) == before, "PostFx WARP after a failure the device is released once");
            D3D11Interop.SafeRelease(ref context);
            D3D11Interop.SafeRelease(ref device);
        }
    }

    static void FailedDeviceCallTriedAgainWarp()
    {
        var hr = D3D11Interop.D3D11CreateDevice(
            0, D3D11Interop.D3DDriverTypeWarp, 0, 0, null, 0, D3D11Interop.D3D11SdkVersion,
            out var device, out _, out var context);
        if (hr < 0 || device == 0)
            return;

        var before = References(device);
        var objects = new PassObjects("float4 PS_Good() : SV_Target { return 1; }", "Good.hlsl");
        try
        {
            objects.Start(device);
            objects.PixelShader("PS_Good");
            // As after an exception: no Finish.
            objects.Start(device);
            Assertions.Check(References(device) == before + 1, "PostFx WARP an attempt cut short leaves nothing on the device at the next");
            objects.PixelShader("PS_Good");
            objects.Keep(unchecked((int)0x8007000E), 0, "CreateBuffer (Test cb)");
            var problem = objects.Finish();
            var waited = 1;
            while (waited < 1000 && !objects.Start(device))
                waited++;
            var good = objects.PixelShader("PS_Good");
            Assertions.Check(problem == "CreateBuffer (Test cb) failed: 0x8007000E" && waited == PassObjects.RetryFrames && objects.Finish() == null && good != 0 && objects.Ready,
                $"PostFx WARP a failed device call is tried again after a while (frame {waited})");
        }
        finally
        {
            objects.Dispose();
            Assertions.Check(References(device) == before, "PostFx WARP after the second try the device is released once");
            D3D11Interop.SafeRelease(ref context);
            D3D11Interop.SafeRelease(ref device);
        }
    }

    static void CreateTexture3DWarp()
    {
        var hr = D3D11Interop.D3D11CreateDevice(
            0, D3D11Interop.D3DDriverTypeWarp, 0, 0, null, 0, D3D11Interop.D3D11SdkVersion,
            out var device, out _, out var context);
        if (hr < 0 || device == 0)
            return;

        nint tex3d = 0;
        nint srv3d = 0;
        try
        {
            const uint N = 4;
            var pixels = new byte[N * N * N * 4];
            for (var i = 0; i < pixels.Length; i++) pixels[i] = 128;

            var desc = new D3D11Interop.D3D11Texture3DDesc
            {
                Width = N,
                Height = N,
                Depth = N,
                MipLevels = 1,
                Format = D3D11Interop.DxgiFormatR8G8B8A8Unorm,
                Usage = D3D11Interop.D3D11UsageDefault,
                BindFlags = D3D11Interop.D3D11BindShaderResource,
            };

            fixed (byte* pData = pixels)
            {
                var init = new D3D11Interop.D3D11SubresourceData
                {
                    SysMem = (nint)pData,
                    SysMemPitch = N * 4,
                    SysMemSlicePitch = N * N * 4,
                };
                hr = D3D11Interop.DeviceCreateTexture3D(device, desc, &init, out tex3d);
            }
            Assertions.Check(hr >= 0 && tex3d != 0, $"PostFx WARP CreateTexture3D succeeds (hr=0x{hr:X8})");

            if (tex3d != 0)
            {
                var srvDesc = new D3D11Interop.D3D11ShaderResourceViewDesc
                {
                    Format = D3D11Interop.DxgiFormatR8G8B8A8Unorm,
                    ViewDimension = D3D11Interop.D3D11SrvDimensionTexture3D,
                    MostDetailedMip = 0,
                    MipLevels = 1,
                };
                hr = D3D11Interop.DeviceCreateShaderResourceView(device, tex3d, &srvDesc, out srv3d);
                Assertions.Check(hr >= 0 && srv3d != 0, $"PostFx WARP Texture3D SRV succeeds (hr=0x{hr:X8})");
            }
        }
        finally
        {
            D3D11Interop.SafeRelease(ref srv3d);
            D3D11Interop.SafeRelease(ref tex3d);
            D3D11Interop.SafeRelease(ref context);
            D3D11Interop.SafeRelease(ref device);
        }
    }

    private static byte[] MakeColorPattern(int width, int height)
    {
        var data = new byte[width * height * 4];
        var skyLimit = (int)(height * 0.36f);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var idx = (y * width + x) * 4;
                if (y < skyLimit)
                {
                    data[idx + 0] = 250;
                    data[idx + 1] = 246;
                    data[idx + 2] = 235;
                    data[idx + 3] = 255;
                }
                else
                {
                    data[idx + 0] = 24;
                    data[idx + 1] = 24;
                    data[idx + 2] = 28;
                    data[idx + 3] = 255;
                }
            }
        }
        return data;
    }

    private static float[] MakeDepthPattern(int width, int height, float scaleX, float scaleY)
    {
        var depth = new float[width * height];
        var pillarMinX = (int)(width * 0.44f * scaleX);
        var pillarMaxX = (int)(width * 0.56f * scaleX);
        var pillarMaxY = (int)(height * 0.85f * scaleY);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
                depth[y * width + x] = (x >= pillarMinX && x <= pillarMaxX && y <= pillarMaxY) ? 0.05f : 0f;
        }
        return depth;
    }

    private static nint CreateColorTexture(nint device, int width, int height, byte[] rgba)
    {
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = D3D11Interop.DxgiFormatR8G8B8A8Unorm,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindRenderTarget | D3D11Interop.D3D11BindShaderResource,
        };
        fixed (byte* pData = rgba)
        {
            var init = new D3D11Interop.D3D11SubresourceData { SysMem = (nint)pData, SysMemPitch = (uint)(width * 4) };
            var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, &init, out var tex);
            if (hr < 0) throw new InvalidOperationException($"CreateColorTexture failed: 0x{hr:X8}");
            return tex;
        }
    }

    private static nint CreateDepthTexture(nint device, int width, int height, float[] rawDepth)
    {
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = D3D11Interop.DxgiFormatR32Typeless,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindShaderResource,
        };
        fixed (float* pData = rawDepth)
        {
            var init = new D3D11Interop.D3D11SubresourceData { SysMem = (nint)pData, SysMemPitch = (uint)(width * 4) };
            var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, &init, out var tex);
            if (hr < 0) throw new InvalidOperationException($"CreateDepthTexture failed: 0x{hr:X8}");
            return tex;
        }
    }

    private static nint CreateStagingTexture(nint device, int width, int height)
    {
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = D3D11Interop.DxgiFormatR8G8B8A8Unorm,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Interop.D3D11UsageStaging,
            CpuAccessFlags = D3D11Interop.D3D11CpuAccessRead,
        };
        var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, null, out var tex);
        if (hr < 0) throw new InvalidOperationException($"CreateStagingTexture failed: 0x{hr:X8}");
        return tex;
    }

    private static byte[] ReadBack(nint context, nint colorTex, nint stagingTex, int width, int height)
    {
        D3D11Interop.ContextCopyResource(context, stagingTex, colorTex);
        var hr = D3D11Interop.ContextMap(context, stagingTex, 0, D3D11Interop.D3D11MapRead, 0, out var mapped);
        if (hr < 0) throw new InvalidOperationException($"Map failed: 0x{hr:X8}");
        try
        {
            var output = new byte[width * height * 4];
            var srcBase = (byte*)mapped.Data;
            for (var y = 0; y < height; y++)
                System.Runtime.InteropServices.Marshal.Copy((nint)(srcBase + y * mapped.RowPitch), output, y * width * 4, width * 4);
            return output;
        }
        finally
        {
            D3D11Interop.ContextUnmap(context, stagingTex, 0);
        }
    }

    private static float Luma(byte[] rgba, int width, int x, int y)
    {
        var idx = (y * width + x) * 4;
        return 0.2126f * rgba[idx] + 0.7152f * rgba[idx + 1] + 0.0722f * rgba[idx + 2];
    }

    private static int MaxChannelDiff(byte[] a, byte[] b, int width, int height)
    {
        var worst = 0;
        for (var i = 0; i < width * height * 4; i++)
        {
            var diff = Math.Abs(a[i] - b[i]);
            if (diff > worst) worst = diff;
        }
        return worst;
    }
}
