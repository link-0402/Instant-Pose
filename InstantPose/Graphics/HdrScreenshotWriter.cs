using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Text;

namespace InstantPose.Graphics;

internal enum HdrScreenshotFormat
{
    Hdr10Png = 0,
    OpenExr = 1,
}

/// <summary>
/// Pure C# encoders for 16-bit BT.2100 PQ HDR10 PNG (with <c>cICP</c> chunk) and uncompressed half-float OpenEXR (<c>.exr</c>).
/// Zero external NuGet dependencies: compiled into both InstantPose and InstantPose.Tests.
/// </summary>
internal static class HdrScreenshotWriter
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static Vector3 LinearRec709ToRec2020(Vector3 c)
    {
        var r = MathF.Max(0f, 0.6274039149f * c.X + 0.3292830288f * c.Y + 0.0433130674f * c.Z);
        var g = MathF.Max(0f, 0.0690972880f * c.X + 0.9195404053f * c.Y + 0.0113623152f * c.Z);
        var b = MathF.Max(0f, 0.0163914394f * c.X + 0.0880133063f * c.Y + 0.8955952525f * c.Z);
        return new Vector3(r, g, b);
    }

    public static float LinearNitsToPq(float nits)
    {
        if (!float.IsFinite(nits) || nits <= 0f)
            return 0f;
        const float m1 = 0.1593017578125f;
        const float m2 = 78.84375f;
        const float c1 = 0.8359375f;
        const float c2 = 18.8515625f;
        const float c3 = 18.6875f;
        var l = Math.Clamp(nits / 10000f, 0f, 1f);
        var lm1 = MathF.Pow(l, m1);
        return Math.Clamp(MathF.Pow((c1 + c2 * lm1) / (1f + c3 * lm1), m2), 0f, 1f);
    }

    /// <summary>
    /// Writes a 16-bit RGB PNG tagged with <c>cICP</c> (BT.2020 primaries, SMPTE ST.2084 PQ transfer, identity RGB, full range).
    /// Input pixels are <c>RGBA16F</c> linear display luminance in nits (Rec.709 primaries).
    /// </summary>
    public static void WriteHdr10Png(Stream output, uint width, uint height, ReadOnlySpan<Half> rgba16fNits)
    {
        if (width == 0 || height == 0)
            throw new ArgumentOutOfRangeException(nameof(width));
        var expected = checked((int)(width * height * 4));
        if (rgba16fNits.Length < expected)
            throw new ArgumentException("Pixel buffer too small.", nameof(rgba16fNits));

        output.Write(PngSignature);

        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr[0..4], width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr[4..8], height);
        ihdr[8] = 16; // 16-bit per channel
        ihdr[9] = 2;  // RGB (no alpha)
        ihdr[10] = 0; // Deflate
        ihdr[11] = 0; // Standard filtering
        ihdr[12] = 0; // Non-interlaced
        WritePngChunk(output, "IHDR"u8, ihdr);

        // cICP: Primaries=9 (BT.2020), Transfer=16 (SMPTE ST 2084 PQ), Matrix=0 (RGB), VideoFullRange=1
        ReadOnlySpan<byte> cicp = [9, 16, 0, 1];
        WritePngChunk(output, "cICP"u8, cicp);

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            var rowBytes = checked((int)(1 + width * 6));
            var rowBuf = new byte[rowBytes];
            for (var y = 0u; y < height; y++)
            {
                rowBuf[0] = 0; // Filter None
                var srcRow = (int)(y * width * 4);
                var dst = 1;
                for (var x = 0u; x < width; x++)
                {
                    var p = srcRow + (int)(x * 4);
                    var nits709 = new Vector3(
                        MathF.Max(0f, (float)rgba16fNits[p]),
                        MathF.Max(0f, (float)rgba16fNits[p + 1]),
                        MathF.Max(0f, (float)rgba16fNits[p + 2]));
                    var nits2020 = LinearRec709ToRec2020(nits709);
                    var pqR = (ushort)Math.Clamp((int)MathF.Round(LinearNitsToPq(nits2020.X) * 65535f), 0, 65535);
                    var pqG = (ushort)Math.Clamp((int)MathF.Round(LinearNitsToPq(nits2020.Y) * 65535f), 0, 65535);
                    var pqB = (ushort)Math.Clamp((int)MathF.Round(LinearNitsToPq(nits2020.Z) * 65535f), 0, 65535);
                    BinaryPrimitives.WriteUInt16BigEndian(rowBuf.AsSpan(dst, 2), pqR);
                    BinaryPrimitives.WriteUInt16BigEndian(rowBuf.AsSpan(dst + 2, 2), pqG);
                    BinaryPrimitives.WriteUInt16BigEndian(rowBuf.AsSpan(dst + 4, 2), pqB);
                    dst += 6;
                }
                zlib.Write(rowBuf, 0, rowBytes);
            }
        }

        WritePngChunk(output, "IDAT"u8, compressed.GetBuffer().AsSpan(0, (int)compressed.Length));
        WritePngChunk(output, "IEND"u8, ReadOnlySpan<byte>.Empty);
    }

    /// <summary>
    /// Writes an uncompressed half-float RGB OpenEXR image (<c>scRGB</c> where <c>1.0 = 80 nits</c>).
    /// Input pixels are <c>RGBA16F</c> linear display luminance in nits; converted to scRGB (<c>nits / 80.0</c>).
    /// </summary>
    public static void WriteOpenExr(Stream output, uint width, uint height, ReadOnlySpan<Half> rgba16fNits)
    {
        if (width == 0 || height == 0)
            throw new ArgumentOutOfRangeException(nameof(width));
        var expected = checked((int)(width * height * 4));
        if (rgba16fNits.Length < expected)
            throw new ArgumentException("Pixel buffer too small.", nameof(rgba16fNits));

        using var header = new MemoryStream();
        WriteUInt32Le(header, 0x01312F76u); // OpenEXR magic
        WriteUInt32Le(header, 2u);          // Version 2, single-part scanline

        // channels (chlist, sorted alphabetically: B, G, R)
        using (var ch = new MemoryStream())
        {
            WriteExrChannel(ch, "B"u8);
            WriteExrChannel(ch, "G"u8);
            WriteExrChannel(ch, "R"u8);
            ch.WriteByte(0);
            WriteExrAttr(header, "channels"u8, "chlist"u8, ch.ToArray());
        }

        WriteExrAttr(header, "compression"u8, "compression"u8, [0]); // NO_COMPRESSION
        Span<byte> box = stackalloc byte[16];
        BinaryPrimitives.WriteInt32LittleEndian(box[0..4], 0);
        BinaryPrimitives.WriteInt32LittleEndian(box[4..8], 0);
        BinaryPrimitives.WriteInt32LittleEndian(box[8..12], (int)width - 1);
        BinaryPrimitives.WriteInt32LittleEndian(box[12..16], (int)height - 1);
        WriteExrAttr(header, "dataWindow"u8, "box2i"u8, box);
        WriteExrAttr(header, "displayWindow"u8, "box2i"u8, box);
        WriteExrAttr(header, "lineOrder"u8, "lineOrder"u8, [0]); // INCREASING_Y

        Span<byte> f4 = stackalloc byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(f4, 1.0f);
        WriteExrAttr(header, "pixelAspectRatio"u8, "float"u8, f4);

        Span<byte> v2 = stackalloc byte[8];
        BinaryPrimitives.WriteSingleLittleEndian(v2[0..4], 0f);
        BinaryPrimitives.WriteSingleLittleEndian(v2[4..8], 0f);
        WriteExrAttr(header, "screenWindowCenter"u8, "v2f"u8, v2);
        WriteExrAttr(header, "screenWindowWidth"u8, "float"u8, f4);

        header.WriteByte(0); // End of header
        output.Write(header.GetBuffer(), 0, (int)header.Length);

        var headerLen = (ulong)header.Length;
        var scanlinePayloadBytes = checked((int)(width * 3 * 2));
        var scanlineBlockBytes = 8 + scanlinePayloadBytes;
        var offsetTableBytes = checked((int)(height * 8));
        var firstBlockOffset = headerLen + (ulong)offsetTableBytes;

        var offsetBuf = new byte[8];
        for (var y = 0u; y < height; y++)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(offsetBuf, firstBlockOffset + (ulong)y * (ulong)scanlineBlockBytes);
            output.Write(offsetBuf, 0, 8);
        }

        var rowBlock = new byte[scanlineBlockBytes];
        var chStride = checked((int)(width * 2));
        for (var y = 0u; y < height; y++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(rowBlock.AsSpan(0, 4), (int)y);
            BinaryPrimitives.WriteInt32LittleEndian(rowBlock.AsSpan(4, 4), scanlinePayloadBytes);
            var srcRow = (int)(y * width * 4);
            for (var x = 0u; x < width; x++)
            {
                var p = srcRow + (int)(x * 4);
                var r = (Half)((float)rgba16fNits[p] / 80f);
                var g = (Half)((float)rgba16fNits[p + 1] / 80f);
                var b = (Half)((float)rgba16fNits[p + 2] / 80f);
                var xo = (int)(x * 2);
                BinaryPrimitives.WriteUInt16LittleEndian(rowBlock.AsSpan(8 + xo, 2), BitConverter.HalfToUInt16Bits(b));
                BinaryPrimitives.WriteUInt16LittleEndian(rowBlock.AsSpan(8 + chStride + xo, 2), BitConverter.HalfToUInt16Bits(g));
                BinaryPrimitives.WriteUInt16LittleEndian(rowBlock.AsSpan(8 + chStride * 2 + xo, 2), BitConverter.HalfToUInt16Bits(r));
            }
            output.Write(rowBlock, 0, scanlineBlockBytes);
        }
    }

    private static void WriteExrChannel(Stream s, ReadOnlySpan<byte> name)
    {
        s.Write(name);
        s.WriteByte(0);
        WriteUInt32Le(s, 1u); // HALF
        s.WriteByte(0); s.WriteByte(0); s.WriteByte(0); s.WriteByte(0); // pLinear + reserved[3]
        WriteUInt32Le(s, 1u); // xSampling
        WriteUInt32Le(s, 1u); // ySampling
    }

    private static void WriteExrAttr(Stream s, ReadOnlySpan<byte> name, ReadOnlySpan<byte> type, ReadOnlySpan<byte> value)
    {
        s.Write(name);
        s.WriteByte(0);
        s.Write(type);
        s.WriteByte(0);
        WriteUInt32Le(s, (uint)value.Length);
        s.Write(value);
    }

    private static void WriteUInt32Le(Stream s, uint v)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buf, v);
        s.Write(buf);
    }

    private static void WritePngChunk(Stream s, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> lenBuf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(lenBuf, (uint)data.Length);
        s.Write(lenBuf);
        s.Write(type);
        if (data.Length > 0)
            s.Write(data);
        var crc = Crc32(type, data);
        BinaryPrimitives.WriteUInt32BigEndian(lenBuf, crc);
        s.Write(lenBuf);
    }

    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[n] = c;
        }
        return t;
    }

    private static uint Crc32(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        var c = 0xFFFFFFFFu;
        foreach (var v in a)
            c = CrcTable[(c ^ v) & 0xFF] ^ (c >> 8);
        foreach (var v in b)
            c = CrcTable[(c ^ v) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }
}
