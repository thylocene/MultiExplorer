namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class ViewerBusyIndicatorTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task FirstPdfPageDoesNotWaitForTheInteractiveRenderer(bool closeWhileWaiting) => WithViewer("delayed-ready", async (owner, viewer, root) =>
    {
        string path = Path.Combine(root, "document.pdf");
        await File.WriteAllTextAsync(path, FileViewerTests.SamplePdf(), System.Text.Encoding.ASCII);
        Task preparing = viewer.PrepareAsync();
        await Until(() => File.Exists(Path.Combine(root, "startup-entered.txt")));
        Task opening = viewer.ToggleAsync(owner, path);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            while (viewer.PreviewWindow is not { HasImagePreview: true }) await Task.Delay(5, timeout.Token);
            BuiltInFileViewerForm window = viewer.PreviewWindow;
            Assert.False(preparing.IsCompleted);
            Assert.False(opening.IsCompleted);
            Assert.False(window.IsLoading);
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            if (closeWhileWaiting)
            {
                window.Close();
                await opening.WaitAsync(TimeSpan.FromSeconds(3));
                Assert.True(window.IsDisposed);
                Assert.False(preparing.IsCompleted);
            }
        }
        finally { await File.WriteAllTextAsync(Path.Combine(root, "release-startup.txt"), "ready"); }
        await Task.WhenAll(preparing, opening);
        Assert.False(viewer.PreviewWindow?.HasImagePreview ?? false);
    });

    [Fact]
    public Task LateInitialImageCannotReplaceAnInteractivePreview() => PanelInitialLoadingTests.RunOnStaAsync(owner =>
    {
        using var viewer = new BuiltInFileViewerForm(owner);
        viewer.SetFile("document.pdf");
        viewer.Show(owner);
        viewer.ShowRenderedPreview();
        var late = new Bitmap(10, 10);
        viewer.ShowImagePreview(late);
        Assert.False(viewer.HasImagePreview);
        Assert.Throws<ArgumentException>(() => late.GetPixel(0, 0));
        viewer.SetFile("next.pdf");
        var current = new Bitmap(10, 10);
        viewer.ShowImagePreview(current);
        Assert.True(viewer.HasImagePreview);
        viewer.Close();
        Assert.Throws<ArgumentException>(() => current.GetPixel(0, 0));
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task NativeImageDoesNotWaitForBackgroundStartup(bool closeWhileWaiting) => WithViewer("delayed-ready", async (owner, viewer, root) =>
    {
        string path = await WriteImageAsync(root);
        Task preparing = viewer.PrepareAsync();
        await Until(() => File.Exists(Path.Combine(root, "startup-entered.txt")));
        Task opening = viewer.ToggleAsync(owner, path);
        PictureBox? picture = null;
        Bitmap? image = null;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            while (viewer.PreviewWindow is not { HasImagePreview: true }) await Task.Delay(5, timeout.Token);
            Assert.False(preparing.IsCompleted);
            Assert.False(opening.IsCompleted);
            BuiltInFileViewerForm window = viewer.PreviewWindow;
            picture = Assert.IsType<PictureBox>(window.Controls.Find("picImagePreview", true).Single());
            image = Assert.IsType<Bitmap>(picture.Image);
            Assert.Equal(new Size(320, 240), image.Size);
            Assert.False(window.IsLoading);
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            string? captures = Environment.GetEnvironmentVariable("MULTIEXPLORER_VIEWER_CAPTURE");
            if (!closeWhileWaiting && captures is not null)
            {
                // DrawToBitmap paints overlapping siblings in reverse order. Verify the
                // actual desktop pixels while renderer startup is deliberately blocked.
                Rectangle area = Screen.PrimaryScreen!.WorkingArea;
                window.Bounds = new Rectangle(area.Left + 30, area.Top + 30,
                    Math.Min(window.Width, area.Width - 60), Math.Min(window.Height, area.Height - 60));
                window.TopMost = true;
                window.Activate();
                window.Refresh();
                await Task.Delay(100);
                using var screen = new Bitmap(window.ClientSize.Width, window.ClientSize.Height);
                using (Graphics graphics = Graphics.FromImage(screen))
                    graphics.CopyFromScreen(window.PointToScreen(Point.Empty), Point.Empty, screen.Size);
                screen.Save(Path.Combine(captures, "native-image-screen.png"));
                Point center = window.PointToClient(picture.PointToScreen(new Point(picture.Width / 2, picture.Height / 2)));
                Color pixel = screen.GetPixel(center.X, center.Y);
                Assert.InRange(Math.Abs(pixel.R - Color.CornflowerBlue.R), 0, 5);
                Assert.InRange(Math.Abs(pixel.G - Color.CornflowerBlue.G), 0, 5);
                Assert.InRange(Math.Abs(pixel.B - Color.CornflowerBlue.B), 0, 5);
                window.TopMost = false;
                window.Location = new Point(-30000, -30000);
            }
            if (closeWhileWaiting)
            {
                window.Close();
                await opening.WaitAsync(TimeSpan.FromSeconds(2));
                Assert.True(window.IsDisposed);
                Assert.False(preparing.IsCompleted);
            }
        }
        finally { await File.WriteAllTextAsync(Path.Combine(root, "release-startup.txt"), "ready"); }
        await Task.WhenAll(preparing, opening);
        Assert.NotNull(picture);
        Assert.Null(picture.Image);
        Assert.NotNull(image);
        Assert.Throws<ArgumentException>(() => image.GetPixel(0, 0));
    });

    [Fact]
    public Task NativeImageRemainsVisibleWhenTheRendererTimesOut() => WithViewer("hang", async (owner, viewer, root) =>
    {
        string path = await WriteImageAsync(root);
        await viewer.PrepareAsync();
        Task opening = viewer.ToggleAsync(owner, path);
        await Until(() => File.Exists(Path.Combine(root, "entered.txt")));
        BuiltInFileViewerForm window = viewer.PreviewWindow!;
        Assert.True(window.HasImagePreview);
        Assert.False(window.IsLoading);
        await opening.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(viewer.ProcessId);
        Assert.Equal("MultiExplorer.ImagePreview", viewer.CurrentPreview!.Renderer);
        Assert.True(window.HasImagePreview);
        File.Delete(path);
        window.Close();
        await Until(() => viewer.PreviewWindow is null);
    }, requestTimeout: TimeSpan.FromSeconds(2));

    [Fact]
    public Task NativeImageRemainsVisibleUntilTheFullImageFinishesLoading() => WithViewer("busy-status", async (owner, viewer, root) =>
    {
        string path = await WriteImageAsync(root);
        await viewer.ToggleAsync(owner, path);
        await Until(() => File.Exists(Path.Combine(root, "busy-opened.txt")));
        BuiltInFileViewerForm window = viewer.PreviewWindow!;
        Assert.True(window.HasImagePreview);
        Assert.False(window.IsLoading);
        await File.WriteAllTextAsync(Path.Combine(root, "release-busy.txt"), "finish");
        await Until(() => !window.HasImagePreview);
        Assert.Null(Assert.IsType<PictureBox>(window.Controls.Find("picImagePreview", true).Single()).Image);
    });

    [Theory]
    [InlineData(1F)] [InlineData(1.5F)] [InlineData(2F)] [InlineData(2.5F)]
    public Task NativeImageFillsTheViewportAndReleasesItsBitmap(float scale) => PanelInitialLoadingTests.RunOnStaAsync(owner =>
    {
        using var viewer = new BuiltInFileViewerForm(owner);
        viewer.SetFile("photo.jpg");
        viewer.Scale(new SizeF(scale, scale));
        viewer.Show(owner);
        var image = new Bitmap(400, 200);
        using (Graphics graphics = Graphics.FromImage(image)) graphics.Clear(Color.CornflowerBlue);
        viewer.ShowImagePreview(image);
        var picture = Assert.IsType<PictureBox>(viewer.Controls.Find("picImagePreview", true).Single());
        Control preview = viewer.Controls.Find("pnlPreview", true).Single();
        foreach (Size size in new[] { viewer.Size, viewer.MinimumSize })
        {
            viewer.Size = size;
            viewer.PerformLayout();
            Assert.True(picture.Visible);
            Assert.Equal(preview.Bounds, picture.Bounds);
            Assert.True(picture.Parent!.Controls.GetChildIndex(picture) < picture.Parent.Controls.GetChildIndex(preview));
            Assert.Equal(PictureBoxSizeMode.Zoom, picture.SizeMode);
            using var painted = new Bitmap(picture.Width, picture.Height);
            picture.DrawToBitmap(painted, picture.ClientRectangle);
            Assert.Equal(Color.CornflowerBlue.ToArgb(), painted.GetPixel(painted.Width / 2, painted.Height / 2).ToArgb());
            viewer.SetLoading(true);
            Assert.False(viewer.IsLoading);
        }
        viewer.SetFile("next.pdf");
        Assert.False(picture.Visible);
        Assert.Null(picture.Image);
        Assert.Throws<ArgumentException>(() => image.GetPixel(0, 0));
        var replacement = new Bitmap(10, 10);
        viewer.ShowImagePreview(replacement);
        viewer.Dispose();
        Assert.Null(picture.Image);
        Assert.Throws<ArgumentException>(() => replacement.GetPixel(0, 0));
        return Task.CompletedTask;
    });

    private static async Task<string> WriteImageAsync(string root)
    {
        string path = Path.Combine(root, "photo.jpg");
        using var bitmap = new Bitmap(320, 240);
        using (Graphics graphics = Graphics.FromImage(bitmap)) graphics.Clear(Color.CornflowerBlue);
        using var encoded = new MemoryStream();
        bitmap.Save(encoded, System.Drawing.Imaging.ImageFormat.Jpeg);
        await File.WriteAllBytesAsync(path, encoded.ToArray());
        return path;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task NativeTextDoesNotWaitForBackgroundStartup(bool closeWhileWaiting) => WithViewer("delayed-ready", async (owner, viewer, root) =>
    {
        string path = Path.Combine(root, "Directory.Build.props");
        const string content = "<Project />";
        await File.WriteAllTextAsync(path, content);
        Task preparing = viewer.PrepareAsync();
        await Until(() => File.Exists(Path.Combine(root, "startup-entered.txt")));
        Task opening = viewer.ToggleAsync(owner, path);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            while (viewer.PreviewWindow is not { HasTextPreview: true }) await Task.Delay(5, timeout.Token);
            Assert.False(preparing.IsCompleted);
            BuiltInFileViewerForm window = viewer.PreviewWindow;
            Assert.Equal(content, window.Controls.Find("rtbTextPreview", true).Single().Text);
            Assert.False(window.IsLoading);
            if (closeWhileWaiting)
            {
                window.Close();
                await opening.WaitAsync(TimeSpan.FromSeconds(2));
                Assert.True(window.IsDisposed);
                Assert.False(preparing.IsCompleted);
            }
        }
        finally { await File.WriteAllTextAsync(Path.Combine(root, "release-startup.txt"), "ready"); }
        await Task.WhenAll(preparing, opening);
    });

    [Theory]
    [InlineData("hang")]
    [InlineData("hang-open")]
    public Task SmallTextRemainsReadableWhenTheRendererTimesOut(string mode) => WithViewer(mode, async (owner, viewer, root) =>
    {
        string path = Path.Combine(root, "Directory.Build.props");
        const string content = "<Project>\n  <PropertyGroup />\n</Project>";
        await File.WriteAllTextAsync(path, content);
        await viewer.PrepareAsync();
        Task opening = viewer.ToggleAsync(owner, path);
        await Until(() => File.Exists(Path.Combine(root, "entered.txt")));
        BuiltInFileViewerForm window = viewer.PreviewWindow!;
        var text = Assert.IsType<RichTextBox>(window.Controls.Find("rtbTextPreview", true).Single());
        Assert.True(text.Visible);
        Assert.Equal(content, text.Text);
        Assert.True(text.ReadOnly);
        Assert.False(window.IsLoading);
        Assert.False(opening.IsCompleted);
        await opening.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(viewer.ProcessId);
        Assert.Equal("MultiExplorer.TextPreview", viewer.CurrentPreview!.Renderer);
        Assert.True(text.Visible);
        Assert.Equal(content, text.Text);
        Assert.Equal("Esc closes this preview.", window.Controls.Find("lblStatus", true).Single().Text);
        File.Delete(path);
        window.Close();
        await Until(() => viewer.PreviewWindow is null);
    }, requestTimeout: TimeSpan.FromSeconds(2));

    [Fact]
    public Task LoadingRemainsVisibleUntilTheRendererFinishes() => WithViewer("busy-status", async (owner, viewer, root) =>
    {
        await viewer.ToggleAsync(owner, Path.Combine(root, "sample.txt"));
        await Until(() => File.Exists(Path.Combine(root, "busy-opened.txt")));
        Assert.True(viewer.PreviewWindow!.IsLoading);
        await File.WriteAllTextAsync(Path.Combine(root, "release-busy.txt"), "finish");
        await Until(() => !viewer.PreviewWindow!.IsLoading);
    });

    [Fact]
    public Task FailedPreviewStopsTheSpinnerAndRetryWorks() => WithViewer("format-error", async (owner, viewer, root) =>
    {
        string path = Path.Combine(root, "sample.txt");
        await Assert.ThrowsAnyAsync<IOException>(() => viewer.ToggleAsync(owner, path));
        Assert.False(viewer.PreviewWindow!.IsLoading);
        await viewer.ToggleAsync(owner, path);
        Assert.False(viewer.PreviewWindow!.IsLoading);
        Assert.NotNull(viewer.CurrentPreview);
    });

    [Fact]
    public Task ClosingWhileLoadingCancelsAndDisposesTheIndicator() => WithViewer("hang", async (owner, viewer, root) =>
    {
        Task loading = viewer.ToggleAsync(owner, Path.Combine(root, "sample.txt"));
        await Until(() => File.Exists(Path.Combine(root, "entered.txt")));
        BuiltInFileViewerForm window = viewer.PreviewWindow!;
        Assert.True(window.IsLoading);
        window.Close();
        await loading.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(window.IsDisposed);
        Assert.Null(viewer.PreviewWindow);
    });

    [Theory]
    [InlineData(1F)] [InlineData(1.5F)] [InlineData(2F)] [InlineData(2.5F)]
    public Task LoadingRingStaysCentredAbovePreviewAtNormalAndMinimumSize(float scale) => PanelInitialLoadingTests.RunOnStaAsync(owner =>
    {
        using var viewer = new BuiltInFileViewerForm(owner);
        viewer.SetFile("sample.txt");
        viewer.Scale(new SizeF(scale, scale));
        viewer.Show(owner);
        viewer.PerformLayout();
        var spinner = Assert.IsType<BusySpinner>(viewer.Controls.Find("spnLoading", true).Single());
        Control overlay = viewer.Controls.Find("tlpLoading", true).Single();
        Control content = viewer.Controls.Find("tlpLoadingContent", true).Single();
        Control preview = viewer.Controls.Find("pnlPreview", true).Single();
        Size[] sizes = [viewer.Size, viewer.MinimumSize];
        foreach (Size size in sizes)
        {
            viewer.Size = size;
            viewer.PerformLayout();
            Assert.True(spinner.Visible);
            Assert.True(spinner.Width >= 72 * scale - 1);
            Assert.True(spinner.Parent!.ClientRectangle.Contains(spinner.Bounds));
            Assert.Equal(preview.Bounds, overlay.Bounds);
            Assert.True(overlay.Parent!.Controls.GetChildIndex(overlay) < overlay.Parent.Controls.GetChildIndex(preview));
            Point center = content.PointToScreen(new Point(content.Width / 2, content.Height / 2));
            Point expected = preview.PointToScreen(new Point(preview.Width / 2, preview.Height / 2));
            Assert.InRange(Math.Abs(center.X - expected.X), 0, 2);
            Assert.InRange(Math.Abs(center.Y - expected.Y), 0, 2);
            foreach (string name in new[] { "tlpHeader", "tlpNavigation" })
                foreach (RoundedButton button in viewer.Controls.Find(name, true).Single().Controls.OfType<RoundedButton>())
                    Assert.True(button.Width >= TextRenderer.MeasureText(button.Text, button.Font).Width);
        }
        using var image = new Bitmap(viewer.Width, viewer.Height);
        viewer.DrawToBitmap(image, viewer.ClientRectangle);
        nint previewHandle = viewer.PreviewHandle;
        Size viewportSize = viewer.ViewportSize;
        viewer.SetLoading(false, "Ready");
        Assert.False(overlay.Visible);
        Assert.False(spinner.Visible);
        Assert.False(spinner.Active);
        Assert.Equal(previewHandle, viewer.PreviewHandle);
        Assert.Equal(viewportSize, viewer.ViewportSize);
        viewer.SetLoading(true, "Rendering document…");
        Assert.True(overlay.Visible);
        Assert.Equal("Rendering document…", viewer.Controls.Find("lblLoading", true).Single().Text);
        viewer.ShowTextPreview("<Project>café 日本語</Project>");
        var text = Assert.IsType<RichTextBox>(viewer.Controls.Find("rtbTextPreview", true).Single());
        Assert.True(text.Visible);
        Assert.Equal(preview.Bounds, text.Bounds);
        Assert.False(viewer.IsLoading);
        viewer.SetLoading(true);
        Assert.False(viewer.IsLoading);
        Assert.False(overlay.Visible);
        string? captures = Environment.GetEnvironmentVariable("MULTIEXPLORER_VIEWER_CAPTURE");
        if (captures is not null)
        {
            using var textImage = new Bitmap(viewer.Width, viewer.Height);
            viewer.DrawToBitmap(textImage, viewer.ClientRectangle);
            textImage.Save(Path.Combine(captures, $"native-text-{scale:F1}.png"));
        }
        viewer.SetFile("next.pdf");
        Assert.False(text.Visible);
        Assert.Equal(string.Empty, text.Text);
        Assert.True(viewer.IsLoading);
        return Task.CompletedTask;
    });

    private static async Task WithViewer(string mode, Func<Form, BundledFileViewerSession, string, Task> action,
        TimeSpan? requestTimeout = null)
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.ViewerBusy.").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "mode.txt"), mode);
            await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
            {
                await using var viewer = new BundledFileViewerSession(AppContext.BaseDirectory, root, offscreen: true,
                    requestTimeout: requestTimeout);
                await action(owner, viewer, root);
            });
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static async Task Until(Func<bool> ready)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!ready()) await Task.Delay(10, timeout.Token);
    }
}
