using System.Numerics;
using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

internal static class DepthLightingScenarios
{
    public static void Run()
    {
        Scenarios.Run(SanitizeAndPresetsWork);
        Scenarios.Run(RimDirectionLinksBrightestLight);
        Scenarios.Run(PostFxRecordRoundtripsDepthLighting);
    }

    static void SanitizeAndPresetsWork()
    {
        var dirty = new DepthLightingSettings
        {
            Enabled = true,
            AoStrength = 9f,
            AoRadiusMeters = 0.01f,
            Directions = 99,
            Steps = 1,
            RimAngleDegrees = 405f,
            DebugView = (DepthLightDebugView)42,
        }.Sanitize();

        Assertions.Check(MathF.Abs(dirty.AoStrength - 2f) < 1e-4f, "AoStrength clamped to 2.0");
        Assertions.Check(dirty.AoRadiusMeters >= 0.10f, "AoRadius clamped to 0.10");
        Assertions.Check(dirty.Directions == 4 && dirty.Steps == 2, "Directions/Steps clamped cleanly");
        Assertions.Check(MathF.Abs(dirty.RimAngleDegrees - 45f) < 1e-4f, "Azimuth wraps to [0..360)");
        Assertions.Check(dirty.DebugView == DepthLightDebugView.Final, "Invalid DebugView resets to Final");

        var drama = DepthLightingPresets.Apply(dirty, "Dramatic Backlight");
        Assertions.Check(drama is { RimEnabled: true } && drama.RimIntensity > 1.5f,
            "Dramatic Backlight preset enables rim lighting");
    }

    static void RimDirectionLinksBrightestLight()
    {
        var light = new FogLightInput(new Vector3(5f, 2f, -3f), new Vector3(1f, 0.5f, 0.2f), 4f, 10f);
        var built = DepthLightingMath.Build(
            DepthLightingSettings.Default with { Enabled = true, RimEnabled = true, RimLinkBrightestLight = true },
            1920, 1080, 0.1f, 1000f, Vector2.One, true, true, false,
            (Matrix4x4.Identity, Matrix4x4.Identity), light);

        Assertions.Check(built.RimDirView.X > 0.5f && built.RimColorLin.X > built.RimColorLin.Z,
            $"RimDirView points toward linked light ({built.RimDirView}) and inherits warm light tint");
    }

    static void PostFxRecordRoundtripsDepthLighting()
    {
        var rec = new PostFxRecord(DepthLighting: new DepthLightingSettings
        {
            Enabled = true,
            AoStrength = 0.9f,
            AoRadiusMeters = 0.75f,
            RimEnabled = true,
            RimIntensity = 1.3f,
            DebugView = DepthLightDebugView.AOOnly,
        });

        var text = PostFxRecords.ToText(rec, out var err);
        Assertions.Check(err == null && text != null, "DepthLighting serializes cleanly");
        var back = PostFxRecords.FromText(text!, out var err2);
        Assertions.Check(err2 == null && back?.DepthLighting != null, "DepthLighting deserializes cleanly");
        Assertions.Check(back!.DepthLighting!.RimEnabled && back.DepthLighting.DebugView == DepthLightDebugView.AOOnly,
            "DepthLighting fields survive roundtrip");
    }
}
