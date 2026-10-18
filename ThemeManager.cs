using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace MultiExplorer;

/// <summary>
/// Single source of truth for application colours and Windows dark-mode integration.
/// WinForms does not provide an application-wide dark theme, and IExplorerBrowser is
/// a native child window, so both managed controls and native HWNDs are handled here.
/// </summary>
internal static partial class ThemeManager
{
    private const int ButtonCornerRadius = 6;
    private const string NativeThemeMarkerProperty =
        "MultiExplorer.NativeTheme.4FD929EE-85DD-44C8-BC73-3A6864450CC8";

    internal static void ApplyTo(Control root)
    {
        // Colour values are cached as GDI objects by the owner-drawn views.
        // The first pass of a theme change releases them; paints after the
        // switch rebuild the cache for the new palette.
        GdiResourceCache.Clear();
        ApplyManagedControl(root);
        foreach (Control child in root.Controls)
            ApplyTo(child);

        if (root.IsHandleCreated)
            ApplyNativeWindow(root.Handle, includeChildren: false);
        root.Invalidate(true);
    }

    private static void ApplyManagedControl(Control control)
    {
        control.ForeColor = Text;

        switch (control)
        {
            case ToolStrip strip:
                ApplyToolStrip(strip);
                return;
            case TextBoxBase textBox:
                textBox.BackColor = Window;
                textBox.ForeColor = Text;
                return;
            case ListView list:
                list.BackColor = Window;
                list.ForeColor = Text;
                return;
            case ComboBox combo:
                combo.BackColor = Window;
                combo.ForeColor = Text;
                return;
            case Button button:
                button.BackColor = Surface;
                button.ForeColor = Text;
                button.FlatStyle = FlatStyle.Flat;
                button.FlatAppearance.BorderColor = Border;
                button.FlatAppearance.BorderSize = 0;
                button.FlatAppearance.MouseOverBackColor = Hover;
                button.FlatAppearance.MouseDownBackColor = Pressed;
                button.Invalidate();
                return;
            default:
                control.BackColor = Background;
                break;
        }
    }

    private static GraphicsPath CreateRoundedPath(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        float diameter = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        if (diameter <= 1)
        {
            path.AddRectangle(bounds);
            return path;
        }

        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter,
            diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    internal static void ApplyToolStrip(ToolStrip strip)
    {
        strip.BackColor = strip is CommandBar ? NavigationSurface : Surface;
        strip.ForeColor = Text;
        if (strip is ToolStripDropDown rootDropDown)
            rootDropDown.DropShadowEnabled = false;
        strip.RenderMode = ToolStripRenderMode.ManagerRenderMode;
        strip.Renderer = new ThemeRenderer();
        ApplyToolStripItems(strip.Items);
    }

    private static void ApplyToolStripItems(ToolStripItemCollection items)
    {
        foreach (ToolStripItem item in items)
        {
            item.ForeColor = Text;
            if (item is ToolStripDropDownItem dropDown)
            {
                dropDown.DropDown.BackColor = Surface;
                dropDown.DropDown.ForeColor = Text;
                dropDown.DropDown.DropShadowEnabled = false;
                dropDown.DropDown.RenderMode = ToolStripRenderMode.ManagerRenderMode;
                dropDown.DropDown.Renderer = new ThemeRenderer();
                ApplyToolStripItems(dropDown.DropDownItems);
            }
        }
    }

    internal static void ApplyNativeWindow(IntPtr hwnd, bool includeChildren = true)
    {
        if (hwnd == IntPtr.Zero) return;
        ApplyNativeWindowCore(hwnd);
        if (includeChildren)
            NativeMethods.EnumChildWindows(hwnd, (child, _) =>
            {
                ApplyNativeWindowCore(child);
                return true;
            }, IntPtr.Zero);
    }

    private static void ApplyNativeWindowCore(IntPtr hwnd)
    {
        // SHELLDLL_DefView owns the file/folder item renderer. Retheming either
        // that window or one of its DirectUI descendants after view creation can
        // leave selection present in IFolderView while removing its painted
        // background. The shell already creates this subtree using the process's
        // preferred app mode, so leave it entirely under shell control.
        if (IsShellViewWindow(hwnd)) return;

        var className = new StringBuilder(64);
        NativeMethods.GetClassName(hwnd, className, className.Capacity);
        string windowClass = className.ToString();

        // ExplorerBrowser's legacy command band has no usable dark canvas on
        // current Windows 11. Applying DarkMode_Explorer makes its text light
        // while Windows leaves the canvas white. Keep only the enclosing
        // DirectUI frame on the readable light Explorer theme; its navigation
        // tree and file view descendants still receive their dedicated dark
        // styling below (the Shell view also creates itself in dark mode).
        bool legacyExplorerFrame = IsDark
            && !windowClass.Equals("SysTreeView32", StringComparison.OrdinalIgnoreCase)
            && (windowClass.Equals("ExplorerBrowserControl", StringComparison.OrdinalIgnoreCase)
                || windowClass.Equals("MultiExplorerBrowserHost", StringComparison.OrdinalIgnoreCase)
                || IsExplorerBrowserFrameWindow(hwnd));
        bool useDarkTheme = IsDark && !legacyExplorerFrame;
        // ExplorerBrowser keeps its navigation tree alive across folder changes.
        // Re-sending WM_THEMECHANGED and forcing a recursive redraw on every
        // navigation makes that tree flash through the default white canvas.
        // A window property is automatically discarded when the HWND is destroyed,
        // so newly-created/reused Shell children still receive the current theme.
        if (!MarkNativeThemeIfChanged(hwnd, useDarkTheme))
            return;

        NativeDarkMode.AllowForWindow(hwnd, useDarkTheme);

        int dark = useDarkTheme ? 1 : 0;
        // Attribute 20 is supported by current Windows 10/11; 19 is the older name.
        if (NativeMethods.DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int)) != 0)
            NativeMethods.DwmSetWindowAttribute(hwnd, 19, ref dark, sizeof(int));

        string theme = useDarkTheme ? "DarkMode_Explorer" : "Explorer";
        NativeMethods.SetWindowTheme(hwnd, theme, null);

        uint background = ToColorRef(Window);
        uint foreground = ToColorRef(Text);
        if (windowClass.Equals("SysListView32", StringComparison.OrdinalIgnoreCase))
        {
            NativeMethods.SendMessageI(hwnd, 0x1001, IntPtr.Zero, (IntPtr)background); // LVM_SETBKCOLOR
            NativeMethods.SendMessageI(hwnd, 0x1024, IntPtr.Zero, (IntPtr)foreground); // LVM_SETTEXTCOLOR
            NativeMethods.SendMessageI(hwnd, 0x1026, IntPtr.Zero, (IntPtr)background); // LVM_SETTEXTBKCOLOR
        }
        else if (windowClass.Equals("SysTreeView32", StringComparison.OrdinalIgnoreCase))
        {
            NativeMethods.SendMessageI(hwnd, 0x111D, IntPtr.Zero, (IntPtr)background); // TVM_SETBKCOLOR
            NativeMethods.SendMessageI(hwnd, 0x111E, IntPtr.Zero, (IntPtr)foreground); // TVM_SETTEXTCOLOR
        }

        NativeMethods.SendMessageI(hwnd, 0x031A, IntPtr.Zero, IntPtr.Zero); // WM_THEMECHANGED
        NativeMethods.RedrawWindow(hwnd, IntPtr.Zero, IntPtr.Zero, 0x0085); // invalidate + frame + children
    }

    internal static bool MarkNativeThemeIfChanged(IntPtr hwnd, bool dark)
    {
        if (hwnd == IntPtr.Zero)
            throw new ArgumentException("A native window handle is required.", nameof(hwnd));

        IntPtr themeMarker = dark ? (IntPtr)2 : (IntPtr)1;
        if (GetProp(hwnd, NativeThemeMarkerProperty) == themeMarker)
            return false;

        // If SetProp fails, apply the theme anyway. The only consequence is that
        // a later pass may try again rather than leaving a window unthemed.
        SetProp(hwnd, NativeThemeMarkerProperty, themeMarker);
        return true;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetPropW")]
    private static extern IntPtr GetProp(IntPtr window, string propertyName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SetPropW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProp(IntPtr window, string propertyName,
        IntPtr data);

    private static string WindowClass(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return string.Empty;
        var className = new StringBuilder(64);
        NativeMethods.GetClassName(hwnd, className, className.Capacity);
        return className.ToString();
    }

    private static bool IsShellViewWindow(IntPtr hwnd)
    {
        for (IntPtr current = hwnd; current != IntPtr.Zero; current = NativeMethods.GetParent(current))
        {
            if (WindowClass(current).Equals("SHELLDLL_DefView", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool IsExplorerBrowserFrameWindow(IntPtr hwnd)
    {
        for (IntPtr current = hwnd; current != IntPtr.Zero; current = NativeMethods.GetParent(current))
        {
            if (WindowClass(current).Equals(
                    "DUIViewWndClassName",
                    StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static uint ToColorRef(Color color) =>
        (uint)(color.R | (color.G << 8) | (color.B << 16));

    private sealed class ThemeRenderer : ToolStripProfessionalRenderer
    {
        internal ThemeRenderer() : base(new ThemeColorTable())
        {
            RoundedEdges = false;
        }

        protected override void OnRenderButtonBackground(ToolStripItemRenderEventArgs e) =>
            DrawThemedButtonBackground(e);

        protected override void OnRenderDropDownButtonBackground(ToolStripItemRenderEventArgs e) =>
            DrawThemedButtonBackground(e);

        private void DrawThemedButtonBackground(ToolStripItemRenderEventArgs e)
        {
            bool isChecked = e.Item is ToolStripButton button && button.Checked;
            bool drawBorder = e.Item.Enabled && (e.Item.Selected || e.Item.Pressed || isChecked);
            Color fill = e.Item.Enabled && e.Item.Pressed ? Pressed
                : drawBorder ? Hover
                : e.ToolStrip?.BackColor ?? Surface;
            int radius = Math.Max(2,
                ButtonCornerRadius * (e.ToolStrip?.DeviceDpi ?? 96) / 96);
            var bounds = new Rectangle(1, 1,
                Math.Max(1, e.Item.Width - 2), Math.Max(1, e.Item.Height - 2));
            using GraphicsPath path = CreateRoundedPath(bounds, radius);
            SmoothingMode previousMode = e.Graphics.SmoothingMode;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(fill))
                e.Graphics.FillPath(brush, path);
            if (drawBorder)
            {
                using var pen = new Pen(Border);
                e.Graphics.DrawPath(pen, path);
            }
            e.Graphics.SmoothingMode = previousMode;
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            bool highlightedMenuItem = e.Item.Enabled && e.Item.Selected
                && e.ToolStrip is ToolStripDropDown;
            e.TextColor = highlightedMenuItem
                ? MenuHighlightText
                : e.Item.Enabled ? Text : MutedText;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemImage(ToolStripItemImageRenderEventArgs e)
        {
            if (e.Item.Enabled || e.Image is null)
            {
                base.OnRenderItemImage(e);
                return;
            }

            // Preserve the glyph's colour and antialiasing in either theme;
            // the stock disabled-image rendering can look embossed on dark bars.
            using var attributes = new ImageAttributes();
            attributes.SetColorMatrix(new ColorMatrix { Matrix33 = 0.35f });
            e.Graphics.DrawImage(e.Image, e.ImageRectangle, 0, 0,
                e.Image.Width, e.Image.Height, GraphicsUnit.Pixel, attributes);
        }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            if (e.ToolStrip is not CommandBar)
            {
                base.OnRenderToolStripBackground(e);
                return;
            }

            using var brush = new SolidBrush(NavigationSurface);
            e.Graphics.FillRectangle(brush, e.AffectedBounds);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Enabled || !e.Item.Selected)
            {
                base.OnRenderMenuItemBackground(e);
                return;
            }

            using var brush = new SolidBrush(MenuHighlight);
            if (e.ToolStrip is ToolStripDropDown && IsLastVisibleItem(e.Item))
            {
                int radius = Math.Max(8,
                    PopupVisuals.CornerRadiusLogical * e.ToolStrip.DeviceDpi / 96);
                using GraphicsPath path = PopupVisuals.CreateBottomRoundedPath(
                    new RectangleF(1, 0, Math.Max(1, e.Item.Width - 2f),
                        Math.Max(1, e.Item.Height - 1f)), Math.Max(1, radius - 1));
                SmoothingMode previousMode = e.Graphics.SmoothingMode;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.FillPath(brush, path);
                e.Graphics.SmoothingMode = previousMode;
            }
            else
            {
                e.Graphics.FillRectangle(brush,
                    new Rectangle(Point.Empty, e.Item.Size));
            }
        }

        private static bool IsLastVisibleItem(ToolStripItem item)
        {
            if (item.Owner is null) return false;
            for (int index = item.Owner.Items.Count - 1; index >= 0; index--)
            {
                ToolStripItem candidate = item.Owner.Items[index];
                if (candidate.Available) return ReferenceEquals(candidate, item);
            }
            return false;
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            if (e.ToolStrip is not ToolStripDropDown)
            {
                base.OnRenderToolStripBorder(e);
                return;
            }

            int radius = Math.Max(8,
                PopupVisuals.CornerRadiusLogical * e.ToolStrip.DeviceDpi / 96);
            var bounds = new RectangleF(0.5f, 0.5f,
                Math.Max(1, e.ToolStrip.Width - 1f),
                Math.Max(1, e.ToolStrip.Height - 1f));
            using GraphicsPath path = PopupVisuals.CreateBottomRoundedPath(bounds, radius);
            using var pen = new Pen(Border);
            SmoothingMode previousMode = e.Graphics.SmoothingMode;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.DrawPath(pen, path);
            e.Graphics.SmoothingMode = previousMode;
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = e.Item?.Enabled == false ? MutedText : IsDark ? Color.White : Text;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            Rectangle r = e.ImageRectangle;
            int cx = r.Left + r.Width / 2;
            int cy = r.Top + r.Height / 2;
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var pen = new Pen(Text, 1.8f);
            e.Graphics.DrawLines(pen,
            new Point[]
            {
                new Point(cx - 5, cy),
                new Point(cx - 1, cy + 4),
                new Point(cx + 6, cy - 5),
            });
        }
    }

    private sealed class ThemeColorTable : ProfessionalColorTable
    {
        public override Color ToolStripGradientBegin => Surface;
        public override Color ToolStripGradientMiddle => Surface;
        public override Color ToolStripGradientEnd => Surface;
        public override Color ToolStripBorder => Border;
        public override Color StatusStripGradientBegin => Surface;
        public override Color StatusStripGradientEnd => Surface;
        public override Color ToolStripDropDownBackground => Surface;
        public override Color ImageMarginGradientBegin => Surface;
        public override Color ImageMarginGradientMiddle => Surface;
        public override Color ImageMarginGradientEnd => Surface;
        public override Color MenuBorder => Border;
        public override Color MenuItemBorder => MenuHighlight;
        public override Color MenuItemSelected => MenuHighlight;
        public override Color MenuItemSelectedGradientBegin => MenuHighlight;
        public override Color MenuItemSelectedGradientEnd => MenuHighlight;
        public override Color MenuItemPressedGradientBegin => Pressed;
        public override Color MenuItemPressedGradientMiddle => Pressed;
        public override Color MenuItemPressedGradientEnd => Pressed;
        public override Color ButtonSelectedBorder => Border;
        public override Color ButtonSelectedGradientBegin => Hover;
        public override Color ButtonSelectedGradientMiddle => Hover;
        public override Color ButtonSelectedGradientEnd => Hover;
        public override Color ButtonPressedBorder => Border;
        public override Color ButtonPressedGradientBegin => Pressed;
        public override Color ButtonPressedGradientMiddle => Pressed;
        public override Color ButtonPressedGradientEnd => Pressed;
        public override Color SeparatorDark => Border;
        public override Color SeparatorLight => Border;
        public override Color CheckBackground => Hover;
        public override Color CheckSelectedBackground => Hover;
        public override Color CheckPressedBackground => Pressed;
    }

    static partial void ReportNativeThemeWarning(Exception exception, string message)
        => AppLog.Warn(exception, nameof(ThemeManager), message);
}
