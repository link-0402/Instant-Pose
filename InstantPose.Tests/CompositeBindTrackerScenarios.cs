using InstantPose.Graphics;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// <see cref="CompositeBindTracker"/> on the two measured OMSetRenderTargets traces (2026-12-19, 3440x1440, vault note "FFXIV
/// Frame Render Order"): outside GPose (DLSS) and in GPose. Pointers are the traces' own low bits.
/// </summary>
internal static class CompositeBindTrackerScenarios
{
    private const uint W = 3440, H = 1440;
    private static readonly uint MinW = (uint)(W * 0.85f);
    private static readonly uint MinH = (uint)(H * 0.85f);

    private const nint D = 0x53AA0;         // solid depth
    private const nint HairDepth = 0x524A0;
    private const nint S = 0x53D60;         // scene colour, RGBA16F
    private const nint GBuf0 = 0x203E0;
    private const nint Light0 = 0x21F60;    // R11G11B10F light accumulation
    private const nint Other16F = 0x542E0;
    private const nint HairScene = 0x51160;
    private const nint AfterComposite = 0x545A0;

    private readonly record struct Bind(uint Views, nint Rtv0, uint Fmt0, uint W0, uint H0, uint Fmt1, nint Dsv);

    public static void Run()
    {
        Scenarios.Run(FindsTheCompositeOutsideGPose);
        Scenarios.Run(FindsTheCompositeInGPose);
        Scenarios.Run(NoCompositeWithoutLightBinds);
        Scenarios.Run(NoCompositeWithoutGBuffer);
        Scenarios.Run(SceneOrDepthMismatchIsIgnored);
        Scenarios.Run(BeginFrameResets);
        Scenarios.Run(FirstAfterCompositeReportedOnce);
        Scenarios.Run(GameAoTextureChecks);
        Scenarios.Run(GameAoValidatorDecides);
    }

    private static Bind Shadow() => new(1, 0x70000, 41, 2048, 2048, 0, 0x71000);
    private static Bind GBufferClear() => new(3, GBuf0, 87, W, H, 87, D);
    private static Bind SceneClear() => new(1, S, 10, W, H, 0, D);
    private static Bind GBuffer() => new(5, GBuf0, 87, W, H, 87, D);
    private static Bind Light(nint dsv) => new(2, Light0, 26, 1720, 720, 26, dsv);
    private static Bind Other() => new(1, Other16F, 10, W, H, 0, D);
    private static Bind HairSceneBind() => new(1, HairScene, 10, W, H, 0, HairDepth);
    private static Bind HairGBuffer() => new(5, 0x52000, 87, W, H, 87, HairDepth);
    private static Bind Composite() => new(1, S, 10, W, H, 0, D);
    private static Bind After() => new(1, AfterComposite, 10, 860, 360, 0, 0);

    // runB_full1: #26 G-Buffer clear, #27 S, #28 G-Buffer, #45/#49/#53 lights on D, #54 other 16F, #56 hair scene,
    // #57-#62 hair G-Buffer, #66/#70/#74 lights on hair depth, #75 composite, #76 the next bind.
    private static List<Bind> OutsideGPose() =>
    [
        Shadow(), Shadow(), GBufferClear(), SceneClear(), GBuffer(), GBuffer(),
        Light(D), Light(D), Light(D), Other(), HairSceneBind(),
        HairGBuffer(), HairGBuffer(), Light(HairDepth), Light(HairDepth), Light(HairDepth),
        Composite(), After(), Shadow(),
    ];

    // runB_gpose1: the same up to the G-Buffer, then lights on D at #45/#55/#81/#107, #108 other 16F, #110 hair scene,
    // #111-#116 hair G-Buffer, lights on hair depth at #120/#130/#156/#182, #183 composite, #184 the next bind.
    private static List<Bind> InGPose() =>
    [
        Shadow(), GBufferClear(), SceneClear(), GBuffer(),
        Light(D), Light(D), Light(D), Light(D), Other(), HairSceneBind(),
        HairGBuffer(), HairGBuffer(), HairGBuffer(),
        Light(HairDepth), Light(HairDepth), Light(HairDepth), Light(HairDepth),
        Composite(), After(), Shadow(),
    ];

    /// <summary>Feeds the binds and returns the index of each event (-1 when it never came).</summary>
    private static (int Composite, int After, int Events) Feed(CompositeBindTracker t, List<Bind> binds, nint depth = D)
    {
        var composite = -1;
        var after = -1;
        var events = 0;
        for (var i = 0; i < binds.Count; i++)
        {
            var b = binds[i];
            var e = t.OnBind(b.Views, b.Rtv0, b.Fmt0, b.W0, b.H0, b.Fmt1, b.Dsv, depth, MinW, MinH);
            if (e != CompositeBindEvent.None)
                events++;
            if (e == CompositeBindEvent.Composite && composite < 0)
                composite = i;
            if (e == CompositeBindEvent.FirstAfterComposite && after < 0)
                after = i;
        }
        return (composite, after, events);
    }

    static void FindsTheCompositeOutsideGPose()
    {
        var t = new CompositeBindTracker();
        t.BeginFrame();
        var binds = OutsideGPose();
        var (composite, after, events) = Feed(t, binds);
        var expected = binds.IndexOf(Composite(), 6);
        Assertions.Check(composite == expected && after == expected + 1 && events == 2,
            $"Outside GPose the composite is the S bind after the hair lights (at {composite}, expected {expected}; after at {after}; {events} events)");
        Assertions.Check(t.SceneColorTex == S && t.GBufferSeen && t.Finished, "S is the last full RGBA16F bind with D before the G-Buffer");
    }

    static void FindsTheCompositeInGPose()
    {
        var t = new CompositeBindTracker();
        t.BeginFrame();
        var binds = InGPose();
        var (composite, after, events) = Feed(t, binds);
        var expected = binds.Count - 3;
        Assertions.Check(composite == expected && after == expected + 1 && events == 2,
            $"In GPose the composite is #183's bind (at {composite}, expected {expected}; after at {after}; {events} events)");
    }

    static void NoCompositeWithoutLightBinds()
    {
        var t = new CompositeBindTracker();
        t.BeginFrame();
        var binds = OutsideGPose().Where(b => b.Views != 2).ToList();
        var (composite, after, _) = Feed(t, binds);
        Assertions.Check(composite < 0 && after < 0 && !t.Finished,
            $"Without a [R11G11B10F, R11G11B10F] bind no S bind counts as the composite ({composite})");
    }

    static void NoCompositeWithoutGBuffer()
    {
        var t = new CompositeBindTracker();
        t.BeginFrame();
        var binds = OutsideGPose().Where(b => !(b.Views >= 4 && b.Dsv == D)).ToList();
        var (composite, _, _) = Feed(t, binds);
        Assertions.Check(composite < 0 && !t.GBufferSeen, $"Without the G-Buffer bind nothing is the composite ({composite})");

        // A G-Buffer at a quarter of the size (a reflection or a thumbnail render) doesn't count either.
        t.BeginFrame();
        var small = OutsideGPose().Select(b => b.Views >= 4 && b.Dsv == D ? b with { W0 = 860, H0 = 360 } : b).ToList();
        (composite, _, _) = Feed(t, small);
        Assertions.Check(composite < 0, $"A G-Buffer below full size isn't the frame's ({composite})");
    }

    static void SceneOrDepthMismatchIsIgnored()
    {
        var t = new CompositeBindTracker();
        t.BeginFrame();
        List<Bind> binds =
        [
            SceneClear(), GBuffer(), Light(D),
            Composite() with { Dsv = 0 },            // S without the depth
            Composite() with { Dsv = HairDepth },    // S with the hair depth
            Other(),                                 // another 16F target with D
            Composite() with { Views = 2, Fmt1 = 10 }, // S as one of two views
            Composite(),
        ];
        var (composite, _, _) = Feed(t, binds);
        Assertions.Check(composite == binds.Count - 1,
            $"S without D, D without S, and S in a 2-view bind aren't the composite; the real one is ({composite})");

        // A depth that isn't D (a hair-depth frame map) finds nothing.
        t.BeginFrame();
        (composite, _, _) = Feed(t, OutsideGPose(), depth: HairDepth);
        Assertions.Check(composite < 0, $"Against another depth the trace has no composite ({composite})");
    }

    static void BeginFrameResets()
    {
        var t = new CompositeBindTracker();
        t.BeginFrame();
        Feed(t, OutsideGPose());
        Assertions.Check(t.Finished && t.CompositeFound, "A full frame finishes");
        t.BeginFrame();
        Assertions.Check(!t.Finished && !t.CompositeFound && !t.GBufferSeen && t.SceneColorTex == 0, "BeginFrame clears every flag");

        // The next frame's S may be another texture (a resize): it is found from that frame's own binds.
        const nint newS = 0x60000;
        var next = OutsideGPose().Select(b => b.Rtv0 == S ? b with { Rtv0 = newS } : b).ToList();
        var (composite, after, _) = Feed(t, next);
        Assertions.Check(composite >= 0 && after == composite + 1 && t.SceneColorTex == newS, "The next frame finds its composite again");

        // Half a frame (no composite), then BeginFrame: nothing carries over.
        t.BeginFrame();
        Feed(t, [SceneClear(), GBuffer(), Light(D)]);
        t.BeginFrame();
        var e = t.OnBind(1, S, 10, W, H, 0, D, D, MinW, MinH);
        Assertions.Check(e == CompositeBindEvent.None && !t.GBufferSeen, "An S bind right after BeginFrame is a new frame's S, not a composite");
    }

    static void FirstAfterCompositeReportedOnce()
    {
        var t = new CompositeBindTracker();
        t.BeginFrame();
        Feed(t, [SceneClear(), GBuffer(), Light(D)]);
        Assertions.Check(t.OnBind(1, S, 10, W, H, 0, D, D, MinW, MinH) == CompositeBindEvent.Composite, "Composite reported");
        Assertions.Check(!t.Finished, "Not finished before the bind after it");
        // The bind right after is reported whatever it is: the composite's shader resources are still bound there.
        Assertions.Check(t.OnBind(1, S, 10, W, H, 0, D, D, MinW, MinH) == CompositeBindEvent.FirstAfterComposite,
            "The next bind is the first after, even if it is S with D again");
        Assertions.Check(t.Finished, "Finished after the first-after bind");
        Assertions.Check(t.OnBind(1, AfterComposite, 10, 860, 360, 0, 0, D, MinW, MinH) == CompositeBindEvent.None &&
                         t.OnBind(1, S, 10, W, H, 0, D, D, MinW, MinH) == CompositeBindEvent.None,
            "Nothing more is reported that frame");
    }

    static void GameAoTextureChecks()
    {
        const uint rt = D3D11Interop.D3D11BindRenderTarget | D3D11Interop.D3D11BindShaderResource;
        Assertions.Check(GameAoTexture.LooksLikeGameAo(87, rt, 1, 1720, 720, 3440, 1440), "1720x720 BGRA8 render target at 3440x1440 is the game AO");
        Assertions.Check(GameAoTexture.LooksLikeGameAo(90, rt, 1, 1721, 721, 3441, 1441), "Typeless BGRA8 and odd sizes (rounded halves) pass");
        Assertions.Check(!GameAoTexture.LooksLikeGameAo(10, rt, 1, 1720, 720, 3440, 1440), "RGBA16F isn't the game AO");
        Assertions.Check(!GameAoTexture.LooksLikeGameAo(91, rt, 1, 1720, 720, 3440, 1440), "An sRGB BGRA8 texture isn't taken (it would gamma the AO)");
        Assertions.Check(!GameAoTexture.LooksLikeGameAo(87, D3D11Interop.D3D11BindShaderResource, 1, 1720, 720, 3440, 1440),
            "A texture we can't render into isn't taken");
        Assertions.Check(!GameAoTexture.LooksLikeGameAo(87, rt, 1, 3440, 1440, 3440, 1440), "A full-size BGRA8 target isn't the game AO");
        Assertions.Check(!GameAoTexture.LooksLikeGameAo(87, rt, 4, 1720, 720, 3440, 1440), "MSAA isn't the game AO");
        Assertions.Check(!GameAoTexture.LooksLikeGameAo(87, rt, 1, 1720, 720, 0, 0), "No backbuffer size, no match");
        Assertions.Check(GameAoTexture.RtvFormat(90) == 87 && GameAoTexture.RtvFormat(87) == 87,
            "The RTV on the game AO is UNORM: the texture's own format, or UNORM for a typeless one");

        var full = GameAoTexture.ValidRect(3440, 1440, 1720, 720);
        var dlss = GameAoTexture.ValidRect(2293, 960, 1720, 720);
        var over = GameAoTexture.ValidRect(3442, 1442, 1720, 720);
        Assertions.Check(full == (1720f, 720f) && dlss == (1146.5f, 480f) && over == (1720f, 720f),
            $"The game AO's valid rect is half the render size, at most the texture ({full}, {dlss}, {over})");
    }

    static void GameAoValidatorDecides()
    {
        const nint t1 = 0x579E0, t2 = 0x60000;
        var v = new GameAoValidator();

        // Just after a resize there is no backbuffer size: a new texture waits, nothing counted.
        Assertions.Check(v.Check(t1, null) == GameAoCheck.Deferred && v.Texture == 0 && v.Mismatches == 0 && v.MismatchRun == 0,
            "With no size to judge by, a new texture is deferred and nothing is counted");
        Assertions.Check(v.Check(t1, true) == GameAoCheck.FirstFind && v.Texture == t1 && v.Mismatches == 0, "The first find is cached, not a mismatch");
        Assertions.Check(v.Check(t1, true) == GameAoCheck.Validated && v.Validated == 1, "The same texture validates");
        Assertions.Check(v.Check(t1, null) == GameAoCheck.Validated && v.Validated == 2, "The cached texture validates without a size too");

        // Another texture: a mismatch that caches the new one; then it validates and the run starts over.
        Assertions.Check(v.Check(t2, true) == GameAoCheck.Mismatch && v.Texture == t2 && v.MismatchRun == 1 && v.Mismatches == 1,
            "Another texture is a mismatch and takes the cache");
        Assertions.Check(v.Check(t2, true) == GameAoCheck.Validated && v.MismatchRun == 0, "A validation ends the mismatch run");

        // Nothing usable in slot 1: a mismatch that drops the cache; three in a row latch.
        Assertions.Check(v.Check(0, false) == GameAoCheck.Mismatch && v.Texture == 0, "No texture: a mismatch, the cache dropped");
        Assertions.Check(v.Check(t1, false) == GameAoCheck.Mismatch && v.MismatchRun == 2, "A texture that doesn't look right: a mismatch");
        Assertions.Check(v.Check(t2, true) == GameAoCheck.FirstFind && v.MismatchRun == 0,
            "After the cache was dropped a good texture is a first find, and the run starts over");
        Assertions.Check(v.Check(t1, true) == GameAoCheck.Mismatch && v.Check(t2, true) == GameAoCheck.Mismatch &&
                         v.Check(t1, true) == GameAoCheck.Latched && v.Latched && v.Texture == 0,
            "Three mismatches in a row latch mid-frame off and drop the cache");
        Assertions.Check(v.Check(t1, true) == GameAoCheck.Latched, "Latched stays latched");

        // A new mode: everything from zero.
        v.Reset();
        Assertions.Check(!v.Latched && v.Validated == 0 && v.Mismatches == 0 && v.MismatchRun == 0 && v.Texture == 0, "Reset clears it all");

        // A resize forgets the texture: the next one is a first find, not a mismatch.
        v.Check(t1, true);
        v.Forget();
        Assertions.Check(v.Texture == 0 && v.Check(t2, null) == GameAoCheck.Deferred && v.Check(t2, true) == GameAoCheck.FirstFind &&
                         v.Mismatches == 0, "After Forget (a resize) the new texture is found anew, deferred until a size is known");
    }
}