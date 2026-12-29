using System.Drawing.Drawing2D;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace MultiExplorer;

/// <summary>Shared choice rendering while the original controls retain input and accessibility.</summary>
internal static class ChoiceControlTheme
{
    private static readonly ConditionalWeakTable<ButtonBase, CheckBoxBinding> CheckBoxes = new();
    private static readonly ConditionalWeakTable<ComboBox, ComboBoxBinding> ComboBoxes = new();
    private static readonly ConditionalWeakTable<TrackBar, TrackBarBinding> TrackBars = new();

    internal static bool ApplyTo(Control control)
    {
        ArgumentNullException.ThrowIfNull(control);
        if (control is ButtonBase check && check is CheckBox { Appearance: Appearance.Normal, Image: null }
            or RadioButton { Appearance: Appearance.Normal, Image: null })
        {
            CheckBoxes.GetValue(check, static value => new(value));
            return true;
        }
        if (control is ComboBox combo)
            ComboBoxes.GetValue(combo, static value => new(value));
        if (control is TrackBar trackBar && trackBar.GetType().Name != "ZoomTrackBar")
            TrackBars.GetValue(trackBar, static value => new(value));
        return false;
    }

    // Custom draw changes the channel and thumb while the native trackbar
    // continues to own keyboard input, dragging, ticks and accessibility.
    private sealed class TrackBarBinding : NativeWindow, IDisposable
    {
        private readonly TrackBar _trackBar;
        private Control? _parent;

        internal TrackBarBinding(TrackBar trackBar)
        {
            _trackBar = trackBar;
            trackBar.ParentChanged += OnParentChanged;
            trackBar.Disposed += OnDisposed;
            BindParent();
        }

        private void OnParentChanged(object? sender, EventArgs e) => BindParent();
        private void OnHandleCreated(object? sender, EventArgs e)
        {
            if (_parent is { } parent) AssignHandle(parent.Handle);
        }
        private void OnHandleDestroyed(object? sender, EventArgs e) => ReleaseHandle();
        private void OnDisposed(object? sender, EventArgs e) => Dispose();

        private void BindParent()
        {
            ReleaseHandle();
            if (_parent is { } previous)
            {
                previous.HandleCreated -= OnHandleCreated;
                previous.HandleDestroyed -= OnHandleDestroyed;
            }
            _parent = _trackBar.Parent;
            if (_parent is not { } parent) return;
            parent.HandleCreated += OnHandleCreated;
            parent.HandleDestroyed += OnHandleDestroyed;
            if (parent.IsHandleCreated) AssignHandle(parent.Handle);
        }

        protected override void WndProc(ref Message message)
        {
            // Read the native notification at its parent so the same treatment
            // works for sliders added after a form has already created its HWND.
            if (message.Msg == 0x004E /* WM_NOTIFY */
                && message.LParam != IntPtr.Zero && ThemeManager.IsDark && !SystemInformation.HighContrast)
            {
                NotificationHeader header = Marshal.PtrToStructure<NotificationHeader>(message.LParam);
                if (header.Code == -12 /* NM_CUSTOMDRAW */
                    && _trackBar.IsHandleCreated && header.Window == _trackBar.Handle)
                {
                    TrackBarCustomDraw draw = Marshal.PtrToStructure<TrackBarCustomDraw>(message.LParam);
                    if (draw.Stage == 1 /* CDDS_PREPAINT */)
                    {
                        base.WndProc(ref message);
                        message.Result = new IntPtr(message.Result.ToInt64() | 0x20); // CDRF_NOTIFYITEMDRAW
                        return;
                    }
                    if (draw.Stage == 0x10001 /* CDDS_ITEMPREPAINT */ && draw.Item is 2 or 3)
                    {
                        Paint(draw);
                        message.Result = (IntPtr)4; // CDRF_SKIPDEFAULT
                        return;
                    }
                }
            }
            base.WndProc(ref message);
        }

        private void Paint(TrackBarCustomDraw draw)
        {
            Rectangle bounds = Rectangle.FromLTRB(draw.Bounds.Left, draw.Bounds.Top, draw.Bounds.Right, draw.Bounds.Bottom);
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            bool thumb = draw.Item == 2;
            Color color = !thumb ? ThemeManager.Border : !_trackBar.Enabled ? ThemeManager.DisabledText
                : (draw.State & 1) != 0 ? ThemeManager.Pressed
                : (draw.State & 0x40) != 0 ? ThemeManager.AccentText : ThemeManager.Accent;
            using Graphics graphics = Graphics.FromHdc(draw.DeviceContext);
            using var brush = new SolidBrush(color);
            graphics.FillRectangle(brush, bounds);
            if (thumb)
            {
                using var pen = new Pen(_trackBar.Focused ? ThemeManager.AccentText : ThemeManager.MutedText);
                graphics.DrawRectangle(pen, bounds.X, bounds.Y, bounds.Width - 1, bounds.Height - 1);
            }
        }

        public void Dispose()
        {
            _trackBar.ParentChanged -= OnParentChanged;
            _trackBar.Disposed -= OnDisposed;
            if (_parent is { } parent)
            {
                parent.HandleCreated -= OnHandleCreated;
                parent.HandleDestroyed -= OnHandleDestroyed;
            }
            _parent = null;
            ReleaseHandle();
            TrackBars.Remove(_trackBar);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NotificationHeader
    {
        internal IntPtr Window;
        internal nuint Id;
        internal int Code;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrackBarCustomDraw
    {
        internal NotificationHeader Header;
        internal uint Stage;
        internal IntPtr DeviceContext;
        internal RectangleData Bounds;
        internal nuint Item;
        internal uint State;
        internal IntPtr ItemData;
    }

    private sealed class ComboBoxBinding : NativeWindow
    {
        private readonly ComboBox _combo;
        private Rectangle _button;
        private bool _hovered;
        private bool _painting;

        internal ComboBoxBinding(ComboBox combo)
        {
            _combo = combo;
            combo.HandleCreated += (_, _) => AssignHandle(combo.Handle);
            combo.HandleDestroyed += (_, _) => ReleaseHandle();
            if (combo.IsHandleCreated) AssignHandle(combo.Handle);
            if (combo.DrawMode == DrawMode.Normal)
            {
                combo.DrawMode = DrawMode.OwnerDrawFixed;
                combo.DrawItem += DrawItem;
            }
            combo.FontChanged += UpdateItemHeight;
            combo.DpiChangedAfterParent += UpdateItemHeight;
            combo.MouseMove += (_, e) =>
            {
                bool hovered = _button.Contains(e.Location);
                if (_hovered == hovered) return;
                _hovered = hovered;
                combo.Invalidate();
            };
            combo.MouseLeave += (_, _) => { _hovered = false; combo.Invalidate(); };
            UpdateItemHeight(combo, EventArgs.Empty);
        }

        protected override void WndProc(ref Message message)
        {
            base.WndProc(ref message);
            if (_painting || !ThemeManager.IsDark || SystemInformation.HighContrast
                || message.Msg is not (0x000F or 0x0317 or 0x0318)) return;
            _painting = true;
            try
            {
                var info = new ComboBoxInfo { Size = Marshal.SizeOf<ComboBoxInfo>() };
                if (!GetComboBoxInfo(Handle, ref info)) return;
                _button = Rectangle.FromLTRB(info.Button.Left, info.Button.Top, info.Button.Right, info.Button.Bottom);
                using Graphics graphics = message.Msg is 0x0317 or 0x0318 && message.WParam != IntPtr.Zero
                    ? Graphics.FromHdc(message.WParam) : Graphics.FromHwnd(Handle);
                Color background = !_combo.Enabled ? ThemeManager.Surface
                    : _combo.DroppedDown ? ThemeManager.Pressed : _hovered ? ThemeManager.Hover : ThemeManager.Surface;
                using (var brush = new SolidBrush(background)) graphics.FillRectangle(brush, _button);
                float half = Math.Max(2, _combo.LogicalToDeviceUnits(3));
                float x = _button.Left + _button.Width / 2F, y = _button.Top + _button.Height / 2F;
                using var pen = new Pen(_combo.Enabled ? ThemeManager.Text : ThemeManager.DisabledText,
                    Math.Max(1F, _combo.DeviceDpi / 96F));
                graphics.DrawLines(pen, [new PointF(x - half, y - half / 2), new(x, y + half / 2), new(x + half, y - half / 2)]);
                using var border = new Pen(_combo.Focused ? ThemeManager.AccentText : ThemeManager.Border);
                graphics.DrawRectangle(border, 0, 0, Math.Max(0, _combo.ClientSize.Width - 1), Math.Max(0, _combo.ClientSize.Height - 1));
            }
            finally { _painting = false; }
        }

        private void UpdateItemHeight(object? sender, EventArgs e) =>
            _combo.ItemHeight = Math.Max(_combo.Font.Height + _combo.LogicalToDeviceUnits(2),
                _combo.LogicalToDeviceUnits(16));

        private void DrawItem(object? sender, DrawItemEventArgs e)
        {
            bool selected = (e.State & DrawItemState.Selected) != 0;
            bool highContrast = SystemInformation.HighContrast;
            bool closedField = (e.State & DrawItemState.ComboBoxEdit) != 0;
            Color fieldBackground = _combo is DataGridViewComboBoxEditingControl
                ? ThemeManager.Surface : _combo.BackColor;
            Color background = closedField ? fieldBackground : selected
                ? highContrast ? SystemColors.Highlight : ThemeManager.MenuHighlight
                : ThemeManager.Window;
            Color foreground = !_combo.Enabled ? highContrast ? SystemColors.GrayText : ThemeManager.DisabledText
                : selected && highContrast ? SystemColors.HighlightText : ThemeManager.Text;
            using var brush = new SolidBrush(background);
            e.Graphics.FillRectangle(brush, e.Bounds);
            string text = e.Index >= 0 && e.Index < _combo.Items.Count
                ? _combo.GetItemText(_combo.Items[e.Index]) ?? string.Empty : _combo.Text;
            TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine
                | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            flags |= _combo.RightToLeft == RightToLeft.Yes
                ? TextFormatFlags.Right | TextFormatFlags.RightToLeft : TextFormatFlags.Left;
            TextRenderer.DrawText(e.Graphics, text, e.Font ?? _combo.Font, e.Bounds, foreground, flags);
            if ((e.State & DrawItemState.Focus) != 0)
                ControlPaint.DrawFocusRectangle(e.Graphics, e.Bounds, foreground, background);
        }
    }

    private sealed class CheckBoxBinding
    {
        private readonly ButtonBase _check;
        private bool _hovered;
        private bool _mousePressed;
        private bool _keyboardPressed;

        internal CheckBoxBinding(ButtonBase check)
        {
            _check = check;
            check.Paint += Paint;
            check.MouseEnter += (_, _) => { _hovered = true; check.Invalidate(); };
            check.MouseLeave += (_, _) => { _hovered = false; check.Invalidate(); };
            check.MouseDown += (_, e) =>
            {
                if (e.Button == MouseButtons.Left) _mousePressed = true;
                check.Invalidate();
            };
            check.MouseUp += (_, _) => { _mousePressed = false; check.Invalidate(); };
            check.MouseCaptureChanged += (_, _) =>
            {
                if (!check.Capture) _mousePressed = false;
                check.Invalidate();
            };
            check.KeyDown += (_, e) =>
            {
                if (e.KeyCode == Keys.Space) { _keyboardPressed = true; check.Invalidate(); }
            };
            check.KeyUp += (_, e) =>
            {
                if (e.KeyCode == Keys.Space) { _keyboardPressed = false; check.Invalidate(); }
            };
            check.LostFocus += (_, _) => { _keyboardPressed = false; check.Invalidate(); };
            check.GotFocus += (_, _) => check.Invalidate();
            check.EnabledChanged += (_, _) =>
            {
                _mousePressed = _keyboardPressed = _hovered = false;
                check.Invalidate();
            };
        }

        private void Paint(object? sender, PaintEventArgs e)
        {
            if (!ThemeManager.IsDark || SystemInformation.HighContrast
                || _check is not (CheckBox { Appearance: Appearance.Normal, Image: null }
                    or RadioButton { Appearance: Appearance.Normal, Image: null })) return;
            Graphics graphics = e.Graphics;
            Color background = _check.BackColor.A == 255 ? _check.BackColor : ThemeManager.Background;
            using (var brush = new SolidBrush(background)) graphics.FillRectangle(brush, _check.ClientRectangle);
            Rectangle content = Rectangle.FromLTRB(_check.Padding.Left, _check.Padding.Top,
                _check.ClientSize.Width - _check.Padding.Right, _check.ClientSize.Height - _check.Padding.Bottom);
            int size = _check.LogicalToDeviceUnits(13);
            int gap = _check.LogicalToDeviceUnits(3);
            bool rtl = _check.RightToLeft == RightToLeft.Yes;
            ContentAlignment align = _check is CheckBox checkbox ? checkbox.CheckAlign : ((RadioButton)_check).CheckAlign;
            bool right = rtl ^ (align is ContentAlignment.TopRight or ContentAlignment.MiddleRight or ContentAlignment.BottomRight);
            int top = align is ContentAlignment.TopLeft or ContentAlignment.TopCenter or ContentAlignment.TopRight
                ? content.Top : align is ContentAlignment.BottomLeft or ContentAlignment.BottomCenter or ContentAlignment.BottomRight
                    ? content.Bottom - size : content.Top + (content.Height - size) / 2;
            var glyph = new Rectangle(right ? content.Right - size : content.Left, top, size, size);
            bool pressed = _check.Enabled && (_keyboardPressed || (_mousePressed && _hovered));
            CheckState state = _check is CheckBox box ? box.CheckState
                : ((RadioButton)_check).Checked ? CheckState.Checked : CheckState.Unchecked;
            bool radio = _check is RadioButton;
            bool marked = state != CheckState.Unchecked;
            Color fill = marked && _check.Enabled ? ThemeManager.Accent
                : pressed ? ThemeManager.Pressed : _hovered && _check.Enabled ? ThemeManager.Hover : ThemeManager.Window;
            Color border = !_check.Enabled ? ThemeManager.DisabledText
                : _hovered || pressed ? ThemeManager.AccentText : ThemeManager.MutedText;
            using (var brush = new SolidBrush(fill))
                if (radio) graphics.FillEllipse(brush, glyph); else graphics.FillRectangle(brush, glyph);
            using (var pen = new Pen(border, Math.Max(1F, _check.DeviceDpi / 96F)))
                if (radio) graphics.DrawEllipse(pen, glyph.X, glyph.Y, Math.Max(0, glyph.Width - 1), Math.Max(0, glyph.Height - 1));
                else graphics.DrawRectangle(pen, glyph.X, glyph.Y, Math.Max(0, glyph.Width - 1), Math.Max(0, glyph.Height - 1));
            if (marked)
            {
                using var pen = new Pen(_check.Enabled ? ThemeManager.Text : ThemeManager.DisabledText,
                    Math.Max(1.5F, 1.5F * _check.DeviceDpi / 96F))
                { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
                GraphicsState saved = graphics.Save();
                try
                {
                    graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    if (radio)
                    {
                        using var brush = new SolidBrush(pen.Color);
                        graphics.FillEllipse(brush, glyph.X + size * .3F, glyph.Y + size * .3F, size * .4F, size * .4F);
                    }
                    else if (state == CheckState.Indeterminate)
                        graphics.DrawLine(pen, glyph.X + size * .25F, glyph.Y + size * .5F,
                            glyph.X + size * .75F, glyph.Y + size * .5F);
                    else graphics.DrawLines(pen, [new PointF(glyph.X + size * .2F, glyph.Y + size * .5F),
                        new(glyph.X + size * .43F, glyph.Y + size * .73F), new(glyph.X + size * .8F, glyph.Y + size * .27F)]);
                }
                finally { graphics.Restore(saved); }
            }
            Rectangle text = right ? Rectangle.FromLTRB(content.Left, content.Top, glyph.Left - gap, content.Bottom)
                : Rectangle.FromLTRB(glyph.Right + gap, content.Top, content.Right, content.Bottom);
            int cues = _check.IsHandleCreated ? (int)SendMessage(_check.Handle, 0x0129 /* WM_QUERYUISTATE */, IntPtr.Zero, IntPtr.Zero) : 0;
            TextFormatFlags flags = TextFormatFlags.WordBreak | TextFormatFlags.PreserveGraphicsClipping
                | TextFormatFlags.PreserveGraphicsTranslateTransform;
            flags |= _check.TextAlign is ContentAlignment.TopCenter or ContentAlignment.MiddleCenter or ContentAlignment.BottomCenter
                ? TextFormatFlags.HorizontalCenter : _check.TextAlign is ContentAlignment.TopRight or ContentAlignment.MiddleRight or ContentAlignment.BottomRight
                    ? TextFormatFlags.Right : TextFormatFlags.Left;
            flags |= _check.TextAlign is ContentAlignment.MiddleLeft or ContentAlignment.MiddleCenter or ContentAlignment.MiddleRight
                ? TextFormatFlags.VerticalCenter : _check.TextAlign is ContentAlignment.BottomLeft or ContentAlignment.BottomCenter or ContentAlignment.BottomRight
                    ? TextFormatFlags.Bottom : TextFormatFlags.Top;
            if (!_check.UseMnemonic) flags |= TextFormatFlags.NoPrefix;
            else if ((cues & 2) != 0) flags |= TextFormatFlags.HidePrefix;
            if (rtl) flags |= TextFormatFlags.RightToLeft;
            Color foreground = _check.Enabled ? _check.ForeColor : ThemeManager.DisabledText;
            TextRenderer.DrawText(graphics, _check.Text, _check.Font, text, foreground, flags);
            if (_check.Focused && (cues & 1) == 0)
                ControlPaint.DrawFocusRectangle(graphics, text, foreground, background);
        }
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct ComboBoxInfo
    {
        internal int Size;
        internal RectangleData Item, Button;
        internal uint State;
        internal IntPtr Combo, Edit, List;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RectangleData { internal int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetComboBoxInfo(IntPtr window, ref ComboBoxInfo info);
}
