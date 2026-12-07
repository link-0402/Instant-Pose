using System.Numerics;

namespace InstantPose.Resize;

// Physical desktop pixels; temporary movement cannot overwrite the baseline.
internal sealed class TemporaryWindowPlacement
{
    public TemporaryWindowPlacement(Vector2 position, Vector2 size, bool existedBeforeResize)
    {
        OriginalPosition = Position = position;
        OriginalSize = Size = size;
        ExistedBeforeResize = existedBeforeResize;
    }

    public Vector2 OriginalPosition { get; }
    public Vector2 OriginalSize { get; }
    public bool ExistedBeforeResize { get; }
    public Vector2 Position { get; set; }
    public Vector2 Size { get; set; }

    public Vector2 RestorePosition(ScreenGeometry geometry, float scale = 1f)
        => ExistedBeforeResize ? OriginalPosition : WindowReachability.Clamp(Position, Size, geometry.VisibleDesktop, scale);
    public Vector2 RestoreSize => ExistedBeforeResize ? OriginalSize : Size;
}
