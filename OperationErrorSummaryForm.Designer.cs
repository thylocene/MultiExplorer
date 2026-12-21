namespace MultiExplorer;

internal sealed partial class OperationErrorSummaryForm
{
    private TableLayoutPanel pnlLayout = null!;
    private Label lblHeading = null!;
    private Label lblSummary = null!;
    private DataGridView dgvErrors = null!;
    private FlowLayoutPanel pnlActions = null!;
    private RoundedButton btnViewLog = null!;
    private RoundedButton btnClose = null!;

    private void InitializeComponent()
    {
        pnlLayout = new TableLayoutPanel();
        lblHeading = new Label();
        lblSummary = new Label();
        dgvErrors = new DataGridView();
        pnlActions = new FlowLayoutPanel();
        btnViewLog = new RoundedButton();
        btnClose = new RoundedButton();
        ((System.ComponentModel.ISupportInitialize)dgvErrors).BeginInit();
        pnlLayout.SuspendLayout();
        pnlActions.SuspendLayout();
        SuspendLayout();

        pnlLayout.Name = "pnlLayout";
        pnlLayout.Dock = DockStyle.Fill;
        pnlLayout.Padding = new Padding(16);
        pnlLayout.ColumnCount = 1;
        pnlLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        pnlLayout.RowCount = 4;
        pnlLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        pnlLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        pnlLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        pnlLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        pnlLayout.Controls.Add(lblHeading, 0, 0);
        pnlLayout.Controls.Add(lblSummary, 0, 1);
        pnlLayout.Controls.Add(dgvErrors, 0, 2);
        pnlLayout.Controls.Add(pnlActions, 0, 3);

        lblHeading.Name = "lblHeading";
        lblHeading.AutoSize = true;
        lblHeading.Dock = DockStyle.Fill;
        lblHeading.Margin = new Padding(0, 0, 0, 8);
        lblHeading.Text = "Some items could not be processed";

        lblSummary.Name = "lblSummary";
        lblSummary.AutoSize = true;
        lblSummary.Dock = DockStyle.Fill;
        lblSummary.Margin = new Padding(0, 0, 0, 12);

        dgvErrors.Name = "dgvErrors";
        dgvErrors.Dock = DockStyle.Fill;
        dgvErrors.Margin = Padding.Empty;
        dgvErrors.ReadOnly = true;
        dgvErrors.AutoGenerateColumns = false;
        dgvErrors.AllowUserToAddRows = false;
        dgvErrors.AllowUserToDeleteRows = false;
        dgvErrors.RowHeadersVisible = false;
        dgvErrors.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        dgvErrors.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        dgvErrors.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
        dgvErrors.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
        dgvErrors.DefaultCellStyle.WrapMode = DataGridViewTriState.False;
        dgvErrors.ShowCellToolTips = true;
        dgvErrors.CellToolTipTextNeeded += new DataGridViewCellToolTipTextNeededEventHandler(dgvErrors_CellToolTipTextNeeded);
        dgvErrors.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "colReason", HeaderText = "Reason", DataPropertyName = "Reason", FillWeight = 45F,
        });
        dgvErrors.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "colPath", HeaderText = "File or folder", DataPropertyName = "Path", FillWeight = 55F,
        });

        pnlActions.Name = "pnlActions";
        pnlActions.AutoSize = true;
        pnlActions.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        pnlActions.Dock = DockStyle.Fill;
        pnlActions.FlowDirection = FlowDirection.RightToLeft;
        pnlActions.WrapContents = true;
        pnlActions.Margin = new Padding(0, 12, 0, 0);
        pnlActions.Controls.Add(btnClose);
        pnlActions.Controls.Add(btnViewLog);

        btnClose.Name = "btnClose";
        btnClose.Text = "Close";
        btnClose.AutoSize = true;
        btnClose.MinimumSize = new Size(90, 34);
        btnClose.Padding = new Padding(12, 4, 12, 4);
        btnClose.Margin = new Padding(8, 0, 0, 0);
        btnClose.DialogResult = DialogResult.OK;
        btnClose.Click += new EventHandler(btnClose_Click);

        btnViewLog.Name = "btnViewLog";
        btnViewLog.Text = "View full log";
        btnViewLog.AutoSize = true;
        btnViewLog.MinimumSize = new Size(120, 34);
        btnViewLog.Padding = new Padding(12, 4, 12, 4);
        btnViewLog.Margin = Padding.Empty;
        btnViewLog.Click += new EventHandler(btnViewLog_Click);

        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(650, 440);
        MinimumSize = new Size(500, 320);
        Controls.Add(pnlLayout);
        AcceptButton = btnClose;
        CancelButton = btnClose;
        ShowIcon = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Text = "Operation summary";
        Shown += new EventHandler(OperationErrorSummaryForm_Shown);
        ((System.ComponentModel.ISupportInitialize)dgvErrors).EndInit();
        pnlActions.ResumeLayout(false);
        pnlActions.PerformLayout();
        pnlLayout.ResumeLayout(false);
        pnlLayout.PerformLayout();
        ResumeLayout(false);
    }
}

