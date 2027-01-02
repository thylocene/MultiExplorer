using System;
using System.Drawing;
using System.Windows.Forms;

namespace MultiExplorer;

/// <summary>
/// A thin vertical bar that separates the two explorer panels.
/// Supports dragging to resize and clicking arrow buttons to collapse/expand panels.
///
/// Visibility rules when a panel is collapsed:
///   Left collapsed  → only the left  (expand) arrow is shown.
///   Right collapsed → only the right (expand) arrow is shown.
///   Both expanded   → both arrows shown.
/// </summary>
internal sealed class SplitterBar : Control
{
    public const int BarWidth = 14;

    private const int BtnHalfH = 10;
    private const int BtnGap   = 6;

    private readonly ToolTip _tooltip = new ThemedToolTip { AutomaticDelay = 400, ReshowDelay = 200 };

    private bool _dragging;
    private int  _startScreenX;
    private int  _startBarLeft;
    private bool _leftHot;
    private bool _rightHot;

    private Rectangle _leftBtnRect;
    private Rectangle _rightBtnRect;

    /// <summary>When true the left arrow draws as ► (expand) rather than ◄ (collapse).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool LeftCollapsed  { get; set; }

    /// <summary>When true the right arrow draws as ◄ (expand) rather than ► (collapse).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool RightCollapsed { get; set; }

    // The left  button is only shown when the right panel is not collapsed.
    // The right button is only shown when the left  panel is not collapsed.
    private bool LeftBtnVisible  => !RightCollapsed;
    private bool RightBtnVisible => !LeftCollapsed;

    public event EventHandler?      CollapseLeftClicked;
    public event EventHandler?      CollapseRightClicked;

    /// <summary>Fired continuously during a drag; argument is the desired new Left of this bar in parent coords.</summary>
    public event EventHandler<int>? DragMoved;

    public SplitterBar()
    {
        TabIndex = 1;
        TabStop = true;
        AccessibleName = "Pane divider";
        AccessibleDescription = "Left and Right resize panes; Enter toggles the left pane; Space toggles the right pane.";
        Width  = BarWidth;
        Cursor = Cursors.SizeWE;
        SetStyle(ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw, true);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Left:
            case Keys.Right:
                DragMoved?.Invoke(this, Left + LogicalToDeviceUnits(keyData == Keys.Left ? -16 : 16));
                return true;
            case Keys.Enter when LeftBtnVisible:
                CollapseLeftClicked?.Invoke(this, EventArgs.Empty);
                return true;
            case Keys.Space when RightBtnVisible:
                CollapseRightClicked?.Invoke(this, EventArgs.Empty);
                return true;
            default:
                return base.ProcessCmdKey(ref msg, keyData);
        }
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

    // ── Layout ────────────────────────────────────────────────────────────────

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        int cy = Height / 2;
        _leftBtnRect  = new Rectangle(0, cy - BtnGap / 2 - BtnHalfH * 2, Width, BtnHalfH * 2);
        _rightBtnRect = new Rectangle(0, cy + BtnGap / 2,                  Width, BtnHalfH * 2);
    }

    // ── Paint ─────────────────────────────────────────────────────────────────

    protected override void OnPaint(PaintEventArgs e)
    {
        var g  = e.Graphics;
        int cx = Width / 2;
        int cy = Height / 2;

        g.Clear(ThemeManager.Background);

        // A quiet separator and a short grip keep the divider discoverable
        // without a full-height column of high-contrast dots.
        using (var separator = new Pen(ThemeManager.Border))
            g.DrawLine(separator, cx, 0, cx, Height - 1);
        using (var dot = new SolidBrush(ThemeManager.MutedText))
        {
            int start = cy - BtnGap / 2 - BtnHalfH * 2 - LogicalToDeviceUnits(22);
            for (int index = 0; index < 3; index++)
                g.FillRectangle(dot, cx - 1, start + LogicalToDeviceUnits(index * 5), 2, 2);
        }

        int upperCy = cy - BtnGap / 2 - BtnHalfH;
        int lowerCy = cy + BtnGap / 2 + BtnHalfH;

        if (LeftBtnVisible)
            DrawArrow(g, cx, upperCy, LeftCollapsed  ? ArrowDir.Right : ArrowDir.Left,  _leftHot);
        if (RightBtnVisible)
            DrawArrow(g, cx, lowerCy, RightCollapsed ? ArrowDir.Left  : ArrowDir.Right, _rightHot);
        if (Focused)
            ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -2, -2),
                ThemeManager.Text, BackColor);
    }

    private enum ArrowDir { Left, Right }

    private static void DrawArrow(Graphics g, int cx, int cy, ArrowDir dir, bool hot)
    {
        const int aw = 5;
        const int al = 4;

        if (hot)
        {
            using var bg = new SolidBrush(ThemeManager.Hover);
            g.FillRectangle(bg, cx - al - 3, cy - aw - 3, (al + 3) * 2, (aw + 3) * 2);
        }

        Point[] pts = dir == ArrowDir.Left
            ? new[] { new Point(cx - al, cy), new Point(cx + al, cy - aw), new Point(cx + al, cy + aw) }
            : new[] { new Point(cx + al, cy), new Point(cx - al, cy - aw), new Point(cx - al, cy + aw) };

        using var brush = new SolidBrush(hot ? ThemeManager.Text : ThemeManager.MutedText);
        g.FillPolygon(brush, pts);
    }

    // ── Mouse ─────────────────────────────────────────────────────────────────

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;

        if (LeftBtnVisible && _leftBtnRect.Contains(e.Location))
        {
            _tooltip.SetToolTip(this, "");
            CollapseLeftClicked?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (RightBtnVisible && _rightBtnRect.Contains(e.Location))
        {
            _tooltip.SetToolTip(this, "");
            CollapseRightClicked?.Invoke(this, EventArgs.Empty);
            return;
        }

        _dragging     = true;
        _startScreenX = Control.MousePosition.X;
        _startBarLeft = Left;
        Capture       = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);

        if (_dragging)
        {
            DragMoved?.Invoke(this, _startBarLeft + Control.MousePosition.X - _startScreenX);
            return;
        }

        bool lh = LeftBtnVisible  && _leftBtnRect.Contains(e.Location);
        bool rh = RightBtnVisible && _rightBtnRect.Contains(e.Location);

        if (lh != _leftHot || rh != _rightHot)
        {
            _leftHot  = lh;
            _rightHot = rh;
            Cursor    = lh || rh ? Cursors.Hand : Cursors.SizeWE;
            Invalidate();

            if (lh)
                _tooltip.SetToolTip(this, LeftCollapsed  ? "Expand left panel"  : "Collapse left panel");
            else if (rh)
                _tooltip.SetToolTip(this, RightCollapsed ? "Expand right panel" : "Collapse right panel");
            else
                _tooltip.SetToolTip(this, "");
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left && _dragging)
        {
            _dragging = false;
            Capture   = false;
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_leftHot || _rightHot)
        {
            _leftHot  = false;
            _rightHot = false;
            Cursor    = Cursors.SizeWE;
            _tooltip.SetToolTip(this, "");
            Invalidate();
        }
    }

    // ── Cleanup ───────────────────────────────────────────────────────────────

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _tooltip.Dispose();
        base.Dispose(disposing);
    }
}
