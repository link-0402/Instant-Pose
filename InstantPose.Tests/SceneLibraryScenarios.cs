using System.Collections.Immutable;
using System.Numerics;
using System.Text;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;
using InstantPose.Windows;

namespace InstantPose.Tests;

/// <summary>
/// The scene library and the scene autosave (P8.5, p8-map decisions 6, 7 and 9): the scene library lists only <c>.ipscene</c> files, newest
/// first, through the pose library's listing; Save as checks a name as a pose's and asks before it writes over one; Save writes over the scene
/// opened or saved last, never an autosave's, keeping its picture; an autosave writes <c>scene.ipscene</c> beside its poses, none while a scene
/// loads, a scene that can't be written costing the poses nothing; the prune still deletes only autosave folders; "Load scene" only where an
/// autosave folder holds a scene; and no file name or content holds a game name.
/// </summary>
internal static class SceneLibraryScenarios
{
    public static void Run()
    {
        Scenarios.Run(LibraryListsScenesNewestFirst);
        Scenarios.Run(SaveAsNames);
        Scenarios.Run(SaveAndSaveAs);
        Scenarios.Run(AutoSaveNamesHoldNoGameName);
        Scenarios.Run(AutoSaveWritesTheScene);
        Scenarios.Run(AutoSaveSkipsTheSceneWhileLoading);
        Scenarios.Run(PruneKeepsToItsOwnFolders);
        Scenarios.Run(LoadSceneOnlyWhereOneIsSaved);
        Scenarios.Run(TestFolderBesideTheLibrary);
    }

    private const string GameName = "Aya Brea";

    /// <summary>A folder in the temp folder for one scenario, deleted after it.</summary>
    static void InTemp(Action<string> run)
    {
        var root = Path.Combine(Path.GetTempPath(), "InstantPoseScenes-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            run(root);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    static string Make(string root, string relative, string text = "{}")
    {
        var path = Path.GetFullPath(Path.Combine(root, relative));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    static void Dated(string path, int year)
    {
        var time = new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetCreationTimeUtc(path, time);
        File.SetLastWriteTimeUtc(path, time);
    }

    // A PNG's signature: what a scene's picture must start with.
    static readonly string Picture = Convert.ToBase64String([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3]);

    /// <summary>A scene of you alone, saved under the name a capture gives an actor without a rename.</summary>
    static SceneRecord Scene(string? image = null, float x = 0) =>
        new(new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc), 132, 2, new SceneOrigin(new Vector3(x, 0, 0), 0),
            [new SceneActor(Guid.NewGuid(), true, SceneNames.Saved(null, GameName, 1), Vector3.Zero, 0, null, null, null)], [], [], [], null, [], image);

    static PoseFile Pose => new("Instant", ImmutableDictionary<string, MotionTransform>.Empty.Add("j_kosi", MotionTransform.Identity));

    static SceneRecord? ReadScene(string path) => SceneRecords.Read(File.ReadAllBytes(path)).Scene;

    // ---- The library ----

    static void LibraryListsScenesNewestFirst() => InTemp(temp =>
    {
        var library = Path.Combine(temp, "Scenes");
        var old = Make(library, "Old.ipscene");
        var mid = Make(library, "Mid.ipscene");
        var made = Make(library, "New.ipscene");
        Make(library, "pose.pose");
        Make(library, "notes.txt");
        Make(library, "Sub/inner.ipscene");
        Dated(old, 2020);
        Dated(made, 2025);
        Dated(mid, 2022);
        var state = new PoseLibraryState([library], [], [], () => { }, Path.Combine(temp, "AutoSaves"), SceneRecords.Extension);
        var listed = PoseLibrary.Sorted(state.Listing(library, "", false)(CancellationToken.None), true);
        Assertions.Check(listed.Select(entry => entry.Name).SequenceEqual(["Sub", "New", "Mid", "Old"]) && listed[0].Folder,
            "scene library: a folder lists its folders, then only its .ipscene files, the newest first");
        var found = state.Listing(null, "i", false)(CancellationToken.None);
        Assertions.Check(found.Where(entry => !entry.Folder).Select(entry => entry.Name).Order().SequenceEqual(["inner", "Mid"]),
            "scene library: a search finds scenes in and below the folders, never a pose or another file");
        var poses = new PoseLibraryState([library], [], [], () => { }, Path.Combine(temp, "AutoSaves"));
        Assertions.Check(poses.Listing(library, "", false)(CancellationToken.None) is [{ Name: "Sub" }, { Name: "pose" }],
            "pose library: the same folder lists only its poses");
        Assertions.Check(PoseLibrary.EmbeddedImage(SceneRecords.Write(Scene(Picture), out _)!, "Image", SceneRecords.MaximumBytes) is { Length: 11 } &&
                         PoseLibrary.EmbeddedImage(SceneRecords.Write(Scene(), out _)!, "Image", SceneRecords.MaximumBytes) == null,
            "scene library: a scene's tile shows the picture the file holds, and none for a scene without");
    });

    static void SaveAsNames()
    {
        var folder = Path.Combine(Path.GetTempPath(), "Scenes");
        foreach (var bad in new[] { "", "   ", "a/b", "x:y", "CON", "Lights.", "a?b" })
            Assertions.Check(SceneLibrary.SaveAs(folder, bad, false, _ => false) is { Path: null, Problem: not null, Exists: false },
                $"save as: '{bad}' is refused as a pose name is");
        Assertions.Check(SceneLibrary.SaveAs(folder, "  Beach day ", false, _ => false) is { Problem: null, Exists: false } ok &&
                         ok.Path == Path.Combine(folder, "Beach day.ipscene"),
            "save as: a name goes in the folder shown, trimmed, as an .ipscene");
        Assertions.Check(SceneLibrary.SaveAs(folder, "Beach day", false, _ => true) is { Path: null, Problem: null, Exists: true },
            "save as: a name already there writes nothing and asks first");
        Assertions.Check(SceneLibrary.SaveAs(folder, "Beach day", true, _ => true) is { Path: not null, Problem: null },
            "save as: once asked, Replace writes over it");
    }

    static void SaveAndSaveAs() => InTemp(temp =>
    {
        var library = Path.Combine(temp, "Scenes");
        var autoSaves = Path.Combine(temp, "AutoSaves");
        Directory.CreateDirectory(library);
        var state = new PoseLibraryState([library], [], [], () => { }, autoSaves, SceneRecords.Extension);
        var target = new SceneTarget(state.ReadOnly);
        Assertions.Check(target.Current == null && target.SaveProblem == SceneTarget.NoTarget, "save: with no scene opened or saved, Save has nothing to write over");

        // Save as "First", with a picture: Save writes over it from then on.
        var first = SceneLibrary.SaveAs(library, "First", false, File.Exists).Path!;
        Assertions.Check(SceneFiles.Save(first, Scene(Picture), out _) == null, "save as: the scene is written");
        target.Set(first);
        Assertions.Check(target.Current == first && target.SaveProblem == null, "save: the scene saved last is the one Save writes over");

        // Save: over the current one, without a new picture, keeping the old one.
        Assertions.Check(SceneFiles.Save(target.Current!, Scene(SceneLibrary.KeptImage(target.Current!), 5), out _) == null &&
                         ReadScene(first) is { Origin.Position.X: 5, Image: var kept } && kept == Picture,
            "save: the scene is written over the current one, keeping its picture");
        Assertions.Check(SceneLibrary.KeptImage(Path.Combine(library, "gone.ipscene")) == null && SceneLibrary.KeptImage(Make(library, "junk.ipscene", "not json")) == null,
            "save: a file gone or not a scene keeps no picture");

        // Save as "Second": a new file, the first left as it was, and Save now writes over the second.
        var second = SceneLibrary.SaveAs(library, "Second", false, File.Exists).Path!;
        SceneFiles.Save(second, Scene(null, 7), out _);
        target.Set(second);
        Assertions.Check(ReadScene(first) is { Origin.Position.X: 5 } && ReadScene(second) is { Origin.Position.X: 7 } && target.Current == second,
            "save as: a new name writes a new file and leaves the old one; Save then writes over the new one");
        Assertions.Check(SceneLibrary.SaveAs(library, "first", false, File.Exists) is { Exists: true, Path: null },
            "save as: a name taken in any case asks before it writes over one");

        // A scene that came in only in part: the first Save says so instead of writing, the next goes on.
        target.Set(second, "Only part of it was loaded.");
        Assertions.Check(target.Current == second && target.Ask() == "Only part of it was loaded." && target.Ask() == null,
            "save: over a scene loaded in part, what would be lost is said once");
        target.Set(second, "Only part of it was loaded.");
        target.Set(second);
        Assertions.Check(target.Ask() == null, "save: once saved or loaded whole, nothing is asked");

        // A scene opened from an autosave: Save writes over nothing.
        var autoScene = Make(autoSaves, "2026-12-05-10-00-00/scene.ipscene");
        target.Set(autoScene);
        Assertions.Check(target.Current == null && target.SaveProblem != null, "save: an autosave's scene opened leaves Save with nothing to write over, never the autosave");
        target.Set(Path.Combine(library, ".", "Second.ipscene"));
        Assertions.Check(target.Current == second, "save: a scene opened from the library is the one Save writes over, by its full path");
    });

    // ---- The autosave ----

    static void AutoSaveNamesHoldNoGameName()
    {
        var games = new HashSet<string>([GameName, "Other Player"], StringComparer.OrdinalIgnoreCase);
        Assertions.Check(PoseAutoSaves.ActorName(null, GameName, 201, games) == "Actor 1" && PoseAutoSaves.ActorName("  ", GameName, 203, games) == "Actor 3",
            "autosave names: an actor without a rename is Actor N by its GPose index (201 is Actor 1)");
        Assertions.Check(PoseAutoSaves.ActorName("Hero", GameName, 202, games) == "Hero", "autosave names: a rename is kept");
        Assertions.Check(PoseAutoSaves.ActorName("aya brea", GameName, 201, games) == "Actor 1" && PoseAutoSaves.ActorName("Other Player", GameName, 204, games) == "Actor 4",
            "autosave names: a rename that is its own or another actor's game name counts as none");
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new[] { PoseAutoSaves.ActorName(null, GameName, 201, games), PoseAutoSaves.ActorName(null, "Other Player", 202, games) }
            .Select(name => PoseAutoSaves.FileName(name, used)).ToArray();
        Assertions.Check(names.SequenceEqual(["Actor 1", "Actor 2"]) && !names.Any(name => games.Any(game => name.Contains(game, StringComparison.OrdinalIgnoreCase))),
            "autosave names: no pose file is named for a game name");
    }

    static void AutoSaveWritesTheScene() => InTemp(root =>
    {
        var games = new HashSet<string>([GameName], StringComparer.OrdinalIgnoreCase);
        var name = PoseAutoSaves.FileName(PoseAutoSaves.ActorName(null, GameName, 201, games), new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        var folder = PoseAutoSaves.Write(root, new DateTime(2026, 12, 5, 10, 0, 0), [(name, Pose)], 5, LibraryScenarios.Delete, Scene(), out var problem);
        var scene = Path.Combine(folder, PoseAutoSaves.SceneFile);
        Assertions.Check(problem == null && File.Exists(scene) && ReadScene(scene) is { Actors: [{ You: true, Name: "Actor 1" }] } &&
                         File.Exists(Path.Combine(folder, "Actor 1.pose")),
            "autosave: the scene is written whole beside the poses as scene.ipscene");
        var everything = Directory.EnumerateFiles(folder).ToList();
        Assertions.Check(everything.All(path => !Path.GetFileName(path).Contains(GameName, StringComparison.OrdinalIgnoreCase) &&
                                                !Encoding.UTF8.GetString(File.ReadAllBytes(path)).Contains(GameName, StringComparison.OrdinalIgnoreCase)),
            "autosave: no file's name or content holds the game name");
        Assertions.Check(PoseAutoSaves.List(root) is [{ Scene: true, Poses: ["Actor 1.pose"] }], "autosave: the list says the folder holds a scene");

        var bad = Scene() with { Origin = new SceneOrigin(new Vector3(float.NaN, 0, 0), 0) };
        var second = PoseAutoSaves.Write(root, new DateTime(2026, 12, 5, 10, 1, 0), [(name, Pose)], 5, LibraryScenarios.Delete, bad, out var refused);
        Assertions.Check(refused != null && File.Exists(Path.Combine(second, "Actor 1.pose")) && !File.Exists(Path.Combine(second, PoseAutoSaves.SceneFile)) &&
                         Directory.EnumerateFiles(second, "*.tmp").Count() == 0,
            "autosave: a scene that can't be written costs the poses nothing and leaves no file half written");
        var third = PoseAutoSaves.Write(root, new DateTime(2026, 12, 5, 10, 2, 0), [(name, Pose)], 5, LibraryScenarios.Delete, null, out var none);
        Assertions.Check(none == null && !File.Exists(Path.Combine(third, PoseAutoSaves.SceneFile)) && PoseAutoSaves.List(root) is [{ Scene: false }, { Scene: false }, { Scene: true }],
            "autosave: without a scene (skipped) only the poses are written, and the list says so");
    });

    static void AutoSaveSkipsTheSceneWhileLoading()
    {
        Assertions.Check(PoseAutoSaves.SceneSkipped(true, null) is { } loading && loading.Contains("loading", StringComparison.Ordinal),
            "autosave: no scene is captured while a scene load runs (check 7)");
        Assertions.Check(PoseAutoSaves.SceneSkipped(true, "A gesture is open.") is { } both && both.Contains("loading", StringComparison.Ordinal),
            "autosave: a load under way is the reason, whatever else refuses");
        Assertions.Check(PoseAutoSaves.SceneSkipped(false, "Enter GPose to save a scene.") == "Enter GPose to save a scene.",
            "autosave: a refused capture skips the scene, with why");
        Assertions.Check(PoseAutoSaves.SceneSkipped(false, null) == null, "autosave: with no load and nothing refused, the scene is captured");
    }

    static void PruneKeepsToItsOwnFolders() => InTemp(root =>
    {
        var names = new[] { "2026-01-01-10-00-00", "2026-01-02-10-00-00", "2026-01-03-10-00-00", "My scenes", "2026-13-01-00-00-00" };
        foreach (var name in names)
        {
            Make(root, Path.Combine(name, "x.pose"));
            Make(root, Path.Combine(name, PoseAutoSaves.SceneFile));
        }
        var loose = Make(root, "scene.ipscene");
        PoseAutoSaves.Write(root, new DateTime(2026, 2, 1, 0, 0, 0), [("Actor 1", Pose)], 2, LibraryScenarios.Delete, Scene(), out _);
        var left = Directory.EnumerateDirectories(root).Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal).ToArray();
        Assertions.Check(left.SequenceEqual(["2026-01-03-10-00-00", "2026-02-01-00-00-00", "2026-13-01-00-00-00", "My scenes"]) && File.Exists(loose) &&
                         File.Exists(Path.Combine(root, "My scenes", PoseAutoSaves.SceneFile)),
            "autosave prune: only autosave folders past the newest N go, scenes and all; other folders and files, scenes included, stay");
    });

    static void LoadSceneOnlyWhereOneIsSaved() => InTemp(temp =>
    {
        var autoSaves = Path.Combine(temp, "AutoSaves");
        var library = Path.Combine(temp, "Library");
        var with = Path.GetDirectoryName(Make(autoSaves, "2026-12-05-10-00-00/scene.ipscene"))!;
        var without = Path.GetDirectoryName(Make(autoSaves, "2026-12-05-09-00-00/Actor 1.pose"))!;
        var named = Path.GetDirectoryName(Make(autoSaves, "Kept/scene.ipscene"))!;
        var user = Path.GetDirectoryName(Make(library, "2026-12-05-08-00-00/scene.ipscene"))!;
        Assertions.Check(PoseAutoSaves.ScenePath(with) == Path.Combine(with, PoseAutoSaves.SceneFile) && PoseAutoSaves.ScenePath(without) == null &&
                         PoseAutoSaves.ScenePath(named) == null,
            "load scene: an autosave folder holding scene.ipscene has its scene; one without, or a folder not named for its time, none");
        foreach (var extension in new[] { PoseLibrary.Extension, SceneRecords.Extension })
        {
            var state = new PoseLibraryState([library], [], [], () => { }, autoSaves, extension);
            var listed = state.Listing(autoSaves, "", false)(CancellationToken.None).ToDictionary(entry => entry.Name, entry => entry.Scene);
            Assertions.Check(listed["2026-12-05-10-00-00"] == Path.Combine(with, PoseAutoSaves.SceneFile) && listed["2026-12-05-09-00-00"] == null && listed["Kept"] == null,
                $"load scene ({extension}): the autosave list offers Load scene only on a folder holding a scene");
            var found = state.Listing(null, "2026", false)(CancellationToken.None);
            Assertions.Check(found.Single(entry => entry.Path == user).Scene == null && found.Single(entry => entry.Path == with).Scene != null,
                $"load scene ({extension}): a folder of the user's is never offered Load scene, even named like an autosave");
        }
    });

    static void TestFolderBesideTheLibrary() => InTemp(temp =>
    {
        var test = SceneLibrary.TestRoot(temp + Path.DirectorySeparatorChar);
        Assertions.Check(test == Path.Combine(temp, "SceneLibrary-Test") && !test.StartsWith(Path.Combine(temp, "AutoSaves"), StringComparison.OrdinalIgnoreCase),
            "scene library: the Bridge tool's test folder sits in the configuration folder, beside the autosaves, in no library of the user's");
    });
}
