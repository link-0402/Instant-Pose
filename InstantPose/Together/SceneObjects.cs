using System.Numerics;
using System.Text.Json.Nodes;
using InstantPose.Game;

namespace InstantPose.Together;

/// <summary>
/// The synced actors (G4b) as the scene sync sees them (<see cref="RemoteActors"/>): your own spawns by object index, each under its actor sync
/// id, and other members' spawns made here by a handle of their own that outlives the spawn (a Replace or GPose's end takes it, the handle stays
/// and the spawn is made again), each read as the record it was made from.
/// </summary>
internal interface ISceneActors
{
    /// <summary>Your spawns that sync, by object index, and other members' spawns made here, by handle.</summary>
    IEnumerable<int> Locals { get; }

    /// <summary>The sync id of your spawn at the index (its pose and model payloads'), or null for a handle.</summary>
    Guid? Id(int local);

    JsonObject? Read(int local);

    /// <summary>Another member's spawn of id <paramref name="id"/>, made by <paramref name="owner"/>, held (made in the next ticks) or changed; its handle.</summary>
    ApplyResult Apply(Guid id, int owner, int? local, JsonObject record, out int made);

    ApplyResult Delete(int local);

    /// <summary>Whether the id is another member's spawn held here, made or waiting to be made again.</summary>
    bool Held(Guid id);
}

/// <summary>
/// GPose Together's scene objects on Instant Pose's own lists (<see cref="ISceneGame"/>), through the calls a scene load makes
/// (<c>SceneLoading</c>): a light as <see cref="LightRecords"/> writes it (its label, values with the scale, on or off, texture, fixture's name;
/// a member from before the scale sends none: a light made from it is 1 by 1, one changed by it keeps its scale), made with
/// <see cref="LightList.Load"/> and changed with its setters; a prop as <see cref="PropRecords"/> writes it, made with <see cref="PropSpawns.Add"/>
/// and changed with its setters; a camera entry as <see cref="CameraRecords"/> writes it, its orbit and tracking left out (they name actors this
/// client's own way), read as shown (the camera you look through is the view now), made with <see cref="CameraList.Keep"/> without a switch,
/// and changed on its saved values; a change to the camera you look through moves your view with it (<see cref="CameraList.TakeRemote"/>),
/// while on a locked, flown or settling one, a change of kind and a delete wait until you switch away. A delete the list refuses is said (failed). A label, model or camera kind changed makes the object again. A light's or prop's bone
/// link carries its actor's sync id (<paramref name="linkId"/>); one whose actor this client can't find (<paramref name="linkActor"/>) isn't
/// followed here, but stays in the record read back, so a change made here doesn't take it off for everyone; put on later, while the scene is
/// only read, it is said to <paramref name="changing"/> first (<c>SceneHistory.Changing</c>), as it is no undo step of yours. Studio set and stage lights and the
/// default camera aren't synced. Actors go to <paramref name="actors"/> (none synced without it). No game access: the offline tests compile this
/// file. Framework thread only.
/// </summary>
internal sealed class SceneObjects(LightList lights, PropSpawns props, CameraList cameras, BoneLinkList links, Func<bool> inGPose, Func<bool> busy,
    Func<ActorId, Guid?> linkId, Func<Guid, ActorId?> linkActor, ISceneActors? actors = null, Func<Guid, bool>? returning = null, Action? changing = null) : ISceneGame
{
    private readonly Dictionary<BoneLinkTarget, BoneLinkRecord> carried = [];
    // Each followed link as last read, kept while its actor has no sync id for a moment (another member's spawn made again).
    private readonly Dictionary<BoneLinkTarget, BoneLinkRecord> followed = [];
    // Each object's record as last read, with its JSON: read ten times a second, and nearly always the same as before.
    private readonly Dictionary<(SceneKind Kind, int Local), (object Record, JsonObject Json)> written = [];

    public bool InGPose => inGPose();

    public bool Busy => busy();

    // The cameras you look through whose delete waits: your view moving meanwhile is no change of yours, so it can't bring them back.
    private readonly HashSet<int> deleteWaits = [];

    public bool Viewing(SceneKind kind, int local) =>
        kind == SceneKind.Camera && cameras.Current.Id == local && (!cameras.TakesRemote || deleteWaits.Contains(local));

    public void DeleteReplaced(SceneKind kind, int local)
    {
        if (kind == SceneKind.Camera)
            deleteWaits.Remove(local);
    }

    public void Forget() => deleteWaits.Clear();

    public IEnumerable<(SceneKind Kind, int Local)> Objects =>
        lights.Views.Where(view => !view.Unsaved).Select(view => (SceneKind.Light, view.Id))
            .Concat(props.Views.Select(view => (SceneKind.Prop, view.Id)))
            .Concat(cameras.Cameras.Where(camera => camera.Kind is CameraKind.Game or CameraKind.Free).Select(camera => (SceneKind.Camera, camera.Id)))
            .Concat(actors?.Locals.Select(local => (SceneKind.Actor, local)) ?? []);

    public Guid? Id(SceneKind kind, int local) => kind == SceneKind.Actor ? actors?.Id(local) : null;

    public JsonObject? Read(SceneKind kind, int local)
    {
        switch (kind)
        {
            case SceneKind.Actor:
                return actors?.Read(local);
            case SceneKind.Light:
                if (lights.Find(local) is not { } light || lights.Read(local) is not { } read)
                    return null;
                var lightRecord = LightRecords.From(light.Label, read.Values, !light.Hidden, CameraAnchor.None, Vector3.Zero, light.Gobo, light.Fixture) with
                {
                    Link = Link(BoneLinkTarget.Light(local)),
                };
                return Written(kind, local, lightRecord, LightRecords.Write, record => LightRecords.Problem(record) == null);
            case SceneKind.Prop:
                if (props.Find(local) is not { } prop)
                    return null;
                var propRecord = PropRecords.From(prop) with { Link = Link(BoneLinkTarget.Prop(local)) };
                return Written(kind, local, propRecord, PropRecords.Write, record => PropRecords.Problem(record) == null);
            default:
                // The values as shown: the camera you look through is the view now, not what it held when you switched to it.
                if (cameras.Find(local) is not { Kind: CameraKind.Game or CameraKind.Free } camera || cameras.Saved(camera) is not { } saved)
                    return null;
                var cameraRecord = CameraRecords.From(camera.Kind, camera.Name, saved.Setup, saved.View, cameras.SavedFree(camera), null, CameraAnchor.None, Vector3.Zero);
                return Written(kind, local, cameraRecord, CameraRecords.Write,
                    record => SceneRecords.CameraProblem(new SceneCameraEntry(Guid.Empty, record), null) == null);
        }
    }

    /// <summary>The record's JSON, the same object as last time while the record is equal (nobody changes one it read), or null for one that can't be written.</summary>
    private JsonObject? Written<T>(SceneKind kind, int local, T record, Func<T, JsonObject> write, Func<T, bool> sound) where T : class
    {
        if (written.TryGetValue((kind, local), out var last) && last.Record.Equals(record))
            return last.Json;
        if (!sound(record))
            return null;
        // Objects deleted from their lists leave theirs behind.
        if (written.Count >= 1000)
            written.Clear();
        var json = write(record);
        written[(kind, local)] = (record, json);
        return json;
    }

    public ApplyResult Apply(SceneKind kind, Guid id, int owner, int? local, JsonObject record, out int made)
    {
        if (kind != SceneKind.Actor)
            return Apply(kind, local, record, out made);
        made = local ?? 0;
        if (!inGPose())
            return ApplyResult.Deferred;
        return actors?.Apply(id, owner, local, record, out made) ?? ApplyResult.Failed;
    }

    public ApplyResult Apply(SceneKind kind, int? local, JsonObject record, out int made)
    {
        made = local ?? 0;
        if (!inGPose())
            return ApplyResult.Deferred;
        return kind switch
        {
            SceneKind.Light => ApplyLight(local, record, ref made),
            SceneKind.Prop => ApplyProp(local, record, ref made),
            // An actor is made under its sync id only.
            SceneKind.Actor => ApplyResult.Failed,
            _ => ApplyCamera(local, record, ref made),
        };
    }

    public ApplyResult Delete(SceneKind kind, int local)
    {
        // Another member's spawn goes at once, in GPose or not: out of it only its handle is left, which would make it again in the next GPose.
        if (kind == SceneKind.Actor)
            return actors?.Delete(local) ?? ApplyResult.Applied;
        if (!inGPose())
            return ApplyResult.Deferred;
        switch (kind)
        {
            case SceneKind.Light:
                links.Detach(BoneLinkTarget.Light(local));
                carried.Remove(BoneLinkTarget.Light(local));
                followed.Remove(BoneLinkTarget.Light(local));
                return lights.Find(local) == null || lights.Delete(local) == null ? ApplyResult.Applied : ApplyResult.Failed;
            case SceneKind.Prop:
                links.Detach(BoneLinkTarget.Prop(local));
                carried.Remove(BoneLinkTarget.Prop(local));
                followed.Remove(BoneLinkTarget.Prop(local));
                return props.Find(local) == null || props.Delete(local) == null ? ApplyResult.Applied : ApplyResult.Failed;
            default:
                // The camera you look through goes once you switch away: deleting it now would move your view.
                if (cameras.Find(local) is not { } camera)
                    return ApplyResult.Applied;
                if (camera == cameras.Current)
                {
                    deleteWaits.Add(local);
                    return ApplyResult.Deferred;
                }
                deleteWaits.Remove(local);
                return cameras.Delete(local) == null ? ApplyResult.Applied : ApplyResult.Failed;
        }
    }

    private ApplyResult ApplyLight(int? local, JsonObject json, ref int made)
    {
        if (LightRecords.Read(json, out _) is not { } record)
            return ApplyResult.Failed;
        if (local is { } id && lights.Find(id) is { } light)
        {
            // A member from before the scale sends none: the light keeps its own rather than going back to 1 by 1.
            var scaled = LightRecords.HasScale(json);
            if (light.Label == record.Name)
            {
                if ((lights.Set(id, record.Values, scaled ? LightFields.All : LightFields.All & ~LightFields.Scale) ??
                     (light.Hidden == record.Visible ? lights.SetVisible(id, record.Visible) : null)) != null)
                    return ApplyResult.Failed;
                // A texture that doesn't go on leaves the light as it is, as when it is made: what the game took is read back.
                if (lights.Find(id)?.Gobo != record.Gobo)
                    _ = record.Gobo is { } gobo ? lights.SetGobo(id, gobo) : lights.ClearGobo(id);
                lights.NameFixture(id, record.Fixture);
                made = id;
                Link(BoneLinkTarget.Light(id), record.Link);
                return ApplyResult.Applied;
            }
            // Renamed: a light's label is set when it is made.
            if (!scaled && lights.Read(id) is { } before)
                record = record with { Values = record.Values with { Scale = before.Values.Scale } };
            Delete(SceneKind.Light, id);
        }
        // A texture or a turn off that didn't go on leaves the light made: what the game took is read back as it is.
        if (lights.Load(record.Values, record.Visible, record.Name, record.Gobo, fixture: record.Fixture).Light is not { } loaded)
            return ApplyResult.Failed;
        made = loaded.Id;
        Link(BoneLinkTarget.Light(made), record.Link);
        return ApplyResult.Applied;
    }

    private ApplyResult ApplyProp(int? local, JsonObject json, ref int made)
    {
        if (PropRecords.Read(json, out _) is not { } record)
            return ApplyResult.Failed;
        if (local is { } id && props.Find(id) is { } prop)
        {
            if (prop.Label == record.Label && prop.Model == record.Model && prop.Minion?.Source == record.Minion?.Source)
            {
                var problem = record.Minion != null ? props.SetOptions(id, record.Minion) : props.Restain(id, record.Stain0, record.Stain1);
                if ((problem ?? props.SetTransform(id, record.Transform) ??
                     (prop.Hidden != record.Hidden ? props.SetHidden(id, record.Hidden) : null)) != null)
                    return ApplyResult.Failed;
                made = id;
                Link(BoneLinkTarget.Prop(id), record.Link);
                return ApplyResult.Applied;
            }
            // Another label or model: a prop's are set when it is made.
            Delete(SceneKind.Prop, id);
        }
        if (props.Add(record.Model, record.Stain0, record.Stain1, record.Label, record.Minion).Prop is not { } added)
            return ApplyResult.Failed;
        made = added.Id;
        props.SetTransform(made, record.Transform);
        if (record.Hidden)
            props.SetHidden(made, true);
        Link(BoneLinkTarget.Prop(made), record.Link);
        return ApplyResult.Applied;
    }

    private ApplyResult ApplyCamera(int? local, JsonObject json, ref int made)
    {
        if (CameraRecords.Read(json, out _) is not { Anchor: CameraAnchor.None } record || CameraRecords.Place(record, null) is not { } placed)
            return ApplyResult.Failed;
        if (local is { } id && cameras.Find(id) is { } camera)
        {
            deleteWaits.Remove(id);
            var name = record.Name.Length > CameraList.MaxName ? record.Name[..CameraList.MaxName] : record.Name;
            if (camera == cameras.Current)
            {
                // The camera you look through: your view follows theirs. Another kind is made again, which would move the view: that waits until
                // you switch away, as their values do on a locked, flown or settling camera.
                if (camera.Kind != record.Kind || !cameras.TakesRemote)
                    return ApplyResult.Deferred;
                camera.Name = name;
                made = id;
                return cameras.TakeRemote(placed.Setup, placed.View, placed.Free) == null ? ApplyResult.Applied : ApplyResult.Failed;
            }
            if (camera.Kind == record.Kind)
            {
                camera.Name = name;
                // The orbit and tracking stay this client's own.
                camera.Setup = record.Kind == CameraKind.Free ? new CameraSetup { Portrait = placed.Setup.Portrait }
                    : placed.Setup with { Orbit = camera.Setup.Orbit, Track = camera.Setup.Track };
                camera.View = placed.View;
                camera.Free = record.Kind == CameraKind.Free ? placed.Free with { Speed = FreeCameraMotion.ClampSpeed(placed.Free.Speed) } : default;
                made = id;
                return ApplyResult.Applied;
            }
            if (cameras.Delete(id) != null)
                return ApplyResult.Failed;
        }
        made = cameras.Keep(record);
        return ApplyResult.Applied;
    }

    /// <summary>
    /// The light's or prop's bone link for its record (read every scene tick): followed here, by its actor's sync id; else one carried, put on
    /// once its actor is here (another member's spawn ready); a link followed on another member's spawn that isn't here for now (made again
    /// after a Replace, which drops the link here), or on a member's stand-in coming back (<see cref="StandIns.Keeps"/>: made again for a change
    /// at its source), is carried as it was last read, so a read meanwhile doesn't take it off for everyone.
    /// </summary>
    private BoneLinkRecord? Link(BoneLinkTarget target)
    {
        var view = links.Find(target);
        if (view != null && linkId(view.Link.Actor) is { } actor)
        {
            carried.Remove(target);
            return followed[target] = new BoneLinkRecord(actor, view.Link.Bone, view.Link.Offset, view.Link.Turn);
        }
        if (carried.TryGetValue(target, out var waiting))
        {
            // Not over a link put on here since (to an actor without a sync id): that one stays.
            if (view == null && linkActor(waiting.Actor) is { } found)
            {
                changing?.Invoke();
                if (links.Restore(target, found, waiting.Bone, waiting.Offset, waiting.Turn) == null)
                {
                    carried.Remove(target);
                    followed[target] = waiting;
                }
            }
            return waiting;
        }
        if (followed.TryGetValue(target, out var last) && (actors?.Held(last.Actor) == true || returning?.Invoke(last.Actor) == true) && linkActor(last.Actor) == null)
            return carried[target] = last;
        followed.Remove(target);
        return null;
    }

    /// <summary>The record's link put on the light or prop (it follows the bone from the links' next step), or taken off; one whose actor isn't here is only carried.</summary>
    private void Link(BoneLinkTarget target, BoneLinkRecord? link)
    {
        carried.Remove(target);
        followed.Remove(target);
        if (link == null)
        {
            links.Detach(target);
            return;
        }
        if (linkActor(link.Actor) is { } actor && links.Restore(target, actor, link.Bone, link.Offset, link.Turn) == null)
            return;
        links.Detach(target);
        carried[target] = link;
    }
}
