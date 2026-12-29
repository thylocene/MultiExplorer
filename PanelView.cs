using System;
using System.ComponentModel;
using System.Collections.Specialized;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MultiExplorer;

internal enum PaneDividerEdge
{
    Left,
    Right,
}

internal sealed class OpenInFileExplorerRequestedEventArgs(
    ExplorerHost sourceTab, string path, Point dropPosition) : EventArgs
{
    internal ExplorerHost SourceTab { get; } = sourceTab;
    internal string Path { get; } = path;
    internal Point DropPosition { get; } = dropPosition;
}

internal sealed record OppositePaneTransferRequest(
    FileOperationKind Kind, IReadOnlyList<string> Paths);

/// <summary>
/// One panel of the dual-pane window.  Contains a tab bar, path bar, command bar,
/// and one ExplorerHost per open tab.  Only the active tab's host is visible.
/// Optional Details Pane (bottom) and Preview Pane (right) are toggled from the View menu.
/// </summary>
public sealed partial class PanelView : UserControl
{
    internal const string HelpFileName = "MultiExplorer.Help.html";
    private const string HelpResourceName = "MultiExplorer.EmbeddedHelp.html";
        internal const int MinimumPictureSize = 96;
        internal const int MaximumPictureSize = 512;
    internal const uint QuickAccessMenuCommandId = 0xE101;
    internal const uint CreateShortcutMenuCommandId = 0xE102;
    internal const uint CopyToOtherPaneMenuCommandId = 0xE103;
    internal const uint MoveToOtherPaneMenuCommandId = 0xE104;

    private static readonly SemaphoreSlim HelpFileGate = new(1, 1);
    private readonly FilePreviewController _filePreviewController;
    private readonly ViewerShutdownCoordinator? _viewerShutdown;
    private FilePreviewController? _helpViewerController;

    private enum ViewMenuGlyph
    {
        ExtraLargeIcons,
        LargeIcons,
        MediumIcons,
        SmallIcons,
        List,
        Details,
        Tiles,
        Content,
    }

    // The shell paints active and inactive selections in similar blue shades.
    // Use the shared divider edge as a focused-pane indicator instead of a full frame.
    private const int FocusBorderThickness = 2;
    internal const int PreviewSplitterWidth = PreviewSplitterBar.BarWidth;
    private const int MinimumPreviewPaneWidth = 160;
    private const int MinimumFileViewWidth = 240;
    internal const string QuickLookProjectUrl = "https://github.com/ql-win/quicklook";
    internal const string QuickLookAcknowledgementText =
        "QuickLook is a separate third-party application that provides an " +
        "instant-preview experience to Windows. The built-in viewer bundles its " +
        "GPL-3.0-or-later engine and plug-ins in a separate renderer process. " +
        "Licence and matching source are included in BuiltInViewer. See " + QuickLookProjectUrl;

    private readonly TabBar     _tabBar;
    private readonly PathBar    _pathBar;
    private readonly CommandBar _commandBar;
    private readonly Panel      _content;
    private readonly StatusStrip _itemCountBar;
    private readonly ToolStripStatusLabel _itemCountLabel;
    private readonly ToolStripStatusLabel _selectedSizeLabel;

    // Content sub-layout: panes + host container (DockStyle.Fill fills remaining space)
    private readonly Panel        _hostContainer;
    private readonly ExplorerCommandBand _explorerCommandBand;
    private ExplorerHost? _explorerCommandBandHost;
    private int _explorerCommandBandHeight;
    private int _explorerCommandBandDpi = 96;
    private readonly DetailsPanel _detailsPanel;
    private readonly Panel        _previewRegion;
    private readonly PreviewPane  _previewPanel;
    private readonly PreviewSplitterBar _previewSplitter;
    private int _preferredPreviewPaneWidth = AppSettings.DefaultPreviewPaneWidth;
    private int _previewDragStartWidth;
    private readonly ManagedDetailsListView _managedDetailsListView;
    private readonly System.Windows.Forms.Timer _pictureHoverTimer;
    private readonly PictureNameOverlay _pictureNameOverlay;
    private CancellationTokenSource? _pictureHoverLookupCancellation;
    private int _pictureSize = MinimumPictureSize;
    private bool _pictureMode;
    private readonly Panel _networkUnavailableOverlay;
    private readonly Label _networkUnavailableMessage;
    private ExplorerHost? _networkRetryHost;
    private readonly System.Windows.Forms.Timer _managedDetailsRefreshTimer;
    private bool _managedDetailsOverlaySuppressed;
    private bool _fitColumnContents;
    private string _managedDetailsPath = string.Empty;
    private ExplorerHost? _managedSelectionOwner;
    private Rectangle _lastManagedFileViewBounds;
    private ExplorerHost? _lastManagedFileViewHost;
    private Size _lastManagedHostSize;
    private bool _lastManagedNavigationVisible;
    private IReadOnlyList<ManagedDetailsListView.ColumnDefinition>
        _localManagedColumns = [];
    private IReadOnlyList<string> _localManagedColumnOrder = [];
    private bool _applyingDetailsColumnOrder;
    private bool _usingNetworkManagedColumns;
    private int _networkManagedColumnsGeneration;
    private ExplorerHost? _networkManagedHost;
    private string? _networkManagedPath;
    private bool _initialBrowserNavigationReady;
    private bool _initialBrowserReadyRaised;
    private bool _initialBrowserLaunchDeferred;
    private bool _initialFileListPresented;
    private readonly Panel _initialLoadingOverlay;
    private readonly Label _initialLoadingMessage;
    private readonly ProgressBar _initialLoadingProgress;
    private string? _pendingInitialNavigation;
    internal bool IsInitialLoading { get; private set; }
    internal string InitialLoadingStatus => ActiveHost is { } host
        ? $"path='{host.GetCurrentPathForPolling()}'; "
            + $"browserDeferred={_initialBrowserLaunchDeferred}; "
            + $"navigationReady={_initialBrowserNavigationReady}; "
            + $"contentReady={_initialBrowserReadyRaised}; "
            + $"managedDetailsCompleted={_managedDetailsListView.HasCompletedLoad(host.GetCurrentPathForPolling())}; "
            + $"network={host.NetworkStatus}"
        : "no active host";
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal ExplorerContentLayout StartupContentLayout { get; set; } = new();

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool ShowApplicationMenu
    {
        get => _commandBar.ShowApplicationMenu;
        set => _commandBar.ShowApplicationMenu = value;
    }

    /// <summary>Raised when the user clicks the Mirror button; payload is the current folder path.</summary>
    public event EventHandler<string>? MirrorToOtherRequested;

    /// <summary>Raised when the user asks to compare the active left and right tabs.</summary>
    internal event EventHandler? ComparePanesRequested;

    /// <summary>Raised for a single file or folder chosen from its context menu.</summary>
    internal event EventHandler<string>? CreateShortcutRequested;

    internal event EventHandler<OppositePaneTransferRequest>?
        TransferToOtherPaneRequested;

    /// <summary>Raised when the user toggles the QuickLook integration on or off.</summary>
    public event EventHandler? QuickLookToggled;

    /// <summary>Raised after the user finishes resizing this explorer's preview pane.</summary>
    internal event EventHandler<int>? PreviewPaneWidthChanged;

    /// <summary>Raised when the preferred local Details column order changes.</summary>
    internal event EventHandler? DetailsColumnOrderChanged;

    /// <summary>Raised when the user chooses Exit from the command bar (or Ctrl+Q).</summary>
    public event EventHandler? ExitRequested;

    /// <summary>Raised when the user chooses "Set window hotkey…" from the command bar.</summary>
    public event EventHandler? SetHotkeyRequested;

    /// <summary>Raised when the user opens the unified Settings form.</summary>
    public event EventHandler? SettingsRequested;
    public event EventHandler? FileSearchRequested;
    internal event EventHandler? KeyboardShortcutsRequested;
    internal event EventHandler<ShellHistoryAction>? HistoryRequested;
    private ShellHistoryState _historyState = ShellHistoryState.Unavailable;

    /// <summary>Raised when a Recycle Bin command is chosen from the address bar.</summary>
    internal event EventHandler<RecycleBinAction>? RecycleBinActionRequested;

    internal void SetHistoryState(ShellHistoryState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        _historyState = state;
        _commandBar.SetHistoryText(state);
        _explorerCommandBand.SetHistoryText(state);
        RefreshCommandAvailability();
    }

    /// <summary>Raised when the user asks to toggle launch at Windows sign-in.</summary>
    public event EventHandler? StartWithWindowsToggled;

    /// <summary>Raised when the user toggles minimize-on-close behavior.</summary>
    public event EventHandler? MinimizeToTrayToggled;

    /// <summary>Raised when either panel's Appearance menu selects a theme.</summary>
    public event EventHandler<ApplicationTheme>? ThemeSelected;

    /// <summary>Raised when the initially active tab has completed its first navigation.</summary>
    internal event EventHandler? InitialBrowserReady;

    /// <summary>
    /// Raised once the initial native browser has completed navigation. Tree
    /// restoration and the managed Details list may still be preparing.
    /// </summary>
    internal event EventHandler? InitialNavigationReady;
    internal event EventHandler? InitialNativeNavigationCompleted;
    internal event EventHandler? InitialFileListPresented;

    // ── Filter bar ────────────────────────────────────────────────────────────
    private readonly FilterListView _filterListView;
    private readonly DragDropFeedbackWindow _filterDragFeedbackWindow = new();
    private readonly ImageList _filterIcons = new() { ColorDepth = ColorDepth.Depth32Bit };
    private readonly Dictionary<string, int> _filterIconIndexes =
        new(StringComparer.OrdinalIgnoreCase);
    private TextBox? _filterRenameEditor;
    private int _hoveredFilterItemIndex = -1;
    private IReadOnlyList<FilterItemData> _filterItems = [];
    private int _filterSortColumn;
    private bool _filterSortAscending = true;
    private bool _sortFoldersWithFilesByName;
    private IReadOnlyList<ManagedDetailsListView.ColumnDefinition> _filterColumns = [];
    private bool _filterUsesNativeColumns;
    private bool _nativeFilterColumnsLoaded;
    private IReadOnlyList<string> _nativeFilterColumnOrder = [];
    private bool _synchronizingFilterColumnOrder;
    private int _pendingFilterColumnOrderGeneration = -1;
    private int _filterColumnOrderGeneration;
    private readonly VirtualListItemCache _filterVirtualItemCache = new();
    private string _filterText = "";
    private readonly System.Windows.Forms.Timer _filterDebounce;
    private CancellationTokenSource? _filterCancellation;
    private CancellationTokenSource? _folderDropCancellation = new();

    private readonly List<ExplorerHost> _hosts = new();
    private readonly Dictionary<ExplorerHost, DirectoryItemCount> _itemCounts = new();
    private readonly SemaphoreSlim _selectedSizeGate = new(1, 1);
    private CancellationTokenSource? _selectedSizeCancellation;
    private ExplorerHost? _selectedSizeHost;
    private string[] _selectedSizePaths = [];
    private int _selectedSizeGeneration;
    private bool _selectedSizeNetworkDisabled;
    private bool _selectionUiRefreshPending;
    private ExplorerHost? _selectionPathsHost;
    private ListView? _selectionPathsView;
    private string[]? _selectionPaths;
    private int    _active         = -1;
    private string _lastActivePath = "";
    
    // Tab bar caching to eliminate allocations during polling (Issue #1)
    private readonly List<string> _tabPathsBuffer = new();
    private readonly List<string> _tabLabelsBuffer = new();
    private List<string>? _lastSetTabPaths;
    private List<string>? _lastSetTabLabels;
    private readonly IFileRenameService _fileRenameService;
    private readonly CancellationTokenSource _renameLifetime = new();
    private (string FolderPath, string ItemPath)? _pendingParentNavigationSelection;
    private bool _hasFocusIndicator;
    private PaneDividerEdge _focusBorderEdge = PaneDividerEdge.Right;

    /// <summary>Raised when input enters this explorer instance.</summary>
    internal event EventHandler? FocusReceived;
    internal event EventHandler<bool>? PaneFocusRequested;
    internal event EventHandler? EqualizePanesRequested;
    internal event EventHandler? NavigationPanesToggleRequested;
    internal event EventHandler<OpenInFileExplorerRequestedEventArgs>?
        OpenInFileExplorerRequested;

    /// <summary>
    /// Raised when browser or managed-list activity should temporarily accelerate
    /// the fallback refresh watchdog.
    /// </summary>
    internal event EventHandler? RefreshActivityObserved;

    public PanelView() : this(null) { }

    internal PanelView(ArchiveCreationPreferences? archivePreferences, IArchiveCreationService? archiveCreationService = null,
        IFileRenameService? renameService = null, FilePreviewController? filePreviewController = null,
        IOfficeDocumentRenderer? officeRenderer = null, ViewerShutdownCoordinator? viewerShutdown = null,
        IBuiltInFileViewer? helpViewer = null, ArchiveOperationManager? archiveOperations = null)
    {
        _filePreviewController = filePreviewController ?? new FilePreviewController(officeRenderer: officeRenderer,
            viewerShutdown: viewerShutdown, allowMultipleViewerWindows: () => ExplorerHost.AllowMultipleViewerWindows);
        _viewerShutdown = viewerShutdown;
        _helpViewerController = helpViewer is null ? null
            : new FilePreviewController(builtInViewer: helpViewer, viewerShutdown: viewerShutdown);
        _fileRenameService = renameService ?? new FileRenameService(new RenameDialogInteraction(this),
            static (_, _, _) => Task.FromResult(false));
        _archivePreferences = archivePreferences;
        _archiveCreationService = archiveCreationService ?? new ArchiveCreationService();
        _archiveOperations = archiveOperations;
        TabStop = true;
        Padding = GetFocusBorderPadding();
        _tabBar     = new TabBar     { Dock = DockStyle.Top, TabIndex = 0 };
        _tabBar.SizeChanged += (_, _) => Invalidate();
        _pathBar    = new PathBar    { Dock = DockStyle.Top, TabIndex = 1 };
        _commandBar = new CommandBar { Dock = DockStyle.Top, TabIndex = 2 };
        _commandBar.PictureSizeChanged += (_, size) => SetPictureSize(size);
        SmoothWheelMessageFilter.PictureSizeWheelRequested += OnPictureSizeWheelRequested;
        _content    = new Panel      { Dock = DockStyle.None, BackColor = ThemeManager.Window, TabIndex = 3 };
        _pictureNameOverlay = new PictureNameOverlay();
        _pictureHoverTimer = new System.Windows.Forms.Timer { Interval = 80 };
        _pictureHoverTimer.Tick += OnPictureHoverTimerTick;
        _itemCountLabel = new ToolStripStatusLabel("Counting…")
        {
            Spring = true,
            TextAlign = ContentAlignment.MiddleLeft,
        };
        _selectedSizeLabel = new ToolStripStatusLabel("Selected: 0 files (0 B)")
        {
            Alignment = ToolStripItemAlignment.Right,
            TextAlign = ContentAlignment.MiddleRight,
            ToolTipText = "Total size of the selected files and folder contents",
        };
        _itemCountBar = new StatusStrip
        {
            Dock = DockStyle.Bottom,
            SizingGrip = false,
        };
        _itemCountBar.Items.AddRange([_itemCountLabel, _selectedSizeLabel]);

        // WinForms places the LAST-added DockStyle.Top control at the TOP of the
        // visual stack.  Desired order: TabBar → PathBar → CommandBar → Content.
        Controls.Add(_commandBar);  // added first → docked bottommost
        Controls.Add(_pathBar);
        Controls.Add(_tabBar);      // added last  → docked topmost
        Controls.Add(_content);     // DockStyle.None — positioned by PositionContent()
        // This is a sibling of the entire content region. Native Explorer and
        // managed file-list overlays inside that region cannot cover it.
        _initialLoadingOverlay = new Panel
        {
            Name = "initialLoadingOverlay",
            Visible = false,
            BackColor = ThemeManager.Window,
        };
        _initialLoadingMessage = new Label
        {
            Name = "initialLoadingMessage",
            Dock = DockStyle.Fill,
            Text = "Loading files and folders…",
            TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = ThemeManager.MutedText,
        };
        _initialLoadingProgress = new ThemedProgressBar
        {
            Dock = DockStyle.Bottom,
            Height = 4,
            Style = ProgressBarStyle.Marquee,
            MarqueeAnimationSpeed = 28,
        };
        _initialLoadingOverlay.Controls.Add(_initialLoadingMessage);
        _initialLoadingOverlay.Controls.Add(_initialLoadingProgress);
        Controls.Add(_initialLoadingOverlay);

        // Coalesce fast typing while keeping the first results responsive.
        _filterDebounce = new System.Windows.Forms.Timer { Interval = 80 };
        _filterDebounce.Tick += OnFilterDebounce;

        // ── Filter overlay ListView (inside _hostContainer) ───────────────────
        // Shown on top of ExplorerHost when a filter is active. Rows are served
        // virtually from the shared directory snapshot, so a broad match does not
        // allocate a managed ListViewItem for every file before the first paint.
        _filterListView = new FilterListView(index =>
            index == _filterSortColumn ? _filterSortAscending : null)
        {
            TabIndex      = 3,
            AccessibleName = "Filtered files",
            View          = View.Details,
            VirtualMode   = true,
            FullRowSelect = true,
            HideSelection = false,
            Sorting       = SortOrder.None,
            AllowColumnReorder = true,
            AllowDrop     = true,
            Visible       = false,
            BorderStyle   = BorderStyle.None,
            SmallImageList = _filterIcons,
        };
        UpdateFilterIconSize();
        _filterListView.DoubleClick += OnFilterListDoubleClick;
        _filterListView.KeyPress    += OnFilterListKeyPress;
        _filterListView.KeyDown     += OnFilterListKeyDown;
        _filterListView.MouseDown   += OnFilterListMouseDown;
        _filterListView.Enter += (_, _) =>
        {
            UseFileListCommandSelection();
            FocusReceived?.Invoke(this, EventArgs.Empty);
        };
        _filterListView.MouseMove   += OnFilterListMouseMove;
        _filterListView.MouseLeave  += OnFilterListMouseLeave;
        _filterListView.ItemDrag += OnFilterItemDrag;
        _filterListView.DragEnter += OnFilterDragEnter;
        _filterListView.DragOver += OnFilterDragOver;
        _filterListView.DragLeave += OnFilterDragLeave;
        _filterListView.DragDrop += OnFilterDragDrop;
        _filterListView.ItemSelectionChanged += OnFilterListItemSelectionChanged;
        _filterListView.RetrieveVirtualItem += OnRetrieveFilterItem;
        _filterListView.DrawColumnHeader += OnFilterListDrawColumnHeader;
        _filterListView.ColumnClick += OnFilterListColumnClick;
        _filterListView.DrawItem         += OnFilterListDrawItem;
        _filterListView.DrawSubItem      += OnFilterListDrawSubItem;
        _filterListView.ColumnWidthChanged += (_, _) => CancelFilterRename();
        _filterListView.ColumnReordered += OnFilterColumnReordered;
        _filterListView.DragFeedback.OrderCommitted += (_, _) => PublishFilterColumnOrder();
        _filterListView.MouseWheel += (_, _) => CancelFilterRename();

        _managedDetailsListView = new ManagedDetailsListView
        {
            Visible = false, TabIndex = 2, AccessibleName = "Files",
        };
        _managedDetailsListView.SetSortState("DateModified", ascending: false);
        _localManagedColumns = _managedDetailsListView.VisibleColumnDefinitions;
        _localManagedColumnOrder = _managedDetailsListView.ColumnDisplayOrder.ToArray();
        _managedDetailsListView.ItemActivatedPath += OnManagedDetailsItemActivated;
        _managedDetailsListView.ContextMenuRequested += OnManagedDetailsContextMenuRequested;
        _managedDetailsListView.BackgroundContextMenuRequested +=
            OnManagedDetailsBackgroundContextMenuRequested;
        _managedDetailsListView.RenameRequested += OnManagedDetailsRenameRequested;
        _managedDetailsListView.QuickLookRequested += OnFilePreviewRequested;
        _managedDetailsListView.FilterCharInput += OnFilterCharInput;
        _managedDetailsListView.CommandRequested += (_, command) =>
        {
            UseFileListCommandSelection();
            ExecuteCommand(command);
        };
        _managedDetailsListView.Enter += (_, _) =>
        {
            UseFileListCommandSelection();
            FocusReceived?.Invoke(this, EventArgs.Empty);
        };
        _managedDetailsListView.MouseDown += (_, _) =>
        {
            UseFileListCommandSelection();
            FocusReceived?.Invoke(this, EventArgs.Empty);
        };
        _managedDetailsListView.KeyDown += (_, _) => UseFileListCommandSelection();
        _managedDetailsListView.ItemSelectionChanged += OnManagedDetailsItemSelectionChanged;
        _managedDetailsListView.DirectoryLoadCompleted +=
            OnManagedDetailsDirectoryLoadCompleted;
        _managedDetailsListView.VisibleColumnsChanged +=
            OnManagedDetailsVisibleColumnsChanged;
        _managedDetailsListView.ColumnOrderChanged += OnManagedDetailsColumnOrderChanged;
        _managedDetailsListView.ColumnWidthChanged += (_, _) =>
            SyncFilterColumnWidths();
        InitializeComponent();
        SyncFilterColumns();
        _managedDetailsRefreshTimer = new System.Windows.Forms.Timer { Interval = 350 };
        // OPTIMIZATION #5: Adaptive details pane refresh rate
        int _detailsRefreshInterval = 350;
        string? _lastDetailsSelection = null;
        int _unchangedRefreshCount = 0;
        
        _managedDetailsRefreshTimer.Tick += (_, _) =>
        {
            _managedDetailsRefreshTimer.Stop();
            
            // Check if selection changed
            // SelectedItems is unavailable when large folders use virtual rows.
            string? currentSelection = _managedDetailsListView.SelectedPath;
            
            if (currentSelection == _lastDetailsSelection)
            {
                // Selection unchanged: gradually increase interval (slow when idle)
                _unchangedRefreshCount++;
                if (_unchangedRefreshCount > 3)
                {
                    _detailsRefreshInterval = Math.Min(_detailsRefreshInterval + 50, 1000);
                }
            }
            else
            {
                // Selection changed: immediately go back to fast
                _lastDetailsSelection = currentSelection;
                _unchangedRefreshCount = 0;
                _detailsRefreshInterval = 350;  // Fast when active
            }
            
            _managedDetailsRefreshTimer.Interval = _detailsRefreshInterval;
            RefreshManagedDetailsView(force: true);
        };

        // Inner _content layout. WinForms processes docking in reverse control
        // order, so the fill control must be added first. This keeps the host
        // beside the preview pane instead of allowing the preview to cover it.
        // Item count and details dock below, the filter above, with the preview
        // to the right and the host filling the remaining content.
        // FilterBar lives in _content, not in _hostContainer, so ExplorerBrowser native HWNDs
        // inside _hostContainer can never paint over it regardless of z-order.
        _detailsPanel = new DetailsPanel { Dock = DockStyle.Bottom, Visible = false };
        _previewPanel = new PreviewPane { Visible = true };
        _previewSplitter = new PreviewSplitterBar();
        _previewRegion = new Panel
        {
            TabIndex = 2,
            Dock = DockStyle.Right,
            Visible = false,
            TabStop = false,
            BackColor = ThemeManager.Surface,
        };
        _previewPanel.Controls.Add(_previewSplitter);
        _previewRegion.Controls.Add(_previewPanel);
        _previewRegion.Resize += (_, _) => LayoutPreviewRegion();
        _previewSplitter.DragStarted += OnPreviewResizeStarted;
        _previewSplitter.DragMoved += OnPreviewResizeMoved;
        _previewSplitter.DragCompleted += OnPreviewResizeCompleted;
        _hostContainer = new Panel        { Dock = DockStyle.Fill, BackColor = ThemeManager.Window, TabIndex = 0 };
        _networkUnavailableOverlay = new Panel
        {
            Name = "networkUnavailableOverlay",
            Dock = DockStyle.Fill,
            Visible = false,
            TabStop = true,
            BackColor = ThemeManager.Window,
        };
        _networkUnavailableMessage = new Label
        {
            Name = "networkUnavailableMessage",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            AutoEllipsis = true,
            Padding = new Padding(16),
            ForeColor = ThemeManager.Text,
        };
        _networkUnavailableOverlay.Controls.Add(_networkUnavailableMessage);
        _networkUnavailableOverlay.Click += (_, _) => _networkUnavailableOverlay.Focus();
        _networkUnavailableMessage.Click += (_, _) => _networkUnavailableOverlay.Focus();
        _networkUnavailableOverlay.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.F5 || e.Modifiers != Keys.None) return;
            if (ActiveHost is { } host
                && !WslCopyPolicy.IsWslDestination(host.GetCurrentPath()))
                RefreshCurrentFolder();
            e.SuppressKeyPress = true;
        };
        _explorerCommandBand = new ExplorerCommandBand { Visible = false, TabIndex = 0 };
        _explorerCommandBand.CommandIssued += (_, command) => ExecuteCommand(command);
        _explorerCommandBand.OpenRequested += (_, _) => OpenActiveSelection();
        _content.Controls.Add(_hostContainer);
        _content.Controls.Add(_previewRegion);
        _content.Controls.Add(_filterBar);      // Top, hidden until filtering starts.
        _content.Controls.Add(_detailsPanel);
        _content.Controls.Add(_itemCountBar);
        _content.Resize += (_, _) => ConstrainPreviewPaneWidth();

        // Both application-owned lists are overlays. The managed Details list
        // covers only the native file view; the filter list still fills the
        // entire host container and remains topmost while filtering.
        _hostContainer.Controls.Add(_managedDetailsListView);
        _filterListView.Dock = DockStyle.Fill;
        _hostContainer.Controls.Add(_filterListView);
        _hostContainer.Controls.Add(_explorerCommandBand);
        _hostContainer.Controls.Add(_networkUnavailableOverlay);

        _hostContainer.Resize += (_, _) =>
        {
            ResizeAllHosts();
            PositionExplorerCommandBand();
            PositionManagedDetailsView();
        };

        _tabBar.TabSelected       += (_, i) => ActivateTab(i);
        _tabBar.TabCloseRequested += (_, i) => CloseTab(i);
        _tabBar.AddTabRequested   += (_, _) => AddTab(CurrentPath());
        _tabBar.TabDropRequested  += OnTabDropRequested;
        _tabBar.TabDroppedOnPaneRequested += (index, targetPane, copy) =>
        {
            if (index >= 0 && index < _hosts.Count
                && !targetPane.IsDisposed && !targetPane.Disposing)
                HandleTabDrop(targetPane, index, targetPane._hosts.Count, copy);
        };
        _tabBar.TabDroppedOutsideRequested += (index, dropPosition) =>
        {
            if (index >= 0 && index < _hosts.Count)
            {
                ExplorerHost sourceTab = _hosts[index];
                OpenInFileExplorerRequested?.Invoke(this,
                    new OpenInFileExplorerRequestedEventArgs(
                        sourceTab, sourceTab.GetCurrentPath(), dropPosition));
            }
        };

        _pathBar.Navigate += (_, path) =>
        {
            NavigateTo(path);
        };
        _pathBar.RecycleBinActionRequested += (_, action) =>
            RecycleBinActionRequested?.Invoke(this, action);

        _commandBar.CommandIssued     += OnCommandIssued;
        _commandBar.ViewDropDownOpening += (_, _) => UpdateCommandBarToggles();
        _commandBar.ThemeSelected += (_, theme) => ThemeSelected?.Invoke(this, theme);
        Enter += (_, _) => FocusReceived?.Invoke(this, EventArgs.Empty);
        _managedDetailsListView.VisibleChanged += OnContentVisibilityChanged;
        _filterListView.VisibleChanged += OnContentVisibilityChanged;
        _networkUnavailableOverlay.VisibleChanged += OnContentVisibilityChanged;
        _initialLoadingOverlay.VisibleChanged += OnContentVisibilityChanged;
        _managedDetailsListView.VirtualItemsSelectionRangeChanged +=
            (_, _) => QueueManagedSelectionUiRefresh();
        _filterListView.VirtualItemsSelectionRangeChanged +=
            (_, _) => QueueManagedSelectionUiRefresh();
        RefreshCommandAvailability();
    }

    private void OnContentVisibilityChanged(object? sender, EventArgs e)
    {
        InvalidateSelectionPaths();
        UpdateKeyboardTabStops();
        RefreshCommandAvailability();
    }

    private void UpdateKeyboardTabStops()
    {
        if (IsDisposed || Disposing) return;
        foreach (ExplorerHost host in _hosts)
        {
            host.TabIndex = 1;
            host.TabNavigationOnly = _managedDetailsListView.Visible;
            host.TabStop = ReferenceEquals(host, ActiveHost)
                && !IsBrowsingArchive
                && !_filterListView.Visible && !_networkUnavailableOverlay.Visible
                && !_initialLoadingOverlay.Visible
                && (!host.TabNavigationOnly || host.IsNavPaneVisible);
        }
    }

    private void OnHostTabNavigationRequested(object? sender, ShellTabNavigationEventArgs e)
    {
        if (sender is not ExplorerHost host || !ReferenceEquals(host, ActiveHost)
            || !Visible || FindForm() is not { Enabled: true } form)
            return;

        UpdateKeyboardTabStops();
        if (e.Forward && e.FromNavigationTree && !_managedDetailsListView.Visible)
        {
            host.FocusFromTab(navigationTree: false);
            return;
        }
        if (!e.Forward && !e.FromNavigationTree && host.IsNavPaneVisible)
        {
            host.FocusFromTab(navigationTree: true);
            return;
        }

        if (e.Forward && e.FromNavigationTree)
            UseFileListCommandSelection();
        form.SelectNextControl(host, e.Forward, tabStopOnly: true, nested: true, wrap: true);
    }

    internal void PrepareFileViewer()
    {
        if (IsDisposed || Disposing || ExplorerHost.FileViewer != FileViewerMode.BuiltIn) return;
        if (InvokeRequired) { BeginInvoke(new Action(PrepareFileViewer)); return; }
        _ = PrepareFileViewerAsync();
    }

    private async Task PrepareFileViewerAsync()
    {
        try { await _filePreviewController.PrepareAsync(); }
        catch (Exception ex) { AppLog.Debug(ex, nameof(PanelView), "The file viewer will retry when a file is opened."); }
    }

    public void ApplyTheme()
    {
        _filePreviewController.ApplyTheme();
        foreach (ArchiveSession session in _archives.Values) session.View.ApplyTheme();
        BackColor = ThemeManager.Window;
        ForeColor = ThemeManager.Text;
        _tabBar.ApplyTheme();
        _pathBar.ApplyTheme();
        _content.BackColor = ThemeManager.Window;
        _hostContainer.BackColor = ThemeManager.Window;
        _initialLoadingOverlay.BackColor = ThemeManager.Window;
        _initialLoadingMessage.ForeColor = ThemeManager.MutedText;
        _networkUnavailableOverlay.BackColor = ThemeManager.Window;
        _networkUnavailableMessage.ForeColor = ThemeManager.Text;
        _detailsPanel.ApplyTheme();
        _previewRegion.BackColor = ThemeManager.Surface;
        _previewPanel.ApplyTheme();
        _previewSplitter.Invalidate();
        _filterBar.BackColor = ThemeManager.Filter;
        _filterPrefix.BackColor = ThemeManager.Filter;
        _filterPrefix.ForeColor = ThemeManager.MutedText;
        _filterTextBox.BackColor = ThemeManager.Filter;
        _filterTextBox.ForeColor = ThemeManager.Text;
        _clearBtn.BackColor = ThemeManager.Surface;
        _clearBtn.ForeColor = ThemeManager.Text;
        _filterListView.BackColor = ThemeManager.Window;
        _filterListView.ForeColor = ThemeManager.Text;
        if (_filterRenameEditor is { } renameEditor)
        {
            renameEditor.BackColor = ThemeManager.Window;
            renameEditor.ForeColor = ThemeManager.Text;
        }
        _filterListView.Invalidate();
        _managedDetailsListView.ApplyTheme();
        _explorerCommandBand.ApplyTheme();
        ThemeManager.ApplyToolStrip(_itemCountBar);
        _itemCountLabel.LinkColor = ThemeManager.Text;
        _itemCountLabel.ActiveLinkColor = ThemeManager.Text;
        _commandBar.SetThemeSelection(ThemeManager.Current);
        _commandBar.ApplyTheme();
        PositionExplorerCommandBand();
        Invalidate(true);
    }

    internal void SetStartWithWindowsChecked(bool enabled) =>
        _commandBar.SetStartWithWindowsChecked(enabled);

    internal void SetMinimizeToTrayChecked(bool enabled) =>
        _commandBar.SetMinimizeToTrayChecked(enabled);

    internal IReadOnlyList<string> DetailsColumnOrder => _localManagedColumnOrder.ToArray();

    internal void SetDetailsColumnOrder(IReadOnlyList<string> columnIds)
    {
        ArgumentNullException.ThrowIfNull(columnIds);
        IReadOnlyList<string> previousOrder = _localManagedColumnOrder;
        _applyingDetailsColumnOrder = true;
        try
        {
            _localManagedColumnOrder = ListViewColumnOrder.Normalize(columnIds);
            if (!_usingNetworkManagedColumns)
            {
                _managedDetailsListView.SetColumnDisplayOrder(_localManagedColumnOrder);
                _localManagedColumnOrder = _managedDetailsListView.ColumnDisplayOrder.ToArray();
            }
        }
        finally
        {
            _applyingDetailsColumnOrder = false;
        }
        SyncFilterColumnOrder();
        if (!previousOrder.SequenceEqual(_localManagedColumnOrder, StringComparer.Ordinal))
            DetailsColumnOrderChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Sets which edge of the pane forms the shared focus divider.</summary>
    internal void SetFocusBorderEdge(PaneDividerEdge edge)
    {
        if (_focusBorderEdge == edge) return;

        _focusBorderEdge = edge;
        Padding = GetFocusBorderPadding();
        PerformLayout();
        Invalidate();
    }

    /// <summary>Shows whether this is the explorer instance that owns input focus.</summary>
    internal void SetFocusIndicator(bool hasFocus)
    {
        if (_hasFocusIndicator == hasFocus) return;

        _hasFocusIndicator = hasFocus;
        _tabBar.SetPaneFocus(hasFocus);
        _pathBar.SetPaneFocus(hasFocus);
        _managedDetailsListView.SetInputFocus(hasFocus);
        ActiveArchive?.SetInputFocus(hasFocus);
        _filterListView.Invalidate();
        Invalidate();
    }

    private Padding GetFocusBorderPadding()
    {
        int thickness = LogicalToDeviceUnits(FocusBorderThickness);
        return _focusBorderEdge switch
        {
            PaneDividerEdge.Left => new Padding(thickness, 0, 0, 0),
            PaneDividerEdge.Right => new Padding(0, 0, thickness, 0),
            _ => throw new ArgumentOutOfRangeException(nameof(_focusBorderEdge)),
        };
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        base.OnPaintBackground(e);
        if (_tabBar is null) return;

        // The pane canvas stays neutral: while child HWNDs resize, any newly
        // exposed area must not flash the active indicator colour at the outer
        // edge. Paint that colour only in the padding beside the divider.
        int top = Math.Clamp(_tabBar.Bottom, 0, ClientSize.Height);
        int width = Math.Min(ClientSize.Width, _focusBorderEdge == PaneDividerEdge.Left
            ? Padding.Left : Padding.Right);
        int left = _focusBorderEdge == PaneDividerEdge.Left ? 0 : ClientSize.Width - width;
        using var indicator = new SolidBrush(_hasFocusIndicator
            ? ThemeManager.ActivePaneIndicator : ThemeManager.Border);
        e.Graphics.FillRectangle(indicator, left, top, width, ClientSize.Height - top);

        // The focus divider starts below the tabs. Use their actual bounds so
        // this background follows tab-row height changes at different DPIs.
        using var background = new SolidBrush(ThemeManager.NavigationSurface);
        e.Graphics.FillRectangle(background, 0, 0, ClientSize.Width, top);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SmoothWheelMessageFilter.PictureSizeWheelRequested -= OnPictureSizeWheelRequested;
            _pictureHoverLookupCancellation?.Cancel();
            _pictureHoverLookupCancellation?.Dispose();
            _pictureHoverTimer.Dispose();
            _pictureNameOverlay.Dispose();
            CancelNavigationFocusRestoration();
            _filePreviewController.Dispose();
            _helpViewerController?.Dispose();
            if (!_renameLifetime.IsCancellationRequested) _renameLifetime.Cancel();
            _renameLifetime.Dispose();
            _folderDropCancellation?.Cancel();
            _folderDropCancellation?.Dispose();
            _folderDropCancellation = null;
            InvalidateSelectionPaths();
            _networkManagedHost = null;
            _explorerCommandBandHost = null;
            if (!_continueArchivesAfterDisposal)
            {
                _quickArchiveCancellation?.Cancel();
                _quickArchiveProgress?.Complete("Compression cancelled.", closeImmediately: true);
            }
            _quickArchiveProgress = null;
            foreach (ExplorerHost host in _archives.Keys.ToArray()) CloseArchive(host, refresh: false);
            _selectedSizeCancellation?.Cancel();
            _selectedSizeCancellation?.Dispose();
            _selectedSizeCancellation = null;
            _filterCancellation?.Cancel();
            _filterCancellation?.Dispose();
            ForgetPreparedFilter();
            _filterSortGeneration++;
            _filterDebounce.Dispose();
            CancelFilterRename();
            txtFilterRename.Dispose();
            _filterIcons.Dispose();
            _filterDragFeedbackWindow.Dispose();
            _managedDetailsRefreshTimer.Dispose();
            // Dispose lists while their HWNDs are still alive. Destroying the
            // pane first leaves hidden lists processing teardown notifications
            // before ListView has unhooked its rows and stopped background work.
            _managedDetailsListView.Dispose();
            _filterListView.Dispose();
        }
        base.Dispose(disposing);
        if (disposing)
        {
            _filterInputFont?.Dispose();
            _filterInputFont = null;
        }
    }

    /// <summary>Recreates already-open native shell views for a live theme change.</summary>
    public void RecreateShellViewsForTheme()
    {
        foreach (var host in _hosts)
            host.RecreateForTheme();
    }

    // ── Layout ───────────────────────────────────────────────────────────────

    internal void RedrawLayoutChrome()
    {
        if (!Visible || !IsHandleCreated) return;

        // Repaint the focus border and tab-row background without flushing
        // pending paints in native browsers, managed lists or GPU surfaces.
        NativeMethods.RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero,
            NativeMethods.RDW_INVALIDATE | NativeMethods.RDW_ERASE
            | NativeMethods.RDW_NOCHILDREN | NativeMethods.RDW_UPDATENOW);
        RedrawHeader(_tabBar);
        RedrawHeader(_pathBar);
        RedrawHeader(_commandBar);

        static void RedrawHeader(Control header)
        {
            if (!header.Visible || !header.IsHandleCreated) return;
            NativeMethods.RedrawWindow(header.Handle, IntPtr.Zero, IntPtr.Zero,
                NativeMethods.RDW_INVALIDATE | NativeMethods.RDW_ERASE
                | NativeMethods.RDW_FRAME | NativeMethods.RDW_ALLCHILDREN
                | NativeMethods.RDW_UPDATENOW);
        }
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        PositionContent();
    }

    // _content uses DockStyle.None so WinForms never gives it the full panel area.
    // We position it manually to start just below the lowest bar control.
    private void PositionContent()
    {
        if (_content == null) return;
        int barsBottom = Math.Max(
            Math.Max(_tabBar.Bottom, _pathBar.Bottom),
            _commandBar.Bottom);
        Rectangle displayBounds = DisplayRectangle;
        _content.SetBounds(displayBounds.Left, barsBottom,
            Math.Max(1, displayBounds.Width),
            Math.Max(1, displayBounds.Bottom - barsBottom));
        if (_initialLoadingOverlay is not null)
            PositionInitialLoadingOverlay();
        PositionArchiveViews();
    }

    // ── Public API ────────────────────────────────────────────────────────────

    public string CurrentPath()
        => ActiveHost?.GetCurrentPath() ?? @"C:\";

    internal string? AvailableFileOperationDestination
    {
        get
        {
            if (IsBrowsingArchive) return null;
            if (ActiveHost is not { } host
                || host.NetworkStatus is NetworkPathStatus.Checking
                    or NetworkPathStatus.Unavailable)
                return null;

            string path = host.GetCurrentPath();
            return ExplorerHost.IsNetworkPath(path) || Directory.Exists(path)
                ? path : null;
        }
    }

    /// <summary>Navigates the active tab to the given path (called by MainForm for Mirror).</summary>
    public void NavigateTo(string path)
    {
        if (string.IsNullOrEmpty(path)) return;
        if (IsInitialLoading)
        {
            _pendingInitialNavigation = path;
            return;
        }
        if (ActiveArchive?.TryNavigateDisplayPath(path) == true) return;
        if (TryOpenArchive(path)) return;
        if (ActiveHost is { } archiveHost) CloseArchive(archiveHost, refresh: false);
        ActiveHost?.NavigateTo(path);
        FocusActiveFileView();
    }

    public List<string> GetAllPaths()
        => _hosts.Select(h => h.GetCurrentPath()).ToList();

    internal int ActiveTabIndex => _active;

    internal ExplorerHost GetTabHost(int index) => _hosts[index];

    internal void SetOpenExplorerWhenTabDroppedOutside(bool enabled) =>
        _tabBar.OpenExplorerWhenTabDroppedOutside = enabled;

    internal void SetSortFoldersWithFilesByName(bool enabled)
    {
        if (_sortFoldersWithFilesByName == enabled) return;
        _sortFoldersWithFilesByName = enabled;
        _managedDetailsListView.SetSortFoldersWithFilesByName(enabled);
        if (_filterListView.Visible)
            ResortFilterItemsPreservingSelection();
    }

    /// <summary>Routes the DirectX row-rendering setting to the managed details view.</summary>
    internal void SetDirect3DRendering(bool enabled, bool deferForStartup = false)
    {
        if (deferForStartup)
            _managedDetailsListView.DeferDirect3DForStartup(true);
        _managedDetailsListView.SetDirect3DRendering(enabled);
    }

    public void SetPathHistory(IEnumerable<string>? paths) => _pathBar.SetHistory(paths);

    public List<string> GetPathHistory() => _pathBar.GetHistory();

    /// <summary>The independently selected preview pane width for this explorer.</summary>
    internal int PreviewPaneWidth => _preferredPreviewPaneWidth;

    internal void SetPreviewPaneWidth(int width)
    {
        _preferredPreviewPaneWidth = Math.Max(MinimumPreviewPaneWidth, width);
        ConstrainPreviewPaneWidth();
    }

    private void OnPreviewResizeStarted(object? sender, EventArgs e)
    {
        _previewDragStartWidth = Math.Max(
            MinimumPreviewPaneWidth,
            _previewRegion.ClientSize.Width - PreviewSplitterDeviceWidth);
    }

    private void OnPreviewResizeMoved(object? sender, int horizontalDelta)
    {
        int maximumWidth = MaximumPreviewPaneWidth;
        if (maximumWidth < MinimumPreviewPaneWidth)
            return;

        _preferredPreviewPaneWidth = Math.Clamp(
            _previewDragStartWidth - horizontalDelta,
            MinimumPreviewPaneWidth,
            maximumWidth);
        ConstrainPreviewPaneWidth();
    }

    private void OnPreviewResizeCompleted(object? sender, EventArgs e)
    {
        PreviewPaneWidthChanged?.Invoke(this, _preferredPreviewPaneWidth);
    }

    private void ConstrainPreviewPaneWidth()
    {
        int maximumWidth = MaximumPreviewPaneWidth;
        if (maximumWidth < MinimumPreviewPaneWidth)
            return;

        int constrainedWidth = Math.Clamp(
            _preferredPreviewPaneWidth,
            MinimumPreviewPaneWidth,
            maximumWidth);
        int regionWidth = constrainedWidth + PreviewSplitterDeviceWidth;
        if (_previewRegion.Width != regionWidth)
            _previewRegion.Width = regionWidth;
        LayoutPreviewRegion();
    }

    private int MaximumPreviewPaneWidth => _content.ClientSize.Width
        - PreviewSplitterDeviceWidth
        - MinimumFileViewWidth;

    private int PreviewSplitterDeviceWidth => LogicalToDeviceUnits(PreviewSplitterWidth);

    private void LayoutPreviewRegion()
    {
        int splitterWidth = Math.Min(PreviewSplitterDeviceWidth, _previewRegion.ClientSize.Width);
        _previewPanel.Bounds = _previewRegion.ClientRectangle;
        _previewPanel.SetContentInsetLeft(splitterWidth);
        _previewSplitter.Bounds = new Rectangle(
            0,
            0,
            splitterWidth,
            _previewPanel.ClientSize.Height);
        _previewSplitter.BringToFront();
    }

    internal void RefreshCurrentFolder()
    {
        if (ActiveHost is not { } activeHost) return;
        if (WslCopyPolicy.IsWslDestination(activeHost.GetCurrentPath())) return;

        _managedDetailsListView.ResetRenameRowOrder();
        if (activeHost.NetworkStatus == NetworkPathStatus.Unavailable)
            _networkRetryHost = activeHost;
        DirectorySnapshotCache.Invalidate(activeHost.GetCurrentPath());
        activeHost.RefreshShellView();
        if (ReferenceEquals(_networkRetryHost, activeHost)
            && activeHost.NetworkStatus == NetworkPathStatus.Checking)
            _networkUnavailableOverlay.Refresh();
        activeHost.ScheduleItemCountRefresh();
        RefreshManagedDetailsView(force: true);

        if (_filterListView.Visible && !string.IsNullOrEmpty(_filterText))
            RestartFilterDebounce();
    }

    internal async Task<bool> NavigateAwayFromDeletionTargetsAsync(
        IReadOnlyList<string> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        if (IsDisposed || Disposing) return false;

        bool[] results = await Task.WhenAll(_hosts.ToArray()
            .Select(host => host.NavigateAwayFromDeletionTargetsAsync(targets)));
        return results.All(static succeeded => succeeded);
    }

    internal Task PaintAfterTrayRestoreAsync(CancellationToken cancellationToken) =>
        Task.WhenAll(_hosts.Select(host => host.PaintAfterTrayRestoreAsync(cancellationToken)));

    internal async Task RestoreActiveNavigationPaneAsync(
        CancellationToken cancellationToken = default)
    {
        if (ActiveHost is not { } host) return;

        string path = host.GetCurrentPathForPolling();
        if (!string.IsNullOrWhiteSpace(path)
            && host.NetworkStatus is not (NetworkPathStatus.Checking
                or NetworkPathStatus.Unavailable))
            await host.RestoreNavigationPaneForStartupAsync(
                path, cancellationToken);
    }

    internal void BeginInitialLoading(string initialPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(initialPath);
        IsInitialLoading = true;
        _initialFileListPresented = false;
        _managedDetailsListView.DeferDirect3DForStartup(true);
        _pathBar.SetPath(initialPath);
        _tabBar.SetTabs([FolderLabel(initialPath)], [initialPath], 0);
        _tabBar.Enabled = false;
        _pathBar.Enabled = false;
        _initialLoadingProgress.Height = LogicalToDeviceUnits(4);
        _initialLoadingOverlay.Visible = true;
        PositionContent();
        _initialLoadingOverlay.BringToFront();
        RefreshCommandAvailability();
    }

    internal void CompleteInitialLoading(bool requireActiveHost = false)
    {
        if (!IsInitialLoading) return;
        if (requireActiveHost && (ActiveHost is null || _initialBrowserLaunchDeferred)) return;
        IsInitialLoading = false;
        _initialLoadingOverlay.Visible = false;
        _tabBar.Enabled = true;
        _pathBar.Enabled = true;
        _managedDetailsListView.DeferDirect3DForStartup(false);
        RefreshCommandAvailability();
        if (_pendingInitialNavigation is { } path)
        {
            _pendingInitialNavigation = null;
            NavigateTo(path);
        }
    }

    /// <summary>Called after MainForm's first paint with usable panel dimensions.</summary>
    public void Launch(List<string> paths, int activeTabIndex = 0,
        bool deferNativeBrowser = false)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _initialBrowserLaunchDeferred = deferNativeBrowser;
        if (paths.Count == 0) paths = [@"C:\"];
        activeTabIndex = Math.Clamp(activeTabIndex, 0, paths.Count - 1);
        if (paths.Count > MaximumTabsPerPane)
        {
            // Keep the saved active folder available when upgrading a larger session.
            paths = activeTabIndex >= MaximumTabsPerPane
                ? [.. paths.Take(MaximumTabsPerPane - 1), paths[activeTabIndex]]
                : [.. paths.Take(MaximumTabsPerPane)];
            activeTabIndex = Math.Min(activeTabIndex, MaximumTabsPerPane - 1);
        }
        foreach (string p in paths) AddHostInternal(p);
        ActivateTab(Math.Clamp(activeTabIndex, 0, _hosts.Count - 1));
        UpdateCommandBarToggles();
    }

    /// <summary>
    /// Starts the native view after the other pane has initialized its Shell
    /// image lists. Directory snapshots and managed rows can load before this.
    /// </summary>
    internal void LaunchPreparedBrowser()
    {
        if (!_initialBrowserLaunchDeferred || IsDisposed || Disposing) return;

        _initialBrowserLaunchDeferred = false;
        ActiveHost?.LaunchExplorer();
    }

    /// <summary>
    /// Runs the fallback refresh watchdog. Normal navigation, selection, layout,
    /// and filesystem updates arrive through events; this catches missed native
    /// notifications without synchronously entering the browser STA.
    /// </summary>
    public void PollPath()
    {
        if (_active < 0 || _initialBrowserLaunchDeferred) return;
        ExplorerHost host = _hosts[_active];
        if (_archives.TryGetValue(host, out ArchiveSession? archive))
        {
            if (string.Equals(host.GetCurrentPathForPolling(), archive.HostFolder, StringComparison.OrdinalIgnoreCase))
            {
                UpdateArchivePresentation();
                return;
            }
            CloseArchive(host, refresh: false);
        }
        
        // Issue #3: Only refresh selection on local paths; skip network entirely.
        // Shell attribute queries on network paths can cause 1-5 second UI stalls.
        // Network paths rely on navigation callbacks instead.
        NetworkPathStatus netStatus = host.NetworkStatus;
        if (netStatus == NetworkPathStatus.NotNetwork)
        {
            host.RequestSelectionSnapshotRefreshIfDue();
        }
        
        string p = host.GetCurrentPathForPolling();
        _pathBar.SetPath(p);
        _tabBar.UpdateLabel(_active, FolderLabel(p), p);

        RefreshSelectionDependentUi(host);

        if (!string.IsNullOrEmpty(p) && p != _lastActivePath)
        {
            _pendingParentNavigationSelection =
                ManagedDetailsListView.GetParentNavigationChild(_lastActivePath, p) is { } child
                    ? (p, child) : null;
            _managedDetailsListView.NavigationPresentation.RetainForHostTransition(_lastActivePath, host, ManagedDetailsEnabled);
            _lastActivePath = p;
            _itemCounts.Remove(host);
            UpdateItemCountStatus(host, null);
            if (host.NetworkStatus is not (NetworkPathStatus.Checking
                or NetworkPathStatus.Unavailable))
            {
                host.EnsureColumnHeaders();
                host.SyncNavigationPane(p);
            }
            host.NotifyItemCountPathChanged();
        }

        PositionExplorerCommandBand();
        PositionManagedDetailsView();
        RefreshManagedDetailsView();
        host.RefreshItemCountStatus();
        host.CheckNetworkAvailabilityIfDue();
    }

    private void RefreshSelectionDependentUi(ExplorerHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (!ReferenceEquals(host, ActiveHost)) return;
        if (IsBrowsingArchive) { RefreshCommandAvailability(); return; }

        if (_detailsPanel.Visible || _previewRegion.Visible)
        {
            string? selectedPath = GetSelectedPathForPreview();
            if (_detailsPanel.Visible) _detailsPanel.ShowItem(selectedPath);
            if (_previewRegion.Visible) _previewPanel.Preview(selectedPath);
        }

        UpdateSelectedSizeStatus(host);
        RefreshCommandAvailability();
    }

    private void QueueManagedSelectionUiRefresh()
    {
        InvalidateSelectionPaths();
        RefreshActivityObserved?.Invoke(this, EventArgs.Empty);
        if (_selectionUiRefreshPending || !IsHandleCreated || IsDisposed || Disposing)
            return;

        _selectionUiRefreshPending = true;
        BeginInvoke((MethodInvoker)(() =>
        {
            _selectionUiRefreshPending = false;
            if (ActiveHost is { } host)
                RefreshSelectionDependentUi(host);
        }));
    }

    private void OnFilterListItemSelectionChanged(
        object? sender, ListViewItemSelectionChangedEventArgs e)
    {
        RedrawFilterItem(e.ItemIndex);
        QueueManagedSelectionUiRefresh();
    }

    private void OnManagedDetailsItemSelectionChanged(
        object? sender, ListViewItemSelectionChangedEventArgs e) =>
        QueueManagedSelectionUiRefresh();

    private void OnManagedDetailsDirectoryLoadCompleted(
        object? sender, string path)
    {
        InvalidateSelectionPaths();
        RefreshCommandAvailability();
        if (ActiveHost is { } currentHost
            && string.Equals(path, currentHost.GetCurrentPathForPolling(),
                StringComparison.OrdinalIgnoreCase))
            PositionManagedDetailsView();

        if (!_initialBrowserNavigationReady
            || _initialBrowserReadyRaised
            || ActiveHost is not { } host
            || !string.Equals(path, host.GetCurrentPathForPolling(),
                StringComparison.OrdinalIgnoreCase))
            return;

        TryRaiseInitialBrowserReady(host);
    }

    // ── Tab management ────────────────────────────────────────────────────────

    internal int MaximumTabsPerPane => _tabBar.MaximumTabs;
    internal void SetMaximumTabsPerPane(int maximum) => _tabBar.MaximumTabs = maximum;
    internal bool CanAddTab => _hosts.Count < MaximumTabsPerPane;

    private bool CheckTabCapacity()
    {
        if (CanAddTab) return true;
        AppLog.Warn(null, "Tabs",
            $"The limit is {MaximumTabsPerPane} per pane. Close tabs or increase the limit in Settings to open another.");
        return false;
    }

    private void AddTab(string path)
    {
        if (!CheckTabCapacity()) return;
        AddHostInternal(path);
        ActivateTab(_hosts.Count - 1);
    }

    private void AddHostInternal(string path)
    {
        int w = Math.Max(1, _hostContainer.ClientSize.Width);
        int h = Math.Max(1, _hostContainer.ClientSize.Height);
        var host = new ExplorerHost(path);
        host.SetBounds(0, 0, w, h);
        host.Visible = false;
        AttachHostEvents(host);
        _hostContainer.Controls.Add(host);
        _hosts.Add(host);
    }

    private void AttachHostEvents(ExplorerHost host)
    {
        host.ArchiveBrowsingEnabled = _browseArchives;
        host.ArchiveOpenRequested += OnArchiveOpenRequested;
        host.ArchiveDropRequested += OnArchiveDropRequested;
        host.FilterCharInput      += OnFilterCharInput;
        host.FilterBackspaceTyped += OnFilterBackspaceTyped;
        host.FilterEscapePressed += OnHostFilterEscapePressed;
        host.ApplicationShortcutRequested += OnHostApplicationShortcutRequested;
        host.NavigationPreparing += OnHostNavigationPreparing;
        host.ShellMouseDown += OnHostShellMouseDown;
        host.ShellFocused += OnHostShellFocused;
        host.TabNavigationRequested += OnHostTabNavigationRequested;
        host.NavigationContextMenuRequested += OnHostNavigationContextMenuRequested;
        host.FileContextMenuRequested += OnHostFileContextMenuRequested;
        host.FilePreviewRequested += OnFilePreviewRequested;
        host.ItemCountChanged += OnHostItemCountChanged;
        host.FolderViewStateChanged += OnHostFolderViewStateChanged;
        host.NavigationChanged += OnHostNavigationChanged;
        host.NetworkPathStatusChanged += OnHostNetworkPathStatusChanged;
        host.NavigationPaneVisibilityChanged += OnHostNavigationPaneVisibilityChanged;
        host.SelectionChanged += OnHostSelectionChanged;
        host.InitialNavigationCompleted += OnHostInitialNavigationCompleted;
        host.BrowserLayoutAvailable += OnHostBrowserLayoutAvailable;
    }

    private void DetachHostEvents(ExplorerHost host)
    {
        CloseArchive(host, refresh: false);
        host.ArchiveOpenRequested -= OnArchiveOpenRequested;
        host.ArchiveDropRequested -= OnArchiveDropRequested;
        if (ReferenceEquals(host, _networkRetryHost))
            _networkRetryHost = null;
        host.SetItemCountMonitoringActive(false);
        host.FilterCharInput -= OnFilterCharInput;
        host.FilterBackspaceTyped -= OnFilterBackspaceTyped;
        host.FilterEscapePressed -= OnHostFilterEscapePressed;
        host.ApplicationShortcutRequested -= OnHostApplicationShortcutRequested;
        host.NavigationPreparing -= OnHostNavigationPreparing;
        host.ShellMouseDown -= OnHostShellMouseDown;
        host.ShellFocused -= OnHostShellFocused;
        host.TabNavigationRequested -= OnHostTabNavigationRequested;
        host.NavigationContextMenuRequested -= OnHostNavigationContextMenuRequested;
        host.FileContextMenuRequested -= OnHostFileContextMenuRequested;
        host.FilePreviewRequested -= OnFilePreviewRequested;
        host.ItemCountChanged -= OnHostItemCountChanged;
        host.FolderViewStateChanged -= OnHostFolderViewStateChanged;
        host.NavigationChanged -= OnHostNavigationChanged;
        host.NetworkPathStatusChanged -= OnHostNetworkPathStatusChanged;
        host.NavigationPaneVisibilityChanged -= OnHostNavigationPaneVisibilityChanged;
        host.SelectionChanged -= OnHostSelectionChanged;
        _itemCounts.Remove(host);
        host.InitialNavigationCompleted -= OnHostInitialNavigationCompleted;
        host.BrowserLayoutAvailable -= OnHostBrowserLayoutAvailable;
    }

    private void OnHostBrowserLayoutAvailable(object? sender, EventArgs e)
    {
        if (IsDisposed || Disposing || !ReferenceEquals(sender, ActiveHost)) return;
        // Frame creation is earlier than navigation completion. Expose the
        // native tree now, without advancing the serialized startup sequence.
        PositionExplorerCommandBand();
        PositionManagedDetailsView();
    }

    private void OnHostFilterEscapePressed(object? sender, EventArgs e) => ClearFilter();

    private void OnHostApplicationShortcutRequested(object? sender, CommandBar.Cmd command) =>
        ExecuteCommand(command);

    private void OnHostNavigationPreparing(object? sender, string path)
    {
        if (ReferenceEquals(sender, ActiveHost) && !_managedDetailsOverlaySuppressed && !IsBrowsingArchive)
            _managedDetailsListView.PrepareNavigation(path);
    }

    private void OnHostShellMouseDown(object? sender, EventArgs e)
    {
        _pathBar.DismissHistoryPopup();
        FocusReceived?.Invoke(this, EventArgs.Empty);
        RefreshActivityObserved?.Invoke(this, EventArgs.Empty);
    }

    private void OnHostShellFocused(object? sender, EventArgs e) =>
        FocusReceived?.Invoke(this, EventArgs.Empty);

    private void OnHostNavigationChanged(object? sender, EventArgs e)
    {
        if (sender is not ExplorerHost host || !ReferenceEquals(host, ActiveHost))
            return;

        RefreshActivityObserved?.Invoke(this, EventArgs.Empty);
        PollPath();
    }

    private void OnHostNetworkPathStatusChanged(object? sender, EventArgs e)
    {
        if (sender is not ExplorerHost host) return;
        if (ReferenceEquals(host, _networkRetryHost)
            && host.NetworkStatus != NetworkPathStatus.Checking)
            _networkRetryHost = null;
        if (ReferenceEquals(host, ActiveHost))
        {
            _managedDetailsListView.NavigationPresentation.BeginNetworkCover(host, _networkUnavailableOverlay.Visible, ManagedDetailsEnabled);
            UpdateNetworkUnavailableOverlay(host);
            if (host.NetworkStatus == NetworkPathStatus.Available)
                RefreshManagedDetailsView(force: true);
            else if (host.NetworkStatus == NetworkPathStatus.NotNetwork)
            {
                // Leaving a share for a local folder: keep the current rows on
                // screen while the local rows load instead of cancelling them,
                // which would expose the Shell's own list.
                _managedDetailsListView.NavigationPresentation.RetainForHostTransition(_lastActivePath, host, ManagedDetailsEnabled);
                RefreshManagedDetailsView(force: true);
            }
            else
            {
                _managedDetailsPath = string.Empty;
                _managedDetailsListView.CancelDirectoryLoad();
            }
            PositionManagedDetailsView();
            RefreshCommandAvailability();
        }
    }

    private void OnHostNavigationPaneVisibilityChanged(object? sender, EventArgs e)
    {
        if (ReferenceEquals(sender, ActiveHost))
        {
            UpdateKeyboardTabStops();
            UpdateCommandBarToggles();
        }
    }

    private void OnHostSelectionChanged(object? sender, EventArgs e)
    {
        if (sender is not ExplorerHost host || !ReferenceEquals(host, ActiveHost))
            return;

        RefreshActivityObserved?.Invoke(this, EventArgs.Empty);
        RefreshSelectionDependentUi(host);
    }

    private void UseFileListCommandSelection()
    {
        ExplorerHost? host = ActiveHost;
        bool changed = host?.GetNavigationCommandSelectionSnapshot() is not null;
        host?.UseFileListCommandSelection();
        if (changed) RefreshCommandAvailability();
    }

    private void OnHostNavigationContextMenuRequested(
        object? sender, NavigationContextMenuEventArgs e)
    {
        bool active = sender is ExplorerHost navigationHost
            && ReferenceEquals(navigationHost, ActiveHost);
        if (!active || !Path.IsPathFullyQualified(e.Path) || sender is not ExplorerHost host)
            return;

        ShowShellContextMenu([e.Path], host,
            host.PointToClient(e.ScreenLocation), allowInlineRename: false,
            renameAction: host.BeginNavigationRename,
            navigationContext: true);
    }

    private void OnHostFileContextMenuRequested(
        object? sender, FileContextMenuEventArgs e)
    {
        if (sender is not ExplorerHost host
            || !ReferenceEquals(host, ActiveHost))
            return;

        ShowShellContextMenu(e.Paths, host,
            host.PointToClient(e.ScreenLocation), allowInlineRename: false,
            renameAction: host.Rename);
    }

    private void OnHostItemCountChanged(object? sender, DirectoryItemCount count)
    {
        if (sender is not ExplorerHost host) return;

        _itemCounts[host] = count;
        if (ReferenceEquals(host, ActiveHost))
            UpdateItemCountStatus(host, count);
    }

    private void OnHostFolderViewStateChanged(
        object? sender, ExplorerFolderViewState state)
    {
        if (sender is not ExplorerHost host
            || !ReferenceEquals(host, ActiveHost))
            return;

        if (_pictureMode && state.ViewMode == 1)
            _pictureSize = Math.Clamp(state.IconSize, MinimumPictureSize, MaximumPictureSize);
        else
        {
            _pictureMode = false;
            _commandBar.SetPictureMode(false, _pictureSize);
        }
        _managedDetailsOverlaySuppressed = state.ViewMode != 4;
        if (!_managedDetailsOverlaySuppressed)
            RefreshManagedDetailsView(force: true);
        PositionManagedDetailsView();
    }

    private void OnHostInitialNavigationCompleted(object? sender, EventArgs e)
    {
        if (IsDisposed || Disposing || !ReferenceEquals(sender, ActiveHost)
            || sender is not ExplorerHost host || host.IsDisposed || host.Disposing)
            return;

        InitialNativeNavigationCompleted?.Invoke(this, EventArgs.Empty);
        // The path poller can observe the saved path before ExplorerBrowser has
        // created its namespace tree. Restore again at the browser-ready boundary
        // so the saved folder's complete ancestor chain is expanded and selected.
        string path = host.GetCurrentPathForPolling();
        if (!string.IsNullOrWhiteSpace(path)
            && host.NetworkStatus is not (NetworkPathStatus.Checking
                or NetworkPathStatus.Unavailable))
        {
            // Mark the browser-ready path as observed before queuing retries so
            // the normal poller cannot cancel the startup restoration.
            _lastActivePath = path;
            host.EnsureColumnHeaders();
            // The native view is usable now. Selecting/expanding a saved tree
            // path can enter slow Shell extensions; it must not delay either
            // this file list or initialization of the other pane's browser.
            host.RestoreNavigationPane(path);
        }

        if (IsDisposed || Disposing || !ReferenceEquals(host, ActiveHost))
            return;

        _initialBrowserNavigationReady = true;
        PositionExplorerCommandBand();
        PositionManagedDetailsView();
        InitialNavigationReady?.Invoke(this, EventArgs.Empty);
        TryRaiseInitialBrowserReady(host);
    }

    private void TryRaiseInitialBrowserReady(ExplorerHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (_initialBrowserReadyRaised || !_initialBrowserNavigationReady)
            return;

        string path = host.GetCurrentPathForPolling();
        bool waitsForManagedDetails = !_managedDetailsOverlaySuppressed
            && !ExplorerHost.IsNetworkPath(path)
            && Directory.Exists(path);
        if (waitsForManagedDetails
            && !_managedDetailsListView.HasCompletedLoad(path))
            return;

        _initialBrowserReadyRaised = true;
        CompleteInitialLoading();
        InitialBrowserReady?.Invoke(this, EventArgs.Empty);
    }

    private void CloseTab(int index)
    {
        if (_hosts.Count <= 1 || index < 0 || index >= _hosts.Count) return;
        var host = _hosts[index];
        if (_closingTabs.Count >= _hosts.Count - 1 || !_closingTabs.Add(host)) return;
        Task teardown = host.PrepareForDisposalAsync();
        if (teardown.IsCompletedSuccessfully)
        {
            FinishClosingTab(host);
            _closingTabs.Remove(host);
            return;
        }
        _ = CloseTabAsync(host, teardown);
    }

    private readonly HashSet<ExplorerHost> _closingTabs = [];

    private async Task CloseTabAsync(ExplorerHost host, Task teardown)
    {
        try
        {
            await teardown.ConfigureAwait(false);
            await RunFilterUiAsync(() => FinishClosingTab(host)).ConfigureAwait(false);
        }
        catch (Exception ex) { AppLog.Warn(ex, nameof(CloseTab), "Could not close the folder tab."); }
        finally { await RunFilterUiAsync(() => _closingTabs.Remove(host)).ConfigureAwait(false); }
    }

    private void FinishClosingTab(ExplorerHost host)
    {
        _closingTabs.Remove(host);
        int index = _hosts.IndexOf(host);
        if (index < 0 || _hosts.Count <= 1) return;
        if (ReferenceEquals(_selectionPathsHost, host)) InvalidateSelectionPaths();
        if (ReferenceEquals(_networkManagedHost, host)) _networkManagedHost = null;
        _hosts.RemoveAt(index);
        _hostContainer.Controls.Remove(host);
        DetachHostEvents(host);
        host.Dispose();
        ActivateAfterTabRemoved(index);
    }

    internal Task PrepareForDisposalAsync(bool detachNativeWindows = false) =>
        Task.WhenAll(_hosts.ToArray().Select(host => host.PrepareForDisposalAsync(detachNativeWindows)));

    internal Task WaitForBrowserWindowsDetachedAsync() =>
        Task.WhenAll(_hosts.ToArray().Select(static host => host.BrowserWindowDetached));

    /// <summary>Destroys the browser hosts that an application-exit shutdown left alive.</summary>
    internal void ReleaseDetachedBrowsers()
    {
        foreach (ExplorerHost host in _hosts.ToArray()) host.ReleaseDetachedBrowser();
    }

    internal void CancelDisposalPreparation()
    {
        foreach (ExplorerHost host in _hosts.ToArray()) host.CancelDisposalPreparation();
    }

    private void ActivateAfterTabRemoved(int index)
    {
        int newActive = _active;
        if (_active == index)
            newActive = Math.Min(index, _hosts.Count - 1);
        else if (_active > index)
            newActive = _active - 1;

        _active = -1;
        ActivateTab(newActive);
    }

    internal void CloseTabAfterExplorerOpened(ExplorerHost sourceTab)
    {
        ArgumentNullException.ThrowIfNull(sourceTab);
        if (IsDisposed || Disposing || _hosts.Count <= 1) return;

        // The user may select or duplicate tabs while File Explorer starts.
        int index = _hosts.IndexOf(sourceTab);
        if (index >= 0)
            CloseTab(index);
    }

    private void OnTabDropRequested(object? sender, TabDropRequestedEventArgs e)
    {
        if (e.Source.Parent is not PanelView sourcePanel) return;
        sourcePanel.HandleTabDrop(this, e.SourceIndex, e.TargetIndex, e.Copy);
    }

    private async void OnFolderDropRequested(object? sender, FolderTabDropRequestedEventArgs e)
    {
        try
        {
            await OpenDroppedFoldersAsync(e.Paths, e.TargetIndex);
        }
        catch (OperationCanceledException)
        {
            AppLog.Debug("Folder tabs", "Folder drop cancelled while the pane closed.");
        }
        catch (Exception ex)
        {
            AppLog.Warn(ex, "Folder tabs", "Could not open the dropped folders.");
        }
    }

    internal async Task<int> OpenDroppedFoldersAsync(
        IReadOnlyList<string> paths, int insertionIndex, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (IsDisposed || Disposing || IsInitialLoading
            || _folderDropCancellation is not { } lifetime || !CheckTabCapacity())
            return 0;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            lifetime.Token, cancellationToken);
        CancellationToken token = cancellation.Token;
        string[] candidates = [.. paths];
        int available = MaximumTabsPerPane - _hosts.Count;
        // FileDrop comes from an STA data object; only the copied paths cross
        // threads. A slow network-folder probe must not hold up OLE or painting.
        List<string> folders = await Task.Run(() =>
        {
            List<string> found = [];
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in candidates)
            {
                token.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) continue;
                string normalized = Path.TrimEndingDirectorySeparator(path);
                if (!seen.Add(normalized) || !Directory.Exists(normalized)) continue;
                found.Add(normalized);
                if (found.Count > available) break;
            }
            return found;
        }, token).WaitAsync(token);
        // Finish the OLE drop callback before creating native Explorer hosts,
        // even if the background folder checks completed immediately.
        await Task.Yield();
        token.ThrowIfCancellationRequested();
        if (IsDisposed || Disposing || IsInitialLoading) return 0;
        if (folders.Count == 0)
        {
            AppLog.Warn(null, "Folder tabs", "No accessible folders were found in the drop.");
            return 0;
        }
        int added = 0;
        int nextIndex = Math.Clamp(insertionIndex, 0, _hosts.Count);
        foreach (string folder in folders)
        {
            token.ThrowIfCancellationRequested();
            if (!CheckTabCapacity()) break;
            AddTabAt(folder, nextIndex++);
            added++;
        }
        if (added > 0)
        {
            FocusReceived?.Invoke(this, EventArgs.Empty);
            FocusActiveFileView();
        }
        return added;
    }

    internal void HandleTabDrop(PanelView target, int sourceIndex,
        int targetInsertionIndex, bool copy = false)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (IsInitialLoading || target.IsInitialLoading
            || sourceIndex < 0 || sourceIndex >= _hosts.Count
            || target.IsDisposed || target.Disposing)
            return;
        if (_closingTabs.Contains(_hosts[sourceIndex])) return;

        bool samePane = ReferenceEquals(this, target);
        int insertionIndex = Math.Clamp(targetInsertionIndex, 0, target._hosts.Count);
        if (samePane && !copy)
        {
            // The marker refers to the gap before removing the source tab.
            if (insertionIndex > sourceIndex) insertionIndex--;
            if (insertionIndex == sourceIndex) return;

            ExplorerHost? activeHost = ActiveHost;
            ExplorerHost reorderedHost = _hosts[sourceIndex];
            _hosts.RemoveAt(sourceIndex);
            _hosts.Insert(insertionIndex, reorderedHost);
            _active = activeHost is null ? -1 : _hosts.IndexOf(activeHost);
            // Reuse the same host without navigating, reparenting, or resetting
            // its selection, history, filter, or view settings.
            RefreshTabBar();
            return;
        }
        if (!target.CheckTabCapacity()) return;
        if (copy)
        {
            string? archivePath = _archives.TryGetValue(_hosts[sourceIndex], out ArchiveSession? copiedArchive)
                ? copiedArchive.View.ArchivePath : null;
            target.AddTabAt(_hosts[sourceIndex].GetCurrentPath(),
                samePane ? target._hosts.Count : insertionIndex);
            if (archivePath is not null) target.TryOpenArchive(archivePath);
            return;
        }

        // A pane always keeps one tab. Moving its last tab leaves it at the
        // normal starting location.
        if (_hosts.Count == 1)
            AddHostInternal(@"C:\");

        ExplorerHost host = _hosts[sourceIndex];
        ArchiveSession? movedArchive = DetachArchive(host);
        _hosts.RemoveAt(sourceIndex);
        _hostContainer.Controls.Remove(host);
        DetachHostEvents(host);
        ActivateAfterTabRemoved(sourceIndex);

        target.ClearFilter();
        target.AttachHostEvents(host);
        target._hostContainer.Controls.Add(host);
        target._hosts.Insert(insertionIndex, host);
        if (movedArchive is not null) target.AttachArchive(host, movedArchive);
        if (target._active >= insertionIndex) target._active++;
        target.ActivateTab(insertionIndex);
        target.FocusActiveFileView();
    }

    private void AddTabAt(string path, int insertionIndex)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!CheckTabCapacity()) return;
        ClearFilter();
        AddHostInternal(path);
        ExplorerHost addedHost = _hosts[^1];
        _hosts.RemoveAt(_hosts.Count - 1);
        int targetIndex = Math.Clamp(insertionIndex, 0, _hosts.Count);
        _hosts.Insert(targetIndex, addedHost);
        if (_active >= targetIndex) _active++;
        ActivateTab(targetIndex);
    }

    private void ActivateTab(int index)
    {
        if (index < 0 || index >= _hosts.Count) return;

        string? previousPath = _active >= 0 && _active < _hosts.Count && _active != index
            ? _hosts[_active].GetCurrentPath() : null;
        _pendingParentNavigationSelection = null;
        _managedDetailsListView.CancelNavigationSelection();
        ClearFilter(); // clear outgoing tab's filter before switching

        if (_active >= 0 && _active < _hosts.Count && _active != index)
        {
            _hosts[_active].SetItemCountMonitoringActive(false);
            _hosts[_active].Visible = false;
        }

        _active = index;
        var host = _hosts[index];
        _managedDetailsOverlaySuppressed = host.CurrentViewMode != 4;
        _lastActivePath = host.GetCurrentPath();
        _managedDetailsListView.NavigationPresentation.RetainForHostTransition(previousPath, host, ManagedDetailsEnabled);
        ResetSelectedSizeStatus(host);
        UpdateItemCountStatus(host,
            _itemCounts.TryGetValue(host, out DirectoryItemCount count) ? count : null);

        host.SetBounds(0, 0,
            Math.Max(1, _hostContainer.ClientSize.Width),
            Math.Max(1, _hostContainer.ClientSize.Height));
        host.Visible = true;
        host.CreateControl();
        // CreateControl skips children of a collapsed (hidden) pane. Its native
        // browser still needs a real parent HWND to finish serialized startup.
        if (!host.IsHandleCreated) _ = host.Handle;
        if (!_initialBrowserLaunchDeferred)
            host.LaunchExplorer();
        host.SetItemCountMonitoringActive(true);

        UpdateNetworkUnavailableOverlay(host);

        _pathBar.SetPath(host.GetCurrentPath());
        RefreshTabBar();
        ApplyManagedDetailsDisplaySettings();
        PositionExplorerCommandBand();
        PositionManagedDetailsView();
        RefreshManagedDetailsView(force: true);
        UpdateCommandBarToggles();
        UpdateArchivePresentation();
    }

    private void UpdateNetworkUnavailableOverlay(ExplorerHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (!ReferenceEquals(host, ActiveHost)) return;

        NetworkPathStatus status = host.NetworkStatus;
        bool show = status is NetworkPathStatus.Checking
            or NetworkPathStatus.Unavailable;
        // Keep the "Checking" cover (and its text) while the managed list loads.
        if (!show && _managedDetailsListView.NavigationPresentation.KeepsNetworkCover(host)) return;
        _networkUnavailableOverlay.Visible = show;
        if (!show) return;

        if (_filterBar.Visible)
            ClearFilter(restoreFocus: _hasFocusIndicator);

        _networkUnavailableMessage.Text = status switch
        {
            NetworkPathStatus.Unavailable when
                WslCopyPolicy.IsWslDestination(host.GetCurrentPath())
                => $"WSL network locations are currently not supported.\n{host.GetCurrentPath()}",
            NetworkPathStatus.Checking when ReferenceEquals(host, _networkRetryHost)
                => $"Retrying network location…\n{host.GetCurrentPath()}",
            NetworkPathStatus.Checking => "Checking network location…",
            _ => $"Network location unavailable.\n{host.GetCurrentPath()}\n\nPress F5 to try again.",
        };
        _managedDetailsListView.Visible = false;
        _filterListView.Visible = false;
        _explorerCommandBand.Visible = false;
        _networkUnavailableOverlay.BringToFront();
    }

    private void RefreshTabBar()
    {
        // Reuse buffers to eliminate allocations on every polling cycle (Issue #1)
        _tabPathsBuffer.Clear();
        _tabLabelsBuffer.Clear();

        for (int i = 0; i < _hosts.Count; i++)
        {
            var host = _hosts[i];
            string newPath = host.GetCurrentPath();
            _tabPathsBuffer.Add(newPath);

            string newLabel = _archives.TryGetValue(host, out ArchiveSession? session)
                ? Path.GetFileName(session.View.ArchivePath)
                : FolderLabel(newPath);
            _tabLabelsBuffer.Add(newLabel);
        }

        // Only call SetTabs if paths or labels have changed
        bool changed = _lastSetTabPaths?.Count != _tabPathsBuffer.Count
            || _lastSetTabLabels?.Count != _tabLabelsBuffer.Count;
        
        if (!changed && _lastSetTabPaths is not null)
        {
            for (int i = 0; i < _tabPathsBuffer.Count; i++)
            {
                if (!string.Equals(_lastSetTabPaths[i], _tabPathsBuffer[i], 
                    StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(_lastSetTabLabels![i], _tabLabelsBuffer[i], 
                    StringComparison.Ordinal))
                {
                    changed = true;
                    break;
                }
            }
        }

        if (changed)
        {
            _tabBar.SetTabs(_tabLabelsBuffer, _tabPathsBuffer, _active);
            // Cache the values for next comparison
            _lastSetTabPaths = new List<string>(_tabPathsBuffer);
            _lastSetTabLabels = new List<string>(_tabLabelsBuffer);
        }
    }

    private void ResizeAllHosts()
    {
        int w = Math.Max(1, _hostContainer.ClientSize.Width);
        int h = Math.Max(1, _hostContainer.ClientSize.Height);
        foreach (var host in _hosts)
            host.SetBounds(0, 0, w, h);
    }

    private bool IsManagedDetailsViewActive => _managedDetailsListView.Visible;

    private void UpdateItemCountStatus(ExplorerHost host, DirectoryItemCount? count)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (_quickArchiveCancellation is not null) return;
        _itemCountLabel.Text = ExplorerHost.IsNetworkPath(host.GetCurrentPath())
            ? "Network location — item count disabled"
            : count is { } value
            ? ExplorerHost.FormatItemCountStatus(value.FileCount, value.FolderCount)
            : "Counting…";
    }

    private void UpdateSelectedSizeStatus(ExplorerHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (!ReferenceEquals(host, ActiveHost)) return;

        if (ExplorerHost.IsNetworkPath(host.GetCurrentPath()))
        {
            if (!_selectedSizeNetworkDisabled || !ReferenceEquals(host, _selectedSizeHost))
            {
                CancelSelectedSizeCalculation();
                _selectedSizeHost = host;
                _selectedSizePaths = [];
                _selectedSizeNetworkDisabled = true;
                _selectedSizeLabel.Text = "Selected: —";
                _selectedSizeLabel.ToolTipText =
                    "Selected-size calculation is disabled on network locations";
            }
            return;
        }

        _selectedSizeNetworkDisabled = false;
        _selectedSizeLabel.ToolTipText =
            "Total size of the selected files and folder contents";
        string[] selectedPaths = GetSelectedPaths(host);

        if (ReferenceEquals(host, _selectedSizeHost)
            && (ReferenceEquals(_selectedSizePaths, selectedPaths)
                || _selectedSizePaths.SequenceEqual(selectedPaths, StringComparer.OrdinalIgnoreCase)))
        {
            _selectedSizePaths = selectedPaths;
            return;
        }

        CancelSelectedSizeCalculation();
        _selectedSizeHost = host;
        _selectedSizePaths = selectedPaths;
        int generation = ++_selectedSizeGeneration;

        if (selectedPaths.Length == 0)
        {
            _selectedSizeLabel.Text = "Selected: 0 files (0 B)";
            return;
        }

        _selectedSizeLabel.Text = $"Selected: {selectedPaths.Length} " +
            $"{(selectedPaths.Length == 1 ? "item" : "items")} (Calculating…)";
        var cancellation = new CancellationTokenSource();
        _selectedSizeCancellation = cancellation;
        _ = CalculateSelectedSizeAsync(host, selectedPaths, generation, cancellation);
    }

    private void InvalidateSelectionPaths()
    {
        _selectionPaths = null;
        _selectionPathsHost = null;
        _selectionPathsView = null;
    }

    private string[] GetSelectedPaths(ExplorerHost host)
    {
        if (_archives.ContainsKey(host)) return [];
        ListView? view = _filterListView.Visible ? _filterListView
            : IsManagedDetailsViewActive ? _managedDetailsListView : null;
        if (view is null) return host.GetSelectedFileSystemPathsSnapshot().ToArray();
        if (ReferenceEquals(host, _selectionPathsHost) && ReferenceEquals(view, _selectionPathsView)
            && _selectionPaths is { } cached) return cached;
        string[] selected;
        if (_filterListView.Visible)
        {
            // Enumerate once: indexing SelectedIndices repeatedly restarts the
            // native walk and stalls the UI when many filtered rows are selected.
            int count = _filterListView.SelectedIndices.Count;
            var paths = new List<string>(count);
            foreach (int index in _filterListView.SelectedIndices)
            {
                if (GetFilterPathAt(index) is { } path)
                    paths.Add(path);
            }
            selected = paths.ToArray();
        }
        else selected = _managedDetailsListView.SelectedPaths.ToArray();
        _selectionPathsHost = host;
        _selectionPathsView = view;
        return _selectionPaths = selected;
    }

    private async Task CalculateSelectedSizeAsync(
        ExplorerHost host,
        string[] paths,
        int generation,
        CancellationTokenSource cancellation)
    {
        bool gateEntered = false;
        try
        {
            await _selectedSizeGate.WaitAsync(cancellation.Token);
            gateEntered = true;
            SelectedSizeResult result = await Task.Run(
                () => SelectionSizeCalculator.Calculate(paths, cancellation.Token),
                cancellation.Token);

            if (cancellation.IsCancellationRequested
                || IsDisposed
                || Disposing
                || generation != _selectedSizeGeneration
                || !ReferenceEquals(host, ActiveHost))
                return;

            _selectedSizeLabel.Text = SelectionSizeCalculator.FormatSelection(result);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // A newer selection owns the status label now.
        }
        catch (Exception ex)
        {
            AppLog.Debug(ex, nameof(CalculateSelectedSizeAsync),
                "Could not calculate the selected-item size.");
            if (!IsDisposed
                && !Disposing
                && generation == _selectedSizeGeneration
                && ReferenceEquals(host, ActiveHost))
            {
                _selectedSizeLabel.Text = "Selected size: unavailable";
            }
        }
        finally
        {
            if (gateEntered) _selectedSizeGate.Release();
            if (ReferenceEquals(_selectedSizeCancellation, cancellation))
                _selectedSizeCancellation = null;
            cancellation.Dispose();
        }
    }

    private void ResetSelectedSizeStatus(ExplorerHost host)
    {
        CancelSelectedSizeCalculation();
        _selectedSizeHost = null;
        _selectedSizePaths = [];
        bool isNetworkPath = ExplorerHost.IsNetworkPath(host.GetCurrentPath());
        _selectedSizeNetworkDisabled = isNetworkPath;
        _selectedSizeLabel.Text = isNetworkPath
            ? "Selected: —"
            : "Selected: 0 files (0 B)";
        _selectedSizeLabel.ToolTipText = isNetworkPath
            ? "Selected-size calculation is disabled on network locations"
            : "Total size of the selected files and folder contents";
    }

    private void CancelSelectedSizeCalculation()
    {
        _selectedSizeCancellation?.Cancel();
        _selectedSizeCancellation = null;
        _selectedSizeGeneration++;
    }

    private void PositionExplorerCommandBand()
    {
        ExplorerHost? host = ActiveHost;
        if (_filterListView.Visible
            || host is null
            || !host.Visible
            || host.NetworkStatus is NetworkPathStatus.Checking
                or NetworkPathStatus.Unavailable)
        {
            _explorerCommandBand.Visible = false;
            _explorerCommandBandHost = null;
            return;
        }

        int dpi = Math.Max(96, host.DeviceDpi);
        int bandHeight;
        if (TryGetContentFileViewBounds(host, out Rectangle fileViewBounds)
            && fileViewBounds.Top > 0)
        {
            bandHeight = fileViewBounds.Top;
            _explorerCommandBandHost = host;
            _explorerCommandBandHeight = bandHeight;
            _explorerCommandBandDpi = dpi;
        }
        else if (ReferenceEquals(host, _explorerCommandBandHost))
        {
            // The Shell destroys/replaces its file view on navigation. Keep
            // covering its light legacy toolbar until the new bounds arrive.
            bandHeight = (int)Math.Round(_explorerCommandBandHeight
                * (double)dpi / _explorerCommandBandDpi);
        }
        else
        {
            _explorerCommandBand.Visible = false;
            return;
        }

        Point hostLocation = _hostContainer.PointToClient(host.PointToScreen(Point.Empty));
        bandHeight = Math.Max(1, Math.Min(bandHeight, host.ClientSize.Height));
        _explorerCommandBand.ApplyDpi(dpi, bandHeight);
        _explorerCommandBand.Bounds = new Rectangle(
            hostLocation.X,
            hostLocation.Y,
            Math.Max(1, host.ClientSize.Width),
            Math.Max(1, bandHeight));
        _explorerCommandBand.Visible = true;
        EnsureOverlayAboveHost(_explorerCommandBand, host);
    }

    private bool ManagedDetailsEnabled => !_managedDetailsOverlaySuppressed && !_filterListView.Visible;

    private void PositionManagedDetailsView()
    {
        _managedSelectionOwner?.SetManagedFileListActive(false);
        _managedSelectionOwner = null;
        // Navigation-pane changes also alter which native controls are reachable.
        UpdateKeyboardTabStops();
        ExplorerHost? host = ActiveHost;
        var presentation = _managedDetailsListView.NavigationPresentation;
        if (!ReferenceEquals(host, _navigationFocusRestoration?.Host) || !ManagedDetailsEnabled)
            CancelNavigationFocusRestoration();
        if (host is null || !presentation.CanShowForHost(host, ManagedDetailsEnabled)
            || !TryGetContentFileViewBounds(host, out Rectangle nativeBounds))
        {
            bool retainFocus = host is not null && ManagedDetailsEnabled
                && _managedDetailsListView.ContainsFocus;
            _managedDetailsListView.Visible = false;
            if (retainFocus)
            {
                CancelNavigationFocusRestoration();
                _navigationFocusRestoration = new(this, host!);
                _navigationFocusRestoration.Register();
            }
            UpdateInitialFileListPresentation();
            _networkUnavailableOverlay.Visible = presentation.CompleteLayout(host, ManagedDetailsEnabled);
            return;
        }

        Point screenLocation = host.PointToScreen(nativeBounds.Location);
        Point overlayLocation = _hostContainer.PointToClient(screenLocation);
        _managedDetailsListView.Bounds = new Rectangle(overlayLocation, nativeBounds.Size);
        _managedDetailsListView.Visible = true;
        host.SetManagedFileListActive(true);
        _managedSelectionOwner = host;
        EnsureOverlayAboveHost(_managedDetailsListView, host);
        _navigationFocusRestoration?.Restore();
        CancelNavigationFocusRestoration();
        UpdateInitialFileListPresentation();
        _networkUnavailableOverlay.Visible = presentation.CompleteLayout(host, ManagedDetailsEnabled);
    }

    private static void EnsureOverlayAboveHost(Control overlay, ExplorerHost host)
    {
        // The list's scrollbar is a sibling above the list. Bringing the list
        // to the front on every poll covers that surface, which then has to
        // raise itself again. Only repair the order relative to the browser.
        if (overlay.Parent is not { } parent || !ReferenceEquals(host.Parent, parent)) return;
        int hostIndex = parent.Controls.GetChildIndex(host);
        if (parent.Controls.GetChildIndex(overlay) > hostIndex)
            parent.Controls.SetChildIndex(overlay, hostIndex);
    }

    private void UpdateInitialFileListPresentation()
    {
        if (!IsInitialLoading) return;
        PositionInitialLoadingOverlay();
        bool rowsVisible = _managedDetailsListView.Visible;
        _initialLoadingOverlay.Visible = !rowsVisible;
        if (!rowsVisible || _initialFileListPresented) return;
        _initialFileListPresented = true;
        InitialFileListPresented?.Invoke(this, EventArgs.Empty);
    }

    private bool TryGetContentFileViewBounds(ExplorerHost host, out Rectangle bounds)
    {
        if (host.TryGetResponsiveFileViewBounds(out bounds))
        {
            _lastManagedFileViewBounds = bounds;
            _lastManagedFileViewHost = host;
            _lastManagedHostSize = host.ClientSize;
            _lastManagedNavigationVisible = host.IsNavPaneVisible;
            if (host.IsNavPaneVisible && bounds.Left > 0)
                StartupContentLayout = ExplorerContentLayout.FromFileViewBounds(bounds, host.DeviceDpi);
            return true;
        }

        if (_managedDetailsListView.HasNavigationPresentation(host.GetCurrentPathForPolling())
            && ReferenceEquals(host, _lastManagedFileViewHost) && host.ClientSize == _lastManagedHostSize
            && host.IsNavPaneVisible == _lastManagedNavigationVisible)
        {
            bounds = _lastManagedFileViewBounds;
            return bounds.Width > 0 && bounds.Height > 0;
        }

        if (!IsInitialLoading || ExplorerHost.IsNetworkPath(host.GetCurrentPathForPolling()))
            return false;

        bounds = StartupContentLayout.GetFileViewBounds(
            host.ClientSize, host.DeviceDpi, host.IsNavPaneVisible);
        return bounds.Width > 0 && bounds.Height > 0;
    }

    private void PositionInitialLoadingOverlay()
    {
        // Neither the prepared rows nor the loading message should cover the
        // navigation tree while Windows is still creating/populating it.
        if (IsInitialLoading && ActiveHost is { Visible: true } host
            && TryGetContentFileViewBounds(host, out Rectangle bounds))
        {
            _initialLoadingOverlay.Bounds = new Rectangle(
                PointToClient(host.PointToScreen(bounds.Location)), bounds.Size);
        }
        else
        {
            _initialLoadingOverlay.Bounds = _content.Bounds;
        }
    }

    private void RefreshManagedDetailsView(bool force = false)
    {
        if (IsBrowsingArchive) return;
        if (ActiveHost is not { } host) return;

        string path = host.GetCurrentPath();
        bool isNetworkPath = ExplorerHost.IsNetworkPath(path);
        // A server root lists shares through the native Shell view. The managed
        // file list enumerates filesystem directories and cannot represent it.
        // All filesystem Details views use the same row metrics and per-tab
        // Compact setting, independently of the folders-first sorting choice.
        if (isNetworkPath && (NetworkPathAvailability.IsUncServerRoot(path)
            || host.NetworkStatus != NetworkPathStatus.Available
            || _managedDetailsOverlaySuppressed))
        {
            ++_networkManagedColumnsGeneration;
            _managedDetailsPath = string.Empty;
            _managedDetailsListView.Visible = false;
            _managedDetailsListView.CancelDirectoryLoad();
            return;
        }
        if (!isNetworkPath && !Path.IsPathFullyQualified(path))
        {
            ++_networkManagedColumnsGeneration;
            _managedDetailsPath = string.Empty;
            _managedDetailsListView.Visible = false;
            _managedDetailsListView.CancelDirectoryLoad();
            return;
        }

        if (_pendingParentNavigationSelection is { } selection
            && ExplorerHost.PathsReferToSameFolder(selection.FolderPath, path))
        {
            _pendingParentNavigationSelection = null;
            _managedDetailsListView.SelectAfterNavigation(selection.FolderPath, selection.ItemPath);
        }

        if (!force && string.Equals(path, _managedDetailsPath, StringComparison.OrdinalIgnoreCase))
            return;

        _managedDetailsPath = path;
        if (isNetworkPath)
        {
            if (_usingNetworkManagedColumns && ReferenceEquals(host, _networkManagedHost)
                && string.Equals(path, _networkManagedPath, StringComparison.OrdinalIgnoreCase))
            {
                _managedDetailsListView.Reload(host.HiddenItemsVisible);
                return;
            }
            _ = ShowNetworkManagedDetailsAsync(host, path);
            return;
        }

        ++_networkManagedColumnsGeneration;
        if (_usingNetworkManagedColumns)
        {
            _managedDetailsListView.SetVisibleColumns(_localManagedColumns);
            _managedDetailsListView.SetColumnDisplayOrder(_localManagedColumnOrder);
            _usingNetworkManagedColumns = false;
        }
        _managedDetailsListView.ShowDirectory(path, host.HiddenItemsVisible);
    }

    private async Task ShowNetworkManagedDetailsAsync(
        ExplorerHost host, string path)
    {
        int generation = ++_networkManagedColumnsGeneration;
        IReadOnlyList<ExplorerShellColumn> nativeColumns;
        try
        {
            nativeColumns = await host.GetVisibleShellColumnsAsync();
        }
        catch (Exception ex)
        {
            AppLog.Debug(ex, nameof(ShowNetworkManagedDetailsAsync));
            nativeColumns = [];
        }

        NativeMethods.SORTCOLUMN? nativeSort = null;
        if (nativeColumns.Count > 0)
        {
            try { nativeSort = await host.GetCurrentShellSortColumnAsync(); }
            catch (Exception ex)
            {
                AppLog.Debug(ex, nameof(ShowNetworkManagedDetailsAsync));
            }
        }

        if (IsDisposed || Disposing) return;
        if (InvokeRequired)
        {
            try
            {
                BeginInvoke((MethodInvoker)(() => ApplyNetworkManagedDetails(
                    host, path, generation, nativeColumns, nativeSort)));
            }
            catch (InvalidOperationException ex)
            {
                AppLog.Debug(ex, nameof(ShowNetworkManagedDetailsAsync),
                    "The pane closed while its network columns were loading.");
            }
            return;
        }
        ApplyNetworkManagedDetails(host, path, generation, nativeColumns, nativeSort);
    }

    private void ApplyNetworkManagedDetails(ExplorerHost host, string path,
        int generation, IReadOnlyList<ExplorerShellColumn> nativeColumns,
        NativeMethods.SORTCOLUMN? nativeSort)
    {
        if (IsDisposed || Disposing
            || generation != _networkManagedColumnsGeneration
            || !ReferenceEquals(host, ActiveHost)
            || _managedDetailsOverlaySuppressed
            || host.NetworkStatus != NetworkPathStatus.Available
            || !string.Equals(path, host.GetCurrentPath(),
                StringComparison.OrdinalIgnoreCase))
            return;

        if (nativeColumns.Count > 0)
        {
            IReadOnlyList<ManagedDetailsListView.ColumnDefinition> columns =
                MapNativeFilterColumns(nativeColumns, host.DeviceDpi);
            bool enteringNetworkView = !_usingNetworkManagedColumns;
            _usingNetworkManagedColumns = true;
            _managedDetailsListView.SetVisibleColumns(columns);
            if (enteringNetworkView)
                _managedDetailsListView.SetColumnDisplayOrder(
                    columns.Select(static column => column.Id).ToArray());
            if (nativeSort is { } sort)
            {
                int sortIndex = Enumerable.Range(0, nativeColumns.Count)
                    .FirstOrDefault(index =>
                        nativeColumns[index].Key.Equals(sort.propkey), -1);
                if (sortIndex >= 0)
                    _managedDetailsListView.SetSortState(
                        GetManagedColumnId(nativeColumns[sortIndex]), sort.direction >= 0);
            }
        }
        _networkManagedHost = host;
        _networkManagedPath = path;
        _managedDetailsListView.ShowDirectory(path, host.HiddenItemsVisible);
    }

    private void ScheduleManagedDetailsRefresh()
    {
        _managedDetailsRefreshTimer.Stop();
        _managedDetailsRefreshTimer.Start();
    }

    private void FocusActiveFileView()
    {
        if (ActiveArchive is { } archive) { archive.FocusList(); return; }
        if (ActiveHost?.NetworkStatus is NetworkPathStatus.Checking
            or NetworkPathStatus.Unavailable)
        {
            _networkUnavailableOverlay.Focus();
            return;
        }
        if (IsManagedDetailsViewActive)
            _managedDetailsListView.Focus();
        else
            ActiveHost?.FocusShellView();
    }

    internal void FocusPaneContent()
    {
        if (!Visible || !Enabled) return;
        if (ActiveArchive is { } archive) { archive.FocusList(); return; }
        if (IsInitialLoading || ActiveHost is null)
            _commandBar.Select();
        else if (_filterListView.Visible)
            _filterListView.Focus();
        else if (_networkUnavailableOverlay.Visible)
            _networkUnavailableOverlay.Focus();
        else if (IsManagedDetailsViewActive)
            _managedDetailsListView.Focus();
        else
            ActiveHost.FocusFromTab(navigationTree: false);
    }

    private void OpenActiveSelection()
    {
        if (ActiveArchive is { } archive) { archive.OpenSelection(); return; }
        if (ActiveHost?.GetNavigationCommandSelectionSnapshot() is { } navigation)
        {
            if (navigation.Paths.FirstOrDefault() is { } path)
                NavigateTo(path);
            return;
        }
        if (_filterListView.Visible || IsManagedDetailsViewActive)
        {
            string[] selectedPaths = ActiveHost is { } host
                ? GetSelectedPaths(host).ToArray() : [];
            if (selectedPaths.Length > 0)
                OpenFileContextPaths(selectedPaths);
        }
        else
        {
            ActiveHost?.OpenSelection();
        }

        FocusActiveFileView();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ScaleFilterControls();
        UpdateFilterIconSize();
        _explorerCommandBand.ApplyDpi(DeviceDpi);
        if (!NativeMethods.AddClipboardFormatListener(Handle))
            AppLog.Debug(null, nameof(OnHandleCreated),
                "Clipboard notifications unavailable; command state will refresh during polling.");
        RefreshCommandAvailability();
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        NativeMethods.RemoveClipboardFormatListener(Handle);
        base.OnHandleDestroyed(e);
    }

    protected override void WndProc(ref Message message)
    {
        base.WndProc(ref message);
        if (message.Msg == 0x031D /* WM_CLIPBOARDUPDATE */)
            RefreshCommandAvailability();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        Padding = GetFocusBorderPadding();
        ScaleFilterControls();
        UpdateFilterIconSize();
        _explorerCommandBand.ApplyDpi(DeviceDpi);
        PositionExplorerCommandBand();
        FitFilterColumnContents();
    }

    private void UpdateFilterIconSize()
    {
        int size = LogicalToDeviceUnits(20);
        if (_filterIcons.ImageSize == new Size(size, size)) return;

        _filterIcons.Images.Clear();
        _filterIconIndexes.Clear();
        _filterVirtualItemCache.Clear();
        _filterIcons.ImageSize = new Size(size, size);
        _filterListView.Invalidate();
    }

    // ── Filter bar ────────────────────────────────────────────────────────────

    private void OnFilterCharInput(object? sender, char c)
    {
        // Early rows can be read and selected while the Shell is starting, but
        // filter placement still depends on its final file-view bounds.
        if (IsInitialLoading) return;
        // First printable char from ExplorerHost's key interceptor while the file list
        // has focus. Pre-populate the TextBox, then hand focus to it so the user can
        // keep typing naturally without further interception.
        _filterTextBox.TextChanged -= OnFilterTextBoxChanged;
        _filterTextBox.Text = _filterText + c;
        _filterTextBox.TextChanged += OnFilterTextBoxChanged;

        _filterText = _filterTextBox.Text;
        _filterTextBox.SelectionStart = _filterText.Length;
        _filterTextBox.Focus();

        if (ActiveHost != null) ActiveHost.IsFiltering = true;
        ShowFilterOverlay();
        RestartFilterDebounce();
    }

    private void OnFilterBackspaceTyped(object? sender, EventArgs e)
    {
        if (_filterText.Length == 0) return;
        _filterTextBox.TextChanged -= OnFilterTextBoxChanged;
        _filterTextBox.Text = _filterText[..^1];
        _filterTextBox.TextChanged += OnFilterTextBoxChanged;
        _filterText = _filterTextBox.Text;
        if (_filterText.Length == 0) { ClearFilter(); return; }
        ShowFilterOverlay();
        RestartFilterDebounce();
    }

    private void OnFilterTextBoxChanged(object? sender, EventArgs e)
    {
        _filterText = _filterTextBox.Text;
        if (string.IsNullOrEmpty(_filterText)) { ClearFilter(); return; }
        if (ActiveHost != null) ActiveHost.IsFiltering = true;
        ShowFilterOverlay();
        RestartFilterDebounce();
    }

    private void OnFilterTextBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (TryDeleteFilteredSelection(e))
        {
            e.SuppressKeyPress = true;
        }
        else if (e.KeyCode == Keys.F2 && e.Modifiers == Keys.None)
        {
            BeginFilterRename();
            e.SuppressKeyPress = true;
        }
        else if (IsFilterQuickLookShortcut(e.KeyCode, e.Modifiers))
        {
            ExitFilterAndOpenQuickLook();
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
        else if (e.KeyCode == Keys.Escape)
        {
            ClearFilter();
            e.Handled = true;
        }
    }

    private void OnFilterListKeyPress(object? sender, KeyPressEventArgs e)
    {
        if (e.KeyChar >= 0x20 && e.KeyChar != 0x7F)
        {
            OnFilterCharInput(sender, e.KeyChar);
            e.Handled = true;
        }
    }

    private void OnFilterListKeyDown(object? sender, KeyEventArgs e)
    {
        UseFileListCommandSelection();
        if (TryDeleteFilteredSelection(e))
        {
            e.SuppressKeyPress = true;
        }
        else if (e.KeyCode == Keys.F2 && e.Modifiers == Keys.None)
        {
            BeginFilterRename();
            e.SuppressKeyPress = true;
        }
        else if (IsFilterQuickLookShortcut(e.KeyCode, e.Modifiers))
        {
            ExitFilterAndOpenQuickLook();
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
        else if (e.KeyCode == Keys.Escape)
        {
            ClearFilter();
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Back && !e.Control && !e.Alt)
        {
            OnFilterBackspaceTyped(sender, EventArgs.Empty);
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Return)
        {
            OnFilterListDoubleClick(sender, EventArgs.Empty);
            e.Handled = true;
        }
    }

    private void OnFilterItemDrag(object? sender, ItemDragEventArgs e)
    {
        if (ActiveHost is not { } host) return;

        string[] paths = GetSelectedPaths(host).ToArray();
        if (paths.Length == 0 && e.Item is ListViewItem item
            && GetFilterPathAt(item.Index) is { } path)
            paths = [path];
        if (paths.Length == 0) return;

        var fileDropList = new StringCollection();
        fileDropList.AddRange(paths);
        var data = new DataObject();
        data.SetFileDropList(fileDropList);
        try
        {
            _filterListView.DoDragDrop(data,
                DragDropEffects.Copy | DragDropEffects.Move);
        }
        finally
        {
            _filterDragFeedbackWindow.HideFeedback();
        }
    }

    private void OnFilterDragEnter(object? sender, DragEventArgs e) =>
        UpdateFilterDragFeedback(e);

    private void OnFilterDragOver(object? sender, DragEventArgs e) =>
        UpdateFilterDragFeedback(e);

    private void OnFilterDragLeave(object? sender, EventArgs e) =>
        _filterDragFeedbackWindow.HideFeedback();

    private void UpdateFilterDragFeedback(DragEventArgs e)
    {
        if (!TryResolveFilterDrop(e, out _, out string destination,
                out DragDropEffects effect))
        {
            e.Effect = DragDropEffects.None;
            _filterDragFeedbackWindow.HideFeedback();
            return;
        }

        e.Effect = effect;
        string destinationName = FolderLabel(destination);
        if (e.Data is not null)
            ManagedDetailsListView.SetDropDescription(
                e.Data, effect, destinationName);
        _filterDragFeedbackWindow.ShowFeedback(
            new Point(e.X, e.Y), effect, destinationName);
    }

    private void OnFilterDragDrop(object? sender, DragEventArgs e)
    {
        _filterDragFeedbackWindow.HideFeedback();
        if (ArchiveDragData.Read(e.Data) is { } selection && ActiveHost is { } host)
        {
            string folder = GetFilterDropDestination(_filterListView.PointToClient(new Point(e.X, e.Y)), host.GetCurrentPath());
            e.Effect = ArchiveDragData.ChooseEffect(e.AllowedEffect, e.KeyState, folder);
            if (e.Effect != DragDropEffects.None) OnArchiveDropRequested(this, new(selection, folder));
            return;
        }
        if (!TryResolveFilterDrop(e, out string[] paths,
                out string destination, out DragDropEffects effect))
        {
            e.Effect = DragDropEffects.None;
            return;
        }

        e.Effect = effect;
        OperationManager.Current?.Start(
            effect == DragDropEffects.Move
                ? FileOperationKind.Move : FileOperationKind.Copy,
            paths, destination);
    }

    private bool TryResolveFilterDrop(DragEventArgs e,
        out string[] paths, out string destination,
        out DragDropEffects effect)
    {
        paths = [];
        destination = string.Empty;
        effect = DragDropEffects.None;
        if (_filterListView.Visible && ActiveHost is { } archiveHost && ArchiveDragData.Read(e.Data) is not null)
        {
            destination = GetFilterDropDestination(_filterListView.PointToClient(new Point(e.X, e.Y)), archiveHost.GetCurrentPath());
            effect = ArchiveDragData.ChooseEffect(e.AllowedEffect, e.KeyState, destination);
            return effect != DragDropEffects.None;
        }
        if (!_filterListView.Visible || ActiveHost is not { } host
            || e.Data?.GetData(DataFormats.FileDrop) is not string[] sourcePaths
            || sourcePaths.Length == 0)
            return false;

        paths = sourcePaths;
        destination = GetFilterDropDestination(
            _filterListView.PointToClient(new Point(e.X, e.Y)),
            host.GetCurrentPath());
        if (string.IsNullOrWhiteSpace(destination)) return false;

        effect = ManagedDetailsListView.ChooseDropEffect(
            e.AllowedEffect, e.KeyState, paths, destination);
        return effect != DragDropEffects.None
            && (effect != DragDropEffects.Move
                || !ManagedDetailsListView.IsRedundantMove(paths, destination));
    }

    private string GetFilterDropDestination(Point clientPoint,
        string currentFolder)
    {
        int index = _filterListView.HitTest(clientPoint).Item?.Index ?? -1;
        return index >= 0 && index < _filterItems.Count
            && _filterItems[index].IsDirectory
                ? _filterItems[index].FullPath
                : currentFolder;
    }

    private bool TryDeleteFilteredSelection(KeyEventArgs e)
    {
        if (e.KeyCode != Keys.Delete
            || e.Modifiers is not (Keys.Control or (Keys.Control | Keys.Shift))
            || ActiveHost is not { } host)
            return false;

        IReadOnlyList<string> paths = GetSelectedPaths(host);
        if (paths.Count == 0) return false;

        FileOperationKind kind = e.Shift
            ? FileOperationKind.DeletePermanently
            : FileOperationKind.Delete;
        OperationManager.Current?.Start(kind, paths);
        return true;
    }

    private void OnFilterListDoubleClick(object? sender, EventArgs e)
    {
        if (_filterListView.SelectedIndices.Count == 0) return;
        string? path = GetFilterPathAt(_filterListView.SelectedIndices[0]);
        if (path == null) return;

        ExplorerHost? host = ActiveHost;
        bool isDirectory = Directory.Exists(path);
        if (!isDirectory && File.Exists(path))
            host?.SelectItemPath(path);
        ClearFilter();

        if (!isDirectory && TryOpenArchive(path)) return;
        if (isDirectory)
            host?.NavigateTo(path);
        else if (File.Exists(path))
        {
            try { using Process? process = Process.Start(FileLaunch.CreateStartInfo(path)); }
            catch (Exception ex)
            {
                AppLog.Warn(ex, "Open file",
                    $"Could not open \"{Path.GetFileName(path)}\".");
            }
        }
    }

    private void OnFilterListMouseDown(object? sender, MouseEventArgs e)
    {
        UseFileListCommandSelection();
        FocusReceived?.Invoke(this, EventArgs.Empty);
        if (e.Button != MouseButtons.Right) return;
        var hit = _filterListView.HitTest(e.Location);
        if (hit.Item == null) return;
        hit.Item.Selected = true;
        hit.Item.Focused  = true;
        string? path = GetFilterPathAt(hit.Item.Index);
        if (path == null) return;
        ShowShellContextMenu([path], _filterListView, e.Location,
            allowInlineRename: false, renameAction: BeginFilterRename);
    }

    private void OnFilterListMouseMove(object? sender, MouseEventArgs e) =>
        SetHoveredFilterItem(_filterListView.HitTest(e.Location).Item?.Index ?? -1);

    private void OnFilterListMouseLeave(object? sender, EventArgs e) =>
        SetHoveredFilterItem(-1);

    private void SetHoveredFilterItem(int itemIndex)
    {
        if (_hoveredFilterItemIndex == itemIndex) return;

        int previousIndex = _hoveredFilterItemIndex;
        _hoveredFilterItemIndex = itemIndex;
        RedrawFilterItem(previousIndex);
        RedrawFilterItem(itemIndex);
    }

    private void OnFilterListDrawColumnHeader(object? sender,
        DrawListViewColumnHeaderEventArgs e)
    {
        using var brush = new SolidBrush(ThemeManager.Surface);
        using var pen = new Pen(ThemeManager.Border);
        e.Graphics.FillRectangle(brush, e.Bounds);
        if (_filterListView.DragFeedback.IsDraggingColumn(e.ColumnIndex)) return;
        ListViewColumnSeparator.Draw(_filterListView, e.Graphics, e.Bounds);
        e.Graphics.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1,
            e.Bounds.Right, e.Bounds.Bottom - 1);
        var textBounds = Rectangle.Inflate(e.Bounds, -LogicalToDeviceUnits(6), 0);
        if (e.ColumnIndex == _filterSortColumn)
            textBounds = ListViewSortIndicator.Draw(e.Graphics, e.Bounds,
                textBounds, _filterListView.DeviceDpi, _filterSortAscending);

        TextRenderer.DrawText(e.Graphics, e.Header?.Text ?? string.Empty, _filterListView.Font,
            textBounds, ThemeManager.Text,
            GetFilterListTextFlags(e.Header?.TextAlign ?? HorizontalAlignment.Left));
    }

    private void OnFilterListColumnClick(object? sender, ColumnClickEventArgs e)
    {
        if (e.Column < 0 || e.Column >= _filterListView.Columns.Count)
            return;

        _filterSortAscending = e.Column == _filterSortColumn
            ? !_filterSortAscending
            : true;
        _filterSortColumn = e.Column;
        ResortFilterItemsPreservingSelection();
    }

    private void ResortFilterItemsPreservingSelection()
    {
        if (_filterItems.Count >= ManagedDetailsListView.AsyncPopulateThreshold)
        {
            _ = ResortFilterItemsAsync();
            return;
        }
        PublishResortedFilterItems(SortFilterItems(_filterItems));
    }

    private void PublishResortedFilterItems(IReadOnlyList<FilterItemData> sorted)
    {
        var selectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (int index in _filterListView.SelectedIndices)
        {
            if (GetFilterPathAt(index) is { } path)
                selectedPaths.Add(path);
        }
        string? focusedPath = GetFilterPathAt(_filterListView.FocusedItem?.Index ?? -1);

        BindFilterItems(sorted);

        if (selectedPaths.Count == 0 && focusedPath is null) return;
        for (int index = 0; index < _filterItems.Count; index++)
        {
            string path = _filterItems[index].FullPath;
            if (selectedPaths.Contains(path))
                _filterListView.Items[index].Selected = true;
            if (string.Equals(path, focusedPath, StringComparison.OrdinalIgnoreCase))
                _filterListView.Items[index].Focused = true;
        }
        _filterListView.Invalidate(true);
    }

    private void OnFilterListDrawItem(object? sender, DrawListViewItemEventArgs e)
    {
        ListViewItem? item = e.Item;
        if (item is null) return;

        ListViewRowBackground.DrawTrailingArea(_filterListView, e.Graphics, e.Bounds,
            GetFilterItemBackColor(item));
    }

    private void OnFilterListDrawSubItem(object? sender, DrawListViewSubItemEventArgs e)
    {
        ListViewItem? item = e.Item;
        if (item is null) return;

        Color background = GetFilterItemBackColor(item);
        Color text = item.Selected && _hasFocusIndicator
            ? ThemeManager.ActiveSelectionText
            : item.Selected ? ThemeManager.InactiveSelectionText
                : ThemeManager.FileItemText(item.Index >= 0 && item.Index < _filterItems.Count
                    ? _filterItems[item.Index].Attributes : FileAttributes.Normal);
        using var brush = new SolidBrush(background);
        e.Graphics.FillRectangle(brush, e.Bounds);
        Rectangle textBounds = Rectangle.Inflate(e.Bounds,
            -LogicalToDeviceUnits(6), 0);
        if (e.ColumnIndex == 0 && item.ImageIndex >= 0
            && item.ImageIndex < _filterIcons.Images.Count)
        {
            int iconX = textBounds.Left;
            int iconY = e.Bounds.Top
                + Math.Max(0, (e.Bounds.Height - _filterIcons.ImageSize.Height) / 2);
            _filterIcons.Draw(e.Graphics, iconX, iconY, item.ImageIndex);
            int textX = iconX + _filterIcons.ImageSize.Width
                + LogicalToDeviceUnits(4);
            textBounds = new Rectangle(textX, e.Bounds.Top,
                Math.Max(1, e.Bounds.Right - LogicalToDeviceUnits(6) - textX),
                e.Bounds.Height);
        }
        TextRenderer.DrawText(e.Graphics, e.SubItem?.Text ?? string.Empty, _filterListView.Font,
            textBounds, text,
            GetFilterListTextFlags(e.Header?.TextAlign ?? HorizontalAlignment.Left));

        ListViewColumnSeparator.Draw(_filterListView, e.Graphics, e.Bounds);

        // Windows can repaint a cell without requesting DrawItem again.
        if (e.Header?.DisplayIndex == _filterListView.Columns.Count - 1)
            ListViewRowBackground.DrawTrailingArea(_filterListView, e.Graphics, e.Bounds, background);

        if (item.Selected && item.Focused)
        {
            var focusBounds = new Rectangle(1, e.Bounds.Top,
                Math.Max(1, _filterListView.ClientSize.Width - 2), e.Bounds.Height);
            GraphicsState state = e.Graphics.Save();
            e.Graphics.SetClip(e.Bounds, CombineMode.Intersect);
            ControlPaint.DrawFocusRectangle(e.Graphics, focusBounds, text, background);
            e.Graphics.Restore(state);
        }
    }

    internal static bool IsFilterQuickLookShortcut(Keys keyCode, Keys modifiers) =>
        keyCode == Keys.Space && modifiers == Keys.Control;

    private void ExitFilterAndOpenQuickLook()
    {
        string? selectedPath = GetSelectedFilterPath();
        ClearFilter();

        if (selectedPath is null) return;
        ActiveHost?.SelectItemPath(selectedPath);
        OnFilePreviewRequested(this, selectedPath);
    }

    private string? GetSelectedFilterPath()
    {
        if (_filterListView.SelectedIndices.Count > 0)
            return GetFilterPathAt(_filterListView.SelectedIndices[0]);

        return GetFilterPathAt(_filterListView.FocusedItem?.Index ?? -1);
    }

    private string? GetSelectedPathForPreview()
    {
        if (_filterListView.Visible)
            return GetSelectedFilterPath();

        if (IsManagedDetailsViewActive)
            return _managedDetailsListView.SelectedPath;

        return ActiveHost?.GetSelectedItemPathSnapshot();
    }

    private Color GetFilterItemBackColor(ListViewItem item) => item.Selected
        ? _hasFocusIndicator ? ThemeManager.ActiveSelection : ThemeManager.InactiveSelection
        : item.Index == _hoveredFilterItemIndex
            ? ThemeManager.AccentHover
            : ThemeManager.Window;

    private static TextFormatFlags GetFilterListTextFlags(HorizontalAlignment alignment)
    {
        TextFormatFlags flags = TextFormatFlags.VerticalCenter
                                | TextFormatFlags.SingleLine
                                | TextFormatFlags.EndEllipsis;
        return alignment switch
        {
            HorizontalAlignment.Center => flags | TextFormatFlags.HorizontalCenter,
            HorizontalAlignment.Right  => flags | TextFormatFlags.Right,
            _                          => flags | TextFormatFlags.Left,
        };
    }

    private void RedrawFilterItem(int itemIndex)
    {
        if (!_filterListView.IsHandleCreated
            || itemIndex < 0
            || itemIndex >= _filterListView.VirtualListSize)
            return;

        _filterListView.RedrawItems(itemIndex, itemIndex, invalidateOnly: true);
        ListViewRowBackground.InvalidateRows(_filterListView, itemIndex, itemIndex);
    }

    internal void ShowSearchResultContextMenu(IReadOnlyList<string> paths, Control control,
        Point clientPoint, Action renameAction) => ShowShellContextMenu(paths, control, clientPoint,
            allowInlineRename: false, renameAction: renameAction, externalSelection: true);

    private void ShowShellContextMenu(IReadOnlyList<string> paths, Control control,
        Point clientPt, bool allowInlineRename, Action? renameAction = null,
        bool navigationContext = false, bool externalSelection = false)
    {
        UseShellItemContextMenu(paths, control, (contextMenu, selectedPaths) =>
        {
            Point screen = control.PointToScreen(clientPt);
            IntPtr ownerWindow = control.FindForm()?.Handle ?? control.Handle;
            ExplorerHost? activeHost = ActiveHost;
            string? quickAccessFolder = selectedPaths.Length == 1
                && Directory.Exists(selectedPaths[0])
                    ? selectedPaths[0]
                    : null;
            string? favoriteFile = selectedPaths.Length == 1
                && File.Exists(selectedPaths[0])
                    ? selectedPaths[0]
                    : null;
            string? pinnablePath = quickAccessFolder ?? favoriteFile;
            bool isPinned = pinnablePath is not null
                && QuickAccessService.IsPinned(pinnablePath);
            // Use the complete Windows Shell menu for both files and folders.
            // Keep the application-owned action strip, but leave every command
            // supplied by Windows and installed applications available below it.
            using var shellMenuIcons = new NativeMenuIconSet(control.DeviceDpi);
            ShellContextMenu.Show(contextMenu, ownerWindow, screen,
                customizeMenu: menu =>
                {
                    if (quickAccessFolder is not null)
                        AddQuickAccessMenuCommand(menu, isPinned);
                    else if (favoriteFile is not null)
                        AddFavoriteMenuCommand(menu, isPinned);
                    if (selectedPaths.Length == 1)
                        AddCreateShortcutMenuCommand(menu);
                    if (!externalSelection) AddOppositePaneMenuCommands(menu);
                    ArchiveCompressionMenu.AddTo(menu);
                    EnsureCopyAsPathShortcutLabels(menu);
                    ShellContextMenu.OrderCommonFileCommands(menu);
                    PopulateFolderMenuIcons(menu, shellMenuIcons);
                },
                executeCustomCommand: commandId =>
                {
                    if (ArchiveCompressionMenu.TryResolve((uint)commandId, out ArchiveCreationFormat format, out bool additionalOptions))
                        return RequestCreateArchive(selectedPaths, format, additionalOptions,
                            externalSelection || navigationContext ? null : activeHost?.GetCurrentPath());
                    return (uint)commandId switch
                    {
                        QuickAccessMenuCommandId when pinnablePath is not null =>
                            SetQuickAccessPinned(pinnablePath, !isPinned),
                        CreateShortcutMenuCommandId when selectedPaths.Length == 1 =>
                            RequestCreateShortcut(selectedPaths[0]),
                        CopyToOtherPaneMenuCommandId when !externalSelection =>
                            RequestTransferToOtherPane(
                                FileOperationKind.Copy, selectedPaths),
                        MoveToOtherPaneMenuCommandId when !externalSelection =>
                            RequestTransferToOtherPane(
                                FileOperationKind.Move, selectedPaths),
                        _ => false,
                    };
                },
                executeCanonicalCommand: canonicalVerb =>
                    TryRequestArchiveExtraction(canonicalVerb, selectedPaths)
                    || TryCopyContextMenuPaths(canonicalVerb, selectedPaths)
                    || (canonicalVerb.Equals("delete",
                            StringComparison.OrdinalIgnoreCase)
                        && ExecuteFileContextCommand(ShellContextCommand.Delete,
                            selectedPaths, allowInlineRename, renameAction,
                            navigationContext))
                    || TryOpenShellItemInCurrentPane(canonicalVerb, selectedPaths)
                    || (!externalSelection && ShellContextMenu.CanUseLiveSelectionContext(
                            selectedPaths.Length, canonicalVerb)
                        && activeHost is not null
                        && activeHost.TryInvokeSelectedShellCommand(
                            selectedPaths[0], canonicalVerb, screen)),
                executeCommandBarCommand: command => ExecuteFileContextCommand(
                    command, selectedPaths, allowInlineRename, renameAction,
                    navigationContext),
                isCommandBarCommandEnabled: command =>
                    IsFileContextCommandEnabled(command, selectedPaths),
                isCommandBarCommandVisible: command =>
                    IsFileContextCommandVisible(command, selectedPaths),
                dpi: control.DeviceDpi,
                queryFlags: NativeMethods.CMF_EXPLORE,
                workingDirectory: FileLaunch.GetWorkingDirectory(selectedPaths[0]));
        }, allowMultipleParents: externalSelection);
    }

    internal static bool TryCopyContextMenuPaths(string canonicalVerb,
        IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(canonicalVerb);
        ArgumentNullException.ThrowIfNull(paths);
        if (!canonicalVerb.Equals("copyaspath", StringComparison.OrdinalIgnoreCase))
            return false;

        if (paths.Count > 0)
            Clipboard.SetText(string.Join(Environment.NewLine, paths));
        return true;
    }

    internal static bool AddOppositePaneMenuCommands(IntPtr menu)
    {
        if (menu == IntPtr.Zero)
            throw new ArgumentException("A menu handle is required.", nameof(menu));

        // Keep these actions next to Open, where they remain visible even when
        // Windows and shell extensions supply a long context menu.
        uint insertAt = NativeMethods.GetMenuItemCount(menu) > 0 ? 1u : 0u;
        return NativeMethods.InsertMenu(menu, insertAt,
                   NativeMethods.MF_BYPOSITION | NativeMethods.MF_STRING,
                   CopyToOtherPaneMenuCommandId, "Copy to opposite pane\tAlt+C")
            && NativeMethods.InsertMenu(menu, insertAt + 1,
                   NativeMethods.MF_BYPOSITION | NativeMethods.MF_STRING,
                   MoveToOtherPaneMenuCommandId, "Move to opposite pane\tAlt+M")
            && NativeMethods.InsertMenu(menu, insertAt + 2,
                   NativeMethods.MF_BYPOSITION | NativeMethods.MF_SEPARATOR,
                   0, string.Empty);
    }

    private bool TryOpenShellItemInCurrentPane(string canonicalVerb,
        IReadOnlyList<string> paths)
    {
        if (paths.Count != 1
            || !canonicalVerb.Equals("open", StringComparison.OrdinalIgnoreCase)
            || !Directory.Exists(paths[0]))
            return false;

        ActiveHost?.NavigateTo(paths[0]);
        return true;
    }

    private bool RequestTransferToOtherPane(FileOperationKind kind,
        IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Count == 0) return false;
        TransferToOtherPaneRequested?.Invoke(this,
            new OppositePaneTransferRequest(kind, paths.ToArray()));
        return true;
    }

    internal static bool AddQuickAccessMenuCommand(IntPtr menu, bool isPinned)
        => AddPinnedItemMenuCommand(menu,
            QuickAccessMenuCommandId,
            QuickAccessService.GetCommandLabel(isPinned),
            ["Pin to Quick access", "Unpin from Quick access"]);

    internal static bool AddFavoriteMenuCommand(IntPtr menu, bool isPinned)
        => AddPinnedItemMenuCommand(menu,
            QuickAccessMenuCommandId,
            QuickAccessService.GetFavoriteCommandLabel(isPinned),
            ["Add to Favorites", "Remove from Favorites"]);

    internal static bool AddCreateShortcutMenuCommand(IntPtr menu)
    {
        if (menu == IntPtr.Zero)
            throw new ArgumentException("A menu handle is required.", nameof(menu));

        int count = NativeMethods.GetMenuItemCount(menu);
        int insertPosition = count;
        var label = new StringBuilder(128);
        for (int position = count - 1; position >= 0; position--)
        {
            label.Clear();
            if (NativeMethods.GetMenuString(menu, (uint)position, label,
                    label.Capacity, NativeMethods.MF_BYPOSITION) <= 0)
                continue;
            if (ShellContextMenu.NormalizeMenuLabel(label.ToString()).Equals(
                    "Create shortcut", StringComparison.OrdinalIgnoreCase))
            {
                NativeMethods.DeleteMenu(menu, (uint)position,
                    NativeMethods.MF_BYPOSITION);
                insertPosition = position;
            }
        }

        if (insertPosition == count)
        {
            for (int position = 0;
                 position < NativeMethods.GetMenuItemCount(menu);
                 position++)
            {
                label.Clear();
                if (NativeMethods.GetMenuString(menu, (uint)position, label,
                        label.Capacity, NativeMethods.MF_BYPOSITION) > 0
                    && ShellContextMenu.NormalizeMenuLabel(label.ToString()).Equals(
                        "Open", StringComparison.OrdinalIgnoreCase))
                {
                    insertPosition = position + 1;
                    break;
                }
            }
        }

        return NativeMethods.InsertMenu(menu, (uint)insertPosition,
                   NativeMethods.MF_BYPOSITION | NativeMethods.MF_STRING,
                   CreateShortcutMenuCommandId, "Create shortcut...")
               || NativeMethods.AppendMenu(menu, NativeMethods.MF_STRING,
                   CreateShortcutMenuCommandId, "Create shortcut...");
    }

    private bool RequestCreateShortcut(string targetPath)
    {
        BeginInvoke((MethodInvoker)(() =>
            CreateShortcutRequested?.Invoke(this, targetPath)));
        return true;
    }

    private static bool AddPinnedItemMenuCommand(IntPtr menu,
        uint commandId, string commandLabel,
        IReadOnlyCollection<string> labelsToReplace)
    {
        if (menu == IntPtr.Zero)
            throw new ArgumentException("A menu handle is required.", nameof(menu));
        ArgumentException.ThrowIfNullOrWhiteSpace(commandLabel);

        int itemCount = NativeMethods.GetMenuItemCount(menu);
        int insertPosition = itemCount;
        var label = new StringBuilder(128);
        for (int position = itemCount - 1; position >= 0; position--)
        {
            label.Clear();
            if (NativeMethods.GetMenuString(menu, (uint)position, label,
                    label.Capacity, NativeMethods.MF_BYPOSITION) <= 0)
                continue;

            string normalized = ShellContextMenu.NormalizeMenuLabel(
                label.ToString());
            if (labelsToReplace.Contains(normalized,
                    StringComparer.OrdinalIgnoreCase))
            {
                NativeMethods.DeleteMenu(menu, (uint)position,
                    NativeMethods.MF_BYPOSITION);
                if (position < insertPosition) insertPosition--;
                continue;
            }

            if (normalized.Equals("Open", StringComparison.OrdinalIgnoreCase))
                insertPosition = Math.Min(insertPosition, position + 1);
        }

        return NativeMethods.InsertMenu(menu, (uint)insertPosition,
                   NativeMethods.MF_BYPOSITION | NativeMethods.MF_STRING,
                   commandId, commandLabel)
               || NativeMethods.AppendMenu(menu, NativeMethods.MF_STRING,
                   commandId, commandLabel);
    }

    private static bool SetQuickAccessPinned(string path, bool pin)
    {
        QuickAccessService.TrySetPinned(path, pin);
        return true;
    }

    private void ShowShellSendToMenu(Control anchor,
        IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        UseShellItemContextMenu(paths, anchor, (contextMenu, _) =>
        {
            IntPtr ownerWindow = anchor.FindForm()?.Handle ?? anchor.Handle;
            Point location = anchor.PointToScreen(new Point(0, anchor.Height));
            if (ShellContextMenu.ShowSubmenu(contextMenu, ownerWindow,
                    location, "Send to"))
                return;

            MessageBox.Show(anchor.FindForm(),
                "Windows did not provide any Send to destinations for the selected files.",
                "Send to is not available", MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        });
    }

    private static void UseShellItemContextMenu(IReadOnlyList<string> paths,
        Control owner, Action<NativeMethods.IContextMenu, string[]> action,
        bool allowMultipleParents = false)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(action);

        string[] selectedPaths = paths
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (selectedPaths.Length == 0) return;

        string? parentPath = Path.GetDirectoryName(selectedPaths[0]);
        bool multipleParents = allowMultipleParents && selectedPaths.Any(path =>
            !string.Equals(Path.GetDirectoryName(path), parentPath, StringComparison.OrdinalIgnoreCase));
        if (!allowMultipleParents)
            selectedPaths = selectedPaths
                .Where(path => string.Equals(Path.GetDirectoryName(path), parentPath,
                    StringComparison.OrdinalIgnoreCase))
                .ToArray();

        var pidls = new List<IntPtr>(selectedPaths.Length);
        var childPidls = new List<IntPtr>(selectedPaths.Length);
        NativeMethods.IShellFolder? folder = null;
        NativeMethods.IContextMenu? contextMenu = null;
        try
        {
            foreach (string path in selectedPaths)
            {
                int parseResult = NativeMethods.SHParseDisplayName(path, IntPtr.Zero,
                    out IntPtr pidl, 0, out _);
                if (pidl != IntPtr.Zero) pidls.Add(pidl);
                if (parseResult != 0 || pidl == IntPtr.Zero)
                    throw new IOException($"The selected file is no longer available: {path}");
                childPidls.Add(multipleParents ? pidl : NativeMethods.ILFindLastID(pidl));
            }
            if (pidls.Count == 0) return;

            var iidFolder = typeof(NativeMethods.IShellFolder).GUID;
            IntPtr firstChildPidl = IntPtr.Zero;
            IntPtr folderPointer;
            // Absolute PIDLs are relative to the desktop Shell folder, allowing
            // a search selection to contain files from several physical folders.
            int hr = multipleParents
                ? NativeMethods.SHGetDesktopFolder(out folderPointer)
                : NativeMethods.SHBindToParent(pidls[0], ref iidFolder,
                    out folderPointer, out firstChildPidl);
            if (hr != 0 || folderPointer == IntPtr.Zero) return;
            folder = (NativeMethods.IShellFolder)
                Marshal.GetObjectForIUnknown(folderPointer);
            Marshal.Release(folderPointer);
            if (!multipleParents) childPidls[0] = firstChildPidl;

            IntPtr ownerWindow = owner.FindForm()?.Handle ?? owner.Handle;
            contextMenu = CreateItemContextMenu(folder, ownerWindow, childPidls,
                allowSingleItemFallback: !allowMultipleParents);
            if (contextMenu is not null)
                action(contextMenu, selectedPaths);
        }
        catch (Exception ex)
        {
            AppLog.Warn(ex, nameof(UseShellItemContextMenu),
                $"Could not complete a Shell action for \"{Path.GetFileName(selectedPaths[0])}\".");
        }
        finally
        {
            if (contextMenu != null) Marshal.ReleaseComObject(contextMenu);
            if (folder != null) Marshal.ReleaseComObject(folder);
            foreach (IntPtr pidl in pidls)
                NativeMethods.CoTaskMemFree(pidl);
        }
    }

    internal static NativeMethods.IContextMenu? CreateItemContextMenu(
        NativeMethods.IShellFolder folder, IntPtr ownerWindow,
        IReadOnlyList<IntPtr> childPidls, bool allowSingleItemFallback = true)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(childPidls);
        if (childPidls.Count == 0) return null;

        var contextMenuId = typeof(NativeMethods.IContextMenu).GUID;
        int result = folder.GetUIObjectOf(ownerWindow, (uint)childPidls.Count,
            childPidls.ToArray(), ref contextMenuId, IntPtr.Zero,
            out IntPtr contextMenuPointer);
        if (result != 0 || contextMenuPointer == IntPtr.Zero)
        {
            if (contextMenuPointer != IntPtr.Zero)
                Marshal.Release(contextMenuPointer);
            if (childPidls.Count == 1 || !allowSingleItemFallback) return null;

            result = folder.GetUIObjectOf(ownerWindow, 1, [childPidls[0]],
                ref contextMenuId, IntPtr.Zero, out contextMenuPointer);
        }

        if (result != 0 || contextMenuPointer == IntPtr.Zero)
        {
            if (contextMenuPointer != IntPtr.Zero)
                Marshal.Release(contextMenuPointer);
            return null;
        }

        try
        {
            return (NativeMethods.IContextMenu)
                Marshal.GetObjectForIUnknown(contextMenuPointer);
        }
        finally
        {
            Marshal.Release(contextMenuPointer);
        }
    }

    internal static void PopulateFolderMenuIcons(IntPtr menu,
        NativeMenuIconSet icons)
    {
        ArgumentNullException.ThrowIfNull(icons);
        if (menu == IntPtr.Zero)
            throw new ArgumentException("A menu handle is required.", nameof(menu));

        int itemCount = NativeMethods.GetMenuItemCount(menu);
        var label = new StringBuilder(256);
        for (int position = 0; position < itemCount; position++)
        {
            label.Clear();
            if (NativeMethods.GetMenuString(menu, (uint)position, label,
                    label.Capacity, NativeMethods.MF_BYPOSITION) > 0
                && TryGetFolderMenuGlyph(label.ToString(), out CompactMenuGlyph glyph))
            {
                icons.ApplyAtPosition(menu, (uint)position, glyph);
            }

            IntPtr subMenu = NativeMethods.GetSubMenu(menu, position);
            if (subMenu != IntPtr.Zero)
                PopulateFolderMenuIcons(subMenu, icons);
        }
    }

    internal static int EnsureCopyAsPathShortcutLabels(IntPtr menu)
    {
        if (menu == IntPtr.Zero)
            throw new ArgumentException("A menu handle is required.", nameof(menu));

        int updatedCount = 0;
        int itemCount = NativeMethods.GetMenuItemCount(menu);
        var label = new StringBuilder(256);
        for (int position = 0; position < itemCount; position++)
        {
            label.Clear();
            if (NativeMethods.GetMenuString(menu, (uint)position, label,
                    label.Capacity, NativeMethods.MF_BYPOSITION) > 0)
            {
                string currentLabel = label.ToString();
                if (ShellContextMenu.NormalizeMenuLabel(currentLabel).Equals(
                        "Copy as path", StringComparison.OrdinalIgnoreCase))
                {
                    string text = currentLabel.Split('\t', 2)[0];
                    string updatedLabel =
                        $"{text}\t{CommandBar.CopyPathsShortcutText}";
                    if (!currentLabel.Equals(updatedLabel,
                            StringComparison.Ordinal)
                        && NativeMethods.SetMenuItemText(
                            menu, (uint)position, updatedLabel))
                    {
                        updatedCount++;
                    }
                }
            }

            IntPtr subMenu = NativeMethods.GetSubMenu(menu, position);
            if (subMenu != IntPtr.Zero)
                updatedCount += EnsureCopyAsPathShortcutLabels(subMenu);
        }

        return updatedCount;
    }

    internal static bool TryGetFolderMenuGlyph(string label,
        out CompactMenuGlyph glyph)
    {
        ArgumentNullException.ThrowIfNull(label);
        string normalized = label
            .Replace("&", string.Empty, StringComparison.Ordinal)
            .Split('\t', 2)[0]
            .Trim()
            .TrimEnd('.', '…')
            .ToLowerInvariant();

        glyph = normalized switch
        {
            "give access to" => CompactMenuGlyph.GiveAccess,
            "restore previous versions" => CompactMenuGlyph.RestorePrevious,
            "include in library" => CompactMenuGlyph.IncludeLibrary,
            "pin to start" => CompactMenuGlyph.PinStart,
            "unpin from start" => CompactMenuGlyph.PinStart,
            "pin to quick access" => CompactMenuGlyph.PinStart,
            "unpin from quick access" => CompactMenuGlyph.PinStart,
            "add to favorites" => CompactMenuGlyph.Favorite,
            "remove from favorites" => CompactMenuGlyph.Favorite,
            "copy to opposite pane" => CompactMenuGlyph.CopyToOtherPane,
            "move to opposite pane" => CompactMenuGlyph.MoveToOtherPane,
            "copy as path" => CompactMenuGlyph.CopyPath,
            "create shortcut" => CompactMenuGlyph.CreateShortcut,
            "properties" => CompactMenuGlyph.Properties,
            "compress to" => CompactMenuGlyph.Archive,
            _ => default,
        };
        return normalized is "give access to"
            or "restore previous versions"
            or "include in library"
            or "pin to start"
            or "unpin from start"
            or "pin to quick access"
            or "unpin from quick access"
            or "add to favorites"
            or "remove from favorites"
            or "copy to opposite pane"
            or "move to opposite pane"
            or "copy as path"
            or "create shortcut"
            or "compress to"
            or "properties";
    }

    private void OpenFileContextPaths(IReadOnlyList<string> paths)
    {
        if (paths.Count == 1 && IsInitialLoading
            && (Directory.Exists(paths[0])
                || (_browseArchives && ArchiveCatalog.IsSupported(paths[0]))))
        {
            // Rows may be usable before the serialized browser startup finishes.
            // Keep folder/archive activation queued so it cannot bypass that startup.
            NavigateTo(paths[0]);
            return;
        }
        if (paths.Count == 1 && TryOpenArchive(paths[0])) return;
        if (paths.Count == 1 && Directory.Exists(paths[0]))
        {
            ActiveHost?.NavigateTo(paths[0]);
            return;
        }

        foreach (string path in paths.Where(static path =>
                     File.Exists(path) || Directory.Exists(path)))
        {
            try
            {
                using Process? process = Process.Start(FileLaunch.CreateStartInfo(path));
            }
            catch (Exception ex)
            {
                AppLog.Warn(ex, nameof(OpenFileContextPaths),
                    $"Could not open \"{Path.GetFileName(path)}\".");
            }
        }
    }

    private bool ExecuteFileContextCommand(ShellContextCommand command,
        IReadOnlyList<string> paths, bool allowInlineRename,
        Action? renameAction = null, bool navigationContext = false)
    {
        switch (command)
        {
            case ShellContextCommand.Cut:
                CopyManagedPathsToClipboard(paths, cut: true);
                return true;
            case ShellContextCommand.Copy:
                CopyManagedPathsToClipboard(paths, cut: false);
                return true;
            case ShellContextCommand.Rename when allowInlineRename && paths.Count == 1:
                BeginInvoke((MethodInvoker)(() => _managedDetailsListView.BeginRename()));
                return true;
            case ShellContextCommand.Rename when renameAction != null && paths.Count == 1:
                BeginInvoke((MethodInvoker)(() => renameAction()));
                return true;
            case ShellContextCommand.Delete when OperationManager.Current is { } manager:
            {
                FileOperationKind kind = ModifierKeys.HasFlag(Keys.Shift)
                    ? FileOperationKind.DeletePermanently
                    : FileOperationKind.Delete;
                if (navigationContext && ActiveHost is { } navigationHost
                    && paths.Count == 1)
                {
                    navigationHost.DeleteNavigationFolder(paths[0],
                        permanently: kind == FileOperationKind.DeletePermanently);
                    return true;
                }
                manager.Start(kind, paths);
                if (allowInlineRename) ScheduleManagedDetailsRefresh();
                return true;
            }
            case ShellContextCommand.Share when FileSharingService.CanShare(paths):
                ShareFiles(paths);
                return true;
            case ShellContextCommand.Rename:
            case ShellContextCommand.Delete:
                return false;
            default:
                throw new ArgumentOutOfRangeException(nameof(command));
        }
    }

    private void ShareFiles(IReadOnlyList<string> paths)
    {
        string[] files = FileSharingService.GetShareableFiles(paths);
        if (files.Length == 0) return;

        using var dialog = new ShareDialog(files, new FileSharingService(),
            (anchor, selectedFiles) =>
                ShowShellSendToMenu(anchor, selectedFiles),
            static (selectedFiles, destination) =>
                OperationManager.Current?.Start(FileOperationKind.Copy,
                    selectedFiles, destination) is not null);
        IWin32Window owner = FindForm() is { } form ? form : this;
        dialog.ShowDialog(owner);
    }

    private static bool IsFileContextCommandEnabled(ShellContextCommand command,
        IReadOnlyList<string> paths) => command switch
    {
        ShellContextCommand.Rename => paths.Count == 1,
        _ => paths.Count > 0,
    };

    private static bool IsFileContextCommandVisible(ShellContextCommand command,
        IReadOnlyList<string> paths) =>
        command != ShellContextCommand.Share || FileSharingService.CanShare(paths);

    /// <summary>
    /// Opens the Shell's folder-background context menu (View, Sort by, Group
    /// by, New, Properties, Terminal, and extension-provided entries) rather
    /// than the context menu for the folder itself.
    /// </summary>
    private void ShowShellBackgroundContextMenu(string folderPath, Control control, Point clientPt)
    {
        if (string.IsNullOrWhiteSpace(folderPath)) return;

        int hr = NativeMethods.SHParseDisplayName(folderPath, IntPtr.Zero,
            out IntPtr pidl, 0, out _);
        if (hr != 0 || pidl == IntPtr.Zero) return;

        NativeMethods.IShellFolder? parentFolder = null;
        NativeMethods.IShellFolder? folder = null;
        NativeMethods.IContextMenu? contextMenu = null;
        try
        {
            var folderId = typeof(NativeMethods.IShellFolder).GUID;
            hr = NativeMethods.SHBindToParent(pidl, ref folderId,
                out IntPtr parentPointer, out IntPtr childPidl);
            if (hr != 0 || parentPointer == IntPtr.Zero) return;
            parentFolder = (NativeMethods.IShellFolder)Marshal.GetObjectForIUnknown(parentPointer);
            Marshal.Release(parentPointer);

            hr = parentFolder.BindToObject(childPidl, IntPtr.Zero,
                ref folderId, out IntPtr folderPointer);
            if (hr != 0 || folderPointer == IntPtr.Zero) return;
            folder = (NativeMethods.IShellFolder)Marshal.GetObjectForIUnknown(folderPointer);
            Marshal.Release(folderPointer);

            var contextMenuId = typeof(NativeMethods.IContextMenu).GUID;
            hr = folder.CreateViewObject(control.Handle, ref contextMenuId,
                out IntPtr contextMenuPointer);
            if (hr != 0 || contextMenuPointer == IntPtr.Zero) return;
            contextMenu = (NativeMethods.IContextMenu)Marshal.GetObjectForIUnknown(contextMenuPointer);
            Marshal.Release(contextMenuPointer);

            Point screen = control.PointToScreen(clientPt);
            IReadOnlyDictionary<int, ShellNewMenu.ShellNewItem> shellNewCommands =
                new Dictionary<int, ShellNewMenu.ShellNewItem>();
            ShellContextMenu.Show(contextMenu, control.Handle, screen,
                customizeMenu: menu => shellNewCommands = ShellNewMenu.Populate(menu),
                executeCustomCommand: commandId =>
                {
                    bool handled = ShellNewMenu.TryExecute(commandId,
                        shellNewCommands, folderPath, out string? createdPath);
                    if (createdPath is not null)
                        _managedDetailsListView.BeginRenameCreatedItem(createdPath);
                    return handled;
                }, workingDirectory: folderPath);
        }
        catch (Exception ex)
        {
            AppLog.Warn(ex, nameof(ShowShellBackgroundContextMenu),
                $"Could not open the background context menu for \"{folderPath}\".");
        }
        finally
        {
            if (contextMenu != null) Marshal.ReleaseComObject(contextMenu);
            if (folder != null) Marshal.ReleaseComObject(folder);
            if (parentFolder != null) Marshal.ReleaseComObject(parentFolder);
            NativeMethods.CoTaskMemFree(pidl);
        }
    }

    private void OnManagedDetailsItemActivated(object? sender, string path)
    {
        OpenFileContextPaths([path]);
    }

    private void OnManagedDetailsContextMenuRequested(
        object? sender, ManagedContextMenuEventArgs e)
    {
        IReadOnlyList<string> selectedPaths = _managedDetailsListView.SelectedPaths;
        IReadOnlyList<string> paths = selectedPaths.Contains(e.Path,
            StringComparer.OrdinalIgnoreCase)
            ? selectedPaths
            : [e.Path];
        ShowShellContextMenu(paths, _managedDetailsListView, e.Location,
            allowInlineRename: true);
    }

    private void OnManagedDetailsBackgroundContextMenuRequested(
        object? sender, ManagedBackgroundContextMenuEventArgs e)
    {
        ShowManagedBackgroundContextMenu(e.Location);
    }

    private void ShowManagedBackgroundContextMenu(Point clientLocation)
    {
        var images = new List<Image>();
        var menu = new ContextMenuStrip
        {
            Font = Font,
            ShowImageMargin = true,
            ShowCheckMargin = true,
            RenderMode = ToolStripRenderMode.System,
        };
        ThemeManager.ApplyToolStrip(menu);
        menu.Closed += (_, _) => BeginInvoke((MethodInvoker)(() =>
        {
            foreach (Image image in images) image.Dispose();
            menu.Dispose();
        }));

        ToolStripMenuItem AddItem(ToolStripItemCollection items, string text, char glyph,
            Action action, string? shortcut = null, bool enabled = true, bool isChecked = false)
        {
            var item = new ToolStripMenuItem(text)
            {
                Image = CreateBackgroundMenuGlyph(glyph, images,
                    _managedDetailsListView.DeviceDpi),
                ImageScaling = ToolStripItemImageScaling.None,
                ShortcutKeyDisplayString = shortcut,
                Enabled = enabled,
                Checked = isChecked,
            };
            item.Click += (_, _) => BeginInvoke(action);
            items.Add(item);
            return item;
        }

        ToolStripMenuItem AddPlainItem(ToolStripItemCollection items, string text,
            Action action, bool enabled = true, bool isChecked = false)
        {
            var item = new ToolStripMenuItem(text)
            {
                Enabled = enabled,
                Checked = isChecked,
            };
            item.Click += (_, _) => BeginInvoke(action);
            items.Add(item);
            return item;
        }

        ToolStripMenuItem AddViewItem(ToolStripItemCollection items, string text,
            ViewMenuGlyph glyph, Action action, string shortcut, bool isChecked = false)
        {
            var item = new ToolStripMenuItem(text)
            {
                Image = CreateViewMenuGlyph(glyph, images, _managedDetailsListView.DeviceDpi),
                ImageScaling = ToolStripItemImageScaling.None,
                ShortcutKeyDisplayString = shortcut,
                Checked = isChecked,
            };
            item.Click += (_, _) => BeginInvoke(action);
            items.Add(item);
            return item;
        }

        const char glyphView = '\uE8A9';
        const char glyphSort = '\uE8CB';
        const char glyphGroup = '\uE8D2';
        const char glyphUndo = '\uE7A7';
        const char glyphRedo = '\uE7A6';
        const char glyphPaste = '\uE77F';
        const char glyphNew = '\uE710';
        const char glyphFolder = '\uE8B7';
        const char glyphProperties = '\uE946';
        const char glyphRename = '\uE8AC';
        const char glyphTerminal = '\uE756';
        const char glyphMore = '\uE712';
        const char glyphDocument = '\uE7C3';

        var view = AddItem(menu.Items, "View", glyphView, static () => { });
        ConfigureBackgroundSubmenu(view);
        AddViewItem(view.DropDownItems, "Extra large icons", ViewMenuGlyph.ExtraLargeIcons,
            () => SetManagedBackgroundView(1, 256), "Ctrl+Shift+1");
        AddViewItem(view.DropDownItems, "Large icons", ViewMenuGlyph.LargeIcons,
            () => SetManagedBackgroundView(1, 96), "Ctrl+Shift+2");
        AddViewItem(view.DropDownItems, "Medium icons", ViewMenuGlyph.MediumIcons,
            () => SetManagedBackgroundView(1, 48), "Ctrl+Shift+3");
        AddViewItem(view.DropDownItems, "Small icons", ViewMenuGlyph.SmallIcons,
            () => SetManagedBackgroundView(1, 16), "Ctrl+Shift+4");
        AddViewItem(view.DropDownItems, "List", ViewMenuGlyph.List,
            () => SetManagedBackgroundView(3, null), "Ctrl+Shift+5");
        AddViewItem(view.DropDownItems, "Details", ViewMenuGlyph.Details,
            () => SetManagedBackgroundView(4, null), "Ctrl+Shift+6",
            isChecked: !_managedDetailsOverlaySuppressed);
        AddViewItem(view.DropDownItems, "Tiles", ViewMenuGlyph.Tiles,
            () => SetManagedBackgroundView(6, null), "Ctrl+Shift+7");
        AddViewItem(view.DropDownItems, "Content", ViewMenuGlyph.Content,
            () => SetManagedBackgroundView(8, null), "Ctrl+Shift+8");

        var sort = AddItem(menu.Items, "Sort by", glyphSort, static () => { });
        ConfigureBackgroundSubmenu(sort);
        SetSubmenuIconsVisible(sort, visible: false);
        AddManagedSortMenuItem(sort.DropDownItems, "Name", ManagedDetailsSortColumn.Name);
        AddManagedSortMenuItem(sort.DropDownItems, "Date modified",
            ManagedDetailsSortColumn.DateModified);
        AddManagedSortMenuItem(sort.DropDownItems, "Type", ManagedDetailsSortColumn.Type);
        AddManagedSortMenuItem(sort.DropDownItems, "Size", ManagedDetailsSortColumn.Size);
        sort.DropDownItems.Add(new ToolStripSeparator());
        AddPlainItem(sort.DropDownItems, "Ascending",
            () => _managedDetailsListView.SetSortDirection(true),
            isChecked: _managedDetailsListView.IsSortAscending);
        AddPlainItem(sort.DropDownItems, "Descending",
            () => _managedDetailsListView.SetSortDirection(false),
            isChecked: !_managedDetailsListView.IsSortAscending);

        var group = AddItem(menu.Items, "Group by", glyphGroup, static () => { });
        ConfigureBackgroundSubmenu(group);
        SetSubmenuIconsVisible(group, visible: false);
        AddManagedGroupMenuItem(group.DropDownItems, "Name", ManagedDetailsGroupColumn.Name);
        AddManagedGroupMenuItem(group.DropDownItems, "Date modified",
            ManagedDetailsGroupColumn.DateModified);
        AddManagedGroupMenuItem(group.DropDownItems, "Type", ManagedDetailsGroupColumn.Type);
        AddManagedGroupMenuItem(group.DropDownItems, "Size", ManagedDetailsGroupColumn.Size);
        group.DropDownItems.Add(new ToolStripSeparator());
        bool grouping = _managedDetailsListView.GroupColumn is not null;
        AddPlainItem(group.DropDownItems, "Ascending",
            () => _managedDetailsListView.SetGroupDirection(true), enabled: grouping,
            isChecked: grouping && _managedDetailsListView.IsGroupAscending);
        AddPlainItem(group.DropDownItems, "Descending",
            () => _managedDetailsListView.SetGroupDirection(false), enabled: grouping,
            isChecked: grouping && !_managedDetailsListView.IsGroupAscending);
        group.DropDownItems.Add(new ToolStripSeparator());
        AddPlainItem(group.DropDownItems, "More...",
            _managedDetailsListView.OpenColumnChooser);

        AddItem(menu.Items, _historyState.Undo.Text, glyphUndo,
            () => ExecuteCommand(CommandBar.Cmd.Undo), "Ctrl+Z", enabled: _historyState.Undo.Available);
        AddItem(menu.Items, _historyState.Redo.Text, glyphRedo,
            () => ExecuteCommand(CommandBar.Cmd.Redo), "Ctrl+Y", enabled: _historyState.Redo.Available);
        AddItem(menu.Items, "Paste", glyphPaste, PasteIntoCurrentFolder, "Ctrl+V",
            enabled: CanPasteFilesFromClipboard());

        var create = AddItem(menu.Items, "New", glyphNew, static () => { });
        ConfigureBackgroundSubmenu(create);
        foreach (ShellNewMenu.ShellNewItem newItem in ShellNewMenu.GetPreferredItems())
        {
            char glyph = newItem.Kind == ShellNewMenu.ShellNewKind.Folder
                ? glyphFolder
                : glyphDocument;
            var item = AddItem(create.DropDownItems, newItem.DisplayName, glyph, () =>
            {
                if (newItem.Kind == ShellNewMenu.ShellNewKind.Folder)
                    _managedDetailsListView.CreateNewFolderAndBeginRename();
                else if (newItem.Kind == ShellNewMenu.ShellNewKind.Shortcut)
                {
                    IWin32Window owner = FindForm() is { } form ? form : this;
                    if (ShortcutWizard.ShowForFolder(owner, CurrentPath()))
                        ScheduleManagedDetailsRefresh();
                }
                else
                {
                    if (ShellNewMenu.TryExecute(newItem, CurrentPath(),
                            out string? createdPath) && createdPath is not null)
                        _managedDetailsListView.BeginRenameCreatedItem(createdPath);
                }
            });
            item.Image = CreateShellMenuIcon(newItem.Extension,
                newItem.Kind == ShellNewMenu.ShellNewKind.Folder, glyph, images,
                _managedDetailsListView.DeviceDpi);
        }

        menu.Items.Add(new ToolStripSeparator());
        AddItem(menu.Items, "Properties", glyphProperties,
            () => ActiveHost?.ShowProperties(), "Alt+Enter");
        AddItem(menu.Items, "Rename with PowerRename", glyphRename,
            OpenPowerRename);
        AddItem(menu.Items, "Open in Terminal", glyphTerminal,
            OpenTerminalInCurrentFolder);
        menu.Items.Add(new ToolStripSeparator());
        AddItem(menu.Items, "Show more options", glyphMore, () => BeginInvoke(() =>
            ShowShellBackgroundContextMenu(CurrentPath(), _managedDetailsListView, clientLocation)));

        menu.Show(_managedDetailsListView, clientLocation);
    }

    private void AddManagedSortMenuItem(ToolStripItemCollection items, string text,
        ManagedDetailsSortColumn column)
    {
        var item = new ToolStripMenuItem(text)
        {
            Checked = _managedDetailsListView.SortColumn == column,
        };
        item.Click += (_, _) => BeginInvoke((MethodInvoker)(() =>
            _managedDetailsListView.SortBy(column)));
        items.Add(item);
    }

    private void AddManagedGroupMenuItem(ToolStripItemCollection items, string text,
        ManagedDetailsGroupColumn column)
    {
        var item = new ToolStripMenuItem(text)
        {
            Checked = _managedDetailsListView.GroupColumn == column,
        };
        item.Click += (_, _) => BeginInvoke((MethodInvoker)(() =>
            _managedDetailsListView.GroupBy(column)));
        items.Add(item);
    }

    private void OnPictureSizeWheelRequested(object? sender,
        SmoothWheelMessageFilter.PictureSizeWheelEventArgs e)
    {
        if (!_pictureMode || IsDisposed || !Visible || !RectangleToScreen(ClientRectangle)
                .Contains(Cursor.Position)) return;
        SetPictureSize(_pictureSize + Math.Sign(e.Delta) * 16);
        e.Handled = true;
    }

    private void SetPictureSize(int pictureSize)
    {
        int clamped = Math.Clamp(pictureSize, MinimumPictureSize, MaximumPictureSize);
        if (_pictureSize == clamped && !_pictureMode) return;
        _pictureSize = clamped;
        _commandBar.SetPictureMode(_pictureMode, _pictureSize);
        if (_pictureMode)
            ActiveHost?.SetPictureViewMode(_pictureSize);
    }

    private void SetManagedBackgroundView(uint viewMode, uint? iconSize)
    {
        _pictureMode = false;
        _pictureHoverTimer.Stop();
        _pictureHoverLookupCancellation?.Cancel();
        _pictureNameOverlay.HideName();
        _commandBar.SetPictureMode(false, _pictureSize);
        ExplorerHost? host = ActiveHost;
        if (viewMode == 4)
        {
            _managedDetailsOverlaySuppressed = false;
            host?.SetViewMode(viewMode);
            PositionExplorerCommandBand();
            PositionManagedDetailsView();
            RefreshManagedDetailsView(force: true);
            FocusActiveFileView();
            return;
        }

        _managedDetailsOverlaySuppressed = true;
        _managedDetailsListView.Visible = false;
        if (iconSize is { } size)
            host?.SetViewModeAndIconSize(viewMode, (int)size);
        else
            host?.SetViewMode(viewMode);
        host?.FocusShellView();
    }

    private void SetPictureView()
    {
        _pictureMode = true;
        _commandBar.SetPictureMode(true, _pictureSize);
        _managedDetailsOverlaySuppressed = true;
        _managedDetailsListView.Visible = false;
        ActiveHost?.SetPictureViewMode(_pictureSize);
        _pictureHoverTimer.Start();
        ActiveHost?.FocusShellView();
    }

    private async void OnPictureHoverTimerTick(object? sender, EventArgs e)
    {
        if (!_pictureMode)
        {
            _pictureNameOverlay.HideName();
            return;
        }
        try
        {
            if (IsDisposed || !Visible)
            {
                _pictureNameOverlay.HideName();
                return;
            }
            ExplorerHost? host = ActiveHost;
            Point cursor = Cursor.Position;
            if (host is null || host.IsDisposed
                || !host.RectangleToScreen(host.ClientRectangle).Contains(cursor))
            {
                _pictureNameOverlay.HideName();
                return;
            }

            _pictureHoverLookupCancellation?.Cancel();
            _pictureHoverLookupCancellation?.Dispose();
            var cancellation = new CancellationTokenSource();
            _pictureHoverLookupCancellation = cancellation;
            string? name = await Task.Run(() =>
                host.GetPictureNameAtScreenPoint(cursor), cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (IsDisposed || !_pictureMode) return;
            if (string.IsNullOrWhiteSpace(name))
                _pictureNameOverlay.HideName();
            else
                _pictureNameOverlay.ShowName(FindForm(), name, cursor);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppLog.Debug(ex, nameof(OnPictureHoverTimerTick),
                "Could not resolve the hovered picture name.");
            if (!IsDisposed) _pictureNameOverlay.HideName();
        }
    }

    private void OpenTerminalInCurrentFolder()
    {
        string folderPath = CurrentPath();
        if (!Directory.Exists(folderPath)) return;

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "wt.exe",
                UseShellExecute = true,
                ArgumentList = { "-d", folderPath },
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn(ex, nameof(OpenTerminalInCurrentFolder),
                $"Could not open a terminal in \"{folderPath}\".");
        }
    }

    private static void ConfigureBackgroundSubmenu(ToolStripMenuItem item)
    {
        if (item.DropDown is not ToolStripDropDownMenu submenu) return;

        submenu.ShowImageMargin = true;
        submenu.ShowCheckMargin = true;
    }

    private static void SetSubmenuIconsVisible(ToolStripMenuItem item, bool visible)
    {
        if (item.DropDown is ToolStripDropDownMenu submenu)
            submenu.ShowImageMargin = visible;
    }

    private void OpenPowerRename()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "PowerRename.exe",
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn(ex, nameof(OpenPowerRename),
                "Could not start PowerRename. Use Show more options to access the installed Shell extension.");
        }
    }

    private static Image CreateBackgroundMenuGlyph(char glyph, List<Image> images, int dpi)
    {
        float scale = Math.Max(96, dpi) / 96f;
        int iconSize = (int)Math.Round(20 * scale);
        string iconFont = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)
            ? "Segoe Fluent Icons"
            : "Segoe MDL2 Assets";
        var image = new Bitmap(iconSize, iconSize);
        using (Graphics graphics = Graphics.FromImage(image))
        using (var font = new Font(iconFont, 15f * scale, FontStyle.Regular,
            GraphicsUnit.Pixel))
        using (var brush = new SolidBrush(ThemeManager.Text))
        using (var format = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
        })
        {
            graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            graphics.DrawString(glyph.ToString(), font, brush,
                new RectangleF(0, 0, iconSize, iconSize), format);
        }
        images.Add(image);
        return image;
    }

    private static Image CreateViewMenuGlyph(ViewMenuGlyph glyph, List<Image> images, int dpi)
    {
        float scale = Math.Max(96, dpi) / 96f;
        int Scale(int logicalPixels) => (int)Math.Round(logicalPixels * scale);

        int iconSize = Scale(20);
        var image = new Bitmap(iconSize, iconSize);
        using (Graphics graphics = Graphics.FromImage(image))
        using (var pen = new Pen(ThemeManager.MutedText, 1f))
        {
            // These are deliberately one-pixel, pixel-aligned strokes. The
            // previous anti-aliased rendering blurred the small menu glyphs.
            graphics.SmoothingMode = SmoothingMode.None;
            graphics.PixelOffsetMode = PixelOffsetMode.Default;

            switch (glyph)
            {
                case ViewMenuGlyph.ExtraLargeIcons:
                    graphics.DrawRectangle(pen, Scale(4), Scale(3), Scale(12), Scale(13));
                    break;
                case ViewMenuGlyph.LargeIcons:
                    graphics.DrawRectangle(pen, Scale(4), Scale(4), Scale(12), Scale(11));
                    break;
                case ViewMenuGlyph.MediumIcons:
                    graphics.DrawRectangle(pen, Scale(5), Scale(5), Scale(10), Scale(9));
                    break;
                case ViewMenuGlyph.SmallIcons:
                    DrawGrid(graphics, pen, scale, 4, 4, 5, 2, 2, 2);
                    break;
                case ViewMenuGlyph.List:
                    DrawLines(graphics, pen, scale, 4, 6, 12, 4, 3);
                    break;
                case ViewMenuGlyph.Details:
                    DrawLines(graphics, pen, scale, 3, 6, 14, 4, 3);
                    break;
                case ViewMenuGlyph.Tiles:
                    DrawTileRows(graphics, pen, scale, 2);
                    break;
                case ViewMenuGlyph.Content:
                    DrawTileRows(graphics, pen, scale, 3);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(glyph), glyph, null);
            }
        }

        images.Add(image);
        return image;
    }

    private static void DrawGrid(Graphics graphics, Pen pen, float scale, int x, int y,
        int cellSize, int gap, int columns, int rows)
    {
        int Scale(int logicalPixels) => (int)Math.Round(logicalPixels * scale);
        for (int row = 0; row < rows; row++)
        {
            for (int column = 0; column < columns; column++)
            {
                graphics.DrawRectangle(pen,
                    Scale(x + (column * (cellSize + gap))),
                    Scale(y + (row * (cellSize + gap))),
                    Scale(cellSize),
                    Scale(cellSize));
            }
        }
    }

    private static void DrawLines(Graphics graphics, Pen pen, float scale, int x, int y,
        int width, int spacing, int count)
    {
        int Scale(int logicalPixels) => (int)Math.Round(logicalPixels * scale);
        for (int line = 0; line < count; line++)
            graphics.DrawLine(pen, Scale(x), Scale(y + (line * spacing)),
                Scale(x + width), Scale(y + (line * spacing)));
    }

    private static void DrawTileRows(Graphics graphics, Pen pen, float scale, int count)
    {
        int Scale(int logicalPixels) => (int)Math.Round(logicalPixels * scale);
        int spacing = count == 2 ? 7 : 5;
        int startY = count == 2 ? 6 : 5;
        for (int row = 0; row < count; row++)
        {
            int y = startY + (row * spacing);
            graphics.DrawEllipse(pen, Scale(3), Scale(y - 1), Scale(3), Scale(3));
            graphics.DrawLine(pen, Scale(9), Scale(y), Scale(16), Scale(y));
        }
    }

    private static Image CreateShellMenuIcon(string extension, bool isFolder, char fallbackGlyph,
        List<Image> images, int dpi)
    {
        string iconSource = isFolder
            ? Environment.GetFolderPath(Environment.SpecialFolder.Windows)
            : extension;
        uint attributes = isFolder
            ? NativeMethods.FILE_ATTRIBUTE_DIRECTORY
            : NativeMethods.FILE_ATTRIBUTE_NORMAL;
        var info = new NativeMethods.SHFILEINFOW();
        if (NativeMethods.SHGetFileInfoW(iconSource, attributes, ref info,
                (uint)Marshal.SizeOf<NativeMethods.SHFILEINFOW>(),
                NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_SMALLICON
                | NativeMethods.SHGFI_USEFILEATTRIBUTES) == IntPtr.Zero
            || info.hIcon == IntPtr.Zero)
            return CreateBackgroundMenuGlyph(fallbackGlyph, images, dpi);

        try
        {
            using Icon nativeIcon = Icon.FromHandle(info.hIcon);
            int iconSize = (int)Math.Round(20 * Math.Max(96, dpi) / 96f);
            var image = new Bitmap(nativeIcon.ToBitmap(), new Size(iconSize, iconSize));
            images.Add(image);
            return image;
        }
        catch (ArgumentException)
        {
            return CreateBackgroundMenuGlyph(fallbackGlyph, images, dpi);
        }
        finally
        {
            NativeMethods.DestroyIcon(info.hIcon);
        }
    }

    private void OnManagedDetailsRenameRequested(object? sender, ManagedRenameEventArgs e)
    {
        if (string.Equals(Path.GetFileName(e.Path), e.NewName, StringComparison.Ordinal)) return;
        e.Completion = RenameManagedItemAsync(e, ActiveHost);
    }

    private async Task RenameManagedItemAsync(ManagedRenameEventArgs rename, ExplorerHost? origin)
    {
        RenameResult result = await _fileRenameService.RenameAsync(rename.Path, rename.NewName, _renameLifetime.Token);
        rename.RenamedPath = result.RenamedPath;
        rename.StopSequence = result.MergeStarted;
        if (!result.MergeStarted || IsDisposed || Disposing) return;
        void SelectMergedFolder()
        {
            string? parent = Path.GetDirectoryName(rename.Path);
            if (!ReferenceEquals(origin, ActiveHost) || parent is null
                || !ExplorerHost.PathsReferToSameFolder(parent, ActiveHost?.GetCurrentPath())) return;
            _managedDetailsListView.SelectAfterNavigation(parent, Path.Combine(parent, rename.NewName));
        }
        if (InvokeRequired) Invoke(new Action(SelectMergedFolder));
        else SelectMergedFolder();
    }

    private async void OnFilePreviewRequested(object? sender, string path)
    {
        try
        {
            if (ExplorerHost.FileViewer == FileViewerMode.Disabled || string.IsNullOrWhiteSpace(path)) return;
            QuickLookFailure? failure = await _filePreviewController.ToggleAsync(this, ExplorerHost.FileViewer, path);
            if (!IsDisposed && failure is { } unavailable) ShowQuickLookUnavailable(unavailable);
        }
        catch (Exception ex)
        {
            AppLog.Warn(ex, nameof(OnFilePreviewRequested), "Could not preview the selected file.");
        }
    }

    private bool TryExecuteNavigationCommand(CommandBar.Cmd command, ExplorerHost? host)
    {
        if (host?.GetNavigationCommandSelectionSnapshot() is not { } selection
            || command is not (CommandBar.Cmd.Cut or CommandBar.Cmd.Copy
                or CommandBar.Cmd.CopyPaths or CommandBar.Cmd.Paste
                or CommandBar.Cmd.Rename or CommandBar.Cmd.Delete or CommandBar.Cmd.Properties))
            return false;

        string destination = selection.Paths.FirstOrDefault() ?? string.Empty;
        var state = new PaneCommandState(
            host.NetworkStatus is not (NetworkPathStatus.Checking or NetworkPathStatus.Unavailable),
            true, PaneCommandState.IsFileSystemLocation(destination), false,
            selection, FileClipboard.ContainsFiles);
        // An unsupported tree item must not fall through to a stale file-list
        // selection, particularly for Delete and Rename.
        if (!state.IsEnabled(command)) return true;

        switch (command)
        {
            case CommandBar.Cmd.Cut:
            case CommandBar.Cmd.Copy:
                CopyManagedPathsToClipboard(selection.Paths, cut: command == CommandBar.Cmd.Cut);
                break;
            case CommandBar.Cmd.CopyPaths:
                Clipboard.SetText(string.Join(Environment.NewLine, selection.Paths));
                break;
            case CommandBar.Cmd.Paste:
                host.PasteIntoFolder(destination);
                ClipboardCutState.Clear();
                ScheduleManagedDetailsRefresh();
                break;
            case CommandBar.Cmd.Rename:
                host.BeginNavigationRename(destination);
                break;
            case CommandBar.Cmd.Delete:
                host.DeleteNavigationFolder(destination, ModifierKeys.HasFlag(Keys.Shift));
                break;
            case CommandBar.Cmd.Properties:
                ShowPathProperties(selection.Paths);
                break;
        }
        RefreshCommandAvailability();
        return true;
    }

    private bool TryExecuteManagedDetailsCommand(CommandBar.Cmd cmd, ExplorerHost? host)
    {
        if (!IsManagedDetailsViewActive) return false;

        IReadOnlyList<string> paths = _managedDetailsListView.SelectedPaths;
        switch (cmd)
        {
            case CommandBar.Cmd.NewFolder:
                _managedDetailsListView.CreateNewFolderAndBeginRename();
                return true;
            case CommandBar.Cmd.Cut:
                CopyManagedPathsToClipboard(paths, cut: true);
                return true;
            case CommandBar.Cmd.Copy:
                CopyManagedPathsToClipboard(paths, cut: false);
                return true;
            case CommandBar.Cmd.CopyPaths:
                if (paths.Count > 0) Clipboard.SetText(string.Join(Environment.NewLine, paths));
                return true;
            case CommandBar.Cmd.Paste:
                PasteIntoCurrentFolder();
                return true;
            case CommandBar.Cmd.Rename:
                _managedDetailsListView.BeginRename();
                return true;
            case CommandBar.Cmd.Delete:
                OperationManager.Current?.Start(
                    ModifierKeys.HasFlag(Keys.Shift)
                        ? FileOperationKind.DeletePermanently
                        : FileOperationKind.Delete,
                    paths);
                ScheduleManagedDetailsRefresh();
                return true;
            case CommandBar.Cmd.Properties:
                ShowSelectedProperties(host);
                return true;
            default:
                return false;
        }
    }

    private void CopyManagedPathsToClipboard(IReadOnlyList<string> paths, bool cut)
    {
        if (paths.Count == 0) return;

        try
        {
            var files = new StringCollection();
            files.AddRange(paths.ToArray());
            var data = new DataObject();
            data.SetFileDropList(files);
            if (cut)
                data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(2u)));
            Clipboard.SetDataObject(data, copy: true);
            if (cut)
                ClipboardCutState.SetPaths(paths);
            else
                ClipboardCutState.Clear();
        }
        catch (Exception ex)
        {
            AppLog.Warn(ex, nameof(CopyManagedPathsToClipboard),
                "Could not copy the selected items to the clipboard.");
        }
    }

    private void PasteIntoCurrentFolder()
    {
        ActiveHost?.Paste();
        ClipboardCutState.Clear();
        ScheduleManagedDetailsRefresh();
    }

    private static bool CanPasteFilesFromClipboard()
    {
        try
        {
            return Clipboard.ContainsFileDropList();
        }
        catch (ExternalException ex)
        {
            AppLog.Debug(ex, nameof(CanPasteFilesFromClipboard));
            return false;
        }
    }

    private async void OnFilterDebounce(object? sender, EventArgs e)
    {
        try
        {
            _filterDebounce.Stop();
            await PopulateFilterListAsync(_filterText);
        }
        catch (Exception ex) { AppLog.Warn(ex, nameof(OnFilterDebounce)); }
    }

    private void ClearFilter(bool restoreFocus = true)
    {
        ResetFilteredMergeTracking();
        CancelFilterRename();
        _filterDebounce.Stop();
        _filterCancellation?.Cancel();
        _filterText = "";
        ForgetPreparedFilter();

        _filterTextBox.TextChanged -= OnFilterTextBoxChanged;
        _filterTextBox.Text = "";
        _filterTextBox.TextChanged += OnFilterTextBoxChanged;

        _filterBar.Visible      = false;
        _filterListView.Visible = false;
        SetFilterItems([]);
        _filterUsesNativeColumns = false;
        _nativeFilterColumnsLoaded = false;
        _nativeFilterColumnOrder = [];
        ++_filterColumnOrderGeneration;
        if (ActiveHost != null) ActiveHost.IsFiltering = false;
        PositionExplorerCommandBand();
        PositionManagedDetailsView();
        if (restoreFocus)
            FocusActiveFileView();
    }

    internal void OnFileOperationFinished(FileOperationRequest request, FileOperationState state)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(state);
        if (IsDisposed || Disposing || ActiveHost is not { } host)
            return;

        string folder = host.GetCurrentPath();
        if (_filterListView.Visible && request.MergeSourceDirectory is { } mergeSource
            && ExplorerHost.PathsReferToSameFolder(Path.GetDirectoryName(mergeSource), folder))
        {
            _filterMergingFolders[mergeSource] = request.Destination ?? string.Empty;
            _finishedFilterMerges.Add(mergeSource);
            DirectorySnapshotCache.Invalidate(folder);
            host.ScheduleItemCountRefresh();
            ScheduleFilteredMergeRefresh();
            return;
        }
        if (_filterListView.Visible
            && (state.Status == FileOperationStatus.Completed || state.CompletedItems > 0)
            && ShouldClearFilterAfterOperation(request, folder))
            ClearFilter(restoreFocus: _hasFocusIndicator);

        if (FileOperationRefreshPolicy.ShouldRefreshFolder(request, folder))
            RefreshCurrentFolder();
    }

    internal static bool ShouldClearFilterAfterOperation(
        FileOperationRequest request, string? currentFolder)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Kind is not (FileOperationKind.Move
                or FileOperationKind.Delete or FileOperationKind.DeletePermanently)
            || string.IsNullOrWhiteSpace(currentFolder))
            return false;

        string folder = Path.TrimEndingDirectorySeparator(currentFolder);
        return request.MergeSourceDirectory is { } mergeSource
            && string.Equals(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(mergeSource)),
                folder, StringComparison.OrdinalIgnoreCase)
            || request.Sources.Any(path =>
            !string.IsNullOrWhiteSpace(path)
            && string.Equals(
                Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)),
                folder, StringComparison.OrdinalIgnoreCase))
            || request.Kind == FileOperationKind.Move
            && !string.IsNullOrWhiteSpace(request.Destination)
            && string.Equals(
                Path.TrimEndingDirectorySeparator(request.Destination), folder,
                StringComparison.OrdinalIgnoreCase);
    }

    private void ShowFilterOverlay()
    {
        if (!_filterListView.Visible)
        {
            _filterUsesNativeColumns = !_managedDetailsListView.Visible;
            _nativeFilterColumnsLoaded = false;
            _nativeFilterColumnOrder = [];
            ++_filterColumnOrderGeneration;
        }
        int horizontalOrigin = !_filterUsesNativeColumns
            && _managedDetailsListView.Visible
            ? GetListHorizontalOrigin(_managedDetailsListView)
            : 0;
        if (!_filterUsesNativeColumns)
            SyncFilterColumns();
        if (!_filterBar.Visible)
            _filterBar.Visible = true;  // WinForms resizes _hostContainer; Resize fires ResizeAllHosts.
        _filterListView.BringToFront(); // above ExplorerHosts inside _hostContainer
        _filterListView.Visible = true;
        _managedDetailsListView.Visible = false;
        if (horizontalOrigin > 0 && _filterListView.IsHandleCreated)
            NativeMethods.SendMessageI(_filterListView.Handle,
                NativeMethods.LVM_SCROLL, new IntPtr(horizontalOrigin), IntPtr.Zero);
    }

    private static int GetListHorizontalOrigin(ListView list)
    {
        if (!list.IsHandleCreated) return 0;
        return Math.Max(0, NativeMethods.GetScrollPos(list.Handle,
            NativeMethods.SB_HORZ));
    }

    private async void OnManagedDetailsVisibleColumnsChanged(object? sender,
        EventArgs e)
    {
        if (!_usingNetworkManagedColumns && ActiveHost is { } host
            && !ExplorerHost.IsNetworkPath(host.GetCurrentPath()))
            _localManagedColumns = _managedDetailsListView.VisibleColumnDefinitions;
        if (_filterUsesNativeColumns && _filterListView.Visible) return;
        SyncFilterColumns();
        if (_filterListView.Visible && !string.IsNullOrEmpty(_filterText))
            await PopulateFilterListAsync(_filterText);
    }

    private void SyncFilterColumns()
    {
        ApplyFilterColumns(_managedDetailsListView.VisibleColumnDefinitions);
    }

    private void OnManagedDetailsColumnOrderChanged(object? sender, EventArgs e)
    {
        if (!_usingNetworkManagedColumns && !_applyingDetailsColumnOrder)
        {
            IReadOnlyList<string> order = _managedDetailsListView.ColumnDisplayOrder;
            if (!_localManagedColumnOrder.SequenceEqual(order, StringComparer.Ordinal))
            {
                _localManagedColumnOrder = order.ToArray();
                DetailsColumnOrderChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        if (!_filterUsesNativeColumns)
            SyncFilterColumnOrder();
    }

    private void OnFilterColumnReordered(object? sender, ColumnReorderedEventArgs e)
    {
        if (e.Header is not { } header || ListViewColumnOrder.IsPinned(header)
            || e.NewDisplayIndex == 0)
        {
            e.Cancel = true;
            return;
        }
        if (_synchronizingFilterColumnOrder || e.Cancel) return;
        CancelFilterRename();
        if (_pendingFilterColumnOrderGeneration == _filterColumnOrderGeneration
            || !_filterListView.IsHandleCreated) return;

        // The native header installs its new order after this notification.
        // Capture it on the next UI turn, and ignore stale notifications if the
        // filter was closed or its columns were replaced in the meantime.
        int generation = _filterColumnOrderGeneration;
        _pendingFilterColumnOrderGeneration = generation;
        _filterListView.BeginInvoke((MethodInvoker)(() =>
        {
            if (_pendingFilterColumnOrderGeneration != generation) return;
            _pendingFilterColumnOrderGeneration = -1;
            if (IsDisposed || Disposing || e.Cancel
                || generation != _filterColumnOrderGeneration)
                return;
            PublishFilterColumnOrder();
        }));
    }

    private void PublishFilterColumnOrder()
    {
        CancelFilterRename();
        string[] order = ListViewColumnOrder.Capture(_filterListView);
        if (_filterUsesNativeColumns)
            _nativeFilterColumnOrder = order;
        else
        {
            var visibleIds = order.ToHashSet(StringComparer.Ordinal);
            _managedDetailsListView.SetColumnDisplayOrder(order.Concat(
                _managedDetailsListView.ColumnDisplayOrder.Where(
                    id => !visibleIds.Contains(id))).ToArray());
        }
        _filterListView.Invalidate(true);
    }

    private void SyncFilterColumnOrder()
    {
        if (_synchronizingFilterColumnOrder) return;
        _filterListView.DragFeedback.CancelDrag();
        _synchronizingFilterColumnOrder = true;
        try
        {
            ListViewColumnOrder.Apply(_filterListView, _filterUsesNativeColumns
                ? _nativeFilterColumnOrder
                : _managedDetailsListView.ColumnDisplayOrder);
        }
        finally
        {
            _synchronizingFilterColumnOrder = false;
        }
        _filterListView.Invalidate(true);
    }

    private void ApplyFilterColumns(
        IReadOnlyList<ManagedDetailsListView.ColumnDefinition> columns,
        bool cancelPendingFilter = true)
    {
        ArgumentNullException.ThrowIfNull(columns);
        bool sameColumns = _filterColumns.SequenceEqual(columns);
        if (sameColumns)
        {
            SyncFilterColumnWidths();
            SyncFilterColumnOrder();
            return;
        }

        string sortColumnId = _filterSortColumn < _filterColumns.Count
            ? _filterColumns[_filterSortColumn].Id
            : "Name";
        if (cancelPendingFilter)
            _filterCancellation?.Cancel();
        SetFilterItems([]);
        _filterColumns = columns;
        ++_filterColumnOrderGeneration;
        _filterListView.Columns.Clear();
        foreach (ManagedDetailsListView.ColumnDefinition column in columns)
            _filterListView.Columns.Add(new ColumnHeader
            {
                Name = column.Id,
                Text = column.Text,
                Width = LogicalToDeviceUnits(column.PreferredWidth),
                TextAlign = column.Alignment,
            });
        SyncFilterColumnWidths();
        SyncFilterColumnOrder();
        _filterSortColumn = Enumerable.Range(0, columns.Count)
            .FirstOrDefault(index => columns[index].Id == sortColumnId, -1);
        if (_filterSortColumn >= 0) return;
        _filterSortColumn = 0;
        _filterSortAscending = true;
    }

    internal void SetFitColumnContents(bool enabled)
    {
        if (_fitColumnContents == enabled) return;
        _fitColumnContents = enabled;
        if (_filterListView.Visible && enabled)
            FitFilterColumnContents();
        else if (!enabled)
            SyncFilterColumnWidths();
        else if (!_managedDetailsListView.Visible && ActiveHost is { } host)
            _ = host.AutoSizeDetailsColumnsAsync();
    }

    private void FitFilterColumnContents()
    {
        if (!_fitColumnContents || !_filterListView.Visible
            || _filterListView.Columns.Count != _filterColumns.Count) return;
        int leading = _filterIcons.ImageSize.Width + LogicalToDeviceUnits(10);
        int[] widths = ListViewContentSizing.MeasureWidths(_filterListView,
            _filterItems.Count, (row, column) => _filterItems[row].DisplayValues[column], leading);
        ListViewContentSizing.ApplyWidths(_filterListView, widths);
    }

    private void SyncFilterColumnWidths()
    {
        if (_fitColumnContents && _filterListView.Visible) return;
        for (int index = 0; index < _filterColumns.Count; index++)
        {
            int width = !_filterUsesNativeColumns
                && _managedDetailsListView.Columns.Count == _filterColumns.Count
                    ? _managedDetailsListView.Columns[index].Width
                    : LogicalToDeviceUnits(_filterColumns[index].PreferredWidth);
            if (width > 0 && _filterListView.Columns[index].Width != width)
                _filterListView.Columns[index].Width = width;
        }
    }

    private void RestartFilterDebounce()
    {
        _filterCancellation?.Cancel();
        _filterSortGeneration++;
        _filterDebounce.Stop();
        _filterDebounce.Start();
    }

    private async Task PopulateFilterListAsync(string filterText)
    {
        var host = ActiveHost;
        if (host is null || !_filterListView.Visible || filterText != _filterText) return;
        string folder = host.GetCurrentPath();

        _filterCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _filterCancellation = cancellation;
        CancellationToken cancellationToken = cancellation.Token;
        int requestId = ++_filterLoadSequence;
        int publishedCount = -1;
        TraceFilterLoad(requestId, folder, filterText, "started");
        bool loadNativeColumns = _filterUsesNativeColumns && !_nativeFilterColumnsLoaded;
        int dpi = host.DeviceDpi;
        bool showHiddenItems = host.HiddenItemsVisible;
        IReadOnlyList<ManagedDetailsListView.ColumnDefinition> columns = _filterColumns;

        // The Shell and rename dialogs can run nested message loops. Do not
        // capture their synchronization context: use the live panel handle for
        // every later read or update of view state, including the sort state.
        bool IsCurrentRequest() => !cancellation.IsCancellationRequested
            && ReferenceEquals(cancellation, _filterCancellation)
            && !IsDisposed && !Disposing && _filterListView.Visible
            && host == ActiveHost && showHiddenItems == host.HiddenItemsVisible
            && string.Equals(folder, host.GetCurrentPath(), StringComparison.OrdinalIgnoreCase)
            && filterText == _filterText;

        try
        {
            if (loadNativeColumns)
            {
                IReadOnlyList<ExplorerShellColumn> nativeColumns =
                    await host.GetVisibleShellColumnsAsync(cancellationToken).ConfigureAwait(false);
                bool loaded = false;
                await RunFilterUiAsync(() =>
                {
                    if (!IsCurrentRequest()) return;
                    if (nativeColumns.Count > 0)
                        ApplyFilterColumns(MapNativeFilterColumns(nativeColumns, dpi), cancelPendingFilter: false);
                    else
                        AppLog.Warn(null, nameof(PopulateFilterListAsync),
                            "The native file view did not provide its visible columns.");
                    _nativeFilterColumnsLoaded = true;
                    columns = _filterColumns;
                    loaded = true;
                }).ConfigureAwait(false);
                if (!loaded) return;
            }

            DirectorySnapshot snapshot = await DirectorySnapshotCache.GetAsync(
                folder, cancellationToken).ConfigureAwait(false);
            TraceFilterLoad(requestId, folder, filterText, "snapshot loaded", snapshot.Items.Count);
            FilterSortState state = default;
            IReadOnlyList<FilterItemData> previousItems = [];
            IReadOnlyList<FilterItemData>? reusableItems = null;
            bool alreadyOrdered = false;
            bool prepared = false;
            await RunFilterUiAsync(() =>
            {
                if (!IsCurrentRequest() || !ReferenceEquals(columns, _filterColumns)) return;
                state = CaptureFilterSortState();
                previousItems = _filterItems;
                reusableItems = ReferenceEquals(snapshot, _preparedFilterSnapshot)
                    && ReferenceEquals(columns, _preparedFilterColumns)
                    && showHiddenItems == _preparedFilterShowHiddenItems
                    && columns.All(static column => column.PropertyKey is null)
                    && filterText.StartsWith(_preparedFilterText, StringComparison.OrdinalIgnoreCase)
                        ? _preparedFilterItems : null;
                alreadyOrdered = state.ColumnId == "Name"
                    && (reusableItems is not null ? _preparedFilterSort == state
                        : state.Ascending && state.FoldersFirst);
                prepared = true;
            }).ConfigureAwait(false);
            if (!prepared) return;
            IReadOnlyList<FilterItemData> items = await Task.Run(() =>
            {
                IReadOnlyList<FilterItemData> matches = reusableItems is null
                    ? BuildFilterItems(snapshot, filterText, columns, cancellationToken, showHiddenItems)
                    : reusableItems.Where(item => item.Name.Contains(filterText,
                        StringComparison.OrdinalIgnoreCase)).ToArray();
                cancellationToken.ThrowIfCancellationRequested();
                // BuildFilterItems already produces ascending Name order with
                // folders first; narrowing preserves the order of its source.
                return alreadyOrdered ? matches
                    : BuildSortedFilterItems(matches, previousItems, state, cancellationToken);
            }, cancellationToken).ConfigureAwait(false);

            // Check ordering and publish in the same UI turn. A sort change
            // while dispatching must trigger a new sort, not discard the query.
            while (true)
            {
                bool current = false;
                bool published = false;
                FilterSortState currentState = state;
                await RunFilterUiAsync(() =>
                {
                    if (!IsCurrentRequest() || !ReferenceEquals(columns, _filterColumns)) return;
                    current = true;
                    currentState = CaptureFilterSortState();
                    if (state != currentState)
                    {
                        previousItems = _filterItems;
                        return;
                    }
                    PublishResortedFilterItems(items);
                    EnsureFilterKeyboardSelection();
                    _preparedFilterSnapshot = snapshot;
                    _preparedFilterColumns = columns;
                    _preparedFilterItems = items;
                    _preparedFilterText = filterText;
                    _preparedFilterShowHiddenItems = showHiddenItems;
                    _preparedFilterSort = state;
                    publishedCount = items.Count;
                    TraceFilterLoad(requestId, folder, filterText, "results displayed", publishedCount);
                    published = true;
                }).ConfigureAwait(false);
                if (!current || published) return;
                state = currentState;
                IReadOnlyList<FilterItemData> unsorted = items;
                items = await Task.Run(() => BuildSortedFilterItems(unsorted,
                    previousItems, state, cancellationToken), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            AppLog.Debug(ex, nameof(PopulateFilterListAsync),
                $"Could not enumerate \"{folder}\" while filtering.");
            return;
        }
        catch (Exception ex)
        {
            AppLog.Warn(ex, nameof(PopulateFilterListAsync),
                $"Filtering failed for \"{folder}\".");
            return;
        }
        finally
        {
            if (publishedCount < 0)
                TraceFilterLoad(requestId, folder, filterText,
                    cancellation.IsCancellationRequested ? "cancelled" : "not published");
            await RunFilterUiAsync(() =>
            {
                if (ReferenceEquals(cancellation, _filterCancellation))
                    _filterCancellation = null;
            }).ConfigureAwait(false);
            cancellation.Dispose();
        }
    }

    private static IReadOnlyList<ManagedDetailsListView.ColumnDefinition>
        MapNativeFilterColumns(IReadOnlyList<ExplorerShellColumn> nativeColumns,
            int deviceDpi)
    {
        ArgumentNullException.ThrowIfNull(nativeColumns);
        int dpi = Math.Max(96, deviceDpi);
        return nativeColumns.Select(column =>
        {
            string id = GetManagedColumnId(column);
            int logicalWidth = Math.Max(48,
                (int)Math.Round(Math.Max(1, column.Width) * 96.0 / dpi));
            // The Shell's width is only the starting width. Use the same
            // minimum as local folders so these columns can still be narrowed.
            return new ManagedDetailsListView.ColumnDefinition(
                id, column.DisplayName, logicalWidth,
                ManagedDetailsListView.MinimumColumnWidth,
                id == "Size" ? HorizontalAlignment.Right
                    : HorizontalAlignment.Left,
                id is "Name" or "DateModified" or "Type" or "Size"
                    or "DateCreated" or "Attributes" or "Extension"
                    or "FullPath" ? null : column.Key);
        }).OrderByDescending(static column => column.Id == "Name").ToArray();
    }

    private static string GetManagedColumnId(ExplorerShellColumn column) =>
        column.CanonicalName switch
        {
            "System.ItemNameDisplay" or "System.FileName" => "Name",
            "System.DateModified" => "DateModified",
            "System.ItemTypeText" or "System.ItemType" => "Type",
            "System.Size" => "Size",
            "System.DateCreated" => "DateCreated",
            "System.FileAttributes" => "Attributes",
            "System.FileExtension" => "Extension",
            "System.ItemPathDisplay" => "FullPath",
            _ => string.IsNullOrWhiteSpace(column.CanonicalName)
                ? $"{column.Key.fmtid:N}:{column.Key.pid}"
                : column.CanonicalName,
        };

    private void SetFilterItems(IReadOnlyList<FilterItemData> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        BindFilterItems(SortFilterItems(items));
    }

    private void BindFilterItems(IReadOnlyList<FilterItemData> sortedItems)
    {
        InvalidateSelectionPaths();
        CancelFilterRename();
        _filterSortGeneration++;

        _filterListView.BeginUpdate();
        try
        {
            _hoveredFilterItemIndex = -1;
            // Clear native selection and focus while their old virtual indexes
            // still exist. Shrinking the list first can make a queued WinForms
            // notification request an item beyond the new VirtualListSize.
            _filterListView.SelectedIndices.Clear();
            if (_filterListView.FocusedItem is { } focusedItem)
                focusedItem.Focused = false;
            _filterItems = sortedItems;
            _filterVirtualItemCache.Clear();
            _filterListView.VirtualListSize = sortedItems.Count;
        }
        finally
        {
            _filterListView.EndUpdate();
        }
        FitFilterColumnContents();
        _filterListView.Invalidate();
        RefreshCommandAvailability();
    }

    private IReadOnlyList<FilterItemData> SortFilterItems(
        IReadOnlyList<FilterItemData> items) =>
        BuildSortedFilterItems(items, _filterItems, CaptureFilterSortState());

    private static int CompareText(string left, string right) =>
        string.Compare(left, right, StringComparison.OrdinalIgnoreCase);

    private void OnRetrieveFilterItem(object? sender, RetrieveVirtualItemEventArgs e)
    {
        if (e.ItemIndex < 0 || e.ItemIndex >= _filterItems.Count)
        {
            e.Item = new ListViewItem();
            return;
        }

        e.Item = _filterVirtualItemCache.GetOrCreate(e.ItemIndex, () =>
        {
            FilterItemData item = _filterItems[e.ItemIndex];
            return new ListViewItem(item.DisplayValues)
            {
                Tag = item.FullPath,
                ImageIndex = GetFilterIconIndex(item),
            };
        });
    }

    private int GetFilterIconIndex(FilterItemData item)
    {
        string extension = Path.GetExtension(item.Name);
        string key = item.IsDirectory ? "<folder>"
            : string.IsNullOrEmpty(extension) ? "<file>" : extension;
        if (_filterIconIndexes.TryGetValue(key, out int existing))
            return existing;

        var info = new NativeMethods.SHFILEINFOW();
        uint attributes = item.IsDirectory
            ? NativeMethods.FILE_ATTRIBUTE_DIRECTORY
            : NativeMethods.FILE_ATTRIBUTE_NORMAL;
        int iconIndex;
        if (NativeMethods.SHGetFileInfoW(item.Name, attributes, ref info,
                (uint)Marshal.SizeOf<NativeMethods.SHFILEINFOW>(),
                NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_SMALLICON
                | NativeMethods.SHGFI_USEFILEATTRIBUTES) == IntPtr.Zero
            || info.hIcon == IntPtr.Zero)
        {
            using Bitmap fallback = SystemIcons.Application.ToBitmap();
            _filterIcons.Images.Add(fallback);
            iconIndex = _filterIcons.Images.Count - 1;
        }
        else
        {
            try
            {
                using Icon icon = Icon.FromHandle(info.hIcon);
                using Bitmap bitmap = icon.ToBitmap();
                _filterIcons.Images.Add(bitmap);
                iconIndex = _filterIcons.Images.Count - 1;
            }
            catch (Exception ex) when (ex is ArgumentException
                or ExternalException)
            {
                AppLog.Debug(ex, nameof(GetFilterIconIndex),
                    $"Could not load the icon for \"{item.Name}\".");
                using Bitmap fallback = SystemIcons.Application.ToBitmap();
                _filterIcons.Images.Add(fallback);
                iconIndex = _filterIcons.Images.Count - 1;
            }
            finally
            {
                NativeMethods.DestroyIcon(info.hIcon);
            }
        }

        _filterIconIndexes[key] = iconIndex;
        return iconIndex;
    }

    private string? GetFilterPathAt(int index) => index >= 0 && index < _filterItems.Count
        ? _filterItems[index].FullPath
        : null;

    private static List<FilterItemData> BuildFilterItems(
        DirectorySnapshot snapshot,
        string filterText,
        IReadOnlyList<ManagedDetailsListView.ColumnDefinition> columns,
        CancellationToken cancellationToken,
        bool showHiddenItems)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(columns);
        var items = new List<FilterItemData>();
        var comparison = StringComparison.OrdinalIgnoreCase;
        ManagedDetailsListView.ColumnDefinition[] propertyColumns = columns
            .Where(static column => column.PropertyKey is not null).ToArray();
        var displayCache = new ManagedDetailsListView.RowDisplayValueCache();

        // Issue #4: Single-pass filtering instead of chained .Where().OrderBy().ToArray()
        // to reduce allocations on every keystroke and folder load
        foreach (DirectorySnapshotItem child in snapshot.Items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            
            // Skip hidden items if needed
            if (!showHiddenItems && (child.Attributes & FileAttributes.Hidden) != 0)
                continue;
            
            // Skip items that don't match the filter
            if (!child.Name.Contains(filterText, comparison))
                continue;
            
            items.Add(CreateFilterItem(child, columns, propertyColumns, displayCache));
        }

        // Sort in-place: directories first, then by name
        items.Sort((a, b) =>
        {
            int dirCmp = (a.IsDirectory ? 0 : 1).CompareTo(b.IsDirectory ? 0 : 1);
            if (dirCmp != 0) return dirCmp;
            return StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
        });

        return items;
    }

    private readonly record struct FilterItemData(
        string Name, string Type, string FullPath, bool IsDirectory,
        long Length, DateTime LastWriteTime, DateTime CreationTime,
        FileAttributes Attributes, string Extension, string[] DisplayValues);

    private sealed class FilterListView : ListView
    {
        private readonly ListViewScrollBar _verticalScrollBar;
        internal ListViewHeaderDragFeedback DragFeedback { get; }

        internal FilterListView(Func<int, bool?> sortAscending)
        {
            DoubleBuffered = true;
            OwnerDraw = true;
            _verticalScrollBar = new ListViewScrollBar(this);
            DragFeedback = new ListViewHeaderDragFeedback(this, sortAscending);
        }

        protected override void OnVirtualItemsSelectionRangeChanged(
            ListViewVirtualItemsSelectionRangeChangedEventArgs e)
        {
            ListViewRowBackground.InvalidateRows(this, e.StartIndex, e.EndIndex);
            base.OnVirtualItemsSelectionRangeChanged(e);
        }

        protected override void WndProc(ref Message message)
        {
            if (DragFeedback?.ProcessListMessage(ref message) == true) return;
            base.WndProc(ref message);
            DragFeedback?.ObserveNotification(ref message);
            ListViewHeaderBackground.ObserveNotification(this, ref message);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                DragFeedback.Dispose();
                _verticalScrollBar.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    internal ExplorerHost? ActiveHost
        => _active >= 0 && _active < _hosts.Count ? _hosts[_active] : null;

    private static string FolderLabel(string path)
    {
        if (string.IsNullOrEmpty(path)) return "New tab";
        if (ShellLocation.IsVirtualFolder(path)) return ShellLocation.GetDisplayName(path);
        string name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar));
        return string.IsNullOrEmpty(name) ? path.TrimEnd(Path.DirectorySeparatorChar) : name;
    }

    private void UpdateCommandBarToggles()
    {
        RefreshCommandAvailability();
        var host = ActiveHost;
        _explorerCommandBand.SetPreviewPaneVisible(_previewRegion.Visible);
        _commandBar.UpdateViewToggles(
            detailsPane:    _detailsPanel.Visible,
            previewPane:    _previewRegion.Visible,
            navPane:        host?.IsNavPaneVisible ?? true,
            compactView:    host?.CompactViewEnabled ?? false,
            checkboxes:     host?.ItemCheckBoxesEnabled ?? false,
            fileExtensions: host?.FileExtensionsVisible ?? true,
            hiddenItems:    host?.HiddenItemsVisible ?? false,
            quickLook:      ExplorerHost.QuickLookEnabled);
    }

    private void RefreshCommandAvailability()
    {
        // Filter columns are initialized before the folder command band exists.
        if (IsDisposed || Disposing || _explorerCommandBand is null) return;
        if (ActiveArchive is { } archive)
        {
            var archiveState = new PaneCommandState(!archive.IsBusy, true, false, !archive.IsBusy,
                new(archive.ArchivePath, archive.ItemCount, archive.SelectionCount, [], SelectionCapabilities.None),
                false, ArchiveMode: true);
            _commandBar.UpdateCommandState(archiveState);
            _explorerCommandBand.UpdateCommandState(archiveState);
            return;
        }
        ExplorerHost? host = ActiveHost;
        string path = host?.GetCurrentPathForPolling() ?? string.Empty;
        bool hasLocation = !IsInitialLoading && host is not null
            && !string.IsNullOrWhiteSpace(path);
        bool ready = hasLocation && host!.NetworkStatus is not
            (NetworkPathStatus.Checking or NetworkPathStatus.Unavailable);
        ShellSelectionSnapshot fileListSelection = ShellSelectionSnapshot.Empty;
        ShellSelectionSnapshot? navigation = host?.GetNavigationCommandSelectionSnapshot();
        if (ready)
        {
            if (_filterListView.Visible || IsManagedDetailsViewActive)
            {
                string[] paths = GetSelectedPaths(host!);
                int itemCount = _filterListView.Visible
                    ? _filterListView.VirtualListSize
                    : _managedDetailsListView.FileItemCount;
                fileListSelection = new(path, itemCount, paths.Length, paths, SelectionCapabilities.All);
            }
            else
            {
                ShellSelectionSnapshot snapshot = host!.GetCommandSelectionSnapshot();
                if (string.Equals(path, snapshot.FolderPath, StringComparison.OrdinalIgnoreCase))
                    fileListSelection = snapshot;
            }
        }

        string destination = navigation is null ? path
            : navigation.Paths.FirstOrDefault() ?? string.Empty;
        var state = new PaneCommandState(ready, hasLocation,
            PaneCommandState.IsFileSystemLocation(destination),
            PaneCommandState.HasParentFolder(path), navigation ?? fileListSelection, FileClipboard.ContainsFiles,
            _historyState.Undo.Available, _historyState.Redo.Available,
            FileListSelection: fileListSelection);
        _commandBar.UpdateCommandState(state);
        _explorerCommandBand.UpdateCommandState(state);
    }

    private void ApplyActiveTabViewSettings()
    {
        ApplyManagedDetailsDisplaySettings();
        ActiveHost?.RefreshItemCountStatus(force: true);
        UpdateCommandBarToggles();
    }

    private void ApplyManagedDetailsDisplaySettings()
    {
        if (ActiveHost is not { } host) return;

        _managedDetailsListView.ApplyShellDisplaySettings(
            compactMode: host.CompactViewEnabled,
            showItemCheckBoxes: host.ItemCheckBoxesEnabled,
            showFileExtensions: host.FileExtensionsVisible,
            showHiddenItems: host.HiddenItemsVisible);
    }

    // ── Command bar dispatch ─────────────────────────────────────────────────

    internal void ExecuteCommand(CommandBar.Cmd cmd) => OnCommandIssued(this, cmd);

    private void ShowSelectedProperties(ExplorerHost? host)
    {
        if (host is not null && (_filterListView.Visible || IsManagedDetailsViewActive))
        {
            ShowPathProperties(GetSelectedPaths(host));
            return;
        }

        host?.ShowProperties();
    }

    private void ShowPathProperties(IReadOnlyList<string> paths)
    {
        UseShellItemContextMenu(paths, this, (contextMenu, _) =>
        {
            IntPtr ownerWindow = FindForm()?.Handle ?? Handle;
            if (!ShellContextMenu.TryInvokeNamedShellCommand(
                    contextMenu, ownerWindow, prepareExtensionVerbs: true,
                    verbs: ["properties"]))
                AppLog.Warn(null, nameof(ShowPathProperties),
                    "Windows did not open Properties for the selected item(s).");
        });
    }

    private void ExecuteSelectionCommand(CommandBar.Cmd command, ExplorerHost? host)
    {
        UseFileListCommandSelection();
        if (_filterListView.Visible)
        {
            ChangeListSelection(_filterListView, command);
            return;
        }

        if (IsManagedDetailsViewActive)
        {
            if (command == CommandBar.Cmd.SelectAll)
                _managedDetailsListView.SelectAllItems();
            else
                ChangeListSelection(_managedDetailsListView, command);
            return;
        }

        switch (command)
        {
            case CommandBar.Cmd.SelectAll: host?.SelectAll(); break;
            case CommandBar.Cmd.SelectNone: host?.SelectNone(); break;
            case CommandBar.Cmd.InvertSelection: host?.InvertSelection(); break;
        }
    }

    private static void ChangeListSelection(ListView list, CommandBar.Cmd command)
    {
        if (command == CommandBar.Cmd.SelectNone)
        {
            list.SelectedIndices.Clear();
            return;
        }

        HashSet<int>? selected = command == CommandBar.Cmd.InvertSelection
            ? list.SelectedIndices.Cast<int>().ToHashSet()
            : null;
        int count = list.VirtualMode ? list.VirtualListSize : list.Items.Count;
        list.BeginUpdate();
        try
        {
            for (int index = 0; index < count; index++)
                list.Items[index].Selected = selected is null || !selected.Contains(index);
        }
        finally { list.EndUpdate(); }
    }

    private void OnCommandIssued(object? sender, CommandBar.Cmd cmd)
    {
        if (TryHandleArchiveCommand(cmd)) return;
        if (cmd is CommandBar.Cmd.Undo or CommandBar.Cmd.Redo)
        {
            ShellHistoryAction action = cmd == CommandBar.Cmd.Undo ? ShellHistoryAction.Undo : ShellHistoryAction.Redo;
            if (_historyState.GetCommand(action).Available) HistoryRequested?.Invoke(this, action);
            return;
        }
        if (cmd == CommandBar.Cmd.TaskManager)
        {
            OpenTaskManager();
            return;
        }
        if (cmd == CommandBar.Cmd.WindowsSettings)
        {
            OpenWindowsSettings();
            return;
        }
        if (cmd == CommandBar.Cmd.FileSearch)
        {
            FileSearchRequested?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (cmd == CommandBar.Cmd.KeyboardShortcuts)
        {
            KeyboardShortcutsRequested?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (cmd is CommandBar.Cmd.FocusLeftPane or CommandBar.Cmd.FocusRightPane)
        {
            PaneFocusRequested?.Invoke(this, cmd == CommandBar.Cmd.FocusLeftPane);
            return;
        }
        if (cmd == CommandBar.Cmd.EqualizePanes)
        {
            EqualizePanesRequested?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (cmd == CommandBar.Cmd.ToggleNavigationPanes)
        {
            NavigationPanesToggleRequested?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (IsInitialLoading && cmd is not (CommandBar.Cmd.Exit
            or CommandBar.Cmd.Help or CommandBar.Cmd.About
            or CommandBar.Cmd.ViewLog or CommandBar.Cmd.Settings))
            return;
        var host = ActiveHost;
        if (cmd is CommandBar.Cmd.SelectAll or CommandBar.Cmd.SelectNone
            or CommandBar.Cmd.InvertSelection)
        {
            ExecuteSelectionCommand(cmd, host);
            return;
        }
        if (cmd is CommandBar.Cmd.CopyToOtherPane
            or CommandBar.Cmd.MoveToOtherPane)
        {
            if (host is not null)
                RequestTransferToOtherPane(
                    cmd == CommandBar.Cmd.CopyToOtherPane
                        ? FileOperationKind.Copy : FileOperationKind.Move,
                    host.GetNavigationCommandSelectionSnapshot()?.Paths ?? GetSelectedPaths(host));
            return;
        }
        if (TryExecuteNavigationCommand(cmd, host)) return;
        if (cmd == CommandBar.Cmd.Rename && _filterListView.Visible)
        {
            BeginFilterRename();
            return;
        }
        if (cmd == CommandBar.Cmd.Delete && _filterListView.Visible)
        {
            if (host is not null)
                OperationManager.Current?.Start(
                    ModifierKeys.HasFlag(Keys.Shift)
                        ? FileOperationKind.DeletePermanently
                        : FileOperationKind.Delete,
                    GetSelectedPaths(host));
            return;
        }
        if (_filterListView.Visible && host is not null)
        {
            // The filtered list owns selection while it covers the native view.
            // Clipboard commands must use the same items as the toolbar state.
            switch (cmd)
            {
                case CommandBar.Cmd.Cut:
                case CommandBar.Cmd.Copy:
                    CopyManagedPathsToClipboard(GetSelectedPaths(host), cut: cmd == CommandBar.Cmd.Cut);
                    return;
                case CommandBar.Cmd.CopyPaths:
                    IReadOnlyList<string> paths = GetSelectedPaths(host);
                    if (paths.Count > 0) Clipboard.SetText(string.Join(Environment.NewLine, paths));
                    return;
            }
        }
        if (TryExecuteManagedDetailsCommand(cmd, host)) return;

        switch (cmd)
        {
            // File operations
            case CommandBar.Cmd.NewFolder:      host?.CreateNewFolder();  break;
            case CommandBar.Cmd.NewTab:         AddTab(CurrentPath());    break;
            case CommandBar.Cmd.CloseTab:
                CloseTab(_active);
                FocusActiveFileView();
                break;
            case CommandBar.Cmd.Cut:            host?.Cut();              break;
            case CommandBar.Cmd.Copy:           host?.Copy();             break;
            case CommandBar.Cmd.CopyPaths:      host?.CopySelectedPaths(); break;
            case CommandBar.Cmd.Paste:          host?.Paste();            break;
            case CommandBar.Cmd.Rename:         host?.Rename();           break;
            case CommandBar.Cmd.Delete:         host?.Delete();           break;
            case CommandBar.Cmd.Properties:     ShowSelectedProperties(host); break;
            case CommandBar.Cmd.EditAddressBar: _pathBar.EditAddress();   break;
            case CommandBar.Cmd.FolderOptions:  OpenFolderOptions();      break;
            case CommandBar.Cmd.Settings:       SettingsRequested?.Invoke(this, EventArgs.Empty); break;
            case CommandBar.Cmd.Help:           _ = OpenHelpPageAsync();  break;
            case CommandBar.Cmd.About:          ShowAbout();              break;
            case CommandBar.Cmd.ViewLog:
                AppLog.OpenLogFile();
                break;
            case CommandBar.Cmd.SetHotkey:      SetHotkeyRequested?.Invoke(this, EventArgs.Empty); break;
            case CommandBar.Cmd.ToggleStartWithWindows:
                StartWithWindowsToggled?.Invoke(this, EventArgs.Empty);
                break;
            case CommandBar.Cmd.ToggleMinimizeToTray:
                MinimizeToTrayToggled?.Invoke(this, EventArgs.Empty);
                break;
            case CommandBar.Cmd.GoToParent:     host?.NavigateUp();                               break;
            case CommandBar.Cmd.Refresh:        RefreshCurrentFolder();                           break;
            case CommandBar.Cmd.MirrorToOther:
                MirrorToOtherRequested?.Invoke(this, CurrentPath());
                break;
            case CommandBar.Cmd.ComparePanes:
                ComparePanesRequested?.Invoke(this, EventArgs.Empty);
                break;

            // View modes
            case CommandBar.Cmd.ViewDetails:
                SetManagedBackgroundView(4, null); // FVM_DETAILS
                break;
            case CommandBar.Cmd.ViewList:
                SetManagedBackgroundView(3, null); // FVM_LIST
                break;
            case CommandBar.Cmd.ViewTiles:
                SetManagedBackgroundView(6, null); // FVM_TILE
                break;
            case CommandBar.Cmd.ViewPictures:
                SetPictureView();
                break;
            case CommandBar.Cmd.ViewIcons:
                SetManagedBackgroundView(1, 96); // FVM_ICON
                break;
            case CommandBar.Cmd.ViewMediumIcons:
                SetManagedBackgroundView(1, 48); // FVM_ICON
                break;
            case CommandBar.Cmd.ViewSmallIcons:
                // Modern Explorer implements Small icons as FVM_ICON with a
                // 16-pixel image size; legacy FVM_SMALLICON is ignored.
                SetManagedBackgroundView(1, 16);
                break;
            case CommandBar.Cmd.ViewContent:
                SetManagedBackgroundView(8, null); // FVM_CONTENT
                break;

            // Pane toggles
            case CommandBar.Cmd.ToggleDetailsPane:
                _detailsPanel.Visible = !_detailsPanel.Visible;
                if (!_detailsPanel.Visible) _detailsPanel.ShowItem(null);
                UpdateCommandBarToggles();
                break;
            case CommandBar.Cmd.TogglePreviewPane:
                bool showPreviewPane = !_previewRegion.Visible;
                _content.SuspendLayout();
                _previewRegion.Visible = showPreviewPane;
                _content.ResumeLayout(performLayout: true);
                if (_previewRegion.Visible)
                {
                    ConstrainPreviewPaneWidth();
                    _previewPanel.Preview(GetSelectedPathForPreview());
                }
                else
                    _previewPanel.Preview(null);
                UpdateCommandBarToggles();
                break;

            // Show submenu
            case CommandBar.Cmd.ShowNavPane:
                if (FindForm() is { } form && (!form.Visible || !form.Enabled))
                    break;
                host?.ToggleNavPane();
                UpdateCommandBarToggles();
                break;
            case CommandBar.Cmd.ShowCompactView:
                host?.ToggleCompactView();
                ApplyActiveTabViewSettings();
                break;
            case CommandBar.Cmd.ShowCheckboxes:
                host?.ToggleItemCheckBoxes();
                ApplyActiveTabViewSettings();
                break;
            case CommandBar.Cmd.ShowFileExtensions:
                host?.ToggleFileExtensions();
                ApplyActiveTabViewSettings();
                break;
            case CommandBar.Cmd.ShowHiddenItems:
                host?.ToggleHiddenItems();
                ApplyActiveTabViewSettings();
                if (_filterListView.Visible && !string.IsNullOrEmpty(_filterText))
                    RestartFilterDebounce();
                break;

            case CommandBar.Cmd.ToggleQuickLook:
                ExplorerHost.QuickLookEnabled = !ExplorerHost.QuickLookEnabled;
                QuickLookToggled?.Invoke(this, EventArgs.Empty);
                UpdateCommandBarToggles();
                break;

            case CommandBar.Cmd.Exit:
                ExitRequested?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    private static void OpenFolderOptions()
        => ExplorerOptions.Open();

    private static void OpenTaskManager()
    {
        try
        {
            using Process? process = Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "Taskmgr.exe"),
                UseShellExecute = true,
            });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception
            or InvalidOperationException)
        {
            AppLog.Warn(ex, nameof(OpenTaskManager),
                "Could not open Windows Task Manager.");
        }
    }

    private static void OpenWindowsSettings()
    {
        try
        {
            using Process? process = Process.Start(new ProcessStartInfo
            {
                FileName = "ms-settings:",
                UseShellExecute = true,
            });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception
            or InvalidOperationException)
        {
            AppLog.Warn(ex, nameof(OpenWindowsSettings),
                "Could not open Windows Settings.");
        }
    }

    private async Task OpenHelpPageAsync(CancellationToken cancellationToken = default)
    {
        string? helpPath;

        try
        {
            helpPath = await ResolveHelpPagePathAsync(
                AppContext.BaseDirectory, GetHelpRecoveryDirectory(), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            AppLog.Warn(ex, nameof(OpenHelpPageAsync),
                "Could not recover the MultiExplorer help page.");
            ShowHelpUnavailable();
            return;
        }

        if (helpPath is null)
        {
            AppLog.Warn(null, nameof(OpenHelpPageAsync),
                "The installed and embedded MultiExplorer help files are unavailable.");
            ShowHelpUnavailable();
            return;
        }

        try
        {
            _helpViewerController ??= new FilePreviewController(viewerShutdown: _viewerShutdown);
            await _helpViewerController.ToggleAsync(this, FileViewerMode.BuiltIn, helpPath, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            AppLog.Warn(ex, nameof(OpenHelpPageAsync),
                "Could not display the MultiExplorer help page.");
            ShowHelpUnavailable();
        }
    }

    internal static async Task<string?> ResolveHelpPagePathAsync(
        string applicationDirectory,
        string recoveryDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(recoveryDirectory);

        string installedPath = Path.Combine(applicationDirectory, HelpFileName);
        if (File.Exists(installedPath)) return installedPath;

        await HelpFileGate.WaitAsync(cancellationToken);
        try
        {
            string recoveredPath = Path.Combine(recoveryDirectory, HelpFileName);
            if (File.Exists(recoveredPath)) return recoveredPath;

            await using Stream? embeddedHelp = typeof(PanelView).Assembly
                .GetManifestResourceStream(HelpResourceName);
            if (embeddedHelp is null) return null;

            Directory.CreateDirectory(recoveryDirectory);
            string stagingPath = Path.Combine(
                recoveryDirectory, $".{HelpFileName}.{Guid.NewGuid():N}.tmp");

            try
            {
                await using (var destination = new FileStream(
                    stagingPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 4096,
                    FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    await embeddedHelp.CopyToAsync(destination, cancellationToken);
                }

                File.Move(stagingPath, recoveredPath, overwrite: true);
                AppLog.Debug(nameof(ResolveHelpPagePathAsync),
                    $"Recovered the missing help page to \"{recoveredPath}\".");
                return recoveredPath;
            }
            finally
            {
                try
                {
                    if (File.Exists(stagingPath)) File.Delete(stagingPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    AppLog.Debug(ex, nameof(ResolveHelpPagePathAsync),
                        "Could not remove a temporary help recovery file.");
                }
            }
        }
        finally
        {
            HelpFileGate.Release();
        }
    }

    private static string GetHelpRecoveryDirectory()
    {
        Version? version = typeof(PanelView).Assembly.GetName().Version;
        string versionFolder = version?.ToString(3) ?? "Unknown";
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MultiExplorer",
            "Help",
            versionFolder);
    }

    private void ShowHelpUnavailable()
    {
        MessageBox.Show(
            this,
            "MultiExplorer could not display its help page. Check the application log " +
            "for details.",
            "Help unavailable",
            MessageBoxButtons.OK,
            MessageBoxIcon.Warning);
    }

    private void ShowQuickLookUnavailable(QuickLookFailure failure)
    {
        string message = failure switch
        {
            QuickLookFailure.NotInstalled =>
                "QuickLook could not be found. If it is installed, start QuickLook and press Space again. You can download it from the QuickLook project page:",
            QuickLookFailure.NotRunning =>
                "QuickLook is installed but is not running. Start QuickLook, then press Space again.",
            _ =>
                "MultiExplorer could not communicate with QuickLook. Ensure QuickLook is running, then press Space again.",
        };

        using var dialog = new Form
        {
            Text            = "QuickLook unavailable",
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox     = false,
            MinimizeBox     = false,
            ShowInTaskbar   = false,
            StartPosition   = FormStartPosition.CenterParent,
            ClientSize      = new Size(520, 190),
            Font            = SystemFonts.MessageBoxFont ?? new Font("Segoe UI", 9f),
        };

        var messageLabel = new Label
        {
            Text      = message,
            Dock      = DockStyle.Fill,
            AutoSize  = true,
            MaximumSize = new Size(472, 0),
        };
        var link = new LinkLabel
        {
            Text     = QuickLookProjectUrl,
            AutoSize = true,
            TabStop  = true,
        };
        link.LinkClicked += (_, _) => OpenWebLink(QuickLookProjectUrl);

        var okButton = new RoundedButton
        {
            Text         = "OK",
            DialogResult = DialogResult.OK,
            AutoSize     = true,
            MinimumSize  = new Size(88, 30),
            Anchor       = AnchorStyles.Right,
        };

        var layout = new TableLayoutPanel
        {
            Dock        = DockStyle.Fill,
            Padding     = new Padding(24),
            ColumnCount = 1,
            RowCount    = 3,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(messageLabel, 0, 0);
        layout.Controls.Add(link, 0, 1);
        layout.Controls.Add(okButton, 0, 2);

        dialog.AcceptButton = okButton;
        dialog.CancelButton = okButton;
        dialog.Controls.Add(layout);
        ThemeManager.ApplyTo(dialog);
        link.LinkColor       = ThemeManager.AccentText;
        link.ActiveLinkColor = ThemeManager.Accent;
        dialog.Shown += (_, _) => ThemeManager.ApplyNativeWindow(dialog.Handle);
        dialog.ShowDialog(this);
    }

    private static void OpenWebLink(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Warn(ex, nameof(OpenWebLink), $"Could not open {url}.");
        }
    }

    private void ShowAbout() => ShowAboutDialog(this);

    /// <summary>Shows the About dialog; callable from any owner (toolbar button, tray icon, etc.).</summary>
    internal static void ShowAboutDialog(IWin32Window owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        Version? assemblyVersion = typeof(Program).Assembly.GetName().Version;
        string   version         = assemblyVersion?.ToString(3) ?? "Unknown";
        string   exePath   = Environment.ProcessPath ?? "";
        DateTime buildDate = string.IsNullOrEmpty(exePath) ? DateTime.Now
                                 : File.GetLastWriteTime(exePath);

        using var dialog = new Form
        {
            Text            = "About MultiExplorer",
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox     = false,
            MinimizeBox     = false,
            ShowInTaskbar   = false,
            StartPosition   = FormStartPosition.CenterParent,
            ClientSize      = new Size(600, 540),
            Font            = SystemFonts.MessageBoxFont ?? new Font("Segoe UI", 9f),
        };

        var content = new RichTextBox
        {
            Dock           = DockStyle.Fill,
            BorderStyle    = BorderStyle.None,
            ReadOnly       = true,
            DetectUrls     = true,
            HideSelection  = false,
            ShortcutsEnabled = true,
            ScrollBars     = RichTextBoxScrollBars.Vertical,
            WordWrap       = true,
            Margin         = Padding.Empty,
        };

        using var titleFont   = new Font(dialog.Font.FontFamily, 16f, FontStyle.Bold);
        using var sectionFont = new Font(dialog.Font, FontStyle.Bold);

        using var copyMenu = new ContextMenuStrip();
        var copyItem = new ToolStripMenuItem("Copy");
        copyItem.Click += (_, _) => content.Copy();
        var selectAllItem = new ToolStripMenuItem("Select all");
        selectAllItem.Click += (_, _) => content.SelectAll();
        copyMenu.Items.AddRange([copyItem, selectAllItem]);
        copyMenu.Opening += (_, _) => copyItem.Enabled = content.SelectionLength > 0;
        content.ContextMenuStrip = copyMenu;
        content.LinkClicked += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.LinkText))
                OpenWebLink(e.LinkText);
        };

        var okButton = new RoundedButton
        {
            Text         = "OK",
            DialogResult = DialogResult.OK,
            AutoSize     = true,
            MinimumSize  = new Size(88, 30),
            Anchor       = AnchorStyles.Right,
            Margin       = new Padding(0, 16, 0, 0),
        };

        var licenceButton = new RoundedButton
        {
            Text         = "Full licence",
            AutoSize     = true,
            MinimumSize  = new Size(120, 30),
            Margin       = new Padding(0, 16, 12, 0),
        };
        var buttons = new FlowLayoutPanel
        {
            Dock          = DockStyle.Fill,
            AutoSize      = true,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents  = false,
            Margin        = Padding.Empty,
        };
        buttons.Controls.Add(okButton);
        buttons.Controls.Add(licenceButton);

        var layout = new TableLayoutPanel
        {
            Dock        = DockStyle.Fill,
            Padding     = new Padding(24),
            ColumnCount = 1,
            RowCount    = 2,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(content, 0, 0);
        layout.Controls.Add(buttons, 0, 1);

        dialog.AcceptButton = okButton;
        dialog.CancelButton = okButton;
        dialog.Controls.Add(layout);

        // This dialog is built entirely in code, so establish the logical design
        // DPI after its control tree exists.  WinForms can then scale the window,
        // wrapping widths, padding and button size together on the owner's monitor.
        dialog.AutoScaleDimensions = new SizeF(96f, 96f);
        dialog.AutoScaleMode       = AutoScaleMode.Dpi;

        ThemeManager.ApplyTo(dialog);
        ThemeManager.ApplyToolStrip(copyMenu);

        // A single read-only rich edit control keeps all About text selectable while
        // retaining the hierarchy that the former collection of labels provided.
        // Populate it after applying the theme so inserted text uses the correct
        // foreground colour in both light and dark modes.
        content.BackColor = ThemeManager.Background;
        void Append(string value, Font font)
        {
            content.SelectionStart  = content.TextLength;
            content.SelectionLength = 0;
            content.SelectionFont   = font;
            content.SelectionColor  = ThemeManager.Text;
            content.AppendText(value);
        }

        void AppendDetail(string name, string value)
        {
            Append(name + ": ", sectionFont);
            Append(value + Environment.NewLine, dialog.Font);
        }

        Append("MultiExplorer" + Environment.NewLine, titleFont);
        Append("A dual-pane file explorer for Windows" + Environment.NewLine + Environment.NewLine,
               dialog.Font);
        AppendDetail("Original Author", "David Piscopo (dpiscoposter@gmail.com)");
        AppendDetail("Version", version);
        AppendDetail("Last build", $"{buildDate:d MMMM yyyy, h:mm tt}");
        Append(Environment.NewLine + "Public Domain Dedication (CC0 1.0)" + Environment.NewLine, sectionFont);
        Append(
            "MultiExplorer is dedicated to the public domain under the Creative " +
            "Commons CC0 1.0 Universal Public Domain Dedication." +
            Environment.NewLine + Environment.NewLine +
            "You may use, copy, modify, distribute, publish, sublicense, sell, and " +
            "create derivative works from this software for any purpose, including " +
            "commercial purposes, without permission, attribution, or payment of royalties." +
            Environment.NewLine + Environment.NewLine +
            "https://creativecommons.org/publicdomain/zero/1.0/" +
            Environment.NewLine + Environment.NewLine,
            dialog.Font);
        Append("Disclaimer of Warranty and Liability" + Environment.NewLine, sectionFont);
        Append(
            "The software is provided \"AS IS\", without warranty of any kind. " +
            "The author disclaims liability for claims, damages, or other liability " +
            "arising from the software or its use. See Full licence for the complete notice." +
            Environment.NewLine + Environment.NewLine,
            dialog.Font);
        Append("Support" + Environment.NewLine, sectionFont);
        Append(
            "The software is provided without any obligation for support, maintenance, " +
            "updates, enhancements, or modifications." +
            Environment.NewLine + Environment.NewLine,
            dialog.Font);
        Append("Privacy" + Environment.NewLine, sectionFont);
        Append(
            "MultiExplorer operates entirely offline, contains no advertisements, " +
            "and collects no user data, analytics, or personal information." +
            Environment.NewLine + Environment.NewLine,
            dialog.Font);
        Append("Third-party acknowledgement" + Environment.NewLine, sectionFont);
        Append(
            QuickLookAcknowledgementText + Environment.NewLine + Environment.NewLine,
            dialog.Font);
        content.Select(0, 0);

        string aboutRtf = content.Rtf ?? string.Empty;
        bool showingLicence = false;
        licenceButton.Click += (_, _) =>
        {
            if (showingLicence)
            {
                content.Rtf = aboutRtf;
            }
            else
            {
                using Stream stream = typeof(PanelView).Assembly.GetManifestResourceStream("MultiExplorer.License.txt")
                    ?? throw new InvalidOperationException("The embedded MultiExplorer licence is missing.");
                using var reader = new StreamReader(stream);
                content.Clear();
                Append(reader.ReadToEnd(), dialog.Font);
            }
            showingLicence = !showingLicence;
            licenceButton.Text = showingLicence ? "Back to About" : "Full licence";
            dialog.Text = showingLicence ? "MultiExplorer — Full licence" : "About MultiExplorer";
            content.Select(0, 0);
            content.ScrollToCaret();
        };

        dialog.Shown += (_, _) => ThemeManager.ApplyNativeWindow(dialog.Handle);
        dialog.ShowDialog(owner);
    }

    private sealed class PictureNameOverlay : Form
    {
        private readonly Label _label;
        private string _currentName = string.Empty;

        internal PictureNameOverlay()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            BackColor = Color.Black;
            TransparencyKey = BackColor;
            Opacity = 0.9;
            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;
            _label = new Label
            {
                Dock = DockStyle.Fill,
                AutoSize = false,
                ForeColor = Color.White,
                BackColor = Color.FromArgb(160, 32, 32, 32),
                TextAlign = ContentAlignment.MiddleCenter,
                Padding = new Padding(8, 4, 8, 4),
            };
            Controls.Add(_label);
        }

        internal void ShowName(IWin32Window? owner, string name, Point cursor)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            if (_currentName != name)
            {
                _currentName = name;
                _label.Text = name;
            }
            using Graphics graphics = CreateGraphics();
            Size textSize = TextRenderer.MeasureText(graphics, name, Font,
                new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            ClientSize = new Size(textSize.Width + LogicalToDeviceUnits(16),
                textSize.Height + LogicalToDeviceUnits(8));

            Rectangle workingArea = Screen.FromPoint(cursor).WorkingArea;
            Point location = new(cursor.X + LogicalToDeviceUnits(12),
                cursor.Y + LogicalToDeviceUnits(12));
            location.X = Math.Min(location.X, workingArea.Right - Width);
            location.Y = Math.Min(location.Y, workingArea.Bottom - Height);
            Location = location;
            if (!Visible)
                Show(owner);
        }

        internal void HideName()
        {
            if (Visible) Hide();
            _currentName = string.Empty;
        }
    }
}
