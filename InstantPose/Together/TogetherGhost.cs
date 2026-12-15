using System.Numerics;
using InstantPose.Posing;

namespace InstantPose.Together;

/// <summary>
/// A made-up lobby member for testing stand-ins on one client (gpose-together-map section 3.11): it joins a lobby on a <see cref="LoopbackRelay"/>
/// (never the network), says a hello naming a character (a nearby stranger's name and home world, so the stand-in clones them), and sends a pose
/// and a model transform as that member would, until it leaves. What it is sent is read and dropped. No game access: the offline tests compile
/// this file.
/// </summary>
internal sealed class TogetherGhost : IDisposable
{
    /// <summary>The most bones one pose payload carries, as the change feed splits a whole pose.</summary>
    public const int BonesPerPayload = 100;

    private readonly ITransport transport;
    private readonly PayloadCrypto crypto;

    /// <summary>Joins the lobby of <paramref name="code"/> through <paramref name="transport"/> and says <paramref name="hello"/> to everyone there.</summary>
    public TogetherGhost(ITransport transport, byte[] code, HelloPayload hello)
    {
        this.transport = transport;
        crypto = new PayloadCrypto(LobbyCode.Keys(code).PayloadKey);
        Hello = hello;
        transport.Connect();
        Send(hello);
    }

    public HelloPayload Hello { get; }

    /// <summary>The sync id of the character the ghost claims.</summary>
    public Guid Character => SyncIds.CharacterId(Hello.Name, Hello.World);

    public bool Joined => transport.IsOpen;

    /// <summary>The pose file's bones sent as the ghost's character's whole pose, in payloads of at most <see cref="BonesPerPayload"/>, the last marked end. How many bones.</summary>
    public int Pose(PoseFile pose)
    {
        var chunks = Bones(pose).Chunk(BonesPerPayload).ToArray();
        for (var i = 0; i < chunks.Length; i++)
            Send(new PosePayload(Character, true, chunks[i].ToDictionary(StringComparer.Ordinal), i == chunks.Length - 1));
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

    /// <summary>The ghost's character's model transform: <paramref name="position"/> in the world, turned <paramref name="yawDegrees"/> about the up axis, scale 1.</summary>
    public void Model(Vector3 position, float yawDegrees) =>
        Send(new ModelPayload(Character, new ActorTransform(position, Quaternion.CreateFromAxisAngle(Vector3.UnitY, yawDegrees * MathF.PI / 180), Vector3.One)));

    /// <summary>Reads and drops what the relay sent it; once a tick.</summary>
    public void Pump() => transport.Pump();

    public void Leave() => transport.Close();

    public void Dispose()
    {
        transport.Dispose();
        crypto.Dispose();
    }

    private void Send(TogetherPayload payload) => transport.SendData(crypto.Seal(TogetherCodec.Encode(payload)));
}
