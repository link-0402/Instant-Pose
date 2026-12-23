using System.Numerics;
using System.Text.Json.Nodes;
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
        Scenarios.Run(OldRecordsWithSsrStillLoad);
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

        var built = ShaderLightsMath.Build(dirty, new EffectView(1920, 1080, 0.1f, 1000f, Vector2.One, true, true, false, null), Vector2.One, true);
        Assertions.Check(built.LightCount == 24, "ShaderLightsMath packs up to 24 enabled lights");

        var ssgi = new SsgiSettings { Intensity = 99f, Directions = 50, Steps = 1, DebugView = (SsgiDebugView)7 }.Sanitize();
        Assertions.Check(ssgi.Directions == 12 && ssgi.Steps == 2 && ssgi.DebugView == SsgiDebugView.Final, "SsgiSettings sanitize bounds");
    }

    static void PresetsBuildAndApplyCleanly()
    {
        var studio = ShaderLightsPresets.Apply(ShaderLightsSettings.Default, "Three-Point Studio", Vector3.Zero, -Vector3.UnitZ);
        Assertions.Check(studio is { Enabled: true, Lights.Length: 3 }, "Three-Point Studio adds Key, Fill and Rim");

        var gi = SsgiPresets.Apply(SsgiSettings.Default with { Enabled = true }, "Warm Studio GI");
        Assertions.Check(gi is { Intensity: > 1.0f }, "SSGI presets apply cleanly");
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
            Ssgi: new SsgiSettings { Enabled = true, Intensity = 1.25f, RadiusMeters = 2.2f });

        Assertions.Check(rec.HoldsAnything, "PostFxRecord HoldsAnything with Phase 9b active");
        var txt = PostFxRecords.ToText(rec, out var err);
        Assertions.Check(txt != null && err == null, "Phase 9b PostFxRecord serializes cleanly");
        var back = PostFxRecords.FromText(txt!, out err);
        Assertions.Check(back != null && err == null, "Phase 9b PostFxRecord deserializes cleanly");
        Assertions.Check(back!.ShaderLights?.Lights.Length == 1 && MathF.Abs(back.ShaderLights.Lights[0].Intensity - 5.5f) < 1e-4f,
            "ShaderLights item roundtrips cleanly");
        Assertions.Check(back.Ssgi is { Enabled: true } && MathF.Abs(back.Ssgi.RadiusMeters - 2.2f) < 1e-4f,
            "Ssgi roundtrips cleanly");
    }

    // An "Ssr" block as PostFxRecords.Write produced it before SSR was removed.
    const string OldSsrBlock =
        "\"Ssr\":{\"Enabled\":true,\"Intensity\":0.9,\"MaxRoughness\":0.55,\"FloorBoost\":0.6,\"MaxDistance\":16,\"Thickness\":0.35," +
        "\"Steps\":28,\"EdgeFade\":0.14,\"FresnelBias\":0.06,\"DebugView\":\"Final\"}";
    const string MixedEffects = "{\"Version\":1,\"Ssgi\":{\"Enabled\":true,\"RadiusMeters\":2.2}," + OldSsrBlock + "}";
    const string SsrOnlyEffects = "{\"Version\":1," + OldSsrBlock + "}";

    static void OldRecordsWithSsrStillLoad()
    {
        var mixed = PostFxRecords.Read(JsonNode.Parse(MixedEffects), out var mixedErr);
        Assertions.Check(mixed is { Ssgi: { Enabled: true } } && mixedErr == null && MathF.Abs(mixed.Ssgi.RadiusMeters - 2.2f) < 1e-4f,
            "Old record with SSR and SSGI reads cleanly, keeping SSGI");

        var ssrOnly = PostFxRecords.Read(JsonNode.Parse(SsrOnlyEffects), out var ssrOnlyErr);
        Assertions.Check(ssrOnly is { HoldsAnything: false } && ssrOnlyErr == null, "Old SSR-only record reads cleanly as holding nothing");

        var temp = Path.Combine(Path.GetTempPath(), "ip-effects-presets-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var file = Path.Combine(temp, PostFxPresetStore.FileName);
            File.WriteAllText(file,
                "{\"Version\":1,\"Presets\":[{\"Name\":\"Mixed\",\"Effects\":" + MixedEffects + "},{\"Name\":\"Floor only\",\"Effects\":" + SsrOnlyEffects + "}]}");
            var warnings = new List<string>();
            var store = new PostFxPresetStore(temp, warnings.Add);
            Assertions.Check(store.Problem == null && warnings.Count == 0 && store.Presets.Count == 1 && store.Find("Mixed") is { Record.Ssgi.Enabled: true },
                $"Old EffectsPresets.json with SSR loads without a problem, the SSR-only preset dropped quietly ({store.Problem})");
            Assertions.Check(Directory.GetFiles(temp).SequenceEqual([file]), "Old EffectsPresets.json with SSR is not backed up as unreadable");
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }
}
