using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace MultiExplorer;

/// <summary>Gives native navigation trees the same scrollbar face as the file lists.</summary>
internal sealed class NativeTreeScrollBar : NativeWindow, IDisposable
{
    private static readonly ConcurrentDictionary<IntPtr, NativeTreeScrollBar> Windows = new();
    private readonly IntPtr _tree;
    private readonly ScrollSurface _surface = new();
    private bool _tracking;
    private bool _hovered;
    private bool _updating;
    private bool _disposed;

    private NativeTreeScrollBar(IntPtr tree)
    {
        _tree = tree;
        AssignHandle(tree);
    }

    internal static void Attach(IntPtr tree)
    {
        if (NativeMethods.GetWindowThreadProcessId(tree, out _) != NativeMethods.GetCurrentThreadId())
            throw new InvalidOperationException("Navigation scrollbars must be themed on their owning thread.");
        Windows.GetOrAdd(tree, static window => new NativeTreeScrollBar(window)).Refresh();
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x0082 /* WM_NCDESTROY */)
        {
            try { base.WndProc(ref message); }
            finally { Dispose(); }
            return;
        }
        if (message.Msg is 0x00A1 or 0x00A3 /* WM_NCLBUTTONDOWN/DBLCLK */
            && message.WParam == (IntPtr)7 /* HTVSCROLL */)
        {
            _tracking = true;
            Refresh();
            try { base.WndProc(ref message); }
            finally { _tracking = false; Refresh(); }
            return;
        }
        bool hoverChanged = false;
        if (message.Msg == 0x00A0 /* WM_NCMOUSEMOVE */)
        {
            bool hovered = message.WParam == (IntPtr)7;
            hoverChanged = hovered != _hovered;
            _hovered = hovered;
            if (hoverChanged && hovered)
            {
                var tracking = new TrackMouseEventData
                {
                    Size = (uint)Marshal.SizeOf<TrackMouseEventData>(),
                    Flags = 0x00000002 | 0x00000010, // TME_LEAVE | TME_NONCLIENT
                    Window = _tree,
                };
                TrackMouseEvent(ref tracking);
            }
        }
        else if (message.Msg is 0x0200 or 0x02A2 /* WM_MOUSEMOVE/WM_NCMOUSELEAVE */)
        {
            hoverChanged = _hovered;
            _hovered = false;
        }
        base.WndProc(ref message);
        if (hoverChanged || message.Msg is 0x0005 or 0x000F or 0x0018 or 0x0047 or 0x007D
            or 0x0085 or 0x0113 or 0x0115 or 0x0118 or 0x020A or 0x02E3 or 0x031A)
            Refresh();
    }

    private void Refresh()
    {
        if (_disposed || _updating) return;
        _updating = true;
        try
        {
            var info = new ScrollBarInfo { Size = (uint)Marshal.SizeOf<ScrollBarInfo>() };
            IntPtr parent = NativeMethods.GetParent(_tree);
            if (!ThemeManager.IsDark || SystemInformation.HighContrast
                || parent == IntPtr.Zero || !NativeMethods.IsWindowVisible(_tree)
                || !GetScrollBarInfo(_tree, -5 /* OBJID_VSCROLL */, ref info)
                || (info.State & (0x8000u | 1u)) != 0
                || info.Bounds.Right <= info.Bounds.Left || info.Bounds.Bottom <= info.Bounds.Top)
            {
                _surface.Visible = false;
                _hovered = false;
                return;
            }
            var origin = new NativeMethods.POINT(info.Bounds.Left, info.Bounds.Top);
            if (!NativeMethods.ScreenToClient(parent, ref origin)) return;
            _surface.Place(parent, new Rectangle(origin.x, origin.y,
                info.Bounds.Right - info.Bounds.Left, info.Bounds.Bottom - info.Bounds.Top));
            _surface.SetAppearance(new Appearance(info.LineButton, info.ThumbTop, info.ThumbBottom,
                _hovered || _tracking, (int)GetDpiForWindow(_tree)));
            _surface.Visible = true;
            _surface.Update();
        }
        finally { _updating = false; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Windows.TryRemove(_tree, out _);
        ReleaseHandle();
        _surface.Dispose();
    }

    private readonly record struct Appearance(int ButtonSize, int ThumbTop, int ThumbBottom, bool Expanded, int Dpi);

    private sealed class ScrollSurface : Control
    {
        private IntPtr _nativeParent;
        private Appearance _appearance;

        internal ScrollSurface()
        {
            Name = "navigationScrollBarTheme";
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
                parameters.ExStyle |= 0x00000004; // WS_EX_NOPARENTNOTIFY: native parent owns its child layout.
                return parameters;
            }
        }

        internal void Place(IntPtr parent, Rectangle bounds)
        {
            _nativeParent = parent;
            IntPtr window = Handle;
            // WinForms can park an otherwise parentless Control while creating
            // its handle. Bind the realized HWND to the native tree's parent.
            if (NativeMethods.GetParent(window) != parent)
                NativeMethods.SetParent(window, parent);
            Bounds = bounds;
            // A sibling covers the native nonclient gutter. Hit testing still
            // reaches the original scrollbar, including native thumb tracking.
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
                message.Result = (IntPtr)(-1); // HTTRANSPARENT: retain native tree input.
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
            ExplorerScrollBarDrawing.Draw(e.Graphics, ClientSize, vertical: true,
                _appearance.ButtonSize, _appearance.ThumbTop, _appearance.ThumbBottom,
                _appearance.Expanded, dark: true, enabled: true, _appearance.Dpi);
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
    private static extern uint GetDpiForWindow(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TrackMouseEvent(ref TrackMouseEventData tracking);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
