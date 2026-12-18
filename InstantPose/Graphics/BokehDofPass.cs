using System.Runtime.InteropServices;
using InstantPose.Game;

namespace InstantPose.Graphics;

/// <summary>
/// Bone-locked physical Bokeh Depth of Field stage (Order 800) running inside <see cref="PostFxPipeline"/> on linear <c>RGBA16F</c> buffers.
/// </summary>
internal sealed unsafe class BokehDofPass : IPostFxPass
{
    private nint device;
    private bool disposed;
    private bool compiled;
    private nint psCoc;
    private nint psDownsample;
    private nint psDilateH;
    private nint psDilateV;
    private nint psGather;
    private nint psComposite;
    private nint cbuffer;

    private uint targetWidth;
    private uint targetHeight;
    private nint cocTex, cocRtv, cocSrv;
    private nint halfColTex, halfColRtv, halfColSrv;
    private nint nearTex, nearRtv, nearSrv;
    private nint nearTempTex, nearTempRtv, nearTempSrv;
    private nint nearDilTex, nearDilRtv, nearDilSrv;
    private nint bokehTex, bokehRtv, bokehSrv;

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
        rts[0] = cocRtv;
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
        rts[0] = halfColRtv;
        rts[1] = nearRtv;
        D3D11Interop.ContextOMSetRenderTargets(context, 2, rts, 0);
        srvs[0] = ctx.InputSrv;
        srvs[1] = ctx.DepthSrv;
        srvs[2] = cocSrv;
        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, srvs);
        D3D11Interop.ContextPSSetShader(context, psDownsample, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);

        // Pass 3a: Near CoC dilate H
        D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, nullSrvs);
        rts[0] = nearTempRtv;
        D3D11Interop.ContextOMSetRenderTargets(context, 1, rts, 0);
        srvs[0] = 0;
        srvs[1] = 0;
        srvs[2] = 0;
        srvs[3] = nearSrv;
        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, srvs);
        D3D11Interop.ContextPSSetShader(context, psDilateH, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);

        // Pass 3b: Near CoC dilate V
        D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, nullSrvs);
        rts[0] = nearDilRtv;
        D3D11Interop.ContextOMSetRenderTargets(context, 1, rts, 0);
        srvs[3] = nearTempSrv;
        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, srvs);
        D3D11Interop.ContextPSSetShader(context, psDilateV, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);

        // Pass 4: Bokeh gather (half-res)
        D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, nullSrvs);
        rts[0] = bokehRtv;
        D3D11Interop.ContextOMSetRenderTargets(context, 1, rts, 0);
        srvs[0] = halfColSrv;
        srvs[3] = nearDilSrv;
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
        srvs[2] = cocSrv;
        srvs[3] = 0;
        srvs[4] = bokehSrv;
        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, srvs);
        D3D11Interop.ContextPSSetShader(context, psComposite, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);

        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, nullSrvs);
        return true;
    }

    public void ReleaseTargets()
    {
        D3D11Interop.SafeRelease(ref cocSrv);
        D3D11Interop.SafeRelease(ref cocRtv);
        D3D11Interop.SafeRelease(ref cocTex);
        D3D11Interop.SafeRelease(ref halfColSrv);
        D3D11Interop.SafeRelease(ref halfColRtv);
        D3D11Interop.SafeRelease(ref halfColTex);
        D3D11Interop.SafeRelease(ref nearSrv);
        D3D11Interop.SafeRelease(ref nearRtv);
        D3D11Interop.SafeRelease(ref nearTex);
        D3D11Interop.SafeRelease(ref nearTempSrv);
        D3D11Interop.SafeRelease(ref nearTempRtv);
        D3D11Interop.SafeRelease(ref nearTempTex);
        D3D11Interop.SafeRelease(ref nearDilSrv);
        D3D11Interop.SafeRelease(ref nearDilRtv);
        D3D11Interop.SafeRelease(ref nearDilTex);
        D3D11Interop.SafeRelease(ref bokehSrv);
        D3D11Interop.SafeRelease(ref bokehRtv);
        D3D11Interop.SafeRelease(ref bokehTex);
        targetWidth = 0;
        targetHeight = 0;
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        ReleaseTargets();
        D3D11Interop.SafeRelease(ref psCoc);
        D3D11Interop.SafeRelease(ref psDownsample);
        D3D11Interop.SafeRelease(ref psDilateH);
        D3D11Interop.SafeRelease(ref psDilateV);
        D3D11Interop.SafeRelease(ref psGather);
        D3D11Interop.SafeRelease(ref psComposite);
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
        if (!ctx.CompilePixelShader(BokehDofShaderSource.Hlsl, "InstantPoseBokehDof.hlsl", "PS_CoC", out psCoc, out var err) ||
            !ctx.CompilePixelShader(BokehDofShaderSource.Hlsl, "InstantPoseBokehDof.hlsl", "PS_HalfDownsample", out psDownsample, out err) ||
            !ctx.CompilePixelShader(BokehDofShaderSource.Hlsl, "InstantPoseBokehDof.hlsl", "PS_NearDilateH", out psDilateH, out err) ||
            !ctx.CompilePixelShader(BokehDofShaderSource.Hlsl, "InstantPoseBokehDof.hlsl", "PS_NearDilateV", out psDilateV, out err) ||
            !ctx.CompilePixelShader(BokehDofShaderSource.Hlsl, "InstantPoseBokehDof.hlsl", "PS_BokehGather", out psGather, out err) ||
            !ctx.CompilePixelShader(BokehDofShaderSource.Hlsl, "InstantPoseBokehDof.hlsl", "PS_DofComposite", out psComposite, out err))
        {
            Problem = err;
            return false;
        }

        var cbDesc = new D3D11Interop.D3D11BufferDesc
        {
            ByteWidth = (uint)Marshal.SizeOf<DofFrameParams>(),
            Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindConstantBuffer,
        };
        var hr = D3D11Interop.DeviceCreateBuffer(device, cbDesc, null, out cbuffer);
        if (hr < 0)
        {
            Problem = $"CreateBuffer (BokehDof cb) failed: 0x{hr:X8}";
            return false;
        }

        compiled = true;
        return true;
    }

    private bool EnsureTargets(uint width, uint height)
    {
        if (targetWidth == width && targetHeight == height && cocTex != 0 && bokehSrv != 0)
            return true;

        ReleaseTargets();
        var halfW = Math.Max(1u, width / 2u);
        var halfH = Math.Max(1u, height / 2u);
        if (!CreateTarget(width, height, D3D11Interop.DxgiFormatR16Float, out cocTex, out cocRtv, out cocSrv) ||
            !CreateTarget(halfW, halfH, D3D11Interop.DxgiFormatR16G16B16A16Float, out halfColTex, out halfColRtv, out halfColSrv) ||
            !CreateTarget(halfW, halfH, D3D11Interop.DxgiFormatR16Float, out nearTex, out nearRtv, out nearSrv) ||
            !CreateTarget(halfW, halfH, D3D11Interop.DxgiFormatR16Float, out nearTempTex, out nearTempRtv, out nearTempSrv) ||
            !CreateTarget(halfW, halfH, D3D11Interop.DxgiFormatR16Float, out nearDilTex, out nearDilRtv, out nearDilSrv) ||
            !CreateTarget(halfW, halfH, D3D11Interop.DxgiFormatR16G16B16A16Float, out bokehTex, out bokehRtv, out bokehSrv))
            return false;

        targetWidth = width;
        targetHeight = height;
        return true;
    }

    private bool CreateTarget(uint width, uint height, uint format, out nint tex, out nint rtv, out nint srv)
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
            Format = format,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindRenderTarget | D3D11Interop.D3D11BindShaderResource,
        };
        var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, null, out tex);
        if (hr < 0)
        {
            Problem = $"CreateTexture2D (BokehDof fmt={format}) failed: 0x{hr:X8}";
            return false;
        }

        var rtvDesc = new D3D11Interop.D3D11RenderTargetViewDesc
        {
            Format = format,
            ViewDimension = D3D11Interop.D3D11RtvDimensionTexture2D,
        };
        hr = D3D11Interop.DeviceCreateRenderTargetView(device, tex, &rtvDesc, out rtv);
        if (hr < 0)
        {
            Problem = $"CreateRenderTargetView (BokehDof fmt={format}) failed: 0x{hr:X8}";
            return false;
        }

        var srvDesc = new D3D11Interop.D3D11ShaderResourceViewDesc
        {
            Format = format,
            ViewDimension = D3D11Interop.D3D11SrvDimensionTexture2D,
            MostDetailedMip = 0,
            MipLevels = 1,
        };
        hr = D3D11Interop.DeviceCreateShaderResourceView(device, tex, &srvDesc, out srv);
        if (hr < 0)
        {
            Problem = $"CreateShaderResourceView (BokehDof fmt={format}) failed: 0x{hr:X8}";
            return false;
        }

        return true;
    }
}
