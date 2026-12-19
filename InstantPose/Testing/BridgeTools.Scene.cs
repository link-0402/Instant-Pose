using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Windows;

namespace InstantPose.Testing;

/// <summary>
/// The scene tool (P8.2, p8-map section 9): capture (read only, the default) reads the scene as Save scene does, through the same
/// <see cref="SceneSaver"/>, and replies with its summary, what it leaves out and why, and the size of its JSON, writing nothing; save does the
/// same and writes the file at path, which must be a <c>.ipscene</c> under the system's temp folder (no test writes into the user's folders),
/// then reads it back. The capture's own watches are taken off again; the window's capture and picture are left alone.
/// </summary>
internal sealed partial class BridgeTools
{
    /// <summary>Runs on the bridge's worker thread: the capture waits frames for the poses' copies.</summary>
    private JsonNode SceneTool(JsonObject arguments)
    {
        var action = String(arguments, "action") ?? "capture";
        switch (action)
        {
            case "capture":
            {
                var captured = SceneCaptureNow();
                return SceneNode(captured, captured.Scene is { } scene ? SceneRecords.Write(scene, out _)?.Length : null);
            }
            case "save":
            {
                var path = String(arguments, "path") ?? throw new ArgumentException("Give the .ipscene file's full path, under the temp folder.");
                if (SceneFiles.TestPathProblem(path, Path.GetTempPath()) is { } outside)
                    throw new ArgumentException(outside);
                path = Path.GetFullPath(path);
                var captured = SceneCaptureNow();
                if (captured.Scene is not { } scene)
                    throw new ArgumentException(captured.Problem ?? "Nothing was captured.");
                if (SceneFiles.Save(path, scene, out var bytes) is { } problem)
                    throw new ArgumentException(problem);
                var node = SceneNode(captured, bytes);
                var back = SceneRecords.Read(File.ReadAllBytes(path));
                node["path"] = path;
                node["readBack"] = new JsonObject
                {
                    ["problem"] = back.Problem,
                    ["leftOut"] = new JsonArray([.. back.LeftOut.Select(item => (JsonNode)item)]),
                    ["actors"] = back.Scene?.Actors.Count,
                };
                return node;
            }
            case "read":
                return SceneReadTool(arguments);
            case "load":
                return SceneLoad(arguments);
            case "status":
                return OnFramework(() => SceneLoadNode(Loading().Loader));
            case "cancel":
                return OnFramework(() =>
                {
                    var loader = Loading().Loader;
                    var node = SceneLoadNode(loader);
                    node["cancelled"] = loader.Cancel();
                    node["report"] = SceneLoadNode(loader);
                    return (JsonNode)node;
                });
            case "restore_check":
                return SceneRestoreCheck(arguments);
            case "library":
                return SceneLibraryTool(arguments);
            default:
                throw new ArgumentException($"Unknown action '{action}': capture, save, read, load, status, cancel, restore_check or library.");
        }
    }

    /// <summary>
    /// library (P8.5): the scene library, whose test files go only into its test folder (<see cref="SceneLibrary.TestRoot"/>), never into the
    /// user's. op list (default, read only): the user's scene folders, the autosave folder, the scene Save writes over, and the scenes of the
    /// test folder (or of path, a folder in the scene library) newest first, as the library lists them. save (name, replace): the scene captured
    /// as Save scene captures it and written under name into the test folder, the name checked as Save as checks it; the scene Save writes over
    /// stays as it was. clear: the test folder deleted.
    /// </summary>
    private JsonNode SceneLibraryTool(JsonObject arguments)
    {
        var test = SceneLibrary.TestRoot(pi.GetPluginConfigDirectory());
        var op = String(arguments, "op") ?? "list";
        switch (op)
        {
            case "list":
            {
                var scenes = browser.SceneLibrary;
                var folder = String(arguments, "path") is { } asked ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(asked)) : test;
                if (!string.Equals(folder, test, StringComparison.OrdinalIgnoreCase) && OnFramework(() => scenes.RootOf(folder)) == null)
                    throw new ArgumentException("The folder is neither the test folder nor in the scene library.");
                List<PoseLibraryEntry> found;
                try
                {
                    // As the library lists it: an autosave folder with the scene it holds.
                    var work = OnFramework(() => scenes.Listing(folder, string.Empty, false));
                    found = Directory.Exists(folder) ? work(CancellationToken.None) : [];
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    throw new ArgumentException(e.Message);
                }
                // Pinned folders first, as the library sorts them; the pins are read on the framework thread.
                found = OnFramework(() => PoseLibrary.Sorted(found, true, entry => scenes.IsPinned(entry.Path)));
                return OnFramework(() => new JsonObject
                {
                    ["testRoot"] = test,
                    ["autoSaveRoot"] = scenes.AutoSaveRoot,
                    ["roots"] = new JsonArray([.. scenes.Roots.Select(root => (JsonNode)JsonValue.Create(root))]),
                    ["current"] = window.Scene?.Target.Current,
                    ["folder"] = folder,
                    ["count"] = found.Count,
                    ["entries"] = new JsonArray([.. found.Take(ListedEntries).Select(entry => (JsonNode)new JsonObject
                    {
                        ["name"] = entry.Name,
                        ["path"] = entry.Path,
                        ["folder"] = entry.Folder,
                        ["added"] = entry.Added.ToString("O"),
                        ["picture"] = entry.Own ?? entry.Shared,
                        ["scene"] = entry.Scene,
                    })]),
                });
            }
            case "save":
            {
                var name = String(arguments, "name") ?? throw new ArgumentException("Give the scene's name.");
                var (path, problem, exists) = SceneLibrary.SaveAs(test, name, Bool(arguments, "replace"), File.Exists);
                if (problem != null)
                    throw new ArgumentException(problem);
                if (exists)
                    throw new ArgumentException($"A scene named '{name.Trim()}' is in the test folder: give replace to write over it.");
                var captured = SceneCaptureNow();
                if (captured.Scene is not { } scene)
                    throw new ArgumentException(captured.Problem ?? "Nothing was captured.");
                Directory.CreateDirectory(test);
                if (SceneFiles.Save(path!, scene, out var bytes) is { } refused)
                    throw new ArgumentException(refused);
                var node = SceneNode(captured, bytes);
                node["path"] = path;
                node["testRoot"] = test;
                return node;
            }
            case "clear":
                try
                {
                    if (Directory.Exists(test))
                        Directory.Delete(test, true);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    throw new ArgumentException($"The test folder couldn't be deleted: {e.Message}");
                }
                return new JsonObject { ["testRoot"] = test, ["deleted"] = !Directory.Exists(test) };
            default:
                throw new ArgumentException($"Unknown op '{op}': list, save or clear.");
        }
    }

    private SceneLoading Loading() => window.SceneLoad ?? throw new ArgumentException("The posing core hasn't started.");

    /// <summary>
    /// read (read only, P9.4): the .ipscene under the temp folder read here, nothing loaded; replies with the spawns' MCDF files as a load with
    /// these picks would find them (<see cref="SceneMcdfsNode"/>) and what the file left out.
    /// </summary>
    private JsonNode SceneReadTool(JsonObject arguments)
    {
        var (path, read) = SceneFileOf(arguments);
        var scene = read.Scene!;
        var picks = ScenePicksOf(arguments, scene);
        return new JsonObject
        {
            ["path"] = path,
            ["actors"] = scene.Actors.Count,
            ["mcdfs"] = SceneMcdfsNode(scene, Path.GetDirectoryName(path), picks),
            ["leftOut"] = new JsonArray([.. read.LeftOut.Select(item => (JsonNode)item)]),
        };
    }

    /// <summary>
    /// load: the .ipscene under the temp folder read here, off the framework thread, then the loader started with the options and the MCDF
    /// picks; with wait (the default) the frames are waited until it ends (at most frames, default 6000), and the report is the reply, with
    /// the spawns' MCDF files as checked before the load.
    /// </summary>
    private JsonNode SceneLoad(JsonObject arguments)
    {
        var (path, read) = SceneFileOf(arguments);
        var options = SceneLoadOptionsOf(arguments);
        var picks = ScenePicksOf(arguments, read.Scene!);
        var folder = Path.GetDirectoryName(path);
        var mcdfs = SceneMcdfsNode(read.Scene!, folder, picks);
        OnFramework(() => Loading().Loader.Start(read, folder, options, picks) is { } refused ? throw new ArgumentException(refused) : 0);
        var limit = Math.Clamp(Int(arguments, "frames") ?? 6000, 0, 20000);
        var waited = 0;
        if (arguments["wait"] is not JsonValue wait || !wait.TryGetValue<bool>(out var waits) || waits)
            while (waited < limit && OnFramework(() => Loading().Loader.Running))
            {
                framework.DelayTicks(1).GetAwaiter().GetResult();
                waited++;
            }
        return OnFramework(() =>
        {
            var node = SceneLoadNode(Loading().Loader);
            node["path"] = path;
            node["waited"] = waited;
            node["mcdfs"] = mcdfs;
            return (JsonNode)node;
        });
    }

    /// <summary>The .ipscene at path (under the temp folder only) read here, or why not.</summary>
    private static (string Path, SceneRead Read) SceneFileOf(JsonObject arguments)
    {
        var path = String(arguments, "path") ?? throw new ArgumentException("Give the .ipscene file's full path, under the temp folder.");
        if (SceneFiles.TestPathProblem(path, Path.GetTempPath()) is { } outside)
            throw new ArgumentException(outside);
        path = Path.GetFullPath(path);
        var read = SceneLoading.ReadFile(path);
        if (read.Scene == null)
            throw new ArgumentException(read.Problem ?? "The scene can't be read.");
        return (path, read);
    }

    /// <summary>
    /// The MCDF picks from the arguments (P9.4): picks, an object of scene actor (its id, or its saved name when only one spawn with an MCDF
    /// has it) to the MCDF file's full path, a <c>.mcdf</c> under the temp folder as the scene file is (<see cref="SceneFiles.TestPickProblem"/>),
    /// or "" to ignore it. Only a spawn with an MCDF can be named. Null without picks.
    /// </summary>
    private static Dictionary<Guid, string>? ScenePicksOf(JsonObject arguments, SceneRecord scene)
    {
        if (arguments["picks"] is not JsonObject given)
            return arguments["picks"] == null ? null : throw new ArgumentException("picks: an object of actor id or name to an MCDF file's path (\"\" to ignore it).");
        var named = scene.Actors.Where(actor => !actor.You && actor.Links?.Mcdf != null).ToList();
        var picks = new Dictionary<Guid, string>();
        foreach (var (key, value) in given)
        {
            var pick = value is JsonValue text && text.TryGetValue<string>(out var path) ? path : throw new ArgumentException($"picks: '{key}' needs a path, or \"\" to ignore it.");
            if (SceneFiles.TestPickProblem(pick, Path.GetTempPath()) is { } outside)
                throw new ArgumentException($"picks: '{key}': {outside}");
            if (pick != SceneLoads.Ignore)
                pick = Path.GetFullPath(pick);
            var matches = Guid.TryParse(key, out var id) ? named.Where(actor => actor.Id == id).ToList() : named.Where(actor => actor.Name == key).ToList();
            picks[matches.Count switch
            {
                1 => matches[0].Id,
                0 => throw new ArgumentException($"picks: no spawn with an MCDF is '{key}': {string.Join(", ", named.Select(actor => $"{actor.Name} ({actor.Id})"))}."),
                _ => throw new ArgumentException($"picks: {matches.Count} spawns are named '{key}': give the id."),
            }] = pick;
        }
        return picks;
    }

    /// <summary>Each spawn's MCDF as a load with the picks would find it: id, name, the saved file and size, status, the file read, why none, the note, the pick.</summary>
    private static JsonArray SceneMcdfsNode(SceneRecord scene, string? folder, IReadOnlyDictionary<Guid, string>? picks) =>
        new([.. SceneLoads.Mcdfs(scene, folder, picks, SceneLoading.SizeOf).Select(row => (JsonNode)new JsonObject
        {
            ["id"] = row.Actor.Id.ToString(),
            ["name"] = row.Actor.Name,
            ["mcdf"] = row.Actor.Links!.Mcdf!.Name,
            ["size"] = row.Actor.Links.Mcdf.Size,
            ["status"] = row.Check.Status.ToString(),
            ["path"] = row.Check.Path,
            ["problem"] = row.Check.Problem,
            ["note"] = row.Check.Note,
            ["pick"] = picks?.GetValueOrDefault(row.Actor.Id),
        })]);

    /// <summary>The options from the arguments: parts (names of <see cref="SceneParts"/>; default all but YourLook), replace, where (here or saved).</summary>
    private static SceneLoadOptions SceneLoadOptionsOf(JsonObject arguments)
    {
        var parts = SceneLoadOptions.Default.Parts;
        if (arguments["parts"] is JsonArray names)
        {
            parts = SceneParts.None;
            foreach (var name in names.Select(node => node?.GetValue<string>() ?? string.Empty))
                parts |= Enum.TryParse<SceneParts>(name, true, out var part) && Enum.IsDefined(part) && name.Length > 0 && char.IsLetter(name[0])
                    ? part
                    : throw new ArgumentException($"parts: unknown '{name}': {string.Join(", ", Enum.GetNames<SceneParts>().Where(n => n != nameof(SceneParts.None)))}.");
        }
        var replace = arguments["replace"] is JsonValue value && value.TryGetValue<bool>(out var replaces) && replaces;
        var whereSaved = (String(arguments, "where") ?? "here") switch
        {
            "here" => false,
            "saved" => true,
            var other => throw new ArgumentException($"where: unknown '{other}': here or saved."),
        };
        return new SceneLoadOptions(parts, replace, whereSaved);
    }

    /// <summary>The loader's state and report: stage, running, frames in the stage, the actors it loaded, done, left out, the stages with their frames, warning, problem.</summary>
    private static JsonObject SceneLoadNode(SceneLoader loader)
    {
        var report = loader.Report;
        return new JsonObject
        {
            ["stage"] = report.Stage.ToString(),
            ["running"] = loader.Running,
            ["stageFrames"] = loader.StageFrames,
            ["actors"] = new JsonArray([.. loader.Actors.Select(actor => (JsonNode)new JsonObject { ["index"] = actor.ObjectIndex, ["address"] = Hex(actor.Address) })]),
            ["stages"] = new JsonArray([.. report.Stages.Select(stage => (JsonNode)new JsonObject { ["stage"] = stage.Stage.ToString(), ["frames"] = stage.Frames })]),
            ["done"] = new JsonArray([.. report.Done.Select(item => (JsonNode)item)]),
            ["leftOut"] = new JsonArray([.. report.LeftOut.Select(item => (JsonNode)item)]),
            ["warning"] = report.Warning,
            ["problem"] = report.Problem,
        };
    }

    /// <summary>
    /// restore_check: a load under way stopped, what a scene load puts in read, the exit path of those parts run in GPose
    /// (<see cref="PoseSession.RestoreSceneParts"/>), frames waited (default 30), read again. Every count but the edits should be 0 after.
    /// </summary>
    private JsonNode SceneRestoreCheck(JsonObject arguments)
    {
        var frames = Math.Clamp(Int(arguments, "frames") ?? 30, 0, 300);
        var before = OnFramework(() =>
        {
            var read = SceneCounts();
            Loading().Loader.Stop("restore_check");
            session.RestoreSceneParts("restore_check");
            return read;
        });
        if (frames > 0)
            framework.DelayTicks(frames).GetAwaiter().GetResult();
        return OnFramework(() => (JsonNode)new JsonObject
        {
            ["message"] = $"Stopped any load, ran the scene parts' exit path, then waited {frames} frames.",
            ["before"] = before,
            ["after"] = SceneCounts(),
            ["loader"] = SceneLoadNode(Loading().Loader),
        });
    }

    /// <summary>What a scene load leaves in the session, counted. Framework thread.</summary>
    private JsonObject SceneCounts() => new()
    {
        ["spawns"] = session.Spawns.Count,
        ["props"] = session.Props.Count,
        ["lights"] = session.Lights.Count,
        ["cameras"] = session.Cameras.Cameras.Count(camera => camera.Kind != CameraKind.Default),
        ["modelTransforms"] = session.Transforms.Count,
        ["pluginRecords"] = session.Links.Records.Count,
        ["pendingRedraws"] = session.Links.PendingRedraws,
        ["lookBaselines"] = session.Appearances.Baseline.Count,
        ["held"] = session.Holds.Count,
        ["charasWaiting"] = session.Charas.Pending.Count,
        ["mcdfFolders"] = session.McdfFolders.Count,
        ["edits201"] = EditStore.ActorEdits(session.Edits.Snapshot, session.YourCopy.Index).Length,
    };

    /// <summary>Watches the saved actors' partials, waits for their copies (at most <see cref="SceneSaver.CaptureFrames"/> frames), captures, and takes its watches off.</summary>
    private SceneCaptured SceneCaptureNow()
    {
        var saver = OnFramework(() => window.Scene) ?? throw new ArgumentException("The posing core hasn't started.");
        var keys = new HashSet<PartialKey>();
        try
        {
            OnFramework(() =>
            {
                if (saver.Refusal is { } refused)
                    throw new ArgumentException(refused);
                saver.Watch(keys);
                return 0;
            });
            for (var frame = 0; frame < SceneSaver.CaptureFrames; frame++)
            {
                framework.DelayTicks(1).GetAwaiter().GetResult();
                if (OnFramework(() =>
                    {
                        saver.Watch(keys);
                        return saver.CopiesReady();
                    }))
                    break;
            }
            return OnFramework(saver.Capture);
        }
        finally
        {
            OnFramework(() =>
            {
                saver.Unwatch(keys);
                return 0;
            });
        }
    }

    /// <summary>The capture as the tool replies it: captured, problem, summary, the counts, the left-out list and the JSON's size.</summary>
    private static JsonObject SceneNode(SceneCaptured captured, int? bytes)
    {
        var scene = captured.Scene;
        return new JsonObject
        {
            ["captured"] = scene != null,
            ["problem"] = captured.Problem,
            ["summary"] = captured.Summary,
            ["territory"] = scene?.Territory,
            ["map"] = scene?.Map,
            ["actors"] = scene == null ? null : new JsonArray([.. scene.Actors.Select(actor => (JsonNode)new JsonObject
            {
                ["name"] = actor.Name,
                ["you"] = actor.You,
                ["spot"] = new JsonArray(actor.Spot.X, actor.Spot.Y, actor.Spot.Z),
                ["yaw"] = actor.Yaw,
                ["model"] = actor.Model != null,
                ["pose"] = actor.Pose?.Bones.Count,
                ["look"] = actor.Look != null,
                ["hidden"] = actor.Hidden,
                ["links"] = actor.Links is not { } links ? null : new JsonObject
                {
                    ["collection"] = links.Collection?.Name,
                    ["design"] = links.Design?.Name,
                    ["profile"] = links.Profile?.Name,
                    ["glamourer"] = links.Glamourer != null,
                    ["mcdf"] = links.Mcdf is { } mcdf ? $"{mcdf.Name} ({mcdf.Size} bytes)" : null,
                },
            })]),
            ["props"] = scene?.Props.Count,
            ["lights"] = scene?.Lights.Count,
            ["cameras"] = scene?.Cameras.Count,
            ["environment"] = scene?.Environment != null,
            ["leftOut"] = new JsonArray([.. captured.LeftOut.Select(item => (JsonNode)item)]),
            ["bytes"] = bytes,
        };
    }
}
