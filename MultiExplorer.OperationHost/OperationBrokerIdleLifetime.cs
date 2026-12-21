namespace MultiExplorer;

internal sealed class OperationBrokerIdleLifetime(TimeSpan? timeout, TimeProvider clock)
{
    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private long? _idleSince;

    internal bool Observe(bool hasWork) => Observe(hasWork, releaseRequested: false);

    /// <summary>
    /// Reports whether the broker should exit. A release request ends the reuse
    /// window immediately, but never while the queue still has work.
    /// </summary>
    internal bool Observe(bool hasWork, bool releaseRequested)
    {
        if (hasWork)
        {
            _idleSince = null;
            return false;
        }
        long now = _clock.GetTimestamp();
        _idleSince ??= now;
        return releaseRequested
            || timeout is { } duration && _clock.GetElapsedTime(_idleSince.Value, now) >= duration;
    }
}
