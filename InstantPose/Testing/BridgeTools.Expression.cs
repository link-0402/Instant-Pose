using System.Text.Json.Nodes;
using InstantPose.Posing;

namespace InstantPose.Testing;

/// <summary>
/// The face expression tool (P9.8b): the chosen actor's sliders and weights, a weight set as one slider drag (begin, move, end: one undo step)
/// and the reset, through the same <see cref="Windows.PoseEditor"/> calls the pose editor's Face expression section makes.
/// </summary>
internal sealed partial class BridgeTools
{
    /// <summary>Runs on the bridge's worker thread: set and reset wait for the writer to copy the face partial first.</summary>
    private JsonNode ExpressionTool(JsonObject arguments)
    {
        var action = String(arguments, "action") ?? "get";
        if (action is not ("get" or "set" or "reset"))
            throw new ArgumentException($"Unknown action '{action}': get, set or reset.");
        var face = OnFramework(() =>
        {
            if (window.MainWindow != null)
                window.MainWindow.IsOpen = true;
            if (Int(arguments, "index") is { } index && index != editor.ActorIndex)
            {
                if (editor.Editing)
                    throw new ArgumentException("A gesture is under way; end it first.");
                if (!editor.PickActor(ActorIndex(arguments)))
                    throw new ArgumentException($"Object {index} can't be picked.");
            }
            // The editor watches the face partial while it has an actor.
            editor.Refresh();
            return editor.Actor is { } actor && editor.ExpressionRefusal == null
                ? new PartialKey(editor.ActorIndex, SkeletonSlot.Body, ExpressionSliders.FacePartial(actor.Body.Model)!.Value)
                : (PartialKey?)null;
        });
        if (action != "get" && face is { } key)
            AwaitCapture(key);
        return OnFramework(() =>
        {
            string? message = null;
            if (action == "set")
            {
                var weight = arguments["weight"]?.GetValue<float>() ?? throw new ArgumentException("Give the weight, 0 to 1.");
                var sliders = ExpressionSliderArgument(arguments);
                if (!editor.ExpressionBegin())
                    throw new ArgumentException(editor.LastGesture ?? "The expression drag was refused.");
                var moved = editor.ExpressionMove(sliders, weight);
                editor.ExpressionEnd();
                message = moved ? $"Set {string.Join(", ", sliders.Select(slider => ExpressionData.Ids[slider]))} to {Math.Clamp(weight, 0, 1)}." : "The move was refused.";
            }
            else if (action == "reset")
                message = editor.ExpressionReset() ? "Reset every slider to 0." : editor.LastGesture;
            return ExpressionNode(message);
        });
    }

    /// <summary>The sliders named by id (a name or an array of names; pair adds each one's other side), as indices in <see cref="ExpressionData.Ids"/>.</summary>
    private List<int> ExpressionSliderArgument(JsonObject arguments)
    {
        IEnumerable<string> ids = arguments["id"] switch
        {
            JsonArray array => array.Select(item => item?.GetValue<string>() ?? throw new ArgumentException("id: give names.")),
            JsonValue value when value.TryGetValue<string>(out var text) => [text],
            _ => throw new ArgumentException($"Give the slider's id: {string.Join(", ", ExpressionData.Ids)}."),
        };
        var set = editor.Expressions;
        var sliders = new List<int>();
        foreach (var id in ids)
        {
            var index = ExpressionData.IndexOf(id);
            if (index < 0)
                throw new ArgumentException($"Unknown slider '{id}': {string.Join(", ", ExpressionData.Ids)}.");
            sliders.Add(index);
            if (Bool(arguments, "pair") && set?.Expressions[index].Pair is { } pair)
                sliders.Add(ExpressionData.IndexOf(pair));
        }
        return [.. sliders.Distinct()];
    }

    /// <summary>The chosen actor's sliders: why they are off, the face, every weight by id, and the undo counts. Framework thread.</summary>
    private JsonObject ExpressionNode(string? message)
    {
        var actor = editor.Actor;
        var weights = editor.ExpressionWeights();
        var (face, blink) = editor.ExpressionFace;
        var stored = actor != null ? session.Expressions.Get(editor.ActorIndex) : null;
        return new JsonObject
        {
            ["message"] = message,
            ["settingsHeld"] = settings.Held,
            ["actor"] = actor?.ObjectIndex,
            ["refused"] = editor.ExpressionRefusal,
            ["raceSexId"] = actor?.Body.RaceSexId,
            ["face"] = actor != null ? face : null,
            ["blinkFace"] = blink,
            ["facePartial"] = actor != null ? ExpressionSliders.FacePartial(actor.Body.Model) : null,
            ["weights"] = new JsonObject(ExpressionData.Ids.Select((id, i) => KeyValuePair.Create(id, (JsonNode?)JsonValue.Create(weights[i])))),
            // Weights kept for another face (race or face byte changed since) read as 0 above.
            ["storedFor"] = stored is { } kept ? $"c{kept.RaceSexId:D4} face {kept.Face}" : null,
            // The bones holding another weight than their slider's (locked during a move, or replaced by a reset or an import since).
            ["bonesApart"] = stored is { Bones.IsEmpty: false } apart
                ? new JsonObject(apart.Bones.GroupBy(pair => pair.Key.Slider).OrderBy(group => group.Key).Select(group => KeyValuePair.Create(ExpressionData.Ids[group.Key],
                    (JsonNode?)new JsonObject(group.OrderBy(pair => pair.Key.Bone, StringComparer.Ordinal).Select(pair => KeyValuePair.Create(pair.Key.Bone, (JsonNode?)JsonValue.Create(pair.Value)))))))
                : null,
            ["sliders"] = editor.Expressions is { } set
                ? new JsonArray([.. set.Expressions.OrderBy(entry => entry.Priority).Select(entry => (JsonNode)new JsonObject
                {
                    ["id"] = entry.Id,
                    ["pair"] = entry.Pair,
                    ["bones"] = entry.For(face).Length,
                })])
                : null,
            ["lastGesture"] = editor.LastGesture,
            ["undo"] = editor.UndoCount,
            ["redo"] = editor.RedoCount,
        };
    }
}
