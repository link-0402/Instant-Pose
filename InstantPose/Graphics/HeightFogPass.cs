using System.Runtime.InteropServices;
using InstantPose.Game;

namespace InstantPose.Graphics;

/// <summary>
/// World-Space Height Fog, Volumetric Mist &amp; Light Scattering stage (Order 400) running inside <see cref="PostFxPipeline"/>.
/// </summary>
internal sealed unsafe class HeightFogPass : IPostFxPass
{
    private nint device;
    private bool disposed;
    private bool compiled;
    private nint psFog;
    private nint cbuffer;

    public string Id => "fog";
    public int Order => 400;
    public string? Problem { get; private set; }

    public bool IsActive(in PostFxFrameData frame) => frame.HeightFogActive && frame.HeightFog.MaxOpacity > 0f;

    public bool ShowsDebugView(in PostFxFrameData frame) => frame.HeightFog.DebugView != 0u;

    public bool Execute(in PostFxExecContext ctx)
    {
        if (disposed || !IsActive(ctx.Frame))
            return false;
        if (!EnsureCompiled(ctx))
            return false;

        var cb = ctx.Frame.HeightFog;
        var context = ctx.Context;
        D3D11Interop.ContextUpdateSubresource(context, cbuffer, 0, 0, (nint)(&cb), 0, 0);

        var fullVp = new D3D11Interop.D3D11Viewport { Width = ctx.Width, Height = ctx.Height, MaxDepth = 1f };
        var samplers = stackalloc nint[2];
        samplers[0] = ctx.SamplerLinear;
        samplers[1] = ctx.SamplerPoint;
        var blendFactor = stackalloc float[4];
        blendFactor[0] = 0f;
        blendFactor[1] = 0f;
        blendFactor[2] = 0f;
        blendFactor[3] = 0f;
        var cbPtr = cbuffer;
        var rtv = ctx.OutputRtv;
        var srvs = stackalloc nint[2];
        srvs[0] = ctx.InputSrv;
        srvs[1] = ctx.DepthSrv;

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
        D3D11Interop.ContextRSSetViewports(context, 1, &fullVp);
        D3D11Interop.ContextOMSetRenderTargets(context, 1, &rtv, 0);
        D3D11Interop.ContextPSSetShaderResources(context, 0, 2, srvs);
        D3D11Interop.ContextPSSetShader(context, psFog, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);

        return true;
    }

    public void ReleaseTargets()
    {
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        D3D11Interop.SafeRelease(ref psFog);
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
        if (!ctx.CompilePixelShader(HeightFogShaderSource.Hlsl, "InstantPoseHeightFog.hlsl", "PS_HeightFog", out psFog, out var err))
        {
            Problem = err;
            return false;
        }

        var cbDesc = new D3D11Interop.D3D11BufferDesc
        {
            ByteWidth = (uint)Marshal.SizeOf<HeightFogFrameParams>(),
            Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindConstantBuffer,
        };
        var hr = D3D11Interop.DeviceCreateBuffer(device, cbDesc, null, out cbuffer);
        if (hr < 0)
        {
            Problem = $"CreateBuffer (HeightFog cb) failed: 0x{hr:X8}";
            return false;
        }

        compiled = true;
        return true;
    }
}
