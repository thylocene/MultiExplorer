namespace MultiExplorer;

/// <summary>
/// Records optional in-memory milestones for startup regression tests.
/// Normal application launches do not create a recorder or write timing logs.
/// </summary>
internal sealed class StartupTiming
{
    private readonly object _gate = new();
    private readonly List<StartupTimingMark> _marks = [];
    private readonly TimeProvider _clock;
    private readonly long _managedEntryTimestamp;
    private readonly TimeSpan _beforeManagedEntry;

    internal StartupTiming(DateTimeOffset processStartedUtc,
        DateTimeOffset managedEntryUtc, long managedEntryTimestamp,
        TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
        _managedEntryTimestamp = managedEntryTimestamp;
        _beforeManagedEntry = managedEntryUtc > processStartedUtc
            ? managedEntryUtc - processStartedUtc
            : TimeSpan.Zero;
        _marks.Add(new StartupTimingMark("ManagedMainEntered",
            _beforeManagedEntry, TimeSpan.Zero));
    }

    internal void Mark(string stage) => Mark(stage, _clock.GetTimestamp());

    internal void Mark(string stage, long timestamp)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stage);
        lock (_gate)
        {
            // Presentation and completion can both be reached from timeout and
            // readiness callbacks. Keep the first observation of each stage.
            if (_marks.Any(mark => mark.Stage == stage)) return;
            TimeSpan managedElapsed = _clock.GetElapsedTime(
                _managedEntryTimestamp, timestamp);
            _marks.Add(new StartupTimingMark(stage,
                _beforeManagedEntry + managedElapsed, managedElapsed));
        }
    }

    internal StartupTimingMark[] GetSnapshot()
    {
        lock (_gate) return [.. _marks];
    }
}

internal readonly record struct StartupTimingMark(
    string Stage, TimeSpan ProcessElapsed, TimeSpan ManagedElapsed);
