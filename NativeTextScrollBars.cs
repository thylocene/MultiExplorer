using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace MultiExplorer;

/// <summary>The application's scrollbar face over native edit, list and scrollable-panel gutters.</summary>
internal sealed class NativeTextScrollBars : NativeWindow, IDisposable
{
    private static readonly ConcurrentDictionary<IntPtr, NativeTextScrollBars> Windows = new();
    private readonly IntPtr _window;
    private readonly ScrollSurface _vertical = new(true);
    private readonly ScrollSurface _horizontal = new(false);
    private readonly ScrollSurface _corner = new(null);
    private int _hovered;
    private int _tracking;
    private bool _updating;
    private bool _disposed;

    private NativeTextScrollBars(IntPtr window)
    {
        _window = window;
        AssignHandle(window);
    }

    internal static void Attach(IntPtr window)
    {
        if (NativeMethods.GetWindowThreadProcessId(window, out _) != NativeMethods.GetCurrentThreadId())
            throw new InvalidOperationException("Native scrollbars must be themed on their owning thread.");
        Windows.GetOrAdd(window, static value => new(value)).Refresh();
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x0082 /* WM_NCDESTROY */)
        {
            try { base.WndProc(ref message); }
            finally { Dispose(); }
            return;
        }
        int hit = unchecked((int)message.WParam.ToInt64());
        if (message.Msg is 0x00A1 or 0x00A3 && hit is 6 or 7)
        {
            _tracking = hit;
            Refresh();
            try { base.WndProc(ref message); }
            finally { _tracking = 0; Refresh(); }
            return;
        }
        bool hoverChanged = false;
        if (message.Msg == 0x00A0 /* WM_NCMOUSEMOVE */)
        {
            int hovered = hit is 6 or 7 ? hit : 0;
            hoverChanged = hovered != _hovered;
            _hovered = hovered;
            if (hoverChanged && hovered != 0)
            {
                var tracking = new TrackMouseEventData
                {
                    Size = (uint)Marshal.SizeOf<TrackMouseEventData>(),
                    Flags = 0x00000002 | 0x00000010, Window = _window,
                };
                TrackMouseEvent(ref tracking);
            }
        }
        else if (message.Msg is 0x0200 or 0x02A2)
        {
            hoverChanged = _hovered != 0;
            _hovered = 0;
        }
        base.WndProc(ref message);
        if (message.Msg is 0x0085 or 0x0317)
            PaintFrame(message.Msg == 0x0317 ? message.WParam : IntPtr.Zero);
        if (hoverChanged || message.Msg is 0x0005 or 0x000C or 0x000F or 0x0018 or 0x0047 or 0x007D
            or 0x0083 or 0x0085 or 0x00B6 or 0x00B7 or 0x00C2 or 0x0113 or 0x0114 or 0x0115
            or 0x0118 or 0x020A or 0x020E or 0x02E3 or 0x031A)
            Refresh();
    }

    private void PaintFrame(IntPtr target)
    {
        if (_disposed || !ThemeManager.IsDark || SystemInformation.HighContrast) return;
        long style = GetWindowLongPtr(_window, -16).ToInt64();
        long extended = GetWindowLongPtr(_window, -20).ToInt64();
        int thickness = (extended & 0x200) != 0 ? SystemInformation.Border3DSize.Width
            : (style & 0x00800000) != 0 ? SystemInformation.BorderSize.Width : 0;
        if (thickness <= 0 || !NativeMethods.GetWindowRect(_window, out NativeMethods.RECT bounds)) return;
        IntPtr dc = target != IntPtr.Zero ? target : GetWindowDC(_window);
        if (dc == IntPtr.Zero) return;
        try
        {
            using Graphics graphics = Graphics.FromHdc(dc);
            bool focused = Control.FromHandle(_window)?.Focused == true;
            using var pen = new Pen(focused ? ThemeManager.AccentText : ThemeManager.Border);
            for (int inset = 0; inset < thickness; inset++)
                graphics.DrawRectangle(pen, inset, inset, Math.Max(0, bounds.Right - bounds.Left - inset * 2 - 1),
                    Math.Max(0, bounds.Bottom - bounds.Top - inset * 2 - 1));
        }
        finally { if (target == IntPtr.Zero) ReleaseDC(_window, dc); }
    }

    private void Refresh()
    {
        if (_disposed || _updating) return;
        _updating = true;
        try
        {
            IntPtr parent = NativeMethods.GetParent(_window);
            if (!ThemeManager.IsDark || SystemInformation.HighContrast || parent == IntPtr.Zero
                || !NativeMethods.IsWindowVisible(_window))
            {
                Hide();
                return;
            }
            Rectangle? vertical = Place(_vertical, parent, -5, 7);
            Rectangle? horizontal = Place(_horizontal, parent, -6, 6);
            if (vertical is { } v && horizontal is { } h)
            {
                _corner.Place(parent, new(v.Left, h.Top, v.Width, h.Height));
                _corner.SetAppearance(default);
                _corner.Visible = true;
                _corner.Update();
            }
            else _corner.Visible = false;
        }
        finally { _updating = false; }
    }

    private Rectangle? Place(ScrollSurface surface, IntPtr parent, int objectId, int hit)
    {
        var info = new ScrollBarInfo { Size = (uint)Marshal.SizeOf<ScrollBarInfo>() };
        if (!GetScrollBarInfo(_window, objectId, ref info) || (info.State & 0x8000u) != 0
            || info.Bounds.Right <= info.Bounds.Left || info.Bounds.Bottom <= info.Bounds.Top)
        {
            surface.Visible = false;
            return null;
        }
        var origin = new NativeMethods.POINT(info.Bounds.Left, info.Bounds.Top);
        if (!NativeMethods.ScreenToClient(parent, ref origin)) return null;
        var bounds = new Rectangle(origin.x, origin.y, info.Bounds.Right - info.Bounds.Left,
            info.Bounds.Bottom - info.Bounds.Top);
        surface.Place(parent, bounds);
        surface.SetAppearance(new(info.LineButton, info.ThumbTop, info.ThumbBottom,
            _tracking == hit || _hovered == hit, (info.State & 1u) == 0, (int)GetDpiForWindow(_window)));
        surface.Visible = true;
        surface.Update();
        return bounds;
    }

    private void Hide()
    {
        _vertical.Visible = _horizontal.Visible = _corner.Visible = false;
        _hovered = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Windows.TryRemove(_window, out _);
        ReleaseHandle();
        _vertical.Dispose();
        _horizontal.Dispose();
        _corner.Dispose();
    }

    private readonly record struct Appearance(int ButtonSize, int ThumbTop, int ThumbBottom, bool Expanded, bool Enabled, int Dpi);

    private sealed class ScrollSurface : Control
    {
        private readonly bool? _vertical;
        private IntPtr _nativeParent;
        private Appearance _appearance;

        internal ScrollSurface(bool? vertical)
        {
            _vertical = vertical;
            Name = vertical switch { true => "textVerticalScrollTheme", false => "textHorizontalScrollTheme", _ => "textScrollCornerTheme" };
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
                parameters.ExStyle |= 0x00000004; // Native sibling; keep layout panels unaware of the overlay.
                return parameters;
            }
        }

        internal void Place(IntPtr parent, Rectangle bounds)
        {
            _nativeParent = parent;
            IntPtr window = Handle;
            if (NativeMethods.GetParent(window) != parent) NativeMethods.SetParent(window, parent);
            Bounds = bounds;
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
            if (message.Msg == 0x0084)
            {
                message.Result = (IntPtr)(-1); // Native scrollbar retains hit testing, dragging and accessibility.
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
            if (_vertical is { } vertical)
                ExplorerScrollBarDrawing.Draw(e.Graphics, ClientSize, vertical, _appearance.ButtonSize,
                    _appearance.ThumbTop, _appearance.ThumbBottom, _appearance.Expanded,
                    dark: true, _appearance.Enabled, _appearance.Dpi);
            else e.Graphics.Clear(ThemeManager.Surface);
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
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32.dll")]
    private static extern IntPtr GetWindowDC(IntPtr window);
    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr window, IntPtr dc);

    // Kept self-contained so the same theme can be linked into the operation host.
    private static class NativeMethods
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct RECT { internal int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        internal struct POINT(int x, int y) { internal int x = x; internal int y = y; }
        [DllImport("user32.dll")]
        internal static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
        [DllImport("kernel32.dll")]
        internal static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")]
        internal static extern IntPtr GetParent(IntPtr window);
        [DllImport("user32.dll")]
        internal static extern IntPtr SetParent(IntPtr window, IntPtr parent);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool ScreenToClient(IntPtr window, ref POINT point);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetWindowRect(IntPtr window, out RECT bounds);
    }
}
