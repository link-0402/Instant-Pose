using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace InstantPose.Together;

/// <summary>What the directory sends a client (gpose-together-map section 3.15).</summary>
internal enum DirectoryFrameKind
{
    /// <summary>Every connected player mutual with you, sorted by tag.</summary>
    Peers,

    /// <summary>A sealed message, stamped with its sender's tag.</summary>
    Message,

    Error,
}

/// <summary>A connected player mutual with you, as the directory lists them: their tag, their public key and whether they are in a lobby.</summary>
internal sealed record DirectoryPeer(string Tag, string Key, bool Lobby);

/// <summary>One frame from the directory: the peers, a message from <see cref="From"/>, or an error.</summary>
internal sealed record DirectoryFrame(DirectoryFrameKind Kind, IReadOnlyList<DirectoryPeer>? Peers = null, string? From = null, string? Payload = null,
    string? Code = null, string? Message = null);

/// <summary>One frame from a client as the directory reads it: a hello (<see cref="IsHello"/>) or a send.</summary>
internal sealed record DirectoryClientFrame(bool IsHello, string? Tag = null, string? Key = null, IReadOnlyList<string>? Allow = null, bool Lobby = false,
    string? To = null, string? Payload = null);

/// <summary>
/// The directory's JSON text frames, both ways (section 3.15): <c>hello</c> and <c>send</c> from a client, <c>peers</c>, <c>msg</c> and
/// <c>error</c> from the relay. The WebSocket link and the loopback directory share them. Every reader answers null for a frame it can't read
/// rather than throwing. No game access: the offline tests compile this file.
/// </summary>
internal static partial class DirectoryFrames
{
    /// <summary>The largest frame text the directory takes, the longest public key, the most tags allowed, and the longest sealed message.</summary>
    public const int MaxFrameBytes = 32_768, MaxKeyChars = 256, MaxAllow = 300, MaxPayloadChars = 4096;

    /// <summary>The largest frame a client reads: a peers list of every mutual player (a few hundred bytes each).</summary>
    public const int MaxIncomingBytes = 256 * 1024;

    [GeneratedRegex("^[0-9a-f]{32}$")]
    private static partial Regex TagPattern();

    // Canonical padded base64, as relay/src/directory.ts takes it.
    [GeneratedRegex("^(?:[A-Za-z0-9+/]{4})*(?:[A-Za-z0-9+/]{2}==|[A-Za-z0-9+/]{3}=)?$")]
    private static partial Regex Base64Pattern();

    public static bool IsTag(string? text) => text != null && TagPattern().IsMatch(text);

    /// <summary>Whether <paramref name="text"/> is canonical padded base64 of 1 to <paramref name="maxChars"/> characters.</summary>
    public static bool IsBase64(string? text, int maxChars) => text is { Length: > 0 } && text.Length <= maxChars && Base64Pattern().IsMatch(text);

    /// <summary>A client frame's <c>t</c>, "" for a JSON object without one, or null for text that isn't a JSON object.</summary>
    public static string? Type(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.ValueKind == JsonValueKind.Object ? Text(document.RootElement, "t") ?? "" : null;
        }
        catch (Exception error) when (TogetherCodec.Unreadable(error))
        {
            return null;
        }
    }

    // ---- Client to relay ----

    /// <summary><c>{"t":"hello","tag":...,"key":...,"allow":[...],"lobby":...}</c>.</summary>
    public static string Hello(string tag, string key, IEnumerable<string> allow, bool lobby) => Write(json =>
    {
        json.WriteString("t", "hello");
        json.WriteString("tag", tag);
        json.WriteString("key", key);
        json.WriteStartArray("allow");
        foreach (var other in allow)
            json.WriteStringValue(other);
        json.WriteEndArray();
        json.WriteBoolean("lobby", lobby);
    });

    /// <summary><c>{"t":"send","to":...,"p":...}</c>.</summary>
    public static string Send(string to, string payload) => Write(json =>
    {
        json.WriteString("t", "send");
        json.WriteString("to", to);
        json.WriteString("p", payload);
    });

    /// <summary>
    /// A client's frame as the directory reads it, or null for one it refuses as <c>bad-frame</c>: a tag that isn't 32 lowercase hex, a key
    /// or message that isn't canonical padded base64 or is over <see cref="MaxKeyChars"/> (<see cref="MaxPayloadChars"/>), more than
    /// <see cref="MaxAllow"/> tags or one that isn't a tag.
    /// </summary>
    public static DirectoryClientFrame? ReadClient(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;
            switch (Text(root, "t"))
            {
                case "hello":
                    if (Text(root, "tag") is not { } tag || !IsTag(tag) || Text(root, "key") is not { } key || !IsBase64(key, MaxKeyChars) ||
                        !root.TryGetProperty("allow", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > MaxAllow ||
                        !root.TryGetProperty("lobby", out var lobby) || lobby.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        return null;
                    var allow = new List<string>();
                    foreach (var other in list.EnumerateArray())
                    {
                        if (other.ValueKind != JsonValueKind.String || other.GetString() is not { } otherTag || !IsTag(otherTag))
                            return null;
                        allow.Add(otherTag);
                    }
                    return new DirectoryClientFrame(true, tag, key, allow, lobby.GetBoolean());
                case "send":
                    return Text(root, "to") is { } to && IsTag(to) && Text(root, "p") is { } payload && IsBase64(payload, MaxPayloadChars)
                        ? new DirectoryClientFrame(false, To: to, Payload: payload)
                        : null;
                default:
                    return null;
            }
        }
        catch (Exception error) when (TogetherCodec.Unreadable(error))
        {
            return null;
        }
    }

    // ---- Relay to client ----

    /// <summary>A directory frame as JSON text, as the relay writes it.</summary>
    public static string Write(DirectoryFrame frame) => Write(json =>
    {
        switch (frame.Kind)
        {
            case DirectoryFrameKind.Peers:
                json.WriteString("t", "peers");
                json.WriteStartArray("list");
                foreach (var peer in frame.Peers ?? [])
                {
                    json.WriteStartObject();
                    json.WriteString("tag", peer.Tag);
                    json.WriteString("key", peer.Key);
                    json.WriteBoolean("lobby", peer.Lobby);
                    json.WriteEndObject();
                }
                json.WriteEndArray();
                break;
            case DirectoryFrameKind.Message:
                json.WriteString("t", "msg");
                json.WriteString("from", frame.From);
                json.WriteString("p", frame.Payload);
                break;
            default:
                json.WriteString("t", "error");
                json.WriteString("code", frame.Code);
                json.WriteString("message", frame.Message);
                break;
        }
    });

    /// <summary>A directory frame as a client reads it, or null for text that isn't one (unknown types included); a peer it can't read is skipped.</summary>
    public static DirectoryFrame? Read(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;
            switch (Text(root, "t"))
            {
                case "peers":
                    if (!root.TryGetProperty("list", out var list) || list.ValueKind != JsonValueKind.Array)
                        return null;
                    var peers = new List<DirectoryPeer>();
                    foreach (var peer in list.EnumerateArray())
                        if (peer.ValueKind == JsonValueKind.Object && Text(peer, "tag") is { } tag && IsTag(tag) && Text(peer, "key") is { Length: > 0 } key)
                            peers.Add(new DirectoryPeer(tag, key, peer.TryGetProperty("lobby", out var lobby) && lobby.ValueKind == JsonValueKind.True));
                    return new DirectoryFrame(DirectoryFrameKind.Peers, peers);
                case "msg":
                    return Text(root, "from") is { } from && IsTag(from) && Text(root, "p") is { } payload
                        ? new DirectoryFrame(DirectoryFrameKind.Message, From: from, Payload: payload)
                        : null;
                case "error":
                    return new DirectoryFrame(DirectoryFrameKind.Error, Code: Text(root, "code") ?? "", Message: Text(root, "message") ?? "");
                default:
                    return null;
            }
        }
        catch (Exception error) when (TogetherCodec.Unreadable(error))
        {
            return null;
        }
    }

    // Keys and sealed messages are base64: written as they are (+ and / not escaped).
    private static readonly JsonWriterOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string Write(Action<Utf8JsonWriter> body)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream, Relaxed))
        {
            json.WriteStartObject();
            body(json);
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

/// <summary>
/// A connection to the party and friends directory (section 3.15). Sends go out from any thread without blocking; what arrives waits until
/// <see cref="Pump"/>, on the framework thread, raises <see cref="Received"/> and <see cref="Closed"/> there.
/// </summary>
internal interface IDirectoryLink : IDisposable
{
    event Action<DirectoryFrame>? Received;

    /// <summary>The connection ended, with why; raised once, only by <see cref="Pump"/>.</summary>
    event Action<string>? Closed;

    bool IsOpen { get; }

    void Connect();

    /// <summary>Your tag, public key, allow list and lobby flag; the first frame, and again whenever the allow list or the flag changes.</summary>
    void Hello(string tag, string key, IReadOnlyCollection<string> allow, bool lobby);

    /// <summary>A sealed message to the tag <paramref name="to"/>.</summary>
    void SendTo(string to, string payload);

    void Pump();

    void Close();
}

/// <summary>The directory's connection, queued as <see cref="QueuedLink{TFrame}"/> and read with <see cref="DirectoryFrames.Read"/>. No game access.</summary>
internal abstract class QueuedDirectoryLink : QueuedLink<DirectoryFrame>, IDirectoryLink
{
    public void Hello(string tag, string key, IReadOnlyCollection<string> allow, bool lobby) => Send(DirectoryFrames.Hello(tag, key, allow, lobby));

    public void SendTo(string to, string payload) => Send(DirectoryFrames.Send(to, payload));

    protected override DirectoryFrame? Read(string text) => DirectoryFrames.Read(text);
}

/// <summary>A directory connection that can't be made (the relay's address isn't one): it closes as it connects, with why.</summary>
internal sealed class ClosedDirectoryLink(string reason) : QueuedDirectoryLink
{
    public override void Connect() => Lost(reason);

    public override void Close()
    {
    }

    protected override void Send(string text)
    {
    }
}

/// <summary>The directory over a WebSocket to <c>/v1/presence</c> (<see cref="WebSocketLoop"/>: a bare <c>ping</c> every 30 s). No game access.</summary>
internal sealed class WebSocketDirectoryLink : QueuedDirectoryLink
{
    private readonly WebSocketLoop loop;

    public WebSocketDirectoryLink(Uri uri) => loop = new WebSocketLoop(uri, DirectoryFrames.MaxIncomingBytes, Opened, Deliver, Lost);

    public override void Connect() => loop.Connect();

    protected override void Send(string text) => loop.Send(text);

    public override void Close() => loop.Close();
}
