using System.Text;

namespace InstantPose.Graphics;

/// <summary>
/// Shared linear <c>RGBA16F</c> Pre-UI D3D11 rendering pipeline: captures the active backbuffer once, converts <c>sRGB -&gt; Linear</c>,
/// runs enabled <see cref="IPostFxPass"/> stages in deterministic order across ping-pong targets, and encodes <c>Linear -&gt; sRGB</c>
/// back onto the swapchain backbuffer inside a single <see cref="D3D11StateBackup"/> block.
/// </summary>
internal sealed unsafe class PostFxPipeline : IDisposable
{
    private const string CommonHlsl = """
Texture2D<float4> InputTex : register(t0);
Texture2D<float4> OrigTex  : register(t1);
SamplerState LinearClamp : register(s0);
SamplerState PointClamp  : register(s1);

struct VSOut
{
    float4 Pos : SV_Position;
    float2 Uv  : TEXCOORD0;
};

VSOut VS_Fullscreen(uint id : SV_VertexID)
{
    VSOut o;
    o.Uv  = float2((id << 1) & 2, id & 2);
    o.Pos = float4(o.Uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
    return o;
}

float4 PS_SrgbToLinear(VSOut i) : SV_Target
{
    float4 s = InputTex.SampleLevel(PointClamp, i.Uv, 0);
    return float4(pow(max(s.rgb, 0.0), 2.2), s.a);
}

float4 PS_LinearToSrgb(VSOut i) : SV_Target
{
    float4 lin = InputTex.SampleLevel(PointClamp, i.Uv, 0);
    float origAlpha = OrigTex.SampleLevel(PointClamp, i.Uv, 0).a;
    float3 rgb = saturate(pow(max(lin.rgb, 0.0), 1.0 / 2.2));
    return float4(rgb, origAlpha);
}
""";

    private readonly List<IPostFxPass> passes = [];
    private nint device;
    private bool disposed;

    // Shared static pipeline objects
    private bool compiled;
    private nint vsFullscreen;
    private nint psSrgbToLinear;
    private nint psLinearToSrgb;
    private nint samplerLinear;
    private nint samplerPoint;
    private nint blendOpaque;
    private nint blendAlpha;
    private nint blendAdditive;
    private nint depthDisabled;
    private nint rasterNone;

    // Sized shared working targets
    private uint targetWidth;
    private uint targetHeight;
    private uint targetColorFormat;
    private nint colorCopyTex;
    private nint colorCopySrv;
    private nint workATex;
    private nint workARtv;
    private nint workASrv;
    private nint workBTex;
    private nint workBRtv;
    private nint workBSrv;

    // Cached backbuffer RTV and depth SRV
    private nint cachedBackbufferTex;
    private uint cachedBackbufferWidth;
    private uint cachedBackbufferHeight;
    private uint cachedBackbufferFormat;
    private nint cachedBackbufferRtv;
    private nint cachedDepthTex;
    private nint cachedDepthSrv;

    public PostFxPipeline(nint d3d11Device)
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
    public int LastActivePassCount { get; private set; }
    public uint LastBackbufferFormat { get; private set; }
    public uint LastBackbufferBindFlags { get; private set; }
    public uint LastBackbufferSamples { get; private set; }
    public uint LastDepthFormat { get; private set; }
    public uint LastDepthWidth { get; private set; }
    public uint LastDepthHeight { get; private set; }
    public uint LastDepthBindFlags { get; private set; }

    public IReadOnlyList<IPostFxPass> Passes => passes;

    public void Register(IPostFxPass pass)
    {
        passes.Add(pass);
        passes.Sort((a, b) => a.Order.CompareTo(b.Order));
    }

    public bool EnsureInitialized()
    {
        if (disposed || device == 0)
            return false;
        if (compiled)
            return true;

        Problem = null;
        if (!CompileVertexShader("VS_Fullscreen", out vsFullscreen))
            return false;
        if (!CompilePixelShader("PS_SrgbToLinear", out psSrgbToLinear))
            return false;
        if (!CompilePixelShader("PS_LinearToSrgb", out psLinearToSrgb))
            return false;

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
        var hr = D3D11Interop.DeviceCreateSamplerState(device, linDesc, out samplerLinear);
        if (hr < 0)
            return Fail($"CreateSamplerState (linear) failed: 0x{hr:X8}");

        var ptDesc = linDesc;
        ptDesc.Filter = D3D11Interop.D3D11FilterMinMagMipPoint;
        hr = D3D11Interop.DeviceCreateSamplerState(device, ptDesc, out samplerPoint);
        if (hr < 0)
            return Fail($"CreateSamplerState (point) failed: 0x{hr:X8}");

        var opaqueDesc = new D3D11Interop.D3D11BlendDesc
        {
            Rt0 = new D3D11Interop.D3D11RenderTargetBlendDesc
            {
                BlendEnable = 0,
                SrcBlend = D3D11Interop.D3D11BlendOne,
                DestBlend = D3D11Interop.D3D11BlendZero,
                BlendOp = 1,
                SrcBlendAlpha = D3D11Interop.D3D11BlendOne,
                DestBlendAlpha = D3D11Interop.D3D11BlendZero,
                BlendOpAlpha = 1,
                RenderTargetWriteMask = 0x0F,
            },
        };
        hr = D3D11Interop.DeviceCreateBlendState(device, opaqueDesc, out blendOpaque);
        if (hr < 0)
            return Fail($"CreateBlendState (opaque) failed: 0x{hr:X8}");

        var alphaDesc = opaqueDesc;
        alphaDesc.Rt0.BlendEnable = 1;
        alphaDesc.Rt0.SrcBlend = D3D11Interop.D3D11BlendSrcAlpha;
        alphaDesc.Rt0.DestBlend = D3D11Interop.D3D11BlendInvSrcAlpha;
        hr = D3D11Interop.DeviceCreateBlendState(device, alphaDesc, out blendAlpha);
        if (hr < 0)
            return Fail($"CreateBlendState (alpha) failed: 0x{hr:X8}");

        var addDesc = opaqueDesc;
        addDesc.Rt0.BlendEnable = 1;
        addDesc.Rt0.SrcBlend = D3D11Interop.D3D11BlendOne;
        addDesc.Rt0.DestBlend = D3D11Interop.D3D11BlendOne;
        hr = D3D11Interop.DeviceCreateBlendState(device, addDesc, out blendAdditive);
        if (hr < 0)
            return Fail($"CreateBlendState (additive) failed: 0x{hr:X8}");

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

    public bool Render(nint context, nint backbufferTex, nint depthTex, in PostFxFrameData frame)
    {
        if (disposed || device == 0 || context == 0 || backbufferTex == 0)
            return false;
        if (!EnsureInitialized())
            return false;

        D3D11Interop.Texture2DGetDesc(backbufferTex, out var bbDesc);
        LastBackbufferFormat = bbDesc.Format;
        LastBackbufferBindFlags = bbDesc.BindFlags;
        LastBackbufferSamples = bbDesc.SampleDesc.Count;
        if (bbDesc.Width < 16 || bbDesc.Height < 16 || bbDesc.SampleDesc.Count > 1)
            return false;

        var nonSrgb = D3D11Interop.NonSrgbColorFormat(bbDesc.Format);
        if (!EnsureTargets(bbDesc.Width, bbDesc.Height, nonSrgb))
            return false;
        if (!EnsureBackbufferRtv(backbufferTex, bbDesc.Width, bbDesc.Height, nonSrgb))
            return false;

        var depthSrv = EnsureDepthSrv(depthTex);
        LastRenderHadDepth = depthSrv != 0;

        var activePasses = 0;
        if (!frame.Bypass)
        {
            for (var i = 0; i < passes.Count; i++)
            {
                if (passes[i].IsActive(frame))
                    activePasses++;
            }
        }
        LastActivePassCount = activePasses;

        if (frame.Bypass || activePasses == 0)
            return true;

        var effectiveFrame = frame;
        if (depthSrv == 0)
            effectiveFrame.HasDepth = false;

        var backup = D3D11StateBackup.Capture(context);
        try
        {
            D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
            D3D11Interop.ContextCopyResource(context, colorCopyTex, backbufferTex);

            var samplers = stackalloc nint[2];
            samplers[0] = samplerLinear;
            samplers[1] = samplerPoint;
            var blendFactor = stackalloc float[4];
            blendFactor[0] = 0f;
            blendFactor[1] = 0f;
            blendFactor[2] = 0f;
            blendFactor[3] = 0f;

            var fullVp = new D3D11Interop.D3D11Viewport { Width = bbDesc.Width, Height = bbDesc.Height, MaxDepth = 1f };
            var nullSrvs = stackalloc nint[6];
            for (var i = 0; i < 6; i++) nullSrvs[i] = 0;
            var srvs = stackalloc nint[2];

            // Initial sRGB -> Linear HDR working target A
            BindFullscreenState(context, samplers, blendFactor, &fullVp);
            var rt = workARtv;
            D3D11Interop.ContextOMSetRenderTargets(context, 1, &rt, 0);
            srvs[0] = colorCopySrv;
            srvs[1] = 0;
            D3D11Interop.ContextPSSetShaderResources(context, 0, 2, srvs);
            D3D11Interop.ContextPSSetShader(context, psSrgbToLinear, null, 0);
            D3D11Interop.ContextDraw(context, 3, 0);

            D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
            D3D11Interop.ContextPSSetShaderResources(context, 0, 6, nullSrvs);

            var currentSrv = workASrv;
            var currentRtv = workARtv;
            var nextSrv = workBSrv;
            var nextRtv = workBRtv;

            string? passProblem = null;
            for (var i = 0; i < passes.Count; i++)
            {
                var pass = passes[i];
                if (!pass.IsActive(effectiveFrame))
                    continue;

                var ctx = new PostFxExecContext
                {
                    Device = device,
                    Context = context,
                    Width = bbDesc.Width,
                    Height = bbDesc.Height,
                    VsFullscreen = vsFullscreen,
                    SamplerLinear = samplerLinear,
                    SamplerPoint = samplerPoint,
                    BlendOpaque = blendOpaque,
                    BlendAlpha = blendAlpha,
                    BlendAdditive = blendAdditive,
                    DepthDisabled = depthDisabled,
                    RasterNone = rasterNone,
                    SceneCopySrv = colorCopySrv,
                    DepthSrv = depthSrv,
                    InputSrv = currentSrv,
                    OutputRtv = nextRtv,
                    Frame = effectiveFrame,
                };

                if (pass.Execute(ctx))
                {
                    (currentSrv, nextSrv) = (nextSrv, currentSrv);
                    (currentRtv, nextRtv) = (nextRtv, currentRtv);
                }
                else if (passProblem == null && pass.Problem != null)
                {
                    passProblem = pass.Problem;
                }

                D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
                D3D11Interop.ContextPSSetShaderResources(context, 0, 6, nullSrvs);
            }

            // Final Linear -> sRGB blit onto swapchain backbuffer
            BindFullscreenState(context, samplers, blendFactor, &fullVp);
            rt = cachedBackbufferRtv;
            D3D11Interop.ContextOMSetRenderTargets(context, 1, &rt, 0);
            srvs[0] = currentSrv;
            srvs[1] = colorCopySrv;
            D3D11Interop.ContextPSSetShaderResources(context, 0, 2, srvs);
            D3D11Interop.ContextPSSetShader(context, psLinearToSrgb, null, 0);
            D3D11Interop.ContextDraw(context, 3, 0);

            D3D11Interop.ContextPSSetShaderResources(context, 0, 6, nullSrvs);
            Problem = passProblem;
            return passProblem == null;
        }
        finally
        {
            backup.RestoreAndRelease(context);
        }
    }

    public void ReleaseTargets()
    {
        for (var i = 0; i < passes.Count; i++)
            passes[i].ReleaseTargets();

        D3D11Interop.SafeRelease(ref cachedBackbufferRtv);
        cachedBackbufferTex = 0;
        cachedBackbufferWidth = 0;
        cachedBackbufferHeight = 0;
        cachedBackbufferFormat = 0;

        D3D11Interop.SafeRelease(ref cachedDepthSrv);
        cachedDepthTex = 0;

        D3D11Interop.SafeRelease(ref colorCopySrv);
        D3D11Interop.SafeRelease(ref colorCopyTex);
        D3D11Interop.SafeRelease(ref workASrv);
        D3D11Interop.SafeRelease(ref workARtv);
        D3D11Interop.SafeRelease(ref workATex);
        D3D11Interop.SafeRelease(ref workBSrv);
        D3D11Interop.SafeRelease(ref workBRtv);
        D3D11Interop.SafeRelease(ref workBTex);

        targetWidth = 0;
        targetHeight = 0;
        targetColorFormat = 0;
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        for (var i = 0; i < passes.Count; i++)
            passes[i].Dispose();
        passes.Clear();
        ReleaseTargets();
        D3D11Interop.SafeRelease(ref vsFullscreen);
        D3D11Interop.SafeRelease(ref psSrgbToLinear);
        D3D11Interop.SafeRelease(ref psLinearToSrgb);
        D3D11Interop.SafeRelease(ref samplerLinear);
        D3D11Interop.SafeRelease(ref samplerPoint);
        D3D11Interop.SafeRelease(ref blendOpaque);
        D3D11Interop.SafeRelease(ref blendAlpha);
        D3D11Interop.SafeRelease(ref blendAdditive);
        D3D11Interop.SafeRelease(ref depthDisabled);
        D3D11Interop.SafeRelease(ref rasterNone);
        compiled = false;
        D3D11Interop.SafeRelease(ref device);
    }

    private void BindFullscreenState(nint context, nint* samplers, float* blendFactor, D3D11Interop.D3D11Viewport* vp)
    {
        D3D11Interop.ContextIASetInputLayout(context, 0);
        D3D11Interop.ContextIASetPrimitiveTopology(context, D3D11Interop.D3D11PrimitiveTopologyTriangleList);
        D3D11Interop.ContextVSSetShader(context, vsFullscreen, null, 0);
        D3D11Interop.ContextGSSetShader(context, 0, null, 0);
        D3D11Interop.ContextHSSetShader(context, 0, null, 0);
        D3D11Interop.ContextDSSetShader(context, 0, null, 0);
        D3D11Interop.ContextPSSetSamplers(context, 0, 2, samplers);
        D3D11Interop.ContextOMSetBlendState(context, blendOpaque, blendFactor, 0xFFFFFFFFu);
        D3D11Interop.ContextOMSetDepthStencilState(context, depthDisabled, 0);
        D3D11Interop.ContextRSSetState(context, rasterNone);
        D3D11Interop.ContextRSSetScissorRects(context, 0, null);
        D3D11Interop.ContextRSSetViewports(context, 1, vp);
    }

    private bool EnsureTargets(uint width, uint height, uint colorFormat)
    {
        if (targetWidth == width && targetHeight == height && targetColorFormat == colorFormat && colorCopyTex != 0 && workBSrv != 0)
            return true;

        D3D11Interop.SafeRelease(ref colorCopySrv);
        D3D11Interop.SafeRelease(ref colorCopyTex);
        D3D11Interop.SafeRelease(ref workASrv);
        D3D11Interop.SafeRelease(ref workARtv);
        D3D11Interop.SafeRelease(ref workATex);
        D3D11Interop.SafeRelease(ref workBSrv);
        D3D11Interop.SafeRelease(ref workBRtv);
        D3D11Interop.SafeRelease(ref workBTex);
        targetWidth = 0;
        targetHeight = 0;
        targetColorFormat = 0;

        var srvFormat = D3D11Interop.NonTypelessColorFormat(colorFormat);
        if (!CreateColorCopy(width, height, srvFormat))
            return false;
        if (!CreateHdrTarget(width, height, out workATex, out workARtv, out workASrv))
            return false;
        if (!CreateHdrTarget(width, height, out workBTex, out workBRtv, out workBSrv))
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

    private bool CreateHdrTarget(uint width, uint height, out nint tex, out nint rtv, out nint srv)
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
        var bytes = Encoding.UTF8.GetBytes(CommonHlsl);
        nint errBlob = 0;
        try
        {
            int hr;
            fixed (byte* pSrc = bytes)
                hr = D3D11Interop.D3DCompile((nint)pSrc, (nuint)bytes.Length, "InstantPosePostFxCommon.hlsl", 0, 0, entry, target, 0, 0, out blob, out errBlob);

            if (hr >= 0 && blob != 0)
                return true;

            var msg = errBlob != 0
                ? System.Runtime.InteropServices.Marshal.PtrToStringAnsi(D3D11Interop.BlobGetBufferPointer(errBlob), (int)D3D11Interop.BlobGetBufferSize(errBlob))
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
