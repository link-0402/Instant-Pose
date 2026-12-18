using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

internal static class EngineHooksScenarios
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
        Scenarios.Run(OldRecordsWithPreTonemapHdrStillLoad);
    }

    static void EngineHooksSanitizeAndRoundtrip()
    {
        var dirty = new EngineHooksSettings { CaptureGBuffer = true, GBufferDebugView = (GBufferDebugView)42 }.Sanitize();
        Assertions.Check(dirty.GBufferDebugView == GBufferDebugView.Final, "Invalid GBufferDebugView resets to Final");

        var rec = new PostFxRecord(EngineHooks: new EngineHooksSettings { CaptureGBuffer = true, GBufferDebugView = GBufferDebugView.Normals });
        Assertions.Check(rec.HoldsAnything, "PostFxRecord holds enabled EngineHooks");

        var text = PostFxRecords.ToText(rec, out var err);
        Assertions.Check(text != null && err == null, "EngineHooks serializes cleanly");
        var back = PostFxRecords.FromText(text!, out err);
        Assertions.Check(back?.EngineHooks != null && err == null, "EngineHooks deserializes cleanly");
        Assertions.Check(back!.EngineHooks!.CaptureGBuffer && back.EngineHooks.GBufferDebugView == GBufferDebugView.Normals,
            "G-Buffer settings roundtrip faithfully");
        Assertions.Check(!text!.Contains("Hdr", StringComparison.Ordinal), "EngineHooks no longer writes HDR keys");

        // Legacy records without EngineHooks remain readable and default EngineHooks to null
        var legacyJson = JsonNode.Parse("""{"Version":1,"ColorGrade":{"Enabled":true}}""");
        var legacy = PostFxRecords.Read(legacyJson, out var legacyErr);
        Assertions.Check(legacy != null && legacyErr == null && legacy.EngineHooks == null,
            "Legacy PostFxRecord without EngineHooks parses with EngineHooks = null");
    }

    static void PostFxControllerGuardsAndTracksEngineHooks()
    {
        var outside = new PostFxController(new FakeHost(inGPose: false));
        var denied = outside.SetEngineHooks(new EngineHooksSettings { CaptureGBuffer = true });
        Assertions.Check(denied == PostFxController.NotInGPose, "EngineHooks refused outside GPose");

        var host = new FakeHost(inGPose: true);
        var ctrl = new PostFxController(host);
        ctrl.SetEngineHooks(new EngineHooksSettings { CaptureGBuffer = true });
        Assertions.Check(ctrl.AnyEnabled && ctrl.ActiveCount == 1 && host.SyncCount == 1,
            "Enabling EngineHooks hooks pipeline without extra effects");
        ctrl.ResetAll();
        Assertions.Check(!ctrl.AnyEnabled && !ctrl.EngineHooks.AnyEnabled && host.DisableCount == 1,
            "ResetAll clears EngineHooks and disables hooks");
    }

    // EngineHooks blocks as PostFxRecords.Write produced them before the Pre-Tonemap HDR capture was removed.
    const string OldMixedEffects =
        "{\"Version\":1,\"EngineHooks\":{\"UsePreTonemapHdr\":true,\"HdrDebugView\":\"NitsHeatmap\",\"CaptureGBuffer\":true,\"GBufferDebugView\":\"Albedo\"}}";
    const string OldHdrOnlyEffects =
        "{\"Version\":1,\"EngineHooks\":{\"UsePreTonemapHdr\":true,\"HdrDebugView\":\"HdrHeatmap\",\"CaptureGBuffer\":false,\"GBufferDebugView\":\"Final\"}}";

    static void OldRecordsWithPreTonemapHdrStillLoad()
    {
        var mixed = PostFxRecords.Read(JsonNode.Parse(OldMixedEffects), out var mixedErr);
        Assertions.Check(mixed is { EngineHooks: { CaptureGBuffer: true, GBufferDebugView: GBufferDebugView.Albedo } } && mixedErr == null,
            $"Old record with Pre-Tonemap HDR and the G-Buffer reads cleanly, keeping the G-Buffer ({mixedErr})");

        var bogus = PostFxRecords.Read(JsonNode.Parse(OldMixedEffects.Replace("NitsHeatmap", "NoSuchView")), out var bogusErr);
        Assertions.Check(bogus is { EngineHooks.CaptureGBuffer: true } && bogusErr == null, "An unknown old HdrDebugView no longer fails the record");

        var hdrOnly = PostFxRecords.Read(JsonNode.Parse(OldHdrOnlyEffects), out var hdrOnlyErr);
        Assertions.Check(hdrOnly is { HoldsAnything: false } && hdrOnlyErr == null, "Old HDR-only record reads cleanly as holding nothing");

        var temp = Path.Combine(Path.GetTempPath(), "ip-effects-presets-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var file = Path.Combine(temp, PostFxPresetStore.FileName);
            File.WriteAllText(file,
                "{\"Version\":1,\"Presets\":[{\"Name\":\"Mixed\",\"Effects\":" + OldMixedEffects + "},{\"Name\":\"HDR only\",\"Effects\":" + OldHdrOnlyEffects + "}]}");
            var warnings = new List<string>();
            var store = new PostFxPresetStore(temp, warnings.Add);
            Assertions.Check(store.Problem == null && warnings.Count == 0 && store.Presets.Count == 1 && store.Find("Mixed") is { Record.EngineHooks.CaptureGBuffer: true },
                $"Old EffectsPresets.json with Pre-Tonemap HDR loads without a problem, the HDR-only preset dropped quietly ({store.Problem})");
            Assertions.Check(Directory.GetFiles(temp).SequenceEqual([file]), "Old EffectsPresets.json with Pre-Tonemap HDR is not backed up as unreadable");
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }
}
