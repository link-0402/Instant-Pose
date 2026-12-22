using System.Numerics;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// Make thumbnails (pose-thumbnails-map): which library poses count as having no thumbnail, where theirs is saved, the square of the
/// screen around the actor it is taken from, and the size it is saved at.
/// </summary>
internal static class ThumbnailScenarios
{
    public static void Run()
    {
        Scenarios.Run(MissingPoses);
        Scenarios.Run(TargetPaths);
        Scenarios.Run(CropAroundTheActor);
        Scenarios.Run(CropRefusals);
        Scenarios.Run(OutputSizes);
        Scenarios.Run(SummaryAndHairWait);
    }

    /// <summary>A folder in the temp folder for one scenario, deleted after it.</summary>
    static void InTemp(Action<string> run)
    {
        var root = Path.Combine(Path.GetTempPath(), "InstantPoseThumbnails-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            run(root);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    static string Make(string root, string relative, string text = "{}")
    {
        var path = Path.GetFullPath(Path.Combine(root, relative));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    static bool Near(Vector2 a, Vector2 b) => Vector2.Distance(a, b) < 1e-4f;

    static void MissingPoses() => InTemp(root =>
    {
        Make(root, "A/own.pose");
        Make(root, "A/own.png");
        Make(root, "A/jpg.pose");
        Make(root, "A/jpg.jpg");
        Make(root, "A/embedded.pose", """{"Base64Image":"AQID","Bones":{}}""");
        var plain = Make(root, "A/plain.pose");
        Make(root, "A/scene.ipscene");
        var deep = Make(root, "A/Sub/deep.pose");
        Make(root, "Pack/Pack.png");
        var p1 = Make(root, "Pack/p1.pose");
        var p2 = Make(root, "Pack/p2.pose");
        // A folder whose only image is one pose's own: it shows as the folder's, but the other pose still has none of its own.
        Make(root, "Solo/a.pose");
        Make(root, "Solo/a.png");
        var b = Make(root, "Solo/b.pose");
        // The same with a group pose's image.
        Make(root, "Duo/Hug.ipgroup");
        Make(root, "Duo/Hug.png");
        var alone = Make(root, "Duo/Alone.pose");
        var autoSaves = Path.Combine(root, "AutoSaves");
        Make(root, "AutoSaves/2026-01-01-00-00-00/Actor 1.pose");
        bool ReadOnly(string path) => path.Equals(autoSaves, StringComparison.OrdinalIgnoreCase) ||
                                      path.StartsWith(autoSaves + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        var off = PoseThumbnailPlan.Missing([autoSaves, root], false, ReadOnly, CancellationToken.None);
        Assertions.Check(off.SequenceEqual([plain, deep, alone, b]),
            $"thumbnails: a pose with its own image, a sibling .jpg or an embedded thumbnail is skipped, as are scenes and the autosaves; subfolders are searched, in folder order ({string.Join(", ", off.Select(Path.GetFileName))})");
        var on = PoseThumbnailPlan.Missing([root, root], true, ReadOnly, CancellationToken.None);
        Assertions.Check(on.SequenceEqual([plain, deep, alone, p1, p2, b]),
            $"thumbnails: with the option on, poses showing their folder's thumbnail count too, and a folder listed twice is searched once ({string.Join(", ", on.Select(Path.GetFileName))})");
        Assertions.Check(PoseThumbnailPlan.Missing([Path.Combine(root, "A", "Sub")], false, ReadOnly, CancellationToken.None).SequenceEqual([deep]) &&
                         PoseThumbnailPlan.Missing([Path.Combine(root, "gone")], false, ReadOnly, CancellationToken.None).Count == 0,
            "thumbnails: a run in a folder covers only it and below; a folder that is gone gives none");
    });

    static void TargetPaths() => InTemp(root =>
    {
        Assertions.Check(PoseThumbnailPlan.TargetPath(Path.Combine(root, "Pose.v2.pose")) == Path.Combine(root, "Pose.v2.png"),
            "thumbnails: Pose.v2.pose gets Pose.v2.png beside it");
        var pose = Make(root, "a.pose");
        var bare = PoseThumbnailPlan.HasImage(pose);
        Make(root, "a.JPEG");
        Assertions.Check(!bare && PoseThumbnailPlan.HasImage(pose) && !PoseThumbnailPlan.HasImage(Make(root, "a.b.pose")),
            "thumbnails: an image named like the pose, in any case, blocks a save; one named like another pose doesn't");
    });

    static void CropAroundTheActor()
    {
        var screen = new Vector2(1920, 1080);
        var crop = PoseThumbnailPlan.Crop([new(900, 300), new(1000, 700), new(950, 500)], false, screen, out var skip);
        Assertions.Check(skip == null && crop is { } c && MathF.Abs(c.Side - 500) < 1e-3f && Near(c.Min, new Vector2(700, 250)),
            "thumbnails: the square is centred on the bones' bounds with a 10% margin on each side");
        Assertions.Check(crop is { } u && Near(u.Uv0, new Vector2(700f / 1920, 250f / 1080)) && Near(u.Uv1, new Vector2(1200f / 1920, 750f / 1080)) &&
                         MathF.Abs((u.Uv1.X - u.Uv0.X) * screen.X - (u.Uv1.Y - u.Uv0.Y) * screen.Y) < 1e-2f,
            "thumbnails: the UVs on a wide screen cover the same pixels across as down");

        var edge = PoseThumbnailPlan.Crop([new(10, 100), new(110, 500)], false, screen, out _);
        Assertions.Check(edge is { } e && Near(e.Min, new Vector2(0, 50)) && MathF.Abs(e.Side - 500) < 1e-3f,
            "thumbnails: a square past the screen's edge moves back onto it, the actor still inside");
        var big = PoseThumbnailPlan.Crop([new(0, 0), new(1900, 1000)], false, screen, out _);
        Assertions.Check(big is { } g && MathF.Abs(g.Side - 1080) < 1e-3f && Near(g.Min, new Vector2(410, 0)) && Near(g.Uv1, new Vector2(1490f / 1920, 1)),
            "thumbnails: the square is at most the screen's shorter side, centred across");
        var partly = PoseThumbnailPlan.Crop([new(-200, 400), new(100, 800)], false, screen, out skip);
        Assertions.Check(skip == null && partly is { Min.X: 0 }, "thumbnails: an actor partly off the screen is still framed, the square on the screen");
    }

    static void CropRefusals()
    {
        var screen = new Vector2(1920, 1080);
        Assertions.Check(PoseThumbnailPlan.Crop([new(900, 300), new(1000, 700)], true, screen, out var behind) == null && behind == PoseThumbnailPlan.OffScreen,
            "thumbnails: a bone behind the camera skips the pose as off screen");
        Assertions.Check(PoseThumbnailPlan.Crop([], false, screen, out var none) == null && none == PoseThumbnailPlan.OffScreen &&
                         PoseThumbnailPlan.Crop([new(2000, 300), new(2100, 700)], false, screen, out var right) == null && right == PoseThumbnailPlan.OffScreen &&
                         PoseThumbnailPlan.Crop([new(500, -900), new(600, -10)], false, screen, out var above) == null && above == PoseThumbnailPlan.OffScreen,
            "thumbnails: no bones, or all of them off the screen, skips the pose as off screen");
        Assertions.Check(PoseThumbnailPlan.Crop([new(900, 500), new(930, 520)], false, screen, out var small) == null && small == PoseThumbnailPlan.TooSmall &&
                         PoseThumbnailPlan.Crop([new(900, 500), new(940, 520)], false, screen, out var enough) != null && enough == null,
            "thumbnails: a square under 48 pixels skips the pose as too small; 50 pixels is enough");
    }

    static void OutputSizes() =>
        Assertions.Check(PoseThumbnailPlan.OutputSize(1080, 1080) == (512, 512) && PoseThumbnailPlan.OutputSize(300, 300) == (300, 300) &&
                         PoseThumbnailPlan.OutputSize(1000, 500) == (512, 256) && PoseThumbnailPlan.OutputSize(512, 512) == (512, 512) &&
                         PoseThumbnailPlan.OutputSize(0, 0) == (1, 1),
            "thumbnails: a shot is saved at most 512 pixels on its longer side and never made larger");

    static void SummaryAndHairWait()
    {
        Assertions.Check(PoseThumbnailPlan.Summary(34, 3) == "Made 34 thumbnails. 3 skipped." && PoseThumbnailPlan.Summary(1, 0) == "Made 1 thumbnail." &&
                         PoseThumbnailPlan.Summary(0, 2) == "No thumbnails made. 2 skipped.",
            "thumbnails: the run ends with what it made and skipped");
        Assertions.Check(PoseThumbnailPlan.ClampHairWait(-1) == 0 && PoseThumbnailPlan.ClampHairWait(5) == PoseThumbnailPlan.MaxHairWait &&
                         PoseThumbnailPlan.ClampHairWait(float.NaN) == PoseThumbnailPlan.DefaultHairWait && PoseThumbnailPlan.ClampHairWait(1.5f) == 1.5f,
            "thumbnails: the hair wait stays between 0 and 2 seconds");
    }
}
