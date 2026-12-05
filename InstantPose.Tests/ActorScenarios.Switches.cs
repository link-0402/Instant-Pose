using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// P8.7a, the Allow switches on our spawns (<see cref="PluginSwitches"/>): switched off, a spawn makes no Penumbra, Glamourer or Customize+
/// call at all (no assignment, clear, read or apply), each left out with a note saying why and kept as the plugin's last refusal; a switch
/// turned off between the read and the draw stops the apply; a panel pick, a scene's state and an MCDF are refused with no call, while
/// "back to before" still runs; and with links live, switching all three off leaves every undo running (the MCDF collection, the profile,
/// the Glamourer state, the assignment) on each exit: a delete, delete all, the step outside GPose and a spawn gone by itself.
/// </summary>
internal static partial class ActorScenarios
{
    private static void RunSwitches()
    {
        Scenarios.Run(SwitchedOffSpawn);
        Scenarios.Run(SwitchedOffBeforeDraw);
        Scenarios.Run(SwitchedOffPanels);
        Scenarios.Run(SwitchedOffMcdf);
        Scenarios.Run(SwitchedOffUndoes);
    }

    private static readonly Dictionary<LinkPlugin, bool> AllowedNow = [];
    private static PluginSwitches switches = new(_ => true);

    /// <summary>The MCDF rig with the switches, all on, and a source with a look and a profile to copy (as <see cref="MakeLooked"/>).</summary>
    private static (ActorSpawns Spawns, FakeGame Game, FakeCollections Collections, List<string> Warnings) MakeSwitched()
    {
        order = [];
        var game = new FakeGame(order);
        var collections = new FakeCollections(order);
        collections.Assigned[201] = new CollectionInfo(false, Users, "Users");
        collections.Parents[201] = 0;
        var warnings = new List<string>();
        store = new SpawnAssignments(null);
        looks = new FakeLooks(order);
        looks.States[201] = "G201";
        profiles = new FakeProfiles(order);
        profiles.Active[0] = "P0";
        temporaries = new FakeTemporaries(order);
        var root = Path.Combine(Path.GetTempPath(), "InstantPose.Tests", Guid.NewGuid().ToString("N"), McdfFolders.LeafName);
        mcdfFolders = new McdfFolders(root);
        foreach (var plugin in Enum.GetValues<LinkPlugin>())
            AllowedNow[plugin] = true;
        switches = new PluginSwitches(plugin => AllowedNow[plugin]);
        return (new ActorSpawns(game, collections, looks, profiles, store, warnings.Add, null, temporaries, mcdfFolders, switches), game, collections, warnings);
    }

    private static void SwitchAll(bool on)
    {
        foreach (var plugin in Enum.GetValues<LinkPlugin>())
            AllowedNow[plugin] = on;
    }

    private static bool PluginCall(string call) =>
        call.StartsWith("assign", StringComparison.Ordinal) || call.StartsWith("glamourer", StringComparison.Ordinal) ||
        call.StartsWith("profile", StringComparison.Ordinal) || call.StartsWith("temp", StringComparison.Ordinal);

    /// <summary>All three off at the spawn: no plugin call, a note each, and the delete has nothing of theirs to undo.</summary>
    static void SwitchedOffSpawn()
    {
        var (spawns, game, _, _) = MakeSwitched();
        SwitchAll(false);
        spawns.Clone(201, false, true);
        Settle(spawns);
        Assertions.Check(!order.Any(PluginCall) && game.Calls.Contains("draw 202"), "switched off: the spawn is drawn with no Penumbra, Glamourer or Customize+ call" + Detail(order));
        var notes = spawns.Views[0].Notes;
        Assertions.Check(notes.Contains("Penumbra is switched off in Settings: the actor keeps its own collection.") &&
                         notes.Contains("Glamourer is switched off in Settings: the actor doesn't have the source's Glamourer look.") &&
                         notes.Contains("Customize+ is switched off in Settings: the actor doesn't have the source's Customize+ profile."),
            "switched off: a note per plugin says why" + Detail(notes));
        Assertions.Check(spawns.Views[0] is { Glamourer: false, CustomizePlus: false, Collection: "Default" }, "switched off: the spawn keeps its own collection and look");
        Assertions.Check(Enum.GetValues<LinkPlugin>().All(plugin => switches.LastRefusal(plugin) is { } last && last.Text.StartsWith(PluginSwitches.Off(plugin)[..^1], StringComparison.Ordinal)),
            "switched off: each refusal is the plugin's last");
        spawns.Delete(202);
        Assertions.Check(!order.Any(PluginCall) && game.Calls.Contains("delete 202"), "switched off: the delete has no plugin change to undo" + Detail(order));

        // Back on, the next spawn copies as before.
        var (again, _, _, _) = MakeSwitched();
        again.Clone(201, false, true);
        Settle(again);
        Assertions.Check(order.Contains("glamourer apply 202 G201") && order.Contains("profile apply 202 P0") && order.Any(call => call.StartsWith("assign 202", StringComparison.Ordinal)),
            "switched on: the spawn gets the source's collection, look and profile" + Detail(order));
    }

    /// <summary>Read while allowed, switched off before the draw: neither the look nor the profile is applied.</summary>
    static void SwitchedOffBeforeDraw()
    {
        var (spawns, _, _, _) = MakeSwitched();
        spawns.Clone(201, false, true);
        AllowedNow[LinkPlugin.Glamourer] = false;
        AllowedNow[LinkPlugin.CustomizePlus] = false;
        Settle(spawns);
        Assertions.Check(order.Contains("glamourer read 201") && !order.Any(call => call.StartsWith("glamourer apply", StringComparison.Ordinal)) &&
                         !order.Any(call => call.StartsWith("profile apply", StringComparison.Ordinal)),
            "switched off before the draw: nothing applied" + Detail(order));
        Assertions.Check(spawns.Views[0].Notes.Contains("Glamourer is switched off in Settings: the source's look wasn't applied.") &&
                         spawns.Views[0].Notes.Contains("Customize+ is switched off in Settings: the source's profile wasn't applied."),
            "switched off before the draw: noted" + Detail(spawns.Views[0].Notes));
        order.Clear();
        spawns.Delete(202);
        Assertions.Check(!order.Any(call => call.StartsWith("glamourer forget", StringComparison.Ordinal)) && !order.Any(call => call.StartsWith("profile remove", StringComparison.Ordinal)),
            "switched off before the draw: nothing applied, nothing to take off" + Detail(order));
        McdfCleanUp();
    }

    /// <summary>A pick, a scene's state and the profile refused with no call; "back to before" runs whatever the switch says.</summary>
    static void SwitchedOffPanels()
    {
        var (spawns, _, collections, _) = MakeSwitched();
        profiles.ById = "PX";
        spawns.Clone(201, false, true);
        Settle(spawns);
        Assertions.Check(spawns.SetDesign(202, DesignLink) == null && spawns.SetProfile(202, ProfileLink) == null && spawns.SetCollection(202, OldLink).Problem == null,
            "panels on: the picks go on");
        SwitchAll(false);
        order.Clear();
        Assertions.Check(spawns.SetDesign(202, DesignLink) == PluginSwitches.Off(LinkPlugin.Glamourer) &&
                         spawns.SetProfile(202, ProfileLink) == PluginSwitches.Off(LinkPlugin.CustomizePlus) &&
                         spawns.SetCollection(202, OldLink).Problem == PluginSwitches.Off(LinkPlugin.Penumbra) &&
                         spawns.ApplyState(202, "SAVED") == PluginSwitches.Off(LinkPlugin.Glamourer),
            "panels off: each new pick refused, saying the plugin is switched off");
        Assertions.Check(order.Count == 0, "panels off: no call" + Detail(order));
        Assertions.Check(spawns.SetDesign(202, null) == null && order.Contains("glamourer apply 202 G201"), "panels off: the design's back to before still runs" + Detail(order));
        Assertions.Check(spawns.SetProfile(202, null) == null && order.Contains("profile apply 202 P0"), "panels off: the profile's back to before still runs" + Detail(order));
        Assertions.Check(spawns.SetCollection(202, null).Problem == null && collections.Calls.Last().StartsWith("assign 202", StringComparison.Ordinal),
            "panels off: the collection's back to before still runs" + Detail(collections.Calls));
        McdfCleanUp();
    }

    /// <summary>Penumbra off refuses the file before any call (its folder deleted); Glamourer off leaves only the file's look out.</summary>
    static void SwitchedOffMcdf()
    {
        var (spawns, _, _, _) = MakeSwitched();
        spawns.Clone(201, false, true, false);
        Settle(spawns);
        AllowedNow[LinkPlugin.Penumbra] = false;
        order.Clear();
        var load = McdfLoadOf();
        Assertions.Check(spawns.ApplyMcdf(202, load) is { Applied: false } refused && refused.Problem == PluginSwitches.Off(LinkPlugin.Penumbra) && order.Count == 0 &&
                         !Directory.Exists(load.Folder),
            "mcdf, Penumbra off: refused with no call, the folder deleted" + Detail(order));
        AllowedNow[LinkPlugin.Penumbra] = true;
        AllowedNow[LinkPlugin.Glamourer] = false;
        var second = McdfLoadOf();
        Assertions.Check(spawns.ApplyMcdf(202, second) is { Applied: true } applied && applied.Problem == "Glamourer is switched off in Settings: the file's Glamourer look wasn't applied." &&
                         !order.Any(call => call.StartsWith("glamourer", StringComparison.Ordinal)) && order.Contains("profile apply 202 CP"),
            "mcdf, Glamourer off: the files and the profile go on, the look is left out" + Detail(order));
        AllowedNow[LinkPlugin.Glamourer] = true;
        AllowedNow[LinkPlugin.CustomizePlus] = false;
        order.Clear();
        Assertions.Check(spawns.ApplyMcdf(202, McdfLoadOf()) is { Applied: true } third && third.Problem == "Customize+ is switched off in Settings: the file's profile wasn't applied." &&
                         order.Contains("glamourer apply 202 GM") && !order.Any(call => call.StartsWith("profile apply", StringComparison.Ordinal)),
            "mcdf, Customize+ off: the look goes on, the profile is left out" + Detail(order));
        McdfCleanUp();
    }

    /// <summary>Links live, then all three switched off: every exit still undoes them all.</summary>
    static void SwitchedOffUndoes()
    {
        foreach (var exit in new[] { "delete", "delete all", "step outside gpose", "gone by itself" })
        {
            var (spawns, game, _, _) = MakeSwitched();
            spawns.Clone(201, false, true);
            Settle(spawns);
            spawns.ApplyMcdf(202, McdfLoadOf());
            Assertions.Check(spawns.Views[0] is { Glamourer: true, CustomizePlus: true, Mcdf: not null } && store.Owned("Pose One") != null, $"undo {exit}: the links are live");
            SwitchAll(false);
            order.Clear();
            switch (exit)
            {
                case "delete":
                    spawns.Delete(202);
                    break;
                case "delete all":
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
            Assertions.Check(order.Contains("temp delete c1") && order.Any(call => call.StartsWith("profile remove", StringComparison.Ordinal)) &&
                             order.Contains("glamourer forget Pose One") && spawns.Count == 0,
                $"undo {exit}, switched off: the MCDF collection, the profile and the Glamourer state still go" + Detail(order));
            if (exit != "gone by itself")
                Assertions.Check(order.Contains("assign 202 none create=False delete=True") && store.Owned("Pose One") == null,
                    $"undo {exit}, switched off: the collection assignment is still put back" + Detail(order));
            McdfCleanUp();
        }
    }
}
