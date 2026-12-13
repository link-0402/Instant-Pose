using System.Collections.Immutable;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace InstantPose.Game;

internal static partial class AnimationLibrary
{
    /// <summary>Reads the sheets and builds the list (Instant Edit's <c>AnimationLibrary.Read</c>). Slow enough to run off the framework thread.</summary>
    public static ImmutableArray<AnimationLibraryItem> Read(IDataManager data)
    {
        var timelines = data.GetExcelSheet<ActionTimeline>()
            .Where(row => row.RowId is > 0 and <= ushort.MaxValue)
            .Select(row => new TimelineRow((ushort)row.RowId, row.Key.ExtractText(), row.LoadType, row.Pause))
            .ToArray();
        var emotes = data.GetExcelSheet<Emote>().Select(row => new EmoteRow(row.RowId, row.Name.ExtractText(),
            row.TextCommand.IsValid ? row.TextCommand.Value.Command.ExtractText() : string.Empty,
            row.EmoteCategory.IsValid ? row.EmoteCategory.Value.Name.ExtractText() : string.Empty,
            [.. row.ActionTimeline.Select(t => t.RowId is > 0 and <= ushort.MaxValue ? (ushort)t.RowId : (ushort)0)])).ToArray();
        return Build(timelines, emotes);
    }
}
