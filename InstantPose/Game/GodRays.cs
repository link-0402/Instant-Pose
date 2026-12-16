using System.Numerics;
using System.Runtime.InteropServices;

namespace InstantPose.Game;

internal enum GodRaySourceMode
{
    Directional = 0,
    Screen = 1,
    WorldSpot = 2,
    Light = 3,
}

internal enum GodRayDebugView
{
    Final = 0,
    BrightMask = 1,
    RaysOnly = 2,
}

[Flags]
internal enum GodRayFlags : uint
{
    None = 0,
    Directional = 1u << 0,
    UseJitter = 1u << 1,
    ScreenBlend = 1u << 2,
    UseDepth = 1u << 3,
    HasDepth = 1u << 4,
    Has3DDepth = 1u << 5,
    ReversedZ = 1u << 6,
    LinearInput = 1u << 7,
}

/// <summary>
/// User-configurable screen-space volumetric god rays settings. Pure value record so offline tests and UI share exact defaults and clamping.
/// </summary>
internal sealed record GodRaySettings
{
    public static readonly GodRaySettings Default = new();

    public bool Enabled { get; init; }
    public GodRaySourceMode SourceMode { get; init; } = GodRaySourceMode.Directional;
    public float AngleDegrees { get; init; } = 315f;
    public Vector2 ScreenPos { get; init; } = new(0.50f, 0.15f);
    public Vector3 WorldPos { get; init; } = Vector3.Zero;
    public bool HasWorldPos { get; init; }
    public int? LinkedLightId { get; init; }
    public bool AutoFadeOffScreen { get; init; } = true;

    public float SourceRadius { get; init; } = 1.00f;
    public float Falloff { get; init; } = 0.60f;

    public int Samples { get; init; } = 48;
    public bool UseJitter { get; init; } = true;
    public float Density { get; init; } = 0.90f;
    public float Decay { get; init; } = 0.965f;
    public float Weight { get; init; } = 0.25f;

    public float Intensity { get; init; } = 1.20f;
    public Vector3 Tint { get; init; } = new(1.00f, 0.92f, 0.75f);
    public float CoreGradient { get; init; } = 0.25f;

    public float Threshold { get; init; } = 0.50f;
    public float Softness { get; init; } = 0.25f;
    public bool ScreenBlend { get; init; } = true;

    public bool UseDepth { get; init; } = false;
    public float SkyDepth { get; init; } = 0.98f;
    public float DepthSoftness { get; init; } = 0.015f;
    public float ForegroundOcclusion { get; init; } = 0.35f;
    public float OcclusionRange { get; init; } = 0.25f;
    public float BilateralSharpness { get; init; } = 40f;

    public GodRayDebugView DebugView { get; init; } = GodRayDebugView.Final;

    public GodRaySettings Sanitize()
    {
        static float ClampF(float value, float min, float max, float fallback) =>
            float.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;

        static float WrapAngle(float degrees)
        {
            if (!float.IsFinite(degrees))
                return 315f;
            var wrapped = degrees % 360f;
            return wrapped < 0f ? wrapped + 360f : wrapped;
        }

        var mode = Enum.IsDefined(SourceMode) ? SourceMode : GodRaySourceMode.Directional;
        var debug = Enum.IsDefined(DebugView) ? DebugView : GodRayDebugView.Final;
        var worldOk = float.IsFinite(WorldPos.X) && float.IsFinite(WorldPos.Y) && float.IsFinite(WorldPos.Z);

        return this with
        {
            SourceMode = mode,
            AngleDegrees = WrapAngle(AngleDegrees),
            ScreenPos = new Vector2(ClampF(ScreenPos.X, -1.5f, 1.5f, 0.50f), ClampF(ScreenPos.Y, -1.5f, 1.5f, 0.15f)),
            WorldPos = worldOk ? WorldPos : Vector3.Zero,
            HasWorldPos = HasWorldPos && worldOk,
            SourceRadius = ClampF(SourceRadius, 0.05f, 2.0f, 1.00f),
            Falloff = ClampF(Falloff, 0.0f, 3.0f, 0.60f),
            Samples = Math.Clamp(Samples, 16, 128),
            Density = ClampF(Density, 0.10f, 1.50f, 0.90f),
            Decay = ClampF(Decay, 0.85f, 0.999f, 0.965f),
            Weight = ClampF(Weight, 0.0f, 1.0f, 0.25f),
            Intensity = ClampF(Intensity, 0.0f, 5.0f, 1.20f),
            Tint = new Vector3(
                ClampF(Tint.X, 0f, 1f, 1.00f),
                ClampF(Tint.Y, 0f, 1f, 0.92f),
                ClampF(Tint.Z, 0f, 1f, 0.75f)),
            CoreGradient = ClampF(CoreGradient, 0.0f, 1.0f, 0.25f),
            Threshold = ClampF(Threshold, 0.0f, 1.0f, 0.50f),
            Softness = ClampF(Softness, 0.01f, 0.50f, 0.25f),
            SkyDepth = ClampF(SkyDepth, 0.50f, 1.0f, 0.98f),
            DepthSoftness = ClampF(DepthSoftness, 0.001f, 0.10f, 0.015f),
            ForegroundOcclusion = ClampF(ForegroundOcclusion, 0.0f, 1.0f, 0.35f),
            OcclusionRange = ClampF(OcclusionRange, 0.01f, 1.0f, 0.25f),
            BilateralSharpness = ClampF(BilateralSharpness, 0.0f, 100.0f, 40.0f),
            DebugView = debug,
        };
    }
}

/// <summary>Built-in mood presets preserving the user's current source mode and placement.</summary>
internal static class GodRayPresets
{
    public static readonly string[] Names = ["Golden Sunbeam", "Cathedral Window", "Misty Backlight", "Neon Haze"];

    public static GodRaySettings? Apply(GodRaySettings current, string name) => name switch
    {
        "Golden Sunbeam" => current with
        {
            Tint = new Vector3(1.00f, 0.86f, 0.60f),
            Intensity = 1.45f,
            Density = 0.95f,
            Decay = 0.970f,
            Weight = 0.26f,
            SourceRadius = 1.00f,
            Falloff = 0.55f,
            CoreGradient = 0.30f,
            Threshold = 0.45f,
            Softness = 0.25f,
            ForegroundOcclusion = 0.35f,
        },
        "Cathedral Window" => current with
        {
            Tint = new Vector3(0.95f, 0.94f, 0.88f),
            Intensity = 1.65f,
            Density = 1.10f,
            Decay = 0.975f,
            Weight = 0.28f,
            SourceRadius = 1.15f,
            Falloff = 0.50f,
            CoreGradient = 0.35f,
            Threshold = 0.48f,
            Softness = 0.22f,
            ForegroundOcclusion = 0.45f,
        },
        "Misty Backlight" => current with
        {
            Tint = new Vector3(0.82f, 0.92f, 1.00f),
            Intensity = 1.25f,
            Density = 0.80f,
            Decay = 0.968f,
            Weight = 0.28f,
            SourceRadius = 1.10f,
            Falloff = 0.45f,
            CoreGradient = 0.25f,
            Threshold = 0.40f,
            Softness = 0.30f,
            ForegroundOcclusion = 0.30f,
        },
        "Neon Haze" => current with
        {
            Tint = new Vector3(0.96f, 0.48f, 1.00f),
            Intensity = 1.50f,
            Density = 0.85f,
            Decay = 0.960f,
            Weight = 0.28f,
            SourceRadius = 1.05f,
            Falloff = 0.55f,
            CoreGradient = 0.20f,
            Threshold = 0.38f,
            Softness = 0.25f,
            ForegroundOcclusion = 0.20f,
        },
        _ => null,
    };
}

/// <summary>
/// 128-byte GPU constant buffer matching HLSL <c>cbuffer GodRayConstants : register(b0)</c> (8 x float4).
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal struct GodRayFrameParams
{
    public float LightPosX;
    public float LightPosY;
    public float SourceRadius;
    public float Falloff;

    public float Density;
    public float Decay;
    public float Weight;
    public float EffectiveIntensity;

    public float TintR;
    public float TintG;
    public float TintB;
    public float CoreGradient;

    public float Threshold;
    public float Softness;
    public float SkyDepth;
    public float DepthSoftness;

    public float ForegroundOcclusion;
    public float OcclusionRange;
    public float BilateralSharpness;
    public float LightDepthLinear;

    public float RayDirX;
    public float RayDirY;
    public float DepthScaleX;
    public float DepthScaleY;

    public float NearPlane;
    public float AspectRatio;
    public float InvWidth;
    public float InvHeight;

    public uint Samples;
    public uint DebugView;
    public uint Flags;
    public uint Reserved;
}

internal readonly record struct GodRayProjection(Vector2 Uv, float LinearDepth, float Fade, bool Visible);

internal static class GodRayMath
{
    /// <summary>
    /// Unit screen vector pointing toward the incoming ray direction: 0° = top (0, -1), 90° = right (+1, 0), 315° = top-left (-0.707, -0.707).
    /// </summary>
    public static Vector2 DirectionVector(float angleDegrees)
    {
        var rad = angleDegrees * (MathF.PI / 180f);
        return new Vector2(MathF.Sin(rad), -MathF.Cos(rad));
    }

    public static GodRayProjection ProjectWorld(Vector3 worldPos, Matrix4x4 view, Matrix4x4 projection, bool autoFadeOffScreen)
    {
        if (!float.IsFinite(worldPos.X) || !float.IsFinite(worldPos.Y) || !float.IsFinite(worldPos.Z))
            return new GodRayProjection(new Vector2(0.5f, 0.15f), 0f, 0f, false);

        var viewPos = Vector3.Transform(worldPos, view);
        var dist = -viewPos.Z;
        if (!float.IsFinite(dist) || dist <= 1e-4f)
            return new GodRayProjection(new Vector2(0.5f, 0.15f), 0f, 0f, false);

        var clip = Vector4.Transform(new Vector4(worldPos, 1f), view * projection);
        if (!float.IsFinite(clip.W) || clip.W < 1e-4f)
            return new GodRayProjection(new Vector2(0.5f, 0.15f), 0f, 0f, false);

        var uv = new Vector2((clip.X / clip.W + 1f) * 0.5f, (1f - clip.Y / clip.W) * 0.5f);
        if (!float.IsFinite(uv.X) || !float.IsFinite(uv.Y))
            return new GodRayProjection(new Vector2(0.5f, 0.15f), 0f, 0f, false);

        var linearDepth = Math.Clamp(dist / 1000f, 0.0001f, 0.998f);
        var fade = 1f;
        if (autoFadeOffScreen)
        {
            var outX = MathF.Max(0f, MathF.Max(-uv.X, uv.X - 1f));
            var outY = MathF.Max(0f, MathF.Max(-uv.Y, uv.Y - 1f));
            var outDist = MathF.Sqrt(outX * outX + outY * outY);
            fade = 1f - SmoothStep(0f, 0.65f, outDist);
        }

        return new GodRayProjection(uv, linearDepth, fade, true);
    }

    public static GodRayFrameParams Build(
        GodRaySettings settings,
        uint width,
        uint height,
        float nearPlane,
        Vector2 depthScale,
        bool hasDepth,
        bool reversedZ,
        (Matrix4x4 View, Matrix4x4 Projection)? camera,
        Vector3? linkedLightWorld)
    {
        var s = settings.Sanitize();
        var w = Math.Max(1u, width);
        var h = Math.Max(1u, height);
        var aspect = (float)w / h;
        var scale = new Vector2(
            float.IsFinite(depthScale.X) && depthScale.X > 0.01f ? Math.Clamp(depthScale.X, 0.05f, 1f) : 1f,
            float.IsFinite(depthScale.Y) && depthScale.Y > 0.01f ? Math.Clamp(depthScale.Y, 0.05f, 1f) : 1f);
        var safeNear = float.IsFinite(nearPlane) && nearPlane > 1e-4f ? nearPlane : 0.1f;

        var lightPos = s.ScreenPos;
        var rayDir = DirectionVector(s.AngleDegrees);
        var lightDepth = 0f;
        var fade = 1f;
        var isDirectional = s.SourceMode == GodRaySourceMode.Directional;
        var has3DDepth = false;

        if (s.SourceMode is GodRaySourceMode.WorldSpot or GodRaySourceMode.Light)
        {
            var targetWorld = s.SourceMode == GodRaySourceMode.Light
                ? linkedLightWorld
                : (s.HasWorldPos ? s.WorldPos : null);

            if (targetWorld is { } world && camera is { } cam)
            {
                var proj = ProjectWorld(world, cam.View, cam.Projection, s.AutoFadeOffScreen);
                lightPos = proj.Uv;
                fade = proj.Fade;
                if (proj.Visible)
                {
                    lightDepth = proj.LinearDepth;
                    has3DDepth = true;
                }
            }
            else
            {
                fade = 0f;
            }
        }

        var flags = GodRayFlags.None;
        if (isDirectional) flags |= GodRayFlags.Directional;
        if (s.UseJitter) flags |= GodRayFlags.UseJitter;
        if (s.ScreenBlend) flags |= GodRayFlags.ScreenBlend;
        if (s.UseDepth) flags |= GodRayFlags.UseDepth;
        if (hasDepth) flags |= GodRayFlags.HasDepth;
        if (has3DDepth) flags |= GodRayFlags.Has3DDepth;
        if (reversedZ) flags |= GodRayFlags.ReversedZ;

        return new GodRayFrameParams
        {
            LightPosX = lightPos.X,
            LightPosY = lightPos.Y,
            SourceRadius = s.SourceRadius,
            Falloff = s.Falloff,

            Density = s.Density,
            Decay = s.Decay,
            Weight = s.Weight,
            EffectiveIntensity = s.Enabled ? s.Intensity * fade : 0f,

            TintR = s.Tint.X,
            TintG = s.Tint.Y,
            TintB = s.Tint.Z,
            CoreGradient = s.CoreGradient,

            Threshold = s.Threshold,
            Softness = s.Softness,
            SkyDepth = s.SkyDepth,
            DepthSoftness = s.DepthSoftness,

            ForegroundOcclusion = s.ForegroundOcclusion,
            OcclusionRange = s.OcclusionRange,
            BilateralSharpness = s.BilateralSharpness,
            LightDepthLinear = lightDepth,

            RayDirX = rayDir.X,
            RayDirY = rayDir.Y,
            DepthScaleX = scale.X,
            DepthScaleY = scale.Y,

            NearPlane = safeNear,
            AspectRatio = aspect,
            InvWidth = 1f / w,
            InvHeight = 1f / h,

            Samples = (uint)s.Samples,
            DebugView = (uint)s.DebugView,
            Flags = (uint)flags,
            Reserved = 0u,
        };
    }

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        var t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}

internal sealed record GodRayStatus(
    bool Hooked,
    bool PreUiActive,
    long FramesRendered,
    long PreUiFrames,
    long FallbackFrames,
    uint Width,
    uint Height,
    bool HasDepth,
    bool DepthFellBack,
    string? Problem);

internal interface IGodRayGame
{
    bool InGPose { get; }
    void Apply(GodRaySettings settings);
    void Disable();
    GodRayStatus Status { get; }
}

/// <summary>
/// Manages the GPose god rays state and refuses enabling outside GPose. Restores to disabled on GPose exit, zone change, logout, and dispose.
/// </summary>
internal sealed class GodRayController(IGodRayGame game)
{
    public const string NotInGPose = "Enter GPose to use god rays.";

    public GodRaySettings Settings { get; private set; } = GodRaySettings.Default;

    public GodRayStatus Status => game.Status;

    public string? Set(GodRaySettings next)
    {
        var clean = next.Sanitize();
        if (clean.Enabled && !game.InGPose)
            return NotInGPose;

        Settings = clean;
        if (clean.Enabled)
            game.Apply(clean);
        else
            game.Disable();

        return game.Status.Problem;
    }

    public string? ApplyPreset(string name)
    {
        if (GodRayPresets.Apply(Settings, name) is not { } next)
            return $"Unknown god ray preset '{name}'.";
        return Set(next);
    }

    public void Reset()
    {
        Settings = GodRaySettings.Default;
        game.Disable();
    }

    public void Clear() => Reset();
}
