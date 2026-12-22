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

    // Mid-frame prototype only, made on its first use.
    private bool toGameReady;
    private bool toGameFailed;
    private nint psToGame;
    private nint blendToGameReplace;
    private nint blendToGameMultiply;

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
        if (!Accumulate(ctx))
            return false;

        // 4. Upsample and composite onto the output
        var fullVp = new D3D11Interop.D3D11Viewport { Width = ctx.Width, Height = ctx.Height, MaxDepth = 1f };
        D3D11Interop.ContextRSSetViewports(ctx.Context, 1, &fullVp);
        var srvs = stackalloc nint[SrvCount];
        Guides(ctx, srvs);
        srvs[4] = histSrv[histWritten];
        srvs[6] = ctx.InputSrv;
        srvs[7] = ctx.GBufAlbedoSrv;
        srvs[8] = ctx.HairGBufAlbedoSrv;
        Draw(ctx.Context, ctx.OutputRtv, psComposite, srvs);
        return true;
    }

    /// <summary>
    /// Mid-frame (debug prototype): runs the AO into the history as <see cref="Execute"/> does, then writes it into the game's
    /// AO texture over <see cref="GameAoTexture.ValidRect"/> instead of compositing it: RGB only (never A), replacing the
    /// game's AO or, with <paramref name="multiply"/>, multiplying it, both only as far as ours applies (not on hair, the sky
    /// or past the distance fade). The caller keeps the game's state around it.
    /// </summary>
    public bool ExecuteToGame(in PostFxExecContext ctx, nint gameAoRtv, uint gameAoWidth, uint gameAoHeight, bool multiply)
    {
        if (gameAoRtv == 0 || gameAoWidth == 0 || gameAoHeight == 0 || !EnsureToGame(ctx) || !Accumulate(ctx))
            return false;

        var (renderW, renderH) = TargetSize(ctx, ctx.Frame.AmbientOcclusion.DepthScale, half: false);
        var (vpW, vpH) = GameAoTexture.ValidRect(renderW, renderH, gameAoWidth, gameAoHeight);
        var vp = new D3D11Interop.D3D11Viewport { Width = vpW, Height = vpH, MaxDepth = 1f };
        var blendFactor = stackalloc float[4];
        for (var k = 0; k < 4; k++) blendFactor[k] = 0f;
        D3D11Interop.ContextOMSetBlendState(ctx.Context, multiply ? blendToGameMultiply : blendToGameReplace, blendFactor, 0xFFFFFFFFu);
        D3D11Interop.ContextRSSetViewports(ctx.Context, 1, &vp);
        var srvs = stackalloc nint[SrvCount];
        Guides(ctx, srvs);
        srvs[4] = histSrv[histWritten];
        Draw(ctx.Context, gameAoRtv, psToGame, srvs);
        return true;
    }

    /// <summary>Steps 1-3: the raw AO, the a-trous passes and the temporal accumulation into the history target that
    /// <see cref="histWritten"/> then names. Leaves the AO constants, samplers and fullscreen state bound.</summary>
    private bool Accumulate(in PostFxExecContext ctx)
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
        // Already accumulated this frame (a mid-frame draw the composite didn't take): composite that history, don't add to it.
        var sameFrame = accumulated > 0 && ctx.FrameIndex == lastFrameIndex && lastKey is { } prev && prev.Matches(key);
        if (!sameFrame)
        {
            var reset = ctx.FrameIndex != lastFrameIndex + 1 || lastKey is not { } last || !last.Matches(key);
            if (reset)
                accumulated = 0;
            LastHistoryReset = reset;
            lastFrameIndex = ctx.FrameIndex;
            lastKey = key;
            accumulated = Math.Min(accumulated + 1, 1 << 20);
        }
        cb.NoiseIndex = NoiseIndex(accumulated, ctx.FrameIndex, ctx.Frame.Averaged);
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

        if (sameFrame)
            return true;

        var aoVp = new D3D11Interop.D3D11Viewport { Width = aoW, Height = aoH, MaxDepth = 1f };
        D3D11Interop.ContextRSSetViewports(context, 1, &aoVp);

        // 1. Raw AO and its guide -> A
        Guides(ctx, srvs);
        Draw(context, rtvA, psMain, srvs);

        // 2. A-trous at 1, 2 and 4 texels: A -> B -> the history target written next -> B. A keeps the raw AO, whose
        // spread the temporal pass reads.
        var read = histWritten;
        var write = 1 - histWritten;
        Guides(ctx, srvs);
        srvs[4] = srvA;
        Draw(context, rtvB, psAtrous1, srvs);
        srvs[4] = srvB;
        Draw(context, histRtv[write], psAtrous2, srvs);
        srvs[4] = histSrv[write];
        Draw(context, rtvB, psAtrous4, srvs);

        // 3. Accumulate B with the previous history into the other history target
        Guides(ctx, srvs);
        srvs[4] = srvB;
        srvs[5] = histSrv[read];
        srvs[9] = srvA;
        Draw(context, histRtv[write], psTemporal, srvs);
        histWritten = write;
        return true;
    }

    /// <summary>Clears the SRV list to the inputs every AO shader reads: depth, solid depth (the depth when there is none),
    /// and the G-Buffer and hair G-Buffer normals.</summary>
    private static void Guides(in PostFxExecContext ctx, nint* s)
    {
        for (var k = 0; k < SrvCount; k++) s[k] = 0;
        s[0] = ctx.DepthSrv;
        s[1] = ctx.SolidDepthSrv != 0 ? ctx.SolidDepthSrv : ctx.DepthSrv;
        s[2] = ctx.GBufNormalSrv;
        s[3] = ctx.HairGBufNormalSrv;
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
        D3D11Interop.SafeRelease(ref psToGame);
        D3D11Interop.SafeRelease(ref blendToGameReplace);
        D3D11Interop.SafeRelease(ref blendToGameMultiply);
        toGameReady = false;
    }

    /// <summary>The mid-frame shader and its two blend states (RGB only: the game's A must stay as it is), made once; a
    /// failure stays reported and isn't retried, as in <see cref="EnsureCompiled"/>.</summary>
    private bool EnsureToGame(in PostFxExecContext ctx)
    {
        if (toGameReady)
            return true;
        if (toGameFailed || !EnsureCompiled(ctx))
            return false;

        string? problem = null;
        if (!ctx.CompilePixelShader(AmbientOcclusionShaderSource.Hlsl, "InstantPoseAmbientOcclusion.hlsl", "PS_AoToGame", out psToGame, out var err))
        {
            problem = err;
        }
        else
        {
            // PS_AoToGame's output is premultiplied by how much of ours applies (a). Replace: ours + game (1 - a), that is
            // lerp(game, vis, a), so the game's AO stays where ours fades out, on hair and on the sky.
            var replace = new D3D11Interop.D3D11BlendDesc
            {
                Rt0 = new D3D11Interop.D3D11RenderTargetBlendDesc
                {
                    BlendEnable = 1,
                    SrcBlend = D3D11Interop.D3D11BlendOne,
                    DestBlend = D3D11Interop.D3D11BlendInvSrcAlpha,
                    BlendOp = 1,
                    SrcBlendAlpha = D3D11Interop.D3D11BlendZero,
                    DestBlendAlpha = D3D11Interop.D3D11BlendOne,
                    BlendOpAlpha = 1,
                    RenderTargetWriteMask = 0x07,
                },
            };
            // Multiply: game x ours + game (1 - a), that is game x lerp(1, vis, a); the game's AO needs no copy.
            var multiply = replace;
            multiply.Rt0.SrcBlend = D3D11Interop.D3D11BlendDestColor;
            var hr = D3D11Interop.DeviceCreateBlendState(device, replace, out blendToGameReplace);
            if (hr >= 0)
                hr = D3D11Interop.DeviceCreateBlendState(device, multiply, out blendToGameMultiply);
            if (hr < 0)
                problem = $"CreateBlendState (AO to game) failed: 0x{hr:X8}";
        }

        if (problem != null)
        {
            D3D11Interop.SafeRelease(ref psToGame);
            D3D11Interop.SafeRelease(ref blendToGameReplace);
            D3D11Interop.SafeRelease(ref blendToGameMultiply);
            toGameFailed = true;
            Problem = problem;
            return false;
        }

        toGameReady = true;
        return true;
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

    /// <summary>
    /// Which of the 64 noise patterns a frame draws: the history's own count, so a history started over begins the same each time; while a still
    /// averages frames, the running frame's, or every one of them after a lens shift would have the same noise.
    /// </summary>
    internal static int NoiseIndex(int accumulated, long frameIndex, bool averaged) => averaged ? (int)(frameIndex % 64) : (accumulated - 1) % 64;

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
