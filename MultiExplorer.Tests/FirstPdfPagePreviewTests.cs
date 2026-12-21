using System.Text;

namespace MultiExplorer.Tests;

public sealed class FirstPdfPagePreviewTests
{
    [Fact]
    public async Task BackgroundPreparation_UsesNoUserDocumentAndCanBeRepeated()
    {
        Assert.True(await FirstPdfPagePreview.PrepareAsync());
        Assert.True(await FirstPdfPagePreview.PrepareAsync());
    }

    [Theory]
    [InlineData(800, 600)]
    [InlineData(3200, 2400)]
    public async Task FirstPage_ContainsRenderedTextAndReleasesTheOriginalFile(int width, int height)
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.FirstPdfPage.Tests.").FullName;
        try
        {
            string path = Path.Combine(root, "document.pdf");
            byte[] original = Encoding.ASCII.GetBytes(FileViewerTests.SamplePdf());
            await File.WriteAllBytesAsync(path, original);
            using Bitmap? image = await FirstPdfPagePreview.TryReadAsync(path, new Size(width, height));
            Assert.NotNull(image);
            Assert.InRange(image.Width, 1, Math.Min(width, 1600));
            Assert.InRange(image.Height, 1, Math.Min(height, 1600));
            int darkPixels = 0;
            for (int y = 0; y < image.Height; y += 3)
                for (int x = 0; x < image.Width; x += 3)
                {
                    Color pixel = image.GetPixel(x, y);
                    if (pixel.R < 150 && pixel.G < 150 && pixel.B < 150) darkPixels++;
                }
            Assert.True(darkPixels > 20, "The initial PDF page must contain its document text, not an empty canvas.");
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            Assert.Equal(original, await File.ReadAllBytesAsync(path));
            File.Delete(path);
            Assert.True(image.Width > 0);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task InvalidUnsupportedOversizedAndCancelledDocuments_DoNotBlockTheInteractiveRenderer()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.FirstPdfPageLimits.Tests.").FullName;
        try
        {
            string path = Path.Combine(root, "invalid.pdf");
            await File.WriteAllTextAsync(path, "Not a PDF");
            Assert.Null(await FirstPdfPagePreview.TryReadAsync(path, new Size(800, 600)));
            Assert.Null(await FirstPdfPagePreview.TryReadAsync(Path.Combine(root, "missing.pdf"), new Size(800, 600)));
            Assert.Null(await FirstPdfPagePreview.TryReadAsync(Path.Combine(root, "document.docx"), new Size(800, 600)));
            await using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write))
                stream.SetLength(FirstPdfPagePreview.MaximumBytes + 1);
            Assert.Null(await FirstPdfPagePreview.TryReadAsync(path, new Size(800, 600)));
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => FirstPdfPagePreview.TryReadAsync(path,
                new Size(800, 600), cancellation.Token));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
