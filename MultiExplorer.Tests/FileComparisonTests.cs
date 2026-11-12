using System.Text;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class FileComparisonTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(16, 17)]
    [InlineData(33, 33)]
    public void BinaryComparison_CountsDifferencesIncludingMissingZeroBytes(int leftLength, int rightLength)
    {
        byte[] left = new byte[leftLength], right = new byte[rightLength];
        if (right.Length > 16) right[16] = 255;
        BinaryComparisonResult result = FileComparisonService.CompareBytes(left, right);
        long expected = Enumerable.Range(0, Math.Max(leftLength, rightLength))
            .LongCount(index => index >= leftLength || index >= rightLength || left[index] != right[index]);
        Assert.Equal(expected, result.DifferentBytes);
        Assert.Equal((Math.Max(leftLength, rightLength) + 15) / 16, result.RowCount);
        Assert.Equal(expected == 0, result.ChangeRows.Length == 0);
    }

    [Fact]
    public void BinaryComparison_FormatsHexAsciiAndWrapsChangeNavigation()
    {
        byte[] left = new byte[80], right = new byte[80];
        left[0] = right[0] = 65;
        right[1] = 255;
        right[65] = 42;
        BinaryComparisonResult result = FileComparisonService.CompareBytes(left, right);
        Assert.Equal(new[] { 0, 4 }, result.ChangeRows);
        Assert.Equal(2, result.DifferentBytes);
        Assert.Equal(2, result.DifferenceMask(0));
        Assert.StartsWith("41 FF 00", result.FormatRow(0, left: false));
        Assert.Contains("|A...............|", result.FormatRow(0, left: false));
        Assert.Equal(0, result.FindChange(-1, 1));
        Assert.Equal(4, result.FindChange(0, 1));
        Assert.Equal(0, result.FindChange(4, 1));
        Assert.Equal(4, result.FindChange(0, -1));
        Assert.Equal(0, result.FindChange(4, -1));
    }

    [Fact]
    public async Task Loader_SelectsTextHexAndMixedModesWithoutRejectingBinary()
    {
        using var files = new TestFiles();
        string leftText = Path.Combine(files.Root, "left.cs"), rightText = Path.Combine(files.Root, "right.cs");
        await File.WriteAllTextAsync(leftText, "class Example {}\n", new UTF8Encoding(false));
        await File.WriteAllTextAsync(rightText, "class Changed {}\n", new UTF8Encoding(false));
        FileComparisonContent text = await FileComparisonService.LoadAsync(leftText, rightText);
        Assert.NotNull(text.LeftText);
        Assert.NotNull(text.RightText);
        Assert.Null(text.Binary);
        await File.WriteAllBytesAsync(files.Left, [0x4D, 0x5A, 0, 255]);
        await File.WriteAllBytesAsync(files.Right, [0x4D, 0x5A, 0, 254]);
        FileComparisonContent binary = await FileComparisonService.LoadAsync(files.Left, files.Right);
        Assert.Null(binary.LeftText);
        Assert.Equal(1, binary.Binary!.DifferentBytes);
        FileComparisonContent mixed = await FileComparisonService.LoadAsync(leftText, files.Right);
        Assert.NotNull(mixed.Binary);
        Assert.Null(mixed.LeftText);
        await File.WriteAllTextAsync(files.Left, "printable", new UTF8Encoding(false));
        await File.WriteAllTextAsync(files.Right, "printable", new UTF8Encoding(false));
        Assert.Equal(0, (await FileComparisonService.LoadAsync(files.Left, files.Right)).Binary!.DifferentBytes);
        // Unknown extensions still use binary comparison when decoding fails.
        await File.WriteAllBytesAsync(leftText, [0xFF, 0x00, 0x7F]);
        Assert.NotNull((await FileComparisonService.LoadAsync(leftText, rightText)).Binary);
    }

    [Fact]
    public async Task Loader_SupportsFilesAboveTextLimitAndRejectsOversizeBeforeAllocating()
    {
        using var files = new TestFiles();
        byte[] bytes = new byte[TextMergeFileService.MaximumBytes + 17];
        await File.WriteAllBytesAsync(files.Left, bytes);
        bytes[^1] = 1;
        await File.WriteAllBytesAsync(files.Right, bytes);
        FileComparisonContent content = await FileComparisonService.LoadAsync(files.Left, files.Right);
        Assert.Equal(1, content.Binary!.DifferentBytes);
        using (var stream = new FileStream(files.Left, FileMode.Create, FileAccess.Write))
            stream.SetLength((long)FileComparisonService.MaximumBytes + 1);
        await Assert.ThrowsAsync<IOException>(() => FileComparisonService.LoadAsync(files.Left, files.Right));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => FileComparisonService.LoadAsync(files.Left, files.Right, cancellation.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => FileComparisonService.CompareBytes([], [], cancellation.Token));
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
    public async Task BinaryViewer_PagesAndNavigatesChangesWithoutWritingEitherFile(bool dark, float scale)
    {
        using var files = new TestFiles();
        byte[] left = new byte[65536 + 32], right = new byte[left.Length];
        right[1] = 255;
        right[65537] = 42;
        await File.WriteAllBytesAsync(files.Left, left);
        await File.WriteAllBytesAsync(files.Right, right);
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            ApplicationTheme previous = ThemeManager.Current;
            try
            {
                Application.EnableVisualStyles();
                ThemeManager.SetCurrent(dark ? ApplicationTheme.Dark : ApplicationTheme.Light);
                using var dialog = new TextCompareDialog([new("sample.bin", files.Left, files.Right)], 0,
                    new TextMergeFileService(Path.Combine(files.Root, "backups")));
                dialog.Show(owner);
                await WaitUntilAsync(() => Find<RoundedButton>(dialog, "btnNextChange").Enabled);
                Assert.True(dialog.IsBinaryComparison);
                Assert.False(Find<RoundedButton>(dialog, "btnSave").Visible);
                Assert.False(Find<RoundedButton>(dialog, "btnUseChange").Enabled);
                var grid = Find<DataGridView>(dialog, "dgvLeft");
                Assert.Equal(4096, grid.RowCount);
                Assert.Equal("00000000", grid[0, 0].Value);
                Find<RoundedButton>(dialog, "btnNextChange").PerformClick();
                Assert.Equal(2, grid.RowCount);
                Assert.Equal("00010000", grid[0, 0].Value);
                Assert.Equal(Find<DataGridView>(dialog, "dgvRight").CurrentCell!.RowIndex, grid.CurrentCell!.RowIndex);
                Assert.True(Find<RoundedButton>(dialog, "btnPreviousPage").Enabled);
                Find<RoundedButton>(dialog, "btnPreviousPage").PerformClick();
                Assert.Equal("00000000", grid[0, 0].Value);
                Find<RoundedButton>(dialog, "btnNextPage").PerformClick();
                Assert.Equal("00010000", grid[0, 0].Value);
                Assert.Contains("2 differing byte positions", Find<Label>(dialog, "lblStatus").Text);
                using var font = new Font(dialog.Font.FontFamily, dialog.Font.Size * scale);
                dialog.Font = font;
                dialog.Scale(new SizeF(scale, scale));
                dialog.PerformLayout();
                foreach (RoundedButton button in Descendants(dialog).OfType<RoundedButton>().Where(button => button.Visible))
                {
                    Rectangle bounds = dialog.RectangleToClient(button.RectangleToScreen(button.ClientRectangle));
                    Assert.True(dialog.ClientRectangle.Contains(bounds), $"{button.Name} clipped at {scale * 100}%.");
                    Assert.True(button.Width >= TextRenderer.MeasureText(button.Text, button.Font).Width);
                }
                string? captures = Environment.GetEnvironmentVariable("MULTIEXPLORER_BINARY_CAPTURE_DIR");
                if (!string.IsNullOrEmpty(captures))
                {
                    Directory.CreateDirectory(captures);
                    using var image = new Bitmap(dialog.Width, dialog.Height);
                    dialog.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                    image.Save(Path.Combine(captures, $"binary-{(dark ? "dark" : "light")}-{scale * 100:0}.png"));
                }
                Assert.Empty(dialog.SavedRelativePaths);
                Assert.False(dialog.IsDirty);
                dialog.Close();
            }
            finally { ThemeManager.SetCurrent(previous); }
        });
        Assert.Equal(left, await File.ReadAllBytesAsync(files.Left));
        Assert.Equal(right, await File.ReadAllBytesAsync(files.Right));
        Assert.False(Directory.Exists(Path.Combine(files.Root, "backups")));
    }

    [Fact]
    public async Task Viewer_NavigatesBetweenBinaryAndTextAndHandlesIdenticalBinary()
    {
        using var files = new TestFiles();
        await File.WriteAllBytesAsync(files.Left, [0, 255, 1]);
        await File.WriteAllBytesAsync(files.Right, [0, 255, 1]);
        string leftText = Path.Combine(files.Root, "a.cs"), rightText = Path.Combine(files.Root, "b.cs");
        await File.WriteAllTextAsync(leftText, "source\n");
        await File.WriteAllTextAsync(rightText, "target\n");
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            using var dialog = new TextCompareDialog([new("sample.bin", files.Left, files.Right),
                new("source.cs", leftText, rightText)], 0, new TextMergeFileService(Path.Combine(files.Root, "backups")));
            dialog.Show(owner);
            await WaitUntilAsync(() => Find<RoundedButton>(dialog, "btnNextFile").Enabled);
            Assert.True(dialog.IsBinaryComparison);
            Assert.Contains("Identical contents", Find<Label>(dialog, "lblStatus").Text);
            Assert.False(Find<RoundedButton>(dialog, "btnNextChange").Enabled);
            Find<RoundedButton>(dialog, "btnNextFile").PerformClick();
            await WaitUntilAsync(() => Find<RoundedButton>(dialog, "btnUseChange").Enabled);
            Assert.False(dialog.IsBinaryComparison);
            Assert.True(Find<RoundedButton>(dialog, "btnSave").Visible);
            Find<RoundedButton>(dialog, "btnPreviousFile").PerformClick();
            await WaitUntilAsync(() => dialog.IsBinaryComparison && Find<RoundedButton>(dialog, "btnClose").Enabled);
            Assert.False(Find<RoundedButton>(dialog, "btnSave").Visible);
            dialog.Close();
        });
    }

    private static T Find<T>(Control parent, string name) where T : Control => (T)parent.Controls.Find(name, true).Single();
    private static IEnumerable<Control> Descendants(Control control) => control.Controls.Cast<Control>()
        .SelectMany(child => new[] { child }.Concat(Descendants(child)));
    private static async Task WaitUntilAsync(Func<bool> ready)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!ready()) await Task.Delay(15, timeout.Token);
    }
    private sealed class TestFiles : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("MultiExplorer.BinaryCompare.");
        internal string Root => _directory.FullName;
        internal string Left => Path.Combine(Root, "left.bin");
        internal string Right => Path.Combine(Root, "right.bin");
        public void Dispose()
        {
            if (!Path.GetFullPath(Root).StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Cleanup must stay inside the temporary directory.");
            _directory.Delete(recursive: true);
        }
    }
}
