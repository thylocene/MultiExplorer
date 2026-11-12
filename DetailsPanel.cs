using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MultiExplorer;

/// <summary>
/// A strip panel docked at the bottom of a PanelView that shows the name, type,
/// date modified, and size of the currently selected file/folder.
/// Updated on each PollPath tick via ShowItem().
/// Metadata and the shell icon are gathered on a background thread; OnPaint
/// only draws the last completed snapshot and never touches the file system.
/// </summary>
internal sealed class DetailsPanel : Panel
{
    private string? _filePath;
    private ItemSnapshot? _snapshot;
    private CancellationTokenSource? _snapshotLoadCts;

    // GDI objects are cached across paints: OnPaint runs on every hover,
    // resize and theme repaint and must not allocate brushes, pens or fonts.
    private SolidBrush? _textBrush;
    private SolidBrush? _mutedBrush;
    private Pen? _borderPen;
    private Font? _boldFont;
    private Color _textBrushColor;
    private Color _mutedBrushColor;
    private Color _borderPenColor;
    private float _boldFontSize = -1f;
    private FontFamily? _boldFontFamily;

    public DetailsPanel()
    {
        Height      = 120;
        BackColor   = ThemeManager.Window;
        BorderStyle = BorderStyle.None;
        Padding     = new Padding(8, 6, 8, 6);
    }

    public void ShowItem(string? filePath)
    {
        if (_filePath == filePath) return;
        _filePath = filePath;

        _snapshotLoadCts?.Cancel();
        _snapshotLoadCts = null;

        if (string.IsNullOrEmpty(filePath))
        {
            ClearSnapshot();
            Invalidate();
            return;
        }

        // Until the new snapshot arrives the previous one stays on screen —
        // repainting is cheap and this avoids a placeholder flash between
        // quick selection changes.
        var cts = new CancellationTokenSource();
        _snapshotLoadCts = cts;
        _ = LoadSnapshotAsync(filePath, cts);
    }

    internal void ApplyTheme()
    {
        BackColor = ThemeManager.Window;
        ForeColor = ThemeManager.Text;
        // Cached brushes, pen and font refresh themselves from the new theme
        // colors the next time OnPaint runs.
        Invalidate();
    }

    private async Task LoadSnapshotAsync(string path, CancellationTokenSource cts)
    {
        ItemSnapshot? snapshot = null;
        try
        {
            snapshot = await Task.Run(
                () => BuildSnapshot(path), cts.Token).ConfigureAwait(false);

            if (cts.IsCancellationRequested || !ReferenceEquals(cts, _snapshotLoadCts)
                || IsDisposed || !IsHandleCreated)
                return;

            // Copy before marshalling: the delegate would otherwise capture
            // the variable, which is cleared below on successful hand-off.
            ItemSnapshot applied = snapshot;
            if (InvokeRequired)
                BeginInvoke(new Action(() => ApplySnapshot(path, applied, cts)));
            else
                ApplySnapshot(path, applied, cts);
            snapshot = null; // ownership handed to ApplySnapshot
        }
        catch (OperationCanceledException)
        {
            // The selection changed again while this load was in flight.
        }
        catch (Exception ex)
        {
            AppLog.Debug(ex, nameof(LoadSnapshotAsync));
        }
        finally
        {
            // Covers every abandoned path: superseded selection, cancelled
            // load, or a marshal that failed because the control was disposed.
            snapshot?.Icon?.Dispose();
        }
    }

    private void ApplySnapshot(string path, ItemSnapshot snapshot, CancellationTokenSource cts)
    {
        if (IsDisposed || cts.IsCancellationRequested
            || !ReferenceEquals(cts, _snapshotLoadCts)
            || !string.Equals(path, _filePath, StringComparison.OrdinalIgnoreCase))
        {
            snapshot.Icon?.Dispose();
            return;
        }

        _snapshot?.Icon?.Dispose();
        _snapshot = snapshot;
        Invalidate();
    }

    private void ClearSnapshot()
    {
        _snapshot?.Icon?.Dispose();
        _snapshot = null;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Graphics g = e.Graphics;

        // Top separator line
        Pen borderPen = _borderPen = RefreshColorObject(
            _borderPen, ref _borderPenColor, ThemeManager.Border,
            static color => new Pen(color));
        g.DrawLine(borderPen, 0, 0, Width, 0);

        ItemSnapshot? snapshot = _snapshot;
        if (snapshot is null || !snapshot.Exists)
        {
            DrawPlaceholder(g);
            return;
        }

        SolidBrush textBrush = _textBrush = RefreshColorObject(
            _textBrush, ref _textBrushColor, ThemeManager.Text,
            static color => new SolidBrush(color));
        SolidBrush mutedBrush = _mutedBrush = RefreshColorObject(
            _mutedBrush, ref _mutedBrushColor, ThemeManager.MutedText,
            static color => new SolidBrush(color));
        Font boldFont = _boldFont = RefreshBoldFont(_boldFont);

        if (snapshot.Icon is not null)
            g.DrawImage(snapshot.Icon, Padding.Left, Padding.Top + 4, 32, 32);

        int textX = Padding.Left + 40;
        int y     = Padding.Top;

        // Name (bold)
        g.DrawString(snapshot.Name, boldFont, textBrush, textX, y);
        y += (int)boldFont.GetHeight(g) + 2;

        // Type
        g.DrawString(snapshot.TypeText, Font, mutedBrush, textX, y);
        y += (int)Font.GetHeight(g) + 1;

        if (snapshot.SizeText is not null)
        {
            g.DrawString(snapshot.SizeText, Font, mutedBrush, textX, y);
            y += (int)Font.GetHeight(g) + 1;
        }

        if (snapshot.ModifiedText is not null)
            g.DrawString(snapshot.ModifiedText, Font, mutedBrush, textX, y);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _snapshotLoadCts?.Cancel();
            _snapshotLoadCts?.Dispose();
            _snapshotLoadCts = null;
            ClearSnapshot();
            _textBrush?.Dispose();
            _mutedBrush?.Dispose();
            _borderPen?.Dispose();
            _boldFont?.Dispose();
        }
        base.Dispose(disposing);
    }

    // ── Snapshot construction (background thread) ────────────────────────────

    private static ItemSnapshot BuildSnapshot(string path)
    {
        bool isDirectory = Directory.Exists(path);
        if (!isDirectory && !File.Exists(path))
        {
            return new ItemSnapshot(path, false, Path.GetFileName(path),
                string.Empty, null, null, null);
        }

        string name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar));
        if (string.IsNullOrEmpty(name)) name = path;

        string? sizeText = null;
        string? modifiedText = null;
        try
        {
            if (isDirectory)
            {
                modifiedText = $"Modified: {Directory.GetLastWriteTime(path):g}";
            }
            else
            {
                sizeText = FormatSize(new FileInfo(path).Length);
                modifiedText = $"Modified: {File.GetLastWriteTime(path):g}";
            }
        }
        catch (Exception ex) { AppLog.Debug(ex, nameof(BuildSnapshot)); }

        return new ItemSnapshot(path, true, name,
            isDirectory ? "File folder" : GetFileType(path),
            sizeText, modifiedText, GetShellIcon(path, 32));
    }

    private sealed record ItemSnapshot(
        string FilePath,
        bool Exists,
        string Name,
        string TypeText,
        string? SizeText,
        string? ModifiedText,
        Bitmap? Icon);

    // ── GDI object caching ────────────────────────────────────────────────────

    private static T RefreshColorObject<T>(
        T? current, ref Color cachedColor, Color color, Func<Color, T> factory)
        where T : IDisposable
    {
        if (current is not null && cachedColor == color) return current;
        current?.Dispose();
        cachedColor = color;
        return factory(color);
    }

    private Font RefreshBoldFont(Font? current)
    {
        float fontSize = Font.Size + 1;
        if (current is not null
            && _boldFontSize == fontSize
            && _boldFontFamily == Font.FontFamily)
            return current;

        current?.Dispose();
        _boldFontSize = fontSize;
        _boldFontFamily = Font.FontFamily;
        return new Font(Font.FontFamily, fontSize, FontStyle.Bold);
    }

    // ── Drawing helpers ───────────────────────────────────────────────────────

    private void DrawPlaceholder(Graphics g)
    {
        using var brush = new SolidBrush(ThemeManager.MutedText);
        var sf = new StringFormat
        {
            Alignment     = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
        };
        g.DrawString("No item selected", Font, brush, ClientRectangle, sf);
    }

    private static Bitmap? GetShellIcon(string path, int size)
    {
        try
        {
            var shfi = new NativeMethods.SHFILEINFOW();
            const uint SHGFI_ICON      = 0x100;
            const uint SHGFI_SMALLICON = 0x001;
            uint flags = SHGFI_ICON | (size <= 16 ? SHGFI_SMALLICON : 0u);
            NativeMethods.SHGetFileInfoW(path, 0, ref shfi,
                (uint)Marshal.SizeOf(shfi), flags);
            if (shfi.hIcon == IntPtr.Zero) return null;
            var bmp = Icon.FromHandle(shfi.hIcon).ToBitmap();
            NativeMethods.DestroyIcon(shfi.hIcon);
            return bmp;
        }
        catch (Exception ex) { AppLog.Debug(ex, nameof(GetShellIcon)); return null; }
    }

    private static string GetFileType(string path)
    {
        try
        {
            var shfi = new NativeMethods.SHFILEINFOW();
            const uint SHGFI_TYPENAME = 0x400;
            NativeMethods.SHGetFileInfoW(path, 0, ref shfi,
                (uint)Marshal.SizeOf(shfi), SHGFI_TYPENAME);
            return string.IsNullOrEmpty(shfi.szTypeName) ? "File" : shfi.szTypeName;
        }
        catch (Exception ex) { AppLog.Debug(ex, nameof(GetFileType)); return "File"; }
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024)             return $"{bytes} bytes";
        if (bytes < 1024 * 1024)      return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / 1024.0 / 1024:F1} MB";
        return $"{bytes / 1024.0 / 1024 / 1024:F2} GB";
    }
}
