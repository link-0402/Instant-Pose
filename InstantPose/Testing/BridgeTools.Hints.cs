using System.Text.Json.Nodes;
using InstantPose.Posing;

namespace InstantPose.Testing;

/// <summary>
/// The pose hints tool: the posed actor's hints worked out now (<see cref="PoseEditor.CheckHints"/>), and Fix, Fix all, Ignore and the overlay's
/// rings switch through the same <see cref="PoseEditor"/> calls the Hints button's list and the Settings window make.
/// </summary>
internal sealed partial class BridgeTools
{
    private static readonly string[] HintAxisNames = ["twist", "side", "bend", "head_tilt", "inside"];

    /// <summary>Runs on the bridge's worker thread: waits for the writer to copy the body partial, then acts and replies on the framework thread.</summary>
    private JsonNode HintsTool(JsonObject arguments)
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
            editor.CheckHints(force: true);
            string? message;
            switch (action)
            {
                case "get":
                    message = null;
                    break;
                case "fix":
                    message = editor.FixHint(HintArgument(arguments)) ?? throw new ArgumentException(editor.LastGesture ?? "Fix was refused.");
                    break;
                case "fix_all":
                    message = editor.FixAllHints() ?? throw new ArgumentException(editor.LastGesture ?? "Fix all was refused.");
                    break;
                case "ignore":
                {
                    var hint = HintArgument(arguments);
                    editor.IgnoreHint(hint);
                    message = $"Ignored {hint.Key}.";
                    break;
                }
                case "rings":
                    editor.ShowHintRings = arguments["enabled"] is JsonValue value && value.TryGetValue<bool>(out var on) ? on : !editor.ShowHintRings;
                    message = $"Rings {(editor.ShowHintRings ? "on" : "off")}.";
                    break;
                default:
                    throw new ArgumentException($"Unknown action '{action}'.");
            }
            return HintsNode(message);
        });
    }

    /// <summary>The shown hint the bone and axis arguments name; the worst one when neither is given.</summary>
    private PoseHint HintArgument(JsonObject arguments)
    {
        var hints = editor.Hints;
        if (hints.Count == 0)
            throw new ArgumentException("The actor has no hints.");
        var bone = String(arguments, "bone");
        var axisText = String(arguments, "axis");
        HintAxis? axis = axisText == null ? null
            : Array.IndexOf(HintAxisNames, axisText) is var at and >= 0 ? (HintAxis)at
            : throw new ArgumentException($"Unknown axis '{axisText}': twist, side, bend, head_tilt or inside.");
        foreach (var hint in hints)
            if ((bone == null || hint.Bone == bone) && (axis == null || hint.Axis == axis))
                return hint;
        throw new ArgumentException($"No shown hint on {bone ?? "any bone"}{(axisText != null ? $" ({axisText})" : string.Empty)}.");
    }

    /// <summary>The posed actor's shown hints, worst first, the ignored keys and the rings switch. Framework thread.</summary>
    private JsonObject HintsNode(string? message)
    {
        var hints = editor.Hints;
        return new JsonObject
        {
            ["message"] = message,
            ["settingsHeld"] = settings.Held,
            ["gposing"] = session.GPose.IsGPosing,
            ["actor"] = editor.Actor?.ObjectIndex,
            ["rings"] = editor.ShowHintRings,
            ["count"] = hints.Count,
            ["worst"] = hints.Count > 0 ? hints[0].Severity.ToString().ToLowerInvariant() : null,
            // The hands' inside check reads the bodies off the frame: while it is pending the list shows the last one's.
            ["insidePending"] = editor.InsidePending,
            ["hints"] = new JsonArray([.. hints.Select(hint => (JsonNode)new JsonObject
            {
                ["bone"] = hint.Bone,
                ["side"] = hint.Side?.ToString().ToLowerInvariant(),
                ["axis"] = HintAxisNames[(int)hint.Axis],
                ["degrees"] = hint.Axis != HintAxis.Inside ? Round(hint.Degrees) : null,
                ["centimetres"] = hint.Axis == HintAxis.Inside ? Round(hint.Degrees) : null,
                ["owner"] = hint.Owner,
                ["severity"] = hint.Severity.ToString().ToLowerInvariant(),
                ["backwards"] = hint.Backwards,
                ["fixRefusal"] = editor.FixRefusal(hint),
                ["text"] = PoseHints.Describe(hint),
            })]),
            ["ignored"] = new JsonArray([.. editor.HintBook.IgnoredOn(editor.ActorIndex).Order(StringComparer.Ordinal).Select(key => (JsonNode)key)]),
            ["lastGesture"] = editor.LastGesture,
            ["undo"] = editor.UndoCount,
            ["redo"] = editor.RedoCount,
        };
    }
}
