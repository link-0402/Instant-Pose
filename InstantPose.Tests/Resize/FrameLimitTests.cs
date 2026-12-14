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

    [Theory]
    [InlineData(int.MinValue, 5)]
    [InlineData(0, 5)]
    [InlineData(144, 144)]
    [InlineData(360, 360)]
    [InlineData(361, 360)]
    [InlineData(int.MaxValue, 360)]
    public void InvalidGeneralCapsAreClamped(int input, int expected)
        => Assert.Equal(expected, FrameRateLimit.Normalize(input));

    [Fact]
    public void GeneralCapIsOffByDefaultAndCountsOnlyWhileOn()
    {
        var settings = new WindowSizeSettings();
        Assert.False(settings.LimitFps);
        Assert.Equal(60, settings.FpsLimit);
        Assert.Equal(0, FrameRateLimit.Active(false, 144));
        Assert.Equal(144, FrameRateLimit.Active(true, 144));
        Assert.Equal(360, FrameRateLimit.Active(true, 1000));
        Assert.False(settings.FpsHotkeyEnabled);
        Assert.Equal(0x23, settings.FpsHotkey);
    }

    [Fact]
    public void StateLineSaysTheCapEitherWay()
    {
        Assert.Equal("FPS limit on: at most 144 FPS.", FrameRateLimit.Describe(true, 144));
        Assert.Equal("FPS limit off (60 FPS when on).", FrameRateLimit.Describe(false, 60));
    }

    [Fact]
    public void LowerOfTheTwoCapsWins()
    {
        Assert.Equal(0, FrameRateLimit.Effective(0, 0));
        Assert.Equal(144, FrameRateLimit.Effective(144, 0));
        Assert.Equal(30, FrameRateLimit.Effective(0, 30));
        Assert.Equal(30, FrameRateLimit.Effective(60, 30));
        Assert.Equal(60, FrameRateLimit.Effective(60, 120));
    }

    [Fact]
    public void FirstScaledFrameUsesTimeSincePreviousUnrestrictedFrame()
    {
        var clock = new Clock();
        var pacer = clock.CreatePacer();
        pacer.Pace(0);
        clock.Now = 10;
        pacer.Pace(30);
        Assert.Equal(34, clock.Now);
        Assert.Equal(new long[] { 23 }, clock.Sleeps);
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
        Assert.Equal(new long[] { 23 }, clock.Sleeps);
        Assert.Equal(120080 + 34, clock.Now);
    }

    [Fact]
    public void OversleepShortensOnlyTheNextWait()
    {
        var clock = new Clock { Oversleep = _ => 12 };
        var pacer = clock.CreatePacer();
        pacer.Pace(30);
        clock.Now += 10;
        pacer.Pace(30);
        long previous = clock.Now;
        clock.Now += 5;
        pacer.Pace(30);
        // Woken 11 late at 45, the next frame is due at 68 (not 79), released at 79 by the same oversleep.
        Assert.Equal(45, previous);
        Assert.Equal(79, clock.Now);
        Assert.Equal(new long[] { 23, 17 }, clock.Sleeps);
    }

    [Fact]
    public void AWakeAWholeIntervalLateDoesNotReleaseTheNextFrameAtOnce()
    {
        var clock = new Clock { Oversleep = _ => 50 };
        var pacer = clock.CreatePacer();
        pacer.Pace(30);
        clock.Now += 10;
        pacer.Pace(30);
        long previous = clock.Now;
        clock.Now += 5;
        pacer.Pace(30);
        Assert.Equal(2, clock.Sleeps.Count);
        Assert.True(clock.Now - previous >= 34, $"expected at least 34 between frames, got {clock.Now - previous}");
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
        Assert.Equal(new long[] { 61 }, clock.Sleeps);
        clock.Now += 5;
        pacer.Pace(60);
        Assert.Equal(new long[] { 61, 11 }, clock.Sleeps);
    }

    [Fact]
    public void EarlyWakeupIsRecheckedUsingMonotonicClock()
    {
        long now = 0;
        var waits = new List<long>();
        var pacer = new FramePacer(() => now, 1000, ticks => { waits.Add(ticks); now += Math.Max(1, ticks - 1); }, () => now++);
        pacer.Pace(30);
        now = 10;
        pacer.Pace(30);
        Assert.Equal(34, now);
        Assert.Equal(new long[] { 23, 1 }, waits);
    }

    [Fact]
    public void CapsAbove120AreHonoured()
    {
        var clock = new Clock { Frequency = 1_000_000 };
        var releases = clock.Run(clock.CreatePacer(), 144, 40, work: 1000);
        var spacings = Spacings(releases).ToList();
        // 1e6 / 144 rounded up; the old pacer's clamp to 120 FPS would have made 8334.
        Assert.True(spacings.All(spacing => spacing is >= 6945 and < 6955), $"expected every frame 6945 µs apart, got {string.Join(", ", spacings)}");
    }

    [Theory]
    [InlineData(60)]
    [InlineData(144)]
    public void AverageIntervalMatchesTheCapUnderOversleep(int fps)
    {
        // Every third coarse wait wakes 4 ms late (past the 1.5 ms fine wait), the rest 0.7 ms.
        var clock = new Clock { Frequency = 1_000_000, Oversleep = n => n % 3 == 0 ? 4000 : 700 };
        var releases = clock.Run(clock.CreatePacer(), fps, 2000, work: 3000);
        double average = (releases[^1] - releases[1]) / (double)(releases.Count - 2);
        double expected = 1_000_000.0 / fps;
        Assert.True(Math.Abs(average - expected) / expected < 0.001,
            FormattableString.Invariant($"expected an average of {expected:F1} µs at {fps} FPS, got {average:F1}"));
    }

    [Fact]
    public void LongStallDoesNotCauseCatchupBursts()
    {
        var clock = new Clock { Frequency = 1_000_000 };
        var pacer = clock.CreatePacer();
        clock.Run(pacer, 144, 10, work: 1000);
        clock.Now += 2_000_000;
        int sleeps = clock.Sleeps.Count;
        pacer.Pace(144);
        Assert.Equal(sleeps, clock.Sleeps.Count);
        long stalled = clock.Now;
        var after = clock.Run(pacer, 144, 10, work: 1000);
        var spacings = Spacings(after.Prepend(stalled)).ToList();
        Assert.True(spacings.All(spacing => spacing >= 6945), $"expected no frame sooner than 6945 µs after the stall's, got {string.Join(", ", spacings)}");
    }

    private static IEnumerable<long> Spacings(IEnumerable<long> releases) => releases.Zip(releases.Skip(1), (a, b) => b - a);

    private static int Update(ScalingFrameLimit limit, Size render, bool workPending = false, bool failed = false, int fps = 30)
        => limit.Update(true, fps, workPending, false, failed, Geometry(render), Original);

    /// <summary>A fake monotonic clock that moves only in the pacer's waits (and <see cref="Run"/>'s work), so no test can hang.</summary>
    private sealed class Clock
    {
        public long Now;
        public long Frequency = 1000;
        /// <summary>How late each coarse wait wakes, by its index.</summary>
        public Func<int, long> Oversleep = _ => 0;
        public List<long> Sleeps = new();

        public FramePacer CreatePacer() => new(() => Now, Frequency,
            ticks => { Now += ticks + Oversleep(Sleeps.Count); Sleeps.Add(ticks); },
            () => Now += Math.Max(1, Frequency / 100_000));

        /// <summary>Paces <paramref name="frames"/> frames that each take <paramref name="work"/> ticks; the times they're released.</summary>
        public List<long> Run(FramePacer pacer, int fps, int frames, long work)
        {
            var releases = new List<long>();
            for (int i = 0; i < frames; i++)
            {
                Now += work;
                pacer.Pace(fps);
                releases.Add(Now);
            }
            return releases;
        }
    }
}
