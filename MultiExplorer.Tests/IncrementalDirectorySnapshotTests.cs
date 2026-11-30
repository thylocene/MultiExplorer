namespace MultiExplorer.Tests;

public sealed class IncrementalDirectorySnapshotTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("MultiExplorer.Incremental.").FullName;

    [Fact]
    public async Task ChangedEntriesMatchFullScanAndKeepThePreviousSnapshotImmutable()
    {
        await Write("unchanged.txt", "keep");
        await Write("modified.txt", "before");
        await Write("removed.txt", "remove");
        await Write("old.txt", "rename");
        Directory.CreateDirectory(Path.Combine(_root, "folder"));
        DirectorySnapshot before = Scan();
        int fullScans = 0;
        var state = new DirectorySnapshotCache.SnapshotState(_root, (_, _) =>
        {
            fullScans++;
            return Task.FromResult(fullScans == 1 ? before : Scan());
        });
        Assert.Same(before, await state.GetAsync(default)!);
        await Write("modified.txt", "replacement is longer");
        File.SetAttributes(Path.Combine(_root, "modified.txt"), FileAttributes.Hidden | FileAttributes.System);
        File.SetLastWriteTimeUtc(Path.Combine(_root, "modified.txt"), new(2021, 2, 3, 4, 5, 6, DateTimeKind.Utc));
        File.Delete(Path.Combine(_root, "removed.txt"));
        File.Move(Path.Combine(_root, "old.txt"), Path.Combine(_root, "renamed.txt"));
        await Write("文書.txt", "new unicode file");
        state.RecordChanges(Paths("modified.txt", "removed.txt", "old.txt", "renamed.txt", "文書.txt"));

        DirectorySnapshot updated = await state.GetAsync(default)!;

        Assert.Equal(1, fullScans);
        Assert.Equal(before.FullyScannedUtc, updated.FullyScannedUtc);
        EqualContents(Scan(), updated);
        Assert.Contains(before.Items, item => item.Name == "removed.txt");
        Assert.Contains(before.Items, item => item.Name == "old.txt");
        Assert.DoesNotContain(before.Items, item => item.Name == "文書.txt");
        Assert.Same(updated, await state.GetAsync(default)!);
    }

    [Theory]
    [InlineData("burst")]
    [InlineData("case-rename")]
    [InlineData("outside")]
    [InlineData("expired")]
    [InlineData("explicit")]
    [InlineData("failed-read")]
    public async Task UncertainChangesFallBackToFullScan(string reason)
    {
        await Write("before.txt", "original");
        int fullScans = 0;
        var state = new DirectorySnapshotCache.SnapshotState(_root, (_, _) =>
        {
            fullScans++;
            DirectorySnapshot snapshot = Scan();
            if (reason == "expired" && fullScans == 1)
                snapshot = new(_root, DateTime.UtcNow.AddMinutes(-2), snapshot.Items);
            return Task.FromResult(snapshot);
        }, changeLoader: reason == "failed-read"
            ? (_, _, _) => throw new IOException("Injected metadata read failure.") : null);
        await state.GetAsync(default)!;
        await Write("new.txt", "new");
        switch (reason)
        {
            case "burst":
                state.RecordChanges(Enumerable.Range(0, 257).Select(index => Path.Combine(_root, $"entry-{index}" )).ToArray());
                break;
            case "case-rename":
                File.Move(Path.Combine(_root, "before.txt"), Path.Combine(_root, "BEFORE.txt"));
                state.RecordChanges(Paths("before.txt", "BEFORE.txt"));
                break;
            case "outside": state.RecordChanges(Path.Combine(Path.GetDirectoryName(_root)!, "unrelated.txt")); break;
            case "explicit": state.Invalidate(); break;
            default: state.RecordChanges(Paths("new.txt")); break;
        }
        DirectorySnapshot updated = await state.GetAsync(default)!;
        Assert.Equal(2, fullScans);
        EqualContents(Scan(), updated);
    }

    [Fact]
    public async Task ChangesDuringIncrementalReadQueueOneFullFollowUp()
    {
        await Write("first.txt", "initial");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        int fullScans = 0;
        var state = new DirectorySnapshotCache.SnapshotState(_root, (_, _) =>
        {
            Interlocked.Increment(ref fullScans);
            return Task.FromResult(Scan());
        }, changeLoader: (previous, paths, token) =>
        {
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Test did not release metadata read.");
            return DirectorySnapshotChanges.Apply(previous, paths, token);
        });
        await state.GetAsync(default)!;
        await Write("first.txt", "changed");
        state.RecordChanges(Paths("first.txt"));
        Task<DirectorySnapshot> first = state.GetAsync(default)!;
        Task<DirectorySnapshot> followUp;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Write("second.txt", "second");
            state.RecordChanges(Paths("second.txt"));
            followUp = state.GetAsync(default)!;
            await Write("third.txt", "third");
            state.RecordChanges(Paths("third.txt"));
            Assert.Same(followUp, state.GetAsync(default));
            Assert.Equal(1, fullScans);
        }
        finally { release.Set(); }
        await first.WaitAsync(TimeSpan.FromSeconds(5));
        DirectorySnapshot updated = await followUp.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, fullScans);
        EqualContents(Scan(), updated);
    }

    [Fact]
    public async Task WatcherNotificationsUseIncrementalMetadataAndPreserveCounts()
    {
        await Write("existing.txt", "existing");
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using IDisposable watch = DirectorySnapshotCache.Watch(_root, () => changed.TrySetResult());
        DirectorySnapshot before = await DirectorySnapshotCache.GetAsync(_root);
        await Write("added.txt", "added");
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(250); // Allow duplicate native notifications to coalesce.
        DirectorySnapshot updated = await DirectorySnapshotCache.GetAsync(_root);
        Assert.Equal(before.FullyScannedUtc, updated.FullyScannedUtc);
        Assert.Equal(new DirectoryItemCount(2, 0), updated.CountItems(true, true));
        EqualContents(Scan(), updated);
    }

    [Fact]
    public async Task StartingAWatcherReconcilesChangesMadeWhileUnwatched()
    {
        await Write("before.txt", "before");
        await DirectorySnapshotCache.GetAsync(_root);
        await Write("unwatched.txt", "new");
        using IDisposable watch = DirectorySnapshotCache.Watch(_root, () => { });
        EqualContents(Scan(), await DirectorySnapshotCache.GetAsync(_root));
    }

    [Fact]
    public async Task RemovingTheObservedFolderCannotLeaveAnApparentlyCurrentSnapshot()
    {
        await Write("file.txt", "old");
        var state = new DirectorySnapshotCache.SnapshotState(_root);
        await state.GetAsync(default)!;
        Directory.Delete(_root, recursive: true);
        state.RecordChanges(Paths("file.txt"));
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => state.GetAsync(default)!);
        Assert.Null(state.CurrentSnapshot);
        Directory.CreateDirectory(_root);
        await Write("replacement.txt", "replacement");
        EqualContents(Scan(), await state.GetAsync(default)!);
    }

    private Task Write(string name, string contents) => File.WriteAllTextAsync(Path.Combine(_root, name), contents);
    private string[] Paths(params string[] names) => names.Select(name => Path.Combine(_root, name)).ToArray();
    private DirectorySnapshot Scan() => DirectorySnapshotCache.LoadSnapshot(_root, default);
    private static void EqualContents(DirectorySnapshot expected, DirectorySnapshot actual) =>
        Assert.Equal(expected.Items.OrderBy(item => item.Name, StringComparer.Ordinal),
            actual.Items.OrderBy(item => item.Name, StringComparer.Ordinal));

    public void Dispose()
    {
        DirectorySnapshotCache.Invalidate(_root);
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
