using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace InstantPose.Together;

/// <summary>What the relay sends a client (gpose-together-map section 3.9).</summary>
internal enum RelayFrameKind
{
    Welcome,
    Joined,
    Left,
    Controller,
    ControlRequest,
    ControlDeclined,
    Data,

    /// <summary>The relay's answer to your own data frame, sent or to one member: the seq its recipients got it with, and the frame's ref.</summary>
    Ack,
    Error,
}

/// <summary>A lobby member as the relay lists it: its id and its join order (lower joined earlier).</summary>
internal readonly record struct RelayMember(int Id, long Order);

/// <summary>
/// One frame from the relay. <see cref="Id"/> is the frame's member: <c>you</c> for a welcome, the member who joined, left, took the role, asked
/// for it (<c>from</c>), declined (<c>by</c>) or sent the data (<c>from</c>, stamped by the relay). <see cref="Ref"/> is the client's own ref of
/// the data frame an ack or an error answers (0 for none: an error answering anything else).
/// </summary>
internal sealed record RelayFrame(RelayFrameKind Kind, long Seq = 0, int Id = 0, long Order = 0, IReadOnlyList<RelayMember>? Members = null,
    int Controller = 0, string? Payload = null, string? Code = null, string? Message = null, long Ref = 0);

/// <summary>A client's control request (gpose-together-map section 3.9).</summary>
internal enum ControlOp
{
    Request,
    Answer,
    Give,
}

/// <summary>
/// One frame from a client, as the relay reads it: <c>data</c> (with <see cref="To"/> for one member, and the client's <see cref="Ref"/>, 0 for
/// none) or <c>control</c>.
/// </summary>
internal sealed record ClientFrame(bool Data, string? Payload = null, int? To = null, ControlOp? Op = null, bool? Accept = null, long Ref = 0);

/// <summary>
/// The relay's JSON text frames, both ways (gpose-together-map section 3.9): what a client writes and the relay reads, and what the relay writes
/// and a client reads. The WebSocket transport and the loopback relay share them, so the offline tests run the real framing. Every reader answers
/// null for a frame it can't read rather than throwing. No game access: the offline tests compile this file.
/// </summary>
internal static partial class RelayFrames
{
    /// <summary>The largest frame text the relay takes.</summary>
    public const int MaxFrameBytes = 65_536;

    /// <summary>The keep-alive the client sends and the relay answers with <see cref="Pong"/>, as bare text.</summary>
    public const string Ping = "ping", Pong = "pong";

    // ---- Client to relay ----

    /// <summary>
    /// <c>{"t":"data","ref":...,"p":...}</c>, to every other member or, with <paramref name="to"/>, to that one; <paramref name="reference"/> (from 1,
    /// increasing per connection; 0 leaves it out) comes back on the relay's ack or error for it.
    /// </summary>
    public static string Data(string payload, int? to = null, long reference = 0) => Write(json =>
    {
        json.WriteString("t", "data");
        if (reference > 0)
            json.WriteNumber("ref", reference);
        json.WriteString("p", payload);
        if (to is { } member)
            json.WriteNumber("to", member);
    }, Relaxed);

    // A sealed payload is base64: written as it is (its + not escaped to +), about 8% less than the default escaping.
    private static readonly JsonWriterOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary><c>{"t":"control","op":...}</c>: a request, an answer to <paramref name="to"/>'s request, or the role given to <paramref name="to"/>.</summary>
    public static string Control(ControlOp op, int? to = null, bool? accept = null) => Write(json =>
    {
        json.WriteString("t", "control");
        json.WriteString("op", op switch
        {
            ControlOp.Request => "request",
            ControlOp.Answer => "answer",
            _ => "give",
        });
        if (to is { } member)
            json.WriteNumber("to", member);
        if (accept is { } yes)
            json.WriteBoolean("accept", yes);
    });

    /// <summary>A client's frame as the relay reads it, or null for one it refuses as <c>bad-frame</c>.</summary>
    public static ClientFrame? ReadClient(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;
            // A member id is a whole number from 1; anything else under to is bad-frame, except on a request, which reads nothing but op.
            var hasTo = root.TryGetProperty("to", out var target);
            int? to = hasTo && target.ValueKind == JsonValueKind.Number && target.TryGetInt32(out var id) && id > 0 ? id : null;
            var badTo = hasTo && to == null;
            switch (Text(root, "t"))
            {
                case "data":
                    return Text(root, "p") is { } payload && !badTo && DataRef(root) is { } reference ? new ClientFrame(true, payload, to, Ref: reference) : null;
                case "control":
                    ControlOp? op = Text(root, "op") switch
                    {
                        "request" => ControlOp.Request,
                        "answer" => ControlOp.Answer,
                        "give" => ControlOp.Give,
                        _ => null,
                    };
                    bool? accept = root.TryGetProperty("accept", out var answer) && answer.ValueKind is JsonValueKind.True or JsonValueKind.False ? answer.GetBoolean() : null;
                    if (op == ControlOp.Request)
                        return new ClientFrame(false, Op: op);
                    if (op == null || to == null || (op == ControlOp.Answer && accept == null))
                        return null;
                    return new ClientFrame(false, null, to, op, accept);
                default:
                    return null;
            }
        }
        catch (Exception error) when (TogetherCodec.Unreadable(error))
        {
            return null;
        }
    }

    /// <summary>
    /// The ref of a client's data frame read whole, for the relay's bad-frame error to it: 0 when the text isn't a data frame with a positive
    /// whole-number ref.
    /// </summary>
    public static long DataRef(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object && Text(root, "t") == "data" && DataRef(root) is { } reference ? reference : 0;
        }
        catch (Exception error) when (TogetherCodec.Unreadable(error))
        {
            return 0;
        }
    }

    /// <summary>
    /// The ref of a data frame the relay refuses before reading it (too large, rate-limited), as relay/src/lobby.ts finds it: in the text's first
    /// <see cref="RefPrefix"/> characters (a client writes it before the payload), 0 when it isn't there or isn't a positive whole number.
    /// </summary>
    public static long PrefixRef(string text)
    {
        var head = text.Length > RefPrefix ? text[..RefPrefix] : text;
        return DataHead().IsMatch(head) && RefHead().Match(head) is { Success: true } found && long.TryParse(found.Groups[1].Value, out var reference) &&
               reference is > 0 and <= (1L << 53) - 1 ? reference : 0;
    }

    /// <summary>How far into a frame <see cref="PrefixRef"/> looks.</summary>
    public const int RefPrefix = 64;

    [GeneratedRegex("^\\{\\s*\"t\"\\s*:\\s*\"data\"")]
    private static partial Regex DataHead();

    [GeneratedRegex("\"ref\"\\s*:\\s*(\\d{1,16})\\s*[,}]")]
    private static partial Regex RefHead();

    // A data frame's ref: 0 without one, the number for a positive whole one (to 2^53 - 1, as the relay reads it), null for anything else.
    private static long? DataRef(JsonElement root)
    {
        if (!root.TryGetProperty("ref", out var value))
            return 0;
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var reference) && reference is > 0 and <= (1L << 53) - 1 ? reference : null;
    }

    // ---- Relay to client ----

    /// <summary>A relay frame as JSON text, as the relay writes it.</summary>
    public static string Write(RelayFrame frame) => Write(json =>
    {
        switch (frame.Kind)
        {
            case RelayFrameKind.Welcome:
                json.WriteString("t", "welcome");
                json.WriteNumber("you", frame.Id);
                json.WriteStartArray("members");
                foreach (var member in frame.Members ?? [])
                {
                    json.WriteStartObject();
                    json.WriteNumber("id", member.Id);
                    json.WriteNumber("order", member.Order);
                    json.WriteEndObject();
                }
                json.WriteEndArray();
                json.WriteNumber("controller", frame.Controller);
                break;
            case RelayFrameKind.Joined:
                json.WriteString("t", "joined");
                json.WriteNumber("id", frame.Id);
                json.WriteNumber("order", frame.Order);
                break;
            case RelayFrameKind.Left:
                json.WriteString("t", "left");
                json.WriteNumber("id", frame.Id);
                break;
            case RelayFrameKind.Controller:
                json.WriteString("t", "controller");
                json.WriteNumber("id", frame.Id);
                break;
            case RelayFrameKind.ControlRequest:
                json.WriteString("t", "control-request");
                json.WriteNumber("from", frame.Id);
                break;
            case RelayFrameKind.ControlDeclined:
                json.WriteString("t", "control-declined");
                json.WriteNumber("by", frame.Id);
                break;
            case RelayFrameKind.Data:
                json.WriteString("t", "data");
                json.WriteNumber("from", frame.Id);
                json.WriteString("p", frame.Payload);
                break;
            case RelayFrameKind.Ack:
                json.WriteString("t", "ack");
                if (frame.Ref > 0)
                    json.WriteNumber("ref", frame.Ref);
                break;
            default:
                json.WriteString("t", "error");
                json.WriteString("code", frame.Code);
                json.WriteString("message", frame.Message);
                if (frame.Ref > 0)
                    json.WriteNumber("ref", frame.Ref);
                break;
        }
        json.WriteNumber("seq", frame.Seq);
    });

    /// <summary>A relay frame as a client reads it, or null for text that isn't one (unknown types included: a later relay may add some).</summary>
    public static RelayFrame? Read(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;
            var seq = Long(root, "seq") ?? 0;
            switch (Text(root, "t"))
            {
                case "welcome":
                    if (Int(root, "you") is not { } you || Int(root, "controller") is not { } controller ||
                        !root.TryGetProperty("members", out var list) || list.ValueKind != JsonValueKind.Array)
                        return null;
                    var members = new List<RelayMember>();
                    foreach (var member in list.EnumerateArray())
                        if (member.ValueKind == JsonValueKind.Object && Int(member, "id") is { } id && Long(member, "order") is { } order)
                            members.Add(new RelayMember(id, order));
                    return new RelayFrame(RelayFrameKind.Welcome, seq, you, Members: members, Controller: controller);
                case "joined":
                    return Int(root, "id") is { } joined && Long(root, "order") is { } joinedOrder ? new RelayFrame(RelayFrameKind.Joined, seq, joined, joinedOrder) : null;
                case "left":
                    return Int(root, "id") is { } left ? new RelayFrame(RelayFrameKind.Left, seq, left) : null;
                case "controller":
                    return Int(root, "id") is { } holder ? new RelayFrame(RelayFrameKind.Controller, seq, holder) : null;
                case "control-request":
                    return Int(root, "from") is { } asker ? new RelayFrame(RelayFrameKind.ControlRequest, seq, asker) : null;
                case "control-declined":
                    return Int(root, "by") is { } decliner ? new RelayFrame(RelayFrameKind.ControlDeclined, seq, decliner) : null;
                case "data":
                    return Int(root, "from") is { } from && Text(root, "p") is { } payload ? new RelayFrame(RelayFrameKind.Data, seq, from, Payload: payload) : null;
                case "ack":
                    return seq > 0 ? new RelayFrame(RelayFrameKind.Ack, seq, Ref: Long(root, "ref") ?? 0) : null;
                case "error":
                    return new RelayFrame(RelayFrameKind.Error, seq, Code: Text(root, "code") ?? "", Message: Text(root, "message") ?? "", Ref: Long(root, "ref") ?? 0);
                default:
                    return null;
            }
        }
        catch (Exception error) when (TogetherCodec.Unreadable(error))
        {
            return null;
        }
    }

    private static string Write(Action<Utf8JsonWriter> body, JsonWriterOptions options = default)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream, options))
        {
            json.WriteStartObject();
            body(json);
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? Int(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;

    // The relay's seq is about Date.now() * 1000: past an int.
    private static long? Long(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : null;
}
