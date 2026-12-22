using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The physics freeze beside another plugin's on the same code. Brio saves whatever bytes it finds and writes them back as it unfreezes
/// (its <c>PhysicsService</c>), so frozen over ours it puts our NOPs back: whatever the order, the game's code must be there in the end.
/// </summary>
internal static class PhysicsFreezeScenarios
{
    public static void Run()
    {
        Scenarios.Run(Alone);
        Scenarios.Run(LetGoBeforeTheOther);
        Scenarios.Run(LetGoAfterTheOther);
        Scenarios.Run(GPoseEnds);
        Scenarios.Run(OtherFirst);
        Scenarios.Run(ReloadedWhileCovered);
        Scenarios.Run(ChangedCode);
        Scenarios.Run(NotFound);
    }

    private sealed class Code : IPhysicsCode
    {
        public byte[] At = [0x0F, 0x11, 0x48, 0x10];
        public byte[] Before = [0x0F, 0x11, 0x00];
        public int Writes;

        public nint Offset => 0x1234;
        public PhysicsSiteBytes Read() => PhysicsSite.Classify(At, Before);

        public void Write(ReadOnlySpan<byte> atMatch, ReadOnlySpan<byte> before)
        {
            (At, Before) = (atMatch.ToArray(), before.ToArray());
            Writes++;
        }

        /// <summary>The game's own bytes, spelled out here and not taken from <see cref="PhysicsSite"/>.</summary>
        public bool Whole => At.SequenceEqual(new byte[] { 0x0F, 0x11, 0x48, 0x10 }) && Before.SequenceEqual(new byte[] { 0x0F, 0x11, 0x00 });
    }

    /// <summary>Brio's PhysicsService: FreezeEnable saves the bytes it replaces, FreezeRevert writes the saved ones.</summary>
    private sealed class Other(Code code)
    {
        private (byte[] At, byte[] Before) saved;

        public void Freeze()
        {
            saved = (code.At, code.Before);
            (code.At, code.Before) = ([0x90, 0x90, 0x90, 0x90], [0x90, 0x90, 0x90]);
        }

        public void Unfreeze() => (code.At, code.Before) = saved;
    }

    private static PhysicsFreeze Make(Code? code, List<string>? warnings = null) => new(code, _ => { }, message => warnings?.Add(message));

    static void Alone()
    {
        var code = new Code();
        var physics = Make(code);
        Assertions.Check(physics.State == FreezeState.Off && code.Writes == 0, "the game's code: off, nothing written");
        physics.Enable(false);
        Assertions.Check(physics.State == FreezeState.Off && code.Whole, "refused outside GPose");
        physics.Enable(true);
        physics.Tick(true);
        Assertions.Check(physics.State == FreezeState.On && !code.Whole, "frozen");
        Assertions.Check(physics.Disable("test") == "Physics unfrozen." && physics.State == FreezeState.Off && code.Whole, "unfrozen: the game's bytes are back");
        physics.Enable(true);
        physics.Dispose();
        Assertions.Check(code.Whole, "unloading unfreezes");
    }

    static void LetGoBeforeTheOther()
    {
        var code = new Code();
        var physics = Make(code);
        var brio = new Other(code);
        physics.Enable(true);
        brio.Freeze();
        physics.Tick(true);
        Assertions.Check(physics.State == FreezeState.On, "frozen in both: ours is still on");
        var message = physics.Disable("test");
        physics.Tick(true);
        Assertions.Check(physics.State == FreezeState.FrozenByOther && code.Read() == PhysicsSiteBytes.Frozen, "let go here: the other plugin's freeze stays");
        Assertions.Check(message.Contains("Another plugin", StringComparison.Ordinal), "and the answer says so");
        brio.Unfreeze();
        physics.Tick(true);
        Assertions.Check(code.Whole && physics.State == FreezeState.Off, "then let go there: physics move again, in GPose too");
        physics.Enable(true);
        physics.Disable("test");
        Assertions.Check(code.Whole, "and the button works as before");
    }

    static void LetGoAfterTheOther()
    {
        var code = new Code();
        var warnings = new List<string>();
        var physics = Make(code, warnings);
        var brio = new Other(code);
        physics.Enable(true);
        brio.Freeze();
        physics.Tick(true);
        brio.Unfreeze();
        physics.Tick(true);
        Assertions.Check(physics.State == FreezeState.On && !code.Whole && warnings.Count == 0, "let go there first: ours holds on");
        physics.Disable("test");
        Assertions.Check(code.Whole && physics.State == FreezeState.Off, "then here: the game's bytes are back");
    }

    /// <summary>Leaving GPose with both on, whichever plugin's framework handler runs first.</summary>
    static void GPoseEnds()
    {
        foreach (var oursFirst in new[] { true, false })
        {
            var code = new Code();
            var physics = Make(code);
            var brio = new Other(code);
            physics.Enable(true);
            brio.Freeze();
            physics.Tick(true);
            if (oursFirst)
                physics.Tick(false);
            brio.Unfreeze();
            physics.Tick(false);
            physics.Tick(false);
            Assertions.Check(code.Whole && physics.State == FreezeState.Off, $"GPose ends with both on, {(oursFirst ? "ours" : "the other")} first: the game's bytes are back");
        }
    }

    static void OtherFirst()
    {
        var code = new Code();
        var physics = Make(code);
        var brio = new Other(code);
        brio.Freeze();
        physics.Enable(true);
        physics.Tick(true);
        physics.Disable("test");
        physics.Dispose();
        Assertions.Check(physics.State == FreezeState.FrozenByOther && code.Writes == 0, "frozen by the other plugin first: we write nothing");
        brio.Unfreeze();
        physics.Tick(true);
        Assertions.Check(code.Whole && physics.State == FreezeState.Off, "and its unfreezing is noticed");
    }

    static void ReloadedWhileCovered()
    {
        var code = new Code();
        var first = Make(code);
        var brio = new Other(code);
        first.Enable(true);
        brio.Freeze();
        first.Dispose();
        Assertions.Check(code.Read() == PhysicsSiteBytes.Frozen, "unloaded with both on: the other plugin's freeze stays");
        brio.Unfreeze();
        var second = Make(code);
        Assertions.Check(code.Whole && second.State == FreezeState.Off, "our NOPs put back meanwhile are removed at the next load");
    }

    static void ChangedCode()
    {
        var code = new Code { At = [0x0F, 0x11, 0x48, 0x18] };
        var physics = Make(code);
        physics.Enable(true);
        physics.Tick(true);
        Assertions.Check(physics.State == FreezeState.Unavailable && code.Writes == 0, "code we don't know is never written");

        code = new Code();
        var warnings = new List<string>();
        physics = Make(code, warnings);
        physics.Enable(true);
        code.At = [0xE9, 0, 0, 0];
        physics.Disable("test");
        Assertions.Check(code.At[0] == 0xE9 && code.Writes == 1 && warnings.Count == 1 && physics.State == FreezeState.Unavailable, "nor written back over");
    }

    static void NotFound()
    {
        var physics = Make(null);
        physics.Tick(true);
        Assertions.Check(physics.Enable(true) == "signature not found" && physics.State == FreezeState.Unavailable && physics.Offset == 0, "no signature: unavailable");
        physics.Dispose();
    }
}
