using InstantPose.Resize;
using System.Numerics;
using static InstantPose.Tests.Resize.GeometryTests;

namespace InstantPose.Tests.Resize;

public class ImGuiPolicyTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LockedChatWindowsStillTranslateWithTheCanvas(bool noMove)
    {
        var policy = Create();
        var desktop = policy.BeforeDraw(Geometry(Target), new Vector2(-100, -200), new Vector2(500, 300),
            false, true, noMove, 1);
        Assert.Equal(new Vector2(100, 200), desktop);
        Assert.Equal(new Vector2(300, 560), Geometry(Target).DesktopToRender(desktop));
        policy.AfterDraw(desktop, false);
        Assert.False(policy.OwnerForcesPosition);
    }

    [Fact]
    public void RealDragPersistsUntilRestoreButAutomaticRepositionDoesNot()
    {
        var policy = Create();
        var geometry = Geometry(Target);
        Assert.Equal(new Vector2(600, 500), policy.BeforeDraw(geometry, new Vector2(600, 500), new Vector2(700, 400), true, true, false, 1));
        Assert.Equal(new Vector2(600, 500), policy.BeforeDraw(geometry, new Vector2(900, 800), new Vector2(700, 400), true, false, false, 1));
        Assert.Equal(new Vector2(100, 200), policy.Placement.RestorePosition(Geometry(Original)));
        Assert.Equal(new Vector2(500, 300), policy.Placement.RestoreSize);
    }

    [Fact]
    public void MovementLockIsRespectedDuringAnApparentDrag()
    {
        var policy = Create();
        Assert.Equal(new Vector2(100, 200), policy.BeforeDraw(Geometry(Target), new Vector2(600, 500),
            new Vector2(500, 300), true, true, true, 1));
    }

    [Fact]
    public void RepeatedOwnerPositionOverridesOptOutWithoutAFeedbackLoop()
    {
        var policy = Create();
        for (int i = 0; i < 2; i++)
        {
            policy.BeforeDraw(Geometry(Target), new Vector2(1200), new Vector2(500, 300), true, false, false, 1);
            policy.AfterDraw(new Vector2(1200), false);
        }
        Assert.True(policy.OwnerForcesPosition);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FrameBoundaryPlacementDoesNotDependOnPluginDrawOrder(bool chatDrawsFirst)
    {
        var chat = Create();
        var other = new ImGuiPlacementPolicy(new TemporaryWindowPlacement(new Vector2(700, 700), new Vector2(300, 200), true));
        var geometry = Geometry(Target);
        var windows = new[] { chat, other };
        // The same BeforeDraw policy used by the NewFramePost callback runs for
        // all windows before any plugin builds geometry or reads its position.
        var applied = windows.ToDictionary(w => w, w => w.BeforeDraw(geometry, Vector2.Zero, w.Placement.Size, false, false, true, 1));
        var order = chatDrawsFirst ? windows : windows.Reverse();
        foreach (var window in order)
        {
            Assert.Equal(window.Placement.OriginalPosition, applied[window]);
            window.AfterDraw(applied[window], false);
        }
        Assert.All(windows, w => Assert.False(w.OwnerForcesPosition));
    }

    [Fact]
    public void HiddenWindowSnapshotCanRestoreWithoutAnyDrawObservations()
    {
        var hidden = Create();
        hidden.Placement.Position = new Vector2(3000, 1000);
        hidden.Placement.Size = new Vector2(800, 700);
        Assert.Equal(new Vector2(100, 200), hidden.Placement.RestorePosition(Geometry(Original)));
        Assert.Equal(new Vector2(500, 300), hidden.Placement.RestoreSize);
    }

    private static ImGuiPlacementPolicy Create() => new(new TemporaryWindowPlacement(new Vector2(100, 200), new Vector2(500, 300), true));
}
