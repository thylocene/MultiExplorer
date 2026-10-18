namespace MultiExplorer;

internal static class ListViewRowBackground
{
    internal static void DrawTrailingArea(ListView list, Graphics graphics,
        Rectangle rowBounds, Color background)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(graphics);

        // During column auto-size Windows can request DrawItem but only redraw
        // some subitems. Clearing the whole row here erases the untouched cells.
        // Each DrawSubItem owns its cell background; DrawItem only fills the
        // space beyond the columns to retain the full-width row highlight.
        int right = list.IsHandleCreated
            ? -NativeMethods.GetScrollPos(list.Handle, NativeMethods.SB_HORZ) : 0;
        foreach (ColumnHeader column in list.Columns)
            right += column.Width;
        int left = Math.Max(0, right);
        if (left >= list.ClientSize.Width || rowBounds.Height <= 0) return;

        graphics.FillRectangle(GdiResourceCache.GetSolid(background),
            new Rectangle(left, rowBounds.Top,
                list.ClientSize.Width - left, rowBounds.Height));
    }
}
