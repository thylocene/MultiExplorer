namespace MultiExplorer;

internal sealed partial class ArchiveBrowserControl
{
    private readonly Guid _dragSourceId = Guid.NewGuid();
    private readonly Func<int, string, DialogResult>? _confirmDropOverwrite;
    private readonly Func<IProgress<ArchiveDropUpdate>>? _createExtractionUpdates;
    private ArchiveExtractionProgressForm? _dropProgressForm;

    internal ArchiveDragSelection? CaptureDragSelection() => IsBusy || SelectionCount == 0 ? null
        : new(_dragSourceId, ArchivePath, _folder,
            lvEntries.SelectedIndices.Cast<int>().Select(index => _rows[index].Path).ToArray());

    private void lvEntries_ItemDrag(object? sender, ItemDragEventArgs e)
    {
        try
        {
            if (e.Button != MouseButtons.Left || CaptureDragSelection() is not { } selection) return;
            lvEntries.DoDragDrop(ArchiveDragData.Create(selection), DragDropEffects.Copy);
        }
        catch (Exception ex) { ShowError("Unable to drag the archive selection", ex); }
    }

    internal bool TryExtractDrop(ArchiveDropEventArgs request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Selection.SourceId != _dragSourceId
            || !string.Equals(request.Selection.ArchivePath, ArchivePath, StringComparison.OrdinalIgnoreCase))
            return false;
        if (IsBusy || IsDisposed || Disposing) return true;
        _ = ExtractDropAsync(request);
        return true;
    }

    internal Task ExtractDropAsync(ArchiveDropEventArgs request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ExtractWithProgressAsync(request.Destination, request.Selection.Folder,
            request.Selection.Entries, overwrite: null, request.Updates);
    }

    internal Task ExtractFilesAsync(string destination, bool all, bool overwrite)
    {
        if (IsBusy) return Task.CompletedTask;
        string[]? selected = all ? null
            : lvEntries.SelectedIndices.Cast<int>().Select(index => _rows[index].Path).ToArray();
        return selected is { Length: 0 } ? Task.CompletedTask
            : ExtractWithProgressAsync(destination, all ? string.Empty : _folder, selected,
                overwrite, _createExtractionUpdates?.Invoke());
    }

    private async Task ExtractWithProgressAsync(string destination, string folder, string[]? selected,
        bool? overwrite, IProgress<ArchiveDropUpdate>? updates)
    {
        CancellationToken lifetimeToken = _lifetime.Token;
        CancellationTokenSource? operation = null;
        ArchiveExtractionProgressForm? window = null;
        string summary = "Extraction finished.";
        string? completedStatus = null;
        try
        {
            _ = Handle;
            StartOperation();
            operation = _operation;
            window = new ArchiveExtractionProgressForm(ArchivePath, destination, operation!.Cancel);
            _dropProgressForm = window;
            window.ProgressUpdated += (_, value) =>
            {
                if (!IsDisposed && !Disposing)
                    SetStatus($"Extracting {value.Completed:N0}/{value.Total:N0}: {value.Name}");
                updates?.Report(new(destination, value.Completed, Finished: false));
            };
            window.Show(FindForm());
            SetStatus("Preparing archive extraction…");
            ArchiveCatalog catalog = _catalog ?? throw new InvalidOperationException("The archive is not ready.");
            CancellationToken token = _operation!.Token;
            int conflicts = overwrite.HasValue ? 0 : await catalog.CountDropConflictsAsync(destination,
                folder, selected!, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (IsDisposed || Disposing) return;
            bool replace = overwrite ?? false;
            if (conflicts > 0)
            {
                DialogResult choice = DialogResult.Cancel;
                await RunArchiveUiAsync(() => choice = _confirmDropOverwrite?.Invoke(conflicts, destination)
                    ?? MessageBox.Show(window,
                        $"{conflicts:N0} file(s) already exist in:\n{destination}\n\n"
                        + "Replace these files? Yes replaces all; No keeps the existing files; Cancel stops extraction.",
                        "Extract archive files", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question,
                        MessageBoxDefaultButton.Button2, dangerResult: DialogResult.Yes), lifetimeToken).ConfigureAwait(false);
                if (choice == DialogResult.Cancel) { summary = "Extraction cancelled."; SetStatus(summary); return; }
                replace = choice == DialogResult.Yes;
            }
            ArchiveExtractionResult result = await catalog.ExtractAsync(destination,
                folder, selected, replace, window, token, _passwords).ConfigureAwait(false);
            DirectorySnapshotCache.Invalidate(destination);
            summary = $"Extracted {result.Extracted:N0} files; skipped {result.Skipped:N0} existing files.";
            completedStatus = summary + $" Destination: {destination}";
        }
        catch (OperationCanceledException) { summary = "Extraction cancelled. Completed files have been kept."; SetStatus(summary); }
        catch (Exception ex)
        {
            summary = "Extraction failed. Completed files have been kept.";
            if (lifetimeToken.IsCancellationRequested) return;
            await RunArchiveUiAsync(() => ShowError("Unable to extract archive files", ex),
                lifetimeToken).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                await RunArchiveUiAsync(() =>
                {
                    window?.Complete(summary);
                    SetStatus(completedStatus ?? summary);
                    if (ReferenceEquals(_dropProgressForm, window)) _dropProgressForm = null;
                    if (ReferenceEquals(operation, _operation)) FinishOperation();
                }, lifetimeToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { operation?.Dispose(); }
            finally
            {
                if (IsDisposed || Disposing)
                {
                    Interlocked.CompareExchange(ref _operation, null, operation);
                    operation?.Dispose();
                }
                // Stop the window's timer updates before notifying observers that
                // extraction is finished, including when an observer pumps messages.
                updates?.Report(new(destination, 0, Finished: true));
            }
        }
    }

    private Task RunArchiveUiAsync(Action action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (IsDisposed || Disposing) return Task.CompletedTask;
        cancellationToken.ThrowIfCancellationRequested();
        if (!InvokeRequired) { action(); return Task.CompletedTask; }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            BeginInvoke((MethodInvoker)(() =>
            {
                try
                {
                    if (!IsDisposed && !Disposing && !cancellationToken.IsCancellationRequested) action();
                    completion.TrySetResult();
                }
                catch (Exception ex) { completion.TrySetException(ex); }
            }));
        }
        catch (InvalidOperationException ex)
        {
            AppLog.Debug(ex, nameof(RunArchiveUiAsync), "The archive view closed before its update was posted.");
            completion.TrySetResult();
        }
        return completion.Task.WaitAsync(cancellationToken);
    }
}
