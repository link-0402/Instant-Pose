using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>
/// Serialized snapshot of all native D3D11 Pre-UI post-processing effects held by the user or saved with a scene/preset.
/// <paramref name="HeightFog"/> is only read from older records: the fog is the World editor's now, saved with the environment
/// (<see cref="PostFxController.CaptureRecord"/> leaves it out, <see cref="PostFxController.ApplyRecord"/> leaves it alone).
/// Pure C#: compiled into both InstantPose and InstantPose.Tests.
/// </summary>
internal sealed record PostFxRecord(
    GodRaySettings? GodRays = null,
    DofSettings? BokehDof = null,
    BackdropSettings? Backdrop = null,
    ColorGradeSettings? ColorGrade = null,
    HeightFogSettings? HeightFog = null,
    BloomFlareSettings? BloomFlare = null,
    DepthLightingSettings? DepthLighting = null,
    ParticleSettings? Particles = null,
    EngineHooksSettings? EngineHooks = null,
    ShaderLightsSettings? ShaderLights = null,
    SsgiSettings? Ssgi = null,
    DropShadowSettings? DropShadow = null)
{
    public bool HoldsAnything =>
        GodRays is { Enabled: true } ||
        BokehDof is { Enabled: true } ||
        Backdrop is { Enabled: true } ||
        ColorGrade is { Enabled: true } ||
        HeightFog is { Enabled: true } ||
        BloomFlare is { Enabled: true } ||
        DepthLighting is { Enabled: true } ||
        Particles is { Enabled: true } ||
        EngineHooks is { AnyEnabled: true } ||
        ShaderLights is { Enabled: true } ||
        Ssgi is { Enabled: true } ||
        DropShadow is { Enabled: true };
}

internal static class PostFxRecords
{
    public const int Version = 1;

    private static readonly JsonSerializerOptions TextOptions = new() { WriteIndented = false };

    public static string? Problem(PostFxRecord record)
    {
        if (record.DepthLighting is { } dl && DepthLightingProblem(dl) is { } dlWhy)
            return $"Contact AO & Rim: {dlWhy}";
        if (record.Backdrop is { } bd && BackdropProblem(bd) is { } bdWhy)
            return $"Depth backdrop: {bdWhy}";
        if (record.HeightFog is { } fog && HeightFogProblem(fog) is { } fogWhy)
            return $"Height fog: {fogWhy}";
        if (record.Particles is { } pt && ParticleProblem(pt) is { } ptWhy)
            return $"Particles: {ptWhy}";
        if (record.GodRays is { } gr && GodRayProblem(gr) is { } why)
            return $"God rays: {why}";
        if (record.BloomFlare is { } bloom && BloomFlareProblem(bloom) is { } bloomWhy)
            return $"Bloom & flares: {bloomWhy}";
        if (record.BokehDof is { } dof && DofProblem(dof) is { } dofWhy)
            return $"Bokeh DoF: {dofWhy}";
        if (record.ColorGrade is { } cg && ColorGradeProblem(cg) is { } cgWhy)
            return $"Color grading: {cgWhy}";
        if (record.EngineHooks is { } eh && EngineHooksProblem(eh) is { } ehWhy)
            return $"Engine hooks: {ehWhy}";
        if (record.ShaderLights is { } sl && ShaderLightsProblem(sl) is { } slWhy)
            return $"Shader lights: {slWhy}";
        if (record.Ssgi is { } gi && SsgiProblem(gi) is { } giWhy)
            return $"SSGI: {giWhy}";
        if (record.DropShadow is { } ds && DropShadowProblem(ds) is { } dsWhy)
            return $"Drop shadow: {dsWhy}";
        return null;
    }

    private static string? DropShadowProblem(DropShadowSettings s)
    {
        if (!Finite(s.Color) || !Finite(s.Opacity) || !Finite(s.AngleDegrees) || !Finite(s.DistanceMeters) ||
            !Finite(s.SoftnessMeters) || !Finite(s.OutlineMeters) || !Finite(s.MarginMeters) || !Finite(s.FloorOffsetMeters))
            return "contains a non-finite number.";
        if (!Enum.IsDefined(s.DebugView))
            return $"unknown debug view '{s.DebugView}'.";
        return null;
    }

    private static string? ShaderLightsProblem(ShaderLightsSettings s)
    {
        if (!Finite(s.GlobalIntensity) || !Finite(s.ShadowStrength) || !Finite(s.ShadowDistance) ||
            !Finite(s.ShadowBias) || !Finite(s.SssWrap) || !Finite(s.RoughnessOverride))
            return "contains a non-finite number.";
        if (!Enum.IsDefined(s.DebugView))
            return $"unknown debug view '{s.DebugView}'.";
        foreach (var l in s.Lights ?? [])
        {
            if (l == null) continue;
            if (!Finite(l.Position) || !Finite(l.Direction) || !Finite(l.Color) ||
                !Finite(l.Intensity) || !Finite(l.Range) || !Finite(l.SpotInnerDeg) ||
                !Finite(l.SpotOuterDeg) || !Finite(l.SoftboxRadius) || !Finite(l.SpecularScale))
                return $"light '{l.Name}' contains a non-finite number.";
            if (!Enum.IsDefined(l.Type))
                return $"light '{l.Name}' has unknown type '{l.Type}'.";
        }
        return null;
    }

    private static string? SsgiProblem(SsgiSettings s)
    {
        if (!Finite(s.Intensity) || !Finite(s.RadiusMeters) || !Finite(s.ThicknessMeters) ||
            !Finite(s.Saturation) || !Finite(s.BilateralSharpness) || !Finite(s.MaxLuma))
            return "contains a non-finite number.";
        if (!Enum.IsDefined(s.DebugView))
            return $"unknown debug view '{s.DebugView}'.";
        return null;
    }

    private static string? EngineHooksProblem(EngineHooksSettings s)
    {
        if (!Enum.IsDefined(s.GBufferDebugView))
            return $"unknown G-Buffer debug view '{s.GBufferDebugView}'.";
        return null;
    }

    private static string? DepthLightingProblem(DepthLightingSettings s)
    {
        if (!Finite(s.AoStrength) || !Finite(s.AoRadiusMeters) || !Finite(s.AoThicknessMeters) ||
            !Finite(s.AoFadeStartMeters) || !Finite(s.AoFadeEndMeters) || !Finite(s.AoProtectHighlights) ||
            !Finite(s.AoHairAmount) ||
            !Finite(s.RimIntensity) || !Finite(s.RimPower) || !Finite(s.RimColor) ||
            !Finite(s.RimAngleDegrees) || !Finite(s.RimElevationDegrees) || !Finite(s.RimMaxDistance))
            return "contains a non-finite number.";
        if (!Enum.IsDefined(s.AoQuality))
            return $"unknown AO quality '{s.AoQuality}'.";
        if (!Enum.IsDefined(s.DebugView))
            return $"unknown debug view '{s.DebugView}'.";
        return null;
    }

    private static string? ParticleProblem(ParticleSettings s)
    {
        if (!Finite(s.Size) || !Finite(s.Opacity) || !Finite(s.Speed) || !Finite(s.Swirl) ||
            !Finite(s.VolumeRadius) || !Finite(s.VolumeHeight) || !Finite(s.DepthSoftness) ||
            !Finite(s.Color) || !Finite(s.SecondaryColor) || !Finite(s.Brightness) || !Finite(s.TimePhase))
            return "contains a non-finite number.";
        if (!Enum.IsDefined(s.Style) || !Enum.IsDefined(s.Anchor) || !Enum.IsDefined(s.DebugView))
            return "contains an unknown enum value.";
        return null;
    }

    /// <summary>Why the fog can't be written or read: a number that isn't finite or an unknown debug view; null when it can.</summary>
    public static string? HeightFogProblem(HeightFogSettings s)
    {
        if (!Finite(s.Density) || !Finite(s.HeightDensity) || !Finite(s.MaxOpacity) ||
            !Finite(s.FloorY) || !Finite(s.HeightFalloff) || !Finite(s.StartDistance) ||
            !Finite(s.FarFogCap) || !Finite(s.FogColor) || !Finite(s.ScatterColor) ||
            !Finite(s.LightScatterStrength) || !Finite(s.Anisotropy) || !Finite(s.NoiseAmount) ||
            !Finite(s.NoiseScale) || !Finite(s.NoiseSpeed) || !Finite(s.NoisePhase))
            return "contains a non-finite number.";
        if (!Enum.IsDefined(s.DebugView))
            return $"unknown debug view '{s.DebugView}'.";
        return null;
    }

    private static string? BloomFlareProblem(BloomFlareSettings s)
    {
        if (!Finite(s.Intensity) || !Finite(s.Threshold) || !Finite(s.SoftKnee) ||
            !Finite(s.Radius) || !Finite(s.Halation) || !Finite(s.ProMist) ||
            !Finite(s.FlareIntensity) || !Finite(s.FlareLength) || !Finite(s.FlareThickness) ||
            !Finite(s.FlareAngleDegrees) || !Finite(s.FlareGhosts) || !Finite(s.FlareTint) ||
            !Finite(s.FlareOcclusionTolerance))
            return "contains a non-finite number.";
        if (!Enum.IsDefined(s.DebugView))
            return $"unknown debug view '{s.DebugView}'.";
        return null;
    }

    private static string? SafeFileName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        var name = Path.GetFileName(path.Trim());
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    private static string? BackdropProblem(BackdropSettings s)
    {
        if (!Finite(s.CutoffMeters) || !Finite(s.FeatherMeters) || !Finite(s.Opacity) ||
            !Finite(s.TopColor) || !Finite(s.BottomColor) || !Finite(s.Horizon) ||
            !Finite(s.RadialAmount) || !Finite(s.SpillSuppression) || !Finite(s.ImageScale) ||
            !Finite(s.ImagePan) || !Finite(s.ImageExposure) || !Finite(s.BgExposure) ||
            !Finite(s.BgSaturation) || !Finite(s.BgTemperature) || !Finite(s.BgTint))
            return "contains a non-finite number.";
        if (!Enum.IsDefined(s.Mode))
            return $"unknown backdrop mode '{s.Mode}'.";
        if (!Enum.IsDefined(s.FitMode))
            return $"unknown backdrop fit mode '{s.FitMode}'.";
        if (!Enum.IsDefined(s.DebugView))
            return $"unknown debug view '{s.DebugView}'.";
        return null;
    }

    private static string? ColorGradeProblem(ColorGradeSettings s)
    {
        if (!Finite(s.ExposureEv) || !Finite(s.Temperature) || !Finite(s.Tint) ||
            !Finite(s.Contrast) || !Finite(s.ContrastPivot) || !Finite(s.Shadows) ||
            !Finite(s.Midtones) || !Finite(s.Highlights) || !Finite(s.Lift) ||
            !Finite(s.Gamma) || !Finite(s.Gain) || !Finite(s.ShadowTint) ||
            !Finite(s.HighlightTint) || !Finite(s.SplitStrength) || !Finite(s.SplitBalance) ||
            !Finite(s.Vibrance) || !Finite(s.Saturation) || !Finite(s.TonemapStrength) ||
            !Finite(s.LutStrength) || !Finite(s.ChromaticAberration) || !Finite(s.GrainAmount) ||
            !Finite(s.GrainSize) || !Finite(s.GrainSeed) || !Finite(s.VignetteAmount) ||
            !Finite(s.VignetteRoundness) || !Finite(s.VignetteFeather))
            return "contains a non-finite number.";
        if (!Enum.IsDefined(s.Tonemap))
            return $"unknown tonemap mode '{s.Tonemap}'.";
        if (!Enum.IsDefined(s.DebugView))
            return $"unknown debug view '{s.DebugView}'.";
        return null;
    }

    private static string? DofProblem(DofSettings s)
    {
        if (!Finite(s.WorldPos) || !Finite(s.ScreenPos) || !Finite(s.ManualDistance) ||
            !Finite(s.FocusOffset) || !Finite(s.FocusSmoothing) || !Finite(s.Aperture) ||
            !Finite(s.MaxBlurRadius) || !Finite(s.BladeCurvature) || !Finite(s.AnamorphicRatio) ||
            !Finite(s.HighlightBoost) || !Finite(s.HighlightThreshold) || !Finite(s.NearScale) ||
            !Finite(s.FarScale) || !Finite(s.FocusDeadZone))
            return "contains a non-finite number.";
        if (!Enum.IsDefined(s.FocusMode))
            return $"unknown focus mode '{s.FocusMode}'.";
        if (!Enum.IsDefined(s.Sensor))
            return $"unknown sensor preset '{s.Sensor}'.";
        if (!Enum.IsDefined(s.DebugView))
            return $"unknown debug view '{s.DebugView}'.";
        return null;
    }

    private static string? GodRayProblem(GodRaySettings s)
    {
        if (!Finite(s.AngleDegrees) || !Finite(s.ScreenPos) || !Finite(s.WorldPos) ||
            !Finite(s.SourceRadius) || !Finite(s.Falloff) || !Finite(s.Density) ||
            !Finite(s.Decay) || !Finite(s.Weight) || !Finite(s.Intensity) || !Finite(s.Tint) ||
            !Finite(s.CoreGradient) || !Finite(s.Threshold) || !Finite(s.Softness) ||
            !Finite(s.SkyDepth) || !Finite(s.DepthSoftness) || !Finite(s.ForegroundOcclusion) ||
            !Finite(s.OcclusionRange) || !Finite(s.BilateralSharpness))
            return "contains a non-finite number.";
        if (!Enum.IsDefined(s.SourceMode))
            return $"unknown source mode '{s.SourceMode}'.";
        if (!Enum.IsDefined(s.DebugView))
            return $"unknown debug view '{s.DebugView}'.";
        return null;
    }

    public static JsonObject Write(PostFxRecord record)
    {
        var root = new JsonObject { ["Version"] = Version };
        if (record.DepthLighting is { Enabled: true } dl)
        {
            var clean = dl.Sanitize();
            root["DepthLighting"] = new JsonObject
            {
                ["Enabled"] = clean.Enabled,
                ["AoEnabled"] = clean.AoEnabled,
                ["AoStrength"] = clean.AoStrength,
                ["AoRadiusMeters"] = clean.AoRadiusMeters,
                ["AoThicknessMeters"] = clean.AoThicknessMeters,
                ["AoQuality"] = clean.AoQuality.ToString(),
                ["AoFadeStartMeters"] = clean.AoFadeStartMeters,
                ["AoFadeEndMeters"] = clean.AoFadeEndMeters,
                ["AoProtectHighlights"] = clean.AoProtectHighlights,
                ["AoColoredBounce"] = clean.AoColoredBounce,
                ["AoHairAmount"] = clean.AoHairAmount,
                ["RimEnabled"] = clean.RimEnabled,
                ["RimIntensity"] = clean.RimIntensity,
                ["RimPower"] = clean.RimPower,
                ["RimColor"] = new JsonArray(clean.RimColor.X, clean.RimColor.Y, clean.RimColor.Z),
                ["RimAngleDegrees"] = clean.RimAngleDegrees,
                ["RimElevationDegrees"] = clean.RimElevationDegrees,
                ["RimMaxDistance"] = clean.RimMaxDistance,
                ["RimLinkBrightestLight"] = clean.RimLinkBrightestLight,
                ["DebugView"] = clean.DebugView.ToString(),
            };
        }
        if (record.Particles is { Enabled: true } pt)
        {
            var clean = pt.Sanitize();
            root["Particles"] = new JsonObject
            {
                ["Enabled"] = clean.Enabled,
                ["Style"] = clean.Style.ToString(),
                ["Anchor"] = clean.Anchor.ToString(),
                ["Count"] = clean.Count,
                ["Size"] = clean.Size,
                ["Opacity"] = clean.Opacity,
                ["Speed"] = clean.Speed,
                ["Swirl"] = clean.Swirl,
                ["VolumeRadius"] = clean.VolumeRadius,
                ["VolumeHeight"] = clean.VolumeHeight,
                ["DepthSoftness"] = clean.DepthSoftness,
                ["Color"] = new JsonArray(clean.Color.X, clean.Color.Y, clean.Color.Z),
                ["SecondaryColor"] = new JsonArray(clean.SecondaryColor.X, clean.SecondaryColor.Y, clean.SecondaryColor.Z),
                ["Brightness"] = clean.Brightness,
                ["Additive"] = clean.Additive,
                ["FreezeTime"] = clean.FreezeTime,
                ["TimePhase"] = clean.TimePhase,
                ["SpriteFile"] = SafeFileName(clean.SpriteFile),
                ["DebugView"] = clean.DebugView.ToString(),
            };
        }
        if (record.Backdrop is { Enabled: true } bd)
        {
            var clean = bd.Sanitize();
            root["Backdrop"] = new JsonObject
            {
                ["Enabled"] = clean.Enabled,
                ["Mode"] = clean.Mode.ToString(),
                ["CutoffMeters"] = clean.CutoffMeters,
                ["FeatherMeters"] = clean.FeatherMeters,
                ["Opacity"] = clean.Opacity,
                ["InvertMask"] = clean.InvertMask,
                ["TopColor"] = new JsonArray(clean.TopColor.X, clean.TopColor.Y, clean.TopColor.Z),
                ["BottomColor"] = new JsonArray(clean.BottomColor.X, clean.BottomColor.Y, clean.BottomColor.Z),
                ["Horizon"] = clean.Horizon,
                ["RadialAmount"] = clean.RadialAmount,
                ["SpillSuppression"] = clean.SpillSuppression,
                ["ImageFile"] = SafeFileName(clean.ImageFile),
                ["FitMode"] = clean.FitMode.ToString(),
                ["ImageScale"] = clean.ImageScale,
                ["ImagePan"] = new JsonArray(clean.ImagePan.X, clean.ImagePan.Y),
                ["FollowCameraRoll"] = clean.FollowCameraRoll,
                ["ImageExposure"] = clean.ImageExposure,
                ["BgExposure"] = clean.BgExposure,
                ["BgSaturation"] = clean.BgSaturation,
                ["BgTemperature"] = clean.BgTemperature,
                ["BgTint"] = clean.BgTint,
                ["DebugView"] = clean.DebugView.ToString(),
            };
        }
        if (record.HeightFog is { Enabled: true } fog)
            root["HeightFog"] = WriteHeightFog(fog);
        if (record.BloomFlare is { Enabled: true } bf)
        {
            var clean = bf.Sanitize();
            root["BloomFlare"] = new JsonObject
            {
                ["Enabled"] = clean.Enabled,
                ["Intensity"] = clean.Intensity,
                ["Threshold"] = clean.Threshold,
                ["SoftKnee"] = clean.SoftKnee,
                ["Radius"] = clean.Radius,
                ["Halation"] = clean.Halation,
                ["ProMist"] = clean.ProMist,
                ["EnableFlares"] = clean.EnableFlares,
                ["FlareIntensity"] = clean.FlareIntensity,
                ["FlareLength"] = clean.FlareLength,
                ["FlareThickness"] = clean.FlareThickness,
                ["FlareAngleDegrees"] = clean.FlareAngleDegrees,
                ["FlareGhosts"] = clean.FlareGhosts,
                ["FlareTint"] = new JsonArray(clean.FlareTint.X, clean.FlareTint.Y, clean.FlareTint.Z),
                ["FlareUseLightColor"] = clean.FlareUseLightColor,
                ["FlareOcclusionTolerance"] = clean.FlareOcclusionTolerance,
                ["DebugView"] = clean.DebugView.ToString(),
            };
        }
        if (record.GodRays is { Enabled: true } g)
        {
            var clean = g.Sanitize();
            root["GodRays"] = new JsonObject
            {
                ["Enabled"] = clean.Enabled,
                ["SourceMode"] = clean.SourceMode.ToString(),
                ["AngleDegrees"] = clean.AngleDegrees,
                ["ScreenPos"] = new JsonArray(clean.ScreenPos.X, clean.ScreenPos.Y),
                ["WorldPos"] = clean.HasWorldPos ? new JsonArray(clean.WorldPos.X, clean.WorldPos.Y, clean.WorldPos.Z) : null,
                ["HasWorldPos"] = clean.HasWorldPos,
                ["LinkedLightId"] = clean.LinkedLightId,
                ["AutoFadeOffScreen"] = clean.AutoFadeOffScreen,
                ["SourceRadius"] = clean.SourceRadius,
                ["Falloff"] = clean.Falloff,
                ["Samples"] = clean.Samples,
                ["UseJitter"] = clean.UseJitter,
                ["Density"] = clean.Density,
                ["Decay"] = clean.Decay,
                ["Weight"] = clean.Weight,
                ["Intensity"] = clean.Intensity,
                ["Tint"] = new JsonArray(clean.Tint.X, clean.Tint.Y, clean.Tint.Z),
                ["CoreGradient"] = clean.CoreGradient,
                ["Threshold"] = clean.Threshold,
                ["Softness"] = clean.Softness,
                ["ScreenBlend"] = clean.ScreenBlend,
                ["UseDepth"] = clean.UseDepth,
                ["SkyDepth"] = clean.SkyDepth,
                ["DepthSoftness"] = clean.DepthSoftness,
                ["ForegroundOcclusion"] = clean.ForegroundOcclusion,
                ["OcclusionRange"] = clean.OcclusionRange,
                ["BilateralSharpness"] = clean.BilateralSharpness,
                ["DebugView"] = clean.DebugView.ToString(),
            };
        }
        if (record.BokehDof is { Enabled: true } dof)
        {
            var clean = dof.Sanitize();
            root["BokehDof"] = new JsonObject
            {
                ["Enabled"] = clean.Enabled,
                ["FocusMode"] = clean.FocusMode.ToString(),
                ["TargetActorIndex"] = clean.TargetActorIndex,
                ["WorldPos"] = clean.HasWorldPos ? new JsonArray(clean.WorldPos.X, clean.WorldPos.Y, clean.WorldPos.Z) : null,
                ["HasWorldPos"] = clean.HasWorldPos,
                ["ScreenPos"] = new JsonArray(clean.ScreenPos.X, clean.ScreenPos.Y),
                ["ManualDistance"] = clean.ManualDistance,
                ["FocusOffset"] = clean.FocusOffset,
                ["FocusSmoothing"] = clean.FocusSmoothing,
                ["Sensor"] = clean.Sensor.ToString(),
                ["Aperture"] = clean.Aperture,
                ["MaxBlurRadius"] = clean.MaxBlurRadius,
                ["ApertureBlades"] = clean.ApertureBlades,
                ["BladeCurvature"] = clean.BladeCurvature,
                ["AnamorphicRatio"] = clean.AnamorphicRatio,
                ["HighlightBoost"] = clean.HighlightBoost,
                ["HighlightThreshold"] = clean.HighlightThreshold,
                ["NearScale"] = clean.NearScale,
                ["FarScale"] = clean.FarScale,
                ["FocusDeadZone"] = clean.FocusDeadZone,
                ["DebugView"] = clean.DebugView.ToString(),
            };
        }
        if (record.ColorGrade is { Enabled: true } cg)
        {
            var clean = cg.Sanitize();
            root["ColorGrade"] = new JsonObject
            {
                ["Enabled"] = clean.Enabled,
                ["ExposureEv"] = clean.ExposureEv,
                ["Temperature"] = clean.Temperature,
                ["Tint"] = clean.Tint,
                ["Contrast"] = clean.Contrast,
                ["ContrastPivot"] = clean.ContrastPivot,
                ["Shadows"] = clean.Shadows,
                ["Midtones"] = clean.Midtones,
                ["Highlights"] = clean.Highlights,
                ["Lift"] = new JsonArray(clean.Lift.X, clean.Lift.Y, clean.Lift.Z),
                ["Gamma"] = new JsonArray(clean.Gamma.X, clean.Gamma.Y, clean.Gamma.Z),
                ["Gain"] = new JsonArray(clean.Gain.X, clean.Gain.Y, clean.Gain.Z),
                ["ShadowTint"] = new JsonArray(clean.ShadowTint.X, clean.ShadowTint.Y, clean.ShadowTint.Z),
                ["HighlightTint"] = new JsonArray(clean.HighlightTint.X, clean.HighlightTint.Y, clean.HighlightTint.Z),
                ["SplitStrength"] = clean.SplitStrength,
                ["SplitBalance"] = clean.SplitBalance,
                ["Vibrance"] = clean.Vibrance,
                ["Saturation"] = clean.Saturation,
                ["Tonemap"] = clean.Tonemap.ToString(),
                ["TonemapStrength"] = clean.TonemapStrength,
                ["LutFile"] = SafeFileName(clean.LutFile),
                ["LutStrength"] = clean.LutStrength,
                ["ChromaticAberration"] = clean.ChromaticAberration,
                ["GrainAmount"] = clean.GrainAmount,
                ["GrainSize"] = clean.GrainSize,
                ["GrainColored"] = clean.GrainColored,
                ["GrainFreeze"] = clean.GrainFreeze,
                ["GrainSeed"] = clean.GrainSeed,
                ["VignetteAmount"] = clean.VignetteAmount,
                ["VignetteRoundness"] = clean.VignetteRoundness,
                ["VignetteFeather"] = clean.VignetteFeather,
                ["DebugView"] = clean.DebugView.ToString(),
            };
        }
        if (record.EngineHooks is { AnyEnabled: true } eh)
        {
            var clean = eh.Sanitize();
            root["EngineHooks"] = new JsonObject
            {
                ["CaptureGBuffer"] = clean.CaptureGBuffer,
                ["GBufferDebugView"] = clean.GBufferDebugView.ToString(),
            };
        }
        if (record.ShaderLights is { Enabled: true } sl)
            root["ShaderLights"] = WriteShaderLights(sl);
        if (record.Ssgi is { Enabled: true } gi)
        {
            var clean = gi.Sanitize();
            root["Ssgi"] = new JsonObject
            {
                ["Enabled"] = clean.Enabled,
                ["Intensity"] = clean.Intensity,
                ["RadiusMeters"] = clean.RadiusMeters,
                ["ThicknessMeters"] = clean.ThicknessMeters,
                ["Directions"] = clean.Directions,
                ["Steps"] = clean.Steps,
                ["Saturation"] = clean.Saturation,
                ["BilateralSharpness"] = clean.BilateralSharpness,
                ["MaxLuma"] = clean.MaxLuma,
                ["DebugView"] = clean.DebugView.ToString(),
            };
        }
        if (record.DropShadow is { Enabled: true } ds)
        {
            var clean = ds.Sanitize();
            root["DropShadow"] = new JsonObject
            {
                ["Enabled"] = clean.Enabled,
                ["Color"] = new JsonArray(clean.Color.X, clean.Color.Y, clean.Color.Z),
                ["Opacity"] = clean.Opacity,
                ["AngleDegrees"] = clean.AngleDegrees,
                ["DistanceMeters"] = clean.DistanceMeters,
                ["SoftnessMeters"] = clean.SoftnessMeters,
                ["OutlineMeters"] = clean.OutlineMeters,
                ["MarginMeters"] = clean.MarginMeters,
                ["FloorOffsetMeters"] = clean.FloorOffsetMeters,
                ["BehindSubjectOnly"] = clean.BehindSubjectOnly,
                ["DebugView"] = clean.DebugView.ToString(),
            };
        }
        return root;
    }

    /// <summary>The fog's block, sanitized, as effects records wrote it and the environment presets and scene files write it now.</summary>
    public static JsonObject WriteHeightFog(HeightFogSettings fog)
    {
        var clean = fog.Sanitize();
        return new JsonObject
        {
            ["Enabled"] = clean.Enabled,
            ["Density"] = clean.Density,
            ["HeightDensity"] = clean.HeightDensity,
            ["MaxOpacity"] = clean.MaxOpacity,
            ["FloorY"] = clean.FloorY,
            ["HeightFalloff"] = clean.HeightFalloff,
            ["StartDistance"] = clean.StartDistance,
            ["FarFogCap"] = clean.FarFogCap,
            ["FogColor"] = new JsonArray(clean.FogColor.X, clean.FogColor.Y, clean.FogColor.Z),
            ["ScatterColor"] = new JsonArray(clean.ScatterColor.X, clean.ScatterColor.Y, clean.ScatterColor.Z),
            ["LightScatterStrength"] = clean.LightScatterStrength,
            ["Anisotropy"] = clean.Anisotropy,
            ["LinkLights"] = clean.LinkLights,
            ["NoiseAmount"] = clean.NoiseAmount,
            ["NoiseScale"] = clean.NoiseScale,
            ["NoiseSpeed"] = clean.NoiseSpeed,
            ["FreezeNoise"] = clean.FreezeNoise,
            ["NoisePhase"] = clean.NoisePhase,
            ["DebugView"] = clean.DebugView.ToString(),
        };
    }

    public static PostFxRecord? Read(JsonNode? node, out string? problem)
    {
        if (node is not JsonObject root)
        {
            problem = "not a JSON object";
            return null;
        }
        if (root["Version"] is not JsonValue verVal || !verVal.TryGetValue<int>(out var ver) || ver != Version)
        {
            problem = "unsupported effects version";
            return null;
        }

        BackdropSettings? backdrop = null;
        if (root["Backdrop"] is { } bdNode)
        {
            if (bdNode is not JsonObject b)
            {
                problem = "Backdrop must be an object";
                return null;
            }
            backdrop = ReadBackdrop(b, out var bdProblem);
            if (backdrop == null)
            {
                problem = $"Backdrop: {bdProblem}";
                return null;
            }
        }

        GodRaySettings? godRays = null;
        if (root["GodRays"] is { } grNode)
        {
            if (grNode is not JsonObject g)
            {
                problem = "GodRays must be an object";
                return null;
            }
            godRays = ReadGodRays(g, out var grProblem);
            if (godRays == null)
            {
                problem = $"GodRays: {grProblem}";
                return null;
            }
        }

        DofSettings? bokehDof = null;
        if (root["BokehDof"] is { } dofNode)
        {
            if (dofNode is not JsonObject d)
            {
                problem = "BokehDof must be an object";
                return null;
            }
            bokehDof = ReadDof(d, out var dofProblem);
            if (bokehDof == null)
            {
                problem = $"BokehDof: {dofProblem}";
                return null;
            }
        }

        ColorGradeSettings? colorGrade = null;
        if (root["ColorGrade"] is { } cgNode)
        {
            if (cgNode is not JsonObject c)
            {
                problem = "ColorGrade must be an object";
                return null;
            }
            colorGrade = ReadColorGrade(c, out var cgProblem);
            if (colorGrade == null)
            {
                problem = $"ColorGrade: {cgProblem}";
                return null;
            }
        }

        HeightFogSettings? heightFog = null;
        if (root["HeightFog"] is { } fogNode)
        {
            if (fogNode is not JsonObject f)
            {
                problem = "HeightFog must be an object";
                return null;
            }
            heightFog = ReadHeightFog(f, out var fogProblem);
            if (heightFog == null)
            {
                problem = $"HeightFog: {fogProblem}";
                return null;
            }
        }

        BloomFlareSettings? bloomFlare = null;
        if (root["BloomFlare"] is { } bfNode)
        {
            if (bfNode is not JsonObject bfObj)
            {
                problem = "BloomFlare must be an object";
                return null;
            }
            bloomFlare = ReadBloomFlare(bfObj, out var bfProblem);
            if (bloomFlare == null)
            {
                problem = $"BloomFlare: {bfProblem}";
                return null;
            }
        }

        DepthLightingSettings? depthLighting = null;
        if (root["DepthLighting"] is { } dlNode)
        {
            if (dlNode is not JsonObject dlObj)
            {
                problem = "DepthLighting must be an object";
                return null;
            }
            depthLighting = ReadDepthLighting(dlObj, out var dlProblem);
            if (depthLighting == null)
            {
                problem = $"DepthLighting: {dlProblem}";
                return null;
            }
        }

        ParticleSettings? particles = null;
        if (root["Particles"] is { } ptNode)
        {
            if (ptNode is not JsonObject ptObj)
            {
                problem = "Particles must be an object";
                return null;
            }
            particles = ReadParticles(ptObj, out var ptProblem);
            if (particles == null)
            {
                problem = $"Particles: {ptProblem}";
                return null;
            }
        }

        EngineHooksSettings? engineHooks = null;
        if (root["EngineHooks"] is { } ehNode)
        {
            if (ehNode is not JsonObject ehObj)
            {
                problem = "EngineHooks must be an object";
                return null;
            }
            engineHooks = ReadEngineHooks(ehObj, out var ehProblem);
            if (engineHooks == null)
            {
                problem = $"EngineHooks: {ehProblem}";
                return null;
            }
        }

        ShaderLightsSettings? shaderLights = null;
        if (root["ShaderLights"] is { } slNode)
        {
            if (slNode is not JsonObject slObj)
            {
                problem = "ShaderLights must be an object";
                return null;
            }
            shaderLights = ReadShaderLights(slObj, out var slProblem);
            if (shaderLights == null)
            {
                problem = $"ShaderLights: {slProblem}";
                return null;
            }
        }

        SsgiSettings? ssgi = null;
        if (root["Ssgi"] is { } giNode)
        {
            if (giNode is not JsonObject giObj)
            {
                problem = "Ssgi must be an object";
                return null;
            }
            ssgi = ReadSsgi(giObj, out var giProblem);
            if (ssgi == null)
            {
                problem = $"Ssgi: {giProblem}";
                return null;
            }
        }

        DropShadowSettings? dropShadow = null;
        if (root["DropShadow"] is { } dsNode)
        {
            if (dsNode is not JsonObject dsObj)
            {
                problem = "DropShadow must be an object";
                return null;
            }
            dropShadow = ReadDropShadow(dsObj, out var dsProblem);
            if (dropShadow == null)
            {
                problem = $"DropShadow: {dsProblem}";
                return null;
            }
        }

        // Records from before SSR was removed may still hold an "Ssr" block; it is ignored like any other unknown key.
        var record = new PostFxRecord(godRays, bokehDof, backdrop, colorGrade, heightFog, bloomFlare, depthLighting, particles, engineHooks, shaderLights, ssgi, dropShadow);
        if (Problem(record) is { } check)
        {
            problem = check;
            return null;
        }

        problem = null;
        return record;
    }

    public static string? ToText(PostFxRecord record, out string? problem)
    {
        if (Problem(record) is { } why)
        {
            problem = why;
            return null;
        }
        problem = null;
        return Write(record).ToJsonString(TextOptions);
    }

    public static PostFxRecord? FromText(string text, out string? problem)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            problem = "The clipboard has no effects record.";
            return null;
        }
        try
        {
            return Read(JsonNode.Parse(text), out problem);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            problem = $"Couldn't read effects from the clipboard: {e.Message}";
            return null;
        }
    }

    private static BackdropSettings? ReadBackdrop(JsonObject b, out string? problem)
    {
        var def = BackdropSettings.Default;
        bool ReadBool(string key, bool fallback) => ReadJsonBool(b, key, fallback);
        string? ReadString(string key, string? fallback) => b[key] is JsonValue v && v.TryGetValue<string>(out var sv) ? SafeFileName(sv) : fallback;
        float? ReadFloat(string key, float fallback) => ReadJsonFloat(b, key, fallback);

        var mode = def.Mode;
        if (b["Mode"] is JsonValue mv && mv.TryGetValue<string>(out var modeStr) &&
            (!Enum.TryParse(modeStr, ignoreCase: true, out mode) || !Enum.IsDefined(mode)))
        {
            problem = $"unknown mode '{modeStr}'";
            return null;
        }

        var fit = def.FitMode;
        if (b["FitMode"] is JsonValue fv && fv.TryGetValue<string>(out var fitStr) &&
            (!Enum.TryParse(fitStr, ignoreCase: true, out fit) || !Enum.IsDefined(fit)))
        {
            problem = $"unknown fit mode '{fitStr}'";
            return null;
        }

        var dbg = def.DebugView;
        if (b["DebugView"] is JsonValue dvNode && dvNode.TryGetValue<string>(out var dbgStr) &&
            (!Enum.TryParse(dbgStr, ignoreCase: true, out dbg) || !Enum.IsDefined(dbg)))
        {
            problem = $"unknown debug view '{dbgStr}'";
            return null;
        }

        var topCol = def.TopColor;
        if (b["TopColor"] is { } tcNode && !ReadVec3(tcNode, out topCol))
        {
            problem = "invalid TopColor";
            return null;
        }

        var botCol = def.BottomColor;
        if (b["BottomColor"] is { } bcNode && !ReadVec3(bcNode, out botCol))
        {
            problem = "invalid BottomColor";
            return null;
        }

        var pan = def.ImagePan;
        if (b["ImagePan"] is { } panNode && !ReadVec2(panNode, out pan))
        {
            problem = "invalid ImagePan";
            return null;
        }

        if (ReadFloat("CutoffMeters", def.CutoffMeters) is not { } cutoff ||
            ReadFloat("FeatherMeters", def.FeatherMeters) is not { } feather ||
            ReadFloat("Opacity", def.Opacity) is not { } opacity ||
            ReadFloat("Horizon", def.Horizon) is not { } horizon ||
            ReadFloat("RadialAmount", def.RadialAmount) is not { } radial ||
            ReadFloat("SpillSuppression", def.SpillSuppression) is not { } spill ||
            ReadFloat("ImageScale", def.ImageScale) is not { } imgScale ||
            ReadFloat("ImageExposure", def.ImageExposure) is not { } imgExp ||
            ReadFloat("BgExposure", def.BgExposure) is not { } bgExp ||
            ReadFloat("BgSaturation", def.BgSaturation) is not { } bgSat ||
            ReadFloat("BgTemperature", def.BgTemperature) is not { } bgTemp ||
            ReadFloat("BgTint", def.BgTint) is not { } bgTint)
        {
            problem = "invalid float value";
            return null;
        }

        problem = null;
        return new BackdropSettings
        {
            Enabled = ReadBool("Enabled", false),
            Mode = mode,
            CutoffMeters = cutoff,
            FeatherMeters = feather,
            Opacity = opacity,
            InvertMask = ReadBool("InvertMask", def.InvertMask),
            TopColor = topCol,
            BottomColor = botCol,
            Horizon = horizon,
            RadialAmount = radial,
            SpillSuppression = spill,
            ImageFile = ReadString("ImageFile", null),
            FitMode = fit,
            ImageScale = imgScale,
            ImagePan = pan,
            FollowCameraRoll = ReadBool("FollowCameraRoll", def.FollowCameraRoll),
            ImageExposure = imgExp,
            BgExposure = bgExp,
            BgSaturation = bgSat,
            BgTemperature = bgTemp,
            BgTint = bgTint,
            DebugView = dbg,
        }.Sanitize();
    }

    private static ColorGradeSettings? ReadColorGrade(JsonObject c, out string? problem)
    {
        var def = ColorGradeSettings.Default;
        bool ReadBool(string key, bool fallback) => ReadJsonBool(c, key, fallback);
        string? ReadString(string key, string? fallback) => c[key] is JsonValue v && v.TryGetValue<string>(out var sv) ? SafeFileName(sv) : fallback;
        float? ReadFloat(string key, float fallback) => ReadJsonFloat(c, key, fallback);

        var tm = def.Tonemap;
        if (c["Tonemap"] is JsonValue tv && tv.TryGetValue<string>(out var tmStr) &&
            (!Enum.TryParse(tmStr, ignoreCase: true, out tm) || !Enum.IsDefined(tm)))
        {
            problem = $"unknown tonemap '{tmStr}'";
            return null;
        }

        var dbg = def.DebugView;
        if (c["DebugView"] is JsonValue dvNode && dvNode.TryGetValue<string>(out var dbgStr) &&
            (!Enum.TryParse(dbgStr, ignoreCase: true, out dbg) || !Enum.IsDefined(dbg)))
        {
            problem = $"unknown debug view '{dbgStr}'";
            return null;
        }

        var lift = def.Lift;
        if (c["Lift"] is { } lNode && !ReadVec3(lNode, out lift)) { problem = "invalid Lift"; return null; }
        var gamma = def.Gamma;
        if (c["Gamma"] is { } gNode && !ReadVec3(gNode, out gamma)) { problem = "invalid Gamma"; return null; }
        var gain = def.Gain;
        if (c["Gain"] is { } gnNode && !ReadVec3(gnNode, out gain)) { problem = "invalid Gain"; return null; }
        var shTint = def.ShadowTint;
        if (c["ShadowTint"] is { } stNode && !ReadVec3(stNode, out shTint)) { problem = "invalid ShadowTint"; return null; }
        var hiTint = def.HighlightTint;
        if (c["HighlightTint"] is { } htNode && !ReadVec3(htNode, out hiTint)) { problem = "invalid HighlightTint"; return null; }

        if (ReadFloat("ExposureEv", def.ExposureEv) is not { } exp ||
            ReadFloat("Temperature", def.Temperature) is not { } temp ||
            ReadFloat("Tint", def.Tint) is not { } tint ||
            ReadFloat("Contrast", def.Contrast) is not { } contrast ||
            ReadFloat("ContrastPivot", def.ContrastPivot) is not { } pivot ||
            ReadFloat("Shadows", def.Shadows) is not { } shadows ||
            ReadFloat("Midtones", def.Midtones) is not { } mids ||
            ReadFloat("Highlights", def.Highlights) is not { } highs ||
            ReadFloat("SplitStrength", def.SplitStrength) is not { } splitStr ||
            ReadFloat("SplitBalance", def.SplitBalance) is not { } splitBal ||
            ReadFloat("Vibrance", def.Vibrance) is not { } vib ||
            ReadFloat("Saturation", def.Saturation) is not { } sat ||
            ReadFloat("TonemapStrength", def.TonemapStrength) is not { } tmStrVal ||
            ReadFloat("LutStrength", def.LutStrength) is not { } lutStr ||
            ReadFloat("ChromaticAberration", def.ChromaticAberration) is not { } ca ||
            ReadFloat("GrainAmount", def.GrainAmount) is not { } grainAmt ||
            ReadFloat("GrainSize", def.GrainSize) is not { } grainSize ||
            ReadFloat("GrainSeed", def.GrainSeed) is not { } grainSeed ||
            ReadFloat("VignetteAmount", def.VignetteAmount) is not { } vigAmt ||
            ReadFloat("VignetteRoundness", def.VignetteRoundness) is not { } vigRound ||
            ReadFloat("VignetteFeather", def.VignetteFeather) is not { } vigFeather)
        {
            problem = "invalid float value";
            return null;
        }

        problem = null;
        return new ColorGradeSettings
        {
            Enabled = ReadBool("Enabled", false),
            ExposureEv = exp,
            Temperature = temp,
            Tint = tint,
            Contrast = contrast,
            ContrastPivot = pivot,
            Shadows = shadows,
            Midtones = mids,
            Highlights = highs,
            Lift = lift,
            Gamma = gamma,
            Gain = gain,
            ShadowTint = shTint,
            HighlightTint = hiTint,
            SplitStrength = splitStr,
            SplitBalance = splitBal,
            Vibrance = vib,
            Saturation = sat,
            Tonemap = tm,
            TonemapStrength = tmStrVal,
            LutFile = ReadString("LutFile", null),
            LutStrength = lutStr,
            ChromaticAberration = ca,
            GrainAmount = grainAmt,
            GrainSize = grainSize,
            GrainColored = ReadBool("GrainColored", def.GrainColored),
            GrainFreeze = ReadBool("GrainFreeze", def.GrainFreeze),
            GrainSeed = grainSeed,
            VignetteAmount = vigAmt,
            VignetteRoundness = vigRound,
            VignetteFeather = vigFeather,
            DebugView = dbg,
        }.Sanitize();
    }

    /// <summary>A fog block (<see cref="WriteHeightFog"/>'s), a key left out taking its default, sanitized; or null with why it can't be read.</summary>
    public static HeightFogSettings? ReadHeightFog(JsonObject f, out string? problem)
    {
        var def = HeightFogSettings.Default;
        var dbg = def.DebugView;
        if (f["DebugView"] is JsonValue dvNode && dvNode.TryGetValue<string>(out var dbgStr) &&
            (!Enum.TryParse(dbgStr, ignoreCase: true, out dbg) || !Enum.IsDefined(dbg)))
        {
            problem = $"unknown debug view '{dbgStr}'";
            return null;
        }

        var fogCol = def.FogColor;
        if (f["FogColor"] is { } fcNode && !ReadVec3(fcNode, out fogCol)) { problem = "invalid FogColor"; return null; }
        var scCol = def.ScatterColor;
        if (f["ScatterColor"] is { } scNode && !ReadVec3(scNode, out scCol)) { problem = "invalid ScatterColor"; return null; }

        if (ReadJsonFloat(f, "Density", def.Density) is not { } density ||
            ReadJsonFloat(f, "HeightDensity", def.HeightDensity) is not { } hDensity ||
            ReadJsonFloat(f, "MaxOpacity", def.MaxOpacity) is not { } maxOp ||
            ReadJsonFloat(f, "FloorY", def.FloorY) is not { } floorY ||
            ReadJsonFloat(f, "HeightFalloff", def.HeightFalloff) is not { } falloff ||
            ReadJsonFloat(f, "StartDistance", def.StartDistance) is not { } startDist ||
            ReadJsonFloat(f, "FarFogCap", def.FarFogCap) is not { } farCap ||
            ReadJsonFloat(f, "LightScatterStrength", def.LightScatterStrength) is not { } scatter ||
            ReadJsonFloat(f, "Anisotropy", def.Anisotropy) is not { } g ||
            ReadJsonFloat(f, "NoiseAmount", def.NoiseAmount) is not { } nAmt ||
            ReadJsonFloat(f, "NoiseScale", def.NoiseScale) is not { } nScale ||
            ReadJsonFloat(f, "NoiseSpeed", def.NoiseSpeed) is not { } nSpeed ||
            ReadJsonFloat(f, "NoisePhase", def.NoisePhase) is not { } nPhase)
        {
            problem = "invalid float value";
            return null;
        }

        problem = null;
        return new HeightFogSettings
        {
            Enabled = ReadJsonBool(f, "Enabled", false),
            Density = density,
            HeightDensity = hDensity,
            MaxOpacity = maxOp,
            FloorY = floorY,
            HeightFalloff = falloff,
            StartDistance = startDist,
            FarFogCap = farCap,
            FogColor = fogCol,
            ScatterColor = scCol,
            LightScatterStrength = scatter,
            Anisotropy = g,
            LinkLights = ReadJsonBool(f, "LinkLights", def.LinkLights),
            NoiseAmount = nAmt,
            NoiseScale = nScale,
            NoiseSpeed = nSpeed,
            FreezeNoise = ReadJsonBool(f, "FreezeNoise", def.FreezeNoise),
            NoisePhase = nPhase,
            DebugView = dbg,
        }.Sanitize();
    }

    private static BloomFlareSettings? ReadBloomFlare(JsonObject bf, out string? problem)
    {
        var def = BloomFlareSettings.Default;
        var dbg = def.DebugView;
        if (bf["DebugView"] is JsonValue dvNode && dvNode.TryGetValue<string>(out var dbgStr) &&
            (!Enum.TryParse(dbgStr, ignoreCase: true, out dbg) || !Enum.IsDefined(dbg)))
        {
            problem = $"unknown debug view '{dbgStr}'";
            return null;
        }

        var tint = def.FlareTint;
        if (bf["FlareTint"] is { } ftNode && !ReadVec3(ftNode, out tint)) { problem = "invalid FlareTint"; return null; }

        if (ReadJsonFloat(bf, "Intensity", def.Intensity) is not { } intensity ||
            ReadJsonFloat(bf, "Threshold", def.Threshold) is not { } threshold ||
            ReadJsonFloat(bf, "SoftKnee", def.SoftKnee) is not { } knee ||
            ReadJsonFloat(bf, "Radius", def.Radius) is not { } radius ||
            ReadJsonFloat(bf, "Halation", def.Halation) is not { } hal ||
            ReadJsonFloat(bf, "ProMist", def.ProMist) is not { } proMist ||
            ReadJsonFloat(bf, "FlareIntensity", def.FlareIntensity) is not { } fInt ||
            ReadJsonFloat(bf, "FlareLength", def.FlareLength) is not { } fLen ||
            ReadJsonFloat(bf, "FlareThickness", def.FlareThickness) is not { } fThick ||
            ReadJsonFloat(bf, "FlareAngleDegrees", def.FlareAngleDegrees) is not { } fAng ||
            ReadJsonFloat(bf, "FlareGhosts", def.FlareGhosts) is not { } fGhosts ||
            ReadJsonFloat(bf, "FlareOcclusionTolerance", def.FlareOcclusionTolerance) is not { } fTol)
        {
            problem = "invalid float value";
            return null;
        }

        problem = null;
        return new BloomFlareSettings
        {
            Enabled = ReadJsonBool(bf, "Enabled", false),
            Intensity = intensity,
            Threshold = threshold,
            SoftKnee = knee,
            Radius = radius,
            Halation = hal,
            ProMist = proMist,
            EnableFlares = ReadJsonBool(bf, "EnableFlares", def.EnableFlares),
            FlareIntensity = fInt,
            FlareLength = fLen,
            FlareThickness = fThick,
            FlareAngleDegrees = fAng,
            FlareGhosts = fGhosts,
            FlareTint = tint,
            FlareUseLightColor = ReadJsonBool(bf, "FlareUseLightColor", def.FlareUseLightColor),
            FlareOcclusionTolerance = fTol,
            DebugView = dbg,
        }.Sanitize();
    }

    private static DepthLightingSettings? ReadDepthLighting(JsonObject dl, out string? problem)
    {
        var def = DepthLightingSettings.Default;
        var dbg = def.DebugView;
        if (dl["DebugView"] is JsonValue dvNode && dvNode.TryGetValue<string>(out var dbgStr) &&
            (!Enum.TryParse(dbgStr, ignoreCase: true, out dbg) || !Enum.IsDefined(dbg)))
        {
            problem = $"unknown debug view '{dbgStr}'";
            return null;
        }

        var rimCol = def.RimColor;
        if (dl["RimColor"] is { } rcNode && !ReadVec3(rcNode, out rimCol)) { problem = "invalid RimColor"; return null; }

        // Records from before the visibility-bitmask AO have no AoQuality. Their AO was on wherever it had a strength, their
        // strength scaled a different curve (0.65 was the default look, as 1.0 is now), their Directions x Steps sets the
        // quality, and their AoThickness was a range factor rather than metres, so it isn't carried over.
        var aoQuality = def.AoQuality;
        var oldAo = dl["AoQuality"] is null;
        if (!oldAo && (dl["AoQuality"] is not JsonValue qNode || !qNode.TryGetValue<string>(out var qStr) ||
            !Enum.TryParse(qStr, ignoreCase: true, out aoQuality) || !Enum.IsDefined(aoQuality)))
        {
            problem = "unknown AO quality";
            return null;
        }

        if (ReadJsonFloat(dl, "AoStrength", oldAo ? 0.65f : def.AoStrength) is not { } aoStr ||
            ReadJsonFloat(dl, "AoRadiusMeters", def.AoRadiusMeters) is not { } aoRad ||
            ReadJsonFloat(dl, "AoThicknessMeters", def.AoThicknessMeters) is not { } aoThick ||
            ReadJsonFloat(dl, "AoFadeStartMeters", def.AoFadeStartMeters) is not { } aoFadeStart ||
            ReadJsonFloat(dl, "AoFadeEndMeters", def.AoFadeEndMeters) is not { } aoFadeEnd ||
            ReadJsonFloat(dl, "AoProtectHighlights", def.AoProtectHighlights) is not { } aoProtect ||
            ReadJsonFloat(dl, "AoHairAmount", def.AoHairAmount) is not { } aoHair ||
            ReadJsonFloat(dl, "RimIntensity", def.RimIntensity) is not { } rInt ||
            ReadJsonFloat(dl, "RimPower", def.RimPower) is not { } rPow ||
            ReadJsonFloat(dl, "RimAngleDegrees", def.RimAngleDegrees) is not { } rAng ||
            ReadJsonFloat(dl, "RimElevationDegrees", def.RimElevationDegrees) is not { } rEl ||
            ReadJsonFloat(dl, "RimMaxDistance", def.RimMaxDistance) is not { } rMax)
        {
            problem = "invalid float value";
            return null;
        }

        int ReadInt(string key, int fallback) => dl[key] is JsonValue v && v.TryGetValue<int>(out var iv) ? iv : fallback;

        var aoEnabled = ReadJsonBool(dl, "AoEnabled", def.AoEnabled);
        if (oldAo)
        {
            aoEnabled = aoStr > 0f;
            // A rim-only record (strength 0) gets the default, so switching AO on later shows something.
            aoStr = aoEnabled ? aoStr / 0.65f : def.AoStrength;
            var taps = ReadInt("Directions", 3) * ReadInt("Steps", 4);
            aoQuality = taps <= 8 ? AoQuality.Performance : taps >= 20 ? AoQuality.Quality : AoQuality.Balanced;
        }

        problem = null;
        return new DepthLightingSettings
        {
            Enabled = ReadJsonBool(dl, "Enabled", false),
            AoEnabled = aoEnabled,
            AoStrength = aoStr,
            AoRadiusMeters = aoRad,
            AoThicknessMeters = aoThick,
            AoQuality = aoQuality,
            AoFadeStartMeters = aoFadeStart,
            AoFadeEndMeters = aoFadeEnd,
            AoProtectHighlights = aoProtect,
            AoColoredBounce = ReadJsonBool(dl, "AoColoredBounce", def.AoColoredBounce),
            AoHairAmount = aoHair,
            RimEnabled = ReadJsonBool(dl, "RimEnabled", def.RimEnabled),
            RimIntensity = rInt,
            RimPower = rPow,
            RimColor = rimCol,
            RimAngleDegrees = rAng,
            RimElevationDegrees = rEl,
            RimMaxDistance = rMax,
            RimLinkBrightestLight = ReadJsonBool(dl, "RimLinkBrightestLight", def.RimLinkBrightestLight),
            DebugView = dbg,
        }.Sanitize();
    }

    private static ParticleSettings? ReadParticles(JsonObject pt, out string? problem)
    {
        var def = ParticleSettings.Default;
        var style = def.Style;
        if (pt["Style"] is JsonValue sv && sv.TryGetValue<string>(out var stStr) &&
            (!Enum.TryParse(stStr, ignoreCase: true, out style) || !Enum.IsDefined(style)))
        {
            problem = $"unknown style '{stStr}'";
            return null;
        }

        var anchor = def.Anchor;
        if (pt["Anchor"] is JsonValue av && av.TryGetValue<string>(out var ancStr) &&
            (!Enum.TryParse(ancStr, ignoreCase: true, out anchor) || !Enum.IsDefined(anchor)))
        {
            problem = $"unknown anchor '{ancStr}'";
            return null;
        }

        var dbg = def.DebugView;
        if (pt["DebugView"] is JsonValue dvNode && dvNode.TryGetValue<string>(out var dbgStr) &&
            (!Enum.TryParse(dbgStr, ignoreCase: true, out dbg) || !Enum.IsDefined(dbg)))
        {
            problem = $"unknown debug view '{dbgStr}'";
            return null;
        }

        var col = def.Color;
        if (pt["Color"] is { } cNode && !ReadVec3(cNode, out col)) { problem = "invalid Color"; return null; }
        var sec = def.SecondaryColor;
        if (pt["SecondaryColor"] is { } sNode && !ReadVec3(sNode, out sec)) { problem = "invalid SecondaryColor"; return null; }

        if (ReadJsonFloat(pt, "Size", def.Size) is not { } size ||
            ReadJsonFloat(pt, "Opacity", def.Opacity) is not { } opacity ||
            ReadJsonFloat(pt, "Speed", def.Speed) is not { } speed ||
            ReadJsonFloat(pt, "Swirl", def.Swirl) is not { } swirl ||
            ReadJsonFloat(pt, "VolumeRadius", def.VolumeRadius) is not { } vRad ||
            ReadJsonFloat(pt, "VolumeHeight", def.VolumeHeight) is not { } vHeight ||
            ReadJsonFloat(pt, "DepthSoftness", def.DepthSoftness) is not { } dSoft ||
            ReadJsonFloat(pt, "Brightness", def.Brightness) is not { } bright ||
            ReadJsonFloat(pt, "TimePhase", def.TimePhase) is not { } phase)
        {
            problem = "invalid float value";
            return null;
        }

        int ReadInt(string key, int fallback) => pt[key] is JsonValue v && v.TryGetValue<int>(out var iv) ? iv : fallback;
        string? sprite = pt["SpriteFile"] is JsonValue spv && spv.TryGetValue<string>(out var spStr) ? SafeFileName(spStr) : null;

        problem = null;
        return new ParticleSettings
        {
            Enabled = ReadJsonBool(pt, "Enabled", false),
            Style = style,
            Anchor = anchor,
            Count = ReadInt("Count", def.Count),
            Size = size,
            Opacity = opacity,
            Speed = speed,
            Swirl = swirl,
            VolumeRadius = vRad,
            VolumeHeight = vHeight,
            DepthSoftness = dSoft,
            Color = col,
            SecondaryColor = sec,
            Brightness = bright,
            Additive = ReadJsonBool(pt, "Additive", def.Additive),
            FreezeTime = ReadJsonBool(pt, "FreezeTime", def.FreezeTime),
            TimePhase = phase,
            SpriteFile = sprite,
            DebugView = dbg,
        }.Sanitize();
    }

    private static GodRaySettings? ReadGodRays(JsonObject g, out string? problem)
    {
        var d = GodRaySettings.Default;

        bool ReadBool(string key, bool fallback) => ReadJsonBool(g, key, fallback);
        int ReadInt(string key, int fallback) => g[key] is JsonValue v && v.TryGetValue<int>(out var iv) ? iv : fallback;
        float? ReadFloat(string key, float fallback) => ReadJsonFloat(g, key, fallback);

        var mode = d.SourceMode;
        if (g["SourceMode"] is JsonValue mv && mv.TryGetValue<string>(out var modeStr))
        {
            if (!Enum.TryParse(modeStr, ignoreCase: true, out mode) || !Enum.IsDefined(mode))
            {
                problem = $"unknown source mode '{modeStr}'";
                return null;
            }
        }

        var dbg = d.DebugView;
        if (g["DebugView"] is JsonValue dvNode && dvNode.TryGetValue<string>(out var dbgStr))
        {
            if (!Enum.TryParse(dbgStr, ignoreCase: true, out dbg) || !Enum.IsDefined(dbg))
            {
                problem = $"unknown debug view '{dbgStr}'";
                return null;
            }
        }

        var screenPos = d.ScreenPos;
        if (g["ScreenPos"] is { } spNode)
        {
            if (!ReadVec2(spNode, out screenPos))
            {
                problem = "invalid ScreenPos";
                return null;
            }
        }

        var worldPos = d.WorldPos;
        var hasWorld = ReadBool("HasWorldPos", d.HasWorldPos);
        if (g["WorldPos"] is { } wpNode)
        {
            if (!ReadVec3(wpNode, out worldPos))
            {
                problem = "invalid WorldPos";
                return null;
            }
        }
        else
        {
            hasWorld = false;
        }

        var tint = d.Tint;
        if (g["Tint"] is { } tNode)
        {
            if (!ReadVec3(tNode, out tint))
            {
                problem = "invalid Tint";
                return null;
            }
        }

        if (ReadFloat("AngleDegrees", d.AngleDegrees) is not { } angle ||
            ReadFloat("SourceRadius", d.SourceRadius) is not { } radius ||
            ReadFloat("Falloff", d.Falloff) is not { } falloff ||
            ReadFloat("Density", d.Density) is not { } density ||
            ReadFloat("Decay", d.Decay) is not { } decay ||
            ReadFloat("Weight", d.Weight) is not { } weight ||
            ReadFloat("Intensity", d.Intensity) is not { } intensity ||
            ReadFloat("CoreGradient", d.CoreGradient) is not { } coreGrad ||
            ReadFloat("Threshold", d.Threshold) is not { } threshold ||
            ReadFloat("Softness", d.Softness) is not { } softness ||
            ReadFloat("SkyDepth", d.SkyDepth) is not { } skyDepth ||
            ReadFloat("DepthSoftness", d.DepthSoftness) is not { } depthSoft ||
            ReadFloat("ForegroundOcclusion", d.ForegroundOcclusion) is not { } fgOcc ||
            ReadFloat("OcclusionRange", d.OcclusionRange) is not { } occRange ||
            ReadFloat("BilateralSharpness", d.BilateralSharpness) is not { } sharp)
        {
            problem = "invalid float value";
            return null;
        }

        int? linkedLight = g["LinkedLightId"] is JsonValue lv && lv.TryGetValue<int>(out var lid) ? lid : null;

        problem = null;
        return new GodRaySettings
        {
            Enabled = ReadBool("Enabled", false),
            SourceMode = mode,
            AngleDegrees = angle,
            ScreenPos = screenPos,
            WorldPos = worldPos,
            HasWorldPos = hasWorld,
            LinkedLightId = linkedLight,
            AutoFadeOffScreen = ReadBool("AutoFadeOffScreen", d.AutoFadeOffScreen),
            SourceRadius = radius,
            Falloff = falloff,
            Samples = ReadInt("Samples", d.Samples),
            UseJitter = ReadBool("UseJitter", d.UseJitter),
            Density = density,
            Decay = decay,
            Weight = weight,
            Intensity = intensity,
            Tint = tint,
            CoreGradient = coreGrad,
            Threshold = threshold,
            Softness = softness,
            ScreenBlend = ReadBool("ScreenBlend", d.ScreenBlend),
            UseDepth = ReadBool("UseDepth", d.UseDepth),
            SkyDepth = skyDepth,
            DepthSoftness = depthSoft,
            ForegroundOcclusion = fgOcc,
            OcclusionRange = occRange,
            BilateralSharpness = sharp,
            DebugView = dbg,
        }.Sanitize();
    }

    private static DofSettings? ReadDof(JsonObject d, out string? problem)
    {
        var def = DofSettings.Default;
        bool ReadBool(string key, bool fallback) => ReadJsonBool(d, key, fallback);
        int ReadInt(string key, int fallback) => d[key] is JsonValue v && v.TryGetValue<int>(out var iv) ? iv : fallback;
        float? ReadFloat(string key, float fallback) => ReadJsonFloat(d, key, fallback);

        var mode = def.FocusMode;
        if (d["FocusMode"] is JsonValue mv && mv.TryGetValue<string>(out var modeStr) &&
            (!Enum.TryParse(modeStr, ignoreCase: true, out mode) || !Enum.IsDefined(mode)))
        {
            problem = $"unknown focus mode '{modeStr}'";
            return null;
        }

        var sensor = def.Sensor;
        if (d["Sensor"] is JsonValue sv && sv.TryGetValue<string>(out var sensorStr) &&
            (!Enum.TryParse(sensorStr, ignoreCase: true, out sensor) || !Enum.IsDefined(sensor)))
        {
            problem = $"unknown sensor '{sensorStr}'";
            return null;
        }

        var dbg = def.DebugView;
        if (d["DebugView"] is JsonValue dvNode && dvNode.TryGetValue<string>(out var dbgStr) &&
            (!Enum.TryParse(dbgStr, ignoreCase: true, out dbg) || !Enum.IsDefined(dbg)))
        {
            problem = $"unknown debug view '{dbgStr}'";
            return null;
        }

        var screenPos = def.ScreenPos;
        if (d["ScreenPos"] is { } spNode && !ReadVec2(spNode, out screenPos))
        {
            problem = "invalid ScreenPos";
            return null;
        }

        var worldPos = def.WorldPos;
        var hasWorld = ReadBool("HasWorldPos", def.HasWorldPos);
        if (d["WorldPos"] is { } wpNode)
        {
            if (!ReadVec3(wpNode, out worldPos))
            {
                problem = "invalid WorldPos";
                return null;
            }
        }
        else
        {
            hasWorld = false;
        }

        if (ReadFloat("ManualDistance", def.ManualDistance) is not { } manual ||
            ReadFloat("FocusOffset", def.FocusOffset) is not { } offset ||
            ReadFloat("FocusSmoothing", def.FocusSmoothing) is not { } smoothing ||
            ReadFloat("Aperture", def.Aperture) is not { } aperture ||
            ReadFloat("MaxBlurRadius", def.MaxBlurRadius) is not { } maxBlur ||
            ReadFloat("BladeCurvature", def.BladeCurvature) is not { } curve ||
            ReadFloat("AnamorphicRatio", def.AnamorphicRatio) is not { } anamorphic ||
            ReadFloat("HighlightBoost", def.HighlightBoost) is not { } hlBoost ||
            ReadFloat("HighlightThreshold", def.HighlightThreshold) is not { } hlThresh ||
            ReadFloat("NearScale", def.NearScale) is not { } nearScale ||
            ReadFloat("FarScale", def.FarScale) is not { } farScale ||
            ReadFloat("FocusDeadZone", def.FocusDeadZone) is not { } deadZone)
        {
            problem = "invalid float value";
            return null;
        }

        int? actorIdx = d["TargetActorIndex"] is JsonValue av && av.TryGetValue<int>(out var idx) ? idx : null;

        problem = null;
        return new DofSettings
        {
            Enabled = ReadBool("Enabled", false),
            FocusMode = mode,
            TargetActorIndex = actorIdx,
            WorldPos = worldPos,
            HasWorldPos = hasWorld,
            ScreenPos = screenPos,
            ManualDistance = manual,
            FocusOffset = offset,
            FocusSmoothing = smoothing,
            Sensor = sensor,
            Aperture = aperture,
            MaxBlurRadius = maxBlur,
            ApertureBlades = ReadInt("ApertureBlades", def.ApertureBlades),
            BladeCurvature = curve,
            AnamorphicRatio = anamorphic,
            HighlightBoost = hlBoost,
            HighlightThreshold = hlThresh,
            NearScale = nearScale,
            FarScale = farScale,
            FocusDeadZone = deadZone,
            DebugView = dbg,
        }.Sanitize();
    }

    private static EngineHooksSettings? ReadEngineHooks(JsonObject eh, out string? problem)
    {
        // Records from before the Pre-Tonemap HDR capture was removed may still hold "UsePreTonemapHdr" and "HdrDebugView";
        // they are not read, so any old value loads.
        var def = EngineHooksSettings.Default;
        var gbufDbg = def.GBufferDebugView;
        if (eh["GBufferDebugView"] is JsonValue gv && gv.TryGetValue<string>(out var gbufStr) &&
            (!Enum.TryParse(gbufStr, ignoreCase: true, out gbufDbg) || !Enum.IsDefined(gbufDbg)))
        {
            problem = $"unknown GBufferDebugView '{gbufStr}'";
            return null;
        }

        problem = null;
        return new EngineHooksSettings
        {
            CaptureGBuffer = ReadJsonBool(eh, "CaptureGBuffer", false),
            GBufferDebugView = gbufDbg,
        }.Sanitize();
    }

    /// <summary>The shader lights as a record's <c>ShaderLights</c> object, sanitized, on or off; GPose Together's <c>fxlights</c> state too.</summary>
    internal static JsonObject WriteShaderLights(ShaderLightsSettings sl)
    {
        var clean = sl.Sanitize();
        var arr = new JsonArray();
        foreach (var l in clean.Lights)
        {
            arr.Add(new JsonObject
            {
                ["Id"] = l.Id,
                ["Name"] = l.Name,
                ["Enabled"] = l.Enabled,
                ["Type"] = l.Type.ToString(),
                ["Position"] = new JsonArray(l.Position.X, l.Position.Y, l.Position.Z),
                ["Direction"] = new JsonArray(l.Direction.X, l.Direction.Y, l.Direction.Z),
                ["Color"] = new JsonArray(l.Color.X, l.Color.Y, l.Color.Z),
                ["Intensity"] = l.Intensity,
                ["Range"] = l.Range,
                ["SpotInnerDeg"] = l.SpotInnerDeg,
                ["SpotOuterDeg"] = l.SpotOuterDeg,
                ["SoftboxRadius"] = l.SoftboxRadius,
                ["SpecularScale"] = l.SpecularScale,
                ["CastShadows"] = l.CastShadows,
            });
        }
        return new JsonObject
        {
            ["Enabled"] = clean.Enabled,
            ["IncludeNativeLights"] = clean.IncludeNativeLights,
            ["GlobalIntensity"] = clean.GlobalIntensity,
            ["ShadowStrength"] = clean.ShadowStrength,
            ["ShadowDistance"] = clean.ShadowDistance,
            ["ShadowBias"] = clean.ShadowBias,
            ["SssWrap"] = clean.SssWrap,
            ["RoughnessOverride"] = clean.RoughnessOverride,
            ["DebugView"] = clean.DebugView.ToString(),
            ["Lights"] = arr,
        };
    }

    /// <summary>A record's <c>ShaderLights</c> object read back, sanitized (a missing value is its default); null with the problem when it can't be.</summary>
    internal static ShaderLightsSettings? ReadShaderLights(JsonObject o, out string? problem)
    {
        var def = ShaderLightsSettings.Default;
        var dbg = def.DebugView;
        if (o["DebugView"] is JsonValue dv && dv.TryGetValue<string>(out var dbgStr) &&
            (!Enum.TryParse(dbgStr, ignoreCase: true, out dbg) || !Enum.IsDefined(dbg)))
        {
            problem = $"unknown debug view '{dbgStr}'";
            return null;
        }

        if (ReadJsonFloat(o, "GlobalIntensity", def.GlobalIntensity) is not { } globInt ||
            ReadJsonFloat(o, "ShadowStrength", def.ShadowStrength) is not { } shStr ||
            ReadJsonFloat(o, "ShadowDistance", def.ShadowDistance) is not { } shDist ||
            ReadJsonFloat(o, "ShadowBias", def.ShadowBias) is not { } shBias ||
            ReadJsonFloat(o, "SssWrap", def.SssWrap) is not { } sss ||
            ReadJsonFloat(o, "RoughnessOverride", def.RoughnessOverride) is not { } roughOv)
        {
            problem = "invalid float value";
            return null;
        }

        var list = new List<ShaderLightItem>();
        if (o["Lights"] is JsonArray arr)
        {
            foreach (var elem in arr)
            {
                if (list.Count >= ShaderLightsSettings.MaxLights)
                    break;
                if (elem is not JsonObject lo)
                {
                    problem = "light entry must be an object";
                    return null;
                }
                var ldef = new ShaderLightItem();
                var ltype = ldef.Type;
                if (lo["Type"] is JsonValue tv && tv.TryGetValue<string>(out var tStr) &&
                    (!Enum.TryParse(tStr, ignoreCase: true, out ltype) || !Enum.IsDefined(ltype)))
                {
                    problem = $"unknown light type '{tStr}'";
                    return null;
                }
                var pos = ldef.Position;
                if (lo["Position"] is { } pn && !ReadVec3(pn, out pos)) { problem = "invalid light Position"; return null; }
                var dir = ldef.Direction;
                if (lo["Direction"] is { } dn && !ReadVec3(dn, out dir)) { problem = "invalid light Direction"; return null; }
                var col = ldef.Color;
                if (lo["Color"] is { } cn && !ReadVec3(cn, out col)) { problem = "invalid light Color"; return null; }

                if (ReadJsonFloat(lo, "Intensity", ldef.Intensity) is not { } lInt ||
                    ReadJsonFloat(lo, "Range", ldef.Range) is not { } lRange ||
                    ReadJsonFloat(lo, "SpotInnerDeg", ldef.SpotInnerDeg) is not { } lIn ||
                    ReadJsonFloat(lo, "SpotOuterDeg", ldef.SpotOuterDeg) is not { } lOut ||
                    ReadJsonFloat(lo, "SoftboxRadius", ldef.SoftboxRadius) is not { } lRad ||
                    ReadJsonFloat(lo, "SpecularScale", ldef.SpecularScale) is not { } lSpec)
                {
                    problem = "invalid light float value";
                    return null;
                }

                list.Add(new ShaderLightItem
                {
                    Id = lo["Id"] is JsonValue idV && idV.TryGetValue<string>(out var idS) ? idS : ldef.Id,
                    Name = lo["Name"] is JsonValue nmV && nmV.TryGetValue<string>(out var nmS) ? nmS : ldef.Name,
                    Enabled = ReadJsonBool(lo, "Enabled", ldef.Enabled),
                    Type = ltype,
                    Position = pos,
                    Direction = dir,
                    Color = col,
                    Intensity = lInt,
                    Range = lRange,
                    SpotInnerDeg = lIn,
                    SpotOuterDeg = lOut,
                    SoftboxRadius = lRad,
                    SpecularScale = lSpec,
                    CastShadows = ReadJsonBool(lo, "CastShadows", ldef.CastShadows),
                });
            }
        }

        problem = null;
        return new ShaderLightsSettings
        {
            Enabled = ReadJsonBool(o, "Enabled", false),
            IncludeNativeLights = ReadJsonBool(o, "IncludeNativeLights", def.IncludeNativeLights),
            GlobalIntensity = globInt,
            ShadowStrength = shStr,
            ShadowDistance = shDist,
            ShadowBias = shBias,
            SssWrap = sss,
            RoughnessOverride = roughOv,
            DebugView = dbg,
            Lights = list.ToArray(),
        }.Sanitize();
    }

    private static SsgiSettings? ReadSsgi(JsonObject o, out string? problem)
    {
        var def = SsgiSettings.Default;
        var dbg = def.DebugView;
        if (o["DebugView"] is JsonValue dv && dv.TryGetValue<string>(out var dbgStr) &&
            (!Enum.TryParse(dbgStr, ignoreCase: true, out dbg) || !Enum.IsDefined(dbg)))
        {
            problem = $"unknown debug view '{dbgStr}'";
            return null;
        }
        int ReadInt(string key, int fb) => o[key] is JsonValue iv && iv.TryGetValue<int>(out var n) ? n : fb;

        if (ReadJsonFloat(o, "Intensity", def.Intensity) is not { } intensity ||
            ReadJsonFloat(o, "RadiusMeters", def.RadiusMeters) is not { } rad ||
            ReadJsonFloat(o, "ThicknessMeters", def.ThicknessMeters) is not { } thick ||
            ReadJsonFloat(o, "Saturation", def.Saturation) is not { } sat ||
            ReadJsonFloat(o, "BilateralSharpness", def.BilateralSharpness) is not { } sharp ||
            ReadJsonFloat(o, "MaxLuma", def.MaxLuma) is not { } maxLuma)
        {
            problem = "invalid float value";
            return null;
        }

        problem = null;
        return new SsgiSettings
        {
            Enabled = ReadJsonBool(o, "Enabled", false),
            Intensity = intensity,
            RadiusMeters = rad,
            ThicknessMeters = thick,
            Directions = ReadInt("Directions", def.Directions),
            Steps = ReadInt("Steps", def.Steps),
            Saturation = sat,
            BilateralSharpness = sharp,
            MaxLuma = maxLuma,
            DebugView = dbg,
        }.Sanitize();
    }

    private static DropShadowSettings? ReadDropShadow(JsonObject o, out string? problem)
    {
        var def = DropShadowSettings.Default;
        var dbg = def.DebugView;
        if (o["DebugView"] is JsonValue dv && dv.TryGetValue<string>(out var dbgStr) &&
            (!Enum.TryParse(dbgStr, ignoreCase: true, out dbg) || !Enum.IsDefined(dbg)))
        {
            problem = $"unknown debug view '{dbgStr}'";
            return null;
        }

        var color = def.Color;
        if (o["Color"] is { } colorNode && !ReadVec3(colorNode, out color))
        {
            problem = "invalid Color";
            return null;
        }

        if (ReadJsonFloat(o, "Opacity", def.Opacity) is not { } opacity ||
            ReadJsonFloat(o, "AngleDegrees", def.AngleDegrees) is not { } angle ||
            ReadJsonFloat(o, "DistanceMeters", def.DistanceMeters) is not { } distance ||
            ReadJsonFloat(o, "SoftnessMeters", def.SoftnessMeters) is not { } softness ||
            ReadJsonFloat(o, "OutlineMeters", def.OutlineMeters) is not { } outline ||
            ReadJsonFloat(o, "MarginMeters", def.MarginMeters) is not { } margin ||
            ReadJsonFloat(o, "FloorOffsetMeters", def.FloorOffsetMeters) is not { } floorOffset)
        {
            problem = "invalid float value";
            return null;
        }

        problem = null;
        return new DropShadowSettings
        {
            Enabled = ReadJsonBool(o, "Enabled", false),
            Color = color,
            Opacity = opacity,
            AngleDegrees = angle,
            DistanceMeters = distance,
            SoftnessMeters = softness,
            OutlineMeters = outline,
            MarginMeters = margin,
            FloorOffsetMeters = floorOffset,
            BehindSubjectOnly = ReadJsonBool(o, "BehindSubjectOnly", def.BehindSubjectOnly),
            DebugView = dbg,
        }.Sanitize();
    }

    private static bool ReadJsonBool(JsonObject obj, string key, bool fallback) =>
        obj[key] is JsonValue v && v.TryGetValue<bool>(out var bv) ? bv : fallback;

    private static float? ReadJsonFloat(JsonObject obj, string key, float fallback)
    {
        if (obj[key] is null)
            return fallback;
        if (obj[key] is not JsonValue v)
            return null;
        if (v.TryGetValue<float>(out var fv))
            return float.IsFinite(fv) ? fv : null;
        if (v.TryGetValue<double>(out var dv))
            return double.IsFinite(dv) ? (float)dv : null;
        if (v.TryGetValue<int>(out var iv))
            return iv;
        return null;
    }

    private static bool ReadVec2(JsonNode node, out Vector2 v)
    {
        v = default;
        if (node is not JsonArray arr || arr.Count != 2 ||
            !TryReadNodeFloat(arr[0], out var x) ||
            !TryReadNodeFloat(arr[1], out var y))
            return false;
        v = new Vector2(x, y);
        return true;
    }

    private static bool ReadVec3(JsonNode node, out Vector3 v)
    {
        v = default;
        if (node is not JsonArray arr || arr.Count != 3 ||
            !TryReadNodeFloat(arr[0], out var x) ||
            !TryReadNodeFloat(arr[1], out var y) ||
            !TryReadNodeFloat(arr[2], out var z))
            return false;
        v = new Vector3(x, y, z);
        return true;
    }

    private static bool TryReadNodeFloat(JsonNode? node, out float result)
    {
        result = 0f;
        if (node is not JsonValue v)
            return false;
        if (v.TryGetValue<float>(out var fv) && float.IsFinite(fv))
        {
            result = fv;
            return true;
        }
        if (v.TryGetValue<double>(out var dv) && double.IsFinite(dv))
        {
            result = (float)dv;
            return true;
        }
        if (v.TryGetValue<int>(out var iv))
        {
            result = iv;
            return true;
        }
        return false;
    }

    private static bool Finite(float f) => float.IsFinite(f);
    private static bool Finite(Vector2 v) => float.IsFinite(v.X) && float.IsFinite(v.Y);
    private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}

internal sealed record PostFxPreset(string Name, PostFxRecord Record);

/// <summary>
/// Stores named user post-processing presets in <c>EffectsPresets.json</c> with atomic writes, corruption backup, and Bridge unsaved copy support.
/// </summary>
internal sealed class PostFxPresetStore
{
    public const string FileName = "EffectsPresets.json";
    public const int Version = 1;
    public const int MaxName = 32;
    public const string NoName = "Enter a preset name.";
    public const string Taken = "Another preset has this name.";
    public const string NoPreset = "That preset doesn't exist.";
    public const string Empty = "Turn on at least one effect first.";
    public static readonly string TooLong = $"Preset names can be up to {MaxName} characters.";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string? path;
    private readonly SharedFile? shared;
    private readonly Action<string>? warn;
    private List<PostFxPreset> saved = [];
    private List<PostFxPreset>? unsaved;
    private bool backupOwed;

    public PostFxPresetStore(string? folder, Action<string>? warn = null)
    {
        this.warn = warn;
        if (folder == null)
            return;
        path = Path.Combine(folder, FileName);
        shared = new SharedFile(path);
        Load();
    }

    /// <summary><see cref="Load"/> again, and what it had to say.</summary>
    private string? Reload()
    {
        Problem = null;
        Load();
        return Problem;
    }

    /// <summary>Reads the saved presets from the file; one that can't be read leaves them as they were.</summary>
    private void Load()
    {
        var before = saved;
        saved = [];
        try
        {
            shared!.Seen();
            if (!File.Exists(path))
                return;
            saved = ReadList(JsonNode.Parse(File.ReadAllBytes(path)), out var skipped);
            if (skipped > 0)
                Unread($"Some effects presets couldn't be read and were skipped ({skipped})");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException)
        {
            saved = before;
            Unread($"The effects presets couldn't be read ({e.Message})");
        }
    }

    public string? Problem { get; private set; }
    public IReadOnlyList<PostFxPreset> Presets => unsaved ?? saved;
    public bool Unsaved => unsaved != null;

    public PostFxPreset? Find(string name) => Presets.FirstOrDefault(p => Same(p.Name, name));

    public static string? NameProblem(string? name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        return trimmed.Length == 0 ? NoName : trimmed.Length > MaxName ? TooLong : null;
    }

    public string? Save(string name, PostFxRecord record, bool persist = true)
    {
        if (NameProblem(name) is { } why)
            return why;
        if (!record.HoldsAnything)
            return Empty;
        if (PostFxRecords.Problem(record) is { } refused)
            return $"Couldn't save effects: {refused}";

        var list = Target(persist);
        var kept = new PostFxPreset(name.Trim(), record);
        var at = list.FindIndex(item => Same(item.Name, kept.Name));
        if (at >= 0)
            list[at] = kept;
        else
            list.Add(kept);

        if (persist)
            Write();
        return null;
    }

    public string? Rename(string from, string to, bool persist = true)
    {
        if (NameProblem(to) is { } why)
            return why;
        var list = Target(persist);
        var at = list.FindIndex(item => Same(item.Name, from));
        if (at < 0)
            return NoPreset;
        var name = to.Trim();
        if (list.Where((_, index) => index != at).Any(item => Same(item.Name, name)))
            return Taken;
        list[at] = list[at] with { Name = name };
        if (persist)
            Write();
        return null;
    }

    public string? Delete(string name, bool persist = true)
    {
        var list = Target(persist);
        if (list.RemoveAll(item => Same(item.Name, name)) == 0)
            return NoPreset;
        if (persist)
            Write();
        return null;
    }

    public void DropUnsaved() => unsaved = null;

    private static List<PostFxPreset> ReadList(JsonNode? node, out int skipped)
    {
        var root = node as JsonObject ?? throw new JsonException("the file isn't a JSON object");
        if (root["Presets"] is not JsonArray presets)
            throw new JsonException("it has no Presets list");
        var list = new List<PostFxPreset>();
        skipped = 0;
        foreach (var item in presets)
        {
            if (item is JsonObject entry &&
                entry["Name"] is JsonValue value && value.TryGetValue<string>(out var name) && NameProblem(name) == null &&
                list.All(p => !Same(p.Name, name)) &&
                PostFxRecords.Read(entry["Effects"], out _) is { } record)
            {
                // A preset that held only a removed effect (SSR) reads cleanly but empty: it is dropped quietly, not reported as unreadable.
                if (record.HoldsAnything)
                    list.Add(new PostFxPreset(name.Trim(), record));
            }
            else
                skipped++;
        }
        return list;
    }

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private List<PostFxPreset> Target(bool persist)
    {
        if (!persist)
            return unsaved ??= [.. saved];
        unsaved = null;
        // Another game client saved some since: this change goes on top of them.
        shared?.Reread(Reload);
        return saved;
    }

    private void Unread(string why)
    {
        backupOwed = true;
        Problem = Backup() is not { } copy
            ? $"{why}, and the file couldn't be backed up, so changes won't be saved this session."
            : copy == path ? $"{why}; the file has since been deleted." : $"{why}; it was backed up as {Path.GetFileName(copy)}.";
        warn?.Invoke(Problem);
    }

    private void Write()
    {
        if (path == null)
            return;
        if (shared!.Blocked)
        {
            Problem = "The effects presets weren't saved: another program is using their file. Try again.";
            warn?.Invoke(Problem);
            return;
        }
        if (backupOwed && Backup() == null)
        {
            Problem = "The effects presets file couldn't be read or backed up, so changes won't be saved this session.";
            warn?.Invoke(Problem);
            return;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var root = new JsonObject
            {
                ["Version"] = Version,
                ["Presets"] = new JsonArray([.. saved.Select(p => (JsonNode)new JsonObject
                {
                    ["Name"] = p.Name,
                    ["Effects"] = PostFxRecords.Write(p.Record),
                })]),
            };
            PoseFiles.Save(path, JsonSerializer.SerializeToUtf8Bytes(root, JsonOptions));
            Problem = shared!.Written();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Problem = $"Couldn't save the effects presets: {e.Message}";
            warn?.Invoke(Problem);
        }
    }

    private string? Backup()
    {
        try
        {
            if (path == null || !File.Exists(path))
            {
                backupOwed = false;
                return path;
            }
            var bytes = File.ReadAllBytes(path);
            for (var number = 0; ; number++)
            {
                var copy = number == 0 ? path + ".bak" : $"{path}.{number}.bak";
                if (File.Exists(copy) && !File.ReadAllBytes(copy).AsSpan().SequenceEqual(bytes))
                    continue;
                if (!File.Exists(copy))
                    File.Copy(path, copy, false);
                backupOwed = false;
                return copy;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            warn?.Invoke($"The saved effects presets couldn't be backed up: {e.Message}");
            return null;
        }
    }
}
