using InstantPose.Tests.Support;
using InstantPose.Windows;

namespace InstantPose.Tests;

/// <summary>
/// One Escape press does one thing (R1a review): the press that clears the selection in the Posing window, drawn before another window, doesn't
/// also close that window, and the latch keeps every window open while the key stays down.
/// </summary>
internal static class EscapeRuleScenarios
{
    public static void Run()
    {
        Scenarios.Run(Guarded);
        Scenarios.Run(OnePress);
        Scenarios.Run(PopupClosedEarlier);
        Scenarios.Run(StillToRun);
    }

    static void Guarded()
    {
        Assertions.Check(!EscapeRule.Guarded(false, false), "nothing else to do and nothing ran: not guarded");
        Assertions.Check(EscapeRule.Guarded(true, false), "a popup or the action about to run: guarded");
        Assertions.Check(EscapeRule.Guarded(false, true), "the action already ran this frame in an earlier window: guarded");
    }

    static void PopupClosedEarlier()
    {
        // The main window's popup closed on the press before the Posing window handles the keys: it was open as the frame began, so the
        // action doesn't run too, whichever window owned it and however it closed.
        Assertions.Check(EscapeRule.PopupBlocks(true, false), "a popup open at the frame's start, closed since: the hotkeys don't run");
        Assertions.Check(EscapeRule.PopupBlocks(false, true), "a popup opened this frame: they don't run");
        Assertions.Check(!EscapeRule.PopupBlocks(false, false), "no popup: they run");
    }

    static void StillToRun()
    {
        // StillToRun(mainDrew, posingDrew, fires): a small window focused, the Posing window closed, the action to run at the frame's end.
        Assertions.Check(EscapeRule.StillToRun(true, false, true), "the main window drew, the Posing window didn't, the action fires: the small window is guarded");
        Assertions.Check(!EscapeRule.StillToRun(false, false, true), "the main window closed: nothing handles the keys, the small window closes on Escape");
        Assertions.Check(!EscapeRule.StillToRun(true, true, true), "the Posing window drew: the action ran already (Guarded's ranThisFrame covers it)");
        Assertions.Check(!EscapeRule.StillToRun(true, false, false), "nothing selected (the action doesn't fire): the small window closes");
        var (held, respect) = EscapeRule.Next(true, false, EscapeRule.Guarded(EscapeRule.StillToRun(true, false, true), false));
        Assertions.Check(!respect && held, "the press the frame's end will use: the small window stays open, latched");
    }

    static void OnePress()
    {
        // The reported order: the Posing window draws first and clears the selection, then the focused window draws. Its own check now sees no
        // selection (doesElse false), but the action ran this frame.
        var (held, respect) = EscapeRule.Next(true, false, EscapeRule.Guarded(false, true));
        Assertions.Check(!respect && held, "the press that cleared the selection: the later window stays open, latched");
        (held, respect) = EscapeRule.Next(true, held, EscapeRule.Guarded(false, false));
        Assertions.Check(!respect && held, "the key still down on the next frame: still open");
        (held, respect) = EscapeRule.Next(false, held, EscapeRule.Guarded(false, false));
        Assertions.Check(respect && !held, "let go: the next press may close the window");
        (held, respect) = EscapeRule.Next(true, held, EscapeRule.Guarded(false, false));
        Assertions.Check(respect && !held, "a fresh press with nothing to do: the window closes");
        // The other order, the window drawn first: its own check guards it before the action runs.
        (held, respect) = EscapeRule.Next(true, false, EscapeRule.Guarded(true, false));
        Assertions.Check(!respect && held, "the window drawn before the action: guarded by its own check");
    }
}
