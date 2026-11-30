extern alias OperationHost;
using System.Diagnostics;
using Host = OperationHost::MultiExplorer;

namespace MultiExplorer.Tests;

[Collection("OperationManager")]
public sealed class MixedCopyTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("MultiExplorer.MixedCopy.").FullName;
    private readonly string? _previousStore = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);

    public MixedCopyTests() => Environment.SetEnvironmentVariable(
        FileOperationStore.DirectoryOverrideEnvironmentVariable, Path.Combine(_root, "operations"));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OrdinaryNeighboursStayFastAndSpecialSubtreesRetainContentsAndMetadata(bool directory)
    {
        string source = Folder("source"), destination = Folder("destination");
        await File.WriteAllTextAsync(Path.Combine(source, "ordinary.txt"), "ordinary payload");
        string special = directory ? Directory.CreateDirectory(Path.Combine(source, "special")).FullName
            : Path.Combine(source, "special.txt");
        if (directory) await NtfsCompressionTests.CompressAsync(special);
        string specialFile = directory ? Path.Combine(special, "child.txt") : special;
        await File.WriteAllTextAsync(specialFile, new string('x', 8192));
        if (directory)
        {
            Directory.CreateDirectory(Path.Combine(special, "empty"));
        }
        else await NtfsCompressionTests.CompressAsync(special);
        DateTime stamp = new(2022, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(specialFile, stamp);
        Directory.SetLastWriteTimeUtc(source, stamp);
        Host.FileOperationRequest request = Request([source], destination);
        Host.CopyPlan plan = await Host.CopyPreflight.ScanAsync(request, _ => { }, default);
        Assert.True(plan.RequiresShellCopy);
        Assert.True(Host.FastFileOperation.CanExecute(request, plan));
        Assert.Single(plan.ShellItems);
        var state = new Host.FileOperationState { Id = request.Id, Kind = request.Kind };
        var snapshots = new List<(Host.FileOperationStatus Status, int Items, ulong Bytes)>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        await Host.FastFileOperation.CopyAsync(request, plan, Host.CopyConflictChoice.Ask, state,
            timeout.Token, value => snapshots.Add((value.Status, value.CompletedItems, value.BytesCompleted)));

        string target = Path.Combine(destination, "source");
        string copiedSpecial = Path.Combine(target, directory ? @"special\child.txt" : "special.txt");
        Assert.Equal("ordinary payload", await File.ReadAllTextAsync(Path.Combine(target, "ordinary.txt")));
        Assert.Equal(await File.ReadAllTextAsync(specialFile), await File.ReadAllTextAsync(copiedSpecial));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(copiedSpecial));
        Assert.Equal(stamp, Directory.GetLastWriteTimeUtc(target));
        if (directory)
        {
            Assert.True(Directory.Exists(Path.Combine(target, "special", "empty")));
        }
        Assert.True(state.UsedFastCopy);
        Assert.Equal(1, state.FastCopyFiles);
        Assert.Equal(directory ? 3 : 1, state.ShellCopyItems);
        Assert.True(state.ByteProgressIsEstimated);
        Assert.Equal(Host.FileOperationStatus.Completed, state.Status);
        Assert.Equal(plan.Metrics.ItemCount, state.CompletedItems);
        Assert.Equal(plan.Metrics.TotalBytes, state.BytesCompleted);
        Assert.Equal(state.TotalWork, state.WorkCompleted);
        Assert.Single(snapshots.Where(static item => item.Status == Host.FileOperationStatus.Completed));
        Assert.All(snapshots.Zip(snapshots.Skip(1)), pair =>
        {
            Assert.True(pair.First.Items <= pair.Second.Items);
            Assert.True(pair.First.Bytes <= pair.Second.Bytes);
        });
    }

    [Theory]
    [InlineData("Replace")]
    [InlineData("Skip")]
    [InlineData("KeepBoth")]
    public async Task OneReviewPreservesReplaceSkipAndKeepBothForBothEngines(string decision)
    {
        string source = Folder("source"), destination = Folder("destination");
        foreach (string name in new[] { "ordinary.txt", "special.txt" })
        {
            await File.WriteAllTextAsync(Path.Combine(source, name), "new " + name);
            await File.WriteAllTextAsync(Path.Combine(destination, name), "old " + name);
        }
        await File.WriteAllTextAsync(Path.Combine(source, "new.txt"), "uncontested");
        await NtfsCompressionTests.CompressAsync(Path.Combine(source, "special.txt"));
        Host.FileOperationRequest request = Request(Directory.GetFiles(source), destination);
        Host.CopyPlan plan = await Host.CopyPreflight.ScanAsync(request, _ => { }, default);
        Assert.Equal(2, plan.Conflicts);
        Assert.True(Host.FastFileOperation.CanExecute(request, plan));
        Host.CopyConflictChoice choice = decision switch
        {
            "Replace" => Host.CopyConflictChoice.Replace,
            "Skip" => Host.CopyConflictChoice.Skip,
            _ => Host.CopyConflictChoice.ChoosePerFile,
        };
        if (decision == "KeepBoth")
        {
            var review = new Host.CopyConflictSelection(plan);
            review.SelectAll(source: true, selected: true);
            review.SelectAll(source: false, selected: true);
            plan = review.CreatePlan();
        }
        var state = new Host.FileOperationState { Id = request.Id, Kind = request.Kind };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await Host.FastFileOperation.CopyAsync(request, plan, choice, state, timeout.Token, _ => { });
        foreach (string name in new[] { "ordinary.txt", "special.txt" })
        {
            Assert.Equal((decision == "Replace" ? "new " : "old ") + name,
                await File.ReadAllTextAsync(Path.Combine(destination, name)));
            if (decision == "KeepBoth")
                Assert.Equal("new " + name, await File.ReadAllTextAsync(Path.Combine(destination,
                    Path.GetFileNameWithoutExtension(name) + " (2).txt")));
            Assert.Equal("new " + name, await File.ReadAllTextAsync(Path.Combine(source, name)));
        }
        Assert.Equal("uncontested", await File.ReadAllTextAsync(Path.Combine(destination, "new.txt")));
        Assert.Equal(Host.FileOperationStatus.Completed, state.Status);
        Assert.Equal(plan.GetMetrics(choice).ItemCount, state.CompletedItems);
        Assert.Equal(decision == "Skip" ? 0 : 1, state.ShellCopyItems);
        Assert.Equal(decision == "Skip" ? 1 : 2, state.FastCopyFiles);
    }

    [Fact]
    public async Task DirectoryStreamsKeepTheEstablishedWholeShellPolicy()
    {
        string source = Folder("source"), destination = Folder("destination");
        await File.WriteAllTextAsync(Path.Combine(source, "ordinary.txt"), "ordinary");
        string special = Directory.CreateDirectory(Path.Combine(source, "special")).FullName;
        await File.WriteAllTextAsync(special + ":metadata", "directory stream");
        Host.CopyPlan plan = await Host.CopyPreflight.ScanAsync(Request([source], destination), _ => { }, default);
        Assert.True(plan.RequiresShellCopy);
        Assert.True(plan.RequiresWholeShellCopy);
        Assert.False(Host.FastFileOperation.CanExecute(Request([source], destination), plan));
        Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReviewCanSelectIndividualDescendantsInsideASpecialSubtree(bool keepBoth)
    {
        string source = Folder("source"), destination = Folder("destination");
        string special = Directory.CreateDirectory(Path.Combine(source, "special")).FullName;
        await NtfsCompressionTests.CompressAsync(special);
        await File.WriteAllTextAsync(Path.Combine(source, "ordinary.txt"), "ordinary");
        await File.WriteAllTextAsync(Path.Combine(special, "new.txt"), "new child");
        await File.WriteAllTextAsync(Path.Combine(special, "same.txt"), "replacement");
        string target = Directory.CreateDirectory(Path.Combine(destination, "source", "special")).FullName;
        await File.WriteAllTextAsync(Path.Combine(target, "same.txt"), "original");
        Host.FileOperationRequest request = Request([source], destination);
        Host.CopyPlan plan = await Host.CopyPreflight.ScanAsync(request, _ => { }, default);
        Assert.Single(plan.ShellItems);
        Assert.True(Host.FastFileOperation.CanExecute(request, plan));
        Host.CopyConflictChoice choice = Host.CopyConflictChoice.Skip;
        if (keepBoth)
        {
            var review = new Host.CopyConflictSelection(plan);
            review.SelectAll(source: true, selected: true);
            review.SelectAll(source: false, selected: true);
            plan = review.CreatePlan();
            choice = Host.CopyConflictChoice.ChoosePerFile;
        }
        var state = new Host.FileOperationState { Id = request.Id, Kind = request.Kind };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await Host.FastFileOperation.CopyAsync(request, plan, choice, state, timeout.Token, _ => { });
        Assert.Equal("original", await File.ReadAllTextAsync(Path.Combine(target, "same.txt")));
        Assert.Equal("new child", await File.ReadAllTextAsync(Path.Combine(target, "new.txt")));
        if (keepBoth)
            Assert.Equal("replacement", await File.ReadAllTextAsync(Path.Combine(target, "same (2).txt")));
        Assert.Equal("ordinary", await File.ReadAllTextAsync(Path.Combine(destination, "source", "ordinary.txt")));
        Assert.Equal(Host.FileOperationStatus.Completed, state.Status);
        Assert.Equal(1, state.FastCopyFiles);
        Assert.Equal(keepBoth ? 2 : 1, state.ShellCopyItems);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationAndFailureObserveEveryWorkerAndDoNotFinishParentEarly(bool fail)
    {
        string source = Folder("source"), destination = Folder("destination");
        await File.WriteAllTextAsync(Path.Combine(source, "ordinary.txt"), "ordinary payload");
        string special = Path.Combine(source, "special.txt");
        await File.WriteAllTextAsync(special, "special payload");
        await NtfsCompressionTests.CompressAsync(special);
        Host.FileOperationRequest request = Request([source], destination);
        Host.CopyPlan plan = await Host.CopyPreflight.ScanAsync(request, _ => { }, default);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishedDirectories = new System.Collections.Concurrent.ConcurrentBag<string>();
        int callbacks = 0;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var state = new Host.FileOperationState { Id = request.Id, Kind = request.Kind };
        Task copy = Host.FastFileOperation.CopyAsync(request, plan, Host.CopyConflictChoice.Ask, state,
            cancellation.Token, _ => Interlocked.Increment(ref callbacks),
            (metadata, _) => { finishedDirectories.Add(metadata.Path); return Task.CompletedTask; },
            async (_, _, token) =>
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(token);
                throw new IOException("Simulated special-item failure.");
            });
        await entered.Task.WaitAsync(cancellation.Token);
        if (fail)
        {
            release.TrySetResult();
            await Assert.ThrowsAsync<IOException>(() => copy);
        }
        else
        {
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => copy);
        }
        Assert.Empty(finishedDirectories);
        Assert.NotEqual(Host.FileOperationStatus.Completed, state.Status);
        int finalCallbacks = Volatile.Read(ref callbacks);
        await Task.Delay(175);
        Assert.Equal(finalCallbacks, Volatile.Read(ref callbacks));
        Assert.False(File.Exists(Path.Combine(destination, "source", "special.txt")));
    }

    [Fact]
    public async Task FailedShellResultRetainsItsWindowsErrorWithoutCompletingTheOperation()
    {
        string source = Folder("source"), destination = Folder("destination");
        await File.WriteAllTextAsync(Path.Combine(source, "ordinary.txt"), "ordinary");
        string special = Path.Combine(source, "special.txt");
        await File.WriteAllTextAsync(special, "special");
        await NtfsCompressionTests.CompressAsync(special);
        Host.FileOperationRequest request = Request([source], destination);
        Host.CopyPlan plan = await Host.CopyPreflight.ScanAsync(request, _ => { }, default);
        var state = new Host.FileOperationState { Id = request.Id, Kind = request.Kind };
        const int accessDenied = unchecked((int)0x80070005);
        IOException error = await Assert.ThrowsAsync<IOException>(() => Host.FastFileOperation.CopyAsync(
            request, plan, Host.CopyConflictChoice.Ask, state, publishState: _ => { },
            copyShellBatchAsync: (_, _, _) => Task.FromResult(new Host.FileOperationState
            {
                Status = Host.FileOperationStatus.Failed, Result = accessDenied, Error = "Access denied.",
            })));
        Assert.Equal(accessDenied, error.HResult);
        Assert.NotEqual(Host.FileOperationStatus.Completed, state.Status);
        Assert.False(File.Exists(Path.Combine(destination, "source", "special.txt")));
    }

    [Fact]
    public async Task SpecialSubfolderMergeUsesTheAlreadyApprovedReplacementPolicy()
    {
        string source = Folder("source"), destination = Folder("destination");
        await File.WriteAllTextAsync(Path.Combine(source, "ordinary.txt"), "ordinary");
        string special = Directory.CreateDirectory(Path.Combine(source, "special")).FullName;
        await NtfsCompressionTests.CompressAsync(special);
        await File.WriteAllTextAsync(Path.Combine(special, "same.txt"), "replacement");
        string target = Directory.CreateDirectory(Path.Combine(destination, "source", "special")).FullName;
        await File.WriteAllTextAsync(Path.Combine(target, "same.txt"), "original");
        Host.FileOperationRequest request = Request([source], destination);
        Host.CopyPlan plan = await Host.CopyPreflight.ScanAsync(request, _ => { }, default);
        Assert.Single(plan.ConflictItems);
        Assert.True(Host.FastFileOperation.CanExecute(request, plan));
        var state = new Host.FileOperationState { Id = request.Id, Kind = request.Kind };
        bool checkedPolicy = false;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await Host.FastFileOperation.CopyAsync(request, plan, Host.CopyConflictChoice.Replace, state,
            timeout.Token, _ => { }, copyShellBatchAsync: async (batch, publish, token) =>
            {
                Assert.All(batch.Items, item => Assert.True(item.ReplaceExisting));
                checkedPolicy = true;
                return await batch.ExecuteAsync(publish, token);
            });
        Assert.True(checkedPolicy);
        Assert.Equal("replacement", await File.ReadAllTextAsync(Path.Combine(target, "same.txt")));
        Assert.Equal(Host.FileOperationStatus.Completed, state.Status);
        Assert.Equal(1, state.FastCopyFiles);
        Assert.Equal(2, state.ShellCopyItems);
    }

    [Fact]
    public async Task MultipleBoundedShellBatchesKeepOneMonotonicCombinedOperation()
    {
        string special = Folder("special"), ordinary = Folder("ordinary"), destination = Folder("destination");
        await NtfsCompressionTests.CompressAsync(special);
        for (int index = 0; index < 80; index++)
            await File.WriteAllTextAsync(Path.Combine(special, $"special-{index:D3}.txt"), $"payload {index}");
        string plain = Path.Combine(ordinary, "plain.txt");
        await File.WriteAllTextAsync(plain, "ordinary payload");
        Host.FileOperationRequest request = Request([.. Directory.GetFiles(special), plain], destination);
        Host.CopyPlan plan = await Host.CopyPreflight.ScanAsync(request, _ => { }, default);
        Assert.Equal(80, plan.ShellItems.Count);
        Assert.True(Host.FastFileOperation.CanExecute(request, plan));
        var state = new Host.FileOperationState { Id = request.Id, Kind = request.Kind };
        var samples = new List<(int Items, ulong Bytes, Host.FileOperationStatus Status)>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await Host.FastFileOperation.CopyAsync(request, plan, Host.CopyConflictChoice.Ask, state,
            timeout.Token, value => samples.Add((value.CompletedItems, value.BytesCompleted, value.Status)));
        Assert.Equal(80, state.ShellCopyItems);
        Assert.Equal(1, state.FastCopyFiles);
        Assert.Equal(81, state.CompletedItems);
        Assert.Equal(plan.Metrics.TotalBytes, state.BytesCompleted);
        for (int index = 0; index < 80; index++)
            Assert.Equal($"payload {index}", await File.ReadAllTextAsync(Path.Combine(destination, $"special-{index:D3}.txt")));
        Assert.Single(samples.Where(static sample => sample.Status == Host.FileOperationStatus.Completed));
        Assert.All(samples.Zip(samples.Skip(1)), pair =>
        {
            Assert.True(pair.First.Items <= pair.Second.Items);
            Assert.True(pair.First.Bytes <= pair.Second.Bytes);
        });
    }

    [Fact]
    public async Task ActualHelperRoutesAMixedTreeAndPersistsTheCombinedDiagnostics()
    {
        string source = Folder("source"), destination = Folder("destination");
        await File.WriteAllTextAsync(Path.Combine(source, "ordinary.txt"), "ordinary");
        string special = Path.Combine(source, "special.txt");
        await File.WriteAllTextAsync(special, "special");
        await NtfsCompressionTests.CompressAsync(special);
        Host.FileOperationRequest request = Request([source], destination);
        Host.FileOperationStore.WriteRequest(request);
        using Process process = Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(AppContext.BaseDirectory, "MultiExplorer.OperationHost.exe"),
            UseShellExecute = false, CreateNoWindow = true,
            ArgumentList = { "--request", Host.FileOperationStore.RequestPath(request.Id) },
        })!;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await process.WaitForExitAsync(timeout.Token);
            Assert.Equal(0, process.ExitCode);
            FileOperationState state = FileOperationStore.TryReadState(FileOperationStore.StatePath(request.Id))!;
            Assert.NotNull(state);
            Assert.Equal(FileOperationStatus.Completed, state.Status);
            Assert.True(state.UsedFastCopy);
            Assert.Equal(1, state.FastCopyFiles);
            Assert.Equal(1, state.ShellCopyItems);
            Assert.Equal(3, state.CompletedItems);
            Assert.True(state.CopyPreparationMilliseconds > 0);
            Assert.True(state.CopyTransferMilliseconds > 0);
            Assert.True(state.CopyFinalizationMilliseconds >= 0);
            Assert.Equal("ordinary", await File.ReadAllTextAsync(Path.Combine(destination, "source", "ordinary.txt")));
            Assert.Equal("special", await File.ReadAllTextAsync(Path.Combine(destination, "source", "special.txt")));
        }
        finally
        {
            if (!process.HasExited)
            {
                FileOperationStore.RequestCancellation(request.Id);
                try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (TimeoutException)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync();
                }
            }
        }
    }

    [Fact]
    public async Task NewSpecialItemAfterScanningFailsWithoutRetryingThePartiallyWrittenBatch()
    {
        string source = Folder("source"), destination = Folder("destination");
        string file = Path.Combine(source, "changed.txt");
        await File.WriteAllTextAsync(file, "payload");
        Host.FileOperationRequest request = Request([source], destination);
        Host.CopyPlan plan = await Host.CopyPreflight.ScanAsync(request, _ => { }, default);
        await NtfsCompressionTests.CompressAsync(file);
        var state = new Host.FileOperationState { Id = request.Id, Kind = request.Kind };
        await Assert.ThrowsAsync<IOException>(() => Host.FastFileOperation.CopyAsync(request, plan,
            Host.CopyConflictChoice.Ask, state, publishState: _ => { }));
        Assert.Equal(0, state.ShellCopyItems);
        Assert.False(File.Exists(Path.Combine(destination, "source", "changed.txt")));
    }

    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
    private static Host.FileOperationRequest Request(string[] sources, string destination) => new()
    {
        Id = Guid.NewGuid(), Kind = Host.FileOperationKind.Copy, Sources = sources,
        Destination = destination, UseFastLocalCopy = true, CreatedUtc = DateTime.UtcNow,
    };

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, _previousStore);
        Directory.Delete(_root, recursive: true);
    }
}
