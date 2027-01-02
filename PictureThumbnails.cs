using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace MultiExplorer;

/// <summary>
/// Reads picture dimensions and thumbnails through the Windows Shell, so picture
/// mode supports every format Windows can preview (including HEIC and camera RAW
/// when their codecs are installed) and reuses the system thumbnail cache.
/// All members are safe to call from thread-pool threads.
/// </summary>
internal static class PictureThumbnails
{
    private static readonly Guid ShellItemImageFactoryId = new("BCC18B79-BA16-442F-80C4-8A59C30C463B");
    private static readonly Guid PropertyStoreId = new("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");
    private const int SiigbfBiggerSizeOk = 0x01;
    private const int SiigbfIconOnly = 0x04;
    private const int SiigbfThumbnailOnly = 0x08;
    private const int GpsFastPropertiesOnly = 0x02;

    // System.Image.HorizontalSize / VerticalSize and System.Photo.Orientation.
    private static readonly PropertyKey HorizontalSize = new(new Guid("6444048F-4C8B-11D1-8B70-080036B11A03"), 3);
    private static readonly PropertyKey VerticalSize = new(new Guid("6444048F-4C8B-11D1-8B70-080036B11A03"), 4);
    private static readonly PropertyKey Orientation = new(new Guid("14B81DA1-0135-4D31-96D9-6CBFC9671A99"), 274);

    /// <summary>
    /// Returns the picture's displayed size (after EXIF rotation), or null when
    /// Windows cannot report it quickly.
    /// </summary>
    internal static Size? TryGetDimensions(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Guid id = PropertyStoreId;
        if (SHGetPropertyStoreFromParsingName(path, IntPtr.Zero, GpsFastPropertiesOnly, ref id, out IntPtr pointer) < 0
            || pointer == IntPtr.Zero)
            return null;
        try
        {
            var store = (IPropertyStore)Marshal.GetObjectForIUnknown(pointer);
            try
            {
                uint width = ReadUInt32(store, HorizontalSize);
                uint height = ReadUInt32(store, VerticalSize);
                if (width == 0 || height == 0) return null;
                // Orientations 5-8 rotate the picture by 90 degrees.
                uint orientation = ReadUInt32(store, Orientation);
                return orientation is >= 5 and <= 8
                    ? new Size((int)height, (int)width)
                    : new Size((int)width, (int)height);
            }
            finally { Marshal.ReleaseComObject(store); }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            AppLog.Debug(ex, nameof(PictureThumbnails), $"Could not read the dimensions of \"{path}\".");
            return null;
        }
        finally { Marshal.Release(pointer); }
    }

    /// <summary>
    /// Returns a thumbnail that fits within <paramref name="maximumSide"/> pixels
    /// and keeps the picture's aspect ratio, or the item's icon when
    /// <paramref name="iconOnly"/> is set. The caller owns the bitmap.
    /// </summary>
    internal static Bitmap? TryGetImage(string path, int maximumSide, bool iconOnly)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Guid id = ShellItemImageFactoryId;
        if (NativeMethods.SHCreateItemFromParsingName(path, IntPtr.Zero, ref id, out IntPtr pointer) < 0
            || pointer == IntPtr.Zero)
            return null;
        IntPtr bitmapHandle = IntPtr.Zero;
        try
        {
            var factory = (IShellItemImageFactory)Marshal.GetObjectForIUnknown(pointer);
            try
            {
                int flags = iconOnly ? SiigbfIconOnly | SiigbfBiggerSizeOk : SiigbfThumbnailOnly;
                var size = new NativeSize(maximumSide, maximumSide);
                if (factory.GetImage(size, flags, out bitmapHandle) < 0 || bitmapHandle == IntPtr.Zero)
                    return null;
                return FromShellBitmap(bitmapHandle);
            }
            finally { Marshal.ReleaseComObject(factory); }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException)
        {
            AppLog.Debug(ex, nameof(PictureThumbnails), $"Could not create a thumbnail for \"{path}\".");
            return null;
        }
        finally
        {
            if (bitmapHandle != IntPtr.Zero) DeleteObject(bitmapHandle);
            Marshal.Release(pointer);
        }
    }

    /// <summary>
    /// Copies a Shell bitmap, keeping its alpha channel when it has one.
    /// GetDIBits with a negative height always returns rows top-down, whatever
    /// row order the Shell's bitmap uses internally.
    /// </summary>
    private static Bitmap? FromShellBitmap(IntPtr handle)
    {
        var section = new DibSection();
        if (GetObject(handle, Marshal.SizeOf<DibSection>(), ref section) == 0
            || section.Bitmap.Width <= 0 || section.Bitmap.Height <= 0)
            return Image.FromHbitmap(handle);

        int width = section.Bitmap.Width;
        int height = Math.Abs(section.Bitmap.Height);
        var header = new BitmapInfoHeader
        {
            Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
            Width = width,
            Height = -height, // top-down
            Planes = 1,
            BitCount = 32,
        };
        var result = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        BitmapData data = result.LockBits(new Rectangle(0, 0, width, height),
            ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        bool copied;
        IntPtr screen = GetDC(IntPtr.Zero);
        try
        {
            copied = GetDIBits(screen, handle, 0, (uint)height, data.Scan0, ref header, 0) == height;
            if (copied)
            {
                unsafe
                {
                    var pixels = new Span<byte>((byte*)data.Scan0, data.Stride * height);
                    bool hasAlpha = false;
                    for (int offset = 3; offset < pixels.Length; offset += 4)
                        if (pixels[offset] != 0) { hasAlpha = true; break; }
                    // Photo thumbnails often arrive with an empty alpha channel.
                    if (!hasAlpha)
                        for (int offset = 3; offset < pixels.Length; offset += 4) pixels[offset] = 255;
                }
            }
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, screen);
            result.UnlockBits(data);
        }
        if (copied) return result;
        result.Dispose();
        return Image.FromHbitmap(handle);
    }

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(IntPtr deviceContext, IntPtr bitmap, uint startScan, uint scanLines,
        IntPtr bits, ref BitmapInfoHeader header, uint usage);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr window, IntPtr deviceContext);

    private static uint ReadUInt32(IPropertyStore store, PropertyKey key)
    {
        PropertyKey local = key;
        var value = new PropVariant();
        try
        {
            if (store.GetValue(ref local, ref value) < 0) return 0;
            return value.VarType switch
            {
                19 => value.UInt32,          // VT_UI4
                18 => value.UInt16,          // VT_UI2
                3 or 22 or 23 => value.UInt32, // VT_I4 / VT_INT / VT_UINT
                _ => 0,
            };
        }
        finally { PropVariantClear(ref value); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct NativeSize(int width, int height)
    {
        private readonly int _width = width;
        private readonly int _height = height;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private readonly struct PropertyKey(Guid formatId, uint propertyId)
    {
        private readonly Guid _formatId = formatId;
        private readonly uint _propertyId = propertyId;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)] internal ushort VarType;
        [FieldOffset(8)] internal uint UInt32;
        [FieldOffset(8)] internal ushort UInt16;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        internal int Type;
        internal int Width;
        internal int Height;
        internal int WidthBytes;
        internal ushort Planes;
        internal ushort BitsPixel;
        internal IntPtr Bits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        internal uint Size;
        internal int Width;
        internal int Height;
        internal ushort Planes;
        internal ushort BitCount;
        internal uint Compression;
        internal uint SizeImage;
        internal int XPelsPerMeter;
        internal int YPelsPerMeter;
        internal uint ClrUsed;
        internal uint ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DibSection
    {
        internal BitmapInfo Bitmap;
        internal BitmapInfoHeader Header;
        internal uint BitField0;
        internal uint BitField1;
        internal uint BitField2;
        internal IntPtr Section;
        internal uint Offset;
    }

    [ComImport]
    [Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(NativeSize size, int flags, out IntPtr bitmap);
    }

    [ComImport]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, ref PropVariant value);
        [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
        [PreserveSig] int Commit();
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetPropertyStoreFromParsingName(string path, IntPtr bindContext, int flags,
        ref Guid riid, out IntPtr store);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant value);

    [DllImport("gdi32.dll")]
    private static extern int GetObject(IntPtr handle, int size, ref DibSection section);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr handle);
}
