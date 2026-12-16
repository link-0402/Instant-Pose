using System.Numerics;
using System.Runtime.InteropServices;

namespace InstantPose.Game;

internal enum ShaderLightType
{
    Point = 0,
    Spot = 1,
    AreaSoftbox = 2,
}

internal enum ShaderLightDebugView
{
    Final = 0,
    LightingOnly = 1,
    ShadowsOnly = 2,
}

[Flags]
internal enum ShaderLightsFlags : uint
{
    None = 0,
    ReversedZ = 1u << 0,
    HasDepth = 1u << 1,
    IsOrtho = 1u << 2,
    HasGBuffer = 1u << 3,
    HasSolidDepth = 1u << 4,
    HasHairGBuffer = 1u << 5,
}

internal readonly record struct ShaderLightInput(
    ShaderLightType Type,
    Vector3 Position,
    Vector3 Direction,
    Vector3 Color,
    float Intensity,
    float Range,
    float SpotInnerDeg = 25f,
    float SpotOuterDeg = 55f,
    float SoftboxRadius = 0.35f);

/// <summary>
/// Individual shader-evaluated PBR light descriptor (Point, Spot, or Area Softbox).
/// </summary>
internal sealed record ShaderLightItem
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; init; } = "Light";
    public bool Enabled { get; init; } = true;
    public ShaderLightType Type { get; init; } = ShaderLightType.Point;
    public Vector3 Position { get; init; } = Vector3.Zero;
    public Vector3 Direction { get; init; } = new(0f, -0.35f, -0.94f);
    public Vector3 Color { get; init; } = Vector3.One;
    public float Intensity { get; init; } = 3.0f;
    public float Range { get; init; } = 8.0f;
    public float SpotInnerDeg { get; init; } = 22.0f;
    public float SpotOuterDeg { get; init; } = 48.0f;
    public float SoftboxRadius { get; init; } = 0.35f;
    public float SpecularScale { get; init; } = 1.0f;
    public bool CastShadows { get; init; } = true;

    public ShaderLightItem Sanitize(int fallbackIndex = 1)
    {
        static float ClampF(float v, float min, float max, float fb) =>
            float.IsFinite(v) ? Math.Clamp(v, min, max) : fb;
        static Vector3 ClampV3(Vector3 v, Vector3 fb) => new(
            ClampF(v.X, -5000f, 5000f, fb.X),
            ClampF(v.Y, -5000f, 5000f, fb.Y),
            ClampF(v.Z, -5000f, 5000f, fb.Z));
        static Vector3 ClampCol(Vector3 c, Vector3 fb) => new(
            ClampF(c.X, 0f, 1f, fb.X),
            ClampF(c.Y, 0f, 1f, fb.Y),
            ClampF(c.Z, 0f, 1f, fb.Z));

        var dir = ClampV3(Direction, new Vector3(0f, -0.35f, -0.94f));
        var dLen = dir.Length();
        dir = dLen > 1e-4f ? dir / dLen : new Vector3(0f, -0.35f, -0.94f);

        var inner = ClampF(SpotInnerDeg, 1f, 85f, 22f);
        var outer = ClampF(SpotOuterDeg, inner + 1f, 89f, Math.Max(inner + 8f, 48f));
        var cleanId = string.IsNullOrWhiteSpace(Id) ? $"l{fallbackIndex}" : Id.Trim();
        var cleanName = string.IsNullOrWhiteSpace(Name) ? $"Light {fallbackIndex}" : Name.Trim();
        if (cleanName.Length > 40) cleanName = cleanName[..40];

        return this with
        {
            Id = cleanId,
            Name = cleanName,
            Type = Enum.IsDefined(Type) ? Type : ShaderLightType.Point,
            Position = ClampV3(Position, Vector3.Zero),
            Direction = dir,
            Color = ClampCol(Color, Vector3.One),
            Intensity = ClampF(Intensity, 0f, 60f, 3.0f),
            Range = ClampF(Range, 0.25f, 100f, 8.0f),
            SpotInnerDeg = inner,
            SpotOuterDeg = outer,
            SoftboxRadius = ClampF(SoftboxRadius, 0.02f, 4.0f, 0.35f),
            SpecularScale = ClampF(SpecularScale, 0f, 4.0f, 1.0f),
        };
    }
}

/// <summary>
/// Settings for Unlimited G-Buffer Shader PBR Lights (Order 120, up to 24 lights).
/// Pure C# compiled into both InstantPose and InstantPose.Tests.
/// </summary>
internal sealed record ShaderLightsSettings
{
    public const int MaxLights = 24;
    public static readonly ShaderLightsSettings Default = new();

    public bool Enabled { get; init; }
    public bool IncludeNativeLights { get; init; }
    public float GlobalIntensity { get; init; } = 1.0f;
    public float ShadowStrength { get; init; } = 0.85f;
    public float ShadowDistance { get; init; } = 1.25f;
    public float ShadowBias { get; init; } = 0.03f;
    public float SssWrap { get; init; } = 0.28f;
    public float RoughnessOverride { get; init; } // 0 = use G-Buffer RT1.g, >0 overrides minimum smoothness
    public ShaderLightDebugView DebugView { get; init; } = ShaderLightDebugView.Final;
    public ShaderLightItem[] Lights { get; init; } = [];

    public ShaderLightsSettings Sanitize()
    {
        static float ClampF(float v, float min, float max, float fb) =>
            float.IsFinite(v) ? Math.Clamp(v, min, max) : fb;

        var rawLights = Lights ?? [];
        var cleanCount = Math.Min(rawLights.Length, MaxLights);
        var cleanLights = new ShaderLightItem[cleanCount];
        for (var i = 0; i < cleanCount; i++)
            cleanLights[i] = (rawLights[i] ?? new ShaderLightItem()).Sanitize(i + 1);

        return this with
        {
            GlobalIntensity = ClampF(GlobalIntensity, 0f, 5.0f, 1.0f),
            ShadowStrength = ClampF(ShadowStrength, 0f, 1.0f, 0.85f),
            ShadowDistance = ClampF(ShadowDistance, 0.10f, 6.0f, 1.25f),
            ShadowBias = ClampF(ShadowBias, 0.002f, 0.25f, 0.03f),
            SssWrap = ClampF(SssWrap, 0f, 0.80f, 0.28f),
            RoughnessOverride = ClampF(RoughnessOverride, 0f, 1.0f, 0f),
            DebugView = Enum.IsDefined(DebugView) ? DebugView : ShaderLightDebugView.Final,
            Lights = cleanLights,
        };
    }
}

internal static class ShaderLightsPresets
{
    public static readonly string[] Names = ["Three-Point Studio", "Neon Cyber Rim", "Warm Key Softbox"];

    public static ShaderLightItem[] BuildThreePoint(Vector3 anchor, Vector3 camForward)
    {
        var fwd = new Vector3(camForward.X, 0f, camForward.Z);
        fwd = fwd.LengthSquared() > 1e-4f ? Vector3.Normalize(fwd) : -Vector3.UnitZ;
        var right = Vector3.Normalize(Vector3.Cross(fwd, Vector3.UnitY));
        var back = -fwd;

        var keyPos = anchor + right * 1.45f + back * 1.65f + Vector3.UnitY * 1.85f;
        var fillPos = anchor - right * 1.80f + back * 1.40f + Vector3.UnitY * 1.25f;
        var rimPos = anchor - right * 0.85f + fwd * 1.60f + Vector3.UnitY * 2.05f;

        return
        [
            new ShaderLightItem
            {
                Id = "key", Name = "Studio Key", Type = ShaderLightType.AreaSoftbox,
                Position = keyPos, Direction = Vector3.Normalize(anchor + Vector3.UnitY * 1.0f - keyPos),
                Color = new Vector3(1.0f, 0.94f, 0.86f), Intensity = 4.5f, Range = 9.0f, SoftboxRadius = 0.55f, CastShadows = true,
            },
            new ShaderLightItem
            {
                Id = "fill", Name = "Cool Fill", Type = ShaderLightType.Point,
                Position = fillPos, Direction = Vector3.Normalize(anchor + Vector3.UnitY * 0.9f - fillPos),
                Color = new Vector3(0.74f, 0.86f, 1.0f), Intensity = 2.0f, Range = 8.0f, SoftboxRadius = 0.70f, CastShadows = false,
            },
            new ShaderLightItem
            {
                Id = "rim", Name = "Warm Rim", Type = ShaderLightType.Spot,
                Position = rimPos, Direction = Vector3.Normalize(anchor + Vector3.UnitY * 1.2f - rimPos),
                Color = new Vector3(1.0f, 0.82f, 0.62f), Intensity = 5.5f, Range = 9.0f, SpotInnerDeg = 18f, SpotOuterDeg = 42f, CastShadows = true,
            },
        ];
    }

    public static ShaderLightsSettings? Apply(ShaderLightsSettings current, string name, Vector3 anchor, Vector3 camForward)
    {
        var fwd = new Vector3(camForward.X, 0f, camForward.Z);
        fwd = fwd.LengthSquared() > 1e-4f ? Vector3.Normalize(fwd) : -Vector3.UnitZ;
        var right = Vector3.Normalize(Vector3.Cross(fwd, Vector3.UnitY));
        var back = -fwd;

        return name switch
        {
            "Three-Point Studio" => current with
            {
                Enabled = true,
                GlobalIntensity = 1.0f,
                Lights = BuildThreePoint(anchor, camForward),
            },
            "Neon Cyber Rim" => current with
            {
                Enabled = true,
                GlobalIntensity = 1.15f,
                Lights =
                [
                    new ShaderLightItem
                    {
                        Id = "cyan", Name = "Cyan Key", Type = ShaderLightType.Spot,
                        Position = anchor - right * 1.55f + back * 1.40f + Vector3.UnitY * 1.65f,
                        Direction = Vector3.Normalize(anchor + Vector3.UnitY * 1.05f - (anchor - right * 1.55f + back * 1.40f + Vector3.UnitY * 1.65f)),
                        Color = new Vector3(0.22f, 0.88f, 1.0f), Intensity = 5.5f, Range = 9f, SpotInnerDeg = 20f, SpotOuterDeg = 48f,
                    },
                    new ShaderLightItem
                    {
                        Id = "magenta", Name = "Magenta Rim", Type = ShaderLightType.Spot,
                        Position = anchor + right * 1.35f + fwd * 1.35f + Vector3.UnitY * 1.75f,
                        Direction = Vector3.Normalize(anchor + Vector3.UnitY * 1.10f - (anchor + right * 1.35f + fwd * 1.35f + Vector3.UnitY * 1.75f)),
                        Color = new Vector3(1.0f, 0.25f, 0.72f), Intensity = 6.0f, Range = 9f, SpotInnerDeg = 18f, SpotOuterDeg = 46f,
                    },
                ],
            },
            "Warm Key Softbox" => current with
            {
                Enabled = true,
                GlobalIntensity = 1.0f,
                Lights =
                [
                    new ShaderLightItem
                    {
                        Id = "softbox", Name = "Key Softbox", Type = ShaderLightType.AreaSoftbox,
                        Position = anchor + right * 1.30f + back * 1.50f + Vector3.UnitY * 1.75f,
                        Direction = Vector3.Normalize(anchor + Vector3.UnitY * 1.0f - (anchor + right * 1.30f + back * 1.50f + Vector3.UnitY * 1.75f)),
                        Color = new Vector3(1.0f, 0.90f, 0.76f), Intensity = 5.2f, Range = 10f, SoftboxRadius = 0.75f,
                    },
                ],
            },
            _ => null,
        };
    }
}

/// <summary>1680-byte constant buffer matching HLSL <c>ShaderLightsConstants</c> (9 float4 + 24 x 64-byte lights).</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct ShaderLightsFrameParams
{
    public Vector2 ScreenSize;
    public Vector2 InvScreenSize;

    public Vector2 DepthScale;
    public Vector2 GBufScale;

    public float InvProjX;
    public float InvProjY;
    public float ProjM11;
    public float ProjM22;

    public float NearPlane;
    public float FarPlane;
    public float ShadowStrength;
    public float ShadowDistance;

    public Vector3 CamPos;
    public float ShadowBias;

    public Vector3 CamRight;
    public float SssWrap;

    public Vector3 CamUp;
    public float RoughnessOverride;

    public Vector3 CamForward;
    public float GlobalIntensity;

    public uint LightCount;
    public uint Flags;
    public uint DebugView;
    public float Reserved0;

    public fixed float Lights[ShaderLightsSettings.MaxLights * 16];
}

internal static unsafe class ShaderLightsMath
{
    public static ShaderLightsFrameParams Build(
        ShaderLightsSettings settings,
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
        (Matrix4x4 View, Matrix4x4 Projection)? camera,
        IReadOnlyList<ShaderLightInput>? nativeLights = null)
    {
        var s = settings.Sanitize();
        var w = Math.Max(1u, width);
        var h = Math.Max(1u, height);
        var safeNear = float.IsFinite(nearPlane) && nearPlane > 1e-4f ? nearPlane : 0.1f;
        var safeFar = float.IsFinite(farPlane) && farPlane > safeNear ? farPlane : 1000f;
        var dScale = ClampScale(depthScale);
        var gScale = ClampScale(gbufScale);

        var camPos = Vector3.Zero;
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
                camPos = invV.Translation;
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

        var flags = ShaderLightsFlags.None;
        if (reversedZ) flags |= ShaderLightsFlags.ReversedZ;
        if (hasDepth) flags |= ShaderLightsFlags.HasDepth;
        if (isOrtho) flags |= ShaderLightsFlags.IsOrtho;
        if (hasGBuffer) flags |= ShaderLightsFlags.HasGBuffer;

        var cb = new ShaderLightsFrameParams
        {
            ScreenSize = new Vector2(w, h),
            InvScreenSize = new Vector2(1f / w, 1f / h),
            DepthScale = dScale,
            GBufScale = gScale,
            InvProjX = invProjX,
            InvProjY = invProjY,
            ProjM11 = projM11,
            ProjM22 = projM22,
            NearPlane = safeNear,
            FarPlane = safeFar,
            ShadowStrength = s.ShadowStrength,
            ShadowDistance = s.ShadowDistance,
            CamPos = camPos,
            ShadowBias = s.ShadowBias,
            CamRight = camRight,
            SssWrap = s.SssWrap,
            CamUp = camUp,
            RoughnessOverride = s.RoughnessOverride,
            CamForward = camForward,
            GlobalIntensity = s.Enabled ? s.GlobalIntensity : 0f,
            Flags = (uint)flags,
            DebugView = (uint)s.DebugView,
        };

        uint count = 0;
        for (var i = 0; i < s.Lights.Length && count < ShaderLightsSettings.MaxLights; i++)
        {
            var l = s.Lights[i];
            if (!l.Enabled || l.Intensity <= 1e-4f)
                continue;
            WriteLight(&cb, (int)count, l.Type, l.Position, l.Direction, l.Color, l.Intensity, l.Range,
                l.SpotInnerDeg, l.SpotOuterDeg, l.SoftboxRadius, l.SpecularScale, l.CastShadows);
            count++;
        }

        if (s.IncludeNativeLights && nativeLights is { Count: > 0 })
        {
            for (var i = 0; i < nativeLights.Count && count < ShaderLightsSettings.MaxLights; i++)
            {
                var nl = nativeLights[i];
                if (nl.Intensity <= 1e-4f)
                    continue;
                WriteLight(&cb, (int)count, nl.Type, nl.Position, nl.Direction, nl.Color, nl.Intensity,
                    Math.Clamp(nl.Range, 0.25f, 100f), nl.SpotInnerDeg, nl.SpotOuterDeg, nl.SoftboxRadius, 1.0f, true);
                count++;
            }
        }

        cb.LightCount = count;
        return cb;
    }

    private static void WriteLight(
        ShaderLightsFrameParams* cb,
        int index,
        ShaderLightType type,
        Vector3 pos,
        Vector3 dir,
        Vector3 colorSrgb,
        float intensity,
        float range,
        float innerDeg,
        float outerDeg,
        float softboxRadius,
        float specScale,
        bool castShadows)
    {
        var d = SafeNorm(dir, -Vector3.UnitZ);
        var inner = Math.Clamp(innerDeg, 1f, 85f);
        var outer = Math.Clamp(outerDeg, inner + 1f, 89f);
        var cosInner = MathF.Cos(inner * (MathF.PI / 180f));
        var cosOuter = MathF.Cos(outer * (MathF.PI / 180f));
        var packedSpecShadow = castShadows ? Math.Clamp(specScale, 0f, 4f) : (-10f - Math.Clamp(specScale, 0f, 4f));

        var o = index * 16;
        cb->Lights[o + 0] = pos.X;
        cb->Lights[o + 1] = pos.Y;
        cb->Lights[o + 2] = pos.Z;
        cb->Lights[o + 3] = range;

        cb->Lights[o + 4] = d.X;
        cb->Lights[o + 5] = d.Y;
        cb->Lights[o + 6] = d.Z;
        cb->Lights[o + 7] = (float)(int)type;

        cb->Lights[o + 8] = MathF.Pow(Math.Clamp(colorSrgb.X, 0f, 1f), 2.2f);
        cb->Lights[o + 9] = MathF.Pow(Math.Clamp(colorSrgb.Y, 0f, 1f), 2.2f);
        cb->Lights[o + 10] = MathF.Pow(Math.Clamp(colorSrgb.Z, 0f, 1f), 2.2f);
        cb->Lights[o + 11] = intensity;

        cb->Lights[o + 12] = cosInner;
        cb->Lights[o + 13] = cosOuter;
        cb->Lights[o + 14] = Math.Clamp(softboxRadius, 0.02f, 4f);
        cb->Lights[o + 15] = packedSpecShadow;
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
