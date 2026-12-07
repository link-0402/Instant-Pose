using System;
using System.Drawing;
using System.Numerics;

namespace InstantPose.Resize;

// Desktop coordinates are the session's canonical coordinates. Render pixels and
// ImGui coordinates are deliberately converted at the respective UI boundaries.
public readonly record struct ScreenGeometry(Size RenderSize, Vector2 ClientOrigin, Size ClientSize, Rectangle Monitor)
{
    public Vector2 ClientPerRender => new(ClientSize.Width / (float)RenderSize.Width, ClientSize.Height / (float)RenderSize.Height);
    public Vector2 RenderToDesktop(Vector2 point) => ClientOrigin + point * ClientPerRender;
    public Vector2 DesktopToRender(Vector2 point) => (point - ClientOrigin) / ClientPerRender;
    public Vector2 ImGuiToDesktop(Vector2 point, Vector2 viewportOrigin, Vector2 viewportSize)
        => ClientOrigin + (point - viewportOrigin) * new Vector2(ClientSize.Width, ClientSize.Height) / viewportSize;
    public Vector2 DesktopToImGui(Vector2 point, Vector2 viewportOrigin, Vector2 viewportSize)
        => viewportOrigin + (point - ClientOrigin) * viewportSize / new Vector2(ClientSize.Width, ClientSize.Height);
    public RectangleF VisibleDesktop => RectangleF.Intersect(
        new RectangleF(ClientOrigin.X, ClientOrigin.Y, ClientSize.Width, ClientSize.Height), Monitor);

    public bool Matches(Size requested) => RenderSize == requested && ClientSize == requested;
}

internal static class WindowReachability
{
    // Keep a usable part of the top drag strip visible, rather than centering an
    // oversized window or forcing all four of its edges inside the display.
    public static Vector2 Clamp(Vector2 position, Vector2 size, RectangleF visible, float scale = 1f)
    {
        float gripWidth = Math.Min(Math.Min(Math.Max(1f, size.X), 48f * scale), visible.Width);
        float gripHeight = Math.Min(Math.Min(Math.Max(1f, size.Y), 24f * scale), visible.Height);
        return new Vector2(
            Math.Clamp(position.X, visible.Left - Math.Max(0, size.X - gripWidth), visible.Right - gripWidth),
            Math.Clamp(position.Y, visible.Top, visible.Bottom - gripHeight));
    }

    // Moves an element the least distance that keeps it wholly inside the area (top-left
    // aligned if it is larger). Used for the HUD inside the companion preview, where
    // anything outside the fitted rectangle is not drawn at all.
    public static Vector2 Contain(Vector2 position, Vector2 size, RectangleF area) => new(
        Math.Clamp(position.X, area.Left, Math.Max(area.Left, area.Right - size.X)),
        Math.Clamp(position.Y, area.Top, Math.Max(area.Top, area.Bottom - size.Y)));
}

internal static class HudElementRules
{
    // Full-screen overlays (other plugins' too, whatever their collision node) are never scaled or
    // moved: scaling one makes it cover more than the frame. Decided on the size recorded at the
    // measuring geometry.
    public static bool CoversRender(float scaledWidth, float scaledHeight, Size render)
        => scaledWidth >= render.Width || scaledHeight >= render.Height;

    // A non-finite effective scale means the element's own scaling is broken; leave it alone.
    public static bool ScaleUsable(float effectiveScale) => float.IsFinite(effectiveScale);
}

internal static class UiScaleMapping
{
    public const float MinRawScale = 0.25f, MaxRawScale = 4f;

    // The raw scale that keeps an element at the physical size it had when it was measured:
    // the raw scale recorded then, times the measuring geometry's ClientPerRender over the
    // current one. Closed form from values recorded once, never from the addon's current
    // Scale or GetScale(): GetScale() doesn't follow the raw scale for every window, and
    // feeding it back multiplied the scale every frame. Null when the result is non-finite or
    // outside [0.25, 4]; such a target must not be written.
    public static float? RawScaleForGeometry(float recordedRawScale, float measuredClientPerRender, float clientPerRender)
    {
        float target = recordedRawScale * (measuredClientPerRender / clientPerRender);
        return float.IsFinite(target) && target >= MinRawScale && target <= MaxRawScale ? target : null;
    }
}
