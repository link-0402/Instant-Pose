using System.Numerics;
using System.Runtime.InteropServices;

namespace InstantPose.Game;

internal enum TonemapMode
{
    None = 0,
    AcesFitted = 1,
    AgXSoft = 2,
}

internal enum ColorGradeDebugView
{
    Final = 0,
    SplitCompare = 1,
}

[Flags]
internal enum ColorGradeFlags : uint
{
    None = 0,
    HasLut = 1u << 0,
    GrainColored = 1u << 1,
}

/// <summary>
/// Consolidated Pre-UI Color Grading, 3D <c>.cube</c> LUT, Radial CA, Film Grain &amp; Vignette settings.
/// Pure C# compiled into both InstantPose and InstantPose.Tests.
/// </summary>
internal sealed record ColorGradeSettings
{
    public static readonly ColorGradeSettings Default = new();

    public bool Enabled { get; init; }
    public float ExposureEv { get; init; }
    public float Temperature { get; init; }
    public float Tint { get; init; }
    public float Contrast { get; init; }
    public float ContrastPivot { get; init; } = 0.18f;
    public float Shadows { get; init; }
    public float Midtones { get; init; }
    public float Highlights { get; init; }

    public Vector3 Lift { get; init; } = Vector3.Zero;
    public Vector3 Gamma { get; init; } = Vector3.Zero;
    public Vector3 Gain { get; init; } = Vector3.Zero;

    public Vector3 ShadowTint { get; init; } = new(0.5f, 0.5f, 0.5f);
    public Vector3 HighlightTint { get; init; } = new(0.5f, 0.5f, 0.5f);
    public float SplitStrength { get; init; }
    public float SplitBalance { get; init; }

    public float Vibrance { get; init; }
    public float Saturation { get; init; }
    public TonemapMode Tonemap { get; init; } = TonemapMode.None;
    public float TonemapStrength { get; init; } = 1.0f;

    public string? LutFile { get; init; }
    public float LutStrength { get; init; } = 1.0f;

    public float ChromaticAberration { get; init; }
    public float GrainAmount { get; init; }
    public float GrainSize { get; init; } = 1.25f;
    public bool GrainColored { get; init; }
    public bool GrainFreeze { get; init; } = true;
    public float GrainSeed { get; init; } = 1.0f;

    public float VignetteAmount { get; init; }
    public float VignetteRoundness { get; init; } = 0.5f;
    public float VignetteFeather { get; init; } = 0.55f;

    public ColorGradeDebugView DebugView { get; init; } = ColorGradeDebugView.Final;

    public ColorGradeSettings Sanitize()
    {
        static float ClampF(float v, float min, float max, float fallback) =>
            float.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;

        static Vector3 ClampVec(Vector3 c, float min, float max, Vector3 fallback) => new(
            ClampF(c.X, min, max, fallback.X),
            ClampF(c.Y, min, max, fallback.Y),
            ClampF(c.Z, min, max, fallback.Z));

        var tm = Enum.IsDefined(Tonemap) ? Tonemap : TonemapMode.None;
        var dbg = Enum.IsDefined(DebugView) ? DebugView : ColorGradeDebugView.Final;
        var lut = string.IsNullOrWhiteSpace(LutFile) ? null : LutFile.Trim();

        return this with
        {
            ExposureEv = ClampF(ExposureEv, -4f, 4f, 0f),
            Temperature = ClampF(Temperature, -1f, 1f, 0f),
            Tint = ClampF(Tint, -1f, 1f, 0f),
            Contrast = ClampF(Contrast, -1f, 1f, 0f),
            ContrastPivot = ClampF(ContrastPivot, 0.05f, 0.50f, 0.18f),
            Shadows = ClampF(Shadows, -1f, 1f, 0f),
            Midtones = ClampF(Midtones, -1f, 1f, 0f),
            Highlights = ClampF(Highlights, -1f, 1f, 0f),
            Lift = ClampVec(Lift, -0.5f, 0.5f, Vector3.Zero),
            Gamma = ClampVec(Gamma, -0.5f, 0.5f, Vector3.Zero),
            Gain = ClampVec(Gain, -0.5f, 0.5f, Vector3.Zero),
            ShadowTint = ClampVec(ShadowTint, 0f, 1f, Default.ShadowTint),
            HighlightTint = ClampVec(HighlightTint, 0f, 1f, Default.HighlightTint),
            SplitStrength = ClampF(SplitStrength, 0f, 1f, 0f),
            SplitBalance = ClampF(SplitBalance, -1f, 1f, 0f),
            Vibrance = ClampF(Vibrance, -1f, 1f, 0f),
            Saturation = ClampF(Saturation, -1f, 1f, 0f),
            Tonemap = tm,
            TonemapStrength = ClampF(TonemapStrength, 0f, 1f, 1.0f),
            LutFile = lut,
            LutStrength = ClampF(LutStrength, 0f, 1f, 1.0f),
            ChromaticAberration = ClampF(ChromaticAberration, 0f, 3f, 0f),
            GrainAmount = ClampF(GrainAmount, 0f, 1f, 0f),
            GrainSize = ClampF(GrainSize, 0.5f, 3f, 1.25f),
            GrainSeed = ClampF(GrainSeed, 0f, 100f, 1.0f),
            VignetteAmount = ClampF(VignetteAmount, 0f, 1f, 0f),
            VignetteRoundness = ClampF(VignetteRoundness, 0f, 1f, 0.5f),
            VignetteFeather = ClampF(VignetteFeather, 0.05f, 1f, 0.55f),
            DebugView = dbg,
        };
    }
}

/// <summary>Built-in color grading presets preserving any selected user LUT file.</summary>
internal static class ColorGradePresets
{
    public static readonly string[] Names = ["Editorial Clean", "Warm Golden Film", "Cool Moody Cinema", "Soft Pastel", "High-Contrast B&W"];

    public static ColorGradeSettings? Apply(ColorGradeSettings current, string name) => name switch
    {
        "Editorial Clean" => ColorGradeSettings.Default with
        {
            Enabled = current.Enabled,
            LutFile = current.LutFile,
            LutStrength = current.LutStrength,
            Contrast = 0.14f,
            Shadows = 0.08f,
            Highlights = -0.06f,
            Vibrance = 0.12f,
            Saturation = -0.04f,
            Tonemap = TonemapMode.AgXSoft,
            TonemapStrength = 0.55f,
            VignetteAmount = 0.18f,
        },
        "Warm Golden Film" => ColorGradeSettings.Default with
        {
            Enabled = current.Enabled,
            LutFile = current.LutFile,
            LutStrength = current.LutStrength,
            ExposureEv = 0.10f,
            Temperature = 0.28f,
            Tint = 0.06f,
            Contrast = 0.18f,
            Shadows = -0.06f,
            ShadowTint = new Vector3(0.42f, 0.45f, 0.58f),
            HighlightTint = new Vector3(0.75f, 0.60f, 0.36f),
            SplitStrength = 0.38f,
            Vibrance = 0.18f,
            Tonemap = TonemapMode.AcesFitted,
            TonemapStrength = 0.65f,
            GrainAmount = 0.18f,
            VignetteAmount = 0.25f,
        },
        "Cool Moody Cinema" => ColorGradeSettings.Default with
        {
            Enabled = current.Enabled,
            LutFile = current.LutFile,
            LutStrength = current.LutStrength,
            ExposureEv = -0.15f,
            Temperature = -0.26f,
            Tint = -0.05f,
            Contrast = 0.28f,
            Shadows = -0.14f,
            ShadowTint = new Vector3(0.28f, 0.46f, 0.65f),
            HighlightTint = new Vector3(0.66f, 0.55f, 0.44f),
            SplitStrength = 0.45f,
            Saturation = -0.14f,
            Tonemap = TonemapMode.AcesFitted,
            TonemapStrength = 0.75f,
            ChromaticAberration = 0.35f,
            GrainAmount = 0.22f,
            VignetteAmount = 0.35f,
        },
        "Soft Pastel" => ColorGradeSettings.Default with
        {
            Enabled = current.Enabled,
            LutFile = current.LutFile,
            LutStrength = current.LutStrength,
            ExposureEv = 0.22f,
            Temperature = 0.08f,
            Tint = 0.10f,
            Contrast = -0.18f,
            Shadows = 0.26f,
            Highlights = -0.18f,
            Lift = new Vector3(0.03f, 0.025f, 0.035f),
            Vibrance = 0.16f,
            Saturation = -0.18f,
            Tonemap = TonemapMode.AgXSoft,
            TonemapStrength = 0.45f,
            VignetteAmount = 0.10f,
        },
        "High-Contrast B&W" => ColorGradeSettings.Default with
        {
            Enabled = current.Enabled,
            LutFile = current.LutFile,
            LutStrength = current.LutStrength,
            Contrast = 0.42f,
            Shadows = -0.18f,
            Highlights = 0.12f,
            Saturation = -1.0f,
            Vibrance = -1.0f,
            Tonemap = TonemapMode.AcesFitted,
            TonemapStrength = 0.70f,
            GrainAmount = 0.28f,
            VignetteAmount = 0.38f,
        },
        _ => null,
    };
}

/// <summary>Constant buffer matching HLSL <c>ColorGradeConstants</c> (208 bytes = 13 x float4).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct ColorGradeFrameParams
{
    public Vector2 ScreenSize;
    public Vector2 InvScreenSize;

    public float ExposureGain;
    public float Temperature;
    public float Tint;
    public float Contrast;

    public float ContrastPivot;
    public float Shadows;
    public float Midtones;
    public float Highlights;

    public Vector3 Lift;
    public float Vibrance;

    public Vector3 Gamma;
    public float Saturation;

    public Vector3 Gain;
    public float TonemapStrength;

    public Vector3 ShadowTint;
    public float SplitStrength;

    public Vector3 HighlightTint;
    public float SplitBalance;

    public float ChromaticAberration;
    public float GrainAmount;
    public float GrainSize;
    public float GrainTime;

    public float VignetteAmount;
    public float VignetteRoundness;
    public float VignetteFeather;
    public float LutStrength;

    public Vector3 LutDomainMin;
    public float LutSize;

    public Vector3 LutDomainMax;
    public float ReservedFloat;

    public uint Flags;
    public uint DebugView;
    public uint TonemapMode;
    public uint Reserved1;
}

internal static class ColorGradeMath
{
    public static ColorGradeFrameParams Build(
        ColorGradeSettings settings,
        uint width,
        uint height,
        float timeSeconds)
    {
        var s = settings.Sanitize();
        var w = Math.Max(1u, width);
        var h = Math.Max(1u, height);
        var safeTime = float.IsFinite(timeSeconds) ? timeSeconds : 0f;
        var grainTime = s.GrainFreeze ? s.GrainSeed : safeTime + s.GrainSeed;

        var flags = ColorGradeFlags.None;
        if (s.GrainColored) flags |= ColorGradeFlags.GrainColored;

        return new ColorGradeFrameParams
        {
            ScreenSize = new Vector2(w, h),
            InvScreenSize = new Vector2(1f / w, 1f / h),
            ExposureGain = MathF.Pow(2f, s.ExposureEv),
            Temperature = s.Temperature,
            Tint = s.Tint,
            Contrast = s.Contrast,
            ContrastPivot = s.ContrastPivot,
            Shadows = s.Shadows,
            Midtones = s.Midtones,
            Highlights = s.Highlights,
            Lift = s.Lift,
            Vibrance = s.Vibrance,
            Gamma = s.Gamma,
            Saturation = s.Saturation,
            Gain = s.Gain,
            TonemapStrength = s.Tonemap == Game.TonemapMode.None ? 0f : s.TonemapStrength,
            ShadowTint = s.ShadowTint,
            SplitStrength = s.SplitStrength,
            HighlightTint = s.HighlightTint,
            SplitBalance = s.SplitBalance,
            ChromaticAberration = s.ChromaticAberration,
            GrainAmount = s.GrainAmount,
            GrainSize = s.GrainSize,
            GrainTime = grainTime,
            VignetteAmount = s.VignetteAmount,
            VignetteRoundness = s.VignetteRoundness,
            VignetteFeather = s.VignetteFeather,
            LutStrength = s.LutStrength,
            LutDomainMin = Vector3.Zero,
            LutSize = 33f,
            LutDomainMax = Vector3.One,
            TonemapMode = (uint)s.Tonemap,
            Flags = (uint)flags,
            DebugView = (uint)s.DebugView,
        };
    }
}
