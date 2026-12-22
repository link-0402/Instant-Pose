using System;
using System.Drawing;
using System.Numerics;

namespace InstantPose.Resize;

internal readonly record struct ReShadeInputs(bool PreviewEnabled, bool PreviewHidden, bool Rotated,
    bool Busy, bool Pending, bool Failed, Size Original, Size Desired, ScreenGeometry? Geometry, DepthSelection? Depth);

// Builds the state published to the companion add-on each frame.
internal sealed class ReShadeState
{
    // What the sequence tracks: only what the drawn preview, and so mouse mapping, depends on.
    // The add-on reads the depth fields every frame without it, and a dynamic render scale
    // must not interrupt mapping each time the scene size changes.
    private readonly record struct PreviewKey(uint Flags, uint RenderWidth, uint RenderHeight,
        float VisibleX, float VisibleY, float VisibleWidth, float VisibleHeight);

    private PreviewKey _previous;
    private ulong _sequence;

    // Whether the preview would be shown if it were not hidden with the hide key.
    public static bool PreviewEligible(in ReShadeInputs inputs)
        => inputs.PreviewEnabled && !inputs.Busy && !inputs.Pending && !inputs.Failed &&
            inputs.Geometry is { } g && g.Matches(inputs.Desired) && g.RenderSize != inputs.Original &&
            g.VisibleDesktop.Width > 0 && g.VisibleDesktop.Height > 0;

    public WrpState Create(in ReShadeInputs inputs)
    {
        var value = new WrpState { Size = 64 };
        if (inputs.Rotated) value.Flags |= WrpFlags.Rotated;
        if (PreviewEligible(inputs) && !inputs.PreviewHidden) value.Flags |= WrpFlags.Preview;
        if (inputs.Geometry is { } geo)
        {
            value.RenderWidth = (uint)geo.RenderSize.Width;
            value.RenderHeight = (uint)geo.RenderSize.Height;
            var area = geo.VisibleDesktop;
            var origin = geo.DesktopToRender(new Vector2(area.Left, area.Top));
            var end = geo.DesktopToRender(new Vector2(area.Right, area.Bottom));
            value.VisibleX = origin.X; value.VisibleY = origin.Y;
            value.VisibleWidth = end.X - origin.X; value.VisibleHeight = end.Y - origin.Y;
        }
        if (inputs.Depth is { } depth)
        {
            value.Flags |= WrpFlags.Depth;
            value.DepthResource = depth.Resource;
            value.DepthWidth = depth.Width; value.DepthHeight = depth.Height;
            value.SceneWidth = depth.SceneWidth; value.SceneHeight = depth.SceneHeight;
        }
        var key = new PreviewKey(value.Flags & (WrpFlags.Preview | WrpFlags.Rotated), value.RenderWidth, value.RenderHeight,
            value.VisibleX, value.VisibleY, value.VisibleWidth, value.VisibleHeight);
        if (_sequence == 0 || key != _previous) ++_sequence;
        _previous = key;
        value.Sequence = _sequence;
        return value;
    }
}

// While the unrotated preview is confirmed on screen, native HUD preservation lays the HUD
// out for the fitted preview rather than the cropped window, so it keeps its usual physical
// size. Hysteresis keeps one dropped frame (a screenshot, an effect reload) from moving it.
internal sealed class PreviewHudGeometry
{
    public const int EnterTicks = 10, LeaveTicks = 30;
    private int _confirmedTicks, _missedTicks;

    public ScreenGeometry? Current { get; private set; }

    // Once per framework tick. leaveNow: the preview is disabled, hidden or rotated, or a resize
    // or restore started. Returns the geometry for HUD preservation, or null for the window's.
    public ScreenGeometry? Update(in WrpState request, in WrpStatus status, ScreenGeometry? window, ulong now, bool leaveNow)
    {
        if (leaveNow || window is not { } geometry)
        {
            Leave();
            return null;
        }
        // Exactly when mouse mapping is valid, and only for the axis-aligned, unrotated preview.
        if (PreviewMouseTransform.Create(request, status, geometry, now) is { Rotated: false })
        {
            _missedTicks = 0;
            if (_confirmedTicks < EnterTicks) _confirmedTicks++;
            if (_confirmedTicks >= EnterTicks) Current = Create(geometry, status);
        }
        else
        {
            _confirmedTicks = 0;
            if (Current.HasValue && ++_missedTicks >= LeaveTicks) Leave();
        }
        return Current;
    }

    // The window geometry narrowed to the fitted preview: same render size and monitor, the
    // client area becomes the preview's desktop rectangle, so ClientPerRender is the preview scale.
    public static ScreenGeometry Create(ScreenGeometry window, in WrpStatus status)
    {
        var perRender = window.ClientPerRender;
        var origin = window.ClientOrigin + new Vector2(status.PreviewX, status.PreviewY) * perRender;
        var size = new Vector2(status.PreviewWidth, status.PreviewHeight) * perRender;
        return window with { ClientOrigin = origin, ClientSize = new Size((int)MathF.Round(size.X), (int)MathF.Round(size.Y)) };
    }

    private void Leave()
    {
        Current = null;
        _confirmedTicks = _missedTicks = 0;
    }
}

// The hide key hides the preview for the current scaled session only.
internal sealed class PreviewHide
{
    private Size? _desired;

    public bool Hidden { get; private set; }

    public static string HiddenNote(string keyName) => $"Preview hidden ({keyName}).";

    // A preview is available while it is shown, or would be but for this key; otherwise the key does nothing.
    public void Press(bool previewAvailable)
    {
        if (previewAvailable) Hidden = !Hidden;
    }

    // Once per frame with the session's requested size: a new resize or a completed restore shows the preview again.
    public void Update(Size desired, Size original, bool idle)
    {
        bool newResize = _desired is { } previous && desired != previous && desired != original;
        bool restored = desired == original && idle;
        if (newResize || restored) Hidden = false;
        _desired = desired;
    }
}

// One hotkey's presses: one for each time its key goes down, and none for a key that went down while the hotkey wasn't
// free to fire (typing, a modifier held), however long it stays down after that.
internal sealed class HotkeyPress
{
    private bool _held;

    // Once per frame. down: the game's key state has the key; physical: the keyboard has. The game's state misses a key
    // held in a plugin text field, and has it again at a key repeat once the field is left.
    public bool Update(bool down, bool physical, bool free)
    {
        bool pressed = down && !_held && free;
        _held = down || physical && (_held || !free);
        return pressed;
    }
}

internal static class PreviewHotkeys
{
    // Shared keys go to the resize hotkey first, then hide, then rotation.
    public static (bool Hide, bool Rotate) Route(bool resizeEnabled, int resizeKey, bool hideEnabled, int hideKey,
        bool rotateEnabled, int rotateKey)
    {
        bool hide = hideEnabled && !(resizeEnabled && hideKey == resizeKey);
        bool rotate = rotateEnabled && !(resizeEnabled && rotateKey == resizeKey) && !(hide && rotateKey == hideKey);
        return (hide, rotate);
    }

    // The FPS hotkey comes last: it doesn't fire on the resize key, nor on a
    // hide or rotation key that fires (those only with the preview on).
    public static bool FpsKeyFree(int fpsKey, bool resizeEnabled, int resizeKey, bool previewEnabled, bool hideEnabled, int hideKey,
        bool rotateEnabled, int rotateKey)
    {
        var routed = Route(resizeEnabled, resizeKey, hideEnabled, hideKey, rotateEnabled, rotateKey);
        return !(resizeEnabled && fpsKey == resizeKey)
            && !(previewEnabled && routed.Hide && fpsKey == hideKey)
            && !(previewEnabled && routed.Rotate && fpsKey == rotateKey);
    }
}
