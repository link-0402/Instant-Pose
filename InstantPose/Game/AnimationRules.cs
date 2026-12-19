using System.Buffers.Binary;
using System.Collections.Immutable;

namespace InstantPose.Game;

/// <summary>What a playback does on a tick of its actor's redraw (<see cref="AnimationRules.Redraw"/>).</summary>
internal enum RedrawStep : byte
{
    /// <summary>Nothing to do: no redraw.</summary>
    None,

    /// <summary>The body went: the actor's own base and mode go back before the game plays the held timeline on the new body.</summary>
    Release,

    /// <summary>Released, and the body isn't back yet.</summary>
    Wait,

    /// <summary>The body is back: the released timeline plays again, checked against the new skeleton.</summary>
    Resume,
}

/// <summary>
/// The Animation window's rules, from Instant Edit's <c>Services/Animations/Preview/AnimationPreviewStore.cs</c> (<c>AnimationPreviewRules</c>),
/// <c>Services/Animations/AnimationCatalog.cs</c> (the body PAP paths a timeline loads), <c>Services/Animations/AnimationSkeleton.cs</c>
/// (<c>TracksFit</c>), <c>Services/Animations/AnimationDependencies.cs</c> (<c>SafeGamePath</c>) and <c>Services/Animations/AnimationPap.cs</c>
/// (the PAP envelope, after VFXEditor). No game access: the offline tests compile this file.
/// </summary>
internal static class AnimationRules
{
    /// <summary>The first object index GPose actors take; the world's characters below it outlive GPose and are never played on.</summary>
    public const int FirstGPoseIndex = 200;

    /// <summary>The standing idle, which a stop plays when the actor had no base timeline of its own.</summary>
    public const ushort IdleTimeline = 3;

    /// <summary>The Speed slider's range: 10 % to 200 %.</summary>
    public const float MinSpeed = .1f, MaxSpeed = 2f;

    public const string NotInGPose = "Animations play only in GPose. Enter GPose first.";
    public const string Gone = "This actor is gone.";
    public const string WorldActor = "Only GPose actors can play animations.";
    public const string Mounted = "This actor is mounted. Dismount, then play again.";
    public const string NotDrawn = "This actor isn't drawn yet. Wait for it to appear, then play again.";
    public const string SkeletonTooSmall = "This actor's skeleton lacks bones this animation moves. Playing it could crash the game.";
    public const string StillFrozen = "This actor's motion couldn't be unfrozen. Unfreeze it, then play again.";
    public const string NotHuman = "Animations play only on human actors.";
    public const string StartFailed = "This animation couldn't start on this actor.";

    /// <summary>The line under a GPose Together member's actor in the Animation window, which only they play (null: their name is unknown).</summary>
    public static string PlayedBy(string? member) => string.IsNullOrEmpty(member) ? "Played by another member" : $"Played by {member}";

    /// <summary>A PAP file's size limit, as Instant Edit's <c>AnimationPap.MaxFileSize</c>.</summary>
    public const int MaxPapSize = 256 * 1024 * 1024;

    // The PAP header: magic and version (8), count (2), model ID (2), type and variant (1 each), then three int32 offsets: info, Havok, timeline.
    private const int PapHeaderSize = 26, InfoOffsetField = 14, HavokOffsetField = 18, TimelineOffsetField = 22, PapEntrySize = 40;

    private const string FacialPrefix = "facial/pose/";

    /// <summary>
    /// The normal movement rows (outside battle stance), by name. They share two PAPs: move_a holds the forward walk and run, the back walk,
    /// sprint and the jump; move_b the side steps and the turns.
    /// </summary>
    public static readonly IReadOnlyDictionary<ushort, string> Movement = new Dictionary<ushort, string>
    {
        [7] = "Turn Left", [8] = "Turn Right",
        [13] = "Walk", [14] = "Walk Left", [15] = "Walk Right", [16] = "Walk Back",
        [22] = "Run", [23] = "Run Left", [24] = "Run Right",
        [25] = "Run Start", [26] = "Run Start Back Right", [27] = "Run Start Back Left",
        [30] = "Sprint", [31] = "Jump Start", [32] = "Jump Falling", [33] = "Jump Landing",
    };

    private static readonly HashSet<string> MovementKeys = new(StringComparer.Ordinal)
    {
        "normal/turn_loop_l", "normal/turn_loop_r", "normal/walk", "normal/walk_l", "normal/walk_r", "normal/walk_b",
        "normal/run", "normal/run_l", "normal/run_r", "normal/run_start", "normal/run_start_br", "normal/run_start_bl",
        "normal/sprint", "normal/jump_start", "normal/jump_falling", "normal/jump_landing",
    };

    /// <summary>Playback speed stays between paused and four times; NaN plays at normal speed.</summary>
    public static float ClampSpeed(float speed) => float.IsNaN(speed) ? 1 : Math.Clamp(speed, 0, 4);

    /// <summary>The slot a timeline plays in (0 the base, above it upper body or additive), or -1 when no slot holds it.</summary>
    public static int SlotOf(ReadOnlySpan<ushort> slots, ushort timeline) => timeline == 0 ? -1 : slots.IndexOf(timeline);

    /// <summary>
    /// Why a body timeline can't play now: while the body skeleton can't be read (a redraw builds it again, and the game binds the clip as soon
    /// as it is back, unchecked), or when a file it loads moves bones past it (the game crashes sampling them).
    /// </summary>
    public static string? BodyPlayProblem(bool skeletonRead, bool tooBig) => !skeletonRead ? NotDrawn : tooBig ? SkeletonTooSmall : null;

    /// <summary>
    /// What a playback does on a tick of its actor's redraw. A redraw keeps AnimLock and the held base timeline on the actor, and the game plays
    /// that timeline on the new body by itself about 7 frames after the body goes (Instant Edit measured, 2026-11-19): on a smaller skeleton,
    /// unchecked, a clip past it crashes the game. So the hold comes off as the body goes, and the clip plays again through the checked play once
    /// the body is back. <paramref name="bodyChanged"/>: the body skeleton's bone or float slot count differs from the one checked at the play,
    /// so the body was swapped between ticks without a tick where it was missing; that counts as the body going, and the replay checks the new one.
    /// </summary>
    public static RedrawStep Redraw(bool bodyPlayed, bool released, bool bodyDrawn, bool bodyChanged = false) =>
        released ? bodyDrawn ? RedrawStep.Resume : RedrawStep.Wait
        : bodyPlayed && (!bodyDrawn || bodyChanged) ? RedrawStep.Release : RedrawStep.None;

    /// <summary>Whether the body skeleton read now differs from the one checked at the play; false when either can't be read.</summary>
    public static bool BodyChanged((int Bones, int Floats)? checkedAtPlay, (int Bones, int Floats)? now) =>
        checkedAtPlay is { } before && now is { } after && before != after;

    /// <summary>
    /// What a redraw's replay or a restart plays, in order: the body clip first, then the upper body or additive clip over it (playing a body
    /// clip ends the overlay, so the overlay must come last). Either may be missing.
    /// </summary>
    public static IReadOnlyList<T> ReplayOrder<T>(T? body, T? overlay) where T : class =>
        body != null && overlay != null ? [body, overlay] : body != null ? [body] : overlay != null ? [overlay] : [];

    /// <summary>Why the actor can't play an animation now, in the order Instant Edit's playback asks; null when it can.</summary>
    /// <param name="human">Whether the drawn body is a human's: the list is the human emotes, and the skeleton check reads only human skeletons.</param>
    public static string? PlayProblem(bool inGPose, bool present, int objectIndex, bool mounted, bool bodyDrawn, bool human = true) =>
        !inGPose ? NotInGPose
        : !present ? Gone
        : objectIndex < FirstGPoseIndex ? WorldActor
        : mounted ? Mounted
        : !bodyDrawn ? NotDrawn
        : !human ? NotHuman
        : null;

    /// <summary>
    /// Whether every one of <paramref name="tracks"/> tracks lands on one of a skeleton's <paramref name="count"/> bones or float slots; an
    /// empty <paramref name="map"/> is Havok's implicit one, track i on channel i. The game samples a track past them into memory beyond the
    /// pose, and the damage crashes it later in an unrelated call.
    /// </summary>
    public static bool TracksFit(ReadOnlySpan<short> map, int tracks, int count)
    {
        if (map.IsEmpty)
            return tracks <= count;
        foreach (var i in map)
            if (i >= count)
                return false;
        return true;
    }

    /// <summary>An expression emote's timeline (/smile plays facial/pose/smile): it plays on the face, not the body.</summary>
    public static bool IsExpressionKey(byte loadType, string key) => loadType == 0 && key.StartsWith(FacialPrefix, StringComparison.Ordinal);

    /// <summary>A timeline that plays one clip of the shared movement PAPs.</summary>
    public static bool IsMovementKey(string key) => MovementKeys.Contains(key);

    /// <summary>A game path with nothing that could leave the game's tree: no root, backslash, colon, empty or dot parts, only plain characters.</summary>
    public static bool SafeGamePath(string path) => path.Length is > 0 and < 512 && !Path.IsPathRooted(path) &&
        !path.Contains('\\') && !path.Contains(':') && !path.Contains('\0') &&
        path.Split('/').All(p => p is not ("" or "." or "..")) &&
        path.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '_' or '-' or '.');

    /// <summary>The body PAP keys under <c>bt_common</c> a timeline plays from: the standing idle's resident set, movement's two shared files, else its key.</summary>
    public static ImmutableArray<string> PapKeys(string key) => key switch
    {
        "normal/idle" => ["resident/idle"],
        _ when IsMovementKey(key) => ["resident/move_a", "resident/move_b"],
        _ => [key],
    };

    /// <summary>
    /// The body PAPs a human of model race <paramref name="race"/> (c0801) loads for the timeline: its <c>bt_common</c> files of load type 0
    /// or 2, as the game's load table sends them (another race's copy when it borrows one). None for an expression, another load type, an
    /// unsafe key or a race code that isn't one.
    /// </summary>
    public static ImmutableArray<string> BodyPapPaths(string key, byte loadType, string race, PapLoadTable? table)
    {
        if (!SafeGamePath(key) || loadType is not (0 or 2) || IsExpressionKey(loadType, key) || !IsRaceCode(race))
            return [];
        var paths = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var pap in PapKeys(key))
        {
            var path = $"chara/human/{race}/animation/a0001/bt_common/{pap}.pap";
            paths.Add(table?.Resolve(path) ?? path);
        }
        return [.. paths];
    }

    private static bool IsRaceCode(string race) => race.Length == 5 && race[0] == 'c' && race.AsSpan(1).IndexOfAnyExceptInRange('0', '9') < 0;

    /// <summary>
    /// The Havok part of a PAP file, after its envelope's checks (Instant Edit's <c>AnimationPap</c>, after VFXEditor's <c>PapFile</c>): the
    /// magic, version 2.1, a size within the limit, and offsets in order. Throws <see cref="InvalidDataException"/> for anything else.
    /// </summary>
    public static byte[] PapHavok(byte[] data)
    {
        if (data.Length < PapHeaderSize || data.Length > MaxPapSize || !data.AsSpan(0, 4).SequenceEqual("pap "u8))
            throw new InvalidDataException("Invalid PAP header or size.");
        if (BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4)) != 0x00020001)
            throw new InvalidDataException("Unsupported PAP version.");
        var count = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(8));
        var info = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(InfoOffsetField));
        var havok = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(HavokOffsetField));
        var timeline = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(TimelineOffsetField));
        if (count < 1 || count > 4096 || info < PapHeaderSize || info > havok || (long)info + count * PapEntrySize > havok || havok > timeline ||
            timeline > data.Length)
            throw new InvalidDataException("PAP offsets or animation count are invalid.");
        return data[havok..timeline];
    }
}
