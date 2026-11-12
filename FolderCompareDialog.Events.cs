namespace MultiExplorer;

internal sealed partial class FolderCompareDialog
{
    private void compareChecksums_CheckedChanged(object? sender, EventArgs e) =>
        InvalidateComparison("Comparison option changed. Select Compare again to see the results.");

    private void comparisonPath_TextChanged(object? sender, EventArgs e) => InvalidateComparison();
    private void browseLeft_Click(object? sender, EventArgs e) => BrowseForFolder(_leftPath, "Choose left folder");
    private void browseRight_Click(object? sender, EventArgs e) => BrowseForFolder(_rightPath, "Choose right folder");
    private void copyAllLeftToRight_Click(object? sender, EventArgs e) => SetAllActions(FolderSyncAction.CopyLeftToRight);
    private void copyAllRightToLeft_Click(object? sender, EventArgs e) => SetAllActions(FolderSyncAction.CopyRightToLeft);
    private void skipAll_Click(object? sender, EventArgs e) => SetAllActions(FolderSyncAction.Skip);
    private void bulkActions_Click(object? sender, EventArgs e)
    {
        if (((SyncDropDownMenu)cmsBulkActions).DismissSourceClick()) return;
        cmsBulkActions.Show(btnBulkActions, new Point(0, btnBulkActions.Height));
    }
    private void bulkActions_MouseDown(object? sender, MouseEventArgs e) =>
        ((SyncDropDownMenu)cmsBulkActions).RecordSourceMouseDown(e.Button);
    private void bulkActions_MouseUp(object? sender, MouseEventArgs e) =>
        ((SyncDropDownMenu)cmsBulkActions).ClearSourceClick();
    private void bulkActions_Opening(object? sender, System.ComponentModel.CancelEventArgs e) =>
        ThemeManager.ApplyToolStrip(cmsBulkActions);
    private void grid_Sorted(object? sender, EventArgs e) => _grid.Invalidate();

    private void grid_CurrentCellDirtyStateChanged(object? sender, EventArgs e)
    {
        if (_grid.IsCurrentCellDirty) _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
    }

    private void grid_CellValueChanged(object? sender, DataGridViewCellEventArgs e)
    {
        if (e.ColumnIndex != ActionColumnIndex || _updatingRows) return;
        ApplyFolderSkipsToRows();
        UpdateStatus();
    }

    private async void FolderCompareDialog_Shown(object? sender, EventArgs e)
    {
        try
        {
            UpdateGridMetrics();
            ThemeManager.ApplyNativeWindow(Handle);
            await ScanAsync();
        }
        catch (OperationCanceledException) when (_lifetimeCancellation.IsCancellationRequested) { return; }
        catch (Exception ex) { ReportUiFailure(ex); }
    }

    private async void rescan_Click(object? sender, EventArgs e)
    {
        try { await ScanAsync(); }
        catch (OperationCanceledException) when (_lifetimeCancellation.IsCancellationRequested) { return; }
        catch (Exception ex) { ReportUiFailure(ex); }
    }

    private async void apply_Click(object? sender, EventArgs e)
    {
        try { await ApplyAsync(); }
        catch (OperationCanceledException) when (_lifetimeCancellation.IsCancellationRequested) { return; }
        catch (Exception ex) { ReportUiFailure(ex); }
    }

    private void ReportUiFailure(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        AppLog.Warn(exception, nameof(FolderCompareDialog), "Could not complete the Sync files command.");
        if (IsDisposed || Disposing) return;
        ShowComparisonWarning(exception.Message);
        SetBusy(false);
    }

    private void FolderCompareDialog_Deactivate(object? sender, EventArgs e)
    {
        cmsDifferenceFilter.Close(ToolStripDropDownCloseReason.AppFocusChange);
        cmsBulkActions.Close(ToolStripDropDownCloseReason.AppFocusChange);
    }

    private void FolderCompareDialog_FormClosing(object? sender, FormClosingEventArgs e)
    {
        _scanCancellation?.Cancel();
        _lifetimeCancellation.Cancel();
    }

    private void FolderCompareDialog_Disposed(object? sender, EventArgs e)
    {
        _lifetimeCancellation.Dispose();
        _warningStatusFont.Dispose();
    }
}
