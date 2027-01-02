using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace MultiExplorer;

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

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool Borderless { get; init; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool UseSurfaceBackground { get; init; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal float CornerRadius { get; init; } = 6f;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal ArrowDirection? ChevronDirection { get; init; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool UseLightPalette { get; set; }
    /// <summary>Paints the button with the danger fill for irreversible actions.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool Destructive { get; init; }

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

    protected override void OnPaint(PaintEventArgs e)
    {
        Color outside = Parent?.BackColor ?? ThemeManager.Background;
        e.Graphics.Clear(outside);
        if (ClientSize.Width < 3 || ClientSize.Height < 3) return;

        float scale = DeviceDpi / 96f;
        float borderWidth = scale;
        float inset = borderWidth / 2f;
        var bounds = new RectangleF(
            inset,
            inset,
            Math.Max(1f, ClientSize.Width - borderWidth),
            Math.Max(1f, ClientSize.Height - borderWidth));
        if (Borderless && UseSurfaceBackground) bounds = ClientRectangle;
        float radius = CornerRadius * scale;

        using GraphicsPath path = CreateRoundedPath(bounds, radius);
        SmoothingMode previousMode = e.Graphics.SmoothingMode;
        PixelOffsetMode previousOffset = e.Graphics.PixelOffsetMode;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        // Align the path to pixel edges so a 1px outline stays one pixel wide
        // instead of blending across two.
        e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;

        bool highContrast = SystemInformation.HighContrast;
        bool dark = !UseLightPalette && ThemeManager.IsDark && !highContrast;
        Color surface = UseLightPalette ? Color.FromArgb(250, 250, 250) : ThemeManager.Surface;
        Color muted = UseLightPalette ? Color.FromArgb(96, 96, 96) : ThemeManager.MutedText;
        Color fill = !Enabled ? UseSurfaceBackground ? surface : Borderless || dark ? outside : surface
            : _pressed ? UseLightPalette ? Color.FromArgb(207, 207, 207) : ThemeManager.Pressed
            : _hovered ? UseLightPalette ? Color.FromArgb(224, 224, 224) : ThemeManager.Hover
            : UseSurfaceBackground ? surface : Borderless ? outside : BackColor;
        Color foreground = Enabled ? ForeColor
            : dark ? ThemeManager.DisabledText : muted;
        bool danger = Destructive && Enabled && !highContrast;
        if (danger)
        {
            fill = _pressed ? ThemeManager.DangerButtonPressed
                : _hovered ? ThemeManager.DangerButtonHover
                : ThemeManager.DangerButton;
            foreground = ThemeManager.DangerButtonText;
        }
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
            Color border = !Enabled ? dark ? Color.FromArgb(60, 60, 60) : muted
                : danger ? ThemeManager.DangerButtonPressed
                : _isDefault ? ThemeManager.DefaultButtonBorder
                : UseLightPalette ? Color.FromArgb(214, 214, 214) : ThemeManager.ButtonBorder;
            if (highContrast) border = Enabled ? SystemColors.ControlText : SystemColors.GrayText;
            using var pen = new Pen(border, borderWidth);
            e.Graphics.DrawPath(pen, path);
        }

        if (ChevronDirection is { } direction)
            DrawChevron(e.Graphics, direction, scale, foreground);

        e.Graphics.SmoothingMode = previousMode;
        e.Graphics.PixelOffsetMode = previousOffset;

        TextFormatFlags flags = TextFormatFlags.HorizontalCenter
                                | TextFormatFlags.VerticalCenter
                                | TextFormatFlags.SingleLine
                                | TextFormatFlags.EndEllipsis;
        if (!ShowKeyboardCues)
            flags |= TextFormatFlags.HidePrefix;
        if (ChevronDirection is null)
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
