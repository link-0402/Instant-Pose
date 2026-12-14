using System.Numerics;
using System.Text.Json;

namespace InstantPose.Game;

/// <summary>A stage piece's place in the duty's world: position, rotation (a quaternion) and scale.</summary>
internal readonly record struct StageTransform(Vector3 Position, Quaternion Rotation, Vector3 Scale)
{
    /// <summary>The same piece moved by <paramref name="offset"/>: the stage is placed by translation only, so the rotation and scale stay.</summary>
    public StageTransform Moved(Vector3 offset) => this with { Position = Position + offset };
}

/// <summary>
/// A shared group (<c>.sgb</c>), a plain model or a terrain plate (<c>.mdl</c>) of a stage, by its key (unique in the stage), game path and
/// transform; a group may list its timeline slots by name (its animated states, null for none). A generated scene's piece names the layer it
/// came from (an index into <see cref="StageScene.Layers"/>; -1 for none) and, for a group, the nested group files an exclude pattern holds
/// (reported only: the game makes them with the group).
/// </summary>
internal sealed record StagePiece(string Key, string Path, StageTransform Transform, StageTimeline[]? Timelines = null, int Layer = -1,
    string[]? NestedExcluded = null);

/// <summary>One of a shared group's timeline slots (0 to 15) by its name: an animated state the user may play or stop.</summary>
internal sealed record StageTimeline(uint Slot, string Name)
{
    /// <summary>
    /// Whether a timeline is a battle-burst variant, never played: its name ends in <c>_a</c> or <c>_a</c> and digits (u5e1's floor_on_a, The
    /// Final Day's gmc05_relog_a and gmc07_off_a01). The user's rule: no battle effects.
    /// </summary>
    public static bool Burst(string name) => BurstName.IsMatch(name);

    private static readonly System.Text.RegularExpressions.Regex BurstName =
        new(@"_a\d*$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
}

/// <summary>
/// A standalone VFX (<c>.avfx</c>) of a stage with its layout fade: near end, near start, far start, far end (empty: the game's own fade is
/// kept); its layer as a <see cref="StagePiece"/>'s.
/// </summary>
internal sealed record StageVfx(string Key, string Path, StageTransform Transform, float[] Fade, int Layer = -1);

/// <summary>
/// One layer of the duty's layout a generated scene was built from (<see cref="StageBuilder"/>): its file (<c>bg</c>, <c>vfx</c>, <c>planevent</c>
/// and so on) and name, festival, how many instances it holds, how many pieces it gave (spawnable, not excluded, not a duplicate), how many
/// were excluded (<see cref="StageExcludes"/>) or duplicates of another's, whether it is on by default and whether this scene has it on.
/// </summary>
internal sealed record StageLayer(string File, string Name, uint Festival, int Instances, int Pieces, int Excluded, int Duplicates, bool DefaultOn, bool On);

/// <summary>
/// The stage's floor switch: the group whose timeline it plays, the slots for the duty's ice floor and its dark floor, and the slots the file
/// allows (u5e1's 0 and 2; its <c>_a</c> slots 1 and 3 fire the battle burst).
/// </summary>
internal sealed record StageFloor(string Group, uint On, uint Off, uint[] Allowed);

/// <summary>
/// One of the stage's lights, a spot or a point light (<paramref name="Shape"/>) made through the light list: its label, falloff (0 linear,
/// 1 quadratic, 2 cubic) and factor, render colour and intensity, full cone and angular falloff in degrees (a point light's are a new one's),
/// specular highlights, range, and its place in the duty's world.
/// </summary>
internal sealed record StageLight(string Label, uint FalloffType, float FalloffFactor, Vector3 Color, float Intensity, float SpotAngle,
    float AngularFalloff, bool Specular, float Range, Vector3 Position, Quaternion Rotation, uint Shape = (uint)LightShapeId.SpotLight, int Layer = -1)
{
    /// <summary>The light's values for <see cref="LightList.Load"/>: a new light's of its shape (<see cref="LightDefaults"/>) with these set, moved by <paramref name="offset"/>.</summary>
    public LightValues Values(Vector3 offset) => LightDefaults.For(Shape)!.Value with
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
/// The duty's sky (<see cref="StageSky"/>): its environment file (<c>.envb</c>, a <c>bgcommon/</c> or <c>bg/</c> game path) and the weather whose
/// section is shown by default (a byte id, as the file's sections are keyed). A generated scene's instead lists the zone's weathers by their
/// WeatherRate, most likely first (<paramref name="Likely"/>; its <paramref name="Weather"/> the first of them, 0 without a WeatherRate row):
/// the sky shows the first the file has a section for, else the file's first (<see cref="StageSky"/>).
/// </summary>
internal sealed record StageEnv(string Path, byte Weather, byte[]? Likely = null);

/// <summary>
/// A duty scene rebuilt client-side (the vault's Duty Scene Rebuild): its id and name, the duty's zone, the duty's player start (the point put on
/// the GPose target, and the centre of the stage's radius), the minute of the day its sky reads at (null: the time isn't touched), what is
/// spawned: shared groups, plain models, standalone VFX, terrain plates, the floor switch and the lights, the duty's sky (null: the zone's
/// stays), how many pieces a lenient check dropped (<see cref="StageCatalog.Checked"/>), the plates' width (a plate is its position ± half of
/// it in X and Z; 0: the radius goes by the plate's position alone) and, for a generated scene, the layout's layers (null for a curated one).
/// </summary>
internal sealed record StageScene(string Id, string Name, uint Territory, Vector3 Start, int? Minute, StagePiece[] Groups, StagePiece[] Models,
    StageVfx[] Vfx, StagePiece[] Plates, StageFloor? Floor, StageLight[] Lights, StageEnv? Env = null, int Dropped = 0, float PlateSize = 0,
    StageLayer[]? Layers = null);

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
/// The stages, one data file each (<c>Resources/Data/Stages/*.json</c>, embedded as <c>InstantPose.Data.Stages.&lt;file&gt;</c>; the generator's
/// <c>exclude.json</c> beside them is embedded apart, <see cref="StageExcludes"/>), so a scene is added as data. Each file is checked whole: every path is a <c>bg/</c> or <c>bgcommon/</c> game path of its kind (a <c>chara/</c> model
/// spawned as a BG object crashed the game, 2026-12-14), keys are unique, the floor's group is one of the stage's groups, a group's timeline
/// slots are 0 to 15 and each listed once, numbers are finite, rotations not zero, a light a spot or a point light and the sky's weather 1 to
/// 255. A file that fails is left out with why. A generated scene is checked leniently (<see cref="Checked"/>): a piece whose path fails is
/// dropped and counted instead. No game access: the offline tests compile this file.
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

    /// <summary>
    /// One stage file, checked strictly (a curated file) or leniently (a generated one, <see cref="Checked"/>); <see cref="InvalidDataException"/>
    /// names the first thing wrong.
    /// </summary>
    public static StageScene Parse(string json, bool lenient = false)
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
        int? minute = Property(root, "minute") == null ? null
            : Number(root, "minute") is { } m and >= 0 and < 1440 ? (int)m : throw new InvalidDataException("minute must be 0 to 1439");
        var groups = Array(root, "groups").Select(element => Piece(element) with { Timelines = Timelines(element) }).ToArray();
        var models = Array(root, "models").Select(Piece).ToArray();
        var vfx = Array(root, "vfx").Select(element =>
        {
            var piece = Piece(element);
            var fade = Floats(element, "fade", 4);
            return new StageVfx(piece.Key, piece.Path, piece.Transform, fade);
        }).ToArray();
        // A plate is a path and a position, unturned at scale 1; its key, when not given, its place in the list.
        var plates = Array(root, "plates").Select((element, index) => new StagePiece(Property(element, "key") == null ? $"plate{index}" : Text(element, "key"),
            Text(element, "path"), new StageTransform(Vector(element, "position"), Quaternion.Identity, Vector3.One))).ToArray();
        StageFloor? floor = null;
        if (Property(root, "floor") is { ValueKind: JsonValueKind.Object } floorElement)
        {
            var group = Text(floorElement, "group");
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
        StageEnv? env = null;
        if (Property(root, "env") is { } envElement)
        {
            if (envElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("env must be an object");
            var path = Text(envElement, "path");
            if (!BackgroundPath(path, ".envb"))
                throw new InvalidDataException($"env: {path} isn't a bg/ or bgcommon/ .envb path");
            var weather = Number(envElement, "weather") is { } w and >= 1 and <= 255 ? (byte)w : throw new InvalidDataException("env: weather must be 1 to 255");
            env = new StageEnv(path, weather);
        }
        var plateSize = Property(root, "plateSize") == null ? 0f
            : Float(root, "plateSize") is var size and >= 0 ? size : throw new InvalidDataException("plateSize must be 0 or more metres");
        return Checked(new StageScene(id, name, territory, start, minute, groups, models, vfx, plates, floor, lights, env, PlateSize: plateSize), lenient);
    }

    /// <summary>
    /// The scene with every piece checked: its path a <c>bg/</c> or <c>bgcommon/</c> game path of its kind (groups <c>.sgb</c>, models and
    /// plates <c>.mdl</c>, VFX <c>.avfx</c>), its transform finite with a rotation not zero, its key unique, the floor's group one of the groups
    /// kept, each group's timeline slots 0 to 15, each once, named; each light a spot or a point light; the sky's file an <c>.envb</c> game path
    /// and its weather not 0. Strict (a curated file), the first thing wrong throws <see cref="InvalidDataException"/>. Lenient (a generated
    /// scene, the builder's entry point), a piece whose path or transform fails is dropped and counted in <see cref="StageScene.Dropped"/>, and
    /// a floor whose group was dropped goes with it; anything else still throws.
    /// </summary>
    public static StageScene Checked(StageScene scene, bool lenient)
    {
        var dropped = 0;
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool Kept(string key, string path, StageTransform transform, string extension)
        {
            var wrong = !BackgroundPath(path, extension) ? $"{key}: {path} isn't a bg/ or bgcommon/ {extension} path"
                : !Usable(transform) ? $"{key}: its transform isn't finite, or its rotation is zero"
                : null;
            if (wrong != null)
            {
                if (!lenient)
                    throw new InvalidDataException(wrong);
                dropped++;
                return false;
            }
            return keys.Add(key) ? true : throw new InvalidDataException($"the key {key} is used twice");
        }
        var groups = scene.Groups.Where(piece => Kept(piece.Key, piece.Path, piece.Transform, ".sgb")).ToArray();
        var models = scene.Models.Where(piece => Kept(piece.Key, piece.Path, piece.Transform, ".mdl")).ToArray();
        var vfx = scene.Vfx.Where(piece => Kept(piece.Key, piece.Path, piece.Transform, ".avfx")).ToArray();
        var plates = scene.Plates.Where(piece => Kept(piece.Key, piece.Path, piece.Transform, ".mdl")).ToArray();
        foreach (var light in scene.Lights)
            if (light.Shape is not ((uint)LightShapeId.SpotLight or (uint)LightShapeId.PointLight))
                throw new InvalidDataException($"{light.Label}: a stage light is a spot or a point light");
        if (scene.Env is { } env && (!BackgroundPath(env.Path, ".envb") || env.Weather == 0 && env.Likely == null || env.Likely?.Contains((byte)0) == true))
            throw new InvalidDataException($"env: {env.Path} isn't a bg/ or bgcommon/ .envb path with a weather 1 to 255");
        foreach (var group in groups)
        {
            var slots = new HashSet<uint>();
            foreach (var timeline in group.Timelines ?? [])
                if (timeline.Slot >= 16 || !slots.Add(timeline.Slot) || timeline.Name.Length == 0)
                    throw new InvalidDataException($"{group.Key}: timelines must be named slots 0 to 15, each once");
        }
        var floor = scene.Floor;
        if (floor != null && !groups.Any(piece => string.Equals(piece.Key, floor.Group, StringComparison.OrdinalIgnoreCase)))
        {
            if (!lenient || !scene.Groups.Any(piece => string.Equals(piece.Key, floor.Group, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException($"floor: {floor.Group} isn't one of the groups");
            floor = null;
        }
        return scene with { Groups = groups, Models = models, Vfx = vfx, Plates = plates, Floor = floor, Dropped = scene.Dropped + dropped };
    }

    /// <summary>Whether the path is a background game path: <c>bg/</c> or <c>bgcommon/</c>, nothing that climbs out, the given extension.</summary>
    public static bool BackgroundPath(string path, string extension) =>
        (path.StartsWith("bg/", StringComparison.Ordinal) || path.StartsWith("bgcommon/", StringComparison.Ordinal))
        && path.EndsWith(extension, StringComparison.Ordinal) && !path.Contains("..", StringComparison.Ordinal) && !path.Contains('\\');

    /// <summary>Whether the transform's numbers are all finite and its rotation isn't zero.</summary>
    private static bool Usable(StageTransform transform)
    {
        var (p, r, s) = (transform.Position, transform.Rotation, transform.Scale);
        return new[] { p.X, p.Y, p.Z, r.X, r.Y, r.Z, r.W, s.X, s.Y, s.Z }.All(float.IsFinite) && r.LengthSquared() > 1e-6f;
    }

    /// <summary>A piece's key, path and transform as written; its path and key are <see cref="Checked"/>'s.</summary>
    private static StagePiece Piece(JsonElement element) =>
        new(Text(element, "key"), Text(element, "path"), new StageTransform(Vector(element, "position"), Rotation(element), Vector(element, "scale")));

    /// <summary>A group's named timeline slots (<c>timelines</c>: <c>{ "slot", "name" }</c> each), null without; the slots are <see cref="Checked"/>'s.</summary>
    private static StageTimeline[]? Timelines(JsonElement element) => Property(element, "timelines") == null ? null
        : [.. Array(element, "timelines").Select(item => new StageTimeline(
            Number(item, "slot") is { } slot and >= 0 and < 16 ? (uint)slot : throw new InvalidDataException("timelines: slot must be 0 to 15"), Text(item, "name")))];

    /// <summary>A light: a spot (the default) or a point light (<c>shape</c>), whose cone, angular falloff and turn may be left out.</summary>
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
        var shape = Property(element, "shape") == null ? "spot" : Text(element, "shape");
        var point = shape switch
        {
            "spot" => false,
            "point" => true,
            _ => throw new InvalidDataException($"{label}: shape {shape} must be spot or point"),
        };
        var fresh = LightDefaults.For((uint)LightShapeId.PointLight)!.Value;
        float Cone(string name, float otherwise) => point && Property(element, name) == null ? otherwise : Float(element, name);
        return new StageLight(label, falloff, Float(element, "falloffFactor"), Vector(element, "color"), Float(element, "intensity"),
            Cone("spotAngle", fresh.SpotLightAngleDegrees), Cone("angularFalloff", fresh.AngularFalloffDegrees),
            Property(element, "specular") is { ValueKind: JsonValueKind.True }, Float(element, "range"), Vector(element, "position"),
            point && Property(element, "rotation") == null ? Quaternion.Identity : Rotation(element),
            point ? (uint)LightShapeId.PointLight : (uint)LightShapeId.SpotLight);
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
