using System.Collections.Immutable;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace InstantPose.Posing;

/// <summary>
/// A named expression: what each face bone does at 100 %, from where the game has it: a move in its parent's frame, a turn on the right of its
/// own, a size its own is multiplied by (the bone alone, as every edit scales). Bones go by the Dawntrail face's names (<c>j_f_...</c>), whatever
/// rig it is worn on (<see cref="NamedFaces.IndexIn"/>). Never changed once made. No game access: the offline tests compile this file.
/// </summary>
internal sealed record NamedFace(string Id, string Name, ImmutableSortedDictionary<string, MotionTransform> Bones,
    ImmutableSortedDictionary<string, MotionTransform>? Accent = null)
{
    /// <summary>Slappy's styles (the ones with an accent) are offered and put on adult bodies only, as the rest of Slappy (<c>SlappyPairs.Adult</c>).</summary>
    public bool AdultsOnly => Accent != null;

    // Keep distinct stored names for pairs like Custom and Vanilla Smirk, including in older scenes.
    private const string StyleSuffix = " (Slappy)";
    public string DisplayName => Accent != null && Name.EndsWith(StyleSuffix, StringComparison.Ordinal) ? Name[..^StyleSuffix.Length] : Name;

    public static bool Same(NamedFace? a, NamedFace? b) =>
        ReferenceEquals(a, b) || a != null && b != null && a.Id == b.Id && a.Name == b.Name && a.Bones.SequenceEqual(b.Bones) &&
        (a.Accent == b.Accent || a.Accent != null && b.Accent != null && a.Accent.SequenceEqual(b.Accent));

    // Both endpoints have the same keys, with identity where a bone only moves at one end.
    public MotionTransform At(string bone, float blend)
    {
        var start = Bones[bone];
        if (Accent == null || blend == 0)
            return start;
        var end = Accent[bone];
        return blend == 1 || start == end ? end : new MotionTransform(Vector3.Lerp(start.Position, end.Position, blend),
            Quaternion.Normalize(Quaternion.Slerp(start.Rotation, end.Rotation, blend)), Vector3.Lerp(start.Scale, end.Scale, blend));
    }
}

/// <summary>
/// The named expressions' rules: which bones they leave alone, which belong to the mouth when two are combined, and which bone of an actor's
/// face takes each name. The regions and the alternate Hrothgar rig's names follow Slappy &amp; Grabby (<c>source/Faces.cs</c>, GPL-3.0, commit
/// 7d3eb72: <c>FaceKept</c>, <c>FacePartOf</c>, <c>FaceBoneIndex</c>). No game access: the offline tests compile this file.
/// </summary>
internal static class NamedFaces
{
    private const string Prefix = "j_f_";

    /// <summary>Bones excluded from ordinary captures. A preset's explicit eye roll is kept separately from manual gaze.</summary>
    public static bool Kept(string bone) =>
        bone is "j_kao" or ExpressionSliders.DawntrailFace or "j_f_eye_l" or "j_f_eye_r" || bone.StartsWith("n_", StringComparison.Ordinal) ||
        bone.StartsWith("j_f_iris", StringComparison.Ordinal) || bone.StartsWith("j_f_eyeiris", StringComparison.Ordinal) ||
        bone.StartsWith("j_f_eyepuru", StringComparison.Ordinal) || bone.StartsWith("j_f_noanim", StringComparison.Ordinal);

    /// <summary>Whether the bone is of "Mouth and cheeks" when two expressions are combined; the rest are of "Eyes and brows".</summary>
    public static bool OfMouth(string bone) =>
        bone is "j_ago" or "j_f_ago" or "j_f_dago" or "j_f_hagukiup" or "j_f_hagukidn" || bone.Contains("lip", StringComparison.Ordinal) ||
        bone.Contains("hoho", StringComparison.Ordinal) || bone.StartsWith("j_f_bero", StringComparison.Ordinal);

    /// <summary>Whether the partial is a face of the alternate Hrothgar rig: the same bones without the <c>f_</c>, the jaw <c>j_jaw</c>, no <c>j_f_face</c>.</summary>
    public static bool Alternate(PartialSkeleton partial) =>
        partial.IndexOf("j_f_ago") < 0 && partial.IndexOf("j_jaw") >= 0 && partial.IndexOf("j_bero_01") >= 0;

    /// <summary>The partial's bone an expression's <paramref name="bone"/> moves, or -1 when it has none.</summary>
    public static int IndexIn(PartialSkeleton partial, string bone) =>
        partial.IndexOf(bone) is var index and >= 0 ? index
        : !bone.StartsWith(Prefix, StringComparison.Ordinal) || !Alternate(partial) ? -1
        : partial.IndexOf(bone == "j_f_ago" ? "j_jaw" : "j_" + bone[Prefix.Length..]);

    /// <summary>The name an expression gives the partial's bone, <see cref="IndexIn"/>'s way back; null for a bone no expression touches.</summary>
    public static string? NameOf(PartialSkeleton partial, int index)
    {
        var bone = partial.Bones[index].Name;
        if (!OffsetConverter.Keyable(partial, index) || Kept(bone))
            return null;
        if (Alternate(partial) && bone.StartsWith("j_", StringComparison.Ordinal) && !bone.StartsWith(Prefix, StringComparison.Ordinal))
            bone = bone == "j_jaw" ? "j_f_ago" : Prefix + bone[2..];
        return Kept(bone) ? null : bone;
    }

    /// <summary>Why the actor can't wear an expression, or null: not a human, an older face, or a face without a reference pose yet.</summary>
    public static string? Refusal(bool human, Skeleton body) =>
        !human ? "Expressions only work on human actors."
        : ExpressionSliders.FacePartial(body) is not { } face ? "Expressions need a Dawntrail face; this actor has an older face."
        : body.Partial(face) is { Description: not null } partial && OffsetConverter.Fits(partial) ? null : "The face isn't loaded yet.";

    /// <summary>Whether the expression's name holds <paramref name="search"/> (trimmed, case ignored); an empty search holds all.</summary>
    public static bool Matches(NamedFace face, string search) => face.DisplayName.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The named expressions' file shape, shared by the built-in list, yours and the scenes: a face is <c>{ "Id", "Name", "Bones": { bone: [move x y z,
/// turn x y z w, size x y z] } }</c>, a list <c>{ "Version": 1, "Faces": [faces] }</c>. No game access: the offline tests compile this file.
/// </summary>
internal static class NamedFaceFiles
{
    public const int Version = 1;
    public const int MaxName = 32;
    private const int MaxId = 64;
    private const int MaxBones = 256;
    // Far past any face: a move in metres, a size and its inverse.
    private const float MaxMove = 1;
    private const float MaxSize = 100;

    /// <summary>The faces in <paramref name="root"/>, one per id, and how many were skipped; throws <see cref="InvalidDataException"/> when it has no Faces list.</summary>
    public static (List<NamedFace> Faces, int Skipped) Parse(JsonNode? root)
    {
        if (root is not JsonObject file || file["Faces"] is not JsonArray list)
            throw new InvalidDataException("it has no Faces list");
        var faces = new List<NamedFace>();
        var skipped = 0;
        foreach (var node in list)
            try
            {
                var face = Read(node, "face");
                if (faces.Any(other => other.Id == face.Id))
                    skipped++;
                else
                    faces.Add(face);
            }
            // ArgumentException: a name given twice in one object.
            catch (Exception e) when (e is InvalidDataException or InvalidOperationException or FormatException or ArgumentException)
            {
                skipped++;
            }
        return (faces, skipped);
    }

    public static JsonObject Write(IEnumerable<NamedFace> faces) =>
        new() { ["Version"] = Version, ["Faces"] = new JsonArray([.. faces.Select(face => (JsonNode)Write(face))]) };

    public static JsonObject Write(NamedFace face)
    {
        var node = new JsonObject { ["Id"] = face.Id, ["Name"] = face.Name, ["Bones"] = Write(face.Bones) };
        if (face.Accent != null)
            node["Accent"] = Write(face.Accent);
        return node;
    }

    public static JsonObject Write(IEnumerable<KeyValuePair<string, MotionTransform>> bones) =>
        new(bones.Select(bone => KeyValuePair.Create(bone.Key, (JsonNode?)Array(bone.Value))));

    /// <summary>One face; throws <see cref="InvalidDataException"/> (or the JSON reader's own) for anything <see cref="Problem"/> refuses.</summary>
    public static NamedFace Read(JsonNode? node, string what)
    {
        if (node is not JsonObject given)
            throw new InvalidDataException($"its {what} isn't an object");
        var face = new NamedFace(given["Id"]?.GetValue<string>() ?? string.Empty, given["Name"]?.GetValue<string>() ?? string.Empty,
            ReadBones(given["Bones"], what), given["Accent"] is { } accent ? ReadBones(accent, "accent") : null);
        return Problem(face) is { } why ? throw new InvalidDataException(why) : face;
    }

    /// <summary>A Bones object; throws <see cref="InvalidDataException"/> (or the JSON reader's own) for anything <see cref="Problem(IReadOnlyDictionary{string, MotionTransform}, float)"/> refuses.</summary>
    public static ImmutableSortedDictionary<string, MotionTransform> ReadBones(JsonNode? node, string what, float reach = 1)
    {
        if (node is not JsonObject bones)
            throw new InvalidDataException($"its {what} has no Bones");
        var read = ImmutableSortedDictionary.CreateBuilder<string, MotionTransform>(StringComparer.Ordinal);
        foreach (var (bone, values) in bones)
        {
            if (values is not JsonArray { Count: 10 } array)
                throw new InvalidDataException($"its {what}'s {bone} isn't 10 numbers");
            var v = array.Select(value => value?.GetValue<float>() ?? float.NaN).ToArray();
            var change = new MotionTransform(new Vector3(v[0], v[1], v[2]), new Quaternion(v[3], v[4], v[5], v[6]), new Vector3(v[7], v[8], v[9]));
            // The turn's rounding in the built-in file taken back; one already of length 1, as a scene has it, stays bit for bit.
            read[bone] = Good(change, reach) && MathF.Abs(change.Rotation.LengthSquared() - 1) > 5e-7f ? change with { Rotation = Quaternion.Normalize(change.Rotation) } : change;
        }
        return Problem(read, reach) is { } why ? throw new InvalidDataException(why) : read.ToImmutable();
    }

    /// <summary>Why the face can't be kept, or null.</summary>
    public static string? Problem(NamedFace face) =>
        face.Id.Length is 0 or > MaxId ? "An expression has no usable ID."
        : NameProblem(face.Name) ?? Problem(face.Bones) ?? (face.Accent == null ? null
            : !face.Bones.Keys.SequenceEqual(face.Accent.Keys) ? "The expression and its accent have different bones." : Problem(face.Accent));

    /// <summary>Why <paramref name="name"/>, trimmed, can't name an expression, or null.</summary>
    public static string? NameProblem(string? name) => (name ?? string.Empty).Trim().Length switch
    {
        0 => "Enter a name for the expression.",
        > MaxName => $"Expression names can be up to {MaxName} characters.",
        _ => null,
    };

    /// <summary>
    /// Why the bones' changes can't be kept, or null: too many, a bone without a name, or a value that isn't finite or is out of range, a move or size
    /// at most <paramref name="reach"/> times an expression's (<see cref="WornFace.Bones"/>, past 100 %).
    /// </summary>
    public static string? Problem(IReadOnlyDictionary<string, MotionTransform> bones, float reach = 1) =>
        bones.Count > MaxBones ? "An expression has too many bones."
        : bones.Any(bone => bone.Key.Length is 0 or > MaxId || !Good(bone.Value, reach)) ? "An expression has an invalid bone."
        : null;

    // Written so that a value that isn't a number fails.
    private static bool Good(MotionTransform change, float reach) =>
        change.Position.Length() <= MaxMove * reach && MathF.Abs(change.Rotation.Length() - 1) < 1e-2f &&
        MathF.Min(change.Scale.X, MathF.Min(change.Scale.Y, change.Scale.Z)) >= 1 / (MaxSize * reach) &&
        MathF.Max(change.Scale.X, MathF.Max(change.Scale.Y, change.Scale.Z)) <= MaxSize * reach;

    private static JsonArray Array(MotionTransform change) =>
        new(change.Position.X, change.Position.Y, change.Position.Z, change.Rotation.X, change.Rotation.Y, change.Rotation.Z, change.Rotation.W,
            change.Scale.X, change.Scale.Y, change.Scale.Z);
}

/// <summary>
/// The built-in named expressions: <c>Resources/Data/NamedFaces.json</c>, embedded and read once (Slappy &amp; Grabby's captured faces and the
/// stills mixed from them, GPL-3.0, commits 7d3eb72 and ad3be748, written by <c>scripts/make_named_faces.py</c>). No game access: the offline tests compile this file.
/// </summary>
internal sealed class NamedFaceCatalog(IReadOnlyList<NamedFace> faces, string? problem = null)
{
    /// <summary>The embedded list's resource name; the offline tests embed it under the same name.</summary>
    public const string Resource = "InstantPose.Data.NamedFaces.json";

    /// <summary>The expressions, by name.</summary>
    public IReadOnlyList<NamedFace> Faces { get; } = faces;

    /// <summary>Why some or all of the list couldn't be read, or null.</summary>
    public string? Problem { get; } = problem;

    public NamedFace? Find(string id) => Faces.FirstOrDefault(face => face.Id == id);

    public static NamedFaceCatalog Load()
    {
        using var stream = typeof(NamedFaceCatalog).Assembly.GetManifestResourceStream(Resource)
                           ?? throw new InvalidOperationException($"The resource {Resource} is missing.");
        return Read(stream);
    }

    /// <summary>The list in <paramref name="stream"/>; one that doesn't read whole keeps what did, with why.</summary>
    public static NamedFaceCatalog Read(Stream stream)
    {
        try
        {
            var (faces, skipped) = NamedFaceFiles.Parse(JsonNode.Parse(stream));
            return new NamedFaceCatalog(faces, skipped > 0 ? $"Some expressions couldn't be read and were skipped ({skipped})." : null);
        }
        catch (Exception e) when (e is JsonException or InvalidDataException or InvalidOperationException or ArgumentException)
        {
            return new NamedFaceCatalog([], $"The expressions couldn't be read ({e.Message}).");
        }
    }
}
