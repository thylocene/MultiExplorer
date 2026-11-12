using System.Drawing;
using System.Windows.Forms;

namespace MultiExplorer;

internal sealed class CopyConflictReviewDialog : OperationDialogForm
{
    private readonly CopyConflictSelection _selection;
    private readonly ConflictGrid _grid;
    private readonly CheckBox _sourceHeader;
    private readonly CheckBox _destinationHeader;
    private readonly CheckBox _skipMatching;
    private readonly ToolTip _toolTip = new();

    internal CopyPlan SelectedPlan => _selection.CreatePlan();

    internal CopyConflictReviewDialog(CopyPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        _selection = new(plan);
        Text = $"{plan.Conflicts:N0} Total File Conflicts";
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;
        ClientSize = new Size(820, 600);
        MinimumSize = new Size(580, 360);
        Font = new Font("Segoe UI", 10);
        BackColor = ThemeManager.Background;
        ForeColor = ThemeManager.Text;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(20),
        };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.Controls.Add(new Label
        {
            Text = "Which files do you want to keep?", AutoSize = true, Dock = DockStyle.Fill,
            Font = new Font(Font.FontFamily, 13), Margin = new Padding(0, 0, 0, 8),
        }, 0, 0);
        layout.Controls.Add(new Label
        {
            Text = "Select both versions to keep both. The copied file will have a number added to its name.\n"
                + "Files left unselected are skipped.",
            AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 16),
        }, 0, 1);
        var headers = new TableLayoutPanel
        {
            AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2, Margin = Padding.Empty,
        };
        headers.ColumnStyles.Add(new(SizeType.Percent, 50));
        headers.ColumnStyles.Add(new(SizeType.Percent, 50));
        _sourceHeader = CreateHeader("Files being copied", source: true);
        _destinationHeader = CreateHeader("Files already in the destination", source: false);
        headers.Controls.Add(_sourceHeader, 0, 0);
        headers.Controls.Add(_destinationHeader, 1, 0);
        layout.Controls.Add(headers, 0, 2);

        _grid = new ConflictGrid
        {
            Name = "ConflictFiles", AccessibleName = "File conflict choices",
            Dock = DockStyle.Fill, Margin = new Padding(0, 8, 0, 8),
            VirtualMode = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false, AllowUserToResizeColumns = false,
            RowHeadersVisible = false, ColumnHeadersVisible = false,
            AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None,
            SelectionMode = DataGridViewSelectionMode.CellSelect, MultiSelect = false,
            BorderStyle = BorderStyle.None, CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
            BackgroundColor = ThemeManager.Surface, GridColor = ThemeManager.Background,
            DefaultCellStyle = new DataGridViewCellStyle
            {
                BackColor = ThemeManager.Surface, ForeColor = ThemeManager.Text,
                SelectionBackColor = ThemeManager.Surface, SelectionForeColor = ThemeManager.Text,
                Alignment = DataGridViewContentAlignment.MiddleLeft,
            },
        };
        for (int side = 0; side < 2; side++)
        {
            _grid.Columns.Add(new DataGridViewCheckBoxColumn
            {
                Name = side == 0 ? "KeepSource" : "KeepDestination",
                HeaderText = side == 0 ? "Keep source" : "Keep destination", Width = 34,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                SortMode = DataGridViewColumnSortMode.NotSortable,
                DefaultCellStyle = new() { Alignment = DataGridViewContentAlignment.MiddleCenter },
            });
            _grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = side == 0 ? "SourceDetails" : "DestinationDetails",
                HeaderText = side == 0 ? "Source file details" : "Destination file details",
                ReadOnly = true, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                FillWeight = 50, SortMode = DataGridViewColumnSortMode.NotSortable,
            });
        }
        _grid.RowTemplate.Height = 104;
        _grid.CellValueNeeded += (_, e) =>
        {
            if (e.RowIndex < 0) return;
            bool source = e.ColumnIndex < 2;
            e.Value = e.ColumnIndex % 2 == 0 ? _selection.IsSelected(e.RowIndex, source)
                : string.Join(Environment.NewLine, Details(GetEntry(e.RowIndex, source)));
        };
        _grid.CellValuePushed += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex % 2 != 0) return;
            _selection.Select(e.RowIndex, e.ColumnIndex == 0, e.Value is true);
            UpdateHeaders();
            _grid.InvalidateRow(e.RowIndex);
        };
        _grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (_grid.IsCurrentCellDirty) _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        _grid.CellBeginEdit += (_, e) => e.Cancel = _selection.IsSkipped(e.RowIndex);
        _grid.CellPainting += PaintDetails;
        _grid.CellToolTipTextNeeded += (_, e) =>
        {
            if (e.RowIndex < 0) return;
            CopyEntryInfo entry = GetEntry(e.RowIndex, e.ColumnIndex < 2);
            e.ToolTipText = entry.FullPath + Environment.NewLine
                + $"Modified: {entry.LastWriteTimeUtc.ToLocalTime():G}"
                + (entry.IsDirectory ? "\nFolder" : $"\n{entry.Length:N0} bytes")
                + (_selection.IsSkipped(e.RowIndex) ? "\nSkipped: same date and size." : string.Empty);
        };
        _grid.RowCount = _selection.Items.Count;
        layout.Controls.Add(_grid, 0, 3);

        _skipMatching = new CheckBox
        {
            Name = "SkipMatching", Text = $"Skip {_selection.MatchingCount:N0} files with the same date and size",
            AutoSize = true, Dock = DockStyle.Fill, Enabled = _selection.MatchingCount > 0,
            Margin = new Padding(0, 4, 0, 12),
        };
        _toolTip.SetToolTip(_skipMatching, "Keep destination files whose size and last modified time match. File contents are not compared.");
        _skipMatching.CheckedChanged += (_, _) =>
        {
            _grid.EndEdit();
            _selection.SkipMatching = _skipMatching.Checked;
            _grid.Invalidate();
            UpdateHeaders();
        };
        layout.Controls.Add(_skipMatching, 0, 4);
        var actions = new FlowLayoutPanel
        {
            AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false, Margin = Padding.Empty,
        };
        var cancel = CreateButton("Cancel", DialogResult.Cancel);
        var continueButton = CreateButton("Continue", DialogResult.OK);
        continueButton.Click += (_, _) => _grid.EndEdit();
        actions.Controls.Add(cancel);
        actions.Controls.Add(continueButton);
        layout.Controls.Add(actions, 0, 5);
        Controls.Add(layout);
        AcceptButton = continueButton;
        CancelButton = cancel;
        ActiveControl = _grid;
    }

    private CheckBox CreateHeader(string text, bool source)
    {
        var header = new CheckBox
        {
            Text = text, AutoSize = true, Dock = DockStyle.Fill, AutoCheck = false, ThreeState = true,
            Margin = new Padding(0, 0, 8, 0),
        };
        _toolTip.SetToolTip(header, source
            ? "Select or clear all source files. Select only the source to replace the destination."
            : "Select or clear all destination files. Select both versions to keep both.");
        header.Click += (_, _) =>
        {
            _grid.EndEdit();
            _selection.SelectAll(source, header.CheckState != CheckState.Checked);
            _grid.Invalidate();
            UpdateHeaders();
        };
        return header;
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
        if (disposing) _toolTip.Dispose();
        base.Dispose(disposing);
    }

    private static RoundedButton CreateButton(string text, DialogResult result) => new()
    {
        Text = text, DialogResult = result, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
        MinimumSize = new Size(112, 38), Padding = new Padding(12, 6, 12, 6),
        Margin = new Padding(8, 0, 0, 0), BackColor = ThemeManager.Surface, ForeColor = ThemeManager.Text,
    };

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
