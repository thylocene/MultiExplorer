#nullable enable

namespace MultiExplorer;

internal sealed partial class CopyConflictReviewDialog
{
    private ConflictGrid _grid = null!;
    private CheckBox _sourceHeader = null!;
    private CheckBox _destinationHeader = null!;
    private CheckBox _skipMatching = null!;
    private Label lblInstructions = null!;
    private Font? _dialogFont;
    private Font? _headingFont;

    private void InitializeComponent()
    {

        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;
        ClientSize = new Size(820, 600);
        MinimumSize = new Size(580, 360);
        _dialogFont = new Font("Segoe UI", 10);
        _headingFont = new Font(_dialogFont.FontFamily, 13);
        Font = _dialogFont;
        BackColor = ThemeManager.Background;
        ForeColor = ThemeManager.Text;

        var pnlLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Padding = new Padding(20),
        };
        pnlLayout.ColumnStyles.Add(new(SizeType.Percent, 100));
        pnlLayout.RowStyles.Add(new(SizeType.AutoSize));
        pnlLayout.RowStyles.Add(new(SizeType.AutoSize));
        pnlLayout.RowStyles.Add(new(SizeType.AutoSize));
        pnlLayout.RowStyles.Add(new(SizeType.Percent, 100));
        pnlLayout.RowStyles.Add(new(SizeType.AutoSize));
        pnlLayout.RowStyles.Add(new(SizeType.AutoSize));
        pnlLayout.Controls.Add(new Label
        {
            Text = "Which files do you want to keep?", AutoSize = true, Dock = DockStyle.Fill,
            Font = _headingFont, Margin = new Padding(0, 0, 0, 8),
        }, 0, 0);
        pnlLayout.Controls.Add(lblInstructions = new Label
        {
            Text = "Select both versions to keep both. The copied file will have a number added to its name.\n"
                + "Files left unselected are skipped.",
            AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 16),
        }, 0, 1);
        var pnlHeaders = new TableLayoutPanel
        {
            AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2, Margin = Padding.Empty,
        };
        pnlHeaders.ColumnStyles.Add(new(SizeType.Percent, 50));
        pnlHeaders.ColumnStyles.Add(new(SizeType.Percent, 50));
        _sourceHeader = new CheckBox
        {
            Text = "Files being copied", AutoSize = true, Dock = DockStyle.Fill, AutoCheck = false, ThreeState = true,
            Margin = new Padding(0, 0, 8, 0),
        };
        _toolTip.SetToolTip(_sourceHeader, "Select or clear all source files. Select only the source to replace the destination.");
        _sourceHeader.Click += new EventHandler(sourceHeader_Click);
        _destinationHeader = new CheckBox
        {
            Text = "Files already in the destination", AutoSize = true, Dock = DockStyle.Fill, AutoCheck = false, ThreeState = true,
            Margin = new Padding(0, 0, 8, 0),
        };
        _toolTip.SetToolTip(_destinationHeader, "Select or clear all destination files. Select both versions to keep both.");
        _destinationHeader.Click += new EventHandler(destinationHeader_Click);
        pnlHeaders.Controls.Add(_sourceHeader, 0, 0);
        pnlHeaders.Controls.Add(_destinationHeader, 1, 0);
        pnlLayout.Controls.Add(pnlHeaders, 0, 2);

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
        _grid.CellValueNeeded += new DataGridViewCellValueEventHandler(grid_CellValueNeeded);
        _grid.CellValuePushed += new DataGridViewCellValueEventHandler(grid_CellValuePushed);
        _grid.CurrentCellDirtyStateChanged += new EventHandler(grid_CurrentCellDirtyStateChanged);
        _grid.CellBeginEdit += new DataGridViewCellCancelEventHandler(grid_CellBeginEdit);
        _grid.CellPainting += new DataGridViewCellPaintingEventHandler(PaintDetails);
        _grid.CellToolTipTextNeeded += new DataGridViewCellToolTipTextNeededEventHandler(grid_CellToolTipTextNeeded);

        pnlLayout.Controls.Add(_grid, 0, 3);

        _skipMatching = new CheckBox
        {
            Name = "SkipMatching", Text = "Skip files with the same date and size",
            AutoSize = true, Dock = DockStyle.Fill, Enabled = false,
            Margin = new Padding(0, 4, 0, 12),
        };
        _toolTip.SetToolTip(_skipMatching, "Keep destination files whose size and last modified time match. File contents are not compared.");
        _skipMatching.CheckedChanged += new EventHandler(skipMatching_CheckedChanged);
        pnlLayout.Controls.Add(_skipMatching, 0, 4);
        var pnlActions = new FlowLayoutPanel
        {
            AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false, Margin = Padding.Empty,
        };
        var btnCancel = new RoundedButton
        {
            Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(112, 38), Padding = new Padding(12, 6, 12, 6),
            Margin = new Padding(8, 0, 0, 0), BackColor = ThemeManager.Surface, ForeColor = ThemeManager.Text,
        };
        var btnContinue = new RoundedButton
        {
            Text = "Continue", DialogResult = DialogResult.OK, UseDangerBackground = true,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(112, 38), Padding = new Padding(12, 6, 12, 6),
            Margin = new Padding(8, 0, 0, 0), BackColor = ThemeManager.Surface, ForeColor = ThemeManager.Text,
        };
        btnContinue.Click += new EventHandler(continue_Click);
        pnlActions.Controls.Add(btnCancel);
        pnlActions.Controls.Add(btnContinue);
        pnlLayout.Controls.Add(pnlActions, 0, 5);
        Controls.Add(pnlLayout);
        AcceptButton = btnContinue;
        CancelButton = btnCancel;
        ActiveControl = _grid;
    }

}
