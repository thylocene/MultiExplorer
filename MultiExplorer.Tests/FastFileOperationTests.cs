extern alias OperationHost;
using System.Security.Cryptography;
using Host = OperationHost::MultiExplorer;

namespace MultiExplorer.Tests;

[Collection("OperationManager")]
public sealed class FastFileOperationTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
        "MultiExplorer.FastCopy.Tests", Guid.NewGuid().ToString("N"))).FullName;
    private readonly string? _previousStore = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);

    public FastFileOperationTests() => Environment.SetEnvironmentVariable(
        FileOperationStore.DirectoryOverrideEnvironmentVariable, Path.Combine(_root, "operations"));

    [Fact]
    public async Task Copy_PreservesContentsAlternateStreamsAttributesAndFolderTimesAsync()
    {
        string source = CreateDirectory("source");
        string destination = CreateDirectory("destination");
        Directory.CreateDirectory(Path.Combine(source, "nested", "empty"));
        string file = Path.Combine(source, "sample.bin");
        byte[] data = new byte[48 * 1024];
        new Random(42).NextBytes(data);
        await File.WriteAllBytesAsync(file, data);
        await File.WriteAllTextAsync(file + ":copy-test", "alternate stream content");
        await File.WriteAllTextAsync(Path.Combine(source, "nested", "child.txt"), "nested content");
        DateTime created = new(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        DateTime modified = new(2021, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        File.SetCreationTimeUtc(file, created);
        File.SetLastWriteTimeUtc(file, modified);
        File.SetAttributes(file, FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.Archive);
        Directory.SetCreationTimeUtc(source, created);
        Directory.SetLastWriteTimeUtc(source, modified);
        File.SetAttributes(source, FileAttributes.Directory | FileAttributes.Hidden);
        Host.FileOperationRequest request = Request([source], destination);
        Host.CopyPlan plan = await ScanAsync(request);
        Assert.True(Host.FastFileOperation.CanExecute(request, plan));
        var state = new Host.FileOperationState { Id = request.Id, Kind = request.Kind };
        var snapshots = new List<(ulong Bytes, ulong Work, int Items)>();

        await Host.FastFileOperation.CopyAsync(request, plan, Host.CopyConflictChoice.Ask, state,
            publishState: value => snapshots.Add((value.BytesCompleted, value.WorkCompleted, value.CompletedItems)));

        string target = Path.Combine(destination, "source", "sample.bin");
        Assert.Equal(SHA256.HashData(data), SHA256.HashData(await File.ReadAllBytesAsync(target)));
        Assert.Equal("alternate stream content", await File.ReadAllTextAsync(target + ":copy-test"));
        Assert.Equal(File.GetAttributes(file), File.GetAttributes(target));
        Assert.Equal(created, File.GetCreationTimeUtc(target));
        Assert.Equal(modified, File.GetLastWriteTimeUtc(target));
        Assert.Equal(created, Directory.GetCreationTimeUtc(Path.GetDirectoryName(target)!));
        Assert.Equal(modified, Directory.GetLastWriteTimeUtc(Path.GetDirectoryName(target)!));
        Assert.True(Directory.Exists(Path.Combine(destination, "source", "nested", "empty")));
        Assert.Equal("nested content", await File.ReadAllTextAsync(Path.Combine(destination, "source", "nested", "child.txt")));
        Assert.Equal(Host.FileOperationStatus.Completed, state.Status);
        Assert.True(state.UsedFastCopy);
        Assert.False(state.ByteProgressIsEstimated);
        Assert.Equal(plan.Metrics.ItemCount, state.CompletedItems);
        Assert.Equal(plan.Metrics.TotalBytes, state.BytesCompleted);
        Assert.Equal(state.TotalWork, state.WorkCompleted);
        Assert.All(snapshots.Zip(snapshots.Skip(1)), pair =>
        {
            Assert.True(pair.First.Bytes <= pair.Second.Bytes);
            Assert.True(pair.First.Work <= pair.Second.Work);
            Assert.True(pair.First.Items <= pair.Second.Items);
        });
    }

    [Fact]
    public async Task MixedSmallAndLargeFiles_PreserveContentsMetadataAndCompletionCountsAsync()
    {
        string source = CreateDirectory("source");
        string destination = CreateDirectory("destination");
        var random = new Random(42);
        byte[] smallData = new byte[16 * 1024];
        for (int index = 0; index < 128; index++)
        {
            string folder = Directory.CreateDirectory(Path.Combine(source, $"group-{index % 8}")).FullName;
            Directory.CreateDirectory(Path.Combine(folder, "empty"));
            random.NextBytes(smallData);
            await File.WriteAllBytesAsync(Path.Combine(folder, $"small-{index:D3}.bin"), smallData);
        }
        // More files than either concurrency limit exercises queueing while
        // large transfers and small files share the same copy pipeline.
        byte[] block = new byte[1024 * 1024];
        for (int index = 0; index < 8; index++)
        {
            random.NextBytes(block);
            await using var stream = new FileStream(Path.Combine(source, $"large-{index}.bin"),
                FileMode.CreateNew, FileAccess.Write, FileShare.None, block.Length, FileOptions.Asynchronous);
            for (int part = 0; part < 33; part++) await stream.WriteAsync(block);
        }
        DateTime modified = new(2022, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        string[] files = Directory.GetFiles(source, "*", SearchOption.AllDirectories);
        string[] folders = [.. Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories), source];
        foreach (string file in files) File.SetLastWriteTimeUtc(file, modified);
        foreach (string folder in folders) Directory.SetLastWriteTimeUtc(folder, modified);
        Host.FileOperationRequest request = Request([source], destination);
        Host.CopyPlan plan = await ScanAsync(request);
        Assert.True(Host.FastFileOperation.CanExecute(request, plan));
        var state = new Host.FileOperationState { Id = request.Id, Kind = request.Kind };
        var snapshots = new List<(ulong Bytes, ulong Work, int Items)>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));

        await Host.FastFileOperation.CopyAsync(request, plan, Host.CopyConflictChoice.Ask, state,
            timeout.Token, value => snapshots.Add((value.BytesCompleted, value.WorkCompleted, value.CompletedItems)));

        string target = Path.Combine(destination, "source");
        Assert.Equal(files.Length, Directory.GetFiles(target, "*", SearchOption.AllDirectories).Length);
        Assert.Equal(folders.Length - 1, Directory.GetDirectories(target, "*", SearchOption.AllDirectories).Length);
        foreach (string file in files)
        {
            string copied = Path.Combine(target, Path.GetRelativePath(source, file));
            await using var input = File.OpenRead(file);
            await using var output = File.OpenRead(copied);
            Assert.Equal(input.Length, output.Length);
            Assert.Equal(await SHA256.HashDataAsync(input, timeout.Token),
                await SHA256.HashDataAsync(output, timeout.Token));
            Assert.Equal(modified, File.GetLastWriteTimeUtc(copied));
        }
        foreach (string folder in folders)
            Assert.Equal(modified, Directory.GetLastWriteTimeUtc(Path.Combine(target, Path.GetRelativePath(source, folder))));
        Assert.True(state.UsedFastCopy);
        Assert.Equal(Host.FileOperationStatus.Completed, state.Status);
        Assert.Equal(plan.Metrics.ItemCount, state.CompletedItems);
        Assert.Equal(plan.Metrics.TotalBytes, state.BytesCompleted);
        Assert.Equal(state.TotalWork, state.WorkCompleted);
        Assert.All(snapshots.Zip(snapshots.Skip(1)), pair =>
        {
            Assert.True(pair.First.Bytes <= pair.Second.Bytes);
            Assert.True(pair.First.Work <= pair.Second.Work);
            Assert.True(pair.First.Items <= pair.Second.Items);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PausedCopy_ResumesOrCancelsWithoutWritingWhilePausedAsync(bool cancel)
    {
        string source = CreateDirectory("source");
        string destination = CreateDirectory("destination");
        await File.WriteAllTextAsync(Path.Combine(source, "sample.txt"), "content");
        Host.FileOperationRequest request = Request([source], destination);
        Host.CopyPlan plan = await ScanAsync(request);
        FileOperationStore.RequestPause(request.Id);
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var state = new Host.FileOperationState { Id = request.Id, Kind = request.Kind };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        Task copy = Host.FastFileOperation.CopyAsync(request, plan, Host.CopyConflictChoice.Ask, state,
            timeout.Token, snapshot => { if (snapshot.Status == Host.FileOperationStatus.Paused) paused.TrySetResult(); });
        await paused.Task.WaitAsync(timeout.Token);
        Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
        Assert.False(copy.IsCompleted);
        if (cancel)
        {
            FileOperationStore.RequestCancellation(request.Id);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => copy.WaitAsync(timeout.Token));
            Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
        }
        else
        {
            FileOperationStore.RequestResume(request.Id);
            await copy.WaitAsync(timeout.Token);
            Assert.Equal("content", await File.ReadAllTextAsync(Path.Combine(destination, "source", "sample.txt")));
            Assert.Equal(Host.FileOperationStatus.Completed, state.Status);
        }
    }

    [Fact]
    public async Task FolderCompletion_ReportsRemainingWorkAndWaitsForAllDescendantsAsync()
    {
        string source = CreateDirectory("source");
        string destination = CreateDirectory("destination");
        Directory.CreateDirectory(Path.Combine(source, "nested", "empty"));
        await File.WriteAllTextAsync(Path.Combine(source, "root.txt"), "root content");
        await File.WriteAllTextAsync(Path.Combine(source, "nested", "child.txt"), "child content");
        DateTime modified = new(2022, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        foreach (string directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories).Append(source))
            Directory.SetLastWriteTimeUtc(directory, modified);
        Host.FileOperationRequest request = Request([source], destination);
        Host.CopyPlan plan = await ScanAsync(request);
        var state = new Host.FileOperationState { Id = request.Id, Kind = request.Kind };
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finalized = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        Task copy = Host.FastFileOperation.CopyAsync(request, plan, Host.CopyConflictChoice.Ask, state,
            timeout.Token, snapshot =>
            {
                if (snapshot.Phase == Host.FileOperationPhase.Finalizing) finishing.TrySetResult();
            }, async (metadata, token) =>
            {
                await release.Task.WaitAsync(token);
                Host.NativeFileCopy.PreserveDirectoryMetadata(metadata.Path, metadata.CreatedUtc,
                    metadata.AccessedUtc, metadata.ModifiedUtc, metadata.Attributes);
                finalized.Enqueue(metadata.Path);
            });
        try
        {
            await finishing.Task.WaitAsync(timeout.Token);
            Assert.False(copy.IsCompleted);
            Assert.Equal(state.TotalBytes, state.BytesCompleted);
            Assert.Equal(2, state.CompletedItems); // Only the two files are complete.
            Assert.Equal(3, Host.OperationProgressMath.GetRemainingItemCount(state));
            Assert.Empty(finalized);
        }
        finally
        {
            release.TrySetResult();
            await copy.WaitAsync(timeout.Token);
        }
        string target = Path.Combine(destination, "source");
        Assert.Equal(new[] { Path.Combine(target, "nested", "empty"), Path.Combine(target, "nested"), target }, finalized);
        foreach (string directory in finalized) Assert.Equal(modified, Directory.GetLastWriteTimeUtc(directory));
        Assert.Equal(state.TotalItems, state.CompletedItems);
        Assert.Equal(Host.FileOperationStatus.Completed, state.Status);
    }

    [Fact]
    public async Task CancellationDuringFolderCompletion_StopsAllWorkersWithoutPublishingSuccessAsync()
    {
        string source = CreateDirectory("source");
        string destination = CreateDirectory("destination");
        await File.WriteAllTextAsync(Path.Combine(source, "sample.txt"), "content");
        Host.FileOperationRequest request = Request([source], destination);
        Host.CopyPlan plan = await ScanAsync(request);
        var state = new Host.FileOperationState { Id = request.Id, Kind = request.Kind };
        var finishing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var neverReleased = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int publications = 0, completed = 0;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        Task copy = Host.FastFileOperation.CopyAsync(request, plan, Host.CopyConflictChoice.Ask, state,
            timeout.Token, snapshot =>
            {
                Interlocked.Increment(ref publications);
                if (snapshot.Status == Host.FileOperationStatus.Completed) Interlocked.Increment(ref completed);
                if (snapshot.Phase == Host.FileOperationPhase.Finalizing) finishing.TrySetResult();
                if (snapshot.Status == Host.FileOperationStatus.Paused) paused.TrySetResult();
            }, async (_, token) => await neverReleased.Task.WaitAsync(token));
        await finishing.Task.WaitAsync(timeout.Token);
        Assert.Equal(1, Host.OperationProgressMath.GetRemainingItemCount(state));
        FileOperationStore.RequestPause(request.Id);
        await paused.Task.WaitAsync(timeout.Token);
        FileOperationStore.RequestCancellation(request.Id);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => copy.WaitAsync(timeout.Token));
        int finishedPublications = publications;
        await Task.Delay(200, timeout.Token);
        Assert.Equal(finishedPublications, publications);
        Assert.Equal(0, completed);
        Assert.Equal("content", await File.ReadAllTextAsync(Path.Combine(destination, "source", "sample.txt")));
    }

    [Fact]
    public async Task FolderCompletionFailure_CancelsThePipelineAndReportsTheFolderAsync()
    {
        string source = CreateDirectory("source");
        string destination = CreateDirectory("destination");
        for (int index = 0; index < 12; index++) Directory.CreateDirectory(Path.Combine(source, $"child-{index}"));
        Host.FileOperationRequest request = Request([source], destination);
        Host.CopyPlan plan = await ScanAsync(request);
        var state = new Host.FileOperationState { Id = request.Id, Kind = request.Kind };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        IOException failure = await Assert.ThrowsAsync<IOException>(() => Host.FastFileOperation.CopyAsync(
            request, plan, Host.CopyConflictChoice.Ask, state, timeout.Token,
            preserveDirectoryMetadataAsync: (_, _) => Task.FromException(new IOException("Injected metadata failure"))));
        Assert.Contains("Could not finish the destination folder", failure.Message);
        Assert.Contains(Path.Combine(destination, "source"), failure.Message);
        Assert.Contains("Injected metadata failure", failure.Message);
        Assert.NotEqual(Host.FileOperationStatus.Completed, state.Status);
    }

    [Fact]
    public async Task NewDestinationCollision_FailsWithoutOverwritingOrLeavingWorkersRunningAsync()
    {
        string source = CreateDirectory("source");
        string destination = CreateDirectory("destination");
        for (int index = 0; index < 600; index++)
            await File.WriteAllTextAsync(Path.Combine(source, $"{index:D4}.txt"), "source content");
        Host.FileOperationRequest request = Request([source], destination);
        Host.CopyPlan plan = await ScanAsync(request);
        string target = Path.Combine(destination, "source");
        Directory.CreateDirectory(target);
        // Occupy every target so the failure does not depend on enumeration order.
        foreach (string file in Directory.EnumerateFiles(source))
            await File.WriteAllTextAsync(Path.Combine(target, Path.GetFileName(file)), "new destination content");
        var state = new Host.FileOperationState { Id = request.Id, Kind = request.Kind };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        int writes = 0;
        IOException failure = await Assert.ThrowsAsync<IOException>(() => Host.FastFileOperation.CopyAsync(
            request, plan, Host.CopyConflictChoice.Ask, state, timeout.Token, _ => Interlocked.Increment(ref writes)));
        Assert.Contains("Could not copy", failure.Message);
        int completedWrites = writes;
        await Task.Delay(200, timeout.Token);
        Assert.Equal(completedWrites, writes);
        foreach (string file in Directory.EnumerateFiles(target))
            Assert.Equal("new destination content", await File.ReadAllTextAsync(file));
    }

    [Fact]
    public async Task ReplaceAndSkip_RespectPreflightDecisionsAsync()
    {
        string source = CreateDirectory("source");
        await File.WriteAllTextAsync(Path.Combine(source, "existing.txt"), "new content");
        await File.WriteAllTextAsync(Path.Combine(source, "unique.txt"), "unique content");
        foreach (Host.CopyConflictChoice choice in new[] { Host.CopyConflictChoice.Replace, Host.CopyConflictChoice.Skip })
        {
            string destination = CreateDirectory(choice.ToString());
            Directory.CreateDirectory(Path.Combine(destination, "source"));
            string target = Path.Combine(destination, "source", "existing.txt");
            await File.WriteAllTextAsync(target, "old content");
            Host.FileOperationRequest request = Request([source], destination);
            Host.CopyPlan plan = await ScanAsync(request);
            Assert.True(Host.FastFileOperation.CanExecute(request, plan));
            var state = new Host.FileOperationState { Id = request.Id, Kind = request.Kind };
            await Host.FastFileOperation.CopyAsync(request, plan, choice, state);
            Assert.Equal(choice == Host.CopyConflictChoice.Replace ? "new content" : "old content",
                await File.ReadAllTextAsync(target));
            Assert.Equal("unique content", await File.ReadAllTextAsync(Path.Combine(destination, "source", "unique.txt")));
            Assert.Equal(plan.GetMetrics(choice).ItemCount, state.CompletedItems);
        }
    }

    [Fact]
    public async Task Eligibility_KeepsDuplicateNamingTypeConflictsAndDisabledModeOnShellAsync()
    {
        string source = CreateDirectory("source");
        string destination = CreateDirectory("destination");
        await File.WriteAllTextAsync(Path.Combine(source, "sample.txt"), "content");
        Host.FileOperationRequest request = Request([source], destination);
        Host.CopyPlan plan = await ScanAsync(request);
        Assert.True(Host.FastFileOperation.CanExecute(request, plan));
        request.UseFastLocalCopy = false;
        Assert.False(Host.FastFileOperation.CanExecute(request, plan));
        request.UseFastLocalCopy = true;
        request.Destination = @"\\unavailable-server\share";
        Assert.False(Host.FastFileOperation.CanExecute(request, plan));
        request.Destination = _root;
        plan = await ScanAsync(request);
        Assert.False(Host.FastFileOperation.CanExecute(request, plan));
        request.Destination = destination;
        await File.WriteAllTextAsync(Path.Combine(destination, "source"), "conflicting file");
        plan = await ScanAsync(request);
        Assert.True(plan.RequiresShellCopy);
        Assert.False(Host.FastFileOperation.CanExecute(request, plan));
    }

    [Fact]
    public async Task ReadOnlyReplacement_StaysOnTheShellPathAsync()
    {
        string source = CreateDirectory("source");
        string destination = CreateDirectory("destination");
        string file = Path.Combine(source, "sample.txt");
        string target = Path.Combine(destination, "sample.txt");
        await File.WriteAllTextAsync(file, "new content");
        await File.WriteAllTextAsync(target, "protected content");
        File.SetAttributes(target, FileAttributes.ReadOnly);
        Host.FileOperationRequest request = Request([file], destination);
        Host.CopyPlan plan = await ScanAsync(request);
        Assert.True(plan.RequiresShellCopy);
        Assert.False(Host.FastFileOperation.CanExecute(request, plan));
        Assert.Equal("protected content", await File.ReadAllTextAsync(target));
    }

    [Fact]
    public async Task DirectoryAlternateStreams_StayOnTheShellPathAsync()
    {
        string source = CreateDirectory("source");
        string destination = CreateDirectory("destination");
        await File.WriteAllTextAsync(source + ":folder-metadata", "directory stream content");
        Host.FileOperationRequest request = Request([source], destination);
        Host.CopyPlan plan = await ScanAsync(request);
        Assert.True(plan.RequiresShellCopy);
        Assert.False(Host.FastFileOperation.CanExecute(request, plan));
        Assert.Equal("directory stream content", await File.ReadAllTextAsync(source + ":folder-metadata"));
        Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NativeCancellation_RemovesIncompleteCopyAndKeepsExistingDestinationAsync(bool overwrite)
    {
        string source = Path.Combine(_root, "large.bin");
        byte[] data = new byte[1024 * 1024];
        new Random(42).NextBytes(data);
        await using (var stream = new FileStream(source, FileMode.CreateNew, FileAccess.Write,
            FileShare.None, data.Length, FileOptions.Asynchronous))
            for (int index = 0; index < 64; index++) await stream.WriteAsync(data);
        string target = Path.Combine(_root, "partial.bin");
        if (overwrite) await File.WriteAllTextAsync(target, "existing destination");
        bool cancel = false;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.Run(() =>
            Host.NativeFileCopy.Copy(source, target, overwrite, _ => cancel = true, () => cancel)));
        if (overwrite) Assert.Equal("existing destination", await File.ReadAllTextAsync(target));
        else Assert.False(File.Exists(target));
        Assert.Empty(Directory.GetFiles(_root, ".multiexplorer-copy-*.tmp"));
        Assert.Equal(64L * 1024 * 1024, new FileInfo(source).Length);
    }

    [Fact]
    public async Task ReplacementCallbackFailureKeepsPreviousDestinationAsync()
    {
        string source = Path.Combine(_root, "source.bin");
        string target = Path.Combine(_root, "target.bin");
        await File.WriteAllBytesAsync(source, new byte[2 * 1024 * 1024]);
        await File.WriteAllTextAsync(target, "keep previous destination");
        await Assert.ThrowsAsync<IOException>(() => Task.Run(() => Host.NativeFileCopy.Copy(source, target, true,
            _ => throw new IOException("Simulated copy failure"), static () => false)));
        Assert.Equal("keep previous destination", await File.ReadAllTextAsync(target));
        Assert.Empty(Directory.GetFiles(_root, ".multiexplorer-copy-*.tmp"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_MultipleDestinationsPreservePerItemPathsAndCaseInsensitiveIdentityAsync(bool mixedCase)
    {
        string source = CreateDirectory("multi-source");
        string destination = CreateDirectory("multi-destination");
        string[] targets = Enumerable.Range(0, 4).Select(index =>
            Directory.CreateDirectory(Path.Combine(destination, $"target-{index}")).FullName).ToArray();
        var items = new List<Host.FileOperationCopyItem>();
        for (int index = 0; index < 40; index++)
        {
            string path = Path.Combine(source, $"file-{index:D2}.txt");
            await File.WriteAllTextAsync(path, $"payload {index}");
            string target = targets[index % targets.Length];
            items.Add(new(path, mixedCase && index % 3 == 0 ? target.ToUpperInvariant() : target));
        }
        Host.FileOperationRequest request = Request(items.Select(item => item.Source).ToArray(), destination);
        request.CopyItems = [.. items];
        Host.CopyPlan plan = await ScanAsync(request);
        Assert.True(Host.FastFileOperation.CanExecute(request, plan));
        var state = new Host.FileOperationState { Id = request.Id, Kind = request.Kind };
        await Host.FastFileOperation.CopyAsync(request, plan, Host.CopyConflictChoice.Ask, state,
            publishState: _ => { });

        Assert.Equal(Host.FileOperationStatus.Completed, state.Status);
        Assert.Equal(40, state.CompletedItems);
        for (int index = 0; index < items.Count; index++)
        {
            string path = Path.Combine(items[index].Destination, Path.GetFileName(items[index].Source));
            Assert.Equal($"payload {index}", await File.ReadAllTextAsync(path));
        }
        Assert.Equal(40, Directory.GetFiles(destination, "*", SearchOption.AllDirectories).Length);
    }

    private string CreateDirectory(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
    private static Host.FileOperationRequest Request(string[] sources, string destination) => new()
    {
        Id = Guid.NewGuid(), Kind = Host.FileOperationKind.Copy, Sources = sources,
        Destination = destination, UseFastLocalCopy = true, CreatedUtc = DateTime.UtcNow,
    };
    private static Task<Host.CopyPlan> ScanAsync(Host.FileOperationRequest request) =>
        Host.CopyPreflight.ScanAsync(request, _ => { }, default);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, _previousStore);
        foreach (string file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }
}
