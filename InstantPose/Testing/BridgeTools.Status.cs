using System.Text.Json.Nodes;
using InstantPose.Game;

namespace InstantPose.Testing;

/// <summary>
/// The status tool: the statuses Instant Pose added (by actor), one actor's statuses as the game holds them with ours marked, the Status sheet's
/// rows with a search, and a status added, removed or the added ones cleared through the same <see cref="ActorStatuses"/> the posing window's
/// Status effects section uses. Statuses aren't a setting: nothing here touches the configuration.
/// </summary>
internal sealed partial class BridgeTools
{
    /// <summary>Runs on the bridge's worker thread: an add, remove or clear waits two frames, so the reply shows what the game holds then.</summary>
    private JsonNode StatusTool(JsonObject arguments)
    {
        var action = String(arguments, "action") ?? "get";
        var index = Int(arguments, "index");
        switch (action)
        {
            case "get":
                return OnFramework(() => StatusNode(index, null, arguments));
            case "add":
            case "remove":
            {
                if (index is not { } wanted)
                    throw new ArgumentException("Give the index of the actor.");
                var id = StatusIdArgument(arguments);
                var slot = Int(arguments, "slot");
                var message = OnFramework(() =>
                {
                    var actor = ActorAt(wanted);
                    var statuses = session.Statuses;
                    var why = action == "add" ? statuses.Add(actor, id) : statuses.Remove(actor, id, slot);
                    return why != null
                        ? throw new ArgumentException(why)
                        : $"{(action == "add" ? "Added" : "Removed")} {statuses.Name(id)} ({id}) {(action == "add" ? "to" : "from")} object {wanted}.";
                });
                framework.DelayTicks(2).GetAwaiter().GetResult();
                return OnFramework(() => StatusNode(wanted, message, null));
            }
            case "clear":
            {
                var message = OnFramework(() =>
                {
                    if (index is not { } wanted)
                        return $"Removed {session.Statuses.RemoveOurs()} added status effects.";
                    return $"Removed {session.Statuses.RemoveOurs(ActorAt(wanted))} added status effects from object {wanted}.";
                });
                framework.DelayTicks(2).GetAwaiter().GetResult();
                return OnFramework(() => StatusNode(index, message, null));
            }
            default:
                throw new ArgumentException($"Unknown action '{action}'.");
        }
    }

    private ActorId ActorAt(int index) =>
        session.Tracker.Find(index) is { } actor ? new ActorId(index, actor.Address) : throw new ArgumentException($"Object {index} isn't a tracked actor.");

    private static ushort StatusIdArgument(JsonObject arguments) =>
        Int(arguments, "id") is { } id && id is > 0 and <= ushort.MaxValue ? (ushort)id : throw new ArgumentException("Give the status's id, its row in the Status sheet (1 to 65535).");

    /// <summary>
    /// The statuses added by actor; with <paramref name="index"/>, that actor's own statuses; with <c>lists</c> in <paramref name="arguments"/>,
    /// the sheet's picker rows holding <c>search</c>. Framework thread.
    /// </summary>
    private JsonObject StatusNode(int? index, string? message, JsonObject? arguments)
    {
        var statuses = session.Statuses;
        var sheet = session.StatusSheet;
        var wantLists = arguments != null && arguments["lists"] is JsonValue lists && lists.TryGetValue<bool>(out var flag) && flag;
        // Read first, so the reply's sheet state matches its rows.
        var rows = wantLists ? sheet.Load() : null;
        var node = new JsonObject
        {
            ["message"] = message,
            ["gposing"] = session.GPose.IsGPosing,
            ["problem"] = session.StatusGame.Problem,
            ["sheet"] = new JsonObject
            {
                ["loaded"] = sheet.Entries != null,
                ["rows"] = sheet.Entries?.Count,
                ["problem"] = sheet.Problem,
            },
            // What counts as ours: shown is false while an add waits for the game to show it (up to PendingTicks ticks).
            ["added"] = new JsonArray([.. statuses.All.Select(pair => (JsonNode)new JsonObject
            {
                ["index"] = pair.Actor.ObjectIndex,
                ["name"] = session.Tracker.Find(pair.Actor.ObjectIndex) is { } pose ? session.Names.Shown(pair.Actor, pose.Name) : null,
                ["statuses"] = new JsonArray([.. pair.Ours.Select(own => (JsonNode)new JsonObject
                {
                    ["id"] = own.Id,
                    ["name"] = statuses.Name(own.Id),
                    ["slot"] = own.Slot,
                    ["shown"] = own.Seen,
                    ["waited"] = own.Waited,
                })]),
            })]),
        };
        if (index is { } wanted)
        {
            var actor = session.Tracker.Find(wanted);
            var id = new ActorId(wanted, actor?.Address ?? 0);
            node["actor"] = new JsonObject
            {
                ["index"] = wanted,
                ["tracked"] = actor != null,
                ["refused"] = actor != null ? statuses.Refusal(id) : $"Object {wanted} isn't a tracked actor.",
                // The 60 slots as the game holds them now (the empty ones left out): StatusId, Param, RemainingTime and SourceObject.
                ["statuses"] = actor != null && statuses.List(id) is { } list
                    ? new JsonArray([.. list.Select(entry => (JsonNode)new JsonObject
                    {
                        ["slot"] = entry.Status.Slot,
                        ["id"] = entry.Status.Id,
                        ["name"] = statuses.Name(entry.Status.Id),
                        ["param"] = entry.Status.Param,
                        ["remaining"] = entry.Status.Remaining,
                        ["source"] = $"0x{entry.Status.Source:X}",
                        ["ours"] = entry.Ours,
                    })])
                    : null,
            };
        }
        if (wantLists && arguments != null)
        {
            var search = String(arguments, "search") ?? string.Empty;
            var vfxOnly = arguments["vfx_only"] is not JsonValue vfx || !vfx.TryGetValue<bool>(out var only) || only;
            var limit = Math.Clamp(Int(arguments, "limit") ?? 50, 1, 500);
            var found = rows != null ? StatusCatalog.Search(rows, search, vfxOnly).ToList() : null;
            node["lists"] = new JsonObject
            {
                ["search"] = search,
                ["vfxOnly"] = vfxOnly,
                ["found"] = found?.Count,
                ["entries"] = found == null ? null : new JsonArray([.. found.Take(limit).Select(entry => (JsonNode)new JsonObject
                {
                    ["id"] = entry.Id,
                    ["name"] = entry.Name,
                    ["icon"] = entry.Icon,
                    ["vfx"] = entry.Vfx,
                })]),
            };
        }
        return node;
    }
}
