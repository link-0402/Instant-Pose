using InstantPose.Resize;
using System.Drawing;
using static InstantPose.Tests.Resize.GeometryTests;

namespace InstantPose.Tests.Resize;

public class SessionTests
{
    [Fact]
    public void ResizeWaitsForBothOriginalSnapshots()
    {
        var rig = new Rig();
        rig.Session.Request(Target, true);
        rig.Session.Update();
        Assert.Equal(ResizeSessionState.Capturing, rig.Session.State);
        rig.Native.CaptureComplete = true;
        rig.Session.Update();
        Assert.Empty(rig.Surface.Requests);
        rig.ImGui.CaptureComplete = true;
        rig.Session.Update();
        Assert.Equal(new[] { Target }, rig.Surface.Requests);
    }

    [Fact]
    public void ClientGeometryAndDeviceMustBothSettleBeforeApplyingUi()
    {
        var rig = new Rig();
        rig.Start();
        rig.Surface.Geometry = Geometry(Target) with { ClientSize = Original };
        rig.Surface.IsResizePending = false;
        for (int i = 0; i < 5; i++) rig.Session.Update();
        Assert.Null(rig.Native.AppliedGeometry);
        Assert.Equal(ResizeSessionState.ResizePending, rig.Session.State);
        rig.Surface.Geometry = Geometry(Target);
        rig.Surface.IsResizePending = true;
        rig.Session.Update();
        Assert.Null(rig.Native.AppliedGeometry);
        rig.Settle(Target);
        rig.Session.Update();
        Assert.Equal(Geometry(Target), rig.Native.AppliedGeometry);
        Assert.Equal(Geometry(Target), rig.ImGui.AppliedGeometry);
    }

    [Fact]
    public void RestorationWaitsForResizeAndBothAcknowledgments()
    {
        var rig = new Rig();
        rig.Start();
        rig.Settle(Target);
        rig.Session.Restore();
        rig.Session.Update();
        Assert.Equal(0, rig.Native.RestoreCalls);
        rig.Settle(Original);
        Assert.Equal(ResizeSessionState.RestorePending, rig.Session.State);
        Assert.True(rig.Session.HasBaseline);
        rig.Native.RestoreComplete = true;
        rig.Session.Update();
        Assert.Equal(0, rig.Native.FinishCalls);
        rig.ImGui.RestoreComplete = true;
        rig.Session.Update();
        Assert.False(rig.Session.HasBaseline);
        Assert.Equal(1, rig.Native.FinishCalls);
        Assert.Equal(1, rig.ImGui.FinishCalls);
    }

    [Fact]
    public void TargetChangesDoNotRecaptureTheOriginalLayout()
    {
        var rig = new Rig();
        rig.Start();
        rig.Settle(Target);
        var larger = new Size(6880, 2880);
        rig.Session.Request(larger, true);
        rig.Session.Update();
        rig.Settle(larger);
        rig.Session.Update();
        Assert.Equal(1, rig.Native.CaptureCalls);
        Assert.Equal(1, rig.ImGui.CaptureCalls);
        Assert.Equal(Geometry(Original), rig.Native.CapturedGeometry);
    }

    [Fact]
    public void RapidRequestsAreSerializedAndLatestDestinationWins()
    {
        var rig = new Rig();
        rig.Start();
        rig.Session.Restore();
        rig.Session.Request(new Size(5120, 2160), true);
        rig.Session.Restore();
        rig.Session.Update();
        Assert.Single(rig.Surface.Requests);
        rig.Settle(Target);
        rig.Session.Update();
        Assert.Equal(new[] { Target, Original }, rig.Surface.Requests);
        Assert.Equal(1, rig.Native.CaptureCalls);
    }

    [Fact]
    public void TargetQueuedDuringRestoreStartsOnlyAfterRestorationAcknowledges()
    {
        var rig = new Rig();
        rig.Start();
        rig.Settle(Target);
        rig.Session.Restore();
        rig.Session.Update();
        rig.Settle(Original);
        rig.Session.Request(Target, true);
        rig.Session.Update();
        Assert.Equal(1, rig.Native.CaptureCalls);
        rig.Native.RestoreComplete = rig.ImGui.RestoreComplete = true;
        rig.Session.Update();
        rig.Session.Update();
        Assert.Equal(2, rig.Native.CaptureCalls);
    }

    [Fact]
    public void EnablingWhileUpscaledReturnsToOriginalBeforeCapture()
    {
        var rig = new Rig();
        rig.Surface.Geometry = Geometry(Target);
        rig.Session.Request(Target, true);
        rig.Session.Update();
        Assert.Equal(new[] { Original }, rig.Surface.Requests);
        Assert.Equal(0, rig.Native.CaptureCalls);
        rig.Settle(Original);
        rig.Session.Update();
        Assert.Equal(Geometry(Original), rig.Native.CapturedGeometry);
    }

    [Fact]
    public void IdleDoesNotTrackExternalResolutionChanges()
    {
        var rig = new Rig();
        rig.Surface.Geometry = Geometry(Target);
        for (int i = 0; i < 5; i++) rig.Session.Update();
        Assert.Empty(rig.Surface.Requests);
        Assert.Equal(Original, rig.Session.OriginalSize);
    }

    [Fact]
    public void UnloadingLeavesAWindowWeNeverResizedAlone()
    {
        var rig = new Rig();
        rig.Surface.Geometry = Geometry(Users);
        rig.Session.RestoreOurs();
        for (int i = 0; i < 5; i++) rig.Session.Update();
        Assert.Empty(rig.Surface.Requests);
        Assert.Equal(ResizeSessionState.Idle, rig.Session.State);
    }

    [Fact]
    public void UnloadingAfterAFailureAtTheOriginalSizeLeavesTheWindowAlone()
    {
        var rig = new Rig();
        rig.Session.Fail("a hook failed");
        rig.Surface.Geometry = Geometry(Users);
        rig.Session.RestoreOurs();
        rig.Session.Update();
        Assert.Empty(rig.Surface.Requests);
        Assert.True(rig.Session.AtOriginal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnloadingWhileLargerRestoresTheOriginal(bool preserve)
    {
        var rig = new Rig();
        rig.Session.Request(Target, preserve);
        rig.Session.Update();
        rig.Native.CaptureComplete = rig.ImGui.CaptureComplete = true;
        rig.Session.Update();
        rig.Settle(Target);
        rig.Session.Update();
        Assert.False(rig.Session.AtOriginal);
        rig.Session.RestoreOurs();
        rig.Session.Update();
        Assert.Equal(new[] { Target, Original }, rig.Surface.Requests);
    }

    [Fact]
    public void RestoringGoesToTheSizeTheUserHadBeforeOurs()
    {
        var rig = new Rig();
        rig.Surface.Geometry = Geometry(Users);
        rig.Session.TakeOriginal();
        Assert.Equal(Users, rig.Session.OriginalSize);
        Assert.Equal(Users, rig.Session.DesiredSize);
        rig.Start();
        rig.Settle(Target);
        Assert.Equal(Geometry(Users), rig.Native.CapturedGeometry);
        rig.Session.Restore();
        rig.Session.Update();
        Assert.Equal(new[] { Target, Users }, rig.Surface.Requests);
    }

    [Fact]
    public void OurOwnSizeIsNeverTakenAsTheOriginal()
    {
        var rig = new Rig();
        void Take() { rig.Session.TakeOriginal(); Assert.Equal(Original, rig.Session.OriginalSize); }
        rig.Session.Request(Target, true);
        Take();
        rig.Session.Update();
        Take();
        rig.Native.CaptureComplete = rig.ImGui.CaptureComplete = true;
        rig.Session.Update();
        rig.Surface.Geometry = Geometry(Target);
        Take();
        rig.Settle(Target);
        rig.Session.Update();
        Take();
        rig.Session.Fail("while larger");
        Take();
        rig.Session.Restore();
        Take();
        rig.Session.Update();
        Take();
        rig.Settle(Original);
        Take();
        rig.Native.RestoreComplete = rig.ImGui.RestoreComplete = true;
        rig.Session.Update();
        rig.Session.Update();

        // Back at the original with nothing left to do: the user's own sizes are followed again.
        Assert.True(rig.Session.AtOriginal);
        rig.Surface.Geometry = Geometry(Users);
        rig.Session.TakeOriginal();
        Assert.Equal(Users, rig.Session.OriginalSize);
    }

    [Fact]
    public void AnUnsettledSizeIsNotTakenAsTheOriginal()
    {
        var rig = new Rig();
        rig.Surface.Geometry = Geometry(Users);
        rig.Surface.IsResizePending = true;
        rig.Session.TakeOriginal();
        Assert.Equal(Original, rig.Session.OriginalSize);
        rig.Surface.IsResizePending = false;
        rig.Surface.Geometry = Geometry(Users) with { ClientSize = Original };
        rig.Session.TakeOriginal();
        Assert.Equal(Original, rig.Session.OriginalSize);
    }

    [Fact]
    public void TimeoutKeepsSnapshotsAndAllowsExplicitRestoreRetry()
    {
        var rig = new Rig();
        rig.Start();
        rig.Clock = 11000;
        rig.Session.Update();
        rig.Session.Update();
        Assert.Equal(ResizeSessionState.Failed, rig.Session.State);
        Assert.Single(rig.Errors);
        Assert.True(rig.Session.HasBaseline);
        Assert.Equal(0, rig.Native.FinishCalls);
        rig.Session.Restore();
        rig.Session.Update();
        Assert.Equal(Original, rig.Surface.Requests.Last());
        rig.Settle(Original);
        rig.Native.RestoreComplete = rig.ImGui.RestoreComplete = true;
        rig.Session.Update();
        Assert.Equal(ResizeSessionState.Idle, rig.Session.State);
    }

    [Fact]
    public void ResizeFailureDoesNotDiscardSnapshots()
    {
        var rig = new Rig();
        rig.Surface.ThrowOnResize = true;
        rig.Start();
        Assert.Equal(ResizeSessionState.Failed, rig.Session.State);
        Assert.True(rig.Session.HasBaseline);
        Assert.Equal(0, rig.ImGui.FinishCalls);
    }

    // A size the user gave the game after the plugin loaded.
    private static readonly Size Users = new(2560, 1440);

    private sealed class Rig
    {
        public readonly Surface Surface = new();
        public readonly Participant Native = new();
        public readonly Participant ImGui = new();
        public readonly List<string> Errors = new();
        public long Clock;
        public ResizeSessionCoordinator Session { get; }
        public Rig() => Session = new ResizeSessionCoordinator(Surface, Original, Errors.Add, () => Clock, Native, ImGui);
        public void Start()
        {
            Session.Request(Target, true);
            Session.Update();
            Native.CaptureComplete = ImGui.CaptureComplete = true;
            Session.Update();
        }
        public void Settle(Size size)
        {
            Surface.Geometry = Geometry(size);
            Surface.IsResizePending = false;
            Session.Update();
            Session.Update();
        }
    }

    private sealed class Surface : IResizeSurface
    {
        public ScreenGeometry Geometry = GeometryTests.Geometry(Original);
        public List<Size> Requests = new();
        public bool IsResizePending { get; set; }
        public bool ThrowOnResize;
        public bool TryGetGeometry(out ScreenGeometry geometry) { geometry = Geometry; return true; }
        public void SetWindowSize(int width, int height)
        {
            if (ThrowOnResize) throw new InvalidOperationException("Resize rejected");
            Requests.Add(new Size(width, height));
            IsResizePending = true;
        }
    }

    private sealed class Participant : IUiPreservationParticipant
    {
        public bool CaptureComplete { get; set; }
        public bool RestoreComplete { get; set; }
        public int CaptureCalls, RestoreCalls, FinishCalls;
        public ScreenGeometry? CapturedGeometry, AppliedGeometry;
        public void BeginCapture(ScreenGeometry geometry) { CaptureCalls++; CapturedGeometry = geometry; CaptureComplete = false; }
        public void SetGeometry(ScreenGeometry geometry) => AppliedGeometry = geometry;
        public void Suspend() => AppliedGeometry = null;
        public void BeginRestore(ScreenGeometry geometry) { RestoreCalls++; RestoreComplete = false; }
        public void FinishSession() => FinishCalls++;
    }
}
