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
            try { await ShutdownFileViewersAsync(); }
            catch (Exception ex)
            { AppLog.Warn(ex, nameof(CloseAfterBrowserShutdownAsync), "Viewer cleanup finished with an error; continuing application exit."); }
            Task browserCleanup = Task.WhenAll(_leftPanel.PrepareForDisposalAsync(detachNativeWindows: true),
                _rightPanel.PrepareForDisposalAsync(detachNativeWindows: true));
            // Never destroy UI parents while native children are still attached.
            // Once detached, an external Shell notification service must not
            // prevent the application's process from exiting indefinitely.
            await Task.WhenAll(_leftPanel.WaitForBrowserWindowsDetachedAsync(),
                _rightPanel.WaitForBrowserWindowsDetachedAsync());
            Enabled = false;
            try { await browserCleanup.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (TimeoutException ex)
            {
                BrowserShutdownTimedOut = true;
                AppLog.Warn(ex, nameof(CloseAfterBrowserShutdownAsync),
                    "Windows Shell did not finish releasing the detached folder views; continuing application exit.");
            }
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
                        _preparingBrowsersForExit = false;
                        _skipOperationPrompt = false;
                        Enabled = true;
                    }));
                }
                catch (InvalidOperationException closed)
                {
                    AppLog.Debug(closed, nameof(CloseAfterBrowserShutdownAsync), "The window closed before shutdown recovery could be posted.");
                }
            }
        }
    }
}
