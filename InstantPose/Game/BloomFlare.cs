using System.Numerics;
using System.Runtime.InteropServices;

namespace InstantPose.Game;

internal enum BloomDebugView
{
    Final = 0,
    BloomOnly = 1,
}

[Flags]
internal enum BloomFlags : uint
{
    None = 0,
    ReversedZ = 1u << 0,
    HasDepth = 1u << 1,
    EnableFlares = 1u << 2,
    EnableGhosts = 1u << 3,
}

/// <summary>
/// Settings for 6-mip Dual-Filter Bloom, 35mm Halation, Pro-Mist Diffusion, and Depth-Occluded Light-Linked Anamorphic Flares.
/// Pure C# compiled into both InstantPose and InstantPose.Tests.
/// </summary>
internal sealed record BloomFlareSettings
{
    public static readonly BloomFlareSettings Default = new();

    public bool Enabled { get; init; }
    public float Intensity { get; init; } = 0.45f;
    public float Threshold { get; init; } = 0.85f;
    public float SoftKnee { get; init; } = 0.45f;
    public float Radius { get; init; } = 1.0f;
    public float Halation { get; init; } = 0.25f;
    public float ProMist { get; init; } = 0.15f;

    public bool EnableFlares { get; init; } = true;
    public float FlareIntensity { get; init; } = 0.55f;
    public float FlareLength { get; init; } = 0.45f;
    public float FlareThickness { get; init; } = 0.014f;
    public float FlareAngleDegrees { get; init; }
    public float FlareGhosts { get; init; } = 0.30f;
    public Vector3 FlareTint { get; init; } = new(0.72f, 0.86f, 1.0f);
    public bool FlareUseLightColor { get; init; } = true;
    public float FlareOcclusionTolerance { get; init; } = 0.20f;

    public BloomDebugView DebugView { get; init; } = BloomDebugView.Final;

    public BloomFlareSettings Sanitize()
    {
        static float ClampF(float v, float min, float max, float fallback) =>
            float.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;

        static Vector3 ClampColor(Vector3 c, Vector3 fallback) => new(
            ClampF(c.X, 0f, 1f, fallback.X),
            ClampF(c.Y, 0f, 1f, fallback.Y),
            ClampF(c.Z, 0f, 1f, fallback.Z));

        var dbg = Enum.IsDefined(DebugView) ? DebugView : BloomDebugView.Final;
        return this with
        {
            Intensity = ClampF(Intensity, 0f, 3f, 0.45f),
            Threshold = ClampF(Threshold, 0f, 4f, 0.85f),
            SoftKnee = ClampF(SoftKnee, 0.05f, 1f, 0.45f),
            Radius = ClampF(Radius, 0.25f, 2.5f, 1.0f),
            Halation = ClampF(Halation, 0f, 2f, 0.25f),
            ProMist = ClampF(ProMist, 0f, 1f, 0.15f),
            FlareIntensity = ClampF(FlareIntensity, 0f, 3f, 0.55f),
            FlareLength = ClampF(FlareLength, 0.05f, 1.5f, 0.45f),
            FlareThickness = ClampF(FlareThickness, 0.003f, 0.08f, 0.014f),
            FlareAngleDegrees = ClampF(FlareAngleDegrees, -90f, 90f, 0f),
            FlareGhosts = ClampF(FlareGhosts, 0f, 2f, 0.30f),
            FlareTint = ClampColor(FlareTint, Default.FlareTint),
            FlareOcclusionTolerance = ClampF(FlareOcclusionTolerance, 0.02f, 2.0f, 0.20f),
            DebugView = dbg,
        };
    }
}

/// <summary>Optical bloom and anamorphic flare presets.</summary>
internal static class BloomFlarePresets
{
    public static readonly string[] Names = ["Subtle Pro-Mist 1/4", "Clean Editorial", "35mm Halation", "Sci-Fi Anamorphic"];

    public static BloomFlareSettings? Apply(BloomFlareSettings current, string name) => name switch
    {
        "Subtle Pro-Mist 1/4" => current with
        {
            Intensity = 0.38f,
            Threshold = 0.72f,
            SoftKnee = 0.65f,
            Radius = 1.25f,
            Halation = 0.12f,
            ProMist = 0.40f,
            EnableFlares = false,
            FlareIntensity = 0f,
        },
        "Clean Editorial" => current with
        {
            Intensity = 0.32f,
            Threshold = 0.88f,
            SoftKnee = 0.40f,
            Radius = 0.90f,
            Halation = 0.08f,
            ProMist = 0.12f,
            EnableFlares = true,
            FlareIntensity = 0.30f,
            FlareLength = 0.30f,
            FlareGhosts = 0.10f,
        },
        "35mm Halation" => current with
        {
            Intensity = 0.50f,
            Threshold = 0.78f,
            SoftKnee = 0.50f,
            Radius = 1.15f,
            Halation = 0.85f,
            ProMist = 0.25f,
            EnableFlares = true,
            FlareIntensity = 0.35f,
            FlareGhosts = 0.25f,
        },
        "Sci-Fi Anamorphic" => current with
        {
            Intensity = 0.62f,
            Threshold = 0.75f,
            SoftKnee = 0.45f,
            Radius = 1.10f,
            Halation = 0.20f,
            ProMist = 0.15f,
            EnableFlares = true,
            FlareIntensity = 1.25f,
            FlareLength = 0.85f,
            FlareThickness = 0.012f,
            FlareGhosts = 0.55f,
            FlareTint = new Vector3(0.55f, 0.80f, 1.0f),
        },
        _ => null,
    };
}

/// <summary>256-byte constant buffer matching HLSL <c>BloomConstants</c> (16 x float4).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct BloomFlareFrameParams
{
    public Vector2 ScreenSize;
    public Vector2 InvScreenSize;

    public Vector2 MipTexelSize;
    public Vector2 DepthScale;

    public float NearPlane;
    public float FarPlane;
    public float Threshold;
    public float SoftKnee;

    public float Intensity;
    public float Radius;
    public float Halation;
    public float ProMist;

    public float FlareIntensity;
    public float FlareLength;
    public float FlareThickness;
    public float FlareGhosts;

    public Vector3 FlareTintLin;
    public float FlareOcclusionTol;

    public float FlareCos;
    public float FlareSin;
    public float AspectRatio;
    public float ReservedF;

    public Vector4 FlarePosDepthFade0;
    public Vector4 FlarePosDepthFade1;
    public Vector4 FlarePosDepthFade2;
    public Vector4 FlarePosDepthFade3;

    public Vector4 FlareColorInt0;
    public Vector4 FlareColorInt1;
    public Vector4 FlareColorInt2;
    public Vector4 FlareColorInt3;

    public uint Flags;
    public uint FlareCount;
    public uint DebugView;
    public uint Reserved;
}

internal static class BloomFlareMath
{
    public static BloomFlareFrameParams Build(
        BloomFlareSettings settings,
        uint width,
        uint height,
        float nearPlane,
        float farPlane,
        Vector2 depthScale,
        bool hasDepth,
        bool reversedZ,
        (Matrix4x4 View, Matrix4x4 Projection)? camera,
        IReadOnlyList<FogLightInput>? lights = null)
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

        var tintLin = SrgbToLin(s.FlareTint);

        Span<Vector4> posDepths = stackalloc Vector4[4];
        Span<Vector4> colInts = stackalloc Vector4[4];
        uint flareCount = 0;

        if (s.Enabled && s.EnableFlares && s.FlareIntensity > 0f && camera is { View: var v, Projection: var p } && lights is { Count: > 0 })
        {
            var projected = new List<(Vector4 PosDepth, Vector4 ColorInt, float Score)>();
            foreach (var l in lights)
            {
                if (l.Intensity <= 1e-3f)
                    continue;
                var proj = GodRayMath.ProjectWorld(l.Position, v, p, autoFadeOffScreen: true);
                if (!proj.Visible || proj.Fade <= 1e-3f)
                    continue;
                var linearDepthMeters = proj.LinearDepth * 1000f; // ProjectWorld normalizes by 1000m
                var baseCol = s.FlareUseLightColor ? SrgbToLin(l.Color) * 0.65f + tintLin * 0.35f : tintLin;
                var score = l.Intensity * proj.Fade;
                projected.Add((
                    new Vector4(proj.Uv.X, proj.Uv.Y, linearDepthMeters, proj.Fade),
                    new Vector4(baseCol, Math.Clamp(l.Intensity, 0f, 8f)),
                    score));
            }

            foreach (var item in projected.OrderByDescending(x => x.Score).Take(4))
            {
                posDepths[(int)flareCount] = item.PosDepth;
                colInts[(int)flareCount] = item.ColorInt;
                flareCount++;
            }
        }

        var flags = BloomFlags.None;
        if (reversedZ) flags |= BloomFlags.ReversedZ;
        if (hasDepth) flags |= BloomFlags.HasDepth;
        if (s.EnableFlares && flareCount > 0) flags |= BloomFlags.EnableFlares;
        if (s.EnableFlares && flareCount > 0 && s.FlareGhosts > 1e-3f) flags |= BloomFlags.EnableGhosts;

        var rad = s.FlareAngleDegrees * (MathF.PI / 180f);
        return new BloomFlareFrameParams
        {
            ScreenSize = new Vector2(w, h),
            InvScreenSize = new Vector2(1f / w, 1f / h),
            MipTexelSize = new Vector2(1f / w, 1f / h),
            DepthScale = dScale,
            NearPlane = safeNear,
            FarPlane = safeFar,
            Threshold = s.Threshold,
            SoftKnee = s.SoftKnee,
            Intensity = s.Enabled ? s.Intensity : 0f,
            Radius = s.Radius,
            Halation = s.Halation,
            ProMist = s.ProMist,
            FlareIntensity = s.Enabled && s.EnableFlares ? s.FlareIntensity : 0f,
            FlareLength = s.FlareLength,
            FlareThickness = s.FlareThickness,
            FlareGhosts = s.FlareGhosts,
            FlareTintLin = tintLin,
            FlareOcclusionTol = s.FlareOcclusionTolerance,
            FlareCos = MathF.Cos(rad),
            FlareSin = MathF.Sin(rad),
            AspectRatio = (float)w / h,
            FlarePosDepthFade0 = posDepths[0],
            FlarePosDepthFade1 = posDepths[1],
            FlarePosDepthFade2 = posDepths[2],
            FlarePosDepthFade3 = posDepths[3],
            FlareColorInt0 = colInts[0],
            FlareColorInt1 = colInts[1],
            FlareColorInt2 = colInts[2],
            FlareColorInt3 = colInts[3],
            Flags = (uint)flags,
            FlareCount = flareCount,
            DebugView = (uint)s.DebugView,
        };
    }
}
