namespace MultiExplorer.Tests;

public sealed class FolderComparisonTests
{
    [Fact]
    public async Task CompareAsync_ConfirmsMatchingFourFileFoldersWereScanned()
    {
        using var folders = new ComparisonFolders();
        foreach (int index in Enumerable.Range(1, 4))
        {
            string name = $"file-{index}.txt";
            string content = $"content-{index}";
            folders.WriteLeft(name, content);
            folders.WriteRight(name, content);
        }

        FolderComparisonResult result = await FolderComparisonService.CompareAsync(
            folders.Left, folders.Right);

        Assert.Empty(result.Differences);
        Assert.Equal(4, result.LeftItems.Count);
        Assert.Equal(4, result.RightItems.Count);
        Assert.Equal(4,
            FolderComparisonService.GetMatchingFiles(result, 1000).Count);
        Assert.Equal("Compared 4 files per pane; 4 matches shown; no differences.",
            FolderCompareDialog.FormatComparisonStatus(result, 0, 4));
    }

    [Fact]
    public async Task CompareAsync_KeepsMatchingFilesWhenAnotherFileDiffers()
    {
        using var folders = new ComparisonFolders();
        foreach (int index in Enumerable.Range(1, 3))
        {
            string name = $"same-{index}.txt";
            folders.WriteLeft(name, "same");
            folders.WriteRight(name, "same");
        }
        folders.WriteLeft("different.txt", "short");
        folders.WriteRight("different.txt", "a longer value");

        FolderComparisonResult result = await FolderComparisonService.CompareAsync(
            folders.Left, folders.Right);

        Assert.Single(result.Differences);
        Assert.Equal(3,
            FolderComparisonService.GetMatchingFiles(result, 1000).Count);
        Assert.Equal("Compared 4 left / 4 right files; 3 matches shown; "
            + "1 difference; 0 selected.",
            FolderCompareDialog.FormatComparisonStatus(result, 0, 3));
    }

    [Theory]
    [InlineData(60, 0, nameof(FolderSyncAction.CopyLeftToRight))]
    [InlineData(0, 60, nameof(FolderSyncAction.CopyRightToLeft))]
    [InlineData(1, 0, nameof(FolderSyncAction.Skip))]
    [InlineData(2, 0, nameof(FolderSyncAction.Skip))]
    public async Task CompareAsync_SuggestsCopyForDifferentSizeOnlyWhenOneSideIsClearlyNewer(
        int leftOffsetSeconds, int rightOffsetSeconds,
        string expectedAction)
    {
        using var folders = new ComparisonFolders();
        const string name = "different-size.txt";
        folders.WriteLeft(name, "short");
        folders.WriteRight(name, "a longer value");
        DateTime baseline = new(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Path.Combine(folders.Left, name),
            baseline.AddSeconds(leftOffsetSeconds));
        File.SetLastWriteTimeUtc(Path.Combine(folders.Right, name),
            baseline.AddSeconds(rightOffsetSeconds));

        FolderComparisonResult result = await FolderComparisonService.CompareAsync(
            folders.Left, folders.Right);

        FolderDifference difference = Assert.Single(result.Differences);
        Assert.Equal(FolderDifferenceKind.DifferentSize, difference.Kind);
        Assert.Equal(expectedAction, difference.SuggestedAction.ToString());
    }

    [Fact]
    public async Task CompareAsync_ReportsDifferencesAndCollapsesMissingFolderContents()
    {
        using var folders = new ComparisonFolders();
        folders.WriteLeft("same.txt", "same");
        folders.WriteRight("same.txt", "same");
        folders.WriteLeft("only-left.txt", "left");
        folders.WriteRight("only-right.txt", "right");
        folders.WriteLeft(@"missing-folder\inside.txt", "inside");
        folders.WriteLeft(@"shared\left-newer.txt", "same");
        folders.WriteRight(@"shared\left-newer.txt", "same");
        folders.WriteLeft(@"shared\right-newer.txt", "same");
        folders.WriteRight(@"shared\right-newer.txt", "same");
        folders.WriteLeft("different-size.txt", "longer");
        folders.WriteRight("different-size.txt", "short");
        folders.WriteLeft("conflict", "file");
        Directory.CreateDirectory(Path.Combine(folders.Right, "conflict"));

        DateTime baseline = DateTime.UtcNow.AddMinutes(-10);
        File.SetLastWriteTimeUtc(Path.Combine(folders.Left, "same.txt"), baseline);
        File.SetLastWriteTimeUtc(Path.Combine(folders.Right, "same.txt"), baseline);
        File.SetLastWriteTimeUtc(
            Path.Combine(folders.Left, @"shared\left-newer.txt"),
            baseline.AddMinutes(1));
        File.SetLastWriteTimeUtc(
            Path.Combine(folders.Right, @"shared\left-newer.txt"), baseline);
        File.SetLastWriteTimeUtc(
            Path.Combine(folders.Left, @"shared\right-newer.txt"), baseline);
        File.SetLastWriteTimeUtc(
            Path.Combine(folders.Right, @"shared\right-newer.txt"),
            baseline.AddMinutes(1));

        FolderComparisonResult result = await FolderComparisonService.CompareAsync(
            folders.Left, folders.Right);
        Dictionary<string, FolderDifferenceKind> differences = result.Differences
            .ToDictionary(static difference => difference.RelativePath,
                static difference => difference.Kind, StringComparer.OrdinalIgnoreCase);

        Assert.Equal(FolderDifferenceKind.OnlyLeft,
            differences["only-left.txt"]);
        Assert.Equal(FolderDifferenceKind.OnlyRight,
            differences["only-right.txt"]);
        Assert.Equal(FolderDifferenceKind.OnlyLeft,
            differences["missing-folder"]);
        Assert.DoesNotContain(@"missing-folder\inside.txt", differences.Keys);
        Assert.Equal(FolderDifferenceKind.LeftNewer,
            differences[@"shared\left-newer.txt"]);
        Assert.Equal(FolderDifferenceKind.RightNewer,
            differences[@"shared\right-newer.txt"]);
        Assert.Equal(FolderDifferenceKind.DifferentSize,
            differences["different-size.txt"]);
        Assert.Equal(FolderDifferenceKind.TypeConflict,
            differences["conflict"]);
        Assert.DoesNotContain("same.txt", differences.Keys);
    }

    [Fact]
    public async Task BuildPlan_MapsSelectedCopiesAndDeletionsToTheirActualPaths()
    {
        using var folders = new ComparisonFolders();
        folders.WriteLeft(@"shared\left.txt", "left");
        folders.WriteRight(@"shared\right.txt", "right");
        FolderComparisonResult result = await FolderComparisonService.CompareAsync(
            folders.Left, folders.Right);
        FolderDifference copy = Assert.Single(result.Differences,
            static difference => difference.RelativePath == @"shared\left.txt");
        FolderDifference delete = Assert.Single(result.Differences,
            static difference => difference.RelativePath == @"shared\right.txt");

        IReadOnlyList<FolderSyncPlanItem> plan = FolderComparisonService.BuildPlan(
            result,
            [
                new FolderSyncSelection(copy, FolderSyncAction.CopyLeftToRight),
                new FolderSyncSelection(delete, FolderSyncAction.DeleteRight),
            ]);

        Assert.Equal(Path.Combine(folders.Left, @"shared\left.txt"), plan[0].SourcePath);
        Assert.Equal(Path.Combine(folders.Right, "shared"), plan[0].DestinationDirectory);
        Assert.Equal(Path.Combine(folders.Right, @"shared\left.txt"), plan[0].TargetPath);
        Assert.Equal(Path.Combine(folders.Right, @"shared\right.txt"), plan[1].SourcePath);
        Assert.Null(plan[1].DestinationDirectory);
    }

    [Fact]
    public async Task ValidatePlanAsync_RejectsFilesChangedAfterComparison()
    {
        using var folders = new ComparisonFolders();
        folders.WriteLeft("change.txt", "before");
        FolderComparisonResult result = await FolderComparisonService.CompareAsync(
            folders.Left, folders.Right);
        FolderDifference difference = Assert.Single(result.Differences);
        FolderSyncSelection[] selections =
            [new(difference, FolderSyncAction.CopyLeftToRight)];

        await FolderComparisonService.ValidatePlanAsync(result, selections);
        folders.WriteLeft("change.txt", "changed contents");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            FolderComparisonService.ValidatePlanAsync(result, selections));
    }

    [Fact]
    public async Task ValidatePlanAsync_RejectsNewTargetAfterComparison()
    {
        using var folders = new ComparisonFolders();
        folders.WriteLeft("new.txt", "left");
        FolderComparisonResult result = await FolderComparisonService.CompareAsync(
            folders.Left, folders.Right);
        FolderDifference difference = Assert.Single(result.Differences);
        FolderSyncSelection[] selections =
            [new(difference, FolderSyncAction.CopyLeftToRight)];
        folders.WriteRight("new.txt", "unexpected target");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            FolderComparisonService.ValidatePlanAsync(result, selections));
    }

    [Fact]
    public async Task ValidatePlanAsync_RejectsChangedContentsOfMissingFolder()
    {
        using var folders = new ComparisonFolders();
        folders.WriteLeft(@"missing\first.txt", "first");
        FolderComparisonResult result = await FolderComparisonService.CompareAsync(
            folders.Left, folders.Right);
        FolderDifference difference = Assert.Single(result.Differences);
        Assert.Equal("missing", difference.RelativePath);
        FolderSyncSelection[] selections =
            [new(difference, FolderSyncAction.CopyLeftToRight)];
        folders.WriteLeft(@"missing\second.txt", "second");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            FolderComparisonService.ValidatePlanAsync(result, selections));
    }

    [Fact]
    public async Task CompareAsync_RejectsOverlappingRoots()
    {
        using var folders = new ComparisonFolders();
        string child = Path.Combine(folders.Left, "child");
        Directory.CreateDirectory(child);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            FolderComparisonService.CompareAsync(folders.Left, child));
    }

    [Fact]
    public async Task Checksums_DetectDifferentContentsWithIdenticalSizeAndTimestamp()
    {
        using var folders = new ComparisonFolders();
        folders.WriteLeft("same-metadata.txt", "alpha");
        folders.WriteRight("same-metadata.txt", "bravo");
        DateTime stamp = DateTime.UtcNow.AddHours(-1);
        File.SetLastWriteTimeUtc(Path.Combine(folders.Left, "same-metadata.txt"), stamp);
        File.SetLastWriteTimeUtc(Path.Combine(folders.Right, "same-metadata.txt"), stamp);
        Assert.Empty((await FolderComparisonService.CompareAsync(folders.Left, folders.Right)).Differences);

        FolderComparisonResult result = await FolderComparisonService.CompareAsync(
            folders.Left, folders.Right, compareChecksums: true);
        FolderDifference difference = Assert.Single(result.Differences);
        Assert.Equal(FolderDifferenceKind.DifferentContent, difference.Kind);
        Assert.Equal(FolderSyncAction.Skip, difference.SuggestedAction);
        Assert.Equal(64, difference.Left!.Checksum!.Length);
        Assert.NotEqual(difference.Left.Checksum, difference.Right!.Checksum);
        Assert.True(result.ComparedChecksums);
    }

    [Theory]
    [InlineData(0, nameof(FolderSyncAction.Skip))]
    [InlineData(60, nameof(FolderSyncAction.CopyLeftToRight))]
    [InlineData(-60, nameof(FolderSyncAction.CopyRightToLeft))]
    public async Task Checksums_UseTimestampsForTheInitialDirectionWhenContentsDiffer(
        int leftOffset, string expectedAction)
    {
        using var folders = new ComparisonFolders();
        folders.WriteLeft("different.txt", "alpha");
        folders.WriteRight("different.txt", "bravo");
        DateTime stamp = DateTime.UtcNow.AddHours(-1);
        File.SetLastWriteTimeUtc(Path.Combine(folders.Left, "different.txt"), stamp.AddSeconds(leftOffset));
        File.SetLastWriteTimeUtc(Path.Combine(folders.Right, "different.txt"), stamp);
        FolderComparisonResult result = await FolderComparisonService.CompareAsync(
            folders.Left, folders.Right, compareChecksums: true);
        Assert.Equal(expectedAction, Assert.Single(result.Differences).SuggestedAction.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Checksums_IncludeDisplayedFilesWithMissingCounterpartsOrDifferentSizes(bool enabled)
    {
        using var folders = new ComparisonFolders();
        folders.WriteLeft("left-only.txt", "abc");
        folders.WriteRight("right-only.txt", "");
        folders.WriteLeft("different-size.txt", "abc");
        folders.WriteRight("different-size.txt", "");
        folders.WriteLeft(@"left-folder\child.txt", "abc");
        const string abcHash = "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD";
        const string emptyHash = "E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855";

        FolderComparisonResult result = await FolderComparisonService.CompareAsync(
            folders.Left, folders.Right, compareChecksums: enabled);
        Dictionary<string, FolderDifference> rows = result.Differences
            .ToDictionary(difference => difference.RelativePath);

        Assert.Equal(enabled ? abcHash : null, rows["left-only.txt"].Left!.Checksum);
        Assert.Null(rows["left-only.txt"].Right);
        Assert.Equal(enabled ? emptyHash : null, rows["right-only.txt"].Right!.Checksum);
        Assert.Null(rows["right-only.txt"].Left);
        Assert.Equal(enabled ? abcHash : null, rows["different-size.txt"].Left!.Checksum);
        Assert.Equal(enabled ? emptyHash : null, rows["different-size.txt"].Right!.Checksum);
        Assert.Equal(FolderDifferenceKind.DifferentSize, rows["different-size.txt"].Kind);
        Assert.Null(rows["left-folder"].Left!.Checksum);
        Assert.Null(result.LeftItems[@"left-folder\child.txt"].Checksum);
        Assert.Equal(enabled ? abcHash : null, result.LeftItems["left-only.txt"].Checksum);
    }

    [Theory]
    [InlineData("")]
    [InlineData("matching content")]
    public async Task Checksums_TreatIdenticalContentsAsMatchingRegardlessOfTimestamp(string content)
    {
        using var folders = new ComparisonFolders();
        folders.WriteLeft("same.txt", content);
        folders.WriteRight("same.txt", content);
        File.SetLastWriteTimeUtc(Path.Combine(folders.Left, "same.txt"), DateTime.UtcNow.AddDays(-1));
        Assert.Single((await FolderComparisonService.CompareAsync(folders.Left, folders.Right)).Differences);
        FolderComparisonResult result = await FolderComparisonService.CompareAsync(
            folders.Left, folders.Right, compareChecksums: true);
        Assert.Empty(result.Differences);
        FolderDifference match = Assert.Single(FolderComparisonService.GetItemsForActions(result));
        Assert.Equal(FolderDifferenceKind.Same, match.Kind);
        Assert.NotNull(match.Left!.Checksum);
        Assert.Equal(match.Left.Checksum, match.Right!.Checksum);
        Assert.Equal(FolderSyncAction.Skip, match.SuggestedAction);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MatchingFiles_CanBePlannedAndValidatedInEitherDirection(bool checksums)
    {
        using var folders = new ComparisonFolders();
        folders.WriteLeft("same.txt", "matching");
        folders.WriteRight("same.txt", "matching");
        FolderComparisonResult result = await FolderComparisonService.CompareAsync(
            folders.Left, folders.Right, compareChecksums: checksums);
        FolderDifference match = Assert.Single(FolderComparisonService.GetItemsForActions(result));
        foreach (FolderSyncAction action in new[] { FolderSyncAction.CopyLeftToRight, FolderSyncAction.CopyRightToLeft })
        {
            FolderSyncSelection[] selections = [new(match, action)];
            FolderSyncPlanItem plan = Assert.Single(FolderComparisonService.BuildPlan(result, selections));
            Assert.Equal(Path.Combine(action == FolderSyncAction.CopyLeftToRight ? folders.Left : folders.Right,
                "same.txt"), plan.SourcePath);
            await FolderComparisonService.ValidatePlanAsync(result, selections);
        }
        Assert.Throws<ArgumentException>(() => FolderComparisonService.BuildPlan(result,
            [new(match with { Left = match.Left! with { Length = 999 } }, FolderSyncAction.CopyLeftToRight)]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Checksums_RejectContentChangesAfterComparisonEvenWhenMetadataIsRestored(bool changeRight)
    {
        using var folders = new ComparisonFolders();
        folders.WriteLeft("same.txt", "alpha");
        folders.WriteRight("same.txt", "alpha");
        FolderComparisonResult result = await FolderComparisonService.CompareAsync(
            folders.Left, folders.Right, compareChecksums: true);
        FolderDifference match = Assert.Single(FolderComparisonService.GetItemsForActions(result));
        string path = Path.Combine(changeRight ? folders.Right : folders.Left, "same.txt");
        DateTime stamp = File.GetLastWriteTimeUtc(path);
        await File.WriteAllTextAsync(path, "bravo");
        File.SetLastWriteTimeUtc(path, stamp);
        await Assert.ThrowsAsync<InvalidOperationException>(() => FolderComparisonService.ValidatePlanAsync(result,
            [new(match, FolderSyncAction.CopyLeftToRight)]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Checksums_DoNotTreatAnUnreadableFileAsAMatch(bool lockBothFiles)
    {
        using var folders = new ComparisonFolders();
        folders.WriteLeft("locked.txt", "alpha");
        folders.WriteRight("locked.txt", "bravo");
        await using var locked = new FileStream(Path.Combine(folders.Left, "locked.txt"),
            FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        await using FileStream? rightLock = lockBothFiles
            ? new FileStream(Path.Combine(folders.Right, "locked.txt"),
                FileMode.Open, FileAccess.ReadWrite, FileShare.None)
            : null;
        await Assert.ThrowsAsync<IOException>(() => FolderComparisonService.CompareAsync(
            folders.Left, folders.Right, compareChecksums: true));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Checksums_DoNotReadChildrenCollapsedUnderFolderRows(bool folderOnLeft, bool typeConflict)
    {
        using var folders = new ComparisonFolders();
        const string child = @"parent\nested\locked.txt";
        if (folderOnLeft)
        {
            folders.WriteLeft(child, "Child contents must not be read");
            if (typeConflict) folders.WriteRight("parent", "A file instead of a folder");
        }
        else
        {
            folders.WriteRight(child, "Child contents must not be read");
            if (typeConflict) folders.WriteLeft("parent", "A file instead of a folder");
        }
        await using var locked = new FileStream(
            Path.Combine(folderOnLeft ? folders.Left : folders.Right, child),
            FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        FolderComparisonResult result = await FolderComparisonService.CompareAsync(
            folders.Left, folders.Right, compareChecksums: true);

        FolderDifference difference = Assert.Single(result.Differences);
        Assert.Equal("parent", difference.RelativePath);
        Assert.Equal(typeConflict ? FolderDifferenceKind.TypeConflict
            : folderOnLeft ? FolderDifferenceKind.OnlyLeft : FolderDifferenceKind.OnlyRight, difference.Kind);
        Assert.Null((folderOnLeft ? result.LeftItems : result.RightItems)[child].Checksum);
    }

    [Fact]
    public async Task Checksums_HonorCancellation()
    {
        using var folders = new ComparisonFolders();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => FolderComparisonService.CompareAsync(
            folders.Left, folders.Right, cancellation.Token, compareChecksums: true));
    }

    private sealed class ComparisonFolders : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(),
            $"MultiExplorer-compare-{Guid.NewGuid():N}");

        internal string Left => Path.Combine(_root, "left");
        internal string Right => Path.Combine(_root, "right");

        internal ComparisonFolders()
        {
            Directory.CreateDirectory(Left);
            Directory.CreateDirectory(Right);
        }

        internal void WriteLeft(string relativePath, string contents) =>
            Write(Left, relativePath, contents);

        internal void WriteRight(string relativePath, string contents) =>
            Write(Right, relativePath, contents);

        private static void Write(string root, string relativePath, string contents)
        {
            string path = Path.Combine(root, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, contents);
        }

        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}
