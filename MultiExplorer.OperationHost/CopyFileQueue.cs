namespace MultiExplorer;

/// <summary>
/// Bounded lookahead for mixed file sizes. A large-file slot is reserved before
/// dequeueing, so workers waiting for large transfers never strand small files.
/// </summary>
internal sealed class CopyFileQueue<T>(int capacity, int maximumLargeFiles)
{
    private readonly object _gate = new();
    private readonly Queue<T> _small = new();
    private readonly Queue<T> _large = new();
    private TaskCompletionSource? _changed;
    private int _activeLarge;
    private bool _preferLarge = true;
    private bool _completed;

    internal async ValueTask WriteAsync(T item, bool large, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Task changed;
            lock (_gate)
            {
                if (_completed) throw new InvalidOperationException("The copy queue is complete.");
                if (_small.Count + _large.Count < capacity)
                {
                    (large ? _large : _small).Enqueue(item);
                    Signal();
                    return;
                }
                changed = (_changed ??= NewSignal()).Task;
            }
            await changed.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    internal async ValueTask<Entry?> ReadAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Task changed;
            lock (_gate)
            {
                bool canReadLarge = _large.Count > 0 && _activeLarge < maximumLargeFiles;
                bool large = canReadLarge && (_preferLarge || _small.Count == 0);
                if (large || _small.Count > 0)
                {
                    T item = (large ? _large : _small).Dequeue();
                    if (large) _activeLarge++;
                    _preferLarge = !large;
                    Signal();
                    return new(item, large);
                }
                if (_completed && _large.Count == 0) return null;
                changed = (_changed ??= NewSignal()).Task;
            }
            await changed.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    internal void CompleteItem(Entry entry)
    {
        if (!entry.Large) return;
        lock (_gate)
        {
            _activeLarge--;
            Signal();
        }
    }

    internal void Complete()
    {
        lock (_gate)
        {
            _completed = true;
            Signal();
        }
    }

    private void Signal()
    {
        TaskCompletionSource? previous = _changed;
        _changed = null;
        previous?.TrySetResult();
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal readonly record struct Entry(T Item, bool Large);
}
