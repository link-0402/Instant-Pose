using System.Numerics;
using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

internal static class PostFxScenarios
{
    public static void Run()
    {
        Scenarios.Run(RecordRoundtripAndClipboard);
        Scenarios.Run(SceneRecordBackwardCompatibility);
        Scenarios.Run(PresetStoreCrud);
        Scenarios.Run(ControllerLifecycle);
        Scenarios.Run(SceneSizeGateSkipsFlip);
        Scenarios.Run(FogLeavesEffectsRecords);
        Scenarios.Run(SceneFogRoundTrip);
    }

    // The fog is the World editor's now: the effects' record, apply, count and reset leave it out, but an older record's fog still reads.
    static void FogLeavesEffectsRecords()
    {
        var host = new FakePostFxHost { InGPose = true };
        var controller = new PostFxController(host);
        var fog = HeightFogSettings.Default with { Enabled = true, FloorY = 1.5f };
        controller.SetHeightFog(fog);
        Assertions.Check(controller.CaptureRecord() == null && controller.ActiveCount == 0 && controller.AnyEnabled && host.HooksOn,
            "fog: alone, the effects capture nothing and count none, but the hooks draw it");

        controller.SetGodRays(GodRaySettings.Default with { Enabled = true });
        var captured = controller.CaptureRecord();
        Assertions.Check(captured is { HeightFog: null, GodRays.Enabled: true } && controller.ActiveCount == 1, "fog: the effects' record leaves the fog out");
        Assertions.Check(!PostFxRecords.Write(captured!).ContainsKey("HeightFog"), "fog: the effects' written record has no HeightFog block");

        var older = new PostFxRecord(HeightFog: fog with { FloorY = -4 });
        Assertions.Check(controller.ApplyRecord(older) == null && controller.HeightFog.FloorY == 1.5f && !controller.GodRays.Enabled,
            "fog: an effects record replaces the effects and leaves the fog as it is");

        var text = PostFxRecords.ToText(older, out _);
        var back = PostFxRecords.FromText(text!, out var problem);
        Assertions.Check(problem == null && back is { HoldsAnything: true, HeightFog: { Enabled: true, FloorY: -4f } }, "fog: an older record with fog still reads");

        controller.SetGodRays(GodRaySettings.Default with { Enabled = true });
        controller.ResetEffects();
        Assertions.Check(!controller.GodRays.Enabled && controller.HeightFog == fog.Sanitize() && host.HooksOn, "fog: the effects' Reset all keeps the fog on");
        controller.Clear();
        Assertions.Check(!controller.HeightFog.Enabled && !host.HooksOn, "fog: Clear (GPose end, zone change) clears the fog too");
    }

    static void SceneFogRoundTrip()
    {
        var scene = new SceneRecord(DateTime.UtcNow, 1251, 0, new SceneOrigin(Vector3.Zero, 0f), [], [], [], [], null, [],
            Fog: HeightFogSettings.Default with { Enabled = true, FloorY = 2.5f, FogColor = new Vector3(0.1f, 0.2f, 0.3f) });
        var json = SceneRecords.Write(scene, out var writeErr);
        Assertions.Check(json != null && writeErr == null, "scene fog: writes");
        var read = SceneRecords.Read(json!);
        Assertions.Check(read.Scene?.Fog is { Enabled: true, FloorY: 2.5f } fog && Vector3.Distance(fog.FogColor, new Vector3(0.1f, 0.2f, 0.3f)) < 1e-5f && read.LeftOut.Count == 0,
            "scene fog: round-trips under its own key");

        var root = JsonNode.Parse(json!)!.AsObject();
        root.Remove("Fog");
        var older = SceneRecords.Read(System.Text.Encoding.UTF8.GetBytes(root.ToJsonString()));
        Assertions.Check(older.Scene != null && older.Scene.Fog == null && older.Problem == null, "scene fog: an older file without Fog reads, no fog");

        root["Fog"] = 3;
        var bad = SceneRecords.Read(System.Text.Encoding.UTF8.GetBytes(root.ToJsonString()));
        Assertions.Check(bad.Scene is { Fog: null } && bad.LeftOut.Any(line => line.StartsWith("Skipped the fog", StringComparison.Ordinal)),
            "scene fog: an unreadable fog is left out, the rest reads");
    }

    static void SceneSizeGateSkipsFlip()
    {
        var gate = new SceneSizeGate();
        Assertions.Check(!gate.Settled(3439, 1439), "scene size gate: first tick holds off");
        Assertions.Check(gate.Settled(3439, 1439), "scene size gate: same size draws");
        Assertions.Check(!gate.Settled(2293, 960), "scene size gate: DLSS size flip holds one tick");
        Assertions.Check(gate.Settled(2293, 960), "scene size gate: draws again once settled");
        gate.Reset();
        Assertions.Check(!gate.Settled(2293, 960), "scene size gate: tick after reset holds off");
    }

    static void RecordRoundtripAndClipboard()
    {
        var empty = new PostFxRecord();
        Assertions.Check(!empty.HoldsAnything, "postfx record: empty record holds nothing");

        var settings = GodRaySettings.Default with
        {
            Enabled = true,
            SourceMode = GodRaySourceMode.WorldSpot,
            WorldPos = new Vector3(1.5f, 2.25f, -3.5f),
            HasWorldPos = true,
            Intensity = 2.1f,
            UseDepth = true,
        };
        var record = new PostFxRecord(settings);
        Assertions.Check(record.HoldsAnything && PostFxRecords.Problem(record) == null, "postfx record: valid record passes validation");

        var text = PostFxRecords.ToText(record, out var err);
        Assertions.Check(text != null && err == null, "postfx record: ToText serializes cleanly");
        var parsed = PostFxRecords.FromText(text!, out err);
        Assertions.Check(parsed != null && err == null && parsed.GodRays is { Enabled: true } gr &&
                         gr.SourceMode == GodRaySourceMode.WorldSpot &&
                         Vector3.Distance(gr.WorldPos, settings.WorldPos) < 1e-4f &&
                         MathF.Abs(gr.Intensity - 2.1f) < 1e-4f && gr.UseDepth,
            "postfx record: FromText roundtrips all fields");

        var bad = new PostFxRecord(settings with { Intensity = float.NaN });
        Assertions.Check(PostFxRecords.Problem(bad) != null, "postfx record: non-finite intensity rejected");
    }

    static void SceneRecordBackwardCompatibility()
    {
        var baseScene = new SceneRecord(
            DateTime.UtcNow,
            1251,
            0,
            new SceneOrigin(Vector3.Zero, 0f),
            [],
            [],
            [],
            [],
            null,
            []);

        var jsonNoEffects = SceneRecords.Write(baseScene, out var writeErr);
        Assertions.Check(jsonNoEffects != null && writeErr == null, "scene: writes with null Effects");

        // Verify legacy scene JSON without "Effects" property loads cleanly.
        var root = JsonNode.Parse(jsonNoEffects!)!.AsObject();
        root.Remove("Effects");
        var readLegacy = SceneRecords.Read(System.Text.Encoding.UTF8.GetBytes(root.ToJsonString()));
        Assertions.Check(readLegacy.Scene != null && readLegacy.Problem == null && readLegacy.Scene.Effects == null,
            "scene: legacy file missing Effects reads with Effects == null");

        var withEffects = baseScene with
        {
            Effects = new PostFxRecord(GodRaySettings.Default with { Enabled = true, Intensity = 1.75f }),
        };
        var jsonWithEffects = SceneRecords.Write(withEffects, out writeErr);
        Assertions.Check(jsonWithEffects != null && writeErr == null, "scene: writes non-null Effects");
        var readEffects = SceneRecords.Read(jsonWithEffects!);
        Assertions.Check(readEffects.Scene?.Effects?.GodRays is { Enabled: true } gr && MathF.Abs(gr.Intensity - 1.75f) < 1e-4f,
            "scene: roundtrips Effects cleanly");

        Assertions.Check((SceneParts.All & SceneParts.Effects) != 0 && SceneLoadChoices.Each.Contains(SceneParts.Effects),
            "scene load: SceneParts.Effects is included in All and load choices");
    }

    static void PresetStoreCrud()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"instantpose-fx-presets-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var store = new PostFxPresetStore(dir);
            var rec = new PostFxRecord(GodRaySettings.Default with { Enabled = true, Intensity = 1.8f });
            Assertions.Check(store.Save("Moody Hall", rec) == null && store.Presets.Count == 1, "preset store: saves persisted preset");
            Assertions.Check(store.Save("Temp Test", rec, persist: false) == null && store.Unsaved && store.Presets.Count == 2,
                "preset store: unsaved Bridge edit stays separate");
            store.DropUnsaved();
            Assertions.Check(!store.Unsaved && store.Presets.Count == 1, "preset store: DropUnsaved reverts to disk list");

            var reloaded = new PostFxPresetStore(dir);
            Assertions.Check(reloaded.Find("moody hall") is { Record.GodRays: { Intensity: > 1.7f } },
                "preset store: reloads saved preset case-insensitively");
            Assertions.Check(reloaded.Rename("Moody Hall", "Warm Hall") == null && reloaded.Delete("Warm Hall") == null && reloaded.Presets.Count == 0,
                "preset store: rename and delete succeed");
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    static void ControllerLifecycle()
    {
        var host = new FakePostFxHost();
        var controller = new PostFxController(host);

        Assertions.Check(controller.SetGodRays(GodRaySettings.Default with { Enabled = true }) == PostFxController.NotInGPose && !controller.AnyEnabled,
            "postfx controller: refuses enabling outside GPose");

        host.InGPose = true;
        Assertions.Check(controller.SetGodRays(GodRaySettings.Default with { Enabled = true, Intensity = 2.0f }) == null &&
                         controller.AnyEnabled && controller.ActiveCount == 1 && host.HooksOn,
            "postfx controller: enables hooks in GPose");

        controller.SetBypass(true);
        Assertions.Check(controller.Bypass && controller.AnyEnabled && host.HooksOn,
            "postfx controller: Compare Original keeps settings while flagged Bypass");

        var captured = controller.CaptureRecord();
        Assertions.Check(captured is { HoldsAnything: true }, "postfx controller: CaptureRecord captures enabled effects");

        controller.ResetAll();
        Assertions.Check(!controller.AnyEnabled && !controller.Bypass && !host.HooksOn,
            "postfx controller: ResetAll clears settings and disables hooks");

        Assertions.Check(controller.ApplyRecord(captured!) == null && controller.AnyEnabled && !controller.Bypass && host.HooksOn,
            "postfx controller: ApplyRecord restores saved effects");
    }

    internal sealed class FakePostFxHost : IPostFxHost
    {
        public bool InGPose { get; set; }
        public bool HooksOn { get; private set; }
        public PostFxStatus Status => new(HooksOn, HooksOn, false, HooksOn ? 1 : 0, 0, 0, 0, 0, 0, false, false, null);

        public void SyncHooks(bool anyActive) => HooksOn = anyActive;
        public void Disable() => HooksOn = false;
    }
}
