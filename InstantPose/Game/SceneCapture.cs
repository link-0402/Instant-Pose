using System.Numerics;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>Where the game draws a tracked actor: its draw object's position, its draw offset (Simple Heels' lift) and the game object's yaw.</summary>
internal readonly record struct ActorPlace(Vector3 Drawn, Vector3 DrawOffset, float Yaw);

/// <summary>
/// One tracked GPose actor as a scene capture sees it: its identity, whose it is (the actor list's kind), its game name (only ever kept out of
/// the file), the list's rename, where the game draws it (null without a draw object), its model transform edit, whether it is hidden, and for
/// a spawn of ours the spawn as <see cref="ActorSpawns"/> shows it, its face expression weights (P9.8b), and the player character's name it is
/// saved under: for a GPose Together stand-in (<see cref="ActorKind.Together"/>) the member's it stands in for, for a spawn the one a scene load
/// gave it as such (<see cref="ActorNames.Player"/>); saved marked <see cref="SceneActor.Player"/>. <paramref name="Creator"/> is set on another
/// GPose Together member's spawn made here (G4b, also <see cref="ActorKind.Together"/>): who made it. <paramref name="Frozen"/>: whether GPose's
/// motion freeze holds it (<see cref="SceneActor.Frozen"/>).
/// </summary>
internal sealed record CaptureActor(ActorId Id, ActorKind Kind, string GameName, string? Rename, ActorPlace? Place, ModelPose? Model, bool Hidden,
    SpawnView? Spawn = null, ExpressionWeights? Expressions = null, string? Member = null, string? Creator = null, bool Frozen = false);

/// <summary>One of Instant Pose's lights: its label, the game's values for it now (null when the game no longer holds it), whether it is turned off, its list's id, its texture path, its fixture's name, and the world light it was copied from while it keeps that one hidden.</summary>
internal sealed record CaptureLight(string Label, LightRead? Read, bool Hidden, int Id = 0, string? Gobo = null, string? Fixture = null, WorldLightSpot? World = null);

/// <summary>One camera of the camera editor: its name and kind, its setup and view as a switch would save them (null when they can't be read), its free state, whether it is current, and its list's id.</summary>
internal sealed record CaptureCamera(string Name, CameraKind Kind, CameraSetup? Setup, CameraView? View, FreeState Free, bool Current, int Id = 0);

/// <summary>
/// The live session a capture reads: the territory and map, the tracked actors in the actor list's order, our props, lights and cameras, the
/// environment held, the Scene window's folders (<see cref="SceneTree.Folders"/>), the lights and props attached to bones (<see cref="BoneLinkList.Links"/>)
/// and the Lights folders' lighting setup centres by folder id (<see cref="LightSetupGroups.All"/>), the effects and the height fog held, how
/// many world lights are turned off without a copy (<see cref="LightList.WorldOff"/>), the GPose target's object index (-1 for none), and
/// Slappy &amp; Grabby's setup (null for none).
/// </summary>
internal sealed record SceneCaptureInput(uint Territory, uint Map, IReadOnlyList<CaptureActor> Actors, IReadOnlyList<PropView> Props, IReadOnlyList<CaptureLight> Lights,
    IReadOnlyList<CaptureCamera> Cameras, EnvironmentRecord? Environment, IReadOnlyList<SceneTreeFolder>? Folders = null,
    IReadOnlyDictionary<BoneLinkTarget, BoneLink>? Links = null, IReadOnlyDictionary<Guid, LightSetupGroup>? Setups = null, PostFxRecord? Effects = null,
    HeightFogSettings? Fog = null, int WorldOff = 0, int Target = -1, SlappyLive? Slappy = null);

/// <summary>The reads a capture makes per actor, only for the actors it keeps. None writes to the game or to a plugin.</summary>
internal interface ISceneReads
{
    /// <summary>The actor's final pose as the pose export writes it, or null with why.</summary>
    PoseFile? Pose(int objectIndex, out string? problem);

    /// <summary>The rest poses the actor's pose is on (<see cref="Skeleton.Rests"/>), or null when it isn't tracked.</summary>
    IReadOnlyDictionary<int, string>? Rests(int objectIndex);

    /// <summary>The actor's drawn look as the <c>.chara</c> export writes it, with its toggles and the tints and wetness held on it (<see cref="SceneLooks"/>), or null with why.</summary>
    CharaFile? Look(int objectIndex, out string? problem);

    bool GlamourerAvailable { get; }

    /// <summary>The player Glamourer ties the actor to (<see cref="ILinkGame.Identity"/>), or null.</summary>
    LinkIdentity? Identity(ActorId actor);

    /// <summary>Glamourer's state of the actor. Glamourer makes one for an identity that has none, so it is asked only under <see cref="SceneCapture.ReadsGlamourer"/>.</summary>
    (LinkOutcome Outcome, string? State) Glamourer(int objectIndex);

    /// <summary>The file's size in bytes, or null when it isn't there.</summary>
    long? FileSize(string path);
}

/// <summary>
/// A capture: the scene, or null with why nothing was captured, and what was left out of it, each with why. <paramref name="Missing"/>: those of
/// them that are an actor, its pose or its look, which a scene written over another would lose.
/// </summary>
internal sealed record SceneCaptured(SceneRecord? Scene, IReadOnlyList<string> LeftOut, string? Problem, IReadOnlyList<string>? Missing = null)
{
    /// <summary>What the scene holds, in one line.</summary>
    public string Summary => Scene is not { } scene
        ? Problem ?? "Nothing captured."
        : $"{Count(scene.Actors.Count, "actor")}, {Count(scene.Props.Count, "prop")}, {Count(scene.Lights.Count, "light")}, {Count(scene.Cameras.Count, "camera")}" +
          (scene.Environment != null ? ", the environment" : "") +
          (scene.Effects is { HoldsAnything: true } ? ", effects" : "") +
          (scene.Fog != null ? ", fog" : "") +
          (scene.Slappy is { Links.Count: > 0 and var links } ? $", {Count(links, "Slappy link")}" : "");

    private static string Count(int count, string what) => $"{count} {what}{(count == 1 ? "" : "s")}";
}

/// <summary>
/// The live session captured into a <see cref="SceneRecord"/> (p8-map row P8.2, decisions 2, 3, 4 and 9). Taken: your GPose character (the actor
/// list's You, <see cref="YourCopy"/>) as You and Instant Pose's settled spawns, in the actor list's order with You first; every other tracked actor (another plugin's, the
/// game's) is left out and listed. Each actor is saved under its rename, else
/// "Actor N" numbered in the scene's order (You is 1), never a game name of any actor tracked (<see cref="SceneNames"/>). The origin is your
/// character's grounded drawn spot (its model transform's original when it has an edit) and its yaw, and every part is mapped with
/// <see cref="ScenePlacement.Into"/>. A spawn keeps its collection, design and profile by id and name; a link name holding a game name keeps
/// the id with a plain name. Glamourer's state is read only when <see cref="ReadsGlamourer"/> holds: Glamourer makes a state for an identity it
/// is asked about, so never on your character or an actor Glamourer ties to anyone but the spawn's own name (decision 3). An MCDF is kept by its file
/// name and size, never its path, and left out when the file is gone or its name holds a game name. Props, lights and cameras (not the
/// default camera, the game's own) are kept with anchor None in the frame; a camera orbit, and a light's or prop's bone link (P9.5), becomes
/// the actor's id, or is dropped, listed, when that actor isn't saved; a game camera on the GPose target is saved orbiting that actor when it is
/// another of the scene's than you, as the target after a load is you. A copy of a world light keeps where that light stands, so a load turns it
/// off again; world lights turned off without a copy aren't kept, listed. The environment is kept when it holds anything, and so are the effects,
/// what they follow by the scene's ids (<see cref="SceneEffectLinks"/>) and their places the world's. The Scene window's folders are kept with their names, parents and
/// hides, each child by the id the scene gave its part (<see cref="SceneTree.Record"/>), a part the scene leaves out left out of its folder
/// too (P8.4); a Lights folder with a lighting setup centre keeps it (L5) in the frame, its centre as a light's position and its yaw turned as a
/// light's rotation, its actor by the scene's id or, listed, none when the scene leaves that actor out. Each part is checked as it is built, and one
/// that fails is left out with why, so the scene as a whole can be written. Refused whole without your character tracked and drawn: a scene is never
/// placed by a zero origin (Brio's fallback). GPose Together's stand-ins (G4a: our clone of a member's character or their GPose copy the game
/// made) are taken as plain spawns: pose, look and model transform, saved under the member's character name (the user's own file; the one
/// exception to "no game name"), with no plugin links (their mods are the member's, synced through Penumbra) and one note saying so; a scene
/// load brings them back as ordinary spawns. Another member's spawn made here (G4b) is saved the same way, under its list name (marked a player's
/// when its record says so), with a note of its own. Nothing is written to the game or a plugin. No game access: the offline tests compile this file.
/// </summary>
internal static class SceneCapture
{
    public const string NoYou = "Your character isn't loaded, so nothing was captured. Scenes are placed around it.";
    public const string YouNotDrawn = "Your character is still loading, so nothing was captured.";

    /// <summary>What a capture says of an actor it leaves out for now: a moment later it may be there.</summary>
    public const string ActorLoading = "Skipped an actor that's still loading.", ActorNotLoaded = "Skipped an actor that isn't loaded.";

    /// <summary>What a stand-in is called in what a capture leaves out: never the member's name, which the screen may hide.</summary>
    public const string StandInLabel = "GPose Together stand-in";

    /// <summary>What another member's spawn is called in what a capture leaves out: never its maker's name.</summary>
    public const string RemoteSpawnLabel = "Another GPose Together member's spawn";

    /// <summary>Whether actors of this kind are saved in a scene: you, our spawns (decision 2) and GPose Together's stand-ins (G4a).</summary>
    public static bool Takes(ActorKind kind) => kind is ActorKind.Yours or ActorKind.Ours or ActorKind.Together;

    /// <summary>The capture's one note on the <paramref name="count"/> stand-ins it saved.</summary>
    public static string StandInsNote(int count) => count == 1
        ? "1 GPose Together stand-in was saved with its plain look, without the member's synced mods (it loads as an ordinary spawn)."
        : $"{count} GPose Together stand-ins were saved with their plain look, without the members' synced mods (they load as ordinary spawns).";

    /// <summary>The capture's one note on the <paramref name="count"/> other members' spawns it saved.</summary>
    public static string RemoteSpawnsNote(int count) => count == 1
        ? "1 other GPose Together member's spawn was saved with its plain look, as your own spawn (it loads as an ordinary spawn)."
        : $"{count} other GPose Together members' spawns were saved with their plain look, as your own spawns (they load as ordinary spawns).";

    /// <summary>The scene's origin from your GPose character: its grounded drawn spot (the original when it has a model transform edit) and its yaw.</summary>
    public static SceneOrigin Origin(CaptureActor you, ActorPlace place) =>
        new(ScenePlacement.Grounded(you.Model?.Original.Position ?? place.Drawn, place.DrawOffset), CameraMaths.Wrap(place.Yaw));

    /// <summary>
    /// Whether a capture may ask Glamourer for the actor's state (decision 3): a settled spawn of ours that Penumbra gives its own identity,
    /// which Glamourer ties to the spawn's own name and not to you, and never your copy (<paramref name="yourCopy"/>), whatever it is marked.
    /// </summary>
    public static bool ReadsGlamourer(CaptureActor actor, LinkIdentity? identity, int yourCopy) =>
        actor is { Kind: ActorKind.Ours, Spawn: { Settled: true, Parented: false } spawn } && actor.Id.ObjectIndex != yourCopy &&
        identity is { You: false } own && string.Equals(own.Name, spawn.Name, StringComparison.OrdinalIgnoreCase);

    public static SceneCaptured Capture(SceneCaptureInput input, ISceneReads reads, DateTime saved)
    {
        if (input.Actors.FirstOrDefault(actor => actor.Kind == ActorKind.Yours) is not { } you)
            return new SceneCaptured(null, [], NoYou);
        if (you.Place is not { } yourPlace)
            return new SceneCaptured(null, [], YouNotDrawn);
        var origin = Origin(you, yourPlace);
        if (!origin.IsValid)
            return new SceneCaptured(null, [], "Your character's position is invalid, so nothing was captured.");
        var into = ScenePlacement.Into(origin);
        var left = new List<string>();
        var missing = new List<string>();
        var gameNames = input.Actors.Select(actor => actor.GameName.Trim()).Where(name => name.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var actors = new List<SceneActor>();
        var ids = new Dictionary<ActorId, Guid>();
        // Each part kept, by its live identity: the folders name their children by these.
        var items = new Dictionary<SceneItem, Guid>();
        var standIns = 0;
        var remoteSpawns = 0;
        foreach (var actor in input.Actors.OrderBy(actor => actor == you ? 0 : 1))
        {
            var index = actor.Id.ObjectIndex;
            // A Together row is a stand-in, or another member's spawn made here (G4b).
            var together = actor.Kind == ActorKind.Together;
            var remoteSpawn = together && actor.Creator != null;
            var standIn = together && !remoteSpawn;
            if (!Takes(actor.Kind) || actor.Kind == ActorKind.Yours && actor != you)
            {
                left.Add("Skipped an actor that isn't a spawned actor. Scenes keep only your character and spawned actors.");
                continue;
            }
            // A stand-in is our clone (a spawn) or the member's GPose copy (none).
            if (together ? actor.Spawn is { Settled: false } : actor.Kind == ActorKind.Ours && actor.Spawn is not { Settled: true })
            {
                Miss(ActorLoading);
                continue;
            }
            if (actor.Place is not { } place)
            {
                Miss(ActorNotLoaded);
                continue;
            }
            var name = Name(actor, actors.Count + 1, gameNames);
            // What is left out never names a player: a stand-in by what it is, a spawn named after one as "Actor N".
            var label = standIn ? StandInLabel : remoteSpawn ? RemoteSpawnLabel : actor.Member != null ? SceneNames.Fallback(actors.Count + 1) : name;
            var pose = reads.Pose(index, out var poseProblem);
            if (pose == null)
                Miss($"{label}: its pose wasn't saved ({poseProblem ?? "couldn't read it"}).");
            var look = reads.Look(index, out var lookProblem);
            if (look == null)
                Miss($"{label}: its look wasn't saved ({lookProblem ?? "couldn't read it"}).");
            // A stand-in keeps none: its mods and Glamourer state are the member's, through Penumbra (StandInsNote).
            SceneLinks? links = null;
            if (actor.Kind == ActorKind.Ours && actor.Spawn is { } spawn)
                links = Links(actor, spawn, label, reads, gameNames, left, you.Id.ObjectIndex);
            var scene = new SceneActor(Guid.NewGuid(), actor == you, name, into.Point(ScenePlacement.Grounded(actor.Model?.Original.Position ?? place.Drawn, place.DrawOffset)),
                into.Facing(place.Yaw), actor.Model is { } model ? into.Model(model) : null, pose, look is { } drawn ? SceneNames.Look(drawn, name) : null, actor.Hidden,
                links, pose != null ? actor.Expressions : null, actor.Member != null, actor.Frozen, pose != null && reads.Rests(index) is { Count: > 0 } rests ? rests : null);
            if (SceneRecords.ActorProblem(scene) is { } why)
            {
                left.Add($"Skipped {label}: {why}");
                continue;
            }
            actors.Add(scene);
            ids[actor.Id] = scene.Id;
            items[SceneItem.Actor(actor.Id, actor == you)] = scene.Id;
            if (standIn)
                standIns++;
            if (remoteSpawn)
                remoteSpawns++;
        }
        if (standIns > 0)
            left.Add(StandInsNote(standIns));
        if (remoteSpawns > 0)
            left.Add(RemoteSpawnsNote(remoteSpawns));

        var props = new List<ScenePropEntry>();
        foreach (var view in input.Props)
        {
            var record = into.Prop(PropRecords.From(view)) with { Link = Link(BoneLinkTarget.Prop(view.Id), view.Label, input.Links, ids, left) };
            if (PropRecords.Problem(record) is { } why)
            {
                left.Add($"Skipped {view.Label}: {why}");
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
                left.Add($"Skipped {light.Label}: it's gone.");
                continue;
            }
            var record = into.Light(LightRecords.From(light.Label, read.Values, !light.Hidden, CameraAnchor.None, Vector3.Zero, light.Gobo, light.Fixture)) with
            {
                Link = Link(BoneLinkTarget.Light(light.Id), light.Label, input.Links, ids, left),
            };
            if (SceneRecords.LightProblem(record) is { } why)
            {
                left.Add($"Skipped {light.Label}: {why}");
                continue;
            }
            lights.Add(new SceneLightEntry(Guid.NewGuid(), record, light.World));
            items[SceneItem.Light(light.Id)] = lights[^1].Id;
        }
        if (input.WorldOff > 0)
            left.Add(input.WorldOff == 1 ? "1 world light turned off isn't saved, so it's on again after a load." : $"{input.WorldOff} world lights turned off aren't saved, so they're on again after a load.");

        var cameras = new List<SceneCameraEntry>();
        foreach (var camera in input.Cameras)
        {
            // The default camera is the game's own: it holds nothing of the scene's.
            if (camera.Kind is not (CameraKind.Game or CameraKind.Free))
                continue;
            if (camera.Setup is not { } setup || camera.View is not { } view)
            {
                left.Add($"Skipped camera '{camera.Name}': couldn't read its values.");
                continue;
            }
            Guid? orbit = null;
            if (camera.Kind == CameraKind.Game && setup.Orbit is { } target)
            {
                if (ids.TryGetValue(target, out var id))
                    orbit = id;
                else
                    left.Add($"Camera '{camera.Name}' orbits an actor the scene doesn't include, so it's saved without the orbit.");
            }
            // On the GPose target, which a load doesn't set: it would orbit you there.
            else if (camera.Kind == CameraKind.Game && input.Target != you.Id.ObjectIndex)
                orbit = ids.Where(pair => pair.Key.ObjectIndex == input.Target).Select(pair => (Guid?)pair.Value).FirstOrDefault();
            Guid? tracked = null;
            CameraTrackLink? track = null;
            if (camera.Kind == CameraKind.Game && setup.Track is { } bones)
            {
                if (ids.TryGetValue(bones.Actor, out var id))
                    (tracked, track) = (id, new CameraTrackLink(bones.Mode, null, bones.Bones));
                else
                    left.Add($"Camera '{camera.Name}' tracks an actor the scene doesn't include, so it's saved without tracking.");
            }
            var entry = new SceneCameraEntry(Guid.NewGuid(),
                into.Camera(CameraRecords.From(camera.Kind, camera.Name, setup, view, camera.Free, null, CameraAnchor.None, Vector3.Zero, track)), orbit, camera.Current, tracked);
            if (SceneRecords.CameraProblem(entry, null) is { } why)
            {
                left.Add($"Skipped camera '{camera.Name}': {why}");
                continue;
            }
            cameras.Add(entry);
            items[SceneItem.Camera(camera.Id)] = entry.Id;
        }

        EnvironmentRecord? environment = null;
        if (input.Environment is { HoldsAnything: true } held)
        {
            if (EnvironmentRecords.Problem(held) is { } why)
                left.Add($"Skipped the environment: {why}");
            else
                environment = held;
        }

        PostFxRecord? effects = null;
        SceneEffectLinks? effectLinks = null;
        if (input.Effects is { HoldsAnything: true } heldFx)
        {
            if (PostFxRecords.Problem(heldFx) is { } why)
                left.Add($"Skipped effects: {why}");
            else
                (effects, effectLinks) = Followed(heldFx, items, ids, left);
        }

        HeightFogSettings? fog = null;
        if (input.Fog is { Enabled: true } heldFog)
        {
            if (PostFxRecords.HeightFogProblem(heldFog) is { } why)
                left.Add($"Skipped the fog: {why}");
            else
                fog = heldFog;
        }

        var folders = SceneTree.Record(input.Folders ?? [], items);
        if (input.Setups is { Count: > 0 } setups)
            folders = [.. folders.Select(folder => setups.TryGetValue(folder.Id, out var group) && folder.Kind == SceneGroup.Lights
                ? folder with { Setup = Setup(folder.Name, group, into, ids, left) }
                : folder)];
        var captured = new SceneRecord(saved, input.Territory, input.Map, origin, actors, props, lights, cameras, environment, folders, Effects: effects, Fog: fog, EffectLinks: effectLinks,
            Slappy: SceneSlappies.Capture(input.Slappy, ids, left));
        return SceneRecords.Problem(captured) is { } problem
            ? new SceneCaptured(null, left, $"The scene can't be saved: {problem}")
            : new SceneCaptured(captured, left, null, missing);

        void Miss(string what)
        {
            left.Add(what);
            missing.Add(what);
        }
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
        left.Add($"{label} is attached to an actor the scene doesn't include, so it's saved where it is, unattached.");
        return null;
    }

    /// <summary>
    /// The effects without the session's ids of the light and the actor they follow, and those by the ids the scene gave them (null for neither);
    /// one in use that the scene leaves out is listed.
    /// </summary>
    private static (PostFxRecord Effects, SceneEffectLinks? Links) Followed(PostFxRecord effects, Dictionary<SceneItem, Guid> items, Dictionary<ActorId, Guid> ids, List<string> left)
    {
        Guid? light = null, actor = null;
        if (effects.GodRays is { LinkedLightId: { } lamp } rays)
        {
            if (items.TryGetValue(SceneItem.Light(lamp), out var id))
                light = id;
            else if (rays is { Enabled: true, SourceMode: GodRaySourceMode.Light })
                left.Add("The god rays follow a light the scene doesn't include, so they're saved without it.");
            effects = effects with { GodRays = rays with { LinkedLightId = null } };
        }
        if (effects.BokehDof is { TargetActorIndex: { } index } dof)
        {
            if (ids.Where(pair => pair.Key.ObjectIndex == index).Select(pair => (Guid?)pair.Value).FirstOrDefault() is { } id)
                actor = id;
            else if (dof is { Enabled: true, FocusMode: DofFocusMode.TargetEyeAF })
                left.Add("The depth of field focuses on an actor the scene doesn't include, so it's saved without a target.");
            effects = effects with { BokehDof = dof with { TargetActorIndex = null } };
        }
        return (effects, light == null && actor == null ? null : new SceneEffectLinks(light, actor));
    }

    /// <summary>
    /// The folder's lighting setup centre in the frame, its actor by the id the scene gave it; with no actor, listed, when the scene leaves it
    /// out; null, listed, when it can't be kept.
    /// </summary>
    private static SceneLightSetup? Setup(string folder, LightSetupGroup group, SceneFrame into, Dictionary<ActorId, Guid> ids, List<string> left)
    {
        Guid? subject = null;
        if (group.Subject is { } actor)
        {
            if (ids.TryGetValue(actor, out var id))
                subject = id;
            else
                left.Add($"Folder '{folder}': its lighting setup was set on an actor the scene doesn't include, so it's saved without one.");
        }
        var setup = into.Setup(new SceneLightSetup(group.Centre, group.Yaw, group.Size, group.Turn, group.Strength, subject));
        if (SceneRecords.SetupProblem(setup, SceneGroup.Lights) is not { } why)
            return setup;
        left.Add($"Folder '{folder}': its lighting setup wasn't saved: {why}.");
        return null;
    }

    /// <summary>
    /// The actor's saved name (<see cref="SceneNames.Saved"/>): its rename, unless that is any tracked actor's game name; else "Actor N". A
    /// player character's name it goes by (<see cref="CaptureActor.Member"/>) is kept as it is (the user's own file), marked as one.
    /// </summary>
    private static string Name(CaptureActor actor, int number, HashSet<string> gameNames)
    {
        if (actor.Member is { } member)
            return SceneNames.Saved(member, null, number);
        var name = SceneNames.Saved(actor.Rename, actor.GameName, number);
        return gameNames.Contains(name) ? SceneNames.Fallback(number) : name;
    }

    /// <summary>The spawn's links (decision 3), each one left out noted; null when it has none or Penumbra ties it to another object.</summary>
    private static SceneLinks? Links(CaptureActor actor, SpawnView spawn, string label, ISceneReads reads, HashSet<string> gameNames, List<string> left, int yourCopy)
    {
        if (spawn.Parented)
        {
            left.Add($"{label}: its plugin links weren't saved because Penumbra links it to another actor. Its look is saved.");
            return null;
        }
        string? state = null;
        if (reads.GlamourerAvailable)
        {
            if (ReadsGlamourer(actor, reads.Identity(actor.Id), yourCopy))
            {
                var (outcome, read) = reads.Glamourer(actor.Id.ObjectIndex);
                if (outcome.Status == LinkStatus.Done && !string.IsNullOrEmpty(read))
                    state = read;
                else if (outcome.Status == LinkStatus.Locked)
                    left.Add($"{label}: its Glamourer state wasn't saved because another plugin has locked it.");
                else if (outcome.Status is not (LinkStatus.Done or LinkStatus.Nothing or LinkStatus.NotLoaded))
                    left.Add($"{label}: couldn't read its Glamourer state (error {outcome.Code}), so it wasn't saved.");
            }
            else
                left.Add($"{label}: its Glamourer state wasn't saved because Glamourer doesn't link it to its own name. Its look is saved.");
        }
        SceneMcdf? mcdf = null;
        if (spawn.Mcdf is { } on)
        {
            var reference = SceneRecords.McdfReference(on.Source, reads.FileSize(on.Source) ?? 0);
            if (reference.Size <= 0)
                left.Add($"{label}: its MCDF file is missing or empty, so it isn't saved. Its look is saved.");
            else if (gameNames.Any(name => reference.Name.Contains(name, StringComparison.OrdinalIgnoreCase)))
                left.Add($"{label}: its MCDF file's name contains a character name, which scenes never save. Rename the file to keep it.");
            else
                mcdf = reference;
        }
        if (spawn.CustomizePlus && spawn.ProfileLink == null)
            left.Add($"{label}: its Customize+ profile was copied from another actor and has no ID, so it isn't saved.");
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
            left.Add($"{label}: its {what.ToLowerInvariant()} wasn't saved: it has no ID or usable name.");
            return null;
        }
        if (!gameNames.Any(name => link.Name.Contains(name, StringComparison.OrdinalIgnoreCase)))
            return link;
        left.Add($"{label}: its {what.ToLowerInvariant()}'s name contains a character name, so only its ID is saved.");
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
            return $"Not saved: the file wouldn't load back correctly. {back.Problem ?? string.Join(" ", back.LeftOut)}";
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
