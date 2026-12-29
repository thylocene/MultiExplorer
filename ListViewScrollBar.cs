using System.Runtime.InteropServices;
using System.ComponentModel;

namespace MultiExplorer;

/// <summary>
/// A buffered, Explorer-style face over a ListView's native scrollbars.
/// Hit testing passes through to the original scrollbars: Windows still owns
/// scrolling, capture, repeat buttons, thumb tracking and accessibility.
/// </summary>
internal sealed class ListViewScrollBar : NativeWindow, IDisposable
{
    private const int HtHScroll = 6;
    private const int HtVScroll = 7;
    private const int ObjIdHScroll = -6;
    private const int ObjIdVScroll = -5;

    private readonly ListView _list;
    private readonly ScrollBarSurface _verticalSurface = new(vertical: true);
    private readonly ScrollBarSurface _horizontalSurface = new(vertical: false);
    private readonly CornerSurface _cornerSurface = new();
    private ScrollBarInfo _verticalInfo;
    private ScrollBarInfo _horizontalInfo;
    private bool _verticalQueried;
    private bool _horizontalQueried;
    private bool _verticalPresent;
    private bool _horizontalPresent;
    private bool _hoveredVertical;
    private bool _hoveredHorizontal;
    private bool _trackingVertical;
    private bool _trackingHorizontal;
    private bool _updating;
    private bool _disposed;

    [Flags]
    private enum ScrollBars
    {
        None = 0,
        Vertical = 1,
        Horizontal = 2,
        Both = Vertical | Horizontal,
    }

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
        HideSurfaces();
        _verticalQueried = _horizontalQueried = false;
        _verticalPresent = _horizontalPresent = false;
        _hoveredVertical = _hoveredHorizontal = false;
        _trackingVertical = _trackingHorizontal = false;
        ReleaseHandle();
    }

    private void OnLayoutChanged(object? sender, EventArgs e) => Refresh();

    protected override void WndProc(ref Message message)
    {
        // The native scrollbars run their own tracking loop until mouse-up.
        // Keep the expanded face throughout that loop, even outside the gutter.
        if (message.Msg is 0x00A1 or 0x00A3 /* WM_NCLBUTTONDOWN/DBLCLK */)
        {
            int hit = message.WParam.ToInt32();
            if (hit is HtHScroll or HtVScroll)
            {
                bool vertical = hit == HtVScroll;
                if (vertical) _trackingVertical = true;
                else _trackingHorizontal = true;
                Refresh(ScrollBars.None);
                try { base.WndProc(ref message); }
                finally
                {
                    if (vertical) _trackingVertical = false;
                    else _trackingHorizontal = false;
                    if (!_disposed)
                    {
                        Point position = Control.MousePosition;
                        _hoveredVertical = IsUnderPointer(_verticalSurface, position);
                        _hoveredHorizontal = IsUnderPointer(_horizontalSurface, position);
                        Refresh(ScrollBars.None);
                    }
                }
                return;
            }
        }

        if (message.Msg == 0x00A0 /* WM_NCMOUSEMOVE */)
        {
            int hit = message.WParam.ToInt32();
            bool vertical = hit == HtVScroll;
            bool horizontal = hit == HtHScroll;
            if (vertical != _hoveredVertical || horizontal != _hoveredHorizontal)
            {
                _hoveredVertical = vertical;
                _hoveredHorizontal = horizontal;
                if (vertical || horizontal)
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
        }
        bool hoverLost = false;
        if (message.Msg is 0x0200 or 0x02A2 /* WM_MOUSEMOVE/WM_NCMOUSELEAVE */)
        {
            hoverLost = _hoveredVertical || _hoveredHorizontal;
            _hoveredVertical = _hoveredHorizontal = false;
        }

        base.WndProc(ref message);
        switch (message.Msg)
        {
            case 0x0005: // WM_SIZE
            case 0x0047: // WM_WINDOWPOSCHANGED, including BringToFront
            case 0x007D: // WM_STYLECHANGED
            case 0x0083: // WM_NCCALCSIZE (scrollbars appeared, vanished or moved)
            case 0x0085: // WM_NCPAINT
            case 0x02E3: // WM_DPICHANGED_AFTERPARENT
            case 0x031A: // WM_THEMECHANGED
                Refresh(ScrollBars.Both);
                break;

            case 0x0114: // WM_HSCROLL
            case 0x020E: // WM_MOUSEHWHEEL
                Refresh(ScrollBars.Horizontal);
                break;

            case 0x0115: // WM_VSCROLL
            case 0x020A: // WM_MOUSEWHEEL
                Refresh((Control.ModifierKeys & Keys.Shift) != 0
                    ? ScrollBars.Horizontal : ScrollBars.Vertical);
                break;

            case 0x1013: // LVM_ENSUREVISIBLE
            case 0x102F: // LVM_SETITEMCOUNT
                Refresh(ScrollBars.Vertical);
                break;

            case 0x1014: // LVM_SCROLL
                int horizontalDelta = unchecked((int)message.WParam.ToInt64());
                int verticalDelta = unchecked((int)message.LParam.ToInt64());
                Refresh((horizontalDelta != 0 ? ScrollBars.Horizontal : ScrollBars.None)
                    | (verticalDelta != 0 ? ScrollBars.Vertical : ScrollBars.None));
                break;

            case 0x0113: // WM_TIMER
            case 0x0118: // WM_SYSTIMER (native scrollbar tracking)
                // Only a bar that is being tracked can change on a timer.
                Refresh(_trackingVertical ? ScrollBars.Vertical
                    : _trackingHorizontal ? ScrollBars.Horizontal : ScrollBars.None);
                break;

            case 0x000F: // WM_PAINT
            case 0x00A0: // WM_NCMOUSEMOVE
            case 0x0215: // WM_CAPTURECHANGED
                Refresh(ScrollBars.None);
                break;

            case 0x0200: // WM_MOUSEMOVE
            case 0x02A2: // WM_NCMOUSELEAVE
                // Client-area mouse moves are continuous; each one used to run
                // GetScrollBarInfo plus a repaint. They only change the
                // scrollbar's appearance when they end a hover, so skip the
                // rest.
                if (hoverLost) Refresh(ScrollBars.None);
                break;
        }
    }

    private void Refresh() => Refresh(ScrollBars.Both);

    private void Refresh(ScrollBars bars)
    {
        if (_disposed || _updating) return;
        _updating = true;
        try
        {
            Control? parent = _list.Parent;
            if (Handle == IntPtr.Zero || parent is null || parent.IsDisposed
                || !_list.Visible || _list.View != View.Details || SystemInformation.HighContrast)
            {
                HideSurfaces();
                _verticalQueried = _horizontalQueried = false;
                return;
            }

            // Geometry is only re-read for the bars that may have changed;
            // cached information keeps hover and paint refreshes free of
            // GetScrollBarInfo calls. A first or invalidated query reads both.
            if (!_verticalQueried || !_horizontalQueried) bars = ScrollBars.Both;
            if ((bars & ScrollBars.Vertical) != 0)
            {
                _verticalPresent = QueryBar(ObjIdVScroll, out _verticalInfo);
                _verticalQueried = true;
            }
            if ((bars & ScrollBars.Horizontal) != 0)
            {
                _horizontalPresent = QueryBar(ObjIdHScroll, out _horizontalInfo);
                _horizontalQueried = true;
            }

            ApplySurfaces(parent);
        }
        finally { _updating = false; }
    }

    private void ApplySurfaces(Control parent)
    {
        Rectangle? vertical = _verticalPresent
            ? ToParentBounds(parent, _verticalInfo.Bounds) : null;
        Rectangle? horizontal = _horizontalPresent
            ? ToParentBounds(parent, _horizontalInfo.Bounds) : null;

        if (vertical is { } verticalBounds)
            ShowSurface(_verticalSurface, parent, verticalBounds, new ScrollBarAppearance(
                _verticalInfo.LineButton, _verticalInfo.ThumbTop, _verticalInfo.ThumbBottom,
                _hoveredVertical || _trackingVertical, ThemeManager.IsDark,
                _list.DeviceDpi));
        else
        {
            _verticalSurface.Visible = false;
            _hoveredVertical = false;
        }

        if (horizontal is { } horizontalBounds)
            ShowSurface(_horizontalSurface, parent, horizontalBounds, new ScrollBarAppearance(
                _horizontalInfo.LineButton, _horizontalInfo.ThumbTop, _horizontalInfo.ThumbBottom,
                _hoveredHorizontal || _trackingHorizontal, ThemeManager.IsDark,
                _list.DeviceDpi));
        else
        {
            _horizontalSurface.Visible = false;
            _hoveredHorizontal = false;
        }

        ShowCorner(parent, vertical, horizontal);
    }

    private bool QueryBar(int objectId, out ScrollBarInfo info)
    {
        info = new ScrollBarInfo { Size = (uint)Marshal.SizeOf<ScrollBarInfo>() };
        return GetScrollBarInfo(Handle, objectId, ref info)
            && (info.State & (0x8000u | 0x1u)) == 0 /* invisible/unavailable */
            && info.Bounds.Right > info.Bounds.Left && info.Bounds.Bottom > info.Bounds.Top;
    }

    private static Rectangle ToParentBounds(Control parent, NativeMethods.RECT bounds)
    {
        Point origin = parent.PointToClient(new Point(bounds.Left, bounds.Top));
        return new Rectangle(origin, new Size(bounds.Right - bounds.Left,
            bounds.Bottom - bounds.Top));
    }

    private void ShowSurface(ScrollBarSurface surface, Control parent, Rectangle bounds,
        ScrollBarAppearance appearance)
    {
        // A sibling covers the nonclient gutter. WS_CLIPSIBLINGS keeps the
        // native scrollbar's painting underneath it, so there is never a
        // native/custom alternation on screen when file rows repaint.
        if (surface.Parent != parent) surface.Parent = parent;
        surface.Bounds = bounds;
        surface.SetAppearance(appearance);
        if (parent.Controls.GetChildIndex(surface) > parent.Controls.GetChildIndex(_list))
            surface.BringToFront();
        surface.Visible = true;
    }

    private void ShowCorner(Control parent, Rectangle? vertical, Rectangle? horizontal)
    {
        if (vertical is { } v && horizontal is { } h
            && v.Right > h.Right && h.Bottom > v.Bottom)
        {
            var bounds = Rectangle.FromLTRB(h.Right, v.Bottom, v.Right, h.Bottom);
            if (bounds.Width > 0 && bounds.Height > 0)
            {
                if (_cornerSurface.Parent != parent) _cornerSurface.Parent = parent;
                _cornerSurface.Bounds = bounds;
                _cornerSurface.Dark = ThemeManager.IsDark;
                if (parent.Controls.GetChildIndex(_cornerSurface) > parent.Controls.GetChildIndex(_list))
                    _cornerSurface.BringToFront();
                _cornerSurface.Visible = true;
                return;
            }
        }
        _cornerSurface.Visible = false;
    }

    private void HideSurfaces()
    {
        _verticalSurface.Visible = false;
        _horizontalSurface.Visible = false;
        _cornerSurface.Visible = false;
        _hoveredVertical = _hoveredHorizontal = false;
    }


    private static bool IsUnderPointer(Control surface, Point position) =>
        surface.Visible
        && surface.RectangleToScreen(surface.ClientRectangle).Contains(position);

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
        _verticalSurface.Dispose();
        _horizontalSurface.Dispose();
        _cornerSurface.Dispose();
    }

    private readonly record struct ScrollBarAppearance(
        int ButtonSize, int ThumbTop, int ThumbBottom, bool Expanded, bool Dark, int Dpi);

    private sealed class ScrollBarSurface : Control
    {
        private readonly bool _vertical;
        private ScrollBarAppearance _appearance;

        internal ScrollBarSurface(bool vertical)
        {
            _vertical = vertical;
            Name = "listViewScrollBarTheme";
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
            ExplorerScrollBarDrawing.Draw(e.Graphics, ClientSize, _vertical,
                _appearance.ButtonSize, _appearance.ThumbTop, _appearance.ThumbBottom,
                _appearance.Expanded, _appearance.Dark, enabled: true, _appearance.Dpi);
            base.OnPaint(e);
        }
    }

    private sealed class CornerSurface : Control
    {
        private bool _dark;

        internal CornerSurface()
        {
            Name = "listViewScrollCornerTheme";
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            Visible = false;
        }

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        internal bool Dark
        {
            get => _dark;
            set
            {
                if (_dark == value) return;
                _dark = value;
                Invalidate();
            }
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x0084 /* WM_NCHITTEST */)
            {
                message.Result = (IntPtr)(-1);
                return;
            }
            base.WndProc(ref message);
        }

        protected override AccessibleObject CreateAccessibilityInstance() =>
            new SurfaceAccessibleObject(this);

        private sealed class SurfaceAccessibleObject(Control owner) : ControlAccessibleObject(owner)
        {
            public override AccessibleStates State => AccessibleStates.Invisible;
            public override AccessibleRole Role => AccessibleRole.None;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(ThemeManager.ScrollBarTrack);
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
