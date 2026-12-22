using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>
/// The scene library's files (p8-map decision 6(b), row P8.5): scenes are <c>.ipscene</c> files in folders the user adds, shown in the pose
/// library's browser shell, with no index of their own (Brio's <c>brio.data</c> is not copied). Save as names a scene as a pose is named
/// (<see cref="PoseFiles.NameProblem"/>) and asks before it writes over one; Save writes over the scene that was opened or saved last
/// (<see cref="SceneTarget"/>). No delete-all. No game access: the offline tests compile this file.
/// </summary>
internal static class SceneLibrary
{
    /// <summary>Where a scene named <paramref name="name"/> goes in <paramref name="folder"/>.</summary>
    public static string PathFor(string folder, string name) => Path.Combine(folder, name.Trim() + SceneRecords.Extension);

    /// <summary>
    /// Save as: the file a scene named <paramref name="name"/> goes to in <paramref name="folder"/>, or why not (a name a pose file can't
    /// have). With a file of that name there and no <paramref name="replace"/>, no path and <c>Exists</c>: the caller asks first.
    /// </summary>
    public static (string? Path, string? Problem, bool Exists) SaveAs(string folder, string name, bool replace, Func<string, bool> exists)
    {
        if (PoseFiles.NameProblem(name) is { } problem)
            return (null, problem, false);
        var path = PathFor(folder, name);
        return !replace && exists(path) ? (null, null, true) : (path, null, false);
    }

    /// <summary>The picture the scene file at <paramref name="path"/> holds, kept when Save writes over it without a new one; null when it has none or can't be read.</summary>
    public static string? KeptImage(string path)
    {
        try
        {
            var file = new FileInfo(path);
            return file.Exists && file.Length <= SceneRecords.MaximumBytes ? SceneRecords.Read(File.ReadAllBytes(path)).Scene?.Image : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// The Bridge tool's scene library folder: <c>SceneLibrary-Test</c> in the plugin's configuration folder, beside where a library of its own
    /// would be (as the autosave's <see cref="PoseAutoSaves.TestRoot"/>), and never one of the user's folders.
    /// </summary>
    public static string TestRoot(string configDirectory) => PoseAutoSaves.TestRoot(Path.Combine(configDirectory, "SceneLibrary"));
}

/// <summary>
/// The scene Save writes over: the one opened from a file or saved last, by its full path. One in a read-only folder (an autosave's scene) is
/// never a target, so opening it leaves Save with none, and Save as asks for a name. Framework thread. Pure.
/// </summary>
internal sealed class SceneTarget(Func<string, bool> readOnly)
{
    public const string NoTarget = "No scene is open yet. Save one with a name in the scene library first.";

    /// <summary>The file Save writes over, or null.</summary>
    public string? Current { get; private set; }

    // What saving over it would lose, until it was said once.
    private string? loses;

    /// <summary>
    /// The scene at <paramref name="path"/> was opened or saved: Save writes over it from now on, unless it is in a read-only folder.
    /// <paramref name="loses"/>: what saving over it would lose, said by the first Save instead of writing (<see cref="Ask"/>).
    /// </summary>
    public void Set(string path, string? loses = null)
    {
        var full = Path.GetFullPath(path);
        Current = readOnly(full) ? null : full;
        this.loses = loses;
    }

    /// <summary>What saving over the scene would lose, the first time it is asked for; null when nothing, or once it was said.</summary>
    public string? Ask()
    {
        var said = loses;
        loses = null;
        return said;
    }

    /// <summary>Why Save can't write now, or null.</summary>
    public string? SaveProblem => Current == null ? NoTarget : null;
}
