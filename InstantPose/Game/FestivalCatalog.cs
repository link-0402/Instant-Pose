using System.Numerics;
using System.Text.Json;

namespace InstantPose.Game;

/// <summary>A festival's phase as Brio's list names it.</summary>
internal readonly record struct FestivalPhase(ushort Id, string Name);

/// <summary>
/// Where a festival is refused (Brio's "Interactive Area"): a polygon on the ground of one zone, in world X and Z (the list's "Y" is the world's
/// Z), with the reason shown.
/// </summary>
internal sealed record FestivalArea(string Reason, uint Territory, Vector2[] Polygon);

/// <summary>A festival of Brio's list: id, name, whether it is unsafe (hidden and refused), its known phases and the area it is refused in.</summary>
internal sealed record FestivalEntry(ushort Id, string Name, bool Unsafe, FestivalPhase[] Phases, FestivalArea? Area);

/// <summary>
/// The festival list (p6-map row 128, decision 2): Brio's <c>Resources/Embedded/Data/Festivals.json</c> (GPL-3.0), shipped unmodified as
/// <c>Resources/Data/Festivals.json</c>, with its unsafe entries hidden and refused and its interactive areas kept
/// (<c>Game/World/FestivalService.cs</c>, <c>CheckFestivalRestrictions</c>, with Brio's even-odd point test of
/// <c>Core/NumericsExtensions.cs</c>, <c>IsPointInPolygon</c>). Only the list's festivals are offered; one the game has on that the list lacks
/// (or marks unsafe) shows by its id and is kept. No game access: the offline tests compile this file.
/// </summary>
internal sealed class FestivalCatalog
{
    /// <summary>The embedded list's resource name; the offline tests embed it under the same name.</summary>
    public const string Resource = "InstantPose.Data.Festivals.json";

    private readonly Dictionary<ushort, FestivalEntry> byId;

    public FestivalCatalog(IEnumerable<FestivalEntry> entries)
    {
        byId = [];
        foreach (var entry in entries)
            byId.TryAdd(entry.Id, entry);
        Entries = [.. byId.Values.OrderBy(entry => entry.Id)];
        Offered = [.. Entries.Where(entry => entry.Id != 0 && !entry.Unsafe)];
    }

    /// <summary>Every entry of the list, by id (unsafe ones and "None", id 0, included).</summary>
    public IReadOnlyList<FestivalEntry> Entries { get; }

    /// <summary>The festivals the picker offers: the list's, without "None" (id 0) and the unsafe ones.</summary>
    public IReadOnlyList<FestivalEntry> Offered { get; }

    public FestivalEntry? Find(ushort id) => byId.GetValueOrDefault(id);

    /// <summary>Whether <paramref name="id"/> may be put on or given a phase: in the list, not "None" and not unsafe.</summary>
    public bool IsOffered(ushort id) => Find(id) is { Unsafe: false } entry && entry.Id != 0;

    /// <summary>The name the World editor shows: the list's (unsafe ones marked), else the id alone.</summary>
    public string Name(ushort id) => Find(id) is { } entry ? entry.Unsafe ? $"{entry.Name} (unsafe)" : entry.Name : $"Festival {id}";

    /// <summary>The offered festivals whose name holds the search (case ignored) or whose id starts with it.</summary>
    public IEnumerable<FestivalEntry> Search(string search)
    {
        search = search.Trim();
        return search.Length == 0
            ? Offered
            : Offered.Where(entry => entry.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || entry.Id.ToString().StartsWith(search, StringComparison.Ordinal));
    }

    /// <summary>The list embedded in the assembly that compiled this file.</summary>
    public static FestivalCatalog Load()
    {
        using var stream = typeof(FestivalCatalog).Assembly.GetManifestResourceStream(Resource)
                           ?? throw new InvalidOperationException($"The resource {Resource} is missing.");
        // The reader drops the file's byte order mark, which JsonDocument would refuse.
        using var reader = new StreamReader(stream);
        return new FestivalCatalog(Parse(reader.ReadToEnd()));
    }

    /// <summary>
    /// The entries of Brio's list. Its keys are read case ignored: the entries say "Id", their phases "ID". A row without an id that fits a
    /// festival slot is skipped; an area without three points is left out.
    /// </summary>
    public static List<FestivalEntry> Parse(string json)
    {
        var list = new List<FestivalEntry>();
        using var document = JsonDocument.Parse(json);
        foreach (var row in document.RootElement.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || Number(row, "Id") is not { } id || id is < 0 or > ushort.MaxValue)
                continue;
            var name = Property(row, "Name") is { ValueKind: JsonValueKind.String } text ? text.GetString()?.Trim() ?? string.Empty : string.Empty;
            var unsafeEntry = Property(row, "Unsafe") is { ValueKind: JsonValueKind.True };
            var phases = new List<FestivalPhase>();
            if (Property(row, "Phases") is { ValueKind: JsonValueKind.Array } phaseRows)
                foreach (var phase in phaseRows.EnumerateArray())
                    if (phase.ValueKind == JsonValueKind.Object && Number(phase, "Id") is { } phaseId and >= 0 and <= ushort.MaxValue)
                        phases.Add(new FestivalPhase((ushort)phaseId, Property(phase, "Name") is { ValueKind: JsonValueKind.String } phaseName ? phaseName.GetString() ?? string.Empty : string.Empty));
            list.Add(new FestivalEntry((ushort)id, name.Length > 0 ? name : $"Festival {id}", unsafeEntry, [.. phases], Area(Property(row, "AreaExclusion"))));
        }
        return list;
    }

    /// <summary>
    /// Whether <paramref name="point"/> lies inside <paramref name="polygon"/> (Brio's even-odd test: a ray to +X crossing an odd number of
    /// edges). A point on an edge may count either way; fewer than three points hold nothing.
    /// </summary>
    public static bool Inside(Vector2 point, IReadOnlyList<Vector2> polygon)
    {
        if (polygon.Count < 3)
            return false;
        var inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var a = polygon[i];
            var b = polygon[j];
            if (a.Y > point.Y != b.Y > point.Y && point.X < (b.X - a.X) * (point.Y - a.Y) / (b.Y - a.Y) + a.X)
                inside = !inside;
        }
        return inside;
    }

    private static FestivalArea? Area(JsonElement? element)
    {
        if (element is not { ValueKind: JsonValueKind.Object } area || Number(area, "TerritoryType") is not { } territory || territory < 0)
            return null;
        var points = new List<Vector2>();
        if (Property(area, "Polygon") is { ValueKind: JsonValueKind.Array } polygon)
            foreach (var point in polygon.EnumerateArray())
                if (point.ValueKind == JsonValueKind.Object && Single(point, "X") is { } x && Single(point, "Y") is { } y)
                    points.Add(new Vector2(x, y));
        if (points.Count < 3)
            return null;
        var reason = Property(area, "Reason") is { ValueKind: JsonValueKind.String } text ? text.GetString() ?? string.Empty : string.Empty;
        return new FestivalArea(reason.Length > 0 ? reason : "Interactive Area", (uint)territory, [.. points]);
    }

    private static JsonElement? Property(JsonElement element, string name)
    {
        foreach (var property in element.EnumerateObject())
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                return property.Value;
        return null;
    }

    private static long? Number(JsonElement element, string name) =>
        Property(element, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt64(out var number) ? number : null;

    private static float? Single(JsonElement element, string name) =>
        Property(element, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetSingle(out var number) && float.IsFinite(number) ? number : null;
}
