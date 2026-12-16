using System.Numerics;
using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

internal static class ShaderLightsScenarios
{
    public static void Run()
    {
        Scenarios.Run(SanitizeBoundsAndMax24Lights);
        Scenarios.Run(PresetsBuildAndApplyCleanly);
        Scenarios.Run(PostFxRecordRoundtripsPhase9bSettings);
    }

    static void SanitizeBoundsAndMax24Lights()
    {
        var many = Enumerable.Range(0, 30)
            .Select(i => new ShaderLightItem
            {
                Id = $"id{i}",
                Name = $"Light {i}",
                Intensity = float.NaN,
                Range = 999f,
                SpotInnerDeg = 80f,
                SpotOuterDeg = 50f,
            })
            .ToArray();

        var dirty = new ShaderLightsSettings
        {
            Enabled = true,
            GlobalIntensity = 99f,
            ShadowStrength = 5f,
            SssWrap = 3f,
            DebugView = (ShaderLightDebugView)99,
            Lights = many,
        }.Sanitize();

        Assertions.Check(dirty.Lights.Length == ShaderLightsSettings.MaxLights, "Light list capped at MaxLights (24)");
        Assertions.Check(MathF.Abs(dirty.GlobalIntensity - 5f) < 1e-4f, "GlobalIntensity clamped to 5.0");
        Assertions.Check(dirty.ShadowStrength <= 1f && dirty.SssWrap <= 0.8f, "ShadowStrength & SssWrap clamped");
        Assertions.Check(dirty.DebugView == ShaderLightDebugView.Final, "Invalid ShaderLightDebugView resets");
        Assertions.Check(dirty.Lights[0].SpotOuterDeg > dirty.Lights[0].SpotInnerDeg, "Spot outer angle stays > inner angle");
        Assertions.Check(MathF.Abs(dirty.Lights[0].Intensity - 3.0f) < 1e-4f, "NaN light intensity resets to fallback");

        var built = ShaderLightsMath.Build(dirty, 1920, 1080, 0.1f, 1000f, Vector2.One, Vector2.One, true, true, true, false, null);
        Assertions.Check(built.LightCount == 24, "ShaderLightsMath packs up to 24 enabled lights");

        var ssgi = new SsgiSettings { Intensity = 99f, Directions = 50, Steps = 1, DebugView = (SsgiDebugView)7 }.Sanitize();
        Assertions.Check(ssgi.Directions == 12 && ssgi.Steps == 2 && ssgi.DebugView == SsgiDebugView.Final, "SsgiSettings sanitize bounds");

        var ssr = new SsrSettings { MaxRoughness = 9f, Steps = 100, EdgeFade = 0f, DebugView = (SsrDebugView)9 }.Sanitize();
        Assertions.Check(ssr.MaxRoughness <= 1f && ssr.Steps == 64 && ssr.EdgeFade >= 0.02f && ssr.DebugView == SsrDebugView.Final, "SsrSettings sanitize bounds");
    }

    static void PresetsBuildAndApplyCleanly()
    {
        var studio = ShaderLightsPresets.Apply(ShaderLightsSettings.Default, "Three-Point Studio", Vector3.Zero, -Vector3.UnitZ);
        Assertions.Check(studio is { Enabled: true, Lights.Length: 3 }, "Three-Point Studio adds Key, Fill and Rim");

        var gi = SsgiPresets.Apply(SsgiSettings.Default with { Enabled = true }, "Warm Studio GI");
        var sr = SsrPresets.Apply(SsrSettings.Default with { Enabled = true }, "Polished Marble");
        Assertions.Check(gi is { Intensity: > 1.0f } && sr is { FloorBoost: > 0.5f }, "SSGI & SSR presets apply cleanly");
    }

    static void PostFxRecordRoundtripsPhase9bSettings()
    {
        var rec = new PostFxRecord(
            ShaderLights: new ShaderLightsSettings
            {
                Enabled = true,
                GlobalIntensity = 1.4f,
                Lights =
                [
                    new ShaderLightItem { Id = "k1", Name = "Key", Type = ShaderLightType.Spot, Position = new(1, 2, 3), Intensity = 5.5f }
                ],
            },
            Ssgi: new SsgiSettings { Enabled = true, Intensity = 1.25f, RadiusMeters = 2.2f },
            Ssr: new SsrSettings { Enabled = true, Intensity = 0.9f, FloorBoost = 0.6f });

        Assertions.Check(rec.HoldsAnything, "PostFxRecord HoldsAnything with Phase 9b active");
        var txt = PostFxRecords.ToText(rec, out var err);
        Assertions.Check(txt != null && err == null, "Phase 9b PostFxRecord serializes cleanly");
        var back = PostFxRecords.FromText(txt!, out err);
        Assertions.Check(back != null && err == null, "Phase 9b PostFxRecord deserializes cleanly");
        Assertions.Check(back!.ShaderLights?.Lights.Length == 1 && MathF.Abs(back.ShaderLights.Lights[0].Intensity - 5.5f) < 1e-4f,
            "ShaderLights item roundtrips cleanly");
        Assertions.Check(back.Ssgi is { Enabled: true } && MathF.Abs(back.Ssgi.RadiusMeters - 2.2f) < 1e-4f,
            "Ssgi roundtrips cleanly");
        Assertions.Check(back.Ssr is { Enabled: true } && MathF.Abs(back.Ssr.FloorBoost - 0.6f) < 1e-4f,
            "Ssr roundtrips cleanly");
    }
}
