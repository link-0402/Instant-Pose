using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;

namespace InstantPose.Game;

/// <summary>The Animation window's list groups.</summary>
internal enum AnimationLibraryGroup : byte { Emotes, Dances, Idles, GroundSits, ChairSits, Lying, Movement, Other }

/// <summary>
/// One animation the Animation window can play on GPose actors: an ActionTimeline row with a name people know it by. <paramref name="Loop"/>
/// when it loops; <paramref name="LoadType"/> is the row's, for the skeleton check.
/// </summary>
/// <param name="Detail">What it is in the game: the emote's command, or the timeline's key.</param>
/// <param name="StartOf">For a start, the timeline it plays before, listed right after it; else 0.</param>
internal sealed record AnimationLibraryItem(AnimationLibraryGroup Group, ushort Timeline, string Name, string Detail, string Key, byte LoadType,
    bool Loop = false, ushort StartOf = 0);

/// <summary>
/// Everything the Animation window offers, from the Emote and ActionTimeline sheets: emotes with their sitting and upper-body versions, the
/// dances and cheers, the standing idles and the ground, chair and bed poses numbered as /changepose cycles them (each with the start that plays
/// before it), every movement track, and every other timeline by its key (a few by name, such as Teleport and Return). Copied from Instant
/// Edit's <c>Services/Animations/AnimationLibrary.cs</c>, without its expressions (the emotes and timelines that play on the face are left out)
/// and without its read of each start's timeline file. The build has no game access: the offline tests compile this file; the sheets' read
/// is in <c>AnimationLibrary.Sheets.cs</c>.
/// </summary>
internal static partial class AnimationLibrary
{
    /// <summary>
    /// An ActionTimeline row: its key, how it loads and whether it loops. Lumina's Pause column is the loop bit: set on idles, movement, poses,
    /// sits and dances, clear on starts and one-shot emotes.
    /// </summary>
    internal sealed record TimelineRow(ushort Id, string Key, byte LoadType, bool Loops = false);

    /// <summary>
    /// An Emote row: its name, command, category name and its seven timelines (0 for none): the emote, its start, and its versions on the
    /// ground, in a chair, for the upper body and lying down.
    /// </summary>
    internal sealed record EmoteRow(uint Id, string Name, string Command, string Category, ImmutableArray<ushort> Timelines);

    // The base pose each family cycles from, and the numbered poses /changepose adds to it.
    private static readonly (AnimationLibraryGroup Group, string Name, string Poses, string Base, Regex Pose)[] Families =
    [
        (AnimationLibraryGroup.Idles, "Idle", "Idle pose", "normal/idle", new Regex(@"^emote/pose(\d+)_loop$", RegexOptions.CultureInvariant)),
        (AnimationLibraryGroup.GroundSits, "Ground sit", "Ground sit pose", "emote/jmn", new Regex(@"^emote/j_pose(\d+)_loop$", RegexOptions.CultureInvariant)),
        (AnimationLibraryGroup.ChairSits, "Chair sit", "Chair sit pose", "emote/sit", new Regex(@"^emote/s_pose(\d+)_loop$", RegexOptions.CultureInvariant)),
        (AnimationLibraryGroup.Lying, "Lying in bed", "Lying pose", "emote/bed_liedown_loop", new Regex(@"^emote/l_pose(\d+)_loop$", RegexOptions.CultureInvariant)),
    ];

    // Other timelines whose keys say little, by the name people know them by. Teleport and Return play the common cast start and loop, then
    // their own finish (Action 5 and 6).
    private static readonly Dictionary<string, string> KnownNames = new(StringComparer.Ordinal)
    {
        ["normal/magic_cmn_start"] = "Teleport / Return cast start",
        ["normal/magic_cmn_loop"] = "Teleport / Return cast loop",
        ["normal/telepo"] = "Teleport",
        ["normal/telepo_sp1"] = "Teleport (wedding ring)",
        ["normal/dejon"] = "Return",
        ["event/event_telepo_depop"] = "Teleport (cutscene)",
    };

    // The dances and cheers whose keys don't start with emote/dance: Little Ladies' Dance, the Cheer On, Wave, Jump, Rhythm and Light emotes
    // in every colour, and the emotes that move to a rhythm like them. By key, since the sheet's names follow the client's language.
    private static readonly HashSet<string> DanceKeys = new(StringComparer.Ordinal)
    {
        "emote_sp/sp44",
        "emote_sp/sp10_loop", "emote_sp/sp11_loop", "emote_sp/sp12_loop", "emote_sp/sp47_loop", "emote_sp/sp48_loop", "emote_sp/sp49_loop",
        "emote_sp/sp73_loop", "emote_sp/sp74_loop", "emote_sp/sp78_loop", "emote_sp/sp79_loop", "emote_sp/sp80_loop",
        "emote_sp/sp86_loop", "emote_sp/sp87_loop", "emote_sp/sp88_loop", "emote_sp/sp89_loop",
        // Hum, Spirit, Songbird, Charmed, Wasshoi, Conduct; Uchiwasshoi, Twirl, Senor Sabotender (these three play once).
        "emote/loop_emot19_loop", "emote/loop_emot27_loop", "emote_sp/sp05_loop", "emote_sp/sp09_loop", "emote_sp/sp24_loop", "emote_sp/sp68_loop",
        "emote_sp/sp56", "emote/act_emot42", "emote/act_emot18",
    };

    /// <summary>Whether the emote whose own timeline is <paramref name="key"/> is a dance, a cheer or another emote that moves to a rhythm, listed under Dances.</summary>
    internal static bool IsDance(string key) => key.StartsWith("emote/dance", StringComparison.Ordinal) || DanceKeys.Contains(key);

    // An emote's timelines after its own: its start, then its versions in these places.
    private static readonly string?[] Versions = [null, "start", "on the ground", "in a chair", "upper body", "lying down", null];

    public static string GroupName(AnimationLibraryGroup group) => group switch
    {
        AnimationLibraryGroup.Emotes => "Emotes",
        AnimationLibraryGroup.Dances => "Dances",
        AnimationLibraryGroup.Idles => "Idles",
        AnimationLibraryGroup.GroundSits => "Ground sits",
        AnimationLibraryGroup.ChairSits => "Chair sits",
        AnimationLibraryGroup.Lying => "Lying",
        AnimationLibraryGroup.Movement => "Movement",
        _ => "Other",
    };

    /// <summary>
    /// The list's items in group order, from the sheets' rows. The <paramref name="empty"/> timelines play nothing and are left out; so are the
    /// expressions, which play on the face.
    /// </summary>
    public static ImmutableArray<AnimationLibraryItem> Build(IEnumerable<TimelineRow> timelineRows, IEnumerable<EmoteRow> emoteRows,
        IReadOnlySet<ushort>? empty = null)
    {
        var timelines = new Dictionary<ushort, TimelineRow>();
        foreach (var row in timelineRows)
            if (row.Key.Length > 0)
                timelines.TryAdd(row.Id, row);
        var emotes = emoteRows.ToArray();
        var items = new List<AnimationLibraryItem>();
        var listed = new HashSet<ushort>();

        void Add(AnimationLibraryGroup group, ushort id, string name, string detail, ushort startOf = 0)
        {
            if (!timelines.TryGetValue(id, out var row))
                return;
            items.Add(new AnimationLibraryItem(group, id, name, detail, row.Key, row.LoadType, row.Loops, startOf));
            listed.Add(id);
        }

        // Emotes, by name; an expression is left out, and not listed under Other either.
        foreach (var emote in emotes.Where(e => e.Name.Length > 0 && e.Command.Length > 0 && e.Timelines.Length > 0)
                     .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
        {
            var main = emote.Timelines[0];
            if (!timelines.TryGetValue(main, out var mainRow))
                continue;
            if (AnimationRules.IsExpressionKey(mainRow.LoadType, mainRow.Key))
            {
                listed.Add(main);
                continue;
            }
            var group = IsDance(mainRow.Key) ? AnimationLibraryGroup.Dances : AnimationLibraryGroup.Emotes;
            Add(group, main, emote.Name, emote.Command);
            var seen = new HashSet<ushort> { main };
            for (var i = 1; i < Math.Min(emote.Timelines.Length, Versions.Length); i++)
                if (Versions[i] is { } version && emote.Timelines[i] is var id and > 0 && empty?.Contains(id) != true && seen.Add(id))
                    Add(group, id, $"{emote.Name} ({version})", emote.Command, startOf: i == 1 ? main : (ushort)0);
        }

        // A pose and the start its emote plays before it, each a row of its own.
        void AddPose(AnimationLibraryGroup group, ushort id, string name, EmoteRow? emote)
        {
            Add(group, id, name, timelines[id].Key);
            if (emote is { Timelines: [_, var start, ..] } && start > 0 && start != id && empty?.Contains(start) != true &&
                timelines.TryGetValue(start, out var startRow))
                Add(group, start, $"{name} start", startRow.Key, startOf: id);
        }

        // The idles and the sitting and lying poses, as /changepose numbers them, each with its start.
        foreach (var (group, name, poseName, baseKey, pose) in Families)
        {
            var baseEmote = emotes.FirstOrDefault(e => e.Timelines.Length > 0 && timelines.TryGetValue(e.Timelines[0], out var row) && row.Key == baseKey);
            var first = group == AnimationLibraryGroup.Idles
                ? timelines.Values.Where(row => row.Key == baseKey).Select(row => row.Id).DefaultIfEmpty().Min()
                : baseEmote?.Timelines[0] ?? 0;
            if (first > 0)
                AddPose(group, first, name, baseEmote);
            var poses = new SortedDictionary<int, EmoteRow>();
            foreach (var emote in emotes)
                if (emote.Timelines.FirstOrDefault() is var id and > 0 && timelines.TryGetValue(id, out var row) &&
                    pose.Match(row.Key) is { Success: true } match && int.TryParse(match.Groups[1].Value, CultureInfo.InvariantCulture, out var number))
                    poses.TryAdd(number, emote);
            foreach (var (number, emote) in poses)
                AddPose(group, emote.Timelines[0], $"{poseName} {number}", emote);
        }

        // Walking, running, sprinting, jumping and turning, each its own track.
        foreach (var (id, name) in AnimationRules.Movement.OrderBy(pair => pair.Key))
            Add(AnimationLibraryGroup.Movement, id, name, timelines.TryGetValue(id, out var row) ? row.Key : string.Empty);

        // Every other timeline but the face's: the known ones by name first (Teleport, Return), then the rest by key.
        foreach (var row in timelines.Values.OrderBy(row => !KnownNames.ContainsKey(row.Key)).ThenBy(row => row.Key, StringComparer.Ordinal)
                     .ThenBy(row => row.Id))
            if (!listed.Contains(row.Id) && empty?.Contains(row.Id) != true && !AnimationRules.IsExpressionKey(row.LoadType, row.Key))
                items.Add(new AnimationLibraryItem(AnimationLibraryGroup.Other, row.Id, TimelineName(row.Key), row.Key, row.Key, row.LoadType, row.Loops));
        return [.. items.OrderBy(item => item.Group)];
    }

    /// <summary>An other timeline's name: the one people know it by ("normal/telepo" as "Teleport"), or <see cref="KeyName"/>.</summary>
    internal static string TimelineName(string key) => KnownNames.GetValueOrDefault(key) ?? KeyName(key);

    /// <summary>A timeline key as a name: its last part with spaces, "event_base/event_base_chair_talk" as "Chair talk".</summary>
    internal static string KeyName(string key)
    {
        var slash = key.LastIndexOf('/');
        var name = slash >= 0 ? key[(slash + 1)..] : key;
        var folder = slash > 0 ? key[..slash] : string.Empty;
        var lastFolder = folder[(folder.LastIndexOf('/') + 1)..];
        if (lastFolder.Length > 0 && name.StartsWith(lastFolder + "_", StringComparison.Ordinal) && name.Length > lastFolder.Length + 1)
            name = name[(lastFolder.Length + 1)..];
        name = name.Replace('_', ' ').Trim();
        return name.Length == 0 ? key : char.ToUpperInvariant(name[0]) + name[1..];
    }

    /// <summary>Whether <paramref name="item"/> matches every word of <paramref name="search"/> in its name, detail or key.</summary>
    public static bool Matches(AnimationLibraryItem item, string search)
    {
        foreach (var word in search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (!item.Name.Contains(word, StringComparison.OrdinalIgnoreCase) && !item.Detail.Contains(word, StringComparison.OrdinalIgnoreCase) &&
                !item.Key.Contains(word, StringComparison.OrdinalIgnoreCase))
                return false;
        return true;
    }
}
