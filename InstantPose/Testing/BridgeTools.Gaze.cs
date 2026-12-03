using System.Text.Json.Nodes;
using InstantPose.Game;

namespace InstantPose.Testing;

/// <summary>
/// The gaze tool: the writer's gaze overlay (actors turned), every actor's gaze with the spot it aims at this frame, what the overlay turned
/// for it in the writer's last frame and the edited bones it also turns, and one actor's gaze set or cleared through the same
/// <see cref="ActorGazes"/> the posing window's Gaze section uses. Gaze isn't a setting: nothing here touches the configuration.
/// </summary>
internal sealed partial class BridgeTools
{
    private static readonly string[] GazePartNames = ["body", "head", "eyes"];

    /// <summary>Runs on the bridge's worker thread: a set or clear waits two frames, so the reply shows the overlay's work.</summary>
    private JsonNode GazeTool(JsonObject arguments)
    {
        var action = String(arguments, "action") ?? "get";
        var index = Int(arguments, "index");
        switch (action)
        {
            case "get":
                return OnFramework(() => GazeNode(index, null));
            case "set":
            {
                if (index is not { } wanted)
                    throw new ArgumentException("Give the index of the actor.");
                var parts = GazePartsArgument(arguments);
                var mode = String(arguments, "mode") is { } modeText
                    ? Enum.TryParse<GazeMode>(modeText, true, out var parsed) && Enum.IsDefined(parsed) ? parsed
                    : throw new ArgumentException($"Unknown mode '{modeText}': none, camera, position or actor.")
                    : (GazeMode?)null;
                var position = arguments["position"] is JsonArray ? Vector3Of(arguments, "position") : (System.Numerics.Vector3?)null;
                var targetIndex = Int(arguments, "target");
                OnFramework(() =>
                {
                    var actor = session.Tracker.Find(wanted) ?? throw new ArgumentException($"Object {wanted} isn't a tracked actor.");
                    var id = new ActorId(wanted, actor.Address);
                    var old = session.Gazes.Get(id) ?? new ActorGaze(GazeParts.None, GazeMode.None);
                    var target = old.Target;
                    if (targetIndex is { } t)
                        target = session.Tracker.Find(t) is { } other ? new ActorId(t, other.Address) : throw new ArgumentException($"Object {t} isn't a tracked actor.");
                    var gaze = old with { Parts = parts ?? old.Parts, Mode = mode ?? old.Mode, Position = position ?? old.Position, Target = target };
                    return session.Gazes.Set(id, gaze) is { } why ? throw new ArgumentException(why) : true;
                });
                framework.DelayTicks(2).GetAwaiter().GetResult();
                return OnFramework(() => GazeNode(wanted, $"Set object {wanted}'s gaze."));
            }
            case "clear":
            {
                var message = OnFramework(() =>
                {
                    if (index is not { } wanted)
                    {
                        var count = session.Gazes.Count;
                        session.Gazes.Clear();
                        return $"Cleared {count} gazes.";
                    }
                    var actor = session.Tracker.Find(wanted) ?? throw new ArgumentException($"Object {wanted} isn't a tracked actor.");
                    return session.Gazes.Clear(new ActorId(wanted, actor.Address)) ? $"Cleared object {wanted}'s gaze." : $"Object {wanted} had no gaze.";
                });
                framework.DelayTicks(2).GetAwaiter().GetResult();
                return OnFramework(() => GazeNode(index, message));
            }
            default:
                throw new ArgumentException($"Unknown action '{action}'.");
        }
    }

    /// <summary>The parts argument: a name or an array of names (body, head, eyes, all, none); null when missing.</summary>
    private static GazeParts? GazePartsArgument(JsonObject arguments)
    {
        var given = arguments["parts"];
        if (given == null)
            return null;
        IEnumerable<string> names = given switch
        {
            JsonArray array => array.Select(item => item is JsonValue value && value.TryGetValue<string>(out var text) ? text : throw new ArgumentException("parts: give names.")),
            JsonValue value when value.TryGetValue<string>(out var text) => [text],
            _ => throw new ArgumentException("parts: give a name or an array of names."),
        };
        var parts = GazeParts.None;
        foreach (var name in names)
            parts |= name.ToLowerInvariant() switch
            {
                "body" => GazeParts.Body,
                "head" => GazeParts.Head,
                "eyes" => GazeParts.Eyes,
                "all" => GazeParts.All,
                "none" => GazeParts.None,
                _ => throw new ArgumentException($"Unknown part '{name}': body, head, eyes, all or none."),
            };
        return parts;
    }

    /// <summary>The overlay's counts and every gaze; with <paramref name="index"/>, that actor's own state too. Framework thread.</summary>
    private JsonObject GazeNode(int? index, string? message)
    {
        var writer = session.Writer;
        var node = new JsonObject
        {
            ["message"] = message,
            ["gposing"] = session.GPose.IsGPosing,
            ["overlay"] = new JsonObject
            {
                // The writer's frames, and the actors the gaze turned in the last one and since start (motion frozen or not).
                ["writerFrame"] = writer.Frames,
                ["actorsLastFrame"] = writer.GazeLastFrameActors,
                ["actorsTotal"] = writer.GazeActorsWritten,
                ["skips"] = writer.GazeSkips,
            },
            ["published"] = session.Gazes.Aims.Count,
            ["gazes"] = new JsonArray([.. session.Gazes.All.Select(pair => (JsonNode)GazeEntry(pair.Actor, pair.Gaze))]),
        };
        if (index is { } wanted)
        {
            var actor = session.Tracker.Find(wanted);
            var id = actor != null ? new ActorId(wanted, actor.Address) : new ActorId(wanted, 0);
            node["actor"] = new JsonObject
            {
                ["index"] = wanted,
                ["tracked"] = actor != null,
                ["refused"] = actor != null ? session.Gazes.Refusal(id) : $"Object {wanted} isn't a tracked actor.",
                ["eyesRefused"] = actor != null ? session.Gazes.Refusal(id, GazeParts.Eyes) : null,
                ["gaze"] = actor != null && session.Gazes.Get(id) is { } own ? GazeEntry(id, own) : null,
            };
        }
        return node;
    }

    private JsonObject GazeEntry(ActorId actor, ActorGaze gaze) => new()
    {
        ["index"] = actor.ObjectIndex,
        ["name"] = session.Tracker.Find(actor.ObjectIndex) is { } pose ? session.Names.Shown(actor, pose.Name) : null,
        ["parts"] = new JsonArray([.. GazePartNames.Where((_, i) => ((int)gaze.Parts & (1 << i)) != 0).Select(name => (JsonNode)name)]),
        ["mode"] = gaze.Mode.ToString().ToLowerInvariant(),
        ["position"] = gaze.Mode == GazeMode.Position ? Vector(gaze.Position) : null,
        ["target"] = gaze.Target?.ObjectIndex,
        ["active"] = gaze.Active,
        // The spot published to the writer for this frame; null when it aims nothing now (inactive, its target unreadable, no camera).
        ["aim"] = session.Gazes.AimOf(actor) is { } aim ? Vector(aim.Point) : null,
        ["applied"] = GazeApplied(actor.ObjectIndex),
        // Edited body bones the gaze also turns: the gaze turns them first and the edits add on top.
        ["overlap"] = new JsonArray([.. GazeRules.Overlap(gaze.Parts, session.Edits.Snapshot, actor.ObjectIndex).Select(bone => (JsonNode)bone)]),
    };

    /// <summary>
    /// What the overlay did for the actor in the writer's last frame: whether it ran then and turned a bone, the turns per part in degrees
    /// (body: the back's signed yaw; head: how far the head's facing turned; eyes: the larger eye turn; null for a part not turned), and why it
    /// couldn't. Null before its first frame.
    /// </summary>
    private JsonObject? GazeApplied(int objectIndex)
    {
        if (session.Writer.GazeWritten(objectIndex) is not { } write)
            return null;
        return new JsonObject
        {
            ["frame"] = write.Frame,
            ["ranLastFrame"] = write.Frame == session.Writer.Frames,
            ["wroteLastFrame"] = write.Wrote && write.Frame == session.Writer.Frames,
            ["turns"] = new JsonObject
            {
                ["body"] = Degrees(write.Turns.Body),
                ["head"] = Degrees(write.Turns.Head),
                ["eyes"] = Degrees(write.Turns.Eyes),
            },
            ["problem"] = write.Problem,
        };
    }

    private static JsonNode? Degrees(float? degrees) => degrees is { } value ? JsonValue.Create(MathF.Round(value, 2)) : null;
}
