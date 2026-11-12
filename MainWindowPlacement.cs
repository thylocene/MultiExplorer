using System.Drawing;

namespace MultiExplorer;

internal static class MainWindowPlacement
{
    internal static Rectangle FitToWorkingArea(
        Rectangle? savedBounds, Rectangle workingArea, Size minimumSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workingArea.Width, nameof(workingArea));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workingArea.Height, nameof(workingArea));

        int width = Math.Max(minimumSize.Width, Math.Min(workingArea.Width,
            savedBounds?.Width ?? (int)(workingArea.Width * 0.8)));
        int height = Math.Max(minimumSize.Height, Math.Min(workingArea.Height,
            savedBounds?.Height ?? (int)(workingArea.Height * 0.8)));
        int x = savedBounds?.X ?? workingArea.Left + (workingArea.Width - width) / 2;
        int y = savedBounds?.Y ?? workingArea.Top + (workingArea.Height - height) / 2;

        // Keep the entire window reachable after a resolution/monitor change.
        // If the application minimum is larger than the screen, keep its title
        // bar at the work-area origin rather than passing invalid clamp limits.
        x = Math.Clamp(x, workingArea.Left, Math.Max(workingArea.Left, workingArea.Right - width));
        y = Math.Clamp(y, workingArea.Top, Math.Max(workingArea.Top, workingArea.Bottom - height));
        return new Rectangle(x, y, width, height);
    }
}
