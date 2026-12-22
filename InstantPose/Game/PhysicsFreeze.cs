using InstantPose.Posing;

namespace InstantPose.Game;

internal enum FreezeState
{
    /// <summary>The signature wasn't found or the code there isn't what we expect.</summary>
    Unavailable,

    Off,

    /// <summary>Frozen by us, whether another plugin froze it over ours or not.</summary>
    On,

    /// <summary>Another plugin (Brio) froze physics and we don't. We neither patch nor restore.</summary>
    FrozenByOther,
}

/// <summary>
/// Freezes hair and cloth physics by replacing two stores with NOPs, as Brio's <c>PhysicsService</c> does with the
/// signature it credits to Anamnesis (<c>AddressService.cs</c>, "SkeletonFreezePhysics"). Bytes are checked before each
/// change (<see cref="PhysicsSite"/>): only the game's exact bytes are patched and only our own NOPs are restored. Those
/// are restored whenever they show up while we don't freeze, too: Brio, frozen over ours, puts them back as it unfreezes.
/// Turned off when GPose ends and on dispose. No Dalamud types: the offline tests compile this file. Framework thread only.
/// </summary>
internal sealed class PhysicsFreeze : IDisposable
{
    private readonly IPhysicsCode? code;
    private readonly Action<string> info;
    private readonly Action<string> warn;

    /// <param name="code">The code to patch, or null when it wasn't found.</param>
    public PhysicsFreeze(IPhysicsCode? code, Action<string> info, Action<string> warn)
    {
        this.code = code;
        this.info = info;
        this.warn = warn;
        if (code == null)
        {
            State = FreezeState.Unavailable;
            Detail = "signature not found";
            warn("Physics freeze: signature not found; the toggle is off.");
            return;
        }
        Refresh();
    }

    public FreezeState State { get; private set; }

    /// <summary>A short explanation of <see cref="State"/> for the debug view and the Bridge tools.</summary>
    public string Detail { get; private set; } = string.Empty;

    /// <summary>The match relative to the game module, for comparing with a scan.</summary>
    public nint Offset => code?.Offset ?? 0;

    /// <summary>Freezes physics. Returns what happened.</summary>
    public string Enable(bool gposing)
    {
        if (code == null)
            return Detail;
        if (!gposing)
            return "Enter GPose to freeze physics.";
        Refresh();
        if (State == FreezeState.On)
            return "Already frozen.";
        if (State != FreezeState.Off)
            return Detail;
        code.Write(PhysicsSite.NopAtMatch, PhysicsSite.NopBefore);
        State = FreezeState.On;
        Detail = "frozen";
        info($"Physics freeze on (+0x{Offset:X}).");
        return "Physics frozen.";
    }

    /// <summary>Unfreezes, restoring only our own NOPs. Returns what happened.</summary>
    public string Disable(string reason)
    {
        if (code == null || State != FreezeState.On)
            return "Physics wasn't frozen here.";
        var site = code.Read();
        if (PhysicsSite.CanRevert(site))
        {
            code.Write(PhysicsSite.OriginalAtMatch, PhysicsSite.OriginalBefore);
            info($"Physics freeze off ({reason}).");
        }
        else if (site == PhysicsSiteBytes.Frozen)
        {
            // Writing the game's code now would unfreeze under that plugin, which then puts our NOPs back. Refresh removes them once it does.
            info($"Physics freeze off ({reason}); another plugin froze physics too and still does.");
        }
        else
        {
            warn($"Physics freeze off ({reason}); the bytes had changed ({site}), so nothing was written back.");
        }
        State = FreezeState.Off;
        Refresh();
        return State == FreezeState.FrozenByOther ? "Another plugin froze physics too. Turn it off there." : "Physics unfrozen.";
    }

    /// <summary>Called every framework tick: follows the bytes and turns the freeze off outside GPose.</summary>
    public void Tick(bool gposing)
    {
        if (State == FreezeState.On && !gposing)
        {
            Disable("GPose ended");
            return;
        }
        Refresh();
    }

    /// <summary>
    /// Reads the bytes again and updates the state; while ours is on, notices someone else undoing it, and while it isn't, removes NOPs of
    /// ours another plugin put back.
    /// </summary>
    private void Refresh()
    {
        if (code == null)
            return;
        var site = code.Read();
        if (State == FreezeState.On)
        {
            if (site is PhysicsSiteBytes.Ours or PhysicsSiteBytes.Frozen)
                return;
            warn($"Physics freeze: the NOPs were replaced by someone else ({site}).");
        }
        else if (PhysicsSite.CanRevert(site))
        {
            code.Write(PhysicsSite.OriginalAtMatch, PhysicsSite.OriginalBefore);
            info("Physics freeze: another plugin put our NOPs back; removed them.");
            site = code.Read();
        }
        (State, Detail) = site switch
        {
            PhysicsSiteBytes.Original => (FreezeState.Off, "off"),
            PhysicsSiteBytes.Frozen => (FreezeState.FrozenByOther, "already frozen by another plugin"),
            _ => (FreezeState.Unavailable, "unexpected bytes at the patch site"),
        };
    }

    public void Dispose()
    {
        if (State == FreezeState.On)
            Disable("plugin unloaded");
    }
}
