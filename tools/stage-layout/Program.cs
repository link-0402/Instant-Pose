using System.Globalization;
using InstantPose.Game;
using Lumina;
using Lumina.Excel.Sheets;

// Usage: StageLayoutTool <game sqpack folder> <output folder> <territory id>...
// Writes tt<territory>.json for each zone (StageLayoutJson) and prints what it read.
// StageLayoutTool duties <game sqpack folder>: prints the duty picker's list (DutyCatalog) by kind, and the ContentType sheet.
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args.Length >= 2 && args[0] == "duties")
{
    var game = new GameData(args[1], new LuminaOptions { PanicOnSheetChecksumMismatch = false });
    foreach (var type in game.GetExcelSheet<ContentType>()!)
        if (type.Name.ExtractText() is { Length: > 0 } name)
            Console.WriteLine($"ContentType {type.RowId}: {name}{(DutyCatalog.ContentKinds.TryGetValue(type.RowId, out var mapped) ? $" -> {mapped}" : string.Empty)}");
    var rows = DutyRows.Read(game);
    var entries = DutyCatalog.Build(rows);
    Console.WriteLine($"{rows.Count} rows with a level path, {rows.Count(DutyCatalog.Excluded)} left out, {entries.Count} zones listed");
    foreach (var kind in entries.GroupBy(entry => entry.Kind))
        Console.WriteLine($"{kind.Key}: {kind.Count()} ({string.Join(", ", kind.Take(4).Select(entry => $"{entry.Territory} {entry.Label}"))})");
    foreach (var id in args[2..].Select(uint.Parse))
        Console.WriteLine(entries.FirstOrDefault(entry => entry.Territory == id) is { } found ? $"{id}: {found}"
            : rows.FirstOrDefault(row => row.Territory == id) is not { } row ? $"{id}: no level path"
            : DutyCatalog.Excluded(row) ? $"{id}: left out ({row})"
            : $"{id}: listed as {entries.First(entry => entry.Bg == row.Bg).Label}, which shares its level path");
    return 0;
}
if (args.Length < 3)
{
    Console.Error.WriteLine("Usage: StageLayoutTool <game sqpack folder> <output folder> <territory id>... | StageLayoutTool duties <game sqpack folder> [<territory id>...]");
    return 2;
}
var data = new GameData(args[0], new LuminaOptions { PanicOnSheetChecksumMismatch = false });
Directory.CreateDirectory(args[1]);
foreach (var id in args[2..].Select(uint.Parse))
{
    var layout = StageReader.Read(data, id);
    var path = Path.Combine(args[1], $"tt{id}.json");
    File.WriteAllText(path, StageLayoutJson.Write(layout).Replace("\n", "\r\n"));
    Console.WriteLine($"{id} {layout.Name}: {layout.Bg}, {layout.Layers.Length} layers, {layout.Layers.Sum(layer => layer.Instances.Length)} instances, "
        + $"{layout.Groups.Length} groups with timelines, {layout.Terrain?.Plates.Length ?? 0} plates, envb {layout.Envb}, weathers "
        + $"{string.Join(" ", layout.Weathers.Select(weather => $"{weather.Id}:{weather.Rate}"))} -> {path}");
    foreach (var problem in layout.Problems)
        Console.WriteLine($"  problem: {problem}");
}
return 0;
