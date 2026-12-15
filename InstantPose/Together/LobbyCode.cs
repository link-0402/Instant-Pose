using System.Security.Cryptography;
using System.Text;

namespace InstantPose.Together;

/// <summary>What a lobby code gives (gpose-together-map section 3.9): the id the relay knows the lobby by, and the payloads' AES-256-GCM key.</summary>
internal sealed record LobbyKeys(string LobbyId, byte[] PayloadKey);

/// <summary>
/// GPose Together's joining code (gpose-together-map section 3.9): 16 random bytes written as 26 Crockford base32 characters, most significant
/// bit first, the last character's two spare bits zero, shown in groups <c>XXXXX-XXXXX-XXXXX-XXXXX-XXXXXX</c>. Reading one ignores dashes, spaces
/// and case, and reads I and L as 1 and O as 0. HKDF-SHA256 over the code's bytes, salted with <c>InstantPose.Together.v1</c>, gives the lobby id
/// (info <c>lobby-id</c>, 16 bytes as 32 lowercase hex characters) and the payload key (info <c>payload-key</c>, 32 bytes): the relay sees
/// neither the code nor the key. No game access: the offline tests compile this file.
/// </summary>
internal static class LobbyCode
{
    public const int Bytes = 16, Characters = 26;

    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    private static readonly byte[] Salt = Encoding.UTF8.GetBytes("InstantPose.Together.v1");

    /// <summary>A new code's bytes, from the system's random source.</summary>
    public static byte[] New() => RandomNumberGenerator.GetBytes(Bytes);

    /// <summary>The code's 26 characters, ungrouped.</summary>
    public static string Encode(ReadOnlySpan<byte> code)
    {
        if (code.Length != Bytes)
            throw new ArgumentException($"A lobby code is {Bytes} bytes.", nameof(code));
        var text = new StringBuilder(Characters);
        int value = 0, bits = 0;
        foreach (var b in code)
        {
            value = (value << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                text.Append(Alphabet[(value >> (bits - 5)) & 31]);
                bits -= 5;
            }
            value &= (1 << bits) - 1;
        }
        // 128 bits leave 3: the last character holds them and two zero bits.
        text.Append(Alphabet[(value << (5 - bits)) & 31]);
        return text.ToString();
    }

    /// <summary>The code as shown and typed: <c>XXXXX-XXXXX-XXXXX-XXXXX-XXXXXX</c>.</summary>
    public static string Display(ReadOnlySpan<byte> code)
    {
        var text = Encode(code);
        return $"{text[..5]}-{text[5..10]}-{text[10..15]}-{text[15..20]}-{text[20..]}";
    }

    /// <summary>
    /// The code's bytes from what the user typed or pasted (dashes, spaces and case ignored; I and L read as 1, O as 0), or null when it isn't
    /// 26 base32 characters or the last one carries bits a code never has (a typo).
    /// </summary>
    public static byte[]? Parse(string? text)
    {
        if (text == null)
            return null;
        var code = new byte[Bytes];
        int value = 0, bits = 0, read = 0, written = 0;
        foreach (var c in text)
        {
            if (c is '-' or ' ' or '\t')
                continue;
            if (Digit(c) is not { } digit || ++read > Characters)
                return null;
            value = (value << 5) | digit;
            bits += 5;
            if (bits >= 8)
            {
                code[written++] = (byte)(value >> (bits - 8));
                bits -= 8;
                value &= (1 << bits) - 1;
            }
        }
        // Two spare bits are left, and they are zero in every code made here.
        return read == Characters && value == 0 ? code : null;
    }

    /// <summary>The lobby id and payload key the code gives.</summary>
    public static LobbyKeys Keys(ReadOnlySpan<byte> code)
    {
        if (code.Length != Bytes)
            throw new ArgumentException($"A lobby code is {Bytes} bytes.", nameof(code));
        var id = HKDF.DeriveKey(HashAlgorithmName.SHA256, code.ToArray(), 16, Salt, Encoding.UTF8.GetBytes("lobby-id"));
        var key = HKDF.DeriveKey(HashAlgorithmName.SHA256, code.ToArray(), 32, Salt, Encoding.UTF8.GetBytes("payload-key"));
        return new LobbyKeys(Convert.ToHexStringLower(id), key);
    }

    private static int? Digit(char c)
    {
        c = char.ToUpperInvariant(c);
        c = c switch
        {
            'I' or 'L' => '1',
            'O' => '0',
            _ => c,
        };
        var index = Alphabet.IndexOf(c);
        return index >= 0 ? index : null;
    }
}

/// <summary>
/// A payload sealed with the lobby's key (gpose-together-map section 3.9): AES-256-GCM with a random 12-byte nonce and no associated data, laid
/// out as <c>nonce || ciphertext || tag(16)</c> and sent in base64. No game access: the offline tests compile this file.
/// </summary>
internal sealed class PayloadCrypto(byte[] key) : IDisposable
{
    public const int NonceBytes = 12, TagBytes = 16;

    private readonly AesGcm aes = new(key, TagBytes);

    /// <summary><paramref name="plaintext"/> sealed, in base64.</summary>
    public string Seal(ReadOnlySpan<byte> plaintext)
    {
        var sealedBytes = new byte[NonceBytes + plaintext.Length + TagBytes];
        var nonce = sealedBytes.AsSpan(0, NonceBytes);
        RandomNumberGenerator.Fill(nonce);
        aes.Encrypt(nonce, plaintext, sealedBytes.AsSpan(NonceBytes, plaintext.Length), sealedBytes.AsSpan(NonceBytes + plaintext.Length));
        return Convert.ToBase64String(sealedBytes);
    }

    /// <summary>The plaintext of a sealed payload, or null when it isn't base64, is too short, or doesn't open with this key.</summary>
    public byte[]? Open(string? base64)
    {
        if (base64 == null)
            return null;
        byte[] sealedBytes;
        try
        {
            sealedBytes = Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            return null;
        }
        if (sealedBytes.Length < NonceBytes + TagBytes)
            return null;
        var length = sealedBytes.Length - NonceBytes - TagBytes;
        var plaintext = new byte[length];
        try
        {
            aes.Decrypt(sealedBytes.AsSpan(0, NonceBytes), sealedBytes.AsSpan(NonceBytes, length), sealedBytes.AsSpan(NonceBytes + length), plaintext);
        }
        catch (AuthenticationTagMismatchException)
        {
            return null;
        }
        return plaintext;
    }

    public void Dispose() => aes.Dispose();
}
