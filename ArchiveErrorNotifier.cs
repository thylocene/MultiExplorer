namespace MultiExplorer;

/// <summary>Shows archive notifications on the window that owns the shared tray icon.</summary>
internal sealed class ArchiveErrorNotifier : IDisposable
{
    private readonly Control _owner;
    private readonly NotifyIcon _trayIcon;
    private readonly Func<bool> _keepIconVisible;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationToken _token;
    private int _generation;
    private int _disposed;

    internal ArchiveErrorNotifier(Control owner, NotifyIcon trayIcon, Func<bool> keepIconVisible)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(trayIcon);
        ArgumentNullException.ThrowIfNull(keepIconVisible);
        _owner = owner;
        _trayIcon = trayIcon;
        _keepIconVisible = keepIconVisible;
        _token = _lifetime.Token;
    }

    internal Task ShowSuccessNotificationAsync(string destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        string name = Path.GetFileName(destination);
        string? directory = Path.GetDirectoryName(destination);
        string message = destination.Length == 0 ? "Archive created successfully"
            : string.IsNullOrEmpty(directory) ? name : $"{name}\n{directory}";
        return ShowBalloonTipAsync("Archive Created", message, ToolTipIcon.Info);
    }

    internal Task ShowErrorNotificationAsync(OperationErrorAggregator errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (!errors.HasErrors) return Task.CompletedTask;
        var details = errors.GetDetailsForUser(maxItems: 1);
        string message = details.Count > 0 ? details[0].Reason : "Unknown error";
        if (errors.ErrorCount > 1) message += $" (+{errors.ErrorCount - 1} more)";
        return ShowBalloonTipAsync("Archive Creation Failed", message, ToolTipIcon.Warning);
    }

    private async Task ShowBalloonTipAsync(string title, string message, ToolTipIcon icon)
    {
        int generation = 0;
        try
        {
            await OnOwnerAsync(() =>
            {
                generation = ++_generation;
                _trayIcon.Visible = true;
            }).ConfigureAwait(false);
            await Task.Delay(100, _token).ConfigureAwait(false);
            await OnOwnerAsync(() =>
            {
                if (generation == _generation)
                    _trayIcon.ShowBalloonTip(10000, title, message, icon);
            }).ConfigureAwait(false);
            await Task.Delay(500, _token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_token.IsCancellationRequested)
        { AppLog.Debug(nameof(ArchiveErrorNotifier), "Archive notification stopped with its window."); }
        catch (Exception ex)
        { AppLog.Debug(ex, nameof(ArchiveErrorNotifier), "Could not display an archive notification."); }
        finally
        {
            try
            {
                await OnOwnerAsync(() =>
                {
                    // A newer notification owns its own completion. MainForm's
                    // current tray state decides whether this icon may disappear.
                    if (generation != 0 && generation == _generation)
                        _trayIcon.Visible = _keepIconVisible();
                }).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_token.IsCancellationRequested)
            { AppLog.Debug(nameof(ArchiveErrorNotifier), "Archive notification cleanup stopped with its window."); }
            catch (Exception ex)
            { AppLog.Debug(ex, nameof(ArchiveErrorNotifier), "Could not restore notification visibility."); }
        }
    }

    private async Task OnOwnerAsync(Action action)
    {
        if (_token.IsCancellationRequested || _owner.IsDisposed || _owner.Disposing
            || !_owner.IsHandleCreated) return;
        if (!_owner.InvokeRequired) { action(); return; }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _owner.BeginInvoke((MethodInvoker)(() =>
            {
                try
                {
                    if (!_token.IsCancellationRequested && !_owner.IsDisposed && !_owner.Disposing)
                        action();
                    completion.TrySetResult();
                }
                catch (Exception ex) { completion.TrySetException(ex); }
            }));
        }
        catch (InvalidOperationException) when (_owner.IsDisposed || _owner.Disposing || !_owner.IsHandleCreated)
        { return; }
        await completion.Task.WaitAsync(_token).ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
