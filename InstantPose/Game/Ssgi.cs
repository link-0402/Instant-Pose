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
        in EffectView view,
        Vector2 gbufScale,
        bool hasGBuffer)
    {
        var s = settings.Sanitize();
        var hw = Math.Max(1u, view.Width / 2u);
        var hh = Math.Max(1u, view.Height / 2u);

        var flags = SsgiFlags.None;
        if (view.ReversedZ) flags |= SsgiFlags.ReversedZ;
        if (view.HasDepth) flags |= SsgiFlags.HasDepth;
        if (view.IsOrtho) flags |= SsgiFlags.IsOrtho;
        if (hasGBuffer) flags |= SsgiFlags.HasGBuffer;

        return new SsgiFrameParams
        {
            ScreenSize = view.Size,
            InvScreenSize = view.InvSize,
            HalfSize = new Vector2(hw, hh),
            InvHalfSize = new Vector2(1f / hw, 1f / hh),
            DepthScale = view.DepthScale,
            GBufScale = EffectView.ClampScale(gbufScale),
            InvProjX = view.InvProjX,
            InvProjY = view.InvProjY,
            ProjM11 = view.ProjM11,
            NearPlane = view.Near,
            FarPlane = view.Far,
            Intensity = s.Enabled ? s.Intensity : 0f,
            RadiusMeters = s.RadiusMeters,
            ThicknessMeters = s.ThicknessMeters,
            Saturation = s.Saturation,
            BilateralSharpness = s.BilateralSharpness,
            MaxLuma = s.MaxLuma,
            CamRight = view.CamRight,
            CamUp = view.CamUp,
            CamForward = view.CamForward,
            Directions = (uint)s.Directions,
            Steps = (uint)s.Steps,
            Flags = (uint)flags,
            DebugView = (uint)s.DebugView,
        };
    }
}
