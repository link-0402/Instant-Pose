using System.Runtime.InteropServices;
using System.Text;

namespace InstantPose.Graphics;

/// <summary>
/// The device objects a pass or the pipeline makes once and keeps (shaders, constant buffer, states), made between
/// <see cref="Start"/> and <see cref="Finish"/> and released together. A failure releases what was made and stays reported. A
/// failed compile isn't tried again (the source is a constant, so it would fail the same way on the render thread), a failed
/// device call is after <see cref="RetryFrames"/>. Nothing handed out may be used unless <see cref="Ready"/>.
/// </summary>
internal sealed unsafe class PassObjects(string source, string sourceName) : IDisposable
{
    public const int RetryFrames = 120;

    private readonly List<nint> made = [];
    private string? problem;
    private bool compileFailed;
    private int wait;

    /// <summary>Held from <see cref="Start"/> to <see cref="Dispose"/>.</summary>
    public nint Device { get; private set; }

    public bool Ready { get; private set; }

    /// <summary>Asked each frame: true when the objects have to be made now.</summary>
    public bool Start(nint device)
    {
        if (Ready || compileFailed || wait > 0 && --wait > 0)
            return false;
        // What an attempt left that never got to Finish.
        Release();
        problem = null;
        if (Device == 0)
        {
            D3D11Interop.AddRef(device);
            Device = device;
        }
        return true;
    }

    /// <summary>The first failure since <see cref="Start"/>, or null when everything was made.</summary>
    public string? Finish()
    {
        Ready = problem == null;
        if (!Ready)
        {
            Release();
            wait = RetryFrames;
        }
        return problem;
    }

    public nint VertexShader(string entry)
    {
        var blob = Compile(entry, "vs_5_0");
        if (blob == 0)
            return 0;
        var hr = D3D11Interop.DeviceCreateVertexShader(
            Device, D3D11Interop.BlobGetBufferPointer(blob), D3D11Interop.BlobGetBufferSize(blob), 0, out var shader);
        D3D11Interop.SafeRelease(ref blob);
        return Keep(hr, shader, $"CreateVertexShader ({entry})");
    }

    public nint PixelShader(string entry)
    {
        var blob = Compile(entry, "ps_5_0");
        if (blob == 0)
            return 0;
        var hr = D3D11Interop.DeviceCreatePixelShader(
            Device, D3D11Interop.BlobGetBufferPointer(blob), D3D11Interop.BlobGetBufferSize(blob), 0, out var shader);
        D3D11Interop.SafeRelease(ref blob);
        return Keep(hr, shader, $"CreatePixelShader ({entry})");
    }

    public nint ConstantBuffer<T>(string label) where T : unmanaged
    {
        var desc = new D3D11Interop.D3D11BufferDesc
        {
            ByteWidth = (uint)sizeof(T),
            Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindConstantBuffer,
        };
        return Keep(D3D11Interop.DeviceCreateBuffer(Device, desc, null, out var buffer), buffer, $"CreateBuffer ({label})");
    }

    /// <summary>Takes over what a device call made, or notes its failure.</summary>
    public nint Keep(int hr, nint item, string call)
    {
        if (item != 0)
            made.Add(item);
        if (hr < 0)
            problem ??= $"{call} failed: 0x{hr:X8}";
        return item;
    }

    public void Dispose()
    {
        Release();
        Ready = false;
        var device = Device;
        D3D11Interop.SafeRelease(ref device);
        Device = 0;
    }

    private void Release()
    {
        foreach (var item in made)
        {
            var released = item;
            D3D11Interop.SafeRelease(ref released);
        }
        made.Clear();
    }

    private nint Compile(string entry, string target)
    {
        if (problem != null)
            return 0;
        var bytes = Encoding.UTF8.GetBytes(source);
        int hr;
        nint blob, errors;
        fixed (byte* text = bytes)
            hr = D3D11Interop.D3DCompile((nint)text, (nuint)bytes.Length, sourceName, 0, 0, entry, target, 0, 0, out blob, out errors);
        if (hr < 0 || blob == 0)
        {
            var message = errors != 0
                ? Marshal.PtrToStringAnsi(D3D11Interop.BlobGetBufferPointer(errors), (int)D3D11Interop.BlobGetBufferSize(errors))
                : $"HRESULT 0x{hr:X8}";
            problem = $"D3DCompile ({entry}/{target}) failed: {message?.Trim()}";
            compileFailed = true;
            D3D11Interop.SafeRelease(ref blob);
        }
        D3D11Interop.SafeRelease(ref errors);
        return blob;
    }
}

/// <summary>A texture a pass draws into and reads back, with its two views.</summary>
internal unsafe struct RenderTarget
{
    public nint Tex, Rtv, Srv;

    /// <summary>Makes it anew. Null, or what failed; what was made before the failure stays until <see cref="Release"/>.</summary>
    /// <param name="viewLabel">What the views' failures name, when it isn't <paramref name="label"/>.</param>
    public string? Create(nint device, uint width, uint height, uint format, string label, string? viewLabel = null)
    {
        Release();
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = width,
            Height = height,
            MipLevels = 1,
            ArraySize = 1,
            Format = format,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindRenderTarget | D3D11Interop.D3D11BindShaderResource,
        };
        var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, null, out Tex);
        if (hr < 0)
            return $"CreateTexture2D ({label}) failed: 0x{hr:X8}";

        var rtvDesc = new D3D11Interop.D3D11RenderTargetViewDesc
        {
            Format = format,
            ViewDimension = D3D11Interop.D3D11RtvDimensionTexture2D,
        };
        hr = D3D11Interop.DeviceCreateRenderTargetView(device, Tex, &rtvDesc, out Rtv);
        if (hr < 0)
            return $"CreateRenderTargetView ({viewLabel ?? label}) failed: 0x{hr:X8}";

        var srvDesc = new D3D11Interop.D3D11ShaderResourceViewDesc
        {
            Format = format,
            ViewDimension = D3D11Interop.D3D11SrvDimensionTexture2D,
            MostDetailedMip = 0,
            MipLevels = 1,
        };
        hr = D3D11Interop.DeviceCreateShaderResourceView(device, Tex, &srvDesc, out Srv);
        return hr < 0 ? $"CreateShaderResourceView ({viewLabel ?? label}) failed: 0x{hr:X8}" : null;
    }

    public void Release()
    {
        D3D11Interop.SafeRelease(ref Srv);
        D3D11Interop.SafeRelease(ref Rtv);
        D3D11Interop.SafeRelease(ref Tex);
    }
}
