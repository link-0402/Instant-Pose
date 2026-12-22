using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using InstantPose.Game;
using InstantPose.Graphics;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The stills' files: a PNG read back by a reader of its own (chunks, their checksums, the filter) holds the same sixteen-bit colours; files are
/// named by the date and time, never written over, in a folder made when it is missing; a folder that can't be used is said, and nothing half
/// written stays behind.
/// </summary>
internal static class PictureSaverScenarios
{
    public static void Run()
    {
        Scenarios.Run(RoundTrip);
        Scenarios.Run(Names);
        Scenarios.Run(Problems);
    }

    private static StillPicture Picture(int width, int height, int seed)
    {
        var random = new Random(seed);
        var pixels = new ushort[width * height * 4];
        for (var i = 0; i < pixels.Length; i++)
            pixels[i] = (ushort)random.Next(65536);
        return new StillPicture(width, height, pixels);
    }

    private static uint Crc(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var value in data)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return ~crc;
    }

    /// <summary>The RGB values of a sixteen-bit PNG whose rows are unfiltered or filtered by the pixel to the left.</summary>
    private static (int Width, int Height, ushort[] Rgb, List<string> Chunks) Read(byte[] file)
    {
        if (!file.AsSpan(0, 8).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
            throw new InvalidDataException("not a PNG");
        var (at, width, height) = (8, 0, 0);
        var chunks = new List<string>();
        using var packed = new MemoryStream();
        while (at < file.Length)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(at));
            var type = Encoding.ASCII.GetString(file, at + 4, 4);
            var data = file.AsSpan(at + 8, length);
            if (Crc(file.AsSpan(at + 4, length + 4)) != BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at + 8 + length)))
                throw new InvalidDataException($"the {type} chunk's checksum is wrong");
            chunks.Add(type);
            if (type == "IHDR")
            {
                (width, height) = (BinaryPrimitives.ReadInt32BigEndian(data), BinaryPrimitives.ReadInt32BigEndian(data[4..]));
                if (data[8] != 16 || data[9] != 2)
                    throw new InvalidDataException("not sixteen-bit RGB");
            }
            else if (type == "IDAT")
                packed.Write(data);
            at += length + 12;
        }
        packed.Position = 0;
        using var zlib = new ZLibStream(packed, CompressionMode.Decompress);
        using var raw = new MemoryStream();
        zlib.CopyTo(raw);
        var rows = raw.ToArray();
        var stride = width * 6;
        if (rows.Length != height * (stride + 1))
            throw new InvalidDataException("the rows' length is wrong");
        var rgb = new ushort[width * height * 3];
        for (var y = 0; y < height; y++)
        {
            var row = rows.AsSpan(y * (stride + 1), stride + 1);
            var filter = row[0];
            row = row[1..];
            for (var i = 6; filter == 1 && i < stride; i++)
                row[i] += row[i - 6];
            for (var i = 0; i < width * 3; i++)
                rgb[y * width * 3 + i] = BinaryPrimitives.ReadUInt16BigEndian(row[(i * 2)..]);
        }
        return (width, height, rgb, chunks);
    }

    private static bool Same(StillPicture picture, byte[] file)
    {
        var (width, height, rgb, _) = Read(file);
        return width == picture.Width && height == picture.Height &&
               Enumerable.Range(0, width * height * 3).All(i => rgb[i] == picture.Rgba[i / 3 * 4 + i % 3]);
    }

    private static void RoundTrip()
    {
        foreach (var (width, height) in new[] { (1, 1), (7, 3), (320, 201) })
        {
            var picture = Picture(width, height, width);
            using var stream = new MemoryStream();
            PngFile.Write(stream, picture);
            Assertions.Check(Same(picture, stream.ToArray()), $"a {width} x {height} PNG reads back the same, sixteen bits a channel");
            Assertions.Check(Read(stream.ToArray()).Chunks.SequenceEqual(["IHDR", "sRGB", "gAMA", "IDAT", "IEND"]), "its chunks are in order and tagged sRGB");
        }
        Assertions.Reject(() => PngFile.Write(new MemoryStream(), new StillPicture(2, 2, new ushort[4])), "a picture whose size doesn't match its pixels");
    }

    private static void InFolder(Action<string> scenario)
    {
        var folder = Path.Combine(Path.GetTempPath(), $"InstantPoseStill{Guid.NewGuid():N}");
        try
        {
            scenario(folder);
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
    }

    private static void Names() => InFolder(root =>
    {
        var folder = Path.Combine(root, "made", "for it");
        var taken = new DateTime(2026, 12, 22, 9, 5, 3);
        var (first, second) = (Picture(4, 4, 1), Picture(4, 4, 2));
        var saved = PictureSaver.Save(first, folder, taken).GetAwaiter().GetResult();
        Assertions.Check(saved.Problem == null && saved.Path == Path.Combine(folder, "2026-12-22 09-05-03.png"), $"named by the date and time, its folder made ({saved.Path}{saved.Problem})");
        var again = PictureSaver.Write(second, folder, taken);
        var third = PictureSaver.Write(second, folder, taken);
        Assertions.Check(Path.GetFileName(again.Path) == "2026-12-22 09-05-03 (2).png" && Path.GetFileName(third.Path) == "2026-12-22 09-05-03 (3).png", "the same second gets a number");
        Assertions.Check(Same(first, File.ReadAllBytes(saved.Path!)) && Same(second, File.ReadAllBytes(again.Path!)), "the first file is never written over");
        Assertions.Check(Directory.GetFiles(folder).Length == 3, "nothing else is left in the folder");
        var many = Enumerable.Range(0, 8).Select(i => PictureSaver.Save(Picture(8, 8, i), folder, taken.AddSeconds(1))).ToArray();
        Task.WaitAll(many);
        Assertions.Check(many.Select(save => save.Result.Path).Distinct().Count() == 8 && many.All(save => save.Result.Path != null), "saves at once each get their own file");
    });

    private static void Problems() => InFolder(root =>
    {
        Directory.CreateDirectory(root);
        var file = Path.Combine(root, "a file");
        File.WriteAllText(file, "x");
        Assertions.Check(PictureSaver.Write(Picture(2, 2, 1), file, DateTime.Now) is { Path: null, Problem: not null }, "a file in the folder's place is said");
        Assertions.Check(PictureSaver.Write(Picture(2, 2, 1), "stills", DateTime.Now) is { Path: null, Problem: not null }, "so is a folder without a full path");
        Assertions.Check(PictureSaver.Write(new StillPicture(2, 2, new ushort[3]), root, DateTime.Now) is { Path: null, Problem: not null } && Directory.GetFiles(root).Length == 1,
            "a write that fails leaves nothing behind");
        Assertions.Check(Path.IsPathFullyQualified(PictureSaver.DefaultFolder) && PictureSaver.DefaultFolder.EndsWith("Instant Pose", StringComparison.Ordinal), "the default folder is Instant Pose in the Pictures");
    });
}
