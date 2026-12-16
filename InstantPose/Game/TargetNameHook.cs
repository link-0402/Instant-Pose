using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using ObjectKind = FFXIVClientStructs.FFXIV.Client.Game.Object.ObjectKind;

namespace InstantPose.Game;

/// <summary>
/// The game's GPose target window shows the name <see cref="TargetNames"/> decides. Ktisis's hook (<c>Scene/Modules/GroupPoseModule.cs</c>,
/// <c>UpdateGposeTarNameDetour</c>, GPL-3.0) of the function Brio hooks too (<c>Game/GPose/GPoseService.cs</c>, <c>TargetNameDetour</c>,
/// GPL-3.0), with their signature. The function (disassembled 2026-12-03) reads <c>TargetSystem.GPoseTarget</c> and, when it isn't the
/// target cached at <c>a1 + 0x1E0</c>, copies its name into the 64-byte UTF-8 buffer at <c>a1 + 0x1E8</c> (<c>strcpy_s</c>) and caches it.
/// Unlike theirs, our text goes in after the game's function, as UTF-8 with its 0, so the real name never shows for a frame; and only while
/// the cache holds the current target, so a patch that moved the fields makes us write nothing. When we stop, the cache is cleared before
/// the game's function, which then copies the real name again. The agent pointer is never kept past a call. The detour reads the tracker,
/// the names and the setting only on the framework thread (the game calls the function from its UI update there); on any other thread the
/// game's function runs alone.
/// </summary>
internal sealed unsafe class TargetNameHook : IDisposable
{
    // Ktisis's signature (its GroupPoseModule), unchanged; Brio's is the same.
    private const string UpdateSignature = "E8 ?? ?? ?? ?? 48 8D 8D ?? ?? ?? ?? 48 83 C4 28";
    private const int CacheOffset = 0x1E0;
    private const int NameOffset = 0x1E8;

    private delegate void UpdateDelegate(nint agent);

    private readonly ActorTracker tracker;
    private readonly ActorNames names;
    private readonly Func<bool> gposing;
    private readonly Func<bool> hidePlayerNames;
    private readonly IPluginLog log;
    private readonly Hook<UpdateDelegate>? nameHook;
    private readonly TargetNames rules = new();
    // The buffer as last read, so it is decoded only when it changes; the last text written and its bytes.
    private readonly byte[] lastRead = new byte[TargetNames.BufferSize];
    private string? encodedText;
    private byte[] encoded = [0];

    public TargetNameHook(ActorTracker tracker, ActorNames names, Func<bool> gposing, Func<bool> hidePlayerNames, HookFactory hooks, IPluginLog log)
    {
        this.tracker = tracker;
        this.names = names;
        this.gposing = gposing;
        this.hidePlayerNames = hidePlayerNames;
        this.log = log;
        nameHook = hooks.FromSignature<UpdateDelegate>(NameHook, UpdateSignature, Detour);
        hooks.Enable(NameHook, nameHook);
    }

    public HookStatus NameHook { get; } = new("GPose target name", "Ktisis signature");

    /// <summary>The text the last call decided to show, or null for the game's. Framework thread.</summary>
    public string? Shown { get; private set; }

    /// <summary>The buffer's text after the last call on the framework thread, or null before the first. Framework thread.</summary>
    public string? BufferText { get; private set; }

    /// <summary>Whether the buffer holds our text. Framework thread.</summary>
    public bool Overriding => rules.Overriding;

    /// <summary>How many times the game's cache was cleared so it copied the real name again. Framework thread.</summary>
    public long CacheResets { get; private set; }

    /// <summary>Calls with a text to show whose cache didn't hold the target after the game's function: nothing was written. Framework thread.</summary>
    public long LayoutMisses { get; private set; }

    private void Detour(nint agent)
    {
        string? text = null;
        var act = false;
        var live = false;
        try
        {
            NameHook.Record();
            if (agent != 0 && HookStatus.FrameworkThreadId != 0 && Environment.CurrentManagedThreadId == HookStatus.FrameworkThreadId)
            {
                act = true;
                // Outside GPose nothing is written; a buffer still holding our text is put right by the first call in the next GPose.
                if (gposing())
                {
                    live = true;
                    var target = Target();
                    text = TextFor(target);
                    if (rules.Before(text, Cache(agent) == target))
                    {
                        *(nint*)(agent + CacheOffset) = 0;
                        CacheResets++;
                    }
                }
            }
        }
        catch (Exception error)
        {
            act = live = false;
            NameHook.Fail(error, log);
        }
        nameHook!.OriginalDisposeSafe(agent);
        if (!act)
            return;
        try
        {
            Shown = text;
            if (live)
            {
                if (rules.After(text, Cache(agent) == Target()))
                    Write(agent, text!);
                else if (text != null)
                    LayoutMisses++;
            }
            Read(agent);
        }
        catch (Exception error)
        {
            NameHook.Fail(error, log);
        }
    }

    private static nint Target()
    {
        var targets = TargetSystem.Instance();
        return targets == null ? 0 : (nint)targets->GPoseTarget;
    }

    private static nint Cache(nint agent) => *(nint*)(agent + CacheOffset);

    /// <summary>The text for the target when it is a tracked actor still at its index, else null.</summary>
    private string? TextFor(nint target)
    {
        if (tracker.FindAddress(target) is not { } actor)
            return null;
        var character = tracker.Validate(actor);
        if (character == null)
            return null;
        return TargetNames.Text(names.Get(new ActorId(actor.ObjectIndex, actor.Address), hidePlayerNames()), hidePlayerNames(),
            character->GameObject.ObjectKind == ObjectKind.Pc, actor.ObjectIndex);
    }

    private void Write(nint agent, string text)
    {
        if (!ReferenceEquals(text, encodedText))
        {
            encoded = TargetNames.Encode(text);
            encodedText = text;
        }
        encoded.CopyTo(new Span<byte>((byte*)agent + NameOffset, TargetNames.BufferSize));
    }

    private void Read(nint agent)
    {
        var buffer = new ReadOnlySpan<byte>((byte*)agent + NameOffset, TargetNames.BufferSize);
        if (BufferText != null && buffer.SequenceEqual(lastRead))
            return;
        buffer.CopyTo(lastRead);
        BufferText = TargetNames.Decode(buffer);
    }

    public void Dispose()
    {
        nameHook?.Dispose();
        NameHook.MarkDisposed();
    }
}
