using System.Numerics;
using InstantPose.Game;
using InstantPose.Graphics;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// Real D3D11 WARP GPU verification of <see cref="BloomFlarePass"/> inside <see cref="PostFxPipeline"/>:
/// 6-mip bright spot bloom + warm red-orange halation, light-linked horizontal anamorphic streak &amp; depth occlusion,
/// and full 6-pass Tier 1 chain (`DepthBackdrop -> HeightFog -> GodRays -> BloomFlare -> BokehDof -> ColorGrade`).
/// </summary>
internal static unsafe class BloomFlareGpuScenarios
{
    public static void Run()
    {
        Scenarios.Run(VerifyBloomHalationDepthOccludedFlareAndSixPassChainWarp);
    }

    static void VerifyBloomHalationDepthOccludedFlareAndSixPassChainWarp()
    {
        var hr = D3D11Interop.D3D11CreateDevice(
            0, D3D11Interop.D3DDriverTypeWarp, 0, 0, null, 0, D3D11Interop.D3D11SdkVersion,
            out var device, out _, out var context);
        Assertions.Check(hr >= 0 && device != 0 && context != 0, $"BloomFlare WARP device created (hr=0x{hr:X8})");
        if (hr < 0 || device == 0 || context == 0)
            return;

        using var pipeline = new PostFxPipeline(device);
        pipeline.Register(new DepthBackdropPass());
        pipeline.Register(new HeightFogPass());
        pipeline.Register(new GodRayPass());
        pipeline.Register(new BloomFlarePass());
        pipeline.Register(new BokehDofPass());
        pipeline.Register(new ColorGradePass());

        try
        {
            const int W = 192;
            const int H = 128;
            var brightSpotImg = MakeDarkWithBrightCenter(W, H);
            var openDepth = MakeConstantDepth(W, H, 0.1f / 20.0f); // 20m

            var colorTex = CreateColorTexture(device, W, H, brightSpotImg);
            var depthTex = CreateDepthTexture(device, W, H, openDepth);
            var staging = CreateStagingTexture(device, W, H);
            try
            {
                var proj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3f, (float)W / H, 0.1f, 1000f);
                var view = Matrix4x4.Identity;

                // 1. 6-mip Bloom + 35mm Halation spreads bright center outward with warm halation glow
                var bloomParams = BloomFlareMath.Build(
                    BloomFlareSettings.Default with
                    {
                        Enabled = true,
                        Intensity = 0.65f,
                        Threshold = 0.5f,
                        Radius = 1.4f,
                        Halation = 1.75f,
                        EnableFlares = false,
                        DebugView = BloomDebugView.BloomOnly,
                    },
                    W, H, 0.1f, 1000f, Vector2.One, true, true, (view, proj));

                var baseFrame = new PostFxFrameData
                {
                    Width = W, Height = H, NearPlane = 0.1f, FarPlane = 1000f,
                    DepthScale = Vector2.One, HasDepth = true, ReversedZ = true,
                    BloomFlareActive = true, BloomFlare = bloomParams,
                };

                Assertions.Check(pipeline.Render(context, colorTex, depthTex, baseFrame) && pipeline.LastActivePassCount == 1 && pipeline.Problem == null,
                    "BloomFlare WARP 6-mip bloom + halation renders");
                var outBloom = ReadBack(context, colorTex, staging, W, H);
                var haloNear = Pixel(outBloom, W, W / 2 + 12, H / 2);
                var farCorner = Pixel(outBloom, W, 4, 4);
                Assertions.Check(haloNear.R > haloNear.B + 10 && haloNear.R > haloNear.G + 6 && haloNear.R > 35 && haloNear.R > farCorner.R + 20,
                    $"BloomFlare WARP spreads warm halation around bright center (halo=({haloNear.R},{haloNear.G},{haloNear.B}), corner={farCorner.R})");

                // 2. Light-linked horizontal anamorphic streak visible when scene depth (20m) > light depth (10m),
                // and suppressed when foreground pillar depth (2m) < light depth (10m)
                D3D11Interop.SafeRelease(ref colorTex);
                colorTex = CreateColorTexture(device, W, H, MakeDarkWithBrightCenter(W, H, spotRadius: 0));
                var lightAt10m = new[] { new FogLightInput(new Vector3(0f, 0f, -10f), new Vector3(0.4f, 0.8f, 1.0f), 3.0f, 12f) };
                var flareParams = BloomFlareMath.Build(
                    BloomFlareSettings.Default with
                    {
                        Enabled = true,
                        Intensity = 0f,
                        Halation = 0f,
                        EnableFlares = true,
                        FlareIntensity = 2.0f,
                        FlareLength = 0.7f,
                        FlareThickness = 0.02f,
                        FlareGhosts = 0f,
                        DebugView = BloomDebugView.BloomOnly,
                    },
                    W, H, 0.1f, 1000f, Vector2.One, true, true, (view, proj), lightAt10m);

                Assertions.Check(pipeline.Render(context, colorTex, depthTex, baseFrame with { BloomFlare = flareParams }),
                    "BloomFlare WARP unoccluded anamorphic flare renders");
                var outUnocc = ReadBack(context, colorTex, staging, W, H);
                var streakPx = Pixel(outUnocc, W, W / 2 + 25, H / 2);
                var offStreakPx = Pixel(outUnocc, W, W / 2 + 25, H / 2 + 25);
                Assertions.Check(streakPx.B > 60 && streakPx.B > offStreakPx.B + 40,
                    $"BloomFlare WARP draws horizontal anamorphic streak when unoccluded (streakB={streakPx.B}, offB={offStreakPx.B})");

                // Now occlude light with 2m foreground depth (0.1/2 = 0.05)
                D3D11Interop.SafeRelease(ref colorTex);
                D3D11Interop.SafeRelease(ref depthTex);
                colorTex = CreateColorTexture(device, W, H, MakeDarkWithBrightCenter(W, H, spotRadius: 0));
                depthTex = CreateDepthTexture(device, W, H, MakeConstantDepth(W, H, 0.05f));
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, baseFrame with { BloomFlare = flareParams }),
                    "BloomFlare WARP occluded flare renders");
                var outOcc = ReadBack(context, colorTex, staging, W, H);
                var occStreakPx = Pixel(outOcc, W, W / 2 + 25, H / 2);
                Assertions.Check(occStreakPx.B < 5,
                    $"BloomFlare WARP cleanly occludes flare behind 2m foreground (occB={occStreakPx.B})");

                // 3. Full 6-pass Tier 1 chain: DepthBackdrop -> HeightFog -> GodRays -> BloomFlare -> BokehDof -> ColorGrade
                D3D11Interop.SafeRelease(ref colorTex);
                colorTex = CreateColorTexture(device, W, H, MakeDarkWithBrightCenter(W, H, spotRadius: 6));
                var bd = BackdropMath.Build(BackdropSettings.Default with { Enabled = true, CutoffMeters = 6f }, new EffectView(W, H, 0.1f, 1000f, Vector2.One, true, true, false, (view, Matrix4x4.Identity)));
                var fog = HeightFogMath.Build(HeightFogSettings.Default with { Enabled = true, NoiseAmount = 0f }, new EffectView(W, H, 0.1f, 1000f, Vector2.One, true, true, false, (view, proj)), 0f, lightAt10m);
                var gr = GodRayMath.Build(GodRaySettings.Default with { Enabled = true, UseJitter = false }, W, H, 0.1f, Vector2.One, true, true, (view, proj), null);
                var dof = DofMath.Build(DofSettings.Default with { Enabled = true, FocusMode = DofFocusMode.Manual, ManualDistance = 2f }, new EffectView(W, H, 0.1f, 1000f, Vector2.One, true, true, false, (view, proj)), 2f);
                var grade = ColorGradeMath.Build(ColorGradeSettings.Default with { Enabled = true, ExposureEv = 0.15f, VignetteAmount = 0.25f }, W, H, 0f);

                var allSixFrame = baseFrame with
                {
                    BackdropActive = true, Backdrop = bd,
                    HeightFogActive = true, HeightFog = fog,
                    GodRaysActive = true, GodRays = gr,
                    BloomFlareActive = true, BloomFlare = bloomParams with { DebugView = (uint)BloomDebugView.Final },
                    DofActive = true, Dof = dof,
                    ColorGradeActive = true, ColorGrade = grade,
                };
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, allSixFrame) && pipeline.LastActivePassCount == 6 && pipeline.Problem == null,
                    $"Full 6-pass PostFx chain executes cleanly (passes={pipeline.LastActivePassCount}, err={pipeline.Problem})");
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

    private static (byte R, byte G, byte B) Pixel(byte[] rgba, int w, int x, int y)
    {
        var i = (y * w + x) * 4;
        return (rgba[i], rgba[i + 1], rgba[i + 2]);
    }

    private static byte[] MakeDarkWithBrightCenter(int w, int h, int spotRadius = 5)
    {
        var data = new byte[w * h * 4];
        var cx = w / 2;
        var cy = h / 2;
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = (y * w + x) * 4;
                var dx = x - cx;
                var dy = y - cy;
                var v = (spotRadius > 0 && dx * dx + dy * dy <= spotRadius * spotRadius) ? (byte)255 : (byte)5;
                data[i + 0] = v;
                data[i + 1] = v;
                data[i + 2] = v;
                data[i + 3] = 255;
            }
        }
        return data;
    }

    private static float[] MakeConstantDepth(int w, int h, float raw)
    {
        var d = new float[w * h];
        Array.Fill(d, raw);
        return d;
    }

    private static nint CreateColorTexture(nint device, int width, int height, byte[] rgba)
    {
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1,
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
            Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1,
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
            Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1,
            Format = D3D11Interop.DxgiFormatR8G8B8A8Unorm,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Interop.D3D11UsageStaging, CpuAccessFlags = D3D11Interop.D3D11CpuAccessRead,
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
}
