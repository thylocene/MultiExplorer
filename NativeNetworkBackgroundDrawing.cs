using System.Runtime.InteropServices;

namespace MultiExplorer;

/// <summary>Matches the Shell's native dark canvas to the application palette.</summary>
internal sealed class NativeNetworkBackgroundDrawing : IDisposable
{
    private IntPtr _maskDc, _mask, _previousBitmap, _brush;
    private IntPtr _colorDc, _colorBitmap, _previousColorBitmap;
    private Size _size;
    private uint _brushColor;
    private uint _nativeCanvas = 0x00191919;
    private bool _disposed, _failureReported;

    internal void Paint(IntPtr dc, Size size, Color background, bool normalizePixels = false)
    {
        if (_disposed || dc == IntPtr.Zero || size.Width <= 0 || size.Height <= 0) return;
        uint desired = (uint)(background.R | (background.G << 8) | (background.B << 16));
        ReadNativeCanvas(dc, size);
        if (_nativeCanvas == desired || !EnsureMask(dc, size)) return;
        IntPtr target = dc;
        if (normalizePixels)
        {
            // Normalise DirectUI's cached header pixels to RGB before building
            // the colour mask, keeping this work off the Shell's own paint DC.
            if (!EnsureColorBuffer(dc, size)
                || !BitBlt(_colorDc, 0, 0, size.Width, size.Height, dc, 0, 0, 0x00CC0020))
            {
                ReportFailure();
                return;
            }
            target = _colorDc;
        }
        if (_brush == IntPtr.Zero || _brushColor != desired)
        {
            if (_brush != IntPtr.Zero) DeleteObject(_brush);
            _brush = CreateSolidBrush(desired);
            _brushColor = desired;
        }
        if (_brush == IntPtr.Zero) { ReportFailure(); return; }

        // A monochrome copy marks only pixels matching the native canvas.
        // The masked fill leaves text, selection, group headers and icon colours
        // in the native drawing intact, without resetting DirectUI resources.
        uint previousBackground = SetBkColor(target, _nativeCanvas);
        try
        {
            if (!BitBlt(_maskDc, 0, 0, size.Width, size.Height, target, 0, 0, 0x00CC0020))
            {
                ReportFailure();
                return;
            }
            IntPtr previousBrush = SelectObject(target, _brush);
            try
            {
                // Foreground PATCOPY, background DSTCOPY: fill matching pixels.
                if (!MaskBlt(target, 0, 0, size.Width, size.Height, target, 0, 0,
                        _mask, 0, 0, 0xAAF00021))
                    ReportFailure();
            }
            finally { SelectObject(target, previousBrush); }
        }
        finally { SetBkColor(target, previousBackground); }

        // Recolour cached header pixels entirely in the private RGB buffer.
        // Copy back only that strip, preserving the Shell's live paint state.
        if (normalizePixels && !BitBlt(dc, 0, 0, size.Width, size.Height, target, 0, 0, 0x00CC0020))
            ReportFailure();
    }

    private void ReadNativeCanvas(IntPtr dc, Size size)
    {
        if (size.Width < 8 || size.Height < 8) return;
        // Sample margins below the header. Windows versions use different
        // neutral dark canvases; ignore coloured selection/hover and clipped
        // scrollbar pixels. Partial repaints retain the last native colour.
        Span<Point> points =
        [
            new(2, size.Height / 2), new(size.Width - 3, size.Height / 2),
            new(2, Math.Max(0, size.Height - 20)), new(size.Width - 3, Math.Max(0, size.Height - 20)),
            new(size.Width / 3, size.Height - 3), new(size.Width * 2 / 3, size.Height - 3),
        ];
        Span<uint> colors = stackalloc uint[points.Length];
        for (int index = 0; index < points.Length; index++)
            colors[index] = GetPixel(dc, points[index].X, points[index].Y);
        int mostMatches = 1;
        foreach (uint color in colors)
        {
            uint red = color & 0xFF;
            if (color > 0x00FFFFFF || red is < 16 or > 40
                || ((color >> 8) & 0xFF) != red || ((color >> 16) & 0xFF) != red)
                continue;
            int matches = 0;
            foreach (uint candidate in colors)
                if (candidate == color) matches++;
            if (matches <= mostMatches) continue;
            mostMatches = matches;
            _nativeCanvas = color;
        }
    }

    private bool EnsureMask(IntPtr dc, Size size)
    {
        if (_maskDc != IntPtr.Zero && _size == size) return true;
        ReleaseMask();
        _maskDc = CreateCompatibleDC(dc);
        if (_maskDc != IntPtr.Zero)
        {
            _mask = CreateBitmap(size.Width, size.Height, 1, 1, IntPtr.Zero);
            if (_mask != IntPtr.Zero)
            {
                _previousBitmap = SelectObject(_maskDc, _mask);
                if (_previousBitmap != IntPtr.Zero && _previousBitmap != (IntPtr)(-1))
                {
                    _size = size;
                    return true;
                }
                _previousBitmap = IntPtr.Zero;
            }
        }
        ReleaseMask();
        ReportFailure();
        return false;
    }

    private bool EnsureColorBuffer(IntPtr dc, Size size)
    {
        if (_colorBitmap != IntPtr.Zero) return true;
        _colorDc = CreateCompatibleDC(dc);
        if (_colorDc == IntPtr.Zero) return false;
        var info = new BitmapInfo
        {
            HeaderSize = (uint)Marshal.SizeOf<BitmapInfo>(),
            Width = size.Width,
            Height = -size.Height,
            Planes = 1,
            BitCount = 24,
        };
        _colorBitmap = CreateDIBSection(dc, ref info, 0, out _, IntPtr.Zero, 0);
        if (_colorBitmap != IntPtr.Zero)
        {
            _previousColorBitmap = SelectObject(_colorDc, _colorBitmap);
            if (_previousColorBitmap != IntPtr.Zero && _previousColorBitmap != (IntPtr)(-1))
                return true;
            _previousColorBitmap = IntPtr.Zero;
            DeleteObject(_colorBitmap);
            _colorBitmap = IntPtr.Zero;
        }
        DeleteDC(_colorDc);
        _colorDc = IntPtr.Zero;
        return false;
    }

    private void ReportFailure()
    {
        if (_failureReported) return;
        _failureReported = true;
        AppLog.Debug(nameof(NativeNetworkBackgroundDrawing), "Could not repaint the native Network canvas.");
    }

    private void ReleaseMask()
    {
        if (_previousColorBitmap != IntPtr.Zero) SelectObject(_colorDc, _previousColorBitmap);
        if (_colorBitmap != IntPtr.Zero) DeleteObject(_colorBitmap);
        if (_colorDc != IntPtr.Zero) DeleteDC(_colorDc);
        _colorDc = _colorBitmap = _previousColorBitmap = IntPtr.Zero;
        if (_previousBitmap != IntPtr.Zero) SelectObject(_maskDc, _previousBitmap);
        if (_mask != IntPtr.Zero) DeleteObject(_mask);
        if (_maskDc != IntPtr.Zero) DeleteDC(_maskDc);
        _maskDc = _mask = _previousBitmap = IntPtr.Zero;
        _size = Size.Empty;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        internal uint HeaderSize;
        internal int Width, Height;
        internal ushort Planes, BitCount;
        internal uint Compression, ImageSize;
        internal int XPelsPerMeter, YPelsPerMeter;
        internal uint ColorsUsed, ColorsImportant;
    }

    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc,
        ref BitmapInfo info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ReleaseMask();
        if (_brush != IntPtr.Zero) DeleteObject(_brush);
        _brush = IntPtr.Zero;
    }

    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateBitmap(int width, int height, uint planes, uint bits, IntPtr data);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateSolidBrush(uint color);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr value);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr value);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern uint SetBkColor(IntPtr dc, uint color);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(IntPtr dc, int x, int y);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr target, int x, int y,
        int width, int height, IntPtr source, int sourceX, int sourceY, uint operation);
    [DllImport("gdi32.dll")] private static extern bool MaskBlt(IntPtr target, int x, int y,
        int width, int height, IntPtr source, int sourceX, int sourceY,
        IntPtr mask, int maskX, int maskY, uint operation);
}
