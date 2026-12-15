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

    /// <summary>Whether the buffer holds our text: we wrote it on a call and the game hasn't copied a name since.</summary>
    public bool Overriding { get; private set; }

    /// <summary>
    /// The text to show for the GPose target, or null for the game's: <paramref name="listName"/> (the Actors list's name), else, with
    /// <paramref name="hidePlayerNames"/> on, "Actor N" for a player character in the GPose range, counted from the player's copy (201 is Actor 1).
    /// </summary>
    public static string? Text(string? listName, bool hidePlayerNames, bool isPlayer, int objectIndex) =>
        listName ?? ShownNames.Hidden(hidePlayerNames, isPlayer, objectIndex);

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

/// <summary>
/// The name every list and picker shows for an actor (p8-map decision 9, the Hide player names setting, off by default): the Actors list's
/// name when it has one, else, with the setting on, a neutral label for a player character, else the game's name. Only player characters
/// are hidden; an NPC's, a minion's or a mount's name is the game's own. A GPose actor's label is the target window's "Actor N", numbered by
/// object index (201 is Actor 1), so it stays the same in every list and while other actors come and go. An actor from the world is
/// "Player" and its object index. For the UI only: files take <see cref="SceneNames"/>, never these. No game access: the offline tests
/// compile this file.
/// </summary>
internal static class ShownNames
{
    public const string HiddenIdentity = "a player (name hidden)";

    // "Actor N" for each index in the GPose range, made once.
    private static readonly string?[] ActorLabels = new string?[GPoseIndices.Count];

    /// <summary>
    /// "Actor N" for a GPose actor while its name is hidden (<see cref="GPoseIndices.Number"/>: 201 is Actor 1, 200 Actor 0): a player character
    /// in the GPose range with the setting on; else null.
    /// </summary>
    public static string? Hidden(bool hide, bool isPlayer, int objectIndex)
    {
        if (!hide || !isPlayer || !GPoseIndices.InRange(objectIndex))
            return null;
        return ActorLabels[objectIndex - GPoseIndices.Special] ??= $"Actor {GPoseIndices.Number(objectIndex)}";
    }

    /// <summary>The game's name as the lists show it: hidden as "Actor N" (<see cref="Hidden"/>), else as it is.</summary>
    public static string Game(string gameName, bool hide, bool isPlayer, int objectIndex) => Hidden(hide, isPlayer, objectIndex) ?? gameName;

    /// <summary>The name a list shows: <paramref name="rename"/> (the Actors list's), else <see cref="Game"/>.</summary>
    public static string Of(string? rename, string gameName, bool hide, bool isPlayer, int objectIndex) =>
        rename ?? Game(gameName, hide, isPlayer, objectIndex);

    /// <summary>An actor picker's entry (the Pose and Appearance picker, the orbit and gaze targets): the shown name and the object index.</summary>
    public static string Picker(string? rename, string gameName, bool hide, bool isPlayer, int objectIndex) =>
        $"{Of(rename, gameName, hide, isPlayer, objectIndex)} ({objectIndex})";

    /// <summary>An actor from the world (Add from the world): "Player" and its object index for a player with the setting on, else its name.</summary>
    public static string World(string name, WorldKind kind, int objectIndex, bool hide) =>
        hide && kind == WorldKind.Pc ? $"Player {objectIndex}" : name.Length > 0 ? name : "(no name)";

    /// <summary>The player Glamourer and Customize+ keep an actor's state under: <see cref="HiddenIdentity"/> with the setting on.</summary>
    public static string Identity(string name, bool hide) => hide ? HiddenIdentity : name;
}
