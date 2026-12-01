using System.Collections.Immutable;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace InstantPose.Posing;

/// <summary>
/// Poses on the clipboard in Brio's format (<c>Services/Input/Clipboard.cs</c>, <c>ToCompressedBase64</c> and <c>FromCompressedBase64</c>,
/// Apache-2.0 (the licence's text in <c>LICENSE-APACHE</c>), after OtterGui's <c>Functions.cs</c>): a version byte (1) and the pose as UTF-8 JSON, GZip-compressed, in base64. Brio's
/// clipboard JSON is its <c>PoseFile</c> serialised with plain options, so vectors and turns are objects of X, Y, Z (and W), unlike a
/// file's "x, y, z" strings; <see cref="PoseFiles.Parse"/> reads both. Pasting also takes a .pose file's JSON as text. Text larger than a
/// pose file may be is refused, and so is a packed pose that unpacks larger. No game access: the offline tests compile this file.
/// </summary>
internal static class PoseClipboard
{
    /// <summary>The version byte Brio writes and checks for its own clipboard data.</summary>
    public const byte Version = 1;

    /// <summary>
    /// <paramref name="file"/> as Brio's clipboard text: its <c>PoseFile</c> fields with object vectors (the header, the model id, race, face
    /// and game version, the actor's transform as a difference and as absolute values, the bones and the four slots, the root transform),
    /// without the metadata (Brio's own clipboard copy has none, and its tags need a converter its clipboard doesn't use).
    /// </summary>
    public static string Encode(PoseFile file)
    {
        if (file.Bones.Count == 0)
            throw new InvalidDataException("The pose has no bones.");
        var difference = file.ModelDifference ?? new MotionTransform(Vector3.Zero, Quaternion.Identity, Vector3.Zero);
        var absolute = file.ModelAbsoluteValues ?? MotionTransform.Identity;
        using var json = new MemoryStream();
        using (var writer = new Utf8JsonWriter(json))
        {
            writer.WriteStartObject();
            writer.WriteString("FileExtension", PoseFiles.Extension);
            writer.WriteNumber("FileVersion", 3);
            writer.WriteString("TypeName", file.TypeName.Length > 0 ? file.TypeName : "Instant Pose");
            writer.WriteNumber("ModelId", file.ModelId ?? 0);
            if (file.RaceSexId != null)
                writer.WriteString("RaceSexId", file.RaceSexId);
            else
                writer.WriteNull("RaceSexId");
            if (file.FaceId is { } face)
                writer.WriteNumber("FaceID", face);
            else
                writer.WriteNull("FaceID");
            if (file.GameVersion != null)
                writer.WriteString("GameVersion", file.GameVersion);
            WriteBone(writer, "ModelDifference", difference);
            WriteBone(writer, "ModelAbsoluteValues", absolute);
            WriteBones(writer, "Bones", file.Bones);
            WriteBones(writer, "MainHand", file.MainHand);
            WriteBones(writer, "OffHand", file.OffHand);
            WriteBones(writer, "Prop", file.Prop);
            WriteBones(writer, "Ornament", file.Ornament);
            WriteVector(writer, "Position", absolute.Position);
            WriteTurn(writer, "Rotation", absolute.Rotation);
            WriteVector(writer, "Scale", absolute.Scale);
            writer.WriteEndObject();
        }
        using var packed = new MemoryStream();
        using (var zip = new GZipStream(packed, CompressionMode.Compress))
        {
            zip.WriteByte(Version);
            zip.Write(json.GetBuffer(), 0, (int)json.Length);
        }
        return Convert.ToBase64String(packed.ToArray());
    }

    /// <summary>
    /// The pose in <paramref name="text"/>: Brio's clipboard format (any version byte, as Brio's pose paste takes any) or a .pose file's JSON.
    /// <see cref="InvalidDataException"/> for anything else, for text larger than <see cref="PoseFiles.MaximumBytes"/> and for packed data that
    /// unpacks larger.
    /// </summary>
    public static PoseFile Decode(string text)
    {
        if (text.Length > PoseFiles.MaximumBytes)
            throw new InvalidDataException("The clipboard holds too much for a pose.");
        text = text.Trim();
        if (text.Length == 0)
            throw new InvalidDataException("The clipboard is empty.");
        if (text[0] == '{')
            return PoseFiles.Parse(Encoding.UTF8.GetBytes(text));
        byte[] packed;
        try
        {
            packed = Convert.FromBase64String(text);
        }
        catch (FormatException)
        {
            throw new InvalidDataException("The clipboard holds no pose.");
        }
        byte[] bytes;
        var tooLarge = false;
        try
        {
            using var zip = new GZipStream(new MemoryStream(packed), CompressionMode.Decompress);
            using var unpacked = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            // The version byte and the JSON, a pose file's size at most.
            while ((read = zip.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (unpacked.Length + read > PoseFiles.MaximumBytes + 1L)
                {
                    tooLarge = true;
                    break;
                }
                unpacked.Write(buffer, 0, read);
            }
            bytes = unpacked.ToArray();
        }
        // Data that isn't GZip throws InvalidDataException from the reader.
        catch (Exception e) when (e is InvalidDataException or IOException or NotSupportedException)
        {
            throw new InvalidDataException("The clipboard holds no pose.");
        }
        if (tooLarge)
            throw new InvalidDataException("The clipboard's pose is too large.");
        if (bytes.Length < 2)
            throw new InvalidDataException("The clipboard holds no pose.");
        return PoseFiles.Parse(bytes[1..]);
    }

    private static void WriteBones(Utf8JsonWriter writer, string name, ImmutableDictionary<string, MotionTransform> bones)
    {
        writer.WriteStartObject(name);
        foreach (var (bone, model) in bones.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            WriteBone(writer, bone, model);
        writer.WriteEndObject();
    }

    private static void WriteBone(Utf8JsonWriter writer, string name, MotionTransform model)
    {
        writer.WriteStartObject(name);
        WriteVector(writer, "Position", model.Position);
        WriteTurn(writer, "Rotation", model.Rotation);
        WriteVector(writer, "Scale", model.Scale);
        writer.WriteEndObject();
    }

    private static void WriteVector(Utf8JsonWriter writer, string name, Vector3 value)
    {
        writer.WriteStartObject(name);
        writer.WriteNumber("X", value.X);
        writer.WriteNumber("Y", value.Y);
        writer.WriteNumber("Z", value.Z);
        writer.WriteEndObject();
    }

    private static void WriteTurn(Utf8JsonWriter writer, string name, Quaternion value)
    {
        var turn = value.LengthSquared() < 1e-12f ? Quaternion.Identity : Quaternion.Normalize(value);
        writer.WriteStartObject(name);
        writer.WriteNumber("X", turn.X);
        writer.WriteNumber("Y", turn.Y);
        writer.WriteNumber("Z", turn.Z);
        writer.WriteNumber("W", turn.W);
        writer.WriteEndObject();
    }
}
