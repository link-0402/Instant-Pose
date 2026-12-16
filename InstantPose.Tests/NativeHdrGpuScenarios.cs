using System.Numerics;
using InstantPose.Game;
using InstantPose.Graphics;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

internal static unsafe class NativeHdrGpuScenarios
{
    public static void Run()
    {
        Scenarios.Run(VerifyScRgbPipelineRoundtripDlssAndHeatmapWarp);
    }

    static void VerifyScRgbPipelineRoundtripDlssAndHeatmapWarp()
    {
        var hr = D3D11Interop.D3D11CreateDevice(
            0, D3D11Interop.D3DDriverTypeWarp, 0, 0, null, 0, D3D11Interop.D3D11SdkVersion,
            out var device, out _, out var context);
        Assertions.Check(hr >= 0 && device != 0 && context != 0, $"Native HDR WARP device created (hr=0x{hr:X8})");
        if (hr < 0 || device == 0 || context == 0)
            return;

        const int W = 64;
        const int H = 64;
        using var pipeline = new PostFxPipeline(device);
        using var hdrRes = new HdrCaptureResources(device);
        var hdrTex = CreateBandsHdrTexture(device, W, H);
        var backbuffer = CreateScRgbBackbuffer(device, W, H);
        var staging = CreateHdrStagingTexture(device, W, H);

        try
        {
            Assertions.Check(hdrRes.CopyFrom(context, hdrTex) && hdrRes.Srv != 0, "HDR test scene copied cleanly");
            var captures = new PostFxCaptureInputs
            {
                HdrSrv = hdrRes.Srv,
                HdrWidth = hdrRes.Width,
                HdrHeight = hdrRes.Height,
                HdrScale = Vector2.One,
            };

            var settings = NativeHdrSettings.Default with
            {
                Enabled = true,
                AutoPeakFromDisplay = false,
                PeakNits = 410f,
                GamePaperWhiteNits = 200f,
                UiPaperWhiteNits = 160f,
                GamutExpansion = 0f,
                DlssDetailPreservation = false,
            };

            var frame = new PostFxFrameData
            {
                Width = W,
                Height = H,
                NearPlane = 0.1f,
                FarPlane = 1000f,
                DepthScale = Vector2.One,
                UsePreTonemapHdr = true,
                NativeHdrActive = true,
                SwapchainIsScRgb = true,
                NativeHdr = NativeHdrMath.Build(settings, 410f),
            };

            // 1. Live gameplay Native HDR (0 active GPose FX passes) + linear nits screenshot readback
            var ok = pipeline.Render(context, backbuffer, 0, frame, captures, 0, captureLinearNits: true, out var capturedNits);
            Assertions.Check(ok && pipeline.LastUsedNativeHdrOutput && pipeline.LastActivePassCount == 0 && capturedNits != null,
                "PostFxPipeline renders Native HDR with 0 GPose passes and reads back linear nits");

            var nitsBlack = ReadHalfPx(capturedNits!, W, 8, 32);
            var nitsMid = ReadHalfPx(capturedNits!, W, 24, 32);
            var nitsWhite = ReadHalfPx(capturedNits!, W, 40, 32);
            var nitsPeak = ReadHalfPx(capturedNits!, W, 56, 32);
            Assertions.Check(nitsBlack.X == 0f && nitsBlack.Y == 0f && nitsBlack.Z == 0f,
                "Linear nits capture preserves exact 0-nit OLED black");
            Assertions.Check(MathF.Abs(nitsMid.X - 36f) < 2f,
                $"0.18 mid-grey maps to ~36 nits at 200-nit game paper white ({nitsMid.X:F1})");
            Assertions.Check(nitsWhite.X is >= 140f and <= 201f,
                $"1.0 scene white maps cleanly below/at 200 nits ({nitsWhite.X:F1})");
            Assertions.Check(nitsPeak.X > 320f && nitsPeak.X <= 410.5f && nitsPeak.X > nitsPeak.Y && nitsPeak.Y > 100f && nitsPeak.Z == 0f,
                $"8.0 HDR highlight rolls off smoothly toward 410 nits keeping warm hue ({nitsPeak.X:F1},{nitsPeak.Y:F1},{nitsPeak.Z:F1})");

            // Simulate the add-on's Present Gamma-2.2 -> linear scRGB decode on the encoded backbuffer
            var enc = ReadBackHalfs(context, backbuffer, staging, W, H);
            var decBlack = SimulatePresentDecode(ReadHalfPx(enc, W, 8, 32), 160f);
            var decPeak = SimulatePresentDecode(ReadHalfPx(enc, W, 56, 32), 160f);
            Assertions.Check(decBlack == Vector3.Zero, "Decoded scRGB preserves exact 0.0 OLED black");
            Assertions.Check(MathF.Abs(decPeak.X * 80f - nitsPeak.X) < 3f,
                $"Gamma-2.2 -> scRGB roundtrip matches linear nits ({decPeak.X * 80f:F1} vs {nitsPeak.X:F1})");

            // 2. DLSS detail preservation transfers sharp step edge from full-res backbuffer onto flat HDR
            var flatHdr = CreateFlatHdrTexture(device, W, H, 0.5f);
            using var flatRes = new HdrCaptureResources(device);
            Assertions.Check(flatRes.CopyFrom(context, flatHdr), "Flat HDR texture copied");
            var edgeBb = CreateStepEdgeScRgbBackbuffer(device, W, H);
            try
            {
                var dlssCaps = new PostFxCaptureInputs { HdrSrv = flatRes.Srv, HdrWidth = W, HdrHeight = H, HdrScale = Vector2.One };
                var dlssFrame = frame with
                {
                    DlssActive = true,
                    NativeHdr = NativeHdrMath.Build(settings with { DlssDetailPreservation = true }, 410f),
                };
                Assertions.Check(pipeline.Render(context, edgeBb, 0, dlssFrame, dlssCaps, 0, captureLinearNits: true, out var dlssNits) && dlssNits != null,
                    "PS_SeedHdrDlss renders cleanly");
                var leftOfEdge = ReadHalfPx(dlssNits!, W, W / 2 - 1, H / 2).X;
                var rightOfEdge = ReadHalfPx(dlssNits!, W, W / 2, H / 2).X;
                var flatFar = ReadHalfPx(dlssNits!, W, 4, H / 2).X;
                Assertions.Check(rightOfEdge > leftOfEdge + 15f && MathF.Abs(flatFar - 100f) < 2f,
                    $"DLSS detail preservation sharpens edge ({leftOfEdge:F1} -> {rightOfEdge:F1} nits) without shifting flat areas ({flatFar:F1})");
            }
            finally
            {
                D3D11Interop.SafeRelease(ref edgeBb);
                D3D11Interop.SafeRelease(ref flatHdr);
            }

            // 3. NitsHeatmap visualizes >GamePaperWhite highlights distinctly from midtones
            var heatFrame = frame with { NativeHdr = NativeHdrMath.Build(settings with { DebugView = HdrDebugView.NitsHeatmap }, 410f) };
            Assertions.Check(pipeline.Render(context, backbuffer, 0, heatFrame, captures), "NitsHeatmap renders cleanly");
            var heatEnc = ReadBackHalfs(context, backbuffer, staging, W, H);
            var hMid = SimulatePresentDecode(ReadHalfPx(heatEnc, W, 24, 32), 160f);
            var hPeak = SimulatePresentDecode(ReadHalfPx(heatEnc, W, 56, 32), 160f);
            Assertions.Check(MathF.Abs(hMid.X - hMid.Y) < 0.02f && hPeak.X > hPeak.Y && hPeak.X > hMid.X,
                $"NitsHeatmap separates mid-grey ({hMid.X:F2},{hMid.Y:F2}) from >paper-white peak ({hPeak.X:F2},{hPeak.Y:F2},{hPeak.Z:F2})");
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

    private static Vector3 SimulatePresentDecode(Vector3 encoded, float uiNits)
    {
        static float Dec(float c)
        {
            var a = MathF.Abs(c);
            return a < 1e-6f ? 0f : MathF.CopySign(MathF.Pow(a, 2.2f), c);
        }
        var scale = uiNits / 80f;
        return new Vector3(Dec(encoded.X) * scale, Dec(encoded.Y) * scale, Dec(encoded.Z) * scale);
    }

    private static Vector3 ReadHalfPx(Half[] buf, int w, int x, int y)
    {
        var o = (y * w + x) * 4;
        return new Vector3((float)buf[o], (float)buf[o + 1], (float)buf[o + 2]);
    }

    private static nint CreateBandsHdrTexture(nint device, int w, int h)
    {
        var pixels = new ushort[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = (y * w + x) * 4;
                (float r, float g, float b) = x < 16 ? (0f, 0f, 0f)
                    : x < 32 ? (0.18f, 0.18f, 0.18f)
                    : x < 48 ? (1f, 1f, 1f)
                    : (8f, 4f, 0f);
                pixels[i + 0] = BitConverter.HalfToUInt16Bits((Half)r);
                pixels[i + 1] = BitConverter.HalfToUInt16Bits((Half)g);
                pixels[i + 2] = BitConverter.HalfToUInt16Bits((Half)b);
                pixels[i + 3] = BitConverter.HalfToUInt16Bits((Half)1f);
            }
        }
        return CreateHalfTex(device, w, h, pixels, D3D11Interop.D3D11BindShaderResource);
    }

    private static nint CreateFlatHdrTexture(nint device, int w, int h, float v)
    {
        var pixels = new ushort[w * h * 4];
        var hv = BitConverter.HalfToUInt16Bits((Half)v);
        var h1 = BitConverter.HalfToUInt16Bits((Half)1f);
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i + 0] = hv; pixels[i + 1] = hv; pixels[i + 2] = hv; pixels[i + 3] = h1;
        }
        return CreateHalfTex(device, w, h, pixels, D3D11Interop.D3D11BindShaderResource);
    }

    private static nint CreateScRgbBackbuffer(nint device, int w, int h)
    {
        var pixels = new ushort[w * h * 4];
        return CreateHalfTex(device, w, h, pixels, D3D11Interop.D3D11BindRenderTarget | D3D11Interop.D3D11BindShaderResource);
    }

    private static nint CreateStepEdgeScRgbBackbuffer(nint device, int w, int h)
    {
        var pixels = new ushort[w * h * 4];
        var low = BitConverter.HalfToUInt16Bits((Half)0.35f);
        var high = BitConverter.HalfToUInt16Bits((Half)0.90f);
        var one = BitConverter.HalfToUInt16Bits((Half)1f);
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var c = x < w / 2 ? low : high;
                var i = (y * w + x) * 4;
                pixels[i + 0] = c; pixels[i + 1] = c; pixels[i + 2] = c; pixels[i + 3] = one;
            }
        }
        return CreateHalfTex(device, w, h, pixels, D3D11Interop.D3D11BindRenderTarget | D3D11Interop.D3D11BindShaderResource);
    }

    private static nint CreateHalfTex(nint device, int w, int h, ushort[] pixels, uint bindFlags)
    {
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1,
            Format = D3D11Interop.DxgiFormatR16G16B16A16Float,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = bindFlags,
        };
        fixed (ushort* p = pixels)
        {
            var init = new D3D11Interop.D3D11SubresourceData { SysMem = (nint)p, SysMemPitch = (uint)(w * 8) };
            var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, &init, out var tex);
            if (hr < 0) throw new InvalidOperationException($"CreateHalfTex failed: 0x{hr:X8}");
            return tex;
        }
    }

    private static nint CreateHdrStagingTexture(nint device, int w, int h)
    {
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1,
            Format = D3D11Interop.DxgiFormatR16G16B16A16Float,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Interop.D3D11UsageStaging,
            CpuAccessFlags = D3D11Interop.D3D11CpuAccessRead,
        };
        var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, null, out var tex);
        if (hr < 0) throw new InvalidOperationException($"CreateHdrStagingTexture failed: 0x{hr:X8}");
        return tex;
    }

    private static Half[] ReadBackHalfs(nint context, nint tex, nint staging, int w, int h)
    {
        D3D11Interop.ContextCopyResource(context, staging, tex);
        var hr = D3D11Interop.ContextMap(context, staging, 0, D3D11Interop.D3D11MapRead, 0, out var mapped);
        if (hr < 0) throw new InvalidOperationException($"Map failed: 0x{hr:X8}");
        try
        {
            var outBuf = new Half[w * h * 4];
            for (var y = 0; y < h; y++)
            {
                var src = (Half*)(mapped.Data + (nint)(y * mapped.RowPitch));
                new Span<Half>(src, w * 4).CopyTo(outBuf.AsSpan(y * w * 4, w * 4));
            }
            return outBuf;
        }
        finally
        {
            D3D11Interop.ContextUnmap(context, staging, 0);
        }
    }
}
