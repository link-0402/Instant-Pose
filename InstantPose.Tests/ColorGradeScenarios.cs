using System.Globalization;
using System.Numerics;
using System.Text;
using InstantPose.Game;
using InstantPose.Graphics;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

internal static class ColorGradeScenarios
{
    public static void Run()
    {
        Scenarios.Run(CubeLutParserHandlesCommentsDomainsAndErrors);
        Scenarios.Run(ColorGradeSanitizeAndPresetsPreserveLut);
        Scenarios.Run(PostFxRecordRoundtripsColorGradeSafely);
    }

    internal static string BuildIdentityCubeText(int n, bool swapRb = false)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"TITLE \"Test Identity {n}\"");
        sb.AppendLine("# Comment line");
        sb.AppendLine($"LUT_3D_SIZE {n}");
        sb.AppendLine("DOMAIN_MIN 0.0 0.0 0.0");
        sb.AppendLine("DOMAIN_MAX 1.0 1.0 1.0");
        var denom = MathF.Max(1, n - 1);
        for (var b = 0; b < n; b++)
            for (var g = 0; g < n; g++)
                for (var r = 0; r < n; r++)
                {
                    var rf = r / denom;
                    var gf = g / denom;
                    var bf = b / denom;
                    if (swapRb)
                        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"{bf:F6} {gf:F6} {rf:F6}"));
                    else
                        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"{rf:F6} {gf:F6} {bf:F6}"));
                }
        return sb.ToString();
    }

    static void CubeLutParserHandlesCommentsDomainsAndErrors()
    {
        var valid = "\uFEFF" + BuildIdentityCubeText(17);
        Assertions.Check(CubeLutLoader.Parse(valid, out var lut, out var err) && lut != null && err == null,
            $"Valid 17^3 .cube parses cleanly (err={err})");
        Assertions.Check(lut!.Size == 17 && lut.Title == "Test Identity 17" && lut.RgbEntries.Length == 17 * 17 * 17 * 3,
            "Parsed size, title, and triplet count match");

        Assertions.Check(!CubeLutLoader.Parse("LUT_1D_SIZE 256\n0 0 0\n", out _, out var err1d) && err1d!.Contains("1D"),
            "1D .cube LUTs are rejected with clear error");
        Assertions.Check(!CubeLutLoader.Parse("LUT_3D_SIZE 4\n0 0 0\n", out _, out var errCount) && errCount!.Contains("mismatch"),
            "Entry count mismatch reports count error");
        Assertions.Check(!CubeLutLoader.Parse("LUT_3D_SIZE 2\n0 0 NaN\n", out _, out var errNan) && errNan!.Contains("Malformed"),
            "Non-finite triplet is rejected");
    }

    static void ColorGradeSanitizeAndPresetsPreserveLut()
    {
        var dirty = new ColorGradeSettings
        {
            Enabled = true,
            ExposureEv = 99f,
            Temperature = -9f,
            ContrastPivot = -1f,
            Tonemap = (TonemapMode)42,
            LutFile = "  film.cube ",
            VignetteFeather = 0f,
        }.Sanitize();

        Assertions.Check(MathF.Abs(dirty.ExposureEv - 4f) < 1e-4f, "Exposure clamped to 4 EV");
        Assertions.Check(MathF.Abs(dirty.Temperature + 1f) < 1e-4f, "Temperature clamped to -1");
        Assertions.Check(dirty.ContrastPivot >= 0.05f, "ContrastPivot clamped to min");
        Assertions.Check(dirty.Tonemap == TonemapMode.None, "Invalid Tonemap falls back to None");
        Assertions.Check(dirty.LutFile == "film.cube", "LutFile trimmed");
        Assertions.Check(dirty.VignetteFeather >= 0.05f, "VignetteFeather clamped");

        var warm = ColorGradePresets.Apply(dirty, "Warm Golden Film");
        Assertions.Check(warm is { Enabled: true, LutFile: "film.cube" } && warm.Temperature > 0.2f,
            "ColorGrade preset preserves Enabled and user LutFile");
    }

    static void PostFxRecordRoundtripsColorGradeSafely()
    {
        var rec = new PostFxRecord(ColorGrade: new ColorGradeSettings
        {
            Enabled = true,
            ExposureEv = 0.75f,
            LutFile = @"C:\Private\User\LUTs\cinematic_33.cube",
            Tonemap = TonemapMode.AgXSoft,
            SplitStrength = 0.4f,
            ShadowTint = new Vector3(0.2f, 0.3f, 0.7f),
        });

        var json = PostFxRecords.Write(rec);
        var back = PostFxRecords.Read(json, out var problem);
        Assertions.Check(problem == null && back?.ColorGrade != null, "PostFxRecord roundtrips ColorGrade");
        Assertions.Check(back!.ColorGrade!.LutFile == "cinematic_33.cube" && back.ColorGrade.Tonemap == TonemapMode.AgXSoft,
            $"Serialized LutFile strips full directory path ({back.ColorGrade.LutFile})");
    }
}
