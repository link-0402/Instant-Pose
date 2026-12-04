using System.Runtime.InteropServices;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;

namespace InstantPose.Game;

/// <summary>
/// What a signature scan found: how many places in the game's code match, and the functions they reach (offsets from the module's base,
/// in the order found; a call matched at several sites reaches one function), or why the scan failed.
/// </summary>
internal sealed record SignatureScan(string Signature, int Matches, nint[] Targets, string? Problem)
{
    /// <summary>The one function the signature reaches, or null when it reaches none or several.</summary>
    public nint? Offset => Problem == null && Targets.Length == 1 ? Targets[0] : null;
}

/// <summary>
/// Makes hooks that fail soft: a signature that isn't found or a hook that can't be made marks its
/// <see cref="HookStatus"/> unavailable and gives null, never throws. Hooks come back disabled: the caller stores
/// the hook in the field its detour calls through, then calls <see cref="Enable"/>, so the detour never runs first; <see cref="Disable"/>
/// turns one off again for a feature that needs it only for a while.
/// </summary>
internal sealed class HookFactory(ISigScanner scanner, IGameInteropProvider interop, IPluginLog log)
{
    /// <summary>The game module's base address, which hook and scan offsets are relative to.</summary>
    public nint ModuleBase => scanner.Module.BaseAddress;

    /// <summary>The game module's size in memory: an address from <see cref="ModuleBase"/> up to this lies in the game's own image.</summary>
    public int ModuleSize => scanner.Module.ModuleMemorySize;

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
            var hook = interop.HookFromAddress(address, detour);
            status.MarkMade(address - scanner.Module.BaseAddress);
            return hook;
        }
        catch (Exception error)
        {
            status.MarkUnavailable(error.Message);
            log.Error(error, $"{status.Name}: the hook could not be made; it is off.");
            return null;
        }
    }

    /// <summary>
    /// Every place <paramref name="signature"/> matches in the game's code (Dalamud's <c>ScanAllText</c>, which searches the unpatched copy of
    /// the module and gives real addresses), each match that starts with a call or a jump followed to the function it reaches as
    /// <c>ScanText</c> does, the opcode and its displacement read from that copy so another plugin's hook on a prologue isn't followed.
    /// Never throws: a scan that fails, or reaches outside the game's code, says so in <see cref="SignatureScan.Problem"/>.
    /// </summary>
    public SignatureScan Scan(string signature)
    {
        try
        {
            var module = scanner.Module.BaseAddress;
            var text = module + (nint)scanner.TextSectionOffset;
            var end = text + scanner.TextSectionSize;
            var matches = scanner.ScanAllText(signature);
            var targets = new List<nint>();
            foreach (var match in matches)
            {
                var copy = scanner.SearchBase + (match - module);
                var target = Marshal.ReadByte(copy) is 0xE8 or 0xE9 ? match + 5 + Marshal.ReadInt32(copy, 1) : match;
                if (target < text || target >= end)
                    return new SignatureScan(signature, matches.Length, [], $"a match reaches +0x{target - module:X}, outside the game's code");
                if (!targets.Contains(target - module))
                    targets.Add(target - module);
            }
            return new SignatureScan(signature, matches.Length, [.. targets], null);
        }
        catch (Exception error)
        {
            log.Warning(error, $"The scan for {signature} failed.");
            return new SignatureScan(signature, 0, [], error.Message);
        }
    }

    /// <summary>
    /// A hook at the one function <paramref name="scan"/> reaches, left off as <see cref="FromAddress"/> leaves it. A signature that reaches
    /// no function or more than one makes no hook: its status says how many.
    /// </summary>
    public Hook<T>? FromScan<T>(HookStatus status, SignatureScan scan, T detour) where T : Delegate
    {
        if (scan.Offset is not { } offset)
        {
            var why = scan.Problem ?? (scan.Matches == 0 ? "signature not found" : $"signature matches {scan.Matches} places reaching {scan.Targets.Length} functions");
            status.MarkUnavailable(why);
            log.Warning($"{status.Name}: {why}; the hook is off.");
            return null;
        }
        return FromAddress(status, scanner.Module.BaseAddress + offset, detour);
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

    /// <summary>Turns a stored hook off again, kept made at its address (state Off). A failure marks it unavailable rather than throwing.</summary>
    public void Disable<T>(HookStatus status, Hook<T>? hook) where T : Delegate
    {
        if (hook == null)
            return;
        try
        {
            hook.Disable();
            status.MarkMade(hook.Address - scanner.Module.BaseAddress);
            log.Debug($"{status.Name}: off.");
        }
        catch (Exception error)
        {
            status.MarkUnavailable(error.Message);
            log.Error(error, $"{status.Name}: the hook could not be turned off.");
        }
    }
}
