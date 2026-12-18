using System.Numerics;
using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

internal static class DropShadowScenarios
{
    private sealed class FakeHost : IPostFxHost
    {
        public bool InGPose { get; set; } = true;
        public int SyncCount { get; private set; }
        public int DisableCount { get; private set; }
        public PostFxStatus Status => new(SyncCount > DisableCount, false, false, 0, 0, 0, 0, 0, 0, false, false, null);
        public void SyncHooks(bool anyActive) => SyncCount++;
        public void Disable() => DisableCount++;
    }

    const uint W = 1280;
    const uint H = 720;
    const float Near = 0.1f;
    const float Far = 1000f;

    public static void Run()
    {
        Scenarios.Run(SanitizeClampsAndFallsBack);
        Scenarios.Run(BoundsFromBonesAddsMarginAndSkipsEmpty);
        Scenarios.Run(SubjectsHoldAtMostFourBoxes);
        Scenarios.Run(OffsetFollowsTheAngle);
        Scenarios.Run(OffsetMatchesTheProjectionExactly);
        Scenarios.Run(OffsetAndBlurShrinkWithDepthAndAreCapped);
        Scenarios.Run(InactiveWithoutBoxesOrthoOrBehindCamera);
        Scenarios.Run(OutlineBuildsFromMetresAndIsCapped);
        Scenarios.Run(FrameParamsMatchTheShaderSize);
        Scenarios.Run(RecordRoundtripsAndOldFilesStillLoad);
        Scenarios.Run(ControllerCountsAndResets);
    }

    static (Matrix4x4 View, Matrix4x4 Projection) Camera() =>
        (Matrix4x4.CreateLookAt(Vector3.Zero, -Vector3.UnitZ, Vector3.UnitY),
         Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3f, (float)W / H, Near, Far));

    // One box centred <paramref name="depth"/> metres in front of the camera.
    static DropShadowSubjects OneBoxAt(float depth, float x = 0f)
    {
        var subjects = default(DropShadowSubjects);
        subjects.Add(new Vector3(x - 0.5f, -1f, -depth - 0.3f), new Vector3(x + 0.5f, 1f, -depth + 0.3f), -1f);
        return subjects;
    }

    static DropShadowFrameParams Build(DropShadowSettings s, in DropShadowSubjects subjects, bool isOrtho = false) =>
        DropShadowMath.Build(s, subjects, W, H, Near, Far, Vector2.One, hasDepth: true, reversedZ: true, isOrtho: isOrtho, camera: Camera());

    static readonly DropShadowSettings On = DropShadowSettings.Default with { Enabled = true };

    static void SanitizeClampsAndFallsBack()
    {
        var wild = new DropShadowSettings
        {
            Enabled = true,
            Color = new Vector3(2f, -1f, float.NaN),
            Opacity = 5f,
            AngleDegrees = 999f,
            DistanceMeters = float.PositiveInfinity,
            SoftnessMeters = 9f,
            MarginMeters = -1f,
            FloorOffsetMeters = float.NaN,
            DebugView = (DropShadowDebugView)42,
        }.Sanitize();
        Assertions.Check(wild.Color == new Vector3(1f, 0f, 0f), $"Drop shadow colour clamps to 0-1 and NaN goes to 0 ({wild.Color})");
        Assertions.Check(wild.Opacity == 1f && wild.AngleDegrees == 360f && wild.SoftnessMeters == 0.5f && wild.MarginMeters == 0f,
            "Drop shadow opacity, angle, softness and margin clamp to their ranges");
        Assertions.Check(wild.DistanceMeters == DropShadowSettings.Default.DistanceMeters && wild.FloorOffsetMeters == DropShadowSettings.Default.FloorOffsetMeters,
            "Drop shadow non-finite distance and floor offset fall back to the defaults");
        Assertions.Check(wild.DebugView == DropShadowDebugView.Final, "Drop shadow unknown debug view falls back to Final");

        var d = DropShadowSettings.Default;
        Assertions.Check(!d.Enabled && d.Color == Vector3.Zero && d.Opacity == 0.6f && d.DistanceMeters == 0.15f && d.SoftnessMeters == 0.04f &&
            d.MarginMeters == 0.20f && d.FloorOffsetMeters == 0.02f && d.BehindSubjectOnly && d.DebugView == DropShadowDebugView.Final,
            "Drop shadow defaults are as designed");
        var dir = DropShadowMath.Direction(d.AngleDegrees);
        Assertions.Check(dir.X > 0.5f && dir.Y > 0.5f, $"Drop shadow default angle falls down-right ({dir})");
    }

    static void BoundsFromBonesAddsMarginAndSkipsEmpty()
    {
        Vector3[] bones = [new(1f, 0f, -2f), new(-1f, 1.8f, -3f), new(float.NaN, 9f, 9f), new(0.5f, 0.9f, -2.5f)];
        var box = DropShadowMath.BoundsFromBones(bones, 0.2f);
        Assertions.Check(box is { } b && Vector3.Distance(b.Min, new Vector3(-1.2f, -0.2f, -3.2f)) < 1e-5f &&
            Vector3.Distance(b.Max, new Vector3(1.2f, 2.0f, -1.8f)) < 1e-5f,
            $"BoundsFromBones spans the finite bones grown by the margin ({box})");
        Assertions.Check(DropShadowMath.BoundsFromBones([], 0.2f) == null, "BoundsFromBones with no bones gives no box");
        Assertions.Check(DropShadowMath.BoundsFromBones([new Vector3(float.NaN)], 0.2f) == null, "BoundsFromBones with only non-finite bones gives no box");

        var fallback = DropShadowMath.DefaultBox(new Vector3(10f, 2f, -5f), new Vector3(1.5f));
        Assertions.Check(Vector3.Distance(fallback.Min, new Vector3(9.1f, 2f, -5.9f)) < 1e-4f && Vector3.Distance(fallback.Max, new Vector3(10.9f, 5.3f, -4.1f)) < 1e-4f,
            $"DefaultBox stands on the feet, scaled ({fallback})");
    }

    static void SubjectsHoldAtMostFourBoxes()
    {
        var s = default(DropShadowSubjects);
        for (var i = 0; i < 4; i++)
            Assertions.Check(s.Add(new Vector3(i), new Vector3(i + 1), i), $"Subject box {i} is added");
        Assertions.Check(!s.Add(Vector3.Zero, Vector3.One, 0f) && s.Count == 4, "A fifth subject box is refused");
        Assertions.Check(s.Box(3).Min == new Vector4(3f, 3f, 3f, 3f) && s.Box(3).Max.X == 4f, "Subject box 3 reads back with its floor in Min.w");
        var bad = default(DropShadowSubjects);
        Assertions.Check(!bad.Add(new Vector3(float.NaN), Vector3.One, 0f) && bad.Count == 0, "A non-finite subject box is refused");
    }

    static void OffsetFollowsTheAngle()
    {
        var subjects = OneBoxAt(4f);
        var right = Build(On with { AngleDegrees = 0f }, subjects).OffsetUv;
        var down = Build(On with { AngleDegrees = 90f }, subjects).OffsetUv;
        var downLeft = Build(On with { AngleDegrees = 135f }, subjects).OffsetUv;
        Assertions.Check(right.X > 0f && MathF.Abs(right.Y) < 1e-6f, $"Angle 0 offsets right ({right})");
        Assertions.Check(down.Y > 0f && MathF.Abs(down.X) < 1e-6f, $"Angle 90 offsets down ({down})");
        // In pixels the 135 degree offset is exactly diagonal (the angle is true on screen, not in uv).
        Assertions.Check(downLeft.X < 0f && downLeft.Y > 0f && MathF.Abs(-downLeft.X * W - downLeft.Y * H) < 1e-2f,
            $"Angle 135 offsets down-left at a true 45 degrees on screen ({downLeft.X * W}, {downLeft.Y * H} px)");
    }

    static void OffsetMatchesTheProjectionExactly()
    {
        // 1 m to the side of (and below) the box centre, projected through view * projection, lands where Build's offset says.
        var (view, proj) = Camera();
        var centre = new Vector3(0.3f, 0f, -4f);
        var subjects = OneBoxAt(4f, 0.3f);
        static Vector2 Uv(Vector3 world, Matrix4x4 viewProj)
        {
            var clip = Vector4.Transform(new Vector4(world, 1f), viewProj);
            return new Vector2(clip.X / clip.W * 0.5f + 0.5f, 0.5f - clip.Y / clip.W * 0.5f);
        }
        var vp = view * proj;
        var at = Uv(centre, vp);
        var sideways = Uv(centre + Vector3.UnitX, vp) - at;
        var below = Uv(centre - Vector3.UnitY, vp) - at;
        var built0 = Build(On with { AngleDegrees = 0f, DistanceMeters = 1f }, subjects).OffsetUv;
        var built90 = Build(On with { AngleDegrees = 90f, DistanceMeters = 1f }, subjects).OffsetUv;
        Assertions.Check(Vector2.Distance(sideways, built0) < 1e-4f, $"1 m right projects to Build's offset ({sideways} vs {built0})");
        Assertions.Check(Vector2.Distance(below, built90) < 1e-4f, $"1 m down projects to Build's offset ({below} vs {built90})");
    }

    static void OffsetAndBlurShrinkWithDepthAndAreCapped()
    {
        var s = On with { DistanceMeters = 0.3f, SoftnessMeters = 0.1f };
        var near = Build(s, OneBoxAt(4f));
        var far = Build(s, OneBoxAt(8f));
        Assertions.Check(MathF.Abs(near.OffsetUv.Length() - 2f * far.OffsetUv.Length()) < 1e-5f,
            $"Offset halves at twice the depth ({near.OffsetUv.Length()} vs {far.OffsetUv.Length()})");
        Assertions.Check(near.BlurSigmaPx > 0f && MathF.Abs(near.BlurSigmaPx - 2f * far.BlurSigmaPx) < 1e-4f,
            $"Blur halves at twice the depth ({near.BlurSigmaPx} vs {far.BlurSigmaPx})");

        var huge = Build(On with { DistanceMeters = 2f, SoftnessMeters = 0.5f }, OneBoxAt(0.2f));
        var offsetPx = new Vector2(huge.OffsetUv.X * W, huge.OffsetUv.Y * H).Length();
        Assertions.Check(offsetPx <= DropShadowMath.MaxOffsetScreenHeights * H + 1e-2f && offsetPx > 0.4f * H,
            $"Offset is capped at half the screen height ({offsetPx} px)");
        Assertions.Check(huge.BlurSigmaPx == DropShadowMath.MaxBlurSigmaHalfPx, $"Blur sigma is capped ({huge.BlurSigmaPx})");

        var sharp = Build(On with { SoftnessMeters = 0f }, OneBoxAt(4f));
        Assertions.Check(sharp.BlurSigmaPx == 0f && sharp.BoxCount == 1, "Zero softness gives a zero blur, still active");
    }

    static void InactiveWithoutBoxesOrthoOrBehindCamera()
    {
        var none = Build(On, default);
        Assertions.Check(none.BoxCount == 0 && none.Opacity == 0f, "No boxes leaves the drop shadow inactive");

        var ortho = Build(On, OneBoxAt(4f), isOrtho: true);
        Assertions.Check(ortho.BoxCount == 0 && ortho.Opacity == 0f, "An orthographic camera leaves the drop shadow inactive");

        var behind = default(DropShadowSubjects);
        behind.Add(new Vector3(-0.5f, -1f, 4.7f), new Vector3(0.5f, 1f, 5.3f), -1f);
        var built = Build(On, behind);
        Assertions.Check(built.BoxCount == 0 && built.Opacity == 0f, "Every box behind the camera leaves the drop shadow inactive");

        // Box 0 behind the camera, box 1 in front at 8 m: active, the offset from box 1's depth.
        var mixed = behind;
        mixed.Add(new Vector3(-0.5f, -1f, -8.3f), new Vector3(0.5f, 1f, -7.7f), -1f);
        var fromSecond = Build(On, mixed);
        var reference = Build(On, OneBoxAt(8f));
        Assertions.Check(fromSecond.BoxCount == 2 && fromSecond.Opacity == On.Opacity &&
            Vector2.Distance(fromSecond.OffsetUv, reference.OffsetUv) < 1e-6f && MathF.Abs(fromSecond.BlurSigmaPx - reference.BlurSigmaPx) < 1e-5f,
            $"A box behind the camera before one in front: active, offset from the one in front ({fromSecond.OffsetUv} vs {reference.OffsetUv})");

        var off = Build(DropShadowSettings.Default, OneBoxAt(4f));
        Assertions.Check(off.BoxCount == 0, "A drop shadow turned off builds inactive");

        var noDepth = DropShadowMath.Build(On, OneBoxAt(4f), W, H, Near, Far, Vector2.One, hasDepth: false, reversedZ: true, isOrtho: false, camera: Camera());
        Assertions.Check(noDepth.BoxCount == 0, "No depth leaves the drop shadow inactive");

        var on = Build(On with { FloorOffsetMeters = 0.1f }, OneBoxAt(4f));
        Assertions.Check(on.BoxCount == 1 && on.Opacity == On.Opacity && MathF.Abs(on.Box0Min.W - (-0.9f)) < 1e-5f,
            $"An active build carries the box with the floor offset added ({on.Box0Min.W})");
    }

    static void OutlineBuildsFromMetresAndIsCapped()
    {
        var clamped = (On with { OutlineMeters = 9f }).Sanitize().OutlineMeters;
        var nan = (On with { OutlineMeters = float.NaN }).Sanitize().OutlineMeters;
        var negative = (On with { OutlineMeters = -1f }).Sanitize().OutlineMeters;
        Assertions.Check(clamped == 0.30f && nan == 0f && negative == 0f && DropShadowSettings.Default.OutlineMeters == 0f,
            $"Outline width clamps to 0-0.30 m, non-finite to 0, default 0 ({clamped}, {nan}, {negative})");

        // At 4 m, H 720, fov 60: full-res pixels per metre = M22 * H / (2 * 4); the outline width in half-res px is half that times the metres.
        var (_, proj) = Camera();
        var halfPxPerMeter = proj.M22 * H / (2f * 4f) * 0.5f;
        var sharp = Build(On with { OutlineMeters = 0.1f, SoftnessMeters = 0f }, OneBoxAt(4f));
        Assertions.Check(MathF.Abs(sharp.DilateSigmaPx - 0.1f * halfPxPerMeter * 0.5f) < 1e-4f,
            $"Outline sigma is half the width in half-res px ({sharp.DilateSigmaPx} vs {0.1f * halfPxPerMeter * 0.5f})");
        Assertions.Check(sharp.OutlineThreshold == DropShadowMath.OutlineThreshold && MathF.Abs(sharp.OutlineSlope - sharp.DilateSigmaPx / DropShadowMath.OutlineEdgeDensity) < 1e-3f,
            "Outline carries its threshold and remap slope");
        Assertions.Check((sharp.Flags & (uint)DropShadowFlags.OutlineRemapComposite) != 0 && (sharp.Flags & (uint)DropShadowFlags.OutlineRemapTaps) == 0,
            "Outline with no softness thresholds in the composite");
        var soft = Build(On with { OutlineMeters = 0.1f, SoftnessMeters = 0.1f }, OneBoxAt(4f));
        Assertions.Check(soft.BlurSigmaPx >= DropShadowMath.CrispSoftSigmaHalfPx && (soft.Flags & (uint)DropShadowFlags.OutlineRemapTaps) != 0 &&
            (soft.Flags & (uint)DropShadowFlags.OutlineRemapComposite) == 0, "Outline with softness thresholds each soft-blur tap");

        var far = Build(On with { OutlineMeters = 0.1f }, OneBoxAt(8f));
        Assertions.Check(MathF.Abs(sharp.DilateSigmaPx - 2f * far.DilateSigmaPx) < 1e-4f, "Outline width halves at twice the depth");

        var huge = Build(On with { OutlineMeters = 0.3f }, OneBoxAt(0.2f));
        Assertions.Check(huge.DilateSigmaPx == DropShadowMath.MaxOutlineHalfPx * 0.5f && DropShadowMath.MaxOutlineHalfPx == 96f,
            $"Outline width caps at 96 half-res px, sigma 48 ({huge.DilateSigmaPx})");

        var none = Build(On, OneBoxAt(4f));
        Assertions.Check(none.DilateSigmaPx == 0f && none.OutlineThreshold == 0f && none.OutlineSlope == 0f && none.OutlineReserved == 0f &&
            (none.Flags & (uint)(DropShadowFlags.OutlineRemapComposite | DropShadowFlags.OutlineRemapTaps)) == 0,
            "Outline 0 leaves the outline row zero and its flags clear");
        Assertions.Check(Build(On with { OutlineMeters = 0.1f }, default).DilateSigmaPx == 0f, "An inactive build has no outline");
    }

    static void FrameParamsMatchTheShaderSize()
    {
        var size = System.Runtime.InteropServices.Marshal.SizeOf<DropShadowFrameParams>();
        Assertions.Check(size == DropShadowFrameParams.SizeBytes && size == 288 && size % 16 == 0,
            $"DropShadowFrameParams is the documented 288 bytes, 18 float4 rows ({size})");
    }

    static void RecordRoundtripsAndOldFilesStillLoad()
    {
        var shadow = new DropShadowSettings
        {
            Enabled = true,
            Color = new Vector3(0.1f, 0.2f, 0.3f),
            Opacity = 0.75f,
            AngleDegrees = 200f,
            DistanceMeters = 0.4f,
            SoftnessMeters = 0.08f,
            OutlineMeters = 0.12f,
            MarginMeters = 0.35f,
            FloorOffsetMeters = -0.05f,
            BehindSubjectOnly = false,
            DebugView = DropShadowDebugView.Matte,
        };
        var rec = new PostFxRecord(DropShadow: shadow);
        Assertions.Check(rec.HoldsAnything, "PostFxRecord with only a drop shadow holds something");
        var txt = PostFxRecords.ToText(rec, out var err);
        Assertions.Check(txt != null && err == null, $"Drop shadow record writes ({err})");
        var back = PostFxRecords.Read(JsonNode.Parse(txt!), out err);
        Assertions.Check(back?.DropShadow == shadow && err == null, $"Drop shadow roundtrips every field ({back?.DropShadow}, {err})");

        var legacy = PostFxRecords.Read(JsonNode.Parse("{\"Version\":1,\"Ssgi\":{\"Enabled\":true,\"RadiusMeters\":2.2}}"), out var legacyErr);
        Assertions.Check(legacy is { DropShadow: null, Ssgi.Enabled: true } && legacyErr == null, "A record from before the drop shadow reads cleanly without one");

        var bad = PostFxRecords.Read(JsonNode.Parse("{\"Version\":1,\"DropShadow\":{\"Enabled\":true,\"DebugView\":\"Nope\"}}"), out var badErr);
        Assertions.Check(bad == null && badErr != null, $"A drop shadow with an unknown debug view is refused ({badErr})");

        var partial = PostFxRecords.Read(JsonNode.Parse("{\"Version\":1,\"DropShadow\":{\"Enabled\":true}}"), out var partialErr);
        Assertions.Check(partial?.DropShadow == DropShadowSettings.Default with { Enabled = true } && partialErr == null,
            "A drop shadow block with missing keys reads the defaults");
        Assertions.Check(partial?.DropShadow?.OutlineMeters == 0f, "A drop shadow saved before the outline reads outline 0");
    }

    static void ControllerCountsAndResets()
    {
        var host = new FakeHost();
        var ctrl = new PostFxController(host);
        Assertions.Check(!ctrl.AnyEnabled && ctrl.ActiveCount == 0, "Controller starts with no drop shadow");
        Assertions.Check(ctrl.SetDropShadow(On) == null && ctrl.AnyEnabled && ctrl.ActiveCount == 1 && host.SyncCount == 1,
            "Drop shadow enables, counts and syncs the hooks");
        var captured = ctrl.CaptureRecord();
        Assertions.Check(captured?.DropShadow is { Enabled: true }, "CaptureRecord keeps the drop shadow");
        ctrl.ResetAll();
        Assertions.Check(!ctrl.AnyEnabled && ctrl.ActiveCount == 0 && ctrl.DropShadow == DropShadowSettings.Default, "ResetAll clears the drop shadow");
        Assertions.Check(ctrl.ApplyRecord(captured!) == null && ctrl.DropShadow.Enabled, "ApplyRecord brings the drop shadow back");

        host.InGPose = false;
        ctrl.ResetAll();
        Assertions.Check(ctrl.SetDropShadow(On) == PostFxController.NotInGPose && !ctrl.DropShadow.Enabled, "Drop shadow refuses outside GPose");
    }
}
