using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using InstantPose.Game;

namespace InstantPose.Windows;

/// <summary>Where a preset was placed: the anchor's kind, the actor (null for none) and its spot.</summary>
internal readonly record struct CameraAnchorSpot(CameraAnchor Anchor, ActorId? Actor, Vector3 Spot);

/// <summary>
/// The camera presets' game side, shared by the camera editor and the Bridge tool: the anchor a record's positions are relative to (the GPose target
/// when it is a tracked actor, else your GPose character (usually object 201); where each is drawn, as Brio's presets take the local player's position,
/// <c>Services/PresetSystem.cs</c>), an orbit target named for a record (you, else its rename or "Actor N", never a game name) and found again by that name,
/// and the store's save and load through the camera list (<see cref="CameraList.RecordCurrent"/>, <see cref="CameraList.Load"/>). A change with
/// <c>persist</c> false (the Bridge's) goes to the store's unsaved copy. Framework thread only.
/// </summary>
internal sealed unsafe class CameraPresetActions(PoseSession session, ActorRoster roster)
{
    /// <summary>The anchor now: the GPose target when tracked, else your GPose character, else none (the record's positions are the world's).</summary>
    public CameraAnchorSpot Anchor()
    {
        if (roster.TargetIndex is { } target && Spot(target) is { } aimed)
            return new CameraAnchorSpot(CameraAnchor.Target, aimed.Id, aimed.Spot);
        if (Spot(session.YourCopy.Index) is { } you)
            return new CameraAnchorSpot(CameraAnchor.You, you.Id, you.Spot);
        return new CameraAnchorSpot(CameraAnchor.None, null, Vector3.Zero);
    }

    /// <summary>The name the Actors list shows for a tracked actor, or null when it isn't tracked at its index and address.</summary>
    public string? Name(ActorId actor) =>
        session.Tracker.Find(actor.ObjectIndex) is { } found && found.Address == actor.Address ? session.Names.Get(actor, session.HidePlayerNames) ?? found.Name : null;

    /// <summary>
    /// An orbit target as a record names it: you (your GPose character), else by its saved name (its rename, else "Actor N", never its game
    /// name: p8-map decision 9); null when it isn't tracked.
    /// </summary>
    public CameraOrbitLink? Link(ActorId actor) =>
        session.Tracker.Find(actor.ObjectIndex) is { } found && found.Address == actor.Address
            ? new CameraOrbitLink(actor.ObjectIndex == session.YourCopy.Index, SceneNames.ForIndex(session.Names.Get(actor, session.HidePlayerNames), found.Name, actor.ObjectIndex))
            : null;

    /// <summary>
    /// The tracked actor a record's orbit target names: your GPose character for you, else the first whose saved name it is, case ignored,
    /// else (a preset saved before names were kept out of files) the first whose shown name it is. A GPose Together member's name a scene load
    /// gave (<see cref="ActorNames.Player"/>) matches as it is or as the "Actor N" Hide player names shows, whichever the preset was saved with.
    /// </summary>
    public ActorId? Find(CameraOrbitLink link)
    {
        if (link.You)
            return Spot(session.YourCopy.Index)?.Id;
        var wanted = link.Name?.Trim();
        bool Named(string name) => string.Equals(name, wanted, StringComparison.OrdinalIgnoreCase);
        foreach (var saved in new[] { true, false })
            foreach (var actor in session.Tracker.Actors)
            {
                var id = new ActorId(actor.ObjectIndex, actor.Address);
                var found = saved
                    ? Named(SceneNames.ForIndex(session.Names.Get(id), actor.Name, actor.ObjectIndex)) ||
                      Named(SceneNames.ForIndex(session.Names.Get(id, true), actor.Name, actor.ObjectIndex))
                    : Named(session.Names.Shown(id, actor.Name));
                if (found)
                    return id;
            }
        return null;
    }

    /// <summary>
    /// Saves the current camera (as shown; a locked one's saved values) as the preset <paramref name="name"/>, replacing one of that name, its
    /// positions relative to the anchor now. The record, or why not.
    /// </summary>
    public (CameraRecord? Record, string? Problem) Save(string name, bool persist = true)
    {
        if (CameraPresetStore.NameProblem(name) is { } bad)
            return (null, bad);
        if (session.CameraControl.Problem is { } blocked)
            return (null, blocked);
        var anchor = Anchor();
        if (session.Cameras.RecordCurrent(name.Trim(), Link, anchor.Anchor, anchor.Spot) is not { } record)
            return (null, CameraControl.Unreadable);
        return session.CameraPresets.Save(record, persist) is { } why ? (null, why) : (session.CameraPresets.Find(record.Name), null);
    }

    /// <summary>
    /// Loads the preset <paramref name="name"/> as a new camera, made current, placed by the anchor now; an orbit target or tracked actor that
    /// isn't here is left off with a note. Why not, or the note and the anchor it was placed by.
    /// </summary>
    public (string? Problem, string? Note, CameraAnchorSpot Anchor) Load(string name)
    {
        var anchor = Anchor();
        if (session.CameraPresets.Find(name) is not { } record)
            return (CameraPresetStore.NoPreset, null, anchor);
        ActorId? orbit = null;
        ActorId? track = null;
        var notes = new List<string>();
        if (record.Orbit is { } link && (orbit = Find(link)) == null)
            notes.Add($"Orbit target {(link.You ? "your character" : link.Name)} isn't here, so the camera orbits the GPose target.");
        if (record.Track is { Actor: { } tracked } && (track = Find(tracked)) == null)
            notes.Add($"Tracked actor {(tracked.You ? "your character" : tracked.Name)} isn't here, so no bones are tracked.");
        var why = session.Cameras.Load(record, anchor.Anchor == CameraAnchor.None ? null : anchor.Spot, orbit, track);
        return (why, why == null && notes.Count > 0 ? string.Join(" ", notes) : null, anchor);
    }

    /// <summary>A tracked actor's identity and where it is drawn (its game object's position without a draw object); null when it isn't tracked or not finite.</summary>
    private (ActorId Id, Vector3 Spot)? Spot(int objectIndex)
    {
        if (session.Tracker.Find(objectIndex) is not { } actor)
            return null;
        var id = new ActorId(objectIndex, actor.Address);
        if (session.Tracker.Resolve(id) == 0)
            return null;
        var gameObject = (GameObject*)actor.Address;
        var spot = gameObject->DrawObject != null ? gameObject->DrawObject->Object.Position : gameObject->Position;
        return CameraMaths.Finite(spot) ? (id, spot) : null;
    }
}
