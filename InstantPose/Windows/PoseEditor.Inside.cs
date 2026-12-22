using System.Numerics;
using InstantPose.Camera;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Posing.Contact;

namespace InstantPose.Windows;

/// <summary>
/// The pose hints' "hand inside body" check (<see cref="HandInside"/>). It reads the bodies near each edited hand (<see cref="BodiesNear"/>, the
/// posed actor without that arm and the tracked actors near), so it isn't part of the hints' recheck every 15 frames: its schedule
/// (<see cref="InsideSchedule"/>, stepped each tick) runs it whenever the pose isn't the one it last read (the posed actor's or a read actor's
/// edits, the body partial, the actor, or where a read actor stands), once the writer has drawn that pose and nothing holds it off (a gesture,
/// an import's preview, the Animation window's playback). The bodies are read on the thread pool, and the check lands a tick after, its hints
/// merged into the list (<see cref="PoseHintBook.StoreInside"/>) only when the pose is still the one it read. Framework thread only.
/// </summary>
internal sealed partial class PoseEditor
{
    /// <summary>What a hint's Fix button says when a hand inside a body has no spot to go to.</summary>
    public const string InsideNoSpot = "No body surface within 10 cm to put the palm on.";

    /// <summary>One inside check under way: what it read, the body as drawn (model space) and where it stood, and each checked hand with its bodies' build.</summary>
    private sealed record InsideRun(InsideRead Read, MotionTransform[] Drawn, Matrix4x4 World, List<(PalmRig Palm, Task<SurfaceBuild> Build)> Hands);

    private readonly InsideSchedule insideSchedule = new();
    private InsideRun? insideRun;
    // The landed check's Fix for each hand it hinted (by bone): the bodies it read and the outer spot nearest the palm centre, null for none.
    private Dictionary<string, (Task<SurfaceBuild> Build, PlaceSpot? Spot)> insideFixes = new(StringComparer.Ordinal);
    private readonly LiveSlot insideLive = new();
    private readonly LiveSlot placeLive = new();

    /// <summary>Whether the hands' inside check is waiting or under way; the list shows the last one's hints meanwhile.</summary>
    public bool InsidePending => insideSchedule.Pending;

    /// <summary>Forgets the inside check, waiting, under way or landed (GPose ended).</summary>
    private void ForgetInside()
    {
        insideSchedule.Clear();
        insideRun = null;
        insideFixes = new Dictionary<string, (Task<SurfaceBuild>, PlaceSpot?)>(StringComparer.Ordinal);
    }

    /// <summary>The pose the hints read now: the posed actor, the edits and the body partial's latest copy; null without a copy.</summary>
    private InsideRead? InsideNow() =>
        session.Captures.Latest(new PartialKey(ActorIndex, SkeletonSlot.Body, 0))?.Partial is { } partial ? new InsideRead(ActorIndex, session.Edits.Snapshot, partial) : null;

    /// <summary>Where an actor stands now (its body's model transform in the world), null when it isn't drawn.</summary>
    private MotionTransform? PlaceOf(int objectIndex) =>
        session.Writer.ReadLive(objectIndex, SkeletonSlot.Body, placeLive) ? new MotionTransform(placeLive.Position, placeLive.Rotation, placeLive.Scale) : null;

    /// <summary>Once a tick (<see cref="CheckHints"/>): the schedule says whether to begin a check, land the one under way, or wait.</summary>
    private void StepInside()
    {
        if (Actor is not { } actor || InsideNow() is not { } now)
            return;
        var held = session.Gestures.Active != null || session.Gestures.Group != null || session.Animations.Status(actor) is { Paused: false };
        var run = insideRun;
        var ready = run != null && run.Hands.All(hand => hand.Build.IsCompleted);
        switch (insideSchedule.Step(now, held, session.Writer.Frames, ready, PlaceOf))
        {
            case InsideStep.Launch:
                insideRun = LaunchInside(insideSchedule.Due!.Value.Read);
                insideSchedule.Began(insideRun?.Read);
                break;
            case InsideStep.Land:
                LandInside(run!);
                break;
        }
        if (insideSchedule.Running == null)
            insideRun = null;
    }

    /// <summary>
    /// Begins the check for <paramref name="due"/>: the body as drawn now, and the bodies near each hand whose arm or fingers carry an edit
    /// (<see cref="HandInside.Edited"/>); with none, a check that lands at once with no hints. What it read gets where each read actor stands.
    /// Null when the body isn't drawn.
    /// </summary>
    private InsideRun? LaunchInside(InsideRead due)
    {
        if (Actor == null || due.Partial is not PartialSkeleton partial || partial.Description is not { } skeleton || !OffsetConverter.Fits(partial) ||
            !session.Writer.ReadLive(ActorIndex, SkeletonSlot.Body, insideLive) || insideLive.Model != Actor.Body.Model || insideLive.Partial(0) is not { } drawn ||
            drawn.Length != skeleton.Bones.Length)
            return null;
        var world = PoseGizmo.World(insideLive.Position, insideLive.Rotation, insideLive.Scale);
        List<(int, MotionTransform)> places = [(ActorIndex, new MotionTransform(insideLive.Position, insideLive.Rotation, insideLive.Scale))];
        var edited = PoseHints.Edited(partial, due.Edits, new PartialKey(ActorIndex, SkeletonSlot.Body, 0));
        var hands = new List<(PalmRig, Task<SurfaceBuild>)>();
        foreach (var name in new[] { PinChains.HandL, PinChains.HandR })
            if (PalmRig.For(skeleton, name) is { } palm && HandInside.Edited(skeleton, palm, edited))
            {
                var (build, actors) = BodiesNear(palm.Side, Vector3.Transform(drawn[palm.Upper].Position, world), ContactRadius);
                hands.Add((palm, build));
                foreach (var other in actors)
                    if (places.All(place => place.Item1 != other) && PlaceOf(other) is { } at)
                        places.Add((other, at));
            }
        return new InsideRun(due with { Places = places }, [.. drawn], world, hands);
    }

    /// <summary>The check's hints, and each one's Fix spot, kept (its schedule said it still reads the pose).</summary>
    private void LandInside(InsideRun run)
    {
        var hints = new List<PoseHint>();
        var fixes = new Dictionary<string, (Task<SurfaceBuild>, PlaceSpot?)>(StringComparer.Ordinal);
        foreach (var (palm, build) in run.Hands)
        {
            if (!build.IsCompletedSuccessfully)
            {
                session.Log.Debug(build.Exception, "The hand inside body hint couldn't read the bodies.");
                continue;
            }
            var bodies = build.Result.Surface;
            if (HandInside.Check(palm, run.Drawn, new ContactSurface(bodies, run.World), OwnerName) is not ({ } hint, var centre))
                continue;
            hints.Add(hint);
            fixes[hint.Bone] = (build, BodyPlace.Near(bodies, centre, HandInside.FixReach, Facing, build.Result.People));
        }
        hints.Sort(PoseHints.Worst);
        HintBook.StoreInside(run.Read.Actor, hints);
        insideSchedule.Landed(run.Read);
        insideFixes = fixes;
    }

    /// <summary>An actor's facing from its chest as drawn, which tells a spot on its back; null when it isn't there.</summary>
    private Vector3? Facing(int objectIndex) =>
        session.Surfaces.BoneTurn(objectIndex, "j_sebo_c") is { } chest ? BodyPlace.Facing(chest.World, chest.AtRest) : null;

    /// <summary>
    /// Why the hint's Fix can't run (the button's tip while greyed), or null: for a hand inside a body, a check under way or due, a read actor
    /// moved since, or no spot to go to.
    /// </summary>
    public string? FixRefusal(PoseHint hint)
    {
        if (hint.Axis != HintAxis.Inside)
            return null;
        if (insideSchedule.Read is not { } read || InsideNow() is not { } now || !read.Reads(now))
            return InsidePending ? "The hands are being checked again." : "The pose changed since the hands were checked.";
        if (read.Moved(PlaceOf) >= 0)
            return "An actor moved since the hands were checked.";
        return insideFixes.TryGetValue(hint.Bone, out var fix) && fix.Spot != null ? null : InsideNoSpot;
    }
    /// <summary>
    /// A hand inside a body put back on it: the hand selected, then its palm placed on the outer spot nearest its centre within
    /// <see cref="HandInside.FixReach"/> through Place on body's solve (<see cref="PlaceActiveHand"/>), one undo step. Needs IK on, as Place on body does.
    /// The report, or null when refused.
    /// </summary>
    private string? FixInside(PoseHint hint)
    {
        const string name = "Fix";
        if (!CanChange || Drag != null || BallDragging || FieldEditing)
        {
            LastGesture = $"{name}: finish the current edit first.";
            return null;
        }
        if (FixRefusal(hint) is { } refused)
        {
            LastGesture = $"{name}: {refused}";
            return null;
        }
        var (build, spot) = insideFixes[hint.Bone];
        if (Slot != SkeletonSlot.Body || PrimaryBone?.Name != hint.Bone)
            SelectHint(hint);
        if (PlaceRefusal() is { } cannot)
        {
            LastGesture = $"{name}: {cannot}";
            return null;
        }
        var sent = PlaceActiveHand(build, spot!.Value, name);
        CheckHints(force: true);
        return sent == true ? LastGesture : null;
    }
}
