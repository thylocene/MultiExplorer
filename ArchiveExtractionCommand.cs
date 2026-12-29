namespace MultiExplorer;

/// <summary>Runs the Shell ZIP extraction command through the shared application dialogs.</summary>
internal sealed class ArchiveExtractionCommand
{
    private readonly Control _owner;
    private readonly Action<string> _openDestination;
    private readonly Func<ArchiveExtractDialog, DialogResult> _chooseDestination;
    private readonly Func<IProgress<ArchiveDropUpdate>>? _createUpdates;

    internal ArchiveExtractionCommand(Control owner, Action<string> openDestination,
        Func<IProgress<ArchiveDropUpdate>>? createUpdates = null,
        Func<ArchiveExtractDialog, DialogResult>? chooseDestination = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(openDestination);
        _owner = owner;
        _openDestination = openDestination;
        _createUpdates = createUpdates;
        _chooseDestination = chooseDestination ?? (dialog => dialog.ShowDialog(owner));
    }

    internal static bool CanHandle(string canonicalVerb, IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(canonicalVerb);
        ArgumentNullException.ThrowIfNull(paths);
        return canonicalVerb.Equals("extract", StringComparison.OrdinalIgnoreCase)
            && paths.Count == 1 && Path.GetExtension(paths[0]).Equals(".zip", StringComparison.OrdinalIgnoreCase)
            && !Directory.Exists(paths[0]);
    }

    internal async Task ExecuteAsync(string archive, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archive);
        cancellationToken.ThrowIfCancellationRequested();
        if (_owner.IsDisposed || _owner.Disposing) return;
        if (_owner.InvokeRequired) throw new InvalidOperationException("Archive extraction must start on the UI thread.");
        string suggested = Path.Combine(Path.GetDirectoryName(archive)!, Path.GetFileNameWithoutExtension(archive));
        using var dialog = new ArchiveExtractDialog(suggested, showCompletionOption: true);
        if (_chooseDestination(dialog) != DialogResult.OK) return;
        if (_owner.IsDisposed || _owner.Disposing) return;
        cancellationToken.ThrowIfCancellationRequested();
        string destination = dialog.Destination;
        bool showFolder = dialog.ShowExtractedFolder;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        EventHandler ownerClosed = (_, _) => cancellation.Cancel();
        _owner.Disposed += ownerClosed;
        ArchiveExtractionProgressForm? window = null;
        IProgress<ArchiveDropUpdate>? updates = null;
        string summary = "Extraction cancelled. Completed files have been kept.";
        try
        {
            updates = _createUpdates?.Invoke();
            window = new ArchiveExtractionProgressForm(archive, destination, cancellation.Cancel);
            window.ProgressUpdated += (_, progress) => updates?.Report(new(destination, progress.Completed, Finished: false));
            window.Show(_owner.FindForm());
            using var passwords = new ArchivePasswordSession(PromptForPassword);
            var reading = new CoalescingUiProgress<ArchiveLoadingProgress>(window, window.ShowReadingProgress);
            ArchiveCatalog catalog = await ArchiveCatalog.LoadAsync(archive, cancellation.Token, passwords, reading);
            cancellation.Token.ThrowIfCancellationRequested();
            ArchiveExtractionResult result = await catalog.ExtractAsync(destination, string.Empty,
                null, dialog.Overwrite, window, cancellation.Token, passwords);
            DirectorySnapshotCache.Invalidate(destination);
            summary = $"Extracted {result.Extracted:N0} files; skipped {result.Skipped:N0} existing files.";
            if (showFolder && !_owner.IsDisposed && !_owner.Disposing) _openDestination(destination);
        }
        catch (OperationCanceledException)
        { AppLog.Debug(nameof(ArchiveExtractionCommand), "ZIP extraction was cancelled."); }
        catch (Exception error)
        {
            summary = "Extraction failed. Completed files have been kept.";
            AppLog.Warn(error, nameof(ArchiveExtractionCommand), "Could not extract the ZIP archive.");
            if (!_owner.IsDisposed && !_owner.Disposing)
            {
                if (window is { IsDisposed: false, WindowState: FormWindowState.Minimized })
                    window.WindowState = FormWindowState.Normal;
                MessageBox.Show(window is { IsDisposed: false } ? window : _owner,
                    error.Message, "Unable to extract the archive", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        finally
        {
            _owner.Disposed -= ownerClosed;
            updates?.Report(new(destination, 0, Finished: true));
            if (window is { IsDisposed: false })
                window.Complete(summary, closeImmediately: _owner.IsDisposed || _owner.Disposing);
        }

        string? PromptForPassword(ArchivePasswordException error)
        {
            if (_owner.IsDisposed || _owner.Disposing || cancellation.IsCancellationRequested) return null;
            if (_owner.InvokeRequired) return (string?)_owner.Invoke(() => PromptForPassword(error));
            using var password = new ArchivePasswordDialog(archive, error.PasswordRejected);
            return password.ShowDialog(window) == DialogResult.OK ? password.Password : null;
        }
    }
}
