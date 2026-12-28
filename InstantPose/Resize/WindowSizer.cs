using System.Diagnostics;
using System.Drawing;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Game.Text;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using InstantPose.Windows;

namespace InstantPose.Resize;

/// <summary>
/// The window size feature, WindowResize+'s plugin class (WindowResizePlus/Plugin.cs) with its coordinators: makes the game window
/// larger than the monitor for big screenshots, optionally keeping game and plugin windows in reach, limiting the frame rate while larger and
/// driving the ReShade add-on's fitted preview and depth pinning. It runs in and out of GPose, with its own hotkeys, so the toggle works with
/// every window closed. While WindowResize+ itself is loaded it doesn't start: two plugins would resize the one window and share the add-on.
/// The general frame rate cap (<see cref="FrameRateLimit"/>) is paced here too, and runs even then.
/// Unloading while larger puts the original size back over the following frames, which is why the plugin unloads asynchronously
/// (<see cref="DisposeAsync"/>).
/// </summary>
internal sealed class WindowSizer : IAsyncDisposable
{
    /// <summary>WindowResize+'s internal name, the plugin this feature replaces.</summary>
    public const string RetiredPlugin = "WindowResizePlus";

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly IFramework framework;
    private readonly IClientState clientState;
    private readonly IKeyState keyState;
    private readonly IAddonLifecycle addonLifecycle;
    private readonly IGameInteropProvider interop;
    private readonly IChatGui chat;
    private readonly IPluginLog log;
    private readonly Func<WindowSizeSettings> settings;
    private readonly Action save;

    private readonly object sessionGate = new();
    private readonly ScalingFrameLimit frameLimit = new();
    private readonly WaitableTimer pacerTimer = new();
    private readonly FramePacer framePacer;
    private readonly ReShadeLink link = new();
    private readonly ReShadeState linkState = new();
    private readonly DepthTarget depthTarget = new();
    private readonly PreviewHide previewHide = new();
    private readonly PreviewHudGeometry previewHud = new();
    private readonly TaskCompletionSource restoreFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private ResizeSessionCoordinator session = null!;
    private HudPreservationCoordinator hudPreservation = null!;
    private ImGuiWindowConstraintCoordinator imguiConstraints = null!;
    private PreviewMouseCoordinator previewMouse = null!;
    private DepthSelection? linkDepth;
    private bool previewAvailable;
    private bool started;
    private bool disposing;
    private bool cleanupComplete;
    private bool disableAfterRestore;
    private bool lastGposeState;
    private readonly HotkeyPress sizeHotkey = new();
    private readonly HotkeyPress hideHotkey = new();
    private readonly HotkeyPress rotationHotkey = new();
    private readonly HotkeyPress fpsHotkey = new();
    private int retiredCheck;

    /// <param name="settings">The settings as they are now: the configuration may replace the object.</param>
    public WindowSizer(IDalamudPluginInterface pluginInterface, IFramework framework, IClientState clientState, IKeyState keyState,
        IAddonLifecycle addonLifecycle, IGameInteropProvider interop, IChatGui chat, IPluginLog log, Func<WindowSizeSettings> settings, Action save)
    {
        this.pluginInterface = pluginInterface;
        this.framework = framework;
        this.clientState = clientState;
        this.keyState = keyState;
        this.addonLifecycle = addonLifecycle;
        this.interop = interop;
        this.chat = chat;
        this.log = log;
        this.settings = settings;
        this.save = save;
        framePacer = new FramePacer(Stopwatch.GetTimestamp, Stopwatch.Frequency, pacerTimer.Sleep, () => Thread.SpinWait(20));
        SizeHelper = new WindowSizeHelper(new WindowSearchHelper());
        Normalize();
        framework.Update += OnFrameworkUpdate;
    }

    public WindowSizeSettings Settings => settings();
    private WindowSizeSettings config => settings();
    public WindowSizeHelper SizeHelper { get; }

    /// <summary>The size to go back to: the game's own, followed until this feature resizes the window.</summary>
    public Size OriginalSize => started ? session.OriginalSize : SizeHelper.GetWindowSize();

    /// <summary>Whether WindowResize+ was loaded when last checked, which keeps this feature from starting.</summary>
    public bool RetiredPluginLoaded { get; private set; }

    /// <summary>Whether the feature runs (its hooks made); false while WindowResize+ is loaded or after a failed start.</summary>
    public bool Running => started && !disposing;

    /// <summary>Why the feature didn't start, or null.</summary>
    public string? StartError { get; private set; }

    public bool Disposing => disposing;

    /// <summary>Opens the Window size window, as WindowResize+'s GPose opening did; set by the plugin.</summary>
    public Action? OpenWindow { get; set; }

    public bool PlacementManaged => started && imguiConstraints.OwnsPlacement;
    public int ActiveFpsLimit => frameLimit.ActiveLimit;

    /// <summary>The cap the last tick was paced to (the lower of the general cap and the cap while larger), 0 when none.</summary>
    public int PacedFps { get; private set; }

    /// <summary>The ReShade add-on's link, for the setup's loaded check.</summary>
    public LinkState LinkState => link.State;
    public Game.IStillEffects? StillEffects => link.StillEffects;

    /// <summary>The fitted game image for overlays, only while the add-on confirms it drew this layout.</summary>
    public PreviewMouseTransform? Preview { get; private set; }

    private void Start()
    {
        try
        {
            previewMouse = new PreviewMouseCoordinator(sessionGate, interop, ReportSessionError, message => log.Information(message));
            hudPreservation = new HudPreservationCoordinator(sessionGate, addonLifecycle, interop,
                RestoreOriginalResolution, OnPreservationError, message => log.Warning(message));
            imguiConstraints = new ImGuiWindowConstraintCoordinator(sessionGate, OnPreservationError);
            session = new ResizeSessionCoordinator(SizeHelper, OriginalSize, ReportSessionError, hudPreservation, imguiConstraints);
            pluginInterface.UiBuilder.Draw += DrawUi;
            lastGposeState = clientState.IsGPosing;
            started = true;
        }
        catch (Exception error)
        {
            log.Error(error, "The window size feature did not start.");
            StartError = $"Window size did not start: {error.Message}";
            hudPreservation?.Dispose();
            previewMouse?.Dispose();
        }
    }

    /// <summary>Whether WindowResize+ is loaded (Dalamud's list; a failure to read it counts as not loaded).</summary>
    private bool RetiredLoaded()
    {
        try
        {
            return pluginInterface.InstalledPlugins.Any(plugin => plugin.IsLoaded && string.Equals(plugin.InternalName, RetiredPlugin, StringComparison.Ordinal));
        }
        catch (Exception error)
        {
            log.Debug($"Could not list installed plugins: {error.Message}");
            return false;
        }
    }

    private void DrawUi()
    {
        lock (sessionGate)
        {
            if (!started)
                return;
            imguiConstraints.Draw();
            previewMouse.ObserveImGui();
        }
    }

    private void OnFrameworkUpdate(IFramework frameworkService)
    {
        // Before the started check: the general cap's hotkey works without the rest of the feature.
        PollFpsHotkey();
        if (!started)
        {
            // Checked about twice a second: WindowResize+ may be unloaded while Instant Pose runs.
            if (!disposing && StartError == null && retiredCheck-- <= 0)
            {
                retiredCheck = 30;
                RetiredPluginLoaded = RetiredLoaded();
                if (!RetiredPluginLoaded)
                    Start();
            }
            // The general cap works without the rest of the feature.
            Pace(frameworkService, 0);
            return;
        }
        int fps;
        lock (sessionGate)
        {
            if (!disposing)
            {
                session.TakeOriginal();
                bool current = clientState.IsGPosing;
                if (current && !lastGposeState && config.OpenAutomaticallyInGPose)
                    OpenWindow?.Invoke();
                lastGposeState = current;

                var hotkey = ToggleKey();
                if (Pressed(sizeHotkey, hotkey, config.HotkeyEnabled))
                    ToggleResolution();

                var routed = PreviewHotkeys.Route(config.HotkeyEnabled, (int)hotkey,
                    config.PreviewHideHotkeyEnabled, config.PreviewHideHotkey,
                    config.PreviewRotationHotkeyEnabled, config.PreviewRotationHotkey);
                if (Pressed(hideHotkey, (VirtualKey)config.PreviewHideHotkey, config.ReShadeCompanionEnabled && routed.Hide))
                    previewHide.Press(previewAvailable);
                if (Pressed(rotationHotkey, (VirtualKey)config.PreviewRotationHotkey, config.ReShadeCompanionEnabled && routed.Rotate))
                {
                    config.VerticalPreview = !config.VerticalPreview;
                    save();
                }

                // Fallback for entry paths bypassing the HUD Layout agent's Show.
                if (hudPreservation.IsEditingHudLayout && session.HasBaseline)
                    session.Restore();
            }
            session.Update();
            hudPreservation.Update();
            if (!cleanupComplete)
            {
                ScreenGeometry? geometryNow = SizeHelper.TryGetGeometry(out var measured) ? measured : null;
                // Depth pinning is independent of the preview and of resizing.
                linkDepth = link.Connected && !disposing ? depthTarget.Read((DepthMode)config.CompanionDepthMode) : null;
                previewHide.Update(session.DesiredSize, OriginalSize, !session.IsBusy && !session.HasPendingRequest);
                var inputs = new ReShadeInputs(
                    config.ReShadeCompanionEnabled && !disposing, previewHide.Hidden, config.VerticalPreview,
                    session.IsBusy || session.HasPendingRequest, SizeHelper.IsResizePending,
                    session.State == ResizeSessionState.Failed, OriginalSize, session.DesiredSize,
                    geometryNow, linkDepth);
                var state = linkState.Create(inputs);
                link.Update(state);
                previewAvailable = link.Connected && ReShadeState.PreviewEligible(inputs);
                var now = (ulong)Environment.TickCount64;
                Preview = PreviewMouseTransform.Create(state, link.LastStatus, geometryNow, now);
                // The native HUD follows the fitted preview while it shows (window geometry otherwise).
                // A preview no longer requested (disabled, hidden, rotated, resize or restore starting)
                // returns it at once; the session only applies it while preservation is running.
                hudPreservation.SetPreviewGeometry(previewHud.Update(state, link.LastStatus,
                    geometryNow, now,
                    (state.Flags & (WrpFlags.Preview | WrpFlags.Rotated)) != WrpFlags.Preview));
                previewMouse.Update(state, link.LastStatus, geometryNow, link.Connected && config.ReShadeCompanionEnabled);
            }
            if (disableAfterRestore && !session.HasBaseline && !session.IsBusy && session.State != ResizeSessionState.Failed)
            {
                disableAfterRestore = false;
                config.PreserveHudInVisibleArea = false;
                save();
            }
            if (disposing && previewMouse.CanDispose && (session.AtOriginal || session.State == ResizeSessionState.Failed))
                FinishDispose();
            fps = cleanupComplete || frameworkService.IsFrameworkUnloading ? 0 : frameLimit.Update(
                config.LimitFpsWhileScaled, config.ScaledFpsLimit,
                session.IsBusy || session.HasPendingRequest, SizeHelper.IsResizePending,
                session.State == ResizeSessionState.Failed,
                SizeHelper.TryGetGeometry(out var geometry) ? geometry : null, OriginalSize);
        }
        // Dalamud dispatches Update before the game's native framework tick.
        // Pace here after arming any resize, before the game consumes it. Never
        // hold the session lock while waiting: Draw must remain free to run.
        Pace(frameworkService, fps);
    }

    /// <summary>
    /// Paces the tick to the lower of the general cap and the cap while larger (<paramref name="scaledFps"/>, which holds until the original size
    /// is back). The general cap stops as unloading begins, so it never slows putting the window back under the unload's timeouts.
    /// </summary>
    private void Pace(IFramework frameworkService, int scaledFps)
    {
        bool stopping = disposing || cleanupComplete || frameworkService.IsFrameworkUnloading;
        PacedFps = FrameRateLimit.Effective(stopping ? 0 : FrameRateLimit.Active(config.LimitFps, config.FpsLimit), scaledFps);
        framePacer.Pace(PacedFps);
    }

    /// <summary>
    /// The FPS hotkey switches the general cap on its press and says the new state in chat. It never fires on a key one of this feature's
    /// other hotkeys has (<see cref="PreviewHotkeys.FpsKeyFree"/>), nor while unloading.
    /// </summary>
    private void PollFpsHotkey()
    {
        if (!Pressed(fpsHotkey, (VirtualKey)config.FpsHotkey, !disposing && config.FpsHotkeyEnabled && FpsHotkeyFree()))
            return;
        config.LimitFps = !config.LimitFps;
        save();
        chat.Print(new XivChatEntry { Message = $"[Instant Pose] {FrameRateLimit.Describe(config.LimitFps, config.FpsLimit)}" });
    }

    /// <summary>
    /// Whether <paramref name="key"/> went down for its hotkey, once a tick for each of the four. Never while typing in chat or a plugin text
    /// field, where End and the other choosable keys edit text, nor with Ctrl, Alt or Shift held, which makes it another shortcut.
    /// </summary>
    private bool Pressed(HotkeyPress hotkey, VirtualKey key, bool enabled)
    {
        bool down = keyState.IsVirtualKeyValid(key) && keyState[key];
        bool physical = ShortcutKeys.Down(key);
        return hotkey.Update(down, physical, enabled && (down || physical) &&
            !ImGui.GetIO().WantTextInput && !ShortcutKeys.GameTyping() &&
            !ShortcutKeys.Down(VirtualKey.CONTROL) && !ShortcutKeys.Down(VirtualKey.MENU) && !ShortcutKeys.Down(VirtualKey.SHIFT));
    }

    /// <summary>Whether the FPS hotkey's key is its own (not the size toggle's, nor the preview's hide or turn key while those fire).</summary>
    public bool FpsHotkeyFree() => PreviewHotkeys.FpsKeyFree(config.FpsHotkey, config.HotkeyEnabled, (int)ToggleKey(),
        config.ReShadeCompanionEnabled, config.PreviewHideHotkeyEnabled, config.PreviewHideHotkey,
        config.PreviewRotationHotkeyEnabled, config.PreviewRotationHotkey);

    /// <summary>The ReShade add-on's status line, with the hide note while the preview is hidden.</summary>
    public string DescribeLink()
    {
        string text = ReShadeLink.Describe(link.State, link.LastStatus, (DepthMode)config.CompanionDepthMode, linkDepth?.FellBack == true);
        return previewHide.Hidden ? text + " " + PreviewHide.HiddenNote(KeyName(config.PreviewHideHotkey)) : text;
    }

    public async ValueTask DisposeAsync()
    {
        // Dalamud keeps the framework, lifecycle and interop services until the plugin's DisposeAsync completes,
        // so the original size is put back over the next frames before they go.
        try
        {
            await framework.RunOnFrameworkThread(BeginDispose).WaitAsync(TimeSpan.FromSeconds(12)).ConfigureAwait(false);
            await restoreFinished.Task.WaitAsync(TimeSpan.FromSeconds(12)).ConfigureAwait(false);
            if (started && !framework.IsFrameworkUnloading)
                await imguiConstraints.Disposal.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            log.Error("Timed out unloading while the game was not completing frames. Original UI restoration could not be confirmed.");
            // The rooted context callback can always remove itself on the next frame, even if the framework has stopped or shutdown has begun.
            if (started)
                imguiConstraints.Dispose();
            await framework.RunOnFrameworkThread(FinishDispose).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
    }

    private void BeginDispose()
    {
        lock (sessionGate)
        {
            if (disposing)
                return;
            disposing = true;
            if (!started || framework.IsFrameworkUnloading)
            {
                FinishDispose();
                return;
            }
            previewMouse.Suspend();
            // Keep frame callbacks alive until asynchronous restoration acknowledges.
            session.RestoreOurs();
            session.Update();
            if (session.AtOriginal && previewMouse.CanDispose)
                FinishDispose();
        }
    }

    private void FinishDispose()
    {
        if (cleanupComplete)
            return;
        cleanupComplete = true;
        frameLimit.Stop();
        // Pace no longer waits from here (it falls back to Thread.Sleep if it did).
        pacerTimer.Dispose();
        link.Dispose();
        framework.Update -= OnFrameworkUpdate;
        if (started)
        {
            previewMouse.Dispose();
            if (session.State == ResizeSessionState.Failed && !session.AtOriginal)
                log.Error("Unloading after restoration failed. The game may require its original resolution to be restored manually.");
            pluginInterface.UiBuilder.Draw -= DrawUi;
            imguiConstraints.Dispose();
            hudPreservation.Dispose();
        }
        restoreFinished.TrySetResult();
    }

    private void OnPreservationError(string message)
    {
        lock (sessionGate)
        {
            if (session != null)
                session.Fail(message);
            else
                ReportSessionError(message);
        }
    }

    private void ReportSessionError(string message)
    {
        log.Error(message);
        if (!disposing)
            chat.Print(new XivChatEntry { Message = $"[Instant Pose] {message}" });
    }

    /// <summary>The undocumented diagnostics of WindowResize+'s <c>/wresize debug-mouse</c> and <c>debug-hud</c>, as <c>/ipose size debug-…</c>; both write to the Dalamud log.</summary>
    public string Debug(string what, string? argument)
    {
        if (!started)
            return "Window size isn't running.";
        switch (what)
        {
            case "debug-mouse":
                lock (sessionGate)
                {
                    previewMouse.DebugLog = argument != null ? argument.Equals("on", StringComparison.OrdinalIgnoreCase) : !previewMouse.DebugLog;
                    return $"Preview mouse debug log {(previewMouse.DebugLog ? "on" : "off")} ([PreviewMouse] in the Dalamud log).";
                }
            case "debug-hud":
                foreach (var line in hudPreservation.DebugDump())
                    log.Information($"[HudPreservation] {line}");
                return "HUD preservation candidates written to the Dalamud log ([HudPreservation]).";
            default:
                return $"Unknown command: {what}";
        }
    }

    private void Normalize()
    {
        bool changed = false;
        if (config.TargetWidth <= 0 || config.TargetHeight <= 0)
        {
            config.TargetWidth = 3840;
            config.TargetHeight = 2160;
            changed = true;
        }
        var target = config.TargetSize();
        if (target != new Size(config.TargetWidth, config.TargetHeight))
        {
            config.TargetWidth = target.Width;
            config.TargetHeight = target.Height;
            changed = true;
        }
        changed |= NormalizeKey(config.ToggleHotkey, VirtualKey.F10, key => config.ToggleHotkey = key);
        changed |= NormalizeKey(config.PreviewRotationHotkey, VirtualKey.F9, key => config.PreviewRotationHotkey = key);
        changed |= NormalizeKey(config.PreviewHideHotkey, VirtualKey.F11, key => config.PreviewHideHotkey = key);
        changed |= NormalizeKey(config.FpsHotkey, VirtualKey.END, key => config.FpsHotkey = key);
        if (config.CompanionDepthMode is < 0 or > 2)
        {
            config.CompanionDepthMode = 2;
            changed = true;
        }
        int fps = ScalingFrameLimit.Normalize(config.ScaledFpsLimit);
        if (fps != config.ScaledFpsLimit)
        {
            config.ScaledFpsLimit = fps;
            changed = true;
        }
        int generalFps = FrameRateLimit.Normalize(config.FpsLimit);
        if (generalFps != config.FpsLimit)
        {
            config.FpsLimit = generalFps;
            changed = true;
        }
        if (changed)
            save();
    }

    private bool NormalizeKey(int key, VirtualKey fallback, Action<int> set)
    {
        if (keyState.IsVirtualKeyValid((VirtualKey)key))
            return false;
        set((int)fallback);
        return true;
    }

    private VirtualKey ToggleKey()
    {
        var hotkey = (VirtualKey)config.ToggleHotkey;
        return keyState.IsVirtualKeyValid(hotkey) ? hotkey : VirtualKey.F10;
    }

    /// <summary>A hotkey's name as the Window size window lists it.</summary>
    public static string KeyName(int key) => ((VirtualKey)key) switch
    {
        VirtualKey.PRIOR => "Page Up",
        VirtualKey.NEXT => "Page Down",
        VirtualKey.INSERT => "Insert",
        VirtualKey.HOME => "Home",
        VirtualKey.END => "End",
        var other => other.ToString(),
    };

    /// <summary>
    /// Asks for the target size, or the original back when the target is what's wanted now. Refused while HUD Layout is open, while the
    /// feature isn't running, and while preservation is being switched off.
    /// </summary>
    public void ToggleResolution()
    {
        if (!Running)
            return;
        lock (sessionGate)
        {
            if (session.DesiredSize == config.TargetSize())
                session.Restore();
            else
                SetTargetResolution();
        }
    }

    private void SetTargetResolution()
    {
        lock (sessionGate)
        {
            if (disableAfterRestore)
                return;
            if (hudPreservation.IsEditingHudLayout || hudPreservation.HudLayoutRequested)
            {
                chat.Print(new XivChatEntry { Message = "[Instant Pose] Close HUD Layout before changing the window size." });
                return;
            }
            var target = config.TargetSize();
            frameLimit.Request(target, OriginalSize);
            session.Request(target, config.PreserveHudInVisibleArea);
        }
    }

    private void RestoreOriginalResolution()
    {
        lock (sessionGate)
            session.Restore();
    }

    /// <summary>
    /// Turns keeping windows in reach on or off. Off while larger puts the original size back first and switches the setting off once that is
    /// confirmed; on while larger asks for the target again so the windows are captured.
    /// </summary>
    public void SetPreserveHud(bool enabled)
    {
        if (!Running)
            return;
        lock (sessionGate)
        {
            if (!enabled)
            {
                disableAfterRestore = true;
                session.Restore();
                return;
            }
            disableAfterRestore = false;
            config.PreserveHudInVisibleArea = true;
            save();
            if (SizeHelper.GetWindowSize() != OriginalSize)
                SetTargetResolution();
        }
    }
}
