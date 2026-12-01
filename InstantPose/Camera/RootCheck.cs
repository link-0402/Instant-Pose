using System.Numerics;
using InstantPose.Posing;

namespace InstantPose.Camera;

/// <summary>
/// The camera sanity check: an actor's body root bone carried from model space into the world and onto the screen.
/// When the matrices are right the marker sits at the actor's feet.
/// </summary>
internal static class RootCheck
{
    public static Vector3 World(ActorPose actor) => Vector3.Transform(actor.RootModel, PoseGizmo.World(actor.Position, actor.Rotation, actor.Scale));

    /// <summary>Where the root lands on a screen at <paramref name="origin"/> of <paramref name="size"/>; false behind the camera.</summary>
    public static bool Screen(ActorPose actor, Matrix4x4 view, Matrix4x4 projection, Vector2 origin, Vector2 size, out Vector2 screen) =>
        PoseGizmo.Project(actor.RootModel, PoseGizmo.World(actor.Position, actor.Rotation, actor.Scale) * view * projection, origin, size, out screen);
}
