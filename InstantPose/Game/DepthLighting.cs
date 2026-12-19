using System.Numerics;
using System.Runtime.InteropServices;

namespace InstantPose.Game;

/// <summary>
/// Debug views of "Contact shadows &amp; rim". <see cref="NormalsOnly"/> and <see cref="RimOnly"/> come from the rim pass (Order 200),
/// the AO views from the AO pass (Order 110). The first four keep their values so older records keep loading.
/// </summary>
internal enum DepthLightDebugView
{
    Final = 0,
    NormalsOnly = 1,
    AOOnly = 2,
    RimOnly = 3,
    AoApplied = 4,
    AoMasks = 5,
    AoNormals = 6,
}

/// <summary>AO cost: slices, steps per side and the resolution it runs at (see <see cref="DepthLightingMath.AoQualityShape"/>).</summary>
internal enum AoQuality
{
    Performance = 0,
    Balanced = 1,
    Quality = 2,
}

/// <summary>
/// Debug prototype: where the AO is applied. <see cref="Off"/> darkens the final image at the end of the frame. The others
/// write it into the game's own half-resolution AO texture just before the game's opaque composite reads it, so the game
/// applies it to ambient light only and before glass, water, fog, VFX, bloom and tone mapping: <see cref="Replace"/> in
/// place of the game's SSAO, <see cref="Multiply"/> on top of it.
/// </summary>
internal enum AoMidFrameMode
{
    Off = 0,
    Replace = 1,
    Multiply = 2,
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

[Flags]
internal enum AoFlags : uint
{
    None = 0,
    ReversedZ = 1u << 0,
    HasDepth = 1u << 1,
    IsOrtho = 1u << 2,
    HalfRes = 1u << 3,
    UseGBufferNormals = 1u << 4,
    UseHairGBuffer = 1u << 5,
    HasSolidDepth = 1u << 6,
    HasAlbedo = 1u << 7,
    HasHairAlbedo = 1u << 8,
}

/// <summary>
/// Settings for contact shadows (screen-space AO with a visibility bitmask, Order 110) and the silhouette rim light (Order 200).
/// <see cref="Enabled"/> is the section's switch; <see cref="AoEnabled"/> and <see cref="RimEnabled"/> switch its two halves.
/// Pure C# compiled into both InstantPose and InstantPose.Tests.
/// </summary>
internal sealed record DepthLightingSettings
{
    public static readonly DepthLightingSettings Default = new();

    public bool Enabled { get; init; }

    public bool AoEnabled { get; init; } = true;
    /// <summary>Exponent on the visibility: 1 is the measured AO, above 1 deepens it.</summary>
    public float AoStrength { get; init; } = 1.0f;
    public float AoRadiusMeters { get; init; } = 0.60f;
    /// <summary>How deep an occluder is assumed to be behind its front face; thinner lets light past hair, fingers and poles.</summary>
    public float AoThicknessMeters { get; init; } = 0.25f;
    public AoQuality AoQuality { get; init; } = AoQuality.Balanced;
    public float AoFadeStartMeters { get; init; } = 25f;
    public float AoFadeEndMeters { get; init; } = 80f;
    public float AoProtectHighlights { get; init; } = 0.5f;
    public bool AoColoredBounce { get; init; } = true;
    /// <summary>How much AO hair receives where hair is in front of the body (0 none, 1 full).</summary>
    public float AoHairAmount { get; init; } = 0.5f;
    /// <summary>Debug prototype: write the AO into the game's AO texture mid-frame (see <see cref="AoMidFrameMode"/>). A test
    /// switch, not part of a look: effect records and presets don't carry it, so it starts Off every plugin load.</summary>
    public AoMidFrameMode AoMidFrame { get; init; } = AoMidFrameMode.Off;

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
        var fadeStart = ClampF(AoFadeStartMeters, 0.5f, 500f, 25f);
        return this with
        {
            AoStrength = ClampF(AoStrength, 0f, 2.0f, 1.0f),
            AoRadiusMeters = ClampF(AoRadiusMeters, 0.10f, 2.5f, 0.60f),
            AoThicknessMeters = ClampF(AoThicknessMeters, 0.02f, 1.5f, 0.25f),
            AoQuality = Enum.IsDefined(AoQuality) ? AoQuality : AoQuality.Balanced,
            AoFadeStartMeters = fadeStart,
            AoFadeEndMeters = ClampF(AoFadeEndMeters, fadeStart + 0.5f, 1000f, Math.Max(80f, fadeStart + 0.5f)),
            AoProtectHighlights = ClampF(AoProtectHighlights, 0f, 1f, 0.5f),
            AoHairAmount = ClampF(AoHairAmount, 0f, 1f, 0.5f),
            AoMidFrame = Enum.IsDefined(AoMidFrame) ? AoMidFrame : AoMidFrameMode.Off,
            RimIntensity = ClampF(RimIntensity, 0f, 4.0f, 0.85f),
            RimPower = ClampF(RimPower, 1.0f, 8.0f, 3.2f),
            RimColor = ClampColor(RimColor, Default.RimColor),
            RimAngleDegrees = float.IsFinite(RimAngleDegrees) ? ((RimAngleDegrees % 360f) + 360f) % 360f : 315f,
            RimElevationDegrees = ClampF(RimElevationDegrees, -60f, 80f, 20f),
            RimMaxDistance = ClampF(RimMaxDistance, 1f, 200f, 25f),
            DebugView = dbg,
        };
    }

    /// <summary>True for the debug views the AO pass draws.</summary>
    public static bool IsAoView(DepthLightDebugView v) =>
        v is DepthLightDebugView.AOOnly or DepthLightDebugView.AoApplied or DepthLightDebugView.AoMasks or DepthLightDebugView.AoNormals;

    /// <summary>True for the debug views the rim pass draws.</summary>
    public static bool IsRimView(DepthLightDebugView v) =>
        v is DepthLightDebugView.NormalsOnly or DepthLightDebugView.RimOnly;

    /// <summary>
    /// The mid-frame mode a frame uses: <see cref="AoMidFrame"/> while the AO draws in the final image, Off (the end-of-frame
    /// path) when the section or its AO is off, an AO or G-Buffer debug view shows instead, effects are bypassed, there is no
    /// depth, or Present is forced (the backbuffer-only diagnostic).
    /// </summary>
    public AoMidFrameMode EffectiveMidFrame(GBufferDebugView gbufferView, bool bypass, bool hasDepth, bool forcePresent) =>
        Enabled && AoEnabled && !IsAoView(DebugView) && gbufferView == GBufferDebugView.Final && !bypass && hasDepth && !forcePresent
            ? AoMidFrame
            : AoMidFrameMode.Off;
}

/// <summary>Contact shadow presets (AO fields only) and silhouette rim presets (rim fields only).</summary>
internal static class DepthLightingPresets
{
    public static readonly string[] AoNames = ["Contact", "Studio", "Grounded", "Clean"];
    public static readonly string[] RimNames = ["Editorial Rim", "Dramatic Backlight"];
    public static readonly string[] Names = [.. AoNames, .. RimNames];

    public static DepthLightingSettings? Apply(DepthLightingSettings current, string name) => name switch
    {
        // Tight contact under feet, hands and folds; thin occluders let light past hair and fingers.
        "Contact" => Ao(current, 1.20f, 0.25f, 0.08f, AoQuality.Balanced, 0.5f),
        "Studio" => Ao(current, 1.0f, 0.60f, 0.25f, AoQuality.Balanced, 0.5f),
        // Room-scale grounding for interiors: furniture and walls darken the floor near them.
        "Grounded" => Ao(current, 1.15f, 1.20f, 0.50f, AoQuality.Balanced, 0.5f),
        "Clean" => Ao(current, 0.70f, 0.60f, 0.25f, AoQuality.Quality, 0.9f),
        "Editorial Rim" => current with
        {
            RimEnabled = true,
            RimIntensity = 0.95f,
            RimPower = 3.4f,
            RimColor = new Vector3(0.84f, 0.92f, 1.0f),
        },
        "Dramatic Backlight" => current with
        {
            RimEnabled = true,
            RimIntensity = 1.85f,
            RimPower = 2.6f,
            RimColor = new Vector3(1.0f, 0.82f, 0.62f),
        },
        _ => null,
    };

    /// <summary>Every AO preset sets the same fields, so one never keeps another's leftovers.</summary>
    private static DepthLightingSettings Ao(DepthLightingSettings current, float strength, float radius, float thickness, AoQuality quality, float protect) =>
        current with
        {
            AoEnabled = true,
            AoStrength = strength,
            AoRadiusMeters = radius,
            AoThicknessMeters = thickness,
            AoQuality = quality,
            AoProtectHighlights = protect,
        };
}

/// <summary>160-byte constant buffer matching HLSL <c>DepthLightingConstants</c> (10 x float4) of the rim pass.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct DepthLightingFrameParams
{
    public Vector2 ScreenSize;
    public Vector2 InvScreenSize;

    public Vector2 DepthScale;
    public float InvProjX;
    public float InvProjY;

    public float NearPlane;
    public float FarPlane;
    public float ProjM11;
    public float NormalSharpness;

    public float RimIntensity;
    public float RimPower;
    public float RimMaxDistance;
    public float HairGBufScaleX;

    public Vector3 RimColorLin;
    public float HairGBufScaleY;

    public Vector3 RimDirView;
    public float ReservedF;

    public uint Flags;
    public uint DebugView;
    public uint ReservedU0;
    public uint ReservedU1;

    public Vector3 CamRight;
    public float GBufScaleX;

    public Vector3 CamUp;
    public float GBufScaleY;

    public Vector3 CamForward;
    public float ReservedF2;
}

/// <summary>176-byte constant buffer matching HLSL <c>AoConstants</c> (11 x float4) of the AO pass.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct AoFrameParams
{
    // Filled in by the pass: output size and AO target size.
    public Vector2 OutSize;
    public Vector2 InvOutSize;

    public Vector2 AoSize;
    public Vector2 InvAoSize;

    public Vector2 DepthScale;
    public float InvProjX;
    public float InvProjY;

    public float NearPlane;
    public float FarPlane;
    public float ProjM11;
    public float ProjM22;

    public float Strength;
    public float RadiusMeters;
    public float ThicknessMeters;
    public float HairAmount;

    public float FadeStartMeters;
    public float FadeEndMeters;
    public float ProtectHighlights;
    public float ColoredBounce;

    public uint Slices;
    public uint Steps;
    public uint Flags;
    public uint DebugView;

    public Vector3 CamRight;
    public float GBufScaleX;

    public Vector3 CamUp;
    public float GBufScaleY;

    public Vector3 CamForward;
    public float HairGBufScaleX;

    // Filled in by the pass: temporal accumulation state.
    public float NoiseIndex;
    public float TemporalBlend;
    public float HistoryValid;
    public float HairGBufScaleY;
}

internal static class DepthLightingMath
{
    /// <summary>Slices, steps per side and whether the AO runs at half the render resolution, for a quality level.</summary>
    public static (uint Slices, uint Steps, bool HalfRes) AoQualityShape(AoQuality q) => q switch
    {
        AoQuality.Performance => (2u, 4u, true),
        AoQuality.Quality => (3u, 8u, false),
        _ => (2u, 6u, false),
    };

    public static Vector3 AngleToViewDirection(float azimuthDeg, float elevDeg)
    {
        var az = azimuthDeg * (MathF.PI / 180f);
        var el = elevDeg * (MathF.PI / 180f);
        var cEl = MathF.Cos(el);
        // 0 deg = above/front-left-top in view space so Fresnel rim catches edges cleanly
        return Vector3.Normalize(new Vector3(MathF.Sin(az) * cEl, MathF.Sin(el), MathF.Cos(az) * cEl * 0.45f));
    }

    /// <summary>The rim pass's constants.</summary>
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
        var (safeNear, safeFar, dScale) = SafePlanes(nearPlane, farPlane, depthScale);
        var (projM11, _, invProjX, invProjY) = Projection(camera, w, h);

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

        var (camRight, camUp, camForward) = CameraBasis(camera);

        return new DepthLightingFrameParams
        {
            ScreenSize = new Vector2(w, h),
            InvScreenSize = new Vector2(1f / w, 1f / h),
            DepthScale = dScale,
            InvProjX = invProjX,
            InvProjY = invProjY,
            NearPlane = safeNear,
            FarPlane = safeFar,
            ProjM11 = projM11,
            NormalSharpness = 18.0f,
            RimIntensity = s.Enabled && s.RimEnabled ? s.RimIntensity : 0f,
            RimPower = s.RimPower,
            RimMaxDistance = s.RimMaxDistance,
            HairGBufScaleX = 1f,
            RimColorLin = rimColorLin,
            HairGBufScaleY = 1f,
            RimDirView = rimDirView,
            Flags = (uint)flags,
            DebugView = (uint)s.DebugView,
            CamRight = camRight,
            GBufScaleX = 1f,
            CamUp = camUp,
            GBufScaleY = 1f,
            CamForward = camForward,
        };
    }

    /// <summary>The AO pass's constants; the pass adds the target sizes, the G-Buffer scales and the temporal state.</summary>
    public static AoFrameParams BuildAo(
        DepthLightingSettings settings,
        uint width,
        uint height,
        float nearPlane,
        float farPlane,
        Vector2 depthScale,
        bool hasDepth,
        bool reversedZ,
        bool isOrtho,
        (Matrix4x4 View, Matrix4x4 Projection)? camera)
    {
        var s = settings.Sanitize();
        var w = Math.Max(1u, width);
        var h = Math.Max(1u, height);
        var (safeNear, safeFar, dScale) = SafePlanes(nearPlane, farPlane, depthScale);
        var (projM11, projM22, invProjX, invProjY) = Projection(camera, w, h);
        var (slices, steps, halfRes) = AoQualityShape(s.AoQuality);

        var flags = AoFlags.None;
        if (reversedZ) flags |= AoFlags.ReversedZ;
        if (hasDepth) flags |= AoFlags.HasDepth;
        if (isOrtho) flags |= AoFlags.IsOrtho;
        if (halfRes) flags |= AoFlags.HalfRes;

        var (camRight, camUp, camForward) = CameraBasis(camera);
        var on = s.Enabled && (s.AoEnabled || DepthLightingSettings.IsAoView(s.DebugView));

        return new AoFrameParams
        {
            OutSize = new Vector2(w, h),
            InvOutSize = new Vector2(1f / w, 1f / h),
            AoSize = new Vector2(w, h),
            InvAoSize = new Vector2(1f / w, 1f / h),
            DepthScale = dScale,
            InvProjX = invProjX,
            InvProjY = invProjY,
            NearPlane = safeNear,
            FarPlane = safeFar,
            ProjM11 = projM11,
            ProjM22 = projM22,
            Strength = on ? s.AoStrength : 0f,
            RadiusMeters = s.AoRadiusMeters,
            ThicknessMeters = s.AoThicknessMeters,
            HairAmount = s.AoHairAmount,
            FadeStartMeters = s.AoFadeStartMeters,
            FadeEndMeters = s.AoFadeEndMeters,
            ProtectHighlights = s.AoProtectHighlights,
            ColoredBounce = s.AoColoredBounce ? 1f : 0f,
            Slices = slices,
            Steps = steps,
            Flags = (uint)flags,
            DebugView = (uint)s.DebugView,
            CamRight = camRight,
            GBufScaleX = 1f,
            CamUp = camUp,
            GBufScaleY = 1f,
            CamForward = camForward,
            HairGBufScaleX = 1f,
            NoiseIndex = 0f,
            TemporalBlend = 1f,
            HistoryValid = 0f,
            HairGBufScaleY = 1f,
        };
    }

    private static (float Near, float Far, Vector2 DepthScale) SafePlanes(float nearPlane, float farPlane, Vector2 depthScale)
    {
        var safeNear = float.IsFinite(nearPlane) && nearPlane > 1e-4f ? nearPlane : 0.1f;
        var safeFar = float.IsFinite(farPlane) && farPlane > safeNear ? farPlane : 1000f;
        var dScale = new Vector2(
            float.IsFinite(depthScale.X) && depthScale.X > 0.01f ? Math.Clamp(depthScale.X, 0.05f, 1f) : 1f,
            float.IsFinite(depthScale.Y) && depthScale.Y > 0.01f ? Math.Clamp(depthScale.Y, 0.05f, 1f) : 1f);
        return (safeNear, safeFar, dScale);
    }

    private static (float M11, float M22, float InvProjX, float InvProjY) Projection((Matrix4x4 View, Matrix4x4 Projection)? camera, uint w, uint h)
    {
        var m11 = 1.732f;
        var m22 = m11 * ((float)w / h);
        if (camera is { Projection: var proj })
        {
            if (float.IsFinite(proj.M11) && MathF.Abs(proj.M11) > 1e-4f)
                m11 = proj.M11;
            if (float.IsFinite(proj.M22) && MathF.Abs(proj.M22) > 1e-4f)
                m22 = proj.M22;
        }
        return (m11, m22, 1f / m11, 1f / m22);
    }

    private static (Vector3 Right, Vector3 Up, Vector3 Forward) CameraBasis((Matrix4x4 View, Matrix4x4 Projection)? camera)
    {
        var camRight = Vector3.UnitX;
        var camUp = Vector3.UnitY;
        var camForward = -Vector3.UnitZ;
        if (camera is { View: var cv } && Matrix4x4.Invert(cv, out var invCam))
        {
            camRight = SafeNorm(new Vector3(invCam.M11, invCam.M12, invCam.M13), Vector3.UnitX);
            camUp = SafeNorm(new Vector3(invCam.M21, invCam.M22, invCam.M23), Vector3.UnitY);
            camForward = SafeNorm(new Vector3(-invCam.M31, -invCam.M32, -invCam.M33), -Vector3.UnitZ);
        }
        return (camRight, camUp, camForward);
    }

    private static Vector3 SafeNorm(Vector3 v, Vector3 fallback)
    {
        var len = v.Length();
        return float.IsFinite(len) && len > 1e-5f ? v / len : fallback;
    }

    private static Vector3 GameCameraPos(Matrix4x4 view) =>
        Matrix4x4.Invert(view, out var inv) ? inv.Translation : Vector3.Zero;
}
