using System.Diagnostics;
using System.Numerics;
using System.Text.Json.Nodes;
using Dalamud.Bindings.ImGui;
using InstantPose.Camera;
using InstantPose.Game;
using InstantPose.Posing.Contact;

namespace InstantPose.Testing;

/// <summary>
/// The body surface tool (step H1 of the contact map): the models an actor draws, a surface built for one or more actors through
/// <see cref="BodySurfaces"/> with each stage's time, and on the last surface built the closest spot to a bone or point and the spot a ray from
/// the camera through a screen point hits. Read-only: it changes no setting, edit or game state; the surface lives in this tool until the next build.
/// </summary>
internal sealed partial class BridgeTools
{
    private SurfaceBuild? lastSurface;

    /// <summary>Runs on the bridge's worker thread; the copies hop to the framework thread, the build and queries stay here.</summary>
    private JsonNode SurfaceTool(JsonObject arguments)
    {
        var action = String(arguments, "action") ?? "models";
        switch (action)
        {
            case "models":
            {
                var index = OnFramework(() => ActorIndex(arguments));
                var models = OnFramework(() => session.Surfaces.Models(index));
                return new JsonObject { ["actor"] = index, ["models"] = new JsonArray([.. models.Select(model => (JsonNode)ModelInfoNode(model))]) };
            }
            case "build":
                return SurfaceBuildNode(arguments);
            case "closest":
            {
                var surface = LastSurface();
                var at = SurfaceTarget(arguments);
                var max = SurfaceNumber(arguments, "max") ?? 0.1f;
                var outerOnly = arguments["outer"] is not JsonValue flag || !flag.TryGetValue<bool>(out var on) || on;
                var repeat = Math.Clamp(Int(arguments, "repeat") ?? 200, 1, 100000);
                var watch = Stopwatch.StartNew();
                SurfacePoint? hit = null;
                for (var i = 0; i < repeat; i++)
                    hit = surface.Closest(at, max, outerOnly);
                return new JsonObject
                {
                    ["from"] = Vector(at),
                    ["max"] = max,
                    ["outerOnly"] = outerOnly,
                    ["queryMicroseconds"] = Math.Round(watch.Elapsed.TotalMilliseconds * 1000 / repeat, 2),
                    ["hit"] = hit is { } spot ? SpotNode(surface, spot) : null,
                };
            }
            case "ray":
            {
                var surface = LastSurface();
                var (origin, direction, screen) = OnFramework(() =>
                {
                    if (GameCamera.Read() is not { } camera)
                        throw new ArgumentException("The game camera can't be read.");
                    var viewport = ImGui.GetMainViewport();
                    var point = arguments["screen"] is JsonArray { Count: 2 } given
                        ? new Vector2(given[0]!.GetValue<float>(), given[1]!.GetValue<float>())
                        : viewport.Pos + viewport.Size / 2;
                    var (from, along) = ModelMath.Ray(camera.View, camera.Projection, point, viewport.Pos, viewport.Size);
                    return (from, along, point);
                });
                var max = SurfaceNumber(arguments, "max") ?? 50f;
                var watch = Stopwatch.StartNew();
                var hit = surface.Raycast(origin, direction, max);
                var micro = watch.Elapsed.TotalMilliseconds * 1000;
                JsonNode? back = null;
                if (hit is { } spot)
                    back = OnFramework(() =>
                    {
                        var viewport = ImGui.GetMainViewport();
                        return GameCamera.Read() is { } camera && PoseGizmo.Project(spot.Point, camera.View * camera.Projection, viewport.Pos, viewport.Size, out var projected)
                            ? new JsonArray(Round(projected.X), Round(projected.Y))
                            : null;
                    });
                return new JsonObject
                {
                    ["screen"] = new JsonArray(Round(screen.X), Round(screen.Y)),
                    ["origin"] = Vector(origin),
                    ["direction"] = Vector(direction),
                    ["queryMicroseconds"] = Math.Round(micro, 2),
                    ["hit"] = hit is { } found ? SpotNode(surface, found) : null,
                    ["hitOnScreen"] = back,
                };
            }
            case "forget":
                session.Surfaces.Forget();
                lastSurface = null;
                return new JsonObject { ["message"] = "Forgot the bodies, the decoded models, the deformers and the last surface." };
            default:
                throw new ArgumentException($"Unknown action '{action}': models, build, closest, ray or forget.");
        }
    }

    private JsonObject SurfaceBuildNode(JsonObject arguments)
    {
        var index = OnFramework(() => ActorIndex(arguments));
        var others = arguments["others"] is JsonArray list ? list.Select(node => node!.GetValue<int>()).Where(other => other != index).Distinct().ToList() : [];
        var radius = SurfaceNumber(arguments, "radius") ?? 1.2f;
        if (!(radius > 0))
            radius = float.PositiveInfinity;
        var exclude = Names(arguments, "exclude");
        var below = Names(arguments, "exclude_below");
        var (centre, excluded) = OnFramework(() =>
        {
            foreach (var other in others)
                if (session.Tracker.Find(other) == null)
                    throw new ArgumentException($"No tracked actor at index {other}.");
            var names = session.Surfaces.WithBonesBelow(index, below);
            names.UnionWith(exclude);
            return (SurfaceTarget(arguments, index, "j_sebo_c"), names);
        });
        var outer = arguments["outer"] is not JsonValue flag || !flag.TryGetValue<bool>(out var on) || on;
        if (arguments["cold"] is JsonValue cold && cold.TryGetValue<bool>(out var forget) && forget)
            session.Surfaces.Forget();
        var repeat = Math.Clamp(Int(arguments, "repeat") ?? 1, 1, 20);
        var requests = new List<SurfaceRequest> { new(index, excluded) };
        requests.AddRange(others.Select(other => new SurfaceRequest(other, new HashSet<string>())));
        var totals = new List<double>();
        SurfaceBuild build = null!;
        for (var i = 0; i < repeat; i++)
        {
            build = session.Surfaces.BuildAsync(requests, centre, radius, outer).GetAwaiter().GetResult();
            totals.Add(build.Timings.TotalMs);
        }
        lastSurface = build;
        var surface = build.Surface;
        var t = build.Timings;
        return new JsonObject
        {
            ["actors"] = new JsonArray([.. requests.Select(request => (JsonNode)request.ObjectIndex)]),
            ["centre"] = Vector(centre),
            ["radius"] = float.IsFinite(radius) ? radius : null,
            ["excluded"] = excluded.Count,
            ["vertices"] = surface.VertexCount,
            ["triangles"] = surface.TriangleCount,
            ["outerTriangles"] = outer ? surface.OuterCount() : null,
            ["hairTriangles"] = Enumerable.Range(0, surface.TriangleCount).Count(surface.IsHair),
            ["cell"] = Round(surface.Cell),
            ["medianEdge"] = Round(surface.MedianEdge),
            ["cells"] = surface.CellCount,
            ["timings"] = new JsonObject
            {
                ["framework"] = Ms(t.FrameworkMs),
                ["load"] = Ms(t.LoadMs),
                ["read"] = Ms(t.ReadMs),
                ["decode"] = Ms(t.DecodeMs),
                ["deformer"] = Ms(t.DeformerMs),
                ["skin"] = Ms(t.SkinMs),
                ["grid"] = Ms(t.GridMs),
                ["outer"] = Ms(t.OuterMs),
                ["total"] = Ms(t.TotalMs),
            },
            ["totals"] = new JsonArray([.. totals.Select(total => (JsonNode)Ms(total))]),
            ["bodies"] = new JsonArray([.. build.Bodies.Select(body => (JsonNode)new JsonObject
            {
                ["actor"] = body.Actor,
                ["reader"] = body.Person != null ? "library" : "plugin",
                ["vertices"] = body.Vertices,
                ["triangles"] = body.Triangles,
                ["meshes"] = body.Person is { } person
                    ? new JsonArray([.. person.Meshes.Select(mesh => (JsonNode)$"{mesh.GamePath ?? mesh.File}: {mesh.Cover}, {mesh.CornerCount / 3} triangles")])
                    : null,
                ["skinned"] = body.Used.Skinned,
                ["used"] = body.Used.Kept,
                ["droppedMissingBone"] = body.Used.MissingBone,
                ["droppedLongEdge"] = body.Used.LongEdge,
            })]),
            ["models"] = new JsonArray([.. build.Models.Select(model => (JsonNode)new JsonObject
            {
                ["actor"] = model.Actor,
                ["info"] = ModelInfoNode(model.Info),
                ["vertices"] = model.Vertices,
                ["triangles"] = model.Triangles,
                ["kept"] = model.Kept,
                ["scaling"] = model.Scaling,
                ["problem"] = model.Problem,
            })]),
            ["problems"] = new JsonArray([.. build.Problems.Select(problem => (JsonNode)problem)]),
        };
    }

    private static JsonObject ModelInfoNode(SurfaceModelInfo model) => new()
    {
        ["slot"] = model.Slot,
        ["slotName"] = model.SlotName,
        ["file"] = model.File,
        ["source"] = model.Disk ? "mod" : "game",
        ["gamePath"] = model.GamePath,
        ["attributes"] = $"0x{model.Attributes:X8}",
        ["shapes"] = $"0x{model.Shapes:X8}",
        ["hair"] = model.Hair,
        ["hidden"] = model.Hidden,
        ["placeholder"] = model.Placeholder,
        ["race"] = model.ModelRace,
    };

    private static JsonObject SpotNode(BodySurface surface, SurfacePoint spot) => new()
    {
        ["point"] = Vector(spot.Point),
        ["normal"] = Vector(spot.Normal),
        ["patchNormal"] = Vector(surface.PatchNormal(spot)),
        ["distance"] = Round(spot.Distance),
        ["bone"] = spot.Bone,
        ["actor"] = spot.Actor,
        ["triangle"] = spot.Triangle,
        ["outer"] = surface.IsOuter(spot.Triangle),
        ["hair"] = surface.IsHair(spot.Triangle),
    };

    private BodySurface LastSurface() => lastSurface?.Surface ?? throw new ArgumentException("Build a surface first (action build).");

    /// <summary>The point argument, else the bone argument's place on the actor (index, default your copy), else the fallback bone's. Framework thread for a bone.</summary>
    private Vector3 SurfaceTarget(JsonObject arguments, int? index = null, string? fallback = null)
    {
        if (arguments["point"] is JsonArray)
            return Vector3Of(arguments, "point");
        var bone = String(arguments, "bone") ?? fallback ?? throw new ArgumentException("Give a point or a bone.");
        return OnFrameworkIfNeeded(() =>
        {
            var actor = index ?? ActorIndex(arguments);
            return session.Surfaces.BoneWorld(actor, bone) ?? throw new ArgumentException($"Actor {actor} has no bone {bone} drawn.");
        });
    }

    private T OnFrameworkIfNeeded<T>(Func<T> run) => framework.IsInFrameworkUpdateThread ? run() : OnFramework(run);

    private static HashSet<string> Names(JsonObject arguments, string name) =>
        arguments[name] is JsonArray list ? [.. list.Select(node => node!.GetValue<string>())] : [];

    private static float? SurfaceNumber(JsonObject arguments, string name) =>
        arguments[name] is JsonValue number && number.TryGetValue<float>(out var result) ? result : null;

    private static double Ms(double value) => Math.Round(value, 2);
}
