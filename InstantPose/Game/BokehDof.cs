using System.Numerics;
using System.Runtime.InteropServices;

namespace InstantPose.Game;

internal enum DofFocusMode
{
    TargetEyeAF = 0,
    WorldSpot = 1,
    ScreenPoint = 2,
    Manual = 3,
}

internal enum DofSensorPreset
{
    FullFrame = 0,
    MediumFormat = 1,
    ApsC = 2,
}

internal enum DofDebugView
{
    Final = 0,
    FocusPeaking = 1,
    CoCHeatmap = 2,
}

[Flags]
internal enum DofFlags : uint
{
    None = 0,
    ReversedZ = 1u << 0,
    HasDepth = 1u << 1,
    ScreenFocus = 1u << 2,
}

/// <summary>
/// Physical thin-lens Bokeh Depth of Field settings with instant bone-locked Eye-AF support.
/// </summary>
internal sealed record DofSettings
{
    public static readonly DofSettings Default = new();

    public bool Enabled { get; init; }
    public DofFocusMode FocusMode { get; init; } = DofFocusMode.TargetEyeAF;
    public int? TargetActorIndex { get; init; }
    public Vector3 WorldPos { get; init; } = Vector3.Zero;
    public bool HasWorldPos { get; init; }
    public Vector2 ScreenPos { get; init; } = new(0.50f, 0.50f);
    public float ManualDistance { get; init; } = 3.0f;
    public float FocusOffset { get; init; }
    public float FocusSmoothing { get; init; } = 0.12f;

    public DofSensorPreset Sensor { get; init; } = DofSensorPreset.FullFrame;
    public float Aperture { get; init; } = 2.0f;
    public float MaxBlurRadius { get; init; } = 24.0f;
    public int ApertureBlades { get; init; } = 0;
    public float BladeCurvature { get; init; } = 0.25f;
    public float AnamorphicRatio { get; init; } = 1.0f;
    public float HighlightBoost { get; init; } = 1.25f;
    public float HighlightThreshold { get; init; } = 0.75f;
    public float NearScale { get; init; } = 1.0f;
    public float FarScale { get; init; } = 1.0f;
    public float FocusDeadZone { get; init; } = 0.04f;
    public DofDebugView DebugView { get; init; } = DofDebugView.Final;

    public DofSettings Sanitize()
    {
        static float ClampF(float v, float min, float max, float fallback) =>
            float.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;

        var mode = Enum.IsDefined(FocusMode) ? FocusMode : DofFocusMode.TargetEyeAF;
        var sensor = Enum.IsDefined(Sensor) ? Sensor : DofSensorPreset.FullFrame;
        var debug = Enum.IsDefined(DebugView) ? DebugView : DofDebugView.Final;
        var worldOk = float.IsFinite(WorldPos.X) && float.IsFinite(WorldPos.Y) && float.IsFinite(WorldPos.Z);
        var blades = ApertureBlades <= 0 ? 0 : Math.Clamp(ApertureBlades, 5, 9);

        return this with
        {
            FocusMode = mode,
            WorldPos = worldOk ? WorldPos : Vector3.Zero,
            HasWorldPos = HasWorldPos && worldOk,
            ScreenPos = new Vector2(ClampF(ScreenPos.X, 0f, 1f, 0.50f), ClampF(ScreenPos.Y, 0f, 1f, 0.50f)),
            ManualDistance = ClampF(ManualDistance, 0.10f, 500f, 3.0f),
            FocusOffset = ClampF(FocusOffset, -10f, 10f, 0f),
            FocusSmoothing = ClampF(FocusSmoothing, 0f, 1f, 0.12f),
            Sensor = sensor,
            Aperture = ClampF(Aperture, 1.0f, 16.0f, 2.0f),
            MaxBlurRadius = ClampF(MaxBlurRadius, 4.0f, 48.0f, 24.0f),
            ApertureBlades = blades,
            BladeCurvature = ClampF(BladeCurvature, 0f, 1f, 0.25f),
            AnamorphicRatio = ClampF(AnamorphicRatio, 1.0f, 2.0f, 1.0f),
            HighlightBoost = ClampF(HighlightBoost, 0f, 5f, 1.25f),
            HighlightThreshold = ClampF(HighlightThreshold, 0.10f, 2.0f, 0.75f),
            NearScale = ClampF(NearScale, 0f, 2.0f, 1.0f),
            FarScale = ClampF(FarScale, 0f, 2.0f, 1.0f),
            FocusDeadZone = ClampF(FocusDeadZone, 0f, 0.5f, 0.04f),
            DebugView = debug,
        };
    }
}

/// <summary>Optical presets preserving the user's focus mode, target, and placement.</summary>
internal static class DofPresets
{
    public static readonly string[] Names = ["85mm f/1.4 Portrait", "50mm f/2.0 Cinema", "35mm f/2.8 Environmental", "Dreamy Anamorphic"];

    public static DofSettings? Apply(DofSettings current, string name) => name switch
    {
        "85mm f/1.4 Portrait" => current with
        {
            Sensor = DofSensorPreset.FullFrame,
            Aperture = 1.4f,
            MaxBlurRadius = 28f,
            ApertureBlades = 8,
            BladeCurvature = 0.45f,
            AnamorphicRatio = 1.0f,
            HighlightBoost = 1.40f,
            HighlightThreshold = 0.70f,
            NearScale = 1.0f,
            FarScale = 1.15f,
            FocusDeadZone = 0.03f,
        },
        "50mm f/2.0 Cinema" => current with
        {
            Sensor = DofSensorPreset.FullFrame,
            Aperture = 2.0f,
            MaxBlurRadius = 22f,
            ApertureBlades = 6,
            BladeCurvature = 0.25f,
            AnamorphicRatio = 1.0f,
            HighlightBoost = 1.15f,
            HighlightThreshold = 0.78f,
            NearScale = 1.0f,
            FarScale = 1.0f,
            FocusDeadZone = 0.04f,
        },
        "35mm f/2.8 Environmental" => current with
        {
            Sensor = DofSensorPreset.FullFrame,
            Aperture = 2.8f,
            MaxBlurRadius = 16f,
            ApertureBlades = 7,
            BladeCurvature = 0.30f,
            AnamorphicRatio = 1.0f,
            HighlightBoost = 0.90f,
            HighlightThreshold = 0.80f,
            NearScale = 0.85f,
            FarScale = 0.90f,
            FocusDeadZone = 0.06f,
        },
        "Dreamy Anamorphic" => current with
        {
            Sensor = DofSensorPreset.MediumFormat,
            Aperture = 1.4f,
            MaxBlurRadius = 32f,
            ApertureBlades = 0,
            BladeCurvature = 0.50f,
            AnamorphicRatio = 1.75f,
            HighlightBoost = 2.10f,
            HighlightThreshold = 0.60f,
            NearScale = 1.15f,
            FarScale = 1.25f,
            FocusDeadZone = 0.04f,
        },
        _ => null,
    };
}

/// <summary>128-byte GPU constant buffer matching HLSL <c>cbuffer DofConstants : register(b0)</c> (8 x 16-byte rows).</summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal struct DofFrameParams
{
    public float FocusDistMeters;
    public float FocalLengthMm;
    public float Aperture;
    public float SensorWidthMm;

    public float MaxBlurPx;
    public float NearScale;
    public float FarScale;
    public float DeadZoneMeters;

    public float HighlightBoost;
    public float HighlightThreshold;
    public float AnamorphicRatio;
    public float BladeCurvature;

    public float ScreenFocusX;
    public float ScreenFocusY;
    public float DepthScaleX;
    public float DepthScaleY;

    public float NearPlane;
    public float AspectRatio;
    public float InvWidth;
    public float InvHeight;

    public float FarPlane;
    public float ResScale;
    public float CocScale;
    public float ReservedF;

    public uint ApertureBlades;
    public uint DebugView;
    public uint Flags;
    public uint Reserved0;

    public uint Pad0;
    public uint Pad1;
    public uint Pad2;
    public uint Pad3;
}

internal static class DofMath
{
    public static float SensorWidthMm(DofSensorPreset preset) => preset switch
    {
        DofSensorPreset.MediumFormat => 53.7f,
        DofSensorPreset.ApsC => 23.5f,
        _ => 36.0f,
    };

    public static float FocalLengthFromProjection(Matrix4x4 proj, float sensorWidthMm)
    {
        if (!float.IsFinite(proj.M11) || MathF.Abs(proj.M11) < 1e-4f || !float.IsFinite(sensorWidthMm) || sensorWidthMm <= 1f)
            return 50f;
        return Math.Clamp(0.5f * sensorWidthMm * MathF.Abs(proj.M11), 12f, 300f);
    }

    public static float? ViewDistance(Vector3 worldPos, Matrix4x4 view)
    {
        if (!float.IsFinite(worldPos.X) || !float.IsFinite(worldPos.Y) || !float.IsFinite(worldPos.Z))
            return null;
        var viewPos = Vector3.Transform(worldPos, view);
        var dist = -viewPos.Z;
        return float.IsFinite(dist) && dist > 0.05f ? dist : null;
    }

    public static float SmoothDistance(float current, float target, float dt, float smoothing)
    {
        if (!float.IsFinite(target) || target <= 0.05f)
            return current > 0.05f ? current : 3.0f;
        if (!float.IsFinite(current) || current <= 0.05f || smoothing <= 1e-3f || dt <= 0f)
            return target;
        var rate = 1f - MathF.Exp(-dt / Math.Clamp(smoothing * 0.6f, 0.005f, 1.5f));
        return current + (target - current) * Math.Clamp(rate, 0f, 1f);
    }

    public static float ComputeSignedCoCPx(
        float depthMeters,
        float focusMeters,
        float focalMm,
        float aperture,
        float sensorWidthMm,
        float maxBlurPx,
        float resScale,
        float nearScale,
        float farScale,
        float deadZoneMeters)
    {
        if (maxBlurPx <= 0f || depthMeters <= 0.05f || focusMeters <= 0.05f)
            return 0f;

        var delta = depthMeters - focusMeters;
        var absDelta = MathF.Abs(delta);
        if (absDelta <= deadZoneMeters)
            return 0f;

        var effDepth = delta > 0f ? focusMeters + (absDelta - deadZoneMeters) : MathF.Max(0.05f, focusMeters - (absDelta - deadZoneMeters));
        var focalM = focalMm * 0.001f;
        var pupilM = focalM / Math.Max(0.5f, aperture);
        var denom = effDepth * MathF.Max(0.02f, focusMeters - focalM);
        var cocMm = (pupilM * focalM * (effDepth - focusMeters) / denom) * 1000f;
        var scale = delta < 0f ? nearScale : farScale;
        var cocPx = cocMm * resScale * scale;
        return Math.Clamp(cocPx, -maxBlurPx, maxBlurPx);
    }

    public static DofFrameParams Build(
        DofSettings settings,
        uint width,
        uint height,
        float nearPlane,
        float farPlane,
        Vector2 depthScale,
        bool hasDepth,
        bool reversedZ,
        bool isOrtho,
        (Matrix4x4 View, Matrix4x4 Projection)? camera,
        float resolvedFocusMeters)
    {
        var s = settings.Sanitize();
        var w = Math.Max(1u, width);
        var h = Math.Max(1u, height);
        var sensorMm = SensorWidthMm(s.Sensor);
        var focalMm = camera is { Projection: var proj } ? FocalLengthFromProjection(proj, sensorMm) : 50f;
        var safeNear = float.IsFinite(nearPlane) && nearPlane > 1e-4f ? nearPlane : 0.1f;
        var safeFar = float.IsFinite(farPlane) && farPlane > safeNear ? farPlane : 1000f;
        var scale = new Vector2(
            float.IsFinite(depthScale.X) && depthScale.X > 0.01f ? Math.Clamp(depthScale.X, 0.05f, 1f) : 1f,
            float.IsFinite(depthScale.Y) && depthScale.Y > 0.01f ? Math.Clamp(depthScale.Y, 0.05f, 1f) : 1f);

        var active = s.Enabled && hasDepth && !isOrtho;
        var focusDist = Math.Clamp(float.IsFinite(resolvedFocusMeters) ? resolvedFocusMeters : s.ManualDistance, 0.10f, 500f);

        var flags = DofFlags.None;
        if (reversedZ) flags |= DofFlags.ReversedZ;
        if (hasDepth) flags |= DofFlags.HasDepth;
        if (s.FocusMode == DofFocusMode.ScreenPoint) flags |= DofFlags.ScreenFocus;

        return new DofFrameParams
        {
            FocusDistMeters = focusDist,
            FocalLengthMm = focalMm,
            Aperture = s.Aperture,
            SensorWidthMm = sensorMm,

            MaxBlurPx = active ? s.MaxBlurRadius : 0f,
            NearScale = s.NearScale,
            FarScale = s.FarScale,
            DeadZoneMeters = s.FocusDeadZone,

            HighlightBoost = s.HighlightBoost,
            HighlightThreshold = s.HighlightThreshold,
            AnamorphicRatio = s.AnamorphicRatio,
            BladeCurvature = s.BladeCurvature,

            ScreenFocusX = s.ScreenPos.X,
            ScreenFocusY = s.ScreenPos.Y,
            DepthScaleX = scale.X,
            DepthScaleY = scale.Y,

            NearPlane = safeNear,
            AspectRatio = (float)w / h,
            InvWidth = 1f / w,
            InvHeight = 1f / h,

            FarPlane = safeFar,
            ResScale = w / sensorMm,
            CocScale = 1f,
            ReservedF = 0f,

            ApertureBlades = (uint)s.ApertureBlades,
            DebugView = (uint)s.DebugView,
            Flags = (uint)flags,
            Reserved0 = 0u,
        };
    }
}
