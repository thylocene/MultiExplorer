using System.Reflection;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class DifferenceOverviewTests
{
    [Fact]
    public void TextOverview_DistinguishesLeftOnlyAndRightOnlyChanges()
    {
        var diff = new TextDiffResult([new(0, 1, 0, 0), new(2, 0, 1, 1)],
            [new(0, null, 0), new(1, 0, -1), new(null, 1, 1), new(2, 2, -1)]);
        DifferenceOverviewData overview = DifferenceOverviewData.FromText(diff);

        Assert.Equal(4, overview.RowCount);
        Assert.Equal(0, overview.Buckets[0].LeftFirst);
        Assert.Equal(-1, overview.Buckets[0].RightFirst);
        Assert.Equal(-1, overview.Buckets[2].LeftFirst);
        Assert.Equal(2, overview.Buckets[2].RightFirst);
        Assert.Equal(0, overview.FindNavigationRow(1, left: true, tolerance: 1));
        Assert.Equal(2, overview.FindNavigationRow(1, left: false, tolerance: 1));
    }

    [Fact]
    public void BinaryOverview_IncludesLongRegionsAndChangesBeyondTheFirstPage()
    {
        byte[] left = new byte[16000 * 16], right = new byte[20000 * 16];
        right.AsSpan(1000 * 16, 13000 * 16).Fill(255);
        BinaryComparisonResult comparison = FileComparisonService.CompareBytes(left, right);
        DifferenceOverviewData overview = comparison.Overview;

        Assert.Equal(20000, overview.RowCount);
        Assert.InRange(overview.Buckets.Count, 1, DifferenceOverviewBuilder.MaximumBuckets);
        Assert.Equal(1000, overview.Buckets.Where(bucket => bucket.LeftFirst >= 0).Min(bucket => bucket.LeftFirst));
        Assert.Equal(13999, overview.Buckets.Max(bucket => bucket.LeftLast));
        Assert.Equal(19999, overview.Buckets.Max(bucket => bucket.RightLast));
        Assert.Contains(overview.Buckets, bucket => bucket.LeftFirst >= 8000 && bucket.LeftLast < 14000);
        Assert.Contains(overview.Buckets, bucket => bucket.LeftFirst == -1 && bucket.RightFirst >= 16000);
    }

    [Fact]
    public void Overview_IsBoundedAndKeepsIdenticalAndEmptyFilesNavigable()
    {
        byte[] left = new byte[200000 * 16], right = new byte[left.Length];
        right.AsSpan().Fill(255);
        DifferenceOverviewData overview = FileComparisonService.CompareBytes(left, right).Overview;
        Assert.InRange(overview.Buckets.Count, 1, DifferenceOverviewBuilder.MaximumBuckets);
        Assert.Equal(199999, overview.Buckets[^1].LeftLast);
        Assert.Equal(199999, overview.Buckets[^1].RightLast);

        overview = FileComparisonService.CompareBytes(left, left).Overview;
        Assert.Equal(200000, overview.RowCount);
        Assert.Empty(overview.Buckets);
        Assert.Equal(199999, overview.FindNavigationRow(int.MaxValue, left: true, tolerance: 5));
        Assert.Equal(-1, DifferenceOverviewData.Empty.FindNavigationRow(0, left: false, tolerance: 0));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            DifferenceOverviewData.FromText(new([], []), cancellation.Token));
    }

    [Theory]
    [InlineData(false, 1F)]
    [InlineData(false, 1.5F)]
    [InlineData(false, 2F)]
    [InlineData(false, 2.5F)]
    [InlineData(true, 1F)]
    [InlineData(true, 1.5F)]
    [InlineData(true, 2F)]
    [InlineData(true, 2.5F)]
    public async Task Viewer_OverviewNavigatesTextAndWholeBinaryFilesAtSupportedScales(bool dark, float scale)
    {
        using var files = new Fixture();
        string[] leftLines = Enumerable.Range(0, 5000).Select(index => $"line {index}: source code").ToArray();
        string[] rightLines = (string[])leftLines.Clone();
        foreach (int row in new[] { 0, 2500, 4999 }) rightLines[row] = $"line {row}: changed code";
        await File.WriteAllLinesAsync(files.Left, leftLines);
        await File.WriteAllLinesAsync(files.Right, rightLines);
        byte[] leftBytes = new byte[9000 * 16], rightBytes = new byte[leftBytes.Length];
        rightBytes[8000 * 16] = rightBytes[^1] = 1;
        string leftBinary = Path.Combine(files.Root, "left.bin"), rightBinary = Path.Combine(files.Root, "right.bin");
        await File.WriteAllBytesAsync(leftBinary, leftBytes);
        await File.WriteAllBytesAsync(rightBinary, rightBytes);

        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                Application.EnableVisualStyles();
                ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                using var dialog = new TextCompareDialog([new("large.cs", files.Left, files.Right),
                    new("large.bin", leftBinary, rightBinary)], 0, new TextMergeFileService(Path.Combine(files.Root, "backups")));
                dialog.Show(owner);
                var overview = Find<DifferenceOverviewControl>(dialog, "pnlDifferenceOverview");
                var left = Find<DataGridView>(dialog, "dgvLeft");
                var right = Find<DataGridView>(dialog, "dgvRight");
                await UntilAsync(() => overview.Enabled && overview.Data.RowCount == 5000);
                using var font = new Font(dialog.Font.FontFamily, dialog.Font.Size * scale);
                dialog.Font = font;
                dialog.Scale(new SizeF(scale, scale));
                dialog.PerformLayout();
                AssertOverviewInside(dialog, overview);

                Invoke(overview, "OnKeyDown", new KeyEventArgs(Keys.End));
                Assert.Equal(4999, left.CurrentCell!.RowIndex);
                Assert.Equal(left.CurrentCell.RowIndex, right.CurrentCell!.RowIndex);
                Assert.Equal(left.FirstDisplayedScrollingRowIndex, overview.FirstVisibleRow);
                Assert.True(overview.VisibleRows > 0);
                int inset = Math.Max(1, (int)Math.Round(2F * overview.DeviceDpi / 96F));
                int y = inset + (overview.ClientSize.Height - inset * 2) / 2;
                Invoke(overview, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, overview.Width / 4, y, 0));
                Invoke(overview, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, overview.Width / 4, y, 0));
                Assert.Equal(2500, left.CurrentCell.RowIndex);
                left.FirstDisplayedScrollingRowIndex = 3000;
                Assert.Equal(left.FirstDisplayedScrollingRowIndex, overview.FirstVisibleRow);
                Assert.Equal(left.FirstDisplayedScrollingRowIndex, right.FirstDisplayedScrollingRowIndex);
                Capture(dialog, $"overview-text-{(dark ? "dark" : "light")}-{scale * 100:0}.png");

                Find<RoundedButton>(dialog, "btnNextFile").PerformClick();
                await UntilAsync(() => overview.Enabled && dialog.IsBinaryComparison && overview.Data.RowCount == 9000);
                Assert.Equal(8999, overview.Data.Buckets.Max(bucket => bucket.RightLast));
                Invoke(overview, "OnKeyDown", new KeyEventArgs(Keys.Home));
                Assert.Equal("00000000", left[0, 0].Value);
                Invoke(overview, "OnKeyDown", new KeyEventArgs(Keys.End));
                Assert.Equal($"{8999 * 16:X8}", left[0, left.CurrentCell!.RowIndex].Value);
                Assert.True(overview.FirstVisibleRow >= 8192);
                Assert.Equal(left.CurrentCell.RowIndex, right.CurrentCell!.RowIndex);
                AssertOverviewInside(dialog, overview);
                Capture(dialog, $"overview-binary-{(dark ? "dark" : "light")}-{scale * 100:0}.png");
                Find<RoundedButton>(dialog, "btnPreviousFile").PerformClick();
                await UntilAsync(() => overview.Enabled && !dialog.IsBinaryComparison && overview.Data.RowCount == 5000);
                Assert.False(dialog.IsDirty);
                dialog.Close();
            }
            finally { ThemeManager.SetCurrent(previous); }
        });
        Assert.Equal(leftLines, await File.ReadAllLinesAsync(files.Left));
        Assert.Equal(rightLines, await File.ReadAllLinesAsync(files.Right));
        Assert.Equal(leftBytes, await File.ReadAllBytesAsync(leftBinary));
        Assert.Equal(rightBytes, await File.ReadAllBytesAsync(rightBinary));
    }

    [Fact]
    public async Task Viewer_OverviewTracksMergeUndoAndRedoWithoutSavingFiles()
    {
        using var files = new Fixture();
        await File.WriteAllTextAsync(files.Left, "new\n");
        await File.WriteAllTextAsync(files.Right, "old\n");
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            using var dialog = new TextCompareDialog([new("sample.cs", files.Left, files.Right)], 0,
                new TextMergeFileService(Path.Combine(files.Root, "backups")));
            dialog.Show(owner);
            var overview = Find<DifferenceOverviewControl>(dialog, "pnlDifferenceOverview");
            await UntilAsync(() => overview.Enabled && overview.Data.Buckets.Count > 0);
            Find<RoundedButton>(dialog, "btnUseChange").PerformClick();
            await UntilAsync(() => Find<RoundedButton>(dialog, "btnUndo").Enabled && overview.Data.Buckets.Count == 0);
            Find<RoundedButton>(dialog, "btnUndo").PerformClick();
            await UntilAsync(() => overview.Data.Buckets.Count > 0 && Find<RoundedButton>(dialog, "btnRedo").Enabled);
            Find<RoundedButton>(dialog, "btnRedo").PerformClick();
            await UntilAsync(() => overview.Data.Buckets.Count == 0 && Find<RoundedButton>(dialog, "btnUndo").Enabled);
            Find<RoundedButton>(dialog, "btnUndo").PerformClick();
            await UntilAsync(() => !dialog.IsDirty && overview.Data.Buckets.Count > 0);
            dialog.Close();
        });
        Assert.Equal("new\n", await File.ReadAllTextAsync(files.Left));
        Assert.Equal("old\n", await File.ReadAllTextAsync(files.Right));
    }

    private static void AssertOverviewInside(Form dialog, Control overview)
    {
        Assert.True(overview.Visible);
        Assert.True(overview.Width >= 12);
        Rectangle bounds = dialog.RectangleToClient(overview.RectangleToScreen(overview.ClientRectangle));
        Assert.True(dialog.ClientRectangle.Contains(bounds), $"Overview clipped: {bounds}.");
    }

    private static void Capture(Form dialog, string name)
    {
        string? root = Environment.GetEnvironmentVariable("MULTIEXPLORER_OVERVIEW_CAPTURE_DIR");
        if (string.IsNullOrWhiteSpace(root)) return;
        Directory.CreateDirectory(root);
        using var bitmap = new Bitmap(dialog.Width, dialog.Height);
        dialog.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
        bitmap.Save(Path.Combine(root, name));
    }

    private static T Find<T>(Control parent, string name) where T : Control => (T)parent.Controls.Find(name, true).Single();
    private static void Invoke(object control, string method, object argument) =>
        control.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(control, [argument]);
    private static async Task UntilAsync(Func<bool> ready)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!ready()) await Task.Delay(15, timeout.Token);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("MultiExplorer.Overview.Tests.");
        internal string Root => _directory.FullName;
        internal string Left => Path.Combine(Root, "left.cs");
        internal string Right => Path.Combine(Root, "right.cs");
        public void Dispose() => _directory.Delete(recursive: true);
    }
}
