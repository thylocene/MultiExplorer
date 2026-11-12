using Xunit.Abstractions;

namespace MultiExplorer.Tests;

public sealed class DirectorySnapshotCacheTests(ITestOutputHelper output)
{
    [Fact]
    public async Task InvalidationsDuringScan_QueueOneFollowUpWithoutOverlap()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int scans = 0;
        int active = 0;
        int peak = 0;
        async Task<DirectorySnapshot> Load(string path, CancellationToken cancellationToken)
        {
            int number = Interlocked.Increment(ref scans);
            int concurrent = Interlocked.Increment(ref active);
            peak = Math.Max(peak, concurrent);
            try
            {
                await release.Task.WaitAsync(cancellationToken);
                return new DirectorySnapshot(path, DateTime.UtcNow,
                    [CreateItem($"scan-{number}.txt", FileAttributes.Normal)]);
            }
            finally { Interlocked.Decrement(ref active); }
        }

        var state = new DirectorySnapshotCache.SnapshotState(@"C:\test", Load);
        var readers = new List<Task<DirectorySnapshot>> { state.GetAsync(CancellationToken.None)! };
        try
        {
            for (int index = 0; index < 20; index++)
            {
                state.Invalidate();
                readers.Add(state.GetAsync(CancellationToken.None)!);
            }
            output.WriteLine($"Before releasing scan: scans={scans}, peak concurrency={peak}");
            Assert.Equal(1, scans);
            Assert.Equal(1, peak);
        }
        finally { release.TrySetResult(); }

        DirectorySnapshot[] results = await Task.WhenAll(readers).WaitAsync(TimeSpan.FromSeconds(5));
        output.WriteLine($"After 20 invalidations and 21 readers: scans={scans}, peak concurrency={peak}");
        Assert.Equal(2, scans);
        Assert.Equal(1, peak);
        Assert.All(results.Skip(1), snapshot => Assert.Same(results[1], snapshot));
        Assert.Equal("scan-2.txt", results[1].Items.Single().Name);
        Assert.Same(results[1], await state.GetAsync(CancellationToken.None)!);
        Assert.Equal(2, scans);
    }

    [Fact]
    public async Task GetAsync_CoalescesReadsAndInvalidateRefreshesTheSnapshot()
    {
        string root = Path.Combine(
            Path.GetTempPath(), $"MultiExplorer-snapshot-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        try
        {
            File.WriteAllText(Path.Combine(root, "first.txt"), "first");

            Task<DirectorySnapshot> firstRead = DirectorySnapshotCache.GetAsync(root);
            Task<DirectorySnapshot> secondRead = DirectorySnapshotCache.GetAsync(root);
            DirectorySnapshot[] snapshots = await Task.WhenAll(firstRead, secondRead);

            Assert.Same(snapshots[0], snapshots[1]);
            Assert.Single(snapshots[0].Items);

            File.WriteAllText(Path.Combine(root, "second.txt"), "second");
            DirectorySnapshotCache.Invalidate(root);

            DirectorySnapshot refreshed = await DirectorySnapshotCache.GetAsync(root);

            Assert.NotSame(snapshots[0], refreshed);
            Assert.Equal(2, refreshed.Items.Count);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ChangesDuringFollowUp_DoNotStarveEarlierReaders()
    {
        var releases = Enumerable.Range(0, 3).Select(_ =>
            new TaskCompletionSource<DirectorySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        var starts = Enumerable.Range(0, 3).Select(_ =>
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        int calls = 0;
        var state = new DirectorySnapshotCache.SnapshotState(@"C:\generation-test", (_, _) =>
        {
            int index = Interlocked.Increment(ref calls) - 1;
            starts[index].TrySetResult();
            return releases[index].Task;
        });
        Task<DirectorySnapshot> first = state.GetAsync(CancellationToken.None)!;
        state.Invalidate();
        Task<DirectorySnapshot> second = state.GetAsync(CancellationToken.None)!;
        DirectorySnapshot firstSnapshot = Snapshot("first");
        releases[0].SetResult(firstSnapshot);
        Assert.Same(firstSnapshot, await first.WaitAsync(TimeSpan.FromSeconds(5)));
        await starts[1].Task.WaitAsync(TimeSpan.FromSeconds(5));

        state.Invalidate();
        Task<DirectorySnapshot> third = state.GetAsync(CancellationToken.None)!;
        Assert.Equal(2, calls);
        DirectorySnapshot secondSnapshot = Snapshot("second");
        releases[1].SetResult(secondSnapshot);
        Assert.Same(secondSnapshot, await second.WaitAsync(TimeSpan.FromSeconds(5)));
        await starts[2].Task.WaitAsync(TimeSpan.FromSeconds(5));
        DirectorySnapshot thirdSnapshot = Snapshot("third");
        releases[2].SetResult(thirdSnapshot);
        Assert.Same(thirdSnapshot, await third.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Same(thirdSnapshot, await state.GetAsync(CancellationToken.None)!);
        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task CancellingOneReader_DoesNotCancelSharedScan()
    {
        var release = new TaskCompletionSource<DirectorySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var state = new DirectorySnapshotCache.SnapshotState(@"C:\cancellation-test", (_, token) =>
        {
            Assert.False(token.IsCancellationRequested);
            calls++;
            return release.Task;
        });
        using var cancellation = new CancellationTokenSource();
        Task<DirectorySnapshot> cancelled = state.GetAsync(cancellation.Token)!;
        Task<DirectorySnapshot> other = state.GetAsync(CancellationToken.None)!;
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        Assert.False(other.IsCompleted);
        DirectorySnapshot snapshot = Snapshot("shared");
        release.SetResult(snapshot);
        Assert.Same(snapshot, await other.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, calls);

        state.Invalidate();
        Assert.Throws<OperationCanceledException>(() => { _ = state.GetAsync(cancellation.Token); });
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task FailedSharedScan_AllowsSuccessfulRetryWithSynchronousLoader()
    {
        var failure = new TaskCompletionSource<DirectorySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        DirectorySnapshot snapshot = Snapshot("retry");
        int calls = 0;
        var state = new DirectorySnapshotCache.SnapshotState(@"C:\failure-test", (_, _) =>
            ++calls == 1 ? failure.Task : Task.FromResult(snapshot));
        Task<DirectorySnapshot> first = state.GetAsync(CancellationToken.None)!;
        Task<DirectorySnapshot> second = state.GetAsync(CancellationToken.None)!;
        Assert.Same(first, second);
        failure.SetException(new IOException("Test scan failed."));
        await Assert.ThrowsAsync<IOException>(() => first);
        await Assert.ThrowsAsync<IOException>(() => second);
        Assert.Same(snapshot, await state.GetAsync(CancellationToken.None)!);
        Assert.Same(snapshot, await state.GetAsync(CancellationToken.None)!);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task LastWatcherLeaving_RetainsActiveStateUntilReadsFinish()
    {
        var release = new TaskCompletionSource<DirectorySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var retired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var state = new DirectorySnapshotCache.SnapshotState(@"C:\retirement-test", (_, _) =>
        {
            calls++;
            return release.Task;
        }, _ => retired.TrySetResult());
        Task<DirectorySnapshot> first = state.GetAsync(CancellationToken.None)!;
        Assert.False(state.RetireWhenIdle());
        Assert.False(retired.Task.IsCompleted);
        release.SetResult(Snapshot("retired"));
        await first.WaitAsync(TimeSpan.FromSeconds(5));
        await retired.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(state.GetAsync(CancellationToken.None));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task NewWatcherBeforeCompletion_QueuesFreshScanAfterUnwatchedChanges()
    {
        var release = new TaskCompletionSource<DirectorySnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        DirectorySnapshot fresh = Snapshot("changed-while-unwatched");
        int calls = 0;
        var state = new DirectorySnapshotCache.SnapshotState(@"C:\rewatch-test", (_, _) =>
            ++calls == 1 ? release.Task : Task.FromResult(fresh));
        Task<DirectorySnapshot> first = state.GetAsync(CancellationToken.None)!;
        Assert.False(state.RetireWhenIdle());
        state.KeepAlive();
        Task<DirectorySnapshot> rewatched = state.GetAsync(CancellationToken.None)!;
        Assert.NotSame(first, rewatched);
        Assert.Equal(1, calls);
        release.SetResult(Snapshot("before-unwatch"));
        await first.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Same(fresh, await rewatched.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Same(fresh, await state.GetAsync(CancellationToken.None)!);
        Assert.Equal(2, calls);
    }

    private static DirectorySnapshot Snapshot(string name) => new(
        @"C:\test", DateTime.UtcNow, [CreateItem(name, FileAttributes.Normal)]);

    [Fact]
    public void CountItems_HonorsHiddenAndSystemVisibility()
    {
        var snapshot = new DirectorySnapshot(
            @"C:\test",
            DateTime.UtcNow,
            [
                CreateItem("visible.txt", FileAttributes.Normal),
                CreateItem("hidden.txt", FileAttributes.Hidden),
                CreateItem("system.txt", FileAttributes.System),
                CreateItem("folder", FileAttributes.Directory),
            ]);

        Assert.Equal(
            new DirectoryItemCount(FileCount: 1, FolderCount: 1),
            snapshot.CountItems(
                showHiddenItems: false,
                showProtectedSystemItems: false));
        Assert.Equal(
            new DirectoryItemCount(FileCount: 2, FolderCount: 1),
            snapshot.CountItems(
                showHiddenItems: true,
                showProtectedSystemItems: false));
        Assert.Equal(
            new DirectoryItemCount(FileCount: 3, FolderCount: 1),
            snapshot.CountItems(
                showHiddenItems: true,
                showProtectedSystemItems: true));
    }

    private static DirectorySnapshotItem CreateItem(
        string name,
        FileAttributes attributes) =>
        new(
            name,
            Path.Combine(@"C:\test", name),
            DateTime.MinValue,
            DateTime.MinValue,
            attributes,
            Length: 0);
}
