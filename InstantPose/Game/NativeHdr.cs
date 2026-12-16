using System.Numerics;
using System.Runtime.InteropServices;

namespace InstantPose.Game;

public enum NativeHdrTonemapper
{
    HermiteNeutral = 0,
    HdrAgX = 1,
    HdrAces = 2,
    SoftClip = 3,
}

/// <summary>
/// Always-on native scRGB HDR display output settings.
/// Pure C#: compiled into both InstantPose and InstantPose.Tests.
/// </summary>
public sealed record NativeHdrSettings
{
    public const float MinPeakNits = 200f;
    public const float MaxPeakNits = 4000f;
    public const float MinGamePaperWhiteNits = 80f;
    public const float MaxGamePaperWhiteNits = 500f;
    public const float MinUiPaperWhiteNits = 80f;
    public const float MaxUiPaperWhiteNits = 400f;

    public static readonly NativeHdrSettings Default = new();

    public bool Enabled { get; set; } = true;
    public bool Bypass { get; set; }
    public bool UpgradeSwapchainOnStartup { get; set; } = true;
    public bool AutoPeakFromDisplay { get; set; } = true;
    public float PeakNits { get; set; } = 410f;
    public float GamePaperWhiteNits { get; set; } = 200f;
    public float UiPaperWhiteNits { get; set; } = 160f;
    public NativeHdrTonemapper Tonemapper { get; set; } = NativeHdrTonemapper.HermiteNeutral;
    public float ExposureEv { get; set; }
    public float Contrast { get; set; }
    public float HighlightSaturation { get; set; }
    public float GamutExpansion { get; set; } = 0.10f;
    public float BlackFloor { get; set; }
    public bool DlssDetailPreservation { get; set; } = true;
    public HdrDebugView DebugView { get; set; } = HdrDebugView.Final;

    public NativeHdrSettings Sanitize() => this with
    {
        PeakNits = ClampFinite(PeakNits, MinPeakNits, MaxPeakNits, 410f),
        GamePaperWhiteNits = ClampFinite(GamePaperWhiteNits, MinGamePaperWhiteNits, MaxGamePaperWhiteNits, 200f),
        UiPaperWhiteNits = ClampFinite(UiPaperWhiteNits, MinUiPaperWhiteNits, MaxUiPaperWhiteNits, 160f),
        Tonemapper = Enum.IsDefined(Tonemapper) ? Tonemapper : NativeHdrTonemapper.HermiteNeutral,
        ExposureEv = ClampFinite(ExposureEv, -2.0f, 2.0f, 0f),
        Contrast = ClampFinite(Contrast, -0.5f, 0.5f, 0f),
        HighlightSaturation = ClampFinite(HighlightSaturation, -0.5f, 0.5f, 0f),
        GamutExpansion = ClampFinite(GamutExpansion, 0f, 0.5f, 0.10f),
        BlackFloor = ClampFinite(BlackFloor, -0.02f, 0.02f, 0f),
        DebugView = Enum.IsDefined(DebugView) ? DebugView : HdrDebugView.Final,
    };

    private static float ClampFinite(float v, float min, float max, float fallback) =>
        float.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativeHdrFrameParams
{
    public Vector4 Hdr0;  // PeakNits, GamePaperWhiteNits, UiPaperWhiteNits, ExposureGain
    public Vector4 Hdr1;  // Contrast, HighlightSaturation, GamutExpansion, BlackFloor
    public uint Tonemapper;
    public uint DebugView;
    public uint DlssPreserve;
    public uint CaptureLinearNits;
}

internal static class NativeHdrMath
{
    public static float EffectivePeakNits(NativeHdrSettings s, float displayMaxNits)
    {
        var clean = s.Sanitize();
        if (clean.AutoPeakFromDisplay && float.IsFinite(displayMaxNits) && displayMaxNits >= NativeHdrSettings.MinPeakNits)
            return Math.Clamp(displayMaxNits, NativeHdrSettings.MinPeakNits, NativeHdrSettings.MaxPeakNits);
        return clean.PeakNits;
    }

    public static NativeHdrFrameParams Build(NativeHdrSettings s, float displayMaxNits, bool captureLinearNits = false)
    {
        var clean = s.Sanitize();
        var peak = EffectivePeakNits(clean, displayMaxNits);
        var gameWhite = Math.Min(clean.GamePaperWhiteNits, peak);
        return new NativeHdrFrameParams
        {
            Hdr0 = new Vector4(peak, gameWhite, clean.UiPaperWhiteNits, MathF.Pow(2f, clean.ExposureEv)),
            Hdr1 = new Vector4(clean.Contrast, clean.HighlightSaturation, clean.GamutExpansion, clean.BlackFloor),
            Tonemapper = (uint)clean.Tonemapper,
            DebugView = (uint)clean.DebugView,
            DlssPreserve = clean.DlssDetailPreservation ? 1u : 0u,
            CaptureLinearNits = captureLinearNits ? 1u : 0u,
        };
    }
}
