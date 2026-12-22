using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>An MCDF a spawn took, by its file name and size alone: a scene keeps no path (p8-map decision 9).</summary>
internal sealed record SceneMcdf(string Name, long Size);

/// <summary>A spawn's plugin links (decision 3): its collection, design and profile by id and name, Glamourer's state as base64, and its MCDF.</summary>
internal sealed record SceneLinks(PartnerLink? Collection, PartnerLink? Design, PartnerLink? Profile, string? Glamourer, SceneMcdf? Mcdf);

/// <summary>
/// One actor of a scene: your GPose character (<paramref name="You"/>, object 201) or one of Instant Pose's spawns. Its id (folders and camera
/// orbits name it), its saved name (<see cref="SceneNames"/>), its grounded spot and yaw and its model transform in the scene's frame, its pose
/// (the bones alone: the model transform is <paramref name="Model"/>), its look as a <c>.chara</c> whose nickname is the saved name, with the
/// toggles, tints and wetness no <c>.chara</c> has (<see cref="SceneLooks"/>; none in older files), whether it is hidden, for a spawn only its plugin links, its face expression weights (P9.8b; null for all 0, as older files read), and whether its name
/// is a player character's (<paramref name="Player"/>: a GPose Together member's, G4a), which a load's lists hide while Hide player names is on,
/// and whether GPose's motion freeze held it (<paramref name="Frozen"/>), which a load puts back right after its pose. Both written only when
/// set, so older files read as not. <paramref name="Rests"/>: the rest poses the pose was made on, by the body's partial (<see cref="Skeleton.Rests"/>),
/// so a load knows which bones' places mean the same on the actor (<see cref="SceneLoads.Positions"/>); null in older files.
/// </summary>
internal sealed record SceneActor(Guid Id, bool You, string Name, Vector3 Spot, float Yaw, ModelPose? Model, PoseFile? Pose, CharaFile? Look, bool Hidden = false,
    SceneLinks? Links = null, ExpressionWeights? Expressions = null, bool Player = false, bool Frozen = false, IReadOnlyDictionary<int, string>? Rests = null);

internal sealed record ScenePropEntry(Guid Id, PropRecord Prop);

/// <summary>
/// A light of a scene. <paramref name="World"/>: the world light it was copied from, at the world's position and not the frame's, as the zone's
/// lights don't move with the scene; null for a light that isn't a copy, and in older files.
/// </summary>
internal sealed record SceneLightEntry(Guid Id, LightRecord Light, WorldLightSpot? World = null);

/// <summary>
/// A camera of a scene: its record (no anchor, no orbit or tracked actor by name), the scene actor it orbits by id, whether it is the current
/// one, and the scene actor whose bones its record's tracking names (P9.6), by id.
/// </summary>
internal sealed record SceneCameraEntry(Guid Id, CameraRecord Camera, Guid? Orbit = null, bool Current = false, Guid? Track = null);

/// <summary>
/// A Lights folder's centre (lighting-setups-map L5, <see cref="LightSetupGroup"/>): where it stands and its yaw in the scene's frame, its Size
/// and Strength as multiples, its Turn in degrees, and the scene actor it was set on by id (null for none).
/// </summary>
internal sealed record SceneLightSetup(Vector3 Centre, float Yaw, float Size, float Turn, float Strength, Guid? Subject = null);

/// <summary>
/// A folder of the scene tree (decision 5): its parent folder, its children in order, items and folders by id, the group it holds (U2;
/// null in older files, whose folders may hold several groups' parts: a load splits them, <see cref="SceneTree.Restore"/>), and a Lights
/// folder's lighting setup centre (L5; null for none, and in older files).
/// </summary>
internal sealed record SceneFolder(Guid Id, string Name, Guid? Parent, bool Hidden, IReadOnlyList<Guid> Children, SceneGroup? Kind = null, SceneLightSetup? Setup = null);

/// <summary>
/// What a scene's effects follow, by the scene's ids: the light of the god rays and the actor the depth of field focuses on. The effects' own
/// record (<see cref="PostFxRecord"/>) names them by ids that hold for one session.
/// </summary>
internal sealed record SceneEffectLinks(Guid? Light, Guid? Actor);

/// <summary>
/// A whole scene (p8-map section 4, rows 166 and 168-170): when it was saved (UTC), the territory and map it was saved in, its origin, its
/// actors, props, lights and cameras (every position and turn in the origin's frame, <see cref="ScenePlacement"/>), the environment or null,
/// the folders, and an optional preview picture (a PNG or JPEG in base64), effects and height fog (saved with the environment part; older
/// scenes held it in <see cref="PostFxRecord.HeightFog"/>), both with the world's places as they were at the origin, not the frame's
/// (<see cref="SceneLoads.Effects"/>), what the effects follow (null in older files), and Slappy &amp; Grabby's setup (null for none).
/// </summary>
internal sealed record SceneRecord(DateTime Saved, uint Territory, uint Map, SceneOrigin Origin, IReadOnlyList<SceneActor> Actors, IReadOnlyList<ScenePropEntry> Props,
    IReadOnlyList<SceneLightEntry> Lights, IReadOnlyList<SceneCameraEntry> Cameras, EnvironmentRecord? Environment, IReadOnlyList<SceneFolder> Folders, string? Image = null,
    PostFxRecord? Effects = null, HeightFogSettings? Fog = null, SceneEffectLinks? EffectLinks = null, SceneSlappy? Slappy = null);

/// <summary>
/// A scene file read: the scene, with what was left out of it and why (each a sentence), or no scene and why the file was refused whole.
/// </summary>
internal sealed record SceneRead(SceneRecord? Scene, IReadOnlyList<string> LeftOut, string? Problem);

/// <summary>
/// What a scene keeps of a look beside its <c>.chara</c>, held in the same <see cref="CharaFile"/>: the hat, visor, weapon and Viera ears
/// toggles and the tints and wetness held on the actor (<see cref="HeldFields.Extended"/>). <see cref="CharaFiles.Write"/> leaves both out, so
/// an exported <c>.chara</c> stays as it is.
/// </summary>
internal static class SceneLooks
{
    /// <summary>
    /// The look with its toggles counted as given, on or off, and <paramref name="held"/> among its held values. <paramref name="hat"/>: the head
    /// slot, a hidden hat's too, which a <c>.chara</c> leaves out (null: the look's own). The weapons are hidden when
    /// <paramref name="weaponsHidden"/> says the main hand's is (null: by the flag).
    /// </summary>
    public static CharaFile With(CharaFile look, IEnumerable<KeyValuePair<HeldField, Vector4>> held, bool? weaponsHidden = null, LookGear? hat = null)
    {
        var all = new Dictionary<HeldField, Vector4>(look.Held);
        foreach (var (field, value) in held)
            all[field] = value;
        return look with
        {
            Present = look.Present | LookFields.Toggles, Held = all,
            Look = look.Look.WithHead(hat ?? look.Look.Gear[GearSlot.Head]) with { WeaponHidden = weaponsHidden ?? look.Look.WeaponHidden },
        };
    }

    /// <summary>
    /// Of the fields held on an actor (<paramref name="held"/>), those the look doesn't hold: let go as it goes on, so the actor shows the scene's
    /// look. None for an older file's, which doesn't say what was held.
    /// </summary>
    public static HeldFields Released(CharaFile look, HeldFields held) =>
        (look.Present & LookFields.Toggles) == LookFields.None ? HeldFields.None : look.Held.Keys.Aggregate(held, (left, field) => left & ~HeldLayout.Bit(field));

    /// <summary>The look's tints and wetness, in the fields' order.</summary>
    public static IEnumerable<KeyValuePair<HeldField, Vector4>> Held(CharaFile look) =>
        HeldLayout.In(HeldFields.Extended).Where(look.Held.ContainsKey).Select(field => KeyValuePair.Create(field, look.Held[field]));

    /// <summary>The look's tints and wetness alone, or null when it has none.</summary>
    public static CharaFile? HeldOnly(CharaFile look) =>
        new Dictionary<HeldField, Vector4>(Held(look)) is { Count: > 0 } held ? look with { Present = LookFields.None, Held = held } : null;
}

/// <summary>
/// The <c>.ipscene</c> file (p8-map decision 1 and section 4): one UTF-8 JSON object of at most <see cref="MaximumBytes"/>, embedding the records
/// Instant Pose already has (<see cref="PoseFiles"/>, <see cref="CharaFiles"/>, <see cref="LightRecords"/>, <see cref="CameraRecords"/>,
/// <see cref="EnvironmentRecords"/>) and <see cref="PropRecords"/>, in their own shapes. Every key is written; a value may be null where the
/// record allows it. Every number is written as JSON writes a float, so a scene round-trips exactly. Unlike Brio's and Ktisis's scenes,
/// nothing is trusted (Brio's reader trusts every length, Ktisis's swallows bad properties one by one). Refused whole, with why: a file over
/// the size, not JSON, a key repeated in any object (embedded records included), another type or version, a header part (time, territory,
/// map, origin) that isn't sound, more than one You, more than <see cref="MaxActors"/> actors, <see cref="PropSpawns.MaxProps"/> props,
/// <see cref="MaxLights"/> lights or <see cref="MaxCameras"/> cameras, an empty or repeated id, more than one current camera, a camera
/// orbiting or tracking the bones of (P9.6) or a light or prop attached to (P9.5) or a lighting setup centre set on (L5) an id that isn't an actor of the scene, and every folder problem (no
/// name, a parent that isn't another folder, a child that isn't in the scene or is listed twice, a parent and child that disagree, a cycle,
/// more than <see cref="MaxFolderDepth"/> levels).
/// Left out, each named, while the rest loads (decision 1: the user agrees first, P8.3b): an actor, prop, light or camera its own reader or
/// check refuses (a name over <see cref="ActorNames.MaxLength"/>, a number out of range or not finite, an unknown enum name, You with
/// links, an MCDF that isn't a file name alone, an anchor other than None, an orbit link by name, a bone link that can't be used), the
/// environment, the effects, the fog (optional, older files have none), the picture, a folder's lighting setup centre that can't be read or
/// isn't a Lights folder's (the folder stays, plain); a camera orbit, a light's or prop's bone link, a setup centre's actor or a folder child
/// naming a part left out goes with it. No game access:
/// the offline tests compile this file. Any thread.
/// </summary>
internal static class SceneRecords
{
    public const string Extension = ".ipscene";

    public const string TypeName = "Instant Pose Scene";

    public const int Version = 1;

    public const int MaximumBytes = 64 * 1024 * 1024;

    /// <summary>Every GPose actor index there is: 200 to 439.</summary>
    public const int MaxActors = GPoseIndices.Count;

    /// <summary>The most lights, and the most cameras: as many of a kind as GPose Together makes from the other players'.</summary>
    public const int MaxLights = Together.SceneSync.MaxTheirs, MaxCameras = Together.SceneSync.MaxTheirs;

    /// <summary>The longest folder name or link name.</summary>
    public const int MaxText = 256;

    /// <summary>The most levels of folders inside each other: the tree and its window walk them by recursion.</summary>
    public const int MaxFolderDepth = 32;

    private static readonly JsonWriterOptions WriteOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>An MCDF a spawn took from <paramref name="source"/>: its file name alone, never the folder it was in.</summary>
    public static SceneMcdf McdfReference(string source, long size) => new(Path.GetFileName(source), size);

    // ---- Checks ----

    /// <summary>Why the scene can't be written, or null. A read refuses the same, part by part or whole (see the class).</summary>
    public static string? Problem(SceneRecord scene)
    {
        if (!scene.Origin.IsValid || MathF.Abs(scene.Origin.Yaw) > MathF.PI)
            return "Its origin has an invalid position or rotation.";
        if (scene.Actors.Count > MaxActors)
            return $"It has more than {MaxActors} actors.";
        if (scene.Actors.Count(actor => actor.You) > 1)
            return "It has more than one entry for your character.";
        if (scene.Props.Count > PropSpawns.MaxProps)
            return $"It has more than {PropSpawns.MaxProps} props.";
        if (scene.Lights.Count > MaxLights)
            return $"It has more than {MaxLights} lights.";
        if (scene.Cameras.Count > MaxCameras)
            return $"It has more than {MaxCameras} cameras.";
        for (var i = 0; i < scene.Actors.Count; i++)
            if (ActorProblem(scene.Actors[i]) is { } why)
                return $"Actor {i + 1}: {why}";
        var actors = scene.Actors.Select(actor => actor.Id).ToHashSet();
        for (var i = 0; i < scene.Props.Count; i++)
            if ((PropRecords.Problem(scene.Props[i].Prop) ?? LinkProblem(scene.Props[i].Prop.Link, actors)) is { } why)
                return $"Prop {i + 1}: {why}";
        for (var i = 0; i < scene.Lights.Count; i++)
            if ((LightProblem(scene.Lights[i].Light) ?? WorldProblem(scene.Lights[i].World) ?? LinkProblem(scene.Lights[i].Light.Link, actors)) is { } why)
                return $"Light {i + 1}: {why}";
        for (var i = 0; i < scene.Cameras.Count; i++)
            if (CameraProblem(scene.Cameras[i], actors) is { } why)
                return $"Camera {i + 1}: {why}";
        if (scene.Cameras.Count(camera => camera.Current) > 1)
            return "More than one camera is marked current.";
        if (scene.Environment is { } environment && EnvironmentRecords.Problem(environment) is { } world)
            return $"Environment: {world}";
        if (scene.Effects is { } effects && PostFxRecords.Problem(effects) is { } fx)
            return $"Effects: {fx}";
        if (scene.Fog is { } fog && PostFxRecords.HeightFogProblem(fog) is { } foggy)
            return $"Fog: {foggy}";
        if (scene.EffectLinks is { Light: { } followed } && scene.Lights.All(light => light.Id != followed))
            return "Effects: the god rays follow a light that isn't in the scene.";
        if (scene.EffectLinks is { Actor: { } focused } && !actors.Contains(focused))
            return "Effects: the depth of field focuses on an actor that isn't in the scene.";
        if (scene.Image is { } image && ImageProblem(image) is { } picture)
            return $"Thumbnail: {picture}";
        return IdProblem(scene) ?? FolderProblem(scene);
    }

    /// <summary>Why the actor can't be kept in a scene, or null.</summary>
    public static string? ActorProblem(SceneActor actor)
    {
        if (string.IsNullOrWhiteSpace(actor.Name))
            return "It has no name.";
        if (actor.Name.Trim().Length > ActorNames.MaxLength)
            return $"Its name is longer than {ActorNames.MaxLength} characters.";
        if (!CameraMaths.Finite(actor.Spot) || !float.IsFinite(actor.Yaw) || MathF.Abs(actor.Yaw) > MathF.PI)
            return "It has an invalid position or rotation.";
        if (actor.Model is { } model && (!model.Original.IsValid || !model.Value.IsValid))
            return "Its model transform is invalid or scaled to zero.";
        if (actor.Pose is { } pose && PoseProblem(pose) is { } bones)
            return bones;
        if (actor.Look is { } look && LookProblem(look) is { } drawn)
            return drawn;
        if (actor.Look is { } worn && SceneLooks.Held(worn).Any(pair => !Finite(pair.Value)))
            return "Its tints or wetness have an invalid number.";
        if (actor.You && actor.Links != null)
            return "Your character has plugin links, which only spawned actors keep.";
        if (actor.Expressions is { } expressions && ExpressionWeights.Problem(expressions) is { } weights)
            return weights;
        if (actor.Rests is { } rests && RestsProblem(rests) is { } resting)
            return resting;
        return actor.Links is { } links ? LinksProblem(links) : null;
    }

    /// <summary>Why the rest poses (<see cref="Skeleton.Rests"/>) can't be kept, or null.</summary>
    internal static string? RestsProblem(IReadOnlyDictionary<int, string> rests) =>
        rests.Any(rest => rest.Key < 0 || rest.Value.Length != 16 || !rest.Value.All(char.IsAsciiHexDigitUpper)) ? "Its rest poses are invalid." : null;

    /// <summary>
    /// Why the pose can't be kept: no bones, or a bone its reader would skip (not finite, or more than 1000 m out), found by reading it back
    /// as written.
    /// </summary>
    internal static string? PoseProblem(PoseFile pose)
    {
        if (pose.Bones.Count == 0)
            return "Its pose has no bones.";
        try
        {
            return BoneCount(PoseFiles.Parse(PoseFiles.Write(Bare(pose)))) == BoneCount(pose) ? null : PoseBoneSkipped;
        }
        catch (InvalidDataException e)
        {
            return $"Couldn't save its pose: {e.Message}";
        }
    }

    private const string PoseBoneSkipped = "Its pose has an invalid bone, or one more than 1000 m away.";

    private static readonly string[] PoseSlots = ["Bones", "MainHand", "OffHand", "Prop", "Ornament"];

    internal static int BoneCount(PoseFile pose) => pose.Bones.Count + pose.MainHand.Count + pose.OffHand.Count + pose.Prop.Count + pose.Ornament.Count;

    /// <summary>Why the look can't be kept: a number the writer can't write (not finite), or a file its reader refuses, found by reading it back.</summary>
    private static string? LookProblem(CharaFile look)
    {
        try
        {
            return CharaFiles.Read(Encoding.UTF8.GetBytes(CharaFiles.Write(look)), out var why) == null ? $"Its look can't be read back: {why}" : null;
        }
        catch (ArgumentException)
        {
            return "Its look has an invalid number.";
        }
    }

    private static string? LinksProblem(SceneLinks links)
    {
        foreach (var (link, what) in new[] { (links.Collection, "collection"), (links.Design, "design"), (links.Profile, "profile") })
            if (link != null && (link.Id == Guid.Empty || string.IsNullOrWhiteSpace(link.Name) || link.Name.Length > MaxText))
                return $"Its {what} has no ID, no name or a name longer than {MaxText} characters.";
        if (links.Glamourer != null && !IsBase64(links.Glamourer))
            return "Its Glamourer state is damaged.";
        if (links.Mcdf is not { } mcdf)
            return null;
        if (string.IsNullOrWhiteSpace(mcdf.Name) || mcdf.Name != Path.GetFileName(mcdf.Name) || mcdf.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return "Its MCDF must be a file name without a folder.";
        if (!mcdf.Name.EndsWith(McdfFiles.Extension, StringComparison.OrdinalIgnoreCase))
            return $"Its MCDF's name doesn't end in {McdfFiles.Extension}.";
        if (mcdf.Size is <= 0 or > McdfFiles.MaxSourceBytes)
            return $"Its MCDF's size ({mcdf.Size} bytes) must be 1 to {McdfFiles.MaxSourceBytes} bytes.";
        return null;
    }

    internal static string? LightProblem(LightRecord light) =>
        light.Anchor != CameraAnchor.None ? "It's anchored to an actor; scene lights use the scene's origin instead." : LightRecords.Problem(light);

    private static string? WorldProblem(WorldLightSpot? world) => world != null && !CameraMaths.Finite(world.Position) ? "The world light it was copied from has an invalid position." : null;

    private static bool Finite(Vector4 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z) && float.IsFinite(value.W);

    /// <summary>Why a light's or prop's bone link can't be kept in a scene: it names an actor that isn't the scene's. Null for none.</summary>
    private static string? LinkProblem(BoneLinkRecord? link, HashSet<Guid> actors) =>
        link != null && !actors.Contains(link.Actor) ? "It's attached to an actor that isn't in the scene." : null;

    /// <summary>Why the camera can't be kept in a scene, or null; its orbit is checked against <paramref name="actors"/> when given.</summary>
    internal static string? CameraProblem(SceneCameraEntry camera, HashSet<Guid>? actors)
    {
        var record = camera.Camera;
        if (record.Kind is not (CameraKind.Game or CameraKind.Free))
            return "Its kind isn't Game or Free.";
        if (string.IsNullOrWhiteSpace(record.Name))
            return "It has no name.";
        if (record.Anchor != CameraAnchor.None)
            return "It's anchored to an actor; scene cameras use the scene's origin instead.";
        if (record.Orbit != null)
            return "It orbits an actor by name; scene cameras need the actor's id.";
        if (!record.View.Finite || !CameraMaths.Finite(record.Setup.Offset) || record.Setup.Fixed is { } at && !CameraMaths.Finite(at) ||
            record.Setup.Ortho && !float.IsFinite(record.Setup.OrthoHeight))
            return "Its view or settings are invalid.";
        if (record.Kind == CameraKind.Free && (record.Free is not { } free || !FreeCameraMotion.Finite(free.Pose) || !float.IsFinite(free.Speed)))
            return "Its free camera settings are missing or invalid.";
        if (camera.Orbit is { } orbit && (record.Kind != CameraKind.Game || orbit == Guid.Empty || actors != null && !actors.Contains(orbit)))
            return "It orbits an actor that isn't in the scene, or it's a free camera.";
        if (record.Track is { Actor: not null })
            return "It tracks bones by actor name; scene cameras need the actor's id.";
        if ((camera.Track == null) != (record.Track == null))
            return "It has tracked bones without their actor, or an actor without bones.";
        if (camera.Track is { } tracked && (record.Kind != CameraKind.Game || tracked == Guid.Empty || actors != null && !actors.Contains(tracked)))
            return "It tracks bones of an actor that isn't in the scene, or it's a free camera.";
        return null;
    }

    /// <summary>
    /// Why a folder of <paramref name="kind"/> can't keep the lighting setup centre, or null: it isn't a Lights folder, a value isn't finite,
    /// the yaw is past half a turn, Size or Strength isn't above 0, Turn is past 180°, or its actor's id is empty. Whether that actor is in the
    /// scene is the scene's check.
    /// </summary>
    internal static string? SetupProblem(SceneLightSetup setup, SceneGroup? kind)
    {
        if (kind != SceneGroup.Lights)
            return "only a lights folder can hold one";
        if (!CameraMaths.Finite(setup.Centre) || !float.IsFinite(setup.Yaw) || MathF.Abs(setup.Yaw) > MathF.PI)
            return "its centre or rotation is invalid";
        if (!(setup.Size > 0) || !float.IsFinite(setup.Size) || !(setup.Strength > 0) || !float.IsFinite(setup.Strength) || !float.IsFinite(setup.Turn) ||
            MathF.Abs(setup.Turn) > LightSetupMath.MaxTurn)
            return "its Size, Turn or Strength is invalid";
        return setup.Subject == Guid.Empty ? "its actor's id is empty" : null;
    }

    internal static string? ImageProblem(string image)
    {
        if (image.Length > (PoseFiles.MaximumImageBytes + 2) / 3 * 4)
            return $"The thumbnail is larger than {PoseFiles.MaximumImageBytes / (1024 * 1024)} MB.";
        try
        {
            return PoseFiles.ImageProblem(Convert.FromBase64String(image));
        }
        catch (FormatException)
        {
            return "The thumbnail is damaged.";
        }
    }

    private static bool IsBase64(string text) => text.Length > 0 && Convert.TryFromBase64String(text, new byte[text.Length / 4 * 3 + 3], out _);

    private static string? IdProblem(SceneRecord scene)
    {
        var seen = new HashSet<Guid>();
        foreach (var id in scene.Actors.Select(actor => actor.Id).Concat(scene.Props.Select(prop => prop.Id)).Concat(scene.Lights.Select(light => light.Id))
                     .Concat(scene.Cameras.Select(camera => camera.Id)).Concat(scene.Folders.Select(folder => folder.Id)))
        {
            if (id == Guid.Empty)
                return "An id is empty.";
            if (!seen.Add(id))
                return $"The id {id} is given twice.";
        }
        return null;
    }

    /// <summary>The folders' problems; the ids are unique by now (<see cref="IdProblem"/>).</summary>
    private static string? FolderProblem(SceneRecord scene)
    {
        var folders = scene.Folders.ToDictionary(folder => folder.Id);
        var items = scene.Actors.Select(actor => actor.Id).Concat(scene.Props.Select(prop => prop.Id)).Concat(scene.Lights.Select(light => light.Id))
            .Concat(scene.Cameras.Select(camera => camera.Id)).ToHashSet();
        var actors = scene.Actors.Select(actor => actor.Id).ToHashSet();
        var listed = new HashSet<Guid>();
        foreach (var folder in scene.Folders)
        {
            if (string.IsNullOrWhiteSpace(folder.Name) || folder.Name.Trim().Length > MaxText)
                return $"Folder {folder.Id} has no name, or one longer than {MaxText} characters.";
            if (folder.Setup is { } setup &&
                (SetupProblem(setup, folder.Kind) ?? (setup.Subject is { } subject && !actors.Contains(subject) ? "it was set on an actor that isn't in the scene" : null)) is { } bad)
                return $"Folder '{folder.Name}': its lighting setup can't be kept: {bad}.";
            if (folder.Parent is { } parent)
            {
                if (parent == folder.Id || !folders.TryGetValue(parent, out var above))
                    return $"Folder '{folder.Name}' has a parent that isn't a folder in the scene.";
                if (!above.Children.Contains(folder.Id))
                    return $"Folder '{folder.Name}' is missing from its parent's children.";
            }
            foreach (var child in folder.Children)
            {
                if (!items.Contains(child) && !folders.ContainsKey(child))
                    return $"Folder '{folder.Name}' lists {child}, which isn't in the scene.";
                if (!listed.Add(child))
                    return $"{child} is listed more than once.";
                if (folders.TryGetValue(child, out var below) && below.Parent != folder.Id)
                    return $"Folder '{folder.Name}' lists folder '{below.Name}', which has a different parent.";
            }
        }
        foreach (var folder in scene.Folders)
        {
            var depth = 1;
            for (var at = folder.Parent; at is { } up; at = folders[up].Parent)
            {
                if (up == folder.Id)
                    return $"Folder '{folder.Name}' is inside itself.";
                if (++depth > MaxFolderDepth)
                    return $"Folder '{folder.Name}' is more than {MaxFolderDepth} levels deep.";
            }
        }
        return null;
    }

    // ---- Writing ----

    /// <summary>
    /// The scene as the file's UTF-8 JSON, or null with why it can't be written (<see cref="Problem"/>, or larger than <see cref="MaximumBytes"/>).
    /// Names are trimmed; each look's nickname is the actor's saved name; each pose is written without a model transform (the actor's own is).
    /// </summary>
    public static byte[]? Write(SceneRecord scene, out string? problem)
    {
        if (Problem(scene) is { } why)
        {
            problem = $"The scene can't be saved: {why}";
            return null;
        }
        var root = new JsonObject
        {
            ["TypeName"] = TypeName,
            ["Version"] = Version,
            ["Saved"] = Utc(scene.Saved).ToString("O", CultureInfo.InvariantCulture),
            ["Territory"] = scene.Territory,
            ["Map"] = scene.Map,
            ["Origin"] = new JsonObject { ["Position"] = CameraRecords.Array(scene.Origin.Position), ["Yaw"] = scene.Origin.Yaw },
            ["Actors"] = new JsonArray([.. scene.Actors.Select(actor => (JsonNode)WriteActor(actor))]),
            ["Props"] = new JsonArray([.. scene.Props.Select(prop => (JsonNode)new JsonObject { ["Id"] = Id(prop.Id), ["Prop"] = PropRecords.Write(prop.Prop with { Label = prop.Prop.Label.Trim() }) })]),
            ["Lights"] = new JsonArray([.. scene.Lights.Select(light => (JsonNode)WriteLight(light))]),
            ["Cameras"] = new JsonArray([.. scene.Cameras.Select(camera => (JsonNode)new JsonObject
            {
                ["Id"] = Id(camera.Id), ["Current"] = camera.Current, ["Orbit"] = camera.Orbit is { } orbit ? Id(orbit) : null, ["Camera"] = CameraRecords.Write(camera.Camera),
                ["Track"] = camera.Track is { } track ? Id(track) : null,
            })]),
            ["Environment"] = scene.Environment is { } environment ? EnvironmentRecords.Write(environment) : null,
            ["Effects"] = scene.Effects is { } effects ? PostFxRecords.Write(effects) : null,
            ["Fog"] = scene.Fog is { } fog ? PostFxRecords.WriteHeightFog(fog) : null,
            ["Folders"] = new JsonArray([.. scene.Folders.Select(folder => (JsonNode)new JsonObject
            {
                ["Id"] = Id(folder.Id), ["Name"] = folder.Name.Trim(), ["Parent"] = folder.Parent is { } parent ? Id(parent) : null, ["Hidden"] = folder.Hidden,
                ["Children"] = new JsonArray([.. folder.Children.Select(child => (JsonNode)Id(child))]),
                ["Kind"] = folder.Kind?.ToString(),
                ["Setup"] = folder.Setup is { } setup ? new JsonObject
                {
                    ["Centre"] = CameraRecords.Array(setup.Centre), ["Yaw"] = setup.Yaw, ["Size"] = setup.Size, ["Turn"] = setup.Turn, ["Strength"] = setup.Strength,
                    ["Subject"] = setup.Subject is { } subject ? Id(subject) : null,
                } : null,
            })]),
            ["Image"] = scene.Image,
        };
        if (scene.EffectLinks is { } followed)
            root["EffectLinks"] = new JsonObject { ["Light"] = followed.Light is { } lamp ? Id(lamp) : null, ["Actor"] = followed.Actor is { } focus ? Id(focus) : null };
        if (scene.Slappy is { } slappy)
            root["Slappy"] = SceneSlappies.Write(slappy);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, WriteOptions))
            root.WriteTo(writer);
        if (stream.Length > MaximumBytes)
        {
            problem = $"The scene can't be saved: it would be larger than {MaximumBytes / (1024 * 1024)} MB.";
            return null;
        }
        problem = null;
        return stream.ToArray();
    }

    private static JsonObject WriteActor(SceneActor actor)
    {
        var name = actor.Name.Trim();
        var node = new JsonObject
        {
            ["Id"] = Id(actor.Id),
            ["You"] = actor.You,
            ["Name"] = name,
            ["Spot"] = CameraRecords.Array(actor.Spot),
            ["Yaw"] = actor.Yaw,
            ["Model"] = actor.Model is { } model ? new JsonObject { ["Original"] = Write(model.Original), ["Value"] = Write(model.Value) } : null,
            ["Hidden"] = actor.Hidden,
            ["Links"] = actor.Links is { } links ? new JsonObject
            {
                ["Collection"] = Write(links.Collection),
                ["Design"] = Write(links.Design),
                ["Profile"] = Write(links.Profile),
                ["Glamourer"] = links.Glamourer,
                ["Mcdf"] = links.Mcdf is { } mcdf ? new JsonObject { ["Name"] = mcdf.Name, ["Size"] = mcdf.Size } : null,
            } : null,
            ["Pose"] = actor.Pose is { } pose ? JsonNode.Parse(PoseFiles.Write(Bare(pose))) : null,
            ["Look"] = actor.Look is { } look ? JsonNode.Parse(CharaFiles.Write(SceneNames.Look(look, name))) : null,
            ["Expressions"] = WriteExpressions(actor.Expressions),
        };
        // Only when set: an older reader never meets it on an ordinary actor.
        if (actor.Player)
            node["Player"] = true;
        if (actor.Frozen)
            node["Frozen"] = true;
        if (actor.Rests is { } rests)
            node["Rests"] = WriteRests(rests);
        if (actor.Look is { } worn && (worn.Present & LookFields.Toggles) != LookFields.None)
            node["Toggles"] = new JsonArray([.. ActorLook.Names(On(worn.Look) & worn.Present).Select(toggle => (JsonNode)toggle)]);
        if (actor.Look is { } dyed && SceneLooks.Held(dyed).ToList() is { Count: > 0 } held)
            node["Held"] = new JsonObject(held.Select(pair => KeyValuePair.Create(pair.Key.ToString(),
                (JsonNode?)new JsonArray([.. Enumerable.Range(0, HeldLayout.Components(pair.Key)).Select(i => (JsonNode)pair.Value[i])]))));
        return node;
    }

    internal static JsonObject WriteRests(IReadOnlyDictionary<int, string> rests) =>
        new(rests.OrderBy(rest => rest.Key).Select(rest => KeyValuePair.Create(rest.Key.ToString(CultureInfo.InvariantCulture), (JsonNode?)rest.Value)));

    private static JsonObject WriteLight(SceneLightEntry light)
    {
        var node = new JsonObject { ["Id"] = Id(light.Id), ["Light"] = LightRecords.Write(light.Light) };
        if (light.World is { } world)
            node["World"] = new JsonObject { ["Position"] = CameraRecords.Array(world.Position), ["LightShape"] = world.LightShape };
        return node;
    }

    /// <summary>The toggles that are on in the look.</summary>
    private static LookFields On(ActorLook look) =>
        (look.HatHidden ? LookFields.HatHidden : LookFields.None) | (look.VisorToggled ? LookFields.VisorToggled : LookFields.None) |
        (look.WeaponHidden ? LookFields.WeaponHidden : LookFields.None) | (look.VieraEarsHidden ? LookFields.VieraEarsHidden : LookFields.None);

    /// <summary>
    /// The weights' face, each slider above 0 by its id and, when some bone holds another weight than its slider's, those bones' weights by slider
    /// id and bone name (Bones), and the named expression worn (Worn, <see cref="WornFace.Write"/>); null for none.
    /// </summary>
    internal static JsonObject? WriteExpressions(ExpressionWeights? expressions)
    {
        if (expressions == null || expressions.IsZero)
            return null;
        var weights = new JsonObject();
        for (var i = 0; i < ExpressionData.Ids.Length; i++)
            if (expressions.Weights[i] != 0)
                weights[ExpressionData.Ids[i]] = expressions.Weights[i];
        var node = new JsonObject { ["RaceSexId"] = expressions.RaceSexId, ["Face"] = expressions.Face, ["Weights"] = weights };
        if (!expressions.Bones.IsEmpty)
        {
            var bones = new JsonObject();
            foreach (var slider in expressions.Bones.GroupBy(pair => pair.Key.Slider).OrderBy(group => group.Key))
                bones[ExpressionData.Ids[slider.Key]] = new JsonObject(slider.OrderBy(pair => pair.Key.Bone, StringComparer.Ordinal)
                    .Select(pair => KeyValuePair.Create(pair.Key.Bone, (JsonNode?)JsonValue.Create(pair.Value))));
            node["Bones"] = bones;
        }
        if (expressions.Worn is { } worn)
            node["Worn"] = worn.Write();
        return node;
    }

    private static JsonObject? Write(PartnerLink? link) => link == null ? null : new JsonObject { ["Id"] = Id(link.Id), ["Name"] = link.Name };

    internal static JsonObject Write(ActorTransform transform) => new()
    {
        ["Position"] = CameraRecords.Array(transform.Position),
        ["Rotation"] = new JsonArray(transform.Rotation.X, transform.Rotation.Y, transform.Rotation.Z, transform.Rotation.W),
        ["Scale"] = CameraRecords.Array(transform.Scale),
    };

    private static string Id(Guid id) => id.ToString("D");

    private static DateTime Utc(DateTime time) => time.Kind == DateTimeKind.Local ? time.ToUniversalTime() : DateTime.SpecifyKind(time, DateTimeKind.Utc);

    /// <summary>The pose's bones and slots alone: a scene keeps each actor's model transform itself, in its frame, never the world's.</summary>
    internal static PoseFile Bare(PoseFile pose) => pose with { ModelDifference = null, ModelAbsoluteValues = null, Position = null, Rotation = null, Scale = null };

    // ---- Reading ----

    /// <summary>The scene in <paramref name="bytes"/>, with what was left out, or why the file is refused whole.</summary>
    public static SceneRead Read(byte[] bytes) => Open(bytes, MaximumBytes, Parse, Refused);

    /// <summary>
    /// The JSON object in <paramref name="bytes"/> read by <paramref name="parse"/>, or <paramref name="refused"/> with why not: over
    /// <paramref name="maximum"/> bytes, not a JSON object, a key repeated in any object, or what <paramref name="parse"/> throws on what it can't read.
    /// </summary>
    internal static T Open<T>(byte[] bytes, int maximum, Func<JsonObject, T> parse, Func<string, T> refused)
    {
        if (bytes.Length > maximum)
            return refused($"it is larger than {maximum / (1024 * 1024)} MB");
        // Some tools write a byte order mark, which the JSON reader doesn't skip.
        var start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(bytes.AsMemory(start));
        }
        catch (JsonException e)
        {
            return refused($"it isn't JSON ({e.Message.TrimEnd('.')})");
        }
        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return refused("it isn't a JSON object");
            // JsonNode finds a repeated key only in an object it is asked about, and the pose reader never does: one walk finds them all.
            if (RepeatedKey(document.RootElement) is { } key)
                return refused($"the key {key} is repeated in an object");
            try
            {
                return parse(JsonObject.Create(document.RootElement)!);
            }
            catch (Exception e) when (Readable(e))
            {
                return refused(e.Message.TrimEnd('.'));
            }
        }
    }

    private static SceneRead Parse(JsonObject root)
    {
        if (CameraRecords.Required(root, "TypeName").GetValue<string>() != TypeName)
            return Refused("it isn't a scene file");
        var version = CameraRecords.Required(root, "Version").GetValue<int>();
        if (version != Version)
            return Refused(version > Version ? $"it was saved by a newer version (file version {version}); update the plugin to load it" : $"its file version {version} isn't supported");
        var saved = CameraRecords.Required(root, "Saved").GetValue<DateTimeOffset>().UtcDateTime;
        var territory = (uint)Whole(root, "Territory", 0, uint.MaxValue);
        var map = (uint)Whole(root, "Map", 0, uint.MaxValue);
        var originNode = CameraRecords.Required(root, "Origin");
        var origin = new SceneOrigin(CameraRecords.Vector3Of(originNode, "Position"), CameraRecords.Number(originNode, "Yaw"));
        var left = new List<string>();
        var dropped = new HashSet<Guid>();
        var actors = Parts(root, "Actors", "Actor", (item, id) => ReadActor(item, id, left), left, dropped);
        var props = Parts(root, "Props", "Prop", (item, id) => new ScenePropEntry(id, PropRecords.Read(CameraRecords.Required(item, "Prop"), out var why) ?? throw new InvalidDataException(why)),
            left, dropped);
        var lights = Parts(root, "Lights", "Light", ReadLight, left, dropped);
        var cameras = Parts(root, "Cameras", "Camera", ReadCamera, left, dropped);
        EnvironmentRecord? environment = null;
        if (Optional(root, "Environment") is { } world && (environment = EnvironmentRecords.Read(world, out var worldProblem)) == null)
            left.Add($"Skipped the environment: {worldProblem}");
        PostFxRecord? effects = null;
        if (root.TryGetPropertyValue("Effects", out var fxNode) && fxNode != null && (effects = PostFxRecords.Read(fxNode, out var fxProblem)) == null)
            left.Add($"Skipped the effects: {fxProblem}");
        // Older files have no Fog: theirs is in Effects, which a load falls back to.
        HeightFogSettings? fog = null;
        if (root.TryGetPropertyValue("Fog", out var fogNode) && fogNode != null)
        {
            if (fogNode is not JsonObject fogBlock)
                left.Add("Skipped the fog: it isn't an object.");
            else if ((fog = PostFxRecords.ReadHeightFog(fogBlock, out var fogProblem)) == null)
                left.Add($"Skipped the fog: {fogProblem}");
        }
        // Older files have no EffectLinks: their effects hold ids of the session they were saved in, which a load drops.
        SceneEffectLinks? effectLinks = null;
        try
        {
            effectLinks = root["EffectLinks"] switch
            {
                null => null,
                JsonObject node when effects != null => new SceneEffectLinks(node["Light"] is { } lamp ? GuidOf(lamp) : null, node["Actor"] is { } focus ? GuidOf(focus) : null),
                JsonObject => null,
                _ => throw new InvalidDataException("EffectLinks isn't an object or null"),
            };
        }
        catch (Exception e) when (Readable(e))
        {
            left.Add($"Skipped what the effects follow: {e.Message.TrimEnd('.')}.");
        }
        var image = Optional(root, "Image")?.GetValue<string>();
        if (image != null && ImageProblem(image) is { } picture)
        {
            left.Add($"Skipped the thumbnail: {picture}");
            image = null;
        }
        var folders = ReadFolders(root, left);

        // A camera orbit, bone link or folder child naming a part left out goes with it; one naming nothing at all is the scene's problem below.
        var kept = actors.Select(actor => actor.Id).Concat(props.Select(prop => prop.Id)).Concat(lights.Select(light => light.Id)).Concat(cameras.Select(camera => camera.Id))
            .ToHashSet();
        bool Gone(Guid id) => dropped.Contains(id) && !kept.Contains(id);
        for (var i = 0; i < cameras.Count; i++)
        {
            if (cameras[i].Orbit is not { } orbit || !Gone(orbit))
                continue;
            cameras[i] = cameras[i] with { Orbit = null };
            left.Add($"Camera {i + 1} orbited a skipped actor, so it no longer orbits anything.");
        }
        for (var i = 0; i < cameras.Count; i++)
        {
            if (cameras[i].Track is not { } tracked || !Gone(tracked))
                continue;
            cameras[i] = cameras[i] with { Track = null, Camera = cameras[i].Camera with { Track = null } };
            left.Add($"Camera {i + 1} tracked a skipped actor's bones, so it no longer tracks anything.");
        }
        // A light or prop attached to an actor left out stays, where it was saved, attached to nothing.
        for (var i = 0; i < props.Count; i++)
        {
            if (props[i].Prop.Link is not { } link || !Gone(link.Actor))
                continue;
            props[i] = props[i] with { Prop = props[i].Prop with { Link = null } };
            left.Add($"Prop {i + 1} was attached to a skipped actor. It stays where it was saved, unattached.");
        }
        for (var i = 0; i < lights.Count; i++)
        {
            if (lights[i].Light.Link is not { } link || !Gone(link.Actor))
                continue;
            lights[i] = lights[i] with { Light = lights[i].Light with { Link = null } };
            left.Add($"Light {i + 1} was attached to a skipped actor. It stays where it was saved, unattached.");
        }
        for (var i = 0; i < folders.Count; i++)
        {
            if (!folders[i].Children.Any(Gone))
                continue;
            folders[i] = folders[i] with { Children = [.. folders[i].Children.Where(child => !Gone(child))] };
            left.Add($"Folder '{folders[i].Name}' had items that were skipped.");
        }
        // A lighting setup centre set on an actor left out keeps its centre, set on no one.
        for (var i = 0; i < folders.Count; i++)
        {
            if (folders[i].Setup is not { Subject: { } subject } setup || !Gone(subject))
                continue;
            folders[i] = folders[i] with { Setup = setup with { Subject = null } };
            left.Add($"Folder '{folders[i].Name}': its lighting setup was set on a skipped actor, so it keeps its centre without one.");
        }
        if (effectLinks?.Light is { } gone && Gone(gone))
        {
            effectLinks = effectLinks with { Light = null };
            left.Add("The god rays followed a skipped light, so they no longer follow one.");
        }
        if (effectLinks?.Actor is { } absent && Gone(absent))
        {
            effectLinks = effectLinks with { Actor = null };
            left.Add("The depth of field focused on a skipped actor, so it no longer has a target.");
        }
        var slappy = SceneSlappies.Read(root["Slappy"], actors.Select(actor => actor.Id).ToHashSet(), left);
        var scene = new SceneRecord(saved, territory, map, origin, actors, props, lights, cameras, environment, folders, image, effects, fog, effectLinks, slappy);
        return Problem(scene) is { } problem ? Refused(problem.TrimEnd('.')) : new SceneRead(scene, left, null);
    }

    /// <summary>
    /// The array's parts, each read by <paramref name="read"/> with its id; one that can't be read is left out with a note, and its id, when it
    /// had one, is remembered as dropped.
    /// </summary>
    private static List<T> Parts<T>(JsonObject root, string key, string what, Func<JsonObject, Guid, T> read, List<string> left, HashSet<Guid> dropped)
    {
        if (CameraRecords.Required(root, key) is not JsonArray array)
            throw new InvalidDataException($"{key} isn't an array");
        var parts = new List<T>();
        for (var i = 0; i < array.Count; i++)
        {
            Guid? id = null;
            try
            {
                if (array[i] is not JsonObject item)
                    throw new InvalidDataException("it isn't a JSON object");
                id = IdOf(item, "Id");
                parts.Add(read(item, id.Value));
            }
            catch (Exception e) when (Readable(e))
            {
                if (id is { } known)
                    dropped.Add(known);
                left.Add($"Skipped {what.ToLowerInvariant()} {i + 1}: {e.Message.TrimEnd('.')}.");
            }
        }
        return parts;
    }

    /// <summary>
    /// The actor; an older file's Companion (a minion, mount or ornament the spawn had out, no longer spawned) is dropped with a note in
    /// <paramref name="left"/> once the actor reads, whatever its shape.
    /// </summary>
    private static SceneActor ReadActor(JsonObject item, Guid id, List<string> left)
    {
        var name = CameraRecords.Required(item, "Name").GetValue<string>().Trim();
        var model = Optional(item, "Model") switch
        {
            null => (ModelPose?)null,
            JsonObject node => new ModelPose(TransformOf(node, "Original"), TransformOf(node, "Value")),
            _ => throw new InvalidDataException("Model isn't an object or null"),
        };
        var companion = OldCompanion(item["Companion"]);
        var links = Optional(item, "Links") switch
        {
            null => null,
            JsonObject node => new SceneLinks(LinkOf(node, "Collection"), LinkOf(node, "Design"), LinkOf(node, "Profile"), Optional(node, "Glamourer")?.GetValue<string>(),
                Optional(node, "Mcdf") switch
                {
                    null => null,
                    JsonObject mcdf => new SceneMcdf(CameraRecords.Required(mcdf, "Name").GetValue<string>(), Whole(mcdf, "Size", 1, McdfFiles.MaxSourceBytes)),
                    _ => throw new InvalidDataException("Mcdf isn't an object or null"),
                }),
            _ => throw new InvalidDataException("Links isn't an object or null"),
        };
        var pose = Optional(item, "Pose") switch
        {
            null => null,
            JsonObject node => Bare(PoseOf(node)),
            _ => throw new InvalidDataException("Pose isn't an object or null"),
        };
        var look = Optional(item, "Look") switch
        {
            null => null,
            JsonObject node => SceneNames.Look(CharaFiles.Read(Encoding.UTF8.GetBytes(node.ToJsonString()), out var why) ?? throw new InvalidDataException(why), name),
            _ => throw new InvalidDataException("Look isn't an object or null"),
        };
        if (look != null)
            look = WornOf(item, look);
        // Older files have no Expressions: their weights are 0.
        var expressions = item["Expressions"] switch
        {
            null => null,
            JsonObject node => ExpressionsOf(node),
            _ => throw new InvalidDataException("Expressions isn't an object or null"),
        };
        // Older files have no Player: their names are no player's.
        var player = item["Player"] switch
        {
            null => false,
            JsonValue value when value.TryGetValue<bool>(out var set) => set,
            _ => throw new InvalidDataException("Player isn't true, false or null"),
        };
        // Older files have no Frozen: their actors' motion runs.
        var frozen = item["Frozen"] switch
        {
            null => false,
            JsonValue value when value.TryGetValue<bool>(out var set) => set,
            _ => throw new InvalidDataException("Frozen isn't true, false or null"),
        };
        // Older files have no Rests: a load goes by the look then.
        var rests = RestsOf(item["Rests"]);
        var actor = new SceneActor(id, CameraRecords.Required(item, "You").GetValue<bool>(), name, CameraRecords.Vector3Of(item, "Spot"), CameraRecords.Number(item, "Yaw"), model,
            pose, look, CameraRecords.Required(item, "Hidden").GetValue<bool>(), links, expressions, player, frozen, rests);
        if (ActorProblem(actor) is { } problem)
            throw new InvalidDataException(problem);
        if (companion != null)
            left.Add($"{name}'s {companion} isn't restored: companions are no longer spawned.");
        return actor;
    }

    /// <summary>
    /// The look with the actor's Toggles (the names of those on; the others are off) and Held (the tints and wetness by name, each its numbers).
    /// Older files have neither: their look says nothing of them.
    /// </summary>
    private static CharaFile WornOf(JsonObject item, CharaFile look)
    {
        switch (item["Toggles"])
        {
            case null:
                break;
            case JsonArray names:
                var on = names.Select(name => name?.GetValue<string>() ?? throw new InvalidDataException("Toggles holds a null")).ToHashSet(StringComparer.Ordinal);
                if (on.Except(ActorLook.Names(LookFields.Toggles)).FirstOrDefault() is { } unknown)
                    throw new InvalidDataException($"'{unknown}' isn't a toggle");
                look = look with
                {
                    Present = look.Present | LookFields.Toggles,
                    Look = look.Look with
                    {
                        HatHidden = on.Contains(nameof(LookFields.HatHidden)), VisorToggled = on.Contains(nameof(LookFields.VisorToggled)),
                        WeaponHidden = on.Contains(nameof(LookFields.WeaponHidden)), VieraEarsHidden = on.Contains(nameof(LookFields.VieraEarsHidden)),
                    },
                };
                break;
            default:
                throw new InvalidDataException("Toggles isn't an array or null");
        }
        switch (item["Held"])
        {
            case null:
                return look;
            case JsonObject held:
                var values = new Dictionary<HeldField, Vector4>(look.Held);
                foreach (var (name, _) in held)
                {
                    if (HeldLayout.Find(name) is not { } field || field.ToString() != name || (HeldLayout.Bit(field) & HeldFields.Extended) == HeldFields.None)
                        throw new InvalidDataException($"'{name}' isn't a tint or wetness");
                    var numbers = CameraRecords.Floats(held, name, HeldLayout.Components(field));
                    var value = Vector4.Zero;
                    for (var i = 0; i < numbers.Length; i++)
                        value[i] = numbers[i];
                    values[field] = value;
                }
                return look with { Held = values };
            default:
                throw new InvalidDataException("Held isn't an object or null");
        }
    }

    /// <summary>
    /// What an older file's Companion was (older scenes kept a spawn's minion, mount or ornament as Kind and Id): "minion", "mount",
    /// "ornament", or "companion" for a kind that can't be read; null for none. Never refuses: only what it was is said.
    /// </summary>
    private static string? OldCompanion(JsonNode? node) => node switch
    {
        null => null,
        JsonObject old => (old["Kind"] is JsonValue kind && kind.TryGetValue<string>(out var text) ? text : null) switch
        {
            "Companion" => "minion",
            "Mount" => "mount",
            "Ornament" => "ornament",
            _ => "companion",
        },
        _ => "companion",
    };

    /// <summary>
    /// The weights by slider id (an id not given is 0), and the bones holding another weight by slider id and bone name (older files have no
    /// Bones: every bone holds its slider's), and the named expression worn (none in older files). An unknown id, a bone without a name or a weight
    /// that isn't 0 to 1 throws.
    /// </summary>
    internal static ExpressionWeights? ExpressionsOf(JsonObject node)
    {
        if (CameraRecords.Required(node, "Weights") is not JsonObject given)
            throw new InvalidDataException("Expressions' Weights isn't an object");
        var weights = new float[ExpressionData.Ids.Length];
        foreach (var (key, value) in given)
            weights[SliderOf(key)] = WeightOf(value, key);
        var bones = ImmutableDictionary.CreateBuilder<(int Slider, string Bone), float>();
        switch (node["Bones"])
        {
            case null:
                break;
            case JsonObject sliders:
                foreach (var (key, value) in sliders)
                {
                    if (value is not JsonObject named)
                        throw new InvalidDataException($"Expressions' Bones {key} isn't an object");
                    var slider = SliderOf(key);
                    foreach (var (bone, weight) in named)
                        if ((bone.Length > 0 ? WeightOf(weight, $"{key} {bone}") : throw new InvalidDataException($"a {key} bone has no name")) is var held &&
                            held != weights[slider])
                            bones[(slider, bone)] = held;
                }
                break;
            default:
                throw new InvalidDataException("Expressions' Bones isn't an object or null");
        }
        var (raceSexId, face) = ((ushort)Whole(node, "RaceSexId", 1, ushort.MaxValue), (byte)Whole(node, "Face", 0, byte.MaxValue));
        var worn = node["Worn"] switch
        {
            null => null,
            JsonObject expression => WornFace.Read(expression),
            _ => throw new InvalidDataException("Expressions' Worn isn't an object or null"),
        };
        return ExpressionWeights.With(new ExpressionWeights(raceSexId, face, [.. weights]) { Bones = bones.ToImmutable() }, worn, raceSexId, face);

        static int SliderOf(string key) => ExpressionData.IndexOf(key) is var index and >= 0 ? index : throw new InvalidDataException($"'{key}' isn't an expression slider");

        static float WeightOf(JsonNode? value, string what) =>
            CameraRecords.Finite((value ?? throw new InvalidDataException($"{what} is null")).GetValue<float>(), what) is var weight and >= 0 and <= 1
                ? weight
                : throw new InvalidDataException($"its {what} weight {value} isn't 0 to 1");
    }

    /// <summary>The rest poses by partial, null for none; throws when they can't be read.</summary>
    internal static Dictionary<int, string>? RestsOf(JsonNode? rests) => rests switch
    {
        null => null,
        JsonObject node => node.ToDictionary(
            rest => int.TryParse(rest.Key, NumberStyles.None, CultureInfo.InvariantCulture, out var partial) && partial.ToString(CultureInfo.InvariantCulture) == rest.Key
                ? partial : throw new InvalidDataException($"Rests has '{rest.Key}', which isn't a number"),
            rest => rest.Value?.GetValue<string>() ?? throw new InvalidDataException("Rests holds a null")),
        _ => throw new InvalidDataException("Rests isn't an object or null"),
    };

    /// <summary>The embedded pose; a bone the pose reader skips (not finite, more than 1000 m out, unreadable) leaves the actor out rather than vanishing.</summary>
    internal static PoseFile PoseOf(JsonObject node)
    {
        PoseFile pose;
        try
        {
            pose = PoseFiles.Parse(Encoding.UTF8.GetBytes(node.ToJsonString()));
        }
        catch (InvalidDataException e)
        {
            throw new InvalidDataException($"its pose can't be read: {e.Message.TrimEnd('.', '?')}");
        }
        var written = PoseSlots.Sum(slot => node[slot] is JsonObject bones ? bones.Count : 0);
        return written == BoneCount(pose) ? pose : throw new InvalidDataException(PoseBoneSkipped);
    }

    private static SceneLightEntry ReadLight(JsonObject item, Guid id)
    {
        var light = LightRecords.Read(CameraRecords.Required(item, "Light"), out var why) ?? throw new InvalidDataException(why);
        // Only a copy of a world light has World; older files have none.
        var world = item["World"] is { } original ? new WorldLightSpot(CameraRecords.Vector3Of(original, "Position"), CameraRecords.Required(original, "LightShape").GetValue<uint>()) : null;
        return (LightProblem(light) ?? WorldProblem(world)) is { } problem ? throw new InvalidDataException(problem) : new SceneLightEntry(id, light, world);
    }

    private static SceneCameraEntry ReadCamera(JsonObject item, Guid id)
    {
        var record = CameraRecords.Read(CameraRecords.Required(item, "Camera"), out var why) ?? throw new InvalidDataException(why);
        // Older files have no Track.
        var camera = new SceneCameraEntry(id, record, Optional(item, "Orbit") is { } orbit ? GuidOf(orbit) : null, CameraRecords.Required(item, "Current").GetValue<bool>(),
            item["Track"] is { } track ? GuidOf(track) : null);
        return CameraProblem(camera, null) is { } problem ? throw new InvalidDataException(problem) : camera;
    }

    private static List<SceneFolder> ReadFolders(JsonObject root, List<string> left)
    {
        if (CameraRecords.Required(root, "Folders") is not JsonArray array)
            throw new InvalidDataException("Folders isn't an array");
        var folders = new List<SceneFolder>();
        foreach (var node in array)
        {
            if (node is not JsonObject item)
                throw new InvalidDataException("a folder isn't a JSON object");
            if (CameraRecords.Required(item, "Children") is not JsonArray children)
                throw new InvalidDataException("a folder's Children isn't an array");
            // Older files have no Kind; a name this version doesn't know counts as none, as the load works the group out from the children.
            SceneGroup? kind = item["Kind"] is JsonValue named && named.TryGetValue<string>(out var text) && Enum.TryParse<SceneGroup>(text, false, out var group) &&
                               Enum.IsDefined(group) && !char.IsDigit(text[0])
                ? group
                : null;
            var name = CameraRecords.Required(item, "Name").GetValue<string>().Trim();
            folders.Add(new SceneFolder(IdOf(item, "Id"), name,
                Optional(item, "Parent") is { } parent ? GuidOf(parent) : null, CameraRecords.Required(item, "Hidden").GetValue<bool>(),
                [.. children.Select(child => GuidOf(child ?? throw new InvalidDataException("a folder's Children holds a null")))], kind, SetupOf(item, name, kind, left)));
        }
        return folders;
    }

    /// <summary>
    /// A folder's lighting setup centre: null when it has none (older files have no Setup); one that can't be read or kept is skipped with a
    /// note, the folder kept plain.
    /// </summary>
    private static SceneLightSetup? SetupOf(JsonObject item, string name, SceneGroup? kind, List<string> left)
    {
        if (item["Setup"] is not { } node)
            return null;
        try
        {
            if (node is not JsonObject setup)
                throw new InvalidDataException("it isn't an object");
            var read = new SceneLightSetup(CameraRecords.Vector3Of(setup, "Centre"), CameraRecords.Number(setup, "Yaw"), CameraRecords.Number(setup, "Size"),
                CameraRecords.Number(setup, "Turn"), CameraRecords.Number(setup, "Strength"), setup["Subject"] is { } subject ? GuidOf(subject) : null);
            return SetupProblem(read, kind) is { } why ? throw new InvalidDataException(why) : read;
        }
        catch (Exception e) when (Readable(e))
        {
            left.Add($"Folder '{name}': skipped its lighting setup: {e.Message.TrimEnd('.')}.");
            return null;
        }
    }

    private static PartnerLink? LinkOf(JsonObject node, string name) => Optional(node, name) switch
    {
        null => null,
        JsonObject link => new PartnerLink(IdOf(link, "Id"), CameraRecords.Required(link, "Name").GetValue<string>()),
        _ => throw new InvalidDataException($"{name} isn't an object or null"),
    };

    internal static ActorTransform TransformOf(JsonNode node, string name)
    {
        var transform = CameraRecords.Required(node, name);
        var turn = CameraRecords.Floats(transform, "Rotation", 4);
        return new ActorTransform(CameraRecords.Vector3Of(transform, "Position"), new Quaternion(turn[0], turn[1], turn[2], turn[3]), CameraRecords.Vector3Of(transform, "Scale"));
    }

    /// <summary>A whole number from <paramref name="least"/> to <paramref name="most"/>, else it throws.</summary>
    internal static long Whole(JsonNode node, string name, long least, long most) => WholeValue(CameraRecords.Required(node, name), name, least, most);

    /// <summary><paramref name="count"/> whole numbers from 0 to <paramref name="most"/>, else it throws.</summary>
    internal static long[] Wholes(JsonNode node, string name, int count, long most) =>
        CameraRecords.Required(node, name) is JsonArray array && array.Count == count
            ? [.. array.Select(item => WholeValue(item ?? throw new InvalidDataException($"{name} holds a null"), name, 0, most))]
            : throw new InvalidDataException($"{name} isn't {count} whole numbers");

    private static long WholeValue(JsonNode value, string name, long least, long most) =>
        value is JsonValue number && number.GetValueKind() == JsonValueKind.Number && number.TryGetValue<long>(out var whole) && whole >= least && whole <= most
            ? whole
            : throw new InvalidDataException($"{name} {value.ToJsonString()} isn't a whole number from {least} to {most}");

    private static Guid IdOf(JsonNode node, string name) => GuidOf(CameraRecords.Required(node, name));

    private static Guid GuidOf(JsonNode node) =>
        Guid.TryParseExact(node.GetValue<string>(), "D", out var id) ? id : throw new InvalidDataException($"'{node.GetValue<string>()}' isn't an id");

    /// <summary>The key's value (null for a JSON null); throws when the key is missing.</summary>
    private static JsonNode? Optional(JsonObject node, string name) =>
        node.TryGetPropertyValue(name, out var value) ? value : throw new InvalidDataException($"{name} is missing");

    /// <summary>The first key repeated in any object of the document, or null.</summary>
    private static string? RepeatedKey(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                if (RepeatedKey(item) is { } found)
                    return found;
            return null;
        }
        if (element.ValueKind != JsonValueKind.Object)
            return null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!seen.Add(property.Name))
                return property.Name;
            if (RepeatedKey(property.Value) is { } found)
                return found;
        }
        return null;
    }

    internal static bool Readable(Exception e) =>
        e is InvalidOperationException or FormatException or JsonException or KeyNotFoundException or InvalidDataException or OverflowException or ArgumentException;

    private static SceneRead Refused(string why) => new(null, [], $"The scene can't be read: {why}.");
}
