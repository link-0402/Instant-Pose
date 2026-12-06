using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// Partner presets, ported from Instant Edit's <c>Tests/AnimationRegression/PartnerFixture.cs</c> (the player-name rule, a preset's name
/// problems, the store, and the spawn and despawn sequence) onto <see cref="ActorSpawns.SpawnPreset"/> and <see cref="PartnerPresetStore"/>,
/// with a fake rig that logs every game and plugin call to one list: the spawn's calls in order, the undo in reverse on every delete path,
/// name refusals, a missing design, profile or collection, the plugins missing, Penumbra treating the actor as you, a leftover assignment,
/// a clone of a preset spawn, a deleted preset's leftover taken by the next clone, the Bridge tool's unsaved copy never reaching the file,
/// a file that didn't read whole backed up before anything is written over it, and the import of Instant Edit's file.
/// </summary>
internal static class PresetScenarios
{
    public static void Run()
    {
        Scenarios.Run(Names);
        Scenarios.Run(Problems);
        Scenarios.Run(Store);
        Scenarios.Run(StoreReadsInstantEditFile);
        Scenarios.Run(UnsavedCopy);
        Scenarios.Run(RefusedOutsideGPose);
        Scenarios.Run(NameRefusals);
        Scenarios.Run(FullOrder);
        Scenarios.Run(UndoneInReverse);
        Scenarios.Run(ParentNotSelf);
        Scenarios.Run(RestoresPrevious);
        Scenarios.Run(LeftoverTakenOver);
        Scenarios.Run(LeftoverWithoutCollection);
        Scenarios.Run(CloneLeavesPresetNames);
        Scenarios.Run(LeftoverOfDeletedPreset);
        Scenarios.Run(ImportFromInstantEdit);
        Scenarios.Run(LinksMissing);
        Scenarios.Run(CollectionMissing);
        Scenarios.Run(PluginsMissing);
        Scenarios.Run(NoLinks);
        Scenarios.Run(AlreadySpawned);
        Scenarios.Run(NoSlot);
        Scenarios.Run(RenamedWhileSpawned);
        Scenarios.Run(LostActor);
        Scenarios.Run(ApplyThrowsOthersGoOn);
        Scenarios.Run(CloneOfPresetSpawn);
    }

    private static readonly Guid CollectionId = Guid.NewGuid(), DesignId = Guid.NewGuid(), ProfileId = Guid.NewGuid(), UsersId = Guid.NewGuid(),
        DefaultId = Guid.NewGuid(), OldId = Guid.NewGuid();

    /// <summary>A preset named Partner One with all three links: collection C "Duo", design D "Partner", profile P "Tall".</summary>
    private static PartnerPreset FirstPreset() => new(Guid.NewGuid(), "Partner One", new PartnerLink(CollectionId, "Duo"), new PartnerLink(DesignId, "Partner"),
        new PartnerLink(ProfileId, "Tall"));

    /// <summary>How the calls name an id: C, D, P, X (the user's collection), Default, Old (a leftover), or none.</summary>
    private static string Label(Guid? id) =>
        id == null ? "none" : id == CollectionId ? "C" : id == DesignId ? "D" : id == ProfileId ? "P" : id == UsersId ? "X" : id == DefaultId ? "Default" :
        id == OldId ? "Old" : id.Value.ToString();

    // The calls a spawn of FirstPreset makes before its first frame, and those its draw and look make.
    private static readonly string[] SpawnCalls = ["spawn 201 Partner One", "assign 202 C create=True delete=True", "glamourer forget Partner One", "profile clear 202", "profile read P"];
    private static readonly string[] UndoCalls = ["profile remove T1", "glamourer forget Partner One", "assign 202 none create=False delete=True", "delete 202"];

    private static void Names()
    {
        var good = new[] { "Partner One", "Xb Yq", "Partner One-two", "O'neil One", "Abcdefghij Klmnopqrst" };
        var bad = new[]
        {
            "Partner", "partner One", "XIVBridgeTest Partner", "A One", "Abcdefghijklmnop One", "Abcdefghijk Klmnopqrst",
            "Partner O--ne", "Partner O-'ne", "Partner  One", "Partner One Two", "Partner One-Two",
        };
        var wrong = good.Where(name => !PartnerNames.IsPlayerName(name)).Concat(bad.Where(PartnerNames.IsPlayerName)).ToArray();
        Assertions.Check(wrong.Length == 0, "preset names: player names are two capitalised parts of 2-15 letters, 21 characters at most" + Detail(wrong));
        Assertions.Check(PartnerNames.IsPoseName("Pose One") && PartnerNames.IsPoseName("pose ninetynine") && !PartnerNames.IsPoseName("Pose Onehundred") &&
                         !PartnerNames.IsPoseName("Partner One"),
            "preset names: Pose One to Pose Ninetynine are the new actors' and clones' names, case ignored");
    }

    private static void Problems()
    {
        var id = Guid.NewGuid();
        var other = new PartnerPreset(Guid.NewGuid(), "Partner One", null, null, null);
        Assertions.Check(PartnerNames.Problem("  Partner One ", [], id, "Player One") == null, "preset problem: a trimmed free player name has no problem");
        Assertions.Check(PartnerNames.Problem("player one", [], id, "Player One") == PartnerNames.Yours, "preset problem: your own name, case ignored, is refused");
        Assertions.Check(PartnerNames.Problem("partner one", [other], id, null) == PartnerNames.Taken, "preset problem: another preset's name, case ignored, is taken");
        Assertions.Check(PartnerNames.Problem("Partner One", [other], other.Id, null) == null, "preset problem: a preset keeps its own name");
        Assertions.Check(PartnerNames.Problem("Partner", [], id, null) == PartnerNames.FirstLast, "preset problem: one name asks for a first and last name");
        Assertions.Check(PartnerNames.Problem("Pose Twelve", [], id, null) == PartnerNames.Reserved, "preset problem: a new actor's or clone's name is kept for them");
        Assertions.Check(PartnerNames.Taken == "Name is taken" && PartnerNames.Yours == "Use a name other than your character's" &&
                         PartnerNames.FirstLast == "Use a first and last name",
            "preset problem: the messages read as Instant Edit's");
    }

    private static void Store()
    {
        var temp = Path.Combine(Path.GetTempPath(), "ip-presets-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var warnings = new List<string>();
            var file = Path.Combine(temp, PartnerPresetStore.FileName);
            var store = new PartnerPresetStore(temp, warnings.Add);
            Assertions.Check(store.Presets.Count == 0 && warnings.Count == 0 && !File.Exists(file), "store: a new store is empty and writes nothing");

            var preset = new PartnerPreset(Guid.NewGuid(), " Partner One ", new PartnerLink(Guid.NewGuid(), "Partner mods"),
                new PartnerLink(Guid.NewGuid(), "Summer look"), new PartnerLink(Guid.NewGuid(), "Tall"));
            var saved = store.Save(preset, "Player One", out var error);
            var kept = preset with { Name = "Partner One" };
            Assertions.Check(saved && error == null && store.Presets.SequenceEqual([kept]) && new PartnerPresetStore(temp, warnings.Add).Presets.SequenceEqual([kept]) &&
                             warnings.Count == 0,
                "store: a saved preset with all three links is trimmed and read back equal by a new store");
            Assertions.Check(Directory.GetFiles(temp).SequenceEqual([file]), "store: written atomically, no temporary file left");

            var renamed = kept with { Name = "Partner Two" };
            Assertions.Check(store.Save(renamed, null, out _) && store.Presets.SequenceEqual([renamed]) && new PartnerPresetStore(temp, warnings.Add).Presets.SequenceEqual([renamed]),
                "store: saving the same Id with a new name replaces it");
            Assertions.Check(!store.Save(renamed with { Name = "Partner" }, null, out var refused) && refused == PartnerNames.FirstLast && store.Presets.SequenceEqual([renamed]),
                "store: a name that isn't a player name is refused and nothing changes");
            Assertions.Check(!store.Save(new PartnerPreset(Guid.NewGuid(), "partner two", null, null, null), null, out var taken) && taken == PartnerNames.Taken,
                "store: another preset's name is refused");
            Assertions.Check(!store.Save(new PartnerPreset(Guid.NewGuid(), "Player One", null, null, null), "Player One", out var yours) && yours == PartnerNames.Yours,
                "store: your own name is refused");

            Assertions.Check(store.Delete(renamed.Id) && !store.Delete(renamed.Id) && store.Presets.Count == 0 && new PartnerPresetStore(temp, warnings.Add).Presets.Count == 0,
                "store: delete removes the preset from memory and the file, and again does nothing");

            var goodId = Guid.NewGuid();
            File.WriteAllText(file, $$"""{ "Version": 1, "Presets": [ { "Id": "{{goodId}}", "Name": "Partner One", "Collection": null, "Design": null, "Profile": null }, { "Name": "Partner Two" }, { "Id": "{{Guid.NewGuid()}}", "Name": "Pose One" } ] }""");
            warnings.Clear();
            var partial = new PartnerPresetStore(temp, warnings.Add);
            Assertions.Check(partial.Presets.Count == 1 && partial.Presets[0].Id == goodId && warnings.Count == 1 && File.Exists(file + ".bak"),
                "store load: an entry without an Id, and one with a clone's name, are skipped with one warning and the file is kept as .bak");

            var firstBackup = File.ReadAllText(file + ".bak");
            File.WriteAllText(file, "not json");
            warnings.Clear();
            var broken = new PartnerPresetStore(temp, warnings.Add);
            Assertions.Check(broken.Presets.Count == 0 && broken.Problem?.EndsWith($"backed up as {PartnerPresetStore.FileName}.1.bak.") == true && warnings.Count == 1 &&
                             File.ReadAllText(file + ".1.bak") == "not json" && File.ReadAllText(file + ".bak") == firstBackup,
                "store load: a file that isn't JSON loads empty, tells the panel and is kept as .1.bak, the older .bak left as it was" + $" ({broken.Problem})");
            var again = new PartnerPresetStore(temp);
            Assertions.Check(again.Problem?.EndsWith(".1.bak.") == true && !File.Exists(file + ".2.bak"),
                "store load: the same file read again at the next load keeps its one backup");

            // Held open by something else: neither read nor backed up, so nothing is written over it until a backup succeeds.
            File.WriteAllText(file, "locked json");
            PartnerPresetStore locked;
            bool savedWhileLocked;
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                locked = new PartnerPresetStore(temp, warnings.Add);
                savedWhileLocked = locked.Save(new PartnerPreset(Guid.NewGuid(), "Partner One", null, null, null), null, out _);
            }
            Assertions.Check(savedWhileLocked && locked.Presets.Count == 1 && locked.Problem?.Contains("backed up") == true && File.ReadAllText(file) == "locked json" &&
                             !File.Exists(file + ".2.bak"),
                "store load: a file that couldn't be read or backed up is left alone; the save stays in memory and the panel is told" +
                $" ({locked.Problem})");
            Assertions.Check(locked.Save(new PartnerPreset(Guid.NewGuid(), "Partner Two", null, null, null), null, out _) && locked.Problem == null &&
                             File.ReadAllText(file + ".2.bak") == "locked json" && new PartnerPresetStore(temp).Presets.Count == 2,
                "store load: once the file is free the next save backs it up as .2.bak, then writes both presets");

            var memory = new PartnerPresetStore(null);
            Assertions.Check(memory.Save(new PartnerPreset(Guid.NewGuid(), "Partner One", null, null, null), null, out _) && memory.Presets.Count == 1,
                "store memory: without a folder presets are kept in memory");
        }
        finally { Directory.Delete(temp, true); }
    }

    /// <summary>Instant Edit's own partner-presets.json, with its owned assignments, reads as it is: the import the step's report weighs.</summary>
    private static void StoreReadsInstantEditFile()
    {
        var temp = Path.Combine(Path.GetTempPath(), "ip-presets-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var id = Guid.NewGuid();
            var link = Guid.NewGuid();
            File.WriteAllText(Path.Combine(temp, PartnerPresetStore.FileName),
                $$"""{"Version":1,"Presets":[{"Id":"{{id}}","Name":"Aria Moon","Collection":{"Id":"{{link}}","Name":"Duo"},"Design":null,"Profile":null}],"OwnedAssignments":["Aria Moon"]}""");
            var warnings = new List<string>();
            var store = new PartnerPresetStore(temp, warnings.Add);
            Assertions.Check(store.Presets.SequenceEqual([new PartnerPreset(id, "Aria Moon", new PartnerLink(link, "Duo"), null, null)]) && warnings.Count == 0,
                "store: a file in Instant Edit's shape reads whole, its owned assignments ignored");
        }
        finally { Directory.Delete(temp, true); }
    }

    /// <summary>The Bridge tool's changes (persist false) go to a copy that never reaches the file and goes with DropUnsaved.</summary>
    private static void UnsavedCopy()
    {
        var temp = Path.Combine(Path.GetTempPath(), "ip-presets-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var file = Path.Combine(temp, PartnerPresetStore.FileName);
            var store = new PartnerPresetStore(temp);
            var users = new PartnerPreset(Guid.NewGuid(), "Aria Moon", null, null, null);
            store.Save(users, null, out _);
            var before = File.ReadAllBytes(file);
            var test = new PartnerPreset(Guid.NewGuid(), "Test Partner", null, null, null);
            var saved = store.Save(test, null, out _, persist: false);
            var deleted = store.Delete(users.Id, persist: false);
            Assertions.Check(saved && deleted && store.Unsaved && store.Presets.SequenceEqual([test]) && File.ReadAllBytes(file).SequenceEqual(before) &&
                             new PartnerPresetStore(temp).Presets.SequenceEqual([users]),
                "unsaved: a test's save and delete show at once and leave the file as the user's");
            Assertions.Check(!store.Save(new PartnerPreset(Guid.NewGuid(), "test partner", null, null, null), null, out var taken, persist: false) && taken == PartnerNames.Taken,
                "unsaved: names are checked against the copy shown");
            store.DropUnsaved();
            Assertions.Check(!store.Unsaved && store.Presets.SequenceEqual([users]), "unsaved: dropped, the saved presets are back");

            // The panel's editor while a test's copy shows: a save of the test's own preset is refused, and an edit starts from the saved preset.
            store.Save(test, null, out _, persist: false);
            var testLink = new PartnerLink(Guid.NewGuid(), "Test Design");
            store.Save(users with { Design = testLink }, null, out _, persist: false);
            Assertions.Check(!store.Save(test, null, out var refused) && refused == PartnerPresetStore.TestPreset && store.Unsaved && store.SavedPreset(test.Id) == null &&
                             File.ReadAllBytes(file).SequenceEqual(before),
                "unsaved: saving a preset only the test's copy has is refused, the copy kept and the file untouched");
            var edited = store.SavedPreset(users.Id)! with { Name = "Aria Sun" };
            var text = store.Save(edited, null, out _) ? File.ReadAllText(file) : string.Empty;
            Assertions.Check(!store.Unsaved && store.Presets.SequenceEqual([edited]) && edited.Design == null && text.Contains("Aria Sun") && !text.Contains("Test Partner") &&
                             !text.Contains(testLink.Id.ToString()) && !text.Contains("Test Design"),
                "unsaved: the editor's save starts from the saved preset, so the file holds neither the test's preset nor its links");

            store.Save(test, null, out _, persist: false);
            var second = new PartnerPreset(Guid.NewGuid(), "Bea Moon", null, null, null);
            store.Save(second, null, out _);
            Assertions.Check(!store.Unsaved && store.Presets.SequenceEqual([edited, second]) && new PartnerPresetStore(temp).Presets.SequenceEqual([edited, second]),
                "unsaved: a saved change drops the copy first, so a test's preset is never written");
        }
        finally { Directory.Delete(temp, true); }
    }

    private static void RefusedOutsideGPose()
    {
        var rig = new Rig();
        rig.Game.InGPose = false;
        var (spawned, problem) = rig.Spawns.SpawnPreset(FirstPreset());
        Assertions.Check(spawned == null && problem == ActorSpawns.NotInGPose && rig.Calls.Count == 0, "spawn: out of GPose it is refused and nothing is called" + rig.Log);
    }

    private static void NameRefusals()
    {
        foreach (var (name, why, expected) in new[]
                 {
                     ("Player One", "your own character's name", PartnerNames.Yours),
                     ("Partner", "a name that isn't a player's", PartnerNames.FirstLast),
                     ("Pose One", "a clone's name", PartnerNames.Reserved),
                     ("Brio One", "a tracked actor's name", PartnerNames.Taken),
                 })
        {
            var rig = new Rig();
            var (spawned, problem) = rig.Spawns.SpawnPreset(FirstPreset() with { Name = name });
            Assertions.Check(spawned == null && problem == expected && rig.Calls.Count == 0 && rig.Spawns.Count == 0,
                $"spawn names: {why} is refused before any actor is made" + rig.Log);
        }
        var guarded = new Rig();
        guarded.Game.GuardProblem = "not found";
        Assertions.Check(guarded.Spawns.SpawnPreset(FirstPreset()).Problem?.Contains("a safety check didn't load") == true && guarded.Calls.Count == 0,
            "spawn: refused without the HeightScaleUpdate guard");
    }

    private static void FullOrder()
    {
        var rig = new Rig();
        var preset = FirstPreset();
        var (spawned, problem) = rig.Spawns.SpawnPreset(preset);
        Assertions.Check(problem == null && spawned is { Name: "Partner One", Collection: "Duo", Stage: SpawnStage.Waiting, Actor.ObjectIndex: 202 } &&
                         spawned.Preset == preset.Id && rig.Calls.SequenceEqual(SpawnCalls),
            "spawn: a copy of 201 named after the preset, the preset's collection set, then its name's Glamourer state and temporary profile cleared and the profile read by id" + rig.Log);
        Assertions.Check(rig.Store.Owned("Partner One") == (CollectionId, null), "spawn: the assignment is recorded as ours, with none before it");
        rig.Steps(ActorSpawns.CollectionFrames);
        Assertions.Check(!rig.Calls.Contains("draw 202"), "spawn: two frames pass without a draw while Penumbra builds the collection");
        rig.Steps(1);
        Assertions.Check(rig.Calls[^1] == "draw 202", "spawn: the third frame draws it");
        rig.Steps(1);
        Assertions.Check(rig.Calls.Skip(SpawnCalls.Length + 1).SequenceEqual(["glamourer design 202 D", "profile apply 202 JP"]) &&
                         rig.Spawns.Views[0] is { Stage: SpawnStage.Ready, Glamourer: true, CustomizePlus: true, Notes.Count: 0 },
            "spawn: drawn, the design then the profile go on" + rig.Log);
        rig.Steps(ActorSpawns.RedrawFrames + 2);
        Assertions.Check(rig.Calls.Count(call => call == "clear offset 202") == 1 && rig.Spawns.Views[0].Settled && rig.Warnings.Count == 0,
            "spawn: the draw offset is cleared once after the design's redraw wait, and it settles");
        Assertions.Check(rig.Spawns.PresetSpawn(preset.Id)?.Actor.ObjectIndex == 202 && rig.Spawns.PresetSpawn(Guid.NewGuid()) == null,
            "spawn: the preset's spawn is found by the preset");
    }

    private static void UndoneInReverse()
    {
        foreach (var (path, delete) in new (string, Action<Rig>)[]
                 {
                     ("delete", rig => rig.Spawns.Delete(202)),
                     // Also GPose's end and the unload (PoseSession), which call this.
                     ("delete all", rig => rig.Spawns.DeleteAll()),
                     ("sweep", rig => { rig.Game.InGPose = false; rig.Spawns.Step(); }),
                 })
        {
            var rig = new Rig();
            var preset = FirstPreset();
            rig.SpawnReady(preset);
            var before = rig.Calls.Count;
            delete(rig);
            var undone = rig.Since(before);
            Assertions.Check(undone.SequenceEqual(UndoCalls) && rig.Spawns.Count == 0 && rig.Store.Names.Count == 0 && rig.Spawns.PresetSpawn(preset.Id) == null &&
                             rig.Warnings.Count == 0,
                $"undo, {path}: the temporary profile, the Glamourer state of its name, its assignment, then the actor" + Detail(undone));
        }
    }

    private static void ParentNotSelf()
    {
        foreach (var (parent, why) in new[] { (201, "parents it to you"), (int.MinValue, "can't say whose it is") })
        {
            var rig = new Rig();
            rig.Collections.Parent = parent;
            var (spawned, problem) = rig.Spawns.SpawnPreset(FirstPreset());
            Assertions.Check(spawned == null && problem == ActorSpawns.TreatedAsYou && rig.Calls.SequenceEqual(["spawn 201 Partner One", "delete 202"]) &&
                             rig.Spawns.Count == 0 && rig.Store.Names.Count == 0 && !rig.Game.Live,
                $"spawn: an actor Penumbra {why} is deleted before any assignment, Glamourer or Customize+ call" + rig.Log);
        }
    }

    private static void RestoresPrevious()
    {
        foreach (var (user, label) in new[] { (UsersId, "X"), (Guid.Empty, Label(Guid.Empty)) })
        {
            var rig = new Rig();
            rig.Collections.Assigned[202] = new CollectionInfo(true, user, "Mine");
            rig.SpawnReady(FirstPreset());
            var ownedWhileSpawned = rig.Store.Owned("Partner One");
            var before = rig.Calls.Count;
            rig.Spawns.Delete(202);
            Assertions.Check(rig.Since(before)[2] == $"assign 202 {label} create=False delete=False" && ownedWhileSpawned == (CollectionId, user) && rig.Store.Names.Count == 0,
                $"undo: the user's own assignment ({label}) is put back and the name forgotten" + rig.Log);
        }
    }

    private static void LeftoverTakenOver()
    {
        var rig = new Rig();
        // An earlier spawn of the preset, gone by itself, left C on the name over the user's Old.
        rig.Store.Own("Partner One", CollectionId, OldId);
        rig.Collections.Assigned[202] = new CollectionInfo(true, CollectionId, "Duo");
        var (spawned, _) = rig.Spawns.SpawnPreset(FirstPreset());
        Assertions.Check(!rig.Calls.Any(call => call.StartsWith("assign")) && spawned!.Notes.Any(note => note.Contains("Reused the collection assignment")),
            "leftover: the preset's next spawn takes its own assignment over with no call" + rig.Log);
        rig.Spawns.Delete(202);
        Assertions.Check(rig.Calls.Contains("assign 202 Old create=False delete=False") && rig.Store.Names.Count == 0,
            "leftover: its delete puts back what the name had before ours" + rig.Log);
    }

    private static void LeftoverWithoutCollection()
    {
        var rig = new Rig();
        rig.Store.Own("Partner One", CollectionId, null);
        rig.Collections.Assigned[202] = new CollectionInfo(true, CollectionId, "Duo");
        var (spawned, _) = rig.Spawns.SpawnPreset(FirstPreset() with { Collection = null });
        Assertions.Check(rig.Calls[1] == "assign 202 none create=False delete=True" && rig.Store.Names.Count == 0 && spawned!.Collection == "Default",
            "leftover: a preset with no collection takes back the one of ours left on its name at once" + rig.Log);
        rig.Steps(ActorSpawns.CollectionFrames);
        Assertions.Check(!rig.Calls.Contains("draw 202"), "leftover: and waits for Penumbra before the draw");
        var before = rig.Calls.Count;
        rig.Steps(2);
        rig.Spawns.Delete(202);
        Assertions.Check(!rig.Since(before).Any(call => call.StartsWith("assign")), "leftover: its delete has no assignment to put back" + rig.Log);
    }

    private static void CloneLeavesPresetNames()
    {
        var rig = new Rig();
        rig.PresetNames.Add("partner one");
        rig.Store.Own("Partner One", CollectionId, null);
        var (clone, _) = rig.Spawns.Clone(201, false, false);
        Assertions.Check(clone?.Name == "Pose One" && rig.Store.Owned("Partner One") != null,
            "names: a clone never takes a name left behind that a preset has, case ignored; it waits for that preset's next spawn");

        var both = new Rig();
        both.Store.Own("Partner One", CollectionId, null);
        both.Store.Own("Pose Three", CollectionId, null);
        var (first, _) = both.Spawns.Clone(201, false, false);
        Assertions.Check(first?.Name == "Pose Three", "names: a Pose name left behind is taken before a deleted preset's");
    }

    /// <summary>A preset spawn lost, then its preset deleted: no preset spawn would clear what it left, so the next clone takes its name.</summary>
    private static void LeftoverOfDeletedPreset()
    {
        var rig = new Rig();
        rig.Collections.Assigned[202] = new CollectionInfo(true, OldId, "Old");
        var preset = FirstPreset();
        rig.PresetNames.Add(preset.Name);
        rig.SpawnReady(preset);
        rig.Game.Slots.Remove(2);
        rig.Spawns.Step();
        rig.PresetNames.Remove(preset.Name);
        var (clone, _) = rig.Spawns.Clone(201, false, false);
        Assertions.Check(clone is { Name: "Partner One", Collection: "X" } && clone.Notes.Any(note => note.Contains("Reused the collection assignment")) &&
                         rig.Store.Owned("Partner One") == (UsersId, OldId),
            "leftover: the next clone takes a deleted preset's name and its assignment over, keeping what the name had before" + rig.Log);
        rig.Steps(6 + ActorSpawns.RedrawFrames);
        var before = rig.Calls.Count;
        rig.Spawns.Delete(202);
        Assertions.Check(rig.Since(before).Contains("assign 202 Old create=False delete=False") && rig.Store.Names.Count == 0,
            "leftover: the clone's delete puts back what the name had before the preset's spawn" + rig.Log);
    }

    /// <summary>Import from Instant Edit: its file read, never written; presets whose Id or name is used here, or whose name breaks the rules, left out with why.</summary>
    private static void ImportFromInstantEdit()
    {
        var temp = Path.Combine(Path.GetTempPath(), "ip-presets-" + Guid.NewGuid().ToString("N"));
        var config = Path.Combine(temp, "InstantPose");
        var ieFile = Path.Combine(temp, PartnerPresetStore.InstantEditFolder, PartnerPresetStore.InstantEditFile);
        Directory.CreateDirectory(config);
        Directory.CreateDirectory(Path.GetDirectoryName(ieFile)!);
        try
        {
            var store = new PartnerPresetStore(config);
            Assertions.Check(store.InstantEditPath == ieFile, "import: Instant Edit's file is found in its config folder beside the plugin's");
            var none = store.Import(ieFile, "Player One");
            Assertions.Check(none is { Imported: 0, Skipped.Count: 0, Problem: "No Instant Edit presets file found." }, "import: without Instant Edit's file, nothing to import");

            var aria = new PartnerPreset(Guid.NewGuid(), "Aria Moon", null, null, null);
            store.Save(aria, null, out _);
            store.Save(new PartnerPreset(Guid.NewGuid(), "Test Partner", null, null, null), null, out _, persist: false);
            var bea = new PartnerPreset(Guid.NewGuid(), "Bea Moon", new PartnerLink(Guid.NewGuid(), "Duo"), null, null);
            var cid = new PartnerPreset(Guid.NewGuid(), "Cid Moon", null, null, null);
            string Entry(Guid id, string name) => $$"""{"Id":"{{id}}","Name":"{{name}}","Collection":null,"Design":null,"Profile":null}""";
            var entries = new[]
            {
                Entry(aria.Id, "Other Name"), Entry(Guid.NewGuid(), "aria moon"), Entry(Guid.NewGuid(), "Player One"), Entry(Guid.NewGuid(), "Pose Two"),
                Entry(Guid.NewGuid(), "Partner"), """{"Name":"Broken"}""",
                $$"""{"Id":"{{bea.Id}}","Name":" Bea Moon ","Collection":{"Id":"{{bea.Collection!.Id}}","Name":"Duo"},"Design":null,"Profile":null}""",
                Entry(Guid.NewGuid(), "bea moon"), Entry(cid.Id, "Cid Moon"),
            };
            File.WriteAllText(ieFile, $$"""{"Version":1,"Presets":[{{string.Join(",", entries)}}],"OwnedAssignments":["Bea Moon"]}""");
            var ieBytes = File.ReadAllBytes(ieFile);
            var (count, skipped, problem) = store.Import(ieFile, "Player One");
            string[] why =
            [
                "A preset couldn't be read", "Other Name: already exists", $"aria moon: {PartnerNames.Taken}", $"Player One: {PartnerNames.Yours}",
                $"Pose Two: {PartnerNames.Reserved}", $"Partner: {PartnerNames.FirstLast}", $"bea moon: {PartnerNames.Taken}",
            ];
            var file = File.ReadAllText(Path.Combine(config, PartnerPresetStore.FileName));
            Assertions.Check(count == 2 && problem == null && skipped.SequenceEqual(why) && store.Presets.SequenceEqual([aria, bea, cid]) && !store.Unsaved &&
                             new PartnerPresetStore(config).Presets.SequenceEqual([aria, bea, cid]) && !file.Contains("Test Partner"),
                "import: the free presets are added, trimmed, and saved, a test's unsaved copy dropped, each other one left out with why" + Detail(skipped));
            Assertions.Check(File.ReadAllBytes(ieFile).SequenceEqual(ieBytes), "import: Instant Edit's file is never written");
            Assertions.Check(store.Import(ieFile, "Player One").Imported == 0, "import: again, everything is here already");

            File.WriteAllText(ieFile, "not json");
            Assertions.Check(store.Import(ieFile, null) is { Imported: 0, Problem: not null } && new PartnerPresetStore(config).Presets.Count == 3,
                "import: a file that isn't JSON imports nothing and says why");
        }
        finally { Directory.Delete(temp, true); }
    }

    private static void LinksMissing()
    {
        var rig = new Rig();
        rig.Looks.DesignAnswer = new LinkOutcome(LinkStatus.Missing);
        rig.Profiles.ReadAnswer = new LinkOutcome(LinkStatus.Missing);
        var preset = FirstPreset();
        rig.SpawnReady(preset);
        var view = rig.Spawns.Views[0];
        Assertions.Check(view is { Stage: SpawnStage.Ready, Glamourer: false, CustomizePlus: false, Collection: "Duo" } &&
                         view.Notes.SequenceEqual(["Profile \"Tall\" no longer exists.", "Design \"Partner\" no longer exists."]) &&
                         !rig.Calls.Any(call => call.StartsWith("profile apply")),
            "missing: a design or profile gone is a note, and the rest still applies" + Detail(view.Notes));
        var before = rig.Calls.Count;
        rig.Spawns.Delete(202);
        Assertions.Check(rig.Since(before).SequenceEqual(["assign 202 none create=False delete=True", "delete 202"]),
            "missing: only what applied is undone" + rig.Log);
    }

    private static void CollectionMissing()
    {
        var rig = new Rig();
        rig.Collections.Refuse = new AssignOutcome(AssignStatus.Missing);
        var (spawned, problem) = rig.Spawns.SpawnPreset(FirstPreset());
        Assertions.Check(problem == null && spawned!.Notes.Any(note => note.Contains("\"Duo\"") && note.Contains("no longer exists")) && rig.Store.Names.Count == 0 &&
                         spawned.Collection == "Default",
            "missing: a collection gone is a note, nothing is recorded as ours and the actor keeps its own" + Detail(spawned?.Notes ?? []));
        rig.Steps(1);
        Assertions.Check(rig.Calls.Contains("draw 202"), "missing: with nothing assigned it is drawn on the first frame");
        rig.Steps(2);
        var before = rig.Calls.Count;
        rig.Spawns.Delete(202);
        Assertions.Check(!rig.Since(before).Any(call => call.StartsWith("assign")), "missing: no assignment to put back" + rig.Log);
    }

    private static void PluginsMissing()
    {
        var rig = new Rig();
        rig.Collections.Available = false;
        rig.Looks.Available = false;
        rig.Profiles.Available = false;
        var (spawned, problem) = rig.Spawns.SpawnPreset(FirstPreset());
        Assertions.Check(problem == null && spawned!.Notes.SequenceEqual([ActorSpawns.DefaultLook, ActorSpawns.NoDesign, ActorSpawns.NoProfile]),
            "plugins missing: it still spawns, with a note for each part it lacks" + Detail(spawned?.Notes ?? []));
        rig.Steps(4);
        rig.Spawns.Delete(202);
        Assertions.Check(rig.Calls.SequenceEqual(["spawn 201 Partner One", "draw 202", "clear offset 202", "delete 202"]) && rig.Warnings.Count == 3,
            "plugins missing: no plugin call at the spawn, the steps or the delete" + rig.Log);

        var bare = new Rig();
        bare.Looks.Available = false;
        bare.Profiles.Available = false;
        var (plain, _) = bare.Spawns.SpawnPreset(FirstPreset() with { Design = null, Profile = null });
        Assertions.Check(plain!.Notes.Count == 0, "plugins missing: a preset without a design or profile misses nothing");
    }

    private static void NoLinks()
    {
        var rig = new Rig();
        rig.SpawnReady(new PartnerPreset(Guid.NewGuid(), "Partner One", null, null, null));
        Assertions.Check(rig.Calls.SequenceEqual(["spawn 201 Partner One", "glamourer forget Partner One", "profile clear 202", "draw 202", "clear offset 202"]) &&
                         rig.Spawns.Views[0] is { Settled: true, Collection: "Default", Notes.Count: 0 },
            "no links: no assignment and nothing applied, only its name cleared" + rig.Log);
        var before = rig.Calls.Count;
        rig.Spawns.Delete(202);
        Assertions.Check(rig.Since(before).SequenceEqual(["delete 202"]), "no links: the delete only deletes" + rig.Log);
    }

    private static void AlreadySpawned()
    {
        var rig = new Rig();
        var preset = FirstPreset();
        rig.SpawnReady(preset);
        var before = rig.Calls.Count;
        var (again, problem) = rig.Spawns.SpawnPreset(preset);
        Assertions.Check(again == null && problem == ActorSpawns.AlreadySpawned && rig.Calls.Count == before && rig.Spawns.Count == 1,
            "spawn: a preset spawned already spawns nothing more" + rig.Log);
    }

    private static void NoSlot()
    {
        var rig = new Rig();
        rig.Game.SpawnProblem = "No free actor slots.";
        var (spawned, problem) = rig.Spawns.SpawnPreset(FirstPreset());
        Assertions.Check(spawned == null && problem == "No free actor slots." && rig.Calls.SequenceEqual(["spawn 201 Partner One"]) && rig.Spawns.Count == 0,
            "spawn: the game's own refusal comes back and nothing else is called" + rig.Log);
    }

    private static void RenamedWhileSpawned()
    {
        var rig = new Rig();
        var preset = FirstPreset();
        rig.SpawnReady(preset);
        // The preset renamed while spawned: its actor keeps the old name, which another preset can't take.
        var (other, taken) = rig.Spawns.SpawnPreset(FirstPreset());
        var renamed = rig.Spawns.SpawnPreset(preset with { Name = "Partner Renamed" });
        Assertions.Check(other == null && taken == PartnerNames.Taken && renamed.Problem == ActorSpawns.AlreadySpawned && rig.Spawns.Views[0].Name == "Partner One",
            "renamed: a name a spawn of ours still has is taken, and the renamed preset is still spawned");
        rig.Spawns.Delete(202);
        Assertions.Check(rig.Calls.Contains("glamourer forget Partner One") && rig.Store.Names.Count == 0,
            "renamed: the delete clears what the name it spawned with holds");
    }

    private static void LostActor()
    {
        var rig = new Rig();
        rig.SpawnReady(FirstPreset());
        rig.Game.Slots.Remove(2);
        var before = rig.Calls.Count;
        rig.Spawns.Step();
        Assertions.Check(rig.Since(before).SequenceEqual(["profile remove T1", "glamourer forget Partner One"]) && rig.Spawns.Count == 0 &&
                         rig.Store.Owned("Partner One") == (CollectionId, null),
            "lost: an actor gone by itself has its profile and state dropped with no call on its index, and the assignment stays ours" + rig.Log);
        var (again, _) = rig.Spawns.SpawnPreset(FirstPreset());
        Assertions.Check(again!.Notes.Any(note => note.Contains("Reused the collection assignment")) && !rig.Since(before).Any(call => call.StartsWith("assign")),
            "lost: the preset's next spawn takes the assignment over");
    }

    private static void ApplyThrowsOthersGoOn()
    {
        var rig = new Rig();
        rig.Spawns.SpawnPreset(FirstPreset());
        rig.Spawns.SpawnPreset(FirstPreset() with { Name = "Partner Two" });
        // The second, stepped first each frame, throws in its design: the first still gets ready.
        rig.Looks.ThrowOn = 203;
        rig.Steps(ActorSpawns.CollectionFrames + 2);
        var failed = rig.Spawns.Views.Single(view => view.Actor.ObjectIndex == 203);
        var other = rig.Spawns.Views.Single(view => view.Actor.ObjectIndex == 202);
        rig.Steps(2);
        Assertions.Check(failed is { Stage: SpawnStage.Ready, Glamourer: false } && failed.Notes.Any(note => note.Contains("Couldn't update the actor")) &&
                         other is { Stage: SpawnStage.Ready, Glamourer: true, CustomizePlus: true } && rig.Calls.Count(call => call == "glamourer design 203 D") == 1,
            "frame: a spawn whose design throws is Ready with a note, never retried, and the other still gets its look" + rig.Log);
    }

    private static void CloneOfPresetSpawn()
    {
        var rig = new Rig();
        rig.SpawnReady(FirstPreset());
        rig.Collections.Assigned[202] = new CollectionInfo(true, CollectionId, "Duo");
        var before = rig.Calls.Count;
        var (clone, _) = rig.Spawns.Clone(202, false, false);
        rig.Steps(4);
        Assertions.Check(clone is { Name: "Pose One", Collection: "Duo", Preset: null } && rig.Since(before).Contains("profile apply 203 JP"),
            "clone: a clone of a preset spawn takes its collection and the preset's profile, and is a clone, not the preset's" + rig.Log);
    }

    private static string Detail(IEnumerable<string> calls) => $" ({string.Join(" | ", calls)})";

    /// <summary>The spawns over fakes that log every game and plugin call to one list.</summary>
    private sealed class Rig
    {
        public readonly List<string> Calls = [];
        public readonly List<string> Warnings = [];
        public readonly SpawnAssignments Store = new(null);
        // The names the presets have, which a clone leaves alone when one of ours is left on it.
        public readonly HashSet<string> PresetNames = new(StringComparer.OrdinalIgnoreCase);
        public readonly FakeGame Game;
        public readonly FakeCollections Collections;
        public readonly FakeLooks Looks;
        public readonly FakeProfiles Profiles;
        public readonly ActorSpawns Spawns;

        public Rig()
        {
            Game = new FakeGame(Calls);
            Collections = new FakeCollections(Calls);
            Looks = new FakeLooks(Calls);
            Profiles = new FakeProfiles(Calls);
            Spawns = new ActorSpawns(Game, Collections, Looks, Profiles, Store, Warnings.Add, PresetNames.Contains);
        }

        /// <summary>Spawns, then runs the frames that wait for the collection, draw it, apply its look and clear its offset.</summary>
        public void SpawnReady(PartnerPreset preset)
        {
            Spawns.SpawnPreset(preset);
            Steps(6 + ActorSpawns.RedrawFrames);
        }

        public void Steps(int frames)
        {
            for (var i = 0; i < frames; i++)
                Spawns.Step();
        }

        public string[] Since(int count) => [.. Calls.Skip(count)];

        public string Log => Detail(Calls);
    }

    /// <summary>Your copy at 201 ("Player One"), a Brio actor at 240 ("Brio One"); slots from 2 (object 202), each at a fixed address, ready and drawn at once.</summary>
    private sealed class FakeGame(List<string> calls) : ISpawnGame
    {
        public readonly Dictionary<uint, nint> Slots = [];
        private readonly HashSet<nint> drawn = [];
        public bool InGPose { get; set; } = true;
        public string? GuardProblem { get; set; }
        public string? PlayerName => "Player One";
        public string? SpawnProblem;
        public bool Live;

        public SpawnSource? Source(int objectIndex) => objectIndex switch
        {
            201 => new SpawnSource("Player One", false),
            240 => new SpawnSource("Brio One", false),
            _ => Slots.ContainsKey((uint)(objectIndex - 200)) ? new SpawnSource("Spawn", false) : null,
        };

        public bool NameTaken(string name) => name is "Player One" or "Brio One";

        // Actors from the world: ActorScenarios.
        public (WorldActor? Actor, string? Problem) WorldSource(int objectIndex, nint address) => (null, WorldSources.Empty(objectIndex));

        public (SpawnedActor? Actor, string? Problem) Spawn(int sourceIndex, string name, bool reserveCompanion, bool copyCompanion, bool copyPosition,
            nint worldAddress = 0)
        {
            calls.Add($"spawn {sourceIndex} {name}");
            if (SpawnProblem != null)
                return (null, SpawnProblem);
            uint slot = 2;
            while (Slots.ContainsKey(slot))
                slot++;
            Slots[slot] = 0x1000 + (nint)slot * 0x10;
            return (new SpawnedActor(slot, (ushort)(200 + slot), Slots[slot]), null);
        }

        public bool Exists(SpawnedActor actor) => Slots.TryGetValue(actor.Slot, out var address) && address == actor.Address;

        public bool ReadyToDraw(SpawnedActor actor) => Exists(actor);

        public void Draw(SpawnedActor actor)
        {
            calls.Add($"draw {actor.ObjectIndex}");
            drawn.Add(actor.Address);
        }

        public bool IsDrawn(SpawnedActor actor) => Exists(actor) && drawn.Contains(actor.Address);

        public nint DrawObjectOf(SpawnedActor actor) => IsDrawn(actor) ? actor.Address + 0x100000 : 0;

        public bool DrawCompanion(SpawnedActor actor) => true;

        // Companions: ActorScenarios.
        public CompanionsOut CompanionsOf(SpawnedActor actor) => default;

        public bool SetupCompanion(SpawnedActor actor, CompanionKind kind, ushort id)
        {
            calls.Add($"companion setup {actor.ObjectIndex} {kind} {id}");
            return true;
        }

        public bool CompanionReadyToDraw(SpawnedActor actor) => true;

        public bool CompanionDrawn(SpawnedActor actor) => false;

        public void EnableCompanionDraw(SpawnedActor actor) => calls.Add($"companion draw {actor.ObjectIndex}");

        public void ClearDrawOffset(SpawnedActor actor) => calls.Add($"clear offset {actor.ObjectIndex}");

        public void Delete(SpawnedActor actor)
        {
            calls.Add($"delete {actor.ObjectIndex}");
            if (Exists(actor))
                Slots.Remove(actor.Slot);
        }

        public void SpawnsLive(bool live) => Live = live;
    }

    /// <summary>Penumbra: each actor its own parent unless set; your copy on X, the rest on the inherited Default unless an assignment is set.</summary>
    private sealed class FakeCollections(List<string> calls) : ISpawnCollections
    {
        public bool Available { get; set; } = true;
        public int? Parent;
        public readonly Dictionary<int, CollectionInfo> Assigned = new() { [201] = new CollectionInfo(false, UsersId, "X") };
        public AssignOutcome? Refuse;

        public int ParentOf(int objectIndex) => objectIndex == 201 ? 0 : Parent ?? objectIndex;

        public CollectionInfo? Current(int objectIndex) => Assigned.TryGetValue(objectIndex, out var own) ? own : new CollectionInfo(false, DefaultId, "Default");

        public AssignOutcome Assign(int objectIndex, Guid? collection, bool allowCreate, bool allowDelete)
        {
            calls.Add($"assign {objectIndex} {Label(collection)} create={allowCreate} delete={allowDelete}");
            if (Refuse is { } refused)
                return refused;
            if (collection is { } id)
                Assigned[objectIndex] = new CollectionInfo(true, id, Label(id) == "C" ? "Duo" : Label(id));
            else
                Assigned.Remove(objectIndex);
            return new AssignOutcome(AssignStatus.Applied);
        }
    }

    private sealed class FakeLooks(List<string> calls) : ISpawnLooks
    {
        public bool Available { get; set; } = true;
        public LinkOutcome DesignAnswer = new(LinkStatus.Done);
        public int? ThrowOn;

        public (LinkOutcome Outcome, string? State) Read(int objectIndex)
        {
            calls.Add($"glamourer read {objectIndex}");
            return (new LinkOutcome(LinkStatus.Nothing), null);
        }

        public LinkOutcome Apply(int objectIndex, string state)
        {
            calls.Add($"glamourer apply {objectIndex} {state}");
            return new LinkOutcome(LinkStatus.Done);
        }

        public LinkOutcome ApplyDesign(int objectIndex, Guid design)
        {
            calls.Add($"glamourer design {objectIndex} {Label(design)}");
            return objectIndex == ThrowOn ? throw new InvalidOperationException("design") : DesignAnswer;
        }

        public LinkOutcome Forget(string name)
        {
            calls.Add($"glamourer forget {name}");
            return new LinkOutcome(LinkStatus.Done);
        }
    }

    /// <summary>Customize+: profile P reads as "JP"; temporary profiles labelled T1, T2...</summary>
    private sealed class FakeProfiles(List<string> calls) : ISpawnProfiles
    {
        private readonly List<Guid> made = [];
        public bool Available { get; set; } = true;
        public LinkOutcome? ReadAnswer;

        public (LinkOutcome Outcome, string? Profile) Read(int objectIndex)
        {
            calls.Add($"profile read object {objectIndex}");
            return (new LinkOutcome(LinkStatus.Nothing), null);
        }

        public (LinkOutcome Outcome, string? Profile) ReadProfile(Guid profile)
        {
            calls.Add($"profile read {Label(profile)}");
            return ReadAnswer is { } answer ? (answer, null) : (new LinkOutcome(LinkStatus.Done), "J" + Label(profile));
        }

        public (LinkOutcome Outcome, Guid? Temporary) Apply(int objectIndex, string profile)
        {
            calls.Add($"profile apply {objectIndex} {profile}");
            made.Add(Guid.NewGuid());
            return (new LinkOutcome(LinkStatus.Done), made[^1]);
        }

        public LinkOutcome Remove(Guid temporary)
        {
            calls.Add($"profile remove T{made.IndexOf(temporary) + 1}");
            return new LinkOutcome(LinkStatus.Done);
        }

        public LinkOutcome Clear(int objectIndex)
        {
            calls.Add($"profile clear {objectIndex}");
            return new LinkOutcome(LinkStatus.Nothing);
        }
    }
}
