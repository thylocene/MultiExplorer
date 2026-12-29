namespace MultiExplorer;

internal sealed partial class OperationExitDialog
{
    private Label lblMessage = null!;
    private TextBox txtOperationDetails = null!;

    private void InitializeComponent()
    {
        var pnlLayout = new TableLayoutPanel();
        var pnlActions = new TableLayoutPanel();
        lblMessage = new Label();
        txtOperationDetails = new TextBox();
        var btnStayOpen = new RoundedButton();
        var btnCancelAndExit = new RoundedButton();
        var btnWait = new RoundedButton();
        var btnContinue = new RoundedButton();
        SuspendLayout();
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Font = SystemFonts.MessageBoxFont ?? Control.DefaultFont;
        ClientSize = new Size(760, 380);
        MinimumSize = new Size(640, 340);
        pnlLayout.Dock = DockStyle.Fill;
        pnlLayout.ColumnCount = 1;
        pnlLayout.RowCount = 3;
        pnlLayout.Padding = new Padding(20);
        pnlLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        pnlLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        pnlLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        pnlLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        lblMessage.Name = "lblMessage";
        lblMessage.Dock = DockStyle.Fill;
        lblMessage.AutoSize = true;
        lblMessage.Margin = new Padding(0, 0, 0, 16);
        txtOperationDetails.Name = "operationDetails";
        txtOperationDetails.Dock = DockStyle.Fill;
        txtOperationDetails.Multiline = true;
        txtOperationDetails.ReadOnly = true;
        txtOperationDetails.ScrollBars = ScrollBars.Vertical;
        txtOperationDetails.Margin = new Padding(0, 0, 0, 16);
        pnlActions.Name = "operationActions";
        pnlActions.Dock = DockStyle.Fill;
        pnlActions.AutoSize = true;
        pnlActions.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        pnlActions.ColumnCount = 2;
        pnlActions.RowCount = 2;
        pnlActions.Margin = Padding.Empty;
        pnlActions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        pnlActions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        pnlActions.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        pnlActions.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        btnStayOpen.Name = "btnStayOpen";
        btnStayOpen.Text = "Stay open";
        btnCancelAndExit.Name = "btnCancelAndExit";
        btnCancelAndExit.Text = "Cancel then exit";
        btnCancelAndExit.UseDangerBackground = true;
        btnWait.Name = "btnWait";
        btnWait.Text = "Wait then exit";
        btnContinue.Name = "btnContinue";
        btnContinue.Text = "Exit, keep running";
        foreach (RoundedButton button in new[] { btnStayOpen, btnCancelAndExit, btnWait, btnContinue })
        {
            button.AutoSize = true;
            button.Dock = DockStyle.Fill;
            button.MinimumSize = new Size(220, 40);
            button.Margin = new Padding(6);
        }
        btnStayOpen.Click += new EventHandler(btnStayOpen_Click);
        btnCancelAndExit.Click += new EventHandler(btnCancelAndExit_Click);
        btnWait.Click += new EventHandler(btnWait_Click);
        btnContinue.Click += new EventHandler(btnContinue_Click);
        pnlActions.Controls.Add(btnStayOpen, 0, 0);
        pnlActions.Controls.Add(btnCancelAndExit, 1, 0);
        pnlActions.Controls.Add(btnWait, 0, 1);
        pnlActions.Controls.Add(btnContinue, 1, 1);
        pnlLayout.Controls.Add(lblMessage, 0, 0);
        pnlLayout.Controls.Add(txtOperationDetails, 0, 1);
        pnlLayout.Controls.Add(pnlActions, 0, 2);
        Controls.Add(pnlLayout);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        CancelButton = btnStayOpen;
        Shown += new EventHandler(OperationExitDialog_Shown);
        ResumeLayout(true);
    }
}
