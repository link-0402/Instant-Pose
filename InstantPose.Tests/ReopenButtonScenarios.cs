using System.Numerics;
using InstantPose.Tests.Support;
using InstantPose.Windows;

namespace InstantPose.Tests;

/// <summary>
/// The reopen button (P9.2, Ktisis's tray icon, row 193): it shows only in GPose with the posing window closed and the setting on, a press
/// is a drag only past the threshold, and its spot is the saved one (or the default) kept inside the game window.
/// </summary>
internal static class ReopenButtonScenarios
{
    public static void Run()
    {
        Scenarios.Run(Visibility);
        Scenarios.Run(ClickOrDrag);
        Scenarios.Run(Spot);
    }

    static void Visibility()
    {
        Assertions.Check(ReopenRule.Shows(true, false, true), "in GPose, the window closed, the setting on: shown");
        Assertions.Check(!ReopenRule.Shows(false, false, true), "out of GPose: hidden");
        Assertions.Check(!ReopenRule.Shows(true, true, true), "with the window open: hidden");
        Assertions.Check(!ReopenRule.Shows(true, false, false), "with the setting off: hidden");
        Assertions.Check(!ReopenRule.Shows(false, true, false), "none of them: hidden");
    }

    static void ClickOrDrag()
    {
        Assertions.Check(!ReopenRule.Dragged(Vector2.Zero, 6), "a press where it went down is a click");
        Assertions.Check(!ReopenRule.Dragged(new Vector2(3, 4), 6) && !ReopenRule.Dragged(new Vector2(-6, 0), 6), "a slip up to the threshold is still a click");
        Assertions.Check(ReopenRule.Dragged(new Vector2(0, -6.1f), 6) && ReopenRule.Dragged(new Vector2(5, 5), 6), "past it, in any direction, a drag");
    }

    static void Spot()
    {
        var viewport = new Vector2(1920, 1080);
        var button = new Vector2(40);
        Assertions.Check(ReopenRule.Place(null, ReopenRule.DefaultSpot, viewport, button) == ReopenRule.DefaultSpot, "never moved: the default spot");
        Assertions.Check(ReopenRule.Place(new Vector2(800, 600), ReopenRule.DefaultSpot, viewport, button) == new Vector2(800, 600), "moved: the saved spot");
        Assertions.Check(ReopenRule.Place(new Vector2(2500, -30), ReopenRule.DefaultSpot, viewport, button) == new Vector2(1880, 0),
            "a spot past the window's edge, from a bigger window: pulled back so the whole button shows");
        Assertions.Check(ReopenRule.Place(new Vector2(10, 10), ReopenRule.DefaultSpot, new Vector2(20), button) == Vector2.Zero, "a window smaller than the button: its corner");
    }
}
