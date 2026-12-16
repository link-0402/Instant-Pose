using System.Numerics;
using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

internal static class BloomFlareScenarios
{
    public static void Run()
    {
        Scenarios.Run(SanitizeAndPresetsWork);
        Scenarios.Run(LightFlaresProjectSortAndCullBehindCamera);
        Scenarios.Run(PostFxRecordRoundtripsBloomFlare);
    }

    static void SanitizeAndPresetsWork()
    {
        var dirty = new BloomFlareSettings
        {
            Enabled = true,
            Intensity = 99f,
            Threshold = -1f,
            SoftKnee = 0f,
            Radius = 10f,
            FlareAngleDegrees = 250f,
            DebugView = (BloomDebugView)77,
        }.Sanitize();

        Assertions.Check(MathF.Abs(dirty.Intensity - 3f) < 1e-4f, "Intensity clamped to 3.0");
        Assertions.Check(dirty.Threshold == 0f, "Threshold clamped to 0");
        Assertions.Check(dirty.SoftKnee >= 0.05f, "SoftKnee clamped to 0.05");
        Assertions.Check(MathF.Abs(dirty.Radius - 2.5f) < 1e-4f, "Radius clamped to 2.5");
        Assertions.Check(MathF.Abs(dirty.FlareAngleDegrees - 90f) < 1e-4f, "FlareAngleDegrees clamped to 90");
        Assertions.Check(dirty.DebugView == BloomDebugView.Final, "Invalid DebugView resets to Final");

        var scifi = BloomFlarePresets.Apply(dirty, "Sci-Fi Anamorphic");
        Assertions.Check(scifi is { Enabled: true, EnableFlares: true } && scifi.FlareIntensity > 1f,
            "Sci-Fi Anamorphic preset sets flare intensity");
    }

    static void LightFlaresProjectSortAndCullBehindCamera()
    {
        var proj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3f, 16f / 9f, 0.1f, 1000f);
        var view = Matrix4x4.Identity;
        var lights = new FogLightInput[]
        {
            new(new Vector3(0f, 0f, 5f), Vector3.One, 10f, 10f),          // Behind camera -> culled
            new(new Vector3(-1f, 0f, -10f), Vector3.UnitZ, 1.5f, 10f),   // Weaker
            new(new Vector3(0f, 0f, -10f), Vector3.UnitX, 5.0f, 10f),    // Strongest center -> slot 0
        };

        var built = BloomFlareMath.Build(
            BloomFlareSettings.Default with { Enabled = true, EnableFlares = true, FlareIntensity = 1.0f },
            1280, 720, 0.1f, 1000f, Vector2.One, true, true, (view, proj), lights);

        Assertions.Check(built.FlareCount == 2, $"Only 2 in-front lights projected (got {built.FlareCount})");
        Assertions.Check(MathF.Abs(built.FlarePosDepthFade0.X - 0.5f) < 0.02f && built.FlareColorInt0.W >= 4.9f,
            "Brightest center light is sorted into Flare slot 0");
    }

    static void PostFxRecordRoundtripsBloomFlare()
    {
        var rec = new PostFxRecord(BloomFlare: new BloomFlareSettings
        {
            Enabled = true,
            Intensity = 0.8f,
            Halation = 0.65f,
            FlareLength = 0.9f,
            FlareTint = new Vector3(0.4f, 0.8f, 1.0f),
            DebugView = BloomDebugView.BloomOnly,
        });

        var text = PostFxRecords.ToText(rec, out var err);
        Assertions.Check(err == null && text != null, "BloomFlare serializes cleanly");
        var back = PostFxRecords.FromText(text!, out var err2);
        Assertions.Check(err2 == null && back?.BloomFlare != null, "BloomFlare deserializes cleanly");
        Assertions.Check(MathF.Abs(back!.BloomFlare!.Halation - 0.65f) < 1e-3f && back.BloomFlare.DebugView == BloomDebugView.BloomOnly,
            "BloomFlare fields survive roundtrip");
    }
}
