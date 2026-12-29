#nullable enable

namespace MultiExplorer;

internal sealed partial class ArchiveExtractionProgressForm
{
    private System.ComponentModel.IContainer? components;
    private Label lblSource = null!;
    private Label lblDestination = null!;
    private Label lblCurrent = null!;
    private Label lblCounts = null!;
    private Label lblElapsed = null!;
    private ProgressBar prgExtraction = null!;
    private RoundedButton btnCancel = null!;
    private System.Windows.Forms.Timer timerProgress = null!;
    private ToolTip toolTip = null!;
    private Icon? _archiveIcon;

    private void InitializeComponent()
    {
        components = new System.ComponentModel.Container();
        var tlpProgress = new TableLayoutPanel();
        var pnlButtons = new FlowLayoutPanel();
        lblSource = new Label();
        lblDestination = new Label();
        lblCurrent = new Label();
        lblCounts = new Label();
        lblElapsed = new Label();
        prgExtraction = new ThemedProgressBar();
        btnCancel = new RoundedButton();
        timerProgress = new System.Windows.Forms.Timer(components);
        toolTip = new ThemedToolTip(components);
        SuspendLayout();
        tlpProgress.Dock = DockStyle.Fill;
        tlpProgress.Padding = new Padding(12);
        tlpProgress.ColumnCount = 1;
        tlpProgress.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        tlpProgress.RowCount = 7;
        tlpProgress.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        tlpProgress.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        tlpProgress.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        tlpProgress.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        tlpProgress.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpProgress.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        tlpProgress.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        lblSource.Name = "lblSource";
        lblDestination.Name = "lblDestination";
        lblCurrent.Name = "lblCurrent";
        foreach (Label label in new[] { lblSource, lblDestination, lblCurrent })
        {
            label.Dock = DockStyle.Fill;
            label.AutoEllipsis = true;
            label.TextAlign = ContentAlignment.MiddleLeft;
            label.Margin = new Padding(0, 0, 0, 4);
        }
        lblCurrent.Text = "Preparing extraction…";
        lblCounts.Name = "lblCounts";
        lblCounts.AutoSize = true;
        lblCounts.Dock = DockStyle.Fill;
        lblCounts.Text = "Checking destination files…";
        lblCounts.Margin = new Padding(0, 5, 0, 5);
        lblElapsed.Name = "lblElapsed";
        lblElapsed.AutoSize = true;
        lblElapsed.Dock = DockStyle.Fill;
        lblElapsed.Text = "Elapsed: 00:00:00";
        prgExtraction.Name = "prgExtraction";
        prgExtraction.Dock = DockStyle.Fill;
        prgExtraction.Style = ProgressBarStyle.Marquee;
        prgExtraction.MarqueeAnimationSpeed = 30;
        prgExtraction.Maximum = 1000;
        pnlButtons.AutoSize = true;
        pnlButtons.Dock = DockStyle.Fill;
        pnlButtons.FlowDirection = FlowDirection.RightToLeft;
        btnCancel.Name = "btnCancel";
        btnCancel.Text = "Cancel";
        btnCancel.AutoSize = true;
        btnCancel.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        btnCancel.MinimumSize = new Size(110, 34);
        btnCancel.Padding = new Padding(12, 6, 12, 6);
        btnCancel.Click += new EventHandler(btnCancel_Click);
        pnlButtons.Controls.Add(btnCancel);
        tlpProgress.Controls.Add(lblSource, 0, 0);
        tlpProgress.Controls.Add(lblDestination, 0, 1);
        tlpProgress.Controls.Add(lblCurrent, 0, 2);
        tlpProgress.Controls.Add(prgExtraction, 0, 3);
        tlpProgress.Controls.Add(lblCounts, 0, 4);
        tlpProgress.Controls.Add(lblElapsed, 0, 5);
        tlpProgress.Controls.Add(pnlButtons, 0, 6);
        timerProgress.Interval = 100;
        timerProgress.Tick += new EventHandler(timerProgress_Tick);
        Controls.Add(tlpProgress);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScroll = true;
        ClientSize = new Size(560, 270);
        MinimumSize = new Size(360, 280);
        Text = "Extracting archive files";
        ShowInTaskbar = false;
        if (_compressing)
        {
            ShowInTaskbar = true;
            MinimizeBox = true;
            ShowIcon = true;
            _archiveIcon = ArchiveWindowIdentity.CreateIcon();
            Icon = _archiveIcon;
        }
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        CancelButton = btnCancel;
        FormClosing += new FormClosingEventHandler(ArchiveExtractionProgressForm_FormClosing);
        ResumeLayout(true);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            components?.Dispose();
            _archiveIcon?.Dispose();
            _archiveIcon = null;
        }
        base.Dispose(disposing);
    }
}
