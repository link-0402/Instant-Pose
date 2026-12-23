using System.Numerics;
using InstantPose.Game;
using InstantPose.Graphics;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// Real D3D11 WARP GPU verification of <see cref="DepthBackdropPass"/> inside <see cref="PostFxPipeline"/>:
/// foreground 2m preservation vs 20m ChromaGreen cutout, SplitGradeOnly darkening, CustomImage WIC load,
/// MatteOnly debug view, and DLSS 0.67x sub-rect alignment.
/// </summary>
internal static unsafe class DepthBackdropGpuScenarios
{
    public static void Run()
    {
        Scenarios.Run(VerifyDepthBackdropCutoffModesAndDlssWarp);
    }

    static void VerifyDepthBackdropCutoffModesAndDlssWarp()
    {
        var hr = D3D11Interop.D3D11CreateDevice(
            0, D3D11Interop.D3DDriverTypeWarp, 0, 0, null, 0, D3D11Interop.D3D11SdkVersion,
            out var device, out _, out var context);
        Assertions.Check(hr >= 0 && device != 0 && context != 0, $"Backdrop WARP device created (hr=0x{hr:X8})");
        if (hr < 0 || device == 0 || context == 0)
            return;

        var tmpPng = Path.Combine(Path.GetTempPath(), $"instantpose-bd-gpu-{Guid.NewGuid():N}.png");
        using var pipeline = new PostFxPipeline(device);
        pipeline.Register(new DepthBackdropPass());
        try
        {
            using (var stream = typeof(DepthBackdropGpuScenarios).Assembly.GetManifestResourceStream("InstantPose.Tests.ImagePoseWide.png")!)
            using (var fs = File.Create(tmpPng))
                stream.CopyTo(fs);

            const int W = 128;
            const int H = 96;
            var uniformGray = MakeSolidColor(W, H, 180, 120, 90);
            var splitDepth = MakeTwoBandDepth(W, H, 1f, 1f); // left half = 2m, right half = 20m

            var colorTex = CreateColorTexture(device, W, H, uniformGray);
            var depthTex = CreateDepthTexture(device, W, H, splitDepth);
            var staging = CreateStagingTexture(device, W, H);
            try
            {
                var baseFrame = new PostFxFrameData
                {
                    Width = W,
                    Height = H,
                    NearPlane = 0.1f,
                    FarPlane = 1000f,
                    DepthScale = Vector2.One,
                    HasDepth = true,
                    ReversedZ = true,
                    BackdropActive = true,
                    BackdropFit = BackdropFitMode.Cover,
                    BackdropImageScale = 1.0f,
                };

                // 1. ChromaGreen at Cutoff=6m: left half (2m) untouched, right half (20m) pure green (0,255,0)
                var chroma = BackdropMath.Build(
                    BackdropSettings.Default with { Enabled = true, Mode = BackdropMode.ChromaGreen, CutoffMeters = 6.0f, FeatherMeters = 0.25f },
                    new EffectView(W, H, 0.1f, 1000f, Vector2.One, true, true, false, (Matrix4x4.Identity, Matrix4x4.Identity)));
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, baseFrame with { Backdrop = chroma }) && pipeline.Problem == null,
                    "Backdrop WARP ChromaGreen renders cleanly");
                var outChroma = ReadBack(context, colorTex, staging, W, H);
                var fgPx = Pixel(outChroma, W, 20, 48);
                var bgPx = Pixel(outChroma, W, 100, 48);
                Assertions.Check(Math.Abs(fgPx.R - 180) <= 2 && Math.Abs(fgPx.G - 120) <= 2 && Math.Abs(fgPx.B - 90) <= 2,
                    $"Backdrop WARP leaves 2m foreground untouched ({fgPx.R},{fgPx.G},{fgPx.B})");
                Assertions.Check(bgPx.R <= 2 && bgPx.G >= 253 && bgPx.B <= 2,
                    $"Backdrop WARP replaces 20m background with ChromaGreen ({bgPx.R},{bgPx.G},{bgPx.B})");

                // 2. SplitGradeOnly (-2.0 EV): foreground untouched, background visibly darker
                D3D11Interop.SafeRelease(ref colorTex);
                colorTex = CreateColorTexture(device, W, H, uniformGray);
                var split = BackdropMath.Build(
                    BackdropSettings.Default with { Enabled = true, Mode = BackdropMode.SplitGradeOnly, CutoffMeters = 6.0f, FeatherMeters = 0.25f, BgExposure = -2.0f, BgSaturation = 0.0f },
                    new EffectView(W, H, 0.1f, 1000f, Vector2.One, true, true, false, (Matrix4x4.Identity, Matrix4x4.Identity)));
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, baseFrame with { Backdrop = split }), "Backdrop WARP SplitGradeOnly renders");
                var outSplit = ReadBack(context, colorTex, staging, W, H);
                var fgS = Pixel(outSplit, W, 20, 48);
                var bgS = Pixel(outSplit, W, 100, 48);
                Assertions.Check(Math.Abs(fgS.R - 180) <= 2 && bgS.R < 100 && Math.Abs(bgS.R - bgS.B) <= 2,
                    $"Backdrop WARP SplitGradeOnly darkens & desaturates BG only (fg={fgS.R}, bg=({bgS.R},{bgS.G},{bgS.B}))");

                // 3. MatteOnly debug view: black FG (0), white BG (255)
                D3D11Interop.SafeRelease(ref colorTex);
                colorTex = CreateColorTexture(device, W, H, uniformGray);
                var matte = BackdropMath.Build(
                    BackdropSettings.Default with { Enabled = true, CutoffMeters = 6.0f, FeatherMeters = 0.25f, DebugView = BackdropDebugView.MatteOnly },
                    new EffectView(W, H, 0.1f, 1000f, Vector2.One, true, true, false, (Matrix4x4.Identity, Matrix4x4.Identity)));
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, baseFrame with { Backdrop = matte }), "Backdrop WARP MatteOnly renders");
                var outMatte = ReadBack(context, colorTex, staging, W, H);
                Assertions.Check(Pixel(outMatte, W, 20, 48).R <= 2 && Pixel(outMatte, W, 100, 48).R >= 253,
                    "Backdrop WARP MatteOnly outputs 0 FG and 255 BG");

                // 4. CustomImage decoded via WIC & rendered onto 20m BG while 2m FG stays intact
                D3D11Interop.SafeRelease(ref colorTex);
                colorTex = CreateColorTexture(device, W, H, uniformGray);
                var customImg = BackdropMath.Build(
                    BackdropSettings.Default with { Enabled = true, Mode = BackdropMode.CustomImage, CutoffMeters = 6.0f, FeatherMeters = 0.25f, ImageFile = tmpPng },
                    new EffectView(W, H, 0.1f, 1000f, Vector2.One, true, true, false, (Matrix4x4.Identity, Matrix4x4.Identity)));
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, baseFrame with { Backdrop = customImg, BackdropImagePath = tmpPng }) && pipeline.Problem == null,
                    "Backdrop WARP CustomImage WIC upload & composite succeeds");
                var outImg = ReadBack(context, colorTex, staging, W, H);
                var fgImg = Pixel(outImg, W, 20, 48);
                var bgImg = Pixel(outImg, W, 100, 48);
                Assertions.Check(Math.Abs(fgImg.R - 180) <= 2 && (bgImg.R != 180 || bgImg.G != 120 || bgImg.B != 90),
                    $"Backdrop WARP CustomImage composites PNG onto BG ({bgImg.R},{bgImg.G},{bgImg.B}) while keeping FG ({fgImg.R},{fgImg.G},{fgImg.B})");

                // 5. DLSS 0.67x sub-rect cutout alignment
                D3D11Interop.SafeRelease(ref colorTex);
                D3D11Interop.SafeRelease(ref depthTex);
                colorTex = CreateColorTexture(device, W, H, uniformGray);
                depthTex = CreateDepthTexture(device, W, H, MakeTwoBandDepth(W, H, 0.67f, 0.67f));
                var dlssChroma = BackdropMath.Build(
                    BackdropSettings.Default with { Enabled = true, Mode = BackdropMode.ChromaGreen, CutoffMeters = 6.0f, FeatherMeters = 0.25f },
                    new EffectView(W, H, 0.1f, 1000f, new Vector2(0.67f, 0.67f), true, true, false, (Matrix4x4.Identity, Matrix4x4.Identity)));
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, baseFrame with { DepthScale = new Vector2(0.67f, 0.67f), Backdrop = dlssChroma }),
                    "Backdrop WARP DLSS 0.67x renders");
                var outDlss = ReadBack(context, colorTex, staging, W, H);
                var fgD = Pixel(outDlss, W, 20, 48);
                var bgD = Pixel(outDlss, W, 100, 80); // y=80 is outside 0.67*96=64 in raw depth, but scaled UV samples y=53 inside active 20m right side
                Assertions.Check(Math.Abs(fgD.R - 180) <= 2 && bgD.G >= 253,
                    $"Backdrop WARP DLSS sub-rect aligns FG/BG cutout cleanly (fgR={fgD.R}, bgG={bgD.G})");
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
            if (File.Exists(tmpPng)) File.Delete(tmpPng);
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

    private static float[] MakeTwoBandDepth(int w, int h, float scaleX, float scaleY)
    {
        var d = new float[w * h];
        var halfX = w * scaleX * 0.5f;
        var maxY = h * scaleY;
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                d[y * w + x] = (y > maxY || x >= halfX) ? 0.005f : 0.05f; // 20m vs 2m at near=0.1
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
