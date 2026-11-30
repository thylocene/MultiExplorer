namespace MultiExplorer;

/// <summary>A buffered shortcut table using the application's dark scrollbar drawing.</summary>
internal sealed class KeyboardShortcutsGrid : DataGridView
{
    private readonly DarkGridScrollBar[] _scrollBarThemes;
    private (int ShortcutWidth, int ActionWidth, Font Font, Padding Padding)? _measuredLayout;

    internal KeyboardShortcutsGrid()
    {
        DoubleBuffered = true;
        _scrollBarThemes = [new(VerticalScrollBar), new(HorizontalScrollBar)];
    }

    internal void MeasureRows(bool force = false)
    {
        if (ColumnCount < 2) return;
        var layout = (Columns[0].Width, Columns[1].Width, Font, DefaultCellStyle.Padding);
        if (!force && _measuredLayout == layout) return;
        _measuredLayout = layout;
        AutoResizeRows(DataGridViewAutoSizeRowsMode.AllCellsExceptHeaders);
    }

    protected override void OnDataBindingComplete(DataGridViewBindingCompleteEventArgs e)
    {
        base.OnDataBindingComplete(e);
        MeasureRows(force: true);
    }

    protected override void OnColumnWidthChanged(DataGridViewColumnEventArgs e)
    {
        base.OnColumnWidthChanged(e);
        MeasureRows();
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        MeasureRows();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            foreach (DarkGridScrollBar theme in _scrollBarThemes) theme.Dispose();
        base.Dispose(disposing);
    }
}
