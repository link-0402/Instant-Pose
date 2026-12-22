using System.Numerics;
using System.Text.Json.Nodes;
using InstantPose.Game;

namespace InstantPose.Testing;

/// <summary>
/// The high-quality still tool: a run started and stopped through the same <see cref="StillRun"/> the Effects page uses, and what only the game
/// can tell: whether the matrix load's shift was still there after each frame, what the game added to it, and whether the render camera is back
/// to the scene camera's view. It changes no setting.
/// </summary>
internal sealed partial class BridgeTools
{
    private JsonNode StillTool(JsonObject arguments) => OnFramework(() =>
    {
        string? message = null;
        switch (String(arguments, "action") ?? "get")
        {
            case "get":
                break;
            case "start":
            {
                var options = new StillOptions(Int(arguments, "frames") ?? 16, Int(arguments, "settle") ?? 2, Bool(arguments, "realDof"),
                    String(arguments, "folder") ?? window.Still.Folder);
                if (session.Still.Start(options) is { } refused)
                    throw new ArgumentException(refused);
                message = "Started.";
                break;
            }
            case "stop":
                session.Still.Cancel();
                message = "Stopped, if one ran.";
                break;
            default:
                throw new ArgumentException("Unknown action: get, start or stop.");
        }
        return StillNode(message);
    });

    /// <summary>Framework thread.</summary>
    private JsonObject StillNode(string? message)
    {
        static JsonArray Pair(Vector2 value) => new(value.X, value.Y);

        var still = session.Still;
        var game = session.StillGame;
        var measured = game.Measured;
        var status = session.PostFx.Status;
        return new JsonObject
        {
            ["message"] = message,
            ["state"] = still.State.ToString(),
            ["taken"] = still.Taken,
            ["total"] = still.Total,
            ["ended"] = still.Message,
            ["failed"] = still.Failed,
            ["path"] = still.LastPath,
            ["refusal"] = still.Refusal(false),
            ["refusalRealDof"] = still.Refusal(true),
            ["unfrozen"] = still.Unfrozen,
            ["focusMetres"] = still.Focus,
            ["folder"] = window.Still.Folder,
            ["hook"] = new JsonObject
            {
                ["state"] = game.Hook.State.ToString(),
                ["on"] = game.HookOn,
                ["reason"] = game.Hook.Reason,
                ["offThreadCalls"] = game.Hook.OffThreadCalls,
                ["errors"] = game.Hook.ErrorCount,
            },
            ["measured"] = new JsonObject
            {
                ["loadsShifted"] = measured.Loads,
                ["loadsCarried"] = measured.Carried,
                ["loadsStale"] = measured.Stale,
                ["viewKept"] = measured.ViewKept,
                ["viewLost"] = measured.ViewLost,
                ["shearKept"] = measured.ShearKept,
                ["shearLost"] = measured.ShearLost,
                ["gameAddedToShear"] = Pair(measured.Extra),
            },
            ["renderCamera"] = game.Offset() is { } offset
                ? new JsonObject { ["viewFromScene"] = Pair(offset.View), ["shear"] = Pair(offset.Shear) }
                : null,
            ["effects"] = new JsonObject
            {
                ["anyEnabled"] = session.PostFx.AnyEnabled,
                ["capturing"] = session.PostFx.Capturing,
                ["hooked"] = status.Hooked,
                ["preUiActive"] = status.PreUiActive,
                ["preUiFrames"] = status.PreUiFrames,
                ["fallbackFrames"] = status.FallbackFrames,
                ["width"] = status.Width,
                ["height"] = status.Height,
                ["problem"] = status.Problem,
            },
        };
    }
}
