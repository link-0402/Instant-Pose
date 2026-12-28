using System.Numerics;
using InstantPose.Camera;
using InstantPose.Game;
using InstantPose.Posing.Contact;
using InstantPose.Resize;
using InstantPose.Tests.Support;
using InstantPose.Windows;

namespace InstantPose.Tests;

/// <summary>
/// The light overlay's maths (<see cref="LightShapes"/>, P6.6b): Brio's shapes in the light's frame (a world light's three strokes along the
/// beam, a point light's rings and its range, a spot light's cone with its angle and range and the falloff cone, a flat light's quad, normal
/// and skewed far quad), turned and placed by the light's rotation and position, refused for a bad light, kept finite at the angles' ends; a
/// stroke on the screen split where it goes behind the camera; the click's hit test by distance to the lines; the gizmo's move and turn
/// written only as changed; the world light markers by range from the camera now, imported ones left out, smaller with distance.
/// </summary>
internal static class LightOverlayScenarios
{
    public static void Run()
    {
        Scenarios.Run(PointRings);
        Scenarios.Run(SpotCone);
        Scenarios.Run(SpotAnglesStayFinite);
        Scenarios.Run(FlatQuadAndSkew);
        Scenarios.Run(WorldStrokes);
        Scenarios.Run(TurnedAndPlaced);
        Scenarios.Run(BadLightsDrawNothing);
        Scenarios.Run(ProjectSplitsBehindCamera);
        Scenarios.Run(SegmentDistance);
        Scenarios.Run(HitNearestLight);
        Scenarios.Run(PickThroughPreview);
        Scenarios.Run(GizmoWritesOnlyChanges);
        Scenarios.Run(MarkersByRange);
        Scenarios.Run(MarkerScale);
    }

    private static readonly Vector3 At = new(3, -1, 7);
    private static readonly Quaternion Turn = Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(0.8f, -0.4f, 0.3f));

    private static LightValues Light(LightShapeId shape, Vector3? position = null, Quaternion? rotation = null) =>
        LightDefaults.For((uint)shape)!.Value with { Position = position ?? Vector3.Zero, Rotation = rotation ?? Quaternion.Identity };

    private static bool Near(Vector3 a, Vector3 b, float tolerance = 1e-4f) => Vector3.Distance(a, b) < tolerance;

    private static bool Near(float a, float b, float tolerance = 1e-4f) => MathF.Abs(a - b) < tolerance;

    private static Vector3 Centre(Vector3[] closed)
    {
        var sum = Vector3.Zero;
        for (var i = 0; i < closed.Length - 1; i++)
            sum += closed[i];
        return sum / (closed.Length - 1);
    }

    private static bool AllFinite(IEnumerable<LightStroke> strokes) =>
        strokes.All(stroke => stroke.Points.All(point => float.IsFinite(point.X) && float.IsFinite(point.Y) && float.IsFinite(point.Z)));

    static void PointRings()
    {
        var light = Light(LightShapeId.PointLight, At, Turn) with { Range = 6 };
        var x = Vector3.Transform(Vector3.UnitX, Turn);
        var y = Vector3.Transform(Vector3.UnitY, Turn);
        var z = Vector3.Transform(Vector3.UnitZ, Turn);
        var small = LightShapes.Strokes(light, false);
        Assertions.Check(small.Count == 3 && small.All(stroke => stroke.Kind == LightStrokeKind.Shape), "point: three rings, the small shape");
        Assertions.Check(small.All(stroke => stroke.Points.Length == LightShapes.CircleSegments + 1 && stroke.Points[0] == stroke.Points[^1]), "point: each ring closed");
        Assertions.Check(small.All(stroke => stroke.Points.All(point => Near(Vector3.Distance(point, At), LightShapes.Size * .55f))), "point: rings of 0.55 sizes round the light");
        var normals = new[] { z, x, y };
        for (var i = 0; i < 3; i++)
            Assertions.Check(small[i].Points.All(point => Near(Vector3.Dot(point - At, normals[i]), 0)), $"point: ring {i} lies in its pair of the light's axes");
        Assertions.Check(Near(small[0].Points[0], At + x * LightShapes.Size * .55f), "point: the first ring starts on the light's X");

        var selected = LightShapes.Strokes(light, true);
        Assertions.Check(selected.Count == 6, "point selected: three rings more");
        var reach = selected.Where(stroke => stroke.Kind == LightStrokeKind.Reach).ToArray();
        Assertions.Check(reach.Length == 3 && reach.All(stroke => stroke.Points.All(point => Near(Vector3.Distance(point, At), 6))), "point selected: the reach rings at the range");
        Assertions.Check(LightShapes.Strokes(light with { Range = -2 }, true).Where(stroke => stroke.Kind == LightStrokeKind.Reach)
            .All(stroke => stroke.Points.All(point => Near(point, At))), "point: a range below zero draws as none");
    }

    static void SpotCone()
    {
        var light = Light(LightShapeId.SpotLight, At, Turn) with { Range = 12, SpotLightAngleDegrees = 50, AngularFalloffDegrees = 20 };
        var beam = Vector3.Transform(Vector3.UnitZ, Turn);
        var small = LightShapes.Strokes(light, false);
        Assertions.Check(small.Count == LightShapes.ConeSlices + LightShapes.ConeSpokes && small.All(stroke => stroke.Kind == LightStrokeKind.Shape),
            "spot: four rings and four spokes, the small shape");
        var height = LightShapes.Size * .85f;
        var half = 25f * MathF.PI / 180f;
        var ring = small[LightShapes.ConeSlices - 1].Points;
        Assertions.Check(ring.All(point => Near(Vector3.Dot(point - At, beam), height)), "spot: the last ring at the small height along the beam");
        Assertions.Check(Near(Centre(ring), At + beam * height), "spot: the ring is centred on the beam");
        Assertions.Check(ring.All(point => Near(Vector3.Distance(point, At + beam * height), height * MathF.Tan(half))), "spot: the ring's radius is the height by the half angle");
        Assertions.Check(Near(Vector3.Dot(Centre(small[0].Points) - At, beam), height * MathF.Pow(200, -.75f)), "spot: the first ring at Brio's spacing");
        for (var spoke = 0; spoke < LightShapes.ConeSpokes; spoke++)
        {
            var points = small[LightShapes.ConeSlices + spoke].Points;
            Assertions.Check(points[0] == At && points.Length == LightShapes.ConeSlices + 1, $"spot: spoke {spoke} starts at the light");
            var along = Vector3.Normalize(points[^1] - At);
            Assertions.Check(Near(MathF.Acos(Math.Clamp(Vector3.Dot(along, beam), -1, 1)), half), $"spot: spoke {spoke} opens at the half angle");
            Assertions.Check(Near(Vector3.Distance(points[^1], At), height / MathF.Cos(half)), $"spot: spoke {spoke} ends on the last ring");
        }

        var selected = LightShapes.Strokes(light, true);
        Assertions.Check(selected.Count == 3 * (LightShapes.ConeSlices + LightShapes.ConeSpokes), "spot selected: the small cone, the range cone and the falloff cone");
        var reachRing = selected.Where(stroke => stroke.Kind == LightStrokeKind.Reach).ElementAt(LightShapes.ConeSlices - 1).Points;
        Assertions.Check(Near(Centre(reachRing), At + beam * 12, 1e-3f), "spot selected: the range cone reaches the range");
        Assertions.Check(reachRing.All(point => Near(Vector3.Distance(point, At + beam * 12), 12 * MathF.Tan(half), 1e-3f)), "spot selected: the range cone at the spot angle");
        var falloffRing = selected.Where(stroke => stroke.Kind == LightStrokeKind.Falloff).ElementAt(LightShapes.ConeSlices - 1).Points;
        Assertions.Check(falloffRing.All(point => Near(Vector3.Distance(point, At + beam * 12), 12 * MathF.Tan(35f * MathF.PI / 180f), 1e-3f)),
            "spot selected: the falloff cone at the spot angle and the falloff");
    }

    static void SpotAnglesStayFinite()
    {
        foreach (var angle in new[] { 180f, 179.9f, 400f, float.NaN, float.PositiveInfinity, -30f })
        {
            var light = Light(LightShapeId.SpotLight, At) with { SpotLightAngleDegrees = angle, AngularFalloffDegrees = 90 };
            var strokes = LightShapes.Strokes(light, true);
            Assertions.Check(strokes.Count > 0 && AllFinite(strokes), $"spot at {angle} degrees: every point finite");
        }
        var wide = LightShapes.Strokes(Light(LightShapeId.SpotLight) with { SpotLightAngleDegrees = 180, Range = 1 }, true)
            .Where(stroke => stroke.Kind == LightStrokeKind.Reach).ElementAt(LightShapes.ConeSlices - 1).Points;
        Assertions.Check(Near(wide[0].X, MathF.Tan(LightShapes.MostAngle), 1e-2f), "spot at 180 degrees: drawn at the most angle");
        var narrow = LightShapes.Strokes(Light(LightShapeId.SpotLight) with { SpotLightAngleDegrees = -30, Range = 1 }, true)
            .Where(stroke => stroke.Kind == LightStrokeKind.Reach).ElementAt(LightShapes.ConeSlices - 1).Points;
        Assertions.Check(narrow.All(point => Near(point, Vector3.UnitZ)), "spot below zero degrees: a line along the beam");
    }

    static void FlatQuadAndSkew()
    {
        var light = Light(LightShapeId.FlatLight, At, Turn) with { Range = 9 };
        var x = Vector3.Transform(Vector3.UnitX, Turn);
        var y = Vector3.Transform(Vector3.UnitY, Turn);
        var z = Vector3.Transform(Vector3.UnitZ, Turn);
        var small = LightShapes.Strokes(light, false);
        Assertions.Check(small.Count == 2 && small.All(stroke => stroke.Kind == LightStrokeKind.Shape), "flat: a quad and its normal");
        var quad = small[0].Points;
        Assertions.Check(quad.Length == 5 && quad[0] == quad[4], "flat: the quad closed");
        Assertions.Check(Near(quad[0], At + x * .5f + y * .5f) && Near(quad[1], At + x * .5f - y * .5f) && Near(quad[2], At - x * .5f - y * .5f) &&
                         Near(quad[3], At - x * .5f + y * .5f), "flat: a metre square in the light's X and Y");
        Assertions.Check(small[1].Points.Length == 2 && small[1].Points[0] == At && Near(small[1].Points[1], At + z * LightShapes.Size), "flat: the normal along the beam");

        var selected = LightShapes.Strokes(light, true);
        Assertions.Check(selected.Count == 7 && selected.Count(stroke => stroke.Kind == LightStrokeKind.Reach) == 5, "flat selected: the far quad and four edges");
        Assertions.Check(Near(Centre(selected[2].Points), At + z * 9), "flat selected, no skew: the far quad straight down the beam at the range");
        for (var i = 0; i < 4; i++)
        {
            var edge = selected[3 + i].Points;
            Assertions.Check(Near(edge[0], quad[i]) && Near(edge[1], selected[2].Points[i]), $"flat selected: edge {i} joins the corners");
        }

        var skew = new Vector2(.3f, -.2f);
        var skewed = LightShapes.Strokes(light with { FlatLightSkewAngleDegrees = skew }, true);
        Assertions.Check(Near(Centre(skewed[2].Points), At + z * 9 + x * (9 * MathF.Tan(-.2f)) - y * (9 * MathF.Tan(.3f))),
            "flat selected, skewed: the far quad moved by the range times the tangents (Y along X, X against Y), read as radians");
        var steep = LightShapes.Strokes(light with { FlatLightSkewAngleDegrees = new Vector2(MathF.PI / 2, -10) }, true);
        Assertions.Check(AllFinite(steep) && Near(Centre(steep[2].Points), At + z * 9 + x * (9 * MathF.Tan(-LightShapes.MostAngle)) - y * (9 * MathF.Tan(LightShapes.MostAngle)), 1e-2f),
            "flat selected, a quarter turn of skew or more: held at the most angle");
        var bad = LightShapes.Strokes(light with { FlatLightSkewAngleDegrees = new Vector2(float.NaN, float.PositiveInfinity) }, true);
        Assertions.Check(Near(Centre(bad[2].Points), At + z * 9), "flat selected, a skew that isn't finite: none");
    }

    static void WorldStrokes()
    {
        var light = Light(LightShapeId.WorldLight, At, Turn);
        var x = Vector3.Transform(Vector3.UnitX, Turn);
        var y = Vector3.Transform(Vector3.UnitY, Turn);
        var z = Vector3.Transform(Vector3.UnitZ, Turn);
        var strokes = LightShapes.Strokes(light, false);
        Assertions.Check(strokes.Count == 3 && strokes.All(stroke => stroke.Kind == LightStrokeKind.Shape && stroke.Points.Length == 2), "world: three strokes");
        Assertions.Check(strokes.All(stroke => Near(stroke.Points[1] - stroke.Points[0], z * 2 * LightShapes.Size)), "world: each two sizes long along the beam");
        var feet = new[] { new Vector2(.3f, .5f), new Vector2(.6f, -.2f), new Vector2(-.4f, .1f) };
        for (var i = 0; i < 3; i++)
            Assertions.Check(Near((strokes[i].Points[0] + strokes[i].Points[1]) / 2, At + (feet[i].X * x + feet[i].Y * y) * LightShapes.Size), $"world: stroke {i} at Brio's spot");
        Assertions.Check(LightShapes.Strokes(light, true).Count == 3, "world selected: no reach");
    }

    static void TurnedAndPlaced()
    {
        var random = new Random(61);
        foreach (var shape in new[] { LightShapeId.WorldLight, LightShapeId.PointLight, LightShapeId.SpotLight, LightShapeId.FlatLight })
        {
            foreach (var selected in new[] { false, true })
            {
                var plain = Light(shape) with { Range = 5, FlatLightSkewAngleDegrees = new Vector2(.2f, .1f) };
                var home = LightShapes.Strokes(plain, selected);
                for (var trial = 0; trial < 4; trial++)
                {
                    var turn = PoseFixture.RandomTurn(random, MathF.PI);
                    var place = PoseFixture.RandomVector(random, 50);
                    var moved = LightShapes.Strokes(plain with { Position = place, Rotation = turn }, selected);
                    var same = moved.Count == home.Count;
                    for (var s = 0; same && s < home.Count; s++)
                    {
                        same = moved[s].Kind == home[s].Kind && moved[s].Points.Length == home[s].Points.Length;
                        for (var p = 0; same && p < home[s].Points.Length; p++)
                            same = Near(moved[s].Points[p], place + Vector3.Transform(home[s].Points[p], turn), 1e-3f);
                    }
                    Assertions.Check(same, $"{shape}{(selected ? " selected" : string.Empty)}, trial {trial}: every point turned by the rotation and moved by the position");
                }
            }
        }
        var quarter = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        var spot = LightShapes.Strokes(Light(LightShapeId.SpotLight, rotation: quarter), false);
        Assertions.Check(Near(Vector3.Normalize(Centre(spot[LightShapes.ConeSlices - 1].Points)), Vector3.UnitX), "spot turned a quarter about Y: the beam (+Z) goes along +X");
        Assertions.Check(LightShapes.Beam == Vector3.UnitZ, "the beam is the light's +Z, as Brio draws it (p6-map open check 9)");
        var unit = LightShapes.Strokes(Light(LightShapeId.SpotLight, At, Turn), true);
        var scaled = LightShapes.Strokes(Light(LightShapeId.SpotLight, At, Quaternion.Multiply(Turn, 3f)), true);
        Assertions.Check(unit.Count == scaled.Count && unit.Zip(scaled).All(pair => pair.First.Points.Zip(pair.Second.Points).All(points => Near(points.First, points.Second))),
            "a turn that isn't unit length draws as its unit turn");
    }

    static void BadLightsDrawNothing()
    {
        var spot = Light(LightShapeId.SpotLight, At, Turn);
        Assertions.Check(LightShapes.Strokes(spot with { Position = new Vector3(float.NaN, 0, 0) }, true).Count == 0, "a place that isn't finite: nothing");
        Assertions.Check(LightShapes.Strokes(spot with { Position = new Vector3(0, float.PositiveInfinity, 0) }, true).Count == 0, "an endless place: nothing");
        Assertions.Check(LightShapes.Strokes(spot with { Rotation = default }, true).Count == 0, "a zero turn: nothing");
        Assertions.Check(LightShapes.Strokes(spot with { Rotation = new Quaternion(float.NaN, 0, 0, 1) }, true).Count == 0, "a turn that isn't finite: nothing");
        foreach (var shape in new uint[] { 0, 5, 6, 99 })
            Assertions.Check(LightShapes.Strokes(spot with { LightShape = shape }, true).Count == 0, $"shape {shape}: nothing");
        Assertions.Check(LightShapes.Strokes(spot with { Range = float.NaN }, true) is { Count: > 0 } strokes && AllFinite(strokes), "a range that isn't finite draws as none");
    }

    static void ProjectSplitsBehindCamera()
    {
        // A camera at the origin looking down -Z.
        var toClip = Matrix4x4.CreatePerspectiveFieldOfView(1, 1, .1f, 100);
        var origin = new Vector2(10, 20);
        var size = new Vector2(800, 600);
        Vector3[] points = [new(0, 0, -5), new(1, 0, -5), new(0, 0, 5), new(0, 1, -5), new(1, 1, -5), new(2, 2, 5), new(3, 3, -5)];
        var runs = LightShapes.Project(points, toClip, origin, size);
        Assertions.Check(runs.Count == 2 && runs.All(run => run.Length == 2), "a point behind the camera splits the stroke; a point alone draws no line");
        Assertions.Check(runs.Count > 0 && Vector2.Distance(runs[0][0], origin + size / 2) < 1e-3f, "a point straight ahead lands mid-screen");
        Assertions.Check(runs.Count > 1 && runs[1][0].Y < runs[0][0].Y, "a point above lands higher on the screen");
        Assertions.Check(LightShapes.Project([new(0, 0, 5), new(1, 0, 5)], toClip, origin, size).Count == 0, "a stroke wholly behind: no runs");
        Assertions.Check(LightShapes.Project([new(0, 0, -5), new(1, 0, -5), new(2, 0, -5)], toClip, origin, size) is [{ Length: 3 }], "a stroke wholly in front: one run");
    }

    static void SegmentDistance()
    {
        Vector2[] line = [new(0, 0), new(100, 0)];
        Assertions.Check(Near(LightShapes.Distance(line, new Vector2(50, 5)), 5), "distance to the middle of a segment, not only its ends");
        Assertions.Check(Near(LightShapes.Distance(line, new Vector2(-3, 4)), 5), "beyond the end: distance to the end");
        Assertions.Check(Near(LightShapes.Distance(line, new Vector2(103, -4)), 5), "beyond the other end: distance to that end");
        Assertions.Check(Near(LightShapes.Distance([new(0, 0), new(10, 0), new(10, 10)], new Vector2(12, 6)), 2), "the nearest of several segments");
        Assertions.Check(Near(LightShapes.Distance([new(3, 4)], Vector2.Zero), 5), "one point: distance to it");
        Assertions.Check(Near(LightShapes.Distance([new(3, 4), new(3, 4)], Vector2.Zero), 5), "a segment of no length: distance to its point");
        Assertions.Check(float.IsPositiveInfinity(LightShapes.Distance([], Vector2.Zero)), "no points: endless");
    }

    static void HitNearestLight()
    {
        IReadOnlyList<Vector2[]> low = [[new(0, 0), new(100, 0)]];
        IReadOnlyList<Vector2[]> high = [[new(0, 20), new(100, 20)]];
        IReadOnlyList<Vector2[]> none = [];
        Assertions.Check(LightShapes.Hit([low, high], new Vector2(50, 12), 10) == 1, "the nearer light wins");
        Assertions.Check(LightShapes.Hit([low, high], new Vector2(50, 9), 10) == 0, "the other side: the other light");
        Assertions.Check(LightShapes.Hit([low, high], new Vector2(50, 10), 15) == 0, "as near both: the first");
        Assertions.Check(LightShapes.Hit([low, high], new Vector2(50, 12), 4) == -1, "out of reach: none");
        Assertions.Check(LightShapes.Hit([low, high], new Vector2(50, 18), 2) == -1, "reach is strict");
        Assertions.Check(LightShapes.Hit([none, high], new Vector2(50, 18), 5) == 1, "a light with no lines on the screen is skipped");
        Assertions.Check(LightShapes.Hit([], Vector2.Zero, 100) == -1, "no lights: none");
        IReadOnlyList<Vector2[]> two = [[new(500, 500), new(600, 500)], [new(0, 30), new(100, 30)]];
        Assertions.Check(LightShapes.Hit([low, two], new Vector2(50, 27), 10) == 1, "any of a light's lines counts");
    }

    // Two small triangles under one off-centre cursor. A back-facing hair card is nearer than the cheek.
    // Exercise the same projection, ray and mesh pick as placing a light, including rotated letterboxing.
    static void PickThroughPreview()
    {
        var face = new Vector3(.06f, .045f, 0);
        var hair = face + new Vector3(0, 0, .02f);
        var up = new Vector3(0, .06f, 0);
        var right = new Vector3(.06f, 0, 0);
        var z = Vector3.UnitZ;
        var surface = new BodySurface([face - right - up, face + right - up, face + up,
                hair - right - up, hair + right - up, hair + up],
            [z, z, z, -z, -z, -z], [0, 1, 2, 3, 4, 5], [0, 0], [false, true], [0, 0, 0, 1, 1, 1],
            ["cheek", "hair"], [201]);
        var light = Light(LightShapeId.SpotLight, z);
        var view = Matrix4x4.CreateLookAt(z, Vector3.Zero, Vector3.UnitY);
        var fit = new PreviewMouseTransform(1, new(320, 180), new(1280, 720), new(1920, 1080), Vector2.One);
        foreach (var mapping in new PreviewMouseTransform?[] { null, fit, fit with { Rotated = true, Origin = new(717, 108), Size = new(486, 864) } })
        foreach (var ortho in new[] { false, true })
        {
            var frame = new OverlayViewport(new(-150, 70), fit.RenderSize / 2, mapping);
            var lens = ortho ? Matrix4x4.CreateOrthographic(.8f, .45f, .1f, 10)
                : Matrix4x4.CreatePerspectiveFieldOfView(.5f, 16f / 9, .1f, 10);
            var projection = frame.Projection(lens);
            Assertions.Require(PoseGizmo.Project(face, view * projection, frame.Pos, frame.Size, out var mouse) &&
                frame.Contains(mouse) && !frame.Contains(frame.Pos - Vector2.One), "only the shown image is pickable");
            var ray = BodyPlace.Ray(view, projection, mouse, frame.Pos, frame.Size)!.Value;
            var problem = LightPlacement.Pick(surface, ray.Origin, ray.Direction, LightPlacementMode.Key, light, null, out var nearest);
            Assertions.Check(problem == null && nearest is { Bone: "hair" } card && Near(card.Point.Z, hair.Z) &&
                Near(card.Normal, z), "the first triangle wins, including a card facing away");
            problem = LightPlacement.Pick(surface, ray.Origin, ray.Direction, LightPlacementMode.Highlight, light, null,
                out var skipped, ignoreHair: true);
            Assertions.Check(problem == null && skipped is { Bone: "cheek" } cheek && Near(cheek.Point, face) &&
                Near(cheek.Direction, Vector3.Reflect(ray.Direction, z)), "ignoring hair picks the cheek under the same cursor");
        }
    }

    static void GizmoWritesOnlyChanges()
    {
        var light = Light(LightShapeId.SpotLight, At, Turn);
        var before = LightShapes.Gizmo(light);
        Assertions.Check(Near(before.Translation, At) && PoseFixture.Near(PoseGizmo.Rotation(before), Turn), "the gizmo stands at the light, turned like it");

        var (same, none) = LightShapes.Moved(light, before, before);
        Assertions.Check(none == LightFields.None && same == light, "not moved: nothing to write");

        var step = new Vector3(.5f, -1, 2);
        var (moved, moveFields) = LightShapes.Moved(light, before, before * Matrix4x4.CreateTranslation(step));
        Assertions.Check(moveFields == LightFields.Position, "a move: the position alone");
        Assertions.Check(Near(moved.Position, At + step) && moved.Rotation == light.Rotation, "a move: the new place, the turn untouched");

        var turn = Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(-1.2f, .5f, 0));
        var (turned, turnFields) = LightShapes.Moved(light, before, Matrix4x4.CreateFromQuaternion(turn) * Matrix4x4.CreateTranslation(At));
        Assertions.Check(turnFields == LightFields.Rotation, "a turn about the light: the rotation alone");
        Assertions.Check(PoseFixture.Near(turned.Rotation, turn, 1e-5f) && turned.Position == At && MathF.Abs(turned.Rotation.Length() - 1) < 1e-5f, "a turn: the new unit turn, the place untouched");

        var (both, bothFields) = LightShapes.Moved(light, before, Matrix4x4.CreateFromQuaternion(turn) * Matrix4x4.CreateTranslation(At + step));
        Assertions.Check(bothFields == (LightFields.Position | LightFields.Rotation) && Near(both.Position, At + step) && PoseFixture.Near(both.Rotation, turn, 1e-5f),
            "a move and a turn: both");

        var flat = Matrix4x4.CreateScale(0) * Matrix4x4.CreateTranslation(At + step);
        var (_, flatFields) = LightShapes.Moved(light, before, flat);
        Assertions.Check(flatFields == LightFields.Position, "a turn that can't be taken apart isn't given");
        var lost = before;
        lost.M41 = float.NaN;
        var (_, lostFields) = LightShapes.Moved(light, before, lost);
        Assertions.Check(lostFields == LightFields.None, "a place that isn't finite isn't given");
    }

    static void MarkersByRange()
    {
        WorldLightView Found(nint address, Vector3 position, bool visible = true) =>
            new(address, Light(LightShapeId.PointLight, position), visible, null);
        var camera = new Vector3(10, 0, 10);
        var near = Found(0x10, camera + new Vector3(0, 0, 10));
        var far = Found(0x20, camera + new Vector3(31, 0, 0));
        var edge = Found(0x30, camera + new Vector3(0, 30, 0));
        var imported = Found(0x40, camera + new Vector3(5, 0, 0));
        var lost = Found(0x50, new Vector3(float.NaN, 0, 0));
        var off = Found(0x60, camera + new Vector3(0, 0, -3), visible: false);
        var found = new[] { near, far, edge, imported, lost, off };
        var markers = LightShapes.Markers(found, address => address == 0x40, camera, LightShapes.MarkerRange);
        Assertions.Check(markers.Select(marker => marker.Light.Address).SequenceEqual(new nint[] { 0x10, 0x30, 0x60 }),
            "in range (the range itself included), not imported, a place that is a number, the walk's order; the walk's visibility not asked");
        Assertions.Check(markers.Count == 3 && Near(markers[0].Distance, 10) && Near(markers[1].Distance, 30) && Near(markers[2].Distance, 3), "each with its distance from the camera");
        var moved = LightShapes.Markers(found, _ => false, camera + new Vector3(31, 0, 0), LightShapes.MarkerRange);
        Assertions.Check(moved.Select(marker => marker.Light.Address).SequenceEqual(new nint[] { 0x20, 0x40 }), "measured from where the camera is now, not from the walk");
        Assertions.Check(LightShapes.MarkerRange == 30, "Ktisis's 30 metres");
    }

    static void MarkerScale()
    {
        Assertions.Check(LightShapes.MarkerScale(0, 30) == 1, "at the camera: full size");
        Assertions.Check(Near(LightShapes.MarkerScale(30, 30), .6f), "at the range: Ktisis's 0.6");
        Assertions.Check(Near(LightShapes.MarkerScale(15, 30), .8f), "halfway: between");
        Assertions.Check(Near(LightShapes.MarkerScale(90, 30), .6f), "beyond the range: no smaller");
        Assertions.Check(LightShapes.MarkerScale(-5, 30) == 1, "a distance below zero: full size");
        Assertions.Check(LightShapes.MarkerScale(10, 0) == 1 && LightShapes.MarkerScale(float.NaN, 30) == 1, "no range or no distance: full size");
    }
}
