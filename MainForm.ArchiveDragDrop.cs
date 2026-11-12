namespace MultiExplorer;

public partial class MainForm
{
    private void OnArchiveDropRequested(object? sender, ArchiveDropEventArgs e)
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired)
        {
            BeginInvoke((MethodInvoker)(() => OnArchiveDropRequested(sender, e)));
            return;
        }
        e.Updates = new ArchiveDropObserver(this);
        if (!_leftPanel.TryExtractArchiveDrop(e) && !_rightPanel.TryExtractArchiveDrop(e))
            AppLog.Warn(null, "Extract archive files", "The source archive was closed before the drop could be processed.");
    }

    private sealed class ArchiveDropObserver(MainForm owner) : IProgress<ArchiveDropUpdate>
    {
        private long _nextRefresh;
        private int _lastCompleted;

        public void Report(ArchiveDropUpdate value)
        {
            if (owner.IsDisposed || owner.Disposing || !owner.IsHandleCreated) return;
            try
            {
                owner.BeginInvoke((MethodInvoker)(() =>
                {
                    if (owner.IsDisposed || owner.Disposing) return;
                    if (!value.Finished && (value.Completed <= _lastCompleted || Environment.TickCount64 < _nextRefresh)) return;
                    _lastCompleted = value.Completed;
                    _nextRefresh = Environment.TickCount64 + 600;
                    owner._leftPanel.RefreshArchiveDestination(value.Destination);
                    owner._rightPanel.RefreshArchiveDestination(value.Destination);
                }));
            }
            catch (InvalidOperationException ex)
            {
                AppLog.Debug(ex, nameof(ArchiveDropObserver), "The application closed before the extracted files could be shown.");
            }
        }
    }
}
