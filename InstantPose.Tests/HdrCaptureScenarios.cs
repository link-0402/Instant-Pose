using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Graphics;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

internal static class HdrCaptureScenarios
{
    private sealed class FakeHost(bool inGPose = true) : IPostFxHost
    {
        public bool InGPose => inGPose;
        public int SyncCount { get; private set; }
        public int DisableCount { get; private set; }
        public void SyncHooks(bool anyActive) => SyncCount++;
        public void Disable() => DisableCount++;
        public PostFxStatus Status => new(SyncCount > DisableCount, false, false, 0, 0, 0, 0, 0, 0, false, false, null);
    }

    public static void Run()
    {
        Scenarios.Run(EngineHooksSanitizeAndRoundtrip);
        Scenarios.Run(PostFxControllerGuardsAndTracksEngineHooks);
        Scenarios.Run(HdrTrackerMatchesRealFrameSequenceAndDlss);
    }

    static void EngineHooksSanitizeAndRoundtrip()
    {
        var dirty = new EngineHooksSettings
        {
            UsePreTonemapHdr = true,
            HdrDebugView = (HdrDebugView)99,
            CaptureGBuffer = true,
            GBufferDebugView = (GBufferDebugView)42,
        }.Sanitize();

        Assertions.Check(dirty.HdrDebugView == HdrDebugView.Final, "Invalid HdrDebugView resets to Final");
        Assertions.Check(dirty.GBufferDebugView == GBufferDebugView.Final, "Invalid GBufferDebugView resets to Final");

        var rec = new PostFxRecord(EngineHooks: new EngineHooksSettings
        {
            UsePreTonemapHdr = true,
            HdrDebugView = HdrDebugView.HdrHeatmap,
            CaptureGBuffer = true,
            GBufferDebugView = GBufferDebugView.Normals,
        });
        Assertions.Check(rec.HoldsAnything, "PostFxRecord holds enabled EngineHooks");

        var text = PostFxRecords.ToText(rec, out var err);
        Assertions.Check(text != null && err == null, "EngineHooks serializes cleanly");
        var back = PostFxRecords.FromText(text!, out err);
        Assertions.Check(back?.EngineHooks != null && err == null, "EngineHooks deserializes cleanly");
        Assertions.Check(back!.EngineHooks!.UsePreTonemapHdr && back.EngineHooks.HdrDebugView == HdrDebugView.HdrHeatmap,
            "HDR settings roundtrip faithfully");
        Assertions.Check(back.EngineHooks.CaptureGBuffer && back.EngineHooks.GBufferDebugView == GBufferDebugView.Normals,
            "G-Buffer settings roundtrip faithfully");

        // Legacy records without EngineHooks remain readable and default EngineHooks to null
        var legacyJson = JsonNode.Parse("""{"Version":1,"ColorGrade":{"Enabled":true}}""");
        var legacy = PostFxRecords.Read(legacyJson, out var legacyErr);
        Assertions.Check(legacy != null && legacyErr == null && legacy.EngineHooks == null,
            "Legacy PostFxRecord without EngineHooks parses with EngineHooks = null");
    }

    static void PostFxControllerGuardsAndTracksEngineHooks()
    {
        var outside = new PostFxController(new FakeHost(inGPose: false));
        var denied = outside.SetEngineHooks(new EngineHooksSettings { UsePreTonemapHdr = true });
        Assertions.Check(denied == PostFxController.NotInGPose, "EngineHooks refused outside GPose");

        var host = new FakeHost(inGPose: true);
        var ctrl = new PostFxController(host);
        ctrl.SetEngineHooks(new EngineHooksSettings { UsePreTonemapHdr = true });
        Assertions.Check(ctrl.AnyEnabled && ctrl.ActiveCount == 1 && host.SyncCount == 1,
            "Enabling EngineHooks hooks pipeline without extra effects");
        ctrl.ResetAll();
        Assertions.Check(!ctrl.AnyEnabled && !ctrl.EngineHooks.AnyEnabled && host.DisableCount == 1,
            "ResetAll clears EngineHooks and disables hooks");
    }

    static void HdrTrackerMatchesRealFrameSequenceAndDlss()
    {
        var tracker = new HdrCaptureTracker();
        tracker.BeginFrame();

        const uint fmtRgba16F = D3D11Interop.DxgiFormatR16G16B16A16Float;
        const uint fmtR32F = D3D11Interop.DxgiFormatR32Float;
        nint hdrSceneA = 0x1000;
        nint hdrVignetteB = 0x2000;
        nint bloomHalf = 0x3000;
        nint bloomQuarter = 0x3100;
        nint adapt64 = 0x4000;
        nint adapt1 = 0x4100;
        nint backbuffer = 0x9000;
        nint solidDsv = 0x7000;

        // Replay native 3440x1440 sequence: #216 (before adapt) -> #221..#225 adapt -> #227 dsv!=0 -> #228..#241 bloom -> #242 target -> #243 transition
        uint minW = (uint)(3440 * 0.85f);
        uint minH = (uint)(1440 * 0.85f);

        Assertions.Check(tracker.OnBind(1, hdrSceneA, 0, fmtRgba16F, 3440, 1440, backbuffer, minW, minH, true, false, out _, out _, out _, out _) == HdrBindAction.None && !tracker.SeenAdaptation,
            "Pre-adaptation HDR pass #216 is ignored");

        tracker.OnBind(1, adapt64, 0, fmtRgba16F, 64, 64, backbuffer, minW, minH, true, false, out _, out _, out _, out _);
        Assertions.Check(tracker.SeenAdaptation, "64x64 adaptation pass arms HDR tracker");

        tracker.OnBind(1, adapt1, 0, fmtR32F, 1, 1, backbuffer, minW, minH, true, false, out _, out _, out _, out _);

        // #227 has solidDsv != 0 -> must be skipped
        Assertions.Check(tracker.OnBind(1, hdrSceneA, solidDsv, fmtRgba16F, 3440, 1440, backbuffer, minW, minH, true, false, out _, out _, out _, out _) == HdrBindAction.None,
            "HDR target #227 with DSV bound is ignored");

        // #228..#241 half-res bloom (1720x720) -> rejected by minW
        Assertions.Check(tracker.OnBind(1, bloomHalf, 0, fmtRgba16F, 1720, 720, backbuffer, minW, minH, true, false, out _, out _, out _, out _) == HdrBindAction.None,
            "Half-res bloom 1720x720 is rejected by 0.85x threshold");
        Assertions.Check(tracker.OnBind(1, bloomQuarter, 0, fmtRgba16F, 860, 360, backbuffer, minW, minH, true, false, out _, out _, out _, out _) == HdrBindAction.None,
            "Quarter-res bloom is rejected");

        // #242 Post-bloom pre-tonemap RGBA16F
        var act = tracker.OnBind(1, hdrSceneA, 0, fmtRgba16F, 3440, 1440, backbuffer, minW, minH, true, false, out _, out _, out _, out _);
        Assertions.Check(act == HdrBindAction.TrackCurrent && tracker.TrackingRtv0 == hdrSceneA,
            "First full-res post-adaptation no-DSV RGBA16F (#242) is tracked");

        // Transition to #243 triggers CopyTracked
        act = tracker.OnBind(1, hdrVignetteB, 0, fmtRgba16F, 3440, 1440, backbuffer, minW, minH, true, false, out var copyTex, out var cw, out var ch, out var cfmt);
        Assertions.Check(act == HdrBindAction.CopyTracked && copyTex == hdrSceneA && cw == 3440 && ch == 1440 && cfmt == fmtRgba16F,
            "Transition to #243 triggers copy of #242 once");

        // Subsequent passes #244..#249 do nothing
        Assertions.Check(tracker.OnBind(1, hdrSceneA, 0, fmtRgba16F, 3440, 1440, backbuffer, minW, minH, true, false, out _, out _, out _, out _) == HdrBindAction.None,
            "Only one HDR capture occurs per frame");

        // DLSS 0.67x scene size (2293x960 internal on 3440x1440 screen)
        tracker.BeginFrame();
        uint dlssMinW = (uint)(2293 * 0.85f);
        uint dlssMinH = (uint)(960 * 0.85f);
        tracker.OnBind(1, adapt64, 0, fmtRgba16F, 64, 64, backbuffer, dlssMinW, dlssMinH, true, false, out _, out _, out _, out _);
        Assertions.Check(tracker.OnBind(1, bloomHalf, 0, fmtRgba16F, 1146, 480, backbuffer, dlssMinW, dlssMinH, true, false, out _, out _, out _, out _) == HdrBindAction.None,
            "DLSS half-res bloom (1146x480) rejected cleanly");
        Assertions.Check(tracker.OnBind(1, hdrSceneA, 0, fmtRgba16F, 2304, 960, backbuffer, dlssMinW, dlssMinH, true, false, out _, out _, out _, out _) == HdrBindAction.TrackCurrent,
            "DLSS padded internal HDR buffer (2304x960) is tracked cleanly");
    }
}
