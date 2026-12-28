namespace InstantPose.Game;

/// <summary>What a part of the Scene window is: your GPose character (object 201), a spawn of Instant Pose's, a prop, a light or a camera.</summary>
internal enum SceneItemKind
{
    You,
    Spawn,
    Prop,
    Light,
    Camera,
}

/// <summary>
/// The Scene window's groups that hold folders, in its order: a folder holds one group's parts only (your GPose character and the spawns are
/// actors). Saved in scene files by name.
/// </summary>
internal enum SceneGroup
{
    Cameras,
    Actors,
    Props,
    Lights,
}

/// <summary>
/// One part of the live session the Scene window shows: an actor by its object index and address (an identity key only: the game hands the same
/// slot out again at the same address), a prop, light or camera by its list's id (never another one's in the session; the default camera is 0).
/// </summary>
internal readonly record struct SceneItem(SceneItemKind Kind, int Id, nint Address = 0)
{
    public static SceneItem Actor(ActorId actor, bool you) => new(you ? SceneItemKind.You : SceneItemKind.Spawn, actor.ObjectIndex, actor.Address);

    public static SceneItem Prop(int id) => new(SceneItemKind.Prop, id);

    public static SceneItem Light(int id) => new(SceneItemKind.Light, id);

    public static SceneItem Camera(int id) => new(SceneItemKind.Camera, id);

    public bool IsActor => Kind is SceneItemKind.You or SceneItemKind.Spawn;

    /// <summary>The group whose folders may hold it.</summary>
    public SceneGroup Group => Kind switch
    {
        SceneItemKind.You or SceneItemKind.Spawn => SceneGroup.Actors,
        SceneItemKind.Prop => SceneGroup.Props,
        SceneItemKind.Light => SceneGroup.Lights,
        _ => SceneGroup.Cameras,
    };

    /// <summary>Whether a folder's delete may delete it: what Instant Pose made (its spawns, props, lights and cameras), never your GPose character or the default camera.</summary>
    public bool Deletable => Kind is SceneItemKind.Spawn or SceneItemKind.Prop or SceneItemKind.Light || Kind == SceneItemKind.Camera && Id != 0;

    /// <summary>Whether a folder's hide reaches it: every kind but a camera, which draws nothing.</summary>
    public bool Hideable => Kind != SceneItemKind.Camera;
}

/// <summary>A child of a folder, or a folder at the top level: a folder by its id, or an item.</summary>
internal readonly record struct SceneNode(Guid Folder, SceneItem Item)
{
    public bool IsFolder => Folder != Guid.Empty;

    public static SceneNode Of(Guid folder) => new(folder, default);

    public static SceneNode Of(SceneItem item) => new(Guid.Empty, item);
}

/// <summary>
/// A folder of the tree as it is now: its name, its parent folder (null at the top level of its group), its own hide switch, its children in
/// order, and the group whose parts it holds.
/// </summary>
internal sealed record SceneTreeFolder(Guid Id, string Name, Guid? Parent, bool Hidden, IReadOnlyList<SceneNode> Children, SceneGroup Kind);

/// <summary>
/// What a change of the tree asks of the game: why it was refused (nothing changed then), the items a folder's hide now reaches or no longer
/// reaches, and the items a folder's delete deletes.
/// </summary>
internal sealed record SceneTreeChange(string? Problem, IReadOnlyList<SceneItem> Hide, IReadOnlyList<SceneItem> Show, IReadOnlyList<SceneItem> Delete)
{
    public static readonly SceneTreeChange None = new(null, [], [], []);

    public static SceneTreeChange Refused(string why) => new(why, [], [], []);
}

/// <summary>
/// The Scene window's folders (p8-map row P8.4, decision 5; one group each since U2): a second view over the actor, prop, light and camera
/// lists, which keep their own order and editors. Only the folders and what each holds are kept, its children in order (folders and items
/// mixed); an item in no folder is at the top level of its group. Each folder holds one group's parts (<see cref="SceneGroup"/>) and folders of
/// the same group: a move or a new folder of another group is refused. A move puts an item or folder in a folder (or the top level) before a
/// sibling or at the end, and refuses a folder moved into itself or below itself. A folder's hide reaches every item below it, through folders, including what is moved in later: each
/// change returns the items whose folder hide it switched on or off (an item hidden by its folder stays so wherever below it goes), so the game
/// side hides or shows exactly those, Brio's <c>FolderCapability</c> design (GPL-3.0) without its hide applied only at the toggle. A delete
/// either returns what the folder holds to the top level (its folders with their contents) or deletes the folders below and every item below
/// that Instant Pose made (<see cref="SceneItem.Deletable"/>), the rest (your GPose character, the default camera) going to the top level;
/// Ktisis's <c>FolderEntity</c> dissolve and delete (GPL-3.0), design only. An item that goes is forgotten (<see cref="Prune"/>,
/// <see cref="Forget"/>). Session only: cleared when GPose ends, saved in scenes (<see cref="Record"/>) and made again by a load
/// (<see cref="Restore"/>), which splits a folder of an older scene that holds several groups' parts into one folder per group. No game
/// access: the offline tests compile this file. Framework thread only.
/// </summary>
internal sealed class SceneTree
{
    public const string NoFolder = "There is no such folder.";
    public const string Cycle = "A folder can't go inside itself or a folder inside it.";
    public const string OtherGroup = "A folder holds one kind of item: actors, cameras, props or lights.";
    public static readonly string TooDeep = $"Folders can be at most {SceneRecords.MaxFolderDepth} levels deep.";

    private sealed class Folder(Guid id, string name, SceneGroup kind)
    {
        public readonly Guid Id = id;
        public readonly SceneGroup Kind = kind;
        public readonly List<SceneNode> Children = [];
        public string Name = name;
        public Guid? Parent;
        public bool Hidden;
    }

    private readonly Dictionary<Guid, Folder> folders = [];
    // The folders at the top level, in order; items at the top level are in no folder and keep their lists' order.
    private readonly List<Guid> roots = [];
    // Each item in a folder, with its folder.
    private readonly Dictionary<SceneItem, Guid> placed = [];

    public int Count => folders.Count;

    /// <summary>How many items are in a folder.</summary>
    public int Placed => placed.Count;

    public IReadOnlyList<Guid> Roots => [.. roots];

    /// <summary>Every folder, each before what it holds, in the tree's order.</summary>
    public IReadOnlyList<SceneTreeFolder> Folders
    {
        get
        {
            var list = new List<SceneTreeFolder>(folders.Count);
            foreach (var root in roots)
                Walk(folders[root], list);
            return list;
        }
    }

    public SceneTreeFolder? Find(Guid id) => folders.TryGetValue(id, out var folder) ? View(folder) : null;

    /// <summary>The folder the item is in; null at the top level.</summary>
    public Guid? FolderOf(SceneItem item) => placed.TryGetValue(item, out var id) ? id : null;

    /// <summary>Lights outside user folders. The stage's get a collapsible folder in the list only, so it never enters saves or undo.</summary>
    public IEnumerable<LightView> UnfiledLights(IReadOnlyList<LightView> lights, bool stage) =>
        lights.Where(light => light.Stage == stage && FolderOf(SceneItem.Light(light.Id)) == null);

    /// <summary>Whether a folder hides the item: its folder or one above it has its hide on.</summary>
    public bool HiddenByFolder(SceneItem item) => placed.TryGetValue(item, out var id) && Hides(id);

    /// <summary>Whether the folder's hide is on, or that of a folder above it.</summary>
    public bool Hides(Guid? folder)
    {
        for (var at = folder; at is { } id && folders.TryGetValue(id, out var above); at = above.Parent)
            if (above.Hidden)
                return true;
        return false;
    }

    /// <summary>Every item below the folder, through the folders in it.</summary>
    public IReadOnlyList<SceneItem> ItemsIn(Guid folder)
    {
        var items = new List<SceneItem>();
        if (folders.TryGetValue(folder, out var found))
            Collect(found, items, null);
        return items;
    }

    /// <summary>Why the name can't be a folder's, or null: a folder needs a name of at most <see cref="SceneRecords.MaxText"/> characters.</summary>
    public static string? NameProblem(string? name) =>
        string.IsNullOrWhiteSpace(name) ? "A folder needs a name."
        : name.Trim().Length > SceneRecords.MaxText ? $"A folder's name is at most {SceneRecords.MaxText} characters."
        : null;

    /// <summary>
    /// A new empty folder of the group at the end of <paramref name="parent"/> (the top level when null), which must be of the same group and not
    /// at the last level (<see cref="SceneRecords.MaxFolderDepth"/>). Its id, or null with why not.
    /// </summary>
    public (Guid? Folder, string? Problem) Create(string name, SceneGroup kind, Guid? parent = null)
    {
        if (NameProblem(name) is { } why)
            return (null, why);
        if (parent is { } above && !folders.ContainsKey(above))
            return (null, NoFolder);
        if (parent is { } holder && folders[holder].Kind != kind)
            return (null, OtherGroup);
        if (Depth(parent) >= SceneRecords.MaxFolderDepth)
            return (null, TooDeep);
        var folder = new Folder(Guid.NewGuid(), name.Trim(), kind);
        folders[folder.Id] = folder;
        Attach(SceneNode.Of(folder.Id), parent, null);
        return (folder.Id, null);
    }

    /// <summary>Renames the folder (trimmed). Why not, or null.</summary>
    public string? Rename(Guid id, string name)
    {
        if (!folders.TryGetValue(id, out var folder))
            return NoFolder;
        if (NameProblem(name) is { } why)
            return why;
        folder.Name = name.Trim();
        return null;
    }

    /// <summary>
    /// Moves the item or folder into <paramref name="into"/> (the top level when null), before <paramref name="before"/> when that is a child
    /// there, else at the end (an item at the top level has no place among the folders: it follows its list). Refused for a folder that isn't
    /// there or would go inside itself or a folder inside it, for a folder of another group, and for one that would put folders below
    /// <see cref="SceneRecords.MaxFolderDepth"/> levels. The items whose folder hide the move switched on or off.
    /// </summary>
    public SceneTreeChange Move(SceneNode node, Guid? into, SceneNode? before = null)
    {
        if (into is { } target && !folders.ContainsKey(target))
            return SceneTreeChange.Refused(NoFolder);
        if (node.IsFolder)
        {
            if (!folders.ContainsKey(node.Folder))
                return SceneTreeChange.Refused(NoFolder);
            for (var at = into; at is { } id; at = folders[id].Parent)
                if (id == node.Folder)
                    return SceneTreeChange.Refused(Cycle);
        }
        if (into is { } holder && folders[holder].Kind != (node.IsFolder ? folders[node.Folder].Kind : node.Item.Group))
            return SceneTreeChange.Refused(OtherGroup);
        if (node.IsFolder && Depth(into) + Height(folders[node.Folder]) > SceneRecords.MaxFolderDepth)
            return SceneTreeChange.Refused(TooDeep);
        if (before == node)
            return SceneTreeChange.None;
        var was = Before(node.IsFolder ? ItemsIn(node.Folder) : [node.Item]);
        Detach(node);
        Attach(node, into, before);
        return Changed(was);
    }

    /// <summary>Turns the folder's hide on or off. The items whose folder hide that switched (none below a folder above that hides them anyway).</summary>
    public SceneTreeChange SetHidden(Guid id, bool hidden)
    {
        if (!folders.TryGetValue(id, out var folder))
            return SceneTreeChange.Refused(NoFolder);
        var was = Before(ItemsIn(id));
        folder.Hidden = hidden;
        return Changed(was);
    }

    /// <summary>
    /// Deletes the folder. Without <paramref name="children"/> what it holds goes to the top level, its folders with what they hold. With them
    /// its folders go too, and every item below that Instant Pose made is returned to delete; the others (your GPose character, the default
    /// camera, and what <paramref name="kept"/> holds back: a GPose Together stand-in) go to the top level. The items whose folder hide that
    /// switched off, and the items to delete.
    /// </summary>
    public SceneTreeChange Delete(Guid id, bool children, Func<SceneItem, bool>? kept = null)
    {
        if (!folders.TryGetValue(id, out var folder))
            return SceneTreeChange.Refused(NoFolder);
        var below = ItemsIn(id);
        var deleted = children ? below.Where(item => Deletes(item, kept)).ToList() : [];
        var was = Before(below.Except(deleted));
        Detach(SceneNode.Of(id));
        if (children)
        {
            var gone = new List<Folder>();
            Collect(folder, [], gone);
            foreach (var item in below)
                placed.Remove(item);
            foreach (var each in gone)
                folders.Remove(each.Id);
        }
        else
        {
            foreach (var child in folder.Children)
            {
                if (child.IsFolder)
                {
                    folders[child.Folder].Parent = null;
                    roots.Add(child.Folder);
                }
                else
                    placed.Remove(child.Item);
            }
            folders.Remove(id);
        }
        var change = Changed(was);
        return change with { Delete = deleted };
    }

    /// <summary>How many items below the folder its delete with children would delete (<see cref="Delete"/>, the same <paramref name="kept"/>).</summary>
    public int Deletes(Guid id, Func<SceneItem, bool>? kept = null) => ItemsIn(id).Count(item => Deletes(item, kept));

    private static bool Deletes(SceneItem item, Func<SceneItem, bool>? kept) => item.Deletable && kept?.Invoke(item) != true;

    /// <summary>Forgets every item <paramref name="live"/> doesn't find, as when its prop, light, camera or actor went. How many went.</summary>
    public int Prune(Func<SceneItem, bool> live)
    {
        var gone = placed.Keys.Where(item => !live(item)).ToList();
        foreach (var item in gone)
            Remove(item);
        return gone.Count;
    }

    /// <summary>The tracker dropped the actor at the index: it leaves its folder, so the next actor at the index and address isn't in it.</summary>
    public void Forget(int objectIndex) => Prune(item => !item.IsActor || item.Id != objectIndex);

    /// <summary>GPose ended: every folder goes.</summary>
    public void Clear()
    {
        folders.Clear();
        roots.Clear();
        placed.Clear();
    }

    /// <summary>
    /// The folders as a scene keeps them (<see cref="SceneFolder"/>), each with its id, name, parent, hide, children and group: an item by the id
    /// the scene gave it in <paramref name="ids"/>, one the scene didn't keep (another plugin's actor, the default camera, a part left out) left out.
    /// </summary>
    public static IReadOnlyList<SceneFolder> Record(IReadOnlyList<SceneTreeFolder> tree, IReadOnlyDictionary<SceneItem, Guid> ids) =>
    [
        .. tree.Select(folder => new SceneFolder(folder.Id, folder.Name, folder.Parent, folder.Hidden,
            [.. folder.Children.Where(child => child.IsFolder || ids.ContainsKey(child.Item)).Select(child => child.IsFolder ? child.Folder : ids[child.Item])], folder.Kind)),
    ];

    /// <summary>
    /// A scene's folders made again (a load), with new ids so a scene loaded twice makes two sets, after the folders there. A folder is made
    /// once for each group whose parts it holds now, through the folders in it: an older scene's folder can hold several groups' parts, and is
    /// split into one folder per group, each with its name and hide. An empty folder is made once, in its saved group; one with none (an older
    /// file's, or one whose items were all left out when the file was read) goes with the folder above it: the first saved group up the
    /// parents, else the first group (in the groups' order) the nearest of them holds, else actors at the top level; the folders on the way are
    /// made in that group too. Each item the load made or posed for a scene id in <paramref name="items"/> goes in its folder's piece of its group, out of any it
    /// was in (your GPose character has one place); a child the load didn't make is left out, and a folder that held parts in the scene but holds
    /// nothing now, below it either, isn't made. A piece goes in its parent's piece of the same group, else to the top level. A folder's hide
    /// carries down to what it holds. How many of the scene's folders were made (a split one counts once), and the items whose folder hide that
    /// switched; <paramref name="ids"/>, when given, gets each folder made by its scene id and group (a lighting setup centre goes on its Lights piece).
    /// </summary>
    public (int Made, SceneTreeChange Change) Restore(IReadOnlyList<SceneFolder> scene, IReadOnlyDictionary<Guid, SceneItem> items,
        IDictionary<(Guid Source, SceneGroup Group), Guid>? ids = null)
    {
        var byId = new Dictionary<Guid, SceneFolder>();
        foreach (var folder in scene)
            byId.TryAdd(folder.Id, folder);
        // The groups each folder holds parts of now, through the folders in it: none when all its parts stayed out. An empty folder with no
        // group holds none yet: it takes one from the folders above it, below.
        var groups = new Dictionary<Guid, HashSet<SceneGroup>>();
        HashSet<SceneGroup> Groups(SceneFolder folder, int depth)
        {
            if (groups.TryGetValue(folder.Id, out var found))
                return found;
            var held = groups[folder.Id] = [];
            if (depth > byId.Count)
                return held;
            if (folder.Children.Count == 0 && folder.Kind is { } saved)
                held.Add(saved);
            foreach (var child in folder.Children)
            {
                if (items.TryGetValue(child, out var item))
                    held.Add(item.Group);
                else if (byId.TryGetValue(child, out var below) && below.Parent == folder.Id)
                    held.UnionWith(Groups(below, depth + 1));
            }
            return held;
        }
        foreach (var folder in byId.Values)
            Groups(folder, 0);
        // The parent that lists the folder as its child, or null at the top level.
        SceneFolder? Above(SceneFolder folder) =>
            folder.Parent is { } parent && byId.TryGetValue(parent, out var above) && above.Children.Contains(folder.Id) ? above : null;
        var own = groups.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray());
        foreach (var loose in byId.Values.Where(folder => folder.Children.Count == 0 && folder.Kind == null))
        {
            // Up the parents to the first with a group, every folder on the way (that one too) made in it.
            var path = new List<SceneFolder> { loose };
            SceneGroup? group = null;
            for (var at = Above(loose); at != null && group == null && path.Count <= byId.Count; at = Above(at))
            {
                group = at.Kind ?? (own[at.Id].Length > 0 ? own[at.Id].Min() : null);
                path.Add(at);
            }
            foreach (var folder in path)
                groups[folder.Id].Add(group ?? SceneGroup.Actors);
        }
        var made = new Dictionary<(Guid Source, SceneGroup Group), Folder>();
        var count = 0;
        foreach (var folder in byId.Values)
        {
            var held = groups[folder.Id];
            if (held.Count == 0 || NameProblem(folder.Name) != null)
                continue;
            count++;
            foreach (var group in held)
                made[(folder.Id, group)] = new Folder(Guid.NewGuid(), folder.Name.Trim(), group) { Hidden = folder.Hidden };
        }

        var moved = items.Values.Distinct().ToList();
        var was = Before(moved);
        foreach (var (key, folder) in made)
        {
            folders[folder.Id] = folder;
            if (ids != null)
                ids[key] = folder.Id;
        }
        foreach (var source in byId.Values)
        {
            foreach (var group in Enum.GetValues<SceneGroup>())
            {
                if (!made.TryGetValue((source.Id, group), out var folder))
                    continue;
                if (source.Parent is { } parent && made.TryGetValue((parent, group), out var above) && byId[parent].Children.Contains(source.Id))
                    folder.Parent = above.Id;
                else
                    roots.Add(folder.Id);
                foreach (var child in source.Children)
                {
                    if (made.TryGetValue((child, group), out var inner))
                        folder.Children.Add(SceneNode.Of(inner.Id));
                    else if (items.TryGetValue(child, out var item) && item.Group == group)
                    {
                        Remove(item);
                        folder.Children.Add(SceneNode.Of(item));
                        placed[item] = folder.Id;
                    }
                }
            }
        }
        return (count, Changed(was));
    }

    /// <summary>
    /// Undo and redo: every folder of the <paramref name="groups"/> replaced by <paramref name="saved"/> (<see cref="Folders"/> as they were, each
    /// before what it holds), with their ids, names, hides and order; the other groups' folders stay. An item <paramref name="live"/> doesn't find
    /// is left out. Hides and shows nothing: each item's own state is put back with it.
    /// </summary>
    public void PutBack(IReadOnlyList<SceneTreeFolder> saved, IReadOnlySet<SceneGroup> groups, Func<SceneItem, bool> live)
    {
        roots.RemoveAll(id => groups.Contains(folders[id].Kind));
        foreach (var folder in folders.Values.Where(folder => groups.Contains(folder.Kind)).ToArray())
        {
            folders.Remove(folder.Id);
            foreach (var child in folder.Children.Where(child => !child.IsFolder))
                placed.Remove(child.Item);
        }
        foreach (var each in saved)
        {
            var folder = folders[each.Id] = new Folder(each.Id, each.Name, each.Kind) { Parent = each.Parent, Hidden = each.Hidden };
            if (each.Parent == null)
                roots.Add(each.Id);
            foreach (var child in each.Children.Where(child => child.IsFolder || live(child.Item)))
            {
                folder.Children.Add(child);
                if (!child.IsFolder)
                    placed[child.Item] = each.Id;
            }
        }
    }

    // ---- Helpers ----

    private static SceneTreeFolder View(Folder folder) => new(folder.Id, folder.Name, folder.Parent, folder.Hidden, [.. folder.Children], folder.Kind);

    private void Walk(Folder folder, List<SceneTreeFolder> list)
    {
        list.Add(View(folder));
        foreach (var child in folder.Children)
            if (child.IsFolder)
                Walk(folders[child.Folder], list);
    }

    /// <summary>The folder's level: 1 at the top level, 0 for no folder.</summary>
    private int Depth(Guid? folder)
    {
        var depth = 0;
        for (var at = folder; at is { } id; at = folders[id].Parent)
            depth++;
        return depth;
    }

    /// <summary>The levels of folders from the folder down, itself included.</summary>
    private int Height(Folder folder) => 1 + folder.Children.Where(child => child.IsFolder).Select(child => Height(folders[child.Folder])).DefaultIfEmpty().Max();

    /// <summary>The items below the folder into <paramref name="items"/>, and the folder with every folder below it into <paramref name="below"/>.</summary>
    private void Collect(Folder folder, List<SceneItem> items, List<Folder>? below)
    {
        below?.Add(folder);
        foreach (var child in folder.Children)
        {
            if (child.IsFolder)
                Collect(folders[child.Folder], items, below);
            else
                items.Add(child.Item);
        }
    }

    /// <summary>Takes the item out of its folder.</summary>
    private void Remove(SceneItem item)
    {
        if (placed.Remove(item, out var id))
            folders[id].Children.Remove(SceneNode.Of(item));
    }

    private void Detach(SceneNode node)
    {
        if (!node.IsFolder)
        {
            Remove(node.Item);
            return;
        }
        var folder = folders[node.Folder];
        if (folder.Parent is { } parent)
            folders[parent].Children.Remove(node);
        else
            roots.Remove(node.Folder);
        folder.Parent = null;
    }

    private void Attach(SceneNode node, Guid? into, SceneNode? before)
    {
        if (into is not { } id)
        {
            if (!node.IsFolder)
                return;
            var at = before is { IsFolder: true } next ? roots.IndexOf(next.Folder) : -1;
            roots.Insert(at >= 0 ? at : roots.Count, node.Folder);
            return;
        }
        var children = folders[id].Children;
        var index = before is { } sibling ? children.IndexOf(sibling) : -1;
        children.Insert(index >= 0 ? index : children.Count, node);
        if (node.IsFolder)
            folders[node.Folder].Parent = id;
        else
            placed[node.Item] = id;
    }

    private List<(SceneItem Item, bool Hidden)> Before(IEnumerable<SceneItem> items) => [.. items.Where(item => item.Hideable).Select(item => (item, HiddenByFolder(item)))];

    /// <summary>The items whose folder hide is now on where it was off (to hide) or off where it was on (to show).</summary>
    private SceneTreeChange Changed(List<(SceneItem Item, bool Hidden)> before)
    {
        var hide = new List<SceneItem>();
        var show = new List<SceneItem>();
        foreach (var (item, was) in before)
        {
            var now = HiddenByFolder(item);
            if (now && !was)
                hide.Add(item);
            else if (!now && was)
                show.Add(item);
        }
        return new SceneTreeChange(null, hide, show, []);
    }
}
