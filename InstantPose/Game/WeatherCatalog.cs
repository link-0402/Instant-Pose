using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace InstantPose.Game;

/// <summary>A row of the Weather sheet: its id, name ("Weather 7" when it has none) and icon.</summary>
internal sealed record WeatherEntry(byte Id, string Name, uint Icon);

/// <summary>
/// The Weather sheet, read once on first use, on the framework thread only: asked from anywhere else, it is read on the next tick
/// (<see cref="Tick"/>), as <see cref="StatusCatalog"/> reads. Ktisis's weather info (<c>Services/Environment/WeatherService.cs</c> and
/// <c>WeatherInfo.cs</c>, GPL-3.0): each row's name and icon, an unnamed row as its number. Rows past a byte (the game's weather id) are left
/// out; only an id found here is ever held (<see cref="WorldLocks.SetWeather"/>).
/// </summary>
internal sealed class WeatherCatalog(IDataManager data, IPluginLog log)
{
    private Dictionary<byte, WeatherEntry>? byId;
    private bool requested;

    /// <summary>Why the sheet couldn't be read, or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>Reads the sheet now when on the framework thread, else asks for it on the next tick; whether it is read.</summary>
    public bool Load()
    {
        if (byId != null)
            return true;
        if (Environment.CurrentManagedThreadId != HookStatus.FrameworkThreadId)
        {
            requested = true;
            return false;
        }
        byId = Read();
        return true;
    }

    /// <summary>Once a tick: reads the sheet when it was asked for off the framework thread.</summary>
    public void Tick()
    {
        if (requested && byId == null)
            byId = Read();
        requested = false;
    }

    /// <summary>The row with the id, or null: none in the sheet, or the sheet not read yet (it is then asked for).</summary>
    public WeatherEntry? Find(byte id) => Load() ? byId!.GetValueOrDefault(id) : null;

    private Dictionary<byte, WeatherEntry> Read()
    {
        var read = new Dictionary<byte, WeatherEntry>();
        try
        {
            foreach (var row in data.GetExcelSheet<Weather>())
            {
                if (row.RowId is 0 or > byte.MaxValue)
                    continue;
                string name;
                try
                {
                    name = row.Name.ExtractText().Trim();
                }
                catch (Exception error)
                {
                    log.Debug(error, $"No name for weather {row.RowId}.");
                    name = string.Empty;
                }
                read[(byte)row.RowId] = new WeatherEntry((byte)row.RowId, name.Length > 0 ? name : $"Weather {row.RowId}", (uint)Math.Max(0, row.Icon));
            }
            Problem = null;
        }
        catch (Exception error)
        {
            Problem = error.Message;
            log.Warning(error, "Could not read the Weather sheet.");
        }
        return read;
    }
}
