using InstantPose.Game;

namespace InstantPose.Windows;

/// <summary>One part the Scene tab shows: the item, its label (as its own tab shows it), and whether it is hidden now (null: a camera, or an actor not drawn).</summary>
internal sealed record SceneRow(SceneItem Item, string Label, bool? Hidden);

/// <summary>
/// The Scene tab's game side (P8.4): the parts its tree shows, read from the lists that own them (your GPose character and Instant Pose's
/// spawns from the actor list, then the props, lights and cameras), and the hide, show and delete a folder asks for, each through the owner's
/// own action with its own refusals: <see cref="ActorRoster.SetVisible"/> and <see cref="ActorRoster.Delete"/> (ours only),
/// <see cref="PropSpawns"/>, <see cref="LightList"/>, <see cref="CameraList.Delete"/> (never the default camera). An actor is acted on only
/// while it is still the one at its index and address. No other game write. Framework thread only.
/// </summary>
internal sealed class SceneTreeActions(PoseSession session, ActorRoster roster)
{
    public const string Gone = "It isn't there any more.";

    /// <summary>Your GPose character and our spawns in the actor list's order, then the props, lights and cameras in theirs.</summary>
    public List<SceneRow> Rows()
    {
        var rows = new List<SceneRow>();
        foreach (var row in roster.Rows())
            if (row.Kind is ActorKind.Yours or ActorKind.Ours)
                rows.Add(new SceneRow(SceneItem.Actor(row.Id, row.Kind == ActorKind.Yours), row.Shown, row.Visible is { } visible ? !visible : null));
        foreach (var prop in session.Props.Views)
            rows.Add(new SceneRow(SceneItem.Prop(prop.Id), prop.Label, prop.Hidden));
        foreach (var light in session.Lights.Views)
            rows.Add(new SceneRow(SceneItem.Light(light.Id), light.Label, light.Hidden));
        foreach (var camera in session.Cameras.Cameras)
            rows.Add(new SceneRow(SceneItem.Camera(camera.Id), camera.Name, null));
        return rows;
    }

    /// <summary>Whether the item is hidden now; null when it can't be (a camera, an actor not drawn) or is gone.</summary>
    public bool? Hidden(SceneItem item) => item.Kind switch
    {
        SceneItemKind.Prop => session.Props.Find(item.Id)?.Hidden,
        SceneItemKind.Light => session.Lights.Find(item.Id)?.Hidden,
        SceneItemKind.Camera => null,
        _ => Actor(item) == null && session.Actions.Visible(item.Id) is { } visible ? !visible : null,
    };

    /// <summary>Hides or shows the item through its own tab's action. Why not, or null.</summary>
    public string? SetHidden(SceneItem item, bool hidden) => item.Kind switch
    {
        SceneItemKind.Prop => session.Props.SetHidden(item.Id, hidden),
        SceneItemKind.Light => session.Lights.SetVisible(item.Id, !hidden),
        SceneItemKind.Camera => "A camera draws nothing to hide.",
        _ => Actor(item) ?? roster.SetVisible(item.Id, !hidden),
    };

    /// <summary>Deletes the item through its own tab's action: only what Instant Pose made, never your GPose character or the default camera. Why not, or null.</summary>
    public string? Delete(SceneItem item)
    {
        if (!item.Deletable)
            return item.Kind == SceneItemKind.You ? "Your GPose character is never deleted." : "The default camera is never deleted.";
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

    /// <summary>The item's label as the tab shows it.</summary>
    public string Label(SceneItem item) => item.Kind switch
    {
        SceneItemKind.Prop => session.Props.Find(item.Id)?.Label ?? $"Prop {item.Id}",
        SceneItemKind.Light => session.Lights.Find(item.Id)?.Label ?? $"Light {item.Id}",
        SceneItemKind.Camera => session.Cameras.Find(item.Id)?.Name ?? $"Camera {item.Id}",
        _ => roster.Row(item.Id)?.Shown ?? $"Object {item.Id}",
    };

    /// <summary>Why the actor isn't the one at its index and address any more, or null.</summary>
    private string? Actor(SceneItem item) => session.Tracker.Find(item.Id)?.Address == item.Address ? null : Gone;
}
