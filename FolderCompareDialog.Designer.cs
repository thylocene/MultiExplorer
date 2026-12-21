#nullable enable

using System.ComponentModel;

namespace MultiExplorer;

internal sealed partial class FolderCompareDialog
{
    private IContainer? components;
    private TextBox _leftPath = null!;
    private TextBox _rightPath = null!;
    private RoundedButton _browseLeft = null!;
    private RoundedButton _browseRight = null!;
    private DataGridView _grid = null!;
    private Label _status = null!;
    private CheckBox _compareChecksums = null!;
    private RoundedButton btnBulkActions = null!;
    private ContextMenuStrip cmsBulkActions = null!;
    private ToolStripMenuItem miCopyLeftToRight = null!;
    private ToolStripMenuItem miCopyRightToLeft = null!;
    private ToolStripMenuItem miSkipAll = null!;
    private ToolTip tipComparison = null!;
    private RoundedButton _rescan = null!;
    private RoundedButton btnTextCompare = null!;
    private RoundedButton _apply = null!;
    private RoundedButton btnDifferenceFilter = null!;
    private Label lblDifferenceFilterStatus = null!;
    private Label lblComparisonHint = null!;
    private ContextMenuStrip cmsDifferenceFilter = null!;
    private ToolStripMenuItem miHideMatchingDifferences = null!;
    private ToolStripMenuItem miShowAllDifferences = null!;

    protected override void Dispose(bool disposing)
    {
        if (disposing) components?.Dispose();
        base.Dispose(disposing);
    }

    private void InitializeComponent()
    {
        components = new Container();
        tipComparison = new ThemedToolTip(components);
        SuspendLayout();
        Text = "Sync files";
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimumSize = new Size(850, 480);
        ClientSize = new Size(1100, 650);
        Font = SystemFonts.MessageBoxFont;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(18),
            ColumnCount = 1,
            RowCount = 5,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var paths = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 3,
            RowCount = 2,
            Margin = new Padding(0, 0, 0, 10),
        };
        paths.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        paths.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        paths.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        paths.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        paths.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var leftLabel = new Label
        {
            Text = "Left",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
        };
        var rightLabel = new Label
        {
            Text = "Right",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
        };
        _leftPath = new TextBox
        {
            Name = "compareLeftPath",
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
        };
        _rightPath = new TextBox
        {
            Name = "compareRightPath",
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
        };
        _browseLeft = new RoundedButton
        {
            Name = "compareBrowseLeft",
            Text = "...",
            AccessibleName = "Browse for left folder",
            Size = new Size(38, 38),
            MinimumSize = new Size(38, 38),
            Anchor = AnchorStyles.Right,
        };
        _browseRight = new RoundedButton
        {
            Name = "compareBrowseRight",
            Text = "...",
            AccessibleName = "Browse for right folder",
            Size = new Size(38, 38),
            MinimumSize = new Size(38, 38),
            Anchor = AnchorStyles.Right,
        };
        paths.Controls.Add(leftLabel, 0, 0);
        paths.Controls.Add(_leftPath, 1, 0);
        paths.Controls.Add(_browseLeft, 2, 0);
        paths.Controls.Add(rightLabel, 0, 1);
        paths.Controls.Add(_rightPath, 1, 1);
        paths.Controls.Add(_browseRight, 2, 1);
        var pnlOptions = new TableLayoutPanel
        {
            Name = "pnlOptions",
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 3,
            RowCount = 1,
            Margin = new Padding(0, 0, 0, 8),
        };
        pnlOptions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        pnlOptions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        pnlOptions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        pnlOptions.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _compareChecksums = new CheckBox
        {
            Name = "compareChecksums",
            Text = "Compare contents (SHA-256)",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 0, 12, 0),
        };
        tipComparison.SetToolTip(_compareChecksums,
            "Compare file contents using SHA-256 checksums (slower). Reads each file; select Compare again after changing this option.");
        _compareChecksums.CheckedChanged += new EventHandler(compareChecksums_CheckedChanged);
        var actions = new FlowLayoutPanel
        {
            Name = "pnlCommands",
            Dock = DockStyle.Fill,
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0, 0, 0, 10),
        };
        btnBulkActions = new RoundedButton
        {
            Name = "btnBulkActions",
            Text = "Actions ▾",
            AutoSize = true,
            MinimumSize = new Size(115, 38),
        };
        cmsBulkActions = new SyncDropDownMenu(components)
        {
            Name = "cmsBulkActions",
            AutoClose = true,
        };
        miCopyLeftToRight = new ToolStripMenuItem
        {
            Name = "miCopyLeftToRight", Text = "Copy all left → right",
        };
        miCopyRightToLeft = new ToolStripMenuItem
        {
            Name = "miCopyRightToLeft", Text = "Copy all right → left",
        };
        miSkipAll = new ToolStripMenuItem
        {
            Name = "miSkipAll", Text = "Skip all",
        };
        cmsBulkActions.Items.AddRange([miCopyLeftToRight, miCopyRightToLeft, new ToolStripSeparator(), miSkipAll]);
        btnBulkActions.ContextMenuStrip = cmsBulkActions;
        btnBulkActions.Click += new EventHandler(bulkActions_Click);
        btnBulkActions.MouseDown += new MouseEventHandler(bulkActions_MouseDown);
        btnBulkActions.MouseUp += new MouseEventHandler(bulkActions_MouseUp);
        cmsBulkActions.Opening += new CancelEventHandler(bulkActions_Opening);
        _rescan = new RoundedButton
        {
            Name = "compareAgain",
            Text = "Compare again",
            AutoSize = true,
            MinimumSize = new Size(135, 38),
        };
        btnTextCompare = new RoundedButton
        {
            Name = "btnTextCompare", Text = "Compare && merge…", AutoSize = true,
            MinimumSize = new Size(175, 38), Enabled = false,
        };
        btnTextCompare.Click += new EventHandler(textCompare_Click);
        miCopyLeftToRight.Click += new EventHandler(copyAllLeftToRight_Click);
        miCopyRightToLeft.Click += new EventHandler(copyAllRightToLeft_Click);
        miSkipAll.Click += new EventHandler(skipAll_Click);
        _rescan.Click += new EventHandler(rescan_Click);
        actions.Controls.AddRange([_rescan, btnTextCompare, btnBulkActions]);
        tipComparison.SetToolTip(btnBulkActions,
            "Set copy direction or Skip for all shown entries. These choices run only after Review actions.");
        tipComparison.SetToolTip(btnTextCompare,
            "Select a file present in both folders to compare and merge it. You can also double-click its Relative path, Difference, Left or Right value.");

        _grid = new ComparisonGrid
        {
            AutoGenerateColumns = false,
            Name = "comparisonGrid",
            Dock = DockStyle.Fill,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            AllowUserToResizeColumns = true,
            MultiSelect = false,
            RowHeadersVisible = false,
            AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            EditMode = DataGridViewEditMode.EditOnEnter,
            Margin = new Padding(0, 0, 0, 12),
        };
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Relative path", ReadOnly = true,
            SortMode = DataGridViewColumnSortMode.Automatic,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
            Width = 320,
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Difference", ReadOnly = true,
            SortMode = DataGridViewColumnSortMode.Automatic,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = 160,
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Left", ReadOnly = true,
            SortMode = DataGridViewColumnSortMode.Automatic,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = 210,
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Right", ReadOnly = true,
            SortMode = DataGridViewColumnSortMode.Automatic,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = 210,
        });
        _grid.Columns.Add(new DataGridViewComboBoxColumn
        {
            CellTemplate = new ActionComboBoxCell(),
            HeaderText = "Action",
            SortMode = DataGridViewColumnSortMode.Automatic,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = 120,
            FlatStyle = FlatStyle.Flat,
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "leftChecksum",
            HeaderText = "Left checksum (SHA-256)",
            ReadOnly = true,
            Visible = false,
            SortMode = DataGridViewColumnSortMode.Automatic,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
            Width = 600,
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "rightChecksum",
            HeaderText = "Right checksum (SHA-256)",
            ReadOnly = true,
            Visible = false,
            SortMode = DataGridViewColumnSortMode.Automatic,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
            Width = 600,
        });
        foreach (DataGridViewColumn column in _grid.Columns)
        {
            column.Resizable = DataGridViewTriState.True;
            column.MinimumWidth = 24;
        }
        _grid.CellPainting += new DataGridViewCellPaintingEventHandler(OnGridCellPainting);
        _grid.Sorted += new EventHandler(grid_Sorted);
        _grid.CurrentCellDirtyStateChanged += new EventHandler(grid_CurrentCellDirtyStateChanged);
        _grid.CellValueChanged += new DataGridViewCellEventHandler(grid_CellValueChanged);
        _grid.CurrentCellChanged += new EventHandler(textCompareSelection_Changed);
        _grid.CellDoubleClick += new DataGridViewCellEventHandler(textCompare_CellDoubleClick);
        var lblDifferenceFilter = new Label
        {
            Name = "lblDifferenceFilter",
            Text = "Difference:",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(14, 0, 8, 0),
        };
        btnDifferenceFilter = new RoundedButton
        {
            Name = "btnDifferenceFilter",
            Text = "All categories ▾",
            AutoSize = true,
            MinimumSize = new Size(180, 38),
            AccessibleName = "Filter Difference categories",
        };
        lblDifferenceFilterStatus = new Label
        {
            Name = "lblDifferenceFilterStatus",
            AutoSize = true,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleRight,
            MinimumSize = new Size(1, 0),
            Margin = new Padding(0),
            Text = "",
        };
        lblComparisonHint = new Label
        {
            Name = "lblComparisonHint", AutoSize = true, Dock = DockStyle.Fill,
            Text = "Double-click Relative path, Difference, Left or Right to compare files.",
            TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0, 0, 12, 0),
        };
        tipComparison.SetToolTip(lblDifferenceFilterStatus,
            "Actions and review use the shown entries. Hidden entries retain their existing action choices.");
        tipComparison.SetToolTip(btnDifferenceFilter,
            "Filter Difference categories. Hide matches or choose Show all categories to reset the filter.");
        cmsDifferenceFilter = new SyncDropDownMenu(components, closeOnEnter: true)
        {
            Name = "cmsDifferenceFilter",
            AutoClose = true,
        };
        foreach (FolderDifferenceKind kind in Enum.GetValues<FolderDifferenceKind>())
        {
            var item = new DifferenceCategoryMenuItem
            {
                Name = $"miDifference{kind}",
                Text = kind == FolderDifferenceKind.Same ? "Same size/time" : DifferenceLabel(kind),
                Checked = true,
                CheckOnClick = true,
                Tag = kind,
            };
            item.CheckedChanged += new EventHandler(differenceCategory_CheckedChanged);
            cmsDifferenceFilter.Items.Add(item);
        }
        cmsDifferenceFilter.Items.Add(new ToolStripSeparator());
        miHideMatchingDifferences = new ToolStripMenuItem
        {
            Name = "miHideMatchingDifferences",
            Text = "Hide matches",
        };
        miHideMatchingDifferences.Click += new EventHandler(hideMatchingDifferences_Click);
        miShowAllDifferences = new ToolStripMenuItem
        {
            Name = "miShowAllDifferences",
            Text = "Show all categories",
        };
        miShowAllDifferences.Click += new EventHandler(resetDifferenceFilter_Click);
        cmsDifferenceFilter.Items.Add(miHideMatchingDifferences);
        cmsDifferenceFilter.Items.Add(miShowAllDifferences);
        cmsDifferenceFilter.Opening += new CancelEventHandler(differenceFilter_Opening);
        btnDifferenceFilter.ContextMenuStrip = cmsDifferenceFilter;
        btnDifferenceFilter.Click += new EventHandler(differenceFilter_Click);
        btnDifferenceFilter.MouseDown += new MouseEventHandler(differenceFilter_MouseDown);
        btnDifferenceFilter.MouseUp += new MouseEventHandler(differenceFilter_MouseUp);
        actions.Controls.AddRange([lblDifferenceFilter, btnDifferenceFilter]);
        pnlOptions.Controls.Add(_compareChecksums, 0, 0);
        pnlOptions.Controls.Add(lblComparisonHint, 1, 0);
        pnlOptions.Controls.Add(lblDifferenceFilterStatus, 2, 0);
        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 3,
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _status = new Label
        {
            Name = "comparisonStatus",
            Dock = DockStyle.Fill,
            AutoSize = true,
            TextAlign = ContentAlignment.MiddleLeft,
            Text = "Waiting to compare...",
            Margin = new Padding(0, 0, 10, 0),
        };
        _apply = new RoundedButton
        {
            Name = "compareReviewActions",
            Text = "Review actions...",
            AutoSize = true,
            MinimumSize = new Size(150, 38),
            Anchor = AnchorStyles.Right,
            Margin = new Padding(0, 3, 0, 3),
        };
        var close = new RoundedButton
        {
            Name = "compareClose",
            Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel,
            MinimumSize = new Size(110, 38),
            Anchor = AnchorStyles.Right,
            Margin = new Padding(8, 3, 0, 3),
        };
        _apply.Click += new EventHandler(apply_Click);
        footer.Controls.Add(_status, 0, 0);
        footer.Controls.Add(_apply, 1, 0);
        footer.Controls.Add(close, 2, 0);
        _leftPath.TextChanged += new EventHandler(comparisonPath_TextChanged);
        _rightPath.TextChanged += new EventHandler(comparisonPath_TextChanged);
        _browseLeft.Click += new EventHandler(browseLeft_Click);
        _browseRight.Click += new EventHandler(browseRight_Click);

        layout.Controls.Add(paths, 0, 0);
        layout.Controls.Add(actions, 0, 1);
        layout.Controls.Add(pnlOptions, 0, 2);
        layout.Controls.Add(_grid, 0, 3);
        layout.Controls.Add(footer, 0, 4);
        Controls.Add(layout);
        CancelButton = close;
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Shown += new EventHandler(FolderCompareDialog_Shown);
        Deactivate += new EventHandler(FolderCompareDialog_Deactivate);
        FormClosing += new FormClosingEventHandler(FolderCompareDialog_FormClosing);
        Disposed += new EventHandler(FolderCompareDialog_Disposed);
        ResumeLayout(performLayout: true);
    }
}
