using System.Numerics;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>Where the game draws a tracked actor: its draw object's position, its draw offset (Simple Heels' lift) and the game object's yaw.</summary>
internal readonly record struct ActorPlace(Vector3 Drawn, Vector3 DrawOffset, float Yaw);

/// <summary>
/// One tracked GPose actor as a scene capture sees it: its identity, whose it is (the actor list's kind), its game name (only ever kept out of
/// the file), the list's rename, where the game draws it (null without a draw object), its model transform edit, whether it is hidden, and for
/// a spawn of ours the spawn as <see cref="ActorSpawns"/> shows it, and its face expression weights (P9.8b).
/// </summary>
internal sealed record CaptureActor(ActorId Id, ActorKind Kind, string GameName, string? Rename, ActorPlace? Place, ModelPose? Model, bool Hidden,
    SpawnView? Spawn = null, ExpressionWeights? Expressions = null);

/// <summary>One of Instant Pose's lights: its label, the game's values for it now (null when the game no longer holds it), whether it is turned off, its list's id and its texture path.</summary>
internal sealed record CaptureLight(string Label, LightRead? Read, bool Hidden, int Id = 0, string? Gobo = null);

/// <summary>One camera of the Camera tab: its name and kind, its setup and view as a switch would save them (null when they can't be read), its free state, whether it is current, and its list's id.</summary>
internal sealed record CaptureCamera(string Name, CameraKind Kind, CameraSetup? Setup, CameraView? View, FreeState Free, bool Current, int Id = 0);

/// <summary>
/// The live session a capture reads: the territory and map, the tracked actors in the actor list's order, our props, lights and cameras, the
/// environment held, the Scene tab's folders (<see cref="SceneTree.Folders"/>) and the lights and props attached to bones (<see cref="BoneLinkList.Links"/>).
/// </summary>
internal sealed record SceneCaptureInput(uint Territory, uint Map, IReadOnlyList<CaptureActor> Actors, IReadOnlyList<PropView> Props, IReadOnlyList<CaptureLight> Lights,
    IReadOnlyList<CaptureCamera> Cameras, EnvironmentRecord? Environment, IReadOnlyList<SceneTreeFolder>? Folders = null,
    IReadOnlyDictionary<BoneLinkTarget, BoneLink>? Links = null);

/// <summary>The reads a capture makes per actor, only for the actors it keeps. None writes to the game or to a plugin.</summary>
internal interface ISceneReads
{
    /// <summary>The actor's final pose as the pose export writes it, or null with why.</summary>
    PoseFile? Pose(int objectIndex, out string? problem);

    /// <summary>The actor's drawn look as the <c>.chara</c> export writes it, or null with why.</summary>
    CharaFile? Look(int objectIndex, out string? problem);

    bool GlamourerAvailable { get; }

    /// <summary>The player Glamourer ties the actor to (<see cref="ILinkGame.Identity"/>), or null.</summary>
    LinkIdentity? Identity(ActorId actor);

    /// <summary>Glamourer's state of the actor. Glamourer makes one for an identity that has none, so it is asked only under <see cref="SceneCapture.ReadsGlamourer"/>.</summary>
    (LinkOutcome Outcome, string? State) Glamourer(int objectIndex);

    /// <summary>The file's size in bytes, or null when it isn't there.</summary>
    long? FileSize(string path);
}

/// <summary>A capture: the scene, or null with why nothing was captured, and what was left out of it, each with why.</summary>
internal sealed record SceneCaptured(SceneRecord? Scene, IReadOnlyList<string> LeftOut, string? Problem)
{
    /// <summary>What the scene holds, in one line.</summary>
    public string Summary => Scene is not { } scene
        ? Problem ?? "Nothing captured."
        : $"{Count(scene.Actors.Count, "actor")}, {Count(scene.Props.Count, "prop")}, {Count(scene.Lights.Count, "light")}, {Count(scene.Cameras.Count, "camera")}" +
          (scene.Environment != null ? ", the environment" : "");

    private static string Count(int count, string what) => $"{count} {what}{(count == 1 ? "" : "s")}";
}

/// <summary>
/// The live session captured into a <see cref="SceneRecord"/> (p8-map row P8.2, decisions 2, 3, 4 and 9). Taken: your GPose character (object
/// 201) as You and Instant Pose's settled spawns, in the actor list's order with You first; every other tracked actor (another plugin's, the
/// game's) is left out and listed, a spawn's minion, mount or ornament goes as its spawn's companion. Each actor is saved under its rename, else
/// "Actor N" numbered in the scene's order (You is 1), never a game name of any actor tracked (<see cref="SceneNames"/>). The origin is 201's
/// grounded drawn spot (its model transform's original when it has an edit) and its yaw, and every part is mapped with
/// <see cref="ScenePlacement.Into"/>. A spawn keeps its collection, design and profile by id and name; a link name holding a game name keeps
/// the id with a plain name. Glamourer's state is read only when <see cref="ReadsGlamourer"/> holds: Glamourer makes a state for an identity it
/// is asked about, so never on 201 or an actor Glamourer ties to anyone but the spawn's own name (decision 3). An MCDF is kept by its file
/// name and size, never its path, and left out when the file is gone or its name holds a game name. Props, lights and cameras (not the
/// default camera, the game's own) are kept with anchor None in the frame; a camera orbit, and a light's or prop's bone link (P9.5), becomes
/// the actor's id, or is dropped, listed, when that actor isn't saved. The environment is kept when it holds anything. The Scene tab's folders are kept with their names, parents and
/// hides, each child by the id the scene gave its part (<see cref="SceneTree.Record"/>), a part the scene leaves out left out of its folder
/// too (P8.4). Each part is checked as it is built, and one
/// that fails is left out with why, so the scene as a whole can be written. Refused whole without 201 tracked and drawn: a scene is never
/// placed by a zero origin (Brio's fallback). Nothing is written to the game or a plugin. No game access: the offline tests compile this file.
/// </summary>
internal static class SceneCapture
{
    public const string NoYou = "Your GPose character (object 201) isn't tracked: a scene is placed by it, so nothing was captured.";
    public const string YouNotDrawn = "Your GPose character isn't drawn yet: a scene is placed by it, so nothing was captured.";

    /// <summary>Whether actors of this kind are saved in a scene: you and our spawns (decision 2).</summary>
    public static bool Takes(ActorKind kind) => kind is ActorKind.Yours or ActorKind.Ours;

    /// <summary>The scene's origin from your GPose character: its grounded drawn spot (the original when it has a model transform edit) and its yaw.</summary>
    public static SceneOrigin Origin(CaptureActor you, ActorPlace place) =>
        new(ScenePlacement.Grounded(you.Model?.Original.Position ?? place.Drawn, place.DrawOffset), CameraMaths.Wrap(place.Yaw));

    /// <summary>
    /// Whether a capture may ask Glamourer for the actor's state (decision 3): a settled spawn of ours that Penumbra gives its own identity,
    /// which Glamourer ties to the spawn's own name and not to you.
    /// </summary>
    public static bool ReadsGlamourer(CaptureActor actor, LinkIdentity? identity) =>
        actor is { Kind: ActorKind.Ours, Spawn: { Settled: true, Parented: false } spawn } && actor.Id.ObjectIndex != GPoseIndices.First &&
        identity is { You: false } own && string.Equals(own.Name, spawn.Name, StringComparison.OrdinalIgnoreCase);

    public static SceneCaptured Capture(SceneCaptureInput input, ISceneReads reads, DateTime saved)
    {
        if (input.Actors.FirstOrDefault(actor => actor.Kind == ActorKind.Yours && actor.Id.ObjectIndex == GPoseIndices.First) is not { } you)
            return new SceneCaptured(null, [], NoYou);
        if (you.Place is not { } yourPlace)
            return new SceneCaptured(null, [], YouNotDrawn);
        var origin = Origin(you, yourPlace);
        if (!origin.IsValid)
            return new SceneCaptured(null, [], "Your GPose character's spot isn't finite, so nothing was captured.");
        var into = ScenePlacement.Into(origin);
        var left = new List<string>();
        var gameNames = input.Actors.Select(actor => actor.GameName.Trim()).Where(name => name.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var actors = new List<SceneActor>();
        var ids = new Dictionary<ActorId, Guid>();
        // Each part kept, by its live identity: the folders name their children by these.
        var items = new Dictionary<SceneItem, Guid>();
        foreach (var actor in input.Actors.OrderBy(actor => actor == you ? 0 : 1))
        {
            var index = actor.Id.ObjectIndex;
            if (actor.Kind == ActorKind.OursCompanion)
                continue;
            if (!Takes(actor.Kind) || actor.Kind == ActorKind.Yours && actor != you)
            {
                left.Add($"Object {index} was left out: it isn't Instant Pose's (another plugin's or the game's GPose actor); a scene keeps you and Instant Pose's spawns.");
                continue;
            }
            if (actor.Kind == ActorKind.Ours && actor.Spawn is not { Settled: true })
            {
                left.Add($"Object {index} was left out: it is still being drawn.");
                continue;
            }
            if (actor.Place is not { } place)
            {
                left.Add($"Object {index} was left out: it isn't drawn.");
                continue;
            }
            var name = Name(actor, actors.Count + 1, gameNames);
            var label = $"{name} (object {index})";
            var pose = reads.Pose(index, out var poseProblem);
            if (pose == null)
                left.Add($"{label}: its pose wasn't kept ({poseProblem ?? "it can't be read"}).");
            var look = reads.Look(index, out var lookProblem);
            if (look == null)
                left.Add($"{label}: its look wasn't kept ({lookProblem ?? "it can't be read"}).");
            CompanionPick? companion = null;
            SceneLinks? links = null;
            if (actor.Kind == ActorKind.Ours && actor.Spawn is { } spawn)
            {
                var pets = spawn.Companions.Picks.ToList();
                if (pets.Count > 0)
                    companion = pets[0];
                if (pets.Count > 1)
                    left.Add($"{label}: only its {pets[0]} is kept; a scene holds one companion per actor.");
                links = Links(actor, spawn, label, reads, gameNames, left);
            }
            var scene = new SceneActor(Guid.NewGuid(), actor == you, name, into.Point(ScenePlacement.Grounded(actor.Model?.Original.Position ?? place.Drawn, place.DrawOffset)),
                into.Facing(place.Yaw), actor.Model is { } model ? into.Model(model) : null, pose, look is { } drawn ? SceneNames.Look(drawn, name) : null, actor.Hidden,
                companion, links, pose != null ? actor.Expressions : null);
            if (SceneRecords.ActorProblem(scene) is { } why)
            {
                left.Add($"{label} was left out: {why}");
                continue;
            }
            actors.Add(scene);
            ids[actor.Id] = scene.Id;
            items[SceneItem.Actor(actor.Id, actor == you)] = scene.Id;
        }

        var props = new List<ScenePropEntry>();
        foreach (var view in input.Props)
        {
            var record = into.Prop(PropRecords.From(view)) with { Link = Link(BoneLinkTarget.Prop(view.Id), $"Prop {view.Id} ({view.Label})", input.Links, ids, left) };
            if (PropRecords.Problem(record) is { } why)
            {
                left.Add($"Prop {view.Id} ({view.Label}) was left out: {why}");
                continue;
            }
            props.Add(new ScenePropEntry(Guid.NewGuid(), record));
            items[SceneItem.Prop(view.Id)] = props[^1].Id;
        }

        var lights = new List<SceneLightEntry>();
        foreach (var light in input.Lights)
        {
            if (light.Read is not { } read)
            {
                left.Add($"{light.Label} was left out: the game no longer holds it.");
                continue;
            }
            var record = into.Light(LightRecords.From(light.Label, read.Values, !light.Hidden, CameraAnchor.None, Vector3.Zero, light.Gobo)) with
            {
                Link = Link(BoneLinkTarget.Light(light.Id), light.Label, input.Links, ids, left),
            };
            if (SceneRecords.LightProblem(record) is { } why)
            {
                left.Add($"{light.Label} was left out: {why}");
                continue;
            }
            lights.Add(new SceneLightEntry(Guid.NewGuid(), record));
            items[SceneItem.Light(light.Id)] = lights[^1].Id;
        }

        var cameras = new List<SceneCameraEntry>();
        foreach (var camera in input.Cameras)
        {
            // The default camera is the game's own: it holds nothing of the scene's.
            if (camera.Kind is not (CameraKind.Game or CameraKind.Free))
                continue;
            if (camera.Setup is not { } setup || camera.View is not { } view)
            {
                left.Add($"Camera '{camera.Name}' was left out: its values can't be read.");
                continue;
            }
            Guid? orbit = null;
            if (camera.Kind == CameraKind.Game && setup.Orbit is { } target)
            {
                if (ids.TryGetValue(target, out var id))
                    orbit = id;
                else
                    left.Add($"Camera '{camera.Name}' orbits object {target.ObjectIndex}, which the scene leaves out: it is kept without the orbit.");
            }
            Guid? tracked = null;
            CameraTrackLink? track = null;
            if (camera.Kind == CameraKind.Game && setup.Track is { } bones)
            {
                if (ids.TryGetValue(bones.Actor, out var id))
                    (tracked, track) = (id, new CameraTrackLink(bones.Mode, null, bones.Bones));
                else
                    left.Add($"Camera '{camera.Name}' tracks bones of object {bones.Actor.ObjectIndex}, which the scene leaves out: it is kept without the tracking.");
            }
            var entry = new SceneCameraEntry(Guid.NewGuid(),
                into.Camera(CameraRecords.From(camera.Kind, camera.Name, setup, view, camera.Free, null, CameraAnchor.None, Vector3.Zero, track)), orbit, camera.Current, tracked);
            if (SceneRecords.CameraProblem(entry, null) is { } why)
            {
                left.Add($"Camera '{camera.Name}' was left out: {why}");
                continue;
            }
            cameras.Add(entry);
            items[SceneItem.Camera(camera.Id)] = entry.Id;
        }

        EnvironmentRecord? environment = null;
        if (input.Environment is { HoldsAnything: true } held)
        {
            if (EnvironmentRecords.Problem(held) is { } why)
                left.Add($"The environment was left out: {why}");
            else
                environment = held;
        }

        var captured = new SceneRecord(saved, input.Territory, input.Map, origin, actors, props, lights, cameras, environment, SceneTree.Record(input.Folders ?? [], items));
        return SceneRecords.Problem(captured) is { } problem
            ? new SceneCaptured(null, left, $"The scene can't be saved: {problem}")
            : new SceneCaptured(captured, left, null);
    }

    /// <summary>
    /// The light's or prop's bone link with its actor by the id the scene gave it; null when it has none, or, listed, when the scene leaves its
    /// actor out (the light or prop is kept where it is, attached to nothing).
    /// </summary>
    private static BoneLinkRecord? Link(BoneLinkTarget target, string label, IReadOnlyDictionary<BoneLinkTarget, BoneLink>? links, Dictionary<ActorId, Guid> ids,
        List<string> left)
    {
        if (links == null || !links.TryGetValue(target, out var link))
            return null;
        if (ids.TryGetValue(link.Actor, out var id))
            return new BoneLinkRecord(id, link.Bone, link.Offset, link.Turn);
        left.Add($"{label} is attached to object {link.Actor.ObjectIndex}, which the scene leaves out: it is kept where it is, attached to nothing.");
        return null;
    }

    /// <summary>The actor's saved name (<see cref="SceneNames.Saved"/>): its rename, unless that is any tracked actor's game name; else "Actor N".</summary>
    private static string Name(CaptureActor actor, int number, HashSet<string> gameNames)
    {
        var name = SceneNames.Saved(actor.Rename, actor.GameName, number);
        return gameNames.Contains(name) ? SceneNames.Fallback(number) : name;
    }

    /// <summary>The spawn's links (decision 3), each one left out noted; null when it has none or Penumbra ties it to another object.</summary>
    private static SceneLinks? Links(CaptureActor actor, SpawnView spawn, string label, ISceneReads reads, HashSet<string> gameNames, List<string> left)
    {
        if (spawn.Parented)
        {
            left.Add($"{label}: its plugin links weren't kept: Penumbra ties it to another object's identity, so the scene keeps its look only.");
            return null;
        }
        string? state = null;
        if (reads.GlamourerAvailable)
        {
            if (ReadsGlamourer(actor, reads.Identity(actor.Id)))
            {
                var (outcome, read) = reads.Glamourer(actor.Id.ObjectIndex);
                if (outcome.Status == LinkStatus.Done && !string.IsNullOrEmpty(read))
                    state = read;
                else if (outcome.Status == LinkStatus.Locked)
                    left.Add($"{label}: its Glamourer state wasn't kept: another plugin locks it.");
                else if (outcome.Status is not (LinkStatus.Done or LinkStatus.Nothing or LinkStatus.NotLoaded))
                    left.Add($"{label}: its Glamourer state wasn't kept: Glamourer couldn't read it (error {outcome.Code}).");
            }
            else
                left.Add($"{label}: its Glamourer state wasn't read: Glamourer doesn't tie it to its own name, and a read would make a state for another player. Its look is kept.");
        }
        SceneMcdf? mcdf = null;
        if (spawn.Mcdf is { } on)
        {
            var reference = SceneRecords.McdfReference(on.Source, reads.FileSize(on.Source) ?? 0);
            if (reference.Size <= 0)
                left.Add($"{label}: its MCDF file is gone or empty, so the scene doesn't name it; its look is kept.");
            else if (gameNames.Any(name => reference.Name.Contains(name, StringComparison.OrdinalIgnoreCase)))
                left.Add($"{label}: its MCDF file's name holds a character's name, which a scene never keeps: rename the file to keep it.");
            else
                mcdf = reference;
        }
        if (spawn.CustomizePlus && spawn.ProfileLink == null)
            left.Add($"{label}: its Customize+ profile, copied from its source, has no id in Customize+, so the scene doesn't keep it.");
        var links = new SceneLinks(Plain(spawn.CollectionLink, "Collection", label, gameNames, left), Plain(spawn.DesignLink, "Design", label, gameNames, left),
            Plain(spawn.ProfileLink, "Profile", label, gameNames, left), state, mcdf);
        return links is { Collection: null, Design: null, Profile: null, Glamourer: null, Mcdf: null } ? null : links;
    }

    /// <summary>
    /// The link, its name replaced by <paramref name="what"/> when it holds a game name (the id still finds it); null, listed, for one a scene
    /// can't keep (no id, as Penumbra's None collection has, or no usable name), so the actor itself stays.
    /// </summary>
    private static PartnerLink? Plain(PartnerLink? link, string what, string label, HashSet<string> gameNames, List<string> left)
    {
        if (link == null)
            return null;
        if (link.Id == Guid.Empty || string.IsNullOrWhiteSpace(link.Name) || link.Name.Length > SceneRecords.MaxText)
        {
            left.Add($"{label}: its {what.ToLowerInvariant()} wasn't kept: it has no id or no usable name.");
            return null;
        }
        if (!gameNames.Any(name => link.Name.Contains(name, StringComparison.OrdinalIgnoreCase)))
            return link;
        left.Add($"{label}: its {what.ToLowerInvariant()}'s name holds a character's name, so the scene keeps it by its id alone.");
        return link with { Name = what };
    }
}

/// <summary>
/// A scene's file on disk (P8.2): written whole only once the bytes read back as the same scene with nothing left out, to a temp file beside
/// the target and then moved over it (<see cref="PoseFiles.Save"/>), so a scene is never left half written and a refused save leaves the old
/// file as it was. The Bridge's saves go only under the system's temp folder. The offline tests compile this file.
/// </summary>
internal static class SceneFiles
{
    /// <summary>Why a Bridge save may not write <paramref name="path"/>, or null: a <c>.ipscene</c> under <paramref name="root"/> (the system's temp folder).</summary>
    public static string? TestPathProblem(string path, string root) =>
        !string.Equals(Path.GetExtension(path), SceneRecords.Extension, StringComparison.OrdinalIgnoreCase)
            ? $"A scene file's name ends in {SceneRecords.Extension}."
            : CharaFiles.ExportPathProblem(path, root);

    /// <summary>
    /// Why the Bridge may not hand a scene load <paramref name="pick"/> as an MCDF file, or null: "" (ignore it), or a full path to a
    /// <c>.mcdf</c> under <paramref name="root"/> (the system's temp folder), as <see cref="TestPathProblem"/> holds the scene file.
    /// </summary>
    public static string? TestPickProblem(string pick, string root) =>
        pick == SceneLoads.Ignore ? null
        : !Path.IsPathFullyQualified(pick) ? $"An MCDF pick is a full path; {pick} isn't one."
        : !string.Equals(Path.GetExtension(pick), McdfFiles.Extension, StringComparison.OrdinalIgnoreCase) ? $"An MCDF file's name ends in {McdfFiles.Extension}."
        : CharaFiles.ExportPathProblem(pick, root);

    /// <summary>Writes the scene to <paramref name="path"/>, checked by reading it back first; its size in <paramref name="bytes"/>. Why not, or null.</summary>
    public static string? Save(string path, SceneRecord scene, out int bytes)
    {
        bytes = 0;
        if (PoseFiles.NameProblem(Path.GetFileNameWithoutExtension(path)) is { } name)
            return $"The scene can't be saved: {name}";
        if (SceneRecords.Write(scene, out var problem) is not { } written)
            return problem;
        var back = SceneRecords.Read(written);
        if (back.Scene == null || back.LeftOut.Count > 0)
            return $"Not saved: the file written would not read back whole. {back.Problem ?? string.Join(" ", back.LeftOut)}";
        try
        {
            PoseFiles.Save(path, written);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return $"The scene can't be saved: {e.Message}";
        }
        bytes = written.Length;
        return null;
    }
}
