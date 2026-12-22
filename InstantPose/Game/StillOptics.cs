using System.Numerics;
using InstantPose.Camera;

namespace InstantPose.Game;

// The lens shift and the sheared projection that keeps the focus distance still follow Lumia Studio's stacked depth of field
// (LumiaStudio/Optics/StackedDofController.cs, GPL-3.0, revision 70cf4ea5d92c00913d845cca79631a0287d20eaa); see THIRD-PARTY-NOTICES.md.

/// <summary>
/// One frame of a still: how far the picture moves, in pixels (right, down), and how far the camera moves over the lens opening, in metres
/// along its own right and up.
/// </summary>
internal readonly record struct StillShift(Vector2 Pixel, Vector2 Lens);

/// <summary>
/// The maths of the high-quality still: the frames' shifts, and what a shift does to the game's view and projection (row vectors, reversed
/// depth, W = -Z). Pure: the offline tests compile this file.
/// </summary>
internal static class StillOptics
{
    /// <summary>How many frames a still may average.</summary>
    public static readonly int[] Counts = [16, 32, 64, 128];

    public const int MinSettle = 1;
    public const int MaxSettle = 16;

    private const float GoldenAngle = 2.39996323f;

    /// <summary>
    /// The shifts of <paramref name="count"/> frames: spread evenly over one pixel, and over a lens opening of <paramref name="lensRadius"/>
    /// metres (0: none) in the depth of field effect's own shape (its blades, their curve and the anamorphic squeeze). Both average to nothing,
    /// so the still sits where the unshifted picture does; one frame alone has no shift.
    /// </summary>
    public static StillShift[] Shifts(int count, float lensRadius, DofSettings shape)
    {
        var pixels = new Vector2[count];
        var lens = new Vector2[count];
        for (var i = 0; i < count; i++)
        {
            pixels[i] = new Vector2(Halton(i + 1, 2), Halton(i + 1, 3));
            if (lensRadius > 0)
                lens[i] = LensPoint(i, count, shape) * lensRadius;
        }
        Centre(pixels);
        Centre(lens);
        var shifts = new StillShift[count];
        for (var i = 0; i < count; i++)
            shifts[i] = new StillShift(pixels[i], lens[i]);
        return shifts;
    }

    /// <summary>A point on the unit lens opening, as the effect's shader spreads its taps (<c>BokehDofShaderSource</c>, <c>VogelDiskSample</c>).</summary>
    private static Vector2 LensPoint(int index, int count, DofSettings shape)
    {
        var radius = MathF.Sqrt((index + 0.5f) / count);
        var (sin, cos) = MathF.SinCos(index * GoldenAngle);
        var point = new Vector2(cos, sin) * radius;
        if (shape.ApertureBlades >= 5)
        {
            var sector = MathF.Tau / shape.ApertureBlades;
            var angle = MathF.Atan2(point.Y, point.X);
            var edge = MathF.Cos(sector * 0.5f) / MathF.Cos(angle - MathF.Floor((angle + sector * 0.5f) / sector) * sector);
            point *= edge + (1f - edge) * Math.Clamp(shape.BladeCurvature, 0f, 1f) * 0.65f;
        }
        point.X /= MathF.Max(1f, shape.AnamorphicRatio);
        return point;
    }

    private static float Halton(int index, int radix)
    {
        var (result, fraction) = (0f, 1f);
        for (; index > 0; index /= radix)
        {
            fraction /= radix;
            result += fraction * (index % radix);
        }
        return result;
    }

    private static void Centre(Vector2[] points)
    {
        var mean = Vector2.Zero;
        foreach (var point in points)
            mean += point;
        mean /= points.Length;
        for (var i = 0; i < points.Length; i++)
            points[i] -= mean;
    }

    /// <summary>The lens opening's radius in metres: half the focal length (from the view's angle and the sensor) over the f-number.</summary>
    public static float LensRadius(DofSettings dof, Matrix4x4 projection) =>
        DofMath.FocalLengthFromProjection(projection, DofMath.SensorWidthMm(dof.Sensor)) * 0.001f / MathF.Max(0.5f, dof.Aperture) * 0.5f;

    /// <summary>
    /// The distance along the view the depth of field effect focuses at, unsmoothed, as <see cref="PostFxHost.Tick"/> works it out; it keeps
    /// the set distance when the eye or the spot can't be found. The screen point has none here: only the shader reads the depth there.
    /// </summary>
    public static float FocusDistance(DofSettings dof, Matrix4x4 view, Func<int?, Vector3?> eye)
    {
        var target = dof.FocusMode switch
        {
            DofFocusMode.TargetEyeAF => eye(dof.TargetActorIndex),
            DofFocusMode.WorldSpot when dof.HasWorldPos => dof.WorldPos,
            _ => null,
        };
        var distance = target is { } point && DofMath.ViewDistance(point, view) is { } found ? found : dof.ManualDistance;
        return Math.Clamp(distance + dof.FocusOffset, 0.10f, 500f);
    }

    /// <summary>Whether <paramref name="projection"/> is the game's perspective: the only one a shift is written into.</summary>
    public static bool IsPerspective(Matrix4x4 projection) =>
        !PoseGizmo.IsOrtho(projection) && projection.M14 == 0 && projection.M24 == 0 && MathF.Abs(projection.M34 + 1f) < 1e-3f &&
        float.IsFinite(projection.M11) && float.IsFinite(projection.M22) && projection.M11 > 1e-4f && projection.M22 > 1e-4f;

    /// <summary>
    /// The projection's two shift elements (M31, M32) moved for <paramref name="shift"/>: the whole picture by its pixels, and sheared against
    /// the lens shift so what is <paramref name="focus"/> metres away stays where it is.
    /// </summary>
    public static Vector2 Shear(Matrix4x4 projection, StillShift shift, float focus, uint width, uint height) =>
        new(projection.M31 - 2f * shift.Pixel.X / width - shift.Lens.X * projection.M11 / focus,
            projection.M32 + 2f * shift.Pixel.Y / height - shift.Lens.Y * projection.M22 / focus);

    /// <summary>A view's translation (M41, M42) with the camera moved by <paramref name="lens"/> along its own right and up.</summary>
    public static Vector2 Moved(Vector2 plain, Vector2 lens) => plain - lens;

    /// <summary>How far that moves the camera in the world.</summary>
    public static Vector3 EyeMove(Matrix4x4 view, Vector2 lens) => new Vector3(view.M11, view.M21, view.M31) * lens.X + new Vector3(view.M12, view.M22, view.M32) * lens.Y;

    /// <summary>
    /// A render camera's view translation (M41, M42) without <paramref name="lens"/>, and whether <paramref name="found"/> had it already. The
    /// game loads the view twice a frame, the second time from the render camera itself, so a shift written after the first load comes back in
    /// the second: it is there when what was found lies nearer the shifted view than the scene camera's own (<paramref name="scene"/>).
    /// </summary>
    public static (Vector2 Plain, bool Carried) Unshifted(Vector2 found, Vector2 scene, Vector2 lens)
    {
        var carried = Vector2.DistanceSquared(found, scene - lens) < Vector2.DistanceSquared(found, scene);
        return (carried ? found + lens : found, carried);
    }

    /// <summary>
    /// The camera as this frame is drawn, for the effects: they read the scene camera, which is never shifted, and the last frame's projection.
    /// </summary>
    public static (Matrix4x4 View, Matrix4x4 Projection) Shifted((Matrix4x4 View, Matrix4x4 Projection) camera, StillShift shift, float focus, uint width, uint height)
    {
        var (view, projection) = camera;
        var moved = Moved(new Vector2(view.M41, view.M42), shift.Lens);
        (view.M41, view.M42) = (moved.X, moved.Y);
        projection.M31 = 0;
        projection.M32 = 0;
        var shear = Shear(projection, shift, focus, width, height);
        projection.M31 = shear.X;
        projection.M32 = shear.Y;
        return (view, projection);
    }

    /// <summary>Whether two views are the same camera held still: to a tenth of a pixel in angle and a fifth of a millimetre in place.</summary>
    public static bool SameView(Matrix4x4 a, Matrix4x4 b)
    {
        const float turn = 2e-5f, move = 2e-4f;
        return Near(a.M11, b.M11, turn) && Near(a.M12, b.M12, turn) && Near(a.M13, b.M13, turn) &&
               Near(a.M21, b.M21, turn) && Near(a.M22, b.M22, turn) && Near(a.M23, b.M23, turn) &&
               Near(a.M31, b.M31, turn) && Near(a.M32, b.M32, turn) && Near(a.M33, b.M33, turn) &&
               Near(a.M41, b.M41, move) && Near(a.M42, b.M42, move) && Near(a.M43, b.M43, move);
    }

    // False for a value that isn't a number.
    private static bool Near(float a, float b, float tolerance) => MathF.Abs(a - b) <= tolerance;
}
