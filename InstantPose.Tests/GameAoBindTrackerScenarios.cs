using InstantPose.Graphics;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// <see cref="GameAoBindTracker"/> on the measured OMSetRenderTargets traces (3440x1440, vault note "FFXIV Frame Render Order"): a
/// housing room outside GPose (DLSS) and in GPose (2026-12-19), and an inn room in GPose (2026-12-24). Pointers are the traces' own low bits.
/// </summary>
internal static class GameAoBindTrackerScenarios
{
    private const uint W = 3440, H = 1440;
    private static readonly uint MinW = (uint)(W * 0.85f);
    private static readonly uint MinH = (uint)(H * 0.85f);

    private const nint D = 0x53AA0;         // solid depth
    private const nint HairDepth = 0x524A0;
    private const nint S = 0x53D60;         // scene colour, RGBA16F
    private const nint GBuf0 = 0x203E0;
    private const nint GameAoTex = 0x579E0; // BGRA8, half size

    private readonly record struct Bind(uint Views, nint Rtv0, uint Fmt0, uint W0, uint H0, uint Fmt1, nint Dsv);

    public static void Run()
    {
        Scenarios.Run(FindsTheGameAoInEveryTrace);
        Scenarios.Run(NothingWithoutTheGBuffer);
        Scenarios.Run(MissingAtTheFirstLight);
        Scenarios.Run(OnlyTheAoTargetIsTheGameAo);
        Scenarios.Run(BeginFrameResets);
        Scenarios.Run(FormatsOnlyWhereNeeded);
        Scenarios.Run(GameAoTextureChecks);
        Scenarios.Run(GameAoValidatorDecides);
    }

    private static Bind Shadow() => new(1, 0x70000, 41, 2048, 2048, 0, 0x71000);
    private static Bind GBufferClear() => new(3, GBuf0, 87, W, H, 87, D);
    private static Bind Scene() => new(1, S, 10, W, H, 0, D);
    private static Bind GBuffer() => new(5, GBuf0, 87, W, H, 87, D);
    private static Bind LinearDepth() => new(1, 0x519A0, 34, 1720, 720, 0, 0);
    private static Bind GameAo() => new(1, GameAoTex, 87, 1720, 720, 0, 0);
    private static Bind ShadowMask() => new(1, 0x565A0, 10, W, H, 0, D);
    private static Bind Light(nint dsv) => new(2, 0x21F60, 26, W, H, 26, dsv);
    private static Bind HairGBuffer() => new(5, 0x52000, 87, W, H, 87, HairDepth);
    private static Bind Reflections() => new(1, 0x563E0, 87, 1720, 720, 0, 0x56120);

    // runB_full1: #26 G-Buffer clear, #27 S, #28 G-Buffer, #32 linear depth, #41 the game AO, #45/#49/#53 lights, #57 hair G-Buffer,
    // #66 hair lights, #75 the composite into S, #92 a half-size BGRA8 target of the reflections. runB_gpose1 has the same order.
    private static List<Bind> Housing() =>
    [
        Shadow(), Shadow(), GBufferClear(), Scene(), GBuffer(), LinearDepth(), GameAo(),
        Light(D), Light(D), HairGBuffer(), Light(HairDepth), Scene(), Reflections(),
    ];

    // The inn room: #13 a small BGRA8 target, #15 S, #16 G-Buffer, #22 a depth pyramid level, #27 the AO blurred, #28 an unbind, #29 the game
    // AO, #31/#32 shadow masks, #33/#39/#45 lights (their point lights read the game AO), #54 hair G-Buffer, #58 hair lights, #71 the composite.
    private static List<Bind> InnRoom() =>
    [
        Shadow(), new(1, 0x0C260, 87, 256, 256, 0, 0), Scene(), GBuffer(),
        new(8, 0x468E0, 41, 860, 360, 41, 0), new(1, 0x57620, 10, W, H, 0, 0), new(8, 0x519A0, 34, 1720, 720, 0, 0), GameAo(),
        ShadowMask(), ShadowMask() with { Dsv = 0 }, Light(D), Light(D), Light(D), HairGBuffer(), Light(HairDepth), Scene(), Reflections(),
    ];

    /// <summary>Feeds the binds and returns every event with its index.</summary>
    private static List<(GameAoBindEvent Event, int At)> Feed(GameAoBindTracker t, List<Bind> binds, nint depth = D)
    {
        t.BeginFrame();
        var events = new List<(GameAoBindEvent, int)>();
        for (var i = 0; i < binds.Count; i++)
        {
            var b = binds[i];
            // As the hook does: formats and size only where the tracker asks for them.
            var read = t.NeedsFormats(b.Views, b.Dsv);
            var e = read ? t.OnBind(b.Views, b.Rtv0, b.Fmt0, b.W0, b.H0, b.Fmt1, b.Dsv, depth, MinW, MinH)
                : t.OnBind(b.Views, b.Rtv0, 0, 0, 0, 0, b.Dsv, depth, MinW, MinH);
            if (e != GameAoBindEvent.None)
                events.Add((e, i));
        }
        return events;
    }

    private static string Text(List<(GameAoBindEvent Event, int At)> events) => string.Join(", ", events.Select(e => $"{e.Event} at {e.At}"));

    static void FindsTheGameAoInEveryTrace()
    {
        foreach (var (what, binds) in new[] { ("housing", Housing()), ("inn room", InnRoom()) })
        {
            var t = new GameAoBindTracker();
            var events = Feed(t, binds);
            var ao = binds.IndexOf(GameAo());
            Assertions.Check(events.SequenceEqual([(GameAoBindEvent.Bound, ao), (GameAoBindEvent.Ready, ao + 1)]) && t.Finished,
                $"{what}: the game AO is found at its bind and ready at the next one ({Text(events)}; expected {ao})");
            Assertions.Check(ao + 1 <= binds.IndexOf(Light(D)), $"{what}: ready before the first light's draws, which read it");
        }
    }

    static void NothingWithoutTheGBuffer()
    {
        var t = new GameAoBindTracker();
        var events = Feed(t, Housing().Where(b => !(b.Views >= 4 && b.Dsv == D)).ToList());
        Assertions.Check(events.Count == 0 && !t.GBufferSeen, $"Without the G-Buffer bind nothing is reported ({Text(events)})");
        // A G-Buffer at a quarter of the size (a reflection or a thumbnail render) isn't the frame's; nor is one on another depth.
        events = Feed(t, Housing().Select(b => b.Views >= 4 && b.Dsv == D ? b with { W0 = 860, H0 = 360 } : b).ToList());
        Assertions.Check(events.Count == 0, $"A G-Buffer below full size isn't the frame's ({Text(events)})");
        events = Feed(t, Housing(), depth: 0x99990);
        Assertions.Check(events.Count == 0, $"Nor one on another depth ({Text(events)})");
    }

    static void MissingAtTheFirstLight()
    {
        var t = new GameAoBindTracker();
        List<Bind> binds = [Scene(), GBuffer(), LinearDepth(), Light(D), GameAo(), Light(D), Scene()];
        var events = Feed(t, binds);
        Assertions.Check(events.SequenceEqual([(GameAoBindEvent.Missing, 3)]) && t.Finished,
            $"A light bind without the game AO before it says so once, and one after it is too late ({Text(events)})");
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
            var events = Feed(new GameAoBindTracker(), [Scene(), GBuffer(), other, Light(D)]);
            Assertions.Check(events.SequenceEqual([(GameAoBindEvent.Missing, 3)]), $"{other} isn't the game AO ({Text(events)})");
        }
        var before = Feed(new GameAoBindTracker(), [GameAo(), Scene(), GBuffer(), Light(D)]);
        Assertions.Check(before.SequenceEqual([(GameAoBindEvent.Missing, 3)]), $"Before the G-Buffer it isn't taken ({Text(before)})");
        var two = Feed(new GameAoBindTracker(), [GBuffer(), GameAo(), GameAo() with { Rtv0 = 0x60000 }, Light(D)]);
        Assertions.Check(two.SequenceEqual([(GameAoBindEvent.Bound, 1), (GameAoBindEvent.Ready, 2)]), $"One texture a frame is reported ({Text(two)})");
    }

    static void BeginFrameResets()
    {
        var t = new GameAoBindTracker();
        Feed(t, InnRoom());
        t.BeginFrame();
        Assertions.Check(!t.GameAoSeen && !t.Finished && !t.GBufferSeen, "BeginFrame clears every flag");
        // Half a frame, cut off right after the AO bind: the next one starts over.
        Feed(t, [GBuffer(), GameAo()]);
        t.BeginFrame();
        Assertions.Check(t.OnBind(1, S, 10, W, H, 0, D, D, MinW, MinH) == GameAoBindEvent.None && !t.GBufferSeen, "Nothing carries over into the next frame");
    }

    static void FormatsOnlyWhereNeeded()
    {
        var t = new GameAoBindTracker();
        t.BeginFrame();
        Assertions.Check(t.NeedsFormats(5, D) && !t.NeedsFormats(1, D) && !t.NeedsFormats(1, 0), "Before the G-Buffer only a bind like it is read");
        t.OnBind(5, GBuf0, 87, W, H, 87, D, D, MinW, MinH);
        Assertions.Check(t.NeedsFormats(1, 0) && t.NeedsFormats(2, D) && !t.NeedsFormats(1, D) && !t.NeedsFormats(0, D), "After it the AO's and the lights' kind");
        t.OnBind(1, GameAoTex, 87, 1720, 720, 0, 0, D, MinW, MinH);
        Assertions.Check(!t.NeedsFormats(1, 0) && !t.NeedsFormats(2, D), "Once found, none");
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