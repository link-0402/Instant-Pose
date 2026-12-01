namespace InstantPose.Posing;

/// <summary>
/// The posing window's slot picker: which of an actor's skeletons (body, weapons, prop, ornament) can be posed, which one stays
/// chosen as they come and go, and how a slot's bones show. Pure; the offline tests compile this file.
/// </summary>
internal static class SlotChoice
{
    private static readonly SkeletonSlot[] All = Enum.GetValues<SkeletonSlot>();

    /// <summary>The slots the picker offers: the body always, every other slot that has a draw object now (<paramref name="present"/>).</summary>
    public static SkeletonSlot[] Offered(Func<SkeletonSlot, bool> present) => [.. All.Where(slot => slot == SkeletonSlot.Body || present(slot))];

    /// <summary>The slot to keep: <paramref name="chosen"/> while it is there, else the body (the weapon was put away).</summary>
    public static SkeletonSlot Keep(SkeletonSlot chosen, Func<SkeletonSlot, bool> present) =>
        chosen == SkeletonSlot.Body || Enum.IsDefined(chosen) && present(chosen) ? chosen : SkeletonSlot.Body;

    /// <summary>
    /// Whether the slot's skeleton hangs on another (Brio's <c>Skeleton.AttachedTo</c>): every slot but the body, as the weapons, the
    /// prop and the ornament are attached to the body. Its skeleton root then shows and can be posed (Brio's <c>Bone.IsHidden</c>).
    /// </summary>
    public static bool Attached(SkeletonSlot slot) => slot != SkeletonSlot.Body;

    /// <summary>
    /// Whether the category filter decides which of the slot's bones show. Only the body's: the other slots are picked on purpose, so
    /// all their bones show (Brio gates them behind its weapon, prop and ornament switches instead).
    /// </summary>
    public static bool Filtered(SkeletonSlot slot) => slot == SkeletonSlot.Body;

    public static string Label(SkeletonSlot slot) => slot switch
    {
        SkeletonSlot.MainHand => "Main hand",
        SkeletonSlot.OffHand => "Off hand",
        _ => slot.ToString(),
    };
}
