using System.Numerics;
using System.Text.Json;
using InstantPose.Camera;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The composition guides' maths (<see cref="CompositionGuides"/>): the thirds and golden lines at their fractions, the aspect mask's frame for
/// each ratio in wide and tall views (centred, inside, of the ratio, as large as fits) with its dimmed bands, the guides inside the frame, the
/// spiral's points finite and inside in all four orientations, a view with no area giving nothing; and the settings' defaults and their round
/// trip through the configuration under the Bridge's hold.
/// </summary>
internal static class GuideScenarios
{
    public static void Run()
    {
        Scenarios.Run(LinesAtFractions);
        Scenarios.Run(MaskFrames);
        Scenarios.Run(GuidesInsideFrame);
        Scenarios.Run(SpiralInside);
        Scenarios.Run(EmptyView);
        Scenarios.Run(SettingsKept);
    }

    private const float Tolerance = 1e-3f;

    private static readonly Vector2[] Views = [new(1920, 1080), new(1080, 1920), new(2560, 1080), new(1000, 1000), new(801, 333)];

    private static bool Near(float a, float b) => MathF.Abs(a - b) < Tolerance;

    private static bool Inside(Vector2 point, GuideRect frame) =>
        float.IsFinite(point.X) && float.IsFinite(point.Y) &&
        point.X >= frame.Min.X - Tolerance && point.X <= frame.Max.X + Tolerance && point.Y >= frame.Min.Y - Tolerance && point.Y <= frame.Max.Y + Tolerance;

    /// <summary>The vertical lines' x as fractions of the frame's width, sorted.</summary>
    private static float[] Verticals(List<(Vector2 A, Vector2 B)> lines, GuideRect frame) =>
        [.. lines.Where(line => line.A.X == line.B.X).Select(line => (line.A.X - frame.Min.X) / frame.Size.X).Order()];

    private static float[] Horizontals(List<(Vector2 A, Vector2 B)> lines, GuideRect frame) =>
        [.. lines.Where(line => line.A.Y == line.B.Y).Select(line => (line.A.Y - frame.Min.Y) / frame.Size.Y).Order()];

    static void LinesAtFractions()
    {
        var frame = new GuideRect(new Vector2(100, 50), new Vector2(1300, 950));
        var thirds = CompositionGuides.Lines(frame, new GuideSettings { Thirds = true });
        Assertions.Check(thirds.Count == 4, "lines: thirds are two vertical and two horizontal lines");
        Assertions.Check(Verticals(thirds, frame) is [var a, var b] && Near(a, 1f / 3) && Near(b, 2f / 3) &&
                         Horizontals(thirds, frame) is [var c, var d] && Near(c, 1f / 3) && Near(d, 2f / 3), "lines: thirds at 1/3 and 2/3 of each side");
        var golden = CompositionGuides.Lines(frame, new GuideSettings { Thirds = false, Golden = true });
        Assertions.Check(Verticals(golden, frame) is [var e, var f] && Near(e, .382f) && Near(f, .618f) &&
                         Horizontals(golden, frame) is [var g, var h] && Near(g, .382f) && Near(h, .618f), "lines: the golden grid at 0.382 and 0.618 of each side");
        Assertions.Check(Near(CompositionGuides.GoldenLarge, 1 / CompositionGuides.Phi) && Near(CompositionGuides.GoldenSmall + CompositionGuides.GoldenLarge, 1),
            "lines: 0.618 is 1/φ and 0.382 the rest");
        var centre = CompositionGuides.Lines(frame, new GuideSettings { Thirds = false, Centre = true });
        Assertions.Check(Verticals(centre, frame) is [var i] && Near(i, .5f) && Horizontals(centre, frame) is [var j] && Near(j, .5f), "lines: the centre cross through the middle");
        var diagonals = CompositionGuides.Lines(frame, new GuideSettings { Thirds = false, Diagonals = true });
        Assertions.Check(diagonals.Count == 2 && diagonals.Contains((frame.Min, frame.Max)) && diagonals.Contains((new Vector2(frame.Max.X, frame.Min.Y), new Vector2(frame.Min.X, frame.Max.Y))),
            "lines: the diagonals from corner to corner");
        Assertions.Check(CompositionGuides.Lines(frame, new GuideSettings { Thirds = false }).Count == 0, "lines: none with every guide off");
        Assertions.Check(CompositionGuides.Lines(frame, new GuideSettings { Golden = true, Centre = true, Diagonals = true, Spiral = true }).Count == 4 + 4 + 2 + 2,
            "lines: several guides together, the spiral apart");
    }

    static void MaskFrames()
    {
        foreach (var view in Views)
        foreach (var aspect in Enum.GetValues<GuideAspect>())
        {
            var name = $"{CompositionGuides.AspectNames[(int)aspect]} in {view.X}x{view.Y}";
            if (CompositionGuides.Frame(view, aspect) is not { } frame)
            {
                Assertions.Fail($"mask: no frame for {name}");
                continue;
            }
            var centred = Near(frame.Min.X, view.X - frame.Max.X) && Near(frame.Min.Y, view.Y - frame.Max.Y);
            var inside = frame.Min.X >= -Tolerance && frame.Min.Y >= -Tolerance && frame.Max.X <= view.X + Tolerance && frame.Max.Y <= view.Y + Tolerance;
            // As large as fits: it touches the view on both sides of one axis.
            var largest = Near(frame.Size.X, view.X) || Near(frame.Size.Y, view.Y);
            var ratio = CompositionGuides.Ratio(aspect);
            var shaped = ratio is { } wanted ? MathF.Abs(frame.Size.X / frame.Size.Y - wanted) < 1e-3f : frame == new GuideRect(Vector2.Zero, view);
            Assertions.Check(centred && inside && largest && shaped, $"mask: {name} is centred, inside, as large as fits and of its ratio");
            var bands = CompositionGuides.Mask(view, frame);
            var dimmed = bands.Sum(band => band.Size.X * band.Size.Y);
            Assertions.Check(Near(dimmed + frame.Size.X * frame.Size.Y, view.X * view.Y) && bands.Count <= 4 &&
                             bands.All(band => band.Min.X >= -Tolerance && band.Max.X <= view.X + Tolerance && band.Min.Y >= -Tolerance && band.Max.Y <= view.Y + Tolerance),
                $"mask: {name}'s dimmed bands cover the rest of the view");
        }
        Assertions.Check(CompositionGuides.Frame(new Vector2(1920, 1080), GuideAspect.NineSixteen) is { } tall && Near(tall.Size.Y, 1080) && Near(tall.Size.X, 607.5f),
            "mask: 9:16 in a 16:9 view is full height");
        Assertions.Check(CompositionGuides.Frame(new Vector2(1920, 1080), GuideAspect.TwentyOneNine) is { } wide && Near(wide.Size.X, 1920) && Near(wide.Size.Y, 1920 * 9f / 21),
            "mask: 21:9 in a 16:9 view is full width");
        Assertions.Check(CompositionGuides.Mask(new Vector2(1920, 1080), new GuideRect(Vector2.Zero, new Vector2(1920, 1080))).Count == 0, "mask: nothing dimmed without a mask");
    }

    static void GuidesInsideFrame()
    {
        var all = new GuideSettings { Thirds = true, Golden = true, Centre = true, Diagonals = true, Spiral = true };
        foreach (var view in Views)
        foreach (var aspect in Enum.GetValues<GuideAspect>())
        {
            var frame = CompositionGuides.Frame(view, aspect)!.Value;
            Assertions.Check(CompositionGuides.Lines(frame, all).All(line => Inside(line.A, frame) && Inside(line.B, frame)),
                $"inside: every line inside the {CompositionGuides.AspectNames[(int)aspect]} frame in {view.X}x{view.Y}");
        }
    }

    static void SpiralInside()
    {
        var wide = new GuideRect(new Vector2(10, 20), new Vector2(1610, 920));
        var tall = new GuideRect(new Vector2(300, 0), new Vector2(900, 1080));
        foreach (var frame in new[] { wide, tall })
        {
            var starts = new HashSet<Vector2>();
            for (var orientation = 0; orientation < 4; orientation++)
            {
                var points = CompositionGuides.Spiral(frame, orientation);
                Assertions.Check(points.Length == CompositionGuides.SpiralQuarters * CompositionGuides.QuarterPoints + 1 && points.All(point => Inside(point, frame)),
                    $"spiral: orientation {orientation} in a {(frame == wide ? "wide" : "tall")} frame, every point finite and inside");
                starts.Add(points[0]);
                // Each step along it is short: no jump across the frame between quarters.
                var longest = points.Zip(points.Skip(1), Vector2.Distance).Max();
                Assertions.Check(longest < MathF.Max(frame.Size.X, frame.Size.Y) / 8, $"spiral: orientation {orientation} is one unbroken curve");
            }
            Assertions.Check(starts.Count == 4, "spiral: the four orientations start from four different corners");
        }
        var start = CompositionGuides.Spiral(wide, 0)[0];
        Assertions.Check(Near(start.X, wide.Min.X) && Near(start.Y, wide.Max.Y), "spiral: orientation 0 starts at the frame's bottom left");
    }

    static void EmptyView()
    {
        foreach (var view in new[] { Vector2.Zero, new Vector2(0, 1080), new Vector2(1920, 0), new Vector2(-5, 10), new Vector2(float.NaN, 10) })
            Assertions.Check(CompositionGuides.Frame(view, GuideAspect.None) == null && CompositionGuides.Frame(view, GuideAspect.SixteenNine) == null,
                $"empty: a {view.X}x{view.Y} view gives no frame, so nothing draws");
    }

    static void SettingsKept()
    {
        var made = new Configuration();
        Assertions.Check(!made.Guides.Show && made.Guides.Thirds && made.Guides.Aspect == GuideAspect.None && made.Guides.Colour == Vector3.One,
            "settings: a new configuration has the guides off, thirds ready, no mask, white lines");
        var options = new JsonSerializerOptions { IncludeFields = true };
        var changed = new Configuration();
        changed.Guides.Show = true;
        changed.Guides.Spiral = true;
        changed.Guides.SpiralOrientation = 3;
        changed.Guides.Aspect = GuideAspect.FourFive;
        changed.Guides.Colour = new Vector3(1, .5f, 0);
        changed.Guides.MaskOpacity = .25f;
        var read = JsonSerializer.Deserialize<Configuration>(JsonSerializer.Serialize(changed, options), options)!;
        Assertions.Check(read.Guides is { Show: true, Spiral: true, SpiralOrientation: 3, Aspect: GuideAspect.FourFive, MaskOpacity: .25f } && read.Guides.Colour == new Vector3(1, .5f, 0),
            "settings: the file keeps them and reads them back");
        var settings = new Configuration();
        var hold = new SettingsHold<Configuration>(settings, () => { }, config => JsonSerializer.Deserialize<Configuration>(JsonSerializer.Serialize(config, options), options)!);
        hold.Take();
        settings.Guides.Show = true;
        settings.Guides.Aspect = GuideAspect.Square;
        hold.Release();
        Assertions.Check(!settings.Guides.Show && settings.Guides.Aspect == GuideAspect.None, "settings: the Bridge's hold puts them back");
    }
}
