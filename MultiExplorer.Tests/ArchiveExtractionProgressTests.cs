namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class ArchiveExtractionProgressTests
{
    [Theory]
    [InlineData(1f, false)]
    [InlineData(1.5f, false)]
    [InlineData(2f, false)]
    [InlineData(2.5f, false)]
    [InlineData(1f, true)]
    [InlineData(1.5f, true)]
    [InlineData(2f, true)]
    [InlineData(2.5f, true)]
    public async Task VisibleProgress_ShowsTheCurrentFileAndFitsSupportedScales(float scale, bool compressing)
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            using var dialog = new ArchiveExtractionProgressForm(@"C:\archives\source.zip", @"C:\destination", static () => { }, compressing);
            dialog.Show(owner);
            dialog.Scale(new SizeF(scale, scale));
            dialog.PerformLayout();
            Assert.True(owner.Enabled);
            Assert.Contains("source.zip", dialog.Controls.Find("lblSource", true).Single().Text);
            Assert.Contains(@"C:\destination", dialog.Controls.Find("lblDestination", true).Single().Text);
            if (compressing)
                ((IProgress<ArchiveCreationProgress>)dialog).Report(new("Compressing files…", CurrentItem: "large-file.bin"));
            else
                dialog.Report(new("large-file.bin", 0, 10, IsFileInProgress: true));
            await UntilAsync(() => dialog.Controls.Find("lblCurrent", true).Single().Text.Contains("large-file.bin"));
            var progress = (ProgressBar)dialog.Controls.Find("prgExtraction", true).Single();
            Assert.Equal(ProgressBarStyle.Marquee, progress.Style);
            if (compressing)
                ((IProgress<ArchiveCreationProgress>)dialog).Report(new("Compressing files…", 100, "last.txt"));
            else
                dialog.Report(new("last.txt", 10, 10));
            await UntilAsync(() => progress.Value == progress.Maximum);
            Assert.Contains(compressing ? "100%" : "10 of 10", dialog.Controls.Find("lblCounts", true).Single().Text);
            foreach (string name in new[] { "lblSource", "lblDestination", "lblCurrent", "prgExtraction", "lblCounts", "lblElapsed", "btnCancel" })
            {
                Control child = dialog.Controls.Find(name, true).Single();
                Rectangle bounds = dialog.RectangleToClient(child.RectangleToScreen(child.ClientRectangle));
                Assert.True(dialog.ClientRectangle.Contains(bounds), $"{name}: {bounds}, client={dialog.ClientRectangle}.");
            }
            var cancel = (RoundedButton)dialog.Controls.Find("btnCancel", true).Single();
            Assert.True(cancel.Width >= TextRenderer.MeasureText(cancel.Text, cancel.Font).Width);
            dialog.Complete(compressing ? "Created source.zip" : "Extracted 10 files.", closeImmediately: true);
        });
    }

    [Fact]
    public async Task CancelStopsTheOperation_AndCompletionClosesTheProgressWindow()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(owner =>
        {
            using var cancelled = new CancellationTokenSource();
            using var dialog = new ArchiveExtractionProgressForm(@"C:\source.zip", @"C:\target", cancelled.Cancel);
            dialog.Show(owner);
            var button = (RoundedButton)dialog.Controls.Find("btnCancel", true).Single();
            button.PerformClick();
            Assert.True(cancelled.IsCancellationRequested);
            Assert.False(button.Enabled);
            Assert.Contains("Cancelling", dialog.Controls.Find("lblCurrent", true).Single().Text);
            Assert.True(dialog.Visible);
            dialog.Complete("Extraction cancelled.", closeImmediately: true);
            Assert.False(dialog.Visible);
            return Task.CompletedTask;
        });
    }

    private static async Task UntilAsync(Func<bool> predicate)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!predicate()) await Task.Delay(20, timeout.Token);
    }
}
