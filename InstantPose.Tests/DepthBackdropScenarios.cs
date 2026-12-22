using System.Numerics;
using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Graphics;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

internal static class DepthBackdropScenarios
{
    private sealed class FakeHost : IPostFxHost
    {
        public bool InGPose { get; set; } = true;
        public int SyncCount { get; private set; }
        public int DisableCount { get; private set; }
        public PostFxStatus Status => new(SyncCount > DisableCount, false, false, 0, 0, 0, 0, 0, 0, false, false, null);
        public void SyncHooks(bool anyActive) => SyncCount++;
        public void Disable() => DisableCount++;
    }

    public static void Run()
    {
        Scenarios.Run(SanitizeAndPresetsWork);
        Scenarios.Run(SnapBehindActorAndImageUvScaleAreAccurate);
        Scenarios.Run(WicDecodesRealPngAndRejectsMissingFile);
        Scenarios.Run(FailedImageIsDecodedAgainOnlyWhenItCanHaveChanged);
        Scenarios.Run(RecordSerializationStripsPathsAndPreservesLegacy);
        Scenarios.Run(ControllerTracksBackdropCount);
    }

    static void SanitizeAndPresetsWork()
    {
        var dirty = new BackdropSettings
        {
            Enabled = true,
            Mode = (BackdropMode)99,
            FitMode = (BackdropFitMode)99,
            CutoffMeters = float.NaN,
            FeatherMeters = -5f,
            Opacity = 5f,
            TopColor = new Vector3(2f, -1f, 0.5f),
            ImageFile = "   ",
            BgExposure = 99f,
        }.Sanitize();

        Assertions.Check(dirty.Mode == BackdropMode.Gradient, "Invalid backdrop mode falls back to Gradient");
        Assertions.Check(dirty.FitMode == BackdropFitMode.Cover, "Invalid fit mode falls back to Cover");
        Assertions.Check(MathF.Abs(dirty.CutoffMeters - 4.0f) < 1e-4f, "NaN cutoff restores 4.0m");
        Assertions.Check(dirty.FeatherMeters >= 0.005f, "Negative feather clamped");
        Assertions.Check(MathF.Abs(dirty.Opacity - 1.0f) < 1e-4f, "Opacity clamped to [0..1]");
        Assertions.Check(dirty.TopColor == new Vector3(1f, 0f, 0.5f), "TopColor clamped channel-wise");
        Assertions.Check(dirty.ImageFile == null, "Whitespace image file becomes null");
        Assertions.Check(MathF.Abs(dirty.BgExposure - 4.0f) < 1e-4f, "BgExposure clamped to 4.0");

        var chroma = BackdropPresets.Apply(BackdropSettings.Default with { CutoffMeters = 7.5f }, "Chroma Green");
        Assertions.Check(chroma is { Mode: BackdropMode.ChromaGreen, CutoffMeters: 7.5f }, "Preset preserves user CutoffMeters");
        Assertions.Check(!BackdropPresets.Names.Contains("Chroma Magenta") &&
            BackdropPresets.Apply(BackdropSettings.Default, "Chroma Magenta") == null,
            "Duplicate Chroma Magenta preset removed");
    }

    static void SnapBehindActorAndImageUvScaleAreAccurate()
    {
        var view = Matrix4x4.Identity;
        var snapped = BackdropMath.SnapBehindActor(new Vector3(0f, 1.2f, -3.2f), view, 0.8f);
        Assertions.Check(snapped is > 3.99f and < 4.01f, $"SnapBehindActor = viewZ(3.2) + 0.8 = 4.0 (got {snapped})");

        var coverWide = BackdropMath.ComputeImageUvScale(1920, 1080, 1000, 1000, BackdropFitMode.Cover, 1.0f);
        Assertions.Check(coverWide.Y < 1.0f && MathF.Abs(coverWide.X - 1.0f) < 1e-4f,
            $"Wide screen cover fits width and crops vertically ({coverWide})");

        var containWide = BackdropMath.ComputeImageUvScale(1920, 1080, 1000, 1000, BackdropFitMode.Contain, 1.0f);
        Assertions.Check(containWide.X > 1.0f && MathF.Abs(containWide.Y - 1.0f) < 1e-4f,
            $"Wide screen contain fits height and pillarboxes X ({containWide})");

        var rollZero = BackdropMath.ExtractCameraRoll(Matrix4x4.Identity);
        Assertions.Check(MathF.Abs(rollZero) < 1e-5f, "Identity view roll = 0");
    }

    static void WicDecodesRealPngAndRejectsMissingFile()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"instantpose-bd-test-{Guid.NewGuid():N}.png");
        try
        {
            using (var stream = typeof(DepthBackdropScenarios).Assembly.GetManifestResourceStream("InstantPose.Tests.ImagePoseWide.png")!)
            using (var fs = File.Create(tmp))
                stream.CopyTo(fs);

            Assertions.Check(BackdropImageLoader.DecodeRgba(tmp, out var rgba, out var w, out var h, out var err, out _),
                $"WIC decodes embedded PNG cleanly (err={err})");
            Assertions.Check(rgba != null && w > 0 && h > 0 && rgba.Length == w * h * 4,
                $"Decoded RGBA buffer has tight stride ({w}x{h})");
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }

        var okMissing = BackdropImageLoader.DecodeRgba(Path.Combine(Path.GetTempPath(), "does-not-exist-12345.png"), out _, out _, out _, out var missingErr, out _);
        Assertions.Check(!okMissing && !string.IsNullOrEmpty(missingErr), "Missing PNG reports readable problem");
    }

    static void FailedImageIsDecodedAgainOnlyWhenItCanHaveChanged()
    {
        // The device is never reached: no file here decodes. While the file is held open, a read of it fails with Windows' sharing error.
        const string Sharing = "0x80070020";
        var path = Path.Combine(Path.GetTempPath(), $"instantpose-bd-test-{Guid.NewGuid():N}.png");
        var now = 5000L;
        using var cache = new BackdropTextureCache(() => now);
        string? Load() => cache.EnsureLoaded(1, path, out _, out _, out _) ? null : cache.Problem;
        FileStream Hold() => File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        try
        {
            File.WriteAllText(path, "not an image");
            var broken = Load();
            Assertions.Check(broken?.Contains("Couldn't decode") == true && !broken.Contains(Sharing), $"a file that is no image fails ({broken})");
            now += 60_000;
            using (Hold())
                Assertions.Check(Load() == broken, $"unchanged, it isn't decoded again, and its problem still shows ({cache.Problem})");

            File.WriteAllText(path, "still not an image");
            using (Hold())
                Assertions.Check(Load()?.Contains(Sharing) == true, $"written again, it is read at once; held by another program, it can't be ({cache.Problem})");
            now += FailedFile.RetryEvery - 1;
            Assertions.Check(Load()?.Contains(Sharing) == true, $"it isn't tried again within a second ({cache.Problem})");
            now += 1;
            Assertions.Check(Load() == broken, $"after a second it is, the file unchanged ({cache.Problem})");
        }
        finally
        {
            File.Delete(path);
        }
    }

    static void RecordSerializationStripsPathsAndPreservesLegacy()
    {
        var rec = new PostFxRecord(Backdrop: new BackdropSettings
        {
            Enabled = true,
            Mode = BackdropMode.CustomImage,
            CutoffMeters = 5.2f,
            ImageFile = @"C:\Users\secret\Pictures\studio_wall.png",
        });

        var json = PostFxRecords.Write(rec);
        var back = PostFxRecords.Read(json, out var problem);
        Assertions.Check(problem == null && back?.Backdrop != null, "PostFxRecord roundtrips Backdrop cleanly");
        Assertions.Check(back!.Backdrop!.ImageFile == "studio_wall.png" && MathF.Abs(back.Backdrop.CutoffMeters - 5.2f) < 1e-3f,
            $"Serialized ImageFile stripped private directory path ({back.Backdrop.ImageFile})");

        // Legacy V1 with only GodRays stays compatible
        var legacy = JsonNode.Parse("{\"Version\":1,\"GodRays\":{\"Enabled\":true,\"Intensity\":1.5}}");
        var legacyRead = PostFxRecords.Read(legacy, out var legacyErr);
        Assertions.Check(legacyErr == null && legacyRead?.GodRays?.Enabled == true && legacyRead.Backdrop == null,
            "Legacy V1 JSON without Backdrop/ColorGrade loads cleanly");
    }

    static void ControllerTracksBackdropCount()
    {
        var host = new FakeHost();
        var ctrl = new PostFxController(host);
        ctrl.SetBackdrop(BackdropSettings.Default with { Enabled = true });
        Assertions.Check(ctrl.ActiveCount == 1 && host.SyncCount == 1, "Backdrop increments ActiveCount");
        ctrl.ResetAll();
        Assertions.Check(ctrl.ActiveCount == 0 && !ctrl.AnyEnabled, "ResetAll clears Backdrop");
    }
}
