namespace MultiExplorer.Tests;

public sealed class StartupTimingTests
{
    [Fact]
    public void DelayedTimingSetup_PreservesEntryAndCapturedBootstrapTimestamps()
    {
        var clock = new ManualClock();
        DateTimeOffset processStart = DateTimeOffset.UnixEpoch;
        long managedEntryTimestamp = clock.GetTimestamp();
        clock.Advance(TimeSpan.FromMilliseconds(250));
        long bootstrapTimestamp = clock.GetTimestamp();
        clock.Advance(TimeSpan.FromMilliseconds(100));

        var timing = new StartupTiming(processStart,
            processStart.AddMilliseconds(450), managedEntryTimestamp, clock);
        timing.Mark("BootstrapEntered", bootstrapTimestamp);
        clock.Advance(TimeSpan.FromMilliseconds(200));
        timing.Mark("UiStartupEntered");

        StartupTimingMark[] marks = timing.GetSnapshot();
        Assert.Equal(TimeSpan.Zero, marks[0].ManagedElapsed);
        Assert.Equal(TimeSpan.FromMilliseconds(450), marks[0].ProcessElapsed);
        Assert.Equal(TimeSpan.FromMilliseconds(250), marks[1].ManagedElapsed);
        Assert.Equal(TimeSpan.FromMilliseconds(700), marks[1].ProcessElapsed);
        Assert.Equal(TimeSpan.FromMilliseconds(550), marks[2].ManagedElapsed);
        Assert.Equal(TimeSpan.FromMilliseconds(1000), marks[2].ProcessElapsed);
    }

    [Fact]
    public void Timings_IncludeRuntimeStartupAndDistinguishFirstPaintFromReady()
    {
        var clock = new ManualClock();
        DateTimeOffset processStart = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var timing = new StartupTiming(processStart,
            processStart.AddMilliseconds(450), clock.GetTimestamp(), clock);

        clock.Advance(TimeSpan.FromMilliseconds(250));
        timing.Mark("MainWindowPainted");
        clock.Advance(TimeSpan.FromSeconds(3));
        timing.Mark("BothPanesReady");

        StartupTimingMark[] marks = timing.GetSnapshot();
        Assert.Equal(TimeSpan.FromMilliseconds(450), marks[0].ProcessElapsed);
        Assert.Equal(TimeSpan.Zero, marks[0].ManagedElapsed);
        Assert.Equal(TimeSpan.FromMilliseconds(700), marks[1].ProcessElapsed);
        Assert.Equal(TimeSpan.FromMilliseconds(250), marks[1].ManagedElapsed);
        Assert.Equal(TimeSpan.FromMilliseconds(3700), marks[2].ProcessElapsed);
    }

    [Fact]
    public void Snapshot_PreservesFirstObservationAndDoesNotChangeAfterCapture()
    {
        var clock = new ManualClock();
        var timing = new StartupTiming(DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch, clock.GetTimestamp(), clock);
        clock.Advance(TimeSpan.FromSeconds(1));
        timing.Mark("MainWindowPainted");
        StartupTimingMark[] captured = timing.GetSnapshot();
        clock.Advance(TimeSpan.FromSeconds(2));
        timing.Mark("MainWindowPainted");
        timing.Mark("BothPanesReady");

        Assert.Equal(2, captured.Length);
        Assert.Equal(TimeSpan.FromSeconds(1), captured[1].ProcessElapsed);
        Assert.Equal(3, timing.GetSnapshot().Length);
        Assert.Equal(TimeSpan.FromSeconds(1),
            timing.GetSnapshot()[1].ProcessElapsed);
    }

    [Fact]
    public void ClockCorrection_DoesNotProduceNegativeRuntimeStartup()
    {
        var clock = new ManualClock();
        var timing = new StartupTiming(DateTimeOffset.UnixEpoch.AddSeconds(1),
            DateTimeOffset.UnixEpoch, clock.GetTimestamp(), clock);
        Assert.Equal(TimeSpan.Zero, timing.GetSnapshot()[0].ProcessElapsed);
    }

    private sealed class ManualClock : TimeProvider
    {
        private long _timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _timestamp;
        internal void Advance(TimeSpan elapsed) => _timestamp += elapsed.Ticks;
    }
}
