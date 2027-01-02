using System;
using System.Collections.Specialized;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using CheckBoxState = System.Windows.Forms.VisualStyles.CheckBoxState;

namespace MultiExplorer;

/// <summary>
/// Application-owned responsive Details view displayed over the Shell file pane.
/// The native ExplorerBrowser remains alive underneath it for navigation, shell
/// integration, and the other native view modes.
/// </summary>
internal sealed partial class ManagedDetailsListView : ListView, ISmoothWheelTarget
{
    private const int AdditionalRowPadding = 5;
    private const int CompactMinimumRowHeight = 24;
    private const int StandardMinimumRowHeight = 32;
    private const int IconPadding = 4;
    private const int MkShift = 0x0004;
    private const int MkControl = 0x0008;
    private const string DropDescriptionFormat = "DropDescription";
    internal const int VirtualizationThreshold = 512;
    private CancellationTokenSource? _loadCancellation;
    private readonly Func<string, CancellationToken, Task<DirectorySnapshot>> _snapshotLoader;
    private CancellationTokenSource? _folderSizeCalculationCancellation;
    // Sizes calculated with Alt+Shift+Enter in the current folder. They survive
    // reloads caused by file changes and are then recalculated.
    private readonly Dictionary<string, long> _calculatedFolderSizes = new(StringComparer.OrdinalIgnoreCase);
    private bool _folderSizesStale;
    private readonly System.Windows.Forms.Timer _fileSystemChangeDebounce;
    private readonly ImageList _rowHeightImageList;
    private readonly DragDropFeedbackWindow _dragFeedbackWindow = new();
    private Bitmap? _rowHeightImage;
    private readonly List<Bitmap> _rowIconImages = [];
    internal const int MaximumCachedRowIcons = 256;
    private int? _fallbackFileIconIndex;
    private readonly Dictionary<string, int> _rowIconIndexes =
        new(StringComparer.OrdinalIgnoreCase);
    private IDisposable? _folderWatchSubscription;
    private int _folderSnapshotUiUpdatePending;
    private string _folderPath = string.Empty;
    private bool _showHiddenItems;
    private bool _showFileExtensions = true;
    private bool _compactMode;
    private bool _synchronizingItemChecks;
    private bool _applyingWidths;
    private bool _headerDividerDragging;
    private bool _hasInputFocus;
    private int _hoveredItemIndex = -1;
    private int _dragPaintItemIndex = -1;
    private string[]? _dragSourcePaths;
    private string _sortColumnId = "Name";
    private bool _sortAscending = true;
    private bool _sortFoldersWithFilesByName;
    private ManagedDetailsGroupColumn? _groupColumn;
    private bool _groupAscending = true;
    private string? _pendingRenamePath;
    private string? _pendingSelectionPath;
    private string? _pendingRenameSourcePath;
    
    // Issue #5: Cache row background color during painting to avoid redundant lookups
    private Color _cachedRowBackColor;
    private int _cachedRowBackColorItemIndex = -1;
    private DateTime _suppressFolderRefreshUntilUtc;
    private long _lastBlankAreaClickTick;
    private Point _lastBlankAreaClickPoint;
    private IReadOnlyList<ManagedFileItem> _entries = [];
    private IReadOnlyList<ManagedFileItem> _displayEntries = [];
    private readonly FolderNavigationPresentation _navigationPresentation;
    private readonly VirtualListItemCache _virtualItemCache = new();
    private int _virtualRowColumnCount = 1;
    private int _editingItemIndex = -1;
    private bool _ownedResourcesDisposed;
    private IReadOnlyList<ColumnDefinition>? _availableColumns;
    // Sorts of large folders run on a background thread; a generation counter
    // lets a newer populate supersede one still in flight so rows, selection,
    // and scroll anchors always reflect the latest state.
    private int _populateGeneration;
    internal const int AsyncPopulateThreshold = 2000;
    private readonly ListViewScrollBar _verticalScrollBar;
    private readonly HeaderWindowHook _headerWindowHook;
    private readonly ListViewHeaderDragFeedback _columnDragFeedback;
    private ColumnChooserPopup? _columnChooserPopup;
    private bool _columnChooserPending;
    private bool _headerMenuPending;
    private DarkShellMenuRenderer? _headerMenuRenderer;
    private string[] _columnDisplayOrder = [];
    private int _columnLayoutGeneration;
    private int _pendingColumnOrderGeneration = -1;
    /// <summary>Smallest width, in logical pixels, a Details column can be resized to.</summary>
    internal const int MinimumColumnWidth = 99;
    private readonly List<ColumnDefinition> _visibleColumns =
    [
        new("Name", "Name", 180, MinimumColumnWidth),
        new("DateModified", "Date modified", 120, MinimumColumnWidth),
        new("Type", "Type", 100, MinimumColumnWidth),
        new("Size", "Size", 80, MinimumColumnWidth, HorizontalAlignment.Right),
    ];

    internal event EventHandler<string>? ItemActivatedPath;
    internal event EventHandler<ManagedContextMenuEventArgs>? ContextMenuRequested;
    internal event EventHandler<ManagedBackgroundContextMenuEventArgs>? BackgroundContextMenuRequested;
    internal event EventHandler<ManagedRenameEventArgs>? RenameRequested;
    internal event EventHandler<CommandBar.Cmd>? CommandRequested;
    internal event EventHandler<string>? QuickLookRequested;
    internal event EventHandler<char>? FilterCharInput;
    internal event EventHandler<string>? DirectoryLoadCompleted;
    internal event EventHandler? VisibleColumnsChanged;
    internal event EventHandler? ColumnOrderChanged;

    internal ManagedDetailsListView() : this(DirectorySnapshotCache.GetAsync) { }

    internal ManagedDetailsListView(Func<string, CancellationToken, Task<DirectorySnapshot>> snapshotLoader)
    {
        ArgumentNullException.ThrowIfNull(snapshotLoader);
        _snapshotLoader = snapshotLoader;
        _navigationPresentation = new(this);
        View = View.Details;
        FullRowSelect = true;
        HideSelection = false;
        LabelEdit = true;
        MultiSelect = true;
        AllowDrop = true;
        AllowColumnReorder = true;
        BorderStyle = BorderStyle.None;
        HeaderStyle = ColumnHeaderStyle.Clickable;
        OwnerDraw = true;
        DoubleBuffered = true;
        _verticalScrollBar = new ListViewScrollBar(this);
        _headerWindowHook = new HeaderWindowHook(this);
        _columnDragFeedback = new ListViewHeaderDragFeedback(this, index =>
            index >= 0 && index < _visibleColumns.Count
                && _visibleColumns[index].Id == _sortColumnId ? _sortAscending : null,
            index => index >= 0 && index < _visibleColumns.Count
                ? LogicalToDeviceUnits(_visibleColumns[index].MinimumWidth) : 0);
        _columnDragFeedback.OrderCommitted += (_, _) => PublishColumnDisplayOrder();
        _rowHeightImageList = new ImageList { ColorDepth = ColorDepth.Depth32Bit };
        SmallImageList = _rowHeightImageList;
        UpdateRowHeight();

        RebuildColumns();

        ItemActivate += OnItemActivate;
        MouseUp += OnMouseUp;
        MouseDown += OnMouseDown;
        MouseMove += OnMouseMove;
        MouseLeave += OnMouseLeave;
        KeyDown += OnKeyDown;
        ItemCheck += OnItemCheck;
        ItemSelectionChanged += OnItemSelectionChanged;
        RetrieveVirtualItem += OnRetrieveVirtualItem;
        AfterLabelEdit += OnAfterLabelEdit;
        DrawColumnHeader += OnDrawColumnHeader;
        DrawItem += OnDrawItem;
        DrawSubItem += OnDrawSubItem;
        ColumnClick += OnColumnClick;
        DragEnter += OnDragEnter;
        DragOver += OnDragOver;
        DragLeave += OnDragLeave;
        DragDrop += OnDragDrop;
        ItemDrag += OnItemDrag;
        ColumnWidthChanging += OnColumnWidthChanging;
        ColumnWidthChanged += OnColumnWidthChanged;
        ClipboardCutState.Changed += OnClipboardCutStateChanged;

        _fileSystemChangeDebounce = new System.Windows.Forms.Timer { Interval = 250 };
        _fileSystemChangeDebounce.Tick += (_, _) =>
        {
            _fileSystemChangeDebounce.Stop();
            Reload(_showHiddenItems);
        };
        InitializeComponent();
    }

    internal string? SelectedPath
    {
        get
        {
            foreach (int index in SelectedIndices)
                if (GetPathAt(index) is { } path) return path;
            return null;
        }
    }

    internal bool HasCompletedLoad(string path) =>
        _navigationPresentation.HasCompletedLoad(path);

    internal bool HasLoadedDirectory(string path) =>
        _navigationPresentation.HasLoadedDirectory(path);

    internal int FileItemCount => _entries.Count;

    internal IReadOnlyList<string> SelectedPaths
    {
        get
        {
            int count = SelectedIndices.Count;
            var paths = new List<string>(count);
            // The indexer restarts the native selected-item walk each time.
            // Enumerating captures all indices in one pass, even after Ctrl+A.
            foreach (int index in SelectedIndices)
            {
                string? path = GetPathAt(index);
                if (path is not null) paths.Add(path);
            }
            return paths;
        }
    }

    /// <summary>Captures the current selection into a new ordinal-ignore-case path set.</summary>
    internal HashSet<string> CollectSelectedPaths() =>
        CollectSelectedPaths(new HashSet<string>(StringComparer.OrdinalIgnoreCase));

    /// <summary>Adds the current selected paths to the supplied set in one pass.</summary>
    internal HashSet<string> CollectSelectedPaths(HashSet<string> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        foreach (int index in SelectedIndices)
        {
            string? path = GetPathAt(index);
            if (path is not null) destination.Add(path);
        }
        return destination;
    }

    internal void SelectAllItems()
    {
        if (VirtualMode)
        {
            // One native message selects every virtual row. Materializing
            // ListViewItems for tens of thousands of rows just to set a state
            // flag would defeat virtualization entirely.
            SetAllItemStates(selected: true);
            return;
        }

        BeginUpdate();
        try
        {
            foreach (ListViewItem item in Items)
                item.Selected = true;
        }
        finally
        {
            EndUpdate();
        }
    }

    private void SetAllItemStates(bool selected)
    {
        if (!IsHandleCreated) return;
        var item = new NativeMethods.LVITEMW
        {
            mask = NativeMethods.LVIF_STATE,
            iItem = -1,
            state = selected ? NativeMethods.LVIS_SELECTED : 0,
            stateMask = NativeMethods.LVIS_SELECTED,
        };
        // LVM_SETITEMSTATE reads the target item from wParam; -1 means every row.
        NativeMethods.SendMessageLv(Handle, NativeMethods.LVM_SETITEMSTATE,
            unchecked((IntPtr)(-1)), ref item);
    }

    internal ManagedDetailsSortColumn? SortColumn => _sortColumnId switch
    {
        "Name" => ManagedDetailsSortColumn.Name,
        "DateModified" => ManagedDetailsSortColumn.DateModified,
        "Type" => ManagedDetailsSortColumn.Type,
        "Size" => ManagedDetailsSortColumn.Size,
        _ => null,
    };

    internal bool IsSortAscending => _sortAscending;

    internal void SetSortFoldersWithFilesByName(bool enabled)
    {
        if (_sortFoldersWithFilesByName == enabled) return;
        ResetRenameRowOrder();
        _sortFoldersWithFilesByName = enabled;
        _ = RefreshDisplayAsync();
        Invalidate(true);
    }

    internal IReadOnlyList<ColumnDefinition> VisibleColumnDefinitions =>
        _visibleColumns.ToArray();

    internal IReadOnlyList<string> ColumnDisplayOrder => _columnDisplayOrder.Length > 0
        ? _columnDisplayOrder.ToArray()
        : _visibleColumns.Select(column => column.Id).ToArray();

    internal void SetColumnDisplayOrder(IReadOnlyList<string> columnIds)
    {
        ArgumentNullException.ThrowIfNull(columnIds);
        _columnDragFeedback.CancelDrag();
        string[] order = ListViewColumnOrder.Normalize(columnIds);
        bool changed = !_columnDisplayOrder.SequenceEqual(order, StringComparer.Ordinal);
        _columnDisplayOrder = order;
        ListViewColumnOrder.Apply(this, order.Length > 0
            ? order : _visibleColumns.Select(column => column.Id).ToArray());
        if (changed)
            ColumnOrderChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnColumnReordered(ColumnReorderedEventArgs e)
    {
        // The native ListView binds its icon/label cell to logical column zero.
        // Keep that cell and its header first, including when another column
        // would otherwise displace it.
        if (e.Header is not { } header || ListViewColumnOrder.IsPinned(header)
            || e.NewDisplayIndex == 0)
        {
            e.Cancel = true;
            return;
        }
        base.OnColumnReordered(e);
        if (e.Cancel || !IsHandleCreated
            || _pendingColumnOrderGeneration == _columnLayoutGeneration)
            return;

        int generation = _columnLayoutGeneration;
        _pendingColumnOrderGeneration = generation;
        // The native header and WinForms update DisplayIndex after this event.
        // Publish the committed visual order without rebuilding rows or scanning.
        BeginInvoke((MethodInvoker)(() =>
        {
            if (_pendingColumnOrderGeneration == generation)
                _pendingColumnOrderGeneration = -1;
            if (IsDisposed || Disposing || !IsHandleCreated
                || generation != _columnLayoutGeneration)
                return;
            PublishColumnDisplayOrder();
        }));
    }

    private void PublishColumnDisplayOrder()
    {
        string[] visibleOrder = ListViewColumnOrder.Capture(this);
        SetColumnDisplayOrder(visibleOrder.Concat(_columnDisplayOrder
            .Where(id => !visibleOrder.Contains(id, StringComparer.Ordinal))).ToArray());
    }

    internal void SetVisibleColumns(IReadOnlyList<ColumnDefinition> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        if (columns.Count == 0 || columns.All(static column => column.Id != "Name"))
            return;
        ColumnDefinition[] normalized = columns
            .OrderBy(column => column.Id != "Name").ToArray();
        if (_visibleColumns.SequenceEqual(normalized)) return;

        _visibleColumns.Clear();
        _visibleColumns.AddRange(normalized);
        if (_visibleColumns.All(column => column.Id != _sortColumnId))
        {
            ResetRenameRowOrder();
            _sortColumnId = "Name";
            _sortAscending = true;
        }
        RebuildColumns();
        VisibleColumnsChanged?.Invoke(this, EventArgs.Empty);
    }

    internal ManagedDetailsGroupColumn? GroupColumn => _groupColumn;

    internal bool IsGroupAscending => _groupAscending;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // A hidden list can acquire its first HWND on a different-DPI monitor
        // from the one used by its constructor. Image lists do not auto-scale.
        UpdateRowHeight();
        // This list is normally hidden while the Shell view starts, so its native
        // handle may be created after the main theme pass has finished. Apply the
        // native theme here as well so Windows draws its scroll bars using the
        // current light or dark colours.
        ThemeManager.ApplyNativeWindow(Handle, includeChildren: false);
        InstallHeaderWindowHook();
        if (_direct3DRequested) TryStartDirect3D();
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        FinishNavigationPresentation();
        ResetSmoothWheel();
        Interlocked.Exchange(ref _folderSnapshotUiUpdatePending, 0);
        _columnLayoutGeneration++;
        // The swap chain is bound to this window; drop it with the handle and
        // rebuild on the next OnHandleCreated when the setting is still on.
        TearDownDirect3DOverlay();
        _headerWindowHook.Detach();
        // Close the separator's cached theme data with the window it was opened for.
        ListViewColumnSeparator.Release(Handle);
        base.OnHandleDestroyed(e);
    }

    protected override void WndProc(ref Message message)
    {
        if (HandleNavigationPresentationInput(ref message)) return;
        PrepareSmoothWheelInput(ref message);
        if (HandleVirtualFeatureInput(ref message)) return;
        TranslateVirtualCheckboxMouse(ref message);
        if (_headerMenuRenderer?.TryHandleMessage(ref message) == true) return;
        if (_columnDragFeedback?.ProcessListMessage(ref message) == true) return;
        try
        {
            base.WndProc(ref message);
        }
        catch (Exception ex) when (ex is NullReferenceException or InvalidOperationException)
        {
            // Permanent diagnostic: pin the failing message and full list state
            // so any future native-state exception is one log line actionable.
            AppLog.Warn(ex, nameof(WndProc),
                $"ListView.WndProc failed for message 0x{message.Msg:X4}.{ProbeListState()} FULL:{ex.StackTrace}");
            throw;
        }
        if (message.Msg == WmPaint) SynchronizeDirect3DSurface();
        if (message.Msg == 0x0100) CorrectVirtualGroupFocus((Keys)message.WParam.ToInt32());
        if (message.Msg is 0x0202 or 0x0205 or 0x0215) ResetSmoothWheel();
        if (message.Msg == 0x0205)
        {
            _smoothContextMenuLocation = null;
            _smoothContextMenuHitLocation = null;
        }
        if (message.Msg is 0x0100 /* WM_KEYDOWN */
            or 0x0114 /* WM_HSCROLL */ or 0x0115 /* WM_VSCROLL */
            or 0x020A /* WM_MOUSEWHEEL */ or 0x020E /* WM_MOUSEHWHEEL */
            or 0x1014 /* LVM_SCROLL */ or 0x1013 /* LVM_ENSUREVISIBLE */)
            QueueDirect3DViewportRefresh();
        TrackHeaderDividerDrag(ref message);
        _columnDragFeedback?.ObserveNotification(ref message);
        ListViewHeaderBackground.ObserveNotification(this, ref message);
    }

    private void TrackHeaderDividerDrag(ref Message message)
    {
        const int WmNotify = 0x004E;
        if (message.Msg != WmNotify || message.LParam == IntPtr.Zero)
            return;

        int code = Marshal.ReadInt32(message.LParam, IntPtr.Size * 2);
        switch (code)
        {
            case -306: // HDN_BEGINTRACKA
            case -326: // HDN_BEGINTRACKW
                _headerDividerDragging = true;
                break;
            case -307: // HDN_ENDTRACKA
            case -327: // HDN_ENDTRACKW
                _headerDividerDragging = false;
                EnforceMinimumColumnWidths();
                break;
        }
    }

    /// <summary>Native row count straight from the control (LVM_GETITEMCOUNT),
    /// used to report managed/native divergence when WinForms throws inside
    /// <see cref="ListView.WndProc(ref Message)"/>.</summary>
    private int NativeItemCount =>
        IsHandleCreated
            ? (int)(nint)NativeMethods.SendMessageI(
                Handle, 0x1004 /*LVM_GETITEMCOUNT*/, IntPtr.Zero, IntPtr.Zero)
            : -1;

    private string ProbeListState()
    {
        try
        {
            int count = Items.Count;
            int native = NativeItemCount;
            object? updateCounter = typeof(ListView)
                .GetField("_updateCounter",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                ?.GetValue(this);
            string probe =
                $" Virtual={VirtualMode} Count={count} VSize={VirtualListSize}" +
                $" Native={native} Upd={updateCounter}";
            if (!VirtualMode && count > 0)
            {
                int firstNull = -1;
                for (int i = 0; i < count; i++)
                {
                    if (Items[i] is null)
                    {
                        firstNull = i;
                        break;
                    }
                }

                probe += $" FirstNull={(firstNull < 0 ? "none" : firstNull.ToString())}";
            }

            probe += $" Focused={(FocusedItem is null ? "null" : "ok")}" +
                $" Hwnd=0x{Handle.ToInt64():X} Created={IsHandleCreated} Chk={CheckBoxes}";
            if (updateCounter is int up && up > 0)
            {
                probe += $" UpdStack:{Environment.StackTrace.Replace("\n", " | ")}";
            }

            return probe;
        }
        catch (Exception ex)
        {
            return $" probe-failed:{ex.GetType().Name}";
        }
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
                UpdateRowHeight();
            }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
                UpdateRowHeight();
            }

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        if (IsFilterCharacter(e.KeyChar))
        {
            FilterCharInput?.Invoke(this, e.KeyChar);
            e.Handled = true;
            return;
        }

        base.OnKeyPress(e);
    }

    internal static bool IsFilterCharacter(char character) =>
        character >= 0x20 && character != 0x7F && character != ' ';

    internal void ShowDirectory(string path, bool showHiddenItems)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!ExplorerHost.PathsReferToSameFolder(path, _folderPath))
        {
            // Calculated folder sizes belong to the folder they were shown in.
            CancelFolderSizeCalculation();
            _calculatedFolderSizes.Clear();
            _folderSizesStale = false;
            CancelRenameContinuation();
            ResetRenameRowOrder();
            _pendingSelectionPath = null;
            _pendingRenameSourcePath = null;
            if (_navigationSelection is { } selection
                && !ExplorerHost.PathsReferToSameFolder(selection.FolderPath, path))
                CancelNavigationSelection();
        }
        _folderPath = path;
        _showHiddenItems = showHiddenItems;
        WatchFolder(path);
        StartLoad(path, showHiddenItems);
    }

    internal void Reload(bool showHiddenItems)
    {
        if (string.IsNullOrWhiteSpace(_folderPath)) return;
        _showHiddenItems = showHiddenItems;
        // Files in the folder changed or a refresh was requested: keep the
        // calculated sizes on screen and recalculate them once the rows reload.
        if (_calculatedFolderSizes.Count > 0) _folderSizesStale = true;
        WatchFolder(_folderPath);
        StartLoad(_folderPath, showHiddenItems);
    }

    internal void CancelDirectoryLoad()
    {
        _navigationPresentation.Cancel();
        CancelNavigationPreparation();
        CancelFolderSizeCalculation();
        CancelNavigationSelection();
        CancelRenameContinuation();
        _loadCancellation?.Cancel();
        _populateGeneration++;
        _fileSystemChangeDebounce.Stop();
        ReleaseFolderWatches();
        _pendingSelectionPath = null;
        _pendingRenameSourcePath = null;
        ResetRenameRowOrder();
    }

    internal void ApplyShellDisplaySettings(
        bool compactMode,
        bool showItemCheckBoxes,
        bool showFileExtensions,
        bool showHiddenItems)
    {
        bool rowHeightChanged = _compactMode != compactMode;
        bool directoryDisplayChanged = _showFileExtensions != showFileExtensions
            || _showHiddenItems != showHiddenItems;

        _compactMode = compactMode;
        _showFileExtensions = showFileExtensions;
        _showHiddenItems = showHiddenItems;

        if (CheckBoxes != showItemCheckBoxes)
        {
            HashSet<string> previousSelections = CollectSelectedPaths();
            _synchronizingItemChecks = true;
            try
            {
                CheckBoxes = showItemCheckBoxes;
                PopulateItems(previousSelections);
            }
            finally
            {
                _synchronizingItemChecks = false;
            }
        }

        if (rowHeightChanged)
            UpdateRowHeight();
        if (directoryDisplayChanged && !string.IsNullOrWhiteSpace(_folderPath))
            StartLoad(_folderPath, _showHiddenItems);

        Invalidate(true);
    }

    internal void BeginRename()
    {
        if (SelectedIndices.Count == 0) return;

        // Clearing the selection can leave a focus marker on an unselected row.
        int itemIndex = FocusedItem is { Selected: true } focusedItem && !IsGroupHeader(focusedItem.Index)
            ? focusedItem.Index
            : FindDisplayEntry(SelectedPath ?? string.Empty);
        string? path = GetPathAt(itemIndex);
        if (path is not null)
            BeginInlineRename(path);
    }

    internal void CreateNewFolderAndBeginRename() => _ = CreateNewFolderAsync();

    private async Task CreateNewFolderAsync()
    {
        string folder = _folderPath;
        if (string.IsNullOrWhiteSpace(folder)) return;
        try
        {
            string? path = await Task.Run(() =>
            {
                if (!Directory.Exists(folder)) return null;
                string candidate = Path.Combine(folder, "New folder");
                for (int suffix = 2; Directory.Exists(candidate) || File.Exists(candidate); suffix++)
                    candidate = Path.Combine(folder, $"New folder ({suffix})");
                Directory.CreateDirectory(candidate);
                return candidate;
            });
            if (path is not null) await RunOnUiThreadAsync(() =>
            {
                if (!IsDisposed && string.Equals(folder, _folderPath, StringComparison.OrdinalIgnoreCase)) BeginRenameCreatedItem(path);
                else DirectorySnapshotCache.Invalidate(folder);
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn(ex, nameof(ManagedDetailsListView),
                "Could not create the new folder.");
        }
    }

    internal void BeginRenameCreatedItem(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!ExplorerHost.PathsReferToSameFolder(
                Path.GetDirectoryName(path), _folderPath))
            return;

        DirectorySnapshotCache.Invalidate(_folderPath);
        _pendingRenamePath = path;
        _suppressFolderRefreshUntilUtc = DateTime.UtcNow.AddSeconds(5);
        Reload(_showHiddenItems);
        StartRenameRetry(path);
    }

    internal void SortBy(ManagedDetailsSortColumn column)
    {
        ResetRenameRowOrder();
        _sortColumnId = column switch
        {
            ManagedDetailsSortColumn.Name => "Name",
            ManagedDetailsSortColumn.DateModified => "DateModified",
            ManagedDetailsSortColumn.Type => "Type",
            ManagedDetailsSortColumn.Size => "Size",
            _ => throw new ArgumentOutOfRangeException(nameof(column), column, null),
        };
        _ = RefreshDisplayAsync();
        Invalidate(true);
    }

    internal void SetSortDirection(bool ascending)
    {
        ResetRenameRowOrder();
        _sortAscending = ascending;
        _ = RefreshDisplayAsync();
        Invalidate(true);
    }

    internal void SetSortState(string columnId, bool ascending)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(columnId);
        if (_visibleColumns.All(column => column.Id != columnId)) return;
        if (_sortColumnId == columnId && _sortAscending == ascending) return;
        ResetRenameRowOrder();
        _sortColumnId = columnId;
        _sortAscending = ascending;
        _ = RefreshDisplayAsync();
        Invalidate(true);
    }

    internal void GroupBy(ManagedDetailsGroupColumn column)
    {
        ResetRenameRowOrder();
        _groupColumn = column;
        _ = RefreshDisplayAsync();
    }

    internal void SetGroupDirection(bool ascending)
    {
        ResetRenameRowOrder();
        _groupAscending = ascending;
        _ = RefreshDisplayAsync();
    }

    internal void OpenColumnChooser() => RequestColumnChooser();

    internal void ApplyTheme()
    {
        FinishNavigationPresentation();
        BackColor = ThemeManager.Window;
        ForeColor = ThemeManager.Text;
        if (IsHandleCreated)
            ThemeManager.ApplyNativeWindow(Handle, includeChildren: false);
        Invalidate(true);
    }

    /// <summary>Updates the owner-drawn selection palette for the focused pane.</summary>
    internal void SetInputFocus(bool hasInputFocus)
    {
        if (_hasInputFocus == hasInputFocus) return;

        _hasInputFocus = hasInputFocus;
        Invalidate(true);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);            if (_applyingWidths || Disposing || IsDisposed) return;
        if (!IsHandleCreated)
        {
            ApplyResponsiveColumnWidths();
            return;
        }

        // Changing a native column width can paint synchronously. Combine
        // resize notifications and apply widths after pane layout finishes,
        // using the latest client size rather than every intermediate width.
        IntPtr window = Handle;
        BeginInvoke((MethodInvoker)(() =>
        {
            if (IsDisposed || Disposing || !IsHandleCreated || Handle != window) return;
            ApplyResponsiveColumnWidths();
            // Even when every column already has its final width, the resized
            // GDI list still needs a complete frame after a continuous drag.
            Invalidate(invalidateChildren: true);
            QueueDirect3DViewportRefresh();
        }));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_ownedResourcesDisposed)
        {
            CancelFolderSizeCalculation();
            CancelRenameContinuation();
            _ownedResourcesDisposed = true;
            _navigationPresentation.Dispose();
            _smoothWheel?.Dispose();
            CancelNavigationPreparation();
            ClipboardCutState.Changed -= OnClipboardCutStateChanged;
            CancellationTokenSource? loadCancellation = Interlocked.Exchange(
                ref _loadCancellation, null);
            loadCancellation?.Cancel();
            loadCancellation?.Dispose();
            lock (_preparedDirectoryGate) _preparedDirectories.Clear();
            _preparedRows = null;
            _fileSystemChangeDebounce.Dispose();
            ReleaseFolderWatches();
            TearDownDirect3DOverlay();
            _dragFeedbackWindow.Dispose();
            _columnDragFeedback.Dispose();
            _verticalScrollBar.Dispose();
            _rowHeightImageList.Images.Clear();
            _rowHeightImage?.Dispose();
            foreach (Bitmap image in _rowIconImages) image.Dispose();
            _rowHeightImageList.Dispose();
        }
        base.Dispose(disposing);
    }

    private void OnClipboardCutStateChanged(object? sender, EventArgs e)
    {
        if (IsDisposed) return;
        if (InvokeRequired)
        {
            if (IsHandleCreated)
                BeginInvoke((MethodInvoker)Invalidate);
            return;
        }

        Invalidate();
    }

    private void UpdateRowHeight()
    {
        // Control's base constructor can raise FontChanged before this class has
        // created the backing image list.
        if (_rowHeightImageList is null) return;
        FinishNavigationPresentation();
        ResetSmoothWheel();

        int rowHeight = Math.Max(
            LogicalToDeviceUnits(GetMinimumRowHeight(_compactMode)),
            Font.Height + LogicalToDeviceUnits(AdditionalRowPadding));
        int imageWidth = LogicalToDeviceUnits(20);
        if (_rowHeightImageList.ImageSize == new Size(imageWidth, rowHeight)) return;

        _rowHeightImageList.Images.Clear();
        _rowHeightImage?.Dispose();
        foreach (Bitmap image in _rowIconImages) image.Dispose();
        _rowIconImages.Clear();
        _rowIconIndexes.Clear();
        _fallbackFileIconIndex = null;
        _rowHeightImageList.ImageSize = new Size(imageWidth, rowHeight);
        _rowHeightImage = new Bitmap(imageWidth, rowHeight);
        _rowHeightImageList.Images.Add(_rowHeightImage);
        _iconCacheGeneration++;

        if (_entries.Count > 0)
            _ = RefreshDisplayAsync();
    }

    private void StartLoad(string path, bool showHiddenItems)
    {
        ResetSmoothWheel();
        _loadCancellation?.Cancel();
        _loadCancellation?.Dispose();
        _populateGeneration++;
        var cancellation = new CancellationTokenSource();
        _loadCancellation = cancellation;
        _navigationPresentation.StartLoad(path, cancellation.Token);
        ColumnDefinition[] columns = _visibleColumns.ToArray();
        bool showFileExtensions = _showFileExtensions;
        _ = LoadDirectoryAsync(
            path,
            showHiddenItems,
            showFileExtensions,
            columns,
            cancellation.Token);
    }

    private void WatchFolder(string path)
    {
        if (_folderWatchSubscription is not null
            && string.Equals(_watchedFolderPath, path, StringComparison.OrdinalIgnoreCase)) return;
        if (_folderWatchSubscription is { } previous
            && !_recentFolderWatches.Any(item => ReferenceEquals(item.Watch, previous))) previous.Dispose();
        _folderWatchSubscription = null;
        _watchedFolderPath = path;

        try
        {
            _folderWatchSubscription = ExplorerHost.IsNetworkPath(path)
                ? CreateFolderWatch(path) : RetainLocalFolderWatch(path);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException
            or UnauthorizedAccessException or NotSupportedException)
        {
            AppLog.Debug(ex, nameof(ManagedDetailsListView),
                $"Could not watch \"{path}\" for file-system changes.");
        }
    }

    private string? _watchedFolderPath;

    private void OnFolderSnapshotChanged()
    {
        if (IsDisposed || Disposing || !IsHandleCreated) return;
        if (InvokeRequired)
        {
            // Coalesce before posting so a burst cannot flood the message queue
            // with callbacks for a scan that is already debounced.
            if (Interlocked.Exchange(ref _folderSnapshotUiUpdatePending, 1) != 0) return;
            try
            {
                BeginInvoke((MethodInvoker)(() =>
                {
                    Interlocked.Exchange(ref _folderSnapshotUiUpdatePending, 0);
                    DebounceFileSystemRefresh();
                }));
            }
            catch (InvalidOperationException ex)
            {
                Interlocked.Exchange(ref _folderSnapshotUiUpdatePending, 0);
                AppLog.Debug(ex, nameof(OnFolderSnapshotChanged),
                    "The file list closed before its folder update could be posted.");
            }
            return;
        }

        DebounceFileSystemRefresh();
    }

    private void DebounceFileSystemRefresh()
    {
        if (IsDisposed || Disposing) return;
        if (DateTime.UtcNow < _suppressFolderRefreshUntilUtc) return;
        _fileSystemChangeDebounce.Stop();
        _fileSystemChangeDebounce.Start();
    }

    /// <summary>
    /// Runs <paramref name="action"/> on the UI thread that owns the control —
    /// synchronously when already on that thread, otherwise posted to the
    /// control's message queue. The ambient WinForms
    /// <see cref="SynchronizationContext"/> cannot be trusted here: it is
    /// uninstalled whenever a message loop exits (for example after
    /// <c>Application.DoEvents</c>), so an <c>await</c> can resume on a
    /// thread-pool thread, and binding the ListView from there races the UI
    /// thread's message processing. The returned task completes once the
    /// action has run (faulting if the action throws), but its continuation
    /// may resume on any thread — callers must therefore do no further
    /// control-state work after awaiting it; everything that touches the
    /// control belongs inside <paramref name="action"/>.
    /// </summary>
    private Task RunOnUiThreadAsync(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        if (!InvokeRequired && !IsDisposed && !Disposing)
        {
            action();
            return Task.CompletedTask;
        }

        var done = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            BeginInvoke((MethodInvoker)(() =>
            {
                if (IsDisposed || Disposing)
                {
                    done.TrySetResult(true);
                    return;
                }

                try
                {
                    action();
                    done.TrySetResult(true);
                }
                catch (Exception ex)
                {
                    done.TrySetException(ex);
                }
            }));
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            // The handle went away while the post was in flight; the control
            // is going away, so the action's own IsDisposed guards make it
            // safe to treat it as done.
            done.TrySetResult(true);
        }
        return done.Task;
    }

    private async Task LoadDirectoryAsync(
        string path,
        bool showHiddenItems,
        bool showFileExtensions,
        IReadOnlyList<ColumnDefinition> columns,
        CancellationToken cancellationToken)
    {
        PreparedDirectoryRows prepared;
        DisplaySortState requestedSort = CaptureSortState();
        bool changingDirectory = !string.Equals(path, _navigationPresentation.DisplayedPath, StringComparison.OrdinalIgnoreCase);
        try
        {
            if (string.Equals(path, _navigationPreparationPath, StringComparison.OrdinalIgnoreCase)
                && _navigationPreparationTask is { IsCompleted: false } preparation)
            {
                await EnsureNavigationPresentationAsync(path, cancellationToken);
                await preparation.WaitAsync(cancellationToken);
            }
            Task<DirectorySnapshot> snapshotRead = _snapshotLoader(path, cancellationToken);
            if (!snapshotRead.IsCompleted) await EnsureNavigationPresentationAsync(path, cancellationToken);
            DirectorySnapshot snapshot = await snapshotRead;
            bool reused = false;
            await RunOnUiThreadAsync(() => reused = TryBindPreparedDirectory(
                snapshot, showHiddenItems, showFileExtensions, columns, cancellationToken));
            if (reused) return;
            await EnsureNavigationPresentationAsync(path, cancellationToken);
            prepared = await Task.Run(
                () =>
                {
                    PreparedDirectoryRows rows = PrepareDirectoryRows(
                    snapshot,
                    showHiddenItems,
                    showFileExtensions,
                    columns,
                    cancellationToken);
                    if (changingDirectory && requestedSort.GroupColumn is null
                        && snapshot.Items.Count <= MaximumPreparedDirectoryItems
                        && columns.All(static column => column.PropertyKey is null))
                        rows.GetDisplayOrder([], requestedSort, new Dictionary<string, int>());
                    return rows;
                },
                cancellationToken);
            await RunOnUiThreadAsync(() => reused = TryBindPreparedDirectory(
                snapshot, showHiddenItems, showFileExtensions, columns, cancellationToken));
            if (reused) return;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or SecurityException)
        {
            AppLog.Debug(ex, nameof(ManagedDetailsListView),
                $"Could not enumerate \"{path}\" for the managed Details view.");
            await RunOnUiThreadAsync(() => CompleteLoad(path, cancellationToken));
            return;
        }
        catch (Exception ex)
        {
            AppLog.Warn(ex, nameof(ManagedDetailsListView),
                $"The managed Details view could not display \"{path}\".");
            await RunOnUiThreadAsync(() => CompleteLoad(path, cancellationToken));
            return;
        }

        // The snapshot/build awaits above resume wherever the background work
        // finished — often a thread-pool thread — so every step that touches
        // control state runs inside a UI-thread post instead of trusting the
        // ambient context.
        Task? bindTask = null;
        await RunOnUiThreadAsync(() =>
        {
            if (!_navigationPresentation.CanAccept(path, cancellationToken))
                return;

            _entries = WithCalculatedFolderSizes(prepared.Entries, out bool sizesApplied);
            // Prepared rows carry no calculated sizes; re-sort from the entries.
            _preparedRows = sizesApplied ? null : prepared;
            // Await the rebind so DirectoryLoadCompleted still fires only after
            // the new rows, selection, and column widths are in place.
            bindTask = RefreshDisplayAsync();
        });

        if (bindTask is null) return; // Guard failed above; no rebind started.
        await bindTask;
        await RunOnUiThreadAsync(() =>
        {
            if (!_navigationPresentation.CanAccept(path, cancellationToken))
                return;
            if (!_renameInProgress) ApplyResponsiveColumnWidths();
            CompleteLoad(path, cancellationToken, success: true);
            RecalculateStaleFolderSizes();
        });
    }

    private void CompleteLoad(string path, CancellationToken cancellationToken, bool success = false)
    {
        if (!_navigationPresentation.CompleteLoad(path, cancellationToken, success)) return;
        ApplyNavigationSelection(path);
        _navigationPresentation.RevealFrame();
        DirectoryLoadCompleted?.Invoke(this, path);
        ContinueRenameAfterLoad();
    }

    /// <summary>
    /// Sorts and rebinds rows. Sorting runs inline for folders below
    /// <see cref="AsyncPopulateThreshold"/> (the common case, and every path that
    /// needs the new rows immediately); larger folders go through
    /// <see cref="RefreshDisplayAsync"/> so the UI thread never stalls on the sort.
    /// </summary>
    private void PopulateItems(IReadOnlySet<string> previousSelections)
    {
        ArgumentNullException.ThrowIfNull(previousSelections);
        // A synchronous populate supersedes any background sort still in flight.
        _populateGeneration++;
        BindDisplayEntries(previousSelections,
            PrepareDisplayOrder(_entries, _displayEntries, CaptureSortState(), _preparedRows, (IReadOnlyDictionary<string, int>)new Dictionary<string, int>()));
    }

    private void BindDisplayEntries(IReadOnlySet<string> previousSelections,
        ManagedFileItem[] displayEntries)
    {
        ArgumentNullException.ThrowIfNull(previousSelections);
        ArgumentNullException.ThrowIfNull(displayEntries);

        // A watcher or background sort can finish while the user is editing.
        // FinishRename applies the latest entries once the native editor closes.
        if (_renameInProgress || IsInlineRenameActive()) return;
        displayEntries = PreserveRenameDisplayOrder(displayEntries);
        if (_groupColumn is { } grouping && VirtualMode && displayEntries.Length < VirtualizationThreshold
            && !displayEntries.Any(static row => row.GroupHeader is not null))
            displayEntries = AddVirtualGroupHeaders(displayEntries, grouping);
        bool changingDirectory = !string.Equals(_navigationPresentation.DisplayedPath, _folderPath, StringComparison.OrdinalIgnoreCase);
        if (!changingDirectory
            && TryUpdateExistingRows(displayEntries)) return;
        ResetSmoothWheel();
        _navigationPresentation.RowsBound(_folderPath);

        // Capture scroll and focus anchors against the rows currently on screen,
        // before the new order replaces them.
        ListViewItem? focusedItem = FocusedItem;
        string? focusedPath = GetPathAt(focusedItem?.Index ?? -1);
        bool revealFocusedItem = focusedItem is not null && IsHandleCreated
            && focusedItem.Bounds.IntersectsWith(GetRowsViewport());
        string? topPath = IsHandleCreated && _groupColumn is null
            ? GetPathAt(TopItem?.Index ?? -1)
            : null;
        _displayEntries = displayEntries;
                bool revealRenamedItem = _pendingSelectionPath is { } selectionPath
            && FindDisplayEntry(selectionPath) >= 0;
        if (revealRenamedItem)
        {
            focusedPath = _pendingSelectionPath;
            previousSelections = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                _pendingSelectionPath!,
            };
            _pendingSelectionPath = null;
            _pendingRenameSourcePath = null;
        }
        bool useVirtualMode = ShouldVirtualizeRows(
            _displayEntries.Count,
            grouping: _groupColumn is not null,
            checkBoxes: CheckBoxes)
            || VirtualMode;

        BeginUpdate();
        try
        {
            _hoveredItemIndex = -1;
            _virtualItemCache.Clear();
            if (useVirtualMode)
            {
                if (!VirtualMode)
                {
                    base.CheckBoxes = false;
                    Items.Clear();
                    Groups.Clear();
                    ShowGroups = false;
                    VirtualMode = true;
                }

                VirtualListSize = _displayEntries.Count;
                if (IsHandleCreated)
                {
                    var clear = new NativeMethods.LVITEMW
                    {
                        mask = NativeMethods.LVIF_STATE,
                        stateMask = NativeMethods.LVIS_SELECTED | 0x0001 /* LVIS_FOCUSED */,
                    };
                    NativeMethods.SendMessageLv(Handle, NativeMethods.LVM_SETITEMSTATE, -1, ref clear);
                }
                if (changingDirectory && _displayEntries.Count > 0) TopItem = Items[0];
                RestoreVirtualSelections(previousSelections);
            }
            else
            {
                DisableVirtualMode();
                Items.Clear();
                Groups.Clear();
                ShowGroups = _groupColumn is not null;
                var groups = new Dictionary<string, ListViewGroup>(
                    StringComparer.CurrentCultureIgnoreCase);
                foreach (ManagedFileItem entry in _displayEntries)
                {
                    ListViewItem item = CreateListViewItem(entry);
                    Items.Add(item);

                    if (previousSelections.Contains(entry.FullPath))
                    {
                        item.Selected = true;
                        if (CheckBoxes) item.Checked = true;
                    }

                    if (_groupColumn is { } groupColumn)
                    {
                        string groupName = GetGroupName(entry, groupColumn);
                        if (!groups.TryGetValue(groupName, out ListViewGroup? group))
                        {
                            group = new ListViewGroup(groupName, HorizontalAlignment.Left);
                            groups.Add(groupName, group);
                            Groups.Add(group);
                        }

                        item.Group = group;
                    }
                }
            }
        }
        finally
        {
            EndUpdate();
        }

        // Clearing ordinary or virtual rows can reset the scroll position.
        // Preserve the row the user was viewing, including when they scrolled
        // away from the selection. Resolve its path again after sorting.
        int topIndex = topPath is null ? -1 : FindDisplayEntry(topPath);
        if (topIndex >= 0)
            TopItem = Items[topIndex];

        // Rebuilding rows clears the native focus index, even when selected
        // paths survive. Restore the row by path because sorting (including a
        // rename) can move it. This does not move keyboard focus from another
        // pane or control when a background refresh completes.
        int focusedIndex = focusedPath is null ? -1 : FindDisplayEntry(focusedPath);
        if (focusedIndex >= 0)
        {
            Items[focusedIndex].Focused = true;
            // The rename's watcher can trigger another refresh after the
            // pending destination has been consumed. Keep a visible focused
            // row in view through that refresh without undoing user scrolling.
            if (revealRenamedItem || revealFocusedItem)
                Items[focusedIndex].EnsureVisible();
        }

        if (_pendingRenamePath is { } pendingPath)
            BeginInvoke((MethodInvoker)(() => BeginRenameIfAvailable(pendingPath)));
        _boundColumns = _visibleColumns.ToArray();
        _boundCheckBoxes = CheckBoxes;
        _boundGroupColumn = _groupColumn;
        _boundGroupAscending = _groupAscending;
        _boundRowImageSize = _rowHeightImageList.ImageSize;
            }

    /// <summary>
    /// Re-sorts and rebinds rows, moving the sort of a large folder off the UI
    /// thread. Small folders bind synchronously so callers keep today's
    /// immediate-rows semantics. The returned task completes after the rows are
    /// bound; failures are logged and leave the current rows in place.
    /// </summary>
    private Task RefreshDisplayAsync()
    {
        if (_entries.Count < AsyncPopulateThreshold)
        {
            PopulateItems(CollectSelectedPaths());
            return Task.CompletedTask;
        }

        int generation = ++_populateGeneration;
        DisplaySortState state = CaptureSortState();
        IReadOnlyList<ManagedFileItem> source = _entries;
        IReadOnlyList<ManagedFileItem> previousOrder = _displayEntries;
        PreparedDirectoryRows? prepared = _preparedRows;
        return BindWhenSortedAsync(generation, Task.Run(
            () => PrepareDisplayOrder(source, previousOrder, state, prepared, (IReadOnlyDictionary<string, int>)new Dictionary<string, int>())));
    }

    private async Task BindWhenSortedAsync(int generation, Task<ManagedFileItem[]> sortTask)
    {
        try
        {
            ManagedFileItem[] displayEntries = await sortTask;
            // The sort runs on the thread pool and the ambient context may be
            // gone, so the bind executes inside a UI-thread post. Running it
            // there keeps the generation/disposed check and the bind atomic
            // with respect to other populates. Selection is read at bind time
            // rather than when the sort was queued so a click made while the
            // sort ran is not clobbered by stale state.
            await RunOnUiThreadAsync(() =>
            {
                if (generation != _populateGeneration || IsDisposed || Disposing) return;
                BindDisplayEntries(CollectSelectedPaths(), displayEntries);
                Invalidate(true);
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn(ex, nameof(ManagedDetailsListView),
                "The managed Details view could not re-sort its rows.");
        }
    }

    private Rectangle GetRowsViewport()
    {
        Rectangle viewport = ClientRectangle;
        if (HeaderStyle != ColumnHeaderStyle.None
            && _headerWindowHook.Handle != IntPtr.Zero
            && NativeMethods.GetWindowRect(_headerWindowHook.Handle, out var headerBounds))
        {
            int rowsTop = PointToClient(new Point(headerBounds.Left, headerBounds.Bottom)).Y;
            viewport = Rectangle.FromLTRB(viewport.Left, Math.Max(viewport.Top, rowsTop),
                viewport.Right, viewport.Bottom);
        }
        return viewport;
    }

    internal static bool ShouldVirtualizeRows(
        int itemCount,
        bool grouping,
        bool checkBoxes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(itemCount);
        return itemCount >= VirtualizationThreshold;
    }

    /// <summary>Snapshot of every field that influences row order, read on the UI
    /// thread before a background sort is started.</summary>
    private readonly record struct DisplaySortState(
        string SortColumnId,
        bool SortAscending,
        bool SortFoldersWithFilesByName,
        ManagedDetailsGroupColumn? GroupColumn,
        bool GroupAscending);

    private DisplaySortState CaptureSortState() => new(
        _sortColumnId, _sortAscending, _sortFoldersWithFilesByName,
        _groupColumn, _groupAscending);

    /// <summary>
    /// Sorts and groups a folder's entries. Pure over its arguments — it never
    /// reads live control state — so it can run on a background thread while the
    /// UI thread keeps serving the current rows.
    /// </summary>
    private static ManagedFileItem[] BuildDisplayEntries(
        IReadOnlyList<ManagedFileItem> source,
        IReadOnlyList<ManagedFileItem> previousDisplayOrder,
        DisplaySortState state,
        IReadOnlyDictionary<string, int> sortPriority)
    {
        // Sort lightweight indexes, preserving source order for exact ties.
        // LINQ's ThenBy(entry => entry) copied the full row into another key
        // array in addition to its input and output buffers on every re-sort.
        ManagedFileItem[] rows = source.ToArray();
        if (rows.Length <= 1) return rows;
        int[]? previousRanks = null;
        bool preservePreviousOrder = state.SortColumnId != "Name" && previousDisplayOrder.Count > 0;

        bool groupFoldersFirst = state.SortColumnId != "Name"
            || !state.SortFoldersWithFilesByName;
        string[]? groupNames = null;
        if (state.GroupColumn is { } selectedGroupColumn)
        {
            groupNames = new string[rows.Length];
            for (int index = 0; index < rows.Length; index++)
                groupNames[index] = GetGroupName(rows[index], selectedGroupColumn);
        }
        int[] order = new int[rows.Length];
        for (int index = 0; index < order.Length; index++) order[index] = index;
        StringComparer groupComparer = StringComparer.CurrentCultureIgnoreCase;
        Array.Sort(order, (leftIndex, rightIndex) =>
        {
            // Array.Sort can compare an element with itself while partitioning.
            // Such a comparison must not create the previous-order index.
            if (leftIndex == rightIndex) return 0;
            if (groupNames is not null)
            {
                int groupComparison = groupComparer.Compare(groupNames[leftIndex], groupNames[rightIndex]);
                if (groupComparison != 0)
                    return state.GroupAscending ? groupComparison : -Math.Sign(groupComparison);
            }
            ref readonly ManagedFileItem left = ref rows[leftIndex];
            ref readonly ManagedFileItem right = ref rows[rightIndex];
            if (groupFoldersFirst && left.IsDirectory != right.IsDirectory)
                return left.IsDirectory ? -1 : 1;
            int comparison = CompareEntries(in state, in left, in right);
            if (comparison != 0) return comparison;
            if (preservePreviousOrder)
            {
                // Build the index only when a tie actually needs it. Unique
                // metadata sorts avoid the dictionary and rank array entirely.
                int[] ranks = previousRanks ??= BuildPreviousRanks(rows, previousDisplayOrder);
                comparison = ranks[leftIndex].CompareTo(ranks[rightIndex]);
                if (comparison != 0) return comparison;
            }
            // Initial preparation no longer sorts a second time. Retain the
            // former folder/ordinal base order for exact display-sort ties,
            // including after an inline rename preserves a row's position.
            if (left.IsDirectory != right.IsDirectory) return left.IsDirectory ? -1 : 1;
            comparison = StringComparer.OrdinalIgnoreCase.Compare(left.OriginalOrderName, right.OriginalOrderName);
            if (comparison != 0) return comparison;
            return leftIndex.CompareTo(rightIndex);
        });
        var sorted = new ManagedFileItem[rows.Length];
        for (int index = 0; index < order.Length; index++) sorted[index] = rows[order[index]];
        return sorted;
    }

    private static int[] BuildPreviousRanks(ManagedFileItem[] rows,
        IReadOnlyList<ManagedFileItem> previousDisplayOrder)
    {
        var previousOrder = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int index = 0; index < previousDisplayOrder.Count; index++)
            previousOrder.TryAdd(previousDisplayOrder[index].FullPath, index);
        // Resolve each path once, rather than twice per tied comparison.
        var ranks = new int[rows.Length];
        for (int index = 0; index < rows.Length; index++)
            ranks[index] = previousOrder.GetValueOrDefault(rows[index].FullPath, int.MaxValue);
        return ranks;
    }

    private void RestoreVirtualSelections(IReadOnlySet<string> previousSelections)
    {
        if (previousSelections.Count == 0) return;
        bool allSelected = previousSelections.Count >= _displayEntries.Count;
        for (int index = 0; index < _displayEntries.Count; index++)
        {
            if (!previousSelections.Contains(_displayEntries[index].FullPath))
            {
                allSelected = false;
                break;
            }
        }

        if (allSelected && previousSelections.Count > 0
            && VirtualMode && IsHandleCreated)
        {
            // The whole folder was selected (Ctrl+A before a re-sort): one message.
            SetAllItemStates(selected: true);
            return;
        }

        for (int index = 0; index < _displayEntries.Count; index++)
        {
            if (!previousSelections.Contains(_displayEntries[index].FullPath))
                continue;

            if (VirtualMode && IsHandleCreated)
            {
                // Setting ListViewItems[i].Selected would materialize every
                // selected row through RetrieveVirtualItem; the native message
                // updates the selection state directly instead. LVM_SETITEMSTATE
                // reads the target item from wParam (not the LVITEM's iItem).
                var item = new NativeMethods.LVITEMW
                {
                    mask = NativeMethods.LVIF_STATE,
                    iItem = index,
                    state = NativeMethods.LVIS_SELECTED,
                    stateMask = NativeMethods.LVIS_SELECTED,
                };
                NativeMethods.SendMessageLv(Handle, NativeMethods.LVM_SETITEMSTATE,
                    index, ref item);
            }
            else
            {
                Items[index].Selected = true;
            }
        }
    }

    private void DisableVirtualMode()
    {
        if (!VirtualMode) return;

        VirtualListSize = 0;
        VirtualMode = false;
        _virtualItemCache.Clear();
    }

    private void OnRetrieveVirtualItem(object? sender, RetrieveVirtualItemEventArgs e)
    {
        if (e.ItemIndex < 0 || e.ItemIndex >= _displayEntries.Count)
        {
            e.Item = CompleteVirtualItemColumns(new ListViewItem());
            return;
        }

        ListViewItem item = _virtualItemCache.GetOrCreate(
            e.ItemIndex,
            () => CreateListViewItem(_displayEntries[e.ItemIndex]));
        e.Item = CompleteVirtualItemColumns(item);
    }

    private ListViewItem CompleteVirtualItemColumns(ListViewItem item)
    {
        int required = Math.Max(_virtualRowColumnCount, Math.Max(Columns.Count, _visibleColumns.Count));
        if (item.SubItems.Count >= required) return item;
        // Cached rows may already belong to the native virtual list. Prepare an
        // unbound copy instead of sending native text updates during retrieval.
        if (item.ListView is not null) item = (ListViewItem)item.Clone();
        while (item.SubItems.Count < required)
            item.SubItems.Add(string.Empty);
        return item;
    }

    private ListViewItem CreateListViewItem(ManagedFileItem entry)
    {
        if (entry.GroupHeader is { } caption)
        {
            string[] cells = new string[_visibleColumns.Count];
            Array.Fill(cells, string.Empty);
            cells[0] = caption;
            return new ListViewItem(cells);
        }
        var values = _visibleColumns.Select(entry.GetDisplayValue).ToArray();
        return new ListViewItem(values)
        {
            Tag = entry.FullPath,
            ImageIndex = GetRowIconIndex(entry),
        };
    }

    private string? GetPathAt(int index) => index >= 0 && index < _displayEntries.Count && !IsGroupHeader(index)
        ? _displayEntries[index].FullPath
        : null;

    private void StartRenameRetry(string path)
    {
        string? folder = Path.GetDirectoryName(path);
        var timer = new System.Windows.Forms.Timer { Interval = 100 };
        int attempts = 0;
        timer.Tick += (_, _) =>
        {
            // The list can navigate away while this retry waits. Abandon it
            // rather than invalidating and reloading a different folder.
            bool abandoned = folder is null
                || !ExplorerHost.PathsReferToSameFolder(folder, _folderPath);
            if (abandoned || BeginRenameIfAvailable(path) || ++attempts >= 50)
            {
                timer.Stop();
                timer.Dispose();
                if ((abandoned || attempts >= 50) && string.Equals(_pendingRenamePath,
                        path, StringComparison.OrdinalIgnoreCase))
                    _pendingRenamePath = null;
                return;
            }

            // An application-owned ShellNew command can create its file after
            // the first folder load. Refresh once the file exists so the retry
            // can find and edit the new row.
            if (attempts % 10 == 0
                && (File.Exists(path) || Directory.Exists(path))
                && ExplorerHost.PathsReferToSameFolder(
                    _navigationPresentation.CompletedPath, _folderPath))
            {
                DirectorySnapshotCache.Invalidate(_folderPath);
                Reload(_showHiddenItems);
            }
        };
        timer.Start();
    }

    private bool BeginRenameIfAvailable(string path)
    {
        if (IsDisposed || !Visible || !IsHandleCreated) return false;
        if (!string.Equals(_pendingRenamePath, path,
                StringComparison.OrdinalIgnoreCase))
        {
            // The reload callback and retry timer can both observe the new row.
            // Once either path claims it, later attempts must be harmless: a
            // second materialization would close the active label editor.
            return true;
        }

        int itemIndex = FindDisplayEntry(path);
        if (itemIndex < 0) return false;

        _pendingRenamePath = null;
        if (BeginInlineRename(path)) return true;

        _pendingRenamePath = path;
        return false;
    }

    private bool BeginInlineRename(string path)
    {
        int itemIndex = FindDisplayEntry(path);
        if (itemIndex < 0 || itemIndex >= Items.Count) return false;

        // Keep the same row renderer and text metrics while editing. Native
        // label editing also supports virtual rows, so no rebuild is necessary.
        _renameInProgress = true;
        SynchronizeDirect3DSurface();

        ListViewItem item = Items[itemIndex];
        if (VirtualMode) SetAllItemStates(selected: false);
        else SelectedItems.Clear();
        item.Selected = true;
        item.Focused = true;
        Rectangle viewport = GetRowsViewport();
        Rectangle itemBounds = item.Bounds;
        if (itemBounds.Top < viewport.Top || itemBounds.Bottom > viewport.Bottom)
            item.EnsureVisible();
        Focus();
        _editingItemIndex = itemIndex;
        item.BeginEdit();
        SynchronizeDirect3DSurface();
        int selectionLength = GetInitialRenameSelectionLength(
            item.Text,
            _displayEntries[itemIndex].IsDirectory,
            _showFileExtensions);
        if (!TrySelectRenameText(selectionLength))
        {
            // LVM_EDITLABEL creates its editor synchronously. A rejected edit
            // (for example, a BeforeLabelEdit cancellation) has no closing
            // notification, so release the rendering suspension here.
            _editingItemIndex = -1;
            _renameInProgress = false;
            SynchronizeDirect3DSurface();
            return false;
        }
        return true;
    }

    private bool TrySelectRenameText(int selectionLength)
    {
        IntPtr editor = NativeMethods.SendMessageI(
            Handle,
            NativeMethods.LVM_GETEDITCONTROL,
            IntPtr.Zero,
            IntPtr.Zero);
        if (editor == IntPtr.Zero) return false;
        PositionVirtualCheckboxEditor(editor);

        NativeMethods.SendMessageI(
            editor,
            NativeMethods.EM_SETSEL,
            IntPtr.Zero,
            (IntPtr)selectionLength);
        return true;
    }

    private void QueueNativeRenameSelection(int itemIndex)
    {
        if ((uint)itemIndex >= (uint)_displayEntries.Count) return;
        IntPtr editor = NativeMethods.SendMessageI(Handle,
            NativeMethods.LVM_GETEDITCONTROL, IntPtr.Zero, IntPtr.Zero);
        if (editor == IntPtr.Zero) return;

        int selectionLength = GetInitialRenameSelectionLength(Items[itemIndex].Text,
            _displayEntries[itemIndex].IsDirectory, _showFileExtensions);
        // The native list selects the entire label after BeforeLabelEdit
        // returns. Apply our file-basename selection after that initialization.
        BeginInvoke((MethodInvoker)(() =>
        {
            if (IsDisposed || Disposing || !IsHandleCreated || !_renameInProgress
                || _editingItemIndex != itemIndex
                || NativeMethods.SendMessageI(Handle, NativeMethods.LVM_GETEDITCONTROL,
                    IntPtr.Zero, IntPtr.Zero) != editor)
                return;
            TrySelectRenameText(selectionLength);
        }));
    }

    internal static int GetInitialRenameSelectionLength(
        string displayName,
        bool isDirectory,
        bool fileExtensionsVisible)
    {
        ArgumentNullException.ThrowIfNull(displayName);
        if (isDirectory || !fileExtensionsVisible)
            return displayName.Length;

        int extensionSeparator = displayName.LastIndexOf('.');
        return extensionSeparator > 0
            ? extensionSeparator
            : displayName.Length;
    }

    private int FindDisplayEntry(string path)
    {
        for (int index = 0; index < _displayEntries.Count; index++)
        {
            if (string.Equals(_displayEntries[index].FullPath, path,
                    StringComparison.OrdinalIgnoreCase))
                return index;
        }

        return -1;
    }

    private static int CompareEntries(in DisplaySortState state,
        in ManagedFileItem left, in ManagedFileItem right)
    {
        int comparison = state.SortColumnId switch
        {
            "DateModified" => left.Modified.CompareTo(right.Modified),
            "DateCreated" => left.Created.CompareTo(right.Created),
            "Type" => string.Compare(left.Type, right.Type,
                StringComparison.CurrentCultureIgnoreCase),
            "Size" => left.SizeBytes.CompareTo(right.SizeBytes),
            "Attributes" => left.Attributes.CompareTo(right.Attributes),
            // Path-shaped and property columns order ordinally: it is cheaper
            // than culture collation and indistinguishable on screen, while
            // Name and Type keep culture-aware ordering for the user.
            "Extension" => string.Compare(left.Extension, right.Extension,
                StringComparison.OrdinalIgnoreCase),
            "FullPath" => string.Compare(left.FullPath, right.FullPath,
                StringComparison.OrdinalIgnoreCase),
            "Name" => string.Compare(left.Name, right.Name,
                StringComparison.CurrentCultureIgnoreCase),
            _ => string.Compare(
                left.Properties.GetValueOrDefault(state.SortColumnId),
                right.Properties.GetValueOrDefault(state.SortColumnId),
                StringComparison.OrdinalIgnoreCase),
        };
        comparison = state.SortAscending ? comparison : -comparison;
        return comparison;
    }

    private static string GetGroupName(ManagedFileItem entry, ManagedDetailsGroupColumn column) =>
        column switch
        {
            ManagedDetailsGroupColumn.DateModified => entry.Modified.Date == DateTime.Today
                ? "Today"
                : entry.Modified.Date == DateTime.Today.AddDays(-1)
                    ? "Yesterday"
                    : entry.Modified.ToString("MMMM yyyy"),
            ManagedDetailsGroupColumn.Type => entry.Type,
            ManagedDetailsGroupColumn.Size => entry.IsDirectory
                ? "Folders"
                : entry.SizeBytes == 0 ? "Empty"
                    : entry.SizeBytes < 1024 * 1024 ? "Small files"
                        : entry.SizeBytes < 1024L * 1024 * 1024 ? "Medium files" : "Large files",
            _ => string.IsNullOrWhiteSpace(entry.Name)
                ? "Other"
                : char.ToUpperInvariant(entry.Name[0]).ToString(),
        };

    private int GetRowIconIndex(ManagedFileItem entry)
    {
        string key = entry.IsDirectory
            ? "<folder>"
            : string.IsNullOrWhiteSpace(entry.Extension) ? "<file>" : entry.Extension;
        if (_rowIconIndexes.TryGetValue(key, out int existingIndex))
            return existingIndex;

        // Arbitrary extensions must not grow GDI/GPU icon caches for the entire
        // pane lifetime. Keep existing indices stable and use the generic file
        // icon after the budget is reached.
        int iconBudget = _rowIconIndexes.ContainsKey("<folder>")
            ? MaximumCachedRowIcons : MaximumCachedRowIcons - 1;
        if (!entry.IsDirectory && _rowIconIndexes.Count >= iconBudget)
            return _fallbackFileIconIndex ??= TryAddRowIcon("file", false) ?? 0;

        int imageIndex = TryAddRowIcon(entry.FullPath, entry.IsDirectory) ?? 0;
        _rowIconIndexes[key] = imageIndex;
        return imageIndex;
    }

    private int? TryAddRowIcon(string path, bool isDirectory)
    {
        var fileInfo = new NativeMethods.SHFILEINFOW();
        uint infoSize = (uint)Marshal.SizeOf<NativeMethods.SHFILEINFOW>();
        // Icons are cached by extension, not by file. Ask for the associated
        // type icon without opening the first file (or running its icon handler)
        // on the UI thread during a cold start.
        uint attributes = isDirectory
            ? NativeMethods.FILE_ATTRIBUTE_DIRECTORY : NativeMethods.FILE_ATTRIBUTE_NORMAL;
        string iconPath = isDirectory ? "folder" : "file" + Path.GetExtension(path);
        if (NativeMethods.SHGetFileInfoW(iconPath, attributes, ref fileInfo, infoSize,
                NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_SMALLICON
                | NativeMethods.SHGFI_USEFILEATTRIBUTES) == IntPtr.Zero
            || fileInfo.hIcon == IntPtr.Zero)
            return null;

        try
        {
            using Icon systemIcon = Icon.FromHandle(fileInfo.hIcon);
            using Bitmap source = systemIcon.ToBitmap();
            using Bitmap icon = isDirectory ? TintFolderIcon(source) : (Bitmap)source.Clone();
            Size imageSize = _rowHeightImageList.ImageSize;
            int iconSize = Math.Min(LogicalToDeviceUnits(16),
                Math.Min(imageSize.Width, imageSize.Height));
            var canvas = new Bitmap(imageSize.Width, imageSize.Height);
            using (Graphics graphics = Graphics.FromImage(canvas))
            {
                graphics.Clear(Color.Transparent);
                graphics.DrawImage(icon, new Rectangle(
                    (imageSize.Width - iconSize) / 2,
                    (imageSize.Height - iconSize) / 2,
                    iconSize,
                    iconSize));
            }

            _rowHeightImageList.Images.Add(canvas);
            _rowIconImages.Add(canvas);
            _iconCacheGeneration++;
            return _rowHeightImageList.Images.Count - 1;
        }
        catch (ArgumentException ex)
        {
            AppLog.Debug(ex, nameof(ManagedDetailsListView),
                $"Could not retrieve the icon for \"{path}\".");
            return null;
        }
        finally
        {
            NativeMethods.DestroyIcon(fileInfo.hIcon);
        }
    }

    private static Bitmap TintFolderIcon(Bitmap source)
    {
        var tinted = new Bitmap(source.Width, source.Height);
        Color blue = ThemeManager.DetailsFolderIcon;
        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                Color pixel = source.GetPixel(x, y);
                if (pixel.A == 0) continue;

                // Retain the folder artwork's light and dark detail while
                // replacing its yellow hue with a restrained blue tint.
                float sourceBrightness = (pixel.R * 0.299f + pixel.G * 0.587f + pixel.B * 0.114f) / 255f;
                float brightness = 0.65f + sourceBrightness * 0.35f;
                tinted.SetPixel(x, y, Color.FromArgb(pixel.A,
                    (int)(blue.R * brightness),
                    (int)(blue.G * brightness),
                    (int)(blue.B * brightness)));
            }
        }

        return tinted;
    }

    private static List<ManagedFileItem> BuildEntries(
        DirectorySnapshot snapshot,
        bool showHiddenItems,
        bool showFileExtensions,
        IReadOnlyList<ColumnDefinition> columns,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ColumnDefinition[] propertyColumns = columns.Where(static column => column.PropertyKey is not null).ToArray();
        var displayCache = new RowDisplayValueCache();
        var items = new List<ManagedFileItem>(snapshot.Items.Count);
        foreach (DirectorySnapshotItem child in snapshot.Items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!showHiddenItems && (child.Attributes & FileAttributes.Hidden) != 0) continue;
            items.Add(CreateEntry(child, showFileExtensions, propertyColumns, displayCache));
        }

        return items;
    }

    internal static string[] GetFilterDisplayValues(
        DirectorySnapshotItem item,
        IReadOnlyList<ColumnDefinition> columns,
        IReadOnlyList<ColumnDefinition> propertyColumns,
        string type,
        string extension,
        RowDisplayValueCache? displayCache = null)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(propertyColumns);
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(extension);
        IReadOnlyDictionary<string, string> properties = GetShellProperties(item.FullPath, propertyColumns);
        var values = new string[columns.Count];
        for (int index = 0; index < columns.Count; index++)
        {
            // Format only visible columns. Filtering already owns the item's
            // type and extension; avoid constructing a second complete row.
            values[index] = columns[index].Id switch
            {
                "Name" => item.Name,
                "Type" => type,
                "Size" => item.IsDirectory ? string.Empty
                    : displayCache?.GetSize(item.Length) ?? FormatFileSize(item.Length),
                "DateModified" => item.LastWriteTime.ToString("g"),
                "DateCreated" => item.CreationTime.ToString("g"),
                "Attributes" => item.Attributes.ToString(),
                "Extension" => extension,
                "FullPath" => item.FullPath,
                _ => properties.GetValueOrDefault(columns[index].Id, string.Empty),
            };
        }
        return values;
    }

    private static ManagedFileItem CreateEntry(
        DirectorySnapshotItem child,
        bool showFileExtensions,
        IReadOnlyList<ColumnDefinition> columns,
        RowDisplayValueCache displayCache)
    {
        string extension = child.Extension;
        return new ManagedFileItem(
            GetDisplayName(child.Name, child.IsDirectory, showFileExtensions),
            child.FullPath,
            displayCache.GetType(child.IsDirectory, extension),
            child.IsDirectory ? string.Empty : displayCache.GetSize(child.Length),
            child.LastWriteTime,
            child.CreationTime,
            child.Attributes,
            extension,
            child.IsDirectory,
            child.Length,
            GetShellProperties(child.FullPath, columns)) { OriginalOrderName = child.Name };
    }

    private static IReadOnlyDictionary<string, string> GetShellProperties(
        string path,
        IReadOnlyList<ColumnDefinition> propertyColumns)
    {
        if (propertyColumns.Count == 0) return EmptyPropertyValues;

        IntPtr storePointer = IntPtr.Zero;
        try
        {
            Guid propertyStoreId = typeof(NativeMethods.IPropertyStore).GUID;
            if (NativeMethods.SHGetPropertyStoreFromParsingName(path, IntPtr.Zero, 0,
                    ref propertyStoreId, out storePointer) < 0
                || storePointer == IntPtr.Zero)
                return EmptyPropertyValues;

            var propertyStore = (NativeMethods.IPropertyStore)
                Marshal.GetObjectForIUnknown(storePointer);
            Marshal.Release(storePointer);
            storePointer = IntPtr.Zero;
            try
            {
                var values = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (ColumnDefinition column in propertyColumns)
                {
                    NativeMethods.PROPERTYKEY key = column.PropertyKey!.Value;
                    if (propertyStore.GetValue(ref key, out NativeMethods.PROPVARIANT value) < 0)
                        continue;

                    try
                    {
                        if (value.vt == 0) continue;
                        if (NativeMethods.PSFormatForDisplayAlloc(ref key, ref value, 0,
                                out IntPtr displayPointer) < 0
                            || displayPointer == IntPtr.Zero)
                            continue;
                        try
                        {
                            string? displayValue = Marshal.PtrToStringUni(displayPointer);
                            if (!string.IsNullOrWhiteSpace(displayValue))
                                values[column.Id] = displayValue;
                        }
                        finally
                        {
                            NativeMethods.CoTaskMemFree(displayPointer);
                        }
                    }
                    finally
                    {
                        NativeMethods.PropVariantClear(ref value);
                    }
                }

                return values;
            }
            finally
            {
                Marshal.ReleaseComObject(propertyStore);
            }
        }
        catch (COMException)
        {
            return EmptyPropertyValues;
        }
        catch (UnauthorizedAccessException)
        {
            return EmptyPropertyValues;
        }
        catch (IOException)
        {
            return EmptyPropertyValues;
        }
        finally
        {
            if (storePointer != IntPtr.Zero) Marshal.Release(storePointer);
        }
    }

    private void ApplyResponsiveColumnWidths()
    {
        // Disabled: Allow columns to maintain their width independently of the available panel width.
        // A horizontal scrollbar will appear when columns exceed the panel width.
    }

    private void RebuildColumns()
    {
        _columnDragFeedback.CancelDrag();
        _columnLayoutGeneration++;
        // Column deletion/insertion can synchronously request virtual items.
        // Cover both schemas until all native column updates have completed.
        _virtualRowColumnCount = Math.Max(1, Math.Max(Columns.Count, _visibleColumns.Count));
        _virtualItemCache.Clear();
        try
        {
            Columns.Clear();
            foreach (ColumnDefinition column in _visibleColumns)
            {
                Columns.Add(new ColumnHeader
                {
                    Name = column.Id,
                    Text = column.Text,
                    Width = LogicalToDeviceUnits(column.PreferredWidth),
                    TextAlign = column.Alignment,
                });
            }
            ListViewColumnOrder.Apply(this, _columnDisplayOrder);

            // Set minimum width on the actual ColumnHeader objects to enforce the constraint
            for (int i = 0; i < Columns.Count && i < _visibleColumns.Count; i++)
            {
                Columns[i].Width = Math.Max(Columns[i].Width, LogicalToDeviceUnits(_visibleColumns[i].MinimumWidth));
            }
        }
        finally { _virtualRowColumnCount = Math.Max(1, Columns.Count); }
    }

    private void OnColumnWidthChanging(object? sender, ColumnWidthChangingEventArgs e)
    {
        // Intentionally no minimum-width clamp/cancel here. Any width change or
        // cancellation during a live native header divider drag desyncs the
        // header's mouse tracking, which makes the width stick at the minimum
        // when the user drags back out in the same gesture. The minimum is
        // enforced after the drag ends (OnColumnWidthChanged / HDN_ENDTRACK).
    }

    private void OnColumnWidthChanged(object? sender, ColumnWidthChangedEventArgs e)
    {
        if (_applyingWidths || e.ColumnIndex < 0 || e.ColumnIndex >= _visibleColumns.Count)
            return;

        if (_headerDividerDragging && (Control.MouseButtons & MouseButtons.Left) == 0)
        {
            // Safety net for a missed ENDTRACK notification.
            _headerDividerDragging = false;
        }

        // Enforce during drag too so the column never looks narrower than its
        // minimum. ColumnWidthChanging is intentionally left alone so the native
        // divider drag keeps its mouse-anchor tracking.
        EnforceMinimumColumnWidth(e.ColumnIndex);
    }

    private void EnforceMinimumColumnWidth(int columnIndex)
    {
        if (_applyingWidths || columnIndex < 0 || columnIndex >= _visibleColumns.Count
            || columnIndex >= Columns.Count)
            return;

        int minimum = LogicalToDeviceUnits(_visibleColumns[columnIndex].MinimumWidth);
        if (Columns[columnIndex].Width >= minimum)
            return;

        _applyingWidths = true;
        try
        {
            Columns[columnIndex].Width = minimum;
        }
        finally
        {
            _applyingWidths = false;
        }
    }

    private void EnforceMinimumColumnWidths()
    {
        int count = Math.Min(Columns.Count, _visibleColumns.Count);
        for (int i = 0; i < count; i++)
            EnforceMinimumColumnWidth(i);
    }

    private void OnColumnClick(object? sender, ColumnClickEventArgs e)
    {
        if (e.Column < 0 || e.Column >= _visibleColumns.Count) return;

        string selectedColumnId = _visibleColumns[e.Column].Id;
        ResetRenameRowOrder();
        (_sortColumnId, _sortAscending) = GetNextSortState(
            _sortColumnId, _sortAscending, selectedColumnId);
        _ = RefreshDisplayAsync();
        Invalidate(true);
    }

    internal static (string ColumnId, bool Ascending) GetNextSortState(
        string currentColumnId, bool currentAscending, string selectedColumnId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(currentColumnId);
        ArgumentException.ThrowIfNullOrWhiteSpace(selectedColumnId);
        return string.Equals(currentColumnId, selectedColumnId, StringComparison.Ordinal)
            ? (selectedColumnId, !currentAscending)
            : (selectedColumnId, true);
    }

    private void InstallHeaderWindowHook()
    {
        IntPtr headerHandle = NativeMethods.SendMessageI(
            Handle, NativeMethods.LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero);
        if (headerHandle != IntPtr.Zero)
            _headerWindowHook.Attach(headerHandle);
    }

    private void RequestColumnChooser()
    {
        if (_columnChooserPending || IsDisposed || !IsHandleCreated) return;

        _columnChooserPending = true;
        BeginInvoke((MethodInvoker)(() =>
        {
            _columnChooserPending = false;
            if (!IsDisposed)
                ShowColumnChooser();
        }));
    }

    private void ShowColumnChooser(Point? screenLocation = null)
    {
        IReadOnlyList<ColumnDefinition> availableColumns = GetAvailableColumns();
        _columnChooserPopup?.Close();
        _columnChooserPopup = new ColumnChooserPopup(this, availableColumns, _visibleColumns);
        _columnChooserPopup.Closed += (_, _) => _columnChooserPopup = null;
        _columnChooserPopup.Show(screenLocation ?? Cursor.Position);
    }

    private void RequestHeaderContextMenu(Point screenLocation)
    {
        if (_headerMenuPending || IsDisposed || !IsHandleCreated) return;
        _headerMenuPending = true;
        BeginInvoke((MethodInvoker)(() =>
        {
            try
            {
                if (!IsDisposed) ShowHeaderContextMenu(screenLocation);
            }
            finally { _headerMenuPending = false; }
        }));
    }

    private void ShowHeaderContextMenu(Point screenLocation)
    {
        IntPtr menu = NativeMethods.CreatePopupMenu();
        if (menu == IntPtr.Zero) return;
        try
        {
            Dictionary<int, Action> commands = PopulateHeaderContextMenu(menu,
                GetHeaderColumnAt(screenLocation), screenLocation);
            using DarkShellMenuRenderer? renderer = ThemeManager.IsDark
                ? new DarkShellMenuRenderer(DeviceDpi) : null;
            _headerMenuRenderer = renderer;
            renderer?.Apply(menu);
            int selected = NativeMethods.TrackPopupMenuEx(menu,
                NativeMethods.TPM_RETURNCMD | NativeMethods.TPM_RIGHTBUTTON,
                screenLocation.X, screenLocation.Y, Handle, IntPtr.Zero);
            _headerMenuRenderer = null;
            if (!IsDisposed && commands.TryGetValue(selected, out Action? command)) command();
        }
        finally
        {
            _headerMenuRenderer = null;
            NativeMethods.DestroyMenu(menu);
        }
    }

    private unsafe int GetHeaderColumnAt(Point screenLocation)
    {
        IntPtr header = _headerWindowHook.Handle;
        var point = new NativeMethods.POINT(screenLocation.X, screenLocation.Y);
        if (header == IntPtr.Zero || !NativeMethods.ScreenToClient(header, ref point)) return -1;
        for (int index = 0; index < Columns.Count; index++)
        {
            NativeMethods.RECT bounds = default;
            if (NativeMethods.SendMessageI(header, 0x1207 /* HDM_GETITEMRECT */,
                    (IntPtr)index, (IntPtr)(&bounds)) != IntPtr.Zero
                && Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom)
                    .Contains(point.x, point.y))
                return index;
        }
        return -1;
    }

    private Dictionary<int, Action> PopulateHeaderContextMenu(
        IntPtr menu, int columnIndex, Point screenLocation)
    {
        var commands = new Dictionary<int, Action>();
        Separator();

        IReadOnlyList<ColumnDefinition> available = GetAvailableColumns();
        string[] preferredIds = ["Name", "DateModified", "Type", "Size", "DateCreated",
            "System.Author", "System.Keywords", "System.Title"];
        IEnumerable<ColumnDefinition> choices = preferredIds
            .SelectMany(id => available.Where(column => column.Id == id))
            .Concat(_visibleColumns).DistinctBy(column => column.Id);
        foreach (ColumnDefinition column in choices)
        {
            bool visible = _visibleColumns.Any(current => current.Id == column.Id);
            Add(column.Text, () =>
            {
                var selectedIds = _visibleColumns.Select(current => current.Id)
                    .ToHashSet(StringComparer.Ordinal);
                if (!selectedIds.Remove(column.Id)) selectedIds.Add(column.Id);
                ApplyColumnSelection(selectedIds);
            }, visible, enabled: column.Id != "Name");
        }
        Separator();
        Add("More...", () => ShowColumnChooser(screenLocation));
        return commands;

        void Add(string text, Action action, bool isChecked = false, bool enabled = true)
        {
            int id = commands.Count + 1;
            uint flags = (isChecked ? 0x0008u /* MF_CHECKED */ : 0)
                | (enabled ? 0 : 0x0001u /* MF_GRAYED */);
            if (!NativeMethods.AppendMenu(menu, flags, (nuint)id, text))
                throw new InvalidOperationException("Could not create the column-header menu.");
            commands.Add(id, action);
        }

        void Separator() => NativeMethods.AppendMenu(menu, NativeMethods.MF_SEPARATOR, 0, null);
    }

    private void ApplyColumnSelection(IReadOnlySet<string> selectedColumnIds)
    {
        ArgumentNullException.ThrowIfNull(selectedColumnIds);
        var selectedIds = selectedColumnIds.ToHashSet(StringComparer.Ordinal);
        selectedIds.Add("Name");

        var selected = _visibleColumns
            .Where(column => selectedIds.Contains(column.Id))
            .ToList();
        selected.AddRange(GetAvailableColumns().Where(column =>
            selectedIds.Contains(column.Id)
            && selected.All(existing => existing.Id != column.Id)));

        _visibleColumns.Clear();
        _visibleColumns.AddRange(selected);
        if (_visibleColumns.All(column => column.Id != _sortColumnId))
        {
            ResetRenameRowOrder();
            _sortColumnId = "Name";
            _sortAscending = true;
        }
        RebuildColumns();
        StartLoad(_folderPath, _showHiddenItems);
        VisibleColumnsChanged?.Invoke(this, EventArgs.Empty);
    }

    private IReadOnlyList<ColumnDefinition> GetAvailableColumns()
    {
        if (_availableColumns is not null) return _availableColumns;

        var columns = new List<ColumnDefinition>(BaseColumns);
        IntPtr listPointer = IntPtr.Zero;
        try
        {
            Guid listId = typeof(NativeMethods.IPropertyDescriptionList).GUID;
            if (NativeMethods.PSEnumeratePropertyDescriptions(6 /* PDEF_COLUMN */,
                    ref listId, out listPointer) < 0
                || listPointer == IntPtr.Zero)
                return _availableColumns = columns;

            var descriptions = (NativeMethods.IPropertyDescriptionList)
                Marshal.GetObjectForIUnknown(listPointer);
            Marshal.Release(listPointer);
            listPointer = IntPtr.Zero;
            try
            {
                if (descriptions.GetCount(out uint count) < 0)
                    return _availableColumns = columns;

                Guid descriptionId = typeof(NativeMethods.IPropertyDescription).GUID;
                for (uint index = 0; index < count; index++)
                {
                    if (descriptions.GetAt(index, ref descriptionId, out IntPtr descriptionPointer) < 0
                        || descriptionPointer == IntPtr.Zero)
                        continue;

                    var description = (NativeMethods.IPropertyDescription)
                        Marshal.GetObjectForIUnknown(descriptionPointer);
                    Marshal.Release(descriptionPointer);
                    try
                    {
                        if (description.GetPropertyKey(out NativeMethods.PROPERTYKEY key) < 0
                            || !TryGetDescriptionText(description, out string canonicalName,
                                out string displayName)
                            || columns.Any(column => string.Equals(column.Text, displayName,
                                StringComparison.CurrentCultureIgnoreCase)))
                            continue;

                        columns.Add(new ColumnDefinition(
                            canonicalName, displayName, 150, 100, PropertyKey: key));
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(description);
                    }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(descriptions);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn(ex, nameof(ManagedDetailsListView),
                "Could not enumerate the Windows Shell column catalogue.");
        }
        finally
        {
            if (listPointer != IntPtr.Zero) Marshal.Release(listPointer);
        }

        return _availableColumns = columns
            .Take(BaseColumns.Length)
            .Concat(columns.Skip(BaseColumns.Length)
                .OrderBy(static column => column.Text, StringComparer.CurrentCultureIgnoreCase))
            .ToArray();
    }

    private static bool TryGetDescriptionText(
        NativeMethods.IPropertyDescription description,
        out string canonicalName,
        out string displayName)
    {
        canonicalName = string.Empty;
        displayName = string.Empty;
        IntPtr canonicalPointer = IntPtr.Zero;
        IntPtr displayPointer = IntPtr.Zero;
        try
        {
            if (description.GetCanonicalName(out canonicalPointer) < 0
                || canonicalPointer == IntPtr.Zero
                || description.GetDisplayName(out displayPointer) < 0
                || displayPointer == IntPtr.Zero)
                return false;

            canonicalName = Marshal.PtrToStringUni(canonicalPointer) ?? string.Empty;
            displayName = Marshal.PtrToStringUni(displayPointer) ?? string.Empty;
            return !string.IsNullOrWhiteSpace(canonicalName)
                && !string.IsNullOrWhiteSpace(displayName);
        }
        finally
        {
            if (canonicalPointer != IntPtr.Zero) NativeMethods.CoTaskMemFree(canonicalPointer);
            if (displayPointer != IntPtr.Zero) NativeMethods.CoTaskMemFree(displayPointer);
        }
    }

    private void OnMouseMove(object? sender, MouseEventArgs e) =>
        SetHoveredItem(HitTest(e.Location).Item?.Index ?? -1);

    private void OnMouseLeave(object? sender, EventArgs e) => SetHoveredItem(-1);

    private void SetHoveredItem(int itemIndex)
    {
        if (_hoveredItemIndex == itemIndex) return;

        int previousIndex = _hoveredItemIndex;
        _hoveredItemIndex = itemIndex;
        RedrawItem(previousIndex);
        RedrawItem(itemIndex);
    }

    private void RedrawItem(int itemIndex)
    {
        int itemCount = VirtualMode ? VirtualListSize : Items.Count;
        if (!IsHandleCreated || itemIndex < 0 || itemIndex >= itemCount) return;
        RedrawItems(itemIndex, itemIndex, invalidateOnly: true);
    }

    private Color GetItemBackColor(ListViewItem item) => item.Selected
        ? _hasInputFocus ? ThemeManager.ActiveSelection : ThemeManager.InactiveSelection
        : item.Index == _hoveredItemIndex
            ? ThemeManager.AccentHover
            : ThemeManager.Window;

    private Color GetItemTextColor(ListViewItem item) => !item.Selected
        ? ThemeManager.FileItemText(item.Index >= 0 && item.Index < _displayEntries.Count
            ? _displayEntries[item.Index].Attributes : FileAttributes.Normal)
        : _hasInputFocus ? ThemeManager.ActiveSelectionText : ThemeManager.InactiveSelectionText;

    private void OnItemActivate(object? sender, EventArgs e)
    {
        if (SelectedPath is { } path)
            ItemActivatedPath?.Invoke(this, path);
    }

    private void OnMouseUp(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Right) return;
        Point location = _smoothContextMenuLocation ?? e.Location;
        ListViewHitTestInfo hit = HitTest(_smoothContextMenuHitLocation ?? e.Location);
        if (hit.Item?.Tag is not string path)
        {
            if (location.Y < Font.Height + LogicalToDeviceUnits(12))
                RequestHeaderContextMenu(PointToScreen(location));
            else
                BackgroundContextMenuRequested?.Invoke(this,
                    new ManagedBackgroundContextMenuEventArgs(location));
            return;
        }

        if (!hit.Item.Selected)
        {
            SelectedIndices.Clear();
            hit.Item.Selected = true;
        }
        hit.Item.Focused = true;
        ContextMenuRequested?.Invoke(this, new ManagedContextMenuEventArgs(path, location));
    }

    private void OnMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left
            || e.Location.Y < Font.Height + LogicalToDeviceUnits(12)
            || HitTest(e.Location).Item is not null)
        {
            _lastBlankAreaClickTick = 0;
            return;
        }

        long now = Environment.TickCount64;
        bool isDoubleClick = _lastBlankAreaClickTick > 0
            && (now - _lastBlankAreaClickTick) <= SystemInformation.DoubleClickTime
            && Math.Abs(e.Location.X - _lastBlankAreaClickPoint.X)
                <= SystemInformation.DoubleClickSize.Width
            && Math.Abs(e.Location.Y - _lastBlankAreaClickPoint.Y)
                <= SystemInformation.DoubleClickSize.Height;

        _lastBlankAreaClickTick = isDoubleClick ? 0 : now;
        _lastBlankAreaClickPoint = e.Location;
        if (!isDoubleClick) return;

        // Preserve the ExplorerBrowser gesture that was present before the
        // managed Details view replaced its native file-list surface.
        CommandRequested?.Invoke(this, CommandBar.Cmd.GoToParent);
    }

    /// <summary>
    /// The native Details header is its own SysHeader32 child window, so mouse
    /// messages sent there do not reach the ListView's MouseUp event.  Subclass
    /// it only to expose the same column picker as Windows File Explorer.
    /// </summary>
    private sealed class HeaderWindowHook(ManagedDetailsListView owner) : NativeWindow
    {
        private readonly ManagedDetailsListView _owner = owner;

        internal void Attach(IntPtr handle)
        {
            if (Handle == handle) return;
            Detach();
            AssignHandle(handle);
        }

        internal void Detach()
        {
            if (Handle != IntPtr.Zero)
                ReleaseHandle();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_CONTEXTMENU)
            {
                _owner.RequestHeaderContextMenu(ExplorerHost.GetContextMenuScreenLocation(
                    m.LParam, Cursor.Position));
                return;
            }

            base.WndProc(ref m);
        }
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (VirtualMode && CheckBoxes && e.KeyCode == Keys.Space && e.Modifiers == Keys.None
            && ExplorerHost.FileViewer == FileViewerMode.Disabled && FocusedItem is { } checkedItem
            && !IsGroupHeader(checkedItem.Index))
        {
            checkedItem.Selected = !checkedItem.Selected;
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }
        if (e.KeyCode == Keys.Enter && e.Modifiers == (Keys.Alt | Keys.Shift))
        {
            string[] selectedFolders = GetSelectedFolderPaths();
            if (selectedFolders.Length > 0)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                _ = CalculateFolderSizesAsync(selectedFolders, _folderPath, refresh: false);
                return;
            }
        }

        // Handle Home key
        if (e.KeyCode == Keys.Home && e.Modifiers == Keys.None)
        {
            if (Items.Count > 0)
            {
                bool hasSelection = SelectedIndices.Count > 0;
                if (hasSelection)
                {
                    // Files selected: deselect all
                    SelectedIndices.Clear();
                }
                // Set focus and select the first item
                ListViewItem firstItem = Items[0];
                firstItem.Selected = true;
                firstItem.Focused = true;
                EnsureVisible(0);
            }
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }

        // Handle End key
        if (e.KeyCode == Keys.End && e.Modifiers == Keys.None)
        {
            if (Items.Count > 0)
            {
                bool hasSelection = SelectedIndices.Count > 0;
                if (hasSelection)
                {
                    // Files selected: deselect all
                    SelectedIndices.Clear();
                }
                // Set focus and select the last item
                int lastIndex = Items.Count - 1;
                ListViewItem lastItem = Items[lastIndex];
                lastItem.Selected = true;
                lastItem.Focused = true;
                EnsureVisible(lastIndex);
            }
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }

        // Handle Ctrl+Home to navigate to top without losing selection
        if (e.KeyCode == Keys.Home && e.Modifiers == Keys.Control)
        {
            if (Items.Count > 0)
            {
                EnsureVisible(0);
                // Keep selection intact, just move focus to first item
                FocusedItem = Items[0];
            }
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }

        // Handle Ctrl+End to navigate to bottom without losing selection
        if (e.KeyCode == Keys.End && e.Modifiers == Keys.Control)
        {
            if (Items.Count > 0)
            {
                int lastIndex = Items.Count - 1;
                EnsureVisible(lastIndex);
                // Keep selection intact, just move focus to last item
                FocusedItem = Items[lastIndex];
            }
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }

        CommandBar.Cmd? command = e.KeyCode switch
        {
            Keys.C when e.Modifiers == (Keys.Control | Keys.Shift) =>
                CommandBar.Cmd.CopyPaths,
            Keys.Delete => CommandBar.Cmd.Delete,
            Keys.Back when e.Modifiers == Keys.None => CommandBar.Cmd.GoToParent,
            Keys.F2 => CommandBar.Cmd.Rename,
            Keys.A when e.Control => CommandBar.Cmd.SelectAll,
            Keys.C when e.Control => CommandBar.Cmd.Copy,
            Keys.X when e.Control => CommandBar.Cmd.Cut,
            Keys.V when e.Control => CommandBar.Cmd.Paste,
            _ => null,
        };

        if (e.KeyCode == Keys.Space && !e.Control && !e.Alt && !e.Shift
            && ExplorerHost.FileViewer != FileViewerMode.Disabled
            && !IsInlineRenameActive())
        {
            if (SelectedPath is { } path)
                QuickLookRequested?.Invoke(this, path);
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }

        if (command is not { } value) return;
        CommandRequested?.Invoke(this, value);
        e.Handled = true;
        e.SuppressKeyPress = true;
    }

    private string[] GetSelectedFolderPaths()
    {
        var paths = new List<string>(SelectedIndices.Count);
        foreach (int index in SelectedIndices)
            if ((uint)index < (uint)_displayEntries.Count
                && _displayEntries[index].IsDirectory)
                paths.Add(_displayEntries[index].FullPath);
        return paths.ToArray();
    }

    private async Task CalculateFolderSizesAsync(string[] folderPaths, string folderPath, bool refresh)
    {
        CancelFolderSizeCalculation();
        var cancellation = new CancellationTokenSource();
        _folderSizeCalculationCancellation = cancellation;
        try
        {
            (Dictionary<string, long> sizes, string[] incompletePaths) = await Task.Run(
                () => CalculateFolderSizes(folderPaths, cancellation.Token),
                cancellation.Token);
            if (cancellation.IsCancellationRequested || IsDisposed || Disposing
                || !string.Equals(folderPath, _folderPath, StringComparison.OrdinalIgnoreCase))
                return;

            foreach ((string path, long bytes) in sizes) _calculatedFolderSizes[path] = bytes;
            // A folder that is still changing can be unreadable for a moment;
            // a refresh then keeps its previous size rather than blanking it.
            if (!refresh)
                foreach (string path in incompletePaths) _calculatedFolderSizes.Remove(path);

            var selected = new HashSet<string>(folderPaths, StringComparer.OrdinalIgnoreCase);
            _entries = _entries.Select(item =>
            {
                if (!item.IsDirectory || !selected.Contains(item.FullPath)) return item;
                return _calculatedFolderSizes.TryGetValue(item.FullPath, out long bytes)
                    ? item with { Size = FormatFileSize(bytes), SizeBytes = bytes }
                    : item with { Size = string.Empty, SizeBytes = 0 };
            }).ToArray();
            _preparedRows = null;
            await RefreshDisplayAsync();

            if (!cancellation.IsCancellationRequested && incompletePaths.Length > 0)
                AppLog.Warn(null, nameof(CalculateFolderSizesAsync),
                    $"Could not fully calculate the sizes of {incompletePaths.Length} selected folder(s); their Size values remain blank.");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            AppLog.Debug(nameof(CalculateFolderSizesAsync), "Folder-size calculation was canceled.");
        }
        catch (Exception ex)
        {
            AppLog.Warn(ex, nameof(CalculateFolderSizesAsync),
                "Could not calculate the selected folder sizes.");
        }
        finally
        {
            if (ReferenceEquals(_folderSizeCalculationCancellation, cancellation))
                _folderSizeCalculationCancellation = null;
            cancellation.Dispose();
            // Files changed again while this ran: calculate the current sizes.
            if (!IsDisposed && !Disposing
                && string.Equals(folderPath, _folderPath, StringComparison.OrdinalIgnoreCase))
                RecalculateStaleFolderSizes();
        }
    }

    private static (Dictionary<string, long> Sizes, string[] IncompletePaths)
        CalculateFolderSizes(IReadOnlyList<string> folderPaths, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(folderPaths);
        var sizes = new Dictionary<string, long>(folderPaths.Count,
            StringComparer.OrdinalIgnoreCase);
        var incompletePaths = new List<string>();
        foreach (string path in folderPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SelectedSizeResult result = SelectionSizeCalculator.Calculate([path], cancellationToken);
            if (result.IsComplete && result.SelectedFolderCount == 1)
                sizes.Add(path, result.Bytes);
            else
                incompletePaths.Add(path);
        }

        return (sizes, [.. incompletePaths]);
    }

    private void CancelFolderSizeCalculation()
    {
        CancellationTokenSource? cancellation = _folderSizeCalculationCancellation;
        _folderSizeCalculationCancellation = null;
        cancellation?.Cancel();
    }

    /// <summary>Reapplies sizes calculated earlier to freshly loaded rows.</summary>
    private IReadOnlyList<ManagedFileItem> WithCalculatedFolderSizes(
        IReadOnlyList<ManagedFileItem> entries, out bool applied)
    {
        applied = false;
        if (_calculatedFolderSizes.Count == 0) return entries;
        var result = new ManagedFileItem[entries.Count];
        for (int index = 0; index < entries.Count; index++)
        {
            ManagedFileItem item = entries[index];
            if (item.IsDirectory && _calculatedFolderSizes.TryGetValue(item.FullPath, out long bytes))
            {
                item = item with { Size = FormatFileSize(bytes), SizeBytes = bytes };
                applied = true;
            }
            result[index] = item;
        }
        return applied ? result : entries;
    }

    /// <summary>
    /// After a reload caused by file changes, recalculates the folders whose
    /// sizes were requested. A newer reload cancels and restarts this work.
    /// </summary>
    private void RecalculateStaleFolderSizes()
    {
        if (!_folderSizesStale) return;
        // Let a running calculation finish; it recalculates once more when done.
        if (_folderSizeCalculationCancellation is not null) return;
        _folderSizesStale = false;
        var present = _entries
            .Where(item => item.IsDirectory && _calculatedFolderSizes.ContainsKey(item.FullPath))
            .Select(item => item.FullPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string removed in _calculatedFolderSizes.Keys.Where(path => !present.Contains(path)).ToArray())
            _calculatedFolderSizes.Remove(removed);
        if (present.Count > 0)
            _ = CalculateFolderSizesAsync([.. present], _folderPath, refresh: true);
    }

    private bool IsInlineRenameActive() =>
        _editingItemIndex >= 0
        || IsHandleCreated && NativeMethods.SendMessageI(
            Handle, NativeMethods.LVM_GETEDITCONTROL,
            IntPtr.Zero, IntPtr.Zero) != IntPtr.Zero;

    private void OnItemCheck(object? sender, ItemCheckEventArgs e)
    {
        if (_synchronizingItemChecks
            || !CheckBoxes
            || e.Index < 0
            || e.Index >= _displayEntries.Count)
            return;

        ListViewItem item = Items[e.Index];
        bool shouldSelect = e.NewValue == CheckState.Checked;
        BeginInvoke((MethodInvoker)(() =>
        {
            if (IsDisposed || item.ListView != this) return;
            _synchronizingItemChecks = true;
            try
            {
                item.Selected = shouldSelect;
                item.Focused = shouldSelect;
            }
            finally
            {
                _synchronizingItemChecks = false;
            }
            RedrawItem(item.Index);
        }));
    }

    private void OnItemSelectionChanged(object? sender, ListViewItemSelectionChangedEventArgs e)
    {
        if (e.Item is not { } item) return;

        if (CheckBoxes && !_synchronizingItemChecks)
        {
            _synchronizingItemChecks = true;
            try
            {
                item.Checked = e.IsSelected;
            }
            finally
            {
                _synchronizingItemChecks = false;
            }
        }

        RedrawItem(item.Index);
    }

    protected override void OnBeforeLabelEdit(LabelEditEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (_navigationPresentation.IsLoadingFrame || IsGroupHeader(e.Item)) { e.CancelEdit = true; return; }
        FinishNavigationPresentation();
        ResetSmoothWheel();
        bool nativeRename = !_renameInProgress;
        base.OnBeforeLabelEdit(e);
        if (e.CancelEdit) return;
        CancelRenameContinuation();

        // A delayed click starts editing inside the native list-view without
        // calling BeginInlineRename. Leave the edited Name cell to the native
        // text box while every other field keeps its existing renderer.
        _editingItemIndex = e.Item;
        _renameInProgress = true;
        SynchronizeDirect3DSurface();
        if (nativeRename) QueueNativeRenameSelection(e.Item);
    }

    private async void OnAfterLabelEdit(object? sender, LabelEditEventArgs e)
    {
        e.CancelEdit = true;
        try { await CommitLabelEditAsync(e); }
        catch (Exception ex)
        {
            AppLog.Warn(ex, nameof(OnAfterLabelEdit), "Could not finish renaming the selected item.");
            await RunOnUiThreadAsync(() =>
            {
                _renameOperationPending = false;
                _renameInProgress = false;
                CancelRenameContinuation();
                SynchronizeDirect3DSurface();
                _ = RefreshDisplayAsync();
            });
        }
    }

    private async Task CommitLabelEditAsync(LabelEditEventArgs e)
    {
        e.CancelEdit = true;
        _editingItemIndex = -1;
        RenameTabRequest? tabRequest = _renameTabRequest;
        _renameTabRequest = null;
        string folderPath = _folderPath;
        string? path = GetPathAt(e.Item);
        if (e.Label is null || path is null)
        {
            if (tabRequest is not null && path is not null)
                _renameContinuation = new(folderPath, path, path, string.Empty);
            BeginInvoke((MethodInvoker)(() => FinishRename(null, null, folderPath, tabRequest is not null)));
            return;
        }

        string newName = BuildFileSystemName(
            Path.GetFileName(path),
            e.Label,
            _displayEntries[e.Item].IsDirectory,
            _showFileExtensions);
        var rename = new ManagedRenameEventArgs(path, newName);
        _stopRenameAfterCommit = false;
        _renameOperationPending = true;
        RenameRequested?.Invoke(this, rename);
        if (rename.Completion is { } completion) await completion;
        await RunOnUiThreadAsync(() =>
        {
            _renameOperationPending = false;
            if (!ExplorerHost.PathsReferToSameFolder(folderPath, _folderPath))
            {
                _renameInProgress = false;
                _ = RefreshDisplayAsync();
                return;
            }
            if (tabRequest is not null && !_stopRenameAfterCommit && !rename.StopSequence)
            {
                bool succeeded = rename.RenamedPath is not null
                    || string.Equals(Path.GetFileName(path), newName, StringComparison.Ordinal);
                _renameContinuation = succeeded
                    ? tabRequest.TargetPath is { } targetPath
                        ? new(folderPath, rename.RenamedPath ?? path, targetPath) : null
                    : new(folderPath, path, path, e.Label);
            }
            BeginInvoke((MethodInvoker)(() => FinishRename(path, rename.RenamedPath, folderPath, tabRequest is not null)));
        });
    }

    private void FinishRename(string? originalPath, string? renamedPath, string folderPath,
        bool reloadForContinuation = false)
    {
        // Safety net for editors that close without an AfterLabelEdit round-trip.
        _renameInProgress = false;
        if (IsDisposed || Disposing
            || !ExplorerHost.PathsReferToSameFolder(folderPath, _folderPath))
            return;

        if (renamedPath is not null)
        {
            // The watcher can arrive before or after the rename callback. Keep
            // the destination until a fresh snapshot contains it, rather than
            // attempting to restore the old, now nonexistent path.
            _pendingSelectionPath = renamedPath;
            _pendingRenameSourcePath = originalPath;
            _preserveRenameRowOrder = true;
            DirectorySnapshotCache.Invalidate(folderPath);
            Reload(_showHiddenItems);
        }
        else if (reloadForContinuation && _renameContinuation is not null)
        {
            // Wait for current rows before starting the next edit; another Tab
            // must not replace a previous rename's pending path restoration.
            Reload(_showHiddenItems);
        }
        else
        {
            _ = RefreshDisplayAsync();
        }
        SynchronizeDirect3DSurface();
    }

    private void OnDragEnter(object? sender, DragEventArgs e)
    {
        _archiveDragSelection = ArchiveDragData.Read(e.Data);
        // The OLE data object is stable for the whole drag, so the FileDrop
        // payload is fetched once here instead of on every DragOver tick.
        _dragSourcePaths = GetFileDropPaths(e);
        UpdateDragFeedback(e);
        RepaintDragRows(e);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        UpdateDragFeedback(e);
        RepaintDragRows(e);
    }

    private void OnDragLeave(object? sender, EventArgs e)
    {
        EndDragFeedback();
    }

    private void RepaintDragRows(DragEventArgs e)
    {
        if (!IsHandleCreated) return;

        // The OLE drag image can erase owner-drawn subitem text as it moves.
        // Redraw both the row it left and the row under the cursor, including
        // horizontal moves within the same row.
        int itemIndex = HitTest(PointToClient(new Point(e.X, e.Y))).Item?.Index ?? -1;
        if (_dragPaintItemIndex != itemIndex)
            RedrawItem(_dragPaintItemIndex);
        _dragPaintItemIndex = itemIndex;
        RedrawItem(itemIndex);
        // No Update(): forcing a synchronous WM_PAINT inside the OLE DragOver
        // callback stalls drag feedback at pointer sample rate. RedrawItem
        // already invalidates the row; the message loop paints it shortly.
    }

    private void EndDragFeedback()
    {
        _archiveDragSelection = null;
        _dragFeedbackWindow.HideFeedback();
        _dragPaintItemIndex = -1;
        _dragSourcePaths = null;
        if (!IsHandleCreated) return;

        // Restore any adjacent cells that were covered by the drag image or
        // feedback window when the drag was cancelled or completed.
        Invalidate();
        Update();
    }

    private void UpdateDragFeedback(DragEventArgs e)
    {
        if (_archiveDragSelection is not null)
        {
            string destination = GetArchiveDropDestination(PointToClient(new Point(e.X, e.Y)));
            e.Effect = ArchiveDragData.ChooseEffect(e.AllowedEffect, e.KeyState, destination);
            if (e.Effect == DragDropEffects.None) _dragFeedbackWindow.HideFeedback();
            else _dragFeedbackWindow.ShowFeedback(new Point(e.X, e.Y), e.Effect, GetFolderDisplayName(destination));
            return;
        }
        // Cached on DragEnter; the fallback keeps correctness if a DragOver
        // ever arrives without a preceding DragEnter.
        string[]? sourcePaths = _dragSourcePaths ??= GetFileDropPaths(e);
        if (e.Data is null
            || sourcePaths is null
            || string.IsNullOrWhiteSpace(_folderPath))
        {
            e.Effect = DragDropEffects.None;
            _dragFeedbackWindow.HideFeedback();
            return;
        }

        string destinationPath = GetDropDestination(
            PointToClient(new Point(e.X, e.Y)));
        e.Effect = ChooseDropEffect(
            e.AllowedEffect,
            e.KeyState,
            sourcePaths,
            destinationPath);
        if (e.Effect == DragDropEffects.None)
        {
            _dragFeedbackWindow.HideFeedback();
            return;
        }

        if (e.Effect == DragDropEffects.Move
            && IsRedundantMove(sourcePaths, destinationPath))
        {
            e.Effect = DragDropEffects.None;
            _dragFeedbackWindow.HideFeedback();
            return;
        }

        string destinationName = GetFolderDisplayName(destinationPath);
        SetDropDescription(e.Data, e.Effect, destinationName);
        _dragFeedbackWindow.ShowFeedback(new Point(e.X, e.Y), e.Effect, destinationName);
    }

    private static string[]? GetFileDropPaths(DragEventArgs e)
    {
        if (e.Data?.GetData(DataFormats.FileDrop) is not string[] paths
            || paths.Length == 0)
            return null;
        return paths;
    }

    internal static DragDropEffects ChooseDropEffect(
        DragDropEffects allowedEffect,
        int keyState,
        IEnumerable<string> sourcePaths,
        string destinationPath)
    {
        ArgumentNullException.ThrowIfNull(sourcePaths);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        string[] paths = sourcePaths
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .ToArray();
        if (paths.Length == 0) return DragDropEffects.None;

        DragDropEffects requestedEffect;
        if ((keyState & MkControl) != 0)
        {
            requestedEffect = DragDropEffects.Copy;
        }
        else if ((keyState & MkShift) != 0)
        {
            requestedEffect = DragDropEffects.Move;
        }
        else
        {
            requestedEffect = FileDragDropPolicy.ShouldMoveByDefault(
                paths, destinationPath)
                ? DragDropEffects.Move
                : DragDropEffects.Copy;
        }

        if ((allowedEffect & requestedEffect) != 0) return requestedEffect;
        if ((allowedEffect & DragDropEffects.Copy) != 0) return DragDropEffects.Copy;
        if ((allowedEffect & DragDropEffects.Move) != 0) return DragDropEffects.Move;
        return DragDropEffects.None;
    }

    private void OnItemDrag(object? sender, ItemDragEventArgs e)
    {
        string[] paths = SelectedPaths.ToArray();
        if (paths.Length == 0) return;

        var fileDropList = new StringCollection();
        fileDropList.AddRange(paths);
        var data = new DataObject();
        data.SetFileDropList(fileDropList);
        try
        {
            DoDragDrop(data, DragDropEffects.Copy | DragDropEffects.Move);
        }
        finally
        {
            EndDragFeedback();
        }
    }

    private void OnDragDrop(object? sender, DragEventArgs e)
    {
        ArchiveDragSelection? archiveSelection = _archiveDragSelection ?? ArchiveDragData.Read(e.Data);
        EndDragFeedback();
        if (archiveSelection is not null)
        {
            string destination = GetArchiveDropDestination(PointToClient(new Point(e.X, e.Y)));
            e.Effect = ArchiveDragData.ChooseEffect(e.AllowedEffect, e.KeyState, destination);
            if (e.Effect != DragDropEffects.None)
                ArchiveDropRequested?.Invoke(this, new(archiveSelection, destination));
            return;
        }
        if (e.Data?.GetData(DataFormats.FileDrop) is not string[] paths
            || paths.Length == 0
            || string.IsNullOrWhiteSpace(_folderPath))
            return;

        string destinationPath = GetDropDestination(PointToClient(new Point(e.X, e.Y)));

        e.Effect = ChooseDropEffect(
            e.AllowedEffect,
            e.KeyState,
            paths,
            destinationPath);
        if (e.Effect == DragDropEffects.None)
            return;

        FileOperationKind operation = e.Effect == DragDropEffects.Move
            ? FileOperationKind.Move
            : FileOperationKind.Copy;
        if (operation == FileOperationKind.Move && IsRedundantMove(paths, destinationPath))
            return;

        OperationManager.Current?.Start(operation, paths, destinationPath);
    }

    private string GetDropDestination(Point clientPoint)
    {
        int index = HitTest(clientPoint).Item?.Index ?? -1;
        return (uint)index < (uint)_displayEntries.Count && _displayEntries[index].IsDirectory
            ? _displayEntries[index].FullPath : _folderPath;
    }

    internal static bool IsRedundantMove(IEnumerable<string> sourcePaths, string destinationPath)
    {
        ArgumentNullException.ThrowIfNull(sourcePaths);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        string[] paths = sourcePaths
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .ToArray();
        if (paths.Length == 0) return false;

        // A folder cannot be moved onto itself; moving all items that already
        // belong to the destination is a no-op and must not open a conflict UI.
        return paths.Any(path => ExplorerHost.PathsReferToSameFolder(path, destinationPath))
            || paths.All(path => ExplorerHost.PathsReferToSameFolder(
                Path.GetDirectoryName(path), destinationPath));
    }

    internal static NativeMethods.DROPDESCRIPTION CreateDropDescription(
        DragDropEffects effect, string destinationName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationName);

        bool isCopy = effect == DragDropEffects.Copy;
        return new NativeMethods.DROPDESCRIPTION
        {
            type = isCopy
                ? NativeMethods.DROPIMAGETYPE.Copy
                : NativeMethods.DROPIMAGETYPE.Move,
            szMessage = isCopy ? "Copy to %1" : "Move to %1",
            szInsert = destinationName,
        };
    }

    internal static void SetDropDescription(
        IDataObject dataObject, DragDropEffects effect, string destinationName)
    {
        // Only our DataObject can be changed.  Windows Explorer's IDataObject
        // is intentionally treated as read-only when it is the drag source.
        if (dataObject is not DataObject) return;

        NativeMethods.DROPDESCRIPTION description = CreateDropDescription(effect, destinationName);
        int descriptionSize = Marshal.SizeOf<NativeMethods.DROPDESCRIPTION>();
        byte[] buffer = new byte[descriptionSize];
        IntPtr nativeDescription = Marshal.AllocHGlobal(descriptionSize);
        try
        {
            Marshal.StructureToPtr(description, nativeDescription, false);
            Marshal.Copy(nativeDescription, buffer, 0, buffer.Length);
        }
        finally
        {
            Marshal.DestroyStructure<NativeMethods.DROPDESCRIPTION>(nativeDescription);
            Marshal.FreeHGlobal(nativeDescription);
        }

        dataObject.SetData(
            DropDescriptionFormat,
            autoConvert: false,
            new MemoryStream(buffer, writable: false));
    }

    private static string GetFolderDisplayName(string folderPath)
    {
        string trimmedPath = folderPath.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar);
        string name = Path.GetFileName(trimmedPath);
        return string.IsNullOrEmpty(name) ? folderPath : name;
    }

    private void OnDrawColumnHeader(object? sender, DrawListViewColumnHeaderEventArgs e)
    {
        e.Graphics.FillRectangle(GdiResourceCache.GetSolid(ThemeManager.Surface), e.Bounds);
        if (_columnDragFeedback.IsDraggingColumn(e.ColumnIndex)) return;
        ListViewColumnSeparator.Draw(this, e.Graphics, e.Bounds);
        e.Graphics.DrawLine(GdiResourceCache.GetPen(ThemeManager.Border),
            e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);

        var textBounds = Rectangle.Inflate(e.Bounds, -LogicalToDeviceUnits(6), 0);
        bool isSortColumn = e.ColumnIndex >= 0
            && e.ColumnIndex < _visibleColumns.Count
            && _visibleColumns[e.ColumnIndex].Id == _sortColumnId;
        if (isSortColumn)
            textBounds = ListViewSortIndicator.Draw(e.Graphics, e.Bounds,
                textBounds, DeviceDpi, _sortAscending);

        TextRenderer.DrawText(e.Graphics, e.Header?.Text ?? string.Empty, Font,
            textBounds, ThemeManager.MutedText,
            GetTextFlags(e.Header?.TextAlign ?? HorizontalAlignment.Left));
    }

    private void OnDrawItem(object? sender, DrawListViewItemEventArgs e)
    {
        if (IsGroupHeader(e.ItemIndex)) { DrawVirtualGroupHeader(e); return; }
        if (Direct3DRenderingActive) return;
        if (e.Item is not { } item) return;
        
        // Issue #5: Cache the row background color to avoid re-computing in OnDrawSubItem
        _cachedRowBackColor = GetItemBackColor(item);
        _cachedRowBackColorItemIndex = e.ItemIndex;
        
        ListViewRowBackground.DrawTrailingArea(this, e.Graphics, e.Bounds, _cachedRowBackColor);
    }

    private void OnDrawSubItem(object? sender, DrawListViewSubItemEventArgs e)
    {
        if (IsGroupHeader(e.ItemIndex)) return;
        if (Direct3DRenderingActive) return;
        if (e.Item is not { } item || e.SubItem is not { } subItem) return;
        
        // Issue #5: Reuse cached background color instead of re-computing
        Color background = _cachedRowBackColorItemIndex == e.ItemIndex 
            ? _cachedRowBackColor 
            : GetItemBackColor(item);
        Color foreground = GetItemTextColor(item);
        
        e.Graphics.FillRectangle(GdiResourceCache.GetSolid(background), e.Bounds);
        int textInset = LogicalToDeviceUnits(6);
        Rectangle textBounds = Rectangle.Inflate(e.Bounds, -textInset, 0);
        if (e.ColumnIndex == 0)
        {
            int contentLeft = e.Bounds.Left;
            if (CheckBoxes)
            {
                CheckBoxState state = item.Selected
                    ? CheckBoxState.CheckedNormal
                    : CheckBoxState.UncheckedNormal;
                Size checkBoxSize = CheckBoxRenderer.GetGlyphSize(e.Graphics, state);
                var checkBoxLocation = new Point(
                    e.Bounds.Left + LogicalToDeviceUnits(4),
                    e.Bounds.Top + Math.Max(0, (e.Bounds.Height - checkBoxSize.Height) / 2));
                CheckBoxRenderer.DrawCheckBox(e.Graphics, checkBoxLocation, state);
                contentLeft = checkBoxLocation.X + checkBoxSize.Width
                    + LogicalToDeviceUnits(4);
            }

            if (item.ImageIndex >= 0 && item.ImageIndex < _rowHeightImageList.Images.Count)
            {
                if (item.Tag is string path && ClipboardCutState.Contains(path))
                    DrawMutedRowIcon(e.Graphics, item.ImageIndex,
                        new Point(contentLeft, e.Bounds.Top));
                else
                    _rowHeightImageList.Draw(e.Graphics,
                        new Point(contentLeft, e.Bounds.Top), item.ImageIndex);
            }

            // Match the compact icon-to-label gap used by the native navigation
            // tree. The image-list canvas already reserves the icon's left edge;
            // do not add the general column inset a second time.
            textBounds.X = contentLeft + _rowHeightImageList.ImageSize.Width
                + LogicalToDeviceUnits(IconPadding);
            textBounds.Width = Math.Max(1,
                e.Bounds.Right - textInset - textBounds.X);
        }
        // Owner drawing normally repaints the label even while ListView's edit
        // control is open. That leaves pieces of "New folder" behind the text
        // the user types. Keep the row background and icon, but let the editor
        // be the only painter for the Name cell during inline rename.
        if (e.ColumnIndex != 0 || item.Index != _editingItemIndex)
            TextRenderer.DrawText(e.Graphics, subItem.Text, Font,
                textBounds, foreground,
                GetTextFlags(e.Header?.TextAlign ?? HorizontalAlignment.Left));

        ListViewColumnSeparator.Draw(this, e.Graphics, e.Bounds);

        if (item.Selected && item.Focused)
        {
            var focusBounds = new Rectangle(1, e.Bounds.Top,
                Math.Max(1, ClientSize.Width - 2), e.Bounds.Height);
            var state = e.Graphics.Save();
            try
            {
                e.Graphics.SetClip(e.Bounds, System.Drawing.Drawing2D.CombineMode.Intersect);
                ControlPaint.DrawFocusRectangle(e.Graphics, focusBounds, foreground, background);
            }
            finally
            {
                e.Graphics.Restore(state);
            }
        }
    }

    private void DrawMutedRowIcon(Graphics graphics, int imageIndex, Point location)
    {
        int ownedImageIndex = imageIndex - 1;
        if (ownedImageIndex < 0 || ownedImageIndex >= _rowIconImages.Count)
            return;

        Bitmap image = _rowIconImages[ownedImageIndex];
        using var attributes = new ImageAttributes();
        attributes.SetColorMatrix(new ColorMatrix
        {
            Matrix00 = 1f,
            Matrix11 = 1f,
            Matrix22 = 1f,
            Matrix33 = 0.42f,
            Matrix44 = 1f,
        });
        graphics.DrawImage(image,
            new Rectangle(location, _rowHeightImageList.ImageSize),
            0, 0, image.Width, image.Height, GraphicsUnit.Pixel, attributes);
    }

    private static TextFormatFlags GetTextFlags(HorizontalAlignment alignment)
    {
        TextFormatFlags flags = TextFormatFlags.VerticalCenter
            | TextFormatFlags.SingleLine
            | TextFormatFlags.EndEllipsis;
        return alignment switch
        {
            HorizontalAlignment.Center => flags | TextFormatFlags.HorizontalCenter,
            HorizontalAlignment.Right => flags | TextFormatFlags.Right,
            _ => flags | TextFormatFlags.Left,
        };
    }

    private static string FormatFileSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024):F1} MB";
        return $"{bytes / (1024.0 * 1024 * 1024):F2} GB";
    }

    internal static int GetMinimumRowHeight(bool compactMode) => compactMode
        ? CompactMinimumRowHeight
        : StandardMinimumRowHeight;

    internal static string GetDisplayName(
        string name,
        bool isDirectory,
        bool showFileExtensions)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (isDirectory || showFileExtensions) return name;

        ReadOnlySpan<char> extension = Path.GetExtension(name.AsSpan());
        return extension.IsEmpty ? name : name[..^extension.Length];
    }

    internal static string BuildFileSystemName(
        string originalName,
        string editedName,
        bool isDirectory,
        bool showFileExtensions)
    {
        ArgumentNullException.ThrowIfNull(originalName);
        ArgumentNullException.ThrowIfNull(editedName);
        if (isDirectory || showFileExtensions) return editedName;

        string extension = Path.GetExtension(originalName);
        return string.Concat(editedName, extension);
    }

    private static readonly IReadOnlyDictionary<string, string> EmptyPropertyValues =
        new Dictionary<string, string>();

    private static readonly ColumnDefinition[] BaseColumns =
    [
        new("Name", "Name", 180, 180),
        new("DateModified", "Date modified", 120, 120),
        new("Type", "Type", 100, 100),
        new("Size", "Size", 80, 80, HorizontalAlignment.Right),
        new("DateCreated", "Date created", 120, 120),
        new("Attributes", "Attributes", 110, 100),
        new("Extension", "Extension", 90, 80),
        new("FullPath", "Full path", 220, 160),
    ];

    internal readonly record struct ColumnDefinition(
        string Id,
        string Text,
        int PreferredWidth,
        int MinimumWidth,
        HorizontalAlignment Alignment = HorizontalAlignment.Left,
        NativeMethods.PROPERTYKEY? PropertyKey = null);

    private readonly record struct ManagedFileItem(
        string Name,
        string FullPath,
        string Type,
        string Size,
        DateTime Modified,
        DateTime Created,
        FileAttributes Attributes,
        string Extension,
        bool IsDirectory,
        long SizeBytes,
        IReadOnlyDictionary<string, string> Properties)
    {
        internal string OriginalOrderName { get; init; } = Name;
        internal string? GroupHeader { get; init; }

        internal string GetDisplayValue(ColumnDefinition column) => GroupHeader is not null
            ? column.Id == "Name" ? Name : string.Empty
            : column.Id switch
        {
            "Name" => Name,
            "DateModified" => Modified.ToString("g"),
            "Type" => Type,
            "Size" => Size,
            "DateCreated" => Created.ToString("g"),
            "Attributes" => Attributes.ToString(),
            "Extension" => Extension,
            "FullPath" => FullPath,
            _ when Properties.TryGetValue(column.Id, out string? value) => value,
            _ => string.Empty,
        };
    }

    /// <summary>
    /// A compact, scrollable picker hosted in a ToolStripDropDown.  It has the
    /// interaction model of File Explorer's header popup, while still exposing
    /// the complete Windows Shell column catalogue through filtering.
    /// </summary>
    private sealed class ColumnChooserPopup : ToolStripDropDown
    {
        private readonly ManagedDetailsListView _owner;
        private readonly IReadOnlyList<ColumnDefinition> _availableColumns;
        private readonly HashSet<string> _selectedColumnIds;
        private readonly TextBox _searchBox;
        private readonly CheckedListBox _columnList;
        private bool _rebuildingList;

        internal ColumnChooserPopup(
            ManagedDetailsListView owner,
            IReadOnlyList<ColumnDefinition> availableColumns,
            IReadOnlyList<ColumnDefinition> existingColumns)
        {
            ArgumentNullException.ThrowIfNull(owner);
            ArgumentNullException.ThrowIfNull(availableColumns);
            ArgumentNullException.ThrowIfNull(existingColumns);
            _owner = owner;
            _availableColumns = availableColumns;
            _selectedColumnIds = existingColumns.Select(static column => column.Id)
                .ToHashSet(StringComparer.Ordinal);

            int width = Scale(owner, 420);
            int height = Scale(owner, 510);
            AutoSize = false;
            AutoClose = true;
            Padding = Padding.Empty;
            Margin = Padding.Empty;
            Size = new Size(width, height);
            BackColor = ThemeManager.Surface;

            _searchBox = new TextBox
            {
                Dock = DockStyle.Top,
                PlaceholderText = "Search columns",
                Margin = Padding.Empty,
                BackColor = ThemeManager.Window,
                ForeColor = ThemeManager.Text,
            };
            _searchBox.TextChanged += (_, _) => RebuildList();

            _columnList = new CheckedListBox
            {
                Dock = DockStyle.Fill,
                CheckOnClick = true,
                DisplayMember = nameof(ColumnDefinition.Text),
                BackColor = ThemeManager.Window,
                ForeColor = ThemeManager.Text,
                BorderStyle = BorderStyle.FixedSingle,
            };
            _columnList.ItemCheck += OnColumnItemCheck;

            var caption = new Label
            {
                Dock = DockStyle.Top,
                Height = Scale(owner, 28),
                Text = "Details columns",
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(Scale(owner, 8), 0, 0, 0),
                BackColor = ThemeManager.Surface,
                ForeColor = ThemeManager.Text,
            };
            var tip = new Label
            {
                Dock = DockStyle.Bottom,
                Height = Scale(owner, 28),
                Text = "Tick a column to add or remove it",
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(Scale(owner, 8), 0, 0, 0),
                BackColor = ThemeManager.Surface,
                ForeColor = ThemeManager.MutedText,
            };

            var searchContainer = new Panel
            {
                Dock = DockStyle.Top,
                Height = Scale(owner, 40),
                Padding = new Padding(Scale(owner, 8)),
                BackColor = ThemeManager.Surface,
            };
            searchContainer.Controls.Add(_searchBox);

            var content = new Panel
            {
                Size = new Size(width, height),
                BackColor = ThemeManager.Surface,
            };
            content.Controls.Add(_columnList);
            content.Controls.Add(searchContainer);
            content.Controls.Add(caption);
            content.Controls.Add(tip);
            Items.Add(new ToolStripControlHost(content)
            {
                AutoSize = false,
                Margin = Padding.Empty,
                Padding = Padding.Empty,
                Size = content.Size,
            });
            Opened += (_, _) => _searchBox.Focus();
            RebuildList();
        }

        private void RebuildList()
        {
            string filter = _searchBox.Text.Trim();
            IEnumerable<ColumnDefinition> filtered = _availableColumns;
            if (!string.IsNullOrEmpty(filter))
            {
                filtered = filtered.Where(column =>
                    column.Text.Contains(filter, StringComparison.CurrentCultureIgnoreCase));
            }

            _columnList.BeginUpdate();
            try
            {
                _rebuildingList = true;
                _columnList.Items.Clear();
                foreach (ColumnDefinition column in filtered)
                {
                    int index = _columnList.Items.Add(column);
                    _columnList.SetItemChecked(index, _selectedColumnIds.Contains(column.Id));
                }
            }
            finally
            {
                _rebuildingList = false;
                _columnList.EndUpdate();
            }
        }

        private void OnColumnItemCheck(object? sender, ItemCheckEventArgs e)
        {
            if (_rebuildingList) return;
            if (_columnList.Items[e.Index] is not ColumnDefinition column) return;
            if (column.Id == "Name" && e.NewValue == CheckState.Unchecked)
            {
                e.NewValue = CheckState.Checked;
                return;
            }

            if (e.NewValue == CheckState.Checked)
                _selectedColumnIds.Add(column.Id);
            else
                _selectedColumnIds.Remove(column.Id);

            _owner.BeginInvoke((MethodInvoker)(() =>
            {
                if (!_owner.IsDisposed)
                    _owner.ApplyColumnSelection(_selectedColumnIds);
            }));
        }

        private static int Scale(Control control, int logicalPixels) =>
            (int)Math.Round(logicalPixels * control.DeviceDpi / 96f);

    }
}

internal sealed class ManagedContextMenuEventArgs(string path, Point location) : EventArgs
{
    internal string Path { get; } = path;
    internal Point Location { get; } = location;
}

internal sealed class ManagedBackgroundContextMenuEventArgs(Point location) : EventArgs
{
    internal Point Location { get; } = location;
}

internal sealed class ManagedRenameEventArgs(string path, string newName) : EventArgs
{
    internal string Path { get; } = path;
    internal string NewName { get; } = newName;
    internal string? RenamedPath { get; set; }
    internal Task? Completion { get; set; }
    internal bool StopSequence { get; set; }
}

internal enum ManagedDetailsSortColumn
{
    Name,
    DateModified,
    Type,
    Size,
}

internal enum ManagedDetailsGroupColumn
{
    Name,
    DateModified,
    Type,
    Size,
}

