using System.Numerics;
using InstantPose.Posing;
using ClientCamera = FFXIVClientStructs.FFXIV.Client.Game.Camera;

namespace InstantPose.Game;

/// <summary>
/// The game side of <see cref="BoneLinkList"/> and of the camera's tracked bones (<see cref="ICameraBones"/>, row 106): GPose, whether an actor
/// is still tracked at its index and address, and a body bone read live through the pose writer
/// (<see cref="PoseWriter.ReadLive(BoneKey, out MotionTransform, out MotionTransform)"/>, which reads the Havok pose) with its skeleton's place,
/// as <see cref="GazeGame"/> reads the eyes. The bone is found by name in the body skeleton as the tracker last read it, on every call. The
/// actor the camera orbits is asked once a tick (<see cref="AskOrbit"/>, the camera's <c>GetCameraTargetObject</c>, called, never hooked here)
/// and its game object's position read, the place the game's orbit follows. No hook. Framework thread only, never inside the camera's update.
/// </summary>
internal sealed unsafe class BoneLinkGame(ActorTracker tracker, PoseWriter writer, Func<bool> gposing) : IBoneLinkGame, ICameraBones
{
    // The active camera and the tracked actor it orbited at the last tick; null when it orbited none that is tracked.
    private (nint Camera, ActorId Actor)? orbit;

    public bool InGPose => gposing();

    public bool Tracked(ActorId actor) => tracker.Resolve(actor) != 0;

    public WorldPlace? Bone(ActorId actor, string bone) => Live(actor, bone)?.Bone;

    public (Vector3 Bone, Vector3 Root)? Read(ActorId actor, string bone) =>
        Live(actor, bone) is { } live && CameraMaths.Finite(live.Root) ? (live.Bone.Position, live.Root) : null;

    public (ActorId Actor, Vector3 Root)? Orbited(nint camera)
    {
        if (orbit is not { } known || known.Camera != camera)
            return null;
        var address = tracker.Resolve(known.Actor);
        if (address == 0)
            return null;
        // The game object's position: what the game's orbit follows (an Actor transform move shifts only the drawn skeleton; measured in the P9 round).
        Vector3 position = ((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)address)->Position;
        return CameraMaths.Finite(position) ? (known.Actor, position) : null;
    }

    /// <summary>
    /// Once a tick in GPose while a camera follows bones: the actor <paramref name="camera"/> (the baseline's; 0 asks nothing) orbits, asked
    /// through its <c>GetCameraTargetObject</c> (vf 18; the orbit hook answers for its target while it is on, and counts the call) only while
    /// it is the active camera, kept when the tracker has it at its index and address.
    /// </summary>
    public void AskOrbit(nint camera)
    {
        orbit = null;
        if (camera == 0 || camera != CameraState.ActiveAddress())
            return;
        var target = ((ClientCamera*)camera)->GetCameraTargetObject();
        if (target != null && tracker.FindAddress((nint)target) is { } actor)
            orbit = (camera, new ActorId(actor.ObjectIndex, actor.Address));
    }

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
