#nullable enable

namespace MultiExplorer;

partial class BreadcrumbFolderPopup
{
    private System.ComponentModel.IContainer? components;
    private TableLayoutPanel pnlLayout = null!;
    private Label lblFilter = null!;
    private Label lblParent = null!;
    private TableLayoutPanel pnlSearch = null!;
    private Panel pnlSearchIcon = null!;
    private TextBox txtFilter = null!;
    private RoundedButton btnClear = null!;
    private ListView lvwFolders = null!;
    private ColumnHeader colFolder = null!;
    private TableLayoutPanel pnlFooter = null!;
    private Label lblStatus = null!;
    private Label lblHint = null!;
    private ImageList imlRowHeight = null!;
    private ToolTip tipContext = null!;
    private System.Windows.Forms.Timer tmrFolderUpdates = null!;
    private Font? popupFont;
    private Font? titleFont;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            CancelOperations();
            components?.Dispose();
        }
        base.Dispose(disposing);
        if (disposing)
        {
            DisposeAppearanceResources();
            popupFont?.Dispose();
            titleFont?.Dispose();
        }
    }

    private void InitializeComponent()
    {
        components = new System.ComponentModel.Container();
        pnlLayout = new TableLayoutPanel();
        lblFilter = new Label();
        lblParent = new Label();
        pnlSearch = new TableLayoutPanel();
        pnlSearchIcon = new Panel();
        txtFilter = new TextBox();
        btnClear = new RoundedButton { Borderless = true };
        lvwFolders = new FolderListView();
        colFolder = new ColumnHeader();
        pnlFooter = new TableLayoutPanel();
        lblStatus = new Label();
        lblHint = new Label();
        imlRowHeight = new ImageList(components);
        tipContext = new ToolTip(components);
        tmrFolderUpdates = new System.Windows.Forms.Timer(components);
        popupFont = new Font("Segoe UI", 10F);
        titleFont = new Font("Segoe UI", 11F, FontStyle.Bold);
        pnlLayout.SuspendLayout();
        pnlSearch.SuspendLayout();
        pnlFooter.SuspendLayout();
        SuspendLayout();
        //
        // pnlLayout
        //
        pnlLayout.ColumnCount = 1;
        pnlLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        pnlLayout.Controls.Add(lblFilter, 0, 0);
        pnlLayout.Controls.Add(lblParent, 0, 1);
        pnlLayout.Controls.Add(pnlSearch, 0, 2);
        pnlLayout.Controls.Add(lvwFolders, 0, 3);
        pnlLayout.Controls.Add(pnlFooter, 0, 4);
        pnlLayout.Dock = DockStyle.Fill;
        pnlLayout.Margin = new Padding(0);
        pnlLayout.Name = "pnlLayout";
        pnlLayout.Padding = new Padding(12, 12, 12, 8);
        pnlLayout.RowCount = 5;
        pnlLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        pnlLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30F));
        pnlLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 52F));
        pnlLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        pnlLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36F));
        //
        // lblFilter
        //
        lblFilter.AutoSize = true;
        lblFilter.Dock = DockStyle.Fill;
        lblFilter.Font = titleFont;
        lblFilter.Margin = new Padding(2, 0, 0, 4);
        lblFilter.Name = "lblFilter";
        lblFilter.Text = "Find a folder";
        //
        // lblParent
        //
        lblParent.AutoEllipsis = true;
        lblParent.Dock = DockStyle.Fill;
        lblParent.Margin = new Padding(2, 0, 2, 10);
        lblParent.Name = "lblParent";
        lblParent.TextAlign = ContentAlignment.MiddleLeft;
        //
        // pnlSearch
        //
        pnlSearch.ColumnCount = 3;
        pnlSearch.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 28F));
        pnlSearch.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        pnlSearch.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 28F));
        pnlSearch.Controls.Add(pnlSearchIcon, 0, 0);
        pnlSearch.Controls.Add(txtFilter, 1, 0);
        pnlSearch.Controls.Add(btnClear, 2, 0);
        pnlSearch.Dock = DockStyle.Fill;
        pnlSearch.Margin = new Padding(0, 0, 0, 12);
        pnlSearch.Name = "pnlSearch";
        pnlSearch.Padding = new Padding(8, 4, 4, 4);
        pnlSearch.RowCount = 1;
        pnlSearch.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        pnlSearch.Paint += new PaintEventHandler(pnlSearch_Paint);
        //
        // pnlSearchIcon
        //
        pnlSearchIcon.Dock = DockStyle.Fill;
        pnlSearchIcon.Margin = new Padding(0);
        pnlSearchIcon.Name = "pnlSearchIcon";
        pnlSearchIcon.Paint += new PaintEventHandler(pnlSearchIcon_Paint);
        //
        // txtFilter
        //
        txtFilter.AccessibleName = "Filter subfolders";
        txtFilter.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        txtFilter.BorderStyle = BorderStyle.None;
        txtFilter.Margin = new Padding(0, 0, 4, 0);
        txtFilter.Name = "txtFilter";
        txtFilter.PlaceholderText = "Find a folder…";
        txtFilter.TabIndex = 0;
        txtFilter.TextChanged += new EventHandler(txtFilter_TextChanged);
        txtFilter.GotFocus += new EventHandler(SearchFocusChanged);
        txtFilter.LostFocus += new EventHandler(SearchFocusChanged);
        //
        // btnClear
        //
        btnClear.AccessibleName = "Clear folder filter";
        btnClear.Dock = DockStyle.Fill;
        btnClear.Margin = new Padding(0);
        btnClear.Name = "btnClear";
        btnClear.TabIndex = 1;
        btnClear.Text = "×";
        btnClear.Visible = false;
        btnClear.Click += new EventHandler(btnClear_Click);
        btnClear.GotFocus += new EventHandler(SearchFocusChanged);
        btnClear.LostFocus += new EventHandler(SearchFocusChanged);
        //
        // lvwFolders
        //
        lvwFolders.AccessibleName = "Subfolders";
        lvwFolders.BorderStyle = BorderStyle.None;
        lvwFolders.Columns.AddRange([colFolder]);
        lvwFolders.Dock = DockStyle.Fill;
        lvwFolders.FullRowSelect = true;
        lvwFolders.HeaderStyle = ColumnHeaderStyle.None;
        lvwFolders.HideSelection = false;
        lvwFolders.Margin = new Padding(0);
        lvwFolders.MultiSelect = false;
        lvwFolders.Name = "lvwFolders";
        lvwFolders.OwnerDraw = true;
        lvwFolders.ShowItemToolTips = true;
        lvwFolders.SmallImageList = imlRowHeight;
        lvwFolders.TabIndex = 2;
        lvwFolders.UseCompatibleStateImageBehavior = false;
        lvwFolders.View = View.Details;
        lvwFolders.VirtualMode = true;
        lvwFolders.ClientSizeChanged += new EventHandler(lvwFolders_ClientSizeChanged);
        lvwFolders.DrawItem += new DrawListViewItemEventHandler(lvwFolders_DrawItem);
        lvwFolders.DrawSubItem += new DrawListViewSubItemEventHandler(lvwFolders_DrawSubItem);
        lvwFolders.MouseDown += new MouseEventHandler(lvwFolders_MouseDown);
        lvwFolders.MouseClick += new MouseEventHandler(lvwFolders_MouseClick);
        lvwFolders.MouseMove += new MouseEventHandler(lvwFolders_MouseMove);
        lvwFolders.MouseLeave += new EventHandler(lvwFolders_MouseLeave);
        lvwFolders.RetrieveVirtualItem += new RetrieveVirtualItemEventHandler(lvwFolders_RetrieveVirtualItem);
        lvwFolders.SearchForVirtualItem += new SearchForVirtualItemEventHandler(lvwFolders_SearchForVirtualItem);
        colFolder.Text = "Folder";
        colFolder.Width = 380;
        imlRowHeight.ColorDepth = ColorDepth.Depth32Bit;
        imlRowHeight.ImageSize = new Size(1, 34);
        //
        // pnlFooter
        //
        pnlFooter.ColumnCount = 2;
        pnlFooter.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        pnlFooter.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        pnlFooter.Controls.Add(lblStatus, 0, 0);
        pnlFooter.Controls.Add(lblHint, 1, 0);
        pnlFooter.Dock = DockStyle.Fill;
        pnlFooter.Margin = new Padding(0, 8, 0, 0);
        pnlFooter.Name = "pnlFooter";
        pnlFooter.Padding = new Padding(2, 4, 2, 0);
        pnlFooter.RowCount = 1;
        pnlFooter.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        pnlFooter.Paint += new PaintEventHandler(pnlFooter_Paint);
        //
        // lblStatus
        //
        lblStatus.AutoEllipsis = true;
        lblStatus.Dock = DockStyle.Fill;
        lblStatus.Margin = new Padding(0);
        lblStatus.Name = "lblStatus";
        lblStatus.Text = "Loading folders…";
        lblStatus.TextAlign = ContentAlignment.MiddleLeft;
        //
        // lblHint
        //
        lblHint.AutoSize = true;
        lblHint.Dock = DockStyle.Fill;
        lblHint.Margin = new Padding(10, 0, 0, 0);
        lblHint.Name = "lblHint";
        lblHint.Text = "Enter to open";
        lblHint.TextAlign = ContentAlignment.MiddleRight;
        //
        // tmrFolderUpdates
        //
        tmrFolderUpdates.Interval = 100;
        tmrFolderUpdates.Tick += new EventHandler(tmrFolderUpdates_Tick);
        //
        // BreadcrumbFolderPopup
        //
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(420, 444);
        Controls.Add(pnlLayout);
        Font = popupFont;
        FormBorderStyle = FormBorderStyle.None;
        MinimumSize = new Size(260, 240);
        Name = "breadcrumbFolderPopup";
        Padding = new Padding(1);
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Text = "Subfolders";
        Deactivate += new EventHandler(BreadcrumbFolderPopup_Deactivate);
        FormClosed += new FormClosedEventHandler(BreadcrumbFolderPopup_FormClosed);
        Shown += new EventHandler(BreadcrumbFolderPopup_Shown);
        pnlSearch.ResumeLayout(false);
        pnlSearch.PerformLayout();
        pnlFooter.ResumeLayout(false);
        pnlFooter.PerformLayout();
        pnlLayout.ResumeLayout(false);
        pnlLayout.PerformLayout();
        ResumeLayout(false);
    }
}
