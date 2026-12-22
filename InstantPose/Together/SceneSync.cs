using System.Text.Json;
using System.Text.Json.Nodes;

namespace InstantPose.Together;

/// <summary>
/// The scene objects GPose Together syncs one by one (gpose-together-map section 3.10): Instant Pose's lights, props and camera list entries, and
/// each member's own spawned actors (G4b, <see cref="RemoteActors"/>).
/// </summary>
internal enum SceneKind
{
    Light,
    Prop,
    Camera,
    Actor,
}

/// <summary>The synced kinds' payload names, and the controller's whole-state kinds.</summary>
internal static class SceneKinds
{
    /// <summary>The controller's whole-state kinds (<c>env</c>, <c>fog</c>, <c>void</c>, <c>studio</c>, <c>stage</c>, <c>fxlights</c>), applied in this order.</summary>
    public static readonly string[] States = ["env", "fog", "void", "studio", "stage", "fxlights"];

    public static string Name(SceneKind kind) => kind switch
    {
        SceneKind.Light => "light",
        SceneKind.Prop => "prop",
        SceneKind.Actor => "actor",
        _ => "camera",
    };

    public static SceneKind? Of(string name) => name switch
    {
        "light" => SceneKind.Light,
        "prop" => SceneKind.Prop,
        "camera" => SceneKind.Camera,
        "actor" => SceneKind.Actor,
        _ => null,
    };
}

/// <summary>
/// The scene objects as the game holds them, for GPose Together (<c>SceneObjects</c> over the lists, or a test's): each object by its kind and
/// its list's id, its record as the scene codecs write it, made, changed and deleted through the same calls a scene load makes. Framework thread only.
/// </summary>
internal interface ISceneGame
{
    /// <summary>Whether GPose is on: out of it the lists are empty (GPose's end took everything down), which is no delete.</summary>
    bool InGPose { get; }

    /// <summary>Whether nothing may be read or applied now (a scene load runs, your character isn't there yet): changes wait.</summary>
    bool Busy { get; }

    /// <summary>The synced objects there are now, by kind and list id: never a studio set's or a stage's light, never the default camera.</summary>
    IEnumerable<(SceneKind Kind, int Local)> Objects { get; }

    /// <summary>The object's record JSON now (a bone link's actor by its sync id), or null when it can't be read or written.</summary>
    JsonObject? Read(SceneKind kind, int local);

    /// <summary>
    /// The record put on the object (<paramref name="local"/>), or on a new one when it is null or gone; <paramref name="made"/> is the object's
    /// id after (a new one when it had to be made again). Deferred while the game can't take it yet.
    /// </summary>
    ApplyResult Apply(SceneKind kind, int? local, JsonObject record, out int made);

    /// <summary>
    /// <see cref="Apply(SceneKind, int?, JsonObject, out int)"/> with the object's sync id and owner, which an actor made here is bound to (its
    /// pose and model payloads carry the id); the other kinds don't need them.
    /// </summary>
    ApplyResult Apply(SceneKind kind, Guid id, int owner, int? local, JsonObject record, out int made) => Apply(kind, local, record, out made);

    /// <summary>
    /// The sync id an object of yours already goes by (an actor: its <see cref="SyncIds.IdOf"/>, which its pose and model payloads carry); null
    /// for the kinds that take a new one.
    /// </summary>
    Guid? Id(SceneKind kind, int local) => null;

    /// <summary>Deletes the object; deferred while it can't go yet (the camera you look through), failed when the list refuses.</summary>
    ApplyResult Delete(SceneKind kind, int local);

    /// <summary>
    /// Whether the object is the view now (the camera you look through): another player's change or delete of it waits until you switch away,
    /// and what the switch saves into it then is no change of yours.
    /// </summary>
    bool Viewing(SceneKind kind, int local);
}

/// <summary>The controller's whole states as the game holds them (the environment, the fog, void mode, the studio set, the stage, the shader lights), by their payload kind.</summary>
internal interface ISceneStates
{
    /// <summary>The state of <paramref name="kind"/> now, or null when it can't be read.</summary>
    JsonObject? Read(string kind);

    /// <summary>Makes the game's state of <paramref name="kind"/> the given one; deferred while the game can't take it yet.</summary>
    ApplyResult Apply(string kind, JsonObject state);

    /// <summary>The lobby was left: anything held for it alone (a stage's lobby layers) goes; what was applied stays.</summary>
    void Forget();
}

/// <summary>
/// A payload to send, to one member or (null) all, and what to do once the relay has answered for its frame: the seq it stamped it with (its
/// <c>ack</c>), 0 when it refused the frame for good (too large, malformed) or it couldn't be sent, -1 when it was refused for now (rate-limited:
/// sent again by the next read).
/// </summary>
internal readonly record struct Outgoing(TogetherPayload Payload, int? To = null, Action<long>? Sent = null);

/// <summary>
/// GPose Together's scene sync (gpose-together-map section 3.10). Every light, prop and camera entry has a sync id: one of yours gets a new one the
/// first time the sync sees it, one made from another player's keeps theirs. At most every <see cref="Interval"/> each object's record is read and
/// compared with what was last sent or applied (a linked object's place left out: its bone places it, on every client its own way); one that
/// differs goes out whole, one gone goes out as a delete. Every value has the relay seq of the frame that carried it (yours from the relay's
/// <c>ack</c>), and each client holds, per object and per state, the seq of the value it shows: another player's value applies only when its seq
/// is higher, and one arriving while your own change still waits for its ack waits for that ack first, so every client ends on the value with
/// the highest seq. A change also takes the object's soft lock, given back after <see cref="LockIdle"/> with no change; another player's value
/// waits while you hold it, then the seqs decide. An applied change counts as sent: the record read back at once is the baseline, so nothing
/// echoes and a change made right after goes out. A delete is kept as a tombstone with its seq. The member who made an object owns it; anyone
/// may change or delete it; a member's objects pass to the controller when they leave. The whole states (<see cref="SceneKinds.States"/>) follow
/// a remote passed between the players: the controller (the lobby's host by default; anyone who asks gets it at once, and the host can take it
/// back, <see cref="TogetherSession"/>) alone sends them; the others apply the latest while <see cref="Follow"/> is on and keep it otherwise.
/// With Follow on the UI refuses their own changes to them (<see cref="TogetherLocks.SceneRefusal"/>); as a backstop for a path it missed, a
/// state of theirs read different from what was last applied, once no snapshot is owed, goes back to the lobby's on the next tick and is
/// never sent (<see cref="Reverted"/>). With Follow off they keep and change their own, which nobody else sees. A newcomer gets a
/// snapshot of everything, each value with its seq, from the controller in <c>snap</c> chunks; while it waits it asks the controller again
/// (<c>snapreq</c>) when the role moves and once after <see cref="SnapWait"/> with no chunk. Out of GPose nothing is read or sent: GPose's end
/// takes the game's objects down, so the table forgets their list ids and makes them again once GPose is back (the controller's states too).
/// Changes wait while the game is busy and are never dropped for it; a refused one is tried again after <see cref="RetryWait"/>, and dropped after
/// <see cref="RemoteApply.Attempts"/> refusals (an object to make again keeps being tried, said once). The table outlives a lost connection or a
/// leave: joining the same lobby again keeps every object's sync id and seq, the snapshot settles them by seq (deletes included), and only
/// objects the lobby doesn't have go out; another lobby starts a fresh table. The controller's role taken with Follow off makes your own states
/// the lobby's. An actor (G4b) is one of your own spawns, its sync id the one its pose and model payloads carry (<see cref="ISceneGame.Id"/>):
/// it takes no soft lock (its gestures hold that id's lock), another player's value or delete of it is never taken, and its spawn going, GPose's
/// end too, is its delete; an id it goes by anew (its slot reused, the ids renewed by a rejoin) deletes the old entry and sends it as a new one.
/// Another member's actor made here is bound to the game's handle for it, which the game keeps through GPose's end and makes again itself
/// (<see cref="RemoteActors"/>), so it never reads as gone; leaving the lobby forgets them. A lost connection (<see cref="Leave"/> holding) keeps
/// them, each to be confirmed once back: by the snapshot naming it or a change from its maker, within <see cref="ConfirmGrace"/> of the snapshot
/// settling (of the join when none is owed, at most <see cref="SnapshotLimit"/> after it while one is), else it goes here as on a leave. A
/// snapshot naming you (<see cref="Start"/>'s character) as the maker of an actor that isn't one of yours brings a spawn of yours from before a
/// reload: never made here, its delete sent, so it goes on every client (<see cref="Swept"/>). What the others send is bounded: at most
/// <see cref="MaxTheirs"/> objects of a kind made from it, <see cref="MaxTombstones"/> deletes remembered, and a snapshot read only while one is
/// owed, one at a time. Framework thread only. No game access: the offline tests compile this file.
/// </summary>
internal sealed class SceneSync(ISceneGame game, ISceneStates states, Func<long>? clockMilliseconds = null, Action<string>? log = null)
{
    /// <summary>The shortest time between two reads of the scene: 10 a second.</summary>
    public const long Interval = 100;

    /// <summary>How long without a change before an object's lock is given back, in milliseconds.</summary>
    public const long LockIdle = 1000;

    /// <summary>The most bytes one <c>snap</c> payload holds before it is sealed: its frame stays well under the relay's 64 KB after base64.</summary>
    public const int MaxSnapBytes = 40_000;

    /// <summary>How long after the game refused an apply it is tried again, per object or state, in milliseconds.</summary>
    public const long RetryWait = 1000;

    /// <summary>How long a newcomer waits with no snapshot chunk before it asks the controller again, once.</summary>
    public const long SnapWait = 5000;

    /// <summary>How soon after a snapshot sent to a member another request of theirs is ignored.</summary>
    public const long SnapAgain = 1000;

    /// <summary>
    /// How long other members' spawns held over a lost connection wait to be confirmed after the snapshot settled, and the longest they wait for
    /// a snapshot that doesn't come, in milliseconds.
    /// </summary>
    public const long ConfirmGrace = 10_000, SnapshotLimit = 30_000;

    /// <summary>
    /// The most objects of one kind made here from the other players' values, well past any real scene, so nobody can fill everyone's game with
    /// lights. Yours don't count.
    /// </summary>
    public const int MaxTheirs = 200;

    /// <summary>The most deletes remembered: past them the oldest are forgotten.</summary>
    public const int MaxTombstones = 1000;

    private readonly Func<long> clock = clockMilliseconds ?? (() => Environment.TickCount64);
    private readonly Dictionary<Guid, Entry> entries = [];
    private readonly Dictionary<string, State> stateTable = SceneKinds.States.ToDictionary(kind => kind, _ => new State(), StringComparer.Ordinal);
    // The snapshot being read: its id, its chunks so far, and the lowest relay seq of theirs.
    private (Guid Id, string?[] Parts, long Seq)? reading;
    private readonly Dictionary<int, long> answered = [];
    private readonly List<Outgoing> waiting = [];
    private bool snapshotDue;
    private int askedController;
    private long waitingSince;
    private bool askedAgain;
    private bool wasInGPose;
    private bool follow = true;
    private long scannedAt = long.MinValue / 2;
    private int you;
    private int controller;
    private string? thrown;
    // The kinds the others have more of than is taken (said once), and the states that couldn't be read (logged once each).
    private readonly HashSet<SceneKind> full = [];
    private readonly HashSet<string> unread = new(StringComparer.Ordinal);
    // The lobby the table belongs to, and your member id when you were last in it (the table outlives a leave, for a join of the same lobby).
    private string? lobby;
    private int lastYou;
    // Your character in the lobby (an actor record naming it is yours), and when the held actors not confirmed since go.
    private Guid? self;
    private long? confirmBy;

    private sealed class Entry(Guid id, SceneKind kind, int owner)
    {
        public readonly Guid Id = id;
        public readonly SceneKind Kind = kind;
        public int Owner = owner;

        /// <summary>The object's list id here; null while it isn't made (yet, again after GPose's end, or deleted).</summary>
        public int? Local;

        /// <summary>Deleted (here or by the lobby): a tombstone holding the delete's seq, so an older value can't bring it back.</summary>
        public bool Gone;

        /// <summary>The record held here: last sent or applied.</summary>
        public JsonObject? Record;

        /// <summary><see cref="Compare"/>'s key of the record last read, sent or read back after an apply.</summary>
        public string? Key;

        public bool Locked;
        public long ChangedAt;

        /// <summary>The relay seq of the value held here (yours once its ack came); 0 for none.</summary>
        public long HeldSeq;

        /// <summary>Your frames for it the relay hasn't answered yet.</summary>
        public int Unacked;

        /// <summary>To be made again from <see cref="Record"/>: GPose's end took it down.</summary>
        public bool Remake;

        /// <summary>Another player's value waiting: a record, or a delete, with its seq.</summary>
        public bool HasPending, PendingDelete;
        public JsonObject? Pending;
        public long PendingSeq;
        public int Refusals;

        /// <summary>When the game's last refusal allows the next try.</summary>
        public long RetryAt;

        /// <summary>The waiting value is for the camera you look through: it lands when you switch away, over what the switch saved into it.</summary>
        public bool ViewHeld;

        /// <summary>Kept from your last time in this lobby: its changes wait until the snapshot has settled it.</summary>
        public bool Kept;

        /// <summary>Your delete of it was refused for now (rate-limited): sent again.</summary>
        public bool RedoDelete;

        /// <summary>An actor of yours (your own spawn): another player's value or delete of it is never taken.</summary>
        public bool Own;

        /// <summary>Made from another player's value, whoever it names as its owner: counted against <see cref="MaxTheirs"/>.</summary>
        public bool Theirs;

        /// <summary>Another member's actor: the character of its maker (<see cref="ActorRecords.MakerOf"/>), who alone changes it, whatever their member id.</summary>
        public Guid? Maker;

        /// <summary>Another member's actor kept over a lost connection, not confirmed since (by the snapshot or its maker).</summary>
        public bool Held;

        /// <summary>Held and never confirmed: deleted here alone (nothing sent), then forgotten.</summary>
        public bool Expired;
    }

    private sealed class State
    {
        /// <summary>The lobby's latest state (the controller's: received, or yours as sent), its seq, and whether the game holds it.</summary>
        public JsonObject? Latest;
        public long HeldSeq;
        public bool Applied = true;

        /// <summary>The controller's state that came while your own still waited for its ack, and its seq.</summary>
        public JsonObject? Pending;
        public long PendingSeq;
        public int Unacked;

        /// <summary>The state last sent, or read back after an apply, as text.</summary>
        public string? Sent;
        public int Refusals;
        public long RetryAt;
    }

    /// <summary>Whether the controller's states apply here (on by default); off keeps the latest of each without applying it.</summary>
    public bool Follow
    {
        get => follow;
        set
        {
            if (value && !follow)
                foreach (var state in stateTable.Values)
                    if (state.Latest != null)
                        state.Applied = false;
            follow = value;
        }
    }

    /// <summary>The synced objects of the kind, made here or waiting to be.</summary>
    public int Count(SceneKind kind) => entries.Values.Count(entry => entry.Kind == kind && Live(entry));

    /// <summary>The sync ids of the kind's objects, and each one's owner.</summary>
    public IReadOnlyDictionary<Guid, int> Owners(SceneKind kind) =>
        entries.Values.Where(entry => entry.Kind == kind && Live(entry)).ToDictionary(entry => entry.Id, entry => entry.Owner);

    // Not deleted, or deleted with another player's value of it waiting to be made.
    private static bool Live(Entry entry) => !entry.Gone || entry is { HasPending: true, PendingDelete: false };

    /// <summary>The list id here of a synced object, or null.</summary>
    public int? LocalOf(Guid id) => entries.TryGetValue(id, out var entry) ? entry.Local : null;

    /// <summary>The sync id of the object at the list id, or null.</summary>
    public Guid? IdOf(SceneKind kind, int local) => entries.Values.FirstOrDefault(entry => entry.Kind == kind && entry.Local == local)?.Id;

    /// <summary>The kind of the object with the sync id, or null for one not in the table (an actor's pose lock names its actor, not an object here).</summary>
    public SceneKind? KindOf(Guid id) => entries.TryGetValue(id, out var entry) ? entry.Kind : null;

    /// <summary>The relay seq of the value held for the object, or null for an object not in the table.</summary>
    public long? SeqOf(Guid id) => entries.TryGetValue(id, out var entry) ? entry.HeldSeq : null;

    /// <summary>Other players' changes and states waiting to be applied (held back by a lock, an ack, or the game), and objects to make again.</summary>
    public int Pending => entries.Values.Count(entry => entry.HasPending || entry.Remake) +
                          stateTable.Values.Count(state => state.Pending != null || (!state.Applied && (Follow || you == controller)));

    /// <summary>The objects whose lock you hold.</summary>
    public int Locked => entries.Values.Count(entry => entry.Locked);

    /// <summary>The controller's latest state of the kind (applied or kept), or null.</summary>
    public JsonObject? Latest(string kind) => stateTable.GetValueOrDefault(kind)?.Latest;

    /// <summary>Changes applied and given up on since the lobby was joined.</summary>
    public int Applied { get; private set; }

    public int Failed { get; private set; }

    /// <summary>
    /// The snapshots applied since the lobby was joined, the chunks the last snapshot sent was split into, the snapshots sent, and the requests
    /// for one this client sent.
    /// </summary>
    public int Snapshots { get; private set; }

    public int SnapshotChunks { get; private set; }

    public int SnapshotsSent { get; private set; }

    public int SnapshotRequests { get; private set; }

    /// <summary>Whether this client still waits for the controller's snapshot.</summary>
    public bool AwaitingSnapshot => snapshotDue;

    /// <summary>Other members' spawns kept over a lost connection and not confirmed yet.</summary>
    public int HeldActors => entries.Values.Count(entry => entry.Held);

    /// <summary>Spawns of yours from before a reload that a snapshot brought, deleted everywhere, since the lobby was joined.</summary>
    public int Swept { get; private set; }

    /// <summary>
    /// Your own changes to the whole states put back to the lobby's since the lobby was joined (another member has control, Follow on): the
    /// backstop behind the UI's refusal. A state the game settled on its own after an apply (a stage that finished building) counts too; applying
    /// it again changes nothing then.
    /// </summary>
    public int Reverted { get; private set; }

    /// <summary>The last change given up on, or a snapshot that couldn't be read, said in words; null when none.</summary>
    public string? Problem { get; private set; }

    /// <summary>
    /// A lobby (<paramref name="lobbyId"/>) joined as member <paramref name="member"/>, <paramref name="controllerNow"/> holding the role; a snapshot
    /// comes from it when <paramref name="snapshot"/> (others were there first). The same lobby as last time keeps the table: your objects are yours
    /// under your new member id, and what was kept waits for the snapshot to settle it; another lobby starts a fresh one. <paramref name="character"/>
    /// is yours (<see cref="SyncIds.Self"/>): an actor record naming it as its maker is yours. With <paramref name="confirmLater"/> (the role held
    /// by your own connection from before a drop, which sends nothing) the spawns held over the drop wait, untimed, for <see cref="Resettle"/>.
    /// </summary>
    public void Start(int member, int controllerNow, bool snapshot, string lobbyId = "", Guid? character = null, bool confirmLater = false)
    {
        if (lobbyId != lobby)
            Clear();
        else
            foreach (var entry in entries.Values)
            {
                if (lastYou != 0 && entry.Owner == lastYou)
                    entry.Owner = member;
                entry.Kept = snapshot;
            }
        lobby = lobbyId;
        self = character;
        you = member;
        controller = askedController = controllerNow;
        snapshotDue = snapshot;
        waitingSince = clock();
        // GPose may have ended since the last look: what it took down waits to be made again, never read as deleted here.
        Watch();
        Applied = Failed = Snapshots = SnapshotChunks = SnapshotsSent = SnapshotRequests = Swept = Reverted = 0;
        Problem = null;
        full.Clear();
        // Other members' spawns held over the lost connection: confirmed by the snapshot, or they go; with no snapshot due (the role yours, or
        // alone in the lobby) this table is the lobby's, and they are confirmed now.
        if (!snapshot && !confirmLater)
            ConfirmHeld();
        confirmBy = HeldActors == 0 || confirmLater ? null : waitingSince + SnapshotLimit;
    }

    /// <summary>Every spawn held over a lost connection kept: this table is the lobby's (the role is yours, or nobody else is there).</summary>
    private void ConfirmHeld()
    {
        foreach (var entry in entries.Values.Where(entry => entry.Held))
            entry.Held = false;
        confirmBy = null;
    }

    /// <summary>
    /// The role moved off your own connection from before a drop (<see cref="Start"/>'s confirmLater): a snapshot is asked of the new controller
    /// now, for what changed in the lobby while you were away, and settles what this table kept as a join's snapshot does (the spawns held over
    /// the drop with it); when the role came to you, this table is the lobby's and everything held is confirmed.
    /// </summary>
    public void Resettle()
    {
        snapshotDue = true;
        askedController = 0;
        askedAgain = false;
        foreach (var entry in entries.Values)
            entry.Kept = true;
        confirmBy = HeldActors == 0 ? null : clock() + SnapshotLimit;
    }

    /// <summary>
    /// The lobby left (or, with <paramref name="hold"/>, the connection lost and being made again): the table stays for a join of the same lobby,
    /// your locks given back and a change the relay never answered sent again then; whatever was applied stays in the game. Left, what the game
    /// held for the lobby alone goes, other members' actors with it (their game side deletes them once you are out of the lobby); held, they stay
    /// (their game side keeps them), each to be confirmed once back, and so does what the game holds for the lobby.
    /// </summary>
    public void Leave(bool hold = false)
    {
        if (you != 0)
            lastYou = you;
        foreach (var remote in entries.Values.Where(entry => entry is { Kind: SceneKind.Actor, Own: false, Expired: false }).ToArray())
        {
            // A delete's tombstone is no spawn to confirm: it stays as it is.
            if (hold)
                remote.Held = !remote.Gone || remote.Held;
            else
                entries.Remove(remote.Id);
        }
        // Left, one waiting to be deleted here goes now with the rest (its game side deletes it).
        if (!hold)
            foreach (var expired in entries.Values.Where(entry => entry.Expired).ToArray())
                entries.Remove(expired.Id);
        foreach (var entry in entries.Values)
        {
            entry.Locked = false;
            if (entry.Unacked == 0)
                continue;
            entry.Unacked = 0;
            if (entry.Gone)
                entry.RedoDelete = true;
            else
                entry.Key = null;
        }
        foreach (var state in stateTable.Values)
        {
            if (state.Unacked > 0)
                state.Sent = null;
            state.Unacked = 0;
        }
        reading = null;
        answered.Clear();
        waiting.Clear();
        snapshotDue = askedAgain = false;
        confirmBy = null;
        scannedAt = long.MinValue / 2;
        you = controller = askedController = 0;
        if (!hold)
            states.Forget();
    }

    /// <summary>
    /// Once a tick while out of the lobby (left, or the connection being made again): GPose's end is still seen (the objects it took down wait to be
    /// made again, your actors' deletes wait to go), so nothing kept is taken for deleted once back.
    /// </summary>
    public void Away() => Watch();

    /// <summary>A fresh table (another lobby): every object's sync id and seq forgotten, whatever was applied stays in the game.</summary>
    public void Clear()
    {
        lobby = null;
        lastYou = 0;
        entries.Clear();
        reading = null;
        answered.Clear();
        waiting.Clear();
        foreach (var state in stateTable.Values)
        {
            state.Latest = state.Pending = null;
            state.HeldSeq = state.PendingSeq = 0;
            state.Unacked = state.Refusals = 0;
            state.Applied = true;
            state.Sent = null;
        }
        snapshotDue = askedAgain = false;
        scannedAt = long.MinValue / 2;
        you = controller = askedController = 0;
        Applied = Failed = Snapshots = SnapshotChunks = SnapshotsSent = SnapshotRequests = Reverted = 0;
        Problem = null;
        states.Forget();
    }

    /// <summary>
    /// The payloads due now: locks given back, a snapshot request while one is owed, then, at most every <see cref="Interval"/> while the game is
    /// ready, each object's change or delete and, as the controller, each state that changed. Without the role, following, a state of yours that
    /// changed since it was applied is put back to the lobby's on the next <see cref="Tick"/> instead (<see cref="Reverted"/>), except while the
    /// role is on your own connection from before a drop (<paramref name="yoursFromBefore"/>: nobody else has control, so nothing is refused).
    /// </summary>
    public List<Outgoing> Take(int controllerNow, bool yoursFromBefore = false)
    {
        Role(controllerNow);
        Watch();
        var due = new List<Outgoing>(waiting);
        waiting.Clear();
        var now = clock();
        foreach (var entry in entries.Values)
            if (entry.Locked && now - entry.ChangedAt >= LockIdle)
                Release(entry, due);
        AskSnapshot(now, due);
        if (!game.InGPose || game.Busy || now - scannedAt < Interval)
            return due;
        scannedAt = now;
        var bound = entries.Values.Where(entry => entry.Local != null).ToDictionary(entry => (entry.Kind, entry.Local!.Value));
        var seen = new HashSet<Guid>();
        foreach (var (kind, local) in game.Objects.ToArray())
        {
            bound.TryGetValue((kind, local), out var entry);
            var actorId = kind == SceneKind.Actor ? game.Id(kind, local) : null;
            // An actor of yours that goes by another id now (its slot reused, the ids renewed by a rejoin): the old one deleted, this one new.
            if (entry is { Own: true } && actorId != entry.Id)
            {
                Retire(entry, due);
                entry = null;
            }
            // Another member's actor the table doesn't hold (any more): never yours to send.
            if (entry == null && kind == SceneKind.Actor && actorId == null)
                continue;
            if (entry != null)
            {
                seen.Add(entry.Id);
                // The view's waiting value lands when you switch away; one kept from your last time here waits for the snapshot.
                if (entry.ViewHeld || (entry.Kept && snapshotDue))
                    continue;
            }
            if (game.Read(kind, local) is not { } record)
                continue;
            var key = Compare(record);
            if (entry == null)
            {
                entry = new Entry(actorId ?? Guid.NewGuid(), kind, you) { Local = local, Own = kind == SceneKind.Actor };
                entries[entry.Id] = entry;
                seen.Add(entry.Id);
                Changed(entry, record, key, now, due);
            }
            else if (key != entry.Key)
                Changed(entry, record, key, now, due);
        }
        // Gone from its list while the game is ready: deleted here (GPose's end is no delete: the game isn't ready then).
        foreach (var entry in entries.Values.Where(entry => entry.Local != null && !seen.Contains(entry.Id)).ToArray())
        {
            // Another member's actor the game no longer holds is no delete of yours: made again from its record.
            if (entry is { Kind: SceneKind.Actor, Own: false })
            {
                entry.Local = null;
                entry.Remake = entry.Record != null;
                continue;
            }
            Retire(entry, due);
        }
        foreach (var entry in entries.Values.Where(entry => entry is { RedoDelete: true, Gone: true, Local: null }).ToArray())
            Deleted(entry, due);
        if (you != controller)
        {
            // The remote's backstop: another member has control, so a state of yours that changed since it was applied (a path the UI's refusal
            // missed) is the lobby's again on the next tick, never sent. Not while the snapshot is owed (it settles the states first), nor while
            // the role is on your own connection from before a drop (nobody else has control).
            if (Follow && !snapshotDue && !yoursFromBefore)
                foreach (var (kind, state) in stateTable)
                    if (state is { Applied: true, Latest: not null } && ReadState(kind) is { } own && own.Text != state.Sent)
                    {
                        state.Applied = false;
                        Reverted++;
                    }
            return due;
        }
        foreach (var (kind, state) in stateTable)
        {
            // A state still to be applied (back in GPose) isn't read: what the game holds then is no change.
            if (!state.Applied || ReadState(kind) is not var (read, text) || text == state.Sent)
                continue;
            state.Sent = text;
            state.Latest = read;
            state.Unacked++;
            due.Add(new Outgoing(new StatePayload(kind, read), Sent: seq => Acked(state, seq)));
        }
        return due;
    }

    /// <summary>
    /// Applies what waits, once the game is ready: each object's newer value in turn (one you changed since the last read goes out first instead),
    /// an object to make again, then the states (the controller's latest, while followed).
    /// </summary>
    public void Tick(int controllerNow)
    {
        Role(controllerNow);
        Watch();
        var now = clock();
        foreach (var state in stateTable.Values)
            if (state is { Pending: { } pending, Unacked: 0 })
            {
                if (state.PendingSeq > state.HeldSeq)
                    Hold(state, pending, state.PendingSeq);
                state.Pending = null;
            }
        Unhold(now);
        if (!game.InGPose || game.Busy)
            return;
        foreach (var entry in entries.Values.Where(entry => entry.HasPending || entry.Remake).ToArray())
        {
            if (now < entry.RetryAt)
                continue;
            if (entry.HasPending && (entry.Locked || entry.Unacked > 0))
                continue;
            if (entry.HasPending && entry.PendingSeq <= entry.HeldSeq)
            {
                DropPending(entry);
                if (!entry.Remake)
                    continue;
            }
            // The camera you look through: its waiting value lands once you switch away, over what the switch saves into it.
            if (entry is { HasPending: true, Local: { } viewed } && game.Viewing(entry.Kind, viewed))
            {
                entry.ViewHeld = true;
                continue;
            }
            // Your change since the last read is newer than anything waiting: it goes out, and the seqs decide once its ack is here.
            if (entry is { ViewHeld: false, Local: { } shown, Gone: false } && !(entry.Kept && snapshotDue) && game.Read(entry.Kind, shown) is { } read &&
                Compare(read) is var key && key != entry.Key)
            {
                Changed(entry, read, key, now, waiting);
                continue;
            }
            if (entry is { HasPending: true, PendingDelete: true })
                ApplyDelete(entry);
            else
                ApplyRecord(entry);
        }
        if (!Follow && you != controller)
            return;
        foreach (var kind in SceneKinds.States)
        {
            var state = stateTable[kind];
            if (state.Applied || state.Latest is not { } latest || now < state.RetryAt)
                continue;
            var result = Run(() => states.Apply(kind, latest));
            if (result == ApplyResult.Deferred)
                continue;
            if (result == ApplyResult.Applied)
            {
                state.Applied = true;
                state.Sent = ReadState(kind)?.Text;
                state.Refusals = 0;
                Applied++;
                continue;
            }
            // Tried again a second later, not every frame (a studio set placed again clears the one before it).
            state.RetryAt = now + RetryWait;
            if (++state.Refusals < RemoteApply.Attempts)
                continue;
            state.Applied = true;
            state.Refusals = 0;
            // Without the role, what the game holds after the last refusal is the backstop's baseline: it isn't put back (and refused) for ever.
            if (you != controller)
                state.Sent = ReadState(kind)?.Text;
            GiveUp($"The controller's {kind}", kind);
        }
    }

    /// <summary>
    /// Another player's value or delete of an object, stamped by the relay with its sender and seq; <paramref name="fromCharacter"/> is the
    /// character the sender's hello names (null when it is in conflict).
    /// </summary>
    public void Receive(ScenePayload payload, int from, long seq, ICollection<int> members, Guid? fromCharacter = null)
    {
        // An actor changes only on its maker's side (G4b ownership v1): the member whose hello names its maker's character, whatever their member
        // id (a maker back after a lost connection owns it again, over the controller it passed to); without a maker, its owner.
        if (payload.Object == SceneKind.Actor)
        {
            entries.TryGetValue(payload.Id, out var known);
            var maker = known != null ? known.Maker : ActorRecords.MakerOf(payload.Record)?.Character;
            if (maker != null ? fromCharacter != maker : from != (known?.Owner ?? payload.Owner))
                return;
            if (known is { Own: false } && known.Owner != from && members.Contains(from))
                known.Owner = from;
            // Held over a lost connection: its maker's word confirms it (one going here for want of it stays).
            if (known != null)
                known.Held = known.Expired = false;
        }
        // An actor of yours changes only here.
        if (entries.TryGetValue(payload.Id, out var entry) && (entry.Kind != payload.Object || entry.Own))
            return;
        var value = payload.Delete ? null : payload.Record;
        if (value != null && !Taken(entry, payload.Object))
            return;
        if (entry == null)
            // Nothing here yet: a tombstone the value lands on. An owner who has left hands it to the controller, as Adopt does.
            entries[payload.Id] = entry = new Entry(payload.Id, payload.Object, members.Contains(payload.Owner) ? payload.Owner : controller) { Gone = true, Theirs = true };
        Offer(entry, value, seq);
        if (value == null)
            ForgetOldest();
    }

    /// <summary>
    /// Whether another player's value of an object is taken: always for one that is here; one that isn't (never seen, or deleted) would be made,
    /// so only while fewer than <see cref="MaxTheirs"/> of the kind were made from theirs (<paramref name="counted"/>, or counted here), else
    /// said once.
    /// </summary>
    private bool Taken(Entry? entry, SceneKind kind, Dictionary<SceneKind, int>? counted = null)
    {
        if (entry != null && Live(entry))
            return true;
        if ((counted?.GetValueOrDefault(kind) ?? entries.Values.Count(other => other.Theirs && other.Kind == kind && Live(other))) < MaxTheirs)
        {
            // Deleted here before, by anyone: made again, it is made from theirs.
            if (entry != null)
                entry.Theirs = true;
            return true;
        }
        if (full.Add(kind))
        {
            Problem = $"The other players have more than {MaxTheirs} {SceneKinds.Name(kind)}s: the rest aren't shown here. Once there are fewer, join again to see them all.";
            log?.Invoke($"GPose Together: {Problem}");
        }
        return false;
    }

    /// <summary>The oldest deletes past <see cref="MaxTombstones"/> forgotten; one of yours still to go out or be answered stays.</summary>
    private void ForgetOldest()
    {
        var gone = entries.Values.Where(entry => !Live(entry) && entry is { HasPending: false, Unacked: 0, RedoDelete: false }).ToArray();
        foreach (var old in gone.OrderBy(entry => entry.HeldSeq).Take(gone.Length - MaxTombstones))
            entries.Remove(old.Id);
    }

    /// <summary>The controller's whole state of a kind (the session drops it from anyone else), with its seq: kept, and applied while followed.</summary>
    public void Receive(StatePayload payload, long seq)
    {
        if (stateTable.TryGetValue(payload.StateKind, out var state))
            Offer(state, payload.State, seq);
    }

    /// <summary>
    /// A chunk of the controller's snapshot; once every chunk of it is here its values are offered as one batch. Taken only while a snapshot is
    /// owed (the controller's second answer to one asked again is not), and one at a time: another's chunk drops what came of the one before.
    /// <paramref name="seq"/> is the chunk's own: the snapshot was made before the first of them went through the relay, so none of its values
    /// is newer than that one.
    /// </summary>
    public void Receive(SnapPayload payload, long seq, ICollection<int> members)
    {
        if (!snapshotDue)
            return;
        waitingSince = clock();
        if (reading is not var (id, parts, first) || id != payload.Id)
            (parts, first) = (new string?[payload.Count], seq);
        first = Math.Min(first, seq);
        reading = (payload.Id, parts, first);
        if (parts.Length != payload.Count || payload.Index >= parts.Length)
            return;
        parts[payload.Index] = payload.Data;
        if (parts.Any(part => part == null))
            return;
        reading = null;
        ApplySnapshot(string.Concat(parts), first, members);
    }

    /// <summary>A snapshot for <paramref name="member"/> (newly joined, or asking): none when one went to them within <see cref="SnapAgain"/>.</summary>
    public List<Outgoing> Answer(int member)
    {
        var now = clock();
        if (answered.TryGetValue(member, out var at) && now - at < SnapAgain)
            return [];
        answered[member] = now;
        SnapshotsSent++;
        return Snapshot(member);
    }

    /// <summary>
    /// The snapshot for a newcomer: every synced object with its owner, the newest value known here and its seq (at least 1, so anything live wins),
    /// and the lobby's latest states with theirs, as JSON cut into <c>snap</c> chunks of at most <see cref="MaxSnapBytes"/> each, to <paramref name="to"/>.
    /// </summary>
    public List<Outgoing> Snapshot(int to)
    {
        var objects = new JsonArray();
        foreach (var entry in entries.Values)
        {
            // One never confirmed after a lost connection is going here: not the lobby's to hand on.
            if (entry.Expired)
                continue;
            var newer = entry.HasPending && entry.PendingSeq > entry.HeldSeq;
            var (record, seq) = newer ? (entry.PendingDelete ? null : entry.Pending, entry.PendingSeq) : (entry.Gone ? null : entry.Record, entry.HeldSeq);
            if (record == null)
            {
                // A delete goes too, with its seq: one who still holds the object from an earlier visit (a rejoin) deletes it.
                if (seq > 0)
                    objects.Add(new JsonObject
                    {
                        ["k"] = SceneKinds.Name(entry.Kind),
                        ["id"] = entry.Id.ToString("D"),
                        ["owner"] = entry.Owner,
                        ["seq"] = seq,
                        ["del"] = true,
                    });
                continue;
            }
            objects.Add(new JsonObject
            {
                ["k"] = SceneKinds.Name(entry.Kind),
                ["id"] = entry.Id.ToString("D"),
                ["owner"] = entry.Owner,
                ["seq"] = Math.Max(1, seq),
                ["rec"] = record.DeepClone(),
            });
        }
        var held = new JsonObject();
        foreach (var (kind, state) in stateTable)
            if (state.Latest != null)
                held[kind] = new JsonObject { ["seq"] = Math.Max(1, state.HeldSeq), ["s"] = state.Latest.DeepClone() };
        var text = new JsonObject { ["objects"] = objects, ["states"] = held }.ToJsonString();
        var id = Guid.NewGuid();
        var parts = new List<string>();
        for (var at = 0; at < text.Length;)
        {
            var length = Math.Min(MaxSnapBytes, text.Length - at);
            while (true)
            {
                // Never between a surrogate pair's halves.
                if (at + length < text.Length && char.IsHighSurrogate(text[at + length - 1]))
                    length--;
                var bytes = TogetherCodec.Encode(new SnapPayload(id, 99_999, 99_999, text.Substring(at, length))).Length;
                if (bytes <= MaxSnapBytes || length <= 1)
                    break;
                length = Math.Max(1, (int)((long)length * MaxSnapBytes / bytes) - 16);
            }
            parts.Add(text.Substring(at, length));
            at += length;
        }
        SnapshotChunks = parts.Count;
        return [.. parts.Select((part, index) => new Outgoing(new SnapPayload(id, index, parts.Count, part), to))];
    }

    /// <summary>A member left or the role moved: the objects of anyone no longer in the lobby pass to the controller (once it is a member).</summary>
    public void Adopt(int controllerNow, ICollection<int> members)
    {
        Role(controllerNow);
        if (!members.Contains(controllerNow))
            return;
        foreach (var entry in entries.Values)
            if (!members.Contains(entry.Owner))
                entry.Owner = controllerNow;
    }

    /// <summary>The record's key for finding changes: its JSON, a linked light's or prop's place and turn left out (its bone places it here).</summary>
    public static string Compare(JsonObject record)
    {
        if (record["Link"] is not JsonObject)
            return record.ToJsonString();
        var copy = (JsonObject)record.DeepClone();
        copy.Remove("Position");
        copy.Remove("Rotation");
        if (copy["Transform"] is JsonObject transform)
        {
            transform.Remove("Position");
            transform.Remove("Rotation");
        }
        return copy.ToJsonString();
    }

    /// <summary>
    /// While the snapshot is owed: asked of a controller the role moved to (one that may never have had your hello's turn to send it), and once
    /// more after <see cref="SnapWait"/> with no chunk; the role come to you ends the wait (you hold the scene now).
    /// </summary>
    private void AskSnapshot(long now, List<Outgoing> due)
    {
        if (!snapshotDue || controller == 0)
            return;
        if (controller == you)
        {
            snapshotDue = false;
            foreach (var entry in entries.Values)
                entry.Kept = false;
            // This table is the lobby's now: what was held over a lost connection stays.
            ConfirmHeld();
            return;
        }
        if (controller != askedController)
        {
            // A new controller to ask: the spawns held over a lost connection wait for its answer afresh.
            if (askedController != 0 && confirmBy != null)
                confirmBy = now + SnapshotLimit;
            askedController = controller;
            waitingSince = now;
            askedAgain = false;
        }
        else if (askedAgain || now - waitingSince < SnapWait)
            return;
        else
            askedAgain = true;
        SnapshotRequests++;
        due.Add(new Outgoing(new SnapRequestPayload(), controller));
    }

    /// <summary>The snapshot settled (or none is owed any more): the spawns held over a lost connection and not confirmed by it go after <see cref="ConfirmGrace"/>.</summary>
    private void Settled(long now) => confirmBy = HeldActors == 0 ? null : now + ConfirmGrace;

    /// <summary>
    /// The held spawns past their wait are to go; each one to go deleted here alone (its game side's handle; nothing is sent, it was never
    /// yours) and forgotten, a refused delete tried again a second later.
    /// </summary>
    private void Unhold(long now)
    {
        if (confirmBy is { } by && now >= by)
        {
            confirmBy = null;
            foreach (var entry in entries.Values.Where(entry => entry.Held))
            {
                entry.Held = false;
                entry.Expired = true;
                log?.Invoke($"GPose Together: another member's spawn {entry.Id:D} wasn't confirmed after the connection came back; it goes here.");
            }
        }
        if (game.Busy)
            return;
        foreach (var entry in entries.Values.Where(entry => entry.Expired && now >= entry.RetryAt).ToArray())
        {
            if (entry.Local is { } local)
            {
                var result = Run(() => game.Delete(entry.Kind, local));
                if (result == ApplyResult.Deferred)
                    continue;
                if (result == ApplyResult.Failed)
                {
                    entry.RetryAt = now + RetryWait;
                    continue;
                }
            }
            entries.Remove(entry.Id);
        }
    }

    /// <summary>
    /// GPose ended since the last call: the game's objects went with it, so each one's list id is forgotten and it waits to be made again, its lock
    /// given back; the states wait to be applied again. An actor of yours went for good (your spawns aren't made again): its delete goes out.
    /// Another member's stays bound: its game side makes it again once GPose is back.
    /// </summary>
    private void Watch()
    {
        var inGPose = game.InGPose;
        if (wasInGPose && !inGPose)
        {
            foreach (var entry in entries.Values)
            {
                if (entry.Locked)
                    Release(entry, waiting);
                if (entry.Local == null || entry.Kind == SceneKind.Actor && !entry.Own)
                    continue;
                if (entry.Own)
                {
                    Retire(entry, waiting);
                    continue;
                }
                entry.Local = null;
                entry.Remake = entry.Record != null;
            }
            foreach (var state in stateTable.Values)
                if (state.Latest != null)
                    state.Applied = false;
        }
        wasInGPose = inGPose;
    }

    /// <summary>
    /// A change of yours goes out whole, its lock taken first (not an actor's: its id's lock is its gestures'); its seq comes with the relay's ack.
    /// </summary>
    private static void Changed(Entry entry, JsonObject record, string key, long now, List<Outgoing> due)
    {
        entry.Record = record;
        entry.Key = key;
        entry.ChangedAt = now;
        entry.Gone = false;
        if (!entry.Locked && entry.Kind != SceneKind.Actor)
        {
            entry.Locked = true;
            due.Add(new Outgoing(new LockPayload(entry.Id.ToString("D"), true)));
        }
        entry.Unacked++;
        due.Add(new Outgoing(new ScenePayload(entry.Kind, entry.Id, false, entry.Owner, record), Sent: seq => Acked(entry, seq)));
    }

    /// <summary>
    /// The relay answered for your frame: its seq is the value's. A refused one (0: too large or malformed, which sending again wouldn't mend; the
    /// session says so) only stops holding other players' values back; one refused for now (-1: rate-limited) goes out again on the next read.
    /// </summary>
    private static void Acked(Entry entry, long seq)
    {
        entry.Unacked = Math.Max(0, entry.Unacked - 1);
        if (seq > 0)
            entry.HeldSeq = Math.Max(entry.HeldSeq, seq);
        else if (seq < 0 && entry.Gone)
            entry.RedoDelete = true;
        else if (seq < 0)
            entry.Key = null;
    }

    private static void Acked(State state, long seq)
    {
        state.Unacked = Math.Max(0, state.Unacked - 1);
        if (seq > 0)
            state.HeldSeq = Math.Max(state.HeldSeq, seq);
        else if (seq < 0)
            state.Sent = null;
    }

    /// <summary>The object went here: its delete goes out, which frees its lock on every side.</summary>
    private static void Retire(Entry entry, List<Outgoing> due)
    {
        entry.Local = null;
        entry.Gone = true;
        entry.Remake = false;
        entry.Locked = false;
        Deleted(entry, due);
    }

    /// <summary>Your delete of the object goes out; its seq comes with the relay's ack.</summary>
    private static void Deleted(Entry entry, List<Outgoing> due)
    {
        entry.RedoDelete = false;
        entry.Unacked++;
        due.Add(new Outgoing(new ScenePayload(entry.Kind, entry.Id, true, entry.Owner, null), Sent: seq => Acked(entry, seq)));
    }

    /// <summary>
    /// The role as the relay says now. Taken by you with Follow off, your own scene becomes the lobby's: the controller's states kept here count as
    /// applied (they never reach your game) and your own go out on the next read.
    /// </summary>
    private void Role(int controllerNow)
    {
        if (controllerNow == controller)
            return;
        var taken = you != 0 && controllerNow == you;
        controller = controllerNow;
        if (!taken || follow)
            return;
        foreach (var state in stateTable.Values)
        {
            state.Pending = null;
            state.Applied = true;
            state.Sent = null;
        }
    }

    private static void Release(Entry entry, List<Outgoing> due)
    {
        entry.Locked = false;
        due.Add(new Outgoing(new LockPayload(entry.Id.ToString("D"), false)));
    }

    /// <summary>Another player's value (null: a delete) waits for the object, unless it is no newer than what is held or already waits.</summary>
    private static void Offer(Entry entry, JsonObject? record, long seq)
    {
        if (entry.Kind == SceneKind.Actor)
            entry.Maker ??= ActorRecords.MakerOf(record)?.Character;
        if (seq <= entry.HeldSeq || (entry.HasPending && seq <= entry.PendingSeq))
            return;
        // A delete of what isn't here has nothing to wait for: the tombstone's seq is the delete's now.
        if (record == null && entry is { Gone: true, Local: null })
        {
            entry.HeldSeq = seq;
            DropPending(entry);
            return;
        }
        entry.HasPending = true;
        entry.PendingDelete = record == null;
        entry.Pending = record;
        entry.PendingSeq = seq;
        entry.Refusals = 0;
    }

    /// <summary>The controller's state, unless no newer than what is held; while your own waits for its ack, it waits for the ack too.</summary>
    private static void Offer(State state, JsonObject value, long seq)
    {
        if (seq <= state.HeldSeq)
            return;
        if (state.Unacked > 0)
        {
            if (seq > state.PendingSeq || state.Pending == null)
                (state.Pending, state.PendingSeq) = (value, seq);
            return;
        }
        Hold(state, value, seq);
    }

    private static void Hold(State state, JsonObject value, long seq)
    {
        state.Latest = value;
        state.HeldSeq = seq;
        state.Applied = false;
        state.Refusals = 0;
    }

    private static void DropPending(Entry entry)
    {
        entry.ViewHeld = false;
        entry.HasPending = entry.PendingDelete = false;
        entry.Pending = null;
        entry.Refusals = 0;
    }

    private void ApplyDelete(Entry entry)
    {
        if (entry.Local is { } local)
        {
            var result = Run(() => game.Delete(entry.Kind, local));
            if (result == ApplyResult.Deferred)
                return;
            if (result == ApplyResult.Failed)
            {
                entry.RetryAt = clock() + RetryWait;
                // Refused: the object stays bound here (never sent again as a new one) until a try takes or the tries run out.
                if (++entry.Refusals >= RemoteApply.Attempts)
                {
                    DropPending(entry);
                    GiveUp($"A {SceneKinds.Name(entry.Kind)} deleted by another player", entry.Id.ToString("D"));
                }
                return;
            }
        }
        entry.Local = null;
        entry.Gone = true;
        entry.Remake = false;
        entry.HeldSeq = entry.PendingSeq;
        DropPending(entry);
        Applied++;
    }

    /// <summary>The waiting value (or, to make again, the record held) put on the object; the record read back at once is the baseline.</summary>
    private void ApplyRecord(Entry entry)
    {
        var remake = !entry.HasPending;
        var record = remake ? entry.Record! : entry.Pending!;
        var made = 0;
        var result = Run(() => game.Apply(entry.Kind, entry.Id, entry.Owner, entry.Gone ? null : entry.Local, record, out made));
        if (result == ApplyResult.Deferred)
            return;
        if (result == ApplyResult.Applied)
        {
            entry.Local = made;
            entry.Gone = entry.Remake = false;
            entry.Record = record;
            entry.Key = game.Read(entry.Kind, made) is { } back ? Compare(back) : Compare(record);
            if (!remake)
            {
                entry.HeldSeq = entry.PendingSeq;
                DropPending(entry);
            }
            entry.Refusals = 0;
            Applied++;
            return;
        }
        // A refusal may have changed part of the object, or taken it down to make it again: what is left is no change of yours to send, and
        // one gone is made afresh by the next try, not sent as a delete.
        if (entry.Local is { } was)
        {
            if (game.Objects.Contains((entry.Kind, was)) && game.Read(entry.Kind, was) is { } left)
                entry.Key = Compare(left);
            else
                entry.Local = null;
        }
        entry.RetryAt = clock() + RetryWait;
        if (++entry.Refusals < RemoteApply.Attempts)
            return;
        // An object to make again stays waiting, tried each second, said once; another player's value is dropped.
        if (remake)
        {
            if (entry.Refusals == RemoteApply.Attempts)
                GiveUp($"A {SceneKinds.Name(entry.Kind)} to make again", entry.Id.ToString("D"));
            return;
        }
        entry.Refusals = 0;
        DropPending(entry);
        GiveUp($"A {SceneKinds.Name(entry.Kind)} from another player", entry.Id.ToString("D"));
    }

    /// <summary>
    /// The snapshot's objects (values and deletes) and states offered as one batch, each with its seq: what is newer here already stays, your own
    /// objects too. What was kept from your last time in the lobby is settled: the lobby's newer value replaces what you changed meanwhile, and one
    /// the lobby doesn't have goes out again under its id. An entry that can't be read is skipped; one whose seq is past <paramref name="newest"/>
    /// counts as that one.
    /// </summary>
    private void ApplySnapshot(string text, long newest, ICollection<int> members)
    {
        JsonArray? objects;
        JsonObject? held;
        try
        {
            var root = JsonNode.Parse(text);
            objects = root?["objects"] as JsonArray;
            held = root?["states"] as JsonObject;
        }
        catch (Exception error) when (TogetherCodec.Unreadable(error))
        {
            objects = null;
            held = null;
        }
        if (objects == null || held == null)
        {
            Problem = "The lobby's scene couldn't be read: its snapshot is damaged.";
            return;
        }
        var mentioned = new HashSet<Guid>();
        // Counted once and kept up: a count for each object would hold the game up for seconds on the longest snapshot.
        var theirs = entries.Values.Where(entry => entry.Theirs && Live(entry)).CountBy(entry => entry.Kind).ToDictionary();
        foreach (var item in objects.OfType<JsonObject>())
        {
            if (SnapObject(item, newest) is not var (kind, id, owner, seq, record))
                continue;
            var deleted = record == null;
            // A spawn of yours the lobby still holds though this client doesn't (its id lost with a reload): deleted everywhere, never made here.
            if (kind == SceneKind.Actor && !deleted && self is { } mine && ActorRecords.MakerOf(record)?.Character == mine &&
                !(entries.TryGetValue(id, out var known) && (known.Own || known.Kind != kind)))
            {
                Sweep(id, owner, seq, members);
                mentioned.Add(id);
                continue;
            }
            if (entries.TryGetValue(id, out var entry) && entry.Kind != kind)
                continue;
            if (entry is { Own: true })
            {
                // An actor of yours: the lobby's value of it is never taken (an id renewed since deletes it on the next read).
                mentioned.Add(id);
                continue;
            }
            if (!deleted && !Taken(entry, kind, theirs))
                continue;
            if (entry == null)
                // A delete of an object never seen here is a tombstone at its seq: an older value of it can't bring it back.
                entries[id] = entry = new Entry(id, kind, members.Contains(owner) ? owner : controller) { Gone = true, Theirs = true };
            else if (members.Contains(owner))
                entry.Owner = owner;
            mentioned.Add(id);
            // Another member's spawn held over a lost connection: the lobby still has it (a delete of it goes as any delete).
            entry.Held = entry.Expired = false;
            var before = Live(entry);
            Offer(entry, record, seq);
            if (entry.Theirs && Live(entry) != before)
                theirs[kind] = theirs.GetValueOrDefault(kind) + (before ? -1 : 1);
        }
        foreach (var entry in entries.Values.Where(entry => entry.Kept))
        {
            entry.Kept = false;
            // Another member's spawn the snapshot didn't name is never yours to send: it waits for its maker, or goes (Settled).
            if (entry is { Kind: SceneKind.Actor, Own: false })
                continue;
            if (!mentioned.Contains(entry.Id))
            {
                if (entry is { Gone: false, Local: not null })
                    entry.Key = null;
            }
            else if (entry is { HasPending: true, Local: { } shown } && game.Read(entry.Kind, shown) is { } now)
                entry.Key = Compare(now);
        }
        foreach (var kind in SceneKinds.States)
            if (SnapState(held, kind, newest) is var (state, seq))
                Offer(stateTable[kind], state, seq);
        ForgetOldest();
        snapshotDue = false;
        Snapshots++;
        Settled(clock());
    }

    /// <summary>An object of a snapshot (no record: deleted), its seq at most <paramref name="newest"/>; null for one that can't be read.</summary>
    private static (SceneKind Kind, Guid Id, int Owner, long Seq, JsonObject? Record)? SnapObject(JsonObject item, long newest)
    {
        try
        {
            if (item["k"]?.GetValueKind() != JsonValueKind.String || SceneKinds.Of(item["k"]!.GetValue<string>()) is not { } kind ||
                item["id"]?.GetValueKind() != JsonValueKind.String || !Guid.TryParse(item["id"]!.GetValue<string>(), out var id) || Seq(item) is not { } seq)
                return null;
            JsonObject? record = null;
            if (item["del"]?.GetValueKind() != JsonValueKind.True &&
                (item["rec"] is not JsonObject given || (record = TogetherCodec.Own(given)) == null || !TogetherCodec.Valid(kind, record)))
                return null;
            var owner = item["owner"]?.GetValueKind() == JsonValueKind.Number && item["owner"]!.GetValue<double>() is var number && number == (int)number ? (int)number : 0;
            return (kind, id, owner, Math.Min(seq, newest), record);
        }
        catch (Exception error) when (TogetherCodec.Unreadable(error))
        {
            return null;
        }
    }

    /// <summary>A snapshot's state of the kind, its seq at most <paramref name="newest"/>; null when it holds none, or one that can't be read.</summary>
    private static (JsonObject State, long Seq)? SnapState(JsonObject held, string kind, long newest)
    {
        try
        {
            return held[kind] is JsonObject entry && entry["s"] is JsonObject given && TogetherCodec.Own(given) is { } state && TogetherCodec.ValidState(kind, state) &&
                   Seq(entry) is { } seq
                ? (state, Math.Min(seq, newest))
                : null;
        }
        catch (Exception error) when (TogetherCodec.Unreadable(error))
        {
            return null;
        }
    }

    /// <summary>
    /// A spawn of yours from before a reload, named by the snapshot (its maker your character, its id none of yours here): its delete goes out,
    /// which every client takes from you as its maker, and it is kept here as a tombstone, never made.
    /// </summary>
    private void Sweep(Guid id, int owner, long seq, ICollection<int> members)
    {
        if (!entries.TryGetValue(id, out var entry))
            entries[id] = entry = new Entry(id, SceneKind.Actor, members.Contains(owner) ? owner : controller);
        if (entry.Local is { } local)
            Run(() => game.Delete(SceneKind.Actor, local));
        entry.Local = null;
        entry.Gone = true;
        entry.Remake = entry.Held = entry.Expired = entry.Kept = false;
        entry.Maker = self;
        entry.HeldSeq = Math.Max(entry.HeldSeq, seq);
        DropPending(entry);
        Swept++;
        Deleted(entry, waiting);
        log?.Invoke($"GPose Together: a spawn of yours from an earlier session ({id:D}) was still in the lobby; it is deleted everywhere.");
    }

    private static long? Seq(JsonObject item) =>
        item["seq"]?.GetValueKind() == JsonValueKind.Number && item["seq"]!.GetValue<double>() is var number && number >= 1 && number == Math.Floor(number) ? (long)number : null;

    /// <summary>
    /// The game's state of the kind and its JSON text, or null when it can't be read, or can't be written (a number JSON can't hold): logged once,
    /// so one such state can't take the tick's other payloads with it.
    /// </summary>
    private (JsonObject State, string Text)? ReadState(string kind)
    {
        try
        {
            return states.Read(kind) is { } state ? (state, state.ToJsonString()) : null;
        }
        catch (Exception error)
        {
            if (unread.Add(kind))
                log?.Invoke($"GPose Together: the {kind} here couldn't be read, so it isn't synced: {error.Message}");
            return null;
        }
    }

    // A game call that throws counts as a refusal: it can't hold the tick up for ever.
    private ApplyResult Run(Func<ApplyResult> apply)
    {
        try
        {
            return apply();
        }
        catch (Exception error)
        {
            thrown = error.Message;
            return ApplyResult.Failed;
        }
    }

    private void GiveUp(string what, string which)
    {
        Failed++;
        Problem = $"{what} couldn't be applied {RemoteApply.Attempts} times and was dropped.";
        log?.Invoke($"GPose Together: {Problem} ({which}{(thrown is { } message ? $", last error: {message}" : "")})");
        thrown = null;
    }
}
