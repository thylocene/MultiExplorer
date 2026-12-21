namespace MultiExplorer;

internal sealed class ThemedProgressBar : ProgressBar
{
    private readonly System.Windows.Forms.Timer _animation = new() { Interval = 33 };
    private bool _disposing;

    internal ThemedProgressBar()
    {
        _animation.Tick += (_, _) => Invalidate();
        ApplyTheme();
    }

    internal void ApplyTheme()
    {
        if (_disposing || IsDisposed || Disposing) return;
        bool custom = ThemeManager.IsDark && !SystemInformation.HighContrast;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, custom);
        if (_animation is not null)
            _animation.Enabled = custom && IsHandleCreated && Visible && Enabled
                && Style == ProgressBarStyle.Marquee && MarqueeAnimationSpeed > 0;
        Invalidate();
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); ApplyTheme(); }
    protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); ApplyTheme(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); ApplyTheme(); }
    protected override void OnStyleChanged(EventArgs e) { base.OnStyleChanged(e); ApplyTheme(); }

    protected override void WndProc(ref Message message)
    {
        base.WndProc(ref message);
        // ProgressBar sends this when its marquee speed changes without
        // changing Style or Visible. Refresh the custom animation as well.
        if (message.Msg == 0x040A /* PBM_SETMARQUEE */) ApplyTheme();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (!ThemeManager.IsDark || SystemInformation.HighContrast) return;
        e.Graphics.Clear(ThemeManager.Surface);
        Rectangle inner = Rectangle.Inflate(ClientRectangle, -1, -1);
        if (inner.Width <= 0 || inner.Height <= 0) return;
        Rectangle fill;
        if (Style == ProgressBarStyle.Marquee)
        {
            int width = Math.Max(1, inner.Width / 4);
            int offset = (int)(Environment.TickCount64 / Math.Max(16, MarqueeAnimationSpeed / 4) % (inner.Width + width));
            fill = new(inner.Left + offset - width, inner.Top, width, inner.Height);
            fill.Intersect(inner);
        }
        else
        {
            double fraction = (Value - (double)Minimum) / Math.Max(1, Maximum - (double)Minimum);
            int width = (int)Math.Round(inner.Width * fraction);
            fill = new(RightToLeft == RightToLeft.Yes ? inner.Right - width : inner.Left, inner.Top, width, inner.Height);
        }
        using (var brush = new SolidBrush(Enabled ? ThemeManager.Accent : ThemeManager.DisabledText))
            if (fill.Width > 0 && fill.Height > 0) e.Graphics.FillRectangle(brush, fill);
        using var border = new Pen(ThemeManager.Border);
        e.Graphics.DrawRectangle(border, 0, 0, Math.Max(0, Width - 1), Math.Max(0, Height - 1));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _disposing = true;
            _animation.Dispose();
        }
        base.Dispose(disposing);
    }
}
