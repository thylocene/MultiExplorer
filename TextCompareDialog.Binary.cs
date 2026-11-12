namespace MultiExplorer;

internal sealed partial class TextCompareDialog
{
    private const int BinaryPageRows = 4096;
    private BinaryComparisonResult? _binary;
    private int _binaryPageStart;
    internal bool IsBinaryComparison => _binary is not null;

    private void ConfigureComparisonMode()
    {
        bool binary = _binary is not null;
        Text = binary ? "Compare files — binary" : "Compare & merge (experimental)";
        lblHint.Text = binary
            ? "Binary comparison (read-only). Overview at right: click or drag to jump through the whole file. F7 / Shift+F7: next / previous change."
            : "Select a highlighted change, then use it in the destination draft. Overview at right: click or drag to jump. F7 / Shift+F7: next / previous change.";
        lblDestination.Visible = cmbDestination.Visible = !binary;
        btnUseChange.Visible = btnUndo.Visible = btnRedo.Visible = btnSave.Visible = btnRestoreBackup.Visible = !binary;
        btnPreviousPage.Visible = btnNextPage.Visible = binary && _binary!.RowCount > BinaryPageRows;
    }

    private void ShowBinaryPage(int firstRow, int selectedRow = -1)
    {
        if (_binary is null) return;
        _binaryPageStart = Math.Max(0, firstRow / BinaryPageRows * BinaryPageRows);
        int count = Math.Min(BinaryPageRows, _binary.RowCount - _binaryPageStart);
        var rows = new TextDiffRow[count];
        for (int index = 0; index < count; index++)
        {
            int row = _binaryPageStart + index;
            rows[index] = new(row * 16 < _binary.Left.Length ? row : null,
                row * 16 < _binary.Right.Length ? row : null, _binary.DifferenceMask(row) == 0 ? -1 : 0);
        }
        _synchronizing = true;
        try
        {
            _diff = new([], rows);
            dgvLeft.RowCount = dgvRight.RowCount = count;
            if (count > 0)
            {
                int current = selectedRow < 0 ? 0 : Math.Clamp(selectedRow - _binaryPageStart, 0, count - 1);
                dgvLeft.CurrentCell = dgvLeft[1, current];
                dgvRight.CurrentCell = dgvRight[1, current];
                dgvLeft.FirstDisplayedScrollingRowIndex = current;
                dgvRight.FirstDisplayedScrollingRowIndex = current;
            }
            UpdateTextColumnWidth(dgvLeft);
            UpdateTextColumnWidth(dgvRight);
            dgvLeft.Invalidate();
            dgvRight.Invalidate();
        }
        finally { _synchronizing = false; }
        UpdateOverviewViewport();
        RefreshBinaryStatus();
    }

    private void RefreshBinaryStatus()
    {
        if (_binary is null) return;
        int firstByte = _binaryPageStart * BinaryComparisonResult.BytesPerRow;
        int lastByte = Math.Min(firstByte + BinaryPageRows * BinaryComparisonResult.BytesPerRow,
            Math.Max(_binary.Left.Length, _binary.Right.Length));
        string summary = _binary.DifferentBytes == 0 ? "Identical contents"
            : $"{_binary.DifferentBytes:N0} differing byte positions in {_binary.ChangeRows.Length:N0} change regions";
        string range = lastByte == 0 ? "Empty files" : $"Offsets {firstByte:X8}–{lastByte - 1:X8}";
        lblStatus.Text = $"File {_fileIndex + 1} of {_files.Count}: {_files[_fileIndex].RelativePath}  |  {summary}"
            + $"  |  Left {_binary.Left.Length:N0} bytes; right {_binary.Right.Length:N0} bytes  |  {range}";
        UpdateCommands();
    }

    private void SelectBinaryChange(int direction, bool fromStart)
    {
        if (_binary is null) return;
        int current = fromStart ? -1 : _binaryPageStart + (dgvLeft.CurrentCell?.RowIndex ?? 0);
        int next = _binary.FindChange(current, direction);
        if (next >= 0) ShowBinaryPage(next, next);
    }

    private void previousPage_Click(object? sender, EventArgs e)
    {
        if (!_busy && _binaryPageStart > 0) ShowBinaryPage(_binaryPageStart - BinaryPageRows);
    }

    private void nextPage_Click(object? sender, EventArgs e)
    {
        if (!_busy && _binary is not null && _binaryPageStart + BinaryPageRows < _binary.RowCount)
            ShowBinaryPage(_binaryPageStart + BinaryPageRows);
    }

    private void PaintBinaryHighlights(Graphics graphics, DataGridView grid, Rectangle content,
        int row, bool left)
    {
        if (_binary is null) return;
        byte[] bytes = left ? _binary.Left : _binary.Right;
        ushort mask = _binary.DifferenceMask(row);
        int characterWidth = TextRenderer.MeasureText(graphics, "0", grid.Font, Size.Empty,
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;
        Color strong = SystemInformation.HighContrast ? SystemColors.Highlight
            : ThemeManager.IsDark ? left ? Color.FromArgb(115, 45, 53) : Color.FromArgb(30, 98, 60)
            : left ? Color.FromArgb(255, 176, 184) : Color.FromArgb(156, 224, 173);
        using var highlight = new SolidBrush(strong);
        for (int index = 0; index < BinaryComparisonResult.BytesPerRow; index++)
        {
            if ((mask & (1 << index)) == 0 || row * BinaryComparisonResult.BytesPerRow + index >= bytes.Length) continue;
            graphics.FillRectangle(highlight, content.Left + index * 3 * characterWidth,
                content.Top + 1, characterWidth * 2, Math.Max(1, content.Height - 2));
            graphics.FillRectangle(highlight, content.Left + (BinaryComparisonResult.AsciiStart + index) * characterWidth,
                content.Top + 1, characterWidth, Math.Max(1, content.Height - 2));
        }
    }
}
