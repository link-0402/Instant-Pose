using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Windows;

namespace InstantPose.Together;

/// <summary>
/// The game side of GPose Together's change feed (<see cref="ITogetherGame"/>): the actors you own are your GPose character (201) and the actors
/// Instant Pose spawned, in GPose, but for the stand-ins of other members' characters (<paramref name="standIn"/>: <see cref="StandIns.IsStandIn"/>,
/// an actor mapped to a member included); a whole pose is read from the writer's copies of every partial the actor has out (watched through the IPC's
/// game side, so the first ask only watches), the model transform as the IPC reads it, the status effects as <see cref="ActorStatuses"/> keeps
/// them. Framework thread only.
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

    // Only the ones the game shows: one still waiting may never show.
    public IReadOnlyList<ushort> Statuses(int objectIndex) => session.Tracker.Find(objectIndex) is { } actor
        ? [.. session.Statuses.Ours(new ActorId(objectIndex, actor.Address)).Where(own => own.Seen).Select(own => own.Id)]
        : [];

    public int StatusVersion => session.Statuses.Version;
}
