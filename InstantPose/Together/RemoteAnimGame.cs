using InstantPose.Game;
using InstantPose.Posing;

namespace InstantPose.Together;

/// <summary>
/// The game side of other members' clips (<see cref="IRemoteAnimTarget"/>, together-animation-sync-plan section 3): played through the Animation
/// window's player (<see cref="AnimationPlayer"/>, its checks and refusals included, a frozen actor unfrozen first), the timeline's item found in
/// the shared animation list (put off while it is read), the edits written to the store in one step with no undo step. Framework thread only.
/// </summary>
internal sealed unsafe class RemoteAnimGame(PoseSession session) : IRemoteAnimTarget
{
    /// <summary>Why a timeline the member played isn't played here when this game's list has no row for it.</summary>
    public const string NotInList = "This game has no such animation.";

    public ApplyResult Play(int objectIndex, ushort timeline, out string? problem)
    {
        problem = null;
        // A status add (a member's synced ones included) clears a frozen actor's freeze marker for a couple of ticks: the play would read it
        // free and not unfreeze it, and the clip would stay held. Put off until the marker is back.
        if (!session.GPose.IsGPosing || session.Tracker.Find(objectIndex) is not { } actor || session.StatusGame.Thawing(new ActorId(objectIndex, actor.Address)))
            return ApplyResult.Deferred;
        if (session.AnimationList.Find(timeline) is not { } item)
        {
            if (session.AnimationList.Loading() || session.AnimationList.Error == null && session.AnimationList.Items.IsEmpty)
                return ApplyResult.Deferred;
            problem = NotInList;
            return ApplyResult.Failed;
        }
        problem = session.Animations.Play(actor, item);
        return problem == null ? ApplyResult.Applied : ApplyResult.Failed;
    }

    public void Stop(int objectIndex)
    {
        if (session.Tracker.Find(objectIndex) is { } actor)
            session.Animations.Stop(actor);
    }

    public void SetSpeed(int objectIndex, float speed)
    {
        if (session.Tracker.Find(objectIndex) is { } actor)
            session.Animations.SetSpeed(actor, speed);
    }

    public void SetPaused(int objectIndex, bool paused)
    {
        if (session.Tracker.Find(objectIndex) is { } actor)
            session.Animations.SetPaused(actor, paused);
    }

    public AnimClip? Time(int objectIndex, bool overlay) =>
        session.Tracker.Find(objectIndex) is { } actor && session.Animations.ReadTime(actor, overlay) is { } clip ? new AnimClip(clip.Time, clip.Duration, clip.Loop) : null;

    public bool Seek(int objectIndex, float seconds, bool overlay) =>
        session.Tracker.Find(objectIndex) is { } actor && session.Animations.Seek(actor, seconds, overlay);

    public bool Playing(int objectIndex) => session.Tracker.Find(objectIndex) is { } actor && session.Animations.Playing(actor) != null;

    public nint Address(int objectIndex) => session.Tracker.Find(objectIndex)?.Address ?? 0;

    public bool Frozen(int objectIndex)
    {
        if (session.Tracker.Find(objectIndex) is not { } actor)
            return false;
        var character = session.Tracker.Validate(actor);
        // Frozen though a status add cleared the marker for now.
        return character != null && (GPoseService.MotionFrozen(character) || session.StatusGame.Thawing(new ActorId(objectIndex, actor.Address)));
    }

    public void ClearEdits(int objectIndex) => session.Edits.ClearActor(objectIndex);

    public bool ApplyOffsets(int objectIndex, IReadOnlyDictionary<string, BoneOffset> offsets)
    {
        if (session.Tracker.Find(objectIndex) == null)
            return false;
        var edits = new List<BoneEdit>(offsets.Count);
        foreach (var (key, offset) in offsets)
            if (TogetherCodec.TryBone(key, out var slot, out var partial, out var bone) && offset.IsValid && !offset.IsIdentity)
                edits.Add(new BoneEdit(new BoneKey(objectIndex, slot, partial, bone), offset));
        session.Edits.RestoreActor(objectIndex, [.. edits]);
        return true;
    }
}
