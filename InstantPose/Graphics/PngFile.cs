using System.Buffers.Binary;
using System.IO.Compression;
using InstantPose.Game;

namespace InstantPose.Graphics;

/// <summary>
/// Writes a picture as a PNG: RGB, sixteen bits a channel, tagged sRGB. Its chunks and checksum come from the plugin's earlier HDR screenshot
/// writer. Pure: the offline tests compile this file.
/// </summary>
internal static class PngFile
{
    private static readonly uint[] CrcTable = MakeCrcTable();

    public static void Write(Stream stream, StillPicture picture)
    {
        var (width, height, rgba) = (picture.Width, picture.Height, picture.Rgba);
        if (width <= 0 || height <= 0 || rgba.Length != (long)width * height * 4)
            throw new ArgumentException("The picture's size and pixels don't match.", nameof(picture));

        stream.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], height);
        header[8] = 16; // bits a channel
        header[9] = 2; // RGB
        header[10] = header[11] = header[12] = 0;
        WriteChunk(stream, "IHDR"u8, header);
        WriteChunk(stream, "sRGB"u8, [0]);
        Span<byte> gamma = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(gamma, 45455);
        WriteChunk(stream, "gAMA"u8, gamma);

        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            var row = new byte[1 + width * 6];
            row[0] = 1; // each byte less the one a pixel to its left
            var plain = new byte[width * 6];
            for (var y = 0; y < height; y++)
            {
                var from = rgba.AsSpan(y * width * 4, width * 4);
                for (var x = 0; x < width; x++)
                    for (var channel = 0; channel < 3; channel++)
                        BinaryPrimitives.WriteUInt16BigEndian(plain.AsSpan((x * 3 + channel) * 2), from[x * 4 + channel]);
                for (var i = 0; i < plain.Length; i++)
                    row[i + 1] = (byte)(plain[i] - (i >= 6 ? plain[i - 6] : 0));
                zlib.Write(row);
            }
        }
        WriteChunk(stream, "IDAT"u8, packed.GetBuffer().AsSpan(0, (int)packed.Length));
        WriteChunk(stream, "IEND"u8, []);
    }

    private static void WriteChunk(Stream stream, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        stream.Write(number);
        stream.Write(type);
        stream.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(number, ~Crc(Crc(0xFFFFFFFFu, type), data));
        stream.Write(number);
    }

    private static uint Crc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var value in data)
            crc = CrcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    private static uint[] MakeCrcTable()
    {
        var table = new uint[256];
        for (var i = 0u; i < 256; i++)
        {
            var value = i;
            for (var bit = 0; bit < 8; bit++)
                value = (value & 1) != 0 ? 0xEDB88320u ^ (value >> 1) : value >> 1;
            table[i] = value;
        }
        return table;
    }
}
