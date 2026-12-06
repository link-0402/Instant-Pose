using System.Collections.Immutable;
using System.Text.Json;

namespace InstantPose.Posing;

/// <summary>
/// One of Brio's bone categories: a filter (the bones whose names start with one of <see cref="Entries"/>) or a group of filters
/// (<see cref="IsGroup"/>, its entries the filters' ids). An NSFW filter shows only while the NSFW switch is on (Ktisis's design).
/// </summary>
internal sealed record BoneCategory(string Id, string Name, bool IsGroup, ImmutableArray<string> Entries, bool IsNsfw);

/// <summary>
/// Brio's bone categories (<c>Game/Posing/BoneCategories.cs</c> reading <c>Resources/Embedded/Data/BoneCategories.json</c>, embedded
/// here unchanged), with Brio's English names from its <c>en.json</c>. Ktisis marks its IVCS genital and bottom categories NSFW
/// (<c>Data/Schema/Categories.xml</c>); the same three of Brio's are marked here. Pure; the offline tests compile this file and embed
/// the same JSON under the same name.
/// </summary>
internal static class BoneCategories
{
    public const string Resource = "InstantPose.Data.BoneCategories.json";

    /// <summary>The filter that takes every bone no other filter names.</summary>
    public const string Other = "other";

    /// <summary>The filters hidden behind the NSFW switch, as Ktisis's <c>PenisIvcs</c>, <c>VaginaIvcs</c> and <c>BottomIvcs</c>.</summary>
    public static readonly ImmutableHashSet<string> Nsfw = ["ivcsPenis", "ivcsVagina", "ivcsButt"];

    /// <summary>The filters Brio's overlay starts with off (<c>Entities/Actor/ActorEntity.cs</c>, <c>OnAttached</c>).</summary>
    public static readonly ImmutableArray<string> OffByDefault = ["ex", "weapon", "clothing", "legacy", "other"];

    /// <summary>Bones no filter ever shows (Brio's <c>BoneFilter</c> excludes <c>n_throw</c>).</summary>
    public static readonly ImmutableArray<string> Excluded = ["n_throw"];

    // Brio's names (Resources/Embedded/Language/en.json, bone_categories).
    private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal)
    {
        ["headCategory"] = "Head bones", ["bodyCategory"] = "Body bones", ["ivcsCategory"] = "IVCS bones", ["otherCategory"] = "Other bones",
        ["body"] = "Body", ["head"] = "Head", ["hair"] = "Hair", ["face"] = "Face", ["eyes"] = "Eyes", ["lips"] = "Lips", ["jaw"] = "Jaw",
        ["legs"] = "Legs", ["tail"] = "Tail", ["ears"] = "Ears", ["handsLeft"] = "Right arm", ["handsRight"] = "Left arm",
        ["ivcsHandsRight"] = "IVCS right arm", ["ivcsHandsLeft"] = "IVCS left arm", ["ivcsPenis"] = "IVCS penis", ["ivcsVagina"] = "IVCS vagina",
        ["ivcsAbdomen"] = "IVCS chest and abdomen", ["ivcsLegs"] = "IVCS legs and feet", ["ivcsButt"] = "IVCS butt", ["clothing"] = "Clothes",
        ["weapon"] = "Weapons", ["ex"] = "Dawntrail extras", ["legacy"] = "Legacy", ["other"] = "Other",
    };

    /// <summary>The categories embedded in the assembly that compiled this file.</summary>
    public static ImmutableArray<BoneCategory> Load()
    {
        using var stream = typeof(BoneCategories).Assembly.GetManifestResourceStream(Resource)
                           ?? throw new InvalidOperationException($"The resource {Resource} is missing.");
        return Parse(stream);
    }

    /// <summary>
    /// The categories in the file's order. Brio's file has trailing commas. Brio's prop and ornament filters name no bones and apply
    /// only to those slots; the posing window shows the body, so they are left out.
    /// </summary>
    public static ImmutableArray<BoneCategory> Parse(Stream json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var categories = ImmutableArray.CreateBuilder<BoneCategory>();
        foreach (var entry in document.RootElement.GetProperty("Categories").EnumerateObject())
        {
            var group = string.Equals(entry.Value.GetProperty("Type").GetString(), "Category", StringComparison.Ordinal);
            ImmutableArray<string> entries = [.. entry.Value.GetProperty("Bones").EnumerateArray().Select(item => item.GetString() ?? string.Empty)];
            if (!group && entries.Length == 0 && entry.Name != Other)
                continue;
            categories.Add(new BoneCategory(entry.Name, Names.GetValueOrDefault(entry.Name, entry.Name), group, entries, Nsfw.Contains(entry.Name)));
        }
        return categories.ToImmutable();
    }
}
