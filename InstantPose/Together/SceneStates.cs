using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using InstantPose.Game;

namespace InstantPose.Together;

/// <summary>
/// The studio set as GPose Together syncs it: the layout placed (null: none), each variant group's choice set, Matching lights, and the world place
/// and yaw (radians) it was placed around (<paramref name="At"/> null: none placed), where every client places it.
/// </summary>
internal sealed record StudioState(string? Layout, IReadOnlyDictionary<string, string> Choices, bool Lights, Vector3? At = null, float Yaw = 0);

/// <summary>
/// The stage as GPose Together syncs it: the stage shown (null: none), its radius, its duty sky switch, a generated stage's layers on (null: as kept
/// here) and the offset it is shown at (<paramref name="At"/>, the duty's start to the world; null: none shown), where every client shows it.
/// </summary>
internal sealed record StageState(string? Id, float Radius, bool Sky, IReadOnlyList<int>? Layers, Vector3? At = null);

/// <summary>Void mode as GPose Together syncs it: on or off.</summary>
internal sealed record VoidState(bool On);

/// <summary>
/// The height fog as GPose Together syncs it: every setting of <see cref="HeightFogSettings"/> but its debug view, which stays each client's own
/// (never written; read back as <see cref="HeightFogDebugView.Final"/>, and <see cref="SceneStates.Onto"/> keeps the local one).
/// </summary>
internal sealed record FogState(HeightFogSettings Fog);

/// <summary>
/// The controller's studio set, stage, void and fog states as JSON (gpose-together-map section 3.10: chosen by id, so every client needs the same
/// Instant Pose version), each written whole and read back with every key there and of its type, or refused (null). The environment is
/// <see cref="EnvironmentRecords"/>' own, the shader lights <see cref="PostFxRecords"/>' (a missing value read as its default). No game access:
/// the offline tests compile this file.
/// </summary>
internal static class SceneStates
{
    /// <summary>The longest layout, group, option or stage id read.</summary>
    public const int MaxText = 256;

    /// <summary>The farthest a place's coordinate is read, either way: far past any zone.</summary>
    public const float MaxPlace = 100_000;

    public static JsonObject Write(StudioState state)
    {
        var choices = new JsonObject();
        foreach (var (group, option) in state.Choices.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            choices[group] = option;
        return new JsonObject { ["Layout"] = state.Layout, ["Choices"] = choices, ["Lights"] = state.Lights, ["At"] = Point(state.At), ["Yaw"] = state.Yaw };
    }

    public static JsonObject Write(StageState state) => new()
    {
        ["Id"] = state.Id,
        ["Radius"] = state.Radius,
        ["Sky"] = state.Sky,
        ["Layers"] = state.Layers is { } layers ? new JsonArray([.. layers.Order().Select(layer => (JsonNode)layer)]) : null,
        ["At"] = Point(state.At),
    };

    public static JsonObject Write(VoidState state) => new() { ["On"] = state.On };

    /// <summary>The fog's settings, sanitized, every one but the debug view.</summary>
    public static JsonObject Write(FogState state)
    {
        var fog = state.Fog.Sanitize();
        return new JsonObject
        {
            ["Enabled"] = fog.Enabled,
            ["Density"] = fog.Density,
            ["HeightDensity"] = fog.HeightDensity,
            ["MaxOpacity"] = fog.MaxOpacity,
            ["FloorY"] = fog.FloorY,
            ["HeightFalloff"] = fog.HeightFalloff,
            ["StartDistance"] = fog.StartDistance,
            ["FarFogCap"] = fog.FarFogCap,
            ["FogColor"] = Point(fog.FogColor),
            ["ScatterColor"] = Point(fog.ScatterColor),
            ["LightScatterStrength"] = fog.LightScatterStrength,
            ["Anisotropy"] = fog.Anisotropy,
            ["LinkLights"] = fog.LinkLights,
            ["NoiseAmount"] = fog.NoiseAmount,
            ["NoiseScale"] = fog.NoiseScale,
            ["NoiseSpeed"] = fog.NoiseSpeed,
            ["FreezeNoise"] = fog.FreezeNoise,
            ["NoisePhase"] = fog.NoisePhase,
        };
    }

    public static StudioState? ReadStudio(JsonObject node)
    {
        if (!Text(node, "Layout", out var layout) || node["Choices"] is not JsonObject list || Flag(node, "Lights") is not { } lights || !Point(node, "At", out var at) ||
            node["Yaw"]?.GetValueKind() != JsonValueKind.Number || node["Yaw"]!.GetValue<float>() is var yaw && !float.IsFinite(yaw))
            return null;
        var choices = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (group, option) in list)
        {
            if (group.Length is 0 or > MaxText || option?.GetValueKind() != JsonValueKind.String || option.GetValue<string>() is not { Length: > 0 and <= MaxText } chosen)
                return null;
            choices[group] = chosen;
        }
        return new StudioState(layout, choices, lights, at, yaw);
    }

    public static StageState? ReadStage(JsonObject node)
    {
        if (!Text(node, "Id", out var id) || node["Radius"]?.GetValueKind() != JsonValueKind.Number || Flag(node, "Sky") is not { } sky || !node.ContainsKey("Layers") ||
            !Point(node, "At", out var at))
            return null;
        var radius = node["Radius"]!.GetValue<float>();
        if (!float.IsFinite(radius))
            return null;
        List<int>? layers = null;
        if (node["Layers"] is JsonArray list)
        {
            layers = [];
            foreach (var item in list)
            {
                if (item?.GetValueKind() != JsonValueKind.Number || item.GetValue<double>() is var number && (number != Math.Floor(number) || number is < 0 or > ushort.MaxValue))
                    return null;
                layers.Add((int)item.GetValue<double>());
            }
        }
        else if (node["Layers"] != null)
            return null;
        return new StageState(id, radius, sky, layers, at);
    }

    public static VoidState? ReadVoid(JsonObject node) => Flag(node, "On") is { } on ? new VoidState(on) : null;

    /// <summary>
    /// The shader lights as the lobby shares them (<c>fxlights</c>): an effects record's <c>ShaderLights</c> object at their world places, off
    /// always written as the default (the lights kept while off aren't the lobby's), and the debug view as its default (each player's own).
    /// </summary>
    public static JsonObject WriteShaderLights(ShaderLightsSettings lights) =>
        PostFxRecords.WriteShaderLights(lights.Enabled ? lights with { DebugView = ShaderLightsSettings.Default.DebugView } : ShaderLightsSettings.Default);

    /// <summary>The lobby's shader lights read back with <paramref name="ownDebugView"/> (this player's own, never shared), or null.</summary>
    public static ShaderLightsSettings? ReadShaderLights(JsonObject node, ShaderLightDebugView ownDebugView) =>
        PostFxRecords.ReadShaderLights(node, out _) is { } read ? read with { DebugView = ownDebugView } : null;

    /// <summary>The fog, every setting there (numbers finite, colours three numbers, switches true or false), its debug view Final; else null.</summary>
    public static FogState? ReadFog(JsonObject node)
    {
        if (Flag(node, "Enabled") is not { } enabled || Flag(node, "LinkLights") is not { } linkLights || Flag(node, "FreezeNoise") is not { } freezeNoise ||
            Number(node, "Density") is not { } density || Number(node, "HeightDensity") is not { } heightDensity || Number(node, "MaxOpacity") is not { } maxOpacity ||
            Number(node, "FloorY") is not { } floorY || Number(node, "HeightFalloff") is not { } heightFalloff || Number(node, "StartDistance") is not { } startDistance ||
            Number(node, "FarFogCap") is not { } farFogCap || Number(node, "LightScatterStrength") is not { } scatter || Number(node, "Anisotropy") is not { } anisotropy ||
            Number(node, "NoiseAmount") is not { } noiseAmount || Number(node, "NoiseScale") is not { } noiseScale || Number(node, "NoiseSpeed") is not { } noiseSpeed ||
            Number(node, "NoisePhase") is not { } noisePhase ||
            !Point(node, "FogColor", out var fogColor) || fogColor is not { } fogRgb || !Point(node, "ScatterColor", out var scatterColor) || scatterColor is not { } scatterRgb)
            return null;
        return new FogState(new HeightFogSettings
        {
            Enabled = enabled,
            Density = density,
            HeightDensity = heightDensity,
            MaxOpacity = maxOpacity,
            FloorY = floorY,
            HeightFalloff = heightFalloff,
            StartDistance = startDistance,
            FarFogCap = farFogCap,
            FogColor = fogRgb,
            ScatterColor = scatterRgb,
            LightScatterStrength = scatter,
            Anisotropy = anisotropy,
            LinkLights = linkLights,
            NoiseAmount = noiseAmount,
            NoiseScale = noiseScale,
            NoiseSpeed = noiseSpeed,
            FreezeNoise = freezeNoise,
            NoisePhase = noisePhase,
        });
    }

    /// <summary>The fog received put over the one held here: its settings, the local debug view kept.</summary>
    public static HeightFogSettings Onto(FogState received, HeightFogSettings local) => received.Fog with { DebugView = local.DebugView };

    /// <summary>A text or null under the key (false when it is missing, of another type, empty or too long).</summary>
    private static bool Text(JsonObject node, string name, out string? text)
    {
        text = null;
        if (!node.TryGetPropertyValue(name, out var value))
            return false;
        if (value == null)
            return true;
        if (value.GetValueKind() != JsonValueKind.String || value.GetValue<string>() is not { Length: > 0 and <= MaxText } read)
            return false;
        text = read;
        return true;
    }

    private static JsonArray? Point(Vector3? at) => at is { } point ? new JsonArray(point.X, point.Y, point.Z) : null;

    /// <summary>Three numbers within <see cref="MaxPlace"/> or null under the key (false when it is missing or anything else).</summary>
    private static bool Point(JsonObject node, string name, out Vector3? point)
    {
        point = null;
        if (!node.TryGetPropertyValue(name, out var value))
            return false;
        if (value == null)
            return true;
        // Read as the float it becomes: 1e300 is finite as a double and infinite as a float.
        if (value is not JsonArray { Count: 3 } list || list.Any(item => item?.GetValueKind() != JsonValueKind.Number || !(MathF.Abs(item.GetValue<float>()) <= MaxPlace)))
            return false;
        point = new Vector3(list[0]!.GetValue<float>(), list[1]!.GetValue<float>(), list[2]!.GetValue<float>());
        return true;
    }

    /// <summary>A finite number under the key, or null (missing or anything else).</summary>
    private static float? Number(JsonObject node, string name) =>
        node[name] is { } value && value.GetValueKind() == JsonValueKind.Number && value.GetValue<float>() is var number && float.IsFinite(number) ? number : null;

    private static bool? Flag(JsonObject node, string name) => node[name]?.GetValueKind() switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null,
    };
}
