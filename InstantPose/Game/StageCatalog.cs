using System.Numerics;
using System.Text.Json;

namespace InstantPose.Game;

/// <summary>A stage piece's place in the duty's world: position, rotation (a quaternion) and scale.</summary>
internal readonly record struct StageTransform(Vector3 Position, Quaternion Rotation, Vector3 Scale)
{
    /// <summary>The same piece moved by <paramref name="offset"/>: the stage is placed by translation only, so the rotation and scale stay.</summary>
    public StageTransform Moved(Vector3 offset) => this with { Position = Position + offset };
}

/// <summary>A shared group (<c>.sgb</c>) or a plain model (<c>.mdl</c>) of a stage, by its key (unique in the stage), game path and transform.</summary>
internal sealed record StagePiece(string Key, string Path, StageTransform Transform);

/// <summary>A standalone VFX (<c>.avfx</c>) of a stage with its layout fade: near end, near start, far start, far end.</summary>
internal sealed record StageVfx(string Key, string Path, StageTransform Transform, float[] Fade);

/// <summary>
/// The stage's floor switch: the group whose timeline it plays, the slots for the duty's ice floor and its dark floor, and the slots the file
/// allows (u5e1's 0 and 2; its <c>_a</c> slots 1 and 3 fire the battle burst).
/// </summary>
internal sealed record StageFloor(string Group, uint On, uint Off, uint[] Allowed);

/// <summary>
/// One of the stage's lights, a spot made through the light list: its label, falloff (0 linear, 1 quadratic, 2 cubic) and factor, render colour
/// and intensity, full cone and angular falloff in degrees, specular highlights, range, and its place in the duty's world.
/// </summary>
internal sealed record StageLight(string Label, uint FalloffType, float FalloffFactor, Vector3 Color, float Intensity, float SpotAngle,
    float AngularFalloff, bool Specular, float Range, Vector3 Position, Quaternion Rotation)
{
    /// <summary>The light's values for <see cref="LightList.Load"/>: a new spot light's (<see cref="LightDefaults"/>) with these set, moved by <paramref name="offset"/>.</summary>
    public LightValues Values(Vector3 offset) => LightDefaults.For((uint)LightShapeId.SpotLight)!.Value with
    {
        LightFlags = Specular ? LightDefaults.SpecularHighlights : 0,
        Color = Color,
        Intensity = Intensity,
        FalloffType = FalloffType,
        FalloffFactor = FalloffFactor,
        SpotLightAngleDegrees = SpotAngle,
        AngularFalloffDegrees = AngularFalloff,
        Range = Range,
        Position = Position + offset,
        Rotation = Rotation,
    };
}

/// <summary>
/// A duty scene rebuilt client-side (the vault's Duty Scene Rebuild): its id and name, the duty's zone, the duty's player start (the point put on
/// the GPose target), the minute of the day its sky reads at, and what is spawned: shared groups, plain models, standalone VFX, the floor switch
/// and the lights.
/// </summary>
internal sealed record StageScene(string Id, string Name, uint Territory, Vector3 Start, int Minute, StagePiece[] Groups, StagePiece[] Models,
    StageVfx[] Vfx, StageFloor? Floor, StageLight[] Lights);

/// <summary>Where a stage goes: the duty's player start moved onto the actor, by translation only.</summary>
internal static class StagePlacement
{
    /// <summary>The translation that takes the duty's <paramref name="start"/> to the <paramref name="actor"/>'s position.</summary>
    public static Vector3 Offset(Vector3 actor, Vector3 start) => actor - start;

    /// <summary>
    /// The selected actor's position, by object index (-1 for none): the first picked actor, else the posed one, else the GPose target, else
    /// your GPose actor; the first whose position reads. Null when none does.
    /// </summary>
    public static Vector3? Target(IReadOnlyList<int> picked, int posed, int gposeTarget, int yourActor, Func<int, Vector3?> position)
    {
        foreach (var index in (int[])[picked.Count > 0 ? picked[0] : -1, posed, gposeTarget, yourActor])
            if (index >= 0 && position(index) is { } place)
                return place;
        return null;
    }
}

/// <summary>
/// The stages, one data file each (<c>Resources/Data/Stages/*.json</c>, embedded as <c>InstantPose.Data.Stages.&lt;file&gt;</c>), so a scene is
/// added as data. Each file is checked whole: every path is a <c>bg/</c> or <c>bgcommon/</c> game path of its kind (a <c>chara/</c> model
/// spawned as a BG object crashed the game, 2026-12-14), keys are unique, the floor's group is one of the stage's groups, numbers are finite and
/// rotations not zero. A file that fails is left out with why. No game access: the offline tests compile this file.
/// </summary>
internal sealed class StageCatalog(IReadOnlyList<StageScene> scenes, string? problem = null)
{
    /// <summary>The embedded files' resource prefix; the offline tests embed them under the same names.</summary>
    public const string ResourcePrefix = "InstantPose.Data.Stages.";

    /// <summary>The stages, in file name order.</summary>
    public IReadOnlyList<StageScene> Scenes { get; } = scenes;

    /// <summary>Why a file was left out, or null.</summary>
    public string? Problem { get; } = problem;

    public StageScene? Find(string id) => Scenes.FirstOrDefault(scene => string.Equals(scene.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Every stage file embedded in the assembly that compiled this file.</summary>
    public static StageCatalog Load()
    {
        var assembly = typeof(StageCatalog).Assembly;
        var scenes = new List<StageScene>();
        var problems = new List<string>();
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith(ResourcePrefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            // The reader drops a byte order mark, which JsonDocument would refuse.
            using var reader = new StreamReader(stream);
            try
            {
                var scene = Parse(reader.ReadToEnd());
                if (scenes.Any(other => string.Equals(other.Id, scene.Id, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException($"the id {scene.Id} is taken");
                scenes.Add(scene);
            }
            catch (Exception e) when (e is InvalidDataException or JsonException)
            {
                problems.Add($"{name[ResourcePrefix.Length..]}: {e.Message}");
            }
        }
        return new StageCatalog(scenes, problems.Count == 0 ? null : $"Some stages couldn't be read: {string.Join("; ", problems)}");
    }

    /// <summary>One stage file; <see cref="InvalidDataException"/> names the first thing wrong.</summary>
    public static StageScene Parse(string json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("a stage is a JSON object");
        if (Number(root, "version") != 1)
            throw new InvalidDataException("version must be 1");
        var id = Text(root, "id");
        var name = Text(root, "name");
        var territory = Number(root, "territory") is { } zone and >= 0 and <= uint.MaxValue ? (uint)zone : throw new InvalidDataException("territory must be a zone id");
        var start = Vector(root, "start");
        var minute = Number(root, "minute") is { } m and >= 0 and < 1440 ? (int)m : throw new InvalidDataException("minute must be 0 to 1439");
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var groups = Pieces(root, "groups", ".sgb", keys);
        var models = Pieces(root, "models", ".mdl", keys);
        var vfx = Array(root, "vfx").Select(element =>
        {
            var piece = Piece(element, ".avfx", keys);
            var fade = Floats(element, "fade", 4);
            return new StageVfx(piece.Key, piece.Path, piece.Transform, fade);
        }).ToArray();
        StageFloor? floor = null;
        if (Property(root, "floor") is { ValueKind: JsonValueKind.Object } floorElement)
        {
            var group = Text(floorElement, "group");
            if (!groups.Any(piece => string.Equals(piece.Key, group, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException($"floor: {group} isn't one of the groups");
            var allowed = Array(floorElement, "allowed").Select(item => item.ValueKind == JsonValueKind.Number && item.TryGetUInt32(out var slot) && slot < 16
                ? slot
                : throw new InvalidDataException("floor: allowed must be timeline slots, 0 to 15")).ToArray();
            var on = Slot(floorElement, "on");
            var off = Slot(floorElement, "off");
            if (!allowed.Contains(on) || !allowed.Contains(off))
                throw new InvalidDataException($"floor: slots {on} and {off} must both be in allowed ({string.Join(", ", allowed)})");
            floor = new StageFloor(group, on, off, allowed);
        }
        var lights = Array(root, "lights").Select(Light).ToArray();
        return new StageScene(id, name, territory, start, minute, groups, models, vfx, floor, lights);
    }

    /// <summary>Whether the path is a background game path: <c>bg/</c> or <c>bgcommon/</c>, nothing that climbs out, the given extension.</summary>
    public static bool BackgroundPath(string path, string extension) =>
        (path.StartsWith("bg/", StringComparison.Ordinal) || path.StartsWith("bgcommon/", StringComparison.Ordinal))
        && path.EndsWith(extension, StringComparison.Ordinal) && !path.Contains("..", StringComparison.Ordinal) && !path.Contains('\\');

    private static StagePiece[] Pieces(JsonElement root, string name, string extension, HashSet<string> keys) =>
        [.. Array(root, name).Select(element => Piece(element, extension, keys))];

    private static StagePiece Piece(JsonElement element, string extension, HashSet<string> keys)
    {
        var key = Text(element, "key");
        if (!keys.Add(key))
            throw new InvalidDataException($"the key {key} is used twice");
        var path = Text(element, "path");
        if (!BackgroundPath(path, extension))
            throw new InvalidDataException($"{key}: {path} isn't a bg/ or bgcommon/ {extension} path");
        return new StagePiece(key, path, new StageTransform(Vector(element, "position"), Rotation(element), Vector(element, "scale")));
    }

    private static StageLight Light(JsonElement element)
    {
        var label = Text(element, "label");
        var falloff = Text(element, "falloff") switch
        {
            "linear" => 0u,
            "quadratic" => 1u,
            "cubic" => 2u,
            var other => throw new InvalidDataException($"{label}: falloff {other} must be linear, quadratic or cubic"),
        };
        return new StageLight(label, falloff, Float(element, "falloffFactor"), Vector(element, "color"), Float(element, "intensity"),
            Float(element, "spotAngle"), Float(element, "angularFalloff"), Property(element, "specular") is { ValueKind: JsonValueKind.True },
            Float(element, "range"), Vector(element, "position"), Rotation(element));
    }

    private static uint Slot(JsonElement element, string name) =>
        Number(element, name) is { } slot and >= 0 and < 16 ? (uint)slot : throw new InvalidDataException($"floor: {name} must be a timeline slot, 0 to 15");

    private static Quaternion Rotation(JsonElement element)
    {
        var q = Floats(element, "rotation", 4);
        var rotation = new Quaternion(q[0], q[1], q[2], q[3]);
        return rotation.LengthSquared() > 1e-6f ? Quaternion.Normalize(rotation) : throw new InvalidDataException("a rotation is zero");
    }

    private static Vector3 Vector(JsonElement element, string name)
    {
        var v = Floats(element, name, 3);
        return new Vector3(v[0], v[1], v[2]);
    }

    private static float[] Floats(JsonElement element, string name, int count)
    {
        if (Property(element, name) is not { ValueKind: JsonValueKind.Array } array || array.GetArrayLength() != count)
            throw new InvalidDataException($"{name} must be {count} numbers");
        return [.. array.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.Number && item.TryGetSingle(out var value) && float.IsFinite(value)
            ? value
            : throw new InvalidDataException($"{name} must be {count} finite numbers"))];
    }

    private static float Float(JsonElement element, string name) =>
        Property(element, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetSingle(out var number) && float.IsFinite(number)
            ? number
            : throw new InvalidDataException($"{name} must be a finite number");

    private static IEnumerable<JsonElement> Array(JsonElement element, string name) => Property(element, name) switch
    {
        null => [],
        { ValueKind: JsonValueKind.Array } array => array.EnumerateArray().ToArray(),
        _ => throw new InvalidDataException($"{name} must be an array"),
    };

    private static string Text(JsonElement element, string name) =>
        Property(element, name) is { ValueKind: JsonValueKind.String } value && value.GetString() is { Length: > 0 } text
            ? text
            : throw new InvalidDataException($"{name} must be a non-empty string");

    private static long? Number(JsonElement element, string name) =>
        Property(element, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt64(out var number) ? number : null;

    private static JsonElement? Property(JsonElement element, string name)
    {
        foreach (var property in element.EnumerateObject())
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                return property.Value;
        return null;
    }
}
