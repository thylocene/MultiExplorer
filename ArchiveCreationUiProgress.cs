namespace MultiExplorer;

internal sealed class ArchiveCreationUiProgress(Control owner, Action<ArchiveCreationProgress> apply)
    : CoalescingUiProgress<ArchiveCreationProgress>(owner, apply)
{ }

internal class CoalescingUiProgress<T> : IProgress<T> where T : class
{
    private readonly Control _owner;
    private readonly Action<T> _apply;
    private T? _latest;
    private int _scheduled;

    internal CoalescingUiProgress(Control owner, Action<T> apply)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(apply);
        _owner = owner;
        _apply = apply;
    }

    public void Report(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (_owner.IsDisposed || _owner.Disposing || !_owner.IsHandleCreated) return;
        Volatile.Write(ref _latest, value);
        if (Interlocked.CompareExchange(ref _scheduled, 1, 0) != 0) return;
        try { _owner.BeginInvoke((MethodInvoker)Drain); }
        catch (InvalidOperationException ex)
        {
            Interlocked.Exchange(ref _scheduled, 0);
            AppLog.Debug(ex, nameof(CoalescingUiProgress<T>), "The archive window closed before its progress update.");
        }
    }

    private void Drain()
    {
        Interlocked.Exchange(ref _scheduled, 0);
        if (Interlocked.Exchange(ref _latest, null) is { } value && !_owner.IsDisposed && !_owner.Disposing)
            _apply(value);
    }
}
