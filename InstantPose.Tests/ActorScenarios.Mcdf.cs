using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// P7.9, an MCDF file on our spawn (<see cref="ActorSpawns.ApplyMcdf"/>) over the spawns' fakes and a fake Penumbra temporary API: the calls in
/// order; the temporary collection and the folder removed once, first in the undo, on each exit (a delete, GPose's end, the step outside
/// GPose, the spawn gone by itself, the unload's delete all); every refusal before any call with the folder deleted; a failure after the
/// collection was made removing it at once; a second file replacing the first; a file without a profile leaving the spawn's.
/// </summary>
internal static partial class ActorScenarios
{
    private static void RunMcdf()
    {
        Scenarios.Run(McdfApplied);
        Scenarios.Run(McdfEveryExit);
        Scenarios.Run(McdfRefused);
        Scenarios.Run(McdfFailures);
        Scenarios.Run(McdfReplaced);
        Scenarios.Run(McdfWithoutProfile);
        Scenarios.Run(McdfAfterPicks);
    }

    /// <summary>Penumbra's temporary collections: made as c1, c2...; every call logged with the collection's label.</summary>
    private sealed class FakeTemporaries(List<string> order) : ISpawnTemporaryCollections
    {
        public readonly List<string> Calls = [];
        public readonly List<Guid> Made = [];
        public bool Available { get; set; } = true;
        public bool CreateFails, ModFails, AssignFails;

        public (AssignOutcome Outcome, Guid? Collection) CreateTemporary(string name)
        {
            Add($"temp create {name}");
            if (CreateFails)
                return (new AssignOutcome(AssignStatus.Failed, 99), null);
            Made.Add(Guid.NewGuid());
            return (new AssignOutcome(AssignStatus.Applied), Made[^1]);
        }

        public AssignOutcome AddTemporaryMod(Guid collection, string tag, IReadOnlyDictionary<string, string> paths, string manipulations, int priority)
        {
            Add($"temp mod {Label(collection)} {tag} {paths.Count} {manipulations} {priority}");
            return ModFails ? new AssignOutcome(AssignStatus.Failed, 12) : new AssignOutcome(AssignStatus.Applied);
        }

        public AssignOutcome AssignTemporary(Guid collection, int objectIndex)
        {
            Add($"temp assign {Label(collection)} {objectIndex}");
            return AssignFails ? new AssignOutcome(AssignStatus.Failed, 13) : new AssignOutcome(AssignStatus.Applied);
        }

        public AssignOutcome DeleteTemporary(Guid collection)
        {
            Add($"temp delete {Label(collection)}");
            return new AssignOutcome(AssignStatus.Applied);
        }

        private string Label(Guid collection) => $"c{Made.IndexOf(collection) + 1}";

        private void Add(string call)
        {
            Calls.Add(call);
            order.Add(call);
        }
    }

    private static FakeTemporaries temporaries = new([]);
    private static McdfFolders mcdfFolders = null!;

    private static (ActorSpawns Spawns, FakeGame Game, FakeCollections Collections, List<string> Warnings) MakeMcdf()
    {
        order = [];
        var game = new FakeGame(order);
        var collections = new FakeCollections(order);
        collections.Assigned[201] = new CollectionInfo(false, Users, "Users");
        var warnings = new List<string>();
        store = new SpawnAssignments(null);
        looks = new FakeLooks(order);
        profiles = new FakeProfiles(order);
        temporaries = new FakeTemporaries(order);
        var root = Path.Combine(Path.GetTempPath(), "InstantPose.Tests", Guid.NewGuid().ToString("N"), McdfFolders.LeafName);
        mcdfFolders = new McdfFolders(root);
        return (new ActorSpawns(game, collections, looks, profiles, store, warnings.Add, null, temporaries, mcdfFolders), game, collections, warnings);
    }

    /// <summary>A file read: its folder made under the test's root with one extracted file, a look, a profile and a meta string unless left out.</summary>
    private static McdfLoad McdfLoadOf(string glamourer = "GM", string? profile = "CP", string manipulations = "META")
    {
        var folder = mcdfFolders.Create();
        var file = Path.Combine(folder, "00000.tmp");
        File.WriteAllBytes(file, [1, 2, 3]);
        var header = new McdfHeader("test", glamourer, profile, manipulations, [new McdfEntry(["chara/a.tex"], 3, new string('A', 40))], []);
        return new McdfLoad("look.mcdf", header, folder, new Dictionary<string, string> { ["chara/a.tex"] = file });
    }

    /// <summary>The test's root and the folder made for it.</summary>
    private static void McdfCleanUp()
    {
        var parent = Path.GetDirectoryName(mcdfFolders.Root)!;
        if (Directory.Exists(parent))
            Directory.Delete(parent, true);
    }

    /// <summary>The collection made, its files, meta, the forced assignment, then Glamourer and Customize+, recorded on the spawn.</summary>
    static void McdfApplied()
    {
        var (spawns, game, _, _) = MakeMcdf();
        spawns.Clone(201, true, false);
        Settle(spawns);
        order.Clear();
        var load = McdfLoadOf();
        var (applied, problem) = spawns.ApplyMcdf(202, load);
        Assertions.Check(applied && problem == null && order.SequenceEqual([
                "temp create Pose One MCDF", "temp mod c1 InstantPose MCDF files 1  0", "temp mod c1 InstantPose MCDF meta 0 META 0", "temp assign c1 202",
                "glamourer apply 202 GM", "profile apply 202 CP"]),
            "mcdf: the collection, its files, its meta, the forced assignment, then the look and the profile" + Detail(order));
        Assertions.Check(spawns.Views[0] is { Mcdf: { Source: "look.mcdf" } on, Glamourer: true, CustomizePlus: true, Settled: false } && on.Collection == temporaries.Made[0] &&
                         on.Folder == load.Folder && Directory.Exists(load.Folder),
            "mcdf: kept on the spawn with its folder; the offset clear waits for the look's redraw");
        var cleared = game.Calls.Count(call => call == "clear offset 202");
        Settle(spawns);
        Assertions.Check(game.Calls.Count(call => call == "clear offset 202") == cleared + 1 && spawns.Views[0].Settled, "mcdf: then the offset is cleared again");
        Assertions.Check(!temporaries.Calls.Any(call => call.StartsWith("temp delete", StringComparison.Ordinal)), "mcdf: the collection is kept while the spawn lives");
        var full = Path.Combine(Path.GetTempPath(), "look.mcdf");
        spawns.ApplyMcdf(202, McdfLoadOf() with { FullPath = full });
        Assertions.Check(spawns.Views[0].Mcdf?.Source == full, "mcdf: a file read from disk is kept by its full path, so a scene capture can size it");
        McdfCleanUp();
    }

    /// <summary>Each exit removes the collection once, before the profile, the look, the assignment and the delete, and deletes the folder.</summary>
    static void McdfEveryExit()
    {
        foreach (var exit in new[] { "delete", "gpose end", "step outside gpose", "gone by itself", "unload" })
        {
            var (spawns, game, _, _) = MakeMcdf();
            spawns.Clone(201, true);
            Settle(spawns);
            var load = McdfLoadOf();
            spawns.ApplyMcdf(202, load);
            order.Clear();
            switch (exit)
            {
                case "delete":
                    spawns.Delete(202);
                    break;
                case "gpose end":
                case "unload":
                    spawns.DeleteAll();
                    break;
                case "step outside gpose":
                    game.InGPose = false;
                    spawns.Step();
                    break;
                case "gone by itself":
                    game.Slots.Remove(2);
                    spawns.Step();
                    break;
            }
            spawns.DeleteAll();
            spawns.Step();
            var deletes = order.Count(call => call == "temp delete c1");
            var first = order.IndexOf("temp delete c1");
            var later = order.Where(call => call.StartsWith("profile remove", StringComparison.Ordinal) || call.StartsWith("glamourer forget", StringComparison.Ordinal) ||
                                            call.StartsWith("assign 202", StringComparison.Ordinal) || call == "delete 202").Select(call => order.IndexOf(call)).ToList();
            Assertions.Check(deletes == 1 && first == 0 && later.All(index => index > first) && !Directory.Exists(load.Folder) && spawns.Count == 0,
                $"mcdf {exit}: the collection removed once, first, and its folder deleted" + Detail(order));
            if (exit == "gone by itself")
                Assertions.Check(!order.Contains("delete 202") && !order.Any(call => call.StartsWith("assign 202", StringComparison.Ordinal)),
                    "mcdf gone by itself: by id only, no call on the index");
            McdfCleanUp();
        }
    }

    /// <summary>Not ours, not drawn, tied to another object, no Penumbra, out of GPose: refused with no call, the folder deleted.</summary>
    static void McdfRefused()
    {
        var (spawns, game, collections, _) = MakeMcdf();
        var load = McdfLoadOf();
        Assertions.Check(spawns.ApplyMcdf(240, load) is { Applied: false, Problem: not null } && temporaries.Calls.Count == 0 && !Directory.Exists(load.Folder),
            "mcdf refused: another tool's actor, no call, the folder deleted");
        Assertions.Check(spawns.ApplyMcdf(201, McdfLoadOf()) is { Applied: false } && temporaries.Calls.Count == 0, "mcdf refused: your GPose character");
        spawns.Clone(201, true);
        Assertions.Check(spawns.ApplyMcdf(202, McdfLoadOf()) is { Applied: false } && temporaries.Calls.Count == 0, "mcdf refused: a spawn not drawn yet");
        Settle(spawns);
        looks.Calls.Clear();
        profiles.Calls.Clear();
        collections.Parents[202] = 0;
        Assertions.Check(spawns.ApplyMcdf(202, McdfLoadOf()) is { Applied: false } && temporaries.Calls.Count == 0, "mcdf refused: Penumbra ties it to another object");
        collections.Parents.Remove(202);
        temporaries.Available = false;
        Assertions.Check(spawns.ApplyMcdf(202, McdfLoadOf()) is { Applied: false } && temporaries.Calls.Count == 0, "mcdf refused: no Penumbra");
        temporaries.Available = true;
        game.InGPose = false;
        Assertions.Check(spawns.ApplyMcdf(202, McdfLoadOf()) is { Applied: false } && temporaries.Calls.Count == 0, "mcdf refused: out of GPose");
        Assertions.Check(looks.Calls.Count == 0 && profiles.Calls.Count == 0 && mcdfFolders.Count == 0, "mcdf refused: no Glamourer or Customize+ call, every folder deleted");
        var (bare, _, _, _) = Make();
        Assertions.Check(bare.ApplyMcdf(202, McdfLoadOf()) is { Applied: false, Problem: not null }, "mcdf refused: spawns without the temporary API");
        McdfCleanUp();
    }

    /// <summary>A collection Penumbra won't make leaves nothing; a mod or assignment refused removes the collection made at once.</summary>
    static void McdfFailures()
    {
        foreach (var failing in new[] { "create", "mod", "assign" })
        {
            var (spawns, _, _, _) = MakeMcdf();
            spawns.Clone(201, true);
            Settle(spawns);
            temporaries.CreateFails = failing == "create";
            temporaries.ModFails = failing == "mod";
            temporaries.AssignFails = failing == "assign";
            looks.Calls.Clear();
            var load = McdfLoadOf();
            var (applied, problem) = spawns.ApplyMcdf(202, load);
            var deletes = temporaries.Calls.Count(call => call.StartsWith("temp delete", StringComparison.Ordinal));
            Assertions.Check(!applied && problem != null && deletes == (failing == "create" ? 0 : 1) && !Directory.Exists(load.Folder) && spawns.Views[0].Mcdf == null &&
                             !looks.Calls.Any(call => call.StartsWith("glamourer apply", StringComparison.Ordinal)),
                $"mcdf {failing} refused: nothing left, no look applied ({problem})" + Detail(temporaries.Calls));
            spawns.Delete(202);
            Assertions.Check(temporaries.Calls.Count(call => call.StartsWith("temp delete", StringComparison.Ordinal)) == deletes, $"mcdf {failing} refused: the delete has nothing more to remove");
            McdfCleanUp();
        }
    }

    /// <summary>A second file: the first collection and folder go first, once; the second stays; the first profile is replaced.</summary>
    static void McdfReplaced()
    {
        var (spawns, _, _, _) = MakeMcdf();
        spawns.Clone(201, true);
        Settle(spawns);
        var first = McdfLoadOf();
        spawns.ApplyMcdf(202, first);
        var second = McdfLoadOf(profile: "CQ");
        order.Clear();
        spawns.ApplyMcdf(202, second);
        Assertions.Check(order.Take(2).SequenceEqual(["temp delete c1", "temp create Pose One MCDF"]) && !Directory.Exists(first.Folder) && Directory.Exists(second.Folder) &&
                         order.Contains("profile remove t1"),
            "mcdf replaced: the first collection and folder go before the second is made; its profile replaced" + Detail(order));
        spawns.Delete(202);
        Assertions.Check(temporaries.Calls.Count(call => call == "temp delete c1") == 1 && temporaries.Calls.Count(call => call == "temp delete c2") == 1 &&
                         !Directory.Exists(second.Folder),
            "mcdf replaced: each collection removed once" + Detail(temporaries.Calls));
        McdfCleanUp();
    }

    /// <summary>A file without a profile or meta string: no profile call, the spawn's copied profile stays; no meta mod.</summary>
    static void McdfWithoutProfile()
    {
        var (spawns, _, collections, _) = MakeMcdf();
        looks.States[201] = "G201";
        profiles.Active[0] = "P0";
        collections.Parents[201] = 0;
        spawns.Clone(201, true);
        Settle(spawns);
        order.Clear();
        spawns.ApplyMcdf(202, McdfLoadOf(profile: null, manipulations: ""));
        Assertions.Check(!order.Any(call => call.StartsWith("profile", StringComparison.Ordinal)) && !order.Any(call => call.Contains("MCDF meta")) &&
                         spawns.Views[0].CustomizePlus,
            "mcdf without a profile: the spawn's own profile stays, no meta mod" + Detail(order));
        McdfCleanUp();
    }

    /// <summary>
    /// A file over a picked design and profile: the look and profile before the picks are forgotten, so the next pick's way back is the file's.
    /// What the file didn't put on (no profile in it, a look refused) keeps the way back it had.
    /// </summary>
    static void McdfAfterPicks()
    {
        ActorSpawns Picked()
        {
            var (made, _, _, _) = MakeMcdf();
            looks.States[202] = "OLD";
            profiles.ById = "PX";
            made.Clone(201, true);
            Settle(made);
            Assertions.Require(made.SetDesign(202, DesignLink) == null && made.SetProfile(202, ProfileLink) == null, "mcdf after picks: a design and a profile picked");
            Settle(made);
            return made;
        }

        // An edit on the design; what it goes back to is of no matter here.
        static AppearanceBaseline Edited(ActorSpawns spawns)
        {
            spawns.Baselines = new AppearanceBaseline();
            spawns.Baselines.Touch(new LookActor(202, spawns.Views[0].Actor.Address), new LookRead(null!, null!, true, 0, 0), LookFields.ModelId, LookFields.None);
            return spawns.Baselines;
        }

        var spawns = Picked();
        var baselines = Edited(spawns);
        spawns.ApplyMcdf(202, McdfLoadOf());
        Settle(spawns);
        Assertions.Check(baselines.Find(202) == null, "mcdf after picks: a revert no longer goes back past the file's look");
        order.Clear();
        Assertions.Check(spawns.SetDesign(202, null) != null && spawns.SetProfile(202, null) != null && order.Count == 0,
            "mcdf after picks: back to before right after the file has nothing to go back to" + Detail(order));
        spawns.SetDesign(202, DesignLink);
        spawns.SetProfile(202, ProfileLink);
        Settle(spawns);
        order.Clear();
        Assertions.Check(spawns.SetDesign(202, null) == null && order.SequenceEqual(["glamourer apply 202 GM"]),
            "mcdf after picks: back to before on a design picked since gives the file's look" + Detail(order));
        Settle(spawns);
        order.Clear();
        Assertions.Check(spawns.SetProfile(202, null) == null && order.FirstOrDefault() == "profile apply 202 CP",
            "mcdf after picks: and the file's profile" + Detail(order));
        McdfCleanUp();

        spawns = Picked();
        baselines = Edited(spawns);
        looks.ApplyAnswer = new LinkOutcome(LinkStatus.Missing);
        spawns.ApplyMcdf(202, McdfLoadOf(profile: null));
        Assertions.Check(baselines.Find(202) != null, "mcdf look refused: the edits can still be reverted");
        looks.ApplyAnswer = new LinkOutcome(LinkStatus.Done);
        Settle(spawns);
        order.Clear();
        Assertions.Check(spawns.SetDesign(202, null) == null && order.SequenceEqual(["glamourer apply 202 OLD"]),
            "mcdf look refused: the design's way back stays" + Detail(order));
        Settle(spawns);
        Assertions.Check(spawns.SetProfile(202, null) == null, "mcdf without a profile: the profile's way back stays");
        McdfCleanUp();
    }
}
