using System.Globalization;
using InstantPose.Game;
using Lumina;

// Usage: StageLayoutTool <game sqpack folder> <output folder> <territory id>...
// Writes tt<territory>.json for each zone (StageLayoutJson) and prints what it read.
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args.Length < 3)
{
    Console.Error.WriteLine("Usage: StageLayoutTool <game sqpack folder> <output folder> <territory id>...");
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
