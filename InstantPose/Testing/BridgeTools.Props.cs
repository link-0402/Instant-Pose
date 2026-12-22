using System.Numerics;
using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Windows;

namespace InstantPose.Testing;

/// <summary>
/// The props tool: the props Instant Pose placed, each with what the game holds for it (alive, visible, its transform read back from the
/// weapon object), the catalog with a search, and a prop added (by ids or a catalog row), duplicated, moved, restained, hidden or deleted
/// through the same <see cref="PropSpawns"/> and <see cref="PropPanel"/> the prop editor uses; attached to an actor's bone or detached (P9.5).
/// </summary>
internal sealed partial class BridgeTools
{
    /// <summary>Runs on the bridge's worker thread: a change waits two frames, so the reply shows what the game holds then.</summary>
    private JsonNode PropsTool(JsonObject arguments)
    {
        var action = String(arguments, "action") ?? "list";
        // The names and the dyes come from the sheets, whose read a first use starts here.
        AwaitImport(() => session.PropSheets.Load() != null, 600);
        switch (action)
        {
            case "list":
                return OnFramework(() => PropsNode(null));
            case "catalog":
                return OnFramework(() => PropCatalogNode(arguments));
            case "add":
                return PropChange(() =>
                {
                    var panel = window.Props ?? throw new ArgumentException("The prop editor isn't there.");
                    PropModel model;
                    string? label = String(arguments, "label");
                    if (Int(arguments, "row") is { } row)
                    {
                        var entries = session.PropSheets.Load() ?? throw new ArgumentException("The catalog isn't read yet; try again.");
                        if ((uint)row >= (uint)entries.Count)
                            throw new ArgumentException($"The catalog has rows 0 to {entries.Count - 1}.");
                        model = entries[row].Model;
                        label ??= entries[row].Name;
                    }
                    else
                        model = PropModelArgument(arguments) ?? throw new ArgumentException("Give model [set, secondary, variant] or a catalog row.");
                    var (stain0, stain1) = StainsArgument(arguments, 0, 0);
                    var (made, why) = panel.Place(session, model, stain0, stain1, label);
                    return (made ?? throw new ArgumentException(why), $"Placed prop {made.Id} ({made.Label}).");
                });
            case "duplicate":
            {
                var id = PropIdArgument(arguments);
                return PropChange(() =>
                {
                    var (made, why) = session.Props.Duplicate(id);
                    return (made ?? throw new ArgumentException(why), $"Duplicated prop {id} as prop {made.Id}.");
                });
            }
            case "set":
            {
                var id = PropIdArgument(arguments);
                return PropChange(() =>
                {
                    var props = session.Props;
                    var prop = props.Find(id) ?? throw new ArgumentException($"There is no prop {id}.");
                    Refused(session.HeldBy(InstantPose.Together.SceneKind.Prop, id));
                    var done = new List<string>();
                    switch (String(arguments, "move"))
                    {
                        case null:
                            break;
                        case "you":
                            Refused(props.MoveToYou(id));
                            done.Add("moved to you");
                            break;
                        case "camera":
                            Refused(props.MoveToCamera(id));
                            done.Add("moved under the camera");
                            break;
                        case var other:
                            throw new ArgumentException($"Unknown move '{other}': you or camera.");
                    }
                    var position = OptionalVector(arguments, "position");
                    var rotation = OptionalVector(arguments, "rotation");
                    var scale = OptionalVector(arguments, "scale");
                    if (position != null || rotation != null || scale != null)
                    {
                        var now = props.Find(id)!.Transform;
                        Refused(props.SetTransform(id, new ActorTransform(position ?? now.Position,
                            rotation is { } degrees ? BoneOffset.FromEuler(degrees) : now.Rotation, scale ?? now.Scale)));
                        done.Add("transform set");
                    }
                    if (arguments["hidden"] is JsonValue hiddenValue && hiddenValue.TryGetValue<bool>(out var hidden))
                    {
                        Refused(props.SetHidden(id, hidden));
                        done.Add(hidden ? "hidden" : "shown");
                    }
                    if (arguments.ContainsKey("stains"))
                    {
                        var (stain0, stain1) = StainsArgument(arguments, prop.Stain0, prop.Stain1);
                        Refused(props.Restain(id, stain0, stain1));
                        done.Add("restained (built again on the next frame)");
                    }
                    if (done.Count == 0)
                        throw new ArgumentException("Give move, position, rotation, scale, hidden or stains.");
                    return (props.Find(id)!, $"Prop {id}: {string.Join(", ", done)}.");
                });
            }
            case "delete":
            {
                var id = PropIdArgument(arguments);
                var message = OnFramework(() => (session.HeldBy(InstantPose.Together.SceneKind.Prop, id) ?? session.Props.Delete(id)) is { } why ? throw new ArgumentException(why) : $"Deleted prop {id}.");
                framework.DelayTicks(2).GetAwaiter().GetResult();
                return OnFramework(() => PropsNode(message));
            }
            case "delete_all":
            {
                var message = OnFramework(() => $"Deleted {session.Props.DeleteAll()} props.");
                framework.DelayTicks(2).GetAwaiter().GetResult();
                return OnFramework(() => PropsNode(message));
            }
            case "attach" or "detach":
            {
                var id = PropIdArgument(arguments);
                return PropChange(() =>
                {
                    var prop = session.Props.Find(id) ?? throw new ArgumentException($"There is no prop {id}.");
                    return (prop, BoneLinkChange(arguments, BoneLinkTarget.Prop(id), action == "attach"));
                });
            }
            default:
                throw new ArgumentException($"Unknown action '{action}'.");
        }
    }

    /// <summary>Runs a change on the framework thread, waits two frames, then replies with its prop and the list.</summary>
    private JsonNode PropChange(Func<(PropView Prop, string Message)> change)
    {
        var (prop, message) = OnFramework(change);
        framework.DelayTicks(2).GetAwaiter().GetResult();
        return OnFramework(() =>
        {
            var node = PropsNode(message);
            node["prop"] = session.Props.Find(prop.Id) is { } now ? PropNode(now) : null;
            return node;
        });
    }

    private static void Refused(string? why)
    {
        if (why != null)
            throw new ArgumentException(why);
    }

    private static int PropIdArgument(JsonObject arguments) => Int(arguments, "id") ?? throw new ArgumentException("Give the prop's id.");

    /// <summary>model as [set, secondary, variant] or "set, secondary, variant"; null when it is missing.</summary>
    private static PropModel? PropModelArgument(JsonObject arguments)
    {
        switch (arguments["model"])
        {
            case null:
                return null;
            case JsonArray { Count: 3 } ids:
            {
                var values = ids.Select(id => id is JsonValue value && value.TryGetValue<int>(out var number) ? number : -1).ToArray();
                if (values.Any(value => value is < 0 or > ushort.MaxValue))
                    throw new ArgumentException("model: three ids, each 0 to 65535.");
                return new PropModel((ushort)values[0], (ushort)values[1], (ushort)values[2]);
            }
            case JsonValue value when value.TryGetValue<string>(out var text):
                return PropCatalog.ParseIds(text) ?? throw new ArgumentException($"model: '{text}' isn't three ids.");
            default:
                throw new ArgumentException("model: give [set, secondary, variant].");
        }
    }

    /// <summary>stains as [first, second], each a Stain sheet row or 0 for none; the defaults when it is missing.</summary>
    private (byte, byte) StainsArgument(JsonObject arguments, byte first, byte second)
    {
        if (arguments["stains"] is null)
            return (first, second);
        if (arguments["stains"] is not JsonArray { Count: 2 } stains)
            throw new ArgumentException("stains: give [first, second], each a Stain sheet row or 0.");
        var ids = new byte[2];
        for (var i = 0; i < 2; i++)
        {
            if (stains[i] is not JsonValue value || !value.TryGetValue<int>(out var id) || id is < 0 or > byte.MaxValue)
                throw new ArgumentException("stains: each is 0 to 255.");
            if (id != 0 && session.PropSheets.Load() == null)
                throw new ArgumentException("The dyes aren't read yet; try again.");
            if (id != 0 && session.PropSheets.Stain((byte)id) == null)
                throw new ArgumentException($"stains: {id} isn't a named row of the Stain sheet.");
            ids[i] = (byte)id;
        }
        return (ids[0], ids[1]);
    }

    private static Vector3? OptionalVector(JsonObject arguments, string name) => arguments[name] is null ? null : Vector3Of(arguments, name);

    /// <summary>Every prop with what the game holds for it. Framework thread.</summary>
    private JsonObject PropsNode(string? message) => new()
    {
        ["message"] = message,
        ["gposing"] = session.GPose.IsGPosing,
        ["count"] = session.Props.Count,
        ["max"] = PropSpawns.MaxProps,
        ["props"] = new JsonArray([.. session.Props.Views.Select(view => (JsonNode)PropNode(view))]),
    };

    /// <summary>
    /// A prop as Instant Pose set it, and in game what the game holds: made (this game made it and hasn't destroyed it), inWorld (the world's
    /// child list holds it), alive (both, with its virtual table unchanged), and the weapon object's model, stains, transparency and transform.
    /// </summary>
    private JsonObject PropNode(PropView view)
    {
        var read = session.Props.Read(view.Id);
        return new JsonObject
        {
            ["id"] = view.Id,
            ["label"] = view.Label,
            ["model"] = ModelNode(view.Model),
            ["stains"] = StainsNode(view.Stain0, view.Stain1),
            ["hidden"] = view.Hidden,
            ["reloading"] = view.Reloading,
            ["position"] = Vector(view.Transform.Position),
            ["rotationDegrees"] = Vector(BoneOffset.ToEuler(view.Transform.Rotation)),
            ["scale"] = Vector(view.Transform.Scale),
            ["link"] = BoneLinkNode(BoneLinkTarget.Prop(view.Id)),
            ["game"] = new JsonObject
            {
                ["address"] = $"0x{view.Address:X}",
                ["made"] = session.PropGame.Made(view.Address),
                ["inWorld"] = session.PropGame.InWorld(view.Address),
                ["alive"] = read != null,
                ["visible"] = read?.Visible,
                ["transparency"] = read is { } transparent ? Round(transparent.Transparency) : null,
                ["model"] = read is { } model ? ModelNode(model.Model) : null,
                ["stains"] = read is { } stained ? StainsNode(stained.Stain0, stained.Stain1) : null,
                ["position"] = read is { } placed ? Vector(placed.Transform.Position) : null,
                ["rotation"] = read is { } turned ? Quaternion(turned.Transform.Rotation) : null,
                ["rotationDegrees"] = read is { } angled ? Vector(BoneOffset.ToEuler(angled.Transform.Rotation)) : null,
                ["scale"] = read is { } sized ? Vector(sized.Transform.Scale) : null,
            },
        };
    }

    private static JsonArray ModelNode(PropModel model) => new(model.Set, model.Secondary, model.Variant);

    private JsonArray StainsNode(byte first, byte second) => new([.. new[] { first, second }.Select(id => (JsonNode)new JsonObject
    {
        ["id"] = id,
        ["name"] = id == 0 ? "None" : session.PropSheets.Stain(id)?.Name,
    })]);

    /// <summary>
    /// The catalog: whether read, why not, the total, the rows whose name holds search or whose ids start with it (each with its row in the
    /// whole catalog, for add), up to limit; the favourites and the props placed last; with stains, the Stain sheet's named rows. Framework thread.
    /// </summary>
    private JsonObject PropCatalogNode(JsonObject arguments)
    {
        var sheets = session.PropSheets;
        var entries = sheets.Load();
        var search = String(arguments, "search") ?? string.Empty;
        var limit = Math.Clamp(Int(arguments, "limit") ?? 50, 1, 500);
        var rows = entries?.Select((entry, row) => (entry, row)).ToList();
        var found = rows == null ? null : PropCatalog.Search(rows.Select(pair => pair.entry), search).ToHashSet();
        var matching = rows?.Where(pair => found!.Contains(pair.entry)).ToList();
        JsonArray Quick(IReadOnlyList<ulong> models) => new([.. models.Select(value => (JsonNode)new JsonObject
        {
            ["model"] = ModelNode(PropModel.FromValue(value)),
            ["name"] = sheets.Find(PropModel.FromValue(value))?.Name,
        })]);
        var favourites = window.Props?.Favourites ?? [];
        var recents = window.Props?.Recents ?? [];
        var node = new JsonObject
        {
            ["loaded"] = entries != null,
            ["problem"] = sheets.Problem,
            ["total"] = entries?.Count,
            ["items"] = entries?.Count(entry => entry.Source == PropSource.Item),
            ["propList"] = entries?.Count(entry => entry.Source == PropSource.Prop),
            ["search"] = search,
            ["found"] = matching?.Count,
            ["entries"] = matching == null ? null : new JsonArray([.. matching.Take(limit).Select(pair => (JsonNode)new JsonObject
            {
                ["row"] = pair.row,
                ["name"] = pair.entry.Name,
                ["model"] = ModelNode(pair.entry.Model),
                ["source"] = pair.entry.Source == PropSource.Item ? "item" : "propList",
                ["itemId"] = pair.entry.ItemId == 0 ? null : pair.entry.ItemId,
                ["description"] = pair.entry.Description,
                ["favourite"] = favourites.Contains(pair.entry.Model.Value),
            })]),
            ["favourites"] = Quick(favourites),
            ["recents"] = Quick(recents),
        };
        if (Bool(arguments, "stains"))
            node["stains"] = new JsonArray([.. sheets.Stains.Select(stain => (JsonNode)new JsonObject
            {
                ["id"] = stain.Id,
                ["name"] = stain.Name,
                ["color"] = $"#{stain.Color:X6}",
            })]);
        return node;
    }
}
