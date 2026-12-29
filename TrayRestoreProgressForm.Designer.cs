#nullable enable

namespace MultiExplorer;

internal sealed partial class TrayRestoreProgressForm
{
    private System.ComponentModel.IContainer? components;
    private TableLayoutPanel tlpContent = null!;
    private Label lblStatus = null!;
    private RoundedButton btnCancel = null!;

    protected override void Dispose(bool disposing)
    {
        if (disposing) components?.Dispose();
        base.Dispose(disposing);
    }

    private void InitializeComponent()
    {
        components = new System.ComponentModel.Container();
        tlpContent = new TableLayoutPanel();
        lblStatus = new Label();
        btnCancel = new RoundedButton();
        SuspendLayout();
        tlpContent.SuspendLayout();
        tlpContent.ColumnCount = 1;
        tlpContent.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        tlpContent.RowCount = 2;
        tlpContent.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        tlpContent.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpContent.Dock = DockStyle.Fill;
        tlpContent.Padding = new Padding(20);
        tlpContent.Controls.Add(lblStatus, 0, 0);
        tlpContent.Controls.Add(btnCancel, 0, 1);
        lblStatus.Name = "lblStatus";
        lblStatus.Text = "Restoring folder views…\r\nWaiting for Windows. You can cancel and open MultiExplorer again later.";
        lblStatus.AutoSize = true;
        lblStatus.Dock = DockStyle.Fill;
        lblStatus.Margin = new Padding(0, 0, 0, 16);
        btnCancel.Name = "btnCancel";
        btnCancel.Text = "Keep in tray";
        btnCancel.AutoSize = true;
        btnCancel.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        btnCancel.Padding = new Padding(16, 8, 16, 8);
        btnCancel.Anchor = AnchorStyles.Right;
        btnCancel.Margin = Padding.Empty;
        btnCancel.Click += new EventHandler(btnCancel_Click);
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(430, 185);
        MinimumSize = new Size(380, 210);
        Controls.Add(tlpContent);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        Text = "MultiExplorer";
        CancelButton = btnCancel;
        tlpContent.ResumeLayout(false);
        tlpContent.PerformLayout();
        ResumeLayout(false);
    }
}
