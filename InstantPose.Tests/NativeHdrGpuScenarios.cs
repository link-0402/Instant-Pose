using System.Numerics;
using System.Text;
using InstantPose.Game;
using InstantPose.Graphics;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

internal static unsafe class NativeHdrGpuScenarios
{
    public static void Run()
    {
        Scenarios.Run(VerifyScRgbPipelineRoundtripDlssAndHeatmapWarp);
        Scenarios.Run(VerifyReShadeHdrBracketShadersWarp);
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

    static void VerifyReShadeHdrBracketShadersWarp()
    {
        var headerPath = FindRepoFile("ReShadeAddon/src/hdr_shader.hpp");
        if (string.IsNullOrEmpty(headerPath) || !File.Exists(headerPath))
            return;

        var hlsl = ExtractRawHlsl(File.ReadAllText(headerPath));
        Assertions.Check(hlsl.Contains("PS_ClampForSdrFx") && hlsl.Contains("PS_RestoreAndDecode"),
            "Extracted native add-on HLSL from hdr_shader.hpp");

        var hr = D3D11Interop.D3D11CreateDevice(
            0, D3D11Interop.D3DDriverTypeWarp, 0, 0, null, 0, D3D11Interop.D3D11SdkVersion,
            out var device, out _, out var context);
        Assertions.Check(hr >= 0 && device != 0 && context != 0, $"HDR bracket WARP device created (hr=0x{hr:X8})");
        if (hr < 0 || device == 0 || context == 0)
            return;

        const int W = 4;
        const int H = 1;
        nint vs = 0, psClamp = 0, psRestore = 0, psDecode = 0;
        nint cb = 0, blendOpaque = 0, dsDisabled = 0, rsNone = 0;
        nint origTex = 0, origSrv = 0, clampedTex = 0, clampedRtv = 0, clampedSrv = 0;
        nint sdrModTex = 0, sdrModSrv = 0, outTex = 0, outRtv = 0, staging = 0;
        try
        {
            Assertions.Check(CompileShader(device, hlsl, "VS_Main", "vs_5_0", false, out vs), "VS_Main compiles on D3DCompile");
            Assertions.Check(CompileShader(device, hlsl, "PS_ClampForSdrFx", "ps_5_0", true, out psClamp), "PS_ClampForSdrFx compiles");
            Assertions.Check(CompileShader(device, hlsl, "PS_RestoreAndDecode", "ps_5_0", true, out psRestore), "PS_RestoreAndDecode compiles");
            Assertions.Check(CompileShader(device, hlsl, "PS_DecodeOnly", "ps_5_0", true, out psDecode), "PS_DecodeOnly compiles");

            var cbDesc = new D3D11Interop.D3D11BufferDesc
            {
                ByteWidth = 16,
                Usage = D3D11Interop.D3D11UsageDefault,
                BindFlags = D3D11Interop.D3D11BindConstantBuffer,
            };
            Assertions.Check(D3D11Interop.DeviceCreateBuffer(device, in cbDesc, null, out cb) >= 0, "Created 16-byte HDR CB");

            var blendDesc = new D3D11Interop.D3D11BlendDesc
            {
                Rt0 = new D3D11Interop.D3D11RenderTargetBlendDesc
                {
                    BlendEnable = 0, SrcBlend = 2, DestBlend = 1, BlendOp = 1,
                    SrcBlendAlpha = 2, DestBlendAlpha = 1, BlendOpAlpha = 1, RenderTargetWriteMask = 0x0F,
                },
            };
            var dsDesc = new D3D11Interop.D3D11DepthStencilDesc { DepthEnable = 0, DepthWriteMask = 0, DepthFunc = 8 };
            var rsDesc = new D3D11Interop.D3D11RasterizerDesc { FillMode = D3D11Interop.D3D11FillSolid, CullMode = D3D11Interop.D3D11CullNone, DepthClipEnable = 1 };
            Assertions.Check(D3D11Interop.DeviceCreateBlendState(device, blendDesc, out blendOpaque) >= 0 &&
                             D3D11Interop.DeviceCreateDepthStencilState(device, dsDesc, out dsDisabled) >= 0 &&
                             D3D11Interop.DeviceCreateRasterizerState(device, rsDesc, out rsNone) >= 0,
                "Created fullscreen pipeline states");

            // [0]=SDR white (1,1,1), [1]=HDR >1.0 (0.6, 1.2, 2.5), [2]=Negative gamut (-0.15, 0.8, 0.2), [3]=Black (0,0,0)
            var origPixels = new ushort[W * H * 4];
            WriteHalfPx(origPixels, 0, 1.0f, 1.0f, 1.0f, 0.75f);
            WriteHalfPx(origPixels, 1, 0.6f, 1.2f, 2.5f, 1.0f);
            WriteHalfPx(origPixels, 2, -0.15f, 0.8f, 0.2f, 1.0f);
            WriteHalfPx(origPixels, 3, 0.0f, 0.0f, 0.0f, 1.0f);
            origTex = CreateHalfTex(device, W, H, origPixels, D3D11Interop.D3D11BindShaderResource);
            clampedTex = CreateScRgbBackbuffer(device, W, H);
            outTex = CreateScRgbBackbuffer(device, W, H);
            staging = CreateHdrStagingTexture(device, W, H);

            var srvDesc = new D3D11Interop.D3D11ShaderResourceViewDesc
            {
                Format = D3D11Interop.DxgiFormatR16G16B16A16Float,
                ViewDimension = D3D11Interop.D3D11SrvDimensionTexture2D,
                MipLevels = 1,
            };
            var rtvDesc = new D3D11Interop.D3D11RenderTargetViewDesc
            {
                Format = D3D11Interop.DxgiFormatR16G16B16A16Float,
                ViewDimension = D3D11Interop.D3D11RtvDimensionTexture2D,
            };
            Assertions.Check(
                D3D11Interop.DeviceCreateShaderResourceView(device, origTex, &srvDesc, out origSrv) >= 0 &&
                D3D11Interop.DeviceCreateRenderTargetView(device, clampedTex, &rtvDesc, out clampedRtv) >= 0 &&
                D3D11Interop.DeviceCreateShaderResourceView(device, clampedTex, &srvDesc, out clampedSrv) >= 0 &&
                D3D11Interop.DeviceCreateRenderTargetView(device, outTex, &rtvDesc, out outRtv) >= 0,
                "Created HDR bracket SRVs and RTVs");

            void RunPass(nint ps, nint srv0, nint srv1, nint rtv, float uiScale, float peakScRgb)
            {
                var cbData = new Vector4(uiScale, peakScRgb, 0f, 0f);
                D3D11Interop.ContextUpdateSubresource(context, cb, 0, 0, (nint)(&cbData), 0, 0);
                var nullSrvs = stackalloc nint[2];
                nullSrvs[0] = 0; nullSrvs[1] = 0;
                D3D11Interop.ContextOMSetRenderTargets(context, 1, &rtv, 0);
                D3D11Interop.ContextIASetInputLayout(context, 0);
                D3D11Interop.ContextIASetPrimitiveTopology(context, D3D11Interop.D3D11PrimitiveTopologyTriangleList);
                D3D11Interop.ContextVSSetShader(context, vs, null, 0);
                D3D11Interop.ContextPSSetShader(context, ps, null, 0);
                var vp = new D3D11Interop.D3D11Viewport { Width = W, Height = H, MaxDepth = 1f };
                D3D11Interop.ContextRSSetViewports(context, 1, &vp);
                D3D11Interop.ContextRSSetState(context, rsNone);
                var bf = stackalloc float[4];
                D3D11Interop.ContextOMSetBlendState(context, blendOpaque, bf, 0xFFFFFFFFu);
                D3D11Interop.ContextOMSetDepthStencilState(context, dsDisabled, 0);
                var cbLocal = cb;
                D3D11Interop.ContextPSSetConstantBuffers(context, 0, 1, &cbLocal);
                var srvs = stackalloc nint[2];
                srvs[0] = srv0; srvs[1] = srv1;
                D3D11Interop.ContextPSSetShaderResources(context, 0, 2, srvs);
                D3D11Interop.ContextDraw(context, 3, 0);
                nint nullRtv = 0;
                D3D11Interop.ContextOMSetRenderTargets(context, 1, &nullRtv, 0);
                D3D11Interop.ContextPSSetShaderResources(context, 0, 2, nullSrvs);
            }

            // Step 1: PS_ClampForSdrFx constrains all inputs to [0..1] while preserving alpha & HDR hue ratios
            RunPass(psClamp, origSrv, 0, clampedRtv, 2.0f, 100f);
            var clamped = ReadBackHalfs(context, clampedTex, staging, W, H);
            var cHdr = ReadHalfPx(clamped, W, 1, 0);
            var cNeg = ReadHalfPx(clamped, W, 2, 0);
            Assertions.Check(
                MathF.Abs(cHdr.X - 0.6f / 2.5f) < 0.005f &&
                MathF.Abs(cHdr.Y - 1.2f / 2.5f) < 0.005f &&
                MathF.Abs(cHdr.Z - 1.0f) < 0.005f &&
                cNeg.X == 0f && MathF.Abs((float)clamped[3] - 0.75f) < 0.005f,
                $"PS_ClampForSdrFx constrains [0..1] and preserves HDR hue/alpha ({cHdr.X:F3},{cHdr.Y:F3},{cHdr.Z:F3}, neg.X={cNeg.X})");

            // Step 2: Identity SDR shader through PS_RestoreAndDecode reproduces full HDR scRGB (plus peak clamp check)
            RunPass(psRestore, clampedSrv, origSrv, outRtv, 2.0f, 20.0f);
            var idOut = ReadBackHalfs(context, outTex, staging, W, H);
            var oWhite = ReadHalfPx(idOut, W, 0, 0);
            var oHdr = ReadHalfPx(idOut, W, 1, 0);
            var oNeg = ReadHalfPx(idOut, W, 2, 0);
            var oBlack = ReadHalfPx(idOut, W, 3, 0);
            var expectedHdrB = MathF.Pow(2.5f, 2.2f) * 2.0f;
            var expectedHdrG = MathF.Pow(1.2f, 2.2f) * 2.0f;
            var expectedNegR = -MathF.Pow(0.15f, 2.2f) * 2.0f;
            Assertions.Check(
                MathF.Abs(oWhite.X - 2.0f) < 0.02f &&
                MathF.Abs(oHdr.Z - expectedHdrB) < 0.08f &&
                MathF.Abs(oHdr.Y - expectedHdrG) < 0.05f &&
                MathF.Abs(oNeg.X - expectedNegR) < 0.01f &&
                oBlack == Vector3.Zero,
                $"PS_RestoreAndDecode recovers exact HDR peaks ({oHdr.Y:F2},{oHdr.Z:F2} vs {expectedHdrG:F2},{expectedHdrB:F2}), gamut, and 0 black");

            // Step 3: Simulated SDR contrast/tint FX on clamped values stays positive, bounded, and preserves headroom without blowout
            var sdrModPixels = new ushort[W * H * 4];
            for (var px = 0; px < W; px++)
            {
                var p = ReadHalfPx(clamped, W, px, 0);
                // S-curve / tint inside [0..1]
                WriteHalfPx(sdrModPixels, px, p.X * 0.9f, p.Y * 0.95f, p.Z * 0.85f, 1.0f);
            }
            sdrModTex = CreateHalfTex(device, W, H, sdrModPixels, D3D11Interop.D3D11BindShaderResource);
            Assertions.Check(D3D11Interop.DeviceCreateShaderResourceView(device, sdrModTex, &srvDesc, out sdrModSrv) >= 0, "Created sdrModSrv");

            RunPass(psRestore, sdrModSrv, origSrv, outRtv, 2.0f, 5.89f);
            var gradedOut = ReadBackHalfs(context, outTex, staging, W, H);
            var gWhite = ReadHalfPx(gradedOut, W, 0, 0);
            var gHdr = ReadHalfPx(gradedOut, W, 1, 0);
            Assertions.Check(
                gWhite.Z > 1.0f && gWhite.Z < 2.0f &&
                gHdr.Z > gWhite.Z && gHdr.Z <= 5.895f &&
                float.IsFinite(gHdr.X) && float.IsFinite(gHdr.Y) && float.IsFinite(gHdr.Z),
                $"Graded HDR stays peak-clamped and monotonic ({gWhite.Z:F2} -> {gHdr.Z:F2})");
        }
        finally
        {
            D3D11Interop.SafeRelease(ref staging);
            D3D11Interop.SafeRelease(ref outRtv);
            D3D11Interop.SafeRelease(ref outTex);
            D3D11Interop.SafeRelease(ref sdrModSrv);
            D3D11Interop.SafeRelease(ref sdrModTex);
            D3D11Interop.SafeRelease(ref clampedSrv);
            D3D11Interop.SafeRelease(ref clampedRtv);
            D3D11Interop.SafeRelease(ref clampedTex);
            D3D11Interop.SafeRelease(ref origSrv);
            D3D11Interop.SafeRelease(ref origTex);
            D3D11Interop.SafeRelease(ref rsNone);
            D3D11Interop.SafeRelease(ref dsDisabled);
            D3D11Interop.SafeRelease(ref blendOpaque);
            D3D11Interop.SafeRelease(ref cb);
            D3D11Interop.SafeRelease(ref psDecode);
            D3D11Interop.SafeRelease(ref psRestore);
            D3D11Interop.SafeRelease(ref psClamp);
            D3D11Interop.SafeRelease(ref vs);
            D3D11Interop.SafeRelease(ref context);
            D3D11Interop.SafeRelease(ref device);
        }
    }

    private static bool CompileShader(nint device, string source, string entry, string target, bool isPixel, out nint shader)
    {
        shader = 0;
        var bytes = Encoding.UTF8.GetBytes(source);
        nint blob = 0, errBlob = 0;
        try
        {
            int hr;
            fixed (byte* p = bytes)
                hr = D3D11Interop.D3DCompile((nint)p, (nuint)bytes.Length, "hdr_shader.hpp", 0, 0, entry, target, 0, 0, out blob, out errBlob);
            if (hr < 0 || blob == 0)
                return false;
            var ptr = D3D11Interop.BlobGetBufferPointer(blob);
            var len = D3D11Interop.BlobGetBufferSize(blob);
            hr = isPixel
                ? D3D11Interop.DeviceCreatePixelShader(device, ptr, len, 0, out shader)
                : D3D11Interop.DeviceCreateVertexShader(device, ptr, len, 0, out shader);
            return hr >= 0 && shader != 0;
        }
        finally
        {
            D3D11Interop.SafeRelease(ref errBlob);
            D3D11Interop.SafeRelease(ref blob);
        }
    }

    private static void WriteHalfPx(ushort[] buf, int idx, float r, float g, float b, float a)
    {
        var o = idx * 4;
        buf[o + 0] = BitConverter.HalfToUInt16Bits((Half)r);
        buf[o + 1] = BitConverter.HalfToUInt16Bits((Half)g);
        buf[o + 2] = BitConverter.HalfToUInt16Bits((Half)b);
        buf[o + 3] = BitConverter.HalfToUInt16Bits((Half)a);
    }

    private static string ExtractRawHlsl(string headerText)
    {
        const string startTok = "R\"(";
        const string endTok = ")\"";
        var s = headerText.IndexOf(startTok, StringComparison.Ordinal);
        if (s < 0) return string.Empty;
        s += startTok.Length;
        var e = headerText.IndexOf(endTok, s, StringComparison.Ordinal);
        return e > s ? headerText.Substring(s, e - s) : string.Empty;
    }

    private static string? FindRepoFile(string relative)
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
            for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
            {
                var cand = Path.Combine(dir.FullName, relative);
                if (File.Exists(cand))
                    return cand;
            }
        return null;
    }
}
