using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// Copy support info's text (<see cref="SupportInfo"/>, P8.7b): its sections in order with the versions, hooks, integrations, Brio and
/// Ktisis, the IPC switch and the settings; and hostile fixtures (paths, a player's name where a version goes) kept out, so the text never
/// holds a path, a name or another plugin.
/// </summary>
internal static class SupportInfoScenarios
{
    public static void Run()
    {
        Scenarios.Run(Sections);
        Scenarios.Run(NoPathsOrNames);
        Scenarios.Run(CleanRules);
    }

    private const string PlayerName = "Alice Example";

    private static SupportInput Fixture(
        string? gameVersion = "2026.11.20.0000.0000",
        string hookName = "Character OnInitialize",
        string? penumbraVersion = "1.5.1.0",
        string settingValue = "on") => new(
        "0.1.0.0", "13.0.0.5", 13, gameVersion, true, 3,
        [new SupportHook(hookName, "Installed", 1234, 0), new SupportHook("Camera collision", "Unavailable", 0, 2)],
        [
            new SupportIntegration("Penumbra", true, penumbraVersion, true, true, null),
            new SupportIntegration("Glamourer", true, "1.4.0.1", false, false, new DateTime(2026, 12, 5, 14, 3, 9)),
            new SupportIntegration("Customize+", false, null, false, true, null),
        ],
        [new SupportPresence("Brio", true, "0.6.1.0"), new SupportPresence("Ktisis", false, null)],
        false, true,
        [new("Hide player names", settingValue), new("Autosave", "on, every 60 s, keep 30")]);

    static void Sections()
    {
        var text = SupportInfo.Text(Fixture());
        string[] headers = [SupportInfo.VersionsHeader, SupportInfo.GPoseHeader, SupportInfo.HooksHeader, SupportInfo.IntegrationsHeader,
            SupportInfo.PosingPluginsHeader, SupportInfo.IpcHeader, SupportInfo.SettingsHeader];
        var at = headers.Select(header => text.IndexOf("\n" + header + "\n", StringComparison.Ordinal)).ToArray();
        Assertions.Check(text.StartsWith(SupportInfo.Title, StringComparison.Ordinal), "the text starts with its title");
        Assertions.Check(at.All(index => index > 0) && at.Zip(at.Skip(1)).All(pair => pair.First < pair.Second), "every section is there, in order");
        Assertions.Check(text.Contains("- Instant Pose 0.1.0.0") && text.Contains("- Dalamud 13.0.0.5, API level 13") && text.Contains("- Game 2026.11.20.0000.0000"),
            "the versions and the API level");
        Assertions.Check(text.Contains("- In GPose, 3 actors tracked"), "GPose and the actor count, no names");
        Assertions.Check(text.Contains("- Character OnInitialize: Installed, 1234 calls") && text.Contains("- Camera collision: Unavailable, 0 calls, 2 errors"),
            "each hook's state, calls and errors");
        Assertions.Check(text.Contains("- Penumbra 1.5.1.0: ready; allowed") && text.Contains("- Glamourer 1.4.0.1: loaded, IPC not ready or version not supported; switched off; last refusal at 14:03:09")
                         && text.Contains("- Customize+ unknown: not loaded; allowed"), "each integration's status line and switch");
        Assertions.Check(text.Contains("- Brio: loaded, 0.6.1.0") && text.Contains("- Ktisis: not loaded") && text.Contains("- Ktisis's posing: off"),
            "Brio's and Ktisis's presence");
        Assertions.Check(text.Contains("\n" + SupportInfo.IpcHeader + "\n- Allowed\n"), "the IPC switch");
        Assertions.Check(text.Contains("- Hide player names: on") && text.Contains("- Autosave: on, every 60 s, keep 30"), "the settings by name and value");
        var off = SupportInfo.Text(Fixture() with { PoseIpc = false, KtisisPosing = null, InGPose = false, TrackedActors = 1 });
        Assertions.Check(off.Contains("- Switched off") && !off.Contains("Ktisis's posing") && off.Contains("- Not in GPose, 1 actor tracked"),
            "the switch off, Ktisis unanswered and one actor read as such");
        Assertions.Check(SupportInfo.Text(Fixture(gameVersion: null)).Contains("- Game unknown"), "a game version that can't be read says unknown");
    }

    static void NoPathsOrNames()
    {
        var hostile = Fixture(
            gameVersion: PlayerName,
            hookName: @"C:\Users\Alice\AppData\Roaming\XIVLauncher\hook",
            penumbraVersion: @"%APPDATA%\XIVLauncher\installedPlugins",
            settingValue: @"E:\FFXIVmods\Poses");
        var text = SupportInfo.Text(hostile);
        Assertions.Check(!text.Contains(@":\") && !text.Contains(@"\Users") && !text.Contains("%APPDATA%") && !text.Contains('\\') && !text.Contains('/'),
            "no path gets in: no drive, no \\Users, no %APPDATA%, no slash");
        Assertions.Check(!text.Contains("Alice") && !text.Contains(PlayerName), "a name where a version goes is withheld");
        Assertions.Check(text.Contains(SupportInfo.Withheld), "what was kept out says so");
        Assertions.Check(!text.Contains("Mare") && !text.Contains("Lightless") && !text.Contains("Dalamud.log") && !text.Contains("log"),
            "no other plugin and no log");
    }

    static void CleanRules()
    {
        Assertions.Check(SupportInfo.Clean("Character OnInitialize") == "Character OnInitialize", "plain words pass");
        Assertions.Check(SupportInfo.Clean("Poses, Looks (all)") == "Poses, Looks (all)", "with commas and brackets");
        Assertions.Check(SupportInfo.Clean(@"C:\x") == SupportInfo.Withheld && SupportInfo.Clean("a/b") == SupportInfo.Withheld && SupportInfo.Clean("%TEMP%") == SupportInfo.Withheld
                         && SupportInfo.Clean("time: 3") == SupportInfo.Withheld, "a backslash, slash, percent or colon is withheld");
        Assertions.Check(SupportInfo.Clean(new string('a', 121)) == SupportInfo.Withheld && SupportInfo.Clean(new string('a', 120)).Length == 120, "at most 120 characters");
        Assertions.Check(SupportInfo.Clean(null) == "none" && SupportInfo.Clean("  ") == "none", "nothing reads none");
        Assertions.Check(SupportInfo.Version("1.2.3-beta+4") == "1.2.3-beta+4" && SupportInfo.Version(null) == "unknown", "a version passes; none is unknown");
        Assertions.Check(SupportInfo.Version("Bob Sample") == SupportInfo.Withheld && SupportInfo.Version(new string('1', 41)) == SupportInfo.Withheld
                         && SupportInfo.Version("1.0_x") == SupportInfo.Withheld, "a space, an underscore or more than 40 characters is withheld");
    }
}
