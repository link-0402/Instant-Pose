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
    private const nint GameAoTex = 0x579E0; // BGRA8, half size

    private readonly record struct Bind(uint Views, nint Rtv0, uint Fmt0, uint W0, uint H0, uint Fmt1, nint Dsv);

    public static void Run()
    {
        Scenarios.Run(FindsTheCompositeOutsideGPose);
        Scenarios.Run(FindsTheCompositeInGPose);
        Scenarios.Run(NoCompositeWithoutLightBinds);
        Scenarios.Run(NoCompositeWithoutGBuffer);
        Scenarios.Run(SceneOrDepthMismatchIsIgnored);
        Scenarios.Run(BeginFrameResets);
        Scenarios.Run(CompositeReportedOnce);
        Scenarios.Run(FindsTheGameAoInAnInnRoom);
        Scenarios.Run(OnlyTheAoTargetIsTheGameAo);
        Scenarios.Run(GameAoTextureChecks);
        Scenarios.Run(GameAoValidatorDecides);
    }

    private static Bind Shadow() => new(1, 0x70000, 41, 2048, 2048, 0, 0x71000);
    private static Bind GBufferClear() => new(3, GBuf0, 87, W, H, 87, D);
    private static Bind SceneClear() => new(1, S, 10, W, H, 0, D);
    private static Bind GBuffer() => new(5, GBuf0, 87, W, H, 87, D);
    private static Bind RawAo() => new(1, 0x519A0, 34, 1720, 720, 0, 0);
    private static Bind GameAo() => new(1, GameAoTex, 87, 1720, 720, 0, 0);
    private static Bind Light(nint dsv) => new(2, Light0, 26, 1720, 720, 26, dsv);
    private static Bind Other() => new(1, Other16F, 10, W, H, 0, D);
    private static Bind HairSceneBind() => new(1, HairScene, 10, W, H, 0, HairDepth);
    private static Bind HairGBuffer() => new(5, 0x52000, 87, W, H, 87, HairDepth);
    private static Bind Composite() => new(1, S, 10, W, H, 0, D);
    private static Bind After() => new(1, AfterComposite, 10, 860, 360, 0, 0);

    // runB_full1: #26 G-Buffer clear, #27 S, #28 G-Buffer, #32 linear depth, #41 the game AO, #45/#49/#53 lights on D, #54 other 16F, #56 hair scene,
    // #57-#62 hair G-Buffer, #66/#70/#74 lights on hair depth, #75 composite, #76 the next bind.
    private static List<Bind> OutsideGPose() =>
    [
        Shadow(), Shadow(), GBufferClear(), SceneClear(), GBuffer(), GBuffer(), RawAo(), GameAo(),
        Light(D), Light(D), Light(D), Other(), HairSceneBind(),
        HairGBuffer(), HairGBuffer(), Light(HairDepth), Light(HairDepth), Light(HairDepth),
        Composite(), After(), Shadow(),
    ];

    // runB_gpose1: the same up to the G-Buffer, then lights on D at #45/#55/#81/#107, #108 other 16F, #110 hair scene,
    // #111-#116 hair G-Buffer, lights on hair depth at #120/#130/#156/#182, #183 composite, #184 the next bind.
    private static List<Bind> InGPose() =>
    [
        Shadow(), GBufferClear(), SceneClear(), GBuffer(), RawAo(), GameAo(),
        Light(D), Light(D), Light(D), Light(D), Other(), HairSceneBind(),
        HairGBuffer(), HairGBuffer(), HairGBuffer(),
        Light(HairDepth), Light(HairDepth), Light(HairDepth), Light(HairDepth),
        Composite(), After(), Shadow(),
    ];

    /// <summary>Feeds the binds and returns the index of each event (-1 when it never came).</summary>
    private static (int Composite, int Ao, int Events) Feed(CompositeBindTracker t, List<Bind> binds, nint depth = D)
    {
        var composite = -1;
        var ao = -1;
        var events = 0;
        for (var i = 0; i < binds.Count; i++)
        {
            var b = binds[i];
            var e = t.OnBind(b.Views, b.Rtv0, b.Fmt0, b.W0, b.H0, b.Fmt1, b.Dsv, depth, MinW, MinH);
            if (e != CompositeBindEvent.None)
                events++;
            if (e == CompositeBindEvent.Composite && composite < 0)
                composite = i;
            if (e == CompositeBindEvent.GameAo && ao < 0)
                ao = i;
        }
        return (composite, ao, events);
    }

    static void FindsTheCompositeOutsideGPose()
    {
        var t = new CompositeBindTracker();
        t.BeginFrame();
        var binds = OutsideGPose();
        var (composite, ao, events) = Feed(t, binds);
        var expected = binds.IndexOf(Composite(), 6);
        Assertions.Check(composite == expected && ao == binds.IndexOf(GameAo()) && events == 2,
            $"Outside GPose the composite is the S bind after the hair lights (at {composite}, expected {expected}; game AO at {ao}; {events} events)");
        Assertions.Check(t.SceneColorTex == S && t.GBufferSeen && t.CompositeFound, "S is the last full RGBA16F bind with D before the G-Buffer");
    }

    static void FindsTheCompositeInGPose()
    {
        var t = new CompositeBindTracker();
        t.BeginFrame();
        var binds = InGPose();
        var (composite, ao, events) = Feed(t, binds);
        var expected = binds.Count - 3;
        Assertions.Check(composite == expected && ao == binds.IndexOf(GameAo()) && events == 2,
            $"In GPose the composite is #183's bind (at {composite}, expected {expected}; game AO at {ao}; {events} events)");
    }

    static void NoCompositeWithoutLightBinds()
    {
        var t = new CompositeBindTracker();
        t.BeginFrame();
        var binds = OutsideGPose().Where(b => b.Views != 2).ToList();
        var (composite, _, _) = Feed(t, binds);
        Assertions.Check(composite < 0 && !t.CompositeFound,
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
        Assertions.Check(t.CompositeFound && t.GameAoSeen, "A full frame finishes");
        t.BeginFrame();
        Assertions.Check(!t.GameAoSeen && !t.CompositeFound && !t.GBufferSeen && t.SceneColorTex == 0, "BeginFrame clears every flag");

        // The next frame's S may be another texture (a resize): it is found from that frame's own binds.
        const nint newS = 0x60000;
        var next = OutsideGPose().Select(b => b.Rtv0 == S ? b with { Rtv0 = newS } : b).ToList();
        var (composite, ao, _) = Feed(t, next);
        Assertions.Check(composite >= 0 && ao >= 0 && t.SceneColorTex == newS, "The next frame finds its composite and the game AO again");

        // Half a frame (no composite), then BeginFrame: nothing carries over.
        t.BeginFrame();
        Feed(t, [SceneClear(), GBuffer(), Light(D)]);
        t.BeginFrame();
        var e = t.OnBind(1, S, 10, W, H, 0, D, D, MinW, MinH);
        Assertions.Check(e == CompositeBindEvent.None && !t.GBufferSeen, "An S bind right after BeginFrame is a new frame's S, not a composite");
    }

    static void CompositeReportedOnce()
    {
        var t = new CompositeBindTracker();
        t.BeginFrame();
        Feed(t, [SceneClear(), GBuffer(), Light(D)]);
        Assertions.Check(t.OnBind(1, S, 10, W, H, 0, D, D, MinW, MinH) == CompositeBindEvent.Composite, "Composite reported");
        Assertions.Check(t.CompositeFound && !t.GameAoSeen, "A composite without the game AO before it says so");
        Assertions.Check(t.OnBind(1, AfterComposite, 10, 860, 360, 0, 0, D, MinW, MinH) == CompositeBindEvent.None &&
                         t.OnBind(1, S, 10, W, H, 0, D, D, MinW, MinH) == CompositeBindEvent.None &&
                         t.OnBind(1, GameAoTex, 87, 1720, 720, 0, 0, D, MinW, MinH) == CompositeBindEvent.None,
            "Nothing more is reported that frame");
    }

    /// <summary>
    /// An inn room in GPose (2026-12-24): #16 G-Buffer, #28 an unbind, #29 the game AO, #31/#32 the shadow masks, #33/#39/#45 lights, #46 other
    /// 16F, #48 hair scene, #52/#54 hair G-Buffer, #55 shadow mask, #58/#64/#70 hair lights, #71 the composite, #92 a half-size BGRA8 target of
    /// the reflections. Slot 1 held the game AO only for the composite's first draws, so the mode, which read it at #72, never came on.
    /// </summary>
    static void FindsTheGameAoInAnInnRoom()
    {
        List<Bind> binds =
        [
            Shadow(), new(1, 0x0C260, 87, 256, 256, 0, 0), SceneClear(), GBuffer(),
            new(8, 0x468E0, 41, 860, 360, 41, 0), new(1, 0x57620, 10, W, H, 0, 0), new(8, 0x519A0, 34, 1720, 720, 0, 0), GameAo(),
            new(1, 0x565A0, 10, W, H, 0, D), new(1, 0x565A0, 10, W, H, 0, 0), Light(D), Light(D), Light(D), Other(), HairSceneBind(),
            HairGBuffer(), HairGBuffer(), new(1, 0x52920, 10, W, H, 0, HairDepth), Light(HairDepth), Light(HairDepth), Light(HairDepth),
            Composite(), new(1, 0x59CA0, 10, 860, 360, 0, 0), Composite(), new(1, 0x563E0, 87, 1720, 720, 0, 0x56120),
        ];
        var t = new CompositeBindTracker();
        t.BeginFrame();
        var (composite, ao, events) = Feed(t, binds);
        Assertions.Check(ao == 7 && composite == 21 && events == 2, $"The game AO is found at its own bind, before the composite ({ao}, {composite}; {events} events)");
    }

    static void OnlyTheAoTargetIsTheGameAo()
    {
        Bind[] others =
        [
            GameAo() with { Dsv = D }, GameAo() with { Views = 2 }, GameAo() with { W0 = W, H0 = H }, GameAo() with { W0 = 860, H0 = 360 },
            GameAo() with { Fmt0 = 10 }, GameAo() with { Fmt0 = 91 }, GameAo() with { Rtv0 = 0 },
        ];
        foreach (var other in others)
        {
            var t = new CompositeBindTracker();
            t.BeginFrame();
            var (composite, ao, _) = Feed(t, [SceneClear(), GBuffer(), other, Light(D), Composite()]);
            Assertions.Check(ao < 0 && composite == 4 && !t.GameAoSeen, $"{other} isn't the game AO ({ao})");
        }

        // Only between the G-Buffer and the lights, and only the first.
        var late = new CompositeBindTracker();
        late.BeginFrame();
        Assertions.Check(Feed(late, [GameAo(), SceneClear(), GBuffer(), Light(D), GameAo(), Composite()]).Ao < 0, "Before the G-Buffer or after a light bind it isn't taken");
        late.BeginFrame();
        Assertions.Check(Feed(late, [SceneClear(), GBuffer(), GameAo(), GameAo() with { Rtv0 = 0x60000 }, Light(D), Composite()]) is { Ao: 2, Events: 2 },
            "One texture a frame is reported");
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

        Assertions.Check(v.Check(t1) == GameAoCheck.Found && v.Texture == t1 && v.Mismatches == 0, "The first texture is cached, not a mismatch");
        Assertions.Check(v.Check(t1) == GameAoCheck.Validated && v.Validated == 1, "The same texture validates");

        // Another texture is known before our AO goes into it, so it is taken like the first.
        Assertions.Check(v.Check(t2) == GameAoCheck.Found && v.Texture == t2 && v.Mismatches == 0, "Another texture takes the cache");

        // A composite without one: a mismatch that drops the cache; three in a row latch.
        Assertions.Check(v.Check(0) == GameAoCheck.Mismatch && v.Texture == 0, "No texture: a mismatch, the cache dropped");
        Assertions.Check(v.Check(0) == GameAoCheck.Mismatch && v.MismatchRun == 2, "And the next one");
        Assertions.Check(v.Check(t2) == GameAoCheck.Found && v.MismatchRun == 0, "A texture found again ends the run");
        Assertions.Check(v.Check(0) == GameAoCheck.Mismatch && v.Check(0) == GameAoCheck.Mismatch &&
                         v.Check(0) == GameAoCheck.Latched && v.Latched && v.Texture == 0,
            "Three mismatches in a row latch mid-frame off and drop the cache");
        Assertions.Check(v.Check(t1) == GameAoCheck.Latched, "Latched stays latched");

        // A new mode: everything from zero.
        v.Reset();
        Assertions.Check(!v.Latched && v.Validated == 0 && v.Mismatches == 0 && v.MismatchRun == 0 && v.Texture == 0, "Reset clears it all");

        // A resize forgets the texture: the next one, even at the same address, is held anew.
        v.Check(t1);
        v.Forget();
        Assertions.Check(v.Texture == 0 && v.Check(t1) == GameAoCheck.Found && v.Mismatches == 0, "After Forget (a resize) the texture is found anew");
    }
}