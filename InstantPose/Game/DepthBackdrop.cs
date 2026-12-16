using System.Numerics;
using System.Runtime.InteropServices;

namespace InstantPose.Game;

internal enum BackdropMode
{
    Solid = 0,
    Gradient = 1,
    ChromaGreen = 2,
    ChromaMagenta = 3,
    CustomImage = 4,
    SplitGradeOnly = 5,
}

internal enum BackdropFitMode
{
    Cover = 0,
    Contain = 1,
    Stretch = 2,
}

internal enum BackdropDebugView
{
    Final = 0,
    MatteOnly = 1,
}

[Flags]
internal enum BackdropFlags : uint
{
    None = 0,
    ReversedZ = 1u << 0,
    HasDepth = 1u << 1,
    HasImage = 1u << 2,
    InvertMask = 1u << 3,
    FollowRoll = 1u << 4,
}

/// <summary>
/// Settings for Depth-Keyed Backdrops, Instant Chroma Key, and Foreground/Background Split Grading.
/// Pure C# compiled into both InstantPose and InstantPose.Tests.
/// </summary>
internal sealed record BackdropSettings
{
    public static readonly BackdropSettings Default = new();

    public bool Enabled { get; init; }
    public BackdropMode Mode { get; init; } = BackdropMode.Gradient;
    public float CutoffMeters { get; init; } = 4.0f;
    public float FeatherMeters { get; init; } = 0.35f;
    public float Opacity { get; init; } = 1.0f;
    public bool InvertMask { get; init; }

    public Vector3 TopColor { get; init; } = new(0.14f, 0.16f, 0.22f);
    public Vector3 BottomColor { get; init; } = new(0.05f, 0.06f, 0.09f);
    public float Horizon { get; init; } = 0.55f;
    public float RadialAmount { get; init; } = 0.35f;
    public float SpillSuppression { get; init; } = 0.25f;

    public string? ImageFile { get; init; }
    public BackdropFitMode FitMode { get; init; } = BackdropFitMode.Cover;
    public float ImageScale { get; init; } = 1.0f;
    public Vector2 ImagePan { get; init; } = Vector2.Zero;
    public bool FollowCameraRoll { get; init; }
    public float ImageExposure { get; init; } = 0.0f;

    public float BgExposure { get; init; } = -0.8f;
    public float BgSaturation { get; init; } = 0.70f;
    public float BgTemperature { get; init; } = 0.0f;
    public float BgTint { get; init; } = 0.0f;

    public BackdropDebugView DebugView { get; init; } = BackdropDebugView.Final;

    public BackdropSettings Sanitize()
    {
        static float ClampF(float v, float min, float max, float fallback) =>
            float.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;

        static Vector3 ClampColor(Vector3 c, Vector3 fallback) => new(
            ClampF(c.X, 0f, 1f, fallback.X),
            ClampF(c.Y, 0f, 1f, fallback.Y),
            ClampF(c.Z, 0f, 1f, fallback.Z));

        var mode = Enum.IsDefined(Mode) ? Mode : BackdropMode.Gradient;
        var fit = Enum.IsDefined(FitMode) ? FitMode : BackdropFitMode.Cover;
        var debug = Enum.IsDefined(DebugView) ? DebugView : BackdropDebugView.Final;
        var img = string.IsNullOrWhiteSpace(ImageFile) ? null : ImageFile.Trim();

        return this with
        {
            Mode = mode,
            CutoffMeters = ClampF(CutoffMeters, 0.20f, 200f, 4.0f),
            FeatherMeters = ClampF(FeatherMeters, 0.005f, 20f, 0.35f),
            Opacity = ClampF(Opacity, 0f, 1f, 1.0f),
            TopColor = ClampColor(TopColor, Default.TopColor),
            BottomColor = ClampColor(BottomColor, Default.BottomColor),
            Horizon = ClampF(Horizon, 0f, 1f, 0.55f),
            RadialAmount = ClampF(RadialAmount, 0f, 1f, 0.35f),
            SpillSuppression = ClampF(SpillSuppression, 0f, 1f, 0.25f),
            ImageFile = img,
            FitMode = fit,
            ImageScale = ClampF(ImageScale, 0.25f, 4.0f, 1.0f),
            ImagePan = new Vector2(ClampF(ImagePan.X, -2f, 2f, 0f), ClampF(ImagePan.Y, -2f, 2f, 0f)),
            ImageExposure = ClampF(ImageExposure, -4f, 4f, 0f),
            BgExposure = ClampF(BgExposure, -4f, 4f, -0.8f),
            BgSaturation = ClampF(BgSaturation, 0f, 2f, 0.70f),
            BgTemperature = ClampF(BgTemperature, -1f, 1f, 0f),
            BgTint = ClampF(BgTint, -1f, 1f, 0f),
            DebugView = debug,
        };
    }
}

/// <summary>Built-in backdrop presets preserving depth cutoff and feather unless mode/color defines them.</summary>
internal static class BackdropPresets
{
    public static readonly string[] Names = ["Studio Charcoal", "Warm Editorial", "Chroma Green", "Chroma Magenta", "Subtle Split Darken"];

    public static BackdropSettings? Apply(BackdropSettings current, string name) => name switch
    {
        "Studio Charcoal" => current with
        {
            Mode = BackdropMode.Gradient,
            Opacity = 1.0f,
            TopColor = new Vector3(0.16f, 0.18f, 0.24f),
            BottomColor = new Vector3(0.04f, 0.05f, 0.07f),
            Horizon = 0.52f,
            RadialAmount = 0.45f,
            SpillSuppression = 0.30f,
        },
        "Warm Editorial" => current with
        {
            Mode = BackdropMode.Gradient,
            Opacity = 1.0f,
            TopColor = new Vector3(0.42f, 0.31f, 0.23f),
            BottomColor = new Vector3(0.14f, 0.09f, 0.07f),
            Horizon = 0.58f,
            RadialAmount = 0.50f,
            SpillSuppression = 0.25f,
        },
        "Chroma Green" => current with
        {
            Mode = BackdropMode.ChromaGreen,
            Opacity = 1.0f,
            SpillSuppression = 0.40f,
        },
        "Chroma Magenta" => current with
        {
            Mode = BackdropMode.ChromaMagenta,
            Opacity = 1.0f,
            SpillSuppression = 0.40f,
        },
        "Subtle Split Darken" => current with
        {
            Mode = BackdropMode.SplitGradeOnly,
            Opacity = 1.0f,
            BgExposure = -0.95f,
            BgSaturation = 0.65f,
            BgTemperature = -0.15f,
            BgTint = 0f,
            SpillSuppression = 0f,
        },
        _ => null,
    };
}

/// <summary>Constant buffer matching HLSL <c>BackdropConstants</c> (144 bytes, multiple of 16).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct BackdropFrameParams
{
    public Vector2 ScreenSize;
    public Vector2 InvScreenSize;

    public Vector2 DepthScale;
    public float NearPlane;
    public float FarPlane;

    public float CutoffMeters;
    public float FeatherMeters;
    public float Opacity;
    public float Horizon;

    public Vector3 TopColorLinear;
    public float RadialAmount;

    public Vector3 BottomColorLinear;
    public float SpillSuppression;

    public Vector2 ImageUvScale;
    public Vector2 ImagePan;

    public float RollSin;
    public float RollCos;
    public float ImageExposureGain;
    public float BgExposureGain;

    public float BgSaturation;
    public float BgTemperature;
    public float BgTint;
    public float ReservedFloat;

    public uint Flags;
    public uint DebugView;
    public uint Mode;
    public uint Reserved1;
}

internal static class BackdropMath
{
    public static float? SnapBehindActor(Vector3 actorWorld, Matrix4x4 view, float marginMeters = 0.8f)
    {
        if (DofMath.ViewDistance(actorWorld, view) is not { } dist)
            return null;
        return Math.Clamp(dist + Math.Clamp(marginMeters, 0f, 10f), 0.20f, 200f);
    }

    public static Vector2 ComputeImageUvScale(uint screenW, uint screenH, int imgW, int imgH, BackdropFitMode fit, float zoom)
    {
        var sw = Math.Max(1u, screenW);
        var sh = Math.Max(1u, screenH);
        var safeZoom = float.IsFinite(zoom) ? Math.Clamp(zoom, 0.25f, 4.0f) : 1.0f;
        if (imgW <= 0 || imgH <= 0 || fit == BackdropFitMode.Stretch)
            return new Vector2(1f / safeZoom, 1f / safeZoom);

        var screenAspect = (float)sw / sh;
        var imgAspect = (float)imgW / imgH;
        var ratio = screenAspect / Math.Max(1e-4f, imgAspect);

        Vector2 fitScale;
        if (fit == BackdropFitMode.Cover)
            fitScale = ratio >= 1f ? new Vector2(1f, 1f / ratio) : new Vector2(ratio, 1f);
        else
            fitScale = ratio >= 1f ? new Vector2(ratio, 1f) : new Vector2(1f, 1f / ratio);

        return fitScale / safeZoom;
    }

    public static float ExtractCameraRoll(Matrix4x4 view)
    {
        var lenSq = view.M21 * view.M21 + view.M22 * view.M22;
        if (lenSq < 1e-6f || !float.IsFinite(lenSq))
            return 0f;
        return MathF.Atan2(view.M21, view.M22);
    }

    public static BackdropFrameParams Build(
        BackdropSettings settings,
        uint width,
        uint height,
        float nearPlane,
        float farPlane,
        Vector2 depthScale,
        bool hasDepth,
        bool reversedZ,
        Matrix4x4 view,
        bool hasImage = false,
        int imageWidth = 0,
        int imageHeight = 0)
    {
        var s = settings.Sanitize();
        var w = Math.Max(1u, width);
        var h = Math.Max(1u, height);
        var safeNear = float.IsFinite(nearPlane) && nearPlane > 1e-4f ? nearPlane : 0.1f;
        var safeFar = float.IsFinite(farPlane) && farPlane > safeNear ? farPlane : 1000f;
        var dScale = new Vector2(
            float.IsFinite(depthScale.X) && depthScale.X > 0.01f ? Math.Clamp(depthScale.X, 0.05f, 1f) : 1f,
            float.IsFinite(depthScale.Y) && depthScale.Y > 0.01f ? Math.Clamp(depthScale.Y, 0.05f, 1f) : 1f);

        static Vector3 SrgbToLin(Vector3 c) => new(
            MathF.Pow(Math.Clamp(c.X, 0f, 1f), 2.2f),
            MathF.Pow(Math.Clamp(c.Y, 0f, 1f), 2.2f),
            MathF.Pow(Math.Clamp(c.Z, 0f, 1f), 2.2f));

        var roll = s.FollowCameraRoll ? ExtractCameraRoll(view) : 0f;
        var flags = BackdropFlags.None;
        if (reversedZ) flags |= BackdropFlags.ReversedZ;
        if (hasDepth) flags |= BackdropFlags.HasDepth;
        if (hasImage) flags |= BackdropFlags.HasImage;
        if (s.InvertMask) flags |= BackdropFlags.InvertMask;
        if (s.FollowCameraRoll) flags |= BackdropFlags.FollowRoll;

        return new BackdropFrameParams
        {
            ScreenSize = new Vector2(w, h),
            InvScreenSize = new Vector2(1f / w, 1f / h),
            DepthScale = dScale,
            NearPlane = safeNear,
            FarPlane = safeFar,
            CutoffMeters = s.CutoffMeters,
            FeatherMeters = s.FeatherMeters,
            Opacity = s.Enabled ? s.Opacity : 0f,
            Horizon = s.Horizon,
            TopColorLinear = SrgbToLin(s.TopColor),
            RadialAmount = s.RadialAmount,
            BottomColorLinear = SrgbToLin(s.BottomColor),
            SpillSuppression = s.SpillSuppression,
            ImageUvScale = ComputeImageUvScale(w, h, imageWidth, imageHeight, s.FitMode, s.ImageScale),
            ImagePan = s.ImagePan,
            RollSin = MathF.Sin(roll),
            RollCos = MathF.Cos(roll),
            ImageExposureGain = MathF.Pow(2f, s.ImageExposure),
            BgExposureGain = MathF.Pow(2f, s.BgExposure),
            BgSaturation = s.BgSaturation,
            BgTemperature = s.BgTemperature,
            BgTint = s.BgTint,
            Mode = (uint)s.Mode,
            Flags = (uint)flags,
            DebugView = (uint)s.DebugView,
        };
    }
}
