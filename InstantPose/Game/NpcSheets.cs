using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;
using LuminaSupplemental.Excel.Model;
using LuminaSupplemental.Excel.Services;

namespace InstantPose.Game;

/// <summary>
/// The NPC library's rows (<see cref="NpcCatalog"/>), read once on first use, on a task (<see cref="SheetRead{T}"/>), as
/// <see cref="PropSheets"/> reads. After Brio's <c>Game/Actor/Appearance/ActorAppearance.cs</c>
/// and <c>Resources/GameDataProvider.cs</c> and Ktisis's <c>Services/Data/NpcService.cs</c> and <c>GameData/Excel/</c> rows (GPL-3.0): the
/// BNpcBase rows with their BNpcCustomize and NpcEquip rows, named through LuminaSupplemental's BNpcLink list (BNpcBase to BNpcName, the
/// first linked name the BNpcName sheet has); the ENpcBase rows with their customize and equipment columns and NpcEquip row, named and
/// filtered by their ENpcResident row; the Mount, Companion and Ornament rows with their models and icons (and a mount's equipment columns),
/// named by their sheets. The
/// customize columns of BNpcCustomize and ENpcBase are read in the customize bytes' order. Names come from the sheets' text, not the game's
/// string evaluator, so the whole list reads in one go.
/// </summary>
internal sealed class NpcSheets : IDisposable
{
    private sealed record Library(IReadOnlyList<NpcEntry> Entries, Dictionary<(NpcKind Kind, uint Id), NpcEntry> ById, int BattleNamed, string? Problem);

    private readonly IDataManager data;
    private readonly IPluginLog log;
    private readonly SheetRead<Library> library;

    public NpcSheets(IDataManager data, IPluginLog log)
    {
        this.data = data;
        this.log = log;
        library = new SheetRead<Library>(Read, error =>
        {
            log.Warning(error, "Could not read the NPC library.");
            return new Library([], [], 0, error.Message);
        });
    }

    /// <summary>Every row's entry, de-duplicated or not; 0 until read.</summary>
    public int Rows => library.Done?.ById.Count ?? 0;

    /// <summary>The battle NPCs LuminaSupplemental's list named.</summary>
    public int BattleNamed => library.Done?.BattleNamed ?? 0;

    /// <summary>Why a sheet or the battle NPC names couldn't be read, or null.</summary>
    public string? Problem => library.Done?.Problem;

    /// <summary>The library shown (one entry per kind, name and look), or null while it is read; the first call starts the read.</summary>
    public IReadOnlyList<NpcEntry>? Load() => library.Ask()?.Entries;

    /// <summary>The entry of the row of that kind and id (de-duplicated away or not), or null (no such row, or not read yet).</summary>
    public NpcEntry? Find(NpcKind kind, uint id) => library.Ask()?.ById.GetValueOrDefault((kind, id));

    public void Dispose() => library.Dispose();

    /// <summary>Everything, on the read's task; it ends early once <paramref name="stop"/> is cancelled.</summary>
    private Library Read(CancellationToken stop)
    {
        var problems = new List<string>();
        var names = BattleNames(problems, stop);
        var battle = new List<BattleNpcRow>();
        try
        {
            foreach (var row in data.GetExcelSheet<BNpcBase>().TakeWhile(_ => !stop.IsCancellationRequested))
            {
                var customize = row.BNpcCustomize.RowId != 0 && row.BNpcCustomize.ValueNullable is { } c
                    ? new[]
                    {
                        (byte)c.Race.RowId, c.Gender, c.BodyType, c.Height, (byte)c.Tribe.RowId, c.Face, c.HairStyle, c.HairHighlight, c.SkinColor,
                        c.EyeHeterochromia, c.HairColor, c.HairHighlightColor, c.FacialFeature, c.FacialFeatureColor, c.Eyebrows, c.EyeColor, c.EyeShape,
                        c.Nose, c.Jaw, c.Mouth, c.LipColor, c.BustOrTone1, c.ExtraFeature1, c.ExtraFeature2OrBust, c.FacePaint, c.FacePaintColor,
                    }
                    : null;
                var name = names.GetValueOrDefault(row.RowId);
                battle.Add(new BattleNpcRow(row.RowId, row.ModelChara.RowId, customize, Equip(row.NpcEquip), name.Name ?? string.Empty, name.Article));
            }
        }
        catch (Exception error)
        {
            problems.Add($"the BNpcBase sheet: {error.Message}");
            log.Warning(error, "Could not read the battle NPCs.");
        }
        var events = new List<EventNpcRow>();
        try
        {
            var residents = data.GetExcelSheet<ENpcResident>();
            foreach (var row in data.GetExcelSheet<ENpcBase>().TakeWhile(_ => !stop.IsCancellationRequested))
            {
                var resident = residents.GetRowOrDefault(row.RowId);
                byte[] customize =
                [
                    (byte)row.Race.RowId, row.Gender, row.BodyType, row.Height, (byte)row.Tribe.RowId, row.Face, row.HairStyle, row.HairHighlight,
                    row.SkinColor, row.EyeHeterochromia, row.HairColor, row.HairHighlightColor, row.FacialFeature, row.FacialFeatureColor, row.Eyebrows,
                    row.EyeColor, row.EyeShape, row.Nose, row.Jaw, row.Mouth, row.LipColor, row.BustOrTone1, row.ExtraFeature1, row.ExtraFeature2OrBust,
                    row.FacePaint, row.FacePaintColor,
                ];
                var own = new NpcEquipRow(
                [
                    Gear(row.ModelHead, row.DyeHead.RowId, row.Dye2Head.RowId), Gear(row.ModelBody, row.DyeBody.RowId, row.Dye2Body.RowId),
                    Gear(row.ModelHands, row.DyeHands.RowId, row.Dye2Hands.RowId), Gear(row.ModelLegs, row.DyeLegs.RowId, row.Dye2Legs.RowId),
                    Gear(row.ModelFeet, row.DyeFeet.RowId, row.Dye2Feet.RowId), Gear(row.ModelEars, row.DyeEars.RowId, row.Dye2Ears.RowId),
                    Gear(row.ModelNeck, row.DyeNeck.RowId, row.Dye2Neck.RowId), Gear(row.ModelWrists, row.DyeWrists.RowId, row.Dye2Wrists.RowId),
                    Gear(row.ModelRightRing, row.DyeRightRing.RowId, row.Dye2RightRing.RowId), Gear(row.ModelLeftRing, row.DyeLeftRing.RowId, row.Dye2LeftRing.RowId),
                ],
                [
                    Weapon(row.ModelMainHand, row.DyeMainHand.RowId, row.Dye2MainHand.RowId), Weapon(row.ModelOffHand, row.DyeOffHand.RowId, row.Dye2OffHand.RowId),
                ]);
                events.Add(new EventNpcRow(row.RowId, row.ModelChara.RowId, customize, Equip(row.NpcEquip), own, resident?.Map ?? 0,
                    resident?.Singular.ExtractText() ?? string.Empty, resident?.Article ?? 0));
            }
        }
        catch (Exception error)
        {
            problems.Add($"the ENpcBase sheet: {error.Message}");
            log.Warning(error, "Could not read the event NPCs.");
        }
        var models = new List<ModelNpcRow>();
        try
        {
            foreach (var row in data.GetExcelSheet<Mount>())
                models.Add(new ModelNpcRow(NpcKind.Mount, row.RowId, row.ModelChara.RowId, row.Singular.ExtractText(), row.Article, row.Icon, row.EquipHead,
                    row.EquipBody, row.EquipLeg, row.EquipFoot));
            foreach (var row in data.GetExcelSheet<Companion>())
                models.Add(new ModelNpcRow(NpcKind.Minion, row.RowId, row.Model.RowId, row.Singular.ExtractText(), row.Article, row.Icon));
            foreach (var row in data.GetExcelSheet<Ornament>())
                models.Add(new ModelNpcRow(NpcKind.Ornament, row.RowId, row.Model, row.Singular.ExtractText(), row.Article, row.Icon));
        }
        catch (Exception error)
        {
            problems.Add($"the mount, minion and ornament sheets: {error.Message}");
            log.Warning(error, "Could not read the mounts, minions and ornaments.");
        }
        var (list, index) = NpcCatalog.Build(battle, events, models);
        return new Library(list, index, battle.Count(row => row.Name.Length > 0), problems.Count > 0 ? string.Join("; ", problems) : null);
    }

    /// <summary>Each BNpcBase row's name from LuminaSupplemental's BNpcLink list: the first linked BNpcName row with a name, by the list's order.</summary>
    private Dictionary<uint, (string? Name, sbyte Article)> BattleNames(List<string> problems, CancellationToken stop)
    {
        var names = new Dictionary<uint, (string?, sbyte)>();
        try
        {
            var links = CsvLoader.LoadResource<BNpcLink>(CsvLoader.BNpcLinkResourceName, false, out var failed, out var errors, data.GameData,
                data.GameData.Options.DefaultExcelLanguage);
            if (failed.Count > 0 || errors.Count > 0)
                log.Debug($"LuminaSupplemental's BNpcLink list: {failed.Count} lines unread, {errors.Count} errors.");
            var sheet = data.GetExcelSheet<BNpcName>();
            foreach (var link in links.TakeWhile(_ => !stop.IsCancellationRequested))
            {
                if (names.ContainsKey(link.BNpcBaseId) || sheet.GetRowOrDefault(link.BNpcNameId) is not { } row)
                    continue;
                var text = row.Singular.ExtractText().Trim();
                if (text.Length > 0)
                    names[link.BNpcBaseId] = (text, row.Article);
            }
        }
        catch (Exception error)
        {
            problems.Add($"the battle NPC names (LuminaSupplemental): {error.Message}");
            log.Warning(error, "Could not read LuminaSupplemental's battle NPC names.");
        }
        return names;
    }

    /// <summary>An NpcEquip row's gear and weapons, or null when the reference is 0 or missing.</summary>
    private static NpcEquipRow? Equip(Lumina.Excel.RowRef<NpcEquip> reference)
    {
        if (reference.RowId == 0 || reference.ValueNullable is not { } row)
            return null;
        return new NpcEquipRow(
        [
            Gear(row.ModelHead, row.DyeHead.RowId, row.Dye2Head.RowId), Gear(row.ModelBody, row.DyeBody.RowId, row.Dye2Body.RowId),
            Gear(row.ModelHands, row.DyeHands.RowId, row.Dye2Hands.RowId), Gear(row.ModelLegs, row.DyeLegs.RowId, row.Dye2Legs.RowId),
            Gear(row.ModelFeet, row.DyeFeet.RowId, row.Dye2Feet.RowId), Gear(row.ModelEars, row.DyeEars.RowId, row.Dye2Ears.RowId),
            Gear(row.ModelNeck, row.DyeNeck.RowId, row.Dye2Neck.RowId), Gear(row.ModelWrists, row.DyeWrists.RowId, row.Dye2Wrists.RowId),
            Gear(row.ModelRightRing, row.DyeRightRing.RowId, row.Dye2RightRing.RowId), Gear(row.ModelLeftRing, row.DyeLeftRing.RowId, row.Dye2LeftRing.RowId),
        ],
        [
            Weapon(row.ModelMainHand, row.DyeMainHand.RowId, row.Dye2MainHand.RowId), Weapon(row.ModelOffHand, row.DyeOffHand.RowId, row.Dye2OffHand.RowId),
        ]);
    }

    private static LookGear Gear(ulong model, uint stain0, uint stain1) => GearModel.Gear(model, (byte)stain0, (byte)stain1);

    private static LookWeapon Weapon(ulong model, uint stain0, uint stain1) => GearModel.Weapon(model, (byte)stain0, (byte)stain1);
}
