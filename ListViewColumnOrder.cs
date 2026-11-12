namespace MultiExplorer;

/// <summary>Maps visual header order without changing logical column or row indices.</summary>
internal static class ListViewColumnOrder
{
    internal static bool IsPinned(ColumnHeader column)
    {
        ArgumentNullException.ThrowIfNull(column);
        return column.Name == "Name";
    }

    internal static string[] Normalize(IReadOnlyList<string> columnIds)
    {
        ArgumentNullException.ThrowIfNull(columnIds);
        string[] order = columnIds.Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal).ToArray();
        // Empty means use the default column order. Older saved arrangements
        // may have moved Name; repair them before applying or saving the order.
        return order.Length == 0 ? [] : ["Name", .. order.Where(id => id != "Name")];
    }

    internal static string[] Capture(ListView list)
    {
        ArgumentNullException.ThrowIfNull(list);
        return list.Columns.Cast<ColumnHeader>()
            .OrderBy(column => column.DisplayIndex)
            .Select(column => column.Name ?? string.Empty).ToArray();
    }

    internal static void Apply(ListView list, IReadOnlyList<string> columnIds)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(columnIds);
        ColumnHeader[] current = list.Columns.Cast<ColumnHeader>()
            .OrderBy(column => column.DisplayIndex).ToArray();
        var ordered = new List<ColumnHeader>(current.Length);
        var included = new HashSet<ColumnHeader>();
        ColumnHeader? nameColumn = current.FirstOrDefault(IsPinned);
        if (nameColumn is not null)
        {
            ordered.Add(nameColumn);
            included.Add(nameColumn);
        }
        foreach (string id in columnIds)
        {
            ColumnHeader? column = current.FirstOrDefault(column => column.Name == id);
            if (column is not null && included.Add(column))
                ordered.Add(column);
        }
        foreach (ColumnHeader column in current)
            if (included.Add(column))
                ordered.Add(column);

        for (int index = 0; index < ordered.Count; index++)
            if (ordered[index].DisplayIndex != index)
                ordered[index].DisplayIndex = index;
        list.Invalidate();
    }

    internal static unsafe Rectangle GetColumnBounds(
        ListView list, int logicalIndex, int rowIndex)
    {
        ArgumentNullException.ThrowIfNull(list);
        if (!list.IsHandleCreated || logicalIndex < 0 || logicalIndex >= list.Columns.Count
            || rowIndex < 0 || rowIndex >= list.Items.Count)
            return Rectangle.Empty;

        IntPtr header = NativeMethods.SendMessageI(list.Handle,
            NativeMethods.LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero);
        NativeMethods.RECT column = default;
        const uint getHeaderItemRect = 0x1207; // HDM_GETITEMRECT
        if (header == IntPtr.Zero
            || NativeMethods.SendMessageI(header, getHeaderItemRect,
                (IntPtr)logicalIndex, (IntPtr)(&column)) == IntPtr.Zero
            || !NativeMethods.GetWindowRect(header, out var headerBounds))
            return Rectangle.Empty;

        Rectangle row = list.GetItemRect(rowIndex, ItemBoundsPortion.Entire);
        int left = list.PointToClient(new Point(headerBounds.Left + column.Left,
            headerBounds.Top)).X;
        return new Rectangle(left, row.Top, column.Right - column.Left, row.Height);
    }
}
