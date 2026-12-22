using System.Collections.Immutable;
using System.IO.Enumeration;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace InstantPose.Posing;

/// <summary>A folder, a .pose file or a group pose as the pose library shows it.</summary>
/// <param name="Own">Its own picture: a folder's (<see cref="PoseLibrary.FolderTile"/>), or the image named like a pose beside it.</param>
/// <param name="Shared">For a pose, its folder's picture, shown when it has none of its own (it may hold one, see <see cref="PoseLibrary.EmbeddedImage"/>).</param>
/// <param name="Added">When it came into its folder: the later of when it was made and last written (UTC), as a copy keeps its old write time.</param>
/// <param name="Written">When it was last written (UTC), as the scan saw it: the tag cache's key (<see cref="PoseTagCache"/>).</param>
/// <param name="Scene">For an autosave folder, the scene file it holds (<see cref="PoseAutoSaves.ScenePath"/>), which "Load scene" opens; else null.</param>
internal sealed record PoseLibraryEntry(string Path, string Name, bool Folder, string? Own, string? Shared, DateTime Added, DateTime Written = default,
    string? Scene = null)
{
    /// <summary>Whether it is a group pose's file rather than one pose's.</summary>
    public bool Group => !Folder && System.IO.Path.GetExtension(Path).Equals(PoseLibrary.GroupExtension, StringComparison.OrdinalIgnoreCase);
}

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
    /// <paramref name="entries"/> folders first, the ones <paramref name="pinned"/> keeps before the others, then poses, each by name or with
    /// <paramref name="newestFirst"/> the newest first (by name when as new).
    /// </summary>
    public static List<PoseLibraryEntry> Sorted(IEnumerable<PoseLibraryEntry> entries, bool newestFirst, Func<PoseLibraryEntry, bool>? pinned = null)
    {
        var folders = entries.OrderBy(entry => !entry.Folder).ThenBy(entry => !(entry.Folder && pinned?.Invoke(entry) == true));
        return [.. newestFirst
            ? folders.ThenByDescending(entry => entry.Added).ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            : folders.ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)];
    }

    private static DateTime Added(FileSystemInfo info) => info.CreationTimeUtc > info.LastWriteTimeUtc ? info.CreationTimeUtc : info.LastWriteTimeUtc;

    public const string Extension = ".pose";

    /// <summary>A group pose's (<c>Game/GroupPose.cs</c>), listed in the pose library beside the poses.</summary>
    public const string GroupExtension = ".ipgroup";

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

    /// <summary>
    /// The folders, then the poses (the files ending in <paramref name="extension"/>: the scene library's are scenes; those ending in
    /// <paramref name="also"/> too, the pose library's group poses), in <paramref name="folder"/>.
    /// </summary>
    public static List<PoseLibraryEntry> List(string folder, CancellationToken token, string extension = Extension, string? also = null)
    {
        var entries = new List<PoseLibraryEntry>();
        var info = new DirectoryInfo(folder);
        foreach (var sub in info.EnumerateDirectories("*", TopLevel).OrderBy(sub => sub.Name, StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            entries.Add(FolderEntry(sub));
        }
        AddPoses(entries, folder, Files(info, TopLevel, extension, also), token);
        return entries;
    }

    private static IEnumerable<FileInfo> Files(DirectoryInfo folder, EnumerationOptions options, string extension, string? also) => also == null
        ? folder.EnumerateFiles("*" + extension, options)
        : folder.EnumerateFiles("*", options).Where(file => file.Extension.Equals(extension, StringComparison.OrdinalIgnoreCase) ||
                                                            file.Extension.Equals(also, StringComparison.OrdinalIgnoreCase));

    private static PoseLibraryEntry FolderEntry(DirectoryInfo folder) =>
        new(folder.FullName, folder.Name, true, FolderTile(folder.FullName, Images(folder.FullName)), null, Added(folder));

    /// <summary>
    /// The folders and poses in and below <paramref name="folder"/> whose names hold <paramref name="text"/>, at most <paramref name="limit"/>.
    /// A pose whose path is in <paramref name="tagged"/> (its tags, already read, hold the text) is found too. With <paramref name="keep"/>,
    /// only the poses it keeps are found, and no folders (the favourites, with or without a text). Poses are the files ending in
    /// <paramref name="extension"/>, or in <paramref name="also"/>.
    /// </summary>
    public static List<PoseLibraryEntry> Search(string folder, string text, int limit, CancellationToken token,
        Func<string, bool>? keep = null, IReadOnlySet<string>? tagged = null, string extension = Extension, string? also = null)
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
        var poses = Files(info, Everywhere, extension, also)
            .Where(pose => (System.IO.Path.GetFileNameWithoutExtension(pose.Name).Contains(text, StringComparison.OrdinalIgnoreCase) ||
                            tagged?.Contains(pose.FullName) == true) && (keep == null || keep(pose.FullName)))
            .Take(limit - entries.Count);
        foreach (var group in poses.GroupBy(pose => pose.DirectoryName))
            AddPoses(entries, group.Key ?? folder, group, token);
        return entries;
    }

    /// <summary>
    /// Every pose (the files ending in <paramref name="extension"/>) in and below <paramref name="folder"/>, as the search walks it but with
    /// no limit, in no set order. A subfolder <paramref name="walk"/> refuses (by its name; <paramref name="folder"/> itself is never asked)
    /// is skipped with everything in it: the random pose's race folders (<see cref="PoseRaceFolders.Fits"/>).
    /// </summary>
    public static List<string> AllPoses(string folder, Func<string, bool> walk, CancellationToken token, string extension = Extension)
    {
        var poses = new FileSystemEnumerable<string>(folder, (ref FileSystemEntry entry) => entry.ToFullPath(), Everywhere)
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory && entry.FileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase),
            // Asked of every folder, so a big tree with few poses stops promptly too.
            ShouldRecursePredicate = (ref FileSystemEntry entry) =>
            {
                token.ThrowIfCancellationRequested();
                return walk(entry.FileName.ToString());
            },
        };
        var found = new List<string>();
        foreach (var pose in poses)
        {
            token.ThrowIfCancellationRequested();
            found.Add(pose);
        }
        return found;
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

    /// <summary>The images in <paramref name="folder"/>, and the names of the .pose files and group poses there (without their extension).</summary>
    private static (List<string> Images, HashSet<string> Poses) Images(string folder)
    {
        try
        {
            var files = Directory.EnumerateFiles(folder, "*", TopLevel).ToList();
            return ([.. files.Where(IsImage)],
                new HashSet<string>(files.Where(file => System.IO.Path.GetExtension(file) is var extension && (extension.Equals(Extension, StringComparison.OrdinalIgnoreCase) ||
                        extension.Equals(GroupExtension, StringComparison.OrdinalIgnoreCase)))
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

    /// <summary>
    /// The images that go when the pose or scene at <paramref name="path"/> is deleted or its thumbnail replaced: those beside it named like it.
    /// None while something else uses them: another file of that name (a pose and a scene share their picture), or the folder, when it has the name too.
    /// </summary>
    public static List<string> ImagesOf(string path)
    {
        var name = System.IO.Path.GetFileNameWithoutExtension(path);
        if (System.IO.Path.GetDirectoryName(path) is not { } folder || string.Equals(RootName(folder), name, StringComparison.OrdinalIgnoreCase))
            return [];
        try
        {
            var named = Directory.EnumerateFiles(folder, name + ".*", TopLevel)
                .Where(file => string.Equals(System.IO.Path.GetFileNameWithoutExtension(file), name, StringComparison.OrdinalIgnoreCase) &&
                               !string.Equals(System.IO.Path.GetFileName(file), System.IO.Path.GetFileName(path), StringComparison.OrdinalIgnoreCase)).ToList();
            return named.TrueForAll(IsImage) ? named : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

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
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException)
        {
            // InvalidOperationException: a text that isn't valid Unicode.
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
/// Race folders, for the pose library's random pose: a folder named for one or more races ("Viera", "Au Ra Poses", "Miqo'te F",
/// "Hyur &amp; Elezen", "Highlander") holds poses made for them, so a random pick below the folder shown skips one that names none of the
/// actor's race. The race is the game model's (its <c>RaceSexId</c>, 801 for <c>c0801</c>), never the look's Customize data. No ImGui or
/// Dalamud: the offline tests compile this file.
/// </summary>
internal static class PoseRaceFolders
{
    // The words that name a race, and the label each gives; a plural (one trailing s) too. Hyur's clans are labels of their own, so
    // "Highlander" fits only highlanders; the other clans' names only where they can't be common words. Au Ra is read apart (Labels):
    // "aura" alone is an English word.
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.Ordinal)
    {
        ["hyur"] = "hyur", ["midlander"] = "midlander", ["highlander"] = "highlander",
        ["elezen"] = "elezen", ["duskwight"] = "elezen", ["wildwood"] = "elezen",
        ["miqote"] = "miqote", ["miqo"] = "miqote",
        ["roegadyn"] = "roegadyn", ["roe"] = "roegadyn", ["hellsguard"] = "roegadyn",
        ["lalafell"] = "lalafell", ["lalafel"] = "lalafell", ["lala"] = "lalafell", ["plainsfolk"] = "lalafell", ["dunesfolk"] = "lalafell",
        ["xaela"] = "aura", ["raen"] = "aura",
        ["hrothgar"] = "hrothgar", ["hrothgal"] = "hrothgar", ["hroth"] = "hrothgar", ["helion"] = "hrothgar",
        ["viera"] = "viera", ["rava"] = "viera", ["veena"] = "viera",
    };

    // By race group, (n + 1) / 2 for a RaceSexId of n * 100 + body, from 1: its name and the labels it fits.
    private static readonly (string Name, string[] Keys)[] Groups =
    [
        ("Hyur", ["hyur", "midlander"]), ("Hyur", ["hyur", "highlander"]), ("Elezen", ["elezen"]), ("Miqo'te", ["miqote"]),
        ("Roegadyn", ["roegadyn"]), ("Lalafell", ["lalafell"]), ("Au Ra", ["aura"]), ("Hrothgar", ["hrothgar"]), ("Viera", ["viera"]),
    ];

    /// <summary>
    /// The races a folder's name labels: its words (apostrophes dropped, split on anything but letters, any case) that name a race, or
    /// their plurals. Au Ra is "au" then "ra" (any separator, Au'Ra too), or one word with a capital R inside ("AuRa", not "Aura" or "AURA",
    /// English words). A Hyur clan named drops "hyur" ("Hyur Highlander" is for highlanders). None for a folder that isn't a race folder.
    /// </summary>
    public static HashSet<string> Labels(string name)
    {
        // Au'Ra's apostrophe parts its two words, as a space does; every other one goes (Miqo'te).
        var text = Regex.Replace(name, @"(?i)(?<!\p{L})au['\u2019](?=ra)", "au ").Replace("'", "").Replace("\u2019", "");
        var words = Regex.Split(text, @"\P{L}+").Where(word => word.Length > 0).ToList();
        var labels = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < words.Count; i++)
        {
            var word = words[i].ToLowerInvariant();
            if (word == "au" && i + 1 < words.Count && words[i + 1].ToLowerInvariant() is "ra" or "ras")
            {
                labels.Add("aura");
                i++;
            }
            else if (Aliases.TryGetValue(word, out var label) || word.EndsWith('s') && Aliases.TryGetValue(word[..^1], out label))
                labels.Add(label);
            else if (word is "aura" or "auras" && words[i][2] == 'R' && words[i] != words[i].ToUpperInvariant())
                labels.Add("aura");
        }
        if (labels.Contains("midlander") || labels.Contains("highlander"))
            labels.Remove("hyur");
        return labels;
    }

    /// <summary>A human model's race (by its <c>RaceSexId</c>): its name and the labels it fits; null for an id outside the playable races.</summary>
    public static (string Name, IReadOnlySet<string> Keys)? Race(ushort raceSexId)
    {
        var group = (raceSexId / 100 + 1) / 2;
        return group is >= 1 and <= 9 ? (Groups[group - 1].Name, new HashSet<string>(Groups[group - 1].Keys, StringComparer.Ordinal)) : null;
    }

    /// <summary>Whether a folder named <paramref name="name"/> is walked for an actor of <paramref name="keys"/> (null: any race): it isn't a race folder, or names one of them.</summary>
    public static bool Fits(string name, IReadOnlySet<string>? keys) => keys == null || Labels(name) is not { Count: > 0 } labels || labels.Overlaps(keys);

    /// <summary>
    /// The library folders the "All folders" view's random pose reads: those whose own name fits <paramref name="keys"/>, less one inside
    /// another kept (its poses are read there, past the same race folders).
    /// </summary>
    public static List<string> Roots(IEnumerable<string> roots, IReadOnlySet<string>? keys)
    {
        var kept = roots.Where(root => Fits(PoseLibrary.RootName(root), keys)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return [.. kept.Where(root => !kept.Any(other => !string.Equals(other, root, StringComparison.OrdinalIgnoreCase) &&
                                                         root.StartsWith(Path.EndsInDirectorySeparator(other) ? other : other + Path.DirectorySeparatorChar,
                                                             StringComparison.OrdinalIgnoreCase)))];
    }

    /// <summary>
    /// The poses a random pick chooses from, each once: in and below <paramref name="shown"/>, or (null, the "All folders" view) in the
    /// library folders <see cref="Roots"/> keeps, past the race folders below that don't fit <paramref name="keys"/>. A folder that is gone
    /// has none.
    /// </summary>
    public static List<string> Poses(string? shown, IEnumerable<string> roots, IReadOnlySet<string>? keys, CancellationToken token)
    {
        var folders = shown != null ? new List<string> { shown } : Roots(roots, keys);
        return [.. folders.Where(Directory.Exists).SelectMany(folder => PoseLibrary.AllPoses(folder, name => Fits(name, keys), token))
            .Distinct(StringComparer.OrdinalIgnoreCase)];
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
