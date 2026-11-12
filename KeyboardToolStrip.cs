namespace MultiExplorer;

/// <summary>A toolbar whose buttons participate in the window's Tab sequence.</summary>
public class KeyboardToolStrip : ToolStrip
{
    public KeyboardToolStrip()
    {
        TabStop = true;
        AccessibleRole = AccessibleRole.ToolBar;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        // ToolStrip mouse input normally leaves focus in the previous control.
        // Enter the owning pane before a button runs or a dropdown opens.
        Focus();
        base.OnMouseDown(e);
    }

    protected override void Select(bool directed, bool forward)
    {
        base.Select(directed, forward);
        if (directed)
        {
            ToolStripItem[] items = GetTabItems();
            if (items.Length > 0)
                items[forward ? 0 : ^1].Select();
        }
    }

    protected override bool ProcessDialogKey(Keys keyData)
    {
        if (keyData is Keys.Tab or (Keys.Tab | Keys.Shift))
        {
            bool forward = keyData == Keys.Tab;
            ToolStripItem[] items = GetTabItems();
            int selected = Array.FindIndex(items, item => item.Selected);
            int next = selected < 0 ? (forward ? 0 : items.Length - 1)
                : selected + (forward ? 1 : -1);
            if (next >= 0 && next < items.Length)
            {
                items[next].Select();
                Invalidate();
                return true;
            }

            return FindForm()?.SelectNextControl(this, forward,
                tabStopOnly: true, nested: true, wrap: true) == true;
        }

        return base.ProcessDialogKey(keyData);
    }

    private ToolStripItem[] GetTabItems() => Items.Cast<ToolStripItem>()
        .Append(OverflowButton)
        .Where(item => item.Available && item.Visible && item.Enabled && item.CanSelect
            && (item.Placement == ToolStripItemPlacement.Main || item == OverflowButton))
        .OrderBy(item => RightToLeft == RightToLeft.Yes ? -item.Bounds.Left : item.Bounds.Left)
        .ToArray();

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (!Focused) return;
        ToolStripItem? selected = GetTabItems().FirstOrDefault(item => item.Selected);
        if (selected is null) return;
        int inset = LogicalToDeviceUnits(3);
        Rectangle bounds = Rectangle.Inflate(selected.Bounds, -inset, -inset);
        if (bounds.Width > 0 && bounds.Height > 0)
            ControlPaint.DrawFocusRectangle(e.Graphics, bounds, ForeColor, BackColor);
    }
}
