namespace MultiExplorer;

/// <summary>Tracks compression lifetimes on the application UI thread, independently of panes.</summary>
internal sealed class ArchiveOperationManager
{
    private readonly Dictionary<Guid, (string Description, Action Cancel)> _active = [];
    private TaskCompletionSource? _idle;

    internal event EventHandler? OperationsChanged;
    internal int ActiveCount => _active.Count;
    internal bool AcceptingNewOperations { get; private set; } = true;

    internal void StopAcceptingNewOperations() => AcceptingNewOperations = false;

    internal IDisposable Start(string description, Action cancel)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(cancel);
        if (!AcceptingNewOperations)
            throw new InvalidOperationException("Reopen MultiExplorer to start another archive.");
        if (_active.Count == 0) _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Guid id = Guid.NewGuid();
        _active.Add(id, (description, cancel));
        OperationsChanged?.Invoke(this, EventArgs.Empty);
        return new Registration(this, id);
    }

    internal string DescribeActiveOperations() =>
        string.Join(Environment.NewLine, _active.Values.Select(operation => operation.Description));

    internal Task WaitForIdleAsync(CancellationToken cancellationToken = default) =>
        (_idle?.Task ?? Task.CompletedTask).WaitAsync(cancellationToken);

    internal void CancelAll()
    {
        foreach (var operation in _active.Values.ToArray())
        {
            try { operation.Cancel(); }
            catch (Exception ex) when (ex is AggregateException or ObjectDisposedException)
            { AppLog.Warn(ex, nameof(ArchiveOperationManager), "Could not request compression cancellation."); }
        }
    }

    private void Complete(Guid id)
    {
        if (!_active.Remove(id)) return;
        if (_active.Count == 0) _idle?.TrySetResult();
        OperationsChanged?.Invoke(this, EventArgs.Empty);
    }

    private sealed class Registration(ArchiveOperationManager manager, Guid id) : IDisposable
    {
        private ArchiveOperationManager? _manager = manager;
        public void Dispose() => Interlocked.Exchange(ref _manager, null)?.Complete(id);
    }
}
