using System.Security.Cryptography;

namespace InstantPose.Resize;

/// <summary>Where ReShade runs from and reads its add-ons and shaders: the folder of its loaded module and two settings of its <c>ReShade.ini</c>.</summary>
internal sealed record ReShadeInstall(string Module, string Version, string BaseFolder, string AddonFolder, string ShaderFolder, bool AddonDisabled);

/// <summary>How the shipped ReShade add-on stands in the game.</summary>
internal enum AddonSetupState
{
    /// <summary>ReShade isn't loaded in the game: nothing to install into.</summary>
    NoReShade,
    /// <summary>The add-on or its shader is missing.</summary>
    NotInstalled,
    /// <summary>The add-on or its shader differs from the ones this Instant Pose ships, or WindowResize+'s old ones are still there.</summary>
    Outdated,
    /// <summary>The files are current but were written after the game started: a restart loads them.</summary>
    RestartNeeded,
    /// <summary>The files are current and older than the game's start, yet the add-on isn't loaded: switched off in ReShade, or a build without full add-on support.</summary>
    NotLoaded,
    /// <summary>The current add-on is loaded.</summary>
    Ready,
}

/// <summary>What the setup found, the input of <see cref="ReShadeSetup.Classify"/>.</summary>
internal readonly record struct AddonFacts(bool ReShadeFound, bool AddonCurrent, bool ShaderCurrent, bool AddonPresent, bool ShaderPresent,
    bool OldFilesPresent, bool AddonLoaded, bool WrittenAfterStart, bool UpdatedThisSession);

/// <summary>
/// Installs Instant Pose's ReShade add-on (<see cref="AddonFile"/>) and its shader (<see cref="ShaderFile"/>) where the running ReShade loads them,
/// and removes WindowResize+'s older pair. Only on request; a loaded add-on can't be overwritten, so it is renamed aside first and the copy
/// left behind is deleted on a later run.
/// </summary>
internal static class ReShadeSetup
{
    public const string AddonFile = "InstantPoseReShade.addon64";
    public const string ShaderFile = "InstantPose.addonfx";
    public const string ShaderSubfolder = "InstantPose";
    /// <summary>The add-on's name in ReShade's list, as its DisabledAddons entry spells it.</summary>
    public const string AddonName = "Instant Pose";
    /// <summary>The oldest ReShade that loads the add-on and keeps the Generic Depth layout its depth pinning writes (unchanged up to 6.9.0).</summary>
    public const string MinimumPinVersion = "6.8.0";

    /// <summary>Whether the add-on pins depth in this ReShade version (a file version such as "6.9.0.2201"); an unreadable version counts as no.</summary>
    public static bool PinsDepth(string version) =>
        Version.TryParse(version.Trim(), out var parsed) && parsed >= Version.Parse(MinimumPinVersion);
    /// <summary>WindowResize+'s add-on and its shader folder, which this one replaces.</summary>
    public const string OldAddonFile = "WindowResizeCompanion.addon64";
    public const string OldShaderSubfolder = "WindowResizePlus";
    private const string AsideMark = ".aside-";

    public static AddonSetupState Classify(in AddonFacts facts)
    {
        if (!facts.ReShadeFound)
            return AddonSetupState.NoReShade;
        if (!facts.AddonPresent || !facts.ShaderPresent)
            return AddonSetupState.NotInstalled;
        if (!facts.AddonCurrent || !facts.ShaderCurrent || facts.OldFilesPresent)
            return AddonSetupState.Outdated;
        if (facts.UpdatedThisSession || (!facts.AddonLoaded && facts.WrittenAfterStart))
            return AddonSetupState.RestartNeeded;
        return facts.AddonLoaded ? AddonSetupState.Ready : AddonSetupState.NotLoaded;
    }

    /// <summary>A ReShade.ini setting in the section, or null; keys and sections match as ReShade's ini reader does, ignoring case.</summary>
    public static string? IniValue(string ini, string section, string key)
    {
        string? current = null;
        foreach (var raw in ini.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                current = line[1..^1].Trim();
                continue;
            }
            var equals = line.IndexOf('=');
            if (equals > 0 && string.Equals(current, section, StringComparison.OrdinalIgnoreCase)
                && string.Equals(line[..equals].Trim(), key, StringComparison.OrdinalIgnoreCase))
                return line[(equals + 1)..].Trim();
        }
        return null;
    }

    /// <summary>Where ReShade looks for add-ons: <c>[ADDON] AddonPath</c> under its base folder, or the base folder itself.</summary>
    public static string AddonFolder(string baseFolder, string? addonPath) =>
        string.IsNullOrWhiteSpace(addonPath) ? baseFolder : Path.GetFullPath(Path.Combine(baseFolder, addonPath.Trim().Trim('"')));

    /// <summary>
    /// Where the shader goes: under the first of <c>[GENERAL] EffectSearchPaths</c>, which ReShade searches (recursively when it ends in
    /// <c>**</c>, so the shader gets its own folder there); ReShade's default <c>.\reshade-shaders\Shaders\**</c> when none is set.
    /// </summary>
    public static string ShaderFolder(string baseFolder, string? searchPaths)
    {
        var first = (searchPaths ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(path => path.Trim('"')).FirstOrDefault(path => path.Length > 0) ?? @".\reshade-shaders\Shaders\**";
        var recursive = first.EndsWith("**", StringComparison.Ordinal);
        var folder = first.TrimEnd('*').TrimEnd('\\', '/');
        var full = Path.GetFullPath(Path.Combine(baseFolder, folder.Length == 0 ? "." : folder));
        return recursive ? Path.Combine(full, ShaderSubfolder) : full;
    }

    /// <summary>Whether ReShade's <c>[ADDON] DisabledAddons</c> list holds this add-on (its <c>name@file</c> entry, or the name alone).</summary>
    public static bool Disabled(string? disabledAddons) =>
        (disabledAddons ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(entry => string.Equals(entry, AddonName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(entry, $"{AddonName}@{AddonFile}", StringComparison.OrdinalIgnoreCase));

    /// <summary>ReShade's folders as the running ReShade's ini gives them.</summary>
    public static ReShadeInstall Locate(string module, string version)
    {
        var baseFolder = Path.GetDirectoryName(module)!;
        var iniPath = Path.Combine(baseFolder, "ReShade.ini");
        var ini = File.Exists(iniPath) ? File.ReadAllText(iniPath) : string.Empty;
        return new ReShadeInstall(module, version, baseFolder, AddonFolder(baseFolder, IniValue(ini, "ADDON", "AddonPath")),
            ShaderFolder(baseFolder, IniValue(ini, "GENERAL", "EffectSearchPaths")), Disabled(IniValue(ini, "ADDON", "DisabledAddons")));
    }

    /// <summary>The facts about the files in <paramref name="install"/> against the shipped ones in <paramref name="shipped"/>.</summary>
    public static AddonFacts Inspect(ReShadeInstall? install, string shipped, bool addonLoaded, DateTime gameStarted, bool updatedThisSession)
    {
        if (install == null)
            return default;
        var addon = Path.Combine(install.AddonFolder, AddonFile);
        var shader = Path.Combine(install.ShaderFolder, ShaderFile);
        return new AddonFacts(true, SameFile(addon, Path.Combine(shipped, AddonFile)), SameFile(shader, Path.Combine(shipped, ShaderFile)),
            File.Exists(addon), File.Exists(shader), OldFiles(install).Any(), addonLoaded,
            File.Exists(addon) && File.GetLastWriteTimeUtc(addon) > gameStarted.ToUniversalTime(), updatedThisSession);
    }

    /// <summary>
    /// Copies the shipped add-on and shader in and removes WindowResize+'s. Returns what it did, one line each. A loaded add-on file (ours or
    /// WindowResize+'s) is renamed aside, which Windows allows for a file in use, and deleted by <see cref="Tidy"/> once it is no longer loaded.
    /// </summary>
    /// <exception cref="IOException">A folder or file can't be written (an install under Program Files needs the copy done by hand).</exception>
    /// <exception cref="UnauthorizedAccessException">The same, refused by Windows.</exception>
    public static List<string> Install(ReShadeInstall install, string shipped)
    {
        var done = new List<string>();
        Directory.CreateDirectory(install.AddonFolder);
        Directory.CreateDirectory(install.ShaderFolder);
        var addon = Path.Combine(install.AddonFolder, AddonFile);
        if (!SameFile(addon, Path.Combine(shipped, AddonFile)))
        {
            MoveAside(addon);
            File.Copy(Path.Combine(shipped, AddonFile), addon);
            done.Add($"Copied {AddonFile} to {install.AddonFolder}.");
        }
        var shader = Path.Combine(install.ShaderFolder, ShaderFile);
        if (!SameFile(shader, Path.Combine(shipped, ShaderFile)))
        {
            File.Copy(Path.Combine(shipped, ShaderFile), shader, true);
            done.Add($"Copied {ShaderFile} to {install.ShaderFolder}.");
        }
        foreach (var old in OldFiles(install))
        {
            if (Directory.Exists(old))
                Directory.Delete(old, true);
            else
                MoveAside(old);
            done.Add($"Removed WindowResize+'s {Path.GetFileName(old)}.");
        }
        return done;
    }

    /// <summary>Deletes add-on copies renamed aside earlier that are no longer loaded; one still in use stays for the next run.</summary>
    public static void Tidy(ReShadeInstall install)
    {
        if (!Directory.Exists(install.AddonFolder))
            return;
        foreach (var file in Directory.EnumerateFiles(install.AddonFolder, "*.addon64" + AsideMark + "*"))
        {
            try { File.Delete(file); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>WindowResize+'s add-on and shader folders still present: its add-on beside ours, its folder beside our shader's and under ReShade's default.</summary>
    public static IEnumerable<string> OldFiles(ReShadeInstall install)
    {
        var addon = Path.Combine(install.AddonFolder, OldAddonFile);
        if (File.Exists(addon))
            yield return addon;
        var folders = new[]
        {
            Path.Combine(Path.GetDirectoryName(install.ShaderFolder) ?? install.ShaderFolder, OldShaderSubfolder),
            Path.Combine(install.BaseFolder, "reshade-shaders", "Shaders", OldShaderSubfolder),
        };
        foreach (var folder in folders.Distinct(StringComparer.OrdinalIgnoreCase))
            if (Directory.Exists(folder))
                yield return folder;
    }

    /// <summary>Whether both files exist with the same bytes.</summary>
    public static bool SameFile(string a, string b)
    {
        if (!File.Exists(a) || !File.Exists(b) || new FileInfo(a).Length != new FileInfo(b).Length)
            return false;
        using var left = File.OpenRead(a);
        using var right = File.OpenRead(b);
        return SHA256.HashData(left).AsSpan().SequenceEqual(SHA256.HashData(right));
    }

    private static void MoveAside(string file)
    {
        if (!File.Exists(file))
            return;
        try
        {
            File.Delete(file);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Loaded by ReShade: Windows refuses the delete but allows the rename.
            File.Move(file, file + AsideMark + DateTime.UtcNow.Ticks);
        }
    }
}
