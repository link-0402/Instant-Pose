using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;

namespace InstantPose.Game;

/// <summary>What the create detour last did: the actor, the parts it wrote, those that differed from the game's, and whether the head yielded.</summary>
internal readonly record struct LookReplayed(int ObjectIndex, LookFields Written, LookFields Differed, bool HeadYielded);

/// <summary>
/// The redraw override hooks (p7-map decision 8, row P7.2), after Ktisis's <c>Editor/Characters/CharacterModule.cs</c> (GPL-3.0, lines 72 to
/// 178), both made off through <see cref="HookFactory"/> and on only while the override table holds an entry (<see cref="Apply"/>):
/// <list type="bullet">
/// <item>Character creation, ClientStructs' <c>CharacterBase.Create</c> (its own address; Ktisis's "CreateCharacter" signature reaches the
/// same function, 0x8D4F90 offline). Before the game's function, inside an enable draw of an actor in the table, the entry's model id,
/// customize bytes and gear are written over the call's arguments (<see cref="LookReplay"/>), once per enable draw; every other part as the
/// game passed it.</item>
/// <item>Enable draw, ClientStructs' <c>Character</c> virtual table (vf 12, <c>EnableDraw</c>; 0x907F70 offline, the function that calls
/// the create, in six tables). The create call carries no character (its customize and gear are copies on <c>EnableDraw</c>'s stack), so this
/// detour only notes which actor is being drawn, as Ktisis's <c>EnableDrawDetour</c> does: an actor of the table matched by its object index
/// (201 to 439 only) and its address, on the framework thread. Nothing else is touched.</item>
/// </list>
/// Off the framework thread both detours leave the game alone and count the call. The detours read the table's snapshot, swapped whole.
/// </summary>
internal sealed unsafe class AppearanceHooks : IDisposable
{
    private readonly HookFactory hooks;
    private readonly IPluginLog log;
    private readonly Hook<CharacterBase.Delegates.Create>? createHook;
    private readonly Hook<Character.Delegates.EnableDraw>? enableDrawHook;
    // Swapped whole by Apply; the detours read it once per call.
    private volatile LookOverride[] table = [];
    // The enable draw under way for an actor of the table, else null. Framework thread only.
    private Drawing? drawing;
    private long matched;
    private long replays;
    private long replaysChanging;
    private long extraCreates;
    private long missingArguments;
    private long offThread;
    private LookReplayed? last;

    public AppearanceHooks(HookFactory hooks, IPluginLog log)
    {
        this.hooks = hooks;
        this.log = log;
        createHook = hooks.FromAddress<CharacterBase.Delegates.Create>(CreateHook, (nint)CharacterBase.Addresses.Create.Value, CreateDetour);
        var vtable = Character.StaticVirtualTablePointer;
        if (vtable == null)
            EnableDrawHook.MarkUnavailable("no Character vtable");
        else
            enableDrawHook = hooks.FromAddress<Character.Delegates.EnableDraw>(EnableDrawHook, (nint)vtable->EnableDraw, EnableDrawDetour);
    }

    public HookStatus CreateHook { get; } = new("Character base create", "ClientStructs CharacterBase.Create");

    public HookStatus EnableDrawHook { get; } = new("Character enable draw", "ClientStructs Character vtable (vf 12, EnableDraw)");

    public bool On => createHook?.IsEnabled == true && enableDrawHook?.IsEnabled == true;

    /// <summary>Why the overrides can't be replayed (a hook unavailable), or null.</summary>
    public string? Problem =>
        CreateHook.State == HookState.Unavailable ? $"The character create hook is unavailable ({CreateHook.Reason}): an edit that redraws isn't kept through another redraw."
        : EnableDrawHook.State == HookState.Unavailable ? $"The enable draw hook is unavailable ({EnableDrawHook.Reason}): an edit that redraws isn't kept through another redraw."
        : null;

    /// <summary>
    /// The detours' counts: enable draws of an actor in the table, replays and those that changed what the game passed, further creates inside
    /// one enable draw (left alone), creates with a missing argument, calls off the framework thread (both detours), and the last replay.
    /// </summary>
    public (long Matched, long Replays, long Changing, long ExtraCreates, long MissingArguments, long OffThread, LookReplayed? Last) Counts =>
        (Interlocked.Read(ref matched), Interlocked.Read(ref replays), Interlocked.Read(ref replaysChanging), Interlocked.Read(ref extraCreates),
            Interlocked.Read(ref missingArguments), Interlocked.Read(ref offThread), last);

    /// <summary>Hands the detours <paramref name="snapshot"/> and turns both hooks on while it holds an entry, off otherwise. Framework thread.</summary>
    public void Apply(LookOverride[] snapshot)
    {
        table = snapshot;
        var on = LookOverrides.WantsHooks(snapshot);
        Set(EnableDrawHook, enableDrawHook, on);
        Set(CreateHook, createHook, on);
    }

    private void Set<T>(HookStatus status, Hook<T>? hook, bool on) where T : Delegate
    {
        if (hook == null || hook.IsDisposed || hook.IsEnabled == on)
            return;
        if (on)
            hooks.Enable(status, hook);
        else
            hooks.Disable(status, hook);
    }

    private static bool OnFrameworkThread => HookStatus.FrameworkThreadId != 0 && Environment.CurrentManagedThreadId == HookStatus.FrameworkThreadId;

    private void EnableDrawDetour(Character* character)
    {
        var noted = false;
        var previous = drawing;
        try
        {
            EnableDrawHook.Record();
            if (!OnFrameworkThread)
                Interlocked.Increment(ref offThread);
            else
            {
                // Set for every enable draw on the framework thread, so a nested one of another actor never takes this one's values.
                drawing = Match(character);
                noted = true;
            }
        }
        catch (Exception error)
        {
            EnableDrawHook.Fail(error, log);
        }
        try
        {
            enableDrawHook!.OriginalDisposeSafe(character);
        }
        finally
        {
            if (noted)
                drawing = previous;
        }
    }

    /// <summary>The table's entry for the character being drawn, matched by its object index (GPose actors only) and address, else null.</summary>
    private Drawing? Match(Character* character)
    {
        if (character == null)
            return null;
        var index = character->GameObject.ObjectIndex;
        if (!GPoseIndices.InRange(index))
            return null;
        foreach (var entry in table)
        {
            if (entry.Actor.ObjectIndex != index || entry.Actor.Address != (nint)character)
                continue;
            Interlocked.Increment(ref matched);
            return new Drawing(entry, character);
        }
        return null;
    }

    private CharacterBase* CreateDetour(uint modelId, CustomizeData* customize, EquipmentModelId* equipment, byte usage)
    {
        try
        {
            CreateHook.Record();
            if (!OnFrameworkThread)
                Interlocked.Increment(ref offThread);
            else if (drawing is { } current)
            {
                current.Creates++;
                if (current.Creates > 1)
                    Interlocked.Increment(ref extraCreates);
                else if (customize == null || equipment == null)
                    Interlocked.Increment(ref missingArguments);
                else
                    Replay(current, ref modelId, customize, equipment);
            }
        }
        catch (Exception error)
        {
            CreateHook.Fail(error, log);
        }
        return createHook!.OriginalDisposeSafe(modelId, customize, equipment, usage);
    }

    /// <summary>The entry's parts written over the create call's arguments; the head yields where the game passed other than <c>DrawData</c>'s.</summary>
    private void Replay(Drawing current, ref uint modelId, CustomizeData* customize, EquipmentModelId* equipment)
    {
        Span<LookGear> gear = stackalloc LookGear[ActorLook.GearSlots];
        for (var slot = 0; slot < ActorLook.GearSlots; slot++)
            gear[slot] = Gear(equipment[slot]);
        var headYields = gear[0] != Gear(current.Character->DrawData.EquipmentModelIds[0]);
        var (written, differed) = LookReplay.Apply(current.Entry, ref modelId, customize->Data[..ActorLook.CustomizeSize], gear, headYields);
        for (var slot = 0; slot < ActorLook.GearSlots; slot++)
            if ((written & LookBits.GearSlot(slot)) != 0)
                equipment[slot] = new EquipmentModelId { Id = gear[slot].Id, Variant = gear[slot].Variant, Stain0 = gear[slot].Stain0, Stain1 = gear[slot].Stain1 };
        Interlocked.Increment(ref replays);
        if (differed != LookFields.None)
            Interlocked.Increment(ref replaysChanging);
        last = new LookReplayed(current.Entry.Actor.ObjectIndex, written, differed, headYields);
    }

    private static LookGear Gear(EquipmentModelId model) => new(model.Id, model.Variant, model.Stain0, model.Stain1);

    public void Dispose()
    {
        createHook?.Dispose();
        enableDrawHook?.Dispose();
        CreateHook.MarkDisposed();
        EnableDrawHook.MarkDisposed();
    }

    /// <summary>An enable draw of an actor in the table: its entry, the character, and the creates seen inside it.</summary>
    private sealed class Drawing(LookOverride entry, Character* character)
    {
        public LookOverride Entry { get; } = entry;

        public Character* Character { get; } = character;

        public int Creates { get; set; }
    }
}
