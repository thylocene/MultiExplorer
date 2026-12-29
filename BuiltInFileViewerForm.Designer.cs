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
    private Label lblLoading = null!;
    private BusySpinner spnLoading = null!;
    private Panel pnlPreviewContainer = null!;
    private TableLayoutPanel tlpLoading = null!;
    private TableLayoutPanel tlpLoadingContent = null!;
    private Font? loadingFont;
    private UserControl pnlPreview = null!;
    private RichTextBox rtbTextPreview = null!;
    private ImageZoomView picImagePreview = null!;
    private TableLayoutPanel tlpPreviousFile = null!;
    private TableLayoutPanel tlpNextFile = null!;
    private RoundedButton btnPreviousFile = null!;
    private RoundedButton btnNextFile = null!;
    private System.Windows.Forms.Timer tmrNavigationHover = null!;
    private RoundedButton btnZoomOut = null!;
    private RoundedButton btnZoomIn = null!;
    private ZoomTrackBar trkZoom = null!;
    private RoundedButton btnZoomLevel = null!;
    private ContextMenuStrip cmsZoomLevel = null!;
    private RoundedButton btnImageCopy = null!;
    private RoundedButton btnImageInfo = null!;
    private ThemedToolTip tipImageInfo = null!;
    private Font? textPreviewFont;
    private RoundedButton btnOpen = null!;
    private RoundedButton btnClose = null!;

    private void InitializeComponent()
    {
        components = new System.ComponentModel.Container();
        tlpViewer = new TableLayoutPanel();
        tlpHeader = new TableLayoutPanel();
        tlpNavigation = new TableLayoutPanel();
        lblViewer = new Label();
        lblFileName = new Label();
        lblStatus = new Label();
        lblLoading = new Label();
        spnLoading = new BusySpinner();
        pnlPreviewContainer = new Panel();
        tlpLoading = new TableLayoutPanel();
        tlpLoadingContent = new TableLayoutPanel();
        loadingFont = new Font("Segoe UI", 11F, FontStyle.Regular, GraphicsUnit.Point);
        pnlPreview = new UserControl();
        rtbTextPreview = new RichTextBox();
        picImagePreview = new ImageZoomView();
        tlpPreviousFile = new TableLayoutPanel();
        tlpNextFile = new TableLayoutPanel();
        btnPreviousFile = new RoundedButton
        {
            Borderless = true,
            UseSurfaceBackground = true,
            UseMetadataPanelBackground = true,
            CornerRadius = 9f,
            BackColor = Color.Transparent
        };
        btnNextFile = new RoundedButton
        {
            Borderless = true,
            UseSurfaceBackground = true,
            UseMetadataPanelBackground = true,
            CornerRadius = 9f,
            BackColor = Color.Transparent
        };
        tmrNavigationHover = new System.Windows.Forms.Timer(components);
        textPreviewFont = new Font("Consolas", 10.5F, FontStyle.Regular, GraphicsUnit.Point);
        btnOpen = new RoundedButton();
        btnClose = new RoundedButton();
        btnZoomOut = new RoundedButton();
        btnZoomIn = new RoundedButton();
        trkZoom = new ZoomTrackBar();
        btnZoomLevel = new RoundedButton();
        cmsZoomLevel = new ContextMenuStrip(components);
        btnImageCopy = new RoundedButton();
        btnImageInfo = new RoundedButton();
        tipImageInfo = new ThemedToolTip(components)
        {
            InitialDelay = 0,
            AutoPopDelay = 20000,
            ShowAlways = true,
            ToolTipIcon = ToolTipIcon.None
        };
        SuspendLayout();
        tlpViewer.SuspendLayout();
        tlpHeader.SuspendLayout();
        tlpNavigation.SuspendLayout();
        pnlPreviewContainer.SuspendLayout();
        tlpLoading.SuspendLayout();
        tlpLoadingContent.SuspendLayout();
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
        lblFileName.Visible = false;
        btnOpen.Name = "btnOpen";
        btnOpen.Text = "Open";
        btnOpen.AutoSize = true;
        btnOpen.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        btnOpen.MinimumSize = new Size(74, 32);
        btnOpen.Padding = new Padding(12, 3, 12, 3);
        btnOpen.Margin = new Padding(0, 0, 8, 0);
        btnOpen.Click += new EventHandler(btnOpen_Click);
        btnClose.Name = "btnClose";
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
        rtbTextPreview.Name = "rtbTextPreview";
        rtbTextPreview.Dock = DockStyle.Fill;
        rtbTextPreview.BorderStyle = BorderStyle.None;
        rtbTextPreview.Font = textPreviewFont;
        rtbTextPreview.ReadOnly = true;
        rtbTextPreview.DetectUrls = false;
        rtbTextPreview.WordWrap = false;
        rtbTextPreview.ScrollBars = RichTextBoxScrollBars.Both;
        rtbTextPreview.Visible = false;
        rtbTextPreview.Margin = Padding.Empty;
        picImagePreview.Name = "picImagePreview";
        picImagePreview.Dock = DockStyle.Fill;
        picImagePreview.Visible = false;
        picImagePreview.TabStop = false;
        picImagePreview.Margin = Padding.Empty;
        picImagePreview.AccessibleName = "Image preview";
        btnPreviousFile.Name = "btnPreviousFile";
        btnPreviousFile.Text = "◀";
        btnPreviousFile.AccessibleName = "Previous file of this type";
        btnPreviousFile.Size = new Size(48, 54);
        btnPreviousFile.Anchor = AnchorStyles.None;
        btnPreviousFile.Click += new EventHandler(btnPreviousFile_Click);
        btnNextFile.Name = "btnNextFile";
        btnNextFile.Text = "▶";
        btnNextFile.AccessibleName = "Next file of this type";
        btnNextFile.Size = new Size(48, 54);
        btnNextFile.Anchor = AnchorStyles.None;
        btnNextFile.Click += new EventHandler(btnNextFile_Click);
        tmrNavigationHover.Interval = 40;
        tmrNavigationHover.Enabled = false;
        tmrNavigationHover.Tick += new EventHandler(tmrNavigationHover_Tick);
        tlpPreviousFile.Name = "tlpPreviousFile";
        tlpPreviousFile.Dock = DockStyle.None;
        tlpPreviousFile.Size = new Size(48, 54);
        tlpPreviousFile.BackColor = Color.Transparent;
        tlpPreviousFile.ColumnCount = 1;
        tlpPreviousFile.RowCount = 3;
        tlpPreviousFile.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        tlpPreviousFile.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpPreviousFile.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        tlpPreviousFile.Visible = false;
        tlpNextFile.Name = "tlpNextFile";
        tlpNextFile.Dock = DockStyle.None;
        tlpNextFile.Size = new Size(48, 54);
        tlpNextFile.BackColor = Color.Transparent;
        tlpNextFile.ColumnCount = 1;
        tlpNextFile.RowCount = 3;
        tlpNextFile.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        tlpNextFile.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpNextFile.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        tlpNextFile.Visible = false;
        pnlPreviewContainer.Name = "pnlPreviewContainer";
        pnlPreviewContainer.Dock = DockStyle.Fill;
        pnlPreviewContainer.Margin = Padding.Empty;
        pnlPreviewContainer.Resize += new EventHandler(pnlPreviewContainer_Resize);
        tlpLoading.Name = "tlpLoading";
        tlpLoading.Dock = DockStyle.Fill;
        tlpLoading.Margin = Padding.Empty;
        tlpLoading.ColumnCount = 3;
        tlpLoading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        tlpLoading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        tlpLoading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        tlpLoading.RowCount = 3;
        tlpLoading.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        tlpLoading.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpLoading.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        tlpLoading.Visible = false;
        tlpLoadingContent.Name = "tlpLoadingContent";
        tlpLoadingContent.AutoSize = true;
        tlpLoadingContent.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        tlpLoadingContent.Anchor = AnchorStyles.None;
        tlpLoadingContent.Margin = Padding.Empty;
        tlpLoadingContent.ColumnCount = 1;
        tlpLoadingContent.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        tlpLoadingContent.RowCount = 2;
        tlpLoadingContent.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpLoadingContent.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        lblLoading.Name = "lblLoading";
        lblLoading.Text = "Loading preview…";
        lblLoading.AutoSize = true;
        lblLoading.Anchor = AnchorStyles.None;
        lblLoading.Margin = Padding.Empty;
        lblLoading.Font = loadingFont;
        lblLoading.TextAlign = ContentAlignment.MiddleCenter;
        lblStatus.Name = "lblStatus";
        lblStatus.Text = "Loading preview…";
        lblStatus.AutoSize = true;
        lblStatus.Dock = DockStyle.Fill;
        lblStatus.Padding = new Padding(8, 3, 0, 3);
        lblStatus.Margin = Padding.Empty;
        spnLoading.Name = "spnLoading";
        spnLoading.Size = new Size(72, 72);
        spnLoading.MinimumSize = new Size(72, 72);
        spnLoading.Anchor = AnchorStyles.None;
        spnLoading.Margin = new Padding(16, 0, 16, 14);
        tlpNavigation.Name = "tlpNavigation";
        tlpNavigation.Dock = DockStyle.Fill;
        tlpNavigation.AutoSize = true;
        tlpNavigation.Padding = new Padding(8, 2, 8, 2);
        tlpNavigation.Margin = Padding.Empty;
        tlpNavigation.ColumnCount = 7;
        tlpNavigation.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 6; i++) tlpNavigation.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        tlpNavigation.RowCount = 1;
        tlpNavigation.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        cmsZoomLevel.Name = "cmsZoomLevel";
        cmsZoomLevel.ShowImageMargin = false;
        BuildZoomLevelMenu();
        btnZoomLevel.Name = "btnZoomLevel";
        btnZoomLevel.Text = "100% \u25BE";
        btnZoomLevel.AccessibleName = "Zoom level";
        btnZoomLevel.AutoSize = true;
        btnZoomLevel.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        btnZoomLevel.MinimumSize = new Size(74, 24);
        btnZoomLevel.Margin = new Padding(0, 0, 4, 0);
        btnZoomLevel.Padding = new Padding(8, 1, 8, 1);
        btnZoomLevel.TextAlign = ContentAlignment.MiddleCenter;
        btnZoomLevel.Click += new EventHandler(btnZoomLevel_Click);
        btnZoomOut.Name = "btnZoomOut";
        btnZoomOut.Glyph = StatusGlyph.ZoomOut;
        btnZoomOut.AccessibleName = "Zoom out";
        btnZoomOut.Size = new Size(32, 26);
        btnZoomOut.Margin = new Padding(0, 0, 2, 0);
        btnZoomOut.Click += new EventHandler(btnZoomOut_Click);
        btnZoomIn.Name = "btnZoomIn";
        btnZoomIn.Glyph = StatusGlyph.ZoomIn;
        btnZoomIn.AccessibleName = "Zoom in";
        btnZoomIn.Size = new Size(32, 26);
        btnZoomIn.Margin = new Padding(2, 0, 0, 0);
        btnZoomIn.Click += new EventHandler(btnZoomIn_Click);
        trkZoom.Name = "trkZoom";
        trkZoom.AccessibleName = "Zoom";
        trkZoom.Minimum = 10;
        trkZoom.Maximum = 800;
        trkZoom.Value = 100;
        trkZoom.AutoSize = false;
        trkZoom.Size = new Size(140, 26);
        trkZoom.Margin = Padding.Empty;
        trkZoom.ValueChanged += new EventHandler(trkZoom_ValueChanged);
        btnImageCopy.Name = "btnImageCopy";
        btnImageCopy.Glyph = StatusGlyph.Copy;
        btnImageCopy.AccessibleName = "Copy image";
        tipImageInfo.SetToolTip(btnImageCopy, "Copy image");
        btnImageCopy.Size = new Size(26, 26);
        btnImageCopy.Margin = new Padding(2, 0, 0, 0);
        btnImageCopy.Visible = false;
        btnImageCopy.Click += new EventHandler(btnImageCopy_Click);
        btnImageInfo.Name = "btnImageInfo";
        btnImageInfo.Glyph = StatusGlyph.Info;
        btnImageInfo.AccessibleName = "Image information";
        tipImageInfo.SetToolTip(btnImageInfo, "Show image information");
        btnImageInfo.Size = new Size(26, 26);
        btnImageInfo.Margin = new Padding(2, 0, 0, 0);
        btnImageInfo.Visible = false;
        btnImageInfo.Click += new EventHandler(btnImageInfo_Click);
        tlpNavigation.Controls.Add(lblStatus, 0, 0);
        tlpNavigation.Controls.Add(btnZoomLevel, 1, 0);
        tlpNavigation.Controls.Add(btnZoomOut, 2, 0);
        tlpNavigation.Controls.Add(trkZoom, 3, 0);
        tlpNavigation.Controls.Add(btnZoomIn, 4, 0);
        tlpNavigation.Controls.Add(btnImageCopy, 5, 0);
        tlpNavigation.Controls.Add(btnImageInfo, 6, 0);
        tlpLoadingContent.Controls.Add(spnLoading, 0, 0);
        tlpLoadingContent.Controls.Add(lblLoading, 0, 1);
        tlpLoading.Controls.Add(tlpLoadingContent, 1, 1);
        pnlPreviewContainer.Controls.Add(pnlPreview);
        pnlPreviewContainer.Controls.Add(rtbTextPreview);
        pnlPreviewContainer.Controls.Add(picImagePreview);
        pnlPreviewContainer.Controls.Add(btnPreviousFile);
        pnlPreviewContainer.Controls.Add(btnNextFile);
        pnlPreviewContainer.Controls.Add(tlpLoading);
        tlpLoading.BringToFront();
        tlpHeader.Controls.Add(lblViewer, 0, 0);
        tlpHeader.Controls.Add(btnOpen, 2, 0);
        tlpHeader.Controls.Add(btnClose, 3, 0);
        tlpViewer.Controls.Add(tlpHeader, 0, 0);
        tlpViewer.Controls.Add(pnlPreviewContainer, 0, 1);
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
        tlpLoadingContent.ResumeLayout(true);
        tlpLoading.ResumeLayout(true);
        pnlPreviewContainer.ResumeLayout(true);
        tlpViewer.ResumeLayout(true);
        ResumeLayout(true);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            RemoveMessageFilter();
            ClearImagePreview();
            _previewIcon?.Dispose();
            loadingFont?.Dispose();
            textPreviewFont?.Dispose();
            components?.Dispose();
        }
        base.Dispose(disposing);
    }
}
