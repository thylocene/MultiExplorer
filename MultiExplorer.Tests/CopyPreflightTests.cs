namespace MultiExplorer.Tests;

[Collection("OperationManager")]
public sealed class CopyPreflightTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public async Task Scan_CountsNestedItemsAndPlansOnlyNonConflictingCopiesAsync()
    {
        string root = CreateRoot();
        try
        {
            string source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
            string destination = Directory.CreateDirectory(Path.Combine(root, "destination")).FullName;
            Directory.CreateDirectory(Path.Combine(source, "nested"));
            Directory.CreateDirectory(Path.Combine(source, "new", "empty"));
            Directory.CreateDirectory(Path.Combine(destination, "source", "nested"));
            await File.WriteAllTextAsync(Path.Combine(source, "same.txt"), "new");
            await File.WriteAllTextAsync(Path.Combine(source, "nested", "same.txt"), "new");
            await File.WriteAllTextAsync(Path.Combine(source, "nested", "unique.txt"), "unique");
            await File.WriteAllTextAsync(Path.Combine(source, "new", "child.txt"), "child");
            await File.WriteAllTextAsync(Path.Combine(destination, "source", "same.txt"), "old");
            await File.WriteAllTextAsync(Path.Combine(destination, "source", "nested", "same.txt"), "old");
            var snapshots = new List<CopyScanProgress>();

            CopyPlan plan = await CopyPreflight.ScanAsync(Request(source, destination), snapshots.Add, default);

            Assert.True(plan.Metrics.IsComplete);
            Assert.Equal(8, plan.Metrics.ItemCount);
            Assert.Equal(17UL, plan.Metrics.TotalBytes);
            Assert.Equal(2, plan.Conflicts);
            Assert.Equal(2, plan.ConflictItems.Count);
            Assert.All(plan.ConflictItems, item =>
            {
                Assert.Equal(3, item.Source.Length);
                Assert.Equal(3, item.Destination.Length);
                Assert.Equal(File.GetLastWriteTimeUtc(item.Source.FullPath), item.Source.LastWriteTimeUtc);
                Assert.Equal(File.GetLastWriteTimeUtc(item.Destination.FullPath), item.Destination.LastWriteTimeUtc);
                Assert.Equal(1, item.Candidate.ItemCount);
                Assert.Equal(3, item.Candidate.Bytes);
            });
            Assert.Equal(2, plan.NonConflictingItems.Count);
            Assert.Contains(plan.NonConflictingItems, item => item.Source == Path.Combine(source, "new"));
            Assert.Contains(plan.NonConflictingItems, item => item.Source == Path.Combine(source, "nested", "unique.txt"));
            Assert.Equal(4, plan.GetMetrics(CopyConflictChoice.Skip).ItemCount);
            Assert.Equal(11UL, plan.GetMetrics(CopyConflictChoice.Skip).TotalBytes);
            Assert.Equal(4, snapshots[^1].Files);
            Assert.Equal(4, snapshots[^1].Folders);
            Assert.Equal("old", await File.ReadAllTextAsync(Path.Combine(destination, "source", "same.txt")));
            Assert.False(Directory.Exists(Path.Combine(destination, "source", "new")));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task Scan_ReportsCountsDuringLargeTraversalAndCanCancelBeforeAnyCopyAsync()
    {
        string root = CreateRoot();
        try
        {
            string source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
            string destination = Directory.CreateDirectory(Path.Combine(root, "destination")).FullName;
            for (int index = 0; index < 120; index++)
            {
                string folder = Directory.CreateDirectory(Path.Combine(source, $"folder{index}")).FullName;
                for (int file = 0; file < 20; file++)
                    await File.WriteAllTextAsync(Path.Combine(folder, $"{file}.txt"), "content");
            }
            using var cancellation = new CancellationTokenSource();
            int reports = 0;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CopyPreflight.ScanAsync(
                Request(source, destination), progress =>
                {
                    reports++;
                    if (reports == 1) cancellation.Cancel();
                }, cancellation.Token));
            Assert.Empty(Directory.EnumerateFileSystemEntries(destination));

            var snapshots = new List<CopyScanProgress>();
            var scanTime = System.Diagnostics.Stopwatch.StartNew();
            CopyPlan plan = await CopyPreflight.ScanAsync(Request(source, destination), snapshots.Add, default);
            output.WriteLine($"Scanned 2,400 files in 121 folders in {scanTime.Elapsed.TotalMilliseconds:N0} ms.");
            Assert.Equal(2521, plan.Metrics.ItemCount);
            Assert.Equal(16_800UL, plan.Metrics.TotalBytes);
            Assert.Single(plan.NonConflictingItems);
            Assert.Equal(2521, plan.NonConflictingItems[0].ItemCount);
            Assert.Equal(2400, snapshots[^1].Files);
            Assert.Equal(121, snapshots[^1].Folders);
            Assert.True(snapshots.Zip(snapshots.Skip(1)).All(pair =>
                pair.First.Files <= pair.Second.Files && pair.First.Folders <= pair.Second.Folders));
            Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task Scan_TypeCollisionSkipsEntireConflictingSubtreeAsync()
    {
        string root = CreateRoot();
        try
        {
            string source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
            string destination = Directory.CreateDirectory(Path.Combine(root, "destination")).FullName;
            Directory.CreateDirectory(Path.Combine(source, "folder"));
            await File.WriteAllTextAsync(Path.Combine(source, "folder", "child.txt"), "data");
            await File.WriteAllTextAsync(Path.Combine(destination, "source"), "existing file");
            CopyPlan plan = await CopyPreflight.ScanAsync(Request(source, destination), _ => { }, default);
            Assert.Equal(1, plan.Conflicts);
            Assert.Equal(3, plan.Metrics.ItemCount);
            Assert.Equal(3, Assert.Single(plan.ConflictItems).Candidate.ItemCount);
            Assert.Equal(4, plan.ConflictItems[0].Candidate.Bytes);
            Assert.Empty(plan.NonConflictingItems);
            Assert.Equal(0, plan.GetMetrics(CopyConflictChoice.Skip).ItemCount);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task Scan_SameFolderCopyIsLeftToWindowsDuplicateNamingAsync()
    {
        string root = CreateRoot();
        try
        {
            string source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
            await File.WriteAllTextAsync(Path.Combine(source, "file.txt"), "data");
            CopyPlan plan = await CopyPreflight.ScanAsync(Request(source, root), _ => { }, default);
            Assert.Equal(0, plan.Conflicts);
            Assert.Single(plan.NonConflictingItems);
            Assert.Equal(2, plan.Metrics.ItemCount);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task Scan_RejectsDestinationInsideSourceAsync()
    {
        string root = CreateRoot();
        try
        {
            string source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
            string destination = Directory.CreateDirectory(Path.Combine(source, "destination")).FullName;
            await Assert.ThrowsAsync<IOException>(() => CopyPreflight.ScanAsync(
                Request(source, destination), _ => { }, default));
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(@"C:\source", @"D:\target", 4)]
    [InlineData(@"C:\source", @"\\server\share", 2)]
    [InlineData(@"\\server\share\source", @"D:\target", 2)]
    public void WorkerCount_IsBoundedForLocalAndNetworkPaths(string source, string target, int expected) =>
        Assert.Equal(expected, CopyPreflight.GetWorkerCount(Request(source, target)));

    [Theory]
    [InlineData(0, 256)]
    [InlineData(1, 16)]
    [InlineData(8, 16)]
    [InlineData(8, 256)]
    [InlineData(32, 256)]
    [InlineData(33, 256)]
    [InlineData(128, 16)]
    public async Task MergeScan_PreservesEveryConflictAndMetadataAcrossLookupBoundaries(int selected, int unrelated)
    {
        string root = CreateRoot();
        try
        {
            string source = Directory.CreateDirectory(Path.Combine(root, "payload")).FullName;
            string destination = Directory.CreateDirectory(Path.Combine(root, "target")).FullName;
            string merged = Directory.CreateDirectory(Path.Combine(destination, "payload")).FullName;
            for (int index = 0; index < unrelated; index++)
                await File.WriteAllTextAsync(Path.Combine(merged, $"aaa-unrelated-{index:D3}.txt"), "untouched");
            DateTime sourceDate = new(2021, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            DateTime targetDate = sourceDate.AddYears(-1);
            ulong bytes = 0;
            for (int index = 0; index < selected; index++)
            {
                string name = $"zzz-selected-{index:D3}.txt";
                string contents = $"source-{index}";
                string path = Path.Combine(source, name);
                await File.WriteAllTextAsync(path, contents);
                File.SetLastWriteTimeUtc(path, sourceDate);
                bytes += (ulong)contents.Length;
                if (index % 2 != 0) continue;
                path = Path.Combine(merged, name.ToUpperInvariant());
                await File.WriteAllTextAsync(path, $"target-{index}");
                File.SetLastWriteTimeUtc(path, targetDate);
            }

            CopyPlan plan = await CopyPreflight.ScanAsync(Request(source, destination), _ => { }, default);
            Assert.Equal(selected + 1, plan.Metrics.ItemCount);
            Assert.Equal(bytes, plan.Metrics.TotalBytes);
            Assert.Equal((selected + 1) / 2, plan.Conflicts);
            Assert.Equal(selected / 2, plan.NonConflictingItems.Count);
            Assert.All(plan.ConflictItems, conflict =>
            {
                Assert.Equal(sourceDate, conflict.Source.LastWriteTimeUtc);
                Assert.Equal(targetDate, conflict.Destination.LastWriteTimeUtc);
                Assert.Equal(new FileInfo(conflict.Source.FullPath).Length, conflict.Source.Length);
                Assert.Equal(new FileInfo(conflict.Destination.FullPath).Length, conflict.Destination.Length);
                Assert.False(conflict.SameDateAndSize);
            });
            Assert.Equal(unrelated + (selected + 1) / 2, Directory.GetFiles(merged).Length);

            if (selected > 1)
            {
                string added = Path.Combine(merged, "zzz-selected-001.txt");
                await File.WriteAllTextAsync(added, "new destination arrival");
                File.SetLastWriteTimeUtc(added, targetDate.AddDays(1));
                CopyPlan updated = await CopyPreflight.ScanAsync(Request(source, destination), _ => { }, default);
                Assert.Equal(plan.Conflicts + 1, updated.Conflicts);
                CopyConflict arrival = Assert.Single(updated.ConflictItems,
                    conflict => Path.GetFileName(conflict.Source.FullPath) == "zzz-selected-001.txt");
                Assert.Equal(new FileInfo(added).Length, arrival.Destination.Length);
                Assert.Equal(targetDate.AddDays(1), arrival.Destination.LastWriteTimeUtc);
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static FileOperationRequest Request(string source, string destination) => new()
    {
        Kind = FileOperationKind.Copy, Sources = [source], Destination = destination,
    };

    private static string CreateRoot() => Directory.CreateDirectory(Path.Combine(
        Path.GetTempPath(), "MultiExplorer.CopyPreflight.Tests", Guid.NewGuid().ToString("N"))).FullName;
}
