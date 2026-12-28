using System.Numerics;
using InstantPose.Game;
using InstantPose.Graphics;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

internal static unsafe class SsgiGpuScenarios
{
    public static void Run()
    {
        Scenarios.Run(VerifySsgiColorBleedAndFull10PassChainWarp);
    }

    static void VerifySsgiColorBleedAndFull10PassChainWarp()
    {
        var hr = D3D11Interop.D3D11CreateDevice(
            0, D3D11Interop.D3DDriverTypeWarp, 0, 0, null, 0, D3D11Interop.D3D11SdkVersion,
            out var device, out _, out var context);
        Assertions.Check(hr >= 0 && device != 0 && context != 0, $"SSGI WARP device created (hr=0x{hr:X8})");
        if (hr < 0 || device == 0 || context == 0)
            return;

        using var pipeline = new PostFxPipeline(device);
        pipeline.Register(new AmbientOcclusionPass());
        pipeline.Register(new ShaderLightsPass());
        pipeline.Register(new SsgiPass());
        pipeline.Register(new DepthLightingPass());
        pipeline.Register(new DepthBackdropPass());
        pipeline.Register(new HeightFogPass());
        pipeline.Register(new ParticlePass());
        pipeline.Register(new GodRayPass());
        pipeline.Register(new BloomFlarePass());
        pipeline.Register(new BokehDofPass());
        pipeline.Register(new ColorGradePass());
        using var gbuf = new GBufferCaptureResources(device);

        const int W = 96;
        const int H = 192;
        var view = Matrix4x4.CreateLookAt(new Vector3(0f, 1.0f, 5f), new Vector3(0f, 1.0f, 0f), Vector3.UnitY);
        var proj = new Matrix4x4 { M11 = 2.0f, M22 = 2.0f * W / H, M33 = 0f, M34 = -1f, M43 = 0.1f };

        // 1. SSGI Red Wall Bounce: Left half = closer bright red wall facing +X; Right half = white wall facing +Z
        var giRt0 = new byte[W * H * 4];
        var giRt1 = new byte[W * H * 4];
        var giRt2 = new byte[W * H * 4];
        var giColor = new byte[W * H * 4];
        var giDepth = new float[W * H];
        for (var y = 0; y < H; y++)
        {
            for (var x = 0; x < W; x++)
            {
                var i = (y * W + x) * 4;
                var isLeft = x < W / 2;
                giDepth[y * W + x] = isLeft ? (0.1f / 3.2f) : (0.1f / 4.0f);
                // RT0 BGRA: left = +X (255, 128, 128), right = +Z (128, 128, 255 in BGRA: B=255, G=128, R=128)
                giRt0[i + 0] = isLeft ? (byte)128 : (byte)255;
                giRt0[i + 1] = 128;
                giRt0[i + 2] = isLeft ? (byte)255 : (byte)128;
                giRt0[i + 3] = 255;
                giRt1[i + 0] = 0; giRt1[i + 1] = 220; giRt1[i + 2] = 255; giRt1[i + 3] = 255;
                giRt2[i + 0] = isLeft ? (byte)20 : (byte)245;
                giRt2[i + 1] = isLeft ? (byte)20 : (byte)245;
                giRt2[i + 2] = isLeft ? (byte)255 : (byte)245;
                giRt2[i + 3] = 255;
                giColor[i + 0] = isLeft ? (byte)255 : (byte)40;
                giColor[i + 1] = isLeft ? (byte)20 : (byte)40;
                giColor[i + 2] = isLeft ? (byte)20 : (byte)40;
                giColor[i + 3] = 255;
            }
        }

        var rt0 = CreateBgra8FromBytes(device, W, H, giRt0);
        var rt1 = CreateBgra8FromBytes(device, W, H, giRt1);
        var rt2 = CreateBgra8FromBytes(device, W, H, giRt2);
        var colorTex = CreateRgba8FromBytes(device, W, H, giColor);
        var depthTex = CreateDepthTexture(device, W, H, giDepth);
        var staging = CreateStagingRgba8(device, W, H);

        try
        {
            gbuf.CopyFrom(context, rt0, rt1, rt2);
            var captures = new PostFxCaptureInputs
            {
                GBufferNormalSrv = gbuf.NormalSrv,
                GBufferMaterialSrv = gbuf.MaterialSrv,
                GBufferAlbedoSrv = gbuf.AlbedoSrv,
                GBufferWidth = gbuf.Width,
                GBufferHeight = gbuf.Height,
                GBufferScale = Vector2.One,
            };

            var ssgiSettings = SsgiSettings.Default with
            {
                Enabled = true, Intensity = 1.8f, RadiusMeters = 2.5f, Saturation = 1.5f, Directions = 8, Steps = 5,
                DebugView = SsgiDebugView.BounceOnly,
            };
            var builtGi = SsgiMath.Build(ssgiSettings, new EffectView(W, H, 0.1f, 1000f, Vector2.One, true, true, false, (view, proj)), Vector2.One, true);
            var frameGi = new PostFxFrameData
            {
                Width = W, Height = H, NearPlane = 0.1f, FarPlane = 1000f, DepthScale = Vector2.One,
                HasDepth = true, ReversedZ = true, CaptureGBuffer = true,
                SsgiActive = true, Ssgi = builtGi,
            };
            Assertions.Check(pipeline.Render(context, colorTex, depthTex, frameGi, captures) && pipeline.Problem == null,
                "SSGI WARP renders cleanly");
            var pxGi = Pixel(ReadBack(context, colorTex, staging, W, H), W, W / 2 + 6, H / 2);
            Assertions.Check(pxGi.R > pxGi.G + 20 && pxGi.R > pxGi.B + 20,
                $"SSGI bounces bright red wall onto nearby white surface (R={pxGi.R}, G={pxGi.G}, B={pxGi.B})");

            // 1b. With an orthographic camera the red bounce varies only across the wall. The tall target
            // keeps rays from the middle rows clear of the top and bottom, so variation down a column is noise.
            var ortho = Matrix4x4.CreateOrthographic(1f, (float)H / W, 0.1f, 1000f);
            var wallView = new EffectView(W, H, 0.1f, 1000f, Vector2.One, true, true, true, (view, ortho));
            foreach (var name in new[] { "Warm Studio GI", "Vivid Color Bleed" })
            {
                var preset = SsgiPresets.Apply(SsgiSettings.Default, name)! with { Enabled = true, DebugView = SsgiDebugView.RawBounce };
                var wallFrame = frameGi with { IsOrtho = true, Ssgi = SsgiMath.Build(preset, wallView, Vector2.One, true) };
                D3D11Interop.SafeRelease(ref colorTex);
                colorTex = CreateRgba8FromBytes(device, W, H, giColor);
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, wallFrame, captures), $"{name} renders");
                var bounce = ReadBack(context, colorTex, staging, W, H);
                var mean = 0.0;
                var variance = 0.0;
                for (var x = W / 2 + 2; x < W / 2 + 2 + W / 4; x++)
                {
                    var column = Enumerable.Range(H / 4, H / 2).Select(y => (double)Pixel(bounce, W, x, y).R).ToArray();
                    var red = column.Average();
                    mean += red;
                    variance += column.Average(r => (r - red) * (r - red));
                }
                mean /= W / 4;
                var rms = Math.Sqrt(variance / (W / 4));
                Assertions.Check(mean > 100 && rms < 0.01 * mean,
                    $"{name} keeps the red bounce even down the wall (mean {mean:F1}, column RMS {rms:F2} under 1%)");
            }

            // 2. No G-Buffer this frame: SSGI draws nothing and the pipeline reports it is waiting for one.
            D3D11Interop.SafeRelease(ref colorTex); colorTex = CreateRgba8FromBytes(device, W, H, giColor);
            pipeline.Render(context, colorTex, depthTex, frameGi, default);
            var giWaiting = pipeline.LastWaitingForGBuffer && !pipeline.LastRenderHadGBuffer;
            var giNone = Pixel(ReadBack(context, colorTex, staging, W, H), W, W / 2 + 6, H / 2);
            Assertions.Check(giWaiting && Math.Abs(giNone.R - 40) <= 1 && Math.Abs(giNone.G - 40) <= 1,
                $"Without a captured G-Buffer SSGI reports waiting for it ({giWaiting}) and leaves the frame ({giNone})");

            // 3. Sky (raw depth 0, RT0 (0,0,0) with a 255) in the top rows stays exactly as it was in the final image.
            var skyDepth = (float[])giDepth.Clone();
            var skyRt0 = (byte[])giRt0.Clone();
            for (var y = 0; y < 16; y++)
            {
                for (var x = 0; x < W; x++)
                {
                    skyDepth[y * W + x] = 0f;
                    var i = (y * W + x) * 4;
                    skyRt0[i] = skyRt0[i + 1] = skyRt0[i + 2] = 0;
                    skyRt0[i + 3] = 255;
                }
            }
            var skyDepthTex = CreateDepthTexture(device, W, H, skyDepth);
            var skyRt0Tex = CreateBgra8FromBytes(device, W, H, skyRt0);
            try
            {
                gbuf.CopyFrom(context, skyRt0Tex, rt1, rt2);
                D3D11Interop.SafeRelease(ref colorTex); colorTex = CreateRgba8FromBytes(device, W, H, giColor);
                var finalGi = frameGi with
                {
                    Ssgi = SsgiMath.Build(ssgiSettings with { DebugView = SsgiDebugView.Final }, new EffectView(W, H, 0.1f, 1000f, Vector2.One, true, true, false, (view, proj)), Vector2.One, true),
                };
                pipeline.Render(context, colorTex, skyDepthTex, finalGi, captures);
                var skyOut = ReadBack(context, colorTex, staging, W, H);
                var skyMax = 0;
                for (var y = 0; y < 16; y++)
                    for (var x = 0; x < W; x++)
                        for (var c = 0; c < 3; c++)
                            skyMax = Math.Max(skyMax, Math.Abs(skyOut[(y * W + x) * 4 + c] - giColor[(y * W + x) * 4 + c]));
                Assertions.Check(skyMax <= 1, $"SSGI leaves the sky untouched (largest change {skyMax})");
                gbuf.CopyFrom(context, rt0, rt1, rt2);
            }
            finally
            {
                D3D11Interop.SafeRelease(ref skyRt0Tex);
                D3D11Interop.SafeRelease(ref skyDepthTex);
            }

            // 4. Full 11-pass chain (AO + Phase 9b ShaderLights+SSGI + all 8 Tier 1 passes)
            D3D11Interop.SafeRelease(ref colorTex); colorTex = CreateRgba8FromBytes(device, W, H, giColor);
            var chainFrame = new PostFxFrameData
            {
                Width = W, Height = H, NearPlane = 0.1f, FarPlane = 1000f, DepthScale = Vector2.One,
                HasDepth = true, ReversedZ = true, CaptureGBuffer = true,
                View = view, Projection = proj, InvViewProj = Matrix4x4.Identity, CameraPos = new(0, 1, 5),
                ShaderLightsActive = true,
                ShaderLights = ShaderLightsMath.Build(ShaderLightsSettings.Default with
                {
                    Enabled = true,
                    Lights = [new ShaderLightItem { Id = "k", Name = "Key", Position = new(0, 2, 3), Intensity = 3f }],
                }, new EffectView(W, H, 0.1f, 1000f, Vector2.One, true, true, false, (view, proj)), Vector2.One, true),
                SsgiActive = true, Ssgi = SsgiMath.Build(SsgiSettings.Default with { Enabled = true }, new EffectView(W, H, 0.1f, 1000f, Vector2.One, true, true, false, (view, proj)), Vector2.One, true),
                AmbientOcclusionActive = true, AmbientOcclusion = DepthLightingMath.BuildAo(DepthLightingSettings.Default with { Enabled = true }, new EffectView(W, H, 0.1f, 1000f, Vector2.One, true, true, false, (view, proj))),
                DepthLightingActive = true, DepthLighting = DepthLightingMath.Build(DepthLightingSettings.Default with { Enabled = true }, new EffectView(W, H, 0.1f, 1000f, Vector2.One, true, true, false, (view, proj))),
                BackdropActive = true, Backdrop = BackdropMath.Build(BackdropSettings.Default with { Enabled = true }, new EffectView(W, H, 0.1f, 1000f, Vector2.One, true, true, false, (view, Matrix4x4.Identity))),
                HeightFogActive = true, HeightFog = HeightFogMath.Build(HeightFogSettings.Default with { Enabled = true }, new EffectView(W, H, 0.1f, 1000f, Vector2.One, true, true, false, (view, proj)), 0f),
                ParticlesActive = true, Particles = ParticleMath.Build(ParticleSettings.Default with { Enabled = true, Count = 32 }, new EffectView(W, H, 0.1f, 1000f, Vector2.One, true, true, false, (view, proj)), null, 0f),
                GodRaysActive = true, GodRays = GodRayMath.Build(GodRaySettings.Default with { Enabled = true, UseJitter = false }, W, H, 0.1f, Vector2.One, true, true, null, null),
                BloomFlareActive = true, BloomFlare = BloomFlareMath.Build(BloomFlareSettings.Default with { Enabled = true }, W, H, 0.1f, 1000f, Vector2.One, true, true, (view, proj)),
                DofActive = true, Dof = DofMath.Build(DofSettings.Default with { Enabled = true }, new EffectView(W, H, 0.1f, 1000f, Vector2.One, true, true, false, (view, proj)), 4f),
                ColorGradeActive = true, ColorGrade = ColorGradeMath.Build(ColorGradeSettings.Default with { Enabled = true }, W, H, 0f),
            };
            Assertions.Check(pipeline.Render(context, colorTex, depthTex, chainFrame, captures) && pipeline.LastActivePassCount == 11 && pipeline.Problem == null,
                $"Full 11-pass PostFx chain renders cleanly (passes={pipeline.LastActivePassCount}, err={pipeline.Problem})");
        }
        finally
        {
            D3D11Interop.SafeRelease(ref staging);
            D3D11Interop.SafeRelease(ref colorTex);
            D3D11Interop.SafeRelease(ref depthTex);
            D3D11Interop.SafeRelease(ref rt2);
            D3D11Interop.SafeRelease(ref rt1);
            D3D11Interop.SafeRelease(ref rt0);
            gbuf.Dispose();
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

    private static nint CreateBgra8FromBytes(nint device, int w, int h, byte[] bgra)
    {
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1, Format = D3D11Interop.DxgiFormatB8G8R8A8Unorm,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 }, Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindShaderResource,
        };
        fixed (byte* p = bgra)
        {
            var init = new D3D11Interop.D3D11SubresourceData { SysMem = (nint)p, SysMemPitch = (uint)(w * 4) };
            var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, &init, out var tex);
            if (hr < 0) throw new InvalidOperationException($"CreateBgra8FromBytes failed: 0x{hr:X8}");
            return tex;
        }
    }

    private static nint CreateRgba8FromBytes(nint device, int w, int h, byte[] rgba)
    {
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1, Format = D3D11Interop.DxgiFormatR8G8B8A8Unorm,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 }, Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindRenderTarget | D3D11Interop.D3D11BindShaderResource,
        };
        fixed (byte* p = rgba)
        {
            var init = new D3D11Interop.D3D11SubresourceData { SysMem = (nint)p, SysMemPitch = (uint)(w * 4) };
            var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, &init, out var tex);
            if (hr < 0) throw new InvalidOperationException($"CreateRgba8FromBytes failed: 0x{hr:X8}");
            return tex;
        }
    }

    private static nint CreateDepthTexture(nint device, int w, int h, float[] rawDepth)
    {
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1, Format = D3D11Interop.DxgiFormatR32Typeless,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 }, Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindShaderResource,
        };
        fixed (float* p = rawDepth)
        {
            var init = new D3D11Interop.D3D11SubresourceData { SysMem = (nint)p, SysMemPitch = (uint)(w * 4) };
            var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, &init, out var tex);
            if (hr < 0) throw new InvalidOperationException($"CreateDepthTexture failed: 0x{hr:X8}");
            return tex;
        }
    }

    private static nint CreateStagingRgba8(nint device, int w, int h)
    {
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1, Format = D3D11Interop.DxgiFormatR8G8B8A8Unorm,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Interop.D3D11UsageStaging, CpuAccessFlags = D3D11Interop.D3D11CpuAccessRead,
        };
        var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, null, out var tex);
        if (hr < 0) throw new InvalidOperationException($"CreateStagingRgba8 failed: 0x{hr:X8}");
        return tex;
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
