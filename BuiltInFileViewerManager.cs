namespace MultiExplorer;

/// <summary>Reuses one warm viewer and owns additional windows until their cleanup completes.</summary>
internal sealed class BuiltInFileViewerManager : IBuiltInFileViewer
{
    private readonly Func<bool> _allowMultipleWindows;
    private readonly Func<BundledFileViewerSession> _createSession;
    private readonly BundledFileViewerSession _primary;
    private readonly object _gate = new();
    private readonly HashSet<BundledFileViewerSession> _sessions = [];
    private readonly TaskCompletionSource _disposalCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _disposalStarted;

    internal BuiltInFileViewerManager(Func<bool> allowMultipleWindows,
        Func<BundledFileViewerSession> createSession)
    {
        ArgumentNullException.ThrowIfNull(allowMultipleWindows);
        ArgumentNullException.ThrowIfNull(createSession);
        _allowMultipleWindows = allowMultipleWindows;
        _createSession = createSession;
        _primary = createSession();
        _sessions.Add(_primary);
    }

    public async Task ToggleAsync(Control owner, string path, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellationToken.ThrowIfCancellationRequested();
        if (owner.IsDisposed || owner.Disposing) return;
        if (owner.InvokeRequired) throw new InvalidOperationException("Previews must be requested on the UI thread.");

        BundledFileViewerSession session;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposalStarted != 0, this);
            session = _allowMultipleWindows() && _primary.PreviewWindow is { IsDisposed: false }
                ? _createSession() : _primary;
            if (!ReferenceEquals(session, _primary))
            {
                session.Closed += AdditionalViewerClosed;
                _sessions.Add(session);
            }
        }
        try { await session.ToggleAsync(owner, path, cancellationToken); }
        finally
        {
            if (!ReferenceEquals(session, _primary) && session.PreviewWindow is null)
                await RetireAsync(session);
        }
    }

    public Task PrepareAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposalStarted) != 0, this);
        return _primary.PrepareAsync(cancellationToken);
    }

    public void ApplyTheme()
    {
        foreach (BundledFileViewerSession session in Snapshot()) session.ApplyTheme();
    }

    public void Close()
    {
        foreach (BundledFileViewerSession session in Snapshot())
        {
            if (ReferenceEquals(session, _primary)) session.Close();
            else _ = RetireAsync(session);
        }
    }

    private void AdditionalViewerClosed(object? sender, EventArgs e)
    {
        if (sender is BundledFileViewerSession session) _ = RetireAsync(session);
    }

    private async Task RetireAsync(BundledFileViewerSession session)
    {
        session.Closed -= AdditionalViewerClosed;
        try { await session.DisposeAsync(); }
        catch (Exception ex) { AppLog.Warn(ex, nameof(BuiltInFileViewerManager), "Could not clean up an additional viewer."); }
        finally { lock (_gate) _sessions.Remove(session); }
    }

    private BundledFileViewerSession[] Snapshot()
    {
        lock (_gate) return [.. _sessions];
    }

    public void Dispose() => _ = DisposeAsync();

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposalStarted, 1) == 0) _ = FinishDisposalAsync();
        return new(_disposalCompleted.Task);
    }

    private async Task FinishDisposalAsync()
    {
        try
        {
            BundledFileViewerSession[] sessions = Snapshot();
            foreach (BundledFileViewerSession session in sessions) session.Closed -= AdditionalViewerClosed;
            await Task.WhenAll(sessions.Select(session => session.DisposeAsync().AsTask()));
            lock (_gate) _sessions.Clear();
            _disposalCompleted.TrySetResult();
        }
        catch (Exception ex)
        {
            AppLog.Warn(ex, nameof(BuiltInFileViewerManager), "Could not finish viewer-window cleanup.");
            _disposalCompleted.TrySetException(ex);
        }
    }
}
