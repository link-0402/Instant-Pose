using System.Runtime.InteropServices;
using System.Text;
using InstantPose.Game;

namespace InstantPose.Graphics;

/// <summary>
/// Manages D3D11 compiled shaders, half-resolution ping-pong render targets, cached backbuffer/depth views,
/// and state-safe 4-pass execution for volumetric god rays. Compiled into both InstantPose and InstantPose.Tests.
/// </summary>
internal sealed unsafe class GodRayRenderer : IDisposable
{
    private nint device;
    private bool disposed;

    // Compiled shaders and static pipeline states
    private bool compiled;
    private nint vs;
    private nint psBright;
    private nint psBlur1;
    private nint psBlur2;
    private nint psCombine;
    private nint cbuffer;
    private nint samplerLinear;
    private nint samplerPoint;
    private nint blendOpaque;
    private nint depthDisabled;
    private nint rasterNone;

    // Sized intermediate targets
    private uint targetWidth;
    private uint targetHeight;
    private uint targetColorFormat;
    private nint colorCopyTex;
    private nint colorCopySrv;
    private nint brightTex;
    private nint brightRtv;
    private nint brightSrv;
    private nint raysTempTex;
    private nint raysTempRtv;
    private nint raysTempSrv;
    private nint raysTex;
    private nint raysRtv;
    private nint raysSrv;

    // Cached view bindings for FFXIV's active backbuffer and depth stencil
    private nint cachedBackbufferTex;
    private uint cachedBackbufferWidth;
    private uint cachedBackbufferHeight;
    private uint cachedBackbufferFormat;
    private nint cachedBackbufferRtv;

    private nint cachedDepthTex;
    private nint cachedDepthSrv;

    public GodRayRenderer(nint d3d11Device)
    {
        if (d3d11Device == 0)
            throw new ArgumentException("D3D11 device pointer is zero.", nameof(d3d11Device));
        D3D11Interop.AddRef(d3d11Device);
        device = d3d11Device;
    }

    public string? Problem { get; private set; }
    public uint Width => targetWidth;
    public uint Height => targetHeight;
    public bool LastRenderHadDepth { get; private set; }
    public uint LastBackbufferFormat { get; private set; }
    public uint LastBackbufferBindFlags { get; private set; }
    public uint LastBackbufferSamples { get; private set; }
    public uint LastDepthFormat { get; private set; }
    public uint LastDepthWidth { get; private set; }
    public uint LastDepthHeight { get; private set; }
    public uint LastDepthBindFlags { get; private set; }

    public bool EnsureCompiled()
    {
        if (disposed || device == 0)
            return false;
        if (compiled)
            return true;

        Problem = null;
        if (!CompileVertexShader("VS_Fullscreen", out vs))
            return false;
        if (!CompilePixelShader("PS_BrightPass", out psBright))
            return false;
        if (!CompilePixelShader("PS_RadialBlur1", out psBlur1))
            return false;
        if (!CompilePixelShader("PS_RadialBlur2", out psBlur2))
            return false;
        if (!CompilePixelShader("PS_Combine", out psCombine))
            return false;

        var cbDesc = new D3D11Interop.D3D11BufferDesc
        {
            ByteWidth = (uint)Marshal.SizeOf<GodRayFrameParams>(),
            Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindConstantBuffer,
        };
        var hr = D3D11Interop.DeviceCreateBuffer(device, cbDesc, null, out cbuffer);
        if (hr < 0)
            return Fail($"CreateBuffer (cbuffer) failed: 0x{hr:X8}");

        var linDesc = new D3D11Interop.D3D11SamplerDesc
        {
            Filter = D3D11Interop.D3D11FilterMinMagMipLinear,
            AddressU = D3D11Interop.D3D11TextureAddressClamp,
            AddressV = D3D11Interop.D3D11TextureAddressClamp,
            AddressW = D3D11Interop.D3D11TextureAddressClamp,
            MaxAnisotropy = 1,
            ComparisonFunc = D3D11Interop.D3D11ComparisonNever,
            MaxLOD = float.MaxValue,
        };
        hr = D3D11Interop.DeviceCreateSamplerState(device, linDesc, out samplerLinear);
        if (hr < 0)
            return Fail($"CreateSamplerState (linear) failed: 0x{hr:X8}");

        var ptDesc = linDesc;
        ptDesc.Filter = D3D11Interop.D3D11FilterMinMagMipPoint;
        hr = D3D11Interop.DeviceCreateSamplerState(device, ptDesc, out samplerPoint);
        if (hr < 0)
            return Fail($"CreateSamplerState (point) failed: 0x{hr:X8}");

        var blendDesc = new D3D11Interop.D3D11BlendDesc
        {
            Rt0 = new D3D11Interop.D3D11RenderTargetBlendDesc
            {
                BlendEnable = 0,
                SrcBlend = 2,
                DestBlend = 1,
                BlendOp = 1,
                SrcBlendAlpha = 2,
                DestBlendAlpha = 1,
                BlendOpAlpha = 1,
                RenderTargetWriteMask = 0x0F,
            },
        };
        hr = D3D11Interop.DeviceCreateBlendState(device, blendDesc, out blendOpaque);
        if (hr < 0)
            return Fail($"CreateBlendState failed: 0x{hr:X8}");

        var dsDesc = new D3D11Interop.D3D11DepthStencilDesc
        {
            DepthEnable = 0,
            DepthWriteMask = 0,
            DepthFunc = 8,
            StencilEnable = 0,
            StencilReadMask = 0xFF,
            StencilWriteMask = 0xFF,
            FrontFace = new D3D11Interop.D3D11DepthStencilOpDesc { StencilFailOp = 1, StencilDepthFailOp = 1, StencilPassOp = 1, StencilFunc = 8 },
            BackFace = new D3D11Interop.D3D11DepthStencilOpDesc { StencilFailOp = 1, StencilDepthFailOp = 1, StencilPassOp = 1, StencilFunc = 8 },
        };
        hr = D3D11Interop.DeviceCreateDepthStencilState(device, dsDesc, out depthDisabled);
        if (hr < 0)
            return Fail($"CreateDepthStencilState failed: 0x{hr:X8}");

        var rsDesc = new D3D11Interop.D3D11RasterizerDesc
        {
            FillMode = D3D11Interop.D3D11FillSolid,
            CullMode = D3D11Interop.D3D11CullNone,
            DepthClipEnable = 1,
        };
        hr = D3D11Interop.DeviceCreateRasterizerState(device, rsDesc, out rasterNone);
        if (hr < 0)
            return Fail($"CreateRasterizerState failed: 0x{hr:X8}");

        compiled = true;
        return true;
    }

    public bool Render(nint context, nint backbufferTex, nint depthTex, in GodRayFrameParams frameParams)
    {
        if (disposed || device == 0 || context == 0 || backbufferTex == 0)
            return false;
        if (!EnsureCompiled())
            return false;

        D3D11Interop.Texture2DGetDesc(backbufferTex, out var bbDesc);
        LastBackbufferFormat = bbDesc.Format;
        LastBackbufferBindFlags = bbDesc.BindFlags;
        LastBackbufferSamples = bbDesc.SampleDesc.Count;
        if (bbDesc.Width < 16 || bbDesc.Height < 16 || bbDesc.SampleDesc.Count > 1)
            return false;

        var copyFormat = D3D11Interop.NonSrgbColorFormat(bbDesc.Format);
        var rtvFormat = D3D11Interop.NonSrgbColorFormat(bbDesc.Format);
        if (!EnsureTargets(bbDesc.Width, bbDesc.Height, copyFormat))
            return false;
        if (!EnsureBackbufferRtv(backbufferTex, bbDesc.Width, bbDesc.Height, rtvFormat))
            return false;

        var depthSrv = EnsureDepthSrv(depthTex);
        LastRenderHadDepth = depthSrv != 0;

        var effective = frameParams;
        if (depthSrv == 0)
            effective.Flags &= ~(uint)GodRayFlags.HasDepth;

        var backup = D3D11StateBackup.Capture(context);
        try
        {
            // Unbind OM targets before copying the backbuffer or binding depth as an SRV.
            D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
            D3D11Interop.ContextCopyResource(context, colorCopyTex, backbufferTex);

            D3D11Interop.ContextUpdateSubresource(context, cbuffer, 0, 0, (nint)(&effective), 0, 0);

            var cb = cbuffer;
            var samplers = stackalloc nint[2];
            samplers[0] = samplerLinear;
            samplers[1] = samplerPoint;
            var blendFactor = stackalloc float[4];
            blendFactor[0] = 0f;
            blendFactor[1] = 0f;
            blendFactor[2] = 0f;
            blendFactor[3] = 0f;

            D3D11Interop.ContextIASetInputLayout(context, 0);
            D3D11Interop.ContextIASetPrimitiveTopology(context, D3D11Interop.D3D11PrimitiveTopologyTriangleList);
            D3D11Interop.ContextVSSetShader(context, vs, null, 0);
            D3D11Interop.ContextGSSetShader(context, 0, null, 0);
            D3D11Interop.ContextHSSetShader(context, 0, null, 0);
            D3D11Interop.ContextDSSetShader(context, 0, null, 0);
            D3D11Interop.ContextPSSetConstantBuffers(context, 0, 1, &cb);
            D3D11Interop.ContextPSSetSamplers(context, 0, 2, samplers);
            D3D11Interop.ContextOMSetBlendState(context, blendOpaque, blendFactor, 0xFFFFFFFFu);
            D3D11Interop.ContextOMSetDepthStencilState(context, depthDisabled, 0);
            D3D11Interop.ContextRSSetState(context, rasterNone);
            D3D11Interop.ContextRSSetScissorRects(context, 0, null);

            var halfW = Math.Max(1u, bbDesc.Width / 2u);
            var halfH = Math.Max(1u, bbDesc.Height / 2u);
            var halfVp = new D3D11Interop.D3D11Viewport { Width = halfW, Height = halfH, MaxDepth = 1f };
            var fullVp = new D3D11Interop.D3D11Viewport { Width = bbDesc.Width, Height = bbDesc.Height, MaxDepth = 1f };
            var srvs = stackalloc nint[3];
            var nullSrvs = stackalloc nint[3];
            nullSrvs[0] = 0;
            nullSrvs[1] = 0;
            nullSrvs[2] = 0;

            // Pass 1: Bright pass (half-res)
            D3D11Interop.ContextRSSetViewports(context, 1, &halfVp);
            var rt = brightRtv;
            D3D11Interop.ContextOMSetRenderTargets(context, 1, &rt, 0);
            srvs[0] = colorCopySrv;
            srvs[1] = depthSrv;
            srvs[2] = 0;
            D3D11Interop.ContextPSSetShaderResources(context, 0, 3, srvs);
            D3D11Interop.ContextPSSetShader(context, psBright, null, 0);
            D3D11Interop.ContextDraw(context, 3, 0);

            // Pass 2: Radial blur 1 (half-res)
            D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
            D3D11Interop.ContextPSSetShaderResources(context, 0, 3, nullSrvs);
            rt = raysTempRtv;
            D3D11Interop.ContextOMSetRenderTargets(context, 1, &rt, 0);
            srvs[0] = brightSrv;
            srvs[1] = 0;
            srvs[2] = 0;
            D3D11Interop.ContextPSSetShaderResources(context, 0, 3, srvs);
            D3D11Interop.ContextPSSetShader(context, psBlur1, null, 0);
            D3D11Interop.ContextDraw(context, 3, 0);

            // Pass 3: Radial blur 2 (half-res)
            D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
            D3D11Interop.ContextPSSetShaderResources(context, 0, 3, nullSrvs);
            rt = raysRtv;
            D3D11Interop.ContextOMSetRenderTargets(context, 1, &rt, 0);
            srvs[0] = raysTempSrv;
            D3D11Interop.ContextPSSetShaderResources(context, 0, 3, srvs);
            D3D11Interop.ContextPSSetShader(context, psBlur2, null, 0);
            D3D11Interop.ContextDraw(context, 3, 0);

            // Pass 4: Bilateral upsample + combine onto backbuffer (full-res)
            D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
            D3D11Interop.ContextPSSetShaderResources(context, 0, 3, nullSrvs);
            D3D11Interop.ContextRSSetViewports(context, 1, &fullVp);
            rt = cachedBackbufferRtv;
            D3D11Interop.ContextOMSetRenderTargets(context, 1, &rt, 0);
            srvs[0] = colorCopySrv;
            srvs[1] = depthSrv;
            srvs[2] = effective.DebugView == (uint)GodRayDebugView.BrightMask ? brightSrv : raysSrv;
            D3D11Interop.ContextPSSetShaderResources(context, 0, 3, srvs);
            D3D11Interop.ContextPSSetShader(context, psCombine, null, 0);
            D3D11Interop.ContextDraw(context, 3, 0);

            D3D11Interop.ContextPSSetShaderResources(context, 0, 3, nullSrvs);
            return true;
        }
        finally
        {
            backup.RestoreAndRelease(context);
        }
    }

    public void ReleaseTargets()
    {
        D3D11Interop.SafeRelease(ref cachedBackbufferRtv);
        cachedBackbufferTex = 0;
        cachedBackbufferWidth = 0;
        cachedBackbufferHeight = 0;
        cachedBackbufferFormat = 0;

        D3D11Interop.SafeRelease(ref cachedDepthSrv);
        cachedDepthTex = 0;

        D3D11Interop.SafeRelease(ref colorCopySrv);
        D3D11Interop.SafeRelease(ref colorCopyTex);
        D3D11Interop.SafeRelease(ref brightSrv);
        D3D11Interop.SafeRelease(ref brightRtv);
        D3D11Interop.SafeRelease(ref brightTex);
        D3D11Interop.SafeRelease(ref raysTempSrv);
        D3D11Interop.SafeRelease(ref raysTempRtv);
        D3D11Interop.SafeRelease(ref raysTempTex);
        D3D11Interop.SafeRelease(ref raysSrv);
        D3D11Interop.SafeRelease(ref raysRtv);
        D3D11Interop.SafeRelease(ref raysTex);

        targetWidth = 0;
        targetHeight = 0;
        targetColorFormat = 0;
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        ReleaseTargets();
        D3D11Interop.SafeRelease(ref vs);
        D3D11Interop.SafeRelease(ref psBright);
        D3D11Interop.SafeRelease(ref psBlur1);
        D3D11Interop.SafeRelease(ref psBlur2);
        D3D11Interop.SafeRelease(ref psCombine);
        D3D11Interop.SafeRelease(ref cbuffer);
        D3D11Interop.SafeRelease(ref samplerLinear);
        D3D11Interop.SafeRelease(ref samplerPoint);
        D3D11Interop.SafeRelease(ref blendOpaque);
        D3D11Interop.SafeRelease(ref depthDisabled);
        D3D11Interop.SafeRelease(ref rasterNone);
        compiled = false;
        D3D11Interop.SafeRelease(ref device);
    }

    private bool EnsureTargets(uint width, uint height, uint colorFormat)
    {
        if (targetWidth == width && targetHeight == height && targetColorFormat == colorFormat && colorCopyTex != 0 && raysSrv != 0)
            return true;

        ReleaseTargets();
        var srvFormat = D3D11Interop.NonTypelessColorFormat(colorFormat);
        if (!CreateColorCopy(width, height, srvFormat))
            return false;

        var halfW = Math.Max(1u, width / 2u);
        var halfH = Math.Max(1u, height / 2u);
        if (!CreateHalfResTarget(halfW, halfH, out brightTex, out brightRtv, out brightSrv))
            return false;
        if (!CreateHalfResTarget(halfW, halfH, out raysTempTex, out raysTempRtv, out raysTempSrv))
            return false;
        if (!CreateHalfResTarget(halfW, halfH, out raysTex, out raysRtv, out raysSrv))
            return false;

        targetWidth = width;
        targetHeight = height;
        targetColorFormat = colorFormat;
        return true;
    }

    private bool CreateColorCopy(uint width, uint height, uint format)
    {
        var desc = new D3D11Interop.D3D11Texture2DDesc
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
        var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, null, out colorCopyTex);
        if (hr < 0)
            return Fail($"CreateTexture2D (ColorCopy) failed: 0x{hr:X8}");

        var srvDesc = new D3D11Interop.D3D11ShaderResourceViewDesc
        {
            Format = format,
            ViewDimension = D3D11Interop.D3D11SrvDimensionTexture2D,
            MostDetailedMip = 0,
            MipLevels = 1,
        };
        hr = D3D11Interop.DeviceCreateShaderResourceView(device, colorCopyTex, &srvDesc, out colorCopySrv);
        if (hr < 0)
            return Fail($"CreateShaderResourceView (ColorCopy) failed: 0x{hr:X8}");

        return true;
    }

    private bool CreateHalfResTarget(uint width, uint height, out nint tex, out nint rtv, out nint srv)
    {
        tex = 0;
        rtv = 0;
        srv = 0;
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = width,
            Height = height,
            MipLevels = 1,
            ArraySize = 1,
            Format = D3D11Interop.DxgiFormatR16G16B16A16Float,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindRenderTarget | D3D11Interop.D3D11BindShaderResource,
        };
        var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, null, out tex);
        if (hr < 0)
            return Fail($"CreateTexture2D (RGBA16F) failed: 0x{hr:X8}");

        var rtvDesc = new D3D11Interop.D3D11RenderTargetViewDesc
        {
            Format = D3D11Interop.DxgiFormatR16G16B16A16Float,
            ViewDimension = D3D11Interop.D3D11RtvDimensionTexture2D,
        };
        hr = D3D11Interop.DeviceCreateRenderTargetView(device, tex, &rtvDesc, out rtv);
        if (hr < 0)
            return Fail($"CreateRenderTargetView (RGBA16F) failed: 0x{hr:X8}");

        var srvDesc = new D3D11Interop.D3D11ShaderResourceViewDesc
        {
            Format = D3D11Interop.DxgiFormatR16G16B16A16Float,
            ViewDimension = D3D11Interop.D3D11SrvDimensionTexture2D,
            MostDetailedMip = 0,
            MipLevels = 1,
        };
        hr = D3D11Interop.DeviceCreateShaderResourceView(device, tex, &srvDesc, out srv);
        if (hr < 0)
            return Fail($"CreateShaderResourceView (RGBA16F) failed: 0x{hr:X8}");

        return true;
    }

    private bool EnsureBackbufferRtv(nint backbufferTex, uint width, uint height, uint format)
    {
        if (cachedBackbufferTex == backbufferTex &&
            cachedBackbufferWidth == width &&
            cachedBackbufferHeight == height &&
            cachedBackbufferFormat == format &&
            cachedBackbufferRtv != 0)
            return true;

        D3D11Interop.SafeRelease(ref cachedBackbufferRtv);
        cachedBackbufferTex = 0;

        var rtvDesc = new D3D11Interop.D3D11RenderTargetViewDesc
        {
            Format = format,
            ViewDimension = D3D11Interop.D3D11RtvDimensionTexture2D,
        };
        var hr = D3D11Interop.DeviceCreateRenderTargetView(device, backbufferTex, &rtvDesc, out cachedBackbufferRtv);
        if (hr < 0)
            return Fail($"CreateRenderTargetView (backbuffer) failed: 0x{hr:X8}");

        cachedBackbufferTex = backbufferTex;
        cachedBackbufferWidth = width;
        cachedBackbufferHeight = height;
        cachedBackbufferFormat = format;
        return true;
    }

    private nint EnsureDepthSrv(nint depthTex)
    {
        if (depthTex == 0)
        {
            if (cachedDepthSrv != 0)
            {
                D3D11Interop.SafeRelease(ref cachedDepthSrv);
                cachedDepthTex = 0;
            }
            return 0;
        }

        if (cachedDepthTex == depthTex && cachedDepthSrv != 0)
            return cachedDepthSrv;

        D3D11Interop.SafeRelease(ref cachedDepthSrv);
        cachedDepthTex = 0;

        D3D11Interop.Texture2DGetDesc(depthTex, out var desc);
        LastDepthFormat = desc.Format;
        LastDepthWidth = desc.Width;
        LastDepthHeight = desc.Height;
        LastDepthBindFlags = desc.BindFlags;
        if ((desc.BindFlags & D3D11Interop.D3D11BindShaderResource) == 0 || desc.SampleDesc.Count > 1)
            return 0;

        var srvFmt = D3D11Interop.DepthSrvFormat(desc.Format);
        if (srvFmt == D3D11Interop.DxgiFormatUnknown)
            return 0;

        var srvDesc = new D3D11Interop.D3D11ShaderResourceViewDesc
        {
            Format = srvFmt,
            ViewDimension = D3D11Interop.D3D11SrvDimensionTexture2D,
            MostDetailedMip = 0,
            MipLevels = 1,
        };
        var hr = D3D11Interop.DeviceCreateShaderResourceView(device, depthTex, &srvDesc, out cachedDepthSrv);
        if (hr < 0)
        {
            cachedDepthSrv = 0;
            return 0;
        }

        cachedDepthTex = depthTex;
        return cachedDepthSrv;
    }

    private bool CompileVertexShader(string entry, out nint shader)
    {
        shader = 0;
        if (!CompileShader(entry, "vs_5_0", out var blob))
            return false;
        try
        {
            var hr = D3D11Interop.DeviceCreateVertexShader(
                device, D3D11Interop.BlobGetBufferPointer(blob), D3D11Interop.BlobGetBufferSize(blob), 0, out shader);
            return hr >= 0 || Fail($"CreateVertexShader ({entry}) failed: 0x{hr:X8}");
        }
        finally
        {
            D3D11Interop.SafeRelease(ref blob);
        }
    }

    private bool CompilePixelShader(string entry, out nint shader)
    {
        shader = 0;
        if (!CompileShader(entry, "ps_5_0", out var blob))
            return false;
        try
        {
            var hr = D3D11Interop.DeviceCreatePixelShader(
                device, D3D11Interop.BlobGetBufferPointer(blob), D3D11Interop.BlobGetBufferSize(blob), 0, out shader);
            return hr >= 0 || Fail($"CreatePixelShader ({entry}) failed: 0x{hr:X8}");
        }
        finally
        {
            D3D11Interop.SafeRelease(ref blob);
        }
    }

    private bool CompileShader(string entry, string target, out nint blob)
    {
        blob = 0;
        var bytes = Encoding.UTF8.GetBytes(GodRayShaderSource.Hlsl);
        nint errBlob = 0;
        try
        {
            int hr;
            fixed (byte* pSrc = bytes)
                hr = D3D11Interop.D3DCompile((nint)pSrc, (nuint)bytes.Length, "InstantPoseGodRays.hlsl", 0, 0, entry, target, 0, 0, out blob, out errBlob);

            if (hr >= 0 && blob != 0)
                return true;

            var msg = errBlob != 0
                ? Marshal.PtrToStringAnsi(D3D11Interop.BlobGetBufferPointer(errBlob), (int)D3D11Interop.BlobGetBufferSize(errBlob))
                : $"HRESULT 0x{hr:X8}";
            return Fail($"D3DCompile ({entry}/{target}) failed: {msg?.Trim()}");
        }
        finally
        {
            D3D11Interop.SafeRelease(ref errBlob);
        }
    }

    private bool Fail(string message)
    {
        Problem = message;
        return false;
    }
}
