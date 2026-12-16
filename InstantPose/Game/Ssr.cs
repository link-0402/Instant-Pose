using System.Numerics;
using System.Runtime.InteropServices;

namespace InstantPose.Game;

internal enum SsrDebugView
{
    Final = 0,
    ReflectionOnly = 1,
    HitMask = 2,
}

[Flags]
internal enum SsrFlags : uint
{
    None = 0,
    ReversedZ = 1u << 0,
    HasDepth = 1u << 1,
    IsOrtho = 1u << 2,
    HasGBuffer = 1u << 3,
}

/// <summary>
/// Settings for Glossy &amp; Floor Screen-Space Reflections (Order 180) consuming FFXIV's captured G-Buffer normals &amp; material.
/// Pure C# compiled into both InstantPose and InstantPose.Tests.
/// </summary>
internal sealed record SsrSettings
{
    public static readonly SsrSettings Default = new();

    public bool Enabled { get; init; }
    public float Intensity { get; init; } = 0.75f;
    public float MaxRoughness { get; init; } = 0.55f;
    public float FloorBoost { get; init; } = 0.35f;
    public float MaxDistance { get; init; } = 16.0f;
    public float Thickness { get; init; } = 0.35f;
    public int Steps { get; init; } = 28;
    public float EdgeFade { get; init; } = 0.14f;
    public float FresnelBias { get; init; } = 0.06f;
    public SsrDebugView DebugView { get; init; } = SsrDebugView.Final;

    public SsrSettings Sanitize()
    {
        static float ClampF(float v, float min, float max, float fb) =>
            float.IsFinite(v) ? Math.Clamp(v, min, max) : fb;

        return this with
        {
            Intensity = ClampF(Intensity, 0f, 2.5f, 0.75f),
            MaxRoughness = ClampF(MaxRoughness, 0.05f, 1.0f, 0.55f),
            FloorBoost = ClampF(FloorBoost, 0f, 1.0f, 0.35f),
            MaxDistance = ClampF(MaxDistance, 2.0f, 80.0f, 16.0f),
            Thickness = ClampF(Thickness, 0.05f, 2.5f, 0.35f),
            Steps = Math.Clamp(Steps, 8, 64),
            EdgeFade = ClampF(EdgeFade, 0.02f, 0.45f, 0.14f),
            FresnelBias = ClampF(FresnelBias, 0f, 0.50f, 0.06f),
            DebugView = Enum.IsDefined(DebugView) ? DebugView : SsrDebugView.Final,
        };
    }
}

internal static class SsrPresets
{
    public static readonly string[] Names = ["Subtle Floor Sheen", "Polished Marble", "Wet Studio Mirror"];

    public static SsrSettings? Apply(SsrSettings current, string name) => name switch
    {
        "Subtle Floor Sheen" => current with
        {
            Intensity = 0.45f,
            MaxRoughness = 0.48f,
            FloorBoost = 0.30f,
            FresnelBias = 0.05f,
            Steps = 24,
        },
        "Polished Marble" => current with
        {
            Intensity = 0.85f,
            MaxRoughness = 0.65f,
            FloorBoost = 0.55f,
            FresnelBias = 0.10f,
            Steps = 32,
        },
        "Wet Studio Mirror" => current with
        {
            Intensity = 1.25f,
            MaxRoughness = 0.85f,
            FloorBoost = 0.85f,
            FresnelBias = 0.22f,
            Steps = 40,
        },
        _ => null,
    };
}

/// <summary>176-byte constant buffer matching HLSL <c>SsrConstants</c> (11 x float4).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct SsrFrameParams
{
    public Vector2 ScreenSize;
    public Vector2 InvScreenSize;

    public Vector2 HalfSize;
    public Vector2 InvHalfSize;

    public Vector2 DepthScale;
    public Vector2 GBufScale;

    public float InvProjX;
    public float InvProjY;
    public float ProjM11;
    public float ProjM22;

    public float NearPlane;
    public float FarPlane;
    public float Intensity;
    public float MaxRoughness;

    public float FloorBoost;
    public float MaxDistance;
    public float Thickness;
    public float EdgeFade;

    public Vector3 CamRight;
    public float FresnelBias;

    public Vector3 CamUp;
    public float Reserved0;

    public Vector3 CamForward;
    public float Reserved1;

    public uint Steps;
    public uint Flags;
    public uint DebugView;
    public float Reserved2;
}

internal static class SsrMath
{
    public static SsrFrameParams Build(
        SsrSettings settings,
        uint width,
        uint height,
        float nearPlane,
        float farPlane,
        Vector2 depthScale,
        Vector2 gbufScale,
        bool hasDepth,
        bool hasGBuffer,
        bool reversedZ,
        bool isOrtho,
        (Matrix4x4 View, Matrix4x4 Projection)? camera)
    {
        var s = settings.Sanitize();
        var w = Math.Max(1u, width);
        var h = Math.Max(1u, height);
        var hw = Math.Max(1u, w / 2u);
        var hh = Math.Max(1u, h / 2u);
        var safeNear = float.IsFinite(nearPlane) && nearPlane > 1e-4f ? nearPlane : 0.1f;
        var safeFar = float.IsFinite(farPlane) && farPlane > safeNear ? farPlane : 1000f;

        var camRight = Vector3.UnitX;
        var camUp = Vector3.UnitY;
        var camForward = -Vector3.UnitZ;
        var projM11 = 1.732f;
        var projM22 = projM11 * ((float)w / h);
        var invProjX = 1f / projM11;
        var invProjY = 1f / projM22;

        if (camera is { View: var v, Projection: var proj })
        {
            if (Matrix4x4.Invert(v, out var invV))
            {
                camRight = SafeNorm(new Vector3(invV.M11, invV.M12, invV.M13), Vector3.UnitX);
                camUp = SafeNorm(new Vector3(invV.M21, invV.M22, invV.M23), Vector3.UnitY);
                camForward = SafeNorm(new Vector3(-invV.M31, -invV.M32, -invV.M33), -Vector3.UnitZ);
            }
            if (float.IsFinite(proj.M11) && MathF.Abs(proj.M11) > 1e-4f)
            {
                projM11 = proj.M11;
                invProjX = 1f / proj.M11;
            }
            if (float.IsFinite(proj.M22) && MathF.Abs(proj.M22) > 1e-4f)
            {
                projM22 = proj.M22;
                invProjY = 1f / proj.M22;
            }
        }

        var flags = SsrFlags.None;
        if (reversedZ) flags |= SsrFlags.ReversedZ;
        if (hasDepth) flags |= SsrFlags.HasDepth;
        if (isOrtho) flags |= SsrFlags.IsOrtho;
        if (hasGBuffer) flags |= SsrFlags.HasGBuffer;

        return new SsrFrameParams
        {
            ScreenSize = new Vector2(w, h),
            InvScreenSize = new Vector2(1f / w, 1f / h),
            HalfSize = new Vector2(hw, hh),
            InvHalfSize = new Vector2(1f / hw, 1f / hh),
            DepthScale = ClampScale(depthScale),
            GBufScale = ClampScale(gbufScale),
            InvProjX = invProjX,
            InvProjY = invProjY,
            ProjM11 = projM11,
            ProjM22 = projM22,
            NearPlane = safeNear,
            FarPlane = safeFar,
            Intensity = s.Enabled ? s.Intensity : 0f,
            MaxRoughness = s.MaxRoughness,
            FloorBoost = s.FloorBoost,
            MaxDistance = s.MaxDistance,
            Thickness = s.Thickness,
            EdgeFade = s.EdgeFade,
            CamRight = camRight,
            FresnelBias = s.FresnelBias,
            CamUp = camUp,
            CamForward = camForward,
            Steps = (uint)s.Steps,
            Flags = (uint)flags,
            DebugView = (uint)s.DebugView,
        };
    }

    private static Vector2 ClampScale(Vector2 s) => new(
        float.IsFinite(s.X) && s.X > 0.01f ? Math.Clamp(s.X, 0.05f, 1f) : 1f,
        float.IsFinite(s.Y) && s.Y > 0.01f ? Math.Clamp(s.Y, 0.05f, 1f) : 1f);

    private static Vector3 SafeNorm(Vector3 v, Vector3 fallback)
    {
        var len = v.Length();
        return float.IsFinite(len) && len > 1e-5f ? v / len : fallback;
    }
}
