using InstantPose.Resize;
using System.Drawing;
using System.Numerics;

namespace InstantPose.Tests.Resize;

public class GeometryTests
{
    internal static readonly Size Original = new(3440, 1440);
    internal static readonly Size Target = new(3840, 2160);
    internal static ScreenGeometry Geometry(Size size, int monitorX = 0, int monitorY = 0)
        => new(size, new Vector2(monitorX + (Original.Width - size.Width) / 2f,
            monitorY + (Original.Height - size.Height) / 2f), size,
            new Rectangle(monitorX, monitorY, Original.Width, Original.Height));

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-3440, -400)]
    [InlineData(1920, 300)]
    public void UltrawideTo4KPreservesPhysicalPosition(int monitorX, int monitorY)
    {
        var original = Geometry(Original, monitorX, monitorY);
        var target = Geometry(Target, monitorX, monitorY);
        var point = new Vector2(3180, 15);
        var desktop = original.RenderToDesktop(point);
        Assert.Equal(point + new Vector2(200, 360), target.DesktopToRender(desktop));
        Assert.Equal(desktop, target.RenderToDesktop(target.DesktopToRender(desktop)));
        Assert.Equal(point, original.DesktopToRender(desktop));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImGuiViewportOriginIsNotAddedTwice(bool platformViewports)
    {
        var geometry = Geometry(Target, -3440, -100);
        var origin = platformViewports ? geometry.ClientOrigin : Vector2.Zero;
        var viewportSize = new Vector2(Target.Width, Target.Height);
        var desktop = new Vector2(-1000, 250);
        var imgui = geometry.DesktopToImGui(desktop, origin, viewportSize);
        Assert.Equal(desktop, geometry.ImGuiToDesktop(imgui, origin, viewportSize));
        Assert.Equal(platformViewports ? desktop : geometry.DesktopToRender(desktop), imgui);
    }

    [Fact]
    public void ViewportUnitsCanDifferFromClientPixels()
    {
        var geometry = Geometry(Target);
        var viewportSize = new Vector2(1920, 1080);
        var point = new Vector2(350, 260);
        Assert.Equal(point, geometry.ImGuiToDesktop(geometry.DesktopToImGui(point, new Vector2(-100, -100), viewportSize),
            new Vector2(-100, -100), viewportSize));
    }

    [Fact]
    public void PartialOverflowDoesNotSnapWholeWindowInside()
    {
        var visible = new RectangleF(0, 0, 3440, 1440);
        Assert.Equal(new Vector2(-200, 100), WindowReachability.Clamp(new Vector2(-200, 100), new Vector2(500, 300), visible));
        Assert.Equal(new Vector2(-452, 0), WindowReachability.Clamp(new Vector2(-1000, -200), new Vector2(500, 300), visible));
        Assert.Equal(new Vector2(3392, 1416), WindowReachability.Clamp(new Vector2(5000, 2000), new Vector2(500, 300), visible));
    }

    [Fact]
    public void OversizedWindowKeepsTopGripInsteadOfBeingCenteredOffscreen()
    {
        Assert.Equal(new Vector2(100, 0), WindowReachability.Clamp(new Vector2(100, -500), new Vector2(5000, 3000),
            new RectangleF(0, 0, 3440, 1440)));
    }

    [Fact]
    public void GripScalesAndFitsTinyVisibleAreas()
    {
        Assert.Equal(new Vector2(3344, 1392), WindowReachability.Clamp(new Vector2(9000), new Vector2(500),
            new RectangleF(0, 0, 3440, 1440), 2));
        Assert.Equal(Vector2.Zero, WindowReachability.Clamp(new Vector2(9000), new Vector2(10), new RectangleF(0, 0, 5, 5)));
    }

    [Fact]
    public void ContainKeepsHudWhollyInsideThePreviewNearestItsUsualPosition()
    {
        var preview = new RectangleF(440, 0, 2560, 1440);
        Assert.Equal(new Vector2(440, 20), WindowReachability.Contain(new Vector2(20, 20), new Vector2(300, 200), preview));
        Assert.Equal(new Vector2(2700, 1240), WindowReachability.Contain(new Vector2(3200, 1300), new Vector2(300, 200), preview));
        Assert.Equal(new Vector2(1000, 500), WindowReachability.Contain(new Vector2(1000, 500), new Vector2(300, 200), preview));
        // Larger than the preview: aligned to its top-left rather than pushed outside.
        Assert.Equal(new Vector2(440, 0), WindowReachability.Contain(new Vector2(3000, 900), new Vector2(3000, 2000), preview));
    }

    [Fact]
    public void BaselineSurvivesTemporaryMovesAndResizes()
    {
        var placement = new TemporaryWindowPlacement(new Vector2(100, 200), new Vector2(500, 300), true)
        { Position = new Vector2(1000, 800), Size = new Vector2(900, 600) };
        Assert.Equal(new Vector2(100, 200), placement.RestorePosition(Geometry(Original)));
        Assert.Equal(new Vector2(500, 300), placement.RestoreSize);
    }

    [Fact]
    public void NewlyOpenedWindowRemainsReachableOnRestore()
    {
        var placement = new TemporaryWindowPlacement(new Vector2(4000, 1900), new Vector2(500, 300), false);
        Assert.Equal(new Vector2(3392, 1416), placement.RestorePosition(Geometry(Original)));
    }

    [Fact]
    public void RecycledAddonIdOrAddressCannotMatchDifferentLifetime()
    {
        var identity = new NativeAddonIdentity(14, (nint)12345, "_DTR", 2);
        Assert.True(identity.Matches(14, (nint)12345, "_DTR", 2));
        Assert.False(identity.Matches(14, (nint)12345, "_DTR", 3));
        Assert.False(identity.Matches(14, (nint)12345, "GPose", 2));
        Assert.False(identity.Matches(14, (nint)12346, "_DTR", 2));
        Assert.False(identity.Matches(15, (nint)12345, "_DTR", 2));
    }

    [Fact]
    public void NativeScaleIsClosedFormFromRecordedValuesAndIdempotent()
    {
        // Recorded once: raw 1.2 measured at ClientPerRender 1. Live, a window's GetScale() stayed 1.0
        // whatever its raw scale, so a target derived from the current scale grew 1.5x every frame.
        const float recorded = 1.2f, measured = 1f, preview = 2f / 3;
        float applied = 0;
        for (int i = 0; i < 100; i++) applied = UiScaleMapping.RawScaleForGeometry(recorded, measured, preview)!.Value;
        Assert.Equal(1.8f, applied, 5);
        Assert.Equal(1.2f, UiScaleMapping.RawScaleForGeometry(recorded, measured, 1f)!.Value, 5);
        Assert.Equal(2f, UiScaleMapping.RawScaleForGeometry(1f, 1f, 0.5f)!.Value, 5);
    }

    [Theory]
    [InlineData(5760, 3240, true)] // BossModReborn's BMR_Overlay_Back, already scaled 1.5x
    [InlineData(3840, 100, true)]
    [InlineData(100, 2160, true)]
    [InlineData(3839, 2159, false)]
    public void ElementsCoveringTheRenderAreNeverScaledOrMoved(float width, float height, bool covers)
        => Assert.Equal(covers, HudElementRules.CoversRender(width, height, new Size(3840, 2160)));

    [Theory]
    [InlineData(float.NaN, false)]
    [InlineData(float.PositiveInfinity, false)]
    [InlineData(float.NegativeInfinity, false)]
    [InlineData(1f, true)]
    public void ElementsWithANonFiniteEffectiveScaleAreSkipped(float getScale, bool usable)
        => Assert.Equal(usable, HudElementRules.ScaleUsable(getScale));

    [Theory]
    [InlineData(float.PositiveInfinity, 1f, 1f)]
    [InlineData(float.NaN, 1f, 1f)]
    [InlineData(1.2f, 1f, 0f)]
    [InlineData(1.2f, float.NaN, 1f)]
    [InlineData(1.2f, 1f, float.PositiveInfinity)]
    [InlineData(3f, 1f, 0.5f)] // 6x: beyond 4
    [InlineData(0.2f, 1f, 1f)] // below 0.25
    public void NonFiniteOrExtremeScaleTargetsAreNeverWritten(float recorded, float measured, float clientPerRender)
        => Assert.Null(UiScaleMapping.RawScaleForGeometry(recorded, measured, clientPerRender));
}
