using InstantPose.Game;

namespace InstantPose.Graphics;

/// <summary>
/// Volumetric god rays stage (Order 600) running inside <see cref="PostFxPipeline"/> on linear <c>RGBA16F</c> buffers.
/// </summary>
internal sealed unsafe class GodRayPass : IPostFxPass
{
    private readonly PassObjects gpu = new(GodRayShaderSource.Hlsl, "InstantPoseGodRays.hlsl");
    private bool disposed;
    private nint psBright;
    private nint psBlur1;
    private nint psBlur2;
    private nint psCombine;
    private nint cbuffer;

    private uint targetWidth;
    private uint targetHeight;
    private RenderTarget bright;
    private RenderTarget raysTemp;
    private RenderTarget rays;

    public string Id => "godrays";
    public int Order => 600;
    public string? Problem { get; private set; }

    public bool IsActive(in PostFxFrameData frame) => frame.GodRaysActive;

    public bool ShowsDebugView(in PostFxFrameData frame) => frame.GodRays.DebugView != 0u;

    public bool Execute(in PostFxExecContext ctx)
    {
        if (disposed || !ctx.Frame.GodRaysActive)
            return false;

        if (!EnsureCompiled(ctx))
            return false;

        if (!EnsureTargets(ctx.Width, ctx.Height))
            return false;

        var effective = ctx.Frame.GodRays;
        effective.Flags |= (uint)GodRayFlags.LinearInput;
        if (ctx.DepthSrv == 0)
            effective.Flags &= ~(uint)GodRayFlags.HasDepth;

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
        var srvs = stackalloc nint[3];
        var nullSrvs = stackalloc nint[3];
        nullSrvs[0] = 0;
        nullSrvs[1] = 0;
        nullSrvs[2] = 0;

        // Pass 1: Bright pass (half-res)
        D3D11Interop.ContextRSSetViewports(context, 1, &halfVp);
        var rt = bright.Rtv;
        D3D11Interop.ContextOMSetRenderTargets(context, 1, &rt, 0);
        srvs[0] = ctx.InputSrv;
        srvs[1] = ctx.DepthSrv;
        srvs[2] = 0;
        D3D11Interop.ContextPSSetShaderResources(context, 0, 3, srvs);
        D3D11Interop.ContextPSSetShader(context, psBright, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);

        // Pass 2: Radial blur 1 (half-res)
        D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
        D3D11Interop.ContextPSSetShaderResources(context, 0, 3, nullSrvs);
        rt = raysTemp.Rtv;
        D3D11Interop.ContextOMSetRenderTargets(context, 1, &rt, 0);
        srvs[0] = bright.Srv;
        srvs[1] = 0;
        srvs[2] = 0;
        D3D11Interop.ContextPSSetShaderResources(context, 0, 3, srvs);
        D3D11Interop.ContextPSSetShader(context, psBlur1, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);

        // Pass 3: Radial blur 2 (half-res)
        D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
        D3D11Interop.ContextPSSetShaderResources(context, 0, 3, nullSrvs);
        rt = rays.Rtv;
        D3D11Interop.ContextOMSetRenderTargets(context, 1, &rt, 0);
        srvs[0] = raysTemp.Srv;
        D3D11Interop.ContextPSSetShaderResources(context, 0, 3, srvs);
        D3D11Interop.ContextPSSetShader(context, psBlur2, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);

        // Pass 4: Bilateral upsample + combine onto linear output (full-res)
        D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
        D3D11Interop.ContextPSSetShaderResources(context, 0, 3, nullSrvs);
        D3D11Interop.ContextRSSetViewports(context, 1, &fullVp);
        rt = ctx.OutputRtv;
        D3D11Interop.ContextOMSetRenderTargets(context, 1, &rt, 0);
        srvs[0] = ctx.InputSrv;
        srvs[1] = ctx.DepthSrv;
        srvs[2] = effective.DebugView == (uint)GodRayDebugView.BrightMask ? bright.Srv : rays.Srv;
        D3D11Interop.ContextPSSetShaderResources(context, 0, 3, srvs);
        D3D11Interop.ContextPSSetShader(context, psCombine, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);

        D3D11Interop.ContextPSSetShaderResources(context, 0, 3, nullSrvs);
        return true;
    }

    public void ReleaseTargets()
    {
        bright.Release();
        raysTemp.Release();
        rays.Release();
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
            psBright = gpu.PixelShader("PS_BrightPass");
            psBlur1 = gpu.PixelShader("PS_RadialBlur1");
            psBlur2 = gpu.PixelShader("PS_RadialBlur2");
            psCombine = gpu.PixelShader("PS_Combine");
            cbuffer = gpu.ConstantBuffer<GodRayFrameParams>("GodRayPass cb");
            Problem = gpu.Finish();
        }
        return gpu.Ready;
    }

    private bool EnsureTargets(uint width, uint height)
    {
        if (targetWidth == width && targetHeight == height && bright.Tex != 0 && rays.Srv != 0)
            return true;

        ReleaseTargets();
        var halfW = Math.Max(1u, width / 2u);
        var halfH = Math.Max(1u, height / 2u);
        string? Make(ref RenderTarget target) => target.Create(gpu.Device, halfW, halfH, D3D11Interop.DxgiFormatR16G16B16A16Float, "RGBA16F");
        if ((Make(ref bright) ?? Make(ref raysTemp) ?? Make(ref rays)) is { } problem)
        {
            Problem = problem;
            return false;
        }

        targetWidth = width;
        targetHeight = height;
        return true;
    }
}
