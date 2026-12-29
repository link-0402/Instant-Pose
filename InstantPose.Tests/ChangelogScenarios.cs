using System.Text.RegularExpressions;
using InstantPose.Tests.Support;
using InstantPose.Windows;

namespace InstantPose.Tests;

/// <summary>
/// The changelog (after Instant Edit's ChangelogRegression): releases newest first and unique, the newest one the csproj's version so a bump
/// without notes fails, when it opens by itself, and the three-part version it shows.
/// </summary>
internal static class ChangelogScenarios
{
    public static void Run()
    {
        Scenarios.Run(Releases);
        Scenarios.Run(NewestIsProjectVersion);
        Scenarios.Run(AutoOpen);
        Scenarios.Run(OpensAtLoad);
        Scenarios.Run(DisplayVersion);
    }

    static void Releases()
    {
        Assertions.Check(ChangelogCatalog.Releases.Count > 0, "the changelog has a release");
        Assertions.Check(ChangelogCatalog.HasUniqueVersions(), "release versions are unique");
        Assertions.Check(ChangelogCatalog.IsOrderedNewestFirst(), "releases are newest first");
        Assertions.Check(ChangelogCatalog.Releases.All(release => Regex.IsMatch(release.Version, @"^\d+\.\d+\.\d+$")), "every release has a three-part version");
        Assertions.Check(ChangelogCatalog.Releases.All(release => release.Entries.Count > 0 && release.Entries.All(entry => entry.Text.Trim().Length > 0)),
            "every release has entries, none empty");
    }

    static void NewestIsProjectVersion()
    {
        var project = RepoFile(Path.Combine("InstantPose", "InstantPose.csproj"));
        Assertions.Check(project != null && File.Exists(project), "InstantPose.csproj is found from the tests");
        if (project == null || !File.Exists(project))
            return;
        var match = Regex.Match(File.ReadAllText(project), @"<Version>\s*([^<\s]+)\s*</Version>");
        Assertions.Check(match.Success && Version.TryParse(match.Groups[1].Value, out _), "the csproj has a <Version>");
        if (!match.Success || !Version.TryParse(match.Groups[1].Value, out var version))
            return;
        var shown = ChangelogCatalog.DisplayVersion(version);
        Assertions.Check(ChangelogCatalog.Releases.Count > 0 && (ChangelogCatalog.Releases[0].Version == shown || ChangelogCatalog.WithoutNotes.Contains(shown)),
            $"the newest release is the csproj's version {shown} (got {ChangelogCatalog.Releases.FirstOrDefault()?.Version ?? "none"}): a version bump needs its notes");
    }

    static void AutoOpen()
    {
        Assertions.Check(ChangelogCatalog.ShouldAutoOpen("", "0.2.3"), "never seen: opens");
        Assertions.Check(ChangelogCatalog.ShouldAutoOpen(null, "0.2.3"), "no last-seen value: opens");
        Assertions.Check(!ChangelogCatalog.ShouldAutoOpen("0.2.3", "0.2.3"), "the same version: doesn't open again");
        Assertions.Check(ChangelogCatalog.ShouldAutoOpen("0.2.2", "0.2.3"), "an older version seen: opens");
        Assertions.Check(!ChangelogCatalog.ShouldAutoOpen(" 0.2.3 ", "0.2.3"), "spaces around the last-seen version don't count");
        Assertions.Check(!ChangelogCatalog.ShouldAutoOpen("0.2.3-TEST", "0.2.3-test"), "case doesn't count");
        Assertions.Check(!ChangelogCatalog.ShouldAutoOpen("", ""), "no current version: never opens");
        Assertions.Check(!ChangelogCatalog.ShouldAutoOpen("0.2.3", "  "), "a blank current version: never opens");
    }

    static void OpensAtLoad()
    {
        Assertions.Check(!ChangelogCatalog.OpensAtLoad(false, "", "0.2.3"), "before the first-time setup is done: not over it");
        Assertions.Check(!ChangelogCatalog.OpensAtLoad(false, "0.2.2", "0.2.3"), "setup not done, older version seen: still not");
        Assertions.Check(ChangelogCatalog.OpensAtLoad(true, "0.2.2", "0.2.3"), "setup done, a new version: opens");
        Assertions.Check(ChangelogCatalog.OpensAtLoad(true, "", "0.2.3"), "setup done before the changelog existed: opens once");
        Assertions.Check(!ChangelogCatalog.OpensAtLoad(true, "0.2.3", "0.2.3"), "setup done, this version seen: doesn't");
    }

    static void DisplayVersion()
    {
        Assertions.Check(ChangelogCatalog.DisplayVersion(new Version(0, 2, 3, 0)) == "0.2.3", "0.2.3.0 shows as 0.2.3");
        Assertions.Check(ChangelogCatalog.DisplayVersion(new Version(1, 10, 12, 7)) == "1.10.12", "the revision is left off");
        Assertions.Check(ChangelogCatalog.DisplayVersion(new Version(0, 3)) == "0.3.0", "a two-part version gets a 0 build");
        Assertions.Check(ChangelogCatalog.DisplayVersion(null) == "", "no version: empty");
    }

    /// <summary>A file under the repository root (the folder holding InstantPose.slnx, above the tests' output or the working folder), or null.</summary>
    private static string? RepoFile(string relative)
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
            for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "InstantPose.slnx")))
                    return Path.Combine(dir.FullName, relative);
        return null;
    }
}
