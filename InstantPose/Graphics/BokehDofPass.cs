using InstantPose.Game;

namespace InstantPose.Graphics;

/// <summary>
/// Bone-locked physical Bokeh Depth of Field stage (Order 800) running inside <see cref="PostFxPipeline"/> on linear <c>RGBA16F</c> buffers.
/// </summary>
internal sealed unsafe class BokehDofPass : IPostFxPass
{
    private readonly PassObjects gpu = new(BokehDofShaderSource.Hlsl, "InstantPoseBokehDof.hlsl");
    private bool disposed;
    private nint psCoc;
    private nint psDownsample;
    private nint psDilateH;
    private nint psDilateV;
    private nint psGather;
    private nint psComposite;
    private nint cbuffer;

    private uint targetWidth;
    private uint targetHeight;
    private RenderTarget coc;
    private RenderTarget halfCol;
    private RenderTarget near;
    private RenderTarget nearTemp;
    private RenderTarget nearDil;
    private RenderTarget bokeh;

    public string Id => "dof";
    public int Order => 800;
    public string? Problem { get; private set; }

    public bool IsActive(in PostFxFrameData frame) => frame.DofActive && frame.Dof.MaxBlurPx > 0f;

    // No ShowsDebugView: focus peaking is a framing aid over the finished look, so the colour grade still runs after it.

    public bool Execute(in PostFxExecContext ctx)
    {
        if (disposed || !IsActive(ctx.Frame))
            return false;
        if (!EnsureCompiled(ctx))
            return false;
        if (!EnsureTargets(ctx.Width, ctx.Height))
            return false;

        var effective = ctx.Frame.Dof;
        if (ctx.DepthSrv == 0)
            return false;

        var context = ctx.Context;
        D3D11Interop.ContextUpdateSubresource(context, cbuffer, 0, 0, (nint)(&effective), 0, 0);

        var cb = cbuffer;
        var samplers = stackalloc nint[2];
        samplers[0] = ctx.SamplerLinear;
        samplers[1] = ctx.SamplerPoint;
        var blendFactor = stackalloc float[4];
        blendFactor[0] = 0f;
        blendFactor[1] = 0f;
        blendFactor[2] = 0f;
        blendFactor[3] = 0f;

        D3D11Interop.ContextIASetInputLayout(context, 0);
        D3D11Interop.ContextIASetPrimitiveTopology(context, D3D11Interop.D3D11PrimitiveTopologyTriangleList);
        D3D11Interop.ContextVSSetShader(context, ctx.VsFullscreen, null, 0);
        D3D11Interop.ContextGSSetShader(context, 0, null, 0);
        D3D11Interop.ContextHSSetShader(context, 0, null, 0);
        D3D11Interop.ContextDSSetShader(context, 0, null, 0);
        D3D11Interop.ContextPSSetConstantBuffers(context, 0, 1, &cb);
        D3D11Interop.ContextPSSetSamplers(context, 0, 2, samplers);
        D3D11Interop.ContextOMSetBlendState(context, ctx.BlendOpaque, blendFactor, 0xFFFFFFFFu);
        D3D11Interop.ContextOMSetDepthStencilState(context, ctx.DepthDisabled, 0);
        D3D11Interop.ContextRSSetState(context, ctx.RasterNone);
        D3D11Interop.ContextRSSetScissorRects(context, 0, null);

        var halfW = Math.Max(1u, ctx.Width / 2u);
        var halfH = Math.Max(1u, ctx.Height / 2u);
        var halfVp = new D3D11Interop.D3D11Viewport { Width = halfW, Height = halfH, MaxDepth = 1f };
        var fullVp = new D3D11Interop.D3D11Viewport { Width = ctx.Width, Height = ctx.Height, MaxDepth = 1f };

        var srvs = stackalloc nint[5];
        var nullSrvs = stackalloc nint[5];
        for (var k = 0; k < 5; k++) nullSrvs[k] = 0;
        var rts = stackalloc nint[2];

        // Pass 1: Signed CoC (full-res)
        D3D11Interop.ContextRSSetViewports(context, 1, &fullVp);
        rts[0] = coc.Rtv;
        rts[1] = 0;
        D3D11Interop.ContextOMSetRenderTargets(context, 1, rts, 0);
        srvs[0] = ctx.InputSrv;
        srvs[1] = ctx.DepthSrv;
        srvs[2] = 0;
        srvs[3] = 0;
        srvs[4] = 0;
        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, srvs);
        D3D11Interop.ContextPSSetShader(context, psCoc, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);

        // Pass 2: Half-res color+CoC downsample + near CoC min
        D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, nullSrvs);
        D3D11Interop.ContextRSSetViewports(context, 1, &halfVp);
        rts[0] = halfCol.Rtv;
        rts[1] = near.Rtv;
        D3D11Interop.ContextOMSetRenderTargets(context, 2, rts, 0);
        srvs[0] = ctx.InputSrv;
        srvs[1] = ctx.DepthSrv;
        srvs[2] = coc.Srv;
        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, srvs);
        D3D11Interop.ContextPSSetShader(context, psDownsample, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);

        // Pass 3a: Near CoC dilate H
        D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, nullSrvs);
        rts[0] = nearTemp.Rtv;
        D3D11Interop.ContextOMSetRenderTargets(context, 1, rts, 0);
        srvs[0] = 0;
        srvs[1] = 0;
        srvs[2] = 0;
        srvs[3] = near.Srv;
        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, srvs);
        D3D11Interop.ContextPSSetShader(context, psDilateH, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);

        // Pass 3b: Near CoC dilate V
        D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, nullSrvs);
        rts[0] = nearDil.Rtv;
        D3D11Interop.ContextOMSetRenderTargets(context, 1, rts, 0);
        srvs[3] = nearTemp.Srv;
        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, srvs);
        D3D11Interop.ContextPSSetShader(context, psDilateV, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);

        // Pass 4: Bokeh gather (half-res)
        D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, nullSrvs);
        rts[0] = bokeh.Rtv;
        D3D11Interop.ContextOMSetRenderTargets(context, 1, rts, 0);
        srvs[0] = halfCol.Srv;
        srvs[3] = nearDil.Srv;
        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, srvs);
        D3D11Interop.ContextPSSetShader(context, psGather, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);

        // Pass 5: Full-res composite / debug view onto linear output
        D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, nullSrvs);
        D3D11Interop.ContextRSSetViewports(context, 1, &fullVp);
        rts[0] = ctx.OutputRtv;
        D3D11Interop.ContextOMSetRenderTargets(context, 1, rts, 0);
        srvs[0] = ctx.InputSrv;
        srvs[1] = ctx.DepthSrv;
        srvs[2] = coc.Srv;
        srvs[3] = 0;
        srvs[4] = bokeh.Srv;
        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, srvs);
        D3D11Interop.ContextPSSetShader(context, psComposite, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);

        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, nullSrvs);
        return true;
    }

    public void ReleaseTargets()
    {
        coc.Release();
        halfCol.Release();
        near.Release();
        nearTemp.Release();
        nearDil.Release();
        bokeh.Release();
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
            psCoc = gpu.PixelShader("PS_CoC");
            psDownsample = gpu.PixelShader("PS_HalfDownsample");
            psDilateH = gpu.PixelShader("PS_NearDilateH");
            psDilateV = gpu.PixelShader("PS_NearDilateV");
            psGather = gpu.PixelShader("PS_BokehGather");
            psComposite = gpu.PixelShader("PS_DofComposite");
            cbuffer = gpu.ConstantBuffer<DofFrameParams>("BokehDof cb");
            Problem = gpu.Finish();
        }
        return gpu.Ready;
    }

    private bool EnsureTargets(uint width, uint height)
    {
        if (targetWidth == width && targetHeight == height && coc.Tex != 0 && bokeh.Srv != 0)
            return true;

        ReleaseTargets();
        var halfW = Math.Max(1u, width / 2u);
        var halfH = Math.Max(1u, height / 2u);
        const uint Radius = D3D11Interop.DxgiFormatR16Float;
        const uint Colour = D3D11Interop.DxgiFormatR16G16B16A16Float;
        string? Make(ref RenderTarget target, uint w, uint h, uint format) => target.Create(gpu.Device, w, h, format, $"BokehDof fmt={format}");
        if ((Make(ref coc, width, height, Radius) ?? Make(ref halfCol, halfW, halfH, Colour) ?? Make(ref near, halfW, halfH, Radius) ??
             Make(ref nearTemp, halfW, halfH, Radius) ?? Make(ref nearDil, halfW, halfH, Radius) ?? Make(ref bokeh, halfW, halfH, Colour)) is { } problem)
        {
            Problem = problem;
            return false;
        }

        targetWidth = width;
        targetHeight = height;
        return true;
    }
}
