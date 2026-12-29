namespace MultiExplorer;

internal sealed class DifferenceOverviewNavigationEventArgs(int row) : EventArgs
{
    internal int Row { get; } = row;
}

/// <summary>Whole-file change markers and the current viewport; painting is bounded.</summary>
internal sealed class DifferenceOverviewControl : Control
{
    private DifferenceOverviewData _data = DifferenceOverviewData.Empty;
    private int _firstVisible;
    private int _visibleRows;
    private int _currentRow;
    internal event EventHandler<DifferenceOverviewNavigationEventArgs>? NavigationRequested;

    internal DifferenceOverviewControl()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw
            | ControlStyles.Selectable, true);
    }

    internal DifferenceOverviewData Data => _data;
    internal int FirstVisibleRow => _firstVisible;
    internal int VisibleRows => _visibleRows;

    internal void SetData(DifferenceOverviewData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (InvokeRequired) { Invoke(new Action(() => SetData(data))); return; }
        _data = data;
        _firstVisible = _visibleRows = _currentRow = 0;
        Invalidate();
    }

    internal void SetViewport(int first, int count, int current)
    {
        if (InvokeRequired) { Invoke(new Action(() => SetViewport(first, count, current))); return; }
        first = Math.Clamp(first, 0, Math.Max(0, _data.RowCount - 1));
        count = Math.Clamp(count, 0, _data.RowCount - first);
        current = Math.Clamp(current, 0, Math.Max(0, _data.RowCount - 1));
        if ((_firstVisible, _visibleRows, _currentRow) == (first, count, current)) return;
        (_firstVisible, _visibleRows, _currentRow) = (first, count, current);
        Invalidate();
    }

    private Rectangle TrackBounds => Rectangle.Inflate(ClientRectangle, -ScalePixels(2), -ScalePixels(2));
    private int ScalePixels(int value) => Math.Max(1, (int)Math.Round(value * DeviceDpi / 96F));

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(SystemInformation.HighContrast ? SystemColors.Control : ThemeManager.Surface);
        Rectangle track = TrackBounds;
        if (track.Width < 3 || track.Height < 1 || _data.RowCount == 0) return;
        int gap = ScalePixels(2), width = Math.Max(1, (track.Width - gap) / 2);
        using var left = new SolidBrush(SystemInformation.HighContrast ? SystemColors.Highlight
            : ThemeManager.IsDark ? Color.FromArgb(245, 128, 140) : Color.FromArgb(185, 39, 60));
        using var right = new SolidBrush(SystemInformation.HighContrast ? SystemColors.WindowText
            : ThemeManager.IsDark ? Color.FromArgb(102, 214, 143) : Color.FromArgb(24, 126, 65));
        foreach (DifferenceOverviewBucket bucket in _data.Buckets)
        {
            PaintMarker(bucket.LeftFirst, bucket.LeftLast, track.Left, left);
            PaintMarker(bucket.RightFirst, bucket.RightLast, track.Right - width, right);
        }
        using var viewport = new Pen(SystemInformation.HighContrast ? SystemColors.WindowText : ThemeManager.AccentText,
            ScalePixels(1));
        int top = RowY(_firstVisible), bottom = RowY(Math.Min(_data.RowCount, _firstVisible + _visibleRows));
        int height = Math.Min(track.Height, Math.Max(ScalePixels(4), bottom - top));
        top = Math.Clamp(top, track.Top, Math.Max(track.Top, track.Bottom - height));
        e.Graphics.DrawRectangle(viewport, track.Left, top, track.Width - 1, Math.Max(1, height - 1));
        if (Focused) ControlPaint.DrawFocusRectangle(e.Graphics, ClientRectangle, ThemeManager.Text, ThemeManager.Surface);

        int RowY(int row) => track.Top + (int)((long)row * track.Height / _data.RowCount);
        void PaintMarker(int first, int last, int x, Brush brush)
        {
            if (first < 0) return;
            int y = Math.Min(track.Bottom - 1, RowY(first));
            int end = Math.Min(track.Bottom, Math.Max(y + ScalePixels(2), RowY(last + 1)));
            e.Graphics.FillRectangle(brush, x, y, width, Math.Max(1, end - y));
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || !Enabled || _data.RowCount == 0) return;
        Focus();
        Capture = true;
        NavigateAt(e.Location);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (Capture && e.Button == MouseButtons.Left && Enabled) NavigateAt(e.Location);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left) Capture = false;
    }

    private void NavigateAt(Point point)
    {
        Rectangle track = TrackBounds;
        if (_data.RowCount == 0 || track.Height < 1) return;
        int y = Math.Clamp(point.Y - track.Top, 0, Math.Max(0, track.Height - 1));
        int row = (int)((long)y * (_data.RowCount - 1) / Math.Max(1, track.Height - 1));
        int tolerance = (int)Math.Ceiling((double)_data.RowCount * ScalePixels(3) / track.Height);
        row = _data.FindNavigationRow(row, point.X < track.Left + track.Width / 2, tolerance);
        NavigationRequested?.Invoke(this, new(row));
    }

    protected override bool IsInputKey(Keys keyData) => (keyData & Keys.KeyCode) is
        Keys.Up or Keys.Down or Keys.PageUp or Keys.PageDown or Keys.Home or Keys.End || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!Enabled || _data.RowCount == 0) return;
        int row = e.KeyCode switch
        {
            Keys.Home => 0,
            Keys.End => _data.RowCount - 1,
            Keys.Up => _currentRow - 1,
            Keys.Down => _currentRow + 1,
            Keys.PageUp => _currentRow - Math.Max(1, _visibleRows),
            Keys.PageDown => _currentRow + Math.Max(1, _visibleRows),
            _ => -1,
        };
        if (e.KeyCode is not (Keys.Home or Keys.End or Keys.Up or Keys.Down or Keys.PageUp or Keys.PageDown)) return;
        e.Handled = e.SuppressKeyPress = true;
        NavigationRequested?.Invoke(this, new(Math.Clamp(row, 0, _data.RowCount - 1)));
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
}
