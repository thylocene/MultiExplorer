namespace MultiExplorer;

public sealed partial class PathBar
{
    private void PaintThisPc(Graphics graphics)
    {
        if (!_thisPcHit.IntersectsWith(_breadcrumbViewport)
            && !_thisPcSeparatorHit.IntersectsWith(_breadcrumbViewport)) return;
        if (_thisPcHovered)
        {
            var pill = new Rectangle(_thisPcHit.X, SegPadV, _thisPcHit.Width,
                Math.Max(1, _thisPcHit.Height - SegPadV * 2));
            using var brush = new SolidBrush(ThemeManager.AccentHover);
            using var path = MakeRoundRect(pill, HoverR);
            graphics.FillPath(brush, path);
        }
        TextRenderer.DrawText(graphics, "This PC", Font,
            new Point(_thisPcHit.Left + SegPadH, (_navigationHeight - _breadcrumbTextHeight) / 2),
            _thisPcHovered ? ThemeManager.AccentText : ThemeManager.Text,
            MeasureTextFlags | TextFormatFlags.PreserveGraphicsClipping);
        PaintSeparator(graphics, _thisPcSeparatorHit, _thisPcSeparatorHovered);
    }

    private void PaintSeparator(Graphics graphics, Rectangle hit, bool hovered)
    {
        if (hovered)
        {
            var pill = new Rectangle(hit.X, SegPadV, hit.Width, Math.Max(1, hit.Height - SegPadV * 2));
            using var brush = new SolidBrush(ThemeManager.AccentHover);
            using var path = MakeRoundRect(pill, HoverR);
            graphics.FillPath(brush, path);
        }
        float top = (_navigationHeight - _separatorHeight) / 2f;
        float left = hit.Left + SepPadH + Math.Max(1f, DeviceDpi / 96f);
        using var pen = new Pen(hovered ? ThemeManager.AccentText : ThemeManager.MutedText,
            Math.Max(1.4f, DeviceDpi / 96f * 1.4f))
        {
            LineJoin = System.Drawing.Drawing2D.LineJoin.Round,
            StartCap = System.Drawing.Drawing2D.LineCap.Round,
            EndCap = System.Drawing.Drawing2D.LineCap.Round,
        };
        graphics.DrawLines(pen,
        [
            new PointF(left, top),
            new PointF(left + _separatorWidth - 1, top + _separatorHeight / 2f),
            new PointF(left, top + _separatorHeight),
        ]);
    }
}
