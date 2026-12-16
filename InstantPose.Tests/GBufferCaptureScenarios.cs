using System.Numerics;
using InstantPose.Graphics;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

internal static class GBufferCaptureScenarios
{
    public static void Run()
    {
        Scenarios.Run(GBufferTrackerMatchesOpaqueMrtOncePerFrame);
        Scenarios.Run(CaptureLastTracksFinalHairGBufferPass);
        Scenarios.Run(NormalProbeClassifiesWorldVsViewSpace);
    }

    static void GBufferTrackerMatchesOpaqueMrtOncePerFrame()
    {
        var tracker = new GBufferCaptureTracker();
        tracker.BeginFrame();

        nint solidDsv = 0x5000;
        nint hairDsv = 0x5100;
        nint rt0 = 0x1000, rt1 = 0x1001, rt2 = 0x1002;
        nint shadowRt0 = 0x2000;
        uint minW = (uint)(3440 * 0.85f);
        uint minH = (uint)(1440 * 0.85f);

        // #1..#20 shadow maps (numViews=1) -> ignored
        Assertions.Check(tracker.OnBind(1, shadowRt0, 0, 0, 0, 2048, 2048, solidDsv, minW, minH, false, out _, out _, out _) == GBufferBindAction.None,
            "Shadow pass is ignored");

        // Hair MRT (#79, 3 views on hairDsv) -> ignored because not solidDsv and numViews < 4
        Assertions.Check(tracker.OnBind(3, rt0, rt1, rt2, hairDsv, 3440, 1440, solidDsv, minW, minH, false, out _, out _, out _) == GBufferBindAction.None,
            "Hair depth 3-view pass is ignored");

        // Primary G-Buffer #23: solidDsv + views=5 + full res
        var act = tracker.OnBind(5, rt0, rt1, rt2, solidDsv, 3440, 1440, solidDsv, minW, minH, false, out _, out _, out _);
        Assertions.Check(act == GBufferBindAction.TrackCurrent && tracker.Tracking,
            "Primary solid 5-view G-Buffer MRT (#23) is tracked");

        // Same targets rebound during pass -> stays Tracking
        act = tracker.OnBind(5, rt0, rt1, rt2, solidDsv, 3440, 1440, solidDsv, minW, minH, false, out _, out _, out _);
        Assertions.Check(act == GBufferBindAction.None && tracker.Tracking,
            "Rebinding same G-Buffer MRTs continues tracking cleanly");

        // Switching away triggers single copy
        act = tracker.OnBind(1, shadowRt0, 0, 0, solidDsv, 3440, 1440, solidDsv, minW, minH, false, out var c0, out var c1, out var c2);
        Assertions.Check(act == GBufferBindAction.CopyTracked && c0 == rt0 && c1 == rt1 && c2 == rt2,
            "Transition away from #23 triggers copy of RT0..RT2");

        // Second pass later in frame does nothing
        Assertions.Check(tracker.OnBind(5, rt0, rt1, rt2, solidDsv, 3440, 1440, solidDsv, minW, minH, false, out _, out _, out _) == GBufferBindAction.None,
            "At most one G-Buffer capture occurs per frame");
    }

    static void CaptureLastTracksFinalHairGBufferPass()
    {
        var tracker = new GBufferCaptureTracker(captureLast: true);
        tracker.BeginFrame();

        nint hairDsv = 0x5100;
        nint rt0A = 0x3000, rt1A = 0x3001, rt2A = 0x3002;
        nint rt0B = 0x3100, rt1B = 0x3101, rt2B = 0x3102;
        uint minW = (uint)(3440 * 0.85f);
        uint minH = (uint)(1440 * 0.85f);

        // #93 hair pre-pass
        Assertions.Check(tracker.OnBind(4, rt0A, rt1A, rt2A, hairDsv, 3440, 1440, hairDsv, minW, minH, false, out _, out _, out _) == GBufferBindAction.TrackCurrent,
            "First 4-view hair pass (#93) starts tracking");
        Assertions.Check(tracker.OnBind(1, 0x4000, 0, 0, hairDsv, 3440, 1440, hairDsv, minW, minH, false, out var c0, out _, out _) == GBufferBindAction.CopyTracked && c0 == rt0A,
            "Transition off #93 copies first hair pass");
        Assertions.Check(!tracker.CapturedThisFrame,
            "captureLast mode keeps tracker open for later #95 hair pass");

        // #95 final hair pass
        Assertions.Check(tracker.OnBind(4, rt0B, rt1B, rt2B, hairDsv, 3440, 1440, hairDsv, minW, minH, false, out _, out _, out _) == GBufferBindAction.TrackCurrent,
            "Second 4-view hair pass (#95) re-tracks");
        Assertions.Check(tracker.OnBind(1, 0x4000, 0, 0, 0, 3440, 1440, hairDsv, minW, minH, false, out var f0, out var f1, out var f2) == GBufferBindAction.CopyTracked &&
            f0 == rt0B && f1 == rt1B && f2 == rt2B,
            "Transition off #95 copies final hair G-Buffer RT0..RT2");
    }

    static void NormalProbeClassifiesWorldVsViewSpace()
    {
        // Pitched + yawed camera so world and view axes differ clearly
        var rot = Matrix4x4.CreateRotationY(1.1f) * Matrix4x4.CreateRotationX(0.45f);
        var view = Matrix4x4.CreateTranslation(new Vector3(0f, -1f, -5f)) * rot;
        var worldN = Vector3.Normalize(new Vector3(0.75f, 0.35f, -0.55f));
        var viewN = Vector3.Normalize(Vector3.TransformNormal(worldN, view));

        // 1. If RT0 encodes World normal:
        var rawWorldRgb = worldN * 0.5f + new Vector3(0.5f);
        var worldRes = GBufferNormalProbe.Analyze(rawWorldRgb, viewN, view);
        Assertions.Check(worldRes.Valid && worldRes.InferredSpace.StartsWith("World", StringComparison.Ordinal) && worldRes.DotWorld > 0.99f,
            $"NormalProbe identifies World-space normal cleanly (space={worldRes.InferredSpace}, dotW={worldRes.DotWorld:F3})");

        // 2. If RT0 encodes View normal:
        var rawViewRgb = viewN * 0.5f + new Vector3(0.5f);
        var viewRes = GBufferNormalProbe.Analyze(rawViewRgb, viewN, view);
        Assertions.Check(viewRes.Valid && viewRes.InferredSpace.StartsWith("View", StringComparison.Ordinal) && viewRes.DotView > 0.99f,
            $"NormalProbe identifies View-space normal cleanly (space={viewRes.InferredSpace}, dotV={viewRes.DotView:F3})");
    }
}
