using System.Numerics;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>
/// Where a scene was saved from: your GPose character's (object 201's) grounded spot and yaw at the save, the game's spot when it had a model
/// transform edit (its <see cref="ModelPose.Original"/>), so moving yourself doesn't move the whole scene. Every position in a scene is in this
/// frame (p8-map decision 4).
/// </summary>
internal readonly record struct SceneOrigin(Vector3 Position, float Yaw)
{
    public bool IsValid => float.IsFinite(Position.X) && float.IsFinite(Position.Y) && float.IsFinite(Position.Z) && float.IsFinite(Yaw);
}

/// <summary>
/// A spot relative to your GPose character, in your own frame, so a scene puts its actors, props, lights and cameras back beside you wherever
/// you stand and whichever way you face (p8-map decision 4). The game's yaw turns about Y, and yaw 0 faces +Z. <see cref="ToLocal"/>,
/// <see cref="ToWorld"/>, <see cref="Turn"/> and <see cref="Grounded"/> are copied from Instant Edit's <c>Services/Actors/PartnerPlacement.cs</c>
/// (c8498f2c; see THIRD-PARTY-NOTICES.md), whose save states come back to 0.00 cm and 0.000 rad in game. No game access: the offline tests
/// compile this file.
/// </summary>
internal static class ScenePlacement
{
    public static Vector3 ToLocal(Vector3 worldDelta, float yourYaw) => Vector3.Transform(worldDelta, Turn(-yourYaw));

    public static Vector3 ToWorld(Vector3 localOffset, float yourYaw) => Vector3.Transform(localOffset, Turn(yourYaw));

    public static Quaternion Turn(float yaw) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);

    /// <summary>
    /// An actor's drawn spot without the height of its draw offset: Simple Heels lifts you by your heels until a sitting clip holds them off,
    /// so a save and its load see you drawn at different heights.
    /// </summary>
    public static Vector3 Grounded(Vector3 drawn, Vector3 drawOffset) => drawn with { Y = drawn.Y - drawOffset.Y };

    /// <summary>The frame a save writes in: world values made relative to <paramref name="origin"/>.</summary>
    public static SceneFrame Into(SceneOrigin origin) => new(-origin.Position, -origin.Yaw, Vector3.Zero);

    /// <summary>
    /// The frame a load places by: scene values put in the world by <paramref name="origin"/>, your character's grounded spot and yaw now
    /// ("Here"), or the scene's own <see cref="SceneRecord.Origin"/> ("Where saved", <see cref="WhereSavedAllowed"/>).
    /// </summary>
    public static SceneFrame OutOf(SceneOrigin origin) => new(Vector3.Zero, origin.Yaw, origin.Position);

    /// <summary>"Where saved" puts the world values back as saved: offered only in the territory the scene was saved in (decision 4).</summary>
    public static bool WhereSavedAllowed(SceneRecord scene, uint territoryNow) => territoryNow != 0 && scene.Territory == territoryNow;
}

/// <summary>
/// One move between the world and a scene's frame: a position has <see cref="Before"/> added, is turned by <see cref="Yaw"/> about Y, then has
/// <see cref="After"/> added; a rotation is turned by the same yaw before it (pre-multiplied), a yaw has it added. Scales stay. A save maps with
/// <see cref="ScenePlacement.Into"/>, a load with <see cref="ScenePlacement.OutOf"/>.
/// </summary>
internal readonly record struct SceneFrame(Vector3 Before, float Yaw, Vector3 After)
{
    public Vector3 Point(Vector3 value) => ScenePlacement.ToWorld(value + Before, Yaw) + After;

    public Quaternion Rotation(Quaternion value) => Quaternion.Normalize(ScenePlacement.Turn(Yaw) * value);

    /// <summary>A yaw turned with the frame, wrapped to -pi to pi.</summary>
    public float Facing(float yaw) => CameraMaths.Wrap(yaw + Yaw);

    public ActorTransform Transform(ActorTransform value) => value with { Position = Point(value.Position), Rotation = Rotation(value.Rotation) };

    public ModelPose Model(ModelPose value) => new(Transform(value.Original), Transform(value.Value));

    public PropRecord Prop(PropRecord value) => value with { Transform = Transform(value.Transform) };

    public LightRecord Light(LightRecord value) => value with { Values = value.Values with { Position = Point(value.Values.Position), Rotation = Rotation(value.Values.Rotation) } };

    /// <summary>A Lights folder's lighting setup centre, as its lights go: the centre as a light's position, the yaw turned as a light's rotation is.</summary>
    public SceneLightSetup Setup(SceneLightSetup value) => value with { Centre = Point(value.Centre), Yaw = Facing(value.Yaw) };

    /// <summary>
    /// The effects' places: the shader lights' positions and directions, the god rays' and the depth of field's world spots where one is set,
    /// and an older record's fog (<see cref="Fog"/>). A scene keeps these as the world's (<see cref="SceneLoads.Effects"/>).
    /// </summary>
    public PostFxRecord Effects(PostFxRecord value)
    {
        var move = this;
        return value with
        {
            GodRays = value.GodRays is { HasWorldPos: true } rays ? rays with { WorldPos = Point(rays.WorldPos) } : value.GodRays,
            BokehDof = value.BokehDof is { HasWorldPos: true } dof ? dof with { WorldPos = Point(dof.WorldPos) } : value.BokehDof,
            HeightFog = value.HeightFog is { } fog ? Fog(fog) : null,
            ShaderLights = value.ShaderLights is { } lights
                ? lights with { Lights = [.. lights.Lights.Select(light => light with { Position = move.Point(light.Position), Direction = ScenePlacement.ToWorld(light.Direction, move.Yaw) })] }
                : null,
        };
    }

    /// <summary>The fog's floor, a height in the world.</summary>
    public HeightFogSettings Fog(HeightFogSettings value) => value with { FloorY = Point(new Vector3(0, value.FloorY, 0)).Y };

    /// <summary>
    /// A camera's fixed position and a free camera's position and yaw (the free camera's yaw 0 faces +Z, as an actor's). The game camera's
    /// angle stays the world's, as every scene file holds it: a load turns it (<see cref="SceneLoads.Camera"/>), and its offset, in the
    /// camera's own axes, goes with it.
    /// </summary>
    public CameraRecord Camera(CameraRecord value) => value with
    {
        Setup = value.Setup with { Fixed = value.Setup.Fixed is { } at ? Point(at) : null },
        Free = value.Free is { } free ? free with { Pose = free.Pose with { Position = Point(free.Pose.Position), Yaw = Facing(free.Pose.Yaw) } } : null,
    };
}
