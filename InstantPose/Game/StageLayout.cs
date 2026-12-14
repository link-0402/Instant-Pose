using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace InstantPose.Game;

/// <summary>What a layout instance is, as the stage generator sorts them: a plain model, a shared group, a standalone VFX, a light, a pop range, an event object, or anything else.</summary>
internal enum StageInstanceKind
{
    BG,
    SG,
    VFX,
    Light,
    PopRange,
    EObj,
    Other,
}

/// <summary>
/// A layout light's raw values (lgb): its type (<c>Spot</c>, <c>Point</c>, <c>Directional</c> and so on), colour bytes and intensity,
/// attenuation (the falloff kind), range rate (the falloff factor), full cone in degrees, cone coefficient (the angular falloff) and specular switch.
/// </summary>
internal sealed record StageLayoutLight(string Type, byte Red, byte Green, byte Blue, float Intensity, float Attenuation, float RangeRate, float ConeDegree,
    float ConeCoefficient, bool Specular);

/// <summary>
/// One top-level instance of a layer: its kind, instance id, game path (a model's <c>.mdl</c>, a group's <c>.sgb</c>, a VFX's <c>.avfx</c>, an
/// event object's shared group; empty for none), its transform in the zone (the lgb's Euler XYZ as a quaternion), and by kind a light's raw values,
/// a VFX's fade (near start, near end, far start, far end, as the lgb names them), a pop range's type (<c>PC</c> and so on) or another's asset type.
/// </summary>
internal sealed record StageLayoutInstance(StageInstanceKind Kind, uint Id, string Path, Vector3 Position, Quaternion Rotation, Vector3 Scale,
    StageLayoutLight? Light = null, float[]? Fade = null, string? Pop = null, string? Type = null);

/// <summary>A layer of the zone's layout: the file it is in (<c>bg</c>, <c>vfx</c>, <c>planevent</c> and so on), its name, id, festival and instances.</summary>
internal sealed record StageLayoutLayer(string File, string Name, uint Id, uint Festival, StageLayoutInstance[] Instances);

/// <summary>A terrain plate: its index, model and centre in X and Z (its mesh's Y is the zone's own height).</summary>
internal sealed record StageLayoutPlate(int Index, string Path, float X, float Z);

/// <summary>The zone's terrain (<c>bgplate/terrain.tera</c>): its path, the plates' width and the plates.</summary>
internal sealed record StageLayoutTerrain(string Path, float PlateSize, StageLayoutPlate[] Plates);

/// <summary>One of the zone's weathers (its WeatherRate) and its chance in percent.</summary>
internal sealed record StageLayoutWeather(uint Id, int Rate);

/// <summary>
/// A shared group file with timelines or nested groups: its path, its named timelines by the slot the game's play takes, and the shared
/// group files nested in it, at any depth the reader goes (<see cref="StageReader.MaxNestedDepth"/>).
/// </summary>
internal sealed record StageLayoutGroup(string Path, StageLayoutTimeline[] Timelines, string[]? Nested = null);

/// <summary>A shared group's timeline in a slot (0 to 15), by its name.</summary>
internal sealed record StageLayoutTimeline(uint Slot, string Name);

/// <summary>
/// A duty zone's layout as <see cref="StageReader"/> reads it from the game's files, neutral of what a stage makes of it (<see cref="StageBuilder"/>):
/// the zone, its name (the duty's, else the place's), its folder (<c>bg/…/</c>, ending in a slash), the environment file its level names, its
/// weathers, every layer of every layout file its level lists with their top-level instances, its terrain (null without), the shared group files
/// with timelines or nested groups, and what couldn't be read. Saved as JSON (<see cref="StageLayoutJson"/>) for the offline tests.
/// </summary>
internal sealed record StageLayout(uint Territory, string Name, string Bg, string? Envb, StageLayoutWeather[] Weathers, StageLayoutLayer[] Layers,
    StageLayoutTerrain? Terrain, StageLayoutGroup[] Groups, string[] Problems);

/// <summary>The ids stages go by.</summary>
internal static class StageIds
{
    /// <summary>A duty's generated scene: <c>tt</c> and its zone.</summary>
    public static string Generated(uint territory) => $"tt{territory}";

    /// <summary>The zone of a generated scene's id, or null for another id.</summary>
    public static uint? Territory(string id) =>
        id.StartsWith("tt", StringComparison.OrdinalIgnoreCase) && uint.TryParse(id.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out var zone) ? zone : null;
}

/// <summary>
/// A <see cref="StageLayout"/> as JSON and back: one instance a line so a saved layout reads and diffs well, numbers to five decimals. No game
/// access: the offline tests and the layout tool compile this file.
/// </summary>
internal static class StageLayoutJson
{
    public const int Version = 1;

    public static string Write(StageLayout layout)
    {
        var text = new StringBuilder();
        text.Append("{\n");
        text.Append($"  \"version\": {Version},\n");
        text.Append($"  \"territory\": {layout.Territory},\n");
        text.Append($"  \"name\": {Quote(layout.Name)},\n");
        text.Append($"  \"bg\": {Quote(layout.Bg)},\n");
        text.Append($"  \"envb\": {(layout.Envb == null ? "null" : Quote(layout.Envb))},\n");
        text.Append($"  \"weathers\": {new JsonArray([.. layout.Weathers.Select(weather => (JsonNode)new JsonObject { ["id"] = weather.Id, ["rate"] = weather.Rate })]).ToJsonString()},\n");
        text.Append("  \"layers\": [");
        for (var index = 0; index < layout.Layers.Length; index++)
        {
            var layer = layout.Layers[index];
            text.Append(index == 0 ? "\n" : ",\n");
            text.Append($"    {{ \"file\": {Quote(layer.File)}, \"name\": {Quote(layer.Name)}, \"id\": {layer.Id}, \"festival\": {layer.Festival}, \"instances\": [");
            for (var at = 0; at < layer.Instances.Length; at++)
            {
                text.Append(at == 0 ? "\n" : ",\n");
                text.Append("      ").Append(Instance(layer.Instances[at]).ToJsonString());
            }
            text.Append(layer.Instances.Length == 0 ? "] }" : "\n    ] }");
        }
        text.Append(layout.Layers.Length == 0 ? "],\n" : "\n  ],\n");
        text.Append("  \"terrain\": ");
        if (layout.Terrain is { } terrain)
        {
            text.Append($"{{ \"path\": {Quote(terrain.Path)}, \"plateSize\": {Number(terrain.PlateSize)}, \"plates\": [");
            for (var at = 0; at < terrain.Plates.Length; at++)
            {
                var plate = terrain.Plates[at];
                text.Append(at == 0 ? "\n" : ",\n");
                text.Append($"    {new JsonObject { ["index"] = plate.Index, ["path"] = plate.Path, ["x"] = Number(plate.X), ["z"] = Number(plate.Z) }.ToJsonString()}");
            }
            text.Append(terrain.Plates.Length == 0 ? "] },\n" : "\n  ] },\n");
        }
        else
            text.Append("null,\n");
        text.Append("  \"groups\": [");
        for (var at = 0; at < layout.Groups.Length; at++)
        {
            var group = layout.Groups[at];
            text.Append(at == 0 ? "\n" : ",\n");
            var node = new JsonObject { ["path"] = group.Path, ["timelines"] = new JsonArray([.. group.Timelines.Select(timeline => (JsonNode)new JsonObject { ["slot"] = timeline.Slot, ["name"] = timeline.Name })]) };
            if (group.Nested is { Length: > 0 } nested)
                node["nested"] = new JsonArray([.. nested.Select(path => (JsonNode)path)]);
            text.Append($"    {node.ToJsonString()}");
        }
        text.Append(layout.Groups.Length == 0 ? "],\n" : "\n  ],\n");
        text.Append($"  \"problems\": {new JsonArray([.. layout.Problems.Select(problem => (JsonNode)problem)]).ToJsonString()}\n");
        text.Append("}\n");
        return text.ToString();
    }

    public static StageLayout Read(string json)
    {
        var root = JsonNode.Parse(json)?.AsObject() ?? throw new InvalidDataException("a layout is a JSON object");
        if ((int?)root["version"] != Version)
            throw new InvalidDataException($"a layout's version must be {Version}");
        var layers = root["layers"]!.AsArray().Select(node =>
        {
            var layer = node!.AsObject();
            return new StageLayoutLayer((string)layer["file"]!, (string)layer["name"]!, (uint)layer["id"]!, (uint)layer["festival"]!,
                [.. layer["instances"]!.AsArray().Select(item => ReadInstance(item!.AsObject()))]);
        }).ToArray();
        StageLayoutTerrain? terrain = null;
        if (root["terrain"] is JsonObject tera)
            terrain = new StageLayoutTerrain((string)tera["path"]!, (float)tera["plateSize"]!, [.. tera["plates"]!.AsArray().Select(item =>
                new StageLayoutPlate((int)item!["index"]!, (string)item["path"]!, (float)item["x"]!, (float)item["z"]!))]);
        return new StageLayout((uint)root["territory"]!, (string)root["name"]!, (string)root["bg"]!, (string?)root["envb"],
            [.. root["weathers"]!.AsArray().Select(item => new StageLayoutWeather((uint)item!["id"]!, (int)item["rate"]!))],
            layers, terrain,
            [.. root["groups"]!.AsArray().Select(item => new StageLayoutGroup((string)item!["path"]!,
                [.. item["timelines"]!.AsArray().Select(timeline => new StageLayoutTimeline((uint)timeline!["slot"]!, (string)timeline["name"]!))],
                item["nested"] is JsonArray nested ? [.. nested.Select(path => (string)path!)] : null))],
            [.. root["problems"]!.AsArray().Select(item => (string)item!)]);
    }

    private static JsonObject Instance(StageLayoutInstance instance)
    {
        var node = new JsonObject
        {
            ["kind"] = instance.Kind.ToString(),
            ["id"] = instance.Id,
            ["path"] = instance.Path,
            ["pos"] = Vector(instance.Position.X, instance.Position.Y, instance.Position.Z),
            ["rot"] = Vector(instance.Rotation.X, instance.Rotation.Y, instance.Rotation.Z, instance.Rotation.W),
            ["scale"] = Vector(instance.Scale.X, instance.Scale.Y, instance.Scale.Z),
        };
        if (instance.Light is { } light)
            node["light"] = new JsonObject
            {
                ["type"] = light.Type,
                ["rgb"] = new JsonArray(light.Red, light.Green, light.Blue),
                ["intensity"] = Number(light.Intensity),
                ["attenuation"] = Number(light.Attenuation),
                ["rangeRate"] = Number(light.RangeRate),
                ["cone"] = Number(light.ConeDegree),
                ["coneCoefficient"] = Number(light.ConeCoefficient),
                ["specular"] = light.Specular,
            };
        if (instance.Fade is { } fade)
            node["fade"] = Vector(fade);
        if (instance.Pop != null)
            node["pop"] = instance.Pop;
        if (instance.Type != null)
            node["type"] = instance.Type;
        return node;
    }

    private static StageLayoutInstance ReadInstance(JsonObject node)
    {
        var kind = Enum.Parse<StageInstanceKind>((string)node["kind"]!);
        var position = Floats(node["pos"], 3);
        var rotation = Floats(node["rot"], 4);
        var scale = Floats(node["scale"], 3);
        StageLayoutLight? light = null;
        if (node["light"] is JsonObject values)
        {
            var rgb = values["rgb"]!.AsArray();
            light = new StageLayoutLight((string)values["type"]!, (byte)rgb[0]!, (byte)rgb[1]!, (byte)rgb[2]!, (float)values["intensity"]!, (float)values["attenuation"]!,
                (float)values["rangeRate"]!, (float)values["cone"]!, (float)values["coneCoefficient"]!, (bool)values["specular"]!);
        }
        return new StageLayoutInstance(kind, (uint)node["id"]!, (string)node["path"]!, new Vector3(position[0], position[1], position[2]),
            new Quaternion(rotation[0], rotation[1], rotation[2], rotation[3]), new Vector3(scale[0], scale[1], scale[2]), light,
            node["fade"] is JsonArray ? Floats(node["fade"], 4) : null, (string?)node["pop"], (string?)node["type"]);
    }

    private static float[] Floats(JsonNode? node, int count)
    {
        var array = node?.AsArray() ?? throw new InvalidDataException($"a layout vector must be {count} numbers");
        return array.Count == count ? [.. array.Select(item => (float)item!)] : throw new InvalidDataException($"a layout vector must be {count} numbers");
    }

    private static JsonArray Vector(params float[] values) => new([.. values.Select(value => (JsonNode)Number(value))]);

    private static double Number(float value) => float.IsFinite(value) ? Math.Round(value, 5) : 0;

    private static string Quote(string text) => JsonSerializer.Serialize(text);
}
