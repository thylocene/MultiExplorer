using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MultiExplorer;

/// <summary>
/// One Shell navigation tree shared by both explorer panes. The tree is a
/// standalone NamespaceTreeControl on its own STA thread, so selecting the
/// active pane's folder only moves the tree's highlight: no browser navigates
/// and no native window is rebuilt when the active pane changes.
/// </summary>
internal sealed class SharedNavigationTree : Control
{
    internal const int DefaultLogicalWidth = 220;
    internal const int MinimumLogicalWidth = 120;
    internal const int MaximumLogicalWidth = 800;
    private const int GripLogicalWidth = 4;

    private const uint NstcsHasExpandos = 0x00000001;
    private const uint NstcsFullRowSelect = 0x00000008;
    private const uint NstcsRootHasExpando = 0x00000040;
    private const uint NstcsShowSelectionAlways = 0x00000080;
    private const uint NstcsNoInfoTip = 0x00000200;
    private const uint NstcsEvenHeight = 0x00000400;
    private const uint NstcsNoEditLabels = 0x00010000;
    private const uint NstcsTabStop = 0x00020000;
    private const uint NstcsAutoHScroll = 0x00100000;
    private const uint NstcsFadeInOutExpandos = 0x00200000;
    private const uint NstcrsHidden = 0x1;
    private const uint NstcrsExpanded = 0x2;
    private const uint ShcontfFolders = 0x20;
    private const uint ShcontfNavigationEnum = 0x1000;
    private const uint NstcisSelected = 0x1;
    private const uint NstcisExpanded = 0x2;
    private const uint SigdnFileSysPath = 0x80058000;
    private const uint SigdnDesktopAbsoluteParsing = 0x80028000;
    private const int SyncAttempts = 40;

    private static readonly Guid NamespaceTreeControlClsid = new("AE054212-3535-4430-83ED-D501AA6680E6");
    private static readonly Guid ShellItemId = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");

    private readonly SynchronizationContext? _uiContext;
    private BrowserThread? _thread;
    // Owned by the tree thread.
    private NativeMethods.INameSpaceTreeControl? _tree;
    private SharedNavigationTreeEvents? _events;
    private uint _eventsCookie;
    private IntPtr _treeWindow;
    // The folder the active pane shows; read on the tree thread.
    private volatile string? _displayedPath;
    private int _syncGeneration;
    private bool _launchRequested;

    private int _logicalWidth;
    private bool _dragging;
    private int _dragStartX;
    private int _dragStartWidth;

    internal SharedNavigationTree(int logicalWidth)
    {
        _logicalWidth = ClampLogicalWidth(logicalWidth);
        _uiContext = SynchronizationContext.Current;
        SetStyle(ControlStyles.Selectable, false);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        AccessibleName = "Navigation pane";
        AccessibleRole = AccessibleRole.Outline;
    }

    /// <summary>Raised on the UI thread when the user opens a folder in the tree.</summary>
    internal event EventHandler<string>? FolderInvoked;

    /// <summary>Raised on the UI thread while the user resizes the pane.</summary>
    internal event EventHandler? LogicalWidthChanged;

    /// <summary>Raised on the UI thread once a resize drag ends.</summary>
    internal event EventHandler? LogicalWidthCommitted;

    /// <summary>Pane width in 96-DPI units, independent of the current monitor.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal int LogicalWidth
    {
        get => _logicalWidth;
        set
        {
            int width = ClampLogicalWidth(value);
            if (width == _logicalWidth) return;
            _logicalWidth = width;
            LogicalWidthChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    internal int ScaledWidth => (int)Math.Round(_logicalWidth * DeviceDpi / 96d);

    internal string? DisplayedPath => _displayedPath;

    /// <summary>Reads the folder the native tree has selected, from its own thread.</summary>
    internal async Task<string?> GetNativeSelectedPathAsync(CancellationToken cancellationToken = default)
    {
        if (_thread is not { } thread) return null;
        string? selected = null;
        await thread.InvokeAsync(() => selected = GetSelectedItemPath(), cancellationToken)
            .ConfigureAwait(false);
        return selected;
    }

    internal static int ClampLogicalWidth(int width) =>
        width <= 0 ? DefaultLogicalWidth : Math.Clamp(width, MinimumLogicalWidth, MaximumLogicalWidth);

    /// <summary>
    /// Decides whether a click in the tree opens a folder: a single left click on
    /// the item itself, never on its expand button.
    /// </summary>
    internal static bool ShouldInvokeOnClick(uint hitTest, uint clickType)
    {
        const uint nstcehtOnItemButton = 0x10;
        const uint nstcehtOnItem = 0x46; // icon, label or state icon
        const uint nstcehtOnItemRight = 0x20;
        const uint nstcectLButton = 0x1;
        const uint nstcectButtonMask = 0x3;
        const uint nstcectDblClick = 0x4;
        if ((clickType & nstcectButtonMask) != nstcectLButton
            || (clickType & nstcectDblClick) != 0) return false;
        if ((hitTest & nstcehtOnItemButton) != 0) return false;
        return (hitTest & (nstcehtOnItem | nstcehtOnItemRight)) != 0;
    }

    /// <summary>Starts the native tree. Call once the panes have presented.</summary>
    internal void Launch()
    {
        _launchRequested = true;
        LaunchIfReady();
    }

    /// <summary>
    /// Highlights <paramref name="path"/> without opening it. Called whenever the
    /// active pane or its folder changes.
    /// </summary>
    internal void ShowFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        _displayedPath = path;
        int generation = Interlocked.Increment(ref _syncGeneration);
        _thread?.Post(() => SyncSelection(path, generation, SyncAttempts));
    }

    internal void ApplyTheme()
    {
        Invalidate();
        if (_thread is not { } thread) return;
        thread.Post(() =>
        {
            if (thread.Handle == IntPtr.Zero) return;
            ThemeManager.ApplyNativeWindow(thread.Handle);
            ThemeManager.RepairNativeNavigationTheme(thread.Handle);
        });
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        LaunchIfReady();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        LaunchIfReady();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        LaunchIfReady();
        QueueNativeBounds();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        LogicalWidthChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        using (var background = new SolidBrush(ThemeManager.NavigationPane))
            e.Graphics.FillRectangle(background, ClientRectangle);
        int grip = GripWidth;
        using var divider = new SolidBrush(ThemeManager.Border);
        int lineWidth = Math.Max(1, DeviceDpi / 96);
        e.Graphics.FillRectangle(divider, ClientSize.Width - grip + (grip - lineWidth) / 2, 0,
            lineWidth, ClientSize.Height);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging)
        {
            int delta = e.X - _dragStartX;
            LogicalWidth = _dragStartWidth + (int)Math.Round(delta * 96d / DeviceDpi);
            return;
        }
        Cursor = e.X >= ClientSize.Width - GripWidth ? Cursors.VSplit : Cursors.Default;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || e.X < ClientSize.Width - GripWidth) return;
        _dragging = true;
        _dragStartX = e.X;
        _dragStartWidth = _logicalWidth;
        Capture = true;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        EndDrag();
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        EndDrag();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) ShutdownTree();
        base.Dispose(disposing);
    }

    private int GripWidth => Math.Max(3, (int)Math.Round(GripLogicalWidth * DeviceDpi / 96d));

    private void EndDrag()
    {
        if (!_dragging) return;
        _dragging = false;
        Capture = false;
        LogicalWidthCommitted?.Invoke(this, EventArgs.Empty);
    }

    private (int Width, int Height) NativeSize() =>
        (Math.Max(1, ClientSize.Width - GripWidth), Math.Max(1, ClientSize.Height));

    private void LaunchIfReady()
    {
        if (!_launchRequested || _thread is not null || IsDisposed || Disposing
            || !IsHandleCreated || !Visible || Width <= 0 || Height <= 0) return;

        (int width, int height) = NativeSize();
        // Create hidden, theme on the tree's thread, then reveal: the tree must
        // not paint its default white canvas in the dark theme.
        var thread = new BrowserThread(Handle, width, height, initiallyVisible: false);
        _thread = thread;
        thread.Post(() => CreateTree(thread, width, height));
    }

    private void QueueNativeBounds()
    {
        if (_thread is not { } thread) return;
        (int width, int height) = NativeSize();
        thread.Post(() =>
        {
            if (thread.Handle == IntPtr.Zero) return;
            NativeMethods.MoveWindow(thread.Handle, 0, 0, width, height, true);
            if (_treeWindow != IntPtr.Zero)
                NativeMethods.MoveWindow(_treeWindow, 0, 0, width, height, true);
        });
    }

    private void CreateTree(BrowserThread thread, int width, int height)
    {
        try
        {
            Type type = Type.GetTypeFromCLSID(NamespaceTreeControlClsid)
                ?? throw new InvalidOperationException("CLSID_NamespaceTreeControl is not registered.");
            var tree = (NativeMethods.INameSpaceTreeControl)Activator.CreateInstance(type)!;
            _tree = tree;
            var bounds = new NativeMethods.RECT { Left = 0, Top = 0, Right = width, Bottom = height };
            uint style = NstcsHasExpandos | NstcsFullRowSelect | NstcsRootHasExpando
                | NstcsShowSelectionAlways | NstcsNoInfoTip | NstcsEvenHeight
                | NstcsNoEditLabels | NstcsTabStop | NstcsAutoHScroll | NstcsFadeInOutExpandos;
            Marshal.ThrowExceptionForHR(tree.Initialize(thread.Handle, ref bounds, style));

            _events = new SharedNavigationTreeEvents(this);
            IntPtr sink = Marshal.GetIUnknownForObject(_events);
            try
            {
                if (tree.TreeAdvise(sink, out uint cookie) >= 0) _eventsCookie = cookie;
                else AppLog.Warn(null, nameof(SharedNavigationTree), "The navigation tree did not accept event callbacks.");
            }
            finally { Marshal.Release(sink); }

            AppendDesktopRoot(tree);
            _treeWindow = NativeMethods.GetWindow(thread.Handle, 5 /* GW_CHILD */);
            ThemeManager.ApplyNativeWindow(thread.Handle);
            ThemeManager.RepairNativeNavigationTheme(thread.Handle);
            NativeMethods.ShowWindow(thread.Handle, 4 /* SW_SHOWNOACTIVATE */);
            if (_displayedPath is { } path)
                SyncSelection(path, Volatile.Read(ref _syncGeneration), SyncAttempts);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException
            or InvalidCastException or UnauthorizedAccessException)
        {
            AppLog.Warn(ex, nameof(SharedNavigationTree), "Could not create the navigation pane.");
        }
    }

    private static void AppendDesktopRoot(NativeMethods.INameSpaceTreeControl tree)
    {
        // The hidden, expanded Desktop root lists the same top-level entries
        // as File Explorer's navigation pane (Home, OneDrive, This PC, Network).
        Marshal.ThrowExceptionForHR(SHGetSpecialFolderLocation(IntPtr.Zero, 0 /* CSIDL_DESKTOP */, out IntPtr pidl));
        try
        {
            Guid itemId = ShellItemId;
            Marshal.ThrowExceptionForHR(SHCreateItemFromIDList(pidl, ref itemId, out IntPtr itemPointer));
            var root = (NativeMethods.IShellItem)Marshal.GetObjectForIUnknown(itemPointer);
            Marshal.Release(itemPointer);
            try
            {
                Marshal.ThrowExceptionForHR(tree.AppendRoot(root,
                    ShcontfFolders | ShcontfNavigationEnum, NstcrsHidden | NstcrsExpanded, IntPtr.Zero));
            }
            finally { Marshal.ReleaseComObject(root); }
        }
        finally { NativeMethods.CoTaskMemFree(pidl); }
    }

    private void SyncSelection(string path, int generation, int attemptsLeft)
    {
        if (_tree is not { } tree || generation != Volatile.Read(ref _syncGeneration)) return;
        var chain = new List<NativeMethods.IShellItem>();
        bool selected = false;
        try
        {
            // chain[0] is the folder itself; later entries are its ancestors up
            // to the Desktop root.
            NativeMethods.IShellItem? item = CreateItem(path);
            while (item is not null && chain.Count < 128)
            {
                chain.Add(item);
                item = item.GetParent(out NativeMethods.IShellItem parent) >= 0 ? parent : null;
            }
            selected = SelectOrExpandTowards(tree, chain);
        }
        catch (COMException ex)
        {
            AppLog.Debug(ex, nameof(SharedNavigationTree), $"Could not select '{path}' in the navigation pane.");
        }
        finally
        {
            foreach (NativeMethods.IShellItem item in chain) Marshal.ReleaseComObject(item);
        }

        if (selected || attemptsLeft <= 1 || _thread is not { } thread) return;
        _ = RetrySelectionAsync(thread, path, generation, attemptsLeft - 1);
    }

    /// <summary>
    /// Moves the highlight one step towards the folder. NamespaceTreeControl
    /// only knows items whose parents it has expanded and loads children in the
    /// background, so select the deepest loaded ancestor, expand it, and let a
    /// later pass continue. A folder the tree does not list, such as a hidden
    /// one, leaves its nearest listed ancestor highlighted.
    /// </summary>
    private static bool SelectOrExpandTowards(
        NativeMethods.INameSpaceTreeControl tree, IReadOnlyList<NativeMethods.IShellItem> chain)
    {
        for (int index = 0; index < chain.Count; index++)
        {
            NativeMethods.IShellItem item = chain[index];
            if (tree.GetItemState(item, NstcisSelected | NstcisExpanded, out uint state) < 0)
                continue;
            if ((state & NstcisSelected) == 0)
            {
                // An item the tree has not loaded cannot take the selection.
                tree.SetItemState(item, NstcisSelected, NstcisSelected);
                if (tree.GetItemState(item, NstcisSelected, out uint selectedState) < 0
                    || (selectedState & NstcisSelected) == 0)
                    continue;
            }
            tree.EnsureItemVisible(item);
            if (index == 0) return true;
            if ((state & NstcisExpanded) == 0)
                tree.SetItemState(item, NstcisExpanded, NstcisExpanded);
            return false;
        }
        return false;
    }

    private async Task RetrySelectionAsync(BrowserThread thread, string path, int generation, int attemptsLeft)
    {
        await Task.Delay(100).ConfigureAwait(false);
        thread.Post(() => SyncSelection(path, generation, attemptsLeft));
    }

    private static NativeMethods.IShellItem? CreateItem(string path)
    {
        Guid itemId = ShellItemId;
        if (NativeMethods.SHCreateItemFromParsingName(path, IntPtr.Zero, ref itemId, out IntPtr pointer) < 0
            || pointer == IntPtr.Zero)
            return null;
        try { return (NativeMethods.IShellItem)Marshal.GetObjectForIUnknown(pointer); }
        finally { Marshal.Release(pointer); }
    }

    internal static string? GetItemPath(IntPtr itemPointer)
    {
        if (itemPointer == IntPtr.Zero) return null;
        var item = (NativeMethods.IShellItem)Marshal.GetObjectForIUnknown(itemPointer);
        try
        {
            if (item.GetDisplayName(SigdnFileSysPath, out string path) >= 0 && !string.IsNullOrEmpty(path))
                return path;
            return item.GetDisplayName(SigdnDesktopAbsoluteParsing, out path) >= 0
                && !string.IsNullOrEmpty(path) ? path : null;
        }
        finally { Marshal.ReleaseComObject(item); }
    }

    internal string? GetSelectedItemPath()
    {
        if (_tree is not { } tree || tree.GetSelectedItems(out IntPtr array) < 0 || array == IntPtr.Zero)
            return null;
        try
        {
            if (NativeMethods.ShellItemArrayGetCount(array, out uint count) < 0 || count == 0
                || NativeMethods.ShellItemArrayGetItemAt(array, 0, out IntPtr item) < 0
                || item == IntPtr.Zero)
                return null;
            try { return GetItemPath(item); }
            finally { Marshal.Release(item); }
        }
        finally { Marshal.Release(array); }
    }

    internal void RaiseFolderInvoked(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        void Raise()
        {
            if (!IsDisposed && !Disposing) FolderInvoked?.Invoke(this, path);
        }
        if (_uiContext is { } context) context.Post(_ => Raise(), null);
        else if (IsHandleCreated) BeginInvoke(Raise);
    }

    private void ShutdownTree()
    {
        if (Interlocked.Exchange(ref _thread, null) is not { } thread) return;
        try
        {
            // Detach and release on the tree's own STA before the parent HWND
            // is destroyed, then let that thread destroy its window and exit.
            thread.Invoke(() => _ = thread.ShutdownAsync(ReleaseTree, detachFromParent: true));
        }
        catch (Exception ex) when (ex is System.Reflection.TargetInvocationException or InvalidOperationException)
        {
            AppLog.Debug(ex, nameof(SharedNavigationTree), "Could not release the navigation pane.");
        }
        finally { thread.FinishDetachedShutdown(); }
    }

    private void ReleaseTree()
    {
        if (_tree is not { } tree) return;
        _tree = null;
        try
        {
            if (_eventsCookie != 0) tree.TreeUnadvise(_eventsCookie);
        }
        catch (COMException ex) { AppLog.Debug(ex, nameof(SharedNavigationTree), "Could not unadvise the navigation tree."); }
        finally
        {
            _eventsCookie = 0;
            _events = null;
            _treeWindow = IntPtr.Zero;
            Marshal.ReleaseComObject(tree);
        }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetSpecialFolderLocation(IntPtr owner, int folder, out IntPtr pidl);

    [DllImport("shell32.dll")]
    private static extern int SHCreateItemFromIDList(IntPtr pidl, ref Guid riid, out IntPtr item);
}

// Callbacks run on the tree thread. Only clicks and Enter open a folder, so
// arrowing through the tree and programmatic selection never navigate.
[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
internal sealed class SharedNavigationTreeEvents(SharedNavigationTree owner) : INameSpaceTreeControlEvents
{
    private const int SOk = 0;
    private const int SFalse = 1;
    private const int ENotImpl = unchecked((int)0x80004001);

    public int OnItemClick(IntPtr item, uint hitTest, uint clickType)
    {
        if (SharedNavigationTree.ShouldInvokeOnClick(hitTest, clickType))
            owner.RaiseFolderInvoked(SharedNavigationTree.GetItemPath(item));
        return SFalse; // keep the tree's own selection behaviour
    }

    public int OnKeyboardInput(uint message, IntPtr wParam, IntPtr lParam)
    {
        const uint wmKeyDown = 0x0100;
        const int vkReturn = 0x0D;
        if (message == wmKeyDown && wParam.ToInt32() == vkReturn)
        {
            owner.RaiseFolderInvoked(owner.GetSelectedItemPath());
            return SOk;
        }
        return SFalse;
    }

    public int OnPropertyItemCommit(IntPtr item) => SFalse;
    public int OnItemStateChanging(IntPtr item, uint mask, uint state) => SOk;
    public int OnItemStateChanged(IntPtr item, uint mask, uint state) => SOk;
    public int OnSelectionChanged(IntPtr selection) => SOk;
    public int OnBeforeExpand(IntPtr item) => SOk;
    public int OnAfterExpand(IntPtr item) => SOk;
    public int OnBeginLabelEdit(IntPtr item) => SOk;
    public int OnEndLabelEdit(IntPtr item) => SOk;
    public int OnGetToolTip(IntPtr item, IntPtr tip, int tipLength) => ENotImpl;
    public int OnBeforeItemDelete(IntPtr item) => SOk;
    public int OnItemAdded(IntPtr item, int isRoot) => SOk;
    public int OnItemDeleted(IntPtr item, int isRoot) => SOk;
    public int OnBeforeContextMenu(IntPtr item, ref Guid riid, out IntPtr contextMenu)
    {
        contextMenu = IntPtr.Zero;
        return ENotImpl;
    }
    public int OnAfterContextMenu(IntPtr item, IntPtr menu, ref Guid riid, out IntPtr contextMenu)
    {
        contextMenu = IntPtr.Zero;
        return ENotImpl;
    }
    public int OnBeforeStateImageChange(IntPtr item) => SOk;
    public int OnGetDefaultIconIndex(IntPtr item, out int defaultIcon, out int openIcon)
    {
        defaultIcon = 0;
        openIcon = 0;
        return ENotImpl;
    }
}

// Implemented by managed code and handed to INameSpaceTreeControl.TreeAdvise,
// so it must not have ComImport. Method order matches shobjidl_core.h.
[ComVisible(true)]
[Guid("93D77985-B3D8-4484-8318-672CDDA002CE")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface INameSpaceTreeControlEvents
{
    [PreserveSig] int OnItemClick(IntPtr item, uint hitTest, uint clickType);
    [PreserveSig] int OnPropertyItemCommit(IntPtr item);
    [PreserveSig] int OnItemStateChanging(IntPtr item, uint mask, uint state);
    [PreserveSig] int OnItemStateChanged(IntPtr item, uint mask, uint state);
    [PreserveSig] int OnSelectionChanged(IntPtr selection);
    [PreserveSig] int OnKeyboardInput(uint message, IntPtr wParam, IntPtr lParam);
    [PreserveSig] int OnBeforeExpand(IntPtr item);
    [PreserveSig] int OnAfterExpand(IntPtr item);
    [PreserveSig] int OnBeginLabelEdit(IntPtr item);
    [PreserveSig] int OnEndLabelEdit(IntPtr item);
    [PreserveSig] int OnGetToolTip(IntPtr item, IntPtr tip, int tipLength);
    [PreserveSig] int OnBeforeItemDelete(IntPtr item);
    [PreserveSig] int OnItemAdded(IntPtr item, int isRoot);
    [PreserveSig] int OnItemDeleted(IntPtr item, int isRoot);
    [PreserveSig] int OnBeforeContextMenu(IntPtr item, ref Guid riid, out IntPtr contextMenu);
    [PreserveSig] int OnAfterContextMenu(IntPtr item, IntPtr menu, ref Guid riid, out IntPtr contextMenu);
    [PreserveSig] int OnBeforeStateImageChange(IntPtr item);
    [PreserveSig] int OnGetDefaultIconIndex(IntPtr item, out int defaultIcon, out int openIcon);
}
