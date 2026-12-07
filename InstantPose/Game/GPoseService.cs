using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace InstantPose.Game;

/// <summary>
/// Whether the game is in GPose. Adapted from Brio's <c>GPoseService</c>: the <c>UIModule</c> EnterGPose and
/// ExitGPose hooks set the state as the game changes it, and every framework tick also compares it with
/// <see cref="IClientState.IsGPosing"/>, so a missing hook or an exit without the hook (Brio's "snapped out")
/// only costs a tick. <see cref="StateChanged"/> is raised from the tick, on the framework thread. It also reads the two GPose
/// settings the posing window warns about: the motion freeze and Face Camera.
/// </summary>
internal sealed unsafe class GPoseService : IDisposable
{
    private delegate bool EnterGPoseDelegate(UIModule* uiModule);
    private delegate void ExitGPoseDelegate(UIModule* uiModule);

    private readonly IClientState clientState;
    private readonly IPluginLog log;
    private readonly Hook<EnterGPoseDelegate>? enterHook;
    private readonly Hook<ExitGPoseDelegate>? exitHook;
    private volatile bool isGPosing;
    private bool raised;
    private volatile string pendingSource = "plugin start";

    public GPoseService(IClientState clientState, HookFactory hooks, IPluginLog log)
    {
        this.clientState = clientState;
        this.log = log;
        isGPosing = raised = clientState.IsGPosing;
        LastChange = isGPosing ? "in GPose at start" : "not in GPose at start";

        var framework = Framework.Instance();
        var uiModule = framework != null ? framework->UIModule : null;
        if (uiModule == null)
        {
            EnterHook.MarkUnavailable("no UIModule");
            ExitHook.MarkUnavailable("no UIModule");
            return;
        }
        enterHook = hooks.FromAddress<EnterGPoseDelegate>(EnterHook, (nint)uiModule->VirtualTable->EnterGPose, EnterDetour);
        exitHook = hooks.FromAddress<ExitGPoseDelegate>(ExitHook, (nint)uiModule->VirtualTable->ExitGPose, ExitDetour);
        hooks.Enable(EnterHook, enterHook);
        hooks.Enable(ExitHook, exitHook);
    }

    public HookStatus EnterHook { get; } = new("EnterGPose", "ClientStructs UIModule vtable");

    public HookStatus ExitHook { get; } = new("ExitGPose", "ClientStructs UIModule vtable");

    /// <summary>The current state, updated by the hooks as soon as the game changes it.</summary>
    public bool IsGPosing => isGPosing;

    /// <summary>What made the last change and when, for the debug view.</summary>
    public string LastChange { get; private set; }

    /// <summary>Raised on the framework thread when the state changes, with the new state.</summary>
    public event Action<bool>? StateChanged;

    /// <summary>Called every framework tick.</summary>
    public void Tick()
    {
        var polled = clientState.IsGPosing;
        if (polled != isGPosing)
            Apply(polled, polled ? "tick: IsGPosing turned on" : "tick: IsGPosing turned off");
        if (raised == isGPosing)
            return;
        raised = isGPosing;
        LastChange = $"{pendingSource} at {DateTime.Now:HH:mm:ss}";
        log.Information($"GPose {(raised ? "started" : "ended")} ({pendingSource}).");
        StateChanged?.Invoke(raised);
    }

    private bool EnterDetour(UIModule* uiModule)
    {
        var entered = enterHook!.OriginalDisposeSafe(uiModule);
        try
        {
            EnterHook.Record();
            if (entered)
                Apply(true, "EnterGPose hook");
        }
        catch (Exception error)
        {
            EnterHook.Fail(error, log);
        }
        return entered;
    }

    private void ExitDetour(UIModule* uiModule)
    {
        exitHook!.OriginalDisposeSafe(uiModule);
        try
        {
            ExitHook.Record();
            Apply(false, "ExitGPose hook");
        }
        catch (Exception error)
        {
            ExitHook.Fail(error, log);
        }
    }

    /// <summary>
    /// Whether GPose's motion freeze holds <paramref name="character"/>'s motion: bit 1 (value 2) of the byte at <c>Character + 0x1BA4</c>, which
    /// <c>EventGPoseController.ToggleMotionFreeze</c> sets (measured 2026-12-01 in game: 2 frozen, 0 not; p1-map section 5; ClientStructs has the byte as
    /// <c>RepresentationContainer.Unk24</c> and names no freeze). False without a character. Framework thread only.
    /// </summary>
    public static bool MotionFrozen(Character* character) =>
        character != null && (((byte*)character)[MotionFreezeOffset] & MotionFreezeBit) != 0;

    /// <summary>
    /// Whether GPose's Face Camera turns <paramref name="character"/>'s head after the writer, so head and neck edits don't show: the
    /// setting is on and aims the character's look-at. Copied from Instant Edit's <c>AnimationPlayback.FaceCameraTurnsHead</c>
    /// (<c>Services/Animations/Preview/AnimationPlayback.cs</c>). Framework thread only.
    /// </summary>
    public static bool FaceCameraTurnsHead(Character* character)
    {
        if (character == null)
            return false;
        var events = EventFramework.Instance();
        if (events == null || !events->EventSceneModule.EventGPoseController.IsFaceCameraEnabled())
            return false;
        return character->LookAt.Controller.Params[0].TargetParam.Type != CharacterLookAtTargetParam.TargetInfoType.None;
    }

    /// <summary>
    /// Sets or clears the motion-freeze marker alone (the bit <see cref="MotionFrozen"/> reads). Measured 2026-12-07 (vault, GPose and Motion
    /// Freeze): the marker doesn't hold or free the pose (the clip clock stays as <c>ToggleMotionFreeze</c> left it), but the game's per-frame
    /// VFX start reads it, so a status VFX made while it is set never draws. The status add clears it for the frame after it
    /// (<see cref="StatusGame"/>). Framework thread only.
    /// </summary>
    public static void SetFreezeMarker(Character* character, bool on)
    {
        if (character == null)
            return;
        var marker = (byte*)character + MotionFreezeOffset;
        *marker = on ? (byte)(*marker | MotionFreezeBit) : (byte)(*marker & ~MotionFreezeBit);
    }

    /// <summary>
    /// The game's motion freeze on one actor, as GPose's own Pause button: <c>ToggleMotionFreeze(false)</c> flips the GPose target only
    /// (measured 2026-12-07), so the target points at <paramref name="character"/> for the call and goes back at once, within the frame. False
    /// when the controller or the target system can't be reached. Framework thread only.
    /// </summary>
    public static bool ToggleMotionFreeze(Character* character)
    {
        var events = EventFramework.Instance();
        var targets = TargetSystem.Instance();
        if (character == null || events == null || targets == null)
            return false;
        var before = targets->GPoseTarget;
        targets->GPoseTarget = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)character;
        try
        {
            events->EventSceneModule.EventGPoseController.ToggleMotionFreeze(false);
        }
        finally
        {
            targets->GPoseTarget = before;
        }
        return true;
    }

    /// <summary>
    /// The game's motion freeze on every GPose actor (<c>ToggleMotionFreeze(true)</c>, measured 2026-12-07): with any of them frozen it frees
    /// them all, else it freezes them all. False when the controller can't be reached. Framework thread only.
    /// </summary>
    public static bool ToggleMotionFreezeAll()
    {
        var events = EventFramework.Instance();
        if (events == null)
            return false;
        events->EventSceneModule.EventGPoseController.ToggleMotionFreeze(true);
        return true;
    }

    private const int MotionFreezeOffset = 0x1BA4;
    private const byte MotionFreezeBit = 1 << 1;

    private void Apply(bool state, string source)
    {
        if (state == isGPosing)
            return;
        pendingSource = source;
        isGPosing = state;
    }

    public void Dispose()
    {
        enterHook?.Dispose();
        exitHook?.Dispose();
        EnterHook.MarkDisposed();
        ExitHook.MarkDisposed();
    }
}
