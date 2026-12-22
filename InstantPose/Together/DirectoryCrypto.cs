using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace InstantPose.Together;

/// <summary>
/// A character's tag in the party and friends directory (gpose-together-map section 3.15): the first 16 bytes of HMAC-SHA256 over the content id
/// as 8 bytes little-endian, keyed with UTF-8 <c>InstantPose.Together.presence.v1</c>, as 32 lowercase hex characters. The relay sees only tags,
/// never content ids or names. No game access: the offline tests compile this file.
/// </summary>
internal static class PresenceTags
{
    /// <summary>The HMAC key of the tags and the HKDF salt of the pair keys.</summary>
    public static readonly byte[] Salt = Encoding.UTF8.GetBytes("InstantPose.Together.presence.v1");

    public static string Tag(ulong contentId)
    {
        Span<byte> id = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(id, contentId);
        return Convert.ToHexStringLower(HMACSHA256.HashData(Salt, id).AsSpan(0, 16));
    }
}

/// <summary>
/// A character's ECDH P-256 key pair (section 3.15): its public key as base64 SubjectPublicKeyInfo DER, and each pair's key, HKDF-SHA256 over the
/// raw ECDH secret, salted with <see cref="PresenceTags.Salt"/>, info <c>pair:&lt;lower tag&gt;:&lt;higher tag&gt;</c> (ordinal order), 32 bytes for
/// a <see cref="PayloadCrypto"/>. A fresh pair, or one kept by <see cref="PresenceBook"/>. No game access: the offline tests compile this file.
/// </summary>
internal sealed class PresenceKeys : IDisposable
{
    private readonly ECDiffieHellman own;

    public PresenceKeys()
        : this(ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256))
    {
    }

    private PresenceKeys(ECDiffieHellman own)
    {
        this.own = own;
        PublicKey = Convert.ToBase64String(own.ExportSubjectPublicKeyInfo());
    }

    /// <summary>A pair kept with <see cref="Save"/>, or null when the text isn't a P-256 one.</summary>
    public static PresenceKeys? Load(string saved)
    {
        var own = ECDiffieHellman.Create();
        try
        {
            own.ImportPkcs8PrivateKey(Convert.FromBase64String(saved), out _);
            if (own.KeySize == 256)
                return new PresenceKeys(own);
        }
        catch (Exception error) when (error is CryptographicException or FormatException or NotSupportedException)
        {
        }
        own.Dispose();
        return null;
    }

    /// <summary>The private key as base64 PKCS #8, to be kept; null when the system gives none out (Wine may not).</summary>
    public string? Save()
    {
        try
        {
            return Convert.ToBase64String(own.ExportPkcs8PrivateKey());
        }
        catch (Exception error) when (error is CryptographicException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Yours as the relay hands it out.</summary>
    public string PublicKey { get; }

    /// <summary>The key you and the tag <paramref name="other"/> share, from its public key <paramref name="otherKey"/>; null when that isn't a P-256 key.</summary>
    public byte[]? PairKey(string ownTag, string other, string otherKey)
    {
        try
        {
            using var theirs = ECDiffieHellman.Create();
            theirs.ImportSubjectPublicKeyInfo(Convert.FromBase64String(otherKey), out _);
            if (theirs.KeySize != 256)
                return null;
            return PairKey(own.DeriveRawSecretAgreement(theirs.PublicKey), ownTag, other);
        }
        catch (Exception error) when (error is CryptographicException or FormatException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>A pair's key from its raw ECDH secret and its two tags, in either order.</summary>
    public static byte[] PairKey(byte[] secret, string a, string b)
    {
        var (low, high) = string.CompareOrdinal(a, b) <= 0 ? (a, b) : (b, a);
        return HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 32, PresenceTags.Salt, Encoding.UTF8.GetBytes($"pair:{low}:{high}"));
    }

    public void Dispose() => own.Dispose();
}

/// <summary>
/// A message sealed between two tags (section 3.15), <c>{"v":1,"k":...}</c>: <c>knock</c> (let me into your lobby), <c>code</c> (the answer to
/// a knock let in), <c>invite</c> (both with the lobby's display code) and <c>no</c> (why: <see cref="NotInLobby"/>, <see cref="Full"/>,
/// <see cref="Declined"/>). <c>from</c> is the sender's tag: the pair's key is the same both ways, so without it your own message sent back to
/// you would read as theirs (null from an older version).
/// </summary>
internal sealed record DirectoryMessage(string Kind, string? Code = null, string? Why = null, string? From = null)
{
    public const string Knock = "knock", Answer = "code", Invite = "invite", No = "no";

    public const string NotInLobby = "not-in-lobby", Full = "full", Declined = "declined";
}

/// <summary>
/// The sealed messages' JSON (section 3.15). <see cref="Decode"/> answers null for what isn't a version 1 message of a kind this version knows,
/// a code that isn't a lobby code, and a <c>no</c> without a reason it knows. No game access: the offline tests compile this file.
/// </summary>
internal static class DirectoryMessages
{
    public static byte[] Encode(DirectoryMessage message)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteNumber("v", 1);
            json.WriteString("k", message.Kind);
            if (message.Code != null)
                json.WriteString("code", message.Code);
            if (message.Why != null)
                json.WriteString("why", message.Why);
            if (message.From != null)
                json.WriteString("from", message.From);
            json.WriteEndObject();
        }
        return stream.ToArray();
    }

    public static DirectoryMessage? Decode(ReadOnlySpan<byte> utf8)
    {
        try
        {
            using var document = JsonDocument.Parse(utf8.ToArray());
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("v", out var version) || version.ValueKind != JsonValueKind.Number ||
                !version.TryGetInt32(out var v) || v != 1)
                return null;
            var (code, from) = (Text(root, "code"), Text(root, "from"));
            return Text(root, "k") switch
            {
                DirectoryMessage.Knock => new DirectoryMessage(DirectoryMessage.Knock, From: from),
                DirectoryMessage.Answer when LobbyCode.Parse(code) != null => new DirectoryMessage(DirectoryMessage.Answer, code, From: from),
                DirectoryMessage.Invite when LobbyCode.Parse(code) != null => new DirectoryMessage(DirectoryMessage.Invite, code, From: from),
                DirectoryMessage.No when Text(root, "why") is DirectoryMessage.NotInLobby or DirectoryMessage.Full or DirectoryMessage.Declined =>
                    new DirectoryMessage(DirectoryMessage.No, Why: Text(root, "why"), From: from),
                _ => null,
            };
        }
        catch (Exception error) when (TogetherCodec.Unreadable(error))
        {
            return null;
        }
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
