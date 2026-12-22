using System.Numerics;

namespace InstantPose.Game;

/// <summary>
/// A Lights folder's centre (lighting-setups-map section 3, "The group"): where the setup stands (the subject's head when it was set), its front
/// as the yaw then (radians), and the three controls as they stand now: Size and Strength as multiples (1 at the start), Turn in degrees (0 at
/// the start). <paramref name="Subject"/> is the actor it was set on, for Move to actor; null when none.
/// </summary>
internal sealed record LightSetupGroup(Vector3 Centre, float Yaw, float Size, float Turn, float Strength, ActorId? Subject)
{
    /// <summary>The front as it stands: the yaw plus the Turn, in radians.</summary>
    public float Front => Yaw + LightSetupMath.Radians(Turn);
}

/// <summary>
/// The Lights folders that have a centre (lighting-setups-map L2), kept beside the folder by its id for this session only: dropped when the
/// folder goes (<see cref="Prune"/>), on GPose end and on unload (<see cref="Clear"/>). Placing a setup (<see cref="Place"/>) makes each light
/// through <see cref="LightList.Load"/>, then a folder named for the setup with every light moved into it, all or nothing: a light that can't be
/// made, or a folder that can't be made or filled, deletes the lights already made and the folder, and says why; a light made with a problem (a
/// texture, a turn off) stays, with the note. The controls act on whichever lights the folder holds when they move (through the folders in
/// it), on their values as they are now, about the centre (<see cref="LightSetupMath"/>), so a light moved by hand keeps its change. A folder
/// inside it with a centre of its own has that centre moved, turned or scaled about the outer centre with its lights, its Size by the same ratio
/// (unheld, so its own saving still divides its lights by what they were scaled by) and its yaw turned by the same change, so it never goes
/// stale. Saving (<see cref="Capture"/>) takes the folder's lights into the frame of the centre and the front as it stands, positions and ranges
/// divided by the Size and intensities by the Size to the power of their falloff type plus one, the Strength left in them. A scene load gives a folder its saved centre whole (<see cref="Restore"/>). No game access: the
/// offline tests compile this file. Framework thread only.
/// </summary>
internal sealed class LightSetupGroups(LightList lights, SceneTree tree)
{
    public const string NoCentre = "This folder has no centre yet. Use Set centre first.";
    public const string NotLights = "Only a lights folder can hold a lighting setup.";
    public const string NoLights = "This folder holds no lights.";

    private readonly Dictionary<Guid, LightSetupGroup> groups = [];

    public int Count => groups.Count;

    /// <summary>Every folder's centre, by the folder's id.</summary>
    public IReadOnlyDictionary<Guid, LightSetupGroup> All => groups;

    public LightSetupGroup? Find(Guid folder) => groups.GetValueOrDefault(folder);

    /// <summary>Whether the Scene window picks the folder for the main window to edit: a Lights folder only (lighting-setups-map L3).</summary>
    public static bool Pickable(SceneTreeFolder folder) => folder.Kind == SceneGroup.Lights;

    /// <summary>
    /// Why the folder panel's controls (Size, Turn, Strength, Turn to camera, Move to actor, Save) are off, or null when they work: the folder
    /// is gone, isn't a Lights folder, or has no centre yet.
    /// </summary>
    public string? ControlsOff(Guid folder) =>
        tree.Find(folder) is not { } found ? SceneTree.NoFolder : !Pickable(found) ? NotLights : groups.ContainsKey(folder) ? null : NoCentre;

    /// <summary>
    /// Gives a Lights folder <paramref name="group"/> whole, its lights left where they are: a scene load's saved centre and controls, placed
    /// in the world. Why not, or null.
    /// </summary>
    public string? Restore(Guid folder, LightSetupGroup group)
    {
        if (tree.Find(folder) is not { } found)
            return SceneTree.NoFolder;
        if (!Pickable(found))
            return NotLights;
        groups[folder] = group;
        return null;
    }

    /// <summary>
    /// Why a light, by its id, is another GPose Together member's to edit now (their soft lock), or null; null while Together isn't running.
    /// The controls skip such a light and say so.
    /// </summary>
    public Func<int, string?>? HeldBy { get; set; }

    /// <summary>Why the folder's controls are off for you now: another GPose Together member editing one of its lights (the first one's refusal), or null.</summary>
    public string? Held(Guid folder) => HeldBy is { } held ? Lights(folder).Select(held).FirstOrDefault(why => why != null) : null;

    /// <summary>The ids of the lights the folder holds now, through the folders in it.</summary>
    public IReadOnlyList<int> Lights(Guid folder) => [.. tree.ItemsIn(folder).Where(item => item.Kind == SceneItemKind.Light).Select(item => item.Id)];

    /// <summary>
    /// Places <paramref name="setup"/> in the frame at <paramref name="centre"/> facing <paramref name="yaw"/> (Size 1): each light made with its
    /// name as its label, then a Lights folder named for the setup at the top level with the lights in it, which gets the centre with
    /// <paramref name="subject"/>. The folder, or null with why (nothing left behind); and the notes of lights made with a problem.
    /// </summary>
    public (Guid? Folder, string? Problem, string? Note) Place(LightSetupRecord setup, Vector3 centre, float yaw, ActorId? subject)
    {
        if (LightSetupRecords.Problem(setup) is { } bad)
            return (null, bad, null);
        var made = new List<int>();
        var notes = new List<string>();
        foreach (var light in setup.Lights)
        {
            var (view, problem) = lights.Load(LightSetupMath.Place(light.Values, centre, yaw, 1), light.Visible, light.Name, light.Gobo, fixture: light.Fixture);
            if (view == null)
            {
                Undo(made, null);
                return (null, $"Couldn't place {setup.Name}: {problem ?? "a light couldn't be made."}", null);
            }
            made.Add(view.Id);
            if (problem != null)
                notes.Add(problem.StartsWith(view.Label, StringComparison.Ordinal) ? problem : $"{view.Label}: {problem}");
        }
        var (folder, refused) = tree.Create(setup.Name, SceneGroup.Lights);
        if (folder is not { } id)
        {
            Undo(made, null);
            return (null, $"Couldn't place {setup.Name}: {refused}", null);
        }
        foreach (var light in made)
        {
            if (tree.Move(SceneNode.Of(SceneItem.Light(light)), id).Problem is { } moved)
            {
                Undo(made, id);
                return (null, $"Couldn't place {setup.Name}: {moved}", null);
            }
        }
        groups[id] = new LightSetupGroup(centre, yaw, 1, 0, 1, subject);
        return (id, null, notes.Count > 0 ? string.Join(" ", notes) : null);
    }

    /// <summary>
    /// Gives a Lights folder a centre at <paramref name="centre"/> facing <paramref name="yaw"/>, set on <paramref name="subject"/>: a new frame
    /// for its lights as they are, so the controls start again at Size 1, Turn 0 and Strength 1. Why not, or null.
    /// </summary>
    public string? SetCentre(Guid folder, Vector3 centre, float yaw, ActorId? subject)
    {
        if (tree.Find(folder) is not { } found)
            return SceneTree.NoFolder;
        if (found.Kind != SceneGroup.Lights)
            return NotLights;
        groups[folder] = new LightSetupGroup(centre, yaw, 1, 0, 1, subject);
        return null;
    }

    /// <summary>
    /// Size to <paramref name="size"/> (held to 0.25 to 4): the lights' positions about the centre and their ranges by the ratio to the Size
    /// before, their intensities by the ratio to the power of their falloff type plus one (<see cref="LightSetupMath.Scale"/>). Why not, or null.
    /// </summary>
    public string? SetSize(Guid folder, float size)
    {
        if (Get(folder, out var group) is { } why)
            return why;
        size = LightSetupMath.ClampSize(size);
        var ratio = size / group.Size;
        groups[folder] = group with { Size = size };
        Follow(folder, inner => inner with { Centre = group.Centre + (inner.Centre - group.Centre) * ratio, Size = inner.Size * ratio });
        return Apply(folder, values => LightSetupMath.Scale(values, group.Centre, ratio));
    }

    /// <summary>Turn to <paramref name="degrees"/> (held to -180 to 180): the lights turned about the centre's vertical axis by the change. Why not, or null.</summary>
    public string? SetTurn(Guid folder, float degrees)
    {
        if (Get(folder, out var group) is { } why)
            return why;
        degrees = LightSetupMath.ClampTurn(degrees);
        var change = LightSetupMath.Radians(degrees - group.Turn);
        groups[folder] = group with { Turn = degrees };
        Follow(folder, inner => Turned(inner, group.Centre, change));
        return Apply(folder, values => LightSetupMath.Rotate(values, group.Centre, change));
    }

    /// <summary>Strength to <paramref name="strength"/> (held to 0.05 to 10): the lights' intensities by the ratio to the Strength before. Why not, or null.</summary>
    public string? SetStrength(Guid folder, float strength)
    {
        if (Get(folder, out var group) is { } why)
            return why;
        strength = LightSetupMath.ClampStrength(strength);
        var ratio = strength / group.Strength;
        groups[folder] = group with { Strength = strength };
        return Apply(folder, values => LightSetupMath.Brighten(values, ratio));
    }

    /// <summary>Turn to camera: the front read again as <paramref name="yaw"/>; the lights turned about the centre by the change from the yaw before. Why not, or null.</summary>
    public string? TurnTo(Guid folder, float yaw)
    {
        if (Get(folder, out var group) is { } why)
            return why;
        var change = CameraMaths.Wrap(yaw - group.Yaw);
        groups[folder] = group with { Yaw = CameraMaths.Wrap(yaw) };
        Follow(folder, inner => Turned(inner, group.Centre, change));
        return Apply(folder, values => LightSetupMath.Rotate(values, group.Centre, change));
    }

    /// <summary>Move to actor: the centre read again as <paramref name="centre"/> on <paramref name="subject"/>; the lights shifted by the change. Why not, or null.</summary>
    public string? MoveTo(Guid folder, Vector3 centre, ActorId? subject)
    {
        if (Get(folder, out var group) is { } why)
            return why;
        var by = centre - group.Centre;
        groups[folder] = group with { Centre = centre, Subject = subject };
        Follow(folder, inner => inner with { Centre = inner.Centre + by });
        return Apply(folder, values => values with { Position = values.Position + by });
    }

    /// <summary>
    /// The folder's lights as a setup named <paramref name="name"/>: each light (its label its name, on or off, its texture) in the frame of the
    /// centre and the front as it stands, positions and ranges divided by the Size and intensities by Size^(n+1) for falloff type n (the Strength left in
    /// them), so the setup is saved as it would look at Size 1. The setup, or null with why: no
    /// centre, no lights or more than eight, or values a setup can't hold.
    /// </summary>
    public (LightSetupRecord? Setup, string? Problem) Capture(Guid folder, string name, string description)
    {
        if (Get(folder, out var group) is { } why)
            return (null, why);
        var records = new List<LightRecord>();
        foreach (var id in Lights(folder))
        {
            // A studio set's matching light belongs to the set, a duty stage's light to the stage: never saved in a setup.
            if (lights.Find(id) is not { Unsaved: false } view || lights.Read(id) is not { } read)
                continue;
            // Made as any record from a light is: the scale held to the record's range, the fixture kept while it matches (the frame changes no field it checks).
            records.Add(LightRecords.From(view.Label, LightSetupMath.Capture(read.Values, group.Centre, group.Front, group.Size), !view.Hidden, CameraAnchor.None,
                Vector3.Zero, view.Gobo, view.Fixture));
        }
        if (records.Count == 0)
            return (null, NoLights);
        if (records.Count > LightSetupRecords.MaxLights)
            return (null, $"A lighting setup holds up to {LightSetupRecords.MaxLights} lights; this folder has {records.Count}.");
        var setup = new LightSetupRecord(name.Trim(), description.Trim(), records);
        return LightSetupRecords.Problem(setup) is { } refused ? (null, $"Couldn't save the lighting setup: {refused}") : (setup, null);
    }

    /// <summary>Undo and redo: every centre replaced by <paramref name="saved"/>, those whose folder isn't there left out; no light is moved.</summary>
    public void PutBack(IEnumerable<KeyValuePair<Guid, LightSetupGroup>> saved)
    {
        groups.Clear();
        foreach (var (folder, group) in saved)
            if (tree.Find(folder) != null)
                groups[folder] = group;
    }

    /// <summary>Drops the centres of folders that are gone. How many.</summary>
    public int Prune()
    {
        var gone = groups.Keys.Where(folder => tree.Find(folder) == null).ToList();
        foreach (var folder in gone)
            groups.Remove(folder);
        return gone.Count;
    }

    /// <summary>GPose ended or the plugin unloads: every centre goes.</summary>
    public void Clear() => groups.Clear();

    /// <summary>The folder's centre, or why it has none.</summary>
    private string? Get(Guid folder, out LightSetupGroup group)
    {
        group = null!;
        if (tree.Find(folder) == null)
        {
            groups.Remove(folder);
            return SceneTree.NoFolder;
        }
        if (groups.GetValueOrDefault(folder) is not { } found)
            return NoCentre;
        group = found;
        return null;
    }

    /// <summary>
    /// Changes the centre of every folder inside <paramref name="folder"/> (at any depth) that has one, as the outer control moves its lights.
    /// </summary>
    private void Follow(Guid folder, Func<LightSetupGroup, LightSetupGroup> change)
    {
        var below = new List<Guid>();
        Inner(folder, below, 0);
        foreach (var inner in below)
            if (groups.GetValueOrDefault(inner) is { } group)
                groups[inner] = change(group);
    }

    /// <summary>The folders inside <paramref name="folder"/>, through the folders in it, into <paramref name="below"/>.</summary>
    private void Inner(Guid folder, List<Guid> below, int depth)
    {
        if (depth > tree.Count || tree.Find(folder) is not { } found)
            return;
        foreach (var child in found.Children.Where(child => child.IsFolder))
        {
            below.Add(child.Folder);
            Inner(child.Folder, below, depth + 1);
        }
    }

    /// <summary>An inner centre turned with its lights by <paramref name="radians"/> about the outer centre's vertical axis: its place and its yaw.</summary>
    private static LightSetupGroup Turned(LightSetupGroup inner, Vector3 centre, float radians) => inner with
    {
        Centre = centre + Vector3.Transform(inner.Centre - centre, ScenePlacement.Turn(radians)),
        Yaw = CameraMaths.Wrap(inner.Yaw + radians),
    };

    /// <summary>
    /// Writes <paramref name="change"/> of each light the folder holds now, read as it is: its position, turn, intensity and (but a world
    /// light's) range. A light gone is skipped, and one another GPose Together member is editing (<see cref="HeldBy"/>), said. The problems
    /// joined, or null.
    /// </summary>
    private string? Apply(Guid folder, Func<LightValues, LightValues> change)
    {
        var problems = new List<string>();
        foreach (var id in Lights(folder))
        {
            if (lights.Read(id) is not { } read)
                continue;
            if (HeldBy?.Invoke(id) is { } held)
            {
                problems.Add($"{lights.Find(id)?.Label ?? $"Light {id}"} was skipped: {held}");
                continue;
            }
            var fields = LightFields.Position | LightFields.Rotation | LightFields.Intensity;
            if (LightSetupMath.Ranged(read.Values.LightShape))
                fields |= LightFields.Range;
            if (lights.Set(id, change(read.Values), fields) is { } why)
                problems.Add(why);
        }
        return problems.Count > 0 ? string.Join(" ", problems) : null;
    }

    /// <summary>A placing that failed: the lights made are deleted, newest first, and the folder made, if any, removed.</summary>
    private void Undo(List<int> made, Guid? folder)
    {
        for (var i = made.Count - 1; i >= 0; i--)
            lights.Delete(made[i]);
        if (folder is { } id)
            tree.Delete(id, children: true);
    }
}
