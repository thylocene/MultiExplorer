using System.ComponentModel;

namespace MultiExplorer;

internal sealed class ThemedToolTip : ToolTip
{
    internal ThemedToolTip()
    {
        OwnerDraw = true;
        Draw += DrawThemed;
    }

    internal ThemedToolTip(IContainer container) : this()
    {
        ArgumentNullException.ThrowIfNull(container);
        container.Add(this);
    }

    private static void DrawThemed(object? sender, DrawToolTipEventArgs e)
    {
        if (!ThemeManager.IsDark || SystemInformation.HighContrast)
        {
            e.DrawBackground();
            e.DrawBorder();
            e.DrawText();
            return;
        }
        using (var background = new SolidBrush(ThemeManager.Surface)) e.Graphics.FillRectangle(background, e.Bounds);
        using (var border = new Pen(ThemeManager.Border))
            e.Graphics.DrawRectangle(border, e.Bounds.X, e.Bounds.Y, Math.Max(0, e.Bounds.Width - 1), Math.Max(0, e.Bounds.Height - 1));
        Rectangle text = Rectangle.Inflate(e.Bounds, -2, -1);
        TextFormatFlags flags = TextFormatFlags.WordBreak | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
        flags |= e.AssociatedControl?.RightToLeft == RightToLeft.Yes
            ? TextFormatFlags.RightToLeft | TextFormatFlags.Right : TextFormatFlags.Left;
        TextRenderer.DrawText(e.Graphics, e.ToolTipText, e.Font, text, ThemeManager.Text, flags);
    }
}
