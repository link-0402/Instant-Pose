using System.Numerics;
using System.Runtime.InteropServices;

namespace InstantPose.Game;

internal enum ParticleStyle
{
    Dust = 0,
    Snow = 1,
    Petals = 2,
    Rain = 3,
    Embers = 4,
    BokehOrbs = 5,
}

internal enum ParticleAnchor
{
    Camera = 0,
    SelectedActor = 1,
}

internal enum ParticleDebugView
{
    Final = 0,
    ParticlesOnly = 1,
}

[Flags]
internal enum ParticleFlags : uint
{
    None = 0,
    ReversedZ = 1u << 0,
    HasDepth = 1u << 1,
    Additive = 1u << 2,
    HasSprite = 1u << 3,
}

/// <summary>
/// Settings for zero-vertex-buffer instanced Depth-Occluded Atmospheric GPU Particles (Order 500).
/// Pure C# compiled into both InstantPose and InstantPose.Tests.
/// </summary>
internal sealed record ParticleSettings
{
    public static readonly ParticleSettings Default = new();

    public bool Enabled { get; init; }
    public ParticleStyle Style { get; init; } = ParticleStyle.Dust;
    public ParticleAnchor Anchor { get; init; } = ParticleAnchor.SelectedActor;
    public int Count { get; init; } = 240;
    public float Size { get; init; } = 0.045f;
    public float Opacity { get; init; } = 0.75f;
    public float Speed { get; init; } = 0.65f;
    public float Swirl { get; init; } = 0.45f;
    public float VolumeRadius { get; init; } = 4.5f;
    public float VolumeHeight { get; init; } = 3.5f;
    public float DepthSoftness { get; init; } = 0.25f;

    public Vector3 Color { get; init; } = new(1.0f, 0.96f, 0.88f);
    public Vector3 SecondaryColor { get; init; } = new(0.95f, 0.78f, 0.92f);
    public float Brightness { get; init; } = 1.4f;
    public bool Additive { get; init; } = true;

    public bool FreezeTime { get; init; }
    public float TimePhase { get; init; }
    public string? SpriteFile { get; init; }
    public ParticleDebugView DebugView { get; init; } = ParticleDebugView.Final;

    public ParticleSettings Sanitize()
    {
        static float ClampF(float v, float min, float max, float fallback) =>
            float.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;

        static Vector3 ClampColor(Vector3 c, Vector3 fallback) => new(
            ClampF(c.X, 0f, 1f, fallback.X),
            ClampF(c.Y, 0f, 1f, fallback.Y),
            ClampF(c.Z, 0f, 1f, fallback.Z));

        var style = Enum.IsDefined(Style) ? Style : ParticleStyle.Dust;
        var anchor = Enum.IsDefined(Anchor) ? Anchor : ParticleAnchor.SelectedActor;
        var dbg = Enum.IsDefined(DebugView) ? DebugView : ParticleDebugView.Final;
        var sprite = string.IsNullOrWhiteSpace(SpriteFile) ? null : SpriteFile.Trim();

        return this with
        {
            Style = style,
            Anchor = anchor,
            Count = Math.Clamp(Count, 16, 1024),
            Size = ClampF(Size, 0.005f, 0.50f, 0.045f),
            Opacity = ClampF(Opacity, 0f, 1f, 0.75f),
            Speed = ClampF(Speed, 0f, 5.0f, 0.65f),
            Swirl = ClampF(Swirl, 0f, 3.0f, 0.45f),
            VolumeRadius = ClampF(VolumeRadius, 1.0f, 20.0f, 4.5f),
            VolumeHeight = ClampF(VolumeHeight, 1.0f, 15.0f, 3.5f),
            DepthSoftness = ClampF(DepthSoftness, 0.02f, 2.0f, 0.25f),
            Color = ClampColor(Color, Default.Color),
            SecondaryColor = ClampColor(SecondaryColor, Default.SecondaryColor),
            Brightness = ClampF(Brightness, 0.1f, 6.0f, 1.4f),
            TimePhase = ClampF(TimePhase, 0f, 100f, 0f),
            SpriteFile = sprite,
            DebugView = dbg,
        };
    }
}

/// <summary>Atmospheric particle style presets.</summary>
internal static class ParticlePresets
{
    public static readonly string[] Names = ["Floating Dust", "Sakura Petals", "Winter Snow", "Warm Embers", "Rain Streaks", "Bokeh Orbs"];

    public static ParticleSettings? Apply(ParticleSettings current, string name) => name switch
    {
        "Floating Dust" => current with
        {
            Style = ParticleStyle.Dust,
            Count = 260,
            Size = 0.035f,
            Opacity = 0.72f,
            Speed = 0.45f,
            Swirl = 0.55f,
            Color = new Vector3(1.0f, 0.96f, 0.88f),
            SecondaryColor = new Vector3(0.88f, 0.92f, 1.0f),
            Brightness = 1.45f,
            Additive = true,
        },
        "Sakura Petals" => current with
        {
            Style = ParticleStyle.Petals,
            Count = 160,
            Size = 0.055f,
            Opacity = 0.90f,
            Speed = 0.85f,
            Swirl = 0.80f,
            Color = new Vector3(1.0f, 0.76f, 0.88f),
            SecondaryColor = new Vector3(1.0f, 0.92f, 0.96f),
            Brightness = 1.15f,
            Additive = false,
        },
        "Winter Snow" => current with
        {
            Style = ParticleStyle.Snow,
            Count = 340,
            Size = 0.040f,
            Opacity = 0.85f,
            Speed = 0.95f,
            Swirl = 0.45f,
            Color = new Vector3(0.94f, 0.97f, 1.0f),
            SecondaryColor = new Vector3(0.82f, 0.90f, 1.0f),
            Brightness = 1.20f,
            Additive = false,
        },
        "Warm Embers" => current with
        {
            Style = ParticleStyle.Embers,
            Count = 1024,
            Size = 0.010f,
            Opacity = 0.25f,
            Speed = 0.36f,
            Swirl = 0.75f,
            Color = new Vector3(1.0f, 0.48f, 0.14f),
            SecondaryColor = new Vector3(1.0f, 0.82f, 0.30f),
            Brightness = 2.40f,
            Additive = true,
        },
        "Rain Streaks" => current with
        {
            Style = ParticleStyle.Rain,
            Count = 1024,
            Size = 0.008f,
            Opacity = 0.07f,
            Speed = 1.00f,
            Swirl = 0.10f,
            Color = new Vector3(0.75f, 0.86f, 0.98f),
            SecondaryColor = new Vector3(0.85f, 0.92f, 1.0f),
            Brightness = 1.25f,
            Additive = true,
        },
        "Bokeh Orbs" => current with
        {
            Style = ParticleStyle.BokehOrbs,
            Count = 96,
            Size = 0.14f,
            Opacity = 0.48f,
            Speed = 0.30f,
            Swirl = 0.35f,
            Color = new Vector3(1.0f, 0.86f, 0.62f),
            SecondaryColor = new Vector3(0.60f, 0.86f, 1.0f),
            Brightness = 1.65f,
            Additive = true,
        },
        _ => null,
    };
}

/// <summary>192-byte constant buffer matching HLSL <c>ParticleConstants</c> (12 x float4).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct ParticleFrameParams
{
    public Vector3 CamPos;
    public float NearPlane;

    public Vector3 CamRight;
    public float ProjM11;

    public Vector3 CamUp;
    public float ProjM22;

    public Vector3 CamForward;
    public float FarPlane;

    public Vector3 AnchorPos;
    public float TimeSeconds;

    public Vector2 ScreenSize;
    public Vector2 InvScreenSize;

    public Vector2 DepthScale;
    public float VolumeRadius;
    public float VolumeHeight;

    public float Size;
    public float Opacity;
    public float Swirl;
    public float DepthSoftness;

    public Vector3 ColorLin;
    public float Brightness;

    public Vector3 SecondaryColorLin;
    public float AspectRatio;

    public Vector3 WindVel;
    public float Speed;

    public uint Style;
    public uint Flags;
    public uint Count;
    public uint DebugView;
}

internal static class ParticleMath
{
    public static float EffectiveTime(in ParticleSettings s, float elapsedSeconds)
    {
        var clean = s.Sanitize();
        var safeElapsed = float.IsFinite(elapsedSeconds) ? elapsedSeconds : 0f;
        return clean.FreezeTime ? clean.TimePhase : clean.TimePhase + safeElapsed;
    }

    public static ParticleFrameParams Build(
        ParticleSettings settings,
        uint width,
        uint height,
        float nearPlane,
        float farPlane,
        Vector2 depthScale,
        bool hasDepth,
        bool reversedZ,
        (Matrix4x4 View, Matrix4x4 Projection)? camera,
        Vector3? actorAnchorWorld,
        float elapsedSeconds,
        bool hasSprite = false)
    {
        var s = settings.Sanitize();
        var w = Math.Max(1u, width);
        var h = Math.Max(1u, height);
        var safeNear = float.IsFinite(nearPlane) && nearPlane > 1e-4f ? nearPlane : 0.1f;
        var safeFar = float.IsFinite(farPlane) && farPlane > safeNear ? farPlane : 1000f;
        var dScale = new Vector2(
            float.IsFinite(depthScale.X) && depthScale.X > 0.01f ? Math.Clamp(depthScale.X, 0.05f, 1f) : 1f,
            float.IsFinite(depthScale.Y) && depthScale.Y > 0.01f ? Math.Clamp(depthScale.Y, 0.05f, 1f) : 1f);

        var camPos = Vector3.Zero;
        var camRight = Vector3.UnitX;
        var camUp = Vector3.UnitY;
        var camForward = -Vector3.UnitZ;
        var projM11 = 1.732f;
        var projM22 = 1.732f * ((float)w / h);

        if (camera is { View: var v, Projection: var proj })
        {
            if (Matrix4x4.Invert(v, out var invV))
            {
                camPos = invV.Translation;
                camRight = SafeNorm(new Vector3(invV.M11, invV.M12, invV.M13), Vector3.UnitX);
                camUp = SafeNorm(new Vector3(invV.M21, invV.M22, invV.M23), Vector3.UnitY);
                camForward = SafeNorm(new Vector3(-invV.M31, -invV.M32, -invV.M33), -Vector3.UnitZ);
            }
            if (float.IsFinite(proj.M11) && MathF.Abs(proj.M11) > 1e-4f)
                projM11 = proj.M11;
            if (float.IsFinite(proj.M22) && MathF.Abs(proj.M22) > 1e-4f)
                projM22 = proj.M22;
        }

        var anchor = s.Anchor == ParticleAnchor.SelectedActor && actorAnchorWorld is { } aw &&
                     float.IsFinite(aw.X) && float.IsFinite(aw.Y) && float.IsFinite(aw.Z)
            ? aw
            : camPos + camForward * 3.5f;

        var wind = s.Style switch
        {
            ParticleStyle.Dust => new Vector3(0.12f, 0.06f, 0.08f),
            ParticleStyle.Snow => new Vector3(0.20f, -0.85f, 0.10f),
            ParticleStyle.Petals => new Vector3(0.45f, -0.65f, 0.20f),
            ParticleStyle.Rain => new Vector3(0.35f, -4.50f, 0.0f),
            ParticleStyle.Embers => new Vector3(0.15f, 0.95f, -0.10f),
            ParticleStyle.BokehOrbs => new Vector3(0.05f, 0.08f, 0.05f),
            _ => new Vector3(0.1f, 0.05f, 0.1f),
        };

        static Vector3 SrgbToLin(Vector3 c) => new(
            MathF.Pow(Math.Clamp(c.X, 0f, 1f), 2.2f),
            MathF.Pow(Math.Clamp(c.Y, 0f, 1f), 2.2f),
            MathF.Pow(Math.Clamp(c.Z, 0f, 1f), 2.2f));

        var flags = ParticleFlags.None;
        if (reversedZ) flags |= ParticleFlags.ReversedZ;
        if (hasDepth) flags |= ParticleFlags.HasDepth;
        if (s.Additive) flags |= ParticleFlags.Additive;
        if (hasSprite) flags |= ParticleFlags.HasSprite;

        return new ParticleFrameParams
        {
            CamPos = camPos,
            NearPlane = safeNear,
            CamRight = camRight,
            ProjM11 = projM11,
            CamUp = camUp,
            ProjM22 = projM22,
            CamForward = camForward,
            FarPlane = safeFar,
            AnchorPos = anchor,
            TimeSeconds = EffectiveTime(s, elapsedSeconds),
            ScreenSize = new Vector2(w, h),
            InvScreenSize = new Vector2(1f / w, 1f / h),
            DepthScale = dScale,
            VolumeRadius = s.VolumeRadius,
            VolumeHeight = s.VolumeHeight,
            Size = s.Size,
            Opacity = s.Enabled ? s.Opacity : 0f,
            Swirl = s.Swirl,
            DepthSoftness = s.DepthSoftness,
            ColorLin = SrgbToLin(s.Color),
            Brightness = s.Brightness,
            SecondaryColorLin = SrgbToLin(s.SecondaryColor),
            AspectRatio = (float)w / h,
            WindVel = wind,
            Speed = s.Speed,
            Style = (uint)s.Style,
            Flags = (uint)flags,
            Count = (uint)s.Count,
            DebugView = (uint)s.DebugView,
        };
    }

    private static Vector3 SafeNorm(Vector3 v, Vector3 fallback)
    {
        var len = v.Length();
        return float.IsFinite(len) && len > 1e-5f ? v / len : fallback;
    }
}
