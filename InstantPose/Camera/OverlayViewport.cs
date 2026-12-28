using System.Numerics;
using InstantPose.Resize;

namespace InstantPose.Camera;

/// <summary>
/// Where the game image actually appears in ImGui. ReShade fits the frame before the posing overlay draws,
/// so the dots, ImGuizmo's rectangle and the picking rays all need the same confirmed preview.
/// </summary>
internal readonly struct OverlayViewport(Vector2 origin, Vector2 size, PreviewMouseTransform? preview)
{
    public Vector2 Pos { get; } = preview is { } p ? origin + p.Origin * (size / p.RenderSize) : origin;
    public Vector2 Size { get; } = preview is { } p ? p.Size * (size / p.RenderSize) : size;

    // The preview shader samples (v, 1-u) when rotated. Turn clip space clockwise after the game camera's
    // own roll, keeping Z and W intact for perspective and orthographic cameras alike.
    public Matrix4x4 Projection(Matrix4x4 projection) =>
        preview is { Rotated: true } ? projection * Matrix4x4.CreateRotationZ(-MathF.PI / 2) : projection;

    public bool Contains(Vector2 mouse) =>
        mouse.X >= Pos.X && mouse.Y >= Pos.Y && mouse.X < Pos.X + Size.X && mouse.Y < Pos.Y + Size.Y;

    /// <summary>Undo the preview for Dalamud's ScreenToWorld, which still sees the full game frame.</summary>
    public Vector2? GamePoint(Vector2 mouse)
    {
        if (preview is not { } p)
            return mouse;
        if (!Contains(mouse))
            return null;
        var client = (mouse - origin) / size * p.RenderSize * p.ClientPerRender;
        return origin + p.Map(client) / p.RenderSize * size;
    }
}
