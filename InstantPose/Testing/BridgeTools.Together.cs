using System.Globalization;
using System.Text.Json.Nodes;
using InstantPose.Together;

namespace InstantPose.Testing;

/// <summary>
/// GPose Together's tool (G3, gpose-together-map section 3.11), for a stand-in round on one client: status (read-only, the default) reports the
/// session, every member with their stand-in, the sources hidden, the ghost and the applies; map maps a member's stand-in by hand (or back to
/// auto); ghost_start, ghost_pose, ghost_model and ghost_leave drive the ghost member (<see cref="TogetherDev"/>), and leave leaves the lobby
/// (a ghost lobby with its ghost). For G4b's synced actors, ghost_actor makes (or, given actor, changes) a spawn of the ghost's with a look from a
/// .chara path or a GPose actor's index and a name, replying with its id; ghost_pose and ghost_model pose it given actor; ghost_actor_delete
/// deletes it; and status lists the members' spawns made here. Every action replies as status, with the action's message. Nothing here touches the user's settings.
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
            Guid? actorId = null;
            var message = action switch
            {
                "status" => null,
                "map" => dev.Map(Int(arguments, "member") ?? throw new ArgumentException("Give member."),
                    String(arguments, "target") ?? Int(arguments, "index")?.ToString(CultureInfo.InvariantCulture) ?? throw new ArgumentException("Give index, or target auto.")),
                "ghost_start" => Int(arguments, "index") is { } index ? dev.StartGhost(index, null)
                    : String(arguments, "name") is { } name ? dev.StartGhost(null, name)
                    : throw new ArgumentException("Give index (1 to 199) or name."),
                "ghost_pose" => dev.GhostPose(String(arguments, "path") ?? json ?? throw new ArgumentException("Give path or json."), ActorId(arguments)),
                "ghost_model" => arguments["position"] is JsonArray
                    ? dev.GhostModel(Vector3Of(arguments, "position"), arguments["yaw"] is null ? 0 : Float(arguments, "yaw"), ActorId(arguments))
                    : throw new ArgumentException("Give position [x, y, z]."),
                "ghost_actor" => GhostActor(dev, arguments, out actorId),
                "ghost_actor_delete" => dev.GhostActorDelete(ActorId(arguments) ?? throw new ArgumentException("Give actor (the spawn's id).")),
                "ghost_leave" => dev.GhostLeave(),
                "leave" => Leave(dev),
                _ => throw new ArgumentException($"Unknown action '{action}'."),
            };
            var status = TogetherStatus(dev);
            status["message"] = message;
            if (actorId is { } made)
                status["actor"] = made.ToString("D");
            return (JsonNode)status;
        });
    }

    /// <summary>The ghost's spawn: <c>name</c>, <c>path</c> (a .chara file) or <c>index</c> (a GPose actor's look), <c>player</c>, and <c>actor</c> to change one.</summary>
    private static string GhostActor(TogetherDev dev, JsonObject arguments, out Guid? id)
    {
        var name = String(arguments, "name") ?? throw new ArgumentException("Give name.");
        var path = String(arguments, "path");
        var index = Int(arguments, "index");
        if (path == null && index == null)
            throw new ArgumentException("Give path (a .chara file) or index (a GPose actor) for the look.");
        (id, var message) = dev.GhostActor(name, path, index, arguments["player"]?.GetValue<bool>() == true, ActorId(arguments));
        return message;
    }

    /// <summary>The <c>actor</c> argument: a spawn's sync id.</summary>
    private static Guid? ActorId(JsonObject arguments) =>
        String(arguments, "actor") is not { } text ? null : Guid.TryParse(text, out var id) ? id : throw new ArgumentException($"'{text}' isn't an actor id.");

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
            // Other members' spawns made here (G4b): never masked here, the Bridge's own reply.
            ["remoteActors"] = new JsonArray([.. (dev.Actors?.Statuses ?? []).Select(actor => (JsonNode)new JsonObject
            {
                ["id"] = actor.Id.ToString("D"),
                ["creator"] = actor.Creator,
                ["name"] = actor.Name,
                ["stage"] = actor.Stage.ToString(),
                ["index"] = actor.ObjectIndex,
                ["resolves"] = session.Ids.Resolve(actor.Id),
                ["problem"] = actor.Problem,
            })]),
            ["ghost"] = dev.Ghost is { } ghost
                ? new JsonObject
                {
                    ["name"] = ghost.Hello.Name, ["world"] = ghost.Hello.World, ["character"] = ghost.Character.ToString("D"), ["joined"] = ghost.Joined,
                    ["member"] = ghost.Member, ["actors"] = new JsonArray([.. ghost.Actors.Select(actor => (JsonNode)actor.ToString("D"))]),
                }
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
