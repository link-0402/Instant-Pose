using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace InstantPose.Game;

/// <summary>
/// The only game paths a studio set ever serves or spawns: new paths under <see cref="Prefix"/>, which no game file uses (the vault's World
/// Object Spawning, "Penumbra and new paths"). A spawned path must also be a model (<c>.mdl</c>): a BgObject is only ever made from the
/// plugin's own bg-format models (character-format models crashed the game as BgObjects, same note). No game access: the offline tests
/// compile this file.
/// </summary>
internal static class StudioPaths
{
    public const string Prefix = "bg/ffxiv/zzz_instantpose/studio/";

    private static readonly string[] Extensions = [".mdl", ".mtrl", ".tex"];

    /// <summary>
    /// Whether <paramref name="gamePath"/> is one of ours: under <see cref="Prefix"/>, lower case letters, digits, <c>_ - . /</c> only, no empty
    /// or dot segment, ending in <c>.mdl</c>, <c>.mtrl</c> or <c>.tex</c> (only <c>.mdl</c> with <paramref name="model"/>).
    /// </summary>
    public static bool IsOwn(string? gamePath, bool model = false)
    {
        if (gamePath is not { Length: > 0 and <= 255 } path || !path.StartsWith(Prefix, StringComparison.Ordinal))
            return false;
        foreach (var c in path)
            if (!(c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '-' or '.' or '/'))
                return false;
        if (path.Split('/').Any(segment => segment.Length == 0 || segment.Trim('.').Length == 0))
            return false;
        return model ? path.EndsWith(".mdl", StringComparison.Ordinal) : Extensions.Any(extension => path.EndsWith(extension, StringComparison.Ordinal));
    }

    /// <summary>Whether <paramref name="relative"/> is a file path that stays inside the folder it is relative to: not rooted, no drive, no <c>..</c> segment.</summary>
    public static bool IsInside(string? relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || relative.Contains(':') || Path.IsPathRooted(relative) || relative.StartsWith('/') || relative.StartsWith('\\'))
            return false;
        return relative.Split('/', '\\').All(segment => segment.Length > 0 && segment != "." && segment != "..");
    }
}

/// <summary>A light piece's emitter in the piece's own game space: where it sits, which way it shines (unit) and its beam's full angle in degrees.</summary>
internal sealed record StudioAnchor(Vector3 Position, Vector3 Direction, float BeamDegrees);

/// <summary>A piece: its name, the model game path of each variant (one unique path each), the variant used when a layout names none, and its light emitter.</summary>
internal sealed record StudioPiece(string Name, IReadOnlyDictionary<string, string> Variants, string DefaultVariant, StudioAnchor? Anchor);

/// <summary>A lit item's colour temperature in kelvin and its intensity relative to the layout's other lights.</summary>
internal sealed record StudioItemLight(float Kelvin, float Intensity);

/// <summary>A piece in a layout, in game space relative to the subject (at the origin, facing +Z): position, yaw about +Y in degrees, uniform scale, variant.</summary>
internal sealed record StudioItem(string Piece, Vector3 Position, float YawDegrees, float Scale, string Variant, StudioItemLight? Light);

internal sealed record StudioLayout(string Name, string Description, IReadOnlyList<StudioItem> Items)
{
    /// <summary>The room shell's pieces' name start (floor, walls, ceiling).</summary>
    public const string RoomPrefix = "ip_room_";

    /// <summary>Whether the layout builds a room, whose inside the zone's scenery can poke into.</summary>
    public bool HasRoom => Items.Any(item => item.Piece.StartsWith(RoomPrefix, StringComparison.Ordinal));
}

/// <summary>A choice shown as one combo ("Paper colour", "Lights"): the pieces it changes and the variants it offers.</summary>
internal sealed record StudioGroup(string Name, IReadOnlyList<string> Pieces, IReadOnlyList<string> Options);

/// <summary>
/// The built-in studio sets, <c>Resources/Studio/studio.json</c> (written by <c>tools/studio-set/make_catalog.py</c> from the exporter's
/// manifest and the layout generator's file, converted to game space there): the files served (game path to a path relative to
/// <c>Resources/Studio/files/</c>), the pieces, the variant groups and the layouts. <see cref="FilesFolder"/> is where the files are on disk
/// (null for a catalog parsed only); <see cref="Missing"/> the served files not found there. <see cref="Problems"/> lists what a parse or load
/// refused. No game access: the offline tests compile this file.
/// </summary>
internal sealed record StudioCatalog(IReadOnlyDictionary<string, string> Files, IReadOnlyDictionary<string, StudioPiece> Pieces, IReadOnlyList<StudioGroup> Groups,
    IReadOnlyList<StudioLayout> Layouts, IReadOnlyList<string> Problems, string? FilesFolder = null, IReadOnlyList<string>? Missing = null)
{
    public static readonly StudioCatalog Empty = new(new Dictionary<string, string>(), new Dictionary<string, StudioPiece>(), [], [], []);

    public StudioLayout? Find(string name) => Layouts.FirstOrDefault(layout => string.Equals(layout.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    public StudioGroup? Group(string name) => Groups.FirstOrDefault(group => string.Equals(group.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The files Penumbra serves: each game path to its full path on disk; empty without <see cref="FilesFolder"/>.</summary>
    public IReadOnlyDictionary<string, string> DiskFiles() => FilesFolder is not { } folder
        ? new Dictionary<string, string>()
        : Files.ToDictionary(pair => pair.Key, pair => Path.GetFullPath(Path.Combine(folder, pair.Value.Replace('/', Path.DirectorySeparatorChar))), StringComparer.Ordinal);
}

/// <summary>
/// The catalog's file: <c>{ "Version": 1, "Files": {gamePath: relative}, "Pieces": [...], "Groups": [...], "Layouts": [...] }</c>. A file entry
/// whose game path isn't ours (<see cref="StudioPaths.IsOwn"/>) or whose disk path leaves the files folder is refused; so is a piece with a
/// variant model that isn't ours or isn't served, a group naming an unknown piece, and a layout naming an unknown piece or variant (each with
/// why in <see cref="StudioCatalog.Problems"/>, the rest kept). No game access: the offline tests compile this file.
/// </summary>
internal static class StudioCatalogs
{
    public const int Version = 1;
    public const string FileName = "studio.json";
    public const string FilesFolderName = "files";
    public const int MaxItems = 128;

    /// <summary>How far from the subject, in metres, an item or a piece's emitter may be.</summary>
    public const float MaxReach = 100;

    /// <summary>The catalog in <paramref name="folder"/> (<c>Resources/Studio</c>): empty when the file is absent, empty with why when it doesn't read.</summary>
    public static StudioCatalog Load(string folder)
    {
        var path = Path.Combine(folder, FileName);
        try
        {
            if (!File.Exists(path))
                return StudioCatalog.Empty;
            var parsed = Parse(JsonNode.Parse(File.ReadAllBytes(path)));
            var files = Path.Combine(folder, FilesFolderName);
            var missing = parsed.Files.Where(pair => !File.Exists(Path.Combine(files, pair.Value.Replace('/', Path.DirectorySeparatorChar)))).Select(pair => pair.Key).ToList();
            return parsed with { FilesFolder = files, Missing = missing };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException or FormatException)
        {
            return StudioCatalog.Empty with { Problems = [$"The studio sets couldn't be read ({e.Message})."] };
        }
    }

    /// <summary>The catalog in <paramref name="root"/>; throws <see cref="JsonException"/> when it isn't a catalog of this version.</summary>
    public static StudioCatalog Parse(JsonNode? root)
    {
        if (root is not JsonObject file)
            throw new JsonException("the file isn't a JSON object");
        if (file["Version"] is not JsonValue version || !version.TryGetValue<int>(out var number) || number != Version)
            throw new JsonException($"it isn't a version {Version} studio catalog");
        var problems = new List<string>();
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        if (file["Files"] is JsonObject served)
            foreach (var (gamePath, value) in served)
            {
                var relative = value is JsonValue text && text.TryGetValue<string>(out var s) ? s : null;
                if (!StudioPaths.IsOwn(gamePath))
                    problems.Add($"File {gamePath} isn't a studio path.");
                else if (!StudioPaths.IsInside(relative))
                    problems.Add($"File {gamePath} points outside the studio folder.");
                else
                    files[gamePath] = relative!.Replace('\\', '/');
            }
        var pieces = new Dictionary<string, StudioPiece>(StringComparer.Ordinal);
        foreach (var node in Array(file, "Pieces"))
            if (ReadPiece(node, files, out var why) is { } piece && !pieces.ContainsKey(piece.Name))
                pieces[piece.Name] = piece;
            else
                problems.Add(why ?? "A piece is listed twice.");
        var groups = new List<StudioGroup>();
        foreach (var node in Array(file, "Groups"))
            if (ReadGroup(node, pieces, out var why) is { } group && groups.All(other => !string.Equals(other.Name, group.Name, StringComparison.OrdinalIgnoreCase)))
                groups.Add(group);
            else
                problems.Add(why ?? "A group is listed twice.");
        var layouts = new List<StudioLayout>();
        foreach (var node in Array(file, "Layouts"))
            if (ReadLayout(node, pieces, out var why) is { } layout && layouts.All(other => !string.Equals(other.Name, layout.Name, StringComparison.OrdinalIgnoreCase)))
                layouts.Add(layout);
            else
                problems.Add(why ?? "A layout is listed twice.");
        return new StudioCatalog(files, pieces, groups, layouts, problems);
    }

    private static IEnumerable<JsonNode?> Array(JsonObject file, string name) => file[name] as JsonArray ?? [];

    private static StudioPiece? ReadPiece(JsonNode? node, Dictionary<string, string> files, out string? problem)
    {
        problem = null;
        if (node is not JsonObject piece || Text(piece, "Name") is not { } name)
            return Refuse<StudioPiece>("A piece has no name.", out problem);
        if (piece["Variants"] is not JsonObject list || list.Count == 0)
            return Refuse<StudioPiece>($"Piece {name} has no variants.", out problem);
        var variants = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (variant, value) in list)
        {
            var path = value is JsonValue text && text.TryGetValue<string>(out var s) ? s : null;
            if (!StudioPaths.IsOwn(path, model: true))
                return Refuse<StudioPiece>($"Piece {name}, variant {variant}: {path} isn't a studio model path.", out problem);
            if (!files.ContainsKey(path!))
                return Refuse<StudioPiece>($"Piece {name}, variant {variant}: {path} isn't in the files.", out problem);
            variants[variant] = path!;
        }
        var fallback = Text(piece, "Default") ?? variants.Keys.First();
        if (!variants.ContainsKey(fallback))
            return Refuse<StudioPiece>($"Piece {name}: its default variant {fallback} isn't one of its variants.", out problem);
        StudioAnchor? anchor = null;
        if (piece["Anchor"] is JsonObject emitter)
        {
            var position = Vector(emitter, "Position");
            var direction = Vector(emitter, "Direction");
            if (position is not { } at || !(at.Length() <= MaxReach) || direction is not { } aim || !(aim.LengthSquared() > 1e-8f) || !float.IsFinite(aim.LengthSquared()))
                return Refuse<StudioPiece>($"Piece {name}: its light anchor isn't a position and a direction.", out problem);
            anchor = new StudioAnchor(at, Vector3.Normalize(aim), Number(emitter, "BeamDegrees") is { } beam && beam > 0 && beam < 180 ? beam : 90);
        }
        return new StudioPiece(name, variants, fallback, anchor);
    }

    private static StudioGroup? ReadGroup(JsonNode? node, Dictionary<string, StudioPiece> pieces, out string? problem)
    {
        problem = null;
        if (node is not JsonObject group || Text(group, "Name") is not { } name)
            return Refuse<StudioGroup>("A variant group has no name.", out problem);
        var members = Texts(group, "Pieces");
        if (members.Count == 0)
            return Refuse<StudioGroup>($"Group {name} has no pieces.", out problem);
        if (members.FirstOrDefault(piece => !pieces.ContainsKey(piece)) is { } unknown)
            return Refuse<StudioGroup>($"Group {name}: piece {unknown} isn't in the catalog.", out problem);
        // Only the options a piece of the group has: an option no piece has would change nothing.
        var options = Texts(group, "Options").Where(option => members.Any(piece => pieces[piece].Variants.ContainsKey(option))).Distinct(StringComparer.Ordinal).ToList();
        if (options.Count < 2)
            return Refuse<StudioGroup>($"Group {name} offers fewer than two variants its pieces have.", out problem);
        return new StudioGroup(name, members, options);
    }

    private static StudioLayout? ReadLayout(JsonNode? node, Dictionary<string, StudioPiece> pieces, out string? problem)
    {
        problem = null;
        if (node is not JsonObject layout || Text(layout, "Name") is not { } name)
            return Refuse<StudioLayout>("A layout has no name.", out problem);
        var items = new List<StudioItem>();
        foreach (var entry in layout["Items"] as JsonArray ?? [])
        {
            if (entry is not JsonObject item || Text(item, "Piece") is not { } piece)
                return Refuse<StudioLayout>($"Layout {name}: an item names no piece.", out problem);
            if (!pieces.TryGetValue(piece, out var known))
                return Refuse<StudioLayout>($"Layout {name}: piece {piece} isn't in the catalog.", out problem);
            var variant = Text(item, "Variant") ?? known.DefaultVariant;
            if (!known.Variants.ContainsKey(variant))
                return Refuse<StudioLayout>($"Layout {name}: piece {piece} has no variant {variant}.", out problem);
            var position = Vector(item, "Position");
            var yaw = Number(item, "YawDegrees") ?? 0;
            var scale = Number(item, "Scale") ?? 1;
            if (position is not { } at || !(at.Length() <= MaxReach) || !float.IsFinite(yaw) || !(scale > 0.01f && scale < 100))
                return Refuse<StudioLayout>($"Layout {name}: piece {piece} has no valid position, yaw or scale.", out problem);
            StudioItemLight? light = null;
            if (item["Light"] is JsonObject lit)
            {
                var kelvin = Number(lit, "Kelvin") ?? StudioMath.DaylightKelvin;
                var intensity = Number(lit, "Intensity") ?? 1;
                light = new StudioItemLight(Math.Clamp(kelvin, 1000, 40000), float.IsFinite(intensity) && intensity >= 0 ? intensity : 1);
            }
            items.Add(new StudioItem(piece, at, yaw, scale, variant, light));
        }
        if (items.Count == 0 || items.Count > MaxItems)
            return Refuse<StudioLayout>(items.Count == 0 ? $"Layout {name} has no items." : $"Layout {name} has more than {MaxItems} items.", out problem);
        return new StudioLayout(name, Text(layout, "Description") ?? string.Empty, items);
    }

    private static T? Refuse<T>(string why, out string? problem) where T : class
    {
        problem = why;
        return null;
    }

    private static string? Text(JsonObject node, string name) =>
        node[name] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;

    private static List<string> Texts(JsonObject node, string name) =>
        [.. (node[name] as JsonArray ?? []).Select(item => item is JsonValue value && value.TryGetValue<string>(out var text) ? text.Trim() : string.Empty).Where(text => text.Length > 0)];

    private static float? Number(JsonObject node, string name) => Number(node[name]);

    /// <summary>A finite number: a parsed file's any number, or one a <see cref="JsonNode"/> was built from (an int stays an int there).</summary>
    private static float? Number(JsonNode? node)
    {
        if (node is not JsonValue value)
            return null;
        double number;
        if (value.TryGetValue<double>(out var d))
            number = d;
        else if (value.TryGetValue<int>(out var i))
            number = i;
        else if (value.TryGetValue<float>(out var f))
            number = f;
        else if (value.TryGetValue<long>(out var l))
            number = l;
        else
            return null;
        // A double past float's range would turn Infinity in the cast: checked after it.
        var single = (float)number;
        return float.IsFinite(single) ? single : null;
    }

    private static Vector3? Vector(JsonObject node, string name)
    {
        if (node[name] is not JsonArray { Count: 3 } list)
            return null;
        var values = list.Select(Number).ToArray();
        return values.All(value => value != null) ? new Vector3(values[0]!.Value, values[1]!.Value, values[2]!.Value) : null;
    }
}

/// <summary>Where a piece goes in the world: position, rotation and scale.</summary>
internal readonly record struct StudioPlacement(Vector3 Position, Quaternion Rotation, Vector3 Scale);

/// <summary>
/// The studio sets' maths, game space only. A layout's frame is the subject: its grounded spot and its yaw (radians about +Y, 0 facing +Z, the
/// game object's, <see cref="ScenePlacement.Turn"/>). The catalog is already in that frame: <c>make_catalog.py</c> converts the generator's
/// Blender space (metres, Z up, subject facing -Y) with game = Blender (x, z, -y), the exporter's axes. That map is a proper rotation taking
/// Blender +Z to game +Y, so a Blender yaw about +Z is the same yaw, same sign, about game +Y; <see cref="FromBlender"/> mirrors the script's
/// conversion for the tests. No game access: the offline tests compile this file.
/// </summary>
internal static class StudioMath
{
    /// <summary>The colour temperature a light with none gets.</summary>
    public const float DaylightKelvin = 5600;

    /// <summary>A Blender point in game space, as <c>make_catalog.py</c> converts it.</summary>
    public static Vector3 FromBlender(Vector3 blender) => new(blender.X, blender.Z, -blender.Y);

    public static float Radians(float degrees) => degrees * MathF.PI / 180;

    /// <summary>The item placed by the subject's grounded spot and yaw: its position turned and added, its yaw added to the subject's, its scale.</summary>
    public static StudioPlacement Place(StudioItem item, Vector3 subject, float subjectYaw) => new(
        subject + Vector3.Transform(item.Position, ScenePlacement.Turn(subjectYaw)),
        Quaternion.Normalize(ScenePlacement.Turn(subjectYaw + Radians(item.YawDegrees))),
        new Vector3(item.Scale));

    /// <summary>The piece's emitter in the world for the placed piece: position and unit direction.</summary>
    public static (Vector3 Position, Vector3 Direction) PlaceAnchor(StudioAnchor anchor, StudioPlacement placed) => (
        placed.Position + Vector3.Transform(anchor.Position * placed.Scale, placed.Rotation),
        Vector3.Normalize(Vector3.Transform(anchor.Direction, placed.Rotation)));

    /// <summary>The rotation that turns a light's shining axis (<see cref="LightAim.Forward"/>, +Z) onto <paramref name="direction"/>, with no roll.</summary>
    public static Quaternion Aim(Vector3 direction)
    {
        var d = Vector3.Normalize(direction);
        return Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(MathF.Atan2(d.X, d.Z), -MathF.Asin(Math.Clamp(d.Y, -1f, 1f)), 0));
    }

    /// <summary>
    /// A colour temperature as a colour, brightest channel 1 (Tanner Helland's fit of the black-body colours, 1000 K to 40000 K): warm below
    /// 6600 K, white about there, blue above.
    /// </summary>
    public static Vector3 KelvinColor(float kelvin)
    {
        var t = Math.Clamp(kelvin, 1000f, 40000f) / 100f;
        float r, g, b;
        if (t <= 66)
        {
            r = 255;
            g = 99.4708025861f * MathF.Log(t) - 161.1195681661f;
            b = t <= 19 ? 0 : 138.5177312231f * MathF.Log(t - 10) - 305.0447927307f;
        }
        else
        {
            r = 329.698727446f * MathF.Pow(t - 60, -0.1332047592f);
            g = 288.1221695283f * MathF.Pow(t - 60, -0.0755148492f);
            b = 255;
        }
        var colour = Vector3.Clamp(new Vector3(r, g, b) / 255f, Vector3.Zero, Vector3.One);
        var top = MathF.Max(colour.X, MathF.Max(colour.Y, colour.Z));
        return top > 0 ? colour / top : Vector3.One;
    }

    /// <summary>
    /// The spot light for a placed emitter: a new spot light's values (<see cref="LightDefaults.For"/>) at the emitter, shining along it, its
    /// colour the temperature at the new light's level, its intensity the item's, and a cone of half the beam (a guess, to be tuned in game).
    /// </summary>
    public static LightValues Light((Vector3 Position, Vector3 Direction) emitter, float beamDegrees, StudioItemLight? light)
    {
        var values = LightDefaults.For((uint)LightShapeId.SpotLight)!.Value;
        return values with
        {
            Position = emitter.Position,
            Rotation = Aim(emitter.Direction),
            Color = KelvinColor(light?.Kelvin ?? DaylightKelvin) * values.Color.X,
            Intensity = light?.Intensity ?? 1,
            SpotLightAngleDegrees = Math.Clamp(beamDegrees / 2, 5, 85),
        };
    }

    /// <summary>A variant or option id as the UI shows it: <c>mid_grey</c> as "Mid grey".</summary>
    public static string Label(string id)
    {
        var text = id.Replace('_', ' ').Trim();
        return text.Length == 0 ? id : char.ToUpperInvariant(text[0]) + text[1..];
    }

    /// <summary>
    /// The variant the item shows with <paramref name="choices"/> (group name to option): the first group holding its piece whose choice the
    /// piece has, else the layout's own.
    /// </summary>
    public static string Variant(StudioCatalog catalog, StudioItem item, IReadOnlyDictionary<string, string> choices)
    {
        var piece = catalog.Pieces[item.Piece];
        foreach (var group in catalog.Groups)
            if (group.Pieces.Contains(item.Piece) && choices.TryGetValue(group.Name, out var option) && piece.Variants.ContainsKey(option))
                return option;
        return item.Variant;
    }

    /// <summary>
    /// The group's choice a placed layout starts with: the variant its items of the group show (null, each its own, when they differ), else
    /// the group's default (its first piece's default that it offers, else its first option).
    /// </summary>
    public static string? LayoutChoice(StudioCatalog catalog, StudioLayout layout, StudioGroup group)
    {
        var shown = layout.Items.Where(item => group.Pieces.Contains(item.Piece) && group.Options.Contains(item.Variant)).Select(item => item.Variant).Distinct().ToList();
        if (shown.Count > 0)
            return shown.Count == 1 ? shown[0] : null;
        return group.Pieces.Select(piece => catalog.Pieces[piece].DefaultVariant).FirstOrDefault(group.Options.Contains) ?? group.Options[0];
    }

    /// <summary>
    /// A matching light's label: "Studio light: " and its piece's name without <c>ip_</c> and underscores, numbered when the layout holds the
    /// piece more than once (by its place among them, so it stays the same whatever else is lit).
    /// </summary>
    public static string LightLabel(StudioLayout layout, int item)
    {
        var piece = layout.Items[item].Piece;
        var name = (piece.StartsWith("ip_", StringComparison.Ordinal) ? piece[3..] : piece).Replace('_', ' ');
        var same = layout.Items.Count(other => other.Piece == piece);
        return same > 1 ? $"Studio light: {name} {layout.Items.Take(item + 1).Count(other => other.Piece == piece)}" : $"Studio light: {name}";
    }
}

/// <summary>What the game holds for a spawned piece now: whether it is alive (guarded), its model's load state (7 loaded) and its draw state (3 drawn, 4 failed).</summary>
internal readonly record struct StudioObjectRead(bool Alive, byte ModelLoadState, byte DrawState, Vector3 Position);

/// <summary>
/// The game and Penumbra calls a studio set makes (<c>StudioSetGame</c>). Every object call but <see cref="Create"/> first checks the address is
/// a piece this game made that the world still holds unchanged, and does nothing when it isn't. Framework thread only.
/// </summary>
internal interface IStudioGame
{
    bool InGPose { get; }

    /// <summary>The game is shutting down: its scene goes with it, so no piece is touched.</summary>
    bool Unloading { get; }

    /// <summary>Why the files can't be served now (Penumbra missing, not answering, or switched off in Settings), or null.</summary>
    string? PenumbraProblem { get; }

    /// <summary>Penumbra's Base (Default) collection, the only one <c>bg/</c> paths resolve through; <see cref="Guid.Empty"/> when set to None, null when it can't be read.</summary>
    Guid? DefaultCollection();

    /// <summary>Whether Penumbra started again since the last ask (its temporary mods went with it); asking clears it.</summary>
    bool TakeRestarted();

    /// <summary>Serves the files (game path to disk path) from a temporary mod on the collection, replacing ours there; why not, or null.</summary>
    string? AddFiles(Guid collection, IReadOnlyDictionary<string, string> files);

    /// <summary>Takes our temporary mod off the collection (nothing when it isn't there, or the collection is gone); why Penumbra refused, or null.</summary>
    string? RemoveFiles(Guid collection);

    /// <summary>Makes a BgObject of our model at the placement (refused for any other path); its address, or 0 with why.</summary>
    (nint Address, string? Problem) Create(string gamePath, StudioPlacement placement);

    /// <summary>Whether the address is a piece this game made that the world still holds, its virtual table and model handle unchanged.</summary>
    bool Alive(nint address);

    /// <summary>Takes the piece out of the world and frees it when alive (checked against the world as it is now); else it is only forgotten.</summary>
    void Destroy(nint address);

    /// <summary>Forgets a piece gone by itself, with no game call.</summary>
    void Forget(nint address);

    StudioObjectRead Read(nint address);
}

/// <summary>
/// The lights a studio set makes, through the light list (<see cref="LightList.Load"/>, <see cref="LightList.Delete"/>), each marked as the
/// set's (<see cref="LightView.Studio"/>), so no scene, autosave, lighting setup or light preset takes it.
/// </summary>
internal interface IStudioLights
{
    /// <summary>Makes the light; its id, or null with why.</summary>
    (int? Id, string? Problem) Make(LightValues values, string label);

    /// <summary>Whether the light list still holds it (a scene load or the user may have deleted it).</summary>
    bool Exists(int id);

    /// <summary>Deletes the light when it still exists.</summary>
    void Delete(int id);
}

/// <summary>A placed piece as the list and the Bridge show it: the layout's item index, piece, variant, game path, placement and address (an identity key only).</summary>
internal sealed record StudioPieceView(int Item, string Piece, string Variant, string Path, StudioPlacement Placement, nint Address);

/// <summary>
/// Studio sets: a built-in layout of the plugin's own bg-format models placed around your GPose character as world objects (BgObjects, the
/// vault's World Object Spawning), one set at a time. Placing serves the catalog's files from a Penumbra temporary mod on the Base (Default)
/// collection, the only one <c>bg/</c> paths resolve through (new paths only; nothing the game ships is replaced), then makes each item at the
/// subject's grounded spot and yaw. A variant choice ("Paper colour", "Lights") makes the pieces it changes again at the new variant's path.
/// The matching lights belong to the set: with "Matching lights" on, each piece with an emitter that shows lit (<see cref="LitVariant"/>, or
/// one with no such variant) has a spot light there, made and deleted as the piece's variant changes, and deleted with the piece. Only pieces
/// in this list are touched, each only while the game still holds it unchanged; one gone by itself is forgotten (its light deleted), and a
/// light deleted from outside (a scene load, the user) is forgotten, made again only by the next change that wants it, and Matching lights goes
/// off with the last one. Remove (and Place again) destroys every piece first, then its lights, then takes the mod off. While placed, every <see cref="CheckSeconds"/> the Base collection is
/// read again: the mod moves to a new Base collection and is added again after Penumbra restarts. Everything goes when GPose ends (also on the
/// first step outside GPose), on a zone change and logout (the guard decides which pieces are still ours to destroy), and on unload, but for a
/// game shutting down, when the pieces and lights are only forgotten. No game access: the offline tests compile this file. Framework thread only.
/// </summary>
internal sealed class StudioSets(IStudioGame game, IStudioLights lights, Func<(Vector3 Position, float Yaw)?> subject, Action<string>? warn = null)
{
    /// <summary>The temporary mod's name in Penumbra.</summary>
    public const string ModTag = "InstantPose.Studio";

    /// <summary>How often, while placed, the pieces and the Base collection are checked.</summary>
    public const double CheckSeconds = 1;

    /// <summary>The variant of a piece with an emitter that shows it lit (the exporter's; its base model is "unlit").</summary>
    public const string LitVariant = "lit";

    public const string NotInGPose = "Enter GPose to place a studio set.";
    public const string NoSets = "No studio sets installed.";
    public const string NoSubject = "Your character isn't loaded yet.";
    public const string FilesMissing = "Some studio files are missing. Reinstall the plugin.";
    public const string NoBase = "Couldn't read Penumbra's Base collection.";
    public const string BaseNone = "Penumbra's Base collection is set to None. Assign one in Penumbra to use studio sets.";

    private readonly List<Placed> placed = [];
    private readonly Dictionary<string, string> choices = new(StringComparer.OrdinalIgnoreCase);
    private double sinceCheck;
    private string? removeRefused;

    private sealed class Placed(int item, StudioItem source, StudioPlacement placement, string variant, string path, nint address)
    {
        public readonly int Item = item;
        public readonly StudioItem Source = source;
        public readonly StudioPlacement Placement = placement;
        public string Variant = variant;
        public string Path = path;
        public nint Address = address;

        /// <summary>Its matching light's id, or null.</summary>
        public int? Light;
    }

    public StudioCatalog Catalog { get; private set; } = StudioCatalog.Empty;

    /// <summary>The layout placed, or null.</summary>
    public StudioLayout? Layout { get; private set; }

    /// <summary>The world place and yaw (radians) the layout was placed around, or null when none is placed.</summary>
    public (Vector3 Position, float Yaw)? Origin { get; private set; }

    /// <summary>The collection holding our temporary mod, or null when none does.</summary>
    public Guid? ModCollection { get; private set; }

    /// <summary>Whether a spot light is made at each lit piece's emitter.</summary>
    public bool MatchingLights { get; private set; }

    public IReadOnlyList<StudioPieceView> Pieces => [.. placed.Select(piece => new StudioPieceView(piece.Item, piece.Source.Piece, piece.Variant, piece.Path, piece.Placement, piece.Address))];

    /// <summary>The matching lights' ids, in the pieces' order.</summary>
    public IReadOnlyList<int> Lights => [.. placed.Where(piece => piece.Light != null).Select(piece => piece.Light!.Value)];

    /// <summary>The group's choice, or null for the layout's own variants.</summary>
    public string? Choice(string group) => choices.GetValueOrDefault(group);

    /// <summary>Takes a catalog (at load and by the Bridge); a set placed from the old one is removed first.</summary>
    public void Use(StudioCatalog catalog)
    {
        if (Layout != null || placed.Count > 0 || ModCollection != null)
            Clear("the catalog changed");
        Catalog = catalog;
        choices.Clear();
    }

    /// <summary>Why nothing can be placed now (not in GPose, no sets, files missing, Penumbra), or null.</summary>
    public string? Refusal()
    {
        if (!game.InGPose)
            return NotInGPose;
        if (Catalog.Layouts.Count == 0)
            return NoSets;
        if (Catalog.Missing is { Count: > 0 })
            return FilesMissing;
        return game.PenumbraProblem;
    }

    /// <summary>
    /// Places the layout around your GPose character, or at <paramref name="at"/> (GPose Together's controller's place), removing a set placed
    /// before; each variant group's choice is reset to the layout's own (<see cref="StudioMath.LayoutChoice"/>) once the files are served. Whether
    /// it was placed, and why not or a note (pieces or lights that failed); a refusal leaves a set placed before as it was, unless the files
    /// couldn't be served after it was removed (the choices kept then).
    /// </summary>
    public (bool Placed, string? Problem) Place(string name, (Vector3 Position, float Yaw)? at = null)
    {
        if (Refusal() is { } why)
            return (false, why);
        if (Catalog.Find(name) is not { } layout)
            return (false, $"There is no studio set named {name}.");
        if ((at ?? subject()) is not { } frame)
            return (false, NoSubject);
        Clear("placed again");
        if (ServeFiles() is { } refused)
            return (false, refused);
        Layout = layout;
        Origin = frame;
        // Each group starts at the layout's own choice (Low-key's black paper), not one made for another set.
        choices.Clear();
        foreach (var group in Catalog.Groups)
            if (StudioMath.LayoutChoice(Catalog, layout, group) is { } option)
                choices[group.Name] = option;
        var failed = 0;
        for (var index = 0; index < layout.Items.Count; index++)
        {
            var item = layout.Items[index];
            var placement = StudioMath.Place(item, frame.Position, frame.Yaw);
            var variant = StudioMath.Variant(Catalog, item, choices);
            var path = Catalog.Pieces[item.Piece].Variants[variant];
            if (Make(path, placement, out _) is { } address)
                placed.Add(new Placed(index, item, placement, variant, path, address));
            else
                failed++;
        }
        if (placed.Count == 0)
        {
            Clear("nothing was placed");
            return (false, "Couldn't place the studio set.");
        }
        var lit = SyncLights();
        return (true, failed > 0 ? $"{failed} of {layout.Items.Count} pieces couldn't be placed." : lit);
    }

    /// <summary>
    /// Sets the group's choice (null for the layout's own variants); the pieces placed whose variant it changes are made again at the new
    /// variant's path, where they were, and their matching lights follow (a lit piece has one, an unlit one none). Why not, or null.
    /// </summary>
    public string? SetChoice(string groupName, string? option)
    {
        if (Catalog.Group(groupName) is not { } group)
            return $"There is no variant group named {groupName}.";
        if (option != null && !group.Options.Contains(option, StringComparer.Ordinal))
            return $"{group.Name} has no option {option}.";
        if (option == null)
            choices.Remove(group.Name);
        else
            choices[group.Name] = option;
        if (placed.Count == 0)
            return null;
        if (!game.InGPose)
            return NotInGPose;
        var changes = placed.Where(piece => StudioMath.Variant(Catalog, piece.Source, choices) != piece.Variant).ToList();
        if (changes.Count == 0)
            return null;
        if (game.PenumbraProblem is { } penumbra)
            return penumbra;
        if (ServeFiles() is { } refused)
            return refused;
        var failed = 0;
        foreach (var piece in changes)
        {
            var variant = StudioMath.Variant(Catalog, piece.Source, choices);
            var path = Catalog.Pieces[piece.Source.Piece].Variants[variant];
            Destroy(piece.Address);
            if (Make(path, piece.Placement, out _) is { } address)
            {
                piece.Address = address;
                piece.Variant = variant;
                piece.Path = path;
            }
            else
            {
                // The piece goes, its light with it.
                placed.Remove(piece);
                DeleteLight(piece);
                failed++;
            }
        }
        var lit = SyncLights();
        return failed > 0 ? $"{failed} {(failed == 1 ? "piece" : "pieces")} couldn't be changed and were removed." : lit;
    }

    /// <summary>Switches the matching lights: made at once for the lit pieces of a placed set, or deleted. Why not, or null.</summary>
    public string? SetMatchingLights(bool on)
    {
        if (MatchingLights == on)
            return null;
        MatchingLights = on;
        return SyncLights();
    }

    /// <summary>
    /// After every light was destroyed from outside (a scene load's exit, <c>PoseSession.RestoreSceneParts</c>): the set's light ids are
    /// dropped and Matching lights turned off, so the set says what is there; the pieces stay.
    /// </summary>
    public void LightsGone()
    {
        foreach (var piece in placed)
            piece.Light = null;
        MatchingLights = false;
    }

    /// <summary>
    /// Removes the set: every piece destroyed (each only while the game still holds it unchanged), its lights deleted, then the temporary mod
    /// taken off. While the game shuts down the pieces and lights are only forgotten (the light list isn't exited then either). How many pieces
    /// there were.
    /// </summary>
    public int Clear(string reason)
    {
        var count = placed.Count;
        if (count > 0 && game.Unloading)
        {
            placed.Clear();
            warn?.Invoke($"The game is shutting down: {count} studio {(count == 1 ? "piece was" : "pieces were")} and their lights left to it ({reason}).");
        }
        var made = placed.Where(piece => piece.Light != null).ToList();
        while (placed.Count > 0)
        {
            var piece = placed[^1];
            placed.RemoveAt(placed.Count - 1);
            Destroy(piece.Address);
        }
        foreach (var piece in made)
            DeleteLight(piece);
        Layout = null;
        Origin = null;
        sinceCheck = 0;
        if (ModCollection is { } collection)
        {
            ModCollection = null;
            RemoveFiles(collection, reason);
        }
        return count;
    }

    /// <summary>
    /// Each frame. Out of GPose, removes a set left (GPose's end may have missed it). In GPose while placed, every <see cref="CheckSeconds"/>:
    /// pieces gone by themselves are forgotten (their lights deleted), lights deleted from outside are forgotten (Matching lights off once none is
    /// left), and the files are served again when the Base collection changed or Penumbra restarted.
    /// </summary>
    public void Step(double seconds)
    {
        if (Layout == null && placed.Count == 0 && ModCollection == null)
            return;
        if (!game.InGPose)
        {
            Clear("out of GPose");
            return;
        }
        sinceCheck += seconds;
        if (sinceCheck < CheckSeconds)
            return;
        sinceCheck = 0;
        var deleted = false;
        for (var i = placed.Count - 1; i >= 0; i--)
        {
            var piece = placed[i];
            if (piece.Light is { } id && !lights.Exists(id))
            {
                piece.Light = null;
                deleted = true;
            }
            if (game.Alive(piece.Address))
                continue;
            warn?.Invoke($"Studio piece {piece.Source.Piece} went by itself.");
            placed.RemoveAt(i);
            game.Forget(piece.Address);
            DeleteLight(piece);
        }
        // Only for a light that was there: on with every lamp unlit there is none either.
        if (deleted && placed.All(piece => piece.Light == null))
            MatchingLights = false;
        // A restart seen while Penumbra doesn't answer (or is switched off) stays marked until the files can be served again.
        if (game.PenumbraProblem != null)
            return;
        var restarted = game.TakeRestarted();
        var now = game.DefaultCollection();
        if (now != null && now != Guid.Empty && (restarted || now != ModCollection) && ServeFiles() is { } refused)
            warn?.Invoke($"The studio files couldn't be served again: {refused}");
    }

    /// <summary>
    /// Reads the Base collection and adds our temporary mod there (again: a place, a respawn or a check that found it moved or gone), then takes
    /// it off a Base collection it was on before. Why not, or null.
    /// </summary>
    private string? ServeFiles()
    {
        if (game.DefaultCollection() is not { } collection)
            return NoBase;
        if (collection == Guid.Empty)
            return BaseNone;
        if (game.AddFiles(collection, Catalog.DiskFiles()) is { } refused)
            return refused;
        if (ModCollection is { } old && old != collection)
            RemoveFiles(old, "the Base collection changed");
        ModCollection = collection;
        return null;
    }

    /// <summary>Takes the mod off the collection; a refusal is warned of once until one is taken (or refused for another reason).</summary>
    private void RemoveFiles(Guid collection, string reason)
    {
        string? refused;
        try
        {
            refused = game.RemoveFiles(collection);
        }
        catch (Exception e)
        {
            refused = e.Message;
        }
        if (refused != null && refused != removeRefused)
            warn?.Invoke($"The studio files' temporary mod couldn't be removed ({reason}): {refused}");
        removeRefused = refused;
    }

    private nint? Make(string path, StudioPlacement placement, out string? problem)
    {
        try
        {
            var (address, why) = game.Create(path, placement);
            problem = why;
            if (address != 0)
                return address;
        }
        catch (Exception e)
        {
            problem = e.Message;
        }
        warn?.Invoke($"Studio piece {path} couldn't be made: {problem}");
        return null;
    }

    private void Destroy(nint address)
    {
        try
        {
            game.Destroy(address);
        }
        catch (Exception e)
        {
            warn?.Invoke($"A studio piece's destroy failed: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>Whether the piece shows lit: it has an emitter, and shows <see cref="LitVariant"/> or has no such variant.</summary>
    private bool Lit(Placed piece) =>
        Catalog.Pieces[piece.Source.Piece] is { Anchor: not null } found && (piece.Variant == LitVariant || !found.Variants.ContainsKey(LitVariant));

    /// <summary>
    /// Each placed piece's light made or deleted to match: one at its emitter while Matching lights is on and the piece shows lit, none
    /// otherwise; a light already there stays as it is. The first light's problem, or null.
    /// </summary>
    private string? SyncLights()
    {
        string? first = null;
        foreach (var piece in placed)
        {
            var wanted = MatchingLights && Lit(piece);
            if (!wanted)
            {
                DeleteLight(piece);
                continue;
            }
            if (piece.Light != null)
                continue;
            var anchor = Catalog.Pieces[piece.Source.Piece].Anchor!;
            var values = StudioMath.Light(StudioMath.PlaceAnchor(anchor, piece.Placement), anchor.BeamDegrees, piece.Source.Light);
            var (id, problem) = lights.Make(values, Layout is { } layout ? StudioMath.LightLabel(layout, piece.Item) : "Studio light");
            piece.Light = id;
            first ??= problem;
        }
        return first;
    }

    private void DeleteLight(Placed piece)
    {
        if (piece.Light is not { } id)
            return;
        piece.Light = null;
        try
        {
            lights.Delete(id);
        }
        catch (Exception e)
        {
            warn?.Invoke($"A studio light's delete failed: {e.GetType().Name}: {e.Message}");
        }
    }
}
