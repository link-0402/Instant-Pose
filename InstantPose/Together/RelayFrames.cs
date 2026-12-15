using System.Text;
using System.Text.Json;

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
    Error,
}

/// <summary>A lobby member as the relay lists it: its id and its join order (lower joined earlier).</summary>
internal readonly record struct RelayMember(int Id, long Order);

/// <summary>
/// One frame from the relay. <see cref="Id"/> is the frame's member: <c>you</c> for a welcome, the member who joined, left, took the role, asked
/// for it (<c>from</c>), declined (<c>by</c>) or sent the data (<c>from</c>, stamped by the relay).
/// </summary>
internal sealed record RelayFrame(RelayFrameKind Kind, long Seq = 0, int Id = 0, long Order = 0, IReadOnlyList<RelayMember>? Members = null,
    int Controller = 0, string? Payload = null, string? Code = null, string? Message = null);

/// <summary>A client's control request (gpose-together-map section 3.9).</summary>
internal enum ControlOp
{
    Request,
    Answer,
    Give,
}

/// <summary>One frame from a client, as the relay reads it: <c>data</c> (with <see cref="To"/> for one member) or <c>control</c>.</summary>
internal sealed record ClientFrame(bool Data, string? Payload = null, int? To = null, ControlOp? Op = null, bool? Accept = null);

/// <summary>
/// The relay's JSON text frames, both ways (gpose-together-map section 3.9): what a client writes and the relay reads, and what the relay writes
/// and a client reads. The WebSocket transport and the loopback relay share them, so the offline tests run the real framing. Every reader answers
/// null for a frame it can't read rather than throwing. No game access: the offline tests compile this file.
/// </summary>
internal static class RelayFrames
{
    /// <summary>The largest frame text the relay takes.</summary>
    public const int MaxFrameBytes = 65_536;

    /// <summary>The keep-alive the client sends and the relay answers with <see cref="Pong"/>, as bare text.</summary>
    public const string Ping = "ping", Pong = "pong";

    // ---- Client to relay ----

    /// <summary><c>{"t":"data","p":...}</c>, to every other member or, with <paramref name="to"/>, to that one.</summary>
    public static string Data(string payload, int? to = null) => Write(json =>
    {
        json.WriteString("t", "data");
        json.WriteString("p", payload);
        if (to is { } member)
            json.WriteNumber("to", member);
    });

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
                    return Text(root, "p") is { } payload && !badTo ? new ClientFrame(true, payload, to) : null;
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
        catch (JsonException)
        {
            return null;
        }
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
            default:
                json.WriteString("t", "error");
                json.WriteString("code", frame.Code);
                json.WriteString("message", frame.Message);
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
                case "error":
                    return new RelayFrame(RelayFrameKind.Error, seq, Code: Text(root, "code") ?? "", Message: Text(root, "message") ?? "");
                default:
                    return null;
            }
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Write(Action<Utf8JsonWriter> body)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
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
