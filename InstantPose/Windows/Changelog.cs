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
        Release("1.0.3",
            Highlight("Use minion mods as independent props in scenes and GPose Together. Browse and categorize them in the Props tab."),
            Highlight("Single-frame photos can include active ReShade effects. Update the Instant Pose add-on in /ipose setup and restart the game."),
            Entry("World controls are grouped into tabs. Studio sets and custom props are in the Props tab."),
            Entry("Face expressions are grouped under Custom and Vanilla."),
            Entry("Fixed minion props losing their materials or disappearing in Void.")),
        Release("1.0.1",
            Highlight("Place a light on an actor: click or drag on their body to set a key, highlight or rim light."),
            Highlight("High-quality stills can include your ReShade effects. Update the Instant Pose add-on in /ipose setup and restart the game."),
            Highlight("Eight new expressions under Custom with an accent slider and sliders for parts of the face. They're for adult bodies only."),
            Highlight("Imported poses fit the actor's body proportions."),
            Entry("Z switches the bone gizmo between Move and Rotate. There's a switch in the Posing window too."),
            Entry("With IK on, dragging a forearm swings the elbow and the hand stays where it is."),
            Entry("The + next to Cameras adds a camera at the current view right away."),
            Entry("Duty lights are grouped in their own folder in the scene list."),
            Entry("Appearance edits your own character when no actor is picked."),
            Entry("GPose Together lists only party members and friends within 20 m of you."),
            Entry("Fixed actor placement, motion freeze and appearance changes not syncing properly in GPose Together."),
            Entry("Fixed bone dots and gizmos not lining up with the fitted ReShade preview."),
            Entry("Fixed bands in ambient occlusion at close range."),
            Entry("Fixed silhouette rim light showing on eyelids and other shallow folds."),
            Entry("Fixed diagonal streaks in bounce lighting.")),
        Release("1.0.0",
            Highlight("Hand contact: drag a hand onto a body and the palm rests on it."),
            Highlight("Place on body: click a spot on a body to put the selected hand there. It's under Reach to."),
            Highlight("Whole arm: the shoulder and back help a dragged hand reach."),
            Highlight("Ground menu: put the feet on the ground, or sit the actor on a surface."),
            Highlight("Named expressions: 57 ready-made faces with a strength slider. Combine two, or save your own. They're above the expression sliders."),
            Highlight("Group poses: save several actors' poses and places in one file and load them on others."),
            Highlight("Framing: one click moves the camera to a face, bust, half body, full body or group shot."),
            Highlight("High-quality still: a picture with clean edges and, if you want, real depth of field. It's on the Effects page."),
            Highlight("Undo and redo for lights, props, the world and effects: use the buttons next to their name, or Ctrl+Z while one is picked."),
            Entry("Keep out of bodies: a dragged leg or arm swings its knee or elbow around a body, and dragged hips do the same for both knees. It's in the IK row."),
            Entry("Keep out of bodies also works for characters that Customize+ scales, moves or turns. If it can't work for a drag, it says why below the box."),
            Entry("Place on body has a list of places too, like a shoulder, the waist or a thigh. Pick one and the hand goes there."),
            Entry("Take a photo without the UI: the camera button in the main window, or a hotkey you set."),
            Highlight("Redraw an actor from its right-click menu or a hotkey. Actors now stay in place and keep their pose when anything redraws them, Penumbra and Glamourer included."),
            Entry("Arrange selected actors: swap, line up, space evenly or face each other or the camera, and set where they all look."),
            Entry("Pose library: load a random pose, make missing thumbnails and pin folders to the top."),
            Entry("Pose hints warn about hands inside a body, and only check bones you've edited."),
            Entry("Importing a pose has a strength slider, to take only part of it."),
            Entry("Pose from picture works with several people in the picture: drag a box around one with the crop button on the picture's toolbar."),
            Entry("Move a light around an actor with angle, height and distance sliders. It stays pointed at their head."),
            Entry("Clone or move a light to the actor's other side from its right-click menu."),
            Entry("20 more lighting setups, with categories and search."),
            Entry("Scenes also save frozen actors, hat, visor, weapon and ear toggles, tints and wetness."),
            Highlight("GPose Together keeps everyone's actors and scene the same: it notices when something got lost on the way and sends it again. The member list says who is in sync."),
            Entry("GPose Together asks you the first time a friend or party member wants to join."),
            Entry("Autosave also saves changes to lights, props, the world and effects, and tells you when it fails."),
            Entry("Old autosaves go to the Recycle Bin instead of being deleted."),
            Entry("ReShade depth works on versions newer than 6.8.0."),
            Entry("Camera fixes: an offset turns with the camera, a locked camera holds its view and flying keeps the roll."),
            Entry("Fixed a stutter several times a second while an actor with many edited bones was selected."),
            Entry("Fixed the game freezing for a moment at the first autosave or scene save after the plugin loads."),
            Entry("The bone map and the Hair page cost much less to draw."),
            Entry("Fixed resized lighting setups changing brightness."),
            Entry("Fixed objects being deleted for everyone when you rejoined a GPose Together lobby after leaving GPose."),
            Entry("Fixed your own props, sky and stage not coming back in GPose Together when you leave GPose and enter it again."),
            Entry("Fixed GPose ending when you hide the zone in an inn room or another place with a built floor."),
            Entry("Fixed presets saved in one game client getting lost when a second one saved its own."),
            Entry("Fixed scenes saved while an actor was loading missing that actor. Saving over a scene now warns you first."),
            Entry("Fixed spawned actors losing hair and other colours set in Glamourer's advanced customization when a scene is loaded or their appearance is edited."),
            Entry("Fixed a spawned actor's old hair or face coming back when you edit its look again after putting a Glamourer design or an MCDF on it."),
            Entry("Fixed Revert not bringing a spawned actor's own look back after you take a Glamourer design off it."),
            Entry("Fixed a hidden hat or weapon showing again on a spawned actor when you change its appearance."),
            Entry("Fixed a hat staying on when you take it off or revert it."),
            Entry("Fixed the hat you picked turning back into the old one when you hide it and show it again, when looks go through Glamourer."),
            Entry("Fixed the hat, visor, weapon and ear buttons being wrong after a Glamourer design is put on, when looks go through Glamourer."),
            Entry("Fixed a colour set in Glamourer staying when you click the swatch that's already selected."),
            Entry("Fixed one scene's picture showing on the other scenes and poses in its folder."),
            Entry("Fixed falling petals keeping the same shape instead of turning."),
            Entry("Fixed undo and resets staying blocked after you click an empty spot on the bone map while typing a value."),
            Entry("Fixed the hat, visor, weapon and ear buttons not showing them again when looks go through Glamourer."),
            Entry("Fixed hair and cloth staying frozen when Brio's physics freeze was used too."),
            Entry("Fixed thumbnails that stopped loading after scrolling."),
            Entry("Fixed MCDF actors losing their files when a second game client loaded one."),
            Entry("Fixed Window size hotkeys firing while you type, and unloading undoing your own window size.")),
    ];

    /// <summary>Versions released without notes of their own: the newest release's notes stand for them.</summary>
    public static IReadOnlyList<string> WithoutNotes { get; } = ["1.0.2"];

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
