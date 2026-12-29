using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;

namespace MultiExplorer;

/// <summary>
/// Gives the Shell file view's standalone ScrollBar controls (DirectUIHWND ›
/// CtrlNotifySink › ScrollBar) the same face as the other file lists. The
/// native control keeps input, thumb tracking, ranges and accessibility.
/// </summary>
internal sealed class NativeShellViewScrollBar : NativeWindow, IDisposable
{
    private const int SbsVert = 0x0001;
    private const long WsClipSiblings = 0x04000000;
    private static readonly ConcurrentDictionary<IntPtr, NativeShellViewScrollBar> Windows = new();
    private readonly IntPtr _scrollBar;
    private readonly bool _vertical;
    private readonly ScrollSurface _surface = new();
    private bool _tracking;
    private bool _hovered;
    private bool _updating;
    private bool _disposed;

    private NativeShellViewScrollBar(IntPtr scrollBar)
    {
        _scrollBar = scrollBar;
        _vertical = (GetWindowLongPtr(scrollBar, -16 /* GWL_STYLE */).ToInt64() & SbsVert) != 0;
        AssignHandle(scrollBar);
        // DirectUI creates the control without WS_CLIPSIBLINGS, so its own
        // painting would draw straight over the face above it.
        long style = GetWindowLongPtr(scrollBar, -16).ToInt64();
        if ((style & WsClipSiblings) == 0)
            SetWindowLongPtr(scrollBar, -16, (IntPtr)(style | WsClipSiblings));
    }

    /// <summary>Attaches to every ScrollBar control below a Shell file view.</summary>
    internal static void AttachAll(IntPtr fileView)
    {
        if (fileView == IntPtr.Zero) return;
        // Like ApplyNativeWindowCore, only the owning Shell STA may subclass
        // its windows. Its own navigation and theme passes will attach them.
        if (NativeMethods.GetWindowThreadProcessId(fileView, out _) != NativeMethods.GetCurrentThreadId())
            return;
        NativeMethods.EnumChildWindows(fileView, static (window, _) =>
        {
            var name = new StringBuilder(32);
            NativeMethods.GetClassName(window, name, name.Capacity);
            if (name.ToString().Equals("ScrollBar", StringComparison.OrdinalIgnoreCase)
                && !Windows.ContainsKey(window))
                // Each attached instance refreshes itself from its own messages.
                Windows.GetOrAdd(window, static handle => new NativeShellViewScrollBar(handle)).Refresh();
            return true;
        }, IntPtr.Zero);
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x0082 /* WM_NCDESTROY */)
        {
            try { base.WndProc(ref message); }
            finally { Dispose(); }
            return;
        }
        if (message.Msg is 0x0201 or 0x0203 /* WM_LBUTTONDOWN/DBLCLK */)
        {
            // Windows tracks thumb drags and repeat buttons in a nested loop.
            _tracking = true;
            Refresh();
            try { base.WndProc(ref message); }
            finally
            {
                _tracking = false;
                if (!_disposed)
                {
                    _hovered = IsPointerOver();
                    Refresh();
                }
            }
            return;
        }
        bool hoverChanged = false;
        if (message.Msg == 0x0200 /* WM_MOUSEMOVE */ && !_hovered)
        {
            _hovered = hoverChanged = true;
            var tracking = new TrackMouseEventData
            {
                Size = (uint)Marshal.SizeOf<TrackMouseEventData>(),
                Flags = 0x00000002, // TME_LEAVE
                Window = _scrollBar,
            };
            TrackMouseEvent(ref tracking);
        }
        else if (message.Msg == 0x02A3 /* WM_MOUSELEAVE */)
        {
            hoverChanged = _hovered;
            _hovered = false;
        }
        base.WndProc(ref message);
        // Paint/layout/visibility, native range and position changes, timers
        // used by repeat buttons, DPI and theme changes.
        if (hoverChanged || message.Msg is 0x0005 or 0x000F or 0x0018 or 0x0047 or 0x007D
            or 0x00E0 or 0x00E2 or 0x00E6 or 0x00E9 or 0x0113 or 0x0118 or 0x02E3 or 0x031A)
            Refresh();
    }

    private bool IsPointerOver() =>
        GetWindowRect(_scrollBar, out var bounds)
        && Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom)
            .Contains(Control.MousePosition);

    private void Refresh()
    {
        if (_disposed || _updating) return;
        _updating = true;
        try
        {
            var info = new ScrollBarInfo { Size = (uint)Marshal.SizeOf<ScrollBarInfo>() };
            IntPtr parent = NativeMethods.GetParent(_scrollBar);
            if (!ThemeManager.IsDark || SystemInformation.HighContrast
                || parent == IntPtr.Zero || !NativeMethods.IsWindowVisible(_scrollBar)
                || !GetScrollBarInfo(_scrollBar, -4 /* OBJID_CLIENT */, ref info)
                || (info.State & 0x8000u) != 0
                || !GetWindowRect(_scrollBar, out var screen)
                || screen.Right <= screen.Left || screen.Bottom <= screen.Top)
            {
                _surface.Visible = false;
                _hovered = false;
                return;
            }
            var origin = new NativeMethods.POINT(screen.Left, screen.Top);
            if (!NativeMethods.ScreenToClient(parent, ref origin)) return;
            _surface.Place(parent, new Rectangle(origin.x, origin.y,
                screen.Right - screen.Left, screen.Bottom - screen.Top));
            _surface.SetAppearance(new Appearance(_vertical, info.LineButton,
                info.ThumbTop, info.ThumbBottom, (info.State & 1u) == 0,
                _hovered || _tracking, (int)GetDpiForWindow(_scrollBar)));
            _surface.Visible = true;
            _surface.Update();
        }
        finally { _updating = false; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Windows.TryRemove(_scrollBar, out _);
        ReleaseHandle();
        _surface.Dispose();
    }

    private readonly record struct Appearance(bool Vertical, int ButtonSize,
        int ThumbStart, int ThumbEnd, bool Enabled, bool Expanded, int Dpi);

    private sealed class ScrollSurface : Control
    {
        private IntPtr _nativeParent;
        private Appearance _appearance;

        internal ScrollSurface()
        {
            Name = "fileViewScrollBarTheme";
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            Visible = false;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams parameters = base.CreateParams;
                parameters.Parent = _nativeParent;
                parameters.ExStyle |= 0x00000004; // WS_EX_NOPARENTNOTIFY: DirectUI owns its child layout.
                return parameters;
            }
        }

        internal void Place(IntPtr parent, Rectangle bounds)
        {
            _nativeParent = parent;
            IntPtr window = Handle;
            if (NativeMethods.GetParent(window) != parent)
                NativeMethods.SetParent(window, parent);
            Bounds = bounds;
            // Cover the native control without taking input from it.
            SetWindowPos(window, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
        }

        internal void SetAppearance(Appearance appearance)
        {
            if (_appearance == appearance) return;
            _appearance = appearance;
            Invalidate();
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x0084 /* WM_NCHITTEST */)
            {
                message.Result = (IntPtr)(-1); // HTTRANSPARENT: retain native scrollbar input.
                return;
            }
            base.WndProc(ref message);
        }

        protected override AccessibleObject CreateAccessibilityInstance() => new SurfaceAccessibility(this);

        private sealed class SurfaceAccessibility(Control owner) : ControlAccessibleObject(owner)
        {
            public override AccessibleStates State => AccessibleStates.Invisible;
            public override AccessibleRole Role => AccessibleRole.None;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            ExplorerScrollBarDrawing.Draw(e.Graphics, ClientSize, _appearance.Vertical,
                _appearance.ButtonSize, _appearance.ThumbStart, _appearance.ThumbEnd,
                _appearance.Expanded, dark: true, _appearance.Enabled, _appearance.Dpi);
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
    private static extern bool GetWindowRect(IntPtr window, out NativeMethods.RECT rect);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TrackMouseEvent(ref TrackMouseEventData tracking);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
