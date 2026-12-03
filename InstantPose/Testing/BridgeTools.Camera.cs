using System.Numerics;
using System.Text.Json.Nodes;
using InstantPose.Game;

namespace InstantPose.Testing;

/// <summary>
/// The camera tool: the active game camera's fields with its scene position and look-at, the baseline taken in GPose with the fields touched
/// since, the camera control's settings and the plan its hooks follow, the camera list, the camera manager's cameras, and each camera hook and
/// signature scan with where it lands (p5-map open checks 1, 2 and 14). set and reset change the current camera through the same
/// <see cref="CameraList.Edit"/> the Camera tab uses, in the game's units; camera runs the list's create, clone, select, delete, rename, lock
/// and cycle; each replies two frames later.
/// </summary>
internal sealed partial class BridgeTools
{
    private static readonly Dictionary<string, CameraProperty> CameraProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        ["angle"] = CameraProperty.Angle,
        ["pan"] = CameraProperty.Pan,
        ["distance"] = CameraProperty.Distance,
        ["zoom"] = CameraProperty.Zoom,
        ["roll"] = CameraProperty.Roll,
        ["portrait"] = CameraProperty.Portrait,
        ["offset"] = CameraProperty.Offset,
        ["fixed"] = CameraProperty.Fixed,
        ["delimit_distance"] = CameraProperty.DelimitDistance,
        ["delimit_pitch"] = CameraProperty.DelimitPitch,
        ["collision"] = CameraProperty.Collision,
        ["orbit"] = CameraProperty.Orbit,
    };

    /// <summary>Runs on the bridge's worker thread: the report-only scans run here the first time (a pass over the game's code each), then the reads hop to the framework thread.</summary>
    private JsonNode CameraTool(JsonObject arguments)
    {
        var action = String(arguments, "action") ?? "get";
        var hooks = session.CameraHooks;
        var scans = hooks.Scans;
        switch (action)
        {
            case "get":
                return OnFramework(() => CameraNode(scans, null));
            case "set":
            {
                var name = String(arguments, "property") ?? throw new ArgumentException($"Give the property: {string.Join(", ", CameraProperties.Keys)}.");
                var property = CameraPropertyOf(name);
                if (property == CameraProperty.Orbit && !arguments.ContainsKey("value"))
                    throw new ArgumentException("value: give the actor's object index, or null for the game's target.");
                var value = arguments["value"];
                OnFramework(() => session.Cameras.Edit(control => CameraSet(control, property, value)) is { } why ? throw new ArgumentException(why) : true);
                framework.DelayTicks(2).GetAwaiter().GetResult();
                return OnFramework(() => CameraNode(scans, $"Set the camera's {name}."));
            }
            case "reset":
            {
                var name = String(arguments, "property");
                var property = name != null ? CameraPropertyOf(name) : (CameraProperty?)null;
                OnFramework(() => session.Cameras.Edit(control => property is { } one ? control.Reset(one) : control.ResetAll(), reset: true) is { } why ? throw new ArgumentException(why) : true);
                framework.DelayTicks(2).GetAwaiter().GetResult();
                return OnFramework(() => CameraNode(scans, name != null ? $"Reset the camera's {name}." : "Reset the camera."));
            }
            case "camera":
            {
                var op = String(arguments, "op") ?? throw new ArgumentException("Give the op: create, clone, select, delete, rename, lock or cycle.");
                var message = OnFramework(() => CameraListOp(op, arguments));
                framework.DelayTicks(2).GetAwaiter().GetResult();
                return OnFramework(() => CameraNode(scans, message));
            }
            default:
                throw new ArgumentException($"Unknown action '{action}'.");
        }
    }

    /// <summary>One camera list action; what it did. A refusal throws. Framework thread.</summary>
    private string CameraListOp(string op, JsonObject arguments)
    {
        var list = session.Cameras;
        // The camera named by id, the current one without it.
        var camera = Int(arguments, "id") is { } id ? list.Find(id) ?? throw new ArgumentException($"There is no camera {id}.") : list.Current;
        var why = op switch
        {
            "create" => list.Create(),
            "clone" => list.Clone(camera.Id),
            "select" => list.Select(camera.Id),
            "delete" => list.Delete(camera.Id),
            "rename" => list.Rename(camera.Id, String(arguments, "name")),
            "lock" => list.SetLocked(camera.Id, arguments["locked"] is JsonValue flag && flag.TryGetValue<bool>(out var locked) ? locked : !camera.Locked),
            "cycle" => list.Cycle(String(arguments, "direction") switch
            {
                null or "next" => 1,
                "previous" => -1,
                var other => throw new ArgumentException($"direction: next or previous, not '{other}'."),
            }),
            _ => throw new ArgumentException($"Unknown op '{op}': create, clone, select, delete, rename, lock or cycle."),
        };
        if (why != null)
            throw new ArgumentException(why);
        return op switch
        {
            "create" or "clone" or "select" or "cycle" => $"Camera {op}: {list.Current.Name} (id {list.Current.Id}) is current.",
            "delete" => $"Deleted camera {camera.Id}; {list.Current.Name} is current.",
            "rename" => $"Camera {camera.Id} is {camera.Name}.",
            _ => $"Camera {camera.Id} is {(camera.Locked ? "locked" : "unlocked")}.",
        };
    }

    private static CameraProperty CameraPropertyOf(string name) => CameraProperties.TryGetValue(name, out var property)
        ? property
        : throw new ArgumentException($"Unknown property '{name}': {string.Join(", ", CameraProperties.Keys)}.");

    /// <summary>One property set through the camera control, the value in the game's units. Why not, or null. Framework thread.</summary>
    private string? CameraSet(CameraControl control, CameraProperty property, JsonNode? value)
    {
        return property switch
        {
            CameraProperty.Angle => control.SetAngle(CameraPairOf(value)),
            CameraProperty.Pan => control.SetPan(CameraPairOf(value)),
            CameraProperty.Distance => control.SetDistance(CameraNumberOf(value)),
            CameraProperty.Zoom => control.SetZoom(CameraNumberOf(value)),
            CameraProperty.Roll => control.SetRoll(CameraNumberOf(value)),
            CameraProperty.Portrait => control.SetPortrait(CameraFlagOf(value)),
            CameraProperty.Offset => control.SetOffset(CameraVectorOf(value)),
            // "current" fixes the camera where it is shown now, as the tab's lock does; null lets it follow the game's again.
            CameraProperty.Fixed => value is null ? control.SetFixed(null)
                : value is JsonValue text && text.TryGetValue<string>(out var word) && word == "current"
                    ? CameraState.Scene(CameraState.ActiveAddress()) is { } scene ? control.FixHere(scene.Position) : CameraControl.Unreadable
                    : control.SetFixed(CameraVectorOf(value)),
            CameraProperty.DelimitDistance => control.SetDelimitDistance(CameraFlagOf(value)),
            CameraProperty.DelimitPitch => control.SetDelimitPitch(CameraFlagOf(value)),
            CameraProperty.Collision => control.SetCollision(CameraFlagOf(value)),
            // A tracked actor by object index, or null for the game's target.
            CameraProperty.Orbit => control.SetOrbit(value is null ? null
                : session.Tracker.Find((int)CameraNumberOf(value)) is { } actor ? new ActorId(actor.ObjectIndex, actor.Address)
                : throw new ArgumentException($"No tracked actor at index {value}.")),
            _ => throw new ArgumentException($"Unknown property {property}."),
        };
    }

    private static float CameraNumberOf(JsonNode? value) =>
        value is JsonValue number && number.TryGetValue<float>(out var result) ? result : throw new ArgumentException("value: give a number.");

    private static bool CameraFlagOf(JsonNode? value) =>
        value is JsonValue flag && flag.TryGetValue<bool>(out var result) ? result : throw new ArgumentException("value: give true or false.");

    private static Vector2 CameraPairOf(JsonNode? value) => value is JsonArray { Count: 2 } array
        ? new Vector2(CameraNumberOf(array[0]), CameraNumberOf(array[1]))
        : throw new ArgumentException("value: give two numbers.");

    private static Vector3 CameraVectorOf(JsonNode? value) => value is JsonArray { Count: 3 } array
        ? new Vector3(CameraNumberOf(array[0]), CameraNumberOf(array[1]), CameraNumberOf(array[2]))
        : throw new ArgumentException("value: give three numbers.");

    private JsonObject CameraNode(IReadOnlyList<CameraScan> scans, string? message)
    {
        var hooks = session.CameraHooks;
        var baseline = session.CameraBaseline;
        var control = session.CameraControl;
        var snapshot = session.CameraState.Snapshot();
        var activeUpdate = snapshot?.Update ?? 0;
        var brio = scans[0].Scan.Offset;
        var ktisis = scans[1].Scan.Offset;
        var calls = hooks.UpdateCalls;
        var orbitCalls = hooks.OrbitCalls;
        var setup = control.Setup;
        var plan = hooks.Plan;
        var list = session.Cameras;
        return new JsonObject
        {
            ["message"] = message,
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
                ["scene"] = CameraState.Scene(camera.Address) is { } scene ? new JsonObject
                {
                    ["position"] = Vector(scene.Position),
                    ["lookAt"] = Vector(scene.LookAt),
                } : null,
            } : null,
            ["control"] = new JsonObject
            {
                ["problem"] = control.Problem,
                ["offset"] = Vector(setup.Offset),
                ["fixed"] = setup.Fixed is { } at ? Vector(at) : null,
                ["delimitDistance"] = setup.DelimitDistance,
                ["delimitPitch"] = setup.DelimitPitch,
                ["collision"] = !setup.NoCollision,
                ["portrait"] = setup.Portrait,
                ["orbit"] = OrbitNode(setup.Orbit),
                ["roll"] = snapshot is { } rolled ? Finite(CameraMaths.UserRoll(rolled.Values.Roll, setup.Portrait)) : null,
                ["zoomRange"] = snapshot is { } ranged ? Pair(new Vector2(CameraMaths.ZoomRange(ranged.Values.FoV).Min, CameraMaths.ZoomRange(ranged.Values.FoV).Max)) : null,
                ["changed"] = new JsonArray([.. CameraProperties.Where(pair => control.Changed(pair.Value)).Select(pair => (JsonNode)pair.Key)]),
                // What the hooks' detours follow, and whether each hook is on.
                ["plan"] = new JsonObject
                {
                    ["camera"] = Hex(plan.Camera),
                    ["needsUpdate"] = plan.NeedsUpdate,
                    ["needsCollision"] = plan.NeedsCollision,
                    ["pitch"] = plan.Pitch is { } pitch ? Pair(pitch) : null,
                    ["needsOrbit"] = plan.NeedsOrbit,
                    ["orbit"] = OrbitNode(plan.Orbit),
                    ["updateOn"] = hooks.UpdateOn,
                    ["collisionOn"] = hooks.CollisionOn,
                    ["orbitOn"] = hooks.OrbitOn,
                },
            },
            ["list"] = new JsonObject
            {
                ["current"] = list.Current.Id,
                ["editRefusal"] = list.EditRefusal,
                ["note"] = list.Note,
                ["cameras"] = new JsonArray([.. list.Cameras.Select(entry => (JsonNode)CameraEntryNode(list, entry))]),
            },
            // The orbit hook at the active camera's vf 18 (open check 10).
            ["orbit"] = new JsonObject
            {
                ["activeVf18"] = Hex(hooks.Rva(CameraState.ActiveTargetObject())),
                ["hooked"] = Hex(hooks.Rva(hooks.HookedOrbit)),
                ["activeIsHooked"] = hooks.HookedOrbit != 0 && CameraState.ActiveTargetObject() == hooks.HookedOrbit,
                ["on"] = hooks.OrbitOn,
                ["redirected"] = orbitCalls.Redirected,
                ["offThread"] = orbitCalls.OffThread,
                ["target"] = plan.Orbit is { } target ? session.Tracker.Resolve(target) is var address and not 0 ? Hex(address) : null : null,
            },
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
                (hooks.OrbitHook, null),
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

    /// <summary>An orbit target: its object index and address, whether the tracker still has it there, and the name the actor list shows.</summary>
    private JsonObject? OrbitNode(ActorId? orbit) => orbit is { } actor ? new JsonObject
    {
        ["index"] = actor.ObjectIndex,
        ["address"] = Hex(actor.Address),
        ["tracked"] = session.Tracker.Resolve(actor) != 0,
        ["name"] = session.Tracker.Find(actor.ObjectIndex) is { } found && found.Address == actor.Address ? session.Names.Shown(actor, found.Name) : null,
    } : null;

    /// <summary>One camera of the list with its saved values (the current one's as shown now, unless locked).</summary>
    private JsonObject CameraEntryNode(CameraList list, VirtualCamera camera)
    {
        var saved = camera.Kind == CameraKind.Default ? null : list.Saved(camera);
        return new JsonObject
        {
            ["id"] = camera.Id,
            ["name"] = camera.Name,
            ["kind"] = camera.Kind.ToString(),
            ["current"] = camera == list.Current,
            ["locked"] = camera.Locked,
            ["setup"] = saved is { Setup: var setup } ? new JsonObject
            {
                ["offset"] = Vector(setup.Offset),
                ["fixed"] = setup.Fixed is { } at ? Vector(at) : null,
                ["delimitDistance"] = setup.DelimitDistance,
                ["delimitPitch"] = setup.DelimitPitch,
                ["collision"] = !setup.NoCollision,
                ["portrait"] = setup.Portrait,
                ["orbit"] = OrbitNode(setup.Orbit),
            } : null,
            ["view"] = saved is { View: var view } ? new JsonObject
            {
                ["angle"] = Pair(view.Angle),
                ["pan"] = Pair(view.Pan),
                ["distance"] = Finite(view.Distance),
                ["zoom"] = Finite(view.Zoom),
                ["roll"] = Finite(view.Roll),
            } : null,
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
