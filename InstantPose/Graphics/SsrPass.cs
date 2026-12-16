using System.Runtime.InteropServices;
using InstantPose.Game;

namespace InstantPose.Graphics;

/// <summary>
/// Glossy &amp; Floor Screen-Space Reflections (SSR) stage (Order 180) reading FFXIV's captured G-Buffer
/// Normals &amp; Material inside <see cref="PostFxPipeline"/>.
/// </summary>
internal sealed unsafe class SsrPass : IPostFxPass
{
    private nint device;
    private bool disposed;
    private bool compiled;
    private nint psTrace;
    private nint psCombine;
    private nint cbuffer;

    private uint targetWidth;
    private uint targetHeight;
    private nint reflTex, reflRtv, reflSrv;

    public string Id => "ssr";
    public int Order => 180;
    public string? Problem { get; private set; }

    public bool IsActive(in PostFxFrameData frame) => frame.SsrActive && frame.HasDepth;

    public bool Execute(in PostFxExecContext ctx)
    {
        if (disposed || !IsActive(ctx.Frame) || ctx.DepthSrv == 0 || ctx.GBufNormalSrv == 0 || ctx.GBufMaterialSrv == 0)
            return false;
        if (!EnsureCompiled(ctx))
            return false;
        if (!EnsureTargets(ctx.Width, ctx.Height))
            return false;

        var cb = ctx.Frame.Ssr;
        cb.GBufScale = new System.Numerics.Vector2(
            ctx.GBufferScale.X > 0.01f ? ctx.GBufferScale.X : 1f,
            ctx.GBufferScale.Y > 0.01f ? ctx.GBufferScale.Y : 1f);
        cb.Flags |= (uint)SsrFlags.HasGBuffer;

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

        // Pass 1: Half-res raymarch + binary search
        D3D11Interop.ContextRSSetViewports(context, 1, &halfVp);
        var rt = reflRtv;
        D3D11Interop.ContextOMSetRenderTargets(context, 1, &rt, 0);
        srvs[0] = ctx.InputSrv;
        srvs[1] = ctx.DepthSrv;
        srvs[2] = ctx.GBufNormalSrv;
        srvs[3] = ctx.GBufMaterialSrv;
        srvs[4] = 0;
        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, srvs);
        D3D11Interop.ContextPSSetShader(context, psTrace, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);

        // Pass 2: Full-res roughness-gathered Fresnel composite
        D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, nullSrvs);
        D3D11Interop.ContextRSSetViewports(context, 1, &fullVp);
        rt = ctx.OutputRtv;
        D3D11Interop.ContextOMSetRenderTargets(context, 1, &rt, 0);
        srvs[4] = reflSrv;
        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, srvs);
        D3D11Interop.ContextPSSetShader(context, psCombine, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);

        D3D11Interop.ContextPSSetShaderResources(context, 0, 5, nullSrvs);
        return true;
    }

    public void ReleaseTargets()
    {
        D3D11Interop.SafeRelease(ref reflSrv);
        D3D11Interop.SafeRelease(ref reflRtv);
        D3D11Interop.SafeRelease(ref reflTex);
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
        if (!ctx.CompilePixelShader(SsrShaderSource.Hlsl, "InstantPoseSsr.hlsl", "PS_SsrTrace", out psTrace, out var err) ||
            !ctx.CompilePixelShader(SsrShaderSource.Hlsl, "InstantPoseSsr.hlsl", "PS_SsrCombine", out psCombine, out err))
        {
            Problem = err;
            return false;
        }

        var cbDesc = new D3D11Interop.D3D11BufferDesc
        {
            ByteWidth = (uint)sizeof(SsrFrameParams),
            Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindConstantBuffer,
        };
        var hr = D3D11Interop.DeviceCreateBuffer(device, cbDesc, null, out cbuffer);
        if (hr < 0)
        {
            Problem = $"CreateBuffer (Ssr cb) failed: 0x{hr:X8}";
            return false;
        }

        compiled = true;
        return true;
    }

    private bool EnsureTargets(uint width, uint height)
    {
        if (targetWidth == width && targetHeight == height && reflSrv != 0)
            return true;

        ReleaseTargets();
        var hw = Math.Max(1u, width / 2u);
        var hh = Math.Max(1u, height / 2u);
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = hw, Height = hh, MipLevels = 1, ArraySize = 1,
            Format = D3D11Interop.DxgiFormatR16G16B16A16Float,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindRenderTarget | D3D11Interop.D3D11BindShaderResource,
        };
        var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, null, out reflTex);
        if (hr < 0) { Problem = $"CreateTexture2D (SSR RGBA16F) failed: 0x{hr:X8}"; return false; }

        var rtvDesc = new D3D11Interop.D3D11RenderTargetViewDesc
        {
            Format = D3D11Interop.DxgiFormatR16G16B16A16Float,
            ViewDimension = D3D11Interop.D3D11RtvDimensionTexture2D,
        };
        hr = D3D11Interop.DeviceCreateRenderTargetView(device, reflTex, &rtvDesc, out reflRtv);
        if (hr < 0) { ReleaseTargets(); Problem = $"CreateRTV (SSR RGBA16F) failed: 0x{hr:X8}"; return false; }

        var srvDesc = new D3D11Interop.D3D11ShaderResourceViewDesc
        {
            Format = D3D11Interop.DxgiFormatR16G16B16A16Float,
            ViewDimension = D3D11Interop.D3D11SrvDimensionTexture2D,
            MostDetailedMip = 0, MipLevels = 1,
        };
        hr = D3D11Interop.DeviceCreateShaderResourceView(device, reflTex, &srvDesc, out reflSrv);
        if (hr < 0) { ReleaseTargets(); Problem = $"CreateSRV (SSR RGBA16F) failed: 0x{hr:X8}"; return false; }

        targetWidth = width;
        targetHeight = height;
        return true;
    }
}
