#nullable enable

namespace MultiExplorer;

internal sealed partial class BuiltInFileViewerForm
{
    private System.ComponentModel.IContainer? components;
    private TableLayoutPanel tlpViewer = null!;
    private TableLayoutPanel tlpHeader = null!;
    private TableLayoutPanel tlpNavigation = null!;
    private Label lblViewer = null!;
    private Label lblFileName = null!;
    private Label lblStatus = null!;
    private UserControl pnlPreview = null!;
    private RoundedButton btnOpen = null!;
    private RoundedButton btnClose = null!;
    private RoundedButton btnBack = null!;
    private RoundedButton btnForward = null!;

    private void InitializeComponent()
    {
        components = new System.ComponentModel.Container();
        tlpViewer = new TableLayoutPanel();
        tlpHeader = new TableLayoutPanel();
        tlpNavigation = new TableLayoutPanel();
        lblViewer = new Label();
        lblFileName = new Label();
        lblStatus = new Label();
        pnlPreview = new UserControl();
        btnOpen = new RoundedButton();
        btnClose = new RoundedButton();
        btnBack = new RoundedButton();
        btnForward = new RoundedButton();
        SuspendLayout();
        tlpViewer.SuspendLayout();
        tlpHeader.SuspendLayout();
        tlpNavigation.SuspendLayout();
        tlpViewer.Name = "tlpViewer";
        tlpViewer.Dock = DockStyle.Fill;
        tlpViewer.ColumnCount = 1;
        tlpViewer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        tlpViewer.RowCount = 3;
        tlpViewer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpViewer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        tlpViewer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpViewer.Margin = Padding.Empty;
        tlpHeader.Name = "tlpHeader";
        tlpHeader.Dock = DockStyle.Fill;
        tlpHeader.AutoSize = true;
        tlpHeader.Padding = new Padding(10, 8, 10, 8);
        tlpHeader.Margin = Padding.Empty;
        tlpHeader.ColumnCount = 4;
        tlpHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        tlpHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        tlpHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        tlpHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        tlpHeader.RowCount = 1;
        tlpHeader.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        lblViewer.Name = "lblViewer";
        lblViewer.Text = "Built-in viewer";
        lblViewer.AutoSize = true;
        lblViewer.Dock = DockStyle.Fill;
        lblViewer.TextAlign = ContentAlignment.MiddleLeft;
        lblViewer.Margin = new Padding(0, 0, 16, 0);
        lblFileName.Name = "lblFileName";
        lblFileName.Dock = DockStyle.Fill;
        lblFileName.AutoEllipsis = true;
        lblFileName.TextAlign = ContentAlignment.MiddleLeft;
        lblFileName.Margin = new Padding(0, 0, 10, 0);
        btnOpen.Name = "btnOpen";
        btnOpen.UseLightPalette = true;
        btnOpen.Text = "Open";
        btnOpen.AutoSize = true;
        btnOpen.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        btnOpen.MinimumSize = new Size(74, 32);
        btnOpen.Padding = new Padding(12, 3, 12, 3);
        btnOpen.Margin = new Padding(0, 0, 8, 0);
        btnOpen.Click += new EventHandler(btnOpen_Click);
        btnClose.Name = "btnClose";
        btnClose.UseLightPalette = true;
        btnClose.Text = "Close";
        btnClose.AutoSize = true;
        btnClose.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        btnClose.MinimumSize = new Size(74, 32);
        btnClose.Padding = new Padding(12, 3, 12, 3);
        btnClose.Margin = Padding.Empty;
        btnClose.Click += new EventHandler(btnClose_Click);
        pnlPreview.Name = "pnlPreview";
        pnlPreview.AutoScaleDimensions = new SizeF(96, 96);
        pnlPreview.AutoScaleMode = AutoScaleMode.Dpi;
        pnlPreview.Dock = DockStyle.Fill;
        pnlPreview.Margin = Padding.Empty;
        pnlPreview.TabStop = true;
        pnlPreview.TabIndex = 1;
        pnlPreview.Resize += new EventHandler(pnlPreview_Resize);
        lblStatus.Name = "lblStatus";
        lblStatus.Text = "Loading preview…";
        lblStatus.AutoSize = true;
        lblStatus.Dock = DockStyle.Fill;
        lblStatus.Padding = new Padding(8, 3, 0, 3);
        lblStatus.Margin = Padding.Empty;
        tlpNavigation.Name = "tlpNavigation";
        tlpNavigation.Dock = DockStyle.Fill;
        tlpNavigation.AutoSize = true;
        tlpNavigation.Padding = new Padding(10, 6, 10, 6);
        tlpNavigation.Margin = Padding.Empty;
        tlpNavigation.ColumnCount = 3;
        tlpNavigation.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        tlpNavigation.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        tlpNavigation.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        tlpNavigation.RowCount = 1;
        tlpNavigation.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        btnBack.Name = "btnBack";
        btnBack.UseLightPalette = true;
        btnBack.Text = "Back";
        btnBack.Enabled = false;
        btnBack.AutoSize = true;
        btnBack.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        btnBack.MinimumSize = new Size(74, 32);
        btnBack.Padding = new Padding(12, 3, 12, 3);
        btnBack.Margin = new Padding(0, 0, 8, 0);
        btnBack.Click += new EventHandler(btnBack_Click);
        btnForward.Name = "btnForward";
        btnForward.UseLightPalette = true;
        btnForward.Text = "Forward";
        btnForward.Enabled = false;
        btnForward.AutoSize = true;
        btnForward.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        btnForward.MinimumSize = new Size(86, 32);
        btnForward.Padding = new Padding(12, 3, 12, 3);
        btnForward.Margin = new Padding(0, 0, 8, 0);
        btnForward.Click += new EventHandler(btnForward_Click);
        tlpNavigation.Controls.Add(btnBack, 0, 0);
        tlpNavigation.Controls.Add(btnForward, 1, 0);
        tlpNavigation.Controls.Add(lblStatus, 2, 0);
        tlpHeader.Controls.Add(lblViewer, 0, 0);
        tlpHeader.Controls.Add(lblFileName, 1, 0);
        tlpHeader.Controls.Add(btnOpen, 2, 0);
        tlpHeader.Controls.Add(btnClose, 3, 0);
        tlpViewer.Controls.Add(tlpHeader, 0, 0);
        tlpViewer.Controls.Add(pnlPreview, 0, 1);
        tlpViewer.Controls.Add(tlpNavigation, 0, 2);
        Controls.Add(tlpViewer);
        Name = "BuiltInFileViewerForm";
        Text = "MultiExplorer — Built-in viewer";
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(900, 680);
        MinimumSize = new Size(480, 300);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        KeyPreview = true;
        CancelButton = btnClose;
        tlpHeader.ResumeLayout(true);
        tlpNavigation.ResumeLayout(true);
        tlpViewer.ResumeLayout(true);
        ResumeLayout(true);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            RemoveMessageFilter();
            _previewIcon?.Dispose();
            components?.Dispose();
        }
        base.Dispose(disposing);
    }
}
