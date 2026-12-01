using Dalamud.Hooking;
using Dalamud.Plugin.Services;

namespace InstantPose.Game;

/// <summary>
/// Makes hooks that fail soft: a signature that isn't found or a hook that can't be made marks its
/// <see cref="HookStatus"/> unavailable and gives null, never throws. Hooks come back disabled: the caller stores
/// the hook in the field its detour calls through, then calls <see cref="Enable"/>, so the detour never runs first.
/// </summary>
internal sealed class HookFactory(ISigScanner scanner, IGameInteropProvider interop, IPluginLog log)
{
    public Hook<T>? FromSignature<T>(HookStatus status, string signature, T detour) where T : Delegate
    {
        if (!scanner.TryScanText(signature, out var address))
        {
            status.MarkUnavailable("signature not found");
            log.Warning($"{status.Name}: signature not found; the hook is off.");
            return null;
        }
        return FromAddress(status, address, detour);
    }

    public Hook<T>? FromAddress<T>(HookStatus status, nint address, T detour) where T : Delegate
    {
        if (address == 0)
        {
            status.MarkUnavailable("no address");
            log.Warning($"{status.Name}: no address; the hook is off.");
            return null;
        }
        try
        {
            return interop.HookFromAddress(address, detour);
        }
        catch (Exception error)
        {
            status.MarkUnavailable(error.Message);
            log.Error(error, $"{status.Name}: the hook could not be made; it is off.");
            return null;
        }
    }

    /// <summary>Turns a stored hook on. A failure leaves the feature unavailable rather than throwing.</summary>
    public void Enable<T>(HookStatus status, Hook<T>? hook) where T : Delegate
    {
        if (hook == null)
            return;
        try
        {
            hook.Enable();
            var offset = hook.Address - scanner.Module.BaseAddress;
            status.MarkInstalled(offset);
            log.Debug($"{status.Name}: hooked at +0x{offset:X} ({status.Source}).");
        }
        catch (Exception error)
        {
            status.MarkUnavailable(error.Message);
            log.Error(error, $"{status.Name}: the hook could not be turned on; it is off.");
        }
    }
}
