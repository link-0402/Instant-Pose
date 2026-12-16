using System.Numerics;
using InstantPose.Game;
using InstantPose.Graphics;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

internal static unsafe class HdrCaptureGpuScenarios
{
    public static void Run()
    {
        Scenarios.Run(VerifyHdrHeadroomPreservationAndHeatmapWarp);
    }

    static void VerifyHdrHeadroomPreservationAndHeatmapWarp()
    {
        var hr = D3D11Interop.D3D11CreateDevice(
            0, D3D11Interop.D3DDriverTypeWarp, 0, 0, null, 0, D3D11Interop.D3D11SdkVersion,
            out var device, out _, out var context);
        Assertions.Check(hr >= 0 && device != 0 && context != 0, $"HDR WARP device created (hr=0x{hr:X8})");
        if (hr < 0 || device == 0 || context == 0)
            return;

        using var pipeline = new PostFxPipeline(device);
        pipeline.Register(new ColorGradePass());
        using var hdrRes = new HdrCaptureResources(device);

        const int W = 64;
        const int H = 64;
        var hdrTex = CreateHdrTestTexture(device, W, H);
        var backbuffer = CreateRgba8Texture(device, W, H, r: 255, g: 255, b: 0); // Clipped SDR equivalent
        var staging = CreateStagingTexture(device, W, H);

        try
        {
            Assertions.Check(hdrRes.CopyFrom(context, hdrTex) && hdrRes.HasCaptureThisFrame && hdrRes.Srv != 0,
                "HdrCaptureResources copies RGBA16F source cleanly");

            var captures = new PostFxCaptureInputs
            {
                HdrSrv = hdrRes.Srv,
                HdrWidth = hdrRes.Width,
                HdrHeight = hdrRes.Height,
                HdrScale = Vector2.One,
            };

            // 1. Apply -2.0 EV (x0.25 linear) on HDR (4.0, 2.0, 0.0) -> (1.0, 0.5, 0.0) -> sRGB (255, ~186, 0)
            var evMinus2 = ColorGradeMath.Build(ColorGradeSettings.Default with { Enabled = true, ExposureEv = -2.0f }, W, H, 0f);
            var hdrFrame = new PostFxFrameData
            {
                Width = W, Height = H, NearPlane = 0.1f, FarPlane = 1000f, DepthScale = Vector2.One,
                ColorGradeActive = true, ColorGrade = evMinus2,
                UsePreTonemapHdr = true, HdrDebugView = HdrDebugView.Final,
            };
            Assertions.Check(pipeline.Render(context, backbuffer, 0, hdrFrame, captures) && pipeline.LastUsedHdrInput && pipeline.Problem == null,
                "PostFxPipeline renders Pre-Tonemap HDR input cleanly");
            var outHdr = ReadBack(context, backbuffer, staging, W, H);
            var pxHdr = Pixel(outHdr, W, W / 2, H / 2);
            Assertions.Check(pxHdr.R >= 253 && pxHdr.G is >= 182 and <= 190 && pxHdr.B == 0,
                $"HDR headroom preserved after -2 EV ((4.0,2.0,0.0) -> sRGB ({pxHdr.R},{pxHdr.G},{pxHdr.B}))");

            // 2. Same ColorGrade without HDR input (SDR fallback) clips at (136,136,0)
            D3D11Interop.SafeRelease(ref backbuffer);
            backbuffer = CreateRgba8Texture(device, W, H, r: 255, g: 255, b: 0);
            Assertions.Check(pipeline.Render(context, backbuffer, 0, hdrFrame, default) && !pipeline.LastUsedHdrInput,
                "PostFxPipeline falls back automatically when HdrSrv == 0");
            var outSdr = ReadBack(context, backbuffer, staging, W, H);
            var pxSdr = Pixel(outSdr, W, W / 2, H / 2);
            Assertions.Check(pxSdr.R is >= 132 and <= 140 && pxSdr.G is >= 132 and <= 140,
                $"SDR fallback compresses clipped input symmetrically (({pxSdr.R},{pxSdr.G},{pxSdr.B}))");

            // 3. HdrHeatmap renders dim grayscale for <= 1.0 (left) and warm red/magenta for > 5.0 (right)
            var heatFrame = new PostFxFrameData
            {
                Width = W, Height = H, NearPlane = 0.1f, FarPlane = 1000f, DepthScale = Vector2.One,
                UsePreTonemapHdr = true, HdrDebugView = HdrDebugView.HdrHeatmap,
            };
            Assertions.Check(pipeline.Render(context, backbuffer, 0, heatFrame, captures),
                "HdrHeatmap debug view renders cleanly with 0 active FX passes");
            var outHeat = ReadBack(context, backbuffer, staging, W, H);
            var leftHeat = Pixel(outHeat, W, W / 4, H / 2);   // (0.5, 0.5, 0.5) <= 1.0 -> dim grayscale
            var rightHeat = Pixel(outHeat, W, W * 3 / 4, H / 2); // (8.0, 2.0, 0.0) > 5.0 -> hot magenta/red
            Assertions.Check(Math.Abs(leftHeat.R - leftHeat.G) <= 1 && Math.Abs(leftHeat.G - leftHeat.B) <= 1 && leftHeat.R < 140,
                $"HdrHeatmap keeps SDR region grayscale ({leftHeat.R},{leftHeat.G},{leftHeat.B})");
            Assertions.Check(rightHeat.R > 240 && rightHeat.B > 100 && rightHeat.G < 80,
                $"HdrHeatmap highlights >5.0 HDR peak in red/magenta ({rightHeat.R},{rightHeat.G},{rightHeat.B})");
        }
        finally
        {
            D3D11Interop.SafeRelease(ref staging);
            D3D11Interop.SafeRelease(ref backbuffer);
            D3D11Interop.SafeRelease(ref hdrTex);
            hdrRes.Dispose();
            pipeline.Dispose();
            D3D11Interop.SafeRelease(ref context);
            D3D11Interop.SafeRelease(ref device);
        }
    }

    private static nint CreateHdrTestTexture(nint device, int w, int h)
    {
        var pixels = new ushort[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = (y * w + x) * 4;
                // Left band (x < 24): SDR (0.5,0.5,0.5); Middle (24..40): (4.0,2.0,0.0); Right (>40): (8.0,2.0,0.0)
                float r = x < 24 ? 0.5f : x <= 40 ? 4.0f : 8.0f;
                float g = x < 24 ? 0.5f : 2.0f;
                float b = x < 24 ? 0.5f : 0.0f;
                pixels[i + 0] = BitConverter.HalfToUInt16Bits((Half)r);
                pixels[i + 1] = BitConverter.HalfToUInt16Bits((Half)g);
                pixels[i + 2] = BitConverter.HalfToUInt16Bits((Half)b);
                pixels[i + 3] = BitConverter.HalfToUInt16Bits((Half)1.0f);
            }
        }
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1,
            Format = D3D11Interop.DxgiFormatR16G16B16A16Float,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindShaderResource,
        };
        fixed (ushort* p = pixels)
        {
            var init = new D3D11Interop.D3D11SubresourceData { SysMem = (nint)p, SysMemPitch = (uint)(w * 8) };
            var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, &init, out var tex);
            if (hr < 0) throw new InvalidOperationException($"CreateHdrTestTexture failed: 0x{hr:X8}");
            return tex;
        }
    }

    private static nint CreateRgba8Texture(nint device, int w, int h, byte r, byte g, byte b)
    {
        var data = new byte[w * h * 4];
        for (var i = 0; i < data.Length; i += 4)
        {
            data[i + 0] = r; data[i + 1] = g; data[i + 2] = b; data[i + 3] = 255;
        }
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1,
            Format = D3D11Interop.DxgiFormatR8G8B8A8Unorm,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindRenderTarget | D3D11Interop.D3D11BindShaderResource,
        };
        fixed (byte* p = data)
        {
            var init = new D3D11Interop.D3D11SubresourceData { SysMem = (nint)p, SysMemPitch = (uint)(w * 4) };
            var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, &init, out var tex);
            if (hr < 0) throw new InvalidOperationException($"CreateRgba8Texture failed: 0x{hr:X8}");
            return tex;
        }
    }

    private static nint CreateStagingTexture(nint device, int w, int h)
    {
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1,
            Format = D3D11Interop.DxgiFormatR8G8B8A8Unorm,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Interop.D3D11UsageStaging, CpuAccessFlags = D3D11Interop.D3D11CpuAccessRead,
        };
        var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, null, out var tex);
        if (hr < 0) throw new InvalidOperationException($"CreateStagingTexture failed: 0x{hr:X8}");
        return tex;
    }

    private static (byte R, byte G, byte B) Pixel(byte[] rgba, int w, int x, int y)
    {
        var i = (y * w + x) * 4;
        return (rgba[i], rgba[i + 1], rgba[i + 2]);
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
