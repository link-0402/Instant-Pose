using System.Numerics;
using InstantPose.Game;
using InstantPose.Graphics;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// Real D3D11 WARP GPU verification of <see cref="ParticlePass"/> inside <see cref="PostFxPipeline"/>:
/// zero-vertex-buffer DrawInstanced quad rendering, soft depth occlusion against 1m foreground vs 20m background,
/// and the full 9-pass Tier 1 chain (`AmbientOcclusion -> DepthLighting -> Backdrop -> HeightFog -> Particles -> GodRays -> BloomFlare -> BokehDof -> ColorGrade`).
/// </summary>
internal static unsafe class ParticleGpuScenarios
{
    public static void Run()
    {
        Scenarios.Run(VerifyInstancedParticlesDepthOcclusionAndEightPassChainWarp);
    }

    static void VerifyInstancedParticlesDepthOcclusionAndEightPassChainWarp()
    {
        var hr = D3D11Interop.D3D11CreateDevice(
            0, D3D11Interop.D3DDriverTypeWarp, 0, 0, null, 0, D3D11Interop.D3D11SdkVersion,
            out var device, out _, out var context);
        Assertions.Check(hr >= 0 && device != 0 && context != 0, $"Particles WARP device created (hr=0x{hr:X8})");
        if (hr < 0 || device == 0 || context == 0)
            return;

        using var pipeline = new PostFxPipeline(device);
        pipeline.Register(new AmbientOcclusionPass());
        pipeline.Register(new DepthLightingPass());
        pipeline.Register(new DepthBackdropPass());
        pipeline.Register(new HeightFogPass());
        pipeline.Register(new ParticlePass());
        pipeline.Register(new GodRayPass());
        pipeline.Register(new BloomFlarePass());
        pipeline.Register(new BokehDofPass());
        pipeline.Register(new ColorGradePass());

        try
        {
            const int W = 192;
            const int H = 128;
            var darkBg = MakeSolidColor(W, H, 0, 0, 0);
            // Left half = 1.0m foreground occluder (raw=0.1), right half = 20.0m background (raw=0.005)
            var depth = MakeSplitDepth(W, H);

            var colorTex = CreateColorTexture(device, W, H, darkBg);
            var depthTex = CreateDepthTexture(device, W, H, depth);
            var staging = CreateStagingTexture(device, W, H);
            try
            {
                var proj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3f, (float)W / H, 0.1f, 1000f);
                var view = Matrix4x4.Identity;

                // 1. Anchor particles at z=-5.5m with VolumeRadius=2.0m (all particles between 3.3m..7.7m):
                // cleanly behind left 1m wall (occluded) and cleanly in front of right 20m sky (visible)
                var ptParams = ParticleMath.Build(
                    ParticleSettings.Default with
                    {
                        Enabled = true,
                        Style = ParticleStyle.BokehOrbs,
                        Anchor = ParticleAnchor.SelectedActor,
                        Count = 512,
                        Size = 0.25f,
                        Opacity = 1.0f,
                        Brightness = 3.0f,
                        VolumeRadius = 2.0f,
                        VolumeHeight = 3.0f,
                        DepthSoftness = 0.2f,
                        FreezeTime = true,
                        TimePhase = 1.0f,
                        Color = new Vector3(1.0f, 0.8f, 0.4f),
                        SecondaryColor = new Vector3(1.0f, 0.9f, 0.6f),
                        DebugView = ParticleDebugView.ParticlesOnly,
                    },
                    W, H, 0.1f, 1000f, Vector2.One, hasDepth: true, reversedZ: true,
                    camera: (view, proj), actorAnchorWorld: new Vector3(0f, 0f, -5.5f), elapsedSeconds: 0f);

                var baseFrame = new PostFxFrameData
                {
                    Width = W, Height = H, NearPlane = 0.1f, FarPlane = 1000f,
                    DepthScale = Vector2.One, HasDepth = true, ReversedZ = true,
                    ParticlesActive = true, Particles = ptParams,
                };

                Assertions.Check(pipeline.Render(context, colorTex, depthTex, baseFrame) && pipeline.LastActivePassCount == 1 && pipeline.Problem == null,
                    "Particles WARP DrawInstanced renders cleanly");
                var outPt = ReadBack(context, colorTex, staging, W, H);
                var maxLeft = MaxRed(outPt, W, 8, W / 2 - 8, 8, H - 8);
                var maxRight = MaxRed(outPt, W, W / 2 + 8, W - 8, 8, H - 8);
                Assertions.Check(maxRight > 120 && maxLeft <= 5,
                    $"Particles WARP renders bright orbs behind 20m air (rightMax={maxRight}) while occluding behind 1m wall (leftMax={maxLeft})");

                // 2. Full 9-pass Tier 1 chain: AO + DepthLighting + Backdrop + HeightFog + Particles + GodRays + BloomFlare + BokehDof + ColorGrade
                D3D11Interop.SafeRelease(ref colorTex);
                colorTex = CreateColorTexture(device, W, H, MakeSolidColor(W, H, 120, 140, 160));
                var dl = DepthLightingMath.Build(DepthLightingSettings.Default with { Enabled = true, RimEnabled = true }, W, H, 0.1f, 1000f, Vector2.One, true, true, false, (view, proj));
                var bd = BackdropMath.Build(BackdropSettings.Default with { Enabled = true, CutoffMeters = 6f }, W, H, 0.1f, 1000f, Vector2.One, true, true, view);
                var fog = HeightFogMath.Build(HeightFogSettings.Default with { Enabled = true, NoiseAmount = 0f }, 0.1f, 1000f, Vector2.One, true, true, false, (view, proj), 0f);
                var gr = GodRayMath.Build(GodRaySettings.Default with { Enabled = true, UseJitter = false }, W, H, 0.1f, Vector2.One, true, true, (view, proj), null);
                var bf = BloomFlareMath.Build(BloomFlareSettings.Default with { Enabled = true }, W, H, 0.1f, 1000f, Vector2.One, true, true, (view, proj));
                var dof = DofMath.Build(DofSettings.Default with { Enabled = true, FocusMode = DofFocusMode.Manual, ManualDistance = 2f }, W, H, 0.1f, 1000f, Vector2.One, true, true, false, (view, proj), 2f);
                var grade = ColorGradeMath.Build(ColorGradeSettings.Default with { Enabled = true, ExposureEv = 0.1f, VignetteAmount = 0.25f }, W, H, 0f);

                var ao = DepthLightingMath.BuildAo(DepthLightingSettings.Default with { Enabled = true }, W, H, 0.1f, 1000f, Vector2.One, true, true, false, (view, proj));
                var allNine = baseFrame with
                {
                    AmbientOcclusionActive = true, AmbientOcclusion = ao,
                    DepthLightingActive = true, DepthLighting = dl,
                    BackdropActive = true, Backdrop = bd,
                    HeightFogActive = true, HeightFog = fog,
                    Particles = ptParams with { DebugView = (uint)ParticleDebugView.Final },
                    GodRaysActive = true, GodRays = gr,
                    BloomFlareActive = true, BloomFlare = bf,
                    DofActive = true, Dof = dof,
                    ColorGradeActive = true, ColorGrade = grade,
                };

                Assertions.Check(pipeline.Render(context, colorTex, depthTex, allNine) && pipeline.LastActivePassCount == 9 && pipeline.Problem == null,
                    $"Full 9-pass Tier 1 PostFx chain executes cleanly (passes={pipeline.LastActivePassCount}, err={pipeline.Problem})");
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

    private static byte MaxRed(byte[] rgba, int w, int x0, int x1, int y0, int y1)
    {
        byte best = 0;
        for (var y = y0; y < y1; y++)
            for (var x = x0; x < x1; x++)
            {
                var r = rgba[(y * w + x) * 4];
                if (r > best) best = r;
            }
        return best;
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

    private static float[] MakeSplitDepth(int w, int h)
    {
        var d = new float[w * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                d[y * w + x] = x < w / 2 ? 0.1f : 0.005f;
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
