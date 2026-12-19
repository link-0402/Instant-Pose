using System.Numerics;

namespace InstantPose.Posing.Contact;

/// <summary>
/// A spot on a body surface in the posed actor's model space: where it is, the normal over the patch around it (for a palm to lie flat on),
/// how far it lies from the query, and whose it is (the actor's object index and the bone with the most weight there).
/// </summary>
internal readonly record struct ContactSpot(Vector3 Point, Vector3 Normal, float Distance, int Actor, string Bone);

/// <summary>
/// A <see cref="BodySurface"/> (world space) seen from one actor's model space, as a hand drag's solve works in it: points go out through
/// <see cref="World"/> and come back through its inverse, lengths in model units (world metres over the actor's scale, which is uniform). Only the
/// outer layer counts, so a hand settles on the clothing. Also the body a whole arm keeps out of, for the contact's own scoring
/// (<see cref="IArmObstacle"/>): the surface was built when the drag began, so it doesn't follow the bones a solve turns (<see cref="PosedSurface"/>
/// does, for a whole-arm drag). Pure; the offline tests compile this file.
/// </summary>
internal sealed class ContactSurface : IArmObstacle
{
    /// <summary>The patch a palm's normal is averaged over, world metres.</summary>
    public const float PatchRadius = 0.03f;

    private readonly Matrix4x4 back;

    /// <param name="surface">The surface, in the world.</param>
    /// <param name="world">The posed actor's model space to the world (<c>PoseGizmo.World</c>).</param>
    public ContactSurface(BodySurface surface, Matrix4x4 world)
    {
        Surface = surface;
        World = world;
        if (!Matrix4x4.Invert(world, out back))
            back = Matrix4x4.Identity;
        var scale = MathF.Max(new Vector3(world.M11, world.M12, world.M13).Length(),
            MathF.Max(new Vector3(world.M21, world.M22, world.M23).Length(), new Vector3(world.M31, world.M32, world.M33).Length()));
        Scale = scale > 1e-6f && float.IsFinite(scale) ? scale : 1;
    }

    public BodySurface Surface { get; }

    public Matrix4x4 World { get; }

    /// <summary>World metres per model unit.</summary>
    public float Scale { get; }

    /// <summary>A length of <paramref name="metres"/> in the world, in model units.</summary>
    public float Model(float metres) => metres / Scale;

    /// <summary>The outer layer's closest spot to <paramref name="point"/> (model space) within <paramref name="max"/> model units, with its patch normal; null when there is none.</summary>
    public ContactSpot? Closest(Vector3 point, float max)
    {
        if (Surface.Closest(Vector3.Transform(point, World), max * Scale) is not { } spot)
            return null;
        var normal = Back(Surface.PatchNormal(spot, PatchRadius));
        return normal == Vector3.Zero ? null : new ContactSpot(Vector3.Transform(spot.Point, back), normal, spot.Distance / Scale, spot.Actor, spot.Bone);
    }

    /// <summary>How far from a picked point (<see cref="At"/>) its spot may lie, world metres.</summary>
    public const float AtReach = 0.01f;

    /// <summary>
    /// The outer layer's spot at <paramref name="world"/>, a point picked on the surface in the world, seen in model space with its patch normal;
    /// null when none lies within <see cref="AtReach"/>.
    /// </summary>
    public ContactSpot? At(Vector3 world) => Closest(Vector3.Transform(world, back), Model(AtReach));

    /// <summary>The same surface seen through <paramref name="world"/> instead (a body gaze's turn of the chest put on top, say).</summary>
    public ContactSurface Seen(Matrix4x4 world) => world == World ? this : new ContactSurface(Surface, world);

    /// <summary>
    /// How far <paramref name="point"/> (model space) lies outside the outer layer, in model units: negative inside (behind the closest spot's
    /// normal). With nothing within <paramref name="max"/>, <paramref name="max"/> outside and -<paramref name="max"/> inside, the side told by a
    /// ray (<see cref="Inside"/>).
    /// </summary>
    public float Signed(Vector3 point, float max) => Signed(point, max, out _);

    /// <summary>
    /// <see cref="Signed(Vector3, float)"/>, with the object index of the actor whose surface told it: the closest spot's, or the one the ray left
    /// through; -1 when nothing did (outside, nothing near).
    /// </summary>
    public float Signed(Vector3 point, float max, out int actor) => Signed(point, max, out actor, false);

    /// <summary><see cref="Signed(Vector3, float, out int)"/>, hair passed over with <paramref name="noHair"/> (by the closest spot and the ray alike).</summary>
    public float Signed(Vector3 point, float max, out int actor, bool noHair)
    {
        var world = Vector3.Transform(point, World);
        if ((noHair ? Surface.ClosestSkin(world, max * Scale) : Surface.Closest(world, max * Scale)) is not { } spot)
        {
            var hit = Leaving(world, noHair);
            actor = hit?.Actor ?? -1;
            return hit != null ? -max : max;
        }
        actor = spot.Actor;
        var distance = spot.Distance / Scale;
        return Vector3.Dot(world - spot.Point, spot.Normal) < 0 ? -distance : distance;
    }

    /// <summary>The ray <see cref="Inside"/> casts, world space: off every axis, so it doesn't run along a mesh's rows.</summary>
    public static readonly Vector3 InsideRay = Vector3.Normalize(new Vector3(.3f, 1, .2f));

    /// <summary>How far <see cref="Inside"/>'s ray looks, world metres: past the middle of a torso.</summary>
    public const float InsideReach = .3f;

    /// <summary>
    /// Whether <paramref name="world"/> (world space) lies inside a body: the first surface a ray from it meets faces away from it, so the ray
    /// leaves through it. A ray that meets nothing is outside.
    /// </summary>
    public bool Inside(Vector3 world) => Leaving(world, false) != null;

    // The spot the inside ray leaves through, or null.
    private SurfacePoint? Leaving(Vector3 world, bool noHair) =>
        Surface.Raycast(world, InsideRay, InsideReach, noHair) is { } hit && Vector3.Dot(hit.Normal, InsideRay) > 0 ? hit : null;

    public int Parts => 1;

    /// <summary>How deep a ball at <paramref name="point"/> <paramref name="radius"/> thick sinks into the surface; the pose doesn't move it.</summary>
    public float Depth(int part, Vector3 point, float radius, ReadOnlySpan<MotionTransform> model) => radius - Signed(point, radius + Model(0.03f));

    // A world normal in model space: the actor's scale is uniform, so its turn alone.
    private Vector3 Back(Vector3 normal)
    {
        var turned = Vector3.TransformNormal(normal, back);
        return turned.LengthSquared() > 1e-20f ? Vector3.Normalize(turned) : Vector3.Zero;
    }
}
