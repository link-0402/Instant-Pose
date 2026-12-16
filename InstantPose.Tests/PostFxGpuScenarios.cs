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

                // 2. Active GodRayPass inside linear RGBA16F ping-pong brightens floor & casts pillar shadow streak.
                var activeFrame = bypassFrame with { Bypass = false };
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, activeFrame) &&
                                 pipeline.LastActivePassCount == 1 && pipeline.LastRenderHadDepth && pipeline.Problem == null,
                    "PostFx WARP active GodRayPass executes via RGBA16F ping-pong");
                var activeOut = ReadBack(context, colorTex, staging, W, H);
                var unoccLuma = Luma(activeOut, W, 20, 90);
                var occLuma = Luma(activeOut, W, 64, 90);
                Assertions.Check(unoccLuma > Luma(inputColor, W, 20, 90) + 5f && occLuma + 2f < unoccLuma,
                    $"PostFx WARP god rays brighten floor and cast pillar shadow (unocc={unoccLuma:F1}, occ={occLuma:F1})");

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
