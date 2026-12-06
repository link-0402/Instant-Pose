using System.Globalization;
using System.Text;

namespace InstantPose.Game;

/// <summary>One hook as the support info lists it: its name, its state, how often it was called and how many errors its detour hit.</summary>
internal readonly record struct SupportHook(string Name, string State, long Calls, long Errors);

/// <summary>One integration (Penumbra, Glamourer, Customize+): loaded with its version, its IPC answering, its Allow switch, its last refusal's time.</summary>
internal readonly record struct SupportIntegration(string Name, bool Loaded, string? Version, bool Answers, bool Allowed, DateTime? LastRefusal);

/// <summary>Brio or Ktisis: loaded or not, with its version.</summary>
internal readonly record struct SupportPresence(string Name, bool Loaded, string? Version);

/// <summary>
/// What "Copy support info" reads: the versions, GPose and how many actors are tracked, every hook, the three integrations, Brio and Ktisis,
/// Instant Pose's own IPC switch, and the settings by name and value. Nothing here can hold a path, an actor's or a player's name, a log line
/// or another plugin's list: the game side fills it from typed values, and every outside string passes <see cref="SupportInfo.Clean"/>.
/// </summary>
internal sealed record SupportInput(
    string PluginVersion,
    string? DalamudVersion,
    int ApiLevel,
    string? GameVersion,
    bool InGPose,
    int TrackedActors,
    IReadOnlyList<SupportHook> Hooks,
    IReadOnlyList<SupportIntegration> Integrations,
    IReadOnlyList<SupportPresence> PosingPlugins,
    bool? KtisisPosing,
    bool PoseIpc,
    IReadOnlyList<KeyValuePair<string, string>> Settings);

/// <summary>
/// The Settings window's "Copy support info" (p8-map decision 10, row 188): plain text for a bug report, with the versions, the hook statuses,
/// the integrations' status lines and Allow switches, Brio's and Ktisis's presence, the IPC switch and the settings. Never a file path, an
/// actor's or a player's name, a log line, or any plugin beyond those five (Brio's dump lists social and sync plugins and copies the whole
/// log from a hard-coded <c>%APPDATA%</c> path, <c>Brio.cs:461</c>, <c>SettingsWindow.cs:986-990</c>; neither is copied). A refusal's own
/// text and a hook's reason or error message are left out, as either can carry a name or a path.
/// No game access: the offline tests compile this file.
/// </summary>
internal static class SupportInfo
{
    public const string Withheld = "(withheld)";

    public const string Title = "Instant Pose support info";

    public const string VersionsHeader = "Versions", GPoseHeader = "GPose", HooksHeader = "Hooks", IntegrationsHeader = "Integrations",
        PosingPluginsHeader = "Other posing plugins", IpcHeader = "Instant Pose's IPC", SettingsHeader = "Settings";

    /// <summary>The text copied to the clipboard.</summary>
    public static string Text(SupportInput input)
    {
        var text = new StringBuilder();
        text.Append(Title).Append('\n');

        Header(text, VersionsHeader);
        Line(text, $"Instant Pose {Version(input.PluginVersion)}");
        Line(text, $"Dalamud {Version(input.DalamudVersion)}, API level {input.ApiLevel.ToString(CultureInfo.InvariantCulture)}");
        Line(text, $"Game {Version(input.GameVersion)}");

        Header(text, GPoseHeader);
        Line(text, $"{(input.InGPose ? "In GPose" : "Not in GPose")}, {Count(input.TrackedActors, "actor")} tracked");

        Header(text, HooksHeader);
        foreach (var hook in input.Hooks)
        {
            var line = $"{Clean(hook.Name)}: {Clean(hook.State)}, {Count(hook.Calls, "call")}";
            if (hook.Errors > 0)
                line += $", {Count(hook.Errors, "error")}";
            Line(text, line);
        }

        Header(text, IntegrationsHeader);
        foreach (var plugin in input.Integrations)
        {
            var state = plugin.Answers ? "ready" : plugin.Loaded ? "loaded, IPC not ready or version not supported" : "not loaded";
            var line = $"{Clean(plugin.Name)} {Version(plugin.Version)}: {state}; {(plugin.Allowed ? "allowed" : "switched off")}";
            if (plugin.LastRefusal is { } at)
                line += $"; last refusal at {at.ToString("HH:mm:ss", CultureInfo.InvariantCulture)}";
            Line(text, line);
        }

        Header(text, PosingPluginsHeader);
        foreach (var plugin in input.PosingPlugins)
            Line(text, $"{Clean(plugin.Name)}: {(plugin.Loaded ? $"loaded, {Version(plugin.Version)}" : "not loaded")}");
        if (input.KtisisPosing is { } posing)
            Line(text, $"Ktisis's posing: {(posing ? "on" : "off")}");

        Header(text, IpcHeader);
        Line(text, input.PoseIpc ? "Allowed" : "Switched off");

        Header(text, SettingsHeader);
        foreach (var (name, value) in input.Settings)
            Line(text, $"{Clean(name)}: {Clean(value)}");
        return text.ToString();
    }

    /// <summary>A setting's value as the text gives it.</summary>
    public static string On(bool on) => on ? "on" : "off";

    /// <summary>
    /// The text when it is plain words: letters, digits, spaces and <c>. , ' ( ) + - _ #</c>, at most 120 characters; else <see cref="Withheld"/>.
    /// A path (<c>\</c>, <c>/</c>, <c>:</c>, <c>%</c>) never passes.
    /// </summary>
    public static string Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "none";
        text = text.Trim();
        if (text.Length > 120)
            return Withheld;
        foreach (var c in text)
            if (!char.IsLetterOrDigit(c) && c is not (' ' or '.' or ',' or '\'' or '(' or ')' or '+' or '-' or '_' or '#'))
                return Withheld;
        return text;
    }

    /// <summary>A version: digits, letters, dots, <c>+</c> and <c>-</c>, at most 40 characters, no spaces (a name has one); "unknown" when missing.</summary>
    public static string Version(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
            return "unknown";
        version = version.Trim();
        if (version.Length > 40)
            return Withheld;
        foreach (var c in version)
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('.' or '+' or '-'))
                return Withheld;
        return version;
    }

    private static string Count(long count, string noun) => $"{count.ToString(CultureInfo.InvariantCulture)} {noun}{(count == 1 ? string.Empty : "s")}";

    private static void Header(StringBuilder text, string header) => text.Append('\n').Append(header).Append('\n');

    private static void Line(StringBuilder text, string line) => text.Append("- ").Append(line).Append('\n');
}
