#nullable enable

namespace MultiExplorer;

internal sealed partial class SettingsForm
{
    private System.ComponentModel.IContainer? components;
    private TableLayoutPanel tlpRoot = null!;
    private SettingsTabControl tabSettings = null!;
    private TabPage tabExplorer = null!;
    private TabPage tabPerformance = null!;
    private TabPage tabAppearance = null!;
    private TabPage tabHotkey = null!;
    private TabPage tabStartup = null!;
    private TabPage tabIntegration = null!;
    private TableLayoutPanel tlpExplorer = null!;
    private TableLayoutPanel tlpPerformance = null!;
    private TableLayoutPanel tlpAppearance = null!;
    private TableLayoutPanel tlpHotkey = null!;
    private TableLayoutPanel tlpStartup = null!;
    private TableLayoutPanel tlpIntegration = null!;
    private Label lblExplorerOptions = null!;
    private Label lblMaximumTabs = null!;
    private Label lblWindowsLongPaths = null!;
    private Label lblTheme = null!;
    private Label lblHotkey = null!;
    private CheckBox chkConfirmDeletions = null!;
    private CheckBox chkOpenDroppedTabs = null!;
    private CheckBox chkSortFoldersWithFiles = null!;
    private CheckBox chkBrowseArchives = null!;
    private CheckBox chkArchiveAppendDateTime = null!;
    private CheckBox chkWindowsLongPaths = null!;
    private CheckBox chkFastLocalCopy = null!;
    private CheckBox chkFastCompressedDestinations = null!;
    private ToolTip tipPerformance = null!;
    private CheckBox chkFastLocalMove = null!;
    private CheckBox chkDirect3DRendering = null!;
    private CheckBox chkSmoothScrolling = null!;
    private CheckBox chkStartWithWindows = null!;
    private CheckBox chkShowStartupNotification = null!;
    private CheckBox chkMinimizeToTray = null!;
    private Label lblFileViewer = null!;
    private RadioButton rdoQuickLook = null!;
    private RadioButton rdoBuiltInViewer = null!;
    private RadioButton rdoViewerDisabled = null!;
    private CheckBox chkMultipleViewerWindows = null!;
    private Label lblFileViewerHelp = null!;
    private NumericUpDown nudMaximumTabsPerPane = null!;
    private ComboBox cmbTheme = null!;
    private FlowLayoutPanel flpActions = null!;
    private RoundedButton btnOpenExplorerOptions = null!;
    private RoundedButton btnChangeHotkey = null!;
    private RoundedButton btnCancel = null!;
    private RoundedButton btnSave = null!;
    private FlowLayoutPanel flpLogActions = null!;
    private RoundedButton btnOpenLog = null!;
    private RoundedButton btnClearLog = null!;
    private Label lblLogStatus = null!;

    private void InitializeComponent()
    {
        SuspendLayout();
        components = new System.ComponentModel.Container();
        tlpRoot = new TableLayoutPanel();
        tabSettings = new SettingsTabControl();
        tabExplorer = new TabPage();
        tabPerformance = new TabPage();
        tabAppearance = new TabPage();
        tabHotkey = new TabPage();
        tabStartup = new TabPage();
        tabIntegration = new TabPage();
        tlpExplorer = new TableLayoutPanel();
        tlpPerformance = new TableLayoutPanel();
        tlpAppearance = new TableLayoutPanel();
        tlpHotkey = new TableLayoutPanel();
        tlpStartup = new TableLayoutPanel();
        tlpIntegration = new TableLayoutPanel();
        lblExplorerOptions = new Label();
        lblMaximumTabs = new Label();
        lblWindowsLongPaths = new Label();
        lblTheme = new Label();
        lblHotkey = new Label();
        chkConfirmDeletions = new CheckBox();
        chkOpenDroppedTabs = new CheckBox();
        chkSortFoldersWithFiles = new CheckBox();
        chkBrowseArchives = new CheckBox();
        chkArchiveAppendDateTime = new CheckBox();
        chkWindowsLongPaths = new CheckBox();
        chkFastLocalCopy = new CheckBox();
        chkFastCompressedDestinations = new CheckBox();
        tipPerformance = new ThemedToolTip(components);
        chkFastLocalMove = new CheckBox();
        chkDirect3DRendering = new CheckBox();
        chkSmoothScrolling = new CheckBox();
        chkStartWithWindows = new CheckBox();
        chkShowStartupNotification = new CheckBox();
        chkMinimizeToTray = new CheckBox();
        lblFileViewer = new Label();
        rdoQuickLook = new RadioButton();
        rdoBuiltInViewer = new RadioButton();
        rdoViewerDisabled = new RadioButton();
        chkMultipleViewerWindows = new CheckBox();
        lblFileViewerHelp = new Label();
        nudMaximumTabsPerPane = new NumericUpDown();
        cmbTheme = new ComboBox();
        flpActions = new FlowLayoutPanel();
        btnOpenExplorerOptions = new RoundedButton();
        btnChangeHotkey = new RoundedButton();
        btnCancel = new RoundedButton();
        btnSave = new RoundedButton();
        flpLogActions = new FlowLayoutPanel();
        btnOpenLog = new RoundedButton();
        btnClearLog = new RoundedButton();
        lblLogStatus = new Label();
        ((System.ComponentModel.ISupportInitialize)nudMaximumTabsPerPane).BeginInit();
        tlpRoot.SuspendLayout();

        tlpRoot.Name = "tlpRoot";
        tlpRoot.Dock = DockStyle.Fill;
        tlpRoot.Padding = new Padding(16);
        tlpRoot.ColumnCount = 1;
        tlpRoot.RowCount = 2;
        tabSettings.SuspendLayout();

        tabSettings.Name = "tabSettings";
        tabSettings.Dock = DockStyle.Fill;
        tabSettings.Margin = Padding.Empty;
        tabSettings.Multiline = true;
        tabSettings.Padding = new Point(12, 6);
        tabSettings.TabIndex = 0;
        tabExplorer.SuspendLayout();

        tabExplorer.Name = "tabExplorer";
        tabExplorer.Text = "Explorer Options";
        tabExplorer.AutoScroll = true;
        tabExplorer.Padding = new Padding(16);
        tabExplorer.UseVisualStyleBackColor = false;
        tabPerformance.SuspendLayout();

        tabPerformance.Name = "tabPerformance";
        tabPerformance.Text = "Performance";
        tabPerformance.AutoScroll = true;
        tabPerformance.Padding = new Padding(16);
        tabPerformance.UseVisualStyleBackColor = false;
        tabAppearance.SuspendLayout();

        tabAppearance.Name = "tabAppearance";
        tabAppearance.Text = "Appearance";
        tabAppearance.AutoScroll = true;
        tabAppearance.Padding = new Padding(16);
        tabAppearance.UseVisualStyleBackColor = false;
        tabHotkey.SuspendLayout();

        tabHotkey.Name = "tabHotkey";
        tabHotkey.Text = "Hotkey";
        tabHotkey.AutoScroll = true;
        tabHotkey.Padding = new Padding(16);
        tabHotkey.UseVisualStyleBackColor = false;
        tabStartup.SuspendLayout();

        tabStartup.Name = "tabStartup";
        tabStartup.Text = "Startup and window behaviour";
        tabStartup.AutoScroll = true;
        tabStartup.Padding = new Padding(16);
        tabStartup.UseVisualStyleBackColor = false;
        tabIntegration.SuspendLayout();

        tabIntegration.Name = "tabIntegration";
        tabIntegration.Text = "Integration";
        tabIntegration.AutoScroll = true;
        tabIntegration.Padding = new Padding(16);
        tabIntegration.UseVisualStyleBackColor = false;
        tlpExplorer.SuspendLayout();

        tlpExplorer.Name = "tlpExplorer";
        tlpExplorer.Dock = DockStyle.Top;
        tlpExplorer.AutoSize = true;
        tlpExplorer.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        tlpExplorer.ColumnCount = 2;
        tlpExplorer.RowCount = 9;
        tlpExplorer.Margin = Padding.Empty;
        tlpPerformance.SuspendLayout();

        tlpPerformance.Name = "tlpPerformance";
        tlpPerformance.Dock = DockStyle.Top;
        tlpPerformance.AutoSize = true;
        tlpPerformance.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        tlpPerformance.ColumnCount = 1;
        tlpPerformance.RowCount = 3;
        tlpPerformance.Margin = Padding.Empty;
        tlpAppearance.SuspendLayout();

        tlpAppearance.Name = "tlpAppearance";
        tlpAppearance.Dock = DockStyle.Top;
        tlpAppearance.AutoSize = true;
        tlpAppearance.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        tlpAppearance.ColumnCount = 2;
        tlpAppearance.RowCount = 3;
        tlpAppearance.Margin = Padding.Empty;
        tlpHotkey.SuspendLayout();

        tlpHotkey.Name = "tlpHotkey";
        tlpHotkey.Dock = DockStyle.Top;
        tlpHotkey.AutoSize = true;
        tlpHotkey.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        tlpHotkey.ColumnCount = 2;
        tlpHotkey.RowCount = 1;
        tlpHotkey.Margin = Padding.Empty;
        tlpStartup.SuspendLayout();

        tlpStartup.Name = "tlpStartup";
        tlpStartup.Dock = DockStyle.Top;
        tlpStartup.AutoSize = true;
        tlpStartup.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        tlpStartup.ColumnCount = 1;
        tlpStartup.RowCount = 3;
        tlpStartup.Margin = Padding.Empty;
        tlpIntegration.SuspendLayout();

        tlpIntegration.Name = "tlpIntegration";
        tlpIntegration.Dock = DockStyle.Top;
        tlpIntegration.AutoSize = true;
        tlpIntegration.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        tlpIntegration.ColumnCount = 1;
        tlpIntegration.RowCount = 8;
        tlpIntegration.Margin = Padding.Empty;

        lblExplorerOptions.Name = "lblExplorerOptions";
        lblExplorerOptions.Text = "Explorer options\r\nOpen the Windows options for folders, search, and file visibility.";
        lblExplorerOptions.AutoSize = true;
        lblExplorerOptions.Dock = DockStyle.Fill;
        lblExplorerOptions.Margin = new Padding(0, 4, 8, 4);

        lblMaximumTabs.Name = "lblMaximumTabs";
        lblMaximumTabs.Text = "Maximum tabs per pane\r\n1–100 (default 10). Lowering keeps open tabs until restart.";
        lblMaximumTabs.AutoSize = true;
        lblMaximumTabs.Dock = DockStyle.Fill;
        lblMaximumTabs.Margin = new Padding(0, 4, 8, 4);

        lblWindowsLongPaths.Name = "lblWindowsLongPaths";
        lblWindowsLongPaths.AutoSize = false;
        lblWindowsLongPaths.Dock = DockStyle.Fill;
        lblWindowsLongPaths.Margin = Padding.Empty;

        chkWindowsLongPaths.Name = "chkWindowsLongPaths";
        chkWindowsLongPaths.Text = "Enable Windows long file and folder paths";
        chkWindowsLongPaths.AutoSize = true;
        chkWindowsLongPaths.AutoCheck = false;
        chkWindowsLongPaths.ThreeState = true;
        chkWindowsLongPaths.Dock = DockStyle.Fill;
        chkWindowsLongPaths.Margin = new Padding(0, 4, 0, 0);
        chkWindowsLongPaths.Click += new System.EventHandler(chkWindowsLongPaths_ChangeRequested);
        chkWindowsLongPaths.CheckStateChanged += new System.EventHandler(chkWindowsLongPaths_ChangeRequested);

        lblTheme.Name = "lblTheme";
        lblTheme.Text = "Application theme\r\nChoose the colour theme used by MultiExplorer.";
        lblTheme.AutoSize = true;
        lblTheme.Dock = DockStyle.Fill;
        lblTheme.Margin = new Padding(0, 4, 8, 8);

        lblHotkey.Name = "lblHotkey";
        lblHotkey.AutoSize = true;
        lblHotkey.Dock = DockStyle.Fill;
        lblHotkey.Margin = new Padding(0, 4, 8, 8);

        chkConfirmDeletions.Name = "chkConfirmDeletions";
        chkConfirmDeletions.Text = "Confirm file and folder deletions";
        chkConfirmDeletions.AutoSize = true;
        chkConfirmDeletions.Dock = DockStyle.Fill;
        chkConfirmDeletions.Margin = new Padding(0, 2, 0, 2);

        chkOpenDroppedTabs.Name = "chkOpenDroppedTabs";
        chkOpenDroppedTabs.Text = "Open tabs dropped outside MultiExplorer in Windows File Explorer";
        chkOpenDroppedTabs.AutoSize = true;
        chkOpenDroppedTabs.Dock = DockStyle.Fill;
        chkOpenDroppedTabs.Margin = new Padding(0, 2, 0, 2);

        chkSortFoldersWithFiles.Name = "chkSortFoldersWithFiles";
        chkSortFoldersWithFiles.Text = "Sort files and folders together by name";
        chkSortFoldersWithFiles.AutoSize = true;
        chkSortFoldersWithFiles.Dock = DockStyle.Fill;
        chkSortFoldersWithFiles.Margin = new Padding(0, 2, 0, 2);

        chkBrowseArchives.Name = "chkBrowseArchives";
        chkBrowseArchives.Text = "Browse ZIP, 7z, RAR and TAR archives as folders";
        chkBrowseArchives.AutoSize = true;
        chkBrowseArchives.Dock = DockStyle.Fill;
        chkBrowseArchives.Margin = new Padding(0, 2, 0, 2);

        chkArchiveAppendDateTime.Name = "chkArchiveAppendDateTime";
        chkArchiveAppendDateTime.Text = "Append date and time to archive names";
        chkArchiveAppendDateTime.AutoSize = true;
        chkArchiveAppendDateTime.Dock = DockStyle.Fill;
        chkArchiveAppendDateTime.Margin = new Padding(0, 2, 0, 2);

        chkFastLocalCopy.Name = "chkFastLocalCopy";
        chkFastLocalCopy.Text = "Use fast copying for local and network files (Windows Undo unavailable)";
        chkFastLocalCopy.AutoSize = true;
        chkFastLocalCopy.Dock = DockStyle.Fill;
        chkFastLocalCopy.Margin = new Padding(0, 4, 0, 4);

        chkFastCompressedDestinations.Name = "chkFastCompressedDestinations";
        chkFastCompressedDestinations.Text = "Use fast copying into NTFS-compressed folders";
        chkFastCompressedDestinations.AutoSize = true;
        chkFastCompressedDestinations.Dock = DockStyle.Fill;
        chkFastCompressedDestinations.Margin = new Padding(20, 0, 0, 8);
        tipPerformance.SetToolTip(chkFastCompressedDestinations,
            "Use concurrent copying into compressed destination folders while retaining compression. Turn off to use Windows copying for these destinations. Applies to new copy operations after saving.");

        chkFastLocalMove.Name = "chkFastLocalMove";
        chkFastLocalMove.Text = "Use fast same-drive moves (Windows Undo unavailable)";
        chkFastLocalMove.AutoSize = true;
        chkFastLocalMove.Dock = DockStyle.Fill;
        chkFastLocalMove.Margin = new Padding(0, 4, 0, 4);

        chkDirect3DRendering.Name = "chkDirect3DRendering";
        chkDirect3DRendering.Text = "Use DirectX rendering for the file list (GPU-accelerated rows)";
        chkDirect3DRendering.AutoSize = true;
        chkDirect3DRendering.Dock = DockStyle.Fill;
        chkDirect3DRendering.Margin = new Padding(0, 8, 0, 8);

        chkSmoothScrolling.Name = "chkSmoothScrolling";
        chkSmoothScrolling.Text = "Smooth scrolling";
        chkSmoothScrolling.AutoSize = true;
        chkSmoothScrolling.Dock = DockStyle.Fill;
        chkSmoothScrolling.Margin = new Padding(0, 8, 0, 8);

        chkStartWithWindows.Name = "chkStartWithWindows";
        chkStartWithWindows.Text = "Start MultiExplorer automatically when I sign in";
        chkStartWithWindows.AutoSize = true;
        chkStartWithWindows.Dock = DockStyle.Fill;
        chkStartWithWindows.Margin = new Padding(0, 8, 0, 8);

        chkShowStartupNotification.Name = "chkShowStartupNotification";
        chkShowStartupNotification.Text = "Show startup notification (--startup)";
        chkShowStartupNotification.AutoSize = true;
        chkShowStartupNotification.Dock = DockStyle.Fill;
        chkShowStartupNotification.Margin = new Padding(24, 4, 0, 8);

        chkMinimizeToTray.Name = "chkMinimizeToTray";
        chkMinimizeToTray.Text = "Minimize to System Tray when the main window is closed";
        chkMinimizeToTray.AutoSize = true;
        chkMinimizeToTray.Dock = DockStyle.Fill;
        chkMinimizeToTray.Margin = new Padding(0, 16, 0, 8);

        lblFileViewer.Name = "lblFileViewer";
        lblFileViewer.Text = "File viewer (Space)";
        lblFileViewer.AutoSize = true;
        lblFileViewer.Dock = DockStyle.Fill;
        lblFileViewer.Margin = new Padding(0, 8, 0, 8);

        rdoQuickLook.Name = "rdoQuickLook";
        rdoQuickLook.Text = "QuickLook";
        rdoQuickLook.AutoSize = true;
        rdoQuickLook.Dock = DockStyle.Fill;
        rdoQuickLook.Margin = new Padding(0, 0, 0, 8);

        rdoBuiltInViewer.Name = "rdoBuiltInViewer";
        rdoBuiltInViewer.Text = "Built-in viewer";
        rdoBuiltInViewer.AutoSize = true;
        rdoBuiltInViewer.Dock = DockStyle.Fill;
        rdoBuiltInViewer.Margin = new Padding(0, 0, 0, 8);

        rdoViewerDisabled.Name = "rdoViewerDisabled";
        rdoViewerDisabled.Text = "Disabled";
        rdoViewerDisabled.AutoSize = true;
        rdoViewerDisabled.Dock = DockStyle.Fill;
        rdoViewerDisabled.Margin = new Padding(0, 0, 0, 8);

        chkMultipleViewerWindows.Name = "chkMultipleViewerWindows";
        chkMultipleViewerWindows.Text = "Allow multiple built-in viewer windows";
        chkMultipleViewerWindows.AutoSize = true;
        chkMultipleViewerWindows.Dock = DockStyle.Fill;
        chkMultipleViewerWindows.Margin = new Padding(0, 0, 0, 8);
        tipPerformance.SetToolTip(chkMultipleViewerWindows,
            "Each preview opens in a new window and uses more memory. Close extra windows to release their renderers.");

        lblFileViewerHelp.Name = "lblFileViewerHelp";
        lblFileViewerHelp.Text = "Select a file and press Space to preview it.\r\nQuickLook requires a separate running installation.\r\nPress Esc to close the built-in viewer. Extra windows use more memory.";
        lblFileViewerHelp.AutoSize = true;
        lblFileViewerHelp.Dock = DockStyle.Fill;
        lblFileViewerHelp.Margin = new Padding(0, 0, 0, 8);

        nudMaximumTabsPerPane.Name = "nudMaximumTabsPerPane";
        nudMaximumTabsPerPane.AccessibleName = "Maximum tabs per pane";
        nudMaximumTabsPerPane.Minimum = AppSettings.MinimumTabsPerPane;
        nudMaximumTabsPerPane.Maximum = AppSettings.MaximumAllowedTabsPerPane;
        nudMaximumTabsPerPane.Value = AppSettings.DefaultMaximumTabsPerPane;
        nudMaximumTabsPerPane.DecimalPlaces = 0;
        nudMaximumTabsPerPane.Width = 90;
        nudMaximumTabsPerPane.TextAlign = HorizontalAlignment.Right;
        nudMaximumTabsPerPane.Anchor = AnchorStyles.Right | AnchorStyles.Top;
        nudMaximumTabsPerPane.Margin = new Padding(12, 8, 0, 8);

        cmbTheme.Name = "cmbTheme";
        cmbTheme.DropDownStyle = ComboBoxStyle.DropDownList;
        cmbTheme.DrawMode = DrawMode.Normal;
        cmbTheme.Width = 150;
        cmbTheme.Anchor = AnchorStyles.Right | AnchorStyles.Top;
        cmbTheme.Margin = new Padding(12, 4, 0, 8);
        flpActions.SuspendLayout();

        flpActions.Name = "flpActions";
        flpActions.FlowDirection = FlowDirection.RightToLeft;
        flpActions.WrapContents = false;
        flpActions.AutoSize = true;
        flpActions.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        flpActions.Anchor = AnchorStyles.Right | AnchorStyles.Top;
        flpActions.Margin = new Padding(0, 12, 0, 0);
        flpActions.TabIndex = 1;

        btnOpenExplorerOptions.Name = "btnOpenExplorerOptions";
        btnOpenExplorerOptions.Text = "Open...";
        btnOpenExplorerOptions.AutoSize = true;
        btnOpenExplorerOptions.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        btnOpenExplorerOptions.MinimumSize = new Size(104, 32);
        btnOpenExplorerOptions.Padding = new Padding(12, 5, 12, 5);
        btnOpenExplorerOptions.Margin = new Padding(8, 3, 0, 3);
        btnOpenExplorerOptions.Anchor = AnchorStyles.Right | AnchorStyles.Top;

        btnChangeHotkey.Name = "btnChangeHotkey";
        btnChangeHotkey.Text = "Change...";
        btnChangeHotkey.AutoSize = true;
        btnChangeHotkey.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        btnChangeHotkey.MinimumSize = new Size(104, 32);
        btnChangeHotkey.Padding = new Padding(12, 5, 12, 5);
        btnChangeHotkey.Margin = new Padding(8, 3, 0, 3);
        btnChangeHotkey.Anchor = AnchorStyles.Right | AnchorStyles.Top;

        btnCancel.Name = "btnCancel";
        btnCancel.Text = "Close";
        btnCancel.AutoSize = true;
        btnCancel.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        btnCancel.MinimumSize = new Size(104, 32);
        btnCancel.Padding = new Padding(12, 5, 12, 5);
        btnCancel.Margin = new Padding(8, 3, 0, 3);
        btnCancel.Anchor = AnchorStyles.Right | AnchorStyles.Top;
        btnCancel.DialogResult = DialogResult.Cancel;
        btnCancel.TabIndex = 1;

        btnSave.Name = "btnSave";
        btnSave.Text = "Save";
        btnSave.AutoSize = true;
        btnSave.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        btnSave.MinimumSize = new Size(104, 32);
        btnSave.Padding = new Padding(12, 5, 12, 5);
        btnSave.Margin = new Padding(8, 3, 0, 3);
        btnSave.Anchor = AnchorStyles.Right | AnchorStyles.Top;
        btnSave.DialogResult = DialogResult.OK;
        btnSave.TabIndex = 0;

        cmbTheme.Items.AddRange(["Light", "Dark"]);
        tlpRoot.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        tlpRoot.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        tlpRoot.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpExplorer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        tlpExplorer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        tlpExplorer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpExplorer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpExplorer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpExplorer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpExplorer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpExplorer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpExplorer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpExplorer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpExplorer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpPerformance.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        tlpPerformance.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpPerformance.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpPerformance.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpAppearance.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        tlpAppearance.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        tlpAppearance.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpAppearance.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpHotkey.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        tlpHotkey.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        tlpHotkey.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpStartup.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        tlpStartup.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpStartup.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpStartup.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpIntegration.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        tlpIntegration.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpIntegration.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpIntegration.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpIntegration.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpIntegration.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpIntegration.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpIntegration.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpIntegration.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        tlpExplorer.Controls.Add(lblExplorerOptions, 0, 0);
        tlpExplorer.Controls.Add(btnOpenExplorerOptions, 1, 0);
        tlpExplorer.Controls.Add(chkConfirmDeletions, 0, 1);
        tlpExplorer.Controls.Add(chkOpenDroppedTabs, 0, 2);
        tlpExplorer.Controls.Add(chkSortFoldersWithFiles, 0, 3);
        tlpExplorer.Controls.Add(lblMaximumTabs, 0, 4);
        tlpExplorer.Controls.Add(nudMaximumTabsPerPane, 1, 4);
        tlpExplorer.Controls.Add(chkBrowseArchives, 0, 5);
        tlpExplorer.Controls.Add(chkArchiveAppendDateTime, 0, 6);
        tlpExplorer.Controls.Add(chkWindowsLongPaths, 0, 7);
        tlpExplorer.Controls.Add(lblWindowsLongPaths, 0, 8);
        tlpExplorer.SetColumnSpan(chkWindowsLongPaths, 2);
        tlpExplorer.SetColumnSpan(lblWindowsLongPaths, 2);
        tlpExplorer.SetColumnSpan(chkConfirmDeletions, 2);
        tlpExplorer.SetColumnSpan(chkOpenDroppedTabs, 2);
        tlpExplorer.SetColumnSpan(chkSortFoldersWithFiles, 2);
        tlpExplorer.SetColumnSpan(chkBrowseArchives, 2);
        tlpExplorer.SetColumnSpan(chkArchiveAppendDateTime, 2);
        tlpPerformance.Controls.Add(chkFastLocalCopy, 0, 0);
        tlpPerformance.Controls.Add(chkFastCompressedDestinations, 0, 1);
        tlpPerformance.Controls.Add(chkFastLocalMove, 0, 2);
        tlpAppearance.Controls.Add(lblTheme, 0, 0);
        tlpAppearance.Controls.Add(cmbTheme, 1, 0);
        tlpAppearance.Controls.Add(chkDirect3DRendering, 0, 1);
        tlpAppearance.SetColumnSpan(chkDirect3DRendering, 2);
        tlpAppearance.Controls.Add(chkSmoothScrolling, 0, 2);
        tlpAppearance.SetColumnSpan(chkSmoothScrolling, 2);
        tlpAppearance.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        tlpHotkey.Controls.Add(lblHotkey, 0, 0);
        tlpHotkey.Controls.Add(btnChangeHotkey, 1, 0);
        tlpStartup.Controls.Add(chkStartWithWindows, 0, 0);
        tlpStartup.Controls.Add(chkShowStartupNotification, 0, 1);
        tlpStartup.Controls.Add(chkMinimizeToTray, 0, 2);
        tlpIntegration.Controls.Add(lblFileViewer, 0, 0);
        tlpIntegration.Controls.Add(rdoQuickLook, 0, 1);
        tlpIntegration.Controls.Add(rdoBuiltInViewer, 0, 2);
        tlpIntegration.Controls.Add(rdoViewerDisabled, 0, 3);
        tlpIntegration.Controls.Add(chkMultipleViewerWindows, 0, 4);
        tlpIntegration.Controls.Add(lblFileViewerHelp, 0, 5);
        flpLogActions.SuspendLayout();
        flpLogActions.Name = "flpLogActions";
        flpLogActions.AutoSize = true;
        flpLogActions.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        flpLogActions.Dock = DockStyle.Fill;
        flpLogActions.FlowDirection = FlowDirection.LeftToRight;
        flpLogActions.WrapContents = true;
        flpLogActions.Margin = new Padding(0, 12, 0, 0);
        flpLogActions.TabIndex = 5;
        btnOpenLog.Name = "btnOpenLog";
        btnOpenLog.Text = "Open application log";
        btnOpenLog.AutoSize = true;
        btnOpenLog.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        btnOpenLog.MinimumSize = new Size(180, 32);
        btnOpenLog.Padding = new Padding(12, 5, 12, 5);
        btnOpenLog.Margin = new Padding(0, 0, 8, 8);
        btnOpenLog.TabIndex = 0;
        btnClearLog.Name = "btnClearLog";
        btnClearLog.Text = "Clear application log";
        btnClearLog.AutoSize = true;
        btnClearLog.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        btnClearLog.MinimumSize = new Size(180, 32);
        btnClearLog.Padding = new Padding(12, 5, 12, 5);
        btnClearLog.Margin = new Padding(0, 0, 0, 8);
        btnClearLog.TabIndex = 1;
        btnClearLog.UseDangerBackground = true;
        flpLogActions.Controls.Add(btnOpenLog);
        flpLogActions.Controls.Add(btnClearLog);
        lblLogStatus.Name = "lblLogStatus";
        lblLogStatus.AutoSize = true;
        lblLogStatus.Dock = DockStyle.Fill;
        lblLogStatus.Margin = Padding.Empty;
        tlpIntegration.Controls.Add(flpLogActions, 0, 6);
        tlpIntegration.Controls.Add(lblLogStatus, 0, 7);
        tabExplorer.Controls.Add(tlpExplorer);
        tabPerformance.Controls.Add(tlpPerformance);
        tabAppearance.Controls.Add(tlpAppearance);
        tabHotkey.Controls.Add(tlpHotkey);
        tabStartup.Controls.Add(tlpStartup);
        tabIntegration.Controls.Add(tlpIntegration);
        tabSettings.Controls.AddRange([tabExplorer, tabPerformance, tabAppearance, tabHotkey, tabStartup, tabIntegration]);
        flpActions.Controls.Add(btnCancel);
        flpActions.Controls.Add(btnSave);
        tlpRoot.Controls.Add(tabSettings, 0, 0);
        tlpRoot.Controls.Add(flpActions, 0, 1);
        Controls.Add(tlpRoot);

        btnOpenExplorerOptions.Click += new EventHandler(btnOpenExplorerOptions_Click);
        btnChangeHotkey.Click += new EventHandler(btnChangeHotkey_Click);
        btnOpenLog.Click += new EventHandler(btnOpenLog_Click);
        btnClearLog.Click += new EventHandler(btnClearLog_Click);
        chkConfirmDeletions.HandleCreated += new EventHandler(chkOption_HandleCreated);
        chkOpenDroppedTabs.HandleCreated += new EventHandler(chkOption_HandleCreated);
        chkSortFoldersWithFiles.HandleCreated += new EventHandler(chkOption_HandleCreated);
        chkBrowseArchives.HandleCreated += new EventHandler(chkOption_HandleCreated);
        chkArchiveAppendDateTime.HandleCreated += new EventHandler(chkOption_HandleCreated);
        chkWindowsLongPaths.HandleCreated += new EventHandler(chkOption_HandleCreated);
        chkFastLocalCopy.HandleCreated += new EventHandler(chkOption_HandleCreated);
        chkFastCompressedDestinations.HandleCreated += new EventHandler(chkOption_HandleCreated);
        chkFastLocalCopy.CheckedChanged += new EventHandler(chkFastLocalCopy_CheckedChanged);
        chkFastLocalMove.HandleCreated += new EventHandler(chkOption_HandleCreated);
        chkDirect3DRendering.HandleCreated += new EventHandler(chkOption_HandleCreated);
        chkSmoothScrolling.HandleCreated += new EventHandler(chkOption_HandleCreated);
        chkStartWithWindows.HandleCreated += new EventHandler(chkOption_HandleCreated);
        chkShowStartupNotification.HandleCreated += new EventHandler(chkOption_HandleCreated);
        chkMinimizeToTray.HandleCreated += new EventHandler(chkOption_HandleCreated);
        rdoQuickLook.HandleCreated += new EventHandler(chkOption_HandleCreated);
        rdoBuiltInViewer.HandleCreated += new EventHandler(chkOption_HandleCreated);
        rdoBuiltInViewer.CheckedChanged += new EventHandler(rdoBuiltInViewer_CheckedChanged);
        chkMultipleViewerWindows.HandleCreated += new EventHandler(chkOption_HandleCreated);
        rdoViewerDisabled.HandleCreated += new EventHandler(chkOption_HandleCreated);
        chkStartWithWindows.CheckedChanged += new EventHandler(chkStartWithWindows_CheckedChanged);
        cmbTheme.SelectedIndexChanged += new EventHandler(PendingSetting_Changed);
        nudMaximumTabsPerPane.ValueChanged += new EventHandler(PendingSetting_Changed);
        chkConfirmDeletions.CheckedChanged += new EventHandler(PendingSetting_Changed);
        chkOpenDroppedTabs.CheckedChanged += new EventHandler(PendingSetting_Changed);
        chkSortFoldersWithFiles.CheckedChanged += new EventHandler(PendingSetting_Changed);
        chkBrowseArchives.CheckedChanged += new EventHandler(PendingSetting_Changed);
        chkArchiveAppendDateTime.CheckedChanged += new EventHandler(PendingSetting_Changed);
        chkFastLocalCopy.CheckedChanged += new EventHandler(PendingSetting_Changed);
        chkFastCompressedDestinations.CheckedChanged += new EventHandler(PendingSetting_Changed);
        chkFastLocalMove.CheckedChanged += new EventHandler(PendingSetting_Changed);
        chkDirect3DRendering.CheckedChanged += new EventHandler(PendingSetting_Changed);
        chkSmoothScrolling.CheckedChanged += new EventHandler(PendingSetting_Changed);
        chkStartWithWindows.CheckedChanged += new EventHandler(PendingSetting_Changed);
        chkShowStartupNotification.CheckedChanged += new EventHandler(PendingSetting_Changed);
        chkMinimizeToTray.CheckedChanged += new EventHandler(PendingSetting_Changed);
        rdoQuickLook.CheckedChanged += new EventHandler(PendingSetting_Changed);
        rdoBuiltInViewer.CheckedChanged += new EventHandler(PendingSetting_Changed);
        rdoViewerDisabled.CheckedChanged += new EventHandler(PendingSetting_Changed);
        chkMultipleViewerWindows.CheckedChanged += new EventHandler(PendingSetting_Changed);
        Shown += new EventHandler(SettingsForm_Shown);
        DpiChanged += new DpiChangedEventHandler(SettingsForm_DpiChanged);

        Text = "MultiExplorer Settings";
        Font = SystemFonts.MessageBoxFont ?? SystemFonts.DefaultFont;
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(760, 370);
        MinimumSize = new Size(640, 320);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AcceptButton = btnSave;
        CancelButton = btnCancel;
        ((System.ComponentModel.ISupportInitialize)nudMaximumTabsPerPane).EndInit();
        flpActions.ResumeLayout(true);
        flpLogActions.ResumeLayout(true);
        tlpIntegration.ResumeLayout(true);
        tlpStartup.ResumeLayout(true);
        tlpHotkey.ResumeLayout(true);
        tlpAppearance.ResumeLayout(true);
        tlpPerformance.ResumeLayout(true);
        tlpExplorer.ResumeLayout(true);
        tabIntegration.ResumeLayout(true);
        tabStartup.ResumeLayout(true);
        tabHotkey.ResumeLayout(true);
        tabAppearance.ResumeLayout(true);
        tabPerformance.ResumeLayout(true);
        tabExplorer.ResumeLayout(true);
        tabSettings.ResumeLayout(true);
        tlpRoot.ResumeLayout(true);
        ResumeLayout(true);
    }
    internal void FitHeightToContent()
    {
        PerformLayout();
        Rectangle workArea = Screen.FromControl(this).WorkingArea;
        int margin = (int)Math.Round(24 * DeviceDpi / 96F);
        int maximumWidth = Math.Max(MinimumSize.Width - (Width - ClientSize.Width),
            workArea.Width - (Width - ClientSize.Width) - margin);
        if (ClientSize.Width > maximumWidth)
            ClientSize = new Size(maximumWidth, ClientSize.Height);

        // Fit the largest page so changing tabs never moves the buttons.
        // Pages can scroll when the monitor cannot fit the preferred height.
        int contentHeight = tabSettings.TabPages.Cast<TabPage>().Max(page =>
            page.Controls[0].GetPreferredSize(new Size(
                Math.Max(1, tabSettings.DisplayRectangle.Width - page.Padding.Horizontal), 0)).Height
            + page.Padding.Vertical);
        int chrome = tabSettings.Height - tabSettings.DisplayRectangle.Height;
        int desiredHeight = contentHeight + chrome + tlpRoot.Padding.Vertical
            + flpActions.Height + flpActions.Margin.Vertical;
        int maximumHeight = Math.Max(MinimumSize.Height - (Height - ClientSize.Height),
            workArea.Height - (Height - ClientSize.Height) - margin);
        ClientSize = new Size(ClientSize.Width, Math.Min(desiredHeight, maximumHeight));
        PerformLayout();
    }

}
