using InstantPose.Game;

namespace InstantPose.Graphics;

/// <summary>
/// 6-mip Dual-Filter Bloom, 35mm Halation, Pro-Mist &amp; Depth-Occluded Light-Linked Anamorphic Lens Flares (Order 700).
/// </summary>
internal sealed unsafe class BloomFlarePass : IPostFxPass
{
    private const int MipCount = 6;

    private readonly PassObjects gpu = new(BloomFlareShaderSource.Hlsl, "InstantPoseBloomFlare.hlsl");
    private bool disposed;
    private nint psPrefilter;
    private nint psDownsample;
    private nint psUpsample;
    private nint psCombine;
    private nint cbuffer;

    private uint targetWidth;
    private uint targetHeight;
    private readonly RenderTarget[] mips = new RenderTarget[MipCount];
    private readonly uint[] mipW = new uint[MipCount];
    private readonly uint[] mipH = new uint[MipCount];

    public string Id => "bloom";
    public int Order => 700;
    public string? Problem { get; private set; }

    public bool IsActive(in PostFxFrameData frame) =>
        frame.BloomFlareActive && (frame.BloomFlare.Intensity > 0f || frame.BloomFlare.Halation > 0f || frame.BloomFlare.FlareIntensity > 0f);

    public bool ShowsDebugView(in PostFxFrameData frame) => frame.BloomFlare.DebugView != 0u;

    public bool Execute(in PostFxExecContext ctx)
    {
        if (disposed || !IsActive(ctx.Frame))
            return false;
        if (!EnsureCompiled(ctx))
            return false;
        if (!EnsureTargets(ctx.Width, ctx.Height))
            return false;

        var cb = ctx.Frame.BloomFlare;
        var context = ctx.Context;
        var cbPtr = cbuffer;
        var samplers = stackalloc nint[2];
        samplers[0] = ctx.SamplerLinear;
        samplers[1] = ctx.SamplerPoint;
        var blendFactor = stackalloc float[4];
        blendFactor[0] = 0f;
        blendFactor[1] = 0f;
        blendFactor[2] = 0f;
        blendFactor[3] = 0f;
        var nullSrvs = stackalloc nint[5];
        for (var k = 0; k < 5; k++) nullSrvs[k] = 0;
        var srvs = stackalloc nint[4];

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

        // Pass 1: Prefilter (InputSrv -> mip[0])
        cb.MipTexelSize = new System.Numerics.Vector2(1f / Math.Max(1u, ctx.Width), 1f / Math.Max(1u, ctx.Height));
        D3D11Interop.ContextUpdateSubresource(context, cbuffer, 0, 0, (nint)(&cb), 0, 0);
        var vp0 = new D3D11Interop.D3D11Viewport { Width = mipW[0], Height = mipH[0], MaxDepth = 1f };
        var rt = mips[0].Rtv;
        D3D11Interop.ContextRSSetViewports(context, 1, &vp0);
        D3D11Interop.ContextOMSetRenderTargets(context, 1, &rt, 0);
        srvs[0] = ctx.InputSrv;
        srvs[1] = 0;
        srvs[2] = 0;
        srvs[3] = 0;
        D3D11Interop.ContextPSSetShaderResources(context, 0, 4, srvs);
        D3D11Interop.ContextPSSetShader(context, psPrefilter, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);

        // Pass 2: Progressive 13-tap Downsample (mip[k-1] -> mip[k])
        for (var k = 1; k < MipCount; k++)
        {
            D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
            D3D11Interop.ContextPSSetShaderResources(context, 0, 4, nullSrvs);

            cb.MipTexelSize = new System.Numerics.Vector2(1f / mipW[k - 1], 1f / mipH[k - 1]);
            D3D11Interop.ContextUpdateSubresource(context, cbuffer, 0, 0, (nint)(&cb), 0, 0);
            var vp = new D3D11Interop.D3D11Viewport { Width = mipW[k], Height = mipH[k], MaxDepth = 1f };
            rt = mips[k].Rtv;
            srvs[0] = mips[k - 1].Srv;
            D3D11Interop.ContextRSSetViewports(context, 1, &vp);
            D3D11Interop.ContextOMSetRenderTargets(context, 1, &rt, 0);
            D3D11Interop.ContextPSSetShaderResources(context, 0, 4, srvs);
            D3D11Interop.ContextPSSetShader(context, psDownsample, null, 0);
            D3D11Interop.ContextDraw(context, 3, 0);
        }

        // Pass 3: Additive 9-tap Upsample chain (mip[k] -> mip[k-1])
        D3D11Interop.ContextOMSetBlendState(context, ctx.BlendAdditive, blendFactor, 0xFFFFFFFFu);
        for (var k = MipCount - 1; k >= 1; k--)
        {
            D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
            D3D11Interop.ContextPSSetShaderResources(context, 0, 4, nullSrvs);

            cb.MipTexelSize = new System.Numerics.Vector2(1f / mipW[k], 1f / mipH[k]);
            D3D11Interop.ContextUpdateSubresource(context, cbuffer, 0, 0, (nint)(&cb), 0, 0);
            var vp = new D3D11Interop.D3D11Viewport { Width = mipW[k - 1], Height = mipH[k - 1], MaxDepth = 1f };
            rt = mips[k - 1].Rtv;
            srvs[0] = mips[k].Srv;
            D3D11Interop.ContextRSSetViewports(context, 1, &vp);
            D3D11Interop.ContextOMSetRenderTargets(context, 1, &rt, 0);
            D3D11Interop.ContextPSSetShaderResources(context, 0, 4, srvs);
            D3D11Interop.ContextPSSetShader(context, psUpsample, null, 0);
            D3D11Interop.ContextDraw(context, 3, 0);
        }

        // Pass 4: Composite + Halation + Depth-Occluded Anamorphic Flares onto full-res linear output
        D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
        D3D11Interop.ContextPSSetShaderResources(context, 0, 4, nullSrvs);
        D3D11Interop.ContextOMSetBlendState(context, ctx.BlendOpaque, blendFactor, 0xFFFFFFFFu);
        D3D11Interop.ContextUpdateSubresource(context, cbuffer, 0, 0, (nint)(&cb), 0, 0);

        var fullVp = new D3D11Interop.D3D11Viewport { Width = ctx.Width, Height = ctx.Height, MaxDepth = 1f };
        rt = ctx.OutputRtv;
        srvs[0] = ctx.InputSrv;
        srvs[1] = ctx.DepthSrv;
        srvs[2] = mips[0].Srv;
        srvs[3] = mips[Math.Min(1, MipCount - 1)].Srv;
        D3D11Interop.ContextRSSetViewports(context, 1, &fullVp);
        D3D11Interop.ContextOMSetRenderTargets(context, 1, &rt, 0);
        D3D11Interop.ContextPSSetShaderResources(context, 0, 4, srvs);
        D3D11Interop.ContextPSSetShader(context, psCombine, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);

        D3D11Interop.ContextPSSetShaderResources(context, 0, 4, nullSrvs);
        return true;
    }

    public void ReleaseTargets()
    {
        for (var i = 0; i < MipCount; i++)
        {
            mips[i].Release();
            mipW[i] = 0;
            mipH[i] = 0;
        }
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
            psPrefilter = gpu.PixelShader("PS_BloomPrefilter");
            psDownsample = gpu.PixelShader("PS_BloomDownsample");
            psUpsample = gpu.PixelShader("PS_BloomUpsample");
            psCombine = gpu.PixelShader("PS_BloomCombine");
            cbuffer = gpu.ConstantBuffer<BloomFlareFrameParams>("BloomFlare cb");
            Problem = gpu.Finish();
        }
        return gpu.Ready;
    }

    private bool EnsureTargets(uint width, uint height)
    {
        if (targetWidth == width && targetHeight == height && mips[0].Srv != 0)
            return true;

        ReleaseTargets();
        var w = Math.Max(1u, width / 2u);
        var h = Math.Max(1u, height / 2u);
        for (var i = 0; i < MipCount; i++)
        {
            mipW[i] = w;
            mipH[i] = h;
            if (mips[i].Create(gpu.Device, w, h, D3D11Interop.DxgiFormatR16G16B16A16Float, "Bloom mip") is { } problem)
            {
                ReleaseTargets();
                Problem = problem;
                return false;
            }
            w = Math.Max(1u, w / 2u);
            h = Math.Max(1u, h / 2u);
        }

        targetWidth = width;
        targetHeight = height;
        return true;
    }
}
