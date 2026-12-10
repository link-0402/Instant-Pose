namespace InstantPose.Windows;

/// <summary>
/// One Escape press does one thing, across every window (R1a, R1b reviews): it closes a popup, or runs the action bound to it (clearing the
/// selection), or closes the focused window. A popup open when the frame began blocks the action for the whole frame, whichever window
/// closed it and however (<see cref="PopupBlocks"/>); a window is guarded by the action whether it already ran in a window drawn earlier or is
/// still to run at the frame's end (<see cref="StillToRun"/>); and the latch keeps every window open while a guarded press stays down.
/// Pure; <see cref="EscapeGuard"/> applies it to a window each frame.
/// </summary>
internal static class EscapeRule
{
    /// <summary>
    /// Whether Escape is guarded for a window this frame: it <paramref name="doesElse"/> there now (a popup open with the window in front, the
    /// action bound to it about to run), or the action already <paramref name="ranThisFrame"/> in a window drawn earlier.
    /// </summary>
    public static bool Guarded(bool doesElse, bool ranThisFrame) => doesElse || ranThisFrame;

    /// <summary>
    /// Whether a popup keeps the hotkeys (Escape's action among them) from running: one was open when the frame began (<paramref name="openAtStart"/>,
    /// so the press that closed it earlier in the frame, in any window, does nothing more) or is open now.
    /// </summary>
    public static bool PopupBlocks(bool openAtStart, bool openNow) => openAtStart || openNow;

    /// <summary>
    /// Whether Escape's action is still to run this frame at its end (the Posing window's <c>FrameEnd</c>), so a window drawn before it must
    /// not close on the press: the main window drew (<paramref name="mainDrew"/>, so the frame's end handles the keys), the Posing window
    /// didn't (<paramref name="posingDrew"/>, else it ran them already), and the action <paramref name="fires"/> now.
    /// </summary>
    public static bool StillToRun(bool mainDrew, bool posingDrew, bool fires) => mainDrew && !posingDrew && fires;

    /// <summary>
    /// The latch over frames: a press that was guarded stays <paramref name="held"/> until the key is let go. The new held state, and whether
    /// the window may close on Escape this frame (its <c>RespectCloseHotkey</c>).
    /// </summary>
    public static (bool Held, bool Respect) Next(bool down, bool held, bool guarded)
    {
        var holding = down && (held || guarded);
        return (holding, !guarded && !holding);
    }
}
