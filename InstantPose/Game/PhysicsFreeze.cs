using Dalamud.Memory;
using Dalamud.Plugin.Services;
using InstantPose.Posing;

namespace InstantPose.Game;

internal enum FreezeState
{
    /// <summary>The signature wasn't found or the code there isn't what we expect.</summary>
    Unavailable,

    Off,

    /// <summary>Frozen by us.</summary>
    On,

    /// <summary>NOPs we didn't write: another plugin (Brio) froze physics. We neither patch nor restore.</summary>
    FrozenByOther,
}

/// <summary>
/// Freezes hair and cloth physics by replacing two stores with NOPs, as Brio's <c>PhysicsService</c> does with the
/// signature it credits to Anamnesis (<c>AddressService.cs</c>, "SkeletonFreezePhysics"). The address comes from the
/// signature on every load, never a stored offset. Bytes are checked before each change (<see cref="PhysicsSite"/>):
/// only the game's exact bytes are patched and only our own NOPs are restored. Turned off when GPose ends and on
/// dispose. Framework thread only.
/// </summary>
internal sealed unsafe class PhysicsFreeze : IDisposable
{
    private static readonly byte[] NopsAtMatch = [PhysicsSite.Nop, PhysicsSite.Nop, PhysicsSite.Nop, PhysicsSite.Nop];
    private static readonly byte[] NopsBefore = [PhysicsSite.Nop, PhysicsSite.Nop, PhysicsSite.Nop];

    private readonly IPluginLog log;
    private readonly nint address;
    private readonly nint offset;

    public PhysicsFreeze(ISigScanner scanner, IPluginLog log)
    {
        this.log = log;
        if (!scanner.TryScanText(PhysicsSite.Signature, out address))
        {
            address = 0;
            State = FreezeState.Unavailable;
            Detail = "signature not found";
            log.Warning("Physics freeze: signature not found; the toggle is off.");
            return;
        }
        offset = address - scanner.Module.BaseAddress;
        Refresh();
    }

    public FreezeState State { get; private set; }

    /// <summary>A short explanation of <see cref="State"/> for the debug view and the Bridge tools.</summary>
    public string Detail { get; private set; } = string.Empty;

    /// <summary>The match relative to the game module, for comparing with a scan.</summary>
    public nint Offset => offset;

    /// <summary>Freezes physics. Returns what happened.</summary>
    public string Enable(bool gposing)
    {
        if (address == 0)
            return Detail;
        if (!gposing)
            return "Enter GPose to freeze physics.";
        Refresh();
        if (State == FreezeState.On)
            return "Already frozen.";
        if (State != FreezeState.Off)
            return Detail;
        Write(NopsAtMatch, NopsBefore);
        State = FreezeState.On;
        Detail = "frozen";
        log.Information($"Physics freeze on (+0x{offset:X}).");
        return "Physics frozen.";
    }

    /// <summary>Unfreezes, restoring only our own NOPs. Returns what happened.</summary>
    public string Disable(string reason)
    {
        if (State != FreezeState.On)
            return "Physics wasn't frozen here.";
        var site = Read();
        if (PhysicsSite.CanRevert(true, site))
        {
            Write(PhysicsSite.OriginalAtMatch.ToArray(), PhysicsSite.OriginalBefore.ToArray());
            log.Information($"Physics freeze off ({reason}).");
        }
        else
        {
            log.Warning($"Physics freeze off ({reason}); the bytes had changed ({site}), so nothing was written back.");
        }
        State = FreezeState.Off;
        Refresh();
        return "Physics unfrozen.";
    }

    /// <summary>Called every framework tick: follows the bytes and turns the freeze off outside GPose.</summary>
    public void Tick(bool gposing)
    {
        if (address == 0)
            return;
        if (State == FreezeState.On && !gposing)
        {
            Disable("GPose ended");
            return;
        }
        Refresh();
    }

    /// <summary>Reads the bytes again and updates the state; while ours is on, notices someone else undoing it.</summary>
    private void Refresh()
    {
        if (address == 0)
            return;
        var site = Read();
        if (State == FreezeState.On)
        {
            if (site == PhysicsSiteBytes.Frozen)
                return;
            log.Warning($"Physics freeze: the NOPs were replaced by someone else ({site}).");
        }
        (State, Detail) = site switch
        {
            PhysicsSiteBytes.Original => (FreezeState.Off, "off"),
            PhysicsSiteBytes.Frozen => (FreezeState.FrozenByOther, "already frozen by another plugin"),
            _ => (FreezeState.Unavailable, "unexpected bytes at the patch site"),
        };
    }

    private PhysicsSiteBytes Read() =>
        PhysicsSite.Classify(new ReadOnlySpan<byte>((byte*)address, NopsAtMatch.Length),
            new ReadOnlySpan<byte>((byte*)(address + PhysicsSite.SecondOffset), NopsBefore.Length));

    // From Brio's ReplaceRaw (itself from SimpleTweaks): make the code writable, write, restore the protection.
    private void Write(byte[] atMatch, byte[] before)
    {
        WriteRaw(address, atMatch);
        WriteRaw(address + PhysicsSite.SecondOffset, before);
    }

    private static void WriteRaw(nint target, byte[] data)
    {
        var old = MemoryHelper.ChangePermission(target, data.Length, MemoryProtection.ExecuteReadWrite);
        MemoryHelper.WriteRaw(target, data);
        MemoryHelper.ChangePermission(target, data.Length, old);
    }

    public void Dispose()
    {
        if (State == FreezeState.On)
            Disable("plugin unloaded");
    }
}
