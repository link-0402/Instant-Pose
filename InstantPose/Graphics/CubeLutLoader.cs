using System.Globalization;
using System.Numerics;

namespace InstantPose.Graphics;

internal sealed record CubeLutData(
    int Size,
    Vector3 DomainMin,
    Vector3 DomainMax,
    string? Title,
    float[] RgbEntries);

/// <summary>
/// Pure C# Adobe/DaVinci <c>.cube</c> 3D LUT parser and hardware-trilinear <c>ID3D11Texture3D</c> cache.
/// Compiled into both InstantPose and InstantPose.Tests.
/// </summary>
internal static class CubeLutLoader
{
    public const int MaxBytes = 20 * 1024 * 1024;
    public const int MinSize = 2;
    public const int MaxSize = 65;

    /// <param name="retry">Whether the file couldn't be read, which can pass without the file changing; false for content that can't be used.</param>
    public static bool ParseFile(string path, out CubeLutData? lut, out string? problem, out bool retry)
    {
        lut = null;
        retry = false;
        if (string.IsNullOrWhiteSpace(path))
        {
            problem = "No .cube LUT file selected.";
            return false;
        }
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists)
            {
                problem = $"LUT file not found: {Path.GetFileName(path)}";
                return false;
            }
            if (fi.Length == 0 || fi.Length > MaxBytes)
            {
                problem = $"LUT file must be between 1 byte and {MaxBytes / (1024 * 1024)} MB.";
                return false;
            }
            return Parse(File.ReadAllText(path), out lut, out problem);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            problem = $"Couldn't read LUT file: {e.Message}";
            retry = e is not ArgumentException;
            return false;
        }
    }

    public static bool Parse(string text, out CubeLutData? lut, out string? problem)
    {
        lut = null;
        problem = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            problem = "LUT file is empty.";
            return false;
        }

        int size = 0;
        var domainMin = Vector3.Zero;
        var domainMax = Vector3.One;
        string? title = null;
        float[]? entries = null;
        var count = 0;
        Span<float> rangeBuf = stackalloc float[2];

        using var reader = new StringReader(text);
        string? rawLine;
        var lineNo = 0;
        while ((rawLine = reader.ReadLine()) != null)
        {
            lineNo++;
            var line = rawLine.Trim().TrimStart('\uFEFF');
            if (line.Length == 0 || line[0] == '#')
                continue;

            var hashIdx = line.IndexOf('#');
            if (hashIdx > 0)
                line = line[..hashIdx].TrimEnd();

            if (line.StartsWith("TITLE", StringComparison.OrdinalIgnoreCase) &&
                (line.Length == 5 || char.IsWhiteSpace(line[5])))
            {
                title = line[5..].Trim().Trim('"');
                continue;
            }

            if (line.StartsWith("LUT_1D_SIZE", StringComparison.OrdinalIgnoreCase))
            {
                problem = "1D .cube LUTs are not supported; supply a 3D LUT (LUT_3D_SIZE).";
                return false;
            }

            if (line.StartsWith("LUT_3D_SIZE", StringComparison.OrdinalIgnoreCase))
            {
                if (entries != null)
                {
                    problem = $"Second LUT_3D_SIZE on line {lineNo}.";
                    return false;
                }
                var arg = line["LUT_3D_SIZE".Length..].Trim();
                if (!int.TryParse(arg, NumberStyles.Integer, CultureInfo.InvariantCulture, out size) ||
                    size < MinSize || size > MaxSize)
                {
                    problem = $"Invalid LUT_3D_SIZE '{arg}' (expected integer {MinSize}..{MaxSize}).";
                    return false;
                }
                entries = new float[size * size * size * 3];
                continue;
            }

            if (line.StartsWith("DOMAIN_MIN", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryParseVec3(line["DOMAIN_MIN".Length..], out domainMin))
                {
                    problem = $"Invalid DOMAIN_MIN on line {lineNo}.";
                    return false;
                }
                continue;
            }

            if (line.StartsWith("DOMAIN_MAX", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryParseVec3(line["DOMAIN_MAX".Length..], out domainMax))
                {
                    problem = $"Invalid DOMAIN_MAX on line {lineNo}.";
                    return false;
                }
                continue;
            }

            if (line.StartsWith("LUT_1D_INPUT_RANGE", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("LUT_3D_INPUT_RANGE", StringComparison.OrdinalIgnoreCase))
            {
                var arg = line.Contains("1D", StringComparison.OrdinalIgnoreCase)
                    ? line["LUT_1D_INPUT_RANGE".Length..]
                    : line["LUT_3D_INPUT_RANGE".Length..];
                if (!TryParseFloats(arg, rangeBuf))
                {
                    problem = $"Invalid input range on line {lineNo}.";
                    return false;
                }
                domainMin = new Vector3(rangeBuf[0]);
                domainMax = new Vector3(rangeBuf[1]);
                continue;
            }

            if (!char.IsDigit(line[0]) && line[0] != '-' && line[0] != '+' && line[0] != '.')
                continue;

            if (size == 0 || entries == null)
            {
                problem = "LUT data appeared before LUT_3D_SIZE.";
                return false;
            }

            if (!TryParseVec3(line, out var v) || !float.IsFinite(v.X) || !float.IsFinite(v.Y) || !float.IsFinite(v.Z))
            {
                problem = $"Malformed LUT RGB triplet on line {lineNo}.";
                return false;
            }

            if (count >= size * size * size)
            {
                problem = $"LUT has too many entries (expected {size * size * size}).";
                return false;
            }

            var dst = count * 3;
            entries[dst + 0] = v.X;
            entries[dst + 1] = v.Y;
            entries[dst + 2] = v.Z;
            count++;
        }

        if (size == 0 || entries == null)
        {
            problem = "Missing LUT_3D_SIZE header.";
            return false;
        }

        var expected = size * size * size;
        if (count != expected)
        {
            problem = $"LUT entry count mismatch: found {count}, expected {expected} for size {size}.";
            return false;
        }

        if (domainMax.X <= domainMin.X || domainMax.Y <= domainMin.Y || domainMax.Z <= domainMin.Z)
        {
            problem = "LUT DOMAIN_MAX must exceed DOMAIN_MIN on all channels.";
            return false;
        }

        lut = new CubeLutData(size, domainMin, domainMax, title, entries);
        return true;
    }

    private static bool TryParseVec3(string text, out Vector3 v)
    {
        Span<float> f = stackalloc float[3];
        if (!TryParseFloats(text, f))
        {
            v = default;
            return false;
        }
        v = new Vector3(f[0], f[1], f[2]);
        return true;
    }

    private static bool TryParseFloats(string text, Span<float> dst)
    {
        var span = text.AsSpan().Trim();
        for (var i = 0; i < dst.Length; i++)
        {
            if (span.IsEmpty)
                return false;
            var end = span.IndexOfAny(' ', '\t');
            var token = end < 0 ? span : span[..end];
            if (!float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var val) || !float.IsFinite(val))
                return false;
            dst[i] = val;
            span = end < 0 ? ReadOnlySpan<char>.Empty : span[(end + 1)..].TrimStart();
        }
        return span.IsEmpty;
    }
}

/// <summary>Caches the uploaded 3D LUT texture (<c>R16G16B16A16_FLOAT</c>) on the GPU by path, mtime, and byte length; a file that failed too (<see cref="FailedFile"/>).</summary>
internal sealed unsafe class CubeLutGpuCache(Func<long>? clock = null) : IDisposable
{
    private readonly Func<long> clock = clock ?? (() => Environment.TickCount64);
    private readonly FailedFile failed = new(clock);
    // When the loaded file's date and size are read again.
    private long checkAgain;
    private nint tex3d;
    private nint srv;
    private int size;
    private Vector3 domainMin = Vector3.Zero;
    private Vector3 domainMax = Vector3.One;
    private string? loadedPath;
    private long loadedMtimeTicks;
    private long loadedLength;

    public string? Problem { get; private set; }
    public bool HasLut => srv != 0;
    public int Size => size;
    public Vector3 DomainMin => domainMin;
    public Vector3 DomainMax => domainMax;

    public bool EnsureLoaded(nint device, string? path, out nint outSrv, out int outSize, out Vector3 outMin, out Vector3 outMax)
    {
        outSrv = 0;
        outSize = 33;
        outMin = Vector3.Zero;
        outMax = Vector3.One;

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
            outSize = size;
            outMin = domainMin;
            outMax = domainMax;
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
                Problem = $"LUT file not found: {Path.GetFileName(path)}";
                return false;
            }
            mtime = fi.LastWriteTimeUtc.Ticks;
            len = fi.Length;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Clear();
            Problem = $"Couldn't open LUT file: {e.Message}";
            return false;
        }

        if (srv != 0 && string.Equals(loadedPath, path, StringComparison.OrdinalIgnoreCase) &&
            loadedMtimeTicks == mtime && loadedLength == len)
        {
            outSrv = srv;
            outSize = size;
            outMin = domainMin;
            outMax = domainMax;
            Problem = null;
            return true;
        }

        // Problem still says why.
        if (failed.Refuses(path, mtime, len))
            return false;

        if (!CubeLutLoader.ParseFile(path, out var lut, out var err, out var retry) || lut == null)
            return Fail(path, mtime, len, err, retry);
        Clear();

        var n = lut.Size;
        var voxels = n * n * n;
        var halfData = new Half[voxels * 4];
        var src = lut.RgbEntries;
        for (var i = 0; i < voxels; i++)
        {
            var s = i * 3;
            var d = i * 4;
            halfData[d + 0] = (Half)src[s + 0];
            halfData[d + 1] = (Half)src[s + 1];
            halfData[d + 2] = (Half)src[s + 2];
            halfData[d + 3] = (Half)1.0f;
        }

        var desc = new D3D11Interop.D3D11Texture3DDesc
        {
            Width = (uint)n,
            Height = (uint)n,
            Depth = (uint)n,
            MipLevels = 1,
            Format = D3D11Interop.DxgiFormatR16G16B16A16Float,
            Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindShaderResource,
        };

        int hr;
        fixed (Half* pHalf = halfData)
        {
            var init = new D3D11Interop.D3D11SubresourceData
            {
                SysMem = (nint)pHalf,
                SysMemPitch = (uint)(n * 8),
                SysMemSlicePitch = (uint)(n * n * 8),
            };
            hr = D3D11Interop.DeviceCreateTexture3D(device, desc, &init, out tex3d);
        }

        if (hr < 0 || tex3d == 0)
            return Fail(path, mtime, len, $"CreateTexture3D (LUT) failed: 0x{hr:X8}", true);

        var srvDesc = new D3D11Interop.D3D11ShaderResourceViewDesc
        {
            Format = D3D11Interop.DxgiFormatR16G16B16A16Float,
            ViewDimension = D3D11Interop.D3D11SrvDimensionTexture3D,
            MostDetailedMip = 0,
            MipLevels = 1,
        };
        hr = D3D11Interop.DeviceCreateShaderResourceView(device, tex3d, &srvDesc, out srv);
        if (hr < 0 || srv == 0)
            return Fail(path, mtime, len, $"CreateShaderResourceView (LUT) failed: 0x{hr:X8}", true);

        size = n;
        domainMin = lut.DomainMin;
        domainMax = lut.DomainMax;
        loadedPath = path;
        loadedMtimeTicks = mtime;
        loadedLength = len;
        Problem = null;
        outSrv = srv;
        outSize = size;
        outMin = domainMin;
        outMax = domainMax;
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
        D3D11Interop.SafeRelease(ref tex3d);
        size = 0;
        domainMin = Vector3.Zero;
        domainMax = Vector3.One;
        loadedPath = null;
        loadedMtimeTicks = 0;
        loadedLength = 0;
    }

    public void Dispose() => Clear();
}
