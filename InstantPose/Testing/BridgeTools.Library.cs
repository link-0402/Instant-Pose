using System.Text.Json.Nodes;
using InstantPose.Posing;
using InstantPose.Windows;

namespace InstantPose.Testing;

/// <summary>
/// The pose library tool: the library's folders and favourites (changed in memory only, never saved to the user's configuration), a
/// folder listed or searched as the library lists it, a pose's tags read through its cache, a pose picked as a click in the library picks
/// it (through the pose file panel's preview, the pose applied while it is open), Make thumbnails counted, run and stopped, and the autosave run now and listed. An autosave the tool starts goes to a test folder beside
/// the real one (<see cref="PoseAutoSaver.TestRoot"/>), prunes nothing and leaves the actors' marks alone; reset deletes that folder.
/// </summary>
internal sealed partial class BridgeTools
{
    // The most entries a listing returns.
    private const int ListedEntries = 200;

    // The thumbnails the tool's runs saved, deleted by reset, and the run the tool started last (the job's run count then).
    private readonly HashSet<string> bridgeThumbnails = new(StringComparer.OrdinalIgnoreCase);
    private int bridgeThumbnailRun = -1;

    /// <summary>Runs on the bridge's worker thread: listings and tags read files there, picks and autosaves wait for frames.</summary>
    private JsonNode LibraryTool(JsonObject arguments)
    {
        var library = browser.Library;
        var action = String(arguments, "action") ?? "roots";
        switch (action)
        {
            case "roots":
                return OnFramework(LibraryRoots);
            case "add_root":
            {
                var path = String(arguments, "path") ?? throw new ArgumentException("Give the folder's path.");
                if (!Directory.Exists(path))
                    throw new ArgumentException($"There is no folder '{path}'.");
                return OnFramework(() => library.AddRoot(path, persist: false) ? LibraryRoots() : throw new ArgumentException("The folder is listed already."));
            }
            case "remove_root":
            {
                var path = String(arguments, "path") ?? throw new ArgumentException("Give the folder's path.");
                return OnFramework(() => library.RemoveRoot(path, persist: false) ? LibraryRoots() : throw new ArgumentException("The folder isn't listed."));
            }
            case "list":
            {
                var folder = String(arguments, "path");
                var text = (String(arguments, "text") ?? string.Empty).Trim();
                var favourites = Bool(arguments, "favourites");
                var work = OnFramework(() => folder == null || library.RootOf(folder) != null
                    ? library.Listing(folder, text, favourites)
                    : throw new ArgumentException("The folder isn't in the library."));
                List<PoseLibraryEntry> listed;
                try
                {
                    listed = work(CancellationToken.None);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    throw new ArgumentException(e.Message);
                }
                // As the library sorts it: pinned folders first, but on its own folder list. The pins are read on the framework thread.
                var roots = folder == null && text.Length == 0 && !favourites;
                var found = OnFramework(() => PoseLibrary.Sorted(listed, false, roots ? null : entry => library.IsPinned(entry.Path)));
                return OnFramework(() => new JsonObject
                {
                    ["folder"] = folder,
                    ["text"] = text,
                    ["favourites"] = favourites,
                    ["count"] = found.Count,
                    ["entries"] = new JsonArray([.. found.Take(ListedEntries).Select(entry => (JsonNode)LibraryEntry(entry))]),
                });
            }
            case "tags":
            {
                var path = String(arguments, "path") ?? throw new ArgumentException("Give the pose's path.");
                if (!File.Exists(path))
                    throw new ArgumentException($"There is no file '{path}'.");
                var written = File.GetLastWriteTimeUtc(path);
                var cached = library.Tags.Get(path, written) != null;
                for (var tries = 0; tries < 250 && library.Tags.Get(path, written) == null; tries++)
                {
                    // At most a few files are read at once: a tile's read under way leaves none started here, so wait and ask again.
                    if (library.Tags.Request(path, written) is { } reading)
                        reading.Wait(5000);
                    else
                        Thread.Sleep(20);
                }
                var tags = library.Tags.Get(path, written) ?? throw new ArgumentException("The tags weren't read in time.");
                return new JsonObject
                {
                    ["path"] = path,
                    ["cached"] = cached,
                    ["tags"] = new JsonArray([.. tags.Select(tag => (JsonNode)JsonValue.Create(tag))]),
                };
            }
            case "favourite":
            {
                var path = String(arguments, "path") ?? throw new ArgumentException("Give the pose's path.");
                bool? on = arguments["on"] is JsonValue value && value.TryGetValue<bool>(out var wanted) ? wanted : null;
                return OnFramework(() =>
                {
                    var state = library.SetFavourite(path, on, persist: false) ?? throw new ArgumentException("The pose isn't in a library folder.");
                    var node = LibraryRoots();
                    node["message"] = state ? "A favourite." : "Not a favourite.";
                    return node;
                });
            }
            case "pick":
            {
                var path = String(arguments, "path") ?? throw new ArgumentException("Give the pose's path.");
                if (!File.Exists(path))
                    throw new ArgumentException($"There is no file '{path}'.");
                return Preview(arguments, () =>
                {
                    if (browser.Pick(path) is { } blocked)
                        throw new ArgumentException(blocked);
                });
            }
            case "autosave_now":
            {
                var why = OnFramework(() => autoSaver.Start(Bool(arguments, "force"), testing: true));
                if (why != null)
                    return OnFramework(() => AutoSaveState(why));
                // The poses are built once the bodies are copied (a few frames), then written on a task.
                for (var tries = 0; tries < 300 && OnFramework(() => autoSaver.Busy); tries++)
                    framework.DelayTicks(1).GetAwaiter().GetResult();
                return OnFramework(() => AutoSaveState(autoSaver.Busy ? "The autosave hasn't finished yet." : autoSaver.Message));
            }
            case "autosave_list":
            {
                var listed = Bool(arguments, "test") ? autoSaver.TestRoot : autoSaver.Root;
                return new JsonObject
                {
                    ["root"] = listed,
                    ["folders"] = new JsonArray([.. PoseAutoSaves.List(listed).Select(save => (JsonNode)new JsonObject
                    {
                        ["folder"] = save.Folder,
                        ["poses"] = new JsonArray([.. save.Poses.Select(pose => (JsonNode)JsonValue.Create(pose))]),
                        ["scene"] = save.Scene,
                    })]),
                };
            }
            case "thumbnails":
                return ThumbnailsTool(arguments);
            case "reset":
                return OnFramework(() =>
                {
                    var released = ReleaseSettings();
                    var thumbnailsDeleted = DeleteBridgeThumbnails();
                    library.DropUnsaved();
                    var node = LibraryRoots();
                    node["settingsReleased"] = released;
                    node["testFolderDeleted"] = autoSaver.ClearTest();
                    node["thumbnailsDeleted"] = thumbnailsDeleted;
                    return node;
                });
            default:
                throw new ArgumentException($"Unknown action '{action}'.");
        }
    }

    /// <summary>
    /// Make thumbnails: count lists the poses without a thumbnail in and below a folder (none: every library folder), start counts them and
    /// starts a run on them as the popup's Start does (its options given, never saved), status reports the run, stop stops it.
    /// </summary>
    private JsonNode ThumbnailsTool(JsonObject arguments)
    {
        var job = OnFramework(() => browser.Thumbnails) ?? throw new ArgumentException("The posing core hasn't started.");
        var op = String(arguments, "op") ?? "status";
        switch (op)
        {
            case "count":
            case "start":
            {
                var folder = String(arguments, "path") is { } given ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(given)) : null;
                var shared = Bool(arguments, "include_shared");
                var work = OnFramework(() =>
                {
                    if (folder != null && browser.Library.RootOf(folder) == null)
                        throw new ArgumentException("The folder isn't in the library.");
                    // A run writes beside the poses: only into a folder the tool added (add_root, in memory), never the user's library or the
                    // autosaves (read-only, the test folder's included: a run there finds nothing).
                    if (op == "start" && (folder == null || browser.Library.IsSaved(folder) || browser.Library.ReadOnly(folder)))
                        throw new ArgumentException("A test run writes thumbnails: give a folder added with add_root, not one of the user's library folders.");
                    return browser.ThumbnailCounting(folder, shared);
                });
                var missing = work(CancellationToken.None);
                if (op == "count")
                    return new JsonObject
                    {
                        ["folder"] = folder,
                        ["includeShared"] = shared,
                        ["count"] = missing.Count,
                        ["poses"] = new JsonArray([.. missing.Take(ListedEntries).Select(pose => (JsonNode)JsonValue.Create(pose))]),
                    };
                var wait = arguments["wait"] is JsonValue value && value.TryGetValue<double>(out var seconds) ? (float)seconds : PoseThumbnailPlan.DefaultHairWait;
                return OnFramework(() =>
                {
                    // Every thumbnail this run saves is the tool's, deleted again by reset.
                    var refused = job.Start(missing, wait, path => bridgeThumbnails.Add(path));
                    if (refused == null)
                        bridgeThumbnailRun = job.Runs;
                    var node = ThumbnailState(job);
                    node["refused"] = refused;
                    return node;
                });
            }
            case "status":
                return OnFramework(() => ThumbnailState(job));
            case "stop":
                return OnFramework(() =>
                {
                    job.Stop();
                    return ThumbnailState(job);
                });
            default:
                throw new ArgumentException($"Unknown op '{op}'.");
        }
    }


    /// <summary>Stops a run of the tool's still going, then deletes every thumbnail its runs saved; how many were deleted. Framework thread.</summary>
    private int DeleteBridgeThumbnails()
    {
        if (browser.Thumbnails is { Running: true } job && job.Runs == bridgeThumbnailRun)
            job.Stop();
        var deleted = 0;
        foreach (var path in bridgeThumbnails)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                    deleted++;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                log.Warning(e, $"Couldn't delete the test thumbnail {path}.");
            }
        }
        bridgeThumbnails.Clear();
        return deleted;
    }

    private static JsonObject ThumbnailState(PoseThumbnailJob job) => new()
    {
        ["running"] = job.Running,
        ["done"] = job.Done,
        ["total"] = job.Total,
        ["made"] = job.Made,
        ["current"] = job.Current,
        ["waiting"] = job.Waiting,
        ["message"] = job.Message,
        ["refusal"] = job.Refusal,
        ["skipped"] = new JsonArray([.. job.Skipped.Select(skip => (JsonNode)new JsonObject { ["name"] = skip.Name, ["why"] = skip.Why })]),
    };

    /// <summary>The library's folders (the autosave folder first) and favourites.</summary>
    private JsonObject LibraryRoots()
    {
        var library = browser.Library;
        return new JsonObject
        {
            ["autoSaveRoot"] = library.AutoSaveRoot,
            ["autoSaveExists"] = Directory.Exists(library.AutoSaveRoot),
            ["roots"] = new JsonArray([.. library.Roots.Select(root => (JsonNode)JsonValue.Create(root))]),
            ["favourites"] = new JsonArray([.. library.Favourites.Order(StringComparer.Ordinal).Select(key => (JsonNode)JsonValue.Create(key))]),
        };
    }

    private JsonObject LibraryEntry(PoseLibraryEntry entry)
    {
        var library = browser.Library;
        var node = new JsonObject
        {
            ["name"] = entry.Name,
            ["path"] = entry.Path,
            ["folder"] = entry.Folder,
            ["readOnly"] = library.ReadOnly(entry.Path),
            ["picture"] = entry.Own ?? entry.Shared,
            ["scene"] = entry.Scene,
        };
        if (entry.Folder)
            node["pinned"] = library.IsPinned(entry.Path);
        else
        {
            node["favourite"] = library.IsFavourite(entry.Path);
            node["tags"] = library.Tags.Get(entry.Path, entry.Written) is { } tags
                ? new JsonArray([.. tags.Select(tag => (JsonNode)JsonValue.Create(tag))])
                : null;
        }
        return node;
    }

    /// <summary>The autosave's settings and its last result.</summary>
    private JsonObject AutoSaveState(string? message) => new()
    {
        ["message"] = message,
        ["enabled"] = autoSaver.Enabled,
        ["seconds"] = autoSaver.Seconds,
        ["keep"] = autoSaver.Keep,
        ["busy"] = autoSaver.Busy,
        ["root"] = autoSaver.Root,
        ["testRoot"] = autoSaver.TestRoot,
        ["lastFolder"] = autoSaver.LastFolder,
        ["lastPoses"] = autoSaver.LastFolder is { } folder && Directory.Exists(folder)
            ? new JsonArray([.. Directory.EnumerateFiles(folder, "*" + PoseFiles.Extension).Select(file => (JsonNode)JsonValue.Create(Path.GetFileName(file)))])
            : null,
        ["lastScene"] = autoSaver.LastFolder is { } written ? PoseAutoSaves.ScenePath(written) != null : null,
    };
}
