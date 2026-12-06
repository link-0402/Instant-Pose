using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace InstantPose.Posing;

/// <summary>
/// A pose a posing tool saved: each bone's transform in the character's model space, by name, with the rest of what Brio
/// writes kept as it was read (p2-map section 3). Bone names are the game's: Anamnesis's are converted on reading.
/// </summary>
/// <param name="Tool">The tool that wrote it (Anamnesis, Ktisis, Brio, Instant), or empty when the file doesn't say.</param>
internal sealed record PoseFile(string Tool, ImmutableDictionary<string, MotionTransform> Bones)
{
    /// <summary>The file's TypeName as written, "Instant Pose" for a file made here.</summary>
    public string TypeName { get; init; } = "Instant Pose";

    public int? FileVersion { get; init; }

    /// <summary>The weapon and prop skeletons' bones by name (Brio's slots), in their own model space.</summary>
    public ImmutableDictionary<string, MotionTransform> MainHand { get; init; } = ImmutableDictionary<string, MotionTransform>.Empty;

    public ImmutableDictionary<string, MotionTransform> OffHand { get; init; } = ImmutableDictionary<string, MotionTransform>.Empty;

    public ImmutableDictionary<string, MotionTransform> Prop { get; init; } = ImmutableDictionary<string, MotionTransform>.Empty;

    public ImmutableDictionary<string, MotionTransform> Ornament { get; init; } = ImmutableDictionary<string, MotionTransform>.Empty;

    /// <summary>
    /// The file's bones for <paramref name="slot"/>, mapped as Brio's <c>PoseImporter</c> and <c>ExportSkeletonPose</c> map them: the body's
    /// <see cref="Bones"/>, the main and off hand's weapons, the prop (the game's system weapon slot) and the ornament.
    /// </summary>
    public ImmutableDictionary<string, MotionTransform> SlotBones(SkeletonSlot slot) => slot switch
    {
        SkeletonSlot.MainHand => MainHand,
        SkeletonSlot.OffHand => OffHand,
        SkeletonSlot.Prop => Prop,
        SkeletonSlot.Ornament => Ornament,
        _ => Bones,
    };

    /// <summary><see langword="this"/> with <paramref name="bones"/> as a weapon or prop slot's bones (the body's stay as they are).</summary>
    public PoseFile WithSlot(SkeletonSlot slot, ImmutableDictionary<string, MotionTransform> bones) => slot switch
    {
        SkeletonSlot.MainHand => this with { MainHand = bones },
        SkeletonSlot.OffHand => this with { OffHand = bones },
        SkeletonSlot.Prop => this with { Prop = bones },
        SkeletonSlot.Ornament => this with { Ornament = bones },
        _ => this,
    };

    /// <summary>
    /// How far the actor was moved from where the game put it (Brio's <c>CalculateDiff</c>: position and scale differences, the
    /// rotation on the right of the original), null when the file has none. Its scale is a difference: zero for none.
    /// </summary>
    public MotionTransform? ModelDifference { get; init; }

    /// <summary>The actor's transform in the world when the pose was saved, null when the file has none.</summary>
    public MotionTransform? ModelAbsoluteValues { get; init; }

    /// <summary>The root Position, Rotation and Scale Anamnesis writes, and Brio as the absolute transform; null where missing.</summary>
    public Vector3? Position { get; init; }

    public Quaternion? Rotation { get; init; }

    public Vector3? Scale { get; init; }

    public string? Author { get; init; }

    public string? Description { get; init; }

    public string? Version { get; init; }

    /// <summary>A preview picture, as the file stores it.</summary>
    public string? Base64Image { get; init; }

    public ImmutableArray<string> Tags { get; init; } = [];

    /// <summary>The actor's model id (0 for a human), the race and sex data path as text ("101"), its face type and the game's version.</summary>
    public int? ModelId { get; init; }

    public string? RaceSexId { get; init; }

    public int? FaceId { get; init; }

    public string? GameVersion { get; init; }
}

/// <summary>
/// What an export with metadata adds to a pose (Brio's <c>UI/Modals/MetadataModal.cs</c>): the author, version, tags and description as
/// typed, a blank one left out, and a preview picture stored as the file was (a PNG or a JPEG in base64), null for none.
/// </summary>
internal sealed record PoseMetadata(string? Author, string? Version, string? Description, ImmutableArray<string> Tags, string? Base64Image)
{
    /// <summary><paramref name="file"/> with this metadata; blank texts are left out, as Brio leaves them.</summary>
    public PoseFile ApplyTo(PoseFile file) => file with
    {
        Author = Text(Author),
        Version = Text(Version),
        Description = Text(Description),
        Tags = Tags.IsDefault ? [] : Tags,
        Base64Image = Base64Image,
    };

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>
/// Reads .pose files as Anamnesis, Ktisis and Brio write them: JSON whose Bones object holds each
/// bone's Position, Rotation and Scale as "x, y, z" or "x, y, z, w" strings in the character's model
/// space. A bone whose values can't be read is skipped; rotations are normalised, and one of no length
/// counts as none. Writes Brio's shape, so Brio reads every field back. Copied from Instant Edit's
/// <c>PoseFiles.cs</c> (f0de8cf7), extended with the fields Brio writes (<c>Files/PoseFile.cs</c>) and its
/// Anamnesis bone names. No game access: the offline tests compile this file.
/// </summary>
internal static class PoseFiles
{
    public const string Extension = ".pose";

    /// <summary>Larger files are refused: a pose with its preview picture stays far below this.</summary>
    public const int MaximumBytes = 32 * 1024 * 1024;

    /// <summary>The pose in <paramref name="bytes"/>; <see cref="InvalidDataException"/> for anything that isn't one, whatever the reader tripped on.</summary>
    public static PoseFile Parse(byte[] bytes)
    {
        if (bytes.Length > MaximumBytes)
            throw new InvalidDataException("The file is too large for a pose.");
        try
        {
            return Read(bytes);
        }
        // Text that isn't UTF-8 inside a string throws InvalidOperationException from GetString, a bad number FormatException.
        catch (Exception e) when (e is InvalidOperationException or FormatException or JsonException or ArgumentException)
        {
            throw new InvalidDataException("The file isn't a pose file.");
        }
    }

    private static PoseFile Read(byte[] bytes)
    {
        // Some tools write a byte order mark, which the JSON reader doesn't skip.
        var start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(bytes.AsMemory(start),
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        }
        catch (JsonException)
        {
            throw new InvalidDataException("The file isn't a pose file.");
        }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Bones", out var bones) || bones.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("The file has no bones. Is it a pose file?");
            // Anamnesis names become the game's, as Brio converts them; when two give the same name, the later one wins.
            var result = Bones(bones, AnamnesisBoneNames.ToGame);
            if (result.Count == 0)
                throw new InvalidDataException("The file has no bones. Is it a pose file?");
            var typeName = Text(root, "TypeName");
            var tool = typeName ?? "";
            if (tool.EndsWith(" Pose", StringComparison.OrdinalIgnoreCase))
                tool = tool[..^5];
            return new PoseFile(tool.Trim(), result)
            {
                TypeName = typeName ?? "",
                FileVersion = Number(root, "FileVersion"),
                MainHand = Slot(root, "MainHand"),
                OffHand = Slot(root, "OffHand"),
                Prop = Slot(root, "Prop"),
                Ornament = Slot(root, "Ornament"),
                ModelDifference = Model(root, "ModelDifference", Vector3.Zero),
                ModelAbsoluteValues = Model(root, "ModelAbsoluteValues", Vector3.One),
                Position = Values(root, "Position", 3) is { } position ? new Vector3(position[0], position[1], position[2]) : null,
                Rotation = Values(root, "Rotation", 4) is { } rotation ? Turn(rotation) : null,
                Scale = Values(root, "Scale", 3) is { } scale ? new Vector3(scale[0], scale[1], scale[2]) : null,
                Author = Text(root, "Author"),
                Description = Text(root, "Description"),
                Version = Text(root, "Version"),
                Base64Image = Text(root, "Base64Image"),
                Tags = Tags(root),
                ModelId = Number(root, "ModelId"),
                RaceSexId = Text(root, "RaceSexId"),
                FaceId = Number(root, "FaceID"),
                GameVersion = Text(root, "GameVersion"),
            };
        }
    }

    /// <summary>The farthest a bone may sit from the origin, in metres, for its pose to be taken as real.</summary>
    private const float MaxPosition = 1000f;

    private static ImmutableDictionary<string, MotionTransform> Bones(JsonElement bones, Func<string, string> name)
    {
        var result = ImmutableDictionary.CreateBuilder<string, MotionTransform>(StringComparer.Ordinal);
        foreach (var bone in bones.EnumerateObject())
            if (!string.IsNullOrWhiteSpace(bone.Name) && Bone(bone.Value) is { } value)
                result[name(bone.Name)] = value;
        return result.ToImmutable();
    }

    /// <summary>A weapon or prop slot's bones; empty when the file has none.</summary>
    private static ImmutableDictionary<string, MotionTransform> Slot(JsonElement root, string name) =>
        root.TryGetProperty(name, out var slot) && slot.ValueKind == JsonValueKind.Object
            ? Bones(slot, bone => bone)
            : ImmutableDictionary<string, MotionTransform>.Empty;

    /// <summary>One bone's transform; null when its position or rotation can't be read.</summary>
    private static MotionTransform? Bone(JsonElement bone)
    {
        if (bone.ValueKind != JsonValueKind.Object || Values(bone, "Position", 3) is not { } position || Values(bone, "Rotation", 4) is not { } rotation)
            return null;
        // A pose is in metres around a character; a bone a kilometre away is a damaged file, not a pose.
        if (position.Any(value => Math.Abs(value) > MaxPosition))
            return null;
        var scale = Values(bone, "Scale", 3) is { } read ? new Vector3(read[0], read[1], read[2]) : Vector3.One;
        return new MotionTransform(new Vector3(position[0], position[1], position[2]), Turn(rotation), scale);
    }

    /// <summary>
    /// The actor's transform Brio keeps (<c>ModelDifference</c>, <c>ModelAbsoluteValues</c>): an object of Position, Rotation and
    /// Scale, each optional (zero, none, <paramref name="scale"/>); null when the file has no such object. A world position isn't capped.
    /// </summary>
    private static MotionTransform? Model(JsonElement root, string name, Vector3 scale)
    {
        if (!root.TryGetProperty(name, out var model) || model.ValueKind != JsonValueKind.Object)
            return null;
        var position = Values(model, "Position", 3) is { } p ? new Vector3(p[0], p[1], p[2]) : Vector3.Zero;
        var rotation = Values(model, "Rotation", 4) is { } r ? Turn(r) : Quaternion.Identity;
        if (Values(model, "Scale", 3) is { } s)
            scale = new Vector3(s[0], s[1], s[2]);
        return new MotionTransform(position, rotation, scale);
    }

    /// <summary>A rotation normalised; one of no length counts as none.</summary>
    private static Quaternion Turn(float[] rotation)
    {
        // Measured in double: the square of a finite float rotation component can overflow a float to infinity,
        // which slipped past the "no length" test and normalised to a zero quaternion (and then to NaN).
        var length = Math.Sqrt((double)rotation[0] * rotation[0] + (double)rotation[1] * rotation[1] +
                               (double)rotation[2] * rotation[2] + (double)rotation[3] * rotation[3]);
        return length < 1e-6
            ? Quaternion.Identity
            : new Quaternion((float)(rotation[0] / length), (float)(rotation[1] / length), (float)(rotation[2] / length), (float)(rotation[3] / length));
    }

    /// <summary>
    /// A value's <paramref name="count"/> numbers: written as "x, y, z" (every tool here), or as an object of
    /// X, Y, Z and W. Null when missing, short or not finite.
    /// </summary>
    private static float[]? Values(JsonElement bone, string name, int count)
    {
        if (!bone.TryGetProperty(name, out var value))
            return null;
        var result = new float[count];
        if (value.ValueKind == JsonValueKind.String)
        {
            var parts = (value.GetString() ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < count)
                return null;
            for (var i = 0; i < count; i++)
                if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out result[i]) || !float.IsFinite(result[i]))
                    return null;
            return result;
        }
        if (value.ValueKind != JsonValueKind.Object)
            return null;
        string[] axes = ["X", "Y", "Z", "W"];
        for (var i = 0; i < count; i++)
            if (!value.TryGetProperty(axes[i], out var axis) || axis.ValueKind != JsonValueKind.Number || !axis.TryGetSingle(out result[i]) ||
                !float.IsFinite(result[i]))
                return null;
        return result;
    }

    /// <summary>A text field, null when missing or not text.</summary>
    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>A whole number field, written as a number or as text; null when missing or not one.</summary>
    private static int? Number(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value))
            return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
            return number;
        if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out number))
            return number;
        return null;
    }

    /// <summary>The Tags array's texts, or its objects' Name (Brio's tags copied to the clipboard without their converter); empty when missing.</summary>
    private static ImmutableArray<string> Tags(JsonElement root)
    {
        if (!root.TryGetProperty("Tags", out var tags) || tags.ValueKind != JsonValueKind.Array)
            return [];
        var result = ImmutableArray.CreateBuilder<string>();
        foreach (var tag in tags.EnumerateArray())
        {
            var value = tag.ValueKind == JsonValueKind.Object && tag.TryGetProperty("Name", out var name) ? name : tag;
            if (value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text)
                result.Add(text);
        }
        return result.ToImmutable();
    }

    // ── Metadata ─────────────────────────────────────────────────────────────

    /// <summary>The largest preview picture a pose takes, so the file with its bones stays well within <see cref="MaximumBytes"/> (base64 adds a third).</summary>
    public const int MaximumImageBytes = 8 * 1024 * 1024;

    /// <summary>Why <paramref name="bytes"/> can't be a pose's preview picture (not a PNG or a JPEG, empty, too large), or null when it can.</summary>
    public static string? ImageProblem(byte[] bytes)
    {
        if (bytes.Length == 0)
            return "The thumbnail is empty.";
        if (bytes.Length > MaximumImageBytes)
            return $"The thumbnail is larger than {MaximumImageBytes / (1024 * 1024)} MB.";
        ReadOnlySpan<byte> png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        var isPng = bytes.AsSpan().StartsWith(png);
        var isJpeg = bytes.Length > 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF;
        return isPng || isJpeg ? null : "The thumbnail isn't a PNG or JPEG.";
    }

    /// <summary>Brio's tags box: the text split at commas, each trimmed, empty and repeated ones left out.</summary>
    public static ImmutableArray<string> SplitTags(string text) =>
        [.. text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>A pose file's tags alone, without reading its bones (the library's tiles); none for bytes that aren't JSON.</summary>
    public static ImmutableArray<string> ReadTags(byte[] bytes)
    {
        if (bytes.Length > MaximumBytes)
            return [];
        try
        {
            using var document = JsonDocument.Parse(bytes.AsMemory(Bom(bytes)), ReadOptions);
            return document.RootElement.ValueKind == JsonValueKind.Object ? Tags(document.RootElement) : [];
        }
        // Text that isn't UTF-8 inside a string throws InvalidOperationException from GetString.
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException)
        {
            return [];
        }
    }

    /// <summary>
    /// The pose file <paramref name="bytes"/> with <paramref name="metadata"/> (Author, Version, Description, Tags and Base64Image; blank ones
    /// taken out): the rest of the JSON as it was, its bones and every field this reader doesn't know untouched, so Anamnesis names, a legacy
    /// root and another tool's fields stay. <see cref="InvalidDataException"/> for anything that isn't a pose.
    /// </summary>
    public static byte[] WithMetadata(byte[] bytes, PoseMetadata metadata)
    {
        // Read as a pose first: only a pose is rewritten, and its texts come out trimmed as an export writes them.
        var applied = metadata.ApplyTo(Parse(bytes));
        try
        {
            var root = JsonNode.Parse(bytes.AsSpan(Bom(bytes)), null, ReadOptions) as JsonObject ?? throw new InvalidDataException("The file isn't a pose file.");
            // The object reads its fields here, the first time it is touched.
            Put(root, "Author", applied.Author);
            Put(root, "Version", applied.Version);
            Put(root, "Description", applied.Description);
            Put(root, "Base64Image", applied.Base64Image);
            if (applied.Tags.Length > 0)
                root["Tags"] = new JsonArray([.. applied.Tags.Select(tag => (JsonNode)JsonValue.Create(tag))]);
            else
                root.Remove("Tags");
            using var stream = new MemoryStream();
            using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
                root.WriteTo(json);
            return stream.ToArray();
        }
        catch (JsonException)
        {
            throw new InvalidDataException("The file isn't a pose file.");
        }
        // A field written twice: which one each tool reads isn't sure, so the file isn't rewritten.
        catch (ArgumentException)
        {
            throw new InvalidDataException("The file has a field written twice; its details can't be changed safely.");
        }
    }

    private static void Put(JsonObject root, string name, string? value)
    {
        if (value == null)
            root.Remove(name);
        else
            root[name] = value;
    }

    private static readonly JsonDocumentOptions ReadOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    /// <summary>Where the JSON starts: after a byte order mark, which the JSON reader doesn't skip.</summary>
    private static int Bom(byte[] bytes) => bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;

    // ── Writing ──────────────────────────────────────────────────────────────

    /// <summary>
    /// <paramref name="file"/> in Brio's shape (<c>Files/PoseFile.cs</c>), so Brio reads every field and Ktisis and Anamnesis
    /// read the bones: the header, the actor's transform as a difference and as absolute values (identity, with a zero scale
    /// difference, when the file has none), the root Position, Rotation and Scale as the absolute values, the metadata the file
    /// has, the bones and the four weapon and prop slots. Numbers are written the shortest way that reads back the same, whatever
    /// the system's language.
    /// </summary>
    public static byte[] Write(PoseFile file)
    {
        if (file.Bones.Count == 0)
            throw new InvalidDataException("The pose has no bones.");
        var difference = file.ModelDifference ?? new MotionTransform(Vector3.Zero, Quaternion.Identity, Vector3.Zero);
        var absolute = file.ModelAbsoluteValues ?? MotionTransform.Identity;
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteString("FileExtension", Extension);
            json.WriteString("TypeName", file.TypeName.Length > 0 ? file.TypeName : "Instant Pose");
            json.WriteNumber("FileVersion", 3);
            json.WriteNumber("ModelId", file.ModelId ?? 0);
            if (file.RaceSexId != null)
                json.WriteString("RaceSexId", file.RaceSexId);
            if (file.FaceId is { } face)
                json.WriteNumber("FaceID", face);
            if (file.GameVersion != null)
                json.WriteString("GameVersion", file.GameVersion);
            if (file.Author != null)
                json.WriteString("Author", file.Author);
            if (file.Description != null)
                json.WriteString("Description", file.Description);
            if (file.Version != null)
                json.WriteString("Version", file.Version);
            if (file.Base64Image != null)
                json.WriteString("Base64Image", file.Base64Image);
            if (file.Tags.Length > 0)
            {
                json.WriteStartArray("Tags");
                foreach (var tag in file.Tags)
                    json.WriteStringValue(tag);
                json.WriteEndArray();
            }
            WriteModel(json, "ModelDifference", difference);
            WriteModel(json, "ModelAbsoluteValues", absolute);
            json.WriteString("Position", Text(absolute.Position));
            json.WriteString("Rotation", Text(absolute.Rotation));
            json.WriteString("Scale", Text(absolute.Scale));
            WriteBones(json, "Bones", file.Bones);
            WriteBones(json, "MainHand", file.MainHand);
            WriteBones(json, "OffHand", file.OffHand);
            WriteBones(json, "Prop", file.Prop);
            WriteBones(json, "Ornament", file.Ornament);
            json.WriteEndObject();
        }
        return stream.ToArray();
    }

    private static void WriteModel(Utf8JsonWriter json, string name, MotionTransform model)
    {
        json.WriteStartObject(name);
        json.WriteString("Position", Text(model.Position));
        json.WriteString("Rotation", Text(model.Rotation));
        json.WriteString("Scale", Text(model.Scale));
        json.WriteEndObject();
    }

    private static void WriteBones(Utf8JsonWriter json, string name, ImmutableDictionary<string, MotionTransform> bones)
    {
        json.WriteStartObject(name);
        foreach (var (bone, model) in bones.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            WriteModel(json, bone, model);
        json.WriteEndObject();
    }

    private static string Text(Vector3 value) => Text(value.X, value.Y, value.Z);

    private static string Text(Quaternion value)
    {
        var turn = value.LengthSquared() < 1e-12f ? Quaternion.Identity : Quaternion.Normalize(value);
        return Text(turn.X, turn.Y, turn.Z, turn.W);
    }

    private static string Text(params float[] values) => string.Join(", ", values.Select(value => (value == 0 ? 0f : value).ToString(CultureInfo.InvariantCulture)));

    private static readonly string[] DeviceNames = ["CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        .. Enumerable.Range(1, 9).SelectMany(i => new[] { $"COM{i}", $"LPT{i}" })];

    /// <summary>Why <paramref name="name"/> can't name a pose file, or null when it can. Spaces around it are dropped.</summary>
    public static string? NameProblem(string name)
    {
        name = name.Trim();
        if (name.Length == 0)
            return "Enter a name.";
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return "A name can't have \\ / : * ? \" < > |.";
        if (name.EndsWith('.'))
            return "A name can't end in a dot.";
        if (DeviceNames.Contains(name.Split('.')[0].TrimEnd(), StringComparer.OrdinalIgnoreCase))
            return "Windows reserves that name.";
        return null;
    }

    /// <summary>Where a pose named <paramref name="name"/> goes in <paramref name="folder"/>.</summary>
    public static string PathFor(string folder, string name) => Path.Combine(folder, name.Trim() + Extension);

    /// <summary>
    /// Writes <paramref name="bytes"/> to <paramref name="path"/> whole: to a .tmp file beside it first, then moved over it,
    /// so a pose is never left half written. The .tmp file goes again when anything fails.
    /// </summary>
    public static void Save(string path, byte[] bytes)
    {
        var folder = Path.GetDirectoryName(path) ?? throw new IOException("The pose has no folder.");
        var temp = Path.Combine(folder, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(true);
            }
            File.Move(temp, path, true);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
