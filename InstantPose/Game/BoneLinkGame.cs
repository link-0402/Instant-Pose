using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>
/// The game side of <see cref="BoneLinkList"/>: GPose, whether an actor is still tracked at its index and address, and a body bone read live
/// through the pose writer (<see cref="PoseWriter.ReadLive(BoneKey, out MotionTransform, out MotionTransform)"/>) with its skeleton's place, as
/// <see cref="GazeGame"/> reads the eyes. The bone is found by name in the body skeleton as the tracker last read it, on every call. No hook and no
/// game call. Framework thread only.
/// </summary>
internal sealed class BoneLinkGame(ActorTracker tracker, PoseWriter writer, Func<bool> gposing) : IBoneLinkGame
{
    public bool InGPose => gposing();

    public bool Tracked(ActorId actor) => tracker.Resolve(actor) != 0;

    public WorldPlace? Bone(ActorId actor, string bone)
    {
        if (tracker.Resolve(actor) == 0 || tracker.Find(actor.ObjectIndex) is not { } pose || pose.Body.Model.FirstVisible(bone) is not { } found)
            return null;
        if (!writer.ReadLive(new BoneKey(actor.ObjectIndex, SkeletonSlot.Body, found.PartialIndex, bone), out var model, out var place))
            return null;
        var world = BoneLinkMath.BoneWorld(place, model);
        return BoneLinkMath.Finite(world) ? world : null;
    }
}
