namespace MultiExplorer;

/// <summary>Native tab navigation with the application's light/dark canvas.</summary>
internal sealed class SettingsTabControl : TabControl
{
    internal SettingsTabControl()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        // WinForms skips assigning the native font for UserPaint controls.
        // Let TabControl initialize it normally so native header bounds match
        // the font we draw, including after a handle recreation or DPI change.
        SetStyle(ControlStyles.UserPaint, false);
        try { base.OnHandleCreated(e); }
        finally { SetStyle(ControlStyles.UserPaint, true); }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(ThemeManager.Background);
        using var border = new Pen(ThemeManager.Border);
        Rectangle page = DisplayRectangle;
        page.Inflate(1, 1);
        e.Graphics.DrawRectangle(border, page);
        for (int index = 0; index < TabCount; index++)
        {
            Rectangle bounds = GetTabRect(index);
            bool selected = index == SelectedIndex;
            using var background = new SolidBrush(selected
                ? ThemeManager.Surface : ThemeManager.Background);
            e.Graphics.FillRectangle(background, bounds);
            TextRenderer.DrawText(e.Graphics, TabPages[index].Text, Font, bounds,
                ThemeManager.Text, TextFormatFlags.HorizontalCenter
                    | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            if (selected)
            {
                int thickness = Math.Max(2, 2 * DeviceDpi / 96);
                using var accent = new SolidBrush(ThemeManager.Accent);
                e.Graphics.FillRectangle(accent, bounds.Left, bounds.Bottom - thickness,
                    bounds.Width, thickness);
                if (Focused && ShowFocusCues)
                {
                    bounds.Inflate(-4 * DeviceDpi / 96, -4 * DeviceDpi / 96);
                    ControlPaint.DrawFocusRectangle(e.Graphics, bounds,
                        ThemeManager.Text, ThemeManager.Surface);
                }
            }
        }
        base.OnPaint(e);
    }

    protected override void OnSelectedIndexChanged(EventArgs e)
    {
        base.OnSelectedIndexChanged(e);
        Invalidate();
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        Invalidate();
    }

}
