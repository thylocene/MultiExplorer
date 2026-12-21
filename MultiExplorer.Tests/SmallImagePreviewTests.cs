using System.Drawing.Imaging;

namespace MultiExplorer.Tests;

public sealed class SmallImagePreviewTests
{
    [Theory]
    [InlineData(".jpg")]
    [InlineData(".jpeg")]
    [InlineData(".jfif")]
    [InlineData(".png")]
    [InlineData(".bmp")]
    public async Task CommonImages_DecodeWithoutHoldingOrChangingTheSource(string extension)
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.SmallImage.Tests.").FullName;
        try
        {
            string path = Path.Combine(root, "image" + extension);
            ImageFormat format = extension switch { ".png" => ImageFormat.Png, ".bmp" => ImageFormat.Bmp, _ => ImageFormat.Jpeg };
            byte[] bytes = EncodeImage(format);
            await File.WriteAllBytesAsync(path, bytes);
            using Bitmap? image = await SmallImagePreview.TryReadAsync(path);
            Assert.NotNull(image);
            Assert.Equal(new Size(80, 40), image.Size);
            AssertColor(Color.Red, image.GetPixel(20, 10));
            AssertColor(Color.Blue, image.GetPixel(20, 30));
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
            File.Delete(path);
            AssertColor(Color.Red, image.GetPixel(20, 10));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData(1, false, "Red")]
    [InlineData(2, false, "Lime")]
    [InlineData(3, false, "Yellow")]
    [InlineData(4, false, "Blue")]
    [InlineData(5, true, "Red")]
    [InlineData(6, true, "Blue")]
    [InlineData(7, true, "Yellow")]
    [InlineData(8, true, "Lime")]
    public async Task JpegCameraOrientation_IsAppliedBeforeTheFirstDisplay(int orientation, bool swapDimensions, string topLeftColor)
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.ImageOrientation.Tests.").FullName;
        try
        {
            byte[] jpeg = EncodeImage(ImageFormat.Jpeg);
            byte[] exif = [0xff, 0xe1, 0, 34, 69, 120, 105, 102, 0, 0,
                73, 73, 42, 0, 8, 0, 0, 0, 1, 0,
                0x12, 1, 3, 0, 1, 0, 0, 0, (byte)orientation, 0, 0, 0, 0, 0, 0, 0];
            byte[] bytes = [.. jpeg.AsSpan(0, 2), .. exif, .. jpeg.AsSpan(2)];
            string path = Path.Combine(root, "camera.jpg");
            await File.WriteAllBytesAsync(path, bytes);
            using Bitmap? image = await SmallImagePreview.TryReadAsync(path);
            Assert.NotNull(image);
            Assert.Equal(swapDimensions ? new Size(40, 80) : new Size(80, 40), image.Size);
            AssertColor(Color.FromName(topLeftColor), image.GetPixel(image.Width / 4, image.Height / 4));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task TransparentPng_PreservesTransparentPixels()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.ImageAlpha.Tests.").FullName;
        try
        {
            string path = Path.Combine(root, "transparent.png");
            using (var bitmap = new Bitmap(10, 10))
            {
                bitmap.SetPixel(5, 5, Color.CornflowerBlue);
                bitmap.Save(path, ImageFormat.Png);
            }
            using Bitmap? image = await SmallImagePreview.TryReadAsync(path);
            Assert.NotNull(image);
            Assert.Equal(0, image.GetPixel(0, 0).A);
            Assert.Equal(Color.CornflowerBlue.ToArgb(), image.GetPixel(5, 5).ToArgb());
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task InvalidUnsupportedAndOversizedImages_AreDeferredToTheRenderer()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.ImageLimits.Tests.").FullName;
        try
        {
            string invalid = Path.Combine(root, "invalid.jpg");
            await File.WriteAllTextAsync(invalid, "This is not an image.");
            Assert.Null(await SmallImagePreview.TryReadAsync(invalid));
            Assert.Null(await SmallImagePreview.TryReadAsync(Path.Combine(root, "missing.jpg")));
            Assert.Null(await SmallImagePreview.TryReadAsync(Path.Combine(root, "animated.gif")));
            string oversized = Path.Combine(root, "large.jpg");
            await using (var stream = new FileStream(oversized, FileMode.CreateNew, FileAccess.Write))
                stream.SetLength(SmallImagePreview.MaximumBytes + 1);
            Assert.Null(await SmallImagePreview.TryReadAsync(oversized));
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SmallImagePreview.TryReadAsync(invalid, cancellation.Token));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static byte[] EncodeImage(ImageFormat format)
    {
        using var bitmap = new Bitmap(80, 40);
        using (Graphics graphics = Graphics.FromImage(bitmap))
        {
            graphics.FillRectangle(Brushes.Red, 0, 0, 40, 20);
            graphics.FillRectangle(Brushes.Lime, 40, 0, 40, 20);
            graphics.FillRectangle(Brushes.Blue, 0, 20, 40, 20);
            graphics.FillRectangle(Brushes.Yellow, 40, 20, 40, 20);
        }
        using var stream = new MemoryStream();
        bitmap.Save(stream, format);
        return stream.ToArray();
    }

    private static void AssertColor(Color expected, Color actual)
    {
        Assert.InRange(Math.Abs(actual.R - expected.R), 0, 8);
        Assert.InRange(Math.Abs(actual.G - expected.G), 0, 8);
        Assert.InRange(Math.Abs(actual.B - expected.B), 0, 8);
    }
}
