using System.Globalization;
using InstantPose.Game;

namespace InstantPose.Posing;

/// <summary>
/// The pose autosave's files (p2-map section 6, after Brio's <c>Game/Core/AutoSaveService.cs</c>, its per-actor poses only): a folder
/// per autosave named for its time, <c>yyyy-MM-dd-HH-mm-ss</c>, holding one .pose per actor named safely, and the whole scene as
/// <see cref="SceneFile"/> beside them (p8-map decision 7); the newest kept, the rest moved to the Recycle Bin. Only folders named that way ever go.
/// File names never hold a game name (decision 9): an actor's pose is named for its rename, else "Actor N". No game access: the offline
/// tests compile this file.
/// </summary>
internal static class PoseAutoSaves
{
    public const string FolderFormat = "yyyy-MM-dd-HH-mm-ss";

    /// <summary>The scene an autosave writes beside its poses.</summary>
    public const string SceneFile = "scene" + SceneRecords.Extension;

    /// <summary>Brio's interval and count (<c>Config/AutoSaveConfiguration.cs</c>), and the bounds the settings allow.</summary>
    public const int DefaultSeconds = 60, DefaultKeep = 60, MinSeconds = 10, MaxSeconds = 3600, MinKeep = 1, MaxKeep = 1000;

    // A name past this is cut: the folder's path stays far within Windows's limit.
    private const int MaxName = 64;

    /// <summary>Seconds between autosaves as the settings allow them.</summary>
    public static int ClampSeconds(int seconds) => Math.Clamp(seconds, MinSeconds, MaxSeconds);

    /// <summary>How many autosave folders are kept, as the settings allow: at least one, so a prune never empties the folder.</summary>
    public static int ClampKeep(int keep) => Math.Clamp(keep, MinKeep, MaxKeep);

    /// <summary>The folder the Bridge tool's autosaves go to: beside <paramref name="root"/> with "-Test" after its name, never inside it.</summary>
    public static string TestRoot(string root)
    {
        root = Path.TrimEndingDirectorySeparator(root);
        return Path.Combine(Path.GetDirectoryName(root) ?? root, Path.GetFileName(root) + "-Test");
    }

    /// <summary>
    /// Where an autosave goes and how many folders are kept there: a test's (<paramref name="test"/>) go to <see cref="TestRoot"/> and prune
    /// nothing, any other's go to <paramref name="root"/>, pruned to <paramref name="keep"/> unless a test drove this GPose visit
    /// (<paramref name="visited"/>: Save now, which a test may have clicked).
    /// </summary>
    public static (string Folder, int? Keep) Target(string root, int keep, bool test, bool visited) =>
        test ? (TestRoot(root), null) : (root, visited ? null : keep);

    public static string FolderName(DateTime time) => time.ToString(FolderFormat, CultureInfo.InvariantCulture);

    public static bool IsFolderName(string name) =>
        DateTime.TryParseExact(name, FolderFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    /// <summary>The scene file in <paramref name="folder"/> when it is an autosave folder (named for its time) holding one; else null.</summary>
    public static string? ScenePath(string folder)
    {
        var path = Path.Combine(folder, SceneFile);
        return IsFolderName(Path.GetFileName(Path.TrimEndingDirectorySeparator(folder))) && File.Exists(path) ? path : null;
    }

    /// <summary>
    /// The name an actor's autosaved pose is filed under (decision 9): its rename (<see cref="SceneNames.Saved"/>), unless that is any
    /// tracked actor's game name (<paramref name="gameNames"/>), else "Actor N" by its GPose index (201 is Actor 1, as the target window's
    /// hidden names count), so an actor keeps its name from one autosave to the next. Never a game name, whatever the Hide setting.
    /// </summary>
    public static string ActorName(string? rename, string gameName, int objectIndex, IReadOnlySet<string> gameNames)
    {
        var number = GPoseIndices.Number(objectIndex);
        var name = SceneNames.Saved(rename, gameName, number);
        return gameNames.Contains(name) ? SceneNames.Fallback(number) : name;
    }

    /// <summary>Why an autosave writes no scene beside its poses, or null: never while a scene load runs (p8-map check 7), nor when a capture is refused.</summary>
    public static string? SceneSkipped(bool loading, string? refusal) => loading ? "a scene is loading" : refusal;

    /// <summary>
    /// A file name (without the extension) for <paramref name="actor"/>'s pose that <see cref="PoseFiles.NameProblem"/> takes: characters a
    /// file can't have become "_", a trailing dot goes, a name Windows keeps gets "_" before it, none becomes "Actor"; a name already in
    /// <paramref name="used"/> (which should ignore case) gets " (2)", " (3)"... Added to <paramref name="used"/>.
    /// </summary>
    public static string FileName(string actor, ISet<string> used)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var name = new string([.. actor.Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c)]).Trim();
        if (name.Length > MaxName)
            name = name[..MaxName].Trim();
        name = name.TrimEnd('.', ' ');
        if (name.Length == 0)
            name = "Actor";
        if (PoseFiles.NameProblem(name) != null)
            name = "_" + name;
        var unique = name;
        for (var n = 2; !used.Add(unique); n++)
            unique = $"{name} ({n})";
        return unique;
    }

    /// <summary>
    /// The autosave folders among <paramref name="names"/> past the newest <paramref name="keep"/>; other names are never picked. The newest by
    /// when each was <paramref name="made"/>, else by name: the names are local time, which goes back when summer time ends.
    /// </summary>
    public static List<string> Pruned(IEnumerable<string> names, int keep, Func<string, DateTime>? made = null) =>
        [.. names.Where(IsFolderName).OrderByDescending(name => made?.Invoke(name) ?? default).ThenByDescending(name => name, StringComparer.Ordinal).Skip(Math.Max(0, keep))];

    /// <summary>
    /// Takes the autosave folder <paramref name="folder"/> away with <paramref name="recycle"/> (<see cref="RecycleBin.MoveFolder"/>). When that
    /// fails <paramref name="failed"/> is told why and the folder is deleted, unless a file in it is in use: then it throws and the folder stays whole.
    /// </summary>
    public static void Discard(string folder, Action<string> recycle, Action<Exception> failed)
    {
        try
        {
            recycle(folder);
        }
        catch (Exception error)
        {
            // The shell has no error of its own for a file in use, and a delete would take the others before it stopped at that one.
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None).Dispose();
            failed(error);
            Directory.Delete(folder, true);
        }
    }

    /// <summary>
    /// Takes away (<paramref name="discard"/>) the autosave folders in <paramref name="root"/> past the newest <paramref name="keep"/> with poses
    /// and as many with only a scene; how many went.
    /// </summary>
    public static int Prune(string root, int keep, Action<string> discard)
    {
        if (!Directory.Exists(root))
            return 0;
        var gone = 0;
        // Those with poses and those with a scene alone each on their own count: an evening on the lights never pushes a pose out.
        var kinds = Directory.EnumerateDirectories(root).ToLookup(path => Directory.EnumerateFiles(path, "*" + PoseFiles.Extension).Any(), path => Path.GetFileName(path));
        foreach (var name in kinds.SelectMany(kind => Pruned(kind, keep, name => Directory.GetCreationTimeUtc(Path.Combine(root, name)))))
        {
            try
            {
                discard(Path.Combine(root, name));
                gone++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // In use: the next autosave tries again.
            }
        }
        return gone;
    }

    /// <summary>
    /// Writes each pose (its file name, from <see cref="FileName"/>, and its file) into the folder for <paramref name="time"/> in
    /// <paramref name="root"/>, whole (<see cref="PoseFiles.Save"/>), then prunes to the newest <paramref name="keep"/> with
    /// <paramref name="discard"/> unless it is null. The folder written.
    /// </summary>
    public static string Write(string root, DateTime time, IReadOnlyList<(string Name, PoseFile File)> poses, int? keep, Action<string> discard) =>
        Write(root, time, poses, keep, discard, null, out _);

    /// <summary>
    /// <see cref="Write(string, DateTime, IReadOnlyList{ValueTuple{string, PoseFile}}, int?, Action{string})"/>, with <paramref name="scene"/> (when there is
    /// one) written whole beside the poses as <see cref="SceneFile"/> (<see cref="SceneFiles.Save"/>) before the prune. A scene that can't be
    /// written leaves the poses written; why in <paramref name="sceneProblem"/>. With no poses either it throws, leaving no folder and pruning nothing.
    /// </summary>
    public static string Write(string root, DateTime time, IReadOnlyList<(string Name, PoseFile File)> poses, int? keep, Action<string> discard, SceneRecord? scene, out string? sceneProblem)
    {
        // A folder of its own: another game client may have saved in the same second.
        while (Directory.Exists(Path.Combine(root, FolderName(time))))
            time = time.AddSeconds(1);
        var folder = Path.Combine(root, FolderName(time));
        Directory.CreateDirectory(folder);
        foreach (var (name, file) in poses)
            PoseFiles.Save(PoseFiles.PathFor(folder, name), PoseFiles.Write(file));
        sceneProblem = scene != null ? SceneFiles.Save(Path.Combine(folder, SceneFile), scene, out _) : null;
        if (poses.Count == 0 && sceneProblem != null)
        {
            Directory.Delete(folder, true);
            throw new IOException(sceneProblem);
        }
        if (keep is { } count)
            Prune(root, count, discard);
        return folder;
    }

    /// <summary>The autosave folders in <paramref name="root"/>, newest first, with their poses' file names and whether each holds a scene.</summary>
    public static List<(string Folder, string[] Poses, bool Scene)> List(string root)
    {
        if (!Directory.Exists(root))
            return [];
        return [.. Directory.EnumerateDirectories(root).Where(path => IsFolderName(Path.GetFileName(path)))
            .OrderByDescending(path => Path.GetFileName(path), StringComparer.Ordinal)
            .Select(path => (path, Directory.EnumerateFiles(path, "*" + PoseFiles.Extension).Select(file => Path.GetFileName(file)).Order(StringComparer.OrdinalIgnoreCase).ToArray(),
                ScenePath(path) != null))];
    }
}

/// <summary>
/// What each actor's last autosave held: its edits and its model transform. An actor is due when it is edited (an edit, or a model
/// transform of Instant Pose's) and either changed since its last autosave or never saved. Framework thread only. Pure.
/// </summary>
internal sealed class AutoSaveMarks
{
    private readonly Dictionary<int, (BoneEdit[] Edits, ModelPose? Model)> saved = [];

    public static bool Edited(ReadOnlySpan<BoneEdit> edits, ModelPose? model) => edits.Length > 0 || model != null;

    public bool Due(int objectIndex, ReadOnlySpan<BoneEdit> edits, ModelPose? model) =>
        Edited(edits, model) && (!saved.TryGetValue(objectIndex, out var last) || !last.Edits.AsSpan().SequenceEqual(edits) || last.Model != model);

    /// <summary>The actor was autosaved holding these edits and this model transform.</summary>
    public void Saved(int objectIndex, ReadOnlySpan<BoneEdit> edits, ModelPose? model) => saved[objectIndex] = (edits.ToArray(), model);

    /// <summary>Forgets the actors not in <paramref name="tracked"/>: an index handed out again is a new actor.</summary>
    public void Keep(IEnumerable<int> tracked)
    {
        var keep = tracked.ToHashSet();
        foreach (var index in saved.Keys.Where(index => !keep.Contains(index)).ToArray())
            saved.Remove(index);
    }

    /// <summary>Forgets an actor that went: the next one at its index is a new actor.</summary>
    public void Forget(int objectIndex) => saved.Remove(objectIndex);

    public void Clear() => saved.Clear();
}

/// <summary>
/// Whether a test drove this GPose visit: it held the settings (<paramref name="held"/>), or XIV Bridge said a client drives the game
/// (<paramref name="driven"/>, its IPC). Once seen it stays so until GPose ends (<see cref="Ended"/>), as the bridge's hold lapses when a test
/// idles, its poses still on the actors. An IPC that throws counts as not driven; <paramref name="failed"/> hears of the first only. Pure.
/// </summary>
internal sealed class AutoSaveTesting(Func<bool> held, Func<bool> driven, Action<Exception> failed)
{
    /// <summary>Milliseconds between <see cref="Watch"/>'s checks, far below the two minutes the bridge's hold lasts.</summary>
    public const long CheckMilliseconds = 5000;

    private bool seen;
    private bool told;
    private long? asked;

    /// <summary>Each tick in GPose: asks as the visit starts and every <see cref="CheckMilliseconds"/>, for a test that comes and goes between two autosaves.</summary>
    public void Watch(long now)
    {
        if (seen || asked is { } last && now - last < CheckMilliseconds)
            return;
        asked = now;
        Read();
    }

    /// <summary>Asks now, as an autosave starts.</summary>
    public bool Read() => seen = seen || Ask();

    /// <summary>GPose ended: the next visit starts afresh.</summary>
    public void Ended()
    {
        seen = false;
        asked = null;
    }

    private bool Ask()
    {
        if (held())
            return true;
        try
        {
            return driven();
        }
        catch (Exception error)
        {
            if (!told)
                failed(error);
            told = true;
            return false;
        }
    }
}
