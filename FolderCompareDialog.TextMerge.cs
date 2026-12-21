namespace MultiExplorer;

internal sealed partial class FolderCompareDialog
{
    private static bool CanCompareText(FolderDifference difference) =>
        difference.Left is { IsDirectory: false, IsReparsePoint: false }
        && difference.Right is { IsDirectory: false, IsReparsePoint: false };

    private void UpdateTextCompareAvailability()
    {
        if (btnTextCompare is null || _grid is null) return;
        btnTextCompare.Enabled = !_busy && _comparison is not null
            && _grid.CurrentRow is { Visible: true, Tag: FolderDifference difference }
            && CanCompareText(difference);
    }

    private void textCompareSelection_Changed(object? sender, EventArgs e) => UpdateTextCompareAvailability();

    private async void textCompare_Click(object? sender, EventArgs e)
    {
        try { await OpenTextComparisonAsync(); }
        catch (OperationCanceledException) when (_lifetimeCancellation.IsCancellationRequested) { return; }
        catch (Exception ex) { ReportUiFailure(ex); }
    }

    private async void textCompare_CellDoubleClick(object? sender, DataGridViewCellEventArgs e)
    {
        try
        {
            if (e.RowIndex >= 0
                && e.ColumnIndex is >= RelativePathColumnIndex and < ActionColumnIndex
                && btnTextCompare.Enabled)
                await OpenTextComparisonAsync();
        }
        catch (OperationCanceledException) when (_lifetimeCancellation.IsCancellationRequested) { return; }
        catch (Exception ex) { ReportUiFailure(ex); }
    }

    private async Task OpenTextComparisonAsync()
    {
        if (!btnTextCompare.Enabled || _comparison is null
            || _grid.CurrentRow?.Tag is not FolderDifference selected) return;
        _grid.EndEdit();
        TextCompareFilePair[] files = _grid.Rows.Cast<DataGridViewRow>()
            .Where(row => row.Visible && row.Tag is FolderDifference difference && CanCompareText(difference))
            .Select(row => (FolderDifference)row.Tag!)
            .Select(difference => new TextCompareFilePair(difference.RelativePath,
                FolderComparisonService.GetFilePath(_comparison.LeftRoot, difference.RelativePath),
                FolderComparisonService.GetFilePath(_comparison.RightRoot, difference.RelativePath)))
            .ToArray();
        int index = Array.FindIndex(files, file => file.RelativePath == selected.RelativePath);
        if (index < 0) return;
        using var dialog = new TextCompareDialog(files, index,
            new TextMergeFileService(TextMergeFileService.DefaultBackupRoot));
        dialog.ShowDialog(this);
        if (dialog.SavedRelativePaths.Count == 0) return;
        SetBusy(true);
        try
        {
            _status.Text = "Updating merged files in the comparison…";
            foreach (string relativePath in dialog.SavedRelativePaths)
            {
                // Set Skip before any I/O: even a failed refresh must not schedule a whole-file copy.
                DataGridViewRow? row = _grid.Rows.Cast<DataGridViewRow>()
                    .FirstOrDefault(item => item.Tag is FolderDifference difference
                        && difference.RelativePath.Equals(relativePath, StringComparison.OrdinalIgnoreCase));
                if (row is not null) row.Cells[ActionColumnIndex].Value = ActionLabel(FolderSyncAction.Skip);
            }
            foreach (string relativePath in dialog.SavedRelativePaths)
            {
                FolderComparisonResult refreshed = await FolderComparisonService.RefreshFilePairAsync(
                    _comparison, relativePath, _lifetimeCancellation.Token);
                ApplyMergedComparison(refreshed, relativePath);
            }
            UpdateDifferenceCounts();
            ApplyDifferenceFilter();
            UpdateStatus();
        }
        finally { if (!IsDisposed) SetBusy(false); }
    }

    internal void ApplyMergedComparison(FolderComparisonResult result, string relativePath)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        FolderDifference updated = FolderComparisonService.GetItemsForActions(result)
            .Single(difference => difference.RelativePath.Equals(relativePath, StringComparison.OrdinalIgnoreCase));
        _comparison = result;
        DataGridViewRow row = _grid.Rows.Cast<DataGridViewRow>().Single(item =>
            item.Tag is FolderDifference difference && difference.RelativePath.Equals(relativePath, StringComparison.OrdinalIgnoreCase));
        _updatingRows = true;
        try
        {
            row.Tag = updated;
            row.Cells[1].Value = updated.Kind == FolderDifferenceKind.Same
                ? result.ComparedChecksums ? "Same contents" : "Same size/time"
                : DifferenceLabel(updated.Kind);
            row.Cells[2].Value = ItemLabel(updated.Left);
            row.Cells[3].Value = ItemLabel(updated.Right);
            SetChecksumCell(row.Cells[LeftChecksumColumnIndex], updated.Left);
            SetChecksumCell(row.Cells[RightChecksumColumnIndex], updated.Right);
            var action = (DataGridViewComboBoxCell)row.Cells[ActionColumnIndex];
            action.Value = ActionLabel(FolderSyncAction.Skip);
        }
        finally { _updatingRows = false; }
    }
}
