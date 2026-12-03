using System.Text.Json.Nodes;
using InstantPose.Game;

namespace InstantPose.Testing;

/// <summary>
/// The gaze tool: the look-at hook's status (with the offsets of Brio's and Ktisis's signatures side by side, p3-map open check 5), every
/// actor's gaze with the spot it aims at this frame and the edited bones it also turns, and one actor's gaze set or cleared through the same
/// <see cref="ActorGazes"/> the posing window's Gaze section uses. Gaze isn't a setting: nothing here touches the configuration.
/// </summary>
internal sealed partial class BridgeTools
{
    private static readonly string[] GazePartNames = ["body", "head", "eyes"];

    /// <summary>Runs on the bridge's worker thread: a set or clear waits two frames, so the reply shows the hook's work.</summary>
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

    /// <summary>The hook's status and every gaze; with <paramref name="index"/>, that actor's own state too. Framework thread.</summary>
    private JsonObject GazeNode(int? index, string? message)
    {
        var gaze = session.Gaze;
        var hook = gaze.Hook;
        var node = new JsonObject
        {
            ["message"] = message,
            ["gposing"] = session.GPose.IsGPosing,
            ["hook"] = new JsonObject
            {
                ["installed"] = gaze.HookProblem == null,
                ["problem"] = gaze.HookProblem,
                ["summary"] = hook.Summary,
                ["callsLastFrame"] = hook.CallsLastFrame,
                ["errors"] = hook.ErrorCount,
                // Brio's loop call and look-at function, and where Ktisis's signatures land: the same offsets mean the same functions.
                ["loopOffset"] = hook.State is HookState.Installed or HookState.Disposed ? Hex(hook.Offset) : null,
                ["lookAtOffset"] = gaze.LookAtOffset is { } lookAt ? Hex(lookAt) : null,
                ["ktisisLoopOffset"] = gaze.KtisisLoopOffset is { } ktisisLoop ? Hex(ktisisLoop) : null,
                ["ktisisLookAtOffset"] = gaze.KtisisLookAtOffset is { } ktisisLookAt ? Hex(ktisisLookAt) : null,
                // The look-at calls the detour made: per part and actor aimed, every frame the loop runs (motion frozen or not).
                ["appliedLastFrame"] = gaze.AppliedLastFrame,
                ["appliedTotal"] = gaze.AppliedTotal,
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
                ["gaze"] = actor != null && session.Gazes.Get(id) is { } own ? GazeEntry(id, own) : null,
                // The game's look-at targets now: type (None, GameObjectId, Unk2, Unk3 = a spot) and the spot at +0x10, body, head, eyes.
                ["liveParts"] = actor != null && gaze.PartsNow(id) is { } parts
                    ? new JsonArray([.. parts.Select((part, i) => (JsonNode)new JsonObject
                    {
                        ["part"] = GazePartNames[i],
                        ["type"] = part.Type.ToString(),
                        ["position"] = Vector(part.Position),
                    })])
                    : null,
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
        // The spot published to the hook for this frame; null when it aims nothing now (inactive, its target unreadable, no camera).
        ["aim"] = session.Gazes.AimOf(actor) is { } aim ? Vector(aim.Point) : null,
        // Edited body bones the gaze also turns: where the game's look-at and the writer meet.
        ["overlap"] = new JsonArray([.. GazeRules.Overlap(gaze.Parts, session.Edits.Snapshot, actor.ObjectIndex).Select(bone => (JsonNode)bone)]),
    };

    private static string Hex(nint offset) => $"0x{offset:X}";
}
