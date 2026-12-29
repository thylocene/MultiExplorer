namespace MultiExplorer;

internal sealed class ArchiveListView : ListView
{
    private bool _hasInputFocus;

    internal ArchiveListView() => DoubleBuffered = true;

    internal int SortColumnIndex { get; private set; }
    internal bool SortAscending { get; private set; } = true;
    internal event EventHandler? BackgroundDoubleClick;

    internal void SetInputFocus(bool hasInputFocus)
    {
        if (_hasInputFocus == hasInputFocus) return;
        _hasInputFocus = hasInputFocus;
        Invalidate();
    }

    internal void SetSortState(int columnIndex, bool ascending)
    {
        if (SortColumnIndex == columnIndex && SortAscending == ascending) return;
        SortColumnIndex = columnIndex;
        SortAscending = ascending;
        Invalidate(true);
    }

    protected override void OnItemSelectionChanged(ListViewItemSelectionChangedEventArgs e)
    {
        RedrawSelectionRows(e.ItemIndex, e.ItemIndex);
        base.OnItemSelectionChanged(e);
    }

    protected override void OnVirtualItemsSelectionRangeChanged(ListViewVirtualItemsSelectionRangeChangedEventArgs e)
    {
        RedrawSelectionRows(e.StartIndex, e.EndIndex);
        base.OnVirtualItemsSelectionRangeChanged(e);
    }

    private void RedrawSelectionRows(int first, int last)
    {
        int count = VirtualMode ? VirtualListSize : Items.Count;
        if (!IsHandleCreated || first < 0 || first >= count || last < first) return;
        last = Math.Min(last, count - 1);
        RedrawItems(first, last, invalidateOnly: true);
        // Native selection invalidation can stop at the last real column.
        // Our full-row highlight also owns the empty space to its right.
        Rectangle rows = Rectangle.FromLTRB(0, GetItemRect(first).Top,
            ClientSize.Width, GetItemRect(last).Bottom);
        Rectangle visibleRows = Rectangle.Intersect(ClientRectangle, rows);
        if (!visibleRows.IsEmpty) Invalidate(visibleRows);
    }

    protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
    {
        using var background = new SolidBrush(ThemeManager.Surface);
        using var border = new Pen(ThemeManager.Border);
        e.Graphics.FillRectangle(background, e.Bounds);
        e.Graphics.DrawLine(border, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
        e.Graphics.DrawLine(border, e.Bounds.Right - 1, e.Bounds.Top, e.Bounds.Right - 1, e.Bounds.Bottom);
        int padding = Math.Max(4, 6 * DeviceDpi / 96);
        Rectangle text = Rectangle.Inflate(e.Bounds, -padding, 0);
        if (e.ColumnIndex == SortColumnIndex)
            text = ListViewSortIndicator.Draw(e.Graphics, e.Bounds, text, DeviceDpi, SortAscending);
        TextFormatFlags alignment = e.Header?.TextAlign switch
        {
            HorizontalAlignment.Right => TextFormatFlags.Right,
            HorizontalAlignment.Center => TextFormatFlags.HorizontalCenter,
            _ => TextFormatFlags.Left,
        };
        TextRenderer.DrawText(e.Graphics, e.Header?.Text ?? string.Empty, Font, text, ThemeManager.MutedText,
            alignment | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    private Color GetItemBackColor(ListViewItem item) => item.Selected
        ? _hasInputFocus ? ThemeManager.ActiveSelection : ThemeManager.InactiveSelection
        : ThemeManager.Window;

    protected override void OnDrawItem(DrawListViewItemEventArgs e)
    {
        if (e.Item is not { } item) return;
        ListViewRowBackground.DrawTrailingArea(this, e.Graphics, e.Bounds, GetItemBackColor(item));
    }

    protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
    {
        if (e.Item is not { } item || e.SubItem is not { } subItem) return;
        Color background = GetItemBackColor(item);
        Color foreground = item.Selected
            ? _hasInputFocus ? ThemeManager.ActiveSelectionText : ThemeManager.InactiveSelectionText
            : ThemeManager.Text;
        e.Graphics.FillRectangle(GdiResourceCache.GetSolid(background), e.Bounds);
        Rectangle text = Rectangle.Inflate(e.Bounds, -LogicalToDeviceUnits(6), 0);
        TextFormatFlags alignment = e.Header?.TextAlign switch
        {
            HorizontalAlignment.Right => TextFormatFlags.Right,
            HorizontalAlignment.Center => TextFormatFlags.HorizontalCenter,
            _ => TextFormatFlags.Left,
        };
        TextRenderer.DrawText(e.Graphics, subItem.Text, Font, text, foreground,
            alignment | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        ListViewColumnSeparator.Draw(this, e.Graphics, e.Bounds);

        // Details views also repaint cells without a new DrawItem callback.
        // Finish the row background when its last cell is repainted.
        if (e.ColumnIndex == Columns.Count - 1)
            ListViewRowBackground.DrawTrailingArea(this, e.Graphics, e.Bounds, background);

        if (item.Selected && item.Focused)
        {
            var focusBounds = new Rectangle(1, e.Bounds.Top,
                Math.Max(1, ClientSize.Width - 2), e.Bounds.Height);
            var state = e.Graphics.Save();
            try
            {
                e.Graphics.SetClip(e.Bounds, System.Drawing.Drawing2D.CombineMode.Intersect);
                ControlPaint.DrawFocusRectangle(e.Graphics, focusBounds, foreground, background);
            }
            finally { e.Graphics.Restore(state); }
        }
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        ListViewColumnSeparator.Release(Handle);
        base.OnHandleDestroyed(e);
    }

    protected override void WndProc(ref Message message)
    {
        // ListView does not raise MouseDoubleClick for empty space. Test the
        // native message before item activation can change the displayed folder.
        if (message.Msg == 0x0203 /* WM_LBUTTONDBLCLK */)
        {
            long coordinates = message.LParam.ToInt64();
            var point = new Point(unchecked((short)coordinates), unchecked((short)(coordinates >> 16)));
            if (IsEmptyListArea(point))
            {
                message.Result = IntPtr.Zero;
                BackgroundDoubleClick?.Invoke(this, EventArgs.Empty);
                return; // The handler may close the archive and dispose this control.
            }
        }
        base.WndProc(ref message);
        ListViewHeaderBackground.ObserveNotification(this, ref message);
    }

    private bool IsEmptyListArea(Point point)
    {
        if (!ClientRectangle.Contains(point) || HitTest(point).Item is not null) return false;
        IntPtr header = NativeMethods.SendMessageI(Handle, NativeMethods.LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero);
        return header == IntPtr.Zero || !NativeMethods.GetWindowRect(header, out var bounds)
            || !Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom).Contains(PointToScreen(point));
    }
}
