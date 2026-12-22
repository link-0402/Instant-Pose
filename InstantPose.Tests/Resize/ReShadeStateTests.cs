using InstantPose.Resize;
using System.Drawing;
using System.Numerics;

namespace InstantPose.Tests.Resize;

public class ReShadeStateTests
{
    private static readonly Size Original = new(3440, 1440), Target = new(3840, 2160);
    private static readonly ScreenGeometry Scaled = new(Target, new Vector2(-200, -360), Target, new Rectangle(0, 0, 3440, 1440));
    private static readonly DepthSelection Depth = new(0x2098AF4E0E0, 3440, 1440, 2290, 959, false);

    private static ReShadeInputs Inputs(bool busy = false, bool pending = false, bool failed = false,
        bool enabled = true, bool hidden = false, bool rotated = false, ScreenGeometry? geometry = null,
        Size? desired = null, DepthSelection? depth = null)
        => new(enabled, hidden, rotated, busy, pending, failed, Original, desired ?? Target, geometry ?? Scaled, depth);

    [Fact]
    public void PreviewUsesVisibleClientArea()
    {
        var value = new ReShadeState().Create(Inputs());
        Assert.Equal(64u, value.Size);
        Assert.Equal(WrpFlags.Preview, value.Flags);
        Assert.Equal(200, value.VisibleX); Assert.Equal(360, value.VisibleY);
        Assert.Equal(3440, value.VisibleWidth); Assert.Equal(1440, value.VisibleHeight);
        Assert.Equal(3840u, value.RenderWidth); Assert.Equal(2160u, value.RenderHeight);
    }

    [Theory]
    [InlineData("busy")]
    [InlineData("pending")]
    [InlineData("failed")]
    [InlineData("disabled")]
    [InlineData("hidden")]
    public void UnconfirmedDisabledOrHiddenSessionsHidePreview(string change)
    {
        var inputs = change switch
        {
            "busy" => Inputs(busy: true),
            "pending" => Inputs(pending: true),
            "failed" => Inputs(failed: true),
            "disabled" => Inputs(enabled: false),
            _ => Inputs(hidden: true),
        };
        var value = new ReShadeState().Create(inputs);
        Assert.Equal(0u, value.Flags & WrpFlags.Preview);
        Assert.Equal(3840u, value.RenderWidth); // geometry is still published
    }

    [Fact]
    public void RapidToggleAndRestorationInvalidatePreview()
    {
        var state = new ReShadeState();
        var active = state.Create(Inputs());
        var restoring = state.Create(Inputs(busy: true, desired: Original));
        Assert.True(restoring.Sequence > active.Sequence);
        Assert.Equal(0u, restoring.Flags & WrpFlags.Preview);
        var restored = state.Create(Inputs(geometry: Scaled with { RenderSize = Original, ClientSize = Original }, desired: Original));
        Assert.Equal(0u, restored.Flags & WrpFlags.Preview);
        Assert.True(state.Create(Inputs()).Sequence > restored.Sequence);
    }

    [Fact]
    public void NegativeDesktopCoordinatesAndClientScaling()
    {
        var geometry = new ScreenGeometry(Target, new Vector2(-1920, -180), new Size(1920, 1080), new Rectangle(-1720, 0, 1720, 720));
        var value = new ReShadeState().Create(Inputs(geometry: geometry));
        Assert.Equal(400, value.VisibleX); Assert.Equal(360, value.VisibleY);
        Assert.Equal(3440, value.VisibleWidth); Assert.Equal(1440, value.VisibleHeight);
        Assert.Equal(0u, value.Flags & WrpFlags.Preview); // client has not reached requested dimensions
    }

    [Fact]
    public void MissingGeometryIsInactive()
    {
        var value = new ReShadeState().Create(Inputs() with { Geometry = null });
        Assert.Equal(0u, value.Flags);
        Assert.Equal(0u, value.RenderWidth);
        Assert.Equal(0f, value.VisibleWidth);
        Assert.Equal(1ul, value.Sequence);
    }

    [Fact]
    public void StableInputsKeepSequence()
    {
        var state = new ReShadeState();
        var a = state.Create(Inputs(depth: Depth));
        var b = state.Create(Inputs(depth: Depth));
        Assert.Equal(1ul, a.Sequence);
        Assert.Equal(a.Sequence, b.Sequence);
    }

    [Fact]
    public void RotationSetsFlagAndChangesSequence()
    {
        var state = new ReShadeState();
        var horizontal = state.Create(Inputs());
        var vertical = state.Create(Inputs(rotated: true));
        Assert.Equal(WrpFlags.Preview | WrpFlags.Rotated, vertical.Flags);
        Assert.True(vertical.Sequence > horizontal.Sequence);
        Assert.Equal(horizontal.RenderWidth, vertical.RenderWidth);
        Assert.Equal(horizontal.RenderHeight, vertical.RenderHeight);
        var restored = state.Create(Inputs());
        Assert.Equal(WrpFlags.Preview, restored.Flags);
        Assert.True(restored.Sequence > vertical.Sequence);
    }

    [Fact]
    public void DepthSelectionIsPublished()
    {
        var state = new ReShadeState();
        var plain = state.Create(Inputs());
        var value = state.Create(Inputs(depth: Depth));
        Assert.Equal(WrpFlags.Preview | WrpFlags.Depth, value.Flags);
        Assert.Equal(0x2098AF4E0E0ul, value.DepthResource);
        Assert.Equal(3440u, value.DepthWidth); Assert.Equal(1440u, value.DepthHeight);
        Assert.Equal(2290u, value.SceneWidth); Assert.Equal(959u, value.SceneHeight);
        Assert.Equal(plain.Sequence, value.Sequence); // depth never gates mouse mapping
        // Depth pinning does not depend on the preview.
        var hidden = state.Create(Inputs(enabled: false, depth: Depth) with { Geometry = null });
        Assert.Equal(WrpFlags.Depth, hidden.Flags);
        Assert.Equal(0x2098AF4E0E0ul, hidden.DepthResource);
    }

    [Fact]
    public void NoDepthSelectionClearsDepthFields()
    {
        var state = new ReShadeState();
        var pinned = state.Create(Inputs(depth: Depth));
        var value = state.Create(Inputs());
        Assert.Equal(0u, value.Flags & WrpFlags.Depth);
        Assert.Equal(0ul, value.DepthResource);
        Assert.Equal(0u, value.DepthWidth); Assert.Equal(0u, value.DepthHeight);
        Assert.Equal(0u, value.SceneWidth); Assert.Equal(0u, value.SceneHeight);
        Assert.Equal(pinned.Sequence, value.Sequence);
    }

    [Fact]
    public void DepthAndSceneSizeChangesKeepSequence()
    {
        // Dynamic resolution changes the scene size every few frames; mapping must not drop out.
        var state = new ReShadeState();
        var first = state.Create(Inputs(depth: Depth));
        var rescaled = state.Create(Inputs(depth: Depth with { SceneWidth = 2000, SceneHeight = 838 }));
        var recreated = state.Create(Inputs(depth: Depth with { Resource = 0x2098AF50000, Width = 3441 }));
        Assert.Equal(2000u, rescaled.SceneWidth);
        Assert.Equal(0x2098AF50000ul, recreated.DepthResource);
        Assert.Equal(first.Sequence, rescaled.Sequence);
        Assert.Equal(first.Sequence, recreated.Sequence);
    }

    [Fact]
    public void VisibleRectangleOrRotationChangesBumpSequence()
    {
        var state = new ReShadeState();
        var first = state.Create(Inputs());
        var moved = state.Create(Inputs(geometry: Scaled with { ClientOrigin = new Vector2(-100, -360) }));
        Assert.Equal(WrpFlags.Preview, moved.Flags);
        Assert.Equal(100, moved.VisibleX);
        Assert.True(moved.Sequence > first.Sequence);
        var rotated = state.Create(Inputs(rotated: true, geometry: Scaled with { ClientOrigin = new Vector2(-100, -360) }));
        Assert.True(rotated.Sequence > moved.Sequence);
    }

    [Fact]
    public void PreviewEligibilityIgnoresHiding()
    {
        Assert.True(ReShadeState.PreviewEligible(Inputs(hidden: true)));
        Assert.Equal(0u, new ReShadeState().Create(Inputs(hidden: true)).Flags & WrpFlags.Preview);
        Assert.False(ReShadeState.PreviewEligible(Inputs(busy: true)));
        Assert.False(ReShadeState.PreviewEligible(Inputs(enabled: false)));
        Assert.False(ReShadeState.PreviewEligible(Inputs() with { Geometry = null }));
    }
}

public class PreviewHudGeometryTests
{
    private static readonly ScreenGeometry Window = new(new(3840, 2160), new Vector2(-200, -360), new(3840, 2160), new(0, 0, 3440, 1440));
    private static readonly WrpState Request = new ReShadeState().Create(new ReShadeInputs(true, false, false,
        false, false, false, new(3440, 1440), new(3840, 2160), Window, null));
    private static readonly WrpStatus Drawn = new()
    {
        Size = 64, Flags = WrpFlags.ShaderReady | WrpFlags.PreviewDrawn, Tick = 1000, Sequence = Request.Sequence,
        Width = 3840, Height = 2160, PreviewX = 640, PreviewY = 360, PreviewWidth = 2560, PreviewHeight = 1440,
    };
    private static readonly WrpStatus NotDrawn = Drawn with { Flags = WrpFlags.ShaderReady };

    private static ScreenGeometry? Run(PreviewHudGeometry hud, int ticks, WrpStatus status, bool leaveNow = false,
        WrpState? request = null)
    {
        ScreenGeometry? result = null;
        for (int i = 0; i < ticks; i++) result = hud.Update(request ?? Request, status, Window, 1000, leaveNow);
        return result;
    }

    [Fact]
    public void PreviewGeometryNarrowsTheWindowToTheFittedRectangle()
    {
        var preview = PreviewHudGeometry.Create(Window, Drawn);
        Assert.Equal(new Size(3840, 2160), preview.RenderSize);
        Assert.Equal(new Vector2(440, 0), preview.ClientOrigin);
        Assert.Equal(new Size(2560, 1440), preview.ClientSize);
        Assert.Equal(Window.Monitor, preview.Monitor);
        Assert.Equal(2f / 3, preview.ClientPerRender.X, 5);
        Assert.Equal(2f / 3, preview.ClientPerRender.Y, 5);
        Assert.Equal(new RectangleF(440, 0, 2560, 1440), preview.VisibleDesktop);
    }

    [Fact]
    public void EntersAfterTenConfirmedTicks()
    {
        var hud = new PreviewHudGeometry();
        Assert.Null(Run(hud, 9, Drawn));
        Assert.Equal(PreviewHudGeometry.Create(Window, Drawn), Run(hud, 1, Drawn));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(29)]
    public void StaysThroughAShortDropout(int ticks)
    {
        var hud = new PreviewHudGeometry();
        var preview = Run(hud, 10, Drawn);
        Assert.Equal(preview, Run(hud, ticks, NotDrawn)); // a screenshot frame or an effect reload
        Assert.Equal(preview, Run(hud, 1, Drawn));
    }

    [Fact]
    public void LeavesAfterThirtyTicksWithoutThePreview()
    {
        var hud = new PreviewHudGeometry();
        Run(hud, 10, Drawn);
        Assert.Null(Run(hud, 30, NotDrawn));
        Assert.Null(Run(hud, 9, Drawn)); // entering again takes ten more ticks
        Assert.NotNull(Run(hud, 1, Drawn));
    }

    [Fact]
    public void LeavesImmediatelyWhenThePreviewIsHiddenDisabledOrAResizeStarts()
    {
        var hud = new PreviewHudGeometry();
        Run(hud, 10, Drawn);
        Assert.Null(Run(hud, 1, Drawn, leaveNow: true));
        Assert.Null(Run(hud, 9, Drawn));
    }

    [Fact]
    public void RotatedPreviewNeverEnters()
    {
        var hud = new PreviewHudGeometry();
        var rotated = Request with { Flags = Request.Flags | WrpFlags.Rotated };
        var status = Drawn with { Flags = Drawn.Flags | WrpFlags.PreviewRotated, PreviewX = 1515, PreviewWidth = 810 };
        Assert.Null(Run(hud, 50, status, request: rotated));
    }

    [Fact]
    public void StatusForAnotherSequenceIsNotConfirmed()
    {
        var hud = new PreviewHudGeometry();
        Assert.Null(Run(hud, 50, Drawn with { Sequence = Request.Sequence + 1 }));
    }
}

public class PreviewHideTests
{
    private static readonly Size Original = new(3440, 1440), Target = new(3840, 2160);

    [Fact]
    public void HideKeyActsOnlyWhileAPreviewIsAvailable()
    {
        var hide = new PreviewHide();
        hide.Press(previewAvailable: false);
        Assert.False(hide.Hidden);
        hide.Press(previewAvailable: true);
        Assert.True(hide.Hidden);
        hide.Press(previewAvailable: true);
        Assert.False(hide.Hidden);
    }

    [Fact]
    public void HidingLastsUntilTheRestoreCompletes()
    {
        var hide = new PreviewHide();
        hide.Update(Target, Original, idle: true);
        hide.Press(previewAvailable: true);
        hide.Update(Target, Original, idle: true);
        Assert.True(hide.Hidden);
        hide.Update(Original, Original, idle: false); // restore requested, still running
        Assert.True(hide.Hidden);
        hide.Update(Original, Original, idle: true);  // restore complete
        Assert.False(hide.Hidden);
    }

    [Theory]
    [InlineData(5120, 2880)] // new target while scaled
    [InlineData(3840, 2160)] // scaling again before the restore finished
    public void ANewResizeShowsThePreviewAgain(int width, int height)
    {
        var hide = new PreviewHide();
        hide.Update(Target, Original, idle: true);
        hide.Press(previewAvailable: true);
        if (width == Target.Width) hide.Update(Original, Original, idle: false);
        hide.Update(new Size(width, height), Original, idle: false);
        Assert.False(hide.Hidden);
    }

    [Fact]
    public void HiddenNoteNamesTheConfiguredKey()
        => Assert.Equal("Preview hidden (Page Up).", PreviewHide.HiddenNote("Page Up"));
}

public class PreviewHotkeysTests
{
    // F10 = 0x79 (resize), F11 = 0x7A (hide), F9 = 0x78 (rotation)
    [Theory]
    [InlineData(true, 0x79, true, 0x7A, true, 0x78, true, true)]   // defaults
    [InlineData(true, 0x79, true, 0x79, true, 0x78, false, true)]  // hide == resize: resize wins
    [InlineData(true, 0x79, true, 0x7A, true, 0x7A, true, false)]  // rotate == hide: hide wins
    [InlineData(true, 0x79, true, 0x7A, true, 0x79, true, false)]  // rotate == resize: resize wins
    [InlineData(false, 0x79, true, 0x79, true, 0x78, true, true)]  // resize disabled
    [InlineData(true, 0x79, false, 0x7A, true, 0x7A, false, true)] // hide disabled
    public void ResizeWinsOverHideWhichWinsOverRotation(bool resizeEnabled, int resizeKey, bool hideEnabled, int hideKey,
        bool rotateEnabled, int rotateKey, bool hide, bool rotate)
        => Assert.Equal((hide, rotate),
            PreviewHotkeys.Route(resizeEnabled, resizeKey, hideEnabled, hideKey, rotateEnabled, rotateKey));

    // End = 0x23 (FPS)
    [Theory]
    [InlineData(0x23, true, true, true, true)]    // defaults: End is its own
    [InlineData(0x79, true, true, true, false)]   // the resize key
    [InlineData(0x79, false, true, true, true)]   // the resize key with its hotkey off
    [InlineData(0x7A, true, true, true, false)]   // the hide key with the preview on
    [InlineData(0x7A, true, false, true, true)]   // the hide key with the preview off
    [InlineData(0x78, true, true, true, false)]   // the rotation key with the preview on
    [InlineData(0x7A, true, true, false, true)]   // the hide key with its hotkey off
    public void FpsHotkeyYieldsToTheOtherHotkeys(int fpsKey, bool resizeEnabled, bool previewEnabled, bool hideEnabled, bool free)
        => Assert.Equal(free, PreviewHotkeys.FpsKeyFree(fpsKey, resizeEnabled, 0x79, previewEnabled, hideEnabled, 0x7A, true, 0x78));

    [Fact]
    public void AHeldKeyFiresOnce()
    {
        var key = new HotkeyPress();
        Assert.False(key.Update(down: false, physical: true, free: true));
        Assert.True(key.Update(down: true, physical: true, free: true));
        Assert.False(key.Update(down: true, physical: true, free: true));
        // Another shortcut took the key from the game's state until its next key repeat.
        Assert.False(key.Update(down: false, physical: true, free: true));
        Assert.False(key.Update(down: true, physical: true, free: true));
        Assert.False(key.Update(down: false, physical: false, free: true));
        Assert.True(key.Update(down: true, physical: true, free: true));
    }

    [Theory]
    [InlineData(true)]  // chat or a modifier: the game's key state has the key
    [InlineData(false)] // a plugin text field: it doesn't until the field is left
    public void AKeyPressedWhileNotFreeStaysSpentUntilReleased(bool seenByGame)
    {
        var key = new HotkeyPress();
        Assert.False(key.Update(down: seenByGame, physical: true, free: false));
        Assert.False(key.Update(down: seenByGame, physical: true, free: false));
        Assert.False(key.Update(down: seenByGame, physical: true, free: true));
        Assert.False(key.Update(down: true, physical: true, free: true));
        Assert.False(key.Update(down: false, physical: false, free: true));
        Assert.True(key.Update(down: true, physical: true, free: true));
    }
}
