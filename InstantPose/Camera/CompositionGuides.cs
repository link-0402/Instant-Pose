using System.Numerics;

namespace InstantPose.Camera;

/// <summary>The aspect mask's ratios: the shape the guides frame inside the game view, the rest dimmed.</summary>
public enum GuideAspect
{
    None,
    Square,
    FourFive,
    ThreeTwo,
    SixteenNine,
    TwentyOneNine,
    NineSixteen,
}

/// <summary>
/// The composition guides' settings, a preference kept in the configuration (not scene data): the master switch, each guide's switch, the
/// spiral's orientation (0 to 3: bit 0 mirrors it left for right, bit 1 top for bottom), the aspect mask, and the lines' colour and opacity
/// with the mask's dimming. Read through the configuration each time: a Bridge test's release puts a copy in its place.
/// </summary>
[Serializable]
public sealed class GuideSettings
{
    public bool Show { get; set; }
    public bool Thirds { get; set; } = true;
    public bool Golden { get; set; }
    public bool Spiral { get; set; }
    public int SpiralOrientation { get; set; }
    public bool Centre { get; set; }
    public bool Diagonals { get; set; }
    public GuideAspect Aspect { get; set; }
    public Vector3 Colour { get; set; } = Vector3.One;
    public float LineOpacity { get; set; } = .6f;
    public float MaskOpacity { get; set; } = .6f;
}

/// <summary>A rectangle in the game view, in pixels from its top left.</summary>
internal readonly record struct GuideRect(Vector2 Min, Vector2 Max)
{
    public Vector2 Size => Max - Min;

    /// <summary>The point at <paramref name="u"/>, <paramref name="v"/> across and down it, each 0 to 1.</summary>
    public Vector2 At(float u, float v) => Min + Size * new Vector2(u, v);
}

/// <summary>
/// The composition guides' maths, for a game view of a given size: the aspect mask's frame (the largest centred rectangle of the ratio), the
/// bands outside it that are dimmed, the guides' line segments inside it (rule of thirds, the golden ratio grid, the centre cross, the
/// diagonals) and the golden spiral's points. Pure; the offline tests compile this file.
/// </summary>
internal static class CompositionGuides
{
    /// <summary>The golden ratio's fractions of a side: 1/φ (0.618) and 1 - 1/φ (0.382).</summary>
    public const float GoldenLarge = 0.618034f, GoldenSmall = 1 - GoldenLarge;

    /// <summary>The golden ratio, φ.</summary>
    public const float Phi = 1.618034f;

    /// <summary>The spiral's quarter turns, and the points drawn along each.</summary>
    public const int SpiralQuarters = 10, QuarterPoints = 16;

    /// <summary>The aspect mask's names, in <see cref="GuideAspect"/>'s order.</summary>
    public static readonly string[] AspectNames = ["None", "1:1", "4:5", "3:2", "16:9", "21:9", "9:16"];

    /// <summary>Width over height of the ratio; null for none.</summary>
    public static float? Ratio(GuideAspect aspect) => aspect switch
    {
        GuideAspect.Square => 1,
        GuideAspect.FourFive => 4f / 5,
        GuideAspect.ThreeTwo => 3f / 2,
        GuideAspect.SixteenNine => 16f / 9,
        GuideAspect.TwentyOneNine => 21f / 9,
        GuideAspect.NineSixteen => 9f / 16,
        _ => null,
    };

    /// <summary>
    /// The frame the guides are drawn in: the largest rectangle of <paramref name="aspect"/>'s ratio centred in a view of <paramref name="view"/>
    /// pixels, or the whole view without one. Null for a view with no area.
    /// </summary>
    public static GuideRect? Frame(Vector2 view, GuideAspect aspect)
    {
        if (!(view.X > 0 && view.Y > 0) || !float.IsFinite(view.X) || !float.IsFinite(view.Y))
            return null;
        if (Ratio(aspect) is not { } ratio)
            return new GuideRect(Vector2.Zero, view);
        var size = view.X / view.Y > ratio ? new Vector2(view.Y * ratio, view.Y) : new Vector2(view.X, view.X / ratio);
        var min = (view - size) / 2;
        return new GuideRect(min, min + size);
    }

    /// <summary>The bands of the view outside <paramref name="frame"/>, the ones dimmed: top and bottom, or left and right; none for the whole view.</summary>
    public static List<GuideRect> Mask(Vector2 view, GuideRect frame)
    {
        var bands = new List<GuideRect>();
        void Add(Vector2 min, Vector2 max)
        {
            if (max.X - min.X > 0 && max.Y - min.Y > 0)
                bands.Add(new GuideRect(min, max));
        }
        Add(Vector2.Zero, new Vector2(view.X, frame.Min.Y));
        Add(new Vector2(0, frame.Max.Y), view);
        Add(new Vector2(0, frame.Min.Y), new Vector2(frame.Min.X, frame.Max.Y));
        Add(new Vector2(frame.Max.X, frame.Min.Y), new Vector2(view.X, frame.Max.Y));
        return bands;
    }

    /// <summary>The line segments of the guides switched on in <paramref name="settings"/>, inside <paramref name="frame"/> (the spiral apart).</summary>
    public static List<(Vector2 A, Vector2 B)> Lines(GuideRect frame, GuideSettings settings)
    {
        var lines = new List<(Vector2, Vector2)>();
        void Cross(float at)
        {
            lines.Add((frame.At(at, 0), frame.At(at, 1)));
            lines.Add((frame.At(0, at), frame.At(1, at)));
        }
        if (settings.Thirds)
        {
            Cross(1f / 3);
            Cross(2f / 3);
        }
        if (settings.Golden)
        {
            Cross(GoldenSmall);
            Cross(GoldenLarge);
        }
        if (settings.Centre)
            Cross(.5f);
        if (settings.Diagonals)
        {
            lines.Add((frame.At(0, 0), frame.At(1, 1)));
            lines.Add((frame.At(1, 0), frame.At(0, 1)));
        }
        return lines;
    }

    /// <summary>
    /// The golden spiral's points inside <paramref name="frame"/>: quarter circles through a golden rectangle's squares, each square cut from
    /// the rest in turn (left, top, right, bottom), stretched to the frame. A frame taller than wide gets it turned on its side, so it follows the
    /// long side. <paramref name="orientation"/> mirrors it (bit 0 left for right, bit 1 top for bottom).
    /// </summary>
    public static Vector2[] Spiral(GuideRect frame, int orientation)
    {
        var points = new Vector2[SpiralQuarters * QuarterPoints + 1];
        // The rest of the golden rectangle, φ wide and 1 high, y down.
        float x = 0, y = 0, w = Phi, h = 1;
        var count = 0;
        for (var quarter = 0; quarter < SpiralQuarters; quarter++)
        {
            Vector2 centre;
            float side;
            switch (quarter % 4)
            {
                case 0:
                    side = h;
                    centre = new Vector2(x + side, y + side);
                    x += side;
                    w -= side;
                    break;
                case 1:
                    side = w;
                    centre = new Vector2(x, y + side);
                    y += side;
                    h -= side;
                    break;
                case 2:
                    side = h;
                    centre = new Vector2(x + w - side, y);
                    w -= side;
                    break;
                default:
                    side = w;
                    centre = new Vector2(x + side, y + h - side);
                    h -= side;
                    break;
            }
            // From 180 degrees on, a quarter turn a square, so each arc starts where the last ended.
            var start = MathF.PI * (1 + quarter / 2f);
            for (var i = quarter == 0 ? 0 : 1; i <= QuarterPoints; i++)
            {
                var angle = start + MathF.PI / 2 * i / QuarterPoints;
                var point = centre + side * new Vector2(MathF.Cos(angle), MathF.Sin(angle));
                points[count++] = Place(frame, Math.Clamp(point.X / Phi, 0, 1), Math.Clamp(point.Y, 0, 1), orientation);
            }
        }
        return points[..count];
    }

    /// <summary>The spiral's point at <paramref name="u"/>, <paramref name="v"/> of the golden rectangle, mirrored, turned for a tall frame, in it.</summary>
    private static Vector2 Place(GuideRect frame, float u, float v, int orientation)
    {
        if ((orientation & 1) != 0)
            u = 1 - u;
        if ((orientation & 2) != 0)
            v = 1 - v;
        return frame.Size.Y > frame.Size.X ? frame.At(v, u) : frame.At(u, v);
    }
}
