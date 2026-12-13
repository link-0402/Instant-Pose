using System.Collections.Immutable;
using System.IO.Compression;
using System.Numerics;
using System.Text;

namespace InstantPose.Posing;

/// <summary>One expression's target on one face bone: a move, a turn and a scale in the bone's parent's frame, applied in full at weight 1.</summary>
internal readonly record struct ExpressionBone(string Bone, MotionTransform Target);

/// <summary>
/// One slider of a race and sex: its id, where it sorts, the id of its other side (null when it has none), and its bones: one list, or for Blink
/// one list per face byte (<see cref="Faces"/>, in the file's order).
/// </summary>
internal sealed class ExpressionEntry(string id, int priority, string? pair, ImmutableArray<ExpressionBone> bones,
    ImmutableArray<(byte Face, ImmutableArray<ExpressionBone> Bones)> faces)
{
    public string Id { get; } = id;

    public int Priority { get; } = priority;

    public string? Pair { get; } = pair;

    /// <summary>The bones when the expression is the same for every face; empty when <see cref="Faces"/> holds them.</summary>
    public ImmutableArray<ExpressionBone> Bones { get; } = bones;

    /// <summary>The bones per face byte (Ktisis's <c>Skeletons</c>), empty for an expression the same on every face.</summary>
    public ImmutableArray<(byte Face, ImmutableArray<ExpressionBone> Bones)> Faces { get; } = faces;

    /// <summary>
    /// The face key the expression's bones come from for an actor whose raw <c>Customize.Face</c> byte is <paramref name="face"/>: that byte when
    /// it is a key, else the first key (Ktisis's fallback: a Miqo'te F with face byte 7 takes face 1's Blink). Null for an expression the same
    /// on every face.
    /// </summary>
    public byte? FaceKey(byte face)
    {
        if (Faces.IsEmpty)
            return null;
        foreach (var entry in Faces)
            if (entry.Face == face)
                return face;
        return Faces[0].Face;
    }

    /// <summary>The bones for an actor whose raw face byte is <paramref name="face"/> (<see cref="FaceKey"/>).</summary>
    public ImmutableArray<ExpressionBone> For(byte face)
    {
        if (Faces.IsEmpty)
            return Bones;
        var key = FaceKey(face);
        foreach (var entry in Faces)
            if (entry.Face == key)
                return entry.Bones;
        return Faces[0].Bones;
    }
}

/// <summary>One race and sex's sliders (<see cref="ExpressionData.Ids"/>, in that order), by its <c>RaceSexId</c> (801 for a Miqo'te F).</summary>
internal sealed record ExpressionSet(ushort RaceSexId, ImmutableArray<ExpressionEntry> Expressions);

/// <summary>
/// The face expression sliders' data (p9-map rows 47 and 89): Ktisis's 20 sliders and two of our own made from them, Lip bite L and R.
/// Ktisis's are its <c>Data/Library/Expressions/*.json</c> (GPL-3.0, rev 2c8015c6), 18 files, one per race and sex, each with the same 20
/// sliders over 55 <c>j_f_*</c> bones, captured in game by Ktisis's face library generator. Converted once, losslessly, to one compact file,
/// <c>Resources/Data/Expressions.bin</c>: every number in the file is the JSON's float32, bit for bit. The file is <c>IPEX</c>, a version byte,
/// then a raw Deflate stream of: the bone names; the sliders' ids, priorities and pairs; then per race and sex its id and, slider by slider, its
/// bones (or per face byte its bones), each a bone index and ten float32s (position xyz, rotation xyzw, scale xyz), little-endian.
/// <see cref="Read"/> trusts nothing and refuses the whole file with why, then adds the lip bite pair to every race and sex, built from that
/// race and sex's own Ktisis sliders (<see cref="LipBite"/>). No game access: the offline tests compile this file.
/// </summary>
internal static class ExpressionData
{
    /// <summary>The embedded file's resource name; the offline tests embed it under the same name.</summary>
    public const string Resource = "InstantPose.Data.Expressions.bin";

    public const byte Version = 1;

    /// <summary>The sliders the file holds, by id in Ktisis's file order.</summary>
    public static readonly ImmutableArray<string> FileIds =
    [
        "BrowUpL", "BrowUpR", "BrowFurrowL", "BrowFurrowR", "BlinkL", "BlinkR", "EyeWideL", "EyeWideR", "JawOpen", "CheekRaiseL", "CheekRaiseR",
        "SmileL", "SmileR", "GrinL", "GrinR", "FrownL", "FrownR", "UpperLipOpen", "LowerLipOpen", "LipPucker",
    ];

    /// <summary>Every slider by id: the file's (<see cref="FileIds"/>), then the lip bite pair <see cref="Read"/> adds. The order the weights are kept in.</summary>
    public static readonly ImmutableArray<string> Ids = [.. FileIds, "LipBiteL", "LipBiteR"];

    // Lip bite, per side: the lower lip's bones lifted (LowerLipOpen undone at LipBiteLift) and drawn in (LipPucker undone at LipBiteTuck), the
    // upper lip's raised off the teeth (UpperLipOpen at LipBiteTeeth), and the jaw opened a little (JawOpen at LipBiteJaw per side, about twice
    // that with both) so the lip has room in front of the lower teeth. The bones are named without their side's "_l" or "_r". First guesses, to tune after a look in game.
    private const float LipBiteLift = 1.0f;
    private const float LipBiteTuck = 0.6f;
    private const float LipBiteTeeth = 0.4f;
    private const float LipBiteJaw = 0.1f;
    private static readonly string[] LipBiteLower = ["j_f_dlip_01", "j_f_dlip_02", "j_f_dmlip_01", "j_f_dmlip_02", "j_f_dslip"];
    private static readonly string[] LipBiteUpper = ["j_f_ulip_01", "j_f_ulip_02", "j_f_umlip_01", "j_f_umlip_02"];
    private const string LipBiteJawBone = "j_f_ago";

    private static ReadOnlySpan<byte> Magic => "IPEX"u8;

    // Far more than the file holds (about 160 KB unpacked); a Deflate stream that unpacks past it is refused.
    private const int MaxBody = 4 * 1024 * 1024;

    /// <summary>The index of slider <paramref name="id"/> in <see cref="Ids"/>, or -1.</summary>
    public static int IndexOf(string id) => Ids.IndexOf(id);

    /// <summary>A slider's name for the window: Ktisis's words, "Brow up (L)" for <c>BrowUpL</c>; <paramref name="side"/> false leaves the side out.</summary>
    public static string Label(string id, bool side = true)
    {
        var paired = id.Length > 1 && id[^1] is 'L' or 'R' && char.IsLower(id[^2]);
        var core = paired ? id[..^1] : id;
        var text = new StringBuilder();
        foreach (var c in core)
        {
            if (char.IsUpper(c) && text.Length > 0)
                text.Append(' ').Append(char.ToLowerInvariant(c));
            else
                text.Append(c);
        }
        if (paired && side)
            text.Append(" (").Append(id[^1]).Append(')');
        return text.ToString();
    }

    /// <summary>The embedded file, read.</summary>
    public static IReadOnlyDictionary<ushort, ExpressionSet> Load()
    {
        using var stream = typeof(ExpressionData).Assembly.GetManifestResourceStream(Resource)
                           ?? throw new InvalidDataException($"The resource {Resource} is missing.");
        return Read(stream);
    }

    /// <summary>
    /// The sets in <paramref name="stream"/> by race and sex, each with the file's sliders and then the lip bite pair (<see cref="Ids"/>). Refused
    /// whole (<see cref="InvalidDataException"/>) for another magic or version, a stream that doesn't unpack or unpacks past 4 MB, a bone name
    /// that is empty, not printable ASCII or repeated, sliders other than <see cref="FileIds"/> in their order, a pair that isn't another slider
    /// pairing back, a race and sex of 0 or repeated, a bone index past the names or repeated in a list, a face byte repeated, a number that isn't
    /// finite, a turn that isn't a unit quaternion, a scale not above 0.001 (the blend divides by it), or a byte left over; and for a lip bite
    /// target that fails the same checks.
    /// </summary>
    public static IReadOnlyDictionary<ushort, ExpressionSet> Read(Stream stream)
    {
        Span<byte> head = stackalloc byte[5];
        if (stream.ReadAtLeast(head, head.Length, false) != head.Length || !head[..4].SequenceEqual(Magic))
            throw new InvalidDataException("The expression data isn't an IPEX file.");
        if (head[4] != Version)
            throw new InvalidDataException($"The expression data is version {head[4]}, not {Version}.");
        byte[] body;
        try
        {
            using var inflate = new DeflateStream(stream, CompressionMode.Decompress, true);
            using var copy = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = inflate.Read(buffer)) > 0)
            {
                copy.Write(buffer, 0, read);
                if (copy.Length > MaxBody)
                    throw new InvalidDataException("The expression data unpacks to more than 4 MB.");
            }
            body = copy.ToArray();
        }
        // A bad Deflate stream throws InvalidDataException itself.
        catch (IOException e)
        {
            throw new InvalidDataException($"The expression data doesn't unpack: {e.Message}");
        }
        using var reader = new BinaryReader(new MemoryStream(body), Encoding.ASCII);
        Dictionary<ushort, ExpressionSet> sets;
        try
        {
            sets = Parse(reader, body.Length);
        }
        catch (EndOfStreamException)
        {
            throw new InvalidDataException("The expression data ends too soon.");
        }
        foreach (var (race, set) in sets.ToArray())
            sets[race] = set with { Expressions = [.. set.Expressions, LipBite(set, "L"), LipBite(set, "R")] };
        return sets;
    }

    /// <summary>
    /// The lip bite slider of side <paramref name="side"/> ("L" or "R") for <paramref name="set"/>, the file's sliders, from that race and sex's
    /// own rows: on each of the side's lower lip bones LowerLipOpen's delta at <see cref="LipBiteLift"/> undone, then LipPucker's at
    /// <see cref="LipBiteTuck"/> undone; on the side's upper lip bones UpperLipOpen's delta at <see cref="LipBiteTeeth"/>; on <c>j_f_ago</c>
    /// JawOpen's at <see cref="LipBiteJaw"/>. A bone takes only the rows that list it and is left out when none does.
    /// </summary>
    private static ExpressionEntry LipBite(ExpressionSet set, string side)
    {
        var suffix = side == "L" ? "_l" : "_r";
        var (id, pair, priority) = side == "L" ? ("LipBiteL", "LipBiteR", 20) : ("LipBiteR", "LipBiteL", 21);
        ImmutableArray<ExpressionBone> Row(string row) => set.Expressions[FileIds.IndexOf(row)].Bones;
        var bones = ImmutableArray.CreateBuilder<ExpressionBone>();
        void Add(string bone, params (string Row, float Weight, bool Undo)[] parts)
        {
            MotionTransform? target = null;
            foreach (var (row, weight, undo) in parts)
            {
                if (Row(row).FirstOrDefault(entry => entry.Bone == bone) is not { Bone: not null } source)
                    continue;
                var delta = ExpressionBlend.At(source.Target, weight);
                if (undo)
                    delta = new MotionTransform(-delta.Position, Quaternion.Conjugate(delta.Rotation), Vector3.One / delta.Scale);
                target = target is { } before
                    ? new MotionTransform(before.Position + delta.Position, Quaternion.Normalize(before.Rotation * delta.Rotation), before.Scale * delta.Scale)
                    : delta;
            }
            if (target is not { } done)
                return;
            Check(done, $"{set.RaceSexId} {id} {bone}");
            bones.Add(new ExpressionBone(bone, done));
        }
        foreach (var bone in LipBiteLower)
            Add(bone + suffix, ("LowerLipOpen", LipBiteLift, true), ("LipPucker", LipBiteTuck, true));
        foreach (var bone in LipBiteUpper)
            Add(bone + suffix, ("UpperLipOpen", LipBiteTeeth, false));
        Add(LipBiteJawBone, ("JawOpen", LipBiteJaw, false));
        return new ExpressionEntry(id, priority, pair, bones.ToImmutable(), []);
    }

    private static Dictionary<ushort, ExpressionSet> Parse(BinaryReader reader, long length)
    {
        var bones = new string[reader.ReadByte()];
        for (var b = 0; b < bones.Length; b++)
        {
            bones[b] = Name(reader, "bone name");
            if (Array.IndexOf(bones, bones[b], 0, b) >= 0)
                throw new InvalidDataException($"The bone {bones[b]} is named twice.");
        }
        var count = reader.ReadByte();
        if (count != FileIds.Length)
            throw new InvalidDataException($"The data has {count} sliders, not {FileIds.Length}.");
        var heads = new (string Id, int Priority, int Pair)[count];
        for (var e = 0; e < count; e++)
        {
            var id = Name(reader, "slider id");
            if (id != FileIds[e])
                throw new InvalidDataException($"Slider {e + 1} is {id}, not {FileIds[e]}.");
            heads[e] = (id, reader.ReadByte(), reader.ReadByte());
        }
        for (var e = 0; e < count; e++)
        {
            var pair = heads[e].Pair;
            if (pair != byte.MaxValue && (pair >= count || pair == e || heads[pair].Pair != e))
                throw new InvalidDataException($"{heads[e].Id}'s pair isn't another slider that pairs back.");
        }
        var sets = new Dictionary<ushort, ExpressionSet>();
        var setCount = reader.ReadByte();
        for (var s = 0; s < setCount; s++)
        {
            var race = reader.ReadUInt16();
            if (race == 0 || sets.ContainsKey(race))
                throw new InvalidDataException($"The race and sex {race} is 0 or given twice.");
            var entries = ImmutableArray.CreateBuilder<ExpressionEntry>(count);
            for (var e = 0; e < count; e++)
            {
                var faceCount = reader.ReadByte();
                ImmutableArray<ExpressionBone> list = [];
                var faces = ImmutableArray.CreateBuilder<(byte, ImmutableArray<ExpressionBone>)>(faceCount);
                if (faceCount == 0)
                    list = List(reader, bones);
                for (var f = 0; f < faceCount; f++)
                {
                    var face = reader.ReadByte();
                    if (faces.Any(entry => entry.Item1 == face))
                        throw new InvalidDataException($"{race} {heads[e].Id}: face {face} is given twice.");
                    faces.Add((face, List(reader, bones)));
                }
                var (id, priority, pair) = heads[e];
                entries.Add(new ExpressionEntry(id, priority, pair == byte.MaxValue ? null : heads[pair].Id, list, faces.MoveToImmutable()));
            }
            sets[race] = new ExpressionSet(race, entries.MoveToImmutable());
        }
        if (reader.BaseStream.Position != length)
            throw new InvalidDataException("The expression data has bytes left over.");
        return sets;
    }

    private static ImmutableArray<ExpressionBone> List(BinaryReader reader, string[] bones)
    {
        var count = reader.ReadByte();
        var list = ImmutableArray.CreateBuilder<ExpressionBone>(count);
        for (var i = 0; i < count; i++)
        {
            var index = reader.ReadByte();
            if (index >= bones.Length)
                throw new InvalidDataException($"A bone index {index} is past the {bones.Length} names.");
            var bone = bones[index];
            if (list.Any(entry => entry.Bone == bone))
                throw new InvalidDataException($"The bone {bone} is listed twice in one slider.");
            var position = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            var rotation = new Quaternion(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            var scale = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            var target = new MotionTransform(position, rotation, scale);
            Check(target, bone);
            list.Add(new ExpressionBone(bone, target));
        }
        return list.MoveToImmutable();
    }

    /// <summary>Refuses a target (<paramref name="what"/> names its bone) with a number that isn't finite, a turn that isn't a unit quaternion or a scale not above 0.001.</summary>
    private static void Check(MotionTransform target, string what)
    {
        var (position, rotation, scale) = target;
        if (!Finite(position) || !Finite(scale) || !float.IsFinite(rotation.X) || !float.IsFinite(rotation.Y) || !float.IsFinite(rotation.Z) || !float.IsFinite(rotation.W))
            throw new InvalidDataException($"{what} holds a number that isn't finite.");
        if (MathF.Abs(rotation.Length() - 1) > 1e-3f)
            throw new InvalidDataException($"{what}'s turn isn't a unit quaternion.");
        if (scale.X <= 1e-3f || scale.Y <= 1e-3f || scale.Z <= 1e-3f)
            throw new InvalidDataException($"{what}'s scale isn't above 0.001.");
    }

    private static string Name(BinaryReader reader, string what)
    {
        var length = reader.ReadByte();
        var bytes = reader.ReadBytes(length);
        if (bytes.Length != length)
            throw new EndOfStreamException();
        if (length == 0 || bytes.Any(c => c is < 0x21 or > 0x7E))
            throw new InvalidDataException($"A {what} is empty or not printable ASCII.");
        return Encoding.ASCII.GetString(bytes);
    }

    private static bool Finite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    /// <summary>
    /// The sets as an IPEX file (<see cref="Read"/>'s layout), the sliders' priorities and pairs taken from the first set, the lip bite pair left
    /// out (<see cref="Read"/> makes it). What the one-off conversion wrote and the tests build corrupt files from. <see cref="ArgumentException"/>
    /// for sets that don't fit the layout.
    /// </summary>
    public static byte[] Write(IReadOnlyList<ExpressionSet> sets)
    {
        if (sets.Count is 0 or > byte.MaxValue)
            throw new ArgumentException("Give 1 to 255 sets.");
        var filed = sets.Select(set => set.Expressions.Where(entry => IndexOf(entry.Id) < FileIds.Length).ToList()).ToList();
        var names = filed.SelectMany(entries => entries)
            .SelectMany(entry => entry.Bones.Concat(entry.Faces.SelectMany(face => face.Bones)))
            .Select(bone => bone.Bone).Distinct().ToList();
        if (names.Count > byte.MaxValue)
            throw new ArgumentException("More than 255 bone names.");
        using var body = new MemoryStream();
        using (var writer = new BinaryWriter(body, Encoding.ASCII, true))
        {
            writer.Write((byte)names.Count);
            foreach (var name in names)
                WriteName(writer, name);
            var first = filed[0];
            writer.Write((byte)first.Count);
            foreach (var entry in first)
            {
                WriteName(writer, entry.Id);
                writer.Write((byte)entry.Priority);
                writer.Write(entry.Pair is { } pair ? (byte)first.FindIndex(other => other.Id == pair) : byte.MaxValue);
            }
            writer.Write((byte)sets.Count);
            for (var s = 0; s < sets.Count; s++)
            {
                writer.Write(sets[s].RaceSexId);
                foreach (var entry in filed[s])
                {
                    writer.Write((byte)entry.Faces.Length);
                    if (entry.Faces.IsEmpty)
                        WriteList(writer, entry.Bones, names);
                    foreach (var (face, bones) in entry.Faces)
                    {
                        writer.Write(face);
                        WriteList(writer, bones, names);
                    }
                }
            }
        }
        using var file = new MemoryStream();
        file.Write(Magic);
        file.WriteByte(Version);
        using (var deflate = new DeflateStream(file, CompressionLevel.SmallestSize, true))
            deflate.Write(body.GetBuffer(), 0, (int)body.Length);
        return file.ToArray();
    }

    private static void WriteList(BinaryWriter writer, ImmutableArray<ExpressionBone> bones, List<string> names)
    {
        writer.Write((byte)bones.Length);
        foreach (var (bone, target) in bones)
        {
            writer.Write((byte)names.IndexOf(bone));
            writer.Write(target.Position.X);
            writer.Write(target.Position.Y);
            writer.Write(target.Position.Z);
            writer.Write(target.Rotation.X);
            writer.Write(target.Rotation.Y);
            writer.Write(target.Rotation.Z);
            writer.Write(target.Rotation.W);
            writer.Write(target.Scale.X);
            writer.Write(target.Scale.Y);
            writer.Write(target.Scale.Z);
        }
    }

    private static void WriteName(BinaryWriter writer, string name)
    {
        var bytes = Encoding.ASCII.GetBytes(name);
        writer.Write((byte)bytes.Length);
        writer.Write(bytes);
    }
}
