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
    private static readonly ThemeRegistration ManagedThemes = new(ApplyManagedControl,
        ApplyRegisteredNativeTheme, ApplyCustomTheme);
    private const string NativeThemeMarkerProperty =
        "MultiExplorer.NativeTheme.4FD929EE-85DD-44C8-BC73-3A6864450CC8";

    internal static void ApplyTo(Control root)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (root is Form form) RegisterFirstPaintCloak(form);
        RefreshSystemPalette();
        // Colour values are cached as GDI objects by the owner-drawn views.
        // The first pass of a theme change releases them; paints after the
        // switch rebuild the cache for the new palette.
        GdiResourceCache.Clear();
        ManagedThemes.ApplyTo(root);
        root.Invalidate(true);
    }

    private static bool ApplyCustomTheme(Control root)
    {
        if (root is OperationDialogForm dialog)
        {
            dialog.ApplyTheme();
            return true;
        }
        if (root is BuiltInFileViewerForm viewer)
        {
            viewer.ApplyTheme();
            return true;
        }
        return false;
    }

    internal static void ApplyViewerControls(Control viewer)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (viewer is Form form) RegisterFirstPaintCloak(form);
        ManagedThemes.ApplyTo(viewer, applyCustomRoot: false);
        viewer.Invalidate(true);
    }

    private static void ApplyRegisteredNativeTheme(Control control, bool ownerChanged)
    {
        // A dialog may have changed the native theme while the application's
        // same-theme marker remained attached to this HWND.
        ApplyNativeWindowCore(control.Handle, force: ownerChanged);
        ApplyComboBoxDropDownTheme(control.Handle);
    }

    internal static void PaintManagedWindowTree(Control root)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (!root.Visible || !root.IsHandleCreated) return;

        // Paint each managed HWND on its owning UI thread. A recursive native
        // redraw here would synchronously enter the separate browser STAs.
        // Include non-client areas so list-view scrollbars are ready as well.
        NativeMethods.RedrawWindow(root.Handle, IntPtr.Zero, IntPtr.Zero,
            NativeMethods.RDW_INVALIDATE | NativeMethods.RDW_ERASE
            | NativeMethods.RDW_FRAME | NativeMethods.RDW_NOCHILDREN
            | NativeMethods.RDW_UPDATENOW);
        // Paint overlays last, especially the cover over the light Shell band.
        for (int index = root.Controls.Count - 1; index >= 0; index--)
            PaintManagedWindowTree(root.Controls[index]);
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
            case ThemedProgressBar progress:
                progress.ApplyTheme();
                return;
            case LinkLabel link:
                link.BackColor = Background;
                link.LinkColor = AccentText;
                link.ActiveLinkColor = AccentText;
                link.VisitedLinkColor = AccentText;
                link.DisabledLinkColor = DisabledText;
                return;
            case ListBox listBox:
                listBox.BackColor = Window;
                return;
            case ListView list:
                list.BackColor = Window;
                list.ForeColor = Text;
                return;
            case DataGridView grid:
                grid.BackgroundColor = Window;
                grid.GridColor = Border;
                grid.EnableHeadersVisualStyles = false;
                grid.DefaultCellStyle.BackColor = Window;
                grid.DefaultCellStyle.ForeColor = Text;
                grid.DefaultCellStyle.SelectionBackColor = ActiveSelection;
                grid.DefaultCellStyle.SelectionForeColor = ActiveSelectionText;
                grid.ColumnHeadersDefaultCellStyle.BackColor = Surface;
                grid.ColumnHeadersDefaultCellStyle.ForeColor = Text;
                grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Surface;
                grid.RowHeadersDefaultCellStyle.BackColor = Surface;
                grid.RowHeadersDefaultCellStyle.ForeColor = Text;
                return;
            case ScrollBar scrollBar when scrollBar.Parent is DataGridView:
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
        strip.BackColor = strip is CommandBar ? CommandBarBackground : Surface;
        strip.ForeColor = Text;
        if (strip is ToolStripDropDown rootDropDown)
            rootDropDown.DropShadowEnabled = false;
        strip.RenderMode = ToolStripRenderMode.ManagerRenderMode;
        strip.Renderer = new ThemeRenderer();
        ApplyToolStripItems(strip.Items);
        // OverflowButton is not part of Items. Its popup inherits the renderer,
        // but keeps the system BackColor unless it is explicitly themed; button
        // backgrounds then paint light tiles behind the dark-theme glyphs.
        if (strip is not ToolStripDropDown && strip.CanOverflow)
            ApplyToolStrip(strip.OverflowButton.DropDown);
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
        ApplyComboBoxDropDownTheme(hwnd);
        if (includeChildren)
            NativeMethods.EnumChildWindows(hwnd, (child, _) =>
            {
                ApplyNativeWindowCore(child);
                ApplyComboBoxDropDownTheme(child);
                return true;
            }, IntPtr.Zero);
    }

    private static void ApplyComboBoxDropDownTheme(IntPtr hwnd)
    {
        if (Control.FromHandle(hwnd) is not ComboBox
            || NativeMethods.GetWindowThreadProcessId(hwnd, out _)
                != NativeMethods.GetCurrentThreadId()) return;

        // A combo's popup is an owned window, outside its child-window tree.
        // Theme it separately: DarkMode_CFD fixes the closed field but leaves
        // the popup's non-client scrollbar light. Its list uses Explorer instead.
        var info = new ComboBoxInfo { Size = Marshal.SizeOf<ComboBoxInfo>() };
        if (GetComboBoxInfo(hwnd, ref info) && info.List != IntPtr.Zero)
            ApplyNativeWindowCore(info.List);
    }

    internal static void RepairNativeNavigationTheme(IntPtr root)
    {
        if (root == IntPtr.Zero) return;
        uint background = ToColorRef(NavigationPane);
        uint foreground = ToColorRef(Text);

        void RepairTree(IntPtr window)
        {
            if (!WindowClass(window).Equals("SysTreeView32", StringComparison.OrdinalIgnoreCase)
                || IsShellViewWindow(window)) return;
            // Windows can reset these colours after resume without destroying
            // the HWND or our already-themed marker. Only retheme a changed tree.
            if (NativeMethods.SendMessageI(window, 0x111F, IntPtr.Zero, IntPtr.Zero) == (IntPtr)background
                && NativeMethods.SendMessageI(window, 0x1120, IntPtr.Zero, IntPtr.Zero) == (IntPtr)foreground)
                return;
            ApplyNativeWindowCore(window, force: true);
        }

        RepairTree(root);
        NativeMethods.EnumChildWindows(root, (child, _) =>
        {
            RepairTree(child);
            return true;
        }, IntPtr.Zero);
    }

    private static void ApplyNativeWindowCore(IntPtr hwnd, bool force = false)
    {
        // Explorer and preview handlers own child windows on separate STAs.
        // SetWindowTheme and the colour messages below are synchronous: a pass
        // over the main form must never wait for a cold or busy Shell thread.
        // Each worker applies its own native subtree on its owning thread.
        if (NativeMethods.GetWindowThreadProcessId(hwnd, out _)
            != NativeMethods.GetCurrentThreadId()) return;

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
        if (windowClass.Equals("SysTreeView32", StringComparison.OrdinalIgnoreCase))
            NativeTreeScrollBar.Attach(hwnd);
        if (Control.FromHandle(hwnd) is TextBoxBase or ListBox or ScrollableControl { AutoScroll: true })
            NativeTextScrollBars.Attach(hwnd);
        // ExplorerBrowser keeps its navigation tree alive across folder changes.
        // Re-sending WM_THEMECHANGED and forcing a recursive redraw on every
        // navigation makes that tree flash through the default white canvas.
        // A window property is automatically discarded when the HWND is destroyed,
        // so newly-created/reused Shell children still receive the current theme.
        if (!MarkNativeThemeIfChanged(hwnd, useDarkTheme) && !force)
            return;

        NativeDarkMode.AllowForWindow(hwnd, useDarkTheme);

        int dark = useDarkTheme ? 1 : 0;
        // Attribute 20 is supported by current Windows 10/11; 19 is the older name.
        if (NativeMethods.DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int)) != 0)
            NativeMethods.DwmSetWindowAttribute(hwnd, 19, ref dark, sizeof(int));

        // Explorer leaves the closed field of a DropDownList white. The common
        // file-dialog theme gives both its selection field and list a dark canvas.
        string theme = useDarkTheme switch
        {
            false => "Explorer",
            true when Control.FromHandle(hwnd) is ComboBox
                { DropDownStyle: ComboBoxStyle.DropDownList } => "DarkMode_CFD",
            _ => "DarkMode_Explorer",
        };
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
            NativeMethods.SendMessageI(hwnd, 0x111D, IntPtr.Zero, (IntPtr)ToColorRef(NavigationPane)); // TVM_SETBKCOLOR
            NativeMethods.SendMessageI(hwnd, 0x111E, IntPtr.Zero, (IntPtr)foreground); // TVM_SETTEXTCOLOR
        }

        NativeMethods.SendMessageI(hwnd, 0x031A, IntPtr.Zero, IntPtr.Zero); // WM_THEMECHANGED
        NativeMethods.RedrawWindow(hwnd, IntPtr.Zero, IntPtr.Zero,
            NativeMethods.RDW_INVALIDATE | NativeMethods.RDW_ERASE
            | NativeMethods.RDW_FRAME | NativeMethods.RDW_ALLCHILDREN);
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

        protected override void OnRenderOverflowButtonBackground(ToolStripItemRenderEventArgs e)
        {
            if (e.ToolStrip is not CommandBar)
            {
                base.OnRenderOverflowButtonBackground(e);
                return;
            }

            // The stock overflow renderer paints a raised, full-height strip.
            // Match the command buttons instead, with a centred plain chevron.
            int dpi = e.ToolStrip.DeviceDpi;
            int height = Math.Min(e.Item.Height, 38 * dpi / 96);
            DrawThemedButtonBackground(e, new Rectangle(1, (e.Item.Height - height) / 2,
                Math.Max(1, e.Item.Width - 2), height));
            float halfWidth = 4f * dpi / 96;
            float halfHeight = 2f * dpi / 96;
            float centerX = e.Item.Width / 2f;
            float centerY = e.Item.Height / 2f;
            using var pen = new Pen(e.Item.Enabled ? Text : MutedText, 1.5f * dpi / 96)
            {
                StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round,
            };
            SmoothingMode previousMode = e.Graphics.SmoothingMode;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.DrawLines(pen,
            [
                new PointF(centerX - halfWidth, centerY - halfHeight),
                new PointF(centerX, centerY + halfHeight),
                new PointF(centerX + halfWidth, centerY - halfHeight),
            ]);
            e.Graphics.SmoothingMode = previousMode;
        }

        private void DrawThemedButtonBackground(ToolStripItemRenderEventArgs e,
            Rectangle? buttonBounds = null)
        {
            bool applicationMenu = e.ToolStrip is CommandBar && e.Item.Name == "btnApplicationMenu";
            bool isChecked = e.Item is ToolStripButton button && button.Checked;
            bool drawBorder = e.Item.Enabled && (e.Item.Selected || e.Item.Pressed || isChecked);
            if (e.ToolStrip is CommandBar && !drawBorder && !applicationMenu)
                return;
            Color fill = applicationMenu
                ? e.Item.Enabled && e.Item.Pressed ? ApplicationMenuPressed
                    : drawBorder ? ApplicationMenuHover : ApplicationMenuBackground
                : e.Item.Enabled && e.Item.Pressed ? Pressed
                    : drawBorder ? Hover : e.ToolStrip?.BackColor ?? Surface;
            int radius = Math.Max(2,
                ButtonCornerRadius * (e.ToolStrip?.DeviceDpi ?? 96) / 96);
            var bounds = buttonBounds ?? new Rectangle(1, 1,
                Math.Max(1, e.Item.Width - 2), Math.Max(1, e.Item.Height - 2));
            using GraphicsPath path = CreateRoundedPath(bounds, radius);
            SmoothingMode previousMode = e.Graphics.SmoothingMode;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(fill))
                e.Graphics.FillPath(brush, path);
            if ((applicationMenu || drawBorder) && (e.ToolStrip is not CommandBar || SystemInformation.HighContrast))
            {
                using var pen = new Pen(Border,
                    Math.Max(1f, (e.ToolStrip?.DeviceDpi ?? 96) / 96f));
                e.Graphics.DrawPath(pen, path);
            }
            e.Graphics.SmoothingMode = previousMode;
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            if (!e.Item.Enabled && IsDark && !SystemInformation.HighContrast)
            {
                TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, e.TextRectangle, DisabledText, e.TextFormat);
                return;
            }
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

            using var brush = new SolidBrush(e.ToolStrip.BackColor);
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
                if (e.ToolStrip is CommandBar)
                {
                    using var separator = new Pen(Border);
                    e.Graphics.DrawLine(separator, 0, e.ToolStrip.Height - 1,
                        e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
                }
                else base.OnRenderToolStripBorder(e);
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
