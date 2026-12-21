namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class TextCompareThemeTests
{
    [Theory]
    [InlineData(1F)]
    [InlineData(1.5F)]
    [InlineData(2F)]
    [InlineData(2.5F)]
    public async Task ComparisonScrollBarIntersectionsUseTheDarkTrackColor(float scale)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.CompareTheme.");
        try
        {
            string path = Path.Combine(root.FullName, "wide.txt");
            await File.WriteAllLinesAsync(path, Enumerable.Range(0, 150).Select(index => $"Line {index}: " + new string('x', 300)));
            await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
            {
                ApplicationTheme previous = ThemeManager.Current;
                try
                {
                    ThemeManager.SetCurrent(ApplicationTheme.Dark);
                    using var dialog = new TextCompareDialog([new("wide.txt", path, path)], 0,
                        new TextMergeFileService(Path.Combine(root.FullName, "backups")));
                    dialog.Show(owner);
                    dialog.Scale(new SizeF(scale, scale));
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    var grids = new[] { "dgvLeft", "dgvRight" }.Select(name =>
                        (DataGridView)dialog.Controls.Find(name, true).Single()).ToArray();
                    while (grids.Any(grid => grid.RowCount == 0)) await Task.Delay(20, timeout.Token);
                    foreach (DataGridView grid in grids)
                    {
                        grid.PerformLayout();
                        var vertical = grid.Controls.OfType<VScrollBar>().Single();
                        var horizontal = grid.Controls.OfType<HScrollBar>().Single();
                        Assert.True(vertical.Visible && horizontal.Visible);
                        using var bitmap = new Bitmap(grid.Width, grid.Height);
                        grid.DrawToBitmap(bitmap, grid.ClientRectangle);
                        Assert.Equal(ThemeManager.Surface.ToArgb(), bitmap.GetPixel(
                            vertical.Left + vertical.Width / 2, horizontal.Top + horizontal.Height / 2).ToArgb());
                    }
                }
                finally { ThemeManager.SetCurrent(previous); }
            });
        }
        finally { root.Delete(recursive: true); }
    }
}
