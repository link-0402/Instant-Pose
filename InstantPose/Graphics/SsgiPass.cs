using System.Runtime.InteropServices;
using InstantPose.Game;

namespace InstantPose.Graphics;

/// <summary>
/// Half-resolution Screen-Space Global Illumination (SSGI) stage (Order 150) reading FFXIV's captured G-Buffer
/// Normals &amp; Albedo inside <see cref="PostFxPipeline"/>.
/// </summary>
internal sealed unsafe class SsgiPass : IPostFxPass
{
    private nint device;
    private bool disposed;
    private bool compiled;
    private nint psTrace;
    private nint psBlurH;
    private nint psBlurV;
    private nint psCombine;
    private nint cbuffer;

    private uint targetWidth;
    private uint targetHeight;
    private nint giTex, giRtv, giSrv;
    private nint blurTempTex, blurTempRtv, blurTempSrv;
    private nint giBlurTex, giBlurRtv, giBlurSrv;

    public string Id => "ssgi";
    public int Order => 150;
    public string? Problem { get; private set; }

    public bool IsActive(in PostFxFrameData frame) => frame.SsgiActive && frame.HasDepth;

    public bool ShowsDebugView(in PostFxFrameData frame) => frame.Ssgi.DebugView != 0u;

    public bool NeedsGBuffer(in PostFxFrameData frame) => true;

    public bool Execute(in PostFxExecContext ctx)
    {
        if (disposed || !IsActive(ctx.Frame) || ctx.DepthSrv == 0 || ctx.GBufNormalSrv == 0 || ctx.GBufAlbedoSrv == 0)
            return false;
        if (!EnsureCompiled(ctx))
            return false;
        if (!EnsureTargets(ctx.Width, ctx.Height))
            return false;

        var cb = ctx.Frame.Ssgi;
        cb.GBufScale = new System.Numerics.Vector2(
            ctx.GBufferScale.X > 0.01f ? ctx.GBufferScale.X : 1f,
            ctx.GBufferScale.Y > 0.01f ? ctx.GBufferScale.Y : 1f);
        cb.Flags |= (uint)SsgiFlags.HasGBuffer;

        var context = ctx.Context;
        D3D11Interop.ContextUpdateSubresource(context, cbuffer, 0, 0, (nint)(&cb), 0, 0);

        var cbPtr = cbuffer;
        var samplers = stackalloc nint[2];
        samplers[0] = ctx.SamplerLinear;
        samplers[1] = ctx.SamplerPoint;
        var blendFactor = stackalloc float[4];
        blendFactor[0] = 0f; blendFactor[1] = 0f; blendFactor[2] = 0f; blendFactor[3] = 0f;
        var nullSrvs = stackalloc nint[5];
        for (var k = 0; k < 5; k++) nullSrvs[k] = 0;
        var srvs = stackalloc nint[5];

        var halfW = Math.Max(1u, ctx.Width / 2u);
        var halfH = Math.Max(1u, ctx.Height / 2u);
        var halfVp = new D3D11Interop.D3D11Viewport { Width = halfW, Height = halfH, MaxDepth = 1f };
        var fullVp = new D3D11Interop.D3D11Viewport { Width = ctx.Width, Height = ctx.Height, MaxDepth = 1f };

        D3D11Interop.ContextIASetInputLayout(context, 0);
        D3D11Interop.ContextIASetPrimitiveTopology(context, D3D11Interop.D3D11PrimitiveTopologyTriangleList);
        D3D11Interop.ContextVSSetShader(context, ctx.VsFullscreen, null, 0);
        D3D11Interop.ContextGSSetShader(context, 0, null, 0);
        D3D11Interop.ContextHSSetShader(context, 0, null, 0);
        D3D11Interop.ContextDSSetShader(context, 0, null, 0);
        D3D11Interop.ContextPSSetConstantBuffers(context, 0, 1, &cbPtr);
        D3D11Interop.ContextPSSetSamplers(context, 0, 2, samplers);
        D3D11Interop.ContextOMSetBlendState(context, ctx.BlendOpaque, blendFactor, 0xFFFFFFFFu);
        D3D11Interop.ContextOMSetDepthStencilState(context, ctx.DepthDisabled, 0);
        D3D11Interop.ContextRSSetState(context, ctx.RasterNone);
        D3D11Interop.ContextRSSetScissorRects(context, 0, null);

        // Pass 1: Half-res SSGI horizon trace
        D3D11Interop.ContextRSSetViewports(context, 1, &halfVp);
        var rt = giRtv;
        D3D11Interop.ContextOMSetRenderTargets(context, 1, &rt, 0);
        srvs[0] = ctx.InputSrv;
        srvs[1] = ctx.DepthSrv;
        srvs[2] = ctx.GBufNormalSrv;
        srvs[3] = ctx.GBufAlbedoSrv;
        srvs[4] = 0;
        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, srvs);
        D3D11Interop.ContextPSSetShader(context, psTrace, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);

        // Pass 2a: Bilateral H
        D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, nullSrvs);
        rt = blurTempRtv;
        D3D11Interop.ContextOMSetRenderTargets(context, 1, &rt, 0);
        srvs[4] = giSrv;
        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, srvs);
        D3D11Interop.ContextPSSetShader(context, psBlurH, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);

        // Pass 2b: Bilateral V
        D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, nullSrvs);
        rt = giBlurRtv;
        D3D11Interop.ContextOMSetRenderTargets(context, 1, &rt, 0);
        srvs[4] = blurTempSrv;
        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, srvs);
        D3D11Interop.ContextPSSetShader(context, psBlurV, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);

        // Pass 3: Full-res albedo-modulated GI composite
        D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, nullSrvs);
        D3D11Interop.ContextRSSetViewports(context, 1, &fullVp);
        rt = ctx.OutputRtv;
        D3D11Interop.ContextOMSetRenderTargets(context, 1, &rt, 0);
        srvs[4] = giBlurSrv;
        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, srvs);
        D3D11Interop.ContextPSSetShader(context, psCombine, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);

        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, nullSrvs);
        return true;
    }

    public void ReleaseTargets()
    {
        D3D11Interop.SafeRelease(ref giSrv);
        D3D11Interop.SafeRelease(ref giRtv);
        D3D11Interop.SafeRelease(ref giTex);
        D3D11Interop.SafeRelease(ref blurTempSrv);
        D3D11Interop.SafeRelease(ref blurTempRtv);
        D3D11Interop.SafeRelease(ref blurTempTex);
        D3D11Interop.SafeRelease(ref giBlurSrv);
        D3D11Interop.SafeRelease(ref giBlurRtv);
        D3D11Interop.SafeRelease(ref giBlurTex);
        targetWidth = 0;
        targetHeight = 0;
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        ReleaseTargets();
        D3D11Interop.SafeRelease(ref psTrace);
        D3D11Interop.SafeRelease(ref psBlurH);
        D3D11Interop.SafeRelease(ref psBlurV);
        D3D11Interop.SafeRelease(ref psCombine);
        D3D11Interop.SafeRelease(ref cbuffer);
        D3D11Interop.SafeRelease(ref device);
        compiled = false;
    }

    private bool EnsureCompiled(in PostFxExecContext ctx)
    {
        if (compiled)
            return true;
        if (device == 0)
        {
            D3D11Interop.AddRef(ctx.Device);
            device = ctx.Device;
        }

        Problem = null;
        if (!ctx.CompilePixelShader(SsgiShaderSource.Hlsl, "InstantPoseSsgi.hlsl", "PS_SsgiTrace", out psTrace, out var err) ||
            !ctx.CompilePixelShader(SsgiShaderSource.Hlsl, "InstantPoseSsgi.hlsl", "PS_SsgiBlurH", out psBlurH, out err) ||
            !ctx.CompilePixelShader(SsgiShaderSource.Hlsl, "InstantPoseSsgi.hlsl", "PS_SsgiBlurV", out psBlurV, out err) ||
            !ctx.CompilePixelShader(SsgiShaderSource.Hlsl, "InstantPoseSsgi.hlsl", "PS_SsgiCombine", out psCombine, out err))
        {
            Problem = err;
            return false;
        }

        var cbDesc = new D3D11Interop.D3D11BufferDesc
        {
            ByteWidth = (uint)sizeof(SsgiFrameParams),
            Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindConstantBuffer,
        };
        var hr = D3D11Interop.DeviceCreateBuffer(device, cbDesc, null, out cbuffer);
        if (hr < 0)
        {
            Problem = $"CreateBuffer (Ssgi cb) failed: 0x{hr:X8}";
            return false;
        }

        compiled = true;
        return true;
    }

    private bool EnsureTargets(uint width, uint height)
    {
        if (targetWidth == width && targetHeight == height && giBlurSrv != 0)
            return true;

        ReleaseTargets();
        var hw = Math.Max(1u, width / 2u);
        var hh = Math.Max(1u, height / 2u);
        if (!CreateHalfTarget(hw, hh, out giTex, out giRtv, out giSrv) ||
            !CreateHalfTarget(hw, hh, out blurTempTex, out blurTempRtv, out blurTempSrv) ||
            !CreateHalfTarget(hw, hh, out giBlurTex, out giBlurRtv, out giBlurSrv))
        {
            ReleaseTargets();
            return false;
        }

        targetWidth = width;
        targetHeight = height;
        return true;
    }

    private bool CreateHalfTarget(uint width, uint height, out nint tex, out nint rtv, out nint srv)
    {
        tex = 0; rtv = 0; srv = 0;
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = width, Height = height, MipLevels = 1, ArraySize = 1,
            Format = D3D11Interop.DxgiFormatR16G16B16A16Float,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindRenderTarget | D3D11Interop.D3D11BindShaderResource,
        };
        var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, null, out tex);
        if (hr < 0) { Problem = $"CreateTexture2D (SSGI RGBA16F) failed: 0x{hr:X8}"; return false; }

        var rtvDesc = new D3D11Interop.D3D11RenderTargetViewDesc
        {
            Format = D3D11Interop.DxgiFormatR16G16B16A16Float,
            ViewDimension = D3D11Interop.D3D11RtvDimensionTexture2D,
        };
        hr = D3D11Interop.DeviceCreateRenderTargetView(device, tex, &rtvDesc, out rtv);
        if (hr < 0) { Problem = $"CreateRTV (SSGI RGBA16F) failed: 0x{hr:X8}"; return false; }

        var srvDesc = new D3D11Interop.D3D11ShaderResourceViewDesc
        {
            Format = D3D11Interop.DxgiFormatR16G16B16A16Float,
            ViewDimension = D3D11Interop.D3D11SrvDimensionTexture2D,
            MostDetailedMip = 0, MipLevels = 1,
        };
        hr = D3D11Interop.DeviceCreateShaderResourceView(device, tex, &srvDesc, out srv);
        if (hr < 0) { Problem = $"CreateSRV (SSGI RGBA16F) failed: 0x{hr:X8}"; return false; }

        return true;
    }
}
