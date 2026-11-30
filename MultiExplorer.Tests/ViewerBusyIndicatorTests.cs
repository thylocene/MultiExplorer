namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class ViewerBusyIndicatorTests
{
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
        return Task.CompletedTask;
    });

    private static async Task WithViewer(string mode, Func<Form, BundledFileViewerSession, string, Task> action)
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.ViewerBusy.").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "mode.txt"), mode);
            await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
            {
                await using var viewer = new BundledFileViewerSession(AppContext.BaseDirectory, root, offscreen: true);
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
