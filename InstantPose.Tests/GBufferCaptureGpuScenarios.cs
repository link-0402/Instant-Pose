using System.Numerics;
using InstantPose.Game;
using InstantPose.Graphics;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

internal static unsafe class GBufferCaptureGpuScenarios
{
    public static void Run()
    {
        Scenarios.Run(VerifyGBufferCopyAndDebugViewsWarp);
    }

    static void VerifyGBufferCopyAndDebugViewsWarp()
    {
        var hr = D3D11Interop.D3D11CreateDevice(
            0, D3D11Interop.D3DDriverTypeWarp, 0, 0, null, 0, D3D11Interop.D3D11SdkVersion,
            out var device, out _, out var context);
        Assertions.Check(hr >= 0 && device != 0 && context != 0, $"GBuffer WARP device created (hr=0x{hr:X8})");
        if (hr < 0 || device == 0 || context == 0)
            return;

        using var pipeline = new PostFxPipeline(device);
        using var gbufRes = new GBufferCaptureResources(device);

        const int W = 32;
        const int H = 32;
        // B8G8R8A8_UNORM bytes are (B, G, R, A)
        var rt0 = CreateBgra8Texture(device, W, H, b: 220, g: 180, r: 40);  // Normals: R=40, G=180, B=220
        var rt1 = CreateBgra8Texture(device, W, H, b: 0, g: 215, r: 255);   // Material: R=255, G=215, B=0
        var rt2 = CreateBgra8Texture(device, W, H, b: 90, g: 130, r: 210);  // Albedo: R=210, G=130, B=90
        var backbuffer = CreateBgra8Texture(device, W, H, b: 10, g: 10, r: 10, rtv: true);
        var staging = CreateStagingBgra8(device, W, H);

        try
        {
            Assertions.Check(gbufRes.CopyFrom(context, rt0, rt1, rt2) && gbufRes.HasCaptureThisFrame,
                "GBufferCaptureResources copies RT0..RT2 cleanly");

            var captures = new PostFxCaptureInputs
            {
                GBufferNormalSrv = gbufRes.NormalSrv,
                GBufferMaterialSrv = gbufRes.MaterialSrv,
                GBufferAlbedoSrv = gbufRes.AlbedoSrv,
                GBufferWidth = gbufRes.Width,
                GBufferHeight = gbufRes.Height,
                GBufferScale = Vector2.One,
            };

            var baseFrame = new PostFxFrameData
            {
                Width = W, Height = H, NearPlane = 0.1f, FarPlane = 1000f, DepthScale = Vector2.One,
                CaptureGBuffer = true,
            };

            // 1. Normals preview (BGRA memory -> R=40, G=180, B=220)
            Assertions.Check(pipeline.Render(context, backbuffer, 0, baseFrame with { GBufferDebugView = GBufferDebugView.Normals }, captures) && pipeline.LastRenderHadGBuffer,
                "GBuffer Normals debug view renders cleanly");
            var pxN = BgraPixel(ReadBack(context, backbuffer, staging, W, H), W, W / 2, H / 2);
            Assertions.Check(Math.Abs(pxN.R - 40) <= 1 && Math.Abs(pxN.G - 180) <= 1 && Math.Abs(pxN.B - 220) <= 1,
                $"GBuffer Normals outputs exact RT0 RGB ({pxN.R},{pxN.G},{pxN.B})");

            // 2. Material preview
            Assertions.Check(pipeline.Render(context, backbuffer, 0, baseFrame with { GBufferDebugView = GBufferDebugView.Material }, captures),
                "GBuffer Material debug view renders cleanly");
            var pxM = BgraPixel(ReadBack(context, backbuffer, staging, W, H), W, W / 2, H / 2);
            Assertions.Check(Math.Abs(pxM.R - 255) <= 1 && Math.Abs(pxM.G - 215) <= 1 && pxM.B <= 1,
                $"GBuffer Material outputs exact RT1 RGB ({pxM.R},{pxM.G},{pxM.B})");

            // 3. Albedo preview
            Assertions.Check(pipeline.Render(context, backbuffer, 0, baseFrame with { GBufferDebugView = GBufferDebugView.Albedo }, captures),
                "GBuffer Albedo debug view renders cleanly");
            var pxA = BgraPixel(ReadBack(context, backbuffer, staging, W, H), W, W / 2, H / 2);
            Assertions.Check(Math.Abs(pxA.R - 210) <= 1 && Math.Abs(pxA.G - 130) <= 1 && Math.Abs(pxA.B - 90) <= 1,
                $"GBuffer Albedo outputs exact RT2 RGB ({pxA.R},{pxA.G},{pxA.B})");
        }
        finally
        {
            D3D11Interop.SafeRelease(ref staging);
            D3D11Interop.SafeRelease(ref backbuffer);
            D3D11Interop.SafeRelease(ref rt2);
            D3D11Interop.SafeRelease(ref rt1);
            D3D11Interop.SafeRelease(ref rt0);
            gbufRes.Dispose();
            pipeline.Dispose();
            D3D11Interop.SafeRelease(ref context);
            D3D11Interop.SafeRelease(ref device);
        }
    }

    private static nint CreateBgra8Texture(nint device, int w, int h, byte b, byte g, byte r, bool rtv = false)
    {
        var data = new byte[w * h * 4];
        for (var i = 0; i < data.Length; i += 4)
        {
            data[i + 0] = b; data[i + 1] = g; data[i + 2] = r; data[i + 3] = 255;
        }
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1,
            Format = D3D11Interop.DxgiFormatB8G8R8A8Unorm,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindShaderResource | (rtv ? D3D11Interop.D3D11BindRenderTarget : 0u),
        };
        fixed (byte* p = data)
        {
            var init = new D3D11Interop.D3D11SubresourceData { SysMem = (nint)p, SysMemPitch = (uint)(w * 4) };
            var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, &init, out var tex);
            if (hr < 0) throw new InvalidOperationException($"CreateBgra8Texture failed: 0x{hr:X8}");
            return tex;
        }
    }

    private static nint CreateStagingBgra8(nint device, int w, int h)
    {
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1,
            Format = D3D11Interop.DxgiFormatB8G8R8A8Unorm,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Interop.D3D11UsageStaging, CpuAccessFlags = D3D11Interop.D3D11CpuAccessRead,
        };
        var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, null, out var tex);
        if (hr < 0) throw new InvalidOperationException($"CreateStagingBgra8 failed: 0x{hr:X8}");
        return tex;
    }

    private static (byte R, byte G, byte B) BgraPixel(byte[] bgra, int w, int x, int y)
    {
        var i = (y * w + x) * 4;
        return (bgra[i + 2], bgra[i + 1], bgra[i + 0]);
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
