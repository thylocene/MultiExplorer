using System.Runtime.InteropServices;

namespace MultiExplorer;

internal sealed partial class DarkShellMenuRenderer
{
    private readonly Dictionary<IntPtr, MenuArrowWindow> _arrowWindows = [];

    internal void AttachSubmenuArrows(IntPtr window, IntPtr menu)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (window == IntPtr.Zero || menu == IntPtr.Zero) return;
        if (_arrowWindows.TryGetValue(window, out MenuArrowWindow? existing))
        {
            if (existing.Handle == window) return;
            existing.Dispose();
        }
        var arrows = new MenuArrowWindow(this, window, menu);
        _arrowWindows[window] = arrows;
        arrows.Refresh();
    }

    private sealed class MenuArrowWindow : NativeWindow, IDisposable
    {
        private readonly DarkShellMenuRenderer _renderer;
        private readonly IntPtr _menu;
        private readonly Dictionary<uint, MenuArrowSurface> _surfaces = [];
        private readonly bool _addedClipChildren;
        private bool _refreshing;
        private bool _disposed;

        internal MenuArrowWindow(DarkShellMenuRenderer renderer, IntPtr window, IntPtr menu)
        {
            _renderer = renderer;
            _menu = menu;
            AssignHandle(window);
            int style = NativeMethods.GetWindowLong(window, NativeMethods.GWL_STYLE);
            _addedClipChildren = (style & (int)NativeMethods.WS_CLIPCHILDREN) == 0;
            if (_addedClipChildren)
                NativeMethods.SetWindowLong(window, NativeMethods.GWL_STYLE,
                    style | (int)NativeMethods.WS_CLIPCHILDREN);
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            // Selection can change outside WM_PAINT. Update cached appearance
            // after native handling; unchanged arrows do not repaint.
            if (m.Msg is 0x000F or 0x0085 or 0x0113 or 0x0318 or 0x0317 or 0x031A or 0x001A
                or >= 0x0100 and <= 0x0109
                or >= 0x01E0 and <= 0x01FF
                or >= 0x0200 and <= 0x020E)
                Refresh();
        }

        internal void Refresh()
        {
            if (_disposed || _refreshing || Handle == IntPtr.Zero) return;
            _refreshing = true;
            try
            {
                if (!ThemeManager.IsDark || SystemInformation.HighContrast)
                {
                    foreach (MenuArrowSurface surface in _surfaces.Values)
                        surface.Visible = false;
                    return;
                }

                bool rightToLeft = (NativeMethods.GetWindowLong(Handle, NativeMethods.GWL_EXSTYLE)
                    & 0x00400000 /* WS_EX_LAYOUTRTL */) != 0;
                var activePositions = new HashSet<uint>();
                int count = NativeMethods.GetMenuItemCount(_menu);
                for (uint position = 0; position < count; position++)
                {
                    var info = new MenuItemInfo
                    {
                        cbSize = (uint)Marshal.SizeOf<MenuItemInfo>(),
                        fMask = MiimSubMenu | MiimState,
                    };
                    if (!GetMenuItemInfo(_menu, position, true, ref info)
                        || info.hSubMenu == IntPtr.Zero
                        || !GetMenuItemRect(IntPtr.Zero, _menu, position, out NativeMethods.RECT bounds))
                        continue;
                    var origin = new NativeMethods.POINT(bounds.Left, bounds.Top);
                    if (!NativeMethods.ScreenToClient(Handle, ref origin)) continue;
                    int width = Math.Min(bounds.Right - bounds.Left, _renderer.Scale(18));
                    int height = bounds.Bottom - bounds.Top;
                    if (width <= 0 || height <= 0) continue;
                    activePositions.Add(position);
                    if (!_surfaces.TryGetValue(position, out MenuArrowSurface? surface))
                    {
                        surface = new MenuArrowSurface(_renderer, Handle);
                        _surfaces.Add(position, surface);
                    }
                    var gutter = new Rectangle(rightToLeft ? origin.x
                        : origin.x + bounds.Right - bounds.Left - width, origin.y, width, height);
                    surface.SetAppearance(gutter,
                        (info.fState & 0x0080 /* MFS_HILITE */) != 0,
                        (info.fState & MfsDisabled) == 0, rightToLeft);
                    surface.Visible = true;
                    surface.CreateControl(); // The native popup has no managed Controls collection.
                    // Flush only pending paints. There is no clear/draw cycle
                    // on the menu DC, and the native row cannot paint over us.
                    surface.Update();
                }
                foreach (uint stale in _surfaces.Keys.Where(position => !activePositions.Contains(position)).ToArray())
                {
                    _surfaces[stale].Dispose();
                    _surfaces.Remove(stale);
                }
            }
            finally { _refreshing = false; }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            foreach (MenuArrowSurface surface in _surfaces.Values)
                surface.Dispose();
            _surfaces.Clear();
            if (_addedClipChildren && Handle != IntPtr.Zero)
            {
                int style = NativeMethods.GetWindowLong(Handle, NativeMethods.GWL_STYLE);
                NativeMethods.SetWindowLong(Handle, NativeMethods.GWL_STYLE,
                    style & ~(int)NativeMethods.WS_CLIPCHILDREN);
            }
            ReleaseHandle();
        }
    }

    private sealed class MenuArrowSurface : Control
    {
        private readonly DarkShellMenuRenderer _renderer;
        private readonly IntPtr _menuWindow;
        private (bool Selected, bool Enabled, bool RightToLeft) _appearance;

        internal MenuArrowSurface(DarkShellMenuRenderer renderer, IntPtr menuWindow)
        {
            _renderer = renderer;
            _menuWindow = menuWindow;
            Name = "darkSubmenuArrow";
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
                parameters.Parent = _menuWindow;
                parameters.Style |= (int)NativeMethods.WS_CHILD;
                return parameters;
            }
        }

        internal void SetAppearance(Rectangle bounds, bool selected, bool enabled, bool rightToLeft)
        {
            Bounds = bounds;
            var appearance = (selected, enabled, rightToLeft);
            if (_appearance == appearance) return;
            _appearance = appearance;
            Invalidate();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0084 /* WM_NCHITTEST */)
            {
                // Mouse selection and opening a submenu still belong to the
                // native menu, including clicks directly on the arrow.
                m.Result = (IntPtr)(-1); // HTTRANSPARENT
                return;
            }
            base.WndProc(ref m);
        }

        protected override AccessibleObject CreateAccessibilityInstance() => new ArrowAccessibility(this);

        private sealed class ArrowAccessibility(Control owner) : ControlAccessibleObject(owner)
        {
            public override AccessibleStates State => AccessibleStates.Invisible;
            public override AccessibleRole Role => AccessibleRole.None;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            _renderer.DrawSubmenuArrow(e.Graphics, ClientRectangle,
                _appearance.Selected, _appearance.Enabled, _appearance.RightToLeft);
            base.OnPaint(e);
        }
    }

    internal void DrawSubmenuArrow(Graphics graphics, Rectangle row, bool selected,
        bool enabled, bool rightToLeft = false)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        if (row.Width <= 0 || row.Height <= 0) return;
        int width = Math.Min(row.Width, Scale(18));
        var gutter = new Rectangle(rightToLeft ? row.Left : row.Right - width,
            row.Top, width, row.Height);
        using var background = new SolidBrush(selected ? ThemeManager.Hover : ThemeManager.Surface);
        graphics.FillRectangle(background, gutter);
        int centerX = gutter.Left + gutter.Width / 2;
        int centerY = row.Top + row.Height / 2;
        int halfWidth = Scale(2);
        int halfHeight = Scale(4);
        int direction = rightToLeft ? -1 : 1;
        Point[] triangle = [new(centerX + direction * halfWidth, centerY),
            new(centerX - direction * halfWidth, centerY - halfHeight),
            new(centerX - direction * halfWidth, centerY + halfHeight)];
        using var foreground = new SolidBrush(enabled ? Color.White : ThemeManager.MutedText);
        graphics.FillPolygon(foreground, triangle);
    }
}
