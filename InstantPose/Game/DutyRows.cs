using Lumina;
using Lumina.Excel.Sheets;

namespace InstantPose.Game;

/// <summary>
/// Reads the TerritoryType sheet's rows with a level path for the duty picker (<see cref="DutyCatalog"/>), with their duty's name and ContentType
/// and their expansion's name. Uses Lumina alone, as <see cref="StageReader"/> does, so the plugin and the layout tool read the same. Any thread.
/// </summary>
internal static class DutyRows
{
    public static List<DutyRow> Read(GameData data)
    {
        var zones = data.GetExcelSheet<TerritoryType>() ?? throw new InvalidDataException("The TerritoryType sheet isn't in the game.");
        var rows = new List<DutyRow>();
        foreach (var zone in zones)
        {
            var bg = zone.Bg.ExtractText();
            if (bg.Length == 0)
                continue;
            var duty = zone.ContentFinderCondition.RowId != 0 ? zone.ContentFinderCondition.ValueNullable : null;
            rows.Add(new DutyRow(zone.RowId, bg, zone.TerritoryIntendedUse.RowId, duty?.RowId ?? 0, duty?.Name.ExtractText() ?? string.Empty,
                duty?.ContentType.RowId ?? 0, zone.QuestBattle.RowId, zone.PlaceName.ValueNullable?.Name.ExtractText() ?? string.Empty, zone.Name.ExtractText(),
                zone.ExVersion.RowId, zone.ExVersion.ValueNullable?.Name.ExtractText() ?? string.Empty));
        }
        return rows;
    }
}
