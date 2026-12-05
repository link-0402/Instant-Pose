using System.Numerics;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>
/// The game side of <see cref="BoneLinkList"/> and of the camera's tracked bones (<see cref="ICameraBones"/>, row 106): GPose, whether an actor
/// is still tracked at its index and address, and a body bone read live through the pose writer
/// (<see cref="PoseWriter.ReadLive(BoneKey, out MotionTransform, out MotionTransform)"/>) with its skeleton's place, as <see cref="GazeGame"/>
/// reads the eyes. The bone is found by name in the body skeleton as the tracker last read it, on every call. No hook and no game call.
/// Framework thread only.
/// </summary>
internal sealed class BoneLinkGame(ActorTracker tracker, PoseWriter writer, Func<bool> gposing) : IBoneLinkGame, ICameraBones
{
    public bool InGPose => gposing();

    public bool Tracked(ActorId actor) => tracker.Resolve(actor) != 0;

    public WorldPlace? Bone(ActorId actor, string bone) => Live(actor, bone)?.Bone;

    public (Vector3 Bone, Vector3 Root)? Read(ActorId actor, string bone) =>
        Live(actor, bone) is { } live && CameraMaths.Finite(live.Root) ? (live.Bone.Position, live.Root) : null;

    private (WorldPlace Bone, Vector3 Root)? Live(ActorId actor, string bone)
    {
        if (tracker.Resolve(actor) == 0 || tracker.Find(actor.ObjectIndex) is not { } pose || pose.Body.Model.FirstVisible(bone) is not { } found)
            return null;
        if (!writer.ReadLive(new BoneKey(actor.ObjectIndex, SkeletonSlot.Body, found.PartialIndex, bone), out var model, out var place))
            return null;
        var world = BoneLinkMath.BoneWorld(place, model);
        return BoneLinkMath.Finite(world) ? (world, place.Position) : null;
    }
}
