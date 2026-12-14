using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace InstantPose.Game;

/// <summary>A path pattern the generator never spawns (a game path substring, or with <paramref name="Expression"/> a regular expression; case ignored) and why.</summary>
internal sealed record StageExclude(string Pattern, string Why, Regex? Expression = null)
{
    public bool Matches(string path) => Expression?.IsMatch(path) ?? path.Contains(Pattern, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// What generated stages leave out (<c>Resources/Data/Stages/exclude.json</c>, embedded as <see cref="ResourceName"/>): patterns for every
/// duty, and patterns for one zone by its folder (<see cref="StageLayout.Bg"/>). The user's rule: arena edge markers and battle gimmicks
/// never spawn, in any duty. A pattern is a game path substring of four characters or more, matched without case, each with why. No game
/// access: the offline tests compile this file.
/// </summary>
internal sealed class StageExcludes(IReadOnlyList<StageExclude> global, IReadOnlyDictionary<string, IReadOnlyList<StageExclude>> zones)
{
    public const string ResourceName = "InstantPose.Data.StageExcludes.json";

    public static readonly StageExcludes None = new([], new Dictionary<string, IReadOnlyList<StageExclude>>());

    public IReadOnlyList<StageExclude> Global { get; } = global;

    /// <summary>Each zone's patterns by its folder, without the trailing slash, case ignored.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<StageExclude>> Zones { get; } = zones;

    /// <summary>The first pattern the path holds, the zone's own after the global ones; null when it is spawned.</summary>
    public StageExclude? Match(string bg, string path)
    {
        foreach (var exclude in Global)
            if (exclude.Matches(path))
                return exclude;
        if (Zones.TryGetValue(Zone(bg), out var own))
            foreach (var exclude in own)
                if (exclude.Matches(path))
                    return exclude;
        return null;
    }

    /// <summary>The embedded file of the assembly that compiled this file; <see cref="InvalidDataException"/> names what is wrong in it.</summary>
    public static StageExcludes Load()
    {
        using var stream = typeof(StageExcludes).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidDataException($"{ResourceName} isn't embedded");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    /// <summary>
    /// The file: <c>{ "version": 1, "global": [{ "pattern", "why" }], "zones": [{ "bg": "bg/…/", "patterns": [{ "pattern", "why" }] }] }</c>;
    /// an entry may give <c>"regex"</c> instead of <c>"pattern"</c>, a regular expression matched without case.
    /// </summary>
    public static StageExcludes Parse(string json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"exclude.json isn't JSON: {e.Message}");
        }
        using var _ = document;
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number
            || !version.TryGetInt32(out var number) || number != 1)
            throw new InvalidDataException("exclude.json: version must be 1");
        var global = Patterns(root, "global", "global");
        var zones = new Dictionary<string, IReadOnlyList<StageExclude>>(StringComparer.OrdinalIgnoreCase);
        foreach (var zone in Items(root, "zones", "zones"))
        {
            var bg = zone.TryGetProperty("bg", out var path) && path.ValueKind == JsonValueKind.String ? path.GetString() ?? string.Empty : string.Empty;
            if (!bg.StartsWith("bg/", StringComparison.Ordinal) || bg.Contains('\\') || bg.Contains("..", StringComparison.Ordinal))
                throw new InvalidDataException($"exclude.json: a zone's bg must be its bg/ folder ({bg})");
            if (!zones.TryAdd(Zone(bg), Patterns(zone, "patterns", bg)))
                throw new InvalidDataException($"exclude.json: the zone {bg} is listed twice");
        }
        return new StageExcludes(global, zones);
    }

    private static string Zone(string bg) => bg.TrimEnd('/');

    private static List<StageExclude> Patterns(JsonElement element, string name, string where) => [.. Items(element, name, where).Select(item =>
    {
        var regex = item.TryGetProperty("regex", out _);
        var key = regex ? "regex" : "pattern";
        var pattern = item.TryGetProperty(key, out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() ?? string.Empty : string.Empty;
        var why = item.TryGetProperty("why", out var reason) && reason.ValueKind == JsonValueKind.String ? reason.GetString() ?? string.Empty : string.Empty;
        if (pattern.Trim().Length < 4)
            throw new InvalidDataException($"exclude.json ({where}): a {key} must be 4 characters or more ({pattern})");
        if (why.Trim().Length == 0)
            throw new InvalidDataException($"exclude.json ({where}): the {key} {pattern} must say why");
        Regex? expression = null;
        if (regex)
            try
            {
                expression = new Regex(pattern.Trim(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
            }
            catch (ArgumentException e)
            {
                throw new InvalidDataException($"exclude.json ({where}): the regex {pattern} doesn't read: {e.Message}");
            }
        return new StageExclude(pattern.Trim(), why.Trim(), expression);
    })];

    private static IEnumerable<JsonElement> Items(JsonElement element, string name, string where) =>
        !element.TryGetProperty(name, out var array) ? []
        : array.ValueKind != JsonValueKind.Array ? throw new InvalidDataException($"exclude.json ({where}): {name} must be an array")
        : array.EnumerateArray().All(item => item.ValueKind == JsonValueKind.Object) ? array.EnumerateArray().ToArray()
        : throw new InvalidDataException($"exclude.json ({where}): each of {name} must be an object");
}

/// <summary>A generated scene as the generator has it: the scene when ready, why not when it failed, both null while the layout is still read.</summary>
internal readonly record struct StageBuild(StageScene? Scene, string? Problem);

/// <summary>
/// Builds a stage from a duty's layout (<see cref="StageLayout"/>), the design's lenient way (step 3 of "stages for any duty", p6-map decision 7):
/// <list type="bullet">
/// <item>Only plain models, shared groups, standalone VFX and spot or point lights are spawned, each from its layer's top level (a group's
/// children come with the group); the terrain's plates are always listed when the zone has a terrain (the Ground switch spawns them).</item>
/// <item>Layers are on by default but <c>LVD_*</c> ones, festival ones, <c>culling</c>, <c>Obstruction</c>, <c>Position_Marker</c>,
/// <c>EnvBox</c> and <c>Spot</c>, collision ones and an <c>event_X</c> twin of a <c>battle_X</c> (<see cref="DefaultOn"/>); <c>battle_*</c>
/// stays on. A set of enabled layers overrides that.</item>
/// <item>A path an exclude pattern holds is left out (<see cref="StageExcludes"/>); a group's nested group files it holds are only listed on
/// the group (<see cref="StagePiece.NestedExcluded"/>), as the game makes them with it. A piece the same as one already taken (kind, path, position to
/// the millimetre, turn, scale, and a VFX's fade or a light's values) is a duplicate, left out: the layers repeat each other.</item>
/// <item>The start is the first player pop range (any layer, on or not), else the median of the pieces' X, Y and Z.</item>
/// <item>The sky is the level's environment file with the zone's weathers by rate, the first the file has shown (the file's first without
/// any); a group's animated states are its file's timeline slots
/// but the battle-burst variants (<see cref="StageTimeline.Burst"/>); no minute and no floor switch.</item>
/// <item>A light's colour is (byte / 255 × intensity)² a channel at intensity 1; its falloff linear up to an attenuation of 1.2, quadratic up to
/// 2.2, else cubic; its factor the range rate (1 at least); its cone the full cone and its angular falloff the cone coefficient; its range
/// computed as the game does, (51 × the brightest channel / factor)^(1/n) (the vault's Layout lights), held to <see cref="MaxRange"/>.</item>
/// </list>
/// Then checked leniently (<see cref="StageCatalog.Checked"/>); what the builder itself leaves out (other light shapes, broken timelines,
/// numbers that aren't finite) is counted in <see cref="StageScene.Dropped"/> too. No game access: the offline tests compile this file.
/// </summary>
internal static class StageBuilder
{
    /// <summary>Layer names off by default, besides <c>LVD_*</c>, festival, collision and event twin layers (case ignored).</summary>
    public static readonly string[] OffLayers = ["culling", "Obstruction", "Position_Marker", "EnvBox", "Spot"];

    /// <summary>The farthest a generated light reaches, in metres (the game's formula gives u5e1's overhead spot 11475); curated files keep theirs.</summary>
    public const float MaxRange = 500;

    /// <summary>
    /// Whether the layer is on by default among the zone's <paramref name="layers"/>: not <c>LVD_*</c>, festival, <see cref="OffLayers"/>, a
    /// name holding <c>collision</c>, nor an <c>event_X</c> whose <c>battle_X</c> the zone has too (u5e1's event_floor and event_light repeat
    /// the battle ones).
    /// </summary>
    public static bool DefaultOn(StageLayoutLayer layer, IReadOnlyList<StageLayoutLayer> layers) =>
        layer.Festival == 0 && !layer.Name.StartsWith("LVD_", StringComparison.OrdinalIgnoreCase)
        && !OffLayers.Contains(layer.Name, StringComparer.OrdinalIgnoreCase)
        && !layer.Name.Contains("collision", StringComparison.OrdinalIgnoreCase)
        && !(layer.Name.StartsWith("event_", StringComparison.OrdinalIgnoreCase)
             && layers.Any(other => string.Equals(other.Name, $"battle_{layer.Name["event_".Length..]}", StringComparison.OrdinalIgnoreCase)));

    /// <summary>The scene for the layout, its layers on by default or as <paramref name="enabled"/> (layer indices) says.</summary>
    public static StageScene Build(StageLayout layout, StageExcludes excludes, IReadOnlySet<int>? enabled = null)
    {
        var dropped = 0;
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var timelines = new Dictionary<string, StageTimeline[]>(StringComparer.Ordinal);
        var nestedExcluded = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var group in layout.Groups)
        {
            if ((group.Nested ?? []).Where(path => excludes.Match(layout.Bg, path) != null).ToArray() is { Length: > 0 } excludedPaths)
                nestedExcluded[group.Path] = excludedPaths;
            var slots = new HashSet<uint>();
            var kept = group.Timelines.Where(timeline => timeline.Slot < 16 && timeline.Name.Length > 0 && slots.Add(timeline.Slot)).ToArray();
            dropped += group.Timelines.Length - kept.Length;
            // The battle-burst variants are left out on purpose, not counted.
            var playable = kept.Where(timeline => !StageTimeline.Burst(timeline.Name)).ToArray();
            if (playable.Length > 0)
                timelines[group.Path] = [.. playable.Select(timeline => new StageTimeline(timeline.Slot, timeline.Name))];
        }

        var groups = new List<StagePiece>();
        var models = new List<StagePiece>();
        var vfx = new List<StageVfx>();
        var lights = new List<StageLight>();
        var layers = new List<StageLayer>();
        for (var index = 0; index < layout.Layers.Length; index++)
        {
            var layer = layout.Layers[index];
            var defaultOn = DefaultOn(layer, layout.Layers);
            var on = enabled?.Contains(index) ?? defaultOn;
            int pieces = 0, excluded = 0, duplicates = 0;
            if (on)
                foreach (var instance in layer.Instances)
                {
                    if (instance.Kind is not (StageInstanceKind.BG or StageInstanceKind.SG or StageInstanceKind.VFX or StageInstanceKind.Light))
                        continue;
                    if (instance.Kind != StageInstanceKind.Light && excludes.Match(layout.Bg, instance.Path) != null)
                    {
                        excluded++;
                        continue;
                    }
                    var transform = new StageTransform(instance.Position, instance.Rotation, instance.Scale);
                    StageLight? light = null;
                    if (instance.Kind == StageInstanceKind.Light && (instance.Light is not { } raw || (light = Light(raw, transform, $"Duty light {lights.Count + 1} ({layer.Name})", index)) == null))
                    {
                        dropped++;
                        continue;
                    }
                    var fade = instance.Kind == StageInstanceKind.VFX ? Fade(instance.Fade) : null;
                    if (!seen.Add(Same(instance, light, fade)))
                    {
                        duplicates++;
                        continue;
                    }
                    pieces++;
                    switch (instance.Kind)
                    {
                        case StageInstanceKind.BG:
                            models.Add(new StagePiece(Key(keys, instance.Path), instance.Path, transform, null, index));
                            break;
                        case StageInstanceKind.SG:
                            groups.Add(new StagePiece(Key(keys, instance.Path), instance.Path, transform, timelines.GetValueOrDefault(instance.Path), index,
                                nestedExcluded.GetValueOrDefault(instance.Path)));
                            break;
                        case StageInstanceKind.VFX:
                            vfx.Add(new StageVfx(Key(keys, instance.Path), instance.Path, transform, fade!, index));
                            break;
                        default:
                            lights.Add(light!);
                            break;
                    }
                }
            layers.Add(new StageLayer(layer.File, layer.Name, layer.Festival, layer.Instances.Length, pieces, excluded, duplicates, defaultOn, on));
        }

        var plates = layout.Terrain?.Plates.Select(plate => new StagePiece(Key(keys, $"plate{plate.Index:D4}"), plate.Path,
            new StageTransform(new Vector3(plate.X, 0f, plate.Z), Quaternion.Identity, Vector3.One))).ToArray() ?? [];
        var start = layout.Layers.SelectMany(layer => layer.Instances).FirstOrDefault(instance => instance is { Kind: StageInstanceKind.PopRange, Pop: "PC" })?.Position
            ?? Median([.. groups.Select(piece => piece.Transform.Position), .. models.Select(piece => piece.Transform.Position), .. vfx.Select(piece => piece.Transform.Position)]);
        StageEnv? env = null;
        if (layout.Envb is { } envb && StageCatalog.BackgroundPath(envb, ".envb"))
        {
            // Most likely first (a stable sort: ties keep the WeatherRate's order); none without a row, the file's first section then.
            byte[] likely = [.. layout.Weathers.Where(weather => weather.Id is >= 1 and <= 255).OrderByDescending(weather => weather.Rate)
                .Select(weather => (byte)weather.Id).Distinct()];
            env = new StageEnv(envb, likely.FirstOrDefault(), likely);
        }

        var scene = new StageScene(StageIds.Generated(layout.Territory), layout.Name, layout.Territory, start, null, [.. groups], [.. models], [.. vfx], plates, null,
            [.. lights], env, dropped, layout.Terrain?.PlateSize ?? 0f, [.. layers]);
        return StageCatalog.Checked(scene, lenient: true);
    }

    /// <summary>The stage light for a layout light: a spot or a point light, else null (left out); null too when a number isn't finite.</summary>
    public static StageLight? Light(StageLayoutLight raw, StageTransform at, string label, int layer)
    {
        var shape = raw.Type switch
        {
            "Spot" => (uint)LightShapeId.SpotLight,
            "Point" => (uint)LightShapeId.PointLight,
            _ => 0u,
        };
        if (shape == 0)
            return null;
        float Channel(byte value) => MathF.Pow(value / 255f * raw.Intensity, 2);
        var color = new Vector3(Channel(raw.Red), Channel(raw.Green), Channel(raw.Blue));
        var (falloff, power) = raw.Attenuation <= 1.2f ? (0u, 1f) : raw.Attenuation <= 2.2f ? (1u, 2f) : (2u, 3f);
        var factor = MathF.Max(1f, raw.RangeRate);
        var range = MathF.Min(MaxRange, MathF.Pow(51f * MathF.Max(color.X, MathF.Max(color.Y, color.Z)) / factor, 1f / power));
        var fresh = LightDefaults.For((uint)LightShapeId.PointLight)!.Value;
        var point = shape == (uint)LightShapeId.PointLight;
        var light = new StageLight(label, falloff, factor, color, 1f, point ? fresh.SpotLightAngleDegrees : raw.ConeDegree,
            point ? fresh.AngularFalloffDegrees : raw.ConeCoefficient, raw.Specular, range, at.Position, at.Rotation, shape, layer);
        return new[] { color.X, color.Y, color.Z, factor, range, light.SpotAngle, light.AngularFalloff }.All(float.IsFinite) ? light : null;
    }

    /// <summary>A layout fade (near start, near end, far start, far end) in the stage's order (near end, near start, far start, far end); empty when all are 0, keeping the game's own.</summary>
    private static float[] Fade(float[]? fade) =>
        fade is not { Length: 4 } || fade.All(value => value == 0f) || !fade.All(float.IsFinite) ? [] : [fade[1], fade[0], fade[2], fade[3]];

    /// <summary>What makes two instances the same piece: kind, path, position to the millimetre, turn and scale to 1e-4, a VFX's fade, a light's values.</summary>
    private static string Same(StageLayoutInstance instance, StageLight? light, float[]? fade)
    {
        static string Round(float value, int digits) => Math.Round(value, digits).ToString("0.####", CultureInfo.InvariantCulture);
        var p = instance.Position;
        var r = instance.Rotation;
        var s = instance.Scale;
        var key = $"{instance.Kind}|{instance.Path}|{Round(p.X, 3)},{Round(p.Y, 3)},{Round(p.Z, 3)}|{Round(r.X, 4)},{Round(r.Y, 4)},{Round(r.Z, 4)},{Round(r.W, 4)}"
            + $"|{Round(s.X, 4)},{Round(s.Y, 4)},{Round(s.Z, 4)}";
        if (fade != null)
            key += $"|{string.Join(",", fade.Select(value => Round(value, 3)))}";
        if (light != null)
            key += $"|{light.Shape},{light.FalloffType},{Round(light.FalloffFactor, 3)},{Round(light.Color.X, 2)},{Round(light.Color.Y, 2)},{Round(light.Color.Z, 2)},"
                + $"{Round(light.SpotAngle, 2)},{Round(light.AngularFalloff, 2)},{light.Specular}";
        return key;
    }

    /// <summary>A key unique in the scene: the file's name, then -2, -3 and so on.</summary>
    private static string Key(HashSet<string> keys, string path)
    {
        var stem = Path.GetFileNameWithoutExtension(path);
        if (stem.Length == 0)
            stem = "piece";
        var key = stem;
        for (var count = 2; !keys.Add(key); count++)
            key = $"{stem}-{count}";
        return key;
    }

    private static Vector3 Median(IReadOnlyList<Vector3> points)
    {
        if (points.Count == 0)
            return Vector3.Zero;
        float Middle(Func<Vector3, float> axis) => points.Select(axis).Order().ElementAt(points.Count / 2);
        return new Vector3(Middle(point => point.X), Middle(point => point.Y), Middle(point => point.Z));
    }
}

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
/// The generated scenes (<see cref="StageBuilder"/>) by zone: the layout read once in the background (<paramref name="read"/>, the game's files),
/// then built once and kept. Until the read has finished a scene isn't ready; a read that failed says why from then on. Framework thread only;
/// the read itself runs on a worker.
/// </summary>
internal sealed class StageGenerator(Func<uint, StageLayout> read, StageExcludes excludes)
{
    private readonly Dictionary<uint, Task<StageLayout>> reads = [];
    private readonly Dictionary<uint, StageScene> scenes = [];
    private readonly Dictionary<uint, string> failed = [];

    public StageExcludes Excludes { get; } = excludes;

    /// <summary>The zone's scene: ready, failed with why, or still read (both null), the read started the first time.</summary>
    public StageBuild Get(uint territory)
    {
        if (scenes.TryGetValue(territory, out var built))
            return new StageBuild(built, null);
        if (!reads.TryGetValue(territory, out var reading))
            reads[territory] = reading = Task.Run(() => read(territory));
        if (!reading.IsCompleted)
            return default;
        if (!reading.IsCompletedSuccessfully)
            return new StageBuild(null, $"The duty's layout couldn't be read: {reading.Exception?.GetBaseException().Message ?? "cancelled"}");
        if (failed.TryGetValue(territory, out var why))
            return new StageBuild(null, why);
        try
        {
            var scene = StageBuilder.Build(reading.Result, Excludes);
            scenes[territory] = scene;
            return new StageBuild(scene, null);
        }
        catch (Exception e)
        {
            // Kept, as a failed read is: built again it would fail again.
            why = $"The duty's stage couldn't be built: {(e is InvalidDataException ? e.Message : $"{e.GetType().Name}: {e.Message}")}";
            failed[territory] = why;
            return new StageBuild(null, why);
        }
    }

    /// <summary>The zone's layout once read, else null.</summary>
    public StageLayout? Layout(uint territory) => reads.TryGetValue(territory, out var reading) && reading.IsCompletedSuccessfully ? reading.Result : null;

    /// <summary>The zone's read, null before it was asked for (the tests wait on it).</summary>
    public Task? Reading(uint territory) => reads.GetValueOrDefault(territory);
}
