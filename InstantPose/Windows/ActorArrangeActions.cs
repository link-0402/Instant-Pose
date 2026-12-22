using System.Numerics;
using InstantPose.Game;
using InstantPose.Posing;

namespace InstantPose.Windows;

/// <summary>
/// The picked actors that can be arranged, the posed one first and then as they were picked, with where each stands, and why each other one can't be.
/// </summary>
internal sealed record ArrangeGroup(IReadOnlyList<(ActorRow Row, GroupStand Stand)> Actors, IReadOnlyList<string> Skipped);

/// <summary>
/// The actor list's Arrange and Look at menus, on every picked actor at once: the moves through the model transforms as one undo step
/// (<see cref="ActorArrange"/>), the gazes as the Gaze section sets one (<see cref="ActorGazes.Set"/>; not an edit, no undo step). Another GPose
/// Together member's actor is left out of both, and so is one not drawn of the moves; each is named with why. Framework thread only.
/// </summary>
internal sealed class ActorArrangeActions(PoseSession session, PoseEditor editor, ActorRoster roster)
{
    private const string Theirs = "Another GPose Together member controls this actor.";

    /// <summary>The picked rows, the posed actor's first when it is picked.</summary>
    public List<ActorRow> Picked(IReadOnlyList<ActorRow> rows) =>
        [.. session.Picks.Picked.OrderBy(picked => picked.ObjectIndex != editor.ActorIndex).Select(picked => rows.FirstOrDefault(row => row.Id == picked)).OfType<ActorRow>()];

    /// <summary>The picked actors as they stand now.</summary>
    public ArrangeGroup Group(IReadOnlyList<ActorRow> rows)
    {
        var actors = new List<(ActorRow, GroupStand)>();
        var skipped = new List<string>();
        foreach (var row in Picked(rows))
        {
            var why = editor.Theirs(row.Index) ? Theirs : roster.Refusal(row, ActorAction.MoveToCamera);
            if (why == null && Stand(row.Index) is { } stand)
                actors.Add((row, stand));
            else
                skipped.Add($"{row.Shown} can't be moved. {why ?? "Couldn't read its position."}");
        }
        return new ArrangeGroup(actors, skipped);
    }

    /// <summary>Why the group can't be arranged so now, with the actors left out, or null.</summary>
    public string? Refusal(Arrangement arrangement, ArrangeGroup group) =>
        editor.ModelBlocked ?? (ActorArrange.Refusal(arrangement, group.Actors.Count) is { } refused ? string.Join('\n', [refused, .. group.Skipped]) : null);

    /// <summary>Arranges the picked actors, those that can't be moved left where they are. Why not, or who was left out, or null.</summary>
    public string? Arrange(Arrangement arrangement, IReadOnlyList<ActorRow> rows)
    {
        // An import's preview is kept as its own undo step before anyone's position is read: it may move its actor.
        if (editor.ModelYield() is { } blocked)
            return blocked;
        var group = Group(rows);
        if (Refusal(arrangement, group) is { } refused)
            return refused;
        var camera = Vector3.Zero;
        if (arrangement == Arrangement.FaceCamera)
        {
            if (session.Gaze.CameraPosition is not { } eye)
                return "Couldn't read the camera.";
            camera = eye;
        }
        var places = ActorArrange.Places(arrangement, [.. group.Actors.Select(actor => GroupPlaces.Origin(actor.Stand))], camera);
        var moves = group.Actors.Select((actor, i) => (actor.Row.Index, ActorArrange.Drawn(actor.Stand, places[i]))).ToList();
        if (!ActorArrange.Apply(session.Gestures, session.History, session.Transforms, moves, editor.ActorIndex,
                (index, place) => session.Tracker.Find(index) is { } actor && session.Models.Set(actor, place)))
        {
            // Those moved and put back go back in the game now, not with the session's next tick.
            session.Models.Tick();
            return "Couldn't move the actors. Try again.";
        }
        return Said(group.Skipped);
    }

    /// <summary>
    /// Points every picked actor's gaze at the camera, or at the first one (the first itself keeps its gaze), or turns it off; one with no part
    /// ticked yet follows with the eyes and head. Who was left out and why, or null.
    /// </summary>
    public string? LookAt(GazeMode mode, IReadOnlyList<ActorRow> rows)
    {
        var picked = Picked(rows);
        var skipped = new List<string>();
        foreach (var row in mode == GazeMode.Actor ? picked.Skip(1) : picked)
        {
            var gaze = session.Gazes.Get(row.Id);
            if (gaze == null && mode == GazeMode.None)
                continue;
            gaze ??= new ActorGaze(GazeParts.None, GazeMode.None);
            if (mode == GazeMode.Actor)
                gaze = gaze with { Target = picked[0].Id };
            if ((editor.Theirs(row.Index) ? Theirs : session.Gazes.Set(row.Id, ActorPanel.WithMode(session, row.Id, gaze, mode))) is { } why)
                skipped.Add($"{row.Shown}'s gaze can't be set. {why}");
        }
        return Said(skipped);
    }

    /// <summary>Where the actor shows now, its override's place first, or null when it can't be read.</summary>
    private GroupStand? Stand(int objectIndex) =>
        session.Tracker.Find(objectIndex) is { } actor && session.Actions.Place(objectIndex) is { } place &&
        (session.Transforms.Get(objectIndex)?.Value ?? session.Transforms.Waiting(objectIndex) ?? session.Models.Read(actor)) is { IsValid: true } drawn
            ? new GroupStand(drawn.Normalized(), place.DrawOffset)
            : null;

    private static string? Said(IReadOnlyList<string> skipped) => skipped.Count > 0 ? string.Join('\n', skipped) : null;
}
