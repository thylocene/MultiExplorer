namespace MultiExplorer;

public partial class MainForm
{
    private bool _preparingBrowsersForExit;
    private bool _browsersPreparedForExit;
    internal bool BrowserShutdownTimedOut { get; private set; }

    private async Task CloseAfterBrowserShutdownAsync()
    {
        try
        {
            BrowserShutdownTimedOut = false;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            Task browserCleanup = Task.WhenAll(_leftPanel.PrepareForDisposalAsync(detachNativeWindows: true),
                _rightPanel.PrepareForDisposalAsync(detachNativeWindows: true));
            // Never destroy UI parents while native children are still attached.
            // Once detached, an external Shell notification service must not
            // prevent the application's process from exiting indefinitely.
            try
            {
                await Task.WhenAll(_leftPanel.WaitForBrowserWindowsDetachedAsync(),
                    _rightPanel.WaitForBrowserWindowsDetachedAsync()).WaitAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                BrowserShutdownTimedOut = true;
                RecoverFromBrowserShutdown();
                AppLog.Warn(null, nameof(CloseAfterBrowserShutdownAsync),
                    "Closing was cancelled because a Windows folder view is busy. You can keep working or try closing again.");
                return;
            }
            Enabled = false;
            try { await browserCleanup.WaitAsync(timeout.Token); }
            catch (OperationCanceledException ex) when (timeout.IsCancellationRequested)
            {
                BrowserShutdownTimedOut = true;
                AppLog.Warn(ex, nameof(CloseAfterBrowserShutdownAsync),
                    "Windows Shell did not finish releasing the detached folder views; continuing application exit.");
            }
            try { await ShutdownFileViewersAsync(); }
            catch (Exception ex)
            { AppLog.Warn(ex, nameof(CloseAfterBrowserShutdownAsync), "Viewer cleanup finished with an error; continuing application exit."); }
            if (IsDisposed || Disposing || !IsHandleCreated) return;
            BeginInvoke((MethodInvoker)(() =>
            {
                if (IsDisposed || Disposing) return;
                _browsersPreparedForExit = true;
                _forceClose = true;
                Close();
            }));
        }
        catch (Exception ex)
        {
            AppLog.Warn(ex, nameof(CloseAfterBrowserShutdownAsync), "Could not finish closing the folder views.");
            if (!IsDisposed && !Disposing && IsHandleCreated)
            {
                try
                {
                    BeginInvoke((MethodInvoker)(() =>
                    {
                        RecoverFromBrowserShutdown();
                    }));
                }
                catch (InvalidOperationException closed)
                {
                    AppLog.Debug(closed, nameof(CloseAfterBrowserShutdownAsync), "The window closed before shutdown recovery could be posted.");
                }
            }
        }
    }

    private void RecoverFromBrowserShutdown()
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired) { BeginInvoke((Action)RecoverFromBrowserShutdown); return; }
        _leftPanel.CancelDisposalPreparation();
        _rightPanel.CancelDisposalPreparation();
        _preparingBrowsersForExit = false;
        _skipOperationPrompt = false;
        _forceClose = false;
        _exitWhenOperationsComplete = false;
        Enabled = true;
        if (_explorerPanelsLaunched && !_isInSystemTray) _pathPollTimer.Start();
    }
}
