using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Posing;

namespace InstantPose.Together;

/// <summary>One encrypted payload (gpose-together-map section 3.9), by its kind <c>k</c>.</summary>
internal abstract record TogetherPayload
{
    public abstract string Kind { get; }
}

/// <summary>
/// <c>hello</c>: the sender's Instant Pose version, its character (name and home world id, which map players to actors) and the payload protocol.
/// A name that is blank or over <see cref="ActorNames.MaxLength"/> characters is no character's and isn't read.
/// </summary>
internal sealed record HelloPayload(string Plugin, string Name, uint World, int Protocol = TogetherCodec.Protocol) : TogetherPayload
{
    public override string Kind => "hello";
}

/// <summary>
/// <c>pose</c>: bones of the actor <paramref name="Actor"/> in absolute model space, keyed <c>slot/partial/bone</c> (<see cref="TogetherCodec.BoneKey"/>);
/// <paramref name="Full"/> when they belong to a whole pose, <paramref name="End"/> on the last payload of a gesture's end. <paramref name="More"/> on
/// every payload of a split but its last (sent as <c>more</c> only when set): a receiver loads the split's bones together, once the last is in,
/// as a part alone would leave the bones of the other parts at their old locals under parents already moved.
/// </summary>
internal sealed record PosePayload(Guid Actor, bool Full, IReadOnlyDictionary<string, MotionTransform> Bones, bool End, bool More = false) : TogetherPayload
{
    public override string Kind => "pose";
}

/// <summary><c>model</c>: where the actor stands, turns and is scaled in the world.</summary>
internal sealed record ModelPayload(Guid Actor, ActorTransform Value) : TogetherPayload
{
    public override string Kind => "model";
}

/// <summary>
/// <c>look</c>: the sender's own GPose character's look (<paramref name="Actor"/>, their character's sync id) as a <c>.chara</c> file's JSON under
/// <c>chara</c>, never any mod file; sent when it changes and to each newcomer, put on their stand-in by every other client. With no
/// <c>chara</c> (a null <paramref name="Look"/>), withdrawn: the sender left GPose, so their stand-ins go back to their source's look.
/// </summary>
internal sealed record LookPayload(Guid Actor, CharaFile? Look) : TogetherPayload
{
    public override string Kind => "look";
}

/// <summary>
/// <c>status</c>: every status effect the actor's owner added to it that the game shows, by Status sheet id (ascending, each once, at most
/// <see cref="TogetherCodec.MaxStatuses"/>); none when they were all removed.
/// </summary>
internal sealed record StatusPayload(Guid Actor, IReadOnlyList<ushort> Ids) : TogetherPayload
{
    public override string Kind => "status";
}

/// <summary><c>lock</c>: the sender began (<paramref name="On"/>) or ended a gesture on <paramref name="Object"/> (a sync id, or <c>env</c>).</summary>
internal sealed record LockPayload(string Object, bool On) : TogetherPayload
{
    public override string Kind => "lock";
}

/// <summary>
/// <c>light</c>, <c>prop</c> or <c>camera</c> (gpose-together-map section 3.10): one object by its sync id, set to <paramref name="Record"/> (its
/// scene codec's JSON, positions the world's) or deleted (<paramref name="Delete"/>, no record), with the member who owns it.
/// </summary>
internal sealed record ScenePayload(SceneKind Object, Guid Id, bool Delete, int Owner, JsonObject? Record) : TogetherPayload
{
    public override string Kind => SceneKinds.Name(Object);
}

/// <summary><c>env</c>, <c>fog</c>, <c>studio</c>, <c>stage</c>, <c>void</c> or <c>fxlights</c> (the shader lights): the controller's whole state of it.</summary>
internal sealed record StatePayload(string StateKind, JsonObject State) : TogetherPayload
{
    public override string Kind => StateKind;
}

/// <summary><c>snap</c>: chunk <paramref name="Index"/> of <paramref name="Count"/> of the controller's snapshot <paramref name="Id"/> for a newcomer.</summary>
internal sealed record SnapPayload(Guid Id, int Index, int Count, string Data) : TogetherPayload
{
    public override string Kind => "snap";
}

/// <summary><c>snapreq</c>: a member still waiting for its snapshot asks the controller (sent to it alone) for one; nothing else in it.</summary>
internal sealed record SnapRequestPayload : TogetherPayload
{
    public override string Kind => "snapreq";
}

/// <summary>
/// <c>anim</c> (together-animation-sync-plan section 2): what the Animation window plays on the actor <paramref name="Actor"/>, its
/// <paramref name="Version"/> growing with every payload of its sender's. <paramref name="Body"/> and <paramref name="Overlay"/> are the timelines (0
/// for none; both 0 when it stopped), <paramref name="Plays"/> counts its plays and restarts, and <paramref name="BodyTime"/> and
/// <paramref name="OverlayTime"/> are the clips' times in seconds at <paramref name="At"/>, the relay's time in microseconds (0 when the sender
/// had no estimate of it: the frame's own stamp stands in).
/// </summary>
internal sealed record AnimPayload(Guid Actor, long Version, ushort Body, ushort Overlay, float Speed, bool Paused, int Plays, float BodyTime, float OverlayTime,
    long At) : TogetherPayload
{
    public override string Kind => "anim";

    public bool Playing => Body != 0 || Overlay != 0;
}

/// <summary>
/// <c>offsets</c>: the actor's edits while it animates, keyed <c>slot/partial/bone</c>, each <c>[px,py,pz, rx,ry,rz,rw, sx,sy,sz]</c> as stored
/// (the scale a delta); split as poses are, <paramref name="End"/> on the last, which completes the whole set.
/// </summary>
internal sealed record OffsetsPayload(Guid Actor, IReadOnlyDictionary<string, BoneOffset> Bones, bool End) : TogetherPayload
{
    public override string Kind => "offsets";
}

/// <summary><c>clock</c>: sent only for the relay's ack, which times the shared clock; receivers ignore it.</summary>
internal sealed record ClockPayload : TogetherPayload
{
    public override string Kind => "clock";
}

/// <summary>A payload of a kind this version doesn't apply: unknown.</summary>
internal sealed record OtherPayload(string OtherKind) : TogetherPayload
{
    public override string Kind => OtherKind;
}

/// <summary>
/// GPose Together's payloads as UTF-8 JSON, version 1 (gpose-together-map section 3.9): <c>{"v":1,"k":"&lt;kind&gt;",...}</c>. A pose bone is
/// <c>[px,py,pz, rx,ry,rz,rw, sx,sy,sz]</c> under the key <c>slot/partial/bone</c>, the slot as its number (<see cref="SkeletonSlot"/>). The
/// reader answers null for anything that isn't a version 1 payload, skips a bone or a field it can't read, and keeps an unknown kind as
/// <see cref="OtherPayload"/> for the receiver to ignore. No game access: the offline tests compile this file.
/// </summary>
internal static class TogetherCodec
{
    public const int Version = 1, Protocol = 1;

    /// <summary>
    /// The largest bone position component (model space, about a metre a unit) and scale component (bones and models) read: anything past them is
    /// no pose, and is skipped (a bone) or refused (a model). A model's position is the world's, bounded only by being finite.
    /// </summary>
    public const float MaxBonePosition = 1000, MaxScale = 100;

    /// <summary>The kinds only the scene controller may send; a receiver drops them from anyone else.</summary>
    public static readonly ImmutableHashSet<string> ControllerOnly = ["env", "fog", "studio", "stage", "void", "fxlights", "snap", "slappy"];

    /// <summary>The most chunks a snapshot is read in: 60 actors make 5. With the relay's frame limit it bounds what one snapshot holds.</summary>
    public const int MaxSnapChunks = 256;

    /// <summary>The most actors one check, or one asking for them again, names: far more than one member can have.</summary>
    public const int MaxCheckActors = 500;

    /// <summary>The most status effects one status payload holds: an actor has 60 slots.</summary>
    public const int MaxStatuses = 60;

    /// <summary>A pose bone's key: <c>slot/partial/bone</c>.</summary>
    public static string BoneKey(SkeletonSlot slot, int partial, string bone) => $"{(int)slot}/{partial.ToString(CultureInfo.InvariantCulture)}/{bone}";

    /// <summary>A pose bone's key read back; false for one that isn't <c>slot/partial/bone</c> with a known slot.</summary>
    public static bool TryBone(string key, out SkeletonSlot slot, out int partial, out string bone)
    {
        slot = default;
        partial = 0;
        bone = "";
        var parts = key.Split('/', 3);
        if (parts.Length != 3 || parts[2].Length == 0 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var number) ||
            !Enum.IsDefined((SkeletonSlot)number) || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out partial))
            return false;
        slot = (SkeletonSlot)number;
        bone = parts[2];
        return true;
    }

    /// <summary>
    /// A pose payload's bones as a pose file for the load planning (<see cref="Game.IPoseApiGame.PlanLoad"/>): the body's by name, the weapons', prop's
    /// and ornament's in their slots. A bone in two partials of a slot is the same bone (a partial's root copies the body's); the last read wins.
    /// </summary>
    public static PoseFile ToPoseFile(IReadOnlyDictionary<string, MotionTransform> bones)
    {
        var slots = new Dictionary<SkeletonSlot, ImmutableDictionary<string, MotionTransform>.Builder>();
        foreach (var (key, value) in bones)
        {
            if (!TryBone(key, out var slot, out _, out var bone))
                continue;
            if (!slots.TryGetValue(slot, out var builder))
                slots[slot] = builder = ImmutableDictionary.CreateBuilder<string, MotionTransform>(StringComparer.Ordinal);
            builder[bone] = value;
        }
        ImmutableDictionary<string, MotionTransform> Slot(SkeletonSlot slot) =>
            slots.TryGetValue(slot, out var builder) ? builder.ToImmutable() : ImmutableDictionary<string, MotionTransform>.Empty;
        return new PoseFile("Together", Slot(SkeletonSlot.Body))
        {
            TypeName = "GPose Together",
            MainHand = Slot(SkeletonSlot.MainHand),
            OffHand = Slot(SkeletonSlot.OffHand),
            Prop = Slot(SkeletonSlot.Prop),
            Ornament = Slot(SkeletonSlot.Ornament),
        };
    }

    /// <summary>
    /// The final pose of <paramref name="keys"/>' partials from the writer's latest frame, by <see cref="BoneKey"/>, in model space; null when any
    /// partial has no fresh capture. A partial's root other than the skeleton's is left out (it copies a body bone, and no load takes it).
    /// </summary>
    public static Dictionary<string, MotionTransform>? FromCaptures(PoseCaptures captures, IEnumerable<PartialKey> keys)
    {
        var bones = new Dictionary<string, MotionTransform>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            if (captures.Latest(key) is not { } capture)
                return null;
            for (var b = 0; b < capture.Partial.Bones.Length; b++)
            {
                var bone = capture.Partial.Bones[b];
                if (!(bone.IsPartialRoot && !bone.IsSkeletonRoot))
                    bones[BoneKey(key.Slot, key.Partial, bone.Name)] = capture.Final[b];
            }
        }
        return bones;
    }

    // ---- Writing ----

    public static byte[] Encode(TogetherPayload payload)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteNumber("v", Version);
            json.WriteString("k", payload.Kind);
            switch (payload)
            {
                case SlappyFollowPayload follow:
                    json.WriteBoolean("on", follow.On);
                    break;
                case SlappyPayload slappy:
                    json.WritePropertyName("links");
                    JsonSerializer.Serialize(json, slappy.Links);
                    json.WritePropertyName("actors");
                    JsonSerializer.Serialize(json, slappy.Actors);
                    break;
                case HelloPayload hello:
                    json.WriteString("plugin", hello.Plugin);
                    json.WriteString("name", hello.Name);
                    json.WriteNumber("world", hello.World);
                    json.WriteNumber("protocol", hello.Protocol);
                    break;
                case PosePayload pose:
                    json.WriteString("a", pose.Actor.ToString("D"));
                    json.WriteBoolean("full", pose.Full);
                    json.WriteStartObject("b");
                    foreach (var (key, value) in pose.Bones.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                    {
                        if (!Finite(value))
                            continue;
                        json.WriteStartArray(key);
                        Numbers(json, value.Position);
                        Numbers(json, value.Rotation);
                        Numbers(json, value.Scale);
                        json.WriteEndArray();
                    }
                    json.WriteEndObject();
                    json.WriteBoolean("end", pose.End);
                    if (pose.More)
                        json.WriteBoolean("more", true);
                    break;
                case ModelPayload model:
                    json.WriteString("a", model.Actor.ToString("D"));
                    json.WriteStartArray("p");
                    Numbers(json, model.Value.Position);
                    json.WriteEndArray();
                    json.WriteStartArray("r");
                    Numbers(json, model.Value.Rotation);
                    json.WriteEndArray();
                    json.WriteStartArray("s");
                    Numbers(json, model.Value.Scale);
                    json.WriteEndArray();
                    break;
                case LookPayload look:
                    json.WriteString("a", look.Actor.ToString("D"));
                    if (look.Look is { } worn)
                    {
                        json.WritePropertyName("chara");
                        // Throws ArgumentException for a number JSON can't hold: the sender writes the file once first (LookFeed).
                        json.WriteRawValue(CharaFiles.Write(worn));
                    }
                    break;
                case StatusPayload status:
                    json.WriteString("a", status.Actor.ToString("D"));
                    json.WriteStartArray("s");
                    foreach (var id in status.Ids)
                        json.WriteNumberValue(id);
                    json.WriteEndArray();
                    break;
                case LockPayload lockPayload:
                    json.WriteString("obj", lockPayload.Object);
                    json.WriteBoolean("on", lockPayload.On);
                    break;
                case ScenePayload scene:
                    json.WriteString("id", scene.Id.ToString("D"));
                    json.WriteString("op", scene.Delete ? "del" : "set");
                    json.WriteNumber("owner", scene.Owner);
                    if (!scene.Delete && scene.Record is { } record)
                    {
                        json.WritePropertyName("rec");
                        record.WriteTo(json);
                    }
                    break;
                case StatePayload state:
                    json.WritePropertyName("s");
                    state.State.WriteTo(json);
                    break;
                case SnapPayload snap:
                    json.WriteString("id", snap.Id.ToString("D"));
                    json.WriteNumber("i", snap.Index);
                    json.WriteNumber("n", snap.Count);
                    json.WriteString("d", snap.Data);
                    break;
                case AnimPayload anim:
                    json.WriteString("a", anim.Actor.ToString("D"));
                    json.WriteNumber("ver", anim.Version);
                    json.WriteNumber("body", anim.Body);
                    json.WriteNumber("over", anim.Overlay);
                    json.WriteNumber("speed", float.IsFinite(anim.Speed) ? anim.Speed : 1);
                    json.WriteBoolean("paused", anim.Paused);
                    json.WriteNumber("n", anim.Plays);
                    json.WriteNumber("bt", float.IsFinite(anim.BodyTime) ? anim.BodyTime : 0);
                    json.WriteNumber("ot", float.IsFinite(anim.OverlayTime) ? anim.OverlayTime : 0);
                    json.WriteNumber("at", anim.At);
                    break;
                case OffsetsPayload offsets:
                    json.WriteString("a", offsets.Actor.ToString("D"));
                    json.WriteStartObject("b");
                    foreach (var (key, value) in offsets.Bones.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                    {
                        if (!value.IsValid)
                            continue;
                        json.WriteStartArray(key);
                        Numbers(json, value.Position);
                        Numbers(json, value.Rotation);
                        Numbers(json, value.Scale);
                        json.WriteEndArray();
                    }
                    json.WriteEndObject();
                    json.WriteBoolean("end", offsets.End);
                    break;
                case CheckPayload check:
                    json.WriteStartObject("actors");
                    foreach (var (id, sum) in check.Actors)
                        json.WriteString(id.ToString("D"), Hex(sum));
                    json.WriteEndObject();
                    if (check.Scene is { } whole)
                    {
                        json.WriteStartObject("scene");
                        json.WriteNumber("n", whole.Count);
                        json.WriteString("sum", Hex(whole.Sum));
                        json.WriteNumber("to", whole.To);
                        json.WriteEndObject();
                    }
                    if (check.Ended.Count > 0)
                        Ids(json, "ended", check.Ended);
                    break;
                case AgainPayload again:
                    Ids(json, "ids", again.Actors);
                    break;
            }
            json.WriteEndObject();
        }
        return stream.ToArray();
    }

    private static void Ids(Utf8JsonWriter json, string name, IReadOnlyList<Guid> ids)
    {
        json.WriteStartArray(name);
        foreach (var id in ids)
            json.WriteStringValue(id.ToString("D"));
        json.WriteEndArray();
    }

    // 64 bits as text: a JSON number keeps only 53 of them in many readers.
    private static string Hex(ulong value) => value.ToString("x16", CultureInfo.InvariantCulture);

    private static void Numbers(Utf8JsonWriter json, Vector3 value)
    {
        json.WriteNumberValue(value.X);
        json.WriteNumberValue(value.Y);
        json.WriteNumberValue(value.Z);
    }

    private static void Numbers(Utf8JsonWriter json, Quaternion value)
    {
        json.WriteNumberValue(value.X);
        json.WriteNumberValue(value.Y);
        json.WriteNumberValue(value.Z);
        json.WriteNumberValue(value.W);
    }

    private static bool Finite(MotionTransform value) =>
        float.IsFinite(value.Position.X) && float.IsFinite(value.Position.Y) && float.IsFinite(value.Position.Z) &&
        float.IsFinite(value.Rotation.X) && float.IsFinite(value.Rotation.Y) && float.IsFinite(value.Rotation.Z) && float.IsFinite(value.Rotation.W) &&
        float.IsFinite(value.Scale.X) && float.IsFinite(value.Scale.Y) && float.IsFinite(value.Scale.Z);

    // ---- Reading ----

    /// <summary>
    /// Whether the error is one that reading JSON from another player or the relay throws for what it holds: text that doesn't parse, or, only
    /// once it is read, a string that isn't Unicode, a key twice in an object, or a value past its type.
    /// </summary>
    public static bool Unreadable(Exception error) => error is JsonException or InvalidOperationException or ArgumentException or FormatException;

    // What is kept goes on in snapshots, a few levels further down: well under the 64 levels JSON is read to.
    private static readonly JsonDocumentOptions Kept = new() { AllowDuplicateProperties = false, MaxDepth = 32 };

    /// <summary>
    /// The object as a node of its own, or null when some of it, a member no reader looks at too, can't be read or written again: a record or
    /// state is kept whole and handed on to newcomers.
    /// </summary>
    public static JsonObject? Own(JsonObject node)
    {
        try
        {
            return JsonNode.Parse(node.ToJsonString(), documentOptions: Kept) as JsonObject;
        }
        catch (Exception error) when (Unreadable(error))
        {
            return null;
        }
    }

    /// <summary>The payload in <paramref name="utf8"/>, or null when it isn't a version 1 payload or a known kind lacks what it needs.</summary>
    public static TogetherPayload? Decode(ReadOnlySpan<byte> utf8)
    {
        try
        {
            var reader = new Utf8JsonReader(utf8);
            using var document = JsonDocument.ParseValue(ref reader);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("v", out var v) || v.ValueKind != JsonValueKind.Number ||
                !v.TryGetInt32(out var version) || version != Version || Text(root, "k") is not { Length: > 0 } kind)
                return null;
            return kind switch
            {
                "slappy" => SlappyPayload.Read(root),
                "slappyFollow" when root.TryGetProperty("on", out var following) && following.ValueKind is JsonValueKind.True or JsonValueKind.False
                    => new SlappyFollowPayload(following.GetBoolean()),
                "hello" => Text(root, "plugin") is { } plugin && Text(root, "name") is { Length: <= ActorNames.MaxLength } name && !string.IsNullOrWhiteSpace(name) &&
                           Number(root, "world") is { } world and >= 0 and <= uint.MaxValue && Number(root, "protocol") is { } protocol
                    ? new HelloPayload(plugin, name, (uint)world, (int)protocol)
                    : null,
                "pose" => Id(root) is { } actor ? new PosePayload(actor, Flag(root, "full"), Bones(root), Flag(root, "end"), Flag(root, "more")) : null,
                "model" => Id(root) is { } moved && Floats(root, "p", 3) is { } p && Floats(root, "r", 4) is { } r && Floats(root, "s", 3) is { } s &&
                           Sane(s[0], s[1], s[2], MaxScale) &&
                           new ActorTransform(new Vector3(p[0], p[1], p[2]), new Quaternion(r[0], r[1], r[2], r[3]), new Vector3(s[0], s[1], s[2])) is { IsValid: true } value
                    ? new ModelPayload(moved, value.Normalized())
                    : null,
                "look" => Id(root) is not { } worn ? null
                    : !root.TryGetProperty("chara", out var chara) ? new LookPayload(worn, null)
                    : chara.ValueKind == JsonValueKind.Object && CharaFiles.Read(Encoding.UTF8.GetBytes(chara.GetRawText()), out _) is { } file
                        ? new LookPayload(worn, file)
                        : null,
                "status" => Id(root) is { } wearer && StatusIds(root) is { } statusIds ? new StatusPayload(wearer, statusIds) : null,
                "lock" => Text(root, "obj") is { Length: > 0 } obj && root.TryGetProperty("on", out var on) && on.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? new LockPayload(obj, on.GetBoolean())
                    : null,
                "light" or "prop" or "camera" or "actor" => Scene(root, SceneKinds.Of(kind)!.Value),
                "env" or "fog" or "studio" or "stage" or "void" or "fxlights" => Node(root, "s") is { } state && ValidState(kind, state) ? new StatePayload(kind, state) : null,
                "snap" => Text(root, "id") is { } snapId && Guid.TryParse(snapId, out var snapGuid) && Number(root, "n") is { } count and > 0 and <= MaxSnapChunks &&
                          Number(root, "i") is { } index && index >= 0 && index < count && Text(root, "d") is { } data
                    ? new SnapPayload(snapGuid, (int)index, (int)count, data)
                    : null,
                "snapreq" => new SnapRequestPayload(),
                "anim" => Id(root) is { } animated && Number(root, "ver") is { } ver and >= 0 && Number(root, "body") is { } body and >= 0 and <= ushort.MaxValue &&
                          Number(root, "over") is { } over and >= 0 and <= ushort.MaxValue && Float(root, "speed") is { } speed &&
                          Number(root, "n") is { } plays and >= int.MinValue and <= int.MaxValue && Number(root, "at") is { } at and >= 0
                    ? new AnimPayload(animated, ver, (ushort)body, (ushort)over, AnimationRules.ClampSpeed(speed), Flag(root, "paused"), (int)plays,
                        Float(root, "bt") ?? 0, Float(root, "ot") ?? 0, at)
                    : null,
                "offsets" => Id(root) is { } edited ? new OffsetsPayload(edited, Offsets(root), Flag(root, "end")) : null,
                "clock" => new ClockPayload(),
                "check" => Check(root),
                "again" => root.TryGetProperty("ids", out var asked) && Ids(asked) is { } wanted ? new AgainPayload(wanted) : null,
                _ => new OtherPayload(kind),
            };
        }
        catch (Exception error) when (Unreadable(error))
        {
            return null;
        }
    }

    /// <summary>
    /// Whether the record is one the kind's scene codec reads (<see cref="LightRecords"/>, <see cref="PropRecords"/>, <see cref="CameraRecords"/>,
    /// <see cref="ActorRecords"/>), with no anchor (positions the world's) and, for a camera, no orbit or tracked actor by name.
    /// </summary>
    public static bool Valid(SceneKind kind, JsonObject record) => kind switch
    {
        SceneKind.Light => LightRecords.Read(record, out _) is { } light && SceneRecords.LightProblem(light) == null,
        SceneKind.Prop => PropRecords.Read(record, out _) != null,
        SceneKind.Actor => ActorRecords.Read(record, out _) != null,
        _ => CameraRecords.Read(record, out _) is { Anchor: CameraAnchor.None, Orbit: null, Track: null },
    };

    /// <summary>Whether the state is one its kind reads: an <see cref="EnvironmentRecord"/>, or a <see cref="SceneStates"/> record (the shader lights as a <see cref="PostFxRecord"/> holds them).</summary>
    public static bool ValidState(string kind, JsonObject state) => kind switch
    {
        "env" => EnvironmentRecords.Read(state, out _) != null,
        "studio" => SceneStates.ReadStudio(state) != null,
        "stage" => SceneStates.ReadStage(state) != null,
        "void" => SceneStates.ReadVoid(state) != null,
        "fog" => SceneStates.ReadFog(state) != null,
        "fxlights" => SceneStates.ReadShaderLights(state, default) != null,
        _ => false,
    };

    private static ScenePayload? Scene(JsonElement root, SceneKind kind)
    {
        if (Text(root, "id") is not { } text || !Guid.TryParse(text, out var id) || Number(root, "owner") is not { } owner || owner is < 0 or > int.MaxValue)
            return null;
        return Text(root, "op") switch
        {
            "del" => new ScenePayload(kind, id, true, (int)owner, null),
            "set" when Node(root, "rec") is { } record && Valid(kind, record) => new ScenePayload(kind, id, false, (int)owner, record),
            _ => null,
        };
    }

    private static CheckPayload? Check(JsonElement root)
    {
        if (!root.TryGetProperty("actors", out var list) || list.ValueKind != JsonValueKind.Object)
            return null;
        var actors = new Dictionary<Guid, ulong>();
        foreach (var actor in list.EnumerateObject())
        {
            if (actors.Count >= MaxCheckActors || !Guid.TryParse(actor.Name, out var id) || Hex(actor.Value) is not { } sum)
                return null;
            actors[id] = sum;
        }
        Guid[] ended = [];
        if (root.TryGetProperty("ended", out var gone))
        {
            if (Ids(gone) is not { } read)
                return null;
            ended = read;
        }
        if (!root.TryGetProperty("scene", out var scene))
            return new CheckPayload(actors, null, ended);
        return scene.ValueKind == JsonValueKind.Object && Number(scene, "n") is { } count and >= 0 and <= int.MaxValue && scene.TryGetProperty("sum", out var text) &&
               Hex(text) is { } whole && Number(scene, "to") is { } to and >= 0
            ? new CheckPayload(actors, new SceneSum((int)count, whole, to), ended)
            : null;
    }

    /// <summary>A list of actor ids, one that isn't an id left out; null when it is no list, or a longer one than is sent.</summary>
    private static Guid[]? Ids(JsonElement list) =>
        list.ValueKind == JsonValueKind.Array && list.GetArrayLength() <= MaxCheckActors
            ? [.. list.EnumerateArray().Select(id => id.ValueKind == JsonValueKind.String && Guid.TryParse(id.GetString(), out var actor) ? actor : Guid.Empty)
                .Where(actor => actor != Guid.Empty)]
            : null;

    private static ulong? Hex(JsonElement value) =>
        value.ValueKind == JsonValueKind.String && ulong.TryParse(value.GetString(), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var number) ? number : null;

    /// <summary>The JSON object under the key, as a node of its own (<see cref="Own"/>); null when it isn't an object.</summary>
    private static JsonObject? Node(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object && JsonNode.Parse(value.GetRawText()) is JsonObject node ? Own(node) : null;

    private static Dictionary<string, MotionTransform> Bones(JsonElement root)
    {
        var bones = new Dictionary<string, MotionTransform>(StringComparer.Ordinal);
        if (!root.TryGetProperty("b", out var list) || list.ValueKind != JsonValueKind.Object)
            return bones;
        foreach (var bone in list.EnumerateObject())
        {
            if (TryBone(bone.Name, out _, out _, out _) && BoneValues(bone.Value) is var (position, rotation, scale))
                bones[bone.Name] = new MotionTransform(position, rotation, scale);
        }
        return bones;
    }

    /// <summary>An offsets payload's edits: a bone it can't read is skipped, as a pose's is.</summary>
    private static Dictionary<string, BoneOffset> Offsets(JsonElement root)
    {
        var bones = new Dictionary<string, BoneOffset>(StringComparer.Ordinal);
        if (!root.TryGetProperty("b", out var list) || list.ValueKind != JsonValueKind.Object)
            return bones;
        foreach (var bone in list.EnumerateObject())
        {
            if (TryBone(bone.Name, out _, out _, out _) && BoneValues(bone.Value) is var (position, rotation, scale))
                bones[bone.Name] = new BoneOffset(position, rotation, scale);
        }
        return bones;
    }

    /// <summary>A pose's or offset's <c>[px,py,pz, rx,ry,rz,rw, sx,sy,sz]</c>, or null when it isn't one or is past what a bone can be.</summary>
    private static (Vector3 Position, Quaternion Rotation, Vector3 Scale)? BoneValues(JsonElement value)
    {
        if (Floats(value, 10) is not { } f || !Sane(f[0], f[1], f[2], MaxBonePosition) || !Sane(f[7], f[8], f[9], MaxScale))
            return null;
        var rotation = new Quaternion(f[3], f[4], f[5], f[6]);
        // A rotation of no length counts as none, as a pose file's does.
        rotation = rotation.LengthSquared() < 1e-12f ? Quaternion.Identity : Quaternion.Normalize(rotation);
        return (new Vector3(f[0], f[1], f[2]), rotation, new Vector3(f[7], f[8], f[9]));
    }

    /// <summary>A finite number under the key, or null.</summary>
    private static float? Float(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetSingle(out var number) && float.IsFinite(number) ? number : null;

    /// <summary>Every component within <paramref name="most"/> either way.</summary>
    private static bool Sane(float x, float y, float z, float most) => MathF.Abs(x) <= most && MathF.Abs(y) <= most && MathF.Abs(z) <= most;

    private static Guid? Id(JsonElement root) => Text(root, "a") is { } text && Guid.TryParse(text, out var id) ? id : null;

    private static bool Flag(JsonElement root, string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? Number(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : null;

    private static float[]? Floats(JsonElement root, string name, int count) => root.TryGetProperty(name, out var value) ? Floats(value, count) : null;

    /// <summary>A status payload's ids: at most <see cref="MaxStatuses"/> whole numbers from 1 to 65535, ascending, each once; else null.</summary>
    private static ushort[]? StatusIds(JsonElement root)
    {
        if (!root.TryGetProperty("s", out var value) || value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > MaxStatuses)
            return null;
        var result = new ushort[value.GetArrayLength()];
        var i = 0;
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetUInt16(out var id) || id == 0 || i > 0 && id <= result[i - 1])
                return null;
            result[i++] = id;
        }
        return result;
    }

    /// <summary>Exactly <paramref name="count"/> finite numbers, or null.</summary>
    private static float[]? Floats(JsonElement value, int count)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != count)
            return null;
        var result = new float[count];
        var i = 0;
        foreach (var item in value.EnumerateArray())
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetSingle(out result[i++]) || !float.IsFinite(result[i - 1]))
                return null;
        return result;
    }
}
