using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;

namespace MultiExplorer;

/// <summary>
/// Dark drawing over a grid's native scrollbar. The original control retains
/// its range, hit testing, thumb tracking, repeat buttons and accessibility.
/// </summary>
internal sealed class DarkGridScrollBar : NativeWindow, IDisposable
{
    private static readonly ConditionalWeakTable<ScrollBar, DarkGridScrollBar> Bindings = new();
    private readonly ScrollBar _scrollBar;
    private readonly ScrollSurface _surface = new();
    private bool _hovered;
    private bool _tracking;
    private bool _updating;
    private bool _disposed;
    private Control? _paintParent;

    internal static void Attach(ScrollBar scrollBar)
    {
        ArgumentNullException.ThrowIfNull(scrollBar);
        if (!Bindings.TryGetValue(scrollBar, out _)) _ = new DarkGridScrollBar(scrollBar);
    }

    internal DarkGridScrollBar(ScrollBar scrollBar)
    {
        ArgumentNullException.ThrowIfNull(scrollBar);
        _scrollBar = scrollBar;
        Bindings.Add(scrollBar, this);
        scrollBar.HandleCreated += OnHandleCreated;
        scrollBar.HandleDestroyed += OnHandleDestroyed;
        scrollBar.ParentChanged += OnParentChanged;
        scrollBar.Disposed += OnDisposed;
        scrollBar.VisibleChanged += OnChanged;
        scrollBar.LocationChanged += OnChanged;
        scrollBar.SizeChanged += OnChanged;
        scrollBar.ValueChanged += OnChanged;
        scrollBar.MouseEnter += OnMouseEnter;
        scrollBar.MouseLeave += OnMouseLeave;
        OnParentChanged(scrollBar, EventArgs.Empty);
        if (scrollBar.IsHandleCreated) OnHandleCreated(scrollBar, EventArgs.Empty);
    }

    private void OnParentChanged(object? sender, EventArgs e)
    {
        if (_paintParent is not null) _paintParent.Paint -= PaintCorner;
        _paintParent = _scrollBar is VScrollBar ? _scrollBar.Parent : null;
        if (_paintParent is not null) _paintParent.Paint += PaintCorner;
        Refresh();
    }

    private void PaintCorner(object? sender, PaintEventArgs e)
    {
        if (!ThemeManager.IsDark || SystemInformation.HighContrast || !_scrollBar.Visible
            || _paintParent?.Controls.OfType<HScrollBar>().FirstOrDefault(bar => bar.Visible) is not { } horizontal) return;
        using var brush = new SolidBrush(ThemeManager.Surface);
        e.Graphics.FillRectangle(brush, new Rectangle(_scrollBar.Left, horizontal.Top, _scrollBar.Width, horizontal.Height));
    }

    private void OnDisposed(object? sender, EventArgs e) => Dispose();

    private void OnHandleCreated(object? sender, EventArgs e)
    {
        AssignHandle(_scrollBar.Handle);
        Refresh();
    }

    private void OnHandleDestroyed(object? sender, EventArgs e)
    {
        if (_surface.Parent is not { Disposing: true }) _surface.Visible = false;
        _hovered = _tracking = false;
        ReleaseHandle();
    }

    private void OnChanged(object? sender, EventArgs e) => Refresh();

    private void OnMouseEnter(object? sender, EventArgs e)
    {
        _hovered = true;
        Refresh();
    }

    private void OnMouseLeave(object? sender, EventArgs e)
    {
        _hovered = false;
        Refresh();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg is 0x0201 or 0x0203 /* WM_LBUTTONDOWN/DBLCLK */)
        {
            // Windows tracks thumb drags and repeating buttons in a nested
            // message loop. Keep the wider indicator throughout that loop.
            _tracking = true;
            Refresh();
            try { base.WndProc(ref m); }
            finally
            {
                _tracking = false;
                if (!_disposed)
                {
                    _hovered = _scrollBar.RectangleToScreen(_scrollBar.ClientRectangle)
                        .Contains(Control.MousePosition);
                    Refresh();
                }
            }
            return;
        }
        base.WndProc(ref m);
        if (m.Msg is 0x000F or 0x0047 or 0x0113 or 0x0118 or 0x00E9
            or 0x0201 or 0x0202 or 0x02A3 or 0x02E3 or 0x031A)
            // Paint/layout, native tracking/range changes, DPI and theme.
            // Hover transitions arrive through OnMouseEnter/OnMouseLeave, so
            // per-move WM_MOUSEMOVE (0x0200) refreshes are intentionally
            // omitted — each one used to run GetScrollBarInfo plus a repaint
            // at pointer sample rate.
            Refresh();
    }

    private void Refresh()
    {
        if (_disposed || _updating || _scrollBar.Parent is { Disposing: true }) return;
        _updating = true;
        try
        {
            Control? parent = _scrollBar.Parent;
            var info = new ScrollBarInfo { Size = (uint)Marshal.SizeOf<ScrollBarInfo>() };
            if (!ThemeManager.IsDark || SystemInformation.HighContrast
                || Handle == IntPtr.Zero || parent is null || parent.IsDisposed
                || !_scrollBar.Visible
                || !GetScrollBarInfo(Handle, -4 /* OBJID_CLIENT */, ref info)
                || (info.State & 0x8000u) != 0)
            {
                _surface.Visible = false;
                _hovered = false;
                return;
            }

            // A sibling covers the native drawing without intercepting input.
            // It also prevents row repaints from flashing a light scrollbar.
            if (_surface.Parent != parent) _surface.Parent = parent;
            _surface.Bounds = _scrollBar.Bounds;
            _surface.SetAppearance(new Appearance(_scrollBar is VScrollBar,
                info.LineButton, info.ThumbTop, info.ThumbBottom,
                _scrollBar.Enabled && (info.State & 1u) == 0,
                _hovered || _tracking, _scrollBar.DeviceDpi));
            if (parent.Controls.GetChildIndex(_surface) > parent.Controls.GetChildIndex(_scrollBar))
                _surface.BringToFront();
            _surface.Visible = true;
        }
        finally { _updating = false; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _scrollBar.HandleCreated -= OnHandleCreated;
        _scrollBar.HandleDestroyed -= OnHandleDestroyed;
        _scrollBar.ParentChanged -= OnParentChanged;
        _scrollBar.Disposed -= OnDisposed;
        if (_paintParent is not null) _paintParent.Paint -= PaintCorner;
        Bindings.Remove(_scrollBar);
        _scrollBar.VisibleChanged -= OnChanged;
        _scrollBar.LocationChanged -= OnChanged;
        _scrollBar.SizeChanged -= OnChanged;
        _scrollBar.ValueChanged -= OnChanged;
        _scrollBar.MouseEnter -= OnMouseEnter;
        _scrollBar.MouseLeave -= OnMouseLeave;
        ReleaseHandle();
        Control? parent = _surface.Parent;
        parent?.SuspendLayout();
        try { _surface.Dispose(); }
        finally { parent?.ResumeLayout(performLayout: false); }
    }

    private readonly record struct Appearance(bool Vertical, int ButtonSize,
        int ThumbStart, int ThumbEnd, bool Enabled, bool Expanded, int Dpi);

    private sealed class ScrollSurface : Control
    {
        private Appearance _appearance;

        internal ScrollSurface()
        {
            Name = "comparisonScrollBarTheme";
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            Visible = false;
        }

        internal void SetAppearance(Appearance appearance)
        {
            if (_appearance == appearance) return;
            _appearance = appearance;
            Invalidate();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0084 /* WM_NCHITTEST */)
            {
                m.Result = (IntPtr)(-1); // HTTRANSPARENT: use the native scrollbar below.
                return;
            }
            base.WndProc(ref m);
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
        internal RectangleData Bounds;
        internal int LineButton, ThumbTop, ThumbBottom, Reserved;
        internal uint State, TopArrowState, TopPageState, ThumbState, BottomPageState, BottomArrowState;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RectangleData { internal int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetScrollBarInfo(IntPtr window, int objectId, ref ScrollBarInfo info);
}
