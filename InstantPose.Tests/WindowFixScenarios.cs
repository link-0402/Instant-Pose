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
        Scenarios.Run(FieldsGoneEnd);
        Scenarios.Run(ClickIntoAnotherBox);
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

    /// <summary>The fields not drawn while a box is held (the map's click cleared the selection, or the window collapsed): no let-go is ever heard.</summary>
    static void FieldsGoneEnd()
    {
        var release = new FieldRelease();
        release.Taken();
        release.Began();
        Assertions.Check(!release.Ends(10), "a box taken begins the gesture");
        release.Taken();
        Assertions.Check(!release.Ends(11), "still held: goes on");
        Assertions.Check(release.Ends(12) && !release.Ends(13), "no box held and no let-go heard: ends, once");

        // A Tab, with a frame between the boxes, in a gesture begun here.
        release.Taken();
        release.Began();
        Assertions.Check(!release.Ends(20), "begun again");
        release.LetGo(21);
        Assertions.Check(!release.Ends(21), "let go: waits for the next box");
        release.Taken();
        Assertions.Check(!release.Ends(22), "taken in the next frame: the Tab goes on with the gesture");
        release.LetGo(23);
        Assertions.Check(!release.Ends(23) && release.Ends(24) && !release.Ends(25), "let go for good: ends, once");

        // One begun elsewhere (the Bridge's) isn't these boxes' to end.
        Assertions.Check(!release.Ends(30) && !release.Ends(31), "a gesture not begun here is left alone");
    }

    /// <summary>A click from one box into another, as <c>PosingWindow.Field</c> asks about each box in the order they are drawn.</summary>
    static void ClickIntoAnotherBox()
    {
        var release = new FieldRelease();
        var gesture = false;
        // Position 0 and scale 2, each frame: the box held, the one just taken and the one the click let go.
        void Frame(int frame, int held, int activated = -1, int letGo = -1)
        {
            for (var box = 0; box < 3; box++)
            {
                if (box == letGo)
                {
                    gesture = false;
                    release.Clicked();
                }
                if (box != held)
                    continue;
                var begins = release.Begins(box == activated);
                release.Taken();
                if (begins && !gesture)
                {
                    gesture = true;
                    release.Began();
                }
            }
            if (release.Ends(frame))
                gesture = false;
        }
        Frame(1, held: 2, activated: 2);
        Assertions.Check(gesture, "a box taken begins the gesture");
        Frame(2, held: 0, activated: 0, letGo: 2);
        Assertions.Check(!gesture, "a click into a box above ends it");
        Frame(3, held: 0);
        Assertions.Check(gesture, "and that box begins its own in the next frame");
        gesture = false;
        Frame(4, held: 0);
        Assertions.Check(!gesture, "once: a gesture ended elsewhere isn't begun again by a box still held");
        Frame(5, held: 2, activated: 2, letGo: 0);
        Assertions.Check(gesture, "a click into a box below begins its own at once");
        gesture = false;
        Frame(6, held: 2);
        Assertions.Check(!gesture, "and only then");
        Frame(7, held: -1, letGo: 2);
        Frame(8, held: 0, activated: 0);
        Assertions.Check(gesture, "let go by a click elsewhere, the next box begins as ever");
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
