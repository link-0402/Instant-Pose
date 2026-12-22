using System.Numerics;

namespace InstantPose.Game;

/// <summary>Whose a tracked GPose actor is, for the actor list: the player's copy, a spawn of ours, or another's.</summary>
internal enum ActorKind
{
    /// <summary>The player's GPose copy (<see cref="YourCopy"/>: usually object 201).</summary>
    Yours,

    /// <summary>An actor Instant Pose spawned.</summary>
    Ours,

    /// <summary>Any other tracked actor: Brio's, Ktisis's, the game's GPose copies.</summary>
    NotOurs,

    /// <summary>
    /// A GPose Together stand-in (<c>StandIns.MemberOf</c>): our clone of a member's character, their GPose copy the game made, or an actor
    /// mapped to them by hand. Listed under the member's name; never deleted nor renamed here.
    /// </summary>
    Together,
}

/// <summary>What the actor list does to one row.</summary>
internal enum ActorAction
{
    Pick,
    Rename,
    Hide,
    MoveToYou,
    MoveToCamera,
    Clone,
    Delete,
    Redraw,
}

/// <summary>
/// Which row actions an actor allows: only our spawns are deleted, the player's copy isn't moved to itself, and a GPose Together stand-in is
/// neither deleted nor renamed. No game access.
/// </summary>
internal static class ActorRules
{
    public const string StandInDelete = "It stands in for a GPose Together member, so it can't be deleted while it does.";
    public const string StandInRename = "It stands in for a GPose Together member and is named after them.";

    /// <summary>The refusals on another GPose Together member's spawn made here (G4b): only its maker deletes, renames or dresses it.</summary>
    public const string RemoteSpawnDelete = "It is another GPose Together member's spawn: only they can delete it.";
    public const string RemoteSpawnRename = "It is another GPose Together member's spawn: only they can rename it.";
    public const string RemoteSpawnLook = "It is another GPose Together member's spawn: only they can change its look.";

    /// <summary>
    /// The kind of the actor at <paramref name="objectIndex"/>; <paramref name="yourCopy"/> is your copy's index (<see cref="YourCopy.Index"/>),
    /// <paramref name="standIn"/> whether it stands in for a GPose Together member (a spawn of ours or not).
    /// </summary>
    public static ActorKind Kind(int objectIndex, bool ours, int yourCopy, bool standIn = false) =>
        standIn ? ActorKind.Together : ours ? ActorKind.Ours : objectIndex == yourCopy ? ActorKind.Yours : ActorKind.NotOurs;

    /// <summary>Why the action isn't offered on an actor of this kind, or null when it is.</summary>
    public static string? Refusal(ActorKind kind, ActorAction action) => (kind, action) switch
    {
        (ActorKind.Together, ActorAction.Delete) => StandInDelete,
        (ActorKind.Together, ActorAction.Rename) => StandInRename,
        (not ActorKind.Ours, ActorAction.Delete) => "Only spawned actors can be deleted.",
        (ActorKind.Yours, ActorAction.MoveToYou) => "This is your own character.",
        _ => null,
    };

    /// <summary>
    /// Where Move to camera puts an actor standing at <paramref name="actor"/>: under the camera at <paramref name="eye"/>, at the actor's own
    /// height. Brio's <c>ActorLifetimeCapability.MoveToCamera</c> (GPL-3.0) puts the actor's feet at the camera itself, which leaves it in the
    /// air at eye height; without a floor test (a raycast is a game call no test has checked yet) the actor's own floor is the better guess.
    /// </summary>
    public static Vector3 UnderCamera(Vector3 actor, Vector3 eye) => eye with { Y = actor.Y };

    /// <summary>How far in front of the free camera Bring here puts a short row, in metres.</summary>
    public const float RowDistance = 2.5f;

    /// <summary>The gap between two actors on Bring here's row, in metres.</summary>
    public const float RowSpacing = 1f;

    /// <summary>
    /// The distance per metre of half the row's width that keeps a long row inside a view about 60 degrees wide (1 / tan 30° is 1.73, with
    /// a little room at the edges).
    /// </summary>
    public const float RowFit = 1.8f;

    /// <summary>
    /// Where Bring here puts actor <paramref name="index"/> of <paramref name="count"/>, standing at height <paramref name="actorY"/>: on a
    /// level row in front of the free camera (its pitch left out), <see cref="RowDistance"/> away or further so a long row fits the view
    /// (<see cref="RowFit"/>), the actors <see cref="RowSpacing"/> apart along the screen's right and centred, the first leftmost as the
    /// camera sees them. Each keeps its own height, as <see cref="UnderCamera"/> does, and turns to face the camera: a pure yaw, the game's
    /// (yaw 0 faces +Z).
    /// </summary>
    public static (Vector3 Spot, Quaternion Turn) InFrontOfCamera(FreePose camera, int index, int count, float actorY)
    {
        var halfWidth = Math.Max(0, count - 1) * RowSpacing / 2;
        var centre = camera.Position + FreeCameraMotion.Level(camera) * Math.Max(RowDistance, halfWidth * RowFit);
        var spot = centre + FreeCameraMotion.Right(camera) * (index * RowSpacing - halfWidth);
        return (spot with { Y = actorY }, Quaternion.CreateFromAxisAngle(Vector3.UnitY, camera.Yaw + MathF.PI));
    }

    /// <summary>
    /// Whether the list greys the actor's name: the game isn't drawing it (<paramref name="drawn"/>: no draw object, or its visible flag off:
    /// off screen, out of draw range, the crowd limit) and it isn't hidden by the user (<paramref name="hidden"/>: a user-hidden actor's flag
    /// reads the same, and the eye shows that).
    /// </summary>
    public static bool Dimmed(bool hidden, bool? drawn) => !hidden && drawn != true;

    /// <summary>The list's mark for the kind.</summary>
    public static string Label(ActorKind kind) => kind switch
    {
        ActorKind.Yours => "You",
        ActorKind.Ours => "Spawned",
        ActorKind.Together => "Together",
        _ => "Other",
    };

    /// <summary>A stand-in's tooltip line, <paramref name="member"/> the member's name as the lists show it (<see cref="ShownNames.Game"/>).</summary>
    public static string StandInTip(string member) => $"Stands in for {member} (GPose Together).";

    /// <summary>Another member's spawn's tooltip line, <paramref name="member"/> its maker's name as the lists show it.</summary>
    public static string RemoteSpawnTip(string member) => $"{member}'s spawn (GPose Together).";
}

/// <summary>A tracked actor as an identity: its object index and address. The address is a key only, never followed.</summary>
internal readonly record struct ActorId(int ObjectIndex, nint Address);

/// <summary>
/// The names the actor list shows in place of the game's, per GPose session, as Brio's rename does (<c>Entities/Actor/ActorEntity.cs</c>,
/// <c>FriendlyName</c>, GPL-3.0): the game object's name never changes.
/// Kept with the actor's address too, and forgotten when the tracker drops the actor (<see cref="Forget"/>): the game hands the same slot
/// out again at the same address, so only the forget stops the next actor at the index from inheriting it. A name a scene load gave as a
/// player character's (a GPose Together member's, <see cref="SceneActor.Player"/>) is kept marked so: the lists hide it as a player's name while
/// Hide player names is on (<see cref="Get(ActorId, bool)"/>). No game access.
/// </summary>
internal sealed class ActorNames
{
    public const int MaxLength = 64;

    private readonly Dictionary<int, (nint Address, string Name, bool Player)> names = [];

    /// <summary>Goes up on every change, for lists that cache their labels.</summary>
    public int Version { get; private set; }

    public int Count => names.Count;

    /// <summary>The actor's name in the list, or null for the game's.</summary>
    public string? Get(ActorId actor) => names.TryGetValue(actor.ObjectIndex, out var named) && named.Address == actor.Address ? named.Name : null;

    /// <summary>
    /// The actor's name as the lists, the target window and the files they write may show it: <see cref="Get(ActorId)"/>, but a player
    /// character's hidden as "Actor N" (<see cref="ShownNames.Hidden"/>) while <paramref name="hidePlayers"/> (the Hide player names setting) is
    /// on, whatever the game takes the actor for.
    /// </summary>
    public string? Get(ActorId actor, bool hidePlayers) =>
        hidePlayers && Player(actor) ? ShownNames.Hidden(true, true, actor.ObjectIndex) : Get(actor);

    /// <summary>Whether the actor's name is a player character's (<see cref="Set"/>'s <c>player</c>).</summary>
    public bool Player(ActorId actor) => names.TryGetValue(actor.ObjectIndex, out var named) && named.Address == actor.Address && named.Player;

    /// <summary>The name the list shows: the given one, else the game's.</summary>
    public string Shown(ActorId actor, string gameName) => Get(actor) ?? gameName;

    /// <summary>
    /// Names the actor (trimmed, at most <see cref="MaxLength"/> characters); an empty or null name goes back to the game's. With
    /// <paramref name="player"/> the name is a player character's (a scene load's for a GPose Together member). Whether it changed.
    /// </summary>
    public bool Set(ActorId actor, string? name, bool player = false)
    {
        name = name?.Trim() ?? string.Empty;
        if (name.Length > MaxLength)
            name = name[..MaxLength].TrimEnd();
        var before = Get(actor);
        if (name.Length == 0)
        {
            if (before == null)
                return false;
            names.Remove(actor.ObjectIndex);
        }
        else
        {
            if (before == name && Player(actor) == player)
                return false;
            names[actor.ObjectIndex] = (actor.Address, name, player);
        }
        Version++;
        return true;
    }

    /// <summary>The tracker dropped the actor at the index: its name goes.</summary>
    public void Forget(int objectIndex)
    {
        if (names.Remove(objectIndex))
            Version++;
    }

    public void Clear()
    {
        if (names.Count == 0)
            return;
        names.Clear();
        Version++;
    }
}

/// <summary>
/// The rows picked for the bulk clone and delete (the multi-select p3-map section 3 names after Ktisis; the design only, no code of
/// Ktisis's): a plain click picks one row, Ctrl+click adds or removes
/// one, Shift+click picks the rows from the last one clicked to this one, in the list's order. Rows are actor identities, dropped when the
/// tracker drops the actor (<see cref="Forget"/>) and on every tick when they no longer match a tracked actor (<see cref="Prune"/>). No
/// game access.
/// </summary>
internal sealed class ActorPicks
{
    private readonly List<ActorId> picked = [];

    public IReadOnlyList<ActorId> Picked => picked;

    /// <summary>The row the last plain or Ctrl click was on, where a Shift+click's run starts.</summary>
    public ActorId? Anchor { get; private set; }

    public int Count => picked.Count;

    public bool Contains(ActorId actor) => picked.Contains(actor);

    /// <summary>A click on <paramref name="actor"/>'s row; <paramref name="order"/> is the list as shown.</summary>
    public void Click(ActorId actor, bool ctrl, bool shift, IReadOnlyList<ActorId> order)
    {
        if (shift && Anchor is { } anchor && IndexIn(order, anchor) is var from and >= 0 && IndexIn(order, actor) is var to and >= 0)
        {
            if (!ctrl)
                picked.Clear();
            for (var i = Math.Min(from, to); i <= Math.Max(from, to); i++)
                if (!picked.Contains(order[i]))
                    picked.Add(order[i]);
            return;
        }
        if (ctrl)
        {
            if (!picked.Remove(actor))
                picked.Add(actor);
        }
        else
        {
            picked.Clear();
            picked.Add(actor);
        }
        Anchor = actor;
    }

    /// <summary>Drops the rows <paramref name="tracked"/> no longer finds; how many went.</summary>
    public int Prune(Func<ActorId, bool> tracked)
    {
        var dropped = picked.RemoveAll(actor => !tracked(actor));
        if (Anchor is { } anchor && !tracked(anchor))
            Anchor = null;
        return dropped;
    }

    /// <summary>The tracker dropped the actor at the index.</summary>
    public void Forget(int objectIndex)
    {
        picked.RemoveAll(actor => actor.ObjectIndex == objectIndex);
        if (Anchor?.ObjectIndex == objectIndex)
            Anchor = null;
    }

    public void Clear()
    {
        picked.Clear();
        Anchor = null;
    }

    private static int IndexIn(IReadOnlyList<ActorId> order, ActorId actor)
    {
        for (var i = 0; i < order.Count; i++)
            if (order[i] == actor)
                return i;
        return -1;
    }
}

/// <summary>
/// The GPose target and the posed actor kept together, Brio's <c>Game/Core/TargetService.cs</c> (GPL-3.0): each tick compares the target
/// with the last one seen, here by object index and address. Unlike Brio's, only a pick the user made (<see cref="Picked"/>: a row, the
/// actor picker, the Bridge tool) sets the target, never a spawn or the editor falling back to another actor when its own went; a target is
/// followed only when it is a tracked actor (Brio doesn't check), and a target the editor couldn't take yet (a gesture under way) is tried
/// again on the next tick. A pick and a target change in the same tick: the pick wins. After a set, the target read back is the one
/// remembered, so a set that didn't take can't undo the pick on the next tick. The last target is forgotten when the tracker drops its actor
/// (<see cref="ActorGone"/>): the game hands the same slot out again at the same address. No game access.
/// </summary>
internal sealed class TargetSync
{
    private ActorId lastTarget;
    private ActorId? picked;

    /// <summary>The user picked <paramref name="actor"/>; the next <see cref="Step"/> makes it the target when the setting says so.</summary>
    public void Picked(ActorId actor) => picked = actor;

    /// <summary>The tracker dropped the actor at the index: when it was the last target, a target there is new again.</summary>
    public void ActorGone(int objectIndex)
    {
        if (lastTarget.ObjectIndex == objectIndex)
            lastTarget = default;
    }

    /// <summary>GPose ended: the next one starts afresh.</summary>
    public void Reset()
    {
        lastTarget = default;
        picked = null;
    }

    /// <summary>
    /// One tick: <paramref name="target"/> is the GPose target now (address 0 for none), <paramref name="tracked"/> says whether an actor is
    /// tracked at that index and address, <paramref name="setTarget"/> makes one the GPose target and returns the target read back after,
    /// and <paramref name="pick"/> makes one the posed actor (false when the editor refused).
    /// </summary>
    public void Step(ActorId target, bool pickSetsTarget, bool targetPicks, Func<ActorId, bool> tracked, Func<ActorId, ActorId> setTarget,
        Func<ActorId, bool> pick)
    {
        if (picked is { } chosen)
        {
            picked = null;
            if (pickSetsTarget && chosen.Address != 0 && chosen != target && tracked(chosen))
                target = setTarget(chosen);
            // The pick wins: a target change in the same tick isn't followed.
            lastTarget = target;
            return;
        }
        if (target == lastTarget)
            return;
        if (target.Address == 0 || !targetPicks)
        {
            lastTarget = target;
            return;
        }
        // Not a tracked actor (yet), or the editor busy: asked again next tick.
        if (tracked(target) && pick(target))
            lastTarget = target;
    }
}