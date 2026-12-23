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
        Scenarios.Run(AoParamsFollowQualityAndSwitches);
        Scenarios.Run(PostFxRecordRoundtripsDepthLighting);
        Scenarios.Run(OldDepthLightingRecordsLoad);
    }

    static void SanitizeAndPresetsWork()
    {
        var dirty = new DepthLightingSettings
        {
            Enabled = true,
            AoStrength = 9f,
            AoRadiusMeters = 0.01f,
            AoThicknessMeters = float.NaN,
            AoQuality = (AoQuality)7,
            AoFadeStartMeters = 90f,
            AoFadeEndMeters = 10f,
            AoProtectHighlights = 3f,
            RimAngleDegrees = 405f,
            DebugView = (DepthLightDebugView)42,
        }.Sanitize();

        Assertions.Check(MathF.Abs(dirty.AoStrength - 2f) < 1e-4f, "AoStrength clamped to 2.0");
        Assertions.Check(dirty.AoRadiusMeters >= 0.10f, "AoRadius clamped to 0.10");
        Assertions.Check(MathF.Abs(dirty.AoThicknessMeters - 0.25f) < 1e-4f, "A non-finite AO thickness falls back to the default");
        Assertions.Check(dirty.AoQuality == AoQuality.Balanced, "An unknown AO quality falls back to Balanced");
        Assertions.Check(dirty.AoFadeEndMeters > dirty.AoFadeStartMeters, $"AO fade end stays past its start ({dirty.AoFadeStartMeters} -> {dirty.AoFadeEndMeters})");
        Assertions.Check(dirty.AoProtectHighlights <= 1f, "Highlight protection clamped to 1");
        Assertions.Check(MathF.Abs(dirty.RimAngleDegrees - 45f) < 1e-4f, "Azimuth wraps to [0..360)");
        Assertions.Check(dirty.DebugView == DepthLightDebugView.Final, "Invalid DebugView resets to Final");

        var drama = DepthLightingPresets.Apply(dirty, "Dramatic Backlight");
        Assertions.Check(drama is { RimEnabled: true } && drama.RimIntensity > 1.5f,
            "Dramatic Backlight preset enables rim lighting");
        Assertions.Check(drama!.AoRadiusMeters == dirty.AoRadiusMeters && drama.AoStrength == dirty.AoStrength,
            "Rim presets leave the AO settings alone");

        var contact = DepthLightingPresets.Apply(DepthLightingSettings.Default with { AoEnabled = false, RimEnabled = true }, "Contact");
        Assertions.Check(contact is { AoEnabled: true, RimEnabled: true } && contact.AoRadiusMeters < 0.3f && contact.AoThicknessMeters < 0.1f,
            "Contact preset switches AO on with a tight radius and thin occluders, leaving the rim alone");
        var clean = DepthLightingPresets.Apply(DepthLightingSettings.Default, "Clean");
        Assertions.Check(clean is { AoQuality: AoQuality.Quality } && clean.AoStrength < 1f && clean.AoProtectHighlights > 0.8f,
            "Clean preset is gentle, at Quality, with strong highlight protection");
        var studio = DepthLightingPresets.Apply(clean!, "Studio");
        Assertions.Check(studio is { AoQuality: AoQuality.Balanced } && MathF.Abs(studio.AoProtectHighlights - 0.5f) < 1e-4f,
            "An AO preset after Clean doesn't keep Clean's quality or protection");
        Assertions.Check(DepthLightingPresets.Names.All(n => DepthLightingPresets.Apply(DepthLightingSettings.Default, n) != null),
            "Every listed preset applies");
        Assertions.Check(DepthLightingPresets.Apply(DepthLightingSettings.Default, "Studio Contact AO") == null,
            "The old AO presets are gone");
    }

    static void RimDirectionLinksBrightestLight()
    {
        var light = new FogLightInput(new Vector3(5f, 2f, -3f), new Vector3(1f, 0.5f, 0.2f), 4f, 10f);
        var built = DepthLightingMath.Build(
            DepthLightingSettings.Default with { Enabled = true, RimEnabled = true, RimLinkBrightestLight = true },
            new EffectView(1920, 1080, 0.1f, 1000f, Vector2.One, true, true, false,
            (Matrix4x4.Identity, Matrix4x4.Identity)), light);

        Assertions.Check(built.RimDirView.X > 0.5f && built.RimColorLin.X > built.RimColorLin.Z,
            $"RimDirView points toward linked light ({built.RimDirView}) and inherits warm light tint");
    }

    static void AoParamsFollowQualityAndSwitches()
    {
        var proj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3f, 16f / 9f, 0.1f, 1000f);
        AoFrameParams Ao(DepthLightingSettings s) =>
            DepthLightingMath.BuildAo(s, new EffectView(1920, 1080, 0.1f, 1000f, Vector2.One, true, true, false, (Matrix4x4.Identity, proj)));

        var perf = Ao(DepthLightingSettings.Default with { Enabled = true, AoQuality = AoQuality.Performance });
        var quality = Ao(DepthLightingSettings.Default with { Enabled = true, AoQuality = AoQuality.Quality });
        Assertions.Check((perf.Flags & (uint)AoFlags.HalfRes) != 0 && perf.Slices * perf.Steps < quality.Slices * quality.Steps &&
            (quality.Flags & (uint)AoFlags.HalfRes) == 0,
            $"Performance runs at half resolution with fewer taps ({perf.Slices}x{perf.Steps}) than Quality ({quality.Slices}x{quality.Steps})");

        var off = Ao(DepthLightingSettings.Default with { Enabled = true, AoEnabled = false });
        var offDebug = Ao(DepthLightingSettings.Default with { Enabled = true, AoEnabled = false, DebugView = DepthLightDebugView.AOOnly });
        Assertions.Check(off.Strength == 0f && offDebug.Strength > 0f,
            "AO off sends no strength, unless an AO debug view is picked");
        Assertions.Check(MathF.Abs(perf.ProjM22 - proj.M22) < 1e-5f && MathF.Abs(perf.InvProjY - 1f / proj.M22) < 1e-5f,
            "AO constants carry the projection's vertical scale");
        Assertions.Check(DepthLightingSettings.IsAoView(DepthLightDebugView.AoMasks) && !DepthLightingSettings.IsAoView(DepthLightDebugView.NormalsOnly) &&
            DepthLightingSettings.IsRimView(DepthLightDebugView.NormalsOnly) && !DepthLightingSettings.IsRimView(DepthLightDebugView.AOOnly),
            "Each debug view belongs to one pass");
    }

    static void PostFxRecordRoundtripsDepthLighting()
    {
        var rec = new PostFxRecord(DepthLighting: new DepthLightingSettings
        {
            Enabled = true,
            AoStrength = 0.9f,
            AoRadiusMeters = 0.75f,
            AoThicknessMeters = 0.12f,
            AoQuality = AoQuality.Quality,
            AoFadeStartMeters = 12f,
            AoFadeEndMeters = 40f,
            AoProtectHighlights = 0.2f,
            AoColoredBounce = false,
            AoHairAmount = 0.8f,
            AoMidFrame = AoMidFrameMode.Multiply,
            RimEnabled = true,
            RimIntensity = 1.3f,
            DebugView = DepthLightDebugView.AoMasks,
        });

        var text = PostFxRecords.ToText(rec, out var err);
        Assertions.Check(err == null && text != null, "DepthLighting serializes cleanly");
        var back = PostFxRecords.FromText(text!, out var err2);
        Assertions.Check(err2 == null && back?.DepthLighting != null, "DepthLighting deserializes cleanly");
        var dl = back!.DepthLighting!;
        Assertions.Check(dl.RimEnabled && dl.DebugView == DepthLightDebugView.AoMasks && dl.AoEnabled &&
            MathF.Abs(dl.AoStrength - 0.9f) < 1e-4f && MathF.Abs(dl.AoThicknessMeters - 0.12f) < 1e-4f &&
            dl.AoQuality == AoQuality.Quality && MathF.Abs(dl.AoFadeEndMeters - 40f) < 1e-3f && !dl.AoColoredBounce &&
            MathF.Abs(dl.AoHairAmount - 0.8f) < 1e-4f && MathF.Abs(dl.AoProtectHighlights - 0.2f) < 1e-4f,
            "DepthLighting fields survive roundtrip");

        var bad = text!.Replace("\"Quality\"", "\"Ultra\"");
        Assertions.Check(PostFxRecords.FromText(bad, out var badErr) == null && badErr != null,
            "An unknown AO quality is refused");

        // The mid-frame AO mode is a debug switch: records never carry it, and one that does (this branch wrote it for a
        // while) still loads, the mode ignored.
        Assertions.Check(!text.Contains("AoMidFrame") && dl.AoMidFrame == AoMidFrameMode.Off,
            "The mid-frame AO mode isn't saved in effect records and loads Off");
        var withMid = System.Text.RegularExpressions.Regex.Replace(text, "\"AoHairAmount\"\\s*:", "\"AoMidFrame\": \"Multiply\", \"AoHairAmount\":");
        var midBack = PostFxRecords.FromText(withMid, out var midErr);
        Assertions.Check(withMid != text && midErr == null && midBack?.DepthLighting is { AoMidFrame: AoMidFrameMode.Off, AoQuality: AoQuality.Quality },
            $"A record holding a mid-frame AO mode loads with the mode ignored ({midErr})");
    }

    static void OldDepthLightingRecordsLoad()
    {
        // As the writer before the visibility-bitmask AO wrote them.
        const string old = """
            {"Version":1,"DepthLighting":{"Enabled":true,"AoStrength":0.65,"AoRadiusMeters":0.55,"AoBias":0.04,"AoPower":1.4,
            "AoThickness":0.5,"Directions":4,"Steps":5,"BilateralSharpness":18,"RimEnabled":false,"RimIntensity":0.85,
            "RimPower":3.2,"RimColor":[0.82,0.9,1],"RimAngleDegrees":315,"RimElevationDegrees":20,"RimMaxDistance":25,
            "RimLinkBrightestLight":false,"DebugView":"AOOnly"}}
            """;
        var rec = PostFxRecords.FromText(old, out var err);
        Assertions.Check(err == null && rec?.DepthLighting != null, $"An old Contact AO record loads ({err})");
        var dl = rec!.DepthLighting!;
        Assertions.Check(dl.Enabled && dl.AoEnabled && MathF.Abs(dl.AoStrength - 1f) < 1e-3f && MathF.Abs(dl.AoRadiusMeters - 0.55f) < 1e-4f,
            $"Its AO stays on, the old default strength maps to the new default (strength {dl.AoStrength}) and the radius carries over");
        Assertions.Check(dl.AoQuality == AoQuality.Quality && MathF.Abs(dl.AoThicknessMeters - DepthLightingSettings.Default.AoThicknessMeters) < 1e-4f,
            $"4 directions x 5 steps maps to Quality ({dl.AoQuality}); the old thickness factor isn't read as metres");
        Assertions.Check(dl.DebugView == DepthLightDebugView.AOOnly, "Its debug view name still parses");

        const string rimOnly = """
            {"Version":1,"DepthLighting":{"Enabled":true,"AoStrength":0,"AoRadiusMeters":0.5,"Directions":2,"Steps":3,
            "RimEnabled":true,"RimIntensity":1.5,"DebugView":"RimOnly"}}
            """;
        var rim = PostFxRecords.FromText(rimOnly, out var rimErr)?.DepthLighting;
        Assertions.Check(rimErr == null && rim is { AoEnabled: false, RimEnabled: true, AoQuality: AoQuality.Performance } &&
            MathF.Abs(rim.AoStrength - DepthLightingSettings.Default.AoStrength) < 1e-4f,
            $"An old rim-only record (AO strength 0) loads with AO off and the default strength for when it's switched on ({rimErr})");
    }
}
