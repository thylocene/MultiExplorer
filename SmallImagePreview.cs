using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace MultiExplorer;

/// <summary>A bounded first image display while the separate renderer initializes.</summary>
internal static class SmallImagePreview
{
    internal const int MaximumBytes = 8 * 1024 * 1024;
    internal const long MaximumPixels = 16 * 1024 * 1024;
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".jfif", ".png", ".bmp",
    };

    internal static async Task<Bitmap?> TryReadAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellationToken.ThrowIfCancellationRequested();
        if (!Extensions.Contains(Path.GetExtension(path))) return null;
        return await Task.Run(async () =>
        {
            try
            {
                // Keep remote files and cloud placeholders in the isolated renderer.
                if (ExplorerHost.IsNetworkPath(path)
                    || (File.GetAttributes(path) & (FileAttributes.Offline | FileAttributes.ReparsePoint)) != 0)
                    return null;
                await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
                if (stream.Length is <= 0 or > MaximumBytes) return null;
                byte[] bytes = new byte[(int)stream.Length];
                await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
                using var snapshot = new MemoryStream(bytes, writable: false);
                using Image source = Image.FromStream(snapshot, useEmbeddedColorManagement: true, validateImageData: false);
                if ((long)source.Width * source.Height > MaximumPixels
                    || source.RawFormat.Guid != ImageFormat.Jpeg.Guid
                        && source.RawFormat.Guid != ImageFormat.Png.Guid
                        && source.RawFormat.Guid != ImageFormat.Bmp.Guid)
                    return null;
                cancellationToken.ThrowIfCancellationRequested();
                Bitmap? preview = new(source);
                try
                {
                    if (source.PropertyIdList.Contains(0x0112)
                        && source.GetPropertyItem(0x0112)?.Value is { Length: >= 2 } orientation)
                    {
                        preview.RotateFlip(orientation[0] switch
                        {
                            2 => RotateFlipType.RotateNoneFlipX,
                            3 => RotateFlipType.Rotate180FlipNone,
                            4 => RotateFlipType.Rotate180FlipX,
                            5 => RotateFlipType.Rotate90FlipX,
                            6 => RotateFlipType.Rotate90FlipNone,
                            7 => RotateFlipType.Rotate270FlipX,
                            8 => RotateFlipType.Rotate270FlipNone,
                            _ => RotateFlipType.RotateNoneFlipNone,
                        });
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    Bitmap result = preview;
                    preview = null;
                    return result;
                }
                finally { preview?.Dispose(); }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                or ExternalException or OutOfMemoryException)
            {
                // GDI+ also reports invalid image data as OutOfMemoryException.
                AppLog.Debug(ex, nameof(SmallImagePreview), "Deferring this image to the preview renderer.");
                return null;
            }
        }, cancellationToken).ConfigureAwait(false);
    }
}
