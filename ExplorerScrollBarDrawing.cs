using System.Drawing.Drawing2D;

namespace MultiExplorer;

internal static class ExplorerScrollBarDrawing
{
    internal static void Draw(Graphics graphics, Size size, bool vertical,
        int buttonSize, int thumbStart, int thumbEnd, bool expanded, bool dark,
        bool enabled, int dpi)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        graphics.Clear(dark ? ThemeManager.Surface : Color.FromArgb(240, 240, 240));
        GraphicsState saved = graphics.Save();
        try
        {
            // Draw both orientations using the same rounded indicator and
            // arrows as the file lists. Only the native scrollbar owns input.
            if (!vertical)
            {
                graphics.TranslateTransform(0, size.Height);
                graphics.RotateTransform(-90);
            }
            int breadth = vertical ? size.Width : size.Height;
            int length = vertical ? size.Height : size.Width;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var brush = new SolidBrush(dark
                ? Color.FromArgb(160, 160, 160) : Color.FromArgb(128, 128, 128));
            float scale = dpi / 96f;
            float width = Math.Min(breadth - 2, (expanded ? 6 : 2) * scale);
            float height = thumbEnd - thumbStart;
            if (enabled && width > 0 && height > 0)
            {
                float diameter = Math.Min(width, height);
                float left = (breadth - width) / 2f;
                using var path = new GraphicsPath();
                path.AddArc(left, thumbStart, width, diameter, 180, 180);
                path.AddArc(left, thumbEnd - diameter, width, diameter, 0, 180);
                path.CloseFigure();
                graphics.FillPath(brush, path);
            }
            if (expanded && enabled)
            {
                float centerX = breadth / 2f;
                float halfWidth = Math.Min(3 * scale, breadth / 4f);
                float halfHeight = halfWidth / 2;
                float top = buttonSize / 2f;
                float bottom = length - top;
                graphics.FillPolygon(brush, [new PointF(centerX, top - halfHeight),
                    new(centerX + halfWidth, top + halfHeight), new(centerX - halfWidth, top + halfHeight)]);
                graphics.FillPolygon(brush, [new PointF(centerX, bottom + halfHeight),
                    new(centerX - halfWidth, bottom - halfHeight), new(centerX + halfWidth, bottom - halfHeight)]);
            }
        }
        finally { graphics.Restore(saved); }
    }
}
