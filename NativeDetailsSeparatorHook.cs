using System.Runtime.InteropServices;
using Accessibility;

namespace MultiExplorer;

/// <summary>Matches the native file-view canvas and Details rules to the application palette.</summary>
internal sealed class NativeDetailsSeparatorHook : NativeWindow, IDisposable
{
    private readonly Func<bool> _isDetailsView;
    private readonly Func<bool> _useApplicationBackground;
    private readonly NativeNetworkBackgroundDrawing _networkBackground = new();
    private readonly NativeNetworkBackgroundDrawing _networkHeaderBackground = new();
    private Rectangle[] _previousColumns = [];
    private bool _painting;
    private bool _disposed;

    internal NativeDetailsSeparatorHook(IntPtr window, Func<bool> isDetailsView,
        Func<bool>? useApplicationBackground = null)
    {
        if (window == IntPtr.Zero)
            throw new ArgumentException("A native file-view window is required.", nameof(window));
        ArgumentNullException.ThrowIfNull(isDetailsView);
        _isDetailsView = isDetailsView;
        _useApplicationBackground = useApplicationBackground ?? (static () => false);
        AssignHandle(window);
    }

    protected override void WndProc(ref Message message)
    {
        base.WndProc(ref message);
        if (_disposed || Handle == IntPtr.Zero) return;

        switch (message.Msg)
        {
            case 0x000F: // WM_PAINT
                // DirectUI creates its ScrollBar controls lazily, when items
                // that arrive after navigation first overflow the view.
                NativeShellViewScrollBar.AttachAll(Handle);
                Repaint();
                break;
            case 0x0317: // WM_PRINT
            case 0x0318: // WM_PRINTCLIENT
                if (message.WParam != IntPtr.Zero) PaintSeparators(message.WParam);
                break;
            case 0x0005: // WM_SIZE
                NativeShellViewScrollBar.AttachAll(Handle);
                InvalidateView();
                break;
            case 0x0114: // WM_HSCROLL
            case 0x020E: // WM_MOUSEHWHEEL
            case 0x031A: // WM_THEMECHANGED
            case 0x02E0: // WM_DPICHANGED
                InvalidateView();
                break;
        }
    }

    internal void InvalidateView()
    {
        if (!_disposed && Handle != IntPtr.Zero && (_isDetailsView() || _useApplicationBackground()))
            NativeMethods.RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero, 0x0001);
    }

    private void Repaint()
    {
        if (_painting || (!_isDetailsView() && !_useApplicationBackground())) return;
        // Clip child scrollbars and the inline rename editor out of the overlay.
        IntPtr dc = GetDCEx(Handle, IntPtr.Zero, 0x0002 | 0x0008 | 0x0010);
        if (dc == IntPtr.Zero) return;
        try { PaintSeparators(dc); }
        finally { NativeMethods.ReleaseDC(Handle, dc); }
    }

    private void PaintSeparators(IntPtr dc)
    {
        if (_painting) return;

        _painting = true;
        try
        {
            bool details = _isDetailsView();
            bool matchBackground = _useApplicationBackground() && ThemeManager.IsDark && !SystemInformation.HighContrast;
            if (!details && !matchBackground) return;
            if (matchBackground
                && NativeMethods.GetClientRect(Handle, out var bounds))
                _networkBackground.Paint(dc, new Size(bounds.Right, bounds.Bottom), ThemeManager.Window);

            Rectangle[] columns = ReadHeaderColumns(Handle, out Rectangle client);
            int headerBottom = columns.Length == 0 ? 0 : columns.Max(column => column.Bottom);
            if (matchBackground && headerBottom > 0)
                _networkHeaderBackground.Paint(dc, new Size(client.Width, headerBottom),
                    ThemeManager.Surface, normalizePixels: true);
            if (!details) return;

            if (!_previousColumns.SequenceEqual(columns))
            {
                // A header-only repaint can follow a resize, reorder or scroll.
                // Repaint the rows as well to erase rules at the old positions.
                if (_previousColumns.Length > 0) InvalidateView();
                _previousColumns = columns;
            }
            if (columns.Length == 0) return;
            if (headerBottom <= 0 || headerBottom >= client.Bottom) return;

            using Graphics graphics = Graphics.FromHdc(dc);
            using var pen = new Pen(ThemeManager.Border);
            foreach (Rectangle column in columns)
            {
                // The native header's rule occupies the last pixel of its cell.
                // Use its actual rectangle so scrolling, ordering and DPI agree.
                int x = column.Right - 1;
                if (x >= client.Left && x < client.Right)
                    graphics.DrawLine(pen, x, headerBottom, x, client.Bottom - 1);
            }
            graphics.DrawLine(pen, client.Left, headerBottom - 1,
                client.Right - 1, headerBottom - 1);
        }
        finally { _painting = false; }
    }

    internal static Rectangle[] ReadHeaderColumns(IntPtr window, out Rectangle viewport)
    {
        viewport = Rectangle.Empty;
        if (window == IntPtr.Zero
            || !NativeMethods.GetClientRect(window, out var client)) return [];
        viewport = Rectangle.FromLTRB(client.Left, client.Top, client.Right, client.Bottom);
        Guid accessibleId = typeof(IAccessible).GUID;
        if (NativeMethods.AccessibleObjectFromWindow(window, -4 /* OBJID_CLIENT */,
                ref accessibleId, out IntPtr pointer) < 0 || pointer == IntPtr.Zero)
            return [];

        try
        {
            var view = (IAccessible)Marshal.GetObjectForIUnknown(pointer);
            var origin = new NativeMethods.POINT(0, 0);
            if (!NativeMethods.ClientToScreen(window, ref origin)) return [];
            // Only the scrollbars (when visible) precede DirectUI's header row.
            // Stop before the file-item children, even in very large folders.
            IAccessible? header = null;
            object[] childSlot = new object[1];
            for (int index = 0; index < 3; index++)
            {
                if (AccessibleChildren(view, index, 1, childSlot, out int read) < 0
                    || read != 1 || childSlot[0] is not IAccessible child) return [];
                if (child.get_accRole(0) is not int childRole) return [];
                if ((AccessibleRole)childRole != AccessibleRole.ScrollBar)
                {
                    if ((AccessibleRole)childRole != AccessibleRole.List) return [];
                    header = child;
                    break;
                }

                child.accLocation(out int x, out int y, out int width, out int height, 0);
                if (width <= 0 || height <= 0) continue;
                if (width > height)
                    viewport.Height = Math.Clamp(y - origin.y, 0, viewport.Height);
                else
                    viewport.Width = Math.Clamp(x - origin.x, 0, viewport.Width);
            }
            if (header is null
                || header.get_accState(0) is int state
                    && (state & (int)AccessibleStates.Invisible) != 0) return [];
            header.accLocation(out _, out int headerTop, out _, out int headerHeight, 0);
            if (headerHeight <= 0 || headerTop != origin.y) return [];

            int count = Math.Min(header.accChildCount, 256);
            if (count <= 0) return [];
            var children = new object[count];
            if (AccessibleChildren(header, 0, count, children, out int obtained) < 0)
                return [];

            var columns = new List<Rectangle>(obtained);
            for (int index = 0; index < obtained; index++)
            {
                IAccessible column = children[index] as IAccessible ?? header;
                int childId = children[index] is int value ? value : 0;
                object role = column.get_accRole(childId);
                if (role is not int roleId
                    || (AccessibleRole)roleId is not (AccessibleRole.SplitButton
                        or AccessibleRole.ColumnHeader))
                    continue;
                column.accLocation(out int x, out int y, out int width, out int height, childId);
                if (width > 0 && height > 0 && y == headerTop)
                    columns.Add(new Rectangle(x - origin.x, y - origin.y, width, height));
            }
            return columns.ToArray();
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException)
        {
            AppLog.Debug(ex, nameof(ReadHeaderColumns), "Native Details headers are unavailable.");
            return [];
        }
        finally { Marshal.Release(pointer); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ReleaseHandle();
        _networkBackground.Dispose();
        _networkHeaderBackground.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetDCEx(IntPtr window, IntPtr clipRegion, uint flags);

    [DllImport("oleacc.dll")]
    private static extern int AccessibleChildren(IAccessible accessible,
        int start, int count,
        [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] object[] children,
        out int obtained);
}
