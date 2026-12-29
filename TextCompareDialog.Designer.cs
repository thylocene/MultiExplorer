#nullable enable

using System.ComponentModel;

namespace MultiExplorer;

internal sealed partial class TextCompareDialog
{
    private IContainer? components;
    private TableLayoutPanel pnlLayout = null!;
    private FlowLayoutPanel pnlNavigation = null!;
    private FlowLayoutPanel pnlActions = null!;
    private SplitContainer pnlComparison = null!;
    private TableLayoutPanel pnlComparisonArea = null!;
    private DifferenceOverviewControl pnlDifferenceOverview = null!;
    private Label lblLeftPath = null!;
    private Label lblRightPath = null!;
    private Label lblStatus = null!;
    private Label lblHint = null!;
    private ComparisonGrid dgvLeft = null!;
    private ComparisonGrid dgvRight = null!;
    private ComboBox cmbDestination = null!;
    private Label lblDestination = null!;
    private RoundedButton btnPreviousPage = null!;
    private RoundedButton btnNextPage = null!;
    private RoundedButton btnPreviousFile = null!;
    private RoundedButton btnNextFile = null!;
    private RoundedButton btnPreviousChange = null!;
    private RoundedButton btnNextChange = null!;
    private RoundedButton btnUseChange = null!;
    private RoundedButton btnUndo = null!;
    private RoundedButton btnRedo = null!;
    private RoundedButton btnSave = null!;
    private RoundedButton btnRestoreBackup = null!;
    private RoundedButton btnClose = null!;
    private ToolTip tipPaths = null!;
    private Font? _codeFont;
    private bool _resourcesDisposed;

    protected override void Dispose(bool disposing)
    {
        bool releaseResources = disposing && !_resourcesDisposed;
        if (releaseResources)
        {
            _resourcesDisposed = true;
            _lifetime.Cancel();
            components?.Dispose();
        }
        base.Dispose(disposing);
        if (releaseResources)
        {
            _codeFont?.Dispose();
            _lifetime.Dispose();
        }
    }

    private void InitializeComponent()
    {
        components = new Container();
        tipPaths = new ThemedToolTip(components);
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = SystemFonts.MessageBoxFont;
        Text = "Compare & merge (experimental)";
        Name = "TextCompareDialog";
        ClientSize = new Size(1220, 760);
        MinimumSize = new Size(880, 560);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        KeyPreview = true;
        pnlLayout = new TableLayoutPanel
        {
            Name = "pnlLayout", Dock = DockStyle.Fill, Padding = new Padding(12),
            ColumnCount = 1, RowCount = 5,
        };
        pnlLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        pnlLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        pnlLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        pnlLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        pnlLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        pnlLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        pnlNavigation = new FlowLayoutPanel
        {
            Name = "pnlNavigation", Dock = DockStyle.Fill, AutoSize = true,
            WrapContents = true, Margin = new Padding(0, 0, 0, 8),
        };
        btnPreviousFile = new RoundedButton { Name = "btnPreviousFile", Text = "Previous file", AutoSize = true, MinimumSize = new Size(118, 36) };
        btnNextFile = new RoundedButton { Name = "btnNextFile", Text = "Next file", AutoSize = true, MinimumSize = new Size(100, 36) };
        btnPreviousChange = new RoundedButton { Name = "btnPreviousChange", Text = "Previous change", AutoSize = true, MinimumSize = new Size(145, 36) };
        btnNextChange = new RoundedButton { Name = "btnNextChange", Text = "Next change", AutoSize = true, MinimumSize = new Size(120, 36) };
        lblDestination = new Label
        {
            Name = "lblDestination", Text = "Merge into:", AutoSize = true,
            Anchor = AnchorStyles.Left, Margin = new Padding(16, 0, 6, 0),
        };
        cmbDestination = new ComboBox
        {
            Name = "cmbDestination", DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 140, Anchor = AnchorStyles.Left, AccessibleName = "Merge destination",
        };
        cmbDestination.Items.AddRange(["Right file", "Left file"]);
        cmbDestination.SelectedIndex = 0;
        btnPreviousPage = new RoundedButton { Name = "btnPreviousPage", Text = "Previous page", AutoSize = true, MinimumSize = new Size(125, 36), Visible = false };
        btnNextPage = new RoundedButton { Name = "btnNextPage", Text = "Next page", AutoSize = true, MinimumSize = new Size(100, 36), Visible = false };
        pnlNavigation.Controls.AddRange([btnPreviousFile, btnNextFile, btnPreviousChange,
            btnNextChange, lblDestination, cmbDestination, btnPreviousPage, btnNextPage]);
        lblHint = new Label
        {
            Name = "lblHint", Dock = DockStyle.Fill, AutoSize = true,
            Text = "Select a highlighted change, then use it in the destination draft. Files change only when you Save. F7 / Shift+F7: next / previous change.",
            Margin = new Padding(0, 0, 0, 8),
        };
        pnlComparison = new SplitContainer
        {
            Name = "pnlComparison", Dock = DockStyle.Fill, Orientation = Orientation.Vertical,
            Size = new Size(1196, 540), SplitterDistance = 596,
            Panel1MinSize = 180, Panel2MinSize = 180, Margin = new Padding(0),
        };
        pnlComparisonArea = new TableLayoutPanel
        {
            Name = "pnlComparisonArea", Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1,
            Margin = new Padding(0), Size = new Size(1196, 540),
        };
        pnlComparisonArea.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        pnlComparisonArea.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 20F));
        pnlComparisonArea.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        pnlDifferenceOverview = new DifferenceOverviewControl
        {
            Name = "pnlDifferenceOverview", Dock = DockStyle.Fill, Margin = new Padding(2, 0, 0, 0),
            Cursor = Cursors.Hand, TabStop = true,
            AccessibleName = "Whole-file differences overview",
            AccessibleDescription = "Left file changes are red; right file changes are green. Click or drag to jump. The outline shows the visible rows. Use arrows, Page Up, Page Down, Home or End to navigate.",
        };
        pnlDifferenceOverview.NavigationRequested += new EventHandler<DifferenceOverviewNavigationEventArgs>(overview_NavigationRequested);
        tipPaths.SetToolTip(pnlDifferenceOverview,
            "All changes: left file (red), right file (green). Click or drag to jump anywhere. The outline shows the visible portion.");
        pnlComparisonArea.Controls.Add(pnlComparison, 0, 0);
        pnlComparisonArea.Controls.Add(pnlDifferenceOverview, 1, 0);
        var pnlLeft = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        pnlLeft.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        pnlLeft.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        pnlLeft.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        var pnlRight = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        pnlRight.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        pnlRight.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        pnlRight.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        lblLeftPath = new Label { Name = "lblLeftPath", Text = "Left", Dock = DockStyle.Fill, AutoEllipsis = true, Height = 42, TextAlign = ContentAlignment.MiddleLeft };
        lblRightPath = new Label { Name = "lblRightPath", Text = "Right", Dock = DockStyle.Fill, AutoEllipsis = true, Height = 42, TextAlign = ContentAlignment.MiddleLeft };
        _codeFont = new Font("Consolas", 10F, FontStyle.Regular, GraphicsUnit.Point);
        dgvLeft = new ComparisonGrid { Name = "dgvLeft" };
        dgvRight = new ComparisonGrid { Name = "dgvRight" };
        foreach (ComparisonGrid grid in new[] { dgvLeft, dgvRight })
        {
            grid.Dock = DockStyle.Fill;
            grid.Font = _codeFont;
            grid.VirtualMode = true;
            grid.AutoGenerateColumns = false;
            grid.ReadOnly = true;
            grid.AllowUserToAddRows = false;
            grid.AllowUserToDeleteRows = false;
            grid.AllowUserToResizeRows = false;
            grid.AllowUserToOrderColumns = false;
            grid.MultiSelect = false;
            grid.RowHeadersVisible = false;
            grid.EnableHeadersVisualStyles = false;
            grid.ColumnHeadersVisible = false;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
            grid.BorderStyle = BorderStyle.FixedSingle;
            grid.Margin = new Padding(0);
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "lineNumber", HeaderText = "Line", Width = 70, Frozen = true, SortMode = DataGridViewColumnSortMode.NotSortable });
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "lineText", HeaderText = "Text", Width = 900, SortMode = DataGridViewColumnSortMode.NotSortable });
            grid.CellValueNeeded += new DataGridViewCellValueEventHandler(grid_CellValueNeeded);
            grid.CellToolTipTextNeeded += new DataGridViewCellToolTipTextNeededEventHandler(grid_CellToolTipTextNeeded);
            grid.CellPainting += new DataGridViewCellPaintingEventHandler(grid_CellPainting);
            grid.Scroll += new ScrollEventHandler(grid_Scroll);
            grid.CurrentCellChanged += new EventHandler(grid_SelectionChanged);
            grid.SizeChanged += new EventHandler(grid_SizeChanged);
        }
        pnlLeft.Controls.Add(lblLeftPath, 0, 0);
        pnlLeft.Controls.Add(dgvLeft, 0, 1);
        pnlRight.Controls.Add(lblRightPath, 0, 0);
        pnlRight.Controls.Add(dgvRight, 0, 1);
        pnlComparison.Panel1.Controls.Add(pnlLeft);
        pnlComparison.Panel2.Controls.Add(pnlRight);
        lblStatus = new Label
        {
            Name = "lblStatus", Text = "Loading files…", Dock = DockStyle.Fill,
            AutoSize = true, Margin = new Padding(0, 10, 0, 6),
        };
        pnlActions = new FlowLayoutPanel
        {
            Name = "pnlActions", Dock = DockStyle.Fill, AutoSize = true,
            WrapContents = true, Margin = new Padding(0),
        };
        btnUseChange = new RoundedButton { Name = "btnUseChange", Text = "Use left change →", AutoSize = true, MinimumSize = new Size(165, 38) };
        btnUndo = new RoundedButton { Name = "btnUndo", Text = "Undo", AutoSize = true, MinimumSize = new Size(80, 38) };
        btnRedo = new RoundedButton { Name = "btnRedo", Text = "Redo", AutoSize = true, MinimumSize = new Size(80, 38) };
        btnSave = new RoundedButton { Name = "btnSave", Text = "Save right", AutoSize = true, MinimumSize = new Size(105, 38), UseDangerBackground = true };
        btnRestoreBackup = new RoundedButton { Name = "btnRestoreBackup", Text = "Restore backup…", AutoSize = true, MinimumSize = new Size(155, 38), UseDangerBackground = true };
        btnClose = new RoundedButton { Name = "btnClose", Text = "Close", AutoSize = true, MinimumSize = new Size(85, 38) };
        pnlActions.Controls.AddRange([btnUseChange, btnUndo, btnRedo, btnSave, btnRestoreBackup, btnClose]);
        tipPaths.SetToolTip(btnRestoreBackup,
            "Restore this destination to the version before its last saved merge. Backups are created automatically when you save.");
        pnlLayout.Controls.Add(pnlNavigation, 0, 0);
        pnlLayout.Controls.Add(lblHint, 0, 1);
        pnlLayout.Controls.Add(pnlComparisonArea, 0, 2);
        pnlLayout.Controls.Add(lblStatus, 0, 3);
        pnlLayout.Controls.Add(pnlActions, 0, 4);
        Controls.Add(pnlLayout);
        btnPreviousFile.Click += new EventHandler(previousFile_Click);
        btnNextFile.Click += new EventHandler(nextFile_Click);
        btnPreviousChange.Click += new EventHandler(previousChange_Click);
        btnNextChange.Click += new EventHandler(nextChange_Click);
        btnPreviousPage.Click += new EventHandler(previousPage_Click);
        btnNextPage.Click += new EventHandler(nextPage_Click);
        btnUseChange.Click += new EventHandler(useChange_Click);
        btnUndo.Click += new EventHandler(undo_Click);
        btnRedo.Click += new EventHandler(redo_Click);
        btnSave.Click += new EventHandler(save_Click);
        btnRestoreBackup.Click += new EventHandler(restoreBackup_Click);
        btnClose.Click += new EventHandler(close_Click);
        cmbDestination.SelectedIndexChanged += new EventHandler(destination_SelectedIndexChanged);
        Shown += new EventHandler(dialog_Shown);
        FormClosing += new FormClosingEventHandler(dialog_FormClosing);
        KeyDown += new KeyEventHandler(dialog_KeyDown);
        ResumeLayout(false);
    }

    private sealed class ComparisonGrid : DataGridView
    {
        private readonly DarkGridScrollBar[] _scrollBarThemes;

        internal ComparisonGrid()
        {
            DoubleBuffered = true;
            _scrollBarThemes = [new(VerticalScrollBar), new(HorizontalScrollBar)];
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (ThemeManager.IsDark && !SystemInformation.HighContrast
                && VerticalScrollBar.Visible && HorizontalScrollBar.Visible)
            {
                using var background = new SolidBrush(ThemeManager.Surface);
                e.Graphics.FillRectangle(background, new Rectangle(
                    VerticalScrollBar.Left, HorizontalScrollBar.Top,
                    VerticalScrollBar.Width, HorizontalScrollBar.Height));
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                foreach (DarkGridScrollBar theme in _scrollBarThemes)
                    theme.Dispose();
            base.Dispose(disposing);
        }
    }
}
