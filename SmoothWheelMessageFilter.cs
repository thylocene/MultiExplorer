using System.Runtime.InteropServices;
using System.Text;

namespace MultiExplorer;

/// <summary>One wheel policy per UI pump. Native controls retain their ranges and scrollbars.</summary>
internal sealed class SmoothWheelMessageFilter : IMessageFilter, IDisposable
{
    internal sealed class PictureSizeWheelEventArgs(int delta) : EventArgs
    {
        internal int Delta { get; } = delta;
        internal bool Handled { get; set; }
    }

    internal static event EventHandler<PictureSizeWheelEventArgs>? PictureSizeWheelRequested;

    private readonly Dictionary<(nint Window, bool Horizontal), SmoothScrollAnimation> _animations = [];
    private readonly Dictionary<Control, EventHandler> _owners = [];
    private readonly bool _registered;
    private readonly Func<bool> _motionEnabled;
    private bool _disposed;
    private static int _enabled = 1;

    internal static bool Enabled
    {
        get => Volatile.Read(ref _enabled) != 0;
        set => Volatile.Write(ref _enabled, value ? 1 : 0);
    }

    internal SmoothWheelMessageFilter(bool registerWithApplication = true, Func<bool>? motionEnabled = null)
    {
        _registered = registerWithApplication;
        _motionEnabled = motionEnabled ?? (() => MotionEnabled);
        if (_registered) Application.AddMessageFilter(this);
    }

    internal static bool MotionEnabled => Enabled && !SystemInformation.HighContrast;

    public bool PreFilterMessage(ref Message message)
    {
        if (_disposed) return false;
        Control? control = _registered ? Control.FromChildHandle(message.HWnd) : null;
        if (message.Msg is 0x0100 or 0x0201 or 0x0204 or 0x0207 or 0x00A1 or 0x0114 or 0x0115)
        {
            foreach (SmoothScrollAnimation animation in _animations.Values) animation.Stop();
            for (Control? target = control; target is not null; target = target.Parent)
                (target as ISmoothWheelTarget)?.CancelSmoothWheel();
        }
        if (message.Msg is not (0x020A or 0x020E)
            || (Control.ModifierKeys & (Keys.Control | Keys.Alt)) != 0
            || (message.WParam.ToInt64() & 0x0008 /* MK_CONTROL: keep zoom gestures */) != 0) return false;
        int delta = unchecked((short)(message.WParam.ToInt64() >> 16));
        if (delta == 0 || SystemInformation.MouseWheelScrollLines == 0) return false;
        var pictureArgs = new PictureSizeWheelEventArgs(delta);
        PictureSizeWheelRequested?.Invoke(this, pictureArgs);
        if (pictureArgs.Handled) return true;
        if (!_motionEnabled()) return false;
        bool horizontal = message.Msg == 0x020E || Control.ModifierKeys == Keys.Shift;
        double direction = message.Msg == 0x020E ? delta / 120d : -delta / 120d;
        for (Control? target = control; target is not null; target = target.Parent)
        {
            if (!target.Enabled || !target.Visible) return false;
            if (target is ComboBox || target is ToolStrip) return false;
            if (target is ISmoothWheelTarget custom && custom.TrySmoothWheel(delta, message.Msg == 0x020E, _motionEnabled))
                return true;
            if (TryScrollControl(target, direction, horizontal)) return true;
        }
        // Explorer's tree lives on a separate native STA rather than a WinForms control.
        return TryScrollNative(message.HWnd, direction, horizontal);
    }

    private bool Animate(Control owner, double current, double distance, double maximum, Action<double> apply,
        bool horizontal = false)
    {
        if (maximum <= 0) return false;
        nint handle = owner.Handle;
        var key = (handle, horizontal);
        if (!_animations.TryGetValue(key, out SmoothScrollAnimation? animation))
        {
            animation = new(apply, () => !owner.IsDisposed && owner.IsHandleCreated
                && owner.Visible && owner.Enabled && _motionEnabled());
            _animations.Add(key, animation);
            if (!_owners.ContainsKey(owner))
            {
                EventHandler closed = (_, _) => Remove(owner, handle);
                _owners.Add(owner, closed);
                owner.HandleDestroyed += closed;
            }
        }
        return animation.Add(current, distance, maximum);
    }

    private bool TryScrollControl(Control owner, double direction, bool horizontal)
    {
        double lines = SystemInformation.MouseWheelScrollLines;
        if (owner is ScrollableControl { AutoScroll: true } panel)
        {
            int page = horizontal ? panel.ClientSize.Width : panel.ClientSize.Height;
            int maximum = horizontal ? panel.DisplayRectangle.Width - page : panel.DisplayRectangle.Height - page;
            int current = horizontal ? -panel.AutoScrollPosition.X : -panel.AutoScrollPosition.Y;
            double distance = direction * (lines < 0 ? page : lines * Math.Max(1, panel.Font.Height));
            return Animate(panel, current, distance, maximum, value =>
            {
                Point position = panel.AutoScrollPosition;
                panel.AutoScrollPosition = horizontal
                    ? new((int)Math.Round(value), -position.Y) : new(-position.X, (int)Math.Round(value));
            }, horizontal);
        }
        if (owner is DataGridView grid && grid.Rows.Count > 0)
        {
            if (horizontal)
                return Animate(grid, grid.HorizontalScrollingOffset, direction * 48,
                    Math.Max(0, grid.Columns.GetColumnsWidth(DataGridViewElementStates.Visible) - grid.ClientSize.Width),
                    value => grid.HorizontalScrollingOffset = (int)Math.Round(value), horizontal: true);
            int current = grid.FirstDisplayedScrollingRowIndex;
            int maximum = Math.Max(0, grid.Rows.Count - grid.DisplayedRowCount(false));
            return current >= 0 && Animate(grid, current, direction * (lines < 0 ? grid.DisplayedRowCount(false) : lines), maximum,
                value =>
                {
                    int row = Math.Clamp((int)Math.Round(value), 0, grid.Rows.Count - 1);
                    while (row < grid.Rows.Count - 1 && (!grid.Rows[row].Visible || grid.Rows[row].Frozen)) row++;
                    if (grid.Rows[row].Visible && !grid.Rows[row].Frozen) grid.FirstDisplayedScrollingRowIndex = row;
                }, horizontal);
        }
        if (owner is RichTextBox text)
        {
            if (!ReadRange(text.Handle, horizontal, out ScrollInfo range)) return false;
            NativePoint position = default;
            SendPoint(text.Handle, 0x04DD /* EM_GETSCROLLPOS */, 0, ref position);
            return Animate(text, horizontal ? position.X : position.Y,
                direction * (lines < 0 ? range.Page : lines * text.Font.Height), Maximum(range), value =>
                {
                    NativePoint point = default;
                    SendPoint(text.Handle, 0x04DD, 0, ref point);
                    if (horizontal) point.X = (int)Math.Round(value); else point.Y = (int)Math.Round(value);
                    SendPoint(text.Handle, 0x04DE /* EM_SETSCROLLPOS */, 0, ref point);
                }, horizontal);
        }
        if (owner is ListView or TreeView) return TryScrollNative(owner.Handle, direction, horizontal, owner);
        if (owner is TextBox { Multiline: true } editor && !horizontal
            && ReadRange(editor.Handle, false, out ScrollInfo textRange))
            return Animate(editor, SendMessage(editor.Handle, 0x00CE /* EM_GETFIRSTVISIBLELINE */, 0, 0).ToInt32(),
                direction * (lines < 0 ? textRange.Page : lines), Maximum(textRange), value =>
                {
                    int current = SendMessage(editor.Handle, 0x00CE, 0, 0).ToInt32();
                    SendMessage(editor.Handle, 0x00B6 /* EM_LINESCROLL */, 0, (int)Math.Round(value) - current);
                });
        if (owner is ListBox { MultiColumn: false } box && !horizontal)
            return Animate(box, box.TopIndex, direction * (lines < 0 ? Math.Max(1, box.Height / box.ItemHeight) : lines),
                Math.Max(0, box.Items.Count - Math.Max(1, box.Height / box.ItemHeight)),
                value => { if (box.Items.Count > 0) box.TopIndex = Math.Min(box.Items.Count - 1, (int)Math.Round(value)); });
        return false;
    }

    private bool TryScrollNative(nint window, double direction, bool horizontal, Control? owner = null)
    {
        var name = new StringBuilder(64);
        GetClassName(window, name, name.Capacity);
        string className = name.ToString();
        bool list = owner is ListView || IsControlClass(className, "SysListView32");
        bool tree = owner is TreeView || IsControlClass(className, "SysTreeView32");
        if ((!list && !tree) || tree && horizontal || !ReadRange(window, horizontal, out ScrollInfo info)) return false;
        double lines = SystemInformation.MouseWheelScrollLines;
        bool report = list && (GetWindowLong(window, -16) & 3) == 1
            && SendMessage(window, 0x10AF /* LVM_ISGROUPVIEWENABLED */, 0, 0) == 0;
        double distance = direction * (lines < 0 ? info.Page : lines * (horizontal || list && !report ? 24 : 1));
        Action<double> apply = value =>
        {
            if (!ReadRange(window, horizontal, out ScrollInfo current)) return;
            int desired = Math.Clamp((int)Math.Round(value), 0, Maximum(current));
            int difference = desired - current.Position;
            if (difference == 0) return;
            if (list)
            {
                int amount = difference;
                if (!horizontal && (GetWindowLong(window, -16) & 3) == 1
                    && SendMessage(window, 0x10AF /* LVM_ISGROUPVIEWENABLED */, 0, 0) == 0)
                {
                    NativeRect bounds = default;
                    if (SendRect(window, 0x100E /* LVM_GETITEMRECT */, current.Position, ref bounds) == 0) return;
                    amount *= Math.Max(1, bounds.Bottom - bounds.Top);
                }
                SendMessage(window, 0x1014 /* LVM_SCROLL */, horizontal ? amount : 0, horizontal ? 0 : amount);
            }
            else
            {
                for (int index = 0; index < Math.Min(1000, Math.Abs(difference)); index++)
                    SendMessage(window, horizontal ? 0x0114u : 0x0115u, difference > 0 ? 1 : 0, 0);
            }
        };
        if (owner is not null) return Animate(owner, info.Position, distance, Maximum(info), apply, horizontal);
        var key = (window, horizontal);
        if (!_animations.TryGetValue(key, out SmoothScrollAnimation? animation))
        {
            animation = new(apply, () => IsWindow(window) && _motionEnabled());
            foreach (var retired in _animations.Keys.Where(item => !IsWindow(item.Window)).ToArray())
            { _animations[retired].Dispose(); _animations.Remove(retired); }
            _animations.Add(key, animation);
        }
        return animation.Add(info.Position, distance, Maximum(info));
    }

    private static bool ReadRange(nint window, bool horizontal, out ScrollInfo info)
    {
        info = new() { Size = (uint)Marshal.SizeOf<ScrollInfo>(), Mask = 3 | 4 };
        return GetScrollInfo(window, horizontal ? 0 : 1, ref info) && Maximum(info) > 0;
    }
    private static bool IsControlClass(string actual, string expected) =>
        actual.Equals(expected, StringComparison.OrdinalIgnoreCase)
        || actual.StartsWith($"WindowsForms10.{expected}.", StringComparison.OrdinalIgnoreCase);
    private static int Maximum(ScrollInfo info) =>
        (int)Math.Clamp((long)info.Maximum - Math.Max(1L, info.Page) + 1, 0, int.MaxValue);

    private void Remove(Control owner, nint window)
    {
        if (_owners.Remove(owner, out EventHandler? handler)) owner.HandleDestroyed -= handler;
        foreach (var key in _animations.Keys.Where(item => item.Window == window).ToArray())
        { _animations[key].Dispose(); _animations.Remove(key); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_registered) Application.RemoveMessageFilter(this);
        foreach (var pair in _owners) pair.Key.HandleDestroyed -= pair.Value;
        foreach (SmoothScrollAnimation animation in _animations.Values) animation.Dispose();
        _owners.Clear(); _animations.Clear();
    }

    [StructLayout(LayoutKind.Sequential)] private struct ScrollInfo
    { internal uint Size, Mask; internal int Minimum, Maximum; internal uint Page; internal int Position, TrackPosition; }
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { internal int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { internal int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetScrollInfo(nint window, int bar, ref ScrollInfo info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int count);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint window, int index);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint window);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern nint SendMessage(nint window, uint message, nint first, nint second);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern nint SendPoint(nint window, uint message, nint first, ref NativePoint point);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern nint SendRect(nint window, uint message, nint first, ref NativeRect rectangle);
}
