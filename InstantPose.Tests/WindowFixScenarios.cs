using System.Numerics;
using InstantPose.Tests.Support;
using InstantPose.Windows;

namespace InstantPose.Tests;

/// <summary>The P1.2 window fixes that are pure: a Tab between field boxes goes on with the gesture, and a helper's dot loses to its joint's.</summary>
internal static class WindowFixScenarios
{
    public static void Run()
    {
        Scenarios.Run(TabGoesOn);
        Scenarios.Run(HelperDotLoses);
    }

    static void TabGoesOn()
    {
        // Let go and taken in the same frame, in either order.
        var release = new FieldRelease();
        release.LetGo(10);
        release.Taken();
        Assertions.Check(!release.Ends(10) && !release.Ends(11), "let go and taken in one frame: the gesture goes on");
        release.Taken();
        release.LetGo(20);
        Assertions.Check(!release.Ends(20), "taken, then let go, in one frame: not yet");
        release.Taken();
        Assertions.Check(!release.Ends(21), "taken in the next frame: the gesture goes on");

        // Let go, and the next box taken a frame later.
        release.LetGo(30);
        Assertions.Check(!release.Ends(30), "the let-go's own frame never ends it");
        release.Taken();
        Assertions.Check(!release.Ends(31), "the next box taken the frame after: goes on");

        // Let go for good.
        release.LetGo(40);
        Assertions.Check(!release.Ends(40) && release.Ends(41) && !release.Ends(42), "nothing taken for a frame: ends, once");
    }

    static void HelperDotLoses()
    {
        Vector2[] at = [new(100, 100), new(100.5f, 100), new(120, 100)];
        bool[] shown = [true, true, true];
        bool[] helper = [true, false, false];
        var mouse = new Vector2(99, 100);
        Assertions.Check(BoneOverlayModes.Nearest(at, shown, mouse, 10) == 0, "without the helper marks the nearer dot wins");
        Assertions.Check(BoneOverlayModes.Nearest(at, shown, mouse, 10, helper) == 1, "a joint on a helper's spot wins over it");
        Assertions.Check(BoneOverlayModes.Nearest(at, shown, new Vector2(118, 100), 10, helper) == 2, "a dot apart still wins by distance");
        Assertions.Check(BoneOverlayModes.IsHelper("n_hte_l") && BoneOverlayModes.IsHelper("nf_eye_l") && !BoneOverlayModes.IsHelper("j_te_l"),
            "n_ and nf_ bones are helpers");
    }
}
