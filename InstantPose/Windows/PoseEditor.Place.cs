using System.Numerics;
using InstantPose.Camera;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Posing.Contact;

namespace InstantPose.Windows;

/// <summary>
/// Place on body (step H3 of the contact map), beside Reach to: a pick in which a click on a body in the game view puts the active hand's palm
/// there. The pick reads the bodies when it begins, on the thread pool as a hand-contact drag does (<see cref="BodiesNear"/>: the posed actor
/// without the hand's arm, and the tracked actors near, <see cref="BodyPlace.Radius"/> around the shoulder); the overlay casts the mouse's ray at
/// them (<see cref="PlaceAim"/>) and draws the spot and its region. A click places the hand (<see cref="PlaceOnBody"/>) through the gizmo's drag
/// as Reach to does: the gizmo moved so the drawn palm comes the Fit's gap off the spot, then hand contact's full solve on that very spot
/// (<see cref="HandContactDrag.Placed"/>, mapped through the gaze and the drawn offset as a drag's is) through the limb or the whole arm, fingers
/// curled, one undo step. Out of reach the hand stays where the plain reach takes it and the status says how far short. The pick then ends;
/// Shift+click keeps it for another spot, the bodies read again once the place is drawn. Escape, a right-click or the button cancel it. The
/// places measured on the bodies (<see cref="PlaceList"/>) are spots like a click's. Framework thread only.
/// </summary>
internal sealed partial class PoseEditor
{
    /// <summary>
    /// A pick under way: the posed actor and the hand it is for, the bodies' build and the places measured on them (null while it waits to read
    /// them again, until the writer's frame <see cref="ReadAfter"/>), each read actor's facing (for the back), the spot under the mouse, and what
    /// the last place said while Shift kept the pick.
    /// </summary>
    private sealed class BodyPick(int actor, string hand)
    {
        public int Actor { get; } = actor;
        public string Hand { get; } = hand;
        public Task<SurfaceBuild>? Build { get; set; }
        public Task<PlaceSpot[]>? Places { get; set; }
        public long? ReadAfter { get; set; }
        public Dictionary<int, Vector3> Facings { get; } = [];
        public Vector3? Facing(int index) => Facings.TryGetValue(index, out var forward) ? forward : null;
        public PlaceSpot? Hover { get; set; }
        public string? Said { get; set; }
    }

    private BodyPick? pick;

    /// <summary>Whether Place on body's pick is under way.</summary>
    public bool Placing => pick != null;

    /// <summary>The hand the pick is for, null without one.</summary>
    public string? PlaceHand => pick?.Hand;

    /// <summary>The pick's bodies' build, null without a pick or while it waits to read them again.</summary>
    public Task<SurfaceBuild>? PlaceBuild => pick?.Build;

    /// <summary>The places measured on every body of the pick (<see cref="BodyPlaces"/>); null without a pick or while it waits to read the bodies again.</summary>
    public Task<PlaceSpot[]>? PlaceList => pick?.Places;

    /// <summary>Whether the pick is under way with its bodies not read yet.</summary>
    public bool PlaceReading => pick is { Build: null or { IsCompleted: false } };

    /// <summary>Whether the pick's bodies couldn't be read; the button then reads them again.</summary>
    public bool PlaceFailed => pick?.Build is { IsCompleted: true, IsCompletedSuccessfully: false };

    /// <summary>The spot the mouse's ray picked last, null without one.</summary>
    public PlaceSpot? PlaceHovered => pick?.Hover;

    /// <summary>The spot the last place aimed at, for the Bridge tool; null before the first.</summary>
    public PlaceSpot? LastPlace { get; private set; }

    /// <summary>The status line while the pick is under way: what to do (after what the last place said), the bodies being read, or why they couldn't be. Null without a pick.</summary>
    public string? PlaceStatus => pick switch
    {
        null => null,
        _ when PlaceFailed => BodyPlace.Unread,
        { Said: { } said } when PlaceReading => $"{said} {BodyPlace.Reading}",
        _ when PlaceReading => BodyPlace.Reading,
        { Said: { } said } => $"{said} {BodyPlace.Again}",
        _ => BodyPlace.Instructions,
    };

    /// <summary>Why Place on body can't begin now (<see cref="BodyPlace.Refusal"/>, the button's tip while greyed), or null.</summary>
    public string? PlaceRefusal()
    {
        var ik = Choice;
        return BodyPlace.Refusal(new PlaceFacts(session.GPose.IsGPosing, PrimaryBone?.Name, PrimaryLocked, ik.Ik, ik.Drags, ik.Tip, ik.Contacts,
            Slot == SkeletonSlot.Body && PrimaryBone?.PartialIndex == 0));
    }

    /// <summary>Begins the pick for the active hand, ending one under way first, and starts reading the bodies. Why it can't, or null.</summary>
    public string? BeginPlace()
    {
        pick = null;
        if (PlaceRefusal() is { } refused)
            return LastGesture = refused;
        var begun = new BodyPick(ActorIndex, PrimaryBone!.Name);
        if (ReadBodies(begun) is { } problem)
            return LastGesture = problem;
        pick = begun;
        return null;
    }

    /// <summary>Starts reading the bodies for <paramref name="read"/> around the hand's shoulder as drawn now, with each actor's facing. Why it can't, or null.</summary>
    private string? ReadBodies(BodyPick read)
    {
        if (Live() is not { } shown || shown.Partial(0) is not { } body || PrimarySkeleton is not { } skeleton ||
            PalmRig.For(skeleton, read.Hand) is not { } palm || palm.Upper >= body.Length)
            return "The pose isn't ready yet. Try again.";
        var shoulder = Vector3.Transform(body[palm.Upper].Position, PoseGizmo.World(shown.Position, shown.Rotation, shown.Scale));
        var (build, actors) = BodiesNear(palm.Side, shoulder, BodyPlace.Radius);
        read.Facings.Clear();
        foreach (var index in actors)
            if (session.Surfaces.BoneTurn(index, "j_sebo_c") is { } chest)
                read.Facings[index] = BodyPlace.Facing(chest.World, chest.AtRest);
        (read.Build, read.Places, read.ReadAfter, read.Hover) = (build, MeasurePlaces(build), null, null);
        return null;
    }

    /// <summary>The places on the bodies once they are read, measured on the thread pool.</summary>
    private static async Task<PlaceSpot[]> MeasurePlaces(Task<SurfaceBuild> build)
    {
        var bodies = await build.ConfigureAwait(false);
        return await Task.Run(() => BodyPlaces.Of(bodies.Surface, bodies.People)).ConfigureAwait(false);
    }

    /// <summary>Ends the pick, saying <paramref name="note"/> when given (the user cancelled it, or something took the view). Nothing else changes.</summary>
    public void CancelPlace(string? note = null)
    {
        if (pick == null)
            return;
        pick = null;
        if (note != null)
            LastGesture = note;
    }

    /// <summary>Once a frame (<see cref="BodyPlace.Next"/>): the pick ends or reads the bodies again after a Shift place.</summary>
    private void CheckPlace()
    {
        if (pick is not { } p)
            return;
        switch (BodyPlace.Next(session.GPose.IsGPosing, p.Actor == ActorIndex, Slot == SkeletonSlot.Body, PrimaryBone?.Name == p.Hand, p.ReadAfter, session.Writer.Frames))
        {
            case PickStep.End:
                pick = null;
                break;
            case PickStep.Read when ReadBodies(p) is { } problem:
                pick = null;
                LastGesture = problem;
                break;
        }
    }

    /// <summary>
    /// The spot the ray from <paramref name="origin"/> along <paramref name="direction"/> (world, the mouse's) picks on the bodies
    /// (<see cref="BodyPlace.Pick"/>), kept as the hover; null without a pick, before the bodies are read, or off every body.
    /// </summary>
    public PlaceSpot? PlaceAim(Vector3 origin, Vector3 direction)
    {
        if (pick is not { Build.IsCompletedSuccessfully: true } p)
            return null;
        return p.Hover = BodyPlace.Pick(p.Build.Result.Surface, origin, direction, p.Facing, p.Build.Result.People);
    }

    /// <summary>The spot nearest <paramref name="point"/> (world) within <paramref name="max"/> metres on the pick's bodies, kept as the hover; for the Bridge tool.</summary>
    public PlaceSpot? PlaceNear(Vector3 point, float max)
    {
        if (pick is not { Build.IsCompletedSuccessfully: true } p)
            return null;
        return p.Hover = BodyPlace.Near(p.Build.Result.Surface, point, max, p.Facing, p.Build.Result.People);
    }

    /// <summary>Whose body a spot is on, as the lists name it; null for the posed actor's own.</summary>
    public string? PlaceOwner(PlaceSpot spot) => OwnerName(spot.Actor);

    /// <summary>An actor's name as the lists give it; null for the posed actor.</summary>
    private string? OwnerName(int objectIndex) =>
        objectIndex == ActorIndex ? null : session.Tracker.Find(objectIndex) is { } actor ? session.PickerLabel(actor) : $"Actor {objectIndex}";

    /// <summary>
    /// Places the active hand on <paramref name="spot"/> (picked on the pick's bodies, or one of <see cref="PlaceList"/>), as the class says; with
    /// <paramref name="stay"/> (Shift) the pick goes on for another spot, its bodies read again <see cref="BodyPlace.RereadFrames"/> writer frames on (the place written and drawn),
    /// else it ends. Refused, saying why, while another edit is under way or the bodies aren't read. What it did, also in
    /// <see cref="LastGesture"/>; the contact's result in <see cref="LastContact"/>.
    /// </summary>
    public string PlaceOnBody(PlaceSpot spot, bool stay)
    {
        const string name = "Place on body";
        if (pick is not { } p)
            return LastGesture = "Click Place on body first.";
        if (PlaceRefusal() is { } refused)
        {
            pick = null;
            return LastGesture = refused;
        }
        if (p.Build is not { IsCompletedSuccessfully: true } build)
            return LastGesture = PlaceFailed ? BodyPlace.Unread : BodyPlace.Reading;
        // Refused before it began: the pick goes on.
        if (PlaceActiveHand(build, spot, name) is not { } sent)
            return LastGesture!;
        var said = LastGesture!;
        if (stay && sent)
            (p.Build, p.Places, p.ReadAfter, p.Hover, p.Said) = (null, null, session.Writer.Frames + BodyPlace.RereadFrames, null, said);
        else
            pick = null;
        return LastGesture = said;
    }

    /// <summary>
    /// The active hand placed on <paramref name="spot"/>, a spot of the bodies <paramref name="build"/> read, as the class says: one gesture named
    /// <paramref name="name"/>, one undo step. Place on body's click and the Fix of a hand inside a body (<see cref="FixInside"/>) both come here.
    /// Whether it sent the place (false also when it threw, its gesture cancelled), or null when it was refused before it began; what it said
    /// is in <see cref="LastGesture"/>.
    /// </summary>
    private bool? PlaceActiveHand(Task<SurfaceBuild> build, PlaceSpot spot, string name)
    {
        if (session.Gestures.Active != null || session.Gestures.Group is { Yields: false } || ModelEditing || Drag != null || BallDragging || FieldEditing ||
            ExpressionDragging)
        {
            LastGesture = "Finish the current edit first.";
            return null;
        }
        if (Live() is not { } live || live.Partial(0) is not { } drawn || GizmoMatrix() is not { } matrix)
        {
            LastGesture = "The pose isn't ready yet. Try again.";
            return null;
        }
        var ik = Choice;
        // Known limit, as Reach to's: a whole arm keeps out of the body's capsules here, never its mesh surface (ArmObstacle, a one-step move).
        // The click (or an inside hint's Fix) is solved and sent within this call, so it doesn't wait on a cut nor race one.
        if (!GizmoBegin(matrix, DragSource.Tool, contact: false))
        {
            LastGesture = "The pose isn't ready yet. Try again.";
            return null;
        }
        gestureName = name;
        var world = PoseGizmo.World(live.Position, live.Rotation, live.Scale);
        var contact = NewContact(ik);
        if (contact == null || contact.Palm.Hand >= drawn.Length ||
            BodyPlace.Move(contact.Palm, drawn[contact.Palm.Hand], spot, ContactFits.Gap(Holds.Fit), world) is not { } move)
        {
            session.Gestures.Cancel();
            Forget();
            LastGesture = "Couldn't place the hand: the actor's scale is invalid.";
            return null;
        }
        // The bodies, read when the pick or the hint's check began, seen from where the actor stands now; on whatever the Hand contact box says.
        contactDrag = contact;
        contactPlaced = true;
        contactWorld = world;
        contactBuild = build;
        contactDrag.Surface = contactBase = new ContactSurface(build.Result.Surface, world);
        contactDrag.Placed = spot.Point;
        LastPlace = spot;
        matrix.Translation += move;
        bool sent;
        try
        {
            sent = GizmoStep(matrix);
            GizmoEnd();
        }
        catch (Exception e)
        {
            session.Log.Error(e, $"{name} failed; its gesture was cancelled.");
            session.Gestures.Cancel();
            Forget();
            LastGesture = BodyPlace.Failed;
            return false;
        }
        // A settle that threw keeps the drag's own note.
        if (!sent)
            LastGesture = "Couldn't move the hand: the pose changed. Try again.";
        else if (LastContact is { Full: true } result)
            LastGesture = BodyPlace.Result(result, spot, PlaceOwner(spot));
        return sent;
    }
}
