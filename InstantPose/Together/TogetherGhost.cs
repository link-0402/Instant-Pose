using System.Numerics;
using System.Text.Json.Nodes;
using InstantPose.Posing;

namespace InstantPose.Together;

/// <summary>
/// A made-up lobby member for testing stand-ins on one client (gpose-together-map section 3.11): it joins a lobby on a <see cref="LoopbackRelay"/>
/// (never the network), says a hello naming a character (a nearby stranger's name and home world, so the stand-in clones them), and sends a pose
/// and a model transform as that member would, until it leaves; it can also make spawns of its own (G4b: an <c>actor</c> record under a new id,
/// its maker the member id the relay's welcome gave it) and pose them, and hold soft locks, sent again every <see cref="TogetherSession.LockBeat"/>
/// unless told not to (G5a). It answers each newcomer with its hello, as a session does; holding the controller role (the one who made the lobby
/// dropped), it gives it to the newcomer and sends its spawns' records again, since it never sends a snapshot, and grants a request for it at once,
/// as a session does. What it is sent is otherwise read and dropped. No game access: the offline tests compile this file.
/// </summary>
internal sealed class TogetherGhost : IDisposable
{
    /// <summary>The most bones one pose payload carries, as the change feed splits a whole pose.</summary>
    public const int BonesPerPayload = 100;

    private readonly ITransport transport;
    private readonly PayloadCrypto crypto;
    private readonly Func<long> clock;
    private readonly Dictionary<Guid, JsonObject> actors = [];
    // Each lock held, and whether it is sent again every beat.
    private readonly Dictionary<string, bool> locks = new(StringComparer.Ordinal);
    private long beatAt;
    private int controller;
    // The playback last sent, its version and its play count (together-animation-sync-plan).
    private (ushort Body, ushort Overlay) anim;
    private long animVersion;
    private int animPlays;

    /// <summary>
    /// Joins the lobby of <paramref name="code"/> through <paramref name="transport"/> and says <paramref name="hello"/> to everyone there;
    /// <paramref name="actors"/> are spawns it made before (a ghost back under a new member id), by id with their records.
    /// </summary>
    public TogetherGhost(ITransport transport, byte[] code, HelloPayload hello, Func<long>? clockMilliseconds = null,
        IReadOnlyDictionary<Guid, JsonObject>? actors = null)
    {
        this.transport = transport;
        crypto = new PayloadCrypto(LobbyCode.Keys(code).PayloadKey);
        clock = clockMilliseconds ?? (() => Environment.TickCount64);
        beatAt = clock();
        Hello = hello;
        foreach (var (id, record) in actors ?? new Dictionary<Guid, JsonObject>())
            this.actors[id] = record;
        transport.Received += OnFrame;
        transport.Connect();
        Send(hello);
    }

    public HelloPayload Hello { get; }

    /// <summary>The sync id of the character the ghost claims.</summary>
    public Guid Character => SyncIds.CharacterId(Hello.Name, Hello.World);

    public bool Joined => transport.IsOpen;

    /// <summary>The ghost's member id, from the relay's welcome; 0 before it came.</summary>
    public int Member { get; private set; }

    /// <summary>The spawns the ghost made and hasn't deleted, by id.</summary>
    public IReadOnlyCollection<Guid> Actors => actors.Keys;

    /// <summary>The spawns the ghost made and hasn't deleted, with the records last sent.</summary>
    public IReadOnlyDictionary<Guid, JsonObject> Records => actors;

    /// <summary>The locks the ghost holds, each with whether it is sent again every beat.</summary>
    public IReadOnlyDictionary<string, bool> Locks => locks;

    /// <summary>
    /// The pose file's bones sent as the whole pose of the ghost's character, or of its spawn <paramref name="actor"/>, in payloads of at most
    /// <see cref="BonesPerPayload"/>, the last marked end. How many bones.
    /// </summary>
    public int Pose(PoseFile pose, Guid? actor = null)
    {
        var chunks = Bones(pose).Chunk(BonesPerPayload).ToArray();
        for (var i = 0; i < chunks.Length; i++)
            Send(new PosePayload(actor ?? Character, true, chunks[i].ToDictionary(StringComparer.Ordinal), i == chunks.Length - 1, i < chunks.Length - 1));
        return chunks.Sum(chunk => chunk.Length);
    }

    /// <summary>A pose file's bones by <see cref="TogetherCodec.BoneKey"/>: each slot's under partial 0, which the receiving side doesn't read.</summary>
    public static Dictionary<string, MotionTransform> Bones(PoseFile pose)
    {
        var bones = new Dictionary<string, MotionTransform>(StringComparer.Ordinal);
        foreach (var slot in Enum.GetValues<SkeletonSlot>())
            foreach (var (bone, value) in pose.SlotBones(slot))
                bones[TogetherCodec.BoneKey(slot, 0, bone)] = value;
        return bones;
    }

    /// <summary>
    /// The model transform of the ghost's character, or of its spawn <paramref name="actor"/>: <paramref name="position"/> in the world, turned
    /// <paramref name="yawDegrees"/> about the up axis, scale 1.
    /// </summary>
    public void Model(Vector3 position, float yawDegrees, Guid? actor = null) =>
        Send(new ModelPayload(actor ?? Character, new ActorTransform(position, Quaternion.CreateFromAxisAngle(Vector3.UnitY, yawDegrees * MathF.PI / 180), Vector3.One)));

    /// <summary>
    /// A spawn of the ghost's: its <c>actor</c> record (<see cref="ActorRecords"/>) sent under <paramref name="id"/>, its maker the ghost's character,
    /// a new one when null (made), else the one it made (changed). The id.
    /// </summary>
    public Guid Actor(JsonObject record, Guid? id = null)
    {
        var actor = id ?? Guid.NewGuid();
        actors[actor] = ActorRecords.WithMaker(record, new ActorMaker(Hello.Name, Hello.World));
        Send(new ScenePayload(SceneKind.Actor, actor, false, Member, actors[actor]));
        return actor;
    }

    /// <summary>
    /// What the ghost's Animation window plays on its character, or its spawn <paramref name="actor"/>: the timelines (both 0: stopped), the
    /// speed, the pause, and the clips' time in seconds now. Other clips, or <paramref name="restart"/>, count as a new play. Its time stamp is
    /// left to the relay's own (0). The play count sent.
    /// </summary>
    public int Anim(ushort body, ushort overlay, float speed, bool paused, float time, bool restart, Guid? actor = null)
    {
        if (restart || (body, overlay) != anim && (body != 0 || overlay != 0))
            animPlays++;
        anim = (body, overlay);
        animVersion = Math.Max(animVersion + 1, clock());
        Send(new AnimPayload(actor ?? Character, animVersion, body, overlay, speed, paused, animPlays, time, time, 0));
        return animPlays;
    }

    /// <summary>The ghost's spawn deleted (a <c>del</c>); false for an id it didn't make.</summary>
    public bool ActorDelete(Guid id)
    {
        if (!actors.Remove(id))
            return false;
        Send(new ScenePayload(SceneKind.Actor, id, true, Member, null));
        return true;
    }

    /// <summary>
    /// The ghost takes (<paramref name="on"/>) or gives back the soft lock on <paramref name="obj"/> (an actor's sync id, or <c>env</c>); a lock
    /// it holds is sent again every beat unless <paramref name="heartbeat"/> is false (a holder gone silent).
    /// </summary>
    public void Lock(string obj, bool on, bool heartbeat = true)
    {
        if (on)
            locks[obj] = heartbeat;
        else
            locks.Remove(obj);
        Send(new LockPayload(obj, on));
    }

    /// <summary>Reads and drops what the relay sent it (but for its welcome's member id, newcomers, the role and requests for it), and sends its locks again when due; once a tick.</summary>
    public void Pump()
    {
        transport.Pump();
        var now = clock();
        if (now - beatAt < TogetherSession.LockBeat)
            return;
        beatAt = now;
        foreach (var (obj, beat) in locks)
            if (beat)
                Send(new LockPayload(obj, true));
    }

    public void Leave() => transport.Close();

    public void Dispose()
    {
        transport.Dispose();
        crypto.Dispose();
    }

    private void OnFrame(RelayFrame frame)
    {
        switch (frame.Kind)
        {
            case RelayFrameKind.Welcome:
                Member = frame.Id;
                controller = frame.Controller;
                break;
            case RelayFrameKind.Controller:
                controller = frame.Id;
                break;
            case RelayFrameKind.Joined:
                Send(Hello, frame.Id);
                // The role came to the ghost (the lobby's maker dropped): back to the one who joined, its spawns said again for want of a snapshot.
                if (controller == Member && Member != 0)
                {
                    transport.SendControl(ControlOp.Give, frame.Id);
                    foreach (var (id, record) in actors)
                        Send(new ScenePayload(SceneKind.Actor, id, false, Member, record));
                }
                break;
            case RelayFrameKind.ControlRequest:
                // The role is a remote: granted at once, as a session does (a repeated request's second answer the relay refuses, unread here).
                if (controller == Member && Member != 0)
                    transport.SendControl(ControlOp.Answer, frame.Id, true);
                break;
        }
    }

    private void Send(TogetherPayload payload, int? to = null) => transport.SendData(crypto.Seal(TogetherCodec.Encode(payload)), to);
}
