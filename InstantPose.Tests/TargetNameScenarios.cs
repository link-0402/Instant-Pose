using System.Text;
using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The GPose target window's name (<see cref="TargetNames"/>): which text shows (the Actors list's name, "Actor N" for a player with the
/// hide setting on, else the game's), the UTF-8 cut at 63 bytes on a character's start, and the override and its end on a fake of the game's
/// function as disassembled (the name copied only when the target differs from the cached one), driven as the detour does: one cache reset
/// when we stop, none when we never wrote, none when the target changed by itself, and nothing written when the layout check fails.
/// </summary>
internal static class TargetNameScenarios
{
    public static void Run()
    {
        Scenarios.Run(TextRules);
        Scenarios.Run(CutAtCharacterStart);
        Scenarios.Run(ShortAndExact);
        Scenarios.Run(RenameShownThenCleared);
        Scenarios.Run(NoResetWithoutOverride);
        Scenarios.Run(TargetChangedByItself);
        Scenarios.Run(HideTurnedOff);
        Scenarios.Run(LayoutMoved);
        Scenarios.Run(LeftGPoseWhileOverriding);
    }

    private const nint You = 0x1000, Other = 0x2000;

    /// <summary>
    /// The game's function as disassembled: when the target isn't the cached one, the target's name is copied (a 0 byte without a target)
    /// and the target cached. The buffer is the game's 64 bytes.
    /// </summary>
    private sealed class FakeAgent
    {
        public readonly byte[] Buffer = new byte[TargetNames.BufferSize];
        public readonly Dictionary<nint, string> GameNames = new() { [You] = "Real Name", [Other] = "Other Player" };
        public nint Cache;
        public nint Target;
        // A patch that moved the fields: the game caches elsewhere, so the cache we read never holds the target.
        public bool Moved;
        public int Copies;

        public void Update()
        {
            if (Target == Cache)
                return;
            Array.Clear(Buffer);
            if (Target != 0)
                Encoding.UTF8.GetBytes(GameNames[Target]).CopyTo(Buffer, 0);
            Copies++;
            Cache = Target;
        }

        public nint CacheRead => Moved ? 0x7777 : Cache;

        public string Shown => TargetNames.Decode(Buffer);
    }

    /// <summary>The detour's steps: the reset asked for before the game's function, the game's function, then our text written.</summary>
    private sealed class Detour(FakeAgent game)
    {
        public readonly TargetNames Rules = new();
        public int Resets;

        public void Call(string? text)
        {
            if (Rules.Before(text, game.CacheRead == game.Target))
            {
                game.Cache = 0;
                Resets++;
            }
            game.Update();
            if (Rules.After(text, game.CacheRead == game.Target))
                TargetNames.Encode(text!).CopyTo(game.Buffer, 0);
        }
    }

    static void TextRules()
    {
        Assertions.Check(TargetNames.Text("Alice", false, true, 201) == "Alice", "a list name shows with the setting off");
        Assertions.Check(TargetNames.Text("Alice", true, true, 201) == "Alice", "a list name wins over Actor N");
        Assertions.Check(TargetNames.Text("Mount", false, false, 230) == "Mount", "a list name shows on a non-player too");
        Assertions.Check(TargetNames.Text(null, true, true, 201) == "Actor 1", "the player's copy, 201, is Actor 1");
        Assertions.Check(TargetNames.Text(null, true, true, 203) == "Actor 3", "203 is Actor 3");
        Assertions.Check(TargetNames.Text(null, true, true, GPoseIndices.Last) == $"Actor {GPoseIndices.Last - 200}", "the range's last index");
        Assertions.Check(TargetNames.Text(null, false, true, 201) == null, "the setting off leaves a player's name to the game");
        Assertions.Check(TargetNames.Text(null, true, false, 205) == null, "a non-player keeps its name with the setting on");
        Assertions.Check(TargetNames.Text(null, true, true, 200) == "Actor 0", "a player at 200 (your copy at a crowded spot) is Actor 0: 201 stays Actor 1");
        Assertions.Check(TargetNames.Text(null, true, true, 199) == null && TargetNames.Text(null, true, true, 0) == null,
            "an index below the GPose range is never Actor N");
        Assertions.Check(TargetNames.Text(null, true, true, GPoseIndices.Last + 1) == null, "nor one above it");
        Assertions.Check(ReferenceEquals(TargetNames.Text(null, true, true, 202), TargetNames.Text(null, true, true, 202)), "Actor N is made once per index");
    }

    /// <summary>Encodes, and checks the cut: at most 63 bytes, the 0 after, and a prefix of the text with no broken character.</summary>
    private static string CheckCut(string text, int expectedBytes, string what)
    {
        var bytes = TargetNames.Encode(text);
        var length = bytes.Length - 1;
        var decoded = TargetNames.Decode(bytes);
        Assertions.Check(length == expectedBytes, $"{what}: cut to {expectedBytes} bytes (got {length})");
        Assertions.Check(bytes[^1] == 0 && Array.IndexOf(bytes, (byte)0) == length, $"{what}: one 0 at the end");
        Assertions.Check(text.StartsWith(decoded, StringComparison.Ordinal) && !decoded.Contains('�'), $"{what}: a clean prefix of the text");
        return decoded;
    }

    static void CutAtCharacterStart()
    {
        // 35 two-byte characters, 70 bytes: byte 63 falls inside the 32nd, so 31 are kept.
        Assertions.Check(CheckCut(new string('é', 35), 62, "two-byte").Length == 31, "two-byte: 31 characters kept");
        // An ASCII start moves the boundary: 2 + 2 * 30 = 62, the 31st é would end at 64.
        CheckCut("ab" + new string('é', 34), 62, "ASCII then two-byte");
        // Three-byte characters land on 63 exactly.
        Assertions.Check(CheckCut(new string('あ', 24), 63, "three-byte").Length == 21, "three-byte: 21 characters kept");
        // One ASCII byte first: 1 + 3 * 20 = 61, the 21st would end at 64.
        CheckCut("a" + new string('あ', 24), 61, "ASCII then three-byte");
        // Four-byte characters (a surrogate pair each): 15 kept, 60 bytes.
        var emoji = string.Concat(Enumerable.Repeat("\U0001F600", 20));
        Assertions.Check(CheckCut(emoji, 60, "four-byte").Length == 30, "four-byte: 15 whole pairs kept");
        // Mixed, 69 bytes: "Actor " (6) then seven runs of a two-, three- and four-byte character (9 each); the seventh run's é ends at
        // 62 and its あ would end at 65.
        CheckCut("Actor " + string.Concat(Enumerable.Repeat("éあ\U0001F600", 7)), 62, "mixed");
    }

    static void ShortAndExact()
    {
        Assertions.Check(TargetNames.Encode("Alice") is [(byte)'A', (byte)'l', (byte)'i', (byte)'c', (byte)'e', 0], "a short name is its bytes and a 0");
        Assertions.Check(TargetNames.Encode("") is [0], "an empty one is the 0 alone");
        CheckCut(new string('x', 63), 63, "63 ASCII");
        CheckCut(new string('x', 64), 63, "64 ASCII");
        Assertions.Check(TargetNames.Decode(new byte[] { (byte)'H', (byte)'i', 0, (byte)'x' }) == "Hi", "the decode stops at the 0");
        Assertions.Check(TargetNames.Decode(Encoding.UTF8.GetBytes("no zero")) == "no zero", "and takes all without one");
    }

    static void RenameShownThenCleared()
    {
        var game = new FakeAgent { Target = You };
        var detour = new Detour(game);
        detour.Call(null);
        Assertions.Check(game.Shown == "Real Name" && game.Copies == 1, "the game's name shows before any rename");

        detour.Call("Alice");
        Assertions.Check(game.Shown == "Alice" && detour.Rules.Overriding, "the rename shows from the next call");
        Assertions.Check(game.Copies == 1, "the game didn't copy again: same target");
        detour.Call("Alice");
        detour.Call("Bob");
        Assertions.Check(game.Shown == "Bob", "a new rename shows at once");

        // The rename cleared: the game wouldn't copy (same target), so the cache is reset once.
        detour.Call(null);
        Assertions.Check(detour.Resets == 1 && game.Shown == "Real Name" && game.Copies == 2, "clearing the rename asks for one reset and the real name is back");
        detour.Call(null);
        detour.Call(null);
        Assertions.Check(detour.Resets == 1 && game.Copies == 2 && !detour.Rules.Overriding, "and never again");

        // Without the reset the buffer would keep ours: the fix is what brings the name back.
        var stale = new FakeAgent { Target = You };
        var rules = new TargetNames();
        stale.Update();
        rules.After("Alice", true);
        TargetNames.Encode("Alice").CopyTo(stale.Buffer, 0);
        stale.Update();
        Assertions.Check(stale.Shown == "Alice", "the game alone leaves our text after we stop");
    }

    static void NoResetWithoutOverride()
    {
        var game = new FakeAgent { Target = You };
        var detour = new Detour(game);
        for (var i = 0; i < 5; i++)
            detour.Call(null);
        game.Target = Other;
        detour.Call(null);
        Assertions.Check(detour.Resets == 0 && game.Cache == Other && game.Shown == "Other Player", "no reset when we never wrote");
    }

    static void TargetChangedByItself()
    {
        var game = new FakeAgent { Target = You };
        var detour = new Detour(game);
        detour.Call("Alice");
        // A new target we don't name: the game copies its name by itself.
        game.Target = Other;
        detour.Call(null);
        Assertions.Check(detour.Resets == 0 && game.Shown == "Other Player" && !detour.Rules.Overriding, "a target change needs no reset");
        // Back to the renamed one: ours again, the real name never shown after the game's copy.
        game.Target = You;
        detour.Call("Alice");
        Assertions.Check(game.Shown == "Alice" && game.Copies == 3, "back on the renamed target, ours is written over the game's copy");
        // From one named target to another: the second's text.
        game.GameNames[0x3000] = "Third";
        game.Target = 0x3000;
        detour.Call("Actor 3");
        Assertions.Check(game.Shown == "Actor 3" && detour.Resets == 0, "a named target to another named one writes the new text");
    }

    static void HideTurnedOff()
    {
        var game = new FakeAgent { Target = You };
        var detour = new Detour(game);
        var label = TargetNames.Text(null, true, true, 201);
        detour.Call(label);
        Assertions.Check(game.Shown == "Actor 1", "the hide setting shows Actor 1 on the player's copy");
        detour.Call(TargetNames.Text(null, false, true, 201));
        Assertions.Check(detour.Resets == 1 && game.Shown == "Real Name", "turning it off resets once and the name is back");
    }

    static void LayoutMoved()
    {
        var game = new FakeAgent { Target = You, Moved = true };
        var detour = new Detour(game);
        detour.Call("Alice");
        Assertions.Check(game.Shown == "Real Name" && !detour.Rules.Overriding, "with the fields moved nothing is written");
        detour.Call(null);
        Assertions.Check(detour.Resets == 0 && game.Cache == You, "and no reset is written either");
    }

    static void LeftGPoseWhileOverriding()
    {
        var game = new FakeAgent { Target = You };
        var detour = new Detour(game);
        detour.Call("Alice");
        // GPose ends and comes back with the player's copy at the same address; the rename went with the session. The detour's first call
        // after (its text null) still finds ours in the buffer and resets once.
        detour.Call(null);
        Assertions.Check(detour.Resets == 1 && game.Shown == "Real Name", "the first call without our text after GPose brings the name back");
    }
}
