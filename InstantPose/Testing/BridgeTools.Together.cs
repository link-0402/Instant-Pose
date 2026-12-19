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
/// deletes it; and status lists the members' spawns made here. For G5a (section 3.13): ghost_lock (obj, an actor id, env or fog; on, default true;
/// heartbeat, default true: false leaves the lock silent so it expires), ghost_drop (the ghost's connection drops without a close; linger,
/// default true: the relay still lists it; rejoin, default false: back at once as a new member with the same character), ghost_rejoin, and drop
/// (your own connection to the ghost lobby drops with the relay's close code, default 4004; 1006 for one lost without a close; linger, default
/// false). The status adds the reconnect state and tries, each lock's holder and age, and whether a stand-in is held for its member's return.
/// For animation sync (together-animation-sync-plan): ghost_anim tells what the ghost's Animation window plays, and the status adds the shared
/// clock and each member's clip here with its corrections. Every action replies as status, with the action's message. Nothing here touches the
/// user's settings.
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
                "ghost_anim" => dev.GhostAnim(Timeline(arguments, "body"), Timeline(arguments, "overlay"), arguments["speed"] is null ? 1 : Float(arguments, "speed"),
                    Flag(arguments, "paused", false), arguments["time"] is null ? 0 : Float(arguments, "time"), Flag(arguments, "restart", false), ActorId(arguments)),
                "ghost_actor" => GhostActor(dev, arguments, out actorId),
                "ghost_actor_delete" => dev.GhostActorDelete(ActorId(arguments) ?? throw new ArgumentException("Give actor (the spawn's id).")),
                "ghost_leave" => dev.GhostLeave(),
                "ghost_lock" => dev.GhostLock(String(arguments, "obj") ?? throw new ArgumentException("Give obj (an actor id, env or fog)."),
                    Flag(arguments, "on", true), Flag(arguments, "heartbeat", true)),
                "ghost_drop" => dev.GhostDrop(Flag(arguments, "linger", true), Flag(arguments, "rejoin", false)),
                "ghost_rejoin" => dev.GhostRejoin(),
                "drop" => dev.DropSelf(Int(arguments, "code") ?? LoopbackRelay.TimedOut, Flag(arguments, "linger", false)),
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

    /// <summary>A timeline argument: 0 when it isn't given.</summary>
    private static ushort Timeline(JsonObject arguments, string name) => Int(arguments, name) is { } timeline
        ? timeline is >= 0 and <= ushort.MaxValue ? (ushort)timeline : throw new ArgumentException($"{name} must be a timeline id, 0 to {ushort.MaxValue}.")
        : (ushort)0;

    /// <summary>A true or false argument, or <paramref name="otherwise"/> when it isn't given.</summary>
    private static bool Flag(JsonObject arguments, string name, bool otherwise) => arguments[name]?.GetValue<bool>() ?? otherwise;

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
            ["stateText"] = session.StateText,
            ["code"] = session.Code,
            ["ghostLobby"] = dev.GhostLobby,
            ["you"] = session.You,
            ["controller"] = session.Controller,
            ["host"] = session.Host,
            ["asking"] = session.Asking,
            ["problem"] = session.Problem,
            ["note"] = session.Note,
            ["reconnect"] = session.State == TogetherState.Reconnecting
                ? new JsonObject { ["tries"] = session.Tries, ["nextInMs"] = session.NextTry, ["forMs"] = session.ReconnectingFor, ["lost"] = session.Lost }
                : null,
            ["locks"] = new JsonArray([.. session.LockList.Select(held => (JsonNode)new JsonObject
            {
                ["obj"] = held.Object, ["holder"] = held.Holder, ["you"] = held.Holder == session.You, ["ageMs"] = held.Age, ["silentMs"] = held.Silent,
            })]),
            ["heldActors"] = session.Scene?.HeldActors,
            ["swept"] = session.Scene?.Swept,
            ["reverted"] = session.Scene?.Reverted,
            ["superseded"] = session.Dropped(DropReason.Superseded),
            ["members"] = new JsonArray(session.Members.Select(member => (JsonNode)new JsonObject
            {
                ["id"] = member.Id,
                ["you"] = member.Id == session.You,
                ["name"] = member.Hello?.Name,
                ["world"] = member.Hello?.World,
                ["refused"] = member.Refused,
                ["conflict"] = member.Conflict,
                ["standIn"] = dev.StandIns.StatusOf(member.Id) is { } standIn ? StandInJson(standIn) : null,
            }).ToArray()),
            // Stand-ins whose member isn't in the lobby now: held for their return.
            ["heldStandIns"] = new JsonArray([.. dev.StandIns.Statuses.Where(standIn => session.Member(standIn.Member) == null)
                .Select(standIn => (JsonNode)StandInJson(standIn))]),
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
                    ["locks"] = new JsonArray([.. ghost.Locks.Select(held => (JsonNode)new JsonObject { ["obj"] = held.Key, ["heartbeat"] = held.Value })]),
                }
                : null,
            ["apply"] = new JsonObject
            {
                ["pending"] = session.Apply.Pending,
                ["applied"] = session.Apply.Applied,
                ["failed"] = session.Apply.Failed,
                ["problem"] = session.Apply.Problem,
            },
            // The shared clock: server minus local, its samples, the newest ack's age and round trip.
            ["clock"] = new JsonObject
            {
                ["offsetMs"] = session.Clock.Offset,
                ["ackSamples"] = session.Clock.Acks,
                ["frameSamples"] = session.Clock.Frames,
                ["lastAckAgeMs"] = session.LastAckAge,
                ["rttMs"] = session.Clock.RoundTrip,
                ["serverNowMs"] = session.ServerNow,
            },
            // Other members' clips here: the actor each plays on, what, and the corrections (seconds the clip was off, last; how many).
            ["anims"] = new JsonArray([.. (session.Anims?.Statuses ?? []).Select(anim => (JsonNode)new JsonObject
            {
                ["id"] = anim.Id.ToString("D"), ["index"] = anim.ObjectIndex, ["body"] = anim.Body, ["overlay"] = anim.Overlay, ["speed"] = anim.Speed,
                ["paused"] = anim.Paused, ["refusal"] = anim.Refusal, ["lastCorrectionMs"] = anim.LastCorrection * 1000, ["corrections"] = anim.Corrections,
            })]),
        };
    }

    private static JsonObject StandInJson(StandInStatus standIn) => new()
    {
        ["member"] = standIn.Member, ["state"] = standIn.State.ToString(), ["text"] = standIn.Text, ["index"] = standIn.ObjectIndex, ["problem"] = standIn.Problem,
        ["error"] = standIn.Error, ["held"] = standIn.Held,
    };
}
