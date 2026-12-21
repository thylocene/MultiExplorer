namespace MultiExplorer;

public sealed partial class PanelView
{
    private readonly ArchiveCreationPreferences? _archivePreferences;
    private readonly IArchiveCreationService _archiveCreationService;
    private readonly ArchiveOperationManager? _archiveOperations;
    private bool _continueArchivesAfterDisposal;
    private ArchiveErrorNotifier? _archiveNotifier;
    private CancellationTokenSource? _quickArchiveCancellation;
    private ArchiveExtractionProgressForm? _quickArchiveProgress;

    internal void ContinueArchivesAfterMainWindowCloses() => _continueArchivesAfterDisposal = true;

    internal void SetArchiveNotifier(ArchiveErrorNotifier notifier)
    {
        ArgumentNullException.ThrowIfNull(notifier);
        _archiveNotifier = notifier;
    }

    internal bool RequestCreateArchive(IReadOnlyList<string> paths, ArchiveCreationFormat format,
        bool additionalOptions, string? currentFolder = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        string[] sources = paths.ToArray();
        // Let the native popup and its Shell COM objects close first. Capture
        // both the selection and destination before the user can change tabs.
        BeginInvoke((MethodInvoker)(async () =>
        {
            try
            {
                if (IsDisposed || Disposing) return;
                if (additionalOptions)
                {
                    var dialog = new ArchiveCreateDialog(sources, _archiveCreationService,
                        format, preferences: _archivePreferences, archiveOperations: _archiveOperations);
                    IWin32Window owner = FindForm() is { } form ? form : this;
                    dialog.FormClosed += ArchiveOptions_FormClosed;
                    try
                    {
                        dialog.Show(owner);
                        // Centre on the requesting window, then give compression its
                        // own taskbar and lifetime rather than native ownership.
                        dialog.Owner = null;
                    }
                    catch
                    {
                        dialog.Dispose();
                        throw;
                    }
                }
                else
                    await CreateQuickArchiveAsync(sources, format, currentFolder);
            }
            catch (Exception ex)
            {
                // Don't log here - CreateQuickArchiveAsync handles errors with toast notifications
                // Quick commands remain non-modal; the application's status
                // message and log report failures without opening a dialog.
                if (additionalOptions && !IsDisposed && !Disposing)
                    MessageBox.Show(this, ex.Message, "Unable to create archive", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }));
        return true;
    }

    private void ArchiveOptions_FormClosed(object? sender, FormClosedEventArgs e)
    {
        if (sender is ArchiveCreateDialog { DialogResult: DialogResult.OK, CreatedArchivePath: { } created })
            RefreshAfterArchiveCreation(created);
    }

    private async Task CreateQuickArchiveAsync(string[] sources, ArchiveCreationFormat format, string? currentFolder)
    {
        if (_quickArchiveCancellation is not null)
        {
            AppLog.Warn(null, "Create archive", "An archive is already being created in this pane. Wait or click its progress text to cancel.");
            return;
        }
        string previousStatus = _itemCountLabel.Text ?? string.Empty;
        
        // Get the owner form NOW before anything async happens
        Form? ownerForm = FindForm();
        if (ownerForm == null || ownerForm.IsDisposed)
        {
            AppLog.Debug(null, "Create archive", "Cannot show archive dialog - owner form not available");
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _quickArchiveCancellation = cancellation;
        
        var window = new ArchiveExtractionProgressForm(
            sources.Length == 1 ? sources[0] : $"{sources.Length:N0} selected items",
            currentFolder ?? Path.GetDirectoryName(sources[0]) ?? "Preparing destination…",
            cancellation.Cancel, compressing: true);
        _quickArchiveProgress = window;
        window.CreationProgressUpdated += (_, update) => UpdateQuickArchiveProgress(cancellation, update.Message);
        using var operation = _archiveOperations?.Start("Compressing: " + string.Join(", ", sources), cancellation.Cancel);
        string summary = "Compression cancelled.";
        try
        {
            window.Show(ownerForm);
            window.Owner = null;
            _itemCountLabel.IsLink = true;
            _itemCountLabel.LinkColor = ThemeManager.Text;
            _itemCountLabel.ActiveLinkColor = ThemeManager.Text;
            UpdateQuickArchiveProgress(cancellation, "Preparing archive…");
            ArchiveCreationOptions options = ArchiveCreationOptions.Default(format);
            bool appendDateTime = _archivePreferences?.AppendDateTime ?? true;
            // Quick commands never read or update ArchiveLastOutputFolder.
            string destination = await Task.Run(() => ArchiveCreationService.SuggestQuickDestination(
                sources, options, cancellation.Token, currentFolder, appendDateTime: appendDateTime), cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (!window.IsDisposed) window.SetDestination(destination);
            var errors = await _archiveCreationService.CreateAsync(sources, destination, options,
                overwrite: false, window, cancellation.Token);
            
            // Log errors if any occurred
            if (errors?.HasErrors == true)
            {
                AppLog.Debug(null, "Create archive", errors.GetDetailsForLog());
                summary = "Archive creation failed";
                // Show error toast notification
                if (_archiveNotifier is not null)
                    await _archiveNotifier.ShowErrorNotificationAsync(errors);
                if (ownerForm.IsDisposed && !window.IsDisposed)
                {
                    if (window.WindowState == FormWindowState.Minimized) window.WindowState = FormWindowState.Normal;
                    using var details = new OperationErrorSummaryForm(errors, "Archive creation", AppLog.OpenLogFile);
                    details.ShowDialog(window);
                }
            }
            else
            {
                summary = "Created " + Path.GetFileName(destination);
                // Show success toast notification
                if (_archiveNotifier is not null && !string.IsNullOrEmpty(destination))
                    await _archiveNotifier.ShowSuccessNotificationAsync(destination);
            }
            
            RefreshAfterArchiveCreation(destination);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // The writer removes incomplete output and keeps the source files.
        }
        catch (Exception ex)
        {
            summary = "Unable to create archive";
            // Show simple error message box to user - use the stored ownerForm
            if (!window.IsDisposed)
            {
                if (window.WindowState == FormWindowState.Minimized) window.WindowState = FormWindowState.Normal;
                MessageBox.Show(
                    window,
                    ex.Message,
                    "Archive Creation Failed",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
        }
        finally
        {
            if (!window.IsDisposed)
            {
                bool hasError = summary.StartsWith("Unable to", StringComparison.Ordinal);
                window.Complete(summary, closeImmediately: !hasError);
            }
            _quickArchiveProgress = null;
            _quickArchiveCancellation = null;
            if (!IsDisposed && !Disposing)
            {
                _itemCountLabel.IsLink = false;
                if (ActiveHost is { } host)
                    UpdateItemCountStatus(host, _itemCounts.TryGetValue(host, out DirectoryItemCount count) ? count : null);
                else
                    _itemCountLabel.Text = previousStatus;
            }
        }
    }

    private void UpdateQuickArchiveProgress(CancellationTokenSource cancellation, string message)
    {
        if (IsDisposed || Disposing || !ReferenceEquals(_quickArchiveCancellation, cancellation)) return;
        if (InvokeRequired)
        {
            BeginInvoke((MethodInvoker)(() => UpdateQuickArchiveProgress(cancellation, message)));
            return;
        }
        if (!cancellation.IsCancellationRequested)
            _itemCountLabel.Text = message + " Click to cancel.";
    }

    private void OnArchiveProgressClicked(object? sender, EventArgs e)
    {
        if (_quickArchiveCancellation is not { } cancellation) return;
        cancellation.Cancel();
        _itemCountLabel.Text = "Cancelling archive…";
    }

    private void RefreshAfterArchiveCreation(string path)
    {
        string folder = Path.GetDirectoryName(path)!;
        DirectorySnapshotCache.Invalidate(folder);
        if (!IsDisposed && !Disposing && string.Equals(CurrentPath(), folder, StringComparison.OrdinalIgnoreCase))
        {
            RefreshManagedDetailsView(force: true);
            ActiveHost?.RefreshItemCountStatus(force: true);
        }
    }
}
