using System.Diagnostics;
using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Plugin.Services;
using InstantPose.Resize;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The ReShade add-on's setup, drawn by the first-time setup and the Window size window: what the add-on does, whether ReShade runs in the game
/// and where it loads from, the add-on's state, and an Install or Update button only when ReShade runs. Files are looked at in the background
/// every few seconds while the panel shows, and written only when the button is clicked.
/// </summary>
internal sealed class ReShadeAddonPanel
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    private sealed record Detection(ReShadeInstall? Install, AddonFacts Facts, AddonSetupState State);

    private readonly string shipped;
    private readonly IPluginLog log;
    private readonly Lock gate = new();
    private Detection? detection;
    private DateTime detectedAt = DateTime.MinValue;
    private bool detecting;
    private bool installing;
    private bool updatedThisSession;
    private (Severity Severity, string Text)? outcome;

    public ReShadeAddonPanel(string shipped, IPluginLog log)
    {
        this.shipped = shipped;
        this.log = log;
    }

    /// <summary>The state as last found, or null before the first look; starts a new look when it is stale.</summary>
    public AddonSetupState? State => Current()?.State;

    /// <summary>Looks again on the next draw, as when a window opens.</summary>
    public void Refresh()
    {
        lock (gate)
            detectedAt = DateTime.MinValue;
    }

    private Detection? Current()
    {
        lock (gate)
        {
            if (detecting || installing || DateTime.UtcNow - detectedAt < Interval)
                return detection;
            detecting = true;
        }
        var updated = updatedThisSession;
        _ = Task.Run(() =>
        {
            Detection? found = null;
            try
            {
                using var process = Process.GetCurrentProcess();
                var install = FindReShade(process) is { } reshade ? ReShadeSetup.Locate(reshade.Module, reshade.Version) : null;
                if (install != null)
                    ReShadeSetup.Tidy(install);
                var facts = ReShadeSetup.Inspect(install, shipped, GetModuleHandleW(ReShadeSetup.AddonFile) != 0, process.StartTime, updated);
                found = new Detection(install, facts, ReShadeSetup.Classify(facts));
            }
            catch (Exception error)
            {
                log.Warning(error, "Could not look for ReShade and its add-on.");
            }
            finally
            {
                lock (gate)
                {
                    if (found != null)
                        detection = found;
                    detectedAt = DateTime.UtcNow;
                    detecting = false;
                }
            }
        });
        lock (gate)
            return detection;
    }

    /// <summary>
    /// The loaded ReShade module: its file's product name is "ReShade". Only modules in the game's folder (ReShade as dxgi.dll or d3d11.dll)
    /// and ones named ReShade* (the global injector's ReShade64.dll) are read, not every module's version.
    /// </summary>
    private static (string Module, string Version)? FindReShade(Process process)
    {
        var gameFolder = Path.GetDirectoryName(process.MainModule?.FileName ?? string.Empty) ?? string.Empty;
        foreach (ProcessModule module in process.Modules)
        {
            var path = module.FileName;
            if (string.IsNullOrEmpty(path))
                continue;
            if (!string.Equals(Path.GetDirectoryName(path), gameFolder, StringComparison.OrdinalIgnoreCase)
                && !module.ModuleName.StartsWith("ReShade", StringComparison.OrdinalIgnoreCase))
                continue;
            var info = FileVersionInfo.GetVersionInfo(path);
            if (string.Equals(info.ProductName, "ReShade", StringComparison.OrdinalIgnoreCase))
                return (path, info.ProductVersion ?? info.FileVersion ?? "?");
        }
        return null;
    }

    public void Draw()
    {
        Ui.HintWrapped("An optional ReShade add-on for Instant Pose. It upgrades FFXIV to native scRGB HDR (when Windows HDR is on), " +
                       "shows oversized window frames fitted to the monitor with game UI clicks following them, and keeps ReShade's depth " +
                       "on the game's real depth buffer (including under DLSS). ReShade screenshots stay full size and export in HDR when HDR is active. " +
                       "It needs ReShade 6.8.0 with full add-on support and DirectX 11.");
        ImGui.Spacing();
        var found = Current();
        if (found == null)
        {
            Ui.Spinner();
            ImGui.SameLine();
            Ui.Hint("Looking for ReShade");
            return;
        }
        var palette = Theme.Current.Palette;
        if (found.Install is not { } install)
        {
            Ui.StatusDot("ReShade", palette.Muted, "not running in the game");
            Ui.HintWrapped("Install ReShade 6.8.0 \"with full add-on support\" from reshade.me for the game's ffxiv_dx11.exe, then come back here to install the add-on.");
            if (Ui.IconTextButton(FontAwesomeIcon.Clipboard, "Copy reshade.me", "Copy ReShade's website address."))
                ImGui.SetClipboardText("https://reshade.me");
            return;
        }
        Ui.StatusDot("ReShade", palette.Success, $"{install.Version}, {install.BaseFolder}");
        if (!install.Version.StartsWith(ReShadeSetup.PinnedVersion, StringComparison.Ordinal))
            Ui.HintWrapped($"Depth pinning needs ReShade {ReShadeSetup.PinnedVersion}; on this version the preview works and depth is left to ReShade.");
        var (colour, text) = found.State switch
        {
            AddonSetupState.NotInstalled => (palette.Muted, "not installed"),
            AddonSetupState.Outdated => (palette.Warning, found.Facts.OldFilesPresent && found.Facts.AddonCurrent && found.Facts.ShaderCurrent
                ? "installed; WindowResize+'s old add-on is still there" : "differs from this version of Instant Pose"),
            AddonSetupState.RestartNeeded => (palette.Warning, "installed; restart the game to load it"),
            AddonSetupState.NotLoaded => (palette.Error, install.AddonDisabled
                ? "installed but switched off in ReShade's Add-ons tab"
                : "installed, but ReShade didn't load it. It needs the ReShade build with full add-on support."),
            _ => (palette.Success, "loaded"),
        };
        Ui.StatusDot("Add-on", colour, text);
        if (found.State is AddonSetupState.NotInstalled or AddonSetupState.Outdated)
        {
            bool busy;
            lock (gate)
                busy = installing;
            var label = found.State == AddonSetupState.NotInstalled ? "Install add-on" : "Update add-on";
            if (Ui.IconTextButton(FontAwesomeIcon.Download, label,
                    $"Copies {ReShadeSetup.AddonFile} to {install.AddonFolder} and {ReShadeSetup.ShaderFile} to {install.ShaderFolder}, " +
                    "and removes WindowResize+'s add-on. Restart the game afterwards.", enabled: !busy))
                Install(install);
        }
        if (outcome is { } shown)
            Ui.Banner("reshade-addon-outcome", shown.Severity, shown.Text);
        if (found.State is AddonSetupState.Ready)
            Ui.HintWrapped("Keep Generic Depth enabled in ReShade's Add-ons tab. The Window size window shows the add-on's connection.");
    }

    private void Install(ReShadeInstall install)
    {
        lock (gate)
        {
            if (installing)
                return;
            installing = true;
        }
        _ = Task.Run(() =>
        {
            (Severity, string) result;
            try
            {
                var done = ReShadeSetup.Install(install, shipped);
                updatedThisSession = true;
                result = (Severity.Success, string.Join(" ", done) + " Restart the game to load the add-on.");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                log.Warning(error, "Could not install the ReShade add-on.");
                result = (Severity.Error, $"Could not write the files: {error.Message} Close the game and copy {ReShadeSetup.AddonFile} to " +
                                          $"{install.AddonFolder} and {ReShadeSetup.ShaderFile} to {install.ShaderFolder} by hand, from {shipped}.");
            }
            lock (gate)
            {
                outcome = result;
                installing = false;
                detectedAt = DateTime.MinValue;
            }
        });
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint GetModuleHandleW(string moduleName);
}
