namespace InstantPose.Game;

/// <summary>What a duty zone is, as the Stage section's picker groups them (in this order).</summary>
internal enum DutyKind
{
    Dungeon,
    Trial,
    Raid,
    Ultimate,
    QuestBattle,
    DeepDungeon,
    Cutscene,
    Other,
}

/// <summary>
/// One TerritoryType row as the picker needs it (<see cref="DutyRows"/> reads them): the zone, its level path (<c>Bg</c>), intended use, its
/// ContentFinderCondition (id, name and ContentType id; 0 and empty for none), quest battle (0 for none), place name, row name and expansion.
/// </summary>
internal sealed record DutyRow(uint Territory, string Bg, uint IntendedUse, uint Cfc, string CfcName, uint ContentType, uint QuestBattle, string PlaceName,
    string Name, uint Expansion, string ExpansionName);

/// <summary>
/// A duty zone in the picker: the zone kept for its level path (the lowest id), its name (the duty's, else the place's), path, code (the
/// folder before <c>/level/</c>, such as <c>u5e1</c>), kind, expansion, and the other rows' names that share the path.
/// </summary>
internal sealed record DutyEntry(uint Territory, string Name, string Bg, string Code, DutyKind Kind, uint Expansion, string ExpansionName, string[] Others)
{
    /// <summary>The name with its code, as listed.</summary>
    public string Label => $"{Name} ({Code})";
}

/// <summary>
/// One line of the picker: the stage id it shows (a curated stage's id, else <see cref="StageIds.Generated"/>), its label and tooltip, its kind
/// (null for a curated stage, pinned first), its expansion, and the zone.
/// </summary>
internal sealed record DutyPick(string Id, string Label, string Tooltip, DutyKind? Kind, string Expansion, uint Territory);

/// <summary>
/// The duty picker's list (step 4 of "stages for any duty", p6-map decision 7), as the duty survey of 2026-12-14 classified the TerritoryType
/// sheet: rows without a level path, cities, housing and inns, and open-world zones without a duty or quest battle are left out; each level path
/// is listed once, by its lowest zone id, the other rows' names kept for its tooltip; each is a dungeon, trial, raid, ultimate, quest battle,
/// deep dungeon, cutscene or event zone, or other (PvP among them), by its duty's ContentType, else its quest battle, else its folder. No game
/// access: the offline tests compile this file.
/// </summary>
internal static class DutyCatalog
{
    // TerritoryIntendedUse values of cities, housing, inns and the like (the survey's), left out without a duty or quest battle; 1 and 2
    // (city states, open world) always.
    private static readonly HashSet<uint> CityAndHousingUses = [1, 2, 6, 13, 14, 20, 21, 23, 26, 38, 41, 43, 45, 47, 49, 54, 60, 64, 65];

    // The level path's folder kinds, the first found naming the zone's (the survey's list).
    private static readonly string[] FolderKinds = ["twn", "hou", "ind", "fld", "dun", "evt", "raid", "pvp", "rad", "goe", "ome", "bah", "cnt", "btl", "jai", "xbm", "ang", "sea", "trial", "ele"];

    /// <summary>ContentType rows (the sheet's ids) that name a kind; any other duty is <see cref="DutyKind.Other"/>.</summary>
    public static readonly IReadOnlyDictionary<uint, DutyKind> ContentKinds = new Dictionary<uint, DutyKind>
    {
        [2] = DutyKind.Dungeon,
        [4] = DutyKind.Trial,
        [5] = DutyKind.Raid,
        [7] = DutyKind.QuestBattle,
        [21] = DutyKind.DeepDungeon,
        [28] = DutyKind.Ultimate,
        [30] = DutyKind.Dungeon,
        [37] = DutyKind.Raid,
    };

    /// <summary>A kind as the picker names it.</summary>
    public static string Name(DutyKind kind) => kind switch
    {
        DutyKind.QuestBattle => "Quest battle",
        DutyKind.DeepDungeon => "Deep dungeon",
        DutyKind.Cutscene => "Cutscene or event",
        _ => kind.ToString(),
    };

    /// <summary>The level path's folder kind (<c>dun</c>, <c>evt</c>, <c>fld</c> and so on), or empty.</summary>
    public static string Folder(string bg)
    {
        var parts = bg.Split('/');
        return FolderKinds.FirstOrDefault(parts.Contains) ?? string.Empty;
    }

    /// <summary>Whether the row is left out: a city, housing or inn, or open world without a duty or quest battle.</summary>
    public static bool Excluded(DutyRow row)
    {
        var folder = Folder(row.Bg);
        var duty = row.Cfc != 0 || row.QuestBattle != 0;
        return row.Bg.Length == 0 || folder is "twn" or "hou" or "ind" || row.IntendedUse is 1 or 2
               || CityAndHousingUses.Contains(row.IntendedUse) && !duty || folder == "fld" && !duty;
    }

    public static DutyKind Kind(DutyRow row)
    {
        var folder = Folder(row.Bg);
        if (folder == "pvp")
            return DutyKind.Other;
        if (row.Cfc != 0)
            return ContentKinds.GetValueOrDefault(row.ContentType, DutyKind.Other);
        if (row.QuestBattle != 0)
            return DutyKind.QuestBattle;
        return folder == "evt" ? DutyKind.Cutscene : DutyKind.Other;
    }

    /// <summary>The row's name: its duty's, else its place's, else the row's own, else "Zone N"; the first letter upper case.</summary>
    public static string DisplayName(DutyRow row)
    {
        var name = new[] { row.CfcName, row.PlaceName, row.Name }.FirstOrDefault(text => !string.IsNullOrWhiteSpace(text))?.Trim() ?? $"Zone {row.Territory}";
        return char.ToUpperInvariant(name[0]) + name[1..];
    }

    /// <summary>The zone's code: the last folder before <c>/level/</c> (else the path's last part).</summary>
    public static string Code(string bg)
    {
        var level = bg.IndexOf("/level/", StringComparison.Ordinal);
        var folder = level >= 0 ? bg[..level] : bg;
        return folder[(folder.LastIndexOf('/') + 1)..];
    }

    /// <summary>The picker's zones: the rows kept, one a level path (its lowest zone id), by kind, expansion and name.</summary>
    public static IReadOnlyList<DutyEntry> Build(IEnumerable<DutyRow> rows) =>
    [
        .. rows.Where(row => !Excluded(row)).GroupBy(row => row.Bg, StringComparer.Ordinal).Select(same =>
            {
                var kept = same.MinBy(row => row.Territory)!;
                var name = DisplayName(kept);
                var others = same.Where(row => row != kept).Select(row => $"{DisplayName(row)} ({row.Territory})").Distinct(StringComparer.Ordinal).ToArray();
                return new DutyEntry(kept.Territory, name, kept.Bg, Code(kept.Bg), Kind(kept), kept.Expansion, kept.ExpansionName, others);
            })
            .OrderBy(entry => entry.Kind).ThenBy(entry => entry.Expansion).ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase).ThenBy(entry => entry.Territory),
    ];

    /// <summary>
    /// The picker's lines for <paramref name="search"/>: the curated stages first (each zone's duty then left out of the list, as its curated
    /// stage wins), then the zones, each word of the search found in the name, code, other names, kind, expansion or zone id (case ignored).
    /// </summary>
    public static IReadOnlyList<DutyPick> Picks(IReadOnlyList<DutyEntry> entries, IEnumerable<(string Id, string Name, uint Territory)> curated, string search)
    {
        var words = search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        bool Found(params string[] texts) => words.All(word => texts.Any(text => text.Contains(word, StringComparison.OrdinalIgnoreCase)));
        var picks = new List<DutyPick>();
        var pinned = new HashSet<uint>();
        foreach (var (id, name, territory) in curated)
        {
            pinned.Add(territory);
            if (Found(name, id, territory.ToString(), "curated"))
                picks.Add(new DutyPick(id, name, $"A ready-made stage (zone {territory}).", null, string.Empty, territory));
        }
        foreach (var entry in entries)
            if (!pinned.Contains(entry.Territory) && Found([entry.Name, entry.Code, Name(entry.Kind), entry.ExpansionName, entry.Territory.ToString(), .. entry.Others]))
                picks.Add(new DutyPick(StageIds.Generated(entry.Territory), entry.Label, Tooltip(entry), entry.Kind, entry.ExpansionName, entry.Territory));
        return picks;
    }

    private static string Tooltip(DutyEntry entry) =>
        $"{Name(entry.Kind)}, {(entry.ExpansionName.Length > 0 ? entry.ExpansionName : "no expansion")}. Zone {entry.Territory}, {entry.Bg}."
        + (entry.Others.Length > 0 ? $"\nAlso: {string.Join(", ", entry.Others)}." : string.Empty);
}
