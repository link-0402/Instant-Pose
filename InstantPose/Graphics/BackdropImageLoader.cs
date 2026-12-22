using System.Runtime.InteropServices;

namespace InstantPose.Graphics;

/// <summary>
/// Zero-dependency Windows Imaging Component (WIC) COM image decoder + immutable D3D11 <c>R8G8B8A8_UNORM</c> texture cache
/// for Depth-Keyed Backdrops. Compiled into both InstantPose and InstantPose.Tests.
/// </summary>
internal static unsafe class BackdropImageLoader
{
    public const int MaxBytes = 32 * 1024 * 1024;
    public const int MaxDimension = 8192;

    // Verified against Windows SDK 10.0.28000.0\um\wincodec.h
    private static readonly Guid ClsidWicImagingFactory = new("cacaf262-9370-4615-a13b-9f5539da4c0a");
    private static readonly Guid IidWicImagingFactory = new("ec5ec8a9-c395-4314-9c77-54d7a935ff70");
    private static readonly Guid GuidWicPixelFormat32bppRgba = new("f5c7ad2d-6a8d-43dd-a7a8-a29935261ae9");

    private const uint ClsctxInprocServer = 1;
    private const uint GenericRead = 0x80000000;
    private const uint WicDecodeMetadataCacheOnLoad = 0;
    private const int RpcEChangedMode = unchecked((int)0x80010106);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoInitializeEx(nint pvReserved, uint dwCoInit);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoCreateInstance(in Guid rclsid, nint pUnkOuter, uint dwClsContext, in Guid riid, out nint ppv);

    /// <param name="retry">Whether the image couldn't be read, which can pass without the file changing; false for content that can't be used.</param>
    public static bool DecodeRgba(string filePath, out byte[]? rgba, out int width, out int height, out string? problem, out bool retry)
    {
        retry = false;
        rgba = null;
        width = 0;
        height = 0;
        problem = null;

        if (string.IsNullOrWhiteSpace(filePath))
        {
            problem = "No backdrop image file selected.";
            return false;
        }

        FileInfo info;
        try
        {
            info = new FileInfo(filePath);
            if (!info.Exists)
            {
                problem = $"Backdrop image not found: {Path.GetFileName(filePath)}";
                return false;
            }
            if (info.Length == 0 || info.Length > MaxBytes)
            {
                problem = $"Backdrop image must be between 1 byte and {MaxBytes / (1024 * 1024)} MB.";
                return false;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            problem = $"Couldn't inspect backdrop image: {e.Message}";
            retry = e is not ArgumentException;
            return false;
        }

        var hrInit = CoInitializeEx(0, 0); // STA; tolerate MTA if host already initialized COM
        if (hrInit < 0 && hrInit != RpcEChangedMode)
        {
            problem = $"COM initialization failed: 0x{hrInit:X8}";
            retry = true;
            return false;
        }

        nint factory = 0;
        nint decoder = 0;
        nint frame = 0;
        nint converter = 0;
        try
        {
            var clsid = ClsidWicImagingFactory;
            var iid = IidWicImagingFactory;
            var hr = CoCreateInstance(in clsid, 0, ClsctxInprocServer, in iid, out factory);
            if (hr < 0 || factory == 0)
            {
                problem = $"Couldn't create WIC imaging factory: 0x{hr:X8}";
                retry = true;
                return false;
            }

            fixed (char* pPath = filePath)
            {
                // IWICImagingFactory::CreateDecoderFromFilename = slot 3
                var createDec = (delegate* unmanaged[Stdcall]<nint, char*, Guid*, uint, uint, nint*, int>)D3D11Interop.VtblSlot(factory, 3);
                hr = createDec(factory, pPath, null, GenericRead, WicDecodeMetadataCacheOnLoad, &decoder);
            }
            if (hr < 0 || decoder == 0)
            {
                problem = $"Couldn't decode image '{Path.GetFileName(filePath)}' (0x{hr:X8}).";
                retry = WindowsError(hr);
                return false;
            }

            // IWICBitmapDecoder::GetFrame = slot 13
            var getFrame = (delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)D3D11Interop.VtblSlot(decoder, 13);
            hr = getFrame(decoder, 0, &frame);
            if (hr < 0 || frame == 0)
            {
                problem = $"Couldn't read first frame of '{Path.GetFileName(filePath)}' (0x{hr:X8}).";
                retry = WindowsError(hr);
                return false;
            }

            // IWICImagingFactory::CreateFormatConverter = slot 10
            var createConv = (delegate* unmanaged[Stdcall]<nint, nint*, int>)D3D11Interop.VtblSlot(factory, 10);
            hr = createConv(factory, &converter);
            if (hr < 0 || converter == 0)
            {
                problem = $"Couldn't create WIC format converter (0x{hr:X8}).";
                retry = true;
                return false;
            }

            // IWICFormatConverter::Initialize = slot 8
            var dstFmt = GuidWicPixelFormat32bppRgba;
            var initConv = (delegate* unmanaged[Stdcall]<nint, nint, Guid*, uint, nint, double, uint, int>)D3D11Interop.VtblSlot(converter, 8);
            hr = initConv(converter, frame, &dstFmt, 0, 0, 0.0, 0);
            if (hr < 0)
            {
                problem = $"Couldn't convert '{Path.GetFileName(filePath)}' to RGBA8 (0x{hr:X8}).";
                retry = WindowsError(hr);
                return false;
            }

            // IWICBitmapSource::GetSize = slot 3
            uint w = 0, h = 0;
            var getSize = (delegate* unmanaged[Stdcall]<nint, uint*, uint*, int>)D3D11Interop.VtblSlot(converter, 3);
            hr = getSize(converter, &w, &h);
            if (hr < 0 || w == 0 || h == 0 || w > MaxDimension || h > MaxDimension)
            {
                problem = $"Backdrop image dimensions {w}x{h} exceed allowed 1..{MaxDimension} bounds.";
                return false;
            }

            var stride = checked((int)w * 4);
            var totalBytes = checked(stride * (int)h);
            var pixels = new byte[totalBytes];

            // IWICBitmapSource::CopyPixels = slot 7
            var copyPixels = (delegate* unmanaged[Stdcall]<nint, nint, uint, uint, byte*, int>)D3D11Interop.VtblSlot(converter, 7);
            fixed (byte* pOut = pixels)
                hr = copyPixels(converter, 0, (uint)stride, (uint)totalBytes, pOut);
            if (hr < 0)
            {
                problem = $"Couldn't copy pixels from '{Path.GetFileName(filePath)}' (0x{hr:X8}).";
                retry = WindowsError(hr);
                return false;
            }

            rgba = pixels;
            width = (int)w;
            height = (int)h;
            return true;
        }
        finally
        {
            D3D11Interop.SafeRelease(ref converter);
            D3D11Interop.SafeRelease(ref frame);
            D3D11Interop.SafeRelease(ref decoder);
            D3D11Interop.SafeRelease(ref factory);
        }
    }

    /// <summary>Whether the HRESULT is one of Windows' own errors (the file locked, access denied, no memory), not WIC's about the content.</summary>
    private static bool WindowsError(int hr) => (uint)hr >> 16 == 0x8007;
}

/// <summary>Caches the currently selected backdrop image on the GPU by path, modification time, and byte length; a file that failed too (<see cref="FailedFile"/>).</summary>
internal sealed unsafe class BackdropTextureCache(Func<long>? clock = null) : IDisposable
{
    private readonly Func<long> clock = clock ?? (() => Environment.TickCount64);
    private readonly FailedFile failed = new(clock);
    // When the loaded file's date and size are read again.
    private long checkAgain;
    private nint tex;
    private nint srv;
    private int width;
    private int height;
    private string? loadedPath;
    private long loadedMtimeTicks;
    private long loadedLength;

    public string? Problem { get; private set; }
    public bool HasTexture => srv != 0;
    public int Width => width;
    public int Height => height;

    public bool EnsureLoaded(nint device, string? path, out nint outSrv, out int outWidth, out int outHeight)
    {
        outSrv = 0;
        outWidth = 0;
        outHeight = 0;

        if (device == 0 || string.IsNullOrWhiteSpace(path))
        {
            Clear();
            Problem = null;
            return false;
        }

        // Asked every frame: the file is looked at again twice a second.
        var now = clock();
        if (srv != 0 && now < checkAgain && string.Equals(loadedPath, path, StringComparison.OrdinalIgnoreCase))
        {
            outSrv = srv;
            outWidth = width;
            outHeight = height;
            return true;
        }
        checkAgain = now + 500;

        long mtime = 0;
        long len = 0;
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists)
            {
                Clear();
                Problem = $"Backdrop image not found: {Path.GetFileName(path)}";
                return false;
            }
            mtime = fi.LastWriteTimeUtc.Ticks;
            len = fi.Length;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Clear();
            Problem = $"Couldn't open backdrop image: {e.Message}";
            return false;
        }

        if (srv != 0 && string.Equals(loadedPath, path, StringComparison.OrdinalIgnoreCase) &&
            loadedMtimeTicks == mtime && loadedLength == len)
        {
            outSrv = srv;
            outWidth = width;
            outHeight = height;
            Problem = null;
            return true;
        }

        // Problem still says why.
        if (failed.Refuses(path, mtime, len))
            return false;

        if (!BackdropImageLoader.DecodeRgba(path, out var rgba, out var w, out var h, out var err, out var retry) || rgba == null)
            return Fail(path, mtime, len, err, retry);
        Clear();

        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = (uint)w,
            Height = (uint)h,
            MipLevels = 1,
            ArraySize = 1,
            Format = D3D11Interop.DxgiFormatR8G8B8A8Unorm,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindShaderResource,
        };

        int hr;
        fixed (byte* pPixels = rgba)
        {
            var init = new D3D11Interop.D3D11SubresourceData
            {
                SysMem = (nint)pPixels,
                SysMemPitch = (uint)(w * 4),
                SysMemSlicePitch = (uint)rgba.Length,
            };
            hr = D3D11Interop.DeviceCreateTexture2D(device, desc, &init, out tex);
        }

        if (hr < 0 || tex == 0)
            return Fail(path, mtime, len, $"CreateTexture2D (backdrop) failed: 0x{hr:X8}", true);

        var srvDesc = new D3D11Interop.D3D11ShaderResourceViewDesc
        {
            Format = D3D11Interop.DxgiFormatR8G8B8A8Unorm,
            ViewDimension = D3D11Interop.D3D11SrvDimensionTexture2D,
            MostDetailedMip = 0,
            MipLevels = 1,
        };
        hr = D3D11Interop.DeviceCreateShaderResourceView(device, tex, &srvDesc, out srv);
        if (hr < 0 || srv == 0)
            return Fail(path, mtime, len, $"CreateShaderResourceView (backdrop) failed: 0x{hr:X8}", true);

        width = w;
        height = h;
        loadedPath = path;
        loadedMtimeTicks = mtime;
        loadedLength = len;
        Problem = null;
        outSrv = srv;
        outWidth = w;
        outHeight = h;
        return true;
    }

    private bool Fail(string path, long mtime, long len, string? problem, bool retry)
    {
        Clear();
        failed.Set(path, mtime, len, retry);
        Problem = problem;
        return false;
    }

    public void Clear()
    {
        failed.Clear();
        D3D11Interop.SafeRelease(ref srv);
        D3D11Interop.SafeRelease(ref tex);
        width = 0;
        height = 0;
        loadedPath = null;
        loadedMtimeTicks = 0;
        loadedLength = 0;
    }

    public void Dispose() => Clear();
}
