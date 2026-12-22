using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace InstantPose.Game;

/// <summary>
/// The Appearance window's data, read once on first use, on the framework thread only: asked from anywhere else, it is read on the next tick
/// (<see cref="Tick"/>), as <see cref="StatusCatalog"/> reads. The CharaMakeType rows (with the CharaMakeCustomize sheet for the hairstyles and
/// face paints) made into each tribe and sex's menus (<see cref="CustomizeMenus.Build"/>), and <c>human.cmp</c>'s colours
/// (<see cref="HumanCmp"/>). A tribe and sex's face and hair lists are checked against the game's files the first time they are asked for
/// (<see cref="CustomizeMenus.WithFiles"/>: about 600 lookups), then kept. The icons are the game's, through Dalamud's texture cache.
/// </summary>
internal sealed class CustomizeSheets(IDataManager data, IPluginLog log)
{
    private Dictionary<(byte Tribe, byte Sex), MakeMenus>? rows;
    private readonly Dictionary<(byte Tribe, byte Sex), MakeMenus> filed = [];
    private HumanCmp? colours;
    private bool requested;

    /// <summary>Why a sheet or <c>human.cmp</c> couldn't be read, or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>Reads everything now when on the framework thread, else asks for it on the next tick; whether it is read.</summary>
    public bool Load()
    {
        if (rows != null)
            return true;
        if (Environment.CurrentManagedThreadId != HookStatus.FrameworkThreadId)
        {
            requested = true;
            return false;
        }
        Read();
        return true;
    }

    /// <summary>Once a tick: reads everything when it was asked for off the framework thread.</summary>
    public void Tick()
    {
        if (requested && rows == null)
            Read();
        requested = false;
    }

    /// <summary>The menus of a tribe and sex, their face and hair lists checked against the game's files; null when there are none or not read yet.</summary>
    public MakeMenus? Menus(byte tribe, byte sex)
    {
        if (!Load() || !rows!.TryGetValue((tribe, sex), out var menus))
            return null;
        if (!filed.TryGetValue((tribe, sex), out var checkedMenus))
            filed[(tribe, sex)] = checkedMenus = CustomizeMenus.WithFiles(menus, data.FileExists);
        return checkedMenus;
    }

    /// <summary>A colour list for a tribe and sex; empty when <c>human.cmp</c> isn't read.</summary>
    public CmpPalette Palette(CustomizePalette palette, byte tribe, byte sex) =>
        Load() && colours != null ? colours.Palette(palette, tribe, sex) : CmpPalette.Empty;

    /// <summary>The colour the game draws for a customize value (<see cref="HumanCmp.Drawn"/>); null when <c>human.cmp</c> isn't read.</summary>
    public uint? Drawn(CustomizePalette palette, byte tribe, byte sex, byte value) => Load() ? colours?.Drawn(palette, tribe, sex, value) : null;

    private void Read()
    {
        var problems = new List<string>();
        var read = new Dictionary<(byte, byte), MakeMenus>();
        try
        {
            var customize = new Dictionary<uint, (byte FeatureId, uint Icon)>();
            foreach (var row in data.GetExcelSheet<CharaMakeCustomize>())
                customize[row.RowId] = (row.FeatureID, row.Icon);
            foreach (var row in data.GetExcelSheet<CharaMakeType>())
            {
                if (row.Tribe.RowId is 0 or > 16 || row.Gender is not (0 or 1))
                    continue;
                var menus = new List<MakeMenu>();
                foreach (var menu in row.CharaMakeStruct)
                {
                    var name = menu.Menu.ValueNullable is { } lobby ? lobby.Text.ExtractText().Trim() : string.Empty;
                    menus.Add(new MakeMenu((int)menu.Customize, menu.SubMenuType, menu.SubMenuNum, name.Length > 0 ? name : $"Byte {menu.Customize}",
                        [.. menu.SubMenuParam], [.. menu.SubMenuGraphic]));
                }
                var icons = row.FacialFeatureOption.Select(option =>
                    new[] { option.Option1, option.Option2, option.Option3, option.Option4, option.Option5, option.Option6, option.Option7 }
                        .Select(icon => (uint)Math.Max(0, icon)).ToArray()).ToArray();
                var made = new MakeRow((byte)row.Tribe.RowId, (byte)row.Gender, [.. menus], icons);
                read[(made.Tribe, made.Sex)] = CustomizeMenus.Build(made, id => customize.TryGetValue(id, out var found) ? found : null);
            }
        }
        catch (Exception error)
        {
            problems.Add($"the CharaMakeType sheet: {error.Message}");
            log.Warning(error, "Could not read the CharaMakeType sheet.");
        }
        try
        {
            var file = data.GetFile(HumanCmp.GamePath) ?? throw new InvalidDataException("the file is missing");
            colours = HumanCmp.Parse(file.Data);
        }
        catch (Exception error)
        {
            problems.Add($"{HumanCmp.GamePath}: {error.Message}");
            log.Warning(error, "Could not read human.cmp.");
        }
        Problem = problems.Count > 0 ? string.Join("; ", problems) : null;
        rows = read;
    }
}
