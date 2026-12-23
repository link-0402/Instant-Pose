using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

internal static class BokehDofScenarios
{
    public static void Run()
    {
        Scenarios.Run(ConstantBufferAndSanitize);
        Scenarios.Run(OpticalMathAndEyeAf);
        Scenarios.Run(PresetsAndPersistence);
    }

    static void ConstantBufferAndSanitize()
    {
        Assertions.Check(Marshal.SizeOf<DofFrameParams>() == 128, "dof: GPU constant buffer struct is 128 bytes");

        var dirty = new DofSettings
        {
            Enabled = true,
            FocusMode = (DofFocusMode)77,
            Sensor = (DofSensorPreset)88,
            WorldPos = new Vector3(float.NaN, 1f, 2f),
            HasWorldPos = true,
            ScreenPos = new Vector2(-1f, 5f),
            ManualDistance = -10f,
            FocusOffset = 100f,
            Aperture = 0.1f,
            MaxBlurRadius = 200f,
            ApertureBlades = 2,
            AnamorphicRatio = 9f,
            DebugView = (DofDebugView)55,
        };
        var clean = dirty.Sanitize();
        Assertions.Check(clean.FocusMode == DofFocusMode.TargetEyeAF && clean.Sensor == DofSensorPreset.FullFrame &&
                         clean.DebugView == DofDebugView.Final,
            "dof sanitize: invalid enums reset to defaults");
        Assertions.Check(!clean.HasWorldPos && clean.WorldPos == Vector3.Zero,
            "dof sanitize: non-finite world pos clears HasWorldPos");
        Assertions.Check(MathF.Abs(clean.Aperture - 1.0f) < 1e-4f && MathF.Abs(clean.MaxBlurRadius - 48.0f) < 1e-4f &&
                         clean.ApertureBlades == 5 && MathF.Abs(clean.AnamorphicRatio - 2.0f) < 1e-4f,
            "dof sanitize: optical bounds clamp correctly");
    }

    static void OpticalMathAndEyeAf()
    {
        var view = Matrix4x4.CreateLookAt(new Vector3(0f, 1.5f, 0f), new Vector3(0f, 1.5f, -5f), Vector3.UnitY);
        var proj = new Matrix4x4 { M11 = 4.72222f, M22 = 8.395f, M33 = 0f, M34 = -1f, M43 = 0.1f };

        var focalMm = DofMath.FocalLengthFromProjection(proj, 36f);
        Assertions.Check(MathF.Abs(focalMm - 85f) < 0.2f, $"dof math: projection M11=4.72 yields ~85mm ({focalMm:F1}mm)");

        var eyeDist = DofMath.ViewDistance(new Vector3(0f, 1.5f, -3.2f), view);
        Assertions.Check(eyeDist is { } d && MathF.Abs(d - 3.2f) < 1e-3f, "dof math: ViewDistance computes eye distance along camera -Z");

        var deadZone = DofMath.ComputeSignedCoCPx(3.02f, 3.0f, 85f, 1.4f, 36f, 24f, 1920f / 36f, 1f, 1f, 0.04f);
        var nearCoc = DofMath.ComputeSignedCoCPx(1.5f, 3.0f, 85f, 1.4f, 36f, 24f, 1920f / 36f, 1f, 1f, 0.04f);
        var farCoc = DofMath.ComputeSignedCoCPx(12.0f, 3.0f, 85f, 1.4f, 36f, 24f, 1920f / 36f, 1f, 1f, 0.04f);
        Assertions.Check(deadZone == 0f && nearCoc < -5f && farCoc > 5f,
            $"dof math: signed CoC sign & dead zone (dead={deadZone:F2}, near={nearCoc:F1}, far={farCoc:F1})");

        var orthoBuilt = DofMath.Build(
            DofSettings.Default with { Enabled = true }, new EffectView(1920, 1080, 0.1f, 1000f, Vector2.One,
            hasDepth: true, reversedZ: false, isOrtho: true, camera: (view, proj)), resolvedFocusMeters: 3f);
        Assertions.Check(orthoBuilt.MaxBlurPx == 0f, "dof build: disables blur on orthographic camera");
    }

    static void PresetsAndPersistence()
    {
        var baseSettings = DofSettings.Default with
        {
            Enabled = true,
            FocusMode = DofFocusMode.WorldSpot,
            WorldPos = new Vector3(2f, 1f, -4f),
            HasWorldPos = true,
            FocusOffset = 0.15f,
        };
        var preset = DofPresets.Apply(baseSettings, "85mm f/1.4 Portrait");
        Assertions.Check(preset != null && preset.FocusMode == DofFocusMode.WorldSpot && preset.HasWorldPos &&
                         MathF.Abs(preset.Aperture - 1.4f) < 1e-4f && MathF.Abs(preset.FocusOffset - 0.15f) < 1e-4f,
            "dof presets: preserves focus mode & placement");

        var record = new PostFxRecord(
            GodRaySettings.Default with { Enabled = true, Intensity = 1.4f },
            preset);
        var text = PostFxRecords.ToText(record, out var err);
        Assertions.Check(text != null && err == null, "dof persistence: serializes paired GodRays + BokehDof");
        var parsed = PostFxRecords.FromText(text!, out err);
        Assertions.Check(parsed?.BokehDof is { Enabled: true } d &&
                         d.FocusMode == DofFocusMode.WorldSpot &&
                         MathF.Abs(d.Aperture - 1.4f) < 1e-4f &&
                         d.ApertureBlades == 8 &&
                         parsed.GodRays is { Enabled: true },
            "dof persistence: roundtrips paired PostFxRecord cleanly");
    }
}
