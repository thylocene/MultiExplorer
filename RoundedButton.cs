using System.Drawing;
using System.Drawing.Drawing2D;
using System.ComponentModel;
using System.Windows.Forms;

namespace MultiExplorer;

internal enum StatusGlyph { ZoomOut, ZoomIn, Copy, Info, Background }

/// <summary>
/// A DPI-aware push button whose fill and border are drawn as one anti-aliased
/// shape. Fully owning the paint avoids the uneven default-button frame produced
/// when a native rectangular button is clipped to a rounded region.
/// </summary>
internal sealed class RoundedButton : Button
{
    private bool _hovered;
    private bool _pressed;
    private bool _isDefault;
    private bool _useDangerBackground;

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool Borderless { get; init; }
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool UseSurfaceBackground { get; init; }
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool UseMetadataPanelBackground { get; init; }
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal float CornerRadius { get; init; } = 6f;
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal ArrowDirection? ChevronDirection { get; init; }
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal StatusGlyph? Glyph { get; set; }
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool UseLightPalette { get; set; }
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool UseDangerBackground
    {
        get => _useDangerBackground;
        set
        {
            if (_useDangerBackground == value) return;
            _useDangerBackground = value;
            Invalidate();
        }
    }

    internal RoundedButton()
    {
        SetStyle(ControlStyles.UserPaint
                 | ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.ResizeRedraw, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
    }

    public override void NotifyDefault(bool value)
    {
        base.NotifyDefault(value);
        if (_isDefault == value) return;
        _isDefault = value;
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hovered = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hovered = false;
        _pressed = false;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left)
        {
            _pressed = true;
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_pressed)
        {
            _pressed = false;
            Invalidate();
        }
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        _hovered = false;
        _pressed = false;
        Invalidate();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (Borderless && UseSurfaceBackground)
            ApplyRoundedRegion();
    }

    private void ApplyRoundedRegion()
    {
        if (ClientSize.Width < 3 || ClientSize.Height < 3)
            return;
        float scale = DeviceDpi / 96f;
        using GraphicsPath path = CreateRoundedPath(
            new RectangleF(0, 0, ClientSize.Width - 1, ClientSize.Height - 1),
            CornerRadius * scale);
        Region? previous = Region;
        Region = new Region(path);
        previous?.Dispose();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Color outside = Parent?.BackColor ?? ThemeManager.Background;
        e.Graphics.Clear(outside);
        if (ClientSize.Width < 3 || ClientSize.Height < 3) return;

        float scale = DeviceDpi / 96f;
        bool highContrast = SystemInformation.HighContrast;
        float borderWidth = (_isDefault && highContrast ? 2f : 1f) * scale;
        float inset = borderWidth / 2f;
        var bounds = new RectangleF(
            inset,
            inset,
            Math.Max(1f, ClientSize.Width - 1f - borderWidth),
            Math.Max(1f, ClientSize.Height - 1f - borderWidth));
        if (Borderless && UseSurfaceBackground) bounds = ClientRectangle;
        float radius = CornerRadius * scale;

        using GraphicsPath path = CreateRoundedPath(bounds, radius);
        SmoothingMode previousMode = e.Graphics.SmoothingMode;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

        bool dark = !UseLightPalette && ThemeManager.IsDark && !highContrast;
        bool danger = UseDangerBackground && !highContrast;
        Color surface = UseLightPalette ? Color.FromArgb(250, 250, 250) : ThemeManager.Surface;
        Color muted = UseLightPalette ? Color.FromArgb(96, 96, 96) : ThemeManager.MutedText;
        Color metadataSurface = dark
            ? Color.FromArgb(20, 24, 24, 24)
            : Color.FromArgb(230, 250, 250, 250);
        Color fill = !Enabled
            ? danger ? ThemeManager.DangerBackgroundDisabled
                : UseSurfaceBackground || UseMetadataPanelBackground ? metadataSurface : Borderless || dark ? outside : surface
            : danger ? _pressed ? ThemeManager.DangerBackgroundPressed
                : _hovered ? ThemeManager.DangerBackgroundHover
                : ThemeManager.DangerBackground
            : _pressed ? UseLightPalette ? Color.FromArgb(207, 207, 207) : ThemeManager.Pressed
            : _hovered ? UseLightPalette ? Color.FromArgb(224, 224, 224) : ThemeManager.Hover
            : UseMetadataPanelBackground ? metadataSurface
            : UseSurfaceBackground ? surface : Borderless ? outside : BackColor;
        Color foreground = Enabled
            ? danger ? ThemeManager.DangerForeground : ForeColor
            : danger ? ThemeManager.DangerForegroundDisabled
                : dark ? ThemeManager.DisabledText : muted;
        if (highContrast)
        {
            bool highlighted = Enabled && (_hovered || _pressed);
            fill = highlighted ? SystemColors.Highlight : SystemColors.Control;
            foreground = !Enabled ? SystemColors.GrayText
                : highlighted ? SystemColors.HighlightText : SystemColors.ControlText;
        }
        using (var brush = new SolidBrush(fill))
            e.Graphics.FillPath(brush, path);

        if (!Borderless)
        {
            Color border = !Enabled
                ? danger ? ThemeManager.DangerBorderDisabled
                    : UseLightPalette ? ThemeManager.LightButtonBorderDisabled : ThemeManager.ButtonBorderDisabled
                : danger ? ThemeManager.DangerBorder
                : _isDefault ? ThemeManager.ButtonBorderDefault
                : UseLightPalette ? ThemeManager.LightButtonBorder : ThemeManager.ButtonBorder;
            if (highContrast) border = Enabled ? SystemColors.ControlText : SystemColors.GrayText;
            using var pen = new Pen(border, borderWidth);
            e.Graphics.DrawPath(pen, path);
        }

        if (ChevronDirection is { } direction)
            DrawChevron(e.Graphics, direction, scale, foreground);

        e.Graphics.SmoothingMode = previousMode;

        TextFormatFlags flags = TextFormatFlags.HorizontalCenter
                                | TextFormatFlags.VerticalCenter
                                | TextFormatFlags.SingleLine
                                | TextFormatFlags.EndEllipsis;
        if (!ShowKeyboardCues)
            flags |= TextFormatFlags.HidePrefix;
        if (Glyph is { } glyph)
            DrawStatusGlyph(e.Graphics, glyph, scale, foreground);
        else if (ChevronDirection is null)
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle,
                foreground, flags);

        if (Focused && ShowFocusCues)
        {
            int focusInset = Math.Max(3, (int)Math.Ceiling(4f * scale));
            var focusBounds = Rectangle.Inflate(ClientRectangle,
                -focusInset, -focusInset);
            if (focusBounds.Width > 0 && focusBounds.Height > 0)
                ControlPaint.DrawFocusRectangle(e.Graphics, focusBounds, foreground, fill);
        }
    }

    private void DrawChevron(Graphics graphics, ArrowDirection direction, float scale, Color foreground)
    {
        float x = ClientSize.Width / 2f;
        float y = ClientSize.Height / 2f;
        float halfWidth = 3f * scale;
        float halfHeight = 6f * scale;
        PointF[] points = direction switch
        {
            ArrowDirection.Left => [new(x + halfWidth, y - halfHeight),
                new(x - halfWidth, y), new(x + halfWidth, y + halfHeight)],
            ArrowDirection.Right => [new(x - halfWidth, y - halfHeight),
                new(x + halfWidth, y), new(x - halfWidth, y + halfHeight)],
            ArrowDirection.Up => [new(x - halfHeight, y + halfWidth),
                new(x, y - halfWidth), new(x + halfHeight, y + halfWidth)],
            _ => [new(x - halfHeight, y - halfWidth),
                new(x, y + halfWidth), new(x + halfHeight, y - halfWidth)],
        };
        using var pen = new Pen(foreground, 1.6f * scale)
        {
            StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round,
        };
        graphics.DrawLines(pen, points);
    }

    private void DrawStatusGlyph(Graphics graphics, StatusGlyph glyph, float scale, Color foreground)
    {
        GraphicsState saved = graphics.Save();
        try
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float cx = ClientSize.Width / 2f;
            float cy = ClientSize.Height / 2f;
            float penWidth = Math.Max(1.3f, 1.5f * scale);
            using var pen = new Pen(foreground, penWidth)
            {
                StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round,
            };
            switch (glyph)
            {
                case StatusGlyph.ZoomOut:
                case StatusGlyph.ZoomIn:
                {
                    float radius = 4.6f * scale;
                    var lens = new RectangleF(cx - radius - 1.2f * scale, cy - radius - 1.2f * scale,
                        radius * 2f, radius * 2f);
                    graphics.DrawEllipse(pen, lens.X, lens.Y, lens.Width - 0.5f, lens.Height - 0.5f);
                    graphics.DrawLine(pen,
                        new PointF(lens.Right - 1.1f * scale, lens.Bottom - 1.1f * scale),
                        new PointF(cx + 5.4f * scale, cy + 5.4f * scale));
                    float lx = lens.Left + lens.Width / 2f, ly = lens.Top + lens.Height / 2f;
                    float arm = 2.2f * scale;
                    graphics.DrawLine(pen, lx - arm, ly, lx + arm, ly);
                    if (glyph == StatusGlyph.ZoomIn)
                        graphics.DrawLine(pen, lx, ly - arm, lx, ly + arm);
                    break;
                }
                case StatusGlyph.Copy:
                {
                    float size = 7.2f * scale;
                    using var back = new SolidBrush(Parent?.BackColor ?? ThemeManager.Window);
                    var backRect = new RectangleF(cx - size / 2f + 1.6f * scale,
                        cy - size / 2f - 1.6f * scale, size, size);
                    graphics.FillRectangle(back, backRect);
                    graphics.DrawRectangle(pen, backRect.X, backRect.Y, backRect.Width, backRect.Height);
                    var frontRect = new RectangleF(cx - size / 2f - 1.6f * scale,
                        cy - size / 2f + 1.6f * scale, size, size);
                    graphics.FillRectangle(back, frontRect);
                    graphics.DrawRectangle(pen, frontRect.X, frontRect.Y, frontRect.Width, frontRect.Height);
                    break;
                }
                case StatusGlyph.Info:
                {
                    float diameter = 11f * scale;
                    var circle = new RectangleF(cx - diameter / 2f, cy - diameter / 2f, diameter, diameter);
                    graphics.DrawEllipse(pen, circle.X, circle.Y, circle.Width - 0.5f, circle.Height - 0.5f);
                    using var dot = new SolidBrush(foreground);
                    float dotSize = 1.5f * scale;
                    graphics.FillEllipse(dot, cx - dotSize / 2f, cy - 3.1f * scale, dotSize, dotSize);
                    graphics.DrawLine(pen, cx, cy - 1.2f * scale, cx, cy + 3.1f * scale);
                    break;
                }
                case StatusGlyph.Background:
                {
                    float diameter = 11f * scale;
                    var circle = new RectangleF(cx - diameter / 2f, cy - diameter / 2f, diameter, diameter);
                    using (var brush = new SolidBrush(foreground))
                        graphics.FillEllipse(brush, circle.X, circle.Y, circle.Width, circle.Height);
                    using var inner = new SolidBrush(Parent?.BackColor ?? ThemeManager.Window);
                    var half = new RectangleF(circle.X, circle.Y, circle.Width / 2f, circle.Height);
                    graphics.FillRectangle(inner, half);
                    graphics.DrawEllipse(pen, circle.X, circle.Y, circle.Width - 0.5f, circle.Height - 0.5f);
                    break;
                }
            }
        }
        finally { graphics.Restore(saved); }
    }

    private static GraphicsPath CreateRoundedPath(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        if (radius <= 0)
        {
            path.AddRectangle(bounds);
            return path;
        }
        float diameter = Math.Min(radius * 2f, Math.Min(bounds.Width, bounds.Height));
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter,
            diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}
