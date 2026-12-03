using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace InstantPose.Game;

/// <summary>
/// A row of the Status sheet: its id, name ("Status 12" when it has none), icon, whether it has a visual effect, and whether the picker lists
/// it (Brio's filter: a status category).
/// </summary>
internal sealed record StatusEntry(ushort Id, string Name, uint Icon, bool Vfx, bool Listed);

/// <summary>
/// The Status sheet, read once on first use, on the framework thread only: asked from anywhere else, it is read on the next tick
/// (<see cref="Tick"/>). After Brio's <c>UI/Controls/Selectors/StatusEffectSelector.cs</c> (GPL-3.0): every row by id, the picker's rows
/// those with a status category, searched by name or id, with "a visual effect only" as an option. Rows past the add's 16-bit id are left
/// out, and only an id read here is ever passed to the game.
/// </summary>
internal sealed class StatusCatalog(IDataManager data, IPluginLog log)
{
    private IReadOnlyList<StatusEntry>? entries;
    private Dictionary<ushort, StatusEntry> byId = [];
    private bool requested;

    /// <summary>Every row by id, or null until read.</summary>
    public IReadOnlyList<StatusEntry>? Entries => entries;

    /// <summary>Why the sheet couldn't be read, or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>Reads the sheet now when on the framework thread, else asks for it on the next tick; the rows, or null until then.</summary>
    public IReadOnlyList<StatusEntry>? Load()
    {
        if (entries != null)
            return entries;
        if (Environment.CurrentManagedThreadId != HookStatus.FrameworkThreadId)
        {
            requested = true;
            return null;
        }
        return entries = Read();
    }

    /// <summary>Once a tick: reads the sheet when it was asked for off the framework thread.</summary>
    public void Tick()
    {
        if (requested && entries == null)
            entries = Read();
        requested = false;
    }

    /// <summary>The row with the id, or null: none in the sheet, or the sheet not read yet (it is then asked for).</summary>
    public StatusEntry? Find(ushort id) => Load() != null ? byId.GetValueOrDefault(id) : null;

    /// <summary>The picker's rows: listed, with a visual effect when asked, and the search in the name or the id.</summary>
    public static IEnumerable<StatusEntry> Search(IEnumerable<StatusEntry> rows, string search, bool vfxOnly)
    {
        search = search.Trim();
        return rows.Where(row => row.Listed && (!vfxOnly || row.Vfx) &&
            (search.Length == 0 || row.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || row.Id.ToString().Contains(search, StringComparison.Ordinal)));
    }

    private List<StatusEntry> Read()
    {
        var read = new List<StatusEntry>();
        try
        {
            foreach (var row in data.GetExcelSheet<Status>())
            {
                if (row.RowId == 0 || row.RowId > ushort.MaxValue)
                    continue;
                string name;
                try
                {
                    name = row.Name.ExtractText().Trim();
                }
                catch (Exception error)
                {
                    log.Debug(error, $"No name for status {row.RowId}.");
                    name = string.Empty;
                }
                read.Add(new StatusEntry((ushort)row.RowId, name.Length > 0 ? name : $"Status {row.RowId}", row.Icon, row.VFX.RowId != 0, row.StatusCategory != 0));
            }
            Problem = null;
        }
        catch (Exception error)
        {
            Problem = error.Message;
            log.Warning(error, "Could not read the Status sheet.");
        }
        byId = read.ToDictionary(entry => entry.Id);
        return read;
    }
}
