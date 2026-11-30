namespace MultiExplorer;

/// <summary>Popup position and size in pixels at the recorded monitor DPI.</summary>
public sealed record KeyboardShortcutsPlacement(
    string MonitorName, int OffsetX, int OffsetY, int Width, int Height, int Dpi)
{
    internal Rectangle RestoreBounds(Rectangle workingArea, Size minimumSize, Size defaultSize, int dpi)
    {
        double scale = (double)dpi / (Dpi > 0 ? Dpi : 96);
        var size = new Size(
            (int)Math.Clamp(Width > 0 ? Math.Round(Width * scale) : defaultSize.Width,
                Math.Min(minimumSize.Width, workingArea.Width), workingArea.Width),
            (int)Math.Clamp(Height > 0 ? Math.Round(Height * scale) : defaultSize.Height,
                Math.Min(minimumSize.Height, workingArea.Height), workingArea.Height));
        Point location = new SearchDialogPosition(MonitorName, OffsetX, OffsetY, Dpi)
            .RestoreLocation(workingArea, size, dpi);
        return new Rectangle(location, size);
    }
}
