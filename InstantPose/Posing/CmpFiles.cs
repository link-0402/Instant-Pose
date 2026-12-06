using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using System.Text.Json;

namespace InstantPose.Posing;

/// <summary>
/// CMTool poses (.cmp), the format before Anamnesis's .pose: a JSON object with the race and, per bone by Anamnesis's name, its turn as a
/// string of sixteen hex bytes (four little-endian floats, x y z w) and its scale under the name with "Size" after it (twelve bytes).
/// There are no positions. Ported from Brio's <c>Files/CMToolPoseFile.cs</c> (<c>Upgrade</c>, <c>StringToBone</c>, <c>StringToByteArray</c>;
/// MIT, from Anamnesis's <c>CmToolPoseFile.cs</c>): the race read as a number, the Hrothgar bones left out unless the race is Hrothgar and
/// the Viera ones unless it is Viera, the names made the game's. Read by key rather than through Brio's class of every bone, so a bone
/// Brio's class lacks is read too (and counted missing when the actor lacks it). Two changes: a bone whose turn is missing, "null", of no
/// length or not finite is not in the file (Brio gave it a zero quaternion), and the scale of <c>ClothSideALeft</c> is read from the key
/// CMTool spells "ClothSideALefSizet", which Brio took for a bone. The bones' positions are zero: an import takes rotations only
/// (<see cref="ImportSource.Effective"/>). No game access: the offline tests compile this file.
/// </summary>
internal static class CmpFiles
{
    public const string Extension = ".cmp";

    // Brio's Races.
    private const int Hrothgar = 7, Viera = 8;

    // The scale key CMTool misspells.
    private const string MisspeltScale = "ClothSideALefSizet";

    /// <summary>The pose in <paramref name="bytes"/>; <see cref="InvalidDataException"/> for anything that isn't a CMTool pose.</summary>
    public static PoseFile Parse(byte[] bytes)
    {
        if (bytes.Length > PoseFiles.MaximumBytes)
            throw new InvalidDataException("The file is too large for a pose.");
        try
        {
            return Read(bytes);
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException or JsonException or ArgumentException or OverflowException)
        {
            throw new InvalidDataException("The file is not a CMTool pose.");
        }
    }

    private static PoseFile Read(byte[] bytes)
    {
        var start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        using var document = JsonDocument.Parse(bytes.AsMemory(start),
            new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("The file is not a CMTool pose.");
        // Brio: "Legacy pose file has no race specified".
        if (!root.TryGetProperty("Race", out var raceValue))
            throw new InvalidDataException("The CMTool pose has no race.");
        int race = raceValue.ValueKind switch
        {
            JsonValueKind.String => byte.Parse(raceValue.GetString() ?? "", NumberStyles.Integer, CultureInfo.InvariantCulture),
            JsonValueKind.Number => raceValue.GetByte(),
            _ => throw new InvalidDataException("The CMTool pose has no race."),
        };

        var turns = new Dictionary<string, Quaternion>(StringComparer.Ordinal);
        var scales = new Dictionary<string, Vector3>(StringComparer.Ordinal);
        foreach (var property in root.EnumerateObject())
        {
            var key = property.Name;
            if (key is "Race" or "Type" || property.Value.ValueKind != JsonValueKind.String)
                continue;
            var text = property.Value.GetString();
            if (string.IsNullOrEmpty(text) || text == "null")
                continue;
            var scaleOf = key == MisspeltScale ? "ClothSideALeft" : key.EndsWith("Size", StringComparison.Ordinal) ? key[..^4] : null;
            var bone = scaleOf ?? key;
            if (bone.Length == 0 || bone.StartsWith("Hroth", StringComparison.Ordinal) && race != Hrothgar ||
                bone.StartsWith("Viera", StringComparison.Ordinal) && race != Viera)
                continue;
            var data = Bytes(text, key);
            if (scaleOf != null)
            {
                if (data.Length < 12)
                    throw new InvalidDataException($"{key} can't be read.");
                var scale = new Vector3(BitConverter.ToSingle(data, 0), BitConverter.ToSingle(data, 4), BitConverter.ToSingle(data, 8));
                if (float.IsFinite(scale.X) && float.IsFinite(scale.Y) && float.IsFinite(scale.Z))
                    scales[bone] = scale;
                continue;
            }
            if (data.Length < 16)
                throw new InvalidDataException($"{key} can't be read.");
            double x = BitConverter.ToSingle(data, 0), y = BitConverter.ToSingle(data, 4), z = BitConverter.ToSingle(data, 8), w = BitConverter.ToSingle(data, 12);
            var length = Math.Sqrt(x * x + y * y + z * z + w * w);
            // A turn of no length (or not finite) isn't a turn: the bone is left out, not turned to a zero quaternion.
            if (double.IsFinite(length) && length >= 1e-6)
                turns[bone] = new Quaternion((float)(x / length), (float)(y / length), (float)(z / length), (float)(w / length));
        }

        var bones = ImmutableDictionary.CreateBuilder<string, MotionTransform>(StringComparer.Ordinal);
        foreach (var (bone, turn) in turns)
            bones[AnamnesisBoneNames.ToGame(bone)] = new MotionTransform(Vector3.Zero, turn, scales.TryGetValue(bone, out var scale) ? scale : Vector3.One);
        if (bones.Count == 0)
            throw new InvalidDataException("The CMTool pose has no rotations.");
        return new PoseFile("CMTool", bones.ToImmutable()) { TypeName = "CMTool Pose" };
    }

    /// <summary>Brio's <c>StringToByteArray</c>: the text trimmed and split at spaces, each part a hex byte.</summary>
    private static byte[] Bytes(string hex, string key)
    {
        var parts = hex.Trim().Split(' ');
        var data = new byte[parts.Length];
        for (var i = 0; i < parts.Length; i++)
            if (!byte.TryParse(parts[i], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out data[i]))
                throw new InvalidDataException($"{key} can't be read.");
        return data;
    }
}
