using InstantPose.Resize;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>The ReShade add-on's setup: reading ReShade.ini, where the files go, the state shown, and the install into a scratch folder.</summary>
internal static class ReShadeSetupScenarios
{
    public static void Run()
    {
        Scenarios.Run(States);
        Scenarios.Run(Ini);
        Scenarios.Run(Folders);
        Scenarios.Run(InstallAndTidy);
    }

    static void States()
    {
        var current = new AddonFacts(true, true, true, true, true, false, true, false, false);
        Assertions.Check(ReShadeSetup.Classify(default) == AddonSetupState.NoReShade, "no ReShade: nothing to install into");
        Assertions.Check(ReShadeSetup.Classify(current with { AddonPresent = false, AddonCurrent = false }) == AddonSetupState.NotInstalled, "add-on missing: not installed");
        Assertions.Check(ReShadeSetup.Classify(current with { ShaderPresent = false, ShaderCurrent = false }) == AddonSetupState.NotInstalled, "shader missing: not installed");
        Assertions.Check(ReShadeSetup.Classify(current with { AddonCurrent = false }) == AddonSetupState.Outdated, "another add-on build: outdated");
        Assertions.Check(ReShadeSetup.Classify(current with { OldFilesPresent = true }) == AddonSetupState.Outdated, "WindowResize+'s files still there: outdated");
        Assertions.Check(ReShadeSetup.Classify(current) == AddonSetupState.Ready, "current and loaded: ready");
        Assertions.Check(ReShadeSetup.Classify(current with { UpdatedThisSession = true }) == AddonSetupState.RestartNeeded, "updated while loaded: restart");
        Assertions.Check(ReShadeSetup.Classify(current with { AddonLoaded = false, WrittenAfterStart = true }) == AddonSetupState.RestartNeeded,
            "written after the game started: restart");
        Assertions.Check(ReShadeSetup.Classify(current with { AddonLoaded = false }) == AddonSetupState.NotLoaded, "there before the start, not loaded: ReShade refused it");
    }

    static void Ini()
    {
        const string ini = "[ADDON]\r\nDisabledAddons=Other@other.addon64,Instant Pose@InstantPoseReShade.addon64\r\nAddonPath=..\\addons\r\n" +
                           "[GENERAL]\r\nEffectSearchPaths=.\\reshade-shaders\\Shaders\\**,D:\\More\\**\r\n";
        Assertions.Check(ReShadeSetup.IniValue(ini, "addon", "addonpath") == "..\\addons", "keys and sections ignore case");
        Assertions.Check(ReShadeSetup.IniValue(ini, "GENERAL", "AddonPath") == null, "a key is read in its own section only");
        Assertions.Check(ReShadeSetup.Disabled(ReShadeSetup.IniValue(ini, "ADDON", "DisabledAddons")), "switched off by name@file");
        Assertions.Check(ReShadeSetup.Disabled("Instant Pose") && !ReShadeSetup.Disabled("") && !ReShadeSetup.Disabled("Other@other.addon64"),
            "by name alone too; others don't count");
    }

    static void Folders()
    {
        const string game = @"C:\Game\game";
        Assertions.Check(ReShadeSetup.AddonFolder(game, null) == game && ReShadeSetup.AddonFolder(game, "  ") == game, "no AddonPath: the base folder");
        Assertions.Check(ReShadeSetup.AddonFolder(game, @"..\addons") == @"C:\Game\addons", "a relative AddonPath is under the base folder");
        Assertions.Check(ReShadeSetup.AddonFolder(game, @"D:\Addons") == @"D:\Addons", "an absolute AddonPath stays");
        Assertions.Check(ReShadeSetup.ShaderFolder(game, null) == @"C:\Game\game\reshade-shaders\Shaders\InstantPose", "no search path: ReShade's default, own folder");
        Assertions.Check(ReShadeSetup.ShaderFolder(game, @".\reshade-shaders\Shaders\**,D:\More\**") == @"C:\Game\game\reshade-shaders\Shaders\InstantPose",
            "the first search path is used");
        Assertions.Check(ReShadeSetup.ShaderFolder(game, @"D:\Shaders") == @"D:\Shaders", "a search path that isn't recursive gets the file itself");
        Assertions.Check(ReShadeSetup.ShaderFolder(game, "\"D:\\Fx\\**\"") == @"D:\Fx\InstantPose", "quotes are dropped");
    }

    static void InstallAndTidy()
    {
        var root = Path.Combine(Path.GetTempPath(), "InstantPose.Tests", "reshade-" + Guid.NewGuid().ToString("N"));
        try
        {
            var shipped = Directory.CreateDirectory(Path.Combine(root, "shipped")).FullName;
            File.WriteAllText(Path.Combine(shipped, ReShadeSetup.AddonFile), "addon v2");
            File.WriteAllText(Path.Combine(shipped, ReShadeSetup.ShaderFile), "shader v2");
            var game = Directory.CreateDirectory(Path.Combine(root, "game")).FullName;
            var oldShaders = Directory.CreateDirectory(Path.Combine(game, "reshade-shaders", "Shaders", ReShadeSetup.OldShaderSubfolder)).FullName;
            File.WriteAllText(Path.Combine(oldShaders, "WindowResizePlus.addonfx"), "old shader");
            File.WriteAllText(Path.Combine(game, ReShadeSetup.OldAddonFile), "old addon");
            var install = new ReShadeInstall(Path.Combine(game, "dxgi.dll"), "6.8.0.2155", game, game,
                ReShadeSetup.ShaderFolder(game, null), false);

            var before = ReShadeSetup.Inspect(install, shipped, false, DateTime.Now, false);
            Assertions.Check(ReShadeSetup.Classify(before) == AddonSetupState.NotInstalled && before.OldFilesPresent, "fresh: not installed, WindowResize+'s found");
            var done = ReShadeSetup.Install(install, shipped);
            Assertions.Check(done.Count == 4, $"copied two, removed two ({string.Join(" | ", done)})");
            Assertions.Check(File.ReadAllText(Path.Combine(game, ReShadeSetup.AddonFile)) == "addon v2"
                && File.ReadAllText(Path.Combine(install.ShaderFolder, ReShadeSetup.ShaderFile)) == "shader v2", "both files in place");
            Assertions.Check(!File.Exists(Path.Combine(game, ReShadeSetup.OldAddonFile)) && !Directory.Exists(oldShaders), "WindowResize+'s add-on and shader gone");
            var after = ReShadeSetup.Inspect(install, shipped, false, DateTime.Now.AddMinutes(-1), false);
            Assertions.Check(ReShadeSetup.Classify(after) == AddonSetupState.RestartNeeded, "written after the start: restart");
            Assertions.Check(ReShadeSetup.Install(install, shipped).Count == 0, "a second install has nothing to do");

            // A loaded add-on can't be deleted: it's renamed aside, and Tidy deletes it once it's no longer loaded. A copy of a
            // system DLL stands in for it, loaded as ReShade loads add-ons.
            var installed = Path.Combine(game, ReShadeSetup.AddonFile);
            File.Copy(Path.Combine(Environment.SystemDirectory, "version.dll"), installed, true);
            File.WriteAllText(Path.Combine(shipped, ReShadeSetup.AddonFile), "addon v3");
            var module = System.Runtime.InteropServices.NativeLibrary.Load(installed);
            try
            {
                ReShadeSetup.Install(install, shipped);
                Assertions.Check(File.ReadAllText(installed) == "addon v3", "loaded: the update is in place");
                Assertions.Check(Directory.GetFiles(game, ReShadeSetup.AddonFile + ".aside-*").Length == 1, "loaded: the old copy is set aside");
                ReShadeSetup.Tidy(install);
                Assertions.Check(Directory.GetFiles(game, "*.aside-*").Length == 1, "Tidy leaves a copy that is still loaded");
            }
            finally
            {
                System.Runtime.InteropServices.NativeLibrary.Free(module);
            }
            ReShadeSetup.Tidy(install);
            Assertions.Check(Directory.GetFiles(game, "*.aside-*").Length == 0, "Tidy deletes it once it's free");
            Assertions.Check(ReShadeSetup.SameFile(installed, Path.Combine(shipped, ReShadeSetup.AddonFile)) && !ReShadeSetup.SameFile(installed, Path.Combine(root, "missing")),
                "same bytes match; a missing file never does");
        }
        finally
        {
            try { Directory.Delete(root, true); }
            catch (IOException) { }
        }
    }
}
