using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The changelog, after Instant Edit's (Ui/ChangelogWindow.cs): every release in <see cref="ChangelogCatalog"/>, newest first. It opens by itself
/// at load for a new version once the first-time setup is done, and from the main window's header and <c>/ipose changelog</c>; any opening marks
/// the version seen.
/// </summary>
internal sealed class ChangelogWindow : ToolWindow
{
    private readonly Configuration configuration;
    private readonly Action save;
    private readonly string version;

    /// <param name="version">Instant Pose's version, three parts (<see cref="ChangelogCatalog.DisplayVersion"/>).</param>
    public ChangelogWindow(Configuration configuration, Action save, string version)
        : base("Instant Pose changelog###instantpose-changelog")
    {
        this.configuration = configuration;
        this.save = save;
        this.version = version;
        Size = new Vector2(640, 520);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(460, 320), MaximumSize = new Vector2(1000, 900) };
        AllowPinning = true;
        AllowBackgroundBlur = true;
        if (ChangelogCatalog.OpensAtLoad(configuration.SetupDone, configuration.LastSeenChangelogVersion, version))
        {
            IsOpen = true;
            MarkSeen();
        }
    }

    public override void OnOpen() => MarkSeen();

    protected override void DrawContent()
    {
        var palette = Theme.Current.Palette;
        ImGui.TextColored(palette.Accent, "INSTANT POSE");
        ImGui.SameLine();
        ImGui.TextColored(palette.Muted, "CHANGELOG");
        ImGui.TextColored(palette.Muted, $"Version {version}");
        ImGui.Separator();
        using var content = ImRaii.Child("##instantpose-changelog-content", new Vector2(0, MathF.Max(1, ImGui.GetContentRegionAvail().Y)), true);
        if (!content.Success)
            return;
        foreach (var release in ChangelogCatalog.Releases)
        {
            DrawRelease(release);
            ImGui.Spacing();
        }
    }

    private static void DrawRelease(ChangelogRelease release)
    {
        var palette = Theme.Current.Palette;
        ImGui.TextColored(palette.Accent, $"Version {release.Version}");
        ImGui.Separator();
        foreach (var entry in release.Entries)
        {
            using var indent = ImRaii.PushIndent(ImGui.GetStyle().IndentSpacing * entry.Indent, false, entry.Indent > 0);
            var colour = entry.Kind switch
            {
                ChangelogEntryKind.Highlight => palette.Accent,
                ChangelogEntryKind.Important => palette.Warning,
                _ => palette.Text,
            };
            ImGui.TextColored(colour, "•");
            ImGui.SameLine(0, 6 * Theme.Current.Metrics.Scale);
            ImGui.TextWrapped(entry.Text);
        }
    }

    /// <summary>The version recorded as seen, saved when it changed.</summary>
    private void MarkSeen()
    {
        if (string.IsNullOrWhiteSpace(version) || string.Equals(configuration.LastSeenChangelogVersion, version, StringComparison.OrdinalIgnoreCase))
            return;
        configuration.LastSeenChangelogVersion = version;
        save();
    }
}
