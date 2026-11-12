using System.Drawing;

namespace MultiExplorer;

/// <summary>Last native file-view insets, in 96-DPI units, for startup layout.</summary>
public sealed record ExplorerContentLayout(int NavigationWidth = 161, int CommandBandHeight = 32)
{
    internal static Rectangle ResizeFileViewBounds(Rectangle bounds, Size nativeViewport, Size currentViewport)
    {
        int width = Math.Max(0, currentViewport.Width);
        int height = Math.Max(0, currentViewport.Height);
        int left = Math.Clamp(bounds.Left, 0, width);
        int top = Math.Clamp(bounds.Top, 0, height);
        int right = Math.Clamp(width - Math.Max(0, nativeViewport.Width - bounds.Right), left, width);
        int bottom = Math.Clamp(height - Math.Max(0, nativeViewport.Height - bounds.Bottom), top, height);
        return Rectangle.FromLTRB(left, top, right, bottom);
    }

    internal Rectangle GetFileViewBounds(Size clientSize, int dpi, bool showNavigationPane)
    {
        double scale = Math.Max(96, dpi) / 96d;
        int width = Math.Max(0, clientSize.Width);
        int height = Math.Max(0, clientSize.Height);
        // Invalid saved values and very narrow panes must still leave room for
        // the file list. The real Shell bounds replace this estimate when ready.
        int left = showNavigationPane
            ? Math.Min((int)Math.Round(Math.Clamp(NavigationWidth, 0, 4096) * scale), width / 2)
            : 0;
        int top = showNavigationPane
            ? Math.Min((int)Math.Round(Math.Clamp(CommandBandHeight, 0, 256) * scale), height / 2)
            : 0;
        return Rectangle.FromLTRB(left, top, width, height);
    }

    internal static ExplorerContentLayout FromFileViewBounds(Rectangle bounds, int dpi)
    {
        double scale = 96d / Math.Max(96, dpi);
        return new((int)Math.Round(bounds.Left * scale), (int)Math.Round(bounds.Top * scale));
    }
}
