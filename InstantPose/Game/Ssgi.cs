using System.Numerics;
using System.Runtime.InteropServices;

namespace InstantPose.Game;

internal enum SsgiDebugView
{
    Final = 0,
    BounceOnly = 1,
    RawBounce = 2,
}

[Flags]
internal enum SsgiFlags : uint
{
    None = 0,
    ReversedZ = 1u << 0,
    HasDepth = 1u << 1,
    IsOrtho = 1u << 2,
    HasGBuffer = 1u << 3,
}

/// <summary>
/// Settings for Screen-Space Global Illumination (Order 150) consuming FFXIV's captured G-Buffer normals &amp; albedo.
/// Pure C# compiled into both InstantPose and InstantPose.Tests.
/// </summary>
internal sealed record SsgiSettings
{
    public static readonly SsgiSettings Default = new();

    public bool Enabled { get; init; }
    public float Intensity { get; init; } = 0.85f;
    public float RadiusMeters { get; init; } = 1.65f;
    public float ThicknessMeters { get; init; } = 0.45f;
    public int Directions { get; init; } = 6;
    public int Steps { get; init; } = 4;
    public float Saturation { get; init; } = 1.25f;
    public float BilateralSharpness { get; init; } = 18.0f;
    public float MaxLuma { get; init; } = 3.5f;
    public SsgiDebugView DebugView { get; init; } = SsgiDebugView.Final;

    public SsgiSettings Sanitize()
    {
        static float ClampF(float v, float min, float max, float fb) =>
            float.IsFinite(v) ? Math.Clamp(v, min, max) : fb;

        return this with
        {
            Intensity = ClampF(Intensity, 0f, 3.0f, 0.85f),
            RadiusMeters = ClampF(RadiusMeters, 0.20f, 6.0f, 1.65f),
            ThicknessMeters = ClampF(ThicknessMeters, 0.05f, 3.0f, 0.45f),
            Directions = Math.Clamp(Directions, 2, 12),
            Steps = Math.Clamp(Steps, 2, 8),
            Saturation = ClampF(Saturation, 0f, 2.5f, 1.25f),
            BilateralSharpness = ClampF(BilateralSharpness, 1f, 60f, 18.0f),
            MaxLuma = ClampF(MaxLuma, 0.5f, 16f, 3.5f),
            DebugView = Enum.IsDefined(DebugView) ? DebugView : SsgiDebugView.Final,
        };
    }
}

internal static class SsgiPresets
{
    public static readonly string[] Names = ["Subtle Bounce", "Warm Studio GI", "Vivid Color Bleed"];

    public static SsgiSettings? Apply(SsgiSettings current, string name) => name switch
    {
        "Subtle Bounce" => current with
        {
            Intensity = 0.55f,
            RadiusMeters = 1.25f,
            Saturation = 1.05f,
            Directions = 6,
            Steps = 4,
        },
        "Warm Studio GI" => current with
        {
            Intensity = 1.05f,
            RadiusMeters = 1.90f,
            Saturation = 1.25f,
            Directions = 8,
            Steps = 4,
        },
        "Vivid Color Bleed" => current with
        {
            Intensity = 1.65f,
            RadiusMeters = 2.40f,
            Saturation = 1.85f,
            Directions = 8,
            Steps = 5,
        },
        _ => null,
    };
}

/// <summary>176-byte constant buffer matching HLSL <c>SsgiConstants</c> (11 x float4).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct SsgiFrameParams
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
    public float NearPlane;

    public float FarPlane;
    public float Intensity;
    public float RadiusMeters;
    public float ThicknessMeters;

    public float Saturation;
    public float BilateralSharpness;
    public float MaxLuma;
    public float Reserved0;

    public Vector3 CamRight;
    public float Reserved1;

    public Vector3 CamUp;
    public float Reserved2;

    public Vector3 CamForward;
    public float Reserved3;

    public uint Directions;
    public uint Steps;
    public uint Flags;
    public uint DebugView;
}

internal static class SsgiMath
{
    public static SsgiFrameParams Build(
        SsgiSettings settings,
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
        var invProjX = 1f / projM11;
        var invProjY = 1f / (projM11 * ((float)w / h));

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
                invProjY = 1f / proj.M22;
        }

        var flags = SsgiFlags.None;
        if (reversedZ) flags |= SsgiFlags.ReversedZ;
        if (hasDepth) flags |= SsgiFlags.HasDepth;
        if (isOrtho) flags |= SsgiFlags.IsOrtho;
        if (hasGBuffer) flags |= SsgiFlags.HasGBuffer;

        return new SsgiFrameParams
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
            NearPlane = safeNear,
            FarPlane = safeFar,
            Intensity = s.Enabled ? s.Intensity : 0f,
            RadiusMeters = s.RadiusMeters,
            ThicknessMeters = s.ThicknessMeters,
            Saturation = s.Saturation,
            BilateralSharpness = s.BilateralSharpness,
            MaxLuma = s.MaxLuma,
            CamRight = camRight,
            CamUp = camUp,
            CamForward = camForward,
            Directions = (uint)s.Directions,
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
