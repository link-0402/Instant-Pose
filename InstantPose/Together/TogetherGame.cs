using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Windows;

namespace InstantPose.Together;

/// <summary>
/// The game side of GPose Together's change feed (<see cref="ITogetherGame"/>): the actors you own are your GPose character (201) and the actors
/// Instant Pose spawned, in GPose, but for the stand-ins of other members' characters (<paramref name="standIn"/>: <see cref="StandIns.IsStandIn"/>,
/// an actor mapped to a member included); a whole pose is read from the writer's copies of every partial the actor has out (watched through the IPC's
/// game side, so the first ask only watches), the model transform as the IPC reads it, the status effects as <see cref="ActorStatuses"/> keeps
/// them, what the Animation window plays and its clips' times from its player (paused while GPose's motion freeze holds the actor), the edits
/// from the store. Framework thread only.
/// </summary>
internal sealed class TogetherGame(PoseSession session, IPoseApiGame poses, Func<int, bool> standIn) : ITogetherGame
{
    public bool Owned(int objectIndex) =>
        session.GPose.IsGPosing && !standIn(objectIndex) && session.Tracker.Find(objectIndex) is { } actor &&
        (objectIndex == session.YourCopy.Index || session.Spawns.Views.Any(view => view.Actor.ObjectIndex == objectIndex && view.Actor.Address == actor.Address));

    public IEnumerable<int> OwnedActors => session.Tracker.Actors.Select(actor => actor.ObjectIndex).Where(Owned).ToArray();

    public IReadOnlyDictionary<string, MotionTransform>? FullPose(int objectIndex) =>
        poses.Copied(objectIndex) && session.Tracker.Find(objectIndex) is { } actor ? TogetherCodec.FromCaptures(session.Captures, ImportPreview.PoseKeys(actor)) : null;

    public ActorTransform? ModelNow(int objectIndex) => poses.ModelNow(objectIndex);

    public bool ModelSet(int objectIndex) => session.Transforms.Get(objectIndex) != null;

    public unsafe bool Still(int objectIndex) =>
        session.Tracker.Find(objectIndex) is { } actor && session.Tracker.Validate(actor) is var character && character != null && GPoseService.MotionFrozen(character);

    // Only the ones the game shows: one still waiting may never show.
    public IReadOnlyList<ushort> Statuses(int objectIndex) => session.Tracker.Find(objectIndex) is { } actor
        ? [.. session.Statuses.Ours(new ActorId(objectIndex, actor.Address)).Where(own => own.Seen).Select(own => own.Id)]
        : [];

    public int StatusVersion => session.Statuses.Version;

    public unsafe TogetherAnimation? Animation(int objectIndex)
    {
        if (session.Tracker.Find(objectIndex) is not { } actor || session.Animations.Playing(actor) is not { } playing)
            return null;
        float? Time(bool overlay) => session.Animations.ReadTime(actor, overlay) is { } clip ? clip.Time : null;
        var character = session.Tracker.Validate(actor);
        // GPose's motion freeze holds the clip on its frame: the members hold it there too.
        return new TogetherAnimation(playing.Body, playing.Overlay, playing.Speed, playing.Paused, playing.Plays, playing.Body != 0 ? Time(false) : null,
            playing.Overlay != 0 ? Time(true) : null).HeldBy(character != null && GPoseService.MotionFrozen(character));
    }

    public IReadOnlyDictionary<string, BoneOffset> Offsets(int objectIndex)
    {
        var offsets = new Dictionary<string, BoneOffset>(StringComparer.Ordinal);
        foreach (var edit in EditStore.ActorEdits(session.Edits.Snapshot, objectIndex))
            offsets[TogetherCodec.BoneKey(edit.Key.Slot, edit.Key.Partial, edit.Key.Bone)] = edit.Offset;
        return offsets;
    }
}
