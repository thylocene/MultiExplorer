using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace MultiExplorer;

public sealed partial class PathBar : UserControl
{
    internal const int MaxHistoryEntries = 15;
    private const TextFormatFlags MeasureTextFlags = TextFormatFlags.NoPadding
        | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
    // Logical (96-DPI) base values — scaled at runtime via LogicalToDeviceUnits.
    private int SegPadH => LogicalToDeviceUnits(8);
    private int SegPadV => LogicalToDeviceUnits(_scrollTrack.IsEmpty ? 3 : 2);
    private int HoverR  => LogicalToDeviceUnits(4);
    private int SepPadH => LogicalToDeviceUnits(8);
    private int LeftMgn => LogicalToDeviceUnits(8);
    private int BinSize => LogicalToDeviceUnits(22);
    private int BinGap  => LogicalToDeviceUnits(6);
    private int ScrollBandHeight => LogicalToDeviceUnits(10);

    // Segoe MDL2 Assets / Segoe Fluent Icons "Delete" glyph: the trash can Windows
    // also uses for its Recycle Bin commands.
    private const char RecycleBinGlyph = (char)0xE74D;

    // Avoid enumerating every installed font during cold start, exactly as the
    // command bars do.
    private static readonly string IconFont =
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)
            ? "Segoe Fluent Icons"
            : "Segoe MDL2 Assets";

    private readonly TextBox _editor;
    private readonly Button  _historyButton;
    private readonly Font    _font;
    private readonly Font    _editorFont;
    private readonly Font    _glyphFont;
    private readonly ToolTip _toolTip = new();
    private readonly List<string> _history = new();
    private HistoryPopup? _historyPopup;
    private BreadcrumbFolderPopup? _folderPopup;
    private readonly IBreadcrumbFolderSource _folderSource;
    private readonly IBreadcrumbFolderSource _thisPcSource;
    private bool _committingEdit;
    private bool _selectingHistory;

    private bool      _editing;
    private bool      _editorFocused;
    private bool      _autoCompleteInitialized;
    private string    _path       = "";
    private int       _hovered    = -1;
    private int       _hoveredSep = -1;
    private bool      _binHovered;
    private Rectangle _binHit = Rectangle.Empty;
    private Rectangle _thisPcHit = Rectangle.Empty;
    private Rectangle _thisPcSeparatorHit = Rectangle.Empty;
    private bool _thisPcHovered;
    private bool _thisPcSeparatorHovered;
    private int _thisPcWidth;
    private int _thisPcSeparatorWidth;
    private Rectangle _breadcrumbViewport = Rectangle.Empty;
    private int _scrollOffset;
    private int _totalBreadcrumbWidth;
    private bool _revealCurrentFolder = true;
    private int _navigationHeight;
    private Rectangle _scrollTrack = Rectangle.Empty;
    private Rectangle _scrollThumb = Rectangle.Empty;
    private bool _draggingScrollbar;
    private bool _scrollbarHovered;
    private int _dragPointerOffset;

    private string _breadcrumbPath = string.Empty;
    private bool _segmentsDirty = true;
    private bool _measurementsDirty = true;
    private int _breadcrumbTextHeight;
    private int _separatorHeight;
    private int _separatorWidth;
    private int _hitLayoutOffset;
    private int _hitLayoutHeight;
    // Store prefix lengths instead of allocating a full path for every ancestor.
    private readonly List<(Rectangle Hit, int PathLength, string Display)> _segs = new();
    // SegIndex = index into _segs of the segment immediately LEFT of this ›
    private readonly List<(Rectangle Hit, int SegIndex)> _seps = new();

    public event EventHandler<string>? Navigate;

    /// <summary>Raised when a Recycle Bin command is chosen from the address bar.</summary>
    public event EventHandler<RecycleBinAction>? RecycleBinActionRequested;

    public void SetPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path == _path) return;
        AddToHistory(path);
        CloseFolderPopup();
        StopScrollbarDrag();
        _path    = path;
        _segmentsDirty = true;
        _hovered = -1;
        _hoveredSep = -1;
        _revealCurrentFolder = true;
        _toolTip.Hide(this);
        AccessibleDescription = path;
        if (!_editing) Invalidate();
    }

    public void SetHistory(IEnumerable<string>? paths)
    {
        _history.Clear();
        if (paths == null) return;
        foreach (string path in paths.Reverse())
            AddToHistory(path);
    }

    public List<string> GetHistory() => new(_history);

    public void EditAddress()
    {
        if (!_editing) SwitchToEdit();
    }

    public PathBar() : this(new BreadcrumbFolderSource()) { }

    internal PathBar(IBreadcrumbFolderSource folderSource)
        : this(folderSource, new ThisPcFolderSource()) { }

    internal PathBar(IBreadcrumbFolderSource folderSource, IBreadcrumbFolderSource thisPcSource)
    {
        ArgumentNullException.ThrowIfNull(folderSource);
        ArgumentNullException.ThrowIfNull(thisPcSource);
        _folderSource = folderSource;
        _thisPcSource = thisPcSource;
        AccessibleName = "Address bar";
        TabStop = true;
        _font       = new Font("Segoe UI Semibold", 10f);
        _editorFont = new Font("Segoe UI", 10f, FontStyle.Regular);
        _glyphFont  = new Font(IconFont, 11f, FontStyle.Regular);
        Font = _font;
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;

        Height      = LogicalToDeviceUnits(32);
        BackColor   = ThemeManager.NavigationSurface;
        BorderStyle = BorderStyle.None;
        SetStyle(ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.AllPaintingInWmPaint  |
                 ControlStyles.ResizeRedraw, true);

        _editor = new TextBox
        {
            AccessibleName     = "Folder address",
            TabIndex           = 0,
            Font               = _editorFont,
            BorderStyle        = BorderStyle.None,
            BackColor          = ThemeManager.NavigationSurface,
            ForeColor          = ThemeManager.Text,
            Visible            = false,
        };
        _editor.KeyDown   += OnEditorKeyDown;
        _editor.GotFocus  += (_, _) => { _editorFocused = true;  Invalidate(); };
        _editor.LostFocus += (_, _) =>
        {
            _editorFocused = false;
            EndEditAfterFocusLeaves();
        };

        _historyButton = new Button
        {
            Text      = "×",
            Font      = new Font("Segoe UI", 13f, FontStyle.Regular),
            FlatStyle = FlatStyle.Flat,
            TabStop   = true,
            TabIndex  = 1,
            Visible   = false,
            BackColor = ThemeManager.NavigationSurface,
            ForeColor = ThemeManager.MutedText,
            Cursor    = Cursors.Hand,
            AccessibleName = "Clear address",
        };
        _historyButton.FlatAppearance.BorderSize = 0;
        _historyButton.FlatAppearance.MouseOverBackColor = ThemeManager.AccentHover;
        _historyButton.FlatAppearance.MouseDownBackColor = ThemeManager.AccentHover;
        _historyButton.Click += (_, _) => ClearEditor();

        Controls.Add(_editor);
        Controls.Add(_historyButton);
        InitializeComponent();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _historyPopup?.Dispose();
            _folderPopup?.Dispose();
            _font.Dispose();
            _editorFont.Dispose();
            _glyphFont.Dispose();
            _toolTip.Dispose();
            _historyButton.Font?.Dispose();
        }
        base.Dispose(disposing);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _measurementsDirty = true;
        Height = LogicalToDeviceUnits(32);
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        StopScrollbarDrag();
        Height = LogicalToDeviceUnits(32);
        _measurementsDirty = true;
        _revealCurrentFolder = true;
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        StopScrollbarDrag();
        _revealCurrentFolder = true;
        Invalidate();
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        StopScrollbarDrag();
        _measurementsDirty = true;
        _revealCurrentFolder = true;
        Invalidate();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_editor == null || _historyButton == null || ClientSize.Width <= 0) return;
        const int margin = 3;
        int buttonWidth = LogicalToDeviceUnits(28);
        int textH = _editor.PreferredHeight;
        int y     = Math.Max(margin, (ClientSize.Height - textH) / 2);
        _historyButton.SetBounds(
            ClientSize.Width - buttonWidth - 1, 1,
            buttonWidth, Math.Max(1, ClientSize.Height - 2));
        _editor.SetBounds(
            LogicalToDeviceUnits(8), y,
            Math.Max(1, _historyButton.Left - LogicalToDeviceUnits(12)), textH);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (!_editing && (keyData == Keys.F4 || keyData == Keys.Return))
        { SwitchToEdit(); return true; }
        if (!_editing && _revealCurrentFolder && IsHandleCreated) Refresh();
        if (!_editing && _totalBreadcrumbWidth > _breadcrumbViewport.Width)
        {
            switch (keyData)
            {
                case Keys.Left: ScrollToNextFolder(-1); return true;
                case Keys.Right: ScrollToNextFolder(1); return true;
                case Keys.Home: ScrollBreadcrumbs(-_scrollOffset); return true;
                case Keys.End: ScrollBreadcrumbs(_totalBreadcrumbWidth); return true;
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnEnter(EventArgs e)
    {
        base.OnEnter(e);
        Invalidate();
    }

    protected override void OnLeave(EventArgs e)
    {
        base.OnLeave(e);
        EndEditAfterFocusLeaves();
        Invalidate();
    }

    private void EndEditAfterFocusLeaves()
    {
        if (!_editing || IsDisposed || Disposing) return;
        BeginInvoke(() =>
        {
            if (!IsDisposed && !Disposing && _editing && !_committingEdit
                && !ContainsFocus && _historyPopup?.ContainsFocus != true)
                SwitchToNav();
        });
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;

        using (var pen = new Pen((ContainsFocus || (_editing && _editorFocused))
            ? ThemeManager.Accent
            : ThemeManager.NavigationBorder))
            g.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);

        _binHit = Rectangle.Empty;
        _thisPcHit = _thisPcSeparatorHit = Rectangle.Empty;
        _breadcrumbViewport = Rectangle.Empty;
        _navigationHeight = ClientSize.Height;
        _scrollTrack = _scrollThumb = Rectangle.Empty;

        if (_editing) return;

        g.SmoothingMode = SmoothingMode.AntiAlias;

        // The Recycle Bin button leads the breadcrumbs, where File Explorer shows
        // its location icon.
        int x = LeftMgn + BinSize + SegPadH + BinGap;

        if (string.IsNullOrEmpty(_path)) { PaintRecycleBinButton(g); return; }

        EnsureBreadcrumbMeasurements(g);
        if (_segs.Count == 0) { PaintRecycleBinButton(g); return; }

        LayoutBreadcrumbViewport(x);
        PositionBreadcrumbHits();
        PaintRecycleBinButton(g);
        if (_breadcrumbViewport.Width <= 0 || _breadcrumbViewport.Height <= 0) return;
        int textY = (_navigationHeight - _breadcrumbTextHeight) / 2;

        GraphicsState breadcrumbClip = g.Save();
        g.SetClip(_breadcrumbViewport, CombineMode.Intersect);
        PaintThisPc(g);

        // Skip hidden ancestors entirely; clipping alone still measures and draws
        // their text, which becomes expensive while dragging very deep paths.
        for (int i = FindBreadcrumbCell(_breadcrumbViewport.Left); i < _segs.Count; i++)
        {
            var (hit, _, display) = _segs[i];
            if (hit.Left >= _breadcrumbViewport.Right) break;
            if (hit.Right > _breadcrumbViewport.Left)
            {
                if (i == _hovered)
                {
                    var pill = new Rectangle(hit.X, SegPadV, hit.Width, hit.Height - SegPadV * 2);
                    using var segBrush = new SolidBrush(ThemeManager.AccentHover);
                    using var segPath = MakeRoundRect(pill, HoverR);
                    g.FillPath(segBrush, segPath);
                }

                Color textColor = i == _hovered || i == _segs.Count - 1
                    ? ThemeManager.AccentText : ThemeManager.Text;
                TextRenderer.DrawText(g, display, Font, new Point(hit.X + SegPadH, textY),
                    textColor, MeasureTextFlags | TextFormatFlags.PreserveGraphicsClipping);
            }

            if (i < _seps.Count)
            {
                Rectangle sepHit = _seps[i].Hit;
                if (sepHit.Right <= _breadcrumbViewport.Left || sepHit.Left >= _breadcrumbViewport.Right)
                    continue;

                PaintSeparator(g, sepHit, i == _hoveredSep);
            }
        }
        g.Restore(breadcrumbClip);
        PaintOverflowFades(g);
        PaintScrollbar(g);
    }

    private void EnsureBreadcrumbMeasurements(Graphics graphics)
    {
        if (_segmentsDirty) BuildSegments();
        if (!_measurementsDirty) return;

        _breadcrumbTextHeight = TextRenderer.MeasureText(graphics, "Ag", Font, Size.Empty, MeasureTextFlags).Height;
        _separatorHeight = Math.Max(1, (int)Math.Round(_breadcrumbTextHeight * 0.5));
        _separatorWidth = Math.Max(1, (int)Math.Round(_separatorHeight * 0.6));
        _seps.Clear();
        _thisPcWidth = TextRenderer.MeasureText(graphics, "This PC", Font, Size.Empty, MeasureTextFlags).Width
            + SegPadH * 2;
        _thisPcSeparatorWidth = _separatorWidth + SepPadH * 2;
        int x = _thisPcWidth + _thisPcSeparatorWidth;
        for (int index = 0; index < _segs.Count; index++)
        {
            var segment = _segs[index];
            int width = TextRenderer.MeasureText(graphics, segment.Display, Font, Size.Empty, MeasureTextFlags).Width
                + SegPadH * 2;
            segment.Hit = new Rectangle(x, 0, width, 1);
            _segs[index] = segment;
            x += width;
            int separatorWidth = _separatorWidth + SepPadH * 2;
            _seps.Add((new Rectangle(x, 0, separatorWidth, 1), index));
            x += separatorWidth;
        }
        _totalBreadcrumbWidth = x;
        _hitLayoutOffset = 0;
        _hitLayoutHeight = 1;
        _measurementsDirty = false;
    }

    private void PositionBreadcrumbHits()
    {
        int offset = _breadcrumbViewport.Left - _scrollOffset;
        _thisPcHit = new Rectangle(offset, 0, _thisPcWidth, _navigationHeight);
        _thisPcSeparatorHit = new Rectangle(_thisPcHit.Right, 0, _thisPcSeparatorWidth, _navigationHeight);
        int translation = offset - _hitLayoutOffset;
        if (translation == 0 && _hitLayoutHeight == _navigationHeight) return;
        for (int index = 0; index < _segs.Count; index++)
        {
            var segment = _segs[index];
            segment.Hit = new Rectangle(segment.Hit.Left + translation, 0, segment.Hit.Width, _navigationHeight);
            _segs[index] = segment;
        }
        for (int index = 0; index < _seps.Count; index++)
        {
            var separator = _seps[index];
            separator.Hit = new Rectangle(separator.Hit.Left + translation, 0, separator.Hit.Width, _navigationHeight);
            _seps[index] = separator;
        }
        _hitLayoutOffset = offset;
        _hitLayoutHeight = _navigationHeight;
    }

    private int FindBreadcrumbCell(int x)
    {
        int left = 0;
        int right = _segs.Count;
        while (left < right)
        {
            int middle = left + (right - left) / 2;
            int edge = middle < _seps.Count ? _seps[middle].Hit.Right : _segs[middle].Hit.Right;
            if (edge <= x) left = middle + 1;
            else right = middle;
        }
        return left;
    }

    private string GetSegmentPath(int index) => _breadcrumbPath[.._segs[index].PathLength];

    private void LayoutBreadcrumbViewport(int left)
    {
        int available = Math.Max(0, ClientSize.Width - left - LeftMgn);
        bool overflow = _totalBreadcrumbWidth > available;
        _navigationHeight = overflow ? Math.Max(1, ClientSize.Height - ScrollBandHeight) : ClientSize.Height;
        _breadcrumbViewport = new Rectangle(left, 1, available, Math.Max(0, _navigationHeight - 2));
        int maximumOffset = Math.Max(0, _totalBreadcrumbWidth - _breadcrumbViewport.Width);
        _scrollOffset = _revealCurrentFolder ? maximumOffset : Math.Clamp(_scrollOffset, 0, maximumOffset);
        _revealCurrentFolder = false;

        _scrollTrack = overflow && _breadcrumbViewport.Width > 0
            ? new Rectangle(_breadcrumbViewport.Left, _navigationHeight, _breadcrumbViewport.Width,
                Math.Max(0, ClientSize.Height - _navigationHeight - 1)) : Rectangle.Empty;
        UpdateScrollbarThumb();
    }

    private void UpdateScrollbarThumb()
    {
        if (_scrollTrack.Width <= 0 || _scrollTrack.Height <= 0 || _totalBreadcrumbWidth <= 0)
        {
            _scrollThumb = Rectangle.Empty;
            return;
        }
        int width = Math.Min(_scrollTrack.Width, Math.Max(LogicalToDeviceUnits(32),
            (int)((long)_breadcrumbViewport.Width * _scrollTrack.Width / _totalBreadcrumbWidth)));
        int maximumOffset = Math.Max(1, _totalBreadcrumbWidth - _breadcrumbViewport.Width);
        int x = _scrollTrack.Left + (int)Math.Round((double)_scrollOffset
            * (_scrollTrack.Width - width) / maximumOffset);
        _scrollThumb = new Rectangle(x, _scrollTrack.Top, width, _scrollTrack.Height);
    }

    private void PaintScrollbar(Graphics graphics)
    {
        if (_scrollTrack.Width <= 0 || _scrollTrack.Height <= 2) return;
        int lineHeight = Math.Max(2, LogicalToDeviceUnits(2));
        var line = new Rectangle(_scrollTrack.Left,
            _scrollTrack.Top + (_scrollTrack.Height - lineHeight) / 2, _scrollTrack.Width, lineHeight);
        using (var brush = new SolidBrush(Color.FromArgb(55, ThemeManager.MutedText)))
        using (GraphicsPath shape = MakeRoundRect(line, lineHeight))
            graphics.FillPath(brush, shape);
        int inset = Math.Max(1, LogicalToDeviceUnits(_scrollbarHovered || _draggingScrollbar ? 1 : 2));
        Rectangle thumb = Rectangle.Inflate(_scrollThumb, 0, -inset);
        if (thumb.Height <= 0) return;
        using var thumbBrush = new SolidBrush(_scrollbarHovered || _draggingScrollbar
            ? ThemeManager.Accent : ThemeManager.MutedText);
        using GraphicsPath thumbShape = MakeRoundRect(thumb, thumb.Height / 2);
        graphics.FillPath(thumbBrush, thumbShape);
    }

    private void DragScrollbarTo(int pointerX)
    {
        int travel = _scrollTrack.Width - _scrollThumb.Width;
        if (travel <= 0) return;
        int x = Math.Clamp(pointerX - _dragPointerOffset - _scrollTrack.Left, 0, travel);
        int offset = (int)Math.Round((double)x / travel
            * Math.Max(0, _totalBreadcrumbWidth - _breadcrumbViewport.Width));
        ScrollBreadcrumbs(offset - _scrollOffset);
    }

    private void StopScrollbarDrag()
    {
        if (!_draggingScrollbar) return;
        _draggingScrollbar = false;
        Capture = false;
        Invalidate();
    }

    private void PaintOverflowFades(Graphics graphics)
    {
        int width = Math.Min(LogicalToDeviceUnits(12), _breadcrumbViewport.Width / 3);
        if (width <= 0) return;
        Color transparent = Color.FromArgb(0, BackColor);
        if (_scrollOffset > 0)
        {
            var bounds = new Rectangle(_breadcrumbViewport.Left, _breadcrumbViewport.Top,
                width, _breadcrumbViewport.Height);
            using var fade = new LinearGradientBrush(bounds, BackColor, transparent, LinearGradientMode.Horizontal);
            graphics.FillRectangle(fade, bounds);
        }
        if (_scrollOffset < _totalBreadcrumbWidth - _breadcrumbViewport.Width)
        {
            var bounds = new Rectangle(_breadcrumbViewport.Right - width, _breadcrumbViewport.Top,
                width, _breadcrumbViewport.Height);
            using var fade = new LinearGradientBrush(bounds, transparent, BackColor, LinearGradientMode.Horizontal);
            graphics.FillRectangle(fade, bounds);
        }
    }

    private void ScrollToNextFolder(int direction)
    {
        if (_editing) return;
        if (_revealCurrentFolder) Refresh();
        if (_totalBreadcrumbWidth <= _breadcrumbViewport.Width) return;
        if (direction > 0)
        {
            foreach (var segment in _segs)
                if (segment.Hit.Right > _breadcrumbViewport.Right)
                {
                    ScrollBreadcrumbs(Math.Min(_breadcrumbViewport.Width,
                        segment.Hit.Right - _breadcrumbViewport.Right));
                    return;
                }
            ScrollBreadcrumbs(_totalBreadcrumbWidth - _breadcrumbViewport.Width - _scrollOffset);
        }
        else
        {
            for (int index = _segs.Count - 1; index >= 0; index--)
                if (_segs[index].Hit.Left < _breadcrumbViewport.Left)
                {
                    ScrollBreadcrumbs(-Math.Min(_breadcrumbViewport.Width,
                        _breadcrumbViewport.Left - _segs[index].Hit.Left));
                    return;
                }
            ScrollBreadcrumbs(-Math.Min(_breadcrumbViewport.Width, _scrollOffset));
        }
    }

    private void ScrollBreadcrumbs(int distance)
    {
        if (_editing || _breadcrumbViewport.Width <= 0) return;
        int offset = Math.Clamp(_scrollOffset + distance, 0,
            Math.Max(0, _totalBreadcrumbWidth - _breadcrumbViewport.Width));
        if (offset == _scrollOffset) return;
        _scrollOffset = offset;
        UpdateScrollbarThumb();
        PositionBreadcrumbHits();
        _revealCurrentFolder = false;
        _hovered = _hoveredSep = -1;
        _toolTip.Hide(this);
        // Translate hit targets even when Windows defers painting an occluded
        // control. Refresh the visible bar before accepting another click.
        Refresh();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        ScrollWithWheel(e);
    }

    private void ScrollWithWheel(MouseEventArgs e, bool horizontal = false)
    {
        if (!_editing && _revealCurrentFolder && IsHandleCreated) Refresh();
        if (_editing || _totalBreadcrumbWidth <= _breadcrumbViewport.Width) return;
        int distance = (int)Math.Round((double)e.Delta * LogicalToDeviceUnits(96)
            / SystemInformation.MouseWheelScrollDelta);
        ScrollBreadcrumbs(horizontal ? distance : -distance);
        if (e is HandledMouseEventArgs handled) handled.Handled = true;
    }

    protected override void WndProc(ref Message m)
    {
        const int WmMouseHorizontalWheel = 0x020E;
        if (m.Msg == WmMouseHorizontalWheel && !_editing
            && _totalBreadcrumbWidth > _breadcrumbViewport.Width)
        {
            int delta = unchecked((short)(m.WParam.ToInt64() >> 16));
            ScrollWithWheel(new MouseEventArgs(MouseButtons.None, 0, 0, 0, delta), horizontal: true);
            m.Result = IntPtr.Zero;
            return;
        }
        base.WndProc(ref m);
    }

    /// <summary>
    /// Paints the Recycle Bin button ahead of the breadcrumbs and returns the x
    /// coordinate for the first segment.
    /// </summary>
    private int PaintRecycleBinButton(Graphics g)
    {
        _binHit = new Rectangle(LeftMgn, 0, BinSize + SegPadH, _navigationHeight);

        if (_binHovered)
        {
            var pill = new Rectangle(_binHit.X, SegPadV, _binHit.Width,
                _binHit.Height - SegPadV * 2);
            using var brush = new SolidBrush(ThemeManager.AccentHover);
            using var path  = MakeRoundRect(pill, HoverR);
            g.FillPath(brush, path);
        }

        TextRenderer.DrawText(g, RecycleBinGlyph.ToString(), _glyphFont, _binHit,
            _binHovered ? ThemeManager.AccentText : ThemeManager.Text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        return _binHit.Right + BinGap;
    }

    public void ApplyTheme()
    {
        BackColor = ThemeManager.NavigationSurface;
        ForeColor = ThemeManager.Text;
        _editor.BackColor = ThemeManager.NavigationSurface;
        _editor.ForeColor = ThemeManager.Text;
        _historyButton.BackColor = ThemeManager.NavigationSurface;
        _historyButton.ForeColor = ThemeManager.MutedText;
        _historyButton.FlatAppearance.MouseOverBackColor = ThemeManager.AccentHover;
        _historyButton.FlatAppearance.MouseDownBackColor = ThemeManager.AccentHover;
        _historyPopup?.ApplyTheme();
        _folderPopup?.ApplyTheme();
        Invalidate(true);
    }

    private static GraphicsPath MakeRoundRect(Rectangle r, int radius)
    {
        int d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        var p = new GraphicsPath();
        p.AddArc(r.X,         r.Y,          d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y,          d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d,   0, 90);
        p.AddArc(r.X,         r.Bottom - d, d, d,  90, 90);
        p.CloseFigure();
        return p;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_editing) return;
        if (_revealCurrentFolder) Refresh();
        if (_draggingScrollbar)
        {
            DragScrollbarTo(e.X);
            Cursor = Cursors.SizeWE;
            return;
        }
        bool scrollbarHovered = _scrollTrack.Contains(e.Location);
        if (scrollbarHovered != _scrollbarHovered)
        {
            _scrollbarHovered = scrollbarHovered;
            Invalidate(_scrollTrack);
        }
        bool binHovered = _binHit.Contains(e.Location);
        bool thisPcHovered = _breadcrumbViewport.Contains(e.Location) && _thisPcHit.Contains(e.Location);
        bool thisPcSeparatorHovered = _breadcrumbViewport.Contains(e.Location) && _thisPcSeparatorHit.Contains(e.Location);
        int h  = binHovered ? -1 : HitTest(e.Location);
        int hs = h < 0 ? HitTestSep(e.Location) : -1;
        Cursor = binHovered || thisPcHovered || thisPcSeparatorHovered || h >= 0 || hs >= 0 ? Cursors.Hand
            : scrollbarHovered ? Cursors.SizeWE : Cursors.IBeam;
        if (binHovered == _binHovered && thisPcHovered == _thisPcHovered
            && thisPcSeparatorHovered == _thisPcSeparatorHovered && h == _hovered && hs == _hoveredSep) return;
        _toolTip.Hide(this);
        if (binHovered) ShowRecycleBinToolTip(show: true);
        else if (thisPcHovered || thisPcSeparatorHovered)
            _toolTip.Show("Show drives and folders in This PC", this, _thisPcHit.Left, Height - 1, 5000);
        else if (h >= 0)
            _toolTip.Show(GetSegmentPath(h), this,
                Math.Max(_breadcrumbViewport.Left, _segs[h].Hit.Left), Height - 1, 5000);
        _binHovered = binHovered;
        _thisPcHovered = thisPcHovered;
        _thisPcSeparatorHovered = thisPcSeparatorHovered;
        _hovered    = h;
        _hoveredSep = hs;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        bool changed = _hovered != -1 || _hoveredSep != -1 || _binHovered || _scrollbarHovered
            || _thisPcHovered || _thisPcSeparatorHovered;
        _toolTip.Hide(this);
        _binHovered = false;
        _thisPcHovered = _thisPcSeparatorHovered = false;
        _scrollbarHovered = false;
        _hovered    = -1;
        _hoveredSep = -1;
        Cursor = _draggingScrollbar ? Cursors.SizeWE : Cursors.IBeam;
        if (changed) Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (_editing || e.Button != MouseButtons.Left) return;
        if (_revealCurrentFolder) Refresh();
        if (_scrollTrack.Contains(e.Location))
        {
            _dragPointerOffset = _scrollThumb.Contains(e.Location)
                ? e.X - _scrollThumb.Left : _scrollThumb.Width / 2;
            _draggingScrollbar = true;
            _hovered = _hoveredSep = -1;
            _toolTip.Hide(this);
            Focus();
            Capture = true;
            DragScrollbarTo(e.X);
            Cursor = Cursors.SizeWE;
            Invalidate(_scrollTrack);
            return;
        }
        if (_binHit.Contains(e.Location)) { ShowRecycleBinMenu(); return; }
        if (_breadcrumbViewport.Contains(e.Location)
            && (_thisPcHit.Contains(e.Location) || _thisPcSeparatorHit.Contains(e.Location)))
        {
            ShowFolderPopup(ThisPcFolderSource.RootPath, _thisPcSource,
                Math.Max(_breadcrumbViewport.Left, _thisPcSeparatorHit.Left), "This PC");
            return;
        }
        int h = HitTest(e.Location);
        if (h >= 0) { Navigate?.Invoke(this, GetSegmentPath(h)); return; }
        int hs = HitTestSep(e.Location);
        if (hs >= 0) { ShowSeparatorMenu(hs); return; }
        SwitchToEdit();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left) StopScrollbarDrag();
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture) StopScrollbarDrag();
    }

    private void ShowRecycleBinToolTip(bool show)
    {
        if (show)
            _toolTip.Show("Recycle Bin", this, _binHit.Left, _binHit.Bottom - 1);
        else
            _toolTip.Hide(this);
    }

    private void HideRecycleBinToolTip()
    {
        _toolTip.Hide(this);
        _binHovered = false;
    }

    private int HitTest(Point pt)
    {
        if (_editing || !_breadcrumbViewport.Contains(pt)) return -1;
        int index = FindBreadcrumbCell(pt.X);
        return index < _segs.Count && _segs[index].Hit.Contains(pt) ? index : -1;
    }

    private int HitTestSep(Point pt)
    {
        if (_editing || !_breadcrumbViewport.Contains(pt)) return -1;
        int index = FindBreadcrumbCell(pt.X);
        return index < _seps.Count && _seps[index].Hit.Contains(pt) ? index : -1;
    }

    private void SwitchToEdit()
    {
        CloseFolderPopup();
        StopScrollbarDrag();
        HideRecycleBinToolTip();
        _scrollTrack = _scrollThumb = Rectangle.Empty;
        // File-system autocomplete initializes Windows shell services when the
        // TextBox handle is created. Defer that cold-start cost until the user
        // actually opens the address editor.
        if (!_autoCompleteInitialized)
        {
            _editor.AutoCompleteSource = AutoCompleteSource.FileSystemDirectories;
            _editor.AutoCompleteMode = AutoCompleteMode.SuggestAppend;
            _autoCompleteInitialized = true;
        }

        _editing        = true;
        _editor.Text    = _path;
        _editor.Visible = true;
        _historyButton.Visible = true;
        _editor.Focus();
        _editor.SelectAll();
        Invalidate();
        // Explorer immediately exposes recent locations while the address is editable.
        BeginInvoke(() =>
        {
            if (_editing && !IsDisposed && !Disposing)
                ShowHistoryMenu();
        });
    }

    private void SwitchToNav()
    {
        _editing        = false;
        _historyPopup?.Close();
        _historyPopup = null;
        _editor.Visible = false;
        _historyButton.Visible = false;
        _hovered        = -1;
        _hoveredSep     = -1;
        _revealCurrentFolder = true;
        HideRecycleBinToolTip();
        Invalidate();
    }

    internal void DismissHistoryPopup()
    {
        if (_historyPopup?.Visible == true)
            _historyPopup.Close();
    }

    private void ClearEditor()
    {
        _editor.Clear();
        _editor.Focus();
    }

    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyData is Keys.Up or Keys.Down)
        {
            e.SuppressKeyPress = true;
            ShowHistoryMenu();
            if (_historyPopup?.MoveSelection(e.KeyCode == Keys.Down ? 1 : -1) is not { } path) return;
            _selectingHistory = true;
            try
            {
                _editor.Text = path;
                _editor.SelectAll();
            }
            finally { _selectingHistory = false; }
        }
        else if (e.KeyCode == Keys.Return)
        {
            e.SuppressKeyPress = true;
            CommitEditorPath();
        }
        else if (e.KeyCode == Keys.Escape)
        {
            e.SuppressKeyPress = true;
            SwitchToNav();
        }
    }

    private void OnEditorPreviewKeyDown(object? sender, PreviewKeyDownEventArgs e)
    {
        if (e.KeyData is Keys.Up or Keys.Down) e.IsInputKey = true;
    }

    private void OnEditorTextChanged(object? sender, EventArgs e)
    {
        if (!_selectingHistory) _historyPopup?.ClearSelection();
    }

    private void CommitEditorPath(string? selectedPath = null)
    {
        string typed = (selectedPath ?? _editor.Text).Trim();
        _committingEdit = true;
        try { SwitchToNav(); }
        finally { _committingEdit = false; }
        if (typed.Length == 0) return;
        Navigate?.Invoke(this, Environment.ExpandEnvironmentVariables(typed));
    }

    private void ShowHistoryMenu()
    {
        if (!_editing || _historyPopup is { IsDisposed: false, Visible: true }) return;

        // Include the current path, as Explorer does. This also gives a newly
        // used pane a visible dropdown before it has accumulated older entries.
        string[] entries = _history.ToArray();
        if (entries.Length == 0) return;

        int itemHeight = LogicalToDeviceUnits(32);
        var popup = new HistoryPopup(
            entries,
            Math.Max(LogicalToDeviceUnits(240), ClientSize.Width),
            itemHeight,
            _editorFont);
        popup.PathChosen += (_, path) => CommitEditorPath(path);
        popup.FormClosed += (_, _) =>
        {
            if (!ReferenceEquals(_historyPopup, popup)) return;
            _historyPopup = null;
            if (!_editing || IsDisposed || Disposing) return;
            BeginInvoke(() =>
            {
                if (_editing && _historyPopup is null && !IsDisposed && !Disposing)
                    SwitchToNav();
            });
        };
        HistoryPopup? previousPopup = _historyPopup;
        _historyPopup = popup;
        previousPopup?.Close();

        Point location = PointToScreen(new Point(0, Height - 1));
        Rectangle workingArea = Screen.FromControl(this).WorkingArea;
        if (location.X + popup.Width > workingArea.Right)
            location.X = workingArea.Right - popup.Width;
        if (location.Y + popup.Height > workingArea.Bottom)
            location.Y = PointToScreen(Point.Empty).Y - popup.Height + 1;
        popup.Location = location;
        popup.Show(FindForm());
    }

    private void AddToHistory(string path)
    {
        string candidate = path.Trim();
        if (candidate.Length == 0) return;
        _history.RemoveAll(existing => PathsEqual(existing, candidate));
        _history.Insert(0, candidate);
        if (_history.Count > MaxHistoryEntries)
            _history.RemoveRange(MaxHistoryEntries, _history.Count - MaxHistoryEntries);
    }

    private static bool PathsEqual(string first, string second) =>
        string.Equals(
            first.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            second.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);

    private sealed class HistoryPopup : Form
    {
        private readonly ListBox _list;
        private readonly int _cornerRadius;

        internal event EventHandler<string>? PathChosen;

        internal HistoryPopup(
            IReadOnlyList<string> entries, int width, int itemHeight, Font font)
        {
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Width = width;
            Height = Math.Min(entries.Count, 12) * itemHeight + 7;
            Padding = new Padding(1, 1, 1, 5);
            BackColor = ThemeManager.Surface;
            _cornerRadius = Math.Max(8,
                PopupVisuals.CornerRadiusLogical * DeviceDpi / 96);

            _list = new ListBox
            {
                Dock = DockStyle.Fill,
                BorderStyle = BorderStyle.None,
                IntegralHeight = false,
                DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = itemHeight,
                Font = font,
                BackColor = ThemeManager.Surface,
                ForeColor = ThemeManager.Text,
                HorizontalScrollbar = false,
            };
            foreach (string entry in entries) _list.Items.Add(entry);
            _list.DrawItem += DrawHistoryItem;
            _list.MouseMove += (_, e) =>
            {
                int index = _list.IndexFromPoint(e.Location);
                if (index >= 0 && _list.SelectedIndex != index)
                    _list.SelectedIndex = index;
            };
            _list.MouseDown += (_, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                int index = _list.IndexFromPoint(e.Location);
                if (index < 0 || index >= _list.Items.Count) return;

                // A non-activating popup must commit on mouse-down: waiting for
                // MouseClick allows the address editor's focus-loss callback to
                // close the popup before the item can be chosen.
                _list.SelectedIndex = index;
                ChooseSelectedPath();
            };
            _list.KeyDown += (_, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    ChooseSelectedPath();
                }
                else if (e.KeyCode == Keys.Escape)
                {
                    e.SuppressKeyPress = true;
                    Close();
                }
            };
            Controls.Add(_list);
        }

        // Keep the address TextBox focused so the user can type as soon as edit
        // mode opens. The list still receives mouse clicks to select a history item.
        protected override bool ShowWithoutActivation => true;

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            PopupVisuals.DisableNonClientShadow(Handle);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            UpdateRegion();
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (IsHandleCreated) UpdateRegion();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using GraphicsPath path = PopupVisuals.CreateBottomRoundedPath(
                new RectangleF(0.5f, 0.5f, Math.Max(1, Width - 1f),
                    Math.Max(1, Height - 1f)), _cornerRadius);
            using var pen = new Pen(ThemeManager.Border);
            SmoothingMode oldMode = e.Graphics.SmoothingMode;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.DrawPath(pen, path);
            e.Graphics.SmoothingMode = oldMode;
        }

        internal void ApplyTheme()
        {
            BackColor = ThemeManager.Surface;
            _list.BackColor = ThemeManager.Surface;
            _list.ForeColor = ThemeManager.Text;
            Invalidate(true);
        }

        internal string? MoveSelection(int direction)
        {
            int count = _list.Items.Count;
            if (count == 0) return null;
            _list.SelectedIndex = _list.SelectedIndex < 0
                ? direction > 0 ? 0 : count - 1
                : Math.Clamp(_list.SelectedIndex + direction, 0, count - 1);
            return _list.SelectedItem as string;
        }

        internal void ClearSelection() => _list.ClearSelected();

        private void ChooseSelectedPath()
        {
            if (_list.SelectedItem is not string path) return;
            PathChosen?.Invoke(this, path);
            Close();
        }

        private void DrawHistoryItem(object? sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _list.Items.Count) return;
            bool selected = (e.State & DrawItemState.Selected) != 0;
            using (var background = new SolidBrush(
                selected ? ThemeManager.MenuHighlight : ThemeManager.Surface))
                e.Graphics.FillRectangle(background, e.Bounds);

            string text = _list.Items[e.Index]?.ToString() ?? string.Empty;
            int left = Math.Max(8, DeviceDpi * 10 / 96);
            var textBounds = new Rectangle(
                e.Bounds.Left + left, e.Bounds.Top,
                Math.Max(1, e.Bounds.Width - left * 2), e.Bounds.Height);
            TextRenderer.DrawText(
                e.Graphics, text, _list.Font, textBounds, ThemeManager.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis |
                TextFormatFlags.NoPrefix);
        }

        private void UpdateRegion()
        {
            if (Width <= 0 || Height <= 0) return;
            using GraphicsPath path = PopupVisuals.CreateBottomRoundedPath(
                new Rectangle(0, 0, Width, Height), _cornerRadius);
            Region? previous = Region;
            Region = new Region(path);
            previous?.Dispose();
        }

    }

    private void ShowRecycleBinMenu()
    {
        // File Explorer disables its Bin commands while the Bin is empty. If the
        // count cannot be read, leave the commands enabled and let Windows report
        // the failure.
        bool hasItems = !RecycleBinService.TryGetItemCount(out long itemCount)
            || itemCount > 0;

        var menu = new ContextMenuStrip { Font = _font };
        menu.Items.Add("Open Recycle Bin", null, (_, _) =>
            BeginInvoke(() => RecycleBinActionRequested?.Invoke(this, RecycleBinAction.Open)));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Restore all items", null, (_, _) =>
            BeginInvoke(() => RecycleBinActionRequested?.Invoke(this, RecycleBinAction.RestoreAll)))
            .Enabled = hasItems;
        menu.Items.Add("Empty Recycle Bin", null, (_, _) =>
            BeginInvoke(() => RecycleBinActionRequested?.Invoke(this, RecycleBinAction.Empty)))
            .Enabled = hasItems;

        ThemeManager.ApplyToolStrip(menu);

        menu.Show(this, new Point(_binHit.Left, Height));
    }

    private void ShowSeparatorMenu(int sepIndex)
    {
        if (sepIndex < 0 || sepIndex >= _seps.Count) return;
        int segIdx = _seps[sepIndex].SegIndex;
        if (segIdx < 0 || segIdx >= _segs.Count) return;

        int x = Math.Clamp(_seps[sepIndex].Hit.Left, _breadcrumbViewport.Left,
            Math.Max(_breadcrumbViewport.Left, _breadcrumbViewport.Right - 1));
        ShowFolderPopup(GetSegmentPath(segIdx), _folderSource, x);
    }

    private void ShowFolderPopup(string parentPath, IBreadcrumbFolderSource source, int x, string? displayName = null)
    {
        CloseFolderPopup();
        string openedPath = _path;
        var popup = new BreadcrumbFolderPopup(parentPath, source, displayName);
        _folderPopup = popup;
        popup.FormClosed += (_, _) =>
        {
            if (ReferenceEquals(_folderPopup, popup)) _folderPopup = null;
        };
        popup.FolderChosen += (_, target) =>
        {
            // Navigate after the popup has released focus and closed completely.
            if (IsDisposed || Disposing || !IsHandleCreated) return;
            BeginInvoke(() =>
            {
                if (!IsDisposed && !Disposing && _path == openedPath)
                    Navigate?.Invoke(this, target);
            });
        };
        popup.ShowBelow(this, new Point(x, Height));
    }

    private void CloseFolderPopup()
    {
        BreadcrumbFolderPopup? previous = _folderPopup;
        _folderPopup = null;
        previous?.Close();
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        CloseFolderPopup();
        base.OnHandleDestroyed(e);
    }

    private void BuildSegments()
    {
        _segs.Clear();
        _segmentsDirty = false;
        _measurementsDirty = true;
        _breadcrumbPath = string.Empty;
        if (ShellLocation.IsVirtualFolder(_path))
        {
            _breadcrumbPath = _path;
            _segs.Add((Rectangle.Empty, _path.Length, ShellLocation.GetDisplayName(_path)));
            return;
        }
        try
        {
            _breadcrumbPath = Path.GetFullPath(_path);
            int rootLength = Path.GetPathRoot(_breadcrumbPath)?.Length ?? 0;
            if (rootLength > 0)
            {
                string root = _breadcrumbPath[..rootLength].TrimEnd(Path.DirectorySeparatorChar);
                _segs.Add((Rectangle.Empty, rootLength, root));
            }
            int start = rootLength;
            while (start < _breadcrumbPath.Length)
            {
                int separator = _breadcrumbPath.AsSpan(start).IndexOfAny(
                    Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                int end = separator < 0 ? _breadcrumbPath.Length : start + separator;
                if (end > start)
                    _segs.Add((Rectangle.Empty, end, _breadcrumbPath[start..end]));
                start = end + 1;
            }
        }
        catch (Exception ex) when (
            ex is ArgumentException or
            NotSupportedException or
            IOException or
            UnauthorizedAccessException)
        {
            AppLog.Debug(ex, nameof(BuildSegments),
                $"Could not construct breadcrumbs for \"{_path}\".");
        }
        catch (Exception ex)
        {
            AppLog.Warn(ex, nameof(BuildSegments),
                $"Unexpected failure constructing breadcrumbs for \"{_path}\".");
        }
    }
}
