using System.Numerics;
using System.Runtime.InteropServices;
using InstantPose.Game;
using InstantPose.Graphics;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// Real D3D11 WARP GPU verification of <see cref="GodRayRenderer"/> and <see cref="GodRayShaderSource"/>:
/// compiles SM 5.0 HLSL, executes all 4 passes on synthetic color + reversed-Z depth textures, and reads back pixels.
/// </summary>
internal static unsafe class GodRayGpuScenarios
{
    public static void Run()
    {
        Scenarios.Run(CompileAndRenderWarp);
    }

    static void CompileAndRenderWarp()
    {
        var hr = D3D11Interop.D3D11CreateDevice(
            0, D3D11Interop.D3DDriverTypeWarp, 0, 0, null, 0, D3D11Interop.D3D11SdkVersion,
            out var device, out _, out var context);
        Assertions.Check(hr >= 0 && device != 0 && context != 0, $"WARP device created (hr=0x{hr:X8})");
        if (hr < 0 || device == 0 || context == 0)
            return;

        using var renderer = new GodRayRenderer(device);
        try
        {
            Assertions.Check(renderer.EnsureCompiled() && renderer.Problem == null,
                $"HLSL SM 5.0 shaders compiled cleanly{(renderer.Problem != null ? $": {renderer.Problem}" : string.Empty)}");

            const int W = 128;
            const int H = 128;

            // Bright sky in top 35% (y < 45), dark floor below (y >= 45).
            var inputColor = MakeColorPattern(W, H);
            var depthFull = MakeDepthPattern(W, H, scaleX: 1f, scaleY: 1f);

            var colorTex = CreateColorTexture(device, W, H, inputColor);
            var depthTex = CreateDepthTexture(device, W, H, depthFull);
            var staging = CreateStagingTexture(device, W, H);
            try
            {
                // 1. Intensity = 0 passthrough leaves frame identical.
                var offParams = GodRayMath.Build(
                    GodRaySettings.Default with { Enabled = false },
                    W, H, 0.1f, Vector2.One, hasDepth: true, reversedZ: true, camera: null, linkedLightWorld: null);
                Assertions.Check(renderer.Render(context, colorTex, depthTex, offParams), "WARP render passthrough succeeds");
                var offOut = ReadBack(context, colorTex, staging, W, H);
                Assertions.Check(MaxChannelDiff(inputColor, offOut, 0, 0, W, H) == 0, "WARP passthrough: pixels unchanged when disabled");

                // 2. Active Screen emitter at top-center (0.5, 0.18) brightens floor and casts occlusion shadow behind pillar.
                // Re-upload fresh input image first.
                D3D11Interop.SafeRelease(ref colorTex);
                colorTex = CreateColorTexture(device, W, H, inputColor);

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
                var activeParams = GodRayMath.Build(
                    activeSettings, W, H, 0.1f, Vector2.One, hasDepth: true, reversedZ: true, camera: null, linkedLightWorld: null);
                Assertions.Check(renderer.Render(context, colorTex, depthTex, activeParams) && renderer.LastRenderHadDepth,
                    "WARP render active with depth SRV succeeds");
                var activeOut = ReadBack(context, colorTex, staging, W, H);

                // Unoccluded lower-left floor (x=20, y=90) receives luminous sky rays (> input luma).
                var unoccludedIn = Luma(inputColor, W, 20, 90);
                var unoccludedOut = Luma(activeOut, W, 20, 90);
                Assertions.Check(unoccludedOut > unoccludedIn + 5f,
                    $"WARP god rays brighten unoccluded floor ({unoccludedIn:F1} -> {unoccludedOut:F1})");

                // Occluded lower-center behind depth pillar (x=64, y=90) is darker than unoccluded left/right floor.
                var occludedOut = Luma(activeOut, W, 64, 90);
                var rightOut = Luma(activeOut, W, 108, 90);
                Assertions.Check(occludedOut + 2f < MathF.Min(unoccludedOut, rightOut),
                    $"WARP depth pillar casts shadow streak ({occludedOut:F1} < {unoccludedOut:F1} / {rightOut:F1})");

                // 3. DLSS sub-rect depth (0.67x0.67 top-left corner) keeps pillar shadow aligned at x=64.
                D3D11Interop.SafeRelease(ref colorTex);
                D3D11Interop.SafeRelease(ref depthTex);
                colorTex = CreateColorTexture(device, W, H, inputColor);
                depthTex = CreateDepthTexture(device, W, H, MakeDepthPattern(W, H, scaleX: 0.67f, scaleY: 0.67f));
                var dlssParams = GodRayMath.Build(
                    activeSettings, W, H, 0.1f, new Vector2(0.67f, 0.67f), hasDepth: true, reversedZ: true, camera: null, linkedLightWorld: null);
                Assertions.Check(renderer.Render(context, colorTex, depthTex, dlssParams), "WARP DLSS sub-rect depth render succeeds");
                var dlssOut = ReadBack(context, colorTex, staging, W, H);
                var dlssCenter = Luma(dlssOut, W, 64, 90);
                var dlssSide = Luma(dlssOut, W, 20, 90);
                Assertions.Check(dlssCenter + 2f < dlssSide,
                    $"WARP DLSS sub-rect depth aligns pillar shadow ({dlssCenter:F1} < {dlssSide:F1})");

                // 4. Debug views (BrightMask & RaysOnly) + ReleaseTargets + resize to 160x90.
                D3D11Interop.SafeRelease(ref colorTex);
                colorTex = CreateColorTexture(device, W, H, inputColor);
                var maskParams = GodRayMath.Build(
                    activeSettings with { DebugView = GodRayDebugView.BrightMask },
                    W, H, 0.1f, new Vector2(0.67f, 0.67f), hasDepth: true, reversedZ: true, camera: null, linkedLightWorld: null);
                Assertions.Check(renderer.Render(context, colorTex, depthTex, maskParams), "WARP BrightMask debug view renders");
                var maskOut = ReadBack(context, colorTex, staging, W, H);
                Assertions.Check(Luma(maskOut, W, 20, 20) > 100f && Luma(maskOut, W, 64, 20) < 10f,
                    $"WARP BrightMask isolates open sky vs depth pillar (sky={Luma(maskOut, W, 20, 20):F1}, pillar={Luma(maskOut, W, 64, 20):F1})");

                renderer.ReleaseTargets();
                D3D11Interop.SafeRelease(ref colorTex);
                D3D11Interop.SafeRelease(ref depthTex);
                D3D11Interop.SafeRelease(ref staging);

                const int W2 = 160;
                const int H2 = 90;
                colorTex = CreateColorTexture(device, W2, H2, MakeColorPattern(W2, H2));
                depthTex = CreateDepthTexture(device, W2, H2, MakeDepthPattern(W2, H2, 1f, 1f));
                staging = CreateStagingTexture(device, W2, H2);
                var resizedParams = GodRayMath.Build(
                    activeSettings, W2, H2, 0.1f, Vector2.One, hasDepth: true, reversedZ: true, camera: null, linkedLightWorld: null);
                Assertions.Check(renderer.Render(context, colorTex, depthTex, resizedParams) && renderer.Width == W2 && renderer.Height == H2,
                    "WARP resize after ReleaseTargets recreates 160x90 targets cleanly");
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
            renderer.Dispose();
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
        // Reversed-Z: 0 = sky/infinity; 0.05 = ~2m foreground occluder pillar at center x.
        var pillarMinX = (int)(width * 0.44f * scaleX);
        var pillarMaxX = (int)(width * 0.56f * scaleX);
        var pillarMaxY = (int)(height * 0.85f * scaleY);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var isPillar = x >= pillarMinX && x <= pillarMaxX && y <= pillarMaxY;
                depth[y * width + x] = isPillar ? 0.05f : 0f;
            }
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
            var init = new D3D11Interop.D3D11SubresourceData
            {
                SysMem = (nint)pData,
                SysMemPitch = (uint)(width * 4),
            };
            var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, &init, out var tex);
            if (hr < 0)
                throw new InvalidOperationException($"CreateColorTexture failed: 0x{hr:X8}");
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
            var init = new D3D11Interop.D3D11SubresourceData
            {
                SysMem = (nint)pData,
                SysMemPitch = (uint)(width * 4),
            };
            var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, &init, out var tex);
            if (hr < 0)
                throw new InvalidOperationException($"CreateDepthTexture failed: 0x{hr:X8}");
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
        if (hr < 0)
            throw new InvalidOperationException($"CreateStagingTexture failed: 0x{hr:X8}");
        return tex;
    }

    private static byte[] ReadBack(nint context, nint srcTex, nint stagingTex, int width, int height)
    {
        D3D11Interop.ContextCopyResource(context, stagingTex, srcTex);
        var hr = D3D11Interop.ContextMap(context, stagingTex, 0, D3D11Interop.D3D11MapRead, 0, out var mapped);
        if (hr < 0)
            throw new InvalidOperationException($"Map staging failed: 0x{hr:X8}");
        try
        {
            var result = new byte[width * height * 4];
            for (var y = 0; y < height; y++)
            {
                var rowPtr = mapped.Data + y * (int)mapped.RowPitch;
                Marshal.Copy(rowPtr, result, y * width * 4, width * 4);
            }
            return result;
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

    private static int MaxChannelDiff(byte[] a, byte[] b, int x0, int y0, int x1, int y1)
    {
        var max = 0;
        var len = Math.Min(a.Length, b.Length);
        for (var i = 0; i < len; i++)
            max = Math.Max(max, Math.Abs(a[i] - b[i]));
        return max;
    }
}
