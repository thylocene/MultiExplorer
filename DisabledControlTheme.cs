using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Forms.VisualStyles;
using ContentAlignment = System.Drawing.ContentAlignment;

namespace MultiExplorer;

/// <summary>Readable disabled content without changing availability or document data.</summary>
internal static class DisabledControlTheme
{
    private static readonly ConditionalWeakTable<Control, Binding> Bindings = new();

    internal static void ApplyTo(Control control)
    {
        ArgumentNullException.ThrowIfNull(control);
        if (control is RoundedButton) return;
        if (control is Label or ButtonBase or GroupBox or TextBoxBase or ComboBox)
            Bindings.GetValue(control, static value => new Binding(value));
    }

    private static bool NeedsPaint(Control control) => !control.Enabled && ThemeManager.IsDark
        && !control.IsDisposed && !control.Disposing && !SystemInformation.HighContrast;

    private static Color Background(Control control)
    {
        for (Control? current = control; current is not null; current = current.Parent)
            if (current.BackColor.A == 255) return current.BackColor;
        return ThemeManager.Background;
    }

    private static TextFormatFlags TextFlags(ContentAlignment alignment, bool mnemonic, bool rtl)
    {
        TextFormatFlags flags = TextFormatFlags.WordBreak | TextFormatFlags.PreserveGraphicsClipping
            | TextFormatFlags.PreserveGraphicsTranslateTransform;
        flags |= alignment is ContentAlignment.TopCenter or ContentAlignment.MiddleCenter or ContentAlignment.BottomCenter
            ? TextFormatFlags.HorizontalCenter
            : alignment is ContentAlignment.TopRight or ContentAlignment.MiddleRight or ContentAlignment.BottomRight
                ? TextFormatFlags.Right : TextFormatFlags.Left;
        flags |= alignment is ContentAlignment.MiddleLeft or ContentAlignment.MiddleCenter or ContentAlignment.MiddleRight
            ? TextFormatFlags.VerticalCenter
            : alignment is ContentAlignment.BottomLeft or ContentAlignment.BottomCenter or ContentAlignment.BottomRight
                ? TextFormatFlags.Bottom : TextFormatFlags.Top;
        flags |= mnemonic ? TextFormatFlags.HidePrefix : TextFormatFlags.NoPrefix;
        if (rtl) flags |= TextFormatFlags.RightToLeft;
        return flags;
    }

    private static void PaintManaged(Control control, Graphics graphics)
    {
        if (!NeedsPaint(control)) return;
        Rectangle bounds = control.ClientRectangle;
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        Color background = Background(control);
        bool rtl = control.RightToLeft == RightToLeft.Yes;
        int gap = Math.Max(2, (int)Math.Round(3 * control.DeviceDpi / 96F));
        using var brush = new SolidBrush(background);
        if (control is GroupBox group)
        {
            Size text = TextRenderer.MeasureText(graphics, group.Text, group.Font);
            var caption = new Rectangle(rtl ? Math.Max(0, bounds.Right - text.Width - gap * 3) : gap * 2,
                0, Math.Max(0, Math.Min(bounds.Width - gap * 2, text.Width + gap * 2)), text.Height);
            graphics.FillRectangle(brush, caption);
            TextRenderer.DrawText(graphics, group.Text, group.Font, caption, ThemeManager.DisabledText,
                TextFlags(ContentAlignment.TopLeft, true, rtl));
            return;
        }
        if (control is ButtonBase { Image: not null } or Label { Image: not null }) return;
        graphics.FillRectangle(brush, bounds);
        bounds = Rectangle.FromLTRB(bounds.Left + control.Padding.Left, bounds.Top + control.Padding.Top,
            bounds.Right - control.Padding.Right, bounds.Bottom - control.Padding.Bottom);
        ContentAlignment textAlign;
        bool mnemonic;
        if (control is CheckBox { Appearance: Appearance.Normal } check)
        {
            CheckBoxState state = check.CheckState switch
            {
                CheckState.Checked => CheckBoxState.CheckedDisabled,
                CheckState.Indeterminate => CheckBoxState.MixedDisabled,
                _ => CheckBoxState.UncheckedDisabled,
            };
            Size glyph = CheckBoxRenderer.GetGlyphSize(graphics, state);
            Point point = GlyphLocation(bounds, glyph, check.CheckAlign, rtl);
            CheckBoxRenderer.DrawCheckBox(graphics, point, state);
            bounds = TextBesideGlyph(bounds, glyph, check.CheckAlign, rtl, gap);
            textAlign = check.TextAlign;
            mnemonic = check.UseMnemonic;
        }
        else if (control is RadioButton { Appearance: Appearance.Normal } radio)
        {
            RadioButtonState state = radio.Checked ? RadioButtonState.CheckedDisabled : RadioButtonState.UncheckedDisabled;
            Size glyph = RadioButtonRenderer.GetGlyphSize(graphics, state);
            RadioButtonRenderer.DrawRadioButton(graphics, GlyphLocation(bounds, glyph, radio.CheckAlign, rtl), state);
            bounds = TextBesideGlyph(bounds, glyph, radio.CheckAlign, rtl, gap);
            textAlign = radio.TextAlign;
            mnemonic = radio.UseMnemonic;
        }
        else if (control is ButtonBase button)
        {
            ControlPaint.DrawBorder(graphics, control.ClientRectangle, ThemeManager.Border, ButtonBorderStyle.Solid);
            textAlign = button.TextAlign;
            mnemonic = button.UseMnemonic;
        }
        else if (control is Label label)
        {
            textAlign = label.TextAlign;
            mnemonic = label.UseMnemonic;
        }
        else return;
        TextFormatFlags flags = TextFlags(textAlign, mnemonic, rtl);
        if (control is Label { AutoEllipsis: true }) flags |= TextFormatFlags.EndEllipsis;
        TextRenderer.DrawText(graphics, control.Text, control.Font, bounds, ThemeManager.DisabledText, flags);
    }

    private static bool GlyphOnRight(ContentAlignment alignment, bool rtl) => rtl ^
        alignment is ContentAlignment.TopRight or ContentAlignment.MiddleRight or ContentAlignment.BottomRight;

    private static Point GlyphLocation(Rectangle bounds, Size size, ContentAlignment alignment, bool rtl) => new(
        GlyphOnRight(alignment, rtl) ? bounds.Right - size.Width : bounds.Left,
        alignment is ContentAlignment.TopLeft or ContentAlignment.TopCenter or ContentAlignment.TopRight ? bounds.Top
            : alignment is ContentAlignment.BottomLeft or ContentAlignment.BottomCenter or ContentAlignment.BottomRight
                ? bounds.Bottom - size.Height : bounds.Top + (bounds.Height - size.Height) / 2);

    private static Rectangle TextBesideGlyph(Rectangle bounds, Size glyph, ContentAlignment alignment, bool rtl, int gap) =>
        GlyphOnRight(alignment, rtl)
            ? Rectangle.FromLTRB(bounds.Left, bounds.Top, Math.Max(bounds.Left, bounds.Right - glyph.Width - gap), bounds.Bottom)
            : Rectangle.FromLTRB(Math.Min(bounds.Right, bounds.Left + glyph.Width + gap), bounds.Top, bounds.Right, bounds.Bottom);

    private sealed class Binding : NativeWindow
    {
        private readonly Control _control;
        private EditWindow? _comboEdit;

        internal Binding(Control control)
        {
            _control = control;
            control.Disposed += OnDisposed;
            control.EnabledChanged += OnEnabledChanged;
            if (control is TextBoxBase or ComboBox)
            {
                control.HandleCreated += OnHandleCreated;
                control.HandleDestroyed += OnHandleDestroyed;
                if (control.IsHandleCreated)
                {
                    AssignHandle(control.Handle);
                    AttachComboEdit();
                }
            }
            else control.Paint += OnPaint;
        }

        private void OnPaint(object? sender, PaintEventArgs e) => PaintManaged(_control, e.Graphics);
        private void OnEnabledChanged(object? sender, EventArgs e)
        {
            _control.Invalidate();
        }
        private void OnHandleCreated(object? sender, EventArgs e)
        {
            AssignHandle(_control.Handle);
            AttachComboEdit();
        }
        private void OnHandleDestroyed(object? sender, EventArgs e)
        {
            _comboEdit?.Detach();
            _comboEdit = null;
            ReleaseHandle();
        }
        private void OnDisposed(object? sender, EventArgs e)
        {
            _control.Paint -= OnPaint;
            _control.EnabledChanged -= OnEnabledChanged;
            _control.HandleCreated -= OnHandleCreated;
            _control.HandleDestroyed -= OnHandleDestroyed;
            _control.Disposed -= OnDisposed;
            _comboEdit?.Detach();
            _comboEdit = null;
            if (Handle != IntPtr.Zero) ReleaseHandle();
            Bindings.Remove(_control);
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (!NeedsPaint(_control)) return;
            if (Handle != IntPtr.Zero && m.Msg is 0x000F or 0x0317 or 0x0318)
            {
                using Graphics graphics = m.Msg == 0x000F ? Graphics.FromHwnd(Handle) : Graphics.FromHdc(m.WParam);
                if (m.Msg == 0x0317) TranslateClientOrigin(graphics, _control);
                graphics.SetClip(_control.ClientRectangle);
                if (_control is ComboBox { DropDownStyle: not ComboBoxStyle.Simple } combo)
                    PaintCombo(combo, graphics);
                else if (_control is TextBoxBase textBox)
                    PaintTextBox(textBox, graphics);
            }
        }

        private void AttachComboEdit()
        {
            if (_control is not ComboBox combo || combo.DropDownStyle == ComboBoxStyle.DropDownList) return;
            var info = new ComboInfo { Size = Marshal.SizeOf<ComboInfo>() };
            if (GetComboBoxInfo(combo.Handle, ref info) && info.Edit != IntPtr.Zero)
                _comboEdit = new EditWindow(combo, info.Edit);
        }

    }

    private sealed class EditWindow : NativeWindow
    {
        private readonly ComboBox _owner;
        internal EditWindow(ComboBox owner, IntPtr handle)
        {
            _owner = owner;
            AssignHandle(handle);
        }
        internal void Detach()
        {
            if (Handle != IntPtr.Zero) ReleaseHandle();
        }
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (!NeedsPaint(_owner) || Handle == IntPtr.Zero || m.Msg is not (0x000F or 0x0317 or 0x0318)) return;
            GetClientRect(Handle, out NativeRect client);
            using Graphics graphics = m.Msg == 0x000F ? Graphics.FromHwnd(Handle) : Graphics.FromHdc(m.WParam);
            using var background = new SolidBrush(Background(_owner));
            var bounds = Rectangle.FromLTRB(client.Left, client.Top, client.Right, client.Bottom);
            graphics.FillRectangle(background, bounds);
            TextRenderer.DrawText(graphics, _owner.Text, _owner.Font, bounds, ThemeManager.DisabledText,
                TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix
                | TextFormatFlags.PreserveGraphicsTranslateTransform);
        }
    }

    private static void TranslateClientOrigin(Graphics graphics, Control control)
    {
        if (control.Parent is not { } parent) return;
        Point window = parent.PointToScreen(control.Location);
        Point client = control.PointToScreen(Point.Empty);
        graphics.TranslateTransform(client.X - window.X, client.Y - window.Y);
    }

    private static void PaintTextBox(TextBoxBase textBox, Graphics graphics)
    {
        Rectangle bounds = textBox.ClientRectangle;
        using var background = new SolidBrush(Background(textBox));
        graphics.FillRectangle(background, bounds);
        string text = textBox switch
        {
            TextBox { UseSystemPasswordChar: true } password => new string('\u25cf', Math.Min(password.TextLength, 32768)),
            TextBox { PasswordChar: not '\0' } password => new string(password.PasswordChar, Math.Min(password.TextLength, 32768)),
            MaskedTextBox { UseSystemPasswordChar: true } password => new string('\u25cf', Math.Min(password.TextLength, 32768)),
            MaskedTextBox { PasswordChar: not '\0' } password => new string(password.PasswordChar, Math.Min(password.TextLength, 32768)),
            MaskedTextBox masked => masked.MaskedTextProvider?.ToDisplayString() ?? masked.Text,
            _ => textBox.Text,
        };
        TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.TextBoxControl
            | TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.PreserveGraphicsTranslateTransform;
        if (textBox.RightToLeft == RightToLeft.Yes) flags |= TextFormatFlags.RightToLeft | TextFormatFlags.Right;
        if (textBox.Multiline)
        {
            int first = textBox.GetCharIndexFromPosition(Point.Empty);
            int firstLine = textBox.GetLineFromCharIndex(first);
            int lastLine = textBox.GetLineFromCharIndex(textBox.GetCharIndexFromPosition(
                new Point(Math.Max(0, bounds.Right - 1), Math.Max(0, bounds.Bottom - 1))));
            for (int line = firstLine; line <= lastLine + 1 && line - firstLine < 2048; line++)
            {
                int lineStart = textBox.GetFirstCharIndexFromLine(line);
                if (lineStart < 0 || lineStart >= text.Length) break;
                int next = textBox.GetFirstCharIndexFromLine(line + 1);
                int end = next < 0 ? text.Length : Math.Min(next, text.Length);
                Point lineOrigin = textBox.GetPositionFromCharIndex(lineStart);
                if (lineOrigin.Y >= bounds.Bottom) break;
                int visible = textBox.GetCharIndexFromPosition(new Point(0, lineOrigin.Y + textBox.Font.Height / 2));
                int start = Math.Clamp(visible - 1, lineStart, Math.Max(lineStart, end - 1));
                Point origin = textBox.GetPositionFromCharIndex(start);
                int length = Math.Min(32768, end - start);
                while (length > 0 && text[start + length - 1] is '\r' or '\n') length--;
                var lineBounds = new Rectangle(origin.X, origin.Y, Math.Max(1, bounds.Right - origin.X), textBox.Font.Height);
                TextRenderer.DrawText(graphics, text.Substring(start, length), textBox.Font, lineBounds,
                    ThemeManager.DisabledText, flags | TextFormatFlags.SingleLine);
            }
            return;
        }
        else
        {
            int start = Math.Clamp(textBox.GetCharIndexFromPosition(Point.Empty) - 1, 0, text.Length);
            Point origin = textBox.GetPositionFromCharIndex(start);
            text = text.Substring(start, Math.Min(32768, text.Length - start));
            bounds = new Rectangle(origin.X, origin.Y, Math.Max(1, bounds.Right - origin.X), textBox.Font.Height);
            flags |= TextFormatFlags.SingleLine;
        }
        TextRenderer.DrawText(graphics, text, textBox.Font, bounds, ThemeManager.DisabledText, flags);
    }

    private static void PaintCombo(ComboBox combo, Graphics graphics)
    {
        Rectangle bounds = combo.ClientRectangle;
        using var background = new SolidBrush(Background(combo));
        graphics.FillRectangle(background, bounds);
        ControlPaint.DrawBorder(graphics, bounds, ThemeManager.Border, ButtonBorderStyle.Solid);
        int arrowWidth = Math.Min(bounds.Width, Math.Max(16, (int)Math.Round(20 * combo.DeviceDpi / 96F)));
        bool rtl = combo.RightToLeft == RightToLeft.Yes;
        var text = Rectangle.FromLTRB(rtl ? arrowWidth : 4, 1,
            Math.Max(rtl ? arrowWidth : 4, bounds.Width - (rtl ? 4 : arrowWidth)), Math.Max(1, bounds.Height - 1));
        TextRenderer.DrawText(graphics, combo.Text, combo.Font, text, ThemeManager.DisabledText,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis
            | TextFormatFlags.PreserveGraphicsTranslateTransform
            | TextFormatFlags.NoPrefix | (rtl ? TextFormatFlags.Right | TextFormatFlags.RightToLeft : TextFormatFlags.Left));
        float x = rtl ? arrowWidth / 2F : bounds.Right - arrowWidth / 2F;
        float y = bounds.Height / 2F;
        float size = Math.Max(2, 3 * combo.DeviceDpi / 96F);
        using var pen = new Pen(ThemeManager.DisabledText, Math.Max(1, combo.DeviceDpi / 96F));
        graphics.DrawLines(pen, [new PointF(x - size, y - size / 2), new PointF(x, y + size / 2), new PointF(x + size, y - size / 2)]);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { internal int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ComboInfo
    {
        internal int Size;
        internal NativeRect Item, Button;
        internal uint ButtonState;
        internal IntPtr Combo, Edit, List;
    }
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetComboBoxInfo(IntPtr window, ref ComboInfo info);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr window, out NativeRect rectangle);
}
