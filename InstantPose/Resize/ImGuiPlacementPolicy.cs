using System.Numerics;

namespace InstantPose.Resize;

// Renderer-independent policy used by the native ImGui adapter and regression
// tests. NoMove inhibits dragging, not participation in coordinate conversion.
internal sealed class ImGuiPlacementPolicy(TemporaryWindowPlacement placement)
{
    public TemporaryWindowPlacement Placement { get; } = placement;
    public Vector2 LastAppliedPosition { get; private set; }
    public bool OwnerForcesPosition { get; private set; }
    private int _ownerOverrideFrames;
    private bool _appliedThisFrame;

    public Vector2 BeforeDraw(ScreenGeometry geometry, Vector2 observedPosition, Vector2 observedSize,
        bool sameCoordinates, bool dragging, bool noMove, float scale)
    {
        if (sameCoordinates && dragging && !noMove) Placement.Position = observedPosition;
        if (sameCoordinates) Placement.Size = observedSize;
        Placement.Position = WindowReachability.Clamp(Placement.Position, Placement.Size, geometry.VisibleDesktop, scale);
        LastAppliedPosition = Placement.Position;
        _appliedThisFrame = true;
        return LastAppliedPosition;
    }

    public void AfterDraw(Vector2 position, bool dragging)
    {
        if (!_appliedThisFrame) return;
        _appliedThisFrame = false;
        if (dragging) return;
        _ownerOverrideFrames = Vector2.DistanceSquared(position, LastAppliedPosition) > 1f ? _ownerOverrideFrames + 1 : 0;
        OwnerForcesPosition |= _ownerOverrideFrames >= 2;
    }
}
