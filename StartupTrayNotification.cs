namespace MultiExplorer;

/// <summary>Owns the startup greeting's lifetime on the tray icon's UI thread.</summary>
internal sealed class StartupTrayNotification : IDisposable
{
    internal const int DisplayDurationMilliseconds = 2000;
    private readonly NotifyIcon _trayIcon;
    private readonly System.Windows.Forms.Timer _timeout;
    private bool _pending;
    private bool _disposed;

    internal StartupTrayNotification(NotifyIcon trayIcon)
    {
        ArgumentNullException.ThrowIfNull(trayIcon);
        _trayIcon = trayIcon;
        _timeout = new System.Windows.Forms.Timer
        {
            Interval = DisplayDurationMilliseconds,
        };
        _timeout.Tick += OnTimeout;
        _trayIcon.BalloonTipShown += OnShown;
        _trayIcon.BalloonTipClosed += OnClosed;
    }

    internal void Show()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _pending = true;
        _trayIcon.ShowBalloonTip(
            DisplayDurationMilliseconds,
            "MultiExplorer",
            "MultiExplorer started with Windows and is running in the system tray.",
            ToolTipIcon.Info);
    }

    private void OnShown(object? sender, EventArgs e)
    {
        // Count visible time, including when Windows queues the greeting.
        if (_pending) _timeout.Start();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _pending = false;
        _timeout.Stop();
    }

    private void OnTimeout(object? sender, EventArgs e) => Dismiss();

    private void Dismiss()
    {
        _timeout.Stop();
        if (!_pending) return;
        _pending = false;
        if (!_trayIcon.Visible) return;

        // Windows Vista and later ignore ShowBalloonTip's timeout. NIF_INFO
        // with an empty native szInfo dismisses the balloon without removing
        // the tray icon. A NUL supplies that empty native string while satisfying
        // WinForms' nonempty managed-string validation.
        _trayIcon.ShowBalloonTip(0, string.Empty, "\0", ToolTipIcon.None);
    }

    public void Dispose()
    {
        if (_disposed) return;
        Dismiss();
        _trayIcon.BalloonTipShown -= OnShown;
        _trayIcon.BalloonTipClosed -= OnClosed;
        _timeout.Dispose();
        _disposed = true;
    }
}
