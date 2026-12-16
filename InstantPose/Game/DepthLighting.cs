using System.Numerics;
using System.Runtime.InteropServices;

namespace InstantPose.Game;

internal enum DepthLightDebugView
{
    Final = 0,
    NormalsOnly = 1,
    AOOnly = 2,
    RimOnly = 3,
}

[Flags]
internal enum DepthLightFlags : uint
{
    None = 0,
    ReversedZ = 1u << 0,
    HasDepth = 1u << 1,
    IsOrtho = 1u << 2,
    RimEnabled = 1u << 3,
    UseGBufferNormals = 1u << 4,
    UseHairGBuffer = 1u << 5,
    HasSolidDepth = 1u << 6,
}

/// <summary>
/// Settings for Depth-Reconstructed Contact Shadows (GTAO) and Silhouette Rim Lighting (Order 200).
/// Pure C# compiled into both InstantPose and InstantPose.Tests.
/// </summary>
internal sealed record DepthLightingSettings
{
    public static readonly DepthLightingSettings Default = new();

    public bool Enabled { get; init; }
    public float AoStrength { get; init; } = 0.65f;
    public float AoRadiusMeters { get; init; } = 0.55f;
    public float AoBias { get; init; } = 0.04f;
    public float AoPower { get; init; } = 1.40f;
    public float AoThickness { get; init; } = 0.50f;
    public int Directions { get; init; } = 3;
    public int Steps { get; init; } = 4;
    public float BilateralSharpness { get; init; } = 18.0f;

    public bool RimEnabled { get; init; }
    public float RimIntensity { get; init; } = 0.85f;
    public float RimPower { get; init; } = 3.2f;
    public Vector3 RimColor { get; init; } = new(0.82f, 0.90f, 1.0f);
    public float RimAngleDegrees { get; init; } = 315.0f;
    public float RimElevationDegrees { get; init; } = 20.0f;
    public float RimMaxDistance { get; init; } = 25.0f;
    public bool RimLinkBrightestLight { get; init; }

    public DepthLightDebugView DebugView { get; init; } = DepthLightDebugView.Final;

    public DepthLightingSettings Sanitize()
    {
        static float ClampF(float v, float min, float max, float fallback) =>
            float.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;

        static Vector3 ClampColor(Vector3 c, Vector3 fallback) => new(
            ClampF(c.X, 0f, 1f, fallback.X),
            ClampF(c.Y, 0f, 1f, fallback.Y),
            ClampF(c.Z, 0f, 1f, fallback.Z));

        var dbg = Enum.IsDefined(DebugView) ? DebugView : DepthLightDebugView.Final;
        return this with
        {
            AoStrength = ClampF(AoStrength, 0f, 2.0f, 0.65f),
            AoRadiusMeters = ClampF(AoRadiusMeters, 0.10f, 2.5f, 0.55f),
            AoBias = ClampF(AoBias, 0f, 0.25f, 0.04f),
            AoPower = ClampF(AoPower, 0.5f, 4.0f, 1.40f),
            AoThickness = ClampF(AoThickness, 0.10f, 3.0f, 0.50f),
            Directions = Math.Clamp(Directions, 2, 4),
            Steps = Math.Clamp(Steps, 2, 6),
            BilateralSharpness = ClampF(BilateralSharpness, 1f, 60f, 18.0f),
            RimIntensity = ClampF(RimIntensity, 0f, 4.0f, 0.85f),
            RimPower = ClampF(RimPower, 1.0f, 8.0f, 3.2f),
            RimColor = ClampColor(RimColor, Default.RimColor),
            RimAngleDegrees = float.IsFinite(RimAngleDegrees) ? ((RimAngleDegrees % 360f) + 360f) % 360f : 315f,
            RimElevationDegrees = ClampF(RimElevationDegrees, -60f, 80f, 20f),
            RimMaxDistance = ClampF(RimMaxDistance, 1f, 200f, 25f),
            DebugView = dbg,
        };
    }
}

/// <summary>Contact shadow and silhouette rim presets.</summary>
internal static class DepthLightingPresets
{
    public static readonly string[] Names = ["Subtle Grounding", "Studio Contact AO", "Editorial Rim", "Dramatic Backlight"];

    public static DepthLightingSettings? Apply(DepthLightingSettings current, string name) => name switch
    {
        "Subtle Grounding" => current with
        {
            AoStrength = 0.50f,
            AoRadiusMeters = 0.45f,
            AoPower = 1.30f,
            RimEnabled = false,
        },
        "Studio Contact AO" => current with
        {
            AoStrength = 0.90f,
            AoRadiusMeters = 0.65f,
            AoPower = 1.65f,
            AoThickness = 0.60f,
            Directions = 4,
            Steps = 5,
            RimEnabled = false,
        },
        "Editorial Rim" => current with
        {
            AoStrength = 0.55f,
            AoRadiusMeters = 0.50f,
            RimEnabled = true,
            RimIntensity = 0.95f,
            RimPower = 3.4f,
            RimColor = new Vector3(0.84f, 0.92f, 1.0f),
        },
        "Dramatic Backlight" => current with
        {
            AoStrength = 0.75f,
            AoRadiusMeters = 0.60f,
            RimEnabled = true,
            RimIntensity = 1.85f,
            RimPower = 2.6f,
            RimColor = new Vector3(1.0f, 0.82f, 0.62f),
        },
        _ => null,
    };
}

/// <summary>192-byte constant buffer matching HLSL <c>DepthLightingConstants</c> (12 x float4).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct DepthLightingFrameParams
{
    public Vector2 ScreenSize;
    public Vector2 InvScreenSize;

    public Vector2 HalfSize;
    public Vector2 InvHalfSize;

    public Vector2 DepthScale;
    public float InvProjX;
    public float InvProjY;

    public float NearPlane;
    public float FarPlane;
    public float ProjM11;
    public float BilateralSharpness;

    public float AoStrength;
    public float AoRadiusMeters;
    public float AoBias;
    public float AoPower;

    public float AoThickness;
    public float RimIntensity;
    public float RimPower;
    public float RimMaxDistance;

    public Vector3 RimColorLin;
    public float ReservedF;

    public Vector3 RimDirView;
    public float ReservedF2;

    public uint Directions;
    public uint Steps;
    public uint Flags;
    public uint DebugView;

    public Vector3 CamRight;
    public float GBufScaleX;

    public Vector3 CamUp;
    public float GBufScaleY;

    public Vector3 CamForward;
    public float ReservedF3;
}

internal static class DepthLightingMath
{
    public static Vector3 AngleToViewDirection(float azimuthDeg, float elevDeg)
    {
        var az = azimuthDeg * (MathF.PI / 180f);
        var el = elevDeg * (MathF.PI / 180f);
        var cEl = MathF.Cos(el);
        // 0 deg = above/front-left-top in view space so Fresnel rim catches edges cleanly
        return Vector3.Normalize(new Vector3(MathF.Sin(az) * cEl, MathF.Sin(el), MathF.Cos(az) * cEl * 0.45f));
    }

    public static DepthLightingFrameParams Build(
        DepthLightingSettings settings,
        uint width,
        uint height,
        float nearPlane,
        float farPlane,
        Vector2 depthScale,
        bool hasDepth,
        bool reversedZ,
        bool isOrtho,
        (Matrix4x4 View, Matrix4x4 Projection)? camera,
        FogLightInput? brightestLight = null)
    {
        var s = settings.Sanitize();
        var w = Math.Max(1u, width);
        var h = Math.Max(1u, height);
        var hw = Math.Max(1u, w / 2u);
        var hh = Math.Max(1u, h / 2u);
        var safeNear = float.IsFinite(nearPlane) && nearPlane > 1e-4f ? nearPlane : 0.1f;
        var safeFar = float.IsFinite(farPlane) && farPlane > safeNear ? farPlane : 1000f;
        var dScale = new Vector2(
            float.IsFinite(depthScale.X) && depthScale.X > 0.01f ? Math.Clamp(depthScale.X, 0.05f, 1f) : 1f,
            float.IsFinite(depthScale.Y) && depthScale.Y > 0.01f ? Math.Clamp(depthScale.Y, 0.05f, 1f) : 1f);

        var projM11 = 1.732f;
        var invProjX = 1f / projM11;
        var invProjY = 1f / (projM11 * ((float)w / h));
        if (camera is { Projection: var proj })
        {
            if (float.IsFinite(proj.M11) && MathF.Abs(proj.M11) > 1e-4f)
            {
                projM11 = proj.M11;
                invProjX = 1f / proj.M11;
            }
            if (float.IsFinite(proj.M22) && MathF.Abs(proj.M22) > 1e-4f)
                invProjY = 1f / proj.M22;
        }

        static Vector3 SrgbToLin(Vector3 c) => new(
            MathF.Pow(Math.Clamp(c.X, 0f, 1f), 2.2f),
            MathF.Pow(Math.Clamp(c.Y, 0f, 1f), 2.2f),
            MathF.Pow(Math.Clamp(c.Z, 0f, 1f), 2.2f));

        var rimDirView = AngleToViewDirection(s.RimAngleDegrees, s.RimElevationDegrees);
        var rimColorLin = SrgbToLin(s.RimColor);
        if (s.RimLinkBrightestLight && brightestLight is { } bl && camera is { View: var v })
        {
            var camPos = GameCameraPos(v);
            var worldDir = bl.Position - camPos;
            var viewDir = Vector3.TransformNormal(worldDir, v);
            var len = viewDir.Length();
            if (float.IsFinite(len) && len > 1e-4f)
                rimDirView = viewDir / len;
            rimColorLin = SrgbToLin(bl.Color) * 0.7f + rimColorLin * 0.3f;
        }

        var flags = DepthLightFlags.None;
        if (reversedZ) flags |= DepthLightFlags.ReversedZ;
        if (hasDepth) flags |= DepthLightFlags.HasDepth;
        if (isOrtho) flags |= DepthLightFlags.IsOrtho;
        if (s.RimEnabled && s.RimIntensity > 0f) flags |= DepthLightFlags.RimEnabled;

        var camRight = Vector3.UnitX;
        var camUp = Vector3.UnitY;
        var camForward = -Vector3.UnitZ;
        if (camera is { View: var cv } && Matrix4x4.Invert(cv, out var invCam))
        {
            camRight = SafeNorm(new Vector3(invCam.M11, invCam.M12, invCam.M13), Vector3.UnitX);
            camUp = SafeNorm(new Vector3(invCam.M21, invCam.M22, invCam.M23), Vector3.UnitY);
            camForward = SafeNorm(new Vector3(-invCam.M31, -invCam.M32, -invCam.M33), -Vector3.UnitZ);
        }

        return new DepthLightingFrameParams
        {
            ScreenSize = new Vector2(w, h),
            InvScreenSize = new Vector2(1f / w, 1f / h),
            HalfSize = new Vector2(hw, hh),
            InvHalfSize = new Vector2(1f / hw, 1f / hh),
            DepthScale = dScale,
            InvProjX = invProjX,
            InvProjY = invProjY,
            NearPlane = safeNear,
            FarPlane = safeFar,
            ProjM11 = projM11,
            BilateralSharpness = s.BilateralSharpness,
            AoStrength = s.Enabled ? s.AoStrength : 0f,
            AoRadiusMeters = s.AoRadiusMeters,
            AoBias = s.AoBias,
            AoPower = s.AoPower,
            AoThickness = s.AoThickness,
            RimIntensity = s.Enabled && s.RimEnabled ? s.RimIntensity : 0f,
            RimPower = s.RimPower,
            RimMaxDistance = s.RimMaxDistance,
            RimColorLin = rimColorLin,
            RimDirView = rimDirView,
            Directions = (uint)s.Directions,
            Steps = (uint)s.Steps,
            Flags = (uint)flags,
            DebugView = (uint)s.DebugView,
            CamRight = camRight,
            GBufScaleX = 1f,
            CamUp = camUp,
            GBufScaleY = 1f,
            CamForward = camForward,
            ReservedF2 = 1f,
            ReservedF3 = 1f,
        };
    }

    private static Vector3 SafeNorm(Vector3 v, Vector3 fallback)
    {
        var len = v.Length();
        return float.IsFinite(len) && len > 1e-5f ? v / len : fallback;
    }

    private static Vector3 GameCameraPos(Matrix4x4 view) =>
        Matrix4x4.Invert(view, out var inv) ? inv.Translation : Vector3.Zero;
}
