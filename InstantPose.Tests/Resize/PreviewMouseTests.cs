using InstantPose.Camera;
using InstantPose.Posing.Contact;
using InstantPose.Resize;
using System.Drawing;
using System.Numerics;

namespace InstantPose.Tests.Resize;

public class PreviewMouseTests
{
    private static readonly ScreenGeometry Geometry = new(new(3840, 2160), new(-200, -360), new(3840, 2160), new(0, 0, 3440, 1440));
    private static readonly WrpState Request = new ReShadeState().Create(new ReShadeInputs(true, false, false,
        false, false, false, new(3440, 1440), new(3840, 2160), Geometry, null));
    private static readonly WrpStatus Status = new()
    {
        Size = 64, Flags = WrpFlags.ShaderReady | WrpFlags.PreviewDrawn, Tick = 1000, Sequence = Request.Sequence,
        Width = 3840, Height = 2160, PreviewX = 640, PreviewY = 360, PreviewWidth = 2560, PreviewHeight = 1440,
    };
    private static PreviewMouseTransform Mapping => PreviewMouseTransform.Create(Request, Status, Geometry, 1000)!.Value;
    private static PreviewMouseResult Step(PreviewMousePolicy policy, PreviewMouseTransform? mapping,
        Vector2 point, uint held = 0, uint pressed = 0, uint released = 0, bool captured = false, int wheel = 0)
        => policy.Update(mapping, point, new(8, -4), held, pressed, released, held, wheel, captured);

    [Theory]
    [InlineData(440, 0, 0, 0)]
    [InlineData(1720, 720, 1920, 1080)]
    [InlineData(2999, 1439, 3838.5f, 2158.5f)]
    public void DesktopPreviewMapsToFullRender(float x, float y, float expectedX, float expectedY)
    {
        var client = new Vector2(x, y) - Geometry.ClientOrigin;
        Assert.True(Mapping.Contains(client));
        Assert.Equal(new(expectedX, expectedY), Mapping.Map(client));
        Assert.Equal(new(12, -6), Mapping.MapDelta(new(8, -4)));
    }

    [Fact]
    public void OffCentreBoneFollowsTheFittedFrameEvenWithNoCameraRoll()
    {
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 2, 16f / 9, .1f, 100);
        var bone = new Vector3(-5f / 3, -.5f, -2);
        var full = new OverlayViewport(Vector2.Zero, Mapping.RenderSize, null);
        var fitted = new OverlayViewport(Vector2.Zero, Mapping.RenderSize, Mapping);
        Assert.True(PoseGizmo.Project(bone, full.Projection(projection), full.Pos, full.Size, out var raw));
        Assert.True(Vector2.Distance(raw, new(1020, 1350)) < .01f);
        Assert.Equal(raw, full.GamePoint(raw)!.Value);
        Assert.True(PoseGizmo.Project(bone, fitted.Projection(projection), fitted.Pos, fitted.Size, out var dot));
        Assert.True(Vector2.Distance(dot, new(1320, 1260)) < .01f);
        Assert.True(Vector2.Distance(fitted.GamePoint(dot)!.Value, raw) < .01f);
        Assert.Null(fitted.GamePoint(new(639, 1080)));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void TurnedCameraGizmoAndPickMatchThePreview(bool rotated, bool ortho)
    {
        var preview = rotated ? Mapping with { Origin = new(1515, 360), Size = new(810, 1440), Rotated = true } : Mapping;
        var origin = new Vector2(-200, 30);
        var viewport = new OverlayViewport(origin, preview.RenderSize / 2, preview);
        var projection = ortho ? Matrix4x4.CreateOrthographic(4, 2.25f, .1f, 100)
            : Matrix4x4.CreatePerspectiveFieldOfView(.9f, 16f / 9, .1f, 100);
        var view = Matrix4x4.CreateLookAt(new(2, 1, 3), Vector3.Zero, Vector3.UnitY) * Matrix4x4.CreateRotationZ(.5f);
        var bone = PoseGizmo.Bone(new(-.5f, .3f, .2f), Quaternion.CreateFromYawPitchRoll(.1f, .4f, .3f));
        Assert.True(PoseGizmo.Project(bone.Translation, view * projection, Vector2.Zero, preview.RenderSize, out var rendered));
        var shown = viewport.Projection(projection);
        Assert.True(PoseGizmo.Project(Vector3.Zero, bone * view * shown, viewport.Pos, viewport.Size, out var handle));
        // The shader must sample the rendered bone at the pixel occupied by the handle.
        Assert.True(Vector2.Distance(preview.Map((handle - origin) * 2), rendered) < .01f);
        Assert.True(Vector2.Distance(viewport.GamePoint(handle)!.Value, origin + rendered / 2) < .01f);
        var ray = BodyPlace.Ray(view, shown, handle, viewport.Pos, viewport.Size)!.Value;
        Assert.True(Vector3.Cross(bone.Translation - ray.Origin, ray.Direction).Length() < .001f);
    }

    [Fact]
    public void NegativeMonitorBorderAndDifferingClientSizeUseClientCoordinates()
    {
        var geometry = Geometry with { ClientOrigin = new(-1912, 31), ClientSize = new(1920, 1080) };
        var mapping = PreviewMouseTransform.Create(Request, Status, geometry, 1000)!.Value;
        var desktop = geometry.RenderToDesktop(new(1920, 1080));
        Assert.Equal(new(1920, 1080), mapping.Map(desktop - geometry.ClientOrigin));
        Assert.Equal(new(24, -12), mapping.MapDelta(new(8, -4)));
    }

    [Fact]
    public void PortraitIsMappedWithoutRotation()
    {
        var mapping = new PreviewMouseTransform(1, new(675, 1200), new(810, 1440), new(2160, 3840), Vector2.One);
        Assert.Equal(new(1080, 1920), mapping.Map(new(1080, 1920)));
        Assert.Equal(Vector2.Zero, mapping.Map(new(675, 1200)));
    }

    [Fact]
    public void FreshDrawnStatusMaps()
    {
        Assert.Equal(1ul, Request.Sequence);
        var mapping = PreviewMouseTransform.Create(Request, Status, Geometry, 1500)!.Value;
        Assert.Equal(Request.Sequence, mapping.Generation);
        Assert.False(mapping.Rotated);
    }

    [Theory]
    [InlineData("notDrawn")]
    [InlineData("oldLayout")]
    [InlineData("sequence")]
    [InlineData("resolution")]
    [InlineData("stale")]
    [InlineData("future")]
    [InlineData("nan")]
    [InlineData("zero")]
    [InlineData("outside")]
    public void InvalidOrUnpresentedStatusCannotRemap(string change)
    {
        var status = Status;
        switch (change)
        {
            case "notDrawn": status.Flags = WrpFlags.ShaderReady; break;
            case "oldLayout": status.Size = 32; break;
            case "sequence": status.Sequence++; break;
            case "resolution": status.Width++; break; // back buffer and state disagree mid-resize
            case "stale": status.Tick = 499; break;
            case "future": status.Tick = 1001; break;
            case "nan": status.PreviewX = float.NaN; break;
            case "zero": status.PreviewHeight = 0; break;
            case "outside": status.PreviewX = 3000; break;
        }
        Assert.Null(PreviewMouseTransform.Create(Request, status, Geometry, 1000));
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(WrpFlags.Depth)]
    public void RequestWithoutPreviewCannotRemap(uint flags)
    {
        var request = Request; request.Flags = flags;
        Assert.Null(PreviewMouseTransform.Create(request, Status, Geometry, 1000));
    }

    [Fact]
    public void NativeHoverClickWheelAndDragUsePreviewCoordinates()
    {
        var policy = new PreviewMousePolicy();
        Step(policy, Mapping, new(1920, 1080));
        var down = Step(policy, Mapping, new(1920, 1080), held: 1, pressed: 1, wheel: 1);
        Assert.True(down.Override); Assert.Equal(new(1920, 1080), down.Position);
        Assert.Equal(new(12, -6), down.Delta); Assert.Equal(1u, down.Pressed); Assert.Equal(1, down.Wheel);
        var drag = Step(policy, Mapping, new(200, 200), held: 1);
        Assert.Equal(Vector2.Zero, drag.Position); Assert.Equal(1u, drag.Held);
        Assert.Equal(Vector2.Zero, drag.Delta);
        var up = Step(policy, Mapping, new(200, 200), released: 1);
        Assert.Equal(1u, up.Released);
        var hoverBar = Step(policy, Mapping, new(200, 200));
        Assert.True(hoverBar.Position.X < 0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OverlayAndBarPressesCannotStartNativeDragByMovingIntoPreview(bool overlay)
    {
        var policy = new PreviewMousePolicy();
        var down = Step(policy, Mapping, overlay ? new(1920, 1080) : new(200, 200), 1, 1, captured: overlay, wheel: 1);
        Assert.Equal(0u, down.Pressed); Assert.Equal(0, down.Wheel);
        Assert.Equal(0u, Step(policy, Mapping, new(1920, 1080), 1).Held);
        Assert.Equal(0u, Step(policy, Mapping, new(1920, 1080), released: 1).Released);
        Assert.Equal(1u, Step(policy, Mapping, new(1920, 1080), 1, 1).Pressed);
    }

    [Theory]
    [InlineData("hide")]
    [InlineData("resize")]
    [InlineData("overlay")]
    public void VisibilityGeometryOrCaptureChangesReleaseOnceAndWaitForButtonUp(string change)
    {
        var policy = new PreviewMousePolicy();
        Step(policy, Mapping, new(1920, 1080), 1, 1);
        Assert.True(policy.HasForwardedButtons);
        PreviewMouseTransform? next = change == "hide" ? null : change == "resize" ? Mapping with { Generation = Mapping.Generation + 1 } : Mapping;
        var cancel = Step(policy, next, new(1920, 1080), 1, captured: change == "overlay");
        Assert.Equal(1u, cancel.Released); Assert.Equal(0u, cancel.Held);
        Assert.False(policy.HasForwardedButtons);
        Assert.True(cancel.Position.X < 0);
        var stillHeld = Step(policy, next, new(1920, 1080), 1);
        Assert.Equal(0u, stillHeld.Released); Assert.Equal(0u, stillHeld.Held);
        Assert.Equal(0u, Step(policy, next, new(1920, 1080), released: 1).Released);
        Assert.Equal(1u, Step(policy, next, new(1920, 1080), 1, 1).Pressed);
    }

    [Fact]
    public void RotationMatchesShaderAndRequiresAcknowledgedOrientation()
    {
        var request = Request; request.Flags |= WrpFlags.Rotated;
        Assert.Null(PreviewMouseTransform.Create(request, Status, Geometry, 1000));
        var status = Status; status.Flags |= WrpFlags.PreviewRotated;
        status.PreviewX = 1515; status.PreviewWidth = 810;
        var mapping = PreviewMouseTransform.Create(request, status, Geometry, 1000)!.Value;
        Assert.True(mapping.Rotated);
        Assert.Equal(new(1920, 1080), mapping.Map(new(1920, 1080)));
        // A clockwise preview places original bottom-left at display top-left.
        Assert.Equal(new(0, 2159), mapping.Map(new(1515, 360)));
        Assert.Equal(new(0, 0), mapping.Map(new(2325, 360)));
        Assert.Equal(new(3839, 0), mapping.Map(new(2325, 1800)));
        Assert.Equal(new(3839, 2159), mapping.Map(new(1515, 1800)));
        Assert.Equal(new(8, -16), mapping.MapDelta(new(6, 3)));
        Assert.False(mapping.Contains(new(1500, 1080)));
        var policy = new PreviewMousePolicy();
        Step(policy, Mapping, new(1920, 1080), 1, 1);
        var rotatedDuringDrag = Step(policy, mapping, new(1920, 1080), 1);
        Assert.Equal(1u, rotatedDuringDrag.Released);
        Assert.Equal(0u, rotatedDuringDrag.Held);
        Step(policy, mapping, new(1920, 1080));
        Assert.Equal(new(1920, 1080), Step(policy, mapping, new(1920, 1080), 1, 1).Position);
    }

    [Fact]
    public void BothInputHooksInOneTickShareOneResult()
    {
        // AtkModule.HandleInput and AtkInputManager.HandleInput both read the cursor each tick.
        var tick = new PreviewMouseTickPolicy();
        var first = tick.Update(Mapping, new(1920, 1080), new(8, -4), 1, 1, 0, 1, 0, false);
        // The second hook reuses the first result; the policy does not advance twice.
        var second = tick.Update(Mapping, new(200, 200), new(1, 1), 0, 0, 1, 0, 0, false);
        Assert.Equal(first, second);
        Assert.Equal(1u, second.Pressed);
        Assert.Equal(new(1920, 1080), second.Position);
        tick.NextTick();
        var held = tick.Update(Mapping, new(1920, 1080), new(8, -4), 1, 0, 0, 1, 0, false);
        Assert.Equal(1u, held.Held);
        Assert.Equal(0u, held.Pressed);
        Assert.Equal(new(12, -6), held.Delta);
        Assert.True(tick.HasForwardedButtons);
    }

    private static readonly CursorFields FilteredRaw = new(2164, 1538, 3, -2, Held: 1, Pressed: 1, Released: 0, Throttled: 1, Wheel: 0);

    [Fact]
    public void FilteredCursorGetsTheMappedPositionButNeverAButtonTheGameFilteredOut()
    {
        var result = new PreviewMouseResult(true, new(2286.4f, 1767.6f), new(4.5f, -3), Held: 3, Pressed: 3, Released: 2,
            Throttled: 3, Wheel: 1);
        var written = FilteredCursorRewrite.Write(FilteredRaw, result);
        Assert.Equal(new CursorFields(2286, 1768, 4, -3, Held: 1, Pressed: 1, Released: 0, Throttled: 1, Wheel: 0), written);
        // A wheel the game kept passes through as the policy's value.
        Assert.Equal(1, FilteredCursorRewrite.Write(FilteredRaw with { Wheel = -1 }, result).Wheel);
        // A suppressed tick writes the off-screen position and drops what the policy blocks.
        var suppressed = new PreviewMouseResult(true, new(short.MinValue, short.MinValue), Vector2.Zero, 0, 0, 0, 0, 0);
        Assert.Equal(new CursorFields(short.MinValue, short.MinValue, 0, 0, 0, 0, 0, 0, 0),
            FilteredCursorRewrite.Write(FilteredRaw with { Wheel = 2 }, suppressed));
    }

    [Fact]
    public void FilteredCursorRestoreKeepsWhatTheGameConsumed()
    {
        var written = new CursorFields(2286, 1767, 4, -3, 1, 1, 0, 1, 0);
        // Untouched by the game: every field returns to the raw value.
        Assert.Equal(FilteredRaw, FilteredCursorRewrite.Restore(FilteredRaw, written, written));
        // The UI consumed the input and zeroed the position: it stays zero.
        var consumedPosition = FilteredCursorRewrite.Restore(FilteredRaw, written, written with { X = 0, Y = 0 });
        Assert.Equal(FilteredRaw with { X = 0, Y = 0 }, consumedPosition);
        // Buttons cleared by the game stay cleared.
        var consumedButtons = FilteredCursorRewrite.Restore(FilteredRaw, written, written with { Held = 0, Pressed = 0, Throttled = 0 });
        Assert.Equal(FilteredRaw with { Held = 0, Pressed = 0, Throttled = 0 }, consumedButtons);
        // Mixed: changed fields keep the game's value, the rest return to raw.
        var mixed = FilteredCursorRewrite.Restore(FilteredRaw, written, written with { Y = 0, DeltaX = 0, Pressed = 0, Wheel = 0 });
        Assert.Equal(FilteredRaw with { Y = 0, DeltaX = 0, Pressed = 0 }, mixed);
    }

    [Fact]
    public void OriginalResolutionPassesThroughAndHeldButtonOnActivationIsNotAdopted()
    {
        var policy = new PreviewMousePolicy();
        var raw = Step(policy, null, new(200, 200), 1, 1, wheel: -1);
        Assert.False(raw.Override); Assert.Equal(new(8, -4), raw.Delta); Assert.Equal(-1, raw.Wheel);
        var activated = Step(policy, Mapping, new(1920, 1080), 1);
        Assert.True(activated.Override); Assert.Equal(0u, activated.Held);
    }
}
