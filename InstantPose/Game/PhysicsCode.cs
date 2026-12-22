using Dalamud.Memory;
using Dalamud.Plugin.Services;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>
/// The two places in the game's code the physics freeze patches. The address comes from the signature on every load, never a stored offset.
/// </summary>
internal sealed unsafe class PhysicsCode : IPhysicsCode
{
    private readonly nint address;

    private PhysicsCode(nint address, nint offset)
    {
        this.address = address;
        Offset = offset;
    }

    public nint Offset { get; }

    /// <summary>Finds the places, or null when the signature isn't there.</summary>
    public static PhysicsCode? Find(ISigScanner scanner) =>
        scanner.TryScanText(PhysicsSite.Signature, out var address) ? new PhysicsCode(address, address - scanner.Module.BaseAddress) : null;

    public PhysicsSiteBytes Read() =>
        PhysicsSite.Classify(new ReadOnlySpan<byte>((byte*)address, PhysicsSite.OriginalAtMatch.Length),
            new ReadOnlySpan<byte>((byte*)(address + PhysicsSite.SecondOffset), PhysicsSite.OriginalBefore.Length));

    public void Write(ReadOnlySpan<byte> atMatch, ReadOnlySpan<byte> before)
    {
        WriteRaw(address, atMatch.ToArray());
        WriteRaw(address + PhysicsSite.SecondOffset, before.ToArray());
    }

    // From Brio's ReplaceRaw (itself from SimpleTweaks): make the code writable, write, restore the protection.
    private static void WriteRaw(nint target, byte[] data)
    {
        var old = MemoryHelper.ChangePermission(target, data.Length, MemoryProtection.ExecuteReadWrite);
        MemoryHelper.WriteRaw(target, data);
        MemoryHelper.ChangePermission(target, data.Length, old);
    }
}
