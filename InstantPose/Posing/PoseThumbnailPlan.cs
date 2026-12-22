using System.Numerics;

namespace InstantPose.Posing;

/// <summary>A square of the screen a thumbnail is taken from: its top left and side in pixels from the viewport's top left, and as UVs of it.</summary>
internal readonly record struct ThumbnailCrop(Vector2 Min, float Side, Vector2 Uv0, Vector2 Uv1);

/// <summary>
/// Make thumbnails (pose-thumbnails-map): which library poses show no thumbnail, where theirs is saved, the square of the screen around the
/// actor it is taken from and the size it is saved at. No ImGui or Dalamud dependencies: the offline tests compile this file.
/// </summary>
internal static class PoseThumbnailPlan
{
    /// <summary>The longest side a thumbnail is saved at: the library's tile cache edge (<c>PoseThumbnails.Edge</c>).</summary>
    public const int Edge = 512;

    /// <summary>The smallest square, in pixels, a thumbnail is taken from.</summary>
    public const float MinimumSide = 48;

    /// <summary>The margin left around the actor on each side, as a part of the square's side.</summary>
    public const float Margin = .1f;

    /// <summary>The most seconds the job waits for hair and cloth to settle after a pose lands.</summary>
    public const float MaxHairWait = 2;

    public const float DefaultHairWait = .5f;

    // Why a pose was skipped, shown in the summary's tooltip.
    public const string OffScreen = "actor off screen", TooSmall = "actor too small", NotApplied = "couldn't apply", Gone = "the file is gone",
        HasOne = "already has a thumbnail", NoShot = "couldn't take the shot";

    /// <summary>Why a pick, a source, an export, a stash or a save is refused while a run is under way.</summary>
    public const string Running = "Making thumbnails…";

    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg"];

    /// <summary>Where a pose's thumbnail is saved: beside it, named like it (<c>Pose.v2.pose</c> gives <c>Pose.v2.png</c>).</summary>
    public static string TargetPath(string pose) => Path.ChangeExtension(pose, ".png");

    /// <summary>Whether an image named like the pose (.png, .jpg or .jpeg) is beside it: a thumbnail is never written over one.</summary>
    public static bool HasImage(string pose) => ImageExtensions.Any(extension => File.Exists(Path.ChangeExtension(pose, extension)));

    public static float ClampHairWait(float seconds) => float.IsFinite(seconds) ? Math.Clamp(seconds, 0, MaxHairWait) : DefaultHairWait;

    /// <summary>
    /// The poses in and below <paramref name="folders"/> that show no thumbnail of their own (<see cref="Lacks"/>), in folder order with each
    /// folder's poses by name, every pose once. A folder <paramref name="skip"/> picks (the autosaves) is left out with everything below it;
    /// scenes are never poses. A folder that can't be read is skipped.
    /// </summary>
    public static List<string> Missing(IEnumerable<string> folders, bool includeShared, Func<string, bool> skip, CancellationToken token)
    {
        var missing = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<string>(folders.Reverse());
        while (pending.TryPop(out var folder))
        {
            token.ThrowIfCancellationRequested();
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            if (skip(full) || !seen.Add(full) || !Directory.Exists(full))
                continue;
            List<PoseLibraryEntry> entries;
            try
            {
                entries = PoseLibrary.List(full, token);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            // Its subfolders next, in name order, after its own poses.
            foreach (var entry in Enumerable.Reverse(entries))
                if (entry.Folder)
                    pending.Push(entry.Path);
            foreach (var entry in entries)
                if (!entry.Folder && Lacks(entry, includeShared))
                    missing.Add(entry.Path);
        }
        return missing;
    }

    /// <summary>
    /// Whether the pose shows no thumbnail of its own: no image named like it beside it and none held in the file. One that shows its
    /// folder's counts as having one unless <paramref name="includeShared"/>, but not when that image is another pose's or group pose's own (a
    /// folder whose only image belongs to one of them). A file too large for a pose or that can't be read is left out.
    /// </summary>
    public static bool Lacks(PoseLibraryEntry pose, bool includeShared)
    {
        if (pose.Folder || pose.Own != null)
            return false;
        if (!includeShared && pose.Shared is { } shared && !File.Exists(Path.ChangeExtension(shared, PoseLibrary.Extension)) &&
            !File.Exists(Path.ChangeExtension(shared, PoseLibrary.GroupExtension)))
            return false;
        try
        {
            return new FileInfo(pose.Path).Length <= PoseFiles.MaximumBytes && PoseLibrary.EmbeddedImage(File.ReadAllBytes(pose.Path)) == null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// The square to take a thumbnail from, around <paramref name="points"/> (the actor's bones on a screen of <paramref name="screen"/> pixels,
    /// from its top left): their bounds with <see cref="Margin"/> left on each side, at most the screen's shorter side, moved to stay on the
    /// screen. Null, with why in <paramref name="skip"/>, when a bone is behind the camera (<paramref name="behind"/>), none is given or all
    /// are off the screen (<see cref="OffScreen"/>), or the square is under <see cref="MinimumSide"/> pixels (<see cref="TooSmall"/>).
    /// </summary>
    public static ThumbnailCrop? Crop(IReadOnlyCollection<Vector2> points, bool behind, Vector2 screen, out string? skip)
    {
        skip = OffScreen;
        if (behind || points.Count == 0 || !(screen.X > 0) || !(screen.Y > 0))
            return null;
        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);
        foreach (var point in points)
        {
            if (!float.IsFinite(point.X) || !float.IsFinite(point.Y))
                return null;
            min = Vector2.Min(min, point);
            max = Vector2.Max(max, point);
        }
        if (max.X < 0 || max.Y < 0 || min.X > screen.X || min.Y > screen.Y)
            return null;
        var extent = Math.Max(max.X - min.X, max.Y - min.Y);
        var side = Math.Min(extent / (1 - 2 * Margin), Math.Min(screen.X, screen.Y));
        if (side < MinimumSide)
        {
            skip = TooSmall;
            return null;
        }
        var centre = (min + max) / 2;
        var corner = new Vector2(Math.Clamp(centre.X - side / 2, 0, screen.X - side), Math.Clamp(centre.Y - side / 2, 0, screen.Y - side));
        skip = null;
        return new ThumbnailCrop(corner, side, corner / screen, (corner + new Vector2(side)) / screen);
    }

    /// <summary>The size a shot of <paramref name="width"/> by <paramref name="height"/> pixels is saved at: at most <see cref="Edge"/> on its longer side, never larger.</summary>
    public static (int Width, int Height) OutputSize(int width, int height)
    {
        var scale = Math.Min(1f, (float)Edge / Math.Max(1, Math.Max(width, height)));
        return (Math.Max(1, (int)MathF.Round(width * scale)), Math.Max(1, (int)MathF.Round(height * scale)));
    }

    /// <summary>The line a run ends with: how many thumbnails were made and how many poses skipped.</summary>
    public static string Summary(int made, int skipped)
    {
        var line = made == 0 ? "No thumbnails made." : made == 1 ? "Made 1 thumbnail." : $"Made {made} thumbnails.";
        return skipped == 0 ? line : $"{line} {skipped} skipped.";
    }
}
