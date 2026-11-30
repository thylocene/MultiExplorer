using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace MultiExplorer;

internal sealed partial class BreadcrumbFolderPopup
{
    private Bitmap? _rowHeightSpacer;
    private Bitmap? _folderIcon;
    private int _folderIconSize;
    private bool _appearanceReady;
    private int _hoveredFolderIndex = -1;
    private float AppearanceScale => DeviceDpi / 96F * Math.Max(1F, Font.SizeInPoints / 10F);

    private int AppearancePixels(float logical) => Math.Max(1, (int)Math.Round(logical * AppearanceScale));

    private void UpdateAppearanceMetrics()
    {
        if (!_appearanceReady || _closing) return;
        int iconSize = AppearancePixels(16);
        if (_folderIconSize != iconSize)
        {
            _folderIcon?.Dispose();
            _folderIcon = LoadFolderIcon(iconSize);
            _folderIconSize = iconSize;
        }
        int height = Math.Clamp(Math.Max(AppearancePixels(26),
            lvwFolders.Font.Height + AppearancePixels(6)), 1, 256);
        if (imlRowHeight.ImageSize.Height != height || _rowHeightSpacer is null)
        {
            imlRowHeight.Images.Clear();
            _rowHeightSpacer?.Dispose();
            imlRowHeight.ImageSize = new Size(1, height);
            _rowHeightSpacer = new Bitmap(1, height);
            imlRowHeight.Images.Add(_rowHeightSpacer);
        }
        float titleSize = Font.SizeInPoints * 1.1F;
        if (titleFont is null || Math.Abs(titleFont.SizeInPoints - titleSize) > 0.01F)
        {
            Font? previous = titleFont;
            titleFont = new Font(Font.FontFamily, titleSize, FontStyle.Bold);
            lblFilter.Font = titleFont;
            previous?.Dispose();
        }
        UpdateFolderColumnWidth();
        Invalidate(true);
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        UpdateAppearanceMetrics();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        UpdateAppearanceMetrics();
        UpdatePopupRegion();
    }

    private void DisposeAppearanceResources()
    {
        _rowHeightSpacer?.Dispose();
        _folderIcon?.Dispose();
    }

    private void SearchFocusChanged(object? sender, EventArgs e)
    {
        pnlSearch.Invalidate();
        UpdateStatus();
    }

    private void btnClear_Click(object? sender, EventArgs e)
    {
        txtFilter.Clear();
        txtFilter.Focus();
    }

    private void pnlSearch_Paint(object? sender, PaintEventArgs e)
    {
        e.Graphics.Clear(ThemeManager.Surface);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var bounds = new RectangleF(0.75F, 0.75F,
            Math.Max(1F, pnlSearch.Width - 1.5F), Math.Max(1F, pnlSearch.Height - 1.5F));
        using GraphicsPath path = CreateSoftRectangle(bounds, AppearancePixels(7));
        using var fill = new SolidBrush(ThemeManager.Window);
        using var outline = new Pen(pnlSearch.ContainsFocus ? ThemeManager.AccentText
            : Color.FromArgb(160, ThemeManager.Border), Math.Max(1F, DeviceDpi / 96F));
        e.Graphics.FillPath(fill, path);
        e.Graphics.DrawPath(outline, path);
    }

    private void pnlSearchIcon_Paint(object? sender, PaintEventArgs e)
    {
        float scale = AppearanceScale;
        float left = (pnlSearchIcon.Width - 16F * scale) / 2F;
        float top = (pnlSearchIcon.Height - 16F * scale) / 2F;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(ThemeManager.MutedText, 1.6F * scale)
        {
            StartCap = LineCap.Round, EndCap = LineCap.Round,
        };
        e.Graphics.DrawEllipse(pen, left + scale, top + scale, 9F * scale, 9F * scale);
        e.Graphics.DrawLine(pen, left + 9F * scale, top + 9F * scale,
            left + 14F * scale, top + 14F * scale);
    }

    private void pnlFooter_Paint(object? sender, PaintEventArgs e)
    {
        using var pen = new Pen(Color.FromArgb(100, ThemeManager.Border));
        e.Graphics.DrawLine(pen, 0, 0, pnlFooter.Width, 0);
    }

    private void lvwFolders_DrawItem(object? sender, DrawListViewItemEventArgs e)
    {
        ListViewItem item = e.Item;
        bool selected = item.Selected;
        bool hovered = item.Index == _hoveredFolderIndex;
        using var fill = new SolidBrush(selected ? ThemeManager.ActiveSelection
            : hovered ? ThemeManager.MenuHighlight : ThemeManager.Surface);
        e.Graphics.FillRectangle(fill, new Rectangle(0, e.Bounds.Top,
            lvwFolders.ClientSize.Width, e.Bounds.Height));
        int iconSize = AppearancePixels(16);
        var icon = new Rectangle(e.Bounds.Left + AppearancePixels(12),
            e.Bounds.Top + (e.Bounds.Height - iconSize) / 2, iconSize, iconSize);
        if (_folderIcon is not null)
        {
            e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
            e.Graphics.DrawImage(_folderIcon, icon);
        }
        int textLeft = icon.Right + AppearancePixels(10);
        var text = new Rectangle(textLeft, e.Bounds.Top,
            Math.Max(1, e.Bounds.Right - AppearancePixels(10) - textLeft), e.Bounds.Height);
        TextRenderer.DrawText(e.Graphics, item.Text, lvwFolders.Font, text,
            selected ? ThemeManager.ActiveSelectionText : ThemeManager.Text,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter
                | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis
                | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
    }

    private static Bitmap? LoadFolderIcon(int pixelSize)
    {
        var info = new NativeMethods.SHFILEINFOW();
        try
        {
            // A generic directory avoids opening folders or invoking per-path
            // icon handlers while still using Explorer's actual, untinted icon.
            uint flags = NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_USEFILEATTRIBUTES;
            if (pixelSize <= 16) flags |= NativeMethods.SHGFI_SMALLICON;
            if (NativeMethods.SHGetFileInfoW("folder", NativeMethods.FILE_ATTRIBUTE_DIRECTORY,
                    ref info, (uint)Marshal.SizeOf<NativeMethods.SHFILEINFOW>(), flags) == IntPtr.Zero
                || info.hIcon == IntPtr.Zero)
            {
                AppLog.Warn(null, nameof(BreadcrumbFolderPopup), "Windows did not return its standard folder icon.");
                return null;
            }
            using Icon icon = Icon.FromHandle(info.hIcon);
            return icon.ToBitmap();
        }
        catch (Exception ex) when (ex is ArgumentException or ExternalException)
        {
            AppLog.Warn(ex, nameof(BreadcrumbFolderPopup), "Could not load the Windows folder icon.");
            return null;
        }
        finally
        {
            if (info.hIcon != IntPtr.Zero) NativeMethods.DestroyIcon(info.hIcon);
        }
    }

    private void lvwFolders_MouseMove(object? sender, MouseEventArgs e)
    {
        int index = lvwFolders.GetItemAt(e.X, e.Y)?.Index ?? -1;
        if (_hoveredFolderIndex == index) return;
        _hoveredFolderIndex = index;
        lvwFolders.Cursor = index >= 0 ? Cursors.Hand : Cursors.Default;
        lvwFolders.Invalidate();
    }

    private void lvwFolders_MouseLeave(object? sender, EventArgs e)
    {
        _hoveredFolderIndex = -1;
        lvwFolders.Cursor = Cursors.Default;
        lvwFolders.Invalidate();
    }

    private static GraphicsPath CreateSoftRectangle(RectangleF bounds, float radius)
    {
        float diameter = Math.Max(1F, Math.Min(radius * 2F, Math.Min(bounds.Width, bounds.Height)));
        var path = new GraphicsPath();
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    private sealed class FolderListView : ListView
    {
        internal FolderListView() => DoubleBuffered = true;

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x204E /* WM_REFLECT_NOTIFY */ && message.LParam != IntPtr.Zero
                && Marshal.PtrToStructure<NotificationHeader>(message.LParam).Code == -12 /* NM_CUSTOMDRAW */)
            {
                var draw = Marshal.PtrToStructure<FolderCustomDraw>(message.LParam);
                if (draw.Header.Code == -12 /* NM_CUSTOMDRAW */
                    && draw.Stage == 0x00010001 /* CDDS_ITEMPREPAINT */
                    && draw.DeviceContext != IntPtr.Zero && draw.Item < (nuint)VirtualListSize)
                {
                    int index = (int)draw.Item;
                    using Graphics graphics = Graphics.FromHdc(draw.DeviceContext);
                    // Details views can supply an empty custom-draw rectangle.
                    // Use the same native row geometry as scrolling/hit testing.
                    OnDrawItem(new DrawListViewItemEventArgs(graphics, Items[index],
                        GetItemRect(index), index, (ListViewItemStates)draw.ItemState));
                    // We painted the entire row. Prevent the themed list from
                    // adding its own selection background and focus outline.
                    message.Result = (IntPtr)0x0004; // CDRF_SKIPDEFAULT
                    return;
                }
            }
            base.WndProc(ref message);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NotificationHeader
        {
            internal IntPtr Window;
            internal nuint Id;
            internal int Code;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FolderCustomDraw
        {
            internal NotificationHeader Header;
            internal uint Stage;
            internal IntPtr DeviceContext;
            internal NativeMethods.RECT Bounds;
            internal nuint Item;
            internal uint ItemState;
            internal IntPtr ItemParameter;
        }
    }
}
