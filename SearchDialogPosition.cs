namespace MultiExplorer;

/// <summary>A saved monitor-relative position in pixels at the recorded DPI.</summary>
public sealed record SearchDialogPosition(string MonitorName, int OffsetX, int OffsetY, int Dpi)
{
    internal Point RestoreLocation(Rectangle workingArea, Size windowSize, int dpi)
    {
        double scale = (double)dpi / (Dpi > 0 ? Dpi : 96);
        // Clamp in floating point before converting to screen coordinates, so
        // even stale or invalid offsets cannot overflow or strand the dialog.
        return new Point(
            (int)Math.Clamp(workingArea.Left + Math.Round(OffsetX * scale),
                workingArea.Left, Math.Max(workingArea.Left, workingArea.Right - windowSize.Width)),
            (int)Math.Clamp(workingArea.Top + Math.Round(OffsetY * scale),
                workingArea.Top, Math.Max(workingArea.Top, workingArea.Bottom - windowSize.Height)));
    }
}
