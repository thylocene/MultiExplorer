using System.Drawing.Drawing2D;

namespace MultiExplorer;

internal sealed partial class BreadcrumbFolderPopup
{
    private Bitmap? _rowHeightSpacer;
    private bool _appearanceReady;
    private int _hoveredFolderIndex = -1;
    private float AppearanceScale => DeviceDpi / 96F * Math.Max(1F, Font.SizeInPoints / 10F);

    private int AppearancePixels(float logical) => Math.Max(1, (int)Math.Round(logical * AppearanceScale));

    private void UpdateAppearanceMetrics()
    {
        if (!_appearanceReady || _closing) return;
        int height = Math.Clamp(Math.Max(AppearancePixels(34),
            lvwFolders.Font.Height + AppearancePixels(12)), 1, 256);
        if (imlRowHeight.ImageSize.Height != height || _rowHeightSpacer is null)
        {
            imlRowHeight.Images.Clear();
            _rowHeightSpacer?.Dispose();
            imlRowHeight.ImageSize = new Size(1, height);
            _rowHeightSpacer = new Bitmap(1, height);
            imlRowHeight.Images.Add(_rowHeightSpacer);
        }
        float titleSize = Font.SizeInPoints * 1.1F;
        if (titleFont is null || Math.Abs(titleFont.SizeInPoints - titleSize) > 0.01F)
        {
            Font? previous = titleFont;
            titleFont = new Font(Font.FontFamily, titleSize, FontStyle.Bold);
            lblFilter.Font = titleFont;
            previous?.Dispose();
        }
        UpdateFolderColumnWidth();
        Invalidate(true);
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        UpdateAppearanceMetrics();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        UpdateAppearanceMetrics();
        UpdatePopupRegion();
    }

    private void DisposeAppearanceResources() => _rowHeightSpacer?.Dispose();

    private void SearchFocusChanged(object? sender, EventArgs e)
    {
        pnlSearch.Invalidate();
        UpdateStatus();
    }

    private void btnClear_Click(object? sender, EventArgs e)
    {
        txtFilter.Clear();
        txtFilter.Focus();
    }

    private void pnlSearch_Paint(object? sender, PaintEventArgs e)
    {
        e.Graphics.Clear(ThemeManager.Surface);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var bounds = new RectangleF(0.75F, 0.75F,
            Math.Max(1F, pnlSearch.Width - 1.5F), Math.Max(1F, pnlSearch.Height - 1.5F));
        using GraphicsPath path = CreateSoftRectangle(bounds, AppearancePixels(7));
        using var fill = new SolidBrush(ThemeManager.Window);
        using var outline = new Pen(pnlSearch.ContainsFocus ? ThemeManager.AccentText
            : Color.FromArgb(160, ThemeManager.Border), Math.Max(1F, DeviceDpi / 96F));
        e.Graphics.FillPath(fill, path);
        e.Graphics.DrawPath(outline, path);
    }

    private void pnlSearchIcon_Paint(object? sender, PaintEventArgs e)
    {
        float scale = AppearanceScale;
        float left = (pnlSearchIcon.Width - 16F * scale) / 2F;
        float top = (pnlSearchIcon.Height - 16F * scale) / 2F;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(ThemeManager.MutedText, 1.6F * scale)
        {
            StartCap = LineCap.Round, EndCap = LineCap.Round,
        };
        e.Graphics.DrawEllipse(pen, left + scale, top + scale, 9F * scale, 9F * scale);
        e.Graphics.DrawLine(pen, left + 9F * scale, top + 9F * scale,
            left + 14F * scale, top + 14F * scale);
    }

    private void pnlFooter_Paint(object? sender, PaintEventArgs e)
    {
        using var pen = new Pen(Color.FromArgb(100, ThemeManager.Border));
        e.Graphics.DrawLine(pen, 0, 0, pnlFooter.Width, 0);
    }

    private void lvwFolders_DrawItem(object? sender, DrawListViewItemEventArgs e)
    {
        using var brush = new SolidBrush(ThemeManager.Surface);
        e.Graphics.FillRectangle(brush, new Rectangle(0, e.Bounds.Top,
            lvwFolders.ClientSize.Width, e.Bounds.Height));
    }

    private void lvwFolders_DrawSubItem(object? sender, DrawListViewSubItemEventArgs e)
    {
        if (e.ColumnIndex != 0 || e.Item is not { } item) return;
        bool selected = item.Selected;
        bool hovered = item.Index == _hoveredFolderIndex;
        var row = Rectangle.Inflate(e.Bounds, -AppearancePixels(2), -AppearancePixels(3));
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        if (selected || hovered)
        {
            using GraphicsPath path = CreateSoftRectangle(row, AppearancePixels(6));
            using var fill = new SolidBrush(selected ? ThemeManager.AccentHover : ThemeManager.MenuHighlight);
            e.Graphics.FillPath(fill, path);
            if (selected && lvwFolders.Focused)
            {
                using var border = new Pen(Color.FromArgb(150, ThemeManager.AccentText));
                e.Graphics.DrawPath(border, path);
            }
        }
        int iconSize = AppearancePixels(18);
        var icon = new Rectangle(e.Bounds.Left + AppearancePixels(12),
            e.Bounds.Top + (e.Bounds.Height - iconSize) / 2, iconSize, iconSize);
        DrawFolderGlyph(e.Graphics, icon);
        int textLeft = icon.Right + AppearancePixels(10);
        var text = new Rectangle(textLeft, e.Bounds.Top,
            Math.Max(1, e.Bounds.Right - AppearancePixels(10) - textLeft), e.Bounds.Height);
        TextRenderer.DrawText(e.Graphics, item.Text, lvwFolders.Font, text,
            ThemeManager.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter
                | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis
                | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
    }

    private static void DrawFolderGlyph(Graphics graphics, Rectangle bounds)
    {
        float x = bounds.Left, y = bounds.Top, unit = bounds.Width / 18F;
        using var back = new SolidBrush(ThemeManager.IsDark
            ? Color.FromArgb(100, 155, 195) : Color.FromArgb(86, 151, 203));
        using var front = new SolidBrush(ThemeManager.DetailsFolderIcon);
        using var tab = new GraphicsPath();
        tab.AddPolygon([
            new PointF(x, y + 3F * unit), new PointF(x + 6F * unit, y + 3F * unit),
            new PointF(x + 8F * unit, y + 5F * unit), new PointF(x + 17F * unit, y + 5F * unit),
            new PointF(x + 17F * unit, y + 15F * unit), new PointF(x, y + 15F * unit),
        ]);
        graphics.FillPath(back, tab);
        using GraphicsPath body = CreateSoftRectangle(new RectangleF(x, y + 6F * unit,
            18F * unit, 10F * unit), 1.5F * unit);
        graphics.FillPath(front, body);
    }

    private void lvwFolders_MouseMove(object? sender, MouseEventArgs e)
    {
        int index = lvwFolders.GetItemAt(e.X, e.Y)?.Index ?? -1;
        if (_hoveredFolderIndex == index) return;
        _hoveredFolderIndex = index;
        lvwFolders.Cursor = index >= 0 ? Cursors.Hand : Cursors.Default;
        lvwFolders.Invalidate();
    }

    private void lvwFolders_MouseLeave(object? sender, EventArgs e)
    {
        _hoveredFolderIndex = -1;
        lvwFolders.Cursor = Cursors.Default;
        lvwFolders.Invalidate();
    }

    private static GraphicsPath CreateSoftRectangle(RectangleF bounds, float radius)
    {
        float diameter = Math.Max(1F, Math.Min(radius * 2F, Math.Min(bounds.Width, bounds.Height)));
        var path = new GraphicsPath();
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    private sealed class FolderListView : ListView
    {
        internal FolderListView() => DoubleBuffered = true;
    }
}
