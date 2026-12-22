using System.Text.Json.Nodes;
using InstantPose.Posing;

namespace InstantPose.Testing;

/// <summary>
/// The ground tool: Feet to ground and Sit on surface on the posed actor through the same <see cref="Windows.PoseEditor"/> calls the Ground menu makes, and
/// what the last one found and did.
/// </summary>
internal sealed partial class BridgeTools
{
    /// <summary>Runs on the bridge's worker thread: waits for the writer to copy the body partial, then acts and replies on the framework thread.</summary>
    private JsonNode GroundTool(JsonObject arguments)
    {
        var action = String(arguments, "action") ?? "get";
        var body = OnFramework(() =>
        {
            editor.Refresh();
            return editor.Actor != null ? new PartialKey(editor.ActorIndex, SkeletonSlot.Body, 0) : (PartialKey?)null;
        });
        if (body is { } key)
            AwaitCapture(key);
        return OnFramework(() =>
        {
            if (arguments["both_feet"] is JsonValue value && value.TryGetValue<bool>(out var both))
                editor.GroundBothFeet = both;
            var message = action switch
            {
                "get" => null,
                "feet" => editor.FeetToGround() ?? throw new ArgumentException(editor.LastGesture ?? "Feet to ground was refused."),
                "sit" => editor.SitOnSurface() ?? throw new ArgumentException(editor.LastGesture ?? "Sit on surface was refused."),
                _ => throw new ArgumentException($"Unknown action '{action}'."),
            };
            var last = editor.LastGround;
            return (JsonNode)new JsonObject
            {
                ["message"] = message,
                ["gposing"] = session.GPose.IsGPosing,
                ["actor"] = editor.Actor?.ObjectIndex,
                ["bothFeet"] = editor.GroundBothFeet,
                ["heels"] = Round(editor.GroundHeels),
                ["hips"] = last != null ? Round(last.Hips) : null,
                ["changed"] = last?.Pose != null,
                ["feet"] = new JsonArray([.. (last?.Feet ?? []).Select(foot => (JsonNode)new JsonObject
                {
                    ["bone"] = foot.Bone,
                    ["state"] = foot.State.ToString().ToLowerInvariant(),
                    ["before"] = Round(foot.Before),
                    ["after"] = Round(foot.After),
                })]),
                ["lastGesture"] = editor.LastGesture,
                ["undo"] = editor.UndoCount,
                ["redo"] = editor.RedoCount,
            };
        });
    }
}
