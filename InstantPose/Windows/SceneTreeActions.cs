using InstantPose.Game;

namespace InstantPose.Windows;

/// <summary>
/// One part the Scene window shows: the item, its label (as its own editor shows it), and whether the user hid it (an actor the game isn't
/// drawing, off screen or out of draw range, isn't; null: a camera, or an actor without a draw object).
/// </summary>
internal sealed record SceneRow(SceneItem Item, string Label, bool? Hidden);

/// <summary>
/// The Scene window's game side (P8.4): the parts its tree shows, read from the lists that own them (your GPose character and Instant Pose's
/// spawns from the actor list, then the props, lights and cameras), and the hide, show and delete a folder asks for, each through the owner's
/// own action with its own refusals: <see cref="ActorRoster.SetVisible"/> and <see cref="ActorRoster.Delete"/> (ours only),
/// <see cref="PropSpawns"/>, <see cref="LightList"/>, <see cref="CameraList.Delete"/> (never the default camera). An actor is acted on only
/// while it is still the one at its index and address. No other game write. Framework thread only.
/// </summary>
internal sealed class SceneTreeActions(PoseSession session, ActorRoster roster)
{
    public const string Gone = "It's gone.";

    /// <summary>
    /// Your GPose character, our spawns and GPose Together's stand-ins (never deleted: <see cref="ActorRoster.Delete"/> refuses them) in the
    /// actor list's order, then the props, lights and cameras in theirs.
    /// </summary>
    public List<SceneRow> Rows()
    {
        var rows = new List<SceneRow>();
        foreach (var row in roster.Rows())
            if (row.Kind is ActorKind.Yours or ActorKind.Ours or ActorKind.Together)
                rows.Add(new SceneRow(SceneItem.Actor(row.Id, row.Kind == ActorKind.Yours), row.Shown, row.Visible is null ? null : row.Hidden));
        foreach (var prop in session.Props.Views)
            rows.Add(new SceneRow(SceneItem.Prop(prop.Id), prop.Label, prop.Hidden));
        foreach (var light in session.Lights.Views)
            rows.Add(new SceneRow(SceneItem.Light(light.Id), light.Label, light.Hidden));
        foreach (var camera in session.Cameras.Cameras)
            rows.Add(new SceneRow(SceneItem.Camera(camera.Id), camera.Name, null));
        return rows;
    }

    /// <summary>
    /// Whether the user hid the item (an actor by <see cref="ActorActions.Hidden"/>, not the game's own not drawing); null when it can't be
    /// hidden (a camera, an actor without a draw object) or is gone.
    /// </summary>
    public bool? Hidden(SceneItem item) => item.Kind switch
    {
        SceneItemKind.Prop => session.Props.Find(item.Id)?.Hidden,
        SceneItemKind.Light => session.Lights.Find(item.Id)?.Hidden,
        SceneItemKind.Camera => null,
        _ => Actor(item) == null && session.Actions.Visible(item.Id) != null ? session.Actions.Hidden(item.Id) : null,
    };

    /// <summary>Hides or shows the item through its own list's action. Why not (another GPose Together member editing it too), or null.</summary>
    public string? SetHidden(SceneItem item, bool hidden) => Held(item) ?? item.Kind switch
    {
        SceneItemKind.Prop => session.Props.SetHidden(item.Id, hidden),
        SceneItemKind.Light => session.Lights.SetVisible(item.Id, !hidden),
        SceneItemKind.Camera => "Cameras can't be hidden.",
        _ => Actor(item) ?? roster.SetVisible(item.Id, !hidden),
    };

    /// <summary>Deletes the item through its own list's action: only what Instant Pose made, never your GPose character or the default camera. Why not, or null.</summary>
    public string? Delete(SceneItem item)
    {
        if (!item.Deletable)
            return item.Kind == SceneItemKind.You ? "Your character can't be deleted." : "The default camera can't be deleted.";
        if (Held(item) is { } held)
            return held;
        return item.Kind switch
        {
            SceneItemKind.Prop => session.Props.Delete(item.Id),
            SceneItemKind.Light => session.Lights.Delete(item.Id),
            SceneItemKind.Camera => session.Cameras.Delete(item.Id),
            _ => Actor(item) ?? roster.Delete(item.Id),
        };
    }

    /// <summary>
    /// What a change of the tree asks: each item to hide or show that isn't so already, then each to delete. The problems, each with the
    /// part's label; empty when all went.
    /// </summary>
    public IReadOnlyList<string> Apply(SceneTreeChange change)
    {
        var problems = new List<string>();
        if (change.Problem != null)
        {
            problems.Add(change.Problem);
            return problems;
        }
        foreach (var (items, hidden) in new[] { (change.Hide, true), (change.Show, false) })
            foreach (var item in items)
                if (Hidden(item) != hidden && SetHidden(item, hidden) is { } why)
                    problems.Add($"{Label(item)}: {why.TrimEnd('.')}.");
        foreach (var item in change.Delete)
        {
            var label = Label(item);
            if (Delete(item) is { } why)
                problems.Add($"{label}: {why.TrimEnd('.')}.");
        }
        return problems;
    }

    /// <summary>The item's label as its list shows it.</summary>
    public string Label(SceneItem item) => item.Kind switch
    {
        SceneItemKind.Prop => session.Props.Find(item.Id)?.Label ?? $"Prop {item.Id}",
        SceneItemKind.Light => session.Lights.Find(item.Id)?.Label ?? $"Light {item.Id}",
        SceneItemKind.Camera => session.Cameras.Find(item.Id)?.Name ?? $"Camera {item.Id}",
        _ => roster.Row(item.Id)?.Shown ?? $"Actor {item.Id}",
    };

    /// <summary>Why another GPose Together member's edit of the prop, light or camera keeps yours off it (<see cref="PoseSession.HeldBy"/>), or null.</summary>
    private string? Held(SceneItem item) => item.Kind switch
    {
        SceneItemKind.Prop => session.HeldBy(Together.SceneKind.Prop, item.Id),
        SceneItemKind.Light => session.HeldBy(Together.SceneKind.Light, item.Id),
        SceneItemKind.Camera => session.HeldBy(Together.SceneKind.Camera, item.Id),
        _ => null,
    };

    /// <summary>Why the actor isn't the one at its index and address any more, or null.</summary>
    private string? Actor(SceneItem item) => session.Tracker.Find(item.Id)?.Address == item.Address ? null : Gone;
}
