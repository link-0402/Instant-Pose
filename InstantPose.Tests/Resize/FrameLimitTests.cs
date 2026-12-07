using InstantPose.Resize;
using System.Drawing;
using static InstantPose.Tests.Resize.GeometryTests;

namespace InstantPose.Tests.Resize;

public class FrameLimitTests
{
    [Fact]
    public void LimitArmsBeforeGeometryChangesAndSurvivesRestoreRequest()
    {
        var limit = new ScalingFrameLimit();
        limit.Request(Target, Original);
        Assert.Equal(30, Update(limit, Original, workPending: true));
        Assert.Equal(30, Update(limit, Target));
        limit.Request(Original, Original);
        Assert.Equal(30, Update(limit, Target, workPending: true));
        Assert.Equal(30, Update(limit, Original, workPending: true));
        Assert.Equal(0, Update(limit, Original));
        Assert.False(limit.SessionActive);
    }

    [Fact]
    public void FailureRetainsLimitWhileHighButReleasesWhenOriginalIsConfirmed()
    {
        var limit = new ScalingFrameLimit();
        limit.Request(new Size(7680, 4320), Original);
        Assert.Equal(30, Update(limit, new Size(7680, 4320), failed: true, workPending: true));
        Assert.Equal(30, limit.Update(true, 30, true, false, true, null, Original));
        Assert.Equal(0, Update(limit, Original, failed: true, workPending: true));
    }

    [Fact]
    public void ReturningRenderSizeAloneDoesNotReleaseLimit()
    {
        var limit = new ScalingFrameLimit();
        limit.Request(Target, Original);
        Assert.Equal(30, limit.Update(true, 30, false, false, false,
            Geometry(Original) with { ClientSize = Target }, Original));
        Assert.Equal(30, limit.Update(true, 30, false, true, false, Geometry(Original), Original));
        Assert.Equal(0, Update(limit, Original));
    }

    [Fact]
    public void SettingCanBeEnabledDisabledAndChangedDuringScaling()
    {
        var limit = new ScalingFrameLimit();
        limit.Request(Target, Original);
        Assert.Equal(0, limit.Update(false, 30, true, true, false, Geometry(Original), Original));
        Assert.Equal(30, Update(limit, Target));
        Assert.Equal(15, Update(limit, Target, fps: 15));
        Assert.Equal(0, limit.Update(false, 15, false, false, false, Geometry(Target), Original));
        Assert.True(limit.SessionActive);
        Assert.Equal(15, Update(limit, Target, fps: 15));
    }

    [Fact]
    public void TargetChangesKeepTheLimitAndUnloadRemovesIt()
    {
        var limit = new ScalingFrameLimit();
        limit.Request(Target, Original);
        Assert.Equal(30, Update(limit, Target));
        limit.Request(new Size(7680, 4320), Original);
        Assert.Equal(30, Update(limit, Target, workPending: true));
        limit.Stop();
        Assert.Equal(0, limit.ActiveLimit);
        Assert.Equal(0, Update(limit, Target));
    }

    [Fact]
    public void ExternalResizeOrRequestForOriginalDoesNotArmLimit()
    {
        var limit = new ScalingFrameLimit();
        Assert.Equal(0, Update(limit, Target));
        limit.Request(Original, Original);
        Assert.Equal(0, Update(limit, Original));
    }

    [Theory]
    [InlineData(int.MinValue, 5)]
    [InlineData(0, 5)]
    [InlineData(30, 30)]
    [InlineData(120, 120)]
    [InlineData(int.MaxValue, 120)]
    public void InvalidCapsAreClamped(int input, int expected)
        => Assert.Equal(expected, ScalingFrameLimit.Normalize(input));

    [Fact]
    public void FirstScaledFrameUsesTimeSincePreviousUnrestrictedFrame()
    {
        var clock = new Clock();
        var pacer = clock.CreatePacer();
        pacer.Pace(0);
        clock.Now = 10;
        pacer.Pace(30);
        Assert.Equal(34, clock.Now);
        Assert.Equal(new[] { 24 }, clock.Sleeps);
    }

    [Fact]
    public void SlowFramesAndLongShaderReloadsDoNotAccumulateExtraWaits()
    {
        var clock = new Clock();
        var pacer = clock.CreatePacer();
        pacer.Pace(30);
        clock.Now = 80;
        pacer.Pace(30);
        clock.Now += 120000;
        pacer.Pace(30);
        Assert.Empty(clock.Sleeps);
        clock.Now += 10;
        pacer.Pace(30);
        Assert.Equal(new[] { 24 }, clock.Sleeps);
    }

    [Fact]
    public void OversleepDoesNotCauseCatchupBursts()
    {
        var clock = new Clock { Oversleep = 12 };
        var pacer = clock.CreatePacer();
        pacer.Pace(30);
        clock.Now += 10;
        pacer.Pace(30);
        long previous = clock.Now;
        clock.Now += 5;
        pacer.Pace(30);
        Assert.True(clock.Now - previous >= 34);
        Assert.Equal(new[] { 24, 29 }, clock.Sleeps);
    }

    [Fact]
    public void DisablingStopsSleepingAndChangingCapUsesNewInterval()
    {
        var clock = new Clock();
        var pacer = clock.CreatePacer();
        pacer.Pace(30);
        clock.Now += 5;
        pacer.Pace(0);
        Assert.Empty(clock.Sleeps);
        clock.Now += 5;
        pacer.Pace(15);
        Assert.Equal(new[] { 62 }, clock.Sleeps);
        clock.Now += 5;
        pacer.Pace(60);
        Assert.Equal(new[] { 62, 12 }, clock.Sleeps);
    }

    [Fact]
    public void EarlyWakeupIsRecheckedUsingMonotonicClock()
    {
        long now = 0;
        var waits = new List<int>();
        var pacer = new FramePacer(() => now, 1000, ms => { waits.Add(ms); now += Math.Max(1, ms - 1); });
        pacer.Pace(30);
        now = 10;
        pacer.Pace(30);
        Assert.Equal(34, now);
        Assert.Equal(new[] { 24, 1 }, waits);
    }

    private static int Update(ScalingFrameLimit limit, Size render, bool workPending = false, bool failed = false, int fps = 30)
        => limit.Update(true, fps, workPending, false, failed, Geometry(render), Original);

    private sealed class Clock
    {
        public long Now;
        public int Oversleep;
        public List<int> Sleeps = new();
        public FramePacer CreatePacer() => new(() => Now, 1000, ms => { Sleeps.Add(ms); Now += ms + Oversleep; });
    }
}
