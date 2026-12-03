using System.Numerics;
using InstantPose.Camera;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>
/// The game side of <see cref="ActorGazes"/>: which actors are tracked, whether their skeletons have the bones a gaze turns, the camera, where
/// another actor's eyes are, and the aims handed to the pose writer, whose overlay turns the bones (<see cref="PoseWriter.PublishGaze"/>). No
/// hook and no game call: the gaze is Instant Pose's own turn of the bones. Framework thread only.
/// </summary>
internal sealed class GazeGame(ActorTracker tracker, PoseWriter writer, Func<bool> gposing) : IGazeGame
{
    public bool InGPose => gposing();

    public bool Tracked(ActorId actor) => actor.Address != 0 && tracker.FindAddress(actor.Address)?.ObjectIndex == actor.ObjectIndex;

    /// <summary>The body partial must have the back, neck and head with its reference pose; with the eyes, a partial must hold both under a <c>j_kao</c>.</summary>
    public string? Refusal(ActorId actor, GazeParts parts)
    {
        if (tracker.FindAddress(actor.Address) is not { } pose || pose.ObjectIndex != actor.ObjectIndex)
            return $"Object {actor.ObjectIndex} isn't a tracked actor.";
        var model = pose.Body.Model;
        if (model.Partial(0) is not { Bones.Length: > 0 } body)
            return "The actor's skeleton can't be read this frame.";
        if (GazeRig.Problem(body.Description) is { } problem)
            return problem;
        if ((parts & GazeParts.Eyes) == 0)
            return null;
        return GazeEyes.In(model) is { } eyes ? GazeEyes.Problem(eyes.Description) : $"Gaze can't turn this actor's eyes: its skeleton has no {GazeEyes.Left} and {GazeEyes.Right}.";
    }

    public Vector3? CameraPosition => GameCamera.Read() is { } camera ? GameCamera.Position(camera.View) : null;

    public unsafe Vector3? AimPoint(ActorId actor)
    {
        if (tracker.FindAddress(actor.Address) is not { } pose || pose.ObjectIndex != actor.ObjectIndex)
            return null;
        var character = tracker.Validate(pose);
        if (character == null)
            return null;
        var drawn = character->GameObject.DrawObject;
        var feet = drawn != null ? drawn->Object.Position : character->GameObject.Position;
        return GazeRules.AimPoint(BoneWorld(pose, GazeEyes.Left), BoneWorld(pose, GazeEyes.Right), BoneWorld(pose, GazeRig.Head), feet);
    }

    /// <summary>A spot one metre ahead of the actor's eyes, along its facing, or null when it can't be read.</summary>
    public Vector3? Ahead(ActorId actor) =>
        AimPoint(actor) is { } eyes && tracker.FindAddress(actor.Address) is { RootValid: true } pose ? GazeRules.Ahead(eyes, pose.Rotation) : null;

    public void Publish(IReadOnlyDictionary<nint, GazeAim> aims) => writer.PublishGaze(aims);

    /// <summary>A body bone's place in the world as last drawn (after the writer), or null.</summary>
    private Vector3? BoneWorld(ActorPose pose, string name)
    {
        if (!pose.RootValid || pose.Body.Model.FirstVisible(name) is not { } bone)
            return null;
        if (!writer.ReadLive(new BoneKey(pose.ObjectIndex, SkeletonSlot.Body, bone.PartialIndex, name), out var transform))
            return null;
        return Vector3.Transform(transform.Position, PoseGizmo.World(pose.Position, pose.Rotation, pose.Scale));
    }
}
