namespace InstantPose.Windows;

internal enum ChangelogEntryKind
{
    Normal,
    Highlight,
    Important,
}

internal sealed record ChangelogEntry(string Text, ChangelogEntryKind Kind = ChangelogEntryKind.Normal, int Indent = 0);

internal sealed record ChangelogRelease(string Version, IReadOnlyList<ChangelogEntry> Entries);

/// <summary>
/// What changed in each release, newest first, after Instant Edit's (Ui/Changelog.cs); the changelog window shows it. Pure, so the tests compile
/// it in: they check the newest release is the csproj's version, so a version bump without notes fails.
/// </summary>
internal static class ChangelogCatalog
{
    public static IReadOnlyList<ChangelogRelease> Releases { get; } =
    [
        Release("0.2.3",
            Highlight("Hand contact: when you drag a hand onto a body, the palm now rests on it. Works on any character. Use Fit to go from a light touch to pressed in, and hold Alt to toggle it for one drag."),
            Highlight("Place on body: click anywhere on a body to move the selected hand there. It's in the Reach panel."),
            Entry("Whole arm can now use the shoulder and back to help the hand reach, and the arm no longer goes through the body."),
            Entry("New pose hint for hands that sink into a body. Its Fix button moves the palm back onto the surface."),
            Entry("Pose hints now only show for bones you've edited, and keep updating while an animation is paused or stopped."),
            Entry("Random pose picks from the current folder and its subfolders, and skips folders for other races."),
            Entry("Make thumbnails creates thumbnails for poses that don't have one yet."),
            Entry("You can now pin folders to the top of the pose library."),
            Entry("Scenes remember which actors were frozen and freeze them again after loading, so poses no longer drift."),
            Entry("Fixed cameras with an offset not rotating around their target. Locked cameras now stay put when you use the mouse or keyboard."),
            Entry("Flying the camera no longer resets its roll."),
            Entry("Light fixtures now set the falloff too, the Window fixture reaches up to 5 m, and resizing a lighting setup keeps the lights just as bright."),
            Entry("The Window size hotkeys no longer fire while you type or hold Ctrl, Alt or Shift."),
            Entry("Fixed ReShade depth only working on ReShade 6.8.0. Newer versions work now too.")),
    ];

    /// <summary>A version as the releases name it: major.minor.build ("0.2.3" for 0.2.3.0); empty for none.</summary>
    public static string DisplayVersion(Version? version)
        => version == null ? "" : $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";

    /// <summary>Whether the changelog opens by itself: a known version other than the last one seen (case and spaces aside).</summary>
    public static bool ShouldAutoOpen(string? lastSeenVersion, string currentVersion)
        => !string.IsNullOrWhiteSpace(currentVersion)
           && !string.Equals(lastSeenVersion?.Trim(), currentVersion.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>The changelog opens at load for a new version, but never over the first-time setup, whose finish marks the version seen.</summary>
    public static bool OpensAtLoad(bool setupDone, string? lastSeenVersion, string currentVersion)
        => setupDone && ShouldAutoOpen(lastSeenVersion, currentVersion);

    public static bool IsOrderedNewestFirst()
        => Releases.Zip(Releases.Skip(1), (current, next) => CompareVersions(current.Version, next.Version)).All(result => result > 0);

    public static bool HasUniqueVersions()
        => Releases.Select(release => release.Version).Distinct(StringComparer.OrdinalIgnoreCase).Count() == Releases.Count;

    private static int CompareVersions(string left, string right)
    {
        if (!Version.TryParse(left, out var leftVersion) || !Version.TryParse(right, out var rightVersion))
            return string.Compare(left, right, StringComparison.OrdinalIgnoreCase);
        return leftVersion.CompareTo(rightVersion);
    }

    private static ChangelogRelease Release(string version, params ChangelogEntry[] entries) => new(version, entries);

    private static ChangelogEntry Entry(string text, int indent = 0) => new(text, ChangelogEntryKind.Normal, indent);

    private static ChangelogEntry Highlight(string text, int indent = 0) => new(text, ChangelogEntryKind.Highlight, indent);

    private static ChangelogEntry Important(string text, int indent = 0) => new(text, ChangelogEntryKind.Important, indent);
}
