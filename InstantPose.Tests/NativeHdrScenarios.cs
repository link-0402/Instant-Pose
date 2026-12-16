using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using InstantPose.Game;
using InstantPose.Graphics;
using InstantPose.Resize;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

internal static unsafe class NativeHdrScenarios
{
    public static void Run()
    {
        Scenarios.Run(NativeHdrSettingsSanitizeAndMath);
        Scenarios.Run(ReShadeLinkHdrAbiRoundtrip);
        Scenarios.Run(HdrScreenshotWriterPngAndExrRoundtrip);
    }

    static void NativeHdrSettingsSanitizeAndMath()
    {
        var dirty = new NativeHdrSettings
        {
            PeakNits = float.NaN,
            GamePaperWhiteNits = 900f,
            UiPaperWhiteNits = 10f,
            ExposureEv = 10f,
            Contrast = -5f,
            HighlightSaturation = 3f,
            GamutExpansion = 2f,
            BlackFloor = -1f,
            Tonemapper = (NativeHdrTonemapper)99,
            DebugView = (HdrDebugView)99,
        }.Sanitize();

        Assertions.Check(dirty.PeakNits == 410f, "NaN PeakNits resets to default 410");
        Assertions.Check(dirty.GamePaperWhiteNits == NativeHdrSettings.MaxGamePaperWhiteNits, "GamePaperWhite clamps to max");
        Assertions.Check(dirty.UiPaperWhiteNits == NativeHdrSettings.MinUiPaperWhiteNits, "UiPaperWhite clamps to min");
        Assertions.Check(dirty.ExposureEv == 2f && dirty.Contrast == -0.5f && dirty.HighlightSaturation == 0.5f,
            "Exposure, contrast, and highlight saturation clamp cleanly");
        Assertions.Check(dirty.GamutExpansion == 0.5f && dirty.BlackFloor == -0.02f, "Gamut and black floor clamp cleanly");
        Assertions.Check(dirty.Tonemapper == NativeHdrTonemapper.HermiteNeutral && dirty.DebugView == HdrDebugView.Final,
            "Invalid HDR enums reset cleanly");

        var autoOn = NativeHdrSettings.Default with { AutoPeakFromDisplay = true, PeakNits = 1000f, GamePaperWhiteNits = 450f };
        Assertions.Check(NativeHdrMath.EffectivePeakNits(autoOn, 410f) == 410f, "AutoPeakFromDisplay uses live display peak");
        Assertions.Check(NativeHdrMath.EffectivePeakNits(autoOn, 0f) == 1000f, "AutoPeakFromDisplay falls back when display peak unavailable");
        var built = NativeHdrMath.Build(autoOn, 410f);
        Assertions.Check(built.Hdr0.X == 410f && built.Hdr0.Y == 410f, "GamePaperWhite clamps <= effectivePeak");
    }

    static void ReShadeLinkHdrAbiRoundtrip()
    {
        Assertions.Check(Marshal.SizeOf<WrpHdrState>() == 64 && Marshal.SizeOf<WrpHdrStatus>() == 64,
            "WrpHdrState and WrpHdrStatus are 64 bytes");
    }

    static void HdrScreenshotWriterPngAndExrRoundtrip()
    {
        const uint w = 4, h = 2;
        var nits = new Half[w * h * 4];
        // Pixel 0: (0,0,0) black; Pixel 1: (200,200,200) paper white; Pixel 2: (410,120,0) bright warm peak; Pixel 3: (100,100,100)
        SetPx(nits, 0, 0f, 0f, 0f);
        SetPx(nits, 1, 200f, 200f, 200f);
        SetPx(nits, 2, 410f, 120f, 0f);
        SetPx(nits, 3, 100f, 100f, 100f);
        SetPx(nits, 4, 0f, 0f, 0f);
        SetPx(nits, 5, 200f, 200f, 200f);
        SetPx(nits, 6, 410f, 120f, 0f);
        SetPx(nits, 7, 100f, 100f, 100f);

        using var pngMs = new MemoryStream();
        HdrScreenshotWriter.WriteHdr10Png(pngMs, w, h, nits);
        var png = pngMs.ToArray();
        Assertions.Check(png.Length > 40 && png[0] == 0x89 && png[1] == 0x50 && png[2] == 0x4E && png[3] == 0x47,
            "HDR10 PNG writes valid PNG signature");

        var pos = 8;
        bool sawIhdr = false, sawCicp = false, sawIdat = false, sawIend = false;
        byte[]? idat = null;
        while (pos + 12 <= png.Length)
        {
            var len = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(pos, 4));
            var type = Encoding.ASCII.GetString(png, pos + 4, 4);
            var data = png.AsSpan(pos + 8, len);
            if (type == "IHDR")
            {
                sawIhdr = BinaryPrimitives.ReadUInt32BigEndian(data[0..4]) == w &&
                          BinaryPrimitives.ReadUInt32BigEndian(data[4..8]) == h &&
                          data[8] == 16 && data[9] == 2;
            }
            else if (type == "cICP")
            {
                sawCicp = data.Length == 4 && data[0] == 9 && data[1] == 16 && data[2] == 0 && data[3] == 1;
            }
            else if (type == "IDAT")
            {
                sawIdat = true;
                idat = data.ToArray();
            }
            else if (type == "IEND")
            {
                sawIend = true;
            }
            pos += 12 + len;
        }
        Assertions.Check(sawIhdr && sawCicp && sawIdat && sawIend && idat != null,
            "HDR10 PNG contains 16-bit IHDR, BT.2020 PQ cICP, IDAT, and IEND");

        using var z = new ZLibStream(new MemoryStream(idat!), CompressionMode.Decompress);
        using var raw = new MemoryStream();
        z.CopyTo(raw);
        var scan = raw.ToArray();
        Assertions.Check(scan.Length == h * (1 + w * 6), "HDR10 PNG IDAT decompresses to exact scanline byte length");

        var p0R = BinaryPrimitives.ReadUInt16BigEndian(scan.AsSpan(1, 2));
        var p1R = BinaryPrimitives.ReadUInt16BigEndian(scan.AsSpan(1 + 6, 2));
        var p2R = BinaryPrimitives.ReadUInt16BigEndian(scan.AsSpan(1 + 12, 2));
        var p2G = BinaryPrimitives.ReadUInt16BigEndian(scan.AsSpan(1 + 14, 2));
        var p2B = BinaryPrimitives.ReadUInt16BigEndian(scan.AsSpan(1 + 16, 2));
        var expectedPq200 = (ushort)MathF.Round(HdrScreenshotWriter.LinearNitsToPq(200f) * 65535f);
        Assertions.Check(p0R == 0, "HDR10 PNG preserves 0-nit black");
        Assertions.Check(Math.Abs(p1R - expectedPq200) <= 2, $"HDR10 PNG 200-nit PQ matches ST.2084 ({p1R} vs {expectedPq200})");
        Assertions.Check(p2R > p1R && p2R > p2G && p2G > p2B, "HDR10 PNG preserves >paper-white peak and warm hue");

        using var exrMs = new MemoryStream();
        HdrScreenshotWriter.WriteOpenExr(exrMs, w, h, nits);
        var exr = exrMs.ToArray();
        Assertions.Check(BinaryPrimitives.ReadUInt32LittleEndian(exr.AsSpan(0, 4)) == 0x01312F76u &&
                         BinaryPrimitives.ReadUInt32LittleEndian(exr.AsSpan(4, 4)) == 2u,
            "OpenEXR writes valid magic and v2 header");

        var lastBlockOffset = (int)BinaryPrimitives.ReadUInt64LittleEndian(exr.AsSpan(exr.Length - 2 * (8 + (int)w * 6) - 8, 8));
        var row0Offset = (int)BinaryPrimitives.ReadUInt64LittleEndian(exr.AsSpan(exr.Length - 2 * (8 + (int)w * 6) - 16, 8));
        Assertions.Check(lastBlockOffset - row0Offset == 8 + (int)w * 6, "OpenEXR scanline offset table aligns cleanly");
        var b1 = (float)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(exr.AsSpan(row0Offset + 8 + 2, 2)));
        var r1 = (float)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(exr.AsSpan(row0Offset + 8 + (int)w * 4 + 2, 2)));
        Assertions.Check(MathF.Abs(b1 - 2.5f) < 0.01f && MathF.Abs(r1 - 2.5f) < 0.01f,
            $"OpenEXR 200-nit white encodes to 2.5 scRGB ({r1:F3}, {b1:F3})");
    }

    private static void SetPx(Half[] buf, int idx, float r, float g, float b)
    {
        var o = idx * 4;
        buf[o] = (Half)r;
        buf[o + 1] = (Half)g;
        buf[o + 2] = (Half)b;
        buf[o + 3] = (Half)1f;
    }
}
