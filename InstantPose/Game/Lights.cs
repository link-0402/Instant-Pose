using System.Numerics;

namespace InstantPose.Game;

/// <summary>
/// A render light's shape, by ClientStructs' <c>Render.LightShape</c> names (1 to 4). Line (5) and Specular (6) are the layout's names, which
/// Ktisis also offers (<c>Data/Files/LightFile.cs</c>); whether a render light draws them is p6-map open check 12, so nothing makes or sets them.
/// </summary>
internal enum LightShapeId : uint
{
    WorldLight = 1,
    PointLight = 2,
    SpotLight = 3,
    FlatLight = 4,
    Line = 5,
    Specular = 6,
}

/// <summary>The render light fields and the light's place and turn, each a bit, for a write that sets only some and a baseline that puts back only those.</summary>
[Flags]
internal enum LightFields
{
    None = 0,
    LightFlags = 1 << 0,
    LightShape = 1 << 1,
    Color = 1 << 2,
    Intensity = 1 << 3,
    ShadowPlaneNear = 1 << 4,
    ShadowPlaneFar = 1 << 5,
    FalloffType = 1 << 6,
    FlatLightSkewAngleDegrees = 1 << 7,
    FalloffFactor = 1 << 8,
    SpotLightAngleDegrees = 1 << 9,
    AngularFalloffDegrees = 1 << 10,
    Range = 1 << 11,
    CharacterShadowRange = 1 << 12,
    Position = 1 << 13,
    Rotation = 1 << 14,
    Scale = 1 << 15,
    All = (1 << 16) - 1,
}

/// <summary>How a camera light is turned off: ClientStructs' <c>EventGPoseController.DisableCameraLight</c>, or the toggle Brio and Ktisis call.</summary>
internal enum CameraLightMethod
{
    Disable,
    Toggle,
}

/// <summary>
/// The render light's fields Instant Pose writes, by ClientStructs' <c>Render.Light</c> names (<c>LightFlags</c> +0x18, <c>LightShape</c> +0x1C,
/// <c>ColorIntensity</c> +0x28 as colour and intensity, the shadow planes +0x60, <c>FalloffType</c> +0x68, the flat light's skew +0x70, the
/// falloff, spot angle, angular falloff, range and character shadow range +0x80 to +0x90), with the scene light's position, turn and scale.
/// </summary>
internal readonly record struct LightValues(uint LightFlags, uint LightShape, Vector3 Color, float Intensity, float ShadowPlaneNear, float ShadowPlaneFar,
    uint FalloffType, Vector2 FlatLightSkewAngleDegrees, float FalloffFactor, float SpotLightAngleDegrees, float AngularFalloffDegrees, float Range,
    float CharacterShadowRange, Vector3 Position, Quaternion Rotation)
{
    /// <summary>The highest <c>Render.LightFlags</c> bit ClientStructs names: SpecularHighlights 1 to SSAO_Omnishadows 32.</summary>
    public const uint KnownFlags = 63;

    /// <summary>
    /// The scene light's scale X and Y (its Z is left as the game holds it). A flat light lights a sharp rectangle of about 1 x 1 m per unit of
    /// X and Y (S0 probe 4, 2026-12-19); other shapes' use of it is unmeasured. 1 by 1 for values made with the constructor; zero in a
    /// <c>default</c>, which a write that doesn't take <see cref="LightFields.Scale"/> never reads.
    /// </summary>
    public Vector2 Scale { get; init; } = Vector2.One;

    /// <summary>The scale the light editor's Size row holds each of X and Y to, and the most a record may keep (<see cref="LightRecords"/>).</summary>
    public const float MinScale = 0.01f, MaxScale = 20f;

    /// <summary>The scale held to <see cref="MinScale"/> to <see cref="MaxScale"/> on each axis; one that isn't finite stays as it is, for <see cref="Problem"/> to refuse.</summary>
    public static Vector2 ClampScale(Vector2 scale) => new(ClampSide(scale.X), ClampSide(scale.Y));

    private static float ClampSide(float side) => float.IsFinite(side) ? Math.Clamp(side, MinScale, MaxScale) : side;

    /// <summary>These values with <paramref name="fields"/> taken from <paramref name="other"/>.</summary>
    public LightValues With(LightValues other, LightFields fields) => new(
        Take(fields, LightFields.LightFlags) ? other.LightFlags : LightFlags,
        Take(fields, LightFields.LightShape) ? other.LightShape : LightShape,
        Take(fields, LightFields.Color) ? other.Color : Color,
        Take(fields, LightFields.Intensity) ? other.Intensity : Intensity,
        Take(fields, LightFields.ShadowPlaneNear) ? other.ShadowPlaneNear : ShadowPlaneNear,
        Take(fields, LightFields.ShadowPlaneFar) ? other.ShadowPlaneFar : ShadowPlaneFar,
        Take(fields, LightFields.FalloffType) ? other.FalloffType : FalloffType,
        Take(fields, LightFields.FlatLightSkewAngleDegrees) ? other.FlatLightSkewAngleDegrees : FlatLightSkewAngleDegrees,
        Take(fields, LightFields.FalloffFactor) ? other.FalloffFactor : FalloffFactor,
        Take(fields, LightFields.SpotLightAngleDegrees) ? other.SpotLightAngleDegrees : SpotLightAngleDegrees,
        Take(fields, LightFields.AngularFalloffDegrees) ? other.AngularFalloffDegrees : AngularFalloffDegrees,
        Take(fields, LightFields.Range) ? other.Range : Range,
        Take(fields, LightFields.CharacterShadowRange) ? other.CharacterShadowRange : CharacterShadowRange,
        Take(fields, LightFields.Position) ? other.Position : Position,
        Take(fields, LightFields.Rotation) ? other.Rotation : Rotation)
    {
        Scale = Take(fields, LightFields.Scale) ? other.Scale : Scale,
    };

    /// <summary>
    /// Why <paramref name="fields"/> of these values can't be written, or null: a number that isn't finite, a shape outside 1 to 4, a flag
    /// ClientStructs doesn't name, a falloff type outside linear, quadratic and cubic, or a zero turn. A scale only has to be finite: a world
    /// light's scene object may hold any, and an import copies it.
    /// </summary>
    public string? Problem(LightFields fields)
    {
        if (Take(fields, LightFields.LightShape) && !LightDefaults.Spawnable(LightShape))
            return LightDefaults.ShapeRefused(LightShape);
        if (Take(fields, LightFields.LightFlags) && (LightFlags & ~KnownFlags) != 0)
            return $"Unknown light flags ({LightFlags}).";
        if (Take(fields, LightFields.FalloffType) && FalloffType > 2)
            return $"Falloff type {FalloffType} must be linear (0), quadratic (1) or cubic (2).";
        if (Take(fields, LightFields.Color) && !Finite(Color.X, Color.Y, Color.Z)
            || Take(fields, LightFields.Intensity) && !float.IsFinite(Intensity)
            || Take(fields, LightFields.ShadowPlaneNear) && !float.IsFinite(ShadowPlaneNear)
            || Take(fields, LightFields.ShadowPlaneFar) && !float.IsFinite(ShadowPlaneFar)
            || Take(fields, LightFields.FlatLightSkewAngleDegrees) && !Finite(FlatLightSkewAngleDegrees.X, FlatLightSkewAngleDegrees.Y)
            || Take(fields, LightFields.FalloffFactor) && !float.IsFinite(FalloffFactor)
            || Take(fields, LightFields.SpotLightAngleDegrees) && !float.IsFinite(SpotLightAngleDegrees)
            || Take(fields, LightFields.AngularFalloffDegrees) && !float.IsFinite(AngularFalloffDegrees)
            || Take(fields, LightFields.Range) && !float.IsFinite(Range)
            || Take(fields, LightFields.CharacterShadowRange) && !float.IsFinite(CharacterShadowRange)
            || Take(fields, LightFields.Position) && !Finite(Position.X, Position.Y, Position.Z)
            || Take(fields, LightFields.Scale) && !Finite(Scale.X, Scale.Y))
            return "Enter valid numbers.";
        if (Take(fields, LightFields.Rotation) && !(Finite(Rotation.X, Rotation.Y, Rotation.Z, Rotation.W) && Rotation.LengthSquared() > 1e-12f))
            return "The rotation is invalid.";
        return null;
    }

    /// <summary>The fields whose values differ from <paramref name="other"/>'s.</summary>
    public LightFields Differs(LightValues other)
    {
        var differs = LightFields.None;
        for (var bit = 1; bit < (int)LightFields.All; bit <<= 1)
            if (With(other, (LightFields)bit) != this)
                differs |= (LightFields)bit;
        return differs;
    }

    private static bool Take(LightFields fields, LightFields field) => (fields & field) != 0;

    private static bool Finite(params ReadOnlySpan<float> values)
    {
        foreach (var value in values)
            if (!float.IsFinite(value))
                return false;
        return true;
    }
}

/// <summary>
/// A light as the game holds it now: its values, the scene object's <c>ObjectFlags</c> (+0x38; Ktisis ORs in 2 on its lights, p6-map open
/// check 9) and whether its draw object is visible.
/// </summary>
internal readonly record struct LightRead(LightValues Values, ulong ObjectFlags, bool Visible);

/// <summary>
/// The state the scene light keeps for its texture: the low four bits of <c>DrawObject.OutlineFlags</c> (+0x89, ClientStructs'
/// <c>LoadState</c>), which the light's <c>UpdateRender</c> (vtable slot 4) moves on (offline, 2026-12-05).
/// </summary>
internal enum LightTextureState : byte
{
    None = 1,
    Loading = 2,
    Loaded = 3,
    Failed = 4,
}

/// <summary>
/// A light's texture as the game holds it: the scene light's texture handle (+0x98, ClientStructs' <c>ProjectedTexture</c>; 0 for none), its
/// state (<see cref="LightTextureState"/>, a raw nibble) and the render light's texture (+0x120; 0 until the game hands the loaded one over).
/// </summary>
internal readonly record struct LightTextureRead(nint Handle, byte State, nint RenderTexture);

/// <summary>A light the world walk found: its address (an identity key only) and the light as the game held it then.</summary>
internal readonly record struct WorldLightSeen(nint Address, LightRead Read);

/// <summary>
/// One walk of the world's objects (<see cref="ILightGame.WalkWorld"/>): the lights found, how many objects were looked at, how many had the
/// light type but weren't kept (another virtual table, or no render light), and whether a bound (count or depth) stopped it.
/// </summary>
internal sealed record WorldWalk(IReadOnlyList<WorldLightSeen> Lights, int Visited, int Skipped, bool Truncated)
{
    public static readonly WorldWalk Empty = new([], 0, 0, false);
}

/// <summary>A world light in the import list: its address, values and visibility as the walk read them, and its distance from the camera (null when the camera can't be read).</summary>
internal sealed record WorldLightView(nint Address, LightValues Values, bool Visible, float? Distance);

/// <summary>
/// A light imported from the world: the world light copied (its address, an identity key only), its position when copied (with the address,
/// what says it is still the same light), whether it was visible then (only then is it shown again), how many times the tick found it
/// visible again and hid it (p6-map open check 11), and its shape.
/// </summary>
internal sealed record LightImport(nint Original, Vector3 Position, bool WasVisible, int Rehides, uint LightShape);

/// <summary>What names a world light in a scene file, which holds no address: where it stands in the zone and its shape, as several can stand at one spot (a lamp's bulb and its cone).</summary>
internal sealed record WorldLightSpot(Vector3 Position, uint LightShape);

/// <summary>A world light turned off here without a copy (<see cref="LightList.SetWorldOn"/>): its position then, what says it is still the same light, and how many times the tick found it visible again and hid it.</summary>
internal sealed record WorldLightOff(Vector3 Position, int Rehides);

/// <summary>
/// A new light's values per shape, Brio's (<c>Game/World/LightingService.cs</c>, <c>SpawnGameLight</c>, lines 292 to 318, GPL-3.0): specular
/// highlights (Brio's <c>Reflection</c>), colour 20, intensity 1, quadratic falloff 1, spot angle 45 degrees, angular falloff 0.5 degrees, no flat
/// skew, character shadow range 110 and shadow planes 0.01 to 17; range 15 for a spot light, 10 for a flat light and 8 for a point light; a world
/// light's range is left as the game made it. Only shapes 1 to 4 are made (p6-map open check 12).
/// </summary>
internal static class LightDefaults
{
    /// <summary><c>Render.LightFlags.SpecularHighlights</c>, Brio's <c>Reflection</c>.</summary>
    public const uint SpecularHighlights = 1;

    /// <summary><c>Render.LightFalloffType.Quadratic</c>.</summary>
    public const uint Quadratic = 1;

    /// <summary>Whether a light of the shape may be made or given: world, point, spot and flat only, until open check 12 shows Line and Specular draw.</summary>
    public static bool Spawnable(uint shape) => shape is >= (uint)LightShapeId.WorldLight and <= (uint)LightShapeId.FlatLight;

    public static string ShapeRefused(uint shape) => shape is (uint)LightShapeId.Line or (uint)LightShapeId.Specular
        ? $"{(LightShapeId)shape} lights aren't supported yet. Use a world, point, spot or flat light."
        : $"Unknown light shape {shape}. Use a world, point, spot or flat light.";

    /// <summary>The shape's new values at the origin, unturned; null for a shape that isn't made.</summary>
    public static LightValues? For(uint shape) => Spawnable(shape)
        ? new LightValues(SpecularHighlights, shape, new Vector3(20f), 1f, 0.01f, 17f, Quadratic, Vector2.Zero, 1f, 45f, 0.5f, Range(shape), 110f,
            Vector3.Zero, Quaternion.Identity)
        : null;

    /// <summary>The fields a new light of the shape gets: all, but a world light's range.</summary>
    public static LightFields FieldsFor(uint shape) => shape == (uint)LightShapeId.WorldLight ? LightFields.All & ~LightFields.Range : LightFields.All;

    /// <summary>The fields a reset puts back to the shape's new values: those a new light gets, but its shape, place and turn.</summary>
    public static LightFields Resettable(uint shape) => FieldsFor(shape) & ~(LightFields.LightShape | LightFields.Position | LightFields.Rotation);

    /// <summary>
    /// The fields the light editor shows for a light of the shape: a world light has no range, only a spot light its spot angle, a spot or flat
    /// light its angular falloff (a flat light's edge softness, S0 probe 4), only a flat light its skew and its scale (the lit rectangle's size).
    /// </summary>
    public static LightFields Shown(uint shape)
    {
        var fields = LightFields.All;
        if (shape == (uint)LightShapeId.WorldLight)
            fields &= ~LightFields.Range;
        if (shape != (uint)LightShapeId.SpotLight)
            fields &= ~LightFields.SpotLightAngleDegrees;
        if (shape is not ((uint)LightShapeId.SpotLight or (uint)LightShapeId.FlatLight))
            fields &= ~LightFields.AngularFalloffDegrees;
        if (shape != (uint)LightShapeId.FlatLight)
            fields &= ~(LightFields.FlatLightSkewAngleDegrees | LightFields.Scale);
        return fields;
    }

    private static float Range(uint shape) => shape switch
    {
        (uint)LightShapeId.SpotLight => 15f,
        (uint)LightShapeId.FlatLight => 10f,
        (uint)LightShapeId.PointLight => 8f,
        _ => 0f,
    };
}

/// <summary>
/// A light's turn for a camera pose, Brio's free camera's (<c>Game/Camera/VirtualCamera.cs</c>, <c>FreeCameraRotationAsQuaternion</c>, GPL-3.0):
/// the light's +Z looks where the camera looks (-Z behind it), the axis Brio spawns its lights along and draws their cone and flat normal on.
/// Our free camera looks along +Z at yaw 0 (Brio's along -Z), so the turn is the camera's yaw and its pitch negated, with no half turn. Which
/// local axis a spot light shines along is p6-map open check 9; flip it here and the overlay follows.
/// </summary>
internal static class LightAim
{
    /// <summary>The light's local axis that looks where the camera looks.</summary>
    public static readonly Vector3 Forward = Vector3.UnitZ;

    public static Quaternion From(FreePose pose) => Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(pose.Yaw, -pose.Pitch, 0));
}

/// <summary>
/// The game calls lights make (<c>LightGame</c>). Every call but <see cref="Create"/>, <see cref="CameraSlot"/>, <see cref="WalkWorld"/> and
/// <see cref="FileExists"/> first checks that the address holds a scene light (its first word is the light virtual table), and does nothing, returning false or null,
/// when it doesn't. Framework thread only.
/// </summary>
internal interface ILightGame
{
    bool InGPose { get; }

    /// <summary>The game is shutting down (Dalamud's <c>IsFrameworkUnloading</c>): its scene goes with it, so no light is touched.</summary>
    bool Unloading { get; }

    /// <summary>Where the camera is and which way it looks: the free camera's pose while one flies, else the view's eye and direction; null when it can't be read.</summary>
    FreePose? CameraPose { get; }

    /// <summary>
    /// Where the subject a new light is for stands: the focus actor's eye (the first picked actor, else the posed one, else the GPose target,
    /// else your GPose actor); null when there is none, and then a new light's intensity is set for a subject <see cref="LightFixtures.SpawnDistance"/> away.
    /// </summary>
    Vector3? Subject => null;

    /// <summary>Makes a light with <paramref name="fields"/> of <paramref name="values"/> (shape 1 to 4); its address, or 0 with why not. A failure part way leaves nothing.</summary>
    (nint Address, string? Problem) Create(LightValues values, LightFields fields);

    /// <summary>Whether the address is a light this game made that still holds the light virtual table.</summary>
    bool Alive(nint address);

    /// <summary>The light as the game holds it now, or null when the address doesn't hold a light.</summary>
    LightRead? Read(nint address);

    /// <summary>Writes the fields to the light and has the game take them; false when the address doesn't hold a light.</summary>
    bool Write(nint address, LightValues values, LightFields fields);

    /// <summary>
    /// Shows or hides a light this game made by its draw object's visibility (<c>DrawObject.IsVisible</c>, as Ktisis hides a world light);
    /// false when it isn't alive.
    /// </summary>
    bool SetVisible(nint address, bool visible);

    /// <summary>Frees a light this game made; nothing when it isn't alive (only forgotten).</summary>
    void Destroy(nint address);

    /// <summary>
    /// The GPose camera light in the slot (0 to 2) when the slot holds a light with the light virtual table; 0 otherwise. Not gated on GPose:
    /// the exit's put-back runs a tick after the game's own GPose exit, and writes only while the slot still holds the same light.
    /// </summary>
    nint CameraSlot(int index);

    /// <summary>Turns the camera light in the slot off by the method; why not, or null.</summary>
    string? CameraLightOff(int index, CameraLightMethod method);

    /// <summary>
    /// Walks the world's objects, bounded, for its lights: objects whose type is a light and whose first word is the light virtual table
    /// (learned here when no light has been made yet), each read. Lights this game made and camera lights come too; the list leaves them out.
    /// Reads only; on demand, never each frame.
    /// </summary>
    WorldWalk WalkWorld();

    /// <summary>
    /// Shows or hides a light this game didn't make (a world light) by its draw object's visibility; false when the address doesn't hold a
    /// light, or holds one this game made or a camera light.
    /// </summary>
    bool SetWorldVisible(nint address, bool visible);

    /// <summary>Whether the game's data holds the file (Dalamud's <c>IDataManager.FileExists</c>).</summary>
    bool FileExists(string path);

    /// <summary>Why no light can be given a texture (a function the game's code didn't give exactly once), or null.</summary>
    string? TextureUnavailable { get; }

    /// <summary>
    /// Gives a light this game made, a spot or flat one holding no texture, the texture at the path (loaded by the game in the background);
    /// why not, or null. Refused while the light still holds a texture: <see cref="ClearTexture"/> it first.
    /// </summary>
    string? SetTexture(nint address, string path);

    /// <summary>Releases the texture of a light this game made (its handle and the render light's, each let go once) and marks it as holding none; false when it isn't alive.</summary>
    bool ClearTexture(nint address);

    /// <summary>The texture of a light this game made as the game holds it now, or null when it isn't alive.</summary>
    LightTextureRead? ReadTexture(nint address);

    /// <summary>
    /// Calls the light's <c>UpdateRender</c> (vtable slot 4), which hands a loaded texture to the render light (taking its own reference on it)
    /// and moves the state on; false when it isn't a light this game made.
    /// </summary>
    bool UpdateRender(nint address) => false;
}

/// <summary>
/// A light Instant Pose made, as the list shows it: its id (never another light's in the session; an undo that brings the light back gives it its own again), its label, its game address (an identity key
/// only), whether it was turned off, whether it was imported from a world light, that import while its original is still kept hidden, and the
/// texture path it was given (P9.7; null for none), and whether it is a studio set's matching light (<see cref="StudioSets"/>) or a duty
/// stage's light (<see cref="WorldStage"/>): the set's or the stage's, so no scene, autosave, lighting setup or light preset takes it. A light made
/// as a fixture keeps the fixture's name (<see cref="LightFixtures"/>), which the editor shows while the light still matches it.
/// </summary>
internal sealed record LightView(int Id, string Label, nint Address, bool Hidden, bool Imported = false, LightImport? Import = null, string? Gobo = null,
    bool Studio = false, bool Stage = false, string? Fixture = null)
{
    /// <summary>Whether the light belongs to a studio set or a stage, so it is left out of scenes, autosaves, lighting setups and light presets.</summary>
    public bool Unsaved => Studio || Stage;
}

/// <summary>A GPose camera light slot: its index (0 to 2), label, the light it holds now (0 for none or unseen), and the fields Instant Pose changed on it.</summary>
internal sealed record CameraLightView(int Index, string Label, nint Address, nint BaselineAddress, LightFields Touched);

/// <summary>
/// The lights in the GPose scene: those Instant Pose made (Brio's spawned lights, <c>Game/World/LightingService.cs</c>, and Ktisis's named
/// light list, <c>Scene/Modules/Lights/LightModule.cs</c>, GPL-3.0), each "Light N", made at the camera with Brio's values for its shape, edited,
/// reset to those values, turned off and on by its visibility (remembered; the intensity stays as set), moved to the camera, cloned (every field,
/// from one of ours or a camera light, as Brio's <c>LightingService.Clone</c> but with the flags, falloff type and skew too) and destroyed; and
/// GPose's three camera lights ("Camera light 1" to 3), looked at once a tick, edited the same way and turned off. Only
/// lights in this list are ever made or destroyed, each touched only while the game still holds it (<see cref="ILightGame.Alive"/>); one gone
/// by itself is forgotten with no call. A camera light keeps a baseline per slot: its values as found and the fields changed since, written
/// back (all, or some from the light editor) only while the slot still holds that same light, and dropped unwritten once the slot holds another or none (the game rebuilt it from
/// its own settings). World lights (P6.6a, p6-map decision 1, Ktisis's copy and hide: <c>Scene/Modules/Lights/LightModule.cs</c>
/// <c>AddFromOverworld</c> and <c>Scene/Entities/World/LightEntity.cs</c>, GPL-3.0) are found by a walk of the world on demand (the list leaves
/// out our lights and the camera lights) and imported: a new light, "World light N", with every field of the world light, and the original
/// hidden by its visibility. While the copy lives the tick keeps the original hidden, writing only when it reads visible again and only while
/// its address still holds a light at the position recorded at import; otherwise the original is let go, never written again. When the copy
/// goes (deleted, gone by itself, the exit) the original is shown again only if a fresh walk still finds a light at that address and position,
/// and only if it was visible when copied. A world light can also be turned off without a copy (<see cref="SetWorldOn"/>): hidden the same
/// way, kept hidden by the tick under the same checks, and shown again by its own switch or the exit after a fresh walk finds it at its place.
/// On unload in GPose the camera lights' baselines go back first (when GPose has ended they are dropped unwritten, the
/// game having taken its camera lights down), then the imported originals and the world lights turned off are shown again (also after GPose has ended: they are the zone's),
/// then every light made is destroyed, newest first; a zone change and logout forget all of it with no game call. A spot or flat light made
/// takes a texture (P9.7, Ktisis's gobos, <c>Scene/Modules/Lights/LightModule.cs</c> <c>UpdateSceneLightTexture</c>, GPL-3.0): checked
/// whole first (the path, the shape, the file), then any texture it holds released before the new one is set, as the game's setter never
/// releases one (Ktisis leaks the render light's on a remove; Brio refuses a replace); a shape change to point or world drops it first.
/// While a texture set here still loads, each tick calls the light's <c>UpdateRender</c> (<see cref="PollGobos"/>), as Brio does on its
/// lights every frame, so the loaded texture reaches the render light.
/// No game access: the offline tests compile this file. Framework thread only.
/// </summary>
/// <param name="clock">Milliseconds, for the texture poll's bound; <see cref="Environment.TickCount64"/> without it.</param>
internal sealed class LightList(ILightGame game, Action<string>? warn = null, Func<long>? clock = null)
{
    /// <summary>GPose's camera light slots.</summary>
    public const int CameraSlots = 3;

    /// <summary>How long, in milliseconds, the tick asks the game to hand over a texture still loading before it gives up.</summary>
    public const long GoboPollLimit = 10_000;

    /// <summary>The most world lights the light editor lists, nearest first.</summary>
    public const int WorldListCap = 50;

    public const string NotInGPose = "Enter GPose to change lights.";
    public const string NoCamera = "Couldn't read the camera. It may not be ready yet, or a cutscene is playing.";
    public const string NotFound = "That world light is gone. Refresh the list.";

    private readonly List<Light> lights = [];
    private readonly Baseline?[] baselines = new Baseline?[CameraSlots];
    private readonly Dictionary<nint, WorldLightOff> worldOff = [];
    private readonly HashSet<nint> worldLetGo = [];
    private readonly Func<long> clock = clock ?? (() => Environment.TickCount64);
    private int nextId = 1;

    private sealed record Light(int Id, string Label, nint Address)
    {
        /// <summary>Turned off by <see cref="SetVisible"/>.</summary>
        public bool Hidden { get; set; }

        /// <summary>Made by <see cref="Import"/>, or a scene's copy of a world light (<see cref="Adopt"/>).</summary>
        public bool Imported { get; set; }

        /// <summary>A studio set's matching light, made by <see cref="Load"/> for it.</summary>
        public bool Studio { get; init; }

        /// <summary>A duty stage's light, made by <see cref="Load"/> for it.</summary>
        public bool Stage { get; init; }

        /// <summary>The world light it was copied from, while that is still kept hidden; null once let go or shown again.</summary>
        public LightImport? Import { get; set; }

        /// <summary>The texture path given by <see cref="SetGobo"/>; null for none.</summary>
        public string? Gobo { get; set; }

        /// <summary>The fixture it was made as or given (<see cref="LightFixtures"/>); null for none.</summary>
        public string? Fixture { get; set; }

        /// <summary>The clock when <see cref="PollGobos"/> began asking the game to hand its texture over; null when it doesn't.</summary>
        public long? GoboPolling { get; set; }
    }

    /// <summary>A camera light's values when Instant Pose first changed it, and the fields changed since.</summary>
    private sealed class Baseline(nint address, LightValues found)
    {
        public readonly nint Address = address;
        public readonly LightValues Found = found;
        public LightFields Touched;
    }

    public int Count => lights.Count;

    public IReadOnlyList<LightView> Views => [.. lights.Select(View)];

    public LightView? Find(int id) => Get(id) is { } light ? View(light) : null;

    /// <summary>Whether the light is in the list, without reading it from the game.</summary>
    public bool Has(int id) => Get(id) != null;

    /// <summary>The light as the game holds it now, or null when it is gone or unknown.</summary>
    public LightRead? Read(int id) => Get(id) is { } light ? game.Read(light.Address) : null;

    public static string CameraLabel(int index) => $"Camera light {index + 1}";

    /// <summary>The world lights the last walk found, nearest the camera first (empty until a walk, and again after the exit or a zone change).</summary>
    public IReadOnlyList<WorldLightView> WorldLights { get; private set; } = [];

    /// <summary>The last walk as the game made it, for the report; null until a walk.</summary>
    public WorldWalk? LastWalk { get; private set; }

    /// <summary>The light made from the world light at the address while it keeps that one hidden, or null.</summary>
    public LightView? ImportedBy(nint original) => lights.FirstOrDefault(light => light.Import?.Original == original) is { } copy ? View(copy) : null;

    /// <summary>The world lights turned off here without a copy, by address.</summary>
    public IReadOnlyDictionary<nint, WorldLightOff> WorldOff => worldOff;

    /// <summary>World lights turned off here that were let go since without anyone turning them on (<see cref="KeepOriginalsHidden"/>), so undo doesn't take it for a change of yours.</summary>
    public IReadOnlySet<nint> WorldLetGo => worldLetGo;

    /// <summary>
    /// The lights found that aren't excluded (ours and the camera lights), once each, nearest <paramref name="from"/> first (a light whose
    /// distance can't be told last), then by address.
    /// </summary>
    public static IReadOnlyList<WorldLightView> Nearest(IEnumerable<WorldLightSeen> found, IReadOnlySet<nint> excluded, Vector3? from) =>
    [
        .. found.Where(seen => seen.Address != 0 && !excluded.Contains(seen.Address)).DistinctBy(seen => seen.Address)
            .Select(seen => new WorldLightView(seen.Address, seen.Read.Values, seen.Read.Visible, Distance(from, seen.Read.Values.Position)))
            .OrderBy(view => view.Distance ?? float.PositiveInfinity).ThenBy(view => view.Address),
    ];

    private static float? Distance(Vector3? from, Vector3 to) => from is { } at && Vector3.Distance(at, to) is var distance && float.IsFinite(distance) ? distance : null;

    /// <summary>Walks the world for its lights (GPose only): <see cref="WorldLights"/>, or none with why not.</summary>
    public (IReadOnlyList<WorldLightView> Lights, string? Problem) WalkWorld() => game.InGPose ? (Walk(), null) : ([], NotInGPose);

    /// <summary>
    /// Makes a new light, "World light N", with every field of the world light at the address (found again by a fresh walk; flags, falloff type,
    /// skew, place and turn included, checked as a clone's are), then hides the original by its visibility. The same world light isn't imported
    /// twice while its copy lives. A hide that fails deletes the copy. One turned off here (<see cref="SetWorldOn"/>) is hidden already: the
    /// copy takes it over as visible when copied, so the copy's going shows it again. The light, or null with why not.
    /// </summary>
    public (LightView? Light, string? Problem) Import(nint address)
    {
        if (!game.InGPose)
            return (null, NotInGPose);
        if (ImportedBy(address) is { } copy)
            return (null, $"That world light is already imported as {copy.Label}. Delete the copy to import it again.");
        if (Walk().FirstOrDefault(view => view.Address == address) is not { } found)
            return (null, NotFound);
        var (made, problem) = Make(found.Values, LightFields.All, imported: true);
        if (made == null)
            return (null, problem);
        var light = Get(made.Id)!;
        if (!HideOriginal(light, found))
        {
            Destroy(light);
            return (null, "The world light couldn't be hidden, so its copy was deleted.");
        }
        return (View(light), null);
    }

    /// <summary>How near, in metres, a world light must stand to where a scene saved it to be the one its copy was made from.</summary>
    private const float SamePlace = 0.01f;

    /// <summary>
    /// Makes each light the copy of the world light at its spot again (a scene's lights saved as copies), found by one fresh walk and hidden as
    /// <see cref="Import"/> hides it. One that no copy has goes first; when all there have one (the scene loaded beside its own lights), the copies
    /// share it, and it is shown again once the last goes. Why not, by id, for those that couldn't be.
    /// </summary>
    public IReadOnlyDictionary<int, string> Adopt(IReadOnlyList<(int Id, WorldLightSpot Original)> copies)
    {
        if (!game.InGPose)
            return copies.ToDictionary(copy => copy.Id, _ => NotInGPose);
        var problems = new Dictionary<int, string>();
        var world = Walk();
        foreach (var (id, original) in copies)
        {
            if (Get(id) is not { } light)
            {
                problems[id] = Unknown(id);
                continue;
            }
            var there = world.Where(view => view.Values.LightShape == original.LightShape && Vector3.Distance(view.Values.Position, original.Position) <= SamePlace).ToList();
            if ((there.FirstOrDefault(view => ImportedBy(view.Address) == null) ?? there.FirstOrDefault()) is not { } found)
                problems[id] = "it isn't in the zone now";
            else if (HideOriginal(light, found))
                light.Imported = true;
            else
                problems[id] = "the game refused it";
        }
        return problems;
    }

    /// <summary>
    /// Hides the world light found and keeps it as the light's original; one turned off here (<see cref="SetWorldOn"/>), or hidden for another copy
    /// of it, is taken over as visible. False when it couldn't be hidden.
    /// </summary>
    private bool HideOriginal(Light light, WorldLightView found)
    {
        var visible = worldOff.Remove(found.Address) || found.Visible || ImportedBy(found.Address)?.Import is { WasVisible: true };
        if (found.Visible && !SetOriginal(light.Label + ": the world light it was copied from", found.Address, false))
            return false;
        light.Import = new LightImport(found.Address, found.Values.Position, visible, 0, found.Values.LightShape);
        return true;
    }

    /// <summary>
    /// Turns a world light off or back on without a copy (GPose only). Off: found again by a fresh walk, refused when it is off in the zone
    /// already (Instant Pose turns on only what it turned off) or a copy keeps it hidden, then hidden by its visibility and remembered with its
    /// place; the tick keeps it hidden as an imported original. On: only one turned off here, shown again after a fresh walk finds it at that
    /// place; forgotten either way. Why not, or null.
    /// </summary>
    public string? SetWorldOn(nint address, bool on)
    {
        if (!game.InGPose)
            return NotInGPose;
        if (ImportedBy(address) is { } copy)
            return $"That world light is hidden while its copy, {copy.Label}, exists. Delete the copy to show it again.";
        if (on)
            return !worldOff.ContainsKey(address) ? "That world light wasn't turned off here."
                : ShowWorldOff([address]) == 1 ? null
                : "Couldn't turn the world light back on: it's gone, or the game refused.";
        if (worldOff.ContainsKey(address))
            return null;
        if (Walk().FirstOrDefault(view => view.Address == address) is not { } found)
            return NotFound;
        if (!found.Visible)
            return "That world light is already off in this zone.";
        return HideWorld(found) ? null : "Couldn't turn the world light off.";
    }

    /// <summary>
    /// <see cref="SetWorldOn"/> for several world lights at once, with one fresh walk: <paramref name="addresses"/>, or null for all (off: every
    /// light the walk finds; on: every one turned off here). Lights the walk doesn't find, off in the zone, hidden by a copy, or already as asked
    /// are skipped. How many changed, and a problem only when none could.
    /// </summary>
    public (int Done, string? Problem) SetWorldOnMany(IEnumerable<nint>? addresses, bool on)
    {
        if (!game.InGPose)
            return (0, NotInGPose);
        if (on)
        {
            var off = (addresses ?? worldOff.Keys).Where(worldOff.ContainsKey).Distinct().ToArray();
            if (off.Length == 0)
                return (0, "None of them were turned off here.");
            var shown = ShowWorldOff(off);
            return (shown, shown == 0 ? "Couldn't turn any of them back on: they're gone, or the game refused." : null);
        }
        var found = Walk();
        var asked = addresses?.ToHashSet();
        var done = 0;
        foreach (var view in found)
            if ((asked == null || asked.Contains(view.Address)) && view.Visible && !worldOff.ContainsKey(view.Address) && ImportedBy(view.Address) == null
                && HideWorld(view))
                done++;
        return (done, done == 0 ? "Couldn't turn any of them off: they're already off, hidden by a copy, or gone." : null);
    }

    /// <summary>Hides a world light the walk found and remembers it as turned off here; false when the game refused.</summary>
    private bool HideWorld(WorldLightView found)
    {
        if (!SetOriginal(WorldLabel(found.Address), found.Address, false))
            return false;
        worldOff[found.Address] = new WorldLightOff(found.Values.Position, 0);
        worldLetGo.Remove(found.Address);
        MarkSeen(found.Address, false);
        return true;
    }

    private static string WorldLabel(nint address) => $"The world light at 0x{address:X}";

    /// <summary>The last walk's entry for the address, with the visibility just written, so the list shows it until the next walk.</summary>
    private void MarkSeen(nint address, bool visible) =>
        WorldLights = [.. WorldLights.Select(view => view.Address == address ? view with { Visible = visible } : view)];

    /// <summary>
    /// Once a tick in GPose (p6-map open check 11 decides whether it is needed): each imported original kept hidden while its copy lives. It is
    /// written only when it reads visible again, and only while its address still holds a light (the virtual table) at the position recorded
    /// at import; when that fails it is let go with a warning and never written again (its address may hold another light by now). The world
    /// lights turned off here (<see cref="SetWorldOn"/>) the same, checked against the place recorded when turned off.
    /// </summary>
    public void KeepOriginalsHidden()
    {
        foreach (var light in lights)
        {
            if (light.Import is not { } import)
                continue;
            if (game.Read(import.Original) is not { } now || now.Values.Position != import.Position)
            {
                light.Import = null;
                warn?.Invoke($"{light.Label}: the world light it was copied from is gone, or another light has its address; it is let go and won't be shown again.");
                continue;
            }
            if (!now.Visible)
                continue;
            if (SetOriginal(light.Label + ": the world light it was copied from", import.Original, false))
                light.Import = import with { Rehides = import.Rehides + 1 };
            else
                light.Import = null;
        }
        foreach (var (address, off) in worldOff.ToArray())
        {
            if (game.Read(address) is not { } now || now.Values.Position != off.Position)
            {
                worldOff.Remove(address);
                worldLetGo.Add(address);
                warn?.Invoke($"{WorldLabel(address)}, turned off here, is gone, or another light has its address; it is let go and won't be turned on again.");
                continue;
            }
            if (!now.Visible)
                continue;
            if (SetOriginal(WorldLabel(address), address, false))
                worldOff[address] = off with { Rehides = off.Rehides + 1 };
            else
            {
                worldOff.Remove(address);
                worldLetGo.Add(address);
            }
        }
    }

    /// <summary>The camera light slots as the game holds them now (none outside GPose), with their baselines.</summary>
    public IReadOnlyList<CameraLightView> CameraViews => [.. Enumerable.Range(0, CameraSlots).Select(index =>
        new CameraLightView(index, CameraLabel(index), game.InGPose ? game.CameraSlot(index) : 0, baselines[index]?.Address ?? 0,
            baselines[index]?.Touched ?? LightFields.None))];

    /// <summary>
    /// Makes a light of the shape at the camera, looking where it looks, with Brio's values for the shape (<see cref="LightDefaults"/>) but the
    /// intensity of a normal key for the subject as far away as the camera is (<see cref="LightFixtures.KeyAt"/>; Brio's 1 saturates a face
    /// 2 m away). The light, or null with why not.
    /// </summary>
    public (LightView? Light, string? Problem) Add(uint shape)
    {
        if (!game.InGPose)
            return (null, NotInGPose);
        if (LightDefaults.For(shape) is not { } values)
            return (null, LightDefaults.ShapeRefused(shape));
        if (game.CameraPose is not { } pose || !FreeCameraMotion.Finite(pose))
            return (null, NoCamera);
        var intensity = LightFixtures.KeyAt(values.FalloffType, LightFixtures.Held(SubjectDistance(pose.Position)));
        return Make(values with { Intensity = intensity, Position = pose.Position, Rotation = LightAim.From(pose) }, LightDefaults.FieldsFor(shape));
    }

    /// <summary>
    /// Makes a light of the fixture at the camera, looking where it looks, with the fixture's values (<see cref="LightFixture.Values"/>), its
    /// intensity for the subject as far away as the camera is (<see cref="LightFixture.StartAt"/>). The light, or null with why not.
    /// </summary>
    public (LightView? Light, string? Problem) Add(LightFixture fixture)
    {
        if (!game.InGPose)
            return (null, NotInGPose);
        if (!LightDefaults.Spawnable(fixture.Shape))
            return (null, LightDefaults.ShapeRefused(fixture.Shape));
        if (game.CameraPose is not { } pose || !FreeCameraMotion.Finite(pose))
            return (null, NoCamera);
        var values = fixture.Values() with { Intensity = fixture.StartAt(SubjectDistance(pose.Position)), Position = pose.Position, Rotation = LightAim.From(pose) };
        var (made, problem) = Make(values, LightDefaults.FieldsFor(fixture.Shape));
        if (made == null)
            return (null, problem);
        Get(made.Id)!.Fixture = fixture.Name;
        return (Find(made.Id), null);
    }

    /// <summary>
    /// Gives the light the fixture's fields (<see cref="FixtureFields"/>: its shape, switches, colour, intensity, falloff type and factor, angles,
    /// range, skew and scale; never its position or rotation) and remembers the fixture. The falloff factor is the shape's new value, the one the
    /// fixture's starting intensity (<see cref="LightFixtures.KeyAt"/>) assumes, so an imported world light given a fixture matches a new one.
    /// The intensity is for the subject as far from the light as it stands (<see cref="LightFixture.StartAt"/>). Why not, or null.
    /// </summary>
    public string? SetFixture(int id, LightFixture fixture)
    {
        var distance = Read(id) is { } read ? SubjectDistance(read.Values.Position) : LightFixtures.SpawnDistance;
        if (Set(id, fixture.Values() with { Intensity = fixture.StartAt(distance) }, FixtureFields) is { } problem)
            return problem;
        Get(id)!.Fixture = fixture.Name;
        return null;
    }

    /// <summary>The fields <see cref="SetFixture"/> writes.</summary>
    public const LightFields FixtureFields = LightFields.LightShape | LightFields.LightFlags | LightFields.Color | LightFields.Intensity | LightFields.FalloffType
        | LightFields.FalloffFactor | LightFields.SpotLightAngleDegrees | LightFields.AngularFalloffDegrees | LightFields.Range | LightFields.FlatLightSkewAngleDegrees
        | LightFields.Scale;

    /// <summary>Remembers the fixture's name for the light (null for none; a scene's or another GPose Together member's, as saved) without writing a field. False for an unknown light.</summary>
    public bool NameFixture(int id, string? fixture)
    {
        if (Get(id) is not { } light)
            return false;
        light.Fixture = LightFixtures.Find(fixture)?.Name;
        return true;
    }

    /// <summary>
    /// Makes a new light with every field of the light (flags, falloff type and skew included), at its place and turn, switched on whatever
    /// the source's state, and given the source's texture (<see cref="SetGobo"/>) when it has one. The light, or null with why not; a light
    /// made whose texture failed comes with that problem, as <see cref="Load"/>'s does.
    /// </summary>
    public (LightView? Light, string? Problem) Clone(int id)
    {
        if (!game.InGPose)
            return (null, NotInGPose);
        if (Get(id) is not { } light)
            return (null, Unknown(id));
        if (!game.Alive(light.Address) || game.Read(light.Address) is not { } read)
            return (null, Gone(light));
        var (made, problem) = Make(read.Values, LightFields.All);
        if (made != null)
            Get(made.Id)!.Fixture = light.Fixture;
        if (made == null || light.Gobo is not { } gobo)
            return (made == null ? null : Find(made.Id), problem);
        var texture = SetGobo(made.Id, gobo);
        return (Find(made.Id), texture);
    }

    /// <summary>
    /// Makes a new light with every field of the values (a preset's, placed: <see cref="LightRecords.Place"/>), labelled <paramref name="label"/>
    /// (a scene's saved label; "Light N" without one), then turns it off when <paramref name="visible"/> is false and gives it the texture
    /// <paramref name="gobo"/> (<see cref="SetGobo"/>) when there is one; <paramref name="studio"/> marks a studio set's light and
    /// <paramref name="stage"/> a duty stage's; <paramref name="fixture"/> is the fixture's name it was saved with (<see cref="NameFixture"/>). The
    /// light, or null with why not; a light made whose turn off or texture failed comes with that problem.
    /// </summary>
    public (LightView? Light, string? Problem) Load(LightValues values, bool visible, string? label = null, string? gobo = null, bool studio = false,
        bool stage = false, string? fixture = null) => Load(null, values, visible, label, gobo, studio, stage, fixture);

    /// <summary>
    /// A light deleted before made again under its own <paramref name="id"/> (undo and redo), as <see cref="Load"/> makes one, at its old place in
    /// the list. The light, or null with why not; a light made whose turn off or texture failed comes with that problem.
    /// </summary>
    public (LightView? Light, string? Problem) PutBack(int id, LightValues values, bool visible, string label, string? gobo, string? fixture) =>
        Get(id) != null ? (null, $"Light {id} is still there.") : Load(id, values, visible, label, gobo, false, false, fixture);

    private (LightView? Light, string? Problem) Load(int? id, LightValues values, bool visible, string? label, string? gobo, bool studio, bool stage, string? fixture)
    {
        if (!game.InGPose)
            return (null, NotInGPose);
        var (made, problem) = Make(values, LightFields.All, label: label, studio: studio, stage: stage, back: id);
        if (made == null)
            return (made, problem);
        NameFixture(made.Id, fixture);
        var off = visible ? null : SetVisible(made.Id, false);
        var texture = gobo == null ? null : SetGobo(made.Id, gobo);
        return (Find(made.Id), off ?? texture);
    }

    /// <summary>Makes a new light with every field of the camera light in the slot (0 to 2), at its place and turn. The light, or null with why not.</summary>
    public (LightView? Light, string? Problem) CloneCamera(int index)
    {
        if (!game.InGPose)
            return (null, NotInGPose);
        if ((uint)index >= CameraSlots)
            return (null, UnknownSlot(index));
        if (ReadCamera(index) is not { } read)
            return (null, NotOn(index));
        return Make(read.Values, LightFields.All);
    }

    /// <summary>The camera light in the slot as the game holds it now; null outside GPose or when the slot holds no light.</summary>
    public LightRead? ReadCamera(int index) =>
        game.InGPose && (uint)index < CameraSlots && game.CameraSlot(index) is var address and not 0 ? game.Read(address) : null;

    /// <summary>
    /// Writes the fields to the light. A shape that takes no texture (point or world) drops the light's texture first, as a point light needs
    /// a cube texture and a world light none. Why not, or null.
    /// </summary>
    public string? Set(int id, LightValues values, LightFields fields)
    {
        if (!game.InGPose)
            return NotInGPose;
        if (values.Problem(fields) is { } refused)
            return refused;
        if (Get(id) is not { } light)
            return Unknown(id);
        string? problem = null;
        if (game.Alive(light.Address) && (fields & LightFields.LightShape) != 0 && !GoboPaths.Takes(values.LightShape) && light.Gobo != null
            && ClearGobo(id) is { } dropped)
            return dropped;
        if (game.Alive(light.Address) && Write(light.Address, values, fields, light.Label, out problem))
            return null;
        if (problem != null)
            return problem;
        return Gone(light);
    }

    /// <summary>
    /// Puts the fields of the light back to its shape's new values (<see cref="LightDefaults"/>), the intensity as <see cref="Add(uint)"/> sets
    /// it for the subject as far from the light as it stands; its shape, place and turn have none, nor a world light its range, so those are
    /// left. Why not, or null.
    /// </summary>
    public string? Reset(int id, LightFields fields)
    {
        if (!game.InGPose)
            return NotInGPose;
        if (Get(id) is not { } light)
            return Unknown(id);
        if (!game.Alive(light.Address) || game.Read(light.Address) is not { } read)
            return Gone(light);
        var shape = read.Values.LightShape;
        if (LightDefaults.For(shape) is not { } defaults)
            return LightDefaults.ShapeRefused(shape);
        var reset = fields & LightDefaults.Resettable(shape);
        if (reset == LightFields.None)
            return "Nothing to reset: shape, position and rotation have no default, nor does a world light's range.";
        var intensity = LightFixtures.KeyAt(defaults.FalloffType, LightFixtures.Held(SubjectDistance(read.Values.Position)));
        return Set(id, defaults with { Intensity = intensity }, reset);
    }

    /// <summary>How far the point is from the subject (<see cref="ILightGame.Subject"/>); <see cref="LightFixtures.SpawnDistance"/> with no subject or no finite distance.</summary>
    private float SubjectDistance(Vector3 from) =>
        game.Subject is { } subject && Vector3.Distance(from, subject) is var distance && float.IsFinite(distance) ? distance : LightFixtures.SpawnDistance;

    /// <summary>Puts the light under the camera, looking where it looks (<see cref="LightAim"/>), as a new light is made. Why not, or null.</summary>
    public string? MoveToCamera(int id)
    {
        if (!game.InGPose)
            return NotInGPose;
        if (game.CameraPose is not { } pose || !FreeCameraMotion.Finite(pose))
            return NoCamera;
        return Set(id, default(LightValues) with { Position = pose.Position, Rotation = LightAim.From(pose) }, LightFields.Position | LightFields.Rotation);
    }

    /// <summary>
    /// Turns the light on or off by its draw object's visibility, not its intensity (which stays as set); remembered, so the light editor shows it, a
    /// set keeps it and a delete or the exit destroys the light all the same. Why not, or null.
    /// </summary>
    public string? SetVisible(int id, bool visible)
    {
        if (!game.InGPose)
            return NotInGPose;
        if (Get(id) is not { } light)
            return Unknown(id);
        if (!game.Alive(light.Address))
            return Gone(light);
        bool done;
        try
        {
            done = game.SetVisible(light.Address, visible);
        }
        catch (Exception e)
        {
            var problem = $"Couldn't turn {light.Label} {(visible ? "on" : "off")}: {e.Message}";
            warn?.Invoke(problem);
            return problem;
        }
        if (!done)
            return Gone(light);
        light.Hidden = !visible;
        return null;
    }

    /// <summary>
    /// Gives a spot or flat light made here the texture at the path (a game file, <see cref="GoboPaths"/>). Everything is checked before the
    /// game is changed: the path, the light, its shape, whether textures can be set at all, the file. Then the texture it holds, if any, is
    /// released (<see cref="ILightGame.ClearTexture"/>) and only then the new one set, as the game's setter never lets an old one go. The game
    /// loads it in the background (<see cref="ReadGobo"/> tells when it has); with <paramref name="poll"/> each tick hands it over once loaded
    /// (<see cref="PollGobos"/>; the Bridge turns it off to see what the game does by itself). Why not, or null.
    /// </summary>
    public string? SetGobo(int id, string path, bool poll = true)
    {
        if (!game.InGPose)
            return NotInGPose;
        if (GoboPaths.Problem(path) is { } bad)
            return bad;
        if (Get(id) is not { } light)
            return Unknown(id);
        if (!game.Alive(light.Address) || game.Read(light.Address) is not { } read)
            return Gone(light);
        if (!GoboPaths.Takes(read.Values.LightShape))
            return GoboPaths.ShapeRefused;
        var what = light.Label;
        try
        {
            if (game.TextureUnavailable is { } unavailable)
                return unavailable;
            if (!game.FileExists(path))
                return $"Game file not found: {path}";
            if (Holds(light) && !game.ClearTexture(light.Address))
                return Gone(light);
            light.Gobo = null;
            light.GoboPolling = null;
            if (game.SetTexture(light.Address, path) is { } refused)
                return $"{what}: {refused}";
            light.Gobo = path;
            light.GoboPolling = poll ? clock() : null;
            return null;
        }
        catch (Exception e)
        {
            var problem = $"{what}: couldn't set the texture: {e.Message}";
            warn?.Invoke(problem);
            return problem;
        }
    }

    /// <summary>Releases the texture of a light made here (its handle and the render light's) and marks it as holding none. Why not, or null.</summary>
    public string? ClearGobo(int id)
    {
        if (!game.InGPose)
            return NotInGPose;
        if (Get(id) is not { } light)
            return Unknown(id);
        if (!game.Alive(light.Address))
            return Gone(light);
        try
        {
            if (!game.ClearTexture(light.Address))
                return Gone(light);
        }
        catch (Exception e)
        {
            var problem = $"{light.Label}: couldn't remove the texture: {e.Message}";
            warn?.Invoke(problem);
            return problem;
        }
        light.Gobo = null;
        light.GoboPolling = null;
        return null;
    }

    /// <summary>
    /// Each tick in GPose: a light whose texture was set here and still reads loading has its <c>UpdateRender</c> called
    /// (<see cref="ILightGame.UpdateRender"/>), which hands the texture to the render light once the game has loaded it, as Brio calls it on its
    /// lights every frame. Only while the state reads loading (on a light holding none the call would mark it loaded): once it reads anything
    /// else the poll stops; after <see cref="GoboPollLimit"/> it stops with a warning, as does a call that throws.
    /// </summary>
    private void PollGobos()
    {
        foreach (var light in lights)
        {
            if (light.GoboPolling is not { } since)
                continue;
            try
            {
                if (game.ReadTexture(light.Address) is not { State: (byte)LightTextureState.Loading })
                    light.GoboPolling = null;
                else if (clock() - since > GoboPollLimit)
                {
                    light.GoboPolling = null;
                    warn?.Invoke($"Light {light.Id} ({light.Label}): its texture {light.Gobo} still loads after {GoboPollLimit / 1000} s; Instant Pose stops handing it to the light.");
                }
                else
                    game.UpdateRender(light.Address);
            }
            catch (Exception e)
            {
                light.GoboPolling = null;
                warn?.Invoke($"Light {light.Id} ({light.Label}): handing its texture over failed: {e.GetType().Name}: {e.Message}");
            }
        }
    }

    /// <summary>The texture of a light made here as the game holds it now; null when it is gone or unknown.</summary>
    public LightTextureRead? ReadGobo(int id) => Get(id) is { } light ? game.ReadTexture(light.Address) : null;

    /// <summary>Whether the light holds a texture to release first: one it was given, or any handle the game reads on it.</summary>
    private bool Holds(Light light) =>
        light.Gobo != null || game.ReadTexture(light.Address) is { } held && (held.Handle != 0 || held.RenderTexture != 0);

    /// <summary>Shows an imported light's original again (<see cref="ShowOriginals"/>), then destroys the light. Why not, or null.</summary>
    public string? Delete(int id)
    {
        if (Get(id) is not { } light)
            return Unknown(id);
        ShowOriginals([light]);
        Destroy(light);
        return null;
    }

    /// <summary>
    /// Shows the imported originals again (<see cref="ShowOriginals"/>), then destroys every light made, newest first, the list emptied one at
    /// a time (never while walking it). While the game shuts down they are only forgotten (its scene goes with them). How many.
    /// </summary>
    public int DeleteAll()
    {
        var count = lights.Count;
        if (count > 0 && game.Unloading)
        {
            lights.Clear();
            warn?.Invoke($"The game is shutting down: {count} {(count == 1 ? "light was" : "lights were")} left to it.");
            return count;
        }
        ShowOriginals(lights);
        var copy = lights.ToArray();
        for (var i = copy.Length - 1; i >= 0; i--)
            Destroy(copy[i]);
        return count;
    }

    /// <summary>
    /// Shows the world lights these lights were imported from again, after one fresh walk: an original is written only when the walk still
    /// finds a light at its address and at the position recorded at import, only when it was visible then, and not while another copy of it
    /// stays (<see cref="Adopt"/>). Not gated on GPose (the exit runs after GPose has ended; the world lights are the zone's). Every import is
    /// dropped, written or not; while the game shuts down none is written. How many were shown.
    /// </summary>
    private int ShowOriginals(IEnumerable<Light> which)
    {
        var pending = which.Where(light => light.Import != null).ToArray();
        if (pending.Length == 0)
            return 0;
        if (game.Unloading)
        {
            foreach (var light in pending)
                light.Import = null;
            warn?.Invoke($"The game is shutting down: {pending.Length} hidden world {(pending.Length == 1 ? "light was" : "lights were")} left to it.");
            return 0;
        }
        var found = Walk();
        var shown = 0;
        foreach (var light in pending)
        {
            var import = light.Import!;
            light.Import = null;
            if (found.FirstOrDefault(view => view.Address == import.Original) is not { } now || now.Values.Position != import.Position)
            {
                warn?.Invoke($"{light.Label}: a fresh walk no longer finds the world light it was copied from; it is left as it is.");
                continue;
            }
            if (import.WasVisible && ImportedBy(import.Original) == null && SetOriginal(light.Label + ": the world light it was copied from", import.Original, true))
                shown++;
        }
        return shown;
    }

    /// <summary>
    /// Shows the world lights turned off here at the addresses again, as <see cref="ShowOriginals"/> does: after one fresh walk, only those it
    /// finds at the place recorded; every one forgotten, written or not; none written while the game shuts down. How many were shown.
    /// </summary>
    private int ShowWorldOff(IEnumerable<nint> which)
    {
        var pending = which.Where(worldOff.ContainsKey).Select(address => (Address: address, Off: worldOff[address])).ToArray();
        if (pending.Length == 0)
            return 0;
        foreach (var (address, _) in pending)
            worldOff.Remove(address);
        if (game.Unloading)
        {
            warn?.Invoke($"The game is shutting down: {pending.Length} world {(pending.Length == 1 ? "light" : "lights")} turned off here {(pending.Length == 1 ? "was" : "were")} left to it.");
            return 0;
        }
        var found = Walk();
        var shown = 0;
        foreach (var (address, off) in pending)
        {
            if (found.FirstOrDefault(view => view.Address == address) is not { } now || now.Values.Position != off.Position)
            {
                warn?.Invoke($"{WorldLabel(address)}, turned off here: a fresh walk no longer finds it; it is left as it is.");
                continue;
            }
            if (!SetOriginal(WorldLabel(address), address, true))
                continue;
            MarkSeen(address, true);
            shown++;
        }
        return shown;
    }

    /// <summary>
    /// Writes the fields to the camera light in the slot (0 to 2), taking its values as found first when Instant Pose hasn't changed this light
    /// yet. Why not, or null.
    /// </summary>
    public string? SetCamera(int index, LightValues values, LightFields fields)
    {
        if (!game.InGPose)
            return NotInGPose;
        if ((uint)index >= CameraSlots)
            return UnknownSlot(index);
        if (values.Problem(fields) is { } refused)
            return refused;
        var address = game.CameraSlot(index);
        if (address == 0)
            return NotOn(index);
        var baseline = baselines[index];
        if (baseline?.Address != address)
        {
            if (game.Read(address) is not { } found)
                return NotOn(index);
            baselines[index] = baseline = new Baseline(address, found.Values);
        }
        baseline.Touched |= fields;
        if (!Write(address, values, fields, CameraLabel(index), out var problem))
            return problem ?? NotOn(index);
        return null;
    }

    /// <summary>Turns the camera light in the slot off by the method; its baseline is dropped unwritten, as the game frees the light. Why not, or null.</summary>
    public string? CameraLightOff(int index, CameraLightMethod method)
    {
        if (!game.InGPose)
            return NotInGPose;
        if ((uint)index >= CameraSlots)
            return UnknownSlot(index);
        if (game.CameraSlot(index) == 0)
            return NotOn(index);
        baselines[index] = null;
        try
        {
            return game.CameraLightOff(index, method);
        }
        catch (Exception e)
        {
            return $"Couldn't turn {CameraLabel(index)} off: {e.Message}";
        }
    }

    /// <summary>
    /// Puts the fields of the camera light in the slot (those of them changed) back as Instant Pose found them, in GPose only and only while the
    /// slot still holds that same light (checked by its virtual table); they leave the baseline, which is dropped once none is left. A slot
    /// that holds another light or none drops its baseline unwritten. Why not, or null.
    /// </summary>
    public string? RestoreCamera(int index, LightFields fields)
    {
        if (!game.InGPose)
            return NotInGPose;
        if ((uint)index >= CameraSlots)
            return UnknownSlot(index);
        if (baselines[index] is not { } baseline || (baseline.Touched & fields) == LightFields.None)
            return $"{CameraLabel(index)} has no changes to reset.";
        if (game.CameraSlot(index) != baseline.Address)
        {
            baselines[index] = null;
            return $"{CameraLabel(index)} is now a different light, so nothing was reset.";
        }
        var back = baseline.Touched & fields;
        if (!Write(baseline.Address, baseline.Found, back, CameraLabel(index), out var problem))
            return problem ?? NotOn(index);
        baseline.Touched &= ~back;
        if (baseline.Touched == LightFields.None)
            baselines[index] = null;
        return null;
    }

    /// <summary>
    /// Puts each camera light's changed fields back as found, but only while its slot still holds that same light (checked by its virtual
    /// table); a light the slot no longer holds is skipped. Every baseline is dropped after. Nothing is written while the game shuts down, nor
    /// once GPose has ended: the exit runs a tick after the game's own, which takes its camera lights down, and a freed light's memory may
    /// still hold the table. How many lights were written.
    /// </summary>
    public int RestoreCameraLights()
    {
        var written = 0;
        for (var index = 0; index < CameraSlots; index++)
        {
            if (baselines[index] is not { } baseline)
                continue;
            baselines[index] = null;
            if (baseline.Touched == LightFields.None || game.Unloading)
                continue;
            if (!game.InGPose)
            {
                warn?.Invoke($"{CameraLabel(index)}: GPose has ended, so the game's camera light is left to it; nothing put back.");
                continue;
            }
            if (game.CameraSlot(index) != baseline.Address)
            {
                warn?.Invoke($"{CameraLabel(index)}: the slot no longer holds the light Instant Pose changed; nothing put back.");
                continue;
            }
            if (Write(baseline.Address, baseline.Found, baseline.Touched, CameraLabel(index), out _))
                written++;
        }
        return written;
    }

    /// <summary>
    /// GPose ended or the plugin unloads: the camera lights' baselines back first (before anything can free a light), then the imported
    /// originals shown again (Ktisis's order: the original back, then the copy deleted, so both are never off at once), then the world lights
    /// turned off here, then every light made destroyed; the last walk is dropped. How many of each (Shown counts both kinds of world light).
    /// </summary>
    public (int Restored, int Shown, int Destroyed) Exit()
    {
        var result = (RestoreCameraLights(), ShowOriginals(lights) + ShowWorldOff([.. worldOff.Keys]), DeleteAll());
        DropWalk();
        return result;
    }

    /// <summary>A zone change or logout: every light made, every import, every world light turned off, every camera light baseline and the last walk forgotten with no game call. How many lights.</summary>
    public int Forget()
    {
        var count = lights.Count;
        lights.Clear();
        worldOff.Clear();
        worldLetGo.Clear();
        Array.Clear(baselines);
        DropWalk();
        return count;
    }

    /// <summary>
    /// Each frame. Out of GPose, runs <see cref="Exit"/> for anything left (the GPose-end exit may not have run). In GPose, forgets lights gone by
    /// themselves (an imported one's original shown again as a delete would), drops the baseline of a slot that no longer holds its light,
    /// keeps the imported originals and the world lights turned off hidden (<see cref="KeepOriginalsHidden"/>) and hands loaded textures over (<see cref="PollGobos"/>).
    /// </summary>
    public void Step()
    {
        if (!game.InGPose)
        {
            if (lights.Count > 0 || worldOff.Count > 0 || baselines.Any(baseline => baseline != null))
                Exit();
            return;
        }
        for (var i = lights.Count - 1; i >= 0; i--)
            if (!game.Alive(lights[i].Address))
                Lose(lights[i], "the game no longer holds it");
        for (var index = 0; index < CameraSlots; index++)
            if (baselines[index] is { } baseline && game.CameraSlot(index) != baseline.Address)
                baselines[index] = null;
        KeepOriginalsHidden();
        PollGobos();
    }

    /// <summary>A walk of the world, with our lights and the camera lights left out, nearest the camera first; kept as <see cref="WorldLights"/>. A walk that throws finds nothing.</summary>
    private IReadOnlyList<WorldLightView> Walk()
    {
        WorldWalk walk;
        try
        {
            walk = game.WalkWorld();
        }
        catch (Exception e)
        {
            warn?.Invoke($"The world walk failed: {e.GetType().Name}: {e.Message}");
            walk = WorldWalk.Empty;
        }
        LastWalk = walk;
        var excluded = lights.Select(light => light.Address).ToHashSet();
        for (var index = 0; index < CameraSlots; index++)
            if (game.CameraSlot(index) is var camera and not 0)
                excluded.Add(camera);
        var from = game.CameraPose is { } pose && FreeCameraMotion.Finite(pose) ? pose.Position : (Vector3?)null;
        return WorldLights = Nearest(walk.Lights, excluded, from);
    }

    private void DropWalk()
    {
        WorldLights = [];
        LastWalk = null;
    }

    /// <summary>Shows or hides a world light (<paramref name="subject"/> names it in a warning); false with a warning when the game refused or threw.</summary>
    private bool SetOriginal(string subject, nint original, bool visible)
    {
        var what = visible ? "shown again" : "hidden";
        try
        {
            if (game.SetWorldVisible(original, visible))
                return true;
            warn?.Invoke($"{subject} isn't a light any more; it wasn't {what}.");
        }
        catch (Exception e)
        {
            warn?.Invoke($"{subject} couldn't be {what}: {e.GetType().Name}: {e.Message}");
        }
        return false;
    }

    /// <summary>
    /// Makes a light with the fields of the values (checked first) and lists it as <paramref name="label"/>, else the next "Light N" ("World
    /// light N" for an import). <paramref name="back"/> is the id of a light brought back, listed where it was. The light, or null with why not.
    /// </summary>
    private (LightView? Light, string? Problem) Make(LightValues values, LightFields fields, bool imported = false, string? label = null, bool studio = false,
        bool stage = false, int? back = null)
    {
        if (values.Problem(fields) is { } refused)
            return (null, refused);
        nint address;
        string? problem;
        try
        {
            (address, problem) = game.Create(values, fields);
        }
        catch (Exception e)
        {
            (address, problem) = (0, $"Couldn't create the light: {e.Message}");
        }
        if (address == 0)
            return (null, problem ?? "Couldn't create the light.");
        var id = back ?? nextId++;
        var light = new Light(id, label is { Length: > 0 } ? label : $"{(imported ? "World light" : "Light")} {id}", address) { Imported = imported, Studio = studio, Stage = stage };
        var next = lights.FindIndex(other => other.Id > id);
        lights.Insert(next < 0 ? lights.Count : next, light);
        return (View(light), null);
    }

    /// <summary>A light the game no longer holds: forgotten, and why.</summary>
    private string Gone(Light light)
    {
        Lose(light, "the game no longer holds it");
        return $"{light.Label} is gone.";
    }

    /// <summary>Runs the game's write: false with no problem when the address no longer holds a light, false with why when it threw (reported).</summary>
    private bool Write(nint address, LightValues values, LightFields fields, string what, out string? problem)
    {
        problem = null;
        try
        {
            return game.Write(address, values, fields);
        }
        catch (Exception e)
        {
            problem = $"{what}: couldn't apply the change: {e.Message}";
            warn?.Invoke(problem);
            return false;
        }
    }

    /// <summary>Stops keeping the light first, then destroys it; a throw is reported and the rest goes on.</summary>
    private void Destroy(Light light)
    {
        lights.Remove(light);
        try
        {
            game.Destroy(light.Address);
        }
        catch (Exception e)
        {
            warn?.Invoke($"Light {light.Id} ({light.Label}): the destroy failed: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>
    /// A light gone by itself: forgotten with no game call, as its address may hold something else now; an imported one's original is shown
    /// again as a delete would (<see cref="ShowOriginals"/>).
    /// </summary>
    private void Lose(Light light, string why)
    {
        lights.Remove(light);
        warn?.Invoke($"Light {light.Id} ({light.Label}) went by itself ({why}).");
        ShowOriginals([light]);
    }

    // Asked for every light several times a frame: no closure.
    private Light? Get(int id)
    {
        foreach (var light in lights)
            if (light.Id == id)
                return light;
        return null;
    }

    private static string Unknown(int id) => $"Light {id} doesn't exist.";

    private static string UnknownSlot(int index) => $"Camera light {index + 1} doesn't exist. There are {CameraSlots}.";

    private static string NotOn(int index) =>
        $"{CameraLabel(index)} isn't on, or can't be detected until a light has been added.";

    private static LightView View(Light light) =>
        new(light.Id, light.Label, light.Address, light.Hidden, light.Imported, light.Import, light.Gobo, light.Studio, light.Stage, light.Fixture);
}
