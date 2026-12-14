using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The Stage section's duty picker list (<see cref="DutyCatalog"/>, step 4 of "stages for any duty") over a fake TerritoryType sheet: rows left
/// out as the duty survey did, one entry a level path (the lowest id, the others' names kept), the kinds, names and codes, the order, and the
/// picker's search with the curated stages pinned first.
/// </summary>
internal static class DutyCatalogScenarios
{
    public static void Run()
    {
        Scenarios.Run(RowsLeftOut);
        Scenarios.Run(KindsNamesAndCodes);
        Scenarios.Run(OneEntryALevelPath);
        Scenarios.Run(PickerSearch);
    }

    private static DutyRow Row(uint territory, string bg, uint use = 0, uint cfc = 0, string cfcName = "", uint type = 0, uint questBattle = 0,
        string place = "", uint expansion = 0, string expansionName = "A Realm Reborn") =>
        new(territory, bg, use, cfc, cfcName, type, questBattle, place, $"row{territory}", expansion, expansionName);

    // A fake sheet: cities, housing, an inn, open world with and without a duty, dungeons, trials, a raid, an ultimate, a quest battle, a deep
    // dungeon floor, a cutscene zone, a PvP map, a duty of an unmapped type, and two rows sharing one level path.
    private static readonly DutyRow[] Sheet =
    [
        Row(128, "ffxiv/sea_s1/twn/s1t1/level/s1t1", use: 0, place: "Limsa Lominsa Upper Decks"),
        Row(339, "ffxiv/sea_s1/hou/s1h1/level/s1h1", use: 13, place: "Mist"),
        Row(177, "ffxiv/sea_s1/ind/s1i1/level/s1i1", use: 2, place: "Mizzenmast Inn"),
        Row(134, "ffxiv/sea_s1/fld/s1f1/level/s1f1", use: 1, place: "Middle La Noscea"),
        Row(960, "ex4/04_uvs_u5/fld/u5f1/level/u5f1", use: 2, place: "Ultima Thule"),
        Row(997, "ex4/04_uvs_u5/fld/u5fb/level/u5fb", use: 10, cfc: 845, cfcName: "the Final Day", type: 4, place: "The Final Day", expansion: 4, expansionName: "Endwalker"),
        Row(559, "ffxiv/roc_r1/fld/r1fe/level/r1fe", use: 10, cfc: 300, cfcName: "The Final Steps of Faith", type: 4, expansion: 1, expansionName: "Heavensward"),
        Row(1041, "ffxiv/sea_s1/dun/s1d2/level/s1d2", use: 3, cfc: 8, cfcName: "Brayflox's Longstop", type: 2),
        Row(1036, "ffxiv/sea_s1/dun/s1d1/level/s1d1", use: 3, cfc: 4, cfcName: "Sastasha", type: 30),
        Row(241, "ffxiv/sea_s1/raid/s1b1/level/s1b1", use: 8, cfc: 93, cfcName: "The Binding Coil of Bahamut - Turn 1", type: 5),
        Row(733, "ex2/02_est_e3/fld/f1bz/level/f1bz", use: 8, cfc: 280, cfcName: "The Unending Coil of Bahamut (Ultimate)", type: 28, expansion: 2, expansionName: "Stormblood"),
        Row(1013, "ex4/04_uvs_u5/evt/u5e1/level/u5e1", use: 7, questBattle: 140, place: "Endwalker", expansion: 4, expansionName: "Endwalker"),
        Row(561, "ffxiv/fst_f1/cnt/f1c1/level/f1c1", use: 31, cfc: 174, cfcName: "The Palace of the Dead (Floors 1-10)", type: 21),
        Row(198, "ffxiv/sea_s1/evt/s1e4/level/s1e4", use: 7, place: "Command Room"),
        Row(376, "ffxiv/wil_w1/pvp/w1p1/level/w1p1", use: 18, cfc: 59, cfcName: "the Borderland Ruins", type: 6),
        Row(400, "ffxiv/wil_w1/dun/w1g1/level/w1g1", use: 3, cfc: 77, cfcName: "a hall of the novice", type: 3),
        Row(1068, "ffxiv/roc_r1/fld/r1fd/level/r1fd", use: 7, questBattle: 50, place: "The Steps of Faith", expansion: 1, expansionName: "Heavensward"),
        Row(366, "ffxiv/roc_r1/fld/r1fd/level/r1fd", use: 10, cfc: 66, cfcName: "Battle on the Big Bridge", type: 4),
        Row(1200, "ffxiv/wil_w1/fld/w1fz/level/w1fz", use: 47, place: "Somewhere"),
        Row(1201, "", use: 3, cfc: 9, cfcName: "No level", type: 2),
    ];

    static void RowsLeftOut()
    {
        var listed = DutyCatalog.Build(Sheet).Select(entry => entry.Territory).ToHashSet();
        Assertions.Check(!listed.Overlaps([128u, 339u, 177u]), "left out: towns, housing and inns by their folder");
        Assertions.Check(!listed.Overlaps([134u, 960u]), "left out: open world (intended use 1 and 2, a field without a duty)");
        Assertions.Check(!listed.Contains(1200u) && !listed.Contains(1201u), "left out: a city or housing use without a duty, a row without a level path");
        Assertions.Check(listed.SetEquals([997u, 559u, 1041u, 1036u, 241u, 733u, 1013u, 561u, 198u, 376u, 400u, 366u]),
            $"listed: every duty, quest battle and cutscene zone ({string.Join(", ", listed.Order())})");
        Assertions.Check(DutyCatalog.Excluded(Row(5, "ffxiv/x/fld/x1f1/level/x1f1", questBattle: 3)) == false
                         && DutyCatalog.Excluded(Row(6, "ffxiv/x/dun/x1d1/level/x1d1", use: 13)) && !DutyCatalog.Excluded(Row(7, "ffxiv/x/dun/x1d1/level/x1d1", use: 13, cfc: 1)),
            "left out: a field with a quest battle stays; a housing use stays only with a duty");
    }

    static void KindsNamesAndCodes()
    {
        var entries = DutyCatalog.Build(Sheet).ToDictionary(entry => entry.Territory);
        Assertions.Check(entries[1041].Kind == DutyKind.Dungeon && entries[1036].Kind == DutyKind.Dungeon && entries[997].Kind == DutyKind.Trial && entries[241].Kind == DutyKind.Raid
                         && entries[733].Kind == DutyKind.Ultimate && entries[561].Kind == DutyKind.DeepDungeon, "kinds: by the duty's ContentType");
        Assertions.Check(entries[1013].Kind == DutyKind.QuestBattle && entries[198].Kind == DutyKind.Cutscene && entries[376].Kind == DutyKind.Other && entries[400].Kind == DutyKind.Other,
            "kinds: a quest battle without a duty, an evt zone a cutscene, PvP and an unmapped type other");
        Assertions.Check(entries[997] is { Name: "The Final Day", Code: "u5fb", Label: "The Final Day (u5fb)", ExpansionName: "Endwalker" } && entries[1013].Name == "Endwalker"
                         && entries[400].Name == "A hall of the novice", "names: the duty's, else the place's, the first letter upper case; the code the folder before /level/");
        Assertions.Check(DutyCatalog.DisplayName(Row(9, "a/b/level/c")) == "Row9" && DutyCatalog.DisplayName(Row(9, "a") with { Name = "" }) == "Zone 9"
                         && DutyCatalog.Code("ffxiv/x/evt/x1e1") == "x1e1", "names: the row's own, else Zone N; a path without /level/ its last part");
        var order = DutyCatalog.Build(Sheet).Select(entry => entry.Kind).ToList();
        Assertions.Check(order.SequenceEqual(order.Order()), "order: by kind, dungeons first");
        var trials = DutyCatalog.Build(Sheet).Where(entry => entry.Kind == DutyKind.Trial).Select(entry => entry.Territory).ToList();
        Assertions.Check(trials.SequenceEqual([366u, 559u, 997u]), $"order: then by expansion and name ({string.Join(", ", trials)})");
    }

    static void OneEntryALevelPath()
    {
        var shared = DutyCatalog.Build(Sheet).Where(entry => entry.Code == "r1fd").ToList();
        Assertions.Check(shared.Count == 1 && shared[0] is { Territory: 366, Name: "Battle on the Big Bridge", Kind: DutyKind.Trial } && shared[0].Others.SequenceEqual(["The Steps of Faith (1068)"]),
            "one a level path: the lowest id kept, the other's name in its tooltip");
        var picks = DutyCatalog.Picks(DutyCatalog.Build(Sheet), [], "steps of faith");
        Assertions.Check(picks.Any(pick => pick.Territory == 366 && pick.Tooltip.Contains("The Steps of Faith (1068)", StringComparison.Ordinal)),
            "one a level path: found by the other's name, said in the tooltip");
    }

    static void PickerSearch()
    {
        var entries = DutyCatalog.Build(Sheet);
        (string, string, uint)[] curated = [("u5e1", "Beyond the Stars", 1013)];
        var all = DutyCatalog.Picks(entries, curated, string.Empty);
        Assertions.Check(all[0] is { Id: "u5e1", Kind: null, Territory: 1013 } && all.Count(pick => pick.Territory == 1013) == 1 && all.Count == entries.Count,
            "picker: the curated stage first, its zone's generated entry left out");
        Assertions.Check(all.Single(pick => pick.Territory == 997).Id == StageIds.Generated(997), "picker: a duty shows its generated stage's id");
        string[] Found(string search) => [.. DutyCatalog.Picks(entries, curated, search).Select(pick => pick.Id)];
        Assertions.Check(Found("final day").SequenceEqual(["tt997"]) && Found("FINAL").SequenceEqual(["tt559", "tt997"]), "picker: by name, case ignored");
        Assertions.Check(Found("u5fb").SequenceEqual(["tt997"]) && Found("997").SequenceEqual(["tt997"]), "picker: by code and zone id");
        Assertions.Check(Found("ultimate").SequenceEqual(["tt733"]) && Found("deep dungeon").SequenceEqual(["tt561"]) && Found("heavensward trial").SequenceEqual(["tt559"]),
            "picker: by kind and expansion, every word found");
        Assertions.Check(Found("beyond").SequenceEqual(["u5e1"]) && Found("curated").SequenceEqual(["u5e1"]), "picker: the curated stages searched too");
        Assertions.Check(Found("nothing like this").Length == 0 && Found("  ").Length == all.Count, "picker: no match lists nothing; spaces are no search");
        var tooltip = all.Single(pick => pick.Territory == 997).Tooltip;
        Assertions.Check(tooltip.Contains("Trial, Endwalker. Zone 997, ex4/04_uvs_u5/fld/u5fb/level/u5fb.", StringComparison.Ordinal), $"picker: the tooltip says the kind, expansion, zone and path ({tooltip})");
    }
}
