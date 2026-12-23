using System.Numerics;
using InstantPose.Game;
using InstantPose.Graphics;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// Real D3D11 WARP GPU verification of <see cref="BokehDofPass"/> inside <see cref="PostFxPipeline"/>:
/// tests near/focal/far 3-band blur separation, Focus Peaking, DLSS sub-rect alignment, resize, and chaining with <see cref="GodRayPass"/>.
/// </summary>
internal static unsafe class BokehDofGpuScenarios
{
    public static void Run()
    {
        Scenarios.Run(VerifyThreeBandBokehAndChainingWarp);
    }

    static void VerifyThreeBandBokehAndChainingWarp()
    {
        var hr = D3D11Interop.D3D11CreateDevice(
            0, D3D11Interop.D3DDriverTypeWarp, 0, 0, null, 0, D3D11Interop.D3D11SdkVersion,
            out var device, out _, out var context);
        Assertions.Check(hr >= 0 && device != 0 && context != 0, $"DoF WARP device created (hr=0x{hr:X8})");
        if (hr < 0 || device == 0 || context == 0)
            return;

        using var pipeline = new PostFxPipeline(device);
        pipeline.Register(new GodRayPass());
        pipeline.Register(new BokehDofPass());
        try
        {
            const int W = 192;
            const int H = 128;
            var inputColor = MakeCheckerboard(W, H, tile: 4);
            var depthFull = MakeThreeBandDepth(W, H, 1f, 1f);

            var colorTex = CreateColorTexture(device, W, H, inputColor);
            var depthTex = CreateDepthTexture(device, W, H, depthFull);
            var staging = CreateStagingTexture(device, W, H);
            try
            {
                var proj = new Matrix4x4 { M11 = 4.72222f, M22 = 7.08f, M33 = 0f, M34 = -1f, M43 = 0.1f }; // ~85mm
                var view = Matrix4x4.Identity;

                var dofSettings = DofSettings.Default with
                {
                    Enabled = true,
                    FocusMode = DofFocusMode.Manual,
                    ManualDistance = 3.0f,
                    Aperture = 1.2f,
                    MaxBlurRadius = 24f,
                    Sensor = DofSensorPreset.FullFrame,
                    FocusDeadZone = 0.05f,
                    ApertureBlades = 8,
                    HighlightBoost = 0f,
                };

                var dofParams = DofMath.Build(
                    dofSettings, new EffectView(W, H, 0.1f, 1000f, Vector2.One, hasDepth: true, reversedZ: true, isOrtho: false, camera: (view, proj)), resolvedFocusMeters: 3.0f);

                var frame = new PostFxFrameData
                {
                    Width = W,
                    Height = H,
                    NearPlane = 0.1f,
                    FarPlane = 1000f,
                    DepthScale = Vector2.One,
                    HasDepth = true,
                    ReversedZ = true,
                    DofActive = true,
                    Dof = dofParams,
                };

                // 1. 3-band blur separation: focal center sharp, near left & far right blurred
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, frame) && pipeline.LastActivePassCount == 1 && pipeline.Problem == null,
                    "DoF WARP 3-band render succeeds");
                var outPixels = ReadBack(context, colorTex, staging, W, H);
                var nearContrast = RegionContrast(outPixels, W, 16, 48, 32, 96);
                var focalContrast = RegionContrast(outPixels, W, 80, 112, 32, 96);
                var farContrast = RegionContrast(outPixels, W, 144, 176, 32, 96);

                Assertions.Check(focalContrast > 180f, $"DoF WARP keeps focal plane sharp (contrast={focalContrast:F1})");
                Assertions.Check(nearContrast < focalContrast * 0.45f, $"DoF WARP blurs near plane (near={nearContrast:F1} < {focalContrast * 0.45f:F1})");
                Assertions.Check(farContrast < focalContrast * 0.65f, $"DoF WARP blurs far background (far={farContrast:F1} < {focalContrast * 0.65f:F1})");

                // 2. Focus Peaking highlights edges only in focal plane
                D3D11Interop.SafeRelease(ref colorTex);
                colorTex = CreateColorTexture(device, W, H, inputColor);
                var peakParams = DofMath.Build(
                    dofSettings with { DebugView = DofDebugView.FocusPeaking },
                    new EffectView(W, H, 0.1f, 1000f, Vector2.One, hasDepth: true, reversedZ: true, isOrtho: false, camera: (view, proj)), resolvedFocusMeters: 3.0f);
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, frame with { Dof = peakParams }), "DoF WARP FocusPeaking renders");
                var peakOut = ReadBack(context, colorTex, staging, W, H);
                var focalCyan = MaxCyanExcess(peakOut, W, 80, 112, 32, 96);
                var farCyan = MaxCyanExcess(peakOut, W, 144, 176, 32, 96);
                Assertions.Check(focalCyan > 40f && farCyan < 10f,
                    $"DoF WARP FocusPeaking marks focal edges only (focal={focalCyan:F1}, far={farCyan:F1})");

                // 3. DLSS 0.67x sub-rect depth keeps bands aligned
                D3D11Interop.SafeRelease(ref colorTex);
                D3D11Interop.SafeRelease(ref depthTex);
                colorTex = CreateColorTexture(device, W, H, inputColor);
                depthTex = CreateDepthTexture(device, W, H, MakeThreeBandDepth(W, H, 0.67f, 0.67f));
                var dlssParams = DofMath.Build(
                    dofSettings, new EffectView(W, H, 0.1f, 1000f, new Vector2(0.67f, 0.67f), hasDepth: true, reversedZ: true, isOrtho: false, camera: (view, proj)), resolvedFocusMeters: 3.0f);
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, frame with { DepthScale = new Vector2(0.67f, 0.67f), Dof = dlssParams }),
                    "DoF WARP DLSS 0.67x sub-rect render succeeds");
                var dlssOut = ReadBack(context, colorTex, staging, W, H);
                var dlssFocal = RegionContrast(dlssOut, W, 80, 112, 32, 96);
                var dlssFar = RegionContrast(dlssOut, W, 144, 176, 32, 96);
                Assertions.Check(dlssFocal > 180f && dlssFar < dlssFocal * 0.65f,
                    $"DoF WARP DLSS sub-rect keeps focal/far separation aligned (focal={dlssFocal:F1}, far={dlssFar:F1})");

                // 4. Chained GodRayPass (Order 600) + BokehDofPass (Order 800) together
                D3D11Interop.SafeRelease(ref colorTex);
                colorTex = CreateColorTexture(device, W, H, inputColor);
                var grParams = GodRayMath.Build(
                    GodRaySettings.Default with { Enabled = true, Intensity = 1.2f, UseJitter = false },
                    W, H, 0.1f, new Vector2(0.67f, 0.67f), hasDepth: true, reversedZ: true, camera: null, linkedLightWorld: null);
                var chainedFrame = frame with
                {
                    DepthScale = new Vector2(0.67f, 0.67f),
                    GodRaysActive = true,
                    GodRays = grParams,
                    Dof = dlssParams,
                };
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, chainedFrame) && pipeline.LastActivePassCount == 2 && pipeline.Problem == null,
                    "PostFx WARP chains GodRays + BokehDof cleanly (2 active passes)");

                // 5. Resize recreation (160x90)
                pipeline.ReleaseTargets();
                D3D11Interop.SafeRelease(ref colorTex);
                D3D11Interop.SafeRelease(ref depthTex);
                D3D11Interop.SafeRelease(ref staging);

                const int W2 = 160;
                const int H2 = 90;
                colorTex = CreateColorTexture(device, W2, H2, MakeCheckerboard(W2, H2, 4));
                depthTex = CreateDepthTexture(device, W2, H2, MakeThreeBandDepth(W2, H2, 1f, 1f));
                staging = CreateStagingTexture(device, W2, H2);
                var resizeDof = DofMath.Build(
                    dofSettings, new EffectView(W2, H2, 0.1f, 1000f, Vector2.One, hasDepth: true, reversedZ: true, isOrtho: false, camera: (view, proj)), resolvedFocusMeters: 3.0f);
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, frame with { Width = W2, Height = H2, DepthScale = Vector2.One, Dof = resizeDof }) &&
                                 pipeline.Width == W2 && pipeline.Height == H2,
                    "DoF WARP resize recreates 160x90 targets cleanly");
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

    private static byte[] MakeCheckerboard(int width, int height, int tile)
    {
        var data = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var idx = (y * width + x) * 4;
                var bright = (((x / tile) + (y / tile)) & 1) == 0;
                var val = (byte)(bright ? 245 : 20);
                data[idx + 0] = val;
                data[idx + 1] = val;
                data[idx + 2] = val;
                data[idx + 3] = 255;
            }
        }
        return data;
    }

    private static float[] MakeThreeBandDepth(int width, int height, float scaleX, float scaleY)
    {
        var depth = new float[width * height];
        var band1Max = width * scaleX / 3f;
        var band2Max = width * scaleX * 2f / 3f;
        var maxY = height * scaleY;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                // Reversed-Z near=0.1m: 1.0m -> 0.1, 3.0m -> 0.03333, 20.0m -> 0.005
                float raw;
                if (y > maxY || x >= band2Max)
                    raw = 0.005f;
                else if (x < band1Max)
                    raw = 0.100f;
                else
                    raw = 0.100f / 3.0f;
                depth[y * width + x] = raw;
            }
        }
        return depth;
    }

    private static float RegionContrast(byte[] rgba, int width, int x0, int x1, int y0, int y1)
    {
        var minL = 255f;
        var maxL = 0f;
        for (var y = y0; y < y1; y++)
        {
            for (var x = x0; x < x1; x++)
            {
                var idx = (y * width + x) * 4;
                var luma = 0.2126f * rgba[idx] + 0.7152f * rgba[idx + 1] + 0.0722f * rgba[idx + 2];
                if (luma < minL) minL = luma;
                if (luma > maxL) maxL = luma;
            }
        }
        return maxL - minL;
    }

    private static float MaxCyanExcess(byte[] rgba, int width, int x0, int x1, int y0, int y1)
    {
        var best = 0f;
        for (var y = y0; y < y1; y++)
        {
            for (var x = x0; x < x1; x++)
            {
                var idx = (y * width + x) * 4;
                var excess = MathF.Min(rgba[idx + 1], rgba[idx + 2]) - rgba[idx];
                if (excess > best) best = excess;
            }
        }
        return best;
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
}
