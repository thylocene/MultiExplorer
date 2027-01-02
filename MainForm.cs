using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace MultiExplorer;

public partial class MainForm : Form, IMessageFilter
{
    // Keeps the native navigation tree and Details view usable at the splitter
    // limit. Reserve space for Name and useful metadata beside the navigation
    // tree while both panes are visible.
    private const int MinimumPanelWidth = 600;
    private const int MinimumWindowWidth = MinimumPanelWidth * 2 + SplitterBar.BarWidth;
    internal const int ActiveRefreshIntervalMilliseconds = 300;
    internal const int IdleRefreshIntervalMilliseconds = 2000;
    internal const int ActiveRefreshWindowMilliseconds = 1500;
    internal const int InitialPresentationTimeoutMilliseconds = 30000;
    internal const int WarningStatusDurationMilliseconds = 30000;
    private const string ApplicationIconResourceName =
        "MultiExplorer.MultiExplorer-Installer.ico";

    private readonly Panel       _layoutPanel;
    private readonly SplitterBar _splitterBar;
    private readonly PanelView   _leftPanel;
    private readonly PanelView   _rightPanel;
    private readonly SharedNavigationTree _navigationTree;
    private PanelView? _focusedPanel;

    private int  _splitterLeft;
    private double _splitterRatio = 0.5;
    private bool _splitterInitialized;
    private bool _leftCollapsed;
    private bool _rightCollapsed;
    private readonly System.Windows.Forms.Timer _pathPollTimer;
    private long _fastRefreshUntilTick;
    private readonly AppSettings    _settings;
    private readonly Action<AppSettings> _saveSettings;
    private readonly IWindowsLongPathSupport _windowsLongPathSupport;
    private readonly IOfficeDocumentRenderer _officeRenderer;
    private readonly ViewerShutdownCoordinator _viewerShutdown = new();
    private readonly TaskCompletionSource _viewerShutdownCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _viewerShutdownStarted;
    private readonly bool _ownsOfficeRenderer;
    private readonly bool           _startInSystemTray;
    private readonly string?        _startupFolder;
    private readonly StartupTiming? _startupTiming;
    private List<string> _initialLeftPaths = [];
    private List<string> _initialRightPaths = [];
    private bool _explorerPanelsLaunched;
    private bool _initialPresentationPending;
    private System.Windows.Forms.Timer? _startupLoadingTimeout;

    internal event EventHandler? InitialPresentationCompleted;

    private readonly StatusStrip                  _statusBar;
    private readonly ToolStripStatusLabel         _statusIcon;
    private readonly ToolStripStatusLabel         _statusMessage;
    private readonly ToolStripStatusLabel         _statusDismiss;
    private readonly System.Windows.Forms.Timer   _statusClearTimer;
    private LogEntry? _currentStatusEntry;

    private readonly NotifyIcon          _trayIcon;
    private readonly ArchiveErrorNotifier _archiveNotifier;
    private StartupTrayNotification? _startupNotification;
    private readonly ToolStripMenuItem   _miMinimizeToTray;
    private readonly ContextMenuStrip    _trayMenu;
    private bool _isInSystemTray;
    private CancellationTokenSource? _trayRestoreCancellation;
    private TrayRestoreProgress? _trayRestoreProgress;
    private bool _forceClose;
    private bool _skipOperationPrompt;
    private bool _exitWhenOperationsComplete;
    private bool _settingsDialogOpen;
    private FileSearchDialog? _fileSearchDialog;
    private KeyboardShortcutsForm? _keyboardShortcutsForm;
    private readonly OperationManager _operations;
    private bool _checkingInitialOperationsBeforeClose;
    private readonly CancellationTokenSource _historyLifetime = new();
    private ShellHistoryState _historyState = ShellHistoryState.Unavailable;
    private bool _historyQueryPending;
    private bool _historyExecuting;
    private bool _historyRefreshRequested = true;
    private long _nextHistoryQueryAt;

    // Arbitrary unique ID for the global window-toggle hotkey.
    private const int HotkeyToggleWindow = 0x3001;

    // Modifiers and VK that are actually registered (0 = nothing registered)
    private int _registeredModifiers;
    private int _registeredVk;

    public MainForm() : this(SettingsManager.Load(), startInSystemTray: false,
        startupFolder: null) { }

    internal MainForm(AppSettings settings) : this(settings,
        startInSystemTray: false, startupFolder: null) { }

    internal MainForm(AppSettings settings, bool startInSystemTray)
        : this(settings, startInSystemTray, startupFolder: null) { }

    internal MainForm(AppSettings settings, bool startInSystemTray,
        string? startupFolder, StartupTiming? startupTiming = null,
        Func<Task>? synchronizeStartupRegistration = null,
        Action<AppSettings>? saveSettings = null,
        IWindowsLongPathSupport? windowsLongPathSupport = null,
        IOfficeDocumentRenderer? officeRenderer = null,
        ArchiveOperationManager? archiveOperations = null,
        IArchiveCreationService? archiveCreationService = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        _archiveOperations = archiveOperations ?? new ArchiveOperationManager();
        SmoothWheelMessageFilter.Enabled = settings.SmoothScrollingEnabled;
        _saveSettings = saveSettings ?? SettingsManager.Save;
        _windowsLongPathSupport = windowsLongPathSupport ?? new WindowsLongPathSupport();
        _ownsOfficeRenderer = officeRenderer is null;
        _officeRenderer = officeRenderer ?? new OfficeDocumentRenderer(Path.Combine(AppContext.BaseDirectory, "BuiltInViewer", "OfficeRenderer"));
        _startupTiming = startupTiming;
        _startInSystemTray = startInSystemTray;
        _startupFolder = startupFolder is not null
            && (ExplorerHost.IsNetworkPath(startupFolder)
                || Directory.Exists(startupFolder))
            ? Path.GetFullPath(startupFolder)
            : null;
        _operations = new OperationManager(
            GetOperationWindowPlacement,
            ConfirmDeletion,
            PrepareDeletionAsync,
            () => _settings.UseFastLocalCopy,
            () => _settings.UseFastLocalMove,
            () => _settings.UseFastCopyForCompressedDestinations, eventOwner: this);

        // Keep the form transparent only until its saved layout and loading
        // indicators are ready. Native folder content loads after the first paint.
        Opacity = 0;
        if (_startInSystemTray)
        {
            // Sign-in launches remain completely absent from the taskbar and do
            // not create Explorer panes until the user opens MultiExplorer.
            ShowInTaskbar = false;
        }

        Text = "MultiExplorer";
#if DEBUG
        Text += " [Debug]";
#endif
        using var iconStream = GetType().Assembly.GetManifestResourceStream(ApplicationIconResourceName);
        if (iconStream != null)
        {
            // Icon(Stream) can retain the stream, so clone it before the embedded
            // resource stream is disposed. The form icon is also used by the taskbar.
            using var embeddedIcon = new Icon(iconStream);
            Icon = (Icon)embeddedIcon.Clone();
        }
        MinimumSize = SizeFromClientSize(new Size(MinimumWindowWidth, 600));

        _layoutPanel = new Panel { Dock = DockStyle.Fill };
        var archivePreferences = new ArchiveCreationPreferences(_settings, SaveArchivePreferences);
        var renameService = new FileRenameService(new RenameDialogInteraction(this), _operations.StartFolderMergeAsync);
        _leftPanel   = new PanelView(archivePreferences, archiveCreationService, renameService: renameService, officeRenderer: _officeRenderer, viewerShutdown: _viewerShutdown, archiveOperations: _archiveOperations) { TabIndex = 0, AccessibleName = "Left pane" };
        _rightPanel  = new PanelView(archivePreferences, archiveCreationService, renameService: renameService, officeRenderer: _officeRenderer, viewerShutdown: _viewerShutdown, archiveOperations: _archiveOperations) { TabIndex = 2, AccessibleName = "Right pane" };
        InitializeComponent();
        _leftPanel.SetMaximumTabsPerPane(_settings.MaximumTabsPerPane);
        _rightPanel.SetMaximumTabsPerPane(_settings.MaximumTabsPerPane);
        _leftPanel.SetOpenExplorerWhenTabDroppedOutside(
            _settings.OpenExplorerWhenTabDroppedOutside);
        _rightPanel.SetOpenExplorerWhenTabDroppedOutside(
            _settings.OpenExplorerWhenTabDroppedOutside);
        _leftPanel.SetSortFoldersWithFilesByName(
            _settings.SortFoldersWithFilesByName);
        _rightPanel.SetSortFoldersWithFilesByName(
            _settings.SortFoldersWithFilesByName);
        // Child HWNDs are created before Shown/BeginInitialLoading. Defer GPU
        // setup now so that first handle creation cannot start it prematurely.
        _leftPanel.SetDirect3DRendering(_settings.UseDirect3DRendering, deferForStartup: true);
        _rightPanel.SetDirect3DRendering(_settings.UseDirect3DRendering, deferForStartup: true);
        _leftPanel.SetArchiveBrowsing(_settings.BrowseArchivesAsFolders);
        _rightPanel.SetArchiveBrowsing(_settings.BrowseArchivesAsFolders);
        _leftPanel.OpenInFileExplorerRequested += OnOpenInFileExplorerRequested;
        _rightPanel.OpenInFileExplorerRequested += OnOpenInFileExplorerRequested;
        _leftPanel.SetPreviewPaneWidth(_settings.LeftPreviewPaneWidth);
        _rightPanel.SetPreviewPaneWidth(_settings.RightPreviewPaneWidth);
        _leftPanel.StartupContentLayout = _settings.LeftExplorerContentLayout ?? new();
        _rightPanel.StartupContentLayout = _settings.RightExplorerContentLayout ?? new();
        _leftPanel.PreviewPaneWidthChanged += (_, width) =>
            SavePreviewPaneWidth(isLeftPane: true, width);
        _rightPanel.PreviewPaneWidthChanged += (_, width) =>
            SavePreviewPaneWidth(isLeftPane: false, width);
        _leftPanel.SetDetailsColumnOrder(_settings.LeftDetailsColumnOrder ?? []);
        _rightPanel.SetDetailsColumnOrder(_settings.RightDetailsColumnOrder ?? []);
        _leftPanel.DetailsColumnOrderChanged += (_, _) => SaveDetailsColumnOrder(isLeftPane: true);
        _rightPanel.DetailsColumnOrderChanged += (_, _) => SaveDetailsColumnOrder(isLeftPane: false);
        _leftPanel.SetFocusBorderEdge(PaneDividerEdge.Right);
        _rightPanel.SetFocusBorderEdge(PaneDividerEdge.Left);
        // One navigation pane, shown in the left explorer, follows whichever
        // explorer is active and opens folders there.
        _navigationTree = new SharedNavigationTree(_settings.SharedNavigationPaneWidth)
        {
            Visible = _settings.SharedNavigationPaneVisible,
        };
        _leftPanel.AttachSharedNavigation(_navigationTree);
        var pictureModePreferences = new PictureModePreferences(_settings, _saveSettings);
        _leftPanel.PictureModePreferences = pictureModePreferences;
        _rightPanel.PictureModePreferences = pictureModePreferences;
        _leftPanel.NavigationPaneShown = _navigationTree.Visible;
        _rightPanel.NavigationPaneShown = _navigationTree.Visible;
        _navigationTree.FolderInvoked += OnNavigationTreeFolderInvoked;
        _navigationTree.LogicalWidthCommitted += (_, _) => SaveNavigationPaneWidth();
        _leftPanel.ActiveFolderChanged += OnPanelActiveFolderChanged;
        _rightPanel.ActiveFolderChanged += OnPanelActiveFolderChanged;
        _splitterBar = new SplitterBar();
        _splitterBar.CollapseLeftClicked  += (_, _) => ToggleCollapseLeft();
        _splitterBar.CollapseRightClicked += (_, _) => ToggleCollapseRight();
        _splitterBar.DragMoved            += OnSplitterDragMoved;
        _layoutPanel.Resize               += (_, _) => ApplyLayout();

        _layoutPanel.Controls.Add(_leftPanel);
        _layoutPanel.Controls.Add(_splitterBar);
        _layoutPanel.Controls.Add(_rightPanel);
        Controls.Add(_layoutPanel);

        // Mirror button: each panel's request navigates the opposite panel
        _leftPanel.MirrorToOtherRequested  += (_, path) => _rightPanel.NavigateTo(path);
        _rightPanel.MirrorToOtherRequested += (_, path) => _leftPanel.NavigateTo(path);
        _leftPanel.ComparePanesRequested += (_, _) => ShowFolderCompare();
        _rightPanel.ComparePanesRequested += (_, _) => ShowFolderCompare();
        _leftPanel.CreateShortcutRequested += (_, path) =>
            ShowCreateShortcut(_leftPanel, _rightPanel, path);
        _rightPanel.CreateShortcutRequested += (_, path) =>
            ShowCreateShortcut(_rightPanel, _leftPanel, path);
        _leftPanel.TransferToOtherPaneRequested += (_, request) =>
            TransferToOtherPane(_rightPanel, request);
        _rightPanel.TransferToOtherPaneRequested += (_, request) =>
            TransferToOtherPane(_leftPanel, request);

        // QuickLook toggle: persist the setting immediately and keep both panels in sync
        _leftPanel.QuickLookToggled  += OnQuickLookToggled;
        _rightPanel.QuickLookToggled += OnQuickLookToggled;

        // Hotkey configuration
        _leftPanel.SetHotkeyRequested  += (_, _) => OnSetHotkeyRequested();
        _rightPanel.SetHotkeyRequested += (_, _) => OnSetHotkeyRequested();
        _leftPanel.SettingsRequested += OnSettingsRequested;
        _rightPanel.SettingsRequested += OnSettingsRequested;
        _leftPanel.FileSearchRequested += (_, _) => ShowFileSearch(_leftPanel);
        _rightPanel.FileSearchRequested += (_, _) => ShowFileSearch(_rightPanel);
        _leftPanel.KeyboardShortcutsRequested += (_, _) => ShowKeyboardShortcuts();
        _rightPanel.KeyboardShortcutsRequested += (_, _) => ShowKeyboardShortcuts();

        _leftPanel.StartWithWindowsToggled  += OnStartWithWindowsToggled;
        _rightPanel.StartWithWindowsToggled += OnStartWithWindowsToggled;
        _leftPanel.MinimizeToTrayToggled  += OnMinimizeToTrayToggled;
        _rightPanel.MinimizeToTrayToggled += OnMinimizeToTrayToggled;

        _leftPanel.FocusReceived  += (_, _) => SetFocusedPanel(_leftPanel);
        _rightPanel.FocusReceived += (_, _) => SetFocusedPanel(_rightPanel);
        _leftPanel.PaneFocusRequested += (_, selectLeft) => FocusPane(selectLeft);
        _rightPanel.PaneFocusRequested += (_, selectLeft) => FocusPane(selectLeft);
        _leftPanel.EqualizePanesRequested += OnEqualizePanesRequested;
        _rightPanel.EqualizePanesRequested += OnEqualizePanesRequested;

        _leftPanel.ThemeSelected  += (_, theme) => ChangeTheme(theme);
        _rightPanel.ThemeSelected += (_, theme) => ChangeTheme(theme);

        // Exit: command bar button or Ctrl+Q
        _leftPanel.ExitRequested  += (_, _) => ExitApplication();
        _rightPanel.ExitRequested += (_, _) => ExitApplication();
        Application.AddMessageFilter(this);

        // Status bar — subscribes to AppLog and shows Warn/Error messages
        _statusIcon = new ToolStripStatusLabel("✓")
        {
            AutoSize  = false,
            Width     = 20,
            ForeColor = ThemeManager.MutedText,
        };
        _statusMessage = new ToolStripStatusLabel("Ready")
        {
            Spring      = true,
            TextAlign   = ContentAlignment.MiddleLeft,
            ForeColor   = ThemeManager.MutedText,
            ToolTipText = "Click to open log file",
        };
        _statusMessage.Click += (_, _) => AppLog.OpenLogFile();
        _statusDismiss = new ToolStripStatusLabel("×")
        {
            AutoSize    = false,
            Width       = 20,
            TextAlign   = ContentAlignment.MiddleCenter,
            Visible     = false,
            ToolTipText = "Dismiss",
        };
        _statusDismiss.Click += (_, _) => ClearStatus();

        _statusBar = new StatusStrip { SizingGrip = false };
        _statusBar.Items.AddRange(new ToolStripItem[] { _statusIcon, _statusMessage, _statusDismiss });
        Controls.Add(_statusBar);

        _statusClearTimer = new System.Windows.Forms.Timer
        {
            Interval = WarningStatusDurationMilliseconds,
        };
        _statusClearTimer.Tick += (_, _) => ClearStatus();
        AppLog.MessageLogged += OnLogMessage;
        if (AppLog.TakeLatestUserMessage() is { } startupMessage)
            OnLogMessage(startupMessage);

        _pathPollTimer = new System.Windows.Forms.Timer
        {
            Interval = IdleRefreshIntervalMilliseconds,
        };
        _pathPollTimer.Tick += OnPathPollTick;
        _leftPanel.RefreshActivityObserved += OnRefreshActivityObserved;
        _rightPanel.RefreshActivityObserved += OnRefreshActivityObserved;

        Load        += OnLoad;
        FormClosing += OnFormClosing;
        _miMinimizeToTray = new ToolStripMenuItem("Minimize to tray on close")
        {
            Checked      = _settings.MinimizeToTray,
            CheckOnClick = true,
        };
        _miMinimizeToTray.CheckedChanged += (_, _) =>
        {
            _settings.MinimizeToTray = _miMinimizeToTray.Checked;
            _saveSettings(_settings);
            UpdateMinimizeToTrayUi();
        };

        var openItem = new ToolStripMenuItem("Open MultiExplorer");
        openItem.Font = new Font(openItem.Font, FontStyle.Bold);
        openItem.Click += (_, _) => ShowMainWindow();

        var exitItem = new ToolStripMenuItem("Exit");
        exitItem.Click += (_, _) => ExitApplication();

        var aboutItem = new ToolStripMenuItem("About MultiExplorer");
        aboutItem.Click += (_, _) => PanelView.ShowAboutDialog(this);

        var viewLogItem = new ToolStripMenuItem("View log");
        viewLogItem.Click += (_, _) => AppLog.OpenLogFile();

        _trayMenu = new ContextMenuStrip();
        _trayMenu.Items.Add(openItem);
        _trayMenu.Items.Add(new ToolStripSeparator());
        _trayMenu.Items.Add(_miMinimizeToTray);
        _trayMenu.Items.Add(new ToolStripSeparator());
        _trayMenu.Items.Add(aboutItem);
        _trayMenu.Items.Add(viewLogItem);
        _trayMenu.Items.Add(new ToolStripSeparator());
        _trayMenu.Items.Add(exitItem);

        _trayIcon = new NotifyIcon
        {
            // Keep the notification-area icon in sync with the taskbar icon.
            Icon             = this.Icon,
            Text             = "MultiExplorer",
            ContextMenuStrip = _trayMenu,
            Visible          = false,
        };
        _trayIcon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowMainWindow(); };
        _trayIcon.BalloonTipClicked += (_, _) => ShowMainWindow();

        _archiveNotifier = new ArchiveErrorNotifier(this, _trayIcon, () => _isInSystemTray);
        _leftPanel.SetArchiveNotifier(_archiveNotifier);
        _rightPanel.SetArchiveNotifier(_archiveNotifier);

        _operations.OperationsChanged += OnOperationsChanged;
        _archiveOperations.OperationsChanged += OnArchiveOperationsChanged;
        _operations.OperationsBecameIdle += OnOperationsBecameIdle;
        _operations.OperationFinished += OnOperationFinished;
        _leftPanel.HistoryRequested += OnHistoryRequested;
        _rightPanel.HistoryRequested += OnHistoryRequested;
        _leftPanel.RecycleBinActionRequested += OnRecycleBinActionRequested;
        _rightPanel.RecycleBinActionRequested += OnRecycleBinActionRequested;
        UpdateOperationTrayStatus();

        UpdateStartWithWindowsUi();
        UpdateMinimizeToTrayUi();

        RestoreWindowState();
        ApplyApplicationTheme();

        // Keep sign-in registration independent of whether Windows ever presents
        // the initial form. Startup launches begin fully transparent and hidden,
        // and some launchers can suppress the first Shown event altogether.
#if DEBUG
        // Testing a developer build must not redirect the installed app's
        // sign-in task. Keep the explicit test hook available.
        _ = synchronizeStartupRegistration?.Invoke();
#else
        _ = (synchronizeStartupRegistration ?? SynchronizeStartupRegistrationAsync)();
#endif
    }

    private OperationWindowPlacement GetOperationWindowPlacement()
    {
        Rectangle anchor = WindowState == FormWindowState.Minimized
            ? RestoreBounds
            : Bounds;
        Screen screen = Screen.FromRectangle(anchor);
        Rectangle workArea = screen.WorkingArea;
        return new OperationWindowPlacement
        {
            OwnerWindowHandle = Handle.ToInt64(),
            OwnerProcessId = Environment.ProcessId,
            AnchorLeft = anchor.Left,
            AnchorTop = anchor.Top,
            AnchorWidth = anchor.Width,
            AnchorHeight = anchor.Height,
            WorkAreaLeft = workArea.Left,
            WorkAreaTop = workArea.Top,
            WorkAreaWidth = workArea.Width,
            WorkAreaHeight = workArea.Height,
        };
    }

    private bool ConfirmDeletion(
        FileOperationKind operation,
        IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (!_settings.ConfirmFileAndFolderDeletions)
            return true;

        using var dialog = new DeleteConfirmationDialog(operation, paths);
        return dialog.ShowDialog(this) == DialogResult.OK;
    }

    private async Task<bool> PrepareDeletionAsync(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (IsDisposed || Disposing) return false;

        bool[] results = await Task.WhenAll(
            _leftPanel.NavigateAwayFromDeletionTargetsAsync(paths),
            _rightPanel.NavigateAwayFromDeletionTargetsAsync(paths));
        return !IsDisposed && !Disposing
            && results.All(static succeeded => succeeded);
    }

    private void ChangeTheme(ApplicationTheme theme)
    {
        if (theme == ThemeManager.Current) return;
        ThemeManager.SetCurrent(theme);
        _settings.ApplicationTheme = theme.ToString();
        _saveSettings(_settings);

        // Explorer's DirectUI file and folder views bind to their theme when
        // created. Recreate them after changing the process preference so the
        // entire view, including selection visuals, changes immediately.
        _leftPanel.RecreateShellViewsForTheme();
        _rightPanel.RecreateShellViewsForTheme();
        ApplyApplicationTheme();
    }

    private void ApplyApplicationTheme()
    {
        SuspendLayout();
        ThemeManager.ApplyTo(this);
        _leftPanel.ApplyTheme();
        _rightPanel.ApplyTheme();
        _navigationTree.ApplyTheme();
        _fileSearchDialog?.ApplyTheme();
        _keyboardShortcutsForm?.ApplyTheme();
        foreach (Form window in Application.OpenForms.Cast<Form>().ToArray())
        {
            if (window is ArchiveCreateDialog or ArchiveExtractionProgressForm)
            {
                ThemeManager.ApplyTo(window);
                if (window.IsHandleCreated) ThemeManager.ApplyNativeWindow(window.Handle);
            }
        }
        ThemeManager.ApplyToolStrip(_statusBar);
        ThemeManager.ApplyToolStrip(_trayMenu);
        BackColor = ThemeManager.Background;
        ForeColor = ThemeManager.Text;
        if (_currentStatusEntry is { } statusEntry)
            ShowStatus(statusEntry);
        else
            ClearStatus();
        if (IsHandleCreated) ThemeManager.ApplyNativeWindow(Handle);
        ResumeLayout(true);
        Refresh();
    }

    private void OnLoad(object? sender, EventArgs e) => Shown += OnShown;

    private void OnShown(object? sender, EventArgs e)
    {
        Shown -= OnShown;
        _startupTiming?.Mark("MainFormShownWhileTransparent");

        _leftCollapsed     = _settings.LeftPanelCollapsed;
        _rightCollapsed    = _settings.RightPanelCollapsed;
        if (_settings.SplitterPositionVersion < AppSettings.CurrentSplitterPositionVersion)
        {
            // Apply a newly chosen product default once to existing installations.
            // Merely changing AppSettings.SplitterDistance does not affect an existing
            // settings file because its saved SplitterRatio otherwise wins here.
            _splitterLeft = AppSettings.DefaultSplitterDistance;
            _splitterRatio = CalculateSplitterRatio(_splitterLeft, _layoutPanel.Width);
            _settings.SplitterPositionVersion = AppSettings.CurrentSplitterPositionVersion;
        }
        else if (_settings.SplitterRatio > 0 && _settings.SplitterRatio < 1)
        {
            _splitterRatio = _settings.SplitterRatio;
            _splitterLeft = SplitterLeftFromRatio(_splitterRatio, _layoutPanel.Width);
        }
        else
        {
            _splitterLeft = _settings.SplitterDistance > 0
                            ? _settings.SplitterDistance
                            : _layoutPanel.Width / 2;
            _splitterRatio = CalculateSplitterRatio(_splitterLeft, _layoutPanel.Width);
        }
        _splitterInitialized = true;

        if (_settings.WindowWidth == 0 && _settings.FileViewer is null)
            _settings.FileViewer = IsQuickLookAvailable()
                ? nameof(FileViewerMode.QuickLook) : nameof(FileViewerMode.BuiltIn);

        ExplorerHost.FileViewer = _settings.SelectedFileViewer;
        ExplorerHost.AllowMultipleViewerWindows = _settings.AllowMultipleViewerWindows;
        _settings.QuickLookEnabled = ExplorerHost.QuickLookEnabled;

        _initialLeftPaths = _settings.LeftPanelTabs is { Count: > 0 } leftTabs
            ? [.. leftTabs]
            : [_settings.LeftPanelPath];
        _initialRightPaths = _settings.RightPanelTabs is { Count: > 0 } rightTabs
            ? [.. rightTabs]
            : [_settings.RightPanelPath];
        if (_startupFolder is not null)
            _initialLeftPaths[0] = _startupFolder;

        _leftPanel.SetPathHistory(_settings.LeftPathHistory);
        _rightPanel.SetPathHistory(_settings.RightPathHistory);

        if (_startInSystemTray)
        {
            // A Windows sign-in launch only needs the message window, hotkey, and
            // notification icon. Creating IExplorerBrowser instances here competes
            // with every other sign-in application and delays the tray icon. The
            // saved panes are launched on demand when the user first opens the app.
            BeginInvoke((Action)(() =>
            {
                StartInSystemTray();
                _startupTiming?.Mark("SystemTrayReady");
            }));
            return;
        }

        BeginInitialPresentation();
    }

    private void BeginInitialPresentation()
    {
        if (_initialPresentationPending || IsDisposed || Disposing)
            return;
        if (_explorerPanelsLaunched) return;

        _initialPresentationPending = true;
        _startupTiming?.Mark("InitialPresentationStarted");
        _leftPanel.BeginInitialLoading(_initialLeftPaths[
            _startupFolder is null
                ? ResolveSavedActiveTabIndex(_initialLeftPaths,
                    _settings.LeftActiveTabIndex, _settings.LeftPanelPath)
                : 0]);
        _rightPanel.BeginInitialLoading(_initialRightPaths[
            ResolveSavedActiveTabIndex(_initialRightPaths,
                _settings.RightActiveTabIndex, _settings.RightPanelPath)]);

        // Give both panes usable bounds and handles while still transparent.
        // A saved collapsed pane can then initialize without expanding the
        // visible layout or delaying the first paint.
        bool savedLeftCollapsed = _leftCollapsed;
        bool savedRightCollapsed = _rightCollapsed;
        _leftCollapsed = false;
        _rightCollapsed = false;
        ApplyLayout();
        _leftPanel.CreateControl();
        _rightPanel.CreateControl();
        _leftCollapsed = savedLeftCollapsed;
        _rightCollapsed = savedRightCollapsed;
        ApplyLayout();

        ShowInTaskbar = true;
        Opacity = 1;
        Show();
        Refresh();
        _startupTiming?.Mark("MainWindowPainted");

        _startupLoadingTimeout = new System.Windows.Forms.Timer
        {
            Interval = InitialPresentationTimeoutMilliseconds,
        };
        _startupLoadingTimeout.Tick += OnStartupLoadingTimeout;
        _startupLoadingTimeout.Start();

        // Return to the message pump before starting the native Shell work.
        BeginInvoke((Action)LaunchExplorerPanels);
    }

    private void OnStartupLoadingTimeout(object? sender, EventArgs e)
    {
        if (!_initialPresentationPending || IsDisposed || Disposing) return;

        _startupTiming?.Mark("InitialContentTimedOut");
        AppLog.Debug(nameof(MainForm),
            $"Startup timeout; app={typeof(MainForm).Assembly.GetName().Version}; "
            + $"left: {_leftPanel.InitialLoadingStatus}; right: {_rightPanel.InitialLoadingStatus}.");
        AppLog.Warn(null, nameof(MainForm),
            "Initial Explorer content did not finish loading within 30 seconds; "
            + "remaining content will continue loading in the main window.");
        CompleteInitialPresentation(timedOut: true);
    }

    private void CompleteInitialPresentation(bool timedOut = false)
    {
        if (!_initialPresentationPending) return;

        _initialPresentationPending = false;
        StopStartupLoadingTimeout();
        _leftPanel.CompleteInitialLoading(requireActiveHost: timedOut);
        _rightPanel.CompleteInitialLoading(requireActiveHost: timedOut);
        InitialPresentationCompleted?.Invoke(this, EventArgs.Empty);
        // Start the shared tree only after both browsers have initialized:
        // Shell navigation trees share process-wide image-list state.
        _navigationTree.Launch();
        ShowActiveFolderInNavigationPane();
        BeginInvoke((Action)(() =>
        {
            if (!IsDisposed && !Disposing && Visible) PrepareKeyboardShortcuts();
        }));
        _ = WarmContextMenuCachesAsync();
        PrepareOfficeRenderer();
    }

    private void PrepareOfficeRenderer()
    {
        if (ExplorerHost.FileViewer == FileViewerMode.BuiltIn && !IsDisposed && !Disposing)
        {
            _ = WarmOfficeRendererAsync();
            (_focusedPanel ?? _leftPanel).PrepareFileViewer();
        }
    }

    private async Task WarmOfficeRendererAsync()
    {
        try { await _officeRenderer.WarmUpAsync(_historyLifetime.Token).ConfigureAwait(false); }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        { AppLog.Debug(ex, nameof(MainForm), "Office preview preparation stopped."); }
        catch (Exception ex)
        { AppLog.Debug(ex, nameof(MainForm), "The Office preview engine will retry when a document is opened."); }
    }

    private void StopStartupLoadingTimeout()
    {
        if (_startupLoadingTimeout is null) return;

        _startupLoadingTimeout.Stop();
        _startupLoadingTimeout.Tick -= OnStartupLoadingTimeout;
        _startupLoadingTimeout.Dispose();
        _startupLoadingTimeout = null;
    }

    private void CancelInitialPresentation()
    {
        _initialPresentationPending = false;
        StopStartupLoadingTimeout();
    }

    private void LaunchExplorerPanels()
    {
        if (_explorerPanelsLaunched || IsDisposed || Disposing)
            return;

        _explorerPanelsLaunched = true;

        // ExplorerBrowser's two navigation trees share Shell image-list state.
        // Initializing both on separate STA threads at exactly the same time can
        // leave either tree with blank icon slots until that browser is recreated.
        // Start the second browser once the first native navigation is ready.
        // Prepare both managed file lists immediately so disk enumeration and
        // sorting do not also have to wait for the first browser.
        bool leftContentReady = false;
        bool rightContentReady = false;
        bool completionStarted = false;

        void TryCompleteInitialPresentation()
        {
            if (!leftContentReady || !rightContentReady || completionStarted
                || IsDisposed || Disposing)
                return;

            completionStarted = true;
            _startupTiming?.Mark("BothPanesReady");
            _ = CompleteAndRestoreLeftNavigationAsync();
        }

        async Task CompleteAndRestoreLeftNavigationAsync()
        {
            // Release the final loading state before repairing tree expansion
            // reset by the second browser's initialization.
            CompleteInitialPresentation();
            if (!IsDisposed && !Disposing)
                await _leftPanel.RestoreActiveNavigationPaneAsync();
        }

        EventHandler? leftContentCompleted = null;
        leftContentCompleted = (_, _) =>
        {
            _leftPanel.InitialBrowserReady -= leftContentCompleted;
            _startupTiming?.Mark("LeftContentReady");
            leftContentReady = true;
            TryCompleteInitialPresentation();
        };
        _leftPanel.InitialBrowserReady += leftContentCompleted;

        EventHandler? launchRightPanel = null;
        launchRightPanel = (_, _) =>
        {
            _leftPanel.InitialNavigationReady -= launchRightPanel;
            _startupTiming?.Mark("LeftNavigationReady");
            if (!IsDisposed && !Disposing)
            {
                // ExplorerBrowser navigation trees share process-wide Shell
                // state. Initialising the second tree can reset the expansion
                // applied to the first, so restore the left tree once the right
                // browser has completed its own initial navigation.
                EventHandler? restoreLeftNavigation = null;
                restoreLeftNavigation = (_, _) =>
                {
                    _rightPanel.InitialBrowserReady -= restoreLeftNavigation;
                    _startupTiming?.Mark("RightContentReady");
                    rightContentReady = true;
                    TryCompleteInitialPresentation();
                };
                _rightPanel.InitialBrowserReady += restoreLeftNavigation;
                if (_startupTiming is { } rightNavigationTiming)
                {
                    EventHandler? rightNavigationReady = null;
                    rightNavigationReady = (_, _) =>
                    {
                        _rightPanel.InitialNavigationReady -= rightNavigationReady;
                        rightNavigationTiming.Mark("RightNavigationReady");
                    };
                    _rightPanel.InitialNavigationReady += rightNavigationReady;
                }
                _startupTiming?.Mark("RightPaneLaunchStarted");
                _rightPanel.LaunchPreparedBrowser();
                // If the overall timeout expired while this pane was waiting,
                // it can expose its content once its browser has been started.
                // Until then keep its saved tabs and queued activation protected.
                if (!_initialPresentationPending)
                    _rightPanel.CompleteInitialLoading(requireActiveHost: true);
            }
        };
        _leftPanel.InitialNavigationReady += launchRightPanel;
        if (_startupTiming is { } nativeNavigationTiming)
        {
            _leftPanel.InitialFileListPresented += (_, _) =>
                nativeNavigationTiming.Mark("LeftFileListPresented");
            _rightPanel.InitialFileListPresented += (_, _) =>
                nativeNavigationTiming.Mark("RightFileListPresented");
            _leftPanel.InitialNativeNavigationCompleted += (_, _) =>
                nativeNavigationTiming.Mark("LeftNativeNavigationCompleted");
            _rightPanel.InitialNativeNavigationCompleted += (_, _) =>
                nativeNavigationTiming.Mark("RightNativeNavigationCompleted");
        }
        _rightPanel.Launch(_initialRightPaths,
            ResolveSavedActiveTabIndex(_initialRightPaths,
                _settings.RightActiveTabIndex, _settings.RightPanelPath),
            deferNativeBrowser: true);
        _startupTiming?.Mark("RightPaneContentPreparationStarted");
        _startupTiming?.Mark("LeftPaneLaunchStarted");
        _leftPanel.Launch(_initialLeftPaths,
            _startupFolder is null
                ? ResolveSavedActiveTabIndex(_initialLeftPaths,
                    _settings.LeftActiveTabIndex, _settings.LeftPanelPath)
                : 0);

        BeginFastRefreshWindow();
        if (!_isInSystemTray) _pathPollTimer.Start();
        SetFocusedPanel(_leftCollapsed ? _rightPanel : _leftPanel);
    }

    private static async Task WarmContextMenuCachesAsync()
    {
        try
        {
            await Task.WhenAll(
                ShellNewMenu.WarmCacheAsync(),
                QuickAccessService.WarmCacheAsync());
        }
        catch (Exception ex)
        {
            AppLog.Debug(ex, nameof(WarmContextMenuCachesAsync),
                "Could not pre-load context-menu data.");
        }
    }

    private void StartInSystemTray()
    {
        if (IsDisposed || Disposing) return;

        _isInSystemTray = true;
        _pathPollTimer.Stop();
        _trayIcon.Visible = true;
        Hide();
        // Suppress the taskbar button only during the transparent startup show.
        // Once hidden, use the same window style as a normal tray minimize so
        // Windows delivers the broadcast sent by a second/taskbar launch.
        ShowInTaskbar = true;
        // Recreating the handle while hidden replays the old WINDOWPLACEMENT on
        // the new window. A hidden maximized window still reports showCmd =
        // SW_SHOWMAXIMIZED, so WinForms' SetWindowPlacement restore re-shows the
        // recreated window even though the form's logical Visible state stays
        // false. WinForms then never treats the window as shown, so the startup
        // presentation never runs and an empty main window is left on screen.
        // Hide the window again to match the state WinForms believes.
        if (!Visible && NativeMethods.IsWindowVisible(Handle))
            NativeMethods.ShowWindow(Handle, NativeMethods.SW_HIDE);
        Opacity = 1;
        if (_settings.StartWithWindows && _settings.ShowStartupNotification)
        {
            _startupNotification = new StartupTrayNotification(_trayIcon);
            _startupNotification.Show();
        }
    }

    /// <summary>Hides the main window while keeping the app available from the notification area.</summary>
    private void HideMainWindowToTray()
    {
        _keyboardShortcutsForm?.Close();
        _isInSystemTray = true;
        SaveSettings();
        _pathPollTimer.Stop();
        _trayIcon.Visible = true;
        Hide();
        CancelTrayRestore();
    }

    private void OnPathPollTick(object? sender, EventArgs e)
    {
        _ = RefreshHistoryStateAsync();
        _leftPanel.PollPath();
        _rightPanel.PollPath();
        SetPathPollInterval(GetPathPollInterval(
            Environment.TickCount64, _fastRefreshUntilTick));
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        // Other applications share Windows' history. Refresh once when the
        // user returns, without repeatedly constructing Shell menus while idle.
        _historyRefreshRequested = true;
        _nextHistoryQueryAt = 0;
    }

    private void OnRefreshActivityObserved(object? sender, EventArgs e)
    {
        _historyRefreshRequested = true;
        BeginFastRefreshWindow();
    }

    private void BeginFastRefreshWindow()
    {
        _fastRefreshUntilTick = Environment.TickCount64
            + ActiveRefreshWindowMilliseconds;
        SetPathPollInterval(ActiveRefreshIntervalMilliseconds);
    }

    private void SetPathPollInterval(int interval)
    {
        if (_pathPollTimer.Interval != interval)
            _pathPollTimer.Interval = interval;
    }

    internal static int GetPathPollInterval(long now, long fastRefreshUntil) =>
        now < fastRefreshUntil
            ? ActiveRefreshIntervalMilliseconds
            : IdleRefreshIntervalMilliseconds;

    private void SetFocusedPanel(PanelView panel)
    {
        ArgumentNullException.ThrowIfNull(panel);
        if (ReferenceEquals(_focusedPanel, panel)) return;

        _focusedPanel?.SetFocusIndicator(false);
        _focusedPanel = panel;
        _focusedPanel.SetFocusIndicator(true);
        ShowActiveFolderInNavigationPane();
        if (_explorerPanelsLaunched && !_initialPresentationPending) panel.PrepareFileViewer();
    }

    private void FocusPane(bool selectLeft)
    {
        // A modal dialog owns keyboard input while the main window is disabled.
        if (!Visible || !Enabled) return;
        if (selectLeft && _leftCollapsed) ToggleCollapseLeft();
        if (!selectLeft && _rightCollapsed) ToggleCollapseRight();
        PanelView panel = selectLeft ? _leftPanel : _rightPanel;
        SetFocusedPanel(panel);
        panel.FocusPaneContent();
    }

    private async Task CloseAfterInitialOperationDiscoveryAsync()
    {
        try
        {
            await _operations.RefreshStatesAsync().ConfigureAwait(false);
            void Complete()
            {
                _checkingInitialOperationsBeforeClose = false;
                if (!IsDisposed && !Disposing && _operations.InitialDiscoveryComplete) Close();
            }
            if (IsDisposed || Disposing) return;
            if (InvokeRequired) BeginInvoke((Action)Complete);
            else Complete();
        }
        catch (OperationCanceledException) when (IsDisposed || Disposing) { }
        catch (Exception ex)
        {
            _checkingInitialOperationsBeforeClose = false;
            AppLog.Warn(ex, nameof(CloseAfterInitialOperationDiscoveryAsync), "Could not check active operations before closing.");
        }
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        bool userRequestedExit = _forceClose
            || e.CloseReason == CloseReason.ApplicationExitCall
            || (e.CloseReason == CloseReason.UserClosing && !_settings.MinimizeToTray);
        if (!_skipOperationPrompt && userRequestedExit
            && e.CloseReason != CloseReason.WindowsShutDown && !_operations.InitialDiscoveryComplete)
        {
            e.Cancel = true;
            if (!_checkingInitialOperationsBeforeClose)
            {
                _checkingInitialOperationsBeforeClose = true;
                _ = CloseAfterInitialOperationDiscoveryAsync();
            }
            return;
        }
        if (!_skipOperationPrompt && ActiveOperationCount > 0 && userRequestedExit)
        {
            using var dialog = new OperationExitDialog(
                ActiveOperationCount, DescribeActiveWork(), _archiveOperations.ActiveCount);
            dialog.ShowDialog(this);
            switch (dialog.Choice)
            {
                case OperationExitChoice.ExitAndContinue:
                    break;
                case OperationExitChoice.WaitInTray:
                    e.Cancel = true;
                    _forceClose = false;
                    _exitWhenOperationsComplete = true;
                    HideMainWindowToTray();
                    BeginInvoke((MethodInvoker)(() => OnOperationsBecameIdle(this, EventArgs.Empty)));
                    return;
                case OperationExitChoice.CancelAndExit:
                    e.Cancel = true;
                    _forceClose = false;
                    _exitWhenOperationsComplete = true;
                    _operations.CancelAll();
                    _archiveOperations.CancelAll();
                    HideMainWindowToTray();
                    BeginInvoke((MethodInvoker)(() => OnOperationsBecameIdle(this, EventArgs.Empty)));
                    return;
                default:
                    e.Cancel = true;
                    _forceClose = false;
                    return;
            }
        }

        if (!_forceClose && e.CloseReason == CloseReason.UserClosing && _settings.MinimizeToTray)
        {
            e.Cancel = true;
            HideMainWindowToTray();
            return;
        }

        if (!_browsersPreparedForExit && e.CloseReason != CloseReason.WindowsShutDown)
        {
            e.Cancel = true;
            if (!_preparingBrowsersForExit)
            {
                _preparingBrowsersForExit = true;
                _skipOperationPrompt = true;
                CancelInitialPresentation();
                CancelTrayRestore();
                _pathPollTimer.Stop();
                _ = CloseAfterBrowserShutdownAsync();
            }
            return;
        }

        if (e.CloseReason == CloseReason.WindowsShutDown)
            _archiveOperations.CancelAll();
        else
        {
            _archiveOperations.StopAcceptingNewOperations();
            foreach (ArchiveCreateDialog window in Application.OpenForms.OfType<ArchiveCreateDialog>().ToArray())
                window.MainWindowClosed(_archiveOperations);
            _leftPanel.ContinueArchivesAfterMainWindowCloses();
            _rightPanel.ContinueArchivesAfterMainWindowCloses();
        }
        CancelInitialPresentation();
        CancelTrayRestore();
        Application.RemoveMessageFilter(this);
        _startupNotification?.Dispose();
        _startupNotification = null;
        _archiveNotifier.Dispose();
        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        _pathPollTimer.Stop();
        _pathPollTimer.Dispose();
        _statusClearTimer.Stop();
        _statusClearTimer.Dispose();
        AppLog.MessageLogged -= OnLogMessage;
        _operations.OperationsChanged -= OnOperationsChanged;
        _archiveOperations.OperationsChanged -= OnArchiveOperationsChanged;
        _operations.OperationsBecameIdle -= OnOperationsBecameIdle;
        _operations.OperationFinished -= OnOperationFinished;
        _operations.Dispose();

        SaveSettings();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _ = ShutdownFileViewersAsync();
        if (disposing && !_historyLifetime.IsCancellationRequested)
        {
            _historyLifetime.Cancel();
            _historyLifetime.Dispose();
        }
        if (disposing)
        {
            _keyboardShortcutsForm?.Dispose();
            _keyboardShortcutsForm = null;
            CancelInitialPresentation();
            CancelTrayRestore();
            _startupNotification?.Dispose();
            _startupNotification = null;
            _operations.OperationsChanged -= OnOperationsChanged;
            _archiveOperations.OperationsChanged -= OnArchiveOperationsChanged;
            _operations.OperationsBecameIdle -= OnOperationsBecameIdle;
            _operations.OperationFinished -= OnOperationFinished;
            _operations.Dispose();
        }
        base.Dispose(disposing);
        // The window and its children are destroyed, so the UI thread no longer
        // answers accessibility requests that could wait on a browser STA. Only
        // now let the hidden exit-time browser hosts finish their slow teardown.
        if (disposing)
        {
            _leftPanel.ReleaseDetachedBrowsers();
            _rightPanel.ReleaseDetachedBrowsers();
        }
    }

    internal Task ShutdownFileViewersAsync()
    {
        if (Interlocked.Exchange(ref _viewerShutdownStarted, 1) == 0) _ = FinishViewerShutdownAsync();
        return _viewerShutdownCompleted.Task;
    }

    private async Task FinishViewerShutdownAsync()
    {
        try
        {
            try { await _viewerShutdown.ShutdownAsync(); }
            finally
            {
                if (_ownsOfficeRenderer && _officeRenderer is IAsyncDisposable renderer)
                    await renderer.DisposeAsync();
            }
            _viewerShutdownCompleted.TrySetResult();
        }
        catch (Exception ex)
        {
            AppLog.Warn(ex, nameof(MainForm), "Could not finish viewer shutdown.");
            _viewerShutdownCompleted.TrySetException(ex);
        }
    }

    internal static int ResolveSavedActiveTabIndex(
        IReadOnlyList<string> tabPaths, int? savedIndex, string? lastActivePath)
    {
        ArgumentNullException.ThrowIfNull(tabPaths);
        if (tabPaths.Count == 0) return 0;
        if (savedIndex is int selectedIndex)
            return Math.Clamp(selectedIndex, 0, tabPaths.Count - 1);

        for (int index = 0; index < tabPaths.Count; index++)
        {
            if (string.Equals(tabPaths[index], lastActivePath,
                    StringComparison.OrdinalIgnoreCase))
                return index;
        }

        return 0;
    }

    private void SaveSettings()
    {
        _keyboardShortcutsForm?.CapturePlacement();
        Rectangle bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        _settings.WindowX          = bounds.X;
        _settings.WindowY          = bounds.Y;
        _settings.WindowWidth      = bounds.Width;
        _settings.WindowHeight     = bounds.Height;
        _settings.WindowState      = WindowState == FormWindowState.Maximized ? "Maximized" : "Normal";
        _settings.SplitterDistance    = _splitterLeft;
        _settings.SplitterRatio       = _splitterRatio;
        _settings.LeftPanelCollapsed  = _leftCollapsed;
        _settings.RightPanelCollapsed = _rightCollapsed;

        // A sign-in launch deliberately leaves the Explorer panes dormant. Keep
        // their persisted paths intact if the session ends before the user opens
        // the window, rather than replacing them with empty/default values.
        if (_explorerPanelsLaunched)
        {
            // The user can close the visible window while the second pane is
            // still waiting to launch. Preserve any tabs not yet materialized.
            if (_leftPanel.ActiveTabIndex >= 0)
            {
                _settings.LeftPanelTabs = _leftPanel.GetAllPaths();
                _settings.LeftActiveTabIndex = _leftPanel.ActiveTabIndex;
                _settings.LeftPanelPath = _leftPanel.CurrentPath();
            }
            if (_rightPanel.ActiveTabIndex >= 0)
            {
                _settings.RightPanelTabs = _rightPanel.GetAllPaths();
                _settings.RightActiveTabIndex = _rightPanel.ActiveTabIndex;
                _settings.RightPanelPath = _rightPanel.CurrentPath();
            }
        }
        _settings.LeftPreviewPaneWidth = _leftPanel.PreviewPaneWidth;
        _settings.RightPreviewPaneWidth = _rightPanel.PreviewPaneWidth;
        _settings.LeftExplorerContentLayout = _leftPanel.StartupContentLayout;
        _settings.RightExplorerContentLayout = _rightPanel.StartupContentLayout;
        _settings.LeftDetailsColumnOrder = [.. _leftPanel.DetailsColumnOrder];
        _settings.RightDetailsColumnOrder = [.. _rightPanel.DetailsColumnOrder];
        _settings.LeftPathHistory  = _leftPanel.GetPathHistory();
        _settings.RightPathHistory = _rightPanel.GetPathHistory();

        _saveSettings(_settings);
    }

    private void ShowMainWindow()
    {
        // Reopening the window withdraws a pending "wait then exit" or "cancel
        // then exit" choice. The user is working again and must not be closed
        // out when the operation queue next drains.
        _exitWhenOperationsComplete = false;
        _startupNotification?.Dispose();
        _startupNotification = null;
        if (_trayRestoreCancellation is not null) return;
        if (!Visible && _explorerPanelsLaunched)
        {
            // Showing/activating a native parent can synchronously enter every
            // attached browser input queue, before any repaint timeout can run.
            _isInSystemTray = false;
            var cancellation = new CancellationTokenSource();
            _trayRestoreCancellation = cancellation;
            _ = RestoreFromTrayAsync(cancellation, cancellation.Token, NativeMethods.GetForegroundWindow());
            return;
        }
        ShowPreparedMainWindow();
    }

    private void ShowPreparedMainWindow()
    {
        _isInSystemTray = false;
        ShowInTaskbar = true;
        Opacity = _initialPresentationPending || _explorerPanelsLaunched ? 1 : 0;
        Show();
        WindowState = _settings.WindowState == "Maximized"
            ? FormWindowState.Maximized : FormWindowState.Normal;
        _trayIcon.Visible = false;
        Activate();
        BringToFront();
        if (!_initialPresentationPending && !_explorerPanelsLaunched)
        {
            BeginInitialPresentation();
            return;
        }
        if (_explorerPanelsLaunched)
        {
            BeginFastRefreshWindow();
            _pathPollTimer.Start();
        }
    }

    private bool SetRestoreCloak(bool cloaked)
    {
        if (!IsHandleCreated) return false;
        int value = cloaked ? 1 : 0;
        return NativeMethods.DwmSetWindowAttribute(Handle, NativeMethods.DWMWA_CLOAK,
            ref value, sizeof(int)) >= 0;
    }

    private async Task RestoreFromTrayAsync(CancellationTokenSource cancellation,
        CancellationToken cancellationToken, IntPtr previousForeground)
    {
        try
        {
            Task ready = PaintNativeTrayRestoreAsync(cancellationToken);
            try { await ready.WaitAsync(TimeSpan.FromMilliseconds(150), cancellationToken); }
            catch (TimeoutException)
            {
                // This window has its own STA, without any Shell child windows
                // or attached input queues. Even a stuck extension cannot hang it.
                _trayRestoreProgress = new TrayRestoreProgress(previousForeground, () =>
                {
                    if (IsDisposed || Disposing || !IsHandleCreated) return;
                    try
                    {
                        BeginInvoke((Action)(() =>
                        {
                            if (ReferenceEquals(cancellation, _trayRestoreCancellation)) HideMainWindowToTray();
                        }));
                    }
                    catch (InvalidOperationException ex)
                    { AppLog.Debug(ex, nameof(RestoreFromTrayAsync), "The window closed before restore cancellation."); }
                });
            }
            await ready;
            if (cancellationToken.IsCancellationRequested || IsDisposed || Disposing) return;
            CompleteTrayRestore(cancellation, cancellationToken, previousForeground);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Hiding or closing superseded this restore.
        }
        catch (Exception ex)
        {
            AppLog.Warn(ex, nameof(RestoreFromTrayAsync), "Could not restore the folder views. Please try opening MultiExplorer again.");
            if (ReferenceEquals(cancellation, _trayRestoreCancellation))
            {
                _isInSystemTray = true;
                CancelTrayRestore();
            }
        }
    }

    private async Task PaintNativeTrayRestoreAsync(CancellationToken cancellationToken)
    {
        await Task.WhenAll(_leftPanel.PaintAfterTrayRestoreAsync(cancellationToken),
            _rightPanel.PaintAfterTrayRestoreAsync(cancellationToken));
    }

    private void CompleteTrayRestore(CancellationTokenSource cancellation, CancellationToken cancellationToken,
        IntPtr previousForeground)
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired) { BeginInvoke((Action)(() => CompleteTrayRestore(cancellation, cancellationToken, previousForeground))); return; }
        if (!ReferenceEquals(cancellation, _trayRestoreCancellation)) return;
        IntPtr foreground = NativeMethods.GetForegroundWindow();
        IntPtr progress = _trayRestoreProgress?.WindowHandle ?? IntPtr.Zero;
        if (foreground != previousForeground && foreground != Handle && (progress == IntPtr.Zero || foreground != progress))
        {
            // The user moved on while the Shell was busy. Leave the app in its
            // tray instead of taking focus when that old request finally finishes.
            _isInSystemTray = true;
            CancelTrayRestore();
            return;
        }
        if (ThemeManager.IsDark) SetRestoreCloak(cloaked: true);
        ShowPreparedMainWindow();
        _ = FinishTrayRestorePaintAsync(cancellation, cancellationToken);
    }

    private async Task FinishTrayRestorePaintAsync(CancellationTokenSource cancellation,
        CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(1));
            await PaintNativeTrayRestoreAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return; }
        catch (Exception ex)
        { AppLog.Debug(ex, nameof(FinishTrayRestorePaintAsync), "Could not finish the native repaint before revealing the window."); }
        if (IsDisposed || Disposing || cancellationToken.IsCancellationRequested) return;
        RevealTrayRestore(cancellation);
    }

    private void RevealTrayRestore(CancellationTokenSource cancellation)
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired) { BeginInvoke((Action)(() => RevealTrayRestore(cancellation))); return; }
        if (!ReferenceEquals(cancellation, _trayRestoreCancellation)) return;
        try { ThemeManager.PaintManagedWindowTree(this); }
        finally { CancelTrayRestore(); }
    }

    private void CancelTrayRestore()
    {
        CancellationTokenSource? cancellation = _trayRestoreCancellation;
        _trayRestoreCancellation = null;
        cancellation?.Cancel();
        cancellation?.Dispose();
        _trayRestoreProgress?.Dispose();
        _trayRestoreProgress = null;
        if (!Visible) _isInSystemTray = true;
        SetRestoreCloak(cloaked: false);
    }

    private void ToggleMainWindowFromGlobalHotkey()
    {
        if (ShouldShowMainWindowForGlobalHotkey(_isInSystemTray))
            ShowMainWindow();
        else
            HideMainWindowToTray();
    }

    private void ExitApplication()
    {
        _forceClose = true;
        Close();
    }

    private void ShowFolderCompare()
    {
        if (_leftPanel.IsBrowsingArchive || _rightPanel.IsBrowsingArchive)
        {
            MessageBox.Show(this, "Extract the archive items to a folder before comparing or syncing them.",
                "Sync files and folders", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using var dialog = new FolderCompareDialog(
            _leftPanel.CurrentPath(), _rightPanel.CurrentPath(), _operations.StartAsync,
            items => Task.FromResult(_operations.StartCopyBatch(items)));
        dialog.ShowDialog(this);
    }

    private void ShowFileSearch(PanelView sourcePane)
    {
        if (!Enabled) return;
        if (_fileSearchDialog is not null) { _fileSearchDialog.Activate(); return; }
        string folder = sourcePane.CurrentPath();
        if (!Path.IsPathFullyQualified(folder))
            folder = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var dialog = new FileSearchDialog(folder, _settings, new FileSearchService(),
            () => _saveSettings(_settings), sourcePane.ShowSearchResultContextMenu,
            viewerShutdown: _viewerShutdown, officeRenderer: _officeRenderer);
        _fileSearchDialog = dialog;
        dialog.FormClosed += (_, _) => _fileSearchDialog = null;
        dialog.Show(this);
    }

    private void ShowKeyboardShortcuts()
    {
        if (!Enabled || _preparingBrowsersForExit) return;
        KeyboardShortcutsForm popup = PrepareKeyboardShortcuts();
        if (popup.Visible)
        {
            popup.Activate();
            return;
        }
        popup.Show(this);
        popup.FocusSearch();
    }

    private KeyboardShortcutsForm PrepareKeyboardShortcuts()
    {
        if (_keyboardShortcutsForm is { IsDisposed: false } existing) return existing;
        var popup = new KeyboardShortcutsForm(_settings);
        _keyboardShortcutsForm = popup;
        popup.FormClosed += (_, _) => _keyboardShortcutsForm = null;
        popup.PrepareForDisplay(this);
        return popup;
    }

    private void ShowCreateShortcut(PanelView sourcePane, PanelView otherPane,
        string targetPath)
    {
        string currentFolder = sourcePane.CurrentPath();
        if (!Directory.Exists(currentFolder))
            currentFolder = Path.GetDirectoryName(targetPath) ?? currentFolder;

        using var dialog = new CreateShortcutDialog(targetPath, currentFolder,
            otherPane.CurrentPath(), new ShortcutCreationService());
        if (dialog.ShowDialog(this) != DialogResult.OK
            || dialog.CreatedPath is not { } createdPath)
            return;

        string? destination = Path.GetDirectoryName(createdPath);
        if (string.Equals(destination, sourcePane.CurrentPath(),
                StringComparison.OrdinalIgnoreCase))
            sourcePane.RefreshCurrentFolder();
        if (string.Equals(destination, otherPane.CurrentPath(),
                StringComparison.OrdinalIgnoreCase))
            otherPane.RefreshCurrentFolder();
    }

    private void TransferToOtherPane(PanelView destinationPane,
        OppositePaneTransferRequest request)
    {
        ArgumentNullException.ThrowIfNull(destinationPane);
        ArgumentNullException.ThrowIfNull(request);
        string? destination = destinationPane.AvailableFileOperationDestination;
        if (destination is null)
        {
            MessageBox.Show(this,
                "The opposite pane does not have an available folder.",
                "Cannot transfer items", MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        _operations.Start(request.Kind, request.Paths, destination);
    }

    private void OnOperationFinished(FileOperationRequest request, FileOperationState state)
    {
        if (InvokeRequired)
        {
            try { BeginInvoke(() => OnOperationFinished(request, state)); }
            catch (InvalidOperationException) { }
            return;
        }

        _leftPanel.OnFileOperationFinished(request, state);
        _rightPanel.OnFileOperationFinished(request, state);
    }

    private void OnOperationsChanged(object? sender, EventArgs e)
    {
        if (InvokeRequired)
        {
            try { BeginInvoke(() => OnOperationsChanged(sender, e)); }
            catch (InvalidOperationException) { }
            return;
        }

        int active = _operations.ActiveCount;
        ApplyHistoryState();
        if (active == 0) _ = RefreshHistoryStateAsync(force: true);
        UpdateOperationTrayStatus();
    }

    private void OnOperationsBecameIdle(object? sender, EventArgs e)
    {
        if (!_exitWhenOperationsComplete || ActiveOperationCount > 0) return;
        _exitWhenOperationsComplete = false;
        _skipOperationPrompt = true;
        _forceClose = true;
        Close();
    }

    private void UpdateOperationTrayStatus()
    {
        int active = ActiveOperationCount;
        _trayIcon.Text = active == 0
            ? "MultiExplorer"
            : $"MultiExplorer — {active} operation(s) active";
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ThemeManager.ApplyNativeWindow(Handle, includeChildren: false);
        RegisterHotKeyFromSettings();
    }

    private void RegisterHotKeyFromSettings()
    {
        int mods = _settings.ShowWindowModifiers;
        int vk   = _settings.ShowWindowVk;

        if (NativeMethods.RegisterHotKey(Handle, HotkeyToggleWindow,
                mods | NativeMethods.MOD_NOREPEAT, vk))
        {
            _registeredModifiers = mods;
            _registeredVk        = vk;
            return;
        }

        // Silent fallback: try Ctrl+Alt+M (only if that differs from what was configured)
        int fbMods = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT;
        int fbVk   = NativeMethods.VK_M;
        if ((mods != fbMods || vk != fbVk)
            && NativeMethods.RegisterHotKey(Handle, HotkeyToggleWindow,
                   fbMods | NativeMethods.MOD_NOREPEAT, fbVk))
        {
            _registeredModifiers = fbMods;
            _registeredVk        = fbVk;
            return;
        }

        _registeredModifiers = 0;
        _registeredVk        = 0;
        AppLog.Warn(null, "GlobalHotkey",
            $"{HotkeyDialog.Describe(mods, vk)} could not be registered; use the tray icon to restore the window.");
    }

    private void OnSetHotkeyRequested()
    {
        // Show the dialog pre-filled with what is currently active (registered),
        // falling back to the configured value if nothing is registered.
        int curMods = _registeredModifiers != 0 ? _registeredModifiers : _settings.ShowWindowModifiers;
        int curVk   = _registeredModifiers != 0 ? _registeredVk        : _settings.ShowWindowVk;

        using var dlg = new HotkeyDialog(curMods, curVk);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        int newMods = dlg.SelectedModifiers;
        int newVk   = dlg.SelectedVk;
        if (newMods == _registeredModifiers && newVk == _registeredVk) return;

        NativeMethods.UnregisterHotKey(Handle, HotkeyToggleWindow);

        if (NativeMethods.RegisterHotKey(Handle, HotkeyToggleWindow,
                newMods | NativeMethods.MOD_NOREPEAT, newVk))
        {
            _registeredModifiers          = newMods;
            _registeredVk                 = newVk;
            _settings.ShowWindowModifiers = newMods;
            _settings.ShowWindowVk        = newVk;
            _saveSettings(_settings);
        }
        else
        {
            // Restore the previous registration and inform the user
            if (_registeredModifiers != 0)
                NativeMethods.RegisterHotKey(Handle, HotkeyToggleWindow,
                    curMods | NativeMethods.MOD_NOREPEAT, curVk);

            MessageBox.Show(this,
                $"{HotkeyDialog.Describe(newMods, newVk)} is already in use by another application.",
                "Could not register hotkey",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        NativeMethods.UnregisterHotKey(Handle, HotkeyToggleWindow);
        base.OnHandleDestroyed(e);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmPowerBroadcast) LogPowerNotification(m.WParam);
        if (m.Msg == (int)Program.WM_SHOW_INSTANCE)
        {
            ShowMainWindow();
            string? requestedFolder = ActivationRequestStore.TryTakeFolder();
            if (requestedFolder is not null)
                (_focusedPanel ?? _leftPanel).NavigateTo(requestedFolder);
            return;
        }
        if (m.Msg == NativeMethods.WM_HOTKEY && m.WParam.ToInt32() == HotkeyToggleWindow)
        {
            ToggleMainWindowFromGlobalHotkey();
            return;
        }
        base.WndProc(ref m);
    }

    public bool PreFilterMessage(ref Message m)
    {
        // Disabling a native child's UI parent can synchronously wait for its
        // busy STA. Suppress input until those children have detached instead.
        if (_preparingBrowsersForExit && IsHandleCreated
            && (m.HWnd == Handle || NativeMethods.IsChild(Handle, m.HWnd))
            && (m.Msg is >= 0x0100 and <= 0x0109 or >= 0x0200 and <= 0x020E
                or >= 0x00A0 and <= 0x00AD or >= 0x0240 and <= 0x024F or 0x0312))
            return true;

        // Do not treat these application-level shortcuts while the main window is
        // hidden in the notification area. ExplorerHost separately forwards the
        // shortcuts from native browser STAs while the window is visible.
        CommandBar.Cmd? shortcut = GetApplicationShortcut(
            m.Msg, m.WParam, Control.ModifierKeys);
        if (shortcut is CommandBar.Cmd.Undo or CommandBar.Cmd.Redo && IsHistoryTextInput(m.HWnd))
            return false;
        if (Visible && shortcut.HasValue
            && (m.HWnd == Handle || NativeMethods.IsChild(Handle, m.HWnd)
                || ActiveForm == this))
        {
            (_focusedPanel ?? _leftPanel).ExecuteCommand(shortcut.Value);
            return true;
        }
        return false;
    }

    internal static bool IsHistoryTextInput(IntPtr window) =>
        ExplorerHost.IsTextEditControl(window)
        || Control.FromChildHandle(window) is ManagedDetailsListView { IsRenameContinuationPending: true }
        || Control.FromChildHandle(window) is TextBoxBase
        || ExplorerHost.IsTextEditControl(NativeMethods.GetFocus());

    private ExplorerHost? GetHistoryHost() =>
        new[] { (_focusedPanel ?? _leftPanel).ActiveHost, _leftPanel.ActiveHost, _rightPanel.ActiveHost }
            .FirstOrDefault(host => host is not null && host.IsHandleCreated
                && host.NetworkStatus is not (NetworkPathStatus.Checking or NetworkPathStatus.Unavailable));

    private void ApplyHistoryState()
    {
        if (IsDisposed || Disposing) return;
        ShellHistoryState displayed = _historyExecuting || _operations.ActiveCount > 0
            ? new(_historyState.Undo with { Available = false }, _historyState.Redo with { Available = false })
            : _historyState;
        _leftPanel.SetHistoryState(displayed);
        _rightPanel.SetHistoryState(displayed);
    }

    private async Task RefreshHistoryStateAsync(bool force = false)
    {
        if (force) _historyRefreshRequested = true;
        if (IsDisposed || Disposing || !Visible || !Enabled || _historyQueryPending || _historyExecuting
            || _operations.ActiveCount > 0 || _historyLifetime.IsCancellationRequested
            || !_historyRefreshRequested
            || !force && Environment.TickCount64 < _nextHistoryQueryAt) return;
        // Clear before awaiting so activity arriving during this query requests
        // another refresh instead of being lost when the old query completes.
        _historyRefreshRequested = false;
        _historyQueryPending = true;
        _nextHistoryQueryAt = Environment.TickCount64 + 2_000;
        try
        {
            ExplorerHost? host = GetHistoryHost();
            ShellHistoryState state = host is null ? ShellHistoryState.Unavailable
                : await host.QueryHistoryAsync(_historyLifetime.Token);
            if (!_historyExecuting) _historyState = state;
        }
        catch (OperationCanceledException) when (_historyLifetime.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            _historyState = ShellHistoryState.Unavailable;
            _historyRefreshRequested = true;
            _nextHistoryQueryAt = Environment.TickCount64 + 30_000;
            AppLog.Debug(ex, nameof(RefreshHistoryStateAsync));
        }
        finally { _historyQueryPending = false; }
        ApplyHistoryState();
    }

    private async void OnHistoryRequested(object? sender, ShellHistoryAction action)
    {
        if (_historyExecuting || !_historyState.GetCommand(action).Available || _operations.ActiveCount > 0
            || _historyLifetime.IsCancellationRequested) return;
        _historyExecuting = true;
        ApplyHistoryState();
        try
        {
            if (GetHistoryHost() is { } host)
                await host.ExecuteHistoryAsync(action, Handle, _historyLifetime.Token);
            if (IsDisposed || Disposing) return;
            _leftPanel.RefreshCurrentFolder();
            _rightPanel.RefreshCurrentFolder();
        }
        catch (OperationCanceledException) when (_historyLifetime.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            string message = $"Windows could not {action.ToString().ToLowerInvariant()} the file operation.";
            AppLog.Warn(ex, nameof(OnHistoryRequested), message);
            if (!IsDisposed && !Disposing)
                MessageBox.Show(this, $"{message}\n\n{ex.Message}",
                    action.ToString(), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _historyExecuting = false;
            _historyState = ShellHistoryState.Unavailable;
            ApplyHistoryState();
            await RefreshHistoryStateAsync(force: true);
        }
    }

    private void OnRecycleBinActionRequested(object? sender, RecycleBinAction action)
    {
        try
        {
            switch (action)
            {
                case RecycleBinAction.Open:
                    OpenRecycleBinInFileExplorer();
                    break;

                case RecycleBinAction.RestoreAll:
                    RestoreRecycleBinContents();
                    break;

                case RecycleBinAction.Empty:
                    EmptyRecycleBinContents();
                    break;
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn(ex, nameof(OnRecycleBinActionRequested),
                $"The Recycle Bin command \"{action}\" could not be completed.");
            if (!IsDisposed && !Disposing)
                MessageBox.Show(this,
                    "MultiExplorer could not complete the Recycle Bin command. "
                        + "See the application log for details.",
                    "Recycle Bin", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    // File Explorer opens the Bin as a shell namespace; MultiExplorer's panes only
    // browse the file system, so the Bin gets its own Explorer window.
    private void OpenRecycleBinInFileExplorer()
    {
        using Process? process = Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            UseShellExecute = true,
            ArgumentList = { "/n,", RecycleBinService.NamespacePath },
        });
    }

    private void RestoreRecycleBinContents()
    {
        if (!RecycleBinService.TryRestoreAll(Handle, out string? failure))
        {
            AppLog.Warn(null, nameof(RestoreRecycleBinContents),
                failure ?? "The Recycle Bin contents could not be restored.");
            MessageBox.Show(this,
                failure ?? "The Recycle Bin contents could not be restored.",
                "Restore all items", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        // Restored items return to their original folders, which either pane may
        // currently display.
        _leftPanel.RefreshCurrentFolder();
        _rightPanel.RefreshCurrentFolder();
    }

    private void EmptyRecycleBinContents()
    {
        // Windows shows its own confirmation and progress UI; a cancelled prompt
        // is reported as a completed command by the service.
        if (!RecycleBinService.TryEmpty(Handle, out string? failure))
        {
            AppLog.Warn(null, nameof(EmptyRecycleBinContents),
                failure ?? "The Recycle Bin could not be emptied.");
            MessageBox.Show(this,
                failure ?? "The Recycle Bin could not be emptied.",
                "Empty Recycle Bin", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private async void OnSettingsRequested(object? sender, EventArgs e)
    {
        if (_settingsDialogOpen) return;
        _settingsDialogOpen = true;
        try
        {
            await ShowSettingsAsync();
        }
        catch (Exception ex)
        {
            AppLog.Warn(ex, nameof(OnSettingsRequested),
                "Could not apply the selected settings.");
            MessageBox.Show(
                this,
                "MultiExplorer could not apply all of the selected settings. "
                    + "See the application log for details.",
                "Settings",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
        finally
        {
            _settingsDialogOpen = false;
        }
    }

    private async Task ShowSettingsAsync()
    {
        bool? windowsLongPathsEnabled = null;
        try { windowsLongPathsEnabled = await _windowsLongPathSupport.IsEnabledAsync(_historyLifetime.Token); }
        catch (OperationCanceledException) when (_historyLifetime.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            AppLog.Debug(ex, nameof(ShowSettingsAsync), "Could not read the Windows long-path setting.");
        }
        if (IsDisposed || Disposing) return;
        var state = new SettingsDialogState(
            ThemeManager.Current,
            _settings.ShowWindowModifiers,
            _settings.ShowWindowVk,
            _settings.StartWithWindows,
            _settings.MinimizeToTray,
            _settings.QuickLookEnabled,
            _settings.ConfirmFileAndFolderDeletions,
            _settings.OpenExplorerWhenTabDroppedOutside,
            _settings.SortFoldersWithFilesByName,
            _settings.UseDirect3DRendering,
            _settings.MaximumTabsPerPane,
            _settings.BrowseArchivesAsFolders,
            _settings.ShowStartupNotification,
            _settings.UseFastLocalCopy,
            _settings.UseFastLocalMove,
            _settings.ArchiveAppendDateTime,
            windowsLongPathsEnabled,
            _settings.FileViewer,
            _settings.UseFastCopyForCompressedDestinations,
            _settings.AllowMultipleViewerWindows,
            _settings.SmoothScrollingEnabled);
        using var dialog = new SettingsForm(state, ExplorerOptions.Open,
            _windowsLongPathSupport.SetEnabledAsync);

        while (dialog.ShowDialog(this) == DialogResult.OK)
        {
            if (!TryUpdateHotkey(
                    dialog.SelectedHotkeyModifiers,
                    dialog.SelectedHotkeyVirtualKey))
            {
                dialog.DialogResult = DialogResult.None;
                continue;
            }

            bool startWithWindows = _settings.StartWithWindows;
            if (dialog.StartWithWindows != _settings.StartWithWindows)
            {
                (bool success, Exception? error) =
                    await StartupManager.TrySetEnabledAsync(
                        dialog.StartWithWindows);
                if (success)
                {
                    startWithWindows = dialog.StartWithWindows;
                }
                else
                {
                    AppLog.Warn(error!, nameof(ShowSettingsAsync),
                        "Could not update start-with-Windows registration.");
                    MessageBox.Show(
                        this,
                        "The Start with Windows setting could not be changed. "
                            + "The other settings were saved.",
                        "Settings",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                }
            }

            _settings.StartWithWindows = startWithWindows;
            _settings.ShowStartupNotification = startWithWindows && dialog.ShowStartupNotification;
            _settings.MinimizeToTray = dialog.MinimizeToTray;
            _settings.QuickLookEnabled = dialog.QuickLookEnabled;
            _settings.FileViewer = dialog.SelectedFileViewer.ToString();
            _settings.AllowMultipleViewerWindows = dialog.AllowMultipleViewerWindows;
            _settings.ConfirmFileAndFolderDeletions =
                dialog.ConfirmFileAndFolderDeletions;
            _settings.OpenExplorerWhenTabDroppedOutside =
                dialog.OpenExplorerWhenTabDroppedOutside;
            _settings.SortFoldersWithFilesByName =
                dialog.SortFoldersWithFilesByName;
            _settings.UseDirect3DRendering = dialog.UseDirect3DRendering;
            _settings.SmoothScrollingEnabled = dialog.SmoothScrollingEnabled;
            SmoothWheelMessageFilter.Enabled = _settings.SmoothScrollingEnabled;
            _settings.BrowseArchivesAsFolders = dialog.BrowseArchivesAsFolders;
            _settings.ArchiveAppendDateTime = dialog.ArchiveAppendDateTime;
            _settings.UseFastLocalCopy = dialog.UseFastLocalCopy;
            _settings.UseFastCopyForCompressedDestinations = dialog.UseFastCopyForCompressedDestinations;
            _settings.UseFastLocalMove = dialog.UseFastLocalMove;
            _leftPanel.SetArchiveBrowsing(_settings.BrowseArchivesAsFolders);
            _rightPanel.SetArchiveBrowsing(_settings.BrowseArchivesAsFolders);
            _settings.MaximumTabsPerPane = dialog.MaximumTabsPerPane;
            _leftPanel.SetMaximumTabsPerPane(_settings.MaximumTabsPerPane);
            _rightPanel.SetMaximumTabsPerPane(_settings.MaximumTabsPerPane);
            _leftPanel.SetOpenExplorerWhenTabDroppedOutside(
                _settings.OpenExplorerWhenTabDroppedOutside);
            _rightPanel.SetOpenExplorerWhenTabDroppedOutside(
                _settings.OpenExplorerWhenTabDroppedOutside);
            _leftPanel.SetSortFoldersWithFilesByName(
                _settings.SortFoldersWithFilesByName);
            _rightPanel.SetSortFoldersWithFilesByName(
                _settings.SortFoldersWithFilesByName);
            _leftPanel.SetDirect3DRendering(_settings.UseDirect3DRendering);
            _rightPanel.SetDirect3DRendering(_settings.UseDirect3DRendering);
            ExplorerHost.FileViewer = dialog.SelectedFileViewer;
            ExplorerHost.AllowMultipleViewerWindows = dialog.AllowMultipleViewerWindows;
            PrepareOfficeRenderer();
            _miMinimizeToTray.Checked = dialog.MinimizeToTray;
            UpdateStartWithWindowsUi();
            UpdateMinimizeToTrayUi();
            _saveSettings(_settings);

            if (dialog.SelectedTheme != ThemeManager.Current)
                ChangeTheme(dialog.SelectedTheme);
            break;
        }
    }

    private async void OnOpenInFileExplorerRequested(
        object? sender, OpenInFileExplorerRequestedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(e.Path)) return;

        ExplorerLaunchResult result;
        try
        {
            result = await ExplorerWindowLauncher.OpenAtAsync(
                e.Path, e.DropPosition, CancellationToken.None);
        }
        catch (Exception ex)
        {
            AppLog.Warn(ex, nameof(OnOpenInFileExplorerRequested),
                $"Could not open Windows File Explorer at \"{e.Path}\".");
            return;
        }

        if (result.WindowFound && sender is PanelView sourcePanel)
        {
            try
            {
                sourcePanel.CloseTabAfterExplorerOpened(e.SourceTab);
            }
            catch (Exception ex)
            {
                AppLog.Warn(ex, nameof(OnOpenInFileExplorerRequested),
                    "Windows File Explorer opened, but the source tab could not be closed.");
            }
        }

        if (!result.WindowFound)
            AppLog.Warn(null, nameof(OnOpenInFileExplorerRequested),
                "Windows File Explorer was launched, but its new window could not be found.");
        else if (!result.Placed)
            AppLog.Warn(null, nameof(OnOpenInFileExplorerRequested),
                "Windows File Explorer opened, but its new window could not be placed and focused on the drop screen.");
    }

    private bool TryUpdateHotkey(int newModifiers, int newVirtualKey)
    {
        if (newModifiers == _settings.ShowWindowModifiers
            && newVirtualKey == _settings.ShowWindowVk)
            return true;

        int previousModifiers = _registeredModifiers;
        int previousVirtualKey = _registeredVk;
        NativeMethods.UnregisterHotKey(Handle, HotkeyToggleWindow);

        if (NativeMethods.RegisterHotKey(
                Handle,
                HotkeyToggleWindow,
                newModifiers | NativeMethods.MOD_NOREPEAT,
                newVirtualKey))
        {
            _registeredModifiers = newModifiers;
            _registeredVk = newVirtualKey;
            _settings.ShowWindowModifiers = newModifiers;
            _settings.ShowWindowVk = newVirtualKey;
            return true;
        }

        if (previousModifiers != 0)
        {
            NativeMethods.RegisterHotKey(
                Handle,
                HotkeyToggleWindow,
                previousModifiers | NativeMethods.MOD_NOREPEAT,
                previousVirtualKey);
        }

        MessageBox.Show(
            this,
            $"{HotkeyDialog.Describe(newModifiers, newVirtualKey)} is already "
                + "in use by another application.",
            "Could not register hotkey",
            MessageBoxButtons.OK,
            MessageBoxIcon.Warning);
        return false;
    }

    internal static CommandBar.Cmd? GetApplicationShortcut(
        int message, IntPtr virtualKey, Keys modifiers)
    {
        const int WM_KEYDOWN = 0x0100;
        const int WM_SYSKEYDOWN = 0x0104;
        if (message is not (WM_KEYDOWN or WM_SYSKEYDOWN))
            return null;

        if (modifiers == Keys.Alt)
            return virtualKey.ToInt32() switch
            {
                (int)Keys.D1 => CommandBar.Cmd.FocusLeftPane,
                (int)Keys.D2 => CommandBar.Cmd.FocusRightPane,
                (int)Keys.C => CommandBar.Cmd.CopyToOtherPane,
                (int)Keys.M => CommandBar.Cmd.MoveToOtherPane,
                (int)Keys.Return => CommandBar.Cmd.Properties,
                _ => null,
            };

        if (message != WM_KEYDOWN) return null;

        if (virtualKey.ToInt32() == (int)Keys.F1 && modifiers == Keys.None)
            return CommandBar.Cmd.Help;

        if (virtualKey.ToInt32() == (int)Keys.F5 && modifiers == Keys.None)
            return CommandBar.Cmd.Refresh;

        if (virtualKey.ToInt32() == (int)Keys.F4 && modifiers == Keys.None)
            return CommandBar.Cmd.EditAddressBar;

        if (virtualKey.ToInt32() == (int)Keys.N
            && modifiers == (Keys.Control | Keys.Shift))
            return CommandBar.Cmd.NewFolder;

        if (virtualKey.ToInt32() == (int)Keys.C
            && modifiers == (Keys.Control | Keys.Shift))
            return CommandBar.Cmd.CopyPaths;

        if (virtualKey.ToInt32() == (int)Keys.K
            && modifiers == (Keys.Control | Keys.Shift))
            return CommandBar.Cmd.KeyboardShortcuts;

        if (virtualKey.ToInt32() == (int)Keys.P
            && modifiers == (Keys.Control | Keys.Shift))
            return CommandBar.Cmd.ViewPictures;

        if (modifiers == (Keys.Control | Keys.Shift))
        {
            return virtualKey.ToInt32() switch
            {
                (int)Keys.D1 => CommandBar.Cmd.ViewExtraLargeIcons,
                (int)Keys.D2 => CommandBar.Cmd.ViewIcons,
                (int)Keys.D3 => CommandBar.Cmd.ViewMediumIcons,
                (int)Keys.D4 => CommandBar.Cmd.ViewSmallIcons,
                (int)Keys.D5 => CommandBar.Cmd.ViewList,
                (int)Keys.D6 => CommandBar.Cmd.ViewDetails,
                (int)Keys.D7 => CommandBar.Cmd.ViewTiles,
                (int)Keys.D8 => CommandBar.Cmd.ViewContent,
                _ => null,
            };
        }

        if (modifiers != Keys.Control) return null;

        return virtualKey.ToInt32() switch
        {
            (int)Keys.B => CommandBar.Cmd.ShowNavPane,
            (int)Keys.Z => CommandBar.Cmd.Undo,
            (int)Keys.Y => CommandBar.Cmd.Redo,
            (int)Keys.F => CommandBar.Cmd.FileSearch,
            (int)Keys.W => CommandBar.Cmd.CloseTab,
            (int)Keys.S => CommandBar.Cmd.ComparePanes,
            (int)Keys.M => CommandBar.Cmd.EqualizePanes,
            (int)Keys.D => CommandBar.Cmd.SelectNone,
            (int)Keys.I => CommandBar.Cmd.InvertSelection,
            0x4E => CommandBar.Cmd.NewTab,        // N
            0x54 => CommandBar.Cmd.NewTab,        // T
            0x4F => CommandBar.Cmd.FolderOptions, // O
            0x4C => CommandBar.Cmd.ViewLog,       // L
            0x50 => CommandBar.Cmd.TogglePreviewPane, // P
            0x51 => CommandBar.Cmd.Exit,          // Q
            (int)Keys.Oemcomma => CommandBar.Cmd.Settings,
            _    => null,
        };
    }

    internal static bool ShouldShowMainWindowForGlobalHotkey(bool isInSystemTray) =>
        isInSystemTray;

    private static bool IsQuickLookAvailable()
    {
        bool running = false;
        foreach (Process process in Process.GetProcessesByName("QuickLook"))
        {
            using (process) running = true;
        }
        return running || new QuickLookInstallation().IsInstalled();
    }

    private void ApplyLayout()
    {
        Rectangle previousLeftBounds = _leftPanel.Bounds;
        Rectangle previousRightBounds = _rightPanel.Bounds;
        Rectangle previousSplitterBounds = _splitterBar.Bounds;
        int tw = _layoutPanel.Width;
        int th = _layoutPanel.Height;
        int bw = SplitterBar.BarWidth;

        // Minimizing a WinForms window can briefly resize docked controls to
        // zero (or another unusably small width).  Do not let that transient
        // size clamp and overwrite the divider position we need on restore.
        if (!_leftCollapsed && !_rightCollapsed
            && !CanLayoutExpandedPanels(tw))
            return;

        _splitterBar.LeftCollapsed  = _leftCollapsed;
        _splitterBar.RightCollapsed = _rightCollapsed;

        if (_leftCollapsed)
        {
            _leftPanel.Visible  = false;
            _splitterBar.Bounds = new Rectangle(0, 0, bw, th);
            _rightPanel.Visible = true;
            _rightPanel.Bounds  = new Rectangle(bw, 0, Math.Max(0, tw - bw), th);
        }
        else if (_rightCollapsed)
        {
            int sl = Math.Max(0, tw - bw);
            _leftPanel.Visible  = true;
            _leftPanel.Bounds   = new Rectangle(0, 0, sl, th);
            _splitterBar.Bounds = new Rectangle(sl, 0, bw, th);
            _rightPanel.Visible = false;
        }
        else
        {
            if (_splitterInitialized)
                _splitterLeft = SplitterLeftFromRatio(_splitterRatio, tw);
            _splitterLeft = ConstrainSplitterLeft(_splitterLeft, tw);

            _leftPanel.Visible  = true;
            _leftPanel.Bounds   = new Rectangle(0, 0, _splitterLeft, th);
            _splitterBar.Bounds = new Rectangle(_splitterLeft, 0, bw, th);
            _rightPanel.Visible = true;
            _rightPanel.Bounds  = new Rectangle(_splitterLeft + bw, 0,
                                                 Math.Max(0, tw - _splitterLeft - bw), th);
        }

        _leftPanel.SetFitColumnContents(_rightCollapsed);
        _rightPanel.SetFitColumnContents(_leftCollapsed);
        _splitterBar.Invalidate();
        if (Visible && _layoutPanel.IsHandleCreated
            && (previousLeftBounds != _leftPanel.Bounds
                || previousRightBounds != _rightPanel.Bounds
                || previousSplitterBounds != _splitterBar.Bounds))
        {
            // Finish the exposed background, borders and headers before the next
            // input. Leave content painting queued: forcing the entire hierarchy
            // here renders both file lists (and waits on their swap chains) for
            // every intermediate mouse position.
            // Resized controls already invalidate their own content. Walking
            // every native child here also dirties obscured Shell file views
            // and competes with the current frame on the browser STAs.
            NativeMethods.RedrawWindow(_layoutPanel.Handle, IntPtr.Zero, IntPtr.Zero,
                NativeMethods.RDW_INVALIDATE | NativeMethods.RDW_ERASE
                | NativeMethods.RDW_NOCHILDREN | NativeMethods.RDW_UPDATENOW);
            _leftPanel.RedrawLayoutChrome();
            _rightPanel.RedrawLayoutChrome();
            NativeMethods.RedrawWindow(_splitterBar.Handle, IntPtr.Zero, IntPtr.Zero,
                NativeMethods.RDW_INVALIDATE | NativeMethods.RDW_NOCHILDREN
                | NativeMethods.RDW_UPDATENOW);
        }
    }

    internal static int ConstrainSplitterLeft(int splitterLeft, int layoutWidth)
    {
        int usableWidth = Math.Max(0, layoutWidth - SplitterBar.BarWidth);
        int minimumPanelWidth = Math.Min(MinimumPanelWidth, usableWidth / 2);
        return Math.Clamp(splitterLeft, minimumPanelWidth, usableWidth - minimumPanelWidth);
    }

    internal static bool CanLayoutExpandedPanels(int layoutWidth) =>
        layoutWidth >= MinimumWindowWidth;

    internal static double CalculateSplitterRatio(int splitterLeft, int layoutWidth)
    {
        int usableWidth = layoutWidth - SplitterBar.BarWidth;
        if (usableWidth <= 0) return 0.5;
        return Math.Clamp((double)splitterLeft / usableWidth, 0, 1);
    }

    internal static int SplitterLeftFromRatio(double ratio, int layoutWidth)
    {
        int usableWidth = Math.Max(0, layoutWidth - SplitterBar.BarWidth);
        int splitterLeft = (int)Math.Round(usableWidth * Math.Clamp(ratio, 0, 1));
        return ConstrainSplitterLeft(splitterLeft, layoutWidth);
    }

    private void OnNavigationPanesToggleRequested(object? sender, EventArgs e)
    {
        if (!Visible || !Enabled) return;
        SetNavigationPaneVisible(!_navigationTree.Visible);
    }

    private void SetNavigationPaneVisible(bool visible)
    {
        _navigationTree.Visible = visible;
        _leftPanel.NavigationPaneShown = visible;
        _rightPanel.NavigationPaneShown = visible;
        if (visible) ShowActiveFolderInNavigationPane();
        if (_settings.SharedNavigationPaneVisible == visible) return;
        _settings.SharedNavigationPaneVisible = visible;
        _saveSettings(_settings);
    }

    private PanelView NavigationTargetPanel => _focusedPanel ?? (_leftCollapsed ? _rightPanel : _leftPanel);

    private void ShowActiveFolderInNavigationPane()
    {
        if (NavigationTargetPanel.ActiveHost is null) return;
        _navigationTree.ShowFolder(NavigationTargetPanel.CurrentPath());
    }

    private void OnNavigationTreeFolderInvoked(object? sender, string path)
    {
        if (!Visible || !Enabled) return;
        NavigationTargetPanel.NavigateFromNavigationPane(path);
    }

    private void OnPanelActiveFolderChanged(object? sender, string path)
    {
        if (ReferenceEquals(sender, NavigationTargetPanel)) _navigationTree.ShowFolder(path);
    }

    private void SaveNavigationPaneWidth()
    {
        if (_settings.SharedNavigationPaneWidth == _navigationTree.LogicalWidth) return;
        _settings.SharedNavigationPaneWidth = _navigationTree.LogicalWidth;
        _saveSettings(_settings);
    }

    private void OnEqualizePanesRequested(object? sender, EventArgs e)
    {
        if (!Visible || !Enabled) return;
        _leftCollapsed = false;
        _rightCollapsed = false;
        // Preserve an exact half ratio for later resizing and saved settings.
        _splitterRatio = 0.5;
        _splitterLeft = SplitterLeftFromRatio(_splitterRatio, _layoutPanel.Width);
        ApplyLayout();
    }

    private void ToggleCollapseLeft()
    {
        if (_leftCollapsed)
        {
            _leftCollapsed = false;
            _splitterLeft = SplitterLeftFromRatio(_splitterRatio, _layoutPanel.Width);
        }
        else if (!_rightCollapsed)
        {
            _leftCollapsed     = true;
        }
        ApplyLayout();
    }

    private void ToggleCollapseRight()
    {
        if (_rightCollapsed)
        {
            _rightCollapsed = false;
            _splitterLeft = SplitterLeftFromRatio(_splitterRatio, _layoutPanel.Width);
        }
        else if (!_leftCollapsed)
        {
            _rightCollapsed    = true;
        }
        ApplyLayout();
    }

    private void OnSplitterDragMoved(object? sender, int newLeft)
    {
        if (_leftCollapsed || _rightCollapsed) return;
        _splitterLeft = ConstrainSplitterLeft(newLeft, _layoutPanel.Width);
        _splitterRatio = CalculateSplitterRatio(_splitterLeft, _layoutPanel.Width);
        ApplyLayout();
    }

    private void OnLogMessage(LogEntry entry)
    {
        if (InvokeRequired)
        {
            try { BeginInvoke(() => OnLogMessage(entry)); }
            catch (InvalidOperationException) { }
            return;
        }

        if (!ShouldReplaceStatus(_currentStatusEntry?.Severity, entry.Severity))
            return;

        _currentStatusEntry = entry;
        _statusClearTimer.Stop();
        ShowStatus(entry);

        if (entry.Severity == LogSeverity.Warn)
            _statusClearTimer.Start();
    }

    internal static bool ShouldReplaceStatus(
        LogSeverity? currentSeverity, LogSeverity incomingSeverity) =>
        currentSeverity != LogSeverity.Error || incomingSeverity == LogSeverity.Error;

    private void ShowStatus(LogEntry entry)
    {
        _statusIcon.Text      = entry.Severity == LogSeverity.Error ? "✕" : "⚠";
        _statusIcon.ForeColor = entry.Severity == LogSeverity.Error ? ThemeManager.Error : ThemeManager.Warning;
        _statusMessage.Text      = entry.ShortMessage;
        _statusMessage.ForeColor = ThemeManager.Text;
        _statusMessage.IsLink    = true;
        _statusDismiss.Visible   = true;
    }

    private void OnQuickLookToggled(object? sender, EventArgs e)
    {
        _settings.QuickLookEnabled = ExplorerHost.QuickLookEnabled;
        _settings.FileViewer = ExplorerHost.FileViewer.ToString();
        _saveSettings(_settings);
    }

    private void SaveDetailsColumnOrder(bool isLeftPane)
    {
        IReadOnlyList<string> order = isLeftPane
            ? _leftPanel.DetailsColumnOrder : _rightPanel.DetailsColumnOrder;
        List<string>? saved = isLeftPane
            ? _settings.LeftDetailsColumnOrder : _settings.RightDetailsColumnOrder;
        if (saved is not null && saved.SequenceEqual(order, StringComparer.Ordinal))
            return;
        if (isLeftPane)
            _settings.LeftDetailsColumnOrder = [.. order];
        else
            _settings.RightDetailsColumnOrder = [.. order];
        _saveSettings(_settings);
    }

    private void SavePreviewPaneWidth(bool isLeftPane, int width)
    {
        if (isLeftPane)
        {
            if (_settings.LeftPreviewPaneWidth == width) return;
            _settings.LeftPreviewPaneWidth = width;
        }
        else
        {
            if (_settings.RightPreviewPaneWidth == width) return;
            _settings.RightPreviewPaneWidth = width;
        }

        _saveSettings(_settings);
    }

    private async void OnStartWithWindowsToggled(object? sender, EventArgs e)
    {
        bool enabled = !_settings.StartWithWindows;
        (bool success, Exception? error) =
            await StartupManager.TrySetEnabledAsync(enabled);
        if (!success)
        {
            AppLog.Warn(error!, nameof(OnStartWithWindowsToggled),
                $"Could not {(enabled ? "enable" : "disable")} start with Windows.");
            return;
        }

        _settings.StartWithWindows = enabled;
        if (!enabled) _settings.ShowStartupNotification = false;
        _saveSettings(_settings);
        UpdateStartWithWindowsUi();
    }

    private void MainForm_Disposed(object? sender, EventArgs e) => _archiveNotifier?.Dispose();

    private void OnMinimizeToTrayToggled(object? sender, EventArgs e) =>
        _miMinimizeToTray.Checked = !_settings.MinimizeToTray;

    private async Task SynchronizeStartupRegistrationAsync()
    {
        (bool success, Exception? error) =
            await StartupManager.TrySetEnabledAsync(_settings.StartWithWindows);
        if (!success)
        {
            AppLog.Warn(error!, nameof(SynchronizeStartupRegistrationAsync),
                "Could not synchronize the start-with-Windows preference.");
        }
    }

    private void UpdateStartWithWindowsUi()
    {
        _leftPanel.SetStartWithWindowsChecked(_settings.StartWithWindows);
        _rightPanel.SetStartWithWindowsChecked(_settings.StartWithWindows);
    }

    private void UpdateMinimizeToTrayUi()
    {
        _leftPanel.SetMinimizeToTrayChecked(_settings.MinimizeToTray);
        _rightPanel.SetMinimizeToTrayChecked(_settings.MinimizeToTray);
    }

    private void ClearStatus()
    {
        _statusClearTimer.Stop();
        _currentStatusEntry = null;
        _statusIcon.Text         = "✓";
        _statusIcon.ForeColor    = ThemeManager.MutedText;
        _statusMessage.Text      = "Ready";
        _statusMessage.ForeColor = ThemeManager.MutedText;
        _statusMessage.IsLink    = false;
        _statusDismiss.Visible   = false;
    }

    private void RestoreWindowState()
    {
        StartPosition = FormStartPosition.Manual;

        Rectangle? savedBounds = _settings.WindowWidth > 0 && _settings.WindowHeight > 0
            ? new Rectangle(_settings.WindowX, _settings.WindowY,
                _settings.WindowWidth, _settings.WindowHeight)
            : null;
        // Screen.FromRectangle handles negative desktop coordinates and picks
        // the nearest available monitor when the saved one is disconnected.
        Rectangle workingArea = savedBounds is { } bounds
            ? Screen.FromRectangle(bounds).WorkingArea
            : Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 800);

        Bounds = MainWindowPlacement.FitToWorkingArea(savedBounds, workingArea, MinimumSize);
        WindowState = _settings.WindowState == "Maximized"
                          ? FormWindowState.Maximized
                          : FormWindowState.Normal;
    }
}
