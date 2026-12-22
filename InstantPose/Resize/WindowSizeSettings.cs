using System.Drawing;

namespace InstantPose.Resize;

/// <summary>
/// The window size feature's saved settings, WindowResize+'s under the same names (so its file reads straight into this, <see cref="Imported"/>).
/// Hotkeys are virtual-key codes.
/// </summary>
[Serializable]
public sealed class WindowSizeSettings
{
    /// <summary>Whether WindowResize+'s settings were looked for once; they are read only while this is false.</summary>
    public bool Imported { get; set; }

    /// <summary>Whether the Window size window opens when GPose starts (WindowResize+'s default was on; off here, where the posing window opens).</summary>
    public bool OpenAutomaticallyInGPose { get; set; }

    public int TargetWidth { get; set; } = 3840;
    public int TargetHeight { get; set; } = 2160;

    /// <summary>The target as the game is asked for it: 640 × 360 to 16384 × 16384 (Direct3D 11's largest texture), whatever was typed, saved or imported.</summary>
    public Size TargetSize() => new(Math.Clamp(TargetWidth, 640, 16384), Math.Clamp(TargetHeight, 360, 16384));

    public bool HotkeyEnabled { get; set; } = true;
    public int ToggleHotkey { get; set; } = 0x79; // F10

    /// <summary>Whether game and plugin windows keep their size and place on the monitor while the window is larger (off by default).</summary>
    public bool PreserveHudInVisibleArea { get; set; }

    /// <summary>Whether the ReShade add-on shows the whole frame fitted to the monitor while the window is larger.</summary>
    public bool ReShadeCompanionEnabled { get; set; }

    public bool VerticalPreview { get; set; }
    public bool PreviewRotationHotkeyEnabled { get; set; } = true;
    public int PreviewRotationHotkey { get; set; } = 0x78; // F9
    public bool PreviewHideHotkeyEnabled { get; set; } = true;
    public int PreviewHideHotkey { get; set; } = 0x7A; // F11

    /// <summary>The depth buffer the ReShade add-on pins: 0 off, 1 solid only, 2 with hair strands (<see cref="DepthMode"/>).</summary>
    public int CompanionDepthMode { get; set; } = 2;

    public bool LimitFpsWhileScaled { get; set; }
    public int ScaledFpsLimit { get; set; } = 30;

    /// <summary>Whether the general frame rate cap is on, everywhere and at any size (<c>/ipose fps</c>); off by default.</summary>
    public bool LimitFps { get; set; }

    /// <summary>The general cap, 5 to 360 FPS (<see cref="FrameRateLimit"/>); with the cap while larger on too, the lower one applies.</summary>
    public int FpsLimit { get; set; } = FrameRateLimit.DefaultFps;

    /// <summary>Whether <see cref="FpsHotkey"/> switches <see cref="LimitFps"/> on and off (off by default).</summary>
    public bool FpsHotkeyEnabled { get; set; }
    public int FpsHotkey { get; set; } = 0x23; // End
}
