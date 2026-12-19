using System.Collections.Immutable;
using System.Text.Json;

namespace InstantPose.Posing;

/// <summary>A folder or a .pose file as the pose library shows it.</summary>
/// <param name="Own">Its own picture: a folder's (<see cref="PoseLibrary.FolderTile"/>), or the image named like a pose beside it.</param>
/// <param name="Shared">For a pose, its folder's picture, shown when it has none of its own (it may hold one, see <see cref="PoseLibrary.EmbeddedImage"/>).</param>
/// <param name="Added">When it came into its folder: the later of when it was made and last written (UTC), as a copy keeps its old write time.</param>
/// <param name="Written">When it was last written (UTC), as the scan saw it: the tag cache's key (<see cref="PoseTagCache"/>).</param>
/// <param name="Scene">For an autosave folder, the scene file it holds (<see cref="PoseAutoSaves.ScenePath"/>), which "Load scene" opens; else null.</param>
internal sealed record PoseLibraryEntry(string Path, string Name, bool Folder, string? Own, string? Shared, DateTime Added, DateTime Written = default,
    string? Scene = null);

/// <summary>
/// Reads pose folders for the pose library: a folder's subfolders, then its .pose files, each in name order with the image that
/// previews it. A pose pack usually holds one picture for all its poses, named like its folder or alone in it. Unreadable folders are
/// skipped. A file's tags aren't read here (Brio parses every file at scan time; this never does): <see cref="PoseTagCache"/> reads them
/// for the tiles shown. Copied from Instant Edit's <c>PoseLibrary.cs</c> (f0de8cf7), with a search that also keeps only some poses (the
/// favourites) and finds poses by their tags already read. No ImGui or Dalamud dependencies: the offline tests compile this file.
/// </summary>
internal static class PoseLibrary
{
    /// <summary>
    /// <paramref name="entries"/> folders first, then poses, each by name or with <paramref name="newestFirst"/>
    /// the newest first (by name when as new).
    /// </summary>
    public static List<PoseLibraryEntry> Sorted(IEnumerable<PoseLibraryEntry> entries, bool newestFirst)
    {
        var folders = entries.OrderBy(entry => !entry.Folder);
        return [.. newestFirst
            ? folders.ThenByDescending(entry => entry.Added).ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            : folders.ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)];
    }

    private static DateTime Added(FileSystemInfo info) => info.CreationTimeUtc > info.LastWriteTimeUtc ? info.CreationTimeUtc : info.LastWriteTimeUtc;

    public const string Extension = ".pose";
    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg"];

    private static readonly EnumerationOptions TopLevel = new() { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
    private static readonly EnumerationOptions Everywhere = new() { IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };

    public static bool IsImage(string path) => ImageExtensions.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>The library's own folders, as folders; one that is gone stays, so it can be taken off the list.</summary>
    public static List<PoseLibraryEntry> Roots(IEnumerable<string> roots, CancellationToken token)
    {
        var entries = new List<PoseLibraryEntry>();
        foreach (var root in roots)
        {
            token.ThrowIfCancellationRequested();
            var info = new DirectoryInfo(root);
            entries.Add(info.Exists
                ? new PoseLibraryEntry(root, RootName(root), true, FolderTile(root, Images(root)), null, Added(info))
                : new PoseLibraryEntry(root, RootName(root), true, null, null, DateTime.MinValue));
        }
        return entries;
    }

    /// <summary>A library folder's name: its last part, or the whole path for a drive.</summary>
    public static string RootName(string root) =>
        System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(root)) is { Length: > 0 } name ? name : root;

    /// <summary>The folders, then the poses (the files ending in <paramref name="extension"/>: the scene library's are scenes), in <paramref name="folder"/>.</summary>
    public static List<PoseLibraryEntry> List(string folder, CancellationToken token, string extension = Extension)
    {
        var entries = new List<PoseLibraryEntry>();
        var info = new DirectoryInfo(folder);
        foreach (var sub in info.EnumerateDirectories("*", TopLevel).OrderBy(sub => sub.Name, StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            entries.Add(FolderEntry(sub));
        }
        AddPoses(entries, folder, info.EnumerateFiles("*" + extension, TopLevel), token);
        return entries;
    }

    private static PoseLibraryEntry FolderEntry(DirectoryInfo folder) =>
        new(folder.FullName, folder.Name, true, FolderTile(folder.FullName, Images(folder.FullName)), null, Added(folder));

    /// <summary>
    /// The folders and poses in and below <paramref name="folder"/> whose names hold <paramref name="text"/>, at most <paramref name="limit"/>.
    /// A pose whose path is in <paramref name="tagged"/> (its tags, already read, hold the text) is found too. With <paramref name="keep"/>,
    /// only the poses it keeps are found, and no folders (the favourites, with or without a text). Poses are the files ending in
    /// <paramref name="extension"/>.
    /// </summary>
    public static List<PoseLibraryEntry> Search(string folder, string text, int limit, CancellationToken token,
        Func<string, bool>? keep = null, IReadOnlySet<string>? tagged = null, string extension = Extension)
    {
        var entries = new List<PoseLibraryEntry>();
        var info = new DirectoryInfo(folder);
        if (keep == null)
        {
            foreach (var sub in info.EnumerateDirectories("*", Everywhere))
            {
                token.ThrowIfCancellationRequested();
                if (entries.Count >= limit)
                    return entries;
                if (sub.Name.Contains(text, StringComparison.OrdinalIgnoreCase))
                    entries.Add(FolderEntry(sub));
            }
            entries.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        }
        var poses = info.EnumerateFiles("*" + extension, Everywhere)
            .Where(pose => (System.IO.Path.GetFileNameWithoutExtension(pose.Name).Contains(text, StringComparison.OrdinalIgnoreCase) ||
                            tagged?.Contains(pose.FullName) == true) && (keep == null || keep(pose.FullName)))
            .Take(limit - entries.Count);
        foreach (var group in poses.GroupBy(pose => pose.DirectoryName))
            AddPoses(entries, group.Key ?? folder, group, token);
        return entries;
    }

    /// <summary>Adds the poses of one folder, <paramref name="folder"/>, in name order.</summary>
    private static void AddPoses(List<PoseLibraryEntry> entries, string folder, IEnumerable<FileInfo> poses, CancellationToken token)
    {
        var files = Images(folder);
        var shared = FolderPreview(folder, files);
        foreach (var pose in poses.OrderBy(pose => pose.Name, StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            var name = System.IO.Path.GetFileNameWithoutExtension(pose.Name);
            entries.Add(new PoseLibraryEntry(pose.FullName, name, false, PosePreview(name, files.Images), shared, Added(pose), pose.LastWriteTimeUtc));
        }
    }

    /// <summary>The images in <paramref name="folder"/>, and the names of the .pose files there (without their extension).</summary>
    private static (List<string> Images, HashSet<string> Poses) Images(string folder)
    {
        try
        {
            var files = Directory.EnumerateFiles(folder, "*", TopLevel).ToList();
            return ([.. files.Where(IsImage)],
                new HashSet<string>(files.Where(file => System.IO.Path.GetExtension(file).Equals(Extension, StringComparison.OrdinalIgnoreCase))
                    .Select(System.IO.Path.GetFileNameWithoutExtension).OfType<string>(), StringComparer.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ([], []); }
    }

    private static string? FolderPreview(string folder, (List<string> Images, HashSet<string> Poses) files) => FolderPreview(folder, files.Images, files.Poses);

    private static string? FolderTile(string folder, (List<string> Images, HashSet<string> Poses) files) => FolderTile(folder, files.Images, files.Poses);

    /// <summary>
    /// A folder's tile picture: its own (<see cref="FolderPreview"/>), else the first pose's own image by name, so a folder whose poses all have
    /// thumbnails never goes blank. Its poses still show only <see cref="FolderPreview"/> as theirs.
    /// </summary>
    public static string? FolderTile(string folder, IReadOnlyList<string> images, IReadOnlySet<string> poses) =>
        FolderPreview(folder, images, poses) ?? images.Where(image => poses.Contains(System.IO.Path.GetFileNameWithoutExtension(image)))
            .Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault();

    /// <summary>
    /// A folder's own picture: the image named like the folder; else the only image that isn't a pose's own (named like one of its
    /// <paramref name="poses"/>, a pack's cover beside the thumbnails made for its poses); else, when every image is a pose's, the only image.
    /// </summary>
    public static string? FolderPreview(string folder, IReadOnlyList<string> images, IReadOnlySet<string> poses)
    {
        var name = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(folder));
        if (images.FirstOrDefault(image => string.Equals(System.IO.Path.GetFileNameWithoutExtension(image), name, StringComparison.OrdinalIgnoreCase)) is { } named)
            return named;
        var others = images.Where(image => !poses.Contains(System.IO.Path.GetFileNameWithoutExtension(image))).Take(2).ToList();
        return others.Count == 1 ? others[0] : others.Count == 0 && images.Count == 1 ? images[0] : null;
    }

    /// <summary>A pose's own picture: the image of the same name beside it.</summary>
    public static string? PosePreview(string pose, IReadOnlyList<string> images) =>
        images.FirstOrDefault(image => string.Equals(System.IO.Path.GetFileNameWithoutExtension(image), pose, StringComparison.OrdinalIgnoreCase));

    /// <summary>The picture a pose file holds itself (Brio saves one as Base64Image), or null.</summary>
    public static byte[]? EmbeddedImage(byte[] pose) => EmbeddedImage(pose, "Base64Image", PoseFiles.MaximumBytes);

    /// <summary>The picture a file of at most <paramref name="maximum"/> bytes holds under <paramref name="key"/> (a scene's is Image), or null.</summary>
    public static byte[]? EmbeddedImage(byte[] pose, string key, long maximum)
    {
        if (pose.Length > maximum)
            return null;
        var start = pose.Length >= 3 && pose[0] == 0xEF && pose[1] == 0xBB && pose[2] == 0xBF ? 3 : 0;
        try
        {
            using var document = JsonDocument.Parse(pose.AsMemory(start),
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty(key, out var image) || image.ValueKind != JsonValueKind.String)
                return null;
            var text = image.GetString();
            return string.IsNullOrEmpty(text) ? null : Convert.FromBase64String(text);
        }
        catch (Exception e) when (e is JsonException or FormatException)
        {
            return null;
        }
    }
}

/// <summary>
/// Favourite poses (Brio's <c>Config.Library.Favorites</c> and its heart, <c>Services/Library/ItemEntryBase.cs</c>), kept by the path
/// relative to the library folder they are in, with forward slashes, so a library moved or added again keeps them. Pure.
/// </summary>
internal static class PoseFavourites
{
    /// <summary>The library folder <paramref name="path"/> is in (the deepest when they nest), or null.</summary>
    public static string? RootOf(IEnumerable<string> roots, string path) =>
        roots.Where(root => string.Equals(Path.TrimEndingDirectorySeparator(path), Path.TrimEndingDirectorySeparator(root), StringComparison.OrdinalIgnoreCase) ||
                            path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            .MaxBy(root => root.Length);

    /// <summary>A pose's favourite key: its path relative to its library folder, with forward slashes; null outside every one.</summary>
    public static string? Key(IEnumerable<string> roots, string path)
    {
        if (RootOf(roots, path) is not { } root)
            return null;
        var relative = Path.GetRelativePath(root, path);
        return relative == "." ? null : relative.Replace(Path.DirectorySeparatorChar, '/');
    }

    /// <summary>
    /// A pose's key against <paramref name="saved"/> library folders when it is in one, else against <paramref name="all"/> (folders kept in
    /// memory only): a key that can be saved never comes from a folder that isn't.
    /// </summary>
    public static string? Key(IEnumerable<string> saved, IEnumerable<string> all, string path) => Key(saved, path) ?? Key(all, path);

    public static bool Is(IReadOnlySet<string> favourites, IEnumerable<string> roots, string path) =>
        Key(roots, path) is { } key && favourites.Contains(key);

    /// <summary>Makes the pose a favourite or not (<paramref name="on"/>; the other way round when null); its state after, or null outside every library folder.</summary>
    public static bool? Set(ISet<string> favourites, IEnumerable<string> roots, string path, bool? on = null)
    {
        if (Key(roots, path) is not { } key)
            return null;
        var wanted = on ?? !favourites.Contains(key);
        if (wanted)
            favourites.Add(key);
        else
            favourites.Remove(key);
        return wanted;
    }
}

/// <summary>
/// A pose file's tags, read on a task for the tiles shown and kept by path with the write time they were read for: a file written
/// since reads again. At most <see cref="Reading"/> files are read at once; a tile asks again each frame it shows. The search finds the
/// poses whose tags were read and hold its text (<see cref="Matching"/>). Safe from any thread. Pure.
/// </summary>
internal sealed class PoseTagCache
{
    private const int Reading = 4;
    private const int Kept = 20000;

    private readonly Lock gate = new();
    private readonly Dictionary<string, (DateTime Written, ImmutableArray<string> Tags)> read = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> reading = new(StringComparer.OrdinalIgnoreCase);
    private int version;

    /// <summary>Goes up each time tags are read.</summary>
    public int Version => Volatile.Read(ref version);

    /// <summary>The pose's tags as read for <paramref name="written"/>, or null when they weren't (yet, or since it was written).</summary>
    public ImmutableArray<string>? Get(string path, DateTime written)
    {
        lock (gate)
            return read.TryGetValue(path, out var tags) && tags.Written == written ? tags.Tags : null;
    }

    public void Set(string path, DateTime written, ImmutableArray<string> tags)
    {
        lock (gate)
        {
            if (read.Count >= Kept && !read.ContainsKey(path))
                read.Clear();
            read[path] = (written, tags);
            version++;
        }
    }

    /// <summary>
    /// Reads the pose's tags on a task unless they are read for <paramref name="written"/> or being read, or <see cref="Reading"/> files
    /// are; the task, or null when none started.
    /// </summary>
    public Task? Request(string path, DateTime written)
    {
        lock (gate)
        {
            if (read.TryGetValue(path, out var tags) && tags.Written == written || reading.Contains(path) || reading.Count >= Reading)
                return null;
            reading.Add(path);
        }
        return Task.Run(() =>
        {
            // Whatever the read throws, the slot frees and the pose counts as read, without tags: a bad file never stops the others.
            ImmutableArray<string> tags = [];
            try
            {
                tags = Read(path);
            }
            finally
            {
                lock (gate)
                    reading.Remove(path);
                Set(path, written, tags);
            }
        });
    }

    /// <summary>The poses whose tags, read, hold <paramref name="text"/>.</summary>
    public HashSet<string> Matching(string text)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (text.Length == 0)
            return found;
        lock (gate)
            foreach (var (path, tags) in read)
                if (tags.Tags.Any(tag => tag.Contains(text, StringComparison.OrdinalIgnoreCase)))
                    found.Add(path);
        return found;
    }

    /// <summary>A pose file's tags; none for a file that can't be read or isn't a pose.</summary>
    public static ImmutableArray<string> Read(string path)
    {
        try
        {
            if (new FileInfo(path).Length > PoseFiles.MaximumBytes)
                return [];
            return PoseFiles.ReadTags(File.ReadAllBytes(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
