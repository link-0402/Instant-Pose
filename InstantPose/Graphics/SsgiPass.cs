using InstantPose.Game;

namespace InstantPose.Graphics;

/// <summary>
/// Half-resolution Screen-Space Global Illumination (SSGI) stage (Order 150) reading FFXIV's captured G-Buffer
/// Normals &amp; Albedo inside <see cref="PostFxPipeline"/>.
/// </summary>
internal sealed unsafe class SsgiPass : IPostFxPass
{
    private readonly PassObjects gpu = new(SsgiShaderSource.Hlsl, "InstantPoseSsgi.hlsl");
    private bool disposed;
    private nint psTrace;
    private nint psBlurH;
    private nint psBlurV;
    private nint psCombine;
    private nint cbuffer;

    private uint targetWidth;
    private uint targetHeight;
    private RenderTarget gi;
    private RenderTarget blurTemp;
    private RenderTarget giBlur;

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
        var rt = gi.Rtv;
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
        rt = blurTemp.Rtv;
        D3D11Interop.ContextOMSetRenderTargets(context, 1, &rt, 0);
        srvs[4] = gi.Srv;
        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, srvs);
        D3D11Interop.ContextPSSetShader(context, psBlurH, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);

        // Pass 2b: Bilateral V
        D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, nullSrvs);
        rt = giBlur.Rtv;
        D3D11Interop.ContextOMSetRenderTargets(context, 1, &rt, 0);
        srvs[4] = blurTemp.Srv;
        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, srvs);
        D3D11Interop.ContextPSSetShader(context, psBlurV, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);

        // Pass 3: Full-res albedo-modulated GI composite
        D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, nullSrvs);
        D3D11Interop.ContextRSSetViewports(context, 1, &fullVp);
        rt = ctx.OutputRtv;
        D3D11Interop.ContextOMSetRenderTargets(context, 1, &rt, 0);
        srvs[4] = giBlur.Srv;
        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, srvs);
        D3D11Interop.ContextPSSetShader(context, psCombine, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);

        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, nullSrvs);
        return true;
    }

    public void ReleaseTargets()
    {
        gi.Release();
        blurTemp.Release();
        giBlur.Release();
        targetWidth = 0;
        targetHeight = 0;
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        ReleaseTargets();
        gpu.Dispose();
    }

    private bool EnsureCompiled(in PostFxExecContext ctx)
    {
        if (gpu.Start(ctx.Device))
        {
            psTrace = gpu.PixelShader("PS_SsgiTrace");
            psBlurH = gpu.PixelShader("PS_SsgiBlurH");
            psBlurV = gpu.PixelShader("PS_SsgiBlurV");
            psCombine = gpu.PixelShader("PS_SsgiCombine");
            cbuffer = gpu.ConstantBuffer<SsgiFrameParams>("Ssgi cb");
            Problem = gpu.Finish();
        }
        return gpu.Ready;
    }

    private bool EnsureTargets(uint width, uint height)
    {
        if (targetWidth == width && targetHeight == height && giBlur.Srv != 0)
            return true;

        ReleaseTargets();
        var hw = Math.Max(1u, width / 2u);
        var hh = Math.Max(1u, height / 2u);
        string? Make(ref RenderTarget target) => target.Create(gpu.Device, hw, hh, D3D11Interop.DxgiFormatR16G16B16A16Float, "SSGI RGBA16F");
        if ((Make(ref gi) ?? Make(ref blurTemp) ?? Make(ref giBlur)) is { } problem)
        {
            ReleaseTargets();
            Problem = problem;
            return false;
        }

        targetWidth = width;
        targetHeight = height;
        return true;
    }
}
