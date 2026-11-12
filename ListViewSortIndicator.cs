namespace MultiExplorer;

/// <summary>Shared sort markers for normal, filtered and archive column headers.</summary>
internal static class ListViewSortIndicator
{
    internal static Rectangle Draw(Graphics graphics, Rectangle bounds,
        Rectangle textBounds, int dpi, bool ascending)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        if (bounds.Width <= 0 || bounds.Height <= 0) return textBounds;
        int Scale(int value) => Math.Max(1, (int)Math.Round(value * dpi / 96f));

        int underlineHeight = Math.Min(bounds.Height, Scale(2));
        graphics.FillRectangle(GdiResourceCache.GetSolid(ThemeManager.Accent),
            bounds.Left, bounds.Bottom - underlineHeight, Math.Max(0, bounds.Width - 1), underlineHeight);

        int glyphWidth = Scale(8);
        int glyphHeight = Scale(5);
        if (bounds.Width >= glyphWidth + Scale(16))
        {
            int centerX = bounds.Right - Scale(8) - glyphWidth / 2;
            int centerY = bounds.Top + bounds.Height / 2;
            Point[] points = ascending
                ? [new(centerX, centerY - glyphHeight / 2),
                   new(centerX - glyphWidth / 2, centerY + glyphHeight / 2),
                   new(centerX + glyphWidth / 2, centerY + glyphHeight / 2)]
                : [new(centerX - glyphWidth / 2, centerY - glyphHeight / 2),
                   new(centerX + glyphWidth / 2, centerY - glyphHeight / 2),
                   new(centerX, centerY + glyphHeight / 2)];
            // These brushes belong to the cache. Disposing one after a paint
            // would invalidate the sort arrow on the next header repaint.
            graphics.FillPolygon(GdiResourceCache.GetSolid(ThemeManager.MutedText), points);
        }
        textBounds.Width = Math.Max(0, textBounds.Width - glyphWidth - Scale(6));
        return textBounds;
    }
}
