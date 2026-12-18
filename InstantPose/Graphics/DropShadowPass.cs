using System.Runtime.InteropServices;
using InstantPose.Game;

namespace InstantPose.Graphics;

/// <summary>
/// Drop Shadow stage (Order 350) running inside <see cref="PostFxPipeline"/> after the Depth Backdrop (so the shadow lands on a replaced
/// background) and before Fog: full-res subject matte, half-res downsample, the outline's dilation (when on), separable blur (skipped for a
/// crisp outline), then a full-res offset composite.
/// </summary>
internal sealed unsafe class DropShadowPass : IPostFxPass
{
    private nint device;
    private bool disposed;
    private bool compiled;
    private nint psMatte;
    private nint psDownsample;
    private nint psBlurH;
    private nint psBlurV;
    private nint psDilateH;
    private nint psDilateV;
    private nint psComposite;
    private nint cbuffer;

    private uint targetWidth;
    private uint targetHeight;
    private nint matteTex, matteRtv, matteSrv;
    private nint halfATex, halfARtv, halfASrv;
    private nint halfBTex, halfBRtv, halfBSrv;

    public string Id => "dropShadow";
    public int Order => 350;
    public string? Problem { get; private set; }

    public bool IsActive(in PostFxFrameData frame) => frame.DropShadowActive && frame.DropShadow.Opacity > 0f && frame.DropShadow.BoxCount > 0;

    public bool ShowsDebugView(in PostFxFrameData frame) => frame.DropShadow.DebugView != 0u;

    public bool Execute(in PostFxExecContext ctx)
    {
        if (disposed || !IsActive(ctx.Frame) || ctx.DepthSrv == 0)
            return false;
        if (!EnsureCompiled(ctx))
            return false;
        if (!EnsureTargets(ctx.Width, ctx.Height))
            return false;
        // Compiled and with its targets: a failure from an earlier frame (a target that couldn't be made) is over.
        Problem = null;

        var cb = ctx.Frame.DropShadow;
        var context = ctx.Context;
        D3D11Interop.ContextUpdateSubresource(context, cbuffer, 0, 0, (nint)(&cb), 0, 0);

        var cbPtr = cbuffer;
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
        D3D11Interop.ContextPSSetConstantBuffers(context, 0, 1, &cbPtr);
        D3D11Interop.ContextPSSetSamplers(context, 0, 2, samplers);
        D3D11Interop.ContextOMSetBlendState(context, ctx.BlendOpaque, blendFactor, 0xFFFFFFFFu);
        D3D11Interop.ContextOMSetDepthStencilState(context, ctx.DepthDisabled, 0);
        D3D11Interop.ContextRSSetState(context, ctx.RasterNone);
        D3D11Interop.ContextRSSetScissorRects(context, 0, null);

        var halfVp = new D3D11Interop.D3D11Viewport { Width = Math.Max(1u, ctx.Width / 2u), Height = Math.Max(1u, ctx.Height / 2u), MaxDepth = 1f };
        var fullVp = new D3D11Interop.D3D11Viewport { Width = ctx.Width, Height = ctx.Height, MaxDepth = 1f };

        var srvs = stackalloc nint[4];
        var nullSrvs = stackalloc nint[4];
        for (var k = 0; k < 4; k++) nullSrvs[k] = 0;
        var rt = stackalloc nint[1];

        // Pass 1: subject matte (full-res)
        D3D11Interop.ContextRSSetViewports(context, 1, &fullVp);
        rt[0] = matteRtv;
        D3D11Interop.ContextOMSetRenderTargets(context, 1, rt, 0);
        srvs[0] = 0;
        srvs[1] = ctx.DepthSrv;
        srvs[2] = 0;
        srvs[3] = 0;
        D3D11Interop.ContextPSSetShaderResources(context, 0, 4, srvs);
        D3D11Interop.ContextPSSetShader(context, psMatte, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);

        // Pass 2: downsample to half-res
        D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
        D3D11Interop.ContextPSSetShaderResources(context, 0, 4, nullSrvs);
        D3D11Interop.ContextRSSetViewports(context, 1, &halfVp);
        rt[0] = halfARtv;
        D3D11Interop.ContextOMSetRenderTargets(context, 1, rt, 0);
        srvs[1] = 0;
        srvs[2] = matteSrv;
        D3D11Interop.ContextPSSetShaderResources(context, 0, 4, srvs);
        D3D11Interop.ContextPSSetShader(context, psDownsample, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);

        // Half-res ping-pong, each pass reading A and writing B or back: the field always ends in A.
        // Outline on: dilate H and V first; a crisp outline (no softness) then skips the soft blur and the composite thresholds A itself.
        var outline = cb.DilateSigmaPx > 0f;
        var crisp = (cb.Flags & (uint)DropShadowFlags.OutlineRemapComposite) != 0;
        if (outline)
        {
            DrawHalf(context, psDilateH, halfASrv, halfBRtv);
            DrawHalf(context, psDilateV, halfBSrv, halfARtv);
        }
        if (!outline || !crisp)
        {
            // Soft blur H (per-tap outline threshold when the outline is on) and V.
            DrawHalf(context, psBlurH, halfASrv, halfBRtv);
            DrawHalf(context, psBlurV, halfBSrv, halfARtv);
        }

        // Last pass: full-res composite onto the linear output
        D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
        D3D11Interop.ContextPSSetShaderResources(context, 0, 4, nullSrvs);
        D3D11Interop.ContextRSSetViewports(context, 1, &fullVp);
        rt[0] = ctx.OutputRtv;
        D3D11Interop.ContextOMSetRenderTargets(context, 1, rt, 0);
        srvs[0] = ctx.InputSrv;
        srvs[1] = ctx.DepthSrv;
        srvs[2] = matteSrv;
        srvs[3] = halfASrv;
        D3D11Interop.ContextPSSetShaderResources(context, 0, 4, srvs);
        D3D11Interop.ContextPSSetShader(context, psComposite, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);

        D3D11Interop.ContextPSSetShaderResources(context, 0, 4, nullSrvs);
        return true;
    }

    /// <summary>One half-res pass: the previous pass's views unbound, <paramref name="source"/> read as the half-res field (t3), <paramref name="target"/> written.</summary>
    private static void DrawHalf(nint context, nint shader, nint source, nint target)
    {
        var nullSrvs = stackalloc nint[4];
        var srvs = stackalloc nint[4];
        for (var k = 0; k < 4; k++)
        {
            nullSrvs[k] = 0;
            srvs[k] = 0;
        }
        srvs[3] = source;
        var rt = target;
        D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
        D3D11Interop.ContextPSSetShaderResources(context, 0, 4, nullSrvs);
        D3D11Interop.ContextOMSetRenderTargets(context, 1, &rt, 0);
        D3D11Interop.ContextPSSetShaderResources(context, 0, 4, srvs);
        D3D11Interop.ContextPSSetShader(context, shader, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);
    }

    public void ReleaseTargets()
    {
        D3D11Interop.SafeRelease(ref matteSrv);
        D3D11Interop.SafeRelease(ref matteRtv);
        D3D11Interop.SafeRelease(ref matteTex);
        D3D11Interop.SafeRelease(ref halfASrv);
        D3D11Interop.SafeRelease(ref halfARtv);
        D3D11Interop.SafeRelease(ref halfATex);
        D3D11Interop.SafeRelease(ref halfBSrv);
        D3D11Interop.SafeRelease(ref halfBRtv);
        D3D11Interop.SafeRelease(ref halfBTex);
        targetWidth = 0;
        targetHeight = 0;
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        ReleaseTargets();
        ReleaseShaders();
        D3D11Interop.SafeRelease(ref cbuffer);
        D3D11Interop.SafeRelease(ref device);
        compiled = false;
    }

    private void ReleaseShaders()
    {
        D3D11Interop.SafeRelease(ref psMatte);
        D3D11Interop.SafeRelease(ref psDownsample);
        D3D11Interop.SafeRelease(ref psBlurH);
        D3D11Interop.SafeRelease(ref psBlurV);
        D3D11Interop.SafeRelease(ref psDilateH);
        D3D11Interop.SafeRelease(ref psDilateV);
        D3D11Interop.SafeRelease(ref psComposite);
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
        if (!ctx.CompilePixelShader(DropShadowShaderSource.Hlsl, "InstantPoseDropShadow.hlsl", "PS_Matte", out psMatte, out var err) ||
            !ctx.CompilePixelShader(DropShadowShaderSource.Hlsl, "InstantPoseDropShadow.hlsl", "PS_Downsample", out psDownsample, out err) ||
            !ctx.CompilePixelShader(DropShadowShaderSource.Hlsl, "InstantPoseDropShadow.hlsl", "PS_BlurH", out psBlurH, out err) ||
            !ctx.CompilePixelShader(DropShadowShaderSource.Hlsl, "InstantPoseDropShadow.hlsl", "PS_BlurV", out psBlurV, out err) ||
            !ctx.CompilePixelShader(DropShadowShaderSource.Hlsl, "InstantPoseDropShadow.hlsl", "PS_DilateH", out psDilateH, out err) ||
            !ctx.CompilePixelShader(DropShadowShaderSource.Hlsl, "InstantPoseDropShadow.hlsl", "PS_DilateV", out psDilateV, out err) ||
            !ctx.CompilePixelShader(DropShadowShaderSource.Hlsl, "InstantPoseDropShadow.hlsl", "PS_Composite", out psComposite, out err))
        {
            // The shaders made before the one that failed are released, so the next frame's retry doesn't leak them.
            ReleaseShaders();
            Problem = err;
            return false;
        }

        var cbDesc = new D3D11Interop.D3D11BufferDesc
        {
            ByteWidth = (uint)Marshal.SizeOf<DropShadowFrameParams>(),
            Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindConstantBuffer,
        };
        var hr = D3D11Interop.DeviceCreateBuffer(device, cbDesc, null, out cbuffer);
        if (hr < 0)
        {
            ReleaseShaders();
            Problem = $"CreateBuffer (DropShadow cb) failed: 0x{hr:X8}";
            return false;
        }

        compiled = true;
        return true;
    }

    private bool EnsureTargets(uint width, uint height)
    {
        if (targetWidth == width && targetHeight == height && matteTex != 0 && halfBSrv != 0)
            return true;

        ReleaseTargets();
        var halfW = Math.Max(1u, width / 2u);
        var halfH = Math.Max(1u, height / 2u);
        if (!CreateTarget(width, height, out matteTex, out matteRtv, out matteSrv) ||
            !CreateTarget(halfW, halfH, out halfATex, out halfARtv, out halfASrv) ||
            !CreateTarget(halfW, halfH, out halfBTex, out halfBRtv, out halfBSrv))
            return false;

        targetWidth = width;
        targetHeight = height;
        return true;
    }

    private bool CreateTarget(uint width, uint height, out nint tex, out nint rtv, out nint srv)
    {
        const uint format = D3D11Interop.DxgiFormatR16G16Float;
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
            Problem = $"CreateTexture2D (DropShadow {width}x{height}) failed: 0x{hr:X8}";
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
            Problem = $"CreateRenderTargetView (DropShadow) failed: 0x{hr:X8}";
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
            Problem = $"CreateShaderResourceView (DropShadow) failed: 0x{hr:X8}";
            return false;
        }

        return true;
    }
}
