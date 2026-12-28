using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using InstantPose.Game;

namespace InstantPose.Graphics;

/// <summary>
/// Adds frames up on the GPU for the high-quality still: each picture turned to linear light (the effects pipeline's 2.2 power, so an unmoved
/// picture comes out as it went in) and added to a 32-bit float target, whose alpha counts them; then their average, encoded again, read back
/// at sixteen bits a channel. The state it changes is put back after each call, and it keeps no reference to the game's textures.
/// </summary>
internal sealed unsafe class StillAccumulator : IStillPile
{
    private const string Hlsl = """
Texture2D<float4> Source : register(t0);

float4 VS_Fullscreen(uint id : SV_VertexID) : SV_Position
{
    float2 uv = float2((id << 1) & 2, id & 2);
    return float4(uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
}

float4 PS_Add(float4 pos : SV_Position) : SV_Target
{
    float3 shown = saturate(Source.Load(int3(pos.xy, 0)).rgb);
    return float4(pow(shown, 2.2), 1.0);
}

float4 PS_Average(float4 pos : SV_Position) : SV_Target
{
    float4 sum = Source.Load(int3(pos.xy, 0));
    return float4(pow(saturate(sum.rgb / max(sum.a, 1.0)), 1.0 / 2.2), 1.0);
}
""";

    private const uint FormatRgba32Float = 2;
    private const uint FormatRgba16Unorm = 11;

    private nint device;
    private uint width, height, sourceFormat;
    private nint vs, psAdd, psAverage, blendAdd, blendOff, depthOff, raster;
    private nint sourceTex, sourceSrv, sumTex, sumRtv, sumSrv;

    public StillAccumulator(nint d3d11Device)
    {
        if (d3d11Device == 0)
            throw new ArgumentException("The D3D11 device is missing.", nameof(d3d11Device));
        D3D11Interop.AddRef(d3d11Device);
        device = d3d11Device;
    }

    public string? Stage(nint context, nint backbuffer, uint wantedWidth, uint wantedHeight, bool forEffects, out nint scene)
    {
        scene = 0;
        if (device == 0 || context == 0 || backbuffer == 0)
            return "the picture is gone.";
        D3D11Interop.Texture2DGetDesc(backbuffer, out var desc);
        if (desc.Width != wantedWidth || desc.Height != wantedHeight || desc.Width == 0 || desc.Height == 0)
            return "its size changed.";
        if (desc.SampleDesc.Count > 1)
            return "it is multisampled.";
        // The PNG encoder expects SDR. ReShade also uses a separate effect target
        // for X8 buffers, which cannot match the game's buffer at finish_effects.
        if (forEffects && D3D11Interop.NonSrgbColorFormat(desc.Format) is not
            (D3D11Interop.DxgiFormatR8G8B8A8Unorm or D3D11Interop.DxgiFormatB8G8R8A8Unorm))
            return "ReShade stills need the game's standard 8-bit SDR output (RGBA or BGRA).";
        if (sumTex == 0)
            Create(context, desc);
        else if (desc.Width != width || desc.Height != height || D3D11Interop.NonSrgbColorFormat(desc.Format) != sourceFormat)
            return "its format changed.";

        // CopyResource leaves bindings alone. The same texture receives the processed
        // scene from ReShade, so even at large window sizes we need no extra target.
        D3D11Interop.ContextCopyResource(context, sourceTex, backbuffer);
        scene = sourceTex;
        return null;
    }

    public void AddStaged(nint context)
    {
        var backup = D3D11StateBackup.Capture(context);
        try
        {
            Draw(context, sourceSrv, sumRtv, psAdd, blendAdd);
        }
        finally
        {
            backup.RestoreAndRelease(context);
        }
    }

    public StillPicture? Read(nint context, out string? problem)
    {
        problem = null;
        if (device == 0 || context == 0 || sumTex == 0)
        {
            problem = "no frame was taken.";
            return null;
        }
        nint tex = 0, rtv = 0, staging = 0;
        try
        {
            tex = Texture(FormatRgba16Unorm, D3D11Interop.D3D11UsageDefault, D3D11Interop.D3D11BindRenderTarget, 0);
            Check(D3D11Interop.DeviceCreateRenderTargetView(device, tex, null, out rtv), "CreateRenderTargetView (average)");
            staging = Texture(FormatRgba16Unorm, D3D11Interop.D3D11UsageStaging, 0, D3D11Interop.D3D11CpuAccessRead);

            var backup = D3D11StateBackup.Capture(context);
            try
            {
                Draw(context, sumSrv, rtv, psAverage, blendOff);
            }
            finally
            {
                backup.RestoreAndRelease(context);
            }
            D3D11Interop.ContextCopyResource(context, staging, tex);

            var pixels = new ushort[checked((int)(width * height * 4))];
            Check(D3D11Interop.ContextMap(context, staging, 0, D3D11Interop.D3D11MapRead, 0, out var mapped), "Map (average)");
            try
            {
                var row = width * 4 * sizeof(ushort);
                if (mapped.Data == 0 || mapped.RowPitch < row)
                {
                    problem = "the average couldn't be read.";
                    return null;
                }
                fixed (ushort* to = pixels)
                {
                    for (var y = 0u; y < height; y++)
                        Unsafe.CopyBlockUnaligned((byte*)to + (nint)y * (nint)row, (byte*)mapped.Data + (nint)y * (nint)mapped.RowPitch, row);
                }
            }
            finally
            {
                D3D11Interop.ContextUnmap(context, staging, 0);
            }
            return new StillPicture((int)width, (int)height, pixels);
        }
        finally
        {
            D3D11Interop.SafeRelease(ref rtv);
            D3D11Interop.SafeRelease(ref tex);
            D3D11Interop.SafeRelease(ref staging);
        }
    }

    // Anything made before a failure is let go by Dispose, which the capture calls when this throws.
    private void Create(nint context, in D3D11Interop.D3D11Texture2DDesc picture)
    {
        width = picture.Width;
        height = picture.Height;
        sourceFormat = D3D11Interop.NonSrgbColorFormat(picture.Format);

        var bytes = Compile("VS_Fullscreen", "vs_5_0");
        fixed (byte* code = bytes)
            Check(D3D11Interop.DeviceCreateVertexShader(device, (nint)code, (nuint)bytes.Length, 0, out vs), "CreateVertexShader");
        bytes = Compile("PS_Add", "ps_5_0");
        fixed (byte* code = bytes)
            Check(D3D11Interop.DeviceCreatePixelShader(device, (nint)code, (nuint)bytes.Length, 0, out psAdd), "CreatePixelShader (add)");
        bytes = Compile("PS_Average", "ps_5_0");
        fixed (byte* code = bytes)
            Check(D3D11Interop.DeviceCreatePixelShader(device, (nint)code, (nuint)bytes.Length, 0, out psAverage), "CreatePixelShader (average)");

        var blend = new D3D11Interop.D3D11BlendDesc
        {
            Rt0 = new D3D11Interop.D3D11RenderTargetBlendDesc
            {
                SrcBlend = D3D11Interop.D3D11BlendOne,
                DestBlend = D3D11Interop.D3D11BlendZero,
                BlendOp = 1,
                SrcBlendAlpha = D3D11Interop.D3D11BlendOne,
                DestBlendAlpha = D3D11Interop.D3D11BlendZero,
                BlendOpAlpha = 1,
                RenderTargetWriteMask = 0x0F,
            },
        };
        Check(D3D11Interop.DeviceCreateBlendState(device, blend, out blendOff), "CreateBlendState (off)");
        blend.Rt0.BlendEnable = 1;
        blend.Rt0.DestBlend = D3D11Interop.D3D11BlendOne;
        blend.Rt0.DestBlendAlpha = D3D11Interop.D3D11BlendOne;
        Check(D3D11Interop.DeviceCreateBlendState(device, blend, out blendAdd), "CreateBlendState (add)");

        var keep = new D3D11Interop.D3D11DepthStencilOpDesc { StencilFailOp = 1, StencilDepthFailOp = 1, StencilPassOp = 1, StencilFunc = 8 };
        Check(D3D11Interop.DeviceCreateDepthStencilState(device, new D3D11Interop.D3D11DepthStencilDesc { DepthFunc = 8, FrontFace = keep, BackFace = keep }, out depthOff),
            "CreateDepthStencilState");
        Check(D3D11Interop.DeviceCreateRasterizerState(device, new D3D11Interop.D3D11RasterizerDesc
        {
            FillMode = D3D11Interop.D3D11FillSolid, CullMode = D3D11Interop.D3D11CullNone, DepthClipEnable = 1,
        }, out raster), "CreateRasterizerState");

        sourceTex = Texture(sourceFormat, D3D11Interop.D3D11UsageDefault, D3D11Interop.D3D11BindShaderResource, 0);
        Check(D3D11Interop.DeviceCreateShaderResourceView(device, sourceTex, null, out sourceSrv), "CreateShaderResourceView (picture)");
        var sum = Texture(FormatRgba32Float, D3D11Interop.D3D11UsageDefault, D3D11Interop.D3D11BindRenderTarget | D3D11Interop.D3D11BindShaderResource, 0);
        try
        {
            Check(D3D11Interop.DeviceCreateRenderTargetView(device, sum, null, out sumRtv), "CreateRenderTargetView (sum)");
            Check(D3D11Interop.DeviceCreateShaderResourceView(device, sum, null, out sumSrv), "CreateShaderResourceView (sum)");
        }
        catch
        {
            D3D11Interop.SafeRelease(ref sum);
            throw;
        }
        var nothing = stackalloc float[4] { 0, 0, 0, 0 };
        D3D11Interop.ContextClearRenderTargetView(context, sumRtv, nothing);
        // Last: its presence says everything above is there.
        sumTex = sum;
    }

    private void Draw(nint context, nint source, nint target, nint shader, nint blend)
    {
        var viewport = new D3D11Interop.D3D11Viewport { Width = width, Height = height, MaxDepth = 1f };
        var factor = stackalloc float[4] { 0, 0, 0, 0 };
        nint none = 0;
        D3D11Interop.ContextIASetInputLayout(context, 0);
        D3D11Interop.ContextIASetPrimitiveTopology(context, D3D11Interop.D3D11PrimitiveTopologyTriangleList);
        D3D11Interop.ContextVSSetShader(context, vs, null, 0);
        D3D11Interop.ContextGSSetShader(context, 0, null, 0);
        D3D11Interop.ContextHSSetShader(context, 0, null, 0);
        D3D11Interop.ContextDSSetShader(context, 0, null, 0);
        D3D11Interop.ContextPSSetShader(context, shader, null, 0);
        D3D11Interop.ContextOMSetBlendState(context, blend, factor, 0xFFFFFFFFu);
        D3D11Interop.ContextOMSetDepthStencilState(context, depthOff, 0);
        D3D11Interop.ContextRSSetState(context, raster);
        D3D11Interop.ContextRSSetScissorRects(context, 0, null);
        D3D11Interop.ContextRSSetViewports(context, 1, &viewport);
        D3D11Interop.ContextOMSetRenderTargets(context, 1, &target, 0);
        D3D11Interop.ContextPSSetShaderResources(context, 0, 1, &source);
        D3D11Interop.ContextDraw(context, 3, 0);
        D3D11Interop.ContextPSSetShaderResources(context, 0, 1, &none);
    }

    private nint Texture(uint format, uint usage, uint bind, uint cpu)
    {
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = width,
            Height = height,
            MipLevels = 1,
            ArraySize = 1,
            Format = format,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1 },
            Usage = usage,
            BindFlags = bind,
            CpuAccessFlags = cpu,
        };
        Check(D3D11Interop.DeviceCreateTexture2D(device, desc, null, out var tex), $"CreateTexture2D (format {format})");
        return tex;
    }

    private static byte[] Compile(string entry, string target)
    {
        var source = Encoding.ASCII.GetBytes(Hlsl);
        nint code = 0, errors = 0;
        try
        {
            int hr;
            fixed (byte* text = source)
                hr = D3D11Interop.D3DCompile((nint)text, (nuint)source.Length, "InstantPoseStill.hlsl", 0, 0, entry, target, 0, 0, out code, out errors);
            if (hr < 0 || code == 0)
                throw new InvalidOperationException(
                    $"{entry} didn't compile (0x{hr:X8}): {(errors == 0 ? "" : Marshal.PtrToStringAnsi(D3D11Interop.BlobGetBufferPointer(errors)))}");
            return new ReadOnlySpan<byte>((void*)D3D11Interop.BlobGetBufferPointer(code), checked((int)D3D11Interop.BlobGetBufferSize(code))).ToArray();
        }
        finally
        {
            D3D11Interop.SafeRelease(ref code);
            D3D11Interop.SafeRelease(ref errors);
        }
    }

    private static void Check(int result, string what)
    {
        if (result < 0)
            throw new InvalidOperationException($"{what} failed: 0x{result:X8}");
    }

    public void Dispose()
    {
        D3D11Interop.SafeRelease(ref sourceSrv);
        D3D11Interop.SafeRelease(ref sourceTex);
        D3D11Interop.SafeRelease(ref sumSrv);
        D3D11Interop.SafeRelease(ref sumRtv);
        D3D11Interop.SafeRelease(ref sumTex);
        D3D11Interop.SafeRelease(ref raster);
        D3D11Interop.SafeRelease(ref depthOff);
        D3D11Interop.SafeRelease(ref blendAdd);
        D3D11Interop.SafeRelease(ref blendOff);
        D3D11Interop.SafeRelease(ref psAverage);
        D3D11Interop.SafeRelease(ref psAdd);
        D3D11Interop.SafeRelease(ref vs);
        D3D11Interop.SafeRelease(ref device);
    }
}
