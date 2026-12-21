using System.Drawing;
using System.Windows.Forms;

namespace MultiExplorer;

internal sealed partial class CopyConflictReviewDialog : OperationDialogForm
{
    private readonly CopyConflictSelection _selection;
    private readonly ThemedToolTip _toolTip = new();

    internal CopyPlan SelectedPlan => _selection.CreatePlan();

    internal CopyConflictReviewDialog(CopyPlan plan, FileOperationKind kind = FileOperationKind.Copy)
    {
        ArgumentNullException.ThrowIfNull(plan);
        _selection = new(plan);
        InitializeComponent();
        Text = $"{plan.Conflicts:N0} Total File Conflicts";
        _skipMatching.Text = $"Skip {_selection.MatchingCount:N0} files with the same date and size";
        _skipMatching.Enabled = _selection.MatchingCount > 0;
        _grid.RowCount = _selection.Items.Count;
        if (kind == FileOperationKind.Move)
        {
            _sourceHeader.Text = "Files being moved";
            lblInstructions.Text = "Select both versions to keep both. The moved file will have a number added to its name.\nFiles left unselected remain in the source.";
        }
    }

    private void grid_CellValueNeeded(object? sender, DataGridViewCellValueEventArgs e)
    {
        if (e.RowIndex < 0) return;
        bool source = e.ColumnIndex < 2;
        e.Value = e.ColumnIndex % 2 == 0 ? _selection.IsSelected(e.RowIndex, source)
            : string.Join(Environment.NewLine, Details(GetEntry(e.RowIndex, source)));
    }

    private void grid_CellValuePushed(object? sender, DataGridViewCellValueEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex % 2 != 0) return;
        _selection.Select(e.RowIndex, e.ColumnIndex == 0, e.Value is true);
        UpdateHeaders();
        _grid.InvalidateRow(e.RowIndex);
    }

    private void grid_CurrentCellDirtyStateChanged(object? sender, EventArgs e)
    {
        if (_grid.IsCurrentCellDirty) _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
    }

    private void grid_CellToolTipTextNeeded(object? sender, DataGridViewCellToolTipTextNeededEventArgs e)
    {
        if (e.RowIndex < 0) return;
        CopyEntryInfo entry = GetEntry(e.RowIndex, e.ColumnIndex < 2);
        e.ToolTipText = entry.FullPath + Environment.NewLine
            + $"Modified: {entry.LastWriteTimeUtc.ToLocalTime():G}"
            + (entry.IsDirectory ? "\nFolder" : $"\n{entry.Length:N0} bytes")
            + (_selection.IsSkipped(e.RowIndex) ? "\nSkipped: same date and size." : string.Empty);
    }

    private void skipMatching_CheckedChanged(object? sender, EventArgs e)
    {
        _grid.EndEdit();
        _selection.SkipMatching = _skipMatching.Checked;
        _grid.Invalidate();
        UpdateHeaders();
    }

    private void grid_CellBeginEdit(object? sender, DataGridViewCellCancelEventArgs e) =>
        e.Cancel = _selection.IsSkipped(e.RowIndex);

    private void continue_Click(object? sender, EventArgs e) => _grid.EndEdit();
    private void sourceHeader_Click(object? sender, EventArgs e) => SelectHeader(source: true);
    private void destinationHeader_Click(object? sender, EventArgs e) => SelectHeader(source: false);

    private void SelectHeader(bool source)
    {
        _grid.EndEdit();
        _selection.SelectAll(source, (source ? _sourceHeader : _destinationHeader).CheckState != CheckState.Checked);
        _grid.Invalidate();
        UpdateHeaders();
    }

    private void UpdateHeaders()
    {
        int available = 0, source = 0, destination = 0;
        for (int row = 0; row < _selection.Items.Count; row++)
        {
            if (_selection.IsSkipped(row)) continue;
            available++;
            if (_selection.IsSelected(row, true)) source++;
            if (_selection.IsSelected(row, false)) destination++;
        }
        _sourceHeader.CheckState = State(source);
        _destinationHeader.CheckState = State(destination);
        CheckState State(int count) => count == 0 ? CheckState.Unchecked
            : count == available ? CheckState.Checked : CheckState.Indeterminate;
    }

    private CopyEntryInfo GetEntry(int row, bool source) => source
        ? _selection.Items[row].Source : _selection.Items[row].Destination;

    private static string[] Details(CopyEntryInfo entry) =>
    [
        Path.GetFileName(entry.FullPath), Path.GetDirectoryName(entry.FullPath) ?? string.Empty,
        entry.LastWriteTimeUtc.ToLocalTime().ToString("g"),
        entry.IsDirectory ? "Folder" : FormatSize(entry.Length),
    ];

    private static string FormatSize(long length) => length switch
    {
        >= 1L << 30 => $"{length / (double)(1L << 30):N2} GB",
        >= 1L << 20 => $"{length / (double)(1L << 20):N2} MB",
        >= 1L << 10 => $"{length / (double)(1L << 10):N2} KB",
        _ => $"{length:N0} bytes",
    };

    private void PaintDetails(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.RowIndex < 0 || e.Graphics is null) return;
        if (e.ColumnIndex % 2 == 0)
        {
            if (ThemeManager.IsDark) PaintDarkCheckBox(e);
            return;
        }
        e.Paint(e.ClipBounds, DataGridViewPaintParts.Background | DataGridViewPaintParts.Border
            | DataGridViewPaintParts.SelectionBackground);
        string[] lines = Details(GetEntry(e.RowIndex, e.ColumnIndex < 2));
        int lineHeight = Font.Height + LogicalToDeviceUnits(2);
        int top = e.CellBounds.Top + Math.Max(0, (e.CellBounds.Height - lineHeight * lines.Length) / 2);
        int padding = LogicalToDeviceUnits(5);
        for (int line = 0; line < lines.Length; line++)
        {
            var bounds = new Rectangle(e.CellBounds.Left + padding, top + line * lineHeight,
                Math.Max(0, e.CellBounds.Width - padding * 2), lineHeight);
            TextRenderer.DrawText(e.Graphics, lines[line], Font, bounds,
                _selection.IsSkipped(e.RowIndex) || line == 1 ? ThemeManager.MutedText : ForeColor,
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine
                | TextFormatFlags.VerticalCenter);
        }
        e.Paint(e.ClipBounds, DataGridViewPaintParts.Focus);
        e.Handled = true;
    }

    private void PaintDarkCheckBox(DataGridViewCellPaintingEventArgs e)
    {
        e.Paint(e.ClipBounds, DataGridViewPaintParts.Background | DataGridViewPaintParts.Border
            | DataGridViewPaintParts.SelectionBackground);
        int size = LogicalToDeviceUnits(13);
        var box = new Rectangle(e.CellBounds.Left + (e.CellBounds.Width - size) / 2,
            e.CellBounds.Top + (e.CellBounds.Height - size) / 2, size, size);
        bool selected = _selection.IsSelected(e.RowIndex, e.ColumnIndex == 0);
        bool skipped = _selection.IsSkipped(e.RowIndex);
        using var fill = new SolidBrush(selected && !skipped ? ThemeManager.Accent : ThemeManager.Surface);
        using var border = new Pen(ThemeManager.MutedText, Math.Max(1F, DeviceDpi / 96F));
        Graphics graphics = e.Graphics!;
        graphics.FillRectangle(fill, box);
        graphics.DrawRectangle(border, box);
        if (selected)
        {
            using var check = new Pen(skipped ? ThemeManager.MutedText : ThemeManager.Text,
                Math.Max(1.5F, DeviceDpi / 64F));
            var smoothing = graphics.SmoothingMode;
            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            graphics.DrawLines(check,
            [
                new PointF(box.Left + size * .2F, box.Top + size * .5F),
                new PointF(box.Left + size * .43F, box.Top + size * .73F),
                new PointF(box.Left + size * .8F, box.Top + size * .25F),
            ]);
            graphics.SmoothingMode = smoothing;
        }
        e.Paint(e.ClipBounds, DataGridViewPaintParts.Focus);
        e.Handled = true;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Rectangle area = Screen.FromControl(this).WorkingArea;
        Size = new Size(Math.Min(Width, area.Width), Math.Min(Height, area.Height));
        Location = new Point(Math.Clamp(Left, area.Left, Math.Max(area.Left, area.Right - Width)),
            Math.Clamp(Top, area.Top, Math.Max(area.Top, area.Bottom - Height)));
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) { _toolTip.Dispose(); _dialogFont?.Dispose(); _headingFont?.Dispose(); }
    }

    private sealed class ConflictGrid : DataGridView
    {
        internal ConflictGrid() => DoubleBuffered = true;

        protected override void ScaleControl(SizeF factor, BoundsSpecified specified)
        {
            EndEdit();
            int height = RowTemplate.Height;
            Point current = CurrentCellAddress;
            int first = FirstDisplayedScrollingRowIndex;
            var fixedColumns = Columns.Cast<DataGridViewColumn>()
                .Where(column => column.AutoSizeMode == DataGridViewAutoSizeColumnMode.None)
                .Select(column => (Column: column, Width: column.Width)).ToArray();
            base.ScaleControl(factor, specified);
            // DataGridView row heights are outside the WinForms control tree.
            // Recreate shared virtual rows so scaling doesn't allocate one row per file.
            int count = RowCount;
            RowCount = 0;
            RowTemplate.Height = Math.Max(1, (int)Math.Round(height * factor.Height));
            RowCount = count;
            foreach (var column in fixedColumns)
                column.Column.Width = Math.Max(column.Column.MinimumWidth, (int)Math.Round(column.Width * factor.Width));
            if (current.X >= 0 && current.Y >= 0 && current.Y < count)
                CurrentCell = this[current.X, current.Y];
            if (first >= 0 && first < count) FirstDisplayedScrollingRowIndex = first;
        }
    }
}
