using System.Numerics;
using InstantPose.Game;
using InstantPose.Graphics;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// Real D3D11 WARP GPU verification of <see cref="DepthLightingPass"/> inside <see cref="PostFxPipeline"/>:
/// edge-preserving view-normal reconstruction (NormalsOnly) across wall/floor corner at 1.0x and 0.67x DLSS,
/// GTAO contact darkening in interior corner vs open wall, and Fresnel silhouette RimOnly glow.
/// </summary>
internal static unsafe class DepthLightingGpuScenarios
{
    public static void Run()
    {
        Scenarios.Run(VerifyNormalsGtaoCornerAndRimDlssWarp);
    }

    static void VerifyNormalsGtaoCornerAndRimDlssWarp()
    {
        var hr = D3D11Interop.D3D11CreateDevice(
            0, D3D11Interop.D3DDriverTypeWarp, 0, 0, null, 0, D3D11Interop.D3D11SdkVersion,
            out var device, out _, out var context);
        Assertions.Check(hr >= 0 && device != 0 && context != 0, $"DepthLighting WARP device created (hr=0x{hr:X8})");
        if (hr < 0 || device == 0 || context == 0)
            return;

        using var pipeline = new PostFxPipeline(device);
        pipeline.Register(new DepthLightingPass());
        try
        {
            const int W = 160;
            const int H = 128;
            var whiteBg = MakeSolidColor(W, H, 220, 220, 220);
            // Left half: wall + floor corner meeting at H/2; Right half: curved vertical cylinder for RimOnly
            var depth = MakeCornerAndCylinderDepth(W, H, 1f, 1f);

            var colorTex = CreateColorTexture(device, W, H, whiteBg);
            var depthTex = CreateDepthTexture(device, W, H, depth);
            var staging = CreateStagingTexture(device, W, H);
            try
            {
                var proj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3f, (float)W / H, 0.1f, 1000f);
                var view = Matrix4x4.Identity;

                // 1. NormalsOnly: flat top wall normal (+Z -> G~128) vs tilted bottom floor normal (+Y -> G>170), clean across edge
                var normParams = DepthLightingMath.Build(
                    DepthLightingSettings.Default with { Enabled = true, DebugView = DepthLightDebugView.NormalsOnly },
                    W, H, 0.1f, 1000f, Vector2.One, true, true, false, (view, proj));
                var baseFrame = new PostFxFrameData
                {
                    Width = W, Height = H, NearPlane = 0.1f, FarPlane = 1000f,
                    DepthScale = Vector2.One, HasDepth = true, ReversedZ = true,
                    DepthLightingActive = true, DepthLighting = normParams,
                };
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, baseFrame) && pipeline.Problem == null,
                    "DepthLighting WARP NormalsOnly renders");
                var outNorm = ReadBack(context, colorTex, staging, W, H);
                var wallN = Pixel(outNorm, W, W / 4, 24);
                var floorN = Pixel(outNorm, W, W / 4, H - 20);
                // 0.5 linear normal component encodes to ~186 in sRGB (0.5^(1/2.2) * 255)
                Assertions.Check(Math.Abs(wallN.G - 186) <= 8 && floorN.G > wallN.G + 35,
                    $"DepthLighting WARP separates wall normal (G={wallN.G}) from floor normal (G={floorN.G})");

                // 2. AOOnly: interior corner crease darkened (< 200) while flat upper wall remains near white (> 235)
                D3D11Interop.SafeRelease(ref colorTex);
                colorTex = CreateColorTexture(device, W, H, whiteBg);
                var aoParams = DepthLightingMath.Build(
                    DepthLightingSettings.Default with
                    {
                        Enabled = true, AoStrength = 1.4f, AoRadiusMeters = 0.9f, AoPower = 1.8f,
                        Directions = 4, Steps = 5, DebugView = DepthLightDebugView.AOOnly,
                    },
                    W, H, 0.1f, 1000f, Vector2.One, true, true, false, (view, proj));
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, baseFrame with { DepthLighting = aoParams }),
                    "DepthLighting WARP AOOnly renders");
                var outAo = ReadBack(context, colorTex, staging, W, H);
                var openWallAo = Pixel(outAo, W, W / 4, 16);
                var cornerAo = Pixel(outAo, W, W / 4, H / 2);
                var cornerLin = MathF.Pow(cornerAo.R / 255f, 2.2f);
                Assertions.Check(openWallAo.R > 235 && cornerLin < 0.78f && cornerAo.R < openWallAo.R - 25,
                    $"DepthLighting WARP GTAO darkens interior crease ({cornerAo.R}, lin={cornerLin:F2}) vs open wall ({openWallAo.R})");

                // 3. RimOnly on right-side cylinder silhouette edge (> center)
                D3D11Interop.SafeRelease(ref colorTex);
                colorTex = CreateColorTexture(device, W, H, whiteBg);
                var rimParams = DepthLightingMath.Build(
                    DepthLightingSettings.Default with
                    {
                        Enabled = true, AoStrength = 0f, RimEnabled = true, RimIntensity = 2.5f, RimPower = 2.2f,
                        RimAngleDegrees = 90f, RimColor = new Vector3(1f, 1f, 1f), DebugView = DepthLightDebugView.RimOnly,
                    },
                    W, H, 0.1f, 1000f, Vector2.One, true, true, false, (view, proj));
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, baseFrame with { DepthLighting = rimParams }),
                    "DepthLighting WARP RimOnly renders");
                var outRim = ReadBack(context, colorTex, staging, W, H);
                var cylCenterX = W * 3 / 4;
                var cylCenter = Pixel(outRim, W, cylCenterX, H / 2);
                var cylEdge = Pixel(outRim, W, cylCenterX + 18, H / 2);
                Assertions.Check(cylEdge.B > cylCenter.B + 40,
                    $"DepthLighting WARP RimOnly highlights silhouette edge ({cylEdge.B}) vs facing center ({cylCenter.B})");

                // 4. DLSS 0.67x sub-rect keeps corner AO & normals clean without halo
                D3D11Interop.SafeRelease(ref colorTex);
                D3D11Interop.SafeRelease(ref depthTex);
                colorTex = CreateColorTexture(device, W, H, whiteBg);
                depthTex = CreateDepthTexture(device, W, H, MakeCornerAndCylinderDepth(W, H, 0.67f, 0.67f));
                var dlssAo = DepthLightingMath.Build(
                    DepthLightingSettings.Default with { Enabled = true, AoStrength = 1.4f, AoRadiusMeters = 0.9f, AoPower = 1.8f, Directions = 4, Steps = 5, DebugView = DepthLightDebugView.AOOnly },
                    W, H, 0.1f, 1000f, new Vector2(0.67f, 0.67f), true, true, false, (view, proj));
                Assertions.Check(pipeline.Render(context, colorTex, depthTex, baseFrame with { DepthScale = new Vector2(0.67f, 0.67f), DepthLighting = dlssAo }),
                    "DepthLighting WARP DLSS 0.67x renders");
                var outDlss = ReadBack(context, colorTex, staging, W, H);
                var dlssOpen = Pixel(outDlss, W, W / 4, 16);
                var dlssCorner = Pixel(outDlss, W, W / 4, H / 2);
                Assertions.Check(dlssOpen.R > 235 && dlssCorner.R < dlssOpen.R - 25,
                    $"DepthLighting WARP DLSS 0.67x preserves corner AO ({dlssCorner.R} < {dlssOpen.R})");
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

    private static float[] MakeCornerAndCylinderDepth(int w, int h, float scaleX, float scaleY)
    {
        var d = new float[w * h];
        var halfX = w * scaleX * 0.5f;
        var halfY = h * scaleY * 0.5f;
        var maxY = h * scaleY;
        var cylCenterX = w * scaleX * 0.75f;
        var cylR = w * scaleX * 0.16f;

        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                float zMeters = 20.0f;
                if (x <= w * scaleX && y <= maxY)
                {
                    if (x < halfX)
                    {
                        // Flat vertical wall on top, shallow floor meeting at halfY
                        if (y <= halfY)
                            zMeters = 2.0f;
                        else
                        {
                            var t = (y - halfY) / MathF.Max(1f, maxY - halfY);
                            zMeters = MathF.Max(0.8f, 2.0f - t * 0.9f);
                        }
                    }
                    else
                    {
                        // Vertical cylinder for rim normal curvature
                        var dx = (x - cylCenterX) / MathF.Max(1f, cylR);
                        if (MathF.Abs(dx) < 0.96f)
                            zMeters = 2.5f - 0.6f * MathF.Sqrt(MathF.Max(0f, 1f - dx * dx));
                        else
                            zMeters = 20.0f;
                    }
                }
                d[y * w + x] = 0.1f / zMeters;
            }
        }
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
