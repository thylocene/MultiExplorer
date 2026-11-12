namespace MultiExplorer;

internal sealed partial class ArchiveExtractDialog
{
    private TextBox txtDestination = null!;
    private CheckBox chkOverwrite = null!;

    private void InitializeComponent()
    {
        var pnlLayout = new TableLayoutPanel();
        var lblDestination = new Label();
        txtDestination = new TextBox();
        chkOverwrite = new CheckBox();
        var btnBrowse = new RoundedButton();
        var pnlButtons = new FlowLayoutPanel();
        var btnExtract = new RoundedButton();
        var btnCancel = new RoundedButton();
        SuspendLayout();
        pnlLayout.Dock = DockStyle.Fill;
        pnlLayout.Padding = new Padding(16);
        pnlLayout.ColumnCount = 2;
        pnlLayout.RowCount = 4;
        pnlLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        pnlLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (int row = 0; row < 4; row++) pnlLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        lblDestination.Text = "Extract to folder:";
        lblDestination.AutoSize = true;
        lblDestination.Margin = new Padding(3, 3, 3, 8);
        pnlLayout.Controls.Add(lblDestination, 0, 0);
        pnlLayout.SetColumnSpan(lblDestination, 2);
        txtDestination.Name = "txtDestination";
        txtDestination.AccessibleName = "Extraction destination";
        txtDestination.Dock = DockStyle.Fill;
        txtDestination.Margin = new Padding(3, 8, 8, 8);
        pnlLayout.Controls.Add(txtDestination, 0, 1);
        btnBrowse.Text = "Browse…";
        btnBrowse.AutoSize = true;
        btnBrowse.Padding = new Padding(12, 6, 12, 6);
        btnBrowse.Click += new EventHandler(btnBrowse_Click);
        pnlLayout.Controls.Add(btnBrowse, 1, 1);
        chkOverwrite.Name = "chkOverwrite";
        chkOverwrite.Text = "Replace existing files (otherwise skip them)";
        chkOverwrite.AutoSize = true;
        chkOverwrite.Margin = new Padding(3, 12, 3, 12);
        pnlLayout.Controls.Add(chkOverwrite, 0, 2);
        pnlLayout.SetColumnSpan(chkOverwrite, 2);
        pnlButtons.AutoSize = true;
        pnlButtons.Dock = DockStyle.Fill;
        pnlButtons.FlowDirection = FlowDirection.RightToLeft;
        btnCancel.Text = "Cancel";
        btnCancel.AutoSize = true;
        btnCancel.Padding = new Padding(16, 7, 16, 7);
        btnCancel.DialogResult = DialogResult.Cancel;
        btnExtract.Text = "Extract";
        btnExtract.AutoSize = true;
        btnExtract.Padding = new Padding(16, 7, 16, 7);
        btnExtract.Click += new EventHandler(btnExtract_Click);
        pnlButtons.Controls.Add(btnCancel);
        pnlButtons.Controls.Add(btnExtract);
        pnlLayout.Controls.Add(pnlButtons, 0, 3);
        pnlLayout.SetColumnSpan(pnlButtons, 2);
        Controls.Add(pnlLayout);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(590, 220);
        MinimumSize = new Size(500, 260);
        Text = "Extract archive";
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MaximizeBox = false;
        MinimizeBox = false;
        AcceptButton = btnExtract;
        CancelButton = btnCancel;
        Shown += new EventHandler(ArchiveExtractDialog_Shown);
        ResumeLayout(true);
    }
}
