using System.Numerics;
using System.Text.Json.Nodes;
using InstantPose.Game;

namespace InstantPose.Testing;

/// <summary>
/// The camera tool: the active game camera's fields, the baseline taken in GPose with the fields touched since, the camera manager's cameras,
/// and each camera hook and signature scan with where it lands, so a test can settle which function each signature reaches and which one is the
/// GPose camera's update (p5-map open checks 1, 2 and 14). It only reads: no camera write and no hook is turned on.
/// </summary>
internal sealed partial class BridgeTools
{
    /// <summary>Runs on the bridge's worker thread: the report-only scans run here the first time (a pass over the game's code each), then the reads hop to the framework thread.</summary>
    private JsonNode CameraTool(JsonObject arguments)
    {
        var action = String(arguments, "action") ?? "get";
        if (action != "get")
            throw new ArgumentException($"Unknown action '{action}'.");
        var hooks = session.CameraHooks;
        var scans = hooks.Scans;
        return OnFramework(() => CameraNode(scans));
    }

    private JsonObject CameraNode(IReadOnlyList<CameraScan> scans)
    {
        var hooks = session.CameraHooks;
        var baseline = session.CameraBaseline;
        var snapshot = session.CameraState.Snapshot();
        var activeUpdate = snapshot?.Update ?? 0;
        var brio = scans[0].Scan.Offset;
        var ktisis = scans[1].Scan.Offset;
        var calls = hooks.UpdateCalls;
        return new JsonObject
        {
            ["gposing"] = session.GPose.IsGPosing,
            ["camera"] = snapshot is { } camera ? new JsonObject
            {
                ["activeIndex"] = camera.ActiveIndex,
                ["previousIndex"] = camera.PreviousIndex,
                ["address"] = Hex(camera.Address),
                ["values"] = CameraValuesNode(camera.Values),
                ["minFoV"] = Finite(camera.MinFoV),
                ["maxFoV"] = Finite(camera.MaxFoV),
                ["zoomMode"] = camera.ZoomMode,
                ["renderFoV"] = camera.RenderFoV is { } fov ? Finite(fov) : null,
                ["renderFoV2"] = camera.RenderFoV2 is { } fov2 ? Finite(fov2) : null,
                ["virtualTable"] = Hex(hooks.Rva(camera.VirtualTable)),
                ["update"] = Hex(hooks.Rva(camera.Update)),
            } : null,
            ["cameras"] = new JsonArray([.. CameraState.Slots().Select(slot => (JsonNode)new JsonObject
            {
                ["index"] = slot.Index,
                ["address"] = Hex(slot.Address),
                ["active"] = snapshot is { } active && active.Address == slot.Address,
                ["virtualTable"] = Hex(hooks.Rva(slot.VirtualTable)),
                ["update"] = Hex(hooks.Rva(slot.Update)),
            })]),
            ["baseline"] = baseline.Values is { } values ? new JsonObject
            {
                ["address"] = Hex(baseline.Address),
                ["activeIsBaseline"] = snapshot?.Address == baseline.Address,
                ["values"] = CameraValuesNode(values),
            } : null,
            ["touched"] = new JsonArray([.. Enum.GetValues<CameraFields>()
                .Where(field => field is not (CameraFields.None or CameraFields.All) && (baseline.Touched & field) != 0)
                .Select(field => (JsonNode)field.ToString())]),
            // The three candidates for the camera's update, against the active camera's vf 3 (open check 1).
            ["update"] = new JsonObject
            {
                ["activeVf3"] = Hex(hooks.Rva(activeUpdate)),
                ["hooked"] = Hex(hooks.Rva(hooks.HookedUpdate)),
                ["activeIsHooked"] = activeUpdate != 0 && activeUpdate == hooks.HookedUpdate,
                ["brio"] = brio is { } b ? Hex(b) : null,
                ["ktisis"] = ktisis is { } k ? Hex(k) : null,
                ["activeIsBrio"] = activeUpdate != 0 && brio is { } ab && hooks.Rva(activeUpdate) == ab,
                ["activeIsKtisis"] = activeUpdate != 0 && ktisis is { } ak && hooks.Rva(activeUpdate) == ak,
                ["activeCalls"] = calls.Active,
                ["otherCalls"] = calls.Other,
            },
            ["hooks"] = new JsonArray([.. new[]
            {
                (hooks.UpdateHook, (SignatureScan?)null),
                (hooks.SceneViewHook, hooks.SceneViewScan),
                (hooks.CollisionHook, hooks.CollisionScan),
            }.Select(pair => (JsonNode)new JsonObject
            {
                ["name"] = pair.Item1.Name,
                ["source"] = pair.Item1.Source,
                ["state"] = pair.Item1.State.ToString(),
                ["reason"] = pair.Item1.Reason,
                ["offset"] = Hex(pair.Item1.Offset),
                ["matches"] = pair.Item2?.Matches,
                ["totalCalls"] = pair.Item1.TotalCalls,
                ["callsLastFrame"] = pair.Item1.CallsLastFrame,
                ["errors"] = pair.Item1.ErrorCount,
            })]),
            ["scans"] = new JsonArray([.. scans.Select(scan => (JsonNode)new JsonObject
            {
                ["name"] = scan.Name,
                ["source"] = scan.Source,
                ["signature"] = scan.Scan.Signature,
                ["matches"] = scan.Scan.Matches,
                ["targets"] = new JsonArray([.. scan.Scan.Targets.Select(target => (JsonNode?)Hex(target))]),
                ["offset"] = scan.Scan.Offset is { } offset ? Hex(offset) : null,
                ["expected"] = Hex(scan.Expected),
                ["asExpected"] = scan.Scan.Offset == scan.Expected,
                ["problem"] = scan.Scan.Problem,
            })]),
        };
    }

    private static JsonObject CameraValuesNode(CameraValues values) => new()
    {
        ["distance"] = Finite(values.Distance),
        ["interpDistance"] = Finite(values.InterpDistance),
        ["minDistance"] = Finite(values.MinDistance),
        ["maxDistance"] = Finite(values.MaxDistance),
        ["fov"] = Finite(values.FoV),
        ["dirH"] = Finite(values.DirH),
        ["dirV"] = Finite(values.DirV),
        ["dirVMin"] = Finite(values.DirVMin),
        ["dirVMax"] = Finite(values.DirVMax),
        ["zoom"] = Finite(values.Zoom),
        ["pan"] = Pair(values.Pan),
        ["roll"] = Finite(values.Roll),
        ["collide"] = Pair(values.Collide),
    };

    private static JsonArray Pair(Vector2 value) => new(Finite(value.X), Finite(value.Y));

    /// <summary>A float as a number, or as text when it isn't finite (JSON has no NaN; an unmeasured offset may read one).</summary>
    private static JsonNode? Finite(float value) => float.IsFinite(value) ? JsonValue.Create(Round(value)) : JsonValue.Create(value.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>An address or an offset from the game module in hex, as the other tools write them; null for 0.</summary>
    private static string? Hex(nint value) => value == 0 ? null : $"0x{value:X}";
}
