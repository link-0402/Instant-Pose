namespace InstantPose.Graphics;

internal enum HdrBindAction
{
    None = 0,
    TrackCurrent = 1,
    CopyTracked = 2,
}

/// <summary>
/// Pure per-frame matcher for FFXIV's Pre-Tonemap linear float HDR buffer inside <c>OMSetRenderTargets</c>:
/// waits for the small auto-exposure/adaptation pass (<c>&lt;= 64x64</c>), tracks the first full-scene
/// linear HDR buffer (<c>RGBA16F</c> or <c>R11G11B10F</c>, no DSV, non-backbuffer), and signals a single
/// GPU copy on the transition away (post-bloom, pre-tonemap).
/// Pure C#: compiled into both InstantPose and InstantPose.Tests.
/// </summary>
internal sealed class HdrCaptureTracker
{
    public bool SeenAdaptation { get; private set; }
    public bool CapturedThisFrame { get; private set; }
    public nint TrackingRtv0 { get; private set; }
    public uint TrackedWidth { get; private set; }
    public uint TrackedHeight { get; private set; }
    public uint TrackedFormat { get; private set; }

    public void BeginFrame()
    {
        SeenAdaptation = false;
        CapturedThisFrame = false;
        TrackingRtv0 = 0;
        TrackedWidth = 0;
        TrackedHeight = 0;
        TrackedFormat = 0;
    }

    public HdrBindAction OnBind(
        uint numViews,
        nint rtv0Tex,
        nint dsvTex,
        uint fmt0,
        uint w0,
        uint h0,
        nint backbufferTex,
        uint minW,
        uint minH,
        bool seen3d,
        bool renderedThisFrame,
        out nint copyTex,
        out uint copyW,
        out uint copyH,
        out uint copyFmt)
    {
        copyTex = 0;
        copyW = 0;
        copyH = 0;
        copyFmt = 0;

        if (CapturedThisFrame || renderedThisFrame || !seen3d)
            return HdrBindAction.None;

        if (TrackingRtv0 != 0)
        {
            if (rtv0Tex != TrackingRtv0 || dsvTex != 0 || numViews != 1)
            {
                copyTex = TrackingRtv0;
                copyW = TrackedWidth;
                copyH = TrackedHeight;
                copyFmt = TrackedFormat;
                TrackingRtv0 = 0;
                CapturedThisFrame = true;
                return HdrBindAction.CopyTracked;
            }
            return HdrBindAction.None;
        }

        if (!SeenAdaptation)
        {
            if (numViews == 1 && dsvTex == 0 && w0 > 0 && w0 <= 64 && h0 > 0 && h0 <= 64 && IsFloatColorFormat(fmt0))
                SeenAdaptation = true;
            return HdrBindAction.None;
        }

        if (numViews == 1 && dsvTex == 0 && rtv0Tex != 0 && rtv0Tex != backbufferTex &&
            w0 >= minW && h0 >= minH && IsHdrSceneFormat(fmt0))
        {
            TrackingRtv0 = rtv0Tex;
            TrackedWidth = w0;
            TrackedHeight = h0;
            TrackedFormat = fmt0;
            return HdrBindAction.TrackCurrent;
        }

        return HdrBindAction.None;
    }

    public static bool IsHdrSceneFormat(uint dxgiFormat) =>
        dxgiFormat == D3D11Interop.DxgiFormatR16G16B16A16Float ||
        dxgiFormat == D3D11Interop.DxgiFormatR11G11B10Float;

    private static bool IsFloatColorFormat(uint dxgiFormat) =>
        dxgiFormat == D3D11Interop.DxgiFormatR16G16B16A16Float ||
        dxgiFormat == D3D11Interop.DxgiFormatR11G11B10Float ||
        dxgiFormat == D3D11Interop.DxgiFormatR32Float ||
        dxgiFormat == D3D11Interop.DxgiFormatR16Float;
}

/// <summary>
/// GPU resource cache for copying FFXIV's Pre-Tonemap linear HDR render target into a shader-readable <c>Texture2D</c>.
/// </summary>
internal sealed unsafe class HdrCaptureResources : IDisposable
{
    private nint device;
    private nint tex;
    private nint srv;
    private bool disposed;

    public HdrCaptureResources(nint d3d11Device)
    {
        if (d3d11Device == 0)
            throw new ArgumentException("D3D11 device pointer is zero.", nameof(d3d11Device));
        D3D11Interop.AddRef(d3d11Device);
        device = d3d11Device;
    }

    public nint Tex => tex;
    public nint Srv => srv;
    public uint Width { get; private set; }
    public uint Height { get; private set; }
    public uint Format { get; private set; }
    public bool HasCaptureThisFrame { get; private set; }
    public string? Problem { get; private set; }

    public void BeginFrame() => HasCaptureThisFrame = false;

    public bool CopyFrom(nint context, nint srcTex)
    {
        if (disposed || device == 0 || context == 0 || srcTex == 0)
            return false;

        D3D11Interop.Texture2DGetDesc(srcTex, out var desc);
        if (desc.SampleDesc.Count > 1 || desc.Width < 16 || desc.Height < 16 || !HdrCaptureTracker.IsHdrSceneFormat(desc.Format))
        {
            Problem = $"Unsupported HDR source target ({desc.Width}x{desc.Height}, fmt={desc.Format}, msaa={desc.SampleDesc.Count}).";
            return false;
        }

        if (!EnsureTarget(desc.Width, desc.Height, desc.Format))
            return false;

        D3D11Interop.ContextCopySubresourceRegion(context, tex, 0, 0, 0, 0, srcTex, 0, 0);
        HasCaptureThisFrame = true;
        Problem = null;
        return true;
    }

    private bool EnsureTarget(uint width, uint height, uint format)
    {
        if (tex != 0 && srv != 0 && Width == width && Height == height && Format == format)
            return true;

        ReleaseTargets();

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
            Problem = $"CreateTexture2D (HDR capture) failed: 0x{hr:X8}";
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
            Problem = $"CreateShaderResourceView (HDR capture) failed: 0x{hr:X8}";
            return false;
        }

        Width = width;
        Height = height;
        Format = format;
        return true;
    }

    public void ReleaseTargets()
    {
        D3D11Interop.SafeRelease(ref srv);
        D3D11Interop.SafeRelease(ref tex);
        Width = 0;
        Height = 0;
        Format = 0;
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
