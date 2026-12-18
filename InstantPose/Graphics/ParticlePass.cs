using System.Runtime.InteropServices;
using InstantPose.Game;

namespace InstantPose.Graphics;

/// <summary>
/// Zero-vertex-buffer instanced Depth-Occluded Atmospheric GPU Particles stage (Order 500)
/// running inside <see cref="PostFxPipeline"/> before Bloom and Bokeh DoF.
/// </summary>
internal sealed unsafe class ParticlePass : IPostFxPass
{
    private readonly BackdropTextureCache spriteCache = new();
    private nint device;
    private bool disposed;
    private bool compiled;
    private nint psCopy;
    private nint vsParticle;
    private nint psParticle;
    private nint cbuffer;

    public string Id => "particles";
    public int Order => 500;
    public string? Problem { get; private set; }
    public bool HasLoadedSprite => spriteCache.HasTexture;

    public bool IsActive(in PostFxFrameData frame) =>
        frame.ParticlesActive && frame.Particles.Opacity > 0f && frame.Particles.Count > 0;

    public bool ShowsDebugView(in PostFxFrameData frame) => frame.Particles.DebugView != 0u;

    public bool Execute(in PostFxExecContext ctx)
    {
        if (disposed || !IsActive(ctx.Frame))
            return false;
        if (!EnsureCompiled(ctx))
            return false;

        var cb = ctx.Frame.Particles;
        nint spriteSrv = 0;
        if (!string.IsNullOrEmpty(ctx.Frame.ParticleSpritePath))
        {
            if (spriteCache.EnsureLoaded(ctx.Device, ctx.Frame.ParticleSpritePath, out var loadedSrv, out _, out _))
            {
                spriteSrv = loadedSrv;
                cb.Flags |= (uint)ParticleFlags.HasSprite;
            }
            else
            {
                cb.Flags &= ~(uint)ParticleFlags.HasSprite;
            }
            Problem = spriteCache.Problem;
        }
        else
        {
            spriteCache.Clear();
            cb.Flags &= ~(uint)ParticleFlags.HasSprite;
            Problem = null;
        }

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
        var fullVp = new D3D11Interop.D3D11Viewport { Width = ctx.Width, Height = ctx.Height, MaxDepth = 1f };
        var rtv = ctx.OutputRtv;
        var srvs = stackalloc nint[3];

        // Pass 1: Copy InputSrv -> OutputRtv (or clear to black in ParticlesOnly)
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
        srvs[0] = ctx.InputSrv;
        srvs[1] = 0;
        srvs[2] = 0;
        D3D11Interop.ContextPSSetShaderResources(context, 0, 3, srvs);
        D3D11Interop.ContextPSSetShader(context, psCopy, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);

        // Pass 2: DrawInstanced particle quads directly onto OutputRtv
        var additive = (cb.Flags & (uint)ParticleFlags.Additive) != 0;
        D3D11Interop.ContextOMSetBlendState(context, additive ? ctx.BlendAdditive : ctx.BlendAlpha, blendFactor, 0xFFFFFFFFu);
        D3D11Interop.ContextVSSetShader(context, vsParticle, null, 0);
        D3D11Interop.ContextVSSetConstantBuffers(context, 0, 1, &cbPtr);
        srvs[0] = 0;
        srvs[1] = ctx.DepthSrv;
        srvs[2] = spriteSrv;
        D3D11Interop.ContextPSSetShaderResources(context, 0, 3, srvs);
        D3D11Interop.ContextPSSetShader(context, psParticle, null, 0);
        D3D11Interop.ContextDrawInstanced(context, 6, cb.Count, 0, 0);

        return true;
    }

    public void ReleaseTargets() => spriteCache.Clear();

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        spriteCache.Dispose();
        D3D11Interop.SafeRelease(ref psCopy);
        D3D11Interop.SafeRelease(ref vsParticle);
        D3D11Interop.SafeRelease(ref psParticle);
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
        if (!ctx.CompilePixelShader(ParticleShaderSource.Hlsl, "InstantPoseParticles.hlsl", "PS_CopyInput", out psCopy, out var err) ||
            !ctx.CompileVertexShader(ParticleShaderSource.Hlsl, "InstantPoseParticles.hlsl", "VS_Particle", out vsParticle, out err) ||
            !ctx.CompilePixelShader(ParticleShaderSource.Hlsl, "InstantPoseParticles.hlsl", "PS_Particle", out psParticle, out err))
        {
            Problem = err;
            return false;
        }

        var cbDesc = new D3D11Interop.D3D11BufferDesc
        {
            ByteWidth = (uint)Marshal.SizeOf<ParticleFrameParams>(),
            Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindConstantBuffer,
        };
        var hr = D3D11Interop.DeviceCreateBuffer(device, cbDesc, null, out cbuffer);
        if (hr < 0)
        {
            Problem = $"CreateBuffer (Particles cb) failed: 0x{hr:X8}";
            return false;
        }

        compiled = true;
        return true;
    }
}
