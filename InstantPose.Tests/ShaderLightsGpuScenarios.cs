using System.Numerics;
using InstantPose.Game;
using InstantPose.Graphics;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

internal static unsafe class ShaderLightsGpuScenarios
{
    public static void Run()
    {
        Scenarios.Run(VerifyShaderLightsShadowAndDepthNormalUpgradeWarp);
        Scenarios.Run(VerifyShaderLightsHairOpacityTwoLayerWarp);
        Scenarios.Run(VerifyShaderLightsMaterialDecodeWarp);
    }

    /// <summary>The G-Buffer as measured in game (vault: Opaque G-Buffer Layout): RT1.r isn't AO, RT1.b is metalness except
    /// on skin, hair, fur and eye rows, sky is RT0 (0,0,0) with a 255 or raw depth 0.</summary>
    static void VerifyShaderLightsMaterialDecodeWarp()
    {
        var hr = D3D11Interop.D3D11CreateDevice(
            0, D3D11Interop.D3DDriverTypeWarp, 0, 0, null, 0, D3D11Interop.D3D11SdkVersion,
            out var device, out _, out var context);
        Assertions.Check(hr >= 0 && device != 0 && context != 0, $"ShaderLights material WARP device created (hr=0x{hr:X8})");
        if (hr < 0 || device == 0 || context == 0)
            return;

        using var pipeline = new PostFxPipeline(device);
        pipeline.Register(new ShaderLightsPass());
        using var gbuf = new GBufferCaptureResources(device);

        const int W = 64;
        const int H = 64;
        var view = Matrix4x4.CreateLookAt(new Vector3(0f, 0f, 5f), Vector3.Zero, Vector3.UnitY);
        var proj = new Matrix4x4 { M11 = 2.0f, M22 = 2.0f, M33 = 0f, M34 = -1f, M43 = 0.1f };
        var wall = new float[W * H];
        Array.Fill(wall, 0.02f);
        var sky = new float[W * H];

        var light = new ShaderLightItem
        {
            Id = "m", Name = "Key", Type = ShaderLightType.Point,
            Position = new Vector3(0f, 0f, 1.4f), Color = Vector3.One,
            Intensity = 4.0f, Range = 6.0f, CastShadows = false,
        };
        PostFxFrameData Frame(ShaderLightDebugView dbg) => new()
        {
            Width = W, Height = H, NearPlane = 0.1f, FarPlane = 1000f, DepthScale = Vector2.One,
            HasDepth = true, ReversedZ = true, CaptureGBuffer = true,
            ShaderLightsActive = true,
            ShaderLights = ShaderLightsMath.Build(ShaderLightsSettings.Default with { Enabled = true, DebugView = dbg, Lights = [light] },
                new EffectView(W, H, 0.1f, 1000f, Vector2.One, true, true, false, (view, proj)), Vector2.One, true),
        };
        var lighting = Frame(ShaderLightDebugView.LightingOnly);
        var final = Frame(ShaderLightDebugView.Final);

        var wallTex = CreateDepthTexture(device, W, H, wall);
        var skyTex = CreateDepthTexture(device, W, H, sky);
        var staging = CreateStagingRgba8(device, W, H);
        try
        {
            // One uniform G-Buffer per render; RT0 faces the camera unless given (BGRA order throughout).
            byte[] Render(byte rt0A, (byte R, byte G, byte B) rt1, (byte R, byte G, byte B) albedo, in PostFxFrameData frame,
                nint depth, bool withGBuffer = true, (byte B, byte G, byte R)? normal = null)
            {
                var n = normal ?? ((byte)255, (byte)128, (byte)128);
                var t0 = CreateBgra8A(device, W, H, n.B, n.G, n.R, rt0A);
                var t1 = CreateBgra8A(device, W, H, rt1.B, rt1.G, rt1.R, 0);
                var t2 = CreateBgra8A(device, W, H, albedo.B, albedo.G, albedo.R, 255);
                var color = CreateRgba8(device, W, H, 15, 15, 15);
                try
                {
                    gbuf.CopyFrom(context, t0, t1, t2);
                    var captures = withGBuffer
                        ? new PostFxCaptureInputs
                        {
                            GBufferNormalSrv = gbuf.NormalSrv, GBufferMaterialSrv = gbuf.MaterialSrv, GBufferAlbedoSrv = gbuf.AlbedoSrv,
                            GBufferWidth = gbuf.Width, GBufferHeight = gbuf.Height, GBufferScale = Vector2.One,
                        }
                        : default;
                    pipeline.Render(context, color, depth, frame, captures);
                    return ReadBack(context, color, staging, W, H);
                }
                finally
                {
                    D3D11Interop.SafeRelease(ref color);
                    D3D11Interop.SafeRelease(ref t2);
                    D3D11Interop.SafeRelease(ref t1);
                    D3D11Interop.SafeRelease(ref t0);
                }
            }
            int MaxDiff(byte[] a, byte[] b)
            {
                var m = 0;
                foreach (var (x, y) in new[] { (W / 2, H / 2), (10, H / 2), (W / 2, 8) })
                {
                    var pa = Pixel(a, W, x, y);
                    var pb = Pixel(b, W, x, y);
                    m = Math.Max(m, Math.Max(Math.Abs(pa.R - pb.R), Math.Max(Math.Abs(pa.G - pb.G), Math.Abs(pa.B - pb.B))));
                }
                return m;
            }
            var grey = ((byte)181, (byte)181, (byte)181);

            // Foliage writes RT1.r = 0; it is no AO, so the leaf is lit like stone with RT1.r = 254.
            var foliage = Render(128, (0, 153, 0), grey, lighting, wallTex);
            var stone = Render(128, (254, 153, 0), grey, lighting, wallTex);
            Assertions.Check(Pixel(foliage, W, W / 2, H / 2).R > 60 && MaxDiff(foliage, stone) <= 2,
                $"A foliage-like pixel (RT1.r 0) is lit by a shader light ({Pixel(foliage, W, W / 2, H / 2).R}) like one with RT1.r 254 (max difference {MaxDiff(foliage, stone)})");

            // Skin rows keep a constant 0.6 in RT1.b that isn't metalness.
            var skin = Render(33, (165, 128, 153), grey, lighting, wallTex);
            var skinDielectric = Render(33, (165, 128, 0), grey, lighting, wallTex);
            Assertions.Check(MaxDiff(skin, skinDielectric) <= 2,
                $"A skin-like pixel (RT0.a 33, RT1.b 0.6) isn't treated as metal (max difference {MaxDiff(skin, skinDielectric)})");

            // Environment gold: RT1.b 0.62 is metalness there.
            var goldAlbedo = ((byte)230, (byte)190, (byte)90);
            var gold = Render(128, (254, 100, 158), goldAlbedo, lighting, wallTex);
            var goldDielectric = Render(128, (254, 100, 0), goldAlbedo, lighting, wallTex);
            Assertions.Check(MaxDiff(gold, goldDielectric) > 12,
                $"Environment gold (RT0.a 128, RT1.b 0.62) is metal (differs from the dielectric by {MaxDiff(gold, goldDielectric)})");

            // Character gear (shader ID 0, RT0.a 32) has no SSS row, so its RT1.b is metalness too.
            var gear = Render(32, (254, 100, 158), goldAlbedo, lighting, wallTex);
            var gearDielectric = Render(32, (254, 100, 0), goldAlbedo, lighting, wallTex);
            Assertions.Check(MaxDiff(gear, gearDielectric) > 12 && MaxDiff(gear, gold) <= 2,
                $"Gear-like metal (RT0.a 32, RT1.b 0.62) is metal like environment gold (differs from the dielectric by {MaxDiff(gear, gearDielectric)}, from gold by {MaxDiff(gear, gold)})");

            // Sky: the G-Buffer's sky marker gets no light even over valid depth, and raw depth 0 leaves the frame as it was.
            var gbufSky = Render(255, (0, 0, 0), ((byte)0, (byte)0, (byte)0), lighting, wallTex, normal: ((byte)0, (byte)0, (byte)0));
            var depthSky = Render(255, (0, 0, 0), ((byte)0, (byte)0, (byte)0), final, skyTex, normal: ((byte)0, (byte)0, (byte)0));
            var gbufSkyPx = Pixel(gbufSky, W, W / 2, H / 2);
            var depthSkyPx = Pixel(depthSky, W, W / 2, H / 2);
            Assertions.Check(gbufSkyPx.R + gbufSkyPx.G + gbufSkyPx.B == 0 && Math.Abs(depthSkyPx.R - 15) <= 1 && Math.Abs(depthSkyPx.B - 15) <= 1,
                $"Sky stays untouched (G-Buffer sky lit {gbufSkyPx}, depth sky {depthSkyPx} vs 15)");

            // No G-Buffer this frame: the pass draws nothing and the pipeline says it is waiting for one.
            var none = Render(128, (0, 153, 0), grey, final, wallTex, withGBuffer: false);
            var waiting = pipeline.LastWaitingForGBuffer && !pipeline.LastRenderHadGBuffer;
            var nonePx = Pixel(none, W, W / 2, H / 2);
            Render(128, (0, 153, 0), grey, final, wallTex);
            Assertions.Check(waiting && Math.Abs(nonePx.R - 15) <= 1 && !pipeline.LastWaitingForGBuffer,
                $"Without a captured G-Buffer shader lights report waiting for it ({waiting}) and leave the frame ({nonePx}); with one the status clears");
        }
        finally
        {
            D3D11Interop.SafeRelease(ref staging);
            D3D11Interop.SafeRelease(ref skyTex);
            D3D11Interop.SafeRelease(ref wallTex);
            D3D11Interop.SafeRelease(ref context);
            D3D11Interop.SafeRelease(ref device);
        }
    }

    private static nint CreateBgra8A(nint device, int w, int h, byte b, byte g, byte r, byte a)
    {
        var data = new byte[w * h * 4];
        for (var i = 0; i < data.Length; i += 4) { data[i] = b; data[i + 1] = g; data[i + 2] = r; data[i + 3] = a; }
        return CreateBgra8Bytes(device, w, h, data);
    }

    static void VerifyShaderLightsShadowAndDepthNormalUpgradeWarp()
    {
        var hr = D3D11Interop.D3D11CreateDevice(
            0, D3D11Interop.D3DDriverTypeWarp, 0, 0, null, 0, D3D11Interop.D3D11SdkVersion,
            out var device, out _, out var context);
        Assertions.Check(hr >= 0 && device != 0 && context != 0, $"ShaderLights WARP device created (hr=0x{hr:X8})");
        if (hr < 0 || device == 0 || context == 0)
            return;

        using var pipeline = new PostFxPipeline(device);
        pipeline.Register(new ShaderLightsPass());
        pipeline.Register(new DepthLightingPass());
        using var gbuf = new GBufferCaptureResources(device);

        const int W = 96;
        const int H = 96;
        var view = Matrix4x4.CreateLookAt(new Vector3(0f, 0f, 5f), Vector3.Zero, Vector3.UnitY);
        var proj = new Matrix4x4 { M11 = 2.0f, M22 = 2.0f, M33 = 0f, M34 = -1f, M43 = 0.1f };

        // Wall at z=0 (dist=5.0 -> raw=0.02), with narrow contact-shadow pillar at x=[56..64] (dist=4.35m -> raw=0.023)
        var rawDepth = new float[W * H];
        for (var y = 0; y < H; y++)
            for (var x = 0; x < W; x++)
                rawDepth[y * W + x] = (x >= 56 && x <= 64) ? 0.023f : 0.02f;

        // World(+) normal facing camera (+Z => enc=(128,128,255)), material roughness=0.35 (G=90), white albedo
        var rt0 = CreateBgra8(device, W, H, 255, 128, 128);
        var rt1 = CreateBgra8(device, W, H, 0, 90, 255);
        var rt2 = CreateBgra8(device, W, H, 230, 230, 230);
        var depthTex = CreateDepthTexture(device, W, H, rawDepth);
        var colorTex = CreateRgba8(device, W, H, 15, 15, 15);
        var staging = CreateStagingRgba8(device, W, H);

        try
        {
            Assertions.Check(gbuf.CopyFrom(context, rt0, rt1, rt2), "GBuffer initialized for ShaderLights WARP");
            var captures = new PostFxCaptureInputs
            {
                GBufferNormalSrv = gbuf.NormalSrv,
                GBufferMaterialSrv = gbuf.MaterialSrv,
                GBufferAlbedoSrv = gbuf.AlbedoSrv,
                GBufferWidth = gbuf.Width,
                GBufferHeight = gbuf.Height,
                GBufferScale = Vector2.One,
            };

            // 1. Point light in front of left/center wall strongly illuminates lit area vs distant right corner
            var lightLeft = new ShaderLightItem
            {
                Id = "p1", Name = "Point", Type = ShaderLightType.Point,
                Position = new Vector3(-0.6f, 0f, 1.4f), Color = new Vector3(1f, 0.9f, 0.8f),
                Intensity = 6.0f, Range = 3.2f, CastShadows = false,
            };
            var slSettings = ShaderLightsSettings.Default with { Enabled = true, DebugView = ShaderLightDebugView.LightingOnly, Lights = [lightLeft] };
            var builtSl = ShaderLightsMath.Build(slSettings, new EffectView(W, H, 0.1f, 1000f, Vector2.One, true, true, false, (view, proj)), Vector2.One, true);
            var frame1 = new PostFxFrameData
            {
                Width = W, Height = H, NearPlane = 0.1f, FarPlane = 1000f, DepthScale = Vector2.One,
                HasDepth = true, ReversedZ = true, CaptureGBuffer = true,
                ShaderLightsActive = true, ShaderLights = builtSl,
            };
            Assertions.Check(pipeline.Render(context, colorTex, depthTex, frame1, captures) && pipeline.Problem == null,
                "ShaderLights WARP point light renders cleanly");
            var pxOut1 = ReadBack(context, colorTex, staging, W, H);
            var litPx = Pixel(pxOut1, W, 38, H / 2);
            var farPx = Pixel(pxOut1, W, W - 4, H - 4);
            Assertions.Check(litPx.R > 120 && farPx.R < 15,
                $"ShaderLights PBR point light illuminates center ({litPx.R},{litPx.G},{litPx.B}) and attenuates far corner ({farPx.R})");

            // 2. Contact shadow occluder pillar between right-side light (2.5, 0, 1.0) and pixel at x=42 (x=-0.3)
            var shadowLight = new ShaderLightItem
            {
                Id = "p2", Name = "ShadowLight", Type = ShaderLightType.Point,
                Position = new Vector3(2.2f, 0f, 1.4f), Color = Vector3.One,
                Intensity = 5.0f, Range = 8.0f, CastShadows = true,
            };
            var slShadow = ShaderLightsSettings.Default with
            {
                Enabled = true, ShadowStrength = 1.0f, ShadowDistance = 2.0f,
                DebugView = ShaderLightDebugView.ShadowsOnly, Lights = [shadowLight],
            };
            var builtSh = ShaderLightsMath.Build(slShadow, new EffectView(W, H, 0.1f, 1000f, Vector2.One, true, true, false, (view, proj)), Vector2.One, true);
            Assertions.Check(pipeline.Render(context, colorTex, depthTex, frame1 with { ShaderLights = builtSh }, captures),
                "ShaderLights WARP ShadowsOnly renders cleanly");
            var pxSh = ReadBack(context, colorTex, staging, W, H);
            var shadowed = Pixel(pxSh, W, 44, H / 2);   // Ray toward right crosses pillar at x=56..64
            var unoccluded = Pixel(pxSh, W, 72, H / 2); // Right of pillar: clear line of sight to (2.2, 0, 1.4)
            Assertions.Check(shadowed.R < unoccluded.R - 100,
                $"ShaderLights screen-space shadow darkens behind pillar ({shadowed.R}) vs unoccluded ({unoccluded.R})");

            // 3. DepthLightingPass automatically uses captured G-Buffer normal on flat constant depth!
            var tiltedNormal = Vector3.Normalize(new Vector3(0.55f, 0.65f, 0.52f));
            var bEnc = (byte)Math.Clamp((tiltedNormal.Z * 0.5f + 0.5f) * 255f, 0, 255);
            var gEnc = (byte)Math.Clamp((tiltedNormal.Y * 0.5f + 0.5f) * 255f, 0, 255);
            var rEnc = (byte)Math.Clamp((tiltedNormal.X * 0.5f + 0.5f) * 255f, 0, 255);
            D3D11Interop.SafeRelease(ref rt0);
            rt0 = CreateBgra8(device, W, H, bEnc, gEnc, rEnc);
            gbuf.CopyFrom(context, rt0, rt1, rt2);

            var flatDepth = new float[W * H];
            Array.Fill(flatDepth, 0.02f);
            D3D11Interop.SafeRelease(ref depthTex);
            depthTex = CreateDepthTexture(device, W, H, flatDepth);

            var dlSettings = DepthLightingSettings.Default with { Enabled = true, DebugView = DepthLightDebugView.NormalsOnly };
            var builtDl = DepthLightingMath.Build(dlSettings, new EffectView(W, H, 0.1f, 1000f, Vector2.One, true, true, false, (view, proj)));
            var frameDl = new PostFxFrameData
            {
                Width = W, Height = H, NearPlane = 0.1f, FarPlane = 1000f, DepthScale = Vector2.One,
                HasDepth = true, ReversedZ = true, CaptureGBuffer = true,
                DepthLightingActive = true, DepthLighting = builtDl,
            };
            Assertions.Check(pipeline.Render(context, colorTex, depthTex, frameDl, captures),
                "DepthLighting G-Buffer true-normal upgrade renders cleanly");
            var pxDl = Pixel(ReadBack(context, colorTex, staging, W, H), W, W / 2, H / 2);
            byte ExpSrgb(byte b) => (byte)Math.Round(MathF.Pow(b / 255f, 1f / 2.2f) * 255f);
            Assertions.Check(Math.Abs(pxDl.R - ExpSrgb(rEnc)) <= 3 && Math.Abs(pxDl.G - ExpSrgb(gEnc)) <= 3,
                $"DepthLighting uses G-Buffer World(+) normal on flat depth (got ({pxDl.R},{pxDl.G},{pxDl.B}), expected ~({ExpSrgb(rEnc)},{ExpSrgb(gEnc)},{ExpSrgb(bEnc)}))");
        }
        finally
        {
            D3D11Interop.SafeRelease(ref staging);
            D3D11Interop.SafeRelease(ref colorTex);
            D3D11Interop.SafeRelease(ref depthTex);
            D3D11Interop.SafeRelease(ref rt2);
            D3D11Interop.SafeRelease(ref rt1);
            D3D11Interop.SafeRelease(ref rt0);
            gbuf.Dispose();
            pipeline.Dispose();
            D3D11Interop.SafeRelease(ref context);
            D3D11Interop.SafeRelease(ref device);
        }
    }

    static void VerifyShaderLightsHairOpacityTwoLayerWarp()
    {
        var hr = D3D11Interop.D3D11CreateDevice(
            0, D3D11Interop.D3DDriverTypeWarp, 0, 0, null, 0, D3D11Interop.D3D11SdkVersion,
            out var device, out _, out var context);
        Assertions.Check(hr >= 0 && device != 0 && context != 0, $"ShaderLights Hair WARP device created (hr=0x{hr:X8})");
        if (hr < 0 || device == 0 || context == 0)
            return;

        using var pipeline = new PostFxPipeline(device);
        pipeline.Register(new ShaderLightsPass());
        using var solidGbuf = new GBufferCaptureResources(device);
        using var hairGbuf = new GBufferCaptureResources(device);

        const int W = 96;
        const int H = 96;
        var view = Matrix4x4.CreateLookAt(new Vector3(0f, 0f, 5f), Vector3.Zero, Vector3.UnitY);
        var proj = new Matrix4x4 { M11 = 2.0f, M22 = 2.0f, M33 = 0f, M34 = -1f, M43 = 0.1f };

        // Solid bright wall at 5.0m (raw=0.02);
        // - Top band (y < 36, x in [24..72]): 2x2 Bayer-dithered hair strip (alpha=1.0 on even, empty on odd)
        // - Center band (36 <= y < 60): uncovered bright wall directly facing the light
        // - Bottom band (y >= 60, x in [24..72]): solid alpha=0.75 dark hair strand at 4.2m
        var solidDepth = new float[W * H];
        var hairDepth = new float[W * H];
        var hairRt0Data = new byte[W * H * 4];
        var hairRt1Data = new byte[W * H * 4];
        var hairRt2Data = new byte[W * H * 4];

        for (var y = 0; y < H; y++)
        {
            for (var x = 0; x < W; x++)
            {
                var idx = y * W + x;
                solidDepth[idx] = 0.02f;
                var inDitherHair = y < 36 && x >= 24 && x <= 72 && ((x + y) % 2 == 0);
                var inSolidHair = y >= 60 && x >= 24 && x <= 72;
                var isHair = inSolidHair || inDitherHair;
                byte alpha = inSolidHair ? (byte)191 : (inDitherHair ? (byte)255 : (byte)0);
                hairDepth[idx] = isHair ? 0.0238f : 0.02f;

                hairRt0Data[idx * 4 + 0] = isHair ? (byte)255 : (byte)128;
                hairRt0Data[idx * 4 + 1] = 128;
                hairRt0Data[idx * 4 + 2] = 128;
                hairRt0Data[idx * 4 + 3] = alpha;

                hairRt1Data[idx * 4 + 0] = 255;
                hairRt1Data[idx * 4 + 1] = 210;
                hairRt1Data[idx * 4 + 2] = 0;
                hairRt1Data[idx * 4 + 3] = alpha;

                // Dark charcoal hair albedo over bright solid wall
                hairRt2Data[idx * 4 + 0] = 15;
                hairRt2Data[idx * 4 + 1] = 15;
                hairRt2Data[idx * 4 + 2] = 15;
                hairRt2Data[idx * 4 + 3] = alpha;
            }
        }

        var solidRt0 = CreateBgra8(device, W, H, 255, 128, 128);
        var solidRt1 = CreateBgra8(device, W, H, 0, 140, 255);
        var solidRt2 = CreateBgra8(device, W, H, 235, 235, 235); // Bright white sweater/wall behind hair
        var hairRt0 = CreateBgra8Bytes(device, W, H, hairRt0Data);
        var hairRt1 = CreateBgra8Bytes(device, W, H, hairRt1Data);
        var hairRt2 = CreateBgra8Bytes(device, W, H, hairRt2Data);
        var solidDepthTex = CreateDepthTexture(device, W, H, solidDepth);
        var hairDepthTex = CreateDepthTexture(device, W, H, hairDepth);
        var colorTex = CreateRgba8(device, W, H, 10, 10, 10);
        var staging = CreateStagingRgba8(device, W, H);

        try
        {
            Assertions.Check(solidGbuf.CopyFrom(context, solidRt0, solidRt1, solidRt2), "Solid GBuffer copied");
            Assertions.Check(hairGbuf.CopyFrom(context, hairRt0, hairRt1, hairRt2), "Hair GBuffer copied");

            var captures = new PostFxCaptureInputs
            {
                GBufferNormalSrv = solidGbuf.NormalSrv,
                GBufferMaterialSrv = solidGbuf.MaterialSrv,
                GBufferAlbedoSrv = solidGbuf.AlbedoSrv,
                GBufferWidth = solidGbuf.Width,
                GBufferHeight = solidGbuf.Height,
                GBufferScale = Vector2.One,
                HairGBufferNormalSrv = hairGbuf.NormalSrv,
                HairGBufferMaterialSrv = hairGbuf.MaterialSrv,
                HairGBufferAlbedoSrv = hairGbuf.AlbedoSrv,
                HairGBufferWidth = hairGbuf.Width,
                HairGBufferHeight = hairGbuf.Height,
                HairGBufferScale = Vector2.One,
            };

            var light = new ShaderLightItem
            {
                Id = "front", Name = "Front", Type = ShaderLightType.Point,
                Position = new Vector3(0f, 0f, 2.0f), Color = Vector3.One,
                Intensity = 12.0f, Range = 8.0f, CastShadows = false,
            };
            var sl = ShaderLightsSettings.Default with { Enabled = true, DebugView = ShaderLightDebugView.LightingOnly, Lights = [light] };
            var built = ShaderLightsMath.Build(sl, new EffectView(W, H, 0.1f, 1000f, Vector2.One, true, true, false, (view, proj)), Vector2.One, true);
            var frame = new PostFxFrameData
            {
                Width = W, Height = H, NearPlane = 0.1f, FarPlane = 1000f, DepthScale = Vector2.One,
                HasDepth = true, ReversedZ = true, CaptureGBuffer = true,
                ShaderLightsActive = true, ShaderLights = built,
            };

            Assertions.Check(pipeline.Render(context, colorTex, hairDepthTex, frame, captures, solidDepthTex) && pipeline.Problem == null,
                "ShaderLights two-layer hair opacity renders cleanly");
            var px = ReadBack(context, colorTex, staging, W, H);
            var uncoveredWall = Pixel(px, W, W / 2, H / 2);
            var ditherEven = Pixel(px, W, W / 2, 24);
            var ditherOdd = Pixel(px, W, W / 2 + 1, 24);
            var coveredHair = Pixel(px, W, W / 2, 72);
            Assertions.Check(uncoveredWall.R > 180 && coveredHair.R < uncoveredWall.R - 80,
                $"Dark semi-transparent hair strand ({coveredHair.R}) suppresses bright underlying solid lighting ({uncoveredWall.R})");
            Assertions.Check(Math.Abs(ditherEven.R - ditherOdd.R) <= 10 && ditherEven.R < uncoveredWall.R - 50,
                $"3x3 tent filter smooths Bayer-dithered hair without checkerboard artifacts (even={ditherEven.R}, odd={ditherOdd.R}, wall={uncoveredWall.R})");
        }
        finally
        {
            D3D11Interop.SafeRelease(ref staging);
            D3D11Interop.SafeRelease(ref colorTex);
            D3D11Interop.SafeRelease(ref hairDepthTex);
            D3D11Interop.SafeRelease(ref solidDepthTex);
            D3D11Interop.SafeRelease(ref hairRt2);
            D3D11Interop.SafeRelease(ref hairRt1);
            D3D11Interop.SafeRelease(ref hairRt0);
            D3D11Interop.SafeRelease(ref solidRt2);
            D3D11Interop.SafeRelease(ref solidRt1);
            D3D11Interop.SafeRelease(ref solidRt0);
            hairGbuf.Dispose();
            solidGbuf.Dispose();
            pipeline.Dispose();
            D3D11Interop.SafeRelease(ref context);
            D3D11Interop.SafeRelease(ref device);
        }
    }

    private static nint CreateBgra8Bytes(nint device, int w, int h, byte[] data)
    {
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1, Format = D3D11Interop.DxgiFormatB8G8R8A8Unorm,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 }, Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindShaderResource,
        };
        fixed (byte* p = data)
        {
            var init = new D3D11Interop.D3D11SubresourceData { SysMem = (nint)p, SysMemPitch = (uint)(w * 4) };
            var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, &init, out var tex);
            if (hr < 0) throw new InvalidOperationException($"CreateBgra8Bytes failed: 0x{hr:X8}");
            return tex;
        }
    }

    private static (byte R, byte G, byte B) Pixel(byte[] rgba, int w, int x, int y)
    {
        var i = (y * w + x) * 4;
        return (rgba[i], rgba[i + 1], rgba[i + 2]);
    }

    private static nint CreateBgra8(nint device, int w, int h, byte b, byte g, byte r)
    {
        var data = new byte[w * h * 4];
        for (var i = 0; i < data.Length; i += 4) { data[i] = b; data[i + 1] = g; data[i + 2] = r; data[i + 3] = 255; }
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1, Format = D3D11Interop.DxgiFormatB8G8R8A8Unorm,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 }, Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindShaderResource,
        };
        fixed (byte* p = data)
        {
            var init = new D3D11Interop.D3D11SubresourceData { SysMem = (nint)p, SysMemPitch = (uint)(w * 4) };
            var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, &init, out var tex);
            if (hr < 0) throw new InvalidOperationException($"CreateBgra8 failed: 0x{hr:X8}");
            return tex;
        }
    }

    private static nint CreateRgba8(nint device, int w, int h, byte r, byte g, byte b)
    {
        var data = new byte[w * h * 4];
        for (var i = 0; i < data.Length; i += 4) { data[i] = r; data[i + 1] = g; data[i + 2] = b; data[i + 3] = 255; }
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1, Format = D3D11Interop.DxgiFormatR8G8B8A8Unorm,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 }, Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindRenderTarget | D3D11Interop.D3D11BindShaderResource,
        };
        fixed (byte* p = data)
        {
            var init = new D3D11Interop.D3D11SubresourceData { SysMem = (nint)p, SysMemPitch = (uint)(w * 4) };
            var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, &init, out var tex);
            if (hr < 0) throw new InvalidOperationException($"CreateRgba8 failed: 0x{hr:X8}");
            return tex;
        }
    }

    private static nint CreateDepthTexture(nint device, int w, int h, float[] rawDepth)
    {
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1, Format = D3D11Interop.DxgiFormatR32Typeless,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 }, Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindShaderResource,
        };
        fixed (float* p = rawDepth)
        {
            var init = new D3D11Interop.D3D11SubresourceData { SysMem = (nint)p, SysMemPitch = (uint)(w * 4) };
            var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, &init, out var tex);
            if (hr < 0) throw new InvalidOperationException($"CreateDepthTexture failed: 0x{hr:X8}");
            return tex;
        }
    }

    private static nint CreateStagingRgba8(nint device, int w, int h)
    {
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1, Format = D3D11Interop.DxgiFormatR8G8B8A8Unorm,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Interop.D3D11UsageStaging, CpuAccessFlags = D3D11Interop.D3D11CpuAccessRead,
        };
        var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, null, out var tex);
        if (hr < 0) throw new InvalidOperationException($"CreateStagingRgba8 failed: 0x{hr:X8}");
        return tex;
    }

    private static byte[] ReadBack(nint context, nint tex, nint staging, int w, int h)
    {
        D3D11Interop.ContextCopyResource(context, staging, tex);
        var hr = D3D11Interop.ContextMap(context, staging, 0, D3D11Interop.D3D11MapRead, 0, out var mapped);
        if (hr < 0) throw new InvalidOperationException($"Map failed: 0x{hr:X8}");
        try
        {
            var output = new byte[w * h * 4];
            var srcBase = (byte*)mapped.Data;
            for (var y = 0; y < h; y++)
                System.Runtime.InteropServices.Marshal.Copy((nint)(srcBase + y * mapped.RowPitch), output, y * w * 4, w * 4);
            return output;
        }
        finally
        {
            D3D11Interop.ContextUnmap(context, staging, 0);
        }
    }
}
