using System.Drawing.Drawing2D;

namespace MultiExplorer;

internal sealed partial class TextCompareDialog
{
    private void grid_SizeChanged(object? sender, EventArgs e)
    {
        if (sender is DataGridView { ColumnCount: > 1 } grid) UpdateTextColumnWidth(grid);
        UpdateOverviewViewport();
    }

    private void grid_CellValueNeeded(object? sender, DataGridViewCellValueEventArgs e)
    {
        if (_diff is null || e.RowIndex < 0 || e.RowIndex >= _diff.Rows.Count) return;
        TextDiffRow row = _diff.Rows[e.RowIndex];
        bool isLeft = sender == dgvLeft;
        int? index = isLeft ? row.LeftIndex : row.RightIndex;
        if (index is null) { e.Value = e.ColumnIndex == 0 ? "·" : ""; return; }
        if (_binary is not null)
        {
            e.Value = e.ColumnIndex == 0 ? $"{index.Value * 16:X8}" : _binary.FormatRow(index.Value, isLeft);
            return;
        }
        TextMergeLine line = (isLeft ? LeftLines : RightLines)[index.Value];
        e.Value = e.ColumnIndex == 0
            ? $"{(row.BlockIndex < 0 ? " " : isLeft ? "−" : "+")} {index + 1}"
            : line.Text.Replace("\t", "    ");
    }

    private void grid_CellToolTipTextNeeded(object? sender, DataGridViewCellToolTipTextNeededEventArgs e)
    {
        if (_diff is null || e.RowIndex < 0 || e.RowIndex >= _diff.Rows.Count) return;
        TextDiffRow row = _diff.Rows[e.RowIndex];
        bool isLeft = sender == dgvLeft;
        int? index = isLeft ? row.LeftIndex : row.RightIndex;
        if (index is null)
        {
            e.ToolTipText = _binary is null ? "No corresponding line on this side." : "No corresponding bytes on this side.";
            return;
        }
        if (_binary is not null)
        {
            e.ToolTipText = $"Byte offset 0x{index.Value * 16:X8}. Hexadecimal bytes and printable ASCII.";
            return;
        }
        TextMergeLine line = (isLeft ? LeftLines : RightLines)[index.Value];
        e.ToolTipText = line.Text + (line.Ending.Length == 0 ? "\n[No newline at end of file]" : "");
    }

    private void grid_CellPainting(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (_diff is null || e.RowIndex < 0 || e.RowIndex >= _diff.Rows.Count
            || e.ColumnIndex < 0 || sender is not DataGridView grid || e.Graphics is null) return;
        TextDiffRow row = _diff.Rows[e.RowIndex];
        bool isLeft = grid == dgvLeft;
        bool selected = grid.CurrentCell?.RowIndex == e.RowIndex;
        bool changed = row.BlockIndex >= 0;
        Color background = !changed ? ThemeManager.Window : SystemInformation.HighContrast
            ? SystemColors.Window
            : ThemeManager.IsDark
                ? isLeft ? Color.FromArgb(68, 35, 39) : Color.FromArgb(28, 60, 43)
                : isLeft ? Color.FromArgb(255, 228, 230) : Color.FromArgb(222, 246, 229);
        using var brush = new SolidBrush(background);
        e.Graphics.FillRectangle(brush, e.CellBounds);
        GraphicsState state = e.Graphics.Save();
        try
        {
            e.Graphics.SetClip(e.CellBounds, CombineMode.Intersect);
            string text = Convert.ToString(e.FormattedValue) ?? "";
            Rectangle content = Rectangle.Inflate(e.CellBounds, -4, 0);
            if (e.ColumnIndex == 1 && changed && _binary is not null)
            {
                PaintBinaryHighlights(e.Graphics, grid, content, _binaryPageStart + e.RowIndex, isLeft);
            }
            else if (e.ColumnIndex == 1 && changed && row.LeftIndex is { } left && row.RightIndex is { } right)
            {
                string current = (isLeft ? LeftLines[left] : RightLines[right]).Text.Replace("\t", "    ");
                string other = (isLeft ? RightLines[right] : LeftLines[left]).Text.Replace("\t", "    ");
                int prefix = 0, suffix = 0;
                while (prefix < current.Length && prefix < other.Length && current[prefix] == other[prefix]) prefix++;
                while (suffix < current.Length - prefix && suffix < other.Length - prefix
                    && current[^(suffix + 1)] == other[^(suffix + 1)]) suffix++;
                if (current.Length > prefix + suffix)
                {
                    const TextFormatFlags measure = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
                    int offset = TextRenderer.MeasureText(e.Graphics, current[..prefix], grid.Font, Size.Empty, measure).Width;
                    int width = TextRenderer.MeasureText(e.Graphics, current.Substring(prefix, current.Length - prefix - suffix), grid.Font, Size.Empty, measure).Width;
                    Color strong = SystemInformation.HighContrast ? SystemColors.Highlight
                        : ThemeManager.IsDark ? isLeft ? Color.FromArgb(115, 45, 53) : Color.FromArgb(30, 98, 60)
                        : isLeft ? Color.FromArgb(255, 176, 184) : Color.FromArgb(156, 224, 173);
                    using var highlight = new SolidBrush(strong);
                    e.Graphics.FillRectangle(highlight, content.Left + offset,
                        content.Top + 1, width, Math.Max(1, content.Height - 2));
                }
            }
            TextRenderer.DrawText(e.Graphics, text, grid.Font, content, ThemeManager.Text,
                TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine
                | TextFormatFlags.VerticalCenter | TextFormatFlags.PreserveGraphicsClipping);
            if (selected)
            {
                using var pen = new Pen(ThemeManager.AccentText, Math.Max(1F, grid.DeviceDpi / 96F));
                e.Graphics.DrawLine(pen, e.CellBounds.Left, e.CellBounds.Top, e.CellBounds.Right, e.CellBounds.Top);
                e.Graphics.DrawLine(pen, e.CellBounds.Left, e.CellBounds.Bottom - 1, e.CellBounds.Right, e.CellBounds.Bottom - 1);
            }
        }
        finally { e.Graphics.Restore(state); }
        e.Handled = true;
    }

    private void grid_SelectionChanged(object? sender, EventArgs e)
    {
        if (_synchronizing || sender is not DataGridView grid || grid.CurrentCell is null) return;
        DataGridView other = grid == dgvLeft ? dgvRight : dgvLeft;
        int row = grid.CurrentCell.RowIndex;
        if (row >= other.RowCount) return;
        _synchronizing = true;
        try { other.CurrentCell = other[1, row]; }
        finally { _synchronizing = false; }
        UpdateCommands();
        grid.Invalidate();
        other.Invalidate();
        UpdateOverviewViewport();
    }

    private void grid_Scroll(object? sender, ScrollEventArgs e)
    {
        if (_synchronizing || e.ScrollOrientation != ScrollOrientation.VerticalScroll
            || sender is not DataGridView grid || grid.FirstDisplayedScrollingRowIndex < 0) return;
        DataGridView other = grid == dgvLeft ? dgvRight : dgvLeft;
        if (other.RowCount == 0) return;
        _synchronizing = true;
        try { other.FirstDisplayedScrollingRowIndex = Math.Min(grid.FirstDisplayedScrollingRowIndex, other.RowCount - 1); }
        finally { _synchronizing = false; }
        UpdateOverviewViewport();
    }
}
