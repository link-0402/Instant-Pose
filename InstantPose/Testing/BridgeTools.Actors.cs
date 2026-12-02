using System.Text.Json.Nodes;
using InstantPose.Game;

namespace InstantPose.Testing;

/// <summary>
/// The actors tool: the tracked GPose actors with which of them Instant Pose spawned, a clone of one spawned (waiting for it to be drawn),
/// and our spawns deleted, one or all. Another tool's actor is never deleted.
/// </summary>
internal sealed partial class BridgeTools
{
    // How long a spawn is waited for to settle.
    private static readonly TimeSpan SpawnWait = TimeSpan.FromSeconds(5);

    /// <summary>Runs on the bridge's worker thread: a spawn waits for frames.</summary>
    private JsonNode ActorsTool(JsonObject arguments)
    {
        var action = String(arguments, "action") ?? "list";
        switch (action)
        {
            case "list":
                return OnFramework(ActorList);
            case "spawn":
            {
                var source = Int(arguments, "source") ?? GPoseIndices.First;
                var reserve = Bool(arguments, "reserve_companion");
                var copyPosition = Bool(arguments, "copy_position");
                var wait = arguments["wait"] is not JsonValue waitValue || !waitValue.TryGetValue<bool>(out var waitFlag) || waitFlag;
                var (spawned, problem) = OnFramework(() => session.Spawns.Clone(source, reserve, copyPosition));
                if (spawned is not { } made)
                    throw new ArgumentException(problem);
                var started = DateTime.UtcNow;
                var view = made;
                while (wait && !view.Settled && DateTime.UtcNow - started < SpawnWait)
                {
                    Thread.Sleep(50);
                    if (OnFramework(() => session.Spawns.Views.FirstOrDefault(other => other.Actor == made.Actor)) is not { } now)
                        throw new ArgumentException($"The spawn at object {made.Actor.ObjectIndex} went before it settled.");
                    view = now;
                }
                return OnFramework(() => new JsonObject
                {
                    ["message"] = view.Settled ? $"Spawned {view.Name} at object {view.Actor.ObjectIndex}." :
                        $"Spawned {view.Name} at object {view.Actor.ObjectIndex}; {(wait ? "not settled in time" : "not waited for")}.",
                    ["waitedMs"] = (int)(DateTime.UtcNow - started).TotalMilliseconds,
                    ["spawned"] = SpawnNode(view),
                    ["list"] = ActorList(),
                });
            }
            case "delete":
            {
                var index = Int(arguments, "index") ?? throw new ArgumentException("Give the index of the actor to delete.");
                return OnFramework(() => session.Spawns.Delete(index) is { } why ? throw new ArgumentException(why) : new JsonObject
                {
                    ["message"] = $"Deleted object {index}.",
                    ["list"] = ActorList(),
                });
            }
            case "delete_all":
                return OnFramework(() => new JsonObject
                {
                    ["message"] = $"Deleted {session.Spawns.DeleteAll()} spawned actors.",
                    ["list"] = ActorList(),
                });
            default:
                throw new ArgumentException($"Unknown action '{action}'.");
        }
    }

    /// <summary>The tracked actors (ours marked) and our spawns, with their Penumbra collections. Framework thread.</summary>
    private JsonObject ActorList()
    {
        var penumbra = session.Collections.Available;
        var views = session.Spawns.Views;
        return new JsonObject
        {
            ["gposing"] = session.GPose.IsGPosing,
            ["guard"] = new JsonObject
            {
                ["installed"] = session.Spawner.GuardProblem == null,
                ["problem"] = session.Spawner.GuardProblem,
            },
            ["penumbra"] = penumbra,
            // The names whose Penumbra assignment a spawn of ours made and hasn't undone (live spawns' and ones left behind).
            ["ownedAssignments"] = new JsonArray([.. session.Assignments.Names.Select(name => (JsonNode)name)]),
            ["actors"] = new JsonArray([.. session.Tracker.Actors.Select(actor =>
            {
                var ours = views.FirstOrDefault(view => view.Actor.ObjectIndex == actor.ObjectIndex);
                return (JsonNode)new JsonObject
                {
                    ["index"] = actor.ObjectIndex,
                    ["name"] = actor.Name,
                    ["kind"] = actor.Kind,
                    ["ours"] = ours != null,
                    ["stage"] = ours?.Stage.ToString(),
                    ["collection"] = penumbra ? CollectionNode(actor.ObjectIndex) : null,
                };
            })]),
            ["spawns"] = new JsonArray([.. views.Select(view => (JsonNode)SpawnNode(view))]),
        };
    }

    private JsonObject SpawnNode(SpawnView view) => new()
    {
        ["index"] = view.Actor.ObjectIndex,
        ["slot"] = view.Actor.Slot,
        ["address"] = $"0x{view.Actor.Address:X}",
        ["name"] = view.Name,
        ["source"] = view.SourceIndex,
        ["stage"] = view.Stage.ToString(),
        ["settled"] = view.Settled,
        ["tracked"] = session.Tracker.Find(view.Actor.ObjectIndex) is { } actor && actor.Address == view.Actor.Address,
        ["collection"] = view.Collection,
        ["notes"] = new JsonArray([.. view.Notes.Select(note => (JsonNode)note)]),
    };

    private JsonObject? CollectionNode(int objectIndex) => session.Collections.Current(objectIndex) is { } collection
        ? new JsonObject { ["name"] = collection.Name, ["id"] = collection.Id.ToString(), ["individual"] = collection.Individual }
        : null;
}
