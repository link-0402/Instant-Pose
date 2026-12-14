using System.Numerics;
using System.Text;
using Lumina;
using Lumina.Data.Files;
using Lumina.Excel.Sheets;
using LayerCommon = Lumina.Data.Parsing.Layer.LayerCommon;
using LayoutTransformation = Lumina.Data.Parsing.Common.Transformation;

namespace InstantPose.Game;

/// <summary>
/// Reads a duty zone's layout from the game's files (<see cref="StageLayout"/>), the way the Beyond the Stars manifest was made (the vault's
/// Duty Scene Rebuild): the TerritoryType row's level file (<c>.lvb</c>) names the layout files (<c>.lgb</c>) and the environment file
/// (<c>.envb</c>); each layer's top-level instances are taken with their transform (the lgb's Euler angles applied X, then Y, then Z, as a
/// quaternion); each shared group file's timelines are read from its own table, by the slot the game's play takes (the table at
/// <c>0x14 + I(0x24)</c>, 0x2C-byte entries with the id at 0 and the name at 4; the slot block at <c>0x14 + I(0x34)</c>, timeline ids in its
/// bytes 5 to 20), and the shared group files nested in it (<see cref="MaxNestedDepth"/>); the terrain's plates come from <c>bgplate/terrain.tera</c>; the weathers from the zone's WeatherRate; the name from the duty
/// (ContentFinderCondition) when the zone has one, else from its place. A file that fails is listed in the layout's problems, not thrown; a
/// zone without a level file throws <see cref="InvalidDataException"/>. Uses Lumina alone, so the plugin (Dalamud's game data) and the layout
/// tool (<c>tools/stage-layout</c>, a game folder) run the same reader. Any thread: it only reads files.
/// </summary>
internal static class StageReader
{
    private const int TimelineSlots = 16;

    /// <summary>How deep nested shared groups are listed below a top-level one (four levels in all, as deep as the stage's walk goes), and how many at most.</summary>
    public const int MaxNestedDepth = 3, MaxNested = 256;

    public static StageLayout Read(GameData data, uint territory)
    {
        var row = data.GetExcelSheet<TerritoryType>()?.GetRowOrDefault(territory) ?? throw new InvalidDataException($"There is no zone {territory}.");
        var bg = row.Bg.ExtractText();
        if (bg.Length == 0)
            throw new InvalidDataException($"The zone {territory} has no layout.");
        var level = $"bg/{bg}.lvb";
        var levelAt = bg.LastIndexOf("/level/", StringComparison.Ordinal);
        var folder = $"bg/{bg[..(levelAt >= 0 ? levelAt + 1 : bg.LastIndexOf('/') + 1)]}";
        var file = data.GetFile(level) ?? throw new InvalidDataException($"The zone {territory}'s level file {level} isn't in the game.");
        var problems = new List<string>();
        var strings = PathStrings(file.Data);
        var envb = strings.FirstOrDefault(text => text.EndsWith(".envb", StringComparison.Ordinal));

        var layers = new List<StageLayoutLayer>();
        foreach (var path in strings.Where(text => text.EndsWith(".lgb", StringComparison.Ordinal)).Distinct())
        {
            LgbFile? lgb = null;
            try
            {
                lgb = data.GetFile<LgbFile>(path);
            }
            catch (Exception e)
            {
                problems.Add($"{path}: {e.GetType().Name}: {e.Message}");
                continue;
            }
            if (lgb == null)
            {
                problems.Add($"{path} isn't in the game.");
                continue;
            }
            var name = Path.GetFileNameWithoutExtension(path);
            foreach (var layer in lgb.Layers)
                layers.Add(new StageLayoutLayer(name, layer.Name ?? string.Empty, layer.LayerId, layer.FestivalID,
                    [.. (layer.InstanceObjects ?? []).Select(instance => Instance(data, instance, problems))]));
        }

        var groups = new List<StageLayoutGroup>();
        var children = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var path in layers.SelectMany(layer => layer.Instances).Where(instance => instance.Kind == StageInstanceKind.SG && instance.Path.Length > 0)
                     .Select(instance => instance.Path).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            try
            {
                if (data.GetFile(path)?.Data is not { } bytes)
                {
                    problems.Add($"{path} isn't in the game.");
                    continue;
                }
                var timelines = Timelines(bytes, path, problems);
                var nested = Nested(data, path, children, problems);
                if (timelines.Length > 0 || nested.Length > 0)
                    groups.Add(new StageLayoutGroup(path, timelines, nested.Length > 0 ? nested : null));
            }
            catch (Exception e)
            {
                problems.Add($"{path}: {e.GetType().Name}: {e.Message}");
            }
        }

        StageLayoutTerrain? terrain = null;
        var teraPath = $"{folder}bgplate/terrain.tera";
        try
        {
            if (data.FileExists(teraPath) && data.GetFile<TeraFile>(teraPath) is { } tera)
                terrain = new StageLayoutTerrain(teraPath, tera.PlateSize, [.. Enumerable.Range(0, (int)tera.PlateCount).Select(index =>
                {
                    var centre = tera.GetPlatePosition(index);
                    return new StageLayoutPlate(index, $"{folder}bgplate/{index:D4}.mdl", centre.X, centre.Y);
                })]);
        }
        catch (Exception e)
        {
            problems.Add($"{teraPath}: {e.GetType().Name}: {e.Message}");
        }

        var weathers = new List<StageLayoutWeather>();
        if (row.WeatherRate.ValueNullable is { } rates)
            for (var index = 0; index < rates.Weather.Count && index < rates.Rate.Count; index++)
                if (rates.Weather[index].RowId != 0 && rates.Rate[index] > 0)
                    weathers.Add(new StageLayoutWeather(rates.Weather[index].RowId, rates.Rate[index]));

        var duty = row.ContentFinderCondition.RowId != 0 ? row.ContentFinderCondition.ValueNullable?.Name.ExtractText() : null;
        var title = string.IsNullOrWhiteSpace(duty) ? row.PlaceName.ValueNullable?.Name.ExtractText() : duty;
        if (string.IsNullOrWhiteSpace(title))
            title = row.Name.ExtractText();
        if (string.IsNullOrWhiteSpace(title))
            title = $"Zone {territory}";
        title = char.ToUpperInvariant(title[0]) + title[1..];

        return new StageLayout(territory, title, folder, envb, [.. weathers], [.. layers], terrain, [.. groups], [.. problems]);
    }

    /// <summary>A top-level instance by kind, its transform as the zone places it.</summary>
    private static StageLayoutInstance Instance(GameData data, LayerCommon.InstanceObject instance, List<string> problems)
    {
        var (position, rotation, scale) = Transform(instance.Transform);
        StageLayoutInstance Of(StageInstanceKind kind, string? path) => new(kind, instance.InstanceId, path ?? string.Empty, position, rotation, scale);
        switch (instance.Object)
        {
            case LayerCommon.BGInstanceObject part:
                return Of(StageInstanceKind.BG, part.AssetPath);
            case LayerCommon.SharedGroupInstanceObject group:
                return Of(StageInstanceKind.SG, group.AssetPath);
            case LayerCommon.VFXInstanceObject vfx:
                return Of(StageInstanceKind.VFX, vfx.AssetPath) with { Fade = [vfx.FadeNearStart, vfx.FadeNearEnd, vfx.FadeFarStart, vfx.FadeFarEnd] };
            case LayerCommon.LightInstanceObject light:
                var color = light.DiffuseColorHDRI;
                return Of(StageInstanceKind.Light, null) with
                {
                    Light = new StageLayoutLight(light.LightType.ToString(), color.Red, color.Green, color.Blue, color.Intensity, light.Attenuation, light.RangeRate,
                        light.ConeDegree, light.AttenuationConeCoefficient, light.SpecularEnabled != 0),
                };
            case LayerCommon.PopRangeInstanceObject pop:
                return Of(StageInstanceKind.PopRange, null) with { Pop = pop.PopType.ToString() };
            case LayerCommon.EventInstanceObject eventObject:
                string? sgb = null;
                try
                {
                    sgb = data.GetExcelSheet<EObj>()?.GetRowOrDefault(eventObject.ParentData.BaseId)?.SgbPath.ValueNullable?.SgbPath.ExtractText();
                }
                catch (Exception e)
                {
                    problems.Add($"EObj {eventObject.ParentData.BaseId}: {e.GetType().Name}: {e.Message}");
                }
                return Of(StageInstanceKind.EObj, sgb);
            default:
                return Of(StageInstanceKind.Other, null) with { Type = instance.AssetType.ToString() };
        }
    }

    /// <summary>
    /// The shared group files nested in the group's file, breadth first, at most <see cref="MaxNestedDepth"/> levels below it and
    /// <see cref="MaxNested"/> in all, each once (the group's own path left out); each file's own groups read once (<paramref name="children"/>).
    /// </summary>
    private static string[] Nested(GameData data, string path, Dictionary<string, string[]> children, List<string> problems)
    {
        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { path };
        var level = new List<string> { path };
        for (var depth = 0; depth < MaxNestedDepth && level.Count > 0 && found.Count < MaxNested; depth++)
        {
            var next = new List<string>();
            foreach (var parent in level)
                foreach (var child in Children(data, parent, children, problems))
                    if (found.Count < MaxNested && seen.Add(child))
                    {
                        found.Add(child);
                        next.Add(child);
                    }
            level = next;
        }
        return [.. found];
    }

    /// <summary>The shared group files a group's file places directly (its layers' shared group instances); none when it doesn't read, a problem.</summary>
    private static string[] Children(GameData data, string path, Dictionary<string, string[]> children, List<string> problems)
    {
        if (children.TryGetValue(path, out var known))
            return known;
        string[] found = [];
        try
        {
            if (data.GetFile<SgbFile>(path) is { } sgb)
                found = [.. sgb.LayerGroups.SelectMany(group => group.Layers ?? []).SelectMany(layer => layer.InstanceObjects ?? [])
                    .Select(instance => instance.Object).OfType<LayerCommon.SharedGroupInstanceObject>()
                    .Select(group => group.AssetPath).Where(asset => !string.IsNullOrEmpty(asset)).Distinct(StringComparer.Ordinal)!];
        }
        catch (Exception e)
        {
            problems.Add($"{path}: its nested groups couldn't be read: {e.GetType().Name}: {e.Message}");
        }
        children[path] = found;
        return found;
    }

    /// <summary>The lgb's transform: scale, then the Euler angles X, Y, Z (radians), then the translation (the manifest's convention).</summary>
    public static (Vector3 Position, Quaternion Rotation, Vector3 Scale) Transform(LayoutTransformation transform)
    {
        var turn = Matrix4x4.CreateRotationX(transform.Rotation.X) * Matrix4x4.CreateRotationY(transform.Rotation.Y) * Matrix4x4.CreateRotationZ(transform.Rotation.Z);
        return (new Vector3(transform.Translation.X, transform.Translation.Y, transform.Translation.Z), Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(turn)),
            new Vector3(transform.Scale.X, transform.Scale.Y, transform.Scale.Z));
    }

    /// <summary>
    /// A shared group file's timelines by slot: each of the 16 slot bytes names a timeline id (0 for none), whose name comes from the table.
    /// Empty without a table; an offset outside the file is a problem, not a throw.
    /// </summary>
    public static StageLayoutTimeline[] Timelines(byte[] bytes, string path, List<string> problems)
    {
        const int Base = 0x14, EntrySize = 0x2C;
        int Int(int offset) => offset >= 0 && offset + 4 <= bytes.Length ? BitConverter.ToInt32(bytes, offset)
            : throw new InvalidDataException($"offset 0x{offset:X} is outside the file");
        try
        {
            var table = Base + Int(0x24);
            var list = table + Int(table);
            var count = Int(table + 4);
            if (count <= 0)
                return [];
            if (count > 256)
                throw new InvalidDataException($"{count} timelines");
            var names = new Dictionary<int, string>();
            for (var index = 0; index < count; index++)
            {
                var entry = list + index * EntrySize;
                names[Int(entry)] = Text(bytes, entry + Int(entry + 4));
            }
            // The slot block: the game reads it at 0x34; the first survey's 0x28 held the same offset in every file it read.
            var block = Base + Int(0x34);
            if (Int(0x28) != Int(0x34))
                problems.Add($"{path}: its slot block offsets differ (0x28: 0x{Int(0x28):X}, 0x34: 0x{Int(0x34):X}); 0x34 was used");
            if (block + 5 + TimelineSlots > bytes.Length)
                throw new InvalidDataException("the slot block is outside the file");
            var timelines = new List<StageLayoutTimeline>();
            for (var slot = 0; slot < TimelineSlots; slot++)
                if (bytes[block + 5 + slot] is not 0 and var id && names.TryGetValue(id, out var name) && name.Length > 0)
                    timelines.Add(new StageLayoutTimeline((uint)slot, name));
            // A timeline in no slot (The Final Day's sgvf_u5fb_b2409 has 13) can't be played by slot: it isn't listed.
            return [.. timelines];
        }
        catch (InvalidDataException e)
        {
            problems.Add($"{path}: its timelines couldn't be read: {e.Message}");
            return [];
        }
    }

    private static string Text(byte[] bytes, int offset)
    {
        if (offset < 0 || offset >= bytes.Length)
            throw new InvalidDataException($"a name at 0x{offset:X} is outside the file");
        var end = offset;
        while (end < bytes.Length && bytes[end] != 0)
            end++;
        return Encoding.UTF8.GetString(bytes, offset, end - offset);
    }

    /// <summary>The level file's game paths: its printable runs of eight or more characters that hold a slash.</summary>
    private static List<string> PathStrings(byte[] bytes)
    {
        var found = new List<string>();
        var run = new StringBuilder();
        foreach (var value in bytes.Append((byte)0))
        {
            if (value is >= 0x20 and < 0x7F)
            {
                run.Append((char)value);
                continue;
            }
            if (run.Length >= 8 && run.ToString().Contains('/'))
                found.Add(run.ToString());
            run.Clear();
        }
        return found;
    }
}
