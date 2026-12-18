using System.Numerics;
using System.Runtime.InteropServices;

namespace InstantPose.Game;

internal enum DropShadowDebugView
{
    Final = 0,
    Matte = 1,
}

[Flags]
internal enum DropShadowFlags : uint
{
    None = 0,
    ReversedZ = 1u << 0,
    HasDepth = 1u << 1,
    BehindSubjectOnly = 1u << 2,
    /// <summary>Outline with no softness: the soft blur is skipped and the composite thresholds the dilated field itself (crisp edge).</summary>
    OutlineRemapComposite = 1u << 3,
    /// <summary>Outline with softness: the first soft-blur pass thresholds each tap of the dilated field.</summary>
    OutlineRemapTaps = 1u << 4,
}

/// <summary>
/// Settings for the Drop Shadow stage (Order 350): a soft 2D offset shadow of the chosen GPose actors, drawn behind them, keyed in world space.
/// Pure C# compiled into both InstantPose and InstantPose.Tests.
/// </summary>
internal sealed record DropShadowSettings
{
    /// <summary>The default angle: down-right on screen (<see cref="DropShadowMath.Direction"/>: 0 = right, 90 = down).</summary>
    public const float DefaultAngleDegrees = 45f;

    public static readonly DropShadowSettings Default = new();

    public bool Enabled { get; init; }
    public Vector3 Color { get; init; } = Vector3.Zero;
    public float Opacity { get; init; } = 0.6f;
    public float AngleDegrees { get; init; } = DefaultAngleDegrees;
    public float DistanceMeters { get; init; } = 0.15f;
    public float SoftnessMeters { get; init; } = 0.04f;

    /// <summary>How far the shadow grows evenly around the actor (0 = none); with distance and softness 0 it is a crisp outline.</summary>
    public float OutlineMeters { get; init; }

    public float MarginMeters { get; init; } = 0.20f;
    public float FloorOffsetMeters { get; init; } = 0.02f;
    public bool BehindSubjectOnly { get; init; } = true;
    public DropShadowDebugView DebugView { get; init; } = DropShadowDebugView.Final;

    public DropShadowSettings Sanitize()
    {
        static float ClampF(float v, float min, float max, float fallback) =>
            float.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;

        return this with
        {
            Color = new Vector3(ClampF(Color.X, 0f, 1f, 0f), ClampF(Color.Y, 0f, 1f, 0f), ClampF(Color.Z, 0f, 1f, 0f)),
            Opacity = ClampF(Opacity, 0f, 1f, 0.6f),
            AngleDegrees = ClampF(AngleDegrees, 0f, 360f, DefaultAngleDegrees),
            DistanceMeters = ClampF(DistanceMeters, 0f, 2f, 0.15f),
            SoftnessMeters = ClampF(SoftnessMeters, 0f, 0.5f, 0.04f),
            OutlineMeters = ClampF(OutlineMeters, 0f, 0.30f, 0f),
            MarginMeters = ClampF(MarginMeters, 0f, 1f, 0.20f),
            FloorOffsetMeters = ClampF(FloorOffsetMeters, -0.5f, 0.5f, 0.02f),
            DebugView = Enum.IsDefined(DebugView) ? DebugView : DropShadowDebugView.Final,
        };
    }
}

/// <summary>
/// Up to <see cref="Max"/> subject boxes resolved on the framework thread: each a world-axis box (Min.w holds the actor's feet Y).
/// Blittable with no arrays, so the render thread's copy of <see cref="Graphics.PostFxFrameData"/> carries it safely.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct DropShadowSubjects
{
    public const int Max = 4;

    public Vector4 Box0Min, Box1Min, Box2Min, Box3Min;
    public Vector4 Box0Max, Box1Max, Box2Max, Box3Max;
    public int Count;

    /// <summary>Adds a box; false (nothing added) when all four are taken or a value isn't finite.</summary>
    public bool Add(Vector3 min, Vector3 max, float feetY)
    {
        if (Count >= Max || !Finite(min) || !Finite(max) || !float.IsFinite(feetY))
            return false;
        var lo = new Vector4(Vector3.Min(min, max), feetY);
        var hi = new Vector4(Vector3.Max(min, max), 0f);
        switch (Count)
        {
            case 0: Box0Min = lo; Box0Max = hi; break;
            case 1: Box1Min = lo; Box1Max = hi; break;
            case 2: Box2Min = lo; Box2Max = hi; break;
            default: Box3Min = lo; Box3Max = hi; break;
        }
        Count++;
        return true;
    }

    public readonly (Vector4 Min, Vector4 Max) Box(int index) => index switch
    {
        0 => (Box0Min, Box0Max),
        1 => (Box1Min, Box1Max),
        2 => (Box2Min, Box2Max),
        _ => (Box3Min, Box3Max),
    };

    private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}

/// <summary>288-byte (<see cref="SizeBytes"/>) constant buffer matching HLSL <c>DropShadowConstants</c> (18 x float4).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct DropShadowFrameParams
{
    public const int SizeBytes = 288;

    public Vector2 ScreenSize;
    public Vector2 InvScreenSize;

    public Vector2 DepthScale;
    public float NearPlane;
    public float FarPlane;

    public Vector3 CamPos;
    public float Opacity;

    public Vector3 CamRight;
    public float InvProjX;

    public Vector3 CamUp;
    public float InvProjY;

    public Vector3 CamForward;
    public float BlurSigmaPx;

    public Vector2 OffsetUv;
    public float BehindBiasMeters;
    public float EdgeFeatherMeters;

    public Vector3 ColorLinear;
    public float FloorFeatherMeters;

    public Vector4 Box0Min;
    public Vector4 Box1Min;
    public Vector4 Box2Min;
    public Vector4 Box3Min;

    public Vector4 Box0Max;
    public Vector4 Box1Max;
    public Vector4 Box2Max;
    public Vector4 Box3Max;

    public uint Flags;
    public uint BoxCount;
    public uint DebugView;
    public uint Reserved;

    /// <summary>The outline's dilation blur sigma (half-res px; 0 = no outline, no extra passes), its threshold and remap slope.</summary>
    public float DilateSigmaPx;
    public float OutlineThreshold;
    public float OutlineSlope;
    public float OutlineReserved;
}

internal static class DropShadowMath
{
    /// <summary>Soft edge of a subject box (signed distance, metres).</summary>
    public const float EdgeFeatherMeters = 0.03f;

    /// <summary>Soft edge of a box's floor cut (metres).</summary>
    public const float FloorFeatherMeters = 0.02f;

    /// <summary>A pixel this much nearer than the shadowing subject (metres) still receives the shadow with "only behind the subject".</summary>
    public const float BehindBiasMeters = 0.25f;

    /// <summary>
    /// Blur cap in half-res pixels. The separable blur takes a fixed 33 taps spread over +-3 sigma, so its step grows with sigma; past about
    /// 48 px the taps sit 9 px apart and a hard silhouette starts to band, so the softness stops there.
    /// </summary>
    public const float MaxBlurSigmaHalfPx = 48f;

    /// <summary>
    /// Outline cap in half-res pixels. The outline is a Gaussian blur of the matte thresholded at its 2-sigma contour (sigma = width / 2),
    /// and that blur shares <see cref="MaxBlurSigmaHalfPx"/>, so the width stops at twice it.
    /// </summary>
    public const float MaxOutlineHalfPx = 2f * MaxBlurSigmaHalfPx;

    /// <summary>A Gaussian-blurred straight edge's value 2 sigma outside it, 0.5 * erfc(sqrt 2): the outline's threshold.</summary>
    public const float OutlineThreshold = 0.022750132f;

    /// <summary>The standard normal density at 2, phi(2): the blurred edge's gradient there is this / sigma per pixel.</summary>
    public const float OutlineEdgeDensity = 0.053990967f;

    /// <summary>Below this soft sigma (half-res px) an outline skips the soft blur and the composite thresholds it itself, crisp at full res.</summary>
    public const float CrispSoftSigmaHalfPx = 0.75f;

    /// <summary>Longest shadow offset, as a fraction of the screen height.</summary>
    public const float MaxOffsetScreenHeights = 0.5f;

    /// <summary>The fallback box when an actor's skeleton can't be read: this far out from the feet in X and Z, and this tall, times its scale.</summary>
    public const float DefaultBoxHalfWidth = 0.6f;
    public const float DefaultBoxHeight = 2.2f;

    /// <summary>The screen direction (pixels, y down) of <paramref name="angleDegrees"/>: 0 = right, 90 = down, 180 = left, 270 = up.</summary>
    public static Vector2 Direction(float angleDegrees)
    {
        var a = (float.IsFinite(angleDegrees) ? angleDegrees : DropShadowSettings.DefaultAngleDegrees) * (MathF.PI / 180f);
        return new Vector2(MathF.Cos(a), MathF.Sin(a));
    }

    /// <summary>The world-axis box around the finite <paramref name="worldBones"/>, grown by <paramref name="marginMeters"/>; null with none.</summary>
    public static (Vector3 Min, Vector3 Max)? BoundsFromBones(ReadOnlySpan<Vector3> worldBones, float marginMeters)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        var any = false;
        foreach (var b in worldBones)
        {
            if (!float.IsFinite(b.X) || !float.IsFinite(b.Y) || !float.IsFinite(b.Z))
                continue;
            min = Vector3.Min(min, b);
            max = Vector3.Max(max, b);
            any = true;
        }
        if (!any)
            return null;
        var margin = new Vector3(float.IsFinite(marginMeters) ? Math.Clamp(marginMeters, 0f, 1f) : 0f);
        return (min - margin, max + margin);
    }

    /// <summary>The fallback box standing on <paramref name="feet"/>: +-0.6 m in X and Z and 0 to 2.2 m in Y, times the actor's scale.</summary>
    public static (Vector3 Min, Vector3 Max) DefaultBox(Vector3 feet, Vector3 scale)
    {
        static float S(float v) => float.IsFinite(v) && MathF.Abs(v) > 1e-3f ? MathF.Abs(v) : 1f;
        var half = new Vector3(DefaultBoxHalfWidth * S(scale.X), 0f, DefaultBoxHalfWidth * S(scale.Z));
        return (feet - half, feet + half + new Vector3(0f, DefaultBoxHeight * S(scale.Y), 0f));
    }

    /// <summary>
    /// The pass constants. Distance and softness go from metres to screen at one reference distance: the view depth of the first box centre in
    /// front of the camera (at least the near plane), through the projection's vertical scale on both axes so the angle is true on screen.
    /// Inactive (no boxes, opacity 0) when the effect is off, there are no boxes, no depth, no camera, the camera is orthographic or every box
    /// centre is behind it.
    /// </summary>
    public static DropShadowFrameParams Build(
        DropShadowSettings settings,
        in DropShadowSubjects subjects,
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
        var safeNear = float.IsFinite(nearPlane) && nearPlane > 1e-4f ? nearPlane : 0.1f;
        var safeFar = float.IsFinite(farPlane) && farPlane > safeNear ? farPlane : 1000f;
        var dScale = new Vector2(
            float.IsFinite(depthScale.X) && depthScale.X > 0.01f ? Math.Clamp(depthScale.X, 0.05f, 1f) : 1f,
            float.IsFinite(depthScale.Y) && depthScale.Y > 0.01f ? Math.Clamp(depthScale.Y, 0.05f, 1f) : 1f);

        static Vector3 SrgbToLin(Vector3 c) => new(
            MathF.Pow(Math.Clamp(c.X, 0f, 1f), 2.2f),
            MathF.Pow(Math.Clamp(c.Y, 0f, 1f), 2.2f),
            MathF.Pow(Math.Clamp(c.Z, 0f, 1f), 2.2f));

        var flags = DropShadowFlags.None;
        if (reversedZ) flags |= DropShadowFlags.ReversedZ;
        if (hasDepth) flags |= DropShadowFlags.HasDepth;
        if (s.BehindSubjectOnly) flags |= DropShadowFlags.BehindSubjectOnly;

        var p = new DropShadowFrameParams
        {
            ScreenSize = new Vector2(w, h),
            InvScreenSize = new Vector2(1f / w, 1f / h),
            DepthScale = dScale,
            NearPlane = safeNear,
            FarPlane = safeFar,
            CamRight = Vector3.UnitX,
            CamUp = Vector3.UnitY,
            CamForward = -Vector3.UnitZ,
            InvProjX = 1f,
            InvProjY = 1f,
            BehindBiasMeters = BehindBiasMeters,
            EdgeFeatherMeters = EdgeFeatherMeters,
            ColorLinear = SrgbToLin(s.Color),
            FloorFeatherMeters = FloorFeatherMeters,
            Flags = (uint)flags,
            DebugView = (uint)s.DebugView,
        };

        var count = Math.Clamp(subjects.Count, 0, DropShadowSubjects.Max);
        if (!s.Enabled || s.Opacity <= 0f || count == 0 || !hasDepth || isOrtho || camera is not { View: var view, Projection: var proj })
            return p;
        if (!Matrix4x4.Invert(view, out var invV) || !float.IsFinite(proj.M22) || MathF.Abs(proj.M22) < 1e-4f)
            return p;

        // The reference is the first box whose centre is in front of the camera, so one actor behind it doesn't switch the shadow off.
        var refDepth = 0f;
        for (var i = 0; i < count && refDepth <= 0f; i++)
        {
            var (boxMin, boxMax) = subjects.Box(i);
            var centre = (new Vector3(boxMin.X, boxMin.Y, boxMin.Z) + new Vector3(boxMax.X, boxMax.Y, boxMax.Z)) * 0.5f;
            var depth = -Vector3.Transform(centre, view).Z;
            if (float.IsFinite(depth) && depth > 0f)
                refDepth = depth;
        }
        if (refDepth <= 0f)
            return p;
        refDepth = MathF.Max(refDepth, safeNear);

        // Full-res pixels per metre at the reference depth, the same on both axes so the angle stays true on screen.
        var pixelsPerMeter = MathF.Abs(proj.M22) * h / (2f * refDepth);
        var offsetPx = Direction(s.AngleDegrees) * (s.DistanceMeters * pixelsPerMeter);
        var maxOffsetPx = MaxOffsetScreenHeights * h;
        if (offsetPx.Length() > maxOffsetPx)
            offsetPx *= maxOffsetPx / offsetPx.Length();

        p.CamPos = invV.Translation;
        p.CamRight = SafeNorm(new Vector3(invV.M11, invV.M12, invV.M13), Vector3.UnitX);
        p.CamUp = SafeNorm(new Vector3(invV.M21, invV.M22, invV.M23), Vector3.UnitY);
        p.CamForward = SafeNorm(new Vector3(-invV.M31, -invV.M32, -invV.M33), -Vector3.UnitZ);
        if (float.IsFinite(proj.M11) && MathF.Abs(proj.M11) > 1e-4f)
            p.InvProjX = 1f / proj.M11;
        p.InvProjY = 1f / proj.M22;
        p.OffsetUv = new Vector2(offsetPx.X / w, offsetPx.Y / h);
        p.BlurSigmaPx = MathF.Min(s.SoftnessMeters * pixelsPerMeter * 0.5f, MaxBlurSigmaHalfPx);
        p.Opacity = s.Opacity;

        // The outline: the matte blurred with sigma = width / 2 and thresholded at its 2-sigma contour, the threshold ramp about one
        // half-res pixel wide (the blurred edge's gradient there is phi(2) / sigma per pixel). Width 0 leaves the row zero and the flags clear.
        var outlineHalfPx = MathF.Min(s.OutlineMeters * pixelsPerMeter * 0.5f, MaxOutlineHalfPx);
        if (outlineHalfPx > 0f)
        {
            p.DilateSigmaPx = outlineHalfPx * 0.5f;
            p.OutlineThreshold = OutlineThreshold;
            p.OutlineSlope = p.DilateSigmaPx / OutlineEdgeDensity;
            p.Flags |= (uint)(p.BlurSigmaPx < CrispSoftSigmaHalfPx ? DropShadowFlags.OutlineRemapComposite : DropShadowFlags.OutlineRemapTaps);
        }

        static Vector4 Floor(Vector4 min, float offset) => min with { W = min.W + offset };
        p.Box0Min = Floor(subjects.Box0Min, s.FloorOffsetMeters);
        p.Box1Min = Floor(subjects.Box1Min, s.FloorOffsetMeters);
        p.Box2Min = Floor(subjects.Box2Min, s.FloorOffsetMeters);
        p.Box3Min = Floor(subjects.Box3Min, s.FloorOffsetMeters);
        p.Box0Max = subjects.Box0Max;
        p.Box1Max = subjects.Box1Max;
        p.Box2Max = subjects.Box2Max;
        p.Box3Max = subjects.Box3Max;
        p.BoxCount = (uint)count;
        return p;
    }

    private static Vector3 SafeNorm(Vector3 v, Vector3 fallback)
    {
        var len = v.Length();
        return float.IsFinite(len) && len > 1e-5f ? v / len : fallback;
    }
}
