using System.Runtime.InteropServices;
using InstantPose.Game;

namespace InstantPose.Graphics;

/// <summary>
/// Silhouette rim light stage (Order 200) running inside <see cref="PostFxPipeline"/>; also draws the Normals and Rim only views.
/// The contact shadows run earlier, in <see cref="AmbientOcclusionPass"/>.
/// </summary>
internal sealed unsafe class DepthLightingPass : IPostFxPass
{
    private nint device;
    private bool disposed;
    private bool compiled;
    private nint psCombine;
    private nint cbuffer;

    public string Id => "depthLight";
    public int Order => 200;
    public string? Problem { get; private set; }

    public bool IsActive(in PostFxFrameData frame) => frame.DepthLightingActive && frame.HasDepth;

    public bool ShowsDebugView(in PostFxFrameData frame) =>
        DepthLightingSettings.IsRimView((DepthLightDebugView)frame.DepthLighting.DebugView);

    public bool Execute(in PostFxExecContext ctx)
    {
        if (disposed || !IsActive(ctx.Frame) || ctx.DepthSrv == 0)
            return false;
        if (!EnsureCompiled(ctx))
            return false;

        var cb = ctx.Frame.DepthLighting;
        if (ctx.GBufNormalSrv != 0)
        {
            cb.Flags |= (uint)DepthLightFlags.UseGBufferNormals;
            cb.GBufScaleX = ctx.GBufferScale.X > 0.01f ? ctx.GBufferScale.X : 1f;
            cb.GBufScaleY = ctx.GBufferScale.Y > 0.01f ? ctx.GBufferScale.Y : 1f;
        }
        if (ctx.HairGBufNormalSrv != 0)
        {
            cb.Flags |= (uint)DepthLightFlags.UseHairGBuffer;
            cb.HairGBufScaleX = ctx.HairGBufferScale.X > 0.01f ? ctx.HairGBufferScale.X : cb.GBufScaleX;
            cb.HairGBufScaleY = ctx.HairGBufferScale.Y > 0.01f ? ctx.HairGBufferScale.Y : cb.GBufScaleY;
        }
        if (ctx.SolidDepthSrv != 0)
            cb.Flags |= (uint)DepthLightFlags.HasSolidDepth;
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
        var nullSrvs = stackalloc nint[6];
        for (var k = 0; k < 6; k++) nullSrvs[k] = 0;
        var srvs = stackalloc nint[6];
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
        D3D11Interop.ContextRSSetViewports(context, 1, &fullVp);

        var rt = ctx.OutputRtv;
        D3D11Interop.ContextOMSetRenderTargets(context, 1, &rt, 0);
        srvs[0] = ctx.InputSrv;
        srvs[1] = ctx.DepthSrv;
        srvs[2] = 0;
        srvs[3] = ctx.GBufNormalSrv;
        srvs[4] = ctx.HairGBufNormalSrv;
        srvs[5] = ctx.SolidDepthSrv != 0 ? ctx.SolidDepthSrv : ctx.DepthSrv;
        D3D11Interop.ContextPSSetShaderResources(context, 0, 6, srvs);
        D3D11Interop.ContextPSSetShader(context, psCombine, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);

        D3D11Interop.ContextPSSetShaderResources(context, 0, 6, nullSrvs);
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
        if (!ctx.CompilePixelShader(DepthLightingShaderSource.Hlsl, "InstantPoseDepthLighting.hlsl", "PS_DepthLightCombine", out psCombine, out var err))
        {
            Problem = err;
            return false;
        }

        var cbDesc = new D3D11Interop.D3D11BufferDesc
        {
            ByteWidth = (uint)Marshal.SizeOf<DepthLightingFrameParams>(),
            Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindConstantBuffer,
        };
        var hr = D3D11Interop.DeviceCreateBuffer(device, cbDesc, null, out cbuffer);
        if (hr < 0)
        {
            Problem = $"CreateBuffer (DepthLighting cb) failed: 0x{hr:X8}";
            return false;
        }

        compiled = true;
        return true;
    }
}
