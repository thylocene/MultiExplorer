using System.Runtime.InteropServices;

namespace MultiExplorer;

internal static class ListViewColumnSeparator
{
    private const int ColumnDetailPart = 10; // LVP_COLUMNDETAIL

    // OpenThemeDataForDpi/CloseThemeData around every cell was the dominant
    // cost of drawing separators (hundreds of calls per frame). Theme data
    // handles are keyed by window and DPI, so each list keeps one open for as
    // long as it draws; HandleDestroyed releases it deterministically. The
    // dictionary is also bounded so views that never report handle destruction
    // (such as the transient filter list) cannot accumulate handles.
    private const int MaximumCachedThemes = 16;
    private static readonly Dictionary<(IntPtr Window, uint Dpi), IntPtr> ThemeHandles = [];

    /// <summary>Closes cached theme data for a window whose native handle is going away.</summary>
    internal static void Release(IntPtr window)
    {
        if (window == IntPtr.Zero) return;
        List<(IntPtr Window, uint Dpi)>? stale = null;
        foreach ((IntPtr Window, uint Dpi) key in ThemeHandles.Keys)
        {
            if (key.Window == window) (stale ??= []).Add(key);
        }
        if (stale is null) return;
        foreach ((IntPtr Window, uint Dpi) key in stale)
        {
            CloseThemeData(ThemeHandles[key]);
            ThemeHandles.Remove(key);
        }
    }

    internal static void Draw(ListView list, Graphics graphics, Rectangle cellBounds)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(graphics);
        if (cellBounds.Width <= 0 || cellBounds.Height <= 0
            || cellBounds.Right <= 0 || cellBounds.Right > list.ClientSize.Width)
            return;

        // Windows paints these dividers below the last row, but owner-drawn row
        // backgrounds cover them. Use the same themed edge in headers and rows
        // so its pixel position and DPI-scaled width match throughout the column.
        int width = Math.Min(cellBounds.Width,
            Math.Max(2, (int)Math.Round(2f * list.DeviceDpi / 96f)));
        var bounds = new Rectangle(cellBounds.Right - width, cellBounds.Top,
            width, cellBounds.Height);
        Rectangle clip = Rectangle.Intersect(bounds,
            Rectangle.Ceiling(graphics.VisibleClipBounds));
        if (clip.IsEmpty) return;

        IntPtr theme = GetCachedTheme(list);
        if (theme != IntPtr.Zero)
        {
            var nativeBounds = new NativeMethods.RECT
            {
                Left = bounds.Left, Top = bounds.Top,
                Right = bounds.Right, Bottom = bounds.Bottom,
            };
            var nativeClip = new NativeMethods.RECT
            {
                Left = clip.Left, Top = clip.Top,
                Right = clip.Right, Bottom = clip.Bottom,
            };
            IntPtr dc = graphics.GetHdc();
            try
            {
                if (DrawThemeBackground(theme, dc, ColumnDetailPart, 0,
                        ref nativeBounds, ref nativeClip) >= 0)
                    return;
            }
            finally { graphics.ReleaseHdc(dc); }
        }

        graphics.DrawLine(GdiResourceCache.GetPen(ThemeManager.Border),
            cellBounds.Right - 1, clip.Top, cellBounds.Right - 1, clip.Bottom - 1);
    }

    private static IntPtr GetCachedTheme(ListView list)
    {
        if (!list.IsHandleCreated) return IntPtr.Zero;
        var key = (list.Handle, (uint)list.DeviceDpi);
        if (ThemeHandles.TryGetValue(key, out IntPtr cached)) return cached;

        IntPtr theme = OpenThemeDataForDpi(list.Handle, "ListView", (uint)list.DeviceDpi);
        if (theme == IntPtr.Zero) return IntPtr.Zero;
        if (ThemeHandles.Count >= MaximumCachedThemes)
        {
            foreach (IntPtr stale in ThemeHandles.Values) CloseThemeData(stale);
            ThemeHandles.Clear();
        }
        ThemeHandles[key] = theme;
        return theme;
    }

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenThemeDataForDpi(IntPtr window, string classList, uint dpi);

    [DllImport("uxtheme.dll")]
    private static extern int CloseThemeData(IntPtr theme);

    [DllImport("uxtheme.dll")]
    private static extern int DrawThemeBackground(IntPtr theme, IntPtr dc,
        int part, int state, ref NativeMethods.RECT bounds, ref NativeMethods.RECT clip);
}
