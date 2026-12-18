using System.Runtime.InteropServices;
using InstantPose.Game;

namespace InstantPose.Graphics;

/// <summary>
/// Deferred Shader PBR Lights stage (Order 120) reading FFXIV's captured World(+) G-Buffer + depth
/// inside <see cref="PostFxPipeline"/>. Supports up to 24 Point, Spot &amp; Area Softbox lights.
/// </summary>
internal sealed unsafe class ShaderLightsPass : IPostFxPass
{
    private nint device;
    private bool disposed;
    private bool compiled;
    private nint psLights;
    private nint cbuffer;

    public string Id => "shaderLights";
    public int Order => 120;
    public string? Problem { get; private set; }

    public bool IsActive(in PostFxFrameData frame) =>
        frame.ShaderLightsActive && frame.HasDepth && frame.ShaderLights.LightCount > 0;

    public bool ShowsDebugView(in PostFxFrameData frame) => frame.ShaderLights.DebugView != 0u;

    public bool NeedsGBuffer(in PostFxFrameData frame) => true;

    public bool Execute(in PostFxExecContext ctx)
    {
        if (disposed || !IsActive(ctx.Frame) || ctx.DepthSrv == 0 ||
            ctx.GBufNormalSrv == 0 || ctx.GBufMaterialSrv == 0 || ctx.GBufAlbedoSrv == 0)
            return false;
        if (!EnsureCompiled(ctx))
            return false;

        var cb = ctx.Frame.ShaderLights;
        cb.GBufScale = new System.Numerics.Vector2(
            ctx.GBufferScale.X > 0.01f ? ctx.GBufferScale.X : 1f,
            ctx.GBufferScale.Y > 0.01f ? ctx.GBufferScale.Y : 1f);
        cb.Flags |= (uint)ShaderLightsFlags.HasGBuffer;
        if (ctx.SolidDepthSrv != 0)
            cb.Flags |= (uint)ShaderLightsFlags.HasSolidDepth;
        var hasHairGBuf = ctx.HairGBufNormalSrv != 0 && ctx.HairGBufMaterialSrv != 0 && ctx.HairGBufAlbedoSrv != 0;
        if (hasHairGBuf)
            cb.Flags |= (uint)ShaderLightsFlags.HasHairGBuffer;

        var context = ctx.Context;
        D3D11Interop.ContextUpdateSubresource(context, cbuffer, 0, 0, (nint)(&cb), 0, 0);

        var cbPtr = cbuffer;
        var samplers = stackalloc nint[2];
        samplers[0] = ctx.SamplerLinear;
        samplers[1] = ctx.SamplerPoint;
        var blendFactor = stackalloc float[4];
        blendFactor[0] = 0f; blendFactor[1] = 0f; blendFactor[2] = 0f; blendFactor[3] = 0f;
        var vp = new D3D11Interop.D3D11Viewport { Width = ctx.Width, Height = ctx.Height, MaxDepth = 1f };
        var srvs = stackalloc nint[9];
        srvs[0] = ctx.InputSrv;
        srvs[1] = ctx.DepthSrv;
        srvs[2] = ctx.GBufNormalSrv;
        srvs[3] = ctx.GBufMaterialSrv;
        srvs[4] = ctx.GBufAlbedoSrv;
        srvs[5] = ctx.SolidDepthSrv != 0 ? ctx.SolidDepthSrv : ctx.DepthSrv;
        srvs[6] = ctx.HairGBufNormalSrv;
        srvs[7] = ctx.HairGBufMaterialSrv;
        srvs[8] = ctx.HairGBufAlbedoSrv;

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
        D3D11Interop.ContextRSSetViewports(context, 1, &vp);
        var rtv = ctx.OutputRtv;
        D3D11Interop.ContextOMSetRenderTargets(context, 1, &rtv, 0);
        D3D11Interop.ContextPSSetShaderResources(context, 0, 9, srvs);
        D3D11Interop.ContextPSSetShader(context, psLights, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);

        return true;
    }

    public void ReleaseTargets() { }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        D3D11Interop.SafeRelease(ref psLights);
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
        if (!ctx.CompilePixelShader(ShaderLightsShaderSource.Hlsl, "InstantPoseShaderLights.hlsl", "PS_ShaderLights", out psLights, out var err))
        {
            Problem = err;
            return false;
        }

        var cbDesc = new D3D11Interop.D3D11BufferDesc
        {
            ByteWidth = (uint)sizeof(ShaderLightsFrameParams),
            Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindConstantBuffer,
        };
        var hr = D3D11Interop.DeviceCreateBuffer(device, cbDesc, null, out cbuffer);
        if (hr < 0)
        {
            Problem = $"CreateBuffer (ShaderLights cb) failed: 0x{hr:X8}";
            return false;
        }

        compiled = true;
        return true;
    }
}
