using System.Numerics;
using InstantPose.Game;
using InstantPose.Graphics;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// Real D3D11 WARP GPU verification of <see cref="HeightFogPass"/> inside <see cref="PostFxPipeline"/>:
/// world-Y height fog thickening at lower Y, placed light forward-scattering, sky rawZ=0 zero NaN/Inf safety,
/// DLSS 0.67x sub-rect alignment, and FogOnly debug view.
/// </summary>
internal static unsafe class HeightFogGpuScenarios
{
    public static void Run()
    {
        Scenarios.Run(VerifyHeightFogWorldYSkySafetyLightScatterAndDlssWarp);
    }

    static void VerifyHeightFogWorldYSkySafetyLightScatterAndDlssWarp()
    {
        var hr = D3D11Interop.D3D11CreateDevice(
            0, D3D11Interop.D3DDriverTypeWarp, 0, 0, null, 0, D3D11Interop.D3D11SdkVersion,
            out var device, out _, out var context);
        Assertions.Check(hr >= 0 && device != 0 && context != 0, $"HeightFog WARP device created (hr=0x{hr:X8})");
        if (hr < 0 || device == 0 || context == 0)
            return;

        using var pipeline = new PostFxPipeline(device);
        pipeline.Register(new HeightFogPass());
        try
        {
            const int W = 128;
            const int H = 96;
            var darkBg = MakeSolidColor(W, H, 15, 18, 22);
            // Left half: sky rawZ=0 (tests zero NaN/Inf), right half: mid ground 12m (raw = 0.1/12 = 0.008333)
            var depth = MakeSkyAndGroundDepth(W, H, 1f, 1f);

            var colorTex = CreateColorTexture(device, W, H, darkBg);
            var depthTex = CreateDepthTexture(device, W, H, depth);
            var staging = CreateStagingTexture(device, W, H);
            try
            {
                var proj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3f, (float)W / H, 0.1f, 1000f);
                // Camera at Y=2.0m looking slightly downward at -Z
                var view = Matrix4x4.CreateLookAt(new Vector3(0f, 2.0f, 0f), new Vector3(0f, 1.5f, -10f), Vector3.UnitY);

                // 1. Height gradient (FloorY = -0.5, HeightDensity = 0.45): bottom pixels (lower Y) get denser bright mist than top pixels (higher Y), sky side has no NaNs
                var fogParams = HeightFogMath.Build(
                    HeightFogSettings.Default with
                    {
                        Enabled = true,
                        Density = 0.01f,
                        HeightDensity = 0.45f,
                        HeightFalloff = 0.90f,
                        FloorY = -1.0f,
                        StartDistance = 0.5f,
                        FarFogCap = 80f,
                        FogColor = new Vector3(0.85f, 0.90f, 0.98f),
                        NoiseAmount = 0f,
                    },
                    new EffectView(W, H, 0.1f, 1000f, Vector2.One, hasDepth: true, reversedZ: true, isOrtho: false, camera: (view, proj)), timeSeconds: 0f);

                var frame = new PostFxFrameData
                {
                    Width = W, Height = H, NearPlane = 0.1f, FarPlane = 1000f,
                    DepthScale = Vector2.One, HasDepth = true, ReversedZ = true,
                    HeightFogActive = true, HeightFog = fogParams,
                };

                Assertions.Check(pipeline.Render(context, colorTex, depthTex, frame) && pipeline.LastActivePassCount == 1 && pipeline.Problem == null,
                    "HeightFog WARP renders cleanly");
                var outPixels = ReadBack(context, colorTex, staging, W, H);
                var topGround = Pixel(outPixels, W, W * 3 / 4, 16);
                var bottomGround = Pixel(outPixels, W, W * 3 / 4, H - 12);
                var skyPx = Pixel(outPixels, W, W / 4, H / 2);
                Assertions.Check(bottomGround.B > topGround.B + 20,
                    $"HeightFog WARP thickens mist at lower world-Y (bottomB={bottomGround.B} > topB={topGround.B})");
                Assertions.Check(skyPx.R > 25 && skyPx.B > skyPx.R,
                    $"HeightFog WARP clamps infinite sky cleanly without NaN/Inf ({skyPx.R},{skyPx.G},{skyPx.B})");

                // 2. Placed point light brightens FogOnly scatter in right region near light
                D3D11Interop.SafeRelease(ref colorTex);
                colorTex = CreateColorTexture(device, W, H, darkBg);
                var lights = new[] { new FogLightInput(new Vector3(3.0f, 1.0f, -6.0f), new Vector3(1.0f, 0.4f, 0.1f), 4.0f, 15.0f) };
                var litFog = HeightFogMath.Build(
                    HeightFogSettings.Default with
                    {
                        Enabled = true,
                        Density = 0.08f,
                        HeightDensity = 0f,
                        FloorY = 0f,
                        StartDistance = 0.2f,
                        LightScatterStrength = 2.5f,
                        NoiseAmount = 0f,
                        DebugView = HeightFogDebugView.FogOnly,
                    },
                    new EffectView(W, H, 0.1f, 1000f, Vector2.One, true, true, false, (view, proj)), 0f, lights);

                Assertions.Check(pipeline.Render(context, colorTex, depthTex, frame with { HeightFog = litFog }), "HeightFog WARP light scatter renders");
                var outLit = ReadBack(context, colorTex, staging, W, H);
                var nearLight = Pixel(outLit, W, W * 3 / 4, H / 2);
                Assertions.Check(nearLight.R > nearLight.B + 15,
                    $"HeightFog WARP applies warm forward scattering from placed light (nearLight={nearLight.R},{nearLight.G},{nearLight.B})");

                // 3. DLSS 0.67x sub-rect alignment keeps sky/ground split at W/2
                D3D11Interop.SafeRelease(ref colorTex);
                D3D11Interop.SafeRelease(ref depthTex);
                colorTex = CreateColorTexture(device, W, H, darkBg);
                depthTex = CreateDepthTexture(device, W, H, MakeSkyAndGroundDepth(W, H, 0.67f, 0.67f));
                var dlssFog = HeightFogMath.Build(
                    HeightFogSettings.Default with { Enabled = true, Density = 0.03f, HeightDensity = 0.04f, FloorY = -1.0f, FarFogCap = 80f, MaxOpacity = 0.95f, NoiseAmount = 0f },
                    new EffectView(W, H, 0.1f, 1000f, new Vector2(0.67f, 0.67f), true, true, false, (view, proj)), 0f);
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, frame with { DepthScale = new Vector2(0.67f, 0.67f), HeightFog = dlssFog }),
                    "HeightFog WARP DLSS 0.67x renders");
                var outDlss = ReadBack(context, colorTex, staging, W, H);
                var dlssSky = Pixel(outDlss, W, W / 4, H / 2);
                var dlssGround = Pixel(outDlss, W, W * 3 / 4, H / 2);
                Assertions.Check(dlssSky.B > dlssGround.B + 25,
                    $"HeightFog WARP DLSS sub-rect preserves sky (higher optical depth={dlssSky.B}) vs 12m ground ({dlssGround.B})");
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

    private static byte[] MakeSolidColor(int w, int h, byte r, byte g, byte b)
    {
        var data = new byte[w * h * 4];
        for (var i = 0; i < data.Length; i += 4)
        {
            data[i + 0] = r;
            data[i + 1] = g;
            data[i + 2] = b;
            data[i + 3] = 255;
        }
        return data;
    }

    private static float[] MakeSkyAndGroundDepth(int w, int h, float scaleX, float scaleY)
    {
        var d = new float[w * h];
        var halfX = w * scaleX * 0.5f;
        var maxY = h * scaleY;
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                d[y * w + x] = (y > maxY || x < halfX) ? 0.0f : (0.1f / 12.0f);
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
