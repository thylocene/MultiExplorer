namespace MultiExplorer;

internal static class ListViewContentSizing
{
    /// <summary>
    /// Upper bound on rows sampled per column. Rows are sampled at an even stride
    /// across the whole (sorted) list — not just the top — so wide outliers such
    /// as large file sizes or long names are still observed while measurement
    /// stays constant-time for folders with hundreds of thousands of files.
    /// The bound sits above the largest lists exercised by tests so their
    /// fit-to-content assertions keep the exact full-measurement behaviour.
    /// </summary>
    internal const int MaximumSampledRows = 1000;

    internal static int[] MeasureWidths(ListView list, int rowCount,
        Func<int, int, string> getValue, int nameLeadingWidth)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(getValue);
        using Graphics graphics = list.CreateGraphics();
        int inset = (int)Math.Round(6f * list.DeviceDpi / 96f);
        int sortSpace = (int)Math.Round(14f * list.DeviceDpi / 96f);
        int[] widths = new int[list.Columns.Count];
        int stride = rowCount > MaximumSampledRows
            ? (rowCount + MaximumSampledRows - 1) / MaximumSampledRows
            : 1;
        int lastRow = rowCount - 1;
        for (int column = 0; column < widths.Length; column++)
        {
            int width = Measure(list.Columns[column].Text) + inset * 2 + sortSpace;
            int padding = column == 0 ? nameLeadingWidth + inset : inset * 2;
            // Read the backing data, including virtual rows below the viewport,
            // without creating ListViewItems or loading their Shell icons.
            var measured = new HashSet<string>(StringComparer.Ordinal);
            for (int row = 0; row < rowCount; row += stride)
            {
                string value = getValue(row, column);
                if (measured.Add(value)) width = Math.Max(width, Measure(value) + padding);
            }
            if (stride > 1 && lastRow >= 0)
            {
                string value = getValue(lastRow, column);
                if (measured.Add(value)) width = Math.Max(width, Measure(value) + padding);
            }
            widths[column] = width;
        }
        return widths;

        int Measure(string text) => TextRenderer.MeasureText(graphics, text, list.Font,
            new Size(int.MaxValue, int.MaxValue),
            TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
    }

    internal static void ApplyWidths(ListView list, IReadOnlyList<int> widths)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(widths);
        list.BeginUpdate();
        try
        {
            for (int column = 0; column < Math.Min(list.Columns.Count, widths.Count); column++)
                if (list.Columns[column].Width != widths[column])
                    list.Columns[column].Width = widths[column];
        }
        finally { list.EndUpdate(); }
        list.Invalidate(true);
    }
}
