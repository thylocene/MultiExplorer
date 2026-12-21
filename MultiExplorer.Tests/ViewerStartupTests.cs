using System.Diagnostics;
using Xunit.Abstractions;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class ViewerStartupTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FirstJpegPreview_IsVisibleBeforeTheFullRendererWithAndWithoutPreparation(bool prepare)
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.FirstJpeg.Tests.").FullName;
        try
        {
            string path = Path.Combine(root, "photo.jfif");
            string? sample = Environment.GetEnvironmentVariable("MULTIEXPLORER_IMAGE_SAMPLE");
            if (string.IsNullOrWhiteSpace(sample))
            {
                using var bitmap = new Bitmap(800, 800);
                using Graphics graphics = Graphics.FromImage(bitmap);
                using var brush = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, 0, 800, 800),
                    Color.CornflowerBlue, Color.OrangeRed, 45f);
                graphics.FillRectangle(brush, 0, 0, 800, 800);
                bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Jpeg);
            }
            else File.Copy(sample, path);
            await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
            {
                await using var viewer = new BundledFileViewerSession(stateDirectory: Path.Combine(root, "state"), offscreen: true);
                if (prepare) await viewer.PrepareAsync();
                var timer = Stopwatch.StartNew();
                Task opening = viewer.ToggleAsync(owner, path);
                using var firstDisplay = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                while (viewer.PreviewWindow is not { HasImagePreview: true })
                    await Task.Delay(5, firstDisplay.Token);
                output.WriteLine($"First JPEG visible (prepare={prepare}): {timer.Elapsed.TotalMilliseconds:F0} ms.");
                Assert.False(viewer.PreviewWindow.IsLoading);
                Assert.False(opening.IsCompleted);
                string? captures = Environment.GetEnvironmentVariable("MULTIEXPLORER_VIEWER_CAPTURE");
                if (captures is not null)
                {
                    var picture = Assert.IsType<PictureBox>(viewer.PreviewWindow.Controls.Find("picImagePreview", true).Single());
                    using var image = new Bitmap(picture.Width, picture.Height);
                    picture.DrawToBitmap(image, picture.ClientRectangle);
                    image.Save(Path.Combine(captures, $"native-first-jpeg-{prepare}.png"));
                }
                await opening;
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                MultiExplorer.ViewerHost.ViewerHostMessage description;
                do
                {
                    description = await viewer.InspectAsync(cancellationToken: timeout.Token);
                    if (description.IsBusy) await Task.Delay(10, timeout.Token);
                } while (description.IsBusy);
                output.WriteLine($"First JPEG fully rendered (prepare={prepare}): {timer.Elapsed.TotalMilliseconds:F0} ms.");
                Assert.Contains("ImageViewer", description.Renderer);
                Assert.False(viewer.PreviewWindow.HasImagePreview);
                if (captures is not null)
                {
                    await viewer.InspectAsync(Path.Combine(captures, $"first-jpeg-{prepare}.png"));
                    foreach (string log in Directory.EnumerateFiles(viewer.StateDirectory, "*.log"))
                        File.Copy(log, Path.Combine(captures, $"first-jpeg-{prepare}-" + Path.GetFileName(log)));
                }
            });
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HealthyRenderer_IsReusedForFirstSubsequentAndReopenedFiles(bool prepare)
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.ViewerReuse.Tests.").FullName;
        try
        {
            string first = Path.Combine(root, "first.txt");
            string second = Path.Combine(root, "second.txt");
            string image = Path.Combine(root, "sample.png");
            await File.WriteAllTextAsync(first, "First preview: café 日本語 😀");
            await File.WriteAllTextAsync(second, "Second preview: different content");
            using (var bitmap = new Bitmap(640, 480))
            {
                using Graphics graphics = Graphics.FromImage(bitmap);
                graphics.Clear(Color.CornflowerBlue);
                bitmap.Save(image, System.Drawing.Imaging.ImageFormat.Png);
            }
            await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
            {
                await using var viewer = new BundledFileViewerSession(stateDirectory: Path.Combine(root, "state"), offscreen: true);
                int? process = null;
                if (prepare)
                {
                    var startup = Stopwatch.StartNew();
                    await viewer.PrepareAsync();
                    process = viewer.ProcessId;
                    output.WriteLine($"Background startup: {startup.Elapsed.TotalMilliseconds:F0} ms.");
                }
                var processes = new List<int?>();
                foreach (string path in new[] { first, second, image, first })
                {
                    var timer = Stopwatch.StartNew();
                    await viewer.ToggleAsync(owner, path);
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    MultiExplorer.ViewerHost.ViewerHostMessage description;
                    do
                    {
                        description = await viewer.InspectAsync(cancellationToken: timeout.Token);
                        if (description.IsBusy) await Task.Delay(10, timeout.Token);
                    } while (description.IsBusy);
                    output.WriteLine($"{Path.GetFileName(path)} rendered: {timer.Elapsed.TotalMilliseconds:F0} ms; process: {viewer.ProcessId}.");
                    Assert.Contains(path == image ? "ImageViewer" : "TextViewer", description.Renderer);
                    if (path != image) Assert.Equal(await File.ReadAllTextAsync(path), description.DocumentText);
                    Assert.False(viewer.PreviewWindow!.HasTextPreview);
                    process ??= viewer.ProcessId;
                    processes.Add(viewer.ProcessId);
                }
                viewer.PreviewWindow!.Close();
                using var closing = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                while (viewer.PreviewWindow is not null) await Task.Delay(10, closing.Token);
                var reopen = Stopwatch.StartNew();
                await viewer.ToggleAsync(owner, second);
                output.WriteLine($"Reopened preview: {reopen.Elapsed.TotalMilliseconds:F0} ms; process: {viewer.ProcessId}.");
                processes.Add(viewer.ProcessId);
                Assert.NotNull(process);
                Assert.All(processes, actual => Assert.Equal(process, actual));
            });
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task FirstBuildFilePreview_IsReadableBeforeTheRendererStartsAndGainsSyntaxHighlighting()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.ViewerStartup.Tests.").FullName;
        try
        {
            string path = Path.Combine(root, "Directory.Build.props");
            const string content = "<Project>\n  <!-- café 日本語 😀 -->\n  <PropertyGroup><Version>1.0.0</Version></PropertyGroup>\n</Project>";
            await File.WriteAllTextAsync(path, content);
            await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
            {
                await using var viewer = new BundledFileViewerSession(stateDirectory: Path.Combine(root, "state"), offscreen: true);
                var timer = Stopwatch.StartNew();
                Task opening = viewer.ToggleAsync(owner, path);
                using var firstDisplay = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                while (viewer.PreviewWindow is not { HasTextPreview: true })
                    await Task.Delay(5, firstDisplay.Token);
                output.WriteLine($"Readable first preview: {timer.Elapsed.TotalMilliseconds:F0} ms; renderer process: {viewer.ProcessId?.ToString() ?? "not started"}.");
                BuiltInFileViewerForm window = viewer.PreviewWindow;
                Assert.Equal(content, window.Controls.Find("rtbTextPreview", true).Single().Text);
                Assert.False(window.IsLoading);
                await opening;
                Assert.Contains("TextViewer", viewer.CurrentPreview!.Renderer);
                using var rendering = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                MultiExplorer.ViewerHost.ViewerHostMessage description;
                do
                {
                    description = await viewer.InspectAsync(cancellationToken: rendering.Token);
                    if (description.IsBusy) await Task.Delay(20, rendering.Token);
                } while (description.IsBusy);
                output.WriteLine($"Full syntax preview: {timer.Elapsed.TotalMilliseconds:F0} ms.");
                Assert.Equal(content, description.DocumentText);
                Assert.False(window.HasTextPreview);
                string? captures = Environment.GetEnvironmentVariable("MULTIEXPLORER_VIEWER_CAPTURE");
                if (captures is not null) await viewer.InspectAsync(Path.Combine(captures, "build-props-preview.png"));
                Assert.Equal(content, await File.ReadAllTextAsync(path));
            });
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
