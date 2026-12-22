using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using InstantPose.Game;

namespace InstantPose.Windows;

/// <summary>
/// The free camera's keys and wheel, with no input hook (the hybrid, p5-map section 4; Instant Edit's <c>Ui/Timeline/FreeCamera.cs</c>,
/// <c>Tick</c>, <c>Input</c>, <c>Take</c> and <c>GameInFront</c>). On the framework tick, before the game's update reads the keys: while a free
/// camera flies and the game window has the keyboard (no window, text field or game chat has it; or the posing window has it with nothing
/// taking text), its keys (<see cref="Hotkeys.FlightInput"/>, bound in Settings) are read from the desktop's key state and taken from the
/// game's through <see cref="ShortcutKeys.TakeFromGame"/>, so nothing bound to them fires; Shift, Ctrl and Alt stay the game's. It moves
/// <see cref="FreeFlight.Step"/> by the frame's seconds (at most a tenth). The wheel over the game (Dalamud gives ImGui the wheel only over its
/// windows) sets the speed, one notch a frame at most, while the zoom hold keeps the game's zoom from following. Escape, with the game in
/// front, leaves the free camera, or puts a flying game camera back as a game camera (<see cref="CameraList.Leave"/>), and stays away from the
/// game until let go, so GPose doesn't end too. The
/// mouse needs nothing here: the game turns its own camera and the free camera follows it. The Bridge's fly runs the same step with a set
/// input for a set time. The free camera settings are here too, saved.
/// </summary>
internal sealed unsafe partial class FreeCameraKeys(PoseSession session, PoseEditor editor, Configuration config, Action save, ShortcutKeys keys)
{
    /// <summary>The Bridge's fly: a set input for a set number of seconds of frames, at a set speed or the camera's.</summary>
    private sealed class Run(FreeInput input, float? speed, double seconds)
    {
        public FreeInput Input { get; } = input;
        public float? Speed { get; } = speed;
        public double Left { get; set; } = seconds;
        public double Done { get; set; }
        public int Frames { get; set; }
    }

    private bool escapeHeld;
    private bool windowKeyboard;
    private Run? run;
    private (double Done, int Frames)? finished;

    /// <summary>Why the last Escape couldn't leave the free camera, or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>Whether the keys move a free camera now: one flies, its hook is on and the camera can be set.</summary>
    public bool Flying => session.CameraControl.Flight != null && session.GPose.IsGPosing && session.CameraHooks.UpdateOn && session.CameraControl.Problem == null;

    /// <summary>Whether the Escape that left the free camera is still held: the posing window's keys leave it alone too.</summary>
    public bool EscapeHeld => escapeHeld;

    /// <summary>A new free camera's speed, metres a second; saved.</summary>
    public float Speed
    {
        get => FreeCameraMotion.ClampSpeed(config.FreeCameraSpeed);
        set
        {
            var speed = FreeCameraMotion.ClampSpeed(value);
            if (config.FreeCameraSpeed == speed)
                return;
            config.FreeCameraSpeed = speed;
            save();
        }
    }

    /// <summary>Whether a new free camera's keys move it; saved.</summary>
    public bool Moves
    {
        get => config.FreeCameraMoves;
        set
        {
            if (config.FreeCameraMoves == value)
                return;
            config.FreeCameraMoves = value;
            save();
        }
    }

    /// <summary>Whether the keys and the turn flip past 90 degrees of roll; saved.</summary>
    public bool Flip
    {
        get => config.FreeCameraFlipKeys;
        set
        {
            if (config.FreeCameraFlipKeys == value)
                return;
            config.FreeCameraFlipKeys = value;
            save();
        }
    }

    /// <summary>The Bridge's fly running now: seconds done and left, frames.</summary>
    public (double Done, double Left, int Frames)? Running => run is { } now ? (now.Done, now.Left, now.Frames) : null;

    /// <summary>The posing window has the keyboard this frame with nothing taking text: the next tick reads the keys too.</summary>
    public void WindowHasKeyboard() => windowKeyboard = true;

    /// <summary>
    /// Escape closes the popup being drawn, as <see cref="PosingWindow.CloseOnEscape"/> does with the same shortcut keys (its key kept from
    /// the game); for the camera editor's popups, which have no handle on the posing window (U5).
    /// </summary>
    public void CloseOnEscape()
    {
        if (keys.Pressed(ImGuiKey.Escape, VirtualKey.ESCAPE, Hotkeys.Modifiers(false, false, false)))
            ImGui.CloseCurrentPopup();
    }

    /// <summary>The Bridge's fly: <paramref name="input"/> for <paramref name="seconds"/> of frames, at <paramref name="speed"/> or the camera's. Framework thread.</summary>
    public void Fly(FreeInput input, float? speed, double seconds) => run = new Run(input, speed, Math.Max(0, seconds));

    /// <summary>The fly's last state once it has ended (seconds done and frames), taken once.</summary>
    public (double Done, int Frames)? TakeFinished()
    {
        if (finished is not { } done)
            return null;
        finished = null;
        return done;
    }

    // Runs before the game's own update, which reads the keys and then updates the camera.
    public void Tick(IFramework framework)
    {
        var window = windowKeyboard;
        windowKeyboard = false;
        GuideKey(window);
        // The Escape that left the free camera stays away from the game until it is let go, or GPose would end on it.
        if (escapeHeld)
        {
            escapeHeld = ShortcutKeys.Down(VirtualKey.ESCAPE);
            if (escapeHeld)
                keys.TakeFromGame(VirtualKey.ESCAPE);
        }
        if (!Flying || session.CameraControl.Flight is not { } flight)
        {
            End();
            return;
        }
        flight.Flip = config.FreeCameraFlipKeys;
        var io = ImGui.GetIO();
        var gameKeyboard = !io.WantTextInput && GameInFront() && !ShortcutKeys.GameTyping();
        var game = gameKeyboard && !io.WantCaptureKeyboard;
        if (game && !escapeHeld && !session.Still.EscapeHeld && ShortcutKeys.Down(VirtualKey.ESCAPE))
        {
            keys.TakeFromGame(VirtualKey.ESCAPE);
            escapeHeld = true;
            End();
            Problem = session.Cameras.Leave();
            return;
        }
        var input = UIInputData.Instance();
        if (input != null && !io.WantCaptureMouse)
            flight.Speed = FreeCameraMotion.Speed(flight.Speed, Math.Sign(input->UIFilteredCursorInputs.MouseWheel));
        var seconds = (float)Math.Min(framework.UpdateDelta.TotalSeconds, 0.1);
        if (run is { } scripted)
        {
            var step = (float)Math.Min(seconds, scripted.Left);
            flight.Step(scripted.Input, scripted.Speed ?? flight.Speed, step);
            scripted.Left -= step;
            scripted.Done += step;
            scripted.Frames++;
            if (scripted.Left <= 0)
                End();
            return;
        }
        if (game || gameKeyboard && window)
            flight.Step(Read(flight), flight.Speed, seconds);
    }

    /// <summary>The fly ends: its state kept for the Bridge.</summary>
    private void End()
    {
        if (run is not { } ended)
            return;
        finished = (ended.Done, ended.Frames);
        run = null;
    }

    /// <summary>The free camera's keys held now, taken from the game; none while its movement is off or it is locked.</summary>
    private FreeInput Read(FreeFlight flight)
    {
        if (!flight.Moves || flight.Locked)
            return default;
        var table = editor.HotkeyTable;
        // A modifier no key here uses is the game's shortcut: the keys are left to it.
        if (Hotkeys.FlightBlocked(table, ShortcutKeys.Down(VirtualKey.CONTROL), ShortcutKeys.Down(VirtualKey.SHIFT), ShortcutKeys.Down(VirtualKey.MENU)))
            return default;
        foreach (var key in Hotkeys.FlightKeys(table))
            if (ShortcutKeys.Down((VirtualKey)key))
                keys.TakeFromGame((VirtualKey)key);
        return Hotkeys.FlightInput(table, key => ShortcutKeys.Down((VirtualKey)key));
    }

    // The key state is the whole desktop's: only keys pressed into the game's window count.
    internal static bool GameInFront()
    {
        var window = GetForegroundWindow();
        return window != 0 && GetWindowThreadProcessId(window, out var process) != 0 && process == (uint)Environment.ProcessId;
    }

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, out uint process);
}
