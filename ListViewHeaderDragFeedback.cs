using System.Runtime.InteropServices;

namespace MultiExplorer;

/// <summary>Moves metadata headers live while preserving native clicks and resizing.</summary>
internal sealed class ListViewHeaderDragFeedback : IDisposable, IMessageFilter
{
    private const int WmMouseMove = 0x0200;
    private const int WmLeftButtonDown = 0x0201;
    private const int WmLeftButtonUp = 0x0202;
    private const int WmLeftButtonDoubleClick = 0x0203;
    private const int WmCancelMode = 0x001F;
    private const int WmCaptureChanged = 0x0215;
    private const int WmKeyDown = 0x0100;
    private readonly ListView _list;
    private readonly HeaderWindow _header;
    private readonly Func<int, bool?>? _sortAscending;
    private readonly Func<int, int>? _minimumColumnWidth;
    private ColumnHeaderDragWindow? _dragWindow;
    private Form? _form;
    private ColumnHeader? _candidate;
    private ColumnHeader? _draggedColumn;
    private ColumnHeader[]? _initialOrder;
    private Point _mouseDownScreen;
    private Point _grabOffset;
    private int _grabDpi;
    private bool _startingDrag;
    private bool _endingDrag;
    private bool _messageFilterInstalled;
    private bool _ownsCapture;
    private bool _disposed;
    private int _resizingColumnIndex = -1;
    private int _resizeStartScreenX;
    private int _resizeStartWidth;

    internal ListViewHeaderDragFeedback(ListView list, Func<int, bool?>? sortAscending = null,
        Func<int, int>? minimumColumnWidth = null)
    {
        ArgumentNullException.ThrowIfNull(list);
        _list = list;
        _sortAscending = sortAscending;
        _minimumColumnWidth = minimumColumnWidth;
        _header = new HeaderWindow(this);
        list.HandleCreated += OnHandleCreated;
        list.HandleDestroyed += OnHandleDestroyed;
        list.VisibleChanged += OnVisibleChanged;
        list.ParentChanged += OnParentChanged;
        if (list.IsHandleCreated) Attach();
    }

    internal event EventHandler? OrderCommitted;
    internal int DraggedColumnIndex => _draggedColumn?.Index ?? -1;
    internal bool IsDraggingColumn(int columnIndex) =>
        columnIndex >= 0 && columnIndex == DraggedColumnIndex;

    // Retained for synthetic/native notifications and accessibility callers.
    // All pointer reordering is owned here, so the native ghost must never start.
    internal void ObserveNotification(ref Message message)
    {
        if (_disposed || message.Msg != 0x004E /* WM_NOTIFY */
            || message.LParam == IntPtr.Zero || _header.Handle == IntPtr.Zero)
            return;
        var notification = Marshal.PtrToStructure<NotificationHeader>(message.LParam);
        if (notification.Window == _header.Handle && notification.Code == -310 /* HDN_BEGINDRAG */)
            message.Result = (IntPtr)1;
    }

    internal bool ProcessListMessage(ref Message message)
    {
        if (_disposed || _startingDrag || _endingDrag)
            return false;
        if (message.Msg == WmKeyDown && message.WParam == (IntPtr)Keys.Escape
            && (_draggedColumn is not null || _resizingColumnIndex >= 0))
        {
            CancelDrag();
            message.Result = IntPtr.Zero;
            return true;
        }
        if (message.Msg == WmCancelMode)
            CancelDrag();
        return false;
    }

    bool IMessageFilter.PreFilterMessage(ref Message message) => ProcessListMessage(ref message);

    private unsafe void RecordCandidate(Point headerPoint)
    {
        _candidate = null;
        if (_disposed || !_list.AllowColumnReorder || !_list.Visible)
            return;
        var hit = new HeaderHitTest { Point = new NativeMethods.POINT(headerPoint.X, headerPoint.Y) };
        int index = (int)NativeMethods.SendMessageI(_header.Handle, 0x1206 /* HDM_HITTEST */,
            IntPtr.Zero, (IntPtr)(&hit));
        const uint onHeader = 0x2;
        const uint onSpecialPart = 0x4 | 0x8 | 0x10 | 0x20 | 0x1000 | 0x2000 | 0x4000;
        if (index < 0 || index >= _list.Columns.Count
            || (hit.Flags & onHeader) == 0 || (hit.Flags & onSpecialPart) != 0
            || ListViewColumnOrder.IsPinned(_list.Columns[index]))
            return;
        _candidate = _list.Columns[index];
        _mouseDownScreen = HeaderPointToScreen(headerPoint);
    }

    private bool CrossedDragThreshold(Point screenPosition)
    {
        Size systemThreshold = SystemInformation.DragSize;
        int horizontal = Math.Max(Scale(4), (systemThreshold.Width + 1) / 2);
        int vertical = Math.Max(Scale(4), (systemThreshold.Height + 1) / 2);
        return Math.Abs(screenPosition.X - _mouseDownScreen.X) >= horizontal
            || Math.Abs(screenPosition.Y - _mouseDownScreen.Y) >= vertical;
    }

    private void StartDrag(Point screenPosition)
    {
        if (_candidate is not { } candidate || candidate.ListView != _list
            || _header.Handle == IntPtr.Zero || _disposed)
            return;
        Rectangle bounds = GetHeaderBounds(candidate.Index);
        if (bounds.IsEmpty || !NativeMethods.GetWindowRect(_header.Handle, out var headerScreen))
            return;

        // Cancel the native pressed/click tracking before taking ownership. This
        // synchronously releases capture and may reenter this window procedure.
        _startingDrag = true;
        try
        {
            NativeMethods.SendMessageI(_header.Handle, WmCancelMode, IntPtr.Zero, IntPtr.Zero);
            if (_disposed || !_list.Visible || _header.Handle == IntPtr.Zero
                || candidate.ListView != _list)
                return;
            _initialOrder = CurrentOrder();
            _draggedColumn = candidate;
            _candidate = null;
            _grabOffset = new Point(_mouseDownScreen.X - headerScreen.Left - bounds.Left,
                _mouseDownScreen.Y - headerScreen.Top - bounds.Top);
            _grabDpi = _list.DeviceDpi;
            SetCapture(_header.Handle);
            if (GetCapture() != _header.Handle)
            {
                FinishDrag(commit: false);
                return;
            }
            _ownsCapture = true;
            Application.AddMessageFilter(this);
            _messageFilterInstalled = true;
        }
        finally
        {
            _startingDrag = false;
        }
        UpdatePosition(screenPosition);
        InvalidateHeader();
    }

    internal void UpdatePosition(Point screenPosition)
    {
        if (_draggedColumn is not { } dragged)
            return;
        if (_disposed || !_list.Visible || !HasOriginalColumns()
            || _header.Handle == IntPtr.Zero
            || !NativeMethods.GetWindowRect(_header.Handle, out var headerScreen))
        {
            CancelDrag();
            return;
        }

        if (IsOverHeader(screenPosition))
        {
            int pointerX = screenPosition.X - headerScreen.Left;
            int deadband = Scale(4);
            // Recompute adjacent bounds after each move. Crossing the neighbor's
            // midpoint plus a small deadband prevents oscillation after it shifts.
            for (int moves = 0; moves < _list.Columns.Count; moves++)
            {
                ColumnHeader[] ordered = CurrentOrder();
                int position = dragged.DisplayIndex;
                if (position > 0 && !ListViewColumnOrder.IsPinned(ordered[position - 1]))
                {
                    Rectangle previous = GetHeaderBounds(ordered[position - 1].Index);
                    if (pointerX < previous.Left + previous.Width / 2 - deadband)
                    {
                        dragged.DisplayIndex = position - 1;
                        continue;
                    }
                }
                if (position + 1 < ordered.Length)
                {
                    Rectangle next = GetHeaderBounds(ordered[position + 1].Index);
                    if (pointerX > next.Left + next.Width / 2 + deadband)
                    {
                        dragged.DisplayIndex = position + 1;
                        continue;
                    }
                }
                break;
            }
        }

        Rectangle draggedBounds = GetHeaderBounds(dragged.Index);
        if (!draggedBounds.IsEmpty
            && Screen.FromPoint(screenPosition).Bounds.Contains(screenPosition))
        {
            int offsetX = (int)Math.Round(_grabOffset.X * _list.DeviceDpi / (double)_grabDpi);
            int offsetY = (int)Math.Round(_grabOffset.Y * _list.DeviceDpi / (double)_grabDpi);
            var floatingBounds = new Rectangle(screenPosition.X - offsetX,
                screenPosition.Y - offsetY, draggedBounds.Width, draggedBounds.Height);
            _dragWindow ??= new ColumnHeaderDragWindow();
            _dragWindow.ShowHeader(floatingBounds, dragged.Text, _list.Font,
                dragged.TextAlign, _sortAscending?.Invoke(dragged.Index), _list.DeviceDpi);
            // Showing a window pumps synchronous native messages. Cancellation
            // can run before ShowHeader returns, so do not leave an orphan copy.
            if (_draggedColumn is null)
                _dragWindow.Hide();
        }
        else
            _dragWindow?.Hide();
        InvalidateHeader();
    }

    private unsafe bool TryBeginDividerResize(Point headerPoint)
    {
        _resizingColumnIndex = -1;
        if (_disposed || _minimumColumnWidth is null || _header.Handle == IntPtr.Zero)
            return false;

        var hit = new HeaderHitTest { Point = new NativeMethods.POINT(headerPoint.X, headerPoint.Y) };
        int index = (int)NativeMethods.SendMessageI(_header.Handle, 0x1206 /* HDM_HITTEST */,
            IntPtr.Zero, (IntPtr)(&hit));
        const uint onDivider = 0x0004; // HHT_ONDIVIDER
        const uint onDividerOpen = 0x0008; // HHT_ONDIVOPEN
        if (index < 0 || index >= _list.Columns.Count || (hit.Flags & (onDivider | onDividerOpen)) == 0)
            return false;

        // Only take over when a minimum width is actually configured for this column.
        int minimum = _minimumColumnWidth(index);
        if (minimum <= 0)
            return false;

        _resizingColumnIndex = index;
        _resizeStartScreenX = HeaderPointToScreen(headerPoint).X;
        _resizeStartWidth = _list.Columns[index].Width;
        SetCapture(_header.Handle);
        _ownsCapture = GetCapture() == _header.Handle;
        return true;
    }

    private void UpdateDividerResize(Point screenPosition)
    {
        if (_resizingColumnIndex < 0 || _resizingColumnIndex >= _list.Columns.Count)
        {
            FinishDividerResize();
            return;
        }

        int delta = screenPosition.X - _resizeStartScreenX;
        int minimum = _minimumColumnWidth?.Invoke(_resizingColumnIndex) ?? 1;
        int newWidth = Math.Max(minimum, _resizeStartWidth + delta);
        if (_list.Columns[_resizingColumnIndex].Width != newWidth)
            _list.Columns[_resizingColumnIndex].Width = newWidth;
        Cursor.Current = Cursors.VSplit;
    }

    private void AutoResizeColumn(int columnIndex)
    {
        if (_disposed || columnIndex < 0 || columnIndex >= _list.Columns.Count)
            return;

        try
        {
            int minimum = _minimumColumnWidth?.Invoke(columnIndex) ?? 0;
            _list.AutoResizeColumn(columnIndex, ColumnHeaderAutoResizeStyle.HeaderSize);
            int headerWidth = _list.Columns[columnIndex].Width;
            _list.AutoResizeColumn(columnIndex, ColumnHeaderAutoResizeStyle.ColumnContent);
            int contentWidth = _list.Columns[columnIndex].Width;
            _list.Columns[columnIndex].Width = Math.Max(Math.Max(headerWidth, contentWidth), minimum);
        }
        catch
        {
            // Best effort: leave the restored width in place.
        }
    }

    private void FinishDividerResize(bool restoreOriginalWidth = false)
    {
        if (_resizingColumnIndex < 0 && !_ownsCapture)
            return;

        if (restoreOriginalWidth && _resizingColumnIndex >= 0 && _resizingColumnIndex < _list.Columns.Count)
            _list.Columns[_resizingColumnIndex].Width = _resizeStartWidth;

        _resizingColumnIndex = -1;
        bool releaseCapture = _ownsCapture;
        _ownsCapture = false;
        if (releaseCapture && _header.Handle != IntPtr.Zero && GetCapture() == _header.Handle)
            ReleaseCapture();
    }

    internal void CancelDrag()
    {
        if (_startingDrag || _endingDrag)
            return;
        _candidate = null;
        if (_resizingColumnIndex >= 0)
        {
            FinishDividerResize(restoreOriginalWidth: true);
            return;
        }
        if (_draggedColumn is null && !_ownsCapture && !_messageFilterInstalled)
            return;
        FinishDrag(commit: false);
    }

    private void FinishDrag(bool commit)
    {
        if (_endingDrag) return;
        _endingDrag = true;
        bool changed = false;
        try
        {
            bool sameLayout = HasOriginalColumns();
            if (_draggedColumn is not null && _initialOrder is { } original && sameLayout)
            {
                changed = !original.SequenceEqual(CurrentOrder());
                if (!commit && changed && _list.IsHandleCreated)
                {
                    for (int index = 0; index < original.Length; index++)
                        original[index].DisplayIndex = index;
                }
            }
            commit &= sameLayout;
            _candidate = null;
            _draggedColumn = null;
            _initialOrder = null;
            _dragWindow?.Hide();
            if (_messageFilterInstalled)
            {
                Application.RemoveMessageFilter(this);
                _messageFilterInstalled = false;
            }
            // Clearing state first makes our own WM_CAPTURECHANGED harmless.
            bool releaseCapture = _ownsCapture;
            _ownsCapture = false;
            if (releaseCapture && _header.Handle != IntPtr.Zero && GetCapture() == _header.Handle)
                ReleaseCapture();
            InvalidateHeader();
        }
        finally
        {
            _endingDrag = false;
        }
        if (commit && changed && !_disposed)
            OrderCommitted?.Invoke(this, EventArgs.Empty);
    }

    private bool HasOriginalColumns() => _initialOrder is { } columns
        && columns.Length == _list.Columns.Count
        && columns.All(column => column.ListView == _list);

    private ColumnHeader[] CurrentOrder() => _list.Columns.Cast<ColumnHeader>()
        .OrderBy(column => column.DisplayIndex).ToArray();

    private bool IsOverHeader(Point screenPosition)
    {
        if (_header.Handle == IntPtr.Zero
            || !NativeMethods.GetWindowRect(_header.Handle, out var headerScreen))
            return false;
        Rectangle viewport = _list.RectangleToScreen(_list.ClientRectangle);
        return screenPosition.Y >= headerScreen.Top && screenPosition.Y < headerScreen.Bottom
            && screenPosition.X >= viewport.Left && screenPosition.X < viewport.Right;
    }

    private unsafe Rectangle GetHeaderBounds(int index)
    {
        NativeMethods.RECT bounds = default;
        return NativeMethods.SendMessageI(_header.Handle, 0x1207 /* HDM_GETITEMRECT */,
            (IntPtr)index, (IntPtr)(&bounds)) != IntPtr.Zero
                ? Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom)
                : Rectangle.Empty;
    }

    private Point HeaderPointToScreen(Point point)
    {
        var native = new NativeMethods.POINT(point.X, point.Y);
        ClientToScreen(_header.Handle, ref native);
        return new Point(native.x, native.y);
    }

    private static Point MousePoint(IntPtr value)
    {
        long packed = value.ToInt64();
        return new Point(unchecked((short)packed), unchecked((short)(packed >> 16)));
    }

    private int Scale(int value) => Math.Max(1, (int)Math.Round(value * _list.DeviceDpi / 96f));

    private void InvalidateHeader()
    {
        if (_header.Handle != IntPtr.Zero)
            InvalidateRect(_header.Handle, IntPtr.Zero, false);
    }

    private void Attach()
    {
        AttachOwnerForm();
        IntPtr handle = NativeMethods.SendMessageI(_list.Handle,
            NativeMethods.LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero);
        if (_header.Handle == handle) return;
        CancelDrag();
        if (_header.Handle != IntPtr.Zero) _header.ReleaseHandle();
        if (handle != IntPtr.Zero) _header.AssignHandle(handle);
    }

    private void AttachOwnerForm()
    {
        Form? form = _list.FindForm();
        if (ReferenceEquals(form, _form)) return;
        if (_form is not null) _form.Deactivate -= OnFormDeactivated;
        _form = form;
        if (_form is not null) _form.Deactivate += OnFormDeactivated;
    }

    private void OnHandleCreated(object? sender, EventArgs e) => Attach();
    private void OnHandleDestroyed(object? sender, EventArgs e)
    {
        CancelDrag();
        if (_header.Handle != IntPtr.Zero) _header.ReleaseHandle();
    }
    private void OnVisibleChanged(object? sender, EventArgs e)
    {
        if (!_list.Visible) CancelDrag();
    }
    private void OnParentChanged(object? sender, EventArgs e)
    {
        CancelDrag();
        AttachOwnerForm();
    }
    private void OnFormDeactivated(object? sender, EventArgs e) => CancelDrag();

    public void Dispose()
    {
        if (_disposed) return;
        CancelDrag();
        _disposed = true;
        _list.HandleCreated -= OnHandleCreated;
        _list.HandleDestroyed -= OnHandleDestroyed;
        _list.VisibleChanged -= OnVisibleChanged;
        _list.ParentChanged -= OnParentChanged;
        if (_form is not null) _form.Deactivate -= OnFormDeactivated;
        if (_header.Handle != IntPtr.Zero) _header.ReleaseHandle();
        _dragWindow?.Dispose();
    }

    private sealed class HeaderWindow(ListViewHeaderDragFeedback owner) : NativeWindow
    {
        protected override void WndProc(ref Message message)
        {
            if (!owner._startingDrag && !owner._endingDrag)
            {
                if (message.Msg == WmLeftButtonDown)
                {
                    owner.CancelDrag();
                    if (owner.TryBeginDividerResize(MousePoint(message.LParam)))
                    {
                        message.Result = IntPtr.Zero;
                        return;
                    }
                    owner.RecordCandidate(MousePoint(message.LParam));
                }
                else if (message.Msg == WmLeftButtonDoubleClick)
                {
                    if (owner._resizingColumnIndex >= 0)
                    {
                        int column = owner._resizingColumnIndex;
                        owner.FinishDividerResize(restoreOriginalWidth: true);
                        owner.AutoResizeColumn(column);
                        message.Result = IntPtr.Zero;
                        return;
                    }
                    // Preserve native double-click auto-size on dividers.
                    owner.CancelDrag();
                    owner.RecordCandidate(MousePoint(message.LParam));
                }
                else if (message.Msg == WmMouseMove)
                {
                    bool leftDown = (message.WParam.ToInt64() & 0x1 /* MK_LBUTTON */) != 0;
                    Point screenPosition = owner.HeaderPointToScreen(MousePoint(message.LParam));
                    if (!leftDown)
                        owner.CancelDrag();
                    else if (owner._resizingColumnIndex >= 0)
                    {
                        owner.UpdateDividerResize(screenPosition);
                        message.Result = IntPtr.Zero;
                        return;
                    }
                    else if (owner._draggedColumn is not null)
                    {
                        owner.UpdatePosition(screenPosition);
                        message.Result = IntPtr.Zero;
                        return;
                    }
                    else if (owner._candidate is not null)
                    {
                        // Do not let native drag detection compete while waiting
                        // for our threshold, particularly at higher DPI. A native
                        // drag veto can release capture and erase this candidate.
                        if (owner.CrossedDragThreshold(screenPosition))
                            owner.StartDrag(screenPosition);
                        message.Result = IntPtr.Zero;
                        return;
                    }
                }
                else if (message.Msg == WmLeftButtonUp)
                {
                    owner._candidate = null;
                    if (owner._resizingColumnIndex >= 0)
                    {
                        owner.FinishDividerResize();
                        message.Result = IntPtr.Zero;
                        return;
                    }
                    if (owner._draggedColumn is not null)
                    {
                        Point screenPosition = owner.HeaderPointToScreen(MousePoint(message.LParam));
                        owner.UpdatePosition(screenPosition);
                        owner.FinishDrag(owner.IsOverHeader(screenPosition));
                        message.Result = IntPtr.Zero;
                        return;
                    }
                }
                else if (message.Msg is WmCancelMode or WmCaptureChanged or 0x0082 /* WM_NCDESTROY */)
                {
                    owner.CancelDrag();
                }
                else if (message.Msg == WmKeyDown && message.WParam == (IntPtr)Keys.Escape
                    && (owner._draggedColumn is not null || owner._resizingColumnIndex >= 0))
                {
                    owner.CancelDrag();
                    message.Result = IntPtr.Zero;
                    return;
                }
            }
            base.WndProc(ref message);
            if (message.Msg == WmLeftButtonDoubleClick && !owner._list.IsDisposed)
            {
                // Native auto-size can move columns and the scroll origin with
                // only a partial row repaint, leaving old focus-outline pixels.
                // Repaint once after the header has committed its final layout.
                owner._list.Invalidate(true);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NotificationHeader
    {
        internal IntPtr Window;
        internal UIntPtr Id;
        internal int Code;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HeaderHitTest
    {
        internal NativeMethods.POINT Point;
        internal uint Flags;
        internal int Item;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SetCapture(IntPtr window);
    [DllImport("user32.dll")]
    private static extern IntPtr GetCapture();
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReleaseCapture();
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(IntPtr window, ref NativeMethods.POINT point);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InvalidateRect(IntPtr window, IntPtr rectangle,
        [MarshalAs(UnmanagedType.Bool)] bool erase);
}
