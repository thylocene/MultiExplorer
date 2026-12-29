namespace MultiExplorer;

internal sealed partial class TextCompareDialog
{
    private void UpdateOverviewViewport()
    {
        if (pnlDifferenceOverview is null || dgvLeft is null) return;
        int first = Math.Max(0, dgvLeft.FirstDisplayedScrollingRowIndex);
        int visible = dgvLeft.RowCount == 0 ? 0 : dgvLeft.DisplayedRowCount(includePartialRow: true);
        int offset = _binary is null ? 0 : _binaryPageStart;
        pnlDifferenceOverview.SetViewport(offset + first, visible,
            offset + (dgvLeft.CurrentCell?.RowIndex ?? first));
    }

    private void overview_NavigationRequested(object? sender, DifferenceOverviewNavigationEventArgs e)
    {
        if (_busy || _loadingPair || pnlDifferenceOverview.Data.RowCount == 0) return;
        int row = Math.Clamp(e.Row, 0, pnlDifferenceOverview.Data.RowCount - 1);
        if (_binary is not null) ShowBinaryPage(row, row);
        else if (_diff is not null && row < dgvLeft.RowCount)
        {
            dgvLeft.CurrentCell = dgvLeft[1, row];
            dgvLeft.FirstDisplayedScrollingRowIndex = row;
            dgvRight.FirstDisplayedScrollingRowIndex = row;
        }
        UpdateOverviewViewport();
    }
}
