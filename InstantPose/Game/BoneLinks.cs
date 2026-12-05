using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using InstantPose.Camera;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>A place in the world: where a bone, a light or a prop is and how it is turned, no scale.</summary>
internal readonly record struct WorldPlace(Vector3 Position, Quaternion Rotation);

/// <summary>What a bone link moves: a light Instant Pose made or a prop it placed.</summary>
internal enum BoneLinkKind
{
    Light,
    Prop,
}

/// <summary>A light or prop a bone link moves, by its list's id (never used again in the session).</summary>
internal readonly record struct BoneLinkTarget(BoneLinkKind Kind, int Id)
{
    public static BoneLinkTarget Light(int id) => new(BoneLinkKind.Light, id);

    public static BoneLinkTarget Prop(int id) => new(BoneLinkKind.Prop, id);

    public override string ToString() => $"{(Kind == BoneLinkKind.Light ? "light" : "prop")} {Id}";
}

/// <summary>
/// A light or prop attached to a bone of a tracked actor's body skeleton (any partial, by name): its place in the bone's frame, an offset in
/// metres along the bone's turned axes and a turn after the bone's.
/// </summary>
internal sealed record BoneLink(ActorId Actor, string Bone, Vector3 Offset, Quaternion Turn);

/// <summary>A bone link as a scene keeps it: the actor by its <see cref="SceneActor.Id"/>, the bone by name, the offset and turn as <see cref="BoneLink"/>'s.</summary>
internal sealed record BoneLinkRecord(Guid Actor, string Bone, Vector3 Offset, Quaternion Turn);

/// <summary>
/// A bone link as the panels and the Bridge show it: the link, whether its bone didn't read on the last step (a redraw: the light or prop is
/// held where it is), and the place the links last wrote or found it at (null until the first step).
/// </summary>
internal sealed record BoneLinkView(BoneLinkTarget Target, BoneLink Link, bool Waiting, WorldPlace? Written);

/// <summary>
/// The maths of a bone link (rows 122 and 53, p9-map section 5), free of the game. A bone's place in the world is its skeleton's place (scaled,
/// turned, then moved: <see cref="PoseGizmo.World"/>) applied to its model-space transform; its turn is the skeleton's turn after the bone's
/// (exact for a uniform scale, as every actor scale is). A linked light or prop sits at the bone's place plus an offset along the bone's turned
/// axes, turned by the bone's turn and then its own. The offset is taken at attach time from where the light or prop is then, so nothing jumps.
/// It is kept in metres: neither the bone's scale nor the actor's scales it, so a link keeps its distance when the actor is resized later
/// (Ktisis's light copies the bone's place with no scale either), and a prop keeps its own scale. No game access: the offline tests compile this file.
/// </summary>
internal static class BoneLinkMath
{
    /// <summary>A move below this (metres) counts as none: 0.1 mm.</summary>
    public const float MoveEpsilon = 1e-4f;

    /// <summary>A turn whose quaternion differs by less than this in every component counts as none (about 0.001 degrees).</summary>
    public const float TurnEpsilon = 1e-5f;

    /// <summary>A bone's place in the world from its skeleton's place (<paramref name="place"/>) and its model-space transform.</summary>
    public static WorldPlace BoneWorld(MotionTransform place, MotionTransform model) =>
        new(Vector3.Transform(model.Position, PoseGizmo.World(place.Position, place.Rotation, place.Scale)),
            Quaternion.Normalize(Quaternion.Normalize(place.Rotation) * Quaternion.Normalize(model.Rotation)));

    /// <summary>The offset and turn that put <paramref name="thing"/> where it is now on <paramref name="bone"/> as it is now (<see cref="Compose"/> undone).</summary>
    public static (Vector3 Offset, Quaternion Turn) Attach(WorldPlace bone, WorldPlace thing)
    {
        var back = Quaternion.Inverse(Quaternion.Normalize(bone.Rotation));
        return (Vector3.Transform(thing.Position - bone.Position, back), Quaternion.Normalize(back * Quaternion.Normalize(thing.Rotation)));
    }

    /// <summary>Where a light or prop linked with <paramref name="offset"/> and <paramref name="turn"/> sits on <paramref name="bone"/>.</summary>
    public static WorldPlace Compose(WorldPlace bone, Vector3 offset, Quaternion turn)
    {
        var rotation = Quaternion.Normalize(bone.Rotation);
        return new WorldPlace(bone.Position + Vector3.Transform(offset, rotation), Quaternion.Normalize(rotation * Quaternion.Normalize(turn)));
    }

    /// <summary>Whether two places are the same within <see cref="MoveEpsilon"/> and <see cref="TurnEpsilon"/> (a turn and its negation are the same turn).</summary>
    public static bool Close(WorldPlace a, WorldPlace b)
    {
        if (Vector3.DistanceSquared(a.Position, b.Position) > MoveEpsilon * MoveEpsilon)
            return false;
        var p = Quaternion.Normalize(a.Rotation);
        var q = Quaternion.Normalize(b.Rotation);
        var difference = Quaternion.Dot(p, q) < 0 ? p + q : p - q;
        return MathF.Abs(difference.X) <= TurnEpsilon && MathF.Abs(difference.Y) <= TurnEpsilon && MathF.Abs(difference.Z) <= TurnEpsilon &&
               MathF.Abs(difference.W) <= TurnEpsilon;
    }

    public static bool Finite(WorldPlace place) =>
        float.IsFinite(place.Position.X) && float.IsFinite(place.Position.Y) && float.IsFinite(place.Position.Z) && float.IsFinite(place.Rotation.X) &&
        float.IsFinite(place.Rotation.Y) && float.IsFinite(place.Rotation.Z) && float.IsFinite(place.Rotation.W) && place.Rotation.LengthSquared() > 1e-12f;
}

/// <summary>
/// <see cref="BoneLinkRecord"/>'s checks and JSON, as the optional <c>Link</c> of a light or prop record: an object with the actor's id, the
/// bone's name, the offset (three numbers) and the turn (four), or null or no key at all for none, so files written before links read as
/// unlinked and keep version 1. Refused, with why: an empty id, a bone name that is empty, longer than <see cref="MaxBone"/> or not printable
/// ASCII, an offset that isn't finite, a turn that isn't finite or is zero. The offline tests compile this file.
/// </summary>
internal static class BoneLinkRecords
{
    public const string Key = "Link";

    /// <summary>The longest bone name kept.</summary>
    public const int MaxBone = 64;

    public static string? Problem(BoneLinkRecord link) => link.Actor == Guid.Empty ? "Its bone link names no actor." : Problem(link.Bone, link.Offset, link.Turn);

    /// <summary>Why the bone name, offset and turn can't make a link, or null.</summary>
    public static string? Problem(string bone, Vector3 offset, Quaternion turn)
    {
        if (string.IsNullOrEmpty(bone) || bone.Length > MaxBone || bone.Any(c => c is < '!' or > '~'))
            return $"Its bone link's bone name isn't 1 to {MaxBone} printable ASCII characters.";
        if (!float.IsFinite(offset.X) || !float.IsFinite(offset.Y) || !float.IsFinite(offset.Z))
            return "Its bone link's offset isn't finite.";
        if (!(float.IsFinite(turn.X) && float.IsFinite(turn.Y) && float.IsFinite(turn.Z) && float.IsFinite(turn.W) && turn.LengthSquared() > 1e-12f))
            return "Its bone link's turn isn't usable: a value isn't a number or it is zero.";
        return null;
    }

    /// <summary>The link as JSON, or null for none; the caller checked it (<see cref="Problem(BoneLinkRecord)"/>).</summary>
    public static JsonObject? Write(BoneLinkRecord? link) => link == null ? null : new JsonObject
    {
        ["Actor"] = link.Actor.ToString("D"),
        ["Bone"] = link.Bone,
        ["Offset"] = CameraRecords.Array(link.Offset),
        ["Turn"] = new JsonArray(link.Turn.X, link.Turn.Y, link.Turn.Z, link.Turn.W),
    };

    /// <summary>The <c>Link</c> of the record in <paramref name="root"/>: null when the key is missing or null; throws when it can't be read.</summary>
    public static BoneLinkRecord? Read(JsonObject root)
    {
        if (!root.TryGetPropertyValue(Key, out var node) || node == null)
            return null;
        if (node is not JsonObject link)
            throw new InvalidDataException("its Link isn't an object or null");
        var actor = CameraRecords.Required(link, "Actor").GetValue<string>();
        if (!Guid.TryParseExact(actor, "D", out var id))
            throw new InvalidDataException($"its Link's actor '{actor}' isn't an id");
        var turn = CameraRecords.Floats(link, "Turn", 4);
        return new BoneLinkRecord(id, CameraRecords.Required(link, "Bone").GetValue<string>(), CameraRecords.Vector3Of(link, "Offset"),
            new Quaternion(turn[0], turn[1], turn[2], turn[3]));
    }
}

/// <summary>The game side the bone links read (<c>BoneLinkGame</c>): GPose, whether an actor is still tracked, and a body bone's place in the world now.</summary>
internal interface IBoneLinkGame
{
    bool InGPose { get; }

    /// <summary>Whether the actor is still tracked at its index with its address.</summary>
    bool Tracked(ActorId actor);

    /// <summary>
    /// The bone of the actor's body skeleton (found by name in any partial, again on every call, so a rebuilt skeleton is followed) placed in the
    /// world as the writer left it this frame; null when it doesn't read (no such bone, a redraw under way).
    /// </summary>
    WorldPlace? Bone(ActorId actor, string bone);
}

/// <summary>
/// The lights and props attached to bones (rows 122 and 53 of the adoption plan, p9-map section 5), after Ktisis's attached light, which copies
/// its bone's transform every frame (<c>Scene/Entities/World/LightEntity.cs</c>, <c>Update</c>, and <c>Editor/Posing/Attachment/AttachManager.cs</c>,
/// GPL-3.0). Here a link keeps an offset and turn taken at attach time (<see cref="BoneLinkMath"/>), so the light or prop stays where it was and
/// then follows, and a link is followed by name: <see cref="Step"/> runs on the framework thread right after the pose writer's edits each frame,
/// reads each bone live, and writes the light's place and turn (<see cref="LightList.Set"/>) or the prop's (<see cref="PropSpawns.SetTransform"/>,
/// its scale kept) only when they changed. A light or prop moved by anything else since the last step (the gizmo, the Place fields, Move to
/// camera, the Bridge) is taken as a new place on the bone: its offset is taken again rather than written over. Lifecycle: a light or prop
/// deleted or gone drops its link with no note; a bone that doesn't read (a redraw) holds the light or prop where it is until it reads again,
/// found again by name; an actor that goes (<c>ActorTracker.ActorRemoved</c>, or no longer tracked at its index and address) drops its links
/// with a note (<see cref="Note"/>), as Ktisis detaches when the skeleton goes; GPose's end and the other exits clear everything. Only the
/// light and prop lists are written, never an actor. No game access: the offline tests compile this file. Framework thread only.
/// </summary>
internal sealed class BoneLinkList(IBoneLinkGame game, LightList lights, PropSpawns props, Action<string>? warn = null)
{
    public const string NotInGPose = "Enter GPose to attach to a bone.";

    private sealed class State(BoneLinkTarget target, BoneLink link, WorldPlace? written)
    {
        public readonly BoneLinkTarget Target = target;
        public BoneLink Link = link;
        public WorldPlace? Written = written;
        public bool Waiting;
    }

    private readonly List<State> links = [];

    public int Count => links.Count;

    /// <summary>What happened to links dropped by themselves (their actor went), until the next attach, detach or clear.</summary>
    public string? Note { get; private set; }

    /// <summary>Writes made since the session started, for the Bridge.</summary>
    public long Writes { get; private set; }

    /// <summary>Every link by its light or prop, for a scene capture.</summary>
    public IReadOnlyDictionary<BoneLinkTarget, BoneLink> Links => links.ToDictionary(state => state.Target, state => state.Link);

    public BoneLinkView? Find(BoneLinkTarget target) => Get(target) is { } state ? new BoneLinkView(state.Target, state.Link, state.Waiting, state.Written) : null;

    /// <summary>
    /// Attaches the light or prop to the actor's body bone where both are now (replacing a link it had), so it stays where it is and follows
    /// the bone from the next step. Why not, or null.
    /// </summary>
    public string? Attach(BoneLinkTarget target, ActorId actor, string bone)
    {
        if (!game.InGPose)
            return NotInGPose;
        if (Place(target) is not { } now)
            return Unknown(target);
        if (!game.Tracked(actor))
            return $"Object {actor.ObjectIndex} isn't a tracked actor.";
        if (BoneLinkRecords.Problem(bone, Vector3.Zero, Quaternion.Identity) is { } refused)
            return refused;
        if (game.Bone(actor, bone) is not { } on || !BoneLinkMath.Finite(on))
            return $"The bone {bone} of object {actor.ObjectIndex} can't be read now: its body skeleton has no such bone, or it is being redrawn.";
        var (offset, turn) = BoneLinkMath.Attach(on, now);
        Set(target, new BoneLink(actor, bone, offset, turn), now);
        return null;
    }

    /// <summary>
    /// A saved link put back (a scene load): the light or prop follows the actor's bone with the saved offset and turn, moved onto it by the
    /// next step whatever its place now. Why not, or null.
    /// </summary>
    public string? Restore(BoneLinkTarget target, ActorId actor, string bone, Vector3 offset, Quaternion turn)
    {
        if (!game.InGPose)
            return NotInGPose;
        if (Place(target) == null)
            return Unknown(target);
        if (!game.Tracked(actor))
            return $"Object {actor.ObjectIndex} isn't a tracked actor.";
        if (BoneLinkRecords.Problem(bone, offset, turn) is { } refused)
            return refused;
        Set(target, new BoneLink(actor, bone, offset, Quaternion.Normalize(turn)), null);
        return null;
    }

    /// <summary>Takes the light or prop off its bone, where it is now. False when it had no link.</summary>
    public bool Detach(BoneLinkTarget target)
    {
        Note = null;
        return links.RemoveAll(state => state.Target == target) > 0;
    }

    /// <summary>An actor stopped being tracked: its links are dropped, the lights and props left where they are, with a note.</summary>
    public void ActorGone(int objectIndex)
    {
        for (var i = links.Count - 1; i >= 0; i--)
            if (links[i].Link.Actor.ObjectIndex == objectIndex)
                Drop(i, "is gone");
    }

    /// <summary>GPose ended, a zone change, the unload or a scene's parts put back: every link dropped, silently.</summary>
    public void Clear()
    {
        links.Clear();
        Note = null;
    }

    /// <summary>
    /// Each frame in GPose, right after the pose writer's edits: each link's light or prop placed on its bone as the bone is now. A link whose
    /// light or prop is gone is dropped, one whose actor is gone is dropped with a note; a bone that doesn't read holds the light or prop; one
    /// moved by anything else since the last step has its offset taken again; otherwise it is written when it would move.
    /// </summary>
    public void Step()
    {
        if (!game.InGPose)
            return;
        // Backwards by index: a drop removes only the link it is at, and a write can't change this list.
        for (var i = links.Count - 1; i >= 0; i--)
        {
            var state = links[i];
            if (!Listed(state.Target))
            {
                links.RemoveAt(i);
                continue;
            }
            if (!game.Tracked(state.Link.Actor))
            {
                Drop(i, "is no longer tracked");
                continue;
            }
            if (Place(state.Target) is not { } now)
                continue;
            var bone = game.Bone(state.Link.Actor, state.Link.Bone);
            state.Waiting = bone is not { } on || !BoneLinkMath.Finite(on);
            if (state.Waiting)
                continue;
            if (state.Written is { } written && !BoneLinkMath.Close(written, now))
            {
                var (offset, turn) = BoneLinkMath.Attach(bone!.Value, now);
                state.Link = state.Link with { Offset = offset, Turn = turn };
                state.Written = now;
                continue;
            }
            var wanted = BoneLinkMath.Compose(bone!.Value, state.Link.Offset, state.Link.Turn);
            if (!BoneLinkMath.Finite(wanted))
                continue;
            if (BoneLinkMath.Close(wanted, now))
            {
                state.Written = now;
                continue;
            }
            if (Write(state.Target, wanted) is { } problem)
            {
                warn?.Invoke($"The bone link of {state.Target} couldn't move it: {problem}");
                continue;
            }
            Writes++;
            state.Written = wanted;
        }
    }

    private void Set(BoneLinkTarget target, BoneLink link, WorldPlace? written)
    {
        links.RemoveAll(state => state.Target == target);
        links.Add(new State(target, link, written));
        Note = null;
    }

    /// <summary>Drops the link at <paramref name="index"/> because its actor <paramref name="why"/>, noting it.</summary>
    private void Drop(int index, string why)
    {
        var state = links[index];
        links.RemoveAt(index);
        Note = $"{Label(state.Target)} was attached to {state.Link.Bone} of object {state.Link.Actor.ObjectIndex}, which {why}: it stays where it was, attached to nothing.";
        warn?.Invoke(Note);
    }

    private State? Get(BoneLinkTarget target)
    {
        foreach (var state in links)
            if (state.Target == target)
                return state;
        return null;
    }

    /// <summary>Whether the light or prop is still in its list.</summary>
    private bool Listed(BoneLinkTarget target) => target.Kind == BoneLinkKind.Light ? lights.Find(target.Id) != null : props.Find(target.Id) != null;

    /// <summary>Where the light or prop is now: the light as the game holds it, the prop as Instant Pose last placed it; null when it can't be read.</summary>
    private WorldPlace? Place(BoneLinkTarget target)
    {
        if (target.Kind == BoneLinkKind.Light)
            return lights.Read(target.Id) is { } read ? new WorldPlace(read.Values.Position, read.Values.Rotation) : null;
        return props.Find(target.Id) is { } prop ? new WorldPlace(prop.Transform.Position, prop.Transform.Rotation) : null;
    }

    /// <summary>Moves the light or prop to the place (a prop keeps its scale). Why not, or null.</summary>
    private string? Write(BoneLinkTarget target, WorldPlace place)
    {
        if (target.Kind == BoneLinkKind.Light)
            return lights.Set(target.Id, default(LightValues) with { Position = place.Position, Rotation = place.Rotation }, LightFields.Position | LightFields.Rotation);
        return props.Find(target.Id) is { } prop
            ? props.SetTransform(target.Id, prop.Transform with { Position = place.Position, Rotation = place.Rotation })
            : Unknown(target);
    }

    private string Label(BoneLinkTarget target) => target.Kind == BoneLinkKind.Light
        ? lights.Find(target.Id)?.Label ?? $"Light {target.Id}"
        : props.Find(target.Id)?.Label ?? $"Prop {target.Id}";

    private static string Unknown(BoneLinkTarget target) => target.Kind == BoneLinkKind.Light ? $"There is no light {target.Id}." : $"There is no prop {target.Id}.";
}
