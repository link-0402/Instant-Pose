using System.Numerics;
using InstantPose.Game;
using InstantPose.Graphics;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// Real D3D11 WARP checks of the mid-frame AO prototype (<see cref="PostFxPipeline.RenderAoToGame"/>): the AO written into a
/// half-size BGRA8 stand-in for the game's AO texture (RGB replaced or multiplied, A untouched, only the render sub-rect's
/// half), the game's state put back around it, no second AO at the end of the frame, and one AO history across both paths.
/// </summary>
internal static unsafe class MidFrameAoGpuScenarios
{
    private const int W = 160;
    private const int H = 128;
    private const int TW = W / 2;
    private const int TH = H / 2;

    public static void Run()
    {
        Scenarios.Run(VerifyMidFrameAoReplaceMultiplyAndStateWarp);
        Scenarios.Run(VerifyMidFrameAoSkipsEndOfFrameAndKeepsHistoryWarp);
        Scenarios.Run(VerifyMidFrameAoDlssSubRectWarp);
        Scenarios.Run(VerifyMidFrameAoIsTheSolidLayersWarp);
        Scenarios.Run(VerifyMidFrameAoStateReferencesWarp);
    }

    private sealed class Rig : IDisposable
    {
        public nint Device;
        public nint Context;
        public readonly PostFxPipeline Pipeline;
        public readonly AmbientOcclusionPass Ao = new();
        public readonly Matrix4x4 Proj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3f, (float)W / H, 0.1f, 1000f);
        public nint GameAo;
        public nint GameAoRtv;
        public nint GameAoSrv;
        private nint gameAoStaging;
        private nint colorStaging;

        private Rig(nint device, nint context)
        {
            Device = device;
            Context = context;
            Pipeline = new PostFxPipeline(device);
            Pipeline.Register(Ao);
            GameAo = CreateTexture(device, TW, TH, D3D11Interop.DxgiFormatB8G8R8A8Unorm,
                D3D11Interop.D3D11BindRenderTarget | D3D11Interop.D3D11BindShaderResource, Fill(TW, TH, 0, 0, 255, 77));
            var rtvDesc = new D3D11Interop.D3D11RenderTargetViewDesc
            {
                Format = GameAoTexture.RtvFormat(D3D11Interop.DxgiFormatB8G8R8A8Unorm),
                ViewDimension = D3D11Interop.D3D11RtvDimensionTexture2D,
            };
            var hr = D3D11Interop.DeviceCreateRenderTargetView(device, GameAo, &rtvDesc, out GameAoRtv);
            if (hr < 0) throw new InvalidOperationException($"CreateRenderTargetView failed: 0x{hr:X8}");
            hr = D3D11Interop.DeviceCreateShaderResourceView(device, GameAo, null, out GameAoSrv);
            if (hr < 0) throw new InvalidOperationException($"CreateShaderResourceView failed: 0x{hr:X8}");
            gameAoStaging = CreateStaging(device, TW, TH, D3D11Interop.DxgiFormatB8G8R8A8Unorm);
            colorStaging = CreateStaging(device, W, H, D3D11Interop.DxgiFormatR8G8B8A8Unorm);
        }

        public static Rig? Create(string what)
        {
            var hr = D3D11Interop.D3D11CreateDevice(
                0, D3D11Interop.D3DDriverTypeWarp, 0, 0, null, 0, D3D11Interop.D3D11SdkVersion,
                out var device, out _, out var context);
            Assertions.Check(hr >= 0 && device != 0 && context != 0, $"Mid-frame AO WARP device created for {what} (hr=0x{hr:X8})");
            return hr >= 0 && device != 0 && context != 0 ? new Rig(device, context) : null;
        }

        public void Dispose()
        {
            Pipeline.Dispose();
            D3D11Interop.SafeRelease(ref colorStaging);
            D3D11Interop.SafeRelease(ref gameAoStaging);
            D3D11Interop.SafeRelease(ref GameAoSrv);
            D3D11Interop.SafeRelease(ref GameAoRtv);
            D3D11Interop.SafeRelease(ref GameAo);
            D3D11Interop.SafeRelease(ref Context);
            D3D11Interop.SafeRelease(ref Device);
        }

        public PostFxFrameData Frame(float scale = 1f, DepthLightingSettings? settings = null)
        {
            var sc = new Vector2(scale, scale);
            var s = (settings ?? DepthLightingSettings.Default) with { Enabled = true };
            return new PostFxFrameData
            {
                Width = W, Height = H, NearPlane = 0.1f, FarPlane = 1000f, DepthScale = sc,
                HasDepth = true, ReversedZ = true, View = Matrix4x4.Identity, Projection = Proj,
                AmbientOcclusionActive = true,
                AmbientOcclusion = DepthLightingMath.BuildAo(s, new EffectView(W, H, 0.1f, 1000f, sc, true, true, false, (Matrix4x4.Identity, Proj))),
            };
        }

        /// <summary>The game's AO texture filled with BGRA bytes (R in the game's AO channel, A its other one).</summary>
        public void FillGameAo(byte r, byte a)
        {
            var data = Fill(TW, TH, 0, 0, r, a);
            fixed (byte* p = data)
                D3D11Interop.ContextUpdateSubresource(Context, GameAo, 0, 0, (nint)p, TW * 4, 0);
        }

        public byte[] ReadGameAo() => ReadBack(Context, GameAo, gameAoStaging, TW, TH);

        public byte[] RenderEndOfFrame(nint depthTex, in PostFxFrameData frame, bool aoWrittenToGame)
        {
            var colorTex = CreateTexture(Device, W, H, D3D11Interop.DxgiFormatR8G8B8A8Unorm,
                D3D11Interop.D3D11BindRenderTarget | D3D11Interop.D3D11BindShaderResource, Fill(W, H, 220, 220, 220, 255));
            try
            {
                var ok = Pipeline.Render(Context, colorTex, depthTex, frame, default, depthTex, aoWrittenToGame);
                Assertions.Check(ok && Pipeline.Problem == null, $"End-of-frame render runs ({Pipeline.Problem ?? Ao.Problem})");
                return ReadBack(Context, colorTex, colorStaging, W, H);
            }
            finally
            {
                D3D11Interop.SafeRelease(ref colorTex);
            }
        }

        /// <summary>Two vertical walls meeting in a 90 degree inside corner 2 m away down the centre column, in the top-left
        /// <paramref name="scale"/> of the texture; a far wall (20 m) elsewhere. hairStrip puts its columns 3 cm nearer.</summary>
        public float[] VCorner(float scale, (int From, int To)? hairStrip = null)
        {
            var d = new float[W * H];
            var aw = W * scale;
            var ah = H * scale;
            for (var y = 0; y < H; y++)
            {
                for (var x = 0; x < W; x++)
                {
                    if (x >= MathF.Ceiling(aw) || y >= MathF.Ceiling(ah))
                    {
                        d[y * W + x] = 0.1f / 20f;
                        continue;
                    }
                    var rayX = (((x + 0.5f) / aw) * 2f - 1f) / Proj.M11;
                    var z = 2f / (1f + MathF.Abs(rayX));
                    if (hairStrip is { } hs && x >= hs.From && x < hs.To)
                        z -= 0.03f;
                    d[y * W + x] = 0.1f / z;
                }
            }
            return d;
        }
    }

    static void VerifyMidFrameAoReplaceMultiplyAndStateWarp()
    {
        using var rig = Rig.Create("replace and multiply");
        if (rig == null)
            return;
        var depthTex = CreateDepth(rig.Device, rig.VCorner(1f));
        try
        {
            var frame = rig.Frame();

            // The game's state while we draw: its AO texture in PS slot 1 (bound as a shader resource while we draw
            // into it), and some viewport. Both must be as they were afterwards.
            var srv = rig.GameAoSrv;
            D3D11Interop.ContextPSSetShaderResources(rig.Context, 1, 1, &srv);
            var gameVp = new D3D11Interop.D3D11Viewport { TopLeftX = 1f, TopLeftY = 2f, Width = 7f, Height = 5f, MaxDepth = 1f };
            D3D11Interop.ContextRSSetViewports(rig.Context, 1, &gameVp);

            rig.FillGameAo(255, 77);
            rig.Ao.ResetHistory();
            var ok = rig.Pipeline.RenderAoToGame(rig.Context, depthTex, frame, default, depthTex, rig.GameAoRtv, TW, TH, multiply: false);
            Assertions.Check(ok, $"Mid-frame AO draws ({rig.Pipeline.AoProblem ?? rig.Pipeline.Problem})");

            nint backSrv = 0;
            D3D11Interop.ContextPSGetShaderResources(rig.Context, 1, 1, &backSrv);
            var vpCount = 4u;
            var vps = stackalloc D3D11Interop.D3D11Viewport[4];
            D3D11Interop.ContextRSGetViewports(rig.Context, &vpCount, vps);
            nint rtvBack = 0;
            nint dsvBack = 0;
            D3D11Interop.ContextOMGetRenderTargets(rig.Context, 1, &rtvBack, &dsvBack);
            Assertions.Check(backSrv == srv, "The game's PS slot 1 is bound again after the mid-frame draw");
            Assertions.Check(vpCount == 1 && vps[0].Width == 7f && vps[0].Height == 5f && vps[0].TopLeftY == 2f,
                $"The game's viewport is back ({vpCount}: {vps[0].Width}x{vps[0].Height})");
            Assertions.Check(rtvBack == 0, "Our render target is unbound");
            D3D11Interop.SafeRelease(ref backSrv);
            D3D11Interop.SafeRelease(ref rtvBack);
            D3D11Interop.SafeRelease(ref dsvBack);

            var replaced = rig.ReadGameAo();
            var crease = Texel(replaced, TW / 2, TH / 2);
            var open = Texel(replaced, 3, TH / 2);
            Assertions.Check(crease.R < 180 && open.R > 240 && crease.R < open.R,
                $"Replace writes the AO: the crease is dark ({crease.R}), the wall far from it open ({open.R})");
            Assertions.Check(crease.G == crease.R && crease.B == crease.R, $"Replace writes R into G and B too ({crease})");
            Assertions.Check(crease.A == 77 && open.A == 77, $"Replace leaves the game's A as it was ({crease.A}, {open.A})");

            // Multiply over a game AO of 0.5: the result is half the replaced one (the same history: reset both times).
            rig.FillGameAo(128, 77);
            rig.Ao.ResetHistory();
            ok = rig.Pipeline.RenderAoToGame(rig.Context, depthTex, frame, default, depthTex, rig.GameAoRtv, TW, TH, multiply: true);
            Assertions.Check(ok, "Mid-frame AO multiplies");
            var multiplied = rig.ReadGameAo();
            var mCrease = Texel(multiplied, TW / 2, TH / 2);
            var mOpen = Texel(multiplied, 3, TH / 2);
            var expectCrease = 128f * crease.R / 255f;
            Assertions.Check(MathF.Abs(mCrease.R - expectCrease) <= 2f && MathF.Abs(mOpen.R - 128f * open.R / 255f) <= 2f,
                $"Multiply gives game x ours (crease {mCrease.R}, expected {expectCrease:F1}; open {mOpen.R})");
            Assertions.Check(mCrease.G == 0 && mCrease.B == 0 && mCrease.A == 77, $"Multiply leaves G and B zero and A as it was ({mCrease})");

            // Past the distance fade ours doesn't apply: Replace keeps the game's AO there instead of writing 1.
            var faded = rig.Frame(settings: DepthLightingSettings.Default with { AoFadeStartMeters = 0.5f, AoFadeEndMeters = 1.0f });
            rig.FillGameAo(90, 77);
            rig.Ao.ResetHistory();
            ok = rig.Pipeline.RenderAoToGame(rig.Context, depthTex, faded, default, depthTex, rig.GameAoRtv, TW, TH, multiply: false);
            var fadedT = rig.ReadGameAo();
            var fCrease = Texel(fadedT, TW / 2, TH / 2);
            var fOpen = Texel(fadedT, 3, TH / 2);
            Assertions.Check(ok && fCrease.R == 90 && fOpen.R == 90, $"Past the fade Replace leaves the game's AO ({fCrease.R}, {fOpen.R} = 90)");
        }
        finally
        {
            D3D11Interop.SafeRelease(ref depthTex);
        }
    }

    static void VerifyMidFrameAoSkipsEndOfFrameAndKeepsHistoryWarp()
    {
        using var rig = Rig.Create("end-of-frame skip");
        if (rig == null)
            return;
        var depthTex = CreateDepth(rig.Device, rig.VCorner(1f));
        try
        {
            var frame = rig.Frame();
            rig.Ao.ResetHistory();

            // Frame 1: mid-frame, then the end-of-frame render leaves the image alone (no second AO).
            var ok = rig.Pipeline.RenderAoToGame(rig.Context, depthTex, frame, default, depthTex, rig.GameAoRtv, TW, TH, multiply: false);
            var after1 = rig.RenderEndOfFrame(depthTex, frame, aoWrittenToGame: true);
            var px = Pixel(after1, W / 2, H / 2);
            Assertions.Check(ok && px == (220, 220, 220) && rig.Pipeline.LastActivePassCount == 0,
                $"After a mid-frame AO the end of the frame draws no AO ({px}, {rig.Pipeline.LastActivePassCount} passes)");
            Assertions.Check(rig.Ao.AccumulatedFrames == 1, $"One frame in the history ({rig.Ao.AccumulatedFrames})");

            // Frame 2: mid-frame again carries the history on.
            ok = rig.Pipeline.RenderAoToGame(rig.Context, depthTex, frame, default, depthTex, rig.GameAoRtv, TW, TH, multiply: false);
            rig.RenderEndOfFrame(depthTex, frame, aoWrittenToGame: true);
            Assertions.Check(ok && rig.Ao.AccumulatedFrames == 2 && !rig.Ao.LastHistoryReset,
                $"The next frame's mid-frame AO keeps the history ({rig.Ao.AccumulatedFrames}, reset {rig.Ao.LastHistoryReset})");

            // Frame 3: no mid-frame (the game's AO wasn't found): the end of the frame draws the AO, on the same history.
            var after3 = rig.RenderEndOfFrame(depthTex, frame, aoWrittenToGame: false);
            var crease = Pixel(after3, W / 2, H / 2);
            Assertions.Check(crease.R < 200 && rig.Ao.AccumulatedFrames == 3 && !rig.Ao.LastHistoryReset,
                $"A frame without it falls back to the end-of-frame AO ({crease.R}) on the same history ({rig.Ao.AccumulatedFrames})");

            // Frame 4: mid-frame again after the fallback frame, still one history.
            ok = rig.Pipeline.RenderAoToGame(rig.Context, depthTex, frame, default, depthTex, rig.GameAoRtv, TW, TH, multiply: false);
            Assertions.Check(ok && rig.Ao.AccumulatedFrames == 4 && !rig.Ao.LastHistoryReset,
                $"Switching back to mid-frame keeps the history ({rig.Ao.AccumulatedFrames})");

            // Frame 4's end isn't told of the mid-frame draw: it draws the AO from the history that made, without accumulating
            // the frame a second time.
            var after4 = rig.RenderEndOfFrame(depthTex, frame, aoWrittenToGame: false);
            var crease4 = Pixel(after4, W / 2, H / 2);
            Assertions.Check(crease4.R < 200 && rig.Ao.AccumulatedFrames == 4 && !rig.Ao.LastHistoryReset,
                $"A withheld mid-frame AO is drawn at the end of the frame ({crease4.R}) on the same history, once ({rig.Ao.AccumulatedFrames})");

            // Frame 5 carries on.
            ok = rig.Pipeline.RenderAoToGame(rig.Context, depthTex, frame, default, depthTex, rig.GameAoRtv, TW, TH, multiply: false);
            Assertions.Check(ok && rig.Ao.AccumulatedFrames == 5 && !rig.Ao.LastHistoryReset,
                $"The frame after it continues the history ({rig.Ao.AccumulatedFrames})");
        }
        finally
        {
            D3D11Interop.SafeRelease(ref depthTex);
        }
    }

    static void VerifyMidFrameAoDlssSubRectWarp()
    {
        using var rig = Rig.Create("DLSS sub-rect");
        if (rig == null)
            return;
        var depthTex = CreateDepth(rig.Device, rig.VCorner(0.5f));
        try
        {
            // Render at half the texture (DLSS): the AO goes into the top-left half of the game's AO texture only.
            var frame = rig.Frame(0.5f);
            rig.FillGameAo(200, 0);
            rig.Ao.ResetHistory();
            var ok = rig.Pipeline.RenderAoToGame(rig.Context, depthTex, frame, default, depthTex, rig.GameAoRtv, TW, TH, multiply: false);
            var t = rig.ReadGameAo();
            var inCrease = Texel(t, TW / 4, TH / 4);
            var inOpen = Texel(t, 1, TH / 4);
            var outside = Texel(t, TW * 3 / 4, TH * 3 / 4);
            var edge = Texel(t, TW / 2, TH / 4);
            Assertions.Check(ok && inCrease.R < 180 && inOpen.R > 240,
                $"Inside the valid rect the AO is written (crease {inCrease.R}, open {inOpen.R})");
            Assertions.Check(outside.R == 200 && edge.R == 200, $"Outside it the game's texels are left alone ({outside.R}, {edge.R})");
        }
        finally
        {
            D3D11Interop.SafeRelease(ref depthTex);
        }
    }

    static void VerifyMidFrameAoIsTheSolidLayersWarp()
    {
        using var rig = Rig.Create("hair");
        if (rig == null)
            return;
        // Hair 3 cm in front of the crease (render columns 70-89; T texels 35-44) in the depth with hair, which is still the last
        // frame's: the game's AO texture is the solid layer's, and so is what goes into it.
        var depthTex = CreateDepth(rig.Device, rig.VCorner(1f, (70, 90)));
        var solidTex = CreateDepth(rig.Device, rig.VCorner(1f));
        try
        {
            var frame = rig.Frame();
            rig.FillGameAo(200, 0);
            rig.Ao.ResetHistory();
            var ok = rig.Pipeline.RenderAoToGame(rig.Context, solidTex, frame, default, solidTex, rig.GameAoRtv, TW, TH, multiply: false);
            var solid = rig.ReadGameAo();
            rig.FillGameAo(200, 0);
            rig.Ao.ResetHistory();
            ok &= rig.Pipeline.RenderAoToGame(rig.Context, depthTex, frame, default, solidTex, rig.GameAoRtv, TW, TH, multiply: false);
            var withHair = rig.ReadGameAo();
            var crease = Texel(withHair, TW / 2, TH / 2);
            Assertions.Check(ok && crease.R < 180 && withHair.AsSpan().SequenceEqual(solid),
                $"The AO behind hair is written, and hair changes none of it (crease {crease.R}, without hair {Texel(solid, TW / 2, TH / 2).R})");
            // The next frame carries the history on: the solid depth's view is kept while Render uses the other depth.
            rig.RenderEndOfFrame(depthTex, frame, aoWrittenToGame: true);
            ok = rig.Pipeline.RenderAoToGame(rig.Context, depthTex, frame, default, solidTex, rig.GameAoRtv, TW, TH, multiply: false);
            Assertions.Check(ok && rig.Ao.AccumulatedFrames == 2 && !rig.Ao.LastHistoryReset, $"The history carries on ({rig.Ao.AccumulatedFrames})");
        }
        finally
        {
            D3D11Interop.SafeRelease(ref solidTex);
            D3D11Interop.SafeRelease(ref depthTex);
        }
    }

    /// <summary>The public reference count, by an AddRef and a Release.</summary>
    private static uint RefCount(nint obj)
    {
        var count = D3D11Interop.AddRef(obj);
        var p = obj;
        D3D11Interop.SafeRelease(ref p);
        return count - 1;
    }

    static void VerifyMidFrameAoStateReferencesWarp()
    {
        using var rig = Rig.Create("state references");
        if (rig == null)
            return;
        var depthTex = CreateDepth(rig.Device, rig.VCorner(1f));
        nint cb = 0, vb = 0, ib = 0, sampler = 0, blend = 0, raster = 0, dss = 0;
        try
        {
            var bufDesc = new D3D11Interop.D3D11BufferDesc { ByteWidth = 64, Usage = D3D11Interop.D3D11UsageDefault, BindFlags = D3D11Interop.D3D11BindConstantBuffer };
            D3D11Interop.DeviceCreateBuffer(rig.Device, bufDesc, null, out cb);
            D3D11Interop.DeviceCreateBuffer(rig.Device, bufDesc with { BindFlags = 0x1 }, null, out vb); // D3D11_BIND_VERTEX_BUFFER
            D3D11Interop.DeviceCreateBuffer(rig.Device, bufDesc with { BindFlags = 0x2 }, null, out ib); // D3D11_BIND_INDEX_BUFFER
            D3D11Interop.DeviceCreateSamplerState(rig.Device, new D3D11Interop.D3D11SamplerDesc
            {
                Filter = D3D11Interop.D3D11FilterMinMagMipPoint, AddressU = D3D11Interop.D3D11TextureAddressClamp,
                AddressV = D3D11Interop.D3D11TextureAddressClamp, AddressW = D3D11Interop.D3D11TextureAddressClamp,
                MaxAnisotropy = 1, ComparisonFunc = 1, MaxLOD = 1000f,
            }, out sampler);
            D3D11Interop.DeviceCreateBlendState(rig.Device, new D3D11Interop.D3D11BlendDesc
            {
                Rt0 = new D3D11Interop.D3D11RenderTargetBlendDesc
                {
                    BlendEnable = 1, SrcBlend = D3D11Interop.D3D11BlendSrcAlpha, DestBlend = D3D11Interop.D3D11BlendInvSrcAlpha, BlendOp = 1,
                    SrcBlendAlpha = D3D11Interop.D3D11BlendOne, DestBlendAlpha = D3D11Interop.D3D11BlendZero, BlendOpAlpha = 1,
                    // Not a desc the pipeline makes too: D3D11 hands an identical desc the same object, with the pipeline's ref.
                    RenderTargetWriteMask = 0x0E,
                },
            }, out blend);
            D3D11Interop.DeviceCreateRasterizerState(rig.Device, new D3D11Interop.D3D11RasterizerDesc
            {
                FillMode = D3D11Interop.D3D11FillSolid, CullMode = D3D11Interop.D3D11CullNone, DepthClipEnable = 0,
            }, out raster);
            D3D11Interop.DeviceCreateDepthStencilState(rig.Device, new D3D11Interop.D3D11DepthStencilDesc
            {
                DepthEnable = 1, DepthWriteMask = 1, DepthFunc = 2, StencilReadMask = 0xFF, StencilWriteMask = 0xFF,
                FrontFace = new D3D11Interop.D3D11DepthStencilOpDesc { StencilFailOp = 1, StencilDepthFailOp = 1, StencilPassOp = 1, StencilFunc = 8 },
                BackFace = new D3D11Interop.D3D11DepthStencilOpDesc { StencilFailOp = 1, StencilDepthFailOp = 1, StencilPassOp = 1, StencilFunc = 8 },
            }, out dss);
            Assertions.Check(cb != 0 && vb != 0 && ib != 0 && sampler != 0 && blend != 0 && raster != 0 && dss != 0, "Game-side state objects made");

            // The game's state, in slots our draws use and slots they don't.
            var srv = rig.GameAoSrv;
            var cbp = cb;
            var smp = sampler;
            var stride = 16u;
            var offset = 0u;
            var vbp = vb;
            D3D11Interop.ContextPSSetShaderResources(rig.Context, 1, 1, &srv);
            D3D11Interop.ContextVSSetShaderResources(rig.Context, 3, 1, &srv);
            D3D11Interop.ContextPSSetConstantBuffers(rig.Context, 0, 1, &cbp);
            D3D11Interop.ContextPSSetConstantBuffers(rig.Context, 13, 1, &cbp);
            D3D11Interop.ContextVSSetConstantBuffers(rig.Context, 2, 1, &cbp);
            D3D11Interop.ContextPSSetSamplers(rig.Context, 0, 1, &smp);
            D3D11Interop.ContextPSSetSamplers(rig.Context, 15, 1, &smp);
            D3D11Interop.ContextVSSetSamplers(rig.Context, 1, 1, &smp);
            D3D11Interop.ContextIASetVertexBuffers(rig.Context, 0, 1, &vbp, &stride, &offset);
            D3D11Interop.ContextIASetIndexBuffer(rig.Context, ib, 57, 0); // DXGI_FORMAT_R16_UINT
            var factor = stackalloc float[4];
            for (var k = 0; k < 4; k++) factor[k] = 0.25f;
            D3D11Interop.ContextOMSetBlendState(rig.Context, blend, factor, 0xFFFFFFFFu);
            D3D11Interop.ContextRSSetState(rig.Context, raster);
            D3D11Interop.ContextOMSetDepthStencilState(rig.Context, dss, 3);

            // A first draw makes the pipeline's own objects; the counts are taken after it.
            var frame = rig.Frame();
            var ok = rig.Pipeline.RenderAoToGame(rig.Context, depthTex, frame, default, depthTex, rig.GameAoRtv, TW, TH, multiply: false);
            nint[] objects = [srv, rig.GameAo, cb, vb, ib, sampler, blend, raster, dss];
            var before = objects.Select(RefCount).ToArray();
            ok &= rig.Pipeline.RenderAoToGame(rig.Context, depthTex, frame, default, depthTex, rig.GameAoRtv, TW, TH, multiply: false);
            ok &= rig.Pipeline.RenderAoToGame(rig.Context, depthTex, frame, default, depthTex, rig.GameAoRtv, TW, TH, multiply: true);
            var after = objects.Select(RefCount).ToArray();
            Assertions.Check(ok && before.SequenceEqual(after),
                $"The state backup releases every reference it takes (before {string.Join(",", before)}, after {string.Join(",", after)})");

            // And it put every one back.
            nint gotIb = 0, gotBlend = 0, gotRaster = 0, gotDss = 0, gotSmp = 0, gotCb = 0;
            uint ibFmt = 0, ibOff = 0, sampleMask = 0, stencilRef = 0;
            var gotFactor = stackalloc float[4];
            D3D11Interop.ContextIAGetIndexBuffer(rig.Context, &gotIb, &ibFmt, &ibOff);
            D3D11Interop.ContextOMGetBlendState(rig.Context, &gotBlend, gotFactor, &sampleMask);
            D3D11Interop.ContextRSGetState(rig.Context, &gotRaster);
            D3D11Interop.ContextOMGetDepthStencilState(rig.Context, &gotDss, &stencilRef);
            D3D11Interop.ContextPSGetSamplers(rig.Context, 15, 1, &gotSmp);
            D3D11Interop.ContextPSGetConstantBuffers(rig.Context, 13, 1, &gotCb);
            Assertions.Check(gotIb == ib && ibFmt == 57 && gotBlend == blend && gotFactor[2] == 0.25f && gotRaster == raster &&
                             gotDss == dss && stencilRef == 3 && gotSmp == sampler && gotCb == cb,
                "Index buffer, blend state and factor, rasterizer, depth-stencil and stencil ref, sampler 15 and PS buffer 13 are back");
            D3D11Interop.SafeRelease(ref gotIb);
            D3D11Interop.SafeRelease(ref gotBlend);
            D3D11Interop.SafeRelease(ref gotRaster);
            D3D11Interop.SafeRelease(ref gotDss);
            D3D11Interop.SafeRelease(ref gotSmp);
            D3D11Interop.SafeRelease(ref gotCb);
        }
        finally
        {
            D3D11Interop.SafeRelease(ref dss);
            D3D11Interop.SafeRelease(ref raster);
            D3D11Interop.SafeRelease(ref blend);
            D3D11Interop.SafeRelease(ref sampler);
            D3D11Interop.SafeRelease(ref ib);
            D3D11Interop.SafeRelease(ref vb);
            D3D11Interop.SafeRelease(ref cb);
            D3D11Interop.SafeRelease(ref depthTex);
        }
    }
    private static (byte B, byte G, byte R, byte A) Texel(byte[] bgra, int x, int y)
    {
        var i = (y * TW + x) * 4;
        return (bgra[i], bgra[i + 1], bgra[i + 2], bgra[i + 3]);
    }

    private static (byte R, byte G, byte B) Pixel(byte[] rgba, int x, int y)
    {
        var i = (y * W + x) * 4;
        return (rgba[i], rgba[i + 1], rgba[i + 2]);
    }

    private static byte[] Fill(int w, int h, byte c0, byte c1, byte c2, byte c3)
    {
        var data = new byte[w * h * 4];
        for (var i = 0; i < data.Length; i += 4)
        {
            data[i + 0] = c0;
            data[i + 1] = c1;
            data[i + 2] = c2;
            data[i + 3] = c3;
        }
        return data;
    }

    private static nint CreateTexture(nint device, int width, int height, uint format, uint bindFlags, byte[] data)
    {
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1, Format = format,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = bindFlags,
        };
        fixed (byte* pData = data)
        {
            var init = new D3D11Interop.D3D11SubresourceData { SysMem = (nint)pData, SysMemPitch = (uint)(width * 4) };
            var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, &init, out var tex);
            if (hr < 0) throw new InvalidOperationException($"CreateTexture failed: 0x{hr:X8}");
            return tex;
        }
    }

    private static nint CreateDepth(nint device, float[] rawDepth)
    {
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = W, Height = H, MipLevels = 1, ArraySize = 1,
            Format = D3D11Interop.DxgiFormatR32Typeless,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindShaderResource,
        };
        fixed (float* pData = rawDepth)
        {
            var init = new D3D11Interop.D3D11SubresourceData { SysMem = (nint)pData, SysMemPitch = W * 4 };
            var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, &init, out var tex);
            if (hr < 0) throw new InvalidOperationException($"CreateDepth failed: 0x{hr:X8}");
            return tex;
        }
    }

    private static nint CreateStaging(nint device, int width, int height, uint format)
    {
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1, Format = format,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Interop.D3D11UsageStaging, CpuAccessFlags = D3D11Interop.D3D11CpuAccessRead,
        };
        var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, null, out var tex);
        if (hr < 0) throw new InvalidOperationException($"CreateStaging failed: 0x{hr:X8}");
        return tex;
    }

    private static byte[] ReadBack(nint context, nint tex, nint staging, int width, int height)
    {
        D3D11Interop.ContextCopyResource(context, staging, tex);
        var hr = D3D11Interop.ContextMap(context, staging, 0, D3D11Interop.D3D11MapRead, 0, out var mapped);
        if (hr < 0) throw new InvalidOperationException($"Map failed: 0x{hr:X8}");
        try
        {
            var output = new byte[width * height * 4];
            var srcBase = (byte*)mapped.Data;
            for (var y = 0; y < height; y++)
                System.Runtime.InteropServices.Marshal.Copy((nint)(srcBase + y * mapped.RowPitch), output, y * width * 4, width * 4);
            return output;
        }
        finally
        {
            D3D11Interop.ContextUnmap(context, staging, 0);
        }
    }
}
