using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The Scene window's folders (P8.4, p8-map row P8.4, decision 5; one group each since U2) as a pure model: moves (into, before, out, folders
/// among folders), cycles and other groups refused, the delete rules (what it holds back to the top level, or deleted only where Instant Pose
/// made it, never your GPose character or the default camera), the hide carried down through folders to what is moved in later and switched
/// off again, a part that goes leaving the tree, the folders as a scene keeps them, a load's folders made again with new ids, and an older
/// scene's folder that holds several groups' parts split into one folder per group.
/// </summary>
internal static class SceneTreeScenarios
{
    public static void Run()
    {
        Scenarios.Run(Moves);
        Scenarios.Run(Cycles);
        Scenarios.Run(Levels);
        Scenarios.Run(Groups);
        Scenarios.Run(DeleteRules);
        Scenarios.Run(HideCarriesDown);
        Scenarios.Run(PartsThatGo);
        Scenarios.Run(Records);
        Scenarios.Run(Restores);
        Scenarios.Run(Splits);
        Scenarios.Run(EmptyWithoutGroup);
    }

    private static readonly SceneItem You = SceneItem.Actor(new ActorId(201, 0x1000), true), One = SceneItem.Actor(new ActorId(202, 0x2000), false),
        Two = SceneItem.Actor(new ActorId(203, 0x3000), false), Three = SceneItem.Actor(new ActorId(204, 0x4000), false),
        Four = SceneItem.Actor(new ActorId(205, 0x5000), false), Five = SceneItem.Actor(new ActorId(206, 0x6000), false), Sword = SceneItem.Prop(1),
        Key = SceneItem.Light(1), Fill = SceneItem.Light(2), Close = SceneItem.Camera(3), Default = SceneItem.Camera(0);

    private static Guid Make(SceneTree tree, string name, Guid? parent = null, SceneGroup kind = SceneGroup.Actors) =>
        tree.Create(name, kind, parent).Folder ?? throw new InvalidOperationException(name);

    private static bool Same(IEnumerable<SceneItem> items, params SceneItem[] expected) => items.ToHashSet().SetEquals(expected) && items.Count() == expected.Length;

    static void Moves()
    {
        var tree = new SceneTree();
        var a = Make(tree, "A");
        var b = Make(tree, " B ");
        var c = Make(tree, "C", a);
        Assertions.Check(tree.Roots.SequenceEqual([a, b]) && tree.Find(b)!.Name == "B" && tree.Find(c)!.Parent == a && tree.Find(a)!.Children.SequenceEqual([SceneNode.Of(c)]),
            "tree: folders are made in order at the top level or in a parent, names trimmed");
        var moved = tree.Move(SceneNode.Of(One), a);
        tree.Move(SceneNode.Of(Two), a, SceneNode.Of(One));
        Assertions.Check(moved == SceneTreeChange.None || moved is { Problem: null, Hide.Count: 0, Show.Count: 0 },
            "tree: a move into a folder that doesn't hide asks nothing of the game");
        Assertions.Check(tree.FolderOf(One) == a && tree.Find(a)!.Children.SequenceEqual([SceneNode.Of(c), SceneNode.Of(Two), SceneNode.Of(One)]),
            "tree: an item goes at the end, or before the sibling it was dropped on");
        tree.Move(SceneNode.Of(Two), b);
        Assertions.Check(tree.FolderOf(Two) == b && tree.Find(a)!.Children.SequenceEqual([SceneNode.Of(c), SceneNode.Of(One)]) && tree.Placed == 2,
            "tree: an item moved to another folder leaves the first, in one place only");
        tree.Move(SceneNode.Of(c), b);
        Assertions.Check(tree.Find(c)!.Parent == b && tree.Find(b)!.Children.SequenceEqual([SceneNode.Of(Two), SceneNode.Of(c)]) && !tree.Find(a)!.Children.Contains(SceneNode.Of(c)),
            "tree: a folder moves into another with what it holds");
        tree.Move(SceneNode.Of(One), null);
        Assertions.Check(tree.FolderOf(One) == null && tree.Find(a)!.Children.Count == 0, "tree: an item dropped on the top level leaves its folder");
        tree.Move(SceneNode.Of(b), null, SceneNode.Of(a));
        Assertions.Check(tree.Roots.SequenceEqual([b, a]) && tree.Folders.Select(folder => folder.Name).SequenceEqual(["B", "C", "A"]),
            "tree: a folder goes before the top-level folder it was dropped on; the walk lists each folder before what it holds");
        tree.Move(SceneNode.Of(c), null);
        Assertions.Check(tree.Find(c)!.Parent == null && tree.Roots.SequenceEqual([b, a, c]) && tree.Find(b)!.Children.SequenceEqual([SceneNode.Of(Two)]),
            "tree: a folder taken out goes to the end of the top level");
        tree.Move(SceneNode.Of(You), c, SceneNode.Of(One));
        Assertions.Check(tree.Find(c)!.Children.SequenceEqual([SceneNode.Of(You)]), "tree: a sibling that isn't in the folder puts the item at the end");
        Assertions.Check(tree.Move(SceneNode.Of(You), Guid.NewGuid()).Problem == SceneTree.NoFolder && tree.Move(SceneNode.Of(Guid.NewGuid()), a).Problem == SceneTree.NoFolder &&
                         tree.FolderOf(You) == c,
            "tree: a move into a folder that isn't there, or of one that isn't, is refused and changes nothing");
        Assertions.Check(tree.Create("X", SceneGroup.Actors, Guid.NewGuid()).Problem == SceneTree.NoFolder && tree.Create("  ", SceneGroup.Actors).Problem != null &&
                         tree.Create(new string('x', SceneRecords.MaxText + 1), SceneGroup.Actors).Problem != null && tree.Count == 3,
            "tree: a folder in a parent that isn't there, with no name or a name too long, isn't made");
        Assertions.Check(tree.Rename(a, new string('y', SceneRecords.MaxText + 1)) != null && tree.Rename(a, "") != null && tree.Find(a)!.Name == "A" &&
                         tree.Rename(a, "  Cast ") == null && tree.Find(a)!.Name == "Cast" && tree.Rename(Guid.NewGuid(), "Z") == SceneTree.NoFolder,
            "tree: a rename is trimmed, and refused for no name, a name too long or no folder");
        tree.Create(new string('n', SceneRecords.MaxText), SceneGroup.Actors);
        Assertions.Check(tree.Count == 4, "tree: a name of exactly the most characters is a name");
    }

    static void Cycles()
    {
        var tree = new SceneTree();
        var a = Make(tree, "A");
        var b = Make(tree, "B", a);
        var c = Make(tree, "C", b);
        Assertions.Check(tree.Move(SceneNode.Of(a), a).Problem == SceneTree.Cycle, "tree: a folder can't go inside itself");
        Assertions.Check(tree.Move(SceneNode.Of(a), c).Problem == SceneTree.Cycle && tree.Move(SceneNode.Of(b), c).Problem == SceneTree.Cycle,
            "tree: a folder can't go inside a folder inside it, however deep");
        Assertions.Check(tree.Roots.SequenceEqual([a]) && tree.Find(b)!.Parent == a && tree.Find(c)!.Parent == b && tree.Find(a)!.Parent == null,
            "tree: a refused move changes nothing");
        Assertions.Check(tree.Move(SceneNode.Of(c), a).Problem == null && tree.Find(c)!.Parent == a && tree.Move(SceneNode.Of(b), c).Problem == null && tree.Find(b)!.Parent == c,
            "tree: a folder moved out of another can then hold it");
        Assertions.Check(tree.Move(SceneNode.Of(c), a, SceneNode.Of(c)) == SceneTreeChange.None && tree.Find(a)!.Children.SequenceEqual([SceneNode.Of(c)]),
            "tree: a folder dropped before itself stays where it is");
    }

    static void Levels()
    {
        var tree = new SceneTree();
        var chain = new List<Guid> { Make(tree, "1") };
        while (chain.Count < SceneRecords.MaxFolderDepth)
            chain.Add(Make(tree, $"{chain.Count + 1}", chain[^1]));
        Assertions.Check(tree.Create("Below", SceneGroup.Actors, chain[^1]) == (null, SceneTree.TooDeep) && tree.Count == SceneRecords.MaxFolderDepth,
            "tree: a folder below the last level isn't made");
        var pair = Make(tree, "Pair");
        var inner = Make(tree, "Inner", pair);
        Assertions.Check(tree.Move(SceneNode.Of(pair), chain[^2]).Problem == SceneTree.TooDeep && tree.Find(pair)!.Parent == null && tree.Find(inner)!.Parent == pair,
            "tree: a folder that would take one inside it below the last level isn't moved");
        Assertions.Check(tree.Move(SceneNode.Of(pair), chain[^3]).Problem == null && tree.Move(SceneNode.Of(One), chain[^1]).Problem == null &&
                         tree.Move(SceneNode.Of(chain[^1]), null).Problem == null,
            "tree: one that fits moves, an item goes in the last level, and the last level moves out");
    }

    static void Groups()
    {
        Assertions.Check(You.Group == SceneGroup.Actors && One.Group == SceneGroup.Actors && Sword.Group == SceneGroup.Props && Key.Group == SceneGroup.Lights &&
                         Close.Group == SceneGroup.Cameras && Default.Group == SceneGroup.Cameras,
            "groups: your GPose character and the spawns are actors; a prop, a light and a camera each have their own group");
        var tree = new SceneTree();
        var cast = Make(tree, "Cast");
        var lamps = Make(tree, "Lamps", kind: SceneGroup.Lights);
        Assertions.Check(tree.Find(cast)!.Kind == SceneGroup.Actors && tree.Find(lamps)!.Kind == SceneGroup.Lights, "groups: each folder is made in its group");
        Assertions.Check(tree.Move(SceneNode.Of(Sword), cast).Problem == SceneTree.OtherGroup && tree.Move(SceneNode.Of(Key), cast).Problem == SceneTree.OtherGroup &&
                         tree.Move(SceneNode.Of(Close), cast).Problem == SceneTree.OtherGroup && tree.FolderOf(Sword) == null && tree.FolderOf(Key) == null && tree.Placed == 0,
            "groups: an actors folder refuses a prop, a light and a camera, and nothing moves");
        Assertions.Check(tree.Move(SceneNode.Of(You), lamps).Problem == SceneTree.OtherGroup && tree.Move(SceneNode.Of(Key), lamps).Problem == null &&
                         tree.FolderOf(Key) == lamps && tree.FolderOf(You) == null,
            "groups: a lights folder takes a light, not your GPose character");
        Assertions.Check(tree.Create("Inner", SceneGroup.Props, cast).Problem == SceneTree.OtherGroup && tree.Move(SceneNode.Of(lamps), cast).Problem == SceneTree.OtherGroup &&
                         tree.Find(lamps)!.Parent == null && tree.Count == 2,
            "groups: a folder of another group can't be made or moved inside a folder");
        var inner = Make(tree, "Inner", cast);
        Assertions.Check(tree.Find(inner) is { Kind: SceneGroup.Actors } && tree.Move(SceneNode.Of(One), inner).Problem == null && tree.FolderOf(One) == inner,
            "groups: a folder inside one of the same group holds that group's parts");
        Assertions.Check(tree.Move(SceneNode.Of(Key), null).Problem == null && tree.FolderOf(Key) == null && tree.Move(SceneNode.Of(lamps), null).Problem == null,
            "groups: any part or folder goes back to the top level of its group");
    }

    /// <summary>F (actors: you and a spawn) with G inside (a spawn) and H inside G (a spawn), and Other (props: a prop).</summary>
    private static (SceneTree Tree, Guid F, Guid G, Guid H) Holding()
    {
        var tree = new SceneTree();
        var f = Make(tree, "F");
        var g = Make(tree, "G", f);
        var h = Make(tree, "H", g);
        foreach (var item in new[] { You, One })
            tree.Move(SceneNode.Of(item), f);
        tree.Move(SceneNode.Of(Two), g);
        tree.Move(SceneNode.Of(Three), h);
        var other = Make(tree, "Other", kind: SceneGroup.Props);
        tree.Move(SceneNode.Of(SceneItem.Prop(9)), other);
        return (tree, f, g, h);
    }

    static void DeleteRules()
    {
        var (all, f, _, _) = Holding();
        var deleted = all.Delete(f, true);
        Assertions.Check(deleted.Problem == null && Same(deleted.Delete, One, Two, Three),
            "delete: with its children, every spawn below is deleted, through the folders inside");
        Assertions.Check(!deleted.Delete.Contains(You) && all.FolderOf(You) == null, "delete: your GPose character is never deleted: it goes to the top level");
        Assertions.Check(all.Count == 1 && all.Find(f) == null && all.Placed == 1 && all.FolderOf(SceneItem.Prop(9)) is { } kept && all.Find(kept)!.Name == "Other",
            "delete: the folder and every folder inside go; another folder and what it holds stay");

        var groups = new SceneTree();
        var cams = Make(groups, "Cams", kind: SceneGroup.Cameras);
        var props = Make(groups, "Props", kind: SceneGroup.Props);
        var lamps = Make(groups, "Lamps", kind: SceneGroup.Lights);
        groups.Move(SceneNode.Of(Close), cams);
        groups.Move(SceneNode.Of(Default), cams);
        groups.Move(SceneNode.Of(Sword), props);
        groups.Move(SceneNode.Of(Key), lamps);
        groups.Move(SceneNode.Of(Fill), lamps);
        Assertions.Check(Same(groups.Delete(cams, true).Delete, Close) && groups.FolderOf(Default) == null && Same(groups.Delete(props, true).Delete, Sword) &&
                         Same(groups.Delete(lamps, true).Delete, Key, Fill) && groups.Count == 0,
            "delete: in every group what Instant Pose made is deleted; the default camera never is: it goes to the top level");

        var (keep, f2, g2, h2) = Holding();
        var returned = keep.Delete(f2, false);
        Assertions.Check(returned.Problem == null && returned.Delete.Count == 0 && keep.Find(f2) == null && keep.Find(g2) is { Parent: null } &&
                         keep.Find(h2)!.Parent == g2 && keep.FolderOf(Two) == g2 && keep.FolderOf(Three) == h2,
            "delete: keeping what it holds deletes nothing; its folders go to the top level with what they hold");
        Assertions.Check(new[] { You, One }.All(item => keep.FolderOf(item) == null) && keep.Roots.Contains(g2), "delete: its own items go to the top level");

        var (hidden, f3, _, _) = Holding();
        hidden.SetHidden(f3, true);
        var shown = hidden.Delete(f3, false);
        Assertions.Check(Same(shown.Show, You, One, Two, Three) && shown.Hide.Count == 0, "delete: a hidden folder's items are shown again once it goes, its folders' too");
        var (hiddenAll, f4, _, _) = Holding();
        hiddenAll.SetHidden(f4, true);
        var gone = hiddenAll.Delete(f4, true);
        Assertions.Check(Same(gone.Show, You) && Same(gone.Delete, One, Two, Three),
            "delete: with its children, only what stays (your GPose character) is shown again; what is deleted isn't touched first");
        Assertions.Check(hiddenAll.Delete(f4, true).Problem == SceneTree.NoFolder && hiddenAll.Delete(Guid.NewGuid(), false).Problem == SceneTree.NoFolder,
            "delete: a folder that isn't there is refused");
        // Two (in G) stands in for a GPose Together member: kept as your character is.
        var (together, f5, _, _) = Holding();
        together.SetHidden(f5, true);
        bool StandIn(SceneItem item) => item == Two;
        Assertions.Check(together.Deletes(f5, StandIn) == 2 && together.Deletes(f5) == 3, "delete: the count leaves out a GPose Together stand-in");
        var withStandIn = together.Delete(f5, true, StandIn);
        Assertions.Check(Same(withStandIn.Delete, One, Three) && Same(withStandIn.Show, You, Two) && together.FolderOf(Two) == null,
            "delete: with its children, a GPose Together stand-in isn't deleted: it goes to the top level and is shown again, as your character is");
        foreach (var item in new[] { You, One, Sword, Key, Fill, Close, Default })
            Assertions.Check(item.Deletable == (item != You && item != Default), $"delete: {item.Kind} {item.Id} is {(item.Deletable ? "" : "not ")}Instant Pose's to delete");
        Assertions.Check(!Close.Hideable && !Default.Hideable && You.Hideable && Sword.Hideable && Key.Hideable && One.Hideable,
            "hide: a camera draws nothing to hide; every other part can be hidden");
    }

    static void HideCarriesDown()
    {
        var tree = new SceneTree();
        var a = Make(tree, "A");
        var c = Make(tree, "C", a);
        tree.Move(SceneNode.Of(One), a);
        tree.Move(SceneNode.Of(Three), c);
        var hid = tree.SetHidden(a, true);
        Assertions.Check(Same(hid.Hide, One, Three) && hid.Show.Count == 0 && tree.HiddenByFolder(Three) && tree.Hides(c) && tree.Find(a)!.Hidden && !tree.Find(c)!.Hidden,
            "hide: a folder's hide reaches every item below it, through the folders inside");
        Assertions.Check(tree.SetHidden(a, true) is { Hide.Count: 0, Show.Count: 0 }, "hide: hiding again asks nothing");
        Assertions.Check(Same(tree.Move(SceneNode.Of(Four), c).Hide, Four), "hide: an item moved later into a folder below a hidden one is hidden");
        var d = Make(tree, "D");
        tree.Move(SceneNode.Of(Five), d);
        Assertions.Check(Same(tree.Move(SceneNode.Of(d), a).Hide, Five) && tree.HiddenByFolder(Five), "hide: a folder moved later into a hidden one has what it holds hidden");
        var e = Make(tree, "E", c);
        Assertions.Check(Same(tree.Move(SceneNode.Of(Two), e).Hide, Two), "hide: a folder made later inside a hidden one hides what goes into it");
        var cams = Make(tree, "Cams", kind: SceneGroup.Cameras);
        tree.SetHidden(cams, true);
        Assertions.Check(tree.Move(SceneNode.Of(Close), cams) is { Hide.Count: 0, Show.Count: 0 } && tree.FolderOf(Close) == cams,
            "hide: a camera moved into a hidden folder is in it, with nothing to hide");
        Assertions.Check(Same(tree.Move(SceneNode.Of(Four), null).Show, Four) && !tree.HiddenByFolder(Four), "hide: an item taken out of a hidden folder is shown again");
        Assertions.Check(tree.Move(SceneNode.Of(Three), e) is { Hide.Count: 0, Show.Count: 0 }, "hide: a move between two hidden places asks nothing");
        Assertions.Check(tree.SetHidden(c, true) is { Hide.Count: 0, Show.Count: 0 }, "hide: hiding a folder that a folder above already hides asks nothing");
        var shown = tree.SetHidden(a, false);
        Assertions.Check(Same(shown.Show, One, Five) && !tree.HiddenByFolder(One) && tree.HiddenByFolder(Three) && tree.HiddenByFolder(Two),
            "hide: showing a folder shows what it holds, but not what a hidden folder inside still hides");
        Assertions.Check(Same(tree.SetHidden(c, false).Show, Three, Two), "hide: showing the inner folder then shows what it holds");
        Assertions.Check(tree.SetHidden(Guid.NewGuid(), true).Problem == SceneTree.NoFolder, "hide: a folder that isn't there is refused");
        Assertions.Check(!tree.HiddenByFolder(You) && !tree.Hides(null), "hide: an item at the top level is never hidden by a folder");
    }

    static void PartsThatGo()
    {
        var tree = new SceneTree();
        var a = Make(tree, "A");
        var props = Make(tree, "Props", kind: SceneGroup.Props);
        var cams = Make(tree, "Cams", kind: SceneGroup.Cameras);
        tree.Move(SceneNode.Of(One), a);
        tree.Move(SceneNode.Of(Sword), props);
        tree.Move(SceneNode.Of(SceneItem.Prop(202)), props);
        tree.Move(SceneNode.Of(Close), cams);
        Assertions.Check(tree.Prune(item => item != Sword) == 1 && tree.FolderOf(Sword) == null && !tree.Find(props)!.Children.Contains(SceneNode.Of(Sword)),
            "tree: a prop that went leaves its folder");
        tree.Forget(202);
        Assertions.Check(tree.FolderOf(One) == null && tree.FolderOf(SceneItem.Prop(202)) == props && tree.FolderOf(Close) == cams,
            "tree: the actor the tracker dropped leaves its folder (the next one at its index and address isn't in it); a prop with that number stays");
        tree.Move(SceneNode.Of(One), a);
        Assertions.Check(tree.FolderOf(SceneItem.Actor(new ActorId(202, 0x9999), false)) == null, "tree: an actor is known by its index and address both");
        tree.Move(SceneNode.Of(You), a);
        tree.Forget(201);
        Assertions.Check(tree.FolderOf(You) == null && tree.FolderOf(One) == a, "tree: your GPose character, when the tracker drops it, leaves its folder too");
        tree.Clear();
        Assertions.Check(tree.Count == 0 && tree.Placed == 0 && tree.Roots.Count == 0 && tree.Folders.Count == 0, "tree: GPose's end clears every folder");
    }

    static void Records()
    {
        var tree = new SceneTree();
        var cast = Make(tree, "Cast");
        var leads = Make(tree, "Leads", cast);
        var lamps = Make(tree, "Lamps", kind: SceneGroup.Lights);
        var cams = Make(tree, "Cams", kind: SceneGroup.Cameras);
        tree.Move(SceneNode.Of(You), cast, SceneNode.Of(leads));
        tree.Move(SceneNode.Of(One), cast, SceneNode.Of(leads));
        tree.Move(SceneNode.Of(Two), leads);
        tree.Move(SceneNode.Of(Key), lamps);
        tree.Move(SceneNode.Of(Default), cams);
        tree.SetHidden(leads, true);
        Guid you = Guid.NewGuid(), one = Guid.NewGuid(), two = Guid.NewGuid(), key = Guid.NewGuid();
        var record = SceneTree.Record(tree.Folders, new Dictionary<SceneItem, Guid> { [You] = you, [One] = one, [Two] = two, [Key] = key });
        Assertions.Check(record.Count == 4 && record[0] is { Name: "Cast", Parent: null, Hidden: false, Kind: SceneGroup.Actors } && record[0].Id == cast &&
                         record[0].Children.SequenceEqual([you, one, leads]) && record[1] is { Name: "Leads", Hidden: true, Kind: SceneGroup.Actors } &&
                         record[1].Parent == cast && record[1].Id == leads && record[1].Children.SequenceEqual([two]),
            "record: each folder with its id, name, parent, hide and group, its children by the scene's ids in order");
        Assertions.Check(record[2] is { Name: "Lamps", Kind: SceneGroup.Lights } && record[2].Children.SequenceEqual([key]) &&
                         record[3] is { Name: "Cams", Kind: SceneGroup.Cameras, Children.Count: 0 },
            "record: each group's folders keep their group; a part the scene didn't keep (the default camera) is left out");
    }

    static void Restores()
    {
        Guid group = Guid.NewGuid(), inner = Guid.NewGuid(), empty = Guid.NewGuid(), lost = Guid.NewGuid(), lostParent = Guid.NewGuid();
        Guid you = Guid.NewGuid(), one = Guid.NewGuid(), two = Guid.NewGuid(), notLoaded = Guid.NewGuid();
        SceneFolder[] scene =
        [
            new(group, "Group", null, true, [you, inner, one], SceneGroup.Actors),
            new(inner, "Inner", group, false, [two, notLoaded], SceneGroup.Actors),
            new(empty, "Empty", null, false, [], SceneGroup.Props),
            new(lostParent, "Lost parent", null, false, [lost], SceneGroup.Actors),
            new(lost, "Lost", lostParent, false, [notLoaded], SceneGroup.Actors),
        ];
        var items = new Dictionary<Guid, SceneItem> { [you] = You, [one] = One, [two] = Two };
        var tree = new SceneTree();
        var mine = Make(tree, "Mine");
        tree.Move(SceneNode.Of(You), mine);
        var (made, change) = tree.Restore(scene, items);
        var folders = tree.Folders;
        Assertions.Check(made == 3 && tree.Count == 4 && folders.Select(folder => folder.Name).SequenceEqual(["Mine", "Group", "Inner", "Empty"]),
            "restore: the folders with something loaded, and those empty in the scene, are made after the folders there; a folder whose parts all stayed out isn't, nor its parent");
        var g = folders[1];
        var i = folders[2];
        Assertions.Check(g.Id != group && i.Id != inner && g.Hidden && i.Parent == g.Id && g.Children.SequenceEqual([SceneNode.Of(You), SceneNode.Of(i.Id), SceneNode.Of(One)]) &&
                         i.Children.SequenceEqual([SceneNode.Of(Two)]) && folders[3].Kind == SceneGroup.Props,
            "restore: new ids, the parents, order and groups kept, a child the load didn't make left out");
        Assertions.Check(tree.FolderOf(You) == g.Id && tree.Find(mine)!.Children.Count == 0, "restore: your GPose character moves into the scene's folder, out of the one it was in");
        Assertions.Check(Same(change.Hide, You, One, Two) && change.Show.Count == 0 && change.Delete.Count == 0,
            "restore: a hidden folder's hide carries down to what it holds, through its folders, on the load itself");
        var (again, _) = tree.Restore(scene, items);
        Assertions.Check(again == 3 && tree.Count == 7 && tree.Folders.Select(folder => folder.Id).Distinct().Count() == 7 && tree.FolderOf(You) == tree.Roots[^2],
            "restore: a scene loaded twice makes two sets of folders, no id twice; each part keeps one place, in the newest");
        var bad = new SceneTree();
        Assertions.Check(bad.Restore([new SceneFolder(Guid.NewGuid(), "  ", null, false, [])], items).Made == 0 && bad.Count == 0,
            "restore: a folder with no name isn't made");
    }

    /// <summary>An older scene's folders (no group saved): one holding actors, a prop, a camera and a folder of lights; an empty one; and a newer empty lights folder.</summary>
    static void Splits()
    {
        Guid set = Guid.NewGuid(), inner = Guid.NewGuid(), lamps = Guid.NewGuid(), empty = Guid.NewGuid();
        Guid one = Guid.NewGuid(), two = Guid.NewGuid(), sword = Guid.NewGuid(), key = Guid.NewGuid(), fill = Guid.NewGuid(), close = Guid.NewGuid();
        SceneFolder[] scene =
        [
            new(set, "Set", null, true, [one, sword, inner, close, two]),
            new(inner, "Inner", set, false, [key, fill]),
            new(empty, "Empty", null, false, []),
            new(lamps, "Lamps", null, false, [], SceneGroup.Lights),
        ];
        var items = new Dictionary<Guid, SceneItem> { [one] = One, [two] = Two, [sword] = Sword, [key] = Key, [fill] = Fill, [close] = Close };
        var tree = new SceneTree();
        var (made, change) = tree.Restore(scene, items);
        var folders = tree.Folders;
        Assertions.Check(made == 4 && tree.Count == 7,
            "split: a folder holding actors, a prop, a camera and a folder of lights is made once per group, and counts once among the scene's folders made");
        var pieces = folders.Where(folder => folder.Name == "Set").ToList();
        Assertions.Check(pieces.Select(folder => folder.Kind).SequenceEqual([SceneGroup.Cameras, SceneGroup.Actors, SceneGroup.Props, SceneGroup.Lights]) &&
                         pieces.All(folder => folder.Hidden && folder.Parent == null),
            "split: one folder per group, in the groups' order, each with the folder's name and hide, at the top level of its group");
        var innerPiece = folders.Single(folder => folder.Name == "Inner");
        Assertions.Check(pieces[1].Children.SequenceEqual([SceneNode.Of(One), SceneNode.Of(Two)]) && pieces[2].Children.SequenceEqual([SceneNode.Of(Sword)]) &&
                         pieces[0].Children.SequenceEqual([SceneNode.Of(Close)]) && pieces[3].Children.SequenceEqual([SceneNode.Of(innerPiece.Id)]),
            "split: each part goes into its group's piece, in the scene's order");
        Assertions.Check(innerPiece is { Kind: SceneGroup.Lights } && innerPiece.Parent == pieces[3].Id && tree.FolderOf(Key) == innerPiece.Id && tree.FolderOf(Fill) == innerPiece.Id,
            "split: a folder inside goes into the piece of its own group, under the piece of its parent");
        Assertions.Check(folders.Single(folder => folder.Name == "Lamps").Kind == SceneGroup.Lights && folders.Single(folder => folder.Name == "Empty").Kind == SceneGroup.Actors,
            "split: an empty folder keeps its saved group; one from an older file goes to the actors");
        Assertions.Check(Same(change.Hide, One, Two, Sword, Key, Fill), "split: the hidden folder's hide carries down into every piece (no camera: it draws nothing)");
        Assertions.Check(tree.Move(SceneNode.Of(Key), pieces[1].Id).Problem == SceneTree.OtherGroup, "split: each piece then holds its own group only");

        var record = SceneTree.Record(tree.Folders, items.ToDictionary(pair => pair.Value, pair => pair.Key));
        var again = new SceneTree();
        var (remade, _) = again.Restore(record, items);
        Assertions.Check(record.All(folder => folder.Kind != null) && remade == 7 && again.Count == 7 &&
                         again.Folders.Select(folder => (folder.Name, folder.Kind)).SequenceEqual(folders.Select(folder => (folder.Name, folder.Kind))),
            "split: the split folders, saved and loaded again, come back as they are");
    }

    /// <summary>
    /// An older scene's empty folders with no group (left empty, or emptied when the file was read): one inside a folder of lights, one inside a
    /// folder split in two, and one inside a folder that holds only it.
    /// </summary>
    static void EmptyWithoutGroup()
    {
        Guid lamps = Guid.NewGuid(), spare = Guid.NewGuid(), mixed = Guid.NewGuid(), extra = Guid.NewGuid(), outer = Guid.NewGuid(), inner = Guid.NewGuid();
        Guid key = Guid.NewGuid(), fill = Guid.NewGuid(), one = Guid.NewGuid();
        SceneFolder[] scene =
        [
            new(lamps, "Lamps", null, false, [key, spare]),
            new(spare, "Spare", lamps, false, []),
            new(mixed, "Mixed", null, false, [fill, extra, one]),
            new(extra, "Extra", mixed, false, []),
            new(outer, "Outer", null, false, [inner]),
            new(inner, "Inner", outer, false, []),
        ];
        var items = new Dictionary<Guid, SceneItem> { [key] = Key, [fill] = Fill, [one] = One };
        var tree = new SceneTree();
        var (made, _) = tree.Restore(scene, items);
        var folders = tree.Folders;
        Assertions.Check(made == 6 && tree.Count == 7, "empty, no group: each folder is made once, the split one once per group");
        var lampsPiece = folders.Single(folder => folder.Name == "Lamps");
        var sparePiece = folders.Single(folder => folder.Name == "Spare");
        Assertions.Check(lampsPiece.Kind == SceneGroup.Lights && sparePiece.Kind == SceneGroup.Lights && sparePiece.Parent == lampsPiece.Id &&
                         lampsPiece.Children.SequenceEqual([SceneNode.Of(Key), SceneNode.Of(sparePiece.Id)]),
            "empty, no group: inside a folder of lights it is a lights folder, in its place; no stray actors folder");
        var mixedActors = folders.Single(folder => folder is { Name: "Mixed", Kind: SceneGroup.Actors });
        Assertions.Check(folders.Single(folder => folder.Name == "Extra") is { Kind: SceneGroup.Actors } extraPiece && extraPiece.Parent == mixedActors.Id &&
                         folders.Count(folder => folder.Name == "Mixed") == 2,
            "empty, no group: inside a split folder it goes with the first group of the groups' order");
        var outerPiece = folders.Single(folder => folder.Name == "Outer");
        Assertions.Check(outerPiece is { Kind: SceneGroup.Actors, Parent: null } && folders.Single(folder => folder.Name == "Inner") is { Kind: SceneGroup.Actors } innerPiece &&
                         innerPiece.Parent == outerPiece.Id,
            "empty, no group: with no group above either, it and the folders above it are actors folders, kept nested");
    }
}
