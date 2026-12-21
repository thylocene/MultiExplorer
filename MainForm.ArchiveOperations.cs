namespace MultiExplorer;

public partial class MainForm
{
    private readonly ArchiveOperationManager _archiveOperations;
    private int ActiveOperationCount => _operations.ActiveCount + _archiveOperations.ActiveCount;

    internal Task ShutdownForApplicationExitAsync() =>
        Task.WhenAll(ShutdownFileViewersAsync(), _archiveOperations.WaitForIdleAsync());

    private void SaveArchivePreferences(AppSettings settings)
    {
        if (IsDisposed || Disposing)
        {
            // A new main instance may now own the settings. Merge only the
            // completed archive's preference instead of saving the old snapshot.
            AppSettings latest = SettingsManager.Load();
            latest.ArchiveLastOutputFolder = settings.ArchiveLastOutputFolder;
            _saveSettings(latest);
            return;
        }
        _saveSettings(settings);
    }

    private string DescribeActiveWork() => string.Join(Environment.NewLine,
        new[] { _operations.DescribeActiveOperations(), _archiveOperations.DescribeActiveOperations() }
            .Where(description => !string.IsNullOrWhiteSpace(description)));

    private void OnArchiveOperationsChanged(object? sender, EventArgs e)
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired)
        {
            BeginInvoke((MethodInvoker)(() => OnArchiveOperationsChanged(sender, e)));
            return;
        }
        UpdateOperationTrayStatus();
        OnOperationsBecameIdle(sender, e);
    }
}
