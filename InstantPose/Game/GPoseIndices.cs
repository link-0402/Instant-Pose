namespace InstantPose.Game;

/// <summary>
/// Which object-table indices hold GPose actors, and Brio's rules for which of them are tracked.
/// No game access: the offline tests compile this file.
/// </summary>
internal static class GPoseIndices
{
    /// <summary>
    /// The first tracked index. 200 is skipped as Brio skips it ("the special one"); 201 is the player's posed copy.
    /// </summary>
    public const int First = 201;

    /// <summary>
    /// The last tracked index: Brio's range (201 to 439, the client objects). Ktisis and the vault put the GPose
    /// copies at 201 to 242, so anything above 242 would be an actor another plugin spawned. The tracker logs
    /// which indices really get actors.
    /// </summary>
    public const int Last = 439;

    public static bool InRange(int index) => index is >= First and <= Last;

    /// <summary>
    /// Brio's attach rules (<c>EntityActorManager.AttachActor</c>): a character, not an ornament (an ornament
    /// is read as its owner's slot), inside the range. Brio also refuses 0 and 200, which the range leaves out.
    /// </summary>
    public static bool ShouldTrack(int index, bool isCharacter, bool isOrnament) => isCharacter && !isOrnament && InRange(index);

    /// <summary>The range as the debug view shows it.</summary>
    public static string RangeText { get; } = $"{First} to {Last}";
}
