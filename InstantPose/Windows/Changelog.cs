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
            Highlight("Posing: Hand contact settles a dragged palm on the body under it, yours or a partner's, with a Fit from Loose to Pressed. Alt switches it for one drag."),
            Highlight("Posing: Place on body, in the Reach panel, puts the selected hand where you click on a body and names the spot under the mouse."),
            Entry("Posing: Whole arm lets the shoulder and back help a hand reach, and keeps the arm out of the body."),
            Entry("Posing: a new hint finds a palm or fingertip sunk into a body, and its Fix puts the palm back on the surface."),
            Entry("Posing: pose hints only flag bones you edited, and stay up to date while an animation is paused or stopped."),
            Entry("Pose library: Random pose loads a random pose from the folder shown and the folders below it, skipping folders for other races."),
            Entry("Pose library: Make thumbnails takes a picture for each pose that has none."),
            Entry("Pose library: pin a folder to the top of its folder from its menu."),
            Entry("Scenes: each actor's motion freeze is saved and put back after its pose, so a loaded pose no longer drifts."),
            Entry("Cameras: a camera with an offset turns around its target again, and a locked camera holds its view against the mouse and keys."),
            Entry("Free camera: a camera with roll no longer flies upside down."),
            Entry("Lights: a fixture also sets the light's falloff, the Window fixture's beam reaches 5 m, and resizing a lighting setup keeps each light as bright."),
            Entry("ReShade add-on: depth works on ReShade 6.8.0 and every newer version, not only 6.8.0.")),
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
