using System.Globalization;
using System.Text.Json.Nodes;
using InstantPose.Together;

namespace InstantPose.Testing;

/// <summary>
/// GPose Together's tool (G3, gpose-together-map section 3.11), for a stand-in round on one client: status (read-only, the default) reports the
/// session, every member with their stand-in, the sources hidden, the ghost and the applies; map maps a member's stand-in by hand (or back to
/// auto); ghost_start, ghost_pose, ghost_model and ghost_leave drive the ghost member (<see cref="TogetherDev"/>), and leave leaves the lobby
/// (a ghost lobby with its ghost). Every action replies as status, with the action's message. Nothing here touches the user's settings.
/// </summary>
internal sealed partial class BridgeTools
{
    /// <summary>GPose Together's dev entries, set once it runs; null before and after.</summary>
    public TogetherDev? Together { get; set; }

    private JsonNode TogetherTool(JsonObject arguments)
    {
        var action = String(arguments, "action") ?? "status";
        // A pose's JSON may come as an object.
        var json = arguments["json"] is JsonObject jsonObject ? jsonObject.ToJsonString() : String(arguments, "json");
        return OnFramework(() =>
        {
            var dev = Together ?? throw new ArgumentException("GPose Together isn't running.");
            var message = action switch
            {
                "status" => null,
                "map" => dev.Map(Int(arguments, "member") ?? throw new ArgumentException("Give member."),
                    String(arguments, "target") ?? Int(arguments, "index")?.ToString(CultureInfo.InvariantCulture) ?? throw new ArgumentException("Give index, or target auto.")),
                "ghost_start" => Int(arguments, "index") is { } index ? dev.StartGhost(index, null)
                    : String(arguments, "name") is { } name ? dev.StartGhost(null, name)
                    : throw new ArgumentException("Give index (1 to 199) or name."),
                "ghost_pose" => dev.GhostPose(String(arguments, "path") ?? json ?? throw new ArgumentException("Give path or json.")),
                "ghost_model" => arguments["position"] is JsonArray
                    ? dev.GhostModel(Vector3Of(arguments, "position"), arguments["yaw"] is null ? 0 : Float(arguments, "yaw"))
                    : throw new ArgumentException("Give position [x, y, z]."),
                "ghost_leave" => dev.GhostLeave(),
                "leave" => Leave(dev),
                _ => throw new ArgumentException($"Unknown action '{action}'."),
            };
            var status = TogetherStatus(dev);
            status["message"] = message;
            return (JsonNode)status;
        });
    }

    private static string Leave(TogetherDev dev)
    {
        dev.Session.Leave();
        dev.EndGhost();
        return "Left the lobby.";
    }

    private static JsonObject TogetherStatus(TogetherDev dev)
    {
        var session = dev.Session;
        return new JsonObject
        {
            ["state"] = session.State.ToString(),
            ["code"] = session.Code,
            ["ghostLobby"] = dev.GhostLobby,
            ["you"] = session.You,
            ["controller"] = session.Controller,
            ["problem"] = session.Problem,
            ["members"] = new JsonArray(session.Members.Select(member => (JsonNode)new JsonObject
            {
                ["id"] = member.Id,
                ["you"] = member.Id == session.You,
                ["name"] = member.Hello?.Name,
                ["world"] = member.Hello?.World,
                ["refused"] = member.Refused,
                ["conflict"] = member.Conflict,
                ["standIn"] = dev.StandIns.StatusOf(member.Id) is { } standIn
                    ? new JsonObject { ["state"] = standIn.State.ToString(), ["text"] = standIn.Text, ["index"] = standIn.ObjectIndex, ["problem"] = standIn.Problem, ["error"] = standIn.Error }
                    : null,
            }).ToArray()),
            ["hiddenSources"] = dev.Game.HiddenCount,
            ["ghost"] = dev.Ghost is { } ghost
                ? new JsonObject { ["name"] = ghost.Hello.Name, ["world"] = ghost.Hello.World, ["character"] = ghost.Character.ToString("D"), ["joined"] = ghost.Joined }
                : null,
            ["apply"] = new JsonObject
            {
                ["pending"] = session.Apply.Pending,
                ["applied"] = session.Apply.Applied,
                ["failed"] = session.Apply.Failed,
                ["problem"] = session.Apply.Problem,
            },
        };
    }
}
