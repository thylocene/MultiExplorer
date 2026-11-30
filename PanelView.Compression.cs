namespace MultiExplorer;

public sealed partial class PanelView
{
    private readonly ArchiveCreationPreferences? _archivePreferences;
    private readonly IArchiveCreationService _archiveCreationService;
    private CancellationTokenSource? _quickArchiveCancellation;
    private ArchiveExtractionProgressForm? _quickArchiveProgress;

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
                    using var dialog = new ArchiveCreateDialog(sources, _archiveCreationService,
                        format, preferences: _archivePreferences);
                    IWin32Window owner = FindForm() is { } form ? form : this;
                    if (dialog.ShowDialog(owner) == DialogResult.OK && dialog.CreatedArchivePath is { } created)
                        RefreshAfterArchiveCreation(created);
                }
                else
                    await CreateQuickArchiveAsync(sources, format, currentFolder);
            }
            catch (Exception ex)
            {
                AppLog.Warn(ex, "Create archive");
                // Quick commands remain non-modal; the application's status
                // message and log report failures without opening a dialog.
                if (additionalOptions && !IsDisposed && !Disposing)
                    MessageBox.Show(this, ex.Message, "Unable to create archive", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }));
        return true;
    }

    private async Task CreateQuickArchiveAsync(string[] sources, ArchiveCreationFormat format, string? currentFolder)
    {
        if (_quickArchiveCancellation is not null)
        {
            AppLog.Warn(null, "Create archive", "An archive is already being created in this pane. Wait or click its progress text to cancel.");
            return;
        }
        using var cancellation = new CancellationTokenSource();
        _quickArchiveCancellation = cancellation;
        string previousStatus = _itemCountLabel.Text ?? string.Empty;
        var window = new ArchiveExtractionProgressForm(
            sources.Length == 1 ? sources[0] : $"{sources.Length:N0} selected items",
            currentFolder ?? Path.GetDirectoryName(sources[0]) ?? "Preparing destination…",
            cancellation.Cancel, compressing: true);
        _quickArchiveProgress = window;
        window.CreationProgressUpdated += (_, update) => UpdateQuickArchiveProgress(cancellation, update.Message);
        string summary = "Compression cancelled.";
        try
        {
            window.Show(FindForm() is { } owner ? owner : this);
            _itemCountLabel.IsLink = true;
            _itemCountLabel.LinkColor = ThemeManager.Text;
            _itemCountLabel.ActiveLinkColor = ThemeManager.Text;
            UpdateQuickArchiveProgress(cancellation, "Preparing archive…");
            ArchiveCreationOptions options = ArchiveCreationOptions.Default(format);
            bool appendDateTime = _archivePreferences?.AppendDateTime ?? true;
            // Quick commands never read or update ArchiveLastOutputFolder.
            string destination = await Task.Run(() => ArchiveCreationService.SuggestQuickDestination(
                sources, options, cancellation.Token, currentFolder, appendDateTime: appendDateTime), cancellation.Token).ConfigureAwait(false);
            cancellation.Token.ThrowIfCancellationRequested();
            await RunFilterUiAsync(() => window.SetDestination(destination)).ConfigureAwait(false);
            await _archiveCreationService.CreateAsync(sources, destination, options,
                overwrite: false, window, cancellation.Token).ConfigureAwait(false);
            summary = "Created " + Path.GetFileName(destination);
            await RunFilterUiAsync(() => RefreshAfterArchiveCreation(destination)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // The writer removes incomplete output and keeps the source files.
        }
        catch (Exception ex)
        {
            summary = "Unable to create archive: " + ex.Message;
            throw;
        }
        finally
        {
            await RunFilterUiAsync(() =>
            {
                window.Complete(summary);
                _quickArchiveProgress = null;
                _quickArchiveCancellation = null;
                _itemCountLabel.IsLink = false;
                if (ActiveHost is { } host)
                    UpdateItemCountStatus(host, _itemCounts.TryGetValue(host, out DirectoryItemCount count) ? count : null);
                else
                    _itemCountLabel.Text = previousStatus;
            }).ConfigureAwait(false);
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
