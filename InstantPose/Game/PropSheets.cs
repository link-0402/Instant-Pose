using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace InstantPose.Game;

/// <summary>
/// The prop catalog and the stains, read once on first use, on a task (<see cref="SheetRead{T}"/>). The catalog is Brio's model database for props
/// (<c>Resources/Extra/ModelDatabase.cs</c>, GPL-3.0): every item of the Item sheet that goes in the main or off hand (weapons, shields and
/// tools), its <c>ModelMain</c> and its <c>ModelSub</c> when it has one, then the weapon entries of Anamnesis's prop list as Brio ships it
/// (<see cref="PropCatalog.ParseProps"/>), embedded unmodified. The stains are the Stain sheet's named rows, None first. The same reading gives
/// the Appearance window's gear list (<see cref="GearCatalog"/>, Brio's model database for gear): Brio's "None" and "Smallclothes", every
/// equippable item of the Item sheet with its icon by the slots its EquipSlotCategory gives it, then the prop list's weapon ids; and the glasses,
/// the Glasses sheet's named rows, None first.
/// </summary>
internal sealed class PropSheets : IDisposable
{
    private sealed record Lists(IReadOnlyList<PropEntry> Entries, Dictionary<PropModel, PropEntry> ByModel, IReadOnlyList<PropStain> Stains,
        Dictionary<byte, PropStain> StainById, IReadOnlyList<GearEntry> Gear, Dictionary<(int Slot, ulong Model), GearEntry> GearIndex,
        IReadOnlyList<GlassesEntry> Glasses, Dictionary<ushort, GlassesEntry> GlassesById, string? Problem);

    private readonly IDataManager data;
    private readonly IPluginLog log;
    private readonly SheetRead<Lists> lists;

    public PropSheets(IDataManager data, IPluginLog log)
    {
        this.data = data;
        this.log = log;
        lists = new SheetRead<Lists>(Read, error =>
        {
            log.Warning(error, "Could not read the prop catalog.");
            return new Lists([], [], [], [], [], [], [], [], error.Message);
        });
    }

    /// <summary>The named stains by id, None first; empty until read.</summary>
    public IReadOnlyList<PropStain> Stains => lists.Done?.Stains ?? [];

    /// <summary>The gear list, the specials first; empty until read.</summary>
    public IReadOnlyList<GearEntry> Gear => lists.Done?.Gear ?? [];

    /// <summary>The named glasses by id, None first; empty until read.</summary>
    public IReadOnlyList<GlassesEntry> Glasses => lists.Done?.Glasses ?? [];

    /// <summary>Why a sheet or the prop list couldn't be read, or null.</summary>
    public string? Problem => lists.Done?.Problem;

    /// <summary>Every prop entry, or null while the lists are read; the first call starts the read.</summary>
    public IReadOnlyList<PropEntry>? Load() => lists.Ask()?.Entries;

    /// <summary>The catalog's first entry with the model, or null (none, or not read yet).</summary>
    public PropEntry? Find(PropModel model) => lists.Ask()?.ByModel.GetValueOrDefault(model);

    /// <summary>The stain with the id, or null (not in the sheet, or not read yet).</summary>
    public PropStain? Stain(byte id) => lists.Ask() is { } read && read.StainById.TryGetValue(id, out var stain) ? stain : null;

    /// <summary>The gear list's first entry for the slot (<see cref="GearSlot"/>) and packed model, or null (none, or not read yet).</summary>
    public GearEntry? FindGear(int slot, ulong model) => lists.Ask()?.GearIndex.GetValueOrDefault((slot, model));

    /// <summary>The glasses with the id, or null (not in the sheet, or not read yet).</summary>
    public GlassesEntry? FindGlasses(ushort id) => lists.Ask() is { } read && read.GlassesById.TryGetValue(id, out var entry) ? entry : null;

    public void Dispose() => lists.Dispose();

    /// <summary>Everything, on the read's task; it ends early once <paramref name="stop"/> is cancelled.</summary>
    private Lists Read(CancellationToken stop)
    {
        var problems = new List<string>();
        var items = new List<PropEntry>();
        var gearItems = new List<GearEntry>();
        try
        {
            foreach (var item in data.GetExcelSheet<Item>().TakeWhile(_ => !stop.IsCancellationRequested))
            {
                if (item.EquipSlotCategory.ValueNullable is not { } slots)
                    continue;
                var category = new EquipCategory(slots.MainHand, slots.OffHand, slots.Head, slots.Body, slots.Gloves, slots.Waist, slots.Legs, slots.Feet,
                    slots.Ears, slots.Neck, slots.Wrists, slots.FingerL, slots.FingerR);
                if (category.Slots == 0)
                    continue;
                var name = Name(item.Name.ExtractText(), $"Item {item.RowId}");
                gearItems.AddRange(GearCatalog.FromItem(item.RowId, name, item.Icon, item.ModelMain, item.ModelSub, category));
                if (slots.MainHand != 1 && slots.OffHand != 1)
                    continue;
                if (PropCatalog.FromItem(item.ModelMain) is { } main)
                    items.Add(new PropEntry(main, name, PropSource.Item, item.RowId));
                if (PropCatalog.FromItem(item.ModelSub) is { } sub)
                    items.Add(new PropEntry(sub, name, PropSource.Item, item.RowId));
            }
        }
        catch (Exception error)
        {
            problems.Add($"the Item sheet: {error.Message}");
            log.Warning(error, "Could not read the Item sheet for the prop catalog.");
        }
        var props = new List<PropEntry>();
        try
        {
            using var stream = typeof(PropSheets).Assembly.GetManifestResourceStream(PropCatalog.PropsResource)
                               ?? throw new InvalidOperationException("the embedded prop list is missing");
            using var reader = new StreamReader(stream);
            props = PropCatalog.ParseProps(reader.ReadToEnd());
        }
        catch (Exception error)
        {
            problems.Add($"the prop list: {error.Message}");
            log.Warning(error, "Could not read the embedded prop list.");
        }
        var read = PropCatalog.Merge(items, props);
        var byModel = new Dictionary<PropModel, PropEntry>();
        foreach (var entry in read)
            byModel.TryAdd(entry.Model, entry);

        var named = new List<PropStain> { new(0, "None", 0) };
        try
        {
            foreach (var row in data.GetExcelSheet<Stain>())
            {
                if (row.RowId is 0 or > byte.MaxValue)
                    continue;
                var name = Name(row.Name.ExtractText(), string.Empty);
                if (name.Length > 0)
                    named.Add(new PropStain((byte)row.RowId, name, row.Color & 0xFFFFFF));
            }
        }
        catch (Exception error)
        {
            problems.Add($"the Stain sheet: {error.Message}");
            log.Warning(error, "Could not read the Stain sheet.");
        }

        var faces = new List<GlassesEntry> { new(0, "None", 0) };
        try
        {
            foreach (var row in data.GetExcelSheet<Lumina.Excel.Sheets.Glasses>())
            {
                if (row.RowId is 0 or > ushort.MaxValue)
                    continue;
                var name = Name(row.Name.ExtractText(), string.Empty);
                if (name.Length > 0)
                    faces.Add(new GlassesEntry((ushort)row.RowId, name, (uint)Math.Max(row.Icon, 0)));
            }
        }
        catch (Exception error)
        {
            problems.Add($"the Glasses sheet: {error.Message}");
            log.Warning(error, "Could not read the Glasses sheet.");
        }
        GearEntry[] gear = [.. GearCatalog.Specials, .. gearItems, .. GearCatalog.FromProps(props)];
        return new Lists(read, byModel, named, named.ToDictionary(stain => stain.Id), gear, GearCatalog.Index(gear), faces, faces.ToDictionary(entry => entry.Id),
            problems.Count > 0 ? string.Join("; ", problems) : null);
    }

    private static string Name(string text, string fallback) => text.Trim() is { Length: > 0 } name ? name : fallback;
}
