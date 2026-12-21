using System.Runtime.InteropServices;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace MultiExplorer;

/// <summary>Renders a bounded initial page while the interactive document renderer loads.</summary>
internal static class FirstPdfPagePreview
{
    internal const int MaximumBytes = 32 * 1024 * 1024;
    private const int MaximumDimension = 1600;
    private static readonly SemaphoreSlim PreparationGate = new(1, 1);
    private static bool _prepared;
    private static readonly byte[] PreparationDocument =
        "%PDF-1.4\n1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n2 0 obj\n<< /Type /Pages /Count 1 /Kids [3 0 R] >>\nendobj\n3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 1 1] /Resources << >> >>\nendobj\nxref\n0 4\n0000000000 65535 f \n0000000009 00000 n \n0000000058 00000 n \n0000000115 00000 n \ntrailer\n<< /Size 4 /Root 1 0 R >>\nstartxref\n199\n%%EOF\n"u8.ToArray();

    internal static async Task<bool> PrepareAsync(CancellationToken cancellationToken = default)
    {
        await PreparationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_prepared) return true;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                await Task.Run(async () =>
                {
                    using var snapshot = new MemoryStream(PreparationDocument, writable: false);
                    using IRandomAccessStream input = snapshot.AsRandomAccessStream();
                    PdfDocument document = await PdfDocument.LoadFromStreamAsync(input).AsTask(timeout.Token).ConfigureAwait(false);
                    using PdfPage page = document.GetPage(0);
                    using var rendered = new InMemoryRandomAccessStream();
                    await page.RenderToStreamAsync(rendered, new PdfPageRenderOptions
                    { DestinationWidth = 1, DestinationHeight = 1 }).AsTask(timeout.Token).ConfigureAwait(false);
                }, timeout.Token).ConfigureAwait(false);
                _prepared = true;
                return true;
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                AppLog.Debug(nameof(FirstPdfPagePreview), "Initial page preparation will retry when a document is opened.");
                return false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                or ExternalException or OutOfMemoryException)
            {
                AppLog.Debug(ex, nameof(FirstPdfPagePreview), "The interactive renderer remains available without initial page preparation.");
                return false;
            }
        }
        finally { PreparationGate.Release(); }
    }

    internal static async Task<Bitmap?> TryReadAsync(string path, Size viewport, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        cancellationToken.ThrowIfCancellationRequested();
        if (!Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase)) return null;
        return await Task.Run(async () =>
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                if (ExplorerHost.IsNetworkPath(path)
                    || (File.GetAttributes(path) & (FileAttributes.Offline | FileAttributes.ReparsePoint)) != 0)
                    return null;
                byte[] bytes;
                await using (var file = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    if (file.Length is <= 0 or > MaximumBytes) return null;
                    bytes = new byte[(int)file.Length];
                    await file.ReadExactlyAsync(bytes, timeout.Token).ConfigureAwait(false);
                }
                // Give the native PDF object its own snapshot, never the original file handle.
                using var snapshot = new MemoryStream(bytes, writable: false);
                using IRandomAccessStream input = snapshot.AsRandomAccessStream();
                PdfDocument document = await PdfDocument.LoadFromStreamAsync(input).AsTask(timeout.Token).ConfigureAwait(false);
                if (document.PageCount == 0) return null;
                using PdfPage page = document.GetPage(0);
                double width = page.Size.Width;
                double height = page.Size.Height;
                if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0) return null;
                double factor = Math.Min(Math.Clamp(viewport.Width, 1, MaximumDimension) / width,
                    Math.Clamp(viewport.Height, 1, MaximumDimension) / height);
                int targetWidth = Math.Max(1, (int)Math.Round(width * factor));
                int targetHeight = Math.Max(1, (int)Math.Round(height * factor));
                using var rendered = new InMemoryRandomAccessStream();
                await page.RenderToStreamAsync(rendered, new PdfPageRenderOptions
                {
                    DestinationWidth = (uint)targetWidth,
                    DestinationHeight = (uint)targetHeight,
                    BackgroundColor = new Windows.UI.Color { A = 255, R = 255, G = 255, B = 255 },
                }).AsTask(timeout.Token).ConfigureAwait(false);
                rendered.Seek(0);
                using Stream encoded = rendered.AsStreamForRead();
                using Image image = Image.FromStream(encoded);
                // Windows renders these dimensions as DIPs. Normalize the returned
                // bitmap to the bounded viewport pixels at every desktop DPI scale.
                Bitmap? preview = new(image, new Size(targetWidth, targetHeight));
                try
                {
                    timeout.Token.ThrowIfCancellationRequested();
                    Bitmap result = preview;
                    preview = null;
                    return result;
                }
                finally { preview?.Dispose(); }
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                AppLog.Debug(nameof(FirstPdfPagePreview), "The interactive renderer will display this page after the initial page-render budget expired.");
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                or ExternalException or OutOfMemoryException)
            {
                AppLog.Debug(ex, nameof(FirstPdfPagePreview), "Deferring this PDF to the interactive renderer.");
                return null;
            }
        }, cancellationToken).ConfigureAwait(false);
    }
}
