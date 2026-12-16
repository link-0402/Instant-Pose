using System.Numerics;
using InstantPose.Game;
using InstantPose.Graphics;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

internal static unsafe class SsgiSsrGpuScenarios
{
    public static void Run()
    {
        Scenarios.Run(VerifySsgiColorBleedSsrFloorAndFull11PassChainWarp);
    }

    static void VerifySsgiColorBleedSsrFloorAndFull11PassChainWarp()
    {
        var hr = D3D11Interop.D3D11CreateDevice(
            0, D3D11Interop.D3DDriverTypeWarp, 0, 0, null, 0, D3D11Interop.D3D11SdkVersion,
            out var device, out _, out var context);
        Assertions.Check(hr >= 0 && device != 0 && context != 0, $"SSGI/SSR WARP device created (hr=0x{hr:X8})");
        if (hr < 0 || device == 0 || context == 0)
            return;

        using var pipeline = new PostFxPipeline(device);
        pipeline.Register(new ShaderLightsPass());
        pipeline.Register(new SsgiPass());
        pipeline.Register(new SsrPass());
        pipeline.Register(new DepthLightingPass());
        pipeline.Register(new DepthBackdropPass());
        pipeline.Register(new HeightFogPass());
        pipeline.Register(new ParticlePass());
        pipeline.Register(new GodRayPass());
        pipeline.Register(new BloomFlarePass());
        pipeline.Register(new BokehDofPass());
        pipeline.Register(new ColorGradePass());
        using var gbuf = new GBufferCaptureResources(device);

        const int W = 96;
        const int H = 96;
        var view = Matrix4x4.CreateLookAt(new Vector3(0f, 1.0f, 5f), new Vector3(0f, 1.0f, 0f), Vector3.UnitY);
        var proj = new Matrix4x4 { M11 = 2.0f, M22 = 2.0f, M33 = 0f, M34 = -1f, M43 = 0.1f };

        // 1. SSGI Red Wall Bounce: Left half = closer bright red wall facing +X; Right half = white wall facing +Z
        var giRt0 = new byte[W * H * 4];
        var giRt1 = new byte[W * H * 4];
        var giRt2 = new byte[W * H * 4];
        var giColor = new byte[W * H * 4];
        var giDepth = new float[W * H];
        for (var y = 0; y < H; y++)
        {
            for (var x = 0; x < W; x++)
            {
                var i = (y * W + x) * 4;
                var isLeft = x < W / 2;
                giDepth[y * W + x] = isLeft ? (0.1f / 3.2f) : (0.1f / 4.0f);
                // RT0 BGRA: left = +X (255, 128, 128), right = +Z (128, 128, 255 in BGRA: B=255, G=128, R=128)
                giRt0[i + 0] = isLeft ? (byte)128 : (byte)255;
                giRt0[i + 1] = 128;
                giRt0[i + 2] = isLeft ? (byte)255 : (byte)128;
                giRt0[i + 3] = 255;
                giRt1[i + 0] = 0; giRt1[i + 1] = 220; giRt1[i + 2] = 255; giRt1[i + 3] = 255;
                giRt2[i + 0] = isLeft ? (byte)20 : (byte)245;
                giRt2[i + 1] = isLeft ? (byte)20 : (byte)245;
                giRt2[i + 2] = isLeft ? (byte)255 : (byte)245;
                giRt2[i + 3] = 255;
                giColor[i + 0] = isLeft ? (byte)255 : (byte)40;
                giColor[i + 1] = isLeft ? (byte)20 : (byte)40;
                giColor[i + 2] = isLeft ? (byte)20 : (byte)40;
                giColor[i + 3] = 255;
            }
        }

        var rt0 = CreateBgra8FromBytes(device, W, H, giRt0);
        var rt1 = CreateBgra8FromBytes(device, W, H, giRt1);
        var rt2 = CreateBgra8FromBytes(device, W, H, giRt2);
        var colorTex = CreateRgba8FromBytes(device, W, H, giColor);
        var depthTex = CreateDepthTexture(device, W, H, giDepth);
        var staging = CreateStagingRgba8(device, W, H);

        try
        {
            gbuf.CopyFrom(context, rt0, rt1, rt2);
            var captures = new PostFxCaptureInputs
            {
                GBufferNormalSrv = gbuf.NormalSrv,
                GBufferMaterialSrv = gbuf.MaterialSrv,
                GBufferAlbedoSrv = gbuf.AlbedoSrv,
                GBufferWidth = gbuf.Width,
                GBufferHeight = gbuf.Height,
                GBufferScale = Vector2.One,
            };

            var ssgiSettings = SsgiSettings.Default with
            {
                Enabled = true, Intensity = 1.8f, RadiusMeters = 2.5f, Saturation = 1.5f, Directions = 8, Steps = 5,
                DebugView = SsgiDebugView.BounceOnly,
            };
            var builtGi = SsgiMath.Build(ssgiSettings, W, H, 0.1f, 1000f, Vector2.One, Vector2.One, true, true, true, false, (view, proj));
            var frameGi = new PostFxFrameData
            {
                Width = W, Height = H, NearPlane = 0.1f, FarPlane = 1000f, DepthScale = Vector2.One,
                HasDepth = true, ReversedZ = true, CaptureGBuffer = true,
                SsgiActive = true, Ssgi = builtGi,
            };
            Assertions.Check(pipeline.Render(context, colorTex, depthTex, frameGi, captures) && pipeline.Problem == null,
                "SSGI WARP renders cleanly");
            var pxGi = Pixel(ReadBack(context, colorTex, staging, W, H), W, W / 2 + 6, H / 2);
            Assertions.Check(pxGi.R > pxGi.G + 20 && pxGi.R > pxGi.B + 20,
                $"SSGI bounces bright red wall onto nearby white surface (R={pxGi.R}, G={pxGi.G}, B={pxGi.B})");

            // 2. SSR Glossy Floor Reflection: camera at y=1.0, z=5.0; true flat floor at y=0 (ndc.y < -0.4) below cyan vertical wall at z=0
            var ssrRt0 = new byte[W * H * 4];
            var ssrRt1 = new byte[W * H * 4];
            var ssrColor = new byte[W * H * 4];
            var ssrDepth = new float[W * H];
            for (var y = 0; y < H; y++)
            {
                float ndcY = 1f - 2f * ((y + 0.5f) / H);
                var isWall = ndcY >= -0.4f;
                float zDist = isWall ? 5.0f : (2.0f / (-ndcY));
                for (var x = 0; x < W; x++)
                {
                    var i = (y * W + x) * 4;
                    ssrDepth[y * W + x] = 0.1f / zDist;
                    // Top: +Z normal (B=255,G=128,R=128); Bottom: +Y floor normal (B=128,G=255,R=128)
                    ssrRt0[i + 0] = isWall ? (byte)255 : (byte)128;
                    ssrRt0[i + 1] = isWall ? (byte)128 : (byte)255;
                    ssrRt0[i + 2] = 128;
                    ssrRt0[i + 3] = 255;
                    // Material G (roughness): glossy floor = 12 (~0.05), top wall = 240 (~0.94)
                    ssrRt1[i + 0] = 0; ssrRt1[i + 1] = isWall ? (byte)240 : (byte)12; ssrRt1[i + 2] = 255; ssrRt1[i + 3] = 255;
                    // Color: top bright cyan (0, 240, 255), bottom dark floor (10, 10, 10)
                    ssrColor[i + 0] = isWall ? (byte)0 : (byte)10;
                    ssrColor[i + 1] = isWall ? (byte)240 : (byte)10;
                    ssrColor[i + 2] = isWall ? (byte)255 : (byte)10;
                    ssrColor[i + 3] = 255;
                }
            }

            D3D11Interop.SafeRelease(ref rt0); rt0 = CreateBgra8FromBytes(device, W, H, ssrRt0);
            D3D11Interop.SafeRelease(ref rt1); rt1 = CreateBgra8FromBytes(device, W, H, ssrRt1);
            D3D11Interop.SafeRelease(ref colorTex); colorTex = CreateRgba8FromBytes(device, W, H, ssrColor);
            D3D11Interop.SafeRelease(ref depthTex); depthTex = CreateDepthTexture(device, W, H, ssrDepth);
            gbuf.CopyFrom(context, rt0, rt1, rt2);
            captures = captures with { GBufferNormalSrv = gbuf.NormalSrv, GBufferMaterialSrv = gbuf.MaterialSrv, GBufferAlbedoSrv = gbuf.AlbedoSrv };

            var ssrSettings = SsrSettings.Default with { Enabled = true, Intensity = 1.5f, FresnelBias = 0.25f, Steps = 36, DebugView = SsrDebugView.ReflectionOnly };
            var builtSsr = SsrMath.Build(ssrSettings, W, H, 0.1f, 1000f, Vector2.One, Vector2.One, true, true, true, false, (view, proj));
            var frameSsr = new PostFxFrameData
            {
                Width = W, Height = H, NearPlane = 0.1f, FarPlane = 1000f, DepthScale = Vector2.One,
                HasDepth = true, ReversedZ = true, CaptureGBuffer = true,
                SsrActive = true, Ssr = builtSsr,
            };
            Assertions.Check(pipeline.Render(context, colorTex, depthTex, frameSsr, captures) && pipeline.Problem == null,
                "SSR WARP renders cleanly");
            var outSsr = ReadBack(context, colorTex, staging, W, H);
            var floorPx = Pixel(outSsr, W, W / 2, H - 10);
            var wallPx = Pixel(outSsr, W, W / 2, H / 4);
            Assertions.Check(floorPx.B > floorPx.R + 40 && floorPx.G > floorPx.R + 30 && wallPx.B < 10,
                $"SSR reflects cyan wall onto glossy floor ({floorPx.R},{floorPx.G},{floorPx.B}) while matte top stays unreflected ({wallPx.B})");

            // 3. Full 11-pass chain (Phase 9b ShaderLights+SSGI+SSR + all 8 Tier 1 passes)
            D3D11Interop.SafeRelease(ref colorTex); colorTex = CreateRgba8FromBytes(device, W, H, ssrColor);
            var chainFrame = new PostFxFrameData
            {
                Width = W, Height = H, NearPlane = 0.1f, FarPlane = 1000f, DepthScale = Vector2.One,
                HasDepth = true, ReversedZ = true, CaptureGBuffer = true,
                View = view, Projection = proj, InvViewProj = Matrix4x4.Identity, CameraPos = new(0, 1, 5),
                ShaderLightsActive = true,
                ShaderLights = ShaderLightsMath.Build(ShaderLightsSettings.Default with
                {
                    Enabled = true,
                    Lights = [new ShaderLightItem { Id = "k", Name = "Key", Position = new(0, 2, 3), Intensity = 3f }],
                }, W, H, 0.1f, 1000f, Vector2.One, Vector2.One, true, true, true, false, (view, proj)),
                SsgiActive = true, Ssgi = SsgiMath.Build(SsgiSettings.Default with { Enabled = true }, W, H, 0.1f, 1000f, Vector2.One, Vector2.One, true, true, true, false, (view, proj)),
                SsrActive = true, Ssr = SsrMath.Build(SsrSettings.Default with { Enabled = true }, W, H, 0.1f, 1000f, Vector2.One, Vector2.One, true, true, true, false, (view, proj)),
                DepthLightingActive = true, DepthLighting = DepthLightingMath.Build(DepthLightingSettings.Default with { Enabled = true }, W, H, 0.1f, 1000f, Vector2.One, true, true, false, (view, proj)),
                BackdropActive = true, Backdrop = BackdropMath.Build(BackdropSettings.Default with { Enabled = true }, W, H, 0.1f, 1000f, Vector2.One, true, true, view),
                HeightFogActive = true, HeightFog = HeightFogMath.Build(HeightFogSettings.Default with { Enabled = true }, 0.1f, 1000f, Vector2.One, true, true, false, (view, proj), 0f),
                ParticlesActive = true, Particles = ParticleMath.Build(ParticleSettings.Default with { Enabled = true, Count = 32 }, W, H, 0.1f, 1000f, Vector2.One, true, true, (view, proj), null, 0f),
                GodRaysActive = true, GodRays = GodRayMath.Build(GodRaySettings.Default with { Enabled = true, UseJitter = false }, W, H, 0.1f, Vector2.One, true, true, null, null),
                BloomFlareActive = true, BloomFlare = BloomFlareMath.Build(BloomFlareSettings.Default with { Enabled = true }, W, H, 0.1f, 1000f, Vector2.One, true, true, (view, proj)),
                DofActive = true, Dof = DofMath.Build(DofSettings.Default with { Enabled = true }, W, H, 0.1f, 1000f, Vector2.One, true, true, false, (view, proj), 4f),
                ColorGradeActive = true, ColorGrade = ColorGradeMath.Build(ColorGradeSettings.Default with { Enabled = true }, W, H, 0f),
            };
            Assertions.Check(pipeline.Render(context, colorTex, depthTex, chainFrame, captures) && pipeline.LastActivePassCount == 11 && pipeline.Problem == null,
                $"Full 11-pass PostFx chain renders cleanly (passes={pipeline.LastActivePassCount}, err={pipeline.Problem})");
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

    private static (byte R, byte G, byte B) Pixel(byte[] rgba, int w, int x, int y)
    {
        var i = (y * w + x) * 4;
        return (rgba[i], rgba[i + 1], rgba[i + 2]);
    }

    private static nint CreateBgra8FromBytes(nint device, int w, int h, byte[] bgra)
    {
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1, Format = D3D11Interop.DxgiFormatB8G8R8A8Unorm,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 }, Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindShaderResource,
        };
        fixed (byte* p = bgra)
        {
            var init = new D3D11Interop.D3D11SubresourceData { SysMem = (nint)p, SysMemPitch = (uint)(w * 4) };
            var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, &init, out var tex);
            if (hr < 0) throw new InvalidOperationException($"CreateBgra8FromBytes failed: 0x{hr:X8}");
            return tex;
        }
    }

    private static nint CreateRgba8FromBytes(nint device, int w, int h, byte[] rgba)
    {
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1, Format = D3D11Interop.DxgiFormatR8G8B8A8Unorm,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 }, Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindRenderTarget | D3D11Interop.D3D11BindShaderResource,
        };
        fixed (byte* p = rgba)
        {
            var init = new D3D11Interop.D3D11SubresourceData { SysMem = (nint)p, SysMemPitch = (uint)(w * 4) };
            var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, &init, out var tex);
            if (hr < 0) throw new InvalidOperationException($"CreateRgba8FromBytes failed: 0x{hr:X8}");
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
