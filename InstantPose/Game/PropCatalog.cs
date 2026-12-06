using System.Text.Json;

namespace InstantPose.Game;

/// <summary>Where a catalog entry comes from: the game's Item sheet (a weapon or tool), or Anamnesis's prop list as Brio ships it.</summary>
internal enum PropSource
{
    Item,
    Prop,
}

/// <summary>A prop the catalog offers: its model, its name, where it comes from, the item's row (0 for the prop list), and the prop list's description.</summary>
internal sealed record PropEntry(PropModel Model, string Name, PropSource Source, uint ItemId = 0, string? Description = null);

/// <summary>A row of the Stain sheet: its id (0 is none), name and colour (0xRRGGBB).</summary>
internal readonly record struct PropStain(byte Id, string Name, uint Color);

/// <summary>
/// The prop catalog's rules, free of the game: a weapon's model ids decoded from an Item sheet row's <c>ModelMain</c> and <c>ModelSub</c>
/// (Brio's <c>Resources/Extra/ModelDatabase.cs</c>, GPL-3.0: the main and off hand models of each equippable item), Anamnesis's prop list as
/// Brio ships it (<c>Resources/Embedded/Data/Props.json</c>: "set, secondary, variant" ids, the weapon ones only), the entries merged with
/// exact repeats dropped, a search by name or ids, and the favourites and recents kept in the configuration as packed model ids (Brio's
/// catalog quick access). No game access: the offline tests compile this file.
/// </summary>
internal static class PropCatalog
{
    /// <summary>The embedded prop list's resource name; the offline tests embed it under the same name.</summary>
    public const string PropsResource = "InstantPose.Data.Props.json";

    public const int MaxFavourites = 40;
    public const int MaxRecents = 12;

    /// <summary>The model of a weapon item's <c>ModelMain</c> or <c>ModelSub</c>, or null when it has none (model set 0).</summary>
    public static PropModel? FromItem(ulong value) => PropModel.FromValue(value) is { IsEmpty: false } model ? model : null;

    /// <summary>
    /// The weapon entries of Anamnesis's prop list: those whose id has three parts ("set, secondary, variant"; two parts are an equipment piece,
    /// which a weapon model can't draw) and a model set. A row that doesn't read is skipped.
    /// </summary>
    public static List<PropEntry> ParseProps(string json)
    {
        var read = new List<PropEntry>();
        using var document = JsonDocument.Parse(json);
        foreach (var row in document.RootElement.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || Text(row, "Id") is not { } id || Text(row, "Name") is not { Length: > 0 } name)
                continue;
            if (ParseIds(id) is not { IsEmpty: false } model)
                continue;
            read.Add(new PropEntry(model, name.Trim(), PropSource.Prop, 0, Text(row, "Description")?.Trim() is { Length: > 0 } description ? description : null));
        }
        return read;
    }

    /// <summary>Three ids, "9001, 269, 1" (commas, spaces or dashes between), or null.</summary>
    public static PropModel? ParseIds(string text)
    {
        var parts = text.Split([',', ' ', '-'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3)
            return null;
        return ushort.TryParse(parts[0], out var set) && ushort.TryParse(parts[1], out var secondary) && ushort.TryParse(parts[2], out var variant)
            ? new PropModel(set, secondary, variant)
            : null;
    }

    /// <summary>The items first, then the prop list, each name and model once.</summary>
    public static List<PropEntry> Merge(IEnumerable<PropEntry> items, IEnumerable<PropEntry> props)
    {
        var seen = new HashSet<(PropModel, string)>();
        return [.. items.Concat(props).Where(entry => seen.Add((entry.Model, entry.Name.ToLowerInvariant())))];
    }

    /// <summary>The entries whose name holds the search (case ignored), or whose ids start with it ("9001", "9001, 269" or "9001-269-1").</summary>
    public static IEnumerable<PropEntry> Search(IEnumerable<PropEntry> entries, string search)
    {
        search = search.Trim();
        if (search.Length == 0)
            return entries;
        var ids = string.Join(", ", search.Split([',', ' ', '-'], StringSplitOptions.RemoveEmptyEntries));
        var numeric = ids.Length > 0 && ids.All(c => char.IsDigit(c) || c is ',' or ' ');
        return entries.Where(entry => entry.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                                      numeric && entry.Model.ToString().StartsWith(ids, StringComparison.Ordinal));
    }

    /// <summary>Puts the model first in the recents, once, keeping at most <see cref="MaxRecents"/>.</summary>
    public static void PushRecent(List<ulong> recents, PropModel model)
    {
        recents.Remove(model.Value);
        recents.Insert(0, model.Value);
        if (recents.Count > MaxRecents)
            recents.RemoveRange(MaxRecents, recents.Count - MaxRecents);
    }

    /// <summary>Makes the model a favourite or not; why not, or null: past <see cref="MaxFavourites"/> a new one is refused.</summary>
    public static string? SetFavourite(List<ulong> favourites, PropModel model, bool favourite)
    {
        if (!favourite)
        {
            favourites.Remove(model.Value);
            return null;
        }
        if (favourites.Contains(model.Value))
            return null;
        if (favourites.Count >= MaxFavourites)
            return $"You can have up to {MaxFavourites} favourite props. Remove one first.";
        favourites.Add(model.Value);
        return null;
    }

    /// <summary>The stains a picker offers: the named ones by id, "None" (0) first; the search in the name or the id.</summary>
    public static IEnumerable<PropStain> SearchStains(IEnumerable<PropStain> stains, string search)
    {
        search = search.Trim();
        return stains.Where(stain => search.Length == 0 || stain.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                                     stain.Id.ToString().Equals(search, StringComparison.Ordinal));
    }

    private static string? Text(JsonElement row, string name) =>
        row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
