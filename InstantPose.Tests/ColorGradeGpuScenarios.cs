using System.Numerics;
using InstantPose.Game;
using InstantPose.Graphics;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// Real D3D11 WARP GPU verification of <see cref="ColorGradePass"/> inside <see cref="PostFxPipeline"/>:
/// identity roundtrip, +1 EV exposure doubling, 3D <c>.cube</c> LUT hardware trilinear lookup &amp; channel swap,
/// optical vignette corner falloff, SplitCompare wipe, and full 4-pass chain execution.
/// </summary>
internal static unsafe class ColorGradeGpuScenarios
{
    public static void Run()
    {
        Scenarios.Run(VerifyColorGradeLutVignetteAndFullFourPassChainWarp);
    }

    static void VerifyColorGradeLutVignetteAndFullFourPassChainWarp()
    {
        var hr = D3D11Interop.D3D11CreateDevice(
            0, D3D11Interop.D3DDriverTypeWarp, 0, 0, null, 0, D3D11Interop.D3D11SdkVersion,
            out var device, out _, out var context);
        Assertions.Check(hr >= 0 && device != 0 && context != 0, $"ColorGrade WARP device created (hr=0x{hr:X8})");
        if (hr < 0 || device == 0 || context == 0)
            return;

        var idLutPath = Path.Combine(Path.GetTempPath(), $"instantpose-id33-{Guid.NewGuid():N}.cube");
        var swapLutPath = Path.Combine(Path.GetTempPath(), $"instantpose-swap17-{Guid.NewGuid():N}.cube");
        using var pipeline = new PostFxPipeline(device);
        pipeline.Register(new DepthBackdropPass());
        pipeline.Register(new GodRayPass());
        pipeline.Register(new BokehDofPass());
        pipeline.Register(new ColorGradePass());

        try
        {
            File.WriteAllText(idLutPath, ColorGradeScenarios.BuildIdentityCubeText(33, swapRb: false));
            File.WriteAllText(swapLutPath, ColorGradeScenarios.BuildIdentityCubeText(17, swapRb: true));

            const int W = 128;
            const int H = 96;
            var testImg = MakeTestColorImage(W, H, r: 186, g: 120, b: 64);

            var colorTex = CreateColorTexture(device, W, H, testImg);
            var depthTex = CreateDepthTexture(device, W, H, MakeSplitDepth(W, H));
            var staging = CreateStagingTexture(device, W, H);
            try
            {
                var baseFrame = new PostFxFrameData
                {
                    Width = W, Height = H, NearPlane = 0.1f, FarPlane = 1000f,
                    DepthScale = Vector2.One, HasDepth = true, ReversedZ = true,
                    ColorGradeActive = true,
                };

                // 1. Neutral ColorGrade preserves pixel values within <= 1 byte
                var neutral = ColorGradeMath.Build(ColorGradeSettings.Default with { Enabled = true }, W, H, 0f);
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, baseFrame with { ColorGrade = neutral }) && pipeline.Problem == null,
                    "ColorGrade WARP neutral renders cleanly");
                var outNeutral = ReadBack(context, colorTex, staging, W, H);
                var cNeu = Pixel(outNeutral, W, W / 2, H / 2);
                Assertions.Check(Math.Abs(cNeu.R - 186) <= 1 && Math.Abs(cNeu.G - 120) <= 1 && Math.Abs(cNeu.B - 64) <= 1,
                    $"ColorGrade WARP neutral preserves color within 1 byte ({cNeu.R},{cNeu.G},{cNeu.B})");

                // 2. +1 EV doubles linear luminance on mid-dark input
                var darkImg = MakeTestColorImage(W, H, r: 100, g: 100, b: 100);
                D3D11Interop.SafeRelease(ref colorTex);
                colorTex = CreateColorTexture(device, W, H, darkImg);
                var evPlus1 = ColorGradeMath.Build(ColorGradeSettings.Default with { Enabled = true, ExposureEv = 1.0f }, W, H, 0f);
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, baseFrame with { ColorGrade = evPlus1 }), "ColorGrade WARP +1 EV renders");
                var outEv = ReadBack(context, colorTex, staging, W, H);
                var cEv = Pixel(outEv, W, W / 2, H / 2);
                // 100 sRGB -> ~0.1275 linear * 2 = 0.255 linear -> ~137 sRGB
                Assertions.Check(cEv.R is >= 134 and <= 141, $"ColorGrade WARP +1 EV doubles linear channel cleanly (100 -> {cEv.R})");

                // 3. 33^3 identity .cube LUT preserves image <= 1 byte
                D3D11Interop.SafeRelease(ref colorTex);
                colorTex = CreateColorTexture(device, W, H, testImg);
                var idLut = ColorGradeMath.Build(ColorGradeSettings.Default with { Enabled = true, LutFile = idLutPath }, W, H, 0f);
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, baseFrame with { ColorGrade = idLut, LutFilePath = idLutPath }) && pipeline.Problem == null,
                    "ColorGrade WARP 33^3 identity .cube LUT uploads & renders cleanly");
                var outIdLut = ReadBack(context, colorTex, staging, W, H);
                var cId = Pixel(outIdLut, W, W / 2, H / 2);
                Assertions.Check(Math.Abs(cId.R - 186) <= 2 && Math.Abs(cId.G - 120) <= 2 && Math.Abs(cId.B - 64) <= 2,
                    $"ColorGrade WARP 33^3 identity LUT preserves pixel ({cId.R},{cId.G},{cId.B})");

                // 4. 17^3 swap-RB .cube LUT swaps R and B channels accurately + Vignette darkens corners
                D3D11Interop.SafeRelease(ref colorTex);
                colorTex = CreateColorTexture(device, W, H, testImg);
                var swapLut = ColorGradeMath.Build(
                    ColorGradeSettings.Default with { Enabled = true, LutFile = swapLutPath, VignetteAmount = 0.75f }, W, H, 0f);
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, baseFrame with { ColorGrade = swapLut, LutFilePath = swapLutPath }) && pipeline.Problem == null,
                    "ColorGrade WARP swap-RB LUT + Vignette renders");
                var outSwap = ReadBack(context, colorTex, staging, W, H);
                var centerPx = Pixel(outSwap, W, W / 2, H / 2);
                var cornerPx = Pixel(outSwap, W, 2, 2);
                Assertions.Check(Math.Abs(centerPx.R - 64) <= 4 && Math.Abs(centerPx.G - 120) <= 3 && Math.Abs(centerPx.B - 186) <= 4,
                    $"ColorGrade WARP 17^3 LUT swaps R<->B accurately ({centerPx.R},{centerPx.G},{centerPx.B})");
                Assertions.Check(cornerPx.B < centerPx.B * 0.65f,
                    $"ColorGrade WARP optical vignette darkens corners ({cornerPx.B} < {centerPx.B * 0.65f:F1})");

                // 5. SplitCompare leaves left side ungraded and grades right side
                D3D11Interop.SafeRelease(ref colorTex);
                colorTex = CreateColorTexture(device, W, H, testImg);
                var split = ColorGradeMath.Build(
                    ColorGradeSettings.Default with { Enabled = true, LutFile = swapLutPath, DebugView = ColorGradeDebugView.SplitCompare }, W, H, 0f);
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, baseFrame with { ColorGrade = split, LutFilePath = swapLutPath }),
                    "ColorGrade WARP SplitCompare renders");
                var outSplit = ReadBack(context, colorTex, staging, W, H);
                var leftPx = Pixel(outSplit, W, W / 4, H / 2);
                var rightPx = Pixel(outSplit, W, W * 3 / 4, H / 2);
                Assertions.Check(Math.Abs(leftPx.R - 186) <= 2 && Math.Abs(rightPx.R - 64) <= 4,
                    $"ColorGrade WARP SplitCompare keeps left ungraded ({leftPx.R}) and right graded ({rightPx.R})");

                // 6. Full 4-pass chain (DepthBackdrop + GodRays + BokehDof + ColorGrade)
                D3D11Interop.SafeRelease(ref colorTex);
                colorTex = CreateColorTexture(device, W, H, testImg);
                var proj = new Matrix4x4 { M11 = 4.72f, M22 = 7.08f, M33 = 0f, M34 = -1f, M43 = 0.1f };
                var bdParams = BackdropMath.Build(BackdropSettings.Default with { Enabled = true, CutoffMeters = 6f }, new EffectView(W, H, 0.1f, 1000f, Vector2.One, true, true, false, (Matrix4x4.Identity, Matrix4x4.Identity)));
                var grParams = GodRayMath.Build(GodRaySettings.Default with { Enabled = true, Intensity = 1.0f, UseJitter = false }, W, H, 0.1f, Vector2.One, true, true, null, null);
                var dofParams = DofMath.Build(DofSettings.Default with { Enabled = true, FocusMode = DofFocusMode.Manual, ManualDistance = 2f }, new EffectView(W, H, 0.1f, 1000f, Vector2.One, true, true, false, (Matrix4x4.Identity, proj)), 2f);
                var chainFrame = baseFrame with
                {
                    BackdropActive = true, Backdrop = bdParams,
                    GodRaysActive = true, GodRays = grParams,
                    DofActive = true, Dof = dofParams,
                    ColorGradeActive = true, ColorGrade = idLut, LutFilePath = idLutPath,
                };
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, chainFrame) && pipeline.LastActivePassCount == 4 && pipeline.Problem == null,
                    $"Full 4-pass PostFx chain (Backdrop -> GodRays -> BokehDof -> ColorGrade) renders cleanly (passes={pipeline.LastActivePassCount}, err={pipeline.Problem})");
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
            if (File.Exists(idLutPath)) File.Delete(idLutPath);
            if (File.Exists(swapLutPath)) File.Delete(swapLutPath);
        }
    }

    private static (byte R, byte G, byte B) Pixel(byte[] rgba, int w, int x, int y)
    {
        var i = (y * w + x) * 4;
        return (rgba[i], rgba[i + 1], rgba[i + 2]);
    }

    private static byte[] MakeTestColorImage(int w, int h, byte r, byte g, byte b)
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

    private static float[] MakeSplitDepth(int w, int h)
    {
        var d = new float[w * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                d[y * w + x] = x >= w / 2 ? 0.005f : 0.05f;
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
