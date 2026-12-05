using System.Numerics;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;

namespace InstantPose.Posing;

/// <summary>
/// One tracked GPose actor: its skeletons slot by slot (body, weapons, prop, ornament), the body's type flags and
/// where its root bone stands. Refreshed once per framework tick by <see cref="Game.ActorTracker"/> after it checks
/// the actor still sits at its object index; nothing here keeps a pointer between ticks. The edit store joins it later.
/// Slot resolution follows Brio's <c>CharacterExtensions</c> and <c>SkeletonPosingCapability.UpdateCache</c>.
/// </summary>
internal sealed unsafe class ActorPose
{
    private static readonly SkeletonSlot[] AllSlots = Enum.GetValues<SkeletonSlot>();
    private bool flagsKnown;

    public ActorPose(int objectIndex, nint address, string name, string kind, string source)
    {
        ObjectIndex = objectIndex;
        Address = address;
        Name = name;
        Kind = kind;
        IsPlayer = kind == nameof(Dalamud.Game.ClientState.Objects.Enums.ObjectKind.Pc);
        Source = source;
        IndexText = objectIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
        AddressText = $"0x{address:X}";
        Slots = Array.ConvertAll(AllSlots, slot => new SlotSkeleton(slot, IndexText));
    }

    public int ObjectIndex { get; }

    /// <summary>The character's address when it was attached: an identity to compare, followed only after that check.</summary>
    public nint Address { get; }

    public string Name { get; }

    public string Kind { get; }

    /// <summary>
    /// Whether it is a player character (<c>ObjectKind.Pc</c>), as read at the last refresh: the test the GPose target window's hidden names
    /// make (<see cref="Game.TargetNameHook"/>), so the lists hide the same actors.
    /// </summary>
    public bool IsPlayer { get; private set; }

    /// <summary>What attached the actor: the walk at start or GPose start, or the init hook.</summary>
    public string Source { get; }

    public string IndexText { get; }

    public string AddressText { get; }

    /// <summary>Indexed by <see cref="SkeletonSlot"/>.</summary>
    public SlotSkeleton[] Slots { get; }

    public SlotSkeleton Body => Slots[(int)SkeletonSlot.Body];

    /// <summary>The body's type flags, worked out again whenever a body partial changes.</summary>
    public SkeletonFlags Flags { get; private set; }

    /// <summary>Whether the body's root bone was read this tick.</summary>
    public bool RootValid { get; private set; }

    /// <summary>The body root bone's position in model space.</summary>
    public Vector3 RootModel { get; private set; }

    /// <summary>Where the body skeleton stands in the world: model space is scaled, turned, then moved here.</summary>
    public Vector3 Position { get; private set; }

    public Quaternion Rotation { get; private set; } = Quaternion.Identity;

    public Vector3 Scale { get; private set; } = Vector3.One;

    /// <summary>Reads this tick's skeletons. <paramref name="changes"/> is a scratch list for the log lines.</summary>
    public void Refresh(Character* character, List<string> changes, IPluginLog log)
    {
        IsPlayer = character->GameObject.ObjectKind == FFXIVClientStructs.FFXIV.Client.Game.Object.ObjectKind.Pc;
        changes.Clear();
        var bodyChanged = false;
        foreach (var slot in Slots)
        {
            if (slot.Refresh(ResolveSlot(character, slot.Slot), changes) && slot.Slot == SkeletonSlot.Body)
                bodyChanged = true;
        }
        foreach (var change in changes)
            log.Debug($"Actor {change}");
        if (bodyChanged)
        {
            var flags = SkeletonMarkers.Detect(Body.Model.VisibleBoneNames());
            if (!flagsKnown || flags != Flags)
                log.Information($"Actor {ObjectIndex} body: {SkeletonMarkers.Describe(flags)}.");
            Flags = flags;
            flagsKnown = true;
        }
        ReadRoot(ResolveSlot(character, SkeletonSlot.Body));
    }

    /// <summary>The draw object behind a slot this frame, or null. Typed fields only, each type-checked before the cast.</summary>
    public static CharacterBase* ResolveSlot(Character* character, SkeletonSlot slot) => slot switch
    {
        SkeletonSlot.Body => AsCharacterBase(character->DrawObject),
        SkeletonSlot.MainHand => AsCharacterBase(character->DrawData.Weapon(DrawDataContainer.WeaponSlot.MainHand).DrawData.DrawObject),
        SkeletonSlot.OffHand => AsCharacterBase(character->DrawData.Weapon(DrawDataContainer.WeaponSlot.OffHand).DrawData.DrawObject),
        // Brio maps its prop slot to the system weapon slot.
        SkeletonSlot.Prop => AsCharacterBase(character->DrawData.Weapon(DrawDataContainer.WeaponSlot.System).DrawData.DrawObject),
        SkeletonSlot.Ornament => character->OrnamentData.OrnamentObject == null ? null : AsCharacterBase(character->OrnamentData.OrnamentObject->DrawObject),
        _ => null,
    };

    private static CharacterBase* AsCharacterBase(DrawObject* drawObject) =>
        drawObject != null && drawObject->Object.GetObjectType() == ObjectType.CharacterBase ? (CharacterBase*)drawObject : null;

    private void ReadRoot(CharacterBase* body)
    {
        RootValid = false;
        var skeleton = body != null ? body->Skeleton : null;
        if (SkeletonReader.PartialCount(skeleton) < 1)
            return;
        var model = SkeletonReader.ModelSpace(skeleton->PartialSkeletons[0].GetHavokPose(0), out var count);
        if (model == null || count < 1)
            return;
        RootModel = SkeletonReader.Position(model[0]);
        var place = skeleton->Transform;
        Position = place.Position;
        Rotation = place.Rotation;
        Scale = place.Scale;
        RootValid = true;
    }
}

/// <summary>One of an actor's skeleton slots: the draw object behind it (as an identity) and its bone data.</summary>
internal sealed unsafe class SlotSkeleton(SkeletonSlot slot, string owner)
{
    public SkeletonSlot Slot { get; } = slot;

    public string SlotText { get; } = slot.ToString();

    /// <summary>The actor's index and the slot, for log lines.</summary>
    private readonly string label = $"{owner} {slot}";

    /// <summary>The draw object read last tick, as an identity only.</summary>
    public nint DrawObject { get; private set; }

    /// <summary>Its render skeleton, as an identity only.</summary>
    public nint RenderSkeleton { get; private set; }

    public string DrawObjectText { get; private set; } = "none";

    public string ModelType { get; private set; } = string.Empty;

    /// <summary>Whether the draw object is a human's (Brio's <c>GetModelType() == Human</c>), read when the draw object changes.</summary>
    public bool IsHuman { get; private set; }

    /// <summary>A human's race and sex as its skeleton files name them (<c>c0801</c>), from the game; empty for anything else.</summary>
    public string RaceCode { get; private set; } = string.Empty;

    /// <summary>A human's race and sex as a number (801 for <c>c0801</c>), 0 for anything else.</summary>
    public ushort RaceSexId { get; private set; }

    /// <summary>A human's raw face byte (<c>Customize.Face</c>, as Ktisis reads it for the expression sliders), read each tick; 0 for anything else.</summary>
    public byte Face { get; private set; }

    public Skeleton Model { get; private set; } = new();

    /// <summary>How many ticks rebuilt any of this slot's partials.</summary>
    public int Rebuilds { get; private set; }

    public string RebuildsText { get; private set; } = "no rebuilds";

    /// <summary>
    /// Follows the slot to this tick's draw object. A different draw object or render skeleton starts a fresh model;
    /// otherwise only the partials whose identity changed are rebuilt. True when anything changed.
    /// </summary>
    public bool Refresh(CharacterBase* chara, List<string> changes)
    {
        var render = chara != null ? chara->Skeleton : null;
        var changed = false;
        if ((nint)chara != DrawObject || (nint)render != RenderSkeleton)
        {
            DrawObject = (nint)chara;
            RenderSkeleton = (nint)render;
            Model = new Skeleton();
            DrawObjectText = chara == null ? "none" : $"0x{(nint)chara:X}";
            ModelType = chara == null ? string.Empty : chara->GetModelType().ToString();
            IsHuman = chara != null && chara->GetModelType() == CharacterBase.ModelType.Human;
            RaceSexId = IsHuman ? ((Human*)chara)->RaceSexId : (ushort)0;
            RaceCode = IsHuman ? $"c{RaceSexId:D4}" : string.Empty;
            changes.Add($"{label}: draw object {DrawObjectText} {ModelType}");
            changed = true;
        }
        Face = IsHuman && chara != null ? ((Human*)chara)->Customize.Face : (byte)0;
        if (render == null)
            return changed;
        if (SkeletonReader.Refresh(Model, render, changes, label, IsHuman, SlotChoice.Attached(Slot)))
        {
            Rebuilds++;
            RebuildsText = Rebuilds == 1 ? "1 rebuild" : $"{Rebuilds} rebuilds";
            changed = true;
        }
        return changed;
    }
}
