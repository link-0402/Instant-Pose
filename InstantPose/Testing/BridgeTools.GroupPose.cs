using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Windows;

namespace InstantPose.Testing;

/// <summary>
/// The group pose tool: the state (read only, the default), a save of the actors given, a file read, and a load on the actors given, through the
/// same <see cref="GroupPoseActions"/> the group pose window uses. Files only under the system's temp folder.
/// </summary>
internal sealed partial class BridgeTools
{
    /// <summary>The group poses' saves and loads, once the posing core has started.</summary>
    public GroupPoseActions? Groups { get; set; }

    /// <summary>Runs on the bridge's worker thread: a save and a load wait frames for the pose copies.</summary>
    private JsonNode GroupPoseTool(JsonObject arguments)
    {
        var groups = Groups ?? throw new ArgumentException("The posing core hasn't started.");
        var action = String(arguments, "action") ?? "state";
        if (action == "state")
            return OnFramework(() => GroupState(groups));
        if (action is not ("save" or "read" or "load"))
            throw new ArgumentException($"Unknown action '{action}': state, save, read or load.");
        var path = String(arguments, "path") ?? throw new ArgumentException("Give the .ipgroup file's full path, under the temp folder.");
        if (GroupPoses.TestPathProblem(path, Path.GetTempPath()) is { } outside)
            throw new ArgumentException(outside);
        path = Path.GetFullPath(path);
        if (action == "save")
        {
            OnFramework(() => groups.Save(path, GroupActors(arguments), null) is { } refused ? throw new ArgumentException(refused) : true);
            GroupWait(() => groups.Saving);
            if (OnFramework(() => groups.Problem) is { } failed)
                throw new ArgumentException(failed);
        }
        var read = GroupPoses.ReadFile(path);
        if (read.Group is not { } group)
            throw new ArgumentException(read.Problem);
        if (action != "load")
            return new JsonObject
            {
                ["path"] = path,
                ["bytes"] = new FileInfo(path).Length,
                ["people"] = new JsonArray([.. group.People.Select(person => (JsonNode)new JsonObject
                {
                    ["body"] = GroupPoses.BodyLabel(person.Pose),
                    ["bones"] = person.Pose.Bones.Count,
                    ["expressions"] = person.Expressions != null,
                    ["spot"] = CameraRecords.Array(person.Spot),
                    ["turn"] = Quaternion(person.Turn),
                })]),
            };
        bool Option(string name) => arguments[name] is not JsonValue value || !value.TryGetValue<bool>(out var on) || on;
        OnFramework(() => groups.Loader.Start(group, GroupActors(arguments), Option("move"), Option("expressions"), Path.GetFileNameWithoutExtension(path)) is { } refused
            ? throw new ArgumentException(refused) : true);
        GroupWait(() => groups.Loader.Running);
        // The transforms reach the draw objects by the next tick.
        framework.DelayTicks(2).GetAwaiter().GetResult();
        return OnFramework(() => GroupState(groups));
    }

    private void GroupWait(Func<bool> busy)
    {
        for (var tries = 0; tries < 600 && OnFramework(busy); tries++)
            framework.DelayTicks(1).GetAwaiter().GetResult();
    }

    /// <summary>The actors named by object index, in order. Framework thread.</summary>
    private List<ActorId> GroupActors(JsonObject arguments) => arguments["actors"] is JsonArray indexes
        ? [.. indexes.Select(node => node!.GetValue<int>()).Select(index => session.Tracker.Find(index) is { } actor
            ? new ActorId(actor.ObjectIndex, actor.Address)
            : throw new ArgumentException($"Object {index} isn't a GPose actor."))]
        : throw new ArgumentException("Give actors: the object indexes in order.");

    private JsonNode GroupState(GroupPoseActions groups) => new JsonObject
    {
        ["refusal"] = groups.Refusal,
        ["saving"] = groups.Saving,
        ["loading"] = groups.Loader.Running,
        ["saved"] = groups.Message,
        ["saveProblem"] = groups.Problem,
        ["loaded"] = groups.Loader.Message,
        ["loadProblem"] = groups.Loader.Problem,
        ["picked"] = new JsonArray([.. groups.Picked().Select(actor => (JsonNode)actor.ObjectIndex)]),
        ["actors"] = new JsonArray([.. session.Tracker.Actors.Select(actor => (JsonNode)new JsonObject
        {
            ["index"] = actor.ObjectIndex,
            ["undo"] = session.History.UndoCount(actor.ObjectIndex),
            ["redo"] = session.History.RedoCount(actor.ObjectIndex),
            ["theirs"] = editor.Theirs(actor.ObjectIndex),
            ["position"] = groups.Stand(new ActorId(actor.ObjectIndex, actor.Address)) is { } stand ? CameraRecords.Array(stand.Drawn.Position) : null,
            ["rotation"] = groups.Stand(new ActorId(actor.ObjectIndex, actor.Address)) is { } turned ? Quaternion(turned.Drawn.Rotation) : null,
            ["drawOffset"] = session.Actions.Place(actor.ObjectIndex) is { } place ? CameraRecords.Array(place.DrawOffset) : null,
        })]),
    };
}
