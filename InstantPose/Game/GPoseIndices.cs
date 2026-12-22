namespace InstantPose.Game;

/// <summary>
/// Which object-table indices hold GPose actors, and Brio's rules for which of them are tracked.
/// No game access: the offline tests compile this file.
/// </summary>
internal static class GPoseIndices
{
    /// <summary>
    /// The lowest tracked index. Brio skips it ("the special one"), and it is usually a nameless EventNpc, which stays out; but at a crowded
    /// spot the game puts the player's posed copy here (measured 2026-12-15), so a player character at 200 is tracked (<see cref="ShouldTrack"/>).
    /// </summary>
    public const int Special = 200;

    /// <summary>
    /// The player's posed copy's usual index: the fallback when it can't be found (<see cref="YourCopy"/>), and where the "Actor N" numbering
    /// counts from (<see cref="Number"/>). The copy itself is found at runtime: it isn't always here.
    /// </summary>
    public const int First = 201;

    /// <summary>
    /// The last tracked index: Brio's range (201 to 439, the client objects). Ktisis and the vault put the GPose
    /// copies at 201 to 242, so anything above 242 would be an actor another plugin spawned. The tracker logs
    /// which indices really get actors.
    /// </summary>
    public const int Last = 439;

    /// <summary>How many indices the range holds, for tables by index (<c>index - Special</c>).</summary>
    public const int Count = Last - Special + 1;

    public static bool InRange(int index) => index is >= Special and <= Last;

    /// <summary>
    /// Brio's attach rules (<c>EntityActorManager.AttachActor</c>): a character, not an ornament (an ornament
    /// is read as its owner's slot), inside the range; at <see cref="Special"/> only a player character. Brio also refuses 0, which the range
    /// leaves out. Ours besides: one without a name is another plugin's prop on a character object (Slappy &amp; Grabby's leashes and fluids), not
    /// an actor. GPose's copies and every plugin's spawns have a name; a mount or minion may have none, and is tracked all the same.
    /// </summary>
    public static bool ShouldTrack(int index, bool isCharacter, bool isOrnament, bool isPlayer, bool isNamed = true, bool isMountOrMinion = false) =>
        isCharacter && !isOrnament && InRange(index) && (index != Special || isPlayer) && (isNamed || isMountOrMinion);

    /// <summary>
    /// The number "Actor N" gives a GPose index, as the target window counts: 201 is Actor 1, so a name saved before 200 was tracked keeps its
    /// number, and 200 is Actor 0.
    /// </summary>
    public static int Number(int index) => index - First + 1;

    /// <summary>The range as the debug view shows it.</summary>
    public static string RangeText { get; } = $"{Special} to {Last}";
}
