using System.Drawing;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Interface.Utility;
using InstantPose.Resize;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The Window size window, WindowResize+'s window (UI/GPoseResizerWindow.cs) in Instant Pose's style: the target size and presets, the toggle
/// and its hotkey, keeping windows in reach, the frame limit while larger, the general frame rate cap, and the ReShade add-on's preview, depth
/// and setup. It keeps itself on the visible
/// part of the monitor while the game window is larger, unless window placement is being managed.
/// </summary>
internal sealed class WindowSizeWindow : ToolWindow
{
    private static readonly Size[] ResolutionPresets =
    [
        new(1920, 1080), new(2560, 1080), new(2560, 1440), new(3440, 1440), new(3840, 1600), new(3840, 2160),
        new(5120, 1440), new(5120, 2160), new(5120, 2880), new(7680, 2160), new(7680, 4320),
    ];

    private static readonly string[] ResolutionLabels =
    [
        "1920 × 1080 (16:9)", "2560 × 1080 (21:9)", "2560 × 1440 (16:9)", "3440 × 1440 (21:9)", "3840 × 1600 (24:10)", "3840 × 2160 (16:9)",
        "5120 × 1440 (32:9)", "5120 × 2160 (21:9)", "5120 × 2880 (16:9)", "7680 × 2160 (32:9)", "7680 × 4320 (16:9)",
    ];

    private static readonly VirtualKey[] Hotkeys =
    [
        VirtualKey.F1, VirtualKey.F2, VirtualKey.F3, VirtualKey.F4, VirtualKey.F5, VirtualKey.F6, VirtualKey.F7, VirtualKey.F8,
        VirtualKey.F9, VirtualKey.F10, VirtualKey.F11, VirtualKey.F12, VirtualKey.INSERT, VirtualKey.HOME, VirtualKey.END,
        VirtualKey.PRIOR, VirtualKey.NEXT,
    ];

    private static readonly string[] HotkeyLabels = [.. Hotkeys.Select(key => WindowSizer.KeyName((int)key))];

    // Indexed by DepthMode.
    private static readonly string[] DepthModeLabels = ["Off (Generic Depth decides)", "Solid only", "With hair strands"];

    private readonly WindowSizer sizer;
    private readonly ReShadeAddonPanel addon;
    private readonly Action save;
    private Vector2? lastWindowPosition;
    private Vector2? lastWindowSize;
    private ScreenGeometry? lastGeometry;
    private Vector2 lastViewportOrigin;
    private Vector2 lastViewportSize;
    private uint windowId;
    // Numbers as typed, applied once their field is left.
    private int? widthDraft;
    private int? heightDraft;
    private int? fpsDraft;

    public WindowSizeWindow(WindowSizer sizer, ReShadeAddonPanel addon, Action save)
        : base("Window size###instantpose-window-size", ImGuiWindowFlags.NoResize | ImGuiWindowFlags.AlwaysAutoResize)
    {
        this.sizer = sizer;
        this.addon = addon;
        this.save = save;
    }

    private WindowSizeSettings Config => sizer.Settings;

    public override bool DrawConditions() => !sizer.Disposing;

    public override void OnOpen()
    {
        widthDraft = heightDraft = null;
        addon.Refresh();
    }

    /// <summary>WindowResize+'s placement: near the visible area's top left, kept where it was dragged, and always in reach.</summary>
    protected override void OnPreDraw()
    {
        if (sizer.PlacementManaged)
        {
            Position = null;
            return;
        }
        var viewport = ImGui.GetMainViewport();
        if (!sizer.SizeHelper.TryGetGeometry(out var geometry) || viewport.Size.X <= 0 || viewport.Size.Y <= 0)
        {
            Position = viewport.Pos + new Vector2(20f, 20f) * ImGuiHelpers.GlobalScale;
            PositionCondition = ImGuiCond.FirstUseEver;
            return;
        }
        float margin = 12f * ImGuiHelpers.GlobalScale;
        var position = new Vector2(geometry.VisibleDesktop.Left + margin, geometry.VisibleDesktop.Top + margin);
        var window = ImGuiP.FindWindowByID(windowId);
        if (!window.IsNull && lastGeometry == geometry && lastViewportOrigin == viewport.Pos)
            position = geometry.ImGuiToDesktop(window.Pos, viewport.Pos, viewport.Size);
        else if (lastGeometry is { } previous && lastWindowPosition is { } lastPosition)
            position = previous.ImGuiToDesktop(lastPosition, lastViewportOrigin, lastViewportSize);
        var size = (lastWindowSize ?? new Vector2(400, 300)) * new Vector2(geometry.ClientSize.Width, geometry.ClientSize.Height) / viewport.Size;
        position = WindowReachability.Clamp(position, size, geometry.VisibleDesktop, ImGuiHelpers.GlobalScale);
        Position = geometry.DesktopToImGui(position, viewport.Pos, viewport.Size);
        PositionCondition = ImGuiCond.Always;
    }

    protected override void DrawContent()
    {
        var width = 120f * Theme.Current.Metrics.Scale;
        if (sizer.RetiredPluginLoaded)
            Ui.Banner("window-size-retired", Severity.Warning,
                "WindowResize+ is loaded. Window size is part of Instant Pose now: disable or remove WindowResize+ in the plugin installer.");
        else if (sizer.StartError is { } error)
            Ui.Banner("window-size-error", Severity.Error, error);
        else if (sizer.Running)
            DrawSize(width);

        // Paced even while the rest isn't running.
        ImGui.Spacing();
        Ui.SectionHeader("Frame rate");
        DrawFrameRate(width);
        DrawFpsHotkey(width);

        ImGui.Spacing();
        Ui.SectionHeader("ReShade add-on");
        DrawPreview();
        ImGui.Spacing();
        addon.Draw();

        lastWindowPosition = ImGui.GetWindowPos();
        lastWindowSize = ImGui.GetWindowSize();
        windowId = ImGuiP.GetCurrentWindow().ID;
        if (sizer.SizeHelper.TryGetGeometry(out var geometry))
        {
            lastGeometry = geometry;
            lastViewportOrigin = ImGui.GetMainViewport().Pos;
            lastViewportSize = ImGui.GetMainViewport().Size;
        }
    }

    private void DrawSize(float width)
    {
        var current = sizer.SizeHelper.GetWindowSize();
        var original = sizer.OriginalSize;
        Ui.Muted($"Now {current.Width} × {current.Height}, original {original.Width} × {original.Height}");
        ImGui.Spacing();

        Ui.SectionHeader("Target size");
        if (NumberField("Width", ref widthDraft, Config.TargetWidth, 100, width, out int targetWidth))
            SaveTarget(targetWidth, Config.TargetHeight);
        if (NumberField("Height", ref heightDraft, Config.TargetHeight, 100, width, out int targetHeight))
            SaveTarget(Config.TargetWidth, targetHeight);
        int selected = Array.IndexOf(ResolutionPresets, Config.TargetSize());
        ImGui.SetNextItemWidth(width * 1.5f);
        if (ImGui.Combo("Preset", ref selected, ResolutionLabels, ResolutionLabels.Length))
            SaveTarget(ResolutionPresets[selected].Width, ResolutionPresets[selected].Height);
        if (Ui.PrimaryButton(current == Config.TargetSize() ? "Back to original size" : "Use target size"))
            sizer.ToggleResolution();
        Ui.HintWrapped("The game must be in borderless or windowed mode. A larger window grows evenly past the monitor's edges.");

        ImGui.Spacing();
        Ui.SectionHeader("Hotkey and opening");
        bool hotkeyEnabled = Config.HotkeyEnabled;
        if (Ui.Checkbox("Hotkey switches size##size-hotkey", ref hotkeyEnabled))
        {
            Config.HotkeyEnabled = hotkeyEnabled;
            save();
        }
        Ui.Tooltip("Pressing it at the target size goes back to the original; at any other size it applies the target. Works anywhere, with this window closed.");
        if (hotkeyEnabled)
            KeyCombo("Key##size-key", Config.ToggleHotkey, key => Config.ToggleHotkey = key, width);
        bool openAuto = Config.OpenAutomaticallyInGPose;
        if (Ui.Checkbox("Open this window in GPose##size-open", ref openAuto))
        {
            Config.OpenAutomaticallyInGPose = openAuto;
            save();
        }

        ImGui.Spacing();
        Ui.SectionHeader("While larger");
        bool preserve = Config.PreserveHudInVisibleArea;
        if (Ui.Checkbox("Keep game and plugin windows in reach##size-preserve", ref preserve))
            sizer.SetPreserveHud(preserve);
        Ui.Tooltip("The HUD, GPose controls and plugin windows keep their size and place on the monitor while the window is larger. " +
                   "Turning it off while larger goes back to the original size first.");
        bool limitFps = Config.LimitFpsWhileScaled;
        if (Ui.Checkbox("Limit FPS##size-fps", ref limitFps))
        {
            Config.LimitFpsWhileScaled = limitFps;
            save();
        }
        Ui.Tooltip("Lowers the load of rendering a large frame. Held from before a resize until the original size is confirmed. " +
                   "With Frame rate's Limit FPS on too, the lower cap applies.");
        if (limitFps)
        {
            int fps = Config.ScaledFpsLimit;
            ImGui.SetNextItemWidth(width);
            if (ImGui.InputInt("FPS (5 to 120)##size-fps-limit", ref fps, 1, 10))
            {
                Config.ScaledFpsLimit = ScalingFrameLimit.Normalize(fps);
                save();
            }
            int active = sizer.ActiveFpsLimit;
            Ui.Hint(active > 0 ? $"Active: at most {active} FPS" : "Not active at the original size");
        }
    }

    /// <summary>The general frame rate cap, at any size and in or out of GPose (also <c>/ipose fps</c>).</summary>
    private void DrawFrameRate(float width)
    {
        bool limitFps = Config.LimitFps;
        if (Ui.Checkbox("Limit FPS##fps", ref limitFps))
        {
            Config.LimitFps = limitFps;
            save();
        }
        Ui.Tooltip("Caps the game's frame rate everywhere, changeable on the fly with /ipose fps <number>, /ipose fps on or off (macros too), " +
                   "or switched on and off with the hotkey below. " +
                   "With Limit FPS while larger on too, the lower cap applies. The game's own Frame Rate Threshold (System Configuration) " +
                   "still caps on top of this.");
        if (!limitFps)
            return;
        if (NumberField("FPS (5 to 360)##fps-limit", ref fpsDraft, Config.FpsLimit, 10, width, out int fps))
        {
            Config.FpsLimit = FrameRateLimit.Normalize(fps);
            save();
        }
        int paced = sizer.PacedFps;
        Ui.Hint(paced <= 0 ? "Not active" : paced < Config.FpsLimit ? $"Active: at most {paced} FPS (the cap while larger is lower)" : $"Active: at most {paced} FPS");
    }

    /// <summary>The key that switches Limit FPS, shown with the cap off too so it can switch it on.</summary>
    private void DrawFpsHotkey(float width)
    {
        bool enabled = Config.FpsHotkeyEnabled;
        if (Ui.Checkbox("Hotkey switches Limit FPS##fps-hotkey", ref enabled))
        {
            Config.FpsHotkeyEnabled = enabled;
            save();
        }
        Ui.Tooltip("Turns Limit FPS on or off anywhere, with this window closed; chat says which.");
        if (!enabled)
            return;
        KeyCombo("Key##fps-key", Config.FpsHotkey, key => Config.FpsHotkey = key, width);
        if (!sizer.FpsHotkeyFree())
            Ui.HintWrapped("Another Window size hotkey uses this key. Choose another key to switch the FPS limit.");
    }

    /// <summary>The add-on's preview and depth settings (they apply once it is loaded) and its connection line.</summary>
    private void DrawPreview()
    {
        var width = 160f * Theme.Current.Metrics.Scale;
        bool preview = Config.ReShadeCompanionEnabled;
        if (Ui.Checkbox("Fit the frame to the monitor##size-preview", ref preview))
        {
            Config.ReShadeCompanionEnabled = preview;
            save();
        }
        Ui.Tooltip("While the window is larger, the monitor shows the whole frame with black bars. Game UI clicks follow it; plugin windows keep their normal input.");
        // Depth pinning works with or without the preview.
        int depthMode = Math.Clamp(Config.CompanionDepthMode, 0, DepthModeLabels.Length - 1);
        ImGui.SetNextItemWidth(width);
        if (ImGui.Combo("Depth buffer##size-depth", ref depthMode, DepthModeLabels, DepthModeLabels.Length))
        {
            Config.CompanionDepthMode = depthMode;
            save();
        }
        Ui.Tooltip("Which of the game's depth buffers ReShade uses. With hair strands keeps fine hair sharp under depth of field.");
        if (preview)
        {
            bool vertical = Config.VerticalPreview;
            if (Ui.Checkbox("Turn the frame 90° clockwise##size-vertical", ref vertical))
            {
                Config.VerticalPreview = vertical;
                save();
            }
            bool rotationHotkey = Config.PreviewRotationHotkeyEnabled;
            if (Ui.Checkbox("Turn hotkey##size-rotate-hotkey", ref rotationHotkey))
            {
                Config.PreviewRotationHotkeyEnabled = rotationHotkey;
                save();
            }
            if (rotationHotkey)
            {
                KeyCombo("Key##size-rotate-key", Config.PreviewRotationHotkey, key => Config.PreviewRotationHotkey = key, width);
                if (Config.HotkeyEnabled && Config.PreviewRotationHotkey == Config.ToggleHotkey)
                    Ui.HintWrapped("This key switches the size. Choose another key to turn the frame.");
                else if (Config.PreviewHideHotkeyEnabled && Config.PreviewRotationHotkey == Config.PreviewHideHotkey)
                    Ui.HintWrapped("This key hides the fitted frame. Choose another key to turn it.");
            }
            bool hideHotkey = Config.PreviewHideHotkeyEnabled;
            if (Ui.Checkbox("Hide hotkey##size-hide-hotkey", ref hideHotkey))
            {
                Config.PreviewHideHotkeyEnabled = hideHotkey;
                save();
            }
            Ui.Tooltip("Hides or shows the fitted frame until the next resize.");
            if (hideHotkey)
            {
                KeyCombo("Key##size-hide-key", Config.PreviewHideHotkey, key => Config.PreviewHideHotkey = key, width);
                if (Config.HotkeyEnabled && Config.PreviewHideHotkey == Config.ToggleHotkey)
                    Ui.HintWrapped("This key switches the size. Choose another key to hide the frame.");
            }
        }
        if (sizer.Running)
            Ui.HintWrapped(sizer.DescribeLink());
    }

    private void KeyCombo(string label, int key, Action<int> set, float width)
    {
        int index = Array.IndexOf(Hotkeys, (VirtualKey)key);
        if (index < 0)
            index = Array.IndexOf(Hotkeys, VirtualKey.F10);
        ImGui.SetNextItemWidth(width);
        if (ImGui.Combo(label, ref index, HotkeyLabels, HotkeyLabels.Length))
        {
            set((int)Hotkeys[index]);
            save();
        }
    }

    /// <summary>
    /// A number with step buttons, showing <paramref name="draft"/> while it is typed and <paramref name="saved"/> otherwise. True when
    /// <paramref name="value"/> is to be applied: typed digits stay the draft until Enter or leaving the field (so typing 60 never applies 6),
    /// the buttons apply at once.
    /// </summary>
    private static bool NumberField(string label, ref int? draft, int saved, int fastStep, float width, out int value)
    {
        value = draft ?? saved;
        ImGui.SetNextItemWidth(width);
        bool changed = ImGui.InputInt(label, ref value, 1, fastStep);
        // InputInt groups its text field (the label's ID) with its step buttons, and the last item is the part that is active.
        if (ImGui.IsItemActive() && ImGuiP.GetItemID() == ImGui.GetID(label))
        {
            if (changed)
                draft = value;
            return false;
        }
        bool apply = changed || draft != null;
        draft = null;
        return apply;
    }

    private void SaveTarget(int width, int height)
    {
        Config.TargetWidth = width;
        Config.TargetHeight = height;
        var target = Config.TargetSize();
        Config.TargetWidth = target.Width;
        Config.TargetHeight = target.Height;
        save();
    }
}
