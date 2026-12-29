using System.Drawing.Drawing2D;
using System.ComponentModel;
using System.Windows.Forms;

namespace MultiExplorer;

/// <summary>DPI-aware owner-drawn slider with a round, radio-style thumb.</summary>
internal sealed class ZoomTrackBar : Control
{
    private int _minimum = 10;
    private int _maximum = 800;
    private int _value = 100;
    private bool _dragging;
    private bool _hovered;
    private bool _pressed;

    internal event EventHandler? ValueChanged;

    internal ZoomTrackBar()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                 | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw
                 | ControlStyles.Selectable | ControlStyles.SupportsTransparentBackColor, true);
        AccessibleRole = AccessibleRole.Slider;
        Cursor = Cursors.Hand;
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal int Minimum
    {
        get => _minimum;
        set
        {
            if (_minimum == value) return;
            _minimum = value;
            if (_maximum < _minimum) _maximum = _minimum;
            Value = _value;
            Invalidate();
        }
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal int Maximum
    {
        get => _maximum;
        set
        {
            if (_maximum == value) return;
            _maximum = value;
            if (_minimum > _maximum) _minimum = _maximum;
            Value = _value;
            Invalidate();
        }
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal int Value
    {
        get => _value;
        set
        {
            int clamped = Math.Clamp(value, _minimum, _maximum);
            if (_value == clamped) return;
            _value = clamped;
            Invalidate();
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        Focus();
        _dragging = true;
        _pressed = true;
        Capture = true;
        SetValueFromPoint(e.Location);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging)
        {
            SetValueFromPoint(e.Location);
            return;
        }
        if (_hovered != ClientRectangle.Contains(e.Location))
        {
            _hovered = !_hovered;
            Invalidate();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!_dragging) return;
        _dragging = false;
        _pressed = false;
        Capture = false;
        Invalidate();
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (_dragging && !Capture)
        {
            _dragging = false;
            _pressed = false;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hovered = false;
        Invalidate();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        int step = Math.Max(1, (int)Math.Round((_maximum - _minimum) / 79d));
        int next = e.KeyCode switch
        {
            Keys.Left or Keys.Down => Value - step,
            Keys.Right or Keys.Up => Value + step,
            Keys.PageDown => Value - step * 10,
            Keys.PageUp => Value + step * 10,
            Keys.Home => _minimum,
            Keys.End => _maximum,
            _ => Value,
        };
        if (next == Value) return;
        Value = next;
        e.Handled = true;
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        _dragging = _pressed = _hovered = false;
        Invalidate();
    }

    private void SetValueFromPoint(Point point)
    {
        float scale = DeviceDpi / 96f;
        float radius = 8f * scale;
        float left = radius + 2f * scale;
        float right = ClientSize.Width - radius - 2f * scale;
        if (right <= left) return;
        double ratio = Math.Clamp((point.X - left) / (right - left), 0d, 1d);
        Value = (int)Math.Round(_minimum + ratio * (_maximum - _minimum));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Graphics graphics = e.Graphics;
        Color background = Parent?.BackColor ?? ThemeManager.Window;
        using (var brush = new SolidBrush(background)) graphics.FillRectangle(brush, ClientRectangle);
        if (ClientSize.Width < 10 || ClientSize.Height < 10) return;

        float scale = DeviceDpi / 96f;
        bool dark = ThemeManager.IsDark;
        bool enabled = Enabled;
        bool highContrast = SystemInformation.HighContrast;
        Color accent = highContrast ? SystemColors.Highlight : ThemeManager.Accent;
        Color track = highContrast ? SystemColors.GrayText : dark ? Color.FromArgb(92, 92, 92) : Color.FromArgb(208, 208, 208);
        Color border = !enabled ? highContrast ? SystemColors.GrayText : ThemeManager.DisabledText
            : highContrast ? SystemColors.ControlText : accent;
        Color surface = highContrast ? SystemColors.Control : dark ? ThemeManager.Window : Color.White;

        float radius = 8f * scale;
        float left = radius + 2f * scale;
        float right = ClientSize.Width - radius - 2f * scale;
        float y = ClientSize.Height / 2f;
        double ratio = _maximum > _minimum
            ? (double)(_value - _minimum) / (_maximum - _minimum) : 0d;
        float cx = left + (float)(ratio * Math.Max(0f, right - left));

        GraphicsState saved = graphics.Save();
        try
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float width = Math.Max(3f, 4f * scale);
            using (var basePen = new Pen(track, width) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                graphics.DrawLine(basePen, left, y, right, y);
            if (enabled && cx > left)
            {
                using var fillPen = new Pen(accent, width) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                graphics.DrawLine(fillPen, left, y, cx, y);
            }
            var circle = new RectangleF(cx - radius, y - radius, radius * 2f, radius * 2f);
            bool active = enabled && (_pressed || _hovered);
            Color fill = !enabled ? surface : active ? accent : surface;
            Color dot = !enabled ? border : active ? surface : accent;
            using (var brush = new SolidBrush(fill)) graphics.FillEllipse(brush, circle);
            using (var pen = new Pen(border, Math.Max(1.4f, 1.6f * scale)))
                graphics.DrawEllipse(pen, circle.X, circle.Y, circle.Width - 1f, circle.Height - 1f);
            float dotSize = radius * 0.72f;
            using (var brush = new SolidBrush(dot))
                graphics.FillEllipse(brush, cx - dotSize / 2f, y - dotSize / 2f, dotSize, dotSize);
        }
        finally { graphics.Restore(saved); }

        if (Focused && ShowFocusCues)
        {
            var focus = Rectangle.Inflate(ClientRectangle, -2, -2);
            if (focus.Width > 0 && focus.Height > 0)
                ControlPaint.DrawFocusRectangle(graphics, focus);
        }
    }
}
