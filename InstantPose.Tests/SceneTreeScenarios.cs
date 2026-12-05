using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The Scene tab's folders (P8.4, p8-map row P8.4, decision 5) as a pure model: moves (into, before, out, folders among folders), cycles
/// refused, the delete rules (what it holds back to the top level, or deleted only where Instant Pose made it, never your GPose character or
/// the default camera), the hide carried down through folders to what is moved in later and switched off again, a part that goes leaving the
/// tree, the folders as a scene keeps them, and a load's folders made again with new ids.
/// </summary>
internal static class SceneTreeScenarios
{
    public static void Run()
    {
        Scenarios.Run(Moves);
        Scenarios.Run(Cycles);
        Scenarios.Run(DeleteRules);
        Scenarios.Run(HideCarriesDown);
        Scenarios.Run(PartsThatGo);
        Scenarios.Run(Records);
        Scenarios.Run(Restores);
    }

    private static readonly SceneItem You = SceneItem.Actor(new ActorId(201, 0x1000), true), One = SceneItem.Actor(new ActorId(202, 0x2000), false),
        Two = SceneItem.Actor(new ActorId(203, 0x3000), false), Sword = SceneItem.Prop(1), Key = SceneItem.Light(1), Fill = SceneItem.Light(2),
        Close = SceneItem.Camera(3), Default = SceneItem.Camera(0);

    private static Guid Make(SceneTree tree, string name, Guid? parent = null) => tree.Create(name, parent).Folder ?? throw new InvalidOperationException(name);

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
        tree.Move(SceneNode.Of(Sword), a, SceneNode.Of(One));
        Assertions.Check(moved == SceneTreeChange.None || moved is { Problem: null, Hide.Count: 0, Show.Count: 0 },
            "tree: a move into a folder that doesn't hide asks nothing of the game");
        Assertions.Check(tree.FolderOf(One) == a && tree.Find(a)!.Children.SequenceEqual([SceneNode.Of(c), SceneNode.Of(Sword), SceneNode.Of(One)]),
            "tree: an item goes at the end, or before the sibling it was dropped on");
        tree.Move(SceneNode.Of(Sword), b);
        Assertions.Check(tree.FolderOf(Sword) == b && tree.Find(a)!.Children.SequenceEqual([SceneNode.Of(c), SceneNode.Of(One)]) && tree.Placed == 2,
            "tree: an item moved to another folder leaves the first, in one place only");
        tree.Move(SceneNode.Of(c), b);
        Assertions.Check(tree.Find(c)!.Parent == b && tree.Find(b)!.Children.SequenceEqual([SceneNode.Of(Sword), SceneNode.Of(c)]) && !tree.Find(a)!.Children.Contains(SceneNode.Of(c)),
            "tree: a folder moves into another with what it holds");
        tree.Move(SceneNode.Of(One), null);
        Assertions.Check(tree.FolderOf(One) == null && tree.Find(a)!.Children.Count == 0, "tree: an item dropped on the top level leaves its folder");
        tree.Move(SceneNode.Of(b), null, SceneNode.Of(a));
        Assertions.Check(tree.Roots.SequenceEqual([b, a]) && tree.Folders.Select(folder => folder.Name).SequenceEqual(["B", "C", "A"]),
            "tree: a folder goes before the top-level folder it was dropped on; the walk lists each folder before what it holds");
        tree.Move(SceneNode.Of(c), null);
        Assertions.Check(tree.Find(c)!.Parent == null && tree.Roots.SequenceEqual([b, a, c]) && tree.Find(b)!.Children.SequenceEqual([SceneNode.Of(Sword)]),
            "tree: a folder taken out goes to the end of the top level");
        tree.Move(SceneNode.Of(Key), c, SceneNode.Of(Two));
        Assertions.Check(tree.Find(c)!.Children.SequenceEqual([SceneNode.Of(Key)]), "tree: a sibling that isn't in the folder puts the item at the end");
        Assertions.Check(tree.Move(SceneNode.Of(Key), Guid.NewGuid()).Problem == SceneTree.NoFolder && tree.Move(SceneNode.Of(Guid.NewGuid()), a).Problem == SceneTree.NoFolder &&
                         tree.FolderOf(Key) == c,
            "tree: a move into a folder that isn't there, or of one that isn't, is refused and changes nothing");
        Assertions.Check(tree.Create("X", Guid.NewGuid()).Problem == SceneTree.NoFolder && tree.Create("  ").Problem != null &&
                         tree.Create(new string('x', SceneRecords.MaxText + 1)).Problem != null && tree.Count == 3,
            "tree: a folder in a parent that isn't there, with no name or a name too long, isn't made");
        Assertions.Check(tree.Rename(a, new string('y', SceneRecords.MaxText + 1)) != null && tree.Rename(a, "") != null && tree.Find(a)!.Name == "A" &&
                         tree.Rename(a, "  Cast ") == null && tree.Find(a)!.Name == "Cast" && tree.Rename(Guid.NewGuid(), "Z") == SceneTree.NoFolder,
            "tree: a rename is trimmed, and refused for no name, a name too long or no folder");
        tree.Create(new string('n', SceneRecords.MaxText));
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

    /// <summary>F (holding you, a spawn, a prop, a light, a camera, the default camera) with G inside (a spawn) and H inside G (a light).</summary>
    private static (SceneTree Tree, Guid F, Guid G, Guid H) Holding()
    {
        var tree = new SceneTree();
        var f = Make(tree, "F");
        var g = Make(tree, "G", f);
        var h = Make(tree, "H", g);
        foreach (var item in new[] { You, One, Sword, Key, Close, Default })
            tree.Move(SceneNode.Of(item), f);
        tree.Move(SceneNode.Of(Two), g);
        tree.Move(SceneNode.Of(Fill), h);
        var other = Make(tree, "Other");
        tree.Move(SceneNode.Of(SceneItem.Prop(9)), other);
        return (tree, f, g, h);
    }

    static void DeleteRules()
    {
        var (all, f, _, _) = Holding();
        var deleted = all.Delete(f, true);
        Assertions.Check(deleted.Problem == null && Same(deleted.Delete, One, Sword, Key, Close, Two, Fill),
            "delete: with its children, every spawn, prop, light and camera below is deleted, through the folders inside");
        Assertions.Check(!deleted.Delete.Contains(You) && !deleted.Delete.Contains(Default) && all.FolderOf(You) == null && all.FolderOf(Default) == null,
            "delete: your GPose character and the default camera are never deleted: they go to the top level");
        Assertions.Check(all.Count == 1 && all.Find(f) == null && all.Placed == 1 && all.FolderOf(SceneItem.Prop(9)) is { } kept && all.Find(kept)!.Name == "Other",
            "delete: the folder and every folder inside go; another folder and what it holds stay");

        var (keep, f2, g2, h2) = Holding();
        var returned = keep.Delete(f2, false);
        Assertions.Check(returned.Problem == null && returned.Delete.Count == 0 && keep.Find(f2) == null && keep.Find(g2) is { Parent: null } &&
                         keep.Find(h2)!.Parent == g2 && keep.FolderOf(Two) == g2 && keep.FolderOf(Fill) == h2,
            "delete: keeping what it holds deletes nothing; its folders go to the top level with what they hold");
        Assertions.Check(new[] { You, One, Sword, Key, Close, Default }.All(item => keep.FolderOf(item) == null) && keep.Roots.Contains(g2),
            "delete: its own items go to the top level");

        var (hidden, f3, _, _) = Holding();
        hidden.SetHidden(f3, true);
        var shown = hidden.Delete(f3, false);
        Assertions.Check(Same(shown.Show, You, One, Sword, Key, Two, Fill) && shown.Hide.Count == 0,
            "delete: a hidden folder's items are shown again once it goes, its folders' too (no camera: it draws nothing)");
        var (hiddenAll, f4, _, _) = Holding();
        hiddenAll.SetHidden(f4, true);
        var gone = hiddenAll.Delete(f4, true);
        Assertions.Check(Same(gone.Show, You) && Same(gone.Delete, One, Sword, Key, Close, Two, Fill),
            "delete: with its children, only what stays (your GPose character) is shown again; what is deleted isn't touched first");
        Assertions.Check(hiddenAll.Delete(f4, true).Problem == SceneTree.NoFolder && hiddenAll.Delete(Guid.NewGuid(), false).Problem == SceneTree.NoFolder,
            "delete: a folder that isn't there is refused");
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
        tree.Move(SceneNode.Of(Sword), c);
        var hid = tree.SetHidden(a, true);
        Assertions.Check(Same(hid.Hide, One, Sword) && hid.Show.Count == 0 && tree.HiddenByFolder(Sword) && tree.Hides(c) && tree.Find(a)!.Hidden && !tree.Find(c)!.Hidden,
            "hide: a folder's hide reaches every item below it, through the folders inside");
        Assertions.Check(tree.SetHidden(a, true) is { Hide.Count: 0, Show.Count: 0 }, "hide: hiding again asks nothing");
        Assertions.Check(Same(tree.Move(SceneNode.Of(Key), c).Hide, Key), "hide: an item moved later into a folder below a hidden one is hidden");
        var d = Make(tree, "D");
        tree.Move(SceneNode.Of(Fill), d);
        Assertions.Check(Same(tree.Move(SceneNode.Of(d), a).Hide, Fill) && tree.HiddenByFolder(Fill), "hide: a folder moved later into a hidden one has what it holds hidden");
        var e = Make(tree, "E", c);
        Assertions.Check(Same(tree.Move(SceneNode.Of(Two), e).Hide, Two), "hide: a folder made later inside a hidden one hides what goes into it");
        Assertions.Check(tree.Move(SceneNode.Of(Close), a) is { Hide.Count: 0, Show.Count: 0 } && tree.FolderOf(Close) == a, "hide: a camera moved in is in it, with nothing to hide");
        Assertions.Check(Same(tree.Move(SceneNode.Of(Key), null).Show, Key) && !tree.HiddenByFolder(Key), "hide: an item taken out of a hidden folder is shown again");
        Assertions.Check(tree.Move(SceneNode.Of(Sword), e) is { Hide.Count: 0, Show.Count: 0 }, "hide: a move between two hidden places asks nothing");
        Assertions.Check(tree.SetHidden(c, true) is { Hide.Count: 0, Show.Count: 0 }, "hide: hiding a folder that a folder above already hides asks nothing");
        var shown = tree.SetHidden(a, false);
        Assertions.Check(Same(shown.Show, One, Fill) && !tree.HiddenByFolder(One) && tree.HiddenByFolder(Sword) && tree.HiddenByFolder(Two),
            "hide: showing a folder shows what it holds, but not what a hidden folder inside still hides");
        Assertions.Check(Same(tree.SetHidden(c, false).Show, Sword, Two), "hide: showing the inner folder then shows what it holds");
        Assertions.Check(tree.SetHidden(Guid.NewGuid(), true).Problem == SceneTree.NoFolder, "hide: a folder that isn't there is refused");
        Assertions.Check(!tree.HiddenByFolder(You) && !tree.Hides(null), "hide: an item at the top level is never hidden by a folder");
    }

    static void PartsThatGo()
    {
        var tree = new SceneTree();
        var a = Make(tree, "A");
        foreach (var item in new[] { One, Sword, SceneItem.Prop(202), Close })
            tree.Move(SceneNode.Of(item), a);
        Assertions.Check(tree.Prune(item => item != Sword) == 1 && tree.FolderOf(Sword) == null && !tree.Find(a)!.Children.Contains(SceneNode.Of(Sword)),
            "tree: a prop that went leaves its folder");
        tree.Forget(202);
        Assertions.Check(tree.FolderOf(One) == null && tree.FolderOf(SceneItem.Prop(202)) == a && tree.FolderOf(Close) == a,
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
        var a = Make(tree, "Cast");
        var b = Make(tree, "Lights", a);
        tree.Move(SceneNode.Of(You), a, SceneNode.Of(b));
        tree.Move(SceneNode.Of(One), a, SceneNode.Of(b));
        tree.Move(SceneNode.Of(Key), b);
        tree.Move(SceneNode.Of(Default), b);
        tree.SetHidden(b, true);
        Guid you = Guid.NewGuid(), one = Guid.NewGuid(), key = Guid.NewGuid();
        var record = SceneTree.Record(tree.Folders, new Dictionary<SceneItem, Guid> { [You] = you, [One] = one, [Key] = key });
        Assertions.Check(record.Count == 2 && record[0] is { Name: "Cast", Parent: null, Hidden: false } && record[0].Id == a && record[0].Children.SequenceEqual([you, one, b]) &&
                         record[1] is { Name: "Lights", Hidden: true } && record[1].Parent == a && record[1].Id == b && record[1].Children.SequenceEqual([key]),
            "record: each folder with its id, name, parent and hide, its children by the scene's ids in order, a part the scene didn't keep (the default camera) left out");
    }

    static void Restores()
    {
        Guid group = Guid.NewGuid(), inner = Guid.NewGuid(), empty = Guid.NewGuid(), lost = Guid.NewGuid(), lostParent = Guid.NewGuid();
        Guid you = Guid.NewGuid(), one = Guid.NewGuid(), key = Guid.NewGuid(), notLoaded = Guid.NewGuid();
        SceneFolder[] scene =
        [
            new(group, "Group", null, true, [you, inner, one]),
            new(inner, "Inner", group, false, [key, notLoaded]),
            new(empty, "Empty", null, false, []),
            new(lostParent, "Lost parent", null, false, [lost]),
            new(lost, "Lost", lostParent, false, [notLoaded]),
        ];
        var items = new Dictionary<Guid, SceneItem> { [you] = You, [one] = One, [key] = Key };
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
                         i.Children.SequenceEqual([SceneNode.Of(Key)]),
            "restore: new ids, the parents and order kept, a child the load didn't make left out");
        Assertions.Check(tree.FolderOf(You) == g.Id && tree.Find(mine)!.Children.Count == 0, "restore: your GPose character moves into the scene's folder, out of the one it was in");
        Assertions.Check(Same(change.Hide, You, One, Key) && change.Show.Count == 0 && change.Delete.Count == 0,
            "restore: a hidden folder's hide carries down to what it holds, through its folders, on the load itself");
        var (again, _) = tree.Restore(scene, items);
        Assertions.Check(again == 3 && tree.Count == 7 && tree.Folders.Select(folder => folder.Id).Distinct().Count() == 7 && tree.FolderOf(You) == tree.Roots[^2],
            "restore: a scene loaded twice makes two sets of folders, no id twice; each part keeps one place, in the newest");
        var bad = new SceneTree();
        Assertions.Check(bad.Restore([new SceneFolder(Guid.NewGuid(), "  ", null, false, [])], items).Made == 0 && bad.Count == 0,
            "restore: a folder with no name isn't made");
    }
}
