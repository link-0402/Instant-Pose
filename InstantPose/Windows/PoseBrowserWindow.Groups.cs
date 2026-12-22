using System.Globalization;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using InstantPose.Game;
using InstantPose.Posing;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The pose library's group poses (<see cref="GroupPoses"/>): listed beside the poses with a people mark and their count; a click opens the group
/// pose window on it, and "Save group pose..." opens that window on the picked actors for the folder shown.
/// </summary>
internal sealed partial class PoseBrowserWindow
{
    private readonly GroupPeopleCounts people = new();
    // The group poses saved when the tiles were read.
    private int groupSaves;

    /// <summary>The group pose window.</summary>
    public GroupPoseWindow? GroupWindow { get; set; }

    /// <summary>How many people the group pose holds, or null while it isn't read or when it can't be.</summary>
    private int? People(PoseLibraryEntry entry) => people.Get(entry.Path, entry.Written);

    /// <summary>Opens the group pose at <paramref name="path"/> to choose its actors. Null when opened, else why not.</summary>
    private string? OpenGroup(string path)
    {
        if (GroupWindow is not { Groups: not null } window)
            return NotStarted;
        window.Open(path);
        return null;
    }

    /// <summary>A group pose saved since: the folder is read again and the thumbnail loads again.</summary>
    private void PollGroups()
    {
        if (GroupWindow?.Groups is not { } groups || groups.Saved.Count == groupSaves)
            return;
        groupSaves = groups.Saved.Count;
        if (groups.Saved.Path is { } saved)
            thumbnails.Forget(saved);
        if (!scenes)
            listed = null;
    }

    /// <summary>"Save group pose..." after Save pose here, on the next row when it doesn't fit.</summary>
    private void DrawSaveGroup()
    {
        const string label = "Save group pose…";
        UiHelpers.SameLineIfFits(UiHelpers.IconTextButtonWidth(FontAwesomeIcon.UserFriends, label));
        var refused = GroupWindow?.Groups is { } groups ? groups.SaveRefusal(groups.Picked()) : NotStarted;
        if (Ui.IconTextButton(FontAwesomeIcon.UserFriends, label, refused ?? "Save the picked actors' poses and places in one file.", enabled: refused == null) && refused == null)
            GroupWindow!.OpenSave(folder!);
    }

    /// <summary>The people mark and count at the bottom left of the picture; <paramref name="corner"/> is that corner.</summary>
    private void DrawPeople(ImDrawListPtr draw, PoseLibraryEntry entry, Vector2 corner, float alpha)
    {
        var palette = Theme.Current.Palette;
        var scale = Theme.Current.Metrics.Scale;
        var count = People(entry)?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        var text = ImGui.CalcTextSize(count);
        var glyph = 22 * scale;
        var height = 20 * scale;
        var width = glyph + (count.Length > 0 ? text.X + 5 * scale : 0);
        var min = corner - new Vector2(0, height);
        draw.AddRectFilled(min, min + new Vector2(width, height), ImGui.GetColorU32(Alpha(palette.Panel, .8f * alpha)), 4 * scale);
        DrawGlyph(draw, FontAwesomeIcon.UserFriends, min, new Vector2(glyph, height), Alpha(palette.Text, alpha));
        draw.AddText(min + new Vector2(glyph, (height - text.Y) / 2), ImGui.GetColorU32(Alpha(palette.Text, alpha)), count);
    }
}
