using Dalamud.Game;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace InstantPose.Game;

/// <summary>A minion, mount or ornament the picker offers: its kind, row id and name.</summary>
internal sealed record CompanionEntry(CompanionKind Kind, ushort Id, string Name)
{
    public CompanionPick Pick => new(Kind, Id);
}

/// <summary>
/// The minions, mounts and ornaments a spawn's companion slot can take, read from the game's sheets once, on first use. After Brio's
/// <c>Resources/GameDataProvider.cs</c> (GPL-3.0): the rows with a model (<c>FilteredCompanions</c>, <c>FilteredMounts</c>,
/// <c>FilteredOrnaments</c>), named through Dalamud's string evaluator (<c>TryGetCompanionName</c>, <c>TryGetMountName</c>,
/// <c>TryGetOrnamentName</c>), with "Minion 12" when a row has no name; sorted by name as Brio's <c>CompanionSelector</c> sorts, the unnamed
/// last. Rows past the setup calls' 16-bit id are left out. Only an id listed here is ever passed to the game.
/// </summary>
internal sealed class CompanionCatalog(IDataManager data, ISeStringEvaluator strings, IPluginLog log)
{
    private IReadOnlyList<CompanionEntry>? entries;
    private Dictionary<CompanionPick, CompanionEntry> byPick = [];

    /// <summary>Every entry, sorted by name; read on first use.</summary>
    public IReadOnlyList<CompanionEntry> Entries => entries ??= Read();

    /// <summary>The entry for a kind and id, or null when the sheets have no such row with a model.</summary>
    public CompanionEntry? Find(CompanionPick pick)
    {
        _ = Entries;
        return byPick.GetValueOrDefault(pick);
    }

    /// <summary>The name shown for what an actor has out: "Name (Mount)", several joined, or "None".</summary>
    public string Describe(CompanionsOut companions) =>
        companions.Any ? string.Join(", ", companions.Picks.Select(Describe)) : "None";

    public string Describe(CompanionPick pick) => $"{Find(pick)?.Name ?? FallbackName(pick)} ({KindName(pick.Kind)})";

    public static string KindName(CompanionKind kind) => kind switch
    {
        CompanionKind.Companion => "Minion",
        CompanionKind.Mount => "Mount",
        CompanionKind.Ornament => "Ornament",
        _ => "None",
    };

    private static string FallbackName(CompanionPick pick) => $"{KindName(pick.Kind)} {pick.Id}";

    private List<CompanionEntry> Read()
    {
        var read = new List<CompanionEntry>();
        try
        {
            foreach (var row in data.GetExcelSheet<Companion>().Where(row => row.RowId != 0 && row.Model.RowId != 0))
                Add(read, CompanionKind.Companion, row.RowId, () => strings.EvaluateObjStr(ObjectKind.Companion, row.RowId));
            foreach (var row in data.GetExcelSheet<Mount>().Where(row => row.RowId != 0 && row.ModelChara.RowId != 0))
                Add(read, CompanionKind.Mount, row.RowId, () => strings.EvaluateActStr(ActionKind.Mount, row.RowId));
            foreach (var row in data.GetExcelSheet<Ornament>().Where(row => row.RowId != 0 && row.Model != 0))
                Add(read, CompanionKind.Ornament, row.RowId, () => strings.EvaluateActStr(ActionKind.Ornament, row.RowId));
        }
        catch (Exception error)
        {
            log.Warning(error, "Could not read the minion, mount and ornament sheets.");
        }
        // Named ones by name, the unnamed (Brio's blank names) after them.
        read.Sort((a, b) => (a.Name.Length == 0).CompareTo(b.Name.Length == 0) is var blank and not 0 ? blank
            : string.Compare(a.Name, b.Name, StringComparison.InvariantCultureIgnoreCase) is var byName and not 0 ? byName
            : a.Kind.CompareTo(b.Kind));
        for (var i = 0; i < read.Count; i++)
            if (read[i].Name.Length == 0)
                read[i] = read[i] with { Name = FallbackName(read[i].Pick) };
        byPick = read.ToDictionary(entry => entry.Pick);
        return read;
    }

    private void Add(List<CompanionEntry> read, CompanionKind kind, uint rowId, Func<string> name)
    {
        if (rowId > (uint)short.MaxValue)
            return;
        string text;
        try
        {
            text = name()?.Trim() ?? string.Empty;
        }
        catch (Exception error)
        {
            log.Debug(error, $"No name for {kind} {rowId}.");
            text = string.Empty;
        }
        read.Add(new CompanionEntry(kind, (ushort)rowId, text));
    }
}
