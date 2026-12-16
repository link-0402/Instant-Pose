using System.Numerics;

namespace InstantPose.Graphics;

internal enum GBufferBindAction
{
    None = 0,
    TrackCurrent = 1,
    CopyTracked = 2,
}

internal readonly record struct NormalProbeResult(
    Vector3 RawNormal,
    Vector3 DepthNormalView,
    Vector3 DepthNormalWorld,
    float DotView,
    float DotWorld,
    float DotCamBack,
    Vector3 CameraForwardWorld,
    string InferredSpace,
    bool Valid,
    string? Note);

/// <summary>
/// Pure helper classifying captured <c>RT0</c> G-Buffer normal encoding (World-space vs View-space) against
/// depth-reconstructed view normals and camera orientation.
/// </summary>
internal static class GBufferNormalProbe
{
    public static NormalProbeResult Analyze(Vector3 rawRgb, Vector3 depthNormalView, Matrix4x4 view)
    {
        var raw = rawRgb * 2f - Vector3.One;
        if (raw.LengthSquared() < 1e-6f || depthNormalView.LengthSquared() < 1e-6f)
            return new NormalProbeResult(Vector3.Zero, Vector3.Zero, Vector3.Zero, 0f, 0f, 0f, Vector3.Zero, "Ambiguous", false, "Degenerate normal vector.");

        raw = Vector3.Normalize(raw);
        var dView = Vector3.Normalize(depthNormalView);

        if (!Matrix4x4.Invert(view, out var invView))
            return new NormalProbeResult(raw, dView, Vector3.Zero, Vector3.Dot(raw, dView), 0f, 0f, Vector3.Zero, "Ambiguous", false, "Non-invertible camera view matrix.");

        var dWorldRaw = Vector3.TransformNormal(dView, invView);
        var camFwdRaw = Vector3.TransformNormal(-Vector3.UnitZ, invView);
        var dWorld = dWorldRaw.LengthSquared() > 1e-6f ? Vector3.Normalize(dWorldRaw) : dView;
        var camFwd = camFwdRaw.LengthSquared() > 1e-6f ? Vector3.Normalize(camFwdRaw) : -Vector3.UnitZ;

        var dotView = Vector3.Dot(raw, dView);
        var dotWorld = Vector3.Dot(raw, dWorld);
        var dotCamBack = Vector3.Dot(raw, -camFwd);

        var absV = MathF.Abs(dotView);
        var absW = MathF.Abs(dotWorld);
        string inferred;
        if (absW - absV > 0.05f && absW > 0.65f)
            inferred = dotWorld >= 0f ? "World (+)" : "World (flipped)";
        else if (absV - absW > 0.05f && absV > 0.65f)
            inferred = dotView >= 0f ? "View (+)" : "View (flipped)";
        else
            inferred = "Ambiguous";

        return new NormalProbeResult(raw, dView, dWorld, dotView, dotWorld, dotCamBack, camFwd, inferred, true, null);
    }
}

/// <summary>
/// Pure per-frame matcher for FFXIV's primary opaque solid G-Buffer MRT pass (<c>DepthMode.Solid</c>, <c>views &gt;= 4</c>,
/// <c>RT0</c>=Normal, <c>RT1</c>=Material/ORM, <c>RT2</c>=Albedo) inside <c>OMSetRenderTargets</c>.
/// </summary>
internal sealed class GBufferCaptureTracker(bool captureLast = false)
{
    private readonly bool captureLast = captureLast;

    public bool CapturedThisFrame { get; private set; }
    public bool Tracking { get; private set; }
    public nint TrackedRtv0 { get; private set; }
    public nint TrackedRtv1 { get; private set; }
    public nint TrackedRtv2 { get; private set; }
    public uint TrackedWidth { get; private set; }
    public uint TrackedHeight { get; private set; }

    public void BeginFrame()
    {
        CapturedThisFrame = false;
        Tracking = false;
        TrackedRtv0 = 0;
        TrackedRtv1 = 0;
        TrackedRtv2 = 0;
        TrackedWidth = 0;
        TrackedHeight = 0;
    }

    public GBufferBindAction OnBind(
        uint numViews,
        nint rtv0Tex,
        nint rtv1Tex,
        nint rtv2Tex,
        nint dsvTex,
        uint w0,
        uint h0,
        nint solidDepthTex,
        uint minW,
        uint minH,
        bool renderedThisFrame,
        out nint copyRtv0,
        out nint copyRtv1,
        out nint copyRtv2)
    {
        copyRtv0 = 0;
        copyRtv1 = 0;
        copyRtv2 = 0;

        if (CapturedThisFrame || renderedThisFrame || solidDepthTex == 0)
            return GBufferBindAction.None;

        if (Tracking)
        {
            if (dsvTex != solidDepthTex || numViews < 4 || rtv0Tex != TrackedRtv0)
            {
                copyRtv0 = TrackedRtv0;
                copyRtv1 = TrackedRtv1;
                copyRtv2 = TrackedRtv2;
                Tracking = false;
                TrackedRtv0 = 0;
                TrackedRtv1 = 0;
                TrackedRtv2 = 0;
                if (!captureLast)
                    CapturedThisFrame = true;
                return GBufferBindAction.CopyTracked;
            }
            return GBufferBindAction.None;
        }

        if (dsvTex == solidDepthTex && numViews >= 4 && w0 >= minW && h0 >= minH &&
            rtv0Tex != 0 && rtv1Tex != 0 && rtv2Tex != 0)
        {
            Tracking = true;
            TrackedRtv0 = rtv0Tex;
            TrackedRtv1 = rtv1Tex;
            TrackedRtv2 = rtv2Tex;
            TrackedWidth = w0;
            TrackedHeight = h0;
            return GBufferBindAction.TrackCurrent;
        }

        return GBufferBindAction.None;
    }
}

/// <summary>
/// GPU resource cache for copying FFXIV's primary opaque G-Buffer MRT textures (<c>RT0</c>=Normal, <c>RT1</c>=Material/ORM, <c>RT2</c>=Albedo).
/// </summary>
internal sealed unsafe class GBufferCaptureResources : IDisposable
{
    private nint device;
    private nint normalTex, normalSrv;
    private uint normalFmt;
    private nint materialTex, materialSrv;
    private uint materialFmt;
    private nint albedoTex, albedoSrv;
    private uint albedoFmt;
    private bool disposed;

    public GBufferCaptureResources(nint d3d11Device)
    {
        if (d3d11Device == 0)
            throw new ArgumentException("D3D11 device pointer is zero.", nameof(d3d11Device));
        D3D11Interop.AddRef(d3d11Device);
        device = d3d11Device;
    }

    public nint NormalTex => normalTex;
    public nint NormalSrv => normalSrv;
    public nint MaterialTex => materialTex;
    public nint MaterialSrv => materialSrv;
    public nint AlbedoTex => albedoTex;
    public nint AlbedoSrv => albedoSrv;
    public uint Width { get; private set; }
    public uint Height { get; private set; }
    public bool HasCaptureThisFrame { get; private set; }
    public string? Problem { get; private set; }

    public void BeginFrame() => HasCaptureThisFrame = false;

    public bool CopyFrom(nint context, nint srcNormal, nint srcMaterial, nint srcAlbedo)
    {
        if (disposed || device == 0 || context == 0 || srcNormal == 0 || srcMaterial == 0 || srcAlbedo == 0)
            return false;

        D3D11Interop.Texture2DGetDesc(srcNormal, out var d0);
        D3D11Interop.Texture2DGetDesc(srcMaterial, out var d1);
        D3D11Interop.Texture2DGetDesc(srcAlbedo, out var d2);
        if (d0.SampleDesc.Count > 1 || d0.Width < 16 || d0.Height < 16 ||
            d1.Width != d0.Width || d1.Height != d0.Height || d1.SampleDesc.Count > 1 ||
            d2.Width != d0.Width || d2.Height != d0.Height || d2.SampleDesc.Count > 1)
        {
            Problem = $"Unsupported G-Buffer layout ({d0.Width}x{d0.Height}, {d1.Width}x{d1.Height}, {d2.Width}x{d2.Height}).";
            return false;
        }

        if (!EnsureSlot(d0.Width, d0.Height, d0.Format, ref normalTex, ref normalSrv, ref normalFmt, "Normal") ||
            !EnsureSlot(d1.Width, d1.Height, d1.Format, ref materialTex, ref materialSrv, ref materialFmt, "Material") ||
            !EnsureSlot(d2.Width, d2.Height, d2.Format, ref albedoTex, ref albedoSrv, ref albedoFmt, "Albedo"))
        {
            return false;
        }

        D3D11Interop.ContextCopySubresourceRegion(context, normalTex, 0, 0, 0, 0, srcNormal, 0, 0);
        D3D11Interop.ContextCopySubresourceRegion(context, materialTex, 0, 0, 0, 0, srcMaterial, 0, 0);
        D3D11Interop.ContextCopySubresourceRegion(context, albedoTex, 0, 0, 0, 0, srcAlbedo, 0, 0);
        Width = d0.Width;
        Height = d0.Height;
        HasCaptureThisFrame = true;
        Problem = null;
        return true;
    }

    private bool EnsureSlot(uint width, uint height, uint format, ref nint tex, ref nint srv, ref uint cachedFmt, string label)
    {
        if (tex != 0 && srv != 0 && Width == width && Height == height && cachedFmt == format)
            return true;

        D3D11Interop.SafeRelease(ref srv);
        D3D11Interop.SafeRelease(ref tex);
        cachedFmt = 0;

        var texDesc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = width,
            Height = height,
            MipLevels = 1,
            ArraySize = 1,
            Format = format,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindShaderResource,
        };
        var hr = D3D11Interop.DeviceCreateTexture2D(device, in texDesc, null, out tex);
        if (hr < 0 || tex == 0)
        {
            Problem = $"CreateTexture2D (GBuffer {label}) failed: 0x{hr:X8}";
            return false;
        }

        var srvDesc = new D3D11Interop.D3D11ShaderResourceViewDesc
        {
            Format = D3D11Interop.NonSrgbColorFormat(format),
            ViewDimension = D3D11Interop.D3D11SrvDimensionTexture2D,
            MostDetailedMip = 0,
            MipLevels = 1,
        };
        hr = D3D11Interop.DeviceCreateShaderResourceView(device, tex, &srvDesc, out srv);
        if (hr < 0 || srv == 0)
        {
            D3D11Interop.SafeRelease(ref tex);
            Problem = $"CreateShaderResourceView (GBuffer {label}) failed: 0x{hr:X8}";
            return false;
        }

        cachedFmt = format;
        return true;
    }

    public void ReleaseTargets()
    {
        D3D11Interop.SafeRelease(ref normalSrv);
        D3D11Interop.SafeRelease(ref normalTex);
        D3D11Interop.SafeRelease(ref materialSrv);
        D3D11Interop.SafeRelease(ref materialTex);
        D3D11Interop.SafeRelease(ref albedoSrv);
        D3D11Interop.SafeRelease(ref albedoTex);
        normalFmt = 0;
        materialFmt = 0;
        albedoFmt = 0;
        Width = 0;
        Height = 0;
        HasCaptureThisFrame = false;
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        ReleaseTargets();
        D3D11Interop.SafeRelease(ref device);
    }
}
