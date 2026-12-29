using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace MultiExplorer;

internal sealed class TabDropRequestedEventArgs(
    TabBar source, int sourceIndex, int targetIndex, bool copy) : EventArgs
{
    internal TabBar Source { get; } = source;
    internal int SourceIndex { get; } = sourceIndex;
    internal int TargetIndex { get; } = targetIndex;
    internal bool Copy { get; } = copy;
}

internal sealed class FolderTabDropRequestedEventArgs(
    IReadOnlyList<string> paths, int targetIndex) : EventArgs
{
    internal IReadOnlyList<string> Paths { get; } = paths;
    internal int TargetIndex { get; } = targetIndex;
}

public sealed partial class TabBar : UserControl, ISmoothWheelTarget
{
    private const string TabDragFormat = "MultiExplorer.TabDrag";
    private const int DragKeyStateControl = 0x0008;
    private static volatile TabBar? s_dragSource;
    private static int s_dragSourceIndex = -1;
    private static bool s_tabDropHandled;
    internal static bool IsTabDragInProgress => s_dragSource is not null;
    private static readonly Lazy<IntPtr> s_copyDragCursor = new(() =>
    {
        // OLE's copy-drag cursor is the standard arrow with a plus badge.
        IntPtr ole32 = NativeMethods.GetModuleHandleW("ole32.dll");
        IntPtr cursor = ole32 == IntPtr.Zero
            ? IntPtr.Zero
            : NativeMethods.LoadCursor(ole32, new IntPtr(6));
        return cursor == IntPtr.Zero ? Cursors.Arrow.Handle : cursor;
    });

    // Logical (96-DPI) base values — scaled at runtime via LogicalToDeviceUnits.
    private int PadH   => LogicalToDeviceUnits(12);
    private int CloseW => LogicalToDeviceUnits(18);
    private int CloseG => LogicalToDeviceUnits(4);
    private int AddW   => LogicalToDeviceUnits(28);
    private int ScrollW => LogicalToDeviceUnits(36);
    private int ScrollH => LogicalToDeviceUnits(34);
    private int MaxW   => LogicalToDeviceUnits(250);
    private int Radius => LogicalToDeviceUnits(7);

    private readonly Font         _font;
    private readonly ToolTip      _tabTip = new ThemedToolTip { AutomaticDelay = 400, ShowAlways = true };
    private readonly List<string> _labels   = new();
    private readonly List<string> _tooltips = new();
    private int  _active      = 0;
    private int  _hovTab      = -1;
    private int  _hovClose    = -1;
    private int  _lastTipTab  = -2; // -2 = not yet initialised
    private bool _hovAdd      = false;
    private bool _hasPaneFocus;
    private int _dragCandidate = -1;
    private Point _dragStart;
    private Point _dragDropPosition;
    private bool _dragDropCompleted;
    private bool _dragDropCopyRequested;
    private TabDragFeedbackWindow? _dragFeedback;
    private int _dropIndex = -1;
    private int _keyboardIndex;
    private readonly RoundedButton _scrollLeft;
    private readonly RoundedButton _scrollRight;
    private Rectangle _tabViewport;
    private int _scrollOffset;
    private int _totalTabWidth;
    private int _revealTabIndex = -1;
    private long _lastDragScroll;
    private int _maximumTabs = AppSettings.DefaultMaximumTabsPerPane;
    private bool CanAddTab => _labels.Count < MaximumTabs;
    private int LastKeyboardIndex => CanAddTab ? _labels.Count : Math.Max(0, _labels.Count - 1);

    private readonly List<(Rectangle Tab, Rectangle Close)> _hits = new();
    private Rectangle _addHit;

    public event EventHandler<int>? TabSelected;
    public event EventHandler<int>? TabCloseRequested;
    public event EventHandler?      AddTabRequested;
    internal event EventHandler<TabDropRequestedEventArgs>? TabDropRequested;
    internal event EventHandler<FolderTabDropRequestedEventArgs>? FolderDropRequested;
    internal event Action<int, PanelView, bool>? TabDroppedOnPaneRequested;
    internal event Action<int, Point>? TabDroppedOutsideRequested;
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool OpenExplorerWhenTabDroppedOutside { get; set; }
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal int MaximumTabs
    {
        get => _maximumTabs;
        set
        {
            int maximum = Math.Clamp(value, AppSettings.MinimumTabsPerPane, AppSettings.MaximumAllowedTabsPerPane);
            if (_maximumTabs == maximum) return;
            _maximumTabs = maximum;
            _keyboardIndex = Math.Clamp(_keyboardIndex, 0, LastKeyboardIndex);
            _lastTipTab = -2;
            _tabTip.Hide(this);
            Invalidate();
        }
    }

    public TabBar()
    {
        TabStop = true;
        AccessibleName = "Folder tabs";
        AccessibleRole = AccessibleRole.PageTabList;
        _font     = new Font("Segoe UI", 9.5f);
        Font = _font;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        _scrollLeft = CreateScrollButton("scrollTabsLeft", "Scroll tabs left", -1);
        _scrollRight = CreateScrollButton("scrollTabsRight", "Scroll tabs right", 1);
        Controls.AddRange([_scrollLeft, _scrollRight]);
        Height    = LogicalToDeviceUnits(42);
        BackColor = ThemeManager.NavigationSurface;
        AllowDrop = true;
        SetStyle(ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.AllPaintingInWmPaint  |
                 ControlStyles.ResizeRedraw, true);
    }

    private RoundedButton CreateScrollButton(string name, string caption, int direction)
    {
        var button = new RoundedButton
        {
            Name = name, AccessibleName = caption, TabStop = false,
            Visible = false, AllowDrop = true, Padding = Padding.Empty,
            Borderless = true,
            ChevronDirection = direction < 0 ? ArrowDirection.Left : ArrowDirection.Right,
        };
        _tabTip.SetToolTip(button, caption + " (or use the mouse wheel over the tabs)");
        button.Click += (_, _) => ScrollTabs(direction);
        button.DragEnter += (_, e) => UpdateDragTarget(e);
        button.DragOver += (_, e) => UpdateDragTarget(e);
        button.DragLeave += (_, _) => SetDropIndex(-1);
        button.DragDrop += (_, e) => OnDragDrop(e);
        return button;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _wheelAnimation?.Dispose(); _font.Dispose(); _tabTip.Dispose(); }
        base.Dispose(disposing);
    }

    private void UpdateScrollButtonAppearance()
    {
        _scrollLeft.ForeColor = _scrollRight.ForeColor = ThemeManager.Text;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Height = LogicalToDeviceUnits(42);
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        Height = LogicalToDeviceUnits(42);
        _revealTabIndex = _active;
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        _revealTabIndex = _active;
        Invalidate();
    }

    public void SetTabs(IReadOnlyList<string> labels, IReadOnlyList<string> tooltips, int active)
    {
        _wheelAnimation?.Stop();
        ArgumentNullException.ThrowIfNull(labels);
        ArgumentNullException.ThrowIfNull(tooltips);
        _labels.Clear();
        _labels.AddRange(labels);
        _tooltips.Clear();
        _tooltips.AddRange(tooltips);
        _active      = active;
        _keyboardIndex = Math.Clamp(active, 0, LastKeyboardIndex);
        _revealTabIndex = active;
        _hovTab      = _hovClose = -1;
        _lastTipTab  = -2;
        _hovAdd      = false;
        Invalidate();
    }

    public void SetActiveTab(int index)
    {
        _wheelAnimation?.Stop();
        if (_active == index) return;
        _active = index;
        _keyboardIndex = Math.Clamp(index, 0, LastKeyboardIndex);
        _revealTabIndex = index;
        Invalidate();
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        _keyboardIndex = Math.Clamp(_active, 0, LastKeyboardIndex);
        _revealTabIndex = _keyboardIndex;
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        Invalidate();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Left:
                _keyboardIndex = Math.Max(0, _keyboardIndex - 1);
                break;
            case Keys.Right:
                _keyboardIndex = Math.Min(LastKeyboardIndex, _keyboardIndex + 1);
                break;
            case Keys.Home:
                _keyboardIndex = 0;
                break;
            case Keys.End:
                _keyboardIndex = LastKeyboardIndex;
                break;
            case Keys.Enter:
            case Keys.Space:
                if (_keyboardIndex == _labels.Count && CanAddTab)
                    AddTabRequested?.Invoke(this, EventArgs.Empty);
                else
                    TabSelected?.Invoke(this, _keyboardIndex);
                break;
            case Keys.Delete when _keyboardIndex < _labels.Count:
                TabCloseRequested?.Invoke(this, _keyboardIndex);
                break;
            default:
                return base.ProcessCmdKey(ref msg, keyData);
        }
        _revealTabIndex = _keyboardIndex;
        Invalidate();
        return true;
    }

    internal void ApplyTheme()
    {
        BackColor = ThemeManager.NavigationSurface;
        ForeColor = ThemeManager.Text;
        _scrollLeft.Invalidate();
        _scrollRight.Invalidate();
        Invalidate();
    }

    internal void SetPaneFocus(bool hasFocus)
    {
        if (InvokeRequired)
        {
            BeginInvoke((MethodInvoker)(() => SetPaneFocus(hasFocus)));
            return;
        }
        if (_hasPaneFocus == hasFocus) return;
        _hasPaneFocus = hasFocus;
        Invalidate();
    }

    public void UpdateLabel(int index, string label, string tooltip)
    {
        bool changed = false;
        if (index >= 0 && index < _labels.Count && _labels[index] != label)
        {
            _labels[index] = label;
            _revealTabIndex = _active;
            changed = true;
        }
        if (index >= 0 && index < _tooltips.Count && _tooltips[index] != tooltip)
        {
            _tooltips[index] = tooltip;
            changed = true;
        }
        if (changed) Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode      = SmoothingMode.AntiAlias;
        g.PixelOffsetMode    = PixelOffsetMode.HighQuality;

        _hits.Clear();

        // EndEllipsis is a drawing constraint. Passing it to MeasureText with an
        // unconstrained Size.Empty can produce a tiny measured width, which then
        // makes otherwise short folder names render as one letter plus "...".
        const TextFormatFlags MeasureTff =
            TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
        const TextFormatFlags DrawTff =
            MeasureTff | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter
            | TextFormatFlags.PreserveGraphicsClipping;

        int tabTop = LogicalToDeviceUnits(4);
        int tabH = Math.Max(1, ClientSize.Height - tabTop - 1);
        int margin = LogicalToDeviceUnits(6);
        int gap = LogicalToDeviceUnits(2);
        int[] widths = new int[_labels.Count];
        _totalTabWidth = 0;
        for (int i = 0; i < widths.Length; i++)
        {
            int textWidth = TextRenderer.MeasureText(g, _labels[i], Font, Size.Empty, MeasureTff).Width;
            widths[i] = Math.Min(MaxW, PadH * 2 + textWidth + CloseG + CloseW);
            _totalTabWidth += widths[i] + gap;
        }
        _totalTabWidth = Math.Max(0, _totalTabWidth - gap);
        bool overflow = margin + _totalTabWidth + gap + AddW + margin > ClientSize.Width;
        int viewportWidth = Math.Max(1, ClientSize.Width - margin * 2 - AddW - gap
            - (overflow ? (ScrollW + gap) * 2 : 0));
        _tabViewport = new Rectangle(margin, tabTop, viewportWidth, tabH);
        int maximumOffset = Math.Max(0, _totalTabWidth - viewportWidth);
        if (_revealTabIndex >= 0 && _revealTabIndex < widths.Length)
        {
            int left = 0;
            for (int i = 0; i < _revealTabIndex; i++) left += widths[i] + gap;
            if (left < _scrollOffset || widths[_revealTabIndex] > viewportWidth)
                _scrollOffset = left;
            else if (left + widths[_revealTabIndex] > _scrollOffset + viewportWidth)
                _scrollOffset = left + widths[_revealTabIndex] - viewportWidth;
        }
        _revealTabIndex = -1;
        _scrollOffset = overflow ? Math.Clamp(_scrollOffset, 0, maximumOffset) : 0;
        int addY = tabTop + (tabH - AddW) / 2;
        int scrollY = tabTop + (tabH - ScrollH) / 2;
        _scrollLeft.SetBounds(_tabViewport.Right + gap, scrollY, ScrollW, ScrollH);
        _scrollRight.SetBounds(_scrollLeft.Right + gap, scrollY, ScrollW, ScrollH);
        _scrollLeft.Visible = _scrollRight.Visible = overflow;
        UpdateScrollButtonAppearance();
        _scrollLeft.Enabled = _scrollOffset > 0;
        _scrollRight.Enabled = _scrollOffset < maximumOffset;
        _addHit = new Rectangle(overflow ? _scrollRight.Right + gap
            : margin + _totalTabWidth + gap, addY, AddW, AddW);

        int x = margin - _scrollOffset;
        GraphicsState tabClip = g.Save();
        g.SetClip(_tabViewport, CombineMode.Intersect);

        for (int i = 0; i < _labels.Count; i++)
        {
            int tabW = widths[i];
            int textW = tabW - PadH * 2 - CloseG - CloseW;

            var tabR   = new Rectangle(x, tabTop, tabW, tabH);
            var closeR = new Rectangle(
                tabR.Right - PadH - CloseW + 1,
                tabR.Y + (tabH - CloseW) / 2,
                CloseW, CloseW);
            _hits.Add((tabR, closeR));
            x = tabR.Right + gap;
            if (!tabR.IntersectsWith(_tabViewport)) continue;

            bool isActive  = i == _active;
            bool isHovered = i == _hovTab;

            // Background fill with rounded top corners
            using (var path = TopRoundedRect(tabR, Radius))
            using (var br   = new SolidBrush(isActive
                       ? ThemeManager.ActiveTabBackground
                       : isHovered ? ThemeManager.Hover : BackColor))
                g.FillPath(br, path);

            // Only the pane owning input receives a blue selected-tab underline.
            if (isActive && _hasPaneFocus)
            {
                int thickness = LogicalToDeviceUnits(2);
                var accentR = new Rectangle(tabR.X + Radius, tabR.Bottom - thickness,
                    Math.Max(1, tabR.Width - Radius * 2), thickness);
                using var br = new SolidBrush(ThemeManager.ActivePaneIndicator);
                g.FillRectangle(br, accentR);
            }

            // Light tabs need an edge against the shared white pane surface.
            if (!ThemeManager.IsDark || SystemInformation.HighContrast)
            {
                using var pen = new Pen(ThemeManager.Border, LogicalToDeviceUnits(1));
                using var borderPath = TopRoundedRectBorder(tabR, Radius);
                g.DrawPath(pen, borderPath);
            }

            // Vertically centre the label on the close glyph.
            var labelR = new Rectangle(tabR.X + PadH, tabR.Y + 2, textW + 4, tabH - 4);
            Color textColor = isActive
                ? ThemeManager.ActiveTabText
                : ThemeManager.Text;
            TextRenderer.DrawText(g, _labels[i], Font, labelR, textColor, DrawTff);

            // Close button (active tab always; inactive tab on hover)
            if (isActive || isHovered)
            {
                bool cHov = i == _hovClose;
                if (cHov)
                    using (var br = new SolidBrush(ThemeManager.Pressed))
                        g.FillEllipse(br, closeR.X + 1, closeR.Y + 1, closeR.Width - 2, closeR.Height - 2);

                int cx = closeR.X + closeR.Width  / 2;
                int cy = closeR.Y + closeR.Height / 2;
                using var cp = new Pen(
                    cHov
                        ? ThemeManager.Text
                        : isActive
                            ? ThemeManager.ActiveTabText
                            : ThemeManager.MutedText,
                    1.5f * DeviceDpi / 96f);
                int arm = LogicalToDeviceUnits(4);
                g.DrawLine(cp, cx - arm, cy - arm, cx + arm, cy + arm);
                g.DrawLine(cp, cx + arm, cy - arm, cx - arm, cy + arm);
            }

        }
        g.Restore(tabClip);

        // "+" add-tab button
        if (_hovAdd && CanAddTab)
            using (var br = new SolidBrush(ThemeManager.Hover))
                g.FillRectangle(br, _addHit);

        int ax = _addHit.X + AddW / 2;
        int ay = _addHit.Y + AddW / 2;
        using var ap = new Pen(CanAddTab ? ThemeManager.Text : ThemeManager.MutedText,
            1.5f * DeviceDpi / 96f);
        int addArm = LogicalToDeviceUnits(5);
        g.DrawLine(ap, ax - addArm, ay, ax + addArm, ay);
        g.DrawLine(ap, ax, ay - addArm, ax, ay + addArm);

        if (Focused)
        {
            GraphicsState focusClip = g.Save();
            if (_keyboardIndex < _hits.Count) g.SetClip(_tabViewport, CombineMode.Intersect);
            Rectangle focusBounds = _keyboardIndex < _hits.Count
                ? _hits[_keyboardIndex].Tab : _addHit;
            int inset = LogicalToDeviceUnits(4);
            focusBounds.Inflate(-inset, -inset);
            ControlPaint.DrawFocusRectangle(g, focusBounds, ThemeManager.Text, BackColor);
            g.Restore(focusClip);
        }

        // Pixel-aligned rules keep the active underline crisp at every DPI.
        g.SmoothingMode = SmoothingMode.None;
        g.PixelOffsetMode = PixelOffsetMode.None;
        using var bp = new Pen(ThemeManager.Border);
        g.DrawLine(bp, 0, ClientSize.Height - 1, ClientSize.Width, ClientSize.Height - 1);

        if (_dropIndex >= 0)
        {
            int indicatorX = Math.Clamp(DropIndicatorX(_dropIndex), _tabViewport.Left, _tabViewport.Right - 1);
            using var dropPen = new Pen(ThemeManager.Accent, LogicalToDeviceUnits(2));
            g.DrawLine(dropPen, indicatorX, LogicalToDeviceUnits(3),
                indicatorX, tabH - LogicalToDeviceUnits(3));
        }
    }

    // Full rounded-top-corner closed path (left + top arcs + right + bottom).
    internal static GraphicsPath TopRoundedRect(Rectangle r, int radius)
    {
        var p = new GraphicsPath();
        p.AddArc(r.X,               r.Y, radius * 2, radius * 2, 180, 90); // top-left
        p.AddArc(r.Right - radius*2, r.Y, radius * 2, radius * 2, 270, 90); // top-right
        p.AddLine(r.Right, r.Y + radius, r.Right, r.Bottom);                 // right side
        p.AddLine(r.Right, r.Bottom, r.X, r.Bottom);                         // bottom
        p.AddLine(r.X, r.Bottom, r.X, r.Y + radius);                        // left side
        p.CloseFigure();
        return p;
    }

    // Open path: left side + top arcs + right side — no bottom line (for active tab).
    internal static GraphicsPath TopRoundedRectBorder(Rectangle r, int radius)
    {
        var p = new GraphicsPath();
        p.AddLine(r.X, r.Bottom, r.X, r.Y + radius);                         // left side up
        p.AddArc(r.X,               r.Y, radius * 2, radius * 2, 180, 90);  // top-left arc
        p.AddArc(r.Right - radius*2, r.Y, radius * 2, radius * 2, 270, 90); // top-right arc
        p.AddLine(r.Right, r.Y + radius, r.Right, r.Bottom);                  // right side down
        return p;
    }

    // ── Mouse ─────────────────────────────────────────────────────────────────

    private void ScrollTabs(int direction)
    {
        _wheelAnimation?.Stop();
        if (_totalTabWidth <= _tabViewport.Width) return;
        int offset = _scrollOffset;
        if (direction > 0)
        {
            foreach (var hit in _hits)
                if (hit.Tab.Right > _tabViewport.Right)
                {
                    offset += Math.Min(_tabViewport.Width, hit.Tab.Right - _tabViewport.Right);
                    break;
                }
        }
        else
        {
            for (int i = _hits.Count - 1; i >= 0; i--)
                if (_hits[i].Tab.Left < _tabViewport.Left)
                {
                    offset -= Math.Min(_tabViewport.Width, _tabViewport.Left - _hits[i].Tab.Left);
                    break;
                }
        }
        _scrollOffset = Math.Clamp(offset, 0, Math.Max(0, _totalTabWidth - _tabViewport.Width));
        _revealTabIndex = -1;
        _hovTab = _hovClose = -1;
        _lastTipTab = -2;
        _tabTip.Hide(this);
        // Keep hit testing in sync even during repeated OLE drag-over callbacks.
        Refresh();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (e.Delta != 0) ScrollTabs(e.Delta > 0 ? -1 : 1);
        if (e is HandledMouseEventArgs handled) handled.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (TryStartTabDrag(e)) return;

        int  ht = -1, hc = -1;
        bool ha = _addHit.Contains(e.Location);

        if (!ha && _tabViewport.Contains(e.Location))
        {
            for (int i = 0; i < _hits.Count; i++)
            {
                if (!_hits[i].Tab.Contains(e.Location)) continue;
                ht = i;
                if (_hits[i].Close.Contains(e.Location)) hc = i;
                break;
            }
        }

        if (ht == _hovTab && hc == _hovClose && ha == _hovAdd) return;
        _hovTab   = ht;
        _hovClose = hc;
        _hovAdd   = ha;
        Cursor    = (ht >= 0 || (ha && CanAddTab)) ? Cursors.Hand : Cursors.Default;
        Invalidate();

        int tipIndex = ha ? -3 : hc >= 0 ? _labels.Count + hc : ht;
        if (tipIndex != _lastTipTab)
        {
            _lastTipTab = tipIndex;
            _tabTip.Hide(this);
            string tip = ha ? CanAddTab ? "New tab (Ctrl+T)"
                : $"Tab limit ({MaximumTabs}) reached. Close tabs or increase the limit in Settings."
                : hc >= 0 ? "Close tab (Ctrl+W closes the active tab)"
                : ht >= 0 && ht < _tooltips.Count ? _tooltips[ht] : "";
            if (!string.IsNullOrEmpty(tip)) _tabTip.Show(tip, this, e.X, Height + 2, 6000);
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _tabTip.Hide(this);
        _lastTipTab = -2;
        if (_hovTab < 0 && _hovClose < 0 && !_hovAdd) return;
        _hovTab = _hovClose = -1;
        _hovAdd = false;
        Cursor  = Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        // A new press must never reuse a tab candidate whose mouse-up was lost.
        _dragCandidate = -1;
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;

        if (_addHit.Contains(e.Location))
        {
            if (CanAddTab) AddTabRequested?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (!_tabViewport.Contains(e.Location)) return;

        for (int i = 0; i < _hits.Count; i++)
        {
            if (!_hits[i].Tab.Contains(e.Location)) continue;
            if (_hits[i].Close.Contains(e.Location))
                TabCloseRequested?.Invoke(this, i);
            else
            {
                _dragCandidate = i;
                _dragStart = e.Location;
                TabSelected?.Invoke(this, i);
            }
            return;
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        _dragCandidate = -1;
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture) _dragCandidate = -1;
    }

    protected override void OnQueryContinueDrag(QueryContinueDragEventArgs e)
    {
        base.OnQueryContinueDrag(e);
        Point position = Cursor.Position;
        UpdateDragFeedback(position);
        SetDragCursor(position);

        if (e.Action != DragAction.Drop || e.EscapePressed) return;
        _dragDropCompleted = true;
        _dragDropCopyRequested = (e.KeyState & DragKeyStateControl) != 0;
        _dragDropPosition = position;
    }

    protected override void OnGiveFeedback(GiveFeedbackEventArgs e)
    {
        base.OnGiveFeedback(e);
        Point position = Cursor.Position;
        UpdateDragFeedback(position);
        if (!IsOutsideOwner(position) && GetPaneAt(position) is null) return;

        e.UseDefaultCursors = false;
        SetDragCursor(position);
    }

    protected override void OnDragEnter(DragEventArgs drgevent)
    {
        base.OnDragEnter(drgevent);
        UpdateDragTarget(drgevent);
    }

    protected override void OnDragOver(DragEventArgs drgevent)
    {
        base.OnDragOver(drgevent);
        UpdateDragTarget(drgevent);
    }

    protected override void OnDragLeave(EventArgs e)
    {
        base.OnDragLeave(e);
        SetDropIndex(-1);
    }

    protected override void OnDragDrop(DragEventArgs drgevent)
    {
        base.OnDragDrop(drgevent);
        SetDropIndex(-1);
        if (drgevent.Data?.GetDataPresent(TabDragFormat) != true)
        {
            // Opening tabs must never tell Explorer to remove the dragged files,
            // including when Shift is held. Folder checks happen off the UI thread.
            drgevent.Effect = FolderDropEffect(drgevent);
            if (drgevent.Effect == DragDropEffects.None) return;
            try
            {
                if (drgevent.Data?.GetData(DataFormats.FileDrop, false) is not string[] { Length: > 0 } paths)
                {
                    drgevent.Effect = DragDropEffects.None;
                    return;
                }
                int insertionIndex = InsertionIndexAt(
                    PointToClient(new Point(drgevent.X, drgevent.Y)).X);
                FolderDropRequested?.Invoke(this, new FolderTabDropRequestedEventArgs(
                    [.. paths], insertionIndex));
            }
            catch (Exception ex)
            {
                drgevent.Effect = DragDropEffects.None;
                AppLog.Warn(ex, "Folder tabs", "Could not read the dropped folders.");
            }
            return;
        }
        if (!TryGetDraggedTab(out TabBar? source, out int sourceIndex))
        {
            drgevent.Effect = DragDropEffects.None;
            return;
        }

        bool samePane = ReferenceEquals(source, this);
        bool copy = (drgevent.KeyState & DragKeyStateControl) != 0;
        if ((!samePane || copy) && !CanAddTab)
        {
            drgevent.Effect = DragDropEffects.None;
            s_tabDropHandled = true;
            return;
        }
        int targetIndex = samePane && copy
            ? _labels.Count
            : InsertionIndexAt(PointToClient(new Point(drgevent.X, drgevent.Y)).X);
        drgevent.Effect = EffectForPaneDrop(copy);
        s_tabDropHandled = true;
        TabDropRequested?.Invoke(this,
            new TabDropRequestedEventArgs(source!, sourceIndex, targetIndex, copy));
    }

    private bool TryStartTabDrag(MouseEventArgs e)
    {
        if (!TryTakeTabDragSource(e, out int sourceIndex)) return false;

        s_dragSource = this;
        s_dragSourceIndex = sourceIndex;
        s_tabDropHandled = false;
        _dragDropCompleted = false;
        _dragDropCopyRequested = false;
        Point dropPosition;
        bool dropCompleted;
        bool copyRequested;
        bool tabDropHandled;
        using var feedback = new TabDragFeedbackWindow(
            _labels[sourceIndex],
            sourceIndex < _tooltips.Count ? _tooltips[sourceIndex] : string.Empty);
        _dragFeedback = feedback;
        try
        {
            UpdateDragFeedback(Cursor.Position);
            var data = new DataObject();
            data.SetData(TabDragFormat, "tab");
            DoDragDrop(data, DragDropEffects.Copy | DragDropEffects.Move);
            dropCompleted = _dragDropCompleted;
            copyRequested = _dragDropCopyRequested;
            dropPosition = _dragDropPosition;
            tabDropHandled = s_tabDropHandled;
        }
        finally
        {
            s_dragSource = null;
            s_dragSourceIndex = -1;
            s_tabDropHandled = false;
            _dragDropCompleted = false;
            _dragDropCopyRequested = false;
            _dragFeedback = null;
            SetDropIndex(-1);
        }

        PanelView? targetPane = GetPaneAt(dropPosition);
        if (ShouldHandlePaneDrop(
            dropCompleted, tabDropHandled, targetPane is not null))
            TabDroppedOnPaneRequested?.Invoke(sourceIndex, targetPane!, copyRequested);
        else if (ShouldOpenExplorerAfterDrag(
            OpenExplorerWhenTabDroppedOutside,
            dropCompleted,
            tabDropHandled,
            FindForm()?.Bounds ?? Rectangle.Empty,
            dropPosition))
            TabDroppedOutsideRequested?.Invoke(sourceIndex, dropPosition);
        return true;
    }

    internal bool TryTakeTabDragSource(MouseEventArgs e, out int sourceIndex)
    {
        ArgumentNullException.ThrowIfNull(e);
        sourceIndex = -1;
        if (e.Button != MouseButtons.Left)
        {
            _dragCandidate = -1;
            return false;
        }
        if (_dragCandidate < 0) return false;

        // Tolerate the small pointer movement common while clicking, and
        // respect larger Windows drag thresholds.
        Size dragSize = SystemInformation.DragSize;
        int minimumDistance = LogicalToDeviceUnits(8);
        int horizontalDistance = Math.Max(minimumDistance, (dragSize.Width + 1) / 2);
        int verticalDistance = Math.Max(minimumDistance, (dragSize.Height + 1) / 2);
        if (Math.Abs(e.X - _dragStart.X) < horizontalDistance
            && Math.Abs(e.Y - _dragStart.Y) < verticalDistance)
            return false;

        int candidate = _dragCandidate;
        _dragCandidate = -1;
        if (candidate >= _labels.Count) return false;
        sourceIndex = candidate;
        return true;
    }

    internal static bool ShouldOpenExplorerAfterDrag(
        bool enabled,
        bool dropCompleted,
        bool tabDropHandled,
        Rectangle ownerBounds,
        Point dropPosition) =>
        enabled
        && dropCompleted
        && !tabDropHandled
        && !ownerBounds.Contains(dropPosition);

    internal static bool ShouldHandlePaneDrop(
        bool dropCompleted, bool tabDropHandled, bool overPane) =>
        dropCompleted && !tabDropHandled && overPane;

    internal static DragDropEffects EffectForPaneDrop(bool copyRequested) =>
        copyRequested ? DragDropEffects.Copy : DragDropEffects.Move;

    internal static TabDragFeedbackState GetDragFeedbackState(
        bool isWithinSourcePane,
        bool isOutsideOwner,
        bool isOverOtherPane,
        bool enabled,
        bool copyRequested) =>
        isWithinSourcePane
            ? copyRequested
                ? TabDragFeedbackState.DuplicateInCurrentPane
                : TabDragFeedbackState.ReorderInCurrentPane
            : isOutsideOwner
                ? enabled
                    ? TabDragFeedbackState.OpenInFileExplorer
                    : TabDragFeedbackState.Hidden
                : isOverOtherPane
                    ? copyRequested
                        ? TabDragFeedbackState.CopyToOtherPane
                        : TabDragFeedbackState.MoveToOtherPane
                    : TabDragFeedbackState.Hidden;

    private bool IsWithinSourcePane(Point position) =>
        Parent is PanelView sourcePane
        && sourcePane.RectangleToScreen(sourcePane.ClientRectangle).Contains(position);

    private bool IsOutsideOwner(Point position) =>
        FindForm() is { } owner && !owner.Bounds.Contains(position);

    private PanelView? GetPaneAt(Point position)
    {
        if (Parent is not PanelView sourcePane
            || sourcePane.Parent is not { } container)
            return null;

        return container.Controls.OfType<PanelView>().FirstOrDefault(pane =>
            pane.Visible
            && !pane.IsDisposed
            && !pane.Disposing
            && pane.RectangleToScreen(pane.ClientRectangle).Contains(position));
    }

    private void SetDragCursor(Point position)
    {
        if (IsOutsideOwner(position))
            NativeMethods.SetCursor(
                (OpenExplorerWhenTabDroppedOutside
                    ? s_copyDragCursor.Value
                    : Cursors.No.Handle));
        else if (GetPaneAt(position) is { } pane)
            NativeMethods.SetCursor(IsDropBlocked(pane)
                ? Cursors.No.Handle
                : ModifierKeys.HasFlag(Keys.Control)
                ? s_copyDragCursor.Value
                : Cursors.Arrow.Handle);
    }

    private bool IsDropBlocked(PanelView pane) => !pane.CanAddTab
        && (!ReferenceEquals(pane, Parent) || ModifierKeys.HasFlag(Keys.Control));

    private void UpdateDragFeedback(Point position)
    {
        if (_dragFeedback is null) return;
        if (GetPaneAt(position) is { } target && IsDropBlocked(target))
        {
            _dragFeedback.ShowFeedback(position, TabDragFeedbackState.TabLimitReached);
            return;
        }
        _dragFeedback.ShowFeedback(position, GetDragFeedbackState(
            IsWithinSourcePane(position),
            IsOutsideOwner(position),
            GetPaneAt(position) is { } pane
                && !ReferenceEquals(pane, Parent),
            OpenExplorerWhenTabDroppedOutside,
            ModifierKeys.HasFlag(Keys.Control)));
    }

    private void UpdateDragTarget(DragEventArgs e)
    {
        bool tabDrag = e.Data?.GetDataPresent(TabDragFormat) == true;
        bool samePane = false;
        bool copy = false;
        DragDropEffects effect;
        if (tabDrag)
        {
            if (!TryGetDraggedTab(out TabBar? source, out _))
            {
                e.Effect = DragDropEffects.None;
                SetDropIndex(-1);
                return;
            }
            samePane = ReferenceEquals(source, this);
            copy = (e.KeyState & DragKeyStateControl) != 0;
            effect = (!samePane || copy) && !CanAddTab
                ? DragDropEffects.None : EffectForPaneDrop(copy);
        }
        else
        {
            effect = FolderDropEffect(e);
        }
        if (effect == DragDropEffects.None)
        {
            e.Effect = DragDropEffects.None;
            SetDropIndex(-1);
            return;
        }
        Point point = PointToClient(new Point(e.X, e.Y));
        if (_totalTabWidth > _tabViewport.Width && Environment.TickCount64 - _lastDragScroll >= 250)
        {
            int edge = LogicalToDeviceUnits(20);
            int direction = point.X <= _tabViewport.Left + edge || _scrollLeft.Bounds.Contains(point) ? -1
                : point.X >= _tabViewport.Right - edge ? 1 : 0;
            if (direction != 0)
            {
                _lastDragScroll = Environment.TickCount64;
                ScrollTabs(direction);
            }
        }
        e.Effect = effect;
        SetDropIndex(samePane && copy
            ? _labels.Count
            : InsertionIndexAt(point.X));
    }

    private static bool TryGetDraggedTab(out TabBar? source, out int sourceIndex)
    {
        source = s_dragSource;
        sourceIndex = s_dragSourceIndex;
        return source != null && sourceIndex >= 0;
    }

    private DragDropEffects FolderDropEffect(DragEventArgs e)
    {
        if (!CanAddTab || FolderDropRequested is null
            || e.Data?.GetDataPresent(DataFormats.FileDrop, false) != true)
            return DragDropEffects.None;
        if ((e.AllowedEffect & DragDropEffects.Link) != 0)
            return DragDropEffects.Link;
        return (e.AllowedEffect & DragDropEffects.Copy) != 0
            ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private int InsertionIndexAt(int x)
    {
        for (int i = 0; i < _hits.Count; i++)
        {
            if (x < _hits[i].Tab.Left + _hits[i].Tab.Width / 2)
                return i;
        }
        return _hits.Count;
    }

    private int DropIndicatorX(int index)
    {
        if (_hits.Count == 0) return LogicalToDeviceUnits(6);
        if (index <= 0) return _hits[0].Tab.Left - LogicalToDeviceUnits(2);
        if (index >= _hits.Count) return _hits[^1].Tab.Right + LogicalToDeviceUnits(1);
        return _hits[index].Tab.Left - LogicalToDeviceUnits(1);
    }

    private void SetDropIndex(int index)
    {
        if (_dropIndex == index) return;
        _dropIndex = index;
        Invalidate();
    }
}
