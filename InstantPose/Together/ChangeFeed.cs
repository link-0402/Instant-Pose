using System.Numerics;
using InstantPose.Posing;

namespace InstantPose.Together;

/// <summary>What GPose Together reads from the game about the actors this player owns (gpose-together-map section 3.2).</summary>
internal interface ITogetherGame
{
    /// <summary>Whether this player owns the actor: their own GPose character (201) or an actor they spawned.</summary>
    bool Owned(int objectIndex);

    /// <summary>The actors this player owns now, by object index.</summary>
    IEnumerable<int> OwnedActors { get; }

    /// <summary>
    /// The actor's whole final pose in absolute model space by <see cref="TogetherCodec.BoneKey"/>, or null when it isn't copied yet (asking
    /// watches it: ask again on a later tick) or can't be read.
    /// </summary>
    IReadOnlyDictionary<string, MotionTransform>? FullPose(int objectIndex);

    /// <summary>Where the actor stands now: its override, else the original waiting to be written back, else the game's; null when unreadable.</summary>
    ActorTransform? ModelNow(int objectIndex);

    /// <summary>The status effects Instant Pose added to the actor that the game shows, by id (<see cref="Game.ActorStatuses.Ours"/>).</summary>
    IReadOnlyList<ushort> Statuses(int objectIndex) => [];

    /// <summary>Goes up on every change to the status effects Instant Pose added (<see cref="Game.ActorStatuses.Version"/>).</summary>
    int StatusVersion => 0;

    /// <summary>What the Animation window plays on the actor now, its clips' times read now; null when it plays nothing (as a game without one).</summary>
    TogetherAnimation? Animation(int objectIndex) => null;

    /// <summary>The actor's edits as stored, by <see cref="TogetherCodec.BoneKey"/>.</summary>
    IReadOnlyDictionary<string, BoneOffset> Offsets(int objectIndex) => new Dictionary<string, BoneOffset>();

    /// <summary>Whether the actor stands still (its motion frozen), so a pose of it that changed is a change to send (<see cref="ChangeFeed.DriftEvery"/>).</summary>
    bool Still(int objectIndex) => false;
}

/// <summary>
/// What the Animation window plays on an actor (together-animation-sync-plan section 2): the body and overlay timelines (0 for none), the
/// speed, the pause, how many plays and restarts it had, and each clip's time in seconds, null while it can't be read (not started yet).
/// </summary>
internal readonly record struct TogetherAnimation(ushort Body, ushort Overlay, float Speed, bool Paused, int Plays, float? BodyTime = null, float? OverlayTime = null);

/// <summary>
/// GPose Together's change feed for pose and model transform (gpose-together-map sections 3.3 and 3.8): it hears every gesture
/// (<see cref="PoseGestures.Changed"/>) and every model transform change (<see cref="ActorTransforms.Changed"/>) on the actors this player owns, and
/// turns them into payloads for <see cref="Take"/>. A gesture's begin takes the actor's soft lock and its end gives it back; while it is open the
/// bones its updates changed go out, in absolute model space as the writer shows them (a face's or hair's under the head as posed, with that
/// head), at most every <see cref="Interval"/>, with a whole pose every
/// <see cref="KeyframeInterval"/>; at its end, and after an undo, a redo, a clear or a reset, the whole pose goes out with <c>end</c> set, split so
/// no payload holds more than <see cref="MaxBones"/> bones. A whole pose is read from the copies only once the writer wrote a frame after the
/// change (that frame's copies don't show it yet), and a changed bone it doesn't show yet still goes out after it. A model transform goes
/// out whole at most every <see cref="Interval"/>, the last value always. The status effects added to an owned actor go out as its whole list
/// whenever the list changed (<see cref="ITogetherGame.StatusVersion"/>), none once they were all removed. Changes made while
/// <see cref="Remote"/> is open (another player's, applied here) are never sent back, and statuses only ever go out for owned actors. What the Animation window plays on an owned actor (together-animation-sync-plan section 2) is read each
/// <see cref="Take"/>: an <c>anim</c> payload goes on every change (play, restart, pause, speed, stop), at most every <see cref="Interval"/>,
/// again every <see cref="AnimBeat"/> while it plays (the first <see cref="FirstAnimBeat"/> after a play, once the clip runs) and on a member's
/// hello; while it plays its edits go as <c>offsets</c> in place of absolute poses (they ride the motion), on a gesture's changes and every
/// <see cref="AnimBeat"/>, and its stop asks for the whole pose. GPose motion freeze stops remote playback and sends the frozen pose and world
/// transform, even if the local player still holds a clip. The stop goes once an id told playing plays no more, whatever ended it (GPose's
/// end, the actor going, a lost connection meanwhile: the ids told are kept over those), and a member's hello gets one for each owned actor
/// that played in this lobby and plays nothing now. The <c>anim</c> payload's time stamp is the session's to set. An owned actor that comes
/// while in the lobby (GPose entered again, a new spawn) goes out whole once, as at a hello, so nobody shows an older one of it; an actor whose
/// receivers missed something goes out whole again when asked (<see cref="SendAgain"/>); and one that stands still is looked at every
/// <see cref="DriftEvery"/>, its whole pose sent when it isn't what was last sent (its motion frozen after the last change, a gaze that followed
/// something). A change of an actor that isn't yours, made here by hand, is only noted (<see cref="TakeStrays"/>): the session puts the owner's
/// back. Nothing is heard unless <see cref="Active"/>. Framework
/// thread only. No game access: the offline tests compile this file.
/// </summary>
internal sealed class ChangeFeed : IDisposable
{
    /// <summary>The shortest time between two payloads of one actor's bones or model transform: 20 a second.</summary>
    public const long Interval = 50;

    /// <summary>How often a gesture still open sends the whole pose again, in milliseconds.</summary>
    public const long KeyframeInterval = 5000;

    /// <summary>The most bones one pose payload holds, so a sealed frame stays well under the relay's 64 KB.</summary>
    public const int MaxBones = 100;

    /// <summary>How often a playing actor's playback and edits go out again unchanged, in milliseconds, and how soon after a play the first does.</summary>
    public const long AnimBeat = 2000, FirstAnimBeat = 500;

    /// <summary>
    /// How often an actor standing still is looked at for a pose that changed with no gesture, and the longest it waits between two sends when it
    /// keeps changing (each waits twice as long as the one before), in milliseconds.
    /// </summary>
    public const long DriftEvery = 1000, DriftLongest = 10_000;

    /// <summary>What two looks may differ by and still be one pose: a millimetre, half a degree (its half angle's cosine), a thousandth of scale.</summary>
    private const float NearPosition = 0.001f, NearTurn = 0.99999f, NearScale = 0.001f;

    private readonly PoseGestures gestures;
    private readonly ActorTransforms transforms;
    private readonly PoseCaptures captures;
    private readonly ITogetherGame game;
    private readonly SyncIds ids;
    private readonly Func<long> clock;
    private readonly Dictionary<int, ActorFeed> actors = [];
    private readonly List<TogetherPayload> locks = [];
    // The first partial's bones an update's partial roots hang from, as posed (Shown).
    private readonly Dictionary<string, MotionTransform> rootParents = new(StringComparer.Ordinal);
    // The ids told playing, with their play count, till their stop goes; every id told playing in this lobby, with its last play count; the
    // ids a hello is to be told play nothing; each id's last playback version. By sync id, kept when an actor's feed goes, so a stop isn't lost
    // with it.
    private readonly Dictionary<Guid, int> toldPlaying = [], played = [];
    private readonly HashSet<Guid> helloStops = [];
    private readonly Dictionary<Guid, long> versions = [];
    private int remote;
    private bool active;
    // The status list each owned actor was last sent, and the statuses' version then. Every list is due once a member came or the feed was
    // switched on again (what was sent may have been missed), an empty one for each actor that had statuses sent; an actor that went or is no
    // longer yours owes the members an empty list, kept until it can go out.
    private readonly Dictionary<int, ushort[]> sentStatuses = [];
    private readonly HashSet<int> hadStatuses = [];
    private readonly HashSet<Guid> statusesGone = [];
    private int? statusVersion;
    private bool statusesDue = true;
    // The actors whose statuses are to go once more, none too (asked for again).
    private readonly HashSet<int> statusesAgain = [];
    // The owned actors at the last read, null before the first since the feed was switched on.
    private HashSet<int>? known;
    // Other members' actors changed here by hand since the last TakeStrays.
    private readonly HashSet<int> strays = [];

    private sealed class ActorFeed
    {
        /// <summary>Bones changed since the last payload, by key.</summary>
        public readonly Dictionary<string, MotionTransform> Dirty = new(StringComparer.Ordinal);

        /// <summary>What the members were last sent, by key.</summary>
        public readonly Dictionary<string, MotionTransform> Sent = new(StringComparer.Ordinal);

        /// <summary>The bones (partial, index) the open gesture changed at some update: sent again whenever they move, back to where they began included.</summary>
        public readonly HashSet<(PartialKey Key, int Bone)> Touched = [];

        public bool Open, Full, End, Model, Frozen;
        public long PoseAt = long.MinValue / 2, ModelAt = long.MinValue / 2, KeyframeAt;

        /// <summary>The writer frame in which the whole pose was asked for: it is read from a later one.</summary>
        public long FullFrame = -1;

        /// <summary>What the members were last told it plays (null: nothing, or its stop told), the clips' times then, and when.</summary>
        public TogetherAnimation? Anim;
        public float BodyTime, OverlayTime;
        public long AnimAt = long.MinValue / 2, AnimBeatAt, OffsetsAt = long.MinValue / 2;
        public bool AnimDue, OffsetsDue;

        /// <summary>The model transform last sent, null for none.</summary>
        public ActorTransform? SentModel;

        /// <summary>The pose at the last look at it standing still (<see cref="Drift"/>), and when that was.</summary>
        public IReadOnlyDictionary<string, MotionTransform>? Looked;
        public long LookedAt = long.MinValue / 2;

        /// <summary>When it was last sent for a pose that changed with no gesture, and how long the next one waits.</summary>
        public long DriftedAt = long.MinValue / 2, DriftWait;
    }

    public ChangeFeed(PoseGestures gestures, ActorTransforms transforms, PoseCaptures captures, ITogetherGame game, SyncIds ids,
        Func<long>? clockMilliseconds = null)
    {
        this.gestures = gestures;
        this.transforms = transforms;
        this.captures = captures;
        this.game = game;
        this.ids = ids;
        clock = clockMilliseconds ?? (() => Environment.TickCount64);
        gestures.Changed += OnGesture;
        transforms.Changed += OnModel;
    }

    /// <summary>
    /// Whether the feed hears changes (a lobby joined); switched off, it forgets what waited. Switched on with a gesture open on one of your
    /// actors (one that went on over a lost connection), that actor's lock is taken again, so its end gives it back.
    /// </summary>
    public bool Active
    {
        get => active;
        set
        {
            var was = active;
            active = value;
            if (!value)
            {
                actors.Clear();
                locks.Clear();
                statusesDue = true;
                statusesAgain.Clear();
                helloStops.Clear();
                strays.Clear();
                known = null;
            }
            else if (!was && (gestures.Active?.Key.ObjectIndex ?? gestures.Group?.ObjectIndex) is { } open && game.Owned(open))
            {
                var actor = Feed(open);
                actor.Open = true;
                actor.KeyframeAt = clock();
                locks.Add(new LockPayload(ids.IdOf(open).ToString("D"), true));
            }
        }
    }

    /// <summary>The actors whose lock is held now: a gesture open on them.</summary>
    public IEnumerable<int> Locked => actors.Where(actor => actor.Value.Open).Select(actor => actor.Key);

    /// <summary>A scope in which changes are another player's, applied here: none is sent back.</summary>
    public IDisposable Remote()
    {
        remote++;
        return new RemoteScope(this);
    }

    private sealed class RemoteScope(ChangeFeed feed) : IDisposable
    {
        private bool done;

        public void Dispose()
        {
            if (done)
                return;
            done = true;
            feed.remote--;
        }
    }

    /// <summary>
    /// A member came: every owned actor's whole pose goes out again (its edits, while it plays), what it plays (a stop when nothing and it
    /// played before in this lobby, so a stop they missed isn't lost), its absolute model transform and its status effects (none too).
    /// </summary>
    public void SendAll()
    {
        if (!active)
            return;
        statusesDue = true;
        foreach (var objectIndex in game.OwnedActors)
            SendActor(objectIndex);
    }

    /// <summary>All of the owned actor with the sync id goes out once more: a member is missing something of it. Nothing for an id that isn't one now.</summary>
    public void SendAgain(Guid id)
    {
        if (!active)
            return;
        foreach (var objectIndex in game.OwnedActors)
        {
            if (ids.IdOf(objectIndex) != id)
                continue;
            SendActor(objectIndex);
            statusesAgain.Add(objectIndex);
            return;
        }
    }

    /// <summary>The sync ids of the actors you own now.</summary>
    public IEnumerable<Guid> OwnedIds => game.OwnedActors.Select(ids.IdOf);

    /// <summary>The actors that aren't yours whose pose or model transform changed here by hand since the last call.</summary>
    public int[] TakeStrays()
    {
        if (strays.Count == 0)
            return [];
        int[] taken = [.. strays];
        strays.Clear();
        return taken;
    }

    private void SendActor(int objectIndex)
    {
        var id = ids.IdOf(objectIndex);
        var actor = Feed(objectIndex);
        AskFull(actor, false);
        actor.AnimDue = actor.OffsetsDue = true;
        // The other client may have entered GPose before you moved. Its copy can be at a different height even with no override here.
        actor.Model = true;
        // Take filters out the ids still playing when this hello goes out.
        if (played.ContainsKey(id))
            helloStops.Add(id);
    }

    /// <summary>The lobby was left for good: no stop is owed to the next one.</summary>
    public void ForgetPlays()
    {
        toldPlaying.Clear();
        played.Clear();
        helloStops.Clear();
    }

    /// <summary>The payloads due now, oldest kind first: the locks, then each actor's playback, its pose (or edits) and its model transform.</summary>
    public List<TogetherPayload> Take()
    {
        var due = new List<TogetherPayload>(locks);
        locks.Clear();
        if (!active)
            return due;
        var now = clock();
        int[] owned = [.. game.OwnedActors];
        // One that came since the last read: the members have nothing of it, or what an older one at its id was. Those there at the first read
        // go out at each member's hello.
        if (known == null)
            known = [.. owned];
        else
        {
            foreach (var objectIndex in owned)
                if (known.Add(objectIndex))
                    SendActor(objectIndex);
            if (known.Count > owned.Length)
                known.IntersectWith(owned);
        }
        // Every owned actor the Animation window plays on, edited or not.
        var playing = new Dictionary<int, TogetherAnimation>();
        var playingIds = new HashSet<Guid>();
        foreach (var objectIndex in owned)
        {
            // A paused timeline still owns its effects, and seeking can't reproduce a frozen frame without a readable clip clock.
            // Send the frame the owner actually sees. Leave their local player alone so a thaw resumes at its current time.
            if (game.Still(objectIndex))
            {
                var actor = Feed(objectIndex);
                if (!actor.Frozen)
                {
                    actor.Frozen = actor.Model = true;
                    AskFull(actor, true);
                }
                continue;
            }
            if (actors.TryGetValue(objectIndex, out var previous))
                previous.Frozen = false;
            if (game.Animation(objectIndex) is { } anim)
            {
                playing[objectIndex] = anim;
                playingIds.Add(ids.IdOf(objectIndex));
                Feed(objectIndex);
            }
        }
        // Told playing and plays no more (stopped, GPose ended, the actor went, a stop owed from before a lost connection), or a hello to be
        // told it plays nothing: the members stop it.
        foreach (var (id, plays) in toldPlaying.ToArray())
            if (!playingIds.Contains(id))
            {
                due.Add(Stopped(id, plays));
                toldPlaying.Remove(id);
                helloStops.Remove(id);
            }
        foreach (var id in helloStops)
            if (!playingIds.Contains(id))
                due.Add(Stopped(id, played.GetValueOrDefault(id)));
        helloStops.Clear();
        foreach (var (objectIndex, actor) in actors.ToArray())
        {
            if (!game.Owned(objectIndex))
            {
                // GPose ended or the actor went with a gesture open: its lock is still given back.
                actors.Remove(objectIndex);
                if (actor.Open)
                    due.Add(new LockPayload(ids.IdOf(objectIndex).ToString("D"), false));
                continue;
            }
            var id = ids.IdOf(objectIndex);
            if (playing.TryGetValue(objectIndex, out var animation))
            {
                Animated(due, objectIndex, id, actor, animation, now);
                actor.Looked = null;
            }
            else
            {
                if (actor.Anim != null)
                {
                    // Stopped (its stop went above): the whole pose, absolute again, once the writer has written a frame of it.
                    actor.Anim = null;
                    if (!actor.Frozen)
                        AskFull(actor, true);
                }
                Drift(objectIndex, actor, now);
                Posed(due, objectIndex, id, actor, now);
            }
            if (actor.Model && now - actor.ModelAt >= Interval && game.ModelNow(objectIndex) is { IsValid: true } model)
            {
                due.Add(new ModelPayload(id, model));
                actor.SentModel = model;
                actor.Model = false;
                actor.ModelAt = now;
            }
        }
        TakeStatuses(due);
        return due;
    }

    /// <summary>
    /// An actor standing still, with nothing of it open or due: every <see cref="DriftEvery"/> its pose as shown is compared with the one the
    /// members were last sent, and the whole pose asked for when it differs and held since the last look (hair and cloth still settling after a
    /// freeze don't go out over and over); its model transform too, once one was sent.
    /// </summary>
    private void Drift(int objectIndex, ActorFeed actor, long now)
    {
        if (actor.Open || actor.Full || actor.Dirty.Count > 0 || !actor.Frozen)
        {
            actor.Looked = null;
            return;
        }
        // Not copied yet: asked again on the next tick.
        if (now - actor.LookedAt < DriftEvery || game.FullPose(objectIndex) is not { } pose)
            return;
        actor.LookedAt = now;
        var held = actor.Looked is { } last && Near(last, pose);
        actor.Looked = pose;
        if (!held)
            return;
        var posed = !Near(actor.Sent, pose);
        var placed = actor.SentModel is { } told && game.ModelNow(objectIndex) is { } model && !model.IsApproximately(told);
        // One that never stays for long (a gaze after the camera) goes less and less often; one that stayed a while starts over.
        if (!posed && !placed || now - actor.DriftedAt < actor.DriftWait)
            return;
        actor.DriftWait = now - actor.DriftedAt < 3 * DriftLongest ? Math.Clamp(actor.DriftWait * 2, DriftEvery, DriftLongest) : DriftEvery;
        actor.DriftedAt = now;
        if (posed)
            AskFull(actor, false);
        actor.Model |= placed;
    }

    /// <summary>Whether every bone of <paramref name="pose"/> is where <paramref name="other"/> has it.</summary>
    private static bool Near(IReadOnlyDictionary<string, MotionTransform> other, IReadOnlyDictionary<string, MotionTransform> pose)
    {
        foreach (var (key, bone) in pose)
            if (!other.TryGetValue(key, out var was) || Vector3.DistanceSquared(was.Position, bone.Position) > NearPosition * NearPosition ||
                MathF.Abs(Quaternion.Dot(was.Rotation, bone.Rotation)) < NearTurn || Vector3.DistanceSquared(was.Scale, bone.Scale) > NearScale * NearScale)
                return false;
        return true;
    }

    /// <summary>
    /// Once the statuses changed: each owned actor's whole list, when it isn't the one last sent (none sent counts as an empty list); when every
    /// list is due, each owned actor's, none too; one asked for again whatever it holds; and the empty list owed for each actor that went or is
    /// no longer yours.
    /// </summary>
    private void TakeStatuses(List<TogetherPayload> due)
    {
        var version = game.StatusVersion;
        if (!statusesDue && statusVersion == version && statusesGone.Count == 0 && statusesAgain.Count == 0)
            return;
        var all = statusesDue;
        statusesDue = false;
        statusVersion = version;
        var owned = game.OwnedActors.ToHashSet();
        // No longer yours (GPose ended): the members are told it has none.
        foreach (var gone in sentStatuses.Keys.Where(objectIndex => !owned.Contains(objectIndex)).ToArray())
        {
            hadStatuses.Remove(gone);
            if (sentStatuses.Remove(gone, out var statuses) && statuses.Length > 0)
                statusesGone.Add(ids.IdOf(gone));
        }
        foreach (var gone in statusesGone)
            due.Add(new StatusPayload(gone, []));
        statusesGone.Clear();
        foreach (var objectIndex in owned)
        {
            ushort[] list = [.. game.Statuses(objectIndex).Where(id => id != 0).Distinct().Order().Take(TogetherCodec.MaxStatuses)];
            // Every list due: an empty one only for an actor that had statuses sent (a member may have missed their removal).
            if (!statusesAgain.Contains(objectIndex) &&
                (all ? list.Length == 0 && !hadStatuses.Contains(objectIndex) : (sentStatuses.GetValueOrDefault(objectIndex) ?? []).AsSpan().SequenceEqual(list)))
                continue;
            sentStatuses[objectIndex] = list;
            if (list.Length > 0)
                hadStatuses.Add(objectIndex);
            due.Add(new StatusPayload(ids.IdOf(objectIndex), list));
        }
        statusesAgain.Clear();
    }

    /// <summary>The actor's bones as absolute poses: a keyframe while a gesture is open, the whole pose once written, else the changed bones.</summary>
    private void Posed(List<TogetherPayload> due, int objectIndex, Guid id, ActorFeed actor, long now)
    {
        if (actor.Open && !actor.Full && now - actor.KeyframeAt >= KeyframeInterval)
        {
            AskFull(actor, false);
            actor.KeyframeAt = now;
        }
        // Not written since it was asked for, or not copied yet: asked again on a later tick.
        if (actor.Full && captures.Frame > actor.FullFrame && game.FullPose(objectIndex) is { } bones)
        {
            Split(due, id, bones, true, actor.End);
            actor.Sent.Clear();
            foreach (var (key, value) in bones)
                actor.Sent[key] = value;
            // A bone changed after the copies were made still goes out.
            foreach (var key in actor.Dirty.Keys.ToArray())
                if (bones.TryGetValue(key, out var shown) && shown == actor.Dirty[key])
                    actor.Dirty.Remove(key);
            actor.Full = actor.End = false;
            actor.PoseAt = now;
        }
        else if (!actor.Full && actor.Dirty.Count > 0 && now - actor.PoseAt >= Interval)
        {
            Split(due, id, actor.Dirty, false, false);
            foreach (var (key, value) in actor.Dirty)
                actor.Sent[key] = value;
            actor.Dirty.Clear();
            actor.PoseAt = now;
        }
    }

    /// <summary>
    /// A playing actor: its playback on a change (at most every <see cref="Interval"/>) and every beat; its edits as offsets on a gesture's
    /// change, a whole pose asked for, its first word, and every beat. A play's first word puts its clips at 0 while they can't be read yet (they
    /// bind a frame after the play); otherwise a clip not read now is where the last word put it.
    /// </summary>
    private void Animated(List<TogetherPayload> due, int objectIndex, Guid id, ActorFeed actor, TogetherAnimation anim, long now)
    {
        var told = actor.Anim;
        var fresh = told is not { } was || was.Plays != anim.Plays;
        if (told == null)
            actor.OffsetsDue = true;
        if (told is not { } before || before with { BodyTime = null, OverlayTime = null } != anim with { BodyTime = null, OverlayTime = null })
            actor.AnimDue = true;
        if (actor.AnimDue && now - actor.AnimAt >= Interval || now >= actor.AnimBeatAt)
        {
            var body = anim.BodyTime ?? (fresh ? 0 : Moved(actor.BodyTime, told, actor.AnimAt, now));
            var overlay = anim.OverlayTime ?? (fresh ? 0 : Moved(actor.OverlayTime, told, actor.AnimAt, now));
            due.Add(new AnimPayload(id, NextVersion(id), anim.Body, anim.Overlay, anim.Speed, anim.Paused, anim.Plays, body, overlay, 0));
            toldPlaying[id] = played[id] = anim.Plays;
            actor.Anim = anim;
            actor.BodyTime = body;
            actor.OverlayTime = overlay;
            actor.AnimAt = now;
            actor.AnimDue = false;
            actor.AnimBeatAt = now + (fresh ? FirstAnimBeat : AnimBeat);
        }
        // Edits ride the motion: never an absolute pose, which the clip's next frame would move from under them.
        if ((actor.OffsetsDue || actor.Full || actor.Dirty.Count > 0) && now - actor.OffsetsAt >= Interval || now - actor.OffsetsAt >= AnimBeat)
        {
            SplitOffsets(due, id, game.Offsets(objectIndex));
            actor.Dirty.Clear();
            actor.Full = actor.End = false;
            actor.OffsetsDue = false;
            actor.OffsetsAt = now;
        }
    }

    /// <summary>A clip's time told at <paramref name="at"/>, moved on to <paramref name="now"/> at the speed told.</summary>
    private static float Moved(float time, TogetherAnimation? told, long at, long now) =>
        told is { Paused: false, Speed: var speed } ? time + (now - at) / 1000f * speed : time;

    /// <summary>The id's next playback version: above every one sent, and above the clock's milliseconds, so a feed made again goes on above.</summary>
    private long NextVersion(Guid id) => versions[id] = Math.Max(versions.GetValueOrDefault(id) + 1, clock());

    /// <summary>The id's stop: both timelines 0.</summary>
    private AnimPayload Stopped(Guid id, int plays) => new(id, NextVersion(id), 0, 0, 1, false, plays, 0, 0, 0);

    /// <summary>The actor stopped being tracked: what waited for it goes, its lock with it, and the members hear it has no statuses now.</summary>
    public void Forget(int objectIndex)
    {
        // Another at its index is a new one.
        known?.Remove(objectIndex);
        // Its statuses went with it (GPose ended): the members are told it has none, once connected.
        hadStatuses.Remove(objectIndex);
        if (sentStatuses.Remove(objectIndex, out var statuses) && statuses.Length > 0)
            statusesGone.Add(ids.IdOf(objectIndex));
        if (actors.Remove(objectIndex, out var actor) && actor.Open && active)
            locks.Add(new LockPayload(ids.IdOf(objectIndex).ToString("D"), false));
    }

    private void OnGesture(GestureEvent change)
    {
        if (!active || remote > 0)
            return;
        if (!game.Owned(change.ObjectIndex))
        {
            // A gesture ending on an actor no longer yours (GPose ended under it): its lock is given back, nothing else sent.
            if (change.Change == GestureChange.Ended)
                Forget(change.ObjectIndex);
            if (change.Change is GestureChange.Ended or GestureChange.Replaced)
                strays.Add(change.ObjectIndex);
            return;
        }
        var actor = Feed(change.ObjectIndex);
        switch (change.Change)
        {
            case GestureChange.Began:
                actor.Touched.Clear();
                actor.KeyframeAt = clock();
                if (!actor.Open)
                {
                    actor.Open = true;
                    locks.Add(new LockPayload(ids.IdOf(change.ObjectIndex).ToString("D"), true));
                }
                break;
            case GestureChange.Updated when change.Gesture is { Target: { } target, Pose: { } pose } gesture:
            {
                var shown = Shown(gesture, target);
                var dirtied = false;
                for (var b = 0; b < target.Length && b < gesture.Partial.Bones.Length; b++)
                {
                    var bone = gesture.Partial.Bones[b];
                    if (bone.IsPartialRoot && !bone.IsSkeletonRoot)
                        continue;
                    // Most bones of an update are as they began and never moved: skipped before any key is made.
                    if (target[b] == pose[b] && !actor.Touched.Contains((gesture.Key, b)))
                        continue;
                    actor.Touched.Add((gesture.Key, b));
                    var key = TogetherCodec.BoneKey(gesture.Key.Slot, gesture.Key.Partial, bone.Name);
                    if (!actor.Sent.TryGetValue(key, out var sent) || sent != shown[b])
                    {
                        actor.Dirty[key] = shown[b];
                        dirtied = true;
                    }
                    else
                        actor.Dirty.Remove(key);
                }
                // The bones the partial's roots hang from go with it, so a receiver places it under them as posed here, not under its own
                // stand-in's (the load takes a root from the first partial's bone of its name).
                if (dirtied)
                    foreach (var (name, value) in rootParents)
                        actor.Dirty[TogetherCodec.BoneKey(gesture.Key.Slot, 0, name)] = value;
                break;
            }
            case GestureChange.Ended:
                if (actor.Open)
                {
                    actor.Open = false;
                    locks.Add(new LockPayload(ids.IdOf(change.ObjectIndex).ToString("D"), false));
                }
                AskFull(actor, true);
                break;
            case GestureChange.Replaced:
                AskFull(actor, true);
                break;
        }
    }

    /// <summary>
    /// <paramref name="target"/> where the writer shows it. A partial after its slot's first (the face, the hair) is built on its base pose, each
    /// root where the animation has it, and the writer then sets every root on the first partial's bone it hangs from as posed, carrying the
    /// bones below (<c>PoseWriter.Reparent</c>): so each bone is placed again under that bone as posed, by the group's first-partial member's
    /// own target when it has one, else as this partial's latest capture shows the root. Those bones are left in <see cref="rootParents"/> by
    /// name. The target itself for a first partial, or with no capture to read.
    /// </summary>
    private MotionTransform[] Shown(PoseGesture gesture, MotionTransform[] target)
    {
        rootParents.Clear();
        var partial = gesture.Partial;
        if (gesture.Key.Partial == 0 || captures.Latest(gesture.Key) is not { } capture || capture.Partial != partial || target.Length != partial.Bones.Length)
            return target;
        var first = gestures.Group?.Member(gesture.Key with { Partial = 0 })?.Target;
        var shown = (MotionTransform[])target.Clone();
        // Parents come before their children (the gesture began on a partial that fits), so each bone's root is known by its turn.
        var roots = new int[partial.Bones.Length];
        for (var b = 0; b < partial.Bones.Length; b++)
        {
            var parentIndex = partial.Bones[b].ParentIndex;
            var root = roots[b] = parentIndex < 0 ? b : roots[parentIndex];
            if (partial.Bones[root].Parent is not { PartialIndex: 0 } parent)
                continue;
            var posed = first != null && parent.Index < first.Length ? first[parent.Index] : capture.Final[root];
            if (root == b)
            {
                shown[b] = posed;
                rootParents[parent.Name] = posed;
            }
            else
                shown[b] = MotionMath.Compose(posed, MotionMath.Relative(target[root], target[b]));
        }
        return shown;
    }

    /// <summary>
    /// The whole pose is to go out, read from a frame the writer writes after this one. At a gesture's end (a cancel, an undo, a reset) the
    /// changed bones still waiting go: they may be the ones it took back, and the whole pose says where everything is now.
    /// </summary>
    private void AskFull(ActorFeed actor, bool end)
    {
        actor.Full = true;
        actor.End |= end;
        actor.FullFrame = captures.Frame;
        if (end)
            actor.Dirty.Clear();
    }

    private void OnModel(int objectIndex)
    {
        if (!active || remote > 0)
            return;
        if (game.Owned(objectIndex))
            Feed(objectIndex).Model = true;
        else
            strays.Add(objectIndex);
    }

    private ActorFeed Feed(int objectIndex)
    {
        if (!actors.TryGetValue(objectIndex, out var actor))
            actors[objectIndex] = actor = new ActorFeed();
        return actor;
    }

    /// <summary>
    /// The bones as pose payloads of at most <see cref="MaxBones"/> each; only the last carries <paramref name="end"/>, every other <c>more</c>
    /// (the rate limit can spread them over ticks: the receiver loads them together).
    /// </summary>
    private static void Split(List<TogetherPayload> due, Guid id, IReadOnlyDictionary<string, MotionTransform> bones, bool full, bool end)
    {
        var chunks = bones.OrderBy(bone => bone.Key, StringComparer.Ordinal).Chunk(MaxBones).ToArray();
        if (chunks.Length == 0)
        {
            due.Add(new PosePayload(id, full, new Dictionary<string, MotionTransform>(), end));
            return;
        }
        for (var i = 0; i < chunks.Length; i++)
            due.Add(new PosePayload(id, full, chunks[i].ToDictionary(StringComparer.Ordinal), end && i == chunks.Length - 1, i < chunks.Length - 1));
    }

    /// <summary>The edits as offsets payloads of at most <see cref="MaxBones"/> each, the last marked end (one, empty, for none).</summary>
    private static void SplitOffsets(List<TogetherPayload> due, Guid id, IReadOnlyDictionary<string, BoneOffset> bones)
    {
        var chunks = bones.OrderBy(bone => bone.Key, StringComparer.Ordinal).Chunk(MaxBones).ToArray();
        if (chunks.Length == 0)
        {
            due.Add(new OffsetsPayload(id, new Dictionary<string, BoneOffset>(), true));
            return;
        }
        for (var i = 0; i < chunks.Length; i++)
            due.Add(new OffsetsPayload(id, chunks[i].ToDictionary(StringComparer.Ordinal), i == chunks.Length - 1));
    }

    public void Dispose()
    {
        gestures.Changed -= OnGesture;
        transforms.Changed -= OnModel;
    }
}
