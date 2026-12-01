using System.Collections.Immutable;

namespace InstantPose.Posing;

/// <summary>
/// Which bones the posing window's tree, the dots on the character and the selection groups show, by Brio's categories: adapted
/// from Brio's <c>Game/Posing/BoneFilter.cs</c> for the body slot. A bone shows when a prefix of an enabled filter starts its name,
/// or, when no filter's prefix does, while <see cref="BoneCategories.Other"/> is enabled; <c>n_throw</c> never shows. On top, Ktisis's
/// NSFW switch (<c>Data/Config/Sections/CategoryConfig.cs</c> <c>ShowNsfwBones</c>, applied in <c>Scene/Factory/Builders/PoseBuilder.cs</c>):
/// while it is off, a bone an NSFW filter names never shows, whatever is enabled. The filter only shows and hides; the writer keeps
/// applying every edit. Starts as Brio's overlay filter (<see cref="BoneCategories.OffByDefault"/>). Pure; the offline tests compile it.
/// </summary>
internal sealed class BoneFilter
{
    private readonly (string Prefix, string Category)[] prefixes;
    private readonly HashSet<string> filters;
    private readonly HashSet<string> enabled = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> cache = new(StringComparer.Ordinal);
    private bool showNsfw;

    public BoneFilter(ImmutableArray<BoneCategory> categories, bool showNsfw = false)
    {
        Categories = categories;
        this.showNsfw = showNsfw;
        prefixes = [.. categories.Where(category => !category.IsGroup).SelectMany(category => category.Entries.Select(prefix => (prefix, category.Id)))];
        filters = categories.Where(category => !category.IsGroup).Select(category => category.Id).ToHashSet(StringComparer.Ordinal);
        Reset();
    }

    /// <summary>The groups and filters in the file's order.</summary>
    public ImmutableArray<BoneCategory> Categories { get; }

    /// <summary>Goes up whenever what shows changes, so views built from the filter know to build again.</summary>
    public int Version { get; private set; }

    /// <summary>The NSFW switch: whether the bones an NSFW filter names can show.</summary>
    public bool ShowNsfw
    {
        get => showNsfw;
        set
        {
            if (showNsfw == value)
                return;
            showNsfw = value;
            Changed();
        }
    }

    /// <summary>The enabled filters, in the file's order.</summary>
    public string[] Enabled => [.. Categories.Where(category => !category.IsGroup && enabled.Contains(category.Id)).Select(category => category.Id)];

    public bool IsEnabled(string id) => enabled.Contains(id);

    /// <summary>Whether the editor offers <paramref name="category"/>: an NSFW filter only while the switch is on, a group while it has a filter offered.</summary>
    public bool Offered(BoneCategory category) =>
        !category.IsGroup ? showNsfw || !category.IsNsfw : Members(category).Any(Offered);

    /// <summary>A group's offered filters.</summary>
    public IEnumerable<BoneCategory> Members(BoneCategory group) =>
        Categories.Where(category => !category.IsGroup && group.Entries.Contains(category.Id) && (showNsfw || !category.IsNsfw));

    /// <summary>A group's tick: true when every offered filter in it is enabled, false when none is, null between (Brio's tri-state box).</summary>
    public bool? GroupState(BoneCategory group)
    {
        var members = Members(group).ToArray();
        var on = members.Count(member => enabled.Contains(member.Id));
        return on == members.Length ? true : on == 0 ? false : null;
    }

    /// <summary>Enables or disables a filter, or every offered filter of a group. Unknown ids change nothing.</summary>
    public void Set(string id, bool on)
    {
        var category = Categories.FirstOrDefault(category => category.Id == id);
        if (category == null)
            return;
        foreach (var filter in category.IsGroup ? Members(category).Select(member => member.Id) : [id])
            _ = on ? enabled.Add(filter) : enabled.Remove(filter);
        Changed();
    }

    /// <summary>Every filter on (Brio's Select All) or off (Select None).</summary>
    public void All(bool on)
    {
        enabled.Clear();
        if (on)
            enabled.UnionWith(filters);
        Changed();
    }

    /// <summary>Only <paramref name="id"/>'s filters on (Brio's right click).</summary>
    public void Only(string id)
    {
        enabled.Clear();
        Set(id, true);
    }

    /// <summary>Exactly these filters on, as a preset lists them; ids the categories don't have are skipped.</summary>
    public void SetEnabled(IEnumerable<string> ids)
    {
        enabled.Clear();
        enabled.UnionWith(ids.Where(filters.Contains));
        Changed();
    }

    /// <summary>Back to Brio's overlay filter: every filter on but <see cref="BoneCategories.OffByDefault"/>.</summary>
    public void Reset() => SetEnabled(filters.Except(BoneCategories.OffByDefault));

    /// <summary>The filters whose prefixes start <paramref name="bone"/>'s name, in the file's order; none means <see cref="BoneCategories.Other"/>.</summary>
    public string[] CategoriesOf(string bone) =>
        [.. prefixes.Where(entry => bone.StartsWith(entry.Prefix, StringComparison.Ordinal)).Select(entry => entry.Category).Distinct()];

    /// <summary>Whether an NSFW filter names <paramref name="bone"/>, so it shows only while the switch is on.</summary>
    public bool IsNsfw(string bone) =>
        prefixes.Any(entry => BoneCategories.Nsfw.Contains(entry.Category) && bone.StartsWith(entry.Prefix, StringComparison.Ordinal));

    /// <summary>Whether the NSFW switch hides <paramref name="bone"/>.</summary>
    public bool Gated(string bone) => !showNsfw && IsNsfw(bone);

    /// <summary>Whether <paramref name="bone"/> shows (Brio's <c>IsBoneValid</c> for the body slot, with the NSFW switch).</summary>
    public bool Shows(string bone)
    {
        if (cache.TryGetValue(bone, out var shows))
            return shows;
        shows = Decide(bone);
        cache[bone] = shows;
        return shows;
    }

    private bool Decide(string bone)
    {
        if (BoneCategories.Excluded.Any(prefix => bone.StartsWith(prefix, StringComparison.Ordinal)) || Gated(bone))
            return false;
        var found = false;
        foreach (var (prefix, category) in prefixes)
        {
            if (!bone.StartsWith(prefix, StringComparison.Ordinal))
                continue;
            found = true;
            if (enabled.Contains(category))
                return true;
        }
        return !found && enabled.Contains(BoneCategories.Other);
    }

    private void Changed()
    {
        cache.Clear();
        Version++;
    }
}

/// <summary>
/// Named sets of enabled filters kept in the configuration, after Ktisis's bone presets (<c>Data/Config/Sections/PresetConfig.cs</c>, a
/// name to a set, edited in <c>Interface/Components/Config/PresetEditor.cs</c>): Ktisis's name bones, these name Brio's filters. Pure;
/// the presets are a plain dictionary the configuration holds.
/// </summary>
internal static class CategoryPresets
{
    /// <summary>Why <paramref name="name"/> can't name a preset, or null when it can.</summary>
    public static string? Problem(string? name) => string.IsNullOrWhiteSpace(name) ? "Give the preset a name." : null;

    /// <summary>Saves the filter's enabled filters as <paramref name="name"/> (trimmed), replacing a preset of that name.</summary>
    public static string Save(IDictionary<string, List<string>> presets, string name, BoneFilter filter)
    {
        if (Problem(name) is { } problem)
            throw new ArgumentException(problem);
        name = name.Trim();
        presets[name] = [.. filter.Enabled];
        return name;
    }

    /// <summary>Sets the filter to the preset's filters. False when there is no such preset. The NSFW switch still hides what it hides.</summary>
    public static bool Apply(IDictionary<string, List<string>> presets, string name, BoneFilter filter)
    {
        if (!presets.TryGetValue(name, out var ids))
            return false;
        filter.SetEnabled(ids);
        return true;
    }

    public static bool Delete(IDictionary<string, List<string>> presets, string name) => presets.Remove(name);

    /// <summary>The presets' names, sorted as the editor lists them.</summary>
    public static string[] Names(IDictionary<string, List<string>> presets) => [.. presets.Keys.Order(StringComparer.OrdinalIgnoreCase)];
}
