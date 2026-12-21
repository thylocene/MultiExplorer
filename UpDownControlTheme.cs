using System.Runtime.CompilerServices;

namespace MultiExplorer;

internal static class UpDownControlTheme
{
    private static readonly ConditionalWeakTable<Control, Binding> Bindings = new();

    internal static void ApplyTo(Control control)
    {
        if (control.Parent is UpDownBase && control is not TextBoxBase)
            Bindings.GetValue(control, static value => new(value));
    }

    private sealed class Binding
    {
        private readonly Control _buttons;
        private int _hovered = -1;

        internal Binding(Control buttons)
        {
            _buttons = buttons;
            buttons.Paint += Paint;
            buttons.MouseMove += (_, e) =>
            {
                int half = e.Y < buttons.Height / 2 ? 0 : 1;
                if (_hovered == half) return;
                _hovered = half;
                buttons.Invalidate();
            };
            buttons.MouseLeave += (_, _) => { _hovered = -1; buttons.Invalidate(); };
            buttons.MouseDown += (_, _) => buttons.Invalidate();
            buttons.MouseUp += (_, _) => buttons.Invalidate();
        }

        private void Paint(object? sender, PaintEventArgs e)
        {
            if (!ThemeManager.IsDark || SystemInformation.HighContrast) return;
            for (int half = 0; half < 2; half++)
            {
                int top = half * _buttons.Height / 2;
                int bottom = (half + 1) * _buttons.Height / 2;
                var bounds = Rectangle.FromLTRB(0, top, _buttons.Width, bottom);
                bool hovered = _buttons.Enabled && _hovered == half;
                Color background = hovered && _buttons.Capture && (Control.MouseButtons & MouseButtons.Left) != 0
                    ? ThemeManager.Pressed : hovered ? ThemeManager.Hover : ThemeManager.Surface;
                using (var brush = new SolidBrush(background)) e.Graphics.FillRectangle(brush, bounds);
                using var pen = new Pen(_buttons.Enabled ? ThemeManager.Text : ThemeManager.DisabledText,
                    Math.Max(1F, _buttons.DeviceDpi / 96F));
                float x = bounds.Width / 2F, y = (top + bottom) / 2F;
                float width = Math.Min(_buttons.LogicalToDeviceUnits(3), Math.Max(1, bounds.Width / 4F));
                float direction = half == 0 ? 1 : -1;
                e.Graphics.DrawLines(pen, [new PointF(x - width, y + direction), new(x, y - direction), new(x + width, y + direction)]);
            }
        }
    }
}
