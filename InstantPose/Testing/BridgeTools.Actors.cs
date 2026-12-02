using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Windows;

namespace InstantPose.Testing;

/// <summary>
/// The actors tool: the tracked GPose actors with which of them Instant Pose spawned, a clone of one spawned (waiting for it to be drawn),
/// and our spawns deleted, one or all. Another tool's actor is never deleted. The actor list's row actions through the same
/// <see cref="ActorRoster"/> the Actors tab uses: pick the actor to pose, rename, hide and show, Move to you, Move to camera; and the GPose
/// target sync's two settings.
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
                var copyLook = arguments["copy_look"] is not JsonValue lookValue || !lookValue.TryGetValue<bool>(out var lookFlag) || lookFlag;
                var wait = arguments["wait"] is not JsonValue waitValue || !waitValue.TryGetValue<bool>(out var waitFlag) || waitFlag;
                var (spawned, problem) = OnFramework(() => session.Spawns.Clone(source, reserve, copyPosition, copyLook));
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
            case "select":
            {
                var index = Int(arguments, "index") ?? throw new ArgumentException("Give the index of the actor to pose.");
                return ActorReply(() =>
                {
                    if (session.Tracker.Find(index) == null)
                        return $"Object {index} isn't a tracked actor.";
                    // A pick, as a row's click: the GPose target follows it when its setting is on.
                    if (!editor.PickActor(index))
                        return "A gesture is under way; end it first.";
                    // With the window closed nothing needs the editor's watches on the new actor's bones.
                    if (!window.IsOpen)
                        editor.Release();
                    return null;
                }, $"Posing object {index}.");
            }
            case "rename":
            {
                var index = Int(arguments, "index") ?? throw new ArgumentException("Give the index of the actor to rename.");
                var name = arguments["name"] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
                return ActorReply(() => roster.Rename(index, name),
                    string.IsNullOrWhiteSpace(name) ? $"Object {index} shows the game's name." : $"Object {index} renamed in the list.");
            }
            case "hide":
            case "show":
            {
                var index = Int(arguments, "index") ?? throw new ArgumentException($"Give the index of the actor to {action}.");
                return ActorReply(() => roster.SetVisible(index, action == "show"), action == "show" ? $"Showed object {index}." : $"Hid object {index}.");
            }
            case "move_to_you":
            {
                var index = Int(arguments, "index") ?? throw new ArgumentException("Give the index of the actor to move.");
                return ActorReply(() => roster.MoveToYou(index), $"Moved object {index} to you.");
            }
            case "move_to_camera":
            {
                var index = Int(arguments, "index") ?? throw new ArgumentException("Give the index of the actor to move.");
                return ActorReply(() => roster.MoveToCamera(index), $"Moved object {index} under the camera.");
            }
            case "target_sync":
            {
                var pickSets = arguments["pick_sets_target"] is JsonValue pickValue && pickValue.TryGetValue<bool>(out var pick) ? pick : (bool?)null;
                var targetPicks = arguments["target_picks"] is JsonValue targetValue && targetValue.TryGetValue<bool>(out var follow) ? follow : (bool?)null;
                return OnFramework(() =>
                {
                    // Reading changes nothing; a change takes the settings hold first, as every other change does.
                    if (pickSets != null || targetPicks != null)
                        settings.Take();
                    if (pickSets is { } setPick)
                        roster.PickSetsTarget = setPick;
                    if (targetPicks is { } setFollow)
                        roster.TargetPicks = setFollow;
                    return new JsonObject
                    {
                        ["message"] = pickSets != null || targetPicks != null ? "Set." : null,
                        ["targetSync"] = TargetSyncNode(),
                        ["settingsHeld"] = settings.Held,
                    };
                });
            }
            default:
                throw new ArgumentException($"Unknown action '{action}'.");
        }
    }

    /// <summary>Runs a row action on the framework thread: its refusal as an error, else the message and the list.</summary>
    private JsonNode ActorReply(Func<string?> run, string done) => OnFramework(() => run() is { } why ? throw new ArgumentException(why) : new JsonObject
    {
        ["message"] = done,
        ["lastGesture"] = editor.LastGesture,
        ["list"] = ActorList(),
    });

    private JsonObject TargetSyncNode() => new()
    {
        ["pickSetsTarget"] = roster.PickSetsTarget,
        ["targetPicks"] = roster.TargetPicks,
    };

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
            ["glamourer"] = session.Looks.Available,
            ["customizePlus"] = session.Profiles.Available,
            // The names whose Penumbra assignment a spawn of ours made and hasn't undone (live spawns' and ones left behind).
            ["ownedAssignments"] = new JsonArray([.. session.Assignments.Names.Select(name => (JsonNode)name)]),
            ["posing"] = editor.ActorIndex,
            ["gposeTarget"] = roster.TargetIndex,
            ["targetSync"] = TargetSyncNode(),
            ["picked"] = new JsonArray([.. session.Picks.Picked.Select(picked => (JsonNode)picked.ObjectIndex)]),
            // In the Actors tab's order: you, our spawns with their companions, then the others.
            ["actors"] = new JsonArray([.. roster.Rows().Select(row => (JsonNode)new JsonObject
            {
                ["index"] = row.Index,
                ["name"] = row.GameName,
                ["shownName"] = row.Name,
                ["renamed"] = row.Name != row.GameName,
                ["kind"] = session.Tracker.Find(row.Index)?.Kind,
                ["whose"] = row.Kind.ToString(),
                ["ours"] = row.Kind == ActorKind.Ours,
                ["stage"] = row.Spawn?.Stage.ToString(),
                ["visible"] = row.Visible,
                ["posing"] = row.Index == editor.ActorIndex,
                ["picked"] = session.Picks.Contains(row.Id),
                ["modelOverride"] = session.Transforms.Get(row.Index) != null,
                ["refused"] = new JsonObject([.. Enum.GetValues<ActorAction>()
                    .Select(rowAction => (rowAction, why: roster.Refusal(row, rowAction)))
                    .Where(pair => pair.why != null)
                    .Select(pair => KeyValuePair.Create(pair.rowAction.ToString(), (JsonNode?)pair.why))]),
                ["collection"] = penumbra ? CollectionNode(row.Index) : null,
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
        // The source's Glamourer state, and its Customize+ profile as a temporary one, are on the spawn now.
        ["glamourer"] = view.Glamourer,
        ["customizePlus"] = view.CustomizePlus,
        ["notes"] = new JsonArray([.. view.Notes.Select(note => (JsonNode)note)]),
    };

    private JsonObject? CollectionNode(int objectIndex) => session.Collections.Current(objectIndex) is { } collection
        ? new JsonObject { ["name"] = collection.Name, ["id"] = collection.Id.ToString(), ["individual"] = collection.Individual }
        : null;
}
