using System.Runtime.InteropServices;
using InstantPose.Game;

namespace InstantPose.Graphics;

/// <summary>
/// Volumetric god rays stage (Order 600) running inside <see cref="PostFxPipeline"/> on linear <c>RGBA16F</c> buffers.
/// </summary>
internal sealed unsafe class GodRayPass : IPostFxPass
{
    private nint device;
    private bool disposed;
    private bool compiled;
    private nint psBright;
    private nint psBlur1;
    private nint psBlur2;
    private nint psCombine;
    private nint cbuffer;

    private uint targetWidth;
    private uint targetHeight;
    private nint brightTex;
    private nint brightRtv;
    private nint brightSrv;
    private nint raysTempTex;
    private nint raysTempRtv;
    private nint raysTempSrv;
    private nint raysTex;
    private nint raysRtv;
    private nint raysSrv;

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
        var rt = brightRtv;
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

        // Pass 4: Bilateral upsample + combine onto linear output (full-res)
        D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
        D3D11Interop.ContextPSSetShaderResources(context, 0, 3, nullSrvs);
        D3D11Interop.ContextRSSetViewports(context, 1, &fullVp);
        rt = ctx.OutputRtv;
        D3D11Interop.ContextOMSetRenderTargets(context, 1, &rt, 0);
        srvs[0] = ctx.InputSrv;
        srvs[1] = ctx.DepthSrv;
        srvs[2] = effective.DebugView == (uint)GodRayDebugView.BrightMask ? brightSrv : raysSrv;
        D3D11Interop.ContextPSSetShaderResources(context, 0, 3, srvs);
        D3D11Interop.ContextPSSetShader(context, psCombine, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);

        D3D11Interop.ContextPSSetShaderResources(context, 0, 3, nullSrvs);
        return true;
    }

    public void ReleaseTargets()
    {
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
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        ReleaseTargets();
        D3D11Interop.SafeRelease(ref psBright);
        D3D11Interop.SafeRelease(ref psBlur1);
        D3D11Interop.SafeRelease(ref psBlur2);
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
        if (!ctx.CompilePixelShader(GodRayShaderSource.Hlsl, "InstantPoseGodRays.hlsl", "PS_BrightPass", out psBright, out var err) ||
            !ctx.CompilePixelShader(GodRayShaderSource.Hlsl, "InstantPoseGodRays.hlsl", "PS_RadialBlur1", out psBlur1, out err) ||
            !ctx.CompilePixelShader(GodRayShaderSource.Hlsl, "InstantPoseGodRays.hlsl", "PS_RadialBlur2", out psBlur2, out err) ||
            !ctx.CompilePixelShader(GodRayShaderSource.Hlsl, "InstantPoseGodRays.hlsl", "PS_Combine", out psCombine, out err))
        {
            Problem = err;
            return false;
        }

        var cbDesc = new D3D11Interop.D3D11BufferDesc
        {
            ByteWidth = (uint)Marshal.SizeOf<GodRayFrameParams>(),
            Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindConstantBuffer,
        };
        var hr = D3D11Interop.DeviceCreateBuffer(device, cbDesc, null, out cbuffer);
        if (hr < 0)
        {
            Problem = $"CreateBuffer (GodRayPass cb) failed: 0x{hr:X8}";
            return false;
        }

        compiled = true;
        return true;
    }

    private bool EnsureTargets(uint width, uint height)
    {
        if (targetWidth == width && targetHeight == height && brightTex != 0 && raysSrv != 0)
            return true;

        ReleaseTargets();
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
        {
            Problem = $"CreateTexture2D (RGBA16F) failed: 0x{hr:X8}";
            return false;
        }

        var rtvDesc = new D3D11Interop.D3D11RenderTargetViewDesc
        {
            Format = D3D11Interop.DxgiFormatR16G16B16A16Float,
            ViewDimension = D3D11Interop.D3D11RtvDimensionTexture2D,
        };
        hr = D3D11Interop.DeviceCreateRenderTargetView(device, tex, &rtvDesc, out rtv);
        if (hr < 0)
        {
            Problem = $"CreateRenderTargetView (RGBA16F) failed: 0x{hr:X8}";
            return false;
        }

        var srvDesc = new D3D11Interop.D3D11ShaderResourceViewDesc
        {
            Format = D3D11Interop.DxgiFormatR16G16B16A16Float,
            ViewDimension = D3D11Interop.D3D11SrvDimensionTexture2D,
            MostDetailedMip = 0,
            MipLevels = 1,
        };
        hr = D3D11Interop.DeviceCreateShaderResourceView(device, tex, &srvDesc, out srv);
        if (hr < 0)
        {
            Problem = $"CreateShaderResourceView (RGBA16F) failed: 0x{hr:X8}";
            return false;
        }

        return true;
    }
}
