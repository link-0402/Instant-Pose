using System.Numerics;
using System.Runtime.InteropServices;

namespace InstantPose.Game;

internal enum HeightFogDebugView
{
    Final = 0,
    FogOnly = 1,
}

[Flags]
internal enum HeightFogFlags : uint
{
    None = 0,
    ReversedZ = 1u << 0,
    HasDepth = 1u << 1,
    IsOrtho = 1u << 2,
    UseLights = 1u << 3,
    UseNoise = 1u << 4,
}

internal readonly record struct FogLightInput(Vector3 Position, Vector3 Color, float Intensity, float Range);

/// <summary>
/// Settings for World-Space Height Fog, Volumetric Mist, and Light-Linked Henyey-Greenstein Scattering.
/// Pure C# compiled into both InstantPose and InstantPose.Tests.
/// </summary>
internal sealed record HeightFogSettings
{
    public static readonly HeightFogSettings Default = new();

    public bool Enabled { get; init; }
    public float Density { get; init; } = 0.035f;
    public float HeightDensity { get; init; } = 0.22f;
    public float MaxOpacity { get; init; } = 0.85f;
    public float FloorY { get; init; }
    public float HeightFalloff { get; init; } = 0.85f;
    public float StartDistance { get; init; } = 1.0f;
    public float FarFogCap { get; init; } = 120.0f;

    public Vector3 FogColor { get; init; } = new(0.62f, 0.70f, 0.82f);
    public Vector3 ScatterColor { get; init; } = new(1.0f, 0.88f, 0.72f);
    public float LightScatterStrength { get; init; } = 1.0f;
    public float Anisotropy { get; init; } = 0.55f;
    public bool LinkLights { get; init; } = true;

    public float NoiseAmount { get; init; } = 0.45f;
    public float NoiseScale { get; init; } = 0.35f;
    public float NoiseSpeed { get; init; } = 0.35f;
    public bool FreezeNoise { get; init; } = true;
    public float NoisePhase { get; init; }

    public HeightFogDebugView DebugView { get; init; } = HeightFogDebugView.Final;

    public HeightFogSettings Sanitize()
    {
        static float ClampF(float v, float min, float max, float fallback) =>
            float.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;

        static Vector3 ClampColor(Vector3 c, Vector3 fallback) => new(
            ClampF(c.X, 0f, 1f, fallback.X),
            ClampF(c.Y, 0f, 1f, fallback.Y),
            ClampF(c.Z, 0f, 1f, fallback.Z));

        var dbg = Enum.IsDefined(DebugView) ? DebugView : HeightFogDebugView.Final;
        return this with
        {
            Density = ClampF(Density, 0f, 0.5f, 0.035f),
            HeightDensity = ClampF(HeightDensity, 0f, 2.0f, 0.22f),
            MaxOpacity = ClampF(MaxOpacity, 0f, 1f, 0.85f),
            FloorY = ClampF(FloorY, -5000f, 5000f, 0f),
            HeightFalloff = ClampF(HeightFalloff, 0.05f, 5.0f, 0.85f),
            StartDistance = ClampF(StartDistance, 0f, 100f, 1.0f),
            FarFogCap = ClampF(FarFogCap, 5f, 500f, 120.0f),
            FogColor = ClampColor(FogColor, Default.FogColor),
            ScatterColor = ClampColor(ScatterColor, Default.ScatterColor),
            LightScatterStrength = ClampF(LightScatterStrength, 0f, 4f, 1.0f),
            Anisotropy = ClampF(Anisotropy, -0.8f, 0.92f, 0.55f),
            NoiseAmount = ClampF(NoiseAmount, 0f, 1f, 0.45f),
            NoiseScale = ClampF(NoiseScale, 0.05f, 2.0f, 0.35f),
            NoiseSpeed = ClampF(NoiseSpeed, 0f, 3.0f, 0.35f),
            NoisePhase = ClampF(NoisePhase, 0f, 100f, 0f),
            DebugView = dbg,
        };
    }
}

/// <summary>Atmospheric fog mood presets preserving FloorY.</summary>
internal static class HeightFogPresets
{
    public static readonly string[] Names = ["Ankle Ground Mist", "Atmospheric Haze", "Mystic Forest", "Cyberpunk Neon Fog", "Silent Hill Thick"];

    public static HeightFogSettings? Apply(HeightFogSettings current, string name) => name switch
    {
        "Ankle Ground Mist" => HeightFogSettings.Default with
        {
            Enabled = current.Enabled,
            FloorY = current.FloorY,
            Density = 0.008f,
            HeightDensity = 0.42f,
            HeightFalloff = 2.10f,
            MaxOpacity = 0.80f,
            StartDistance = 0.8f,
            FogColor = new Vector3(0.75f, 0.82f, 0.92f),
            ScatterColor = new Vector3(1.0f, 0.92f, 0.78f),
            LightScatterStrength = 1.45f,
            NoiseAmount = 0.60f,
            NoiseScale = 0.55f,
        },
        "Atmospheric Haze" => HeightFogSettings.Default with
        {
            Enabled = current.Enabled,
            FloorY = current.FloorY,
            Density = 0.020f,
            HeightDensity = 0.05f,
            HeightFalloff = 0.35f,
            MaxOpacity = 0.65f,
            StartDistance = 2.5f,
            FogColor = new Vector3(0.68f, 0.76f, 0.88f),
            ScatterColor = new Vector3(1.0f, 0.90f, 0.75f),
            LightScatterStrength = 0.90f,
            NoiseAmount = 0.20f,
        },
        "Mystic Forest" => HeightFogSettings.Default with
        {
            Enabled = current.Enabled,
            FloorY = current.FloorY,
            Density = 0.032f,
            HeightDensity = 0.24f,
            HeightFalloff = 0.70f,
            MaxOpacity = 0.82f,
            StartDistance = 1.2f,
            FogColor = new Vector3(0.45f, 0.62f, 0.58f),
            ScatterColor = new Vector3(0.78f, 0.96f, 0.72f),
            LightScatterStrength = 1.35f,
            Anisotropy = 0.65f,
            NoiseAmount = 0.55f,
            NoiseScale = 0.32f,
        },
        "Cyberpunk Neon Fog" => HeightFogSettings.Default with
        {
            Enabled = current.Enabled,
            FloorY = current.FloorY,
            Density = 0.045f,
            HeightDensity = 0.30f,
            HeightFalloff = 0.95f,
            MaxOpacity = 0.88f,
            StartDistance = 0.6f,
            FogColor = new Vector3(0.18f, 0.22f, 0.38f),
            ScatterColor = new Vector3(0.95f, 0.45f, 0.85f),
            LightScatterStrength = 2.10f,
            Anisotropy = 0.72f,
            NoiseAmount = 0.50f,
            NoiseScale = 0.42f,
        },
        "Silent Hill Thick" => HeightFogSettings.Default with
        {
            Enabled = current.Enabled,
            FloorY = current.FloorY,
            Density = 0.14f,
            HeightDensity = 0.16f,
            HeightFalloff = 0.45f,
            MaxOpacity = 0.96f,
            StartDistance = 0.4f,
            FarFogCap = 45f,
            FogColor = new Vector3(0.74f, 0.76f, 0.78f),
            ScatterColor = new Vector3(0.90f, 0.90f, 0.88f),
            LightScatterStrength = 0.45f,
            NoiseAmount = 0.45f,
        },
        _ => null,
    };
}

/// <summary>288-byte constant buffer matching HLSL <c>HeightFogConstants</c> (18 x float4).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct HeightFogFrameParams
{
    public Vector3 CamPos;
    public float StartDistance;

    public Vector3 CamRight;
    public float InvProjX;

    public Vector3 CamUp;
    public float InvProjY;

    public Vector3 CamForward;
    public float FarFogCap;

    public Vector2 DepthScale;
    public float NearPlane;
    public float FarPlane;

    public Vector3 FogColorLin;
    public float Density;

    public Vector3 ScatterColorLin;
    public float HeightDensity;

    public float FloorY;
    public float HeightFalloff;
    public float MaxOpacity;
    public float LightScatterStrength;

    public float Anisotropy;
    public float NoiseAmount;
    public float NoiseScale;
    public float NoiseTime;

    public Vector4 Light0PosRange;
    public Vector4 Light1PosRange;
    public Vector4 Light2PosRange;
    public Vector4 Light3PosRange;

    public Vector4 Light0ColorInt;
    public Vector4 Light1ColorInt;
    public Vector4 Light2ColorInt;
    public Vector4 Light3ColorInt;

    public uint Flags;
    public uint LightCount;
    public uint DebugView;
    public uint Reserved;
}

internal static class HeightFogMath
{
    public static Vector3 ReconstructWorldPos(Vector2 uv, float linearViewDepthMeters, in HeightFogFrameParams p)
    {
        var ndcX = uv.X * 2f - 1f;
        var ndcY = 1f - uv.Y * 2f;
        var viewRay = ndcX * p.InvProjX * p.CamRight + ndcY * p.InvProjY * p.CamUp + p.CamForward;
        return p.CamPos + viewRay * linearViewDepthMeters;
    }

    public static HeightFogFrameParams Build(
        HeightFogSettings settings,
        float nearPlane,
        float farPlane,
        Vector2 depthScale,
        bool hasDepth,
        bool reversedZ,
        bool isOrtho,
        (Matrix4x4 View, Matrix4x4 Projection)? camera,
        float timeSeconds,
        IReadOnlyList<FogLightInput>? lights = null)
    {
        var s = settings.Sanitize();
        var safeNear = float.IsFinite(nearPlane) && nearPlane > 1e-4f ? nearPlane : 0.1f;
        var safeFar = float.IsFinite(farPlane) && farPlane > safeNear ? farPlane : 1000f;
        var dScale = new Vector2(
            float.IsFinite(depthScale.X) && depthScale.X > 0.01f ? Math.Clamp(depthScale.X, 0.05f, 1f) : 1f,
            float.IsFinite(depthScale.Y) && depthScale.Y > 0.01f ? Math.Clamp(depthScale.Y, 0.05f, 1f) : 1f);

        var camPos = Vector3.Zero;
        var camRight = Vector3.UnitX;
        var camUp = Vector3.UnitY;
        var camForward = -Vector3.UnitZ;
        var invProjX = 1f;
        var invProjY = 1f;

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
                invProjX = 1f / proj.M11;
            if (float.IsFinite(proj.M22) && MathF.Abs(proj.M22) > 1e-4f)
                invProjY = 1f / proj.M22;
        }

        static Vector3 SrgbToLin(Vector3 c) => new(
            MathF.Pow(Math.Clamp(c.X, 0f, 1f), 2.2f),
            MathF.Pow(Math.Clamp(c.Y, 0f, 1f), 2.2f),
            MathF.Pow(Math.Clamp(c.Z, 0f, 1f), 2.2f));

        Span<Vector4> posRanges = stackalloc Vector4[4];
        Span<Vector4> colInts = stackalloc Vector4[4];
        uint lightCount = 0;

        if (s.LinkLights && s.LightScatterStrength > 0f && lights is { Count: > 0 })
        {
            var ordered = lights
                .Where(l => l.Intensity > 1e-3f &&
                            float.IsFinite(l.Position.X) && float.IsFinite(l.Position.Y) && float.IsFinite(l.Position.Z))
                .OrderBy(l => Vector3.DistanceSquared(l.Position, camPos))
                .Take(4);

            foreach (var l in ordered)
            {
                var range = float.IsFinite(l.Range) ? Math.Clamp(l.Range, 0.5f, 100f) : 6.0f;
                var intensity = Math.Clamp(l.Intensity, 0f, 20f);
                posRanges[(int)lightCount] = new Vector4(l.Position, range);
                colInts[(int)lightCount] = new Vector4(SrgbToLin(l.Color), intensity);
                lightCount++;
            }
        }

        var flags = HeightFogFlags.None;
        if (reversedZ) flags |= HeightFogFlags.ReversedZ;
        if (hasDepth) flags |= HeightFogFlags.HasDepth;
        if (isOrtho) flags |= HeightFogFlags.IsOrtho;
        if (lightCount > 0) flags |= HeightFogFlags.UseLights;
        if (s.NoiseAmount > 1e-4f) flags |= HeightFogFlags.UseNoise;

        var safeTime = float.IsFinite(timeSeconds) ? timeSeconds : 0f;
        var noiseTime = s.FreezeNoise ? s.NoisePhase : s.NoisePhase + safeTime * s.NoiseSpeed;

        return new HeightFogFrameParams
        {
            CamPos = camPos,
            StartDistance = s.StartDistance,
            CamRight = camRight,
            InvProjX = invProjX,
            CamUp = camUp,
            InvProjY = invProjY,
            CamForward = camForward,
            FarFogCap = s.FarFogCap,
            DepthScale = dScale,
            NearPlane = safeNear,
            FarPlane = safeFar,
            FogColorLin = SrgbToLin(s.FogColor),
            Density = s.Density,
            ScatterColorLin = SrgbToLin(s.ScatterColor),
            HeightDensity = s.HeightDensity,
            FloorY = s.FloorY,
            HeightFalloff = s.HeightFalloff,
            MaxOpacity = s.Enabled ? s.MaxOpacity : 0f,
            LightScatterStrength = s.LightScatterStrength,
            Anisotropy = s.Anisotropy,
            NoiseAmount = s.NoiseAmount,
            NoiseScale = s.NoiseScale,
            NoiseTime = noiseTime,
            Light0PosRange = posRanges[0],
            Light1PosRange = posRanges[1],
            Light2PosRange = posRanges[2],
            Light3PosRange = posRanges[3],
            Light0ColorInt = colInts[0],
            Light1ColorInt = colInts[1],
            Light2ColorInt = colInts[2],
            Light3ColorInt = colInts[3],
            Flags = (uint)flags,
            LightCount = lightCount,
            DebugView = (uint)s.DebugView,
        };
    }

    private static Vector3 SafeNorm(Vector3 v, Vector3 fallback)
    {
        var len = v.Length();
        return float.IsFinite(len) && len > 1e-5f ? v / len : fallback;
    }
}
