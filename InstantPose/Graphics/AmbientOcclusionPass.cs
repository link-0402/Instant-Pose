using System.Numerics;
using System.Runtime.InteropServices;
using InstantPose.Game;

namespace InstantPose.Graphics;

/// <summary>
/// Contact shadows (Order 110, before shader lights and SSGI so their added light isn't darkened) running inside
/// <see cref="PostFxPipeline"/>: visibility-bitmask AO at render resolution (half of it on Performance), three edge-aware
/// a-trous passes, accumulation over frames while the camera holds still, and a depth- and normal-aware upsample into the
/// composite. See <see cref="AmbientOcclusionShaderSource"/>.
/// </summary>
internal sealed unsafe class AmbientOcclusionPass : IPostFxPass
{
    private const int MaxBlendFrames = 16;
    private const int SrvCount = 10;

    private nint device;
    private bool disposed;
    private bool compiled;
    private bool compileFailed;
    private nint psMain;
    private nint psAtrous1;
    private nint psAtrous2;
    private nint psAtrous4;
    private nint psTemporal;
    private nint psComposite;
    private nint cbuffer;

    private uint aoWidth;
    private uint aoHeight;
    private nint texA, rtvA, srvA;
    private nint texB, rtvB, srvB;
    private readonly nint[] histTex = new nint[2];
    private readonly nint[] histRtv = new nint[2];
    private readonly nint[] histSrv = new nint[2];
    private int histWritten;

    private int accumulated;
    private long lastFrameIndex = -1;
    private HistoryKey? lastKey;

    public string Id => "ambientOcclusion";
    public int Order => 110;
    public string? Problem { get; private set; }

    /// <summary>Frames in the history, this one included; 1 right after a reset.</summary>
    public int AccumulatedFrames => accumulated;

    /// <summary>The last drawn frame started its history over (camera or settings changed, or AO missed a frame).</summary>
    public bool LastHistoryReset { get; private set; }

    public void ResetHistory()
    {
        accumulated = 0;
        lastKey = null;
    }

    public bool IsActive(in PostFxFrameData frame) => frame.AmbientOcclusionActive && frame.HasDepth;

    public bool ShowsDebugView(in PostFxFrameData frame) =>
        DepthLightingSettings.IsAoView((DepthLightDebugView)frame.AmbientOcclusion.DebugView);

    public bool Execute(in PostFxExecContext ctx)
    {
        if (disposed || !IsActive(ctx.Frame) || ctx.DepthSrv == 0)
            return false;
        if (!EnsureCompiled(ctx))
            return false;
        // A failed target creation is reported for the frame it happened in, not forever.
        Problem = null;

        var cb = ctx.Frame.AmbientOcclusion;
        var (aoW, aoH) = TargetSize(ctx, cb.DepthScale, (cb.Flags & (uint)AoFlags.HalfRes) != 0);
        if (!EnsureTargets(aoW, aoH))
            return false;

        cb.OutSize = new Vector2(ctx.Width, ctx.Height);
        cb.InvOutSize = new Vector2(1f / ctx.Width, 1f / ctx.Height);
        cb.AoSize = new Vector2(aoW, aoH);
        cb.InvAoSize = new Vector2(1f / aoW, 1f / aoH);
        if (ctx.GBufNormalSrv != 0 || ctx.GBufAlbedoSrv != 0)
        {
            cb.GBufScaleX = ctx.GBufferScale.X > 0.01f ? ctx.GBufferScale.X : 1f;
            cb.GBufScaleY = ctx.GBufferScale.Y > 0.01f ? ctx.GBufferScale.Y : 1f;
        }
        if (ctx.GBufNormalSrv != 0)
            cb.Flags |= (uint)AoFlags.UseGBufferNormals;
        if (ctx.GBufAlbedoSrv != 0)
            cb.Flags |= (uint)AoFlags.HasAlbedo;
        if (ctx.HairGBufNormalSrv != 0 || ctx.HairGBufAlbedoSrv != 0)
        {
            cb.HairGBufScaleX = ctx.HairGBufferScale.X > 0.01f ? ctx.HairGBufferScale.X : cb.GBufScaleX;
            cb.HairGBufScaleY = ctx.HairGBufferScale.Y > 0.01f ? ctx.HairGBufferScale.Y : cb.GBufScaleY;
        }
        if (ctx.HairGBufNormalSrv != 0)
            cb.Flags |= (uint)AoFlags.UseHairGBuffer;
        if (ctx.HairGBufAlbedoSrv != 0)
            cb.Flags |= (uint)AoFlags.HasHairAlbedo;
        var hasSolid = ctx.SolidDepthSrv != 0 && ctx.SolidDepthSrv != ctx.DepthSrv;
        if (hasSolid)
            cb.Flags |= (uint)AoFlags.HasSolidDepth;

        // Without motion vectors the history only holds while nothing that shapes the raw AO changes, and only over
        // consecutive frames: a frame without AO (bypass, a G-Buffer view, a failed draw) leaves it behind the scene.
        var key = new HistoryKey(ctx.Frame.View, ctx.Frame.Projection, aoW, aoH, cb.DepthScale, cb.RadiusMeters,
            cb.ThicknessMeters, cb.Slices, cb.Steps, cb.Flags, ctx.DepthSrv);
        var reset = ctx.FrameIndex != lastFrameIndex + 1 || lastKey is not { } last || !last.Matches(key);
        if (reset)
            accumulated = 0;
        LastHistoryReset = reset;
        lastFrameIndex = ctx.FrameIndex;
        lastKey = key;
        accumulated = Math.Min(accumulated + 1, 1 << 20);
        cb.NoiseIndex = (accumulated - 1) % 64;
        cb.TemporalBlend = MathF.Max(1f / accumulated, 1f / MaxBlendFrames);
        cb.HistoryValid = accumulated > 1 ? 1f : 0f;

        var context = ctx.Context;
        D3D11Interop.ContextUpdateSubresource(context, cbuffer, 0, 0, (nint)(&cb), 0, 0);

        var cbPtr = cbuffer;
        var samplers = stackalloc nint[2];
        samplers[0] = ctx.SamplerLinear;
        samplers[1] = ctx.SamplerPoint;
        var blendFactor = stackalloc float[4];
        for (var k = 0; k < 4; k++) blendFactor[k] = 0f;
        var srvs = stackalloc nint[SrvCount];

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

        var aoVp = new D3D11Interop.D3D11Viewport { Width = aoW, Height = aoH, MaxDepth = 1f };
        var fullVp = new D3D11Interop.D3D11Viewport { Width = ctx.Width, Height = ctx.Height, MaxDepth = 1f };
        D3D11Interop.ContextRSSetViewports(context, 1, &aoVp);

        var depthSrv = ctx.DepthSrv;
        var solidSrv = hasSolid ? ctx.SolidDepthSrv : ctx.DepthSrv;
        var normalSrv = ctx.GBufNormalSrv;
        var hairNormalSrv = ctx.HairGBufNormalSrv;
        var hairAlbedoSrv = ctx.HairGBufAlbedoSrv;
        void Clear(nint* s)
        {
            for (var k = 0; k < SrvCount; k++) s[k] = 0;
            s[0] = depthSrv;
            s[1] = solidSrv;
            s[2] = normalSrv;
            s[3] = hairNormalSrv;
        }

        // 1. Raw AO and its guide -> A
        Clear(srvs);
        Draw(context, rtvA, psMain, srvs);

        // 2. A-trous at 1, 2 and 4 texels: A -> B -> the history target written next -> B. A keeps the raw AO, whose
        // spread the temporal pass reads.
        var read = histWritten;
        var write = 1 - histWritten;
        Clear(srvs);
        srvs[4] = srvA;
        Draw(context, rtvB, psAtrous1, srvs);
        srvs[4] = srvB;
        Draw(context, histRtv[write], psAtrous2, srvs);
        srvs[4] = histSrv[write];
        Draw(context, rtvB, psAtrous4, srvs);

        // 3. Accumulate B with the previous history into the other history target
        Clear(srvs);
        srvs[4] = srvB;
        srvs[5] = histSrv[read];
        srvs[9] = srvA;
        Draw(context, histRtv[write], psTemporal, srvs);
        histWritten = write;

        // 4. Upsample and composite onto the output
        D3D11Interop.ContextRSSetViewports(context, 1, &fullVp);
        Clear(srvs);
        srvs[4] = histSrv[write];
        srvs[6] = ctx.InputSrv;
        srvs[7] = ctx.GBufAlbedoSrv;
        srvs[8] = hairAlbedoSrv;
        Draw(context, ctx.OutputRtv, psComposite, srvs);
        return true;
    }

    private static void Draw(nint context, nint rtv, nint ps, nint* srvs)
    {
        var rt = rtv;
        D3D11Interop.ContextOMSetRenderTargets(context, 1, &rt, 0);
        D3D11Interop.ContextPSSetShaderResources(context, 0, SrvCount, srvs);
        D3D11Interop.ContextPSSetShader(context, ps, null, 0);
        D3D11Interop.ContextDraw(context, 3, 0);
        var nulls = stackalloc nint[SrvCount];
        for (var k = 0; k < SrvCount; k++) nulls[k] = 0;
        D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
        D3D11Interop.ContextPSSetShaderResources(context, 0, SrvCount, nulls);
    }

    /// <summary>The render resolution (the depth's active sub-rect, at most the output size), halved on Performance.</summary>
    private static (uint W, uint H) TargetSize(in PostFxExecContext ctx, Vector2 depthScale, bool half)
    {
        var w = ctx.DepthWidth > 0 ? Math.Min(ctx.Width, (uint)MathF.Round(ctx.DepthWidth * depthScale.X)) : ctx.Width;
        var h = ctx.DepthHeight > 0 ? Math.Min(ctx.Height, (uint)MathF.Round(ctx.DepthHeight * depthScale.Y)) : ctx.Height;
        if (half)
        {
            w = (w + 1u) / 2u;
            h = (h + 1u) / 2u;
        }
        return (Math.Max(1u, w), Math.Max(1u, h));
    }

    public void ReleaseTargets()
    {
        D3D11Interop.SafeRelease(ref srvA);
        D3D11Interop.SafeRelease(ref rtvA);
        D3D11Interop.SafeRelease(ref texA);
        D3D11Interop.SafeRelease(ref srvB);
        D3D11Interop.SafeRelease(ref rtvB);
        D3D11Interop.SafeRelease(ref texB);
        for (var k = 0; k < 2; k++)
        {
            D3D11Interop.SafeRelease(ref histSrv[k]);
            D3D11Interop.SafeRelease(ref histRtv[k]);
            D3D11Interop.SafeRelease(ref histTex[k]);
        }
        aoWidth = 0;
        aoHeight = 0;
        ResetHistory();
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        ReleaseTargets();
        ReleaseShaders();
        D3D11Interop.SafeRelease(ref device);
        compiled = false;
    }

    private void ReleaseShaders()
    {
        D3D11Interop.SafeRelease(ref psMain);
        D3D11Interop.SafeRelease(ref psAtrous1);
        D3D11Interop.SafeRelease(ref psAtrous2);
        D3D11Interop.SafeRelease(ref psAtrous4);
        D3D11Interop.SafeRelease(ref psTemporal);
        D3D11Interop.SafeRelease(ref psComposite);
        D3D11Interop.SafeRelease(ref cbuffer);
    }

    /// <summary>Compiles once. A failure releases what was made, stays reported and isn't retried every frame (the source
    /// is a constant, so a retry would fail the same way on the render thread).</summary>
    private bool EnsureCompiled(in PostFxExecContext ctx)
    {
        if (compiled)
            return true;
        if (compileFailed)
            return false;
        if (device == 0)
        {
            D3D11Interop.AddRef(ctx.Device);
            device = ctx.Device;
        }

        const string src = AmbientOcclusionShaderSource.Hlsl;
        const string name = "InstantPoseAmbientOcclusion.hlsl";
        string? problem = null;
        if (!ctx.CompilePixelShader(src, name, "PS_AoMain", out psMain, out var err) ||
            !ctx.CompilePixelShader(src, name, "PS_Atrous1", out psAtrous1, out err) ||
            !ctx.CompilePixelShader(src, name, "PS_Atrous2", out psAtrous2, out err) ||
            !ctx.CompilePixelShader(src, name, "PS_Atrous4", out psAtrous4, out err) ||
            !ctx.CompilePixelShader(src, name, "PS_Temporal", out psTemporal, out err) ||
            !ctx.CompilePixelShader(src, name, "PS_AoComposite", out psComposite, out err))
        {
            problem = err;
        }
        else
        {
            var cbDesc = new D3D11Interop.D3D11BufferDesc
            {
                ByteWidth = (uint)Marshal.SizeOf<AoFrameParams>(),
                Usage = D3D11Interop.D3D11UsageDefault,
                BindFlags = D3D11Interop.D3D11BindConstantBuffer,
            };
            var hr = D3D11Interop.DeviceCreateBuffer(device, cbDesc, null, out cbuffer);
            if (hr < 0)
                problem = $"CreateBuffer (AO cb) failed: 0x{hr:X8}";
        }

        if (problem != null)
        {
            ReleaseShaders();
            compileFailed = true;
            Problem = problem;
            return false;
        }

        compiled = true;
        return true;
    }

    private bool EnsureTargets(uint width, uint height)
    {
        if (aoWidth == width && aoHeight == height && srvA != 0)
            return true;

        ReleaseTargets();
        if (!CreateTarget(width, height, out texA, out rtvA, out srvA) ||
            !CreateTarget(width, height, out texB, out rtvB, out srvB) ||
            !CreateTarget(width, height, out histTex[0], out histRtv[0], out histSrv[0]) ||
            !CreateTarget(width, height, out histTex[1], out histRtv[1], out histSrv[1]))
        {
            ReleaseTargets();
            return false;
        }

        aoWidth = width;
        aoHeight = height;
        return true;
    }

    private bool CreateTarget(uint width, uint height, out nint tex, out nint rtv, out nint srv)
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
            Problem = $"CreateTexture2D (AO RGBA16F) failed: 0x{hr:X8}";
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
            Problem = $"CreateRenderTargetView (AO RGBA16F) failed: 0x{hr:X8}";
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
            Problem = $"CreateShaderResourceView (AO RGBA16F) failed: 0x{hr:X8}";
            return false;
        }

        return true;
    }

    /// <summary>What the history was accumulated under; any change starts it over.</summary>
    private readonly record struct HistoryKey(
        Matrix4x4 View, Matrix4x4 Projection, uint Width, uint Height, Vector2 DepthScale, float Radius, float Thickness,
        uint Slices, uint Steps, uint Flags, nint DepthSrv)
    {
        public bool Matches(in HistoryKey other) =>
            Width == other.Width && Height == other.Height && DepthScale == other.DepthScale && Radius == other.Radius &&
            Thickness == other.Thickness && Slices == other.Slices && Steps == other.Steps && Flags == other.Flags &&
            DepthSrv == other.DepthSrv && Near(View, other.View, false) && Near(Projection, other.Projection, true);

        /// <param name="skipJitter">Leave out M31 and M32, where DLSS and TAA put their per-frame sub-pixel offsets; the
        /// history would otherwise start over every frame.</param>
        private static bool Near(Matrix4x4 a, Matrix4x4 b, bool skipJitter)
        {
            for (var r = 0; r < 4; r++)
            {
                for (var c = 0; c < 4; c++)
                {
                    if (skipJitter && r == 2 && c < 2)
                        continue;
                    var x = a[r, c];
                    if (MathF.Abs(x - b[r, c]) > 1e-4f * MathF.Max(1f, MathF.Abs(x)))
                        return false;
                }
            }
            return true;
        }
    }
}
