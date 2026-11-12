namespace MultiExplorer;

/// <summary>A nonactivating copy of the header that follows a column drag.</summary>
internal sealed class ColumnHeaderDragWindow : Form
{
    internal static Color HeaderBackground => Color.FromArgb(188, 220, 244);
    private Rectangle _headerBounds;
    private string _caption = string.Empty;
    private Font _headerFont = SystemFonts.DefaultFont;
    private HorizontalAlignment _alignment;
    private bool? _sortAscending;
    private int _headerDpi = 96;

    internal ColumnHeaderDragWindow()
    {
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = HeaderBackground;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.UserPaint, true);
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams parameters = base.CreateParams;
            // Form.TopMost explicitly activates/focuses the form during Show(),
            // even with ShowWithoutActivation. Set the native z-order style
            // directly so showing this copy preserves the header's capture.
            parameters.ExStyle |= 0x08000000 /* WS_EX_NOACTIVATE */
                | 0x00000008 /* WS_EX_TOPMOST */ | 0x00000080 /* WS_EX_TOOLWINDOW */
                | 0x00000020 /* WS_EX_TRANSPARENT */;
            return parameters;
        }
    }

    internal void ShowHeader(Rectangle screenBounds, string text, Font font,
        HorizontalAlignment alignment, bool? sortAscending, int ownerDpi)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(font);
        if (screenBounds.Width <= 0 || screenBounds.Height <= 0) return;
        _headerBounds = screenBounds;
        _caption = text;
        _headerFont = font;
        _alignment = alignment;
        _sortAscending = sortAscending;
        _headerDpi = Math.Max(96, ownerDpi);
        Font = font;
        Bounds = screenBounds;
        if (!Visible) Show();
        // The popup's monitor can differ from the source window's monitor.
        // Keep this copy the same physical size and font as the source header.
        Font = _headerFont;
        Bounds = _headerBounds;
        Invalidate();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        Font = _headerFont;
        if (!_headerBounds.IsEmpty) Bounds = _headerBounds;
        Invalidate();
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x0084 /* WM_NCHITTEST */)
        {
            message.Result = (IntPtr)(-1); // HTTRANSPARENT: header retains mouse input.
            return;
        }
        if (message.Msg == 0x0021 /* WM_MOUSEACTIVATE */)
        {
            message.Result = (IntPtr)3; // MA_NOACTIVATE
            return;
        }
        base.WndProc(ref message);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        PaintHeader(e.Graphics, ClientRectangle, _caption, _headerFont,
            _alignment, _sortAscending, _headerDpi);
    }

    internal static void PaintHeader(Graphics graphics, Rectangle bounds, string text,
        Font font, HorizontalAlignment alignment, bool? sortAscending, int dpi)
    {
        ArgumentNullException.ThrowIfNull(graphics);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(font);
        int Scale(int value) => Math.Max(1, (int)Math.Round(value * Math.Max(96, dpi) / 96f));
        using var background = new SolidBrush(HeaderBackground);
        graphics.FillRectangle(background, bounds);
        Rectangle textBounds = Rectangle.Inflate(bounds, -Scale(6), 0);
        Color foreground = Color.FromArgb(45, 66, 86);
        if (sortAscending is { } ascending)
        {
            int halfWidth = Scale(4);
            int halfHeight = Scale(2);
            int centerX = bounds.Right - Scale(12);
            int centerY = bounds.Top + bounds.Height / 2;
            Point[] points = ascending
                ? [new(centerX, centerY - halfHeight),
                   new(centerX - halfWidth, centerY + halfHeight),
                   new(centerX + halfWidth, centerY + halfHeight)]
                : [new(centerX - halfWidth, centerY - halfHeight),
                   new(centerX + halfWidth, centerY - halfHeight),
                   new(centerX, centerY + halfHeight)];
            using var arrow = new SolidBrush(foreground);
            graphics.FillPolygon(arrow, points);
            textBounds.Width = Math.Max(0, textBounds.Width - Scale(14));
        }
        TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine
            | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        flags |= alignment switch
        {
            HorizontalAlignment.Right => TextFormatFlags.Right,
            HorizontalAlignment.Center => TextFormatFlags.HorizontalCenter,
            _ => TextFormatFlags.Left,
        };
        if (textBounds.Width > 0)
            TextRenderer.DrawText(graphics, text, font, textBounds, foreground, flags);
    }
}
