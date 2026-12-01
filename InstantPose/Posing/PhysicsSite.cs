namespace InstantPose.Posing;

/// <summary>What the physics-freeze site holds.</summary>
internal enum PhysicsSiteBytes
{
    /// <summary>The game's own instructions.</summary>
    Original,

    /// <summary>NOPs at both places: frozen, by us or another plugin.</summary>
    Frozen,

    /// <summary>Anything else: a game patch or another plugin changed the code; don't touch it.</summary>
    Unknown,
}

/// <summary>
/// The byte checks around the physics freeze patch (Brio's <c>PhysicsService</c>, signature from Anamnesis): four
/// bytes at the signature match and three bytes nine before it are replaced with NOPs. Only the exact game bytes are
/// patched, and only our own NOPs are put back. No game access: the offline tests compile this file.
/// </summary>
internal static class PhysicsSite
{
    public const string Signature = "0F 11 48 10 41 0F 10 44 24 ?? 0F 11 40 20 48 8B 46 28";

    /// <summary>How far before the match the second patch lies. It is outside the signature, so its bytes are checked too.</summary>
    public const int SecondOffset = -9;

    public const byte Nop = 0x90;

    /// <summary>The game's bytes at the match (a <c>movups [rax+10h], xmm1</c>).</summary>
    public static ReadOnlySpan<byte> OriginalAtMatch => [0x0F, 0x11, 0x48, 0x10];

    /// <summary>The game's bytes nine before the match (a <c>movups [rax], xmm0</c>).</summary>
    public static ReadOnlySpan<byte> OriginalBefore => [0x0F, 0x11, 0x00];

    public static PhysicsSiteBytes Classify(ReadOnlySpan<byte> atMatch, ReadOnlySpan<byte> before)
    {
        if (atMatch.SequenceEqual(OriginalAtMatch) && before.SequenceEqual(OriginalBefore))
            return PhysicsSiteBytes.Original;
        if (atMatch.Length == OriginalAtMatch.Length && before.Length == OriginalBefore.Length && AllNops(atMatch) && AllNops(before))
            return PhysicsSiteBytes.Frozen;
        return PhysicsSiteBytes.Unknown;
    }

    /// <summary>Patch only the game's own bytes.</summary>
    public static bool CanFreeze(PhysicsSiteBytes site) => site == PhysicsSiteBytes.Original;

    /// <summary>Restore only NOPs we wrote ourselves and that are still there.</summary>
    public static bool CanRevert(bool frozenByUs, PhysicsSiteBytes site) => frozenByUs && site == PhysicsSiteBytes.Frozen;

    private static bool AllNops(ReadOnlySpan<byte> bytes)
    {
        foreach (var b in bytes)
            if (b != Nop)
                return false;
        return true;
    }
}
