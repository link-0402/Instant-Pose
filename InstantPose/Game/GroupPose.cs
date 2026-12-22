using System.Globalization;
using System.Numerics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>
/// One person of a group pose: the pose as a <c>.pose</c> holds it (its race, sex and body type too, a hint only), the face expression weights,
/// the rest poses it was made on (<see cref="Skeleton.Rests"/>, as a scene keeps them; null for unknown), and where the person stands in the
/// first person's frame: the grounded spot and the whole rotation, so a tilted actor comes back tilted.
/// </summary>
internal sealed record GroupPerson(PoseFile Pose, ExpressionWeights? Expressions, IReadOnlyDictionary<int, string>? Rests, Vector3 Spot, Quaternion Turn);

/// <summary>A duo or group pose: its people, the first one the centre, and an optional thumbnail (a PNG or JPEG in base64).</summary>
internal sealed record GroupPose(IReadOnlyList<GroupPerson> People, string? Image = null);

/// <summary>A group pose file read, or why it was refused.</summary>
internal sealed record GroupPoseRead(GroupPose? Group, string? Problem);

/// <summary>Where an actor shows now: its drawn transform (its override's, else the game's) and its draw offset, Simple Heels' lift.</summary>
internal readonly record struct GroupStand(ActorTransform Drawn, Vector3 DrawOffset);

/// <summary>
/// Places in a group pose, relative to the first person's grounded spot and yaw (<see cref="ScenePlacement"/>). The yaw is the drawn rotation's
/// own turn about Y, not the game object's, which an override of Instant Pose's leaves behind. No game access: the offline tests compile this file.
/// </summary>
internal static class GroupPlaces
{
    /// <summary>
    /// How far the rotation turns about Y, its tilt left out. A turn about Y put before the rotation adds to it exactly, whatever the tilt, so a
    /// tilted first person still gives one frame at the save and the load.
    /// </summary>
    public static float Yaw(Quaternion turn) =>
        MathF.Abs(turn.Y) < 1e-6f && MathF.Abs(turn.W) < 1e-6f ? 0 : CameraMaths.Wrap(2 * MathF.Atan2(turn.Y, turn.W));

    /// <summary>The group's frame with <paramref name="first"/> at its centre.</summary>
    public static SceneOrigin Origin(GroupStand first) => new(ScenePlacement.Grounded(first.Drawn.Position, first.DrawOffset), Yaw(first.Drawn.Rotation));

    /// <summary>Where an actor stands in the group's frame.</summary>
    public static (Vector3 Spot, Quaternion Turn) Of(SceneOrigin origin, GroupStand stand)
    {
        var into = ScenePlacement.Into(origin);
        return (into.Point(ScenePlacement.Grounded(stand.Drawn.Position, stand.DrawOffset)), into.Rotation(stand.Drawn.Rotation));
    }

    /// <summary>The drawn transform that puts the actor standing as <paramref name="now"/> in the person's place: lifted by its own draw offset, its scale kept.</summary>
    public static ActorTransform Place(SceneOrigin origin, GroupPerson person, GroupStand now)
    {
        var frame = ScenePlacement.OutOf(origin);
        var spot = frame.Point(person.Spot);
        return now.Drawn with { Position = spot with { Y = spot.Y + now.DrawOffset.Y }, Rotation = frame.Rotation(person.Turn) };
    }
}

/// <summary>
/// The <c>.ipgroup</c> file: one UTF-8 JSON object holding the people in order, each pose, expression block and rest poses in the shapes a scene
/// has them (<see cref="SceneRecords"/>, which writes and reads them). It names nobody: no character, world, collection or author. Files come
/// from strangers, so anything unsound refuses the whole file: over <see cref="MaximumBytes"/>, not JSON, a repeated key, another type or
/// version, fewer than <see cref="MinPeople"/> or more than <see cref="MaxPeople"/> people, more than <see cref="MaxBones"/> bones on one, a
/// number that isn't finite, a bone out of range or scaled past <see cref="MaxScale"/>, a place more than <see cref="MaxDistance"/> away, or a first person who isn't the centre. A
/// thumbnail that isn't sound is left out alone. No game access: the offline tests compile this file. Any thread.
/// </summary>
internal static class GroupPoses
{
    public const string Extension = PoseLibrary.GroupExtension;

    public const string TypeName = "Instant Pose Group";

    public const int Version = 1;

    public const int MaximumBytes = 32 * 1024 * 1024;

    public const int MinPeople = 2;

    public const int MaxPeople = 8;

    /// <summary>The most bones one person's pose may hold, weapons and props included; a modded body has several hundred.</summary>
    public const int MaxBones = 4096;

    /// <summary>The most partials' rest poses one person may have.</summary>
    private const int MaxRests = 64;

    /// <summary>The furthest a person may stand from the first, in metres.</summary>
    public const float MaxDistance = 100;

    /// <summary>The largest scale a bone may have on an axis.</summary>
    public const float MaxScale = 100;

    // How far the first person's saved spot (metres) and yaw (radians) may be from the centre: rounding alone.
    private const float CentreTolerance = 1e-3f;

    private static readonly JsonWriterOptions WriteOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The pose as a group holds it: its bones and slots with its race, sex and face, and none of a file's metadata or world places.</summary>
    private static PoseFile Bare(PoseFile pose) => SceneRecords.Bare(pose) with { Author = null, Description = null, Version = null, Base64Image = null, Tags = [] };

    /// <summary>The group of the actors standing at <paramref name="stands"/>, the first its centre, with their poses in the same order.</summary>
    public static GroupPose Of(IReadOnlyList<(PoseFile Pose, ExpressionWeights? Expressions, IReadOnlyDictionary<int, string>? Rests, GroupStand Stand)> people, string? image)
    {
        var origin = GroupPlaces.Origin(people[0].Stand);
        return new GroupPose([.. people.Select(person =>
        {
            var (spot, turn) = GroupPlaces.Of(origin, person.Stand);
            return new GroupPerson(Bare(person.Pose), person.Expressions, person.Rests, spot, turn);
        })], image);
    }

    /// <summary>Why the group can't be kept, or null.</summary>
    public static string? Problem(GroupPose group)
    {
        if (group.People.Count is < MinPeople or > MaxPeople)
            return $"It holds {group.People.Count} people; a group pose has {MinPeople} to {MaxPeople}.";
        for (var i = 0; i < group.People.Count; i++)
            if (PersonProblem(group.People[i], i == 0) is { } why)
                return $"Person {i + 1}: {why}";
        return null;
    }

    private static string? PersonProblem(GroupPerson person, bool first)
    {
        if (!CameraMaths.Finite(person.Spot) || person.Spot.Length() > MaxDistance)
            return $"Its position is invalid, or more than {MaxDistance:0} m from the first person.";
        if (!(MathF.Abs(person.Turn.LengthSquared() - 1) < 0.01f))
            return "Its rotation is invalid.";
        if (first && (person.Spot.Length() > CentreTolerance || MathF.Abs(GroupPlaces.Yaw(person.Turn)) > CentreTolerance))
            return "It isn't at the group's centre.";
        if (SceneRecords.BoneCount(person.Pose) > MaxBones)
            return $"Its pose has more than {MaxBones} bones.";
        if (SceneRecords.PoseProblem(person.Pose) is { } pose)
            return pose;
        // The pose reader only checks that a scale is finite.
        if (person.Pose.Bones.Values.Any(bone => Vector3.Abs(bone.Scale) is var scale && MathF.Max(scale.X, MathF.Max(scale.Y, scale.Z)) > MaxScale))
            return $"Its pose scales a bone more than {MaxScale:0} times.";
        if (person.Expressions is { } weights && (weights.Bones.Count > MaxBones ? "It has too many expression weights." : ExpressionWeights.Problem(weights)) is { } face)
            return face;
        return person.Rests is not { } rests ? null : rests.Count > MaxRests ? "It has too many rest poses." : SceneRecords.RestsProblem(rests);
    }

    /// <summary>The group as the file's bytes, or null with why it can't be written.</summary>
    public static byte[]? Write(GroupPose group, out string? problem)
    {
        if ((Problem(group) ?? (group.Image is { } picked ? SceneRecords.ImageProblem(picked) : null)) is { } why)
        {
            problem = $"The group pose can't be saved: {why}";
            return null;
        }
        var root = new JsonObject
        {
            ["TypeName"] = TypeName,
            ["Version"] = Version,
            ["People"] = new JsonArray([.. group.People.Select(person => (JsonNode)new JsonObject
            {
                ["Spot"] = CameraRecords.Array(person.Spot),
                ["Turn"] = new JsonArray(person.Turn.X, person.Turn.Y, person.Turn.Z, person.Turn.W),
                ["Pose"] = JsonNode.Parse(PoseFiles.Write(Bare(person.Pose))),
                ["Expressions"] = SceneRecords.WriteExpressions(person.Expressions),
                ["Rests"] = person.Rests is { } rests ? SceneRecords.WriteRests(rests) : null,
            })]),
            ["Image"] = group.Image,
        };
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, WriteOptions))
            root.WriteTo(writer);
        if (stream.Length > MaximumBytes)
        {
            problem = $"The group pose can't be saved: it would be larger than {MaximumBytes / (1024 * 1024)} MB.";
            return null;
        }
        problem = null;
        return stream.ToArray();
    }

    /// <summary>The group in <paramref name="bytes"/>, or why the file is refused.</summary>
    public static GroupPoseRead Read(byte[] bytes) => SceneRecords.Open(bytes, MaximumBytes, Parse, Refused);

    private static GroupPoseRead Refused(string why) => new(null, $"The group pose can't be read: {why}.");

    private static GroupPoseRead Parse(JsonObject root)
    {
        if (CameraRecords.Required(root, "TypeName").GetValue<string>() != TypeName)
            return Refused("it isn't a group pose file");
        var version = SceneRecords.Whole(root, "Version", 1, int.MaxValue);
        if (version != Version)
            return Refused($"it was saved by a newer version (file version {version.ToString(CultureInfo.InvariantCulture)}); update the plugin to load it");
        if (CameraRecords.Required(root, "People") is not JsonArray people)
            return Refused("People isn't an array");
        // Counted before any person is read: a pose is the work.
        if (people.Count is < MinPeople or > MaxPeople)
            return Refused($"it holds {people.Count} people; a group pose has {MinPeople} to {MaxPeople}");
        var image = root["Image"] is JsonValue picture && picture.TryGetValue<string>(out var text) && SceneRecords.ImageProblem(text) == null ? text : null;
        var read = new List<GroupPerson>();
        for (var i = 0; i < people.Count; i++)
        {
            try
            {
                read.Add(PersonOf(people[i] as JsonObject ?? throw new InvalidDataException("it isn't an object")));
            }
            catch (Exception e) when (SceneRecords.Readable(e))
            {
                return Refused($"person {i + 1}: {e.Message.TrimEnd('.')}");
            }
        }
        var group = new GroupPose(read, image);
        return Problem(group) is { } why ? Refused(char.ToLowerInvariant(why[0]) + why[1..].TrimEnd('.')) : new GroupPoseRead(group, null);
    }

    private static GroupPerson PersonOf(JsonObject item)
    {
        var turn = CameraRecords.Floats(item, "Turn", 4);
        if (CameraRecords.Required(item, "Pose") is not JsonObject pose)
            throw new InvalidDataException("Pose isn't an object");
        return new GroupPerson(Bare(SceneRecords.PoseOf(pose)),
            item["Expressions"] switch
            {
                null => null,
                JsonObject weights => SceneRecords.ExpressionsOf(weights),
                _ => throw new InvalidDataException("Expressions isn't an object or null"),
            },
            SceneRecords.RestsOf(item["Rests"]), CameraRecords.Vector3Of(item, "Spot"), new Quaternion(turn[0], turn[1], turn[2], turn[3]));
    }

    /// <summary>The group pose file at <paramref name="path"/>, or why it can't be read. Any thread.</summary>
    public static GroupPoseRead ReadFile(string path)
    {
        try
        {
            return new FileInfo(path).Length > MaximumBytes
                ? Refused($"it is larger than {MaximumBytes / (1024 * 1024)} MB")
                : Read(File.ReadAllBytes(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Refused(e.Message.TrimEnd('.'));
        }
    }

    /// <summary>Writes the group to <paramref name="path"/>, checked by reading it back first. Why not, or null.</summary>
    public static string? Save(string path, GroupPose group)
    {
        if (PoseFiles.NameProblem(Path.GetFileNameWithoutExtension(path)) is { } name)
            return $"The group pose can't be saved: {name}";
        if (Write(group, out var problem) is not { } written)
            return problem;
        if (Read(written).Problem is { } back)
            return $"Not saved: the file wouldn't load back correctly. {back}";
        try
        {
            PoseFiles.Save(path, written);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return $"The group pose can't be saved: {e.Message}";
        }
    }

    /// <summary>Why a Bridge test may not read or write <paramref name="path"/>, or null: an <c>.ipgroup</c> under <paramref name="root"/> (the system's temp folder).</summary>
    public static string? TestPathProblem(string path, string root) =>
        !string.Equals(Path.GetExtension(path), Extension, StringComparison.OrdinalIgnoreCase)
            ? $"A group pose file's name ends in {Extension}."
            : CharaFiles.ExportPathProblem(path, root);

    /// <summary>
    /// Who the person was posed on, from the pose's race hint: "Miqo'te F", with ", young" for a child's body; null when the file doesn't say
    /// or names no playable race.
    /// </summary>
    public static string? BodyLabel(PoseFile pose) =>
        ushort.TryParse(pose.RaceSexId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && PoseRaceFolders.Race(id) is { } race
            ? $"{race.Name} {(id / 100 % 2 == 0 ? "F" : "M")}{(id % 100 == 4 ? ", young" : "")}"
            : null;
}

/// <summary>
/// How many people the group poses shown hold, read on a task for the tiles drawn, a file at a time, and kept by path with the write time they
/// were read for. Any thread.
/// </summary>
internal sealed class GroupPeopleCounts
{
    private const int Kept = 4096;

    private readonly Lock gate = new();
    private readonly Dictionary<string, (DateTime Written, int? People)> read = new(StringComparer.OrdinalIgnoreCase);
    private Task? reading;

    /// <summary>The people in the file as written at <paramref name="written"/>; null while it isn't read (asked for now), or when it can't be.</summary>
    public int? Get(string path, DateTime written)
    {
        lock (gate)
        {
            if (read.TryGetValue(path, out var known) && known.Written == written)
                return known.People;
            if (reading is not { IsCompleted: false })
                reading = Task.Run(() =>
                {
                    var people = GroupPoses.ReadFile(path).Group?.People.Count;
                    lock (gate)
                    {
                        if (read.Count >= Kept)
                            read.Clear();
                        read[path] = (written, people);
                    }
                });
            return null;
        }
    }
}
