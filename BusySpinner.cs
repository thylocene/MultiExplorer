using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace MultiExplorer;

/// <summary>An animated loading ring that sleeps whenever it cannot be seen.</summary>
internal sealed class BusySpinner : Control
{
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 40 };
    private readonly Pen _trackPen = new(Color.FromArgb(220, 231, 243));
    private readonly Pen _arcPen = new(Color.FromArgb(0, 103, 192))
        { StartCap = LineCap.Round, EndCap = LineCap.Round };
    private bool _active;
    private int _phase;

    internal BusySpinner()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        TabStop = false;
        AccessibleRole = AccessibleRole.Animation;
        AccessibleName = "Loading preview";
        _timer.Tick += new EventHandler(OnTick);
    }

    protected override Size DefaultSize => new(72, 72);

    [DefaultValue(false)]
    public bool Active
    {
        get => _active;
        set
        {
            if (_active == value) return;
            _active = value;
            UpdateTimer();
            Invalidate();
        }
    }

    private void UpdateTimer() => _timer.Enabled = _active && Visible && IsHandleCreated && !DesignMode;
    private void OnTick(object? sender, EventArgs e) { _phase = (_phase + 12) % 360; Invalidate(); }
    protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); UpdateTimer(); }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); UpdateTimer(); }
    protected override void OnHandleDestroyed(EventArgs e) { _timer.Stop(); base.OnHandleDestroyed(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (!_active) return;
        float size = Math.Min(ClientSize.Width, ClientSize.Height);
        float stroke = Math.Max(2, size / 12);
        float diameter = size - stroke * 2;
        if (diameter <= 0) return;
        var bounds = new RectangleF((ClientSize.Width - diameter) / 2,
            (ClientSize.Height - diameter) / 2, diameter, diameter);
        _trackPen.Width = stroke;
        _arcPen.Width = stroke;
        bool darkSurface = BackColor.GetBrightness() < .5F;
        _trackPen.Color = darkSurface ? ThemeManager.Border : Color.FromArgb(220, 231, 243);
        _arcPen.Color = darkSurface ? ThemeManager.AccentText : Color.FromArgb(0, 103, 192);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.DrawEllipse(_trackPen, bounds);
        float sweep = 110 + 50 * (float)Math.Sin(_phase * Math.PI / 180);
        e.Graphics.DrawArc(_arcPen, bounds, _phase - 90, sweep);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _timer.Dispose(); _trackPen.Dispose(); _arcPen.Dispose(); }
        base.Dispose(disposing);
    }
}
