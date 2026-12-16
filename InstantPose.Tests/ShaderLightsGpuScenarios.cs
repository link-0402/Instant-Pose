using System.Numerics;
using InstantPose.Game;
using InstantPose.Graphics;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

internal static unsafe class ShaderLightsGpuScenarios
{
    public static void Run()
    {
        Scenarios.Run(VerifyShaderLightsShadowAndDepthNormalUpgradeWarp);
    }

    static void VerifyShaderLightsShadowAndDepthNormalUpgradeWarp()
    {
        var hr = D3D11Interop.D3D11CreateDevice(
            0, D3D11Interop.D3DDriverTypeWarp, 0, 0, null, 0, D3D11Interop.D3D11SdkVersion,
            out var device, out _, out var context);
        Assertions.Check(hr >= 0 && device != 0 && context != 0, $"ShaderLights WARP device created (hr=0x{hr:X8})");
        if (hr < 0 || device == 0 || context == 0)
            return;

        using var pipeline = new PostFxPipeline(device);
        pipeline.Register(new ShaderLightsPass());
        pipeline.Register(new DepthLightingPass());
        using var gbuf = new GBufferCaptureResources(device);

        const int W = 96;
        const int H = 96;
        var view = Matrix4x4.CreateLookAt(new Vector3(0f, 0f, 5f), Vector3.Zero, Vector3.UnitY);
        var proj = new Matrix4x4 { M11 = 2.0f, M22 = 2.0f, M33 = 0f, M34 = -1f, M43 = 0.1f };

        // Wall at z=0 (dist=5.0 -> raw=0.02), with narrow contact-shadow pillar at x=[56..64] (dist=4.35m -> raw=0.023)
        var rawDepth = new float[W * H];
        for (var y = 0; y < H; y++)
            for (var x = 0; x < W; x++)
                rawDepth[y * W + x] = (x >= 56 && x <= 64) ? 0.023f : 0.02f;

        // World(+) normal facing camera (+Z => enc=(128,128,255)), material roughness=0.35 (G=90), white albedo
        var rt0 = CreateBgra8(device, W, H, 255, 128, 128);
        var rt1 = CreateBgra8(device, W, H, 0, 90, 255);
        var rt2 = CreateBgra8(device, W, H, 230, 230, 230);
        var depthTex = CreateDepthTexture(device, W, H, rawDepth);
        var colorTex = CreateRgba8(device, W, H, 15, 15, 15);
        var staging = CreateStagingRgba8(device, W, H);

        try
        {
            Assertions.Check(gbuf.CopyFrom(context, rt0, rt1, rt2), "GBuffer initialized for ShaderLights WARP");
            var captures = new PostFxCaptureInputs
            {
                GBufferNormalSrv = gbuf.NormalSrv,
                GBufferMaterialSrv = gbuf.MaterialSrv,
                GBufferAlbedoSrv = gbuf.AlbedoSrv,
                GBufferWidth = gbuf.Width,
                GBufferHeight = gbuf.Height,
                GBufferScale = Vector2.One,
            };

            // 1. Point light in front of left/center wall strongly illuminates lit area vs distant right corner
            var lightLeft = new ShaderLightItem
            {
                Id = "p1", Name = "Point", Type = ShaderLightType.Point,
                Position = new Vector3(-0.6f, 0f, 1.4f), Color = new Vector3(1f, 0.9f, 0.8f),
                Intensity = 6.0f, Range = 3.2f, CastShadows = false,
            };
            var slSettings = ShaderLightsSettings.Default with { Enabled = true, DebugView = ShaderLightDebugView.LightingOnly, Lights = [lightLeft] };
            var builtSl = ShaderLightsMath.Build(slSettings, W, H, 0.1f, 1000f, Vector2.One, Vector2.One, true, true, true, false, (view, proj));
            var frame1 = new PostFxFrameData
            {
                Width = W, Height = H, NearPlane = 0.1f, FarPlane = 1000f, DepthScale = Vector2.One,
                HasDepth = true, ReversedZ = true, CaptureGBuffer = true,
                ShaderLightsActive = true, ShaderLights = builtSl,
            };
            Assertions.Check(pipeline.Render(context, colorTex, depthTex, frame1, captures) && pipeline.Problem == null,
                "ShaderLights WARP point light renders cleanly");
            var pxOut1 = ReadBack(context, colorTex, staging, W, H);
            var litPx = Pixel(pxOut1, W, 38, H / 2);
            var farPx = Pixel(pxOut1, W, W - 4, H - 4);
            Assertions.Check(litPx.R > 120 && farPx.R < 15,
                $"ShaderLights PBR point light illuminates center ({litPx.R},{litPx.G},{litPx.B}) and attenuates far corner ({farPx.R})");

            // 2. Contact shadow occluder pillar between right-side light (2.5, 0, 1.0) and pixel at x=42 (x=-0.3)
            var shadowLight = new ShaderLightItem
            {
                Id = "p2", Name = "ShadowLight", Type = ShaderLightType.Point,
                Position = new Vector3(2.2f, 0f, 1.4f), Color = Vector3.One,
                Intensity = 5.0f, Range = 8.0f, CastShadows = true,
            };
            var slShadow = ShaderLightsSettings.Default with
            {
                Enabled = true, ShadowStrength = 1.0f, ShadowDistance = 2.0f,
                DebugView = ShaderLightDebugView.ShadowsOnly, Lights = [shadowLight],
            };
            var builtSh = ShaderLightsMath.Build(slShadow, W, H, 0.1f, 1000f, Vector2.One, Vector2.One, true, true, true, false, (view, proj));
            Assertions.Check(pipeline.Render(context, colorTex, depthTex, frame1 with { ShaderLights = builtSh }, captures),
                "ShaderLights WARP ShadowsOnly renders cleanly");
            var pxSh = ReadBack(context, colorTex, staging, W, H);
            var shadowed = Pixel(pxSh, W, 44, H / 2);   // Ray toward right crosses pillar at x=56..64
            var unoccluded = Pixel(pxSh, W, 72, H / 2); // Right of pillar: clear line of sight to (2.2, 0, 1.4)
            Assertions.Check(shadowed.R < unoccluded.R - 100,
                $"ShaderLights screen-space shadow darkens behind pillar ({shadowed.R}) vs unoccluded ({unoccluded.R})");

            // 3. DepthLightingPass automatically uses captured G-Buffer normal on flat constant depth!
            var tiltedNormal = Vector3.Normalize(new Vector3(0.55f, 0.65f, 0.52f));
            var bEnc = (byte)Math.Clamp((tiltedNormal.Z * 0.5f + 0.5f) * 255f, 0, 255);
            var gEnc = (byte)Math.Clamp((tiltedNormal.Y * 0.5f + 0.5f) * 255f, 0, 255);
            var rEnc = (byte)Math.Clamp((tiltedNormal.X * 0.5f + 0.5f) * 255f, 0, 255);
            D3D11Interop.SafeRelease(ref rt0);
            rt0 = CreateBgra8(device, W, H, bEnc, gEnc, rEnc);
            gbuf.CopyFrom(context, rt0, rt1, rt2);

            var flatDepth = new float[W * H];
            Array.Fill(flatDepth, 0.02f);
            D3D11Interop.SafeRelease(ref depthTex);
            depthTex = CreateDepthTexture(device, W, H, flatDepth);

            var dlSettings = DepthLightingSettings.Default with { Enabled = true, DebugView = DepthLightDebugView.NormalsOnly };
            var builtDl = DepthLightingMath.Build(dlSettings, W, H, 0.1f, 1000f, Vector2.One, true, true, false, (view, proj));
            var frameDl = new PostFxFrameData
            {
                Width = W, Height = H, NearPlane = 0.1f, FarPlane = 1000f, DepthScale = Vector2.One,
                HasDepth = true, ReversedZ = true, CaptureGBuffer = true,
                DepthLightingActive = true, DepthLighting = builtDl,
            };
            Assertions.Check(pipeline.Render(context, colorTex, depthTex, frameDl, captures),
                "DepthLighting G-Buffer true-normal upgrade renders cleanly");
            var pxDl = Pixel(ReadBack(context, colorTex, staging, W, H), W, W / 2, H / 2);
            byte ExpSrgb(byte b) => (byte)Math.Round(MathF.Pow(b / 255f, 1f / 2.2f) * 255f);
            Assertions.Check(Math.Abs(pxDl.R - ExpSrgb(rEnc)) <= 3 && Math.Abs(pxDl.G - ExpSrgb(gEnc)) <= 3,
                $"DepthLighting uses G-Buffer World(+) normal on flat depth (got ({pxDl.R},{pxDl.G},{pxDl.B}), expected ~({ExpSrgb(rEnc)},{ExpSrgb(gEnc)},{ExpSrgb(bEnc)}))");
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

    private static nint CreateBgra8(nint device, int w, int h, byte b, byte g, byte r)
    {
        var data = new byte[w * h * 4];
        for (var i = 0; i < data.Length; i += 4) { data[i] = b; data[i + 1] = g; data[i + 2] = r; data[i + 3] = 255; }
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1, Format = D3D11Interop.DxgiFormatB8G8R8A8Unorm,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 }, Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindShaderResource,
        };
        fixed (byte* p = data)
        {
            var init = new D3D11Interop.D3D11SubresourceData { SysMem = (nint)p, SysMemPitch = (uint)(w * 4) };
            var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, &init, out var tex);
            if (hr < 0) throw new InvalidOperationException($"CreateBgra8 failed: 0x{hr:X8}");
            return tex;
        }
    }

    private static nint CreateRgba8(nint device, int w, int h, byte r, byte g, byte b)
    {
        var data = new byte[w * h * 4];
        for (var i = 0; i < data.Length; i += 4) { data[i] = r; data[i + 1] = g; data[i + 2] = b; data[i + 3] = 255; }
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1, Format = D3D11Interop.DxgiFormatR8G8B8A8Unorm,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 }, Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindRenderTarget | D3D11Interop.D3D11BindShaderResource,
        };
        fixed (byte* p = data)
        {
            var init = new D3D11Interop.D3D11SubresourceData { SysMem = (nint)p, SysMemPitch = (uint)(w * 4) };
            var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, &init, out var tex);
            if (hr < 0) throw new InvalidOperationException($"CreateRgba8 failed: 0x{hr:X8}");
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
