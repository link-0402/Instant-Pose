using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace InstantPose.Posing.Contact;

/// <summary>LOD 0 of a model as the body surface needs it: its meshes, attribute names, bone names and shapes.</summary>
internal sealed record MdlModel(IReadOnlyList<MdlMesh> Meshes, IReadOnlyList<string> Attributes, IReadOnlyList<string> Bones, IReadOnlyList<MdlShape> Shapes);

/// <summary>
/// One mesh: its vertices (shape vertices included, stored after the mesh's own), their normals (null when the mesh has none), their skin
/// weights (null for a mesh without), and the triangles of each submesh, indexed into those vertices.
/// </summary>
internal sealed record MdlMesh(int MeshIndex, Vector3[] Positions, Vector3[]? Normals, MdlSkin? Skin, IReadOnlyList<MdlSubmesh> Submeshes);

/// <summary>
/// The bones that move a mesh's vertices: vertex v has <see cref="Influences"/> slots from v × Influences on, each a model bone (an index into
/// <see cref="MdlModel.Bones"/>, or -1) with its weight from 0 to 1.
/// </summary>
internal sealed record MdlSkin(int Influences, int[] Bones, float[] Weights);

/// <summary>A submesh's triangles, the attributes that must be enabled for the game to draw it, and where its indices start among its mesh's.</summary>
internal sealed record MdlSubmesh(int SubmeshIndex, int[] Indices, uint AttributeMask, int MeshIndexStart);

/// <summary>A shape and the LOD 0 meshes it changes.</summary>
internal sealed record MdlShape(string Name, IReadOnlyList<MdlShapeMesh> Meshes);

/// <summary>
/// One mesh's part of a shape: while the shape is on, the mesh's index at <see cref="Indices"/>[i] (counted from the mesh's first index) draws
/// vertex <see cref="Vertices"/>[i] instead.
/// </summary>
internal sealed record MdlShapeMesh(int MeshIndex, int[] Indices, int[] Vertices);

/// <summary>
/// Reads LOD 0 of a Dawntrail (V6) model: positions, normals, skin weights through each mesh's bone table (4 influences, or 8 in a UShort4
/// element), submeshes with their attribute masks, bone names and shapes. Copied from Instant Edit's <c>Services/Previews/ModelMeshReader.cs</c>
/// without the UVs and material names. The vertex and index data are found from the file header's offsets, not the LOD's (the vault's MDL
/// note), and blend indices go through the mesh's bone table, never the submesh bone maps (which Instant Edit's own exporter writes one map
/// late). V5 models are refused, as there. No game access: the offline tests compile this file.
/// </summary>
internal static class MdlReader
{
    public const uint V5 = 0x01000005;
    public const uint V6 = 0x01000006;

    // The game draws at most 8 MiB of vertex buffer per LOD; some mods ship more, and the game still loads them, so this only bounds the read.
    private const long MaxVertexBufferBytes = 32 << 20;
    private const int FileHeaderSize = 68;
    private const int VertexDeclarationSize = 17 * 8;
    private const int StringHeaderSize = 8;
    private const int MeshHeaderSize = 56;
    private const int ElementIdSize = 32;
    private const int LodSize = 60;
    private const int ExtraLodSize = 40;
    private const int MeshSize = 36;
    private const int TerrainShadowMeshSize = 20;
    private const int SubmeshSize = 16;
    private const int TerrainShadowSubmeshSize = 12;
    private const int ShapeSize = 16;
    private const int ShapeMeshSize = 12;

    private const byte UsagePosition = 0;
    private const byte UsageWeights = 1;
    private const byte UsageIndices = 2;
    private const byte UsageNormal = 3;

    private const byte TypeSingle3 = 2;
    private const byte TypeSingle4 = 3;
    private const byte TypeUByte4 = 5;
    private const byte TypeNByte4 = 8;
    private const byte TypeHalf4 = 14;
    private const byte TypeUShort4 = 17;

    private readonly record struct Element(byte Stream, byte Offset, byte Type);

    /// <summary>
    /// The most vertices all the LOD-0 meshes of one model may decode to. A mesh holds 65535 at most and a file may declare 256 meshes that
    /// all read the same vertex stream, so the file's size alone does not bound what is decoded.
    /// </summary>
    private const long MaxModelVertices = 2_000_000;

    // The most bone table entries and shape values one model may decode in all. Tables and shape meshes may overlap in a hostile file, so the
    // file's size alone doesn't bound them; a game model has some hundreds of each and a heavy mod some tens of thousands.
    private const long MaxBoneTableEntries = 1 << 18;
    private const long MaxShapeValues = 1 << 21;

    public static MdlModel Read(byte[] bytes)
    {
        Require(bytes.Length >= FileHeaderSize + StringHeaderSize, "file header");
        var version = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        if (version != V6)
            throw new NotSupportedException(version == V5 ? "Only Dawntrail (V6) models are read." : $"Unsupported MDL version 0x{version:X8}.");

        var declarationCount = U16(bytes, 12);
        var vertexOffset = U32(bytes, 16);
        var indexOffset = U32(bytes, 28);
        var vertexBufferSize = U32(bytes, 40);
        var indexBufferSize = U32(bytes, 52);
        if (bytes[64] == 0)
            throw new InvalidDataException("The model has no LOD.");
        if (vertexBufferSize > MaxVertexBufferBytes)
            throw new NotSupportedException("The LOD-0 vertex buffer is too large.");
        if (declarationCount > 256)
            throw new InvalidDataException("The model has too many vertex layouts.");
        Require((long)vertexOffset + vertexBufferSize <= bytes.Length, "vertex buffer");
        Require((long)indexOffset + indexBufferSize <= bytes.Length, "index buffer");

        var positions = new Element?[declarationCount];
        var normals = new Element?[declarationCount];
        var weights = new Element?[declarationCount];
        var indices = new Element?[declarationCount];
        for (var d = 0; d < declarationCount; d++)
        {
            var declaration = FileHeaderSize + d * VertexDeclarationSize;
            Require(declaration + VertexDeclarationSize <= bytes.Length, "vertex declaration");
            for (var e = 0; e < 17; e++)
            {
                var at = declaration + e * 8;
                var stream = bytes[at];
                if (stream == 0xFF)
                    break;
                var element = new Element(stream, bytes[at + 1], bytes[at + 2]);
                var usage = bytes[at + 3];
                if (usage == UsagePosition) positions[d] = element;
                else if (usage == UsageNormal) normals[d] = element;
                // The first weights and indices are the ones the game skins with.
                else if (usage == UsageWeights) weights[d] ??= element;
                else if (usage == UsageIndices) indices[d] ??= element;
            }
        }

        var stringHeader = checked(FileHeaderSize + declarationCount * VertexDeclarationSize);
        Require(stringHeader + StringHeaderSize <= bytes.Length, "string table header");
        var stringSize = U32(bytes, stringHeader + 4);
        var stringBlock = stringHeader + StringHeaderSize;
        Require((long)stringBlock + stringSize <= bytes.Length, "string table");
        var meshHeader = checked(stringBlock + (int)stringSize);
        Require(meshHeader + MeshHeaderSize <= bytes.Length, "mesh header");
        var meshCount = U16(bytes, meshHeader + 4);
        var attributeCount = U16(bytes, meshHeader + 6);
        var submeshCount = U16(bytes, meshHeader + 8);
        var materialCount = U16(bytes, meshHeader + 10);
        var elementIdCount = U16(bytes, meshHeader + 24);
        var terrainShadowMeshCount = bytes[meshHeader + 26];
        var flags2 = bytes[meshHeader + 27];
        var terrainShadowSubmeshCount = U16(bytes, meshHeader + 38);

        var lodTable = checked(meshHeader + MeshHeaderSize + elementIdCount * ElementIdSize);
        var meshTable = checked(lodTable + 3 * LodSize + ((flags2 & 0x10) != 0 ? 3 * ExtraLodSize : 0));
        var attributeTable = checked(meshTable + meshCount * MeshSize);
        var submeshTable = checked(attributeTable + attributeCount * 4 + terrainShadowMeshCount * TerrainShadowMeshSize);
        var materialTable = checked(submeshTable + submeshCount * SubmeshSize + terrainShadowSubmeshCount * TerrainShadowSubmeshSize);
        Require(materialTable + materialCount * 4 <= bytes.Length, "material table");

        var attributes = ReadNames(bytes, attributeTable, attributeCount, stringBlock, (int)stringSize);
        var boneNameTable = materialTable + materialCount * 4;
        var (bones, boneTables) = ReadBones(bytes, meshHeader, boneNameTable, stringBlock, (int)stringSize);

        var lod0MeshIndex = U16(bytes, lodTable);
        var lod0MeshCount = U16(bytes, lodTable + 2);
        if (lod0MeshIndex + lod0MeshCount > meshCount)
            throw new InvalidDataException("LOD 0 references meshes outside the mesh table.");
        var indexTotal = (int)(indexBufferSize / 2);

        var parts = new List<MdlMesh>();
        var meshStarts = new Dictionary<uint, (int Mesh, uint IndexCount, int VertexCount)>();
        // The submeshes of a model split its index buffer, so together they read about as many indices as it holds. Ranges may overlap in a
        // corrupt or hostile file, which would copy the buffer that many times; twice what it holds is already generous.
        long totalVertices = 0, emittedIndices = 0;
        var indexBudget = 2L * indexTotal + 65536;
        for (var m = lod0MeshIndex; m < lod0MeshIndex + lod0MeshCount; m++)
        {
            var mesh = meshTable + m * MeshSize;
            int vertexCount = U16(bytes, mesh);
            var indexCount = U32(bytes, mesh + 4);
            int firstSubmesh = U16(bytes, mesh + 10);
            int meshSubmeshCount = U16(bytes, mesh + 12);
            var startIndex = U32(bytes, mesh + 16);
            if (vertexCount == 0 || indexCount < 3)
                continue;
            totalVertices += vertexCount;
            if (totalVertices > MaxModelVertices)
                throw new InvalidDataException("The model has too many vertices.");
            if (m >= declarationCount || positions[m] is not { } position)
                throw new NotSupportedException("A mesh has no position data.");
            meshStarts.TryAdd(startIndex, (m, indexCount, vertexCount));

            var meshPositions = new Vector3[vertexCount];
            DecodeStream(bytes, vertexOffset, mesh, position, vertexCount, (v, at, type) =>
                meshPositions[v] = Finite(ReadVector3(bytes, at, type, "position")));
            Vector3[]? meshNormals = null;
            if (normals[m] is { } normal)
            {
                var read = meshNormals = new Vector3[vertexCount];
                DecodeStream(bytes, vertexOffset, mesh, normal, vertexCount, (v, at, type) =>
                    read[v] = SafeNormalize(ReadVector3(bytes, at, type, "normal")));
            }

            var ranges = new List<(int Index, long Start, long Count, uint Mask)>();
            if (meshSubmeshCount == 0)
                ranges.Add((-1, startIndex, indexCount, 0));
            else
            {
                Require(firstSubmesh + meshSubmeshCount <= submeshCount, "submesh range");
                for (var s = firstSubmesh; s < firstSubmesh + meshSubmeshCount; s++)
                {
                    var submesh = submeshTable + s * SubmeshSize;
                    ranges.Add((s, U32(bytes, submesh), U32(bytes, submesh + 4), U32(bytes, submesh + 8)));
                }
            }

            var submeshes = new List<MdlSubmesh>();
            foreach (var (index, start, count, mask) in ranges)
            {
                if (count < 3)
                    continue;
                if (start + count > indexTotal)
                    throw new InvalidDataException("A submesh reads past the index buffer.");
                emittedIndices += count - count % 3;
                if (emittedIndices > indexBudget)
                    throw new InvalidDataException("The submeshes reference the index buffer too many times.");
                var triangleIndices = new int[count - count % 3];
                for (var i = 0; i < triangleIndices.Length; i++)
                {
                    int vertex = U16(bytes, (int)(indexOffset + (start + i) * 2));
                    if (vertex >= vertexCount)
                        throw new InvalidDataException("A vertex index points outside its mesh.");
                    triangleIndices[i] = vertex;
                }
                submeshes.Add(new MdlSubmesh(index, triangleIndices, mask, (int)(start - startIndex)));
            }
            if (submeshes.Count > 0)
                parts.Add(new MdlMesh(m, meshPositions, meshNormals,
                    weights[m] is { } weightElement && indices[m] is { } indexElement
                        ? ReadSkin(bytes, vertexOffset, mesh, weightElement, indexElement, vertexCount, BoneTable(boneTables, U16(bytes, mesh + 14)))
                        : null,
                    submeshes));
        }

        if (parts.Count == 0)
            throw new NotSupportedException("LOD 0 has no renderable triangles.");
        return new MdlModel(parts, attributes, bones, ReadShapes(bytes, meshHeader, boneNameTable, stringBlock, (int)stringSize, meshStarts));
    }

    /// <summary>
    /// The bone names, which follow the material names, and the bone tables after them: a mesh's blend indices count in its table, whose
    /// entries count in the bone names. Each V6 table is a header of its start (in 4-byte steps from the header) and length.
    /// </summary>
    private static (IReadOnlyList<string> Names, int[][] Tables) ReadBones(byte[] bytes, int meshHeader, int boneNameTable, int stringBlock, int stringSize)
    {
        int boneCount = U16(bytes, meshHeader + 12);
        int boneTableCount = U16(bytes, meshHeader + 14);
        Require(boneNameTable + boneCount * 4 <= bytes.Length, "bone names");
        var names = ReadNames(bytes, boneNameTable, boneCount, stringBlock, stringSize);
        var tablesAt = boneNameTable + boneCount * 4;
        var tables = new int[boneTableCount][];
        long entries = 0;
        for (var t = 0; t < boneTableCount; t++)
        {
            var header = tablesAt + t * 4;
            int offset = U16(bytes, header), count = U16(bytes, header + 2);
            if ((entries += count) > MaxBoneTableEntries)
                throw new InvalidDataException("The model's bone tables are too large.");
            var start = header + offset * 4;
            Require(start + count * 2 <= bytes.Length, "bone table");
            tables[t] = new int[count];
            for (var i = 0; i < count; i++)
                if ((tables[t][i] = U16(bytes, start + i * 2)) >= boneCount)
                    throw new InvalidDataException("A bone table references a bone outside the bone list.");
        }
        return (names, tables);
    }

    private static int[] BoneTable(int[][] tables, int index) => index < tables.Length ? tables[index] : [];

    /// <summary>
    /// Each vertex's bones, through the mesh's bone table, and weights: a byte each, four of them, or eight in a UShort4 element, as the game's
    /// vertex shader reads them. A blend index outside the table, or a slot without weight, gets bone -1.
    /// </summary>
    private static MdlSkin ReadSkin(byte[] bytes, uint vertexOffset, int mesh, Element weights, Element indices, int vertexCount, int[] table)
    {
        var influences = Math.Min(SkinWidth(weights.Type), SkinWidth(indices.Type));
        var bones = new int[vertexCount * influences];
        var amounts = new float[vertexCount * influences];
        DecodeStream(bytes, vertexOffset, mesh, weights, vertexCount, (v, at, _) =>
        {
            for (var i = 0; i < influences; i++)
                amounts[v * influences + i] = bytes[at + i] / 255f;
        });
        DecodeStream(bytes, vertexOffset, mesh, indices, vertexCount, (v, at, _) =>
        {
            for (var i = 0; i < influences; i++)
            {
                var slot = bytes[at + i];
                bones[v * influences + i] = slot < table.Length && amounts[v * influences + i] > 0 ? table[slot] : -1;
            }
        });
        return new MdlSkin(influences, bones, amounts);
    }

    private static int SkinWidth(byte type) => type switch
    {
        TypeUByte4 or TypeNByte4 => 4,
        TypeUShort4 => 8,
        _ => throw new NotSupportedException($"Unsupported skin weight layout (type {type})."),
    };

    /// <summary>
    /// The shape table and each shape's LOD-0 meshes, which follow the bone names and bone tables. A shape mesh names its mesh by the mesh's
    /// first index; its values count indices from there. A shape mesh whose start matches no LOD 0 mesh with vertices is skipped.
    /// </summary>
    private static List<MdlShape> ReadShapes(byte[] bytes, int meshHeader, int boneNameTable, int stringBlock, int stringSize,
        Dictionary<uint, (int Mesh, uint IndexCount, int VertexCount)> meshStarts)
    {
        int boneCount = U16(bytes, meshHeader + 12);
        int boneTableCount = U16(bytes, meshHeader + 14);
        int shapeCount = U16(bytes, meshHeader + 16);
        int shapeMeshCount = U16(bytes, meshHeader + 18);
        int shapeValueCount = U16(bytes, meshHeader + 20);
        int boneTableArrayCount = U16(bytes, meshHeader + 44);
        var shapeTable = checked(boneNameTable + boneCount * 4 + boneTableCount * 4 + boneTableArrayCount * 2);
        var shapeMeshTable = checked(shapeTable + shapeCount * ShapeSize);
        var shapeValueTable = checked(shapeMeshTable + shapeMeshCount * ShapeMeshSize);
        Require(shapeValueTable + shapeValueCount * 4 <= bytes.Length, "shape table");

        var shapes = new List<MdlShape>(shapeCount);
        long values = 0;
        for (var s = 0; s < shapeCount; s++)
        {
            var shape = shapeTable + s * ShapeSize;
            var nameOffset = U32(bytes, shape);
            if (nameOffset >= stringSize)
                throw new InvalidDataException("A shape name points outside the string table.");
            var nameEnd = Array.IndexOf(bytes, (byte)0, stringBlock + (int)nameOffset, stringSize - (int)nameOffset);
            if (nameEnd < 0)
                throw new InvalidDataException("A shape name in the string table is not terminated.");
            var name = Encoding.UTF8.GetString(bytes, stringBlock + (int)nameOffset, nameEnd - stringBlock - (int)nameOffset);
            // LOD 0's range of shape meshes; the other LODs' follow in the same table.
            int first = U16(bytes, shape + 4);
            int count = U16(bytes, shape + 10);
            Require(first + count <= shapeMeshCount, "shape mesh range");
            var meshes = new List<MdlShapeMesh>();
            for (var sm = first; sm < first + count; sm++)
            {
                var shapeMesh = shapeMeshTable + sm * ShapeMeshSize;
                var meshStart = U32(bytes, shapeMesh);
                var valueCount = U32(bytes, shapeMesh + 4);
                var valueOffset = U32(bytes, shapeMesh + 8);
                if (valueOffset + (long)valueCount > shapeValueCount)
                    throw new InvalidDataException("A shape reads past the shape values.");
                if (!meshStarts.TryGetValue(meshStart, out var mesh))
                    continue;
                if ((values += valueCount) > MaxShapeValues)
                    throw new InvalidDataException("The model's shapes are too large.");
                var indices = new int[valueCount];
                var vertices = new int[valueCount];
                for (var v = 0; v < valueCount; v++)
                {
                    var value = shapeValueTable + (int)(valueOffset + v) * 4;
                    indices[v] = U16(bytes, value);
                    vertices[v] = U16(bytes, value + 2);
                    if (indices[v] >= mesh.IndexCount || vertices[v] >= mesh.VertexCount)
                        throw new InvalidDataException("A shape points outside its mesh.");
                }
                meshes.Add(new MdlShapeMesh(mesh.Mesh, indices, vertices));
            }
            shapes.Add(new MdlShape(name, meshes));
        }
        return shapes;
    }

    private static void DecodeStream(byte[] bytes, uint vertexOffset, int mesh, Element element, int vertexCount, Action<int, int, byte> read)
    {
        var size = element.Type switch
        {
            1 => 8,
            TypeSingle3 => 12,
            TypeSingle4 => 16,
            TypeUByte4 => 4,
            TypeNByte4 => 4,
            13 => 4,
            TypeHalf4 => 8,
            TypeUShort4 => 8,
            _ => throw new NotSupportedException($"Unsupported vertex element type {element.Type}."),
        };
        if (element.Stream > 2)
            throw new InvalidDataException("A vertex element references an invalid stream.");
        var streamOffset = U32(bytes, mesh + 20 + element.Stream * 4);
        int stride = bytes[mesh + 32 + element.Stream];
        if (stride < size || element.Offset + size > stride)
            throw new InvalidDataException("A vertex stream stride is inconsistent.");
        var first = checked((long)vertexOffset + streamOffset);
        var end = checked(first + (long)(vertexCount - 1) * stride + element.Offset + size);
        if (first < 0 || end > bytes.Length)
            throw new InvalidDataException("The vertex buffer is truncated.");
        for (var v = 0; v < vertexCount; v++)
            read(v, (int)(first + (long)v * stride + element.Offset), element.Type);
    }

    private static Vector3 ReadVector3(byte[] bytes, int at, byte type, string what) => type switch
    {
        TypeSingle3 or TypeSingle4 => new Vector3(F32(bytes, at), F32(bytes, at + 4), F32(bytes, at + 8)),
        TypeHalf4 => new Vector3(F16(bytes, at), F16(bytes, at + 2), F16(bytes, at + 4)),
        TypeNByte4 => new Vector3(bytes[at] / 255f * 2f - 1f, bytes[at + 1] / 255f * 2f - 1f, bytes[at + 2] / 255f * 2f - 1f),
        _ => throw new NotSupportedException($"Unsupported {what} layout (type {type})."),
    };

    private static IReadOnlyList<string> ReadNames(byte[] bytes, int table, int count, int block, int blockSize)
    {
        var names = new string[count];
        for (var i = 0; i < count; i++)
        {
            var offset = U32(bytes, table + i * 4);
            if (offset >= blockSize)
                throw new InvalidDataException("A name points outside the string table.");
            var start = block + (int)offset;
            var end = Array.IndexOf(bytes, (byte)0, start, blockSize - (int)offset);
            if (end < 0)
                throw new InvalidDataException("A name in the string table is not terminated.");
            names[i] = Encoding.UTF8.GetString(bytes, start, end - start);
        }
        return names;
    }

    private static Vector3 Finite(Vector3 value)
        => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z) ? value : Vector3.Zero;

    // A normal that can't be read becomes zero, so the surface falls back to the triangle's own normal there.
    private static Vector3 SafeNormalize(Vector3 value)
    {
        value = Finite(value);
        var length = value.Length();
        return length > 1e-6f ? value / length : Vector3.Zero;
    }

    private static ushort U16(byte[] bytes, int at)
    {
        Require(at >= 0 && at + 2 <= bytes.Length, "model data");
        return BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(at, 2));
    }

    private static uint U32(byte[] bytes, int at)
    {
        Require(at >= 0 && at + 4 <= bytes.Length, "model data");
        return BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at, 4));
    }

    private static float F32(byte[] bytes, int at) => BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(at, 4));
    private static float F16(byte[] bytes, int at) => (float)BitConverter.Int16BitsToHalf(BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(at, 2)));

    private static void Require(bool condition, string what)
    {
        if (!condition)
            throw new InvalidDataException($"The {what} is outside the file.");
    }
}
