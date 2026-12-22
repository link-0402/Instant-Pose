using InstantPose.Posing;

namespace InstantPose.Windows;

/// <summary>
/// The pose library's folders and favourites, kept in the configuration's <paramref name="savedRoots"/> and
/// <paramref name="savedFavourites"/>, with the autosave folder shown first and read-only: no pose is saved, deleted or rewritten there.
/// Changes made without saving them (the Bridge tool's) go to copies that hold until <see cref="DropUnsaved"/>, as the importer presets'
/// do. A favourite's key is its path relative to the saved folder it is in, so a key saved never comes from a folder the Bridge tool added;
/// a pose only under such a folder is a favourite in memory alone. The tag cache every tile reads from. Framework thread, but for
/// <see cref="Listing"/>'s work, which runs on a task over copies taken when it is made. The scene library (P8.5) is a second one, over the
/// configuration's scene folders, whose files are the ones ending in <paramref name="extension"/>; the pose library lists those ending in
/// <paramref name="also"/> too (group poses). An autosave folder that holds a scene is
/// listed with it (<see cref="PoseLibraryEntry.Scene"/>), for "Load scene". The folders pinned to the top of their listing are kept in
/// <paramref name="savedPins"/>, keyed as favourites are (<see cref="SetPinned"/>). No game access: the offline tests compile this file.
/// </summary>
internal sealed class PoseLibraryState(List<string> savedRoots, HashSet<string> savedFavourites, HashSet<string> savedPins, Action save,
    string autoSaveRoot, string extension = PoseLibrary.Extension, string? also = null)
{
    /// <summary>The most a search or the favourites find.</summary>
    public const int SearchLimit = 500;

    private List<string>? unsavedRoots;
    private HashSet<string>? unsavedFavourites;

    /// <summary>What the files listed end in: <c>.pose</c>, or <c>.ipscene</c> for the scene library.</summary>
    public string Extension { get; } = extension;

    /// <summary>Where the autosaves go: <c>&lt;plugin config dir&gt;\AutoSaves</c>.</summary>
    public string AutoSaveRoot { get; } = Path.TrimEndingDirectorySeparator(autoSaveRoot);

    /// <summary>The folders the user added: the saved ones, or the Bridge tool's changes to them.</summary>
    public IReadOnlyList<string> Roots => unsavedRoots ?? savedRoots;

    /// <summary>Every library folder, the autosave folder first (the library's own list leaves it out until it exists).</summary>
    public IEnumerable<string> AllRoots => [AutoSaveRoot, .. Roots];

    /// <summary>The saved library folders, the autosave folder first: the only ones a saved key or folder is made against.</summary>
    public IEnumerable<string> SavedRoots => [AutoSaveRoot, .. savedRoots];

    public IReadOnlySet<string> Favourites => unsavedFavourites ?? savedFavourites;

    public PoseTagCache Tags { get; } = new();

    /// <summary>Goes up when the folders change, so the shown list is read again.</summary>
    public int Version { get; private set; }

    /// <summary>The autosave folder and everything in it, where nothing is saved, deleted or rewritten from the library.</summary>
    public bool ReadOnly(string path) =>
        string.Equals(Path.TrimEndingDirectorySeparator(path), AutoSaveRoot, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(AutoSaveRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>The library folder <paramref name="path"/> is in, the autosave folder included; null outside every one.</summary>
    public string? RootOf(string path) => PoseFavourites.RootOf(AllRoots, path);

    /// <summary>Whether <paramref name="path"/> is in a saved library folder, so it may be saved in the configuration (the folder shown last).</summary>
    public bool IsSaved(string path) => PoseFavourites.RootOf(SavedRoots, path) != null;

    /// <summary>Adds a folder (its full path); false when it is listed already.</summary>
    public bool AddRoot(string path, bool persist = true)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (Roots.Contains(full, StringComparer.OrdinalIgnoreCase) || string.Equals(full, AutoSaveRoot, StringComparison.OrdinalIgnoreCase))
            return false;
        ChangeRoots(roots => roots.Add(full), persist);
        return true;
    }

    /// <summary>Takes a folder off the list (its files stay); false when it isn't listed.</summary>
    public bool RemoveRoot(string path, bool persist = true)
    {
        if (!Roots.Contains(path, StringComparer.OrdinalIgnoreCase))
            return false;
        ChangeRoots(roots => roots.RemoveAll(root => string.Equals(root, path, StringComparison.OrdinalIgnoreCase)), persist);
        return true;
    }

    private void ChangeRoots(Action<List<string>> change, bool persist)
    {
        Version++;
        if (!persist)
        {
            change(unsavedRoots ??= [.. savedRoots]);
            return;
        }
        unsavedRoots = null;
        change(savedRoots);
        save();
    }

    /// <summary>A pose's favourite key: against the saved folders when it is in one, else against the Bridge tool's; null outside the library.</summary>
    public string? FavouriteKey(string path) => PoseFavourites.Key(SavedRoots, AllRoots, path);

    public bool IsFavourite(string path) => FavouriteKey(path) is { } key && Favourites.Contains(key);

    /// <summary>
    /// Makes a pose a favourite or not (the other way round when <paramref name="on"/> is null); its state after, null outside the library.
    /// Saved with <paramref name="persist"/> when the pose is in a saved folder; a pose only in a folder the Bridge tool added, or a change
    /// without <paramref name="persist"/>, is kept in memory alone.
    /// </summary>
    public bool? SetFavourite(string path, bool? on = null, bool persist = true)
    {
        if (FavouriteKey(path) is not { } key)
            return null;
        var wanted = on ?? !Favourites.Contains(key);
        if (persist && PoseFavourites.Key(SavedRoots, path) != null)
        {
            Change(savedFavourites);
            if (unsavedFavourites != null)
                Change(unsavedFavourites);
            save();
        }
        else
            Change(unsavedFavourites ??= new HashSet<string>(savedFavourites, StringComparer.Ordinal));
        return wanted;

        void Change(HashSet<string> favourites)
        {
            if (wanted)
                favourites.Add(key);
            else
                favourites.Remove(key);
        }
    }

    // A folder's pin key: its path relative to the saved library folder it is in; null for a library folder itself, a folder only under one
    // the Bridge tool added, and the autosaves (read-only).
    private string? PinKey(string path) => ReadOnly(path) ? null : PoseFavourites.Key(SavedRoots, path);

    /// <summary>Whether the folder can be pinned (<see cref="SetPinned"/>).</summary>
    public bool CanPin(string path) => PinKey(path) != null;

    /// <summary>Whether the folder is pinned to the top of its listing.</summary>
    public bool IsPinned(string path) => PinKey(path) is { } key && savedPins.Contains(key);

    /// <summary>
    /// Pins a folder to the top of its listing or not (the other way round when <paramref name="on"/> is null), saved; its state after, or
    /// null when it can't be pinned: a library folder itself, one only under a folder the Bridge tool added, or an autosave folder.
    /// </summary>
    public bool? SetPinned(string path, bool? on = null)
    {
        if (PinKey(path) is not { } key)
            return null;
        var wanted = on ?? !savedPins.Contains(key);
        if (wanted)
            savedPins.Add(key);
        else
            savedPins.Remove(key);
        save();
        return wanted;
    }

    /// <summary>Back to the saved folders and favourites, dropping those changed without saving.</summary>
    public void DropUnsaved()
    {
        if (unsavedRoots != null)
            Version++;
        unsavedRoots = null;
        unsavedFavourites = null;
    }

    /// <summary>
    /// What a folder shows (null: the library's folders), or what a search finds in and below it (by name, or by the tags read), or only its
    /// favourite poses: the work to run on a task, over copies of the folders, the favourites and the tags taken now.
    /// </summary>
    public Func<CancellationToken, List<PoseLibraryEntry>> Listing(string? folder, string text, bool favouritesOnly)
    {
        var roots = AllRoots.ToArray();
        var saved = SavedRoots.ToArray();
        var favourites = new HashSet<string>(Favourites, StringComparer.Ordinal);
        var tagged = Tags.Matching(text);
        Func<string, bool>? keep = favouritesOnly ? path => PoseFavourites.Key(saved, roots, path) is { } key && favourites.Contains(key) : null;
        var extension = Extension;
        var autoSaves = AutoSaveRoot;
        return token =>
        {
            if (folder != null)
                return Scenes(text.Length == 0 && keep == null ? PoseLibrary.List(folder, token, extension, also) : PoseLibrary.Search(folder, text, SearchLimit, token, keep, tagged, extension, also));
            if (text.Length == 0 && keep == null)
                return PoseLibrary.Roots(roots.Where(root => root != AutoSaveRoot || Directory.Exists(root)), token);
            return Scenes([.. roots.Where(Directory.Exists).SelectMany(root => PoseLibrary.Search(root, text, SearchLimit, token, keep, tagged, extension, also)).Take(SearchLimit)]);
        };

        // An autosave folder's entry with the scene it holds.
        List<PoseLibraryEntry> Scenes(List<PoseLibraryEntry> entries) =>
        [
            .. entries.Select(entry => entry.Folder && string.Equals(Path.GetDirectoryName(entry.Path), autoSaves, StringComparison.OrdinalIgnoreCase) &&
                                       PoseAutoSaves.ScenePath(entry.Path) is { } scene ? entry with { Scene = scene } : entry),
        ];
    }

    /// <summary>The Brio and Anamnesis pose folders in Documents that exist and aren't listed yet.</summary>
    public string[] KnownFolders()
    {
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (documents.Length == 0)
            return [];
        return [.. new[] { Path.Combine(documents, "Brio", "Poses"), Path.Combine(documents, "Anamnesis", "Poses") }
            .Where(path => Directory.Exists(path) && !Roots.Contains(path, StringComparer.OrdinalIgnoreCase))];
    }
}
