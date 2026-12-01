namespace InstantPose.Posing;

/// <summary>What kind of body skeleton an actor has, told by marker bones.</summary>
[Flags]
internal enum SkeletonFlags
{
    None = 0,

    /// <summary>The tail bone <c>n_sippo_a</c> exists (Brio and Ktisis).</summary>
    Tail = 1 << 0,

    /// <summary>The IVCS little-finger bone <c>iv_ko_c_l</c> exists (Brio).</summary>
    Ivcs = 1 << 1,

    /// <summary>Dawntrail face by Brio's test: <c>j_f_bero_01</c> exists.</summary>
    DawntrailFaceBrio = 1 << 2,

    /// <summary>Dawntrail face by Ktisis's test: <c>j_f_face</c> exists.</summary>
    DawntrailFaceKtisis = 1 << 3,
}

/// <summary>Finds the marker bones by name. No game access: the offline tests compile this file.</summary>
internal static class SkeletonMarkers
{
    public const string Tail = "n_sippo_a";
    public const string Ivcs = "iv_ko_c_l";
    public const string DawntrailFaceBrio = "j_f_bero_01";
    public const string DawntrailFaceKtisis = "j_f_face";

    /// <summary>The flags for a skeleton whose visible bones have these names.</summary>
    public static SkeletonFlags Detect(IEnumerable<string> boneNames)
    {
        var flags = SkeletonFlags.None;
        foreach (var name in boneNames)
        {
            flags |= name switch
            {
                Tail => SkeletonFlags.Tail,
                Ivcs => SkeletonFlags.Ivcs,
                DawntrailFaceBrio => SkeletonFlags.DawntrailFaceBrio,
                DawntrailFaceKtisis => SkeletonFlags.DawntrailFaceKtisis,
                _ => SkeletonFlags.None,
            };
        }
        return flags;
    }

    /// <summary>One line naming every check and its answer, for the log.</summary>
    public static string Describe(SkeletonFlags flags) =>
        $"tail {YesNo(flags, SkeletonFlags.Tail)}, IVCS {YesNo(flags, SkeletonFlags.Ivcs)}, "
        + $"Dawntrail face by {DawntrailFaceBrio} {YesNo(flags, SkeletonFlags.DawntrailFaceBrio)}, "
        + $"by {DawntrailFaceKtisis} {YesNo(flags, SkeletonFlags.DawntrailFaceKtisis)}";

    private static string YesNo(SkeletonFlags flags, SkeletonFlags flag) => (flags & flag) != 0 ? "yes" : "no";
}
