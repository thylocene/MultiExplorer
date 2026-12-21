using System.Reflection;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class SyncComparisonActivationTests
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(1, 0, true)]
    [InlineData(2, 0, true)]
    [InlineData(3, 0, true)]
    [InlineData(4, 0, false)]
    [InlineData(5, 0, false)]
    [InlineData(6, 0, false)]
    [InlineData(-1, 0, false)]
    [InlineData(1, -1, false)]
    public async Task DoubleClick_OpensSelectedPairOnlyFromComparisonValues(
        int columnIndex, int rowIndex, bool shouldOpen)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.SyncActivation.");
        string left = root.CreateSubdirectory("left").FullName;
        string right = root.CreateSubdirectory("right").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(left, "selected.txt"), "left contents");
            await File.WriteAllTextAsync(Path.Combine(right, "selected.txt"), "right contents");
            await PanelInitialLoadingTests.RunOnStaAsync(host =>
            {
                using var dialog = new FolderCompareDialog(left, right,
                    (_, _, _) => Task.FromResult<Guid?>(null), _ => Task.FromResult<Guid?>(null));
                var leftItem = new FolderItemSnapshot("selected.txt", false, false, 13, DateTime.UtcNow);
                var rightItem = leftItem with { Length = 14 };
                dialog.ShowComparisonResult(new FolderComparisonResult(left, right,
                    [new FolderDifference("selected.txt", FolderDifferenceKind.DifferentSize, leftItem, rightItem)],
                    new Dictionary<string, FolderItemSnapshot> { [leftItem.RelativePath] = leftItem },
                    new Dictionary<string, FolderItemSnapshot> { [rightItem.RelativePath] = rightItem }));
                host.Controls.Add(dialog.Controls[0]);
                var grid = Assert.IsAssignableFrom<DataGridView>(host.Controls.Find("comparisonGrid", true).Single());
                grid.CurrentCell = grid.Rows[0].Cells[0];
                string? openedPair = null;
                using var closeComparison = new System.Windows.Forms.Timer { Interval = 20 };
                closeComparison.Tick += (_, _) =>
                {
                    TextCompareDialog? comparison = Application.OpenForms.OfType<TextCompareDialog>().SingleOrDefault();
                    if (comparison is null) return;
                    var files = (IReadOnlyList<TextCompareFilePair>)typeof(TextCompareDialog)
                        .GetField("_files", Hidden)!.GetValue(comparison)!;
                    int selected = (int)typeof(TextCompareDialog).GetField("_fileIndex", Hidden)!.GetValue(comparison)!;
                    openedPair = files[selected].RelativePath;
                    comparison.Close();
                };
                closeComparison.Start();
                typeof(DataGridView).GetMethod("OnCellDoubleClick", Hidden)!
                    .Invoke(grid, [new DataGridViewCellEventArgs(columnIndex, rowIndex)]);
                closeComparison.Stop();
                Assert.Equal(shouldOpen ? "selected.txt" : null, openedPair);
                return Task.CompletedTask;
            });
        }
        finally { root.Delete(recursive: true); }
    }
}
