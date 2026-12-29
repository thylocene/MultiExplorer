using System.Drawing;
using System.ComponentModel;
using System.Windows.Forms;

namespace MultiExplorer;

// The native marquee ignores BackColor with visual styles enabled. Draw its
// indeterminate track here so scanning and waiting also respect the app theme.
internal sealed class OperationPreparationProgress : Control
{
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 30 };
    private int _animationSpeed = 30;
    private long _animationStarted = Environment.TickCount64;

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal int MarqueeAnimationSpeed
    {
        get => _animationSpeed;
        set
        {
            if (_animationSpeed == value) return;
            _animationSpeed = value;
            UpdateAnimation();
            Invalidate();
        }
    }

    internal OperationPreparationProgress()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        AccessibleRole = AccessibleRole.ProgressBar;
        TabStop = false;
        _timer.Tick += (_, _) => Invalidate();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        UpdateAnimation();
    }

    private void UpdateAnimation()
    {
        bool animate = Visible && _animationSpeed > 0;
        if (animate && !_timer.Enabled) _animationStarted = Environment.TickCount64;
        _timer.Enabled = animate;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Rectangle bounds = ClientRectangle;
        if (bounds.Width < 3 || bounds.Height < 3) return;
        bounds.Width--;
        bounds.Height--;
        using var track = new SolidBrush(ThemeManager.Surface);
        e.Graphics.FillRectangle(track, bounds);
        if (_animationSpeed > 0)
        {
            int bandWidth = Math.Max(1, bounds.Width / 4);
            double fraction = (Environment.TickCount64 - _animationStarted) % 1800 / 1800D;
            int left = (int)((bounds.Width + bandWidth) * fraction) - bandWidth;
            Rectangle band = Rectangle.Intersect(Rectangle.Inflate(bounds, -1, -1),
                new Rectangle(left, 1, bandWidth, bounds.Height - 1));
            if (!band.IsEmpty)
            {
                using var fill = new SolidBrush(ThemeManager.Accent);
                e.Graphics.FillRectangle(fill, band);
            }
        }
        using var border = new Pen(ThemeManager.Border);
        e.Graphics.DrawRectangle(border, bounds);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }
}

internal sealed class OperationDetailsSeparator : Control
{
    protected override void OnPaint(PaintEventArgs e)
    {
        using var brush = new SolidBrush(ThemeManager.Border);
        e.Graphics.FillRectangle(brush, ClientRectangle);
    }
}
