using System.ComponentModel;

namespace MultiExplorer;

internal sealed partial class ManagedDetailsListView
{
    private bool _itemCheckBoxes;
    private int CheckboxInset => LogicalToDeviceUnits(Direct3DRenderingActive ? 17 : 21);

    // WinForms disallows its native checkbox style together with owner-data.
    // Our owner drawing uses the same selection-backed checks in both modes.
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public new bool CheckBoxes
    {
        get => _itemCheckBoxes;
        set
        {
            _itemCheckBoxes = value;
            base.CheckBoxes = value && !VirtualMode;
            _virtualItemCache.Clear();
            Invalidate();
        }
    }

    private static ManagedFileItem[] AddVirtualGroupHeaders(ManagedFileItem[] rows, ManagedDetailsGroupColumn column)
    {
        if (rows.Length == 0) return rows;
        var result = new List<ManagedFileItem>(rows.Length + 32);
        string? previous = null;
        foreach (ManagedFileItem row in rows)
        {
            string group = GetGroupName(row, column);
            if (!string.Equals(group, previous, StringComparison.CurrentCultureIgnoreCase))
            {
                result.Add(new(group, "\0group:" + group, string.Empty, string.Empty, default, default,
                    0, string.Empty, false, 0, new Dictionary<string, string>()) { GroupHeader = group });
                previous = group;
            }
            result.Add(row);
        }
        return result.ToArray();
    }

    private bool IsGroupHeader(int index) => (uint)index < (uint)_displayEntries.Count
        && _displayEntries[index].GroupHeader is not null;

    private bool HandleVirtualFeatureInput(ref Message message)
    {
        if (!VirtualMode || _navigationPresentation.IsLoadingFrame) return false;
        if (message.Msg is 0x0201 or 0x0203)
        {
            Point point = new(unchecked((short)message.LParam.ToInt64()),
                unchecked((short)(message.LParam.ToInt64() >> 16)));
            int index = HitTest(point).Item?.Index ?? -1;
            if (IsGroupHeader(index)) { message.Result = 0; return true; }
            if (CheckBoxes && index >= 0 && point.X < CheckboxInset)
            {
                ListViewItem item = Items[index];
                item.Selected = !item.Selected;
                item.Focused = true;
                Focus();
                RedrawItem(index);
                message.Result = 0;
                return true;
            }
        }
        return false;
    }

    private void TranslateVirtualCheckboxMouse(ref Message message)
    {
        if (!VirtualMode || !CheckBoxes || message.Msg is < 0x0200 or > 0x0209) return;
        int x = unchecked((short)message.LParam.ToInt64());
        int y = unchecked((short)(message.LParam.ToInt64() >> 16));
        if (x >= CheckboxInset && x < Columns[0].Width)
            message.LParam = (nint)((y << 16) | ((x - CheckboxInset) & 0xffff));
    }

    private void PositionVirtualCheckboxEditor(nint editor)
    {
        if (!VirtualMode || !CheckBoxes || _editingItemIndex < 0 || !NativeMethods.GetWindowRect(editor, out var bounds)) return;
        Rectangle column = GetColumnBounds(0);
        int desired = column.Left + _rowHeightImageList.ImageSize.Width + LogicalToDeviceUnits(IconPadding) + CheckboxInset;
        Point position = PointToClient(new(bounds.Left, bounds.Top));
        if (Math.Abs(position.X - desired) > LogicalToDeviceUnits(3))
            SetWindowPos(editor, 0, desired, position.Y, Math.Max(40, bounds.Right - bounds.Left),
                Math.Max(1, bounds.Bottom - bounds.Top), 0x0014 /* NOZORDER | NOACTIVATE */);
    }

    private void CorrectVirtualGroupFocus(Keys key)
    {
        if (!VirtualMode || _groupColumn is null || FocusedItem is not { } focused || !IsGroupHeader(focused.Index)) return;
        int step = key is Keys.Up or Keys.PageUp ? -1 : 1;
        int index = focused.Index + step;
        while (index >= 0 && index < _displayEntries.Count && IsGroupHeader(index)) index += step;
        if (index < 0 || index >= _displayEntries.Count) index = focused.Index - step;
        if ((uint)index >= (uint)_displayEntries.Count || IsGroupHeader(index)) return;
        focused.Selected = false;
        Items[index].Focused = true;
        Items[index].Selected = true;
        Items[index].EnsureVisible();
    }

    private void DrawVirtualGroupHeader(DrawListViewItemEventArgs e)
    {
        var bounds = new Rectangle(0, e.Bounds.Top, ClientSize.Width, e.Bounds.Height);
        e.Graphics.FillRectangle(GdiResourceCache.GetSolid(ThemeManager.Surface), bounds);
        using var font = new Font(Font, FontStyle.Bold);
        TextRenderer.DrawText(e.Graphics, _displayEntries[e.ItemIndex].GroupHeader, font,
            Rectangle.Inflate(bounds, -LogicalToDeviceUnits(8), 0), ThemeManager.Text,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        e.Graphics.DrawLine(GdiResourceCache.GetPen(ThemeManager.Border), 0, bounds.Bottom - 1, bounds.Right, bounds.Bottom - 1);
    }
}
