using System.Text;

namespace InstantPose.Game;

/// <summary>
/// The name the game's GPose target window shows, decided without the game. Ktisis's design (<c>Scene/Modules/GroupPoseModule.cs</c>,
/// <c>UpdateGposeTarNameDetour</c>, and <c>Common/Extensions/GameObjectEx.cs</c>, <c>GetNameOrFallback</c>, GPL-3.0): the Actors list's name
/// for a tracked target, else "Actor N" for a player character while the hide setting is on, else the game's own. The game copies the
/// target's name into its 64-byte UTF-8 buffer only when the target changes, so our text stays there after we stop; <see cref="Before"/> then
/// asks once for the game's cache of the last target to be cleared, so it copies the real name again. No game access: the offline tests
/// compile this file.
/// </summary>
internal sealed class TargetNames
{
    /// <summary>The game's name buffer: 64 bytes of UTF-8, the terminating 0 included.</summary>
    public const int BufferSize = 64;

    public const int MaxBytes = BufferSize - 1;

    // "Actor N" for each index in the GPose range, made once.
    private static readonly string?[] ActorLabels = new string?[GPoseIndices.Last - GPoseIndices.First + 1];

    /// <summary>Whether the buffer holds our text: we wrote it on a call and the game hasn't copied a name since.</summary>
    public bool Overriding { get; private set; }

    /// <summary>
    /// The text to show for the GPose target, or null for the game's: <paramref name="listName"/> (the Actors list's name), else, with
    /// <paramref name="hidePlayerNames"/> on, "Actor N" for a player character in the GPose range, counted from the player's copy (201 is Actor 1).
    /// </summary>
    public static string? Text(string? listName, bool hidePlayerNames, bool isPlayer, int objectIndex)
    {
        if (listName != null)
            return listName;
        if (!hidePlayerNames || !isPlayer || !GPoseIndices.InRange(objectIndex))
            return null;
        var slot = objectIndex - GPoseIndices.First;
        return ActorLabels[slot] ??= $"Actor {slot + 1}";
    }

    /// <summary>
    /// Before the game's function, with the text for its target now and whether the game's cache of the last target holds that target (false
    /// too when a patch moved the fields). True when we stop overriding and the cache holds the target: the caller clears the cache so the game
    /// copies the real name again. When the cache holds another target the game copies by itself, so nothing is asked.
    /// </summary>
    public bool Before(string? text, bool cacheIsTarget)
    {
        if (!Overriding || text != null)
            return false;
        Overriding = false;
        return cacheIsTarget;
    }

    /// <summary>After the game's function: whether to write <paramref name="text"/>, only while the cache holds the target (the layout check).</summary>
    public bool After(string? text, bool cacheIsTarget)
    {
        Overriding = text != null && cacheIsTarget;
        return Overriding;
    }

    /// <summary>The text as the buffer takes it: UTF-8 cut to at most <see cref="MaxBytes"/> bytes at the start of a character, then the 0.</summary>
    public static byte[] Encode(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var length = bytes.Length;
        if (length > MaxBytes)
        {
            length = MaxBytes;
            // The first byte left out is a continuation byte (10xxxxxx): its character goes too.
            while (length > 0 && (bytes[length] & 0xC0) == 0x80)
                length--;
        }
        var buffer = new byte[length + 1];
        bytes.AsSpan(0, length).CopyTo(buffer);
        return buffer;
    }

    /// <summary>The buffer's text: its bytes up to the first 0 (all of them without one), as UTF-8.</summary>
    public static string Decode(ReadOnlySpan<byte> buffer)
    {
        var end = buffer.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? buffer : buffer[..end]);
    }
}
