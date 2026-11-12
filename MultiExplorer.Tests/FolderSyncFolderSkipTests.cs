using System.Reflection;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class FolderSyncFolderSkipTests
{
    [Theory]
    [InlineData((int)FolderSyncAction.CopyLeftToRight)]
    [InlineData((int)FolderSyncAction.CopyRightToLeft)]
    [InlineData((int)FolderSyncAction.DeleteLeft)]
    [InlineData((int)FolderSyncAction.DeleteRight)]
    public void Plan_ExcludesEveryDescendantRegardlessOfActionAndSelectionOrder(int actionValue)
    {
        var action = (FolderSyncAction)actionValue;
        FolderComparisonResult comparison = CreateComparison(bothSides: true);
        var items = comparison.Differences.ToDictionary(item => item.RelativePath);
        FolderSyncSelection[] selections =
        [
            new(items[@"folder1\nested\deep.txt"], action),
            new(items[@"folder10\keep.txt"], action),
            new(items[@"folder1\file1.txt"], action),
            new(items[@"folder1\nested"], action),
            new(items["folder1"], FolderSyncAction.Skip),
        ];

        FolderSyncPlanItem retained = Assert.Single(FolderComparisonService.BuildPlan(comparison, selections));

        Assert.EndsWith(@"folder10\keep.txt", retained.SourcePath);
        Assert.Equal(action, retained.Action);
        Assert.Equal(action, selections[0].Action);
    }

    [Fact]
    public void FolderSkips_RespectCaseSeparatorsAndWholeFolderNames()
    {
        var items = CreateComparison(bothSides: true).Differences.ToDictionary(item => item.RelativePath);
        FolderSyncSelection[] selections =
        [
            new(items["folder1"] with { RelativePath = "FOLDER1/" }, FolderSyncAction.Skip),
            new(items[@"folder1\nested\deep.txt"] with { RelativePath = "folder1/nested/deep.txt" },
                FolderSyncAction.CopyRightToLeft),
            new(items[@"folder10\keep.txt"], FolderSyncAction.DeleteRight),
        ];

        IReadOnlyList<FolderSyncSelection> effective = FolderComparisonService.ApplyFolderSkips(selections);

        Assert.Equal(FolderSyncAction.Skip, effective[1].Action);
        Assert.Equal(FolderSyncAction.DeleteRight, effective[2].Action);
        Assert.Equal(effective, FolderComparisonService.ApplyFolderSkips(effective));
    }

    [Theory]
    [InlineData((int)FolderSyncAction.CopyLeftToRight)]
    [InlineData((int)FolderSyncAction.DeleteRight)]
    public void Plan_RejectsRecursiveParentActionsThatWouldIncludeSkippedSubfolder(int actionValue)
    {
        var action = (FolderSyncAction)actionValue;
        FolderComparisonResult comparison = CreateComparison(bothSides: true);
        var items = comparison.Differences.ToDictionary(item => item.RelativePath);

        ArgumentException error = Assert.Throws<ArgumentException>(() =>
            FolderComparisonService.BuildPlan(comparison,
            [new(items["folder1"], action), new(items[@"folder1\nested"], FolderSyncAction.Skip)]));

        Assert.Contains("skipped subfolder", error.Message);
    }

    [Fact]
    public async Task Validation_IgnoresChangesInsideSkippedFolder()
    {
        string root = Directory.CreateTempSubdirectory("MultiExplorer.SyncFolderSkip.Tests.").FullName;
        try
        {
            string left = Directory.CreateDirectory(Path.Combine(root, "left")).FullName;
            string right = Directory.CreateDirectory(Path.Combine(root, "right")).FullName;
            string folder = Directory.CreateDirectory(Path.Combine(left, "folder1")).FullName;
            string child = Path.Combine(folder, "file1.txt");
            await File.WriteAllTextAsync(child, "before");
            await File.WriteAllTextAsync(Path.Combine(left, "outside.txt"), "keep this selection");
            FolderComparisonResult comparison = await FolderComparisonService.CompareAsync(left, right);
            var childDifference = new FolderDifference(@"folder1\file1.txt", FolderDifferenceKind.OnlyLeft,
                comparison.LeftItems[@"folder1\file1.txt"], null);
            comparison = comparison with { Differences = [.. comparison.Differences, childDifference] };
            var items = comparison.Differences.ToDictionary(item => item.RelativePath);
            FolderSyncSelection[] selections =
            [
                new(items["folder1"], FolderSyncAction.Skip),
                new(childDifference, FolderSyncAction.CopyLeftToRight),
                new(items["outside.txt"], FolderSyncAction.CopyLeftToRight),
            ];
            await File.WriteAllTextAsync(child, "changed after comparison, but excluded");

            await FolderComparisonService.ValidatePlanAsync(comparison, selections);

            Assert.EndsWith("outside.txt", Assert.Single(
                FolderComparisonService.BuildPlan(comparison, selections)).SourcePath);
            Assert.Empty(Directory.EnumerateFileSystemEntries(right));
        }
        finally
        {
            Assert.Equal(Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar),
                Path.GetDirectoryName(Path.GetFullPath(root)));
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public Task Review_SkipFolderUpdatesHiddenDescendantsAndBlocksChildOverrides(
        bool sourceOnRight, bool bulkSkip) => RunOnStaAsync(() =>
    {
        FolderComparisonResult comparison = CreateComparison(sourceOnRight);
        using var dialog = new FolderCompareDialog(comparison.LeftRoot, comparison.RightRoot,
            (_, _, _) => Task.FromResult<Guid?>(null), _ => Task.FromResult<Guid?>(null));
        dialog.ShowComparisonResult(comparison);
        var grid = (DataGridView)dialog.Controls.Find("comparisonGrid", true).Single();
        var rows = grid.Rows.Cast<DataGridViewRow>()
            .ToDictionary(row => ((FolderDifference)row.Tag!).RelativePath);
        string copyAction = sourceOnRight ? "Copy right → left" : "Copy left → right";
        grid.CurrentCell = rows["folder1"].Cells[0];
        foreach (DataGridViewRow row in grid.Rows)
            if (((FolderDifference)row.Tag!).RelativePath != "folder1") row.Visible = false;

        if (bulkSkip)
            typeof(FolderCompareDialog).GetMethod("SetAllActions", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(dialog, [FolderSyncAction.Skip]);
        else rows["folder1"].Cells[4].Value = "Skip";

        foreach (string relative in new[] { @"folder1\file1.txt", @"folder1\nested", @"folder1\nested\deep.txt" })
            Assert.Equal("Skip", rows[relative].Cells[4].Value);
        Assert.Equal(copyAction, rows[@"folder10\keep.txt"].Cells[4].Value);
        Assert.Equal(copyAction, rows["outside.txt"].Cells[4].Value);
        foreach (DataGridViewRow row in grid.Rows) row.Visible = true;
        rows[@"folder1\file1.txt"].Cells[4].Value = copyAction;
        Assert.Equal("Skip", rows[@"folder1\file1.txt"].Cells[4].Value);
        var selections = (IReadOnlyList<FolderSyncSelection>)typeof(FolderCompareDialog)
            .GetMethod("GetSelections", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(dialog, null)!;
        IReadOnlyList<FolderSyncPlanItem> plan = FolderComparisonService.BuildPlan(comparison, selections);
        Assert.DoesNotContain(plan, item => item.SourcePath.Contains(@"\folder1\", StringComparison.OrdinalIgnoreCase)
            || item.SourcePath.EndsWith(@"\folder1", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(plan, item => item.SourcePath.EndsWith(@"folder10\keep.txt", StringComparison.OrdinalIgnoreCase));
    });

    private static FolderComparisonResult CreateComparison(bool sourceOnRight = false, bool bothSides = false)
    {
        string[] folders = ["folder1", @"folder1\nested", "folder10"];
        string[] files = [@"folder1\file1.txt", @"folder1\nested\deep.txt", @"folder10\keep.txt", "outside.txt"];
        var left = new Dictionary<string, FolderItemSnapshot>(StringComparer.OrdinalIgnoreCase);
        var right = new Dictionary<string, FolderItemSnapshot>(StringComparer.OrdinalIgnoreCase);
        var differences = new List<FolderDifference>();
        foreach (string relative in folders.Concat(files))
        {
            bool directory = folders.Contains(relative);
            var snapshot = new FolderItemSnapshot(relative, directory, false, directory ? 0 : 1, DateTime.UnixEpoch);
            FolderItemSnapshot? leftItem = bothSides || !sourceOnRight ? snapshot : null;
            FolderItemSnapshot? rightItem = bothSides || sourceOnRight ? snapshot : null;
            if (leftItem is not null) left.Add(relative, leftItem);
            if (rightItem is not null) right.Add(relative, rightItem);
            FolderDifferenceKind kind = bothSides ? directory ? FolderDifferenceKind.Same : FolderDifferenceKind.DifferentSize
                : sourceOnRight ? FolderDifferenceKind.OnlyRight : FolderDifferenceKind.OnlyLeft;
            differences.Add(new(relative, kind, leftItem, rightItem));
        }
        return new(@"C:\test\left", @"C:\test\right", differences, left, right);
    }

    private static async Task RunOnStaAsync(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); complete.SetResult(); }
            catch (Exception exception) { complete.SetException(exception); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await complete.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }
}
