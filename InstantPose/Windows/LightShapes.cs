using System.Numerics;
using InstantPose.Camera;
using InstantPose.Game;

namespace InstantPose.Windows;

/// <summary>Which part of a light's shape a stroke draws: the small shape (always drawn, and what a click hits), its reach (selected only) or the spot's falloff cone (selected only, faded).</summary>
internal enum LightStrokeKind
{
    Shape,
    Reach,
    Falloff,
}

/// <summary>One line through points in the world, each joined to the next, and the part of the light it draws.</summary>
internal sealed record LightStroke(Vector3[] Points, LightStrokeKind Kind);

/// <summary>A world light's marker: the light as the last walk found it and its distance from the camera now.</summary>
internal readonly record struct LightMarker(WorldLightView Light, float Distance);

/// <summary>
/// The light overlay's maths (P6.6b), free of the game and ImGui. The shapes are Brio's <c>DrawLightOverlays</c>
/// (<c>UI/Windows/Specialized/PosingOverlayWindow.cs</c>, lines 852 to 1025, GPL-3.0, itself "very kindly inspired and borrowed from Stagehand
/// by universalconquistador", https://github.com/universalconquistador/Stagehand), in the light's own frame turned and placed into the world:
/// a world light three short strokes along its beam, a point light three rings (and three at its range when selected), a spot light a cone
/// (the spot angle at the range, and the falloff cone, when selected), a flat light a quad and its normal (and the far quad, moved by the skew,
/// joined at the corners, when selected). Here the small shape is drawn when selected too, so it is always what a click hits; the skew is read
/// as radians, as the light editor and Brio's and Ktisis's editors store it (Brio's overlay reads it as degrees), held short of a quarter turn;
/// the cone's half angle is held short of a quarter turn. The world light markers are Ktisis's (<c>Interface/Overlay/SceneDraw.cs</c>,
/// <c>DrawWorldLights</c>, lines 283 to 327, and <c>Data/Config/Sections/OverlayConfig.cs</c>, GPL-3.0): the walk's lights within 30 metres of
/// the camera, not those imported, shrinking to 0.6 at the range. No game access: the offline tests compile this file.
/// </summary>
internal static class LightShapes
{
    /// <summary>The small shapes' size in metres, Brio's <c>HitTestRadius</c>.</summary>
    public const float Size = 0.25f;

    public const int CircleSegments = 64;
    public const int ConeSlices = 4;
    public const int ConeSpokes = 4;

    /// <summary>The most a cone's half angle or a skew angle is drawn at, in radians (89 degrees): a quarter turn would put the far end at infinity.</summary>
    public const float MostAngle = 89f * MathF.PI / 180f;

    /// <summary>How far from the camera a world light gets a marker, in metres (Ktisis's <c>WorldCameraRange</c>).</summary>
    public const float MarkerRange = 30f;

    /// <summary>A marker's size at the range, against 1 at the camera (Ktisis's <c>WorldNodeScaleFactor</c>).</summary>
    public const float FarMarkerScale = 0.6f;

    /// <summary>
    /// The light's local axis its beam runs along, as Brio draws its cone and flat normal (+Z): <see cref="LightAim.Forward"/>, the axis a new
    /// light looks along, so the spawn and the drawing never disagree; which one the game shines along is p6-map open check 9.
    /// </summary>
    public static readonly Vector3 Beam = LightAim.Forward;

    // Brio's three strokes of a world light, across its beam, in sizes.
    private static readonly Vector2[] WorldStrokes = [new(0.3f, 0.5f), new(0.6f, -0.2f), new(-0.4f, 0.1f)];

    /// <summary>
    /// The light's strokes in the world: its small shape, and with <paramref name="selected"/> its reach (and a spot's falloff cone). None for a
    /// shape that isn't world, point, spot or flat, a place that isn't finite or a turn that is zero or not finite.
    /// </summary>
    public static IReadOnlyList<LightStroke> Strokes(LightValues light, bool selected)
    {
        var position = light.Position;
        var rotation = light.Rotation;
        if (!Finite(position) || !(float.IsFinite(rotation.X) && float.IsFinite(rotation.Y) && float.IsFinite(rotation.Z) && float.IsFinite(rotation.W)) ||
            rotation.LengthSquared() < 1e-12f)
            return [];
        rotation = Quaternion.Normalize(rotation);
        var z = Vector3.Transform(Beam, rotation);
        var x = Vector3.Transform(Vector3.UnitX, rotation);
        var y = Vector3.Cross(z, x);
        var range = float.IsFinite(light.Range) ? MathF.Max(0, light.Range) : 0;
        var strokes = new List<LightStroke>();
        switch ((LightShapeId)light.LightShape)
        {
            case LightShapeId.WorldLight:
                foreach (var at in WorldStrokes)
                {
                    var foot = position + (at.X * x + at.Y * y) * Size;
                    strokes.Add(new LightStroke([foot - z * Size, foot + z * Size], LightStrokeKind.Shape));
                }
                break;
            case LightShapeId.PointLight:
                Rings(strokes, position, x, y, z, Size * .55f, LightStrokeKind.Shape);
                if (selected)
                    Rings(strokes, position, x, y, z, range, LightStrokeKind.Reach);
                break;
            case LightShapeId.SpotLight:
                var spot = Half(light.SpotLightAngleDegrees);
                Cone(strokes, position, x, y, z, spot, Size * .85f, LightStrokeKind.Shape);
                if (selected)
                {
                    Cone(strokes, position, x, y, z, spot, range, LightStrokeKind.Reach);
                    Cone(strokes, position, x, y, z, Half(light.SpotLightAngleDegrees + light.AngularFalloffDegrees), range, LightStrokeKind.Falloff);
                }
                break;
            case LightShapeId.FlatLight:
                // The lit rectangle: about 1 x 1 m per unit of the scale (S0 probe 4).
                var halfX = x * (.5f * Side(light.Scale.X));
                var halfY = y * (.5f * Side(light.Scale.Y));
                strokes.Add(new LightStroke(Quad(position, halfX, halfY), LightStrokeKind.Shape));
                strokes.Add(new LightStroke([position, position + z * Size], LightStrokeKind.Shape));
                if (selected)
                {
                    var skew = light.FlatLightSkewAngleDegrees;
                    var far = position + z * range + x * (range * MathF.Tan(Angle(skew.Y))) - y * (range * MathF.Tan(Angle(skew.X)));
                    strokes.Add(new LightStroke(Quad(far, halfX, halfY), LightStrokeKind.Reach));
                    foreach (var corner in new[] { halfX + halfY, halfX - halfY, -halfX - halfY, -halfX + halfY })
                        strokes.Add(new LightStroke([position + corner, far + corner], LightStrokeKind.Reach));
                }
                break;
        }
        return strokes;
    }

    /// <summary>
    /// A stroke on the screen through <paramref name="toClip"/> (world to clip space): runs of two or more points, split where a point falls
    /// behind the camera, so no line is drawn to it.
    /// </summary>
    public static List<Vector2[]> Project(Vector3[] points, Matrix4x4 toClip, Vector2 origin, Vector2 size)
    {
        var runs = new List<Vector2[]>();
        var run = new List<Vector2>(points.Length);
        foreach (var point in points)
        {
            if (PoseGizmo.Project(point, toClip, origin, size, out var screen))
            {
                run.Add(screen);
                continue;
            }
            if (run.Count >= 2)
                runs.Add([.. run]);
            run.Clear();
        }
        if (run.Count >= 2)
            runs.Add([.. run]);
        return runs;
    }

    /// <summary>
    /// The light whose lines on the screen (its small shape's runs) come nearest <paramref name="mouse"/>, closer than <paramref name="reach"/>;
    /// -1 for none. The first of two as near wins.
    /// </summary>
    public static int Hit(IReadOnlyList<IReadOnlyList<Vector2[]>> lights, Vector2 mouse, float reach)
    {
        var best = reach;
        var nearest = -1;
        for (var i = 0; i < lights.Count; i++)
        {
            foreach (var line in lights[i])
            {
                var distance = Distance(line, mouse);
                if (distance < best)
                {
                    best = distance;
                    nearest = i;
                }
            }
        }
        return nearest;
    }

    /// <summary>How far <paramref name="point"/> is from the line through <paramref name="line"/>'s points (from the point itself for one); endless for none.</summary>
    public static float Distance(Vector2[] line, Vector2 point)
    {
        if (line.Length == 0)
            return float.PositiveInfinity;
        var best = Vector2.Distance(line[0], point);
        for (var i = 1; i < line.Length; i++)
        {
            var from = line[i - 1];
            var along = line[i] - from;
            var length = along.LengthSquared();
            var t = length > 0 ? Math.Clamp(Vector2.Dot(point - from, along) / length, 0, 1) : 0;
            best = MathF.Min(best, Vector2.Distance(from + along * t, point));
        }
        return best;
    }

    /// <summary>The light's gizmo in the world: turned and placed like the light.</summary>
    public static Matrix4x4 Gizmo(LightValues light) => PoseGizmo.Bone(light.Position, light.Rotation);

    /// <summary>
    /// The light with the place and turn a gizmo moved from <paramref name="before"/> to <paramref name="after"/>, and the fields it changed:
    /// the position when the matrix moved, the rotation when its turn changed, so a move alone writes no turn (nor marks a camera light's turn
    /// changed). A turn that can't be taken apart (a scale of about zero), or a place that isn't finite, isn't given.
    /// </summary>
    public static (LightValues Values, LightFields Fields) Moved(LightValues light, Matrix4x4 before, Matrix4x4 after)
    {
        var fields = LightFields.None;
        var values = light;
        if (after.Translation != before.Translation && Finite(after.Translation))
        {
            fields |= LightFields.Position;
            values = values with { Position = after.Translation };
        }
        if (Turn(after) != Turn(before) && Matrix4x4.Decompose(after, out var scale, out var rotation, out _) && MathF.Min(scale.X, MathF.Min(scale.Y, scale.Z)) > 1e-6f &&
            float.IsFinite(rotation.LengthSquared()) && rotation.LengthSquared() > 1e-12f)
        {
            fields |= LightFields.Rotation;
            values = values with { Rotation = Quaternion.Normalize(rotation) };
        }
        return (values, fields);
    }

    /// <summary>
    /// The world lights the walk found that get a marker: those within <paramref name="range"/> of the camera at <paramref name="camera"/> now,
    /// not kept hidden by an import, in the walk's order, each with its distance. The walk's visibility isn't asked: it is a snapshot, and an
    /// original shown again after its copy went was hidden when the walk that put it back ran.
    /// </summary>
    public static IReadOnlyList<LightMarker> Markers(IEnumerable<WorldLightView> found, Func<nint, bool> imported, Vector3 camera, float range) =>
    [
        // The distance first: a zone has hundreds, and asking about each import looks through every light made.
        .. found.Select(view => new LightMarker(view, Vector3.Distance(camera, view.Values.Position)))
            .Where(marker => marker.Distance <= range && !imported(marker.Light.Address)),
    ];

    /// <summary>A marker's size at <paramref name="distance"/>: 1 at the camera down to <see cref="FarMarkerScale"/> at the range.</summary>
    public static float MarkerScale(float distance, float range) =>
        range > 0 && float.IsFinite(distance) ? float.Lerp(1, FarMarkerScale, Math.Clamp(distance / range, 0, 1)) : 1;

    /// <summary>Three rings of the radius round the centre, one in each pair of the light's axes.</summary>
    private static void Rings(List<LightStroke> strokes, Vector3 centre, Vector3 x, Vector3 y, Vector3 z, float radius, LightStrokeKind kind)
    {
        strokes.Add(new LightStroke(Circle(centre, x, y, radius), kind));
        strokes.Add(new LightStroke(Circle(centre, y, z, radius), kind));
        strokes.Add(new LightStroke(Circle(centre, z, x, radius), kind));
    }

    /// <summary>
    /// Brio's cone from the apex along the beam: rings at four heights spaced as Brio spaces them (200 to the power of the slice's share, less
    /// one), the last at <paramref name="height"/>, and four spokes from the apex through them.
    /// </summary>
    private static void Cone(List<LightStroke> strokes, Vector3 apex, Vector3 x, Vector3 y, Vector3 beam, float half, float height, LightStrokeKind kind)
    {
        var tan = MathF.Tan(half);
        for (var slice = 0; slice < ConeSlices; slice++)
        {
            var ratio = SliceRatio(slice);
            strokes.Add(new LightStroke(Circle(apex + beam * (height * ratio), x, y, height * ratio * tan), kind));
        }
        for (var spoke = 0; spoke < ConeSpokes; spoke++)
        {
            var angle = (float)spoke / ConeSpokes * MathF.Tau;
            var across = MathF.Cos(angle) * x + MathF.Sin(angle) * y;
            var points = new Vector3[ConeSlices + 1];
            points[0] = apex;
            for (var slice = 0; slice < ConeSlices; slice++)
            {
                var ratio = SliceRatio(slice);
                points[slice + 1] = apex + beam * (height * ratio) + across * (height * ratio * tan);
            }
            strokes.Add(new LightStroke(points, kind));
        }
    }

    private static float SliceRatio(int slice) => MathF.Pow(200f, (float)(slice + 1) / ConeSlices - 1f);

    /// <summary>A circle round the centre in the plane of the two axes, closed: its first point again at the end.</summary>
    private static Vector3[] Circle(Vector3 centre, Vector3 one, Vector3 two, float radius)
    {
        var points = new Vector3[CircleSegments + 1];
        for (var i = 0; i < CircleSegments; i++)
        {
            var angle = (float)i / CircleSegments * MathF.Tau;
            points[i] = centre + (MathF.Cos(angle) * one + MathF.Sin(angle) * two) * radius;
        }
        // Closed exactly: a full turn's cosine and sine aren't quite 1 and 0 in floats.
        points[CircleSegments] = points[0];
        return points;
    }

    /// <summary>A quad round the centre, closed: its four corners and the first again.</summary>
    private static Vector3[] Quad(Vector3 centre, Vector3 halfX, Vector3 halfY) =>
        [centre + halfX + halfY, centre + halfX - halfY, centre - halfX - halfY, centre - halfX + halfY, centre + halfX + halfY];

    /// <summary>Half a full angle in degrees, as radians, held to 0 to <see cref="MostAngle"/>; 0 when not finite.</summary>
    private static float Half(float degrees) => float.IsFinite(degrees) ? Math.Clamp(degrees * .5f * MathF.PI / 180f, 0, MostAngle) : 0;

    /// <summary>A flat light's side from its scale: its size, 1 when it isn't finite.</summary>
    private static float Side(float scale) => float.IsFinite(scale) ? MathF.Abs(scale) : 1;

    /// <summary>An angle in radians held to within <see cref="MostAngle"/> of 0; 0 when not finite.</summary>
    private static float Angle(float radians) => float.IsFinite(radians) ? Math.Clamp(radians, -MostAngle, MostAngle) : 0;

    /// <summary>The turn part of a matrix, its upper three rows' first three columns.</summary>
    private static (Vector3, Vector3, Vector3) Turn(Matrix4x4 m) => (new(m.M11, m.M12, m.M13), new(m.M21, m.M22, m.M23), new(m.M31, m.M32, m.M33));

    private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
