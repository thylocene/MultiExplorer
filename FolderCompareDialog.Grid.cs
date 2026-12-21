using System.Runtime.InteropServices;

namespace MultiExplorer;

internal sealed partial class FolderCompareDialog
{
    private sealed class ActionComboBoxCell : DataGridViewComboBoxCell
    {
        public ActionComboBoxCell() { }

        public override Type EditType => typeof(ActionComboBoxEditingControl);

        protected override void Paint(Graphics graphics, Rectangle clipBounds,
            Rectangle cellBounds, int rowIndex, DataGridViewElementStates cellState,
            object? value, object? formattedValue, string? errorText,
            DataGridViewCellStyle cellStyle, DataGridViewAdvancedBorderStyle advancedBorderStyle,
            DataGridViewPaintParts paintParts)
        {
            if (!ThemeManager.IsDark || SystemInformation.HighContrast)
            {
                base.Paint(graphics, clipBounds, cellBounds, rowIndex, cellState,
                    value, formattedValue, errorText, cellStyle, advancedBorderStyle, paintParts);
                return;
            }

            // Retain the grid's borders and selected-row background, but avoid
            // the system-coloured combo button drawn by the standard cell.
            base.Paint(graphics, clipBounds, cellBounds, rowIndex, cellState,
                value, formattedValue, errorText, cellStyle, advancedBorderStyle,
                paintParts & ~(DataGridViewPaintParts.ContentBackground | DataGridViewPaintParts.ContentForeground));
            if ((paintParts & DataGridViewPaintParts.ContentForeground) == 0) return;

            int dpi = DataGridView?.DeviceDpi ?? 96;
            int inset = Math.Max(2, (int)Math.Round(3f * dpi / 96f));
            Rectangle content = Rectangle.Inflate(cellBounds, -inset, -inset);
            bool rightToLeft = DataGridView?.RightToLeft == RightToLeft.Yes;
            int buttonWidth = Math.Min(content.Width, (int)Math.Round(17f * dpi / 96f));
            var button = new Rectangle(rightToLeft ? content.Left : content.Right - buttonWidth,
                content.Top, buttonWidth, content.Height);
            Rectangle text = Rectangle.FromLTRB(rightToLeft ? button.Right + inset : content.Left,
                content.Top, rightToLeft ? content.Right : button.Left - inset, content.Bottom);
            bool selected = (cellState & DataGridViewElementStates.Selected) != 0;
            if (text.Width > 0 && text.Height > 0)
                TextRenderer.DrawText(graphics, Convert.ToString(formattedValue), cellStyle.Font,
                    text, selected ? cellStyle.SelectionForeColor : cellStyle.ForeColor,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine
                    | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix
                    | (rightToLeft ? TextFormatFlags.RightToLeft | TextFormatFlags.Right : TextFormatFlags.Left));
            DrawActionArrow(graphics, button, dpi);
        }
    }

    private sealed class ActionComboBoxEditingControl : DataGridViewComboBoxEditingControl
    {
        public ActionComboBoxEditingControl() => ChoiceControlTheme.ApplyTo(this);

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ThemeManager.ApplyNativeWindow(Handle);
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (!ThemeManager.IsDark || SystemInformation.HighContrast
                || m.Msg is not (0x000F or 0x0318) /* WM_PAINT / WM_PRINTCLIENT */) return;

            var info = new ComboBoxInfo { Size = Marshal.SizeOf<ComboBoxInfo>() };
            if (!GetComboBoxInfo(Handle, ref info)) return;
            Rectangle button = Rectangle.FromLTRB(info.Button.Left, info.Button.Top,
                info.Button.Right, info.Button.Bottom);
            using Graphics graphics = m.Msg == 0x0318 && m.WParam != IntPtr.Zero
                ? Graphics.FromHdc(m.WParam) : Graphics.FromHwnd(Handle);
            DrawActionArrow(graphics, button, DeviceDpi);
        }
    }

    private static void DrawActionArrow(Graphics graphics, Rectangle bounds, int dpi)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        using var background = new SolidBrush(ThemeManager.Surface);
        graphics.FillRectangle(background, bounds);
        int halfWidth = Math.Max(2, (int)Math.Round(3f * dpi / 96f));
        halfWidth = Math.Min(halfWidth, Math.Max(1, (bounds.Width - 2) / 2));
        int centerX = bounds.Left + bounds.Width / 2;
        int centerY = bounds.Top + bounds.Height / 2;
        Point[] triangle =
            [new(centerX - halfWidth, centerY - halfWidth / 2),
             new(centerX + halfWidth, centerY - halfWidth / 2),
             new(centerX, centerY + halfWidth / 2 + 1)];
        graphics.FillPolygon(Brushes.White, triangle);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ComboBoxInfo
    {
        internal int Size;
        internal NativeMethods.RECT Item, Button;
        internal uint ButtonState;
        internal IntPtr Combo, Edit, List;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetComboBoxInfo(IntPtr window, ref ComboBoxInfo info);
}
