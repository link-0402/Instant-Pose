using System.Buffers.Binary;

namespace InstantPose.Posing;

/// <summary>
/// A PNG's or JPEG's size read from its header, before anything decodes it: a small file can hold a picture of gigabytes. No ImGui or Dalamud
/// dependencies: the offline tests compile this file.
/// </summary>
internal static class ImageHeader
{
    /// <summary>The most pixels a side of a picture that is shown.</summary>
    public const int MaximumSide = 8192;

    private static ReadOnlySpan<byte> PngStart => [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>Whether the image is over <see cref="MaximumSide"/> pixels a side; false when its size can't be read here (another format).</summary>
    public static bool TooLarge(ReadOnlySpan<byte> image) => Size(image) is { } size && (size.Width > MaximumSide || size.Height > MaximumSide);

    /// <summary>The image's size in pixels, or null for another format or a header that is cut short or broken.</summary>
    public static (uint Width, uint Height)? Size(ReadOnlySpan<byte> image) =>
        image.StartsWith(PngStart) ? Png(image) : image.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8]) ? Jpeg(image) : null;

    /// <summary>A PNG's first chunk is its header: the length and name, then the width and height.</summary>
    private static (uint, uint)? Png(ReadOnlySpan<byte> image) =>
        image.Length >= 24 && image[12..16].SequenceEqual("IHDR"u8)
            ? (BinaryPrimitives.ReadUInt32BigEndian(image[16..]), BinaryPrimitives.ReadUInt32BigEndian(image[20..]))
            : null;

    /// <summary>A JPEG's size is in its frame header, after segments that are skipped by their lengths.</summary>
    private static (uint, uint)? Jpeg(ReadOnlySpan<byte> image)
    {
        var at = 2;
        while (true)
        {
            // The next marker: an FF, more of them as filling, then its code. Decoders skip stray bytes before it.
            while (at < image.Length && image[at] != 0xFF)
                at++;
            while (at < image.Length && image[at] == 0xFF)
                at++;
            if (at >= image.Length)
                return null;
            var marker = image[at++];
            // Markers without a segment: a stuffed zero, TEM, the restarts and a second start.
            if (marker is 0x00 or 0x01 or >= 0xD0 and <= 0xD8)
                continue;
            // The end, or a scan before any frame.
            if (marker is 0xD9 or 0xDA || image.Length - at < 2)
                return null;
            var length = BinaryPrimitives.ReadUInt16BigEndian(image[at..]);
            // The frame headers, SOF0 to SOF15; C4, C8 and CC among them are tables and an extension.
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
                return length >= 7 && image.Length - at >= 7
                    ? (BinaryPrimitives.ReadUInt16BigEndian(image[(at + 5)..]), BinaryPrimitives.ReadUInt16BigEndian(image[(at + 3)..]))
                    : null;
            if (length < 2 || length > image.Length - at)
                return null;
            at += length;
        }
    }
}
