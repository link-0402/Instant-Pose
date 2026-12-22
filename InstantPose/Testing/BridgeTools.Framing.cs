using System.Numerics;
using System.Text.Json.Nodes;
using Dalamud.Bindings.ImGui;
using InstantPose.Camera;
using InstantPose.Game;
using InstantPose.Windows;

namespace InstantPose.Testing;

/// <summary>
/// The framing tool: one shot framed with the current camera through the camera panel's own call (<see cref="CameraPanel.Frame"/>), then, once a
/// game camera has settled and the lens has eased in, where what the shot shows lies in the frame, by the game's own view and projection.
/// </summary>
internal sealed partial class BridgeTools
{
    // The game eases its field of view toward the lens over a few frames.
    private const int FramingEase = 60;

    /// <summary>Runs on the bridge's worker thread: it waits for the camera a frame at a time.</summary>
    private JsonNode FramingTool(JsonObject arguments)
    {
        T Choice<T>(string name, T fallback) where T : struct, Enum => String(arguments, name) is not { } text ? fallback
            : Enum.TryParse<T>(text, true, out var value) && Enum.IsDefined(value) ? value
            : throw new ArgumentException($"{name}: {string.Join(", ", Enum.GetNames<T>())}, not '{text}'.");
        var shot = Choice("shot", FramingShot.Face);
        var from = Choice("from", FramingFrom.Front);
        var height = Choice("height", FramingHeight.Eye);
        var lens = arguments["set_lens"] is null || Bool(arguments, "set_lens");

        var (done, note, placing) = OnFramework(() =>
        {
            var (framed, said, why) = CameraPanel.Frame(session, editor, freeKeys.Guides, shot, from, height, lens);
            return (framed ?? throw new ArgumentException(why), said, session.CameraControl.Placement);
        });
        for (var wait = 0; placing != null && wait < CameraPlacement.MaxTicks && OnFramework(() => session.CameraControl.Placement == placing); wait++)
            framework.DelayTicks(1).GetAwaiter().GetResult();
        framework.DelayTicks(FramingEase).GetAwaiter().GetResult();
        return OnFramework(() =>
        {
            var node = CameraNode(session.CameraHooks.Scans, $"Framed {shot} from {from}, {height}, with camera {session.Cameras.Current.Name}.");
            if (placing != null)
                node["settled"] = PlacementNode(placing);
            node["framing"] = FramingNode(done.Shot, done.Bodies, done.Frame, shot, note);
            return (JsonNode)node;
        });
    }

    /// <summary>
    /// The shot asked for against the view shown: its bounds are what it shows (its bones, without the room round them) as parts of the frame, 0
    /// to 1 from the frame's top left. Framework thread.
    /// </summary>
    private JsonObject FramingNode(CameraShot planned, List<FramedBody> bodies, GuideRect frame, FramingShot shot, string? note)
    {
        var node = new JsonObject
        {
            ["note"] = note,
            ["bodies"] = bodies.Count,
            ["position"] = Vector(planned.Pose.Position),
            ["yaw"] = Round(planned.Pose.Yaw),
            ["pitch"] = Round(planned.Pose.Pitch),
            ["distance"] = Round(planned.Distance),
            ["zoom"] = planned.Zoom is { } zoom ? Round(zoom) : null,
            ["orthoHeight"] = planned.OrthoHeight is { } tall ? Round(tall) : null,
            ["frame"] = new JsonArray(Round(frame.Min.X), Round(frame.Min.Y), Round(frame.Max.X), Round(frame.Max.Y)),
        };
        if (session.CameraControl.ViewPose is { } shown)
        {
            node["offBy"] = Round(Vector3.Distance(shown.Position, planned.Pose.Position));
            node["shownYaw"] = Round(shown.Yaw);
            node["shownPitch"] = Round(shown.Pitch);
        }
        if (GameCamera.Read() is not { } camera)
            return node;
        var points = new List<FramedPoint>();
        foreach (var body in bodies)
            CameraFraming.Points(body, shot, points);
        var (min, max, behind) = (new Vector2(float.MaxValue), new Vector2(float.MinValue), 0);
        foreach (var point in points)
        {
            if (!PoseGizmo.Project(point.At, camera.View * camera.Projection, Vector2.Zero, ImGui.GetMainViewport().Size, out var at))
            {
                behind++;
                continue;
            }
            at = (at - frame.Min) / frame.Size;
            (min, max) = (Vector2.Min(min, at), Vector2.Max(max, at));
        }
        node["points"] = points.Count;
        node["behind"] = behind;
        if (behind < points.Count)
        {
            node["bounds"] = new JsonArray(Round(min.X), Round(min.Y), Round(max.X), Round(max.Y));
            node["inside"] = behind == 0 && min.X >= 0 && min.Y >= 0 && max.X <= 1 && max.Y <= 1;
        }
        return node;
    }
}
