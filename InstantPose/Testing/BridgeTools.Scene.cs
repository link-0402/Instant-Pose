using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Windows;

namespace InstantPose.Testing;

/// <summary>
/// The scene tool (P8.2, p8-map section 9): capture (read only, the default) reads the scene as Save scene does, through the same
/// <see cref="SceneSaver"/>, and replies with its summary, what it leaves out and why, and the size of its JSON, writing nothing; save does the
/// same and writes the file at path, which must be a <c>.ipscene</c> under the system's temp folder (no test writes into the user's folders),
/// then reads it back. The capture's own watches are taken off again; the window's capture and picture are left alone.
/// </summary>
internal sealed partial class BridgeTools
{
    /// <summary>Runs on the bridge's worker thread: the capture waits frames for the poses' copies.</summary>
    private JsonNode SceneTool(JsonObject arguments)
    {
        var action = String(arguments, "action") ?? "capture";
        switch (action)
        {
            case "capture":
            {
                var captured = SceneCaptureNow();
                return SceneNode(captured, captured.Scene is { } scene ? SceneRecords.Write(scene, out _)?.Length : null);
            }
            case "save":
            {
                var path = String(arguments, "path") ?? throw new ArgumentException("Give the .ipscene file's full path, under the temp folder.");
                if (SceneFiles.TestPathProblem(path, Path.GetTempPath()) is { } outside)
                    throw new ArgumentException(outside);
                path = Path.GetFullPath(path);
                var captured = SceneCaptureNow();
                if (captured.Scene is not { } scene)
                    throw new ArgumentException(captured.Problem ?? "Nothing was captured.");
                if (SceneFiles.Save(path, scene, out var bytes) is { } problem)
                    throw new ArgumentException(problem);
                var node = SceneNode(captured, bytes);
                var back = SceneRecords.Read(File.ReadAllBytes(path));
                node["path"] = path;
                node["readBack"] = new JsonObject
                {
                    ["problem"] = back.Problem,
                    ["leftOut"] = new JsonArray([.. back.LeftOut.Select(item => (JsonNode)item)]),
                    ["actors"] = back.Scene?.Actors.Count,
                };
                return node;
            }
            default:
                throw new ArgumentException($"Unknown action '{action}': capture or save.");
        }
    }

    /// <summary>Watches the saved actors' partials, waits for their copies (at most <see cref="SceneSaver.CaptureFrames"/> frames), captures, and takes its watches off.</summary>
    private SceneCaptured SceneCaptureNow()
    {
        var saver = OnFramework(() => window.Scene) ?? throw new ArgumentException("The posing core hasn't started.");
        var keys = new HashSet<PartialKey>();
        try
        {
            OnFramework(() =>
            {
                if (saver.Refusal is { } refused)
                    throw new ArgumentException(refused);
                saver.Watch(keys);
                return 0;
            });
            for (var frame = 0; frame < SceneSaver.CaptureFrames; frame++)
            {
                framework.DelayTicks(1).GetAwaiter().GetResult();
                if (OnFramework(() =>
                    {
                        saver.Watch(keys);
                        return saver.CopiesReady();
                    }))
                    break;
            }
            return OnFramework(saver.Capture);
        }
        finally
        {
            OnFramework(() =>
            {
                saver.Unwatch(keys);
                return 0;
            });
        }
    }

    /// <summary>The capture as the tool replies it: captured, problem, summary, the counts, the left-out list and the JSON's size.</summary>
    private static JsonObject SceneNode(SceneCaptured captured, int? bytes)
    {
        var scene = captured.Scene;
        return new JsonObject
        {
            ["captured"] = scene != null,
            ["problem"] = captured.Problem,
            ["summary"] = captured.Summary,
            ["territory"] = scene?.Territory,
            ["map"] = scene?.Map,
            ["actors"] = scene == null ? null : new JsonArray([.. scene.Actors.Select(actor => (JsonNode)new JsonObject
            {
                ["name"] = actor.Name,
                ["you"] = actor.You,
                ["spot"] = new JsonArray(actor.Spot.X, actor.Spot.Y, actor.Spot.Z),
                ["yaw"] = actor.Yaw,
                ["model"] = actor.Model != null,
                ["pose"] = actor.Pose?.Bones.Count,
                ["look"] = actor.Look != null,
                ["hidden"] = actor.Hidden,
                ["companion"] = actor.Companion?.ToString(),
                ["links"] = actor.Links is not { } links ? null : new JsonObject
                {
                    ["collection"] = links.Collection?.Name,
                    ["design"] = links.Design?.Name,
                    ["profile"] = links.Profile?.Name,
                    ["glamourer"] = links.Glamourer != null,
                    ["mcdf"] = links.Mcdf is { } mcdf ? $"{mcdf.Name} ({mcdf.Size} bytes)" : null,
                },
            })]),
            ["props"] = scene?.Props.Count,
            ["lights"] = scene?.Lights.Count,
            ["cameras"] = scene?.Cameras.Count,
            ["environment"] = scene?.Environment != null,
            ["leftOut"] = new JsonArray([.. captured.LeftOut.Select(item => (JsonNode)item)]),
            ["bytes"] = bytes,
        };
    }
}
