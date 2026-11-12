using System.Runtime.InteropServices;

namespace MultiExplorer;

/// <summary>
/// A buffered, Explorer-style face over a ListView's native vertical scrollbar.
/// Hit testing passes through to the original scrollbar: Windows still owns
/// scrolling, capture, repeat buttons, thumb tracking and accessibility.
/// </summary>
internal sealed class ListViewScrollBar : NativeWindow, IDisposable
{
    private readonly ListView _list;
    private readonly ScrollBarSurface _surface = new();
    private bool _hovered;
    private bool _tracking;
    private bool _updating;
    private bool _disposed;

    internal ListViewScrollBar(ListView list)
    {
        ArgumentNullException.ThrowIfNull(list);
        _list = list;
        list.HandleCreated += OnHandleCreated;
        list.HandleDestroyed += OnHandleDestroyed;
        list.ParentChanged += OnLayoutChanged;
        list.VisibleChanged += OnLayoutChanged;
        list.LocationChanged += OnLayoutChanged;
        if (list.IsHandleCreated) OnHandleCreated(list, EventArgs.Empty);
    }

    private void OnHandleCreated(object? sender, EventArgs e)
    {
        AssignHandle(_list.Handle);
        Refresh();
    }

    private void OnHandleDestroyed(object? sender, EventArgs e)
    {
        _surface.Visible = false;
        _hovered = _tracking = false;
        ReleaseHandle();
    }

    private void OnLayoutChanged(object? sender, EventArgs e) => Refresh();

    protected override void WndProc(ref Message message)
    {
        // The native scrollbar runs its own tracking loop until mouse-up.
        // Keep the expanded face throughout that loop, even outside the gutter.
        if (message.Msg is 0x00A1 or 0x00A3 /* WM_NCLBUTTONDOWN/DBLCLK */
            && message.WParam == (IntPtr)7 /* HTVSCROLL */)
        {
            _tracking = true;
            Refresh();
            try { base.WndProc(ref message); }
            finally
            {
                _tracking = false;
                if (!_disposed)
                {
                    _hovered = _surface.RectangleToScreen(_surface.ClientRectangle)
                        .Contains(Control.MousePosition);
                    Refresh();
                }
            }
            return;
        }

        if (message.Msg == 0x00A0 /* WM_NCMOUSEMOVE */)
        {
            _hovered = message.WParam == (IntPtr)7;
            if (_hovered)
            {
                var tracking = new TrackMouseEventData
                {
                    Size = (uint)Marshal.SizeOf<TrackMouseEventData>(),
                    Flags = 0x00000002 | 0x00000010, // TME_LEAVE | TME_NONCLIENT
                    Window = Handle,
                };
                TrackMouseEvent(ref tracking);
            }
        }
        bool hoverLost = false;
        if (message.Msg is 0x0200 or 0x02A2 /* WM_MOUSEMOVE/WM_NCMOUSELEAVE */)
        {
            hoverLost = _hovered;
            _hovered = false;
        }

        base.WndProc(ref message);
        switch (message.Msg)
        {
            case 0x0005: // WM_SIZE
            case 0x000F: // WM_PAINT (also follows changes to the native range)
            case 0x0047: // WM_WINDOWPOSCHANGED, including BringToFront
            case 0x007D: // WM_STYLECHANGED
            case 0x0085: // WM_NCPAINT
            case 0x00A0: // WM_NCMOUSEMOVE
            case 0x0113: // WM_TIMER
            case 0x0114: // WM_HSCROLL
            case 0x0115: // WM_VSCROLL
            case 0x0118: // WM_SYSTIMER (native scrollbar tracking)
            case 0x020A: // WM_MOUSEWHEEL
            case 0x0215: // WM_CAPTURECHANGED
            case 0x02E3: // WM_DPICHANGED_AFTERPARENT
            case 0x031A: // WM_THEMECHANGED
                Refresh();
                break;

            case 0x0200: // WM_MOUSEMOVE
            case 0x02A2: // WM_NCMOUSELEAVE
                // Client-area mouse moves are continuous; each one used to run
                // GetScrollBarInfo plus a repaint. They only change the
                // scrollbar's appearance when they end a hover, so skip the
                // rest.
                if (hoverLost) Refresh();
                break;
        }
    }

    private void Refresh()
    {
        if (_disposed || _updating) return;
        _updating = true;
        try
        {
            Control? parent = _list.Parent;
            var info = new ScrollBarInfo { Size = (uint)Marshal.SizeOf<ScrollBarInfo>() };
            if (Handle == IntPtr.Zero || parent is null || parent.IsDisposed
                || !_list.Visible || _list.View != View.Details || SystemInformation.HighContrast
                || !GetScrollBarInfo(Handle, -5 /* OBJID_VSCROLL */, ref info)
                || (info.State & (0x8000u | 0x1u)) != 0 /* invisible/unavailable */
                || info.Bounds.Right <= info.Bounds.Left || info.Bounds.Bottom <= info.Bounds.Top)
            {
                _surface.Visible = false;
                _hovered = false;
                return;
            }

            // A sibling covers the nonclient gutter. WS_CLIPSIBLINGS keeps the
            // native scrollbar's painting underneath it, so there is never a
            // native/custom alternation on screen when file rows repaint.
            if (_surface.Parent != parent) _surface.Parent = parent;
            Point origin = parent.PointToClient(new Point(info.Bounds.Left, info.Bounds.Top));
            _surface.Bounds = new Rectangle(origin,
                new Size(info.Bounds.Right - info.Bounds.Left, info.Bounds.Bottom - info.Bounds.Top));
            _surface.SetAppearance(new ScrollBarAppearance(info.LineButton,
                info.ThumbTop, info.ThumbBottom, _hovered || _tracking,
                ThemeManager.IsDark, _list.DeviceDpi));
            if (parent.Controls.GetChildIndex(_surface) > parent.Controls.GetChildIndex(_list))
                _surface.BringToFront();
            _surface.Visible = true;
        }
        finally { _updating = false; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _list.HandleCreated -= OnHandleCreated;
        _list.HandleDestroyed -= OnHandleDestroyed;
        _list.ParentChanged -= OnLayoutChanged;
        _list.VisibleChanged -= OnLayoutChanged;
        _list.LocationChanged -= OnLayoutChanged;
        ReleaseHandle();
        _surface.Dispose();
    }

    private readonly record struct ScrollBarAppearance(
        int ButtonHeight, int ThumbTop, int ThumbBottom, bool Expanded, bool Dark, int Dpi);

    private sealed class ScrollBarSurface : Control
    {
        private ScrollBarAppearance _appearance;

        internal ScrollBarSurface()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            Visible = false;
        }

        internal void SetAppearance(ScrollBarAppearance appearance)
        {
            if (_appearance == appearance) return;
            _appearance = appearance;
            Invalidate();
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x0084 /* WM_NCHITTEST */)
            {
                // HTTRANSPARENT routes input to the same-thread native window
                // below us, including its nonclient scrollbar and context menu.
                message.Result = (IntPtr)(-1);
                return;
            }
            base.WndProc(ref message);
        }

        protected override AccessibleObject CreateAccessibilityInstance() =>
            new SurfaceAccessibleObject(this);

        private sealed class SurfaceAccessibleObject(Control owner) : ControlAccessibleObject(owner)
        {
            // The ListView exposes the real, actionable native scrollbar.
            public override AccessibleStates State => AccessibleStates.Invisible;
            public override AccessibleRole Role => AccessibleRole.None;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            ExplorerScrollBarDrawing.Draw(e.Graphics, ClientSize, vertical: true,
                _appearance.ButtonHeight, _appearance.ThumbTop, _appearance.ThumbBottom,
                _appearance.Expanded, _appearance.Dark, enabled: true, _appearance.Dpi);
            base.OnPaint(e);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ScrollBarInfo
    {
        internal uint Size;
        internal NativeMethods.RECT Bounds;
        internal int LineButton, ThumbTop, ThumbBottom, Reserved;
        internal uint State, TopArrowState, TopPageState, ThumbState, BottomPageState, BottomArrowState;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrackMouseEventData
    {
        internal uint Size, Flags;
        internal IntPtr Window;
        internal uint HoverTime;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetScrollBarInfo(IntPtr window, int objectId, ref ScrollBarInfo info);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TrackMouseEvent(ref TrackMouseEventData tracking);
}
