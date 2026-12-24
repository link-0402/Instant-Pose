using System.Text.Json.Nodes;
using InstantPose.ImagePose;
using InstantPose.Windows;

namespace InstantPose.Testing;

/// <summary>
/// The reference images tool (P7.10): the open images and their views, an image opened (waiting for its load), its zoom, opacity, turn, lock
/// and box set, and images closed, through the same <see cref="ReferenceImages"/> the Reference images button uses. Session only: nothing touches the
/// configuration.
/// </summary>
internal sealed partial class BridgeTools
{
    /// <summary>Runs on the bridge's worker thread: refs_open waits for the load a frame at a time.</summary>
    private JsonNode RefsTool(JsonObject arguments)
    {
        var action = String(arguments, "action") ?? "refs_list";
        switch (action)
        {
            case "refs_list":
                return OnFramework(() => RefsNode(null));
            case "refs_open":
            {
                var path = String(arguments, "path") ?? throw new ArgumentException("Give the picture's full path.");
                var frames = Math.Clamp(Int(arguments, "frames") ?? 300, 1, 1200);
                var id = OnFramework(() => references.Open(path, out var why)?.Id ?? throw new ArgumentException(why));
                var waited = 0;
                while (waited < frames && OnFramework(() => references.Find(id) is { Loading: true }))
                {
                    framework.DelayTicks(1).GetAwaiter().GetResult();
                    waited++;
                }
                return OnFramework(() =>
                {
                    if (references.Find(id) is not { } image)
                        throw new ArgumentException(references.Problem ?? "The picture didn't load.");
                    var node = RefsNode(image.Loading ? $"Still loading {image.Name} after {waited} frames." : $"Opened {image.Name} as image {image.Id}.");
                    node["image"] = RefNode(image);
                    node["waited"] = waited;
                    return node;
                });
            }
            case "refs_set":
            {
                var id = Int(arguments, "id") ?? throw new ArgumentException("Give the image's id.");
                var zoom = RefsNumber(arguments, "zoom");
                var opacity = RefsNumber(arguments, "opacity");
                var rotation = RefsNumber(arguments, "rotation");
                bool? locked = arguments["locked"] is null ? null
                    : arguments["locked"] is JsonValue flag && flag.TryGetValue<bool>(out var value) ? value : throw new ArgumentException("locked: give true or false.");
                // Four fractions of the picture as shown, or an empty array to remove the box.
                var area = arguments["area"] switch
                {
                    null => null,
                    JsonArray { Count: 0 } => [],
                    var node => Numbers(node, "area", 4),
                };
                if (zoom == null && opacity == null && rotation == null && locked == null && area == null)
                    throw new ArgumentException("Give at least one of zoom, opacity, rotation, locked and area.");
                return OnFramework(() =>
                {
                    var image = references.Find(id) ?? throw new ArgumentException($"No reference image has id {id}.");
                    if (zoom is { } z)
                        image.Zoom = z;
                    if (opacity is { } o)
                        image.Opacity = o;
                    if (rotation is { } r)
                        image.Rotation = r;
                    if (locked is { } l)
                        image.Locked = l;
                    if (area is { Length: 0 })
                        image.Area = null;
                    else if (area != null)
                    {
                        var texture = image.Texture ?? throw new ArgumentException($"{image.Name} is still loading.");
                        var view = new PictureView(texture.Width, texture.Height, image.Rotation);
                        image.Area = view.Area(area[0] * view.ShownWidth, area[1] * view.ShownHeight, area[2] * view.ShownWidth, area[3] * view.ShownHeight)
                                     ?? throw new ArgumentException("area: nothing of it is on the picture.");
                    }
                    var node = RefsNode($"Set image {id}.");
                    node["image"] = RefNode(image);
                    return node;
                });
            }
            case "refs_close":
            {
                var all = arguments["all"] is JsonValue allValue && allValue.TryGetValue<bool>(out var allFlag) && allFlag;
                var id = Int(arguments, "id");
                if (!all && id == null)
                    throw new ArgumentException("Give the image's id, or all true.");
                return OnFramework(() =>
                {
                    if (all)
                        return RefsNode($"Closed {references.CloseAll()} reference images.");
                    return references.Close(id!.Value) ? RefsNode($"Closed image {id}.") : throw new ArgumentException($"No reference image has id {id}.");
                });
            }
            default:
                throw new ArgumentException($"Unknown action '{action}'.");
        }
    }

    /// <summary>A number argument, null when missing; anything but a finite number is refused.</summary>
    private static float? RefsNumber(JsonObject arguments, string name)
    {
        if (arguments[name] is null)
            return null;
        if (arguments[name] is JsonValue value && value.TryGetValue<double>(out var number) && float.IsFinite((float)number))
            return (float)number;
        throw new ArgumentException($"{name}: give a finite number.");
    }

    /// <summary>The open images and the limits. Framework thread.</summary>
    private JsonObject RefsNode(string? message) => new()
    {
        ["message"] = message,
        ["gposing"] = session.GPose.IsGPosing,
        ["maxOpen"] = ReferenceImages.MaxOpen,
        ["maxBytes"] = ReferenceImages.MaxBytes,
        ["extensions"] = new JsonArray([.. references.Extensions.Select(extension => (JsonNode)extension)]),
        ["problem"] = references.Problem,
        ["images"] = new JsonArray([.. references.Images.Select(image => (JsonNode)RefNode(image))]),
    };

    private static JsonObject RefNode(ReferenceImage image) => new()
    {
        ["id"] = image.Id,
        ["path"] = image.Path,
        ["name"] = image.Name,
        ["loading"] = image.Loading,
        ["width"] = image.Texture?.Width,
        ["height"] = image.Texture?.Height,
        ["zoom"] = Round(image.Zoom),
        ["opacity"] = Round(image.Opacity),
        ["rotation"] = Round(image.Rotation),
        ["pan"] = new JsonArray(Round(image.Pan.X), Round(image.Pan.Y)),
        ["locked"] = image.Locked,
        ["area"] = AreaNode(image),
    };

    // The box as refs_set takes it, null without one.
    private static JsonArray? AreaNode(ReferenceImage image)
    {
        if (image.Area is not { } area || image.Texture is not { } texture)
            return null;
        var view = new PictureView(texture.Width, texture.Height, image.Rotation);
        var box = view.Box(area);
        return new JsonArray(Round((float)(box.X1 / view.ShownWidth)), Round((float)(box.Y1 / view.ShownHeight)),
            Round((float)(box.X2 / view.ShownWidth)), Round((float)(box.Y2 / view.ShownHeight)));
    }
}
